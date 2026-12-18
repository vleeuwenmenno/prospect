using Prospect.Game.Server;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// The turn in which ships of parts have their tanks told where a snapshot has no room for all of them
/// (<see cref="TankTurn"/>), over random worlds: any mix of entry sizes, a snapshot whole or in pieces, room that
/// changes from one snapshot to the next. <c>PartShipTankWireTests</c> holds the same rule through a real server.
/// </summary>
public sealed class TankTurnTests(ITestOutputHelper output)
{
    [Fact]
    public void EveryShipThatFitsIsToldInTurnAndNoneTwiceBeforeTheRestOverRandomMixesAndPieces()
    {
        var random = new Random(8271);
        var (worlds, split, snapshots, passed) = (0, 0, 0L, 0L);
        for (var trial = 0; trial < 400; trial++)
        {
            var world = World.Random(random);
            world.Run(random, sweeps: 60);
            worlds++;
            split += world.Pieces.Length > 1 ? 1 : 0;
            snapshots += world.Snapshots;
            passed += world.Passed;
            world.AssertTurnHeld($"trial {trial}: {world}");
        }

        Assert.True(split > 100 && split < worlds - 100, $"{split} of {worlds} worlds were sent in pieces");
        output.WriteLine($"TURN {worlds} worlds ({split} in pieces), {snapshots} snapshots, {passed} ships passed over");
    }

    [Fact]
    public void APieceWithNoRoomPassesItsShipsOverAndHandsTheTurnToTheNextPiece()
    {
        // The first piece has no room for any ship's entry; the second has room for three of its twenty ships a
        // snapshot, so the hand goes round them in seven sweeps. Every one of them is told in turn, the last as often as
        // the first.
        var world = new World(slots: 40, sizes: Enumerable.Repeat(100, 40).ToArray(), pieces: [0, 20], rooms: [(50, 50), (300, 300)]);
        world.Run(new Random(1), sweeps: 91);
        world.AssertTurnHeld(world.ToString());
        for (var slot = 0; slot < 20; slot++) Assert.Empty(world.Tellings[slot]);
        var counts = Enumerable.Range(20, 20).Select(slot => world.Tellings[slot].Count).ToArray();
        Assert.True(counts.Min() == 13 && counts.Max() == 13, string.Join(",", counts));
        Assert.True(world.Passed >= 20 * 13, $"{world.Passed} passed over");
    }

    [Fact]
    public void AShipTooLargeForTheSnapshotIsPassedOverAndTheShipsAfterItAreNotToldTwiceInARow()
    {
        // One snapshot of every hull, with room for three small ships, and a ship in every three that never fits.
        var sizes = Enumerable.Range(0, 30).Select(slot => slot % 3 == 0 ? 500 : 10).ToArray();
        var world = new World(slots: 30, sizes, pieces: [0], rooms: [(30, 30)]);
        world.Run(new Random(2), sweeps: 60);
        world.AssertTurnHeld(world.ToString());
        for (var slot = 0; slot < 30; slot += 3) Assert.Empty(world.Tellings[slot]);
        for (var at = 1; at < world.Told.Count; at++)
            Assert.Empty(world.Told[at].Intersect(world.Told[at - 1]));
    }

    [Fact]
    public void ASnapshotOfTheHullsInContactTellsWhatItHoldsAndLeavesTheTurnAlone()
    {
        ReadOnlySpan<ushort> slots = [3, 9, 14];
        ReadOnlySpan<int> sizes = [40, 0, 40];
        Span<byte> tell = stackalloc byte[byte.MaxValue];
        var turn = TankTurn.Plan(slots, sizes, room: 100, turn: 9, first: 0, covered: 0, slotCount: 20, after: 0, tell, out var told, out var passed);
        Assert.Equal(9, turn);
        Assert.Equal(2, told);
        Assert.Equal(0, passed);
        Assert.Equal([0, 2], tell[..told].ToArray());

        turn = TankTurn.Plan(slots, sizes, room: 60, turn: 9, first: 0, covered: 0, slotCount: 20, after: 0, tell, out told, out passed);
        Assert.Equal(9, turn);
        Assert.Equal(1, told);
    }

    /// <summary>
    /// A hull table of ships with an entry size each (zero for a hull with no tanks to tell), sent as one snapshot or
    /// in pieces cut at fixed slots, each piece with room between two bounds. Runs the turn as the server does and
    /// keeps which snapshot told which ship.
    /// </summary>
    private sealed class World(int slots, int[] sizes, int[] pieces, (int Least, int Most)[] rooms)
    {
        internal readonly int Slots = slots;
        internal readonly int[] Sizes = sizes;
        internal readonly int[] Pieces = pieces;
        internal readonly (int Least, int Most)[] Rooms = rooms;
        internal readonly List<int>[] Tellings = Enumerable.Range(0, slots).Select(_ => new List<int>()).ToList().ToArray();
        internal readonly List<int[]> Told = [];
        internal int Snapshots;
        internal long Passed;

        internal static World Random(Random random)
        {
            var slots = random.Next(1, 256);
            var sizes = new int[slots];
            for (var i = 0; i < slots; i++)
            {
                sizes[i] = random.Next(5) switch
                {
                    0 => 0,
                    1 => random.Next(2, 30),
                    2 => random.Next(30, 400),
                    3 => random.Next(400, 1020),
                    _ => 10 + 8 * random.Next(1, 4),
                };
            }

            var count = random.Next(3) == 0 ? 1 : random.Next(1, Math.Min(6, slots) + 1);
            var cuts = new SortedSet<int> { 0 };
            while (cuts.Count < count) cuts.Add(random.Next(1, slots));
            var rooms = new (int, int)[count];
            for (var p = 0; p < count; p++)
            {
                var least = random.Next(4) == 0 ? random.Next(0, 20) : random.Next(0, 4000);
                rooms[p] = (least, least + (random.Next(2) == 0 ? 0 : random.Next(0, 600)));
            }

            return new World(slots, sizes, cuts.ToArray(), rooms);
        }

        /// <summary>Whether a ship fits whenever it is the first its snapshot tells: no larger than its piece's least room.</summary>
        internal bool Fits(int slot) => Sizes[slot] > 0 && Sizes[slot] <= Rooms[PieceOf(slot)].Least;

        /// <summary>Whether a ship can never be told: larger than its piece's most room.</summary>
        internal bool Never(int slot) => Sizes[slot] > Rooms[PieceOf(slot)].Most;

        private int PieceOf(int slot)
        {
            var piece = 0;
            while (piece + 1 < Pieces.Length && Pieces[piece + 1] <= slot) piece++;
            return piece;
        }

        internal void Run(Random random, int sweeps)
        {
            var turn = 0;
            Span<byte> tell = stackalloc byte[byte.MaxValue];
            for (var sweep = 0; sweep < sweeps; sweep++)
            {
                for (var p = 0; p < Pieces.Length; p++)
                {
                    var first = Pieces[p];
                    var end = p + 1 < Pieces.Length ? Pieces[p + 1] : Slots;
                    var slots = Enumerable.Range(first, end - first).Select(slot => (ushort)slot).ToArray();
                    var sizes = slots.Select(slot => Sizes[slot]).ToArray();
                    var room = random.Next(Rooms[p].Least, Rooms[p].Most + 1);
                    var whole = Pieces.Length == 1;
                    var after = p + 1 < Pieces.Length ? Pieces[p + 1] : 0;
                    turn = TankTurn.Plan(slots, sizes, room, turn, first, whole ? Slots : end - first, Slots, after, tell, out var told, out var passed);
                    Passed += passed;

                    var used = 0;
                    var these = new int[told];
                    for (var n = 0; n < told; n++)
                    {
                        var slot = slots[tell[n]];
                        Assert.True(Sizes[slot] > 0);
                        used += Sizes[slot];
                        these[n] = slot;
                        Tellings[slot].Add(Snapshots);
                    }

                    Assert.True(used <= room, $"{used} bytes told in a room of {room}");
                    Assert.Equal(these.Length, these.Distinct().Count());
                    Told.Add(these);
                    Snapshots++;
                }
            }
        }

        internal void AssertTurnHeld(string what)
        {
            var fitting = Enumerable.Range(0, Slots).Where(Fits).ToArray();

            // A ship that never fits is never told; one that always fits is told within a round of the hand, which
            // takes at most a snapshot a ship and a sweep a piece.
            var bound = Pieces.Length * (Slots + Pieces.Length + 1);
            for (var slot = 0; slot < Slots; slot++)
            {
                if (Never(slot) || Sizes[slot] == 0) Assert.Empty(Tellings[slot]);
                if (!Fits(slot)) continue;
                var mine = Tellings[slot];
                Assert.True(mine.Count > 0, $"{what}: ship {slot} was never told");
                Assert.True(mine[0] < bound, $"{what}: ship {slot} was first told in snapshot {mine[0]}");
                for (var k = 1; k < mine.Count; k++)
                    Assert.True(mine[k] - mine[k - 1] <= bound, $"{what}: ship {slot} waited {mine[k] - mine[k - 1]} snapshots");
            }

            // No ship is told again before every ship that fits has been told since: for each ship that fits, the
            // first snapshot at or after each one that tells it, against every pair of tellings of every other ship.
            var next = new int[Snapshots + 1];
            foreach (var other in fitting)
            {
                next[Snapshots] = int.MaxValue;
                var mine = Tellings[other];
                var k = mine.Count - 1;
                for (var at = Snapshots - 1; at >= 0; at--)
                {
                    next[at] = k >= 0 && mine[k] == at ? at : next[at + 1];
                    if (k >= 0 && mine[k] == at) k--;
                }

                for (var slot = 0; slot < Slots; slot++)
                {
                    if (slot == other) continue;
                    var theirs = Tellings[slot];
                    for (var t = 1; t < theirs.Count; t++)
                    {
                        Assert.True(next[theirs[t - 1]] <= theirs[t],
                            $"{what}: ship {slot} was told in snapshots {theirs[t - 1]} and {theirs[t]}, ship {other} in neither nor between");
                    }
                }
            }
        }

        public override string ToString() =>
            $"{Slots} slots, pieces at {string.Join(",", Pieces)}, rooms {string.Join(",", Rooms.Select(r => $"{r.Least}-{r.Most}"))}";
    }
}
