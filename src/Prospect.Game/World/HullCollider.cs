using System.Numerics;

namespace Prospect.Game.World;

/// <summary>
/// One solid of a hull in the design's own space, metres about its pivot: what collides, is picked and names a
/// contact. A block of a block ship is one of these, never turned, a wedge keeping its slant; a part of a part ship
/// has one for each of its hidden boxes, turned as the part is. <see cref="Owner"/> is what lives and takes damage, the
/// block or the part, and <see cref="Box"/> is the solid's place among its owner's.
/// </summary>
/// <param name="Owner">The block, or the part in the tree's order: the index of its alive bit and its hit points.</param>
/// <param name="Box">Which of the owner's solids this is, from zero: for a part, its box in the catalogue's order.</param>
/// <param name="Center">The solid's middle.</param>
/// <param name="Half">Half its size along its own axes.</param>
/// <param name="Orientation">Its own axes in the design's space: a unit quaternion, identity for a block.</param>
/// <param name="Shape">A box, or a block's wedge: the slant is in the solid's own axes.</param>
public readonly record struct HullCollider(int Owner, int Box, Vector3 Center, Vector3 Half, Quaternion Orientation, BlockShape Shape)
{
    /// <summary>
    /// Where a ray first enters the solid from outside, and through which of its own faces (two an axis, the minus
    /// side first; a wedge's slant counts as the face it stands in for). False when it misses or starts inside.
    /// </summary>
    public bool Enter(Vector3 origin, Vector3 direction, out float distance, out int side)
    {
        var center = Center;
        if (Orientation != Quaternion.Identity)
        {
            origin = Local(origin - Center);
            direction = Local(direction);
            center = default;
        }

        distance = 0f;
        side = -1;
        var near = float.NegativeInfinity;
        var far = float.PositiveInfinity;
        for (var axis = 0; axis < 3; axis++)
        {
            var low = center[axis] - Half[axis];
            var high = center[axis] + Half[axis];
            var o = origin[axis];
            var d = direction[axis];
            if (MathF.Abs(d) < 1e-9f)
            {
                if (o < low || o > high)
                    return false;
                continue;
            }

            var a = (low - o) / d;
            var b = (high - o) / d;
            // Entering through the low face means coming in from the negative side, which is that axis's minus side.
            var enterSide = 2 * axis + (d > 0 ? 1 : 0);
            if (a > b)
                (a, b) = (b, a);
            if (a > near)
            {
                near = a;
                side = enterSide;
            }

            far = Math.Min(far, b);
            if (near > far)
                return false;
        }

        if (Shape != BlockShape.Box)
        {
            // The solid half: dot(slant, p - middle) <= 0, with the slant normal of the solid's own half extents.
            var slant = BlockShapes.Slant(Shape, Half);
            var o = Vector3.Dot(slant, origin - center);
            var d = Vector3.Dot(slant, direction);
            if (MathF.Abs(d) < 1e-9f)
            {
                if (o > 0f)
                    return false;
            }
            else if (d < 0f)
            {
                var t = -o / d;
                if (t > near)
                {
                    near = t;
                    side = SlantEntry();
                }
            }
            else
            {
                far = Math.Min(far, -o / d);
            }

            if (near > far)
                return false;
        }

        if (near < 0f || side < 0)
            return false;
        distance = near;
        return true;
    }

    /// <summary>
    /// The side a ray through a wedge's slant counts as: of the two the slant stands in for, the one with the larger
    /// face, the first of the wedge's two axes when they are equal.
    /// </summary>
    public int SlantEntry()
    {
        BlockShapes.Decode(Shape, out _, out var u, out var v, out var su, out var sv);
        return Half[v] >= Half[u] ? 2 * u + (su < 0 ? 1 : 0) : 2 * v + (sv < 0 ? 1 : 0);
    }

    /// <summary>A direction of the design's space in the solid's own axes.</summary>
    internal Vector3 Local(Vector3 v) => Orientation == Quaternion.Identity ? v : HullRotation.Unrotate(v, Orientation);

    /// <summary>A direction of the solid's own axes in the design's space.</summary>
    internal Vector3 Turn(Vector3 v) => Orientation == Quaternion.Identity ? v : HullRotation.Rotate(v, Orientation);

    /// <summary>The solid's axes in the space its hull's <paramref name="frame"/> turns the design into.</summary>
    internal Quaternion In(Quaternion frame) => Orientation == Quaternion.Identity ? frame : Compose(frame, Orientation);

    /// <summary>How far the solid reaches from its middle along a direction of the design's space.</summary>
    internal float Support(Vector3 direction) => BlockShapes.Support(Shape, Half, Local(direction));

    /// <summary>
    /// The turn that does <paramref name="b"/> and then <paramref name="a"/>, of unit length. Written out, so the
    /// order of its operations is the same on every machine; the library's product may be reordered for a vector unit.
    /// </summary>
    internal static Quaternion Compose(Quaternion a, Quaternion b)
    {
        var x = a.W * b.X + a.X * b.W + a.Y * b.Z - a.Z * b.Y;
        var y = a.W * b.Y - a.X * b.Z + a.Y * b.W + a.Z * b.X;
        var z = a.W * b.Z + a.X * b.Y - a.Y * b.X + a.Z * b.W;
        var w = a.W * b.W - a.X * b.X - a.Y * b.Y - a.Z * b.Z;
        var scale = 1f / MathF.Sqrt(x * x + y * y + z * z + w * w);
        return new(x * scale, y * scale, z * scale, w * scale);
    }

    /// <summary>A block ship's solids: one a block, in block order, never turned.</summary>
    internal static HullCollider[] Grid(Vector3[] centers, Vector3[] halves, BlockShape[] shapes)
    {
        var boxes = new HullCollider[centers.Length];
        for (var i = 0; i < boxes.Length; i++)
            boxes[i] = new(i, 0, centers[i], halves[i], Quaternion.Identity, shapes[i]);
        return boxes;
    }

    /// <summary>
    /// A part ship's solids: every hidden box of every part of a validated tree, part by part in the tree's order and
    /// box by box in the catalogue's, about the command part's pivot. A box's millimetres and its part's pose are
    /// exact figures; what is rounded here, once, is the middle, the half size and the turn to single precision.
    /// </summary>
    public static HullCollider[] Expand(PartTree tree)
    {
        var boxes = new HullCollider[tree.BoxCount];
        var next = 0;
        for (var i = 0; i < tree.Parts.Length; i++)
        {
            next += Expand(tree.Resolved[i], tree.Poses[i], i, boxes.AsSpan(next));
        }

        return boxes;
    }

    internal static int Expand(in ResolvedPart part, in PartPose pose, int owner, Span<HullCollider> boxes)
    {
        var next = 0;
        var orientation = TurnOf(pose);
        for (var j = 0; j < part.Definition.Boxes.Length; j++)
        {
            var box = part.Box(j);
            var low = box.Min.Metres;
            var high = box.Max.Metres;
            var center = pose.Point((low + high) * 0.5);
            var half = (high - low) * 0.5;
            boxes[next++] = new(owner, j, new((float)center.X, (float)center.Y, (float)center.Z), new((float)half.X, (float)half.Y, (float)half.Z), orientation, BlockShape.Box);
        }
        return next;
    }

    /// <summary>
    /// A pose's turn as a unit quaternion, in doubles and <see cref="Math.Sqrt"/> alone, rounded once at the end.
    /// The largest component is recovered first: the trace alone loses precision near a half turn.
    /// </summary>
    internal static Quaternion TurnOf(in PartPose p)
    {
        var x = p.X;
        var y = p.Y;
        var z = p.Z;
        double a, b, c, d;
        if (x.X + y.Y + z.Z > 0)
            (a, b, c, d) = (y.Z - z.Y, z.X - x.Z, x.Y - y.X, 1 + x.X + y.Y + z.Z);
        else if (x.X >= y.Y && x.X >= z.Z)
            (a, b, c, d) = (1 + x.X - y.Y - z.Z, x.Y + y.X, x.Z + z.X, y.Z - z.Y);
        else if (y.Y >= z.Z)
            (a, b, c, d) = (x.Y + y.X, 1 - x.X + y.Y - z.Z, y.Z + z.Y, z.X - x.Z);
        else
            (a, b, c, d) = (x.Z + z.X, y.Z + z.Y, 1 - x.X - y.Y + z.Z, x.Y - y.X);
        var length = Math.Sqrt(a * a + b * b + c * c + d * d);
        return new((float)(a / length), (float)(b / length), (float)(c / length), (float)(d / length));
    }
}

/// <summary>
/// The arithmetic a contact turns vectors with. The narrow phase is written once and compiled for each: a struct
/// type argument costs nothing at run time, and the two can never drift apart in anything but their turns.
/// </summary>
internal interface IContactFrame
{
    /// <summary><paramref name="v"/> turned by <paramref name="q"/>.</summary>
    static abstract Vector3 Rotate(Vector3 v, Quaternion q);

    /// <summary>The turn that does <paramref name="b"/> and then <paramref name="a"/>.</summary>
    static abstract Quaternion Compose(Quaternion a, Quaternion b);

    /// <summary>The turn that does <paramref name="b"/> and then <paramref name="a"/>, brought back to unit length.</summary>
    static abstract Quaternion Unit(Quaternion a, Quaternion b);

    /// <summary>What <paramref name="q"/> turns the three axes into.</summary>
    static abstract void Axes(Quaternion q, out Vector3 x, out Vector3 y, out Vector3 z);

    /// <summary>The half extents of the axis-aligned box that holds a box turned by <paramref name="q"/>.</summary>
    static abstract Vector3 Bounds(Vector3 half, Quaternion q);
}

/// <summary>
/// What two block ships, and a loose body against a block ship, have always been worked out with: the library's
/// turn and product. The server and every predicting client run it, so it stays as it is, to the bit, until block
/// ships are gone.
/// </summary>
internal readonly struct GridFrame : IContactFrame
{
    public static Vector3 Rotate(Vector3 v, Quaternion q) => Vector3.Transform(v, q);
    public static Quaternion Compose(Quaternion a, Quaternion b) => a * b;
    public static Quaternion Unit(Quaternion a, Quaternion b) => Quaternion.Normalize(a * b);

    public static void Axes(Quaternion q, out Vector3 x, out Vector3 y, out Vector3 z)
    {
        x = Vector3.Transform(Vector3.UnitX, q);
        y = Vector3.Transform(Vector3.UnitY, q);
        z = Vector3.Transform(Vector3.UnitZ, q);
    }

    public static Vector3 Bounds(Vector3 half, Quaternion q) => BoxCollision.Bounds(half, q);
}

/// <summary>
/// What every contact with a part ship is worked out with: turns as plain arithmetic in a fixed order
/// (<see cref="HullRotation"/>, <see cref="HullCollider.Compose"/>), and bounds rounded outward.
/// </summary>
internal readonly struct PartFrame : IContactFrame
{
    public static Vector3 Rotate(Vector3 v, Quaternion q) => HullRotation.Rotate(v, q);
    public static Quaternion Compose(Quaternion a, Quaternion b) => HullCollider.Compose(a, b);
    public static Quaternion Unit(Quaternion a, Quaternion b) => HullCollider.Compose(a, b);
    public static void Axes(Quaternion q, out Vector3 x, out Vector3 y, out Vector3 z) => HullRotation.Axes(q, out x, out y, out z);
    public static Vector3 Bounds(Vector3 half, Quaternion q) => BoxCollision.OrientedBounds(half, q);
}
