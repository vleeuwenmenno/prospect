using System.Numerics;
using Brutal.Concurrency.Jobs;
using Prospect.Engine.Jobs;
using Prospect.Game.World;

namespace Prospect.Client.Render;

/// <summary>
/// Models drawn one at a time through <see cref="SceneRenderer.AddTriangles"/>: cargo containers and their clamps, ore
/// chunks and a work drone's lights. Each is a triangle list (no indices), built once on a worker by
/// <see cref="PropulsionModels"/>; looking one up takes no memory, and one not built yet is not drawn.
/// </summary>
internal sealed class PartModels(JobSystem jobs, PropulsionLook look)
{
    private readonly ContainerBuild _containers = new(look);
    private JobHandle _containerHandle;
    private bool _containersStarted, _containersReady;
    public bool TryGetContainer(int size, out ReadOnlySpan<MeshVertex> vertices) =>
        TryGetContainer(size, -1, out vertices);

    public bool TryGetContainer(int size, int resource, out ReadOnlySpan<MeshVertex> vertices)
    {
        vertices = default;
        if ((uint)size >= 8 || !_containersReady) return false;
        var slot = (uint)resource < (uint)(_containers.ResourceSlots - 1) ? resource + 1 : 0;
        vertices = _containers.Results[size * _containers.ResourceSlots + slot];
        return true;
    }

    /// <summary>
    /// The mag-lock jaws of a container of <paramref name="size"/> held in a rack whose back (the face opposite its
    /// opening) is <paramref name="back"/>, and their lights, drawn apart in the colour of the container's stage;
    /// false while the worker has not finished. Allocates nothing.
    /// </summary>
    public bool TryGetClamp(int size, BlockFacing back, out ReadOnlySpan<MeshVertex> vertices, out ReadOnlySpan<MeshVertex> lights)
    {
        vertices = lights = default;
        if ((uint)size >= 8 || (uint)back >= 6 || !_containersReady) return false;
        vertices = _containers.Clamps[size * 6 + (int)back];
        lights = _containers.ClampLights[size * 6 + (int)back];
        return vertices.Length > 0;
    }

    private readonly OreBuild _ore = new();
    private JobHandle _oreHandle;
    private bool _oreStarted, _oreReady;

    /// <summary>
    /// The lump of an ore chunk, variant <paramref name="variant"/> (any number; it wraps) with the crystals of grade band
    /// <paramref name="band"/> (<see cref="OreChunkModelLook.Band"/>), as a triangle list; false while the worker has not
    /// finished. Allocates nothing.
    /// </summary>
    public bool TryGetOreChunk(int variant, int band, out ReadOnlySpan<MeshVertex> vertices)
    {
        vertices = default;
        if (!_oreReady) return false;
        var look = _ore.Look;
        vertices = _ore.Results[(int)((uint)variant % look.Variants) * _ore.Bands + Math.Clamp(band, 0, _ore.Bands - 1)];
        return true;
    }

    private readonly DroneBuild _drone = new(look);
    private JobHandle _droneHandle;
    private bool _droneStarted, _droneReady;

    /// <summary>
    /// Says which design the work drone's lit parts are built for, so the worker builds them when a session starts and
    /// not when the first drone comes into view. One design at a time, as a session has one. Allocates nothing.
    /// </summary>
    public void PrepareDrone(HullDesign design)
    {
        // The worker reads the design it was started with: another one waits until that run is over.
        if (look.WorkDrone is null || ReferenceEquals(_drone.Design, design) || (_droneStarted && !_droneReady))
            return;
        _drone.Design = design;
        _droneStarted = _droneReady = false;
    }

    /// <summary>
    /// The lit parts of a work drone of <paramref name="design"/>, in the hull's frame: the tractor array's segments
    /// and the pods' strips (<see cref="PropulsionModels.BuildWorkDroneGlow"/>). False while the worker has not
    /// finished, and without a work drone look. Allocates nothing.
    /// </summary>
    public bool TryGetDroneGlow(HullDesign design, out ReadOnlySpan<MeshVertex> array, out ReadOnlySpan<MeshVertex> strips)
    {
        array = default;
        strips = default;
        PrepareDrone(design);
        if (!_droneReady || !ReferenceEquals(_drone.Design, design))
            return false;
        array = _drone.Array;
        strips = _drone.Strips;
        return true;
    }

    private sealed class DroneBuild(PropulsionLook look) : IJob
    {
        public HullDesign? Design;
        public MeshVertex[] Array = [], Strips = [];

        public void Run()
        {
            var array = new List<MeshVertex>();
            var arrayIndices = new List<uint>();
            var strips = new List<MeshVertex>();
            var stripIndices = new List<uint>();
            PropulsionModels.BuildWorkDroneGlow(Design!, look.WorkDrone!, array, arrayIndices, strips, stripIndices);
            Array = Soup(array, arrayIndices);
            Strips = Soup(strips, stripIndices);
        }
    }

    private sealed class OreBuild : IJob
    {
        public readonly OreChunkModelLook Look = OreChunkModelLook.Current;
        public readonly int Bands;
        public readonly MeshVertex[][] Results;

        public OreBuild()
        {
            Bands = Look.CrystalCounts.Length;
            Results = new MeshVertex[Look.Variants * Bands][];
        }

        public void Run()
        {
            for (var v = 0; v < Look.Variants; v++)
                for (var b = 0; b < Bands; b++)
                    Results[v * Bands + b] = OreChunkModels.Build(Look, v, Look.CrystalCounts[b]);
        }
    }

    private sealed class ContainerBuild(PropulsionLook look) : IJob
    {
        public readonly MeshVertex[][] Clamps = new MeshVertex[8 * 6][];
        public readonly MeshVertex[][] ClampLights = new MeshVertex[8 * 6][];
        public readonly int ResourceSlots = 1 + (look.Rack?.Galaxy.Length ?? 0);
        public readonly MeshVertex[][] Results = new MeshVertex[8 * (1 + (look.Rack?.Galaxy.Length ?? 0))][];
        public void Run()
        {
            var vertices = new List<MeshVertex>();
            var indices = new List<uint>();
            var lightVertices = new List<MeshVertex>();
            var lightIndices = new List<uint>();
            for (var i = 0; i < 8; i++)
            {
                var shape = look.Cargo.Sizes[i].Shape;
                var half = new Vector3(shape.X, shape.Y, shape.Z) * (look.Cargo.UnitSize * .5f);
                var box = new PartBox(Vector3.Zero, half, BlockFacing.Front, 1);
                for (var r = 0; r < ResourceSlots; r++)
                {
                    vertices.Clear(); indices.Clear();
                    if (look.Rack is { } rack)
                        PropulsionModels.ContainerModel(box, i, r - 1, rack, vertices, indices);
                    Results[i * ResourceSlots + r] = Soup(vertices, indices);
                }
                for (var face = 0; face < 6; face++)
                {
                    vertices.Clear(); indices.Clear(); lightVertices.Clear(); lightIndices.Clear();
                    if (look.Rack is { } clampLook)
                        PropulsionModels.ClampModel(shape, (BlockFacing)face, clampLook, look.Cargo, vertices, indices, lightVertices, lightIndices);
                    Clamps[i * 6 + face] = Soup(vertices, indices);
                    ClampLights[i * 6 + face] = Soup(lightVertices, lightIndices);
                }
            }
        }
    }

    /// <summary>Starts the workers and takes what they finished; call once a frame before drawing.</summary>
    public void Begin()
    {
        if (!_containersStarted) { _containerHandle = jobs.Schedule(_containers, 2); _containersStarted = true; }
        if (!_containersReady && jobs.IsComplete(_containerHandle)) _containersReady = true;
        if (!_oreStarted) { _oreHandle = jobs.Schedule(_ore, 2); _oreStarted = true; }
        if (!_oreReady && jobs.IsComplete(_oreHandle)) _oreReady = true;
        if (_drone.Design is not null && !_droneStarted) { _droneHandle = jobs.Schedule(_drone, 2); _droneStarted = true; }
        if (_droneStarted && !_droneReady && jobs.IsComplete(_droneHandle)) _droneReady = true;
    }

    /// <summary>An indexed mesh as the triangle list <see cref="SceneRenderer.AddTriangles"/> draws.</summary>
    internal static MeshVertex[] Soup(List<MeshVertex> vertices, List<uint> indices)
    {
        var soup = new MeshVertex[indices.Count];
        for (var k = 0; k < soup.Length; k++)
            soup[k] = vertices[(int)indices[k]];
        return soup;
    }
}
