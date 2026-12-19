using System.Numerics;
using Prospect.Game.Client;
using Prospect.Game.Server;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// A ship of parts jumps (docs/roadmap/ships-rework.md, "P6 as built"): its drive is a part of the catalogue, the
/// jump is the one every hull makes (<see cref="HullSim"/>), and the server and the pilot's own client run it on the
/// same lines. A real server and real clients, ticked by hand.
/// </summary>
public class PartShipJumpTests(ITestOutputHelper output)
{
    private static readonly GameContent Shipped = PartShipRig.Shipped;

    /// <summary>The Skiff's jump drive, on its cockpit's top (<see cref="PartBranchesTests"/> names the tree).</summary>
    private const int Drive = 20;

    private static void Hit(PartShipRig rig, int slot, int part)
    {
        Assert.True(rig.Hulls.BlockStates.Hit(rig.Hulls.Info(slot).BlockState, part, 1e9f), $"part {part} should be destroyed");
        rig.Hulls.Info(slot).DamageTick = rig.Tick;
    }

    /// <summary>The slot of the hull the second client flies.</summary>
    private static int Other(PartShipRig rig) => (int)(rig.View(1).Id & 0xFFFF);

    /// <summary>A place to jump to: off the nose to the left and above, so the hull has to turn, in open space.</summary>
    private static Double3 Away(PartShipRig rig, double metres)
    {
        var direction = Vector3.Normalize(rig.Aim(-0.7f, 0.25f));
        return rig.State.Position + new Double3(direction.X, direction.Y, direction.Z) * metres;
    }

    /// <summary>Steps until the server's hull in a slot is in a phase, and fails if it takes longer than a jump does.</summary>
    private static void Until(PartShipRig rig, int slot, JumpPhase phase, int most = 3000)
    {
        for (var n = 0; n < most && rig.Hulls.State(slot).Jump != phase; n++) rig.Step();
        Assert.Equal(phase, rig.Hulls.State(slot).Jump);
    }

    [Fact]
    public void TheSkiffChargesJumpsAndArrivesAsItsPilotPredictedAndAsAnObserverUnderTheSensorRuleSaw()
    {
        using var rig = new PartShipRig(clients: 2, configure: PartShipRig.OpenSpace);
        var hulls = rig.Hulls;
        var rules = rig.Server.Content.Exploration;
        var other = Other(rig);
        var (pilot, watcher) = (rig.Info.Owner, hulls.Info(other).Owner);
        var otherId = rig.View(1).Id;
        var start = rig.State.Position;
        var target = Away(rig, 30_000);
        Assert.InRange((target - start).Length, rules.JumpMinimum, rules.BlindSafeDistance);
        var flight = hulls.Flight(rig.Slot);
        Assert.Equal(FtlKind.Hyperspace, flight.Ftl);
        Assert.True(rig.Server.Covered(watcher, start), "the watcher's cockpit senses the ship beside it");
        var fuel = TankHarness.Levels(hulls, rig.Slot).Sum();
        var points = rig.State.Hull;

        rig.Reset();
        rig.Clients[0].Input.IssueOrder(new HullOrder { Kind = OrderKind.Jump, Target = target });
        var served = new List<JumpPhase>();
        var predicted = new List<JumpPhase>();
        var watched = new List<JumpPhase>();
        float strongest = 0, taken = 0, need = 0;
        var charging = 0;
        var gone = false;
        for (var n = 0; n < 3000 && !(served.Contains(JumpPhase.Arrive) && rig.State.Jump == JumpPhase.None); n++)
        {
            rig.Step();
            var phase = rig.State.Jump;
            if (served.Count == 0 || served[^1] != phase) served.Add(phase);
            var own = rig.View().Jump;
            if (predicted.Count == 0 || predicted[^1] != own) predicted.Add(own);
            if (rig.Seen(rig.Own, 1) is { } seen && (watched.Count == 0 || watched[^1] != seen.Jump)) watched.Add(seen.Jump);

            // What the drive takes goes through the hull's power flow, at most the drive's own rate.
            var draw = rig.Info.Power.Ftl;
            strongest = Math.Max(strongest, draw);
            taken += draw * HullSim.Dt;
            if (phase == JumpPhase.Charge)
            {
                charging++;
                need = hulls.Flight(rig.Slot).FtlEnergy;
            }

            // In the tunnel the ship is past the watcher's sensor within a few ticks, and the server stops telling.
            if (phase == JumpPhase.Tunnel && (rig.State.Position - hulls.State(other).Position).Length > 6_000)
                gone |= !rig.Server.Covered(watcher, rig.State.Position);
        }

        // The server's hull went through every stage, in order, and is at the place it was sent to.
        // (The order is a tick or two on its way first.)
        JumpPhase[] stages = [JumpPhase.None, JumpPhase.Align, JumpPhase.Charge, JumpPhase.Tunnel, JumpPhase.Arrive, JumpPhase.None];
        Assert.Equal(stages, served);
        Assert.Equal(target, rig.State.Position);
        Assert.Equal(OrderKind.None, rig.Info.Order.Kind);
        Assert.Equal(Vector3.Zero, rig.State.Velocity);

        // The charge is the drive's: its megawatts while it charges, and in all what a jump of this mass costs.
        Assert.Equal(flight.FtlPower, strongest, 3);
        Assert.InRange(taken, need * 0.995f, need * 1.005f);
        Assert.InRange(charging * HullSim.Dt, flight.FtlCalculateSeconds, flight.FtlCalculateSeconds + 2f);
        Assert.Equal(points, rig.State.Hull);
        output.WriteLine($"charged {taken:0.00} of {need:0.00} MJ in {charging * HullSim.Dt:0.00} s at up to {strongest:0.00} MW; " +
            $"{fuel - TankHarness.Levels(hulls, rig.Slot).Sum():0.000} kg burnt turning and holding still");

        // The pilot's client flew the whole of it on its own and was never moved by a snapshot.
        Assert.Equal(stages.AsSpan(predicted[0] == JumpPhase.None ? 0 : 1).ToArray(), predicted);
        rig.AssertNeverCorrected("through the charge, the tunnel and the arrival");
        Assert.Equal(target, rig.View().Position);
        output.WriteLine($"the pilot's client: {rig.Figures}");

        // The watcher saw the ship turn and charge beside it, saw it go, and is told nothing of where it went:
        // 30 km is past the 5 km its cockpit senses.
        Assert.Contains(JumpPhase.Charge, watched);
        Assert.DoesNotContain(JumpPhase.Arrive, watched);
        Assert.True(gone, "the ship left the watcher's coverage in the tunnel");
        Assert.False(rig.Server.Covered(watcher, target));
        rig.Step(200);
        Assert.Null(rig.Seen(rig.Own, 1));
        Assert.Null(rig.Seen(otherId, 0));
        Assert.False(rig.Server.Covered(pilot, hulls.State(other).Position));

        // The watcher follows, to 400 m beside the first ship. Its departure is out of the first ship's sight; its
        // arrival is inside it, so the first pilot is shown the ship come out and stop.
        var beside = target + new Double3(0, 400, 0);
        rig.Clients[1].Input.IssueOrder(new HullOrder { Kind = OrderKind.Jump, Target = beside });
        var arrival = new List<JumpPhase>();
        for (var n = 0; n < 3000 && !(arrival.Contains(JumpPhase.Arrive) && hulls.State(other).Jump == JumpPhase.None); n++)
        {
            rig.Step();
            if (rig.Seen(otherId, 0) is { } seen && (arrival.Count == 0 || arrival[^1] != seen.Jump)) arrival.Add(seen.Jump);
        }

        Assert.Equal(beside, hulls.State(other).Position);
        Assert.DoesNotContain(JumpPhase.Charge, arrival);
        Assert.Contains(JumpPhase.Arrive, arrival);
        Assert.True(rig.Server.Covered(pilot, beside));
        rig.Step(30);
        var shown = rig.Seen(otherId, 0);
        Assert.NotNull(shown);
        Assert.True((shown!.Value.Position - beside).Length < 0.01, "the first pilot sees the ship where the server has it");
        Assert.Equal(0, rig.Contacts);
        output.WriteLine($"the watcher saw {string.Join(", ", watched)}; the first pilot saw the watcher arrive as {string.Join(", ", arrival)}");
    }

    [Fact]
    public void AJumpIsRefusedForEachReasonAShipOfBlocksIsRefusedForAndTheShipFliesOn()
    {
        using var rig = new PartShipRig(configure: PartShipRig.OpenSpace);
        var input = rig.Clients[0].Input;
        var rules = rig.Server.Content.Exploration;
        var reach = rig.Hulls.Flight(rig.Slot).FtlMaxDistance;
        Assert.Equal(10 * rig.Server.Content.Rules.SectorSize, reach);

        JumpRefusal Ask(Double3 target, bool plot = false)
        {
            if (plot) input.PlotJump(rig.Own, target);
            else input.IssueOrder(new HullOrder { Kind = OrderKind.Jump, Target = target });
            rig.Step(20);
            var navigation = rig.Snap().Exploration.Navigation;
            Assert.Equal(rig.Own, navigation.ResultHull);
            return navigation.Refusal;
        }

        // Nearer than a jump may be, further than the drive reaches, and just inside each: by order and by plot.
        var nose = Vector3.Normalize(rig.Aim(0, 0));
        Double3 Ahead(double metres) => rig.State.Position + new Double3(nose.X, nose.Y, nose.Z) * metres;
        foreach (var plot in new[] { false, true })
        {
            Assert.Equal(JumpRefusal.TooClose, Ask(Ahead(rules.JumpMinimum - 100), plot));
            Assert.Equal(JumpPhase.None, rig.State.Jump);
            Assert.Equal(JumpRefusal.TooFar, Ask(Ahead(reach + 1000), plot));
            Assert.Equal(JumpPhase.None, rig.State.Jump);
            Assert.Equal(OrderKind.None, rig.Info.Order.Kind);
        }

        // A plot of a place in reach is taken and starts nothing.
        Assert.Equal(JumpRefusal.None, Ask(Ahead(reach - 1000), plot: true));
        Assert.True(rig.Snap().Exploration.Navigation.HasPlot);
        Assert.Equal(JumpPhase.None, rig.State.Jump);

        // In the tunnel and arriving the drive is busy: another order is refused, and the jump goes where it was going.
        var target = Ahead(30_000);
        Assert.Equal(JumpRefusal.None, Ask(target));
        Until(rig, rig.Slot, JumpPhase.Tunnel);
        Assert.Equal(JumpRefusal.Busy, Ask(Ahead(60_000)));
        Until(rig, rig.Slot, JumpPhase.Arrive);
        input.IssueOrder(new HullOrder { Kind = OrderKind.Jump, Target = Ahead(60_000) });
        rig.Step(3);
        Assert.Equal(JumpRefusal.Busy, rig.Snap().Exploration.Navigation.Refusal);
        Until(rig, rig.Slot, JumpPhase.None);
        Assert.Equal(target, rig.State.Position);

        // The drive is shot away: the ship has none, and says so.
        Hit(rig, rig.Slot, Drive);
        rig.Step(6);
        Assert.Equal(FtlKind.None, rig.Hulls.Flight(rig.Slot).Ftl);
        Assert.Equal(FtlKind.None, rig.View().Stats.Ftl);
        foreach (var plot in new[] { false, true })
        {
            Assert.Equal(JumpRefusal.NoDrive, Ask(Ahead(30_000), plot));
            Assert.Equal(JumpPhase.None, rig.State.Jump);
            Assert.Equal(OrderKind.None, rig.Info.Order.Kind);
        }

        // Nothing of all that moved the pilot's client off the server's hull.
        rig.Reset();
        rig.Fly(new PlayerControls { Forward = 1, Roll = 1 }, 240);
        rig.AssertNeverCorrected("after every refusal");
        Assert.True(rig.State.Velocity.Length() > 20f);
    }

    [Fact]
    public void ADriveLostInMidChargeDropsTheJumpAndWhatItHadTakenIsLostOnBothSides()
    {
        using var rig = new PartShipRig(configure: PartShipRig.OpenSpace);
        var hulls = rig.Hulls;
        var target = Away(rig, 30_000);
        rig.Clients[0].Input.IssueOrder(new HullOrder { Kind = OrderKind.Jump, Target = target });
        Until(rig, rig.Slot, JumpPhase.Charge);
        rig.Step(240);
        Assert.Equal(JumpPhase.Charge, rig.State.Jump);
        var charge = rig.State.JumpTimer;
        Assert.True(charge > 20f, $"the drive had taken {charge} MJ");
        Assert.Equal(JumpPhase.Charge, rig.View().Jump);
        var start = rig.State.Position;

        // The drive goes. Nothing hangs on it, so no wreck is made: the ship is whole, and has no drive.
        var count = hulls.Count;
        Hit(rig, rig.Slot, Drive);
        rig.Step(2);
        Assert.Equal(count, hulls.Count);
        Assert.Equal(JumpPhase.None, rig.State.Jump);
        Assert.Equal(0f, rig.State.JumpTimer);
        Assert.Equal(OrderKind.None, rig.Info.Order.Kind);
        Assert.Equal(FtlKind.None, hulls.Flight(rig.Slot).Ftl);
        rig.Step(20);
        Assert.Equal(JumpRefusal.NoDrive, rig.Snap().Exploration.Navigation.Refusal);
        Assert.Equal(JumpPhase.None, rig.View().Jump);
        Assert.Equal(FtlKind.None, rig.View().Stats.Ftl);

        // The charge is not given back: the battery holds what the reactor has put in since, and no more than it holds.
        Assert.True(rig.State.Energy <= hulls.Flight(rig.Slot).EnergyStorage);

        // The ship is flown on at once, and the pilot's client and the server agree from the loss on.
        rig.Reset();
        rig.Fly(new PlayerControls { Forward = 1, Roll = 1 }, 240);
        rig.Fly(default, 120);
        rig.AssertNeverCorrected("after the drive went in mid-charge");
        Assert.True((rig.State.Position - start).Length > 100, "the ship flew on");
        Assert.True((rig.State.Position - target).Length > 20_000, "and went nowhere near where it was to jump");
        output.WriteLine($"the drive went with {charge:0.0} MJ taken in; {rig.Figures}");
    }

    [Fact]
    public void AnotherShipOfPartsTheOwnerHasJumpsOnAFleetOrderAndIsRefusedOutOfReach()
    {
        using var rig = new PartShipRig(configure: PartShipRig.OpenSpace);
        var hulls = rig.Hulls;
        var number = rig.Info.Design;
        var second = hulls.Create(rig.Info.Owner, number, rig.Design, rig.State.Position + new Double3(300, 0, 0));
        rig.Step(30);
        var id = second.Packed;
        Assert.NotNull(rig.Seen(id));
        var from = hulls.State(second.Index).Position;
        var reach = hulls.Flight(second.Index).FtlMaxDistance;

        // Out of the drive's reach: refused, by the reason the course menu words.
        rig.Clients[0].Input.IssueFleetOrder(id, new HullOrder { Kind = OrderKind.Jump, Target = from + new Double3(0, 0, -(reach + 5000.0)) });
        rig.Step(20);
        Assert.Equal((JumpRefusal.TooFar, id), (rig.Snap().Exploration.Navigation.Refusal, rig.Snap().Exploration.Navigation.ResultHull));
        Assert.Equal(JumpPhase.None, hulls.State(second.Index).Jump);

        // In reach: it turns, charges, goes and arrives with nobody aboard, and its owner is shown all of it.
        var target = from + new Double3(-18_000, 4_000, -20_000);
        rig.Clients[0].Input.IssueFleetOrder(id, new HullOrder { Kind = OrderKind.Jump, Target = target });
        var shown = new List<JumpPhase>();
        for (var n = 0; n < 3000 && !(shown.Contains(JumpPhase.Arrive) && hulls.State(second.Index).Jump == JumpPhase.None); n++)
        {
            rig.Step();
            if (rig.Seen(id) is { } seen && (shown.Count == 0 || shown[^1] != seen.Jump)) shown.Add(seen.Jump);
        }

        Assert.Equal(target, hulls.State(second.Index).Position);
        Assert.Equal(OrderKind.None, hulls.Info(second.Index).Order.Kind);
        Assert.Contains(JumpPhase.Charge, shown);
        Assert.Contains(JumpPhase.Tunnel, shown);
        Assert.Contains(JumpPhase.Arrive, shown);
        rig.Step(30);
        Assert.True((rig.Seen(id)!.Value.Position - target).Length < 0.01);

        // The flown ship did not move for it, and was not corrected.
        Assert.Equal(JumpPhase.None, rig.State.Jump);
        rig.AssertNeverCorrected("while another ship of the owner's jumped");
        output.WriteLine($"the owner saw its other ship go through {string.Join(", ", shown)}");
    }

    [Fact]
    public void AShipWithNoBatteryNeverChargesAndAWreckWithADriveJumpsNowhere()
    {
        // The rule a ship of blocks has: the drive takes what the battery holds, and a hull with no battery holds
        // nothing. The Skiff without its battery turns onto the course and waits.
        using var rig = new PartShipRig(configure: PartShipRig.OpenSpace);
        var hulls = rig.Hulls;
        var battery = -1;
        for (var i = 0; i < rig.Design.Parts!.Parts.Length; i++)
            if (rig.Design.Parts.Resolved[i].Definition.Role == "battery") battery = i;
        Hit(rig, rig.Slot, battery);
        rig.Step(6);
        Assert.Equal(0f, hulls.Flight(rig.Slot).EnergyStorage);
        rig.Clients[0].Input.IssueOrder(new HullOrder { Kind = OrderKind.Jump, Target = Away(rig, 30_000) });
        rig.Step(1500);
        Assert.Equal(JumpPhase.Charge, rig.State.Jump);
        Assert.Equal(0f, rig.State.JumpTimer);
        Assert.Equal(JumpPhase.Charge, rig.View().Jump);

        // A hull with no owner is a wreck, whatever it carries: its drive is on no data sheet and takes no order.
        var number = rig.Info.Design;
        var wreck = hulls.Create(0, number, rig.Design, rig.State.Position + new Double3(0, 500, 0));
        hulls.Info(wreck.Index).Wreck = true;
        hulls.Info(wreck.Index).Order = new HullOrder { Kind = OrderKind.Jump, Target = Away(rig, 30_000) };
        rig.Step(120);
        Assert.Equal(FtlKind.None, hulls.Flight(wreck.Index).Ftl);
        Assert.Equal(JumpPhase.None, hulls.State(wreck.Index).Jump);
        Assert.Equal(OrderKind.None, hulls.Info(wreck.Index).Order.Kind);
    }

    [Fact]
    public void ABlindJumpsDamageIsSharedOutOverAPartShipsPartsAndLosesNone()
    {
        // The rule a ship of blocks has, on the hit points a part's stand-in block holds: every part gives up the
        // same share and none is lost, so no branch comes off a ship for jumping blind.
        var ship = PartShipRig.Shipped.WithPartShip().Designs[^1];
        using var hulls = new HullStore(2);
        hulls.Create(1, 0, ship, new Double3(1000, -2000, 3000));
        var handle = hulls.Info(0).BlockState;
        var before = hulls.BlockStates.HitTotal(handle);
        var points = hulls.BlockHp(0).ToArray();
        JumpRules.ApplyDamage(hulls.BlockStates, handle, ship, 0.25f);
        Assert.Equal(before * 0.75, hulls.BlockStates.HitTotal(handle), before * 1e-4);
        Assert.Equal(ship.BlockCount, BlockSet.Count(hulls.Blocks(0)));
        for (var part = 0; part < ship.BlockCount; part++)
            Assert.Equal(points[part] * 0.75f, hulls.BlockHp(0)[part], points[part] * 1e-4f);
    }

    [Fact]
    public void TheAttitudeADriveTurnsAShipOntoIsOneTheWireCarriesUnchanged()
    {
        // The drive writes the attitude itself as it fires, nose on the destination, and no part step runs in the
        // tunnel to settle it. A record's reader normalises every attitude, so one that normalising moves would
        // reach the pilot's client a rounding off, and the two would fly on from different attitudes at arrival.
        var ship = PartShipRig.Shipped.WithPartShip().Designs[^1];
        using var hulls = new HullStore(2);
        var field = new HullField(hulls, [ship]);
        hulls.Create(1, 0, ship, new Double3(1000, -2000, 3000));
        var random = new Random(5);
        var moved = 0;
        for (var n = 0; n < 2000; n++)
        {
            var forward = Vector3.Normalize(new Vector3(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f));
            var from = new Double3(1000, -2000, 3000);
            var target = from + new Double3(forward.X, forward.Y, forward.Z) * (20_000 + 280_000 * random.NextDouble());

            // On the last tick of its charge, whatever way it faced.
            ref var state = ref hulls.State(0);
            var flight = hulls.Flight(0);
            state.Position = from;
            state.Orientation = Quaternion.Identity;
            state.Velocity = state.AngularVelocity = Vector3.Zero;
            state.Energy = flight.EnergyStorage;
            state.Jump = JumpPhase.Charge;
            state.JumpTimer = flight.FtlEnergy;
            state.JumpCalculation = flight.FtlCalculateSeconds;
            state.JumpTunnelElapsed = 0;
            hulls.Info(0).Order = new HullOrder { Kind = OrderKind.Jump, Target = target };
            field.BeginRound();
            field.Step(0, default);
            Assert.Equal(JumpPhase.Tunnel, hulls.State(0).Jump);

            var attitude = hulls.State(0).Orientation;
            var normalised = Quaternion.Normalize(attitude);
            Assert.True(
                BitConverter.SingleToInt32Bits(attitude.X) == BitConverter.SingleToInt32Bits(normalised.X) && BitConverter.SingleToInt32Bits(attitude.Y) == BitConverter.SingleToInt32Bits(normalised.Y)
                && BitConverter.SingleToInt32Bits(attitude.Z) == BitConverter.SingleToInt32Bits(normalised.Z) && BitConverter.SingleToInt32Bits(attitude.W) == BitConverter.SingleToInt32Bits(normalised.W),
                $"jump {n}: in the tunnel at {attitude}, which a record's reader makes {normalised}");

            // Still the drive's attitude: the nose on the destination.
            var course = Vector3.Normalize(target.RelativeTo(from));
            Assert.True(Vector3.Dot(Vector3.Transform(-Vector3.UnitZ, attitude), course) > 0.999999f, $"jump {n}: the nose is off its course");

            // How often the drive's own figure is one the reader would have moved: the cases this test is for.
            var up = MathF.Abs(course.Y) > 0.99f ? Vector3.UnitX : Vector3.UnitY;
            var written = Quaternion.CreateFromRotationMatrix(Matrix4x4.CreateWorld(Vector3.Zero, course, up));
            if (Quaternion.Normalize(written) != written) moved++;
        }

        Assert.True(moved > 20, $"only {moved} of 2000 jumps had an attitude the wire would have changed");
        output.WriteLine($"{moved} of 2000 jumps: the drive's own attitude is one a record's reader would have changed");
    }

    [Fact]
    public void TheServersTickAndThePredictingClientTakeNoMemoryThroughAWholeJump()
    {
        using var rig = new PartShipRig(clients: 2, configure: PartShipRig.OpenSpace);
        var home = rig.State.Position;

        // A first jump makes whatever a first jump of a session makes once; the measured one comes after it.
        rig.Clients[0].Input.IssueOrder(new HullOrder { Kind = OrderKind.Jump, Target = Away(rig, 30_000) });
        Until(rig, rig.Slot, JumpPhase.Arrive);
        Until(rig, rig.Slot, JumpPhase.None);
        rig.Step(60);

        rig.Clients[0].Input.IssueOrder(new HullOrder { Kind = OrderKind.Jump, Target = home + new Double3(0, 600, 0) });
        var probe = new AllocationProbe();
        var phases = new bool[5];
        for (var n = 0; n < 3000 && !(phases[(int)JumpPhase.Arrive] && rig.State.Jump == JumpPhase.None); n++)
        {
            while (probe.Measuring()) rig.Step();
            phases[(int)rig.State.Jump] = true;
        }

        Assert.True(phases[(int)JumpPhase.Charge] && phases[(int)JumpPhase.Tunnel] && phases[(int)JumpPhase.Arrive], "the measured jump went through every stage");
        Assert.Equal(home + new Double3(0, 600, 0), rig.State.Position);
        Assert.Equal(0, probe.Bytes);
    }

    [Fact]
    public void AShipOfBlocksKeepsTheAttitudeTheDriveWroteWhileAShipOfPartsHasItSettled()
    {
        // Only a ship of parts has its tunnel attitude put through PartHull.Settle (no part step runs there). A
        // ship of blocks has none of that arithmetic: its attitude is the drive's own, to the bit, which for a
        // good share of courses is one a record's reader would have moved. The expected value is worked out here
        // from the course alone, the way the drive writes it.
        var ship = Shipped.Designs.First(design => design.Parts is null && design.Flight.Ftl != FtlKind.None);
        using var hulls = new HullStore(2);
        var field = new HullField(hulls, [ship]);
        hulls.Create(1, 0, ship, new Double3(1000, -2000, 3000));
        var random = new Random(11);
        var wouldMove = 0;
        for (var n = 0; n < 2000; n++)
        {
            var forward = Vector3.Normalize(new Vector3(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f));
            var from = new Double3(1000, -2000, 3000);
            var target = from + new Double3(forward.X, forward.Y, forward.Z) * (20_000 + 280_000 * random.NextDouble());

            ref var state = ref hulls.State(0);
            var flight = hulls.Flight(0);
            state.Position = from;
            state.Orientation = Quaternion.Identity;
            state.Velocity = state.AngularVelocity = Vector3.Zero;
            state.Energy = flight.EnergyStorage;
            state.Jump = JumpPhase.Charge;
            state.JumpTimer = flight.FtlEnergy;
            state.JumpCalculation = flight.FtlCalculateSeconds;
            state.JumpTunnelElapsed = 0;
            hulls.Info(0).Order = new HullOrder { Kind = OrderKind.Jump, Target = target };
            field.BeginRound();
            field.Step(0, default);
            Assert.Equal(JumpPhase.Tunnel, hulls.State(0).Jump);

            var course = Vector3.Normalize(target.RelativeTo(from));
            var up = MathF.Abs(course.Y) > 0.99f ? Vector3.UnitX : Vector3.UnitY;
            var written = Quaternion.CreateFromRotationMatrix(Matrix4x4.CreateWorld(Vector3.Zero, course, up));
            var attitude = hulls.State(0).Orientation;
            Assert.True(
                BitConverter.SingleToInt32Bits(attitude.X) == BitConverter.SingleToInt32Bits(written.X) && BitConverter.SingleToInt32Bits(attitude.Y) == BitConverter.SingleToInt32Bits(written.Y)
                && BitConverter.SingleToInt32Bits(attitude.Z) == BitConverter.SingleToInt32Bits(written.Z) && BitConverter.SingleToInt32Bits(attitude.W) == BitConverter.SingleToInt32Bits(written.W),
                $"jump {n}: a ship of blocks is in the tunnel at {attitude}, the drive wrote {written}");
            if (Quaternion.Normalize(written) != written) wouldMove++;
        }

        // The cases the guard is for: without them this test would hold for a settled attitude too.
        Assert.True(wouldMove > 20, $"only {wouldMove} of 2000 drive attitudes were ones settling would have changed");
    }

    [Fact]
    public void TheWorldsChargeSpeedScalesAPartShipsDriveAndBothSidesChargeAlike()
    {
        // A slower world: half the charge power. The drive's 8 MW is 4, so the Skiff's 100 MJ takes about 25 s.
        var content = Shipped.WithSettings(Shipped.SettingCatalog.Build(null, ["jumpChargeSpeed=0.5"]));
        using var rig = new PartShipRig(configure: (clock, clients) =>
            new() { MaxPlayers = clients, Clock = clock, FirstShip = FirstShipChoice.Example, SpawnSector = new SectorCoord(-5, 0, 0), Settings = content.Settings }, content: content);
        Assert.Equal(0.5f, rig.Server.Content.Rules.FtlChargeMultiplier);
        var flight = rig.Hulls.Flight(rig.Slot);
        Assert.Equal(4f, flight.FtlPower);
        Assert.Equal(4f, rig.View().Stats.FtlPower);

        rig.Reset();
        rig.Clients[0].Input.IssueOrder(new HullOrder { Kind = OrderKind.Jump, Target = Away(rig, 30_000) });
        float strongest = 0, taken = 0;
        var charging = 0;
        for (var n = 0; n < 3000 && rig.State.Jump != JumpPhase.Tunnel; n++)
        {
            rig.Step();
            strongest = Math.Max(strongest, rig.Info.Power.Ftl);
            taken += rig.Info.Power.Ftl * HullSim.Dt;
            if (rig.State.Jump == JumpPhase.Charge) charging++;
        }

        Assert.Equal(JumpPhase.Tunnel, rig.State.Jump);
        var need = flight.FtlEnergy;
        Assert.Equal(4f, strongest, 3);
        Assert.InRange(taken, need * 0.99f, need * 1.01f);
        Assert.InRange(charging * HullSim.Dt, need / 4f - 1f, need / 4f + 2f);
        rig.Step(100);
        rig.AssertNeverCorrected("charging at half the usual rate");
        output.WriteLine($"charged {taken:0.0} MJ at up to {strongest:0.0} MW in {charging * HullSim.Dt:0.0} s");
    }
}
