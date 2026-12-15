using System.Numerics;
using System.Runtime.CompilerServices;
using Brutal.Numerics;
using Prospect.Client.Render;
using Prospect.Game.World;

namespace Prospect.Client.World;

/// <summary>
/// The faces of the sky's cube map, in world axes, as Vulkan lays a cube map out: a direction sampled from the map
/// in a shader reads the texel this names. Faces in order: +X, -X, +Y, -Y, +Z, -Z.
/// </summary>
internal static class SkyCube
{
    public const int Faces = 6;

    /// <summary>
    /// The direction, not of unit length, through a point of a face; <paramref name="s"/> runs -1 to 1 along the
    /// face's columns, <paramref name="t"/> along its rows.
    /// </summary>
    public static Vector3 Direction(int face, float s, float t) => face switch
    {
        0 => new Vector3(1, -t, -s),
        1 => new Vector3(-1, -t, s),
        2 => new Vector3(s, 1, t),
        3 => new Vector3(s, -1, -t),
        4 => new Vector3(s, -t, 1),
        _ => new Vector3(-s, -t, -1),
    };

    /// <summary>The face a direction falls on, and where on it: <c>s</c> and <c>t</c> as <see cref="Direction"/> takes them.</summary>
    public static (int Face, float S, float T) Locate(Vector3 direction)
    {
        var (ax, ay, az) = (MathF.Abs(direction.X), MathF.Abs(direction.Y), MathF.Abs(direction.Z));
        if (ax >= ay && ax >= az)
            return direction.X > 0 ? (0, -direction.Z / ax, -direction.Y / ax) : (1, direction.Z / ax, -direction.Y / ax);
        if (ay >= az)
            return direction.Y > 0 ? (2, direction.X / ay, direction.Z / ay) : (3, direction.X / ay, -direction.Z / ay);
        return direction.Z > 0 ? (4, direction.X / az, -direction.Y / az) : (5, -direction.X / az, -direction.Y / az);
    }

    /// <summary>The texel of a face of <paramref name="size"/> texels a side that a direction falls in: face, column, row.</summary>
    public static (int Face, int Column, int Row) Texel(Vector3 direction, int size)
    {
        var (face, s, t) = Locate(direction);
        return (face, Math.Clamp((int)((s * 0.5f + 0.5f) * size), 0, size - 1), Math.Clamp((int)((t * 0.5f + 0.5f) * size), 0, size - 1));
    }
}

/// <summary>
/// The galaxy's matter in its plane, tabulated from <see cref="GalaxyShape.Density"/>, and how it thins away from
/// the plane, from <see cref="GalaxyShape.LayerFalloff(float)"/>: the shape the map shows and rock is placed by,
/// kept in tables because the sky reads it tens of millions of times for one bake. Beside the matter it keeps the
/// dust: the same matter in patches (<see cref="GalaxySkyBake.Patches"/>), so a line of sight reads both from one
/// place. Built on a worker; its arrays are made once.
/// </summary>
internal sealed class GalaxyDensityTable
{
    private const int FalloffSteps = 512;

    private readonly int _size;
    // Three values a cell: the matter, the dust, and how far from the plane the dust's layer lies there.
    private const int Values = 3;
    private readonly float[] _cells;
    private readonly float[] _falloff = new float[FalloffSteps + 2];
    // The falloff added up from the plane to each entry's height, in sectors.
    private readonly float[] _thick = new float[FalloffSteps + 2];
    private float _reach;
    private float _cellsPerSector;
    private float _falloffPerSector;
    private float _radius, _centerX, _centerY, _centerZ, _thickness, _winding, _slab, _patchSectors, _patchiness, _warpSectors, _warpScale;
    private int _arms;
    private ulong _seed;
    private bool _built;

    public GalaxyDensityTable(int size)
    {
        _size = size;
        _cells = new float[size * size * Values];
    }

    /// <summary>The height above or below the plane, in sectors, beyond which <see cref="Falloff"/> is taken as nothing.</summary>
    public float SlabHeight { get; private set; }

    /// <summary>The distance from the galaxy's axis, in sectors, beyond which there is no matter.</summary>
    public float Reach => _reach;

    /// <summary>Whether the table holds this shape and this dust, followed that many thicknesses from the plane.</summary>
    public bool Holds(GalaxyShape shape, ulong seed, SkyGalaxyLook look) =>
        _built && _radius == shape.Radius && _centerX == shape.Center.X && _centerY == shape.Center.Y && _centerZ == shape.Center.Z
        && _thickness == shape.Thickness && _winding == shape.Winding && _arms == shape.Arms && _slab == look.SlabThicknesses
        && _seed == seed && _patchSectors == look.Dust.PatchSectors && _patchiness == look.Dust.Patchiness
        && _warpSectors == look.Dust.WarpSectors && _warpScale == look.Dust.WarpScaleSectors;

    /// <summary>Rows of cells <see cref="BuildRows"/> fills between <see cref="Begin"/> and <see cref="Finish"/>.</summary>
    public int Rows => _size;

    /// <summary>Fills the tables for a shape and a seed's dust, unless they hold them already. Takes no memory.</summary>
    public void Build(GalaxyShape shape, ulong seed, SkyGalaxyLook look)
    {
        if (Holds(shape, seed, look))
            return;
        Begin(shape, seed, look);
        BuildRows(shape, seed, look, 0, _size);
        Finish(shape, seed, look);
    }

    /// <summary>
    /// Starts the tables for a shape and a seed's dust: from here they hold nothing until <see cref="Finish"/>.
    /// Every row is then filled with <see cref="BuildRows"/>, in any order and by any thread, a row by one of them.
    /// </summary>
    public void Begin(GalaxyShape shape, ulong seed, SkyGalaxyLook look)
    {
        _built = false;
        // GalaxyShape.Density is nothing beyond a radius and a quarter; one more cell keeps the table's rim at zero.
        _reach = shape.Radius * 1.25f;
        _cellsPerSector = (_size - 1) / Span;
    }

    private float Span => _reach * 2f * (1f + 2f / _size);

    /// <summary>Fills rows <paramref name="from"/> up to <paramref name="to"/> of the plane's cells. Takes no memory.</summary>
    // Compiled in full at once, like every loop of the sky a worker runs: a method the runtime first compiles
    // quickly is compiled again in the middle of its loop, on the worker running it, and that takes managed memory.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void BuildRows(GalaxyShape shape, ulong seed, SkyGalaxyLook look, int from, int to)
    {
        var span = Span;
        var dust = look.Dust;
        var patchScale = 1f / dust.PatchSectors;
        var warpScale = 1f / dust.WarpScaleSectors;
        for (var j = from; j < to; j++)
            for (var i = 0; i < _size; i++)
            {
                var x = i / _cellsPerSector - span * 0.5f;
                var z = j / _cellsPerSector - span * 0.5f;
                var density = shape.Density(shape.Center.X + x, shape.Center.Z + z);
                var at = (j * _size + i) * Values;
                _cells[at] = density;
                _cells[at + 1] = density > 0f ? density * (1f - dust.Patchiness + 2f * dust.Patchiness * GalaxySkyBake.Patches(seed, x * patchScale, z * patchScale)) : 0f;
                _cells[at + 2] = dust.WarpSectors * (GalaxySkyBake.Patches(seed ^ 0x3C6EF372FE94F82BUL, x * warpScale, z * warpScale) * 2f - 1f);
            }
    }

    /// <summary>Ends what <see cref="Begin"/> started, once every row is filled: the tables hold the shape from here.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void Finish(GalaxyShape shape, ulong seed, SkyGalaxyLook look)
    {
        var dust = look.Dust;
        SlabHeight = shape.Thickness * look.SlabThicknesses;
        _falloffPerSector = FalloffSteps / SlabHeight;
        for (var i = 0; i <= FalloffSteps; i++)
            _falloff[i] = shape.LayerFalloff(shape.Center.Y + i / _falloffPerSector);
        // The last entries bring the falloff to nothing at the slab's face, where a line of sight is cut off.
        _falloff[FalloffSteps] = 0f;
        _falloff[FalloffSteps + 1] = 0f;
        _thick[0] = 0f;
        for (var i = 1; i <= FalloffSteps + 1; i++)
            _thick[i] = _thick[i - 1] + (_falloff[i - 1] + _falloff[i]) * 0.5f / _falloffPerSector;

        (_radius, _centerX, _centerY, _centerZ) = (shape.Radius, shape.Center.X, shape.Center.Y, shape.Center.Z);
        (_thickness, _winding, _arms, _slab) = (shape.Thickness, shape.Winding, shape.Arms, look.SlabThicknesses);
        (_seed, _patchSectors, _patchiness) = (seed, dust.PatchSectors, dust.Patchiness);
        (_warpSectors, _warpScale) = (dust.WarpSectors, dust.WarpScaleSectors);
        _built = true;
    }

    /// <summary>
    /// The plane's matter, its dust, and the height in sectors of the middle of the dust's layer, at a point given in
    /// sectors from the galaxy's centre, between the table's entries. False, with all zero, outside the table.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Sample(float x, float z, out float density, out float dust, out float lift)
    {
        var half = (_size - 1) * 0.5f;
        var u = x * _cellsPerSector + half;
        var v = z * _cellsPerSector + half;
        if (!(u >= 0f && v >= 0f && u < _size - 1 && v < _size - 1))
        {
            density = dust = lift = 0f;
            return false;
        }

        var (i, j) = ((int)u, (int)v);
        var (fu, fv) = (u - i, v - j);
        var at = (j * _size + i) * Values;
        var up = at + _size * Values;
        var cells = _cells;
        var low = cells[at] + (cells[at + Values] - cells[at]) * fu;
        var high = cells[up] + (cells[up + Values] - cells[up]) * fu;
        density = low + (high - low) * fv;
        low = cells[at + 1] + (cells[at + Values + 1] - cells[at + 1]) * fu;
        high = cells[up + 1] + (cells[up + Values + 1] - cells[up + 1]) * fu;
        dust = low + (high - low) * fv;
        low = cells[at + 2] + (cells[at + Values + 2] - cells[at + 2]) * fu;
        high = cells[up + 2] + (cells[up + Values + 2] - cells[up + 2]) * fu;
        lift = low + (high - low) * fv;
        return true;
    }

    /// <summary>The plane's matter at a point given in sectors from the galaxy's centre.</summary>
    public float Density(float x, float z)
    {
        Sample(x, z, out var density, out _, out _);
        return density;
    }

    /// <summary>
    /// The disc's thinning averaged over a stretch of heights, signed, in sectors from the plane. A long step of a
    /// line of sight that lies near the plane crosses a thin layer within itself; the thinning at its middle alone
    /// would light or miss the layer by where the middle falls, in stripes along the horizon.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float Between(float from, float to)
    {
        var span = MathF.Abs(to - from);
        if (span < 1e-3f)
            return Falloff(MathF.Abs((from + to) * 0.5f));
        return MathF.Abs(Thick(to) - Thick(from)) / span;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private float Thick(float height)
    {
        var f = MathF.Abs(height) * _falloffPerSector;
        float sum;
        if (!(f < FalloffSteps))
            sum = _thick[FalloffSteps];
        else
        {
            var i = (int)f;
            sum = _thick[i] + (_thick[i + 1] - _thick[i]) * (f - i);
        }

        return height < 0f ? -sum : sum;
    }

    /// <summary>How the disc has thinned at a height in sectors from its plane, never negative.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float Falloff(float height)
    {
        var f = height * _falloffPerSector;
        if (!(f < FalloffSteps))
            return 0f;
        var i = (int)f;
        return _falloff[i] + (_falloff[i + 1] - _falloff[i]) * (f - i);
    }
}

/// <summary>
/// The far galaxy as light from every direction, seen from one point: the bake of the sky's cube map. A pure
/// function of the table (the galaxy's shape and its seed's dust), the point and the look; it takes no memory.
///
/// Along each line of sight the galaxy's matter glows and its dust, a thinner layer in the same plane, dims what is
/// behind it. So inside the disc the sky has a bright band with a dark lane along it, brightest toward the core;
/// above the disc the spiral lies below; at the rim the band is on one side only.
/// </summary>
internal static class GalaxySkyBake
{
    /// <summary>Half values a texel takes: red, green, blue and an unused fourth.</summary>
    public const int Channels = 4;

    /// <summary>
    /// How bright the sky is from <paramref name="camera"/>, as an eye adapts to it: the mean light of the brightest
    /// share of a fixed, even spread of directions (<see cref="SkyExposureLook"/>), never under its least. Inside the
    /// disc that is the band toward the core; above the disc it is the spiral's middle, far fainter, so the spiral is
    /// shown as brightly as the band is from inside. The directions never move, so the figure changes smoothly as the
    /// camera does. <paramref name="scratch"/> needs <see cref="SkyExposureLook.Samples"/> entries; takes no memory.
    /// </summary>
    public static float Reference(GalaxyDensityTable table, GalaxyShape shape, SkyGalaxyLook look, Double3 camera, Span<float> scratch)
    {
        ReferenceSamples(table, shape, look, camera, scratch, 0, look.Exposure.Samples);
        return ReferenceOf(look, scratch);
    }

    /// <summary>
    /// The light of directions <paramref name="from"/> up to <paramref name="to"/> of <see cref="Reference"/>'s
    /// spread, each into its own entry of <paramref name="scratch"/>: the spread is gathered in runs, in any order
    /// and by any thread, so that no worker is kept for all of it. Takes no memory.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ReferenceSamples(GalaxyDensityTable table, GalaxyShape shape, SkyGalaxyLook look, Double3 camera, Span<float> scratch, int from, int to)
    {
        var eye = new Vector3((float)(camera.X - shape.Center.X), (float)(camera.Y - shape.Center.Y), (float)(camera.Z - shape.Center.Z));
        var count = look.Exposure.Samples;
        // A Fibonacci sphere: each direction the same share of the sky as the next.
        var turn = MathF.PI * (3f - MathF.Sqrt(5f));
        for (var i = from; i < to; i++)
        {
            var y = 1f - (2f * i + 1f) / count;
            var r = MathF.Sqrt(MathF.Max(0f, 1f - y * y));
            var (sin, cos) = MathF.SinCos(turn * i);
            var (arm, core) = Gather(table, shape, look, eye, new Vector3(r * cos, y, r * sin));
            scratch[i] = arm + core;
        }
    }

    /// <summary>
    /// What <see cref="Reference"/> gives, from the light of every direction of its spread
    /// (<see cref="ReferenceSamples"/>); it sorts <paramref name="scratch"/>. Takes no memory.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static float ReferenceOf(SkyGalaxyLook look, Span<float> scratch)
    {
        var exposure = look.Exposure;
        var count = exposure.Samples;
        var lit = scratch[..count];
        lit.Sort();
        var brightest = Math.Max(1, (int)(count * exposure.BrightestShare));
        var sum = 0f;
        for (var i = count - brightest; i < count; i++)
            sum += lit[i];
        return MathF.Max(sum / brightest, exposure.Least);
    }

    /// <summary>
    /// Bakes one face of <paramref name="size"/> texels a side into <paramref name="texels"/>, row by row.
    /// <paramref name="camera"/> is the eye in sectors, in the galaxy's own coordinates (a position in metres divided
    /// by the sector size); <paramref name="reference"/> is what <see cref="Reference"/> gives for it.
    /// </summary>
    public static void Face(GalaxyDensityTable table, GalaxyShape shape, SkyGalaxyLook look, Double3 camera, float reference, int face, int size, Span<Half> texels)
    {
        for (var row = 0; row < size; row++)
            Strip(table, shape, look, camera, reference, face, size, row, 0, size, texels);
    }

    /// <summary>The brightest a texel's channel is written: the largest finite half float.</summary>
    private const float Brightest = 65504f;

    /// <summary>
    /// Bakes the texels of columns <paramref name="from"/> up to <paramref name="to"/> of one row of a face into
    /// <paramref name="texels"/>, the whole face's memory. A texel is a pure function of where it is, so the strips
    /// of a bake are made in any order and by any thread, a strip by one of them: a bake is cut into strips so that
    /// the worker making it can be given back between them (<see cref="SkyDome"/>).
    /// </summary>
    // Compiled in full the first time: the first bake runs while the game starts, and code the runtime has not yet
    // seen run often is several times slower.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void Strip(GalaxyDensityTable table, GalaxyShape shape, SkyGalaxyLook look, Double3 camera, float reference, int face, int size, int row, int from, int to, Span<Half> texels)
    {
        var eye = new Vector3((float)(camera.X - shape.Center.X), (float)(camera.Y - shape.Center.Y), (float)(camera.Z - shape.Center.Z));
        var arm = new Vector3(look.ArmColor[0], look.ArmColor[1], look.ArmColor[2]);
        var core = new Vector3(look.CoreColor[0], look.CoreColor[1], look.CoreColor[2]);
        var exposure = look.Exposure;
        var black = exposure.Black * reference;
        var perLog = 1f / MathF.Log(exposure.White / exposure.Black);
        var t = (row + 0.5f) / size * 2f - 1f;
        for (var column = from; column < to; column++)
        {
            var s = (column + 0.5f) / size * 2f - 1f;
            var direction = Vector3.Normalize(SkyCube.Direction(face, s, t));
            var (armLight, coreLight) = Gather(table, shape, look, eye, direction);
            var color = Vector3.Zero;
            var gathered = armLight + coreLight;
            if (gathered > black)
            {
                // Along the plane a line of sight gathers hundreds of sectors of matter, straight through the
                // disc about ten, and away from the band next to nothing. Shown by doublings of light over a
                // black floor set by how bright this sky is, the band reads from inside with dark sky beside it,
                // and the spiral reads from above with dark between its arms. The colour is kept.
                var share = MathF.Min(1f, MathF.Log(gathered / black) * perLog);
                var scale = look.Brightness * MathF.Pow(share, exposure.Curve) / gathered;
                // Never more than a half float holds, and never a figure that is not one: either would be a white
                // or a black hole in the sky for as long as the bake shows.
                color = Vector3.Clamp((arm * armLight + core * coreLight) * scale, Vector3.Zero, new Vector3(Brightest));
                if (float.IsNaN(color.X + color.Y + color.Z))
                    color = Vector3.Zero;
            }

            var at = (row * size + column) * Channels;
            texels[at] = (Half)color.X;
            texels[at + 1] = (Half)color.Y;
            texels[at + 2] = (Half)color.Z;
            texels[at + 3] = (Half)1f;
        }
    }

    /// <summary>
    /// The light one line of sight gathers, as the disc's part and the core's part, before colour. The line is cut
    /// to where the galaxy has matter (a slab about its plane inside a cylinder about its axis) and walked in steps
    /// that grow with distance: fine where the eye is, coarse far off where a step is small on the sky.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static (float Arm, float Core) Gather(GalaxyDensityTable table, GalaxyShape shape, SkyGalaxyLook look, Vector3 eye, Vector3 direction)
    {
        var from = 0f;
        var to = float.MaxValue;
        var height = table.SlabHeight;
        if (MathF.Abs(direction.Y) > 1e-6f)
        {
            var a = (-height - eye.Y) / direction.Y;
            var b = (height - eye.Y) / direction.Y;
            from = MathF.Max(from, MathF.Min(a, b));
            to = MathF.Min(to, MathF.Max(a, b));
        }
        else if (MathF.Abs(eye.Y) >= height)
            return default;

        var flat = direction.X * direction.X + direction.Z * direction.Z;
        var out2 = eye.X * eye.X + eye.Z * eye.Z - table.Reach * table.Reach;
        if (flat > 1e-12f)
        {
            var along = eye.X * direction.X + eye.Z * direction.Z;
            var inside = along * along - flat * out2;
            if (inside <= 0f)
                return default;
            var root = MathF.Sqrt(inside);
            from = MathF.Max(from, (-along - root) / flat);
            to = MathF.Min(to, (-along + root) / flat);
        }
        else if (out2 >= 0f)
            return default;

        if (!(to > from))
            return default;

        var dust = look.Dust;
        var dustHeight = 1f / dust.Thickness;
        var coreRadius = look.CoreRadius * shape.Radius;
        var coreRadius2 = coreRadius * coreRadius;
        var length = to - from;
        var step = look.FirstStepSectors;
        var done = 0f;
        var clear = 1f;
        var arm = 0f;
        var core = 0f;
        for (var i = 0; i < look.MaxSteps && done < length; i++)
        {
            // The last step allowed takes whatever is left, so the far end of a long line is never cut off.
            var stride = i == look.MaxSteps - 1 ? length - done : MathF.Min(step, length - done);
            var at = eye + direction * (from + done + stride * 0.5f);
            var low = eye.Y + direction.Y * (from + done);
            done += stride;
            step *= look.StepGrowth;
            if (!table.Sample(at.X, at.Z, out var density, out var dusty, out var lift) || density <= 0f)
                continue;
            var high = low + direction.Y * stride;
            var seen = clear;
            var depth = dust.Opacity * dusty * table.Between((low - lift) * dustHeight, (high - lift) * dustHeight) * stride;
            if (depth > 1e-4f)
            {
                // What this step glows with is behind half of its own dust.
                var half = MathF.Exp(-0.5f * depth);
                seen = clear * half;
                clear = seen * half;
            }

            var light = density * table.Between(low, high) * stride * seen;
            var axis2 = at.X * at.X + at.Z * at.Z;
            var warm = axis2 < coreRadius2 ? 1f - MathF.Sqrt(axis2) / coreRadius : 0f;
            core += light * warm;
            arm += light * (1f - warm);
            if (clear < 0.002f)
                break;
        }

        return (arm, core);
    }

    /// <summary>
    /// The dust's patches at a point of the galaxy's plane, 0 to 1 and one half on average: three octaves of value
    /// noise on a lattice keyed by the seed, so the same patch dims the same stretch of sky wherever it is seen from.
    /// The broadest octave is the strongest: a line of sight through the disc runs through many small patches,
    /// which even out, and only broad ones leave one stretch of the band darker than the next. The dust is a thin
    /// layer, so its patches do not change with height.
    /// </summary>
    public static float Patches(ulong seed, float x, float z) =>
        Value(seed + 0xBB67AE8584CAA73BUL, x * 0.23f + 7.9f, z * 0.23f + 3.3f) * 0.45f
        + Value(seed, x, z) * 0.35f
        + Value(seed + 0x6A09E667F3BCC909UL, x * 2.3f + 17.3f, z * 2.3f + 41.7f) * 0.2f;

    private static float Value(ulong key, float px, float pz)
    {
        var (fx, fz) = (MathF.Floor(px), MathF.Floor(pz));
        var (x, z) = ((int)fx, (int)fz);
        var (u, w) = (Ease(px - fx), Ease(pz - fz));
        return Lerp(Lerp(Lattice(key, x, z), Lattice(key, x + 1, z), u), Lerp(Lattice(key, x, z + 1), Lattice(key, x + 1, z + 1), u), w);

        static float Ease(float f) => f * f * (3f - 2f * f);
        static float Lerp(float a, float b, float f) => a + (b - a) * f;
    }

    private static float Lattice(ulong key, int x, int z) =>
        Unit(Mix(key + (ulong)x * 0xA0761D6478BD642FUL + (ulong)z * 0x8EBC6AF09C88C6E3UL));

    private static float Unit(ulong bits) => (bits >> 40) * (1f / (1 << 24));

    private static ulong Mix(ulong z)
    {
        z = (z ^ z >> 30) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ z >> 27) * 0x94D049BB133111EBUL;
        return z ^ z >> 31;
    }
}

/// <summary>
/// The stars drawn as points: each the star of one sector, at its own place inside that sector, in its class's colour
/// (<see cref="Galaxy.StarClassOf"/>, the star the map shows for the sector). A pure function of the galaxy, the
/// look and the sector the set is made around; it takes no memory.
///
/// A star's own brightness is its class's, times a luminosity of its own (most stars ordinary, a few far brighter:
/// those are the ones seen from many sectors away), times how much matter its sector has, so the sky thins out
/// above the disc and beyond the rim. What is drawn is that over the distance to a power, less a cutoff, fading to
/// nothing at the distance stars are looked for to (<see cref="Shown"/>): every star fades in as it is neared, and
/// none appears at once.
/// </summary>
internal static class SkyStarBake
{
    private static readonly ulong LuminosityStream = SectorRandom.Key("sky-star-luminosity");
    private static readonly ulong PlaceStream = SectorRandom.Key("sky-star-place");

    /// <summary>
    /// Where a sector's star is, in sector edges from the sector's middle: always inside the sector. Stars at the
    /// very middles would stand in rows, and the layer the camera is in would be a line of dots along the horizon.
    /// </summary>
    public static Vector3 Place(Galaxy galaxy, SkyStarLook look, SectorCoord sector)
    {
        var random = new SectorRandom(galaxy.Seed, sector, PlaceStream);
        var x = random.NextSingle();
        var y = random.NextSingle();
        var z = random.NextSingle();
        return new Vector3(x * 2f - 1f, y * 2f - 1f, z * 2f - 1f) * look.Scatter;
    }

    /// <summary>Histogram cells <see cref="Build"/> ranks stars in when there are more than fit.</summary>
    public const int Ranks = 256;

    /// <summary>How far over the exact figure the bound on a luminosity draw is taken: a hundred times a float's rounding.</summary>
    private const double BoundOver = 1.0001;

    /// <summary>How much brighter than an ordinary star of its class a sector's star is, 1 to the look's most.</summary>
    public static float Luminosity(Galaxy galaxy, SkyStarLook look, SectorCoord sector) =>
        look.LuminositySpread <= 0f ? 1f : Luminosity(look, Draw(galaxy, sector));

    /// <summary>A sector's draw for its star's luminosity, in (0, 1]: the rarer the draw, the brighter the star.</summary>
    private static float Draw(Galaxy galaxy, SectorCoord sector) => 1f - new SectorRandom(galaxy.Seed, sector, LuminosityStream).NextSingle();

    private static float Luminosity(SkyStarLook look, float draw) => MathF.Min(look.LuminosityMax, MathF.Pow(draw, -look.LuminositySpread));

    /// <summary>A star's own brightness, before distance: what <see cref="StarInstance.PositionBrightness"/> carries in w.</summary>
    public static float Brightness(Galaxy galaxy, SkyStarLook look, ReadOnlySpan<float> classBrightness, SectorCoord sector, float matter) =>
        look.Brightness * classBrightness[galaxy.StarClassOf(sector)] * Luminosity(galaxy, look, sector) * MatterShare(look, matter);

    /// <summary>The share of its brightness a star keeps for the matter its sector has.</summary>
    public static float MatterShare(SkyStarLook look, float matter) => look.VoidShare + (1f - look.VoidShare) * MathF.Min(1f, matter / look.FullMatter);

    /// <summary>
    /// What a star of that own brightness shows at a distance in sector edges: zero or less is not drawn. The star
    /// shader works out the same figure for the camera's place each frame.
    /// </summary>
    public static float Shown(SkyStarLook look, float brightness, float sectors)
    {
        sectors = MathF.Max(sectors, look.NearestSectors);
        var fade = Math.Clamp((sectors - look.HorizonStart) / (look.Horizon - look.HorizonStart), 0f, 1f);
        return (brightness * MathF.Pow(sectors, -look.Falloff) - look.Cutoff) * (1f - fade * fade * (3f - 2f * fade));
    }

    /// <summary>
    /// Writes the stars that can be seen from anywhere within the look's margin of the middle of
    /// <paramref name="origin"/> and returns how many; at most <paramref name="stars"/> holds, the faintest left out.
    /// Positions are in metres from the middle of <paramref name="origin"/>; a star is always inside its own sector. <paramref name="columns"/> needs
    /// <see cref="ColumnCount"/> entries and <paramref name="ranks"/> <see cref="Ranks"/>.
    /// </summary>
    public static int Build(Galaxy galaxy, SkyStarLook look, ReadOnlySpan<float> classBrightness, SectorCoord origin, Span<StarInstance> stars, Span<float> columns, Span<int> ranks)
    {
        var progress = default(StarProgress);
        while (!Advance(galaxy, look, classBrightness, origin, stars, columns, ranks, ref progress, long.MaxValue))
        {
        }

        return progress.Count;
    }

    /// <summary>Steps of the table that bounds a matter share's power from above; see <see cref="Prepare"/>.</summary>
    private const int ShareSteps = 1024;

    /// <summary>
    /// Entries of the scratch <see cref="Build"/> and <see cref="Advance"/> need for a look: the galaxy's matter by
    /// column, then two tables by squared distance in sectors, then the bound on a matter share's power.
    /// </summary>
    public static int ColumnCount(SkyStarLook look) => Side(look) * Side(look) + 2 * (look.SearchSectors * look.SearchSectors + 1) + ShareSteps + 2;

    private static int Side(SkyStarLook look) => look.SearchSectors * 2 + 1;

    /// <summary>
    /// What <see cref="Advance"/> has done of one set, kept by the caller between its turns; a default one starts a
    /// set.
    /// </summary>
    public struct StarProgress
    {
        /// <summary>Stars written so far; once <see cref="Advance"/> returns true, how many the set holds.</summary>
        public int Count;

        internal int Seen, Floor, Layer, Pass;
        internal float Brightest;
        internal bool Prepared, Done;
    }

    /// <summary>
    /// Makes more of a set of stars, a layer of sectors at a time, until it is whole (true) or the clock
    /// (<see cref="System.Diagnostics.Stopwatch.GetTimestamp"/>) has reached <paramref name="until"/>: the set is
    /// made in turns so that the worker making it can be given back between them. Every turn takes the same
    /// arguments and the progress of the one before. Takes no memory.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static bool Advance(
        Galaxy galaxy, SkyStarLook look, ReadOnlySpan<float> classBrightness, SectorCoord origin, Span<StarInstance> stars, Span<float> columns, Span<int> ranks,
        ref StarProgress progress, long until)
    {
        if (progress.Done)
            return true;
        var reach = look.SearchSectors;
        if (!progress.Prepared)
        {
            progress.Brightest = Prepare(galaxy, look, classBrightness, origin, columns);
            ranks.Clear();
            progress.Layer = -reach;
            progress.Prepared = true;
        }

        while (true)
        {
            if (progress.Layer > reach)
            {
                if (progress.Pass == 1 || progress.Seen <= stars.Length)
                    return progress.Done = true;

                // More than fit: find the rank from which they do, and take only those.
                var kept = 0;
                var floor = Ranks;
                while (floor > 1 && kept + ranks[floor - 1] <= stars.Length)
                    kept += ranks[--floor];
                // Not even the brightest rank that has stars fits whole: the first of it that fit are taken, rather
                // than none. The loop stopped at that rank, having passed only empty ones.
                if (kept == 0)
                    floor--;
                progress.Floor = floor;
                progress.Pass = 1;
                progress.Count = 0;
                progress.Layer = -reach;
            }

            Layer(galaxy, look, classBrightness, origin, stars, columns, progress.Pass == 0 ? ranks : default, ref progress);
            progress.Layer++;
            if (System.Diagnostics.Stopwatch.GetTimestamp() >= until && progress.Layer <= reach)
                return false;
        }
    }

    /// <summary>
    /// Fills the scratch for a set and returns the brightest a star of any class can be before luminosity. Beside
    /// the matter by column it holds, by squared distance in sectors, how a star there is dimmed at the nearest the
    /// camera can come, and a bound on the luminosity draw: no star whose draw is above it shows, so most sectors
    /// are left at one comparison and never pay for a power or for their star's class.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static float Prepare(Galaxy galaxy, SkyStarLook look, ReadOnlySpan<float> classBrightness, SectorCoord origin, Span<float> scratch)
    {
        var reach = look.SearchSectors;
        var side = Side(look);
        var shape = galaxy.Shape;
        for (var dz = -reach; dz <= reach; dz++)
            for (var dx = -reach; dx <= reach; dx++)
                scratch[(dz + reach) * side + dx + reach] = shape.Density(origin.X + dx, origin.Z + dz);

        var brightest = 0f;
        foreach (var value in classBrightness)
            brightest = MathF.Max(brightest, value);
        brightest *= look.Brightness;

        var most = reach * reach;
        var dimming = scratch.Slice(side * side, most + 1);
        var bound = scratch.Slice(side * side + most + 1, most + 1);
        var shares = scratch.Slice(side * side + 2 * (most + 1), ShareSteps + 2);
        // A star shows only if its luminosity is over the cutoff divided by its class's brightness, its matter share
        // and its dimming; the luminosity is the draw to a negative power, so that is a draw under the product of
        // the three to the power's inverse. The bound is that with the brightest class and a little over, and the
        // share's part rounded up to the table's next step: it only ever lets through a star the exact figures then
        // turn down, never the other way, so the set is what the exact figures alone would make. The little over is
        // taken before the power, so it covers the rounding of the exact figures whatever the spread is.
        var inverse = look.LuminositySpread > 0f ? 1.0 / look.LuminositySpread : 0.0;
        for (var away2 = 0; away2 <= most; away2++)
        {
            // The nearest the camera can be while this set is in use, wherever in its sector the star is.
            var nearest = MathF.Max(MathF.Sqrt(away2) - look.MarginSectors - look.Scatter * 1.7321f, look.NearestSectors);
            dimming[away2] = MathF.Pow(nearest, -look.Falloff);
            bound[away2] = (float)Math.Pow((double)brightest * dimming[away2] / look.Cutoff * BoundOver, inverse);
        }

        for (var i = 0; i < shares.Length; i++)
            shares[i] = (float)Math.Pow((double)i / ShareSteps, inverse);
        return brightest;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void Layer(
        Galaxy galaxy, SkyStarLook look, ReadOnlySpan<float> classBrightness, SectorCoord origin, Span<StarInstance> stars, ReadOnlySpan<float> scratch,
        Span<int> ranks, ref StarProgress progress)
    {
        var reach = look.SearchSectors;
        var side = Side(look);
        var most = reach * reach;
        var dimmings = scratch.Slice(side * side, most + 1);
        var bounds = scratch.Slice(side * side + most + 1, most + 1);
        var shares = scratch.Slice(side * side + 2 * (most + 1), ShareSteps + 2);
        var shape = galaxy.Shape;
        var sectorSize = (float)galaxy.SectorSize;
        var brightest = progress.Brightest;
        var floor = progress.Pass == 1 ? progress.Floor : 0;
        var drawn = look.LuminositySpread > 0f;
        var count = progress.Count;
        var seen = 0;
        var dy = progress.Layer;
        var layer = shape.LayerFalloff(origin.Y + dy);
        for (var dz = -reach; dz <= reach; dz++)
            for (var dx = -reach; dx <= reach; dx++)
            {
                var away2 = dx * dx + dy * dy + dz * dz;
                if (away2 > most)
                    continue;
                var dimming = dimmings[away2];
                var share = MatterShare(look, scratch[(dz + reach) * side + dx + reach] * layer);
                // Not even the brightest star there could be would show: no need to ask what star it is.
                if (brightest * look.LuminosityMax * share * dimming <= look.Cutoff)
                    continue;
                var sector = origin.Offset(dx, dy, dz);
                var luminosity = 1f;
                if (drawn)
                {
                    var draw = Draw(galaxy, sector);
                    if (draw > bounds[away2] * shares[(int)(share * ShareSteps) + 1])
                        continue;
                    luminosity = Luminosity(look, draw);
                }

                var luminous = look.Brightness * luminosity * share;
                if (luminous * (brightest / look.Brightness) * dimming <= look.Cutoff)
                    continue;
                var starClass = galaxy.StarClassOf(sector);
                var own = luminous * classBrightness[starClass];
                var shown = own * dimming - look.Cutoff;
                if (!(shown > 0f))
                    continue;
                var rank = Rank(shown / look.Cutoff);
                seen++;
                if (!ranks.IsEmpty)
                    ranks[rank]++;
                if (rank < floor || count >= stars.Length)
                    continue;
                var color = galaxy.StarClasses[starClass].Color;
                var place = Place(galaxy, look, sector);
                stars[count++] = new StarInstance
                {
                    PositionBrightness = new float4((dx + place.X) * sectorSize, (dy + place.Y) * sectorSize, (dz + place.Z) * sectorSize, own),
                    Color = new float4(color.X, color.Y, color.Z, 0f),
                };
            }

        progress.Count = count;
        if (progress.Pass == 0)
            progress.Seen += seen;
    }

    /// <summary>A histogram cell for how far over the cutoff a star shows: sixteen cells to a doubling.</summary>
    internal static int Rank(float over) => Math.Clamp((int)(MathF.Log2(1f + over) * 16f), 0, Ranks - 1);
}
