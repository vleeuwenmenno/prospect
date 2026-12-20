using System.Numerics;

namespace Prospect.Client.Render;

internal static partial class PropulsionModels
{
    // A square beam along a grid axis, centred on a point, reaching that far either side, with both ends capped.
    private static void Bar(List<MeshVertex> vertices, List<uint> indices, Vector3 centre, int axis, float reach, float hu, float hv, float tag)
    {
        var g = new Geometry(vertices, indices, new Frame(centre, Unit(axis), Unit((axis + 1) % 3), Unit((axis + 2) % 3), reach));
        Span<Vector2> rect = stackalloc Vector2[4];
        Rectangle(rect, hu, hv);
        g.Loft(rect, 0f, rect, 2f * reach, Vector2.Zero, tag, 1f);
        g.Cap(rect, Vector2.Zero, 0f, -1f, tag);
        g.Cap(rect, Vector2.Zero, 2f * reach, 1f, tag);
    }

    // A flat bar between two points: <paramref name="width"/> across in the plane of <paramref name="across"/>, that
    // and <paramref name="depth"/> deep either side of it, both ends capped.
    private static void BeamBetween(List<MeshVertex> vertices, List<uint> indices, Vector3 from, Vector3 to, Vector3 across, float width, float depth, float tag)
    {
        var along = to - from;
        var length = along.Length();
        if (length < 1e-5f)
            return;
        var n = along / length;
        var v = Vector3.Normalize(Vector3.Cross(n, across));
        var u = Vector3.Cross(v, n);
        var g = new Geometry(vertices, indices, new Frame(0.5f * (from + to), n, u, v, 0.5f * length));
        Span<Vector2> rect = stackalloc Vector2[4];
        Rectangle(rect, width, depth);
        g.Loft(rect, 0f, rect, length, Vector2.Zero, tag, 1f);
        g.Cap(rect, Vector2.Zero, 0f, -1f, tag);
        g.Cap(rect, Vector2.Zero, length, 1f, tag);
    }

    /// <summary>
    /// The normal length that carries a paint to the mesh shader: 3.5 plus a colour of five bits a channel, centred in
    /// its step, so <c>mesh.vert</c> reads it back exactly. Bare metal (<see cref="Tag"/>) stays below 3.
    /// </summary>
    public static float Paint(ReadOnlySpan<float> rgb)
    {
        static int Level(float c) => Math.Clamp((int)MathF.Round(c * 31f), 0, 31);
        var code = (Level(rgb[0]) << 10) | (Level(rgb[1]) << 5) | Level(rgb[2]);
        return 3.5f + (code + 0.5f) / 32768f;
    }

    /// <summary>The normal length of a steady light of <paramref name="share"/> of a colour (<see cref="Emissive"/>'s range).</summary>
    public static float Glow(ReadOnlySpan<float> rgb, float share)
    {
        int Level(float c) => Math.Clamp((int)MathF.Round(c * share * 31f), 0, 31);
        var code = (Level(rgb[0]) << 10) | (Level(rgb[1]) << 5) | Level(rgb[2]);
        return 4.5f + (code + 0.5f) / 32768f;
    }

    /// <summary>Encodes an emissive RGB colour in the normal length (<c>4.5..</c>), read by <c>mesh.vert</c>.</summary>
    public static float Emissive(uint rgb)
    {
        static int Level(uint c) => Math.Clamp((int)MathF.Round(c / 255f * 31f), 0, 31);
        var code = (Level((rgb >> 16) & 0xFF) << 10) | (Level((rgb >> 8) & 0xFF) << 5) | Level(rgb & 0xFF);
        return 4.5f + (code + 0.5f) / 32768f;
    }

    /// <summary>The paint a normal's length carries, as <c>mesh.vert</c> reads it; false for plating and bare metal.</summary>
    public static bool PaintOf(float length, out Vector3 rgb)
    {
        rgb = default;
        // At 4.5 and over the colour is light the part gives off (Emissive), not paint.
        if (length < 3.25f || length >= 4.5f)
            return false;
        var code = (int)MathF.Floor((length - 3.5f) * 32768f);
        rgb = new Vector3((code >> 10) & 31, (code >> 5) & 31, code & 31) / 31f;
        return true;
    }
}
