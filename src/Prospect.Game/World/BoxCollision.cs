using System.Numerics;
using System.Runtime.CompilerServices;

namespace Prospect.Game.World;

/// <summary>
/// A hull's solids and the immutable median tree over them, in metres about the design's pivot. A solid is a
/// <see cref="HullCollider"/>: a block of a block ship (never turned, a wedge keeping its slant) or a hidden box of a
/// part (turned any way, several to a part). What a hull still has is kept per owner, the block or the part, so
/// a walk reports a solid only while its owner lives, and a lost owner takes every solid it has out of the counts.
/// </summary>
internal sealed class BoxCollision
{
    internal readonly record struct Node(Vector3 Min, Vector3 Max, int Id, int End);
    private readonly Node[] _nodes;
    private readonly int[] _parents;
    private readonly int[] _leaves;
    private readonly int[] _owners;
    private readonly int[] _first;
    private readonly Vector3[]? _axes;
    internal int[] IntactCounts { get; }

    /// <summary>How deep the tree is, its root counted: what a walk of two trees together sizes its memory by.</summary>
    internal int Depth { get; }

    /// <summary>How many nodes the tree has: a walk is done when its cursor reaches this.</summary>
    internal int NodeCount => _nodes.Length;

    /// <summary>The solids, owner by owner and in each owner's own order. A walk's id is a place here.</summary>
    internal readonly HullCollider[] Boxes;

    /// <summary>How many owners the solids have: the blocks of a block ship, the parts of a part ship.</summary>
    internal int Owners => _first.Length - 1;

    /// <summary>
    /// True for a part ship's solids. A contact with one is worked out with <see cref="PartFrame"/>, plain arithmetic
    /// in a fixed order; two block ships keep <see cref="GridFrame"/>, the arithmetic they have always had, to the bit.
    /// </summary>
    internal bool Oriented { get; }

    /// <summary>The sphere about the pivot that holds every solid of an oriented set, rounded outward.</summary>
    internal float Radius { get; }

    /// <summary>The thinnest solid's thickness: the shortest stride a sweep of this hull is ever asked for.</summary>
    internal float MinimumSide { get; }

    /// <summary>A solid's thickness, its shortest side.</summary>
    internal float Side(int box)
    {
        var half = Boxes[box].Half;
        return 2 * Math.Min(half.X, Math.Min(half.Y, half.Z));
    }

    /// <summary>
    /// A turned solid's own axes in the design's space, worked out once when the tree was built. False for a solid
    /// that is not turned, whose axes are the design's.
    /// </summary>
    internal bool Turned(int box, out Vector3 x, out Vector3 y, out Vector3 z)
    {
        if (_axes is null || Boxes[box].Orientation == Quaternion.Identity)
        {
            x = Vector3.UnitX; y = Vector3.UnitY; z = Vector3.UnitZ;
            return false;
        }

        x = _axes[box * 3]; y = _axes[box * 3 + 1]; z = _axes[box * 3 + 2];
        return true;
    }


    /// <summary>The owner of a solid.</summary>
    internal int Owner(int box) => _owners[box];

    /// <summary>The solids of an owner: <see cref="Boxes"/> from the first of these to the second.</summary>
    internal (int Start, int End) Of(int owner) => (_first[owner], _first[owner + 1]);

    /// <summary>Takes every solid of a lost owner out of the counts a walk prunes by.</summary>
    internal void Lose(Span<int> counts, int owner) => Change(counts, owner, -1);

    /// <summary>Counts a surviving part in a piece built up from empty collision counts.</summary>
    internal void Add(Span<int> counts, int owner) => Change(counts, owner, 1);

    private void Change(Span<int> counts, int owner, int delta)
    {
        for (var box = _first[owner]; box < _first[owner + 1]; box++)
            for (var node = _leaves[box]; node >= 0; node = _parents[node]) counts[node] += delta;
    }

    /// <summary>
    /// Builds the tree. The solids must come owner by owner from owner zero, every owner with at least one and each
    /// owner's numbered from zero, as <see cref="HullCollider.Grid"/> and <see cref="HullCollider.Expand"/> give them.
    /// </summary>
    internal BoxCollision(HullCollider[] boxes, bool oriented = false)
    {
        if (boxes.Length == 0) throw new ArgumentException("A hull needs a solid.", nameof(boxes));

        // Everything is checked before anything is sized by it: the last owner's number sizes a table.
        for (var i = 0; i < boxes.Length; i++)
        {
            ref readonly var box = ref boxes[i];
            // The first solid has none before it to follow: it is the first of owner zero or it is refused.
            var previous = i == 0 ? -1 : boxes[i - 1].Owner;
            if (box.Box == 0 ? box.Owner != previous + 1 : i == 0 || box.Owner != previous || box.Box != boxes[i - 1].Box + 1)
                throw new ArgumentException("Solids must come owner by owner, each owner's numbered from zero.", nameof(boxes));
            if (!oriented && (box.Box != 0 || box.Orientation != Quaternion.Identity))
                throw new ArgumentException("A block ship has one unturned solid a block.", nameof(boxes));

            // A solid with no thickness would make a sweep's stride zero, and hulls would pass through each other.
            if (!(box.Half.X > 0 && box.Half.Y > 0 && box.Half.Z > 0) || !float.IsFinite(box.Half.X + box.Half.Y + box.Half.Z))
                throw new ArgumentException("A solid needs a size above zero along each of its axes.", nameof(boxes));
            if (!float.IsFinite(box.Center.X + box.Center.Y + box.Center.Z))
                throw new ArgumentException("A solid needs a place.", nameof(boxes));
            if (oriented && !(MathF.Abs(box.Orientation.LengthSquared() - 1) < 1e-4f))
                throw new ArgumentException("A solid's turn must be of unit length.", nameof(boxes));
        }

        Boxes = boxes;
        Oriented = oriented;
        _nodes = new Node[checked(boxes.Length * 2 - 1)];
        _parents = new int[_nodes.Length];
        _leaves = new int[boxes.Length];
        _owners = new int[boxes.Length];
        _first = new int[boxes[^1].Owner + 2];
        if (oriented) _axes = new Vector3[checked(boxes.Length * 3)];
        var bounds = new Vector3[boxes.Length];
        MinimumSide = float.PositiveInfinity;
        for (var i = 0; i < boxes.Length; i++)
        {
            ref readonly var box = ref boxes[i];
            _owners[i] = box.Owner;
            _first[box.Owner + 1] = i + 1;
            bounds[i] = box.Half;
            MinimumSide = Math.Min(MinimumSide, 2 * Math.Min(box.Half.X, Math.Min(box.Half.Y, box.Half.Z)));
            if (!oriented) continue;
            HullRotation.Axes(box.Orientation, out _axes![i * 3], out _axes[i * 3 + 1], out _axes[i * 3 + 2]);
            bounds[i] = OrientedBounds(box.Half, box.Orientation);
            Radius = Math.Max(Radius, MathF.BitIncrement((Vector3.Abs(box.Center) + bounds[i]).Length()));
        }

        IntactCounts = new int[_nodes.Length];
        var ids = Enumerable.Range(0, boxes.Length).ToArray();
        var next = 0;
        var deepest = 0;
        Build(0, ids.Length, -1, 1);
        Depth = deepest;
        void Build(int start, int count, int parent, int depth)
        {
            var slot = next++;
            deepest = Math.Max(deepest, depth);
            _parents[slot] = parent; IntactCounts[slot] = count;
            if (count == 1) _leaves[ids[start]] = slot;
            var low = new Vector3(float.PositiveInfinity); var high = new Vector3(float.NegativeInfinity);
            for (var i = start; i < start + count; i++)
            {
                var id = ids[i];
                low = Vector3.Min(low, boxes[id].Center - bounds[id]);
                high = Vector3.Max(high, boxes[id].Center + bounds[id]);
            }

            // A turned solid's bounds are rounded figures: one step outward, so no rounding puts a corner outside.
            if (oriented)
                for (var axis = 0; axis < 3; axis++)
                {
                    low[axis] = MathF.BitDecrement(low[axis]);
                    high[axis] = MathF.BitIncrement(high[axis]);
                }

            if (count > 1)
            {
                var extent = high - low;
                var axis = extent.X >= extent.Y && extent.X >= extent.Z ? 0 : extent.Y >= extent.Z ? 1 : 2;
                Array.Sort(ids, start, count, Comparer<int>.Create((a, b) => { var c = boxes[a].Center[axis].CompareTo(boxes[b].Center[axis]); return c == 0 ? a.CompareTo(b) : c; }));
                Build(start, count / 2, slot, depth + 1); Build(start + count / 2, count - count / 2, slot, depth + 1);
            }

            _nodes[slot] = new Node(low, high, count == 1 ? ids[start] : -1, next);
        }
    }

    /// <summary>
    /// The next solid of a living owner whose bounds reach into the query, as a place in <see cref="Boxes"/>, in the
    /// tree's fixed order.
    /// </summary>
    internal bool Next(ref int cursor, Vector3 low, Vector3 high, ReadOnlySpan<ulong> alive, ref int visits, out int id, ReadOnlySpan<int> counts = default) =>
        Next<PartFrame>(ref cursor, low, high, alive, ref visits, out id, counts);

    /// <summary>
    /// As the other form, for a caller that knows which arithmetic the tree's hull is worked out with: between block
    /// ships (<see cref="GridFrame"/>) a solid is its block, and the walk does not look its owner up.
    /// </summary>
    internal bool Next<T>(ref int cursor, Vector3 low, Vector3 high, ReadOnlySpan<ulong> alive, ref int visits, out int id, ReadOnlySpan<int> counts = default)
        where T : struct, IContactFrame
    {
        while (cursor < _nodes.Length && visits > 0)
        {
            visits--;
            var index = cursor++;
            var n = _nodes[index];
            if (!counts.IsEmpty && counts[index] == 0) { cursor = n.End; continue; }
            if (low.X > n.Max.X || low.Y > n.Max.Y || low.Z > n.Max.Z || high.X < n.Min.X || high.Y < n.Min.Y || high.Z < n.Min.Z)
            { cursor = n.End; continue; }
            if (n.Id >= 0 && BlockSet.Has(alive, typeof(T) == typeof(GridFrame) ? n.Id : _owners[n.Id])) { id = n.Id; return true; }
        }
        id = -1; return false;
    }

    /// <summary>
    /// How one hull's design lies in another's for a walk of their two trees together: its axes and pivot there, and
    /// half the way it flies in the stretch searched, which every test is grown by.
    /// </summary>
    internal readonly struct PairFrame
    {
        /// <summary>The first design's axes in the second's space.</summary>
        public readonly Vector3 X, Y, Z;

        /// <summary>The first design's pivot in the second's space, at the middle of the stretch searched.</summary>
        public readonly Vector3 Centre;

        private readonly Vector3 _absX, _absY, _absZ;
        private readonly Vector3 _sweep, _sweepMine;
        private readonly float _slack;

        /// <summary>
        /// <paramref name="rotation"/> turns the first design into the second's space and <paramref name="centre"/> is
        /// its pivot there. With <paramref name="sweep"/> the first flies that far, there, and the walk finds every
        /// pair whose bounds meet anywhere on the way: <paramref name="centre"/> is then the middle of the way.
        /// </summary>
        public PairFrame(Quaternion rotation, Vector3 centre, Vector3 sweep, BoxCollision first, BoxCollision second)
        {
            HullRotation.Axes(rotation, out X, out Y, out Z);
            Centre = centre;

            // The axes are rounded figures: a little more of each, so no rounding parts two boxes that touch.
            var more = new Vector3(4e-7f);
            _absX = Vector3.Abs(X) + more;
            _absY = Vector3.Abs(Y) + more;
            _absZ = Vector3.Abs(Z) + more;
            _sweep = Vector3.Abs(sweep) * 0.5f;
            _sweepMine = new Vector3(MathF.Abs(Dot(sweep, X)), MathF.Abs(Dot(sweep, Y)), MathF.Abs(Dot(sweep, Z))) * 0.5f;

            // And room for the rounding of the places themselves, which grows with how far from a pivot they are.
            var reach = Reach(first._nodes[0]) + Reach(second._nodes[0]) + MathF.Abs(centre.X) + MathF.Abs(centre.Y) + MathF.Abs(centre.Z) + _sweep.X + _sweep.Y + _sweep.Z;
            _slack = 4e-6f * reach + 1e-6f;

            static float Reach(in Node n) => Math.Max(MathF.Abs(n.Min.X), MathF.Abs(n.Max.X)) + Math.Max(MathF.Abs(n.Min.Y), MathF.Abs(n.Max.Y)) + Math.Max(MathF.Abs(n.Min.Z), MathF.Abs(n.Max.Z));
        }

        /// <summary>A direction of the first design's space in the second's.</summary>
        public Vector3 Turn(Vector3 v) => X * v.X + Y * v.Y + Z * v.Z;

        /// <summary>A direction of the second design's space in the first's.</summary>
        public Vector3 Back(Vector3 v) => new(Dot(v, X), Dot(v, Y), Dot(v, Z));

        /// <summary>
        /// The box along the second design's axes that holds a node of the first tree, drawn out by the way flown
        /// and with room for rounding: a node of the second tree clear of it is clear of the node.
        /// </summary>
        public void Bounds(in Node a, out Vector3 low, out Vector3 high)
        {
            var half = (a.Max - a.Min) * 0.5f;
            var t = Centre + Turn((a.Max + a.Min) * 0.5f);
            var reach = _absX * half.X + _absY * half.Y + _absZ * half.Z + _sweep + new Vector3(_slack);
            low = t - reach;
            high = t + reach;
        }

        /// <summary>
        /// True when a face of the first tree's node parts it from a node of the second: three face axes of the
        /// fifteen, so two boxes it does not part may still be apart, never the other way round. The second
        /// node's own three faces are not tried here: they are the comparison of its box with the first's
        /// <see cref="Bounds"/>, which the walk makes for every node before it asks this of two solids.
        /// </summary>
        public bool Apart(in Node a, in Node b)
        {
            var halfA = (a.Max - a.Min) * 0.5f;
            var halfB = (b.Max - b.Min) * 0.5f;
            var t = Centre + Turn((a.Max + a.Min) * 0.5f) - (b.Max + b.Min) * 0.5f;
            return MathF.Abs(Dot(t, X)) > halfA.X + Dot(halfB, _absX) + _sweepMine.X + _slack
                || MathF.Abs(Dot(t, Y)) > halfA.Y + Dot(halfB, _absY) + _sweepMine.Y + _slack
                || MathF.Abs(Dot(t, Z)) > halfA.Z + Dot(halfB, _absZ) + _sweepMine.Z + _slack;
        }
    }

    /// <summary>
    /// A walk of two hulls' trees together: every pair of living solids, one of each, whose bounds meet, in a fixed
    /// order. A branch of one tree that lies clear of the other tree is left out whole, so what it costs follows
    /// what is near, not how many solids the hulls have. Its memory is the caller's, <see cref="Room"/> long.
    /// </summary>
    /// <remarks>
    /// The walk keeps a stack of frames: a node of the first tree and where in the second tree, in its fixed order, what
    /// can still hold something of that node begins; it runs to the tree's end. A node's box is turned into the second's
    /// space once, and the second tree's nodes are then compared with it as plain boxes, a few comparisons each. A branch
    /// of the first tree goes down the second tree past every branch larger than itself; at the first that is not, its
    /// two halves take over the rest of the stretch. So a node of the first tree is looked at once, and a solid of it
    /// only looks at what is left of the second tree near it. Two solids are given once their own boxes, tried with the
    /// faces of both, are not apart: the second's faces are the comparison of bounds every node gets, the first's are
    /// tried for a pair of solids only.
    /// </remarks>
    internal ref struct PairWalk
    {
        // Two numbers a frame: the first tree's node and where its look at the second tree stands.
        private readonly Span<int> _stack;
        private int _count;

        // Whether the top frame's box in the second's space is held, and that box.
        private bool _held;
        private Vector3 _low, _high;

        /// <summary>How many whole numbers a walk of these two trees needs.</summary>
        public static int Room(BoxCollision first, BoxCollision second) => 2 * (first.Depth + 2);

        public PairWalk(Span<int> memory)
        {
            _stack = memory;
            _stack[0] = 0;
            _stack[1] = 0;
            _count = 2;
            _held = false;
            _low = _high = default;
        }

        /// <summary>
        /// The next pair, as places in each tree's <see cref="Boxes"/>. False when there is none left or
        /// <paramref name="visits"/> ran out; <see cref="Done"/> tells the two apart.
        /// </summary>
        public bool Next(BoxCollision first, BoxCollision second, in PairFrame frame, ReadOnlySpan<ulong> firstAlive, ReadOnlySpan<int> firstCounts,
            ReadOnlySpan<ulong> secondAlive, ReadOnlySpan<int> secondCounts, ref int visits, out int a, out int b)
        {
            a = b = -1;
            while (_count > 0)
            {
                var top = _count - 2;
                var i = _stack[top];
                ref readonly var m = ref first._nodes[i];
                if (!_held)
                {
                    // A frame's first turn: nothing of a branch without a living solid, else its box over there.
                    if (visits <= 0) return false;
                    visits--;
                    if (!firstCounts.IsEmpty && firstCounts[i] == 0 || m.Id >= 0 && !BlockSet.Has(firstAlive, first._owners[m.Id]))
                    {
                        _count = top;
                        continue;
                    }

                    frame.Bounds(m, out _low, out _high);
                    _held = true;
                }

                var cursor = _stack[top + 1];
                var end = second._nodes.Length;
                var size = m.Id >= 0 ? 0f : Size(m);
                var handed = false;
                while (cursor < end)
                {
                    if (visits <= 0)
                    {
                        _stack[top + 1] = cursor;
                        return false;
                    }

                    visits--;
                    var index = cursor++;
                    ref readonly var n = ref second._nodes[index];
                    if (!secondCounts.IsEmpty && secondCounts[index] == 0) { cursor = n.End; continue; }
                    if (_low.X > n.Max.X || _low.Y > n.Max.Y || _low.Z > n.Max.Z || _high.X < n.Min.X || _high.Y < n.Min.Y || _high.Z < n.Min.Z)
                    { cursor = n.End; continue; }
                    if (m.Id >= 0)
                    {
                        // A solid of the first tree goes down to the second tree's solids.
                        if (n.Id < 0 || frame.Apart(m, n) || !BlockSet.Has(secondAlive, second._owners[n.Id])) continue;
                        _stack[top + 1] = cursor;
                        a = m.Id;
                        b = n.Id;
                        return true;
                    }

                    if (n.Id < 0 && size < Size(n)) continue;

                    // The first branch larger than this one is not: the halves take over from here, the first half
                    // looked at first, and this frame is done.
                    _stack[top] = first._nodes[i + 1].End; _stack[top + 1] = index;
                    _stack[_count++] = i + 1; _stack[_count++] = index;
                    handed = true;
                    break;
                }

                if (!handed) _count = top;
                _held = false;
            }

            return false;

            static float Size(in Node n) => n.Max.X - n.Min.X + (n.Max.Y - n.Min.Y) + (n.Max.Z - n.Min.Z);
        }

        /// <summary>Whether every pair has been given: false after a walk that ran out of visits.</summary>
        public readonly bool Done => _count == 0;
    }

    /// <summary>The sum of the products of two vectors' parts, in that order: the same on every machine.</summary>
    internal static float Dot(Vector3 a, Vector3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    /// <summary>
    /// The half extents of the axis-aligned box that holds a turned one, with room for the rounding of the three
    /// turned axes and of their weighted sum, even on a thin diagonal: never smaller than the true bounds.
    /// </summary>
    internal static Vector3 OrientedBounds(Vector3 half, Quaternion q)
    {
        HullRotation.Axes(q, out var x, out var y, out var z);
        return Vector3.Abs(x) * half.X + Vector3.Abs(y) * half.Y + Vector3.Abs(z) * half.Z +
            new Vector3((half.X + half.Y + half.Z) * (16f / (1 << 23)));
    }

    internal static Vector3 Bounds(Vector3 half, Quaternion rotation) =>
        Vector3.Abs(Vector3.Transform(Vector3.UnitX, rotation)) * half.X +
        Vector3.Abs(Vector3.Transform(Vector3.UnitY, rotation)) * half.Y +
        Vector3.Abs(Vector3.Transform(Vector3.UnitZ, rotation)) * half.Z;

    // Fifteen separating axes, in a fixed order. Cross axes near zero carry no independent separation.
    internal static bool Contact(Vector3 between, Vector3 a, Quaternion rotation, Vector3 b, out Vector3 normal, out float depth) =>
        Contact<GridFrame>(between, a, rotation, b, out normal, out depth);

    internal static bool Contact<T>(Vector3 between, Vector3 a, Quaternion rotation, Vector3 b, out Vector3 normal, out float depth) where T : struct, IContactFrame
    {
        Span<Vector3> axes = stackalloc Vector3[6];
        axes[0] = Vector3.UnitX; axes[1] = Vector3.UnitY; axes[2] = Vector3.UnitZ;
        T.Axes(rotation, out axes[3], out axes[4], out axes[5]);
        return Contact(axes, between, a, b, out normal, out depth);
    }

    /// <summary>
    /// The test from the first box's axes in the second's: <paramref name="x"/>, <paramref name="y"/> and
    /// <paramref name="z"/>, of unit length to within rounding, for a caller that has them already.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool Contact(Vector3 between, Vector3 a, Vector3 x, Vector3 y, Vector3 z, Vector3 b, out Vector3 normal, out float depth)
    {
        Span<Vector3> axes = stackalloc Vector3[6];
        axes[0] = Vector3.UnitX; axes[1] = Vector3.UnitY; axes[2] = Vector3.UnitZ;
        axes[3] = x;
        axes[4] = y;
        axes[5] = z;
        return Contact(axes, between, a, b, out normal, out depth);
    }

    /// <summary>
    /// The fifteen axes themselves: the second box's three, the first's three in the second's frame, then their
    /// cross products. Written into its callers, so a block ship's test is one function as it always was: a call
    /// here costs a contact of many pairs a tenth of its time.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool Contact(Span<Vector3> axes, Vector3 between, Vector3 a, Vector3 b, out Vector3 normal, out float depth)
    {
        normal = Vector3.UnitY; depth = float.PositiveInfinity;
        for (var i = 0; i < 15; i++)
        {
            var axis = i < 6 ? axes[i] : Vector3.Cross(axes[(i - 6) / 3], axes[3 + (i - 6) % 3]);
            var length = axis.LengthSquared();
            if (length < 1e-12f) continue;
            axis /= MathF.Sqrt(length);
            var radius = Vector3.Dot(Vector3.Abs(axis), b) +
                a.X * MathF.Abs(Vector3.Dot(axis, axes[3])) + a.Y * MathF.Abs(Vector3.Dot(axis, axes[4])) + a.Z * MathF.Abs(Vector3.Dot(axis, axes[5]));
            var along = Vector3.Dot(between, axis);
            var overlap = radius - MathF.Abs(along);
            if (overlap <= 1e-5f) return false;
            if (overlap < depth) { depth = overlap; normal = along < 0 ? -axis : axis; }
        }
        return true;
    }

    /// <summary>
    /// Whether two boxes can touch anywhere on a stretch one of them flies: the fifteen axes, each with the room the
    /// flight adds along it. <paramref name="between"/> is taken at the middle of the stretch and
    /// <paramref name="sweep"/> is half of it, both in the second box's axes. Never false for two boxes that touch
    /// somewhere on the way; true now and then for two that just miss, which only costs a shorter stride.
    /// </summary>
    internal static bool Meets(Vector3 between, Vector3 a, Vector3 x, Vector3 y, Vector3 z, Vector3 b, Vector3 sweep)
    {
        Span<Vector3> axes = stackalloc Vector3[6];
        axes[0] = Vector3.UnitX; axes[1] = Vector3.UnitY; axes[2] = Vector3.UnitZ;
        axes[3] = x;
        axes[4] = y;
        axes[5] = z;
        var slack = 4e-6f * (MathF.Abs(between.X) + MathF.Abs(between.Y) + MathF.Abs(between.Z) + a.X + a.Y + a.Z + b.X + b.Y + b.Z
            + MathF.Abs(sweep.X) + MathF.Abs(sweep.Y) + MathF.Abs(sweep.Z)) + 1e-5f;
        for (var i = 0; i < 15; i++)
        {
            var axis = i < 6 ? axes[i] : Cross(axes[(i - 6) / 3], axes[3 + (i - 6) % 3]);
            var length = Dot(axis, axis);
            if (length < 1e-12f) continue;
            axis /= MathF.Sqrt(length);
            var radius = Dot(Vector3.Abs(axis), b) + a.X * MathF.Abs(Dot(axis, x)) + a.Y * MathF.Abs(Dot(axis, y)) + a.Z * MathF.Abs(Dot(axis, z)) + MathF.Abs(Dot(axis, sweep));
            if (radius - MathF.Abs(Dot(between, axis)) < -slack) return false;
        }

        return true;

        static Vector3 Cross(Vector3 p, Vector3 q) => new(p.Y * q.Z - p.Z * q.Y, p.Z * q.X - p.X * q.Z, p.X * q.Y - p.Y * q.X);
    }

    /// <summary>
    /// A point where two touching solids overlap, from the second's middle in its own axes, with the first's axes
    /// given there: what a contact between them is said to be at. Each edge of either solid is cut down to the piece
    /// of it inside the other, and the point is the middle of those pieces weighted by their lengths, so it lies in
    /// both solids and moves evenly as they do. Where a face lies on a face, an edge of the first in the second's
    /// face counts and one of the second in the first's does not: both stand for the same side of what the two share,
    /// and counted twice that side would draw the point to it.
    /// <para>
    /// Solids that touch with no edge counted in the other graze by less than the room rounding is given. They are
    /// looked at again with that room given to both (<see cref="Graze"/>), so the point is where they touch and
    /// never further outside either than that room, however wide the face that is grazed.
    /// </para>
    /// </summary>
    internal static Vector3 Overlap(Vector3 between, Vector3 a, Vector3 x, Vector3 y, Vector3 z, Vector3 b, BlockShape shapeA = BlockShape.Box, BlockShape shapeB = BlockShape.Box)
    {
        if (shapeA != BlockShape.Box || shapeB != BlockShape.Box)
            return OverlapSlanted(between, a, x, y, z, b, shapeA, shapeB);

        // Two boxes, which is every pair of a part ship's own solids: the edges go four at a time, those that run
        // the same way, so the divisions that cut them are made once a direction and not once an edge.
        var slack = Slack(between, a, b);
        var sum = Vector3.Zero;
        var weight = 0f;

        // The first's edges in the second's axes, cut by the second's box with room: one lying in a face is inside.
        var ax = x * a.X;
        var ay = y * a.Y;
        var az = z * a.Z;
        var inside = b + new Vector3(slack);
        Edges(between, ax, ay, az, inside, between, ax, ay, az, a.X, ref sum, ref weight);
        Edges(between, ay, az, ax, inside, between, ay, az, ax, a.Y, ref sum, ref weight);
        Edges(between, az, ax, ay, inside, between, az, ax, ay, a.Z, ref sum, ref weight);

        // The second's edges in the first's axes, where the second's axes are the rows of the first's, cut by the
        // first's box less that room: one lying in a face is outside. What they add is in the second's own axes.
        // A first solid thinner than the room has no inside left, and nothing of the second counts as in it here.
        var within = a - new Vector3(slack);
        if (within.X >= 0 && within.Y >= 0 && within.Z >= 0)
        {
            var back = new Vector3(-Dot(between, x), -Dot(between, y), -Dot(between, z));
            var bx = new Vector3(x.X, y.X, z.X) * b.X;
            var by = new Vector3(x.Y, y.Y, z.Y) * b.Y;
            var bz = new Vector3(x.Z, y.Z, z.Z) * b.Z;
            var ownX = new Vector3(b.X, 0, 0);
            var ownY = new Vector3(0, b.Y, 0);
            var ownZ = new Vector3(0, 0, b.Z);
            Edges(back, bx, by, bz, within, default, ownX, ownY, ownZ, b.X, ref sum, ref weight);
            Edges(back, by, bz, bx, within, default, ownY, ownZ, ownX, b.Y, ref sum, ref weight);
            Edges(back, bz, bx, by, within, default, ownZ, ownX, ownY, b.Z, ref sum, ref weight);
        }

        return weight > LeastWeight ? sum / weight : Graze(between, a, x, y, z, b, slack);
    }

    /// <summary>
    /// The room the corners' rounding is given when edges are cut: it grows with the solids and with how far apart
    /// their middles are, and is a tenth of a millimetre for solids of thirty metres.
    /// </summary>
    private static float Slack(Vector3 between, Vector3 a, Vector3 b) =>
        2e-6f * (MathF.Abs(between.X) + MathF.Abs(between.Y) + MathF.Abs(between.Z) + a.X + a.Y + a.Z + b.X + b.Y + b.Z) + 1e-6f;

    /// <summary>
    /// The least the pieces of edges must add up to for their middle to be taken. Less is a sum the rounding of
    /// the smallest numbers has eaten into, and the pair is looked at as a graze.
    /// </summary>
    private const float LeastWeight = 1e-30f;

    /// <summary>
    /// The point of two boxes that touch, shallower than the room for rounding, with no edge of either counted in
    /// the other: a wide face laid on an edge, whose own edges are far away, while the edge under it is in by less
    /// than was taken off the face. Both boxes are given the room, then four times as much three times over, and the
    /// edges of each within the other so grown are taken as in <see cref="Overlap"/>. The first room that finds a
    /// piece is as far as the point can lie outside either box; that is nearly always the first, a tenth of a
    /// millimetre for solids of thirty metres. <see cref="Nearest"/> is the last resort.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Vector3 Graze(Vector3 between, Vector3 a, Vector3 x, Vector3 y, Vector3 z, Vector3 b, float slack)
    {
        var ax = x * a.X;
        var ay = y * a.Y;
        var az = z * a.Z;
        var back = new Vector3(-Dot(between, x), -Dot(between, y), -Dot(between, z));
        var bx = new Vector3(x.X, y.X, z.X) * b.X;
        var by = new Vector3(x.Y, y.Y, z.Y) * b.Y;
        var bz = new Vector3(x.Z, y.Z, z.Z) * b.Z;
        var ownX = new Vector3(b.X, 0, 0);
        var ownY = new Vector3(0, b.Y, 0);
        var ownZ = new Vector3(0, 0, b.Z);
        var room = slack;
        for (var pass = 0; pass < 4; pass++, room *= 4)
        {
            var sum = Vector3.Zero;
            var weight = 0f;

            // The first's edges within the second with the first room are what the caller found none of.
            if (pass > 0)
            {
                var inside = b + new Vector3(room);
                Edges(between, ax, ay, az, inside, between, ax, ay, az, a.X, ref sum, ref weight);
                Edges(between, ay, az, ax, inside, between, ay, az, ax, a.Y, ref sum, ref weight);
                Edges(between, az, ax, ay, inside, between, az, ax, ay, a.Z, ref sum, ref weight);
            }

            var within = a + new Vector3(room);
            Edges(back, bx, by, bz, within, default, ownX, ownY, ownZ, b.X, ref sum, ref weight);
            Edges(back, by, bz, bx, within, default, ownY, ownZ, ownX, b.Y, ref sum, ref weight);
            Edges(back, bz, bx, by, within, default, ownZ, ownX, ownY, b.Z, ref sum, ref weight);
            if (weight > LeastWeight) return sum / weight;
        }

        return Nearest(between, a, x, y, z, b, BlockShape.Box, BlockShape.Box);
    }

    /// <summary>
    /// The four edges of a box that run along <paramref name="along"/> (half an edge), set off from its
    /// <paramref name="middle"/> by <paramref name="u"/> and <paramref name="v"/> either way, each cut to the piece
    /// within <paramref name="limit"/> of the origin on every axis. A piece counts by its length at its middle, which
    /// is added as the same edge reads in another frame, given by the four <c>to</c> vectors.
    /// </summary>
    private static void Edges(Vector3 middle, Vector3 along, Vector3 u, Vector3 v, Vector3 limit,
        Vector3 toMiddle, Vector3 toAlong, Vector3 toU, Vector3 toV, float halfLength, ref Vector3 sum, ref float weight)
    {
        // An edge that does not move along an axis is cut by nothing there: it is inside the limit or it is not.
        var flatX = MathF.Abs(along.X) < 1e-12f;
        var flatY = MathF.Abs(along.Y) < 1e-12f;
        var flatZ = MathF.Abs(along.Z) < 1e-12f;
        var rate = new Vector3(flatX ? 0f : 1f / along.X, flatY ? 0f : 1f / along.Y, flatZ ? 0f : 1f / along.Z);
        var open = new Vector3(flatX ? 1f : float.NegativeInfinity, flatY ? 1f : float.NegativeInfinity, flatZ ? 1f : float.NegativeInfinity);
        for (var corner = 0; corner < 4; corner++)
        {
            float su = (corner & 1) * 2 - 1;
            float sv = (corner >> 1) * 2 - 1;
            var start = middle + u * su + v * sv;
            if (flatX && MathF.Abs(start.X) > limit.X || flatY && MathF.Abs(start.Y) > limit.Y || flatZ && MathF.Abs(start.Z) > limit.Z) continue;

            // Along the edge from -1 to 1: where it enters and leaves the limit on each axis, and on an axis it
            // does not move along, its two ends.
            var one = (-limit - start) * rate;
            var other = (limit - start) * rate;
            var enter = Vector3.Min(Vector3.Min(one, other), -open);
            var leave = Vector3.Max(Vector3.Max(one, other), open);
            var from = Math.Max(Math.Max(-1f, enter.X), Math.Max(enter.Y, enter.Z));
            var to = Math.Min(Math.Min(1f, leave.X), Math.Min(leave.Y, leave.Z));
            if (from > to) continue;
            var length = (to - from) * halfLength;
            sum += (toMiddle + toU * su + toV * sv + toAlong * ((from + to) * 0.5f)) * length;
            weight += length;
        }
    }

    /// <summary>
    /// <see cref="Overlap"/> where a solid is a wedge, which only a block has: an edge at a time, each cut by the
    /// other solid's box and then by both slants. A wedge's edges are those of its box that it keeps and the two
    /// across its ends where the slant cuts them. A graze that finds no piece is looked at again with room given to
    /// both solids, their slants too, as <see cref="Graze"/> does for boxes.
    /// </summary>
    private static Vector3 OverlapSlanted(Vector3 between, Vector3 a, Vector3 x, Vector3 y, Vector3 z, Vector3 b, BlockShape shapeA, BlockShape shapeB)
    {
        Span<Vector3> axes = stackalloc Vector3[3];
        axes[0] = x; axes[1] = y; axes[2] = z;

        // The second's axes in the first's own: the rows of the first's.
        Span<Vector3> rows = stackalloc Vector3[3];
        rows[0] = new(x.X, y.X, z.X); rows[1] = new(x.Y, y.Y, z.Y); rows[2] = new(x.Z, y.Z, z.Z);
        var slantA = shapeA == BlockShape.Box ? Vector3.Zero : BlockShapes.Slant(shapeA, a);
        var slantB = shapeB == BlockShape.Box ? Vector3.Zero : BlockShapes.Slant(shapeB, b);
        var lengthA = MathF.Sqrt(Dot(slantA, slantA));
        var lengthB = MathF.Sqrt(Dot(slantB, slantB));
        var slack = Slack(between, a, b);
        var sum = Vector3.Zero;
        var weight = 0f;
        var liftA = 0f;
        var liftB = 0f;

        // The second's middle in the first's own axes.
        var back = new Vector3(-Dot(between, x), -Dot(between, y), -Dot(between, z));
        var room = 0f;
        for (var pass = 0; pass < 5; pass++)
        {
            // The first look gives room for the rounding of the corners one way: an edge of the first lying on a
            // face of the second is inside it, one of the second lying on a face of the first is not, and a slant
            // is where it is. A graze that leaves nothing is given room both ways and on the slants, then four
            // times as much, three times over.
            var roomFirst = pass == 0 ? slack : room;
            var roomSecond = pass == 0 ? -slack : room;
            liftA = room * lengthA;
            liftB = room * lengthB;
            sum = Vector3.Zero;
            weight = 0f;
            for (var k = 0; k < 3; k++)
            {
                var u = (k + 1) % 3;
                var v = (k + 2) % 3;
                for (var corner = 0; corner < 4; corner++)
                {
                    var su = (corner & 1) * 2 - 1;
                    var sv = (corner >> 1) * 2 - 1;

                    // An edge of the first: plain in its own axes, turned in the second's.
                    var own = Vector3.Zero;
                    own[k] = -a[k]; own[u] = su * a[u]; own[v] = sv * a[v];
                    var ownWay = Vector3.Zero;
                    ownWay[k] = 2 * a[k];
                    var there = between + axes[u] * (su * a[u]) + axes[v] * (sv * a[v]) - axes[k] * a[k];
                    var thereWay = axes[k] * (2 * a[k]);
                    Add(there, thereWay, b, roomFirst, there, thereWay, own, ownWay, a[k], true, true);

                    // An edge of the second: plain in its own axes, turned in the first's.
                    own = Vector3.Zero;
                    own[k] = -b[k]; own[u] = su * b[u]; own[v] = sv * b[v];
                    ownWay = Vector3.Zero;
                    ownWay[k] = 2 * b[k];
                    there = back + rows[u] * (su * b[u]) + rows[v] * (sv * b[v]) - rows[k] * b[k];
                    thereWay = rows[k] * (2 * b[k]);
                    Add(there, thereWay, a, roomSecond, own, ownWay, there, thereWay, b[k], true, true);
                }
            }

            // The two edges a slant makes across its wedge's ends. They lie in their own slant, which rounding
            // would put them on either side of, so that one does not cut them.
            if (shapeA != BlockShape.Box)
            {
                BlockShapes.Decode(shapeA, out var e, out var u, out var v, out var su, out var sv);
                for (var end = -1; end <= 1; end += 2)
                {
                    var own = Vector3.Zero;
                    own[e] = end * a[e]; own[u] = su * a[u]; own[v] = -sv * a[v];
                    var ownWay = Vector3.Zero;
                    ownWay[u] = -2 * su * a[u]; ownWay[v] = 2 * sv * a[v];
                    var there = between + axes[e] * own[e] + axes[u] * own[u] + axes[v] * own[v];
                    var thereWay = axes[u] * ownWay[u] + axes[v] * ownWay[v];
                    Add(there, thereWay, b, roomFirst, there, thereWay, own, ownWay, MathF.Sqrt(a[u] * a[u] + a[v] * a[v]), false, true);
                }
            }

            if (shapeB != BlockShape.Box)
            {
                BlockShapes.Decode(shapeB, out var e, out var u, out var v, out var su, out var sv);
                for (var end = -1; end <= 1; end += 2)
                {
                    var own = Vector3.Zero;
                    own[e] = end * b[e]; own[u] = su * b[u]; own[v] = -sv * b[v];
                    var ownWay = Vector3.Zero;
                    ownWay[u] = -2 * su * b[u]; ownWay[v] = 2 * sv * b[v];
                    var there = back + rows[e] * own[e] + rows[u] * own[u] + rows[v] * own[v];
                    var thereWay = rows[u] * ownWay[u] + rows[v] * ownWay[v];
                    Add(there, thereWay, a, roomSecond, own, ownWay, there, thereWay, MathF.Sqrt(b[u] * b[u] + b[v] * b[v]), true, false);
                }
            }

            if (weight > LeastWeight) return sum / weight;
            room = pass == 0 ? slack : room * 4;
        }

        return Nearest(between, a, x, y, z, b, shapeA, shapeB);

        // One edge: cut by the other solid's box where its coordinates are (cut, cutWay), then by the slants asked
        // for; the piece left counts by its length at its middle, in the second's axes (second, secondWay).
        void Add(Vector3 cut, Vector3 cutWay, Vector3 half, float margin, Vector3 second, Vector3 secondWay, Vector3 first, Vector3 firstWay, float halfLength, bool underA, bool underB)
        {
            var from = 0f;
            var to = 1f;
            for (var axis = 0; axis < 3; axis++)
            {
                var at = cut[axis];
                var way = cutWay[axis];
                var limit = half[axis] + margin;

                // A solid thinner than the room taken off it has no inside left.
                if (limit < 0) return;
                if (MathF.Abs(way) < 1e-12f)
                {
                    if (MathF.Abs(at) > limit) return;
                    continue;
                }

                var one = (-limit - at) / way;
                var other = (limit - at) / way;
                from = Math.Max(from, Math.Min(one, other));
                to = Math.Min(to, Math.Max(one, other));
                if (from > to) return;
            }

            if (underA && shapeA != BlockShape.Box && !Under(slantA, liftA, first, firstWay, ref from, ref to)) return;
            if (underB && shapeB != BlockShape.Box && !Under(slantB, liftB, second, secondWay, ref from, ref to)) return;
            var length = (to - from) * halfLength;
            sum += (second + secondWay * ((from + to) * 0.5f)) * length;
            weight += length;
        }

        // The piece of an edge on the solid side of a wedge's slant, which passes through the wedge's middle, or
        // of that slant lifted by some room.
        static bool Under(Vector3 slant, float lift, Vector3 at, Vector3 way, ref float from, ref float to)
        {
            var start = Dot(slant, at) - lift;
            var rate = Dot(slant, way);
            if (MathF.Abs(rate) < 1e-12f) return start <= 0;
            var cross = -start / rate;
            if (rate > 0) to = Math.Min(to, cross);
            else from = Math.Max(from, cross);
            return from <= to;
        }
    }

    /// <summary>
    /// The point midway between two solids' nearest points, in the second's axes: from the second's point nearest
    /// the first's middle, to the first's point nearest that, and back, a few times over. Each of the two points is
    /// in its solid, a wedge's slant counted, and each step brings them nearer, so the middle lies between the
    /// solids where they are closest. What <see cref="Overlap"/> says when no edge of either lies in the other
    /// even with all the room a graze is given.
    /// </summary>
    internal static Vector3 Nearest(Vector3 between, Vector3 a, Vector3 x, Vector3 y, Vector3 z, Vector3 b, BlockShape shapeA, BlockShape shapeB)
    {
        var onSecond = BlockShapes.Closest(shapeB, b, between);
        var onFirst = onSecond;
        for (var round = 0; round < 8; round++)
        {
            var own = onSecond - between;
            var nearest = BlockShapes.Closest(shapeA, a, new Vector3(Dot(own, x), Dot(own, y), Dot(own, z)));
            onFirst = between + x * nearest.X + y * nearest.Y + z * nearest.Z;
            onSecond = BlockShapes.Closest(shapeB, b, onFirst);
        }

        return (onFirst + onSecond) * 0.5f;
    }

    internal static bool Contact(Vector3 between, Vector3 a, Quaternion rotation, Vector3 b,
        BlockShape shapeA, BlockShape shapeB, out Vector3 normal, out float depth) =>
        Contact<GridFrame>(between, a, rotation, b, shapeA, shapeB, out normal, out depth);

    internal static bool Contact<T>(Vector3 between, Vector3 a, Quaternion rotation, Vector3 b,
        BlockShape shapeA, BlockShape shapeB, out Vector3 normal, out float depth) where T : struct, IContactFrame
    {
        if (shapeA == BlockShape.Box && shapeB == BlockShape.Box)
            return Contact<T>(between, a, rotation, b, out normal, out depth);
        Span<Vector3> faces = stackalloc Vector3[8];
        Span<Vector3> edgesA = stackalloc Vector3[4];
        Span<Vector3> edgesB = stackalloc Vector3[4];
        faces[0] = edgesB[0] = Vector3.UnitX; faces[1] = edgesB[1] = Vector3.UnitY; faces[2] = edgesB[2] = Vector3.UnitZ;
        for (var i = 0; i < 3; i++) faces[3 + i] = edgesA[i] = T.Rotate(edgesB[i], rotation);
        var count = 6; var na = 3; var nb = 3;
        if (shapeA != BlockShape.Box)
        {
            var n = BlockShapes.Slant(shapeA, a);
            faces[count++] = T.Rotate(n, rotation);
            BlockShapes.Decode(shapeA, out var e, out _, out _, out _, out _);
            var axis = Vector3.Zero; axis[e] = 1;
            edgesA[na++] = T.Rotate(Vector3.Cross(n, axis), rotation);
        }
        if (shapeB != BlockShape.Box)
        {
            var n = BlockShapes.Slant(shapeB, b);
            faces[count++] = n;
            BlockShapes.Decode(shapeB, out var e, out _, out _, out _, out _);
            var axis = Vector3.Zero; axis[e] = 1;
            edgesB[nb++] = Vector3.Cross(n, axis);
        }
        normal = Vector3.UnitY; depth = float.PositiveInfinity;
        var inverse = Quaternion.Conjugate(rotation);
        for (var i = 0; i < count + na * nb; i++)
        {
            var axis = i < count ? faces[i] : Vector3.Cross(edgesA[(i - count) / nb], edgesB[(i - count) % nb]);
            var length = axis.LengthSquared();
            if (length < 1e-12f) continue;
            axis /= MathF.Sqrt(length);
            var local = T.Rotate(axis, inverse);
            var along = Vector3.Dot(between, axis);
            var positive = BlockShapes.Support(shapeB, b, axis) + BlockShapes.Support(shapeA, a, -local) - along;
            var negative = BlockShapes.Support(shapeB, b, -axis) + BlockShapes.Support(shapeA, a, local) + along;
            var overlap = Math.Min(positive, negative);
            if (overlap <= 1e-5f) return false;
            if (overlap < depth) { depth = overlap; normal = positive <= negative ? axis : -axis; }
        }
        return true;
    }

    // shortcut: finite box samples can miss a narrow rock ridge between samples; refine adaptively in stage 3.
    // A scraped rock (cut) is what is inside the base shape and outside every cut: a sample inside a cut touches
    // nothing, and one nearer a cut's wall than the facet above it is pushed out through that wall.
    internal static bool Rock(Vector3 center, Vector3 half, Quaternion orientation, in Asteroid rock, out Vector3 normal, out float depth, out Vector3 point, BlockShape shape = BlockShape.Box,
        RockEditing.RockCut cut = default) =>
        Rock<GridFrame>(center, half, orientation, rock, out normal, out depth, out point, shape, cut);

    internal static bool Rock<T>(Vector3 center, Vector3 half, Quaternion orientation, in Asteroid rock, out Vector3 normal, out float depth, out Vector3 point, BlockShape shape = BlockShape.Box,
        RockEditing.RockCut cut = default) where T : struct, IContactFrame
    {
        normal = Vector3.UnitY; depth = 0; point = default;
        var inverse = Quaternion.Conjugate(orientation);
        var nearest = BlockShapes.Closest(shape, half, T.Rotate(-center, inverse));
        var toRock = Quaternion.Conjugate(rock.Rotation);
        Span<Vector3> vertices = stackalloc Vector3[8];
        var count = BlockShapes.Vertices(shape, half, vertices);
        for (var i = -2; i < count; i++)
        {
            var local = i == -2 ? Vector3.Zero : i == -1 ? nearest : vertices[i];
            var p = center + T.Rotate(local, orientation);
            var distance = p.Length();
            var direction = distance > 1e-6f ? p / distance : Vector3.UnitY;
            if (distance >= rock.Radius) continue;
            var penetration = rock.Radius * AsteroidShape.RadiusAlong(rock.Shape, T.Rotate(direction, toRock)) - distance;
            if (penetration <= 0) continue;
            var facet = T.Rotate(AsteroidShape.Normal(rock.Shape, T.Rotate(direction, toRock), rock.Radius, 0), rock.Rotation);
            penetration *= Math.Max(0, Vector3.Dot(facet, direction));
            if (cut.Any)
            {
                var wall = cut.Sample(T.Rotate(p, toRock), out var slope);
                if (wall <= 0) continue;
                var steep = slope.Length();
                if (wall < penetration && steep > 0.25f)
                {
                    penetration = wall;
                    facet = T.Rotate(slope / -steep, rock.Rotation);
                }
            }

            if (penetration > depth) { depth = penetration; normal = facet; point = T.Rotate(local, orientation); }
        }
        return depth > 0;
    }
}
