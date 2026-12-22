using System.Numerics;
using System.Reflection;
using Prospect.Engine.Net;
using Prospect.Game.Client;
using Prospect.Game.Persistence;
using Prospect.Game.Protocol;
using Prospect.Game.Server;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// A ram beyond the server's own memory of it (docs/roadmap/ships-rework.md, "P12a as built"): told to the pilot it
/// strikes, kept in a saved world, and with a rammer whose load nobody else is told.
/// </summary>
public class RamSessionTests(ITestOutputHelper output)
{
    /// <summary>Every new owner flies the giant of the balance tests; the Skiff is a design of the catalogue too.</summary>
    private static readonly GameContent Giants = TestShips.StartingAs(RamBalanceTests.GiantJson(), "Giant");

    private static ServerConfig OpenSpace(ManualTime clock, int clients) => new() { MaxPlayers = clients, Clock = clock, SpawnSector = new SectorCoord(-5, 0, 0) };

    private static HullHandle Create(ServerHost server, uint owner, byte design, Double3 at) =>
        (HullHandle)typeof(ServerHost).GetMethod("CreateHull", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(server, [owner, design, at, true, 0ul])!;

    /// <summary>Puts a hull so that it strikes a part of another from the side, tail tip first, as <see cref="RamBalanceTests"/> does.</summary>
    private static void Aim(HullStore hulls, HullField field, int rammer, int struck, float speed, float gap, int part = 0)
    {
        var ram = field.Designs[hulls.Info(rammer).Design];
        var victim = field.Designs[hulls.Info(struck).Design];
        ref var state = ref hulls.State(struck);
        var tip = 0f;
        for (var i = 0; i < ram.BlockCount; i++) tip = Math.Max(tip, ram.BlockOffsets[i].Z + ram.BlockHalfExtents[i].Z);
        var start = victim.BlockOffsets[part] - Vector3.UnitX * (gap + tip);
        hulls.State(rammer).Position = state.Position + HullRotation.Rotate(start, state.Orientation);
        hulls.State(rammer).Orientation = PartHull.Settle(Quaternion.Normalize(state.Orientation * Quaternion.CreateFromRotationMatrix(Matrix4x4.CreateWorld(Vector3.Zero, -Vector3.UnitX, Vector3.UnitY))));
        hulls.State(rammer).Velocity = state.Velocity + HullRotation.Rotate(Vector3.UnitX * speed, state.Orientation);
        hulls.State(rammer).AngularVelocity = default;
    }

    private static RamWire Wire(params (int Place, RamRecord Ram)[] rams)
    {
        var table = default(RamTable);
        foreach (var (place, ram) in rams) table[place] = ram;
        var wire = default(RamWire);
        wire.Rams = table;
        wire.Tell([0, 7, 0, 0xFF_00_00_00], 1000);
        return wire;
    }

    private static readonly RamRecord Some = new() { Partner = 9, Damage = 1234.5f, Shock = 55, Ticks = 77, Breaks = 2 };

    [Fact]
    public void TheHeaderCarriesTheOwnHullsRamsAndOneByteForNone()
    {
        Span<byte> buffer = stackalloc byte[SnapshotHeader.MaxWireSize];
        var writer = new NetWriter(buffer);
        var plain = new SnapshotHeader { ServerTick = 4, OwnHull = 3 };
        plain.Write(ref writer);
        Assert.Equal(plain.WireSize, writer.Length);
        Assert.Equal(1, plain.OwnRams.WireSize);

        var header = plain;
        header.OwnRams = Wire((0, Some), (3, Some with { Ticks = 1, Damage = 0 }));
        header.OwnRams.Link(0x30004, 3);
        header.OwnRams.Link(0x10009, 0);
        writer = new NetWriter(buffer);
        header.Write(ref writer);
        Assert.Equal(header.WireSize, writer.Length);
        var reader = new NetReader(writer.Written[1..]);
        Assert.True(SnapshotHeader.TryRead(ref reader, out var read));
        Assert.Equal(0, reader.Remaining);
        Assert.Equal((1234.5f, 55f, (ushort)77, (byte)2, 0ul), (read.OwnRams.Rams[0].Damage, read.OwnRams.Rams[0].Shock, read.OwnRams.Rams[0].Ticks, read.OwnRams.Rams[0].Breaks, read.OwnRams.Rams[0].Partner));
        Assert.Equal((0, 0, 1), (read.OwnRams.Rams[1].Ticks, read.OwnRams.Rams[2].Ticks, read.OwnRams.Rams[3].Ticks));
        Assert.Equal((2, new RamWire.HullLink(0x30004, 3), new RamWire.HullLink(0x10009, 0)), (read.OwnRams.LinkCount, read.OwnRams.Links[0], read.OwnRams.Links[1]));
        Assert.Equal((2, new RamWire.PartShare(1, 7), new RamWire.PartShare(3, 0xFF_00_00_00)), (read.OwnRams.PartCount, read.OwnRams.Parts[0], read.OwnRams.Parts[1]));

        // Cut anywhere it is refused, never thrown at.
        for (var length = 0; length < writer.Length - 1; length++)
        {
            reader = new NetReader(writer.Written.Slice(1, length));
            Assert.False(SnapshotHeader.TryRead(ref reader, out _));
        }

        // As full as it can be, the header is as long as its bound says: every ram and link is told, and the hurt parts
        // take the room that is left, so no other ship's record is ever pushed out of a full snapshot.
        foreach (var (tanks, lasers, parts) in new[] { (0, 0, RamWire.MaxParts), (TankFuel.MaxTanks - 1, LaserHeat.MaxLasers, 2), (TankFuel.MaxTanks, LaserHeat.MaxLasers, 1) })
        {
            header.SetTanks(new double[tanks]);
            header.SetLasers(default, lasers);
            header.OwnRams = default;
            for (var i = 0; i < RamTable.Places; i++) header.OwnRams.Rams[i] = Some;
            for (var i = 0u; i < 20; i++) header.OwnRams.Link(i + 1, 1);
            header.OwnRams.Tell(Enumerable.Repeat(1u, 200).ToArray(), SnapshotHeader.MaxWireSize - header.WireSize);
            writer = new NetWriter(buffer);
            header.Write(ref writer);
            Assert.InRange(writer.Length, 1, SnapshotHeader.MaxWireSize);
            if (parts == 1) Assert.Equal(SnapshotHeader.MaxWireSize, writer.Length);
            reader = new NetReader(writer.Written[1..]);
            Assert.True(SnapshotHeader.TryRead(ref reader, out read));
            Assert.Equal((RamWire.MaxLinks, parts), (read.OwnRams.LinkCount, read.OwnRams.PartCount));
        }
    }

    [Theory]
    [InlineData("damage")]
    [InlineData("shock")]
    [InlineData("negative")]
    [InlineData("a link to a closed place")]
    [InlineData("a link to no place")]
    [InlineData("a link to no hull")]
    [InlineData("a share of a closed place")]
    [InlineData("a share of nothing")]
    [InlineData("a part twice")]
    [InlineData("a place too many")]
    [InlineData("a hull linked twice")]
    [InlineData("longer than any ram")]
    [InlineData("as long as a number goes")]
    [InlineData("more breaks than any ram")]
    [InlineData("all the breaks of a byte")]
    [InlineData("all the damage there is")]
    [InlineData("all the shock there is")]
    public void RamsNoHullCanBeInAreRefused(string what)
    {
        var wire = Wire((0, Some), (3, Some));
        wire.Link(5, 0);
        byte[] Bytes(RamWire of)
        {
            var bytes = new byte[RamWire.MaxWireSize];
            var writer = new NetWriter(bytes);
            of.Write(ref writer);
            return writer.Written.ToArray();
        }

        bool Reads(byte[] bytes)
        {
            var reader = new NetReader(bytes);
            return RamWire.TryRead(ref reader, out _);
        }

        Assert.True(Reads(Bytes(wire)));
        switch (what)
        {
            case "damage": wire.Rams[0].Damage = float.NaN; break;
            case "shock": wire.Rams[3].Shock = float.PositiveInfinity; break;
            case "negative": wire.Rams[0].Damage = -1; break;
            case "a link to a closed place": wire.Links[0] = new(5, 1); break;
            case "a link to no place": wire.Links[0] = new(5, 200); break;
            case "a link to no hull": wire.Links[0] = new(0, 0); break;
            case "a share of a closed place": wire.Parts[0] = new(1, 0x100); break;
            case "a share of nothing": wire.Parts[0] = new(1, 0); break;
            case "a part twice": wire.Parts[1] = wire.Parts[0]; break;
            case "a hull linked twice": wire.Link(5, 3); break;
            case "longer than any ram": wire.Rams[0].Ticks = 3601; break;
            case "as long as a number goes": wire.Rams[0].Ticks = ushort.MaxValue; break;
            case "more breaks than any ram": wire.Rams[0].Breaks = 65; break;
            case "all the breaks of a byte": wire.Rams[0].Breaks = byte.MaxValue; break;
            case "all the damage there is": wire.Rams[0].Damage = float.MaxValue; break;
            case "all the shock there is": wire.Rams[0].Shock = float.MaxValue; break;
        }

        var spoiled = Bytes(wire);
        if (what == "a place too many") spoiled[0] |= 1 << RamTable.Places;
        Assert.False(Reads(spoiled));
    }

    /// <summary>
    /// Every count within its own bound and yet more than any server sends: 1,650 bytes where the header's bound is
    /// 1,272. It is refused, as the room of the hull records hangs on that bound.
    /// </summary>
    [Fact]
    public void AHeaderLongerThanTheLongestIsRefused()
    {
        var header = new SnapshotHeader { ServerTick = 4, OwnHull = 3 };
        header.SetTanks(new double[TankFuel.MaxTanks]);
        header.SetLasers(default, LaserHeat.MaxLasers);
        for (var i = 0; i < RamTable.Places; i++) header.OwnRams.Rams[i] = Some;
        for (var i = 0u; i < RamWire.MaxLinks; i++) header.OwnRams.Link(i + 1, 1);
        header.OwnRams.Tell(Enumerable.Repeat(1u, RamWire.MaxParts).ToArray(), 1000);
        bool Reads()
        {
            var bytes = new byte[2000];
            var writer = new NetWriter(bytes);
            header.Write(ref writer);
            Assert.Equal(header.WireSize, writer.Length);
            var reader = new NetReader(writer.Written[1..]);
            return SnapshotHeader.TryRead(ref reader, out _);
        }

        Assert.Equal(1650, header.WireSize);
        Assert.False(Reads());
        header.OwnRams.PartCount = 2;
        Assert.Equal(SnapshotHeader.MaxWireSize + 6, header.WireSize);
        Assert.False(Reads());
        header.OwnRams.PartCount = 1;
        Assert.True(Reads());
    }

    /// <summary>What the reader lets through is what some content allows; a client holds it to the rules of its own world, to the last of each.</summary>
    [Fact]
    public void RamsPastTheWorldsOwnRulesAreRefusedByWhoeverKnowsThem()
    {
        var rules = Giants.Rules;
        RamRecord whole = new() { Damage = rules.CollisionDamageCap, Shock = rules.CollisionShockCap * rules.CollisionShockScale, Ticks = RamTable.Lasts(rules), Breaks = (byte)rules.JointBreaks };
        Assert.True(Wire((0, whole), (2, whole)).Fits(rules));
        Assert.True(default(RamWire).Fits(rules));
        Assert.False(Wire((0, whole), (2, whole with { Damage = MathF.BitIncrement(whole.Damage) })).Fits(rules));
        Assert.False(Wire((0, whole), (2, whole with { Shock = MathF.BitIncrement(whole.Shock) })).Fits(rules));
        Assert.False(Wire((0, whole), (2, whole with { Ticks = (ushort)(whole.Ticks + 1) })).Fits(rules));
        Assert.False(Wire((0, whole), (2, whole with { Breaks = (byte)(whole.Breaks + 1) })).Fits(rules));

        // And the client asks: a snapshot with such a ram moves nothing it shows.
        using var rig = new PartShipRig(configure: OpenSpace, content: Giants);
        var tick = rig.Snap().ServerTick;
        rig.Info.Rams[0] = whole with { Partner = 500, Ticks = 100 };
        rig.Step(6);
        Assert.True(rig.Snap().ServerTick > tick);
        var corrections = rig.Snapshots;
        rig.Info.Rams[0].Ticks = 3000;
        rig.Step(6);
        Assert.Equal(corrections, rig.Snapshots);
    }

    /// <summary>
    /// A world closed with a pilot out in the drone and wrecks about, one of them of a ship long gone. Each is loaded as
    /// a part of the ship it came off, broken off by what broke it off: a load gives nobody a new ram.
    /// </summary>
    [Fact]
    public void WhatCameOffAShipIsStillThatShipAfterALoad()
    {
        var folder = SaveRig.NewWorld(Giants);
        ulong ship, lost, drone, wreck;
        using (var rig = new SaveRig(folder, Giants))
        {
            rig.Join();
            var slot = PartShipSaveTests.Flown(rig);
            ship = rig.Hulls.Info(slot).Entity;
            var at = rig.Hulls.State(slot).Position;
            var design = rig.Hulls.Info(slot).Design;
            var gone = Create(rig.Server, 0, design, at + new Double3(0, 9000, 0));
            lost = rig.Hulls.Info(gone.Index).Entity;
            var other = Create(rig.Server, 0, design, at + new Double3(0, 5000, 0)).Index;
            rig.Hulls.Info(other).Wreck = true;
            rig.Field.ReadFigures(other);
            rig.Hulls.State(other).Energy = rig.Hulls.State(other).Shield = 0;
            (rig.Hulls.Info(other).Family, rig.Hulls.Info(other).BrokenBy) = (lost, ship);
            wreck = rig.Hulls.Info(other).Entity;
            rig.Hulls.Destroy(gone);
            rig.Tick(5);
            var connection = ((System.Collections.IEnumerable)rig.Get<object>("_connections")).Cast<object>().First();
            typeof(ServerHost).GetMethod("TakeControl", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(rig.Server, [connection, 0u]);
            var flown = Enumerable.Range(0, rig.Hulls.Slots).Single(i => rig.Hulls.IsAliveAt(i) && rig.Hulls.Info(i).EscapeDrone);
            drone = rig.Hulls.Info(flown).Entity;
            Assert.Equal(ship, rig.Field.Family(flown));
            Assert.True(rig.Close().Clean);
        }

        using var second = new SaveRig(folder, Giants);
        int Slot(ulong entity) => Enumerable.Range(0, second.Hulls.Slots).Single(i => second.Hulls.IsAliveAt(i) && second.Hulls.Info(i).Entity == entity);
        Assert.Equal(ship, second.Field.Family(Slot(drone)));
        Assert.Equal((lost, ship), (second.Hulls.Info(Slot(wreck)).Family, second.Hulls.Info(Slot(wreck)).BrokenBy));
        Assert.DoesNotContain(Enumerable.Range(0, second.Hulls.Slots), i => second.Hulls.IsAliveAt(i) && second.Hulls.Info(i).Entity == lost);
    }

    /// <summary>
    /// A giant struck twice in one crash, flown by a client that hears of the first touch while it predicts the
    /// second: at every tick what is left of the ram, of each part and of the ship is what the server has for that tick.
    /// </summary>
    [Fact]
    public void AClientInTheMiddleOfARamPredictsTheRestOfItAsTheServerDoes()
    {
        using var rig = new PartShipRig(configure: OpenSpace, content: Giants);
        rig.Clients[0].Input.Submit(new PlayerControls { ToggleDampeners = true });
        rig.Step(20);
        var hulls = rig.Hulls;
        var rammer = Create(rig.Server, 0, rig.Info.Design, rig.State.Position + new Double3(0, 500, 0));
        hulls.Info(rammer.Index).Wreck = true;
        rig.Field.ReadFigures(rammer.Index);
        Aim(hulls, rig.Field, rammer.Index, rig.Slot, 20, 40);

        string Of(HullStore store, int slot)
        {
            ref var info = ref store.Info(slot);
            var rams = info.Rams;
            return $"{string.Join(',', store.Blocks(slot).ToArray())} | {string.Join(' ', Enumerable.Range(0, RamTable.Places).Select(i => $"{rams[i].Damage}/{rams[i].Shock}/{rams[i].Ticks}/{rams[i].Breaks}"))}"
                + $" | {string.Join(',', store.BlockStates.RamShares(info.BlockState).ToArray())} | {string.Join(',', store.BlockHp(slot).ToArray())}";
        }

        var predicted = new Dictionary<long, string>();
        var (compared, inRam, contacts, touches) = (0, 0, 0, new List<long>());
        for (var n = 0; n < 420; n++)
        {
            rig.Step();
            if (rig.Contacts > contacts) touches.Add(rig.Tick - 1);
            contacts = rig.Contacts;
            var now = Of(hulls, rig.Slot);
            if (predicted.TryGetValue(rig.Tick - 1, out var was))
            {
                Assert.True(was == now, $"tick {rig.Tick - 1}, contacts at {string.Join(',', touches)}:\nclient {was}\nserver {now}");
                compared++;
                if (RamTable.Any(rig.Info.Rams)) inRam++;
            }

            predicted[rig.PredictedTick] = Of(rig.Near, 0);
        }

        output.WriteLine($"{compared} ticks agree, {inRam} of them in a ram; contacts at {string.Join(',', touches)}; {rig.Figures}");
        Assert.True(compared > 400 && inRam > 100);
        Assert.True(touches.Count > 1 && touches[^1] - touches[0] > 6, "the ships did not touch again after the client had heard of the first contact");
        Assert.False(RamTable.Any(rig.Info.Rams));
    }

    /// <summary>
    /// A small ship struck side on in the ticks round the end of its charge, by a hull that steps before it. Its drive
    /// leaves with the branch that breaks off: neither the server's ship nor the client's prediction of it is ever in
    /// the tunnel without a drive, and both end the same.
    /// </summary>
    [Fact]
    public void AShipThatLosesItsDriveAsItFiresIsNotInTransitInThePredictionEither()
    {
        using var copy = new ContentCopy();
        copy.Write("parts/giant.json", RamBalanceTests.GiantJson());
        copy.Replace("ships/fleet.json", "\"file\": \"starter\"", "\"file\": \"giant\"");
        copy.Replace("ships/fleet.json", "\"file\": \"skiff\"", "\"file\": \"starter\"");
        FleetContent.GrantCatalogue(copy.Root);
        var content = copy.Load();
        var (lost, went) = (0, 0);
        var struckAfter = 0;
        var gap = 40f;
        while (struckAfter == 0 && gap < 44) Run(null);
        Assert.True(struckAfter > 0, "no blow took the drive off");
        foreach (var off in new[] { -3, -1, 0, 1, 2, 3, 4, 6 }) Run(off);
        Assert.True(lost >= 3 && went >= 1, $"{lost} lost the drive, {went} got away");

        // The first runs find a blow that takes the drive off and how many ticks on it falls: at three metres a tick that
        // hangs on where the tick finds the ships. The others end the charge that long from the start, or so many ticks later.
        void Run(int? early)
        {
            using var rig = new PartShipRig(configure: PartShipRig.OpenSpace, content: content, started: server =>
            {
                var first = Create(server, 0, (byte)server.Content.StarterDesign, server.Content.Galaxy.CenterOf(new SectorCoord(-5, 0, 0)) + new Double3(0, 9000, 0));
                Assert.Equal(0, first.Index);
                MiningFixtures.Field<HullStore>(server, "_hulls").Info(0).Wreck = true;
            });
            var hulls = rig.Hulls;
            Assert.Equal((9, 1), (rig.Design.BlockCount, rig.Slot));
            rig.Clients[0].Input.Submit(new PlayerControls { ToggleDampeners = true });
            rig.Step(20);
            Aim(hulls, rig.Field, 0, rig.Slot, 178, gap);
            var start = rig.Tick;
            var whole = rig.Design.BlockCount;

            if (early is { } off)
            {
                ref var flight = ref hulls.Flight(rig.Slot);
                var target = rig.State.Position + new Double3(0, 0, -350_000);
                rig.State.Jump = JumpPhase.Charge;
                rig.State.JumpTimer = flight.FtlEnergy;
                rig.State.JumpCalculation = flight.FtlCalculateSeconds - (struckAfter + off) * HullSim.Dt;
                rig.Info.Order = new HullOrder { Kind = OrderKind.Jump, Target = target };
            }

            for (var n = 0; n < 90; n++)
            {
                rig.Step();
                if (early is null)
                {
                    if (rig.Contacts == 0) continue;
                    if (hulls.Flight(rig.Slot).Ftl == FtlKind.None) struckAfter = (int)(rig.Tick - start);
                    else gap += 0.25f;
                    return;
                }

                Assert.True(rig.State.Jump != JumpPhase.Tunnel || hulls.Flight(rig.Slot).Ftl != FtlKind.None, $"server, {early}, tick {n}");
                Assert.True(rig.Near.State(0).Jump != JumpPhase.Tunnel || rig.Near.Flight(0).Ftl != FtlKind.None, $"client, {early}, tick {n}");
            }

            // A ship that kept its drive has gone: struck or not, it is in the tunnel, on both sides.
            var drive = hulls.Flight(rig.Slot).Ftl != FtlKind.None;
            if (drive) Assert.Equal((JumpPhase.Tunnel, JumpPhase.Tunnel), (rig.State.Jump, rig.Near.State(0).Jump));
            output.WriteLine($"charge over {early} ticks from the blow: {BlockSet.Count(hulls.Blocks(rig.Slot))} of {whole} parts, drive {drive}, {rig.State.Jump}, client {rig.Near.State(0).Jump}");
            if (drive) went++; else lost++;
            Assert.Equal(rig.State.Jump, rig.Near.State(0).Jump);
            Assert.Equal(hulls.Blocks(rig.Slot).ToArray(), rig.Near.Blocks(0).ToArray());
        }
    }

    /// <summary>
    /// A world saved between the two touches of one crash. The loaded world does the second as the world that was never
    /// saved does; one whose save had lost the ram would not, which is why it is kept.
    /// </summary>
    [Fact]
    public void AWorldSavedInTheMiddleOfARamPlaysOnBitForBit()
    {
        SaveRig Open(MemoryWorld from, Func<WorldSnapshot, WorldSnapshot>? edit = null) => new(from, Giants, edit);
        Dictionary<ulong, PartShipSaveTests.Print> Prints(SaveRig rig) =>
            Enumerable.Range(0, rig.Hulls.Slots).Where(rig.Hulls.IsAliveAt).ToDictionary(i => rig.Hulls.Info(i).Entity, i => PartShipSaveTests.Print.Of(rig, i));

        var folder = SaveRig.NewWorld(Giants);
        using var first = Open(folder);
        first.Join();
        var hulls = first.Hulls;
        var slot = PartShipSaveTests.Flown(first);
        first.Tick(5);
        hulls.State(slot).Position += new Double3(0, 20_000, 0);
        var rammer = Create(first.Server, 0, hulls.Info(slot).Design, hulls.State(slot).Position + new Double3(0, 500, 0)).Index;
        hulls.Info(rammer).Wreck = true;
        first.Field.ReadFigures(rammer);
        hulls.State(rammer).Energy = hulls.State(rammer).Shield = 0;
        Aim(hulls, first.Field, rammer, slot, 178, 60);
        var contacts = new List<long>();
        first.Field.ContactObserved = (_, _, tick) => contacts.Add(tick);
        for (var n = 0; n < 120 && contacts.Count == 0; n++) first.Tick();
        Assert.Single(contacts);
        Assert.True(RamTable.Any(hulls.Info(slot).Rams) && RamTable.Any(hulls.Info(rammer).Rams));
        first.Autosave(wait: false);
        first.WaitIdle();
        var saved = folder.Bytes!.ToArray();
        var flown = new Dictionary<long, Dictionary<ulong, PartShipSaveTests.Print>> { [first.WorldTick] = Prints(first) };
        for (var n = 0; n < 200; n++)
        {
            first.Tick();
            flown[first.WorldTick] = Prints(first);
        }

        output.WriteLine($"contacts at {string.Join(',', contacts)}");
        Assert.True(contacts.Count > 1, "one touch is no middle");

        // How many ticks after its load a world is the one that was never saved, to the bit.
        int Agrees(Func<WorldSnapshot, WorldSnapshot>? edit)
        {
            using var second = Open(new MemoryWorld { Bytes = saved.ToArray(), Generation = 1 }, edit);
            second.Join();
            for (var ticks = 0; ; ticks++)
            {
                if (!flown.TryGetValue(second.WorldTick, out var theirs)) return ticks;
                var ours = Prints(second);
                if (!theirs.Keys.Order().SequenceEqual(ours.Keys.Order()) || theirs.Any(p => p.Value != ours[p.Key])) return -ticks;
                second.Tick();
            }
        }

        Assert.True(Agrees(null) > 180, $"{Agrees(null)}");
        Assert.True(Agrees(world =>
        {
            for (var i = 0; i < world.HullCount; i++) world.Hulls[i].Rams = default;
            Array.Clear(world.RamShares);
            return world;
        }) <= 0);
    }

    [Theory]
    [InlineData("damage over the cap")]
    [InlineData("damage not a number")]
    [InlineData("shock over the cap")]
    [InlineData("too long")]
    [InlineData("too many breaks")]
    [InlineData("no partner")]
    [InlineData("a partner there never was")]
    [InlineData("one ship twice")]
    [InlineData("a share of a ram that is over")]
    [InlineData("a share of a lost part")]
    [InlineData("a ship that broke off another")]
    [InlineData("a wreck of a ship there never was")]
    [InlineData("a wreck of itself")]
    [InlineData("a wreck of a later ship")]
    [InlineData("a ship that a ram broke off")]
    [InlineData("a wreck broken off by a ship there never was")]
    [InlineData("a wreck broken off nothing")]
    public void SavedRamsThatNoWorldCouldHoldAreRefused(string what)
    {
        var folder = SaveRig.NewWorld(Giants);
        using (var rig = new SaveRig(folder, Giants))
        {
            rig.Join();
            var slot = PartShipSaveTests.Flown(rig);
            var other = Create(rig.Server, 0, rig.Hulls.Info(slot).Design, rig.Hulls.State(slot).Position + new Double3(0, 5000, 0)).Index;
            rig.Hulls.Info(other).Wreck = true;
            rig.Field.ReadFigures(other);
            rig.Hulls.State(other).Energy = rig.Hulls.State(other).Shield = 0;
            rig.Tick(5);
            foreach (var i in new[] { slot, other })
            {
                rig.Hulls.Info(i).Rams[1] = new RamRecord { Partner = 1, Damage = 100, Shock = 100, Ticks = 100, Breaks = 1 };
                rig.Hulls.BlockStates.RamShares(rig.Hulls.Info(i).BlockState)[3] = 0x5000;
            }

            rig.Hulls.Info(other).Family = 1;
            Assert.True(rig.Close().Clean);
        }

        using (new SaveRig(folder, Giants)) { }
        WorldSnapshot Spoil(WorldSnapshot world)
        {
            var wreck = Array.FindIndex(world.Hulls, 0, world.HullCount, h => h.Owner == 0);
            ref var hull = ref world.Hulls[what.StartsWith("a wreck") ? wreck : Array.FindIndex(world.Hulls, 0, world.HullCount, h => h.Owner != 0)];
            ref var ram = ref hull.Rams[1];
            switch (what)
            {
                case "damage over the cap": ram.Damage = 3001; break;
                case "damage not a number": ram.Damage = float.NaN; break;
                case "shock over the cap": ram.Shock = 6001; break;
                case "too long": ram.Ticks = (ushort)(Giants.Rules.RamSeconds * 60 + 1); break;
                case "too many breaks": ram.Breaks = 4; break;
                case "no partner": ram.Partner = 0; break;
                case "a partner there never was": ram.Partner = world.NextEntityId; break;
                case "one ship twice": hull.Rams[2] = ram; break;
                case "a share of a ram that is over": world.RamShares[hull.BlockStart + 3] |= 1; break;
                case "a share of a lost part":
                    var last = hull.Blocks - 1;
                    world.Losses[world.LossCount++] = last;
                    hull.LossStart = 0;
                    hull.LossCount++;
                    foreach (ref var after in world.Hulls.AsSpan(0, world.HullCount)) if (after.BlockStart > hull.BlockStart) after.LossStart++;
                    hull.HitTotal -= world.HitPoints[hull.BlockStart + last];
                    world.HitPoints[hull.BlockStart + last] = 0;
                    world.RamShares[hull.BlockStart + last] = 0x100;
                    break;
                case "a ship that broke off another": hull.Family = 1; break;
                case "a wreck of a ship there never was": hull.Family = world.NextEntityId; break;
                case "a wreck of itself": hull.Family = hull.Entity; break;
                case "a wreck of a later ship": hull.Family = hull.Entity + 1; world.NextEntityId += 5; break;
                case "a ship that a ram broke off": hull.BrokenBy = 1; break;
                case "a wreck broken off by a ship there never was": hull.BrokenBy = world.NextEntityId; break;
                case "a wreck broken off nothing": (hull.Family, hull.BrokenBy) = (0, 1); break;
                default: throw new InvalidOperationException(what);
            }

            return world;
        }

        var refusal = Assert.Throws<InvalidDataException>(() => new SaveRig(folder, Giants, Spoil));
        Assert.Contains("the rams it is in do not hold together", refusal.Message);
        Assert.False(folder.Leased);
    }

    [Fact]
    public void ASaveWithAPlaceForARamThatThereIsNotIsRefusedWhereverItIsCut()
    {
        var folder = SaveRig.NewWorld(Giants);
        using (var rig = new SaveRig(folder, Giants))
        {
            rig.Join();
            rig.Tick(5);
            Assert.True(rig.Close().Clean);
        }

        Assert.True(WorldSnapshotCodec.TryDecode(folder.Bytes, SaveLimits.Default, out var world, out var error), error);
        world.Hulls[0].Rams[0] = Some;
        world.RamShares[2] = 0xAB;
        var bytes = WorldSnapshotCodec.Encode(world);
        Assert.Equal(WorldSnapshotCodec.EncodedSize(world), bytes.Length);
        Assert.True(WorldSnapshotCodec.TryDecode(bytes, SaveLimits.Default, out var back, out error), error);
        Assert.Equal((Some.Partner, Some.Damage, Some.Shock, Some.Ticks, Some.Breaks, 0xABu),
            (back.Hulls[0].Rams[0].Partner, back.Hulls[0].Rams[0].Damage, back.Hulls[0].Rams[0].Shock, back.Hulls[0].Rams[0].Ticks, back.Hulls[0].Rams[0].Breaks, back.RamShares[2]));

        // The byte that says which places hold a ram is the one that differs in its lowest bit alone.
        world.Hulls[0].Rams[1] = Some with { Partner = 8 };
        world.Hulls[0].Rams[0] = default;
        var moved = WorldSnapshotCodec.Encode(world);
        var places = Enumerable.Range(0, bytes.Length).First(i => bytes[i] == 1 && moved[i] == 2);
        moved[places] |= 1 << RamTable.Places;
        Assert.False(WorldSnapshotCodec.TryDecode(moved, SaveLimits.Default, out _, out error));
        Assert.Equal("a hull's rams are malformed", error);
        for (var length = bytes.Length - 1; length > 0; length -= 97)
            Assert.False(WorldSnapshotCodec.TryDecode(bytes.AsSpan(0, length), SaveLimits.Default, out _, out _));
    }

    /// <summary>
    /// Another player's ship rams yours with full holds. What it carries is not sent, so the client works the blow out
    /// for the dry ship and may break other joints. The server's word replaces all of it within a few snapshots.
    /// </summary>
    [Fact]
    public void ALoadedRammerIsPredictedDryAndTheServersOutcomeReplacesIt()
    {
        // Seven bins: a few tonnes dry and many times that full.
        var content = TestShips.StartingAs(TestShips.ChainJson(PartShipRig.Shipped, "fuselage", "oreBin", "oreBin", "oreBin", "oreBin", "oreBin", "oreBin", "oreBin"), "Barge");
        var (otherParts, otherMotion) = (0, 0);
        foreach (var part in new[] { 0, 4, 6 })
            foreach (var speed in new[] { 30f, 45f, 60f, 90f })
            {
                using var rig = new PartShipRig(clients: 2, configure: PartShipRig.OpenSpace, content: content);
                rig.Clients[0].Input.Submit(new PlayerControls { ToggleDampeners = true });
                rig.Step(20);
                var hulls = rig.Hulls;
                var other = hulls.Info((int)(rig.View(1).Id & 0xFFFF)).Owner;
                Assert.NotEqual(rig.Info.Owner, other);
                var rammer = Create(rig.Server, other, (byte)rig.Server.Content.StarterDesign, rig.State.Position + new Double3(0, 500, 0)).Index;
                var ram = rig.Field.Designs[hulls.Info(rammer).Design];
                Assert.Equal(7, ram.Bins.Length);
                var bins = new OreBin[ram.Bins.Length];
                for (var i = 0; i < bins.Length; i++) bins[i] = new OreBin { Resource = 0, Kg = ram.Bins[i].Capacity, Grade = 0.5f };
                var dry = hulls.Flight(rammer).Mass;
                Assert.True(hulls.BlockStates.TrySetOre(hulls.Info(rammer).BlockState, bins, content.Galaxy.Resources.Length));
                rig.Field.Refit(rammer);
                var full = hulls.Flight(rammer).Mass;
                (rig.State.Shield, rig.State.ShieldOffline, rig.State.ShieldCooldown) = (0, true, 8);
                Aim(hulls, rig.Field, rammer, rig.Slot, speed, 60, part);

                var predicted = new Dictionary<long, (ulong Parts, Vector3 Velocity)>();
                var (touched, wrong, contacts) = (-1L, -1L, 0);
                var parts = false;
                for (var n = 0; n < 900 && (touched < 0 || rig.Tick - touched < 90); n++)
                {
                    rig.Step();
                    if (rig.Contacts > contacts) touched = rig.Tick - 1;
                    contacts = rig.Contacts;
                    if (predicted.TryGetValue(rig.Tick - 1, out var was))
                    {
                        parts |= was.Parts != hulls.Blocks(rig.Slot)[0];
                        if (was.Parts != hulls.Blocks(rig.Slot)[0] || (was.Velocity - rig.State.Velocity).Length() > 0.01f) wrong = rig.Tick - 1;
                    }

                    predicted[rig.PredictedTick] = (rig.Near.Blocks(0)[0], rig.Near.State(0).Velocity);
                }

                output.WriteLine($"{dry:0} t dry, {full:0} t full, part {part} at {speed} m/s: {contacts} contacts, the last at {touched}; wrong {(parts ? "parts" : wrong > 0 ? "motion" : "in nothing")} to {wrong}; {BlockSet.Count(hulls.Blocks(rig.Slot))} parts, {hulls.Count} hulls");
                Assert.True(touched > 0);
                if (parts) otherParts++; else if (wrong > 0) otherMotion++;

                // From ten ticks after the last touch the client has flown the server's ship.
                Assert.True(wrong - touched <= 10, $"part {part}, {speed} m/s: still wrong at {wrong}, touched at {touched}");

                // Nothing of the wrong guess is left: the server's parts, hit points and hulls, and nothing to correct.
                Assert.Equal(hulls.Blocks(rig.Slot).ToArray(), rig.View().Blocks.ToArray());
                Assert.Equal(hulls.Blocks(rig.Slot).ToArray(), rig.Near.Blocks(0).ToArray());
                Assert.Equal(hulls.BlockHp(rig.Slot).ToArray(), rig.Near.BlockHp(0).ToArray());
                var alive = Enumerable.Range(0, hulls.Slots).Where(hulls.IsAliveAt).Select(i => hulls.HandleAt(i).Packed).Order().ToArray();
                var snap = rig.Snap();
                Assert.Equal(alive, Enumerable.Range(0, snap.HullCount).Select(i => snap.Hulls[i].Id).Order());
                foreach (var id in alive) Assert.Equal(hulls.Blocks((int)(id & 0xFFFF)).ToArray(), rig.Seen(id)!.Value.Blocks.ToArray());
                rig.Reset();
                contacts = rig.Contacts;
                rig.Step(60);
                if (rig.Contacts == contacts) rig.AssertNeverCorrected($"part {part}, {speed} m/s, after the crash");
            }

        output.WriteLine($"other parts in {otherParts} crashes, other motion alone in {otherMotion}");
        Assert.True(otherParts > 0, "the load changed no break, so this shows nothing");
    }
}
