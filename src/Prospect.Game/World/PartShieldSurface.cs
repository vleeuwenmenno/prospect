using System.Collections.Immutable;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Prospect.Game.World;

/// <summary>Successive grid spacings in metres and the work allowed at each spacing.</summary>
public sealed record PartShieldGrid(ImmutableArray<float> Steps, int Tiles, int References)
{
    /// <summary>The finest spacing a grid may have, in metres: a third of a metre keeps the interpolation inside the margin.</summary>
    internal const float MinStep = 1f / 3;

    // At 16 m all negative samples of the shipped designs lie in [-7,7]^3. Even seven edges
    // and twelve triangles per incident cell fit. Smaller catalogues may stop sooner.
    internal static readonly PartShieldGrid Default = new(
        [MinStep, 0.5f, 2f / 3, 0.8f, 1, 1.25f, 1.5f, 2, 3, 4, 6, 8, 12, 16], 4096, 24576);

    internal void Validate()
    {
        if (Tiles is < 1 or > 4096 || References is < 1 or > 24576 || Steps.IsDefaultOrEmpty || Steps.Length > 16)
            throw new InvalidDataException("Invalid part shield work limits.");
        float previous = 0;
        foreach (var step in Steps)
        {
            if (!(step > previous && step >= MinStep && step <= 16))
                throw new InvalidDataException("Invalid part shield grid spacing.");
            previous = step;
        }
    }
}

/// <summary>
/// A worker's reusable shield builder for the oriented boxes of a part design. Units are metres, as for
/// <see cref="PartHull"/>'s one-metre carrier. The pivot anchors the grid even when a whole end is lost.
/// Only the client draws and queries the triangles. Collision continues to read the solids.
/// </summary>
public sealed class PartShieldSurface
{
    // Four cells to a tile. Keep samples, including the shared boundary, for the last design on this worker.
    // Bound both storage and sampling work even if every box of a tree lies over the same point.
    private const int Side = 4, Row = Side + 1, Layer = Row * Row;
    private sealed class Tile
    {
        public readonly List<int> Boxes = [];
        // Taken by the first sampling: a builder that only answers admission never samples a tile.
        public float[] Values = [];
    }

    private readonly record struct Point(int X, int Y, int Z)
    {
        public Point Corner(int bits) => new(X + (bits & 1), Y + (bits >> 1 & 1), Z + (bits >> 2 & 1));
        public Vector3 At(float step) => new(X * step, Y * step, Z * step);
    }

    private readonly List<Tile> _pool = [];
    private readonly Dictionary<Point, Tile> _tiles = [];
    private readonly Dictionary<(Point Low, int Direction), int> _edges = [];
    private readonly sbyte[] _directions = new sbyte[GeometryAdmission.MaxVertices];
    private readonly HashSet<long> _lines = [];
    private HullCollider[] _boxes = [];
    private Vector3[] _offsets = [];
    private ulong[] _previous = [];
    private ShellShape _shape;

    // What the builder holds from its last call. Seated: the tiles and boxes are those of Step for the key below.
    // Preflighted: every damage state of them was bounded against the limits (Fits), not only seated on trust.
    // Complete: every tile's samples are those of the alive set in _previous.
    private bool _seated, _preflighted, _complete;
    private int _vertexLimit, _indexLimit;
    private float _minimumStep;
    private PartShieldGrid _grid = PartShieldGrid.Default;

    /// <summary>Grid spacing used by the last attempt, in metres.</summary>
    public float Step { get; private set; }

    /// <summary>The last attempt's work, including the reason for a refusal.</summary>
    public ShellWork Work => _work;
    private ShellWork _work;

    /// <summary>Bounds in the hull's frame, zero on refusal or an empty result.</summary>
    public (Vector3 Low, Vector3 High) Bounds { get; private set; }

    /// <summary>
    /// Leaves the quick refusal of a spacing out, so that every spacing goes through the whole preflight. The answer
    /// is the same either way; the tests hold that by asking both.
    /// </summary>
    internal bool Exhaustive { get; set; }

    /// <summary>
    /// Admission's whole question, answered without a triangle: the finest spacing of <paramref name="grid"/>, not
    /// under <paramref name="minimumStep"/>, at which the shell of these solids fits <paramref name="vertexLimit"/>
    /// and <paramref name="indexLimit"/> whatever parts are lost, or -1 with the reason in <see cref="Work"/>. On
    /// success <see cref="Work"/> has the vertices and indices the worst damage state can take. The answer depends on
    /// the solids, the shape, the grid and the two limits alone, so every machine gives the same one.
    /// </summary>
    public float Fit(ReadOnlySpan<HullCollider> solids, ShellShape shape, int vertexLimit, int indexLimit, float minimumStep = 0, PartShieldGrid? grid = null)
    {
        if (!shape.IsValid) throw new ArgumentOutOfRangeException(nameof(shape));
        foreach (ref readonly var box in solids)
            if (box.Shape != BlockShape.Box)
                throw new ArgumentException("Expected boxes.");
        Bounds = default;
        _work = default;
        vertexLimit = Math.Clamp(vertexLimit, 0, GeometryAdmission.MaxVertices);
        indexLimit = Math.Clamp(indexLimit, 0, GeometryAdmission.MaxIndices);
        grid ??= PartShieldGrid.Default;
        if (Holds(solids, shape, vertexLimit, indexLimit, minimumStep, grid) && _preflighted)
            return Step;

        _seated = _preflighted = _complete = false;
        _grid = grid;
        _minimumStep = minimumStep;
        _vertexLimit = vertexLimit;
        _indexLimit = indexLimit;
        _shape = shape;
        Keep(solids, shape);
        foreach (var step in grid.Steps)
        {
            if (step < minimumStep) continue;
            _work = default;
            Step = step;
            var (square, radius, guard, clamp) = Bands(shape, step);
            _tiles.Clear();
            _work.Overflow = Index(solids, square, Math.Max(radius + shape.Blend, guard) + clamp + 0.001f);
            if (_work.Overflow != null) continue;
            // A spacing far too fine is refused by counting lines, a fraction of the work of the pass below.
            if (!Exhaustive && Crossings(solids, step, vertexLimit) > vertexLimit)
            {
                _work.Overflow = "vertices";
                continue;
            }
            if (!Fits(square, radius, guard, vertexLimit, indexLimit)) continue;
            _seated = _preflighted = true;
            return step;
        }

        _work.Overflow ??= "grid spacing";
        return -1;
    }

    /// <summary>
    /// Returns a vertex count or -1 with zero indices on refusal.
    /// Only use the spans on success. The grid depends on the design, shape and output budgets alone.
    /// One bit per owner, including owners with more than one box. With <paramref name="admitted"/> the spacing is
    /// exactly <paramref name="minimumStep"/>, the one <see cref="Fit"/> gave the design when it was admitted, and
    /// its preflight is not run again: only admission may choose a level, and a hull's damage never does.
    /// </summary>
    public int Build(ReadOnlySpan<HullCollider> solids, ReadOnlySpan<ulong> alive, ShellShape shape,
        Span<ShellVertex> vertices, Span<ushort> indices, out int indexCount, float minimumStep = 0, PartShieldGrid? grid = null, bool admitted = false)
    {
        if (!shape.IsValid) throw new ArgumentOutOfRangeException(nameof(shape));
        indexCount = 0;
        foreach (ref readonly var box in solids)
            if (box.Shape != BlockShape.Box || (uint)box.Owner / 64 >= alive.Length)
                throw new ArgumentException("Expected boxes and an alive bit for every owner.");
        if (admitted && !(minimumStep > 0))
            throw new ArgumentOutOfRangeException(nameof(minimumStep), "An admitted shell names the spacing it was admitted at.");

        vertices = vertices[..Math.Min(vertices.Length, GeometryAdmission.MaxVertices)];
        indices = indices[..Math.Min(indices.Length, GeometryAdmission.MaxIndices)];
        grid ??= PartShieldGrid.Default;
        var held = Holds(solids, shape, vertices.Length, indices.Length, minimumStep, grid) && (admitted || _preflighted);
        var reuse = held && _complete;
        _complete = false;
        if (held)
        {
            Bounds = default;
            _work = default;
        }
        else if (admitted)
        {
            if (!Seat(solids, shape, vertices.Length, indices.Length, minimumStep, grid)) return -1;
        }
        else if (Fit(solids, shape, vertices.Length, indices.Length, minimumStep, grid) < 0)
        {
            return -1;
        }

        {
            var step = Step;
            var (square, radius, guard, clamp) = Bands(shape, step);
            _edges.Clear();
            var mesh = new Mesh(vertices, indices, _edges, _directions, step);
            foreach (var (origin, tile) in _tiles)
            {
                if (!reuse || Changed(tile, alive))
                    Sample(tile, origin, alive, square, radius, guard, clamp);
                if (!mesh.Emit(tile.Values, origin))
                {
                    _work.Overflow = mesh.Error;
                    break;
                }
            }
            // Only the design preflight may choose a level. Never retry based on damage.
            if (_work.Overflow != null) return -1;
            if (mesh.Count > 0) Bounds = mesh.Finish();
            if (_previous.Length != alive.Length) _previous = new ulong[alive.Length];
            alive.CopyTo(_previous);
            _complete = true;
            indexCount = _work.Indices = mesh.Indices;
            _work.Vertices = mesh.Count;
            return mesh.Count;
        }
    }

    /// <summary>Whether the tiles held are those of this question: the same solids, shape, grid, limits and spacing.</summary>
    private bool Holds(ReadOnlySpan<HullCollider> solids, ShellShape shape, int vertexLimit, int indexLimit, float minimumStep, PartShieldGrid grid) =>
        _seated && ReferenceEquals(grid, _grid) && _shape == shape && _vertexLimit == vertexLimit && _indexLimit == indexLimit
        && (_minimumStep == minimumStep || Step == minimumStep) && solids.SequenceEqual(_boxes);

    /// <summary>
    /// Lays the solids out at exactly <paramref name="step"/> without bounding their damage states: for a design
    /// admission already gave that spacing. False, with the reason in <see cref="Work"/>, when the grid's work limits
    /// refuse it, which they do not for the spacing admission chose under the same grid.
    /// </summary>
    private bool Seat(ReadOnlySpan<HullCollider> solids, ShellShape shape, int vertexLimit, int indexLimit, float step, PartShieldGrid grid)
    {
        Bounds = default;
        _work = default;
        _seated = _preflighted = false;
        _grid = grid;
        _minimumStep = step;
        _vertexLimit = vertexLimit;
        _indexLimit = indexLimit;
        _shape = shape;
        Step = step;
        Keep(solids, shape);
        var (square, radius, guard, clamp) = Bands(shape, step);
        _tiles.Clear();
        _work.Overflow = Index(solids, square, Math.Max(radius + shape.Blend, guard) + clamp + 0.001f);
        _seated = _work.Overflow == null;
        return _seated;
    }

    /// <summary>The distances a spacing works with: the square growth, the closing radius, the guard and the clamp.</summary>
    private static (float Square, float Radius, float Guard, float Clamp) Bands(ShellShape shape, float step) => (
        GeometryAdmission.Margin * (1 - shape.Roundness),
        GeometryAdmission.Margin * shape.Roundness + shape.Blend,
        // The interpolation of distance to the original boxes exceeds that distance by at most
        // sqrt(3) h/2 (weighted RMS distance to the corners). Include its sublevel too, so even a
        // millimetre tip stays inside on coarse grids. At full detail this lies inside the 0.3 m offset.
        0.87f * step + 0.008f,
        1.74f * step);

    /// <summary>Copies the solids and turns the blend ball into each one's frame; neither depends on the spacing.</summary>
    private void Keep(ReadOnlySpan<HullCollider> solids, ShellShape shape)
    {
        if (_boxes.Length != solids.Length)
        {
            _boxes = new HullCollider[solids.Length];
            _offsets = new Vector3[solids.Length * Ball.Length];
        }
        solids.CopyTo(_boxes);
        for (int i = 0; i < solids.Length; i++)
            for (int j = 1; j < Ball.Length; j++)
                _offsets[i * Ball.Length + j] = solids[i].Local(Ball[j] * shape.Blend);
    }

    // Beyond this band a box cannot lower even the clamped distance at any point of the blend ball.
    // Thus neighbouring tiles compute identical shared samples, regardless of their other boxes.
    private string? Index(ReadOnlySpan<HullCollider> solids, float square, float reach)
    {
        int references = 0;
        int TileAt(float x) => Side * (int)MathF.Floor(x / (Side * Step));
        for (int i = 0; i < solids.Length; i++)
        {
            ref readonly var box = ref solids[i];
            var half = BoxCollision.OrientedBounds(box.Half + new Vector3(square), box.Orientation) + new Vector3(reach);
            var lo = box.Center - half;
            var hi = box.Center + half;
            for (int z = TileAt(lo.Z); z <= TileAt(hi.Z); z += Side)
                for (int y = TileAt(lo.Y); y <= TileAt(hi.Y); y += Side)
                    for (int x = TileAt(lo.X); x <= TileAt(hi.X); x += Side)
                    {
                        if (++references > _grid.References) return "box references";
                        var key = new Point(x, y, z);
                        if (!_tiles.TryGetValue(key, out var tile))
                        {
                            if (_tiles.Count == _grid.Tiles) return "tiles";
                            if (_pool.Count == _tiles.Count) _pool.Add(new Tile());
                            tile = _pool[_tiles.Count];
                            tile.Boxes.Clear();
                            _tiles.Add(key, tile);
                        }
                        tile.Boxes.Add(i);
                    }
        }
        return null;
    }

    // Bound every damage state before consulting alive. A sample's sign is the OR of the boxes
    // covering it. When several boxes can close a gap together, treat its sign as independent.
    // Equal, unambiguous sets therefore never cut an edge. Count each grid edge at its low end.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private bool Fits(float square, float radius, float guard, int vertices, int indices)
    {
        Span<UInt128> signs = stackalloc UInt128[Layer * Row];
        int room = vertices, indexRoom = indices;

        foreach (var (origin, tile) in _tiles)
        {
            int slot = 0;
            for (int z = 0; z < Row; z++)
                for (int y = 0; y < Row; y++)
                    for (int x = 0; x < Row; x++)
                        signs[slot++] = Covering(tile, new Point(origin.X + x, origin.Y + y, origin.Z + z).At(Step), square, radius, guard);

            // A single state must apply across the tile. For a few contributors take the
            // worst counts over their subsets instead of charging every possible cut at once.
            UInt128 used = 0;
            foreach (var sign in signs)
                if (sign != UInt128.MaxValue) used |= sign;
            if (used == 0 && !signs.Contains(UInt128.MaxValue)) continue;
            int maxVertices = 0, maxIndices = 0;
            bool enumerate = UInt128.PopCount(used) <= 4;
            UInt128 subset = used;
            do
            {
                var (v, m) = CountCuts(signs, subset, enumerate);
                maxVertices = Math.Max(maxVertices, v);
                maxIndices = Math.Max(maxIndices, m);
                if (!enumerate || subset == 0) break;
                subset = (subset - 1) & used;
            } while (true);
            vertices -= maxVertices;
            indices -= maxIndices;
            if (vertices < 0 || indices < 0)
            {
                _work.Overflow = vertices < 0 ? "vertices" : "indices";
                return false;
            }
        }
        _work.Vertices = room - vertices;
        _work.Indices = indexRoom - indices;
        return true;
    }

    // The seven edges of a cell from its low corner, as lattice lines: the way a line runs, two lattice vectors
    // that reach every line of that way from the origin, and the two whole-number functions that number a line.
    private static readonly (Vector3 Along, Vector3 A, Vector3 B, Vector3 U, Vector3 V)[] Runs =
    [
        (new(1, 0, 0), new(0, 1, 0), new(0, 0, 1), new(0, 1, 0), new(0, 0, 1)),
        (new(0, 1, 0), new(1, 0, 0), new(0, 0, 1), new(1, 0, 0), new(0, 0, 1)),
        (new(0, 0, 1), new(1, 0, 0), new(0, 1, 0), new(1, 0, 0), new(0, 1, 0)),
        (new(1, 1, 0), new(1, 0, 0), new(0, 0, 1), new(1, -1, 0), new(0, 0, 1)),
        (new(1, 0, 1), new(1, 0, 0), new(0, 1, 0), new(1, 0, -1), new(0, 1, 0)),
        (new(0, 1, 1), new(0, 1, 0), new(1, 0, 0), new(0, 1, -1), new(1, 0, 0)),
        (new(1, 1, 1), new(1, 0, 0), new(1, 1, 0), new(1, -1, 0), new(0, 1, -1)),
    ];

    // The most line and box pairs one spacing is tried against. A count, never a time: every machine stops at the
    // same pair, and a design of long thin rods laid askew cannot buy more work than this.
    private const int CrossingTests = 1 << 17;

    /// <summary>
    /// A number <see cref="Fits"/> charges at least, in vertices, found without sampling: the lattice lines along a
    /// cell's edges that pass through a solid. A line through a solid has a lattice point within half its spacing of
    /// the solid, which is inside the guard (0.87 of the step and more against 0.866 for the longest edge), so the
    /// preflight sees a covered sample on it; followed either way the line leaves every solid's band, so it has an
    /// edge from a covered sample to a bare one in each direction. <see cref="CountCuts"/> charges a vertex for each
    /// such edge at the cell whose low corner it starts from, whatever is lost, and the tile of that cell exists:
    /// the covered end lies well inside the reach <see cref="Index"/> lays a solid's tiles out by. Two edges a line
    /// are counted, one for the cell diagonal, whose bare low corner is too near the end of that reach to rely on.
    /// A spacing whose count is over the room cannot fit, so leaving it out never changes the spacing chosen.
    /// Stops at <paramref name="enough"/>; the solids are taken two millimetres smaller, far more than rounding.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal int Crossings(ReadOnlySpan<HullCollider> solids, float step, int enough)
    {
        int total = 0, tests = 0;
        for (int r = 0; r < Runs.Length; r++)
        {
            ref readonly var run = ref Runs[r];
            int weight = r == Runs.Length - 1 ? 1 : 2;
            _lines.Clear();
            foreach (ref readonly var box in solids)
            {
                var half = box.Half - new Vector3(0.002f);
                if (half.X < 0 || half.Y < 0 || half.Z < 0) continue;
                // Every line through the solid is numbered within the solid's own bounds.
                var bounds = BoxCollision.OrientedBounds(half, box.Orientation);
                float u = Vector3.Dot(box.Center, run.U), du = Vector3.Dot(bounds, Vector3.Abs(run.U));
                float v = Vector3.Dot(box.Center, run.V), dv = Vector3.Dot(bounds, Vector3.Abs(run.V));
                int u0 = (int)MathF.Ceiling((u - du) / step), u1 = (int)MathF.Floor((u + du) / step);
                int v0 = (int)MathF.Ceiling((v - dv) / step), v1 = (int)MathF.Floor((v + dv) / step);
                var along = box.Local(run.Along);
                var a = box.Local(run.A * step);
                var b = box.Local(run.B * step);
                var centre = box.Local(box.Center);
                for (int iu = u0; iu <= u1; iu++)
                    for (int iv = v0; iv <= v1; iv++)
                    {
                        if (++tests > CrossingTests) return total;
                        if (!Through(a * iu + b * iv - centre, along, half) || !_lines.Add((long)iu << 32 | (uint)iv)) continue;
                        total += weight;
                        if (total > enough) return total;
                    }
            }
        }
        return total;
    }

    /// <summary>Whether a line passes through a box about the origin: the slabs of its three axes share a stretch.</summary>
    private static bool Through(Vector3 origin, Vector3 along, Vector3 half)
    {
        float enter = float.NegativeInfinity, leave = float.PositiveInfinity;
        for (int i = 0; i < 3; i++)
        {
            float o = origin[i], d = along[i], h = half[i];
            if (MathF.Abs(d) < 1e-6f)
            {
                if (MathF.Abs(o) > h) return false;
                continue;
            }
            float near = (-h - o) / d, far = (h - o) / d;
            enter = MathF.Max(enter, MathF.Min(near, far));
            leave = MathF.Min(leave, MathF.Max(near, far));
            if (enter > leave) return false;
        }
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static (int, int) CountCuts(ReadOnlySpan<UInt128> signs, UInt128 subset, bool enumerate)
    {
        int vertices = 0, indices = 0;
        Span<UInt128> corners = stackalloc UInt128[8];
        for (int z = 0; z < Side; z++)
            for (int y = 0; y < Side; y++)
                for (int x = 0; x < Side; x++)
                {
                    int start = x + y * Row + z * Layer;
                    bool same = true;
                    for (int i = 0; i < 8; i++)
                    {
                        var sign = signs[start + (i & 1) + (i >> 1 & 1) * Row + (i >> 2) * Layer];
                        corners[i] = enumerate && sign != UInt128.MaxValue ? ((sign & subset) == 0 ? 0u : 1u) : sign;
                        if (i == 0 || Equal(corners[0], corners[i])) continue;
                        same = false;
                        vertices++;
                    }
                    if (same) continue;
                    for (int t = 0; t < Tets.Length; t += 4)
                    {
                        var a = corners[Tets[t]];
                        var b = corners[Tets[t + 1]];
                        var c = corners[Tets[t + 2]];
                        var d = corners[Tets[t + 3]];
                        // Three equal signs allow only a triangle. Four allow no surface.
                        if (Equal(a, b) && Equal(a, c) && Equal(a, d)) continue;
                        bool three = Equal(a, b) && (Equal(a, c) || Equal(a, d)) ||
                            Equal(c, d) && (Equal(c, a) || Equal(c, b));
                        indices += three ? 3 : 6;
                    }
                }
        return (vertices, indices);

        static bool Equal(UInt128 a, UInt128 b) => a == b && a != UInt128.MaxValue;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private UInt128 Covering(Tile tile, Vector3 point, float square, float radius, float guard)
    {
        UInt128 mask = 0;
        ulong covered = 0;
        const ulong all = (1UL << 53) - 1;
        for (int k = 0; k < tile.Boxes.Count; k++)
        {
            int i = tile.Boxes[k];
            ref readonly var box = ref _boxes[i];
            var local = box.Local(point - box.Center);
            var distance = MathF.Sqrt(DistanceSquared(local, box.Half));
            if (distance >= guard)
            {
                if (guard > radius + 1.74f * square + 0.001f || distance > radius + 1.74f * square + _shape.Blend + 0.001f) continue;
                var grown = box.Half + new Vector3(square);
                ulong probes = 0;
                for (int j = 0; j < Ball.Length; j++)
                    if (MathF.Sqrt(DistanceSquared(local + _offsets[i * Ball.Length + j], grown)) < radius)
                        probes |= 1UL << j;
                if (probes != all)
                {
                    covered |= probes;
                    if (covered == all) return UInt128.MaxValue;
                    continue;
                }
            }
            if (k >= 128) return UInt128.MaxValue;
            mask |= UInt128.One << k;
        }
        return mask;
    }

    private bool Changed(Tile tile, ReadOnlySpan<ulong> alive)
    {
        foreach (var i in tile.Boxes)
        {
            int owner = _boxes[i].Owner;
            if (BlockSet.Has(_previous, owner) != BlockSet.Has(alive, owner)) return true;
        }
        return false;
    }

    // A 53-point cover, in hull space. Max of minimum distances gives a closing independent
    // of box order and overlap, unlike a pairwise smooth minimum. Square growth follows each box's own axes.
    private static readonly Vector3[] Ball = Cover();
    private static Vector3[] Cover()
    {
        var offsets = new Vector3[53];
        int n = 1;
        for (int layer = 1; layer <= 2; layer++)
            for (int x = -1; x <= 1; x++)
                for (int y = -1; y <= 1; y++)
                    for (int z = -1; z <= 1; z++)
                        if (x != 0 || y != 0 || z != 0)
                            offsets[n++] = Vector3.Normalize(new(x, y, z)) / layer;
        return offsets;
    }

    private void Sample(Tile tile, Point origin, ReadOnlySpan<ulong> alive, float square, float radius, float guard, float clamp)
    {
        if (tile.Values.Length == 0) tile.Values = new float[Layer * Row];
        _work.Samples += tile.Values.Length;
        // Work in each solid's frame. Minima commute with squaring, so only take roots at the end.
        Span<float> nearest = stackalloc float[Ball.Length];
        // The centre probe alone bounds the closing outside the guard on coarse levels.
        int probes = _shape.Blend == 0 || guard > radius + 1.74f * square + 0.001f ? 1 : Ball.Length;
        var cap = radius + clamp;
        int slot = 0;
        for (int z = 0; z < Row; z++)
            for (int y = 0; y < Row; y++)
                for (int x = 0; x < Row; x++)
                {
                    var p = new Point(origin.X + x, origin.Y + y, origin.Z + z).At(Step);
                    nearest[..probes].Fill(cap * cap);
                    float original = (guard + clamp) * (guard + clamp);
                    foreach (var i in tile.Boxes)
                    {
                        ref readonly var box = ref _boxes[i];
                        if (!BlockSet.Has(alive, box.Owner)) continue;
                        var local = box.Local(p - box.Center);
                        original = Math.Min(original, DistanceSquared(local, box.Half));
                        var grown = box.Half + new Vector3(square);
                        var d = DistanceSquared(local, grown);
                        _work.Distances += 2;
                        if (d > (cap + _shape.Blend) * (cap + _shape.Blend)) continue;
                        nearest[0] = Math.Min(nearest[0], d);
                        for (int j = 1; j < probes; j++)
                            nearest[j] = Math.Min(nearest[j], DistanceSquared(local + _offsets[i * Ball.Length + j], grown));
                        _work.Distances += probes - 1;
                    }

                    float worst = nearest[0];
                    for (int j = 1; j < probes; j++) worst = Math.Max(worst, nearest[j]);
                    float value = Math.Min(MathF.Sqrt(worst) - radius, MathF.Sqrt(original) - guard);
                    // Perturb samples, not crossings: every cut of a tetrahedron stays planar and off its corners.
                    tile.Values[slot++] = MathF.CopySign(Math.Max(0.001f * Math.Max(1, Step), Math.Abs(value)), value);
                }
    }

    private static float DistanceSquared(Vector3 p, Vector3 half) => Vector3.Max(Vector3.Abs(p) - half, Vector3.Zero).LengthSquared();

    private static ReadOnlySpan<byte> Tets => [0, 1, 3, 7, 0, 3, 2, 7, 0, 2, 6, 7, 0, 6, 4, 7, 0, 4, 5, 7, 0, 5, 1, 7];

    // Six Kuhn tetrahedra about the low-high diagonal. All neighbours split their common face the same way.
    private ref struct Mesh(Span<ShellVertex> output, Span<ushort> triangles,
        Dictionary<(Point Low, int Direction), int> edges, sbyte[] directions, float step)
    {
        private readonly Span<ShellVertex> vertices = output;
        private readonly Span<ushort> indices = triangles;
        public int Count, Indices;
        public string? Error;

        public bool Emit(float[] samples, Point origin)
        {
            Span<float> value = stackalloc float[8];
            Span<int> order = stackalloc int[4];
            for (int z = 0; z < Side; z++)
                for (int y = 0; y < Side; y++)
                    for (int x = 0; x < Side; x++)
                    {
                        int start = x + y * Row + z * Layer;
                        int mask = 0;
                        for (int i = 0; i < 8; i++)
                        {
                            value[i] = samples[start + (i & 1) + (i >> 1 & 1) * Row + (i >> 2) * Layer];
                            if (value[i] < 0) mask |= 1 << i;
                        }
                        if (mask is 0 or 255) continue;
                        var cell = new Point(origin.X + x, origin.Y + y, origin.Z + z);
                        for (int t = 0; t < Tets.Length; t += 4)
                        {
                            int inside = 0, outside = 4;
                            for (int k = 0; k < 4; k++)
                            {
                                int corner = Tets[t + k];
                                order[value[corner] < 0 ? inside++ : --outside] = corner;
                            }
                            if (inside is 0 or 4) continue;
                            // Any edge from an inside corner to an outside corner points through the plane.
                            int a = order[0], b = order[1], c = order[2], d = order[3];
                            var outward = default(Point).Corner(d).At(1) - default(Point).Corner(a).At(1);
                            int ad = Vertex(cell, a, d, value);
                            if (inside == 2)
                            {
                                int ac = Vertex(cell, a, c, value), bc = Vertex(cell, b, c, value), bd = Vertex(cell, b, d, value);
                                if (!Triangle(ad, ac, bc, outward) || !Triangle(ad, bc, bd, outward)) return false;
                            }
                            else
                            {
                                int lone = inside == 1 ? a : d;
                                if (!Triangle(ad, Vertex(cell, lone, b, value), Vertex(cell, lone, c, value), outward)) return false;
                            }
                        }
                    }
            return true;
        }

        private int Vertex(Point cell, int a, int b, scoped ReadOnlySpan<float> value)
        {
            if (b < a) (a, b) = (b, a);
            var low = cell.Corner(a);
            var key = (low, b ^ a);
            if (edges.TryGetValue(key, out int index)) return index;
            if (Count == vertices.Length)
            {
                Error = "vertices";
                return -1;
            }
            float t = value[a] / (value[a] - value[b]);
            edges.Add(key, Count);
            directions[Count] = (sbyte)(value[a] < 0 ? b ^ a : -(b ^ a));
            vertices[Count] = new ShellVertex { Position = low.At(step) + default(Point).Corner(b ^ a).At(step * t) };
            return Count++;
        }

        private bool Triangle(int a, int b, int c, Vector3 outward)
        {
            if (Error != null) return false;
            if (Indices + 3 > indices.Length)
            {
                Error = "indices";
                return false;
            }
            var ab = vertices[b].Position - vertices[a].Position;
            var ac = vertices[c].Position - vertices[a].Position;
            var bc = vertices[c].Position - vertices[b].Position;
            var face = Vector3.Cross(ab, ac);
            var dot = Vector3.Dot(face, outward);
            if (dot == 0)
            {
                Error = "degenerate triangle";
                return false;
            }
            var normal = Vector3.Normalize(dot < 0 ? -face : face);
            vertices[a].Normal += normal * Angle(ab, ac);
            vertices[b].Normal += normal * Angle(-ab, bc);
            vertices[c].Normal += normal * Angle(-ac, -bc);
            indices[Indices++] = (ushort)a;
            indices[Indices++] = (ushort)(dot < 0 ? c : b);
            indices[Indices++] = (ushort)(dot < 0 ? b : c);
            return true;
        }

        private static float Angle(Vector3 a, Vector3 b) => MathF.Atan2(Vector3.Cross(a, b).Length(), Vector3.Dot(a, b));

        private Vector3 Face(int a, int b, int c) => Vector3.Cross(vertices[b].Position - vertices[a].Position,
            vertices[c].Position - vertices[a].Position);

        private Vector3 Outward(int i) => Vector3.Normalize(default(Point).Corner(Math.Abs(directions[i])).At(Math.Sign(directions[i])));

        public (Vector3, Vector3) Finish()
        {
            var low = vertices[0].Position;
            var high = low;
            for (int i = 0; i < Count; i++)
            {
                ref var vertex = ref vertices[i];
                low = Vector3.Min(low, vertex.Position);
                high = Vector3.Max(high, vertex.Position);
                vertex.Normal = vertex.Normal.LengthSquared() > 0 ? Vector3.Normalize(vertex.Normal) : Outward(i);
            }

            // At a sharp saddle the angle average can point back through a face. The grid edge
            // that generated a vertex points out through *all* its incident triangles. Keep the
            // smooth normals unless a face fails, then repair every opposing corner in one pass.
            for (int i = 0; i < Indices; i += 3)
            {
                int a = indices[i], b = indices[i + 1], c = indices[i + 2];
                if (Vector3.Dot(Face(a, b, c), vertices[a].Normal + vertices[b].Normal + vertices[c].Normal) > 0) continue;
                for (int j = 0; j < Indices; j += 3)
                {
                    var face = Face(indices[j], indices[j + 1], indices[j + 2]);
                    for (int k = j; k < j + 3; k++)
                    {
                        int v = indices[k];
                        if (Vector3.Dot(face, vertices[v].Normal) <= 0) vertices[v].Normal = Outward(v);
                    }
                }
                break;
            }
            return (low, high);
        }
    }
}
