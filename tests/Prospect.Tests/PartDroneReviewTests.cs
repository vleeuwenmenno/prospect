using System.Numerics;
using System.Text.Json.Nodes;
using Prospect.Game.Client;
using Prospect.Game.Persistence;
using Prospect.Game.Protocol;
using Prospect.Game.Server;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// The second reading of stage nine: what a ship of parts must get right with its drone bays and scanners that the
/// example ship alone does not show. A bay turned onto its side, a part in front of a hatch, parts lost with drones
/// out, the pieces a ship comes apart into, an edit that moves, keeps, swaps and removes bays, a save, and every
/// catalogue and admission refusal.
/// </summary>
public sealed class PartDroneReviewTests(ITestOutputHelper output)
{
    private static GameContent Content => PartDroneTests.Content;

    private const string Bay = "{ \"type\": \"droneBay\", \"size\": \"S\", \"parent\": 2, \"join\": { \"on\": \"tail\", \"using\": \"nose\"";
    private const string Behind = "{ \"type\": \"fuselage\", \"size\": \"S\", \"steps\": 2, \"parent\": 6, \"join\": { \"on\": \"tail\", \"using\": \"nose\"";
    private const string Locator = "{ \"type\": \"advancedLocator\", \"size\": \"S\", \"parent\": 2, \"join\": { \"on\": \"roof\", \"using\": \"base\"";

    /// <summary>The Surveyor with its design file's text changed.</summary>
    private static GameContent Changed(params (string From, string To)[] edits) => PartDroneTests.Variant(other: copy =>
    {
        foreach (var (from, to) in edits) copy.Replace("parts/surveyor.json", from, to);
    });

    private static BayView Bays(PartShipRig rig) => PartDroneTests.Bays(rig);

    private static List<int> Drones(PartShipRig rig) => PartDroneTests.Drones(rig);

    private static void Until(PartShipRig rig, Func<bool> done, float seconds, string what) => PartDroneTests.Until(rig, done, seconds, what);

    private static List<int> Wrecks(PartShipRig rig)
    {
        var found = new List<int>();
        for (var i = 0; i < rig.Hulls.Slots; i++)
            if (rig.Hulls.IsAliveAt(i) && rig.Hulls.Info(i).Wreck) found.Add(i);
        return found;
    }

    // ---------------------------------------------------------------- the hatch

    [Fact]
    public void ABayRolledOntoItsSideOpensToThatSideAndItsDronesLeaveHoldAndDockThere()
    {
        // The bay is rolled a quarter turn where it joins the fuselage and the fuselage behind it is rolled back, so
        // only the bay lies on its side.
        var content = Changed((Bay + " }", Bay + ", \"angles\": { \"z\": 90 } }"), (Behind + " }", Behind + ", \"angles\": { \"z\": 270 } }"));
        using var rig = new PartShipRig(1, PartShipRig.OpenSpace, content);
        var design = rig.Design;
        var bay = design.Bays[0];
        PartBays.Hatch(design, bay, out var middle, out var normal, out var u, out var v);
        output.WriteLine($"HATCH middle {middle} normal {normal} across {u} and {v}");
        Assert.True(MathF.Abs(normal.X) > 0.999f, "the hatch should face a side");
        Assert.Equal(normal, DroneBayRules.Normal(design, bay));
        Assert.Equal(BlockFacing.Up, DroneBayRules.Hatch(design, bay));

        // The hatch is the middle of that face of the part's own box, and its axes lie in the face.
        var solid = design.CargoSolids[bay];
        Assert.True((middle - (solid.Center + normal * solid.Half.Y)).Length() < 1e-4f);
        Assert.Equal(middle, DroneBayRules.HatchPoint(design, bay));
        Assert.True(MathF.Abs(Vector3.Dot(u, normal)) < 1e-5f && MathF.Abs(Vector3.Dot(v, normal)) < 1e-5f && MathF.Abs(Vector3.Dot(u, v)) < 1e-5f);

        // Launch, staging, dock and hold points are all on the hatch's side, straight out or spread across it.
        var rules = content.Drones;
        var radius = content.Designs[content.WorkDroneDesign].Flight.Radius;
        Assert.True((DroneBayRules.StagingPoint(design, bay, rules.StagingMetres) - (middle + normal * rules.StagingMetres)).Length() < 1e-4f);
        Assert.True((DroneBayRules.DockPoint(design, bay, radius) - (middle + normal * radius)).Length() < 1e-4f, "a drone docks against the hatch");
        for (var order = 0; order < 4; order++)
        {
            var launch = DroneBayRules.LaunchPoint(design, bay, radius, rules.HatchMarginMetres, order);
            Assert.True(Vector3.Dot(launch - middle, normal) >= radius, "a drone starts clear of the hatch");
        }

        var hold = DroneBayRules.DefaultHold(design, bay, rules.HoldDistanceMetres);
        var slots = new HashSet<Vector3>();
        for (var slot = 0; slot < 8; slot++)
        {
            var place = DroneBayRules.HoldSlot(design, bay, hold, slot, rules.HoldSpacingMetres);
            Assert.True(MathF.Abs(Vector3.Dot(place - hold, normal)) < 1e-4f, "slots spread across the hatch's plane");
            Assert.True(slots.Add(place));
        }

        Assert.True(DroneBayRules.HatchClear(design, design.FullSet, bay, rules.HatchClearanceMetres, 8192));

        // And in play: they come out, hold on that side and dock.
        rig.Reset();
        rig.Clients[0].Input.LaunchDrones(rig.Own, 2);
        Until(rig, () => Drones(rig).Count == 2, 10, "two drones came out");
        rig.Step(600);
        var side = Vector3.Transform(normal, rig.State.Orientation);
        foreach (var slot in Drones(rig))
        {
            var offset = rig.Hulls.State(slot).Position.RelativeTo(rig.State.Position);
            Assert.True(Vector3.Dot(offset, side) > 10f, $"a drone holds {Vector3.Dot(offset, side):0.0} m out of the hatch");
        }

        rig.Clients[0].Input.RecallDrones(rig.Own);
        Until(rig, () => Drones(rig).Count == 0 && Bays(rig).Bays[0].Stocked == 4, 90, "the drones docked through the side");
        rig.AssertNeverCorrected("with drones through a hatch on the side");
        Assert.Equal(0, rig.Contacts);
    }

    [Fact]
    public void APartThatReachesOverTheHatchBlocksItUntilThatPartIsLostAndAFlushNeighbourNeverDoes()
    {
        // The locator on the fuselage's roof, slid aft until it overhangs the bay's hatch.
        var content = Changed((Locator + " }", Locator + ", \"v\": -500 }"));
        var design = PartDroneTests.Surveyor(content);
        var bay = design.Bays[0];
        var locator = PartDroneTests.Part(design, "advancedLocator");
        var over = design.BlockOffsets[locator].Z + design.BlockHalfExtents[locator].Z - (design.BlockOffsets[bay].Z - design.BlockHalfExtents[bay].Z);
        output.WriteLine($"OVERHANG {over:0.000} m; locator at {design.BlockOffsets[locator]}");
        Assert.True(over > 0.1f, "the locator should overhang the hatch");
        var clearance = content.Drones.HatchClearanceMetres;
        Assert.False(DroneBayRules.HatchClear(design, design.FullSet, bay, clearance, 8192));
        var without = design.FullSet.ToArray();
        BlockSet.Remove(without, locator);
        Assert.True(DroneBayRules.HatchClear(design, without, bay, clearance, 8192));

        // A search with no visits left says blocked, never clear: a hatch is not opened by a budget.
        Assert.False(DroneBayRules.HatchClear(design, without, bay, clearance, 0));

        // The shipped layout has parts flush against the bay on both ends and a locator beside the hatch's edge: none
        // of them is in front of it.
        var shipped = PartDroneTests.Surveyor();
        Assert.True(DroneBayRules.HatchClear(shipped, shipped.FullSet, shipped.Bays[0], clearance, 8192));

        using var rig = new PartShipRig(1, PartShipRig.OpenSpace, content);
        Assert.False(Bays(rig).Bays[0].HatchClear);
        rig.Clients[0].Input.LaunchDrones(rig.Own, 2);
        Until(rig, () => Bays(rig).Reply == DroneReply.HatchBlocked, 3, "the launch was refused");
        rig.Step(120);
        Assert.Empty(Drones(rig));
        Assert.Equal(4, Bays(rig).Bays[0].Stocked);

        // The part in the way is shot off: the hatch is clear and the drones leave.
        Assert.True(rig.Hulls.BlockStates.Hit(rig.Info.BlockState, locator, float.MaxValue));
        Until(rig, () => Bays(rig).Bays[0].HatchClear, 3, "the client was told the hatch is clear");
        rig.Clients[0].Input.LaunchDrones(rig.Own, 2);
        Until(rig, () => Drones(rig).Count == 2, 10, "two drones came out");
    }

    // ---------------------------------------------------------------- a drone scan

    /// <summary>The first rock near home that one S bay's four drones can scan.</summary>
    private static (RockRef Rock, Asteroid Asteroid) Small(RockField rocks, DroneScanRules rules)
    {
        for (var x = -2; x <= 2; x++)
            for (var z = -2; z <= 2; z++)
            {
                var coord = new SectorCoord(x, 0, z);
                var sector = rocks.Sector(coord);
                for (var i = 0; i < sector.AsteroidCount; i++)
                {
                    ref readonly var rock = ref sector.Asteroids[i];
                    if (rock.Radius >= 8f && DroneScanning.Needed(rules, rock.Radius, rock.Shape) <= 4) return (new RockRef(coord, i), rock);
                }
            }

        throw new InvalidOperationException("No rock four drones can scan near home.");
    }

    [Fact]
    public void APartShipsDronesScanARockAndTheResultComesBackToItsPilot()
    {
        using var rig = new PartShipRig(content: Content);
        var rocks = MiningFixtures.Field<RockField>(rig.Server, "_rocks");
        var rules = Content.Drones.Scans;
        var (rock, asteroid) = Small(rocks, rules);
        var needed = DroneScanning.Needed(rules, asteroid.Radius, asteroid.Shape);
        output.WriteLine($"ROCK {asteroid.Radius:0.0} m takes {needed} drones");
        Assert.InRange(needed, rules.MinDrones, 4);
        var centre = rig.Server.Galaxy.CenterOf(rock.Sector) + asteroid.LocalPosition;
        rig.State.Position = centre + Vector3.UnitX * (asteroid.Radius * 1.5f + 150f);
        rig.State.Orientation = Quaternion.Identity;
        rig.State.Velocity = Vector3.Zero;
        rig.State.AngularVelocity = Vector3.Zero;
        rig.Step(60);
        rig.Reset();

        rig.Clients[0].Input.RequestDroneScan(rig.Own, rock);
        Until(rig, () => Bays(rig).ScanPhase == DroneScanPhase.Moving, 3, "the drones were sent");
        Assert.Equal((rock, (byte)needed), (Bays(rig).ScanRock, Bays(rig).ScanDrones));
        Until(rig, () => Bays(rig).ScanPhase == DroneScanPhase.Ready, rules.MoveSeconds, "every drone in its place");
        Assert.Equal(needed, Drones(rig).Count);
        Assert.Equal(-1, rig.Snap().DroneScans.Find(rock));
        rig.Clients[0].Input.StartDroneScan(rig.Own);
        Until(rig, () => Bays(rig).ScanPhase == DroneScanPhase.Scanning, 3, "the scan runs");
        Until(rig, () => rig.Snap().DroneScans.Find(rock) >= 0, rules.ScanSeconds + 5, "the result reached the client");
        var record = rig.Snap().DroneScans.Records[rig.Snap().DroneScans.Find(rock)];
        Assert.True(DroneScanRecordRules.Valid(record));
        Assert.Equal(rig.Snap().PlayerId, record.Owner);
        Assert.Equal(1, rig.Server.DroneScanKnowledge(record.Owner).Length);
        Until(rig, () => Drones(rig).Count == 0 && Bays(rig).ScanPhase == DroneScanPhase.None, 180, "the drones came home");
        Assert.Equal(4, Bays(rig).Bays[0].Stocked);
        rig.AssertNeverCorrected("through a drone scan");
    }

    // ---------------------------------------------------------------- loss

    [Fact]
    public void ALostBayEmptiesItsDronesOutStayOutAndARepairBringsItBackEmptyAndRebuilding()
    {
        using var yard = new PartYard(edit: files => files.Replace("ships/fleet.json", "\"file\": \"skiff\"", "\"file\": \"surveyor\""));
        var rig = yard.Rig;
        var design = rig.Design;
        var bay = design.Bays[0];
        rig.Clients[0].Input.LaunchDrones(rig.Own, 2);
        Assert.True(yard.Until(() => Drones(rig).Count == 2 && Bays(rig).Bays[0].Out == 2));
        yard.Step(300);

        // Only the bay is shot away: what hung behind it leaves as a wreck, the cockpit and the first fuselage stay.
        Assert.True(rig.Hulls.BlockStates.Hit(rig.Info.BlockState, bay, float.MaxValue));
        yard.Step(30);
        Assert.True(rig.Hulls.IsAliveAt(rig.Slot));
        Assert.False(BlockSet.Has(rig.Hulls.Blocks(rig.Slot), bay));
        var view = Bays(rig);
        Assert.Equal((false, 0, 0), (view.Bays[0].Live, view.Bays[0].Stocked, view.Bays[0].Pending));
        Assert.Equal(0, view.Bays[0].RebuildDone);
        Assert.Equal(2, view.Bays[0].Out);
        Assert.Equal(2, Drones(rig).Count);

        // The piece that left carries no bay of its own to launch from and none of the ship's drones.
        var wrecks = Wrecks(rig);
        Assert.Single(wrecks);
        Assert.Equal(0, rig.Hulls.Info(wrecks[0]).BayPage);
        Assert.Equal(0u, rig.Hulls.Info(wrecks[0]).Owner);

        // Called home with no bay to come home to, the drones wait where they are told; a launch has nothing to send.
        rig.Clients[0].Input.RecallDrones(rig.Own);
        yard.Step(600);
        Assert.Equal(2, Drones(rig).Count);
        rig.Clients[0].Input.LaunchDrones(rig.Own, 1);
        yard.Step(60);
        Assert.Equal(2, Drones(rig).Count);

        // Repair: the hull is its design again. The bay is back with nothing in it, its two drones out are still its
        // own, and it builds the two it lost one at a time.
        var old = rig.Own;
        Assert.True(yard.Until(() => yard.Open(0).Phase == EditorPhase.Open, 4000), yard.Editor(0).Reason.ToString());
        rig.Clients[0].Input.RepairEdit(yard.Editor(0).Token);
        Assert.True(yard.Until(() => yard.Editor(0).Phase == EditorPhase.Applied), yard.Editor(0).Reason.ToString());
        Assert.True(yard.Until(() => yard.Own(0) != old));
        var repaired = PartYard.Index(yard.Own(0));
        Assert.True(BlockSet.Has(rig.Hulls.Blocks(repaired), bay));
        Assert.True(yard.Until(() => Bays(rig).Hull == yard.Own(0) && Bays(rig).Bays[0].Live));
        view = Bays(rig);
        Assert.Equal((0, 2), (view.Bays[0].Stocked, view.Bays[0].Out));
        Assert.True(yard.Until(() => Bays(rig).Bays[0].RebuildDone != 0), "the bay rebuilds what it lost");
        Assert.Equal(2, Drones(rig).Count);
        rig.Clients[0].Input.RecallDrones(yard.Own(0));
        Assert.True(yard.Until(() => Drones(rig).Count == 0 && Bays(rig).Bays[0].Stocked == 2, 6000), "the drones out docked in the repaired bay");
    }

    [Fact]
    public void AShipThatLosesItsCommandPartLosesItsDronesAndEveryPieceIsAWreckWithNoBayAndNoScanner()
    {
        using var rig = new PartShipRig(1, PartShipRig.OpenSpace, Content);
        rig.Clients[0].Input.LaunchDrones(rig.Own, 3);
        Until(rig, () => Drones(rig).Count == 3, 10, "three drones came out");
        var orders = MiningFixtures.Field<int>(rig.Server, "_orderCount");
        Assert.Equal(3, orders);
        var design = rig.Design;
        Assert.True(rig.Hulls.BlockStates.Hit(rig.Info.BlockState, 0, float.MaxValue));
        rig.Step(30);
        Assert.False(rig.Hulls.IsAliveAt(rig.Slot) && !rig.Hulls.Info(rig.Slot).Wreck && rig.Hulls.Info(rig.Slot).Design == rig.Field.Designs.IndexOf(design));

        // Nothing is left to come home to: the drones are gone with the ship and no order is left in the table.
        Assert.Empty(Drones(rig));
        Assert.Equal(0, MiningFixtures.Field<int>(rig.Server, "_orderCount"));

        // Every piece is a wreck: no bay page, and a data sheet with no scanner, whatever parts it still has.
        var wrecks = Wrecks(rig);
        Assert.NotEmpty(wrecks);
        var scanners = 0;
        foreach (var wreck in wrecks)
        {
            Assert.Equal(0, rig.Hulls.Info(wreck).BayPage);
            ref var info = ref rig.Hulls.Info(wreck);
            var pieces = rig.Field.Designs[info.Design];
            rig.Hulls.BlockStates.Figures(pieces, info.BlockState, out var flight, out var stats, loads: false);
            if (BlockSet.Has(rig.Hulls.Blocks(wreck), PartDroneTests.Part(pieces, "gasScanner"))) scanners++;
            stats.MakeWreck();
            Assert.Equal(default, stats.GasScanner);
            Assert.Equal(default, stats.AsteroidScanner);
            Assert.Equal(default, stats.AsteroidLocator);
            Assert.True(rig.Hulls.Flight(wreck).Wreck);
        }

        Assert.Equal(1, scanners);

        // The pilot is in the drone, which has no bay: the chip has nothing to show and a launch nothing to send.
        Until(rig, () => rig.Snap().OwnIsDrone, 5, "the pilot is in the escape drone");
        rig.Clients[0].Input.LaunchDrones(rig.View().Id, 1);
        rig.Step(60);
        Assert.Empty(Drones(rig));
    }

    // ---------------------------------------------------------------- saved worlds

    private static SaveRig Open(MemoryWorld folder, GameContent? content = null, Func<WorldSnapshot, WorldSnapshot>? edit = null, bool parts = true) =>
        new(folder, content ?? Content, edit, config: new ServerConfig { PartShips = parts });

    private static uint Own(SaveRig rig) => rig.Link.LastSnapshot.OwnHull;

    private static List<int> Drones(SaveRig rig)
    {
        var found = new List<int>();
        for (var i = 0; i < rig.Hulls.Slots; i++)
            if (rig.Hulls.IsAliveAt(i) && rig.Hulls.Info(i).WorkDrone) found.Add(i);
        return found;
    }

    private static void Launch(SaveRig rig, int count) => rig.Link.Drones(new DroneCommandMessage(Own(rig), DroneCommand.Launch, (byte)count, false, default));

    private static void TickUntil(SaveRig rig, Func<bool> done, float seconds, string what)
    {
        for (var i = 0; i < seconds * 60 && !done(); i++)
            rig.Tick();
        Assert.True(done(), what);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AWorldSavedWhileALostBaysDronesAreStillOutLoadsAgainWithThatBayEmpty(bool parts)
    {
        // A ship of parts and a ship of blocks alike: the bay is shot away with two drones out, and the world is saved.
        var content = parts ? Content : GameContent.Load();
        var folder = SaveRig.NewWorld(content);
        using (var rig = Open(folder, content, parts: parts))
        {
            rig.Join();
            rig.Tick(20);
            var slot = PartShipSaveTests.Flown(rig);
            var design = rig.Field.Designs[rig.Hulls.Info(slot).Design];
            Assert.Equal(parts, design.Parts is not null);
            Launch(rig, 2);
            TickUntil(rig, () => Drones(rig).Count == 2, 5, "two drones launched");
            rig.Tick(120);
            rig.Hulls.BlockStates.Hit(rig.Hulls.Info(slot).BlockState, design.Bays[0], float.MaxValue);
            rig.Tick(30);
            Assert.True(rig.Hulls.IsAliveAt(slot));
            Assert.False(BlockSet.Has(rig.Hulls.Blocks(slot), design.Bays[0]));
            Assert.Equal((false, 0, 2), (rig.Link.Bays.Bays[0].Live, rig.Link.Bays.Bays[0].Stocked, rig.Link.Bays.Bays[0].Out));
            Assert.True(rig.Close().Clean);
        }

        var saved = folder.Decode();
        Assert.Equal(1, saved.BayCount);
        Assert.Equal((0, 0), (saved.BayStocked[0], saved.BayRebuild[0]));
        using var again = Open(folder, content, parts: parts);
        again.Join();
        again.Tick();
        Assert.Empty(Drones(again));
        Assert.Equal((false, 0, 0), (again.Link.Bays.Bays[0].Live, again.Link.Bays.Bays[0].Stocked, again.Link.Bays.Bays[0].Out));
    }

    /// <summary>The Surveyor's design file with a second S bay behind its first.</summary>
    private static void SecondBay(ContentCopy files)
    {
        var root = JsonNode.Parse(files.Read("parts/surveyor.json"))!;
        var list = root["parts"]!.AsArray();
        var bay = Enumerable.Range(0, list.Count).First(i => list[i]!["type"]!.GetValue<string>() == "droneBay");
        var behind = Enumerable.Range(0, list.Count).First(i => list[i]!["parent"]?.GetValue<int>() == bay);
        Assert.Equal(bay + 1, behind);

        // A file names a parent by its line, and a part comes after its parent: every line from here on moves one down.
        foreach (var part in list)
            if (part!["parent"]?.GetValue<int>() is { } parent && parent > bay) part["parent"] = parent + 1;
        list[behind]!["parent"] = bay + 1;
        list.Insert(bay + 1, JsonNode.Parse($$"""{ "type": "droneBay", "size": "S", "parent": {{bay}}, "join": { "on": "tail", "using": "nose" } }"""));
        files.Write("parts/surveyor.json", root.ToJsonString());
    }

    /// <summary>The drones out of one bay of a hull, by the server's own orders.</summary>
    private static List<HullHandle> Of(ServerHost server, int bay)
    {
        var orders = MiningFixtures.Field<TaskOrder[]>(server, "_orders");
        var found = new List<HullHandle>();
        for (var i = 0; i < MiningFixtures.Field<int>(server, "_orderCount"); i++)
            if (orders[i].Bay == bay) found.Add(orders[i].Actor);
        return found;
    }

    [Fact]
    public void ASaveDocksTheDronesOfALostBayInTheShipsOtherBayAsFarAsItHasRoom()
    {
        var content = PartDroneTests.Variant(other: SecondBay);
        var folder = SaveRig.NewWorld(content);
        using (var rig = Open(folder, content))
        {
            rig.Join();
            rig.Tick(20);
            var slot = PartShipSaveTests.Flown(rig);
            var design = rig.Field.Designs[rig.Hulls.Info(slot).Design];
            Assert.Equal(2, design.Bays.Length);
            Launch(rig, 8);
            TickUntil(rig, () => Drones(rig).Count == 8, 10, "every drone of both bays is out");
            rig.Tick(120);

            // Two of the first bay's drones and one of the second's are shot down, then the second bay is shot away.
            foreach (var drone in Of(rig.Server, 0)[..2]) rig.Hulls.Destroy(drone);
            rig.Hulls.Destroy(Of(rig.Server, 1)[0]);
            rig.Tick(5);
            Assert.Equal((2, 3), (rig.Link.Bays.Bays[0].Out, rig.Link.Bays.Bays[1].Out));
            rig.Hulls.BlockStates.Hit(rig.Hulls.Info(slot).BlockState, design.Bays[1], float.MaxValue);
            rig.Tick(30);
            Assert.Equal((true, false), (rig.Link.Bays.Bays[0].Live, rig.Link.Bays.Bays[1].Live));
            Assert.True(rig.Link.Bays.Bays[0].RebuildDone != 0);
            Assert.True(rig.Close().Clean);
        }

        // The first bay had two out and room for two more: two of the lost bay's three dock there and it is full, so
        // nothing is being rebuilt. The third had no bay to come home to.
        var saved = folder.Decode();
        Assert.Equal(2, saved.BayCount);
        Assert.Equal((4, 0, 0, 0), (saved.BayStocked[0], saved.BayRebuild[0], saved.BayStocked[1], saved.BayRebuild[1]));
        using var again = Open(folder, content);
        again.Join();
        again.Tick();
        Assert.Empty(Drones(again));
        Assert.Equal((4, 0, 0L), (again.Link.Bays.Bays[0].Stocked, again.Link.Bays.Bays[0].Out, again.Link.Bays.Bays[0].RebuildDone));
        Assert.Equal((false, 0), (again.Link.Bays.Bays[1].Live, again.Link.Bays.Bays[1].Stocked));
    }

    [Fact]
    public void ALoadedSurveyorKeepsItsBayItsRebuildAndItsPickupAndFliesOnBitForBitAsTheOneNeverSaved()
    {
        var folder = SaveRig.NewWorld(Content);
        using var first = Open(folder);
        first.Join();
        var slot = PartShipSaveTests.Flown(first);
        first.Tick(20);
        Launch(first, 3);
        TickUntil(first, () => Drones(first).Count == 3, 10, "three drones launched");
        first.Hulls.Destroy(first.Hulls.HandleAt(Drones(first)[0]));
        first.Link.DroneSettings(new DroneSettingsMessage(Own(first), true));
        first.Tick(5);
        Assert.Equal((1, 2), (first.Link.Bays.Bays[0].Stocked, first.Link.Bays.Bays[0].Out));
        Assert.True(first.Link.Bays.AutoPickup);
        var rebuilt = first.Link.Bays.Bays[0].RebuildDone;
        Assert.True(rebuilt > first.WorldTick);

        // A scanner shot away, so the load must work the equipment and the idle draw out from the parts it has left.
        var design = first.Field.Designs[first.Hulls.Info(slot).Design];
        Assert.True(first.Hulls.BlockStates.Hit(first.Hulls.Info(slot).BlockState, PartDroneTests.Part(design, "gasScanner"), float.MaxValue));
        PartShipSaveTests.Knock(first, slot);
        first.Tick(40);

        var flown = new Dictionary<long, PartShipSaveTests.Print>();
        first.Autosave(wait: false);
        flown[first.WorldTick] = PartShipSaveTests.Print.Of(first, slot);
        first.WaitIdle();
        var bytes = folder.Bytes!.ToArray();
        for (var n = 0; n < 600; n++)
        {
            first.Tick();
            flown[first.WorldTick] = PartShipSaveTests.Print.Of(first, slot);
        }

        // The save holds the ship and no drone: the two that were out are counted back into the bay.
        var world = folder.Decode();
        Assert.Equal(1, world.BayCount);
        Assert.Equal(3, world.BayStocked[0]);
        Assert.InRange(world.BayRebuild[0], 1, design.Types[design.Bays[0]].Bay!.RebuildTicks);
        Assert.Equal(1, world.HullCount);
        Assert.True(world.Hulls[0].AutoPickup);

        using var second = Open(new MemoryWorld { Bytes = bytes, Generation = 1 });
        var at = second.WorldTick;
        Assert.True(flown.ContainsKey(at), $"the save is of tick {at}");
        Assert.True(flown[at] == PartShipSaveTests.Print.Of(second, 0), $"as loaded:\n{flown[at]}\n{PartShipSaveTests.Print.Of(second, 0)}");
        second.Join();
        var compared = 0;
        while (flown.ContainsKey(second.WorldTick + 1))
        {
            second.Tick();
            Assert.True(flown[second.WorldTick] == PartShipSaveTests.Print.Of(second, 0), $"tick {second.WorldTick}:\n{flown[second.WorldTick]}\n{PartShipSaveTests.Print.Of(second, 0)}");
            compared++;
        }

        Assert.True(compared >= 500, $"{compared} ticks were compared");
        Assert.Empty(Drones(second));
        var bay = second.Link.Bays.Bays[0];
        Assert.Equal((3, 0), (bay.Stocked, bay.Out));
        Assert.True(second.Link.Bays.AutoPickup);

        // The drone being rebuilt is done on the tick it would have been, and the loaded ship's equipment is what its
        // parts say: no gas scanner, the other two as they were.
        Assert.InRange(bay.RebuildDone - rebuilt, -1, 1);
        second.Hulls.BlockStates.Figures(second.Field.Designs[second.Hulls.Info(0).Design], second.Hulls.Info(0).BlockState, out _, out var stats, loads: false);
        Assert.Equal(default, stats.GasScanner);
        Assert.Equal(PartDroneTests.Part(design, "asteroidScanner") + 1, stats.AsteroidScanner.Mount);
        output.WriteLine($"{compared} ticks agree to the bit; the bay holds {bay.Stocked} and rebuilds until tick {bay.RebuildDone}");
    }

    [Theory]
    [InlineData("more than the bay keeps")]
    [InlineData("a rebuild in a full bay")]
    [InlineData("a rebuild longer than the bay's")]
    [InlineData("no bay record")]
    [InlineData("pickup on a ship with no bay")]
    public void ASavedSurveyorWhoseBayHoldsWhatItCannotIsRefusedWhole(string what)
    {
        var folder = SaveRig.NewWorld(Content);
        using (var rig = Open(folder))
        {
            rig.Join();
            rig.Tick(20);
            Assert.True(rig.Close().Clean);
        }

        using (Open(folder)) { }

        WorldSnapshot Spoil(WorldSnapshot world)
        {
            Assert.Equal(1, world.BayCount);
            ref var hull = ref world.Hulls[0];
            switch (what)
            {
                case "more than the bay keeps": world.BayStocked[0] = 5; break;
                case "a rebuild in a full bay": world.BayRebuild[0] = 10; break;
                case "a rebuild longer than the bay's": world.BayStocked[0] = 3; world.BayRebuild[0] = 90 * 60 + 1; break;
                case "no bay record": hull.Bays = 0; world.BayCount = 0; break;
                case "pickup on a ship with no bay": hull.Bays = 0; world.BayCount = 0; hull.AutoPickup = true; break;
            }

            return world;
        }

        Assert.Throws<InvalidDataException>(() => Open(folder, edit: Spoil).Dispose());
    }
}
