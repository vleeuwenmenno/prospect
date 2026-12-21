using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using Prospect.Engine.Net;
using Prospect.Engine.Time;
using Prospect.Game.Client;
using Prospect.Game.Protocol;
using Prospect.Game.Server;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

public sealed class VisualDamageTests
{
    // Dents of a block design held in the drone's slot: the test fleet, whose drones are ships of blocks.
    private static GameContent ReplicationContent() => FleetContent.SeeingFar();

    private static readonly GameContent Content = ReplicationContent();
    // A fixture held in the drone's slot is a small craft, as every drone must be (GameContent.RoleKinds). Its parts
    // collide as cubes of 2 m, 3 m apart along X.
    private static HullDesign Design(int count = 1, HullClass kind = HullClass.Ship) =>
        TestDesigns.Carrier(count, hull: 100).WithSolids(Enumerable.Range(0, count)
            .Select(i => new HullCollider(i, 0, new Vector3(i * 3, 0, 0), Vector3.One, Quaternion.Identity)).ToArray(), kind);

    /// <summary>Parts far enough apart that no dent in one reaches the next.</summary>
    private static HullDesign Sparse(int count) =>
        TestDesigns.Carrier(count, hull: 100).WithSolids(Enumerable.Range(0, count)
            .Select(i => new HullCollider(i, 0, new Vector3(i * 40, 0, 0), new Vector3(5), Quaternion.Identity)).ToArray());

    private static Vector3 Corner(int i) => new((i & 1) == 0 ? -5 : 5, (i & 2) == 0 ? -5 : 5, (i & 4) == 0 ? -5 : 5);

    [Fact]
    public void AHullKeepsItsDeepestDentsAndAPartItsShareOfThem()
    {
        var design = Sparse(20);
        void Hit(ref VisualDamageState state, int part, int corner, float share) =>
            state.Hit(design, part, design.BlockHitPoints(part) * share, design.BlockOffsets[part] + Corner(corner), -Corner(corner), 1);

        // Corners ten metres apart are dents of their own, four a part at most, and a deeper one takes the lightest's place.
        var one = new VisualDamageState();
        for (var corner = 0; corner < 4; corner++) Hit(ref one, 0, corner, 0.2f + corner * 0.1f);
        Assert.Equal(VisualDamageState.PartCapacity, one.Count);
        var version = one.Version;
        Hit(ref one, 0, 5, 0.1f);
        Assert.Equal(version, one.Version);
        Hit(ref one, 0, 5, 0.9f);
        Assert.Equal(VisualDamageState.PartCapacity, one.Count);
        Assert.DoesNotContain(one.Dents[..one.Count].ToArray(), dent => dent.Strength == (int)(0.2f * 255));
        Assert.Contains(one.Dents[..one.Count].ToArray(), dent => dent.Strength == (int)(0.9f * 255));

        // Sixteen a hull, by the same rule.
        var state = new VisualDamageState();
        for (var part = 0; part < 20; part++) Hit(ref state, part, 0, 0.1f + part * 0.01f);
        Assert.Equal(VisualDamageState.Capacity, state.Count);
        Assert.Equal(20u, state.Version);
        Assert.Equal(Enumerable.Range(4, 16), state.Dents[..].ToArray().Select(dent => dent.Part).Order());
        Assert.True(state.Valid(design));

        // The same place struck again: the deeper stands, and a lighter blow changes nothing.
        Hit(ref state, 19, 0, 0.1f);
        Assert.Equal(20u, state.Version);
        Hit(ref state, 19, 0, 0.7f);
        Assert.Equal(21u, state.Version);
        Assert.Equal(VisualDamageState.Capacity, state.Count);
        Assert.Single(state.Dents[..].ToArray(), dent => dent.Part == 19);
    }

    [Fact]
    public void ARefusedBlowChangesNothingAndEverySetHoldsByTheLoadRule()
    {
        // Cubes 2 m across that touch, so a dent on one lies on dents of its neighbours: blows that land on full sets,
        // merge with dents of other parts and are refused, in every order.
        var design = Touching(6);
        var random = new Random(1234);
        var refused = 0;
        for (var run = 0; run < 400; run++)
        {
            var state = new VisualDamageState();
            for (var blow = 0; blow < 60; blow++)
            {
                var part = random.Next(design.BlockCount);
                var point = design.BlockOffsets[part] + new Vector3(random.NextSingle() * 2.4f - 1.2f, random.NextSingle() * 2.4f - 1.2f, random.NextSingle() * 2.4f - 1.2f);
                var way = new Vector3(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f);
                var before = state;
                state.Hit(design, part, design.BlockHitPoints(part) * (0.02f + random.NextSingle() * 0.98f), point, way, blow);

                Assert.True(state.Valid(design));
                Assert.True(state.Count <= state.Version);
                for (var i = state.Count; i < VisualDamageState.Capacity; i++) Assert.Equal(default, state.Dents[i]);
                if (state.Version != before.Version) continue;
                refused++;
                Assert.Equal(before.Count, state.Count);
                Assert.Equal(Words(before), Words(state));
            }
        }

        Assert.True(refused > 1000);

        // The case that was found: four hard dents on one part, a lighter one of a part stored before them, and a blow
        // on the first part that lies on the lighter dent and is softer than the four.
        var near = Touching(2);
        var held = new VisualDamageState();
        held.Hit(near, 1, near.BlockHitPoints(1) * 0.1f, new Vector3(1, 0, 0), Vector3.UnitX, 1);
        for (var corner = 0; corner < 4; corner++)
            held.Hit(near, 0, near.BlockHitPoints(0), near.BlockOffsets[0] + new Vector3(-1, (corner & 1) * 2 - 1, (corner & 2) - 1), Vector3.UnitX, 2 + corner);
        Assert.Equal(5, held.Count);
        var kept = held;
        held.Hit(near, 0, near.BlockHitPoints(0) * 0.5f, new Vector3(1, 0, 0), Vector3.UnitX, 9);
        Assert.Equal(kept.Version, held.Version);
        Assert.Equal(Words(kept), Words(held));
        Assert.True(held.Valid(near));

        static HullDesign Touching(int count) =>
            TestDesigns.Carrier(count, hull: 100).WithSolids(Enumerable.Range(0, count)
                .Select(i => new HullCollider(i, 0, new Vector3(i * 2, 0, 0), Vector3.One, Quaternion.Identity)).ToArray());

        static ulong[] Words(VisualDamageState state)
        {
            var words = new ulong[VisualDamageState.Capacity];
            state.Write(words);
            return [state.Count, .. words];
        }
    }

    /// <summary>
    /// The capture's <c>--dent-part</c> takes 1 to 255: 1 is the lightest dent a blow makes and 255 the deepest, so
    /// every value it takes leaves a dent, and a larger one never a shallower dent.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(128)]
    [InlineData(255)]
    public void EveryScriptedStrengthLeavesADentFromTheLightestABlowMakesToTheDeepest(int strength)
    {
        using var rig = new PartShipRig(configure: (clock, clients) => new ServerConfig
        {
            MaxPlayers = clients,
            Clock = clock,
            FirstShip = FirstShipChoice.Starter,
            SpawnSector = new SectorCoord(-5, 0, 0),
            ScriptedFleetHurtSeconds = 0.1f,
            ScriptedDentParts = [],
            ScriptedDentStrength = strength
        });
        rig.Step(20);
        var rules = rig.Design.CollisionRules;
        Assert.Equal(rig.Design.BlockCount, rig.Info.Visual.Count);
        var lightest = (int)(rules.DentThreshold / rules.DentFullDamage * 255);
        var expected = lightest + (255 - lightest) * (strength - 1) / 254f;
        for (var i = 0; i < rig.Info.Visual.Count; i++)
            Assert.InRange(rig.Info.Visual.Dents[i].Strength, (int)expected - 1, (int)expected + 1);
    }

    [Fact]
    public void ADentIsWhereTheBlowFellAndNeverPullsMetalOut()
    {
        var design = Sparse(2);
        for (var side = 0; side < 6; side++)
        {
            var normal = BoxShape.FaceNormal(side);
            var at = design.BlockOffsets[1] + normal * 5f + new Vector3(1.234f, -2.345f, 3.456f) * (Vector3.One - Vector3.Abs(normal));
            var dent = Dent.At(design, 1, at, -normal, 200);
            Assert.True(dent.Valid(design));
            Assert.Equal(1, dent.Part);
            Assert.True(Vector3.Distance(at, dent.Point(design)) < 0.01f);
            Assert.True(Vector3.Dot(dent.Direction, -normal) > 0.9999f);

            // A blow along the skin, and one that would lift it, both turn inward.
            foreach (var way in new[] { new Vector3(normal.Y, normal.Z, normal.X), normal })
                Assert.True(Vector3.Dot(Dent.At(design, 1, design.BlockOffsets[1] + normal * 5f, way, 200).Direction, -normal) > 0.25f);
        }

        // Any way at all is kept to within a degree.
        var random = new Random(4);
        for (var i = 0; i < 10_000; i++)
        {
            var way = Vector3.Normalize(new Vector3((float)random.NextDouble() - 0.5f, (float)random.NextDouble() - 0.5f, (float)random.NextDouble() - 0.5f));
            Assert.True(Vector3.Dot(Dent.At(design, 0, design.BlockOffsets[0] - way * 4f, way, 1).Direction, way) > 0.9998f);
        }

        Assert.True(PartAdmission.MaxParts <= 1024, "a dent names its part in ten bits");
        Assert.Equal(new Dent(0), default);
        Assert.False(default(Dent).Valid(design));
    }

    [Fact]
    public void ADentStandsWhileItBendsAPartThatIsLeft()
    {
        // Three parts in a row, touching: the middle one is struck beside its neighbour.
        var design = TestDesigns.Carrier(3, hull: 100).WithSolids(Enumerable.Range(0, 3)
            .Select(i => new HullCollider(i, 0, new Vector3(i * 10, 0, 0), new Vector3(5), Quaternion.Identity)).ToArray());
        var state = new VisualDamageState();
        state.Hit(design, 1, design.BlockHitPoints(1), new Vector3(5.2f, 5, 0), -Vector3.UnitY, 1);
        Assert.True(state.Dents[0].Reaches(design, 0));
        Assert.False(state.Dents[0].Reaches(design, 2));

        var alive = design.FullSet.ToArray();
        BlockSet.Remove(alive, 1);
        state.Prune(design, alive);
        Assert.Equal((1, 1u), (state.Count, state.Version));
        BlockSet.Remove(alive, 0);
        state.Prune(design, alive);
        Assert.Equal((0, 2u), (state.Count, state.Version));
        Assert.Equal(default, state.Dents[0]);
    }

    [Theory]
    [InlineData(false, 20, true)]
    [InlineData(false, 2, false)]
    // The hardest ram leaves a part it found whole standing, so it leaves a dent as well.
    [InlineData(false, 1000, true)]
    public void BothCollisionSidesGateOnSurvivingPostShieldDamage(bool shield, float speed, bool dent)
    {
        var design = Design();
        using var hulls = new HullStore(2);
        var a = hulls.Create(1, 0, design, new Double3(1.95, 0, 0));
        var b = hulls.Create(2, 0, design, Double3.Zero);
        if (!shield) { hulls.State(a.Index).Shield = hulls.State(b.Index).Shield = 0; hulls.State(a.Index).ShieldOffline = true; hulls.State(b.Index).ShieldOffline = true; }
        hulls.State(a.Index).Velocity = new Vector3(-speed, 0, 0);
        var field = new HullField(hulls, [design]); field.BeginRound(); field.Step(a.Index, default, tick: 17);
        foreach (var index in new[] { a.Index, b.Index })
        {
            var v = hulls.Info(index).Visual;
            Assert.Equal(dent, v.Count > 0);
            if (dent) { Assert.Equal(17, v.Spark.Tick); Assert.Equal(1u, v.Spark.Sequence); Assert.True(v.Dents[0].Valid(design)); }
        }
    }

    [Fact]
    public void MetadataDoesNotChangePhysicsAndWarmContactAllocatesNothing()
    {
        var design = Design();
        using var states = new BlockStateStore();
        var body = states.Body(design);
        var visual = new VisualDamageState[1];
        var contacts = new[] { new VisualContact { Block = 0, Point = Vector3.UnitX, Normal = Vector3.UnitX } };
        body.Visual = visual; body.Contacts = contacts;
        var state = HullState.Spawn(default, design.Flight); state.ShieldOffline = true;
        for (var i = 0; i < 50; i++) { states.SetHitPoints(body.State, 0, design.BlockHitPoints(0)); HullSim.Damage(ref state, design.Flight, ref body, design.FullSet, 1, 20); }
        var allocation = new AllocationProbe();
        for (var i = 0; i < 1000; i++)
            while (allocation.Measuring()) { states.SetHitPoints(body.State, 0, design.BlockHitPoints(0)); HullSim.Damage(ref state, design.Flight, ref body, design.FullSet, 1, 20); }
        Assert.Equal(0, allocation.Bytes);
        var withVisual = state;
        states.SetHitPoints(body.State, 0, design.BlockHitPoints(0)); body.Visual = default;
        HullSim.Damage(ref state, design.Flight, ref body, design.FullSet, 1, 20);
        Assert.Equal(withVisual, state);
        Assert.True(design.NeedsRepair(0, design.Flight.HullPoints, visual[0].Count));
    }

    [Fact]
    public void CollisionPhysicsIsBitIdenticalWithCosmeticsDisabledAndPredictionCannotWrite()
    {
        var design = Design(); var disabled = design.WithRules(Content.Rules with { DentThreshold = float.MaxValue });
        using var a = new HullStore(2); using var b = new HullStore(2);
        var fieldA = new HullField(a, [design]); var fieldB = new HullField(b, [disabled]);
        foreach (var store in new[] { a, b })
        {
            store.Create(1, 0, design, new Double3(1.95, 0, 0)); store.Create(2, 0, design, default);
        }
        void Reset(HullStore store)
        {
            for (var i = 0; i < 2; i++)
            {
                store.State(i) = HullState.Spawn(i == 0 ? new Double3(1.95, 0, 0) : default, design.Flight);
                store.State(i).Shield = 0; store.State(i).ShieldOffline = true;
                store.BlockStates.SetHitPoints(store.Info(i).BlockState, 0, design.BlockHitPoints(0));
            }
            store.State(0).Velocity = new Vector3(-20, 0, 0);
        }
        Reset(a); Reset(b); fieldA.BeginRound(); fieldB.BeginRound(); fieldA.Step(0, default); fieldB.Step(0, default);
        Assert.True(a.Info(0).Visual.Count > 0); Assert.Equal(0, b.Info(0).Visual.Count);
        for (var i = 0; i < 2; i++) { Assert.Equal(a.State(i), b.State(i)); Assert.Equal(a.BlockHp(i).ToArray(), b.BlockHp(i).ToArray()); }
        for (var i = 0; i < 20; i++) { Reset(a); fieldA.BeginRound(); fieldA.Step(0, default, tick: i); }
        var allocation = new AllocationProbe();
        for (var i = 0; i < 100; i++)
            while (allocation.Measuring()) { Reset(a); fieldA.BeginRound(); fieldA.Step(0, default, tick: i); }
        Assert.Equal(0, allocation.Bytes);
        var predicted = new HullField(b, [design], authoritative: false); Reset(b); predicted.BeginRound(); predicted.Step(0, default);
        Assert.Equal(0u, b.Info(0).Visual.Version); Assert.Equal(0u, b.Info(1).Visual.Spark.Sequence);
    }

    [Fact]
    public void BulkIsAtomicAndRejectsGapsMalformedStaleAndWrongIdentity()
    {
        var content = ReplicationContent(); var design = content.Starter;
        using var replica = new BlockReplica(content);
        var record = new HullRecord { Id = 65536, Design = (byte)content.StarterDesign, VisualVersion = 2 };
        Assert.True(replica.Accept(record, 0));
        var state = new VisualDamageState(); state.Hit(design, 0, design.BlockHitPoints(0) * 0.2f, design.BlockOffsets[0], Vector3.UnitX, 1);
        var data = new ulong[VisualDamageState.Capacity]; state.Write(data);
        void Chunk(int offset, int count, uint version = 1, uint id = 65536, bool malformed = false)
        {
            var buffer = new byte[256]; var writer = new NetWriter(buffer);
            writer.WriteUInt32(id); writer.WriteByte(record.Design); writer.WriteUInt32(version);
            writer.WriteInt32(VisualDamageState.Capacity); writer.WriteInt32(offset); writer.WriteUInt16((ushort)count);
            for (var i = 0; i < count; i++) writer.WriteUInt64(data[offset + i]);
            var reader = new NetReader(writer.Written[..(writer.Length - (malformed ? 1 : 0))]);
            replica.Receive(ref reader, 1, true);
        }
        Chunk(10, 6); Assert.Equal(0u, replica.Visual(record.Id).Version);
        Chunk(0, 10); Chunk(10, 6, malformed: true); Assert.Equal(0u, replica.Visual(record.Id).Version);
        Chunk(10, 6); Assert.Equal(1u, replica.Visual(record.Id).Version);
        var owned = replica.Visual(record.Id);
        data[2] = data[0]; Chunk(0, 16, 2); Assert.Equal(1u, replica.Visual(record.Id).Version);
        data[2] = 0; Chunk(0, 16, 2, 0); Assert.Equal(1u, replica.Visual(record.Id).Version);
        Chunk(0, 16, 2); Chunk(0, 16, 1); Assert.Equal(2u, replica.Visual(record.Id).Version);
        Assert.Equal(1u, owned.Version); Assert.Equal(0u, replica.Visual(record.Id).Spark.Sequence);
        Assert.False(replica.Accept(new HullRecord { Id = record.Id, Design = (byte)content.DroneDesign }, 2));
    }

    private sealed class RefuseVisual(ITransport inner) : ITransport, ITransportHandler
    {
        private ITransportHandler? _handler;
        internal bool Refuse = true;
        internal int Attempts;
        internal uint LastBlockHull;
        internal readonly List<uint> VisualAttempts = [];
        internal readonly List<(long Tick, uint Hull)> VisualSent = [];
        internal long Tick;
        // A lane with no peer behind it that takes what it is not told to refuse, for a sender tested on its own.
        internal bool Takes;
        public string Description => inner.Description;
        public int MaxPayloadSize => inner.MaxPayloadSize;
        public bool IsInProcess => inner.IsInProcess;
        public bool Poll(ITransportHandler handler, ReceiveBudget budget) { _handler = handler; return inner.Poll(this, budget); }
        public void OnConnected(ITransport t, int peer) => _handler!.OnConnected(this, peer);
        public void OnDisconnected(ITransport t, int peer, DisconnectReason reason) => _handler!.OnDisconnected(this, peer, reason);
        public void OnMessage(ITransport t, int peer, NetChannel channel, ReadOnlySpan<byte> payload) => _handler!.OnMessage(this, peer, channel, payload);
        public bool Send(int peer, NetChannel channel, ReadOnlySpan<byte> payload)
        {
            if (payload[0] == (byte)MessageId.BlockState)
            {
                var reader = new NetReader(payload[1..]);
                LastBlockHull = reader.ReadUInt32();
            }
            if (payload[0] == (byte)MessageId.VisualState)
            {
                Attempts++;
                var reader = new NetReader(payload[1..]);
                var hull = reader.ReadUInt32();
                VisualAttempts.Add(hull);
                if (Refuse) return false;
                if (!inner.Send(peer, channel, payload) && !Takes) return false;
                VisualSent.Add((Tick, hull));
                return true;
            }
            return inner.Send(peer, channel, payload);
        }
        public int GetRoundTripMs(int peer) => inner.GetRoundTripMs(peer);
        public ulong GetPeerOrigin(int peer) => inner.GetPeerOrigin(peer);
        public void Disconnect(int peer) => inner.Disconnect(peer);
        public void Dispose() { }
    }

    /// <summary>
    /// Sets held back by a lane that takes nothing go out one spacing apart once it takes them again, never together:
    /// the spacing is of the sets the transport took, not of the ones that were queued.
    /// </summary>
    [Fact]
    public void DentSetsGoOutASpacingApartEvenAfterTheLaneWasFull()
    {
        var design = Content.Starter;
        using var hulls = new HullStore(2);
        var a = hulls.Create(1, 0, design, default);
        var b = hulls.Create(2, 0, design, default);
        foreach (var hull in new[] { a, b })
            hulls.Info(hull.Index).Visual.Hit(design, 0, design.BlockHitPoints(0) * 0.2f, design.BlockOffsets[0], Vector3.UnitX, 1);
        var sender = new BlockSender(Content.BlockTransfers);
        using var link = new LoopbackLink();
        var wire = new RefuseVisual(link.Server) { Takes = true };
        var buffer = new byte[Content.BlockTransfers.BytesPerTick];
        var spacing = Content.BlockTransfers.VisualTicks;
        var visible = new ulong[] { ulong.MaxValue };
        var bytes = new byte[27];
        for (long tick = 0; tick < 8 * spacing; tick++)
        {
            // The client asks for both sets in every acknowledgement; the lane takes nothing for the first spacing and a tick.
            var writer = new NetWriter(bytes);
            writer.WriteByte(2);
            foreach (var hull in new[] { a, b }) { writer.WriteUInt32(hull.Packed); writer.WriteUInt32(0); writer.WriteByte(2); writer.WriteUInt32(0); }
            var reader = new NetReader(writer.Written);
            sender.Receive(ref reader, hulls, tick, visible);
            wire.Refuse = tick <= spacing;
            wire.Tick = tick;
            sender.Send(wire, 0, buffer, tick, visible);
        }

        Assert.Contains(wire.VisualSent, sent => sent.Hull == a.Packed);
        Assert.Contains(wire.VisualSent, sent => sent.Hull == b.Packed);
        for (var i = 1; i < wire.VisualSent.Count; i++)
            Assert.True(wire.VisualSent[i].Tick - wire.VisualSent[i - 1].Tick >= spacing,
                $"sets went out at {string.Join(", ", wire.VisualSent.Select(sent => sent.Tick))}");
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void CosmeticRetriesDoNotStarveOtherHullsRecovery(bool activeCosmetic, bool lossRecovery)
    {
        var design = Content.Starter;
        using var hulls = new HullStore(2);
        var a = hulls.Create(1, 0, design, default);
        var b = hulls.Create(2, 0, design, default);
        foreach (var hull in new[] { a, b })
            hulls.Info(hull.Index).Visual.Hit(design, 0, design.BlockHitPoints(0) * 0.2f, design.BlockOffsets[0], Vector3.UnitX, 1);
        var sender = new BlockSender(Content.BlockTransfers);
        using var link = new LoopbackLink();
        var wire = new RefuseVisual(link.Server);
        var buffer = new byte[Content.BlockTransfers.BytesPerTick];
        void Request(bool includeB, long tick)
        {
            Span<byte> bytes = stackalloc byte[27];
            var writer = new NetWriter(bytes);
            writer.WriteByte(includeB ? (byte)2 : (byte)1);
            writer.WriteUInt32(a.Packed); writer.WriteUInt32(0); writer.WriteByte(2); writer.WriteUInt32(0);
            if (includeB)
            {
                writer.WriteUInt32(b.Packed); writer.WriteUInt32(0);
                writer.WriteByte(lossRecovery ? (byte)1 : (byte)2); writer.WriteUInt32(0);
            }
            var reader = new NetReader(writer.Written);
            sender.Receive(ref reader, hulls, tick, new ulong[] { ulong.MaxValue });
        }
        if (activeCosmetic)
        {
            Request(false, 0);
            sender.Send(wire, 0, buffer, 0, new ulong[] { ulong.MaxValue });
            Assert.Equal([a.Packed], wire.VisualAttempts);
        }
        Request(true, Content.BlockTransfers.RequestTicks);
        sender.Send(wire, 0, buffer, Content.BlockTransfers.RequestTicks, new ulong[] { ulong.MaxValue });
        if (lossRecovery) Assert.Equal(b.Packed, wire.LastBlockHull);
        else Assert.Contains(b.Packed, wire.VisualAttempts);
    }

    [Fact]
    public void RealSessionReplicatesBothSidesAndLateJoinSuppressesSparks()
    {
        var content = ReplicationContent(); var design = Design(kind: HullClass.Fighter);
        content.Designs[content.DroneDesign] = design;
        using var link = new LoopbackLink(); using var lateLink = new LoopbackLink(); using var observerLink = new LoopbackLink();
        var wire = new RefuseVisual(link.Server);
        using var server = new ServerHost(new ServerConfig { MaxPlayers = 3, FirstShip = FirstShipChoice.Starter }, content, wire, lateLink.Server, observerLink.Server);
        using var client = new ClientSession(link.Client, content, "Dent observer");
        using var observer = new ClientSession(observerLink.Client, content, "Second observer");
        var hulls = (HullStore)typeof(ServerHost).GetField("_hulls", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(server)!;
        var a = hulls.Create(0, (byte)content.DroneDesign, design, new Double3(10001.95, 0, 0));
        var b = hulls.Create(0, (byte)content.DroneDesign, design, new Double3(10000, 0, 0));
        long tick = 0;
        void Step(int count, ClientSession? late = null) { for (var i = 0; i < count; i++) { ((ITickHandler)server).Tick(tick++); ((ITickHandler)client).Tick(0); ((ITickHandler)observer).Tick(0); if (late is not null) ((ITickHandler)late).Tick(0); } }
        Step(20);
        hulls.State(a.Index).Position = new Double3(10001.95, 0, 0); hulls.State(b.Index).Position = new Double3(10000, 0, 0);
        hulls.State(a.Index).Shield = hulls.State(b.Index).Shield = 0;
        hulls.State(a.Index).ShieldOffline = hulls.State(b.Index).ShieldOffline = true;
        hulls.State(a.Index).Velocity = new Vector3(-20, 0, 0);
        Step(6);
        var recent = client.AcquireSnapshot(); var recentView = recent.Hulls.Take(recent.HullCount).Single(v => v.Id == a.Packed);
        Assert.True(recentView.Visual.Spark.Sequence > 0);
        Step(100); Assert.True(wire.Attempts > 0);
        var held = client.AcquireSnapshot(); var heldView = held.Hulls.Take(held.HullCount).Single(v => v.Id == a.Packed);
        Assert.Equal(0u, heldView.Visual.Version);
        Assert.True(heldView.Position != recentView.Position);
        hulls.Info(a.Index).Visual.Hit(design, 0, design.BlockHitPoints(0) * 0.4f, Vector3.UnitX, Vector3.UnitX, tick);
        wire.Refuse = false; Step(160);
        Assert.Equal(0u, heldView.Visual.Version);
        foreach (var h in new[] { a, b })
        {
            Assert.True(hulls.Info(h.Index).Visual.Count > 0);
            var snapshot = client.AcquireSnapshot();
            var view = snapshot.Hulls.Take(snapshot.HullCount).Single(v => v.Id == h.Packed);
            Assert.Equal(hulls.Info(h.Index).Visual.Version, view.Visual.Version);
            Assert.Equal(hulls.Info(h.Index).Visual.Dents[0], view.Visual.Dents[0]);
            var second = observer.AcquireSnapshot(); var secondView = second.Hulls.Take(second.HullCount).Single(v => v.Id == h.Packed);
            Assert.Equal(view.Visual.Version, secondView.Visual.Version); Assert.Equal(view.Visual.Dents[0], secondView.Visual.Dents[0]);
        }
        using var late = new ClientSession(lateLink.Client, content, "Late dent observer"); Step(300, late);
        var lateSnapshot = late.AcquireSnapshot(); var lateHull = lateSnapshot.Hulls.Take(lateSnapshot.HullCount).Single(v => v.Id == a.Packed);
        Assert.Equal(hulls.Info(a.Index).Visual.Version, lateHull.Visual.Version); Assert.Equal(0u, lateHull.Visual.Spark.Sequence);
        hulls.Destroy(a); var fresh = hulls.Create(0, (byte)content.DroneDesign, design, new Double3(10100, 0, 0));
        Assert.NotEqual(a.Packed, fresh.Packed); Assert.Equal(0, hulls.Info(fresh.Index).Visual.Count); Step(60, late);
        var snapshotFresh = client.AcquireSnapshot(); Assert.Equal(0u, snapshotFresh.Hulls.Take(snapshotFresh.HullCount).Single(v => v.Id == fresh.Packed).Visual.Version);
        Assert.Null(server.Fault);
    }

    [Fact]
    public void RockContactReplicatesWithoutDeformingAsteroid()
    {
        var content = ReplicationContent(); var design = Design(kind: HullClass.Fighter); content.Designs[content.DroneDesign] = design;
        using var link = new LoopbackLink();
        using var server = new ServerHost(new ServerConfig { MaxPlayers = 1, FirstShip = FirstShipChoice.Starter }, content, link.Server);
        using var client = new ClientSession(link.Client, content, "Rock observer");
        var hulls = (HullStore)typeof(ServerHost).GetField("_hulls", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(server)!;
        long tick = 0;
        void Step(int count) { for (var i = 0; i < count; i++) { ((ITickHandler)server).Tick(tick++); ((ITickHandler)client).Tick(0); } }
        Step(20);
        var galaxy = client.AcquireSnapshot().Galaxy!;
        var rocks = new RockField(galaxy); var sector = rocks.Sector(default);
        var rock = sector.Asteroids.Take(sector.AsteroidCount).First(a => a.Radius >= 80);
        var outward = Vector3.UnitX;
        var radius = rock.Radius * AsteroidShape.RadiusAlong(rock.Shape, Vector3.Transform(outward, Quaternion.Conjugate(rock.Rotation)));
        var position = galaxy.CenterOf(default) + rock.LocalPosition + outward * (radius + 0.9f);
        var h = hulls.Create(0, (byte)content.DroneDesign, design, position);
        hulls.State(h.Index).Shield = 0; hulls.State(h.Index).ShieldOffline = true; hulls.State(h.Index).Velocity = -outward * 20;
        Step(90);
        Assert.True(hulls.Info(h.Index).Visual.Count > 0);
        var snapshot = client.AcquireSnapshot(); var view = snapshot.Hulls.Take(snapshot.HullCount).Single(v => v.Id == h.Packed);
        Assert.Equal(hulls.Info(h.Index).Visual.Dents[0], view.Visual.Dents[0]);
        Assert.Equal(hulls.Info(h.Index).Visual.Version, view.Visual.Version);
        Assert.Equal(rock, sector.Asteroids.Take(sector.AsteroidCount).First(a => a.Radius >= 80));
    }

    [Fact]
    public void InvalidProfilesAndNonfiniteContactsNeverPublish()
    {
        var design = Design(); var state = new VisualDamageState();
        state.Hit(design, 0, float.NaN, Vector3.Zero, Vector3.UnitX, 0);
        state.Hit(design, 0, 100, new Vector3(float.PositiveInfinity), Vector3.UnitX, 0);
        Assert.Equal(0u, state.Version); Assert.Equal(0u, state.Spark.Sequence);
        var valid = Dent.At(design, 0, Vector3.UnitX, -Vector3.UnitX, 1);
        var words = new ulong[VisualDamageState.Capacity];
        void Refused(params ulong[] sent)
        {
            Array.Clear(words);
            sent.CopyTo(words, 0);
            Assert.False(VisualDamageState.Read(words, design, 2, out _));
        }

        words[0] = valid.Word;
        Assert.True(VisualDamageState.Read(words, design, 2, out var read));
        Assert.Equal((1, 2u, valid), (read.Count, read.Version, read.Dents[0]));
        Refused(valid.Word + (ulong)design.BlockCount);
        Refused(valid.Word | 255ul << 40);
        Refused(valid.Word | 255ul << 48);
        Refused(valid.Word & ~(255ul << 56));
        Refused(valid.Word, valid.Word);
        Refused(0, valid.Word);
        Refused(valid.Word, valid.Word + (1 << 10), valid.Word + (2 << 10), valid.Word + (3 << 10), valid.Word + (4 << 10));
        Assert.False(VisualDamageState.Read(words.AsSpan(0, 15), design, 2, out _));
    }

    [Fact]
    public void TuningIsHashedAndStateSizeIsFixed()
    {
        using var copy = new ContentCopy(); copy.Replace("rules/ships.json", "\"dentThreshold\": 0.02", "\"dentThreshold\": 0.03");
        Assert.NotEqual(Content.Identity, copy.Load().Identity);
        Assert.Equal(Dent.WireBytes, Marshal.SizeOf<Dent>());
        Assert.Equal(160, Marshal.SizeOf<VisualDamageState>());
    }
}
