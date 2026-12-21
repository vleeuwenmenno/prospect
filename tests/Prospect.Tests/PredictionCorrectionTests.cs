using System.Numerics;
using System.Reflection;
using Prospect.Engine.IO;
using Prospect.Engine.Net;
using Prospect.Engine.Time;
using Prospect.Game.Client;
using Prospect.Game.Protocol;
using Prospect.Game.Server;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// What each snapshot corrects of the flown hull, on the shipped ship, through a real server and a real predicting
/// client ticked by hand. A hull that touches nothing is predicted exactly, whatever it does and carries: every
/// snapshot must find the client where the server is.
/// </summary>
public sealed class PredictionCorrectionTests
{
    private static readonly GameContent Shipped = GameContent.Load();

    // What counts as agreement: metres, radians, metres a second and radians a second. Positions are doubles on both
    // sides and velocities floats, so a hull that is predicted exactly differs by rounding in the last place only.
    private const float Metres = 1e-4f, Radians = 1e-4f, MetresPerSecond = 1e-3f, RadiansPerSecond = 1e-4f;

    /// <summary>A server and one client on an in-process link, ticked by hand, with every snapshot's correction kept.</summary>
    private sealed class Rig : IDisposable
    {
        internal readonly ServerHost Server;
        internal readonly ClientSession Client;
        internal readonly HullStore Hulls;
        internal readonly int Slot;
        internal readonly uint Own;
        private readonly ClientWorld _world;
        private readonly ManualTime _clock = new();
        private readonly LoopbackLink _link = new();
        private long _tick, _seen;
        private Double3 _before, _earlier;
        private int _placed;

        /// <summary>Snapshots reconciled since <see cref="Reset"/>, and how many of them moved the hull.</summary>
        internal int Snapshots, Corrected;

        /// <summary>The largest correction since <see cref="Reset"/>, a figure each.</summary>
        internal float Position, Angle, Velocity, Spin, Energy;

        /// <summary>Contacts between the flown hull and another hull since <see cref="Reset"/>.</summary>
        internal int Contacts;

        /// <summary>Ticks in which the server moved the flown hull over two centimetres off an even path, and the furthest.</summary>
        internal int Jolts;

        /// <inheritdoc cref="Jolts" />
        internal float Jolt;

        internal Rig(bool overRock = false, string? ship = null)
        {
            // The Starter, or the shipped example named: the Miner for mining, the Surveyor for drones.
            var content = ship is null ? Shipped : GameContent.Load(AppPaths.Content(), ship);
            var first = ship is null ? FirstShipChoice.Starter : FirstShipChoice.Example;
            var config = overRock
                ? new ServerConfig { MaxPlayers = 1, Clock = _clock, ScriptedRockScrapeRadius = 100, ScriptedRockScrapeStandoff = 25, FirstShip = first }
                : new ServerConfig { MaxPlayers = 1, Clock = _clock, FirstShip = first };
            Server = new ServerHost(config, content, [_link.Server]);
            Client = new ClientSession(_link.Client, content, "Pilot", clock: _clock);
            _world = (ClientWorld)typeof(ClientSession).GetField("_world", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Client)!;
            Hulls = MiningFixtures.Field<HullStore>(Server, "_hulls");
            for (var n = 0; n < 4000 && !(Snap().OwnHull >= 0 && Snap().Hulls[Snap().OwnHull].Id != 0); n++)
            {
                Step();
                Thread.Sleep(1);
            }

            Assert.True(Snap().OwnHull >= 0, "the client was given a hull");
            Own = Snap().Hulls[Snap().OwnHull].Id;
            Slot = (int)(Own & 0xFFFF);
            var field = MiningFixtures.Field<HullField>(Server, "_field");
            var remember = field.ContactObserved;
            field.ContactObserved = (a, b, tick) =>
            {
                if (a == Slot || b == Slot) Contacts++;
                remember?.Invoke(a, b, tick);
            };

            // The scripted placement over the rock happens two seconds in; everything has settled a second later.
            Step(overRock ? 210 : 120);
            Reset();
        }

        internal SessionSnapshot Snap() => Client.AcquireSnapshot();

        internal ref HullState State => ref Hulls.State(Slot);

        internal ref HullInfo Info => ref Hulls.Info(Slot);

        internal void Step(int count = 1)
        {
            for (var n = 0; n < count; n++)
            {
                _clock.Advance(ManualTime.Tick);
                ((ITickHandler)Server).Tick(_tick);
                ((ITickHandler)Client).Tick(_tick);
                _tick++;
                if (Own == 0) continue;

                var correction = _world.LastCorrection;
                if (correction.Count != _seen)
                {
                    _seen = correction.Count;
                    Snapshots++;
                    if (correction.Position > Metres || correction.Angle > Radians || correction.Velocity > MetresPerSecond || correction.Spin > RadiansPerSecond)
                        Corrected++;
                    Position = Math.Max(Position, correction.Position);
                    Angle = Math.Max(Angle, correction.Angle);
                    Velocity = Math.Max(Velocity, correction.Velocity);
                    Spin = Math.Max(Spin, correction.Spin);
                    Energy = Math.Max(Energy, correction.Energy);
                }

                // The second difference of the server's own place for the hull: a twentieth of a metre a tick is more
                // than the ship's thrust can make of it, so anything above was a contact moving the hull.
                var place = State.Position;
                if (_placed >= 2)
                {
                    var uneven = (place.RelativeTo(_before) - _before.RelativeTo(_earlier)).Length();
                    Jolt = Math.Max(Jolt, uneven);
                    if (uneven > 0.02f) Jolts++;
                }

                _earlier = _before;
                _before = place;
                _placed++;
            }
        }

        /// <summary>The server goes on alone for a number of ticks, as it does while the client's thread is held up.</summary>
        internal void Stall(int ticks)
        {
            for (var n = 0; n < ticks; n++)
            {
                _clock.Advance(ManualTime.Tick);
                ((ITickHandler)Server).Tick(_tick++);
            }
        }

        /// <summary>The peak the overlay shows as "PREDICT OFF BY".</summary>
        internal float Shown => _world.PredictionError;

        /// <summary>Holds these controls for a number of ticks.</summary>
        internal void Fly(PlayerControls controls, int ticks)
        {
            Client.Input.Submit(controls);
            Step(ticks);
        }

        /// <summary>A direction this far to the right of and above the hull's nose, in radians.</summary>
        internal Vector3 Aim(float right, float up) =>
            Vector3.Transform(Vector3.Transform(-Vector3.UnitZ, Quaternion.CreateFromYawPitchRoll(-right, up, 0)), State.Orientation);

        /// <summary>Fires group 1 as the pilot's camera would aim it, behind and above the hull and looking along its nose; zero groups lets go.</summary>
        internal void Fire(bool on)
        {
            var camera = Vector3.Transform(new Vector3(0, 6, 22), State.Orientation);
            Client.Input.AimLasers(Own, on ? ActionGroups.Bit(1) : (ushort)0, camera, Vector3.Transform(-Vector3.UnitZ, State.Orientation));
        }

        internal double OreAboard()
        {
            var kilograms = 0.0;
            foreach (var bin in Hulls.BlockStates.Bins(Info.BlockState)) kilograms += bin.Kg;
            return kilograms;
        }

        internal void Reset()
        {
            Snapshots = Corrected = Contacts = Jolts = 0;
            Position = Angle = Velocity = Spin = Energy = Jolt = 0;
            _placed = 0;
            _seen = _world.LastCorrection.Count;
        }

        internal string Figures =>
            $"{Corrected} of {Snapshots} snapshots corrected the hull (at most {Position:0.0000} m, {Angle * 180 / MathF.PI:0.0000} deg, {Velocity:0.0000} m/s, {Spin:0.0000} rad/s; battery {Energy:0.00} MJ)";

        internal void AssertNeverCorrected(string when)
        {
            Assert.True(Snapshots > 0, $"{when}: no snapshot was reconciled");
            Assert.True(Corrected == 0, $"{when}: {Figures}");
        }

        public void Dispose()
        {
            Client.Dispose();
            Server.Dispose();
            _link.Dispose();
        }
    }

    [Fact]
    public void AShipThatTouchesNothingIsNeverCorrectedAtRestUnderThrustOrTurning()
    {
        using var rig = new Rig();

        // Short legs there and back, so the ship stays in the open space it starts in.
        rig.Fly(default, 300);
        rig.AssertNeverCorrected("at rest");
        rig.Fly(new PlayerControls { Forward = 1 }, 180);
        rig.Fly(default, 300);
        rig.Fly(new PlayerControls { Forward = -1 }, 180);
        rig.Fly(default, 300);
        rig.AssertNeverCorrected("forward, back and braking");
        rig.Fly(new PlayerControls { Forward = 1, Boost = true }, 120);
        rig.Fly(new PlayerControls { Forward = -1, Boost = true }, 120);
        rig.Fly(default, 420);
        rig.AssertNeverCorrected("boosting");
        rig.Fly(new PlayerControls { Strafe = 1 }, 150);
        rig.Fly(new PlayerControls { Strafe = -1 }, 150);
        rig.Fly(new PlayerControls { Vertical = 1 }, 150);
        rig.Fly(new PlayerControls { Vertical = -1 }, 150);
        rig.Fly(default, 300);
        rig.AssertNeverCorrected("sideways, up and down");
        rig.Fly(new PlayerControls { Roll = 1 }, 150);
        rig.Fly(new PlayerControls { Align = true, Aim = rig.Aim(1.2f, 0.3f) }, 240);
        rig.Fly(new PlayerControls { Align = true, Aim = rig.Aim(-2.2f, -0.4f), Forward = 1 }, 180);
        rig.Fly(new PlayerControls { Align = true, Aim = rig.Aim(3f, 0.2f), Forward = 1 }, 180);
        rig.Fly(default, 360);
        rig.AssertNeverCorrected("rolling and swinging onto the view");
        Assert.Equal(0, rig.Contacts);
    }

    [Fact]
    public void MiningToOverheatWithOreComingAboardNeverCorrectsThePose()
    {
        using var rig = new Rig(overRock: true, GameContent.MiningShipKey);
        var mass = rig.Hulls.Flight(rig.Slot).Mass;
        rig.Fire(true);
        var overheated = false;
        for (var n = 0; n < 3000; n++)
        {
            rig.Step();
            overheated |= rig.Info.Lasers.Locked != 0;
        }

        // All of it happened: the lasers shut down hot and the beams brought ore aboard. The Miner's reactor pays
        // for its lasers, so its battery never runs flat; the wait for power is held through a predicting client by
        // LaserHeatTests.
        Assert.True(overheated, "a laser overheated");
        Assert.True(rig.OreAboard() > 1000, $"the bins hold {rig.OreAboard():0} kg");
        Assert.True(rig.Hulls.Flight(rig.Slot).Mass > mass + 1f, "the ore is part of what the hull weighs");
        rig.AssertNeverCorrected("mining at rest");

        // The battery is predicted from the beams and the chunks the client was last told of: near, never exact.
        Assert.True(rig.Energy < 1.5f, $"the battery was corrected by {rig.Energy:0.00} MJ");

        // With the ore aboard the hull is heavier and its centre of mass has moved: it still flies as predicted.
        // Chunks still drift near, and a beam takes one in as the hull moves: the snapshot of the tick a chunk lands
        // under way turns the hull by a few thousandths of a degree (AGENTS.md, "Mining on a ship of parts"), and
        // nothing more.
        rig.Fire(false);
        rig.Reset();
        rig.Fly(new PlayerControls { Forward = -1 }, 180);
        rig.Fly(new PlayerControls { Roll = 1 }, 120);
        rig.Fly(new PlayerControls { Strafe = 1, Align = true, Aim = rig.Aim(1f, 0.4f) }, 240);
        rig.Fly(default, 360);
        Assert.True(rig.Snapshots > 0, "no snapshot was reconciled under way");
        Assert.True(rig.Position < 0.001f && rig.Angle < 0.01f * MathF.PI / 180, $"flying with ore aboard: {rig.Figures}");
        Assert.Equal(0, rig.Contacts);
    }

    [Fact]
    public void DronesHoldingStationAreNotStruckInOrdinaryFlight()
    {
        using var rig = new Rig(ship: GameContent.SurveyShipKey);
        rig.Client.Input.LaunchDrones(rig.Own, 3);
        rig.Step(600);
        Assert.Equal(4, rig.Hulls.Count);
        rig.Reset();

        rig.Fly(new PlayerControls { Forward = 1 }, 180);
        rig.Fly(default, 300);
        rig.Fly(new PlayerControls { Forward = -1 }, 180);
        rig.Fly(default, 300);
        rig.Fly(new PlayerControls { Strafe = 1 }, 150);
        rig.Fly(new PlayerControls { Strafe = -1 }, 150);
        rig.Fly(new PlayerControls { Vertical = 1 }, 150);
        rig.Fly(new PlayerControls { Vertical = -1 }, 150);
        rig.Fly(default, 300);
        rig.Fly(new PlayerControls { Align = true, Aim = rig.Aim(1.2f, 0.3f), Forward = 1 }, 240);
        rig.Fly(new PlayerControls { Align = true, Aim = rig.Aim(-2.2f, -0.2f), Forward = 1 }, 240);
        rig.Fly(default, 420);
        Assert.Equal(0, rig.Contacts);
        rig.AssertNeverCorrected("flying with drones holding station");
    }

    /// <summary>A battery that cracks holds less for the pilot's client too, from the first snapshot that tells it so.</summary>
    [Fact]
    public void AClientNeverShowsMoreChargeThanItsCrackedBatteryHolds()
    {
        using var rig = new Rig();
        var design = rig.Snap().Content.Starter;
        var full = rig.Snap().Hulls[rig.Snap().OwnHull].Energy;
        for (var part = 0; part < design.BlockCount; part++)
            rig.Hulls.BlockStates.Hit(rig.Info.BlockState, part, design.IntactHitPoints[part] * 0.6f);
        rig.State.Hull = (float)rig.Hulls.BlockStates.HitTotal(rig.Info.BlockState);
        MiningFixtures.Field<HullField>(rig.Server, "_field").ReadPartFigures(rig.Slot);
        var least = full;
        for (var n = 0; n < 120; n++)
        {
            rig.Step();
            var own = rig.Snap().Hulls[rig.Snap().OwnHull];
            Assert.True(own.Energy <= own.Stats.EnergyStorage, $"tick {n}: {own.Energy} of {own.Stats.EnergyStorage} MJ");
            least = Math.Min(least, own.Stats.EnergyStorage);
        }

        Assert.True(least < full);
    }

    /// <summary>
    /// A client that is held up finds snapshots ahead of what it predicted. The ticks it missed are flown before the two
    /// are held against each other, so a stall is no correction: not at full thrust, not in a turn, and not in the
    /// tunnel, where a hull goes 667 m in a tick and that gap was taken for a fault and bled off the drawn hull.
    /// </summary>
    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(12)]
    [InlineData(60)]
    public void AStalledClientIsHeldAgainstTheSameTick(int ticks)
    {
        using var rig = new Rig();
        rig.Fly(new PlayerControls { Forward = 1, Boost = true, Align = true, Aim = rig.Aim(2f, 0.4f) }, 90);
        rig.AssertNeverCorrected("before the stall");
        rig.Stall(ticks);
        rig.Step(30);
        rig.AssertNeverCorrected("a stall at full thrust");

        rig.Fly(default, 600);
        var galaxy = rig.Snap().Galaxy!;
        rig.Client.Input.IssueOrder(new HullOrder { Kind = OrderKind.Jump, Target = galaxy.CenterOf(galaxy.SectorOf(rig.State.Position)) + new Double3(80_000, 0, -80_000) });
        for (var n = 0; n < 3000 && rig.State.Jump != JumpPhase.Tunnel; n++) rig.Step();
        Assert.Equal(JumpPhase.Tunnel, rig.State.Jump);
        rig.Step(20);
        rig.AssertNeverCorrected("before the stall in the tunnel");
        rig.Stall(ticks);
        rig.Step();
        Assert.Equal(JumpPhase.Tunnel, rig.State.Jump);
        rig.Step(30);
        rig.AssertNeverCorrected("a stall in the tunnel");
        Assert.True(rig.Shown < 0.05f, $"the overlay shows {rig.Shown} m");
        for (var n = 0; n < 1500 && rig.State.Jump != JumpPhase.None; n++) rig.Step();
        rig.Step(60);
        rig.AssertNeverCorrected("the arrival");
    }

    /// <summary>
    /// A client told nothing for longer than the hulls nearby are something to run into takes the server's word. Flown
    /// on for the second it missed, a drone that had stopped long ago was met here and drawn metres off; and flying a
    /// fleet on for four seconds held the tick up for half a second.
    /// </summary>
    [Theory]
    [InlineData(2, 60)]
    [InlineData(2, 13)]
    [InlineData(64, 255)]
    public void ALongSilenceFliesNothingOnAndIsNoCorrection(int hulls, int silence)
    {
        using var told = new Told();
        told.Snapshot(100, hulls, (i, state) => state with { Position = new Double3(i * -5, 0, 0), Velocity = i == 1 ? Vector3.UnitX * 10 : default });
        var compared = told.World.LastCorrection.Count;
        told.Snapshot(100 + silence, hulls, (i, state) => state with { Position = new Double3(i * -5 + (i == 1 ? 3 : 0), 0, 0) });
        Assert.Equal(compared, told.World.LastCorrection.Count);
        Assert.Equal(0f, told.World.PredictionError);
        Assert.Equal(Double3.Zero, told.Shown);
    }

    /// <summary>
    /// A hull nearby that lost a part while the client missed a few ticks is told of where it is after them. It is flown
    /// there once and not on from there: passing this close it met the player's hull in a tick that has not come yet.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AHullThatLostAPartInTheMissedTicksIsNotFlownThroughThemTwice(bool loses)
    {
        using var told = new Told();
        const float Speed = 40;
        told.Snapshot(100, 2, At(-3 - 12 * Speed / 60), starter: 1);
        told.Snapshot(103, 2, At(-3 - 9 * Speed / 60), starter: 1);
        var compared = told.World.LastCorrection.Count;
        told.Snapshot(112, 2, At(-3), starter: 1, lost: loses);
        Assert.Equal(compared + 1, told.World.LastCorrection.Count);
        Assert.Equal(0f, told.World.LastCorrection.Position);
        Assert.Equal(0f, told.World.LastCorrection.Velocity);

        static Func<int, HullState, HullState> At(float x) => (i, state) => i == 0 ? state : state with { Position = new Double3(x, 0, 0), Velocity = Vector3.UnitX * Speed };
    }

    /// <summary>A client's world that is told snapshots by hand and never ticks in between: a client that is held up.</summary>
    private sealed class Told : IDisposable
    {
        private readonly SessionSnapshot _views;

        internal Told()
        {
            World = new ClientWorld(Shipped);
            World.SetPlayer(1);
            World.SetOwnHull(1 << 16);
            _views = new SessionSnapshot(Shipped);
        }

        internal ClientWorld World { get; }

        /// <summary>Where the player's hull is drawn.</summary>
        internal Double3 Shown { get; private set; }

        internal void Snapshot(long tick, int hulls, Func<int, HullState, HullState> place, int starter = -1, bool lost = false)
        {
            var writer = new NetWriter(new byte[SnapshotHeader.MaxSnapshotBytes]);
            new SnapshotHeader { ServerTick = tick, OwnHull = 1 << 16, HullCount = (byte)hulls }.Write(ref writer);
            for (var i = 0; i < hulls; i++)
            {
                var design = i == starter ? Shipped.StarterDesign : Shipped.DroneDesign;
                var record = new HullRecord
                {
                    Id = (uint)(1 << 16 | i),
                    Owner = (uint)(i + 1),
                    Design = (byte)design,
                    HasHealth = true,
                    ComputerOff = i > 0,
                    State = place(i, HullState.Spawn(default, Shipped.Designs[design].Flight)),
                };
                if (i == starter && lost)
                {
                    record.Revision = 1;
                    record.LossCount = 1;
                    record.Losses[0] = Shipped.Designs[design].BlockCount - 1;
                }

                record.Write(ref writer);
            }

            var reader = new NetReader(writer.Written[1..]);
            World.OnSnapshot(ref reader, tick);
            World.BuildViews(_views.Hulls, _views.BlockWords, _views.OwnTanks, tick, tick, out var own);
            Shown = _views.Hulls[own].Position;
        }

        public void Dispose() => World.Dispose();
    }
}
