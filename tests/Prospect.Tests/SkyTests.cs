using System.Numerics;
using System.Runtime.InteropServices;
using Prospect.Client.Render;
using Prospect.Client.World;
using Prospect.Engine.IO;
using Prospect.Engine.Jobs;
using Prospect.Game;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// The sky without a GPU: the far galaxy's bake is a pure function of the galaxy and the place it is seen from and
/// shows the galaxy's own shape, a star of the sky is the star of the sector it lies in, the look file is checked,
/// and what the frame does to keep the sky current takes no memory. No GLSL runs here.
/// </summary>
public sealed class SkyTests
{
    private const ulong DefaultSeed = 0x50524F5350454354;

    private static readonly GameContent Content = GameContent.Load();
    private static readonly SkyLook Look = SkyLook.Load();

    private static Galaxy Galaxy(ulong seed = DefaultSeed) => Content.Galaxy.WithSeed(seed);

    private static float[] ClassBrightness(Galaxy galaxy, SkyLook look)
    {
        var classes = new float[galaxy.StarClasses.Length];
        for (var i = 0; i < classes.Length; i++)
            classes[i] = look.Stars.ClassBrightness(galaxy.StarClasses[i].Name);
        return classes;
    }

    private static GalaxyDensityTable Table(Galaxy galaxy, int size = 256)
    {
        var table = new GalaxyDensityTable(size);
        table.Build(galaxy.Shape, galaxy.Seed, Look.Galaxy);
        return table;
    }

    private static string Shader(string name) => File.ReadAllText(AppPaths.Asset(Path.Combine("shaders", name)));

    /// <summary>A copy of the shipped look with some of its lines replaced, loaded through the real loader.</summary>
    private static SkyLook LookWith(params (string Old, string New)[] changes)
    {
        var text = File.ReadAllText(AppPaths.Content("visuals", "sky.json"));
        foreach (var (old, replacement) in changes)
        {
            Assert.Contains(old, text);
            text = text.Replace(old, replacement);
        }

        var path = Path.Combine(Path.GetTempPath(), "prospect-sky-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(path, text);
            return SkyLook.Load(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TheShippedLookLoadsAndNamesEveryStarClass()
    {
        var galaxy = Galaxy();
        Assert.True(Look.Stars.Max <= SkyLook.StarCapacity);
        // A class the look does not name would silently take brightness 1: the shipped file names them all.
        foreach (var star in galaxy.StarClasses)
            Assert.True(Look.Stars.Classes.ContainsKey(star.Name), $"sky.json gives no brightness for the star class '{star.Name}'");
        // A set must be asked for and taken over before the camera can leave what the old one holds: the middle of
        // the sector the camera is in is at most 0.87 sector edges away.
        Assert.True(Look.Stars.MarginSectors > 0.87f + 0.25f);
        Assert.True(Look.Stars.Scatter < 0.5f);
        Assert.True(Look.Stars.HorizonStart < Look.Stars.Horizon);

        // In the densest space, the core, every star that could show still fits: nowhere is a faint star left out
        // of one set and kept in the next, which would make it appear at once.
        var classes = ClassBrightness(galaxy, Look);
        var core = new SectorCoord((int)galaxy.Shape.Center.X, (int)galaxy.Shape.Center.Y, (int)galaxy.Shape.Center.Z);
        var room = new StarInstance[Look.Stars.Max * 4];
        var held = SkyStarBake.Build(galaxy, Look.Stars, classes, core, room, new float[SkyStarBake.ColumnCount(Look.Stars)], new int[SkyStarBake.Ranks]);
        Assert.InRange(held, 1000, Look.Stars.Max);
    }

    [Fact]
    public void LookValuesOutOfRangeAreRefused()
    {
        foreach (var (old, bad) in new[]
        {
            ("\"faceSize\": 384", "\"faceSize\": 8"),
            ("\"rebakeSectors\": 0.5", "\"rebakeSectors\": 0"),
            ("\"fadeSeconds\": 1.5", "\"fadeSeconds\": -1"),
            ("\"armColor\": [0.52, 0.66, 1.0]", "\"armColor\": [0.52, 0.66]"),
            ("\"stepGrowth\": 1.08", "\"stepGrowth\": 0.9"),
            ("\"maxSteps\": 96", "\"maxSteps\": 2"),
            ("\"tableSize\": 1024", "\"tableSize\": 16"),
            ("\"samples\": 2048", "\"samples\": 8"),
            ("\"brightestShare\": 0.01", "\"brightestShare\": 0"),
            ("\"least\": 2", "\"least\": 0"),
            ("\"black\": 0.07", "\"black\": 0"),
            ("\"white\": 2.5", "\"white\": 0.1"),
            ("\"curve\": 3", "\"curve\": 9"),
            ("\"warpScaleSectors\": 40", "\"warpScaleSectors\": 0"),
            ("\"max\": 8000", "\"max\": 100000"),
            ("\"searchSectors\": 40", "\"searchSectors\": 3"),
            ("\"marginSectors\": 1.5", "\"marginSectors\": 0.5"),
            ("\"cutoff\": 0.14", "\"cutoff\": 0"),
            ("\"ownSectorFade\": 0.12", "\"ownSectorFade\": 0"),
            ("\"scatter\": 0.4", "\"scatter\": 0.5"),
            ("\"horizonShare\": 0.7", "\"horizonShare\": 1"),
            ("\"Blue giant\": 2.6", "\"Blue giant\": -1"),
        })
            Assert.Throws<InvalidDataException>(() => LookWith((old, bad)));
        Assert.Throws<InvalidDataException>(() => LookWith(("\"cube\": {", "\"cube\": [")));
    }

    [Fact]
    public void ACubeFaceIsWhereVulkanReadsItsDirection()
    {
        // The middles of the faces, in Vulkan's order.
        var axes = new[] { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ };
        for (var face = 0; face < SkyCube.Faces; face++)
        {
            Assert.Equal(axes[face], SkyCube.Direction(face, 0, 0));
            for (var t = -0.9f; t < 1f; t += 0.3f)
                for (var s = -0.9f; s < 1f; s += 0.3f)
                {
                    var (found, fs, ft) = SkyCube.Locate(SkyCube.Direction(face, s, t) * 3.7f);
                    Assert.Equal(face, found);
                    Assert.Equal(s, fs, 5);
                    Assert.Equal(t, ft, 5);
                }
        }

        // Vulkan's table for the +X face: s is -z and t is -y, so a direction a little toward -z and -y falls in a
        // column and a row past the middle.
        var (plusX, column, row) = SkyCube.Texel(new Vector3(1f, -0.5f, -0.5f), 64);
        Assert.Equal((0, 48, 48), (plusX, column, row));
    }

    [Fact]
    public void TheTableIsTheShapeTheMapShows()
    {
        var galaxy = Galaxy();
        var shape = galaxy.Shape;
        var table = Table(galaxy, 1024);
        var random = new Random(7);
        for (var i = 0; i < 4000; i++)
        {
            var x = shape.Center.X + (random.NextSingle() * 2f - 1f) * shape.Radius * 1.3f;
            var z = shape.Center.Z + (random.NextSingle() * 2f - 1f) * shape.Radius * 1.3f;
            Assert.Equal(shape.Density(x, z), table.Density(x - shape.Center.X, z - shape.Center.Z), 0.03f);
        }

        for (var height = 0f; height < table.SlabHeight * 0.95f; height += 0.37f)
            Assert.Equal(shape.LayerFalloff(shape.Center.Y + height), table.Falloff(height), 0.002f);
        Assert.Equal(0f, table.Falloff(table.SlabHeight * 1.01f));
        // Averaged over a stretch, the thinning is what its heights add up to; over no stretch it is the thinning there.
        Assert.Equal(table.Falloff(3f), table.Between(3f, 3f), 1e-4f);
        var sum = 0f;
        for (var i = 0; i < 200; i++)
            sum += table.Falloff(MathF.Abs(-4f + (i + 0.5f) * 0.05f));
        Assert.Equal(sum / 200f, table.Between(-4f, 6f), 0.002f);
        Assert.Equal(table.Between(-4f, 6f), table.Between(6f, -4f), 1e-6f);
    }

    [Fact]
    public void LayerFalloffBetweenLayersAndTheStarClassAloneAgreeWithWhatTheMapReads()
    {
        var galaxy = Galaxy();
        for (var y = -12; y <= 12; y++)
            Assert.Equal(BitConverter.SingleToInt32Bits(galaxy.Shape.LayerFalloff(y)), BitConverter.SingleToInt32Bits(galaxy.Shape.LayerFalloff((float)y)));
        var random = new Random(11);
        for (var i = 0; i < 3000; i++)
        {
            var sector = new SectorCoord(random.Next(-600, 400), random.Next(-8, 9), random.Next(-400, 600));
            Assert.Equal(galaxy.Summarize(sector).StarClass, galaxy.StarClassOf(sector));
        }
    }

    [Fact]
    public void TheBakeIsAPureFunctionOfTheGalaxyAndThePlace()
    {
        const int Size = 40;
        var galaxy = Galaxy();
        var here = new Double3(0.3, 0.1, -0.2);
        var first = new Half[SkyCube.Faces * Size * Size * GalaxySkyBake.Channels];
        var second = new Half[first.Length];
        var moved = new Half[first.Length];
        var other = new Half[first.Length];
        Bake(Table(galaxy), galaxy, here, first);
        // A table of its own, built again: nothing is carried from one bake to the next.
        Bake(Table(galaxy), galaxy, here, second);
        Bake(Table(galaxy), galaxy, new Double3(30.3, 0.1, -0.2), moved);
        var seeded = Galaxy(42);
        Bake(Table(seeded), seeded, here, other);

        Assert.True(MemoryMarshal.AsBytes<Half>(first).SequenceEqual(MemoryMarshal.AsBytes<Half>(second)));
        Assert.False(MemoryMarshal.AsBytes<Half>(first).SequenceEqual(MemoryMarshal.AsBytes<Half>(moved)));
        // Another seed has other dust.
        Assert.False(MemoryMarshal.AsBytes<Half>(first).SequenceEqual(MemoryMarshal.AsBytes<Half>(other)));
        foreach (var value in first)
            Assert.True(float.IsFinite((float)value) && (float)value >= 0f);

        static void Bake(GalaxyDensityTable table, Galaxy galaxy, Double3 camera, Half[] texels)
        {
            var reference = GalaxySkyBake.Reference(table, galaxy.Shape, Look.Galaxy, camera, new float[Look.Galaxy.Exposure.Samples]);
            for (var face = 0; face < SkyCube.Faces; face++)
                GalaxySkyBake.Face(table, galaxy.Shape, Look.Galaxy, camera, reference, face, Size, texels.AsSpan(face * Size * Size * GalaxySkyBake.Channels, Size * Size * GalaxySkyBake.Channels));
        }
    }

    [Fact]
    public void TheBandIsTheGalaxySeenFromWhereTheCameraIs()
    {
        var galaxy = Galaxy();
        var shape = galaxy.Shape;
        var table = Table(galaxy, 512);
        var look = LookWith(("\"opacity\": 0.045", "\"opacity\": 0"));

        float Light(Vector3 eyeFromCentre, Vector3 direction)
        {
            var (arm, core) = GalaxySkyBake.Gather(table, shape, look.Galaxy, eyeFromCentre, Vector3.Normalize(direction));
            return arm + core;
        }

        // Inside the disc, half way out: a band along the plane, brightest toward the core, next to nothing at the poles.
        var inside = new Vector3(shape.Radius * 0.45f, 0f, 0f);
        var toCore = Light(inside, -Vector3.UnitX);
        var outward = Light(inside, Vector3.UnitX);
        var up = Light(inside, Vector3.UnitY);
        Assert.True(toCore > outward * 2f, $"toward the core {toCore}, outward {outward}");
        Assert.True(outward > up * 2f, $"outward {outward}, up {up}");
        Assert.True(up > 0f);

        // Inside an arm the sky near the plane is brighter than between two arms at the same distance from the core:
        // the light of the matter around the camera, seen a little off the plane where far matter does not reach.
        var (armAngle, gapAngle) = (0f, 0f);
        var (most, least) = (float.MinValue, float.MaxValue);
        for (var degrees = 0; degrees < 360; degrees += 2)
        {
            var angle = degrees * MathF.PI / 180f;
            var density = shape.Density(shape.Center.X + MathF.Cos(angle) * shape.Radius * 0.45f, shape.Center.Z + MathF.Sin(angle) * shape.Radius * 0.45f);
            if (density > most)
                (most, armAngle) = (density, angle);
            if (density < least)
                (least, gapAngle) = (density, angle);
        }

        var lifted = Vector3.Normalize(new Vector3(0f, 0.5f, 0f));
        float Around(float angle)
        {
            var eye = new Vector3(MathF.Cos(angle), 0f, MathF.Sin(angle)) * shape.Radius * 0.45f;
            var sum = 0f;
            for (var turn = 0; turn < 8; turn++)
                sum += Light(eye, new Vector3(MathF.Cos(turn * MathF.PI / 4f), 0.5f, MathF.Sin(turn * MathF.PI / 4f)));
            return sum;
        }

        Assert.True(Around(armAngle) > Around(gapAngle) * 2f, $"in an arm {Around(armAngle)}, between arms {Around(gapAngle)}");
        Assert.True(lifted.Y > 0f);

        // Above the disc the galaxy lies below: nothing overhead, the spiral underfoot.
        var above = new Vector3(shape.Radius * 0.3f, shape.Thickness * 8f, 0f);
        Assert.Equal(0f, Light(above, Vector3.UnitY));
        Assert.Equal(0f, Light(above, Vector3.UnitX));
        Assert.True(Light(above, -Vector3.UnitY) > 0f);
        Assert.True(Light(above, new Vector3(-1f, -0.2f, 0f)) > 0f);

        // At the rim half the sky is empty.
        var rim = new Vector3(shape.Radius * 1.2f, 0f, 0f);
        Assert.True(Light(rim, -Vector3.UnitX) > 0f);
        Assert.True(Light(rim, Vector3.UnitX) < Light(rim, -Vector3.UnitX) * 0.01f);
        Assert.True(Light(rim, new Vector3(1f, 0f, 1f)) < Light(rim, -Vector3.UnitX) * 0.01f);
        // And from outside the galaxy altogether, only the way toward it holds anything.
        var beyond = new Vector3(shape.Radius * 2f, 0f, 0f);
        Assert.Equal(0f, Light(beyond, Vector3.UnitX));
        Assert.True(Light(beyond, -Vector3.UnitX) > 0f);
    }

    [Fact]
    public void TheSkyIsShownAgainstItsOwnBrightness()
    {
        const int Size = 32;
        var galaxy = Galaxy();
        var table = Table(galaxy, 512);
        var samples = new float[Look.Galaxy.Exposure.Samples];
        var home = new Double3(0, 0, 0);
        var above = new Double3(0, 150, 0);
        var inside = GalaxySkyBake.Reference(table, galaxy.Shape, Look.Galaxy, home, samples);
        var over = GalaxySkyBake.Reference(table, galaxy.Shape, Look.Galaxy, above, samples);
        // From inside the band toward the core is far brighter than anything seen from above the disc.
        Assert.True(inside > over * 2f, $"inside {inside}, above {over}");
        // The directions are fixed, so half a sector of travel (a rebake) barely moves it.
        var moved = GalaxySkyBake.Reference(table, galaxy.Shape, Look.Galaxy, new Double3(0.5, 0, 0), samples);
        Assert.True(MathF.Abs(moved - inside) < inside * 0.1f, $"{inside} then {moved}");
        // Far from the galaxy there is nearly nothing to adapt to, and the sky is not brought up past the least.
        Assert.Equal(Look.Galaxy.Exposure.Least, GalaxySkyBake.Reference(table, galaxy.Shape, Look.Galaxy, new Double3(0, 3000, 0), samples));

        var texels = new Half[Size * Size * GalaxySkyBake.Channels];
        float Brightest(Double3 camera, float reference, int face)
        {
            GalaxySkyBake.Face(table, galaxy.Shape, Look.Galaxy, camera, reference, face, Size, texels);
            var most = 0f;
            for (var i = 0; i < texels.Length; i++)
                if (i % GalaxySkyBake.Channels < 3)
                    most = MathF.Max(most, (float)texels[i]);
            return most;
        }

        // Inside the disc, straight up is dark: the band has dark sky beside it. Toward the band it is bright.
        var up = Brightest(home, inside, 2);
        Assert.True(up < Look.Galaxy.Brightness * 0.02f, $"up {up}");
        var band = MathF.Max(MathF.Max(Brightest(home, inside, 0), Brightest(home, inside, 1)),
            MathF.Max(Brightest(home, inside, 4), Brightest(home, inside, 5)));
        Assert.True(band > Look.Galaxy.Brightness * 0.5f, $"band {band}");
        // From above, looking down, the disc is lit as brightly as the band is from inside.
        var down = Brightest(above, over, 3);
        Assert.True(down > Look.Galaxy.Brightness * 0.3f, $"down {down}");
    }

    [Fact]
    public void DustDimsTheBandAndNothingElse()
    {
        var galaxy = Galaxy();
        var shape = galaxy.Shape;
        var table = Table(galaxy, 512);
        var clear = LookWith(("\"opacity\": 0.045", "\"opacity\": 0"));
        var eye = new Vector3(shape.Radius * 0.45f, 0f, 0f);
        var along = Vector3.Normalize(new Vector3(-1f, 0.002f, 0.1f));
        var (dustyArm, dustyCore) = GalaxySkyBake.Gather(table, shape, Look.Galaxy, eye, along);
        var (clearArm, clearCore) = GalaxySkyBake.Gather(table, shape, clear.Galaxy, eye, along);
        Assert.True(dustyArm + dustyCore < (clearArm + clearCore) * 0.9f);
        var (dustyUp, _) = GalaxySkyBake.Gather(table, shape, Look.Galaxy, eye + new Vector3(0, shape.Thickness, 0), Vector3.UnitY);
        var (clearUp, _) = GalaxySkyBake.Gather(table, shape, clear.Galaxy, eye + new Vector3(0, shape.Thickness, 0), Vector3.UnitY);
        Assert.Equal(clearUp, dustyUp, 1e-5f);
    }

    [Fact]
    public void AStarOfTheSkyIsTheStarOfTheSectorItLiesIn()
    {
        var galaxy = Galaxy();
        var look = Look.Stars;
        var classes = ClassBrightness(galaxy, Look);
        var origin = new SectorCoord(3, -1, 7);
        var stars = new StarInstance[look.Max];
        var count = SkyStarBake.Build(galaxy, look, classes, origin, stars, new float[SkyStarBake.ColumnCount(look)], new int[SkyStarBake.Ranks]);
        Assert.InRange(count, 200, look.Max);

        var size = (float)galaxy.SectorSize;
        var seen = new HashSet<SectorCoord>();
        var camera = galaxy.CenterOf(origin) + new Vector3(0.21f, -0.4f, 0.33f) * size;
        var colours = new HashSet<Vector3>();
        for (var i = 0; i < count; i++)
        {
            var star = stars[i];
            var offset = new Vector3(star.PositionBrightness.X, star.PositionBrightness.Y, star.PositionBrightness.Z);
            var place = galaxy.CenterOf(origin) + offset;
            // The sector the star is in: the map shows this sector's star in this class's colour.
            var sector = galaxy.SectorOf(place);
            Assert.True(seen.Add(sector), "two stars of the sky lie in one sector");
            var summary = galaxy.Summarize(sector);
            var colour = galaxy.StarClasses[summary.StarClass].Color;
            Assert.Equal(colour, new Vector3(star.Color.X, star.Color.Y, star.Color.Z));
            colours.Add(colour);

            // Well inside its sector, so the sector that lies the way the star is seen is the star's own: a point
            // on the line of sight at the star's distance is in it.
            var fromCentre = place - galaxy.CenterOf(sector);
            Assert.True(Math.Max(Math.Abs(fromCentre.X), Math.Max(Math.Abs(fromCentre.Y), Math.Abs(fromCentre.Z))) <= look.Scatter * size * 1.001);
            Assert.Equal(SkyStarBake.Place(galaxy, look, sector) * size, new Vector3((float)fromCentre.X, (float)fromCentre.Y, (float)fromCentre.Z), new Tolerance(size * 1e-4f));
            var away = place - camera;
            var direction = new Double3(away.X / away.Length, away.Y / away.Length, away.Z / away.Length);
            Assert.Equal(sector, galaxy.SectorOf(camera + direction * away.Length));

            Assert.Equal(SkyStarBake.Brightness(galaxy, look, classes, sector, galaxy.MatterAt(sector)), star.PositionBrightness.W, 1e-4f * star.PositionBrightness.W + 1e-6f);
        }

        // Class colours, not one colour: the home region has several classes among a few thousand stars.
        Assert.True(colours.Count >= 3);
    }

    [Fact]
    public void ASetHoldsEveryStarThatShowsFromWithinItsMargin()
    {
        var galaxy = Galaxy();
        // Room for all of them, so none is left out for being faint.
        var all = LookWith(("\"max\": 8000", "\"max\": " + SkyLook.StarCapacity));
        var look = all.Stars;
        var classes = ClassBrightness(galaxy, all);
        var origin = new SectorCoord(-34, 0, -38);
        var stars = new StarInstance[look.Max];
        var count = SkyStarBake.Build(galaxy, look, classes, origin, stars, new float[SkyStarBake.ColumnCount(look)], new int[SkyStarBake.Ranks]);
        // With twice the room it holds no more: none was left out for being faint.
        Assert.Equal(count, SkyStarBake.Build(galaxy, look, classes, origin, new StarInstance[look.Max * 2], new float[SkyStarBake.ColumnCount(look)], new int[SkyStarBake.Ranks]));

        var size = (float)galaxy.SectorSize;
        var held = new HashSet<SectorCoord>();
        for (var i = 0; i < count; i++)
            held.Add(galaxy.SectorOf(galaxy.CenterOf(origin) + new Vector3(stars[i].PositionBrightness.X, stars[i].PositionBrightness.Y, stars[i].PositionBrightness.Z)));

        // Cameras at the edge of the margin, where the set is still in use. Sectors are looked through well past the
        // distance stars are looked for to: beyond it nothing may show at all.
        var reach = look.SearchSectors + 4;
        var shown = 0;
        foreach (var eye in new[] { new Vector3(look.MarginSectors, 0, 0), new Vector3(-0.8f, 0.9f, -0.8f), Vector3.Zero })
        {
            Assert.True(eye.Length() <= look.MarginSectors);
            for (var dy = -reach; dy <= reach; dy++)
                for (var dz = -reach; dz <= reach; dz++)
                    for (var dx = -reach; dx <= reach; dx++)
                    {
                        // Cheap first: most sectors are far too distant for the brightest star there could be.
                        var rough = new Vector3(dx, dy, dz) - eye;
                        var sector = origin.Offset(dx, dy, dz);
                        if (held.Contains(sector) || SkyStarBake.Shown(look, look.Brightness * 2.6f * look.LuminosityMax, MathF.Max(0f, rough.Length() - 0.87f)) <= 0f && rough.Length() < look.Horizon - 1f)
                            continue;
                        var at = new Vector3(dx, dy, dz) + SkyStarBake.Place(galaxy, look, sector) - eye;
                        var brightness = SkyStarBake.Brightness(galaxy, look, classes, sector, galaxy.MatterAt(sector));
                        Assert.False(SkyStarBake.Shown(look, brightness, at.Length()) > 0f, $"the star of {sector} shows from {eye} and is not in the set");
                    }

            for (var i = 0; i < count; i++)
            {
                var at = new Vector3(stars[i].PositionBrightness.X, stars[i].PositionBrightness.Y, stars[i].PositionBrightness.Z) / size - eye;
                if (SkyStarBake.Shown(look, stars[i].PositionBrightness.W, at.Length()) > 0f)
                    shown++;
            }
        }

        Assert.True(shown > 500, $"{shown} stars shown");
        // A star fades to nothing before the distance stars are looked for to, however bright it is.
        Assert.True(SkyStarBake.Shown(look, 1e6f, look.Horizon) <= 0f);
        Assert.True(SkyStarBake.Shown(look, 1e6f, look.HorizonStart) > 0f);
    }

    [Fact]
    public void WithMoreStarsThanFitTheFaintestAreLeftOut()
    {
        var galaxy = Galaxy();
        var few = LookWith(("\"max\": 8000", "\"max\": 300"));
        var classes = ClassBrightness(galaxy, few);
        var origin = new SectorCoord(-34, 0, -38);
        var kept = new StarInstance[few.Stars.Max];
        var all = new StarInstance[SkyLook.StarCapacity];
        var columns = new float[SkyStarBake.ColumnCount(few.Stars)];
        var keptCount = SkyStarBake.Build(galaxy, few.Stars, classes, origin, kept, columns, new int[SkyStarBake.Ranks]);
        var allCount = SkyStarBake.Build(galaxy, few.Stars, classes, origin, all, columns, new int[SkyStarBake.Ranks]);
        Assert.True(allCount > kept.Length);
        Assert.InRange(keptCount, kept.Length / 2, kept.Length);

        // What a star shows from the nearest the camera can be to it while the set is in use: the measure stars are
        // ranked by.
        float Best(in StarInstance star)
        {
            var sectors = new Vector3(star.PositionBrightness.X, star.PositionBrightness.Y, star.PositionBrightness.Z).Length() / (float)galaxy.SectorSize;
            return star.PositionBrightness.W * MathF.Pow(MathF.Max(sectors - few.Stars.MarginSectors - 1.5f, few.Stars.NearestSectors), -few.Stars.Falloff);
        }

        var faintestKept = float.MaxValue;
        for (var i = 0; i < keptCount; i++)
            faintestKept = MathF.Min(faintestKept, Best(kept[i]));
        var brighterLeftOut = 0;
        for (var i = 0; i < allCount; i++)
            if (Best(all[i]) > faintestKept * 4f && !kept.AsSpan(0, keptCount).Contains(all[i]))
                brighterLeftOut++;
        Assert.Equal(0, brighterLeftOut);
    }

    [Fact]
    public unsafe void ABakeGoesUpAFaceAFrameAndFadesInAndNothingTakesMemory()
    {
        var galaxy = Galaxy();
        var look = LookWith(
            ("\"faceSize\": 384", "\"faceSize\": 32"), ("\"tableSize\": 1024", "\"tableSize\": 128"), ("\"searchSectors\": 40", "\"searchSectors\": 8"),
            ("\"fadeSeconds\": 1.5", "\"fadeSeconds\": 0.5"));
        const int FramesInFlight = 2;
        const float Dt = 0.1f;
        var faceHalves = look.Cube.FaceSize * look.Cube.FaceSize * GalaxySkyBake.Channels;
        var staging = (nint)NativeMemory.AllocZeroed((nuint)(SkyCube.Faces * faceHalves * 2));
        using var jobs = new JobSystem(2, "Sky");
        try
        {
            var dome = new SkyDome(look, jobs, staging, FramesInFlight);
            var size = galaxy.SectorSize;
            var camera = new Double3(0.2 * size, 0.1 * size, -0.3 * size);

            // Before the first bake the far galaxy is dark and no face goes up.
            dome.Update(galaxy, camera, Dt);
            var frame = dome.Frame(galaxy, camera);
            Assert.False(frame.Baked);
            Assert.Equal(-1, frame.UploadFace);
            Assert.True(dome.Busy);
            jobs.CompleteAll();

            // The first bake: six frames, a face each in order into one cube map, shown at once with the last.
            for (var face = 0; face < SkyCube.Faces; face++)
            {
                dome.Update(galaxy, camera, Dt);
                frame = dome.Frame(galaxy, camera);
                Assert.Equal(face, frame.UploadFace);
                Assert.Equal(1, frame.UploadCube);
                Assert.Equal(face == SkyCube.Faces - 1, frame.Baked);
            }

            Assert.Equal(1f, frame.Blend);
            Assert.Equal(1, dome.Bakes);

            // What went up is the bake of where the camera was, to the byte.
            var table = new GalaxyDensityTable(look.Galaxy.TableSize);
            table.Build(galaxy.Shape, galaxy.Seed, look.Galaxy);
            var expected = new Half[faceHalves];
            var reference = GalaxySkyBake.Reference(table, galaxy.Shape, look.Galaxy, new Double3(0.2, 0.1, -0.3), new float[look.Galaxy.Exposure.Samples]);
            for (var face = 0; face < SkyCube.Faces; face++)
            {
                GalaxySkyBake.Face(table, galaxy.Shape, look.Galaxy, new Double3(0.2, 0.1, -0.3), reference, face, look.Cube.FaceSize, expected);
                Assert.True(MemoryMarshal.AsBytes<Half>(expected).SequenceEqual(new ReadOnlySpan<byte>((void*)(staging + face * faceHalves * 2), faceHalves * 2)), $"face {face}");
            }

            // The stars of the sectors around came with it.
            dome.Update(galaxy, camera, Dt);
            frame = dome.Frame(galaxy, camera);
            Assert.True(frame.StarCount > 0);
            Assert.Equal(1, frame.StarVersion);
            Assert.Equal(new Vector3((float)camera.X, (float)camera.Y, (float)camera.Z), frame.CameraFromStars);
            Assert.Equal(-1, frame.UploadFace);

            // Nothing more happens while the camera stays about.
            for (var i = 0; i < 10; i++)
            {
                dome.Update(galaxy, camera + new Vector3(100f * i, 0, 0), Dt);
                frame = dome.Frame(galaxy, camera);
                jobs.CompleteAll();
                Assert.Equal(-1, frame.UploadFace);
                Assert.Equal(1f, frame.Blend);
            }

            Assert.False(dome.Busy);

            // A sector away, as after a jump: a new bake goes up into the other cube map while the old one shows
            // unchanged, then fades in evenly. Nothing pops.
            camera += new Vector3((float)size, 0, 0);
            dome.Update(galaxy, camera, Dt);
            frame = dome.Frame(galaxy, camera);
            Assert.Equal(-1, frame.UploadFace);
            jobs.CompleteAll();
            for (var face = 0; face < SkyCube.Faces; face++)
            {
                dome.Update(galaxy, camera, Dt);
                frame = dome.Frame(galaxy, camera);
                Assert.Equal((0, face), (frame.UploadCube, frame.UploadFace));
                Assert.Equal(1f, frame.Blend);
                Assert.True(frame.Baked);
            }

            var blend = 1f;
            var steps = 0;
            while (blend > 0f)
            {
                dome.Update(galaxy, camera, Dt);
                frame = dome.Frame(galaxy, camera);
                Assert.Equal(-1, frame.UploadFace);
                Assert.True(frame.Blend < blend && blend - frame.Blend <= Dt / look.Cube.FadeSeconds + 1e-5f, $"the fade went from {blend} to {frame.Blend}");
                blend = frame.Blend;
                Assert.True(++steps < 100);
            }

            // Half a second of fade in tenths, give or take the last sliver of rounding.
            Assert.InRange(steps, 5, 6);
            // The stars were made anew around the sector the camera is in now, and the camera is measured from there.
            Assert.Equal(2, frame.StarVersion);
            Assert.Equal(new Vector3((float)(camera.X - size), (float)camera.Y, (float)camera.Z), frame.CameraFromStars);

            // Flying on, sector after sector, as a jump's transit does: bakes, uploads, fades and new stars, and
            // the frame's part of all of it takes no memory. The jobs are waited for so every stage is gone through.
            var probe = new AllocationProbe();
            var uploads = 0;
            var before = dome.Bakes;
            while (probe.Measuring())
                for (var i = 0; i < 120; i++)
                {
                    camera += new Vector3((float)size * 0.21f, (float)size * 0.02f, 0);
                    dome.Update(galaxy, camera, Dt);
                    frame = dome.Frame(galaxy, camera);
                    if (frame.UploadFace >= 0)
                        uploads++;
                    Assert.True(frame.Baked);
                    jobs.CompleteAll();
                }

            Assert.Equal(0, probe.Bytes);
            Assert.True(dome.Bakes >= before + 5, $"{dome.Bakes - before} bakes");
            Assert.True(uploads >= 30);
            Assert.True(frame.StarVersion > 5);

            // A new bake is not started while a submitted frame may still be copying from the memory the last one
            // is in: more drawn frames than there are frames in flight lie between the last face and the Update that
            // starts the next bake. The jobs are waited for each turn, so a bake counted in one Update was started
            // by the Update before it.
            var drawnSinceUpload = 100;
            var seenByLastUpdate = 100;
            var bakes = dome.Bakes;
            var started = 0;
            for (var i = 0; i < 400; i++)
            {
                camera += new Vector3((float)size, 0, 0);
                var seen = drawnSinceUpload;
                dome.Update(galaxy, camera, 10f);
                if (dome.Bakes != bakes)
                {
                    Assert.True(seenByLastUpdate > FramesInFlight, $"a bake was started {seenByLastUpdate} drawn frames after a face was copied");
                    bakes = dome.Bakes;
                    started++;
                }

                seenByLastUpdate = seen;
                frame = dome.Frame(galaxy, camera);
                drawnSinceUpload = frame.UploadFace >= 0 ? 0 : drawnSinceUpload + 1;
                jobs.CompleteAll();
            }

            Assert.True(started > 20, $"{started} bakes");
        }
        finally
        {
            jobs.CompleteAll();
            NativeMemory.Free((void*)staging);
        }
    }

    [Fact]
    public void AnotherGalaxyIsNeverShownWithTheOldSky()
    {
        var look = LookWith(("\"faceSize\": 384", "\"faceSize\": 32"), ("\"tableSize\": 1024", "\"tableSize\": 128"), ("\"searchSectors\": 40", "\"searchSectors\": 8"));
        var faceHalves = look.Cube.FaceSize * look.Cube.FaceSize * GalaxySkyBake.Channels;
        unsafe
        {
            var staging = (nint)NativeMemory.AllocZeroed((nuint)(SkyCube.Faces * faceHalves * 2));
            using var jobs = new JobSystem(2, "Sky");
            try
            {
                var dome = new SkyDome(look, jobs, staging, 2);
                var first = Galaxy();
                var second = Galaxy(42);
                var frame = Settle(dome, jobs, first);
                Assert.True(frame.Baked);
                Assert.True(frame.StarCount > 0);

                // A session on another galaxy: its sky is dark and starless until its own bake and stars are in.
                dome.Update(second, default, 0.1f);
                frame = dome.Frame(second, default);
                Assert.False(frame.Baked);
                Assert.Equal(0, frame.StarCount);
                frame = Settle(dome, jobs, second);
                Assert.True(frame.Baked);
                Assert.True(frame.StarCount > 0);
            }
            finally
            {
                jobs.CompleteAll();
                NativeMemory.Free((void*)staging);
            }
        }

        static SkyFrame Settle(SkyDome dome, JobSystem jobs, Galaxy galaxy)
        {
            SkyFrame frame = default;
            for (var i = 0; i < 40; i++)
            {
                dome.Update(galaxy, default, 0.1f);
                frame = dome.Frame(galaxy, default);
                jobs.CompleteAll();
            }

            return frame;
        }
    }

    [Fact]
    public void TheBakesThemselvesTakeNoMemory()
    {
        var galaxy = Galaxy();
        var look = Look.Stars;
        var classes = ClassBrightness(galaxy, Look);
        var stars = new StarInstance[look.Max];
        var columns = new float[SkyStarBake.ColumnCount(look)];
        var ranks = new int[SkyStarBake.Ranks];
        var table = Table(galaxy);
        var texels = new Half[24 * 24 * GalaxySkyBake.Channels];
        // Once each first: the runtime sets up what a first call needs.
        SkyStarBake.Build(galaxy, look, classes, default, stars, columns, ranks);
        var samples = new float[Look.Galaxy.Exposure.Samples];
        var reference = GalaxySkyBake.Reference(table, galaxy.Shape, Look.Galaxy, default, samples);
        GalaxySkyBake.Face(table, galaxy.Shape, Look.Galaxy, default, reference, 0, 24, texels);
        table.Build(galaxy.Shape, galaxy.Seed, Look.Galaxy);

        var probe = new AllocationProbe();
        var count = 0;
        while (probe.Measuring())
            count = SkyStarBake.Build(galaxy, look, classes, new SectorCoord(5, 0, -3), stars, columns, ranks);
        Assert.True(count > 0);
        while (probe.Measuring())
            GalaxySkyBake.Face(table, galaxy.Shape, Look.Galaxy, new Double3(4, 0.5, 2), reference, 3, 24, texels);
        while (probe.Measuring())
            reference = GalaxySkyBake.Reference(table, galaxy.Shape, Look.Galaxy, new Double3(4, 0.5, 2), samples);
        while (probe.Measuring())
            table.Build(galaxy.Shape, galaxy.Seed + 1, Look.Galaxy);
        Assert.Equal(0, probe.Bytes);
    }

    [Fact]
    public void TheShadersReadWhatTheFrameConstantsAndAStarCarry()
    {
        // The sky's five vectors close the frame block, in this order, on both sides.
        var frame = Shader("frame.glsl");
        var order = new[] { "vec4 skyCamera;", "vec4 skyStars;", "vec4 skyStarSize;", "vec4 skyBlend;", "vec4 skyStarLight;" };
        var at = -1;
        foreach (var name in order)
        {
            var next = frame.IndexOf(name, StringComparison.Ordinal);
            Assert.True(next > at, name);
            at = next;
        }

        Assert.Equal(frame.LastIndexOf("vec4 ", StringComparison.Ordinal), at);
        var total = Marshal.SizeOf<FrameConstants>();
        Assert.Equal(total - 80, Marshal.OffsetOf<FrameConstants>(nameof(FrameConstants.SkyCamera)).ToInt32());
        Assert.Equal(total - 64, Marshal.OffsetOf<FrameConstants>(nameof(FrameConstants.SkyStars)).ToInt32());
        Assert.Equal(total - 48, Marshal.OffsetOf<FrameConstants>(nameof(FrameConstants.SkyStarSize)).ToInt32());
        Assert.Equal(total - 32, Marshal.OffsetOf<FrameConstants>(nameof(FrameConstants.SkyBlend)).ToInt32());
        Assert.Equal(total - 16, Marshal.OffsetOf<FrameConstants>(nameof(FrameConstants.SkyStarLight)).ToInt32());

        Assert.Equal(32, Marshal.SizeOf<StarInstance>());
        var stars = Shader("stars.vert");
        Assert.Contains("layout(location = 0) in vec4 positionBrightness;", stars);
        Assert.Contains("layout(location = 1) in vec4 colorIn;", stars);
        // The far galaxy is read from the baked cube maps and is not worked out for a pixel.
        var background = Shader("background.frag");
        Assert.Contains("samplerCube skyFirst", background);
        Assert.Contains("samplerCube skySecond", background);
        Assert.DoesNotContain("for (", background);
    }

    private sealed class Tolerance(float allowed) : IEqualityComparer<Vector3>
    {
        public bool Equals(Vector3 a, Vector3 b) => (a - b).Length() <= allowed;

        public int GetHashCode(Vector3 value) => 0;
    }
}
