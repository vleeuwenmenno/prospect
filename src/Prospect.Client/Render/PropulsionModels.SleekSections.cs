using System.Numerics;
using Prospect.Game.World;

namespace Prospect.Client.Render;

internal static partial class PropulsionModels
{
    // A pressure hull, a narrow enclosed spine, a banded tank or a dark ore vault. Each length step
    // adds one panel with its own waist and one seam. Keep the ends full width for either neighbour.
    private static void SleekSegment(in Sleek s, in ResolvedPart part)
    {
        var k = s.K;
        var h = k.H;
        var role = part.Definition.Role;
        var front = SleekJoint(s, 0, 1);
        var back = SleekJoint(s, Reach(part, out _), -1);
        var pitch = (back - front) / part.Steps;
        var waist = role switch { "truss" => .66f, "tank" => .95f, "oreBin" => .93f, _ => 1f } * s.Body;
        Span<Section> rings = new Section[3 * part.Steps + 1];
        Span<float> tags = new float[24 * part.Steps];
        rings[0] = s.Full(front);
        for (int i = 0; i < part.Steps; i++)
        {
            var z = front + pitch * i;
            var cut = (role == "tank" ? .55f : k.L.Chamfer) * waist;
            rings[3 * i + 1] = new(z + .16f * pitch, waist, -waist, waist, cut);
            rings[3 * i + 2] = rings[3 * i + 1] with { Z = z + .84f * pitch };
            rings[3 * i + 3] = s.Full(i + 1 == part.Steps ? back : z + pitch, true);
            for (int face = 0; face < 8; face++)
            {
                var shell = face switch
                {
                    4 or 5 or 6 => s.Panel,
                    1 when role == "oreBin" => s.Trim,
                    3 or 7 when role == "truss" => s.Trim,
                    _ => s.Hull
                };
                var band = role switch { "tank" => s.Panel, "oreBin" => s.Hull, "truss" => s.Panel, _ => shell };
                tags[i * 24 + face] = tags[i * 24 + 16 + face] = band;
                tags[i * 24 + 8 + face] = shell;
            }
            var light = role == "oreBin" ? s.Accent : s.Strip;
            for (int side = -1; side <= 1; side += 2)
            {
                var normal = Vector3.Normalize(new Vector3(side, 1, 0));
                var at = new Vector3(side * (waist - .5f * cut), waist - .5f * cut, z) + normal * (.004f * h);
                k.Bar(at + Vector3.UnitZ * (.25f * pitch), at + Vector3.UnitZ * (.67f * pitch), normal, .016f * h, .005f * h, light);
            }
        }
        SleekHull(s, rings, tags);
    }

    private static void SleekAdapter(in Sleek s, in ResolvedPart part, in Sleek big)
    {
        var front = SleekJoint(s, 0, 1);
        var back = SleekJoint(big, Reach(part, out _), -1);
        var neck = MathF.Max(part.Box(0).Min.Z, part.Box(1).Min.Z) / 1000f;
        // The flare starts only after the narrow box ends.
        Span<Section> rings = [s.Full(front), s.Full(neck * .6f, true), s.Full(neck), big.Full(back - .12f * big.K.H, true), big.Full(back)];
        float H = s.Hull, P = s.Panel, T = s.Trim;
        SleekHull(s, rings, [
            H, H, H, H, P, P, P, H,
            T, T, T, T, T, T, T, T,
            P, H, P, H, P, P, P, H,
            H, H, H, H, P, P, P, H]);
    }

    // A capped taper. The hardpoint flares out to carry a stack, the tail narrows to a dark inset.
    private static void SleekEnd(in Sleek s, in ResolvedPart part)
    {
        var k = s.K;
        var end = Reach(part, out _);
        var mount = part.Definition.Role == "hardpoint";
        var lip = mount ? SleekJoint(s, end, -1) : SleekJoint(s, 0, 1);
        var half = (mount ? .58f : .36f) * k.H;
        var tip = new Section(mount ? 0 : end, half, -half, half, k.Cut(half));
        var full = s.Full(lip);
        var shoulder = full with { Z = float.Lerp(lip, tip.Z, .24f), Groove = true };
        var rim = tip with { Z = float.Lerp(tip.Z, lip, .13f) };
        Span<Section> rings = [full, shoulder, rim, tip];
        if (mount) rings.Reverse();
        float H = s.Hull, P = s.Panel, T = s.Trim;
        SleekHull(s, rings, [
            T, T, T, T, T, T, T, T,
            P, H, P, H, P, P, P, H,
            T, T, T, T, T, T, T, T]);
        Span<Vector2> cap = stackalloc Vector2[8];
        tip.Outline(cap);
        k.Space.Cap(cap, Vector2.Zero, tip.Z, mount ? -1 : 1, s.Seam);
        if (!mount)
            k.Bar(new(-.2f * k.H, 0, end), new(.2f * k.H, 0, end), Vector3.UnitZ, .02f * k.H, .007f * k.H, s.Strip);
    }

    // Each tread fits under the mounting plane. A single tilted pad would bridge the steps of a wedge.
    private static void SleekPlate(in Sleek s, in ResolvedPart part)
    {
        var k = s.K;
        for (int i = 0; i < part.Definition.Boxes.Length; i++)
        {
            var box = part.Box(i);
            var x = box.Max.X / 1000f;
            var y = (box.Max.Y + box.Min.Y) / 2000f;
            var half = (box.Max.Y - box.Min.Y) / 2000f - s.SeamHalf;
            var top = box.Max.Z / 1000f;
            var bevel = .32f * half;
            Case(k, 0, y, x, half, 0, .24f * top, s.Trim, bevel);
            Case(k, 0, y, .98f * x, half, .24f * top, .75f * top, s.Hull, bevel);
            Case(k, 0, y, .9f * x, .95f * half, .75f * top, top - .008f * x, s.Panel, bevel);
            k.Bar(new(-.44f * x, y, top - .005f * x), new(.44f * x, y, top - .005f * x), Vector3.UnitZ, .015f * x, .005f * x, s.Strip);
        }
    }
}
