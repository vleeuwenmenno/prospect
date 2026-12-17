namespace Prospect.Game.World;

/// <summary>Outcome of an edit or a preview. Refusals leave the draft and its history intact.</summary>
public enum PartEdit
{
    /// <summary>The edit fits.</summary>
    Done,
    /// <summary>Nothing would change.</summary>
    Unchanged,
    /// <summary>Finish the current drag first.</summary>
    Holding,
    /// <summary>No part is held or selected.</summary>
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
    /// <summary>The branch intersects another solid.</summary>
    Collides,
    /// <summary>No target within reach.</summary>
    Miss,
    /// <summary>Exceeds a catalogue budget.</summary>
    Limit,
    /// <summary>Another join in the branch would break.</summary>
    InvalidBranch,
    /// <summary>Unsupported symmetry.</summary>
    BadSymmetry
}

/// <summary>A validated ship and an optional drag. Indices always name the current Tree, even during a drag.</summary>
public sealed partial class PartDraft
{
    private readonly record struct Link(int Group, PartSymmetry Mode, int Ordinal);
    private sealed record Revision(PartTree Tree, Link[] Links, Loose[] Loose);
    private sealed record Loose(Bundle Parts, PartPose Pose);
    private sealed record Bundle(Branch[] Members, PartSymmetry Mode);
    private sealed record Slice(PartInstance[] Parts, Link[] Links, Loose[] Loose);
    private sealed record Change(int At, Slice Before, Slice After);

    private readonly int _limit;
    private readonly List<Change> _undo = [], _redo = [];
    private Revision _current;
    private Revision? _beforeGrab;
    private Branch? _copy;
    private Bundle? _held;
    private bool _trimmed;
    private int _nextGroup;
    private bool[] _selected = [];
    private Site _site = null!;
    private PartCatalog Catalog => Tree.Catalog;

    /// <summary>Start at a frozen blueprint, including one loaded by PartBytes.TryDecode or PartBytes.TryJson.</summary>
    public PartDraft(PartTree tree, int historyLimit = 128)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(historyLimit, 1);
        _limit = historyLimit;
        _current = new(tree, new Link[tree.Parts.Length], []);
        Show(_current);
    }

    /// <summary>The attached ship. Only this goes to PartBytes.Encode or PartBytes.ToJson.</summary>
    public PartTree Tree => _current.Tree;
    /// <summary>True while a branch or a group is detached.</summary>
    public bool Holding => _held != null;
    /// <summary>Committed changes since load, including any beyond the undo limit.</summary>
    public bool Dirty => _trimmed || _undo.Count != 0;
    /// <summary>Number of edits still reversible.</summary>
    public int UndoDepth => _undo.Count;
    /// <summary>Number of changes that can be replayed.</summary>
    public int RedoDepth => _redo.Count;
    /// <summary>Members that did not fit on the last symmetry edit.</summary>
    public int Skipped { get; private set; }
    /// <summary>Parts selected in the current revision.</summary>
    public ReadOnlySpan<bool> Selection => _selected;
    /// <summary>Number of parked groups. Draw these translucent.</summary>
    public int LooseCount => _current.Loose.Length;
    /// <summary>Where the parked group's leading pivot was left.</summary>
    public PartPose LoosePose(int index) => _current.Loose[index].Pose;
    /// <summary>Number of branches parked together.</summary>
    public int LooseMembers(int index) => _current.Loose[index].Parts.Members.Length;
    /// <summary>Parts relative to a parked branch pivot, in preorder.</summary>
    public ReadOnlySpan<PartInstance> LooseParts(int index, int member = 0) => _current.Loose[index].Parts.Members[member].Parts;
    /// <summary>The dragged branch in preorder, with the root detached.</summary>
    public ReadOnlySpan<PartInstance> Held => _held?.Members[0].Parts;
    /// <summary>Number of detached branches moving together.</summary>
    public int HeldCount => _held?.Members.Length ?? 0;

    /// <summary>Each new frozen ship for the screen's flight evaluator, including a detached branch's remainder.</summary>
    public event Action<PartTree>? TreeChanged;

    private void Show(Revision revision)
    {
        _current = revision;
        _selected = new bool[Tree.Parts.Length];
        _site = new(Tree);
        _previous = default;
        RefreshFigures();
        TreeChanged?.Invoke(Tree);
    }

    // Only the changed run is kept. A suffix can shift when a branch is inserted before it.
    private static PartInstance Shift(PartInstance p, int start, int delta) =>
        p.Parent >= start ? p with { Parent = p.Parent + delta } : p;

    private PartEdit Commit(Revision next)
    {
        var old = _beforeGrab ?? _current;
        var a = old.Tree.Parts;
        var b = next.Tree.Parts;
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
        _beforeGrab = null;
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
        Show(next);
        return PartEdit.Done;
    }

    /// <summary>Undo a committed edit. Cancel a drag separately.</summary>
    public bool Undo() => Replay(_undo, _redo, false);
    /// <summary>Restore an undone edit.</summary>
    public bool Redo() => Replay(_redo, _undo, true);

    private bool Replay(List<Change> from, List<Change> to, bool forward)
    {
        if (Holding || from.Count == 0) return false;
        var step = from[^1];
        var (remove, add) = forward ? (step.Before, step.After) : (step.After, step.Before);
        int start = step.At, end = start + remove.Parts.Length;
        PartInstance[] parts = [.. Tree.Parts[..start], .. add.Parts, .. Tree.Parts[end..]];
        for (int i = start + add.Parts.Length; i < parts.Length; i++)
            parts[i] = Shift(parts[i], start, add.Parts.Length - remove.Parts.Length);
        if (!PartRules.TryCreate(Catalog, parts, out var tree, out var error)) throw new InvalidOperationException(error);
        Show(new(tree!, [.. _current.Links.AsSpan(0, start), .. add.Links, .. _current.Links.AsSpan(end)], add.Loose));
        from.RemoveAt(from.Count - 1);
        to.Add(step);
        return true;
    }

    private bool Has(int i) => (uint)i < Tree.Parts.Length;

    /// <summary>Clear the selection without an edit.</summary>
    public void ClearSelection() => Array.Clear(_selected);
    /// <summary>Add or remove one part from the selection.</summary>
    public bool Select(int i, bool value = true)
    {
        if (!Has(i)) return false;
        _selected[i] = value;
        return true;
    }
    /// <summary>Add a complete subtree.</summary>
    public bool SelectBranch(int i)
    {
        if (!Has(i)) return false;
        _selected.AsSpan(i, Tree.Branch(i).Length).Fill(true);
        return true;
    }
    /// <summary>Add all sizes of the indicated type.</summary>
    public bool SelectType(int i)
    {
        if (!Has(i)) return false;
        for (int j = 0; j < _selected.Length; j++)
            if (Tree.Parts[j].Type == Tree.Parts[i].Type) _selected[j] = true;
        return true;
    }

    private int[] Members(int i)
    {
        var link = _current.Links[i];
        if (link.Group == 0) return [i];
        List<int> result = [i];
        for (int j = 0; j < _current.Links.Length; j++)
            if (j != i && _current.Links[j].Group == link.Group) result.Add(j);
        return result.ToArray();
    }

    private Revision Without(bool[] remove)
    {
        var parts = new List<PartInstance>();
        var links = new List<Link>();
        var map = new int[remove.Length];
        for (int i = 0; i < remove.Length;)
        {
            if (remove[i]) { i += Tree.Branch(i).Length; continue; }
            var p = Tree.Parts[i];
            map[i] = parts.Count;
            parts.Add(i == 0 ? p : p with { Parent = map[p.Parent] });
            links.Add(_current.Links[i++]);
        }
        if (!PartRules.TryCreate(Catalog, parts.ToArray(), out var tree, out var error)) throw new InvalidOperationException(error);
        return new(tree!, links.ToArray(), _current.Loose);
    }

    /// <summary>Delete a branch and its symmetry peers.</summary>
    public PartEdit Delete(int i) => !Has(i) ? PartEdit.UnknownPart : DeleteParts(Members(i));
    /// <summary>Delete the selection, including descendants and peers, once each.</summary>
    public PartEdit DeleteSelected() => DeleteParts(Selected());

    private int[] Selected()
    {
        HashSet<int> indices = [];
        HashSet<int> groups = [];
        for (int i = 0; i < _selected.Length; i++)
            if (_selected[i] && _current.Links[i].Group != 0) groups.Add(_current.Links[i].Group);
        for (int i = 0; i < _selected.Length; i++)
            if (_selected[i] || groups.Contains(_current.Links[i].Group)) indices.Add(i);
        return indices.ToArray();
    }

    private PartEdit DeleteParts(int[] indices)
    {
        if (Holding) return PartEdit.Holding;
        if (indices.Length == 0) return PartEdit.Empty;
        if (indices.Contains(0)) return PartEdit.Root;
        var remove = new bool[_selected.Length];
        foreach (int i in indices) remove[i] = true;
        Skipped = 0;
        return Commit(Without(remove));
    }

    /// <summary>Detach the selected branch and its linked copies until Drop, Park or Cancel.</summary>
    public PartEdit Grab(int i)
    {
        if (Holding) return PartEdit.Holding;
        if (!Has(i)) return PartEdit.UnknownPart;
        if (i == 0) return PartEdit.Root;
        var members = Members(i);
        var remove = new bool[_selected.Length];
        var branches = new Branch[members.Length];
        for (int j = 0; j < members.Length; j++)
        {
            int index = members[j];
            remove[index] = true;
            branches[j] = Extract(index);
        }
        _held = new(branches, _current.Links[i].Mode);
        _beforeGrab = _current;
        Show(Without(remove));
        return PartEdit.Done;
    }

    private Branch Extract(int i)
    {
        var parts = Tree.Branch(i).ToArray();
        parts[0] = parts[0] with { Parent = -1, Join = default };
        for (int j = 1; j < parts.Length; j++) parts[j] = parts[j] with { Parent = parts[j].Parent - i };
        return new(Catalog, parts, _current.Links[i..(i + parts.Length)]);
    }

    /// <summary>Put the held branches back exactly as they were, including sibling order.</summary>
    public void Cancel()
    {
        var before = _beforeGrab;
        _held = null;
        _beforeGrab = null;
        if (before != null) Show(before);
        _previous = default;
    }

    /// <summary>Set aside an assembly in the workspace, outside the exported ship.</summary>
    public PartEdit Park(PartPose pose) => _held == null ? PartEdit.Empty :
        Commit(_current with { Loose = [.. _current.Loose, new(_held, pose)] });

    /// <summary>Resume dragging a loose assembly.</summary>
    public PartEdit TakeLoose(int index)
    {
        if (Holding) return PartEdit.Holding;
        if ((uint)index >= LooseCount) return PartEdit.UnknownPart;
        _beforeGrab = _current;
        _held = _current.Loose[index].Parts;
        _current = _current with { Loose = [.. _current.Loose[..index], .. _current.Loose[(index + 1)..]] };
        return PartEdit.Done;
    }

    /// <summary>Copy a branch without removing it. Pasted copies start independent of the originals.</summary>
    public PartEdit Copy(int i)
    {
        if (!Has(i)) return PartEdit.UnknownPart;
        if (i == 0) return PartEdit.Root;
        _copy = Extract(i);
        Array.Clear(_copy.Links);
        return PartEdit.Done;
    }

    /// <summary>Start a drag from the clipboard.</summary>
    public PartEdit Paste()
    {
        if (Holding) return PartEdit.Holding;
        if (_copy == null) return PartEdit.Empty;
        _held = new([_copy], default);
        return PartEdit.Done;
    }

    /// <summary>Start a drag from the palette.</summary>
    public PartEdit Hold(string type, string size, int steps = 0)
    {
        if (Holding) return PartEdit.Holding;
        int id = Catalog.Index(type, size);
        if (id < 0) return PartEdit.UnknownPart;
        if (!Catalog.Parts[id].Allows(steps)) return PartEdit.BadLength;
        _held = new([new(Catalog, [new(type, size, steps)], [default])], default);
        return PartEdit.Done;
    }

    /// <summary>Place one palette item without a drag. A slot takes a join with no child face.</summary>
    public PartEdit Attach(int parent, PartAttachment join, string type, string size, int steps = 0, PartSymmetry symmetry = default)
    {
        var result = Hold(type, size, steps);
        if (result != PartEdit.Done) return result;
        result = Drop(parent, join, symmetry);
        if (Holding) Cancel();
        return result;
    }
}
