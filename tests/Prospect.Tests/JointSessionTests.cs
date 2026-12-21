using System.Numerics;
using System.Reflection;
using Prospect.Game.Client;
using Prospect.Game.Server;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// A crash that breaks a joint in a session (docs/roadmap/ships-rework.md, "P12a as built"): the client that flies
/// the ship breaks the same joint, the branch leaves as a wreck with everything it carried, and a world saved right
/// after it loads. The rule itself is held by <see cref="PartJointTests"/>.
/// </summary>
public class JointSessionTests(ITestOutputHelper output)
{
    /// <summary>A part of the example ship; <see cref="PartShipLossTests"/> names them all.</summary>
    private const int MiddleBay = 4;

    private static int[] Wrecks(HullStore hulls)
    {
        var wrecks = new List<int>();
        for (var i = 0; i < hulls.Slots; i++)
            if (hulls.IsAliveAt(i) && hulls.Info(i).Wreck) wrecks.Add(i);
        return [.. wrecks];
    }

    private static int[] Parts(HullStore hulls, int slot)
    {
        var parts = new List<int>();
        foreach (var part in BlockSet.Each(hulls.Blocks(slot))) parts.Add(part);
        return [.. parts];
    }

    /// <summary>
    /// Sets a hull off to strike the side of another at one of its parts, nose first, and takes the shield of the one
    /// it strikes down for longer than a ram lasts.
    /// </summary>
    private static int Ram(HullStore hulls, HullField field, int slot, int part, byte with, float speed, float distance, Func<Double3, HullHandle>? create = null)
    {
        ref var state = ref hulls.State(slot);
        var design = field.Designs[hulls.Info(slot).Design];
        if (design.Flight.ShieldCapacity > 0)
            (state.Shield, state.ShieldOffline, state.ShieldCooldown) = (0, true, design.Flight.ShieldDelay - design.CollisionRules.RamSeconds - 0.1f);
        var turn = Quaternion.Normalize(state.Orientation * Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2));
        var across = HullRotation.Rotate(Vector3.UnitX, state.Orientation);
        var target = state.Position + HullRotation.Rotate(design.BlockOffsets[part], state.Orientation);
        var rammer = create?.Invoke(target + across * distance) ?? hulls.Create(900, with, field.Designs[with], target + across * distance);
        hulls.State(rammer.Index).Orientation = PartHull.Settle(turn);
        hulls.State(rammer.Index).Velocity = state.Velocity - across * speed;
        return rammer.Index;
    }

    [Fact]
    public void ACrashBreaksAJointOnTheClientThatFliesTheShipAsOnTheServer()
    {
        using var rig = new PartShipRig(clients: 2, configure: PartShipRig.OpenSpace);
        var hulls = rig.Hulls;
        var whole = rig.Design.BlockCount;
        rig.Clients[0].Input.Submit(new PlayerControls { ToggleDampeners = true });
        rig.Step(30);
        var rammer = Ram(hulls, rig.Field, rig.Slot, MiddleBay, rig.Info.Design, 150, 100);

        // The client is ahead: its own ship comes apart in its prediction before the server's has been struck. It
        // sheds the branch, makes no wreck of it, and changes nothing it was told.
        var near = rig.Near;
        for (var n = 0; n < 120 && BlockSet.Count(near.Blocks(0)) == whole; n++) rig.Step();
        var predicted = Parts(near, 0);
        var at = rig.PredictedTick;
        Assert.True(predicted.Length < whole, "the client's own ship came apart in its prediction");
        Assert.Equal(whole, BlockSet.Count(hulls.Blocks(rig.Slot)));
        Assert.Equal(whole, BlockSet.Count(rig.View().Blocks.Span));
        Assert.Empty(Wrecks(hulls));

        for (var n = 0; n < 30 && BlockSet.Count(hulls.Blocks(rig.Slot)) == whole; n++) rig.Step();
        var kept = Parts(hulls, rig.Slot);
        Assert.Equal(rig.Tick - 1, at);
        output.WriteLine($"of {whole} parts the server keeps {string.Join(',', kept)}, the client {string.Join(',', predicted)}; {Wrecks(hulls).Length} wrecks, {rig.Contacts} contacts");
        Assert.Equal(kept, predicted);
        Assert.True(new PartBranches().Whole(rig.Design.Parts, hulls.Blocks(rig.Slot), false));

        // No part was destroyed: every one is in the ship or in a wreck, and both players are shown both.
        rig.Step(12);
        kept = Parts(hulls, rig.Slot);
        var wrecks = Wrecks(hulls).Where(i => hulls.Info(i).Design == rig.Info.Design).ToArray();
        output.WriteLine($"12 ticks on: ship {string.Join(',', kept)}; {string.Join("; ", wrecks.Select(i => string.Join(',', Parts(hulls, i))))}; rammer {string.Join(',', Parts(hulls, rammer))}; {rig.Contacts} contacts");
        Assert.Equal(2 * whole, kept.Length + BlockSet.Count(hulls.Blocks(rammer)) + wrecks.Sum(i => BlockSet.Count(hulls.Blocks(i))));
        for (var client = 0; client < 2; client++)
        {
            Assert.Equal(hulls.Blocks(rig.Slot).ToArray(), rig.Seen(rig.Own, client)!.Value.Blocks.ToArray());
            foreach (var wreck in wrecks)
                Assert.Equal(hulls.Blocks(wreck).ToArray(), rig.Seen(hulls.HandleAt(wreck).Packed, client)!.Value.Blocks.ToArray());
        }

        // The ship and what broke off it lie in each other's arms and do not grind each other down. The pilot flies
        // what is left, agreed with the server.
        rig.Fly(new PlayerControls { ToggleDampeners = true, Roll = 1 }, 120);
        Assert.Equal(kept, Parts(hulls, rig.Slot));
        rig.Reset();
        rig.Fly(new PlayerControls { Strafe = 1 }, 120);
        output.WriteLine(rig.Figures);
        rig.AssertNeverCorrected("after the crash");
        Assert.Equal(kept, Parts(rig.Near, 0));
    }

    /// <summary>
    /// A ship with nothing that burns or fires, every tank, bin and rack loaded, struck in the middle: what its parts
    /// held is still in them, in the ship and its wreck together, to the last kilogram.
    /// </summary>
    [Fact]
    public void ALoadedBranchLeavesWithItsFuelOreAndCargo()
    {
        var shipped = PartShipRig.Shipped;
        var content = TestShips.StartingAs(TestShips.ChainJson(shipped, "tank", "oreBin", "cargoRack", "fuselage", "fuselage", "tank", "oreBin", "cargoRack"), "Barge");
        using var rig = new PartShipRig(configure: (clock, clients) => new ServerConfig { MaxPlayers = clients, Clock = clock, SpawnSector = new SectorCoord(-5, 0, 0) }, content: content);
        var hulls = rig.Hulls;
        var states = hulls.BlockStates;
        var design = rig.Design;
        Assert.Equal((2, 2, 9), (design.Tanks.Length, design.Bins.Length, design.BlockCount));
        rig.Drain(rig.Slot);
        states.AddOre(rig.Info.BlockState, 0, design.Bins[0].Capacity * 0.75, 0.5f);
        states.AddOre(rig.Info.BlockState, 1, design.Bins[1].Capacity * 0.5, 0.8f);
        foreach (var (rack, amount) in new[] { (3, 40f), (3, 25f), (8, 60f) })
            Assert.True(states.TryAddCargo(rig.Info.BlockState, content, new(rack, 0, 0, amount, content.Cargo.Sizes[0].Hull, default), new byte[4096]));
        rig.Field.Refit(rig.Slot);

        (double Fuel, double Ore, double Cargo, int Containers) Load(IEnumerable<int> slots)
        {
            var sum = (Fuel: 0d, Ore: 0d, Cargo: 0d, Containers: 0);
            foreach (var slot in slots)
            {
                sum.Fuel += TankHarness.Levels(hulls, slot).Sum();
                foreach (ref readonly var bin in states.Bins(hulls.Info(slot).BlockState)) sum.Ore += bin.Kg;
                foreach (ref readonly var container in states.Cargo(hulls.Info(slot).BlockState)) (sum.Cargo, sum.Containers) = (sum.Cargo + container.Amount, sum.Containers + 1);
            }

            return sum;
        }

        var before = Load([rig.Slot]);
        Ram(hulls, rig.Field, rig.Slot, 5, rig.Info.Design, 60, 40);
        for (var n = 0; n < 120 && BlockSet.Count(hulls.Blocks(rig.Slot)) == design.BlockCount; n++) rig.Step();
        var wrecks = Wrecks(hulls).Where(i => hulls.Info(i).Design == rig.Info.Design).ToArray();
        var after = Load([rig.Slot, .. wrecks]);
        var left = Load(wrecks);
        output.WriteLine($"ship {string.Join(',', Parts(hulls, rig.Slot))}, wrecks {string.Join("; ", wrecks.Select(i => string.Join(',', Parts(hulls, i))))}: {before} became {after}, {left} of it in wrecks");
        Assert.NotEmpty(wrecks);
        Assert.Equal(before, after);
        Assert.True(left.Fuel > 0 && left.Ore > 0 && left.Containers == 1, $"{left}");
        Assert.Equal(design.BlockCount, BlockSet.Count(hulls.Blocks(rig.Slot)) + wrecks.Sum(i => BlockSet.Count(hulls.Blocks(i))));
        Assert.Empty(MiningFixtures.Field<FreeContainers>(rig.Server, "_containers").Items.ToArray());
    }

    /// <summary>
    /// A save taken in the very tick a joint broke. The ship is whole and its wreck beside it, so the load rule takes
    /// both, nothing in the save says a joint broke, and the loaded world flies on to the bit.
    /// </summary>
    [Fact]
    public void AWorldSavedAsAJointBreaksLoadsAndFliesOnBitForBit()
    {
        var folder = SaveRig.NewWorld(PartShipRig.Shipped);
        using var first = PartShipSaveTests.Open(folder);
        first.Join();
        var hulls = first.Hulls;
        var slot = PartShipSaveTests.Flown(first);
        first.Tick(20);
        var whole = first.Field.Designs[hulls.Info(slot).Design].BlockCount;
        var design = hulls.Info(slot).Design;

        // Made as the server makes a hull, with a number of its own, or no save would hold it.
        var create = typeof(ServerHost).GetMethod("CreateHull", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var rammer = Ram(hulls, first.Field, slot, MiddleBay, design, 150, 100, at => (HullHandle)create.Invoke(first.Server, [0u, design, at, true, 0ul])!);
        hulls.Info(rammer).Wreck = true;
        for (var n = 0; n < 120 && BlockSet.Count(hulls.Blocks(slot)) == whole; n++) first.Tick();
        var kept = BlockSet.Count(hulls.Blocks(slot));
        Assert.InRange(kept, 1, whole - 1);
        Assert.False(first.Field.Torn(slot));

        Dictionary<ulong, PartShipSaveTests.Print> Prints(SaveRig rig)
        {
            var prints = new Dictionary<ulong, PartShipSaveTests.Print>();
            for (var i = 0; i < rig.Hulls.Slots; i++)
                if (rig.Hulls.IsAliveAt(i)) prints.Add(rig.Hulls.Info(i).Entity, PartShipSaveTests.Print.Of(rig, i));
            return prints;
        }

        var flown = new Dictionary<long, Dictionary<ulong, PartShipSaveTests.Print>> { [first.WorldTick] = Prints(first) };
        var count = hulls.Count;
        var commits = folder.Commits;
        first.Autosave(wait: false);
        flown[first.WorldTick] = Prints(first);
        first.WaitIdle();
        Assert.Equal(commits + 1, folder.Commits);
        var saved = folder.Bytes!.ToArray();
        for (var n = 0; n < 300; n++)
        {
            first.Tick();
            flown[first.WorldTick] = Prints(first);
        }

        using var second = PartShipSaveTests.Open(new MemoryWorld { Bytes = saved, Generation = 1 });
        Assert.Equal(count, second.Hulls.Count);
        Assert.True(count >= 3);
        void Same()
        {
            var (theirs, ours) = (flown[second.WorldTick], Prints(second));
            Assert.Equal(theirs.Keys.Order(), ours.Keys.Order());
            foreach (var (entity, print) in theirs) Assert.True(print == ours[entity], $"tick {second.WorldTick}, hull {entity}:\n{print}\n{ours[entity]}");
        }

        Same();
        second.Join();
        var compared = 0;
        for (; flown.ContainsKey(second.WorldTick + 1); compared++)
        {
            second.Tick();
            Same();
        }

        output.WriteLine($"{kept} of {whole} parts kept, {count} hulls, {compared} ticks after the load agree to the bit");
        Assert.True(compared > 250);
    }

    /// <summary>Neither the server nor a client that watches takes memory in the ticks two ships crash and one comes apart.</summary>
    [Fact]
    public void ACrashThatBreaksAJointTakesNoMemory()
    {
        using var rig = new PartShipRig(configure: PartShipRig.OpenSpace);
        var hulls = rig.Hulls;
        var probe = new AllocationProbe();
        var slots = new List<int>();

        // The first two crashes make whatever a first crash and a first wreck of a design make once.
        for (var run = 0; run < 5; run++)
        {
            var slot = hulls.Create(900, rig.Info.Design, rig.Design, rig.State.Position + new Double3(0, 80 * (run + 1), 0)).Index;
            slots.Add(slot);
            Ram(hulls, rig.Field, slot, MiddleBay, rig.Info.Design, 150, 100);
            for (var n = 0; n < 90; n++)
                if (run < 2) rig.Step();
                else while (probe.Measuring()) rig.Step();
        }

        foreach (var slot in slots) Assert.Equal(6, BlockSet.Count(hulls.Blocks(slot)));
        Assert.Equal(5, Wrecks(hulls).Length);
        Assert.Equal(0, probe.Bytes);
    }
}
