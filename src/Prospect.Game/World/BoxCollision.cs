using System.Numerics;

namespace Prospect.Game.World;

/// <summary>Immutable median tree in metres about the original pivot; leaves retain file-order ids.</summary>
internal sealed class BoxCollision
{
    internal readonly record struct Node(Vector3 Min, Vector3 Max, int Id, int End, int Owner);
    private readonly Node[] _nodes;
    private readonly int[] _parents;
    private readonly int[] _leaves;
    internal int[] IntactCounts { get; }

    /// <summary>How many nodes the tree has: a walk is done when its cursor reaches this.</summary>
    internal int NodeCount => _nodes.Length;
    internal readonly HullCollider[] Boxes;
    private readonly int[] _first;
    internal bool Parts { get; }
    internal float Radius { get; }
    internal float MinimumSide { get; }

    internal void Lose(Span<int> counts, int owner)
    {
        for (int i = _first[owner]; i < _first[owner + 1]; i++)
            for (var node = _leaves[i]; node >= 0; node = _parents[node]) counts[node]--;
    }

    internal BoxCollision(HullCollider[] boxes, bool parts = false)
    {
        Boxes = boxes;
        Parts = parts;
        _nodes = new Node[checked(boxes.Length * 2 - 1)];
        _parents = new int[_nodes.Length];
        _leaves = new int[boxes.Length];
        _first = new int[boxes[^1].Owner + 2];
        _first[^1] = boxes.Length;
        var bounds = new Vector3[boxes.Length];
        MinimumSide = float.PositiveInfinity;
        for (int i = 0; i < boxes.Length; i++)
        {
            ref readonly var box = ref boxes[i];
            if (box.Box == 0) _first[box.Owner] = i;
            bounds[i] = box.Half;
            if (!parts) continue;
            bounds[i] = OrientedBounds(box.Half, box.Orientation);
            Radius = Math.Max(Radius, MathF.BitIncrement((Vector3.Abs(box.Center) + bounds[i]).Length()));
            MinimumSide = Math.Min(MinimumSide, 2 * Math.Min(box.Half.X, Math.Min(box.Half.Y, box.Half.Z)));
        }
        IntactCounts = new int[_nodes.Length];
        var ids = Enumerable.Range(0, boxes.Length).ToArray();
        var next = 0;
        Build(0, ids.Length, -1);
        void Build(int start, int count, int parent)
        {
            var slot = next++;
            _parents[slot] = parent; IntactCounts[slot] = count;
            if (count == 1) _leaves[ids[start]] = slot;
            var low = new Vector3(float.PositiveInfinity); var high = new Vector3(float.NegativeInfinity);
            for (var i = start; i < start + count; i++)
            {
                var id = ids[i];
                low = Vector3.Min(low, boxes[id].Center - bounds[id]);
                high = Vector3.Max(high, boxes[id].Center + bounds[id]);
            }
            if (parts)
                for (int axis = 0; axis < 3; axis++)
                {
                    low[axis] = MathF.BitDecrement(low[axis]);
                    high[axis] = MathF.BitIncrement(high[axis]);
                }
            if (count > 1)
            {
                var extent = high - low;
                var axis = extent.X >= extent.Y && extent.X >= extent.Z ? 0 : extent.Y >= extent.Z ? 1 : 2;
                Array.Sort(ids, start, count, Comparer<int>.Create((a, b) => { var c = boxes[a].Center[axis].CompareTo(boxes[b].Center[axis]); return c == 0 ? a.CompareTo(b) : c; }));
                Build(start, count / 2, slot); Build(start + count / 2, count - count / 2, slot);
            }
            _nodes[slot] = new Node(low, high, count == 1 ? ids[start] : -1, next, count == 1 ? boxes[ids[start]].Owner : -1);
        }
    }

    internal bool Next(ref int cursor, Vector3 low, Vector3 high, ReadOnlySpan<ulong> alive, ref int visits, out int id, ReadOnlySpan<int> counts = default)
    {
        while (cursor < _nodes.Length && visits > 0)
        {
            visits--;
            var index = cursor++;
            var n = _nodes[index];
            if (!counts.IsEmpty && counts[index] == 0) { cursor = n.End; continue; }
            if (low.X > n.Max.X || low.Y > n.Max.Y || low.Z > n.Max.Z || high.X < n.Min.X || high.Y < n.Min.Y || high.Z < n.Min.Z)
            { cursor = n.End; continue; }
            if (n.Id >= 0 && BlockSet.Has(alive, n.Owner)) { id = n.Id; return true; }
        }
        id = -1; return false;
    }

    // Leave room for rounding in the three rotated axes and their weighted sum, even on a thin diagonal.
    internal static Vector3 OrientedBounds(Vector3 half, Quaternion q) =>
        Vector3.Abs(HullRotation.Rotate(Vector3.UnitX, q)) * half.X +
        Vector3.Abs(HullRotation.Rotate(Vector3.UnitY, q)) * half.Y +
        Vector3.Abs(HullRotation.Rotate(Vector3.UnitZ, q)) * half.Z +
        new Vector3((half.X + half.Y + half.Z) * (16f / (1 << 23)));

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
        axes[3] = T.Rotate(Vector3.UnitX, rotation);
        axes[4] = T.Rotate(Vector3.UnitY, rotation);
        axes[5] = T.Rotate(Vector3.UnitZ, rotation);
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
