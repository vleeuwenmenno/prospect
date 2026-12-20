using System.Numerics;
using Prospect.Engine.Net;
using Prospect.Engine.Time;
using Prospect.Game.Client;
using Prospect.Game.Server;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// A started jump is ended by halt and nothing else: not by boost pressed, held, tapped or let go, not by thrust.
/// The shared step ignores the pilot's input while the drive works, and <see cref="HullSim.InputEndsOrder"/> is the one
/// place that decides whether input cancels an order, for the server's records and the client's prediction alike.
/// </summary>
public sealed class JumpInputTests
{
    private static readonly GameContent Content = GameContent.Load();
    private static readonly Double3 Origin = new(1e12, -1e12, 1e12);

    /// <summary>Boost pressed, held, let go, tapped and let go, then each kind of thrust, over twelve ticks.</summary>
    private static FlightInput Pattern(int tick) => (tick % 12) switch
    {
        0 or 1 or 2 or 3 => new FlightInput { Boost = true, Dampeners = true },
        4 or 5 => new FlightInput { Dampeners = true },
        6 => new FlightInput { Boost = true },
        7 => default,
        8 => new FlightInput { Forward = 127, Boost = true },
        9 => new FlightInput { Strafe = -127, Vertical = 127 },
        10 => new FlightInput { Roll = 127, Forward = -127 },
        _ => new FlightInput { Yaw = 127, Pitch = -127, Boost = true },
    };

    /// <summary>The starter in a field of its own, as the server steps it, with its order.</summary>
    private sealed class Jumper : IDisposable
    {
        private readonly HullStore _hulls = new(1);
        private readonly HullField _field;

        internal Jumper()
        {
            _field = new HullField(_hulls, [Content.Starter]);
            _hulls.Create(1, 0, Content.Starter, Origin);
        }

        internal ref HullState State => ref _hulls.State(0);
        internal ref HullOrder Order => ref _hulls.Info(0).Order;

        internal void Step(in FlightInput input)
        {
            _field.BeginRound();
            _field.Step(0, input);
        }

        public void Dispose() => _hulls.Dispose();
    }

    /// <summary>A hull partway through the given jump stage, with its order. Align takes a target behind the nose.</summary>
    private static Jumper InStage(JumpPhase stage)
    {
        var hull = new Jumper();
        hull.Order = new HullOrder { Kind = OrderKind.Jump, Target = Origin + new Double3(0, 0, stage == JumpPhase.Align ? 100000 : -100000) };
        var guard = 0;
        while (hull.State.Jump != stage && guard++ < 20000)
            hull.Step(default);
        Assert.Equal(stage, hull.State.Jump);
        // A few ticks into it, so there is progress to lose.
        for (var i = 0; i < 5 && hull.State.Jump == stage; i++)
            hull.Step(default);
        Assert.Equal(stage, hull.State.Jump);
        return hull;
    }

    [Theory]
    [InlineData(JumpPhase.Align)]
    [InlineData(JumpPhase.Charge)]
    [InlineData(JumpPhase.Tunnel)]
    [InlineData(JumpPhase.Arrive)]
    public void BoostAndThrustPressedHeldTappedAndLetGoChangeNothingOfAJumpInAnyStage(JumpPhase stage)
    {
        using var quiet = InStage(stage);
        using var input = InStage(stage);
        var ticks = 0;
        while (quiet.State.Jump == stage && ticks < 4000)
        {
            var pilot = Pattern(ticks);
            Assert.False(HullSim.InputEndsOrder(input.Order, pilot));
            input.Step(pilot);
            quiet.Step(default);
            Assert.Equal(quiet.State.Jump, input.State.Jump);
            Assert.Equal(quiet.State.JumpTimer, input.State.JumpTimer);
            Assert.Equal(quiet.State.JumpCalculation, input.State.JumpCalculation);
            Assert.Equal(quiet.State.JumpTunnelElapsed, input.State.JumpTunnelElapsed);
            Assert.Equal(quiet.Order.Kind, input.Order.Kind);
            Assert.Equal(quiet.Order.Target, input.Order.Target);
            // Once the hull is out of the drive's hands (arrival) the pilot flies it again; before that nothing moves it.
            if (stage != JumpPhase.Arrive)
                Assert.Equal(quiet.State.Position, input.State.Position);
            ticks++;
        }

        Assert.True(ticks > 0);
        Assert.NotEqual(stage, quiet.State.Jump);
    }

    [Fact]
    public void ThePatternFromTheOrderOnMovesThroughTransitToTheTarget()
    {
        using var hull = new Jumper();
        var target = Origin + new Double3(0, 0, -100000);
        hull.Order = new HullOrder { Kind = OrderKind.Jump, Target = target };
        var entered = false;
        for (var i = 0; i < 20000 && !entered; i++)
        {
            hull.Step(Pattern(i));
            entered = hull.State.Jump == JumpPhase.Tunnel;
        }

        Assert.True(entered);
        Assert.NotEqual(target, hull.State.Position);
        while (hull.State.Jump == JumpPhase.Tunnel) hull.Step(default);
        Assert.Equal(target, hull.State.Position);
    }

    [Theory]
    [InlineData(JumpPhase.Align)]
    [InlineData(JumpPhase.Charge)]
    public void AnExplicitCancelEndsAJumpBeforeTheDriveFiresAndLosesTheCharge(JumpPhase stage)
    {
        using var hull = InStage(stage);
        HullSim.SetOrder(ref hull.State, ref hull.Order, default);
        hull.Step(default);
        Assert.Equal(JumpPhase.None, hull.State.Jump);
        Assert.Equal(OrderKind.None, hull.Order.Kind);
        Assert.Equal(0f, hull.State.JumpCalculation);
        Assert.Equal(0f, hull.State.JumpTimer);
    }

    [Fact]
    public void ACancelOnceTheHullIsInTheTunnelCannotBringItBack()
    {
        using var hull = InStage(JumpPhase.Tunnel);
        var target = hull.Order.Target;
        HullSim.SetOrder(ref hull.State, ref hull.Order, default);
        var ticks = 0;
        while (hull.State.Jump == JumpPhase.Tunnel && ticks++ < 4000)
            hull.Step(default);
        Assert.Equal(JumpPhase.Arrive, hull.State.Jump);
        Assert.Equal(target, hull.State.Position);
    }

    [Theory]
    [InlineData(OrderKind.Jump, 0, 0, 0, 0, false)]
    [InlineData(OrderKind.Jump, 127, 127, 127, 127, false)]
    [InlineData(OrderKind.None, 127, 127, 127, 127, false)]
    [InlineData(OrderKind.MoveTo, 0, 0, 0, 0, false)]
    [InlineData(OrderKind.MoveTo, 1, 0, 0, 0, true)]
    [InlineData(OrderKind.MoveTo, 0, 1, 0, 0, true)]
    [InlineData(OrderKind.MoveTo, 0, 0, -1, 0, true)]
    [InlineData(OrderKind.MoveTo, 0, 0, 0, 1, true)]
    public void OnlyAMoveOrderIsEndedByTheControls(OrderKind kind, int strafe, int vertical, int forward, int roll, bool ends)
    {
        var input = new FlightInput { Strafe = (sbyte)strafe, Vertical = (sbyte)vertical, Forward = (sbyte)forward, Roll = (sbyte)roll };
        Assert.Equal(ends, HullSim.InputEndsOrder(new HullOrder { Kind = kind }, input));
        // Boost, pitch and yaw were never the pilot taking the controls.
        Assert.False(HullSim.InputEndsOrder(new HullOrder { Kind = kind }, new FlightInput { Boost = true, Pitch = 127, Yaw = 127 }));
    }

    /// <summary>
    /// A real server and client: the pilot's controls change every tick (boost every way, thrust on every axis) from
    /// the order to the landing, and the server and the prediction keep the jump: the order stands, the calculation
    /// never goes back, the hull lands on the target. Then halt, sent as an order, does cancel.
    /// </summary>
    [Fact]
    public void ControlsThroughoutAJumpNeverCancelItOnTheServerOrInPredictionAndHaltDoes()
    {
        using var link = new LoopbackLink();
        using var server = new ServerHost(new ServerConfig { MaxPlayers = 1, FirstShip = FirstShipChoice.Starter }, Content, link.Server);
        using var client = new ClientSession(link.Client, Content, "Pilot");
        long tick = 0;
        void Step(int i)
        {
            var pilot = Pattern(i);
            client.Input.Submit(new PlayerControls
            {
                Boost = pilot.Boost,
                Strafe = pilot.Strafe / 127f,
                Vertical = pilot.Vertical / 127f,
                Forward = pilot.Forward / 127f,
                Roll = pilot.Roll / 127f,
            });
            ((ITickHandler)server).Tick(tick++);
            ((ITickHandler)client).Tick(0);
        }
        HullView Own()
        {
            var view = client.AcquireSnapshot();
            return view.Hulls[view.OwnHull];
        }

        for (var i = 0; i < 10; i++) Step(0);
        var own = Own();
        var nose = Vector3.Transform(-Vector3.UnitZ, own.Orientation);
        var target = own.Position + nose * 200000f;
        client.Input.IssueOrder(new HullOrder { Kind = OrderKind.Jump, Target = target });

        var calculation = 0f;
        var tunnel = false;
        var started = false;
        for (var i = 0; i < TickLoop.SimulationHz * 90; i++)
        {
            Step(i);
            own = Own();
            started |= own.Jump != JumpPhase.None;
            if (started && own.Jump == JumpPhase.None)
                break;
            tunnel |= own.Jump == JumpPhase.Tunnel;
            if (own.Jump is JumpPhase.Align or JumpPhase.Charge)
            {
                Assert.Equal(OrderKind.Jump, own.Order.Kind);
                Assert.True(own.JumpCalculation >= calculation, $"tick {i}: calculation went from {calculation} to {own.JumpCalculation}");
                calculation = own.JumpCalculation;
            }
        }

        Assert.True(tunnel);
        Assert.True(Own().Position.RelativeTo(target).Length() < 1f);

        // Explicit cancel: a second jump, halted with the same controls still changing.
        var second = Own().Position + Vector3.Transform(-Vector3.UnitZ, Own().Orientation) * 200000f;
        client.Input.IssueOrder(new HullOrder { Kind = OrderKind.Jump, Target = second });
        for (var i = 0; i < TickLoop.SimulationHz * 3; i++)
            Step(i);
        Assert.Equal(JumpPhase.Charge, Own().Jump);
        client.Input.IssueOrder(default);
        for (var i = 0; i < 20; i++)
            Step(i);
        Assert.Equal(JumpPhase.None, Own().Jump);
        Assert.Equal(OrderKind.None, Own().Order.Kind);
        Assert.Equal(0f, Own().JumpCalculation);
    }
}
