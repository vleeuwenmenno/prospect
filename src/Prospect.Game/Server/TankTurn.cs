namespace Prospect.Game.Server;

/// <summary>
/// Which ships of parts a snapshot tells the tanks of, where its room does not hold every one, and whose turn it is
/// next (<see cref="Protocol.SnapshotTanks"/>). A pure function of the snapshot's records, so the rule is held by
/// tests over any mix of ships and pieces without a server.
/// </summary>
/// <remarks>
/// The turn is a hull slot. The ships are told in the order of their slots from the turn round the table, as a
/// clock hand goes: the snapshot that holds the turn's slot tells from there on, as many as fit one after another,
/// and the turn waits at the first that does not, which the next snapshot then tells first. So no ship is told twice
/// before every other ship that fits has been told once, and every ship whose entry fits the room its snapshot
/// leaves is told within a round of the hand.
/// <list type="bullet">
/// <item>A ship whose entry is larger than all the room the snapshot has cannot be told in it at all: it is passed
/// over wherever it comes, counted, and the hand goes on to the ships after it. A ship whose entry never fits beside
/// the records of its snapshot is passed over every round; nothing waits for it.</item>
/// <item>A snapshot sent in pieces covers some of the slots in each. The piece that holds the turn tells from it to
/// the end of its slots and moves the turn to where the next piece starts once it has told all of them; a piece
/// that does not hold the turn tells nothing, as its ships come after the turn's in the hand's order or have just
/// been told. Only the snapshot that covers every slot goes on round the end of the table to the ships before the
/// turn.</item>
/// <item>A snapshot that is not one of the remote hulls (one of the hulls in contact, sent between them) covers no
/// slot and takes no part in the turn: it tells of the ships it holds from its first, by the same stop, so contact
/// is predicted on the tanks the server has.</item>
/// </list>
/// </remarks>
internal static class TankTurn
{
    /// <summary>
    /// Plans one snapshot. <paramref name="slots"/> are the slots of its records after the receiver's own, in the
    /// order written (by slot from <paramref name="first"/> round the end of the table); <paramref name="sizes"/>
    /// what each one's entry takes, zero for a record that has none. <paramref name="covered"/> slots from
    /// <paramref name="first"/> are this snapshot's, of <paramref name="slotCount"/>; <paramref name="after"/> is the
    /// slot the next piece starts at. Writes the records to tell into <paramref name="tell"/>, in order, and returns
    /// the turn after this snapshot. Takes no memory.
    /// </summary>
    internal static int Plan(ReadOnlySpan<ushort> slots, ReadOnlySpan<int> sizes, int room, int turn, int first, int covered, int slotCount, int after,
        Span<byte> tell, out int told, out int passed)
    {
        told = 0;
        passed = 0;
        if (slotCount <= 0 || slots.IsEmpty)
            return turn;

        // Not a snapshot of the remote hulls: no part in the turn.
        if (covered <= 0)
        {
            Run(slots, sizes, 0, slots.Length, room, ref room, tell, ref told, ref passed);
            return turn;
        }

        first %= slotCount;
        var offset = (turn % slotCount - first + slotCount) % slotCount;
        if (offset >= covered)
            return turn;

        // The first record at or after the turn's slot; slots are in order of their offset from `first`.
        var start = 0;
        while (start < slots.Length && (slots[start] - first + slotCount) % slotCount < offset) start++;
        var whole = covered >= slotCount;
        var capacity = room;
        var stop = Run(slots, sizes, start, slots.Length, capacity, ref room, tell, ref told, ref passed);
        if (stop >= 0)
            return slots[stop];

        if (!whole)
            return after;

        // The whole table: on round its end to the ships before the turn. Where all of them were told, the hand
        // stays where it is.
        stop = Run(slots, sizes, 0, start, capacity, ref room, tell, ref told, ref passed);
        return stop >= 0 ? slots[stop] : turn;
    }

    // Tells the records from `from` to `to` that have an entry, one after another while each fits what is left of the
    // room. One larger than the snapshot's whole `capacity` is passed over; one that would have fit, had less been
    // told before it, is where the run stops, returned.
    private static int Run(ReadOnlySpan<ushort> slots, ReadOnlySpan<int> sizes, int from, int to, int capacity, ref int room, Span<byte> tell, ref int told, ref int passed)
    {
        for (var i = from; i < to; i++)
        {
            var size = sizes[i];
            if (size <= 0) continue;
            if (size > capacity)
            {
                passed++;
                continue;
            }

            if (size > room || told == byte.MaxValue)
                return i;

            tell[told++] = (byte)i;
            room -= size;
        }

        return -1;
    }
}
