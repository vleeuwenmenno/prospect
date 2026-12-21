using System.Numerics;
using System.Reflection;
using Prospect.Game.Client;
using Prospect.Game.Server;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// A part that cracks holds less from that tick on, and what its ship held above that is gone in the same tick,
/// whatever cracked it. A tick that ended with a battery over its capacity made a world that could not be loaded.
/// </summary>
public sealed class PartCrackSaveTests(ITestOutputHelper output)
{
    /// <summary>
    /// Ships struck by wrecks and thrown at rocks, at any attitude and speed, full, with a random share of their parts
    /// near cracking. The world is saved after every tick from the crash on, and every one of those saves loads.
    /// </summary>
    [Theory]
    [InlineData(false, 11)]
    [InlineData(true, 12)]
    public void AWorldSavedInAnyTickOfACrashLoads(bool partShips, int seed)
    {
        var random = new Random(seed);
        var (saves, spilled, cracked) = (0, 0, 0);
        for (var crash = 0; crash < 10; crash++)
        {
            var folder = SaveRig.NewWorld(PartShipRig.Shipped);
            using var rig = PartShipSaveTests.Open(folder, partShips);
            rig.Join();
            rig.Tick(20);
            var slot = PartShipSaveTests.Flown(rig);
            var way = Way(random);
            var speed = 30 + 300 * random.NextSingle();
            Ready(rig, slot, random);
            if (crash % 2 == 0)
            {
                // A wreck of the same design, let go at the ship's cockpit.
                var design = rig.Hulls.Info(slot).Design;
                var core = rig.Hulls.State(slot).Position + HullRotation.Rotate(rig.Field.Designs[design].BlockOffsets[0], rig.Hulls.State(slot).Orientation);
                var from = core + way * (rig.Hulls.Flight(slot).Radius * 2.2f);
                var create = typeof(ServerHost).GetMethod("CreateHull", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var wreck = ((HullHandle)create.Invoke(rig.Server, [0u, design, from, true, 0ul])!).Index;
                rig.Hulls.Info(wreck).Wreck = true;
                rig.Hulls.Info(wreck).WreckBorn = rig.WorldTick;
                rig.Hulls.State(wreck).Energy = rig.Hulls.State(wreck).Shield = 0;
                rig.Hulls.State(wreck).Orientation = PartHull.Settle(Quaternion.Normalize(new Quaternion(Way(random), random.NextSingle())));
                rig.Hulls.State(wreck).Velocity = -way * speed;
                rig.Field.ReadFigures(wreck);
            }
            else
            {
                var sector = SaveRig.RockySector(rig.Rocks);
                var rock = rig.Rocks.Sector(sector).Asteroids[random.Next(rig.Rocks.Sector(sector).AsteroidCount)];
                rig.Hulls.State(slot).Position = rig.Server.Galaxy.CenterOf(sector) + rock.LocalPosition + way * (rock.Radius * 1.5f + rig.Hulls.Flight(slot).Radius);
                rig.Hulls.State(slot).Velocity = -way * speed;
            }

            var contact = rig.Hulls.Info(slot).ContactTick;
            var before = Cracks(rig);
            for (var n = 0; n < 600 && rig.Hulls.Info(slot).ContactTick == contact; n++)
                rig.Tick();
            for (var n = 0; n < 12; n++)
            {
                spilled += WithinFigures(rig, $"crash {crash}, tick {n}");
                rig.Autosave();
                Reload(folder, partShips, $"crash {crash}, tick {n}");
                saves++;
            }

            if (Cracks(rig) != before) cracked++;
        }

        output.WriteLine($"{saves} saves loaded; {cracked} crashes cracked parts, {spilled} times a hull stood at just what a cracked battery holds");
        Assert.True(cracked > 0, "nothing cracked");

        // The Starter's battery is its cockpit, which a crash reaches. The Skiff's lies deep in a bay.
        if (!partShips) Assert.True(spilled > 0, "no battery cracked");
    }

    /// <summary>
    /// The harm of a blind jump cracks parts as the ship enters the tunnel, where nothing changes its charge until it is
    /// out again. A world saved in any tick of the way there, in and out loads.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AWorldSavedInAnyTickOfABlindJumpLoads(bool partShips)
    {
        var folder = SaveRig.NewWorld(PartShipRig.Shipped);
        using var rig = PartShipSaveTests.Open(folder, partShips);
        rig.Join();
        rig.Tick(20);
        var slot = PartShipSaveTests.Flown(rig);
        ref var state = ref rig.Hulls.State(slot);
        var target = state.Position + new Double3(0, 0, -rig.Hulls.Flight(slot).FtlMaxDistance * 0.95);
        rig.Hulls.Info(slot).Order = new HullOrder { Kind = OrderKind.Jump, Target = target };
        for (var n = 0; n < 4000 && state.Jump != JumpPhase.Charge; n++) rig.Tick();
        for (var n = 0; n < 6000 && state.Jump == JumpPhase.Charge && state.JumpTimer < rig.Hulls.Flight(slot).FtlEnergy * 0.98f; n++) rig.Tick();
        Assert.Equal(JumpPhase.Charge, state.Jump);
        var spilled = 0;
        for (var n = 0; n < 3000 && state.Jump is JumpPhase.Charge or JumpPhase.Tunnel; n++)
        {
            // The drive drinks the battery dry: full again in the last tick of the charge, as with a far larger one.
            if (state.Jump == JumpPhase.Charge) state.Energy = rig.Hulls.Flight(slot).EnergyStorage;
            rig.Tick();
            spilled += WithinFigures(rig, $"{state.Jump}, tick {n}");
            if (state.Jump == JumpPhase.Charge || n % 40 != 0 && state.JumpTunnelElapsed > 0.1) continue;
            rig.Autosave();
            Reload(folder, partShips, $"{state.Jump}, tick {n}");
        }

        rig.Tick(120);
        WithinFigures(rig, "arrived");
        Assert.True(BlockSet.Count(rig.Hulls.BlockStates.Cracked(rig.Hulls.Info(slot).BlockState)) > 0, "the jump cracked nothing");
        Assert.True(spilled > 0, "the battery never cracked");
    }

    /// <summary>Reading the figures is what spills the charge, on the server and in a client's own field alike; the shield's room stays.</summary>
    [Fact]
    public void ACrackedBatterySpillsWhatItNoLongerHoldsAndAShieldKeepsItsCharge()
    {
        var design = TestShips.Example(PartShipRig.Shipped, "skiff");
        using var hulls = new HullStore(4);
        var field = new HullField(hulls, [design]);
        var slot = hulls.Create(1, 0, design, Double3.Zero).Index;
        var full = hulls.Flight(slot).EnergyStorage;
        Assert.Equal(full, hulls.State(slot).Energy);
        for (var part = 0; part < design.BlockCount; part++)
            hulls.BlockStates.Hit(hulls.Info(slot).BlockState, part, design.IntactHitPoints[part] * 0.6f);
        field.ReadFigures(slot);
        Assert.True(hulls.Flight(slot).EnergyStorage < full);
        Assert.Equal(hulls.Flight(slot).EnergyStorage, hulls.State(slot).Energy);

        // An emitter that cracked charges its shield more slowly, but the shield is as large as it was.
        Assert.Equal(design.Flight.ShieldCapacity, hulls.Flight(slot).ShieldCapacity);
        Assert.Equal(design.Flight.ShieldCapacity, hulls.State(slot).Shield);
    }

    /// <summary>Holds every hull to what the load rule holds a saved one to, and says how many stand at the brim of a cracked battery.</summary>
    private static int WithinFigures(SaveRig rig, string when)
    {
        var brim = 0;
        for (var i = 0; i < rig.Hulls.Slots; i++)
        {
            if (!rig.Hulls.IsAliveAt(i)) continue;
            ref var state = ref rig.Hulls.State(i);
            ref var flight = ref rig.Hulls.Flight(i);
            Assert.True(state.Energy >= 0 && state.Energy <= flight.EnergyStorage, $"{when}: hull {i} holds {state.Energy} of {flight.EnergyStorage} MJ");
            Assert.True(state.Shield >= 0 && state.Shield <= flight.ShieldCapacity, $"{when}: hull {i} has a shield of {state.Shield} of {flight.ShieldCapacity}");
            Assert.True(state.Heat is >= 0 and <= 1, $"{when}: hull {i} has a heat of {state.Heat}");
            var intact = rig.Field.Designs[rig.Hulls.Info(i).Design].Flight.EnergyStorage;
            if (flight.EnergyStorage > 0 && flight.EnergyStorage < intact && state.Energy == flight.EnergyStorage) brim++;
        }

        return brim;
    }

    private static int Cracks(SaveRig rig)
    {
        var cracks = 0;
        for (var i = 0; i < rig.Hulls.Slots; i++)
            if (rig.Hulls.IsAliveAt(i)) cracks += BlockSet.Count(rig.Hulls.BlockStates.Cracked(rig.Hulls.Info(i).BlockState));
        return cracks;
    }

    private static void Reload(MemoryWorld folder, bool partShips, string when)
    {
        try
        {
            using var loaded = PartShipSaveTests.Open(new MemoryWorld { Bytes = folder.Bytes!.ToArray(), Generation = 1 }, partShips);
            Assert.True(loaded.Hulls.Count > 0);
        }
        catch (InvalidDataException e)
        {
            Assert.Fail($"{when}: {e.Message}");
        }
    }

    /// <summary>Turns a ship anyhow and leaves half its parts, the battery among them, just short of a crack.</summary>
    private static void Ready(SaveRig rig, int slot, Random random)
    {
        ref var info = ref rig.Hulls.Info(slot);
        ref var state = ref rig.Hulls.State(slot);
        var design = rig.Field.Designs[info.Design];
        for (var part = 0; part < design.BlockCount; part++)
            if (part == 0 || design.Parts!.Resolved[part].Definition.Role == "battery" || random.Next(2) == 0)
                rig.Hulls.BlockStates.Hit(info.BlockState, part, design.IntactHitPoints[part] * 0.45f);
        state.Hull = (float)rig.Hulls.BlockStates.HitTotal(info.BlockState);
        state.Orientation = PartHull.Settle(Quaternion.Normalize(new Quaternion(Way(random), random.NextSingle())));
        state.Shield = 0;
        rig.Field.ReadFigures(slot);
    }

    private static Vector3 Way(Random random) =>
        Vector3.Normalize(new Vector3(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f));
}
