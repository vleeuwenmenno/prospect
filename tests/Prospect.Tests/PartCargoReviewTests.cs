using System.Numerics;
using System.Reflection;
using Prospect.Engine.IO;
using Prospect.Game.Client;
using Prospect.Game.Persistence;
using Prospect.Game.Protocol;
using Prospect.Game.Server;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// What a second reading of cargo on ships of parts found and what its mutants got past: each test here failed
/// with the defect or the mutant it names in place.
/// </summary>
public sealed class PartCargoReviewTests(ITestOutputHelper output)
{
    private static readonly GameContent Content = GameContent.Load(AppPaths.Content(), cargoShip: true);
    private static int Rack(HullDesign design) => PartShipSaveTests.PartOf(design, "cargoRack");
    private static FreeContainers Loose(ServerHost server) => MiningFixtures.Field<FreeContainers>(server, "_containers");

    /// <summary>A size-2 container of the first resource, 3.9 t: heavy enough to move a 30 t ship's centre.</summary>
    private static HoldContainer Heavy(HullDesign design) => new(Rack(design), 2, 0, 3900, Content.Cargo.Sizes[2].Hull, default);

    private static void Stow(PartShipRig rig, int slot, int count = 1)
    {
        var design = rig.Field.Designs[rig.Hulls.Info(slot).Design];
        for (var i = 0; i < count; i++)
            Assert.True(rig.Hulls.BlockStates.TryAddCargo(rig.Hulls.Info(slot).BlockState, rig.Server.Content, Heavy(design), new byte[1024]));
        rig.Field.Refit(slot);
    }

    [Fact]
    public void AHoldThatGrewWhileTheDesignWasPublishedRefusesTheEditOnceAndLeavesItOpen()
    {
        using var yard = new PartYard(edit: files => files.Replace("ships/fleet.json", "\"file\": \"skiff\"", "\"file\": \"freighter\""));
        var rig = yard.Rig;
        yard.Step(90);
        yard.Open(0);
        var design = yard.DesignOf(yard.Own(0));
        var rack = Rack(design);
        var parts = design.Parts!.Parts.ToArray();
        parts[rack] = parts[rack] with { Steps = 2 };
        var smaller = PartYard.Bytes(yard.Tree(parts), design);

        // The hold is empty when the server decides, so the smaller rack is admitted and published; the client
        // then takes its time to install the design, as a slow machine does.
        yard.Held[0] = true;
        Assert.True(rig.Clients[0].Input.CommitEdit(yard.Editor(0).Token, smaller));
        Assert.True(yard.Until(() => yard.Editor(0).Phase == EditorPhase.Publishing), yard.Editor(0).ToString());

        // Meanwhile the hold takes more than two steps of rack have room for, as a beam stowing would give it.
        Stow(rig, rig.Slot, 5);
        yard.Held[0] = false;
        Assert.True(yard.Until(() => yard.Editor(0).Reason == EditorReason.CargoFull), yard.Editor(0).ToString());
        Assert.Equal(EditorPhase.Open, yard.Editor(0).Phase);
        Assert.Equal(rig.Own, yard.Own(0));
        Assert.Equal(5, rig.Hulls.BlockStates.Cargo(rig.Info.BlockState).Length);

        // Said once: the server does not ask the hull again every tick.
        var serial = yard.Editor(0).Serial;
        yard.Step(30);
        Assert.Equal(serial, yard.Editor(0).Serial);

        // A tree with another part where the rack was has no rack for the load: refused, not taken for one.
        var swapped = (PartInstance[])parts.Clone();
        swapped[rack] = swapped[rack] with { Type = "fuselage", Steps = 2 };
        Assert.False(CargoTransfer.Fits(rig.Server.Content, design, yard.Tree(swapped), rig.Hulls.BlockStates.Cargo(rig.Info.BlockState)));
        var refused = yard.Commit(0, PartYard.Bytes(yard.Tree(swapped), design));
        Assert.Equal(EditorReason.CargoFull, refused.Reason);
        Assert.Equal(EditorPhase.Open, refused.Phase);

        // And the edit is the player's again: a rack with room goes through, the load with it.
        parts[rack] = parts[rack] with { Steps = 5 };
        var changed = yard.Apply(0, yard.Tree(parts), design);
        Assert.Equal(5, rig.Hulls.BlockStates.Cargo(rig.Hulls.Info(PartYard.Index(changed)).BlockState).Length);
    }

    [Fact]
    public void ALoadFollowsItsRackByItsPathWhenAnEditGivesTheRackAnotherNumber()
    {
        HullDesign Build(params PartInstance[] parts)
        {
            Assert.True(PartRules.TryCreate(Content.Parts, parts, preorder: false, out var tree, out _, out var error), error);
            return HullDesign.OfParts("Hauler", HullClass.Ship, Vector3.One, tree!, Content.Rules, Content.ShipRules.Limits);
        }

        // A truss carries two small stacks side by side. The port one comes first in the tree, so with a part there
        // the rack to starboard has a higher number than without.
        PartInstance cockpit = new("cockpit", "S"), adapter = new("adapter", "S", 0, 0, new("tail", "nose")), truss = new("truss", "M", 2, 1, new("tail", "nose"));
        var from = Build(cockpit, adapter, truss, new("fuselage", "S", 2, 2, new("tailPort", "nose")), new("cargoRack", "S", 2, 2, new("tailStarboard", "nose")));
        var to = Build(cockpit, adapter, truss, new("cargoRack", "S", 3, 2, new("tailStarboard", "nose")));
        var (was, now) = (Rack(from), Rack(to));
        Assert.Equal((4, 3), (was, now));
        using var store = new BlockStateStore();
        var handle = store.Create(from, true);
        var scratch = new byte[512];
        for (var i = 0; i < 7; i++)
            Assert.True(store.TryAddCargo(handle, Content, new HoldContainer(was, i % 3, 0, 10, Content.Cargo.Sizes[i % 3].Hull, default), scratch));
        var planned = new HoldContainer[7];
        Assert.True(CargoTransfer.TryPlan(Content, from, to, store.Cargo(handle), planned, scratch));
        Assert.All(planned, held => Assert.Equal(now, held.Rack));
        var next = store.Create(to, true);
        Assert.True(store.TrySetCargo(next, Content, planned));
        Assert.True(CargoTransfer.Fits(Content, from, to.Parts!, store.Cargo(handle)));

        // The other way the gyro comes back before the rack, and the load goes with the rack again.
        Assert.True(CargoTransfer.TryPlan(Content, to, from, store.Cargo(next), planned, scratch));
        Assert.All(planned, held => Assert.Equal(was, held.Rack));

        // A rack moved to another place is another rack: nothing says the load went with it.
        var moved = Build(cockpit, adapter, truss, new("cargoRack", "S", 3, 2, new("tailPort", "nose")));
        Assert.False(CargoTransfer.TryPlan(Content, from, moved, store.Cargo(handle), planned, scratch));
        Assert.False(CargoTransfer.Fits(Content, from, moved.Parts!, store.Cargo(handle)));
    }

    [Fact]
    public void ALoadedShipUnderThrustBoostAndTurnIsNeverCorrected()
    {
        using var rig = new PartShipRig(1, PartShipRig.OpenSpace, Content);
        var dry = rig.Hulls.Flight(rig.Slot);
        Stow(rig, rig.Slot, 6);
        rig.Step(120);
        Assert.Equal(6, rig.View().Cargo.Length);
        Assert.Equal(dry.Mass + 6 * 3.9f, rig.Hulls.Flight(rig.Slot).Mass, 3);
        rig.Reset();
        var start = rig.State.Position;
        rig.Fly(new PlayerControls { Forward = 1 }, 200);
        var reached = (float)(rig.State.Position - start).Length;
        rig.Fly(new PlayerControls { Forward = 1, Boost = true, Aim = rig.Aim(0.8f, 0.4f), Align = true }, 200);
        rig.Fly(new PlayerControls { Strafe = 1, Vertical = -1, Roll = 1 }, 200);
        rig.Fly(default, 300);
        output.WriteLine($"loaded manoeuvre, {reached:0.00} m in the first 200 ticks: " + rig.Figures);
        rig.AssertNeverCorrected("loaded manoeuvre");

        // The load is in the step and not only on the sheet: the same keys take the empty ship further.
        using var empty = new PartShipRig(1, PartShipRig.OpenSpace, Content);
        empty.Step(120);
        var from = empty.State.Position;
        empty.Fly(new PlayerControls { Forward = 1 }, 200);
        var light = (float)(empty.State.Position - from).Length;
        Assert.True(light > reached * 1.3f, $"empty {light:0.00} m, loaded {reached:0.00} m");
    }

    [Fact]
    public void AWreckWithABeamNeitherPullsNorBillsAndLetsGoOfWhatItHeld()
    {
        using var rig = new PartShipRig(1, PartShipRig.OpenSpace, Content);
        var design = rig.Design;
        var free = CargoEjection.Make(Content.Cargo, design, Heavy(design), rig.State, default, 0, 0, false);
        free.Position += new Double3(0, 6, 0);
        free.PickupReadyTick = 0;
        Assert.True(Loose(rig.Server).Add(Content, free, out _));
        rig.Step(10);
        Assert.True(Loose(rig.Server).Items[0].TractorPowered);
        Assert.True(rig.Info.Power.Tractor > 0);

        // The cockpit goes: every piece of the ship is a wreck, the piece with the beam and the reactor among them.
        Assert.True(rig.Hulls.BlockStates.Hit(rig.Info.BlockState, 0, float.MaxValue));
        var wrecks = 0;
        for (var n = 0; n < 120; n++)
        {
            rig.Step();
            wrecks = 0;
            for (var i = 0; i < rig.Hulls.Slots; i++)
            {
                if (!rig.Hulls.IsAliveAt(i) || !rig.Hulls.Info(i).Wreck) continue;
                wrecks++;
                Assert.Equal(0, rig.Hulls.Info(i).TractorDemand);
                Assert.Equal(0, rig.Hulls.Info(i).Power.Tractor);
            }

            if (n < 2) continue;
            var body = Assert.Single(Loose(rig.Server).Items.ToArray());
            Assert.Equal(0u, body.TractorHull);
            Assert.False(body.TractorPowered);
        }

        Assert.True(wrecks > 0);
    }

    [Fact]
    public void EverySlotOfAFullRackLiesInsideTheRackBetweenItsFlanges()
    {
        using var rig = new PartShipRig(content: Content);
        var design = rig.Design;
        var rack = Rack(design);
        var shell = new HoldContainer(rack, 0, -1, 0, 1, default);
        var scratch = new byte[1024];
        for (var i = 0; i < 54; i++) Assert.True(rig.Hulls.BlockStates.TryAddCargo(rig.Info.BlockState, Content, shell, scratch));
        var solid = design.CargoSolids[rack];
        var inset = design.Parts!.Resolved[rack].Definition.Rack!.Inset * PartRack.Cell;
        var half = FreeContainers.Half(Content.Cargo, 0);
        var sum = Vector3.Zero;
        var seen = new HashSet<(int, int, int)>();
        foreach (var held in rig.Hulls.BlockStates.Cargo(rig.Info.BlockState))
        {
            var local = Vector3.Transform(PartRack.Point(design, Content.Cargo, rack, held.Size, held.At) - solid.Center, Quaternion.Conjugate(solid.Orientation));
            Assert.True(MathF.Abs(local.X) + half.X <= solid.Half.X + 1e-4f, $"slot {held.At} at {local} leaves the rack's width");
            Assert.True(MathF.Abs(local.Y) + half.Y <= solid.Half.Y + 1e-4f, $"slot {held.At} at {local} leaves the rack's height");
            Assert.True(MathF.Abs(local.Z) + half.Z <= solid.Half.Z - inset + 1e-4f, $"slot {held.At} at {local} lies in a flange");
            Assert.True(seen.Add((held.At.X, held.At.Y, held.At.Z)), $"slot {held.At} is given twice");
            sum += local;
        }

        // A full rack is packed evenly about its own middle.
        Assert.True((sum / 54).Length() < 1e-4f, $"the slots' middle is {sum / 54} off the rack's");

        // The way out is the same slot slid through the open face, clear of the rack by the margin asked.
        var first = rig.Hulls.BlockStates.Cargo(rig.Info.BlockState)[0];
        var inside = PartRack.Point(design, Content.Cargo, rack, 0, first.At);
        var outside = PartRack.Point(design, Content.Cargo, rack, 0, first.At, 0.25f);
        var up = Vector3.Transform(Facings.Vector(design.RackFace(rack)), solid.Orientation);
        var moved = outside - inside;
        Assert.True((moved - up * Vector3.Dot(moved, up)).Length() < 1e-4f, "a container leaves along the opening's normal");
        Assert.Equal(solid.Half.Y + half.Y + 0.25f, Vector3.Dot(outside - solid.Center, up), 4);
    }

    private static HullCollider[] Solids(HullDesign design) =>
        (HullCollider[])typeof(HullDesign).GetField("_cargoSolids", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(design)!;

    [Fact]
    public void ABeamOnTheClosedSideOfARackDoesNotSeeItsOpeningThroughTheRack()
    {
        using var rig = new PartShipRig(content: Content);
        var design = rig.Design;
        var rack = Rack(design);
        Assert.True(TractorReach.PartOpening(design, default, 0, rack));
        var solids = Solids(design);
        var beam = design.Mounts[0].Parent;
        var centre = solids[rack].Center;

        // The emitter hangs six metres over the open face and looks down at it: in view.
        void Set(float height, float turn)
        {
            solids[beam] = solids[beam] with { Center = centre + new Vector3(0, height, 0), Orientation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, turn) };
            design.MountOffsets[0] = solids[beam].Center + Vector3.Transform(Vector3.UnitZ * solids[beam].Half.Z, solids[beam].Orientation);
        }

        Set(6, MathF.PI / 2);
        Assert.True(Vector3.Transform(Vector3.UnitZ, solids[beam].Orientation).Y < -0.99f);
        Assert.True(TractorReach.PartOpening(design, default, 0, rack));

        // The same emitter under the rack, looking up at its closed floor: the opening is in range and in front of
        // the emitter, and nothing but the rack itself lies between. The rack is not a window.
        Set(-6, -MathF.PI / 2);
        Assert.True(Vector3.Transform(Vector3.UnitZ, solids[beam].Orientation).Y > 0.99f);
        Assert.False(TractorReach.PartOpening(design, default, 0, rack));
    }

    [Fact]
    public void ATurnedSolidBlocksABeamWhereItLiesAndNotWhereItWouldLieUnturned()
    {
        using var rig = new PartShipRig(content: Content);
        var design = rig.Design;
        var boxes = design.Collision.Boxes;
        var bar = Array.FindIndex(boxes, b => b.Owner == 0);
        var far = new Vector3(0, 50, 0);

        // A thin bar four metres long, far from the ship: along x as it is made, along z once turned a quarter about y.
        boxes[bar] = boxes[bar] with { Center = far, Half = new Vector3(2, 0.05f, 0.05f), Orientation = Quaternion.Identity };
        Assert.False(TractorReach.Clear(design, default, far + new Vector3(1, 0, -1), far + new Vector3(1, 0, 1)));
        Assert.True(TractorReach.Clear(design, default, far + new Vector3(-1, 0, 1), far + new Vector3(1, 0, 1)));
        boxes[bar] = boxes[bar] with { Orientation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2) };
        Assert.True(TractorReach.Clear(design, default, far + new Vector3(1, 0, -1), far + new Vector3(1, 0, 1)));
        Assert.False(TractorReach.Clear(design, default, far + new Vector3(-1, 0, 1), far + new Vector3(1, 0, 1)));
    }

    [Fact]
    public void TheShieldIsPaidBeforeTheBeamWhenThePowerCoversOnlyOne()
    {
        using var rig = new PartShipRig(1, PartShipRig.OpenSpace, Content);
        var design = rig.Design;
        rig.Hulls.BlockStates.Lose(rig.Info.BlockState, PartShipSaveTests.PartOf(design, "reactor"));
        rig.Step(3);

        // What a tick at rest leaves of the battery with no reactor, a full shield and no beam at work.
        var storage = rig.Hulls.Flight(rig.Slot).EnergyStorage;
        rig.State.Shield = rig.Hulls.Flight(rig.Slot).ShieldCapacity;
        rig.State.Energy = storage / 2;
        rig.Step();
        var idle = storage / 2 - rig.State.Energy;
        Assert.True(idle >= 0 && idle < storage / 4, $"idle {idle} MJ a tick");

        var light = Heavy(design) with { Amount = 200 };
        var free = CargoEjection.Make(Content.Cargo, design, light, rig.State, default, 0, 0, false);
        free.Position += new Double3(0, 6, 0);
        free.PickupReadyTick = 0;
        Assert.True(Loose(rig.Server).Add(Content, free, out _));
        rig.State.Energy = storage / 2;
        rig.Step(3);
        var demand = rig.Info.TractorDemand;
        Assert.True(demand > 0 && rig.Info.Power.Tractor == demand, $"demand {demand} MW, paid {rig.Info.Power.Tractor} MW");
        var flight = rig.Hulls.Flight(rig.Slot);
        Assert.True(flight.ShieldPower > demand, $"the emitter draws {flight.ShieldPower} MW, the beam {demand} MW");

        // Enough for the beam and a fifth more, and an empty shield that would take all of it.
        rig.State.Shield = 0;
        rig.State.ShieldCooldown = 0;
        rig.State.ShieldOffline = false;
        rig.State.Energy = idle + demand * HullSim.Dt * 1.2f;
        rig.Step();
        Assert.True(rig.Info.Power.Shield > 0, "the shield should have taken what there was");
        Assert.Equal(0, rig.Info.Power.Tractor);
        Assert.False(Loose(rig.Server).Items[0].TractorPowered);
    }

    [Fact]
    public void ABeamThatIsShotAwayLetsGoAndTakesNothing()
    {
        using var rig = new PartShipRig(1, PartShipRig.OpenSpace, Content);
        var design = rig.Design;
        var free = CargoEjection.Make(Content.Cargo, design, Heavy(design), rig.State, default, 0, 0, false);
        free.Position += new Double3(0, 6, 0);
        free.PickupReadyTick = 0;
        Assert.True(Loose(rig.Server).Add(Content, free, out _));
        rig.Step(10);
        Assert.True(Loose(rig.Server).Items[0].TractorPowered);
        var point = design.MountOffsets[0] + new Vector3(0, 5, 0);
        Assert.True(TractorReach.Sees(design, rig.Hulls.Blocks(rig.Slot), 0, point));

        var beam = design.Mounts[0].Parent;
        Assert.True(rig.Hulls.BlockStates.Hit(rig.Info.BlockState, beam, float.MaxValue));
        for (var n = 0; n < 240; n++)
        {
            rig.Step();
            var body = Assert.Single(Loose(rig.Server).Items.ToArray());
            Assert.Equal(0u, body.TractorHull);
            Assert.Equal(0, rig.Info.TractorDemand);
            Assert.Equal(0, rig.Info.Power.Tractor);
        }

        Assert.False(TractorReach.Sees(design, rig.Hulls.Blocks(rig.Slot), 0, point));
        Assert.False(TractorReach.Sees(design, rig.Hulls.Blocks(rig.Slot), 0, point, final: true));
        Assert.False(TractorReach.PartOpening(design, rig.Hulls.Blocks(rig.Slot), 0, Rack(design)));
        Assert.Equal(0, rig.Hulls.BlockStates.Cargo(rig.Info.BlockState).Length);
    }

    [Fact]
    public void ALostRackIsNoLongerRoomOnTheSheetAndABeamCountsToTheWiresLimit()
    {
        using var rig = new PartShipRig(1, PartShipRig.OpenSpace, Content);
        rig.Step(30);
        Assert.Equal(54, rig.View().Stats.CargoHold);
        Assert.True(rig.Hulls.BlockStates.Hit(rig.Info.BlockState, PartShipSaveTests.PartOf(rig.Design, "tractorBeam"), float.MaxValue));
        rig.Step(30);
        Assert.Equal(54, rig.View().Stats.CargoHold);

        // One beam fits a limit of one; none fits a limit of none.
        Assert.Equal(PartRefusal.None, PartAdmission.Check(Content.PartShip!.Tree, out _, Content.ShipRules.Limits with { MaxMounts = 1 }));
        Assert.Equal(PartRefusal.TooManyTractors, PartAdmission.Check(Content.PartShip!.Tree, out _, Content.ShipRules.Limits with { MaxMounts = 0 }));

        // Without its rack a ship has no hold. The rack is the root's only way aft here, so the ship keeps its bow.
        var figures = default(FlightParams);
        var alive = rig.Hulls.Blocks(rig.Slot).ToArray();
        BlockSet.Remove(alive, Rack(rig.Design));
        rig.Design.PartFigures(alive, rig.Hulls.BlockStates.TankLevels(rig.Info.BlockState), out figures, out var stats);
        Assert.Equal(0, stats.CargoHold);
    }

    [Theory]
    [InlineData("past the rack's width")]
    [InlineData("past the rack's height")]
    [InlineData("past the rack's length")]
    [InlineData("two in one slot")]
    [InlineData("in a part that is no rack")]
    [InlineData("more than its size holds")]
    [InlineData("a size there is none of")]
    public void ASavedHoldThatDoesNotFitItsPartRackIsRefused(string what)
    {
        var folder = SaveRig.NewWorld(Content);
        var config = new ServerConfig { FirstShip = FirstShipChoice.Example };
        int rack;
        GridSize grid;
        using (var rig = new SaveRig(folder, Content, config: config))
        {
            rig.Join();
            rig.Tick(20);
            var slot = PartShipSaveTests.Flown(rig);
            var design = rig.Field.Designs[rig.Hulls.Info(slot).Design];
            rack = Rack(design);
            var cells = design.RackSize(rack);
            var unit = Content.Cargo.UnitSize;
            grid = new GridSize((int)MathF.Floor(cells.X * PartRack.Cell / unit), (int)MathF.Floor(cells.Y * PartRack.Cell / unit), (int)MathF.Floor(cells.Z * PartRack.Cell / unit));
            Assert.Equal(new GridSize(3, 3, 6), grid);
            for (var i = 0; i < 2; i++)
                Assert.True(rig.Hulls.BlockStates.TryAddCargo(rig.Hulls.Info(slot).BlockState, Content, new HoldContainer(rack, 0, 0, 40, Content.Cargo.Sizes[0].Hull, default), new byte[1024]));
            rig.Field.Refit(slot);
            rig.Tick(10);
            Assert.True(rig.Close().Clean);
        }

        // The save as it is loads, and so does one whose container stands in the rack's last cell.
        using (new SaveRig(folder, Content, config: config)) { }
        using (new SaveRig(folder, Content, world =>
        {
            ref var held = ref world.Cargo[world.Hulls[0].CargoStart];
            held = held with { At = new GridSize(grid.X - 1, grid.Y - 1, grid.Z - 1) };
            return world;
        }, config: config)) { }

        WorldSnapshot Spoil(WorldSnapshot world)
        {
            var hull = world.Hulls[0];
            Assert.Equal(2, hull.CargoCount);
            ref var held = ref world.Cargo[hull.CargoStart];
            held = what switch
            {
                "past the rack's width" => held with { At = new GridSize(grid.X, 0, 0) },
                "past the rack's height" => held with { At = new GridSize(0, grid.Y, 0) },
                "past the rack's length" => held with { At = new GridSize(0, 0, grid.Z) },
                "two in one slot" => held with { At = world.Cargo[hull.CargoStart + 1].At },
                "in a part that is no rack" => held with { Rack = 0 },
                "more than its size holds" => held with { Amount = 1e9 },
                "a size there is none of" => held with { Size = 8 },
                _ => throw new InvalidOperationException(what),
            };
            return world;
        }

        var refusal = Assert.Throws<InvalidDataException>(() => new SaveRig(folder, Content, Spoil, config: config));
        output.WriteLine($"{what}: {refusal.Message}");
        Assert.Contains("cargo", refusal.Message);
        Assert.False(folder.Leased);
        using (new SaveRig(folder, Content, config: config)) { }
    }

    /// <summary>
    /// Flies nothing and waits for the beam: returns the loose body as it was on the last tick before it was stowed,
    /// and the hold record it became.
    /// </summary>
    private static (FreeContainer Last, HoldContainer Held) UntilStowed(PartShipRig rig, int ticks = 3000)
    {
        var last = default(FreeContainer);
        for (var n = 0; n < ticks; n++)
        {
            if (!Loose(rig.Server).Items.IsEmpty) last = Loose(rig.Server).Items[0];
            rig.Step();
            var hold = rig.Hulls.BlockStates.Cargo(rig.Info.BlockState);
            if (!hold.IsEmpty)
            {
                Assert.True(Loose(rig.Server).Items.IsEmpty);
                return (last, hold[0]);
            }
        }

        Assert.Fail($"not stowed in {ticks} ticks: {(Loose(rig.Server).Items.IsEmpty ? "gone" : Loose(rig.Server).Items[0].ToString())}");
        return default;
    }

    private static Vector3 InHull(PartShipRig rig, Double3 point) =>
        Vector3.Transform(point.RelativeTo(rig.State.Position), Quaternion.Conjugate(rig.State.Orientation));

    [Fact]
    public void AContainerIsStowedWhereItsSlotIsAndTurnedAsItsRackIs()
    {
        using var rig = new PartShipRig(1, PartShipRig.OpenSpace, Content);
        var design = rig.Design;
        rig.Step(30);
        var free = CargoEjection.Make(Content.Cargo, design, Heavy(design), rig.State, default, 0, 0, false);
        free.Position += Vector3.Transform(new Vector3(1.5f, 7, 0.5f), rig.State.Orientation);
        free.Orientation = Quaternion.CreateFromYawPitchRoll(0.7f, 0.3f, 1.1f);
        free.Velocity = Vector3.Zero;
        free.AngularVelocity = Vector3.Zero;
        free.PickupReadyTick = 0;
        Assert.True(Loose(rig.Server).Add(Content, free, out _));
        var (last, held) = UntilStowed(rig);

        // The ship is at rest, so where the body was a tick before is where it was taken from: its slot, to within
        // the tolerance the pull stows by and a tick of the final glide.
        var slot = PartRack.Point(design, Content.Cargo, held.Rack, held.Size, held.At);
        var off = (InHull(rig, last.Position) - slot).Length();
        var most = Content.Cargo.Tractor.ToleranceMetres + Content.Cargo.Tractor.FinalSpeed * HullSim.Dt + 0.01f;
        output.WriteLine($"stowed {off:0.000} m from its slot (at most {most:0.000} m)");
        Assert.True(off <= most, $"stowed {off:0.000} m from its slot");
        var turn = rig.State.Orientation * PartRack.Turn(design, held.Rack);
        Assert.True(MathF.Abs(Quaternion.Dot(last.Orientation, turn)) > 0.999f, "stowed turned as its rack is");
    }

    /// <summary>
    /// The Freighter with its rack rolled a quarter turn, so the opening faces port, and its beam on the port flank
    /// in place of a thruster: nothing in it lies along the hull's axes as the rack does.
    /// </summary>
    private static GameContent SideLoader(ContentCopy files)
    {
        const string Thruster = "{ \"type\": \"thruster\", \"size\": \"S\", \"parent\": 1, \"join\": { \"on\": \"portFore\", \"using\": \"base\" } }";
        const string Beam = "{ \"type\": \"tractorBeam\", \"size\": \"S\", \"parent\": 1, \"join\": { \"on\": \"roof\", \"using\": \"base\" } }";
        const string Join = "\"steps\": 4, \"parent\": 1, \"join\": { \"on\": \"tail\", \"using\": \"nose\"";
        var ship = files.Read("parts/freighter.json");
        Assert.Contains(Thruster, ship);
        Assert.Contains(Beam, ship);
        Assert.Contains(Join + " }", ship);
        ship = ship.Replace(Thruster, Thruster.Replace("thruster", "tractorBeam"))
            .Replace(Beam, Beam.Replace("tractorBeam", "thruster"))
            .Replace(Join + " }", Join + ", \"angles\": { \"z\": 270 } }");
        files.Write("parts/sideloader.json", ship);
        files.Replace("ships/fleet.json", "\"file\": \"skiff\"", "\"file\": \"sideloader\"");
        return files.Load();
    }

    [Fact]
    public void ARackRolledOntoItsSideIsLoadedThroughItsSideAndGivesItsLoadBackThatWay()
    {
        using var files = new ContentCopy();
        var content = SideLoader(files);
        using var rig = new PartShipRig(1, PartShipRig.OpenSpace, content);
        var design = rig.Design;
        var rack = Rack(design);
        var solid = design.CargoSolids[rack];
        var open = Vector3.Transform(Facings.Vector(design.RackFace(rack)), solid.Orientation);
        output.WriteLine($"the rack opens toward {open}; the emitter is at {design.MountOffsets[0]}");
        Assert.True(MathF.Abs(open.X) > 0.99f, "the rack should open to a side");
        Assert.Single(design.Mounts.ToArray());
        Assert.True(MathF.Sign(design.MountOffsets[0].X) == MathF.Sign(open.X), "the beam should be on the side the rack opens to");
        Assert.True(TractorReach.PartOpening(design, default, 0, rack));

        // The beam starts at the outer end of its own solid, the way that solid points.
        var emitter = design.CargoSolids[design.Mounts[0].Parent];
        var outward = Vector3.Transform(Vector3.UnitZ, emitter.Orientation);
        Assert.True(outward.X < -0.99f);
        Assert.True((design.MountOffsets[0] - (emitter.Center + outward * emitter.Half.Z)).Length() < 1e-5f);
        rig.Step(30);

        var held = new HoldContainer(rack, 2, 0, 3900, content.Cargo.Sizes[2].Hull, default);
        var free = CargoEjection.Make(content.Cargo, design, held, rig.State, default, 0, 0, false);
        free.Position += Vector3.Transform(open * 6 + new Vector3(0, 1, 0.5f), rig.State.Orientation);
        free.Velocity = Vector3.Zero;
        free.AngularVelocity = Vector3.Zero;
        free.PickupReadyTick = 0;
        Assert.True(Loose(rig.Server).Add(content, free, out _));

        // A body in the beam takes the hull's spin as its own frame sees it, which is the rack's and not the hull's.
        rig.Step(10);
        Assert.True(Loose(rig.Server).Items[0].TractorPowered);
        rig.State.AngularVelocity = new Vector3(0.02f, 0.03f, 0.01f);
        rig.Step();
        var seen = Vector3.Transform(rig.State.AngularVelocity, Quaternion.Conjugate(PartRack.Turn(design, rack)));
        Assert.True(rig.State.AngularVelocity.Length() > 0.01f);
        Assert.True((Loose(rig.Server).Items[0].AngularVelocity - seen).Length() < 1e-6f, $"spin {Loose(rig.Server).Items[0].AngularVelocity}, the hull's in its frame {seen}");
        var (last, stowed) = UntilStowed(rig);
        var slot = PartRack.Point(design, content.Cargo, stowed.Rack, stowed.Size, stowed.At);
        var off = (InHull(rig, last.Position) - slot).Length();
        var most = content.Cargo.Tractor.ToleranceMetres + content.Cargo.Tractor.FinalSpeed * HullSim.Dt + 0.01f;
        output.WriteLine($"stowed {off:0.000} m from its slot (at most {most:0.000} m)");
        Assert.True(off <= most, $"stowed {off:0.000} m from its slot");

        // Turned as the rack is, which is not as the hull is.
        var turn = rig.State.Orientation * PartRack.Turn(design, rack);
        Assert.True(MathF.Abs(Quaternion.Dot(last.Orientation, turn)) > 0.999f, "stowed turned as its rack is");
        Assert.True(MathF.Abs(Quaternion.Dot(turn, rig.State.Orientation)) < 0.9f);

        // And out again: it leaves through the side, turned as the rack, pushed the way the opening faces, and takes
        // the hull's spin as its own frame sees it.
        rig.State.AngularVelocity = new Vector3(0.1f, 0.2f, 0.3f);
        var state = rig.State;
        var back = CargoEjection.Make(content.Cargo, design, stowed, state, default, 0, 0, false);
        var out1 = InHull(rig, back.Position);
        Assert.True(Vector3.Dot(out1 - slot, open) > 0.5f, "it leaves through the opening");
        Assert.True(((out1 - slot) - open * Vector3.Dot(out1 - slot, open)).Length() < 1e-3f, "in line with its slot");
        Assert.True(MathF.Abs(Quaternion.Dot(back.Orientation, turn)) > 0.9999f, "turned as its rack is");
        var spin = Vector3.Transform(state.AngularVelocity, Quaternion.Conjugate(PartRack.Turn(design, rack)));
        Assert.True((back.AngularVelocity - spin).Length() < 1e-5f, $"spin {back.AngularVelocity}, the hull's in its frame {spin}");
        var kick = Vector3.Transform(back.Velocity - state.Velocity, Quaternion.Conjugate(state.Orientation));
        Assert.True(Vector3.Dot(kick, open) > 0, "pushed out of the opening");
        Assert.True(CargoEjection.MayLeave(content.Cargo, design, default, stowed));
    }

    [Fact]
    public void ABodyAtRestInsideItsSlotsCellIsHomeByTheRacksAxesNotTheHulls()
    {
        using var files = new ContentCopy();
        var content = SideLoader(files);
        using var rig = new PartShipRig(1, PartShipRig.OpenSpace, content);
        var design = rig.Design;
        var rack = Rack(design);
        rig.Step(60);
        Assert.True(rig.State.Velocity.Length() < 1e-3f && rig.State.AngularVelocity.Length() < 1e-3f);

        // The two-unit container is a metre long across the rack and half a metre the other ways. Rolled with the
        // rack, its long side lies along the hull's height.
        var held = new HoldContainer(rack, 1, 0, 100, content.Cargo.Sizes[1].Hull, default);
        Assert.True(TractorPath.TryGuide(content.Cargo, design, rig.Hulls.Blocks(rig.Slot), 0, rack, 1, default, new byte[1024], out var guide));
        Assert.Equal(new Vector3(0.5f, 0.25f, 0.25f), guide.Half);
        var turn = PartRack.Turn(design, rack);
        var id = rig.Hulls.HandleAt(rig.Slot).Packed;

        void Put(Vector3 inRack)
        {
            ref var body = ref Loose(rig.Server).At(0);
            var at = guide.Slot + Vector3.Transform(inRack, turn);
            body.Position = rig.State.Position + Vector3.Transform(at, rig.State.Orientation);
            body.Velocity = rig.State.Velocity;
            body.Orientation = rig.State.Orientation * turn;
            body.TractorHull = id;
            body.TractorMount = 0;
            body.TractorRack = rack;
            body.TractorStage = 1;
            body.PickupReadyTick = 0;
        }

        var free = CargoEjection.Make(content.Cargo, design, held, rig.State, default, 0, 0, false);
        Assert.True(Loose(rig.Server).Add(content, free, out _));

        // 0.4 m off along the rack's height: outside the cell, so it glides on.
        Put(new Vector3(0, 0.4f, 0));
        rig.Step();
        Assert.Equal(0, rig.Hulls.BlockStates.Cargo(rig.Info.BlockState).Length);
        Assert.True(Loose(rig.Server).Items[0].TractorPowered);

        // 0.4 m off along the rack's width, which is the hull's height: inside the cell and at rest, so it is home.
        Put(new Vector3(0.4f, 0, 0));
        rig.Step();
        Assert.Equal(1, rig.Hulls.BlockStates.Cargo(rig.Info.BlockState).Length);
        Assert.True(Loose(rig.Server).Items.IsEmpty);
    }

    [Fact]
    public void TheDebugContainerGoesIntoAPartRackThroughItsEditAndIntoNothingElse()
    {
        // The request a private local game's capture uses: it names a part, and only a rack takes it. A part ship
        // with no rack still answers PartShip (PartShipBuildTests).
        using var yard = new PartYard(edit: files => files.Replace("ships/fleet.json", "\"file\": \"skiff\"", "\"file\": \"freighter\""));
        var rig = yard.Rig;
        yard.Step(90);
        var view = yard.Open(0);
        var design = yard.DesignOf(yard.Own(0));
        var rack = Rack(design);
        var mass = rig.Hulls.Flight(rig.Slot).Mass;
        var asks = new (int Part, int Size, EditorReason Answer, int Held)[]
        {
            (rack, 2, EditorReason.None, 1),
            (0, 2, EditorReason.CargoFull, 1),
            (design.Mounts[0].Parent, 2, EditorReason.CargoFull, 1),
            (rack, 0, EditorReason.None, 2),
            (design.BlockCount, 2, EditorReason.CargoFull, 2),
            (ushort.MaxValue, 2, EditorReason.CargoFull, 2),
        };
        foreach (var (part, size, answer, held) in asks)
        {
            yard.Step(20);
            rig.Clients[0].Input.AddContainer(view.Token, part, size, 0);
            Assert.True(yard.Until(() => !yard.Editor(0).Pending), $"part {part}, size {size}: {yard.Editor(0)}");
            yard.Step(5);
            Assert.Equal((EditorPhase.Open, answer), (yard.Editor(0).Phase, yard.Editor(0).Reason));
            Assert.Equal(held, rig.Hulls.BlockStates.Cargo(rig.Info.BlockState).Length);
            Assert.Null(rig.Server.Fault);
        }

        Assert.All(rig.Hulls.BlockStates.Cargo(rig.Info.BlockState).ToArray(), c => Assert.Equal(rack, c.Rack));
        Assert.True(rig.Hulls.Flight(rig.Slot).Mass > mass, "the ship weighs what it was given");
    }

    [Fact]
    public void AWreckThatKeptItsLoadIsSavedWithItAndFliesOnAsOneThatWasNeverSaved()
    {
        // The branch a rack hangs on leaves with the rack's containers aboard, and a wreck's figures are worked out
        // from its load as a ship's are. A save that dropped the load, or a load that weighed it another way, would
        // part the loaded world from the one that was never saved: the wreck tumbles, so its mass centre shows.
        var folder = SaveRig.NewWorld(Content);
        using var first = new SaveRig(folder, Content, config: new ServerConfig { FirstShip = FirstShipChoice.Example });
        first.Join();
        first.Tick(20);
        var slot = PartShipSaveTests.Flown(first);
        var design = first.Field.Designs[first.Hulls.Info(slot).Design];
        var rack = Rack(design);
        var scratch = new byte[1024];
        for (var n = 0; n < 4; n++)
            Assert.True(first.Hulls.BlockStates.TryAddCargo(first.Hulls.Info(slot).BlockState, Content, Heavy(design), scratch));
        first.Field.Refit(slot);
        first.Hulls.State(slot).AngularVelocity = new Vector3(0.4f, -0.7f, 0.25f);
        first.Hulls.State(slot).Velocity = new Vector3(3, -2, 11);
        first.Tick(5);
        var held = first.Hulls.BlockStates.Cargo(first.Hulls.Info(slot).BlockState).ToArray();
        Assert.Equal(4, held.Length);
        Assert.True(first.Hulls.BlockStates.Hit(first.Hulls.Info(slot).BlockState, design.Parts!.Parts[rack].Parent, float.MaxValue));
        first.Tick(30);

        static int Wreck(SaveRig rig)
        {
            var found = -1;
            for (var i = 0; i < rig.Hulls.Slots; i++)
                if (rig.Hulls.IsAliveAt(i) && rig.Hulls.Info(i).Wreck && !rig.Hulls.BlockStates.Cargo(rig.Hulls.Info(i).BlockState).IsEmpty)
                {
                    Assert.Equal(-1, found);
                    found = i;
                }
            Assert.True(found >= 0, "no wreck holds the load");
            return found;
        }

        var wreck = Wreck(first);
        Assert.Equal(held, first.Hulls.BlockStates.Cargo(first.Hulls.Info(wreck).BlockState).ToArray());
        Assert.Empty(Loose(first.Server).Items.ToArray());
        first.Autosave(wait: false);
        first.WaitIdle();
        using var next = new SaveRig(new MemoryWorld { Bytes = folder.Bytes!.ToArray(), Generation = 1 }, Content, config: new ServerConfig { FirstShip = FirstShipChoice.Example });
        var loaded = Wreck(next);
        Assert.Equal(held, next.Hulls.BlockStates.Cargo(next.Hulls.Info(loaded).BlockState).ToArray());
        Assert.True(next.Hulls.Flight(loaded).Wreck);
        output.WriteLine($"WRECK mass first {first.Hulls.Flight(wreck).Mass} loaded {next.Hulls.Flight(loaded).Mass}, ship {first.Hulls.Flight(slot).Mass}");
        Assert.Equal(first.Hulls.Flight(wreck).Mass, next.Hulls.Flight(loaded).Mass);
        next.Join();
        while (first.WorldTick < next.WorldTick) first.Tick();
        while (next.WorldTick < first.WorldTick) next.Tick();
        for (var n = 0; n < 400; n++)
        {
            Assert.True(PartShipSaveTests.Print.Of(first, wreck) == PartShipSaveTests.Print.Of(next, loaded),
                $"{n} ticks after the load:\n{PartShipSaveTests.Print.Of(first, wreck)}\n{PartShipSaveTests.Print.Of(next, loaded)}");
            first.Tick();
            next.Tick();
        }

        Assert.True(first.Hulls.State(wreck).AngularVelocity.Length() > 0.05f, "the wreck stopped turning, so its mass centre was not asked");
        Assert.Equal(held, next.Hulls.BlockStates.Cargo(next.Hulls.Info(loaded).BlockState).ToArray());
    }

    [Fact]
    public void ALongShipOfBeamsAndFullRacksLooksAtEveryRackWithoutMemoryAndPrintsItsCost()
    {
        // A tree may be 32 parts deep, so a line of fuselage and rack has fifteen of each. Every fuselage carries a
        // beam on its roof and one on each flank; every rack has one eight-unit container in it, so that none has
        // room for another. Each beam that sees a loose one asks every rack in its range and takes nothing: the
        // most work a legal ship of the shipped catalogue gives the tractor plan for no result.
        const int Segments = 15;
        var parts = new List<PartInstance> { new("cockpit", "S") };
        for (var n = 0; n < Segments; n++)
        {
            // Behind the cockpit, then behind the rack before it.
            var fuselage = parts.Count;
            parts.Add(new("fuselage", "S", 2, fuselage - 1, new("tail", "nose")));
            parts.Add(new("tractorBeam", "S", 0, fuselage, new("roof", "base")));
            parts.Add(new("tractorBeam", "S", 0, fuselage, new("portFore", "base")));
            parts.Add(new("tractorBeam", "S", 0, fuselage, new("starboardFore", "base")));
            parts.Add(new("cargoRack", "S", 2, fuselage, new("tail", "nose")));
        }

        Assert.True(PartRules.TryCreate(Content.Parts, parts.ToArray(), preorder: false, out var tree, out _, out var error), error);
        var design = HullDesign.OfParts("Comb", HullClass.Ship, Vector3.One, tree!, Content.Rules, Content.ShipRules.Limits);
        Assert.Equal(3 * Segments, design.Mounts.Length);
        using var hulls = new HullStore();
        var hull = hulls.Create(1, 0, design, Double3.Zero);
        var field = new HullField(hulls, [design]);
        var scratch = new byte[1024];
        var (racks, low, high) = (0, float.MaxValue, float.MinValue);
        for (var i = 0; i < design.BlockCount; i++)
        {
            low = MathF.Min(low, design.BlockOffsets[i].Z);
            high = MathF.Max(high, design.BlockOffsets[i].Z);
            if (design.Types[i].Cargo <= 0) continue;
            racks++;
            Assert.True(hulls.BlockStates.TryAddCargo(hulls.Info(hull.Index).BlockState, Content, new HoldContainer(i, 3, -1, 0, Content.Cargo.Sizes[3].Hull, default), scratch));
        }

        Assert.Equal(Segments, racks);
        var bodies = new FreeContainers();
        for (var n = 0; n < 12; n++)
            Assert.True(bodies.Add(Content, new FreeContainer
            {
                Position = new Double3(0, 12, low + (high - low) * (n + 0.5f) / 12),
                Orientation = Quaternion.Identity,
                Size = 3,
                Resource = -1,
                Hull = Content.Cargo.Sizes[3].Hull,
            }, out _));

        var tractor = new TractorSimulation();
        for (var tick = 0; tick < 120; tick++) tractor.Plan(bodies, Content, field, scratch, tick);
        var probe = new AllocationProbe();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var ticks = 0;
        var most = 0.0;
        for (var n = 0; n < 240; n++)
            while (probe.Measuring())
            {
                var from = System.Diagnostics.Stopwatch.GetTimestamp();
                tractor.Plan(bodies, Content, field, scratch, 120 + ticks++);
                most = Math.Max(most, System.Diagnostics.Stopwatch.GetElapsedTime(from).TotalMilliseconds);
            }

        output.WriteLine($"COMB {design.BlockCount} parts, {design.Mounts.Length} beams, {racks} full racks, {high - low:0} m long, 12 loose containers: " +
            $"{watch.Elapsed.TotalMilliseconds / ticks:0.000} ms a plan, {most:0.000} ms at most, over {ticks} plans");
        Assert.Equal(0, probe.Bytes);
        Assert.All(bodies.Items.ToArray(), body => Assert.Equal(0u, body.TractorHull));
        Assert.Equal(0, hulls.Info(hull.Index).TractorDemand);
    }
}
