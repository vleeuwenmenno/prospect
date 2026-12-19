using System.Numerics;
using System.Reflection;
using Prospect.Engine.Net;
using Prospect.Game.Client;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// The flight computer's off switch on a ship built of parts (docs/roadmap/ships-rework.md, "Decided: flight" and
/// stage P2): a bit in the pilot's record that the server and the predicting client fly the same tick by. Off, the
/// keys fire thruster groups directly, nothing stops the ship and nothing balances a push that is off its centre.
/// </summary>
public sealed class PartShipComputerTests(ITestOutputHelper output)
{
    private static readonly PlayerControls Switch = new() { ToggleComputer = true };

    // The server flies a key some ticks after the client pressed it, so a key let go still acts for that long.
    private const int Lead = 30;

    // Lets go of every key, waits until the server has too, and returns the velocity the ship then has.
    private static Vector3 LetGo(PartShipRig rig)
    {
        rig.Fly(default, Lead);
        return rig.State.Velocity;
    }

    // Throws the switch with these controls held, and checks that the client says what the pilot set.
    private static void Throw(PartShipRig rig, bool off, PlayerControls held = default, int ticks = 30)
    {
        held.ToggleComputer = true;
        rig.Fly(held, ticks);
        Assert.Equal(off, rig.Snap().ComputerOff);
    }

    [Fact]
    public void TheSwitchIsOneBitOfThePilotsRecordAndAShipOfBlocksNeverReadsIt()
    {
        Assert.Equal(7, FlightInput.WireSize);
        Span<byte> wire = stackalloc byte[FlightInput.WireSize];
        for (var flags = 0; flags < 8; flags++)
        {
            var input = new FlightInput
            {
                Strafe = -127,
                Vertical = 5,
                Forward = 127,
                Pitch = -3,
                Yaw = 44,
                Roll = -90,
                Boost = (flags & 1) != 0,
                Dampeners = (flags & 2) != 0,
                ComputerOff = (flags & 4) != 0,
            };
            var writer = new NetWriter(wire);
            input.Write(ref writer);
            Assert.Equal(FlightInput.WireSize, writer.Written.Length);
            Assert.Equal(flags, wire[6]);
            var reader = new NetReader(wire);
            Assert.Equal(input, FlightInput.Read(ref reader));
            Assert.True(reader.IsValid);
        }

        // Nothing but a pilot's record sets it: a missing record, an order and a jump fly with the computer on.
        Assert.False(Prospect.Game.Protocol.InputTimeline.Fallback.ComputerOff);

        // A ship of blocks has no computer to switch off: the bit changes nothing of its tick, to the last bit.
        var content = PartShipRig.Shipped;
        var design = content.Designs[content.PodDesign];
        Assert.Null(design.Parts);
        var on = new HullState { Orientation = Quaternion.Identity, Energy = design.Flight.EnergyStorage, Fuel = design.Flight.FuelCapacity, Velocity = new Vector3(3, -2, 9), AngularVelocity = new Vector3(0.2f, -0.1f, 0.3f) };
        var off = on;
        var keys = new FlightInput { Forward = 127, Strafe = -60, Roll = 90, Pitch = 20, Boost = true, Dampeners = true };
        for (var tick = 0; tick < 240; tick++)
        {
            FlightModel.Step(ref on, keys, design.Flight, HullSim.Dt, out _, out _);
            FlightModel.Step(ref off, keys with { ComputerOff = true }, design.Flight, HullSim.Dt, out _, out _);
        }

        Assert.Equal(on, off);
    }

    [Fact]
    public void WithTheComputerOffNothingStopsTheShipAndTheServerAndThePredictingClientAgree()
    {
        using var rig = new PartShipRig();
        Assert.False(rig.Snap().ComputerOff);

        // On, as every ship starts: let go of the keys and the computer brings the ship to rest.
        rig.Fly(new PlayerControls { Forward = 1, Roll = 1 }, 150);
        rig.Fly(default, 1500);
        Assert.True(rig.State.Velocity.Length() < 0.01f && rig.State.AngularVelocity.Length() < 0.001f,
            $"with the computer on the ship came to rest: {rig.State.Velocity.Length():0.0000} m/s, {rig.State.AngularVelocity.Length():0.0000} rad/s");
        rig.AssertNeverCorrected("with the computer on");

        // Off: the forward keys fire the jets that push forward, and letting go leaves the ship as it flies.
        Throw(rig, off: true);
        rig.Fly(new PlayerControls { Forward = 1 }, 180);
        var pushed = LetGo(rig);
        Assert.True(pushed.Length() > 5f, $"the engine pushed the ship to {pushed.Length():0.0} m/s");
        rig.Fly(default, 600);
        Assert.Equal(pushed, rig.State.Velocity);
        rig.AssertNeverCorrected("coasting with the computer off");

        // The same for a turn: the roll keys spin the ship up, and no wheel or jet takes the spin away again.
        rig.Fly(new PlayerControls { Roll = 1 }, 45);
        var drifting = LetGo(rig);
        var spin = rig.State.AngularVelocity.Length();
        Assert.True(spin > 0.05f, $"the roll keys turned the ship at {spin:0.000} rad/s");
        rig.Fly(default, 600);
        var kept = rig.State.AngularVelocity.Length();
        Assert.True(kept > spin * 0.98f, $"nothing stopped the turn: {kept:0.0000} of {spin:0.0000} rad/s");
        Assert.Equal(drifting, rig.State.Velocity);
        rig.AssertNeverCorrected("tumbling with the computer off");

        // Every key and the align button, boost too: all of it predicted to the snapshot.
        rig.Fly(new PlayerControls { Roll = -1 }, 45);
        rig.Fly(new PlayerControls { Forward = -1, Strafe = 1 }, 150);
        rig.Fly(new PlayerControls { Vertical = 1, Strafe = -1, Boost = true }, 150);
        rig.Fly(new PlayerControls { Align = true, Aim = rig.Aim(1.2f, 0.3f) }, 120);
        rig.Fly(new PlayerControls { Align = true, Aim = rig.Aim(-0.8f, -0.4f), Forward = 1, Boost = true }, 150);
        rig.Fly(default, 300);
        rig.AssertNeverCorrected("flying every key with the computer off");
        Assert.True(rig.State.Velocity.Length() > 1f, "and the ship is still under way");

        // On again: the computer takes the tumble and the drift away.
        Throw(rig, off: false);
        rig.Fly(default, 1500);
        Assert.True(rig.State.Velocity.Length() < 0.05f && rig.State.AngularVelocity.Length() < 0.005f,
            $"switched on again the computer stopped the ship: {rig.State.Velocity.Length():0.000} m/s, {rig.State.AngularVelocity.Length():0.0000} rad/s");
        rig.AssertNeverCorrected("after the computer came back on");
        Assert.Equal(0, rig.Contacts);
        output.WriteLine($"computer off and on again: {rig.Figures}");
    }

    [Fact]
    public void TheSwitchThrownInTheMiddleOfAManoeuvreTakesTheSameTickOnBothSides()
    {
        using var rig = new PartShipRig();
        rig.Fly(new PlayerControls { Forward = 1 }, 60);

        // Every stretch holds its keys across the switch: the client has flown some ticks on when a snapshot of the
        // tick the switch took effect in arrives, and what it replays has the bit where the pilot set it.
        var held = new[]
        {
            new PlayerControls { Forward = 1, Roll = 1 },
            new PlayerControls { Strafe = 1, Vertical = -1, Boost = true },
            new PlayerControls { Align = true, Aim = rig.Aim(1.9f, 0.4f), Forward = 1 },
            new PlayerControls { Forward = -1, Roll = -1, Boost = true },
            new PlayerControls { Align = true, Aim = rig.Aim(-2.4f, -0.2f), Strafe = -1 },
            default,
        };
        var off = false;
        var least = int.MaxValue;
        for (var round = 0; round < 18; round++)
        {
            var controls = held[round % held.Length];
            off = !off;
            controls.ToggleComputer = true;
            rig.Clients[0].Input.Submit(controls);
            // Uneven stretches, so the switch falls on every phase of the three-tick snapshot beat.
            for (var n = 0; n < 37 + round * 5; n++)
            {
                var seen = rig.LastCorrection.Count;
                rig.Step();
                if (rig.LastCorrection.Count != seen) least = Math.Min(least, rig.LastCorrection.Ahead);
            }

            Assert.Equal(off, rig.Snap().ComputerOff);
            rig.AssertNeverCorrected($"round {round}, the computer {(off ? "off" : "on")}");
        }

        Assert.True(least >= 3, $"the client flew {least} ticks ahead of the server all the while");
        Assert.True(rig.State.Velocity.Length() > 1f || rig.State.AngularVelocity.Length() > 0.01f, "the ship was flying");
        output.WriteLine($"eighteen switches in mid-manoeuvre, {least} ticks ahead at least: {rig.Figures}");
    }

    [Fact]
    public void WithAThrusterLostTheComputerBalancesAPushAndOffItThePushTurnsTheShip()
    {
        using var rig = new PartShipRig();
        var design = rig.Design;
        var thruster = PartShipSaveTests.PartOf(design, "thruster");

        // A fore thruster shot away: the pushes to one side are no longer about the centre of mass.
        Assert.True(rig.Hulls.BlockStates.Hit(rig.Info.BlockState, thruster, 1e9f));
        rig.Step(30);
        rig.Reset();

        // The computer on: it throttles the jets and leans on the wheel so the ship slides without turning.
        var strafe = 0f;
        var turned = 0f;
        foreach (var side in new[] { 1f, -1f })
        {
            rig.Fly(new PlayerControls { Strafe = side }, 120);
            strafe = Math.Max(strafe, rig.State.Velocity.Length());
            turned = Math.Max(turned, rig.State.AngularVelocity.Length());
            rig.Fly(default, 600);
        }

        Assert.True(strafe > 1f, $"the ship slid sideways at {strafe:0.0} m/s");
        Assert.True(turned < 0.02f, $"the computer balanced the push: {turned:0.0000} rad/s");
        rig.AssertNeverCorrected("sliding with the computer on and a thruster gone");

        // Off: the same keys fire every jet that faces that way in full, and the side that lacks one swings round.
        Throw(rig, off: true);
        var spun = 0f;
        foreach (var side in new[] { 1f, -1f })
        {
            rig.Fly(new PlayerControls { Strafe = side }, 120);
            spun = Math.Max(spun, rig.State.AngularVelocity.Length());
        }

        Assert.True(spun > 10f * Math.Max(turned, 0.002f), $"off the centre, the push turned the ship: {spun:0.0000} rad/s against {turned:0.0000}");
        rig.Fly(default, 300);
        rig.AssertNeverCorrected("sliding with the computer off and a thruster gone");
        output.WriteLine($"thruster lost: {turned:0.0000} rad/s with the computer on, {spun:0.0000} rad/s with it off; {rig.Figures}");
    }

    [Fact]
    public void AnOrderIsFlownByTheComputerWhateverThePilotsSwitchSays()
    {
        using var rig = new PartShipRig();
        Throw(rig, off: true);
        rig.Fly(new PlayerControls { Roll = 1 }, 30);
        rig.Fly(default, 30);
        Assert.True(rig.State.AngularVelocity.Length() > 0.03f, "the ship was left turning");

        // A move order, given by the pilot of this very ship: the autopilot flies it, with the computer, to the
        // place and stops it there. The pilot's switch is not thrown by it.
        var target = rig.State.Position + Vector3.Transform(new Vector3(30, -20, -350), rig.State.Orientation);
        rig.Clients[0].Input.IssueOrder(new HullOrder { Kind = OrderKind.MoveTo, Target = target });
        rig.Step(30);
        Assert.Equal(OrderKind.MoveTo, rig.Info.Order.Kind);
        var ticks = 30;
        for (; ticks < 9000 && rig.Info.Order.Kind == OrderKind.MoveTo; ticks++) rig.Step();
        var left = (rig.State.Position - target).Length;
        Assert.True(rig.Info.Order.Kind == OrderKind.None, $"the order was never done: {left:0.0} m left at {rig.State.Velocity.Length():0.00} m/s");
        Assert.True(left < 25, $"the ship arrived {left:0.0} m from where it was sent");
        Assert.True(rig.Snap().ComputerOff, "the pilot's switch is as it was left");
        rig.AssertNeverCorrected("under an order with the pilot's switch off");

        // The order done, the pilot has the ship again and the computer is off: a key's push stays.
        rig.Fly(new PlayerControls { Strafe = 1 }, 90);
        var pushed = LetGo(rig);
        rig.Fly(default, 300);
        Assert.Equal(pushed, rig.State.Velocity);
        Assert.True(pushed.Length() > 1f);
        rig.AssertNeverCorrected("after the order, the computer off again");
        output.WriteLine($"an order with the switch off took {ticks} ticks and ended {left:0.0} m off; {rig.Figures}");
    }

    [Fact]
    public void UnderAnOrderTheHullAndItsRecordSayTheComputerIsOnWhateverTheSwitch()
    {
        // Two players, each seeing the other's ship however far an order takes it (a ship of parts sees only its
        // proximity radius, raised here). The first throws the switch, then orders the ship about.
        using var files = new ContentCopy();
        files.Replace("rules/exploration.json", "\"proximityRadius\": 250", "\"proximityRadius\": 4000");
        using var rig = new PartShipRig(clients: 2, content: files.Load());
        Throw(rig, off: true);
        rig.Step(12);
        Assert.True(rig.Info.ComputerOff);
        Assert.True(RecordSaysOff(rig, 1));

        var target = rig.State.Position + Vector3.Transform(new Vector3(30, -20, -350), rig.State.Orientation);
        rig.Clients[0].Input.IssueOrder(new HullOrder { Kind = OrderKind.MoveTo, Target = target });
        for (var n = 0; n < 200 && rig.Info.Order.Kind != OrderKind.MoveTo; n++) rig.Step();
        Assert.Equal(OrderKind.MoveTo, rig.Info.Order.Kind);

        // While the order runs the hull is flown by the computer, and every record of it says so: past the first
        // records, which were written before the order.
        var checkedRecords = 0;
        for (var n = 0; n < 9000 && rig.Info.Order.Kind == OrderKind.MoveTo; n++)
        {
            Assert.False(rig.Info.ComputerOff, "the hull under an order");
            rig.Step();
            if (n >= 12 && rig.Info.Order.Kind == OrderKind.MoveTo)
            {
                Assert.False(RecordSaysOff(rig, 1), "a record of the hull under an order");
                checkedRecords++;
            }
        }

        Assert.Equal(OrderKind.None, rig.Info.Order.Kind);
        Assert.True(checkedRecords > 60, $"{checkedRecords} ticks under the order");

        // The order done, the pilot's switch is what the hull and its records say again.
        rig.Step(12);
        Assert.True(rig.Info.ComputerOff);
        Assert.True(RecordSaysOff(rig, 1));
    }

    // Whether a client's newest record of the first player's ship says its computer is off.
    private static bool RecordSaysOff(PartShipRig rig, int client)
    {
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var world = (ClientWorld)typeof(ClientSession).GetField("_world", Hidden)!.GetValue(rig.Clients[client])!;
        var remotes = (Array)typeof(ClientWorld).GetField("_remotes", Hidden)!.GetValue(world)!;
        var samples = (Array)typeof(ClientWorld).GetField("_samples", Hidden)!.GetValue(world)!;
        var perHull = (int)typeof(ClientWorld).GetField("SamplesPerHull", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        for (var i = 0; i < remotes.Length; i++)
        {
            var remote = remotes.GetValue(i)!;
            var type = remote.GetType();
            if (!(bool)type.GetField("Used")!.GetValue(remote)! || (uint)type.GetField("Id")!.GetValue(remote)! != rig.Own) continue;
            var sample = samples.GetValue(i * perHull + (int)type.GetField("Newest")!.GetValue(remote)!)!;
            return (bool)sample.GetType().GetField("ComputerOff")!.GetValue(sample)!;
        }

        throw new InvalidOperationException("the client has no record of the first player's ship");
    }

    [Fact]
    public void TheSwitchDoesNothingInAHullWithNoFlightComputerAndIsAsItWasLeftBackInTheShip()
    {
        using var rig = new PartShipRig();
        Throw(rig, off: true);

        // Out into the escape drone, a craft of one part flown with its computer on (HullDesign.ComputerSwitch): the
        // client says the computer is not off, and the key throws nothing there.
        rig.Clients[0].Input.RequestControl(0);
        for (var n = 0; n < 200 && !rig.Snap().OwnIsDrone; n++) rig.Step();
        Assert.True(rig.Snap().OwnIsDrone, "the client flies the drone");
        Assert.False(rig.Snap().ComputerOff);
        rig.Fly(Switch, 30);
        Assert.False(rig.Snap().ComputerOff);

        // Nobody flies the ship now, so nobody's switch is off: the server brings it to rest as it does any hull.
        rig.Step(900);
        Assert.True(rig.State.Velocity.Length() < 0.05f, $"left alone the ship came to rest: {rig.State.Velocity.Length():0.000} m/s");

        // Back in the ship the switch is where the pilot left it, the key in the drone having thrown nothing.
        rig.Clients[0].Input.RequestControl(rig.Own);
        for (var n = 0; n < 200 && (rig.Snap().OwnIsDrone || rig.Snap().OwnHull < 0 || rig.View().Id != rig.Own); n++) rig.Step();
        Assert.Equal(rig.Own, rig.View().Id);
        Assert.True(rig.Snap().ComputerOff);
        rig.Step(30);
        rig.Reset();
        rig.Fly(new PlayerControls { Forward = 1 }, 120);
        var pushed = LetGo(rig);
        Assert.True(pushed.Length() > 5f);
        rig.Fly(default, 300);
        Assert.Equal(pushed, rig.State.Velocity);
        rig.AssertNeverCorrected("back in the ship with the computer off");
    }

    [Fact]
    public void AnotherPlayersShipWithItsComputerOffTumblesOnInTheClientsCopyAsItDoesOnTheServer()
    {
        using var rig = new PartShipRig(clients: 2);
        var other = (int)(rig.View(1).Id & 0xFFFF);
        Assert.NotNull(rig.Field.Designs[rig.Hulls.Info(other).Design].Parts);
        var right = Vector3.Transform(Vector3.UnitX, rig.State.Orientation);
        rig.Hulls.State(other).Orientation = rig.State.Orientation;
        rig.Hulls.State(other).Position = rig.State.Position + right * 30f;
        rig.Hulls.State(other).Velocity = Vector3.Zero;
        rig.Hulls.State(other).AngularVelocity = Vector3.Zero;

        // The second pilot throws the switch and lets go. Each record of the ship says so, which is all the first
        // client has to go by: a copy flown on with the computer on would stop the tumble the server lets run.
        // The dampeners go off with it, for the second half: a client takes another player's ship to coast.
        rig.Clients[1].Input.Submit(new PlayerControls { ToggleComputer = true, ToggleDampeners = true });
        rig.Step(4);
        rig.Clients[1].Input.Submit(default);
        rig.Step(Lead + 30);
        Assert.True(rig.Snap(1).ComputerOff);
        Assert.True(rig.Hulls.Info(other).ComputerOff);
        Assert.False(rig.Info.ComputerOff);
        var burned = rig.Drain(other);
        Assert.True(burned > 1000, $"{burned:0} kg of fuel gone");

        var watch = new NearWatch(rig, other);
        var tumble = new Vector3(0.6f, 0.5f, -0.4f);
        rig.Hulls.State(other).Velocity = Vector3.Transform(new Vector3(0, 0.5f, -0.4f), rig.State.Orientation);
        rig.Hulls.State(other).AngularVelocity = tumble;
        watch.Skip(12);
        for (var n = 0; n < 240; n++) watch.Step();
        var spin = rig.Hulls.State(other).AngularVelocity.Length();
        Assert.True(spin > tumble.Length() * 0.5f, $"nothing stopped the tumble: {spin:0.000} rad/s of {tumble.Length():0.000}");
        watch.AssertAgreed("tumbling with the computer off", least: 200);
        output.WriteLine($"another player's part ship, computer off: {watch.Figures}; it still turns at {spin:0.000} rad/s");

        // Switched on again, the computer takes the tumble out though the dampeners stay off, and the copy with it.
        rig.Clients[1].Input.Submit(Switch);
        rig.Step(4);
        rig.Clients[1].Input.Submit(default);
        rig.Step(Lead);
        Assert.False(rig.Hulls.Info(other).ComputerOff);
        watch = new NearWatch(rig, other);
        for (var n = 0; n < 240; n++) watch.Step();
        Assert.True(rig.Hulls.State(other).AngularVelocity.Length() < spin * 0.5f, "the computer took the tumble out");
        watch.AssertAgreed("steadied by the computer again", least: 200);
        output.WriteLine($"and with it on again: {watch.Figures}");
    }

    [Fact]
    public void FlyingWithTheComputerOffTakesNoMemoryOnTheServerOrTheClient()
    {
        using var rig = new PartShipRig();
        Throw(rig, off: true, new PlayerControls { Forward = 1, Roll = 1 }, 240);
        rig.Clients[0].Input.Submit(new PlayerControls { Forward = 1, Strafe = 1, Roll = -1 });
        var probe = new AllocationProbe();
        for (var n = 0; n < 600; n++)
            while (probe.Measuring()) rig.Step();
        Assert.Equal(0, probe.Bytes);
        Assert.True(rig.Snap().ComputerOff);
        Assert.True(rig.State.Velocity.Length() > 20f, "the ship was flying all the while");
    }
}
