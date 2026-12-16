using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using Brutal.Numerics;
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
            ("\"discColor\": [0.75, 0.82, 1.0]", "\"discColor\": [0.6, 0.7]"),
            ("\"stepGrowth\": 1.08", "\"stepGrowth\": 0.9"),
            ("\"maxSteps\": 96", "\"maxSteps\": 2"),
            ("\"tableSize\": 1024", "\"tableSize\": 16"),
            ("\"samples\": 2048", "\"samples\": 8"),
            ("\"brightestShare\": 0.01", "\"brightestShare\": 0"),
            ("\"least\": 2", "\"least\": 0"),
            ("\"black\": 0.07", "\"black\": 0"),
            ("\"white\": 2.5", "\"white\": 0.1"),
            ("\"curve\": 3", "\"curve\": 9"),
            ("\"warpScaleSectors\": 20", "\"warpScaleSectors\": 0"),
            ("\"warpScaleSectors\": 30", "\"warpScaleSectors\": 0"),
            ("\"coarseFactor\": 4", "\"coarseFactor\": 1"),
            ("\"coarseStride\": 3", "\"coarseStride\": -1"),
            ("\"nearToSectors\": 10", "\"nearToSectors\": 1"),
            ("\"nearSectors\": 12", "\"nearSectors\": 8"),
            ("\"thinThickness\": 0.35", "\"thinThickness\": 0"),
            ("\"puffSectors\": 4", "\"puffSectors\": 0"),
            ("\"puffLiftSectors\": 0.75", "\"puffLiftSectors\": -1"),
            ("\"puffSpread\": 0.6", "\"puffSpread\": 5"),
            ("\"reddening\": 0.15", "\"reddening\": 1"),
            ("\"saturation\": 0.45", "\"saturation\": 2"),
            ("\"fullLight\": 0.35", "\"fullLight\": 0"),
            ("\"least\": 0.02", "\"least\": 0"),
            ("\"power\": 0.5", "\"power\": 2"),
            ("\"headroom\": 0.5", "\"headroom\": -1"),
            ("\"knotThreshold\": 0.45", "\"knotThreshold\": 1"),
            ("\"thinShare\": 0.5", "\"thinShare\": 2"),
            ("\"flattening\": 0.6", "\"flattening\": 0"),
            ("\"glowColor\": [1.0, 0.36, 0.55]", "\"glowColor\": [-1, 0.36, 0.55]"),
            ("\"lanePower\": 8", "\"lanePower\": 0"),
            ("\"cellDegrees\": 0.1", "\"cellDegrees\": 0"),
            ("\"share\": 0.18", "\"share\": 2"),
            ("\"max\": 8000", "\"max\": 100000"),
            ("\"searchSectors\": 40", "\"searchSectors\": 3"),
            ("\"marginSectors\": 1.5", "\"marginSectors\": 0.5"),
            ("\"cutoff\": 0.14", "\"cutoff\": 0"),
            ("\"ownSectorFade\": 0.12", "\"ownSectorFade\": 0"),
            ("\"scatter\": 0.4", "\"scatter\": 0.5"),
            ("\"horizonShare\": 0.7", "\"horizonShare\": 1"),
            ("\"Blue giant\": 2.6", "\"Blue giant\": -1"),
            ("\"sliceFrameShare\": 0.5", "\"sliceFrameShare\": 0"),
            ("\"sliceFrameShare\": 0.5", "\"sliceFrameShare\": 1.5"),
            ("\"sliceMaxMilliseconds\": 6", "\"sliceMaxMilliseconds\": 0.1"),
            ("\"sliceMaxMilliseconds\": 6", "\"sliceMaxMilliseconds\": 80"),
            ("\"workerShare\": 0.5", "\"workerShare\": 0"),
            ("\"workerShare\": 0.5", "\"workerShare\": 1.5"),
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
            // The table holds the structure worked out from the shape's own matter, between its nodes.
            var exact = GalaxySkyStructure.At(shape, galaxy.Seed, Look.Galaxy, x - shape.Center.X, z - shape.Center.Z, shape.Density(x, z));
            var held = table.Cell(x - shape.Center.X, z - shape.Center.Z);
            Assert.Equal(exact.Old, held.Old, 0.06f + exact.Old * 0.15f);
            // The layer's middle rises and falls by sectors within a few sectors (the warp and the puffs on it), so
            // between nodes the table holds it only roughly; the bake reads the table, so what is drawn is the table's.
            var dust = Look.Galaxy.Dust;
            if (MathF.Max(MathF.Abs(x - shape.Center.X), MathF.Abs(z - shape.Center.Z)) < table.Reach)
                Assert.Equal(exact.Lift, held.Lift, 0.05f + 0.3f * (dust.WarpSectors + 2f * dust.PuffLiftSectors));
            if (shape.Density(x, z) == 0f)
                Assert.Equal(0f, exact.Old + exact.Young + exact.Glow + exact.Dust);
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
    public void TheStructureIsTheSeedsAndLiesInTheGalaxysPlane()
    {
        var galaxy = Galaxy();
        var other = Galaxy(42);
        var shape = galaxy.Shape;
        var random = new Random(5);
        var differs = 0;
        for (var i = 0; i < 2000; i++)
        {
            var x = (random.NextSingle() * 2f - 1f) * shape.Radius;
            var z = (random.NextSingle() * 2f - 1f) * shape.Radius;
            var density = shape.Density(shape.Center.X + x, shape.Center.Z + z);
            // A pure function of the seed and the point: the same cell, to the bit, however often it is asked.
            var first = GalaxySkyStructure.At(shape, galaxy.Seed, Look.Galaxy, x, z, density);
            var again = GalaxySkyStructure.At(shape, galaxy.Seed, Look.Galaxy, x, z, density);
            Assert.Equal(first, again);
            foreach (var value in new[] { first.Disc, first.Warm, first.Young, first.Glow, first.Dust, first.Thin })
                Assert.True(float.IsFinite(value) && value >= 0f);
            var seeded = GalaxySkyStructure.At(other.Shape, other.Seed, Look.Galaxy, x, z, density);
            if (density > 0.05f && MathF.Abs(seeded.Dust - first.Dust) > first.Dust * 0.05f)
                differs++;
        }

        // Another seed breaks the same matter up another way.
        Assert.True(differs > 500, $"{differs} of 2000 cells differ");
    }

    [Fact]
    public void YoungStarsLieOnTheArmsCrestsAndTheDustLanesOnTheirInnerEdges()
    {
        var galaxy = Galaxy();
        var shape = galaxy.Shape;
        var shift = Look.Galaxy.Dust.LaneShift;
        var (crestYoung, gapYoung, inner, outer) = (0.0, 0.0, 0.0, 0.0);
        var (crests, gaps, inners, outers) = (0, 0, 0, 0);
        for (var ring = 0.25f; ring < 0.8f; ring += 0.05f)
            for (var step = 0; step < 2000; step++)
            {
                var angle = step * MathF.Tau / 2000f;
                var (x, z) = (MathF.Cos(angle) * ring * shape.Radius, MathF.Sin(angle) * ring * shape.Radius);
                var cell = GalaxySkyStructure.At(shape, galaxy.Seed, Look.Galaxy, x, z, shape.Density(shape.Center.X + x, shape.Center.Z + z));
                var phase = shape.ArmPhase(shape.Center.X + x, shape.Center.Z + z);
                if (MathF.Cos(phase) > 0.9f)
                    (crestYoung, crests) = (crestYoung + cell.Young, crests + 1);
                else if (MathF.Cos(phase) < -0.5f)
                    (gapYoung, gaps) = (gapYoung + cell.Young, gaps + 1);
                // The phase grows inward, so a lane a little ahead of the crest's phase lies inside the arm.
                if (MathF.Cos(phase - shift) > 0.95f)
                    (inner, inners) = (inner + cell.Dust, inners + 1);
                else if (MathF.Cos(phase + shift) > 0.95f)
                    (outer, outers) = (outer + cell.Dust, outers + 1);
            }

        Assert.True(crestYoung / crests > gapYoung / gaps * 10.0, $"young on the crests {crestYoung / crests}, between arms {gapYoung / gaps}");
        Assert.True(inner / inners > outer / outers * 1.5, $"dust on the inner edge {inner / inners}, on the outer {outer / outers}");
        Assert.True(shape.ArmPhase(shape.Center.X + shape.Radius * 0.3f, shape.Center.Z) > shape.ArmPhase(shape.Center.X + shape.Radius * 0.4f, shape.Center.Z));
    }

    [Fact]
    public void TheCoreIsWarmerThanTheArms()
    {
        var galaxy = Galaxy();
        var shape = galaxy.Shape;
        var core = GalaxySkyStructure.At(shape, galaxy.Seed, Look.Galaxy, 1f, 1f, shape.Density(shape.Center.X + 1f, shape.Center.Z + 1f));
        // The thick disc's stars there are all old and warm.
        Assert.True(core.Warm > (core.Disc + core.Warm) * 0.9f, $"warm {core.Warm} of {core.Disc + core.Warm}");

        // Seen from inside the disc, toward the core is redder than outward, and through the bulge more so.
        var table = Table(galaxy, 512);
        var eye = new Vector3(shape.Radius * 0.45f, 0f, 0f);
        var inward = GalaxySkyBake.Gather(table, shape, Look.Galaxy, eye, Vector3.Normalize(new Vector3(-1f, 0.03f, 0f))).Color(Look.Galaxy);
        var outward = GalaxySkyBake.Gather(table, shape, Look.Galaxy, eye, Vector3.Normalize(new Vector3(1f, 0.03f, 0f))).Color(Look.Galaxy);
        Assert.True(inward.X / inward.Z > outward.X / outward.Z * 1.2f, $"toward the core {inward}, outward {outward}");
    }

    [Fact]
    public void HalfASectorOfTravelMovesTheFarGalaxyNoMoreThanItsPlaceOnTheSky()
    {
        const int Size = 48;
        var galaxy = Galaxy();
        var table = Table(galaxy, 1024);
        var samples = new float[Look.Galaxy.Exposure.Samples];
        float[] Bake(GalaxyDensityTable table, Galaxy galaxy, Double3 camera)
        {
            var texels = new Half[SkyCube.Faces * Size * Size * GalaxySkyBake.Channels];
            var reference = GalaxySkyBake.Reference(table, galaxy.Shape, Look.Galaxy, camera, samples);
            for (var face = 0; face < SkyCube.Faces; face++)
                GalaxySkyBake.Face(table, galaxy.Shape, Look.Galaxy, camera, reference, face, Size, texels.AsSpan(face * Size * Size * GalaxySkyBake.Channels, Size * Size * GalaxySkyBake.Channels));
            var light = new float[texels.Length];
            for (var i = 0; i < light.Length; i++)
                light[i] = (float)texels[i];
            return light;
        }

        static double Change(float[] a, float[] b)
        {
            var (moved, total) = (0.0, 0.0);
            for (var i = 0; i < a.Length; i++)
                if (i % GalaxySkyBake.Channels < 3)
                    (moved, total) = (moved + MathF.Abs(a[i] - b[i]), total + a[i]);
            return moved / total;
        }

        // The structure is the galaxy's, fixed in its plane: half a sector on, the sky has changed little (the dust
        // and star clouds a few sectors off move against the far band, as near things do), whereas another seed seen
        // from the very same place shows another sky.
        var here = Bake(table, galaxy, new Double3(0.3, 0.1, -0.2));
        var on = Bake(table, galaxy, new Double3(0.8, 0.1, -0.2));
        var seeded = Galaxy(42);
        var elsewhere = Bake(Table(seeded, 1024), seeded, new Double3(0.3, 0.1, -0.2));
        var travel = Change(here, on);
        var reseeded = Change(here, elsewhere);
        Assert.True(travel < 0.12, $"half a sector changes {travel:P1} of the light");
        Assert.True(reseeded > travel * 3.0, $"another seed changes {reseeded:P1}, half a sector {travel:P1}");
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
        // Another seed has other dust, star clouds and knots.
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
        var look = LookWith(("\"opacity\": 0.15", "\"opacity\": 0"));

        float Light(Vector3 eyeFromCentre, Vector3 direction)
        {
            return GalaxySkyBake.Gather(table, shape, look.Galaxy, eyeFromCentre, Vector3.Normalize(direction)).Total;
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
        // From inside the band toward the core is far brighter than anything seen from above the disc, though the
        // dust in the way takes some of it.
        Assert.True(inside > over * 1.5f, $"inside {inside}, above {over}");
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
        var clear = LookWith(("\"opacity\": 0.15", "\"opacity\": 0"));
        var eye = new Vector3(shape.Radius * 0.45f, 0f, 0f);
        var along = Vector3.Normalize(new Vector3(-1f, 0.002f, 0.1f));
        var dusty = GalaxySkyBake.Gather(table, shape, Look.Galaxy, eye, along).Total;
        var cleared = GalaxySkyBake.Gather(table, shape, clear.Galaxy, eye, along).Total;
        Assert.True(dusty < cleared * 0.9f);
        var dustyUp = GalaxySkyBake.Gather(table, shape, Look.Galaxy, eye + new Vector3(0, shape.Thickness, 0), Vector3.UnitY).Total;
        var clearUp = GalaxySkyBake.Gather(table, shape, clear.Galaxy, eye + new Vector3(0, shape.Thickness, 0), Vector3.UnitY).Total;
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

    /// <summary>A sky dome on memory of its own and workers of its own, driven a frame at a time.</summary>
    private sealed unsafe class Rig : IDisposable
    {
        public const int FramesInFlight = 2;
        public const float Dt = 0.1f;

        public readonly SkyLook Look;
        public readonly JobSystem Jobs;
        public readonly SkyDome Dome;
        public readonly nint Staging;
        public readonly int FaceHalves;

        public Rig(SkyLook look, int workers = 2)
        {
            Look = look;
            FaceHalves = look.Cube.FaceSize * look.Cube.FaceSize * GalaxySkyBake.Channels;
            Staging = (nint)NativeMemory.AllocZeroed((nuint)(SkyCube.Faces * FaceHalves * 2));
            Jobs = new JobSystem(workers, "Sky");
            Dome = new SkyDome(look, Jobs, Staging, FramesInFlight);
        }

        /// <summary>One drawn frame, and then every job the workers were given: so each frame sees their work done.</summary>
        public SkyFrame Step(Galaxy galaxy, in SkyView view, float dt = Dt)
        {
            Dome.Update(galaxy, view, dt);
            var frame = Dome.Frame(galaxy, view.Camera);
            Jobs.CompleteAll();
            return frame;
        }

        public SkyFrame Step(Galaxy galaxy, Double3 camera, float dt = Dt) => Step(galaxy, new SkyView { Camera = camera }, dt);

        /// <summary>
        /// Frames until nothing is being made, uploaded, faded or copied any more, and has not been for longer than
        /// a new bake waits for the frames in flight: so a bake that was wanted has been made.
        /// </summary>
        public SkyFrame Settle(Galaxy galaxy, in SkyView view)
        {
            var frame = Step(galaxy, view);
            var quiet = 0;
            for (var i = 0; quiet < FramesInFlight + 3; i++)
            {
                Assert.True(i < 500, "the sky did not come to rest");
                frame = Step(galaxy, view);
                quiet = Dome.Active ? 0 : quiet + 1;
            }

            return frame;
        }

        public SkyFrame Settle(Galaxy galaxy, Double3 camera) => Settle(galaxy, new SkyView { Camera = camera });

        /// <summary>Whether the copy memory holds the bake of a galaxy seen from a place, to the byte.</summary>
        public bool HoldsBakeOf(Galaxy galaxy, Double3 camera)
        {
            var eye = new Double3(camera.X / galaxy.SectorSize, camera.Y / galaxy.SectorSize, camera.Z / galaxy.SectorSize);
            var table = new GalaxyDensityTable(Look.Galaxy.TableSize);
            table.Build(galaxy.Shape, galaxy.Seed, Look.Galaxy);
            var expected = new Half[FaceHalves];
            var reference = GalaxySkyBake.Reference(table, galaxy.Shape, Look.Galaxy, eye, new float[Look.Galaxy.Exposure.Samples]);
            for (var face = 0; face < SkyCube.Faces; face++)
            {
                GalaxySkyBake.Face(table, galaxy.Shape, Look.Galaxy, eye, reference, face, Look.Cube.FaceSize, expected);
                if (!MemoryMarshal.AsBytes<Half>(expected).SequenceEqual(new ReadOnlySpan<byte>((void*)(Staging + face * FaceHalves * 2), FaceHalves * 2)))
                    return false;
            }

            return true;
        }

        public void Dispose()
        {
            Jobs.CompleteAll();
            Jobs.Dispose();
            NativeMemory.Free((void*)Staging);
        }
    }

    private static SkyLook SmallLook(float fadeSeconds = 0.5f) => LookWith(
        ("\"faceSize\": 384", "\"faceSize\": 32"), ("\"tableSize\": 1024", "\"tableSize\": 128"), ("\"searchSectors\": 40", "\"searchSectors\": 8"),
        ("\"fadeSeconds\": 1.5", FormattableString.Invariant($"\"fadeSeconds\": {fadeSeconds}")));

    [Fact]
    public void ABakeGoesUpAFaceAFrameAndFadesInAndNothingTakesMemory()
    {
        var galaxy = Galaxy();
        var look = SmallLook();
        using var rig = new Rig(look);
        var dome = rig.Dome;
        var size = galaxy.SectorSize;
        var camera = new Double3(0.2 * size, 0.1 * size, -0.3 * size);

        // Before the first bake the far galaxy is dark and no face goes up.
        var frame = rig.Step(galaxy, camera);
        Assert.False(frame.Baked);
        Assert.Equal(-1, frame.UploadFace);
        Assert.True(dome.Busy);

        // The first bake is made in slices over some frames, then goes up: six frames, a face each in order into
        // one cube map, shown at once with the last.
        for (var i = 0; frame.UploadFace < 0; i++)
        {
            Assert.True(i < 100, "the first bake never went up");
            Assert.False(frame.Baked);
            frame = rig.Step(galaxy, camera);
        }

        for (var face = 0; face < SkyCube.Faces; face++)
        {
            Assert.Equal((1, face), (frame.UploadCube, frame.UploadFace));
            Assert.Equal(face == SkyCube.Faces - 1, frame.Baked);
            if (face < SkyCube.Faces - 1)
                frame = rig.Step(galaxy, camera);
        }

        Assert.Equal(1f, frame.Blend);
        Assert.Equal(1, dome.Bakes);
        // What went up is the bake of where the camera was, to the byte: the slices made what one call makes.
        Assert.True(rig.HoldsBakeOf(galaxy, camera));

        // The stars of the sectors around came with it.
        frame = rig.Settle(galaxy, camera);
        Assert.True(frame.StarCount > 0);
        Assert.Equal(1, frame.StarVersion);
        Assert.Equal(new Vector3((float)camera.X, (float)camera.Y, (float)camera.Z), frame.CameraFromStars);
        Assert.Equal(-1, frame.UploadFace);

        // Nothing more happens while the camera stays about.
        for (var i = 0; i < 10; i++)
        {
            frame = rig.Step(galaxy, camera + new Vector3(100f * i, 0, 0));
            Assert.Equal(-1, frame.UploadFace);
            Assert.Equal(1f, frame.Blend);
        }

        Assert.False(dome.Busy);
        Assert.Equal(1, dome.Started);

        // A sector away: a new bake goes up into the other cube map while the old one shows unchanged, then fades
        // in evenly. Nothing pops.
        camera += new Vector3((float)size, 0, 0);
        frame = rig.Step(galaxy, camera);
        for (var i = 0; frame.UploadFace < 0; i++)
        {
            Assert.True(i < 100, "the second bake never went up");
            Assert.Equal(1f, frame.Blend);
            frame = rig.Step(galaxy, camera);
        }

        for (var face = 0; face < SkyCube.Faces; face++)
        {
            Assert.Equal((0, face), (frame.UploadCube, frame.UploadFace));
            Assert.Equal(1f, frame.Blend);
            Assert.True(frame.Baked);
            frame = rig.Step(galaxy, camera);
        }

        var blend = 1f;
        var steps = 0;
        while (true)
        {
            Assert.Equal(-1, frame.UploadFace);
            Assert.True(frame.Blend < blend && blend - frame.Blend <= Rig.Dt / look.Cube.FadeSeconds + 1e-5f, $"the fade went from {blend} to {frame.Blend}");
            blend = frame.Blend;
            Assert.True(++steps < 100);
            if (blend <= 0f)
                break;
            frame = rig.Step(galaxy, camera);
        }

        // Half a second of fade in tenths, give or take the last sliver of rounding.
        Assert.InRange(steps, 5, 6);
        // The stars were made anew around the sector the camera is in now, and the camera is measured from there.
        frame = rig.Settle(galaxy, camera);
        Assert.Equal(2, frame.StarVersion);
        Assert.Equal(new Vector3((float)(camera.X - size), (float)camera.Y, (float)camera.Z), frame.CameraFromStars);

        // Flying on, sector after sector: bakes, uploads, fades and new stars, and neither the frame's part of it
        // nor the workers' takes memory. The jobs are waited for so every stage is gone through.
        var probe = new AllocationProbe();
        var uploads = 0;
        var before = dome.Bakes;
        dome.BeginMeasure();
        while (probe.Measuring())
            for (var i = 0; i < 120; i++)
            {
                camera += new Vector3((float)size * 0.21f, (float)size * 0.02f, 0);
                dome.Update(galaxy, camera, Rig.Dt);
                frame = dome.Frame(galaxy, camera);
                if (frame.UploadFace >= 0)
                    uploads++;
                Assert.True(frame.Baked);
                rig.Jobs.CompleteAll();
            }

        Assert.Equal(0, probe.Bytes);
        Assert.Equal(0, dome.AllocatedBytes);
        Assert.True(dome.Bakes >= before + 5, $"{dome.Bakes - before} bakes");
        Assert.True(uploads >= 30);
        Assert.True(frame.StarVersion > 5);

        // A new bake is not started while a submitted frame may still be copying from the memory the last one is
        // in: more drawn frames than there are frames in flight lie between the last face and the Update that starts
        // the next bake, and every slice of the last one is gone.
        var drawnSinceUpload = 100;
        var begun = dome.Started;
        var started = 0;
        for (var i = 0; i < 600; i++)
        {
            camera += new Vector3((float)size, 0, 0);
            dome.Update(galaxy, camera, 10f);
            if (dome.Started != begun)
            {
                Assert.True(drawnSinceUpload > Rig.FramesInFlight, $"a bake was started {drawnSinceUpload} drawn frames after a face was copied");
                begun = dome.Started;
                started++;
            }

            frame = dome.Frame(galaxy, camera);
            drawnSinceUpload = frame.UploadFace >= 0 ? 0 : drawnSinceUpload + 1;
            rig.Jobs.CompleteAll();
        }

        Assert.True(started > 20, $"{started} bakes");
    }

    [Fact]
    public void ABakeIsTheSameHoweverManyWorkersShareItAndHoweverShortTheirSlices()
    {
        var galaxy = Galaxy();
        var camera = new Double3(-3.3 * galaxy.SectorSize, 0.4 * galaxy.SectorSize, 7.7 * galaxy.SectorSize);
        // One worker with the shortest slices there are, and many workers with long ones: the same bytes.
        foreach (var (workers, dt) in new[] { (1, 0.0001f), (2, 0.016f), (8, 0.1f) })
        {
            using var rig = new Rig(SmallLook(), workers);
            var frame = rig.Step(galaxy, camera, dt);
            for (var i = 0; !frame.Baked; i++)
            {
                Assert.True(i < 2000, "the bake never came");
                frame = rig.Step(galaxy, camera, dt);
            }

            Assert.Equal(1, rig.Dome.Bakes);
            Assert.True(rig.HoldsBakeOf(galaxy, camera), $"{workers} workers");
            Assert.Equal(0, rig.Dome.Abandoned);
        }
    }

    [Fact]
    public void TheSkyNeverHasEveryWorkerAndNeverMoreSlicesThanACubeHasFaces()
    {
        // Workers, share, slices at once.
        foreach (var (workers, share, slices) in new[]
        {
            (1, 0.5f, 1), (2, 0.5f, 1), (3, 0.5f, 1), (4, 0.5f, 2), (5, 0.5f, 2), (13, 0.5f, 6), (16, 0.5f, 6),
            (2, 1f, 1), (4, 1f, 3), (16, 1f, 6), (16, 0.01f, 1),
        })
            Assert.Equal(slices, SkyDome.SlicesAtOnce(workers, share));
        for (var workers = 2; workers <= 64; workers++)
            for (var share = 0.05f; share <= 1f; share += 0.05f)
                Assert.InRange(SkyDome.SlicesAtOnce(workers, share), 1, Math.Min(workers - 1, SkyCube.Faces));
    }

    [Fact]
    public void AnotherGalaxyIsNeverShownWithTheOldSky()
    {
        var first = Galaxy();
        var second = Galaxy(42);
        var size = first.SectorSize;
        var home = new Double3(0.3 * size, 0, 0.1 * size);
        var away = home + new Vector3((float)size * 3f, 0, 0);

        // From rest.
        using (var rig = new Rig(SmallLook()))
        {
            var frame = rig.Settle(first, home);
            Assert.True(frame.Baked);
            Assert.True(frame.StarCount > 0);
            AssertTakenOver(rig, second, home);
        }

        // While the old galaxy's bake is being made: its slices stop, and the new bake waits for them to be gone.
        using (var rig = new Rig(SmallLook()))
        {
            rig.Settle(first, home);
            rig.Dome.Update(first, away, Rig.Dt);
            rig.Dome.Frame(first, away);
            Assert.True(rig.Dome.Working);
            AssertTakenOver(rig, second, home);
            Assert.True(rig.Dome.Abandoned >= 1);
        }

        // While it is going up: the faces that went are never shown, and no more of it goes.
        using (var rig = new Rig(SmallLook()))
        {
            rig.Settle(first, home);
            var frame = rig.Step(first, away);
            for (var i = 0; frame.UploadFace != 2; i++)
            {
                Assert.True(i < 100, "the bake never went up");
                frame = rig.Step(first, away);
            }

            var drawn = 0;
            var begun = rig.Dome.Started;
            var stars = rig.Dome.StarSets;
            frame = rig.Step(second, home);
            Assert.Equal(0, frame.StarCount);
            while (rig.Dome.Started == begun)
            {
                // Nothing of the old galaxy goes up or shows, and the new bake waits for the frames still copying.
                Assert.Equal(-1, frame.UploadFace);
                Assert.False(frame.Baked);
                Assert.True(++drawn < 20);
                frame = rig.Step(second, home);
            }

            Assert.True(drawn > Rig.FramesInFlight, $"the new bake wrote the copy memory {drawn} drawn frames after a face was copied from it");
            AssertArrives(rig, second, home, stars);
            Assert.True(rig.Dome.Abandoned >= 1);
        }

        // While it fades in: the fade is over at once, and the new galaxy's bake does not wait for it.
        using (var rig = new Rig(SmallLook(fadeSeconds: 30f)))
        {
            rig.Settle(first, home);
            var frame = rig.Step(first, away);
            for (var i = 0; !(frame.Blend is > 0f and < 1f); i++)
            {
                Assert.True(i < 100, "the bake never faded in");
                frame = rig.Step(first, away);
            }

            var begun = rig.Dome.Started;
            frame = rig.Step(second, home);
            Assert.False(frame.Baked);
            Assert.True(frame.Blend is 0f or 1f, $"a fade of another galaxy's sky went on at {frame.Blend}");
            // Thirty seconds of fade would be three hundred frames.
            for (var i = 0; !frame.Baked; i++)
            {
                Assert.True(i < 60, "the new galaxy's bake waited for the old fade");
                Assert.True(frame.Blend is 0f or 1f);
                frame = rig.Step(second, home);
            }

            Assert.Equal(begun + 1, rig.Dome.Started);

            // Its first bake shows at once, whole: there is nothing of its own to fade from.
            Assert.True(frame.Blend is 0f or 1f);
            Assert.True(rig.HoldsBakeOf(second, home));
            Assert.Equal(home, rig.Dome.BakedAt);
        }

        // While a bake is kept back for a jump's end.
        using (var rig = new Rig(SmallLook()))
        {
            rig.Settle(first, home);
            var jump = new SkyView { Camera = home, Destination = away, Ahead = true };
            rig.Settle(first, jump);
            Assert.True(rig.Dome.Holding);
            AssertTakenOver(rig, second, home);
            Assert.False(rig.Dome.Holding);
        }

        static void AssertTakenOver(Rig rig, Galaxy galaxy, Double3 camera)
        {
            // A session on another galaxy: its sky is dark and starless until its own bake and stars are in.
            var stars = rig.Dome.StarSets;
            var frame = rig.Step(galaxy, camera);
            Assert.False(frame.Baked);
            Assert.Equal(0, frame.StarCount);
            AssertArrives(rig, galaxy, camera, stars);
        }

        static void AssertArrives(Rig rig, Galaxy galaxy, Double3 camera, int stars)
        {
            var frame = rig.Step(galaxy, camera);
            for (var i = 0; !frame.Baked || frame.StarCount == 0; i++)
            {
                Assert.True(i < 200, "the new galaxy's sky never came");
                frame = rig.Step(galaxy, camera);
            }

            frame = rig.Settle(galaxy, camera);
            Assert.True(frame.Baked);
            Assert.True(frame.Blend is 0f or 1f);
            Assert.True(frame.StarCount > 0);
            Assert.Equal(stars + 1, rig.Dome.StarSets);
            // What shows is the new galaxy from where the camera is, whatever the old one's slices had written.
            Assert.True(rig.HoldsBakeOf(galaxy, camera));
            Assert.Equal(camera, rig.Dome.BakedAt);
        }
    }

    [Fact]
    public void AJumpsSkyIsMadeForItsEndAndShownWhenNothingCanBeSeen()
    {
        var galaxy = Galaxy();
        var size = galaxy.SectorSize;
        var home = new Double3(0.3 * size, 0, 0.1 * size);
        var end = home + new Vector3((float)size * 5f, 0, (float)size * 2f);
        using var rig = new Rig(SmallLook());
        var dome = rig.Dome;
        var rest = rig.Settle(galaxy, home);
        Assert.True(rest.Baked);

        // The drive charges: the sky is made for the jump's end, and kept back. What shows does not change.
        var view = new SkyView { Camera = home, Destination = end, Ahead = true };
        var frame = rig.Settle(galaxy, view);
        Assert.True(dome.Holding);
        Assert.Equal(2, dome.Bakes);
        Assert.Equal(rest.Blend, frame.Blend);
        Assert.Equal(home, dome.BakedAt);
        Assert.Equal(rest.StarVersion, frame.StarVersion);
        Assert.True(rig.HoldsBakeOf(galaxy, end));

        // The first part of the transit with the sky in view: no bake and no set of stars is made for the way
        // between, and nothing is shown that was not before.
        for (var i = 1; i <= 20; i++)
        {
            view.Camera = home + new Vector3((float)size * 5f, 0, (float)size * 2f) * (i / 50f);
            frame = rig.Step(galaxy, view);
            Assert.Equal(-1, frame.UploadFace);
            Assert.Equal(rest.Blend, frame.Blend);
            Assert.Equal(rest.StarVersion, frame.StarVersion);
        }

        Assert.Equal(2, dome.Started);
        Assert.Equal(0, dome.Abandoned);

        // The tunnel covers the view: the far side's sky and stars are taken at once, with no fade.
        view.Hidden = true;
        frame = rig.Step(galaxy, view);
        Assert.Equal(1f - rest.Blend, frame.Blend);
        Assert.True(frame.Baked);
        Assert.False(dome.Holding);
        Assert.Equal(end, dome.BakedAt);
        Assert.Equal(rest.StarVersion + 1, frame.StarVersion);

        // Arrival: the sky is the far side's already; nothing is baked, uploaded or faded.
        var arrived = rig.Settle(galaxy, end);
        Assert.Equal(frame.Blend, arrived.Blend);
        Assert.Equal(2, dome.Started);
        Assert.Equal(frame.StarVersion, arrived.StarVersion);
        Assert.Equal(end.RelativeTo(galaxy.CenterOf(galaxy.SectorOf(end))), arrived.CameraFromStars);
        Assert.Equal(0, dome.Abandoned);
    }

    [Fact]
    public void AJumpsSkyInViewAllTheWayFadesInOnceTheCameraIsNearerToItsEnd()
    {
        var galaxy = Galaxy();
        var size = galaxy.SectorSize;
        var home = new Double3(0.3 * size, 0, 0.1 * size);
        var way = new Vector3((float)size * 6f, 0, 0);
        var end = home + way;
        using var rig = new Rig(SmallLook());
        var dome = rig.Dome;
        var rest = rig.Settle(galaxy, home);
        var view = new SkyView { Camera = home, Destination = end, Ahead = true };
        rig.Settle(galaxy, view);
        Assert.True(dome.Holding);

        // Nothing hides the sky on this way. Before the middle the old sky is the nearer one and stays; past it the
        // far side's fades in, as a bake of a place ahead does in ordinary flight.
        var changedAt = 0;
        var frame = rest;
        for (var i = 1; i <= 60; i++)
        {
            view.Camera = home + way * (i / 60f);
            frame = rig.Step(galaxy, view);
            if (changedAt == 0 && frame.Blend != rest.Blend)
                changedAt = i;
            Assert.Equal(-1, frame.UploadFace);
        }

        Assert.InRange(changedAt, 31, 34);
        Assert.Equal(1f - rest.Blend, frame.Blend);
        Assert.Equal(end, dome.BakedAt);
        Assert.Equal(2, dome.Started);
        Assert.Equal(0, dome.Abandoned);
        // The stars of the far side are taken once the camera is where that set holds every star that shows.
        Assert.Equal(rest.StarVersion + 1, frame.StarVersion);
    }

    [Fact]
    public void AJumpThatIsCalledOffLeavesTheSkyAsItWas()
    {
        var galaxy = Galaxy();
        var size = galaxy.SectorSize;
        var home = new Double3(0.3 * size, 0, 0.1 * size);
        var end = home + new Vector3((float)size * 5f, 0, 0);

        // Called off with the far side's sky kept back, and called off while it was being made.
        foreach (var held in new[] { true, false })
        {
            using var rig = new Rig(SmallLook());
            var dome = rig.Dome;
            var rest = rig.Settle(galaxy, home);
            var view = new SkyView { Camera = home, Destination = end, Ahead = true };
            if (held)
            {
                rig.Settle(galaxy, view);
                Assert.True(dome.Holding);
            }
            else
            {
                dome.Update(galaxy, view, Rig.Dt);
                dome.Frame(galaxy, home);
                Assert.True(dome.Working);
            }

            var frame = rig.Settle(galaxy, home);
            Assert.False(dome.Holding);
            Assert.True(frame.Baked);
            Assert.Equal(rest.Blend, frame.Blend);
            Assert.Equal(home, dome.BakedAt);
            Assert.Equal(rest.StarVersion, frame.StarVersion);
            Assert.True(dome.Abandoned >= 1);
            Assert.False(dome.Busy);

            // The memory the dropped bake was in is free again: the next bake is whole and is this place's.
            var next = home + new Vector3((float)size, 0, 0);
            frame = rig.Settle(galaxy, next);
            Assert.True(rig.HoldsBakeOf(galaxy, next));
            Assert.Equal(next, dome.BakedAt);
        }
    }

    [Fact]
    public void AJumpsSkyThatIsLateFadesInOnArrival()
    {
        var galaxy = Galaxy();
        var size = galaxy.SectorSize;
        var home = new Double3(0.3 * size, 0, 0.1 * size);
        var end = home + new Vector3((float)size * 5f, 0, 0);
        using var rig = new Rig(SmallLook());
        var dome = rig.Dome;
        var rest = rig.Settle(galaxy, home);

        // The jump is over before a slice of its sky has run: the bake under way is for where the camera now is, so
        // it is kept, finished and faded in like any other.
        dome.Update(galaxy, new SkyView { Camera = home, Destination = end, Ahead = true }, Rig.Dt);
        dome.Frame(galaxy, home);
        var frame = rig.Step(galaxy, end);
        var faded = false;
        for (var i = 0; dome.Active; i++)
        {
            Assert.True(i < 200);
            faded |= frame.Blend is > 0f and < 1f;
            frame = rig.Step(galaxy, end);
        }

        Assert.True(faded);
        Assert.Equal(1f - rest.Blend, frame.Blend);
        Assert.Equal(end, dome.BakedAt);
        Assert.Equal(2, dome.Started);
        Assert.Equal(0, dome.Abandoned);
    }

    [Fact]
    public void ACameraThatOutrunsItsBakesIsStillShownThem()
    {
        var galaxy = Galaxy();
        var size = galaxy.SectorSize;
        using var rig = new Rig(SmallLook());
        var dome = rig.Dome;
        var camera = new Double3(0.3 * size, 0, 0.1 * size);
        rig.Settle(galaxy, camera);

        // Two sectors a frame, far more than a rebake distance: every bake is for a place the camera has left by
        // the time it is whole. Each is nearer than what shows, so it is shown, and the sky never falls far behind.
        var start = camera;
        var shown = dome.BakedAt;
        var taken = 0;
        for (var i = 0; i < 300; i++)
        {
            camera += new Vector3((float)size * 2f, 0, 0);
            var frame = rig.Step(galaxy, camera);
            Assert.True(frame.Baked);
            if (dome.BakedAt == shown)
                continue;
            // Each sky taken is of a place further along the way than the one before it.
            Assert.True(dome.BakedAt.X > shown.X);
            shown = dome.BakedAt;
            taken++;
        }

        Assert.True(taken > 10, $"{taken} skies were shown");
        // Six hundred sectors flown: what shows at the end is of the last part of the way, not of where it began.
        Assert.True((shown.X - start.X) / size > 400, $"the sky shown is of a place {(shown.X - start.X) / size:F0} sectors along");
    }

    /// <summary>
    /// The set of stars as it was made before the search was given its tables: one pass over every sector in reach,
    /// a power for each one's dimming and for each one's luminosity. <see cref="SkyStarBake.Advance"/> must make
    /// this set, star for star and bit for bit.
    /// </summary>
    private static int StarsTheLongWay(Galaxy galaxy, SkyStarLook look, ReadOnlySpan<float> classBrightness, SectorCoord origin, Span<StarInstance> stars)
    {
        var reach = look.SearchSectors;
        var side = reach * 2 + 1;
        var columns = new float[side * side];
        var ranks = new int[SkyStarBake.Ranks];
        var shape = galaxy.Shape;
        for (var dz = -reach; dz <= reach; dz++)
            for (var dx = -reach; dx <= reach; dx++)
                columns[(dz + reach) * side + dx + reach] = shape.Density(origin.X + dx, origin.Z + dz);

        var brightest = 0f;
        foreach (var value in classBrightness)
            brightest = MathF.Max(brightest, value);
        brightest *= look.Brightness;

        var count = 0;
        var seen = Pass(galaxy, look, classBrightness, origin, stars, columns, ranks, brightest, 0, ref count);
        if (seen <= stars.Length)
            return count;

        var kept = 0;
        var floor = SkyStarBake.Ranks;
        while (floor > 1 && kept + ranks[floor - 1] <= stars.Length)
            kept += ranks[--floor];
        count = 0;
        Pass(galaxy, look, classBrightness, origin, stars, columns, default, brightest, floor, ref count);
        return count;

        static int Pass(
            Galaxy galaxy, SkyStarLook look, ReadOnlySpan<float> classBrightness, SectorCoord origin, Span<StarInstance> stars, ReadOnlySpan<float> columns,
            Span<int> ranks, float brightest, int floor, ref int count)
        {
            var reach = look.SearchSectors;
            var side = reach * 2 + 1;
            var shape = galaxy.Shape;
            var sectorSize = (float)galaxy.SectorSize;
            var seen = 0;
            for (var dy = -reach; dy <= reach; dy++)
            {
                var layer = shape.LayerFalloff(origin.Y + dy);
                for (var dz = -reach; dz <= reach; dz++)
                    for (var dx = -reach; dx <= reach; dx++)
                    {
                        var away2 = dx * dx + dy * dy + dz * dz;
                        if (away2 > reach * reach)
                            continue;
                        var nearest = MathF.Max(MathF.Sqrt(away2) - look.MarginSectors - look.Scatter * 1.7321f, look.NearestSectors);
                        var dimming = MathF.Pow(nearest, -look.Falloff);
                        var share = SkyStarBake.MatterShare(look, columns[(dz + reach) * side + dx + reach] * layer);
                        if (brightest * look.LuminosityMax * share * dimming <= look.Cutoff)
                            continue;
                        var sector = origin.Offset(dx, dy, dz);
                        var luminous = look.Brightness * SkyStarBake.Luminosity(galaxy, look, sector) * share;
                        if (luminous * (brightest / look.Brightness) * dimming <= look.Cutoff)
                            continue;
                        var starClass = galaxy.StarClassOf(sector);
                        var own = luminous * classBrightness[starClass];
                        var shown = own * dimming - look.Cutoff;
                        if (!(shown > 0f))
                            continue;
                        var rank = SkyStarBake.Rank(shown / look.Cutoff);
                        seen++;
                        if (!ranks.IsEmpty)
                            ranks[rank]++;
                        if (rank < floor || count >= stars.Length)
                            continue;
                        var color = galaxy.StarClasses[starClass].Color;
                        var place = SkyStarBake.Place(galaxy, look, sector);
                        stars[count++] = new StarInstance
                        {
                            PositionBrightness = new float4((dx + place.X) * sectorSize, (dy + place.Y) * sectorSize, (dz + place.Z) * sectorSize, own),
                            Color = new float4(color.X, color.Y, color.Z, 0f),
                        };
                    }
            }

            return seen;
        }
    }

    [Fact]
    public void TheQuickSearchMakesTheVerySetTheLongOneDoes()
    {
        var places = new[]
        {
            new SectorCoord(0, 0, 0), new SectorCoord(3, -1, 7), new SectorCoord(-34, 0, -38), new SectorCoord(30, 0, 100), new SectorCoord(290, 0, 100),
            new SectorCoord(0, 14, 0), new SectorCoord(-150, 60, 100), new SectorCoord(-5, 0, 0), new SectorCoord(127, -1, -127),
        };
        // The shipped look, and looks that move every figure the search's tables are made from: how stars dim, how
        // their luminosity is spread and capped, how the void is filled, how far the camera may go, how few fit.
        var looks = new[]
        {
            Look,
            LookWith(("\"searchSectors\": 40", "\"searchSectors\": 12"), ("\"luminositySpread\": 0.65", "\"luminositySpread\": 0")),
            LookWith(("\"searchSectors\": 40", "\"searchSectors\": 16"), ("\"luminositySpread\": 0.65", "\"luminositySpread\": 0.02"), ("\"cutoff\": 0.14", "\"cutoff\": 0.9")),
            LookWith(("\"searchSectors\": 40", "\"searchSectors\": 16"), ("\"luminositySpread\": 0.65", "\"luminositySpread\": 2"), ("\"luminosityMax\": 300", "\"luminosityMax\": 100000")),
            LookWith(("\"searchSectors\": 40", "\"searchSectors\": 24"), ("\"luminosityMax\": 300", "\"luminosityMax\": 1"), ("\"cutoff\": 0.14", "\"cutoff\": 0.01")),
            LookWith(("\"searchSectors\": 40", "\"searchSectors\": 20"), ("\"falloff\": 1.5", "\"falloff\": 0.6"), ("\"voidShare\": 0.03", "\"voidShare\": 0.5")),
            LookWith(("\"searchSectors\": 40", "\"searchSectors\": 20"), ("\"falloff\": 1.5", "\"falloff\": 3"), ("\"voidShare\": 0.03", "\"voidShare\": 0"), ("\"cutoff\": 0.14", "\"cutoff\": 0.002")),
            LookWith(("\"max\": 8000", "\"max\": 150")),
            LookWith(("\"max\": 8000", "\"max\": 3"), ("\"searchSectors\": 40", "\"searchSectors\": 20")),
        };
        var compared = 0;
        var culled = 0;
        foreach (var seed in new[] { DefaultSeed, 42UL })
            foreach (var look in looks)
            {
                var galaxy = Galaxy(seed);
                var classes = ClassBrightness(galaxy, look);
                var columns = new float[SkyStarBake.ColumnCount(look.Stars)];
                var ranks = new int[SkyStarBake.Ranks];
                var quick = new StarInstance[look.Stars.Max];
                var slow = new StarInstance[look.Stars.Max];
                foreach (var origin in places)
                {
                    var expected = StarsTheLongWay(galaxy, look.Stars, classes, origin, slow);
                    var count = SkyStarBake.Build(galaxy, look.Stars, classes, origin, quick, columns, ranks);
                    Assert.Equal(expected, count);
                    // Bit for bit and in the same order: a star's place, its brightness and its colour.
                    Assert.True(MemoryMarshal.AsBytes<StarInstance>(slow.AsSpan(0, expected)).SequenceEqual(MemoryMarshal.AsBytes<StarInstance>(quick.AsSpan(0, count))), $"seed {seed}, origin {origin}");

                    // Made in turns, however short, it is the same set again.
                    var progress = default(SkyStarBake.StarProgress);
                    var turns = 0;
                    while (!SkyStarBake.Advance(galaxy, look.Stars, classes, origin, quick, columns, ranks, ref progress, 0))
                        turns++;
                    Assert.Equal(expected, progress.Count);
                    Assert.True(turns >= look.Stars.SearchSectors * 2, $"{turns} turns");
                    Assert.True(MemoryMarshal.AsBytes<StarInstance>(slow.AsSpan(0, expected)).SequenceEqual(MemoryMarshal.AsBytes<StarInstance>(quick.AsSpan(0, expected))));
                    compared += expected;
                    culled++;
                }
            }

        Assert.True(compared > 50_000, $"{compared} stars compared");
        Assert.Equal(2 * looks.Length * places.Length, culled);
    }

    [Fact]
    public void WithRoomForHardlyAnyStarsTheBrightestStillCome()
    {
        var galaxy = Galaxy();
        var classes = ClassBrightness(galaxy, Look);
        var columns = new float[SkyStarBake.ColumnCount(Look.Stars)];
        var all = new StarInstance[SkyLook.StarCapacity];
        var origin = new SectorCoord(-34, 0, -38);
        var allCount = SkyStarBake.Build(galaxy, Look.Stars, classes, origin, all, columns, new int[SkyStarBake.Ranks]);
        Assert.True(allCount > 1000);
        // The most one cell of the ranking holds, so room under it is room the brightest cell alone can overfill.
        var ranks = new int[SkyStarBake.Ranks];
        for (var i = 0; i < allCount; i++)
        {
            var star = all[i];
            var sectors = new Vector3(star.PositionBrightness.X, star.PositionBrightness.Y, star.PositionBrightness.Z).Length() / (float)galaxy.SectorSize;
            ranks[SkyStarBake.Rank(SkyStarBake.Shown(Look.Stars, star.PositionBrightness.W, MathF.Max(sectors, Look.Stars.NearestSectors)) / Look.Stars.Cutoff)]++;
        }

        // Every size of room from one star up: never an empty sky where there are stars to show, never more than fit.
        foreach (var room in new[] { 1, 2, 3, 5, 8, 20, 60, 200 })
        {
            var few = new StarInstance[room];
            var count = SkyStarBake.Build(galaxy, Look.Stars, classes, origin, few, columns, new int[SkyStarBake.Ranks]);
            Assert.InRange(count, 1, room);
            // Each is a star of the whole set.
            for (var i = 0; i < count; i++)
                Assert.True(all.AsSpan(0, allCount).Contains(few[i]));
        }

        Assert.True(ranks.Max() > 1, "no cell of the ranking held two stars: the case was not tried");
    }

    [Fact]
    public void AGalaxyWithMoreStarClassesThanAnyBeforeItIsGivenItsSky()
    {
        // Ninety classes: more than the dome has room for when it is made. The classes are the shipped ones over and
        // over, so the look names them all.
        var galaxy = Galaxy();
        var many = new StarClass[90];
        for (var i = 0; i < many.Length; i++)
            many[i] = galaxy.StarClasses[i % galaxy.StarClasses.Length];
        var wide = Galaxy(7);
        typeof(Galaxy).GetProperty(nameof(Prospect.Game.World.Galaxy.StarClasses))!.SetValue(wide, many);
        // The share each class has of the sectors is kept beside the classes.
        typeof(Galaxy).GetField("_totalStarWeight", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(wide, many.Sum(one => one.Weight));
        Assert.Equal(90, wide.StarClasses.Length);

        using var rig = new Rig(SmallLook());
        var frame = rig.Settle(galaxy, default(Double3));
        Assert.True(frame.StarCount > 0);
        frame = rig.Settle(wide, default(Double3));
        Assert.True(frame.Baked);
        Assert.True(frame.StarCount > 0);

        // And the set is the one the search makes with every class's brightness, the late ones included.
        var look = rig.Look.Stars;
        var expected = new StarInstance[look.Max];
        var count = SkyStarBake.Build(wide, look, ClassBrightness(wide, rig.Look), default, expected, new float[SkyStarBake.ColumnCount(look)], new int[SkyStarBake.Ranks]);
        Assert.Equal(count, frame.StarCount);
        Assert.True(expected.AsSpan(0, count).SequenceEqual(rig.Dome.Stars.AsSpan(0, count)));
        var late = false;
        for (var i = 0; i < 2000 && !late; i++)
            late = wide.StarClassOf(new SectorCoord(i % 40 - 20, 0, i / 40 - 20)) >= 64;
        Assert.True(late, "no star of a class past the sixty-fourth: the case was not tried");
    }

    [Fact]
    public void ATexelIsAlwaysAFigureAHalfFloatHolds()
    {
        var galaxy = Galaxy();
        // The brightest and the dimmest the look file allows, from inside the core where the most light is gathered.
        foreach (var look in new[]
        {
            LookWith(("\"brightness\": 0.6", "\"brightness\": 1000"), ("\"discColor\": [0.75, 0.82, 1.0]", "\"discColor\": [4, 4, 4]"), ("\"curve\": 3", "\"curve\": 0.5")),
            LookWith(("\"brightness\": 0.6", "\"brightness\": 0")),
            Look,
        })
        {
            var table = Table(galaxy);
            var eye = new Double3(galaxy.Shape.Center.X, galaxy.Shape.Center.Y, galaxy.Shape.Center.Z);
            var reference = GalaxySkyBake.Reference(table, galaxy.Shape, look.Galaxy, eye, new float[look.Galaxy.Exposure.Samples]);
            var texels = new Half[16 * 16 * GalaxySkyBake.Channels];
            for (var face = 0; face < SkyCube.Faces; face++)
            {
                GalaxySkyBake.Face(table, galaxy.Shape, look.Galaxy, eye, reference, face, 16, texels);
                foreach (var texel in texels)
                    Assert.True(Half.IsFinite(texel) && (float)texel >= 0f, $"a texel is {texel}");
            }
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
        var inRuns = 0f;
        var inTurns = 0;
        // The pieces a slice makes them in: rows of the table, runs of the exposure, a strip, a turn of the stars.
        while (probe.Measuring())
        {
            table.Begin(galaxy.Shape, galaxy.Seed, Look.Galaxy);
            for (var row = 0; row < table.Rows; row += 16)
                table.BuildRows(galaxy.Shape, galaxy.Seed, Look.Galaxy, row, row + 16);
            for (var row = 0; row < table.CoarseRows; row += 16)
                table.BuildCoarseRows(row, Math.Min(table.CoarseRows, row + 16));
            table.Finish(galaxy.Shape, galaxy.Seed, Look.Galaxy);
        }

        while (probe.Measuring())
        {
            for (var from = 0; from < samples.Length; from += 32)
                GalaxySkyBake.ReferenceSamples(table, galaxy.Shape, Look.Galaxy, new Double3(4, 0.5, 2), samples, from, Math.Min(samples.Length, from + 32));
            inRuns = GalaxySkyBake.ReferenceOf(Look.Galaxy, samples);
        }

        Assert.Equal(reference, inRuns);

        while (probe.Measuring())
            GalaxySkyBake.Strip(table, galaxy.Shape, Look.Galaxy, new Double3(4, 0.5, 2), reference, 3, 24, 7, 8, 16, texels);
        var turns = 0;
        while (probe.Measuring())
        {
            var progress = default(SkyStarBake.StarProgress);
            while (!SkyStarBake.Advance(galaxy, look, classes, new SectorCoord(5, 0, -3), stars, columns, ranks, ref progress, 0))
                turns++;
            inTurns = progress.Count;
        }

        Assert.True(turns > 0);
        Assert.Equal(count, inTurns);
        Assert.Equal(0, probe.Bytes);
    }

    [Fact]
    public void TheShadersReadWhatTheFrameConstantsAndAStarCarry()
    {
        // The sky's seven vectors close the frame block, in this order, on both sides.
        var frame = Shader("frame.glsl");
        var order = new[] { "vec4 skyCamera;", "vec4 skyStars;", "vec4 skyStarSize;", "vec4 skyBlend;", "vec4 skyStarLight;", "vec4 skyGrain;", "vec4 skyPoints;" };
        var at = -1;
        foreach (var name in order)
        {
            var next = frame.IndexOf(name, StringComparison.Ordinal);
            Assert.True(next > at, name);
            at = next;
        }

        Assert.Equal(frame.LastIndexOf("vec4 ", StringComparison.Ordinal), at);
        var total = Marshal.SizeOf<FrameConstants>();
        Assert.Equal(total - 112, Marshal.OffsetOf<FrameConstants>(nameof(FrameConstants.SkyCamera)).ToInt32());
        Assert.Equal(total - 96, Marshal.OffsetOf<FrameConstants>(nameof(FrameConstants.SkyStars)).ToInt32());
        Assert.Equal(total - 80, Marshal.OffsetOf<FrameConstants>(nameof(FrameConstants.SkyStarSize)).ToInt32());
        Assert.Equal(total - 64, Marshal.OffsetOf<FrameConstants>(nameof(FrameConstants.SkyBlend)).ToInt32());
        Assert.Equal(total - 48, Marshal.OffsetOf<FrameConstants>(nameof(FrameConstants.SkyStarLight)).ToInt32());
        Assert.Equal(total - 32, Marshal.OffsetOf<FrameConstants>(nameof(FrameConstants.SkyGrain)).ToInt32());
        Assert.Equal(total - 16, Marshal.OffsetOf<FrameConstants>(nameof(FrameConstants.SkyPoints)).ToInt32());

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
