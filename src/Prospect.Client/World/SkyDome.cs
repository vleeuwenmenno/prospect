using System.Numerics;
using Prospect.Client.Render;
using Prospect.Engine.Jobs;
using Prospect.Game.World;
using IJob = Brutal.Concurrency.Jobs.IJob;

namespace Prospect.Client.World;

/// <summary>What one drawn frame does for the sky; see <see cref="SkyDome.Frame"/>.</summary>
internal struct SkyFrame
{
    /// <summary>The cube map (0 or 1) a face is uploaded to this frame, and which face; the face is -1 for none.</summary>
    public int UploadCube, UploadFace;

    /// <summary>How much of cube map 1 shows, 0 to 1: at rest it is 0 or 1, in between while a new bake fades in.</summary>
    public float Blend;

    /// <summary>Whether a bake of this galaxy is shown at all; until the first one the far galaxy is left dark.</summary>
    public bool Baked;

    /// <summary>The camera in metres from the middle of the sector the stars were made around.</summary>
    public Vector3 CameraFromStars;

    /// <summary>How many of <see cref="SkyDome.Stars"/> to draw, and a number that changes whenever they do.</summary>
    public int StarCount, StarVersion;
}

/// <summary>
/// Keeps the sky current: the far galaxy as a cube map baked for where the camera is
/// (<see cref="GalaxySkyBake"/>), and the stars of the sectors around it (<see cref="SkyStarBake"/>). Everything is
/// worked out on workers; the frame only asks whether something is ready, and takes no memory.
///
/// The cube map is baked into memory the renderer copies from (six faces, one job each), uploaded a face a drawn
/// frame into whichever of the two cube maps is not shown, and then faded in over the look's seconds, so a new bake
/// never pops. It is baked again once the camera is far enough from where the shown one was made: after a jump, and
/// on the way while in transit. Only the first bake of a galaxy is shown at once.
///
/// The stars are positions, not directions: the star shader finds each one's direction and brightness from where
/// the camera is now, so they shift as the ship flies and stream past in a jump, and a star fades in as it is
/// neared. A new set is made when the camera has left the middle of the old one; both hold every star that shows
/// from where the camera is, so taking the new one over changes nothing on screen.
/// </summary>
internal sealed class SkyDome
{
    private const int Idle = 0;
    private const int Working = 1;
    private const int Finished = 2;

    private enum CubeStage
    {
        /// <summary>Nothing under way; a bake starts when one is wanted.</summary>
        Rest,
        Baking,
        /// <summary>The bake is in the copy memory and goes up a face a drawn frame.</summary>
        Uploading,
        Fading,
    }

    private readonly SkyLook _look;
    private readonly JobSystem _jobs;
    private readonly int _framesInFlight;
    private readonly GalaxyDensityTable _table;
    private readonly TableJob _tableJob;
    private readonly FaceJob[] _faceJobs = new FaceJob[SkyCube.Faces];
    private readonly StarJob _starJob;
    private readonly float[] _classBrightness = new float[64];

    // The far galaxy.
    private CubeStage _stage;
    private int _facesDone;
    private int _uploadFace;
    private int _shown;
    private float _blend;
    private bool _baked;
    private Galaxy? _bakedGalaxy;
    private Double3 _bakedAt;
    private Galaxy? _jobGalaxy;
    private Double3 _jobAt;
    private long _bakeStarted;
    // Stopwatch ticks the jobs of the bake under way have run for, added up as each ends.
    private long _bakeWork;
    // Drawn frames since a face was last copied from the bake's memory: a worker may write it again only when no
    // submitted frame can still be reading it.
    private int _sinceUpload = int.MaxValue / 2;

    // The stars. The frame owns the front set always, and the back set except while the job works on it.
    private StarInstance[] _front;
    private StarInstance[] _back;
    private int _frontCount;
    private int _version;
    private Galaxy? _starGalaxy;
    private SectorCoord _starOrigin;
    private volatile int _starState;

    /// <summary>
    /// <paramref name="staging"/> is the memory the renderer uploads cube faces from: six faces of the look's size,
    /// four halves a texel. It must stay valid until every job has finished.
    /// </summary>
    public SkyDome(SkyLook look, JobSystem jobs, nint staging, int framesInFlight)
    {
        _look = look;
        _jobs = jobs;
        _framesInFlight = framesInFlight;
        _table = new GalaxyDensityTable(look.Galaxy.TableSize);
        _tableJob = new TableJob(this);
        var faceHalves = look.Cube.FaceSize * look.Cube.FaceSize * GalaxySkyBake.Channels;
        for (var face = 0; face < SkyCube.Faces; face++)
            _faceJobs[face] = new FaceJob(this, face, staging + face * faceHalves * 2, faceHalves);
        _front = new StarInstance[look.Stars.Max];
        _back = new StarInstance[look.Stars.Max];
        _starJob = new StarJob(this);
    }

    /// <summary>The stars to draw; the first <see cref="SkyFrame.StarCount"/> are meaningful.</summary>
    public StarInstance[] Stars => _front;

    /// <summary>How long the last finished bake of the far galaxy took from being asked for to its last face, in milliseconds.</summary>
    public float LastBakeMilliseconds { get; private set; }

    /// <summary>The worker time the last finished bake took, its table and six faces added up, in milliseconds.</summary>
    public float LastBakeWorkMilliseconds { get; private set; }

    /// <summary>How long the last set of stars took a worker, in milliseconds.</summary>
    public float LastStarMilliseconds => _starJob.Milliseconds;

    /// <summary>Bakes of the far galaxy finished, and star sets taken over, since this was made.</summary>
    public int Bakes { get; private set; }

    public int StarSets => _version;

    /// <summary>Whether a worker is making a bake of the far galaxy or a set of stars right now.</summary>
    public bool AtWork => _stage == CubeStage.Baking || _starState == Working;

    /// <summary>Whether a bake of the far galaxy or a set of stars is being made, uploaded or faded in.</summary>
    public bool Busy => _stage != CubeStage.Rest || _starState != Idle;

    /// <summary>
    /// Once a frame, drawn or not: takes over what the workers finished, moves a fade on, and asks for a new bake or
    /// a new set of stars when the camera has moved far enough or the galaxy is another.
    /// </summary>
    public void Update(Galaxy galaxy, Double3 camera, float dt)
    {
        if (!ReferenceEquals(galaxy, _bakedGalaxy))
            _baked = false;

        switch (_stage)
        {
            case CubeStage.Baking when Volatile.Read(ref _facesDone) == SkyCube.Faces:
                LastBakeMilliseconds = (float)System.Diagnostics.Stopwatch.GetElapsedTime(_bakeStarted).TotalMilliseconds;
                LastBakeWorkMilliseconds = (float)System.Diagnostics.Stopwatch.GetElapsedTime(0, Interlocked.Exchange(ref _bakeWork, 0)).TotalMilliseconds;
                Bakes++;
                // A bake of a galaxy that is no longer the one drawn is of no use; the next one starts below.
                _stage = ReferenceEquals(_jobGalaxy, galaxy) ? CubeStage.Uploading : CubeStage.Rest;
                _uploadFace = 0;
                break;
            case CubeStage.Fading:
                var target = 1 - _shown;
                var step = _look.Cube.FadeSeconds > 0f ? dt / _look.Cube.FadeSeconds : 1f;
                _blend = target == 1 ? MathF.Min(1f, _blend + step) : MathF.Max(0f, _blend - step);
                if (_blend == target)
                {
                    _shown = target;
                    _stage = CubeStage.Rest;
                }
                break;
        }

        var sectorSize = galaxy.SectorSize;
        if (_stage == CubeStage.Rest && _sinceUpload > _framesInFlight)
        {
            var moved = (camera - _bakedAt).Length / sectorSize;
            if (!_baked || moved > _look.Cube.RebakeSectors)
            {
                _jobGalaxy = galaxy;
                _jobAt = camera;
                _facesDone = 0;
                _bakeStarted = System.Diagnostics.Stopwatch.GetTimestamp();
                _stage = CubeStage.Baking;
                var table = _jobs.Schedule(_tableJob, 8);
                foreach (var job in _faceJobs)
                    _jobs.Schedule(job, table, 16);
            }
        }

        if (_starState == Finished)
        {
            (_front, _back) = (_back, _front);
            _frontCount = _starJob.Count;
            _starGalaxy = _starJob.Galaxy;
            _starOrigin = _starJob.Origin;
            _version++;
            _starState = Idle;
        }

        if (_starState == Idle)
        {
            // A set holds what shows from within the margin of its middle; a new one is asked for well inside that,
            // around the sector the camera is in now, whose middle is at most 0.87 sector edges away.
            var away = (camera - galaxy.CenterOf(_starOrigin)).Length / sectorSize;
            if (!ReferenceEquals(galaxy, _starGalaxy) || away > _look.Stars.MarginSectors * 0.6f)
            {
                var origin = galaxy.SectorOf(camera);
                if (!ReferenceEquals(galaxy, _starGalaxy) || origin != _starOrigin)
                {
                    FillClasses(galaxy);
                    _starJob.Galaxy = galaxy;
                    _starJob.Origin = origin;
                    _starState = Working;
                    _jobs.Schedule(_starJob, 4);
                }
            }
        }
    }

    /// <summary>
    /// Once a drawn frame, after <see cref="Update"/>: what the frame draws and, while a bake is going up, the one
    /// face it copies.
    /// </summary>
    public SkyFrame Frame(Galaxy galaxy, Double3 camera)
    {
        var frame = new SkyFrame { UploadFace = -1 };
        if (_sinceUpload < int.MaxValue / 2)
            _sinceUpload++;
        if (_stage == CubeStage.Uploading)
        {
            frame.UploadCube = 1 - _shown;
            frame.UploadFace = _uploadFace++;
            _sinceUpload = 0;
            if (_uploadFace == SkyCube.Faces)
            {
                _bakedGalaxy = _jobGalaxy;
                _bakedAt = _jobAt;
                if (_baked)
                    _stage = CubeStage.Fading;
                else
                {
                    // The first bake of a galaxy has nothing to fade from. It shows in this very frame: the face is
                    // copied before anything is drawn.
                    _shown = 1 - _shown;
                    _blend = _shown;
                    _stage = CubeStage.Rest;
                    _baked = ReferenceEquals(_jobGalaxy, galaxy);
                }
            }
        }

        frame.Blend = _blend;
        frame.Baked = _baked && ReferenceEquals(galaxy, _bakedGalaxy);
        return WithStars(ref frame, galaxy, camera);
    }

    private SkyFrame WithStars(ref SkyFrame frame, Galaxy galaxy, Double3 camera)
    {
        if (ReferenceEquals(galaxy, _starGalaxy))
        {
            frame.StarCount = _frontCount;
            frame.CameraFromStars = camera.RelativeTo(galaxy.CenterOf(_starOrigin));
        }

        frame.StarVersion = _version;
        return frame;
    }

    private void FillClasses(Galaxy galaxy)
    {
        var classes = galaxy.StarClasses;
        for (var i = 0; i < _classBrightness.Length; i++)
            _classBrightness[i] = i < classes.Length ? _look.Stars.ClassBrightness(classes[i].Name) : 0f;
    }

    /// <summary>Where the bake under way is seen from, in sectors.</summary>
    private Double3 JobEye => new(_jobAt.X / _jobGalaxy!.SectorSize, _jobAt.Y / _jobGalaxy.SectorSize, _jobAt.Z / _jobGalaxy.SectorSize);

    private sealed class TableJob(SkyDome owner) : IJob
    {
        private readonly float[] _samples = new float[owner._look.Galaxy.Exposure.Samples];

        /// <summary>How bright the sky of the bake under way is (<see cref="GalaxySkyBake.Reference"/>), set before any face job runs.</summary>
        public float Reference;

        public void Run()
        {
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            var galaxy = owner._jobGalaxy!;
            owner._table.Build(galaxy.Shape, galaxy.Seed, owner._look.Galaxy);
            Reference = GalaxySkyBake.Reference(owner._table, galaxy.Shape, owner._look.Galaxy, owner.JobEye, _samples);
            Interlocked.Add(ref owner._bakeWork, System.Diagnostics.Stopwatch.GetTimestamp() - started);
        }
    }

    private sealed unsafe class FaceJob(SkyDome owner, int face, nint texels, int halves) : IJob
    {
        public void Run()
        {
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            var galaxy = owner._jobGalaxy!;
            GalaxySkyBake.Face(owner._table, galaxy.Shape, owner._look.Galaxy, owner.JobEye, owner._tableJob.Reference, face, owner._look.Cube.FaceSize, new Span<Half>((void*)texels, halves));
            Interlocked.Add(ref owner._bakeWork, System.Diagnostics.Stopwatch.GetTimestamp() - started);
            Interlocked.Increment(ref owner._facesDone);
        }
    }

    private sealed class StarJob(SkyDome owner) : IJob
    {
        private readonly float[] _columns = new float[SkyStarBake.ColumnCount(owner._look.Stars)];
        private readonly int[] _ranks = new int[SkyStarBake.Ranks];

        public Galaxy? Galaxy;
        public SectorCoord Origin;
        public int Count;
        public float Milliseconds;

        public void Run()
        {
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            var galaxy = Galaxy!;
            Count = SkyStarBake.Build(galaxy, owner._look.Stars, owner._classBrightness.AsSpan(0, Math.Min(galaxy.StarClasses.Length, owner._classBrightness.Length)), Origin, owner._back, _columns, _ranks);
            Milliseconds = (float)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            owner._starState = Finished;
        }
    }
}
