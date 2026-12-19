using System.Runtime.InteropServices;

namespace Prospect.Game.World;

/// <summary>Outcome of an edit or a preview. Refusals leave the draft and its history intact.</summary>
public enum PartEdit
{
    /// <summary>The edit fits.</summary>
    Done,
    /// <summary>Nothing would change.</summary>
    Unchanged,
    /// <summary>Finish the current drag or gesture first.</summary>
    Holding,
    /// <summary>No part is held, selected or being adjusted.</summary>
    Empty,
    /// <summary>The command part cannot be detached.</summary>
    Root,
    /// <summary>Not a part of this revision.</summary>
    UnknownPart,
    /// <summary>Unknown parent or child interface.</summary>
    UnknownNode,
    /// <summary>Different joining classes.</summary>
    WrongClass,
    /// <summary>Incompatible interfaces.</summary>
    WrongKind,
    /// <summary>Not a variant of this role.</summary>
    WrongRole,
    /// <summary>The length is not supported.</summary>
    BadLength,
    /// <summary>The angle or joint does not allow this turn.</summary>
    BadRotation,
    /// <summary>Outside the authored patch.</summary>
    Outside,
    /// <summary>A connection already occupies this point.</summary>
    Taken,
    /// <summary>The active layout has no such free slot.</summary>
    BayFull,
    /// <summary>No external mounting.</summary>
    NeedsBay,
    /// <summary>A round host needs a flat seat first.</summary>
    NeedsPlate,
    /// <summary>The branch intersects another solid.</summary>
    Collides,
    /// <summary>No target within reach.</summary>
    Miss,
    /// <summary>Exceeds a catalogue budget.</summary>
    Limit,
    /// <summary>Another join in the branch would break.</summary>
    InvalidBranch,
    /// <summary>Unsupported symmetry.</summary>
    BadSymmetry,
    /// <summary>The part has no such option, or the option no such choice.</summary>
    UnknownOption
}

/// <summary>
/// A validated ship, and what is held or being adjusted. Indices always name the current Tree, even during a drag.
/// The calls for a held branch are in PartDraft.Held.cs, for a placed part in PartDraft.Edits.cs.
/// </summary>
public sealed partial class PartDraft
{
    // What the session knows of a part beyond the design. The id follows it through reordering, drags and history.
    // Up counts the steps from a group's member to the part a radial group turns about: one is its own parent.
    internal readonly record struct Link(int Id, int Group = 0, PartSymmetry Mode = default, int Ordinal = 0, int Up = 1);
    private sealed record Revision(Site Site, Link[] Links, Bundle[] Loose)
    {
        internal PartTree Tree => Site.Tree;
        internal int Index(int id) => id == 0 ? -1 : Array.FindIndex(Links, l => l.Id == id);
    }
    private sealed record Slice(PartInstance[] Parts, Link[] Links, Bundle[] Loose);
    private sealed record Change(int At, Slice Before, Slice After);

    private readonly int _limit;
    private readonly List<Change> _undo = [], _redo = [];
    private readonly HashSet<int> _chosen = [];
    private Revision _current;
    // The ship as it was before what is held was taken off it, or before the gesture began. Cancel goes back to it.
    private Revision? _before;
    private bool _trimmed;
    private int _next, _placed, _adjusted;
    private bool[] _selected;
    private PartCatalog Catalog => Tree.Catalog;
    private bool Busy => _held != null || _adjusted != 0;

    /// <summary>Start at a frozen blueprint, including one loaded by PartBytes.TryDecode or PartBytes.TryJson.</summary>
    public PartDraft(PartTree tree, int historyLimit = 128)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(historyLimit, 1);
        _limit = historyLimit;
        _current = new(new(tree), Fresh(tree.Parts.Length), []);
        _selected = new bool[tree.Parts.Length];
    }

    /// <summary>The attached ship, with a gesture's change in it. Only this goes to PartBytes.Encode or PartBytes.ToJson.</summary>
    public PartTree Tree => _current.Tree;
    /// <summary>True while a branch or a group is in the player's hand.</summary>
    public bool Holding => _held != null;
    /// <summary>The part a gesture is changing, or -1.</summary>
    public int Adjusting => _current.Index(_adjusted);
    /// <summary>Committed changes since load, including any beyond the undo limit.</summary>
    public bool Dirty => _trimmed || _undo.Count != 0;
    /// <summary>Number of edits still reversible.</summary>
    public int UndoDepth => _undo.Count;
    /// <summary>Number of changes that can be replayed.</summary>
    public int RedoDepth => _redo.Count;
    /// <summary>Symmetry members that could not follow the last edit. A copy that lands on its original is none.</summary>
    public int Skipped { get; private set; }
    /// <summary>Parts selected in the current revision. A part keeps its selection for as long as it is on the ship.</summary>
    public ReadOnlySpan<bool> Selection => _selected;
    /// <summary>The leading part of the last Drop or Attach, or -1 when it is no longer on the ship.</summary>
    public int Placed => _current.Index(_placed);

    /// <summary>
    /// Each new frozen ship for the screen's flight evaluator, including a detached branch's remainder. It is the last
    /// thing any call does, so a listener reads the finished draft and one that throws leaves it whole.
    /// </summary>
    public event Action<PartTree>? TreeChanged;

    private Link[] Fresh(int count)
    {
        var links = new Link[count];
        for (int i = 0; i < count; i++) links[i] = new(++_next);
        return links;
    }

    private void Show(Revision revision)
    {
        bool changed = revision.Site != _current.Site;
        _current = revision;
        _selected = Array.ConvertAll(revision.Links, l => _chosen.Contains(l.Id));
        if (changed) TreeChanged?.Invoke(Tree);
    }

    // The one way to a new ship. Parts need only follow their parents; the links go where canonical order puts them.
    private Revision? Build(List<PartInstance> parts, List<Link> links, Bundle[] loose)
    {
        if (!PartRules.TryCreate(Catalog, CollectionsMarshal.AsSpan(parts), false, out var tree, out var order, out _)) return null;
        return new(new(tree!), Array.ConvertAll(order, i => links[i]), loose);
    }

    // Only the changed run is kept. A suffix can shift when a branch is inserted before it.
    private static PartInstance Shift(PartInstance p, int start, int delta) =>
        p.Parent >= start ? p with { Parent = p.Parent + delta } : p;

    private PartEdit Commit(Revision next)
    {
        var old = _before ?? _current;
        var a = old.Tree.Parts;
        var b = next.Tree.Parts;
        next = Settled(next);
        int first = 0, end = a.Length, last = b.Length;
        while (first < Math.Min(end, last) && a[first] == b[first] && old.Links[first] == next.Links[first]) first++;
        // Parents before the splice keep their indices. A reference into the changed run must be stored.
        while (end > first && last > first && old.Links[end - 1] == next.Links[last - 1] &&
            Shift(a[end - 1], first, last - end) == b[last - 1] &&
            Shift(b[last - 1], first, end - last) == a[end - 1])
        {
            end--;
            last--;
        }
        _held = null;
        _before = null;
        _adjusted = 0;
        if (end == first && last == first && old.Loose == next.Loose)
        {
            Show(old);
            return PartEdit.Unchanged;
        }
        _redo.Clear();
        if (_undo.Count == _limit)
        {
            _trimmed = true;
            _undo.RemoveAt(0);
        }
        _undo.Add(new(first, new(a[first..end].ToArray(), old.Links[first..end], old.Loose),
            new(b[first..last].ToArray(), next.Links[first..last], next.Loose)));
        Forget(next);
        Show(next);
        return PartEdit.Done;
    }

    // A part that has left the ship is not selected when a later undo brings it back.
    private void Forget(Revision next) => _chosen.IntersectWith(next.Links.Select(l => l.Id));

    /// <summary>Undo a committed edit. Cancel a drag or a gesture separately.</summary>
    public bool Undo() => Replay(_undo, _redo, false);
    /// <summary>Restore an undone edit.</summary>
    public bool Redo() => Replay(_redo, _undo, true);

    private bool Replay(List<Change> from, List<Change> to, bool forward)
    {
        if (Busy || from.Count == 0) return false;
        var step = from[^1];
        var (remove, add) = forward ? (step.Before, step.After) : (step.After, step.Before);
        int start = step.At, end = start + remove.Parts.Length;
        PartInstance[] parts = [.. Tree.Parts[..start], .. add.Parts, .. Tree.Parts[end..]];
        for (int i = start + add.Parts.Length; i < parts.Length; i++)
            parts[i] = Shift(parts[i], start, add.Parts.Length - remove.Parts.Length);
        if (!PartRules.TryCreate(Catalog, parts, out var tree, out var error)) throw new InvalidOperationException(error);
        Revision next = new(new(tree!), [.. _current.Links.AsSpan(0, start), .. add.Links, .. _current.Links.AsSpan(end)], add.Loose);
        from.RemoveAt(from.Count - 1);
        to.Add(step);
        Forget(next);
        Show(next);
        return true;
    }

    /// <summary>
    /// Put a saved design in this draft as one undo step. Parked assemblies and the clipboard stay. The design must be
    /// legal under this draft's catalogue.
    /// </summary>
    public PartEdit Load(PartTree tree)
    {
        if (Busy) return PartEdit.Holding;
        if (tree.Catalog != Catalog && !PartRules.TryCreate(Catalog, tree.Parts, out tree!, out _)) return PartEdit.InvalidBranch;
        if (tree.Parts.SequenceEqual(Tree.Parts)) return PartEdit.Unchanged;
        Skipped = 0;
        return Commit(new(new(tree), Fresh(tree.Parts.Length), _current.Loose));
    }

    // For the tests, which follow every part of a session by its id.
    internal ReadOnlySpan<Link> Links => _current.Links;
    internal ReadOnlySpan<Link> LooseLinks(int index, int member) => _current.Loose[index].Members[member].Links;
    internal PartPose LooseAxis(int index) => _current.Loose[index].Axis;
    internal PartSnap Preview => _previous;
    internal ReadOnlySpan<Link> GhostLinks(int copy) => Ghost(copy).Branch.Links;

    private bool Has(int i) => (uint)i < Tree.Parts.Length;

    /// <summary>Clear the selection without an edit.</summary>
    public void ClearSelection()
    {
        _chosen.Clear();
        Array.Clear(_selected);
    }

    /// <summary>Add or remove one part from the selection.</summary>
    public bool Select(int i, bool value = true)
    {
        if (!Has(i)) return false;
        _selected[i] = value;
        if (value) _chosen.Add(_current.Links[i].Id);
        else _chosen.Remove(_current.Links[i].Id);
        return true;
    }

    /// <summary>Add a complete subtree.</summary>
    public bool SelectBranch(int i)
    {
        if (!Has(i)) return false;
        for (int end = i + Tree.Branch(i).Length; i < end; i++) Select(i);
        return true;
    }

    /// <summary>Add all sizes of the indicated type.</summary>
    public bool SelectType(int i)
    {
        if (!Has(i)) return false;
        for (int j = 0; j < Count; j++)
            if (Tree.Parts[j].Type == Tree.Parts[i].Type) Select(j);
        return true;
    }

    private int[] Members(int i)
    {
        int group = _current.Links[i].Group;
        return group == 0 ? [i] : [i, .. Enumerable.Range(0, Count).Where(j => j != i && _current.Links[j].Group == group)];
    }

    private int[] Selected() => Enumerable.Range(0, Count).Where(i => _selected[i]).SelectMany(Members).Distinct().ToArray();

    // The parts from start on, less every branch cut out of it. The topology is the current ship's; the parts may
    // already be changed. Parents become places in the new list, and the root of the piece stands alone.
    private (List<PartInstance> Parts, List<Link> Links) Cut(ReadOnlySpan<PartInstance> parts, int start, bool[] cut)
    {
        var map = new int[parts.Length];
        List<PartInstance> kept = [];
        List<Link> links = [];
        for (int i = start, end = start + Tree.Branch(start).Length; i < end;)
        {
            if (i != start && cut[i]) { i += Tree.Branch(i).Length; continue; }
            map[i] = kept.Count;
            kept.Add(i == start ? parts[i] with { Parent = -1, Join = default } : parts[i] with { Parent = map[parts[i].Parent] });
            links.Add(_current.Links[i++]);
        }
        return (kept, links);
    }

    private Branch Extract(ReadOnlySpan<PartInstance> parts, int start, bool[] cut)
    {
        var (kept, links) = Cut(parts, start, cut);
        var branch = new Branch(Catalog, kept.ToArray(), links.ToArray());
        branch.Place(Tree.Poses[start]);
        return branch;
    }

    // Taking branches away cannot break a rule.
    private Revision Without(bool[] cut)
    {
        var (parts, links) = Cut(Tree.Parts, 0, cut);
        return Build(parts, links, _current.Loose) ?? throw new InvalidOperationException("A remainder was refused.");
    }
}
