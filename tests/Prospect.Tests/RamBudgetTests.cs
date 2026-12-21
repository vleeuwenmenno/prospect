using System.Numerics;
using System.Reflection;
using Prospect.Engine.Net;
using Prospect.Game.Client;
using Prospect.Game.Protocol;
using Prospect.Game.Server;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// The ways a player might get a fresh ram budget cheaply, each through a real server: hulls that come off a ship are
/// that ship in a ram, whatever comes off and however often (docs/roadmap/ships-rework.md, "P12a as built").
/// </summary>
public class RamBudgetTests(ITestOutputHelper output)
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    private static object? Call(ServerHost server, string method, params object[] arguments) =>
        typeof(ServerHost).GetMethod(method, Private)!.Invoke(server, arguments);

    private static HullHandle Create(ServerHost server, uint owner, byte design, Double3 at) => (HullHandle)Call(server, "CreateHull", owner, design, at, true, 0ul)!;

    /// <summary>The connection of the rig's first player, as the server keeps it.</summary>
    private static object Pilot(ServerHost server) => ((System.Collections.IEnumerable)typeof(ServerHost).GetField("_connections", Private)!.GetValue(server)!).Cast<object>().First();

    /// <summary>What the pilot flies now.</summary>
    private static HullHandle Flown(object connection)
    {
        const BindingFlags any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        return (HullHandle)(connection.GetType().GetField("Hull", any)?.GetValue(connection) ?? connection.GetType().GetProperty("Hull", any)!.GetValue(connection)!);
    }

    /// <summary>
    /// A pilot keeps the drone's hatch in line with a small ship's cockpit at 250 m/s, and gets out, back in and out
    /// again every tick. All those drones are one ram, with the ship they came from: the small ship lives through it.
    /// </summary>
    [Fact]
    public void ADroneLaunchedAgainAndAgainIsOneRam()
    {
        using var rig = new PartShipRig(configure: PartShipRig.OpenSpace);
        var hulls = rig.Hulls;
        var connection = Pilot(rig.Server);
        var ship = Flown(connection);
        var clearance = rig.Design.Flight.Radius + rig.Field.Designs[rig.Server.Content.DroneDesign].Flight.Radius + 4f;
        rig.Clients[0].Input.Submit(new PlayerControls { ToggleDampeners = true });
        rig.Step(20);
        var starter = rig.Field.Designs[rig.Server.Content.StarterDesign];
        var struck = Create(rig.Server, 77, (byte)rig.Server.Content.StarterDesign, rig.State.Position + new Double3(0, clearance, 40));
        var (launches, contacts, partners) = (0, 0, new HashSet<ulong>());
        rig.Field.ContactObserved += (a, b, _) => { if (a == struck.Index || b == struck.Index) contacts++; };
        while (launches < 60 && hulls.IsAlive(struck))
        {
            // The ship flies at the cockpit as it is now, below it by as much as the drone comes out above.
            ref var target = ref hulls.State(struck.Index);
            ref var flown = ref hulls.State(ship.Index);
            flown.Position = target.Position + HullRotation.Rotate(starter.BlockOffsets[0], target.Orientation) + new Vector3(0, -clearance, -5);
            flown.Velocity = target.Velocity + new Vector3(0, 0, 250);
            flown.Orientation = Quaternion.Identity;
            flown.AngularVelocity = default;
            // The wait between launches is no part of this rule: a ram stays one without it.
            connection.GetType().GetField("NextEscapeDrone")!.SetValue(connection, 0L);
            Call(rig.Server, "TakeControl", connection, 0u);
            Assert.True(hulls.Info(Flown(connection).Index).EscapeDrone);
            launches++;
            rig.Step();
            if (!hulls.IsAlive(struck)) break;
            for (var i = 0; i < RamTable.Places; i++)
                if (hulls.Info(struck.Index).Rams[i] is { Ticks: > 0 } ram) partners.Add(ram.Partner);
            Call(rig.Server, "TakeControl", connection, ship.Packed);
            Assert.Equal(ship, Flown(connection));
        }

        Assert.True(hulls.IsAlive(struck), $"dead after {launches} launches and {contacts} contacts, {partners.Count} partners");
        output.WriteLine($"{contacts} contacts, {hulls.BlockHp(struck.Index)[0] / starter.IntactHitPoints[0]:P0} of the cockpit and {BlockSet.Count(hulls.Blocks(struck.Index))} parts left");
        Assert.True(contacts > 20, $"{contacts} contacts are no cycling");
        Assert.Equal(hulls.Info(ship.Index).Entity, Assert.Single(partners));
        Assert.InRange(hulls.BlockHp(struck.Index)[0], starter.IntactHitPoints[0] * (1 - rig.Server.Content.Rules.RamPartShare) * 0.99f, starter.IntactHitPoints[0]);
    }

    /// <summary>Whatever comes off a ship is that ship in a ram: its escape drone, the drone its pilot gets out in when it is lost, and a work drone.</summary>
    [Fact]
    public void WhatComesOffAShipIsThatShipInARam()
    {
        using var rig = new PartShipRig(configure: (clock, clients) => new() { MaxPlayers = clients, Clock = clock, SpawnSector = new SectorCoord(-5, 0, 0) }, content: TestShips.Starting("surveyor", "Surveyor"));
        var hulls = rig.Hulls;
        var ship = hulls.Info(rig.Slot).Entity;
        rig.Clients[0].Input.LaunchDrones(rig.Own, 2);
        rig.Step(120);
        var drones = Enumerable.Range(0, hulls.Slots).Where(i => hulls.IsAliveAt(i) && hulls.Info(i).WorkDrone).ToArray();
        Assert.Equal(2, drones.Length);
        foreach (var i in drones) Assert.Equal(ship, rig.Field.Family(i));

        // Out, and with the ship lost under it a second one: each is the ship's.
        var connection = Pilot(rig.Server);
        Call(rig.Server, "TakeControl", connection, 0u);
        Assert.Equal(ship, rig.Field.Family(Flown(connection).Index));
        Call(rig.Server, "TakeControl", connection, rig.Own);
        hulls.BlockStates.Hit(rig.Info.BlockState, 0, 1e9f);
        rig.Step();
        Assert.False(hulls.IsAlive(new HullHandle((int)(rig.Own & 0xFFFF), (int)(rig.Own >> 16))));
        var escaped = Flown(connection);
        Assert.True(hulls.Info(escaped.Index).EscapeDrone);
        Assert.Equal(ship, rig.Field.Family(escaped.Index));

        // A drone that is lost is followed by another at once, and by the same name.
        hulls.BlockStates.Hit(hulls.Info(escaped.Index).BlockState, 0, 1e9f);
        rig.Step();
        Assert.NotEqual(escaped, Flown(connection));
        Assert.False(hulls.IsAlive(escaped));
        Assert.True(hulls.Info(Flown(connection).Index).EscapeDrone);
        Assert.Equal(ship, rig.Field.Family(Flown(connection).Index));
    }

    /// <summary>
    /// A ram takes a ship's tail off; then a third ship brushes past it. The tail swings into the cockpit, hard, and it
    /// is still the first ram: the light touch in between gave the tail no budget of its own.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALightTouchDoesNotMakeAShipsOwnTailANewAttacker(bool both)
    {
        using var rig = new PartShipRig(configure: PartShipRig.OpenSpace);
        var hulls = rig.Hulls;
        rig.Clients[0].Input.Submit(new PlayerControls { ToggleDampeners = true });
        rig.Step(20);
        (rig.State.Shield, rig.State.ShieldOffline) = (0, true);
        void Strike(ulong partner, int part, float amount)
        {
            var body = rig.Field.Body(rig.Slot);
            Span<ulong> touching = stackalloc ulong[body.Alive.Length];
            BlockSet.Add(touching, part);
            HullSim.Damage(ref rig.State, hulls.Flight(rig.Slot), ref body, touching, 1, amount, null, new Crash { Partner = partner });
        }

        // The middle bay goes with all that hangs on it, and the cockpit has its share of the ram and no more. A second ram may
        // have broken an aerial off in the same tick: the tail is the first one's all the same.
        const ulong rammer = 500, passer = 600;
        hulls.BlockStates.SetHitPoints(rig.Info.BlockState, 4, 1);
        Strike(rammer, 4, 2);
        Strike(rammer, 0, 3000);
        if (both)
        {
            hulls.BlockStates.SetHitPoints(rig.Info.BlockState, 1, 0.01f);
            Strike(passer, 1, 0.02f);
        }

        rig.Step();
        var tails = Enumerable.Range(0, hulls.Slots).Where(i => hulls.IsAliveAt(i) && hulls.Info(i).Wreck).ToArray();
        Assert.NotEmpty(tails);
        foreach (var i in tails) Assert.Equal((rig.Info.Entity, rammer), (hulls.Info(i).Family, hulls.Info(i).BrokenBy));
        Strike(passer, 0, 0.01f);
        var before = hulls.BlockHp(rig.Slot)[0];
        var tail = tails.MaxBy(i => hulls.Flight(i).Mass);
        var contacts = rig.Contacts;
        for (var n = 0; n < 60 && rig.Contacts == contacts; n++)
        {
            // Straight at the cockpit from its right, as it is now.
            hulls.State(tail).Position = rig.State.Position + HullRotation.Rotate(rig.Design.BlockOffsets[0] + new Vector3(20 - n * 0.5f, 0, 0), rig.State.Orientation)
                + -HullRotation.Rotate(hulls.Flight(tail).CenterOfMass, hulls.State(tail).Orientation);
            hulls.State(tail).Velocity = rig.State.Velocity + HullRotation.Rotate(new Vector3(-170, 0, 0), rig.State.Orientation);
            rig.Step();
        }

        Assert.True(rig.Contacts > contacts, "they never met");
        Assert.True(hulls.IsAlive(new HullHandle((int)(rig.Own & 0xFFFF), (int)(rig.Own >> 16))), "killed by its own tail");
        var rams = rig.Info.Rams;
        output.WriteLine($"cockpit {before:0.0} before, {hulls.BlockHp(rig.Slot)[0]:0.0} after; {string.Join(' ', Enumerable.Range(0, RamTable.Places).Select(i => $"{rams[i].Partner}:{rams[i].Damage:0.00}"))}");
        Assert.DoesNotContain(Enumerable.Range(0, RamTable.Places), i => rams[i].Partner == rig.Info.Entity);
        Assert.InRange(Enumerable.Range(0, RamTable.Places).Where(i => rams[i].Partner == passer).Select(i => rams[i].Damage).Single(), 2999.9f, 3000f);

        // The pilot's client is told the tail counts to the first ram too.
        Assert.Equal(rammer, rams[rig.Field.RamOf(rig.Slot, tail)].Partner);
    }

    /// <summary>
    /// A ram's dent is as deep as the damage it really did the part: no deeper than its share of the part, and none at
    /// all where that share is used up and a contact takes nothing more.
    /// </summary>
    [Fact]
    public void ARamDentsAPartByWhatItTookOfIt()
    {
        using var rig = new PartShipRig(configure: PartShipRig.OpenSpace);
        var hulls = rig.Hulls;
        rig.Step(20);
        (rig.State.Shield, rig.State.ShieldOffline) = (0, true);
        var design = rig.Design;
        const int part = 0;
        var points = design.BlockHitPoints(part);
        var half = design.BlockHalfExtents[part];
        void Strike(Vector3 side, float amount)
        {
            var body = rig.Field.Body(rig.Slot);
            Span<ulong> touching = stackalloc ulong[body.Alive.Length];
            BlockSet.Add(touching, part);
            body.Contacts = new[] { new VisualContact { Block = part, Point = design.BlockOffsets[part] + side * half, Normal = side } };
            HullSim.Damage(ref rig.State, hulls.Flight(rig.Slot), ref body, touching, 1, amount, null, new Crash { Partner = 500 });
        }

        // A blow of the part's whole hit points does 60 % of them: the dent is a 60 % dent.
        Strike(Vector3.UnitX, points);
        Assert.Equal(points * (1 - rig.Design.CollisionRules.RamPartShare), hulls.BlockHp(rig.Slot)[part], 3);
        Assert.Equal(1, rig.Info.Visual.Count);
        var strength = (int)(rig.Design.CollisionRules.RamPartShare / rig.Design.CollisionRules.DentFullDamage * 255);
        Assert.Equal(strength, rig.Info.Visual.Dents[0].Strength);

        // The same ram on the far side takes nothing more of the part, and leaves no dent there.
        var version = rig.Info.Visual.Version;
        Strike(-Vector3.UnitX, points);
        Assert.Equal(points * (1 - rig.Design.CollisionRules.RamPartShare), hulls.BlockHp(rig.Slot)[part], 3);
        Assert.Equal(version, rig.Info.Visual.Version);
        Assert.Equal(1, rig.Info.Visual.Count);
    }

    /// <summary>
    /// A ship struck as it comes out of a jump breaks up. Its wrecks are in no jump, so every clock of the jump is
    /// theirs no longer: a record that says otherwise is one no client reads, and the rest of the snapshot with it.
    /// </summary>
    [Theory]
    [InlineData(JumpPhase.Arrive)]
    [InlineData(JumpPhase.Charge)]
    [InlineData(JumpPhase.Align)]
    public void AWreckMadeInTheMiddleOfAJumpIsAWreckAClientCanRead(JumpPhase phase)
    {
        using var rig = new PartShipRig(clients: 2, configure: PartShipRig.OpenSpace);
        var hulls = rig.Hulls;
        rig.Step(20);
        ref var state = ref rig.State;
        (state.Jump, state.JumpTimer) = (phase, 0.1f);
        if (phase == JumpPhase.Arrive) (state.JumpTunnelSeconds, state.JumpTunnelElapsed) = (1, 1);
        else
        {
            state.JumpCalculation = 1;
            rig.Info.Order = new HullOrder { Kind = OrderKind.Jump, Target = state.Position + new Double3(0, 0, -300_000) };
        }

        // The middle bay goes, and what hangs on it leaves.
        hulls.BlockStates.Hit(rig.Info.BlockState, 4, 1e9f);
        rig.Step();
        var wrecks = Enumerable.Range(0, hulls.Slots).Where(i => hulls.IsAliveAt(i) && hulls.Info(i).Wreck).ToArray();
        Assert.NotEmpty(wrecks);
        var buffer = new byte[8192];
        foreach (var i in wrecks)
        {
            Assert.Equal((JumpPhase.None, 0f, 0f, 0f, 0d),
                (hulls.State(i).Jump, hulls.State(i).JumpTimer, hulls.State(i).JumpCalculation, hulls.State(i).JumpTunnelSeconds, hulls.State(i).JumpTunnelElapsed));
            var record = new HullRecord { Id = hulls.HandleAt(i).Packed, Design = hulls.Info(i).Design, Revision = hulls.Revision(i), LossStart = hulls.Revision(i), State = hulls.State(i) };
            var writer = new NetWriter(buffer);
            record.Write(ref writer);
            var reader = new NetReader(writer.Written);
            Assert.True(HullRecord.TryRead(ref reader, out var read), $"wreck {i} cannot be read");
            Assert.Equal(record.State.Position, read.State.Position);
        }

        // And both players see every one of them, and each other.
        rig.Step(30);
        for (var client = 0; client < 2; client++)
        {
            foreach (var i in wrecks) Assert.NotNull(rig.Seen(hulls.HandleAt(i).Packed, client));
            Assert.Equal(Enumerable.Range(0, hulls.Slots).Count(hulls.IsAliveAt), rig.Snap(client).HullCount);
        }
    }
}
