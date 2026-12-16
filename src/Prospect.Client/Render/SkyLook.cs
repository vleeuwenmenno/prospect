using System.Text.Json;
using Prospect.Engine.IO;

namespace Prospect.Client.Render;

/// <summary>
/// How the sky is baked and drawn, from <c>content/visuals/sky.json</c>. Client data: it changes what the galaxy
/// looks like from inside, never what the galaxy is. The shape, the stars' classes and their colours come from the
/// galaxy itself (<c>content/galaxy/galaxy.json</c>).
/// </summary>
internal sealed class SkyLook
{
    /// <summary>The most stars the file may ask for: the size of each frame slot's instance buffer.</summary>
    public const int StarCapacity = 16384;

    /// <summary>The baked far galaxy: its texture and when it is baked again.</summary>
    public SkyCubeLook Cube { get; init; } = new();

    /// <summary>How the far galaxy's light is gathered along each line of sight.</summary>
    public SkyGalaxyLook Galaxy { get; init; } = new();

    /// <summary>Which sectors' stars are drawn as points, and how bright and large.</summary>
    public SkyStarLook Stars { get; init; } = new();

    /// <summary>The unresolved stars the sky shader scatters over the far galaxy's light.</summary>
    public SkyGrainLook Grain { get; init; } = new();

    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    private static SkyLook? _current;

    /// <summary>The shipped look, read once.</summary>
    public static SkyLook Current => _current ??= Load();

    public static SkyLook Load() => Load(AppPaths.Content("visuals", "sky.json"));

    /// <summary>Reads and checks the file; anything out of range is refused.</summary>
    public static SkyLook Load(string path)
    {
        SkyLook look;
        try
        {
            look = JsonSerializer.Deserialize<SkyLook>(File.ReadAllText(path), Options) ?? throw new InvalidDataException($"{path}: empty");
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"{path}: {e.Message}", e);
        }

        var cube = look.Cube;
        if (cube.FaceSize is < 32 or > 1024)
            throw new InvalidDataException($"{path}: cube.faceSize is 32 to 1024");
        if (!(cube.RebakeSectors is >= 0.05f and <= 16) || !(cube.FadeSeconds is >= 0 and <= 30))
            throw new InvalidDataException($"{path}: cube.rebakeSectors is 0.05 to 16, cube.fadeSeconds 0 to 30");
        if (!(cube.SliceFrameShare is >= 0.05f and <= 1) || !(cube.SliceMaxMilliseconds is >= SkyCubeLook.SliceLeastMilliseconds and <= 50) || !(cube.WorkerShare is > 0 and <= 1))
            throw new InvalidDataException($"{path}: cube.sliceFrameShare is 0.05 to 1, cube.sliceMaxMilliseconds {SkyCubeLook.SliceLeastMilliseconds} to 50, cube.workerShare above 0 to 1");

        var galaxy = look.Galaxy;
        if (!(galaxy.Brightness is >= 0 and <= 1000))
            throw new InvalidDataException($"{path}: galaxy.brightness is 0 to 1000");
        if (!Color(galaxy.DiscColor) || !Color(galaxy.WarmColor) || !Color(galaxy.ThinColor) || !Color(galaxy.YoungColor) || !Color(galaxy.GlowColor) || !Color(galaxy.CoreColor))
            throw new InvalidDataException($"{path}: galaxy.discColor, warmColor, thinColor, youngColor, glowColor and coreColor are three values of 0 to 4");
        if (!(galaxy.CoreRadius is >= 0.01f and <= 1.25f) || !(galaxy.SlabThicknesses is >= 1 and <= 6))
            throw new InvalidDataException($"{path}: galaxy.coreRadius is 0.01 to 1.25, galaxy.slabThicknesses 1 to 6");
        if (!(galaxy.FirstStepSectors is >= 0.05f and <= 16) || !(galaxy.StepGrowth is >= 1 and <= 1.5f) || galaxy.MaxSteps is < 8 or > 512)
            throw new InvalidDataException($"{path}: galaxy.firstStepSectors is 0.05 to 16, galaxy.stepGrowth 1 to 1.5, galaxy.maxSteps 8 to 512");
        if (galaxy.TableSize is < 64 or > 2048)
            throw new InvalidDataException($"{path}: galaxy.tableSize is 64 to 2048");
        if (galaxy.CoarseFactor is < 2 or > 16 || galaxy.TableSize / galaxy.CoarseFactor < 16)
            throw new InvalidDataException($"{path}: galaxy.coarseFactor is 2 to 16, and leaves the coarse table 16 cells a side at least");
        if (!(galaxy.CoarseStride is >= 0 and <= 100))
            throw new InvalidDataException($"{path}: galaxy.coarseStride is 0 to 100");
        if (!(galaxy.NearFromSectors is >= 0 and <= 50) || !(galaxy.NearToSectors > galaxy.NearFromSectors && galaxy.NearToSectors <= 100))
            throw new InvalidDataException($"{path}: galaxy.nearFromSectors is 0 to 50, galaxy.nearToSectors above it to 100");
        var structure = galaxy.Structure;
        if (!(structure.WarpSectors is >= 0 and <= 50) || !(structure.WarpScaleSectors is >= 1 and <= 400) || !(structure.ArmWarpSectors is >= 0 and <= 50))
            throw new InvalidDataException($"{path}: galaxy.structure: warpSectors is 0 to 50, warpScaleSectors 1 to 400, armWarpSectors 0 to 50");
        if (!(structure.CloudSectors is >= 1 and <= 400) || !(structure.CloudContrast is >= 0 and <= 4) || !(structure.ThickCloudContrast is >= 0 and <= 4))
            throw new InvalidDataException($"{path}: galaxy.structure: cloudSectors is 1 to 400, cloudContrast and thickCloudContrast 0 to 4");
        if (!(structure.ThinShare is >= 0 and <= 1) || !(structure.ThinThickness is >= 0.02f and <= 2))
            throw new InvalidDataException($"{path}: galaxy.structure: thinShare is 0 to 1, thinThickness 0.02 to 2");
        if (!(structure.Young is >= 0 and <= 10) || !(structure.YoungBase is >= 0 and <= 1) || !(structure.CrestPower is >= 1 and <= 64))
            throw new InvalidDataException($"{path}: galaxy.structure: young is 0 to 10, youngBase 0 to 1, crestPower 1 to 64");
        if (!(structure.KnotSectors is >= 1 and <= 100) || !(structure.KnotThreshold is >= 0 and < 1) || !(structure.KnotGain is >= 0 and <= 100))
            throw new InvalidDataException($"{path}: galaxy.structure: knotSectors is 1 to 100, knotThreshold 0 to under 1, knotGain 0 to 100");
        if (!(structure.Glow is >= 0 and <= 10) || !(structure.GlowThreshold > structure.KnotThreshold && structure.GlowThreshold < 1))
            throw new InvalidDataException($"{path}: galaxy.structure: glow is 0 to 10, glowThreshold above knotThreshold to under 1");
        if (!(structure.InterArmWarmth is >= 0 and <= 1) || !(structure.WarmSectors is >= 1 and <= 400) || !(structure.WarmPatchiness is >= 0 and <= 1))
            throw new InvalidDataException($"{path}: galaxy.structure: interArmWarmth is 0 to 1, warmSectors 1 to 400, warmPatchiness 0 to 1");
        var bulge = galaxy.Bulge;
        if (!(bulge.Radius is >= 0.01f and <= 0.5f) || !(bulge.Flattening is >= 0.1f and <= 1) || !(bulge.Brightness is >= 0 and <= 10) || !(bulge.Reach is >= 1 and <= 4))
            throw new InvalidDataException($"{path}: galaxy.bulge: radius is 0.01 to 0.5, flattening 0.1 to 1, brightness 0 to 10, reach 1 to 4");
        var exposure = galaxy.Exposure;
        if (exposure.Samples is < 64 or > SkyExposureLook.MaxSamples || !(exposure.BrightestShare is > 0 and <= 0.5f) || !(exposure.Least is > 0 and <= 1000))
            throw new InvalidDataException($"{path}: galaxy.exposure: samples is 64 to {SkyExposureLook.MaxSamples}, brightestShare above 0 to 0.5, least above 0 to 1000");
        if (!(exposure.Black is > 0 and <= 1) || !(exposure.White > exposure.Black * 2f && exposure.White <= 100) || !(exposure.Curve is >= 0.5f and <= 6))
            throw new InvalidDataException($"{path}: galaxy.exposure: black is above 0 to 1, white more than twice black to 100, curve 0.5 to 6");
        if (!(exposure.Headroom is >= 0 and <= 4))
            throw new InvalidDataException($"{path}: galaxy.exposure: headroom is 0 to 4");
        var dust = galaxy.Dust;
        if (!(dust.Opacity is >= 0 and <= 10) || !(dust.Thickness is >= 0.02f and <= 2) || !(dust.PatchSectors is >= 0.5f and <= 200) || !(dust.Patchiness is >= 0 and <= 1))
            throw new InvalidDataException($"{path}: galaxy.dust: opacity is 0 to 10, thickness 0.02 to 2, patchSectors 0.5 to 200, patchiness 0 to 1");
        if (!(dust.WarpSectors is >= 0 and <= 20) || !(dust.WarpScaleSectors is >= 1 and <= 400))
            throw new InvalidDataException($"{path}: galaxy.dust: warpSectors is 0 to 20, warpScaleSectors 1 to 400");
        if (!(dust.Lane is >= 0 and <= 50) || !(dust.LaneShift is >= -3.2f and <= 3.2f) || !(dust.LanePower is >= 1 and <= 64))
            throw new InvalidDataException($"{path}: galaxy.dust: lane is 0 to 50, laneShift -3.2 to 3.2, lanePower 1 to 64");
        if (!(dust.FilamentSectors is >= 1 and <= 100) || !(dust.Filaments is >= 0 and <= 1) || !(dust.FilamentPower is >= 0.5f and <= 8))
            throw new InvalidDataException($"{path}: galaxy.dust: filamentSectors is 1 to 100, filaments 0 to 1, filamentPower 0.5 to 8");
        if (!(dust.Diffuse is >= 0 and <= 10) || !(dust.Clouds is >= 0 and <= 100) || !(dust.CloudSectors is >= 1 and <= 200) || !(dust.CloudThreshold is >= 0 and < 1))
            throw new InvalidDataException($"{path}: galaxy.dust: diffuse is 0 to 10, clouds 0 to 100, cloudSectors 1 to 200, cloudThreshold 0 to under 1");
        if (!(dust.PuffSectors is >= 0.5f and <= 100) || !(dust.PuffLiftSectors is >= 0 and <= 20) || !(dust.PuffSpread is >= 0 and <= 3))
            throw new InvalidDataException($"{path}: galaxy.dust: puffSectors is 0.5 to 100, puffLiftSectors 0 to 20, puffSpread 0 to 3");
        if (!(dust.Reddening is >= 0 and <= 0.9f))
            throw new InvalidDataException($"{path}: galaxy.dust: reddening is 0 to 0.9");
        if (!(dust.NearSectors >= galaxy.NearToSectors && dust.NearSectors <= 200))
            throw new InvalidDataException($"{path}: galaxy.dust: nearSectors is the galaxy's nearToSectors to 200");

        var stars = look.Stars;
        if (stars.Max is < 1 or > StarCapacity || stars.SearchSectors is < 1 or > 64)
            throw new InvalidDataException($"{path}: stars.max is 1 to {StarCapacity}, stars.searchSectors 1 to 64");
        if (!(stars.MarginSectors is >= 1.25f and <= 4) || !(stars.Falloff is >= 0.25f and <= 4) || !(stars.Cutoff is > 0 and <= 100))
            throw new InvalidDataException($"{path}: stars.marginSectors is 1.25 to 4, stars.falloff 0.25 to 4, stars.cutoff above 0 to 100");
        if (!(stars.Brightness is >= 0 and <= 1000) || !(stars.MaxBrightness is > 0 and <= 1000) || !(stars.NearestSectors is >= 0.05f and <= 4))
            throw new InvalidDataException($"{path}: stars.brightness is 0 to 1000, stars.maxBrightness above 0 to 1000, stars.nearestSectors 0.05 to 4");
        if (!(stars.SizePixels is >= 0.5f and <= 16) || !(stars.SizeGainPixels is >= 0 and <= 16) || !(stars.MaxSizePixels >= stars.SizePixels && stars.MaxSizePixels <= 32))
            throw new InvalidDataException($"{path}: stars.sizePixels is 0.5 to 16, stars.sizeGainPixels 0 to 16, stars.maxSizePixels sizePixels to 32");
        if (!(stars.Light is > 0 and <= 100) || !(stars.LightPower is >= 0.2f and <= 1) || !(stars.CorePixels is >= 0.3f and <= 4) || !(stars.Halo is >= 0 and <= 1))
            throw new InvalidDataException($"{path}: stars.light is above 0 to 100, stars.lightPower 0.2 to 1, stars.corePixels 0.3 to 4, stars.halo 0 to 1");
        if (!(stars.Saturation is >= 0 and <= 1))
            throw new InvalidDataException($"{path}: stars.saturation is 0 to 1");
        if (!(stars.VoidShare is >= 0 and <= 1) || !(stars.FullMatter is > 0 and <= 2))
            throw new InvalidDataException($"{path}: stars.voidShare is 0 to 1, stars.fullMatter above 0 to 2");
        if (!(stars.LuminositySpread is >= 0 and <= 2) || !(stars.LuminosityMax is >= 1 and <= 100000))
            throw new InvalidDataException($"{path}: stars.luminositySpread is 0 to 2, stars.luminosityMax 1 to 100000");
        // The band a sector's own star fades over starts at the sector's wall; a star never fades past its neighbour.
        if (!(stars.OwnSectorFade is > 0 and <= 0.5f))
            throw new InvalidDataException($"{path}: stars.ownSectorFade is above 0 to 0.5");
        // A star stays inside its own sector, clear of the walls, so the sector it is seen in is the one the map shows.
        if (!(stars.Scatter is >= 0 and <= 0.45f))
            throw new InvalidDataException($"{path}: stars.scatter is 0 to 0.45");
        if (!(stars.HorizonShare is >= 0.2f and <= 0.95f) || !(stars.Horizon >= 2))
            throw new InvalidDataException($"{path}: stars.horizonShare is 0.2 to 0.95, and stars.searchSectors must leave two sectors beyond the margin and the scatter");
        foreach (var (name, brightness) in stars.Classes)
            if (string.IsNullOrWhiteSpace(name) || !(brightness is >= 0 and <= 1000))
                throw new InvalidDataException($"{path}: stars.classes gives a star class's name a brightness of 0 to 1000");

        var grain = look.Grain;
        if (!(grain.CellDegrees is >= 0.02f and <= 2) || !(grain.Share is >= 0 and <= 1) || !(grain.SigmaPixels is >= 0.3f and <= 4))
            throw new InvalidDataException($"{path}: grain.cellDegrees is 0.02 to 2, grain.share 0 to 1, grain.sigmaPixels 0.3 to 4");
        if (!(grain.Spread is >= 0 and <= 0.9f))
            throw new InvalidDataException($"{path}: grain.spread is 0 to 0.9");
        if (!(grain.FullLight is > 0 and <= 100) || !(grain.Least is > 0 and <= 1) || !(grain.Power is >= 0.1f and <= 1))
            throw new InvalidDataException($"{path}: grain.fullLight is above 0 to 100, grain.least above 0 to 1, grain.power 0.1 to 1");
        return look;
    }

    private static bool Color(float[] color) => color is { Length: 3 } && color.All(value => value is >= 0 and <= 4);
}

/// <summary>The far galaxy's texture: a cube map, six square faces.</summary>
internal sealed class SkyCubeLook
{
    /// <summary>Texels along a face's side.</summary>
    public int FaceSize { get; init; } = 384;

    /// <summary>The far galaxy is baked again once the camera is this many sector edges from where it was baked.</summary>
    public float RebakeSectors { get; init; } = 0.5f;

    /// <summary>Seconds a new bake takes to fade in over the last one.</summary>
    public float FadeSeconds { get; init; } = 1.5f;

    /// <summary>The least a slice of a bake runs for, in milliseconds, however short the frames.</summary>
    public const float SliceLeastMilliseconds = 0.25f;

    /// <summary>
    /// A bake is made in slices; a slice keeps its worker for this share of the frame's time, so the worker is free
    /// again when the next frame hands out work.
    /// </summary>
    public float SliceFrameShare { get; init; } = 0.5f;

    /// <summary>The longest a slice keeps its worker, in milliseconds, however long the frames.</summary>
    public float SliceMaxMilliseconds { get; init; } = 6f;

    /// <summary>The share of the workers that may have a slice of a bake at once; never all of them.</summary>
    public float WorkerShare { get; init; } = 0.5f;
}

/// <summary>How a line of sight gathers the galaxy's light: the shape's matter glows and its dust dims.</summary>
internal sealed class SkyGalaxyLook
{
    /// <summary>The brightest the far galaxy is drawn: what light at <see cref="SkyExposureLook.White"/> and above is shown as.</summary>
    public float Brightness { get; init; } = 0.85f;

    /// <summary>The colour of the disc's old stars, where they are not warm.</summary>
    public float[] DiscColor { get; init; } = [0.52f, 0.66f, 1f];

    /// <summary>The colour of old stars where they are warm: toward the core, and between the arms.</summary>
    public float[] WarmColor { get; init; } = [1f, 0.8f, 0.58f];

    /// <summary>The colour of the stars of the thin layer, in the plane among the dust.</summary>
    public float[] ThinColor { get; init; } = [0.75f, 0.8f, 1f];

    /// <summary>The colour of the young stars along the arms' crests.</summary>
    public float[] YoungColor { get; init; } = [0.5f, 0.66f, 1f];

    /// <summary>The colour of the glowing gas round the brightest knots of young stars.</summary>
    public float[] GlowColor { get; init; } = [1f, 0.4f, 0.6f];

    /// <summary>The colour of the bulge round the core.</summary>
    public float[] CoreColor { get; init; } = [1f, 0.86f, 0.62f];

    /// <summary>Where the warmth of the core has given way to the disc's own, in disc radii from the centre.</summary>
    public float CoreRadius { get; init; } = 0.3f;

    /// <summary>How the disc's light breaks up: star clouds, knots of young stars, warm and cool regions.</summary>
    public SkyStructureLook Structure { get; init; } = new();

    /// <summary>The bulge: a flattened ball of old stars round the core, thicker than the disc.</summary>
    public SkyBulgeLook Bulge { get; init; } = new();

    /// <summary>
    /// How many cells of the table a cell of its coarse copy spans. A long step of a line of sight reads the coarse
    /// copy, which holds the table averaged: a step reading the fine cells at its middle alone would land on another
    /// knot each time the camera moved, and the far band would flicker from bake to bake.
    /// </summary>
    public int CoarseFactor { get; init; } = 4;

    /// <summary>
    /// Steps this long and longer, in sector edges, read the coarse table. Which step of a line of sight is that
    /// long does not change as the camera moves within the disc, so the switch never moves from bake to bake.
    /// </summary>
    public float CoarseStride { get; init; } = 3;

    /// <summary>
    /// Within this many sector edges of the eye the disc and its dust give nothing to the far galaxy: that near, the
    /// galaxy is the stars drawn as points. A table's cell is a sector across, and so near it would be a blurred
    /// column across half the sky.
    /// </summary>
    public float NearFromSectors { get; init; } = 2;

    /// <summary>From here on the disc and its dust give all they have; between, they come in by distance.</summary>
    public float NearToSectors { get; init; } = 8;

    /// <summary>How many disc thicknesses above and below the plane a line of sight is followed.</summary>
    public float SlabThicknesses { get; init; } = 3;

    /// <summary>The first step along a line of sight, in sector edges; each later step is <see cref="StepGrowth"/> times longer.</summary>
    public float FirstStepSectors { get; init; } = 0.4f;

    public float StepGrowth { get; init; } = 1.07f;

    /// <summary>The most steps along one line of sight.</summary>
    public int MaxSteps { get; init; } = 96;

    /// <summary>Cells along a side of the table the galaxy's plane light and dust are kept in while baking.</summary>
    public int TableSize { get; init; } = 768;

    /// <summary>How the gathered light is shown: how bright the sky is taken to be, and the curve.</summary>
    public SkyExposureLook Exposure { get; init; } = new();

    public SkyDustLook Dust { get; init; } = new();
}

/// <summary>
/// How the far galaxy's gathered light becomes what is drawn. Light is measured against how bright the sky is from
/// where it is baked (<c>GalaxySkyBake.Reference</c>), as an eye adapts: inside the disc the band toward the core
/// gathers about a hundred times what the disc does seen from above, and both must read.
/// </summary>
internal sealed class SkyExposureLook
{
    /// <summary>The most directions <see cref="Samples"/> may ask for.</summary>
    public const int MaxSamples = 16384;

    /// <summary>Directions, spread evenly over the sky, the brightness of a bake is measured in.</summary>
    public int Samples { get; init; } = 2048;

    /// <summary>The share of those directions, the brightest, whose mean is the sky's brightness.</summary>
    public float BrightestShare { get; init; } = 0.01f;

    /// <summary>The least the sky's brightness is taken as, in gathered light: so near-empty sky is not brought up.</summary>
    public float Least { get; init; } = 2f;

    /// <summary>Light at or under this share of the sky's brightness shows as black.</summary>
    public float Black { get; init; } = 0.07f;

    /// <summary>
    /// Light at and above this share of the sky's brightness shows at the galaxy's brightness. In between it is
    /// shown by how many doublings of light lie above black, as an eye sees.
    /// </summary>
    public float White { get; init; } = 2.5f;

    /// <summary>
    /// The power that share of doublings is raised to: 1 shows it as it is, more keeps the faint side dark and gives
    /// the band a bright ridge and soft wings.
    /// </summary>
    public float Curve { get; init; } = 3f;

    /// <summary>
    /// How far over the galaxy's brightness light above white may still rise, as a share of it, rolling off as it
    /// goes: the core keeps its shape as a bulge instead of flattening into one white plateau.
    /// </summary>
    public float Headroom { get; init; } = 0.5f;
}

/// <summary>Dust in the disc: a thinner layer than the stars that dims what lies behind it.</summary>
internal sealed class SkyDustLook
{
    /// <summary>How much a sector edge of path dims the light behind it where the galaxy's matter is 1.</summary>
    public float Opacity { get; init; } = 0.03f;

    /// <summary>The thickness of the thin layer, the dust's and the thin and young stars', as a share of the disc's.</summary>
    public float Thickness { get; init; } = 0.3f;

    /// <summary>The size of a dust patch, in sector edges.</summary>
    public float PatchSectors { get; init; } = 9;

    /// <summary>How patchy the dust is: 0 even, 1 from none to double.</summary>
    public float Patchiness { get; init; } = 0.85f;

    /// <summary>
    /// How far the middle of the dust's layer wanders above and below the galaxy's plane, in sector edges: with 0
    /// the lane along the band is ruled straight.
    /// </summary>
    public float WarpSectors { get; init; } = 1.5f;

    /// <summary>The length, in sector edges, over which the layer wanders.</summary>
    public float WarpScaleSectors { get; init; } = 40;

    /// <summary>The dust spread evenly through the layer, where the matter is 1.</summary>
    public float Diffuse { get; init; } = 0.3f;

    /// <summary>
    /// The dust in the lane along an arm's inner edge, where the matter is 1. The dark clouds' noise breaks it into
    /// lengths: from a quarter of this to nearly twice it.
    /// </summary>
    public float Lane { get; init; } = 6;

    /// <summary>The dust in the dark clouds at their thickest, where the matter is 1.</summary>
    public float Clouds { get; init; } = 6;

    /// <summary>The size of the dark clouds, in sector edges.</summary>
    public float CloudSectors { get; init; } = 10;

    /// <summary>The clouds' noise, 0 to 1, under which there is no dark cloud: higher, fewer and smaller clouds.</summary>
    public float CloudThreshold { get; init; } = 0.5f;

    /// <summary>
    /// How far inside an arm's crest its dust lane lies, in radians of <c>GalaxyShape.ArmPhase</c>: positive is
    /// toward the core.
    /// </summary>
    public float LaneShift { get; init; } = 0.6f;

    /// <summary>How narrow the lane is: the power the arm's profile is raised to.</summary>
    public float LanePower { get; init; } = 8;

    /// <summary>The breadth of the dust's filaments, in sector edges.</summary>
    public float FilamentSectors { get; init; } = 5;

    /// <summary>How much of the dust is drawn into filaments: 0 none, 1 all of it.</summary>
    public float Filaments { get; init; } = 0.8f;

    /// <summary>How sharp the filaments are: the power their ridges are raised to.</summary>
    public float FilamentPower { get; init; } = 2;

    /// <summary>
    /// The distance, in sector edges, by which the dust has come in in full, from the galaxy's
    /// <see cref="SkyGalaxyLook.NearFromSectors"/>; never nearer than its <see cref="SkyGalaxyLook.NearToSectors"/>. A
    /// line of sight a few degrees off the plane leaves the thin layer within a few sectors, so the dust that near is
    /// what darkens the sky above and below the band: let in at full, each table cell of it stood as a dark column
    /// across the whole band.
    /// </summary>
    public float NearSectors { get; init; } = 24;

    /// <summary>
    /// The size, in sector edges, of the puffs the thin layer is made of: over that length its middle rises and falls
    /// by <see cref="PuffLiftSectors"/> and it swells and thins by <see cref="PuffSpread"/>, so a cloud of dust or of
    /// young stars has a top and a bottom of its own rather than standing as a column of the layer's height.
    /// </summary>
    public float PuffSectors { get; init; } = 3;

    /// <summary>How far the middle of the thin layer rises and falls from puff to puff, in sector edges.</summary>
    public float PuffLiftSectors { get; init; }

    /// <summary>
    /// How much the thin layer swells and thins from puff to puff: its thickness is multiplied by a figure between
    /// e to the minus this and e to this. The matter of a column is kept; a swollen puff is only more spread out.
    /// </summary>
    public float PuffSpread { get; init; }

    /// <summary>
    /// How much more the dust dims blue light than the mean, and red light less: 0 grey dust, 0.5 a third of the
    /// red's depth again for the blue. Light seen through dust is redder, as starlight through real dust is, so the
    /// edges of a dark lane are warm rather than grey.
    /// </summary>
    public float Reddening { get; init; }
}

/// <summary>
/// How the disc's light breaks up. Every field is noise keyed by the galaxy's seed and evaluated in the galaxy's own
/// plane, in sector edges from its centre, so it is the same from wherever it is seen and for every player.
/// </summary>
internal sealed class SkyStructureLook
{
    /// <summary>How far every field is pushed about, in sector edges, so that no field shows the lattice it is made on.</summary>
    public float WarpSectors { get; init; } = 6;

    /// <summary>The length over which that push changes, in sector edges.</summary>
    public float WarpScaleSectors { get; init; } = 30;

    /// <summary>How far the arms' crests, where the young stars and the dust lanes are, wander off the arms' line.</summary>
    public float ArmWarpSectors { get; init; } = 4;

    /// <summary>The size of the largest star clouds, in sector edges; each smaller octave is half of it.</summary>
    public float CloudSectors { get; init; } = 24;

    /// <summary>
    /// The share of the stars' light (all but the young stars') that lies in the thin layer about the dust; the rest
    /// is the thick disc, which reaches as far from the plane as the shape's own layers do.
    /// </summary>
    public float ThinShare { get; init; } = 0.5f;

    /// <summary>
    /// The thickness of the thin layer's stars, as a share of the disc's. Thicker than the dust's layer, so that
    /// along the plane the dust hides the far stars and leaves a dark lane down the middle of the band with their
    /// light on either side, rather than a bright line where all of them crowd together.
    /// </summary>
    public float ThinThickness { get; init; } = 0.15f;

    /// <summary>How much the star clouds of the thin layer stand out from the gaps between them: 0 an even layer.</summary>
    public float CloudContrast { get; init; } = 1f;

    /// <summary>How much the same clouds show in the thick disc: 0 an even disc.</summary>
    public float ThickCloudContrast { get; init; } = 0.3f;

    /// <summary>The young stars' light along an arm's crest, against the old stars' light where the matter is 1.</summary>
    public float Young { get; init; } = 0.6f;

    /// <summary>The share of the young stars' light spread along a crest; the rest gathers in knots.</summary>
    public float YoungBase { get; init; } = 0.25f;

    /// <summary>How narrow an arm's crest is: the power its profile is raised to.</summary>
    public float CrestPower { get; init; } = 6;

    /// <summary>The size of the knots of young stars, in sector edges.</summary>
    public float KnotSectors { get; init; } = 6;

    /// <summary>The knot noise under which there is no knot, 0 to 1.</summary>
    public float KnotThreshold { get; init; } = 0.5f;

    /// <summary>How bright a knot is at the knot noise's top.</summary>
    public float KnotGain { get; init; } = 4;

    /// <summary>The glowing gas's light round the brightest knots, against the young stars'.</summary>
    public float Glow { get; init; } = 0.6f;

    /// <summary>The knot noise under which no gas glows: above <see cref="KnotThreshold"/>, so only the brightest knots glow.</summary>
    public float GlowThreshold { get; init; } = 0.66f;

    /// <summary>The share of the old stars' light that is warm midway between two arms.</summary>
    public float InterArmWarmth { get; init; } = 0.5f;

    /// <summary>The size of the warmer and cooler regions of the disc, in sector edges.</summary>
    public float WarmSectors { get; init; } = 60;

    /// <summary>How much those regions differ: 0 not at all.</summary>
    public float WarmPatchiness { get; init; } = 0.6f;
}

/// <summary>The bulge: old stars in a flattened ball round the core, so the core stands above and below the band.</summary>
internal sealed class SkyBulgeLook
{
    /// <summary>The ball's radius, where its light has fallen to a share of 1/e of its middle's, in disc radii.</summary>
    public float Radius { get; init; } = 0.1f;

    /// <summary>Its height against its breadth.</summary>
    public float Flattening { get; init; } = 0.6f;

    /// <summary>Its light at the middle, against the disc's where the matter is 1.</summary>
    public float Brightness { get; init; } = 0.5f;

    /// <summary>How many radii out the ball is followed; beyond it its light is taken as none.</summary>
    public float Reach { get; init; } = 2.2f;
}

/// <summary>
/// The unresolved stars of the far galaxy: the sky shader scatters a share of the baked light into points, one a
/// cell of a fixed lattice on the sky, so the band reads as countless stars rather than a smooth glow. The lattice
/// is fixed to the galaxy's axes and never moves with the camera.
/// </summary>
internal sealed class SkyGrainLook
{
    /// <summary>The side of a cell of the lattice, in degrees of sky.</summary>
    public float CellDegrees { get; init; } = 0.2f;

    /// <summary>The share of the baked light gathered into points; the rest stays a smooth glow.</summary>
    public float Share { get; init; } = 0.6f;

    /// <summary>The sigma of a point, in pixels.</summary>
    public float SigmaPixels { get; init; } = 0.6f;

    /// <summary>
    /// How unequal the points are: 0 all alike, nearer 1 a few far brighter than the rest. A point's brightness
    /// against the mean is (1 - spread) times a draw of 1/4096 to 1 to the power -spread, so the brightest is
    /// 4096 to the spread times (1 - spread): 59 at 0.6.
    /// </summary>
    public float Spread { get; init; } = 0.6f;

    /// <summary>
    /// The baked light (its luminance) at which every cell holds its point. Where the band is fainter, fewer cells
    /// hold one, in proportion, and each of those as bright as at this light: a faint stretch of sky is fewer stars,
    /// not dimmer ones, so the grain follows the band rather than lying over it as an even field of dots.
    /// </summary>
    public float FullLight { get; init; } = 1f;

    /// <summary>The fewest cells that hold a point, as a share, however faint the light: it keeps a point from being a lone flash.</summary>
    public float Least { get; init; } = 0.02f;

    /// <summary>
    /// The power of the light (over <see cref="FullLight"/>) that the share of cells holding a point follows: 1 every
    /// point as bright wherever it is, under 1 the points of a faint stretch fainter too, so the dim sky beside the
    /// band is not sprinkled with points as bright as the band's.
    /// </summary>
    public float Power { get; init; } = 1f;

    /// <summary>Cells of the lattice along a cube face's side, as the sky shader reads it.</summary>
    public float CellsPerFace => 90f / CellDegrees;
}

/// <summary>
/// The stars drawn as points: each is the star of one sector, at its own place inside that sector. A star's brightness on screen
/// is its own (class, luminosity, how much matter its sector has) divided by its distance in sector edges to the power
/// <see cref="Falloff"/>, less <see cref="Cutoff"/>; a star at or under the cutoff is not drawn.
/// </summary>
internal sealed class SkyStarLook
{
    /// <summary>The most stars kept; the faintest are left out first.</summary>
    public int Max { get; init; } = 6000;

    /// <summary>How many sectors out, on every axis, stars are looked for.</summary>
    public int SearchSectors { get; init; } = 40;

    /// <summary>
    /// How far, in sector edges, the camera may be from the middle of the sector a set of stars was made for while
    /// every star it can see is still in the set.
    /// </summary>
    public float MarginSectors { get; init; } = 1.5f;

    public float Falloff { get; init; } = 1.5f;

    public float Cutoff { get; init; } = 0.06f;

    /// <summary>Multiplies every star's own brightness.</summary>
    public float Brightness { get; init; } = 2.2f;

    /// <summary>The brightest a star is drawn.</summary>
    public float MaxBrightness { get; init; } = 7;

    /// <summary>A star nearer than this many sector edges is as bright as one at it.</summary>
    public float NearestSectors { get; init; } = 0.6f;

    /// <summary>
    /// The light a star is drawn with is this times its shown brightness to <see cref="LightPower"/>. Eyes see stars
    /// by magnitude: shown as their brightness, the many faint ones would be invisible and the few bright ones white
    /// blots.
    /// </summary>
    public float Light { get; init; } = 1.4f;

    /// <summary>The power the shown brightness is raised to; under 1 lifts the faint stars toward the bright.</summary>
    public float LightPower { get; init; } = 0.5f;

    /// <summary>The sigma of a star's sharp core, in pixels: a point, whatever the star's size.</summary>
    public float CorePixels { get; init; } = 0.7f;

    /// <summary>How bright a star's soft halo is beside its core; the halo fills the star's size, brightest at its middle.</summary>
    public float Halo { get; init; } = 0.06f;

    /// <summary>
    /// How much of its class's colour a star is drawn with: 0 every star white, 1 the class's colour itself. The
    /// colour stays the class's (what the map shows); a star of the sky only hints at it, as stars do to the eye.
    /// </summary>
    public float Saturation { get; init; } = 1f;

    /// <summary>The size of the faintest star, in pixels: half the side of the square it is drawn in.</summary>
    public float SizePixels { get; init; } = 2.5f;

    /// <summary>Pixels a star gains for each unit of the light it is drawn with.</summary>
    public float SizeGainPixels { get; init; } = 2.5f;

    public float MaxSizePixels { get; init; } = 4.2f;

    /// <summary>The share of its brightness a star keeps in a sector with no matter at all.</summary>
    public float VoidShare { get; init; } = 0.05f;

    /// <summary>The matter (<c>Galaxy.MatterAt</c>) at and above which a sector's star has its full brightness.</summary>
    public float FullMatter { get; init; } = 0.2f;

    /// <summary>How unequal stars of one class are: 0 all alike, larger a few far brighter than the rest.</summary>
    public float LuminositySpread { get; init; } = 0.75f;

    /// <summary>The most a star outshines an ordinary one of its class.</summary>
    public float LuminosityMax { get; init; } = 300;

    /// <summary>
    /// The star of the sector the camera is in is the sun, drawn by the background, so its point is hidden; it fades
    /// in over this many sector edges once the camera has left the sector.
    /// </summary>
    public float OwnSectorFade { get; init; } = 0.12f;

    /// <summary>
    /// How far from its sector's middle a star may be along each axis, in sector edges: 0 puts every star at the
    /// middle, in rows; under a half keeps it inside its sector.
    /// </summary>
    public float Scatter { get; init; } = 0.4f;

    /// <summary>
    /// Stars are looked for only <see cref="SearchSectors"/> out, and the brightest would show from farther. So a
    /// star fades out with distance from this share of <see cref="Horizon"/> and is gone at it; none appears at once
    /// when a new set is taken.
    /// </summary>
    public float HorizonShare { get; init; } = 0.7f;

    /// <summary>
    /// The distance in sector edges within which a set holds every star that could show, wherever within the margin
    /// the camera is and wherever in its sector a star is.
    /// </summary>
    public float Horizon => SearchSectors - MarginSectors - Scatter * 1.7321f;

    /// <summary>The distance in sector edges from which a star fades out toward <see cref="Horizon"/>.</summary>
    public float HorizonStart => Horizon * HorizonShare;

    /// <summary>Brightness by the star class's name; a class not listed has 1.</summary>
    public Dictionary<string, float> Classes { get; init; } = [];

    /// <summary>The brightness of a class by name.</summary>
    public float ClassBrightness(string name) => Classes.TryGetValue(name, out var brightness) ? brightness : 1f;
}
