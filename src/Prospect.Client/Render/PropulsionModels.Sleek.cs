using System.Numerics;
using Prospect.Game.World;

namespace Prospect.Client.Render;

// The XS parts' own models and the sleek skin (PartOption.Skin). A sleek part is a closed faceted hull a little inside
// its class's outline, in two tones, with seams cut into it between panels, a dark lip at each joining face, flush dark
// pads where parts are set on it and a few small lights. Its joining faces are the class's own (ShipKit.JointFace), so
// a sleek part meets an industrial one flush. Same boxes, nodes and figures as the industrial skin: a look only.
internal static partial class PropulsionModels
{
    /// <summary>One cross-section of a sleek hull: an octagon of half width <c>Hu</c> from <c>Low</c> to <c>High</c> at <c>Z</c>.</summary>
    private readonly record struct Section(float Z, float Hu, float Low, float High, float Cut, bool Groove = false)
    {
        public Section Lerp(in Section to, float t) => new(float.Lerp(Z, to.Z, t), float.Lerp(Hu, to.Hu, t), float.Lerp(Low, to.Low, t),
            float.Lerp(High, to.High, t), float.Lerp(Cut, to.Cut, t));

        public Section Inside(float by) => new(Z, Hu - by, Low + by, High - by, MathF.Max(0f, Cut - 0.4f * by));

        public Vector2 Centre => new(0f, 0.5f * (Low + High));

        public void Outline(Span<Vector2> points)
        {
            Octagon(points, Hu, 0.5f * (High - Low), Cut);
            var mid = 0.5f * (High + Low);
            for (var k = 0; k < points.Length; k++)
                points[k].Y += mid;
        }
    }

    /// <summary>The sleek skin's paints for one part.</summary>
    private readonly struct Sleek(ShipKit k)
    {
        public readonly ShipKit K = k;
        public readonly float Hull = Paint(k.L.Sleek.Hull), Panel = Paint(k.L.Sleek.Panel), Trim = Paint(k.L.Sleek.Trim),
            Seam = Paint(k.L.Sleek.Seam), Accent = Paint(k.L.Sleek.Accent), Glass = Paint(k.L.Sleek.Glass),
            Strip = Glow(k.L.Sleek.Strip, 1f), Drive = Glow(k.L.Sleek.Drive, 1f);

        /// <summary>The hull's half width: the class's outline less the skin's inset.</summary>
        public float Body => K.H * (1f - K.L.Sleek.Inset);

        public float SeamHalf => 0.5f * K.L.Sleek.SeamWidth * K.H;

        public float SeamDepth => K.L.Sleek.SeamDepth * K.H;

        /// <summary>The hull's full cross-section at <paramref name="z"/>.</summary>
        public Section Full(float z, bool groove = false) => new(z, Body, -Body, Body, K.Cut(Body), groove);
    }

    /// <summary>The sleek model of a part, or false for a role that has none.</summary>
    private static bool BuildSleekPart(ShipKit kit, in ResolvedPart part, IReadOnlyDictionary<string, PartSize> sizes)
    {
        var s = new Sleek(kit);
        switch (part.Definition.Role)
        {
            case "cockpit": SleekCockpit(s, part); break;
            case "engine":
            case PartDefinition.DriveUnitRole: SleekDriveUnit(s, part); break;
            case "thruster": SleekThruster(s, part); break;
            case "ftl" when !InABay(part.Definition, sizes): SleekFtlPod(s, part); break;
            case "adapter":
                var tail = part.Node(0).At.Z > 0 ? part.Node(0) : part.Node(1);
                SleekAdapter(s, part, new Sleek(kit.Sized(sizes[tail.Size].WidthMm / 2000f)));
                break;
            case "fuselage": case "truss": case "tank": case "oreBin": SleekSegment(s, part); break;
            case "tailCap": case "hardpoint": SleekEnd(s, part); break;
            case "cargoRack": case "droneBay": case "oreHopper": case "serviceBay": SleekWell(s, part); break;
            case "seatPlate":
            case "wedgePlate":
            case "wedgePlate30":
            case "wedgePlate45":
                SleekPlate(s, part); return true;
            case "reactor":
            case "battery":
            case "gyro":
            case "shield":
            case "ftl":
            case "gasScanner":
            case "asteroidScanner":
            case "asteroidLocator":
            case "advancedLocator":
            case "sensorMast":
            case "miningLaser":
            case "tractorBeam":
                SleekInstrument(s, part); break;
            default: return false;
        }
        SleekPads(s, part);
        if (PartCovers.Closed(part))
            SleekCover(s, part);
        return true;
    }

    /// <summary>
    /// A hull lofted through <paramref name="rings"/> (z rising), eight tags a span between two rings, one a facet of the
    /// octagon (0 the upper right chamfer, 1 the top, then round anticlockwise seen from +z: 3 is the left side, 5 the
    /// bottom, 7 the right side). At a ring marked as a groove a seam is cut round the hull. Its two ends are left open.
    /// </summary>
    private static void SleekHull(in Sleek s, ReadOnlySpan<Section> rings, ReadOnlySpan<float> tags)
    {
        Span<Vector2> a = stackalloc Vector2[8];
        Span<Vector2> b = stackalloc Vector2[8];
        Span<Vector2> inner = stackalloc Vector2[8];
        var g = s.K.Space;
        var w = s.SeamHalf;
        for (var i = 0; i + 1 < rings.Length; i++)
        {
            var from = rings[i];
            var to = rings[i + 1];
            var span = to.Z - from.Z;
            var start = from.Groove && i > 0 ? from.Lerp(to, w / span) : from;
            var end = to.Groove && i + 2 < rings.Length ? from.Lerp(to, 1f - w / span) : to;
            start.Outline(a);
            end.Outline(b);
            g.Loft(a, start.Z, b, end.Z, from.Centre, tags.Slice(8 * i, 8), 1f);
            if (end.Z >= to.Z)
                continue;
            // The seam: a step down from the panel before it, a floor and a step up to the panel after it.
            var next = rings[i + 2];
            var after = to.Lerp(next, w / (next.Z - to.Z));
            to.Inside(s.SeamDepth).Outline(inner);
            g.Annulus(b, inner, to.Centre, end.Z, 1f, s.Seam);
            g.Loft(inner, end.Z, inner, after.Z, to.Centre, s.Seam, 1f);
            after.Outline(a);
            g.Annulus(a, inner, to.Centre, after.Z, -1f, s.Seam);
        }
    }

    /// <summary>
    /// A joining face of the class at <paramref name="face"/>, the hull running from it toward <paramref name="into"/>
    /// (+1 or -1): the class's port, then a dark lip of the whole outline, stepping in to the hull. Returns where the
    /// hull starts.
    /// </summary>
    private static float SleekJoint(in Sleek s, float face, float into)
    {
        var k = s.K;
        Span<Vector2> outer = stackalloc Vector2[8];
        Span<Vector2> body = stackalloc Vector2[8];
        k.Outline(outer, k.H);
        k.Outline(body, s.Body);
        var lip = face + into * (3f * s.SeamHalf);
        k.JointFace(face, -into, k.H * k.L.Flange);
        var g = k.Space;
        g.Loft(outer, MathF.Min(face, lip), outer, MathF.Max(face, lip), Vector2.Zero, s.Trim, 1f);
        g.Annulus(outer, body, Vector2.Zero, lip, into, s.Trim);
        return lip;
    }

    /// <summary>A sleek part's pads: a flush dark plate under every surface node, from inside the hull up to the node's plane.</summary>
    private static void SleekPads(in Sleek s, in ResolvedPart part)
    {
        var k = s.K;
        Span<Vector2> rect = stackalloc Vector2[8];
        for (var i = 0; i < part.Definition.Nodes.Length; i++)
        {
            // Only a node others are set on gets a pad; a part's own foot stands on its host's.
            if (part.Definition.Nodes[i].OnSurface)
                continue;
            var node = part.Node(i);
            if (node.Kind != PartJoin.Surface)
                continue;
            NodeFrame(node, out var at, out var x, out var y, out var z);
            var hu = node.HalfU / 1000f - 2f * s.SeamHalf;
            var hv = node.HalfV / 1000f - 2f * s.SeamHalf;
            // Waisted or deeper-chamfered segments need a deeper pad root so the pad never floats off the hull.
            var depth = part.Definition.Role is "tank" or "oreBin" ? 0.18f * k.H : (k.L.Sleek.Inset + 0.06f) * k.H;
            Octagon(rect, hu, hv, 0.25f * MathF.Min(hu, hv));
            k.Prism(at - z * depth, at, y, rect, rect, s.Trim, false, true);
        }
    }

    // A wedge nose under a wraparound canopy, the cabin behind it squared off to the class's outline. Glass, seams and the
    // two-tone hull are all flush; the only things standing out are the two navigation lights and a spine light.
    private static void SleekCockpit(in Sleek s, in ResolvedPart part)
    {
        var k = s.K;
        var h = k.H;
        Reach(part, out var tip);
        var shoulder = MathF.Min(part.Box(0).Max.Z, part.Box(1).Max.Z) / 1000f;
        var back = SleekJoint(s, 0f, -1f);
        var b = s.Body;
        Span<Section> rings =
        [
            new(tip, .24f * h, -.66f * h, -.26f * h, .1f * h),
            new(float.Lerp(tip, shoulder, .4f), .68f * h, -.92f * h, .12f * h, .26f * h, true),
            new(shoulder, .94f * b, -b, .6f * h, .34f * h, true),
            s.Full(float.Lerp(shoulder, back, .14f), true),
            s.Full(back),
        ];
        float H = s.Hull, P = s.Panel, G = s.Glass;
        ReadOnlySpan<float> tags =
        [
            H, H, H, H, P, P, P, H,
            G, G, G, H, P, P, P, H,
            G, G, G, H, P, P, P, H,
            H, H, H, P, P, P, P, P,
        ];
        SleekHull(s, rings, tags);
        Span<Vector2> cap = stackalloc Vector2[8];
        rings[0].Outline(cap);
        k.Space.Cap(cap, rings[0].Centre, tip, -1f, s.Trim);

        // The navigation lights at the cabin's shoulders, a spine light aft of the top pad and an accent line down each side.
        var cabin = rings[3].Z;
        for (var side = -1; side <= 1; side += 2)
        {
            k.Light(new(side * b, -.12f * h, cabin + .06f * h), side * Vector3.UnitX, .035f * h, side < 0 ? k.Port : k.Starboard);
            var line = new Vector3(side * (b + .004f * h), .5f * h, 0);
            k.Bar(line + Vector3.UnitZ * (cabin + .3f * h), line + Vector3.UnitZ * (back - .08f * h), side * Vector3.UnitX, .012f * h, .004f * h, s.Accent);
        }
        k.Bar(new(0, b + .005f * h, back - .23f * h), new(0, b + .005f * h, back - .08f * h), Vector3.UnitY, .03f * h, .007f * h, s.Strip);
    }

    // A pressure hull with the drive's shroud behind it: one closed body, its bell sunk into the shroud so only the
    // glowing throat shows from behind. Two seams round the tank and small strip lights on the shroud.
    private static void SleekDriveUnit(in Sleek s, in ResolvedPart part)
    {
        var k = s.K;
        var h = k.H;
        var end = Reach(part, out _);
        var root = MathF.Max(part.Box(0).Min.Z, part.Box(1).Min.Z) / 1000f;
        var front = SleekJoint(s, 0f, 1f);
        var shroud = MathF.Min(.88f * h, part.Box(1).Max.X / 1000f);
        Span<Section> rings =
        [
            s.Full(front),
            s.Full(.35f * root, true),
            s.Full(.7f * root, true),
            s.Full(root - .12f * h),
            new(root + .06f * h, shroud, -shroud, shroud, k.Cut(shroud), true),
            new(end, shroud, -shroud, shroud, k.Cut(shroud)),
        ];
        float H = s.Hull, P = s.Panel, T = s.Trim;
        ReadOnlySpan<float> tags =
        [
            H, H, H, H, P, P, P, H,
            H, H, H, P, P, P, P, P,
            H, H, H, H, P, P, P, H,
            T, T, T, T, T, T, T, T,
            H, H, H, P, P, P, P, P,
        ];
        SleekHull(s, rings, tags);

        // The shroud's mouth, then the bell sunk inside it: dark near the rim, glowing toward the throat.
        Span<Vector2> outer = stackalloc Vector2[8];
        Span<Vector2> mouth = stackalloc Vector2[8];
        Span<Vector2> ring = stackalloc Vector2[8];
        var g = k.Space;
        rings[^1].Outline(outer);
        var open = .76f * shroud;
        Octagon(mouth, open, open, .41f * open);
        g.Annulus(outer, mouth, Vector2.Zero, end, 1f, T);
        var lip = end - .06f * h;
        g.Loft(mouth, lip, mouth, end, Vector2.Zero, T, -1f);
        var exit = .9f * open;
        Octagon(ring, exit, exit, .41f * exit);
        g.Annulus(mouth, ring, Vector2.Zero, lip, 1f, s.Seam);
        var depth = .8f * h;
        float previous = exit;
        for (var j = 1; j <= 3; j++)
        {
            var r = float.Lerp(exit, .34f * h, j / 3f);
            Octagon(mouth, previous, previous, .41f * previous);
            Octagon(ring, r, r, .41f * r);
            g.Loft(mouth, lip - depth * (j - 1) / 3f, ring, lip - depth * j / 3f, Vector2.Zero, j == 1 ? s.Seam : k.Throat, -1f);
            previous = r;
        }
        g.Cap(ring, Vector2.Zero, lip - depth, 1f, k.ThroatHot);

        // Small strip lights along the shroud's sides.
        var z0 = rings[4].Z + .15f * h;
        var z1 = end - .2f * h;
        for (var side = -1; side <= 1; side += 2)
            k.Bar(new(side * (shroud + .004f * h), .3f * h, z0), new(side * (shroud + .004f * h), .3f * h, z1), side * Vector3.UnitX, .016f * h, .004f * h, s.Strip);
    }

    // A low faceted pod with its jets sunk into dark ports on each side and on top.
    private static void SleekThruster(in Sleek s, in ResolvedPart part)
    {
        var k = s.K;
        var half = part.Box(0).Max.X / 1000f;
        var end = Reach(part, out _);
        var g = k.Space;
        Span<Vector2> a = stackalloc Vector2[8];
        Span<Vector2> b = stackalloc Vector2[8];
        var foot = .14f * end;
        Octagon(a, half, half, .3f * half);
        g.Loft(a, 0, a, foot, Vector2.Zero, s.Trim, 1f);
        Octagon(b, .95f * half, .95f * half, .3f * half);
        g.Annulus(a, b, Vector2.Zero, foot, 1f, s.Trim);
        var shoulder = .82f * end;
        g.Loft(b, foot, b, shoulder, Vector2.Zero, s.Hull, 1f);
        Octagon(a, .7f * half, .7f * half, .25f * half);
        g.Loft(b, shoulder, a, end, Vector2.Zero, s.Panel, 1f);
        g.Cap(a, Vector2.Zero, end, 1f, s.Hull);

        // The ports: the four jets across the pod at its nozzles' height, and the wide one on top.
        var at = part.Definition.Nozzles[0].At.Z / 1000f;
        var port = .26f * half;
        for (var i = 0; i < 4; i++)
        {
            var n = Cardinal(i);
            var t = Cardinal(i + 1);
            var centre = n * (.95f * half) + Vector3.UnitZ * at;
            var u = t * port;
            var v = Vector3.UnitZ * (.8f * port);
            k.Plate(centre - u - v, centre + u - v, centre + u + v, centre - u + v, n, .01f * half, .02f * half, s.Seam, s.Trim);
        }
        Octagon(a, .38f * half, .38f * half, .16f * half);
        Octagon(b, .3f * half, .3f * half, .12f * half);
        g.Loft(a, end, a, end + .015f * half, Vector2.Zero, s.Trim, 1f);
        g.Annulus(a, b, Vector2.Zero, end + .015f * half, 1f, s.Trim);
        g.Cap(b, Vector2.Zero, end + .008f * half, 1f, s.Seam);
        g.Loft(b, end + .008f * half, b, end + .015f * half, Vector2.Zero, s.Trim, -1f);
    }

    // A section across a pod lying along y: an octagon standing on z = 0, of half width hu and height high.
    private static void PodSection(Span<Vector2> points, float hu, float high, float cut)
    {
        // A prism along +y with z up maps a section's x to -x and its y to z; the pod is symmetric about x.
        Octagon(points, hu, .5f * high, cut);
        for (var k = 0; k < points.Length; k++)
            points[k].Y += .5f * high;
    }

    // The clip-on jump drive in the sleek skin: a faceted fairing along the hull with two coil lights in its shoulders.
    private static void SleekFtlPod(in Sleek s, in ResolvedPart part)
    {
        var k = s.K;
        var box = part.Box(0);
        var hx = box.Max.X / 1000f;
        var hy = box.Max.Y / 1000f;
        var top = box.Max.Z / 1000f;
        Span<Vector2> a = stackalloc Vector2[8];
        Span<Vector2> b = stackalloc Vector2[8];
        ReadOnlySpan<float> ys = [-hy, -.62f * hy, -.12f * hy, .12f * hy, .62f * hy, hy];
        ReadOnlySpan<float> widths = [.5f * hx, hx, hx, hx, hx, .62f * hx];
        ReadOnlySpan<float> heights = [.42f * top, .94f * top, .94f * top, .94f * top, .94f * top, .6f * top];
        for (var i = 0; i + 1 < ys.Length; i++)
        {
            PodSection(a, widths[i], heights[i], .38f * MathF.Min(widths[i], heights[i]));
            PodSection(b, widths[i + 1], heights[i + 1], .38f * MathF.Min(widths[i + 1], heights[i + 1]));
            var tag = i == 2 ? s.Trim : i == 0 || i == 4 ? s.Panel : s.Hull;
            k.Prism(new(0, ys[i], 0), new(0, ys[i + 1], 0), Vector3.UnitZ, a, b, tag, i == 0, i + 2 == ys.Length);
        }
        // The coils glow through two slots along the upper chamfers.
        var cut = .38f * hx;
        for (var side = -1; side <= 1; side += 2)
        {
            var x = side * (hx - .5f * cut);
            var z = .94f * top - .5f * cut;
            var n = Vector3.Normalize(new Vector3(side, 0, 1));
            var at = new Vector3(x, 0, z) + n * (.006f * hx);
            k.Bar(at - Vector3.UnitY * (.5f * hy), at - Vector3.UnitY * (.16f * hy), n, .1f * cut, .006f * hx, s.Drive);
            k.Bar(at + Vector3.UnitY * (.16f * hy), at + Vector3.UnitY * (.5f * hy), n, .1f * cut, .006f * hx, s.Drive);
        }
    }

    // The industrial drive unit: a pressure vessel in a frame, then the engine's collar and bell, in one part.
    private static void BuildDriveUnit(ShipKit k, in ResolvedPart part)
    {
        var h = k.H;
        var f = h * k.L.Flange;
        var end = Reach(part, out _);
        var root = MathF.Max(part.Box(0).Min.Z, part.Box(1).Min.Z) / 1000f;
        k.Flange(0, f, 0, true);
        var axis = Vector3.UnitZ;
        var vessel = k.L.Vessel * h;
        var head = .35f * vessel;
        var g = k.Space;
        Span<Vector2> shell = stackalloc Vector2[12];
        Span<Vector2> boss = stackalloc Vector2[12];
        Polygon(shell, Vector2.Zero, vessel, 0);
        Polygon(boss, Vector2.Zero, .5f * vessel, 0);
        var near = f + head;
        var far = root - .14f * h - head;
        g.Loft(boss, f, shell, near, Vector2.Zero, k.TankBand, 1f);
        g.Loft(shell, near, shell, far, Vector2.Zero, k.Tank, 1f);
        g.Loft(shell, far, boss, root - .14f * h, Vector2.Zero, k.TankBand, 1f);
        g.Cap(boss, Vector2.Zero, root - .14f * h, 1f, k.Alt);
        for (var j = 1; j <= 2; j++)
            k.Pipe(axis * float.Lerp(near, far, j / 3f - .03f), axis * float.Lerp(near, far, j / 3f + .03f), vessel + .03f * h, j == 1 ? k.Alt : k.TankBand, 12, true);
        for (var i = 0; i < 4; i++)
        {
            var n = Cardinal(i);
            var p = n * (.9f * h);
            k.Bar(p + axis * f, p + axis * (root - .14f * h), n, .093f * h, .069f * h, k.Alt, false);
        }
        k.Pipe(axis * (root - .14f * h), axis * root, k.L.Collar * h, k.Frame, k.L.BellSides, true);
        Bell(k, root, end);
    }

    // The industrial clip-on jump drive: coils round a glowing core on a low cradle, a block at each end.
    private static void BuildFtlPod(ShipKit k, in ResolvedPart part)
    {
        var box = part.Box(0);
        var hx = box.Max.X / 1000f;
        var hy = box.Max.Y / 1000f;
        var top = box.Max.Z / 1000f;
        var axis = .54f * top;
        var coil = .44f * top;
        Case(k, 0, 0, .95f * hx, .85f * hy, 0, .12f * top, k.Frame);
        Case(k, 0, 0, .8f * hx, .8f * hy, .12f * top, axis, k.Dark);
        k.Pipe(new(0, -.86f * hy, axis), new(0, .86f * hy, axis), .6f * coil, k.Throat, 8, true);
        for (var j = -1; j <= 1; j++)
        {
            var y = j * .5f * hy;
            k.Pipe(new(0, y - .08f * hy, axis), new(0, y + .08f * hy, axis), coil, j == 0 ? k.Accent : k.Alt, 12, true);
        }
        for (var side = -1; side <= 1; side += 2)
        {
            Case(k, 0, side * .925f * hy, hx, .07f * hy, 0, top, k.Hull, .1f * hx);
            k.Light(new(.5f * hx, side * (hy - .04f * hx), .8f * top), side * Vector3.UnitY, .05f * hx, k.Lamp);
        }
    }
}
