using System.Numerics;
using Prospect.Engine.IO;
using Prospect.Game.Client;
using Prospect.Game.Protocol;
using Prospect.Game.Server;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

public sealed class PartCargoTests(ITestOutputHelper output)
{
    private static readonly GameContent Content = GameContent.Load(AppPaths.Content(), cargoShip: true);
    private static int Rack(HullDesign design) => PartShipSaveTests.PartOf(design, "cargoRack");
    private static FreeContainers Loose(ServerHost server) => MiningFixtures.Field<FreeContainers>(server, "_containers");
    private static HoldContainer Load(HullDesign design) => new(Rack(design), 2, 0, 200, Content.Cargo.Sizes[2].Hull, default);
    private static void Stow(HullStore hulls, HullField field, int slot)
    {
        var design = field.Designs[hulls.Info(slot).Design];
        Assert.True(hulls.BlockStates.TryAddCargo(hulls.Info(slot).BlockState, Content, Load(design), new byte[1024]));
        field.Refit(slot);
    }

    [Fact]
    public void OwnerReleasesObserverSeesAndBeamStowsWithoutTickAllocation()
    {
        using var rig = new PartShipRig(2, PartShipRig.OpenSpace, Content);
        var rack = Rack(rig.Design);
        Assert.True(TractorReach.PartOpening(rig.Design, default, 0, rack));
        rig.Clients[0].Input.Submit(new PlayerControls { ToggleDampeners = true });
        rig.Step(4);
        rig.Clients[0].Input.Submit(default);
        rig.Step(60);
        rig.State.Velocity = new Vector3(0, 0, -7);
        var dry = rig.Hulls.Flight(rig.Slot);
        Stow(rig.Hulls, rig.Field, rig.Slot);
        rig.Step(60);
        Assert.Equal(dry.Mass + .2f, rig.Hulls.Flight(rig.Slot).Mass, 4);
        Assert.NotEqual(dry.CenterOfMass, rig.Hulls.Flight(rig.Slot).CenterOfMass);
        Assert.Equal(54, rig.View().Stats.CargoHold);
        Assert.Equal(1, rig.View().Cargo.Length);
        Assert.Empty(rig.Seen(rig.Own, 1)!.Value.Cargo.ToArray());
        rig.Clients[0].Input.JettisonCargo(rig.Own, rack, 0, rig.Snap().OwnCargoTick, JettisonMode.Abandon);
        rig.Step(40);
        Assert.Equal(1, rig.Snap(1).FreeContainerCount);
        Assert.Equal(0, rig.View().Cargo.Length);
        Assert.Equal(dry.Mass, rig.Hulls.Flight(rig.Slot).Mass);
        rig.Reset();
        // The published meter blends samples. Compare the power billed by the actual predicted step.
        var predicted = rig.Near;
        var probe = new AllocationProbe();
        var powered = false;
        for (var n = 0; n < 1250; n++)
        {
            while (probe.Measuring()) rig.Step();
            var snapshot = rig.Snap(1);
            if (snapshot.FreeContainerCount > 0 && snapshot.FreeContainers[0].TractorPowered
                && rig.Info.Power.Tractor > 0 && predicted.Info(0).Power.Tractor == rig.Info.Power.Tractor)
                powered = true;
        }
        output.WriteLine(rig.Figures);
        Assert.True(powered);
        Assert.True(rig.State.Velocity.Length() > 5);
        Assert.Equal(1, rig.View().Cargo.Length);
        Assert.Equal(0, rig.Snap(1).FreeContainerCount);
        Assert.Equal(dry.Mass + .2f, rig.View().Stats.Mass, 4);
        rig.AssertNeverCorrected("pull and stow");
        Assert.Equal(0, probe.Bytes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DestroyedRackEjectsButDetachedRackKeepsItsLoad(bool destroyed)
    {
        using var rig = new PartShipRig(content: Content);
        Stow(rig.Hulls, rig.Field, rig.Slot);
        var rack = Rack(rig.Design);
        var hit = destroyed ? rack : rig.Design.Parts!.Parts[rack].Parent;
        Assert.True(rig.Hulls.BlockStates.Hit(rig.Info.BlockState, hit, float.MaxValue));
        WreckageTests.Tick(rig.Server)();
        Assert.Equal(0, rig.Hulls.BlockStates.Cargo(rig.Info.BlockState).Length);
        Assert.Equal(destroyed ? 1 : 0, Loose(rig.Server).Items.Length);
        var found = 0;
        for (var i = 0; i < rig.Hulls.Slots; i++)
            if (rig.Hulls.IsAliveAt(i) && rig.Hulls.Info(i).Wreck)
                foreach (var c in rig.Hulls.BlockStates.Cargo(rig.Hulls.Info(i).BlockState))
                {
                    Assert.Equal(Load(rig.Design), c);
                    found++;
                }
        Assert.Equal(destroyed ? 0 : 1, found);
    }

    [Fact]
    public void AnEditCannotDiscardTheHoldAndRepairKeepsIt()
    {
        using var yard = new PartYard(edit: files => files.Replace("ships/fleet.json", "\"file\": \"skiff\"", "\"file\": \"freighter\""));
        var rig = yard.Rig;
        Stow(rig.Hulls, rig.Field, rig.Slot);
        Assert.True(rig.Hulls.BlockStates.Hit(rig.Info.BlockState, PartShipSaveTests.PartOf(rig.Design, "thruster"), float.MaxValue));
        yard.Step(90);
        var edit = yard.Open(0);
        rig.Clients[0].Input.RepairEdit(edit.Token);
        Assert.True(yard.Until(() => yard.Editor(0).Phase == EditorPhase.Applied), yard.Editor(0).ToString());
        Assert.True(yard.Until(() => yard.Own(0) != rig.Own && rig.View().Cargo.Length == 1));
        yard.Step(80);
        yard.Open(0);
        var design = yard.DesignOf(yard.Own(0));
        var parts = design.Parts!.Parts.ToArray();
        Assert.Equal(EditorReason.CargoFull, yard.Commit(0, PartYard.Bytes(yard.Tree(parts[0]), design)).Reason);
        var rack = Rack(design);
        parts[rack] = parts[rack] with { Steps = 5 };
        var changed = yard.Apply(0, yard.Tree(parts), design);
        Assert.Equal(Load(design), Assert.Single(rig.Hulls.BlockStates.Cargo(rig.Hulls.Info(PartYard.Index(changed)).BlockState).ToArray()));
    }

    [Fact]
    public void AFullRackRejectsAnotherShellAndABeamBehindTheOpeningCannotReachIt()
    {
        using var rig = new PartShipRig(content: Content);
        var rack = Rack(rig.Design);
        var shell = new HoldContainer(rack, 0, -1, 0, 1, default);
        var scratch = new byte[1024];
        for (var i = 0; i < 54; i++) Assert.True(rig.Hulls.BlockStates.TryAddCargo(rig.Info.BlockState, Content, shell, scratch));
        Assert.False(rig.Hulls.BlockStates.TryAddCargo(rig.Info.BlockState, Content, shell, scratch));
        var parts = rig.Design.Parts!.Parts.ToArray();
        parts[rack] = parts[rack] with { Join = parts[rack].Join with { Angles = new PartAngles(0, 0, 180) } };
        Assert.True(PartRules.TryCreate(Content.Parts, parts, preorder: false, out var tree, out _, out var error), error);
        var turned = HullDesign.OfParts("Turned", HullClass.Ship, Vector3.One, tree!, Content.Rules, Content.ShipRules.Limits);
        Assert.False(TractorReach.PartOpening(turned, default, 0, rack));
        var free = CargoEjection.Make(Content.Cargo, turned, shell, rig.State, default, 1, 0, false);
        Assert.True(free.Velocity.Y < 0);
    }

    [Fact]
    public void LimitsApplyToMountsAndToContainersAcrossTheShip()
    {
        Assert.Equal(PartRefusal.TooManyTractors, PartAdmission.Check(Content.PartShip!.Tree, out _, Content.ShipRules.Limits with { MaxMounts = 0 }));
        PartInstance[] parts = [
            new("cockpit", "S"),
            new("adapter", "S", 0, 0, new("tail", "nose")),
            new("cargoRack", "M", 6, 1, new("tail", "nose"))
        ];
        Assert.True(PartRules.TryCreate(Content.Parts, parts, preorder: false, out var tree, out _, out var error), error);
        var design = HullDesign.OfParts("Large", HullClass.Ship, Vector3.One, tree!, Content.Rules, Content.ShipRules.Limits);
        using var store = new BlockStateStore();
        var handle = store.Create(design, true);
        var shell = new HoldContainer(2, 0, -1, 0, 1, default);
        Assert.Equal(300, design.Types[2].Cargo);
        var scratch = new byte[300];
        for (var i = 0; i < 255; i++) Assert.True(store.TryAddCargo(handle, Content, shell, scratch));
        Assert.False(store.TryAddCargo(handle, Content, shell, scratch));
        Assert.Equal(255, store.Cargo(handle).Length);
    }

    [Fact]
    public void ObliqueSolidBlocksSightAndReleaseOnlyWhileAlive()
    {
        using var rig = new PartShipRig(content: Content);
        var design = rig.Design;
        var held = Load(design);
        var exit = PartRack.Point(design, Content.Cargo, held.Rack, held.Size, held.At, .05f);
        var start = design.MountOffsets[0];
        var boxes = design.Collision.Boxes;
        var obstruction = Array.FindIndex(boxes, b => b.Owner == 0);
        boxes[obstruction] = boxes[obstruction] with
        {
            Center = exit,
            Half = new Vector3(.3f),
            Orientation = Quaternion.CreateFromYawPitchRoll(.4f, .2f, .8f)
        };
        Assert.False(CargoEjection.MayLeave(Content.Cargo, design, default, held));
        Assert.False(TractorReach.Clear(design, default, start, exit));
        var live = rig.Hulls.Blocks(rig.Slot).ToArray();
        BlockSet.Remove(live, 0);
        Assert.True(CargoEjection.MayLeave(Content.Cargo, design, live, held));
        Assert.True(TractorReach.Clear(design, live, start, exit, emitter: design.Mounts[0].Parent));
    }

    [Fact]
    public void EmptyBatteryCannotPayForAPull()
    {
        using var rig = new PartShipRig(content: Content);
        var free = CargoEjection.Make(Content.Cargo, rig.Design, Load(rig.Design), rig.State, default, 0, 0, false);
        free.PickupReadyTick = 0;
        Assert.True(Loose(rig.Server).Add(Content, free, out _));
        rig.Hulls.BlockStates.Lose(rig.Info.BlockState, PartShipSaveTests.PartOf(rig.Design, "reactor"));
        rig.State.Energy = 0;
        rig.Step(3);
        Assert.True(rig.Info.TractorDemand > 0);
        Assert.Equal(0, rig.Info.Power.Tractor);
        Assert.False(Loose(rig.Server).Items[0].TractorPowered);
    }

    [Fact]
    public void SaveKeepsPayloadAndLooseMotionAndRestartsThePull()
    {
        var folder = SaveRig.NewWorld(Content);
        using var first = new SaveRig(folder, Content, config: new ServerConfig { FirstShip = FirstShipChoice.Example });
        first.Join();
        first.Tick(20);
        var slot = PartShipSaveTests.Flown(first);
        var design = first.Field.Designs[first.Hulls.Info(slot).Design];
        Stow(first.Hulls, first.Field, slot);
        var free = CargoEjection.Make(Content.Cargo, design, Load(design), first.Hulls.State(slot), default, 0, 0, false);
        free.Position += new Double3(0, 9, 0);
        free.PickupReadyTick = 0;
        Assert.True(Loose(first.Server).Add(Content, free, out _));
        first.Tick(10);
        Assert.True(Loose(first.Server).Items[0].TractorPowered);
        first.Autosave(wait: false);
        first.WaitIdle();
        using var next = new SaveRig(new MemoryWorld { Bytes = folder.Bytes!.ToArray(), Generation = 1 }, Content, config: new ServerConfig { FirstShip = FirstShipChoice.Example });
        Assert.Equal(0u, Loose(next.Server).Items[0].TractorHull);
        Assert.Equal(Load(design), Assert.Single(next.Hulls.BlockStates.Cargo(next.Hulls.Info(0).BlockState).ToArray()));
        next.Join();
        while (first.WorldTick < next.WorldTick) first.Tick();
        while (next.WorldTick < first.WorldTick) next.Tick();
        for (var n = 0; n < 600; n++)
        {
            Assert.Equal(first.WorldTick, next.WorldTick);
            Assert.Equal(PartShipSaveTests.Print.Of(first, slot), PartShipSaveTests.Print.Of(next, 0));
            Assert.Equal(first.Hulls.Flight(slot).Mass, next.Hulls.Flight(0).Mass);
            Assert.Equal(Loose(first.Server).Items.Length, Loose(next.Server).Items.Length);
            if (!Loose(first.Server).Items.IsEmpty)
            {
                Assert.Equal(Loose(first.Server).Items[0].Position, Loose(next.Server).Items[0].Position);
                Assert.Equal(Loose(first.Server).Items[0].Velocity, Loose(next.Server).Items[0].Velocity);
            }
            first.Tick();
            next.Tick();
        }
        Assert.Equal(2, next.Hulls.BlockStates.Cargo(next.Hulls.Info(0).BlockState).Length);
    }
}
