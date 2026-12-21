using System.Numerics;
using Brutal.Concurrency.Jobs;
using Prospect.Engine.Jobs;
using Prospect.Game.World;

namespace Prospect.Client.Render;

/// <summary>
/// A resolved catalogue key and a rigid pose in the ship's frame, in metres. <paramref name="Covered"/> says the part
/// sits under a closed bay's cover (<see cref="PartCovers"/>): it keeps its place in the list, so indices still name
/// the tree's parts, and is not drawn. <paramref name="Crack"/> is zero for a whole part, else the seed of the
/// fractures it is drawn with (<see cref="CrackSeed"/>). <paramref name="Index"/> is its place in the tree, and
/// <paramref name="Dents"/> where its dents start in the frame's records (<see cref="DentRecord"/>), zero for none,
/// below zero for a part drawn bent from its ordinary model rather than its finer one.
/// </summary>
internal readonly record struct ShipPartDraw(ResolvedPart Part, Vector3 Position, Quaternion Rotation, bool Covered = false, float Crack = 0f, int Index = 0, int Dents = 0)
{
    /// <summary>
    /// The seed of a cracked part's fractures, above 0 and at most 1: from its place in the tree alone, so every player
    /// sees the same and two of a kind on one ship crack in their own ways.
    /// </summary>
    internal static float CrackSeed(int part) => ((uint)(part + 1) * 2654435761u % 1000u + 1u) / 1000f;

    /// <summary>Use the tree's canonical order for selection and hover indices.</summary>
    internal static ShipPartDraw From(PartTree tree, int index)
        => From(tree.Resolved[index], tree.Poses[index]) with { Covered = PartCovers.Over(tree, index) >= 0, Index = index };

    internal static ShipPartDraw From(ResolvedPart part, in PartPose p)
    {
        // The columns of the pose are the rows of a row-vector matrix.
        var m = new Matrix4x4((float)p.X.X, (float)p.X.Y, (float)p.X.Z, 0, (float)p.Y.X, (float)p.Y.Y, (float)p.Y.Z, 0,
            (float)p.Z.X, (float)p.Z.Y, (float)p.Z.Z, 0, 0, 0, 0, 1);
        return new(part, p.Origin.RelativeTo(default), Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m)));
    }
}

/// <summary>
/// One catalogue and look revision per cache. Within it, definition identity includes id and size; a model is that
/// of a definition at a length with the choices that show on it (<see cref="ResolvedPart.Look"/>: a bay with its
/// cover closed is another model than the same bay open, a laser in another action group is not). Poses, including symmetry copies, are rigid transforms in this format. A slot is pinned until
/// every frame that drew it has retired. A dented part is drawn from a finer copy of its model
/// (<see cref="PartMeshRefiner"/>), built when it is first needed and kept in slots of its own, so that no number of
/// dented ships takes a whole part's model away.
/// </summary>
internal sealed class ShipPartMeshes(JobSystem jobs, PartCatalog catalog, ShipPartLook look, Action<int, MeshData> upload, int capacity = ShipPartMeshes.Capacity, int fine = ShipPartMeshes.FineCapacity)
{
    internal const int Capacity = 128;

    /// <summary>Fine models kept beside the ordinary ones; past them a dented part bends its ordinary model.</summary>
    internal const int FineCapacity = 64;

    // Fine models built at once: each is a few hundred kilobytes to hand over in the one frame that takes them.
    private const int FineAtOnce = 4;
    private struct Entry
    {
        internal ResolvedPart Part;
        internal long Last;
        internal int Frames;
        internal bool Pending, Ready;
    }

    private readonly Entry[] _entries = new Entry[capacity + fine];
    private readonly Build _build = new(catalog, look);
    private JobHandle _handle;
    private bool _busy;
    private int _bit;
    private long _time;

    // Only the fence for this particular slot is known to have passed. Skipped frames need no special handling.
    internal void Begin(int frame)
    {
        _bit = 1 << frame;
        _time++;
        foreach (ref var entry in _entries.AsSpan()) entry.Frames &= ~_bit;
        if (!_busy || !jobs.IsComplete(_handle)) return;
        _busy = false;
        for (var i = 0; i < _build.Count; i++)
        {
            var slot = _build.Slots[i];
            ref var entry = ref _entries[slot];
            var mesh = _build.Results[i]!;
            entry.Pending = false;
            entry.Ready = mesh.Indices.Count > 0;
            if (entry.Ready) upload(slot, mesh);
            _build.Results[i] = null;
        }
        _build.Count = _build.Fines = 0;
    }

    /// <summary>The slot of a part's model, or of its finer copy; -1 while it is still being built.</summary>
    internal int Find(in ResolvedPart part, bool fine = false)
    {
        int free = -1;
        for (int i = fine ? capacity : 0; i < (fine ? _entries.Length : capacity); i++)
        {
            ref var entry = ref _entries[i];
            if (ReferenceEquals(entry.Part.Definition, part.Definition) && entry.Part.Steps == part.Steps && entry.Part.Look == part.Look)
            {
                entry.Last = _time;
                if (!entry.Ready) return -1;
                entry.Frames |= _bit;
                return i;
            }
            // An empty slot is taken before any model is given up: a model asked for ahead of its first draw
            // (ShipPartRenderer.Want) was otherwise the least recently used and the first to go.
            if (!entry.Pending && entry.Frames == 0 && (free < 0 || Age(in entry) < Age(in _entries[free]))) free = i;
        }
        if (free >= 0 && !_busy && _build.Count < _build.Slots.Length && (!fine || _build.Fines < FineAtOnce))
        {
            if (fine) _build.Fines++;
            _build.Fine[_build.Count] = fine;
            _entries[free] = new Entry { Last = _time, Part = part, Pending = true };
            _build.Slots[_build.Count] = free;
            _build.Parts[_build.Count++] = part;
        }
        return -1;
    }

    // When a slot was last used, for the choice of one to give up; a slot that holds nothing comes before all.
    private static long Age(in Entry entry) => entry.Part.Definition is null ? long.MinValue : entry.Last;

    /// <summary>
    /// The finished model of the same part that is nearest: with the same look before any other, then the nearest
    /// length. -1 with none. Drawn while the right model is still being built, so that a part whose length is dragged
    /// or whose option is changed never blinks out.
    /// </summary>
    internal int Nearest(in ResolvedPart part)
    {
        int best = -1;
        long least = long.MaxValue;
        for (int i = 0; i < capacity; i++)
        {
            ref readonly var entry = ref _entries[i];
            if (!entry.Ready || !ReferenceEquals(entry.Part.Definition, part.Definition)) continue;
            long distance = Math.Abs(entry.Part.Steps - part.Steps) + (entry.Part.Look == part.Look ? 0L : 1L << 32);
            if (distance >= least) continue;
            least = distance;
            best = i;
        }
        if (best < 0) return -1;
        _entries[best].Last = _time;
        _entries[best].Frames |= _bit;
        return best;
    }

    internal void Flush()
    {
        if (_busy || _build.Count == 0) return;
        _handle = jobs.Schedule(_build, 2);
        _busy = true;
    }

    private sealed class Build(PartCatalog catalog, ShipPartLook look) : IJob
    {
        private readonly PartMeshRefiner _refiner = new();
        internal int Count, Fines;
        internal readonly int[] Slots = new int[16];
        internal readonly bool[] Fine = new bool[16];
        internal readonly ResolvedPart[] Parts = new ResolvedPart[16];
        internal readonly MeshData?[] Results = new MeshData?[16];

        public void Run()
        {
            for (int i = 0; i < Count; i++)
            {
                var mesh = Results[i] = new MeshData();
                PropulsionModels.BuildShipPart(Parts[i], catalog.Sizes, look, mesh.Vertices, mesh.Indices);
                if (Fine[i])
                    _refiner.Refine(mesh, look.Dents.Fineness * catalog.Sizes[Parts[i].Definition.Size].WidthMm / 1000f, look.Dents.Triangles);
            }
        }
    }
}
