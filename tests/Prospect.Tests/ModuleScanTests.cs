using System.Reflection;
using System.Text.Json.Nodes;
using Prospect.Engine.Net;
using Prospect.Engine.Time;
using Prospect.Game.Client;
using Prospect.Game.Protocol;
using Prospect.Game.Server;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

public sealed class ModuleScanTests
{
    internal sealed class Wire(ITransport inner) : ITransport, ITransportHandler
    {
        internal uint Owner;
        internal int Leaks, Surveys;
        private ITransportHandler? _handler;
        public string Description => inner.Description;
        public int MaxPayloadSize => inner.MaxPayloadSize;
        public bool IsInProcess => inner.IsInProcess;
        public bool Poll(ITransportHandler handler, ReceiveBudget budget) { _handler = handler; return inner.Poll(this, budget); }
        public void OnConnected(ITransport transport, int peer) => _handler!.OnConnected(this, peer);
        public void OnDisconnected(ITransport transport, int peer, DisconnectReason reason) => _handler!.OnDisconnected(this, peer, reason);
        public void OnMessage(ITransport transport, int peer, NetChannel channel, ReadOnlySpan<byte> payload) => _handler!.OnMessage(this, peer, channel, payload);
        public bool Send(int peer, NetChannel channel, ReadOnlySpan<byte> payload)
        {
            if (payload[0] == (byte)MessageId.ModuleSurvey)
            {
                Span<ModuleObservation> records = stackalloc ModuleObservation[ModuleMessage.MaxObservations];
                var reader = new NetReader(payload[1..]);
                if (!ModuleMessage.Read(ref reader, records, out _, out var count)) Leaks++;
                else for (var i = 0; i < count; i++) { Surveys++; if (records[i].Owner != Owner) Leaks++; }
            }
            return inner.Send(peer, channel, payload);
        }
        public void Disconnect(int peer) => inner.Disconnect(peer);
        public int GetRoundTripMs(int peer) => inner.GetRoundTripMs(peer);
        public ulong GetPeerOrigin(int peer) => inner.GetPeerOrigin(peer);
        public void Dispose() { }
    }

    internal sealed class Rig : IDisposable
    {
        internal readonly GameContent Content;
        internal readonly ServerHost Server;
        internal readonly ClientSession[] Clients;
        internal readonly HullStore Hulls;
        internal readonly Wire[] Wires;
        private readonly ManualTime _clock = new();
        internal long Tick;
        internal Rig(bool equipped = true, string quality = "Common", string locator = "asteroidLocator")
        {
            using var copy = new ContentCopy(fleet: true);
            if (equipped)
            {
                // The Surveyor carries one scanner of each family; its locator is the kind asked for.
                copy.Write("parts/module_starter.json", copy.Read("parts/surveyor.json").Replace("\"type\": \"advancedLocator\"", $"\"type\": \"{locator}\""));
                var fleet = JsonNode.Parse(copy.Read("ships/fleet.json"))!;
                fleet["starter"] = JsonNode.Parse("""{ "file": "module_starter", "name": "Surveyor", "class": "ship", "color": [0.46, 0.48, 0.52] }"""u8);
                copy.Write("ships/fleet.json", fleet.ToJsonString());
                var catalogue = JsonNode.Parse(copy.Read("parts/industrial.json"))!;
                // No tier scales a part's figures: a scanner of another quality is written out with its own. Rare
                // scans in 0.7 of the time, Alien Tech resolves to a hundredth.
                foreach (var part in catalogue["parts"]!.AsArray())
                    if (part!["scanner"] is { } scanner)
                    {
                        scanner["quality"] = quality.Replace(" ", "");
                        if (quality == "Rare") scanner["scanSeconds"] = (double)scanner["scanSeconds"]! * 0.7;
                        if (quality == "Alien Tech") scanner["accuracy"] = 1.0;
                    }
                copy.Write("parts/industrial.json", catalogue.ToJsonString());
            }

            Content = copy.Load();
            var links = new[] { new LoopbackLink(), new LoopbackLink() };
            Wires = links.Select(l => new Wire(l.Server)).ToArray();
            Server = new ServerHost(new ServerConfig { MaxPlayers = 2, Clock = _clock }, Content, Wires[0], Wires[1]);
            Clients = links.Select((l, i) => new ClientSession(l.Client, Content, $"Module{i}", clock: _clock)).ToArray();
            Hulls = (HullStore)typeof(ServerHost).GetField("_hulls", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(Server)!;
            Until(() => Clients.All(c => c.AcquireSnapshot().OwnHull >= 0));
            for (var i = 0; i < Wires.Length; i++) Wires[i].Owner = Owner(i);
        }
        internal uint Owner(int i = 0) => Clients[i].AcquireSnapshot().PlayerId;
        internal int Hull(int i = 0)
        {
            var snapshot = Clients[i].AcquireSnapshot();
            return (int)(snapshot.Hulls[snapshot.OwnHull].Id & 65535);
        }
        internal ModuleScanView Scan(int i = 0)
        {
            var connections = (Array)typeof(ServerHost).GetField("_connections", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(Server)!;
            foreach (var connection in connections)
                if ((uint)connection!.GetType().GetField("PlayerId")!.GetValue(connection)! == Owner(i))
                    return (ModuleScanView)connection.GetType().GetField("ModuleScan")!.GetValue(connection)!;
            return default;
        }
        internal void Step()
        {
            _clock.Advance(ManualTime.Tick);
            ((ITickHandler)Server).Tick(Tick);
            foreach (var client in Clients) ((ITickHandler)client).Tick(Tick);
            Tick++;
        }
        internal void Until(Func<bool> condition)
        {
            for (var n = 0; n < 4000 && !condition(); n++) { Step(); Thread.Sleep(1); }
            Assert.True(condition());
        }
        internal RockRef PlaceNearRock()
        {
            var sector = new SectorContent();
            Server.Galaxy.Generate(default, sector);
            Assert.True(sector.AsteroidCount > 0);
            var rock = sector.Asteroids[0];
            Hulls.State(Hull()).Position = Server.Galaxy.CenterOf(default) + rock.LocalPosition + new Double3(0, rock.Radius + 200, 0);
            return new(default, 0);
        }
        public void Dispose() { foreach (var client in Clients) client.Dispose(); Server.Dispose(); }
    }

    [Fact]
    public void AsteroidScanRequiresEquipmentRangeTimePowerAndCooldownAndKeepsPrivateKnowledge()
    {
        using var rig = new Rig();
        var rock = rig.PlaceNearRock();
        rig.Server.RequestModuleScan(rig.Owner(), new(ModuleFamily.AsteroidScanner, rock.Sector, rock.Index));
        rig.Until(() => rig.Scan().State == ModuleScanState.Scanning);
        var scan = rig.Scan();
        Assert.Equal(300, scan.CompletesTick - scan.StartedTick);
        Assert.Empty(rig.Server.ModuleKnowledge(rig.Owner()).ToArray());
        rig.Until(() => rig.Scan().State == ModuleScanState.Completed);
        var knowledge = rig.Server.ModuleKnowledge(rig.Owner());
        Assert.Equal(1, knowledge.Length);
        Assert.True(knowledge[0].Mass > 0);
        Assert.True(knowledge[0].Radius > 0);
        Assert.Empty(rig.Server.ModuleKnowledge(rig.Owner(1)).ToArray());
        rig.Server.RequestModuleScan(rig.Owner(), new(ModuleFamily.AsteroidScanner, rock.Sector, rock.Index));
        Assert.Equal(ModuleScanState.Cooldown, rig.Scan().State);
        rig.Until(() => rig.Tick > rig.Scan().CooldownUntil(ModuleFamily.AsteroidScanner));
        rig.Hulls.State(rig.Hull()).Position += new Double3(10000, 0, 0);
        rig.Server.RequestModuleScan(rig.Owner(), new(ModuleFamily.AsteroidScanner, rock.Sector, rock.Index));
        rig.Until(() => rig.Scan().State == ModuleScanState.OutOfRange);
    }

    [Theory]
    [InlineData("Common")]
    [InlineData("Alien Tech")]
    public void AnAsteroidScanPublishesTheMixAsFarAsTheScannerResolvesIt(string quality)
    {
        using var rig = new Rig(quality: quality);
        var galaxy = rig.Server.Galaxy;
        var accuracy = rig.Content.Starter.Stats.AsteroidScanner.Accuracy;

        // An asteroid with two mix-ins, the second of them under five points: a trace for a Common scanner.
        var sector = new SectorContent();
        RockRef? found = null;
        Asteroid rock = default;
        for (var x = 0; x < 40 && found is null; x++)
        {
            var coord = new SectorCoord(x, 0, 0);
            galaxy.Generate(coord, sector);
            for (var i = 0; i < sector.AsteroidCount && found is null; i++)
                if (sector.Asteroids[i].Mix2 >= 0 && sector.Asteroids[i].Mix2Share < 0.045f && sector.Asteroids[i].Mix1Share > 0.055f)
                { rock = sector.Asteroids[i]; found = new RockRef(coord, i); }
        }
        Assert.NotNull(found);
        var target = found.Value;
        rig.Hulls.State(rig.Hull()).Position = galaxy.CenterOf(target.Sector) + rock.LocalPosition + new Double3(0, rock.Radius + 200, 0);
        rig.Server.RequestModuleScan(rig.Owner(), new(ModuleFamily.AsteroidScanner, target.Sector, target.Index));
        rig.Until(() => rig.Scan().State == ModuleScanState.Completed);
        var record = rig.Server.ModuleKnowledge(rig.Owner())[0];

        // Every resource in the rock is named; a figure is whole steps of the scanner's resolution and never above the truth.
        Assert.Equal((rock.Resource, rock.Mix1, rock.Mix2), (record.Resource, record.Mix1, record.Mix2));
        Assert.Equal(ModuleScanRules.Resolved(rock.Grade, accuracy), record.Grade);
        Assert.Equal(ModuleScanRules.Resolved(rock.Mix1Share, accuracy), record.Mix1Share);
        Assert.Equal(ModuleScanRules.Resolved(rock.Mix2Share, accuracy), record.Mix2Share);
        Assert.True(record.Grade <= rock.Grade + 1e-6f && record.Mix1Share <= rock.Mix1Share + 1e-6f && record.Mix2Share <= rock.Mix2Share + 1e-6f);
        Assert.True(record.Grade > 0 && record.Mix1Share > 0);
        if (quality == "Common")
            Assert.Equal(0f, record.Mix2Share);
        else
            Assert.True(record.Mix2Share > 0);

        // The owner's client is sent the same observation, mix and all.
        rig.Until(() => rig.Clients[0].AcquireSnapshot().Modules.Count == 1);
        var seen = rig.Clients[0].AcquireSnapshot().Modules.Records[0];
        Assert.Equal((record.Resource, record.Grade, record.Mix1, record.Mix1Share, record.Mix2, record.Mix2Share, record.Mass),
            (seen.Resource, seen.Grade, seen.Mix1, seen.Mix1Share, seen.Mix2, seen.Mix2Share, seen.Mass));
        Assert.Equal(0, rig.Wires[0].Leaks + rig.Wires[1].Leaks);
    }

    [Theory]
    [InlineData(ModuleFamily.GasScanner)]
    [InlineData(ModuleFamily.AsteroidScanner)]
    [InlineData(ModuleFamily.AsteroidLocator)]
    public void NoEquipmentAndNoPowerAreExplicitRefusals(ModuleFamily family)
    {
        using (var rig = new Rig(false))
        {
            rig.Server.RequestModuleScan(rig.Owner(), new(family, default));
            Assert.Equal(ModuleScanState.NoEquipment, rig.Scan().State);
        }
        using (var rig = new Rig())
        {
            rig.Hulls.State(rig.Hull()).Energy = 0;
            rig.Server.RequestModuleScan(rig.Owner(), new(family, default));
            Assert.Equal(ModuleScanState.NoPower, rig.Scan().State);
        }
    }

    [Fact]
    public void LocatorPublishesOnlyCoarseResultsAndQualityChangesTime()
    {
        using var rig = new Rig(quality: "Rare");
        rig.PlaceNearRock();
        rig.Server.RequestModuleScan(rig.Owner(), new(ModuleFamily.AsteroidLocator, default));
        rig.Until(() => rig.Scan().State == ModuleScanState.Scanning);
        Assert.Equal(84, rig.Scan().CompletesTick - rig.Scan().StartedTick);
        rig.Until(() => rig.Scan().State == ModuleScanState.Completed);
        var records = rig.Server.ModuleKnowledge(rig.Owner());
        Assert.True(records.Length > 0);
        foreach (var record in records)
        {
            Assert.Equal(0, record.Grade); Assert.Equal(0, record.Mass); Assert.Equal(0, record.Radius);
            Assert.Equal(ModuleQuality.Rare, record.Quality);
            Assert.True(ModuleScanRules.InRange(rig.Scan().Origin, record.Position, 0, rig.Content.Starter.Stats.AsteroidLocator.Range));
        }
        rig.Server.RequestModuleScan(rig.Owner(), new(ModuleFamily.AsteroidLocator, default));
        Assert.Equal(ModuleScanState.Cooldown, rig.Scan().State);
    }

    [Fact]
    public void GasScanReturnsTheSampledCloudRegion()
    {
        using var rig = new Rig();
        var galaxy = rig.Server.Galaxy;
        GasCloudPlacement placement = default;
        var found = false;
        for (var x = -150; x < 150 && !found; x++)
            if (galaxy.GasClouds!.TryGetCloud(galaxy, new(x, 0, -77), out var cloud))
            { placement = new(new(x, 0, -77), cloud); found = true; }
        Assert.True(found);
        rig.Hulls.State(rig.Hull()).Position = GasCloudQuery.CenterOf(galaxy, placement);
        rig.Server.RequestModuleScan(rig.Owner(), new(ModuleFamily.GasScanner, placement.Anchor));
        rig.Until(() => rig.Scan().State == ModuleScanState.Scanning);
        Assert.Equal(240, rig.Scan().CompletesTick - rig.Scan().StartedTick);
        Assert.Empty(rig.Server.ModuleKnowledge(rig.Owner()).ToArray());
        rig.Until(() => rig.Scan().State == ModuleScanState.Completed);
        var record = rig.Server.ModuleKnowledge(rig.Owner())[0];
        Assert.Equal(placement.Anchor, record.Sector);
        Assert.InRange(record.Gas.Purity, 0, 1);
        Assert.True(record.Gas.Density > 0);
        rig.Server.RequestModuleScan(rig.Owner(), new(ModuleFamily.GasScanner, placement.Anchor));
        Assert.Equal(ModuleScanState.Cooldown, rig.Scan().State);
        rig.Until(() => rig.Tick > rig.Scan().CooldownUntil(ModuleFamily.GasScanner));
        rig.Server.RequestModuleScan(rig.Owner(), new(ModuleFamily.GasScanner, placement.Anchor));
        rig.Until(() => rig.Scan().State == ModuleScanState.Scanning);
        rig.Hulls.State(rig.Hull()).Position += new Double3(10000, 0, 0);
        rig.Until(() => rig.Scan().State == ModuleScanState.OutOfRange);
        Assert.Equal(record.RecordedTick, rig.Server.ModuleKnowledge(rig.Owner())[0].RecordedTick);
    }

    private static GasCloudPlacement FindCloud(Rig rig)
    {
        var galaxy = rig.Server.Galaxy;
        for (var x = -150; x < 150; x++)
            if (galaxy.GasClouds!.TryGetCloud(galaxy, new(x, 0, -77), out var cloud))
                return new(new(x, 0, -77), cloud);
        Assert.Fail("no cloud on the test row");
        return default;
    }

    [Fact]
    public void EachFamilyCoolsOnItsOwnSoGasAndLocatorNeverBlockEachOther()
    {
        using var rig = new Rig();
        var placement = FindCloud(rig);
        rig.Hulls.State(rig.Hull()).Position = GasCloudQuery.CenterOf(rig.Server.Galaxy, placement);
        var gas = new ModuleScanRequest(ModuleFamily.GasScanner, placement.Anchor);
        var pulse = new ModuleScanRequest(ModuleFamily.AsteroidLocator, default);

        // Gas first: its cooldown is set, the other two are untouched and the locator runs at once.
        rig.Server.RequestModuleScan(rig.Owner(), gas);
        rig.Until(() => rig.Scan().State == ModuleScanState.Completed);
        var after = rig.Scan();
        Assert.True(after.GasCooldownUntilTick > rig.Tick);
        Assert.Equal(0, after.AsteroidCooldownUntilTick);
        Assert.Equal(0, after.LocatorCooldownUntilTick);
        rig.Server.RequestModuleScan(rig.Owner(), pulse);
        Assert.Equal(ModuleScanState.Preparing, rig.Scan().State);
        Assert.Equal(after.GasCooldownUntilTick, rig.Scan().GasCooldownUntilTick);
        rig.Until(() => rig.Scan().State == ModuleScanState.Completed);
        Assert.True(rig.Scan().LocatorCooldownUntilTick > rig.Tick);
        Assert.Equal(after.GasCooldownUntilTick, rig.Scan().GasCooldownUntilTick);

        // Both cool now; a refusal names the family asked and changes neither countdown.
        var before = rig.Scan();
        rig.Server.RequestModuleScan(rig.Owner(), gas);
        Assert.Equal(ModuleScanState.Cooldown, rig.Scan().State);
        Assert.Equal(before.GasCooldownUntilTick, rig.Scan().GasCooldownUntilTick);
        Assert.Equal(before.LocatorCooldownUntilTick, rig.Scan().LocatorCooldownUntilTick);
        rig.Server.RequestModuleScan(rig.Owner(), pulse);
        Assert.Equal(ModuleScanState.Cooldown, rig.Scan().State);

        // Gas cools for 10 s and the locator for 15, so gas is free first while the locator still cools.
        rig.Until(() => rig.Tick > rig.Scan().GasCooldownUntilTick);
        Assert.True(rig.Scan().LocatorCooldownUntilTick > rig.Tick);
        rig.Server.RequestModuleScan(rig.Owner(), pulse);
        Assert.Equal(ModuleScanState.Cooldown, rig.Scan().State);
        rig.Server.RequestModuleScan(rig.Owner(), gas);
        Assert.Equal(ModuleScanState.Preparing, rig.Scan().State);
    }

    [Fact]
    public void ALocatorPulseDoesNotBlockGasAndTheSnapshotCarriesAllThreeCountdowns()
    {
        using var rig = new Rig();
        var placement = FindCloud(rig);
        rig.Hulls.State(rig.Hull()).Position = GasCloudQuery.CenterOf(rig.Server.Galaxy, placement);
        rig.Server.RequestModuleScan(rig.Owner(), new(ModuleFamily.AsteroidLocator, default));
        rig.Until(() => rig.Scan().State == ModuleScanState.Completed);
        rig.Server.RequestModuleScan(rig.Owner(), new(ModuleFamily.GasScanner, placement.Anchor));
        Assert.Equal(ModuleScanState.Preparing, rig.Scan().State);
        rig.Until(() => rig.Scan().State == ModuleScanState.Completed);
        var server = rig.Scan();
        Assert.True(server.LocatorCooldownUntilTick > 0);
        Assert.True(server.GasCooldownUntilTick > 0);
        Assert.Equal(0, server.AsteroidCooldownUntilTick);
        rig.Until(() => rig.Clients[0].AcquireSnapshot().Modules.Scan.GasCooldownUntilTick == server.GasCooldownUntilTick);
        var seen = rig.Clients[0].AcquireSnapshot().Modules.Scan;
        Assert.Equal(server.LocatorCooldownUntilTick, seen.LocatorCooldownUntilTick);
        Assert.Equal(0, seen.AsteroidCooldownUntilTick);
        // The other player's cooldowns are their own.
        Assert.Equal(0, rig.Scan(1).GasCooldownUntilTick);
        Assert.Equal(0, rig.Scan(1).LocatorCooldownUntilTick);
    }

    [Fact]
    public void BridgePublishesOnlyTheOwnersObservationsAcrossTwoRealSessions()
    {
        using var rig = new Rig();
        var rock = rig.PlaceNearRock();
        rig.Clients[0].Input.StartAsteroidScan(rock);
        rig.Until(() => rig.Clients[0].AcquireSnapshot().Modules.Scan.State == ModuleScanState.Scanning);
        for (var i = 0; i < 10; i++) rig.Step();
        var probe = new AllocationProbe();
        while (probe.Measuring()) rig.Step();
        Assert.Equal(0, probe.Bytes);
        var live = rig.Clients[0].AcquireSnapshot();
        Assert.True(live.Hulls[live.OwnHull].Power.Modules > 0);
        Assert.True(rig.Hulls.Info(rig.Hull()).Power.Modules > 0);
        rig.Until(() => rig.Clients[0].AcquireSnapshot().Modules.Count > 0);
        var modules = rig.Clients[0].AcquireSnapshot().Modules;
        Assert.Equal(ModuleScanState.Completed, modules.Scan.State);
        Assert.Equal(rig.Owner(), modules.Records[0].Owner);
        Assert.Equal(0, rig.Clients[1].AcquireSnapshot().Modules.Count);
        Assert.Equal(0, rig.Wires[0].Leaks);
        Assert.Equal(0, rig.Wires[1].Leaks);
        Assert.True(rig.Wires[0].Surveys > 0);
        Assert.Equal(0, rig.Wires[1].Surveys);
    }

    [Fact]
    public void LosingTheModuleCancelsWithoutPublishingAndStartsCooldown()
    {
        using var rig = new Rig();
        var rock = rig.PlaceNearRock();
        rig.Clients[0].Input.StartAsteroidScan(rock);
        rig.Until(() => rig.Scan().State == ModuleScanState.Scanning);
        var hull = rig.Hull();
        ref var info = ref rig.Hulls.Info(hull);
        var design = rig.Content.Designs[info.Design];
        var block = design.Stats.AsteroidScanner.Mount - 1;
        Assert.True(rig.Hulls.BlockStates.Hit(info.BlockState, block, 1e9f));
        rig.Until(() => rig.Scan().State == ModuleScanState.Cancelled);
        Assert.True(rig.Scan().CooldownUntil(ModuleFamily.AsteroidScanner) > rig.Tick);
        Assert.Equal(0, rig.Clients[0].AcquireSnapshot().Modules.Count);
    }

    [Theory]
    [InlineData(ModuleFamily.GasScanner)]
    [InlineData(ModuleFamily.AsteroidScanner)]
    [InlineData(ModuleFamily.AsteroidLocator)]
    public void AllFamiliesRequirePowerAndHonorQualityFigures(ModuleFamily family)
    {
        using var rig = new Rig(quality: "Alien Tech");
        var equipment = rig.Content.Starter.Stats.Module(family);
        Assert.Equal(ModuleQuality.AlienTech, equipment.Quality);
        Assert.Equal(1, equipment.Accuracy);
        rig.Hulls.State(rig.Hull()).Energy = 0;
        rig.Server.RequestModuleScan(rig.Owner(), new(family, default));
        Assert.Equal(ModuleScanState.NoPower, rig.Scan().State);
        var energy = (float)(equipment.PowerDraw / 60);
        Assert.True(ModuleScanRules.Spend(ref energy, equipment));
        Assert.Equal(0, energy);
    }

    [Fact]
    public void SharedPowerAndDisclosureRulesAllocateNothing()
    {
        var surveyor = TestShips.Example(FleetContent.Value, "surveyor");
        PartHull.Figures(surveyor, FleetContent.Value.Rules, surveyor.FullSet, default, out _, out var stats);
        var selected = stats.GasScanner;
        var record = new ModuleObservation { Mix1 = -1, Mix2 = -1, Family = ModuleFamily.GasScanner };
        record.Gas.Shares[0] = .92f; record.Gas.Shares[1] = .08f;
        var probe = new AllocationProbe();
        while (probe.Measuring())
        {
            var energy = 10f;
            ModuleScanRules.Spend(ref energy, selected);
            ModuleScanRules.Disclose(ref record, selected);
        }
        Assert.Equal(0, probe.Bytes);
        var empty = 0f;
        Assert.False(ModuleScanRules.Spend(ref empty, selected));
        Assert.Equal(0, empty);
    }
}
