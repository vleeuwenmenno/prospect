namespace Prospect.Game.World;

/// <summary>Per-fuel quantities before and after an edit, including pumping and loss.</summary>
public readonly record struct PartFuelPlan(FuelTanks Before, FuelTanks After, FuelTanks Moved, FuelTanks Dumped);

/// <summary>
/// Fuel kept through an edit of a ship of parts, tank to tank. A tank of the new tree keeps what the same part of
/// the old tree held; what does not fit, and what tanks that are gone held, is pumped into the room the new tree's
/// tanks of that fuel have left, in the tree's order; only what finds no room is dumped. Never allocates.
/// </summary>
/// <remarks>
/// <para>
/// "The same part" is the same place in the tree under the same parts (<see cref="Match"/>): the same path of
/// attachments from the command part, each step the node it sits on and its place on that node
/// (<see cref="PartAttachment.On"/>, <see cref="PartAttachment.U"/>, <see cref="PartAttachment.V"/>), and at each
/// step the same kind of part (<see cref="PartInstance.Type"/> and <see cref="PartInstance.Size"/>). How a part is
/// turned, how long it is and what was chosen for its options do not count: a tank made longer keeps its fuel, up
/// to what it now holds. A tank slid along its pad, moved to another node, swapped for another kind of part, or
/// hung under a part that was itself moved or swapped is another part: its fuel is pumped, like that of a tank
/// that was taken away.
/// </para>
/// <para>
/// Plain double arithmetic in tank order, so a server and anyone who previews the edit get the same kilograms. No
/// step makes fuel: what a tank takes is what really left the tank it came from, and a sum that rounds is rounded
/// down, so the kilograms after an edit and those dumped never come to more than there were.
/// </para>
/// </remarks>
public static class PartFuel
{
    /// <summary>
    /// For each part of <paramref name="to"/>, the part of <paramref name="from"/> that is the same part, or -1: the
    /// one rule of what a tank, a rack and a bin keep through an edit.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A part is the same part when its parent is the same part, it sits on the same node at the same place on it
    /// (<see cref="PartAttachment.On"/>, <see cref="PartAttachment.U"/>, <see cref="PartAttachment.V"/>) and it is
    /// the same kind of part (<see cref="Kind"/>). The path alone is not enough: a segment put into a chain leaves
    /// every part behind it at the path the part before it had, and what a bin held would move one bin along.
    /// With the kind asked at every step, a chain that changed matches nothing behind the change, and what its
    /// parts held is pumped, spilled or refused by the rules for a part that is gone.
    /// </para>
    /// <para>
    /// The command parts are each other's whatever they are: an edit keeps the command part where it is, and
    /// nothing can be put in before the root, so another cockpit moves no chain. A tree is in preorder, so a
    /// part's parent is matched before it is. Where a hostile tree has several parts on one joint, the first of
    /// the same kind is taken. At most the two part counts multiplied in comparisons: 16,384 at the catalogue's
    /// limit.
    /// </para>
    /// </remarks>
    public static void Match(PartTree from, PartTree to, Span<int> same)
    {
        var old = from.Parts;
        var parts = to.Parts;
        same[0] = 0;
        for (var i = 1; i < parts.Length; i++)
        {
            ref readonly var part = ref parts[i];
            var parent = same[part.Parent];
            same[i] = -1;
            if (parent < 0) continue;
            // The children of a part follow it; none comes before its parent.
            for (var k = parent + 1; k < old.Length; k++)
            {
                ref readonly var other = ref old[k];
                if (other.Parent != parent || other.Join.U != part.Join.U || other.Join.V != part.Join.V
                    || !string.Equals(other.Join.On, part.Join.On, StringComparison.Ordinal) || !Kind(other, part)) continue;
                same[i] = k;
                break;
            }
        }
    }

    /// <summary>
    /// Whether two placed parts are the same kind of part: the same definition, by its identifier and size class.
    /// </summary>
    /// <remarks>
    /// The length of a part that stretches does not count: making a tank, a rack or a bin longer is an edit of the
    /// part where it stands, its nodes keep their names so nothing behind it moves, and what it held is kept up to
    /// its new room. Nor do its options or how it is turned. Another variant of the same role is another kind: a
    /// variant has figures, nodes and a fuel of its own, and two trees do not say whether a part was swapped or
    /// taken out and another put in.
    /// </remarks>
    public static bool Kind(in PartInstance a, in PartInstance b)
        => string.Equals(a.Type, b.Type, StringComparison.Ordinal) && string.Equals(a.Size, b.Size, StringComparison.Ordinal);

    /// <summary>
    /// Fills <paramref name="levels"/>, the kilograms in each tank of <paramref name="to"/>, from
    /// <paramref name="held"/>, the kilograms in each tank of <paramref name="from"/>, and returns what was dumped of
    /// each fuel. Both designs are ships of parts. A figure in <paramref name="held"/> that is no number, below
    /// nothing or above its tank counts as nothing or as a full tank.
    /// </summary>
    public static FuelTanks Transfer(HullDesign from, ReadOnlySpan<double> held, HullDesign to, Span<double> levels)
        => Plan(from, held, to, levels).Dumped;

    /// <summary>The same transfer with what each fuel came to: before, after, pumped between tanks and dumped.</summary>
    public static PartFuelPlan Plan(HullDesign from, ReadOnlySpan<double> held, HullDesign to, Span<double> levels)
    {
        var before = from.Tanks;
        var after = to.Tanks;
        Span<int> same = stackalloc int[to.Parts!.Parts.Length];
        Match(from.Parts!, to.Parts, same);

        // What each old tank still has to give once the part in its place took its share.
        Span<double> left = stackalloc double[before.Length];
        Span<double> had = stackalloc double[Fuels.Count + 1];
        Span<double> has = stackalloc double[Fuels.Count + 1];
        Span<double> moved = stackalloc double[Fuels.Count + 1];
        Span<double> dumped = stackalloc double[Fuels.Count + 1];
        had.Clear();
        has.Clear();
        moved.Clear();
        dumped.Clear();
        for (var i = 0; i < before.Length; i++)
        {
            left[i] = i < held.Length ? PartHull.Level(held[i], before[i].Capacity) : 0;
            had[(int)before[i].Kind] += left[i];
        }

        levels.Clear();
        for (var j = 0; j < after.Length; j++)
        {
            var part = same[after[j].Block];
            var tank = part < 0 ? -1 : from.TankOf(part);
            if (tank < 0 || before[tank].Kind != after[j].Kind) continue;
            levels[j] = Math.Min(Take(ref left[tank], Math.Min(left[tank], after[j].Capacity)), after[j].Capacity);
        }

        // The rest of each fuel is pumped into the room that is left, in the tree's order.
        for (var i = 0; i < before.Length; i++)
        {
            var spill = left[i];
            if (!(spill > 0)) continue;
            var kind = before[i].Kind;
            for (var j = 0; j < after.Length && spill > 0; j++)
            {
                if (after[j].Kind != kind) continue;
                var room = after[j].Capacity - levels[j];
                if (!(room > 0)) continue;
                var pumped = Take(ref spill, Math.Min(room, spill));
                levels[j] = Math.Min(Down(levels[j], pumped), after[j].Capacity);
                moved[(int)kind] += pumped;
            }

            dumped[(int)kind] = Down(dumped[(int)kind], spill);
        }

        for (var j = 0; j < after.Length; j++)
            has[(int)after[j].Kind] += levels[j];
        return new PartFuelPlan(TankFuel.Fuel(had), TankFuel.Fuel(has), TankFuel.Fuel(moved), TankFuel.Fuel(dumped));
    }

    // Takes up to an amount out of what a tank has to give and returns what really left it. The difference of the
    // two is rounded, and a tiny amount taken from a large one can leave it as it was; what left it is then the
    // difference worked back, which is exact (the two lie within a factor of two, or the amount was more than half).
    private static double Take(ref double from, double amount)
    {
        var rest = from - amount;
        var taken = from - rest;
        from = rest;
        return taken;
    }

    // A sum rounded down, never up: a tank or the dumped figure that took an amount holds no more than it was given.
    // The error of the rounded sum is worked out exactly (the two-sum of Knuth).
    private static double Down(double a, double b)
    {
        var sum = a + b;
        var back = sum - a;
        var error = (a - (sum - back)) + (b - back);
        return error < 0 ? Math.BitDecrement(sum) : sum;
    }
}
