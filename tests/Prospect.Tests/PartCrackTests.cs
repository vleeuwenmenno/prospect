using System.Numerics;
using Prospect.Game.Client;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// Cracked parts (docs/roadmap/ships-rework.md, "P12b as built"): when a part is cracked, what it then gives, what a
/// cracked tank loses, and that server, client and save agree on all of it to the bit.
/// </summary>
public sealed class PartCrackTests(ITestOutputHelper output)
{
    private static readonly GameContent Content = PartShipRig.Shipped;
    private static readonly HullDesign Skiff = TestShips.Example(Content, "skiff");
    private const float Dt = 1f / 60f;

    private static int PartOf(HullDesign design, string role) => PartShipSaveTests.PartOf(design, role);

    /// <summary>Takes a part down to a share of its intact hit points, as a hit would.</summary>
    private static void Leave(HullStore hulls, int slot, int part, float share)
    {
        var state = hulls.Info(slot).BlockState;
        var points = hulls.BlockStates.Design(state).IntactHitPoints[part];
        Assert.False(hulls.BlockStates.Hit(state, part, hulls.BlockHp(slot)[part] - points * share));
        hulls.State(slot).Hull = (float)hulls.BlockStates.HitTotal(state);
    }

    private static int[] Cracked(HullStore hulls, int slot)
    {
        var parts = new List<int>();
        foreach (var part in BlockSet.Each(hulls.BlockStates.Cracked(hulls.Info(slot).BlockState))) parts.Add(part);
        return [.. parts];
    }

    /// <summary>The cracked set is what the rule says of the hit points, whichever way they came to be.</summary>
    [Fact]
    public void APartIsCrackedWhileItHasLessThanHalfItsPointsAndNoLongerOnceItIsGone()
    {
        using var hulls = new HullStore(3);
        var states = hulls.BlockStates;
        var slot = hulls.Create(1, 0, Skiff, default).Index;
        var state = hulls.Info(slot).BlockState;
        Assert.Empty(Cracked(hulls, slot));
        Assert.Equal(0.5f, Content.Rules.CrackedBelow);

        // At the mark it holds, a point under it does not; nothing left is lost and not cracked.
        var full = Skiff.IntactHitPoints[4];
        states.SetHitPoints(state, 4, full * 0.5f);
        Assert.Empty(Cracked(hulls, slot));
        states.SetHitPoints(state, 4, MathF.BitDecrement(full * 0.5f));
        Assert.Equal([4], Cracked(hulls, slot));
        states.SetHitPoints(state, 4, full);
        Assert.Empty(Cracked(hulls, slot));
        Leave(hulls, slot, 4, 0.1f);
        Assert.True(states.Hit(state, 4, full));
        Assert.Empty(Cracked(hulls, slot));

        // Any blows at all, against the rule asked of every part.
        var random = new Random(3);
        for (var n = 0; n < 300; n++)
        {
            var part = random.Next(Skiff.BlockCount);
            if (BlockSet.Has(hulls.Blocks(slot), part)) states.Hit(state, part, Skiff.IntactHitPoints[part] * random.NextSingle() * 0.3f);
            var expected = Enumerable.Range(0, Skiff.BlockCount).Where(i => hulls.BlockHp(slot)[i] > 0 && hulls.BlockHp(slot)[i] < Skiff.IntactHitPoints[i] * 0.5f);
            Assert.Equal(expected, Cracked(hulls, slot));
            if (n % 50 == 0)
            {
                var copy = hulls.Create(2, 0, Skiff, default).Index;
                states.CopyFrom(hulls.Info(copy).BlockState, states, state);
                Assert.Equal(Cracked(hulls, slot), Cracked(hulls, copy));
                hulls.Destroy(hulls.HandleAt(copy));
            }
        }

        // The next hull in the same memory starts whole.
        hulls.Destroy(hulls.HandleAt(slot));
        Assert.Empty(Cracked(hulls, hulls.Create(3, 0, Skiff, default).Index));
    }

    /// <summary>One rule: a cracked part gives 60 % and takes what it always took.</summary>
    [Fact]
    public void ACrackedPartGivesAShareAndTakesWhatItTook()
    {
        using var hulls = new HullStore(1);
        var field = new HullField(hulls, [Skiff]);
        var slot = hulls.Create(1, 0, Skiff, default).Index;
        var share = Content.Rules.CrackedOutput;
        FlightParams With(params string[] roles)
        {
            hulls.Clear();
            slot = hulls.Create(1, 0, Skiff, default).Index;
            foreach (var role in roles)
                for (var part = 0; part < Skiff.BlockCount; part++)
                    if (Skiff.Parts.Resolved[part].Definition.Role == role) Leave(hulls, slot, part, 0.4f);
            field.ReadPartFigures(slot);
            return hulls.Flight(slot);
        }

        var whole = With();
        var engine = With("engine", "thruster");
        for (var facing = 0; facing < Facings.Count; facing++)
            Assert.Equal(whole.Push((BlockFacing)facing) * share, engine.Push((BlockFacing)facing), whole.Push((BlockFacing)facing) * 1e-5);
        Assert.Equal(whole.Burn, engine.Burn);
        Assert.Equal((whole.IdlePower, whole.Mass), (engine.IdlePower, engine.Mass));

        // The rated speed follows the push a ship has, as it does when it loses a jet.
        Assert.Equal(whole.MaxSpeed * MathF.Sqrt(share), engine.MaxSpeed, 0.01f);
        var reactor = With("reactor");
        Assert.Equal((whole.PowerGenerated * share, whole.EnergyStorage), (reactor.PowerGenerated, reactor.EnergyStorage));
        var battery = With("battery");
        Assert.InRange(battery.EnergyStorage, whole.EnergyStorage * share, whole.EnergyStorage * 0.999f);
        Assert.Equal(whole.PowerGenerated, battery.PowerGenerated);
        var gyro = With("gyro");
        Assert.True(gyro.TurnAcceleration.Y < whole.TurnAcceleration.Y);
        var shield = With("shield");
        Assert.Equal((whole.ShieldCapacity, whole.ShieldPower), (shield.ShieldCapacity, shield.ShieldPower));
        Assert.Equal(whole.ShieldRecharge * share, shield.ShieldRecharge, 1e-3);
        var drive = With("ftl");
        Assert.Equal((whole.FtlMaxDistance, whole.FtlEnergy), (drive.FtlMaxDistance, drive.FtlEnergy));
        Assert.Equal(whole.FtlPower * share, drive.FtlPower, whole.FtlPower * 1e-5);

        // What only holds or carries does it as before.
        foreach (var role in new[] { "fuselage", "serviceBay", "tank", "tailCap" }) Assert.Equal(whole, With(role));
    }

    /// <summary>The step flies by the same share as the figures: less push for the same fuel, nose on and beside it.</summary>
    [Fact]
    public void ACrackedEngineBurnsTheSameForLessPush()
    {
        (float Speed, double Burnt) Fly(bool cracked)
        {
            using var hulls = new HullStore(1);
            var field = new HullField(hulls, [Skiff]);
            var slot = hulls.Create(1, 0, Skiff, default).Index;
            for (var part = 0; cracked && part < Skiff.BlockCount; part++)
                if (Skiff.Parts.Resolved[part].Definition.Jet) Leave(hulls, slot, part, 0.4f);
            var before = TankHarness.Levels(hulls, slot).Sum();
            for (var tick = 0; tick < 120; tick++)
            {
                field.BeginRound();
                field.Step(slot, new FlightInput { Forward = 127 }, tick: tick);
            }

            return (hulls.State(slot).Velocity.Length(), before - TankHarness.Levels(hulls, slot).Sum());
        }

        var (whole, crackedRun) = (Fly(false), Fly(true));
        output.WriteLine($"two seconds of full thrust: {whole.Speed:0.0} m/s for {whole.Burnt:0.0} kg whole, {crackedRun.Speed:0.0} m/s for {crackedRun.Burnt:0.0} kg cracked");
        Assert.Equal(whole.Speed * Content.Rules.CrackedOutput, crackedRun.Speed, whole.Speed * 0.03);
        Assert.Equal(whole.Burnt, crackedRun.Burnt, whole.Burnt * 0.05);
    }

    /// <summary>
    /// What left the tanks is what the step says was burnt and leaked, to the last gram; a full cracked tank is empty
    /// after its ten minutes and no sooner, and the leak pushes the ship nowhere.
    /// </summary>
    [Fact]
    public void ACrackedTankLosesItsFuelInTenMinutesAndEveryKilogramIsInTheBooks()
    {
        using var hulls = new HullStore(1);
        var field = new HullField(hulls, [Skiff]);
        var slot = hulls.Create(1, 0, Skiff, default).Index;
        var tank = Skiff.Tanks[0];
        Leave(hulls, slot, tank.Block, 0.49f);

        double Held() => TankHarness.Levels(hulls, slot).Sum();
        void Step(in FlightInput input)
        {
            var before = Held();
            field.BeginRound();
            field.Step(slot, input);
            var fuel = hulls.Info(slot).Fuel;
            var gone = (fuel.Burn[tank.Kind] + fuel.Leak[tank.Kind]) * (double)Dt;
            Assert.Equal(before - Held(), gone, 1e-4);
            Assert.Equal((float)Held(), fuel.Amount[tank.Kind], 1e-2);
            Assert.Equal((float)Held(), hulls.State(slot).Fuel[tank.Kind], 1e-2);
        }

        Step(new FlightInput { Forward = 127, Yaw = 60, Dampeners = true });
        Assert.True(hulls.Info(slot).Fuel.Burn[tank.Kind] > 0);
        Assert.Equal(tank.Capacity / Content.Rules.CrackedTankSeconds, hulls.Info(slot).Fuel.Leak[tank.Kind], 1e-3);

        TankHarness.Fill(hulls, slot, 1);
        (hulls.State(slot).Velocity, hulls.State(slot).AngularVelocity) = (default, default);
        var ticks = 0;
        for (; Held() > 0 && ticks < 40_000; ticks++) Step(default);
        output.WriteLine($"{tank.Capacity:0} kg gone after {ticks / 3600.0:0.000} minutes");
        Assert.InRange(ticks, Content.Rules.CrackedTankSeconds * 60 - 2, Content.Rules.CrackedTankSeconds * 60 + 2);
        Assert.True(hulls.State(slot).Velocity.Length() < 1e-4f, $"the leak pushed the ship to {hulls.State(slot).Velocity}");
        Step(default);
        Assert.Equal(0, hulls.Info(slot).Fuel.Leak[tank.Kind]);
    }

    /// <summary>A wreck is inert, its cracked tanks among it; a tank that is whole or gone loses nothing.</summary>
    [Fact]
    public void AWrecksTanksDoNotLeak()
    {
        using var hulls = new HullStore(2);
        var field = new HullField(hulls, [Skiff]);
        var ship = hulls.Create(1, 0, Skiff, default).Index;
        var wreck = hulls.Create(0, 0, Skiff, new Double3(0, 500, 0)).Index;
        hulls.Info(wreck).Wreck = true;
        Leave(hulls, wreck, Skiff.Tanks[0].Block, 0.3f);
        var full = TankHarness.Levels(hulls, wreck);
        for (var tick = 0; tick < 120; tick++)
        {
            field.BeginRound();
            field.Step(ship, default, tick: tick);
            field.Step(wreck, default, tick: tick);
        }

        Assert.Equal(full, TankHarness.Levels(hulls, wreck));
        Assert.Equal(full, TankHarness.Levels(hulls, ship));
    }

    /// <summary>A joint holds less where either of the parts it joins is cracked, once and not twice where both are.</summary>
    [Fact]
    public void AJointBesideACrackedPartHoldsLess()
    {
        var alive = Skiff.FullSet.ToArray();
        var scratch = new JointScratch(Skiff.BlockCount);
        var tanks = Skiff.Tanks.ToArray().Select(tank => (double)tank.Capacity).ToArray();
        VisualContact[] contacts = [new VisualContact { Block = 0, Point = Skiff.BlockOffsets[0] }];
        double[] Loads(params int[] parts)
        {
            var cracked = new ulong[alive.Length];
            foreach (var part in parts) BlockSet.Add(cracked, part);
            Skiff.PartSums.Factors(alive, tanks, default, default, scratch.Factor);
            Skiff.Joints.Load(alive, new ulong[alive.Length], contacts, new Double3(1000, 0, 0), scratch, cracked, Content.Rules.CrackedJointShare);
            return scratch.Loads.ToArray();
        }

        var whole = Loads();
        var struck = Enumerable.Range(1, Skiff.BlockCount - 1).First(i => whole[i] > 0 && Enumerable.Range(1, Skiff.BlockCount - 1).Any(j => Skiff.Parts.Parts[j].Parent == i && whole[j] > 0));
        var after = Loads(struck);
        for (var i = 1; i < Skiff.BlockCount; i++)
        {
            var touches = i == struck || Skiff.Parts.Parts[i].Parent == struck;
            Assert.Equal(touches ? whole[i] / Content.Rules.CrackedJointShare : whole[i], after[i], 1e-9 * (1 + whole[i]));
        }

        var parent = Skiff.Parts.Parts[struck].Parent;
        Assert.Equal(after[struck], Loads(struck, parent)[struck], 1e-9);
    }

    /// <summary>
    /// The pilot flies a cracked ship whose tank leaks, under thrust, boost and turns: no snapshot corrects it, before
    /// the tank is dry or after. A crack only the server knew of costs one correction, as any hit does.
    /// </summary>
    [Fact]
    public void TheClientFliesACrackedLeakingShipAsTheServerDoes()
    {
        using var rig = new PartShipRig(configure: PartShipRig.OpenSpace);
        var design = rig.Design;
        var tank = design.Tanks[0];
        Leave(rig.Hulls, rig.Slot, PartOf(design, "engine"), 0.4f);
        Leave(rig.Hulls, rig.Slot, PartOf(design, "thruster"), 0.45f);
        Leave(rig.Hulls, rig.Slot, PartOf(design, "reactor"), 0.3f);
        Leave(rig.Hulls, rig.Slot, PartOf(design, "gyro"), 0.3f);
        Leave(rig.Hulls, rig.Slot, tank.Block, 0.4f);
        rig.Step(12);
        rig.Reset();
        rig.Fly(new PlayerControls { Forward = 1, Align = true, Aim = rig.Aim(0.7f, 0.3f) }, 300);
        rig.Fly(new PlayerControls { Forward = 1, Boost = true, Roll = 1 }, 300);
        rig.Fly(new PlayerControls { Strafe = -1, Vertical = 1, Align = true, Aim = rig.Aim(-1.2f, 0.4f) }, 300);
        var shown = rig.View().Fuel;
        Assert.Equal(tank.Capacity / Content.Rules.CrackedTankSeconds, shown.Leak[tank.Kind], 0.01);
        output.WriteLine($"leaking: {rig.Figures}; the pilot is shown {shown.Leak[tank.Kind]:0.00} kg/s of leak");
        rig.AssertNeverCorrected("cracked and leaking");

        // Seconds from empty: it runs dry under thrust, on both sides in the same tick.
        rig.Hulls.BlockStates.TankLevels(rig.Info.BlockState)[0] = 25;
        rig.State.Fuel = TankFuel.Total(rig.Hulls.BlockStates.TankLevels(rig.Info.BlockState), design.Tanks);
        rig.Fly(new PlayerControls { Strafe = -1 }, 12);
        rig.Reset();
        rig.Fly(new PlayerControls { Forward = 1 }, 300);
        Assert.Equal(0, TankHarness.Levels(rig.Hulls, rig.Slot).Sum());
        output.WriteLine($"through running dry: {rig.Figures}");
        rig.AssertNeverCorrected("running dry");
        Assert.Equal(0, rig.View().Fuel.Leak[tank.Kind]);
    }

    /// <summary>
    /// A cracked tank loses nothing in the tunnel of a jump, and nobody is told that it does: neither the pilot nor the
    /// owner who watches the ship go from the drone. It leaks, and is said to, before and after.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ATankInTheTunnelIsNotSaidToLeak(bool fromTheDrone)
    {
        using var rig = new PartShipRig(configure: PartShipRig.OpenSpace);
        var (slot, id) = (rig.Slot, rig.Hulls.HandleAt(rig.Slot).Packed);
        var tank = rig.Design.Tanks[0];
        if (fromTheDrone)
        {
            rig.Clients[0].Input.RequestControl(0);
            for (var n = 0; n < 200 && !rig.Snap().OwnIsDrone; n++) rig.Step();
            rig.Step(60);
        }

        Leave(rig.Hulls, slot, tank.Block, 0.4f);
        rig.Step(30);
        HullView Shown() => fromTheDrone ? rig.Seen(id)!.Value : rig.View();
        Assert.True(BlockSet.Has(Shown().Leaking.Span, tank.Block));

        var galaxy = rig.Snap().Galaxy!;
        rig.Hulls.Info(slot).Order = new HullOrder { Kind = OrderKind.Jump, Target = galaxy.CenterOf(galaxy.SectorOf(rig.Hulls.State(slot).Position)) + new Double3(80_000, 0, -80_000) };
        for (var n = 0; n < 4000 && rig.Hulls.State(slot).Jump != JumpPhase.Tunnel; n++) rig.Step();
        Assert.Equal(JumpPhase.Tunnel, rig.Hulls.State(slot).Jump);
        rig.Step(60);

        var held = TankHarness.Levels(rig.Hulls, slot).Sum();
        Assert.True(held > 0);
        var told = 0;
        for (var n = 0; n < 1500 && rig.Hulls.State(slot).Jump == JumpPhase.Tunnel; n++)
        {
            Assert.Equal(held, TankHarness.Levels(rig.Hulls, slot).Sum());
            var view = Shown();
            Assert.Equal(1, BlockSet.Count(view.Cracked.Span));

            // The pilot's own ship is shown a few ticks ahead, so it leaves the tunnel before the server's does.
            if (view.Jump == JumpPhase.Tunnel)
            {
                told++;
                Assert.True(BlockSet.Count(view.Leaking.Span) == 0, $"told of a leak {n} ticks on in the tunnel");
                Assert.True(view.Fuel.Leak[tank.Kind] < 0.01f, $"told of {view.Fuel.Leak[tank.Kind]} kg/s {n} ticks on in the tunnel");
            }

            rig.Step();
        }

        Assert.True(told > 90, $"seen in the tunnel for {told} ticks");
        rig.Step(200);
        Assert.Equal(JumpPhase.None, rig.Hulls.State(slot).Jump);
        Assert.True(BlockSet.Has(Shown().Leaking.Span, tank.Block));
        Assert.True(TankHarness.Levels(rig.Hulls, slot).Sum() < held);
    }

    /// <summary>
    /// The client's copy of a cracked ship near the drone it flies: made from the hit points and tanks it is told, it
    /// steadies itself on weaker jets and leaks as the server's does.
    /// </summary>
    [Fact]
    public void TheClientsCopyOfACrackedShipNearbyKeepsToTheServers()
    {
        using var rig = new PartShipRig();
        rig.Clients[0].Input.RequestControl(0);
        for (var n = 0; n < 200 && !rig.Snap().OwnIsDrone; n++) rig.Step();
        rig.Step(180);
        rig.Drain(rig.Slot);
        Leave(rig.Hulls, rig.Slot, PartOf(rig.Design, "thruster"), 0.4f);
        Leave(rig.Hulls, rig.Slot, PartOf(rig.Design, "gyro"), 0.4f);
        Leave(rig.Hulls, rig.Slot, rig.Design.Tanks[0].Block, 0.4f);
        var before = TankHarness.Levels(rig.Hulls, rig.Slot).Sum();
        var watch = new NearWatch(rig, rig.Slot);
        rig.State.Velocity = Vector3.Transform(new Vector3(3, -4, -2), rig.State.Orientation);
        rig.State.AngularVelocity = new Vector3(0.5f, -0.7f, 0.4f);
        watch.Skip(12);
        for (var n = 0; n < 240; n++) watch.Step();
        output.WriteLine($"a cracked ship nearby: {watch.Figures}; {before - TankHarness.Levels(rig.Hulls, rig.Slot).Sum():0.0} kg gone");
        watch.AssertAgreed("cracked, steadying itself", least: 200);

        // The player is shown the same cracks, and which of them leaks.
        var seen = rig.Seen(rig.Hulls.HandleAt(rig.Slot).Packed)!.Value;
        Assert.Equal(rig.Hulls.BlockStates.Cracked(rig.Info.BlockState).ToArray(), seen.Cracked.ToArray());
        Assert.Equal(3, BlockSet.Count(seen.Cracked.Span));
        Assert.Equal(1, BlockSet.Count(seen.Leaking.Span));
        Assert.True(BlockSet.Has(seen.Leaking.Span, rig.Design.Tanks[0].Block));
    }

    /// <summary>
    /// Neither the figures nor the leak takes memory, and a ship at rest with cracks is still worked out no more: only
    /// a change of its parts, its cracks or its tanks does that.
    /// </summary>
    [Fact]
    public void CracksAndLeaksTakeNoMemoryAndAShipAtRestIsNotWorkedOutAgain()
    {
        using var hulls = new HullStore(2);
        var field = new HullField(hulls, [Skiff]);
        var slot = hulls.Create(1, 0, Skiff, default).Index;
        void Step()
        {
            field.BeginRound();
            field.Step(slot, default);
        }

        for (var n = 0; n < 30; n++) Step();
        var worked = field.FiguresWorked;
        Leave(hulls, slot, PartOf(Skiff, "engine"), 0.4f);
        for (var n = 0; n < 30; n++) Step();
        Assert.Equal(1, field.FiguresWorked - worked);
        Assert.True(hulls.Flight(slot).Push(BlockFacing.Front) < Skiff.Flight.Push(BlockFacing.Front) * 0.7f);

        Leave(hulls, slot, Skiff.Tanks[0].Block, 0.4f);
        var probe = new AllocationProbe();
        for (var n = 0; n < 300; n++)
        {
            if (n < 100) Step();
            else while (probe.Measuring()) Step();
        }

        Assert.Equal(0, probe.Bytes);
    }
}
