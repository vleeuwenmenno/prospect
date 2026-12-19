using System.Numerics;
using System.Reflection;
using Prospect.Engine.Net;
using Prospect.Engine.Time;
using Prospect.Game.Client;
using Prospect.Game.Server;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// A server that gives every player the example part ship, and one or more real clients on in-process links, all
/// ticked by hand. The clients start from the shipped content, which has no part design: each is sent the server's
/// and reads it through <see cref="DesignBytes.Decode"/>, as a client that joins over the network does. Every
/// snapshot's correction of the first client's hull is kept, as <see cref="PredictionCorrectionTests"/> keeps it.
/// </summary>
internal sealed class PartShipRig : IDisposable
{
    /// <summary>What counts as agreement: metres, radians, metres a second and radians a second.</summary>
    internal const float Metres = 1e-4f, Radians = 1e-4f, MetresPerSecond = 1e-3f, RadiansPerSecond = 1e-4f;

    internal static readonly GameContent Shipped = GameContent.Load();

    /// <summary>
    /// The rig's own server in a sector of the default galaxy with no rock in it, for a test that flies far: in the
    /// home sector a long manoeuvre ends on a rock.
    /// </summary>
    internal static ServerConfig OpenSpace(ManualTime clock, int clients) =>
        new() { MaxPlayers = clients, Clock = clock, FirstShip = FirstShipChoice.Example, SpawnSector = new SectorCoord(-5, 0, 0) };

    internal readonly ServerHost Server;
    internal readonly ClientSession[] Clients;
    internal readonly HullStore Hulls;
    internal readonly HullField Field;
    internal readonly int Slot;
    internal readonly uint Own;
    private readonly ClientWorld _world;
    private readonly ManualTime _clock = new();
    private readonly LoopbackLink[] _links;
    private long _tick, _seen;

    /// <summary>Snapshots the first client reconciled since <see cref="Reset"/>, and how many of them moved its hull.</summary>
    internal int Snapshots, Corrected;

    /// <summary>The largest correction since <see cref="Reset"/>, a figure each.</summary>
    internal float Position, Angle, Velocity, Spin, Energy;

    /// <summary>Contacts between the first client's hull and another hull since <see cref="Reset"/>.</summary>
    internal int Contacts;

    /// <summary>
    /// <paramref name="configure"/> makes the server's configuration from the rig's clock and the number of players;
    /// it chooses the first ship (<see cref="ServerConfig.FirstShip"/>). With none the server is an unsaved private game
    /// that gives the example part ship and nothing more.
    /// <paramref name="started"/> is shown the server before it has ticked.
    /// </summary>
    internal PartShipRig(int clients = 1, Func<ManualTime, int, ServerConfig>? configure = null, GameContent? content = null, Action<ServerHost>? started = null)
    {
        content ??= Shipped;
        _links = new LoopbackLink[clients];
        var ends = new ITransport[clients];
        for (var i = 0; i < clients; i++)
        {
            _links[i] = new LoopbackLink();
            ends[i] = _links[i].Server;
        }

        var config = configure?.Invoke(_clock, clients) ?? new ServerConfig { MaxPlayers = clients, Clock = _clock, FirstShip = FirstShipChoice.Example };
        Server = new ServerHost(config, content, ends);

        // The server as it was made, before a tick of it: what a saved world held when it was loaded.
        started?.Invoke(Server);
        Clients = new ClientSession[clients];
        for (var i = 0; i < clients; i++)
            Clients[i] = new ClientSession(_links[i].Client, content, "Pilot" + (i + 1), clock: _clock);
        _world = (ClientWorld)typeof(ClientSession).GetField("_world", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Clients[0])!;
        Hulls = MiningFixtures.Field<HullStore>(Server, "_hulls");
        Field = MiningFixtures.Field<HullField>(Server, "_field");
        for (var n = 0; n < 4000 && !Clients.All(Flies); n++)
        {
            Step();

            // A design that was sent is read on a worker and its mesh reported, which the renderer does in play.
            foreach (var client in Clients)
                client.Input.ReportInstalledDesigns(client.AcquireSnapshot().Content.Designs.Length);
            Thread.Sleep(1);
        }

        Assert.True(Clients.All(Flies), "every client was given a hull");
        Own = Snap().Hulls[Snap().OwnHull].Id;
        Slot = (int)(Own & 0xFFFF);
        var remember = Field.ContactObserved;
        Field.ContactObserved = (a, b, tick) =>
        {
            if (a == Slot || b == Slot) Contacts++;
            remember?.Invoke(a, b, tick);
        };
        Step(120);
        Reset();
    }

    private static bool Flies(ClientSession client)
    {
        var snapshot = client.AcquireSnapshot();
        return snapshot.OwnHull >= 0 && snapshot.Hulls[snapshot.OwnHull].Id != 0;
    }

    internal SessionSnapshot Snap(int client = 0) => Clients[client].AcquireSnapshot();

    /// <summary>The first client's own hull as it shows it.</summary>
    internal HullView View(int client = 0) => Snap(client).Hulls[Snap(client).OwnHull];

    internal ref HullState State => ref Hulls.State(Slot);

    internal ref HullInfo Info => ref Hulls.Info(Slot);

    /// <summary>The design the server gave the first client's hull.</summary>
    internal HullDesign Design => Field.Designs[Info.Design];

    internal long Tick => _tick;

    internal void Step(int count = 1)
    {
        for (var n = 0; n < count; n++)
        {
            _clock.Advance(ManualTime.Tick);
            ((ITickHandler)Server).Tick(_tick);
            foreach (var client in Clients)
                ((ITickHandler)client).Tick(_tick);
            _tick++;
            if (Own == 0) continue;

            var correction = _world.LastCorrection;
            if (correction.Count == _seen) continue;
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
    }

    /// <summary>Holds these controls on the first client for a number of ticks.</summary>
    internal void Fly(PlayerControls controls, int ticks)
    {
        Clients[0].Input.Submit(controls);
        Step(ticks);
    }

    /// <summary>A direction this far to the right of and above the hull's nose, in radians.</summary>
    internal Vector3 Aim(float right, float up) =>
        Vector3.Transform(Vector3.Transform(-Vector3.UnitZ, Quaternion.CreateFromYawPitchRoll(-right, up, 0)), State.Orientation);

    /// <summary>The slot of another hull the first client's player owns: one of a scripted run's escorts, a block ship.</summary>
    internal int Escort()
    {
        var owner = Info.Owner;
        for (var i = 0; i < Hulls.Slots; i++)
            if (i != Slot && Hulls.IsAliveAt(i) && Hulls.Info(i).Owner == owner) return i;
        throw new InvalidOperationException("no escort");
    }

    /// <summary>The first client's view of a hull by its number, or null while it has none.</summary>
    internal HullView? Seen(uint id, int client = 0)
    {
        var snapshot = Snap(client);
        for (var i = 0; i < snapshot.HullCount; i++)
            if (snapshot.Hulls[i].Id == id) return snapshot.Hulls[i];
        return null;
    }

    /// <summary>
    /// The first client's predicted world: the hull it flies in slot 0 and, after it, each hull near enough to meet
    /// it soon, every one as far forward as <see cref="PredictedTick"/>.
    /// </summary>
    internal HullStore Near => (HullStore)typeof(ClientWorld).GetField("_near", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(_world)!;

    /// <summary>The tick the first client has predicted up to.</summary>
    internal long PredictedTick => (long)typeof(ClientWorld).GetField("_predictionTick", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(_world)!;

    /// <summary>The newest correction of the first client's own hull, as its world keeps it.</summary>
    internal ClientWorld.Correction LastCorrection => _world.LastCorrection;

    /// <summary>
    /// Leaves a hull's tanks part empty on the server, each by a share of its own, as a ship that has flown is, and
    /// returns the kilograms taken out. A ship of parts weighs what its fuel weighs, and a client is told the tanks
    /// of every part ship it sees: a test of how a client flies another hull forward starts that hull lighter than
    /// its design, so a client that took its tanks as full would be caught.
    /// </summary>
    internal double Drain(int slot)
    {
        var levels = Hulls.BlockStates.TankLevels(Hulls.Info(slot).BlockState);
        var tanks = Field.Designs[Hulls.Info(slot).Design].Drives!.Tanks;
        var taken = 0d;
        for (var i = 0; i < levels.Length; i++)
        {
            if (!BlockSet.Has(Hulls.Blocks(slot), tanks[i].Block)) continue;
            var left = tanks[i].Capacity * (i + 2.0) / (levels.Length + 3.7);
            taken += levels[i] - left;
            levels[i] = left;
        }

        Hulls.State(slot).Fuel = TankFuel.Total(levels, Field.Designs[Hulls.Info(slot).Design].Tanks);
        return taken;
    }

    /// <summary>
    /// Hands the server what a client's link holds without a tick: the server's answer to it, and whatever it left of
    /// a hull, can then be looked at before the hulls step again.
    /// </summary>
    internal void Deliver(int client) => _links[client].Server.Poll(Server, ReceiveBudget.Unlimited);

    /// <summary>Sends bytes as a client's link would, whatever the client's own code would have refused to send.</summary>
    internal void Raw(int client, NetChannel channel, ReadOnlySpan<byte> payload) => Assert.True(_links[client].Client.Send(0, channel, payload));

    internal void Reset()
    {
        Snapshots = Corrected = Contacts = 0;
        Position = Angle = Velocity = Spin = Energy = 0;
        _seen = _world.LastCorrection.Count;
    }

    internal string Figures =>
        $"{Corrected} of {Snapshots} snapshots corrected the hull (at most {Position:0.000000} m, {Angle * 180 / MathF.PI:0.000000} deg, {Velocity:0.000000} m/s, {Spin:0.000000} rad/s; battery {Energy:0.0000} MJ)";

    internal void AssertNeverCorrected(string when)
    {
        Assert.True(Snapshots > 0, $"{when}: no snapshot was reconciled");
        Assert.True(Corrected == 0, $"{when}: {Figures}");
    }

    public void Dispose()
    {
        foreach (var client in Clients) client.Dispose();
        Server.Dispose();
        foreach (var link in _links) link.Dispose();
    }
}

/// <summary>
/// Holds the first client's copy of one nearby hull against the server's own. Each tick the copy is as far forward as
/// the client has predicted, which is ahead of the server; it is kept by its tick and compared once the server has
/// stepped that tick. Remote hulls go out every third tick and the flown hull every tick, so two snapshots of three
/// bring the copy forward from an older record: it agrees only if that is done with the hull's own step.
/// </summary>
internal sealed class NearWatch(PartShipRig rig, int slot)
{
    private readonly (long Tick, HullState State)[] _kept = new (long, HullState)[64];
    private readonly uint _owner = rig.Hulls.Info(slot).Owner;
    private readonly byte _design = rig.Hulls.Info(slot).Design;
    private long _from;

    /// <summary>Ticks compared, and the largest gap in each figure: metres, radians, metres a second, radians a second.</summary>
    internal int Compared;

    /// <inheritdoc cref="Compared" />
    internal float Position, Angle, Velocity, Spin;

    /// <summary>
    /// Leaves out what the client predicted before it could know of something only the server did: nothing is
    /// compared for the next <paramref name="ticks"/> ticks.
    /// </summary>
    internal void Skip(int ticks) => _from = rig.Tick + ticks;

    /// <summary>One tick of the server and the clients, then the comparison for the tick the server just did.</summary>
    internal void Step()
    {
        rig.Step();
        var done = rig.Tick - 1;
        ref var kept = ref _kept[done % _kept.Length];
        if (kept.Tick == done && done >= _from && rig.Hulls.IsAliveAt(slot))
        {
            ref var server = ref rig.Hulls.State(slot);
            var between = Quaternion.Conjugate(kept.State.Orientation) * server.Orientation;
            Compared++;
            Position = Math.Max(Position, (float)(kept.State.Position - server.Position).Length);
            Angle = Math.Max(Angle, 2f * MathF.Asin(MathF.Min(1f, new Vector3(between.X, between.Y, between.Z).Length())));
            Velocity = Math.Max(Velocity, (kept.State.Velocity - server.Velocity).Length());
            Spin = Math.Max(Spin, (kept.State.AngularVelocity - server.AngularVelocity).Length());
        }

        var near = rig.Near;
        var at = rig.PredictedTick;
        for (var i = 1; i < near.Slots; i++)
        {
            if (!near.IsAliveAt(i) || near.Info(i).Owner != _owner || near.Info(i).Design != _design) continue;
            _kept[at % _kept.Length] = (at, near.State(i));
            break;
        }
    }

    internal string Figures =>
        $"{Compared} ticks compared, at most {Position:0.000000} m, {Angle * 180 / MathF.PI:0.000000} deg, {Velocity:0.000000} m/s, {Spin:0.000000} rad/s apart";

    /// <summary>
    /// Fails unless the copy was near for <paramref name="least"/> ticks and kept to the server's hull in every one,
    /// within what a correction of the flown hull is held to; <paramref name="metresPerSecond"/> names another bound
    /// for the velocity where the test says why.
    /// </summary>
    internal void AssertAgreed(string when, int least, float metresPerSecond = PartShipRig.MetresPerSecond)
    {
        Assert.True(Compared >= least, $"{when}: the hull was among the client's nearby hulls for {Compared} ticks only");
        Assert.True(
            Position <= PartShipRig.Metres && Angle <= PartShipRig.Radians && Velocity <= metresPerSecond && Spin <= PartShipRig.RadiansPerSecond,
            $"{when}: {Figures}");
    }
}
