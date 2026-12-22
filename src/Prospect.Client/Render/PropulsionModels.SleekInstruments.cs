using System.Numerics;
using Prospect.Game.World;

namespace Prospect.Client.Render;

internal static partial class PropulsionModels
{
    // The socket modules and surface instruments share a dark foot and an inset head. Vary the
    // shoulders, aperture and light pattern so their functions read even in a crowded open bay.
    private static void SleekInstrument(in Sleek s, in ResolvedPart part)
    {
        var k = s.K;
        var box = part.Box(0);
        var x = box.Max.X / 1000f;
        var y = box.Max.Y / 1000f;
        var top = box.Max.Z / 1000f;
        var role = part.Definition.Role;
        var (waist, head, aperture, light) = role switch
        {
            "reactor" => (.86f, .7f, .54f, s.Accent),
            "battery" => (.99f, .92f, .24f, s.Strip),
            "shield" => (.98f, .56f, .68f, s.Strip),
            "gyro" => (.72f, .94f, .7f, s.Trim),
            "ftl" => (.92f, .74f, .48f, s.Drive),
            "tractorBeam" => (.62f, .89f, .74f, s.Strip),
            "miningLaser" => (.88f, .44f, .63f, s.Accent),
            "sensorMast" => (.24f, .41f, .56f, s.Strip),
            "gasScanner" => (.97f, .58f, .75f, s.Drive),
            "asteroidScanner" => (.79f, .92f, .62f, s.Accent),
            "asteroidLocator" => (.56f, .98f, .78f, s.Strip),
            _ => (.72f, .86f, .6f, s.Drive)
        };
        Section Ring(float height, float scale, bool seam = false) =>
            new(height * top, scale * x, -scale * y, scale * y, scale * .48f * x, seam);
        Span<Section> rings = [
            Ring(0, 1), Ring(.1f, 1), Ring(.28f, waist, true), Ring(.66f, waist, true),
            Ring(.92f, head), Ring(1, head)];
        float H = s.Hull, P = s.Panel, T = s.Trim, G = s.Glass;
        SleekHull(s, rings, [
            T, T, T, T, T, T, T, T,
            P, H, P, H, P, H, P, H,
            H, P, H, H, H, P, H, H,
            P, H, P, H, P, H, P, H,
            T, G, T, G, T, G, T, G]);

        var g = k.Space;
        Span<Vector2> outer = stackalloc Vector2[8];
        Span<Vector2> bore = stackalloc Vector2[8];
        Span<Vector2> lens = stackalloc Vector2[8];
        rings[0].Outline(outer);
        g.Cap(outer, Vector2.Zero, 0, -1, T);
        rings[^1].Outline(outer);
        Ring(1, head * aperture).Outline(bore);
        Ring(1, head * aperture * .78f).Outline(lens);
        var floor = .95f * top;
        g.Annulus(outer, bore, Vector2.Zero, top, 1, P);
        g.Loft(bore, floor, bore, top, Vector2.Zero, s.Seam, -1);
        g.Annulus(bore, lens, Vector2.Zero, floor, 1, light);
        g.Cap(lens, Vector2.Zero, floor, 1, role == "miningLaser" ? k.ThroatHot : G);

        var bars = role switch { "battery" => 4, "ftl" or "advancedLocator" => 2, _ => 1 };
        for (int side = -1; side <= 1; side += 2)
            for (int i = 0; i < bars; i++)
            {
                var at = new Vector3((i - .5f * (bars - 1)) * .22f * waist * x, side * .998f * waist * y, 0);
                k.Bar(at + Vector3.UnitZ * (.35f * top), at + Vector3.UnitZ * (.59f * top),
                    side * Vector3.UnitY, .045f * waist * x, .008f * x, role == "gyro" ? s.Strip : light);
            }
    }
}
