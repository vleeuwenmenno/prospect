namespace Prospect.Game.World;

/// <summary>
/// What a ship of parts has come apart into: loss follows the part tree, never touching faces. A part hangs on its
/// parent, so a part that is lost takes everything below it along, and what it took leaves as one piece. A piece is
/// a live part whose parent is lost (or the command part itself) with every live part that reaches it through live
/// parents: one branch of the tree, less whatever was lost inside it and went its own way. A module in a bay is a
/// child of its bay, so a lost bay takes its modules and a lost module takes nothing.
/// <para>
/// Whole numbers in the tree's own order, so the server, a predicting client and a loaded world label the same
/// alive bits the same way: pieces are numbered by their lowest part, which is their root, as a tree lists a
/// parent before its children. Working memory is reserved once and reused across hulls.
/// </para>
/// </summary>
public sealed class PartBranches
{
    private readonly int[] _pieces;
    private int _parts;

    /// <summary>Reserves room for the largest tree that will be examined.</summary>
    public PartBranches(int maxParts = PartAdmission.MaxParts)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxParts);
        _pieces = new int[maxParts];
    }

    /// <summary>The piece each part is in, or -1 for a part that is lost. Valid until the next <see cref="Find"/>.</summary>
    public ReadOnlySpan<int> Pieces => _pieces.AsSpan(0, _parts);

    /// <summary>How many pieces the last <see cref="Find"/> found; none for a hull with no part left.</summary>
    public int Count { get; private set; }

    /// <summary>
    /// The piece that stays the hull it was, or -1 when none does. A ship is its command part, the tree's root: the
    /// piece with the root in it stays, and a ship that has lost its root has ended, every piece of it a wreck. A
    /// wreck has no command part to lose: the piece with its lowest part stays, which is what is left of the branch
    /// it was while that branch's own root lives. Always piece 0 when there is one.
    /// </summary>
    public int Kept { get; private set; } = -1;

    /// <summary>
    /// Labels the live parts of a hull of <paramref name="tree"/>. <paramref name="wreck"/> says the hull has no
    /// owner, which decides only what stays (<see cref="Kept"/>). Takes no memory.
    /// </summary>
    public void Find(PartTree tree, ReadOnlySpan<ulong> alive, bool wreck) => Find(tree, alive, wreck, default);

    /// <summary>
    /// As the other form, for a hull some of whose joints broke in this tick: <paramref name="torn"/> names the parts
    /// that hung on them, and such a part starts a piece of its own though its parent lives. Empty when none broke.
    /// </summary>
    internal void Find(PartTree tree, ReadOnlySpan<ulong> alive, bool wreck, ReadOnlySpan<ulong> torn)
    {
        var parts = tree.Parts;
        if (parts.Length > _pieces.Length || alive.Length != BlockSet.WordCount(parts.Length))
            throw new ArgumentException("The pieces need reserved room and a complete set of parts.");
        _parts = parts.Length;
        Count = 0;
        for (var i = 0; i < parts.Length; i++)
        {
            if (!BlockSet.Has(alive, i))
            {
                _pieces[i] = -1;
                continue;
            }

            // A tree lists a parent before its children, so the parent's piece is known.
            var parent = parts[i].Parent;
            _pieces[i] = parent >= 0 && _pieces[parent] >= 0 && (torn.IsEmpty || !BlockSet.Has(torn, i)) ? _pieces[parent] : Count++;
        }

        Kept = Count > 0 && (wreck || BlockSet.Has(alive, 0)) ? 0 : -1;
    }

    /// <summary>
    /// Whether the live parts hold together as a hull between two ticks may: one piece, and for a ship the one with
    /// its command part. A hull whose parts are in several pieces is one the server has still to take apart, and a
    /// ship without its command part is one that has ended: neither is ever left standing when a tick is over.
    /// </summary>
    public bool Whole(PartTree tree, ReadOnlySpan<ulong> alive, bool wreck)
    {
        Find(tree, alive, wreck);
        return Count == 1 && Kept == 0;
    }
}
