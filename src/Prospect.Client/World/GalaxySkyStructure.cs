using System.Runtime.CompilerServices;
using Prospect.Client.Render;
using Prospect.Game.World;

namespace Prospect.Client.World;

/// <summary>
/// What the far galaxy is made of at one point of its plane: the light of the stars of its thick disc (the cool and
/// the warm part), of the stars of its thin layer, of the young stars along the arms' crests, of the gas that glows
/// round the brightest of them, its dust, and how far the middle of the thin layer (dust, thin and young stars) lies
/// from the plane and how thick it is there. Every figure adds up linearly, so a stretch of cells is averaged by
/// averaging each.
/// </summary>
internal struct SkyCell
{
    /// <summary>Values a cell keeps, in this order.</summary>
    public const int Values = 8;

    public float Disc, Warm, Young, Glow, Dust, Lift, Thin;

    /// <summary>How many times its usual thickness the thin layer is here (<see cref="SkyDustLook.PuffSpread"/>).</summary>
    public float Spread;

    /// <summary>The light of all stars but the young: the thick disc's and the thin layer's.</summary>
    public readonly float Old => Disc + Warm + Thin;
}

/// <summary>
/// How the galaxy's light and dust break up across its plane. The matter is the shape's own
/// (<see cref="GalaxyShape.Density"/>), and so are the arms (<see cref="GalaxyShape.ArmPhase"/>): along each arm's
/// crest lie the young stars in knots, a little inside it the dust lane, and between the arms older, warmer stars.
/// What breaks the light into star clouds and gaps, the knots and the dust into filaments is noise keyed by the
/// galaxy's seed and evaluated in its plane, in sector edges from its centre: the same from wherever it is seen, for
/// every player, and fixed in the galaxy's frame. Pure; takes no memory.
/// </summary>
internal static class GalaxySkyStructure
{
    // Keys of the noise fields, mixed with the seed: each field has its own lattice.
    private const ulong WarpXKey = 0x2545F4914F6CDD1DUL, WarpZKey = 0x9E3779B97F4A7C15UL, ArmWarpKey = 0xD1B54A32D192ED03UL;
    private const ulong CloudKey = 0x8CB92BA72F3D8DD7UL, KnotKey = 0xA24BAED4963EE407UL, WarmKey = 0x9FB21C651E98DF25UL;
    private const ulong FilamentKey = 0xC13FA9A902A6328FUL, LiftKey = 0x3C6EF372FE94F82BUL, DustCloudKey = 0x510E527FADE682D1UL;
    private const ulong PuffLiftKey = 0x1F83D9ABFB41BD6BUL, PuffSpreadKey = 0x5BE0CD19137E2179UL;

    /// <summary>
    /// The cell at a point given in sector edges from the galaxy's centre, where the shape's matter is
    /// <paramref name="density"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static SkyCell At(GalaxyShape shape, ulong seed, SkyGalaxyLook look, float x, float z, float density)
    {
        var cell = default(SkyCell);
        var dust = look.Dust;
        cell.Lift = dust.WarpSectors * (Patches(seed ^ LiftKey, x / dust.WarpScaleSectors, z / dust.WarpScaleSectors) * 2f - 1f);
        // The layer in puffs: its middle rises and falls and it swells and thins from one to the next, so what lies in
        // it has an outline of its own above and below the plane.
        var puff = 1f / dust.PuffSectors;
        cell.Lift += dust.PuffLiftSectors * 4f * (Value(seed ^ PuffLiftKey, x * puff, z * puff) - 0.5f);
        cell.Spread = MathF.Exp(dust.PuffSpread * 4f * (Value(seed ^ PuffSpreadKey, x * puff + 11.3f, z * puff - 4.1f) - 0.5f));
        if (!(density > 0f))
            return cell;

        var structure = look.Structure;
        // Every field is read at a point pushed about by broad noise, so none shows the lattice it is made on.
        var warpScale = 1f / structure.WarpScaleSectors;
        var wx = x + structure.WarpSectors * (Fbm(seed ^ WarpXKey, x * warpScale, z * warpScale, 2) * 2f - 1f);
        var wz = z + structure.WarpSectors * (Fbm(seed ^ WarpZKey, x * warpScale + 31.7f, z * warpScale - 12.9f, 2) * 2f - 1f);

        // Where the point lies across the arms. The crests the young stars and the dust lanes follow wander a little
        // off the line of the arms the matter makes, so a lane is ragged and breaks into spurs.
        var armWarp = structure.ArmWarpSectors * (Fbm(seed ^ ArmWarpKey, wx * 0.08f, wz * 0.08f, 2) * 2f - 1f);
        var phase = shape.ArmPhase(shape.Center.X + wx + armWarp, shape.Center.Z + wz - armWarp);
        var crest = Profile(MathF.Cos(phase), structure.CrestPower);
        var lane = Profile(MathF.Cos(phase - dust.LaneShift), dust.LanePower);
        var arm = Profile(MathF.Cos(phase), 3f);

        // The matter's stars, broken into star clouds with gaps between them: strongly in the thin layer, mildly in
        // the thick disc, and evenly toward the core, where the stars are old and well mixed.
        var radius = MathF.Sqrt(x * x + z * z) / shape.Radius;
        var core = MathF.Max(0f, 1f - radius / look.CoreRadius);
        var clouds = 4f * (1f - core) * (Fbm(seed ^ CloudKey, wx / structure.CloudSectors, wz / structure.CloudSectors, 4) - 0.5f);
        cell.Thin = density * structure.ThinShare * MathF.Exp(structure.CloudContrast * clouds);
        var old = density * (1f - structure.ThinShare) * MathF.Exp(structure.ThickCloudContrast * clouds);

        // Warm toward the core, as the old colour split used to be, and between the arms where no young stars are,
        // in broad regions of their own.
        var regions = 1f - structure.WarmPatchiness + 2f * structure.WarmPatchiness * Fbm(seed ^ WarmKey, wx / structure.WarmSectors, wz / structure.WarmSectors, 2);
        var warmth = Math.Clamp(core + structure.InterArmWarmth * (1f - arm) * regions, 0f, 1f);
        cell.Warm = old * warmth;
        cell.Disc = old - cell.Warm;

        // Young stars along the crests, most of them in knots; the gas glows round the brightest knots only.
        var knots = Fbm(seed ^ KnotKey, wx / structure.KnotSectors, wz / structure.KnotSectors, 2);
        var knot = MathF.Max(0f, knots - structure.KnotThreshold) / (1f - structure.KnotThreshold);
        var young = density * structure.Young * crest;
        cell.Young = young * (structure.YoungBase + (1f - structure.YoungBase) * structure.KnotGain * knot * knot);
        var glow = MathF.Max(0f, knots - structure.GlowThreshold) / (1f - structure.GlowThreshold);
        cell.Glow = young * structure.Glow * structure.KnotGain * glow * glow;

        // Dust: a thin spread of it everywhere, the lane along each arm's inner edge broken into lengths, and dark
        // clouds with clear sky between them; broad patches and filaments cut through all of it.
        var patches = 1f - dust.Patchiness + 2f * dust.Patchiness * Patches(seed, wx / dust.PatchSectors, wz / dust.PatchSectors);
        var ridges = MathF.Pow(Ridged(seed ^ FilamentKey, wx / dust.FilamentSectors, wz / dust.FilamentSectors), dust.FilamentPower);
        var filaments = 1f - dust.Filaments + dust.Filaments * 2.5f * ridges;
        var gathered = Fbm(seed ^ DustCloudKey, wx / dust.CloudSectors, wz / dust.CloudSectors, 3);
        var cloudy = MathF.Max(0f, gathered - dust.CloudThreshold) / (1f - dust.CloudThreshold);
        var amount = dust.Diffuse + dust.Lane * lane * (0.25f + 1.5f * gathered) + dust.Clouds * cloudy * cloudy;
        cell.Dust = density * amount * patches * filaments;
        return cell;
    }

    /// <summary>An arm's profile across the spiral from the cosine of the phase: 1 on the crest, 0 midway between arms.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Profile(float cosine, float power) => MathF.Pow(0.5f + 0.5f * cosine, power);

    /// <summary>
    /// The dust's broad patches at a point of the plane, 0 to 1 and one half on average: three octaves of noise
    /// keyed by the seed, the broadest the strongest, so the same patch dims the same stretch of sky wherever it is
    /// seen from.
    /// </summary>
    public static float Patches(ulong seed, float x, float z) =>
        Value(seed + 0xBB67AE8584CAA73BUL, x * 0.23f + 7.9f, z * 0.23f + 3.3f) * 0.45f
        + Value(seed, x, z) * 0.35f
        + Value(seed + 0x6A09E667F3BCC909UL, x * 2.3f + 17.3f, z * 2.3f + 41.7f) * 0.2f;

    /// <summary>
    /// Octaves of noise (<see cref="Value"/>), each half the size and half the weight of the one before and turned
    /// against it, so no two line up; 0 to 1, one half on average.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static float Fbm(ulong key, float x, float z, int octaves)
    {
        var (sum, weight, total) = (0f, 1f, 0f);
        for (var i = 0; i < octaves; i++)
        {
            sum += Value(key + (ulong)i * 0x9E3779B97F4A7C15UL, x, z) * weight;
            total += weight;
            weight *= 0.5f;
            (x, z) = (Turn(x, z) + 5.3f, Turn(z, -x) + 1.7f);
        }

        return sum / total;

        // Twice the frequency, turned by 37 degrees.
        static float Turn(float a, float b) => 2f * (a * 0.7986f - b * 0.6018f);
    }

    /// <summary>
    /// Ridges: two octaves of noise folded about their middle, 1 along a ridge and falling either side, so that
    /// raised to a power they are threads rather than blobs.
    /// </summary>
    public static float Ridged(ulong key, float x, float z)
    {
        var first = 1f - MathF.Abs(Value(key, x, z) * 2f - 1f);
        var second = 1f - MathF.Abs(Value(key + 0x9E3779B97F4A7C15UL, x * 2.1f + 3.1f, z * 2.1f - 7.7f) * 2f - 1f);
        return first * 0.65f + second * 0.35f;
    }

    /// <summary>
    /// Noise keyed by <paramref name="key"/> at a point, 0 to 1 and one half on average, with features about a unit
    /// across: gradient noise on a lattice of triangles (simplex noise), each corner a gradient of its own. It has no
    /// axis to line up with, so a blob or a threshold of it is round, never the square a grid of values eases into.
    /// </summary>
    public static float Value(ulong key, float px, float pz)
    {
        // Skewed onto a lattice of squares, each split into two triangles along its diagonal.
        const float Skew = 0.36602540378f;
        const float Unskew = 0.21132486540f;
        var s = (px + pz) * Skew;
        var (fi, fj) = (MathF.Floor(px + s), MathF.Floor(pz + s));
        var t = (fi + fj) * Unskew;
        var (x0, z0) = (px - (fi - t), pz - (fj - t));
        var (i, j) = ((int)fi, (int)fj);
        var (i1, j1) = x0 > z0 ? (1, 0) : (0, 1);
        var sum = Corner(key, i, j, x0, z0)
            + Corner(key, i + i1, j + j1, x0 - i1 + Unskew, z0 - j1 + Unskew)
            + Corner(key, i + 1, j + 1, x0 - 1f + 2f * Unskew, z0 - 1f + 2f * Unskew);
        return Math.Clamp(0.5f + sum * NoiseScale, 0f, 1f);

        static float Corner(ulong key, int i, int j, float x, float z)
        {
            var falloff = 0.5f - x * x - z * z;
            if (!(falloff > 0f))
                return 0f;
            var bits = Mix(key + (ulong)i * 0xA0761D6478BD642FUL + (ulong)j * 0x8EBC6AF09C88C6E3UL);
            // The corner's gradient, any way round within the unit square.
            var gx = Unit(bits) * 2f - 1f;
            var gz = Unit(bits << 24) * 2f - 1f;
            falloff *= falloff;
            return falloff * falloff * (gx * x + gz * z);
        }
    }

    // Brings the noise's spread to about that of a grid of values eased between, which the look's thresholds were
    // set against: a standard deviation of about a sixth.
    private const float NoiseScale = 40f;

    private static float Unit(ulong bits) => (bits >> 40) * (1f / (1 << 24));

    private static ulong Mix(ulong z)
    {
        z = (z ^ z >> 30) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ z >> 27) * 0x94D049BB133111EBUL;
        return z ^ z >> 31;
    }
}
