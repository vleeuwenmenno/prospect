using System.Numerics;
using Prospect.Game.World;

namespace Prospect.Client.Render;

internal static partial class PropulsionModels
{
    // A closed floor and two armoured side walls between solid end flanges. The only way in is +Y.
    private static void BuildHold(ShipKit k, in ResolvedPart part)
    {
        var h = k.H;
        var length = Reach(part, out _);
        var f = k.L.Flange * h;
        var rack = part.Definition.Role == "cargoRack";
        var drone = part.Definition.Role == "droneBay";
        var steps = rack ? part.Steps : 2;
        var pitch = (length - 2 * f) / steps;
        Couplers(k, length, true);
        // Close the corners where the square walls extend beyond the flange chamfers.
        Case(k, 0, 0, .95f * h, .965f * h, f, f + .04f * h, k.FrameDark, .055f * h);
        Case(k, 0, 0, .95f * h, .965f * h, length - f - .04f * h, length - f, k.FrameDark, .055f * h);
        Case(k, 0, -.88f * h, .89f * h, .081f * h, f, length - f, k.Dark, .046f * h, false);
        for (int s = -1; s <= 1; s += 2)
        {
            var x = s * h;
            var normal = s * Vector3.UnitX;
            Case(k, .863f * x, 0, .084f * h, .90f * h, f, length - f, k.Alt, .04f * h, false);
            Case(k, .86f * x, .912f * h, .1f * h, .07f * h, f, length - f, k.Frame, .023f * h, false);
            Case(k, .876f * x, -.787f * h, .112f * h, .062f * h, f, length - f, k.TankBand, .03f * h, false);
            for (int i = 0; i < steps; i++)
            {
                var z = f + (i + .5f) * pitch;
                var mid = new Vector3(.947f * x, -.09f * h, z);
                Cover(k, mid, .49f * h * Vector3.UnitY, .445f * pitch * Vector3.UnitZ, normal, drone ? k.Alt : k.Hull);
                Case(k, .987f * x, -.09f * h, .023f * h, .56f * h, z - .078f * pitch, z + .078f * pitch, k.Frame, .015f * h);
                Case(k, .957f * x, .656f * h, .044f * h, .1f * h, z - .32f * pitch, z + .32f * pitch, k.Accent, .03f * h);
                Case(k, .774f * x, .71f * h, .016f * h, .037f * h, z - .36f * pitch, z + .36f * pitch, k.Lamp, .01f * h);
                var a = new Vector3(.86f * x, .982f * h, z);
                var u = .064f * h * Vector3.UnitX;
                var v = .44f * pitch * Vector3.UnitZ;
                k.Stripes(a - u - v, a - u + v, a + u + v, a + u - v, Vector3.UnitY, .002f * h, 7);
            }
            if (rack)
            {
                // Skids and paired orange locking dogs, all outside the rectangular load.
                Case(k, .57f * x, -.794f * h, .075f * h, .037f * h, f, length - f, k.Accent, .019f * h, false);
                for (int j = 0; j < steps; j++)
                {
                    var z = f + (j + .5f) * pitch;
                    Case(k, .779f * x, 0, .022f * h, .51f * h, z - .072f * pitch, z + .072f * pitch, k.TankBand, .018f * h);
                }
            }
        }
        if (rack)
        {
            for (int i = 0; i < steps * k.L.RackRollers; i++)
            {
                var at = new Vector3(0, -.815f * h, f + (i + .5f) * pitch / k.L.RackRollers);
                k.Pipe(at - .52f * h * Vector3.UnitX, at + .52f * h * Vector3.UnitX, .052f * h, k.Frame, 8, true);
            }
        }
        else if (drone) LandingDeck(k);
        else Intake(k);
    }

    private static void LandingDeck(ShipKit k)
    {
        var h = k.H;
        var centre = new Vector3(0, -.799f, 1) * h;
        var up = h * Vector3.UnitY;
        k.Pipe(centre, centre + .252f * up, .739f * h, k.Alt, 16, true);
        k.Pipe(centre + .25f * up, centre + .27f * up, .67f * h, k.Lamp, 16, true);
        k.Pipe(centre + .26f * up, centre + .28f * up, .625f * h, k.Dark, 16, true);
        Case(k, 0, -.51f * h, .23f * h, .015f * h, .944f * h, 1.056f * h, k.Hull);
        for (int s = -1; s <= 1; s += 2)
        {
            Case(k, .22f * s * h, -.51f * h, .061f * h, .015f * h, .64f * h, 1.36f * h, k.Hull);
            // Retracted split shutter, with the guide lights running up each jamb.
            var z = h + .811f * s * h;
            Case(k, 0, .79f * h, .78f * h, .14f * h, z - .097f * h, z + .097f * h, k.Hull, .08f * h);
            for (int i = -2; i <= 2; i++)
                Case(k, .245f * i * h, .926f * h, .086f * h, .033f * h, z - .039f * h, z + .039f * h, k.ThroatHot);
            for (int t = -1; t <= 1; t += 2)
            {
                var p = new Vector3(.684f * t, 0, 1 + .686f * s) * h;
                k.Bar(p - .79f * up, p + .84f * up, Vector3.UnitZ, .065f * h, .064f * h, k.Accent);
                k.Bar(.983f * p - .5f * up, .983f * p + .66f * up, Vector3.UnitZ, .079f * h, .045f * h, k.Lamp);
            }
        }
    }

    private static void Intake(ShipKit k)
    {
        var h = k.H;
        var amber = Glow(k.L.IntakeLight, 1);
        // Four sloping wear plates converge on the square throat above the breaker rolls.
        for (int i = 0; i < 4; i++)
        {
            var n = i switch { 0 => Vector3.UnitX, 1 => Vector3.UnitZ, 2 => -Vector3.UnitX, _ => -Vector3.UnitZ };
            var t = Vector3.Cross(n, Vector3.UnitY);
            var lip = (Vector3.UnitZ + .765f * n + .91f * Vector3.UnitY) * h;
            var jaw = (Vector3.UnitZ + .55f * n + .06f * Vector3.UnitY) * h;
            var normal = Vector3.Normalize(.215f * Vector3.UnitY - .85f * n);
            k.Plate(lip - .765f * h * t, lip + .765f * h * t, jaw + .55f * h * t, jaw - .55f * h * t,
                normal, .022f * h, .02f * h, k.TankBand, k.Frame);
            k.Bar(jaw - .52f * h * t, jaw + .52f * h * t, Vector3.UnitY, .034f * h, .045f * h, amber);
            for (int j = -2; j <= 2; j++)
            {
                var p = Vector3.Lerp(jaw, lip, .22f) + .18f * j * h * t;
                k.Bar(p, p + .66f * (lip - jaw), normal, .037f * h, .046f * h, k.FrameDark);
            }
        }
        for (int i = -2; i <= 2; i++)
        {
            var p = new Vector3(0, -.66f, 1 + .28f * i) * h;
            k.Pipe(p - .78f * h * Vector3.UnitX, p + .78f * h * Vector3.UnitX, .132f * h, k.FrameDark, 8, true);
            for (int j = -2; j <= 2; j++)
            {
                var at = p + .25f * j * h * Vector3.UnitX;
                k.Pipe(at - .046f * h * Vector3.UnitX, at + .046f * h * Vector3.UnitX, .15f * h, k.Frame, 8, true);
            }
        }
    }

    // Sealed, ribbed ore bin with an inspection cover and lifting lugs on each section.
    private static void BuildOreVault(ShipKit k, in ResolvedPart part)
    {
        var h = k.H;
        var length = Reach(part, out _);
        var f = k.L.Flange * h;
        var pitch = (length - 2 * f) / part.Steps;
        Couplers(k, length, false);
        Case(k, 0, 0, k.Body, k.Body, f, length - f, k.Alt, k.Cut(k.Body), false);
        for (int j = 0; j < part.Steps; j++)
        {
            float z = f + (j + .5f) * pitch;
            k.Rib(.93f * h, z - .46f * pitch, z - .36f * pitch, k.TankBand);
            for (int s = -1; s <= 1; s += 2)
            {
                var p = new Vector3(k.Body * s, 0, z);
                Cover(k, p, .505f * h * Vector3.UnitY, .31f * pitch * Vector3.UnitZ, s * Vector3.UnitX, k.Hull);
                for (int i = -2; i <= 2; i++)
                    Case(k, .933f * h * s, .17f * i * h, .034f * h, .04f * h, z - .22f * pitch, z + .22f * pitch, k.FrameDark, .02f * h);
                Case(k, .48f * s * h, .932f * h, .077f * h, .09f * h, z - .19f * pitch, z + .19f * pitch, k.Accent, .03f * h);
            }
            Case(k, 0, .91f * h, .35f * h, .054f * h, z - .28f * pitch, z + .28f * pitch, k.Dark, .035f * h);
            Case(k, 0, .968f * h, .308f * h, .022f * h, z - .239f * pitch, z + .239f * pitch, k.Hull, .015f * h);
            Case(k, 0, .993f * h, .185f * h, .009f * h, z - .057f * pitch, z + .057f * pitch, k.Lamp);
        }
    }
}
