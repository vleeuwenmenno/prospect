using System.Numerics;
using System.Reflection;
using System.Text.Json;
using Prospect.Client.Render;
using Prospect.Client.World;
using Prospect.Engine.Net;
using Prospect.Engine.Time;
using Prospect.Game.Client;
using Prospect.Game.Protocol;
using Prospect.Game.Server;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

public sealed class DesignTransferTests
{
    private sealed class Wire(ITransport inner) : ITransport, ITransportHandler
    {
        internal int Designs;
        internal bool Refuse, Gap;
        private readonly byte[] _rewrite = new byte[65536];
        public string Description => inner.Description;
        public int MaxPayloadSize => inner.MaxPayloadSize;
        public bool IsInProcess => inner.IsInProcess;
        private ITransportHandler? _handler;
        public bool Poll(ITransportHandler handler, ReceiveBudget budget) { _handler = handler; return inner.Poll(this, budget); }
        public void OnConnected(ITransport transport, int peer) => _handler!.OnConnected(this, peer);
        public void OnDisconnected(ITransport transport, int peer, DisconnectReason reason) => _handler!.OnDisconnected(this, peer, reason);
        public void OnMessage(ITransport transport, int peer, NetChannel channel, ReadOnlySpan<byte> payload) => _handler!.OnMessage(this, peer, channel, payload);
        public bool Send(int peer, NetChannel channel, ReadOnlySpan<byte> payload)
        {
            if (payload[0] == (byte)MessageId.DesignData && payload[1] != 255) Designs++;
            if (Gap && payload[0] == (byte)MessageId.Snapshot)
            {
                var reader = new NetReader(payload[1..]); SnapshotHeader.TryRead(ref reader, out var header);
                var writer = new NetWriter(_rewrite); header.Write(ref writer);
                for (var i = 0; i < header.HullCount; i++)
                {
                    HullRecord.TryRead(ref reader, out var record);
                    record.LossStart = record.Revision; record.LossCount = 0; record.Write(ref writer);
                }
                return inner.Send(peer, channel, writer.Written);
            }
            if (Refuse && channel == NetChannel.Bulk) return false;
            return inner.Send(peer, channel, payload);
        }
        public void Disconnect(int peer) => inner.Disconnect(peer);
        public int GetRoundTripMs(int peer) => inner.GetRoundTripMs(peer);
        public ulong GetPeerOrigin(int peer) => inner.GetPeerOrigin(peer);
        public void Dispose() { }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RealJoinUsesServerOrderAndDownloadedDamageGeometry(bool missing)
    {
        var local = FleetContent.Value;
        using var copy = new ContentCopy(fleet: true);
        // The server's starting fleet in the other order, and with missing, a starting ship the client has never seen.
        var fleet = System.Text.Json.Nodes.JsonNode.Parse(copy.Read("ships/fleet.json"))!;
        var ships = fleet["startingFleet"]!.AsArray();
        var first = ships[0]!.DeepClone();
        ships.RemoveAt(0);
        ships.Add(first);
        copy.Write("ships/fleet.json", fleet.ToJsonString());
        if (missing) copy.Replace("parts/skiff.json", "{ \"type\": \"tank\", \"size\": \"M\", \"steps\": 2,", "{ \"type\": \"tank\", \"size\": \"M\", \"steps\": 3,");
        var authoritative = copy.Load();
        Assert.Equal(local.Identity, authoritative.Identity);
        using var link = new LoopbackLink();
        var wire = new Wire(link.Server) { Refuse = true };
        using var server = new ServerHost(new ServerConfig(), authoritative, wire);
        using var client = new ClientSession(link.Client, local, "Designs");
        long tick = 0;
        void Step() { ((ITickHandler)server).Tick(tick); ((ITickHandler)client).Tick(tick++); }
        for (var i = 0; i < 10; i++) Step();
        Assert.Equal(SessionState.Downloading, client.AcquireSnapshot().State);
        wire.Refuse = false;
        // A decode that is running finishes before the next interval, so 500 of them are enough on any machine.
        for (var i = 0; i < 500 && client.AcquireSnapshot().HullCount == 0; i++) { TestWorkers.Settle(client, "the client"); Step(); }
        var snapshot = client.AcquireSnapshot();
        Assert.Equal(SessionState.Active, snapshot.State);
        Assert.NotSame(local, snapshot.Content);
        Assert.Equal(authoritative.StartingFleet, snapshot.Content.StartingFleet);
        for (var i = 0; i < authoritative.Designs.Length; i++)
        {
            Assert.Equal(DesignBytes.Encode(authoritative.Designs[i]), DesignBytes.Encode(snapshot.Content.Designs[i]));
            Assert.Equal(authoritative.Designs[i].Stats, snapshot.Content.Designs[i].Stats);
        }
        Assert.Equal(missing, wire.Designs > 0);
        var hulls = (HullStore)typeof(ServerHost).GetField("_hulls", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(server)!;
        var own = snapshot.Hulls[snapshot.OwnHull].Id;
        var index = (int)(own & 65535);
        // Suppress the loss journal to force recovery against the received design.
        wire.Gap = true;
        var lost = authoritative.Starter.BlockCount - 1;
        hulls.BlockStates.Lose(hulls.Info(index).BlockState, lost);
        for (var i = 0; i < 80; i++) Step();
        snapshot = client.AcquireSnapshot();
        Assert.True(snapshot.Hulls[snapshot.OwnHull].Revision >= 1u);
        Assert.False(BlockSet.Has(snapshot.Hulls[snapshot.OwnHull].Blocks.Span, lost));
        Assert.NotSame(local.Designs, snapshot.Content.Designs);
        Assert.Null(client.Fault);
    }

    [Fact]
    public void MalformedCatalogueAndOversizedChunksFailWithoutPublication()
    {
        var content = FleetContent.Value;
        var cache = new DesignCatalogue(content);
        foreach (var oversized in new[] { false, true })
        {
            using var download = new DesignDownload(content, cache);
            var bytes = new byte[64]; var w = new NetWriter(bytes);
            w.WriteByte(255); w.WriteInt32(oversized ? int.MaxValue : 4); w.WriteInt32(0); w.WriteUInt16(4);
            w.WriteBytes(new byte[] { 1, 2, 0, 0 });
            var r = new NetReader(w.Written); download.Receive(ref r);
            Assert.True(download.Failed); Assert.Null(download.Result);
        }
    }

    [Fact]
    public void BadCanonicalHashNeverPublishesAndSlotsShareOneBudget()
    {
        var content = FleetContent.Value;
        var cache = new DesignCatalogue(content);
        using var download = new DesignDownload(content, cache);
        var manifest = (byte[])cache.Manifest.Clone();
        var entry = 4 + content.StartingFleet.Length;
        manifest[entry + 4] ^= 1;
        void Receive(byte id, byte[] data)
        {
            var packet = new byte[data.Length + 11]; var writer = new NetWriter(packet);
            writer.WriteByte(id); writer.WriteInt32(data.Length); writer.WriteInt32(0);
            writer.WriteUInt16((ushort)data.Length); writer.WriteBytes(data);
            var reader = new NetReader(writer.Written); download.Receive(ref reader);
        }
        Receive(255, manifest);
        Receive(0, cache.Bytes[0]);
        using var link = new LoopbackLink();
        var buffer = new byte[4096];
        for (var i = 0; i < 100 && !download.Failed; i++) { TestWorkers.Settle(download, "the download"); download.Tick(link.Client, buffer, i); }
        Assert.True(download.Failed); Assert.Null(download.Result);

        var sender = new BlockSender(content.BlockTransfers);
        Assert.True(sender.QueueDesign(0, cache.Bytes[0], 0));
        Assert.False(sender.QueueDesign(1, cache.Bytes[1], 0));
        Assert.True(sender.QueueDesign(1, cache.Bytes[1], content.BlockTransfers.RequestTicks));
        Assert.False(sender.QueueDesign(2, cache.Bytes[2], content.BlockTransfers.RequestTicks * 2));
        Assert.False(sender.QueueDesign(0, cache.Bytes[0], content.BlockTransfers.RequestTicks * 3));
        var first = new BlockTransfer(32768) { Hull = uint.MaxValue, Design = 0, Data = new byte[4096] };
        var second = new BlockTransfer(32768) { Hull = 1, Count = 200 };
        var budget = 1024;
        first.Send(link.Server, 0, buffer, ref budget);
        second.Send(link.Server, 0, buffer, ref budget);
        Assert.Equal(0, budget); Assert.Equal(0, second.Offset);
    }

    [Fact]
    public void ConflictingHashMetadataFailsAndDisconnectJoinsAnInFlightDecode()
    {
        var content = FleetContent.Value; var cache = new DesignCatalogue(content);
        var manifest = (byte[])cache.Manifest.Clone(); var first = 4 + content.StartingFleet.Length;
        cache.Hashes[0].CopyTo(manifest, first + 36 + 4);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(manifest.AsSpan(first + 36), cache.Bytes[0].Length + 1);
        static void Feed(DesignDownload download, byte id, byte[] data)
        {
            var packet = new byte[11 + data.Length]; var writer = new NetWriter(packet);
            writer.WriteByte(id); writer.WriteInt32(data.Length); writer.WriteInt32(0);
            writer.WriteUInt16((ushort)data.Length); writer.WriteBytes(data);
            var reader = new NetReader(writer.Written); download.Receive(ref reader);
        }
        using (var invalid = new DesignDownload(content, cache))
        {
            Feed(invalid, 255, manifest);
            Assert.True(invalid.Failed); Assert.Null(invalid.Result);
        }
        manifest = (byte[])cache.Manifest.Clone(); manifest[first + 4] ^= 1;
        var pending = new DesignDownload(content, cache);
        Feed(pending, 255, manifest); Feed(pending, 0, cache.Bytes[0]);
        pending.Dispose();
        Assert.Null(typeof(DesignDownload).GetField("_worker", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(pending));
        Assert.Null(pending.Result);
    }

    [Theory]
    [InlineData("starter")]
    [InlineData("drone")]
    [InlineData("work drone")]
    public void AManifestThatGivesARoleTheWrongKindIsRefusedAsASavedWorldWouldBe(string role)
    {
        // Each role is asked of the kind its code was written for (GameContent.RoleKinds): the starting ship is no
        // small craft, the two drones are, and the work drone has no jump drive. A server that names another for one
        // is refused, whatever its designs are: here the Skiff, which is no small craft, the escape drone, which is,
        // and which jumps.
        var content = PartShipRig.Shipped.WithPartShip();
        var cache = new DesignCatalogue(content);
        var part = (byte)(content.Designs.Length - 1);
        Assert.NotNull(content.Designs[part].Parts);

        byte[] Manifest(byte starter, byte drone, byte workDrone, byte[] fleet)
        {
            var count = content.Designs.Length;
            var manifest = new byte[5 + fleet.Length + count * 36];
            var writer = new NetWriter(manifest);
            writer.WriteByte((byte)count); writer.WriteByte(drone); writer.WriteByte(workDrone); writer.WriteByte(starter);
            writer.WriteByte((byte)fleet.Length); writer.WriteBytes(fleet);
            for (var i = 0; i < count; i++) { writer.WriteInt32(cache.Bytes[i].Length); writer.WriteBytes(cache.Hashes[i]); }
            return manifest;
        }

        GameContent? Download(byte[] manifest)
        {
            using var download = new DesignDownload(content, cache);
            var packet = new byte[manifest.Length + 11];
            var writer = new NetWriter(packet);
            writer.WriteByte(255); writer.WriteInt32(manifest.Length); writer.WriteInt32(0);
            writer.WriteUInt16((ushort)manifest.Length); writer.WriteBytes(manifest);
            var reader = new NetReader(writer.Written); download.Receive(ref reader);
            using var link = new LoopbackLink();
            var buffer = new byte[4096];
            for (var i = 0; i < 100 && !download.Failed && download.Result is null; i++) download.Tick(link.Client, buffer, i);
            Assert.True(download.Failed || download.Result is not null, "the download should end");
            return download.Result;
        }

        var (starter, drone, workDrone) = ((byte)content.StarterDesign, (byte)content.DroneDesign, (byte)content.WorkDroneDesign);
        Assert.NotNull(Download(Manifest(starter, drone, workDrone, [])));
        var refused = role switch
        {
            "starter" => Manifest(drone, drone, workDrone, []),
            "drone" => Manifest(starter, part, workDrone, []),
            _ => Manifest(starter, drone, drone, []),
        };
        Assert.Null(Download(refused));
    }

    [Fact]
    public void ManifestAggregateBudgetIncludesCachedAndRepeatedEntries()
    {
        var content = FleetContent.Value;
        var cache = new DesignCatalogue(content);
        using var download = new DesignDownload(content, cache);
        // The largest design 255 times is more than the catalogue's budget.
        var largest = 0;
        for (var i = 1; i < cache.Bytes.Length; i++)
            if (cache.Bytes[i].Length > cache.Bytes[largest].Length) largest = i;
        Assert.True(255L * cache.Bytes[largest].Length > content.BlockTransfers.CatalogueBytes);
        var manifest = new byte[5 + 255 * 36];
        var writer = new NetWriter(manifest);
        writer.WriteByte(255); writer.WriteByte(0); writer.WriteByte(1); writer.WriteByte(2); writer.WriteByte(0);
        for (var i = 0; i < 255; i++)
        {
            writer.WriteInt32(cache.Bytes[largest].Length); writer.WriteBytes(cache.Hashes[largest]);
        }
        var packet = new byte[manifest.Length + 11];
        writer = new NetWriter(packet);
        writer.WriteByte(255); writer.WriteInt32(manifest.Length); writer.WriteInt32(0);
        writer.WriteUInt16((ushort)manifest.Length); writer.WriteBytes(manifest);
        var reader = new NetReader(writer.Written); download.Receive(ref reader);
        Assert.True(download.Failed);
        Assert.Null(download.Result);
        Assert.Null(typeof(DesignDownload).GetField("_designs", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(download));
        using var files = new ContentCopy(fleet: true);
        var fleet = System.Text.Json.Nodes.JsonNode.Parse(files.Read("ships/fleet.json"))!;
        fleet["startingFleet"] = new System.Text.Json.Nodes.JsonArray(Enumerable.Range(0, 252).Select(i =>
            (System.Text.Json.Nodes.JsonNode)new System.Text.Json.Nodes.JsonObject { ["file"] = "miner", ["name"] = "Miner " + i, ["class"] = "ship", ["color"] = new System.Text.Json.Nodes.JsonArray(0.5, 0.5, 0.5) }).ToArray());
        files.Write("ships/fleet.json", fleet.ToJsonString());
        Assert.Throws<InvalidDataException>(() => files.Load());
    }

    [Fact]
    public void ManyCacheMissesCanFinishAfterOldSixHundredTickDeadline()
    {
        var local = FleetContent.Value;
        using var files = new ContentCopy(fleet: true);
        var fleet = System.Text.Json.Nodes.JsonNode.Parse(files.Read("ships/fleet.json"))!;
        fleet["startingFleet"] = new System.Text.Json.Nodes.JsonArray(Enumerable.Range(0, 29).Select(i =>
            (System.Text.Json.Nodes.JsonNode)new System.Text.Json.Nodes.JsonObject { ["file"] = "skiff", ["name"] = "admission" + i, ["class"] = "ship", ["color"] = new System.Text.Json.Nodes.JsonArray(0.5, 0.5, 0.5) }).ToArray());
        files.Write("ships/fleet.json", fleet.ToJsonString());
        var serverContent = files.Load();
        using var link = new LoopbackLink();
        using var server = new ServerHost(new ServerConfig(), serverContent, link.Server);
        using var client = new ClientSession(link.Client, local, "Many designs");
        var tick = 0;
        for (; tick < 2000 && client.AcquireSnapshot().HullCount == 0; tick++)
        {
            TestWorkers.Settle(client, "the client");
            ((ITickHandler)server).Tick(tick); ((ITickHandler)client).Tick(tick);
        }
        Assert.True(tick > 600);
        Assert.Equal(SessionState.Active, client.AcquireSnapshot().State);
        Assert.Equal(32, client.AcquireSnapshot().Content.Designs.Length);
        var slow = local.BlockTransfers with { BytesPerTick = 64 };
        Assert.True(slow.TransferTicks > slow.Transfers * (long)slow.MaxBytes / (64 - BlockTransfer.HeaderBytes));
    }

    [Fact]
    public void RefusedCatalogueExpiresAndLeavesNoClientWorker()
    {
        var content = FleetContent.Value;
        using var link = new LoopbackLink();
        using var server = new ServerHost(new ServerConfig(), content, new Wire(link.Server) { Refuse = true });
        using var client = new ClientSession(link.Client, content, "Timeout");
        for (var tick = 0; tick < content.BlockTransfers.AdmissionTicks + 10; tick++)
        { ((ITickHandler)server).Tick(tick); ((ITickHandler)client).Tick(tick); }
        Assert.Equal(SessionState.Ended, client.AcquireSnapshot().State);
        Assert.Null(client.Fault);
    }
}
