using System.Numerics;
using Prospect.Game.World;

namespace Prospect.Client.Render;

// The industrial ship parts of the ship rework (docs/roadmap/ships-rework.md), one builder a role. A model is a pure
// function of the part's definition at its length (its size class, its hidden boxes and its nodes) and the look, so it
// stays about the boxes: structure never leaves them and details reach past them by at most the look's margin. Every
// stack face is the class's flange, the same outline for every part of the class, so two parts meet flush.
internal static partial class PropulsionModels
{
    /// <summary>
    /// Adds the model of <paramref name="part"/> to the triangle lists, in the part's own space in metres. False,
    /// adding nothing, for a role or a size class with no model. Built on a worker; never in a frame.
    /// </summary>
    public static bool BuildShipPart(in ResolvedPart part, IReadOnlyDictionary<string, PartSize> sizes, ShipPartLook look, List<MeshVertex> vertices, List<uint> indices)
    {
        var definition = part.Definition;
        if (!sizes.TryGetValue(definition.Size, out var size))
            return false;
        var kit = new ShipKit(vertices, indices, look, size.WidthMm / 2000f);
        switch (definition.Role)
        {
            case "cockpit": BuildCockpit(kit, part); break;
            case "fuselage": BuildFuselage(kit, part); break;
            case "adapter": BuildAdapter(kit, part, sizes); break;
            case "truss": BuildTruss(kit, part); break;
            case "tailCap": BuildTailCap(kit, part); break;
            case "engine": BuildMainEngine(kit, part); break;
            case "thruster": BuildThrusterBlock(kit, part); break;
            case "tank": BuildShipTank(kit, part, look.TankAcross.GetValueOrDefault(definition.Size, 1)); break;
            case "serviceBay": BuildServiceBay(kit, part, sizes); break;
            default: return false;
        }
        kit.Pads(part);
        return true;
    }

    /// <summary>The far end of a part along its axis, in metres: the largest Z of its hidden boxes.</summary>
    private static float Reach(in ResolvedPart part, out float near)
    {
        var far = float.MinValue;
        near = float.MaxValue;
        for (var i = 0; i < part.Definition.Boxes.Length; i++)
        {
            var box = part.Box(i);
            far = MathF.Max(far, box.Max.Z / 1000f);
            near = MathF.Min(near, box.Min.Z / 1000f);
        }
        return far;
    }

    // The cockpit: a cabin of the full section behind the joint, a sloped canopy of glass in mullions, and a nose that
    // drops to a blunt chin with a sensor eye and two lamps. Grab rails and running lights on its flanks, an antenna on top.
    private static void BuildCockpit(ShipKit k, in ResolvedPart part)
    {
        // The nose box is the one that does not reach the joint; the cabin box does.
        PartCollider cabin = default, noseBox = default;
        for (var i = 0; i < part.Definition.Boxes.Length; i++)
        {
            var box = part.Box(i);
            if (box.Max.Z >= 0) cabin = box;
            else noseBox = box;
        }
        var h = k.H;
        var body = k.Body;
        var lift = k.Lift;
        var rear = -cabin.Min.Z / 1000f;
        var length = -noseBox.Min.Z / 1000f;
        var nx = noseBox.Max.X / 1000f;
        var top = noseBox.Max.Y / 1000f;
        var f = h * k.L.Flange;
        k.Flange(-f, 0f, 0f, false);

        Span<Vector2> s0 = stackalloc Vector2[8];
        Span<Vector2> s1 = stackalloc Vector2[8];
        Span<Vector2> s2 = stackalloc Vector2[8];
        Span<Vector2> s3 = stackalloc Vector2[8];
        k.Outline(s0, body);
        var inset = h - body;
        var c = k.Cut(body);
        k.Outline(s1, nx - inset, -body, top - inset, 0.8f * c);
        var zc = -rear * (1f - k.L.Canopy);
        var z2 = -rear - k.L.Nose * (length - rear);
        k.Outline(s2, 0.9f * (nx - inset), -body, 0.55f * (top - inset), 0.7f * c);
        k.Outline(s3, 0.55f * (nx - inset), -0.82f * body, -0.1f * h, 0.4f * c);

        // Faces: 0 top right, 1 top, 2 top left, 3 port, 4 bottom left, 5 bottom, 6 bottom right, 7 starboard.
        Span<float> hull = [k.Alt, k.Hull, k.Alt, k.Hull, k.Alt, k.Dark, k.Alt, k.Hull];
        Span<float> seams = [k.Dark, k.Dark, k.Dark, k.Dark, k.Dark, k.Dark, k.Dark, k.Dark];
        k.Panels(s0, zc, s0, -f, 2, seams, hull, 1);
        Span<float> glassBase = [k.Glass, k.Glass, k.Glass, k.Dark, k.Dark, k.Dark, k.Dark, k.Dark];
        Span<float> canopy = [0f, 0f, 0f, k.Hull, k.Alt, k.Dark, k.Alt, k.Hull];
        k.Panels(s0, zc, s1, -rear, 1, glassBase, canopy, 2);
        Span<float> nose = [k.Hull, k.Alt, k.Hull, k.Hull, k.Alt, k.Dark, k.Alt, k.Hull];
        k.Panels(s1, -rear, s2, z2, 1, seams, nose, 3);
        Span<float> chin = [k.Alt, k.Hull, k.Alt, k.Alt, k.Dark, k.Dark, k.Dark, k.Alt];
        k.Panels(s2, z2, s3, -length, 1, seams, chin, 4);
        k.Space.Cap(s3, new Vector2(0f, 0.5f * (s3[1].Y + s3[5].Y)), -length, -1f, k.Dark);

        // Mullions round the canopy's panes and one down the middle of each.
        var up = Vector3.UnitY;
        var bar = 0.028f * h;
        for (var p = 0; p < 4; p++)
        {
            var from = new Vector3(s0[p], zc);
            var to = new Vector3(s1[p], -rear);
            var out0 = new Vector3(s0[p] - new Vector2(0f, 0.2f * body), 0f);
            out0 = Vector3.Normalize(out0) * bar;
            k.Bar(from + out0, to + out0, out0, bar, bar, k.Dark);
        }
        for (var p = 0; p < 3; p++)
        {
            var mid0 = new Vector3(0.5f * (s0[p] + s0[p + 1]), zc);
            var mid1 = new Vector3(0.5f * (s1[p] + s1[p + 1]), -rear);
            var outward = Vector3.Normalize(new Vector3(0.5f * (s0[p] + s0[p + 1]), 0f)) * (0.6f * bar);
            k.Bar(mid0 + outward, mid1 + outward, outward, 0.6f * bar, 0.6f * bar, k.Dark);
            k.Bar(new Vector3(s0[p], zc) + outward, new Vector3(s0[p + 1], zc) + outward, Vector3.UnitZ, 1.3f * bar, bar, k.Dark);
            k.Bar(new Vector3(s1[p], -rear) + outward, new Vector3(s1[p + 1], -rear) + outward, Vector3.UnitZ, 1.3f * bar, bar, k.Dark);
        }

        // Lit window slits along the cabin's flanks, and a running light at each side of the canopy's foot.
        for (var side = -1; side <= 1; side += 2)
        {
            var x = side * (body + lift);
            var normal = new Vector3(side, 0f, 0f);
            for (var w = 0; w < 3; w++)
            {
                var z = zc + (w + 0.6f) * 0.22f * (-f - zc);
                k.Face(new Vector3(x + side * 0.2f * lift, 0.28f * h, z), new Vector3(x + side * 0.2f * lift, 0.28f * h, z + 0.13f * h),
                    new Vector3(x + side * 0.2f * lift, 0.4f * h, z + 0.13f * h), new Vector3(x + side * 0.2f * lift, 0.4f * h, z), normal, k.Window);
            }
            k.Light(new Vector3(side * (nx - inset), -0.1f * h, -rear + 0.04f * h), normal, 0.045f * h, side < 0 ? k.Port : k.Starboard);

            // A grab rail on three standoffs along the flank, under the windows.
            var railX = side * (body + lift + 0.06f * h);
            var y = 0.08f * h;
            k.Bar(new Vector3(railX, y, zc + 0.08f * h), new Vector3(railX, y, -f - 0.12f * h), Vector3.UnitY, 0.018f * h, 0.018f * h, k.Accent);
            for (var s = 0; s < 3; s++)
            {
                var z = zc + 0.08f * h + s * 0.5f * (-f - 0.2f * h - zc);
                k.Bar(new Vector3(side * body, y, z), new Vector3(railX, y, z), Vector3.UnitY, 0.012f * h, 0.012f * h, k.Frame);
            }
        }

        // The sensor eye in the chin's face, a lamp either side, and hazard stripes along its lower lip.
        var eyeAt = new Vector3(0f, 0.5f * (s3[1].Y + s3[5].Y), -length);
        Span<Vector2> ring = stackalloc Vector2[12];
        Span<Vector2> lens = stackalloc Vector2[12];
        var eye = 0.16f * h;
        Polygon(ring, Vector2.Zero, eye, 0f);
        Polygon(lens, Vector2.Zero, 0.72f * eye, 0f);
        k.Prism(eyeAt, eyeAt - Vector3.UnitZ * (0.05f * h), up, ring, ring, k.Frame, false, false);
        k.Space.Annulus(ring, lens, new Vector2(eyeAt.X, eyeAt.Y), -length - 0.05f * h, -1f, k.Frame);
        k.Space.Cap(lens, Vector2.Zero, -length - 0.02f * h, -1f, k.Glass);
        Span<Vector2> pupil = stackalloc Vector2[12];
        for (var p = 0; p < 12; p++)
            pupil[p] = new Vector2(0f, eyeAt.Y) + 0.3f * lens[p];
        k.Space.Cap(pupil, new Vector2(0f, eyeAt.Y), -length - 0.024f * h, -1f, k.Window);
        for (var side = -1; side <= 1; side += 2)
            k.Light(new Vector3(side * 0.62f * s3[0].X, eyeAt.Y, -length), -Vector3.UnitZ, 0.05f * h, k.Lamp);
        var lip = new Vector3(0f, 0f, -length - 0.004f * h);
        k.Stripes(new Vector3(s3[5].X, s3[5].Y + 0.03f * h, 0f) + lip, new Vector3(s3[6].X, s3[6].Y + 0.03f * h, 0f) + lip,
            new Vector3(s3[6].X, s3[6].Y + 0.13f * h, 0f) + lip, new Vector3(s3[5].X, s3[5].Y + 0.13f * h, 0f) + lip, -Vector3.UnitZ, 0f, 7);

        // The antenna mast and a dish on the cabin's roof, behind the canopy.
        var roof = body + lift;
        var mastAt = new Vector3(-0.45f * h, roof, -0.3f * rear);
        k.Bar(mastAt, mastAt + new Vector3(0f, 0.05f * h, 0f), Vector3.UnitZ, 0.07f * h, 0.07f * h, k.Dark);
        k.Pipe(mastAt, mastAt + new Vector3(0f, h * (1f + k.L.DetailMargin * 0.85f) - roof, 0f), 0.014f * h, k.Frame);
        k.Light(mastAt + new Vector3(0f, h * (1f + k.L.DetailMargin * 0.85f) - roof, 0f), Vector3.UnitY, 0.02f * h, k.Port);
        var dishAt = new Vector3(0.42f * h, roof, -0.62f * rear);
        Span<Vector2> dish = stackalloc Vector2[10];
        Span<Vector2> rim = stackalloc Vector2[10];
        Polygon(dish, Vector2.Zero, 0.05f * h, 0f);
        Polygon(rim, Vector2.Zero, 0.17f * h, 0f);
        k.Pipe(dishAt, dishAt + new Vector3(0f, 0.04f * h, 0f), 0.025f * h, k.Frame);
        k.Prism(dishAt + new Vector3(0f, 0.04f * h, 0f), dishAt + new Vector3(0f, 0.08f * h, 0.02f * h), Vector3.UnitZ, dish, rim, k.Alt, true, true);
    }

    // A fuselage: a flange at each end and a panelled body between, ribbed at every step, with a conduit along each upper
    // chamfer held by clamps and a strip light low on each flank at every step.
    private static void BuildFuselage(ShipKit k, in ResolvedPart part)
    {
        var h = k.H;
        var length = part.LengthMm / 1000f;
        var step = (part.Definition.Length?.StepMm ?? 1000) / 1000f;
        var f = h * k.L.Flange;
        k.Flange(0f, f, 0f, false);
        k.Flange(length - f, length, length, false);
        Span<Vector2> s = stackalloc Vector2[8];
        k.Outline(s, k.Body);
        Span<float> seams = [k.Dark, k.Dark, k.Dark, k.Dark, k.Dark, k.Dark, k.Dark, k.Dark];
        Span<float> panels = [k.Alt, k.Hull, k.Alt, k.Hull, k.Alt, k.Dark, k.Alt, k.Hull];
        var rib = 0.035f * h;
        for (var i = 0; i < part.Steps; i++)
        {
            var z0 = i == 0 ? f : i * step + rib;
            var z1 = i == part.Steps - 1 ? length - f : (i + 1) * step - rib;
            k.Panels(s, z0, s, z1, 1, seams, panels, i);
            if (i > 0)
                k.Rib(k.Body, i * step - rib, i * step + rib, k.Frame);
        }

        // Conduits along the upper chamfers, clamped every half step, and a strip light low on each flank.
        var lift = k.Lift;
        for (var side = -1; side <= 1; side += 2)
        {
            var corner = side > 0 ? 0.5f * (s[0] + s[1]) : 0.5f * (s[2] + s[3]);
            var outward = Vector2.Normalize(corner);
            var radius = 0.045f * h;
            var at = corner + outward * (lift + radius);
            k.Pipe(new Vector3(at, f), new Vector3(at, length - f), radius, k.FrameDark, 8);
            var clamps = Math.Max(1, (int)MathF.Round((length - 2f * f) / (0.5f * step)));
            for (var c = 0; c <= clamps; c++)
            {
                var z = f + 0.1f * h + c * (length - 2f * f - 0.2f * h) / clamps;
                var base3 = new Vector3(corner, z);
                k.Bar(base3, new Vector3(at + outward * radius, z), Vector3.UnitZ, 0.03f * h, 0.035f * h, k.Frame);
            }
            for (var i = 0; i < part.Steps; i++)
            {
                var z = (i + 0.5f) * step;
                var x = side * (k.Body + lift);
                k.Face(new Vector3(x + side * 0.3f * lift, -0.42f * h, z - 0.16f * h), new Vector3(x + side * 0.3f * lift, -0.42f * h, z + 0.16f * h),
                    new Vector3(x + side * 0.3f * lift, -0.38f * h, z + 0.16f * h), new Vector3(x + side * 0.3f * lift, -0.38f * h, z - 0.16f * h),
                    new Vector3(side, 0f, 0f), k.LampDim);
                // A vent grille high on the flank: dark slats standing on a frame.
                var vx = side * (k.Body + lift);
                var normal = new Vector3(side, 0f, 0f);
                var vz = z + (((i + side) & 1) == 0 ? 0.18f : -0.18f) * step;
                k.Plate(new Vector3(vx, 0.08f * h, vz - 0.14f * h), new Vector3(vx, 0.08f * h, vz + 0.14f * h), new Vector3(vx, 0.34f * h, vz + 0.14f * h),
                    new Vector3(vx, 0.34f * h, vz - 0.14f * h), normal, 0.6f * lift, 0.01f * h, k.Frame, k.FrameDark);
                for (var slat = 0; slat < 4; slat++)
                {
                    var y = (0.12f + 0.055f * slat) * h;
                    k.Bar(new Vector3(vx + side * 0.6f * lift, y, vz - 0.11f * h), new Vector3(vx + side * 0.6f * lift, y, vz + 0.11f * h), normal, 0.4f * lift, 0.012f * h, k.Dark);
                }
                // A service box on the lower chamfer of every other step, bolted on, a lamp on its end.
                if (((i + (side > 0 ? 0 : 1)) & 1) == 0)
                {
                    var lower = side > 0 ? 0.5f * (s[6] + s[7]) : 0.5f * (s[4] + s[5]);
                    var down = Vector2.Normalize(lower);
                    var bz0 = i * step + 0.22f * step;
                    var bz1 = (i + 1) * step - 0.22f * step;
                    var centre = new Vector3(lower + down * (lift + 0.07f * h), 0.5f * (bz0 + bz1));
                    var axis = new Vector3(0f, 0f, 1f);
                    k.Bar(centre - axis * (0.5f * (bz1 - bz0)), centre + axis * (0.5f * (bz1 - bz0)), new Vector3(down, 0f), 0.13f * h, 0.07f * h, k.Hull);
                    k.Bar(centre - axis * (0.5f * (bz1 - bz0) + 0.01f * h), centre - axis * (0.5f * (bz1 - bz0) - 0.03f * h), new Vector3(down, 0f), 0.14f * h, 0.075f * h, k.Frame);
                    k.Bar(centre + axis * (0.5f * (bz1 - bz0) - 0.03f * h), centre + axis * (0.5f * (bz1 - bz0) + 0.01f * h), new Vector3(down, 0f), 0.14f * h, 0.075f * h, k.Frame);
                    k.Stripes(centre + new Vector3(down * 0.075f * h, 0f) + new Vector3(new Vector2(-down.Y, down.X) * 0.1f * h, -0.4f * (bz1 - bz0)),
                        centre + new Vector3(down * 0.075f * h, 0f) + new Vector3(new Vector2(-down.Y, down.X) * 0.1f * h, 0.4f * (bz1 - bz0)),
                        centre + new Vector3(down * 0.075f * h, 0f) + new Vector3(new Vector2(-down.Y, down.X) * 0.04f * h, 0.4f * (bz1 - bz0)),
                        centre + new Vector3(down * 0.075f * h, 0f) + new Vector3(new Vector2(-down.Y, down.X) * 0.04f * h, -0.4f * (bz1 - bz0)),
                        new Vector3(down, 0f), 0.002f * h, 8);
                }
            }
        }

        // Handrails along the roof, on stanchions every half step.
        var roof = k.Body + lift;
        var posts = Math.Max(2, (int)MathF.Round((length - 2f * f) / (0.5f * step)) + 1);
        for (var side = -1; side <= 1; side += 2)
        {
            var x = side * 0.22f * h;
            var top = roof + 0.09f * h;
            k.Bar(new Vector3(x, top, f + 0.12f * h), new Vector3(x, top, length - f - 0.12f * h), Vector3.UnitY, 0.012f * h, 0.012f * h, k.Accent);
            for (var p = 0; p < posts; p++)
            {
                var z = f + 0.12f * h + p * (length - 2f * f - 0.24f * h) / (posts - 1);
                k.Bar(new Vector3(x, roof - lift, z), new Vector3(x, top, z), Vector3.UnitZ, 0.01f * h, 0.01f * h, k.FrameDark);
            }
        }
    }

    // The adapter from one class to the next: the small flange, a short neck, a panelled taper with a stiffener down
    // each flat and the large flange. It may be fitted either way round.
    private static void BuildAdapter(ShipKit k, in ResolvedPart part, IReadOnlyDictionary<string, PartSize> sizes)
    {
        var nose = part.Definition.Nodes.First(n => n.Id == "nose");
        var tail = part.Definition.Nodes.First(n => n.Id == "tail");
        var small = k.Sized(sizes[nose.Size].WidthMm / 2000f);
        var large = k.Sized(sizes[tail.Size].WidthMm / 2000f);
        var length = Reach(part, out _);
        var neck = float.MaxValue;
        for (var i = 0; i < part.Definition.Boxes.Length; i++)
            neck = MathF.Min(neck, part.Box(i).Max.Z / 1000f);
        var fs = small.H * k.L.Flange;
        var fl = large.H * k.L.Flange;
        small.Flange(0f, fs, 0f, false);
        large.Flange(length - fl, length, length, false);
        Span<Vector2> a = stackalloc Vector2[8];
        Span<Vector2> b = stackalloc Vector2[8];
        small.Outline(a, small.Body);
        large.Outline(b, large.Body);
        Span<float> seams = [k.Dark, k.Dark, k.Dark, k.Dark, k.Dark, k.Dark, k.Dark, k.Dark];
        Span<float> panels = [k.Alt, k.Hull, k.Alt, k.Hull, k.Alt, k.Dark, k.Alt, k.Hull];
        small.Panels(a, fs, a, neck, 1, seams, panels, 0);
        small.Rib(small.Body, neck - 0.03f * small.H, neck, k.Frame);
        large.Panels(a, neck, b, length - fl, 2, seams, panels, 2);

        // A stiffener down the middle of each flat face, from the neck's rib to the large flange.
        for (var face = 1; face < 8; face += 2)
        {
            var p0 = new Vector3(0.5f * (a[face] + a[(face + 1) % 8]), neck);
            var p1 = new Vector3(0.5f * (b[face] + b[(face + 1) % 8]), length - fl);
            var outward = Vector3.Normalize(new Vector3(p0.X, p0.Y, 0f));
            var rise = 0.07f * small.H;
            k.Bar(p0 + outward * rise, p1 + outward * rise, outward, 0.035f * small.H, rise, k.Frame);
        }
        var lamp = new Vector3(0.5f * (b[1] + b[2]), length - fl - 0.1f * large.H);
        k.Light(lamp + new Vector3(0f, large.Lift, 0f), Vector3.UnitY, 0.03f * large.H, k.Lamp);
    }

    // A truss: a plate at each end and between them four longerons, a square frame at every step, cross bracing on its
    // four sides and a bundle of pipes down the middle, clamped to the frames.
    private static void BuildTruss(ShipKit k, in ResolvedPart part)
    {
        var h = k.H;
        var length = part.LengthMm / 1000f;
        var step = (part.Definition.Length?.StepMm ?? 1000) / 1000f;
        var f = h * k.L.Flange;
        k.Flange(0f, f, 0f, true);
        k.Flange(length - f, length, length, true);
        var a = k.L.FrameAt * h;
        var lw = k.L.Longeron * h;
        var bw = k.L.Brace * h;
        Span<Vector2> corners = [new(a, a), new(-a, a), new(-a, -a), new(a, -a)];
        foreach (var c in corners)
        {
            k.Bar(new Vector3(c, f), new Vector3(c, length - f), Vector3.UnitY, lw, lw, k.Frame, false);
            // A gusset where it meets each plate.
            k.Bar(new Vector3(c, f), new Vector3(c, f + 0.12f * h), Vector3.UnitY, 1.8f * lw, 1.8f * lw, k.FrameDark, false);
            k.Bar(new Vector3(c, length - f - 0.12f * h), new Vector3(c, length - f), Vector3.UnitY, 1.8f * lw, 1.8f * lw, k.FrameDark, false);
        }
        for (var i = 0; i <= part.Steps; i++)
        {
            var z = Math.Clamp(i * step, f + lw, length - f - lw);
            for (var c = 0; c < 4; c++)
                k.Bar(new Vector3(corners[c], z), new Vector3(corners[(c + 1) % 4], z), Vector3.UnitZ, 0.8f * lw, 0.8f * lw, i == 0 || i == part.Steps ? k.FrameDark : k.Frame);
            if (i == part.Steps)
                break;
            var z0 = Math.Max(i * step, f + lw);
            var z1 = Math.Min((i + 1) * step, length - f - lw);
            for (var c = 0; c < 4; c++)
            {
                var p = corners[c];
                var q = corners[(c + 1) % 4];
                var across = Vector3.Normalize(new Vector3(p + q, 0f));
                var inward = -across * (0.4f * lw);
                k.Bar(new Vector3(p, z0) + inward, new Vector3(q, z1) + inward, across, bw, bw, k.FrameDark);
                k.Bar(new Vector3(q, z0) + inward * 1.6f, new Vector3(p, z1) + inward * 1.6f, across, bw, bw, k.FrameDark);
            }
        }

        // The conduit: three pipes in a bundle, and a clamp at each frame.
        var r = k.L.Conduit * h;
        Span<Vector2> pipes = [new(0f, r * 1.1f), new(-r * 0.95f, -r * 0.55f), new(r * 0.95f, -r * 0.55f)];
        float[] paints = [k.Accent, k.FrameDark, k.Alt];
        for (var p = 0; p < 3; p++)
            k.Pipe(new Vector3(pipes[p], f), new Vector3(pipes[p], length - f), r * 0.55f, paints[p], 8);
        for (var i = 1; i < part.Steps; i++)
        {
            var z = i * step;
            k.Bar(new Vector3(0f, 0f, z - 0.04f * h), new Vector3(0f, 0f, z + 0.04f * h), Vector3.UnitY, 2.4f * r, 2.4f * r, k.Dark);
            k.Bar(new Vector3(0f, 0f, z), new Vector3(a, a, z), Vector3.UnitZ, 0.5f * lw, 0.5f * lw, k.FrameDark);
            k.Bar(new Vector3(0f, 0f, z), new Vector3(-a, -a, z), Vector3.UnitZ, 0.5f * lw, 0.5f * lw, k.FrameDark);
        }
        // A beacon on each plate's upper chamfer, so a long truss reads at a distance.
        Span<Vector2> o = stackalloc Vector2[8];
        k.Outline(o, h);
        foreach (var z in new[] { 0.5f * f, length - 0.5f * f })
            k.Light(new Vector3(0.5f * (o[1] + o[2]) + new Vector2(0f, 0.01f * h), z), Vector3.UnitY, 0.035f * h, k.LampDim);
    }

    // The tail cap: a flange, a short panelled body and a stepped dome ending in a hatch, a beacon and running lights.
    private static void BuildTailCap(ShipKit k, in ResolvedPart part)
    {
        var h = k.H;
        var length = Reach(part, out _);
        var f = h * k.L.Flange;
        k.Flange(0f, f, 0f, false);
        Span<Vector2> s0 = stackalloc Vector2[8];
        Span<Vector2> s1 = stackalloc Vector2[8];
        Span<Vector2> s2 = stackalloc Vector2[8];
        k.Outline(s0, k.Body);
        k.Outline(s1, 0.8f * k.Body);
        k.Outline(s2, 0.52f * k.Body);
        var z0 = 0.4f * length;
        var z1 = 0.78f * length;
        var end = length - 0.04f * h;
        Span<float> seams = [k.Dark, k.Dark, k.Dark, k.Dark, k.Dark, k.Dark, k.Dark, k.Dark];
        Span<float> panels = [k.Alt, k.Hull, k.Alt, k.Hull, k.Alt, k.Dark, k.Alt, k.Hull];
        k.Panels(s0, f, s0, z0, 1, seams, panels, 5);
        k.Rib(k.Body, z0, z0 + 0.04f * h, k.Frame);
        k.Panels(s0, z0 + 0.04f * h, s1, z1, 1, seams, panels, 6);
        Span<float> dome = [k.Hull, k.Alt, k.Hull, k.Alt, k.Hull, k.Dark, k.Hull, k.Alt];
        k.Panels(s1, z1, s2, end, 1, seams, dome, 7);
        k.Space.Cap(s2, Vector2.Zero, end, 1f, k.Dark);

        // A hatch on the end face: a raised frame with stripes over its top and bottom, a beacon in the middle.
        var hw = 0.32f * k.Body;
        var normal = Vector3.UnitZ;
        k.Plate(new Vector3(-hw, -hw, end), new Vector3(hw, -hw, end), new Vector3(hw, hw, end), new Vector3(-hw, hw, end), normal, 0.02f * h, 0.012f * h, k.Alt, k.Dark);
        k.Stripes(new Vector3(-0.85f * hw, 0.6f * hw, end + 0.02f * h), new Vector3(0.85f * hw, 0.6f * hw, end + 0.02f * h),
            new Vector3(0.85f * hw, 0.85f * hw, end + 0.02f * h), new Vector3(-0.85f * hw, 0.85f * hw, end + 0.02f * h), normal, 0.002f * h, 6);
        k.Stripes(new Vector3(-0.85f * hw, -0.85f * hw, end + 0.02f * h), new Vector3(0.85f * hw, -0.85f * hw, end + 0.02f * h),
            new Vector3(0.85f * hw, -0.6f * hw, end + 0.02f * h), new Vector3(-0.85f * hw, -0.6f * hw, end + 0.02f * h), normal, 0.002f * h, 6);
        k.Light(new Vector3(0f, 0f, end + 0.02f * h), normal, 0.05f * h, k.Lamp);
        k.Light(new Vector3(0.5f * (s1[3].X + s2[3].X) - 0.02f * h, 0f, 0.5f * (z1 + end)), -Vector3.UnitX, 0.035f * h, k.Port);
        k.Light(new Vector3(0.5f * (s1[7].X + s2[7].X) + 0.02f * h, 0f, 0.5f * (z1 + end)), Vector3.UnitX, 0.035f * h, k.Starboard);
    }

    // A main engine: a flange, a panelled thrust housing, an open thrust frame of struts round a cone, two turbopumps fed
    // into the collar, a ring collar with a hazard band and lamps, and a bell with cooling bands and a lit throat.
    private static void BuildMainEngine(ShipKit k, in ResolvedPart part)
    {
        var h = k.H;
        float housing = float.MaxValue;
        for (var i = 0; i < part.Definition.Boxes.Length; i++)
            housing = MathF.Min(housing, part.Box(i).Max.Z / 1000f);
        var end = Reach(part, out _);
        var f = h * k.L.Flange;
        k.Flange(0f, f, 0f, false);
        var body = k.Body;
        var z1 = 0.45f * housing;
        var z2 = 0.86f * housing;
        Span<Vector2> s = stackalloc Vector2[8];
        Span<Vector2> cone = stackalloc Vector2[8];
        Span<Vector2> tip = stackalloc Vector2[8];
        k.Outline(s, body);
        k.Outline(cone, 0.72f * body);
        var rc = k.L.Collar * h;
        k.Outline(tip, 0.9f * rc);
        Span<float> seams = [k.Dark, k.Dark, k.Dark, k.Dark, k.Dark, k.Dark, k.Dark, k.Dark];
        Span<float> panels = [k.Alt, k.Hull, k.Alt, k.Hull, k.Alt, k.Hull, k.Alt, k.Hull];
        k.Panels(s, f, s, z1, 1, seams, panels, 8);
        var g = k.Space;
        g.Annulus(s, cone, Vector2.Zero, z1, 1f, k.Dark);
        g.Loft(cone, z1, tip, z2, Vector2.Zero, k.FrameDark, 1f);
        // Hazard paint round the housing's aft rim.
        for (var face = 1; face < 8; face += 2)
        {
            var p = s[face];
            var q = s[(face + 1) % 8];
            var outward = Vector3.Normalize(new Vector3(0.5f * (p + q), 0f));
            var lift = k.Lift;
            k.Stripes(new Vector3(p, z1 - 0.1f * h), new Vector3(q, z1 - 0.1f * h), new Vector3(q, z1 - 0.01f * h), new Vector3(p, z1 - 0.01f * h), outward, 1.6f * lift, 9);
        }

        // Struts from the housing's corners to the collar.
        for (var c = 0; c < 4; c++)
        {
            var dir = new Vector2(c is 0 or 3 ? 1f : -1f, c < 2 ? 1f : -1f);
            var from = new Vector3(dir * (0.76f * body), z1);
            var to = new Vector3(dir * (0.62f * rc), z2);
            k.Bar(from, to, new Vector3(dir, 0f), 0.04f * h, 0.04f * h, k.Frame);
        }
        // Two turbopumps on the flanks, each fed into the collar.
        Span<Vector2> pump = stackalloc Vector2[10];
        Span<Vector2> pumpCap = stackalloc Vector2[10];
        Polygon(pump, Vector2.Zero, 0.15f * h, 0f);
        Polygon(pumpCap, Vector2.Zero, 0.1f * h, 0f);
        Span<Vector2> band = stackalloc Vector2[10];
        Polygon(band, Vector2.Zero, 0.165f * h, 0f);
        for (var side = -1; side <= 1; side += 2)
        {
            var at = new Vector2(side * 0.66f * h, 0f);
            k.Prism(new Vector3(at, z1), new Vector3(at, z2 - 0.08f * h), Vector3.UnitY, pump, pump, k.Alt, false, false);
            k.Prism(new Vector3(at, z2 - 0.08f * h), new Vector3(at, z2), Vector3.UnitY, pump, pumpCap, k.FrameDark, false, true);
            k.Prism(new Vector3(at, z1 + 0.25f * (z2 - z1)), new Vector3(at, z1 + 0.32f * (z2 - z1)), Vector3.UnitY, band, band, k.Accent, true, true);
            k.Pipe(new Vector3(at, z2 - 0.02f * h), new Vector3(side * 0.9f * rc, 0f, housing - 0.06f * h), 0.04f * h, k.FrameDark, 8);
        }

        // The collar: a drum with an accent band and a lamp either side.
        var sides = 16;
        Span<Vector2> drum = stackalloc Vector2[sides];
        Span<Vector2> band2 = stackalloc Vector2[sides];
        Polygon(drum, Vector2.Zero, rc, MathF.PI / sides);
        Polygon(band2, Vector2.Zero, rc * 1.05f, MathF.PI / sides);
        g.Cap(drum, Vector2.Zero, z2, -1f, k.Dark);
        g.Loft(drum, z2, drum, z2 + 0.3f * (housing - z2), Vector2.Zero, k.Frame, 1f);
        var zb0 = z2 + 0.3f * (housing - z2);
        var zb1 = z2 + 0.65f * (housing - z2);
        g.Annulus(band2, drum, Vector2.Zero, zb0, -1f, k.Accent);
        g.Loft(band2, zb0, band2, zb1, Vector2.Zero, k.Accent, 1f);
        g.Annulus(band2, drum, Vector2.Zero, zb1, 1f, k.Accent);
        g.Loft(drum, zb1, drum, housing, Vector2.Zero, k.Frame, 1f);
        for (var side = -1; side <= 1; side += 2)
            k.Light(new Vector3(0f, side * rc * 1.05f, 0.5f * (zb0 + zb1)), new Vector3(0f, side, 0f), 0.03f * h, k.Lamp);

        // The bell: faceted rings opening from the throat, a raised cooling band at every other ring, a lip, and a lining
        // that is dark toward the exit and lit toward the throat.
        var bellSides = k.L.BellSides;
        var rings = k.L.BellRings;
        var exit = k.L.BellExit * h;
        var throat = exit * k.L.BellThroat;
        var wall = k.L.BellWall * h;
        var turn = MathF.PI / bellSides;
        Span<Vector2> ra = stackalloc Vector2[bellSides];
        Span<Vector2> rb = stackalloc Vector2[bellSides];
        Span<Vector2> rr = stackalloc Vector2[bellSides];
        var length = end - housing;
        Polygon(ra, Vector2.Zero, MathF.Min(throat + wall, rc), turn);
        g.Annulus(drum, ra, Vector2.Zero, housing, 1f, k.Frame);
        for (var r = 0; r < rings; r++)
        {
            var t0 = (float)r / rings;
            var t1 = (float)(r + 1) / rings;
            Polygon(ra, Vector2.Zero, Bell(throat, exit, k.L.BellCurve, t0) + wall, turn);
            Polygon(rb, Vector2.Zero, Bell(throat, exit, k.L.BellCurve, t1) + wall, turn);
            g.Loft(ra, housing + length * t0, rb, housing + length * t1, Vector2.Zero, k.FrameDark, 1f);
            if (r % 2 == 1 && r < rings - 1)
            {
                var radius = Bell(throat, exit, k.L.BellCurve, t1) + wall;
                var bandHalf = 0.025f * h;
                Polygon(rr, Vector2.Zero, radius + 0.025f * h, turn);
                Polygon(rb, Vector2.Zero, Bell(throat, exit, k.L.BellCurve, t1 - bandHalf / length) + wall, turn);
                g.Annulus(rr, rb, Vector2.Zero, housing + length * t1 - bandHalf, -1f, k.Frame);
                g.Loft(rr, housing + length * t1 - bandHalf, rr, housing + length * t1 + bandHalf, Vector2.Zero, k.Frame, 1f);
                Polygon(rb, Vector2.Zero, Bell(throat, exit, k.L.BellCurve, MathF.Min(1f, t1 + bandHalf / length)) + wall, turn);
                g.Annulus(rr, rb, Vector2.Zero, housing + length * t1 + bandHalf, 1f, k.Frame);
            }
        }
        Polygon(ra, Vector2.Zero, exit + wall, turn);
        Polygon(rb, Vector2.Zero, exit, turn);
        g.Annulus(ra, rb, Vector2.Zero, end, 1f, k.Frame);
        var reach = k.L.GlowReach;
        Polygon(ra, Vector2.Zero, Bell(throat * 0.7f, exit, k.L.BellCurve, reach), turn);
        g.Loft(ra, housing + length * reach, rb, end, Vector2.Zero, Tag(0.08f), -1f);
        Polygon(rb, Vector2.Zero, Bell(throat * 0.7f, exit, k.L.BellCurve, 0.05f), turn);
        g.Loft(rb, housing + length * 0.05f, ra, housing + length * reach, Vector2.Zero, k.Throat, -1f);
        g.Cap(rb, Vector2.Zero, housing + length * 0.05f, 1f, k.ThroatHot);
    }

    // A thruster block: a bolted base plate, a neck, a chamfered head with a hazard-striped top and a lamp, and a small
    // bell out of each of its four sides.
    private static void BuildThrusterBlock(ShipKit k, in ResolvedPart part)
    {
        var box = part.Box(0);
        var t = MathF.Min(box.Max.X, box.Max.Y) / 1000f;
        var d = box.Max.Z / 1000f;
        var g = k.Space;
        Span<Vector2> plate = stackalloc Vector2[8];
        Span<Vector2> plateTop = stackalloc Vector2[8];
        Span<Vector2> neck = stackalloc Vector2[8];
        Span<Vector2> head = stackalloc Vector2[8];
        Span<Vector2> headTop = stackalloc Vector2[8];
        Octagon(plate, 0.95f * t, 0.95f * t, 0.25f * t);
        Octagon(plateTop, 0.88f * t, 0.88f * t, 0.22f * t);
        Octagon(neck, 0.42f * t, 0.42f * t, 0.1f * t);
        var b = k.L.ThrusterBody * t;
        Octagon(head, b, b, 0.3f * b);
        Octagon(headTop, 0.86f * b, 0.86f * b, 0.3f * 0.86f * b);
        var zp = 0.12f * d;
        var zn = 0.32f * d;
        var zh = 0.9f * d;
        g.Cap(plate, Vector2.Zero, 0f, -1f, k.Dark);
        g.Loft(plate, 0f, plate, 0.7f * zp, Vector2.Zero, k.Alt, 1f);
        g.Loft(plate, 0.7f * zp, plateTop, zp, Vector2.Zero, k.Alt, 1f);
        g.Annulus(plateTop, neck, Vector2.Zero, zp, 1f, k.Alt);
        g.Loft(neck, zp, neck, zn, Vector2.Zero, k.FrameDark, 1f);
        g.Annulus(head, neck, Vector2.Zero, zn, -1f, k.Dark);
        g.Loft(head, zn, head, zh - 0.08f * d, Vector2.Zero, k.Hull, 1f);
        g.Loft(head, zh - 0.08f * d, headTop, zh, Vector2.Zero, k.Hull, 1f);
        g.Cap(headTop, Vector2.Zero, zh, 1f, k.Hull);
        var top = Vector3.UnitZ;
        k.Stripes(new Vector3(-0.7f * b, -0.7f * b, zh), new Vector3(0.7f * b, -0.7f * b, zh), new Vector3(0.7f * b, -0.35f * b, zh),
            new Vector3(-0.7f * b, -0.35f * b, zh), top, 0.004f * t, 5);
        k.Light(new Vector3(0.35f * b, 0.4f * b, zh), top, 0.08f * t, k.Lamp);
        for (var c = 0; c < 4; c++)
            k.Bolt(new Vector3(plateTop[2 * c] * 0.86f, zp), top, 0.06f * t, k.FrameDark);

        // A nozzle out of each side of the head: a collar and a short bell, its lining dark.
        var rn = k.L.ThrusterNozzle * t;
        var zm = 0.5f * (zn + zh);
        Span<Vector2> collar = stackalloc Vector2[8];
        Span<Vector2> exitRing = stackalloc Vector2[10];
        Span<Vector2> throatRing = stackalloc Vector2[10];
        Span<Vector2> lining = stackalloc Vector2[10];
        Polygon(collar, Vector2.Zero, 0.55f * rn, MathF.PI / 8f);
        Polygon(throatRing, Vector2.Zero, 0.45f * rn, 0f);
        Polygon(exitRing, Vector2.Zero, rn, 0f);
        Polygon(lining, Vector2.Zero, 0.86f * rn, 0f);
        for (var n = 0; n < 4; n++)
        {
            var dir = n switch { 0 => Vector3.UnitX, 1 => Vector3.UnitY, 2 => -Vector3.UnitX, _ => -Vector3.UnitY };
            var start = new Vector3(0f, 0f, zm) + dir * (0.95f * b);
            var neckEnd = start + dir * (0.12f * t);
            var mouth = new Vector3(0f, 0f, zm) + dir * (0.98f * t);
            var up = MathF.Abs(dir.Y) > 0.5f ? Vector3.UnitZ : Vector3.UnitY;
            k.Prism(start, neckEnd, up, collar, collar, k.FrameDark, false, false);
            k.Prism(neckEnd, mouth, up, throatRing, exitRing, k.Frame, true, false);
            var along = mouth - neckEnd;
            k.Prism(mouth, mouth - along * 0.7f, up, lining, lining, Tag(0.05f), false, true);
            var lipFrame = new Geometry(k.V, k.I, new Frame(mouth, dir, Vector3.Normalize(Vector3.Cross(up, dir)), Vector3.Cross(dir, Vector3.Normalize(Vector3.Cross(up, dir))), 0f));
            lipFrame.Annulus(exitRing, lining, Vector2.Zero, 0f, 1f, k.Frame);
        }
    }

    // A tank: a plate at each end, vessels between them (one, or a cluster of two by two), each with domed ends, a neck
    // into each plate, clamp bands at every step and a painted band round its middle; longerons and a ring frame at
    // every step hold them.
    private static void BuildShipTank(ShipKit k, in ResolvedPart part, int across)
    {
        var h = k.H;
        var length = part.LengthMm / 1000f;
        var step = (part.Definition.Length?.StepMm ?? 1000) / 1000f;
        var f = h * k.L.Flange;
        k.Flange(0f, f, 0f, true);
        k.Flange(length - f, length, length, true);
        var body = k.Body;
        var cell = body / across;
        var radius = k.L.Vessel * cell;
        var sides = across == 1 ? 20 : 14;
        var gap = 0.1f * h;
        var za = f + gap;
        var zb = length - f - gap;
        var dome = MathF.Min(0.6f * radius, 0.3f * (zb - za));
        Span<Vector2> ring = stackalloc Vector2[sides];
        Span<Vector2> next = stackalloc Vector2[sides];
        Span<Vector2> clamp = stackalloc Vector2[sides];
        var g = k.Space;
        for (var i = 0; i < across; i++)
        {
            for (var j = 0; j < across; j++)
            {
                var centre = new Vector2((2 * i + 1 - across) * cell, (2 * j + 1 - across) * cell);
                // Domes: rings of an ellipse at each end.
                const int domeRings = 4;
                for (var end = 0; end < 2; end++)
                {
                    var sign = end == 0 ? -1f : 1f;
                    var zEdge = end == 0 ? za + dome : zb - dome;
                    for (var r = 0; r < domeRings; r++)
                    {
                        var a0 = r * MathF.PI / 2f / domeRings;
                        var a1 = (r + 1) * MathF.PI / 2f / domeRings;
                        Polygon(ring, centre, radius * MathF.Cos(a0), MathF.PI / sides);
                        Polygon(next, centre, MathF.Max(radius * MathF.Cos(a1), 1e-3f), MathF.PI / sides);
                        var z0 = zEdge + sign * dome * MathF.Sin(a0);
                        var z1 = zEdge + sign * dome * MathF.Sin(a1);
                        if (r == domeRings - 1)
                            g.Cap(ring, centre, z0, sign, k.Tank);
                        else
                            g.Loft(ring, z0, next, z1, centre, k.Tank, 1f);
                    }
                    k.Pipe(new Vector3(centre, end == 0 ? f : zb - 0.05f * dome), new Vector3(centre, end == 0 ? za + 0.05f * dome : length - f), 0.14f * radius, k.FrameDark, 8, false);
                }
                // The cylinder, its middle band painted and clamp bands at every step.
                Polygon(ring, centre, radius, MathF.PI / sides);
                Polygon(clamp, centre, radius + 0.022f * h, MathF.PI / sides);
                var c0 = za + dome;
                var c1 = zb - dome;
                var mid = 0.5f * (c0 + c1);
                var bands = part.Steps * k.L.BandsPerStep;
                var bw = k.L.Band * h * 0.5f;
                // The painted band lies between the two clamp bands nearest the middle (there are always an even number).
                var stripe = MathF.Max(MathF.Min(0.08f * h, 0.5f * (c1 - c0) / bands - 2f * bw), 0.2f * bw);
                g.Loft(ring, c0, ring, mid - stripe, centre, k.Tank, 1f);
                g.Loft(ring, mid - stripe, ring, mid + stripe, centre, k.TankBand, 1f);
                g.Loft(ring, mid + stripe, ring, c1, centre, k.Tank, 1f);
                for (var n = 0; n < bands; n++)
                {
                    var z = c0 + (n + 0.5f) * (c1 - c0) / bands;
                    g.Annulus(clamp, ring, centre, z - bw, -1f, k.Frame);
                    g.Loft(clamp, z - bw, clamp, z + bw, centre, k.Frame, 1f);
                    g.Annulus(clamp, ring, centre, z + bw, 1f, k.Frame);
                }
            }
        }

        // Longerons: at the corners round one vessel, at the middle of each side round a cluster.
        var lw = k.L.Longeron * h;
        Span<Vector2> spots = stackalloc Vector2[4];
        if (across % 2 == 1)
        {
            var a = 0.72f * body;
            spots[0] = new(a, a); spots[1] = new(-a, a); spots[2] = new(-a, -a); spots[3] = new(a, -a);
        }
        else
        {
            var a = body - 1.4f * lw;
            spots[0] = new(a, 0f); spots[1] = new(0f, a); spots[2] = new(-a, 0f); spots[3] = new(0f, -a);
        }
        foreach (var spot in spots)
            k.Bar(new Vector3(spot, f), new Vector3(spot, length - f), Vector3.UnitZ, lw, lw, k.Frame, false);
        Span<Vector2> outer = stackalloc Vector2[8];
        Span<Vector2> inner = stackalloc Vector2[8];
        k.Outline(outer, 0.97f * body);
        k.Outline(inner, 0.97f * body - 0.06f * h);
        var hw = 0.03f * h;
        for (var i = 1; i < part.Steps; i++)
        {
            var z = i * step;
            g.Loft(outer, z - hw, outer, z + hw, Vector2.Zero, k.FrameDark, 1f);
            g.Loft(inner, z - hw, inner, z + hw, Vector2.Zero, k.FrameDark, -1f);
            g.Annulus(outer, inner, Vector2.Zero, z - hw, -1f, k.FrameDark);
            g.Annulus(outer, inner, Vector2.Zero, z + hw, 1f, k.FrameDark);
        }
        if (across % 2 == 0)
            k.Pipe(new Vector3(0f, 0f, f), new Vector3(0f, 0f, length - f), 0.08f * h, k.Accent, 8);
    }

    // A service bay: a closed hull below, open above between hazard-striped coamings, a deck inside with a cradle for
    // every slot (corner brackets, a docking socket and a lamp), beams across the opening and lamps inside its walls.
    private static void BuildServiceBay(ShipKit k, in ResolvedPart part, IReadOnlyDictionary<string, PartSize> sizes)
    {
        var h = k.H;
        var length = Reach(part, out _);
        var f = h * k.L.Flange;
        k.Flange(0f, f, 0f, true);
        k.Flange(length - f, length, length, true);
        var body = k.Body;
        var wall = k.L.BayWall * h;
        Span<Vector2> outer = stackalloc Vector2[8];
        Span<Vector2> inner = stackalloc Vector2[8];
        k.Outline(outer, body);
        k.Outline(inner, body - wall);
        // Faces 0, 1 and 2 (the top and its chamfers) are open.
        Span<float> bases = [0f, 0f, 0f, k.Dark, k.Dark, k.Dark, k.Dark, k.Dark];
        Span<float> panels = [0f, 0f, 0f, k.Hull, k.Alt, k.Dark, k.Alt, k.Hull];
        Span<float> insideBase = [0f, 0f, 0f, k.FrameDark, k.FrameDark, k.FrameDark, k.FrameDark, k.FrameDark];
        Span<float> none = [0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f];
        var segments = Math.Max(2, (int)MathF.Round((length - 2f * f) / h));
        k.Panels(outer, f, outer, length - f, segments, bases, panels, 9);
        k.Panels(inner, f, inner, length - f, 1, insideBase, none, 0, -1f);
        // The coamings: the walls' top edges, striped.
        for (var e = 0; e < 2; e++)
        {
            var p = e == 0 ? 0 : 3;
            var o = outer[p];
            var i = inner[p];
            var normal = Vector3.Normalize(new Vector3(e == 0 ? -1f : 1f, 1f, 0f) * new Vector3(0.3f, 1f, 0f));
            var count = Math.Max(4, (int)MathF.Round((length - 2f * f) / (0.18f * h)));
            k.Face(new Vector3(o, f), new Vector3(o, length - f), new Vector3(i, length - f), new Vector3(i, f), Vector3.UnitY, k.Dark);
            k.Stripes(new Vector3(i, f + 0.02f * h), new Vector3(i, length - f - 0.02f * h), new Vector3(o, length - f - 0.02f * h), new Vector3(o, f + 0.02f * h),
                normal.Y > 0 ? Vector3.UnitY : normal, 0.004f * h, count);
        }

        // The deck, at the slots' height, from wall to wall.
        var deck = float.NaN;
        for (var n = 0; n < part.Definition.Nodes.Length; n++)
            if (part.Definition.Nodes[n].Kind == PartJoin.Slot)
                deck = part.Node(n).At.Y / 1000f;
        if (float.IsNaN(deck))
            deck = -0.6f * h;
        var iw = body - wall;
        var deckHalf = MathF.Min(iw, 2f * iw - k.Cut(iw) - MathF.Abs(deck));
        Slab(k.V, k.I, new Vector3(0f, deck - 0.03f * h, 0.5f * length), new Vector3(deckHalf, 0.03f * h, 0.5f * length - f), k.Alt);
        // Rails along the deck's edges.
        for (var side = -1; side <= 1; side += 2)
            Slab(k.V, k.I, new Vector3(side * 0.9f * deckHalf, deck + 0.02f * h, 0.5f * length), new Vector3(0.025f * h, 0.02f * h, 0.5f * length - f), k.Frame);

        Span<Vector2> socket = stackalloc Vector2[8];
        Span<Vector2> socketTop = stackalloc Vector2[8];
        // A cradle for every slot: brackets at its corners as high as its class is wide, a socket and a lamp.
        for (var n = 0; n < part.Definition.Nodes.Length; n++)
        {
            var node = part.Node(n);
            if (node.Kind != PartJoin.Slot)
                continue;
            var width = sizes[node.Size].WidthMm / 1000f;
            var half = MathF.Min(0.38f * width, 0.8f * deckHalf);
            var at = new Vector3(node.At.X, node.At.Y, node.At.Z) / 1000f;
            var high = 0.035f * width;
            var arm = 0.22f * half;
            var thick = 0.03f * width;
            for (var c = 0; c < 4; c++)
            {
                var sx = c is 0 or 3 ? 1f : -1f;
                var sz = c < 2 ? 1f : -1f;
                var corner = at + new Vector3(sx * half, 0f, sz * half);
                Slab(k.V, k.I, corner + new Vector3(-sx * arm * 0.5f, 0.5f * high, -sz * thick * 0.5f), new Vector3(arm * 0.5f, 0.5f * high, thick * 0.5f), k.Accent);
                Slab(k.V, k.I, corner + new Vector3(-sx * thick * 0.5f, 0.5f * high, -sz * (arm * 0.5f + thick)), new Vector3(thick * 0.5f, 0.5f * high, arm * 0.5f - thick * 0.5f), k.Accent);
            }
            Polygon(socket, Vector2.Zero, 0.07f * width, MathF.PI / 8f);
            Polygon(socketTop, Vector2.Zero, 0.05f * width, MathF.PI / 8f);
            k.Prism(at, at + new Vector3(0f, 0.6f * high, 0f), Vector3.UnitZ, socket, socketTop, k.Dark, false, true);
            k.Light(at + new Vector3(0f, 0.6f * high, 0f), Vector3.UnitY, 0.015f * width, k.LampDim);
        }

        // Beams across the opening, following the outline over the top.
        var beams = Math.Max(1, segments - 1);
        for (var bIndex = 1; bIndex <= beams; bIndex++)
        {
            var z = f + bIndex * (length - 2f * f) / (beams + 1);
            for (var p = 0; p < 3; p++)
            {
                var from = new Vector3(outer[p], z);
                var to = new Vector3(outer[p + 1], z);
                var outward = Vector3.Normalize(new Vector3(0.5f * (outer[p] + outer[p + 1]), 0f));
                k.Bar(from - outward * (0.5f * wall), to - outward * (0.5f * wall), outward, 0.03f * h, 0.5f * wall, k.Frame);
            }
        }
        // Lamps high inside each wall.
        for (var side = -1; side <= 1; side += 2)
        {
            for (var n = 0; n < segments; n++)
            {
                var z = f + (n + 0.5f) * (length - 2f * f) / segments;
                k.Light(new Vector3(side * iw, 0.35f * iw, z), new Vector3(-side, 0f, 0f), 0.025f * h, k.Lamp);
            }
        }
    }
}
