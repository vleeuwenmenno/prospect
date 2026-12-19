using System.Numerics;
using System.Text.Json.Nodes;
using Prospect.Client.Screens;
using Prospect.Game.Client;
using Prospect.Game.Server;
using Prospect.Game.World;
using Xunit;
using ShipEditor = Prospect.Client.World.ShipEditor;

namespace Prospect.Tests;

/// <summary>
/// What a ship of parts senses and charts (docs/roadmap/ships-rework.md, "P6 as built"): its cockpit's sensor, as
/// far as the part catalogue's figure says; a sector scan from the part that charts; and the drive data the
/// catalogue must hold. The rules are <see cref="PartHull.SensorReach"/>, the stand-in blocks' sensor and charting
/// flags, <see cref="GasSensors"/> with a reach of the sensor's own, and <see cref="PartAdmission"/>.
/// </summary>
public class PartShipSensorTests(ITestOutputHelper output)
{
    private static readonly GameContent Shipped = PartShipRig.Shipped;
    private static readonly GameContent Fitted = Shipped.WithPartShip();
    private static HullDesign Ship => Fitted.Designs[^1];

    /// <summary>A copy of the shipped content whose part catalogue was changed, entry by entry.</summary>
    private static ContentCopy Catalogue(Action<JsonObject> change)
    {
        var files = new ContentCopy();
        var root = JsonNode.Parse(files.Read("parts/industrial.json"))!;
        foreach (var part in root["parts"]!.AsArray()) change(part!.AsObject());
        files.Write("parts/industrial.json", root.ToJsonString());
        return files;
    }

    private static bool Is(JsonObject part, string id, string? size = null) =>
        (string)part["id"]! == id && (size is null || (string)part["size"]! == size);

    private static ulong[] Alive(HullDesign design, params int[] lost)
    {
        var alive = new ulong[BlockSet.WordCount(design.BlockCount)];
        for (var i = 0; i < design.BlockCount; i++) BlockSet.Add(alive, i);
        foreach (var part in lost) BlockSet.Remove(alive, part);
        return alive;
    }

    [Fact]
    public void AShipSensesAsFarAsItsLivePartsFiguresSayAndItsCockpitIsItsSensorAndItsChart()
    {
        // The Skiff's cockpit senses 5 km, the figure of the catalogue, and is the one part that charts.
        var ship = Ship;
        Assert.Equal(5000, ship.PartSensorReach(default));
        Assert.Equal(5000, ship.PartSensorReach(Alive(ship)));

        // The longest reach any part of the catalogue has is the M sensor mast's: the gas cache is sized for it.
        Assert.Equal(12000, Shipped.Parts.SensorReach);
        for (var i = 0; i < ship.BlockCount; i++)
            Assert.Equal((i == 0, i == 0), (ship.Types[i].Sensor, ship.Types[i].Charting));

        // Without the part that senses, nothing does: whoever asks gives such a hull the proximity radius.
        Assert.Equal(0, ship.PartSensorReach(Alive(ship, 0)));
        Assert.Equal(5000, ship.PartSensorReach(Alive(ship, 1, 20)));

        // A ship of blocks is not asked this way: its sensor blocks sense the content's one radius.
        var pod = Shipped.Designs[Shipped.PodDesign];
        Assert.Equal(0, pod.PartSensorReach(default));

        // What the Ship window words: the reach and whether the hull charts, for both kinds of ship.
        var rules = Shipped.Exploration;
        Assert.Equal((5000, true), (SensorCoverage.RangeOf(ship, Alive(ship), rules, out var charts), charts));
        Assert.Equal((rules.ProximityRadius, false), (SensorCoverage.RangeOf(ship, Alive(ship, 0), rules, out charts), charts));
        Assert.Equal((rules.SensorRadius, true), (SensorCoverage.RangeOf(pod, default, rules, out charts), charts));

        // The figure is the catalogue's: another figure there, another reach, and the longest of the catalogue is
        // what a gas cache is sized by.
        using var files = Catalogue(part =>
        {
            if (Is(part, "cockpit", "S")) part["figures"]!["sensor"]!["fixed"] = 2.5;
            if (Is(part, "cockpit", "M")) part["figures"]!["sensor"]!["fixed"] = 20;
        });
        var changed = files.Load();
        Assert.Equal(2500, changed.WithPartShip().Designs[^1].PartSensorReach(default));
        Assert.Equal(2500, SensorCoverage.RangeOf(changed.WithPartShip().Designs[^1], default, changed.Exploration, out _));
        Assert.Equal(20000, changed.Parts.SensorReach);
        Assert.Equal(20000, SensorGasCache.RangeFor(changed.Galaxy, changed.Exploration, changed.Parts));

        // The shipped catalogue's longest is its M mast's 12 km, past the 5 km a ship of blocks senses.
        Assert.Equal(5000, Shipped.Exploration.SensorRadius);
        Assert.Equal(12000, SensorGasCache.RangeFor(Shipped.Galaxy, Shipped.Exploration, Shipped.Parts));
        Assert.NotEqual(Shipped.Identity, changed.Identity);
    }

    [Theory]
    [InlineData("a drive on a part that is no drive")]
    [InlineData("a drive of no kind")]
    [InlineData("a drive of an unknown kind")]
    [InlineData("a drive with no charging power")]
    [InlineData("a drive with no reach")]
    [InlineData("a drive whose reach overflows a sector's metres")]
    [InlineData("a part that charts and senses nothing")]
    [InlineData("a sensor past the longest a catalogue may name")]
    [InlineData("a sensor that reaches nowhere")]
    public void ACatalogueWhoseDriveOrSensorDataDoesNotHoldTogetherIsRefusedAtLoad(string what)
    {
        using var files = Catalogue(part =>
        {
            var figures = part["figures"]!.AsObject();
            switch (what)
            {
                case "a drive on a part that is no drive":
                    if (Is(part, "reactor", "S")) part["drive"] = "hyperspace";
                    break;
                case "a drive of no kind":
                    if (Is(part, "ftl", "S")) part.Remove("drive");
                    break;
                case "a drive of an unknown kind":
                    if (Is(part, "ftl", "M")) part["drive"] = "warp";
                    break;
                case "a drive with no charging power":
                    if (Is(part, "ftl", "S")) figures.Remove("ftlPower");
                    break;
                case "a drive with no reach":
                    if (Is(part, "ftl", "M")) figures["ftlRange"]!["fixed"] = 0;
                    break;
                case "a drive whose reach overflows a sector's metres":
                    if (Is(part, "ftl", "S")) figures["ftlRange"]!["fixed"] = PartCatalog.MaxFtlSectors * 2;
                    break;
                case "a part that charts and senses nothing":
                    if (Is(part, "reactor", "M")) part["charts"] = true;
                    break;
                case "a sensor past the longest a catalogue may name":
                    if (Is(part, "cockpit", "M")) figures["sensor"]!["fixed"] = PartCatalog.MaxSensorKilometres + 1;
                    break;
                case "a sensor that reaches nowhere":
                    if (Is(part, "cockpit", "S")) figures["sensor"]!["fixed"] = 0;
                    break;
                default:
                    throw new InvalidOperationException(what);
            }
        });
        var refusal = Assert.ThrowsAny<Exception>(() => files.Load());
        output.WriteLine($"{what}: {refusal.Message}");
        Assert.True(refusal is InvalidDataException || refusal.InnerException is InvalidDataException, refusal.ToString());
    }

    [Fact]
    public void AShipHasJumpDrivesOfOneKindAndEveryLiveOneAddsToTheCharge()
    {
        // A second drive type in a copy of the catalogue, the S drive again as a wormhole drive.
        using var files = new ContentCopy();
        var root = JsonNode.Parse(files.Read("parts/industrial.json"))!;
        var parts = root["parts"]!.AsArray();
        var drive = parts.First(part => Is(part!.AsObject(), "ftl", "S"))!.DeepClone().AsObject();
        drive["id"] = "ftlWormhole";
        drive["drive"] = "wormhole";
        drive["figures"]!["ftlRange"]!["fixed"] = 4;
        parts.Add(drive);
        files.Write("parts/industrial.json", root.ToJsonString());
        var content = files.Load();
        var skiff = JsonNode.Parse(files.Read("parts/skiff.json"))!;

        PartTree With(string type)
        {
            var copy = skiff.DeepClone();
            // The second drive takes the battery's socket in the aft bay, so no part changes its number.
            var socket = copy["parts"]!.AsArray()[14]!;
            Assert.Equal("battery", (string)socket["type"]!);
            socket["type"] = type;
            Assert.True(PartBytes.TryJson(content.Parts, System.Text.Encoding.UTF8.GetBytes(copy.ToJsonString()), out var tree, out var error), error);
            return tree!;
        }

        // Two kinds: no hull is made of it, by the one admission every part design passes.
        var mixed = With("ftlWormhole");
        Assert.Equal(PartRefusal.MixedDrives, PartAdmission.Check(mixed, out var problem));
        Assert.Contains("one kind", problem);
        var refused = Assert.Throws<InvalidDataException>(() => HullDesign.OfParts("Mixed", HullClass.Ship, Vector3.One, mixed, content.Rules, content.Blocks.Limits));
        Assert.Contains("one kind", refused.Message);

        // Two of one kind are admitted. The first the hull still has says the kind and the reach; each adds its power.
        var twin = With("ftl");
        Assert.Equal(PartRefusal.None, PartAdmission.Check(twin, out _));
        var design = HullDesign.OfParts("Twin", HullClass.Ship, Vector3.One, twin, content.Rules, content.Blocks.Limits);
        var drives = Enumerable.Range(0, design.BlockCount).Where(i => twin.Resolved[i].Definition.Role == "ftl").ToArray();
        Assert.Equal(2, drives.Length);
        Assert.Equal((FtlKind.Hyperspace, 16f, 10 * content.Rules.SectorSize), (design.Flight.Ftl, design.Flight.FtlPower, design.Flight.FtlMaxDistance));
        Assert.Equal((FtlKind.Hyperspace, 16f, design.Flight.FtlMaxDistance, design.Flight.FtlEnergy),
            (design.Stats.Ftl, design.Stats.FtlPower, design.Stats.FtlMaxDistance, design.Stats.FtlEnergy));
        design.PartFigures(Alive(design, drives[0]), default, out var one, out var sheet);
        Assert.Equal((FtlKind.Hyperspace, 8f), (one.Ftl, one.FtlPower));
        Assert.Equal(content.Rules.FtlEnergyPerTonne * one.Mass, one.FtlEnergy);
        Assert.Equal((one.Ftl, one.FtlPower, one.FtlEnergy), (sheet.Ftl, sheet.FtlPower, sheet.FtlEnergy));
        design.PartFigures(Alive(design, drives), default, out var none, out sheet);
        Assert.Equal((FtlKind.None, 0f, 0f), (none.Ftl, none.FtlPower, none.FtlMaxDistance));
        Assert.Equal((FtlKind.None, 0f, 0f), (sheet.Ftl, sheet.FtlPower, sheet.FtlMaxDistance));

        // The wormhole drive alone is the kind and the reach its entry names.
        var alone = JsonNode.Parse(files.Read("parts/skiff.json"))!;
        var list = alone["parts"]!.AsArray();
        list[^1]!["type"] = "ftlWormhole";
        Assert.True(PartBytes.TryJson(content.Parts, System.Text.Encoding.UTF8.GetBytes(alone.ToJsonString()), out var wormhole, out var why), why);
        var holed = HullDesign.OfParts("Holed", HullClass.Ship, Vector3.One, wormhole!, content.Rules, content.Blocks.Limits);
        Assert.Equal((FtlKind.Wormhole, 4 * content.Rules.SectorSize), (holed.Flight.Ftl, holed.Flight.FtlMaxDistance));
    }

    [Fact]
    public void ASensorOfItsOwnReachIsCutByGasAsTheContentsOneRadiusIs()
    {
        var galaxy = Shipped.Galaxy;
        var rules = Shipped.Exploration;
        GasCloudPlacement[] clouds = [new(default, new(Vector3.Zero, new Vector3(1000), 0))];
        Double3[] directions = [new(1, 0, 0), new(-1, 0.3, 0), new(0, 1, 0.2), new(0.4, -1, 0), new(0, 0.1, 1), new(0.2, 0, -1)];
        foreach (var sensor in new Double3[] { default, new(600, 0, 0), new(0, -900, 300), new(2500, 0, 0) })
            foreach (var direction in directions)
            {
                // With the content's radius the form that takes a reach is the other form, to the bit.
                Assert.Equal(GasSensors.Reach(galaxy, clouds, rules, sensor, direction), GasSensors.Reach(galaxy, clouds, rules, rules.SensorRadius, sensor, direction));

                // A sensor of its own reach is cut by gas exactly as every sensor would be were the content's radius
                // that figure: the gas takes a share of the sensor's own reach, not of another's.
                var short2 = rules with { SensorRadius = 2000 };
                Assert.Equal(GasSensors.Reach(galaxy, clouds, short2, sensor, direction), GasSensors.Reach(galaxy, clouds, rules, 2000, sensor, direction));
                var probe = sensor + direction * (1500 / direction.Length);
                Assert.Equal(GasSensors.Covers(galaxy, clouds, short2, sensor, probe), GasSensors.Covers(galaxy, clouds, rules, 2000, sensor, probe));

                // In clear space a sensor reaches exactly as far as its figure says.
                Assert.Equal(2000, GasSensors.Reach(galaxy, [], rules, 2000, sensor, direction));

                // In gas it reaches less far, and what it covers ends where its reach does.
                var reach = GasSensors.Reach(galaxy, clouds, rules, 2000, sensor, direction);
                Assert.InRange(reach, rules.ProximityRadius, 2000);
                var unit = direction * (1 / direction.Length);
                Assert.True(GasSensors.Covers(galaxy, clouds, rules, 2000, sensor, sensor + unit * (reach - 0.01)));
                Assert.False(GasSensors.Covers(galaxy, clouds, rules, 2000, sensor, sensor + unit * (reach + 0.01)));
                Assert.Equal(GasSensors.Covers(galaxy, clouds, rules, sensor, sensor + unit * 3000),
                    GasSensors.Covers(galaxy, clouds, rules, rules.SensorRadius, sensor, sensor + unit * 3000));
            }

        // Inside the cloud the shorter sensor loses reach, and less than the longer one loses: the gas costs a
        // share of the sensor's own reach for each stretch of it.
        var inside = GasSensors.Reach(galaxy, clouds, rules, 2000, default, new Double3(1, 0, 0));
        var wide = GasSensors.Reach(galaxy, clouds, rules, 5000, default, new Double3(1, 0, 0));
        Assert.True(inside < 2000 && wide < 5000 && inside < wide, $"2 km reaches {inside:0.0} m, 5 km reaches {wide:0.0} m");
        output.WriteLine($"from the middle of a 1 km cloud a 2 km sensor reaches {inside:0.0} m and a 5 km sensor {wide:0.0} m");
    }

    [Fact]
    public void TheClientDrawsEachSensorByItsOwnReach()
    {
        // Two sensors placed by hand in clear space, 20 km apart: the first with the content's radius, the second
        // with a reach of its own, as a ship of parts has.
        Double3[] positions = [new(0, 0, 0), new(20_000, 0, 0)];
        var coverage = new SensorCoverage
        {
            Positions = positions,
            Ids = [1, 2],
            Piloted = [true, false],
            Count = 2,
        };
        coverage.Configure(null, Shipped.Exploration, Shipped.Parts);
        coverage.Radius = Shipped.Exploration.SensorRadius;
        coverage.SetReach(1, 2000);
        Assert.Equal((5000, 2000), (coverage.RadiusOf(0), coverage.RadiusOf(1)));

        // What is covered, and the circle each cuts on a plane 1 km above it.
        Assert.True(coverage.Covers(new Double3(4900, 0, 0)));
        Assert.False(coverage.Covers(new Double3(5100, 0, 0)));
        Assert.True(coverage.Covers(new Double3(21_900, 0, 0)));
        Assert.False(coverage.Covers(new Double3(22_100, 0, 0)));
        Assert.Equal(Math.Sqrt(5000.0 * 5000 - 1000.0 * 1000), coverage.CrossSection(0, 1000));
        Assert.Equal(Math.Sqrt(2000.0 * 2000 - 1000.0 * 1000), coverage.CrossSection(1, 1000));
        Assert.Equal(0, coverage.CrossSection(1, 2500));

        // The sampled ring of each is its own sphere's circle.
        coverage.Refresh(0, activeOnly: false);
        Assert.True(coverage.Ring(0, out _, out _, out var nominal, out var samples));
        Assert.Equal(5000, nominal);
        Assert.All(samples.ToArray(), reach => Assert.Equal(5000, reach));
        Assert.True(coverage.Ring(1, out var x, out _, out nominal, out samples));
        Assert.Equal((20_000, 2000), (x, nominal));
        Assert.All(samples.ToArray(), reach => Assert.Equal(2000, reach));

        // A reach that changes (a sensing part lost, another left) is sampled again though nothing moved.
        coverage.SetReach(1, 3500);
        coverage.Refresh(0, activeOnly: false);
        Assert.True(coverage.Ring(1, out _, out _, out nominal, out samples));
        Assert.Equal(3500, nominal);
        Assert.All(samples.ToArray(), reach => Assert.Equal(3500, reach));

        // And given back the content's radius, it is a sensor like any other.
        coverage.SetReach(1, 0);
        Assert.Equal(5000, coverage.RadiusOf(1));
    }

    [Fact]
    public void TheCockpitsSensorDecidesWhatItsOwnerIsSent()
    {
        using var rig = new PartShipRig(configure: PartShipRig.OpenSpace);
        var hulls = rig.Hulls;
        var owner = rig.Info.Owner;
        var pod = (byte)rig.Server.Content.PodDesign;
        var at = rig.State.Position;

        // Two ships of nobody the player knows, 4 km and 6 km off: inside and outside the cockpit's 5 km.
        var near = hulls.Create(900, pod, rig.Field.Designs[pod], at + new Double3(0, 4000, 0));
        var far = hulls.Create(900, pod, rig.Field.Designs[pod], at + new Double3(0, -6000, 0));
        rig.Step(30);
        Assert.True(rig.Server.Covered(owner, hulls.State(near.Index).Position));
        Assert.False(rig.Server.Covered(owner, hulls.State(far.Index).Position));
        Assert.NotNull(rig.Seen(near.Packed));
        Assert.Null(rig.Seen(far.Packed));

        // The one that was seen flies out of reach and is no longer told; the other comes in and is.
        hulls.State(near.Index).Position = at + new Double3(0, 5200, 0);
        hulls.State(far.Index).Position = at + new Double3(0, -4800, 0);
        rig.Step(200);
        Assert.Null(rig.Seen(near.Packed));
        Assert.NotNull(rig.Seen(far.Packed));
        Assert.True((rig.Seen(far.Packed)!.Value.Position - hulls.State(far.Index).Position).Length < 1);
        rig.AssertNeverCorrected("while other ships came and went at the edge of its sensor");
    }

    [Theory]
    [InlineData(2.0, 1500, 2500)]
    [InlineData(8.0, 7500, 8500)]
    public void TheReachASessionSensesByIsTheCataloguesFigure(double kilometres, double inside, double outside)
    {
        // Another figure on the cockpit, in a copy of the content the server and the client both load.
        using var files = Catalogue(part =>
        {
            if (Is(part, "cockpit")) part["figures"]!["sensor"]!["fixed"] = kilometres;
        });
        using var rig = new PartShipRig(configure: PartShipRig.OpenSpace, content: files.Load());
        var hulls = rig.Hulls;
        var pod = (byte)rig.Server.Content.PodDesign;
        var at = rig.State.Position;
        var near = hulls.Create(900, pod, rig.Field.Designs[pod], at + new Double3(inside, 0, 0));
        var far = hulls.Create(900, pod, rig.Field.Designs[pod], at + new Double3(-outside, 0, 0));
        rig.Step(30);
        Assert.Equal(kilometres * 1000, rig.Design.PartSensorReach(hulls.Blocks(rig.Slot)));
        Assert.True(rig.Server.Covered(rig.Info.Owner, hulls.State(near.Index).Position));
        Assert.False(rig.Server.Covered(rig.Info.Owner, hulls.State(far.Index).Position));
        Assert.NotNull(rig.Seen(near.Packed));
        Assert.Null(rig.Seen(far.Packed));
    }

    [Fact]
    public void AShipWithNoSensingPartSeesWhatIsBesideItAndChartsNothing()
    {
        // The rule a ship of blocks with no sensor block has: the proximity radius, 250 m, and no scan. No shipped
        // ship of parts is without a cockpit, so the cockpit of a copy of the catalogue is made blind.
        using var files = Catalogue(part =>
        {
            if (!Is(part, "cockpit")) return;
            part["figures"]!.AsObject().Remove("sensor");
            part.Remove("charts");
        });
        using var rig = new PartShipRig(configure: PartShipRig.OpenSpace, content: files.Load());
        var hulls = rig.Hulls;
        var pod = (byte)rig.Server.Content.PodDesign;
        var at = rig.State.Position;
        var proximity = rig.Server.Content.Exploration.ProximityRadius;
        Assert.Equal(0, rig.Design.PartSensorReach(default));

        // The catalogue still has its masts, which this ship does not carry.
        Assert.Equal(12000, rig.Server.Content.Parts.SensorReach);
        var near = hulls.Create(900, pod, rig.Field.Designs[pod], at + new Double3(0, proximity - 60, 0));
        var far = hulls.Create(900, pod, rig.Field.Designs[pod], at + new Double3(0, -(proximity + 800), 0));
        rig.Step(30);
        Assert.True(rig.Server.Covered(rig.Info.Owner, hulls.State(near.Index).Position));
        Assert.False(rig.Server.Covered(rig.Info.Owner, hulls.State(far.Index).Position));
        Assert.NotNull(rig.Seen(near.Packed));
        Assert.Null(rig.Seen(far.Packed));

        rig.Clients[0].Input.RequestScan();
        rig.Step(20);
        Assert.Equal(ScanState.NoEquipment, rig.Snap().Exploration.Scan.State);
        rig.Step(rig.Server.Content.Exploration.ScanTicks + 20);
        Assert.Equal(0, rig.Snap().Exploration.ChartCount);
    }

    [Fact]
    public void TheCockpitChartsItsSectorAndTheServerKeepsTheCooldown()
    {
        using var rig = new PartShipRig(clients: 2, configure: PartShipRig.OpenSpace);
        var rules = rig.Server.Content.Exploration;
        var input = rig.Clients[0].Input;
        var sector = rig.Server.Galaxy.SectorOf(rig.State.Position);
        Assert.Equal(0, rig.Snap().Exploration.ChartCount);

        // A scan started and called off: nothing is charted, and the sector cools down all the same.
        input.RequestScan();
        rig.Step(30);
        var running = rig.Snap().Exploration.Scan;
        Assert.Equal((ScanState.Scanning, rig.Own, sector), (running.State, running.Hull, running.Sector));
        Assert.Equal(rules.ScanTicks, running.CompletesTick - running.StartedTick);
        input.CancelScan();
        rig.Step(10);
        var cancelled = rig.Snap().Exploration.Scan;
        Assert.Equal(ScanState.Cancelled, cancelled.State);
        Assert.Equal(0, rig.Snap().Exploration.ChartCount);
        input.RequestScan();
        rig.Step(10);
        Assert.Equal(ScanState.Cooldown, rig.Snap().Exploration.Scan.State);
        rig.Step((int)(cancelled.CooldownUntilTick - rig.Tick) + 5);

        // The scan itself, flown through: the sector is the owner's chart, and nobody else's.
        input.RequestScan();
        rig.Fly(new PlayerControls { Roll = 1 }, rules.ScanTicks + 20);
        var done = rig.Snap().Exploration;
        Assert.Equal(ScanState.Completed, done.Scan.State);
        Assert.Equal(1, done.ChartCount);
        Assert.Equal(sector, done.Charts[0].Sector);
        Assert.Equal(0, rig.Snap(1).Exploration.ChartCount);
        Assert.InRange(done.Scan.CooldownUntilTick - done.Scan.CompletesTick, rules.ScanCooldownTicks, rules.ScanCooldownTicks + 2);

        // The cooldown is the server's: a request inside it is refused and does not move it; after it a scan runs.
        var until = done.Scan.CooldownUntilTick;
        input.RequestScan();
        rig.Step(10);
        Assert.Equal((ScanState.Cooldown, until), (rig.Snap().Exploration.Scan.State, rig.Snap().Exploration.Scan.CooldownUntilTick));
        rig.Step((int)(until - rig.Tick) + 5);
        input.RequestScan();
        rig.Step(10);
        Assert.Equal(ScanState.Scanning, rig.Snap().Exploration.Scan.State);

        // A chart takes the risk out of a jump there: what the course menu reads says so for this ship.
        var target = rig.State.Position + new Double3(0, 0, -(rules.BlindSafeDistance + 100_000));
        var blind = JumpRules.Evaluate(rig.State.Position, target, rig.Hulls.Flight(rig.Slot), rules, charted: false);
        Assert.True(blind.CanIssueOrder && blind.Risk > 0);
        rig.AssertNeverCorrected("through two scans and a cancelled one");
    }

    private static void Sense(JsonObject part, double kilometres) =>
        part["figures"]!.AsObject()["sensor"] = JsonNode.Parse($"{{\"fixed\": {kilometres.ToString(System.Globalization.CultureInfo.InvariantCulture)}}}");

    private static void Lose(PartShipRig rig, int slot, int part)
    {
        Assert.True(rig.Hulls.BlockStates.Hit(rig.Hulls.Info(slot).BlockState, part, 1e9f), $"part {part} should be destroyed");
        rig.Hulls.Info(slot).DamageTick = rig.Tick;
    }

    // ---------------------------------------------------------------- the workshop's words

    [Fact]
    public void EveryRefusalOfTheAdmissionHasWordsForThePlayerAndNoneIsFoundForAnAdmittedTree()
    {
        // A new refusal with no sentence would let the workshop upload a tree the server then ends as "invalid".
        Assert.Null(ShipEditor.RefusalText(PartRefusal.None));
        foreach (var refusal in Enum.GetValues<PartRefusal>().Where(r => r != PartRefusal.None))
        {
            var words = ShipEditor.RefusalText(refusal);
            Assert.False(string.IsNullOrWhiteSpace(words), $"{refusal} has no words for the player");
            Assert.NotEqual("The ship cannot be built", words);
        }

        // The one this review found missing: two kinds of drive, in the workshop's own sentence.
        using var files = new ContentCopy();
        var root = JsonNode.Parse(files.Read("parts/industrial.json"))!;
        var parts = root["parts"]!.AsArray();
        var drive = parts.First(part => Is(part!.AsObject(), "ftl", "S"))!.DeepClone().AsObject();
        drive["id"] = "ftlWormhole";
        drive["drive"] = "wormhole";
        parts.Add(drive);
        files.Write("parts/industrial.json", root.ToJsonString());
        var content = files.Load();
        var skiff = JsonNode.Parse(files.Read("parts/skiff.json"))!;
        skiff["parts"]!.AsArray()[14]!["type"] = "ftlWormhole";
        Assert.True(PartBytes.TryJson(content.Parts, System.Text.Encoding.UTF8.GetBytes(skiff.ToJsonString()), out var mixed, out var error), error);
        var refusal2 = PartAdmission.Check(mixed!, out _);
        Assert.Equal(PartRefusal.MixedDrives, refusal2);
        Assert.Contains("FTL drive", ShipEditor.RefusalText(refusal2));
    }

    // ---------------------------------------------------------------- the reach a hull has

    [Theory]
    [InlineData(8.0, 1.0)]
    [InlineData(1.0, 8.0)]
    public void AShipWithTwoSensingPartsOfDifferentReachSensesByTheLongestLiveOneWhicheverComesFirst(double gyroKm, double reactorKm)
    {
        // Parts 0 (cockpit, 5 km), 14 (a gyro) and 17 (the reactor): the sensors are listed in part order, so the
        // longest is first in one case and last in the other, and each is lost in turn.
        using var files = Catalogue(part =>
        {
            if (Is(part, "reactor", "M")) Sense(part, reactorKm);
            if (Is(part, "gyro", "M")) Sense(part, gyroKm);
        });
        var content = files.Load();
        var ship = content.WithPartShip().Designs[^1];
        Assert.Equal(("gyro", "reactor"), (ship.Parts!.Resolved[14].Definition.Role, ship.Parts.Resolved[17].Definition.Role));
        var figure = new Dictionary<int, double> { [0] = 5000, [14] = gyroKm * 1000, [17] = reactorKm * 1000 };
        int[][] losses = [[], [0], [14], [17], [0, 14], [0, 17], [14, 17], [0, 14, 17]];
        foreach (var lost in losses)
        {
            var expected = figure.Where(f => !lost.Contains(f.Key)).Select(f => f.Value).DefaultIfEmpty(0).Max();
            Assert.Equal(expected, ship.PartSensorReach(Alive(ship, lost)));
        }

        // A reach is a hull's, and never the proximity radius's less.
        Assert.Equal(content.Exploration.ProximityRadius, ship.SensorRadius(Alive(ship, 0, 14, 17), false, content.Exploration));
    }

    [Theory]
    [InlineData(0.1, 250)]
    [InlineData(2.0, 2000)]
    [InlineData(8.0, 8000)]
    public void ASensorsReachIsTheSameOnTheServerAndInTheClientsMapAndNeverUnderTheProximityRadius(double kilometres, double metres)
    {
        // The catalogue lets a part sense down to a metre; a hull still senses what is beside it (250 m), and the
        // map's rings and the fog of war must be drawn by the figure the server decides by.
        using var files = Catalogue(part =>
        {
            if (Is(part, "cockpit")) Sense(part, kilometres);
        });
        var content = files.Load();
        using var rig = new PartShipRig(configure: PartShipRig.OpenSpace, content: content);
        var rules = rig.Server.Content.Exploration;
        Assert.Equal(250, rules.ProximityRadius);
        var hulls = rig.Hulls;
        var pod = (byte)rig.Server.Content.PodDesign;
        var at = rig.State.Position;
        var near = hulls.Create(900, pod, rig.Field.Designs[pod], at + new Double3(0, metres - 60, 0));
        var far = hulls.Create(900, pod, rig.Field.Designs[pod], at + new Double3(0, -(metres + 200), 0));
        rig.Step(30);
        Assert.True(rig.Server.Covered(rig.Info.Owner, hulls.State(near.Index).Position));
        Assert.False(rig.Server.Covered(rig.Info.Owner, hulls.State(far.Index).Position));
        Assert.Equal(metres, rig.Design.SensorRadius(hulls.Blocks(rig.Slot), true, rules));

        // The Ship window reads the same rule ...
        Assert.Equal(metres, SensorCoverage.RangeOf(rig.Design, hulls.Blocks(rig.Slot), rules, out var charts));
        Assert.True(charts);

        // ... and so does the map, collected from the snapshot a real session gave the client.
        var snapshot = rig.Snap();
        var coverage = new SensorCoverage();
        coverage.Collect(snapshot, null, rig.State.Position);
        var own = -1;
        for (var i = 0; i < coverage.Count; i++)
            if (coverage.Piloted[i]) own = i;
        Assert.True(own >= 0, "the flown ship is among the sensors");
        Assert.Equal(metres, coverage.RadiusOf(own));
        Assert.True(coverage.Covers(rig.State.Position + new Double3(0, metres - 1, 0)));
        Assert.False(coverage.Covers(rig.State.Position + new Double3(0, metres + 1, 0)));
    }

    [Fact]
    public void ALostSensingPartShrinksWhatTheServerCoversAndSendsItsOwner()
    {
        // A gyro that senses 8 km, beside the cockpit's 5 km. A ship 7 km off is seen while the gyro lives.
        using var files = Catalogue(part =>
        {
            if (Is(part, "gyro", "M")) Sense(part, 8);
        });
        using var rig = new PartShipRig(configure: PartShipRig.OpenSpace, content: files.Load());
        var hulls = rig.Hulls;
        var pod = (byte)rig.Server.Content.PodDesign;
        const int Gyro = 14;
        Assert.Equal("gyro", rig.Design.Parts!.Resolved[Gyro].Definition.Role);
        var other = hulls.Create(900, pod, rig.Field.Designs[pod], rig.State.Position + new Double3(0, 7000, 0));
        rig.Step(30);
        Assert.Equal(8000, rig.Design.PartSensorReach(hulls.Blocks(rig.Slot)));
        Assert.True(rig.Server.Covered(rig.Info.Owner, hulls.State(other.Index).Position));
        Assert.NotNull(rig.Seen(other.Packed));

        // The gyro is shot away (a leaf: the hull stays whole). Its 8 km go with it.
        var count = hulls.Count;
        Lose(rig, rig.Slot, Gyro);
        rig.Step(10);
        Assert.Equal(count, hulls.Count);
        Assert.Equal(5000, rig.Design.PartSensorReach(hulls.Blocks(rig.Slot)));
        Assert.False(rig.Server.Covered(rig.Info.Owner, hulls.State(other.Index).Position));
        rig.Step(200);
        Assert.Null(rig.Seen(other.Packed));
    }

    // ---------------------------------------------------------------- charting

    [Fact]
    public void AShipThatSensesButHasNoChartingPartAnswersNoEquipmentToAScan()
    {
        // The cockpit still senses 5 km; it just does not chart. The scan asks the charting part, not the sensor.
        using var files = Catalogue(part =>
        {
            if (Is(part, "cockpit")) part.Remove("charts");
        });
        using var rig = new PartShipRig(configure: PartShipRig.OpenSpace, content: files.Load());
        Assert.Equal(5000, rig.Design.PartSensorReach(rig.Hulls.Blocks(rig.Slot)));
        Assert.True(rig.Design.Types[0].Sensor);
        Assert.False(rig.Design.Types[0].Charting);
        Assert.Equal(5000, SensorCoverage.RangeOf(rig.Design, rig.Hulls.Blocks(rig.Slot), rig.Server.Content.Exploration, out var charts));
        Assert.False(charts);

        rig.Clients[0].Input.RequestScan();
        rig.Step(20);
        Assert.Equal(ScanState.NoEquipment, rig.Snap().Exploration.Scan.State);
        rig.Step(rig.Server.Content.Exploration.ScanTicks + 20);
        Assert.Equal(0, rig.Snap().Exploration.ChartCount);
        var coverage = new SensorCoverage();
        coverage.Collect(rig.Snap(), null, rig.State.Position);
        Assert.False(coverage.OwnCanChart);
    }

    // ---------------------------------------------------------------- what a loose thing's age waits for

    [Theory]
    [InlineData(2.0)]
    [InlineData(8.0)]
    public void ALooseContainerAnOreChunkAndAWreckStopAgeingWithinTheCockpitsOwnReach(double kilometres)
    {
        using var files = Catalogue(part =>
        {
            if (Is(part, "cockpit")) Sense(part, kilometres);
        });
        using var rig = new PartShipRig(configure: PartShipRig.OpenSpace, content: files.Load());
        var inside = kilometres * 1000 - 500;
        var outside = kilometres * 1000 + 500;
        var containers = MiningFixtures.Field<FreeContainers>(rig.Server, "_containers");
        var chunks = MiningFixtures.Field<OreChunks>(rig.Server, "_chunks");
        var at = rig.State.Position;
        var content = rig.Server.Content;
        FreeContainer Container(double y) => new() { Position = at + new Double3(0, y, 0), Orientation = Quaternion.Identity, Resource = -1, Hull = 50 };
        OreChunk Chunk(double x) => new() { Position = at + new Double3(x, 0, 0), Orientation = Quaternion.Identity, Resource = 0, Grade = 0.5f, Mass = 100 };
        Assert.True(containers.Add(content, Container(inside), out _));
        Assert.True(containers.Add(content, Container(-outside), out _));
        Assert.True(chunks.Add(content, Chunk(inside), out _));
        Assert.True(chunks.Add(content, Chunk(-outside), out _));
        var pod = (byte)content.PodDesign;
        var wrecks = new[] { inside, outside }.Select((metres, n) =>
        {
            var wreck = rig.Hulls.Create(0, pod, rig.Field.Designs[pod], at + new Double3(0, 0, n == 0 ? metres : -metres));
            rig.Hulls.Info(wreck.Index).Wreck = true;
            return wreck.Index;
        }).ToArray();
        rig.Step(40);

        long ContainerAge(double sign) => containers.Items.ToArray().Single(c => Math.Sign(c.Position.Y - at.Y) == sign).Age;
        long ChunkAge(double sign) => chunks.Items.ToArray().Single(c => Math.Sign(c.Position.X - at.X) == sign).Age;
        Assert.Equal(0, ContainerAge(1));
        Assert.InRange(ContainerAge(-1), 30, 45);
        Assert.Equal(0, ChunkAge(1));
        Assert.InRange(ChunkAge(-1), 30, 45);
        Assert.Equal(0, rig.Hulls.Info(wrecks[0]).WreckAge);
        Assert.InRange(rig.Hulls.Info(wrecks[1]).WreckAge, 30, 45);
    }

    [Fact]
    public void AShipOfBlocksKeepsPausingAgeByTheContentsOneRadius()
    {
        // No part ship here: the pod's pilot pauses what lies within the content's 5 km, as it always did.
        using var rig = new PartShipRig(configure: (clock, clients) => new() { MaxPlayers = clients, Clock = clock, SpawnSector = new SectorCoord(-5, 0, 0), FirstShip = FirstShipChoice.Pod });
        var rules = rig.Server.Content.Exploration;
        Assert.Null(rig.Design.Parts);
        var chunks = MiningFixtures.Field<OreChunks>(rig.Server, "_chunks");
        var at = rig.State.Position;
        OreChunk Chunk(double x) => new() { Position = at + new Double3(x, 0, 0), Orientation = Quaternion.Identity, Resource = 0, Grade = 0.5f, Mass = 100 };
        Assert.True(chunks.Add(rig.Server.Content, Chunk(rules.SensorRadius - 500), out _));
        Assert.True(chunks.Add(rig.Server.Content, Chunk(-(rules.SensorRadius + 500)), out _));
        rig.Step(40);
        Assert.Equal(0, chunks.Items.ToArray().Single(c => c.Position.X > at.X).Age);
        Assert.InRange(chunks.Items.ToArray().Single(c => c.Position.X < at.X).Age, 30, 45);
    }

    // ---------------------------------------------------------------- the drive's reach

    [Fact]
    public void ADriveMayReachAsFarAsAFloatHoldsAtTheWidestSectorAndNoFurther()
    {
        using var files = Catalogue(part =>
        {
            if (Is(part, "ftl", "S")) part["figures"]!["ftlRange"]!["fixed"] = PartCatalog.MaxFtlSectors;
        });
        var content = files.Load();
        var ship = content.WithPartShip().Designs[^1];
        ship.PartFigures(Alive(ship), default, out var flight, out _);
        var widest = (float)PartCatalog.MaxFtlSectors * (float)RockIndex.MaxSectorSize;
        Assert.True(float.IsFinite(widest), $"{PartCatalog.MaxFtlSectors} sectors of {RockIndex.MaxSectorSize} m overflow");
        Assert.True(float.IsFinite(flight.FtlMaxDistance));
        Assert.Equal(PartCatalog.MaxFtlSectors, flight.FtlMaxDistance / content.Rules.SectorSize, PartCatalog.MaxFtlSectors * 1e-6);
        Assert.True(160_000 <= RockIndex.MaxSectorSize, "the sector size setting's largest is within the bound's sector");
    }

    [Fact]
    public void OfTwoDrivesOfOneKindTheFirstLiveOnesRangeIsTheShipsWhicheverIsLongerAndWhicheverIsLost()
    {
        // A drive of 25 sectors beside the S drive's 10, once with the far drive first in the tree (the aft
        // bay's battery socket) and once last (the cockpit's top).
        using var files = new ContentCopy();
        var root = JsonNode.Parse(files.Read("parts/industrial.json"))!;
        var parts = root["parts"]!.AsArray();
        var far = parts.First(part => Is(part!.AsObject(), "ftl", "S"))!.DeepClone().AsObject();
        far["id"] = "ftlFar";
        far["figures"]!["ftlRange"]!["fixed"] = 25;
        parts.Add(far);
        files.Write("parts/industrial.json", root.ToJsonString());
        var content = files.Load();
        var skiff = JsonNode.Parse(files.Read("parts/skiff.json"))!;

        HullDesign Ship(string first, string last)
        {
            var copy = skiff.DeepClone();
            copy["parts"]!.AsArray()[14]!["type"] = first;
            copy["parts"]!.AsArray()[20]!["type"] = last;
            Assert.True(PartBytes.TryJson(content.Parts, System.Text.Encoding.UTF8.GetBytes(copy.ToJsonString()), out var tree, out var error), error);
            return HullDesign.OfParts("Twin", HullClass.Ship, Vector3.One, tree!, content.Rules, content.Blocks.Limits);
        }

        var sector = content.Rules.SectorSize;
        foreach (var (first, last, both, firstLost, lastLost) in new[] { ("ftlFar", "ftl", 25, 10, 25), ("ftl", "ftlFar", 10, 25, 10) })
        {
            var ship = Ship(first, last);
            var drives = Enumerable.Range(0, ship.BlockCount).Where(i => ship.Parts!.Resolved[i].Definition.Role == "ftl").ToArray();
            Assert.Equal(2, drives.Length);
            ship.PartFigures(Alive(ship), default, out var flight, out var sheet);
            Assert.Equal(both * sector, flight.FtlMaxDistance);
            Assert.Equal(flight.FtlMaxDistance, sheet.FtlMaxDistance);
            ship.PartFigures(Alive(ship, drives[0]), default, out flight, out _);
            Assert.Equal(firstLost * sector, flight.FtlMaxDistance);
            ship.PartFigures(Alive(ship, drives[1]), default, out flight, out _);
            Assert.Equal(lastLost * sector, flight.FtlMaxDistance);
        }
    }
}
