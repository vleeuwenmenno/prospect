using System.Numerics;
using System.Reflection;
using System.Text.Json.Nodes;
using Prospect.Engine.Net;
using Prospect.Game.Protocol;
using Prospect.Game.Server;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>Drone bays, the drones they launch and the orders the server carries out for them.</summary>
public sealed class DroneBayTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    /// <summary>
    /// The test fleet's content with the Surveyor as the starting ship: one drone bay of four drones, and with
    /// <paramref name="bays"/> more bays put into its chain between the cargo rack and the adapter.
    /// </summary>
    internal static GameContent Content(int bays = 1) => TestShips.Starting("surveyor", "Surveyor", tree =>
    {
        for (var i = 1; i < bays; i++)
        {
            TestShips.Insert(tree, 12, JsonNode.Parse("""{ "type": "droneBay", "size": "S", "parent": 11, "join": { "on": "tail", "using": "nose" } }"""u8)!);
            tree[13]!["parent"] = 12;
        }
    });

    private static uint Own(SaveRig rig) => rig.Link.LastSnapshot.OwnHull;

    private static HullHandle Handle(uint packed) => new((int)(packed & 0xFFFF), (int)(packed >> 16));

    private static List<int> Drones(SaveRig rig)
    {
        var found = new List<int>();
        for (var i = 0; i < rig.Hulls.Slots; i++)
            if (rig.Hulls.IsAliveAt(i) && rig.Hulls.Info(i).WorkDrone) found.Add(i);
        return found;
    }

    private static void Launch(SaveRig rig, int count, Vector3? point = null) =>
        rig.Link.Drones(new DroneCommandMessage(Own(rig), DroneCommand.Launch, (byte)count, point.HasValue, point ?? default));

    private static void Recall(SaveRig rig) => rig.Link.Drones(new DroneCommandMessage(Own(rig), DroneCommand.Recall, 0, false, default));

    /// <summary>Ticks until <paramref name="done"/> holds, at most <paramref name="seconds"/> of play.</summary>
    private static void TickUntil(SaveRig rig, Func<bool> done, float seconds, string what)
    {
        for (var i = 0; i < seconds * 60 && !done(); i++)
            rig.Tick();
        Assert.True(done(), what);
    }

    private static BayEntry Bay(SaveRig rig, int index = 0) => rig.Link.Bays.Bays[index];

    [Fact]
    public void LaunchedDronesLeaveThroughTheHatchHoldStationAndDockWhenRecalled()
    {
        var content = Content();
        using var rig = new SaveRig(SaveRig.NewWorld(content), content);
        rig.Join();
        rig.Tick();
        var pod = Handle(Own(rig));
        Assert.Equal(1, rig.Link.Bays.Count);
        Assert.Equal(4, Bay(rig).Stocked);
        Assert.True(Bay(rig).HatchClear);

        Launch(rig, 3);
        rig.Tick();
        Assert.Equal(DroneReply.Launching, rig.Link.Bays.Reply);
        Assert.Equal(3, rig.Link.Bays.ReplyCount);

        // Two leave at once, the third a launch interval later.
        TickUntil(rig, () => Drones(rig).Count == 3, 3, "three drones launched");
        Assert.Equal(1, Bay(rig).Stocked);
        Assert.Equal(3, Bay(rig).Out);

        var design = content.Starter;
        var block = design.Bays[0];
        var state = rig.Hulls.State(pod.Index);
        foreach (var drone in Drones(rig))
        {
            var info = rig.Hulls.Info(drone);
            Assert.Equal(rig.Hulls.Info(pod.Index).Owner, info.Owner);
            Assert.Equal((byte)content.WorkDroneDesign, info.Design);
            Assert.False(info.Piloted);
        }

        // They gather in front of the hatch, holding still.
        var hold = state.Position + HullRotation.Rotate(DroneBayRules.DefaultHold(design, block, content.Drones.HoldDistanceMetres), state.Orientation);
        rig.Tick(60 * 25);
        foreach (var drone in Drones(rig))
        {
            var at = rig.Hulls.State(drone);
            Assert.InRange(at.Position.RelativeTo(hold).Length(), 0, content.Drones.HoldSpacingMetres * 1.5f + content.Drones.HoldSlackMetres + 3.5f);
            Assert.InRange(at.Velocity.Length(), 0, 1.5f);
        }

        Recall(rig);
        rig.Tick();
        Assert.Equal(DroneReply.Recalling, rig.Link.Bays.Reply);
        Assert.Equal(3, rig.Link.Bays.ReplyCount);
        TickUntil(rig, () => Drones(rig).Count == 0, 60, "every drone docked");
        rig.Tick();
        Assert.Equal(4, Bay(rig).Stocked);
        Assert.Equal(0, Bay(rig).Out);
        Assert.Equal(0, Bay(rig).RebuildDone);

        // Nobody to call home now.
        rig.Tick(30);
        Recall(rig);
        rig.Tick();
        Assert.Equal(DroneReply.NoneOut, rig.Link.Bays.Reply);
    }

    [Fact]
    public void ALostDroneIsRebuiltSlowly()
    {
        var content = Content();
        using var open = new SaveRig(SaveRig.NewWorld(content), content);
        open.Join();
        open.Tick();
        Launch(open, 1);
        TickUntil(open, () => Drones(open).Count == 1, 2, "a drone launched");
        open.Hulls.Destroy(open.Hulls.HandleAt(Drones(open)[0]));
        open.Tick(2);
        Assert.Equal(3, Bay(open).Stocked);
        Assert.Equal(0, Bay(open).Out);
        var done = Bay(open).RebuildDone;
        Assert.InRange(done - open.WorldTick, 90 * 60 - 3, 90 * 60);
        TickUntil(open, () => Bay(open).Stocked == 4, 91, "the lost drone rebuilt");
        Assert.Equal(0, Bay(open).RebuildDone);
    }

    [Fact]
    public void APlayerHasAtMostTheirShareOfDronesOutAndAJumpCallsThemHome()
    {
        var content = Content(bays: 4);
        using var rig = new SaveRig(SaveRig.NewWorld(content), content);
        rig.Join();
        rig.Tick();
        Assert.Equal(4, rig.Link.Bays.Count);
        Launch(rig, 16);
        rig.Tick();
        Assert.Equal(DroneReply.Launching, rig.Link.Bays.Reply);
        Assert.Equal(content.Drones.MaxPerPlayer, rig.Link.Bays.ReplyCount);
        TickUntil(rig, () => Drones(rig).Count == content.Drones.MaxPerPlayer, 4, "the player's share launched");
        rig.Tick(30);
        Launch(rig, 1);
        rig.Tick();
        Assert.Equal(DroneReply.PlayerLimit, rig.Link.Bays.Reply);
        rig.Tick(120);
        Assert.Equal(content.Drones.MaxPerPlayer, Drones(rig).Count);

        // A point too far away is refused before anything leaves.
        Recall(rig);
        TickUntil(rig, () => Drones(rig).Count == 0, 60, "every drone docked");
        rig.Tick(30);
        Launch(rig, 1, new Vector3(0, 0, content.Drones.MaxHoldDistanceMetres + 1));
        rig.Tick();
        Assert.Equal(DroneReply.TooFar, rig.Link.Bays.Reply);
    }

    [Fact]
    public void ANamedPointIsHeldInTheHullsFrame()
    {
        var content = Content(bays: 2);
        using var rig = new SaveRig(SaveRig.NewWorld(content), content);
        rig.Join();
        rig.Tick();
        var point = new Vector3(0, -12, 6);
        Launch(rig, 2, point);
        TickUntil(rig, () => Drones(rig).Count == 2, 3, "two drones launched");
        rig.Tick(60 * 25);
        var pod = rig.Hulls.State(Handle(Own(rig)).Index);
        var target = pod.Position + HullRotation.Rotate(point, pod.Orientation);
        foreach (var drone in Drones(rig))
            Assert.InRange(rig.Hulls.State(drone).Position.RelativeTo(target).Length(), 0, content.Drones.HoldSpacingMetres + content.Drones.HoldSlackMetres + 3.5f);
    }

    [Fact]
    public void ASavedWorldDocksItsDronesAndKeepsTheRebuild()
    {
        var content = Content();
        var folder = SaveRig.NewWorld(content);
        long left;
        using (var rig = new SaveRig(folder, content))
        {
            rig.Join();
            rig.Tick();
            Launch(rig, 2);
            TickUntil(rig, () => Drones(rig).Count == 2, 2, "two drones launched");
            rig.Hulls.Destroy(rig.Hulls.HandleAt(Drones(rig)[0]));
            rig.Tick(2);
            Assert.Equal(2, Bay(rig).Stocked);
            Assert.Equal(1, Bay(rig).Out);
            left = Bay(rig).RebuildDone - rig.WorldTick;
            Assert.True(rig.Close().Clean);
        }

        var saved = folder.Decode();
        // The starting fleet's survey vessel has a bay of its own; the Surveyor flown is the starting ship.
        var own = Array.FindIndex(saved.Hulls, 0, saved.HullCount, h => h.Design == content.StarterDesign);
        Assert.Equal(1, saved.Hulls[own].Bays);
        var bay = saved.Hulls[own].BayStart;
        Assert.Equal(3, saved.BayStocked[bay]);
        Assert.InRange(saved.BayRebuild[bay], left - 2, left + 2);
        for (var i = 0; i < saved.HullCount; i++)
            Assert.NotEqual((byte)content.WorkDroneDesign, saved.Hulls[i].Design);

        using var again = new SaveRig(folder, content);
        again.Join();
        again.Tick();
        Assert.Empty(Drones(again));
        Assert.Equal(3, Bay(again).Stocked);
        Assert.Equal(0, Bay(again).Out);
        Assert.InRange(Bay(again).RebuildDone - again.WorldTick, left - 4, left + 2);

        // A save that claims more than a bay keeps is refused.
        again.Dispose();
        Assert.Throws<InvalidDataException>(() => new SaveRig(folder, content, edit: world =>
        {
            world.BayStocked[0] = 9;
            return world;
        }).Dispose());
    }

    [Fact]
    public void AnEditKeepsItsBaysAndTheirDronesOut()
    {
        var content = Content();
        using var rig = new SaveRig(SaveRig.NewWorld(content), content);
        rig.Join();
        rig.Tick();
        Launch(rig, 1);
        TickUntil(rig, () => Drones(rig).Count == 1, 2, "a drone launched");
        var old = Handle(Own(rig));
        var info = rig.Hulls.Info(old.Index);
        var create = typeof(ServerHost).GetMethod("CreateHull", Private)!;
        var next = (HullHandle)create.Invoke(rig.Server, [info.Owner, info.Design, rig.Hulls.State(old.Index).Position, false, info.Entity])!;
        typeof(ServerHost).GetMethod("CarryBays", Private)!.Invoke(rig.Server, [old, next]);
        rig.Hulls.Destroy(old);
        var tickDrones = typeof(ServerHost).GetMethod("TickDrones", Private)!.CreateDelegate<Action>(rig.Server);
        tickDrones();
        Assert.Single(Drones(rig));
        var record = Record(rig, next);
        Assert.Equal((3, 1), record);
        var order = ((Array)typeof(ServerHost).GetField("_orders", Private)!.GetValue(rig.Server)!).GetValue(0)!;
        Assert.Equal(next, (HullHandle)order.GetType().GetField("Base")!.GetValue(order)!);
    }

    /// <summary>The first bay of a hull's page as the server keeps it: drones inside and out.</summary>
    private static (int Stocked, int Out) Record(SaveRig rig, HullHandle hull)
    {
        var pages = (Array)typeof(ServerHost).GetField("_bayPages", Private)!.GetValue(rig.Server)!;
        var page = pages.GetValue(rig.Hulls.Info(hull.Index).BayPage - 1)!;
        var bays = page.GetType().GetField("Bays")!.GetValue(page)!;
        var first = bays.GetType().GetField("_first", Private)!.GetValue(bays)!;
        return ((byte)first.GetType().GetField("Stocked")!.GetValue(first)!, (byte)first.GetType().GetField("Out")!.GetValue(first)!);
    }

    [Fact]
    public void DronesTakeNoMemoryInATick()
    {
        var content = Content(bays: 2);
        using var rig = new SaveRig(SaveRig.NewWorld(content), content);
        rig.Join();
        rig.Tick();
        Launch(rig, 4);
        TickUntil(rig, () => Drones(rig).Count == 4, 3, "four drones launched");
        rig.Tick(60);
        var tickDrones = typeof(ServerHost).GetMethod("TickDrones", Private)!.CreateDelegate<Action>(rig.Server);
        var sendBays = typeof(ServerHost).GetMethod("SendBays", Private)!.CreateDelegate<Action>(rig.Server);
        var probe = new AllocationProbe();
        for (var i = 0; i < 120; i++)
        {
            while (probe.Measuring()) { tickDrones(); sendBays(); }
            rig.Tick();
        }
        Recall(rig);
        rig.Tick();
        for (var i = 0; i < 600 && Drones(rig).Count > 0; i++)
        {
            while (probe.Measuring()) { tickDrones(); sendBays(); }
            rig.Tick();
        }
        Assert.Empty(Drones(rig));
        Assert.Equal(0, probe.Bytes);
    }

    [Fact]
    public void CommandsAndBayViewsRoundTripAndMalformedOnesAreRefused()
    {
        var bytes = new byte[DroneCommandMessage.MaxWireSize];
        var command = new DroneCommandMessage(0x00010002, DroneCommand.Launch, 3, true, new Vector3(1, -2, 3));
        var writer = new NetWriter(bytes);
        command.Write(ref writer);
        Assert.Equal(DroneCommandMessage.MaxWireSize, writer.Length);
        var reader = new NetReader(bytes.AsSpan(1));
        Assert.True(DroneCommandMessage.TryRead(ref reader, out var read));
        Assert.Equal(command, read);

        byte[] Bad(Action<byte[]> change)
        {
            var copy = (byte[])bytes.Clone();
            change(copy);
            return copy;
        }
        foreach (var bad in new[]
        {
            Bad(b => b[5] = 9),                     // no such command
            Bad(b => b[6] = 0),                     // launching nothing
            Bad(b => b[7] = 2),                     // flag out of range
            Bad(b => BitConverter.TryWriteBytes(b.AsSpan(8), float.NaN)),
        })
        {
            var r = new NetReader(bad.AsSpan(1));
            Assert.False(DroneCommandMessage.TryRead(ref r, out _));
        }
        var unpointed = new byte[DroneCommandMessage.MaxWireSize];
        var w = new NetWriter(unpointed);
        new DroneCommandMessage(5, DroneCommand.Recall, 0, false, new Vector3(1, 0, 0)).Write(ref w);
        var u = new NetReader(unpointed.AsSpan(1));
        Assert.False(DroneCommandMessage.TryRead(ref u, out _));

        var view = new BayView { Hull = 7, Tick = 100, ReplySequence = 3, Reply = DroneReply.Recalling, ReplyCount = 2, Count = DroneBayRules.MaxBays };
        for (var i = 0; i < view.Count; i++)
            view.Bays[i] = new BayEntry { Block = (ushort)i, Capacity = 4, Stocked = 2, Out = 1, Pending = 1, Live = true, HatchClear = i % 2 == 0, RebuildDone = 500 };
        var buffer = new byte[BayMessage.MaxWireSize];
        writer = new NetWriter(buffer);
        BayMessage.Write(ref writer, view);
        Assert.Equal(BayMessage.MaxWireSize, writer.Length);
        reader = new NetReader(buffer.AsSpan(1));
        Assert.True(BayMessage.TryRead(ref reader, out var back));
        Assert.Equal(view.Hull, back.Hull);
        Assert.Equal(view.Reply, back.Reply);
        for (var i = 0; i < view.Count; i++) Assert.Equal(view.Bays[i], back.Bays[i]);
        back.Totals(out var stocked, out var outside, out var pending, out var capacity);
        Assert.Equal((32, 16, 16, 64), (stocked, outside, pending, capacity));

        // A bay holding more than it keeps is no bay a server sends.
        buffer[BayMessage.HeaderBytes + 3] = 4;
        reader = new NetReader(buffer.AsSpan(1));
        Assert.False(BayMessage.TryRead(ref reader, out _));
    }
}
