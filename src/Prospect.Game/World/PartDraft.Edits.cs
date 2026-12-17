namespace Prospect.Game.World;

public sealed partial class PartDraft
{
    /// <summary>Change the number of procedural steps, moving all end anchors and their branches.</summary>
    public PartEdit Resize(int i, int steps) => Modify(i, steps, null);

    /// <summary>Change the joint angles of an attached branch and its symmetry peers.</summary>
    public PartEdit Rotate(int i, PartAngles angles) => Modify(i, null, angles);

    private PartEdit Modify(int i, int? steps, PartAngles? angles)
    {
        if (Holding) return PartEdit.Holding;
        if (!Has(i)) return PartEdit.UnknownPart;
        if (angles != null && i == 0) return PartEdit.Root;
        if (steps is int length && (Tree.Resolved[i].Definition.Length == null ||
            !Tree.Resolved[i].Definition.Allows(length))) return PartEdit.BadLength;
        var link = _current.Links[i];
        var updated = Tree;
        Skipped = 0;
        foreach (int index in Members(i))
        {
            var result = ChangeMember(i, index, link, steps, angles, ref updated);
            if (result == PartEdit.Done || result == PartEdit.Unchanged) continue;
            if (index == i) return result;
            Skipped++;
        }
        return Commit(_current with { Tree = updated });
    }

    private PartEdit ChangeMember(int leader, int i, Link link, int? steps, PartAngles? angles, ref PartTree updated)
    {
        var p = updated.Parts[i];
        var changed = p;
        if (angles is PartAngles turn)
        {
            var parent = updated.Resolved[p.Parent];
            var node = parent.Node(parent.Definition.Index(p.Join.On));
            if (i != leader)
            {
                var from = updated.Parts[leader];
                int ordinal = (_current.Links[i].Ordinal - link.Ordinal + link.Mode.Count) % link.Mode.Count;
                var transform = new Transform(link.Mode, updated.Poses[from.Parent], ordinal);
                var joint = updated.Poses[p.Parent].Compose(node.Frame(p.Join.U, p.Join.V));
                var child = updated.Resolved[i];
                if (p.Join.Using == null || !Angles(joint, transform.Pose(updated.Poses[leader]),
                    child.Node(child.Definition.Index(p.Join.Using)).Frame(), out turn)) return PartEdit.BadRotation;
            }
            changed = p with { Join = p.Join with { Angles = turn } };
            var reason = PartRules.Fit(node, changed.Join, updated.Resolved[i], null, false, updated.Poses[p.Parent], out _);
            if (reason != PartEdit.Done) return reason;
        }
        else changed = p with { Steps = steps!.Value };
        if (changed == p) return PartEdit.Unchanged;
        var parts = updated.Parts.ToArray();
        parts[i] = changed;
        if (!PartRules.TryCreate(Catalog, parts, out var tree, out _)) return PartEdit.Limit;
        if (Intersects(tree!, i)) return PartEdit.Collides;
        updated = tree!;
        return PartEdit.Done;
    }

    private static bool Intersects(PartTree tree, int start)
    {
        var site = new Site(tree);
        int end = start + tree.Branch(start).Length;
        for (int i = start; i < end; i++)
        {
            var p = tree.Parts[i];
            var node = default(PartNode);
            var joint = default(PartPose);
            if (i != 0)
            {
                var parent = tree.Resolved[p.Parent];
                node = parent.Node(parent.Definition.Index(p.Join.On));
                joint = tree.Poses[p.Parent].Compose(node.Frame(p.Join.U, p.Join.V));
            }
            var (first, last) = site.Collision.Of(i);
            for (int j = first; j < last; j++)
                if (site.Blocked(site.Collision.Boxes[j], i, p.Parent, node.Kind, joint, p.Join.Angles)) return true;
        }
        return false;
    }

    /// <summary>Swap variants of a role at the same size. Branches losing their interface are parked.</summary>
    public PartEdit Replace(int i, string type) => !Has(i) ? PartEdit.UnknownPart : ReplaceParts(Members(i), type);

    /// <summary>Replace the selection atomically, at each part's current size.</summary>
    public PartEdit ReplaceSelected(string type) => ReplaceParts(Selected(), type);

    private PartEdit ReplaceParts(int[] indices, string type)
    {
        if (Holding) return PartEdit.Holding;
        if (indices.Length == 0) return PartEdit.Empty;
        var parts = Tree.Parts.ToArray();
        var remove = new bool[parts.Length];
        var loose = new List<Loose>(_current.Loose);
        Skipped = 0;
        foreach (int i in indices)
        {
            int id = Catalog.Index(type, parts[i].Size);
            if (id < 0) return PartEdit.UnknownPart;
            var def = Catalog.Parts[id];
            if (def.Role != Tree.Resolved[i].Definition.Role) return PartEdit.WrongRole;
            if (!def.Allows(parts[i].Steps)) return PartEdit.BadLength;
            if (def.Handed && _current.Links[i].Mode.Plane != MirrorAxes.None) return PartEdit.BadSymmetry;
            parts[i] = parts[i] with { Type = type };
            int end = i + Tree.Branch(i).Length;
            for (int j = i + 1; j < end; j += Tree.Branch(j).Length)
                if (def.Index(parts[j].Join.On) < 0) remove[j] = true;
        }
        for (int i = 1; i < parts.Length; i++)
        {
            if (!remove[i]) continue;
            loose.Add(new(new([Extract(i)], default), Tree.Poses[i]));
            i += Tree.Branch(i).Length - 1;
        }
        var kept = Without(remove);
        int next = 0;
        for (int i = 0; i < parts.Length;)
        {
            if (remove[i]) { i += Tree.Branch(i).Length; continue; }
            parts[next] = parts[i] with { Parent = kept.Tree.Parts[next].Parent };
            next++;
            i++;
        }
        if (!PartRules.TryCreate(Catalog, parts.AsSpan(0, next), out var tree, out _)) return PartEdit.InvalidBranch;
        // A variant that changes the kind of a retained node could reorder siblings and invalidate group links.
        if (!tree!.Parts.SequenceEqual(parts.AsSpan(0, next))) return PartEdit.InvalidBranch;
        if (Intersects(tree, 0)) return PartEdit.Collides;
        return Commit(kept with { Tree = tree, Loose = loose.Count == LooseCount ? _current.Loose : loose.ToArray() });
    }
}
