using System.Numerics;
using System.Text.Json.Nodes;
using Prospect.Client.Screens;
using Prospect.Game.Client;
using Prospect.Game.World;
using Xunit;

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
        Assert.Equal(5000, Shipped.Parts.SensorReach);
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
            if (Is(part, "cockpit", "M")) part["figures"]!["sensor"]!["fixed"] = 12;
        });
        var changed = files.Load();
        Assert.Equal(2500, changed.WithPartShip().Designs[^1].PartSensorReach(default));
        Assert.Equal(2500, SensorCoverage.RangeOf(changed.WithPartShip().Designs[^1], default, changed.Exploration, out _));
        Assert.Equal(12000, changed.Parts.SensorReach);
        Assert.Equal(12000, SensorGasCache.RangeFor(changed.Galaxy, changed.Exploration, changed.Parts));
        Assert.Equal(changed.Exploration.SensorRadius, SensorGasCache.RangeFor(Shipped.Galaxy, Shipped.Exploration, Shipped.Parts));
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
        Assert.Equal(0, rig.Server.Content.Parts.SensorReach);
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
}
