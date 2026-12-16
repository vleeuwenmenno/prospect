using System.Numerics;

namespace Prospect.Game.World;

/// <summary>A solid in design space. Owner indexes health. Box indexes the owner's local geometry.</summary>
public readonly record struct HullCollider(int Owner, int Box, Vector3 Center, Vector3 Half, Quaternion Orientation, BlockShape Shape)
{
    /// <summary>First entry from outside, with the face in the solid's local axes.</summary>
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
            // The solid half: dot(slant, p - middle) <= 0, with the slant normal of the block's own half extents.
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
                    BlockShapes.Decode(Shape, out _, out var u, out var v, out var su, out var sv);
                    side = Half[v] >= Half[u] ? 2 * u + (su < 0 ? 1 : 0) : 2 * v + (sv < 0 ? 1 : 0);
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

    internal Vector3 Local(Vector3 v) => Orientation == Quaternion.Identity ? v : HullRotation.Unrotate(v, Orientation);
    internal Vector3 Turn(Vector3 v) => Orientation == Quaternion.Identity ? v : HullRotation.Rotate(v, Orientation);
    internal Quaternion In(Quaternion frame) => Orientation == Quaternion.Identity ? frame : Compose(frame, Orientation);
    internal float Support(Vector3 direction) => BlockShapes.Support(Shape, Half, Local(direction));

    // Contacts compose two rotations often. Keep the operation order independent of SIMD quaternion multiplication.
    internal static Quaternion Compose(Quaternion a, Quaternion b)
    {
        var x = a.W * b.X + a.X * b.W + a.Y * b.Z - a.Z * b.Y;
        var y = a.W * b.Y - a.X * b.Z + a.Y * b.W + a.Z * b.X;
        var z = a.W * b.Z + a.X * b.Y - a.Y * b.X + a.Z * b.W;
        var w = a.W * b.W - a.X * b.X - a.Y * b.Y - a.Z * b.Z;
        var scale = 1f / MathF.Sqrt(x * x + y * y + z * z + w * w);
        return new(x * scale, y * scale, z * scale, w * scale);
    }

    internal static HullCollider[] Grid(Vector3[] centers, Vector3[] halves, BlockShape[] shapes)
    {
        var boxes = new HullCollider[centers.Length];
        for (int i = 0; i < boxes.Length; i++)
            boxes[i] = new(i, 0, centers[i], halves[i], Quaternion.Identity, shapes[i]);
        return boxes;
    }

    /// <summary>Expands a validated tree in part order and then catalogue order, about the command part.</summary>
    public static HullCollider[] Expand(PartTree tree)
    {
        var boxes = new HullCollider[tree.BoxCount];
        int next = 0;
        for (int i = 0; i < tree.Parts.Length; i++)
        {
            var part = tree.Resolved[i];
            var pose = tree.Poses[i];
            var orientation = Rotation(pose);
            for (int j = 0; j < part.Definition.Boxes.Length; j++)
            {
                var box = part.Box(j);
                var low = box.Min.Metres;
                var high = box.Max.Metres;
                var center = pose.Point((low + high) * 0.5);
                boxes[next++] = new(i, j, center.RelativeTo(default), ((high - low) * 0.5).RelativeTo(default), orientation, BlockShape.Box);
            }
        }
        return boxes;
    }

    // Recover the largest component first. The trace alone loses precision near a half turn.
    private static Quaternion Rotation(in PartPose p)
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

// Specialize the hot loops once per arithmetic convention. The grid calculation is part of live prediction.
internal interface IContactFrame
{
    static abstract Vector3 Rotate(Vector3 v, Quaternion q);
}

internal readonly struct GridFrame : IContactFrame
{
    public static Vector3 Rotate(Vector3 v, Quaternion q) => Vector3.Transform(v, q);
}

internal readonly struct PartFrame : IContactFrame
{
    public static Vector3 Rotate(Vector3 v, Quaternion q) => HullRotation.Rotate(v, q);
}
