using System.Numerics;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using Prospect.Client.Render;
using Prospect.Client.Ui;
using Prospect.Client.World;
using Prospect.Game.World;

namespace Prospect.Client.Screens;

internal sealed partial class ScreenHost
{
    // The overlay follows the same projection as block outlines. Reserve space for the target first; a mark that would
    // crowd another, or comes after the table is full, is drawn as a dot alone, so every free node can be found.
    // An open stack end is marked from every side, as in KSP; a surface or a slot only from the side it faces.
    // The centre of mass must remain visible even inside a closed hull.
    internal static void DrawPartMarks(ImDrawListPtr draw, WorldView world, Double3 origin, Quaternion turn,
        ReadOnlySpan<PartMark> compatible, Vector3? centre, ShipPartLook look, float scale = 1)
    {
        if (compatible.IsEmpty && centre is null) return;
        var screen = ImGui.GetIO().DisplaySize;
        Span<float2> occupied = stackalloc float2[64];
        Span<float2> ring = stackalloc float2[32];
        int count = 0;
        var ink = MarkColour(look.Ink);
        float stroke = Math.Max(1, Kit.Px((look.LineWidth) * scale));
        for (int pass = 0; pass < 2; pass++)
            foreach (ref readonly var mark in compatible)
            {
                if (mark.Target != (pass == 0)) continue;
                var at = origin + Vector3.Transform(mark.Position, turn);
                if (mark.HalfU > 0)
                {
                    var across = Vector3.Transform(mark.X * mark.HalfU, turn);
                    var along = Vector3.Transform(mark.Y * mark.HalfV, turn);
                    if (world.Project(at + across + along, out ring[0]) && world.Project(at - across + along, out ring[1]) &&
                        world.Project(at - across - along, out ring[2]) && world.Project(at + across - along, out ring[3]))
                    {
                        draw.AddPolyline(ring[..4], ink, ImDrawFlags.Closed, stroke * 3);
                        draw.AddPolyline(ring[..4], mark.Refused ? Theme.Bad : MarkColour(look.Snap), ImDrawFlags.Closed, stroke);
                    }
                    continue;
                }
                if (!world.Project(at, out var p) || p.X < 0 || p.Y < 0 || p.X > screen.X || p.Y > screen.Y) continue;
                var x = Vector3.Transform(mark.X, turn);
                var y = Vector3.Transform(mark.Y, turn);
                if (!mark.Target && mark.Kind != PartJoin.Stack && Vector3.Dot(Vector3.Cross(x, y), world.CameraPosition.RelativeTo(at)) < 0) continue;
                float radius = Math.Max(1, Kit.Px((mark.Target ? look.SnapRadius : look.MarkRadius) * scale));
                bool crowded = count == occupied.Length;
                for (int i = 0; i < count && !crowded; i++)
                {
                    var delta = occupied[i] - p;
                    if (delta.X * delta.X + delta.Y * delta.Y < 9 * radius * radius) crowded = true;
                }
                var color = MarkColour(mark.Target ? look.Snap : mark.Kind == PartJoin.Stack ? look.Node : mark.Kind == PartJoin.Slot ? look.Slot : look.Surface);
                if (crowded)
                {
                    draw.AddCircleFilled(p, stroke * 3, ink);
                    draw.AddCircleFilled(p, stroke * 2, color);
                    continue;
                }
                occupied[count++] = p;
                var u = new float2(Vector3.Dot(x, world.CameraRight), -Vector3.Dot(x, world.CameraUp));
                var v = new float2(Vector3.Dot(y, world.CameraRight), -Vector3.Dot(y, world.CameraUp));
                int sides = mark.Kind == PartJoin.Stack ? ring.Length : 4;
                for (int i = 0; i < sides; i++)
                {
                    float angle = MathF.Tau * i / sides + (mark.Kind == PartJoin.Slot ? MathF.PI / 4 : 0);
                    ring[i] = p + (u * MathF.Cos(angle) + v * MathF.Sin(angle)) * radius;
                }
                draw.AddPolyline(ring[..sides], ink, ImDrawFlags.Closed, stroke * 3);
                draw.AddPolyline(ring[..sides], color, ImDrawFlags.Closed, stroke);
                draw.AddCircleFilled(p, stroke * 2, ink);
                draw.AddCircleFilled(p, stroke, color);
                if (mark.Target)
                {
                    draw.AddCircle(p, radius + stroke * 2, ink, 40, stroke * 3);
                    draw.AddCircle(p, radius + stroke * 2, color, 40, stroke);
                }
            }
        if (centre is not { } mass || !world.Project(origin + Vector3.Transform(mass, turn), out var middle)) return;
        var gold = MarkColour(look.Mass);
        float r = Math.Max(1, Kit.Px((look.MassRadius) * scale));
        draw.AddCircleFilled(middle, r + stroke, ink, 40);
        draw.AddCircle(middle, r, gold, 40, stroke);
        for (int i = 0; i < 2; i++)
        {
            ring[0] = middle;
            for (int j = 0; j <= 12; j++)
            {
                float angle = i * MathF.PI + j * MathF.PI / 24;
                ring[j + 1] = middle + new float2(MathF.Cos(angle), MathF.Sin(angle)) * (r - stroke);
            }
            draw.AddConvexPolyFilled(ring[..14], gold);
        }
    }

    private static ImColor8 MarkColour(float[] rgb)
    {
        static byte Srgb(float x) => (byte)MathF.Round(255 * (x <= .0031308f ? 12.92f * x : 1.055f * MathF.Pow(x, 1 / 2.4f) - .055f));
        return new(Srgb(rgb[0]), Srgb(rgb[1]), Srgb(rgb[2]), 255);
    }
}
