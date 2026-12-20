using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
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

/// <summary>Where the sky is seen from this frame, and where it will be seen from next; see <see cref="SkyDome.Update(Galaxy, in SkyView, float)"/>.</summary>
internal struct SkyView
{
    /// <summary>The camera, in metres.</summary>
    public Double3 Camera;

    /// <summary>
    /// While <see cref="Ahead"/>: where the pilot's own jump ends. The sky is then made for that place and kept back
    /// until it can be shown.
    /// </summary>
    public Double3 Destination;

    /// <summary>A jump of the pilot's own hull is charging or under way, so the camera will be at <see cref="Destination"/> next.</summary>
    public bool Ahead;

    /// <summary>
    /// Nothing of the sky can be seen this frame: the hyperspace tunnel covers the view, or the camera is in a
    /// throat whose far opening has not opened. What is ready is then shown at once, with no fade.
    /// </summary>
    public bool Hidden;
}

/// <summary>
/// Keeps the sky current: the far galaxy as a cube map baked for one place (<see cref="GalaxySkyBake"/>), and the
/// stars of the sectors around it (<see cref="SkyStarBake"/>). Everything is worked out on workers; the frame only
/// asks whether something is ready, and takes no memory.
///
/// A bake is tens of millions of table reads, over a second of one worker. It is made in slices: a slice bakes
/// strips of the cube's faces for a share of a frame and gives its worker back, and only a share of the workers
/// have a slice at any time, so the meshes, patches and sectors the same workers make are never kept waiting for
/// more than a slice. The stars are made the same way, a layer of sectors at a time.
///
/// The finished bake is uploaded a face a drawn frame into whichever of the two cube maps is not shown, and then
/// faded in over the look's seconds, so a new bake never pops. Only the first bake of a galaxy is shown at once.
///
/// The sky is made for where it is wanted: the camera, and during the pilot's own jump the place the jump ends
/// (<see cref="SkyView"/>). Such a bake waits in the cube map not shown and is taken the moment the tunnel or the
/// throat hides the sky, so the far side's sky is there when it opens; no bake is made for the way between.
/// Whatever is under way for a place or a galaxy that is no longer wanted is abandoned at once: its slices stop,
/// and what was uploaded of it is never shown.
///
/// The stars are positions, not directions: the star shader finds each one's direction and brightness from where
/// the camera is now, so they shift as the ship flies and stream past in a jump, and a star fades in as it is
/// neared. A new set is made when the camera has left the middle of the old one; both hold every star that shows
/// from where the camera is, so taking the new one over changes nothing on screen. A set made for a jump's end is
/// kept back like the bake.
/// </summary>
internal sealed class SkyDome
{
    /// <summary>Directions of the exposure's spread a slice gathers before it looks at the clock.</summary>
    private const int SampleRun = 32;

    private enum CubeStage
    {
        /// <summary>Nothing under way; a bake starts when one is wanted.</summary>
        Rest,
        Baking,
        /// <summary>The bake is in the copy memory and goes up a face a drawn frame.</summary>
        Uploading,
        /// <summary>The bake is whole in the cube map not shown and waits for the moment it may be shown.</summary>
        Held,
        Fading,
    }

    private enum StarStage
    {
        Idle,
        Working,
        /// <summary>The set is whole in the back array and waits for the moment it may be taken.</summary>
        Held,
    }

    private readonly SkyLook _look;
    private readonly JobSystem _jobs;
    private readonly int _framesInFlight;
    private readonly GalaxyDensityTable _table;
    private readonly SliceJob[] _sliceJobs;
    private readonly StarJob _starJob;
    private readonly nint _staging;
    private readonly int _faceHalves;
    private readonly int _units;
    private readonly int _slicesWanted;
    private readonly float[] _samples;
    private SkyView _view;

    // The far galaxy, as the frame keeps it.
    private CubeStage _stage;
    private int _uploadFace;
    private int _shown;
    private float _blend;
    private bool _baked;
    private Galaxy? _bakedGalaxy;
    private Double3 _bakedAt;
    private long _bakeStarted;
    // Drawn frames since a face was last copied from the bake's memory: a worker may write it again only when no
    // submitted frame can still be reading it.
    private int _sinceUpload = int.MaxValue / 2;

    // The bake under way. The frame writes these only while no slice is queued or running (_slices is zero), and
    // scheduling a slice publishes them; a slice reads them and claims its work through the counters.
    private Galaxy? _jobGalaxy;
    private Double3 _jobAt;
    private Double3 _jobEye;
    private float _reference;
    private int _slices;
    private int _tableNext, _tableDone, _coarseNext, _coarseDone;
    private int _sampleNext, _samplesDone;
    // A face's rows are handed out from its own count, so a slice can keep to one face; see RunSlice.
    private readonly int[] _rowNext = new int[SkyCube.Faces];
    private int _unitsDone;
    private volatile bool _fineReady, _tableReady, _referenceReady, _cancel;
    // The set of stars under way has no worker because the bake's slices have every place; the frame sets it.
    private volatile bool _starWaits;
    private long _sliceTicks;
    // Stopwatch ticks the slices of the bake under way have run for, and the longest any slice has.
    private long _bakeWork;
    private long _longestSlice;
    private long _allocated;

    // The stars. The frame owns the front set always, and the back set except while a slice of the job works on it.
    private StarInstance[] _front;
    private StarInstance[] _back;
    private float[] _classBrightness = new float[64];
    private int _frontCount;
    private int _version;
    private Galaxy? _starGalaxy;
    private SectorCoord _starOrigin;
    private StarStage _starStage;
    private bool _starUnwanted;
    private int _starCopies;

    private static bool _compiled;

    /// <summary>
    /// <paramref name="staging"/> is the memory the renderer uploads cube faces from: six faces of the look's size,
    /// four halves a texel. It must stay valid until every job has finished.
    /// </summary>
    public SkyDome(SkyLook look, JobSystem jobs, nint staging, int framesInFlight)
    {
        _look = look;
        _jobs = jobs;
        _staging = staging;
        _framesInFlight = framesInFlight;
        _table = new GalaxyDensityTable(look.Galaxy.TableSize, look.Galaxy.CoarseFactor);
        _samples = new float[look.Galaxy.Exposure.Samples];
        var size = look.Cube.FaceSize;
        _faceHalves = size * size * GalaxySkyBake.Channels;
        _units = SkyCube.Faces * size;
        _slicesWanted = SlicesAtOnce(jobs.WorkerCount, look.Cube.WorkerShare);
        _sliceJobs = new SliceJob[_slicesWanted];
        for (var i = 0; i < _sliceJobs.Length; i++)
            _sliceJobs[i] = new SliceJob(this);
        _front = new StarInstance[look.Stars.Max];
        _back = new StarInstance[look.Stars.Max];
        _starJob = new StarJob(this);
        Compile();
    }

    /// <summary>
    /// Compiles the sky's own code now, while the game loads. The runtime compiles a method when it is first
    /// called, on the thread that calls it, and that can take managed memory: left alone it would happen on a worker
    /// in the first frames of the first session.
    /// </summary>
    private static void Compile()
    {
        if (_compiled)
            return;
        _compiled = true;
        const BindingFlags all = BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        foreach (var outer in (ReadOnlySpan<Type>)[typeof(GalaxyDensityTable), typeof(GalaxySkyStructure), typeof(SkyCell), typeof(SkyLight), typeof(GalaxySkyBake), typeof(SkyStarBake), typeof(SkyDome)])
            foreach (var type in (ReadOnlySpan<Type>)[outer, .. outer.GetNestedTypes(all)])
            {
                RuntimeHelpers.RunClassConstructor(type.TypeHandle);
                foreach (var method in type.GetMethods(all))
                    if (!method.IsAbstract && !method.ContainsGenericParameters)
                        RuntimeHelpers.PrepareMethod(method.MethodHandle);
            }

        // The exposure's reference sorts floats, and the runtime makes the sorter for a type the first time one is
        // sorted: 24 bytes on the worker of the first bake, unless it is made here.
        Span<float> sorted = [1f, 0f];
        sorted.Sort();
    }

    /// <summary>
    /// How many workers may have a slice of a bake at once: the look's share of them, at least one, never all of
    /// them where there is more than one, so what else the workers make always finds one without a slice, and never
    /// more than a cube has faces, since each slice bakes a face of its own.
    /// </summary>
    public static int SlicesAtOnce(int workers, float share) => Math.Clamp((int)(workers * share), 1, Math.Clamp(workers - 1, 1, SkyCube.Faces));

    /// <summary>The stars to draw; the first <see cref="SkyFrame.StarCount"/> are meaningful.</summary>
    public StarInstance[] Stars => _front;

    /// <summary>How long the last finished bake of the far galaxy took from being asked for to its last strip, in milliseconds.</summary>
    public float LastBakeMilliseconds { get; private set; }

    /// <summary>The worker time the last finished bake took, all its slices added up, in milliseconds.</summary>
    public float LastBakeWorkMilliseconds { get; private set; }

    /// <summary>The longest any finished bake took from being asked for to its last strip, in milliseconds.</summary>
    public float LongestBakeMilliseconds { get; private set; }

    /// <summary>The most worker time any finished bake took, in milliseconds.</summary>
    public float MostBakeWorkMilliseconds { get; private set; }

    /// <summary>The longest any slice of a bake or of a set of stars has kept its worker, in milliseconds.</summary>
    public float LongestSliceMilliseconds => (float)Stopwatch.GetElapsedTime(0, Volatile.Read(ref _longestSlice)).TotalMilliseconds;

    /// <summary>The worker time the last set of stars took, in milliseconds.</summary>
    public float LastStarMilliseconds => _starJob.Milliseconds;

    /// <summary>Bakes of the far galaxy finished, and star sets taken over, since this was made.</summary>
    public int Bakes { get; private set; }

    public int StarSets => _version;

    /// <summary>Bakes of the far galaxy begun since this was made, finished or not.</summary>
    public int Started { get; private set; }

    /// <summary>Bakes and star sets dropped before they were shown, because they were no longer wanted.</summary>
    public int Abandoned { get; private set; }

    /// <summary>Where the far galaxy that shows was baked for; meaningful once a frame says <see cref="SkyFrame.Baked"/>.</summary>
    public Double3 BakedAt => _bakedAt;

    /// <summary>
    /// Managed memory the sky's own work has taken, on the frame's thread and on the workers alike: always zero. A
    /// run that cannot ask the whole process for none (a jump makes the sectors it arrives in) asks this.
    /// </summary>
    public long AllocatedBytes => Interlocked.Read(ref _allocated);

    /// <summary>Whether a bake or a set of stars is being made, uploaded, faded in or copied for the frames in flight.</summary>
    public bool Active => _stage is CubeStage.Baking or CubeStage.Uploading or CubeStage.Fading || _starStage == StarStage.Working || _starCopies > 0;

    /// <summary>Whether a worker has a slice of a bake or of a set of stars, or is about to be handed one.</summary>
    public bool Working => Volatile.Read(ref _slices) > 0 || _starJob.Running;

    /// <summary>
    /// Starts the worst figures and the memory count afresh, so that a measurement reads only its own stretch and
    /// not the frames in which the game loaded.
    /// </summary>
    public void BeginMeasure()
    {
        Interlocked.Exchange(ref _longestSlice, 0);
        Interlocked.Exchange(ref _allocated, 0);
        LongestBakeMilliseconds = 0f;
        MostBakeWorkMilliseconds = 0f;
    }

    /// <summary>Whether a bake is kept back in the cube map not shown, for a place the camera is not at yet.</summary>
    public bool Holding => _stage == CubeStage.Held;

    /// <summary>Whether anything at all is under way or kept back.</summary>
    public bool Busy => _stage != CubeStage.Rest || _starStage != StarStage.Idle;

    /// <summary>As <see cref="Update(Galaxy, in SkyView, float)"/>, for a camera that is not on its way anywhere.</summary>
    public void Update(Galaxy galaxy, Double3 camera, float dt) => Update(galaxy, new SkyView { Camera = camera }, dt);

    /// <summary>
    /// Once a frame, drawn or not: takes over what the workers finished, hands them their next slices, moves a fade
    /// on, drops what is no longer wanted, and asks for a new bake or a new set of stars when the place the sky is
    /// wanted for is far enough from what there is, or the galaxy is another.
    /// </summary>
    public void Update(Galaxy galaxy, in SkyView view, float dt)
    {
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        _view = view;
        // Where the sky may have every worker there is (there is one), a slice keeps it for a share of a frame:
        // whatever was queued in the meantime then finds it free at the frame's next hand-out, as it would have
        // without the sky. Where a worker is always left free, a slice runs for the longest it may, so a job that
        // was handed out behind it waits that long at most and the workers are woken less often.
        var milliseconds = _jobs.WorkerCount > _slicesWanted
            ? _look.Cube.SliceMaxMilliseconds
            : Math.Clamp(dt * 1000f * _look.Cube.SliceFrameShare, SkyCubeLook.SliceLeastMilliseconds, _look.Cube.SliceMaxMilliseconds);
        Volatile.Write(ref _sliceTicks, (long)(milliseconds * Stopwatch.Frequency / 1000.0));
        UpdateCube(galaxy, view, dt);
        UpdateStars(galaxy, view);
        Interlocked.Add(ref _allocated, GC.GetAllocatedBytesForCurrentThread() - allocated);
    }

    private void UpdateCube(Galaxy galaxy, in SkyView view, float dt)
    {
        if (!ReferenceEquals(galaxy, _bakedGalaxy))
            _baked = false;
        var rebake = _look.Cube.RebakeSectors * galaxy.SectorSize;
        // Until something shows, the sky is wanted for where the camera is, jump or no jump.
        var wanted = view.Ahead && _baked ? view.Destination : view.Camera;

        if (_stage == CubeStage.Fading)
        {
            if (!ReferenceEquals(galaxy, _jobGalaxy))
            {
                // Another galaxy: its sky is dark until its own first bake, and that bake must not wait for this fade.
                _blend = _shown;
                _stage = CubeStage.Rest;
                Abandoned++;
            }
        }
        else if (_stage != CubeStage.Rest && (!ReferenceEquals(galaxy, _jobGalaxy) || Unwanted(_jobAt, wanted, rebake, view.Ahead)))
        {
            // Slices under way see the flag at their next strip and return; what they wrote is written over by the
            // next bake, which waits for them. Faces already uploaded are in the cube map not shown and stay there.
            _cancel = true;
            _stage = CubeStage.Rest;
            Abandoned++;
        }

        switch (_stage)
        {
            case CubeStage.Baking:
                Bake();
                break;
            case CubeStage.Held:
                Settle();
                break;
            case CubeStage.Fading:
                var target = 1 - _shown;
                // Where nothing can be seen there is nothing to fade.
                var step = _look.Cube.FadeSeconds > 0f && !view.Hidden ? dt / _look.Cube.FadeSeconds : 1f;
                _blend = target == 1 ? MathF.Min(1f, _blend + step) : MathF.Max(0f, _blend - step);
                if (_blend == target)
                {
                    _shown = target;
                    _stage = CubeStage.Rest;
                }
                break;
        }

        // A new bake writes the copy memory: every slice of the last one must be gone, and every frame that copies
        // from it done.
        if (_stage != CubeStage.Rest || Volatile.Read(ref _slices) != 0 || _sinceUpload <= _framesInFlight)
            return;
        if (_baked && !((wanted - _bakedAt).Length > rebake))
            return;

        _jobGalaxy = galaxy;
        _jobAt = wanted;
        _jobEye = new Double3(wanted.X / galaxy.SectorSize, wanted.Y / galaxy.SectorSize, wanted.Z / galaxy.SectorSize);
        _cancel = false;
        _tableNext = _tableDone = _coarseNext = _coarseDone = _sampleNext = _samplesDone = _unitsDone = 0;
        Array.Clear(_rowNext);
        // Each slice starts on a face of its own.
        for (var i = 0; i < _sliceJobs.Length; i++)
            _sliceJobs[i].Face = i * SkyCube.Faces / _sliceJobs.Length;
        _referenceReady = false;
        // The table is filled once for a galaxy; a bake of the galaxy it holds starts with its exposure at once.
        _tableReady = _table.Holds(galaxy.Shape, galaxy.Seed, _look.Galaxy);
        _fineReady = _tableReady;
        if (!_tableReady)
            _table.Begin(galaxy.Shape, galaxy.Seed, _look.Galaxy);
        _bakeWork = 0;
        _bakeStarted = Stopwatch.GetTimestamp();
        Started++;
        _stage = CubeStage.Baking;
        Bake();
    }

    /// <summary>
    /// Whether a bake for <paramref name="place"/> is not worth finishing or showing. One for about where the sky is
    /// wanted always is. With a jump's end fixed nothing else is; following the camera, a bake nearer to it than
    /// what shows still is, so a camera that outruns its bakes is shown each of them, late, rather than none.
    /// </summary>
    private bool Unwanted(Double3 place, Double3 wanted, double rebake, bool ahead)
    {
        var away = (place - wanted).Length;
        if (!(away > rebake))
            return false;
        return _baked && (ahead || away >= (_bakedAt - wanted).Length);
    }

    /// <summary>
    /// Takes the bake under way a step on: its table, its exposure and its strips are all made by slices on workers,
    /// and this hands out as many as may run at once. A slice with work left asks for its own next turn, so this only
    /// has slices to hand out when a bake starts and where its slices had to wait for one of them.
    /// </summary>
    private void Bake()
    {
        if (Volatile.Read(ref _unitsDone) == _units)
        {
            LastBakeMilliseconds = (float)Stopwatch.GetElapsedTime(_bakeStarted).TotalMilliseconds;
            LastBakeWorkMilliseconds = (float)Stopwatch.GetElapsedTime(0, Interlocked.Read(ref _bakeWork)).TotalMilliseconds;
            LongestBakeMilliseconds = MathF.Max(LongestBakeMilliseconds, LastBakeMilliseconds);
            MostBakeWorkMilliseconds = MathF.Max(MostBakeWorkMilliseconds, LastBakeWorkMilliseconds);
            Bakes++;
            _stage = CubeStage.Uploading;
            _uploadFace = 0;
            return;
        }

        if (!WorkLeft())
            return;
        // A set of stars under way has one of the places, so the sky as a whole never has more workers than it may.
        var slices = Volatile.Read(ref _slices) + (_starJob.Running || _starWaits ? 1 : 0);
        foreach (var slice in _sliceJobs)
        {
            if (slices >= _slicesWanted)
                break;
            if (slice.Out)
                continue;
            slice.Out = true;
            slices++;
            Interlocked.Increment(ref _slices);
            _jobs.Schedule(slice, 4);
        }
    }

    /// <summary>Whether the bake under way has work no slice has taken yet, in the part of it that is being made.</summary>
    private bool WorkLeft() =>
        !_tableReady ? !_fineReady ? Volatile.Read(ref _tableNext) < _table.Rows : Volatile.Read(ref _coarseNext) < _table.CoarseRows
        : !_referenceReady ? Volatile.Read(ref _sampleNext) < _samples.Length
        : RowsLeft();

    private bool RowsLeft()
    {
        var size = _look.Cube.FaceSize;
        foreach (ref var next in _rowNext.AsSpan())
            if (Volatile.Read(ref next) < size)
                return true;
        return false;
    }

    /// <summary>
    /// The bake is whole in the cube map not shown: shows it at once where nothing can be seen to change, fades it
    /// in where it is the better sky for the camera, and otherwise keeps it back.
    /// </summary>
    private void Settle()
    {
        if (!_baked || _view.Hidden)
        {
            _shown = 1 - _shown;
            _blend = _shown;
            _bakedGalaxy = _jobGalaxy;
            _bakedAt = _jobAt;
            _baked = true;
            _stage = CubeStage.Rest;
        }
        else if ((_jobAt - _view.Camera).Length < (_bakedAt - _view.Camera).Length)
        {
            _bakedGalaxy = _jobGalaxy;
            _bakedAt = _jobAt;
            _stage = CubeStage.Fading;
        }
        else
        {
            _stage = CubeStage.Held;
        }
    }

    private void UpdateStars(Galaxy galaxy, in SkyView view)
    {
        var size = galaxy.SectorSize;
        var shown = ReferenceEquals(galaxy, _starGalaxy);
        var wanted = view.Ahead && shown ? view.Destination : view.Camera;

        if (_starStage == StarStage.Working)
        {
            _starUnwanted |= !ReferenceEquals(galaxy, _starJob.Galaxy) || !Suits(galaxy, _starJob.Origin, wanted);
            if (!_starJob.Running)
            {
                if (_starUnwanted)
                {
                    _starWaits = false;
                    _starStage = StarStage.Idle;
                    Abandoned++;
                }
                else if (_starJob.Done)
                {
                    _starWaits = false;
                    _starStage = StarStage.Held;
                }
                else
                    ScheduleStars();
            }
        }

        if (_starStage == StarStage.Held)
        {
            var origin = _starJob.Origin;
            if (!ReferenceEquals(galaxy, _starJob.Galaxy))
            {
                _starStage = StarStage.Idle;
                Abandoned++;
            }
            else if (!shown || view.Hidden || !((view.Camera - galaxy.CenterOf(origin)).Length > _look.Stars.MarginSectors * size))
            {
                // Nothing of this galaxy shows, nothing can be seen, or the camera is where the new set holds every
                // star that shows: taking it changes nothing on screen.
                (_front, _back) = (_back, _front);
                _frontCount = _starJob.Count;
                _starGalaxy = galaxy;
                _starOrigin = origin;
                _version++;
                _starCopies = _framesInFlight + 1;
                _starStage = StarStage.Idle;
                shown = true;
            }
            else if (!Suits(galaxy, origin, wanted))
            {
                _starStage = StarStage.Idle;
                Abandoned++;
            }
        }

        if (_starStage != StarStage.Idle || (shown && Suits(galaxy, _starOrigin, wanted)))
            return;
        var classes = galaxy.StarClasses;
        // A galaxy with more classes of star than any before it: their brightnesses need the room, once.
        if (classes.Length > _classBrightness.Length)
            _classBrightness = new float[classes.Length];
        for (var i = 0; i < _classBrightness.Length; i++)
            _classBrightness[i] = i < classes.Length ? _look.Stars.ClassBrightness(classes[i].Name) : 0f;
        _starJob.Begin(galaxy, galaxy.SectorOf(wanted));
        _starUnwanted = false;
        _starStage = StarStage.Working;
        ScheduleStars();
    }

    /// <summary>
    /// Hands the set of stars under way its next slice, if the sky has a place free among the workers it may have.
    /// If a bake's slices have them all, the stars wait: the next of those slices to end gives its place up, since
    /// a set of stars is a few slices' work and a bake is hundreds.
    /// </summary>
    private void ScheduleStars()
    {
        _starWaits = Volatile.Read(ref _slices) >= _slicesWanted;
        if (_starWaits)
            return;
        _starJob.Running = true;
        _jobs.Schedule(_starJob, 4);
    }

    /// <summary>
    /// Whether a set made around <paramref name="origin"/> will do for <paramref name="place"/>. A set holds what
    /// shows from within the margin of its middle; a new one is asked for well inside that, around the sector the
    /// place is in, whose middle is at most 0.87 sector edges away.
    /// </summary>
    private bool Suits(Galaxy galaxy, SectorCoord origin, Double3 place) =>
        galaxy.SectorOf(place) == origin || !((place - galaxy.CenterOf(origin)).Length / galaxy.SectorSize > _look.Stars.MarginSectors * 0.6f);

    /// <summary>
    /// Once a drawn frame, after <see cref="Update(Galaxy, in SkyView, float)"/>: what the frame draws and, while a
    /// bake is going up, the one face it copies.
    /// </summary>
    public SkyFrame Frame(Galaxy galaxy, Double3 camera)
    {
        var frame = new SkyFrame { UploadFace = -1 };
        if (_sinceUpload < int.MaxValue / 2)
            _sinceUpload++;
        if (_starCopies > 0)
            _starCopies--;
        if (_stage == CubeStage.Uploading)
        {
            frame.UploadCube = 1 - _shown;
            frame.UploadFace = _uploadFace++;
            _sinceUpload = 0;
            // The first bake of a galaxy has nothing to fade from. It shows in this very frame: the face is copied
            // before anything is drawn.
            if (_uploadFace == SkyCube.Faces)
                Settle();
        }

        frame.Blend = _blend;
        frame.Baked = _baked && ReferenceEquals(galaxy, _bakedGalaxy);
        if (ReferenceEquals(galaxy, _starGalaxy))
        {
            frame.StarCount = _frontCount;
            frame.CameraFromStars = camera.RelativeTo(galaxy.CenterOf(_starOrigin));
        }

        frame.StarVersion = _version;
        return frame;
    }

    /// <summary>
    /// One slice of the bake under way, on a worker, several at a time: rows of the table while it is not whole,
    /// then runs of the exposure's directions, then strips of the faces, until the slice's time is up, the work is
    /// done or the bake is abandoned. Each part is ended by the one slice that finishes its last piece. A slice whose
    /// time is up with work left asks for its next turn itself, so the worker is free in between and the bake does
    /// not wait for the frame to notice. Takes no memory.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private unsafe void RunSlice(SliceJob slice)
    {
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var started = Stopwatch.GetTimestamp();
        var until = started + Volatile.Read(ref _sliceTicks);
        var galaxy = _jobGalaxy!;
        var look = _look.Galaxy;
        if (!_cancel && !_fineReady)
        {
            var rows = _table.Rows;
            do
            {
                var row = Interlocked.Increment(ref _tableNext) - 1;
                if (row >= rows)
                    break;
                _table.BuildRows(galaxy.Shape, galaxy.Seed, look, row, row + 1);
                // Exactly one slice counts the last row, whichever row that is, and it alone lets the coarse table
                // be made from the fine one.
                if (Interlocked.Increment(ref _tableDone) == rows)
                    _fineReady = true;
            }
            while (!_cancel && Stopwatch.GetTimestamp() < until);
        }

        if (!_cancel && _fineReady && !_tableReady)
        {
            var rows = _table.CoarseRows;
            while (!_cancel && Stopwatch.GetTimestamp() < until)
            {
                var row = Interlocked.Increment(ref _coarseNext) - 1;
                if (row >= rows)
                    break;
                _table.BuildCoarseRows(row, row + 1);
                // Likewise exactly one slice closes the table.
                if (Interlocked.Increment(ref _coarseDone) == rows)
                {
                    _table.Finish(galaxy.Shape, galaxy.Seed, look);
                    _tableReady = true;
                }
            }
        }

        if (_tableReady && !_referenceReady)
        {
            var samples = _samples.Length;
            while (!_cancel && Stopwatch.GetTimestamp() < until)
            {
                var from = Interlocked.Add(ref _sampleNext, SampleRun) - SampleRun;
                if (from >= samples)
                    break;
                var to = Math.Min(samples, from + SampleRun);
                GalaxySkyBake.ReferenceSamples(_table, galaxy.Shape, look, _jobEye, _samples, from, to);
                if (Interlocked.Add(ref _samplesDone, to - from) == samples)
                {
                    _reference = GalaxySkyBake.ReferenceOf(look, _samples);
                    _referenceReady = true;
                }
            }
        }

        if (_referenceReady)
        {
            // A slice has a face of its own and keeps to it from turn to turn while it has rows, so the slices
            // running at once each go down a different face, as long as there are faces enough. Two workers baking
            // rows of one face by turns took half again the time for them (measured; the old bake, a job a face, and
            // this one then cost the same).
            var size = _look.Cube.FaceSize;
            var face = slice.Face;
            var empty = 0;
            while (empty < SkyCube.Faces && !_cancel && Stopwatch.GetTimestamp() < until)
            {
                var row = Interlocked.Increment(ref _rowNext[face]) - 1;
                if (row >= size)
                {
                    face = (face + 1) % SkyCube.Faces;
                    empty++;
                    continue;
                }

                empty = 0;
                var texels = new Span<Half>((void*)(_staging + (nint)face * _faceHalves * 2), _faceHalves);
                GalaxySkyBake.Strip(_table, galaxy.Shape, look, _jobEye, _reference, face, size, row, 0, size, texels);
                Interlocked.Increment(ref _unitsDone);
            }

            slice.Face = face;
        }

        var took = Stopwatch.GetTimestamp() - started;
        Interlocked.Add(ref _bakeWork, took);
        Longest(took);
        Interlocked.Add(ref _allocated, GC.GetAllocatedBytesForCurrentThread() - allocated);
        // The count of slices is given up last: a new bake may write what this one read only once it is zero.
        if (!_cancel && !_starWaits && WorkLeft())
        {
            _jobs.Schedule(slice, 4);
            return;
        }

        Interlocked.Decrement(ref _slices);
        slice.Out = false;
    }

    private void Longest(long took)
    {
        long longest;
        while (took > (longest = Volatile.Read(ref _longestSlice)) && Interlocked.CompareExchange(ref _longestSlice, took, longest) != longest)
        {
        }
    }

    /// <summary>One of the slices of a bake that may run at once: its turns follow one another, never two at a time.</summary>
    private sealed class SliceJob(SkyDome owner) : IJob
    {
        /// <summary>The face this slice bakes rows of; the frame sets it when a bake starts, the slice moves it on.</summary>
        public int Face;

        /// <summary>A turn is queued or running; the frame sets it, the slice clears it as its last act.</summary>
        public volatile bool Out;

        public void Run() => owner.RunSlice(this);
    }

    /// <summary>The set of stars under way: one slice of it is scheduled at a time, each a share of a frame long.</summary>
    private sealed class StarJob(SkyDome owner) : IJob
    {
        private readonly float[] _columns = new float[SkyStarBake.ColumnCount(owner._look.Stars)];
        private readonly int[] _ranks = new int[SkyStarBake.Ranks];
        private SkyStarBake.StarProgress _progress;
        private long _work;

        public Galaxy? Galaxy;
        public SectorCoord Origin;
        public float Milliseconds;

        /// <summary>A slice is queued or running; the frame sets it, the slice clears it as its last act.</summary>
        public volatile bool Running;

        /// <summary>The set is whole; read by the frame only while no slice runs.</summary>
        public bool Done => _progress.Done;

        public int Count => _progress.Count;

        /// <summary>Starts a set; the frame calls it while no slice runs.</summary>
        public void Begin(Galaxy galaxy, SectorCoord origin)
        {
            Galaxy = galaxy;
            Origin = origin;
            _progress = default;
            _work = 0;
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public void Run()
        {
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var started = Stopwatch.GetTimestamp();
            var galaxy = Galaxy!;
            var classes = owner._classBrightness.AsSpan(0, galaxy.StarClasses.Length);
            var done = SkyStarBake.Advance(galaxy, owner._look.Stars, classes, Origin, owner._back, _columns, _ranks, ref _progress, started + Volatile.Read(ref owner._sliceTicks));
            var took = Stopwatch.GetTimestamp() - started;
            _work += took;
            if (done)
                Milliseconds = (float)Stopwatch.GetElapsedTime(0, _work).TotalMilliseconds;
            owner.Longest(took);
            Interlocked.Add(ref owner._allocated, GC.GetAllocatedBytesForCurrentThread() - allocated);
            Running = false;
        }
    }
}
