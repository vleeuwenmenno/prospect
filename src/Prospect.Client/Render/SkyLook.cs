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
        if (!Color(galaxy.ArmColor) || !Color(galaxy.CoreColor))
            throw new InvalidDataException($"{path}: galaxy.armColor and galaxy.coreColor are three values of 0 to 4");
        if (!(galaxy.CoreRadius is >= 0.01f and <= 1.25f) || !(galaxy.SlabThicknesses is >= 1 and <= 6))
            throw new InvalidDataException($"{path}: galaxy.coreRadius is 0.01 to 1.25, galaxy.slabThicknesses 1 to 6");
        if (!(galaxy.FirstStepSectors is >= 0.05f and <= 16) || !(galaxy.StepGrowth is >= 1 and <= 1.5f) || galaxy.MaxSteps is < 8 or > 512)
            throw new InvalidDataException($"{path}: galaxy.firstStepSectors is 0.05 to 16, galaxy.stepGrowth 1 to 1.5, galaxy.maxSteps 8 to 512");
        if (galaxy.TableSize is < 64 or > 2048)
            throw new InvalidDataException($"{path}: galaxy.tableSize is 64 to 2048");
        var exposure = galaxy.Exposure;
        if (exposure.Samples is < 64 or > SkyExposureLook.MaxSamples || !(exposure.BrightestShare is > 0 and <= 0.5f) || !(exposure.Least is > 0 and <= 1000))
            throw new InvalidDataException($"{path}: galaxy.exposure: samples is 64 to {SkyExposureLook.MaxSamples}, brightestShare above 0 to 0.5, least above 0 to 1000");
        if (!(exposure.Black is > 0 and <= 1) || !(exposure.White > exposure.Black * 2f && exposure.White <= 100) || !(exposure.Curve is >= 0.5f and <= 6))
            throw new InvalidDataException($"{path}: galaxy.exposure: black is above 0 to 1, white more than twice black to 100, curve 0.5 to 6");
        var dust = galaxy.Dust;
        if (!(dust.Opacity is >= 0 and <= 10) || !(dust.Thickness is >= 0.02f and <= 2) || !(dust.PatchSectors is >= 0.5f and <= 200) || !(dust.Patchiness is >= 0 and <= 1))
            throw new InvalidDataException($"{path}: galaxy.dust: opacity is 0 to 10, thickness 0.02 to 2, patchSectors 0.5 to 200, patchiness 0 to 1");
        if (!(dust.WarpSectors is >= 0 and <= 20) || !(dust.WarpScaleSectors is >= 1 and <= 400))
            throw new InvalidDataException($"{path}: galaxy.dust: warpSectors is 0 to 20, warpScaleSectors 1 to 400");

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

    /// <summary>The colour of the disc and its arms.</summary>
    public float[] ArmColor { get; init; } = [0.52f, 0.66f, 1f];

    /// <summary>The colour at the core.</summary>
    public float[] CoreColor { get; init; } = [1f, 0.86f, 0.62f];

    /// <summary>Where the core's colour has given way to the arms', in disc radii from the centre.</summary>
    public float CoreRadius { get; init; } = 0.3f;

    /// <summary>How many disc thicknesses above and below the plane a line of sight is followed.</summary>
    public float SlabThicknesses { get; init; } = 3;

    /// <summary>The first step along a line of sight, in sector edges; each later step is <see cref="StepGrowth"/> times longer.</summary>
    public float FirstStepSectors { get; init; } = 0.4f;

    public float StepGrowth { get; init; } = 1.07f;

    /// <summary>The most steps along one line of sight.</summary>
    public int MaxSteps { get; init; } = 96;

    /// <summary>Cells along a side of the table the galaxy's plane density is kept in while baking.</summary>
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
}

/// <summary>Dust in the disc: a thinner layer than the stars that dims what lies behind it.</summary>
internal sealed class SkyDustLook
{
    /// <summary>How much a sector edge of path dims the light behind it where the galaxy's matter is 1.</summary>
    public float Opacity { get; init; } = 0.03f;

    /// <summary>The dust layer's thickness as a share of the disc's.</summary>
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

    /// <summary>How bright a star's soft halo is beside its core; the halo fills the star's size.</summary>
    public float Halo { get; init; } = 0.06f;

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
