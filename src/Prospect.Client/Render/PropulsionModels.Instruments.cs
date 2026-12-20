using System.Numerics;
using Prospect.Game.World;

namespace Prospect.Client.Render;

internal static partial class PropulsionModels
{
    // All surface instruments stand on the same shock mount. Local +Z points off the skin.
    private static float InstrumentFoot(ShipKit k)
    {
        var h = k.H;
        Case(k, 0, 0, h, h, 0, .12f * h, k.Dark, .32f * h);
        Case(k, 0, 0, .966f * h, .966f * h, .115f * h, .22f * h, k.Hull, .35f * h);
        k.Pipe(.21f * h * Vector3.UnitZ, .26f * h * Vector3.UnitZ, .855f * h, k.Alt, 16, true);
        for (int i = 0; i < 4; i++)
        {
            var n = new Vector3(MathF.Cos(i * MathF.PI / 2), MathF.Sin(i * MathF.PI / 2), 0);
            var t = Vector3.Cross(Vector3.UnitZ, n);
            var at = (.89f * n + .19f * Vector3.UnitZ) * h;
            k.Bar(at - .31f * h * t, at + .31f * h * t, Vector3.UnitZ, .083f * h, .09f * h, k.Accent);
            k.Bar(at - .19f * h * t, at + .19f * h * t, Vector3.UnitZ, .05f * h, .099f * h, k.Lamp);
            k.Bolt(at + (.59f * t - .15f * n + .03f * Vector3.UnitZ) * h, Vector3.UnitZ, .068f * h, k.FrameDark);
        }
        return .26f * h;
    }

    // The turret is baked into the part's model at rest, both axes at zero: nothing poses the head in flight. The parts
    // are already in +Z space, so only the collar and pivot offsets are needed.
    private static void BuildShipTurret(ShipKit kit, in ResolvedPart part)
    {
        var k = kit.Sized(part.Box(0).Max.X / 1000f);
        var deck = InstrumentFoot(k);
        var small = k.H * k.L.TurretSeatWidth;
        var tractor = k.L.Instruments.Tractor!;
        var laser = k.L.Instruments.Laser!;
        var mining = part.Definition.Role == "miningLaser";
        var frame = mining ? laser.Turret : tractor.Turret;
        BuildTurretBase(new PartBox(new(0, 0, deck + small), new(small), BlockFacing.Back, 1), frame, k.Hull, k.V, k.I);
        int yoke = k.V.Count;
        BuildTurretYoke(small, frame, k.V, k.I);
        int head = k.V.Count;
        if (mining) BuildLaserHead(small, laser, k.V, k.I);
        else BuildTractorHead(small, tractor, k.V, k.I);
        int light = k.V.Count;
        if (mining) BuildLaserLens(small, laser, k.V, k.I);
        else BuildTractorBars(small, tractor, k.V, k.I);
        var rgb = mining ? laser.LensLight(0, 0, 0) : tractor.BarLight(tractor.TurretIdleGlow);
        var glow = Glow([rgb.X, rgb.Y, rgb.Z], 1);
        for (int i = yoke; i < k.V.Count; i++)
        {
            var v = k.V[i];
            v.Position.Z += deck + (i < head ? frame.CollarOffset(small) : frame.PivotOffset(small));
            if (i >= light) v.Normal *= glow;
            k.V[i] = v;
        }
    }

    private static void BuildInstrument(ShipKit kit, in ResolvedPart part)
    {
        var k = kit.Sized(part.Box(0).Max.X / 1000f);
        var h = k.H;
        var deck = InstrumentFoot(k);
        var top = Reach(part, out _);
        var z = Vector3.UnitZ;
        if (part.Definition.Role == "sensorMast")
        {
            // A telescoping tower with swept crossbars and paired aerials.
            k.Pipe(z * deck, z * (.83f * h), .51f * h, k.Alt, 8, true);
            k.Pipe(z * (.8f * h), z * (.93f * h), .55f * h, k.Accent, 8, true);
            k.Pipe(z * (.91f * h), z * (top - .3f * h), .19f * h, k.Hull, 8, true);
            for (int i = 0; i < k.L.MastTines; i++)
            {
                float t = (float)i / (k.L.MastTines - 1);
                float level = float.Lerp(1.33f * h, top - .72f * h, t);
                Case(k, 0, 0, .29f * h, .27f * h, level - .12f * h, level + .12f * h, k.Alt, .1f * h);
                for (int s = -1; s <= 1; s += 2)
                {
                    var tip = new Vector3(s * (.91f - .43f * t) * h, 0, level + .18f * h);
                    k.Bar(z * level, tip, Vector3.UnitY, .063f * h, .085f * h, k.Frame);
                    k.Pipe(tip - z * (.11f * h), tip + z * (.21f * h), .096f * h, k.TankBand, 6, true);
                    k.Light(tip + z * (.21f * h), z, .055f * h, k.Lamp);
                }
            }
            k.Pipe(z * (top - .4f * h), z * (top - .14f * h), .23f * h, k.Dark, 8, true);
            k.Pipe(z * (top - .16f * h), z * (top - .01f * h), .16f * h, k.Port, 8, true);
            return;
        }

        var look = k.L.Instruments.Scanners[part.Definition.Role];
        var sides = look.Sides;
        var turn = MathF.PI / sides;
        var head = h * look.HeadRadius;
        var foot = deck + .15f * h;
        var g = k.Space;
        Span<Vector2> rim = stackalloc Vector2[sides];
        Polygon(rim, Vector2.Zero, .82f * h, turn);
        g.Loft(rim, deck, rim, foot, Vector2.Zero, k.Dark, 1);
        if (look.Shape == ScannerLook.Dish)
        {
            BuildDish(ref g, look, rim, foot, h, head, top, top, sides, turn, k.Alt, k.Hull, k.TankBand, k.Dark);
            k.Pipe(z * (.69f * top), z * (.97f * top), .054f * h, k.Lamp, 8, true);
        }
        else if (look.Shape == ScannerLook.Dome)
        {
            BuildDome(ref g, look, rim, foot, head, top, top, sides, turn, k.Hull, k.Alt, k.Glass);
            k.Pipe(z * (.69f * top), z * (.76f * top), .23f * h, k.ThroatHot, 12, true);
            k.Pipe(z * (.61f * top), z * (.66f * top), .772f * h, k.Window, 16, true);
        }
        else
        {
            // Separate circles of receivers, taller on the inner ring. Leave daylight between them.
            g.Cap(rim, Vector2.Zero, foot, 1, k.Alt);
            Span<Vector2> outer = stackalloc Vector2[sides];
            Span<Vector2> inner = stackalloc Vector2[sides];
            for (int ring = 0; ring < look.Rings; ring++)
            {
                var radius = head * (.77f - .35f * ring);
                var height = float.Lerp(foot, top, ring == 0 ? .48f : .78f);
                var count = ring == 0 ? look.Spikes : look.Spikes / 2;
                Polygon(outer, Vector2.Zero, radius + .084f * h, turn);
                Polygon(inner, Vector2.Zero, radius - .084f * h, turn);
                var end = height - .1f * h;
                g.Loft(outer, end, outer, height, Vector2.Zero, k.Hull, 1);
                g.Loft(inner, end, inner, height, Vector2.Zero, k.Frame, -1);
                g.Annulus(outer, inner, Vector2.Zero, end, -1, k.Frame);
                g.Annulus(outer, inner, Vector2.Zero, height, 1, k.Hull);
                for (int i = 0; i < count; i++)
                {
                    float a = (i + .5f) * MathF.Tau / count;
                    var at = new Vector3(MathF.Cos(a), MathF.Sin(a), 0) * radius;
                    k.Pipe(at + z * foot, at + z * (height + .09f * h), .078f * h, k.Accent, 6, true);
                    k.Pipe(at + z * (height + .08f * h), at + z * (height + .17f * h), .057f * h, k.Lamp, 6, true);
                }
            }
            k.Pipe(z * foot, z * (top - .18f * h), .14f * h, k.Frame, 8, true);
            k.Pipe(z * (top - .2f * h), z * top, .12f * h, k.ThroatHot, 8, true);
        }
    }
}
