using System.Numerics;

namespace Prospect.Game.World;

/// <summary>
/// Allocation-free geometry of a box about its middle: what every solid is, a part's hidden boxes and loose bodies
/// alike. Corners are numbered by bits, 1 for +x, 2 for +y and 4 for +z; sides two an axis, the plus side first
/// (+X, -X, +Y, -Y, +Z, -Z).
/// </summary>
public static class BoxShape
{
    /// <summary>The eight corners in corner order; the destination needs eight slots. Returns eight.</summary>
    public static int Vertices(Vector3 half, Span<Vector3> vertices)
    {
        for (var i = 0; i < 8; i++)
            vertices[i] = Corner(i, half);
        return 8;
    }

    /// <summary>How far the box reaches from its middle along a direction.</summary>
    public static float Support(Vector3 half, Vector3 direction) => Vector3.Dot(half, Vector3.Abs(direction));

    /// <summary>The point of the solid box nearest <paramref name="point"/>.</summary>
    public static Vector3 Closest(Vector3 half, Vector3 point) => Vector3.Clamp(point, -half, half);

    /// <summary>A corner's position from the middle, for a box of half extents <paramref name="half"/>.</summary>
    public static Vector3 Corner(int corner, Vector3 half) =>
        new Vector3((corner & 1) * 2 - 1, ((corner >> 1) & 1) * 2 - 1, ((corner >> 2) & 1) * 2 - 1) * half;

    /// <summary>The four corners of one side, as corner numbers, counter-clockwise seen from outside. Needs four slots.</summary>
    public static int Face(int side, Span<int> corners)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)side, 5u, nameof(side));
        var axis = side >> 1;
        var sign = (side & 1) == 0 ? 1 : -1;
        var t1 = (axis + 1) % 3;
        var t2 = (axis + 2) % 3;
        for (var i = 0; i < 4; i++)
        {
            // (-,-), (+,-), (+,+), (-,+) across the face is counter-clockwise seen from +axis; reversed from -axis.
            var k = sign > 0 ? i : 3 - i;
            corners[i] = Bits(axis, sign, t1, k is 1 or 2 ? 1 : -1, t2, k >= 2 ? 1 : -1);
        }

        return 4;
    }

    /// <summary>The outward unit normal of a side.</summary>
    public static Vector3 FaceNormal(int side)
    {
        var normal = Vector3.Zero;
        normal[side >> 1] = (side & 1) == 0 ? 1 : -1;
        return normal;
    }

    private static int Bits(int a, int sa, int b, int sb, int c, int sc) =>
        (sa > 0 ? 1 << a : 0) | (sb > 0 ? 1 << b : 0) | (sc > 0 ? 1 << c : 0);
}
