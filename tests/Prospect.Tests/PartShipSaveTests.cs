using System.Numerics;
using System.Security.Cryptography;
using Prospect.Engine.Net;
using Prospect.Engine.Time;
using Prospect.Game.Client;
using Prospect.Game.Persistence;
using Prospect.Game.Protocol;
using Prospect.Game.Server;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// Ships built of parts in a saved world (docs/roadmap/ships-rework.md, "P2 as built"): the design in the saved
/// catalogue, a hull's parts, hit points, tanks and motion to the bit, a loaded hull that flies on as the hull that
/// was never saved does, and every save that does not fit its design refused.
/// </summary>
public class PartShipSaveTests(ITestOutputHelper output)
{
    private static readonly GameContent Shipped = PartShipRig.Shipped;

    /// <summary>Opens a world on a server that hands out part ships, or one that does not.</summary>
    internal static SaveRig Open(MemoryWorld folder, bool partShips = true, Func<WorldSnapshot, WorldSnapshot>? edit = null) =>
        new(folder, Shipped, edit, config: new ServerConfig { FirstShip = partShips ? FirstShipChoice.Example : FirstShipChoice.Pod });

    /// <summary>The slot of the hull the host's client was let in to.</summary>
    internal static int Flown(SaveRig rig) => (int)(rig.Link.Welcome.HullId & 0xFFFF);

    /// <summary>The first part of a role in a part design.</summary>
    internal static int PartOf(HullDesign design, string role, int skip = 0)
    {
        for (var i = 0; i < design.BlockCount; i++)
            if (design.Parts!.Resolved[i].Definition.Role == role && skip-- == 0) return i;
        throw new InvalidOperationException($"the part ship has no {role}");
    }

    /// <summary>
    /// Knocks the part ship in a slot about, as a fight would leave it: a thruster shot away, the engine and the
    /// command part damaged, every tank part empty by a share of its own, and the hull thrown forward, sideways and
    /// into a tumble at an attitude of its own. The flight computer then works against all of it.
    /// </summary>
    internal static void Knock(SaveRig rig, int slot)
    {
        var hulls = rig.Hulls;
        var states = hulls.BlockStates;
        var design = rig.Field.Designs[hulls.Info(slot).Design];
        Assert.NotNull(design.Parts);
        var handle = hulls.Info(slot).BlockState;
        var points = design.IntactHitPoints;
        var thruster = PartOf(design, "thruster");
        var engine = PartOf(design, "engine");
        Assert.True(states.Hit(handle, thruster, 1e9f));
        Assert.False(states.Hit(handle, engine, points[engine] * 0.4f));
        Assert.False(states.Hit(handle, 0, points[0] * 0.15f));

        var levels = states.TankLevels(handle);
        Assert.True(levels.Length > 0);
        for (var i = 0; i < levels.Length; i++)
            levels[i] *= (i + 2.0) / (levels.Length + 3.7);

        ref var state = ref hulls.State(slot);
        state.Hull = (float)states.HitTotal(handle);
        state.Fuel = TankFuel.Total(levels, design.Tanks);
        state.Orientation = PartHull.Settle(Quaternion.Normalize(new Quaternion(0.21f, -0.48f, 0.13f, 0.84f)));
        state.Velocity = new Vector3(14f, -6f, -52f);
        state.AngularVelocity = new Vector3(0.9f, -1.4f, 0.6f);

        state.Heat = 0.7f;
        hulls.Info(slot).DamageTick = rig.WorldTick;
    }

    /// <summary>Everything a hull is, as bits: its state, its figures, its parts, hit points and tanks.</summary>
    internal readonly record struct Print(HullState State, FlightParams Flight, string Motion, string Alive, string Points, string Tanks, long Total, HullOrder Order, bool Cold)
    {
        internal static Print Of(SaveRig rig, int slot)
        {
            var hulls = rig.Hulls;
            var info = hulls.Info(slot);
            var state = hulls.State(slot);

            // The floats a tick starts from, as their bits: equal figures that differ in a sign of zero would pass
            // a comparison of numbers and part the two hulls a tick later.
            long[] motion =
            [
                BitConverter.DoubleToInt64Bits(state.Position.X), BitConverter.DoubleToInt64Bits(state.Position.Y), BitConverter.DoubleToInt64Bits(state.Position.Z),
                BitConverter.SingleToInt32Bits(state.Velocity.X), BitConverter.SingleToInt32Bits(state.Velocity.Y), BitConverter.SingleToInt32Bits(state.Velocity.Z),
                BitConverter.SingleToInt32Bits(state.AngularVelocity.X), BitConverter.SingleToInt32Bits(state.AngularVelocity.Y), BitConverter.SingleToInt32Bits(state.AngularVelocity.Z),
                BitConverter.SingleToInt32Bits(state.Orientation.X), BitConverter.SingleToInt32Bits(state.Orientation.Y), BitConverter.SingleToInt32Bits(state.Orientation.Z), BitConverter.SingleToInt32Bits(state.Orientation.W),
                BitConverter.SingleToInt32Bits(state.Shield), BitConverter.SingleToInt32Bits(state.ShieldCooldown),
                BitConverter.SingleToInt32Bits(state.Energy), BitConverter.SingleToInt32Bits(state.Heat), BitConverter.SingleToInt32Bits(state.Hull),
            ];
            return new Print(state, hulls.Flight(slot), string.Join(",", motion.Select(bits => bits.ToString("x"))),
                string.Join(",", hulls.Blocks(slot).ToArray().Select(word => word.ToString("x"))),
                string.Join(",", hulls.BlockHp(slot).ToArray().Select(BitConverter.SingleToInt32Bits)),
                string.Join(",", TankHarness.Levels(hulls, slot).Select(BitConverter.DoubleToInt64Bits)),
                BitConverter.DoubleToInt64Bits(hulls.BlockStates.HitTotal(info.BlockState)), info.Order, info.Cold);
        }
    }

    [Theory]
    [InlineData(1500f, 0f)]
    [InlineData(0f, 4f)]
    [InlineData(311.25f, 0f)]
    public void ALoadedPartShipFliesOnBitForBitAsTheOneThatWasNeverSaved(float charge, float delay)
    {
        // The first server is never closed: it saves as it goes and flies on. The second is the world of one of
        // those saves. From that tick on the two hold the same hull, tick for tick, to the last bit: under the
        // flight computer braking a tumble with a thruster gone, then under an order flown by the autopilot.
        var folder = SaveRig.NewWorld(Shipped);
        using var first = Open(folder);
        first.Join();
        var slot = Flown(first);
        Assert.NotNull(first.Field.Designs[first.Hulls.Info(slot).Design].Parts);
        first.Tick(20);
        Knock(first, slot);
        first.Tick(40);

        var flown = new Dictionary<long, Print>();
        void Fly(int ticks)
        {
            for (var n = 0; n < ticks; n++)
            {
                first.Tick();
                flown[first.WorldTick] = Print.Of(first, slot);
            }
        }

        // Hot from a boost, and found in a cold cloud by the server's last look, which is made every quarter second:
        // until the next one the hull sheds its heat faster, and a world loaded from the save must do so as well.
        var cadence = (int)MathF.Round(first.Server.Content.Rules.ColdCloudCheckSeconds * Prospect.Engine.Time.TickLoop.SimulationHz);
        Assert.True(cadence >= 8, $"a look every {cadence} ticks");
        while ((first.WorldTick + slot) % cadence != 2) first.Tick();
        ref var ship = ref first.Hulls.State(slot);
        ship.Shield = charge;
        ship.ShieldOffline = charge < first.Hulls.Flight(slot).ShieldCapacity;
        ship.ShieldCooldown = delay;

        // A hit and a change of the shield a few ticks old: what a viewer times a ripple and a collapse by. Both
        // count on for seconds after the load, so a save that lost either would part the two hulls at once.
        var struck = new ShieldHit { Serial = 7, Strength = 200, X = 10, Y = -20, Z = 30, AgeTicks = 3 };
        ship.ShieldHit = struck;
        ship.ShieldChangeTicks = 5;
        first.Hulls.State(slot).Heat = 0.7f;
        first.Hulls.Info(slot).Cold = true;

        flown[first.WorldTick] = Print.Of(first, slot);
        var commits = folder.Commits;
        first.Autosave(wait: false);
        flown[first.WorldTick] = Print.Of(first, slot);
        first.WaitIdle();
        Assert.Equal(commits + 1, folder.Commits);
        var saved = folder.Bytes!.ToArray();
        Assert.True(folder.Decode().Hulls[0].Cold);
        Fly(420);
        var orderedAt = first.WorldTick;
        var target = first.Hulls.State(slot).Position + new Double3(260, 140, -900);
        first.Hulls.Info(slot).Order = new HullOrder { Kind = OrderKind.MoveTo, Target = target };
        Fly(600);

        using var second = Open(new MemoryWorld { Bytes = saved, Generation = 1 });
        Assert.Equal(1, second.Hulls.Count);
        var at = second.WorldTick;
        Assert.True(flown.ContainsKey(at), $"the save is of tick {at}");
        Assert.True(flown[at] == Print.Of(second, 0), $"as loaded:\n{flown[at]}\n{Print.Of(second, 0)}");

        // The record's own comparison holds these two already, as part of the state; they are asked by name as
        // well, against what was set, so that a comparison that stopped looking at them would not pass unseen.
        var loaded = second.Hulls.State(0);
        Assert.Equal(flown[at].State.ShieldHit, loaded.ShieldHit);
        Assert.Equal(flown[at].State.ShieldChangeTicks, loaded.ShieldChangeTicks);
        Assert.Equal(struck with { AgeTicks = loaded.ShieldHit.AgeTicks }, loaded.ShieldHit);
        Assert.InRange(loaded.ShieldHit.AgeTicks, struck.AgeTicks, struck.AgeTicks + 1);
        Assert.InRange(loaded.ShieldChangeTicks, 5, 6);
        var speed = second.Hulls.State(0).Velocity.Length();
        var spin = second.Hulls.State(0).AngularVelocity.Length();
        Assert.True(speed > 20f && spin > 0.2f, $"the saved hull was moving and turning: {speed:0.0} m/s, {spin:0.00} rad/s");
        Assert.Equal(first.Field.Designs[first.Hulls.Info(slot).Design].BlockCount - 1, BlockSet.Count(second.Hulls.Blocks(0)));

        second.Join();
        Assert.Equal(1, second.Hulls.Count);
        Assert.True(second.WorldTick <= orderedAt);
        var compared = 0;
        var ordered = false;
        var cold = 0;
        while (flown.ContainsKey(second.WorldTick + 1))
        {
            cold += second.Hulls.Info(0).Cold ? 1 : 0;

            // The order is given between the same two ticks as on the first server.
            if (second.WorldTick == orderedAt)
            {
                second.Hulls.Info(0).Order = new HullOrder { Kind = OrderKind.MoveTo, Target = target };
                ordered = true;
            }

            second.Tick();
            Assert.True(flown[second.WorldTick] == Print.Of(second, 0), $"tick {second.WorldTick}, {second.WorldTick - at} after the load:\n{flown[second.WorldTick]}\n{Print.Of(second, 0)}");
            compared++;
        }

        Assert.False(second.Hulls.State(0).ShieldOffline);
        Assert.True(ordered && compared >= 1000, $"{compared} ticks were compared");
        Assert.True(cold is >= 3 and < 20, $"{cold} ticks flown by a cold cloud's rates before the next look");
        var burned = TankHarness.Levels(first.Hulls, slot).Sum();
        Assert.True(second.Hulls.State(0).Position.RelativeTo(target).Length() < first.Hulls.State(slot).Position.RelativeTo(target).Length() + 1e-9);
        output.WriteLine($"{compared} ticks after the load agree to the bit; {burned:0.0} kg of fuel left, {second.Hulls.State(0).Position.RelativeTo(target).Length():0} m from the order's target");
    }

    [Theory]
    [InlineData(JumpPhase.Align)]
    [InlineData(JumpPhase.Charge)]
    [InlineData(JumpPhase.Tunnel)]
    public void APartShipSavedInMidJumpChargesTransitsAndArrivesBitForBitAsTheOneThatWasNeverSaved(JumpPhase phase)
    {
        // As the test above, with the ship on a jump when the save is taken: turning onto its course, part way
        // through its charge, or in the tunnel. Nothing of a jump is kept beside the hull's own state and order, so
        // the loaded server must work the drive's figures out again and go on from the very charge and place.
        var folder = SaveRig.NewWorld(Shipped);
        using var first = Open(folder);
        first.Join();
        var slot = Flown(first);
        var design = first.Field.Designs[first.Hulls.Info(slot).Design];
        Assert.NotNull(design.Parts);
        first.Tick(20);

        // Tanks part empty, each by a share of its own, and the ship drifting and turning as the order arrives.
        var levels = first.Hulls.BlockStates.TankLevels(first.Hulls.Info(slot).BlockState);
        for (var i = 0; i < levels.Length; i++)
            levels[i] *= (i + 2.0) / (levels.Length + 3.7);
        ref var ship = ref first.Hulls.State(slot);
        ship.Fuel = TankFuel.Total(levels, design.Tanks);
        ship.Orientation = PartHull.Settle(Quaternion.Normalize(new Quaternion(0.21f, -0.48f, 0.13f, 0.84f)));
        ship.Velocity = new Vector3(3f, -2f, -8f);
        ship.AngularVelocity = new Vector3(0.2f, -0.3f, 0.1f);
        first.Tick(10);

        // Inside the reach a blind jump is safe in, so no roll of arrival damage hangs on the hull's number.
        var rules = first.Server.Content.Exploration;
        var from = first.Hulls.State(slot).Position;
        var target = from + new Double3(25_000, 8_000, -70_000);
        Assert.InRange((target - from).Length, rules.JumpMinimum, Math.Min(rules.BlindSafeDistance, first.Hulls.Flight(slot).FtlMaxDistance));
        first.Hulls.Info(slot).Order = new HullOrder { Kind = OrderKind.Jump, Target = target };
        for (var n = 0; n < 4000 && first.Hulls.State(slot).Jump != phase; n++) first.Tick();
        Assert.Equal(phase, first.Hulls.State(slot).Jump);

        // Well into the stage: some of the turn made, a third of the charge taken, a second of the tunnel flown.
        // What a jump takes follows the ship's mass, so it falls a little with every tick's fuel.
        for (var n = 0; n < 4000; n++)
        {
            var now = first.Hulls.State(slot);
            Assert.Equal(phase, now.Jump);
            if (phase == JumpPhase.Align && n >= 12) break;
            if (phase == JumpPhase.Charge && now.JumpTimer > first.Hulls.Flight(slot).FtlEnergy * 0.35f) break;
            if (phase == JumpPhase.Tunnel && now.JumpTunnelElapsed > 1) break;
            first.Tick();
        }

        var flown = new Dictionary<long, Print>();
        flown[first.WorldTick] = Print.Of(first, slot);
        var commits = folder.Commits;
        first.Autosave(wait: false);
        flown[first.WorldTick] = Print.Of(first, slot);
        first.WaitIdle();
        Assert.Equal(commits + 1, folder.Commits);
        var saved = folder.Bytes!.ToArray();
        var kept = folder.Decode().Hulls[0];
        Assert.Equal((phase, OrderKind.Jump, target), (kept.State.Jump, kept.Order.Kind, kept.Order.Target));

        // The first server flies the jump out and half a minute on.
        var phases = new List<JumpPhase> { phase };
        var after = 0;
        for (var n = 0; n < 6000 && after < 1800; n++)
        {
            first.Tick();
            flown[first.WorldTick] = Print.Of(first, slot);
            var now = first.Hulls.State(slot).Jump;
            if (phases[^1] != now) phases.Add(now);
            if (now == JumpPhase.None) after++;
        }

        JumpPhase[] whole = [JumpPhase.Align, JumpPhase.Charge, JumpPhase.Tunnel, JumpPhase.Arrive, JumpPhase.None];
        Assert.Equal(whole[Array.IndexOf(whole, phase)..], phases);
        Assert.True((first.Hulls.State(slot).Position - target).Length < 2000, $"it arrived {(first.Hulls.State(slot).Position - target).Length:0} m from where it was sent");

        using var second = Open(new MemoryWorld { Bytes = saved, Generation = 1 });
        Assert.Equal(1, second.Hulls.Count);
        var at = second.WorldTick;
        Assert.True(flown.ContainsKey(at), $"the save is of tick {at}");
        Assert.True(flown[at] == Print.Of(second, 0), $"as loaded:\n{flown[at]}\n{Print.Of(second, 0)}");
        var loaded = second.Hulls.State(0);
        Assert.Equal((phase, kept.State.JumpTimer, kept.State.JumpTunnelElapsed, kept.State.JumpTunnelSeconds),
            (loaded.Jump, loaded.JumpTimer, loaded.JumpTunnelElapsed, loaded.JumpTunnelSeconds));
        var energy = second.Hulls.Flight(0).FtlEnergy;
        Assert.Equal((FtlKind.Hyperspace, flown[at].Flight.FtlEnergy, flown[at].Flight.FtlPower), (second.Hulls.Flight(0).Ftl, energy, second.Hulls.Flight(0).FtlPower));
        if (phase == JumpPhase.Charge) Assert.InRange(loaded.JumpTimer, energy * 0.35f, energy * 0.5f);
        if (phase == JumpPhase.Tunnel) Assert.InRange(loaded.JumpTunnelElapsed, 1, 1.5);

        second.Join();
        var compared = 0;
        var seen = new List<JumpPhase> { phase };
        while (flown.ContainsKey(second.WorldTick + 1))
        {
            second.Tick();
            Assert.True(flown[second.WorldTick] == Print.Of(second, 0), $"tick {second.WorldTick}, {second.WorldTick - at} after the load, {second.Hulls.State(0).Jump}:\n{flown[second.WorldTick]}\n{Print.Of(second, 0)}");
            if (seen[^1] != second.Hulls.State(0).Jump) seen.Add(second.Hulls.State(0).Jump);
            compared++;
        }

        Assert.Equal(phases, seen);
        Assert.True(compared >= 1800, $"{compared} ticks were compared");
        output.WriteLine($"saved in {phase}: {compared} ticks after the load agree to the bit, through {string.Join(", ", seen)}; arrived {(second.Hulls.State(0).Position - target).Length:0} m from the target");
    }

    [Fact]
    public void AWorldKeepsThePartShipInItsCatalogueOnceAndItsHullsWhateverTheServerHandsOut()
    {
        // A world made by the shipped content has no part design. A server that hands part ships out adds it, the
        // save keeps it, and the next such server finds it there: one design, however often the world is opened.
        var folder = SaveRig.NewWorld(Shipped);
        var stock = folder.Decode().DesignCount;
        ulong entity;
        byte number;
        using (var rig = Open(folder))
        {
            Assert.Equal(stock + 1, rig.Server.Content.Designs.Length);
            rig.Join();
            var slot = Flown(rig);
            number = rig.Hulls.Info(slot).Design;
            Assert.Equal(stock, number);
            Assert.NotNull(rig.Server.Content.Designs[number].Parts);
            entity = rig.Hulls.Info(slot).Entity;
            rig.Tick(30);
            Assert.True(rig.Close().Clean);
        }

        var kept = folder.Decode();
        Assert.Equal(stock + 1, kept.DesignCount);
        Assert.Equal(DesignBytes.PartsVersion, BitConverter.ToInt32(kept.Designs[number]));
        Assert.Equal(SHA256.HashData(kept.Designs[number]), kept.DesignHashes[number]);

        using (var rig = Open(folder))
        {
            Assert.Equal(stock + 1, rig.Server.Content.Designs.Length);
            rig.Join();
            Assert.Equal(1, rig.Hulls.Count);
            Assert.Equal((entity, number), (rig.Hulls.Info(Flown(rig)).Entity, rig.Hulls.Info(Flown(rig)).Design));
            Assert.True(rig.Close().Clean);
        }

        // A server that hands out none still loads the world and its part ship, which flies under its owner; a
        // newcomer there would get the pod.
        using (var rig = Open(folder, partShips: false))
        {
            Assert.Equal(stock + 1, rig.Server.Content.Designs.Length);
            rig.Join();
            var slot = Flown(rig);
            Assert.Equal((entity, number), (rig.Hulls.Info(slot).Entity, rig.Hulls.Info(slot).Design));
            rig.Hulls.State(slot).Velocity = new Vector3(0, 0, -30);
            var from = rig.Hulls.State(slot).Position;
            rig.Tick(120);
            Assert.True(rig.Hulls.State(slot).Position.RelativeTo(from).Length() > 5);
            Assert.True(rig.Hulls.State(slot).Velocity.Length() < 29f, "the flight computer brakes it");
            Assert.True(rig.Close().Clean);
        }

        Assert.Equal(stock + 1, folder.Decode().DesignCount);
    }

    [Fact]
    public void APartShipThatWasNeverFlownAndOneWithNoFuelBothLoad()
    {
        // The two ends of what a tank may hold: full as it was made, and burned dry.
        var folder = SaveRig.NewWorld(Shipped);
        using (var rig = Open(folder))
        {
            rig.Join();
            Assert.True(rig.Close().Clean);
        }

        double[] full;
        using (var rig = Open(folder))
        {
            rig.Join();
            var slot = Flown(rig);
            full = TankHarness.Levels(rig.Hulls, slot);
            var design = rig.Field.Designs[rig.Hulls.Info(slot).Design];
            for (var i = 0; i < full.Length; i++)
                Assert.Equal(BitConverter.DoubleToInt64Bits(design.Tanks[i].Capacity), BitConverter.DoubleToInt64Bits(full[i]));
            rig.Hulls.BlockStates.EmptyTanks(rig.Hulls.Info(slot).BlockState);
            rig.Hulls.State(slot).Fuel = default;
            rig.Tick(5);
            Assert.True(rig.Close().Clean);
        }

        using (var rig = Open(folder))
        {
            rig.Join();
            Assert.All(TankHarness.Levels(rig.Hulls, Flown(rig)), level => Assert.Equal(0.0, level));
            Assert.Equal(default, rig.Hulls.State(Flown(rig)).Fuel);
        }
    }

    [Theory]
    [InlineData("design bytes")]
    [InlineData("design hash")]
    [InlineData("design is blocks")]
    [InlineData("pod is parts")]
    [InlineData("fleet is parts")]
    [InlineData("part count")]
    [InlineData("tank count")]
    [InlineData("tank over capacity")]
    [InlineData("tank not a number")]
    [InlineData("fuel in a lost tank")]
    [InlineData("lost part twice")]
    [InlineData("hit points of a lost part")]
    [InlineData("hit points over the part's")]
    [InlineData("hull points over the design's")]
    [InlineData("charge over the battery")]
    [InlineData("cargo")]
    [InlineData("ore bin")]
    [InlineData("drone bay")]
    [InlineData("drone is a ship", "not a small craft")]
    [InlineData("work drone is a ship", "not a small craft")]
    [InlineData("drone is blocks", "a ship of blocks")]
    [InlineData("work drone is blocks", "a ship of blocks")]
    [InlineData("an escape drone", "calls itself an escape drone")]
    [InlineData("in transit with no drive", "without a jump drive")]
    [InlineData("design the save lacks", "a design the catalogue does not have")]
    [InlineData("a part lost above live parts", "do not hang together")]
    [InlineData("the command part lost", "lost its command part")]
    [InlineData("a wreck in pieces", "do not hang together")]
    public void ASavedPartShipThatDoesNotFitItsDesignIsRefusedWholeAndItsStoreReleased(string what, string? because = null)
    {
        var folder = SaveRig.NewWorld(Shipped);
        int number;
        int tank;
        using (var rig = Open(folder))
        {
            rig.Join();
            var slot = Flown(rig);
            number = rig.Hulls.Info(slot).Design;
            var design = rig.Field.Designs[number];
            tank = design.Tanks[0].Block;
            rig.Tick(20);
            Knock(rig, slot);
            rig.Tick(30);
            Assert.True(rig.Close().Clean);
        }

        // The save as it is loads: every refusal below is of the one thing that was changed.
        using (Open(folder)) { }

        WorldSnapshot Spoil(WorldSnapshot world)
        {
            ref var hull = ref world.Hulls[0];
            Assert.Equal(number, hull.Design);
            switch (what)
            {
                case "design bytes":
                    world.Designs[number][^3] ^= 0x40;
                    world.DesignHashes[number] = SHA256.HashData(world.Designs[number]);
                    break;
                case "design hash":
                    world.DesignHashes[number][5] ^= 1;
                    break;
                case "design is blocks":
                    // The hull's design number names the pod: its parts, hit points and tanks are of another ship.
                    hull.Design = (byte)world.PodDesign;
                    break;
                case "pod is parts":
                    world.PodDesign = number;
                    break;
                case "fleet is parts":
                    world.StartingFleet = [number];
                    break;
                case "part count":
                    hull.Blocks--;
                    world.BlockCount--;
                    break;
                case "tank count":
                    hull.Tanks--;
                    world.TankCount--;
                    break;
                case "tank over capacity":
                    world.TankFuel[hull.TankStart + hull.Tanks - 1] = 1e9;
                    break;
                case "tank not a number":
                    world.TankFuel[hull.TankStart + hull.Tanks - 1] = double.NaN;
                    break;
                case "fuel in a lost tank":
                    // The tank is lost as well, its hit points gone from the hull's total, and still holds its fuel.
                    world.Losses[hull.LossStart + hull.LossCount++] = tank;
                    world.LossCount++;
                    hull.HitTotal -= world.HitPoints[hull.BlockStart + tank];
                    world.HitPoints[hull.BlockStart + tank] = 0;
                    Assert.True(world.TankFuel[hull.TankStart] > 0);
                    break;
                case "lost part twice":
                    Array.Copy(world.Losses, hull.LossStart, world.Losses, hull.LossStart + 1, world.LossCount - hull.LossStart);
                    hull.LossCount++;
                    world.LossCount++;
                    break;
                case "hit points of a lost part":
                    world.HitPoints[hull.BlockStart + world.Losses[hull.LossStart]] = 5f;
                    break;
                case "hit points over the part's":
                    world.HitPoints[hull.BlockStart] *= 4f;
                    break;
                case "hull points over the design's":
                    hull.State.Hull *= 3f;
                    break;
                case "charge over the battery":
                    hull.State.Energy = 1e12f;
                    break;
                case "cargo":
                    hull.CargoCount = 1;
                    world.Cargo[world.CargoCount++] = new HoldContainer(0, 0, -1, 0, 1f, default);
                    break;
                case "ore bin":
                    hull.Bins = 1;
                    world.OreBins[world.BinCount++] = new OreBin { Resource = -1 };
                    break;
                case "drone bay":
                    hull.Bays = 1;
                    world.BayStocked[world.BayCount] = 1;
                    world.BayRebuild[world.BayCount++] = 0;
                    break;
                case "drone is a ship":
                    // Of the right kind (parts) but no small craft: a pilot would step out into a Skiff.
                    world.DroneDesign = number;
                    break;
                case "work drone is a ship":
                    world.WorkDroneDesign = number;
                    break;
                case "drone is blocks":
                    // The shipped drones are ships of parts; their code reads no blocks for them.
                    world.DroneDesign = world.PodDesign;
                    break;
                case "work drone is blocks":
                    world.WorkDroneDesign = world.PodDesign;
                    break;
                case "an escape drone":
                    // Only the drone design is ever an escape drone. As one, the part ship would be spared the room
                    // other hulls leave, refuse ejecting, and be destroyed when its owner took another ship.
                    hull.EscapeDrone = true;
                    break;
                case "in transit with no drive":
                    // The drive on the cockpit's back is lost (nothing hangs on it, so the hull is whole), yet the
                    // hull is in the tunnel: the step would carry it at the drive's speed on no drive at all.
                    LosePart(world, ref hull, 20);
                    hull.State.Jump = JumpPhase.Tunnel;
                    hull.State.JumpTunnelSeconds = 10f;
                    hull.State.JumpTunnelElapsed = 1.0;
                    hull.Order = new HullOrder { Kind = OrderKind.Jump, Target = hull.State.Position + new Vector3(0, 0, -300_000) };
                    break;
                case "design the save lacks":
                    // The part ship is the last design the save has. Without it there, the server that hands part
                    // ships out adds it at the very number the hull names: a design the save never had.
                    Assert.Equal(world.DesignCount - 1, number);
                    world.DesignCount--;
                    break;
                case "a part lost above live parts":
                    // The fuselage is gone and what hung on it is still the ship's. No tick leaves a hull so: the
                    // branches below a lost part leave in the tick it goes, before any save is taken.
                    LosePart(world, ref hull, 1);
                    break;
                case "the command part lost":
                    // What is left hangs together, and it is nobody's ship: a ship without its command part has ended.
                    LosePart(world, ref hull, 0);
                    break;
                case "a wreck in pieces":
                    // With no owner the same hull may lack its command part, but not be in two pieces.
                    hull.Owner = 0;
                    LosePart(world, ref hull, 0);
                    LosePart(world, ref hull, 2);
                    break;
                default:
                    throw new InvalidOperationException(what);
            }

            return world;
        }

        var refusal = Assert.Throws<InvalidDataException>(() => Open(folder, edit: Spoil));
        output.WriteLine($"{what}: {refusal.Message}");
        if (because is not null) Assert.Contains(because, refusal.Message);
        Assert.False(folder.Leased);

        // And nothing of the store was written: the world is still the one that loads.
        using (Open(folder)) { }
    }

    /// <summary>Takes a part from a saved hull as a hit that destroyed it would have: lost, with no hit points left.</summary>
    private static void LosePart(WorldSnapshot world, ref SavedHull hull, int part)
    {
        world.Losses[hull.LossStart + hull.LossCount++] = part;
        world.LossCount++;
        hull.HitTotal -= world.HitPoints[hull.BlockStart + part];
        world.HitPoints[hull.BlockStart + part] = 0;
    }

    [Fact]
    public void AShipThatCameApartAndItsWrecksLoadAndFlyOnBitForBitAsTheOnesThatWereNeverSaved()
    {
        // As for one ship: the first server is never closed, the second is the world of one of its saves, and from
        // that tick on the two hold the same hulls to the last bit. Here the ship has come apart by its tree: it
        // flies on what hangs on its command part, and its branches drift as wrecks, one of them split again.
        var folder = SaveRig.NewWorld(Shipped);
        using var first = Open(folder);
        first.Join();
        var slot = Flown(first);
        var design = first.Field.Designs[first.Hulls.Info(slot).Design];
        Assert.NotNull(design.Parts);
        first.Tick(20);
        Knock(first, slot);
        first.Tick(10);

        void Hit(SaveRig rig, ulong entity, int part)
        {
            for (var i = 0; i < rig.Hulls.Slots; i++)
            {
                if (!rig.Hulls.IsAliveAt(i) || rig.Hulls.Info(i).Entity != entity) continue;
                Assert.True(rig.Hulls.BlockStates.Hit(rig.Hulls.Info(i).BlockState, part, 1e9f), $"part {part} of hull {entity}");
                rig.Hulls.Info(i).DamageTick = rig.WorldTick;
                return;
            }

            Assert.Fail($"no hull {entity}");
        }

        ulong WreckWith(SaveRig rig, int part)
        {
            for (var i = 0; i < rig.Hulls.Slots; i++)
                if (rig.Hulls.IsAliveAt(i) && rig.Hulls.Info(i).Wreck && BlockSet.Has(rig.Hulls.Blocks(i), part)) return rig.Hulls.Info(i).Entity;
            Assert.Fail($"no wreck with part {part}");
            return 0;
        }

        Dictionary<ulong, Print> Prints(SaveRig rig)
        {
            var prints = new Dictionary<ulong, Print>();
            for (var i = 0; i < rig.Hulls.Slots; i++)
                if (rig.Hulls.IsAliveAt(i)) prints.Add(rig.Hulls.Info(i).Entity, Print.Of(rig, i));
            return prints;
        }

        // The middle bay goes: the last bay's piece leaves with the tank and its fuel, and three single parts.
        var ship = first.Hulls.Info(slot).Entity;
        Hit(first, ship, 4);
        first.Tick(30);
        Assert.Equal(5, first.Hulls.Count);

        // The wreck with the tank loses its bay: the tank and engine stay it, its other parts each go their own way.
        Hit(first, WreckWith(first, 6), 5);
        first.Tick(30);
        Assert.Equal(8, first.Hulls.Count);

        var flown = new Dictionary<long, Dictionary<ulong, Print>>();
        void Fly(int ticks)
        {
            for (var n = 0; n < ticks; n++)
            {
                first.Tick();
                flown[first.WorldTick] = Prints(first);
            }
        }

        flown[first.WorldTick] = Prints(first);
        var commits = folder.Commits;
        first.Autosave(wait: false);
        flown[first.WorldTick] = Prints(first);
        first.WaitIdle();
        Assert.Equal(commits + 1, folder.Commits);
        var saved = folder.Bytes!.ToArray();
        var world = folder.Decode();
        Assert.Equal(8, world.HullCount);
        Assert.Equal(7, world.Hulls.AsSpan(0, world.HullCount).ToArray().Count(hull => hull.Owner == 0));

        // After the save both worlds lose the same parts between the same ticks: the ship its adapter, so the first
        // bay with its reactor leaves, and a wreck its tank, so nothing leaves.
        Fly(200);
        var again = first.WorldTick;
        var tanked = WreckWith(first, 6);
        Hit(first, ship, 2);
        Hit(first, tanked, 6);
        Fly(400);
        Assert.Equal(9, first.Hulls.Count);

        using var second = Open(new MemoryWorld { Bytes = saved, Generation = 1 });
        Assert.Equal(8, second.Hulls.Count);
        var at = second.WorldTick;
        Assert.True(flown.ContainsKey(at), $"the save is of tick {at}");
        void Same(string when)
        {
            var theirs = flown[second.WorldTick];
            var ours = Prints(second);
            Assert.Equal(theirs.Keys.Order(), ours.Keys.Order());
            foreach (var (entity, print) in theirs)
                Assert.True(print == ours[entity], $"{when}, hull {entity}:\n{print}\n{ours[entity]}");
        }

        Same("as loaded");
        second.Join();
        var compared = 0;
        var moving = 0;
        while (flown.ContainsKey(second.WorldTick + 1))
        {
            if (second.WorldTick == again)
            {
                Hit(second, ship, 2);
                Hit(second, tanked, 6);
            }

            second.Tick();
            Same($"tick {second.WorldTick}, {second.WorldTick - at} after the load");
            compared++;
        }

        for (var i = 0; i < second.Hulls.Slots; i++)
            if (second.Hulls.IsAliveAt(i) && second.Hulls.Info(i).Wreck && second.Hulls.State(i).Velocity.Length() > 20f && second.Hulls.State(i).AngularVelocity.Length() > 0.2f) moving++;
        Assert.Equal(9, second.Hulls.Count);
        Assert.True(compared >= 590 && moving >= 6, $"{compared} ticks were compared, {moving} wrecks moving and turning");
        output.WriteLine($"{compared} ticks after the load agree to the bit for {second.Hulls.Count} hulls: the ship and {second.Hulls.Count - 1} wrecks, {moving} of them tumbling at over 20 m/s");
    }

    [Fact]
    public void ASavedHullWithAFlagTheCodecDoesNotKnowIsRefused()
    {
        var folder = SaveRig.NewWorld(Shipped);
        using (var rig = Open(folder))
        {
            rig.Join();
            rig.Tick(20);
            Assert.True(rig.Close().Clean);
        }

        // The one byte that differs between a hull saved out of a cold cloud and in one is its flags byte.
        Assert.True(WorldSnapshotCodec.TryDecode(folder.Bytes, SaveLimits.Default, out var world, out var error), error);
        world.Hulls[0].Cold = false;
        var plain = WorldSnapshotCodec.Encode(world);
        world.Hulls[0].Cold = true;
        var cold = WorldSnapshotCodec.Encode(world);
        var flags = Enumerable.Range(0, plain.Length).Single(i => plain[i] != cold[i]);
        Assert.Equal(plain[flags] | 2, cold[flags]);
        Assert.True(WorldSnapshotCodec.TryDecode(cold, SaveLimits.Default, out var back, out error), error);
        Assert.True(back.Hulls[0].Cold);

        // Two bits are known, the escape drone and the cold; a save with any other is refused.
        for (var bit = 2; bit < 8; bit++)
        {
            var spoiled = (byte[])plain.Clone();
            spoiled[flags] |= (byte)(1 << bit);
            Assert.False(WorldSnapshotCodec.TryDecode(spoiled, SaveLimits.Default, out _, out error), $"bit {bit}");
            Assert.Equal("a hull's record is malformed", error);
        }
    }

    [Fact]
    public void AShipOfBlocksSavedInTransitWithoutAJumpDriveIsRefused()
    {
        // The same rule as a part ship's (the case "in transit with no drive" above), for the ship of blocks a
        // server without part ships gives: its drive block lost while it is in the tunnel, which nothing can do.
        var folder = SaveRig.NewWorld(Shipped);
        int number;
        using (var rig = Open(folder, partShips: false))
        {
            rig.Join();
            number = rig.Hulls.Info(Flown(rig)).Design;
            Assert.Null(rig.Field.Designs[number].Parts);
            rig.Tick(20);
            Assert.True(rig.Close().Clean);
        }

        WorldSnapshot Spoil(WorldSnapshot world, bool loseDrive)
        {
            ref var hull = ref world.Hulls[0];
            Assert.Equal(number, hull.Design);
            hull.State.Jump = JumpPhase.Tunnel;
            hull.State.JumpTunnelSeconds = 10f;
            hull.State.JumpTunnelElapsed = 1.0;
            hull.Order = new HullOrder { Kind = OrderKind.Jump, Target = hull.State.Position + new Vector3(0, 0, -300_000) };
            if (!loseDrive) return world;

            var boxes = Shipped.Designs[number].Boxes;
            var drive = -1;
            for (var i = 0; i < boxes.Length && drive < 0; i++)
                if (boxes[i].Type.Ftl != FtlKind.None) drive = i;
            Assert.True(drive >= 0, "the ship has a jump drive");
            Array.Copy(world.Losses, hull.LossStart + hull.LossCount, world.Losses, hull.LossStart + hull.LossCount + 1, world.LossCount - hull.LossStart - hull.LossCount);
            world.Losses[hull.LossStart + hull.LossCount++] = drive;
            world.LossCount++;
            for (var i = 1; i < world.HullCount; i++) world.Hulls[i].LossStart++;
            hull.HitTotal -= world.HitPoints[hull.BlockStart + drive];
            world.HitPoints[hull.BlockStart + drive] = 0;
            return world;
        }

        // In transit with its drive the ship loads, so the refusal is of the drive that is gone.
        using (Open(folder, partShips: false, edit: world => Spoil(world, loseDrive: false))) { }
        var refusal = Assert.Throws<InvalidDataException>(() => Open(folder, partShips: false, edit: world => Spoil(world, loseDrive: true)));
        output.WriteLine(refusal.Message);
        Assert.Contains("without a jump drive", refusal.Message);
        Assert.False(folder.Leased);
    }

    [Fact]
    public void ARealClientFliesAPartShipSavesItAndFindsItWhereItWasWithNothingToCorrect()
    {
        // A world on a server ticked by hand, with a real client on the in-process link: the owner. It flies, a
        // thruster is shot away, it flies on and the world is closed in mid-manoeuvre. The world is opened again by
        // a new server and a new client, which is given the same hull where it was and predicts it from there.
        var folder = SaveRig.NewWorld(Shipped);
        HullState state;
        ulong[] alive;
        double[] tanks;
        float[] points;
        ulong entity;
        using (var rig = World(folder, out _))
        {
            Assert.NotNull(rig.Design.Parts);
            rig.Fly(new PlayerControls { Forward = 1, Roll = 1, Boost = true }, 180);
            Assert.True(rig.Hulls.BlockStates.Hit(rig.Info.BlockState, PartOf(rig.Design, "thruster"), 1e9f));
            rig.Fly(new PlayerControls { Strafe = 1, Vertical = -1, Roll = -1 }, 150);
            rig.Reset();
            rig.Fly(new PlayerControls { Forward = 1, Strafe = -1, Roll = 1 }, 120);
            rig.AssertNeverCorrected("before the save");

            // The close freezes the world between two intervals; what is read here is what the final save holds.
            rig.Server.BeginClose();
            for (var n = 0; n < 20000 && !rig.Server.Close.Completed; n++)
            {
                rig.Step();
                Thread.Sleep(1);
            }

            Assert.True(rig.Server.Close.Clean);
            state = rig.State;
            alive = rig.Hulls.Blocks(rig.Slot).ToArray();
            tanks = TankHarness.Levels(rig.Hulls, rig.Slot);
            points = rig.Hulls.BlockHp(rig.Slot).ToArray();
            entity = rig.Info.Entity;
            Assert.True(state.Velocity.Length() > 30f && state.AngularVelocity.Length() > 0.3f, $"saved in mid-manoeuvre: {state.Velocity.Length():0.0} m/s, {state.AngularVelocity.Length():0.00} rad/s");
        }

        Assert.True(folder.Clean);
        var saved = folder.Decode();
        Assert.Equal(1, saved.HullCount);

        // A save holds each tank and not their sum, which a load adds up again.
        var kept = saved.Hulls[0].State;
        Assert.Equal(default, kept.Fuel);
        kept.Fuel = state.Fuel;
        Assert.Equal(state, kept);
        Assert.Equal(tanks.Select(BitConverter.DoubleToInt64Bits), saved.TankFuel.Take(saved.TankCount).Select(BitConverter.DoubleToInt64Bits));

        using (var rig = World(folder, out var before))
        {
            // The rig's own start flew the hull on; what it loaded is what the save held.
            Assert.Equal(state, before.State);
            Assert.Equal(alive, before.Alive);
            Assert.Equal(points, before.Points);
            Assert.Equal(tanks.Select(BitConverter.DoubleToInt64Bits), before.Tanks.Select(BitConverter.DoubleToInt64Bits));
            Assert.Equal(1, rig.Hulls.Count);
            Assert.Equal(entity, rig.Info.Entity);
            Assert.Equal(alive, rig.Hulls.Blocks(rig.Slot).ToArray());
            Assert.Equal(rig.Hulls.Blocks(rig.Slot).ToArray(), rig.View().Blocks.ToArray());
            rig.Fly(new PlayerControls { Forward = 1, Roll = -1, Boost = true }, 240);
            rig.Fly(new PlayerControls { Strafe = 1, Vertical = 1 }, 180);
            rig.Fly(default, 300);
            rig.AssertNeverCorrected("after the load");
            output.WriteLine($"after the load: {rig.Figures}");
        }
    }

    /// <summary>What a world's first hull was when its server was made, before anything flew.</summary>
    internal readonly record struct Loaded(HullState State, ulong[] Alive, float[] Points, double[] Tanks);

    /// <summary>
    /// A saved world on a server that hands out part ships, with one real client on the in-process link, which is
    /// the world's local owner: a first time it is given a part ship, later it finds its own again.
    /// </summary>
    internal static PartShipRig World(MemoryWorld folder, out Loaded loaded, GameContent? content = null)
    {
        var open = MemoryWorldStore.Open(folder, SaveCompatibility.Of(content ?? Shipped));
        Assert.Equal(OpenOutcome.Opened, open.Outcome);
        Loaded first = default;
        var rig = new PartShipRig(configure: (clock, players) => new ServerConfig
        {
            MaxPlayers = players,
            Clock = clock,
            FirstShip = FirstShipChoice.Example,
            World = new WorldPersistence(open.Store!, open.Snapshot!, open.Generation) { FinalRetryMilliseconds = 1 },
        }, content: content, started: server =>
        {
            var hulls = MiningFixtures.Field<HullStore>(server, "_hulls");
            if (hulls.Count > 0)
                first = new Loaded(hulls.State(0), hulls.Blocks(0).ToArray(), hulls.BlockHp(0).ToArray(), TankHarness.Levels(hulls, 0));
        });
        loaded = first;
        return rig;
    }
}
