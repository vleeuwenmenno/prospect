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
        // A skin is a look only: the sleek one is a builder of its own over the same boxes and nodes.
        if (PartCovers.Sleek(part) && BuildSleekPart(kit, part, sizes))
            return true;
        switch (definition.Role)
        {
            case "wedgePlate":
            case "wedgePlate30":
            case "wedgePlate45":
                BuildWedge(kit, part); return true;
            case "seatPlate": BuildSeat(kit, part); break;
            case "hardpoint": BuildHardpoint(kit, part); break;
            case "cockpit": BuildCockpit(kit, part); break;
            case "fuselage": BuildFuselage(kit, part); break;
            case "adapter": BuildAdapter(kit, part, sizes); break;
            case "truss": BuildTruss(kit, part); break;
            case "tailCap": BuildTailCap(kit, part); break;
            case "engine": BuildMainEngine(kit, part); break;
            case PartDefinition.DriveUnitRole: BuildDriveUnit(kit, part); break;
            case "thruster": BuildThrusterBlock(kit, part); break;
            case "tank": BuildShipTank(kit, part, look.TankAcross.GetValueOrDefault(definition.Size, 1)); break;
            case "serviceBay": BuildServiceBay(kit, part); break;
            case "reactor": BuildReactor(kit); break;
            case "battery": BuildBattery(kit); break;
            case "gyro": BuildGyro(kit); break;
            case "shield": BuildShieldEmitter(kit); break;
            // A drive of a class no bay holds is clipped on outside, a pod drawn to its own low box.
            case "ftl" when !InABay(definition, sizes): BuildFtlPod(kit, part); break;
            case "ftl": BuildFtlDrive(kit); break;
            case "cargoRack": case "droneBay": case "oreHopper": BuildHold(kit, part); break;
            case "oreBin": BuildOreVault(kit, part); break;
            case "tractorBeam": case "miningLaser": BuildShipTurret(kit, part); break;
            case "gasScanner":
            case "asteroidScanner":
            case "asteroidLocator":
            case "advancedLocator":
            case "sensorMast":
                BuildInstrument(kit, part); break;
            case PartDefinition.EscapeDroneRole:
            case PartDefinition.WorkDroneRole:
                return BuildCraft(part, vertices, indices);
            default: return false;
        }
        kit.Pads(part);
        // The cover is a model of its own laid over the finished bay, so a closed bay is the open one and more.
        if (definition.Role == "serviceBay" && PartCovers.Closed(part))
            BuildBayCover(kit, part);
        return true;
    }

    /// <summary>Whether some bay of the catalogue holds a module of this part's class.</summary>
    private static bool InABay(PartDefinition definition, IReadOnlyDictionary<string, PartSize> sizes)
    {
        foreach (var size in sizes.Values)
            if (size.Fits.ContainsKey(definition.Size)) return true;
        return false;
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

    // Each tread touches the inclined mounting plane at its leading edge. An enclosing
    // rectangular solid would stick through that plane and block the mounted part.
    private static void BuildWedge(ShipKit k, in ResolvedPart part)
    {
        for (int i = 0; i < part.Definition.Boxes.Length; i++)
        {
            var box = part.Box(i);
            var y = (box.Min.Y + box.Max.Y) / 2000f;
            var top = box.Max.Z / 1000f;
            var half = (box.Max.Y - box.Min.Y) / 2000f;
            Case(k, 0, y, .57f, half, 0, .065f, k.Frame, .025f);
            Case(k, 0, y, .49f, half - .006f, .065f, top - .055f, k.Dark, .025f);
            Case(k, 0, y, .53f, half - .004f, top - .055f, top - .009f, k.Alt, .03f);
            for (int side = -1; side <= 1; side += 2)
            {
                Case(k, side * .465f, y, .041f, .046f, .061f, top - .054f, k.Accent, .012f);
                k.Bolt(new(side * .44f, y, top - .009f), Vector3.UnitZ, .012f, k.Frame);
            }
            var edge = new Vector3(0, y - half + .025f, top - .009f);
            var span = .37f * Vector3.UnitX;
            var band = .07f * Vector3.UnitY;
            k.Stripes(edge - span, edge + span, edge + span + band, edge - span + band, Vector3.UnitZ, .008f, 6);
        }
    }

    private static void BuildSeat(ShipKit k, in ResolvedPart part)
    {
        var h = k.H;
        Case(k, 0, 0, .59f * h, .59f * h, 0, .085f * h, k.Frame, .11f * h);
        Case(k, 0, 0, .47f * h, .47f * h, .085f * h, Reach(part, out _) - .06f * h, k.Accent, .08f * h);
        for (int side = -1; side <= 1; side += 2)
            for (int sign = -1; sign <= 1; sign += 2)
                k.Bolt(new(side * .49f * h, sign * .46f * h, .085f * h), Vector3.UnitZ, .045f * h, k.Hull);
    }

    private static void BuildHardpoint(ShipKit k, in ResolvedPart part)
    {
        var h = k.H;
        var end = Reach(part, out _);
        var back = end - h * k.L.Flange;
        Case(k, 0, 0, .58f * h, .58f * h, 0, .1f * h, k.Hull, .12f * h);
        Case(k, 0, 0, .41f * h, .41f * h, .1f * h, back, k.Dark, .12f * h);
        for (int i = 0; i < 4; i++)
        {
            var normal = Cardinal(i);
            var axis = Cardinal(i + 1);
            for (int side = -1; side <= 1; side += 2)
            {
                var offset = side * .29f * h * axis;
                k.Bar(offset + normal * (.48f * h) + Vector3.UnitZ * (.075f * h),
                    offset + normal * (.82f * h) + Vector3.UnitZ * back, axis, .055f * h, .07f * h, k.Accent);
            }
        }
        k.Flange(back, end, end, true);
    }

    // Box-section stringers and equipment cases. Their long axis runs down the ship.
    private static void Case(ShipKit k, float x, float y, float width, float height, float from, float to, float tag, float bevel = 0f, bool caps = true)
    {
        Span<Vector2> section = stackalloc Vector2[8];
        if (bevel > 0)
            Octagon(section, width, height, bevel);
        else
        {
            section = section[..4];
            Rectangle(section, width, height);
        }
        k.Prism(new(x, y, from), new(x, y, to), Vector3.UnitY, section, section, tag, caps, caps);
    }

    // A flush-ended pressure shell between two couplers. Open structures have a solid bulkhead at each end.
    private static void Couplers(ShipKit k, float length, bool open)
    {
        var f = k.H * k.L.Flange;
        k.Flange(0, f, 0, open);
        k.Flange(length - f, length, length, open);
    }

    // Rectangular access cover on a surface, with a folded edge revealing the primer.
    private static void Cover(ShipKit k, Vector3 at, Vector3 across, Vector3 along, Vector3 normal, float tag)
    {
        k.Plate(at - across - along, at + across - along, at + across + along, at - across + along,
            normal, k.Lift, k.H * k.L.PanelBevel, tag, k.Frame);
    }

    // Low, projecting keel with the bridge stepped back above it. The visor wraps across the
    // sloping front and both shoulders, within a raised roll cage. The brow carries the dorsal pad.
    private static void BuildCockpit(ShipKit k, in ResolvedPart part)
    {
        Reach(part, out var tip);
        var h = k.H;
        var f = h * k.L.Flange;
        var shoulder = MathF.Min(part.Box(0).Max.Z, part.Box(1).Max.Z) / 1000f;
        var sill = float.Lerp(tip, shoulder, k.L.Nose);
        var brow = float.Lerp(shoulder, -f, 1f - k.L.Canopy);
        k.Flange(-f, 0, 0, true);

        Span<Vector2> chin = stackalloc Vector2[8];
        Span<Vector2> lip = stackalloc Vector2[8];
        Span<Vector2> mid = stackalloc Vector2[8];
        Span<Vector2> roof = stackalloc Vector2[8];
        k.Outline(chin, .44f * h, -.72f * h, -.32f * h, .10f * h);
        k.Outline(lip, .735f * h, -.91f * h, -.13f * h, .15f * h);
        k.Outline(mid, .76f * h, -.955f * h, .40f * h, .21f * h);
        k.Outline(roof, k.Body, -.92f * h, .94f * h, .29f * h);
        var g = k.Space;
        g.Cap(chin, new(0, -.52f * h), tip, -1, k.Dark);
        ReadOnlySpan<float> armour = [k.Alt, k.Hull, k.Alt, k.Hull, k.Alt, k.Dark, k.Alt, k.Hull];
        ReadOnlySpan<float> visor = [k.Window, k.Glass, k.Window, k.Alt, k.Frame, k.Dark, k.Frame, k.Alt];
        g.Loft(chin, tip, lip, sill, new(0, -.5f * h), armour, 1);
        g.Loft(lip, sill, mid, shoulder, new(0, -.3f * h), visor, 1);
        g.Loft(mid, shoulder, roof, brow, Vector2.Zero, visor, 1);
        g.Loft(roof, brow, roof, -f, Vector2.Zero, k.Dark, 1);
        // Two rake angles, with a narrow centre post and cyan instrument reflections below the glass.
        for (int i = -1; i <= 1; i++)
        {
            var a = new Vector3(i * .585f * h, -.13f * h, sill);
            var b = new Vector3(i * .55f * h, .40f * h, shoulder);
            var c = new Vector3(i * (k.Body - .29f * h), .94f * h, brow);
            var w = (i == 0 ? .026f : .055f) * h;
            k.Bar(a, b, Vector3.UnitY, w, .043f * h, k.Frame);
            k.Bar(b, c, Vector3.UnitY, w, .043f * h, k.Frame);
            if (i == 0) continue;

            // Quarter light framed against the sloping cheek, with a forward windscreen post.
            var fore = new Vector3(.76f * i * h, .19f * h, shoulder);
            var aft = new Vector3(k.Body * i, .65f * h, brow);
            var rise = Vector3.UnitY * (.27f * h);
            var normal = i * Vector3.Normalize(Vector3.Cross(Vector3.UnitY, aft - fore));
            var left = Vector3.Lerp(fore, aft, .14f);
            var right = Vector3.Lerp(fore, aft, .91f);
            k.Plate(left - rise, right - 1.6f * rise, right, left, normal, k.Lift, .023f * h, k.Glass, k.Frame);
            k.Bar(fore, new(.55f * i * h, .4f * h, shoulder), Vector3.UnitZ, .023f * h, .026f * h, k.Frame);
            var x = i * h;
            Case(k, .267f * x, -.52f * h, .114f * h, .042f * h, tip - .012f * h, tip + .04f * h, k.Lamp);
            Case(k, .302f * x, -.112f * h, .238f * h, .022f * h, sill - .023f * h, sill + .04f * h, k.Window);
            Case(k, .81f * x, -.27f * h, .15f * h, .26f * h, shoulder + .07f * h, -f, k.Hull, .07f * h);
            Case(k, .815f * x, -.274f * h, .16f * h, .24f * h, shoulder + .22f * h, shoulder + .47f * h, k.Accent, .05f * h);
            k.Light(new(.96f * x, -.28f * h, shoulder + .13f * h), i * Vector3.UnitX, .047f * h, i < 0 ? k.Port : k.Starboard);
            k.Bar(new(.695f * x, -.39f * h, sill), new(.84f * x, -.40f * h, shoulder + .12f * h), Vector3.UnitY, .07f * h, .13f * h, k.Hull);
            k.Bar(new(.74f * x, -.22f * h, sill), new(.85f * x, -.16f * h, shoulder + .12f * h), Vector3.UnitY, .036f * h, .055f * h, k.Accent);
            Cover(k, new(i * k.Body, .34f * h, (brow - f) / 2), Vector3.UnitY * (.29f * h),
                Vector3.UnitZ * ((-f - brow) * .46f), i * Vector3.UnitX, k.Hull);
            for (var j = 0; j < 4; j++)
                Case(k, .93f * x, .36f * h, .022f * h, .135f * h, brow + (.18f + j * .1f) * h, brow + (.24f + j * .1f) * h, k.Dark);
        }
        // Dorsal survey camera on the glacis, between the headlamps.
        Case(k, 0, -.28f * h, .129f * h, .087f * h, tip + .085f * h, sill, k.Alt, .038f * h);
        Case(k, 0, -.273f * h, .081f * h, .039f * h, tip + .068f * h, tip + .102f * h, k.Window);
        Case(k, 0, .93f * h, .59f * h, .047f * h, brow - .212f * h, -f, k.Hull);
        Case(k, 0, .936f * h, .26f * h, .027f * h, brow - .223f * h, brow - .207f * h, k.Lamp);
        Case(k, 0, -.91f * h, .35f * h, .08f * h, sill, -f, k.Alt);
    }

    // Segmented pressure car. White saddle plates straddle an inset radiator. The continuous
    // orange cable trays sit in trenches between the plates and the side hardpoints.
    private static void BuildFuselage(ShipKit k, in ResolvedPart part)
    {
        var h = k.H;
        var f = h * k.L.Flange;
        var length = part.LengthMm / 1000f;
        var step = length / part.Steps;
        Couplers(k, length, false);
        Span<Vector2> outline = stackalloc Vector2[8];
        k.Outline(outline, k.Body);
        k.Space.Loft(outline, f, outline, length - f, Vector2.Zero, k.Dark, 1);
        for (int i = -1; i <= 1; i += 2)
        {
            Case(k, .76f * i * h, .71f * h, .072f * h, .072f * h, f, length - f, k.Accent, .026f * h);
            Case(k, .72f * i * h, -.72f * h, .085f * h, .085f * h, f, length - f, k.Frame);
            for (int j = 0; j < part.Steps; j++)
            {
                var a = MathF.Max(f, step * j) + h * k.L.Seam;
                var b = MathF.Min(length - f, step * (j + 1)) - h * k.L.Seam;
                var mid = (a + b) / 2;
                var run = Vector3.UnitZ * ((b - a) / 2);
                Cover(k, new(i * k.Body, 0, mid), Vector3.UnitY * (.55f * h), run, Vector3.UnitX * i, k.Alt);
                Case(k, .405f * i * h, .862f * h, .235f * h, .111f * h, a, b, k.Hull, .062f * h);
                Case(k, .33f * i * h, -.876f * h, .30f * h, .068f * h, a, b, k.Alt, .05f * h);
                Case(k, .75f * i * h, .72f * h, .111f * h, .113f * h, a + .009f * h, a + .065f * h, k.Frame);
                for (int v = 0; v < 3; v++)
                {
                    var z = a + (b - a) * (.2f + v * .3f);
                    Case(k, i * .083f * h, k.Body, .078f * h, .034f * h, z, z + .028f * h, k.Frame);
                }
            }
        }
    }

    // The converter spreads the load through four sloping buttresses. Exposed hydraulic
    // rams run from the small neck to the broad end, either side of each buttress.
    private static void BuildAdapter(ShipKit k, in ResolvedPart part, IReadOnlyDictionary<string, PartSize> sizes)
    {
        var end = Reach(part, out _);
        var big = k.Sized(sizes[part.Node(0).At.Z > 0 ? part.Node(0).Size : part.Node(1).Size].WidthMm / 2000f);
        var neck = MathF.Max(part.Box(0).Min.Z, part.Box(1).Min.Z) / 1000f;
        var f = k.H * k.L.Flange;
        var back = end - big.H * k.L.Flange;
        k.Flange(0, f, 0, true);
        big.Flange(back, end, end, true);
        Span<Vector2> a = stackalloc Vector2[8];
        Span<Vector2> b = stackalloc Vector2[8];
        k.Outline(a, k.Body);
        big.Outline(b, big.Body);
        k.Space.Loft(a, f, a, neck, Vector2.Zero, k.Alt, 1);
        k.Rib(k.Body, f + .10f * k.H, f + .21f * k.H, k.Accent);
        k.Space.Loft(a, neck, b, back, Vector2.Zero, k.Dark, 1);
        for (var i = 0; i < 4; i++)
        {
            var n = Cardinal(i);
            var t = Cardinal((i + 1) % 4);
            var start = n * k.Body + Vector3.UnitZ * neck;
            var finish = n * big.Body + Vector3.UnitZ * back;
            var slope = Vector3.Normalize(Vector3.Cross(t, finish - start));
            var u = t * (.35f * k.H);
            var v = t * (.31f * big.H);
            k.Plate(start - u, start + u, finish + v, finish - v, slope, .13f * k.H, .045f * k.H, k.Hull, k.Alt);
            var panel = Vector3.Lerp(start, finish, .60f) + slope * (.13f * k.H);
            var along = Vector3.Normalize(finish - start);
            Cover(k, panel, .25f * k.H * t, .22f * k.H * along, slope, k.Alt);
            for (int louvre = -1; louvre <= 1; louvre++)
            {
                var at = panel + louvre * .113f * k.H * along + slope * k.Lift;
                k.Bar(at - .19f * k.H * t, at + .19f * k.H * t, slope, .031f * k.H, .025f * k.H, k.Glass);
            }
            for (int s = -1; s <= 1; s += 2)
            {
                var p = start + t * (s * .51f * k.H) + Vector3.UnitZ * (.052f * k.H);
                var q = finish + t * (s * .47f * big.H);
                var mid = Vector3.Lerp(p, q, .52f);
                k.Pipe(p, mid, .071f * k.H, k.Frame);
                k.Pipe(mid, q, .115f * k.H, k.Accent, 8, true);
            }
        }
    }

    private static Vector3 Cardinal(int i) => (i & 3) switch
    {
        0 => Vector3.UnitX,
        1 => Vector3.UnitY,
        2 => -Vector3.UnitX,
        _ => -Vector3.UnitY
    };

    // Four open Warren girders. Each diagonal pair lands on an orange shoe. Supply and
    // return lines sit well inside the cage so there is daylight through the web.
    private static void BuildTruss(ShipKit k, in ResolvedPart part)
    {
        var h = k.H;
        var length = part.LengthMm / 1000f;
        var f = h * k.L.Flange;
        var pitch = (length - 2 * f) / part.Steps;
        var rail = h * k.L.Longeron;
        var brace = h * k.L.Brace;
        var r = h * k.L.FrameAt;
        Couplers(k, length, true);
        // The offset sockets share the tail flange. Keep their locating collars below its mating plane.
        for (int i = 0; i < part.Definition.Nodes.Length; i++)
        {
            var node = part.Node(i);
            if (node.Kind != PartJoin.Stack || node.At.X == 0) continue;
            var x = node.At.X / 1000f;
            Case(k, x, 0, .16f * h, .16f * h, length - .5f * f, length - .09f * f, k.Accent, .06f * h);
            Case(k, x, 0, .12f * h, .12f * h, length - .13f * f, length - .06f * f, k.Dark, .046f * h);
        }
        for (int i = 0; i < 4; i++)
        {
            var n = Cardinal(i);
            var t = Cardinal(i + 1);
            var corner = (n + t) * r;
            var pipe = n * (1.55f * k.L.Conduit * h);
            k.Pipe(pipe + Vector3.UnitZ * f, pipe + Vector3.UnitZ * (length - f), h * k.L.Conduit, i % 2 == 0 ? k.Accent : k.Frame, 8);
            k.Bar(corner + Vector3.UnitZ * f, corner + Vector3.UnitZ * (length - f), n, rail, rail, k.Alt, false);
            for (int j = 0; j < part.Steps; j++)
            {
                var a = f + pitch * j;
                var b = a + pitch;
                var start = n * r + Vector3.UnitZ * a;
                var end = n * r + Vector3.UnitZ * b;
                var mid = (start + end) / 2 + t * r;
                k.Bar(start - t * r, mid, n, brace, brace, k.Hull, false);
                k.Bar(end - t * r, mid, n, brace, brace, k.Hull, false);
                k.Bar(mid - Vector3.UnitZ * brace, mid + Vector3.UnitZ * brace, n, 1.26f * rail, 1.26f * rail, k.Accent);
                k.Bar(start - t * r, start + t * r, n, brace * .6f, brace * .8f, k.Frame, false);
            }
        }
    }

    // Recessed maintenance plug under a tapered four-leaf shield, with a pair of red beacons.
    private static void BuildTailCap(ShipKit k, in ResolvedPart part)
    {
        var h = k.H;
        var end = Reach(part, out _);
        var f = h * k.L.Flange;
        k.Flange(0, f, 0, true);
        Span<Vector2> a = stackalloc Vector2[8];
        Span<Vector2> b = stackalloc Vector2[8];
        k.Outline(a, k.Body);
        k.Outline(b, .47f * h);
        var lip = .83f * end;
        k.Space.Loft(a, f, b, lip, Vector2.Zero, k.Dark, 1);
        k.Space.Cap(b, Vector2.Zero, lip, 1, k.Alt);
        k.Pipe(Vector3.UnitZ * lip, Vector3.UnitZ * (.97f * end), .34f * h, k.Frame, 12, true);
        k.Pipe(Vector3.UnitZ * (.96f * end), Vector3.UnitZ * end, .271f * h, k.Dark, 12, true);
        Case(k, 0, 0, .173f * h, .041f * h, .98f * end, end + .022f * h, k.Accent);
        for (int i = 0; i < 4; i++)
        {
            var n = Cardinal(i);
            var t = Cardinal(i + 1);
            var p = n * k.Body + Vector3.UnitZ * f;
            var q = n * (.47f * h) + Vector3.UnitZ * lip;
            var normal = Vector3.Normalize(Vector3.Cross(t, q - p));
            var u = t * (.51f * h);
            var v = t * (.24f * h);
            k.Plate(p - u, p + u, q + v, q - v, normal, .11f * h, k.Lift, k.Hull, k.Alt);
            var corner = (n + t) * (.70f * h);
            var foot = corner + Vector3.UnitZ * f;
            var top = (n + t) * (.39f * h) + Vector3.UnitZ * (.88f * end);
            k.Bar(foot, top, n + t, .092f * h, .072f * h, k.Alt);
            k.Bar(Vector3.Lerp(foot, top, .62f), Vector3.Lerp(foot, top, .78f), n + t, .103f * h, .081f * h, k.Accent);
            if (i % 2 == 0) k.Light(top, Vector3.UnitZ, .061f * h, k.Port);
        }
    }

    // The combustion chamber is suspended from four armoured pump housings. A stepped
    // ceramic liner and coolant hoops give the bell a visible wall even seen end-on.
    private static void BuildMainEngine(ShipKit k, in ResolvedPart part)
    {
        var h = k.H;
        var l = k.L;
        var f = h * l.Flange;
        var end = Reach(part, out _);
        var root = MathF.Max(part.Box(0).Min.Z, part.Box(1).Min.Z) / 1000f;
        k.Flange(0, f, 0, true);
        var axis = Vector3.UnitZ;
        k.Pipe(axis * f, axis * root, l.Collar * h, k.Alt, 16, true);
        for (var i = 0; i < 4; i++)
        {
            var n = Cardinal(i);
            var t = Cardinal(i + 1);
            var a = .707f * h * n + axis * (f + .016f * h);
            var b = .64f * h * n + axis * (.78f * root);
            k.Bar(a, b, n, .275f * h, .203f * h, k.Dark);
            k.Bar(a + n * (.18f * h), b + n * (.18f * h), n, .224f * h, .074f * h, k.Hull);
            k.Bar(Vector3.Lerp(a, b, .65f) + n * (.19f * h), Vector3.Lerp(a, b, .84f) + n * (.19f * h), n, .232f * h, .078f * h, k.Accent);
            var inlet = (n + t) * (.49f * h) + axis * f;
            var elbow = (n + t) * (.52f * h) + axis * (.79f * root);
            k.Pipe(inlet, elbow, .105f * h, k.Frame, 8);
            k.Pipe(elbow, (n + t) * (.304f * h) + axis * root, .108f * h, k.TankBand, 8, true);
        }
        k.Pipe(axis * (.88f * root), axis * (root + .025f * h), (l.Collar + .052f) * h, k.Frame, l.BellSides, true);
        Bell(k, root, end);
    }

    // The bell from its root to its exit, with a stepped ceramic liner, coolant hoops and a glowing slot near the rim.
    private static void Bell(ShipKit k, float root, float end)
    {
        var h = k.H;
        var l = k.L;
        var throat = h * l.BellExit * l.BellThroat;
        var wall = l.BellWall * h;
        float Radius(float t) => float.Lerp(throat, h * l.BellExit, 1 - MathF.Pow(1 - t, l.BellCurve));
        Span<Vector2> aRing = stackalloc Vector2[l.BellSides];
        Span<Vector2> bRing = stackalloc Vector2[l.BellSides];
        Span<Vector2> slot = stackalloc Vector2[l.BellSides];
        var g = k.Space;
        Polygon(aRing, Vector2.Zero, throat, 0);
        g.Cap(aRing, Vector2.Zero, root + .03f * h, 1, k.ThroatHot);
        for (int j = 0; j < l.BellRings; j++)
        {
            var a = (float)j / l.BellRings;
            var b = (j + 1f) / l.BellRings;
            var z0 = float.Lerp(root, end, a);
            var z1 = float.Lerp(root, end, b);
            Polygon(aRing, Vector2.Zero, Radius(a), 0);
            Polygon(bRing, Vector2.Zero, Radius(b), 0);
            // The liner has one luminous cooling slot two courses back from the rim.
            if (j == l.BellRings - 2)
            {
                Polygon(slot, Vector2.Zero, float.Lerp(Radius(a), Radius(b), 1 - l.CoolingSlot), 0);
                var seat = float.Lerp(z0, z1, 1 - l.CoolingSlot);
                g.Loft(aRing, z0, slot, seat, Vector2.Zero, k.FrameDark, -1);
                g.Loft(slot, seat, bRing, z1, Vector2.Zero, k.ThroatHot, -1);
            }
            else
                g.Loft(aRing, z0, bRing, z1, Vector2.Zero, a < l.GlowReach ? k.Throat : k.Glass, -1);
            Polygon(aRing, Vector2.Zero, Radius(a) + wall, 0);
            Polygon(bRing, Vector2.Zero, Radius(b) + wall, 0);
            g.Loft(aRing, z0, bRing, z1, Vector2.Zero, j % 2 == 0 ? k.Alt : k.FrameDark, 1);
            var outer = MathF.Min(.95f * h, Radius(b) + 1.92f * wall);
            Polygon(aRing, Vector2.Zero, outer, 0);
            var back = z1 - .19f * (z1 - z0);
            g.Loft(aRing, back, aRing, z1, Vector2.Zero, j == l.BellRings - 1 ? k.Hull : k.Frame, 1);
            Polygon(bRing, Vector2.Zero, float.Lerp(Radius(a), Radius(b), .81f) + wall, 0);
            g.Annulus(aRing, bRing, Vector2.Zero, back, -1, k.Frame);
            Polygon(bRing, Vector2.Zero, Radius(b) + (j == l.BellRings - 1 ? 0 : wall), 0);
            g.Annulus(aRing, bRing, Vector2.Zero, z1, 1, j == l.BellRings - 1 ? k.TankBand : k.Frame);
        }
    }

    // Four transverse jets and a larger outward jet on a short manifold.
    private static void BuildThrusterBlock(ShipKit k, in ResolvedPart part)
    {
        var h = part.Box(0).Max.X / 1000f;
        var end = Reach(part, out _);
        var head = k.L.ThrusterBody * h;
        var exit = k.L.ThrusterNozzle * h;
        Case(k, 0, 0, h, h, 0, .21f * end, k.Alt, .32f * h);
        Case(k, 0, 0, .77f * h, .77f * h, .21f * end, .31f * end, k.Accent, .21f * h);
        Case(k, 0, 0, head, head, .31f * end, .8f * end, k.Hull, .19f * h);
        Span<Vector2> lip = stackalloc Vector2[8];
        Span<Vector2> baseRing = stackalloc Vector2[8];
        for (int i = 0; i < 5; i++)
        {
            var n = i == 4 ? Vector3.UnitZ : Cardinal(i);
            var u = i == 4 ? Vector3.UnitX : Cardinal(i + 1);
            var centre = i == 4 ? end * n : Vector3.UnitZ * (.56f * end) + n * h;
            var reach = i == 4 ? .2f * end : h - head;
            var radius = i == 4 ? k.L.ThrusterAxialNozzle * exit : exit;
            var g = new Geometry(k.V, k.I, new Frame(centre, n, u, Vector3.Cross(n, u), reach));
            Polygon(baseRing, Vector2.Zero, .62f * radius, 0);
            Polygon(lip, Vector2.Zero, radius, 0);
            g.Loft(baseRing, 0, lip, reach, Vector2.Zero, k.Frame, 1);
            Polygon(baseRing, Vector2.Zero, .79f * radius, 0);
            g.Annulus(lip, baseRing, Vector2.Zero, reach, 1, k.TankBand);
            Polygon(lip, Vector2.Zero, .42f * radius, 0);
            g.Loft(lip, .1f * reach, baseRing, reach, Vector2.Zero, k.Dark, -1);
            g.Cap(lip, Vector2.Zero, .1f * reach, 1, k.Window);
        }
    }

    // Pressure bottles in an open cradle. The heads neck down to painted bosses.
    // Each length step buys a set of retaining straps and a tie on each side rail.
    private static void BuildShipTank(ShipKit k, in ResolvedPart part, int across)
    {
        var h = k.H;
        var f = h * k.L.Flange;
        var length = part.LengthMm / 1000f;
        var cell = h / across;
        var radius = cell * k.L.Vessel;
        var cap = MathF.Min(.48f * radius, .19f * (length - 2 * f));
        Couplers(k, length, true);
        var rings = k.L.BandsPerStep * part.Steps;
        var g = k.Space;
        Span<Vector2> shell = stackalloc Vector2[12];
        Span<Vector2> head = stackalloc Vector2[12];
        Span<Vector2> boss = stackalloc Vector2[12];
        for (int x = 0; x < across; x++)
            for (int y = 0; y < across; y++)
            {
                var centre = new Vector2((2 * x + 1) * cell - h, (2 * y + 1) * cell - h);
                Polygon(shell, centre, radius, 0);
                Polygon(head, centre, .8f * radius, 0);
                Polygon(boss, centre, .41f * radius, 0);
                for (int side = -1; side <= 1; side += 2)
                {
                    var z = side < 0 ? f : length - f;
                    var dz = -side * cap;
                    g.Loft(boss, z, head, z + .42f * dz, centre, k.Alt, 1);
                    g.Loft(head, z + .42f * dz, shell, z + dz, centre, k.TankBand, 1);
                }
                // Split the skin at the straps, so there is no hidden skin beneath them.
                var start = f + cap;
                var span = length - 2 * start;
                var previous = start;
                Polygon(head, centre, radius + .034f * cell, 0);
                for (int j = 0; j < rings; j++)
                {
                    var z = start + span * ((j + .5f) / rings);
                    var w = MathF.Min(.5f * k.L.Band * cell, .32f * span / rings);
                    g.Loft(shell, previous, shell, z - w, centre, k.Tank, 1);
                    g.Annulus(head, shell, centre, z - w, -1, k.Frame);
                    g.Loft(head, z - w, head, z + w, centre, j % 2 == 0 ? k.Alt : k.TankBand, 1);
                    g.Annulus(head, shell, centre, z + w, 1, k.Frame);
                    previous = z + w;
                }
                g.Loft(shell, previous, shell, length - start, centre, k.Tank, 1);
            }

        for (int i = 0; i < 4; i++)
        {
            var n = Cardinal(i);
            var p = n * (.90f * h);
            k.Bar(p + Vector3.UnitZ * f, p + Vector3.UnitZ * (length - f), n, .093f * h, .069f * h, k.Alt, false);
            k.Pipe(1.078f * p + Vector3.UnitZ * f, 1.078f * p + Vector3.UnitZ * (length - f), .029f * h, k.TankBand);
            for (int j = 0; j < part.Steps; j++)
            {
                var at = p + Vector3.UnitZ * (length * (j + .5f) / part.Steps);
                k.Bar(at - n * (.18f * h), at + n * (.091f * h), Vector3.UnitZ, .157f * h, .057f * h, k.Hull);
            }
        }
    }

    // Open module well. Slot centres come from the deck nodes. The widest layout shares
    // its socket with the narrow layout, with the additional sockets visible on either side.
    private static void BuildServiceBay(ShipKit k, in ResolvedPart part)
    {
        var h = k.H;
        var f = h * k.L.Flange;
        var end = Reach(part, out _);
        var wall = h * k.L.BayWall;
        Couplers(k, end, true);
        // High on the end walls, two rows of work lights above the lifting limits.
        for (var side = -1; side <= 1; side += 2)
        {
            var z = side < 0 ? f : end - f;
            var inward = -side * Vector3.UnitZ;
            var at = new Vector3(0, .784f * h, z);
            Cover(k, at, .54f * h * Vector3.UnitX, .139f * h * Vector3.UnitY, inward, k.Alt);
            for (int lamp = -1; lamp <= 1; lamp += 2)
            {
                var light = at + .282f * lamp * h * Vector3.UnitX + k.Lift * inward;
                k.Bar(light - .178f * h * Vector3.UnitX, light + .178f * h * Vector3.UnitX, Vector3.UnitY, .021f * h, .037f * h, k.Lamp);
            }
            var line = new Vector3(0, .531f * h, z);
            var u = .47f * h * Vector3.UnitX;
            var v = .049f * h * Vector3.UnitY;
            k.Stripes(line - u - v, line + u - v, line + u + v, line - u + v, inward, k.Lift / 4, 9);
        }
        var deck = 0f;
        for (int i = 0; i < part.Definition.Nodes.Length; i++)
        {
            var slot = part.Node(i);
            if (slot.Kind != PartJoin.Slot) continue;
            deck = slot.At.Y / 1000f;
            var z = slot.At.Z / 1000f;
            var centre = slot.At.X / 1000f;
            // All sockets finish at the same plane, so the large cradle can span both small sockets.
            Case(k, centre, deck - .032f * h, .15f * h, .03f * h, z - .222f * h, z + .222f * h, k.Frame);
            for (int pin = -2; pin <= 2; pin++)
                Case(k, centre + .052f * pin * h, deck - .01f * h, .016f * h, .01f * h, z - .085f * h, z + .085f * h, k.TankBand);
        }
        Case(k, 0, deck - .188f * h, .857f * h, .16f * h, f, end - f, k.Alt, .14f * h, caps: false);
        for (int i = -1; i <= 1; i += 2)
        {
            var x = i * h;
            var inner = k.Body - wall;
            Case(k, i * (k.Body - wall / 2), -.082f * h, wall / 2, .694f * h, f, end - f, k.Dark, caps: false);
            Case(k, i * (k.Body - wall), .608f * h, .115f * h, .084f * h, f, end - f, k.Hull, .04f * h, caps: false);
            Case(k, .562f * x, deck - .052f * h, .039f * h, .052f * h, f, end - f, k.Frame, caps: false);
            Case(k, i * inner, .45f * h, .03f * h, .029f * h, .19f * end, .81f * end, k.Lamp);
            Case(k, .86f * x, -.56f * h, .11f * h, .14f * h, f, end - f, k.Hull, .065f * h, caps: false);
            for (int j = 0; j < 4; j++)
            {
                var z = f + (j + .5f) * (end - 2 * f) / 4;
                var dz = .113f * (end - 2 * f);
                Cover(k, new(i * k.Body, .029f * h, z), Vector3.UnitY * (.52f * h), Vector3.UnitZ * dz, i * Vector3.UnitX, k.Alt);
                Case(k, i * inner, .005f * h, .046f * h, .33f * h, z - .047f * h, z + .047f * h, k.Frame);
                Case(k, i * inner, .591f * h, .126f * h, .125f * h, z - .059f * h, z + .059f * h, k.Accent, .038f * h);
            }
            for (int side = -1; side <= 1; side += 2)
            {
                var z = side < 0 ? f : end - f;
                k.Bar(new(.74f * x, .641f * h, z), new(.74f * x, .88f * h, z - .116f * side * h), Vector3.UnitX, .043f * h, .046f * h, k.TankBand);
            }
            k.Bar(new(.74f * x, .88f * h, f + .10f * h), new(.74f * x, .88f * h, end - f - .10f * h), Vector3.UnitY, .044f * h, .04f * h, k.TankBand);
        }
    }
}
