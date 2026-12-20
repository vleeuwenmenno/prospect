using System.Numerics;
using System.Reflection;
using Prospect.Engine.Net;
using Prospect.Game.Protocol;
using Prospect.Game.Server;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

public sealed class WreckageTests
{
    private static readonly GameContent Shipped = GameContent.Load();

    /// <summary>A server that gives the fixture of <see cref="Content"/> as the first ship.</summary>
    internal static ServerConfig Config => new() { FirstShip = FirstShipChoice.Starter };

    private static readonly Lazy<GameContent> WithTank = new(() => Chain(cargo: false)), WithRack = new(() => Chain(cargo: true));

    internal static GameContent Content(bool cargo = false) => cargo ? WithRack.Value : WithTank.Value;

    private static GameContent Chain(bool cargo)
    {
        // A cockpit and a chain of six parts, the last a tank or a rack, as the starting ship: losing part 2 sends 3 to
        // 6 off as a wreck.
        return TestShips.StartingAs(TestShips.ChainJson(Shipped, "fuselage", "fuselage", "fuselage", "fuselage", "fuselage", cargo ? "cargoRack" : "tank"), "Chain", fleet: false);
    }

    internal static Action Tick(ServerHost server) => typeof(ServerHost).GetMethod("TickWreckage", BindingFlags.Instance | BindingFlags.NonPublic)!.CreateDelegate<Action>(server);

    internal static int Wreck(HullStore hulls)
    {
        for (var i = 0; i < hulls.Slots; i++) if (hulls.IsAliveAt(i) && hulls.Info(i).Wreck) return i;
        Assert.Fail("No wreck was created.");
        return -1;
    }

    [Fact]
    public void WreckTakesItsRacksCargoAndDestroyedRackLosesIt()
    {
        var content = Content(cargo: true);
        using var rig = new SaveRig(SaveRig.NewWorld(content), content, config: WreckageTests.Config);
        rig.Join();
        var source = rig.Hulls.Info(0).BlockState;
        Assert.True(rig.Hulls.BlockStates.TryAddCargo(source, content, new(6, 0, 0, 100, 50, default), new byte[1024]));
        rig.Hulls.BlockStates.Lose(source, 2);
        Tick(rig.Server)();
        var wreck = Wreck(rig.Hulls);
        var target = rig.Hulls.Info(wreck).BlockState;
        Assert.Empty(rig.Hulls.BlockStates.Cargo(source).ToArray());
        Assert.Equal(100, rig.Hulls.BlockStates.CargoKilograms(target));
        var mass = rig.Hulls.Flight(wreck).Mass;
        rig.Hulls.BlockStates.Lose(target, 6);
        rig.Field.Refit(wreck);
        Assert.Empty(rig.Hulls.BlockStates.Cargo(target).ToArray());
        Assert.True(rig.Hulls.Flight(wreck).Mass < mass - .09f);
    }

    [Fact]
    public void WreckHullUsesExistingWireRecordWithoutAnOwner()
    {
        var content = Content();
        var record = new HullRecord { Id = 65536, Owner = 0, Design = (byte)content.StarterDesign, State = HullState.Spawn(default, content.Starter.Flight) };
        record.State.Energy = record.State.Shield = 0;
        Span<byte> bytes = stackalloc byte[HullRecord.MaxWireSize];
        var writer = new NetWriter(bytes);
        record.Write(ref writer);
        var reader = new NetReader(writer.Written);
        Assert.True(HullRecord.TryRead(ref reader, out var copy));
        Assert.Equal(0u, copy.Owner);
        Assert.Equal(record.Design, copy.Design);
        Assert.Equal(0, copy.State.Energy);
        Assert.Equal(0, copy.State.Shield);
    }

    [Fact]
    public void MutableSettingsWireRoundTripRejectsTruncationAndInvalidValues()
    {
        Span<byte> bytes = stackalloc byte[WreckSettingsMessage.MaxWireSize];
        var writer = new NetWriter(bytes);
        var settings = new WreckSettingsMessage(0, 7);
        settings.Write(ref writer);
        Assert.Equal(bytes.Length, writer.Length);
        var reader = new NetReader(bytes[1..]);
        Assert.True(WreckSettingsMessage.TryRead(ref reader, out var read));
        Assert.Equal(settings, read);
        for (var length = 0; length < bytes.Length - 1; length++)
        {
            reader = new NetReader(bytes.Slice(1, length));
            Assert.False(WreckSettingsMessage.TryRead(ref reader, out _));
        }
        Assert.False(new WreckSettingsMessage(-1, 7).IsValid);
        Assert.False(new WreckSettingsMessage(1, 0).IsValid);
        Assert.False(new WreckSettingsMessage(1, 256).IsValid);
    }

    [Fact]
    public void LifetimePausesNearPlayerAndSectorCapRemovesOldest()
    {
        var content = Content();
        using var rig = new SaveRig(SaveRig.NewWorld(content), content, config: WreckageTests.Config, edit: snapshot =>
        {
            snapshot.SettingValues[Array.IndexOf(snapshot.SettingIds, "wreckLifetimeMinutes")] = 1;
            snapshot.SettingValues[Array.IndexOf(snapshot.SettingIds, "wreckMaxPerSector")] = 1;
            return snapshot;
        });
        rig.Join();
        var tick = Tick(rig.Server);
        rig.Hulls.BlockStates.Lose(rig.Hulls.Info(0).BlockState, 2);
        tick();
        var wreck = Wreck(rig.Hulls);
        var handle = rig.Hulls.HandleAt(wreck);
        rig.Hulls.Info(wreck).WreckAge = 3599;
        tick();
        Assert.True(rig.Hulls.IsAlive(handle));
        Assert.Equal(3599, rig.Hulls.Info(wreck).WreckAge);
        rig.Hulls.BlockStates.Lose(rig.Hulls.Info(wreck).BlockState, 4);
        tick();
        Assert.False(rig.Hulls.IsAlive(handle));
        wreck = Wreck(rig.Hulls);
        handle = rig.Hulls.HandleAt(wreck);
        rig.Hulls.Info(wreck).WreckAge = 3599;
        rig.Hulls.State(wreck).Position += new Vector3(20000, 0, 0);
        tick();
        Assert.False(rig.Hulls.IsAlive(handle));
    }

    [Fact]
    public void SplitKeepsHealthFuelSpinAndPointVelocityThenSplitsAgainAndRemovesEmptyWreck()
    {
        var content = Content();
        using var rig = new SaveRig(SaveRig.NewWorld(content), content, config: WreckageTests.Config);
        rig.Join();
        var hulls = rig.Hulls;
        var source = hulls.Info(0).BlockState;
        hulls.BlockStates.SetHitPoints(source, 6, 17);
        hulls.BlockStates.TankLevels(source)[0] = 12.345;
        hulls.State(0).AngularVelocity = new Vector3(0, 1, 0);
        hulls.State(0).Velocity = new Vector3(2, 3, 4);
        hulls.BlockStates.Lose(source, 2);
        rig.Field.Refit(0);
        var parent = hulls.State(0);
        var center = hulls.Flight(0).CenterOfMass;
        Tick(rig.Server)();
        var wreck = Wreck(hulls);
        var info = hulls.Info(wreck);
        Assert.Equal(0u, info.Owner);
        Assert.False(info.Piloted);
        Assert.Equal(hulls.Info(0).Design, info.Design);
        Assert.Equal(parent.Position, hulls.State(wreck).Position);
        Assert.Equal(parent.AngularVelocity, hulls.State(wreck).AngularVelocity);
        Assert.Equal(parent.Velocity + HullRotation.Rotate(Vector3.Cross(parent.AngularVelocity, hulls.Flight(wreck).CenterOfMass - center), parent.Orientation), hulls.State(wreck).Velocity);
        Assert.Equal(17, hulls.BlockHp(wreck)[6]);
        Assert.Equal(12.345, hulls.BlockStates.Tanks(info.BlockState)[0]);
        Assert.Equal(0, hulls.BlockStates.Tanks(source)[0]);
        Assert.Equal(0, hulls.Flight(wreck).PowerGenerated);
        Assert.Equal(0, hulls.Flight(wreck).ShieldCapacity);
        Assert.False(BlockSet.Has(hulls.Blocks(0), 6));
        hulls.BlockStates.Lose(info.BlockState, 4);
        Tick(rig.Server)();
        Assert.Equal(3, hulls.Count);
        var handle = hulls.HandleAt(wreck);
        for (var i = 0; i < 7; i++) hulls.BlockStates.Lose(info.BlockState, i);
        Tick(rig.Server)();
        Assert.False(hulls.IsAlive(handle));
    }

    [Fact]
    public void SplitPathTakesNoManagedMemory()
    {
        var content = Content();
        var probe = new AllocationProbe();
        while (probe.Run())
        {
            using var rig = new SaveRig(SaveRig.NewWorld(content), content, config: WreckageTests.Config);
            rig.Join();
            var tick = Tick(rig.Server);
            rig.Hulls.BlockStates.Lose(rig.Hulls.Info(0).BlockState, 2);
            probe.Start();
            tick();
            probe.Stop();
            Assert.Equal(2, rig.Hulls.Count);
        }
        Assert.Equal(0, probe.Bytes);
    }

}
