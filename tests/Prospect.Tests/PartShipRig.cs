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
    /// it must set <see cref="ServerConfig.PartShips"/>. With none the server is an unsaved private game and nothing more.
    /// </summary>
    internal PartShipRig(int clients = 1, Func<ManualTime, int, ServerConfig>? configure = null, GameContent? content = null)
    {
        content ??= Shipped;
        _links = new LoopbackLink[clients];
        var ends = new ITransport[clients];
        for (var i = 0; i < clients; i++)
        {
            _links[i] = new LoopbackLink();
            ends[i] = _links[i].Server;
        }

        var config = configure?.Invoke(_clock, clients) ?? new ServerConfig { MaxPlayers = clients, Clock = _clock, PartShips = true };
        Server = new ServerHost(config, content, ends);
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
