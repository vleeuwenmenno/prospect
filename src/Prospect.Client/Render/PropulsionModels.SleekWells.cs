using System.Numerics;
using Prospect.Game.World;

namespace Prospect.Client.Render;

internal static partial class PropulsionModels
{
    // Open to +Y. The walls sit outside the rack's entire packed grid, including the lift path.
    // The deck is deeper for cargo than for modules, whose sockets define its exact height.
    private static void SleekWell(in Sleek s, in ResolvedPart part)
    {
        var k = s.K;
        var h = k.H;
        var end = Reach(part, out _);
        var role = part.Definition.Role;
        var service = role == "serviceBay";
        var rack = role == "cargoRack";
        var drone = role == "droneBay";
        var f = k.L.Flange * h;
        var deck = (drone ? -.52f : -.79f) * h;
        for (int i = 0; i < part.Definition.Nodes.Length; i++)
            if (part.Node(i).Kind == PartJoin.Slot)
                deck = part.Node(i).At.Y / 1000f;

        Span<Vector2> outline = stackalloc Vector2[8];
        k.Outline(outline, s.Body);
        var g = k.Space;
        var count = rack ? part.Steps : 2;
        var pitch = (end - 2 * f) / count;
        var high = (service ? .82f : .96f) * h;
        var inner = (service ? .66f : .78f) * h;
        var width = (s.Body - inner) * .5f;
        var light = role switch { "oreHopper" => s.Accent, "droneBay" => s.Drive, _ => s.Strip };
        for (int side = -1; side <= 1; side += 2)
        {
            var lip = SleekJoint(s, side < 0 ? 0 : end, -side);
            var wall = side < 0 ? f : end - f;
            g.Loft(outline, lip, outline, wall, Vector2.Zero, s.Panel, 1);
            g.Cap(outline, Vector2.Zero, wall, -side, s.Trim);

            var x = side * (inner + width);
            var low = -.91f * h;
            var mid = .5f * (high + low);
            var half = .5f * (high - low);
            Case(k, x, mid, width - s.SeamDepth, half - s.SeamDepth, f, end - f, s.Seam, .6f * width, false);
            for (int i = 0; i < count; i++)
            {
                var z = f + i * pitch;
                Case(k, x, mid, width, half, z + s.SeamHalf, z + pitch - s.SeamHalf, s.Hull, .6f * width);
                var at = new Vector3(x, high, z);
                k.Bar(at + Vector3.UnitZ * (.16f * pitch), at + Vector3.UnitZ * (.84f * pitch), Vector3.UnitY, .18f * width, .006f * h, light);
            }
        }
        Case(k, 0, .5f * (deck - s.Body - .01f * h), inner + width, .5f * (deck + s.Body - .01f * h), f, end - f, s.Panel, .05f * h, false);
        if (service || drone)
        {
            // Socket and landing marks terminate at the deck, clear of the load.
            var radius = (service ? .46f : .57f) * h;
            for (int i = 0; i < 4; i++)
            {
                var n = Cardinal(i);
                var p = new Vector3(n.X * radius, deck - .006f * h, .5f * end + n.Y * radius);
                var t = new Vector3(-n.Y, 0, n.X) * (.72f * radius);
                k.Bar(p - t, p + t, Vector3.UnitY, .018f * h, .006f * h, light);
            }
        }
        else if (!rack)
        {
            // Four uninterrupted facets funnel ore from the inner walls and end bulkheads down to the glowing mouth.
            var midZ = .5f * end;
            var halfZ = midZ - f;
            for (int i = 0; i < 4; i++)
            {
                var axis = Cardinal(i);
                var n = new Vector3(axis.X, 0, axis.Y);
                var t = Vector3.Cross(n, Vector3.UnitY);
                var reach = n.X != 0f ? inner : halfZ;
                var span = t.X != 0f ? inner : halfZ;
                var rim = new Vector3(0f, .88f * h, midZ) + reach * n;
                var jaw = new Vector3(0f, -.1f * h, midZ) + .55f * h * n;
                k.Face(rim - t * span, rim + t * span, jaw + t * (.55f * h), jaw - t * (.55f * h), -n, s.Trim);
                k.Bar(jaw - t * (.53f * h), jaw + t * (.53f * h), Vector3.UnitY, .02f * h, .02f * h, light);
            }
        }
    }

    private static void SleekCover(in Sleek s, in ResolvedPart part)
    {
        var k = s.K;
        var h = k.H;
        var c = k.L.BayCover;
        var from = h * (k.L.Flange + c.EndGap);
        var to = Reach(part, out _) - from;
        var mid = .5f * (c.Top + c.Bottom) * h;
        var half = .5f * (c.Top - c.Bottom) * h;
        var width = .5f * (c.HalfWidth * h - s.SeamHalf);
        Case(k, 0, mid, width, half - s.SeamDepth, from + s.SeamHalf, to - s.SeamHalf, s.Seam, s.SeamHalf);
        for (int side = -1; side <= 1; side += 2)
        {
            var x = side * (width + s.SeamHalf);
            Case(k, x, mid, width, half, from, to, s.Hull, .48f * half);
            k.Bar(new(x, c.Top * h, from + .16f * h), new(x, c.Top * h, from + .48f * h), Vector3.UnitY, .014f * h, .005f * h, s.Strip);
        }
    }
}
