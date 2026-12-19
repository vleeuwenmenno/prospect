using System.Numerics;
using System.Reflection;
using System.Text.Json.Nodes;
using Prospect.Client.World;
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
    public void ABayWhoseHatchIsOnASideFaceTurnsTheAxesAcrossItWithThePart()
    {
        // Rolling a bay about the joint leaves the axis along the ship where it was. A bay that opens through a side
        // face has that axis across its hatch, so only such a bay, rolled, shows whether both axes across the hatch
        // turn with the part.
        var content = PartDroneTests.Variant(parts => PartMiningTests.Entry(parts, "droneBay", "S")["bay"]!["face"] = "right", copy =>
        {
            copy.Replace("parts/surveyor.json", Bay + " }", Bay + ", \"angles\": { \"z\": 90 } }");
            copy.Replace("parts/surveyor.json", Behind + " }", Behind + ", \"angles\": { \"z\": 270 } }");
        });
        var design = PartDroneTests.Surveyor(content);
        var bay = design.Bays[0];
        PartBays.Hatch(design, bay, out var middle, out var normal, out var u, out var v);
        output.WriteLine($"HATCH middle {middle} normal {normal} across {u} and {v}");
        Assert.True(MathF.Abs(normal.Y) > 0.999f, "the side hatch, rolled a quarter turn, should face up or down");
        Assert.True(MathF.Abs(Vector3.Dot(u, normal)) < 1e-5f && MathF.Abs(Vector3.Dot(v, normal)) < 1e-5f && MathF.Abs(Vector3.Dot(u, v)) < 1e-5f,
            "both axes across the hatch lie in its face");

        // The drones' places beside it spread across the hatch's plane, each its own.
        var rules = content.Drones;
        var hold = DroneBayRules.DefaultHold(design, bay, rules.HoldDistanceMetres);
        var slots = new HashSet<Vector3>();
        for (var slot = 0; slot < 8; slot++)
        {
            var place = DroneBayRules.HoldSlot(design, bay, hold, slot, rules.HoldSpacingMetres);
            Assert.True(MathF.Abs(Vector3.Dot(place - hold, normal)) < 1e-4f, $"slot {slot} lies {Vector3.Dot(place - hold, normal):0.00} m off the hatch's plane");
            Assert.True(slots.Add(place));
        }
    }

    [Fact]
    public void ADroneLeavesABayRolledOntoItsSideMovingOutOfTheHatch()
    {
        var content = Changed((Bay + " }", Bay + ", \"angles\": { \"z\": 90 } }"), (Behind + " }", Behind + ", \"angles\": { \"z\": 270 } }"));
        using var rig = new PartShipRig(1, PartShipRig.OpenSpace, content);
        var normal = DroneBayRules.Normal(rig.Design, rig.Design.Bays[0]);
        Assert.True(MathF.Abs(normal.X) > 0.999f, "the hatch should face a side");
        rig.Reset();
        rig.Clients[0].Input.LaunchDrones(rig.Own, 1);
        for (var i = 0; i < 600 && Drones(rig).Count == 0; i++) rig.Step();
        var drones = Drones(rig);
        Assert.Single(drones);

        // In the tick it appears, the drone moves away from the ship out of the hatch at the launch speed, not out of
        // the face the bay would open through if it were not rolled.
        var away = rig.Hulls.State(drones[0]).Velocity - rig.State.Velocity;
        var side = Vector3.Transform(normal, rig.State.Orientation);
        var up = Vector3.Transform(Vector3.UnitY, rig.State.Orientation);
        output.WriteLine($"LAUNCH {away}: {Vector3.Dot(away, side):0.000} m/s out of the hatch, {Vector3.Dot(away, up):0.000} m/s up");
        Assert.True(Vector3.Dot(away, side) > 0.75f * content.Drones.LaunchSpeed, "the drone leaves through the hatch");
        Assert.True(MathF.Abs(Vector3.Dot(away, up)) < 0.25f * content.Drones.LaunchSpeed, "and not through the roof");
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

    [Fact]
    public void ADroneSentUnderAPartShipGoesRoundItByItsOwnShapeAndNeverTouchesIt()
    {
        // A ship of parts is measured from its command part, its nose: the flight radius is nearly the ship's whole
        // length. A sphere about the mass centre that held the ship sent a drone leaving the roof hatch straight out
        // from that centre, which on a long ship runs along the hull: it grazed the sensor mast twice. Drones go round
        // the capsule along the ship instead, out from its side.
        using var rig = PartDroneTests.Rig();
        var keep = rig.Design.KeepOut;
        var centre = rig.Hulls.Flight(rig.Slot).CenterOfMass;
        var nose = rig.Hulls.Flight(rig.Slot).Radius;
        output.WriteLine($"CAPSULE {keep.Radius:0.0} m round {keep.Half:0.0} m either way; {nose:0.0} m from the nose");

        // A place under the keel, beyond the capsule and inside the sphere about the nose: the drone leaves the hatch
        // on the roof and must go round the ship to get there, never through it, never touching it and never far out.
        var point = centre - new Vector3(0, 30, 0);
        rig.Reset();
        rig.Clients[0].Input.LaunchDrones(rig.Own, 1, point);
        Until(rig, () => Drones(rig).Count == 1, 5, "the drone left");
        float Out()
        {
            var middle = rig.State.Position + HullRotation.Rotate(centre, rig.State.Orientation);
            return rig.Hulls.State(Drones(rig)[0]).Position.RelativeTo(middle).Length();
        }

        var farthest = Out();
        for (var i = 0; i < 60 * 15; i++)
        {
            rig.Step();
            farthest = MathF.Max(farthest, Out());
        }

        var at = Vector3.Transform(rig.Hulls.State(Drones(rig)[0]).Position.RelativeTo(rig.State.Position), Quaternion.Conjugate(rig.State.Orientation));
        output.WriteLine($"FROM the mass centre: {farthest:0.0} m at the farthest; it holds {(at - point).Length():0.0} m from the place; {rig.Contacts} contacts");
        Assert.True((at - point).Length() < Content.Drones.HoldSlackMetres + Autopilot.ArrivalDistance, "the drone got to the place under the keel");
        Assert.Equal(0, rig.Contacts);
        Assert.True(farthest < nose, $"a drone went {farthest:0.0} m out, round the sphere about the nose");
    }

    [Fact]
    public void AContainerUnderTheKeelIsBroughtRoundTheShipToTheBeamOnItsRoof()
    {
        // The beam's hand-over point is over the roof, near the hull. A container under the keel, inside the sphere that
        // holds the whole ship, was carried across that sphere's edge; inside it nothing was gone round, so it was pulled
        // straight up against the keel and held there until the fetch ran out.
        using var rig = PartDroneTests.Rig();
        var centre = rig.Hulls.Flight(rig.Slot).CenterOfMass;
        var id = PartDroneTests.Place(rig, Content, centre - new Vector3(0, 27, 0), size: 1);
        rig.Step();
        rig.Reset();
        rig.Clients[0].Input.FetchContainer(rig.Own, id);
        Until(rig, () => Bays(rig).Reply == DroneReply.Fetching, 2, "the fetch was taken");
        var stowed = -1;
        for (var t = 0; t < 60 * 120 && stowed < 0; t++)
        {
            rig.Step();
            if (PartDroneTests.Loose(rig).Items.Length == 0) stowed = t;
        }

        output.WriteLine($"STOWED after {stowed / 60f:0.0} s; {rig.Contacts} hull contacts");
        Assert.True(stowed >= 0, "the container was stowed");
        Assert.Equal(1, PartDroneTests.Held(rig));
        Assert.Equal(0, rig.Contacts);
        rig.AssertNeverCorrected("a container brought round the ship");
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
        new(folder, content ?? Content, edit, config: new ServerConfig { FirstShip = parts ? FirstShipChoice.Example : FirstShipChoice.Pod });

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

    [Fact]
    public void ABayLostInTheTickTheWorldIsSavedIsSavedWithNothingBeingRebuiltAndTheWorldLoads()
    {
        // The bay is rebuilding a drone shot down when it is shot away itself in the hull round, and the world is
        // captured at the end of that same interval, before the drone round has looked at the bays again: the lost bay
        // must still be saved empty, rebuild included, or the load rule refuses the world.
        var folder = SaveRig.NewWorld(Content);
        using (var rig = Open(folder))
        {
            rig.Join();
            rig.Tick(20);
            var slot = PartShipSaveTests.Flown(rig);
            var design = rig.Field.Designs[rig.Hulls.Info(slot).Design];
            Launch(rig, 2);
            TickUntil(rig, () => Drones(rig).Count == 2, 5, "two drones launched");
            rig.Hulls.Destroy(Of(rig.Server, 0)[0]);
            TickUntil(rig, () => rig.Link.Bays.Bays[0].RebuildDone != 0, 2, "the bay rebuilds the drone it lost");
            Assert.True(rig.Hulls.BlockStates.Hit(rig.Hulls.Info(slot).BlockState, design.Bays[0], float.MaxValue));

            // What the tick does after its hull round: the ship comes apart at the lost bay. A close then captures the
            // world as that interval left it, with no drone round in between.
            typeof(ServerHost).GetMethod("TickWreckage", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(rig.Server, null);
            Assert.True(rig.Link.Bays.Bays[0].RebuildDone != 0, "the client last heard the bay rebuilding");
            Assert.True(rig.Close().Clean);
        }

        var saved = folder.Decode();
        Assert.Equal((0, 0), (saved.BayStocked[0], saved.BayRebuild[0]));
        using var again = Open(folder);
        again.Join();
        again.Tick();
        Assert.Equal((false, 0, 0L), (again.Link.Bays.Bays[0].Live, again.Link.Bays.Bays[0].Stocked, again.Link.Bays.Bays[0].RebuildDone));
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

    // ---------------------------------------------------------------- edits

    private static PartYard Yard(Action<JsonArray>? parts = null, Action<ContentCopy>? other = null) => new(edit: files =>
    {
        files.Replace("ships/fleet.json", "\"file\": \"skiff\"", "\"file\": \"surveyor\"");
        if (parts is not null)
        {
            var node = JsonNode.Parse(files.Read("parts/industrial.json"))!;
            parts(node["parts"]!.AsArray());
            files.Write("parts/industrial.json", node.ToJsonString());
        }

        other?.Invoke(files);
    });

    /// <summary>A second kind of S bay in the catalogue: it keeps two drones and lets one out at a time.</summary>
    private static void Cradle(JsonArray parts)
    {
        var cradle = PartMiningTests.Entry(parts, "droneBay", "S").DeepClone();
        cradle["id"] = "droneCradle";
        cradle["bay"]!["capacity"] = 2;
        cradle["bay"]!["launchRate"] = 1;
        parts.Add(cradle);
    }

    /// <summary>The parts with one taken out; what hung on it is joined to its parent as it was.</summary>
    private static PartInstance[] Without(PartInstance[] parts, int gone)
    {
        var kept = new List<PartInstance>();
        for (var i = 0; i < parts.Length; i++)
        {
            if (i == gone) continue;
            var part = parts[i];
            if (part.Parent == gone) part = part with { Parent = parts[gone].Parent, Join = parts[gone].Join };
            kept.Add(part with { Parent = part.Parent > gone ? part.Parent - 1 : part.Parent });
        }

        return [.. kept];
    }

    /// <summary>The parts with one more put in where <paramref name="at"/> sat, and <paramref name="at"/> on its tail.</summary>
    private static PartInstance[] Before(PartInstance[] parts, int at, PartInstance added)
    {
        // A part comes after its parent, so the new one takes the old one's line and every later line moves one down.
        var next = new List<PartInstance>();
        for (var i = 0; i < parts.Length; i++)
        {
            if (i == at) next.Add(added with { Parent = parts[at].Parent, Join = parts[at].Join });
            var part = parts[i];
            next.Add(i == at ? part with { Parent = at, Join = new("tail", "nose") } : part with { Parent = part.Parent >= at ? part.Parent + 1 : part.Parent });
        }

        return [.. next];
    }

    /// <summary>Applies a tree to the flown ship through an edit, as the workshop does, and returns the hull that replaced it.</summary>
    private static uint Edit(PartYard yard, PartInstance[] parts)
    {
        var design = yard.DesignOf(yard.Own(0));
        Assert.True(yard.Until(() => yard.Open(0).Phase == EditorPhase.Open, 4000), yard.Editor(0).Reason.ToString());
        var next = yard.Apply(0, yard.Tree(parts), design);
        Assert.True(yard.Until(() => yard.Own(0) == next), "the pilot flies the rebuilt ship");
        yard.Step(10);
        return next;
    }

    private static PartInstance[] Parts(PartYard yard) => yard.DesignOf(yard.Own(0)).Parts!.Parts.ToArray();

    [Fact]
    public void AnEditKeepsABayThatIsTheSamePartAtTheSamePlaceAndABayOfAnotherKindOrPlaceStartsNew()
    {
        using var yard = Yard(Cradle);
        var rig = yard.Rig;
        rig.Clients[0].Input.LaunchDrones(yard.Own(0), 3);
        Assert.True(yard.Until(() => Drones(rig).Count == 3 && Bays(rig).Bays[0].Out == 3));
        rig.Hulls.Destroy(rig.Hulls.HandleAt(Drones(rig)[0]));
        rig.Clients[0].Input.SetDroneAutoPickup(yard.Own(0), true);
        Assert.True(yard.Until(() => Bays(rig).Bays[0].RebuildDone != 0 && Bays(rig).AutoPickup && Bays(rig).Bays[0].Out == 2));
        var before = Bays(rig).Bays[0];
        Assert.Equal(1, before.Stocked);

        // The mast comes off, a part that has nothing to do with the bay: the bay is the same part at the same place,
        // and keeps what it holds, what it has out, the drone it is rebuilding and the ship's pickup setting.
        var design = yard.DesignOf(yard.Own(0));
        var hull = Edit(yard, Without(Parts(yard), PartDroneTests.Part(design, "sensorMast")));
        Assert.True(yard.Until(() => Bays(rig).Hull == hull));
        var kept = Bays(rig).Bays[0];
        Assert.Equal((before.Stocked, before.Out, before.RebuildDone), (kept.Stocked, kept.Out, kept.RebuildDone));
        Assert.True(Bays(rig).AutoPickup);
        Assert.Equal(2, Drones(rig).Count);

        // The two that are out are the rebuilt ship's own: called home they dock in it.
        rig.Clients[0].Input.RecallDrones(hull);
        Assert.True(yard.Until(() => Drones(rig).Count == 0 && Bays(rig).Bays[0].Stocked == 3, 6000), "the drones docked in the rebuilt ship");
        rig.Clients[0].Input.LaunchDrones(hull, 2);
        Assert.True(yard.Until(() => Drones(rig).Count == 2 && Bays(rig).Bays[0].Out == 2));

        // Another kind of bay on the same node: by its place it is the bay that was there, by its type it is not. It
        // starts as a new bay does, full, and the old bay's drones have no bay with room left: they are lost.
        var parts = Parts(yard);
        var bay = yard.DesignOf(hull).Bays[0];
        parts[bay] = parts[bay] with { Type = "droneCradle" };
        hull = Edit(yard, parts);
        Assert.True(yard.Until(() => Bays(rig).Hull == hull));
        Assert.Equal((2, 0, 0L), (Bays(rig).Bays[0].Stocked, Bays(rig).Bays[0].Out, Bays(rig).Bays[0].RebuildDone));
        Assert.Empty(Drones(rig));
        Assert.True(Bays(rig).AutoPickup);

        // The first kind again: new once more.
        parts[bay] = parts[bay] with { Type = "droneBay" };
        hull = Edit(yard, parts);
        Assert.True(yard.Until(() => Bays(rig).Hull == hull));
        Assert.Equal((4, 0), (Bays(rig).Bays[0].Stocked, Bays(rig).Bays[0].Out));
        rig.Clients[0].Input.LaunchDrones(hull, 2);
        Assert.True(yard.Until(() => Drones(rig).Count == 2 && Bays(rig).Bays[0].Out == 2));

        // A fuselage is put in before the bay: the same part one place further along the tree is another bay.
        hull = Edit(yard, Before(Parts(yard), bay, new PartInstance("fuselage", "S", 2)));
        Assert.True(yard.Until(() => Bays(rig).Hull == hull));
        Assert.Equal((4, 0), (Bays(rig).Bays[0].Stocked, Bays(rig).Bays[0].Out));
        Assert.Empty(Drones(rig));

        // The bay is taken out with a drone away: the ship has no bay, the drone nothing to come home to.
        rig.Clients[0].Input.LaunchDrones(hull, 1);
        Assert.True(yard.Until(() => Drones(rig).Count == 1 && Bays(rig).Bays[0].Out == 1));
        hull = Edit(yard, Without(Parts(yard), yard.DesignOf(hull).Bays[0]));
        Assert.Empty(yard.DesignOf(hull).Bays);
        Assert.Equal(0, rig.Hulls.Info(PartYard.Index(hull)).BayPage);
        Assert.Empty(Drones(rig));
        rig.Clients[0].Input.LaunchDrones(hull, 1);
        yard.Step(60);
        Assert.Empty(Drones(rig));
    }

    [Fact]
    public void DronesOutOfABayAnEditTakesAwayAreGivenTheShipsOtherBayAsFarAsItHasRoom()
    {
        using var yard = Yard(other: SecondBay);
        var rig = yard.Rig;
        Assert.Equal(2, yard.DesignOf(yard.Own(0)).Bays.Length);
        rig.Clients[0].Input.LaunchDrones(yard.Own(0), 8);
        Assert.True(yard.Until(() => Drones(rig).Count == 8));
        yard.Step(60);
        foreach (var drone in Of(rig.Server, 0)[..2]) rig.Hulls.Destroy(drone);
        Assert.True(yard.Until(() => Bays(rig).Bays[0].Out == 2 && Bays(rig).Bays[1].Out == 4 && Bays(rig).Bays[0].RebuildDone != 0));

        // The second bay is taken out. The first has room for two of its four drones; the other two are lost. With
        // every place taken again, the first bay rebuilds nothing.
        var hull = Edit(yard, Without(Parts(yard), yard.DesignOf(yard.Own(0)).Bays[1]));
        Assert.True(yard.Until(() => Bays(rig).Hull == hull && Bays(rig).Count == 1));
        Assert.Equal((0, 4), (Bays(rig).Bays[0].Stocked, Bays(rig).Bays[0].Out));
        Assert.Equal(4, Drones(rig).Count);
        Assert.True(yard.Until(() => Bays(rig).Bays[0].RebuildDone == 0, 120));
        rig.Clients[0].Input.RecallDrones(hull);
        Assert.True(yard.Until(() => Drones(rig).Count == 0 && Bays(rig).Bays[0].Stocked == 4, 6000), "all four docked in the bay that is left");
    }

    [Fact]
    public void PartBaysAreMatchedByTheirPlaceInTheTreeAndTheirType()
    {
        var content = PartDroneTests.Variant(Cradle, SecondBay);
        var two = PartDroneTests.Surveyor(content);
        var parts = two.Parts!.Parts.ToArray();
        Span<int> same = stackalloc int[4];

        // The design against itself: each bay is itself.
        PartBays.Match(two, two, same);
        Assert.Equal((0, 1), (same[0], same[1]));

        // The first bay another kind: it is a new part, and so is everything that hangs on it. The pairing asks the
        // kind at every step from the command part (PartFuel.Match), so the second bay, which hangs on the first,
        // is a new bay too.
        var swapped = parts.ToArray();
        swapped[two.Bays[0]] = swapped[two.Bays[0]] with { Type = "droneCradle" };
        var other = PartDroneTests.Build(content, swapped);
        PartBays.Match(two, other, same);
        Assert.Equal((-1, -1), (same[0], same[1]));
        PartBays.Match(other, two, same);
        Assert.Equal((-1, -1), (same[0], same[1]));

        // The first bay taken out: the second now sits where the first sat, and is the same kind of part, so by the
        // rule it is the first bay. A ship with one bay fewer keeps the bay nearest the bow.
        var fewer = PartDroneTests.Build(content, Without(parts, two.Bays[0]));
        PartBays.Match(two, fewer, same);
        Assert.Equal(0, same[0]);

        // And no memory: it runs on the tick that applies an edit.
        var probe = new AllocationProbe();
        var kept = new int[4];
        for (var n = 0; n < 64; n++)
            while (probe.Measuring()) PartBays.Match(two, other, kept);
        Assert.Equal(0, probe.Bytes);
    }

    // ---------------------------------------------------------------- scanners

    [Fact]
    public void AScannerPartDrawsItsStandbyPowerUntilItIsLost()
    {
        // As a block ship's scanner mount does: a scanner draws its standby power whether it scans or not.
        using var rig = new PartShipRig(1, PartShipRig.OpenSpace, Content);
        var scanner = PartDroneTests.Part(rig.Design, "gasScanner");
        var standby = (float)rig.Design.Parts!.Resolved[scanner].Figure("power");
        Assert.True(standby > 0, "the example's gas scanner should draw a standby power");
        rig.Step(10);
        var before = rig.Hulls.Flight(rig.Slot).IdlePower;
        var drawn = rig.Info.Power.Idle;
        Assert.Equal(before, drawn);

        Assert.True(rig.Hulls.BlockStates.Hit(rig.Info.BlockState, scanner, float.MaxValue));
        rig.Step(10);
        output.WriteLine($"IDLE {before:0.000} with the scanner, {rig.Hulls.Flight(rig.Slot).IdlePower:0.000} without; it draws {standby:0.000}");
        Assert.Equal(before - standby, rig.Hulls.Flight(rig.Slot).IdlePower, 1e-4f);
        Assert.Equal(rig.Hulls.Flight(rig.Slot).IdlePower, rig.Info.Power.Idle);
    }

    [Fact]
    public void ALostScannerEndsItsScanAndTheShipHasNoneOfThatFamilyLeft()
    {
        using var rig = new PartShipRig(content: Content);
        var rock = PartMiningTests.AtRock(rig, standoff: 200);
        var scanner = PartDroneTests.Part(rig.Design, "asteroidScanner");
        rig.Clients[0].Input.StartAsteroidScan(rock);
        ScanUntil(rig, () => rig.Snap().Modules.Scan.State == ModuleScanState.Scanning, 10, "the scan started");
        rig.Step(60);
        Assert.Equal(9f, rig.Info.Power.Modules);

        // The scanner is a leaf of the tree: nothing leaves with it, and the ship flies on.
        Assert.True(rig.Hulls.BlockStates.Hit(rig.Info.BlockState, scanner, float.MaxValue));
        ScanUntil(rig, () => rig.Snap().Modules.Scan.State == ModuleScanState.Cancelled, 2, "the scan ended with its scanner");
        rig.Step(30);
        Assert.Equal(0f, rig.Info.Power.Modules);
        Assert.Empty(rig.Server.ModuleKnowledge(rig.Snap().PlayerId).ToArray());
        Assert.Empty(Wrecks(rig));
        ScanUntil(rig, () => rig.View().Stats.AsteroidScanner.Mount == 0, 2, "the pilot's sheet lost the scanner");
        Assert.NotEqual(0, rig.View().Stats.GasScanner.Mount);
        Assert.NotEqual(0, rig.View().Stats.AsteroidLocator.Mount);

        // Asked again once the family has cooled, there is nothing to scan with; the other families still answer.
        ScanUntil(rig, () => rig.Tick > rig.Snap().Modules.Scan.AsteroidCooldownUntilTick, 15, "the family cooled");
        rig.Clients[0].Input.StartAsteroidScan(rock);
        ScanUntil(rig, () => rig.Snap().Modules.Scan.State == ModuleScanState.NoEquipment, 2, "no scanner is left");
        rig.Clients[0].Input.PulseAsteroidLocator();
        ScanUntil(rig, () => rig.Snap().Modules.Scan is { State: ModuleScanState.Scanning, Family: ModuleFamily.AsteroidLocator }, 10, "the locator still pulses");
    }

    private static void ScanUntil(PartShipRig rig, Func<bool> done, float seconds, string what)
    {
        // A scan is prepared on a worker, so a tick may have to wait for it.
        for (var i = 0; i < seconds * 60 && !done(); i++)
        {
            rig.Step();
            Thread.Sleep(1);
        }

        Assert.True(done(), what);
    }

    [Fact]
    public void OfSeveralScannersTheBestLiveOneIsTheEquipmentByQualityThenMarkThenPlace()
    {
        // A finer gas scanner in the catalogue, fitted where the asteroid scanner was: after the plain one in the tree.
        void Fine(JsonArray parts, string quality, int mark, int plain)
        {
            PartMiningTests.Entry(parts, "gasScanner", "S")["scanner"]!["mark"] = plain;
            var fine = PartMiningTests.Entry(parts, "gasScanner", "S").DeepClone();
            fine["id"] = "gasScannerFine";
            fine["scanner"]!["quality"] = quality;
            fine["scanner"]!["mark"] = mark;
            parts.Add(fine);
        }

        static ModuleEquipment Gas(GameContent content, HullDesign design, ReadOnlySpan<ulong> alive)
        {
            PartHull.Figures(design, content.Rules, alive, default, out _, out var stats);
            Assert.Equal(default, stats.AsteroidScanner);
            return stats.GasScanner;
        }

        foreach (var (quality, mark, plain, finer) in new[] { ("Common", 2, 1, true), ("Uncommon", 1, 3, true), ("Common", 1, 1, false), ("Common", 1, 2, false) })
        {
            var content = PartDroneTests.Variant(parts => Fine(parts, quality, mark, plain),
                copy => copy.Replace("parts/surveyor.json", "\"type\": \"asteroidScanner\"", "\"type\": \"gasScannerFine\""));
            var design = PartDroneTests.Surveyor(content);
            var first = PartDroneTests.Part(design, "gasScanner");
            var second = PartDroneTests.Part(design, "gasScanner", 1);
            Assert.True(second > first);
            Assert.Equal("gasScannerFine", design.Parts!.Resolved[second].Definition.Id);

            // The better one is chosen wherever it sits; of two alike, the first in the tree.
            Assert.Equal((finer ? second : first) + 1, Gas(content, design, design.FullSet).Mount);

            // The chosen one lost, the other takes over; both lost, the ship has none.
            var alive = design.FullSet.ToArray();
            BlockSet.Remove(alive, finer ? second : first);
            Assert.Equal((finer ? first : second) + 1, Gas(content, design, alive).Mount);
            BlockSet.Remove(alive, finer ? first : second);
            Assert.Equal(default, Gas(content, design, alive));
        }
    }

    // ---------------------------------------------------------------- limits and refusals

    public static TheoryData<string, string, string> BadCatalogues => new()
    {
        // A bay's figures outside what a block's bay is held to.
        { "droneBay", "bay.capacity", "0" },
        { "droneBay", "bay.capacity", "33" },
        { "droneBay", "bay.launchRate", "0" },
        { "droneBay", "bay.launchRate", "5" },
        { "droneBay", "bay.rebuildSeconds", "0" },
        { "droneBay", "bay.rebuildSeconds", "86401" },
        { "droneBay", "bay.carryKg", "0" },
        { "droneBay", "bay.carryKg", "10000001" },
        { "droneBay", "bay.face", "\"inside\"" },
        { "droneBay", "bay.quality", "\"Shiny\"" },
        // A bay or a scanner is one box: its hatch, the way out of it and its hold slots are worked out from that box.
        { "droneBay", "boxes", """[{"min":{"x":-1000,"y":-1000,"z":0},"max":{"x":1000,"y":1000,"z":1000},"massShare":5000},{"min":{"x":-1000,"y":-1000,"z":1000},"max":{"x":1000,"y":1000,"z":2000},"massShare":5000}]""" },
        { "gasScanner", "boxes", """[{"min":{"x":-380,"y":-380,"z":0},"max":{"x":380,"y":380,"z":200},"massShare":5000},{"min":{"x":-380,"y":-380,"z":200},"max":{"x":380,"y":380,"z":430},"massShare":5000}]""" },
        // A role without its data, and the data on a part of another role.
        { "droneBay", "bay", "null" },
        { "tank", "bay", """{"quality":"Common","capacity":4,"launchRate":2,"rebuildSeconds":90,"carryKg":5000,"face":"up"}""" },
        { "gasScanner", "scanner", "null" },
        { "asteroidScanner", "scanner", "null" },
        { "asteroidLocator", "scanner", "null" },
        { "advancedLocator", "scanner", "null" },
        { "thruster", "scanner", """{"quality":"Common","mark":1,"range":1500,"accuracy":0.2,"scanSeconds":4,"powerDraw":6,"cooldownSeconds":10}""" },
        // A scanner's figures outside what a block's scanner is held to.
        { "gasScanner", "scanner.mark", "0" },
        { "gasScanner", "scanner.mark", "256" },
        { "gasScanner", "scanner.range", "0" },
        { "gasScanner", "scanner.range", "1000001" },
        { "asteroidScanner", "scanner.accuracy", "0" },
        { "asteroidScanner", "scanner.accuracy", "1.5" },
        { "asteroidScanner", "scanner.scanSeconds", "0" },
        { "asteroidScanner", "scanner.powerDraw", "0" },
        { "asteroidLocator", "scanner.cooldownSeconds", "0" },
        { "asteroidLocator", "scanner.quality", "\"Shiny\"" },
        // The filter is the advanced locator's and nobody else's.
        { "asteroidLocator", "scanner.filter", "true" },
        { "gasScanner", "scanner.filter", "true" },
        { "advancedLocator", "scanner.filter", "false" },
        // A mast that senses nothing.
        { "sensorMast", "figures.sensor", "null" },
    };

    [Theory]
    [MemberData(nameof(BadCatalogues))]
    public void ACatalogueThatGivesBayOrScannerDataToTheWrongPartOrOutsideItsBoundsIsRefused(string id, string path, string json)
    {
        var failure = Record.Exception(() => PartDroneTests.Variant(parts =>
        {
            var node = PartMiningTests.Entry(parts, id, "S");
            var keys = path.Split('.');
            for (var k = 0; k < keys.Length - 1; k++) node = node[keys[k]]!;
            var value = JsonNode.Parse(json);
            if (value is null) node.AsObject().Remove(keys[^1]);
            else node[keys[^1]] = value;
        }));
        Assert.True(failure is InvalidDataException or System.Text.Json.JsonException, $"{id} {path} = {json}: {failure}");
    }

    [Fact]
    public void AShipMayCarryOnlyAsManyBaysAsItsPilotIsToldOfAndLocatorsOfOneKind()
    {
        var content = PartDroneTests.Variant(other: SecondBay);
        var tree = content.PartShip!.Tree;
        var limits = content.Blocks.Limits;
        Assert.Equal(DroneBayRules.MaxBays, limits.MaxBays);
        Assert.Equal(PartRefusal.None, PartAdmission.Check(tree, out _, limits));
        Assert.Equal(PartRefusal.None, PartAdmission.Check(tree, out _, limits with { MaxBays = 2 }));
        Assert.Equal(PartRefusal.TooManyBays, PartAdmission.Check(tree, out _, limits with { MaxBays = 1 }));
        Assert.Throws<InvalidDataException>(() => HullDesign.OfParts("Surveyor", HullClass.Ship, Vector3.One, tree, content.Rules, limits with { MaxBays = 1 }));

        // The asteroid scanner swapped for a basic locator beside the advanced one: a tree, but not a ship.
        var parts = Content.PartShip!.Tree.Parts.ToArray();
        var design = PartDroneTests.Surveyor();
        var scanner = PartDroneTests.Part(design, "asteroidScanner");
        parts[scanner] = parts[scanner] with { Type = "asteroidLocator" };
        Assert.True(PartRules.TryCreate(Content.Parts, parts, preorder: false, out var mixed, out _, out var error), error);
        Assert.Equal(PartRefusal.MixedLocators, PartAdmission.Check(mixed!, out _, Content.Blocks.Limits));
        Assert.Throws<InvalidDataException>(() => PartDroneTests.Build(Content, mixed!));
        Assert.Contains("locator", ShipEditor.RefusalText(PartRefusal.MixedLocators));
        Assert.Contains("drone bays", ShipEditor.RefusalText(PartRefusal.TooManyBays));

        // Two of one kind are a ship: the second is a spare.
        parts[scanner] = parts[scanner] with { Type = "advancedLocator" };
        Assert.True(PartRules.TryCreate(Content.Parts, parts, preorder: false, out var spare, out _, out error), error);
        Assert.Equal(PartRefusal.None, PartAdmission.Check(spare!, out _, Content.Blocks.Limits));
        parts[scanner] = parts[scanner] with { Type = "asteroidLocator" };
        parts[PartDroneTests.Part(design, "advancedLocator")] = parts[PartDroneTests.Part(design, "advancedLocator")] with { Type = "asteroidLocator" };
        Assert.True(PartRules.TryCreate(Content.Parts, parts, preorder: false, out var basic, out _, out error), error);
        Assert.Equal(PartRefusal.None, PartAdmission.Check(basic!, out _, Content.Blocks.Limits));

        // The server refuses the upload of the mixed tree and the ship stays as it was.
        using var yard = Yard();
        var before = yard.Own(0);
        Assert.True(yard.Until(() => yard.Open(0).Phase == EditorPhase.Open, 4000), yard.Editor(0).Reason.ToString());
        var mixedParts = yard.DesignOf(before).Parts!.Parts.ToArray();
        mixedParts[scanner] = mixedParts[scanner] with { Type = "asteroidLocator" };
        var view = yard.Commit(0, PartYard.Bytes(yard.Tree(mixedParts), yard.DesignOf(before)));
        Assert.Equal(EditorReason.Invalid, view.Reason);
        yard.Step(30);
        Assert.Equal(before, yard.Own(0));
    }

    [Fact]
    public void APlayerHasOnlyAsManyDronesOutAsTheContentAllowsFromAPartShipToo()
    {
        var content = PartDroneTests.Variant(other: copy => copy.Replace("blocks/drones.json", "\"maxPerPlayer\": 12", "\"maxPerPlayer\": 3").Replace("blocks/drones.json", "\"maxDrones\": 12", "\"maxDrones\": 3"));
        using var rig = PartDroneTests.Rig(content: content);
        rig.Clients[0].Input.LaunchDrones(rig.Own, 4);
        Until(rig, () => Drones(rig).Count == 3, 10, "three drones came out");
        rig.Step(300);
        Assert.Equal(3, Drones(rig).Count);
        Assert.Equal((1, 3, 0), (Bays(rig).Bays[0].Stocked, Bays(rig).Bays[0].Out, Bays(rig).Bays[0].Pending));
        rig.Clients[0].Input.LaunchDrones(rig.Own, 1);
        Until(rig, () => Bays(rig).Reply == DroneReply.PlayerLimit, 3, "the fourth is refused");
        Assert.Equal(3, Drones(rig).Count);
    }

    // ---------------------------------------------------------------- memory

    [Fact]
    public void TheServersTickAndThePredictingClientTakeNoMemoryWhileAPartShipsDronesFetchAndItsLocatorPulses()
    {
        using var rig = PartDroneTests.Rig();
        rig.Clients[0].Input.SetDroneAutoPickup(rig.Own, true);
        Until(rig, () => Bays(rig).AutoPickup, 2, "the setting came back from the server");

        // Once through everything unmeasured: a fetch from launch to stow and a pulse, so nothing is met for the first time.
        PartDroneTests.Place(rig, Content, new Vector3(-120, 10, 30), size: 1);
        Until(rig, () => PartDroneTests.Loose(rig).Items.Length == 0, 240, "the first container was stowed");
        rig.Clients[0].Input.PulseAsteroidLocator();
        ScanUntil(rig, () => rig.Snap().Modules.Scan.State == ModuleScanState.Completed, 20, "the first pulse completed");
        Until(rig, () => PartDroneTests.Parked(rig) && Bays(rig).Fetching == 0, 60, "the drones wait");
        ScanUntil(rig, () => rig.Tick > rig.Snap().Modules.Scan.LocatorCooldownUntilTick, 30, "the locator cooled");

        // Measured: the drones holding station go for a second container, carry it, hand it to the beam and it is
        // stowed, while the locator pulses again.
        PartDroneTests.Place(rig, Content, new Vector3(140, -20, -10), size: 1, resource: "nickel");
        rig.Clients[0].Input.PulseAsteroidLocator();
        var probe = new AllocationProbe();
        var (fetching, carried, pulsed, steps) = (false, false, false, 0);
        for (; steps < 3600 && !(PartDroneTests.Loose(rig).Items.Length == 0 && fetching && pulsed); steps++)
        {
            while (probe.Measuring()) rig.Step();
            fetching |= Bays(rig).Fetching > 0;
            carried |= rig.Snap().DroneCarryCount > 0;
            pulsed |= rig.Info.Power.Modules > 0;
        }

        Assert.Equal(0, probe.Bytes);
        Assert.True(fetching && carried && pulsed, $"fetching {fetching}, carried {carried}, pulsed {pulsed}");
        Assert.Equal(2, PartDroneTests.Held(rig));
        output.WriteLine($"{steps} ticks of a fetch and a pulse on a ship of parts took no memory");
    }
}
