using System.Numerics;
using System.Text.Json.Nodes;
using Prospect.Game.Client;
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
}
