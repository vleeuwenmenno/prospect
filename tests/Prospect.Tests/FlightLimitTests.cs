using System.Numerics;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// The rated speed caps what thrust can add, and only the dampeners bleed speed above it: boosting, cooling and
/// boosting again cannot ratchet a hull past its limit, and with the dampeners off a fast hull keeps its speed.
/// </summary>
public sealed class FlightLimitTests
{
    private const float Epsilon = 1e-2f;

    private static readonly HullDesign Starter = GameContent.Load().Starter;
    private static readonly FlightParams Pod = Starter.Flight;

    /// <summary>The starter in a field of its own, as the server and a predicting client step it.</summary>
    private sealed class Ship : IDisposable
    {
        private readonly HullStore _hulls = new(1);
        private readonly HullField _field;

        internal Ship(float speed)
        {
            _field = new HullField(_hulls, [Starter]);
            _hulls.Create(1, 0, Starter, Double3.Zero);
            State.Velocity = State.Forward * speed;
        }

        internal ref HullState State => ref _hulls.State(0);

        /// <summary>
        /// Steps the hull, topping up the energy and the tanks each tick, so neither the battery nor the mass of the
        /// fuel burnt (a lighter ship is rated faster) decides the outcome.
        /// </summary>
        internal void Fly(in FlightInput input, int ticks, bool refill = true)
        {
            for (var i = 0; i < ticks; i++)
            {
                if (refill)
                {
                    State.Energy = _hulls.Flight(0).EnergyStorage;
                    var levels = _hulls.BlockStates.TankLevels(_hulls.Info(0).BlockState);
                    for (var t = 0; t < levels.Length; t++) levels[t] = Starter.Drives!.Tanks[t].Capacity;
                    State.Fuel = TankFuel.Total(levels, Starter.Tanks);
                }

                _field.BeginRound();
                _field.Step(0, input);
            }
        }

        public void Dispose() => _hulls.Dispose();
    }

    [Fact]
    public void RepeatedBoostAndCoolCyclesNeverPassTheBoostLimit()
    {
        using var ship = new Ship(Pod.MaxSpeed);
        ref var state = ref ship.State;
        var fastest = 0f;
        var boosted = false;
        for (var i = 0; i < 60 * 60; i++)
        {
            ship.Fly(new FlightInput { Forward = 127, Boost = true }, 1);
            boosted |= state.Boosting;
            fastest = Math.Max(fastest, state.Velocity.Length());
        }

        Assert.True(boosted);
        Assert.True(fastest > Pod.MaxSpeed * 1.1f, $"boost never raised the speed: {fastest}");
        Assert.True(fastest <= Pod.BoostMaxSpeed + Epsilon, $"{fastest} passed {Pod.BoostMaxSpeed}");
    }

    [Fact]
    public void ThrustAddsNothingWhileAboveTheLimitAndTheDampenersAreOff()
    {
        using var ship = new Ship(Pod.BoostMaxSpeed);
        ref var state = ref ship.State;
        var before = state.Velocity.Length();
        ship.Fly(new FlightInput { Forward = 127 }, 60 * 30);
        Assert.Equal(before, state.Velocity.Length(), 1);
    }

    [Fact]
    public void WithTheDampenersOffAHullKeepsItsSpeed()
    {
        using var ship = new Ship(Pod.BoostMaxSpeed * 1.5f);
        ref var state = ref ship.State;
        var before = state.Velocity.Length();
        ship.Fly(default, 60 * 30);
        Assert.Equal(before, state.Velocity.Length(), 2);
    }

    [Fact]
    public void WithTheDampenersOnTheExcessShedsToTheRatedSpeed()
    {
        using var ship = new Ship(Pod.BoostMaxSpeed);
        ref var state = ref ship.State;
        var input = new FlightInput { Dampeners = true, Forward = 127 };
        var last = state.Velocity.Length();
        for (var i = 0; i < 60 * 120 && state.Velocity.Length() > Pod.MaxSpeed + Epsilon; i++)
        {
            ship.Fly(input, 1);
            var now = state.Velocity.Length();
            Assert.True(now <= last + Epsilon, "speed rose while shedding");
            last = now;
        }

        Assert.Equal(Pod.MaxSpeed, state.Velocity.Length(), 1);
    }

    [Fact]
    public void SidewaysThrustAboveTheLimitTurnsTheVelocityWithoutRaisingItsSpeed()
    {
        using var ship = new Ship(Pod.BoostMaxSpeed);
        ref var state = ref ship.State;
        var before = state.Velocity.Length();
        ship.Fly(new FlightInput { Strafe = 127 }, 60 * 20);
        Assert.True(state.Velocity.Length() <= before + Epsilon);
        Assert.True(Vector3.Dot(Vector3.Normalize(state.Velocity), state.Forward) < 0.99f, "the velocity never turned");
        Assert.True(state.Velocity.X > 1f, "the hull did not move toward the strafe side");
    }

    [Fact]
    public void RestStaysAtRest()
    {
        using var ship = new Ship(0);
        ref var state = ref ship.State;
        ship.Fly(new FlightInput { Dampeners = true }, 60);
        Assert.Equal(Vector3.Zero, state.Velocity);
        ship.Fly(default, 60);
        Assert.Equal(Vector3.Zero, state.Velocity);
    }
}
