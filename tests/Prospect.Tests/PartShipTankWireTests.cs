using System.Numerics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Prospect.Engine.Net;
using Prospect.Game.Client;
using Prospect.Game.Protocol;
using Prospect.Game.Server;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// The tanks of other ships of parts at the end of a snapshot (<see cref="SnapshotTanks"/>, protocol 82): what an
/// entry may hold, that tanks never cost a hull its record, and that every ship's are told, in turn where a snapshot
/// has no room for all of them.
/// </summary>
public sealed class PartShipTankWireTests(ITestOutputHelper output)
{
    private static readonly GameContent Skiffs = PartShipRig.Shipped.WithPartShip();

    [Fact]
    public void AShipsTanksAreWrittenAndReadBackToTheLastBit()
    {
        var levels = new double[SnapshotTanks.MaxTanks];
        for (var i = 0; i < levels.Length; i++) levels[i] = i == 3 ? 0 : 1234.5678901234567 / (i + 1) + Math.BitIncrement(i * 0.1);
        var bytes = new byte[SnapshotTanks.EntrySize(levels.Length)];
        var writer = new NetWriter(bytes);
        SnapshotTanks.Write(ref writer, 254, levels);
        Assert.Equal(bytes.Length, writer.Length);
        Assert.Equal(2 + 127 * 8, bytes.Length);

        var reader = new NetReader(bytes);
        Span<double> told = stackalloc double[SnapshotTanks.MaxTanks];
        Assert.True(SnapshotTanks.TryRead(ref reader, 255, out var record, told, out var tanks));
        Assert.Equal(254, record);
        Assert.Equal(levels.Length, tanks);
        Assert.Equal(0, reader.Remaining);
        for (var i = 0; i < tanks; i++)
            Assert.Equal(BitConverter.DoubleToInt64Bits(levels[i]), BitConverter.DoubleToInt64Bits(told[i]));
    }

    [Fact]
    public void AnEntryThatNamesNoRecordHasNoTankOrHoldsNoWeightIsRefused()
    {
        Span<double> told = stackalloc double[SnapshotTanks.MaxTanks];
        byte[] Entry(byte record, byte count, params double[] levels)
        {
            var bytes = new byte[2 + levels.Length * 8];
            var writer = new NetWriter(bytes);
            writer.WriteByte(record);
            writer.WriteByte(count);
            foreach (var level in levels) writer.WriteDouble(level);
            return bytes;
        }

        bool Read(byte[] bytes, int records, Span<double> into)
        {
            var reader = new NetReader(bytes);
            return SnapshotTanks.TryRead(ref reader, records, out _, into, out _);
        }

        Assert.True(Read(Entry(2, 2, 10, 0), 3, told));

        // The record it names is not among the snapshot's.
        Assert.False(Read(Entry(3, 2, 10, 0), 3, told));

        // No tank, and more tanks than a ship of parts may have: the count is refused before a figure is read.
        Assert.False(Read(Entry(0, 0), 3, told));
        Assert.False(Read(Entry(0, 128, new double[128]), 3, told));
        Assert.False(Read(Entry(0, 255, new double[255]), 3, told));

        // A figure that is no weight.
        Assert.False(Read(Entry(0, 2, 10, double.NaN), 3, told));
        Assert.False(Read(Entry(0, 2, double.PositiveInfinity, 1), 3, told));
        Assert.False(Read(Entry(0, 2, 10, -1e-9), 3, told));

        // Cut short anywhere, it is refused and nothing is thrown.
        var whole = Entry(1, 3, 5, 6, 7);
        for (var length = 0; length < whole.Length; length++)
            Assert.False(Read(whole[..length], 3, told));
    }

    [Fact]
    public void AWorldFullOfPartShipsSendsEveryHullInOneSnapshotAndTellsEveryShipsTanksInIt()
    {
        // The budget itself: 255 records with no health beside the largest header, which is what every hull may
        // take at least. Tanks ride in what the records leave, so they are not in this sum and cannot break it.
        Assert.Equal(252, HullRecord.BareSize);
        Assert.Equal(1183, SnapshotHeader.MaxWireSize);
        Assert.True(SnapshotHeader.MaxWireSize + byte.MaxValue * HullRecord.BareSize <= 65536);

        using var world = new TankWorld(Skiffs, ships: 254, output);
        Assert.Equal(255, world.Alive);
        world.Run(ticks: 48);

        Assert.True(world.Remote >= 14);
        Assert.Equal(world.Remote, world.Full);
        Assert.Equal(0, world.Short);
        Assert.Equal(1, world.LongestWait);
        Assert.InRange(world.Largest, 1, 65536);
        output.WriteLine($"TANKS full world: 255 hulls, {world.Remote} snapshots of all of them, largest {world.Largest} bytes of 65,536, " +
            $"{world.TanksOfDesign} tank(s) a ship, {SnapshotTanks.CountSize + 254 * SnapshotTanks.EntrySize(world.TanksOfDesign)} bytes of tanks");
    }

    [Fact]
    public void WhereASnapshotHasNoRoomForEveryShipsTanksTheyAreToldInTurnAndNoHullIsLeftOut()
    {
        using var files = new ContentCopy();
        files.Replace("rules/exploration.json", "5000", "20000");
        files.Write("parts/skiff.json", ManyTanks(40));
        using var world = new TankWorld(files.Load().WithPartShip(), ships: 200, output);
        Assert.Equal(40, world.TanksOfDesign);
        world.Run(ticks: 90);

        // Every snapshot of the remote hulls held all of them, in one piece, though no such snapshot had room for
        // every ship's tanks.
        Assert.True(world.Remote >= 28);
        Assert.Equal(world.Remote, world.Full);
        Assert.Equal(world.Remote, world.Short);
        Assert.InRange(world.Largest, 60000, 65536);

        // The turn goes round: a ship waits no longer than the snapshots it takes to tell of all at the fewest a
        // snapshot told of.
        var round = (200 + world.Fewest - 1) / world.Fewest;
        Assert.InRange(world.Fewest, 40, 199);
        Assert.InRange(world.LongestWait, 2, round);
        output.WriteLine($"TANKS short room: 201 hulls, {world.Remote} snapshots, {world.Fewest} to {world.Most} ships' tanks told in one, " +
            $"a ship waited {world.LongestWait} snapshot(s) at most (a round is {round}), largest {world.Largest} bytes");
    }

    [Fact]
    public void ASnapshotSentInSeveralPiecesStillTellsOfEveryShipInTurn()
    {
        using var files = new ContentCopy();
        files.Replace("rules/exploration.json", "5000", "20000");
        files.Write("parts/skiff.json", ManyTanks(40));
        var content = files.Load();

        // Thirty ships of 910 damaged blocks: 5.7 KiB a record, so the hulls go out in three pieces a round, the
        // first two full to within one such record.
        var boxes = new DesignBox[HullRecord.MaxHealth];
        for (var i = 0; i < boxes.Length; i++)
            boxes[i] = new DesignBox(new GridSize(i % 35 * 2, i / 35 * 2, 0), new GridSize(2, 2, 2), content.Blocks.Get(i == 0 ? "core" : i == 1 ? "sensor" : "hull"));
        content.Designs[content.PodDesign] = HullDesign.Of(new BoxDesign("Health snapshot fixture", 1, boxes, content.Blocks.Limits, "snapshot"), content.Rules);
        using var world = new TankWorld(content.WithPartShip(), ships: 90, output, damaged: 30);
        world.Run(ticks: 150);

        Assert.True(world.Pieces > world.Remote * 2, $"{world.Pieces} snapshots in {world.Remote} rounds");
        Assert.True(world.Short > 0);
        Assert.InRange(world.LongestRecordWait, 1, 12);

        // A ship in a piece with no room waits for the turn to come to it; none waits for ever.
        Assert.InRange(world.LongestWait, 2, 30);
        output.WriteLine($"TANKS in pieces: 121 hulls, {world.Remote} rounds in {world.Pieces} snapshots, {world.Short} with tanks left out, " +
            $"a ship's tanks waited {world.LongestWait} round(s) at most, its record {world.LongestRecordWait} tick(s)");
    }

    [Fact]
    public void ShipsOfMixedSizesAreToldInTurnAndNoBatchIsToldAgainBeforeTheRest()
    {
        // One snapshot of every hull with under a kilobyte left after its records: room for some fifty ships of two
        // tanks (18 bytes an entry) and for none of 127 tanks (1,018 bytes), one ship in three. A large ship is
        // passed over wherever it comes; the small ones are told round in turn, and a batch of them told in one
        // snapshot is not told again in the next while the small ships after it wait.
        using var smallFiles = new ContentCopy();
        smallFiles.Replace("rules/exploration.json", "5000", "20000");
        smallFiles.Write("parts/skiff.json", ManyTanks(2));
        using var largeFiles = new ContentCopy();
        LargeTanks(largeFiles);
        var smallBytes = smallFiles.Load().PartShipBytes();

        // The large ship's content allows its parts; the small ship is read under it and goes in last.
        var large = DamagedPods(largeFiles.Load(), blocks: 26).WithPartShip();
        var content = large.WithDesign(DesignBytes.Decode(smallBytes, SHA256.HashData(smallBytes), large, parts: true));
        using var world = new TankWorld(content, ships: 100, output, damaged: 150, mixed: 3);
        Assert.Equal(2, world.TanksOfDesign);
        world.Run(ticks: 240);
        var round = (66 + world.Fewest - 1) / world.Fewest;
        output.WriteLine($"TANKS mixed sizes: {world.Remote} snapshots ({world.Short} short, largest {world.Largest} bytes), {world.Fewest} to {world.Most} ships told in one, " +
            $"{world.Untold} ships never told ({world.PassedOver} times passed over), each ship told {world.FewestTellings} to {world.MostTellings} times, " +
            $"longest gap {world.LongestGap} (a round is {round}), told again first {world.ToldTwiceFirst}");

        Assert.True(world.Remote >= 70);
        Assert.Equal(world.Remote, world.Full);
        Assert.Equal(world.Remote, world.Short);
        Assert.InRange(world.Largest, 64000, 65536);
        Assert.Equal(34, world.Untold);
        Assert.True(world.PassedOver > 0);
        Assert.Equal(0, world.ToldTwiceFirst);
        Assert.InRange(world.LongestGap, 2, round + 1);
    }

    [Fact]
    public void APieceWithNoRoomForAnyShipsTanksHandsTheTurnOnAndTheShipsOfTheNextAreAllTold()
    {
        // Ships of a hundred tanks, 802 bytes an entry, between damaged block ships whose records take 702 bytes: a
        // piece is cut where the next record does not fit, so the first piece of a round never has room for an
        // entry. Its ships are passed over at once, and the turn goes on round the ships of the last piece: the
        // last of them is told as often as the first.
        using var files = new ContentCopy();
        LargeTanks(files);
        using var world = new TankWorld(DamagedPods(files.Load(), blocks: 90).WithPartShip(), ships: 130, output, damaged: 124);
        Assert.Equal(1018, SnapshotTanks.EntrySize(world.TanksOfDesign));
        world.Run(ticks: 600);
        output.WriteLine($"TANKS no room in a piece: {world.Remote} rounds in {world.Pieces} snapshots, {world.Untold} ships never told " +
            $"({world.PassedOver} times passed over), each ship told {world.FewestTellings} to {world.MostTellings} times, longest gap {world.LongestGap} snapshots, " +
            $"told again first {world.ToldTwiceFirst}");

        Assert.True(world.Pieces >= world.Remote * 2, $"{world.Pieces} snapshots in {world.Remote} rounds");
        Assert.True(world.Untold > 0, "the ships in the first piece are never told");
        Assert.True(world.PassedOver > 0);
        Assert.Equal(0, world.ToldTwiceFirst);
        Assert.True(world.FewestTellings * 3 >= world.MostTellings * 2, $"every ship told is told about as often as another: {world.FewestTellings} to {world.MostTellings} times");
        Assert.InRange(world.LongestGap, 2, 12);
    }

    [Fact]
    public void ASnapshotOfAWorldWithNoOtherPartShipEndsOnItsLastRecordAsItAlwaysDid()
    {
        using var world = new TankWorld(Skiffs, ships: 0, output, blocks: 6);
        world.Run(ticks: 30);
        Assert.True(world.Remote >= 8);
        Assert.Equal(0, world.Sections);
    }

    [Fact]
    public void AClientKeepsASnapshotsHullsWhenItsTanksAreNotToBeTrusted()
    {
        using var world = new TankWorld(Skiffs, ships: 3, output);
        world.Run(ticks: 12);
        var good = world.LastRemote;
        Assert.NotNull(good);

        // The section is the snapshot's last bytes: a count and, for each of three ships, two bytes and its tanks.
        var section = SnapshotTanks.CountSize + 3 * SnapshotTanks.EntrySize(world.TanksOfDesign);
        var from = good.Length - section;
        Assert.Equal(3, good[from]);

        void Take(byte[] payload, int hulls)
        {
            using var client = new ClientWorld(world.Content);
            client.SetPlayer(1);
            client.SetOwnHull(world.Own);
            var reader = new NetReader(payload.AsSpan(1));
            Assert.True(SnapshotHeader.TryRead(ref reader, out var header));
            reader = new NetReader(payload.AsSpan(1));
            client.OnSnapshot(ref reader, header.ServerTick);
            var views = new HullView[64];
            var words = new ulong[64 * BlockSet.WordCount(64)];
            Assert.Equal(hulls, client.BuildViews(views, ref words, new float[TankFuel.MaxTanks], header.ServerTick, header.ServerTick, out _));
        }

        Take(good, 4);

        // A record it names that the snapshot does not hold, a count of ships that are not there, a tank count no
        // ship has, a weight that is none, and a section cut short: the hulls are kept every time.
        byte[] With(Action<byte[]> change)
        {
            var copy = (byte[])good.Clone();
            change(copy);
            return copy;
        }

        Take(With(bytes => bytes[from + 1] = 200), 4);
        Take(With(bytes => bytes[from] = 250), 4);
        Take(With(bytes => bytes[from + 2] = 0), 4);
        Take(With(bytes => bytes[from + 2] = 126), 4);
        Take(With(bytes => BitConverter.TryWriteBytes(bytes.AsSpan(from + 3), double.NaN)), 4);
        Take(With(bytes => BitConverter.TryWriteBytes(bytes.AsSpan(from + 3), -5.0)), 4);
        for (var cut = 1; cut < section; cut += 3)
            Take(good[..^cut], 4);
    }

    [Fact]
    public void AClientTakesNoEntryAfterTheFirstItCannotRead()
    {
        using var world = new TankWorld(Skiffs, ships: 3, output);
        world.Run(ticks: 12);
        var good = world.LastRemote!;
        var tanks = world.TanksOfDesign;
        var from = good.Length - SnapshotTanks.CountSize - 3 * SnapshotTanks.EntrySize(tanks);
        Assert.Equal(3, good[from]);
        var full = world.Content.Designs[^1].Drives!.Tanks.Sum(tank => tank.Capacity);

        // Read as sent, every ship is told what its tanks hold, less than they can.
        using (var client = Taken(world, good))
        {
            var told = Kept(client);
            Assert.Equal(3, told.Count);
            Assert.All(told.Values, ship => Assert.True(ship.Kilograms < full - 1));
        }

        // The first entry's last tank holds no number. The reader then stands where the second entry starts, and
        // the two entries after it read well; the client takes neither, and keeps every ship as never told: full.
        var spoiled = (byte[])good.Clone();
        BitConverter.TryWriteBytes(spoiled.AsSpan(from + SnapshotTanks.CountSize + 2 + 8 * (tanks - 1)), double.NaN);
        using (var client = Taken(world, spoiled))
        {
            var kept = Kept(client);
            Assert.Equal(3, kept.Count);
            Assert.All(kept.Values, ship => Assert.Equal(full, ship.Kilograms, 6));
        }
    }

    [Fact]
    public void AShipWithNoOwnerIsKeptAsAWreckWhenItsTanksAreTold()
    {
        // The client keeps a hull's figures with the blocks and tanks it has; told new tanks, it works them out again,
        // and those of a hull with no owner are a wreck's, as when its record was kept.
        using var world = new TankWorld(Skiffs, ships: 3, output);
        var abandoned = world.Abandon(1);
        world.Run(ticks: 12);
        using var client = Taken(world, world.LastRemote!);
        var full = world.Content.Designs[^1].Drives!.Tanks.Sum(tank => tank.Capacity);
        var kept = Kept(client);
        Assert.Equal(3, kept.Count);
        foreach (var (id, ship) in kept)
        {
            Assert.True(ship.Kilograms < full - 1, "every ship's tanks were told");
            Assert.Equal(id == abandoned, ship.Wreck);
        }
    }

    /// <summary>A new client of the world's first player that has taken one snapshot.</summary>
    private static ClientWorld Taken(TankWorld world, byte[] payload)
    {
        var client = new ClientWorld(world.Content);
        client.SetPlayer(1);
        client.SetOwnHull(world.Own);
        var reader = new NetReader(payload.AsSpan(1));
        Assert.True(SnapshotHeader.TryRead(ref reader, out var header));
        reader = new NetReader(payload.AsSpan(1));
        client.OnSnapshot(ref reader, header.ServerTick);
        return client;
    }

    /// <summary>What a client keeps of each other ship of parts: the kilograms in its tanks, and whether its figures are a wreck's.</summary>
    private static Dictionary<uint, (double Kilograms, bool Wreck)> Kept(ClientWorld client)
    {
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var blocks = (BlockStateStore)typeof(ClientWorld).GetField("_blocks", Hidden)!.GetValue(client)!;
        var content = (GameContent)typeof(ClientWorld).GetField("_content", Hidden)!.GetValue(client)!;
        var kept = new Dictionary<uint, (double, bool)>();
        foreach (var remote in (Array)typeof(ClientWorld).GetField("_remotes", Hidden)!.GetValue(client)!)
        {
            var type = remote!.GetType();
            if (!(bool)type.GetField("Used")!.GetValue(remote)! || content.Designs[(byte)type.GetField("Design")!.GetValue(remote)!].Parts is null)
                continue;
            var kilograms = 0d;
            foreach (var tank in blocks.Tanks((BlockStateHandle)type.GetField("Blocks")!.GetValue(remote)!))
                kilograms += tank;
            kept[(uint)type.GetField("Id")!.GetValue(remote)!] = (kilograms, ((FlightParams)type.GetField("Flight")!.GetValue(remote)!).Wreck);
        }

        return kept;
    }

    [Fact]
    public void TellingOfTanksTakesNoMemoryOnTheServer()
    {
        using var world = new TankWorld(Skiffs, ships: 60, output, observe: false);
        world.Rig.Tick(120);
        var probe = new AllocationProbe();
        for (var n = 0; n < 120; n++)
            while (probe.Measuring()) world.Rig.Tick();
        Assert.Equal(0, probe.Bytes);
    }

    /// <summary>
    /// Content whose example part ship has as many tanks as a snapshot's entry carries: an entry of 1,018 bytes, larger
    /// than the records of the damaged block ships these tests set beside it.
    /// </summary>
    private static void LargeTanks(ContentCopy files)
    {
        files.Replace("rules/exploration.json", "5000", "20000");
        files.Replace("parts/industrial.json", "\"maxParts\": 128", "\"maxParts\": 160");
        files.Replace("parts/industrial.json", "\"maxDepth\": 32", "\"maxDepth\": 96");
        files.Replace("parts/industrial.json", "\"maxExtentMm\": 100000", "\"maxExtentMm\": 800000");
        files.Write("parts/skiff.json", ManyTanks(SnapshotTanks.MaxTanks));
    }

    /// <summary>
    /// The content with a pod of <paramref name="blocks"/> blocks in place of the shipped one, which <see cref="TankWorld"/>
    /// damages: a record of 6 bytes a block more than a bare one. The record sizes set where a snapshot is cut.
    /// </summary>
    private static GameContent DamagedPods(GameContent content, int blocks)
    {
        var boxes = new DesignBox[blocks];
        for (var i = 0; i < boxes.Length; i++)
            boxes[i] = new DesignBox(new GridSize(i % 35 * 2, i / 35 * 2, 0), new GridSize(2, 2, 2), content.Blocks.Get(i == 0 ? "core" : i == 1 ? "sensor" : "hull"));
        content.Designs[content.PodDesign] = HullDesign.Of(new BoxDesign("Health snapshot fixture", 1, boxes, content.Blocks.Limits, "snapshot"), content.Rules);
        return content;
    }

    /// <summary>
    /// A ship of parts with two chains of small tanks behind a truss at the end of the Skiff's bays: an entry of
    /// 2 + 8 bytes a tank, so a few hundred such ships do not fit one snapshot beside their records.
    /// </summary>
    private static string ManyTanks(int tanks)
    {
        var text = new StringBuilder();
        text.Append("""
            {
              "version": 1,
              "parts": [
                { "type": "cockpit", "size": "S" },
                { "type": "fuselage", "size": "S", "steps": 2, "parent": 0, "join": { "on": "tail", "using": "nose" } },
                { "type": "thruster", "size": "S", "parent": 1, "join": { "on": "portFore", "using": "base" } },
                { "type": "thruster", "size": "S", "parent": 1, "join": { "on": "starboardFore", "using": "base" } },
                { "type": "adapter", "size": "S", "parent": 1, "join": { "on": "tail", "using": "nose" } },
                { "type": "serviceBay", "size": "M", "parent": 4, "join": { "on": "tail", "using": "nose" } },
                { "type": "reactor", "size": "M", "parent": 5, "join": { "on": "M1" } },
                { "type": "thruster", "size": "M", "parent": 5, "join": { "on": "port", "using": "base" } },
                { "type": "thruster", "size": "M", "parent": 5, "join": { "on": "starboard", "using": "base" } },
                { "type": "serviceBay", "size": "M", "parent": 5, "join": { "on": "tail", "using": "nose" } },
                { "type": "gyro", "size": "M", "parent": 9, "join": { "on": "M1" } },
                { "type": "thruster", "size": "M", "parent": 9, "join": { "on": "port", "using": "base" } },
                { "type": "thruster", "size": "M", "parent": 9, "join": { "on": "starboard", "using": "base" } },
                { "type": "serviceBay", "size": "M", "parent": 9, "join": { "on": "tail", "using": "nose" } },
                { "type": "battery", "size": "S", "parent": 13, "join": { "on": "S1" } },
                { "type": "battery", "size": "S", "parent": 13, "join": { "on": "S2" } },
                { "type": "thruster", "size": "M", "parent": 13, "join": { "on": "port", "using": "base" } },
                { "type": "thruster", "size": "M", "parent": 13, "join": { "on": "starboard", "using": "base" } },
                { "type": "truss", "size": "M", "steps": 1, "parent": 13, "join": { "on": "tail", "using": "nose" } }
            """);

        // Two chains, one behind each small face of the truss, each written whole: a part follows its parent's
        // other children's whole branches, as a design file must have it. The truss's large face stays bare: an
        // engine there would lie inside the first tank of each chain, which no design is admitted with, and the
        // thrusters burn the same fuel.
        var index = 19;
        for (var chain = 0; chain < 2; chain++)
        {
            var parent = 18;
            for (var i = chain; i < tanks; i += 2)
            {
                var on = parent != 18 ? "tail" : chain == 0 ? "tailPort" : "tailStarboard";
                text.Append($$""",{ "type": "tank", "size": "S", "steps": 2, "parent": {{parent}}, "join": { "on": "{{on}}", "using": "nose" } }""");
                parent = index++;
            }
        }

        text.Append("]}");
        return text.ToString();
    }

    /// <summary>
    /// A server by hand with one player in the shipped ship and other owners' ships of parts round it, each with
    /// tanks part empty and a push so it burns: every snapshot the player is sent is read as a client reads it,
    /// and each tank it tells of is held against the server's own at that tick.
    /// </summary>
    private sealed class TankWorld : IDisposable
    {
        private readonly HullStore _hulls;
        private readonly long[] _told = new long[byte.MaxValue + 1];
        private readonly long[] _seen = new long[byte.MaxValue + 1];
        private readonly bool[] _part = new bool[byte.MaxValue + 1];
        private readonly int _ships;
        private readonly int _others;
        private long _round;
        private int _recordsThisRound;

        internal readonly ScriptedServer Rig;
        internal readonly GameContent Content;
        internal readonly uint Own;
        internal readonly int TanksOfDesign;

        /// <summary>
        /// Rounds in which every remote hull had its record, the snapshots they took, those of them that held every
        /// hull, those that left a ship's tanks out, and those with a tank section.
        /// </summary>
        internal int Remote, Pieces, Full, Short, Sections;

        /// <summary>The fewest and the most ships one snapshot of every hull told of, and the largest snapshot in bytes.</summary>
        internal int Fewest = int.MaxValue, Most, Largest;

        /// <summary>The most rounds a ship's tanks went untold, and the most ticks a hull's record did.</summary>
        internal long LongestWait, LongestRecordWait;

        /// <summary>The newest snapshot of every hull, as it was sent.</summary>
        internal byte[]? LastRemote;

        /// <summary>For each slot, the snapshots of the remote hulls (counted by <see cref="Pieces"/>) that told its tanks.</summary>
        private readonly List<int>[] _history = Enumerable.Range(0, byte.MaxValue + 1).Select(_ => new List<int>()).ToArray();

        /// <summary>How many times each ship's tanks were told, the fewest and the most, over the ships told at all.</summary>
        internal int FewestTellings => Told.Min(slot => _history[slot].Count);

        /// <inheritdoc cref="FewestTellings" />
        internal int MostTellings => Told.Max(slot => _history[slot].Count);

        /// <summary>The ships of parts whose tanks were told at least once.</summary>
        internal IEnumerable<int> Told => Enumerable.Range(0, _part.Length).Where(slot => _part[slot] && _history[slot].Count > 0);

        /// <summary>How often the server passed over a ship whose tanks did not fit the room its snapshot left.</summary>
        internal long PassedOver => Rig.Server.TanksPassedOver;

        /// <summary>The ships of parts never told.</summary>
        internal int Untold => Enumerable.Range(0, _part.Length).Count(slot => _part[slot] && _history[slot].Count == 0);

        /// <summary>
        /// How often a ship was told again before another ship that is told at all had been told once since: the turn
        /// goes round every ship before it comes back, so none. Each case is a pair of tellings of one ship with a ship
        /// between them that none told.
        /// </summary>
        internal int ToldTwiceFirst
        {
            get
            {
                var told = Told.ToArray();
                var cases = 0;
                foreach (var slot in told)
                {
                    var mine = _history[slot];
                    for (var k = 1; k < mine.Count; k++)
                    {
                        var (from, to) = (mine[k - 1], mine[k]);
                        foreach (var other in told)
                            if (other != slot && !_history[other].Any(at => at >= from && at <= to)) cases++;
                    }
                }

                return cases;
            }
        }

        /// <summary>The most snapshots of the remote hulls between two tellings of one ship, or before its first.</summary>
        internal int LongestGap => Told.Max(slot =>
        {
            var mine = _history[slot];
            var gap = mine[0] + 1;
            for (var k = 1; k < mine.Count; k++) gap = Math.Max(gap, mine[k] - mine[k - 1]);
            return gap;
        });

        internal TankWorld(GameContent content, int ships, ITestOutputHelper output, int damaged = 0, int blocks = 0, bool observe = true, int mixed = 0)
        {
            Content = content;
            _ships = ships;
            _others = ships + damaged + blocks;
            Rig = new ScriptedServer(content, maxPlayers: 1, firstShip: FirstShipChoice.Pod);
            var peer = Rig.Join(1);
            _hulls = (HullStore)typeof(ServerHost).GetField("_hulls", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Rig.Server)!;
            for (var i = 1; i < _hulls.Slots; i++)
            {
                if (_hulls.IsAliveAt(i)) _hulls.Destroy(_hulls.HandleAt(i));
            }

            var origin = new Double3(1e9, 1e9, 1e9);
            _hulls.State(0).Position = origin;
            Own = _hulls.HandleAt(0).Packed;
            var partDesign = (byte)(Content.Designs.Length - 1);
            Assert.NotNull(Content.Designs[partDesign].Parts);
            TanksOfDesign = Content.Designs[partDesign].Tanks.Length;

            // With `mixed`, every `mixed`th ship is of the design before the last, another ship of parts.
            var otherDesign = (byte)(Content.Designs.Length - 2);
            if (mixed > 0) Assert.NotNull(Content.Designs[otherDesign].Parts);
            var pod = Content.Designs[Content.PodDesign];

            // Part ships and block ships take turns in the slots, so a piece of a snapshot holds some of each.
            var made = 0;
            var partsLeft = ships;
            var blocksLeft = damaged + blocks;
            while (partsLeft + blocksLeft > 0)
            {
                var isPart = partsLeft > 0 && (blocksLeft == 0 || made % (1 + ships / Math.Max(1, damaged + blocks)) != 0);
                var cell = ++made;
                var position = origin + new Vector3(cell % 7 - 3, cell / 7 % 7 - 3, cell / 49 + 1) * 500f;
                var number = mixed > 0 && (ships - partsLeft) % mixed == 0 ? otherDesign : partDesign;
                var design = Content.Designs[number];
                var handle = _hulls.Create((uint)(100 + made), isPart ? number : (byte)Content.PodDesign, isPart ? design : pod, position);
                ref var info = ref _hulls.Info(handle.Index);
                _part[handle.Index] = isPart;
                if (isPart)
                {
                    partsLeft--;

                    // Each tank at a level of its own, and a drift for the computer to brake: the levels change
                    // every tick, so a tank told a tick late is caught.
                    var levels = _hulls.BlockStates.TankLevels(info.BlockState);
                    for (var t = 0; t < levels.Length; t++)
                        levels[t] = design.Drives!.Tanks[t].Capacity * (t + 2.0 + made % 5) / (levels.Length + 9.3);
                    _hulls.State(handle.Index).Fuel = TankFuel.Total(levels, design.Tanks);
                    _hulls.State(handle.Index).Velocity = new Vector3(3 + made % 4, -2, 5);
                }
                else
                {
                    blocksLeft--;
                    if (damaged > 0)
                    {
                        for (var b = 0; b < pod.BlockCount; b++) _hulls.BlockStates.SetHitPoints(info.BlockState, b, pod.IntactHitPoints[b] * .5f);
                        _hulls.State(handle.Index).Hull = (float)_hulls.BlockStates.HitTotal(info.BlockState);
                    }
                }
            }

            Array.Fill(_told, -1);
            Array.Fill(_seen, -1);
            if (!observe) return;
            Rig.Net.ObserveSnapshot = (int recipient, ReadOnlySpan<byte> payload) =>
            {
                Assert.Equal(peer, recipient);
                Assert.InRange(payload.Length, 1, 65536);
                Read(payload);
            };
        }

        /// <summary>Leaves the server's ship of parts that was made <paramref name="nth"/> (from zero) with no owner, a wreck, and returns its number.</summary>
        internal uint Abandon(int nth)
        {
            for (var i = 0; i < _part.Length; i++)
            {
                if (!_part[i] || nth-- > 0) continue;
                _hulls.Info(i).Owner = 0;
                _hulls.Info(i).Wreck = true;
                return _hulls.HandleAt(i).Packed;
            }

            throw new InvalidOperationException("no such ship");
        }

        /// <summary>Hulls alive on the server.</summary>
        internal int Alive
        {
            get
            {
                var alive = 0;
                for (var i = 0; i < _hulls.Slots; i++) alive += _hulls.IsAliveAt(i) ? 1 : 0;
                return alive;
            }
        }

        internal void Run(int ticks)
        {
            // The first ticks after joining settle what the player may see.
            Rig.Tick(6);
            Remote = Pieces = Full = Short = Sections = 0;
            Fewest = int.MaxValue;
            Most = Largest = 0;
            LongestWait = LongestRecordWait = 0;
            _round = 0;
            Array.Fill(_told, 0);
            Array.Fill(_seen, Rig.Server.Status.Tick);
            foreach (var list in _history) list.Clear();
            Rig.Tick(ticks);
        }

        private void Read(ReadOnlySpan<byte> payload)
        {
            var reader = new NetReader(payload[1..]);
            Assert.True(SnapshotHeader.TryRead(ref reader, out var header));
            Span<int> slots = stackalloc int[byte.MaxValue];
            for (var i = 0; i < header.HullCount; i++)
            {
                Assert.True(HullRecord.TryRead(ref reader, out var record));
                if (i == 0) Assert.Equal(Own, record.Id);
                slots[i] = (int)(record.Id & 65535);
                LongestRecordWait = Math.Max(LongestRecordWait, header.ServerTick - _seen[slots[i]]);
                _seen[slots[i]] = header.ServerTick;
            }

            // A snapshot of the player's own hull alone is not one of the remote hulls.
            var remote = header.HullCount > 1;
            var count = 0;
            if (reader.Remaining > 0)
            {
                Sections++;
                count = reader.ReadByte();
                Assert.InRange(count, 1, header.HullCount - 1);
                Span<double> told = stackalloc double[SnapshotTanks.MaxTanks];
                for (var i = 0; i < count; i++)
                {
                    Assert.True(SnapshotTanks.TryRead(ref reader, header.HullCount, out var at, told, out var tanks));
                    Assert.NotEqual(0, at);
                    var slot = slots[at];
                    Assert.True(_part[slot]);

                    // What the server holds now, the tick it sent this: every bit of every tank.
                    var levels = _hulls.BlockStates.Tanks(_hulls.Info(slot).BlockState);
                    Assert.Equal(levels.Length, tanks);
                    for (var t = 0; t < tanks; t++)
                        Assert.Equal(BitConverter.DoubleToInt64Bits(levels[t]), BitConverter.DoubleToInt64Bits(told[t]));
                    _told[slot] = _round + 1;
                    if (remote) _history[slot].Add(Pieces);
                }

                Assert.Equal(0, reader.Remaining);
            }

            Largest = Math.Max(Largest, payload.Length);
            if (!remote) return;
            Pieces++;
            var partsHeld = 0;
            for (var i = 1; i < header.HullCount; i++) partsHeld += _part[slots[i]] ? 1 : 0;
            if (count < partsHeld) Short++;
            if (header.HullCount - 1 == _others)
            {
                Full++;
                LastRemote = payload.ToArray();
                if (_ships > 0)
                {
                    Fewest = Math.Min(Fewest, count);
                    Most = Math.Max(Most, count);
                }
            }

            _recordsThisRound += header.HullCount - 1;
            if (_recordsThisRound < _others) return;

            // The last snapshot of a round: every remote hull has had its record, each once.
            Assert.Equal(_others, _recordsThisRound);
            _recordsThisRound = 0;
            _round++;
            Remote++;
            for (var slot = 0; slot < _part.Length; slot++)
            {
                if (_part[slot]) LongestWait = Math.Max(LongestWait, _round - _told[slot] + 1);
            }
        }

        public void Dispose() => Rig.Dispose();
    }
}
