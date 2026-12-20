using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// The mining laser's content and its design files: the block and its tiers, <c>content/rules/mining.json</c>, the
/// version 7 design file with its per-mount group, and the version 5 design bytes.
/// </summary>
public sealed class MiningLaserContentTests
{
    private static readonly GameContent Shipped = GameContent.Load();

    private static string Refused(Action load)
    {
        var e = Assert.ThrowsAny<Exception>(load);
        Assert.IsAssignableFrom<InvalidDataException>(e);
        return e.Message;
    }

    /// <summary>The shipped mining laser part's figures, as every laser rule reads them.</summary>
    private static LaserSpec Laser
    {
        get
        {
            var miner = TestShips.Example(Shipped, "miner");
            return miner.Mounts[miner.Lasers[0]].Type.Laser!;
        }
    }

    [Fact]
    public void TheMiningLaserIsCommonWithItsFigures()
    {
        var laser = Laser;
        Assert.Equal((60f, 1.0f, 0.25f, 6f, 40f, ModuleQuality.Common), (laser.Range, laser.CutRadius, laser.CutRate, laser.Power, laser.GimbalDegrees, laser.Quality));

        // Its heat: twenty seconds of firing to overheat, fifteen to cool from full, and shut down until 30 %.
        Assert.Equal((1f / 20f, 1f / 15f, 0.3f), (laser.HeatRate, laser.CoolRate, laser.UnlockHeat));
        Assert.Equal(MathF.Cos(40f * MathF.PI / 180f), laser.GimbalCosine);
    }

    [Fact]
    public void TheGimbalLimitIsTheOneRuleForWhetherABeamMayLeaveTheFace()
    {
        var laser = Laser;
        var outward = System.Numerics.Vector3.UnitY;
        Assert.True(laser.WithinGimbal(outward, outward));
        Assert.True(laser.WithinGimbal(outward, System.Numerics.Vector3.Normalize(new(MathF.Sin(39f * MathF.PI / 180f), MathF.Cos(39f * MathF.PI / 180f), 0))));
        Assert.False(laser.WithinGimbal(outward, System.Numerics.Vector3.Normalize(new(MathF.Sin(41f * MathF.PI / 180f), MathF.Cos(41f * MathF.PI / 180f), 0))));
        Assert.False(laser.WithinGimbal(outward, System.Numerics.Vector3.UnitX));
        Assert.False(laser.WithinGimbal(outward, -outward));
    }

    [Theory]
    [InlineData("range", 0.0)]
    [InlineData("range", 1001.0)]
    [InlineData("cutRadius", 0.0)]
    [InlineData("cutRadius", 2.5)]
    [InlineData("cutRate", -1.0)]
    [InlineData("cutRate", 11.0)]
    [InlineData("power", 0.0)]
    [InlineData("power", 10001.0)]
    [InlineData("gimbalDegrees", 0.0)]
    [InlineData("gimbalDegrees", 90.0)]
    [InlineData("gimbalDegrees", 120.0)]
    public void ALaserFigureOutsideItsBoundsIsRefused(string key, double value) =>
        Refused(() => MiningFixtures.Make(laser: laser => laser[key] = value));

    [Fact]
    public void ALaserOfNoKnownQualityIsRefused() => Refused(() => MiningFixtures.Make(laser: laser => laser["quality"] = "Mythic"));

    [Fact]
    public void ACutRadiusThatNoScrapeMayHaveOrABiteWiderThanTheBeamIsRefusedWhenTheContentLoads()
    {
        // The laser's 1 m cut is below a least scrape radius of 1.2 m.
        var radius = Refused(() => MiningFixtures.Make(other: copy => copy.Replace("rules/rock_edits.json", "\"minRadiusMetres\": 0.25", "\"minRadiusMetres\": 1.2")
            .Replace("rules/rock_edits.json", "\"radiusMetres\": 1", "\"radiusMetres\": 1.5")));
        Assert.Contains("scrape radius", radius);

        // Or above the greatest.
        Refused(() => MiningFixtures.Make(other: copy => copy.Replace("rules/rock_edits.json", "\"maxRadiusMetres\": 2", "\"maxRadiusMetres\": 0.4").Replace("rules/rock_edits.json", "\"radiusMetres\": 1", "\"radiusMetres\": 0.3")));

        // A bite of 2.2 m is more than the 2 m the beam is wide.
        var bite = Refused(() => MiningFixtures.Make(other: copy => copy.Replace("rules/mining.json", "\"biteMetres\": 0.5", "\"biteMetres\": 2.2")));
        Assert.Contains("bite", bite);
    }

    private static readonly string MiningJson = File.ReadAllText(Path.Combine(Prospect.Engine.IO.AppPaths.Content(), "rules", "mining.json"));

    private static MiningRules Parse(string text) => MiningRules.Parse(Encoding.UTF8.GetBytes(text));

    [Fact]
    public void TheShippedMiningFiguresParseToTicksAndLimits()
    {
        var rules = Shipped.Mining;
        Assert.Equal(0.5f, rules.BiteMetres);
        Assert.Equal(9, rules.EditIntervalTicks);
        Assert.Equal(30, rules.StrokeGapTicks);
        Assert.Equal(1f, rules.MoveRadii);
        Assert.Equal(16, rules.MaxLasersPerHull);
        Assert.Equal(400f, rules.MaxAimOffsetMetres);
        Assert.Equal(400f, rules.ChunkOreKg);
        Assert.Equal(0.125f, rules.OreYieldShare);
        Assert.Equal(0.25f, rules.ChunkRockShare);
        Assert.Equal(400f / 0.75f, rules.ChunkMaxMassKg, 3);
        Assert.Equal(1f, rules.ChunkIntakeMetres);
        Assert.Equal(0.15f, rules.ChunkIntakeMarginMetres);
        Assert.Equal(3000f, rules.ChunkDensity);
        Assert.Equal(2f, rules.ChunkSpeed);
        Assert.Equal(1.2f, rules.ChunkSpin);
        Assert.Equal(64, rules.ChunksPerSector);
        Assert.Equal(30L * 60 * 60, rules.ChunkLifetimeTicks);
        Assert.Equal(0.3f, rules.ChunkRestitution);
        Assert.Equal(512, rules.ChunkContactBudget);
        Assert.Equal(Shipped.Mining.ChunkOreKg, Parse(MiningJson).ChunkOreKg);

        // The heaviest chunk goes through the smallest hopper's intake with its margin to spare.
        var edge = 2 * rules.ChunkHalf(rules.ChunkMaxMassKg);
        Assert.True(edge <= rules.ChunkIntakeMetres - rules.ChunkIntakeMarginMetres,
            $"the heaviest chunk is {edge:0.###} m across and the intake takes {rules.ChunkIntakeMetres - rules.ChunkIntakeMarginMetres:0.###} m");

        // A lifetime of zero is allowed: such chunks never end.
        Assert.Equal(0L, Parse(MiningJson.Replace("\"lifetimeMinutes\": 30", "\"lifetimeMinutes\": 0")).ChunkLifetimeTicks);
        // The capsule a scrape takes out: its cross-section and the length it swept, times the bite, in kilograms of rock.
        Assert.Equal((Math.PI * 0.25 + 2 * 0.5 * 2) * rules.BiteMetres * 2.5 * 1000, rules.ScrapeKg(0.5f, 2f, 2.5f), 6);
    }

    [Theory]
    [InlineData("\"biteMetres\": 0.5", "\"biteMetres\": 0.01")]
    [InlineData("\"biteMetres\": 0.5", "\"biteMetres\": 5")]
    [InlineData("\"editSeconds\": 0.15", "\"editSeconds\": 0")]
    [InlineData("\"editSeconds\": 0.15", "\"editSeconds\": 11")]
    [InlineData("\"strokeGapSeconds\": 0.5", "\"strokeGapSeconds\": 0")]
    [InlineData("\"strokeGapSeconds\": 0.5", "\"strokeGapSeconds\": 20")]
    [InlineData("\"moveRadii\": 1", "\"moveRadii\": 0.05")]
    [InlineData("\"moveRadii\": 1", "\"moveRadii\": 9")]
    [InlineData("\"maxPerHull\": 16", "\"maxPerHull\": 0")]
    [InlineData("\"maxPerHull\": 16", "\"maxPerHull\": 65")]
    [InlineData("\"maxAimOffsetMetres\": 400", "\"maxAimOffsetMetres\": 0")]
    [InlineData("\"maxAimOffsetMetres\": 400", "\"maxAimOffsetMetres\": 10001")]
    [InlineData("\"oreKg\": 400", "\"oreKg\": 0.5")]
    [InlineData("\"oreKg\": 400", "\"oreKg\": 2000000")]
    [InlineData("\"yieldShare\": 0.125", "\"yieldShare\": 0")]
    [InlineData("\"yieldShare\": 0.125", "\"yieldShare\": 1.5")]
    [InlineData("\"rockShare\": 0.25", "\"rockShare\": -0.1")]
    [InlineData("\"rockShare\": 0.25", "\"rockShare\": 1")]
    [InlineData("\"intakeMetres\": 1.0", "\"intakeMetres\": 0")]
    [InlineData("\"intakeMetres\": 1.0", "\"intakeMetres\": 101")]
    [InlineData("\"intakeMarginMetres\": 0.15", "\"intakeMarginMetres\": 0")]
    [InlineData("\"intakeMarginMetres\": 0.15", "\"intakeMarginMetres\": 11")]
    [InlineData("\"densityKgPerCubicMetre\": 3000", "\"densityKgPerCubicMetre\": 99")]
    [InlineData("\"densityKgPerCubicMetre\": 3000", "\"densityKgPerCubicMetre\": 30001")]
    [InlineData("\"speed\": 2", "\"speed\": -1")]
    [InlineData("\"speed\": 2", "\"speed\": 51")]
    [InlineData("\"spin\": 1.2", "\"spin\": 21")]
    [InlineData("\"perSector\": 64", "\"perSector\": 0")]
    [InlineData("\"perSector\": 64", "\"perSector\": 257")]
    [InlineData("\"lifetimeMinutes\": 30", "\"lifetimeMinutes\": -1")]
    [InlineData("\"lifetimeMinutes\": 30", "\"lifetimeMinutes\": 1441")]
    [InlineData("\"restitution\": 0.3", "\"restitution\": 1.5")]
    [InlineData("\"restitution\": 0.3", "\"restitution\": -0.1")]
    [InlineData("\"contactBudget\": 512", "\"contactBudget\": 0")]
    [InlineData("\"contactBudget\": 512", "\"contactBudget\": 4097")]
    public void AMiningFigureOutOfRangeIsRefused(string was, string becomes)
    {
        Assert.Contains(was, MiningJson);
        Assert.Contains("mining.json", Refused(() => Parse(MiningJson.Replace(was, becomes))));
    }

    [Fact]
    public void AMiningFileMissingAFigureOrHoldingNoNumberIsNotAccepted()
    {
        Assert.ThrowsAny<Exception>(() => Parse(MiningJson.Replace("\"restitution\": 0.3,", "")));
        Assert.ThrowsAny<Exception>(() => Parse(MiningJson.Replace("\"oreKg\": 400", "\"oreKg\": \"forty\"")));
        Assert.ThrowsAny<Exception>(() => Parse("{}"));
    }

    [Fact]
    public void AChunkThatWouldNotGoThroughTheSmallestHoppersIntakeIsRefusedWhereItIsSet()
    {        // The ore mark, the rock that may ride with it and the density set a chunk's size together, so a mark that makes
        // a lump larger than the intake less its margin is refused when the file is read, not found out when one breaks
        // off. This mark is 2,000 kg: 2,667 kg with its rock, 0.96 m across, and the intake takes no such lump.
        var rules = Shipped.Mining;
        Assert.True(2 * rules.ChunkHalf(2_667f) > rules.ChunkIntakeMetres - rules.ChunkIntakeMarginMetres);
        Assert.Contains("mining.json", Refused(() => Parse(MiningJson.Replace("\"oreKg\": 400", "\"oreKg\": 2000"))));

        // The margin has to leave an opening to go through, and the figures of the shipped file fit theirs.
        Assert.Contains("mining.json", Refused(() => Parse(MiningJson.Replace("\"intakeMarginMetres\": 0.15", "\"intakeMarginMetres\": 1.0"))));
        Assert.True(2 * rules.ChunkHalf(rules.ChunkMaxMassKg) <= rules.ChunkIntakeMetres - rules.ChunkIntakeMarginMetres);
    }

    [Fact]
    public void AtEveryDensityTheLargestMarkThatFitsTheIntakeIsTakenAndTheNextLumpIsNot()
    {
        // Density is what turns a mass into a size, so the size rule is swept over every density the file may hold: the
        // mark whose chunk just fits the intake less its margin parses, and a fifth more of it does not.
        var rules = Shipped.Mining;
        var edge = rules.ChunkIntakeMetres - rules.ChunkIntakeMarginMetres;
        for (var density = 100f; density <= 30_000f; density *= 1.5f)
        {
            var most = edge * edge * edge * density;
            var mark = most * (1 - rules.ChunkRockShare);
            string At(float share) => MiningJson
                .Replace("\"densityKgPerCubicMetre\": 3000", $"\"densityKgPerCubicMetre\": {density.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}")
                .Replace("\"oreKg\": 400", $"\"oreKg\": {(mark * share).ToString("0.####", System.Globalization.CultureInfo.InvariantCulture)}");

            var fits = Parse(At(0.95f));
            Assert.True(2 * fits.ChunkHalf(fits.ChunkMaxMassKg) <= fits.ChunkIntakeMetres - fits.ChunkIntakeMarginMetres);
            Assert.True(fits.ChunkMaxMassKg > 0.9f * most, $"{fits.ChunkMaxMassKg} kg at {density} kg a cubic metre");
            Assert.Contains("mining.json", Refused(() => Parse(At(1.2f))));
        }
    }

    [Fact]
    public void TheGroupHelpersMapGroupsToBitsAndDigits()
    {
        Assert.Equal(1, ActionGroups.Bit(1));
        Assert.Equal(512, ActionGroups.Bit(10));
        Assert.Equal(0, ActionGroups.Bit(0));
        Assert.Equal(0, ActionGroups.Bit(11));
        Assert.Equal(ActionGroups.AllMask, (ushort)Enumerable.Range(1, 10).Sum(g => ActionGroups.Bit(g)));
        Assert.Equal(0, ActionGroups.Digit(10));
        Assert.Equal(7, ActionGroups.Digit(7));

        var mount = new DesignMount(0, new BlockType { Id = "laser", Name = "Laser", Mass = 1, Hull = 1, Laser = Laser }, 4);
        Assert.Equal(4, ActionGroups.Effective(mount, ActionGroups.NotOverridden));
        Assert.Equal(7, ActionGroups.Effective(mount, 7));
        Assert.Equal(0, ActionGroups.Effective(mount, 0));
    }

    [Fact]
    public void ADesignListsItsLasersInMountOrderAndAPodWithoutOnesHasNone()
    {
        var design = MiningFixtures.Content.Starter;
        var mounts = design.Mounts.ToArray();
        Assert.Equal(Enumerable.Range(0, mounts.Length).Where(i => mounts[i].Type.Laser is not null), design.Lasers);
        Assert.Empty(Shipped.Starter.Lasers);
        Assert.Equal(3, new[] { MiningFixtures.PartA(design), MiningFixtures.PartB(design), MiningFixtures.PartC(design) }.Distinct().Count());
        Assert.Equal(1, mounts[design.Lasers[MiningFixtures.PartA(design)]].Group);
        Assert.Equal(2, mounts[design.Lasers[MiningFixtures.PartB(design)]].Group);
        Assert.Equal(0, mounts[design.Lasers[MiningFixtures.PartC(design)]].Group);
    }
}
