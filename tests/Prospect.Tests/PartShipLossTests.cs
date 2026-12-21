using System.Numerics;
using System.Reflection;
using Prospect.Game.Client;
using Prospect.Game.Persistence;
using Prospect.Game.Protocol;
using Prospect.Game.Server;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// Loss follows the tree in a session (docs/roadmap/ships-rework.md, "P4 as built"): a lost part takes its branch,
/// the branch leaves as one wreck, a ship without its command part ends, and what is left flies on agreed between
/// the server and a client that predicts. The rule itself is held by <see cref="PartBranchesTests"/>.
/// The example ship's parts are named there: 0 cockpit, 1 fuselage, 2 adapter, bays 3, 4 and 5, 6 tank, 7 engine.
/// </summary>
public class PartShipLossTests(ITestOutputHelper output)
{
    private const int Cockpit = 0, Fuselage = 1, Adapter = 2, FirstBay = 3, MiddleBay = 4, LastBay = 5, Tank = 6, Engine = 7;

    /// <summary>The slots of the wrecks a server holds, oldest first.</summary>
    private static int[] Wrecks(HullStore hulls)
    {
        var wrecks = new List<int>();
        for (var i = 0; i < hulls.Slots; i++)
            if (hulls.IsAliveAt(i) && hulls.Info(i).Wreck) wrecks.Add(i);
        wrecks.Sort((a, b) => hulls.Info(a).Entity.CompareTo(hulls.Info(b).Entity));
        return [.. wrecks];
    }

    /// <summary>The parts a hull still has, by index.</summary>
    private static int[] Parts(HullStore hulls, int slot)
    {
        var parts = new List<int>();
        foreach (var part in BlockSet.Each(hulls.Blocks(slot))) parts.Add(part);
        return [.. parts];
    }

    private static void Hit(PartShipRig rig, int slot, int part)
    {
        Assert.True(rig.Hulls.BlockStates.Hit(rig.Hulls.Info(slot).BlockState, part, 1e9f), $"part {part} should be destroyed");
        rig.Hulls.Info(slot).DamageTick = rig.Tick;
    }

    /// <summary>
    /// The shipped content with sight enough for a second player to keep a drifting wreck in view whatever gas lies
    /// between and whatever the ship has lost: everything within 4 km is seen by proximity alone.
    /// </summary>
    private static GameContent FarSight(ContentCopy files)
    {
        files.Replace("rules/exploration.json", "\"proximityRadius\": 250", "\"proximityRadius\": 4000");
        return files.Load();
    }

    [Fact]
    public void TheOutriggerFliesReloadsAndShedsOnlyTheBrokenHardpointsBranch()
    {
        using var files = new ContentCopy();
        var content = files.Replace("ships/fleet.json", "\"file\": \"skiff\"", "\"file\": \"outrigger\"").Load();
        var folder = SaveRig.NewWorld(content);
        using (var rig = PartShipSaveTests.World(folder, out _, content))
        {
            rig.Fly(new PlayerControls { Forward = 1 }, 120);
            Assert.True(rig.State.Velocity.Length() > 1, $"velocity {rig.State.Velocity}, fuel {rig.State.Fuel}, energy {rig.State.Energy}");
            rig.Server.BeginClose();
            for (var n = 0; n < 20000 && !rig.Server.Close.Completed; n++)
            {
                rig.Step();
                Thread.Sleep(1);
            }
            Assert.True(rig.Server.Close.Clean);
        }

        using var loaded = PartShipSaveTests.World(folder, out _, content);
        var left = PartShipSaveTests.PartOf(loaded.Design, "hardpoint");
        var right = PartShipSaveTests.PartOf(loaded.Design, "hardpoint", 1);
        Hit(loaded, loaded.Slot, left);
        loaded.Step(6);
        var wreck = Assert.Single(Wrecks(loaded.Hulls));
        Assert.Equal(new[] { left + 1, left + 2 }, Parts(loaded.Hulls, wreck));
        Assert.Contains(right, Parts(loaded.Hulls, loaded.Slot));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void APredictedTankStrikeShedsTheEngineUntilTheServerDecides(bool confirmed)
    {
        using var rig = new PartShipRig(configure: PartShipRig.OpenSpace);
        var hulls = rig.Hulls;
        // Let the ram reach the tank throughout prediction and confirmation.
        rig.State.Shield = 0;
        rig.State.ShieldOffline = true;
        rig.State.ShieldCooldown = rig.Design.Flight.ShieldDelay;
        hulls.BlockStates.SetHitPoints(rig.Info.BlockState, Tank, 0.01f);
        var pod = (byte)rig.Server.Content.StarterDesign;
        var target = rig.State.Position + HullRotation.Rotate(rig.Design.BlockOffsets[Tank], rig.State.Orientation);
        var across = HullRotation.Rotate(Vector3.UnitY, rig.State.Orientation);
        var rammer = hulls.Create(900, pod, rig.Field.Designs[pod], target + across * 10);
        hulls.State(rammer.Index).Velocity = across * -18;

        // The client flies both hulls ahead. Wait for its own collision, before the server reaches the impact.
        var near = rig.Near;
        for (var n = 0; n < 60 && BlockSet.Has(near.Blocks(0), Tank); n++) rig.Step();
        Assert.False(BlockSet.Has(near.Blocks(0), Tank), $"contacts {rig.Contacts}, predicted {string.Join(',', Parts(near, 0))}");
        Assert.Equal(0u, hulls.Revision(rig.Slot));
        Assert.Equal(0u, rig.View().Revision);
        Assert.True(BlockSet.Has(rig.View().Blocks.Span, Engine));
        output.WriteLine($"parts {string.Join(',', Parts(near, 0))}");
        var shed = !BlockSet.Has(near.Blocks(0), Engine);

        // In the second run the server moves the other hull out of the way before it can strike.
        if (!confirmed) hulls.State(rammer.Index).Position += across * 200;
        rig.Reset();
        rig.Step(12);
        output.WriteLine($"confirmed {confirmed}, shed {shed}: {rig.Figures}");
        Assert.True(shed);
        Assert.Equal(confirmed ? 2u : 0u, hulls.Revision(rig.Slot));
        Assert.Equal(hulls.Revision(rig.Slot), rig.View().Revision);
        Assert.Equal(hulls.Blocks(rig.Slot).ToArray(), near.Blocks(0).ToArray());
        Assert.Equal(hulls.Blocks(rig.Slot).ToArray(), rig.View().Blocks.ToArray());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(253)]
    public void LosingEveryFuselageAtThePartLimitKeepsTheNewestPieces(int ships)
    {
        var content = GameContent.Load();
        var parts = PartAdmissionTests.Dense(content.Parts, 30);
        Assert.Equal(128, parts.Length);
        var leaves = Enumerable.Range(1, parts.Length - 1).Where(i => parts[i].Type != "fuselage" && parts[i].Parent != 0).ToArray();
        var bytes = HostileParts.Design(content.Parts, parts);
        var design = DesignBytes.Decode(bytes, System.Security.Cryptography.SHA256.HashData(bytes), content);
        var index = (byte)content.Designs.Length;
        content = content.WithCatalogue([.. content.Designs, design], content.DroneDesign, [], content.WorkDroneDesign, content.StarterDesign);
        using var server = new ServerHost(new ServerConfig { MaxPlayers = 1 }, content, []);
        var hulls = MiningFixtures.Field<HullStore>(server, "_hulls");
        var tick = WreckageTests.Tick(server);

        void Damage(int n)
        {
            var ship = hulls.Create(1, index, design, new Double3(n * 1000, 0, 0));
            for (var i = 1; i < parts.Length; i++)
                if (parts[i].Type == "fuselage") hulls.BlockStates.Lose(hulls.Info(ship.Index).BlockState, i);
        }

        // Warm up the split and the sector lookup before measuring the pass alone.
        Damage(0);
        tick();
        hulls.Clear();
        for (var n = 0; n < ships; n++) Damage(n);

        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        tick();
        var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(start);
        output.WriteLine($"{ships} ships: {elapsed.TotalMilliseconds:F3} ms");
        var wrecks = Wrecks(hulls);
        Assert.Equal([leaves[^1]], Parts(hulls, wrecks[^1]));
        Assert.Equal([leaves[^2]], Parts(hulls, wrecks[^2]));
        // Even pieces evicted during the pass consume their entity number, just as before deferred construction.
        Assert.Equal((ulong)((ships + 1) * leaves.Length), hulls.Info(wrecks[^1]).Entity);
        if (ships == 253)
        {
            Assert.Equal(2, wrecks.Length);
            // Leave room for debug builds and competing tests. Building all 24,000 pieces takes seconds.
            Assert.True(elapsed.TotalMilliseconds < 750, $"The split took {elapsed.TotalMilliseconds:F3} ms");
        }
    }

    [Fact]
    public void ThePilotSeesTheDroneAtOnceEvenWhenEveryHullIsInView()
    {
        using var files = new ContentCopy();
        using var rig = new PartShipRig(configure: PartShipRig.OpenSpace, content: FarSight(files));
        var hulls = rig.Hulls;
        var drone = (byte)rig.Server.Content.DroneDesign;
        while (hulls.Count < 255)
        {
            var n = hulls.Count;
            var hull = hulls.Create(0, drone, rig.Field.Designs[drone], rig.State.Position + new Double3(n % 16 * 20, 60 + n / 16 * 20, 0));
            hulls.Info(hull.Index).Wreck = n <= 3;
        }

        rig.Step(60);
        Hit(rig, rig.Slot, Tank);
        rig.Step(18);
        Hit(rig, rig.Slot, Cockpit);
        rig.Step(12);
        Assert.True(hulls.Info(rig.Slot).EscapeDrone);
        Assert.True(rig.Snap().OwnIsDrone);
        Assert.Equal(hulls.HandleAt(rig.Slot).Packed, rig.View().Id);
    }

    [Fact]
    public void AFullRemoteTableReplacesThePreviousOccupantOfAServerSlot()
    {
        using var rig = new PartShipRig(configure: PartShipRig.OpenSpace);
        var hulls = rig.Hulls;
        var drone = (byte)rig.Server.Content.DroneDesign;
        var first = default(HullHandle);
        for (var i = 0; i < 64; i++)
        {
            var hull = hulls.Create(900, drone, rig.Field.Designs[drone], rig.State.Position + new Double3(i % 8 * 15, 50 + i / 8 * 15, 0));
            if (i == 0) first = hull;
        }

        rig.Step(60);
        Assert.NotNull(rig.Seen(first.Packed));
        var position = hulls.State(first.Index).Position;
        hulls.Destroy(first);
        var next = hulls.Create(900, drone, rig.Field.Designs[drone], position);
        Assert.Equal(first.Index, next.Index);
        rig.Step(24);
        Assert.Null(rig.Seen(first.Packed));
        Assert.NotNull(rig.Seen(next.Packed));

        // Exercise the table's own guard even though the replica also rejects this generation upstream.
        var world = typeof(ClientSession).GetField("_world", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(rig.Clients[0]);
        var store = typeof(ClientWorld).GetMethod("StoreRemote", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var late = new HullRecord { Id = first.Packed, Design = drone };
        Assert.Equal(-1, store.Invoke(world, [late, rig.Tick, rig.Tick]));

        // The late record neither brought the old hull back nor displaced the one that holds its slot now.
        rig.Step(2);
        Assert.Null(rig.Seen(first.Packed));
        Assert.NotNull(rig.Seen(next.Packed));
    }

    [Fact]
    public void TotalDestructionKeepsTheCommandPartsSpeed()
    {
        using var rig = new PartShipRig(configure: PartShipRig.OpenSpace);
        rig.State.Velocity = new Vector3(12, 10, 6);
        foreach (var part in Parts(rig.Hulls, rig.Slot)) Hit(rig, rig.Slot, part);
        WreckageTests.Tick(rig.Server)();
        Assert.True(rig.Info.EscapeDrone);
        Assert.Equal(new Vector3(12, 10, 6), rig.State.Velocity);
    }

    [Fact]
    public void ABranchKnockedOffInMidManoeuvreLeavesAsWrecksAndBothSidesFlyOnWithWhatIsLeft()
    {
        using var files = new ContentCopy();
        using var rig = new PartShipRig(clients: 2, configure: PartShipRig.OpenSpace, content: FarSight(files));
        var hulls = rig.Hulls;
        var design = rig.Design;
        Assert.Equal(21, design.BlockCount);

        // The controls are held across each loss: the client has flown some ticks on with the branch when it hears.
        int Hold(PlayerControls controls, int ticks)
        {
            rig.Clients[0].Input.Submit(controls);
            var least = int.MaxValue;
            for (var n = 0; n < ticks; n++)
            {
                var seen = rig.LastCorrection.Count;
                rig.Step();
                if (rig.LastCorrection.Count != seen) least = Math.Min(least, rig.LastCorrection.Ahead);
            }

            return least;
        }

        void Lose(string what, int part, int[] kept, int[][] left, PlayerControls held, PlayerControls after)
        {
            var lead = Hold(held, 90);
            rig.AssertNeverCorrected($"before the {what} went");
            Assert.True(lead >= 3, $"the client flew {lead} ticks ahead of the server");
            var before = Wrecks(hulls).Length;
            var fuel = TankHarness.Levels(hulls, rig.Slot).Sum();

            Hit(rig, rig.Slot, part);
            rig.Reset();
            lead = Hold(held, 12);
            output.WriteLine($"the {what} went: {rig.Figures}, {lead} ticks ahead at least");
            Assert.True(lead >= 3, $"the client flew {lead} ticks ahead of the server as it heard");
            Assert.True(rig.Corrected <= 1, $"a branch that left costs one corrected snapshot at most: {rig.Figures}");

            // The ship keeps what hangs on its command part; each branch below the lost part is one wreck.
            Assert.True(hulls.IsAliveAt(rig.Slot));
            Assert.Equal(kept, Parts(hulls, rig.Slot));
            Assert.Equal(hulls.Blocks(rig.Slot).ToArray(), rig.View().Blocks.ToArray());
            var wrecks = Wrecks(hulls)[before..];
            Assert.Equal(left.Length, wrecks.Length);
            var wreckFuel = 0.0;
            for (var i = 0; i < left.Length; i++)
            {
                var wreck = wrecks[i];
                Assert.Equal(left[i], Parts(hulls, wreck));
                Assert.Equal((0u, rig.Info.Design), (hulls.Info(wreck).Owner, hulls.Info(wreck).Design));
                Assert.True(hulls.Flight(wreck).Wreck, "a wreck's figures are a wreck's");
                Assert.Equal(default, hulls.State(wreck).Thrust);
                wreckFuel += TankHarness.Levels(hulls, wreck).Sum();

                // Both players are told of it, as of any hull they may see, and are shown the parts it has.
                var id = hulls.HandleAt(wreck).Packed;
                for (var client = 0; client < 2; client++)
                {
                    var seen = rig.Seen(id, client);
                    Assert.True(seen is not null, $"client {client} sees the wreck of the {what}");
                    Assert.Equal(0u, seen!.Value.Owner);
                    Assert.Equal(hulls.Blocks(wreck).ToArray(), seen.Value.Blocks.ToArray());
                    Assert.Equal(default, seen.Value.Thrust);
                }
            }

            // Fuel went nowhere but into the engine, for the twelve ticks since, and out with a tank that was lost.
            var now = TankHarness.Levels(hulls, rig.Slot).Sum() + wreckFuel;
            Assert.True(now <= fuel && (part == Tank || now > fuel - 40.0), $"{fuel:0.000} kg before, {now:0.000} kg in the ship and its wrecks");
            Assert.Equal(hulls.Blocks(rig.Slot).ToArray(), rig.Seen(rig.Own, 1)!.Value.Blocks.ToArray());

            // From then on both fly what is left, the manoeuvre still going on.
            rig.Reset();
            lead = Math.Min(Hold(held, 120), Hold(after, 180));
            Assert.True(lead >= 3);
            rig.AssertNeverCorrected($"after the {what} went");
            output.WriteLine($"after the {what}: {rig.Figures}");
        }

        // The tank, under boost: the engine hung on it and leaves alone, dry. Then the last bay, in a turn on the
        // gyro: its thrusters and batteries each leave. Then the middle bay with what the last bay still was.
        Lose("tank", Tank, [0, 1, 2, 3, 4, 5, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20], [[Engine]],
            new PlayerControls { Forward = 1, Boost = true, Roll = 1 }, new PlayerControls { Forward = -1, Strafe = 1 });
        Lose("last bay", LastBay, [0, 1, 2, 3, 4, 12, 13, 14, 15, 16, 17, 18, 19, 20], [[8], [9], [10], [11]],
            new PlayerControls { Align = true, Aim = rig.Aim(2.4f, 0.5f), Forward = 1 }, new PlayerControls { Roll = -1, Strafe = 1 });
        Lose("adapter", Adapter, [0, 1, 18, 19, 20], [[3, 4, 12, 13, 14, 15, 16, 17]],
            new PlayerControls { Roll = 1, Vertical = 1 }, new PlayerControls { Align = true, Aim = rig.Aim(-1.6f, -0.3f) });
        Assert.Equal(6, Wrecks(hulls).Length);
        Assert.Equal(0, rig.Contacts);
    }

    [Fact]
    public void TheSplitConservesMassMomentumTheMassCentreFuelAndHitPoints()
    {
        // The split alone, with no step of flight in it: the wreckage pass is run by hand on a ship that is thrown
        // forward and tumbling, part empty and knocked about, at an attitude of its own.
        foreach (var (what, lost, ends) in new[] { ("tank", Tank, false), ("middle bay", MiddleBay, false), ("fuselage", Fuselage, false), ("command part", Cockpit, true) })
        {
            using var rig = new PartShipRig(configure: PartShipRig.OpenSpace);
            var hulls = rig.Hulls;
            var states = hulls.BlockStates;
            var design = rig.Design;
            var slot = rig.Slot;
            rig.Drain(slot);
            var points = design.IntactHitPoints;
            foreach (var part in new[] { Engine, 12, 17, 1 })
                Assert.False(states.Hit(rig.Info.BlockState, part, points[part] * 0.3f));
            rig.State.Orientation = PartHull.Settle(Quaternion.Normalize(new Quaternion(0.21f, -0.48f, 0.13f, 0.84f)));
            rig.State.Velocity = new Vector3(14f, -6f, -52f);
            rig.State.AngularVelocity = new Vector3(0.9f, -1.4f, 0.6f);

            // The part is destroyed: it and what it held are gone. What is left is measured before any of it leaves.
            Assert.True(states.Hit(rig.Info.BlockState, lost, 1e9f));
            rig.Field.Refit(slot);
            var before = rig.State;
            var mass = (double)hulls.Flight(slot).Mass;
            var centre = hulls.Flight(slot).CenterOfMass;
            var alive = hulls.Blocks(slot).ToArray();
            var hit = hulls.BlockHp(slot).ToArray();
            var tanks = TankHarness.Levels(hulls, slot);
            var count = hulls.Count;
            WreckageTests.Tick(rig.Server)();

            // Every hull the ship became: itself, unless it ended, and its wrecks.
            var pieces = new List<int>();
            if (ends) Assert.False(hulls.IsAlive(new HullHandle(slot, (int)(rig.Own >> 16))), "a ship without its command part has ended");
            else pieces.Add(slot);
            pieces.AddRange(Wrecks(hulls));
            Assert.True(pieces.Count >= 2 || ends);

            var massSum = 0.0;
            var moment = Vector3.Zero;
            var momentum = Vector3.Zero;
            var union = new ulong[alive.Length];
            var hitSum = new float[hit.Length];
            var tankSum = new double[tanks.Length];
            var parts = 0;
            var worst = 0f;
            foreach (var piece in pieces)
            {
                var state = hulls.State(piece);
                var flight = hulls.Flight(piece);
                Assert.Equal(before.Position, state.Position);
                Assert.Equal(before.Orientation, state.Orientation);
                Assert.Equal(before.AngularVelocity, state.AngularVelocity);

                // A piece's mass centre goes as that point of the ship went.
                var expected = before.Velocity + HullRotation.Rotate(Vector3.Cross(before.AngularVelocity, flight.CenterOfMass - centre), before.Orientation);
                worst = Math.Max(worst, (state.Velocity - expected).Length());
                massSum += flight.Mass;
                moment += flight.CenterOfMass * flight.Mass;
                momentum += state.Velocity * flight.Mass;
                Assert.Equal((float)states.HitTotal(hulls.Info(piece).BlockState), state.Hull);
                foreach (var part in BlockSet.Each(hulls.Blocks(piece)))
                {
                    Assert.False(BlockSet.Has(union, part), $"part {part} is in two hulls");
                    BlockSet.Add(union, part);
                    parts++;
                }

                var points2 = hulls.BlockHp(piece);
                for (var i = 0; i < hit.Length; i++) hitSum[i] += points2[i];
                var levels = TankHarness.Levels(hulls, piece);
                for (var i = 0; i < tanks.Length; i++) tankSum[i] += levels[i];
                if (piece == slot) continue;
                Assert.Equal((0u, true, 0f), (hulls.Info(piece).Owner, flight.Wreck, state.Energy));
                Assert.False(state.Boosting);
            }

            // Every live part is in exactly one hull, with the hit points it had and the fuel its tank held, to the bit.
            Assert.Equal(alive, union);
            Assert.Equal(BlockSet.Count(alive), parts);
            Assert.Equal(hit, hitSum);
            Assert.Equal(tanks, tankSum);

            // Mass, the mass centre and momentum, to what single precision keeps of sums of this size.
            var momentumBefore = before.Velocity * (float)mass;
            var massGap = Math.Abs(massSum - mass) / mass;
            var centreGap = (moment / (float)massSum - centre).Length();
            var momentumGap = (momentum - momentumBefore).Length() / momentumBefore.Length();
            output.WriteLine($"{what}: {pieces.Count} hulls of {parts} parts, {mass:0.000} t; mass off by {massGap:0.0e0} of itself, mass centre by {centreGap:0.0e0} m, momentum by {momentumGap:0.0e0} of itself, a piece's velocity by {worst:0.0e0} m/s at most; {tanks.Sum():0.000} kg of fuel and {hit.Sum():0.0} hit points kept to the bit");
            Assert.True(massGap < 2e-6, $"{what}: mass {mass} became {massSum}");
            Assert.True(centreGap < 2e-5, $"{what}: the mass centre moved {centreGap} m");
            Assert.True(momentumGap < 5e-6, $"{what}: momentum {momentumBefore} became {momentum}");
            Assert.True(worst < 1e-4f, $"{what}: a piece left {worst} m/s off its point's velocity");
            Assert.Equal(ends ? count - 1 + pieces.Count + 1 : count + pieces.Count - 1, hulls.Count);
        }
    }

    [Fact]
    public void AShipThatLosesItsCommandPartEndsItsPilotIsInTheDroneAndWhatIsLeftIsAWreckThatSplitsAgain()
    {
        using var files = new ContentCopy();
        using var rig = new PartShipRig(clients: 2, configure: PartShipRig.OpenSpace, content: FarSight(files));
        var hulls = rig.Hulls;
        var ship = rig.Own;
        var design = rig.Info.Design;
        rig.Fly(new PlayerControls { Forward = 1, Roll = 1 }, 150);
        var fuel = TankHarness.Levels(hulls, rig.Slot).Sum();
        Assert.True(rig.State.Velocity.Length() > 5f);

        // The cockpit is shot away with the engine burning and the keys held.
        Hit(rig, rig.Slot, Cockpit);
        rig.Step();
        Assert.False(hulls.IsAlive(new HullHandle(rig.Slot, (int)(ship >> 16))), "the ship has ended");
        // What hung on the cockpit's tail is one wreck; the drive on its back hung on nothing else and is another.
        var wrecks = Wrecks(hulls);
        Assert.Equal(2, wrecks.Length);
        var wreck = wrecks[0];
        Assert.Equal(Enumerable.Range(1, 19), Parts(hulls, wreck));
        Assert.Equal([20], Parts(hulls, wrecks[1]));
        Assert.Equal((0u, design, true), (hulls.Info(wreck).Owner, hulls.Info(wreck).Design, hulls.Flight(wreck).Wreck));
        var held = TankHarness.Levels(hulls, wreck).Sum();
        Assert.True(held <= fuel && held > fuel - 5.0, $"the wreck has the fuel: {held:0.000} of {fuel:0.000} kg");
        var id = hulls.HandleAt(wreck).Packed;
        var velocity = hulls.State(wreck).Velocity;
        var spin = hulls.State(wreck).AngularVelocity;

        // The pilot is in the escape drone where the ship was, as after any loss, and both players see the wreck.
        // The drone is at the head of the wreck and going as it goes; the pilot flies on ahead, clear of it.
        Assert.True((hulls.State(rig.Slot).Velocity - velocity).Length() < 3f, $"the drone leaves at the ship's speed: {hulls.State(rig.Slot).Velocity} beside {velocity}");
        rig.Reset();
        rig.Fly(new PlayerControls { Forward = 1, Boost = true }, 30);
        Assert.Equal(0, rig.Contacts);
        output.WriteLine($"the drone left at {hulls.State(rig.Slot).Velocity.Length():0.0} m/s beside the wreck's {velocity.Length():0.0} m/s and is {(hulls.State(rig.Slot).Position - hulls.State(wreck).Position).Length:0.0} m from the wreck's pivot half a second on, untouched");
        Assert.True(rig.Snap().OwnIsDrone, "the pilot is in the drone");
        // A ship of one part: the escape drone craft, flown by the part step on both sides.
        Assert.Equal(PartDefinition.EscapeDroneRole, Assert.Single(rig.Field.Designs[hulls.Info(rig.Slot).Design].Parts!.Resolved.ToArray()).Definition.Role);
        var drone = rig.View().Id;
        Assert.NotEqual(ship, drone);
        Assert.True((rig.View().Position - hulls.State(wreck).Position).Length < 60, "the drone is where the ship was");
        for (var client = 0; client < 2; client++)
        {
            var gone = rig.Seen(ship, client);
            Assert.True(gone is null, $"client {client} still shows the ship that ended: owner {gone?.Owner}, {BlockSet.Count((gone?.Blocks ?? default).Span)} parts, own {gone?.IsOwn}, drone {drone:x}, ship {ship:x}, wreck {id:x}");
            var seen = rig.Seen(id, client);
            Assert.True(seen is not null, $"client {client} sees the wreck");
            Assert.Equal(hulls.Blocks(wreck).ToArray(), seen!.Value.Blocks.ToArray());
            Assert.Equal(default, seen.Value.Thrust);
        }

        // Nothing of a wreck works, whatever it carries: it keeps its speed and its fuel and fires nothing, and the
        // player's copy of it drifts as the server's does.
        var watch = new NearWatch(rig, wreck);
        for (var n = 0; n < 240; n++)
        {
            watch.Step();
            Assert.Equal(default, hulls.State(wreck).Thrust);
        }

        Assert.Equal(velocity, hulls.State(wreck).Velocity);
        // Within half a thousandth, as three decimal places mean, without failing where the two fall either side
        // of a rounding: a body with three different moments turns freely at a rate that wanders a little.
        Assert.True(MathF.Abs(spin.Length() - hulls.State(wreck).AngularVelocity.Length()) < 5e-4f,
            $"the wreck's spin went from {spin.Length()} to {hulls.State(wreck).AngularVelocity.Length()} rad/s");
        Assert.Equal(held, TankHarness.Levels(hulls, wreck).Sum());
        watch.AssertAgreed("the wreck of a ship that lost its command part", least: 60);
        output.WriteLine($"the wreck drifts: {watch.Figures}");

        // A wreck that loses a part splits by the same rule. It has no command part to lose and never ends for one:
        // it keeps the piece with its lowest part, and each other piece is a new wreck.
        Hit(rig, wreck, Fuselage);
        rig.Step(6);
        wrecks = Wrecks(hulls);
        Assert.Equal(4, wrecks.Length);
        Assert.Equal(wreck, wrecks[0]);
        Assert.Equal(Enumerable.Range(2, 16), Parts(hulls, wreck));
        Assert.Equal([[20], [18], [19]], wrecks[1..].Select(w => Parts(hulls, w)).ToArray());

        Hit(rig, wreck, Adapter);
        rig.Step(6);
        Assert.Equal(4, Wrecks(hulls).Length);
        Assert.Equal(Enumerable.Range(3, 15), Parts(hulls, wreck));
        Hit(rig, wreck, FirstBay);
        rig.Step(6);
        wrecks = Wrecks(hulls);
        Assert.Equal(7, wrecks.Length);
        Assert.Equal(new[] { 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14 }, Parts(hulls, wreck));
        Assert.Equal([[15], [16], [17]], wrecks[4..].Select(w => Parts(hulls, w)).ToArray());
        for (var client = 0; client < 2; client++)
            foreach (var w in wrecks)
                Assert.Equal(hulls.Blocks(w).ToArray(), rig.Seen(hulls.HandleAt(w).Packed, client)!.Value.Blocks.ToArray());

        // A wreck with no part left is gone, and nobody is put in a drone for it.
        var count = hulls.Count;
        foreach (var part in Parts(hulls, wreck)) hulls.BlockStates.Hit(hulls.Info(wreck).BlockState, part, 1e9f);
        rig.Step(6);
        Assert.False(hulls.IsAliveAt(wreck) && hulls.HandleAt(wreck).Packed == id);
        Assert.Equal(count - 1, hulls.Count);
        Assert.Equal(drone, rig.View().Id);
        rig.Step(120);
    }

    [Fact]
    public void AtTheHullCeilingTheOldestWrecksGiveWayAndWithNoneToGiveABranchIsLost()
    {
        using var rig = new PartShipRig(configure: PartShipRig.OpenSpace);
        var hulls = rig.Hulls;
        var pod = (byte)rig.Server.Content.StarterDesign;

        // The world is filled to the 255 hulls a snapshot can name: block ships of another owner, far off.
        while (hulls.Count < 255)
            hulls.Create(900, pod, rig.Field.Designs[pod], rig.State.Position + new Double3(0, 6_000.0 + hulls.Count * 60.0, 0));
        rig.Step(3);

        // Full, and no wreck to give way: the engine that hung on the lost tank is lost with it, and no hull is made.
        Hit(rig, rig.Slot, Tank);
        rig.Step(3);
        Assert.Equal(255, hulls.Count);
        Assert.Empty(Wrecks(hulls));
        Assert.Equal(19, BlockSet.Count(hulls.Blocks(rig.Slot)));
        Assert.Equal(hulls.Blocks(rig.Slot).ToArray(), rig.View().Blocks.ToArray());

        // Two of the far ships are left as wrecks. The last bay goes and four pieces leave: the two old wrecks give
        // way to the first two, and those in turn to the last two, oldest first.
        var old = new List<uint>();
        for (var i = 0; i < hulls.Slots && old.Count < 2; i++)
        {
            if (!hulls.IsAliveAt(i) || hulls.Info(i).Owner != 900) continue;
            hulls.Info(i).Owner = 0;
            hulls.Info(i).Wreck = true;
            hulls.Info(i).Entity = (ulong)(1 + old.Count);
            old.Add(hulls.HandleAt(i).Packed);
        }

        Hit(rig, rig.Slot, LastBay);
        rig.Step(3);
        Assert.Equal(255, hulls.Count);
        var wrecks = Wrecks(hulls);
        Assert.Equal([[10], [11]], wrecks.Select(w => Parts(hulls, w)).ToArray());
        foreach (var id in old)
            Assert.False(hulls.IsAlive(new HullHandle((int)(id & 0xFFFF), (int)(id >> 16))), "the old wrecks gave way");
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 12, 13, 14, 15, 16, 17, 18, 19, 20 }, Parts(hulls, rig.Slot));

        // The command part goes at the ceiling: what hung on its tail and the drive on its back are two pieces, which
        // take the two wrecks' places, and the pilot the ship's own.
        Hit(rig, rig.Slot, Cockpit);
        rig.Step(30);
        Assert.Equal(255, hulls.Count);
        Assert.True(rig.Snap().OwnIsDrone);
        wrecks = Wrecks(hulls);
        Assert.Equal([[1, 2, 3, 4, 12, 13, 14, 15, 16, 17, 18, 19], [20]], wrecks.Select(w => Parts(hulls, w)).ToArray());
        rig.Step(60);
    }

    [Fact]
    public void ASavedWorldWithoutRoomForAnotherHullMakesNoWreckAndOneWithRoomForOneKeepsTheNewest()
    {
        // One owner, and blocks enough for the ship, the drone the save keeps back for its owner, and one more hull
        // of the ship's design: a single wreck.
        using var yard = new PartYard(world: content => SaveRig.NewWorld(content), limits: content =>
        {
            var ship = content.PartShip!.Tree.Parts.Length;
            var drone = content.Designs[content.DroneDesign].BlockCount;
            return SaveLimits.Default with { MaxOwners = 1, MaxBlocks = 2 * ship + drone };
        });
        var rig = yard.Rig;
        var hulls = rig.Hulls;
        var slot = PartYard.Index(yard.Own(0));

        // The tank goes: the engine is one wreck, and there is room for it.
        Hit(rig, slot, Tank);
        yard.Step(3);
        var first = Assert.Single(Wrecks(hulls));
        Assert.Equal([Engine], Parts(hulls, first));
        var engine = hulls.HandleAt(first);

        // The last bay goes and four pieces leave, with room for one hull: each gives way to the next.
        Hit(rig, slot, LastBay);
        yard.Step(3);
        Assert.False(hulls.IsAlive(engine), "the oldest wreck gave way");
        var last = Assert.Single(Wrecks(hulls));
        Assert.Equal([11], Parts(hulls, last));
        Assert.Equal(2, hulls.Count);
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 12, 13, 14, 15, 16, 17, 18, 19, 20 }, Parts(hulls, slot));
        Assert.Equal(hulls.Blocks(slot).ToArray(), rig.View().Blocks.ToArray());
        yard.Step(60);
        yard.Close();
    }

    [Theory]
    [InlineData("charged", false)]
    [InlineData("broken", false)]
    [InlineData("restarting", false)]
    [InlineData("charged", true)]
    [InlineData("broken", true)]
    [InlineData("restarting", true)]
    public void AnEditAndARepairLeaveTheShieldAsItWas(string shield, bool repair)
    {
        // A new hull starts with its shield up and full. A hull that replaces another is the same ship: without the
        // carry, an edit or a repair in the middle of a fight was a full shield for nothing.
        using var yard = new PartYard();
        var rig = yard.Rig;
        var hulls = rig.Hulls;
        var ship = yard.Own(0);
        var design = yard.DesignOf(ship);
        var capacity = design.Flight.ShieldCapacity;
        Assert.Equal(1500f, capacity);
        Assert.Equal(capacity, hulls.State(PartYard.Index(ship)).Shield);

        if (repair)
            Hit(rig, PartYard.Index(ship), 18);
        yard.Step(96);
        Assert.Equal((EditorPhase.Open, EditorReason.None), (yard.Open(0).Phase, yard.Editor(0).Reason));

        // A wait long enough that nothing recharges while the server decides, or, restarting, a charge so low that
        // the restart is still far off when it has.
        var (charge, offline, cooldown) = shield switch
        {
            "charged" => (capacity * 0.4f, false, 30f),
            "broken" => (0f, true, 30f),
            _ => (capacity * 0.01f, true, 0f),
        };
        ref var before = ref hulls.State(PartYard.Index(ship));
        (before.Shield, before.ShieldOffline, before.ShieldCooldown) = (charge, offline, cooldown);
        var from = rig.Tick;

        uint next;
        if (repair)
        {
            var serial = yard.Editor(0).Serial;
            rig.Clients[0].Input.RepairEdit(yard.Editor(0).Token);
            Assert.True(yard.Until(() => yard.Editor(0).Serial != serial && (yard.Editor(0).Reason != EditorReason.None || yard.Editor(0).Phase is EditorPhase.Applied or EditorPhase.Closed)), "the server should decide a repair");
            Assert.True(yard.Editor(0).Phase == EditorPhase.Applied, $"the repair should be applied: {yard.Editor(0).Phase}, {yard.Editor(0).Reason}");
            next = yard.Editor(0).Hull;
        }
        else
        {
            // The edit puts a second emitter where the battery was: twice the capacity, and not a point of it free.
            var parts = design.Parts!.Parts.ToArray();
            var battery = Array.FindIndex(parts, p => p.Type == "battery");
            parts[battery] = parts[battery] with { Type = "shield" };
            var view = yard.Commit(0, PartYard.Bytes(yard.Tree(parts), design));
            Assert.True(view.Phase == EditorPhase.Applied, $"the edit should be applied: {view.Phase}, {view.Reason}");
            next = view.Hull;
        }

        Assert.NotEqual(ship, next);
        var slot = PartYard.Index(next);
        ref readonly var after = ref hulls.State(slot);
        var elapsed = (rig.Tick - from) * HullSim.Dt;
        Assert.InRange(elapsed, 0f, 3f);
        Assert.Equal(repair ? capacity : capacity * 2, hulls.Flight(slot).ShieldCapacity);
        Assert.Equal(offline, after.ShieldOffline);
        if (shield == "restarting")
        {
            // It went on restarting from where it was, at the restart's rate, and is nowhere near done.
            Assert.InRange(after.Shield, charge, charge + hulls.Flight(slot).ShieldRecharge * (elapsed + HullSim.Dt));
            Assert.True(after.Shield < hulls.Flight(slot).ShieldCapacity * hulls.Flight(slot).ShieldRestartFraction);
        }
        else
        {
            Assert.Equal(charge, after.Shield);
            Assert.InRange(after.ShieldCooldown, cooldown - elapsed - 2 * HullSim.Dt, cooldown);
        }

        // And the player is told the same.
        Assert.True(yard.Until(() => rig.Seen(next) is not null), "the player should see the new hull");
        var seen = rig.Seen(next)!.Value;
        Assert.Equal(offline, seen.ShieldOffline);
        Assert.True(seen.Shield < hulls.Flight(slot).ShieldCapacity * 0.5f);
    }

    [Fact]
    public void DentsAreSeenAlikeByEveryPlayerKeptByTheBranchTheyBendAndMendedByARepair()
    {
        using var yard = new PartYard(clients: 2);
        var rig = yard.Rig;
        var hulls = rig.Hulls;
        var ship = yard.Own(0);
        var slot = PartYard.Index(ship);
        var design = yard.DesignOf(ship);

        // Two blows: one on the tank, at the far end of the last bay's branch, one on the cockpit. Neither destroys a
        // part; both leave a dent, through the one way a dent is made.
        void Dent(int at, int part, float share)
        {
            var point = design.BlockOffsets[part] + design.BlockHalfExtents[part] * new Vector3(1f, 0.2f, 0.1f);
            hulls.Info(at).Visual.Hit(design, part, share * design.BlockHitPoints(part), point, -Vector3.UnitX, rig.Tick);
        }

        Dent(slot, Tank, 0.6f);
        Dent(slot, Cockpit, 0.9f);
        Assert.Equal(2, hulls.Info(slot).Visual.Count);
        yard.Step(40);

        // The pilot and the other player hold the very same set.
        void SeenAlike(int at)
        {
            var server = hulls.Info(at).Visual;
            var id = hulls.HandleAt(at).Packed;
            for (var client = 0; client < 2; client++)
            {
                var seen = rig.Seen(id, client);
                Assert.True(seen is not null, $"client {client} should see hull {id}");
                var visual = seen!.Value.Visual;
                Assert.Equal(server.Version, visual.Version);
                Assert.Equal(server.Count, visual.Count);
                for (var i = 0; i < server.Count; i++)
                    Assert.Equal(server.Dents[i], visual.Dents[i]);
            }
        }

        SeenAlike(slot);

        // The last bay is lost: its branch (the tank and the engine) leaves as a wreck with the tank's dent, and the
        // ship keeps only the dents that still bend a part it has. Every dent stands somewhere: none is made or lost
        // that bends a part of either.
        var tankDent = hulls.Info(slot).Visual.Dents[0];
        var cockpitDent = hulls.Info(slot).Visual.Dents[1];
        Hit(rig, slot, LastBay);
        yard.Step(6);
        var wreck = Wrecks(hulls).Single(w => Parts(hulls, w).Contains(Tank));
        Assert.Equal([Tank, Engine], Parts(hulls, wreck));
        var kept = hulls.Info(wreck).Visual;
        Assert.Contains(tankDent, Enumerable.Range(0, kept.Count).Select(i => kept.Dents[i]));
        for (var i = 0; i < kept.Count; i++)
            Assert.True(Parts(hulls, wreck).Any(p => kept.Dents[i].Reaches(design, p)), "a wreck keeps only dents that bend it");
        var left = hulls.Info(slot).Visual;
        Assert.Contains(cockpitDent, Enumerable.Range(0, left.Count).Select(i => left.Dents[i]));
        for (var i = 0; i < left.Count; i++)
            Assert.True(Parts(hulls, slot).Any(p => left.Dents[i].Reaches(design, p)), "a ship keeps only dents that bend it");
        Assert.DoesNotContain(tankDent, Enumerable.Range(0, left.Count).Select(i => left.Dents[i]));
        yard.Step(60);
        SeenAlike(slot);
        SeenAlike(wreck);

        // A repair is a new hull of the same design: it has no dent, and both players see it whole.
        yard.Step(90);
        Assert.Equal((EditorPhase.Open, EditorReason.None), (yard.Open(0).Phase, yard.Editor(0).Reason));
        var serial = yard.Editor(0).Serial;
        rig.Clients[0].Input.RepairEdit(yard.Editor(0).Token);
        Assert.True(yard.Until(() => yard.Editor(0).Serial != serial && yard.Editor(0).Phase is EditorPhase.Applied or EditorPhase.Closed), "the server should decide a repair");
        Assert.Equal(EditorPhase.Applied, yard.Editor(0).Phase);
        var repaired = yard.Editor(0).Hull;
        Assert.True(yard.Until(() => rig.Seen(repaired) is not null && rig.Seen(repaired, 1) is not null), "both players should see the repaired ship");
        Assert.Equal(0, hulls.Info(PartYard.Index(repaired)).Visual.Count);
        yard.Step(40);
        SeenAlike(PartYard.Index(repaired));
        Assert.Equal(0, rig.Seen(repaired, 1)!.Value.Visual.Count);
    }

    [Fact]
    public void ADamagedPartShipIsRepairedFirstByItsOwnDesignWithItsFuelKeptAndLostTanksEmpty()
    {
        using var yard = new PartYard();
        var rig = yard.Rig;
        var hulls = rig.Hulls;
        var ship = yard.Own(0);
        var design = yard.DesignOf(ship);
        var number = hulls.Info(PartYard.Index(ship)).Design;
        var designs = yard.Designs;
        var full = design.Tanks[0].Capacity;
        yard.SetLevels(ship, full * 0.625);

        // A thruster shot away and the engine cracked: nothing below either, so no wreck, and the ship needs repair.
        Hit(rig, PartYard.Index(ship), 18);
        Assert.False(hulls.BlockStates.Hit(hulls.Info(PartYard.Index(ship)).BlockState, Engine, design.IntactHitPoints[Engine] * 0.6f));
        Assert.True(BlockSet.Has(hulls.BlockStates.Cracked(hulls.Info(PartYard.Index(ship)).BlockState), Engine));
        yard.Step(6);
        Assert.Empty(Wrecks(hulls));

        // An edit waits until the hull has been left alone a while, as for any ship.
        yard.Step(90);

        // The edit opens, as a damaged ship of blocks' does, and a commit is refused until the ship is repaired:
        // its own tree, and a changed one.
        Assert.Equal((EditorPhase.Open, EditorReason.None), (yard.Open(0).Phase, yard.Editor(0).Reason));
        Assert.Equal(EditorReason.RepairFirst, yard.Commit(0, PartYard.Bytes(design.Parts!, design)).Reason);
        Assert.Equal(EditorPhase.Open, yard.Editor(0).Phase);
        Assert.Equal(designs, yard.Designs);
        Assert.True(hulls.IsAlive(PartYard.Handle(ship)));

        // The repair replaces the hull by the design it has: every part back, the same design number, nothing new in
        // the catalogue, and the tank that was never lost holds what it held, to the bit.
        uint Repair()
        {
            var held = yard.Levels(yard.Editor(0).Hull);
            var serial = yard.Editor(0).Serial;
            rig.Clients[0].Input.RepairEdit(yard.Editor(0).Token);
            Assert.True(yard.Until(() => yard.Editor(0).Serial != serial && (yard.Editor(0).Reason != EditorReason.None || yard.Editor(0).Phase is EditorPhase.Applied or EditorPhase.Closed)), "the server should decide a repair");
            Assert.True(yard.Editor(0).Phase == EditorPhase.Applied, $"the repair should be applied: {yard.Editor(0).Phase}, {yard.Editor(0).Reason}");
            var next = yard.Editor(0).Hull;
            Assert.True(yard.Until(() => rig.Seen(next) is not null), "the player should see the repaired hull");
            var slot = PartYard.Index(next);
            Assert.Equal(number, hulls.Info(slot).Design);
            Assert.Same(design, yard.DesignOf(next));
            Assert.Equal(designs, yard.Designs);
            Assert.Equal(design.BlockCount, BlockSet.Count(hulls.Blocks(slot)));
            Assert.Equal(design.IntactHitPoints.ToArray(), hulls.BlockHp(slot).ToArray());
            Assert.False(design.NeedsRepair(hulls.Revision(slot), hulls.State(slot).Hull));

            // A repair mends the cracks with the rest: the engine pushes as it did when it was new.
            Assert.Equal(0, BlockSet.Count(hulls.BlockStates.Cracked(hulls.Info(slot).BlockState)));
            for (var facing = 0; facing < Facings.Count; facing++)
                Assert.True(hulls.Flight(slot).Push((BlockFacing)facing) >= design.Flight.Push((BlockFacing)facing));
            output.WriteLine($"repaired: {string.Join(", ", held.Select(kg => kg.ToString("0.000")))} kg before, {string.Join(", ", yard.Levels(next).Select(kg => kg.ToString("0.000")))} kg after");
            return next;
        }

        var repaired = Repair();
        Assert.Equal([full * 0.625], yard.Levels(repaired));
        Assert.Equal(repaired, yard.Own(0));

        // Whole again, there is nothing to repair, and its own tree is no change.
        yard.Step(60);
        Assert.Equal(EditorPhase.Open, yard.Open(0).Phase);
        var again = yard.Editor(0).Serial;
        rig.Clients[0].Input.RepairEdit(yard.Editor(0).Token);
        Assert.True(yard.Until(() => yard.Editor(0).Serial != again));
        Assert.Equal(EditorReason.NoChange, yard.Editor(0).Reason);
        rig.Clients[0].Input.CancelEdit();
        Assert.True(yard.Until(() => yard.Editor(0).Phase == EditorPhase.Closed));

        // The last bay is lost with fuel in the tank: the tank leaves with its fuel, in a wreck. The repair gives the
        // ship its tank back empty, and the fuel is still where it went: none is made.
        var slotNow = PartYard.Index(repaired);
        Hit(rig, slotNow, LastBay);
        yard.Step(6);
        var wrecks = Wrecks(hulls);
        Assert.Equal(5, wrecks.Length);
        Assert.Equal([Tank, Engine], Parts(hulls, wrecks[0]));
        var adrift = TankHarness.Levels(hulls, wrecks[0]).Sum();
        Assert.True(adrift > full * 0.5 && adrift <= full * 0.625);
        Assert.Equal([0.0], yard.Levels(repaired));

        // The wrecks lie exactly where their parts were. They are set off to one side, as wrecks that have drifted
        // are: a ship rebuilt in the middle of its own wreckage has its new parts inside them.
        for (var i = 0; i < wrecks.Length; i++)
            hulls.State(wrecks[i]).Position += new Double3(0, 400.0 + i * 40.0, 0);
        yard.Step(90);
        Assert.Equal((EditorPhase.Open, EditorReason.None), (yard.Open(0).Phase, yard.Editor(0).Reason));
        Assert.Equal(EditorReason.RepairFirst, yard.Commit(0, PartYard.Bytes(design.Parts!, design)).Reason);
        yard.Step(120);
        var rebuilt = Repair();
        Assert.Equal([0.0], yard.Levels(rebuilt));
        Assert.Equal(5, Wrecks(hulls).Length);
        Assert.Equal(adrift, TankHarness.Levels(hulls, wrecks[0]).Sum());

        // And the repaired ship is an ordinary ship again: an edit of it commits.
        yard.Step(120);
        Assert.Equal(EditorPhase.Open, yard.Open(0).Phase);
        Assert.Equal(EditorReason.NoChange, yard.Commit(0, PartYard.Bytes(design.Parts!, design)).Reason);
    }

    [Fact]
    public void TheWreckagePassOfAPartShipTakesNoMemory()
    {
        var probe = new AllocationProbe();
        while (probe.Run())
        {
            using var rig = new PartShipRig(configure: PartShipRig.OpenSpace);
            var tick = WreckageTests.Tick(rig.Server);
            var hulls = rig.Hulls;

            // A leaf, a branch that leaves as four wrecks, a wreck that splits again, and the command part.
            Hit(rig, rig.Slot, 19);
            probe.Start();
            tick();
            probe.Stop();
            Hit(rig, rig.Slot, LastBay);
            probe.Start();
            tick();
            probe.Stop();
            Assert.Equal(5, Wrecks(hulls).Length);
            Hit(rig, Wrecks(hulls)[0], Tank);
            probe.Start();
            tick();
            probe.Stop();
            Assert.Equal(5, Wrecks(hulls).Length);
            Hit(rig, rig.Slot, MiddleBay);
            probe.Start();
            tick();
            probe.Stop();
            Assert.Equal(8, Wrecks(hulls).Length);
            Hit(rig, rig.Slot, Cockpit);
            probe.Start();
            tick();
            probe.Stop();
            Assert.True(rig.Info.EscapeDrone);
        }

        Assert.Equal(0, probe.Bytes);
    }

    [Fact]
    public void TheTickAndThePredictingClientTakeNoMemoryWhileBranchesLeaveAndWrecksDrift()
    {
        using var rig = new PartShipRig(configure: PartShipRig.OpenSpace);
        rig.Fly(new PlayerControls { Forward = 1, Roll = 1 }, 120);

        // A first loss makes whatever a first wreck of a design makes once: the measured ones come after it.
        Hit(rig, rig.Slot, 19);
        Hit(rig, rig.Slot, 12);
        rig.Step(30);
        Hit(rig, rig.Slot, 13);
        rig.Step(30);
        Hit(rig, rig.Slot, Tank);
        rig.Step(60);
        rig.Clients[0].Input.Submit(new PlayerControls { Forward = 1, Strafe = 1, Roll = -1 });
        var probe = new AllocationProbe();
        var losses = new Queue<int>([LastBay, MiddleBay]);
        for (var n = 0; n < 480; n++)
        {
            if (n % 160 == 40 && losses.Count > 0) Hit(rig, rig.Slot, losses.Dequeue());
            while (probe.Measuring()) rig.Step();
        }

        Assert.Equal(new[] { 0, 1, 2, 3, 15, 16, 17, 18, 20 }, Parts(rig.Hulls, rig.Slot));
        Assert.True(Wrecks(rig.Hulls).Length >= 6);
        Assert.Equal(0, probe.Bytes);
    }
}
