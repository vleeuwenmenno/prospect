using System.Buffers;

namespace Prospect.Game.World;

/// <summary>
/// What a design's shield shell takes against what there is room for, as <see cref="GeometryAdmission.Measure"/>
/// works it out: the smooth shell of the intact hull, which every damaged hull falls back to when its own shell would
/// not fit. <paramref name="WorstBlock"/> and <paramref name="WorstSide"/> name a face only for the square measure
/// of an earlier measure and stay for its callers; the smooth measure names none (-1).
/// </summary>
/// <param name="Vertices">The vertices the shell takes.</param>
/// <param name="Limit">The vertices there is room for.</param>
/// <param name="WorstBlock">The block whose face can take most, or -1.</param>
/// <param name="WorstSide">That face, numbered as <see cref="HullDesign.ExteriorFaces"/> numbers faces, or -1.</param>
/// <param name="WorstVertices">What that face can take.</param>
public readonly record struct SurfaceUsage(long Vertices, int Limit, int WorstBlock, int WorstSide, long WorstVertices)
{
    /// <summary>The indices the shell takes, three a triangle.</summary>
    public long Indices { get; init; }

    /// <summary>The indices there is room for.</summary>
    public int IndexLimit { get; init; } = GeometryAdmission.MaxIndices;

    /// <summary>Why the builder stopped short of a shell, or null when it built one.</summary>
    public string? Overflow { get; init; }

    /// <summary>Whether the design is admitted.</summary>
    public bool Fits => Overflow is null && Vertices <= Limit && Indices <= IndexLimit;
}

/// <summary>
/// Shared admission of a design's shield: the smooth shell of the intact hull (<see cref="ShieldSurface"/>) must fit
/// the client's storage, and is kept with the design as the shell every damaged hull of it can fall back to.
/// </summary>
public static class GeometryAdmission
{
    /// <summary>Compiled storage capacity in distinct vertices; content may reduce it. Indices fit 16 bits.</summary>
    public const int MaxVertices = 32768;

    /// <summary>Compiled storage capacity in indices, three a triangle; content may reduce it.</summary>
    public const int MaxIndices = 196608;
    /// <summary>
    /// The most blocks a design admitted for its shield may have: thirty-six vertices a block, as the square shell
    /// had, kept as the bound on per-block runtime caches and on admission's work.
    /// </summary>
    public const int MaxBlocks = MaxVertices / 36;
    /// <summary>How far the shell stands off the blocks, in block sizes, shared with the shell builder.</summary>
    public const float Margin = 0.3f;

    /// <summary>Rejects before constructing per-block runtime caches.</summary>
    public static void Count(int count, DesignLimits limits)
    {
        if (count < 1 || (long)count * 36 > limits.SurfaceVertices || 6L * count * count > limits.GeometryPairTests)
            throw new InvalidDataException("Design exceeds surface storage or geometry work budget.");
    }

    /// <summary>
    /// Admits a design's shield: builds the smooth shell of the intact hull, refuses the design when it does not fit
    /// or the builder runs out of room, and keeps the shell with the design. A damaged hull's own shell is built
    /// later, off the frame; when that one would not fit, the hull keeps this one, which encloses whatever is left
    /// of it. The message says how much it needs; <see cref="Measure"/> gives the same figures without throwing.
    /// Takes milliseconds: never call it from a frame or a tick.
    /// </summary>
    public static void Validate(HullDesign design, DesignLimits limits) => Validate(design, limits.SurfaceVertices, limits.Shield, limits.SurfaceIndices);

    /// <summary>As <see cref="Validate(HullDesign, DesignLimits)"/>, with the room and shape given.</summary>
    public static void Validate(HullDesign design, int maxVertices = MaxVertices, ShellShape? shape = null, int maxIndices = MaxIndices)
    {
        if (design.BlockCount > MaxBlocks)
            throw new InvalidDataException("Design has too many blocks for its shield.");
        var usage = Measure(design, maxVertices, shape, maxIndices);
        if (usage.Fits)
            return;
        throw new InvalidDataException(usage.Overflow switch
        {
            null when usage.Vertices > usage.Limit => $"Design exceeds the shield surface budget: it needs {usage.Vertices} of {usage.Limit} vertices.",
            null => $"Design exceeds the shield surface budget: it needs {usage.Indices} of {usage.IndexLimit} indices.",
            "vertices" => $"Design exceeds the shield surface budget: it needs more than {usage.Limit} vertices.",
            "indices" => $"Design exceeds the shield surface budget: it needs more than {usage.IndexLimit} indices.",
            var overflow => $"Design's shield needs too much work to build: it ran out of {overflow}.",
        });
    }

    /// <summary>
    /// The vertices and indices of the intact hull's smooth shell against <paramref name="maxVertices"/> and
    /// <paramref name="maxIndices"/>. When both fit, the shell is kept with the design, vertices and indices together
    /// (<see cref="HullDesign.IntactShell"/>), so nothing builds it again. Past the compiled room only that it is over
    /// is known. A part design is asked without building its shell: the figures are the most its shell can take
    /// whatever parts are lost, only its spacing is kept (<see cref="HullDesign.ShellStep"/>), and whoever draws it
    /// calls <see cref="Shell"/>. The answer depends on the solids, the shape, the grid and the room alone, never on
    /// the machine or its load.
    /// </summary>
    public static SurfaceUsage Measure(HullDesign design, int maxVertices = MaxVertices, ShellShape? shape = null, int maxIndices = MaxIndices)
    {
        if (design.BlockCount > MaxBlocks)
            return new SurfaceUsage(0, maxVertices, -1, -1, 0) { IndexLimit = maxIndices, Overflow = "blocks" };
        var form = shape ?? ShellShape.Default;
        if (design.Parts is { } tree)
            return PartShell.Measure(design, tree.Catalog.ShieldGrid, maxVertices, maxIndices, form);
        return ShieldSurface.WithShared((design, maxVertices, maxIndices, form), static (builder, state) =>
        {
            var (hull, limit, indexLimit, form) = state;
            var built = builder.Build(hull, hull.FullSet, form, Scratch, ScratchIndices, out var indices);
            var work = builder.Work;
            if (built < 0)
            {
                var overflow = work.Overflow ?? "indices";
                return new SurfaceUsage(overflow == "vertices" ? MaxVertices + 1 : work.Vertices, limit, -1, -1, 0)
                {
                    Indices = overflow == "indices" ? MaxIndices + 1 : work.Indices,
                    IndexLimit = indexLimit,
                    Overflow = overflow,
                };
            }

            var usage = new SurfaceUsage(built, limit, -1, -1, 0) { Indices = indices, IndexLimit = indexLimit };
            if (usage.Fits)
                hull.Admit(Scratch.AsSpan(0, built).ToArray(), ScratchIndices.AsSpan(0, indices).ToArray(), form);
            return usage;
        });
    }

    /// <summary>
    /// Builds the intact shell of an admitted part design and keeps it with the design, for whoever draws it: a
    /// client, on a worker, before a hull of the design is shown. Admission keeps only the spacing, so a server never
    /// builds or holds a triangle. Does nothing for a block design, an unadmitted one, or one that has its shell.
    /// False when the shell could not be built, which the spacing admission chose rules out for the room it chose
    /// it for. Takes tens of milliseconds: never call it from a frame or a tick.
    /// </summary>
    public static bool Shell(HullDesign design)
    {
        if (design.Parts is not { } tree || !design.ShieldAdmitted || !design.IntactShell.IsEmpty)
            return true;
        var builder = PartShell.Rent();
        var vertices = ArrayPool<ShellVertex>.Shared.Rent(MaxVertices);
        var indices = ArrayPool<ushort>.Shared.Rent(MaxIndices);
        try
        {
            var count = builder.Build(design.Colliders.Span, design.FullSet, design.ShellShape, vertices.AsSpan(0, MaxVertices),
                indices.AsSpan(0, MaxIndices), out var used, design.ShellStep, tree.Catalog.ShieldGrid, admitted: true);
            if (count <= 0)
                return false;
            design.Admit(vertices.AsSpan(0, count).ToArray(), indices.AsSpan(0, used).ToArray(), design.ShellShape, design.ShellStep);
            return true;
        }
        finally
        {
            ArrayPool<ShellVertex>.Shared.Return(vertices);
            ArrayPool<ushort>.Shared.Return(indices);
            PartShell.Return(builder);
        }
    }

    /// <summary>How many part designs' admissions were worked out, not read back from an earlier one of the same solids.</summary>
    internal static long PartShellsWorked => PartShell.Worked;

    // Admission of a part design is one question: does its shell fit whatever is lost, and at which spacing. The
    // answer is a function of the solids, the shape, the grid and the room, so it is kept by those and nothing of
    // the shell is: one local game asks it of the same solids from a file, the server's bytes and the download, and
    // a client that sends one design again and again, refused or not, costs a comparison. No lock is held while an
    // answer is worked out: each admission has a builder of its own, so one design never waits for another's.
    private static class PartShell
    {
        private sealed record Answer(PartShieldGrid Grid, int VertexLimit, int IndexLimit, ShellShape Shape,
            HullCollider[] Boxes, float Step, int Vertices, int Indices, string? Overflow);

        // Held only to take or put back a builder and to write an answer: a few instructions, never a build.
        private static readonly object Gate = new();
        private static readonly PartShieldSurface?[] Idle = new PartShieldSurface[2];
        private static readonly Answer?[] Recent = new Answer[64];
        private static int _next;
        private static long _worked;

        internal static long Worked => Interlocked.Read(ref _worked);

        internal static PartShieldSurface Rent()
        {
            lock (Gate)
            {
                for (var i = 0; i < Idle.Length; i++)
                {
                    if (Idle[i] is not { } builder) continue;
                    Idle[i] = null;
                    return builder;
                }
            }
            return new PartShieldSurface();
        }

        internal static void Return(PartShieldSurface builder)
        {
            lock (Gate)
            {
                for (var i = 0; i < Idle.Length; i++)
                {
                    if (Idle[i] is not null) continue;
                    Idle[i] = builder;
                    return;
                }
            }
        }

        private static Answer? Find(ReadOnlySpan<HullCollider> boxes, PartShieldGrid grid, int vertices, int indices, ShellShape shape)
        {
            foreach (ref var slot in Recent.AsSpan())
            {
                var answer = Volatile.Read(ref slot);
                if (answer is not null && answer.Shape == shape && answer.VertexLimit == vertices && answer.IndexLimit == indices
                    && answer.Grid.Tiles == grid.Tiles && answer.Grid.References == grid.References
                    && answer.Grid.Steps.AsSpan().SequenceEqual(grid.Steps.AsSpan()) && boxes.SequenceEqual(answer.Boxes))
                    return answer;
            }
            return null;
        }

        internal static SurfaceUsage Measure(HullDesign design, PartShieldGrid grid, int vertices, int indices, ShellShape shape)
        {
            var boxes = design.Colliders.Span;
            var answer = Find(boxes, grid, vertices, indices, shape);
            if (answer is null)
            {
                var builder = Rent();
                try
                {
                    var step = builder.Fit(boxes, shape, vertices, indices, 0, grid);
                    var work = builder.Work;
                    answer = new Answer(grid, vertices, indices, shape, boxes.ToArray(), step, work.Vertices, work.Indices,
                        step > 0 ? null : work.Overflow ?? "grid spacing");
                }
                finally
                {
                    Return(builder);
                }

                Interlocked.Increment(ref _worked);
                // Two workers that asked the same question at once both keep their answer; they are the same.
                lock (Gate)
                {
                    Volatile.Write(ref Recent[_next], answer);
                    _next = (_next + 1) % Recent.Length;
                }
            }

            if (answer.Overflow is not null)
                return new SurfaceUsage(0, vertices, -1, -1, 0) { IndexLimit = indices, Overflow = answer.Overflow };
            // A design that was admitted before keeps the triangles a client built for it.
            if (!(design.ShieldAdmitted && design.ShellShape == shape && design.ShellStep == answer.Step))
                design.Admit([], [], shape, answer.Step);
            return new SurfaceUsage(answer.Vertices, vertices, -1, -1, 0) { Indices = answer.Indices, IndexLimit = indices };
        }
    }

    // Written only under the shared builder's lock.
    private static readonly ShellVertex[] Scratch = new ShellVertex[MaxVertices];
    private static readonly ushort[] ScratchIndices = new ushort[MaxIndices];
}
