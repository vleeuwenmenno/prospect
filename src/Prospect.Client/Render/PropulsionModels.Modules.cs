using System.Numerics;

namespace Prospect.Client.Render;

// Local +Z points out of the socket. The machinery is the same on a surface and in a bay:
// the well hides the radiator, coolant lines and lifting shoes when the module is seated.
internal static partial class PropulsionModels
{
    private static void ModuleCradle(ShipKit k)
    {
        var h = k.H;
        Case(k, 0, 0, .415f * h, .56f * h, 0, .22f * h, k.Dark, .09f * h);
        for (int side = -1; side <= 1; side += 2)
        {
            var x = side * h;
            Case(k, .49f * x, 0, .075f * h, .656f * h, .024f * h, .18f * h, k.Alt, .04f * h);
            k.Pipe(new(.552f * x, -.5f * h, .145f * h), new(.552f * x, .5f * h, .145f * h), .035f * h, k.TankBand);
            for (int end = -1; end <= 1; end += 2)
                Case(k, .475f * x, .51f * end * h, .121f * h, .083f * h, .012f * h, .253f * h, k.Accent, .033f * h);
            // Black-and-orange lift markings on the shoulders.
            var lip = h * new Vector3(.475f * side, 0, .255f);
            var dx = .098f * h * Vector3.UnitX;
            var dy = .045f * h * Vector3.UnitY;
            for (int end = -1; end <= 1; end += 2)
            {
                var at = lip + .51f * end * h * Vector3.UnitY;
                k.Stripes(at - dx - dy, at + dx - dy, at + dx + dy, at - dx + dy, Vector3.UnitZ, 0, 5);
            }
            for (int fin = -3; fin <= 3; fin++)
                Case(k, .096f * fin * h, .592f * x, .024f * h, .08f * h, .045f * h, .196f * h, k.Frame);
        }
        Case(k, 0, 0, .514f * h, .58f * h, .199f * h, .263f * h, k.FrameDark, .135f * h);
    }

    // A containment column under a stepped pressure cap. Vertical fins leave the hot core visible.
    private static void BuildReactor(ShipKit k)
    {
        ModuleCradle(k);
        var h = k.H;
        var z = Vector3.UnitZ * h;
        k.Pipe(.255f * z, .36f * z, .49f * h, k.Alt, 16, true);
        k.Pipe(.35f * z, 1.01f * z, .33f * h, k.Throat, 16);
        for (int i = 0; i < k.L.ReactorFins; i++)
        {
            var angle = MathF.Tau * i / k.L.ReactorFins;
            var n = h * new Vector3(MathF.Cos(angle), MathF.Sin(angle), 0);
            var rail = .405f * n;
            k.Bar(rail + .32f * z, rail + 1.025f * z, n, .084f * h, .104f * h, k.Alt);
            k.Bar(.51f * n + .405f * z, .51f * n + .94f * z, n, .059f * h, .044f * h, k.Hull);
            k.Bolt(.553f * n + .908f * z, n / h, .026f * h, k.FrameDark);
            k.Pipe(.541f * n + .46f * z, .541f * n + .883f * z, .031f * h, k.TankBand, 6, true);
        }
        k.Pipe(.977f * z, 1.049f * z, .532f * h, k.Accent, 16, true);
        k.Pipe(1.044f * z, 1.124f * z, .47f * h, k.Hull, 16, true);
        k.Pipe(1.11f * z, 1.167f * z, .376f * h, k.Dark, 16, true);
        k.Pipe(1.16f * z, 1.19f * z, .277f * h, k.Lamp, 16, true);
        k.Pipe(1.18f * z, 1.211f * z, .182f * h, k.Dark, 12, true);
        // Three warning sectors on the access hatch, visible even from directly above the bay.
        for (int i = 0; i < 3; i++)
        {
            var angle = MathF.Tau * i / 3;
            var a = new Vector3(MathF.Cos(angle), MathF.Sin(angle), 0);
            var b = new Vector3(MathF.Cos(angle + MathF.PI / 3), MathF.Sin(angle + MathF.PI / 3), 0);
            var cap = 1.216f * z;
            k.Face(cap + .06f * h * a, cap + .16f * h * a, cap + .16f * h * b, cap + .06f * h * b, z, k.TankBand);
        }
        k.Bolt(1.19f * z, Vector3.UnitZ, .041f * h, k.TankBand);
    }

    // Replaceable prismatic cells, two common bus bars and a charge gauge on each end.
    private static void BuildBattery(ShipKit k)
    {
        ModuleCradle(k);
        var h = k.H;
        var count = k.L.BatteryCells;
        var pitch = 1.12f * h / count;
        for (int i = 0; i < count; i++)
        {
            var x = (i - .5f * (count - 1)) * pitch;
            Case(k, x, 0, .47f * pitch, .551f * h, .24f * h, .975f * h, k.Alt, .045f * h);
            Case(k, x, 0, .46f * pitch, .568f * h, .889f * h, 1.01f * h, k.Hull, .064f * h);
            for (int side = -1; side <= 1; side += 2)
            {
                var y = side * h;
                Case(k, x, .32f * y, .285f * pitch, .106f * h, 1.003f * h, 1.069f * h, k.Dark, .036f * h);
                k.Bolt(new(x, .32f * y, 1.09f * h), Vector3.UnitZ, .041f * h, k.Frame);
                Case(k, x, .56f * y, .32f * pitch, .017f * h, .34f * h, .838f * h, k.Dark);
                for (int bar = 0; bar < 4; bar++)
                    Case(k, x, .578f * y, .237f * pitch, .008f * h, (.391f + bar * .107f) * h, (.456f + bar * .107f) * h, bar < 3 ? k.Lamp : k.Frame);
            }
        }
        for (int side = -1; side <= 1; side += 2)
        {
            // Polarity marks and a recessed side panel with cooling slots.
            var x = side * (.56f * h - .5f * pitch);
            var edge = .56f * h - .03f * pitch;
            var at = new Vector3(side * edge, 0, .594f * h);
            Cover(k, at, Vector3.UnitY * (.399f * h), Vector3.UnitZ * (.211f * h), side * Vector3.UnitX, k.FrameDark);
            for (int slot = -3; slot <= 3; slot++)
                Case(k, side * (edge + k.Lift), .092f * slot * h, .004f * h, .026f * h, .457f * h, .726f * h, k.Dark);
            Case(k, x, 0, .078f * h, .024f * h, 1.007f * h, 1.024f * h, side < 0 ? k.Accent : k.Dark);
            Case(k, 0, .32f * side * h, .51f * h, .064f * h, 1.048f * h, 1.095f * h, side < 0 ? k.Accent : k.FrameDark);
        }
        Case(k, -.56f * h + .5f * pitch, 0, .024f * h, .078f * h, 1.007f * h, 1.024f * h, k.Accent);
    }

    // A hollow rim about the Y axle, with independently painted running surface, bore and cheeks.
    private static void ModuleRim(ShipKit k, float centre, float half, float outer, float inner, int sides, float tread, float bore, float cheek)
    {
        var h = k.H;
        var g = new Geometry(k.V, k.I, new Frame(new(0, centre * h, .74f * h), Vector3.UnitY, Vector3.UnitX, -Vector3.UnitZ, half * h));
        Span<Vector2> a = stackalloc Vector2[sides];
        Span<Vector2> b = stackalloc Vector2[sides];
        Polygon(a, Vector2.Zero, outer * h, MathF.PI / sides);
        Polygon(b, Vector2.Zero, inner * h, MathF.PI / sides);
        var end = 2 * half * h;
        g.Loft(a, 0, a, end, Vector2.Zero, tread, 1);
        g.Loft(b, 0, b, end, Vector2.Zero, bore, -1);
        g.Annulus(a, b, Vector2.Zero, 0, -1, cheek);
        g.Annulus(a, b, Vector2.Zero, end, 1, cheek);
    }

    // A heavy flywheel in a fork. Leave daylight through the spokes on both sides of the bearing.
    private static void BuildGyro(ShipKit k)
    {
        ModuleCradle(k);
        var h = k.H;
        var hub = Vector3.UnitZ * (.74f * h);
        var y = Vector3.UnitY * h;
        ModuleRim(k, 0, .19f, .468f, .351f, 24, k.Alt, k.Frame, k.TankBand);
        ModuleRim(k, 0, .067f, .474f, .464f, 24, k.Hull, k.Frame, k.Frame);
        for (int i = 0; i < k.L.WheelSpokes; i++)
        {
            var angle = MathF.Tau * i / k.L.WheelSpokes;
            var n = new Vector3(MathF.Cos(angle), 0, MathF.Sin(angle));
            for (int side = -1; side <= 1; side += 2)
                k.Bolt(hub + n * (.407f * h) + .19f * side * y, side * Vector3.UnitY, .032f * h, k.FrameDark);
            k.Bar(hub, hub + n * (.39f * h), y, .043f * h, .147f * h, k.Hull, false);
        }
        k.Pipe(hub - .582f * y, hub + .582f * y, .124f * h, k.FrameDark, 12, true);
        for (int side = -1; side <= 1; side += 2)
        {
            var p = .454f * side * y;
            for (int leg = -1; leg <= 1; leg += 2)
                k.Bar(p + h * new Vector3(.323f * leg, 0, .243f), hub + p, y, .067f * h, .073f * h, k.Alt);
            k.Pipe(hub + .35f * side * y, hub + .547f * side * y, .184f * h, k.Accent, 12, true);
            k.Bolt(hub + .58f * side * y, side * Vector3.UnitY, .072f * h, k.Lamp);
        }
    }

    // Segmented concave reflector around a bright feed on a mast.
    private static void BuildShieldEmitter(ShipKit k)
    {
        ModuleCradle(k);
        var h = k.H;
        var z = Vector3.UnitZ * h;
        k.Pipe(.246f * z, .408f * z, .385f * h, k.Alt, 12, true);
        k.Pipe(.402f * z, .645f * z, .224f * h, k.Frame, 12, true);
        k.Pipe(.485f * z, .556f * z, .287f * h, k.TankBand, 12, true);
        for (int side = -1; side <= 1; side += 2)
        {
            var x = h * side * Vector3.UnitX;
            k.Bar(.47f * x + .25f * z, .185f * x + .58f * z, Vector3.UnitY, .053f * h, .079f * h, k.Alt);
            k.Pipe(.414f * x + .252f * z, .195f * x + .515f * z, .033f * h, k.TankBand, 8, true);
        }
        var step = MathF.Tau / k.L.ShieldPetals;
        for (int i = 0; i < k.L.ShieldPetals; i++)
        {
            var turn = i * step;
            Vector3 Ray(float a) => h * new Vector3(MathF.Cos(a), MathF.Sin(a), 0);
            var a = Ray(turn - .472f * step);
            var b = Ray(turn + .472f * step);
            var n = Ray(turn);
            var root = .623f * z;
            var tip = .933f * z;
            var l = .14f * a + root;
            var r = .14f * b + root;
            var u = .598f * b + tip;
            var v = .598f * a + tip;
            var back = .086f * z;
            k.Face(l, r, u, v, z, k.Alt);
            var left = Vector3.Lerp(l, r, .055f);
            var right = Vector3.Lerp(l, r, .945f);
            var farLeft = Vector3.Lerp(v, u, .055f);
            var farRight = Vector3.Lerp(v, u, .945f);
            var normal = Vector3.Normalize(Vector3.Cross(r - l, u - r));
            if (normal.Z < 0) normal = -normal;
            k.Plate(Vector3.Lerp(left, farLeft, .22f), Vector3.Lerp(right, farRight, .22f),
                Vector3.Lerp(right, farRight, .88f), Vector3.Lerp(left, farLeft, .88f), normal, .022f * h, .012f * h, k.Hull, k.Frame);
            k.Plate(Vector3.Lerp(left, farLeft, .12f), Vector3.Lerp(right, farRight, .12f),
                Vector3.Lerp(right, farRight, .18f), Vector3.Lerp(left, farLeft, .18f), normal, .008f * h, 0, k.Lamp);
            k.Face(l - back, r - back, u - back, v - back, -z, k.Alt);
            k.Face(u, v, v - back, u - back, n, k.Throat);
            k.Face(l, v, v - back, l - back, a - b, k.Frame);
            k.Face(r, u, u - back, r - back, b - a, k.Frame);
            k.Bar(.164f * n + .541f * z, .52f * n + .817f * z, z, .036f * h, .042f * h, k.Accent);
        }
        k.Pipe(.622f * z, .748f * z, .197f * h, k.Dark, 12, true);
        k.Pipe(.741f * z, 1.12f * z, .061f * h, k.Frame, 8);
        k.Pipe(1.023f * z, 1.091f * z, .141f * h, k.Accent, 8, true);
        k.Pipe(1.087f * z, 1.186f * z, .108f * h, k.Lamp, 8, true);
    }

    // A linear array of field coils with an unobstructed luminous bore and two long power rails.
    private static void BuildFtlDrive(ShipKit k)
    {
        ModuleCradle(k);
        var h = k.H;
        var pitch = 1.24f / k.L.DriveCoils;
        for (int i = 0; i < k.L.DriveCoils; i++)
        {
            var centre = pitch * (i - .5f * (k.L.DriveCoils - 1));
            ModuleRim(k, centre, .302f * pitch, .493f, .322f, 8, k.Alt, k.Throat, k.Hull);
            ModuleRim(k, centre, .136f * pitch, .5f, .487f, 8, k.Accent, k.Frame, k.Frame);
        }
        for (int side = -1; side <= 1; side += 2)
        {
            var x = side * h;
            Case(k, .496f * x, 0, .096f * h, .622f * h, .554f * h, .841f * h, k.FrameDark, .043f * h);
            for (int end = -1; end <= 1; end += 2)
            {
                var at = new Vector3(.498f * x, .622f * end * h, .714f * h);
                k.Bolt(at, end * Vector3.UnitY, .048f * h, k.TankBand);
                k.Bolt(at + .033f * end * h * Vector3.UnitY, end * Vector3.UnitY, .023f * h, k.Dark);
            }
            Case(k, .583f * x, 0, .015f * h, .54f * h, .651f * h, .731f * h, k.Lamp);
            k.Bar(new(.318f * x, -.602f * h, .271f * h), new(.318f * x, .602f * h, .271f * h), Vector3.UnitZ, .092f * h, .112f * h, k.Alt);
        }
    }
}
