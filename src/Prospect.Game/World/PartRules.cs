namespace Prospect.Game.World;

/// <summary>The single admission path for draft edits, design files and canonical bytes.</summary>
public static class PartRules
{
    private readonly record struct Place(int Parent, string Node, int U, int V);

    /// <summary>Checks a preorder tree and freezes it with canonical sibling order. Errors use input indices.</summary>
    public static bool TryCreate(PartCatalog catalog, ReadOnlySpan<PartInstance> input, out PartTree? tree, out string error) =>
        TryCreate(catalog, input, true, out tree, out _, out error);

    // A file must be in preorder. An edit may append a branch anywhere after its parent, and learns from the order
    // (the input index of each canonical part) where its own data on a part has gone.
    internal static bool TryCreate(PartCatalog catalog, ReadOnlySpan<PartInstance> input, bool preorder,
        out PartTree? tree, out int[] order, out string error)
    {
        tree = null;
        order = [];
        var limits = catalog.Limits;
        int count = input.Length;
        error = "Part count outside limits.";
        if (count < 1 || count > limits.MaxParts) return false;
        error = "Encoded tree exceeds byte limit.";
        if (PartBytes.Length(count) > limits.MaxBytes) return false;

        var parts = input.ToArray();
        var resolved = new ResolvedPart[count];
        var poses = new PartPose[count];
        var depth = new int[count];
        var children = new List<int>?[count];
        var occupied = new HashSet<Place>();
        var layouts = new string?[count];
        int boxes = 0;
        for (int i = 0; i < count; i++)
        {
            var p = parts[i];
            int type = catalog.Index(p.Type, p.Size);
            if (type < 0)
            {
                error = $"Part {i}: unknown type or unsupported size.";
                return false;
            }
            var definition = catalog.Parts[type];
            if (!definition.Allows(p.Steps))
            {
                error = $"Part {i}: invalid length.";
                return false;
            }
            if (definition.Boxes.Length > limits.MaxBoxes - boxes)
            {
                error = $"Part {i}: too many collision boxes.";
                return false;
            }
            boxes += definition.Boxes.Length;
            if (!definition.TryChoose(p.Options, out uint chosen) || !definition.TryChoices(chosen, out var choices))
            {
                error = $"Part {i}: unknown option or choice.";
                return false;
            }
            // One form for the same choices: an option's first choice is never written down.
            if (choices != p.Options) parts[i] = p = p with { Options = choices };
            resolved[i] = definition.Resolve(p.Steps, chosen);

            if (i == 0)
            {
                error = "Root must be an unattached cockpit, drone core or craft part.";
                if (p.Parent != -1 || p.Join != default || definition.Role is not ("cockpit" or "droneCore") && !definition.Craft ||
                    definition.Module != null) return false;
                poses[i] = PartPose.Frame(default, default);
            }
            else
            {
                // Walking up from the part before closes each branch passed, which cannot gain another child.
                int ancestor = (uint)p.Parent >= (uint)i ? -1 : preorder ? i - 1 : p.Parent;
                while (ancestor >= 0 && ancestor != p.Parent) ancestor = parts[ancestor].Parent;
                if (ancestor < 0)
                {
                    error = $"Part {i}: missing parent, cycle or invalid preorder.";
                    return false;
                }
                (children[p.Parent] ??= []).Add(i);
                if (!TryJoin(i, p, resolved, poses, occupied, layouts, out var reason))
                {
                    error = $"Part {i}: {reason}";
                    return false;
                }
            }
            depth[i] = i == 0 ? 1 : depth[p.Parent] + 1;
            if (depth[i] > limits.MaxDepth)
            {
                error = $"Part {i}: tree too deep.";
                return false;
            }
            if (!Within(resolved[i], poses[i], limits.MaxExtentMm / 1000d))
            {
                error = $"Part {i}: collision box beyond design extent.";
                return false;
            }
        }

        // Iterative traversal keeps hostile chains off the call stack. Occupancy makes the sort key unique.
        var open = new Stack<(int Index, int Parent)>();
        open.Push((0, -1));
        order = new int[count];
        var sorted = new PartInstance[count];
        var geometry = new ResolvedPart[count];
        var frames = new PartPose[count];
        int next = 0;
        while (open.TryPop(out var entry))
        {
            int i = entry.Index;
            order[next] = i;
            sorted[next] = parts[i] with { Parent = entry.Parent };
            geometry[next] = resolved[i];
            frames[next] = poses[i];
            if (children[i] is { } list)
            {
                var parent = resolved[i].Definition;
                list.Sort((a, b) => Compare(parent, parts[a].Join, parts[b].Join));
                for (int j = list.Count - 1; j >= 0; j--) open.Push((list[j], next));
            }
            next++;
        }
        var result = new PartTree(catalog, sorted, geometry, frames, boxes);
        error = "Canonical design file too large.";
        if (PartBytes.ToJson(result).Length > limits.MaxJsonBytes) return false;
        tree = result;
        error = "";
        return true;
    }

    private static int Compare(PartDefinition parent, PartAttachment a, PartAttachment b)
    {
        int kind = Kind(a).CompareTo(Kind(b));
        PartJoin Kind(PartAttachment join) => parent.Index(join.On) is >= 0 and var n ? parent.Nodes[n].Kind : PartJoin.Surface;
        if (kind != 0) return kind;
        int node = string.CompareOrdinal(a.On, b.On);
        if (node != 0) return node;
        return a.U != b.U ? a.U.CompareTo(b.U) : a.V.CompareTo(b.V);
    }

    private static bool TryJoin(int i, PartInstance p, ResolvedPart[] resolved, PartPose[] poses,
        HashSet<Place> occupied, string?[] layouts, out string error)
    {
        var join = p.Join;
        var parent = resolved[p.Parent];
        var child = resolved[i];
        int on = parent.Definition.TargetIndex(join.On);
        error = "unknown parent interface.";
        if (on < 0) return false;
        var node = parent.Node(on);
        var result = Fit(node, join, child, layouts[p.Parent], !occupied.Add(new(p.Parent, node.Id, join.U, join.V)),
            poses[p.Parent], out poses[i]);
        error = result switch
        {
            PartEdit.Done => "",
            PartEdit.BadRotation => "rotation not allowed.",
            PartEdit.Outside => "coordinates outside attachment.",
            PartEdit.Taken => "attachment already occupied.",
            PartEdit.BayFull => "conflicting bay layouts.",
            PartEdit.NeedsPlate => "needs a seat plate.",
            PartEdit.NeedsBay => "module requires a bay.",
            PartEdit.UnknownNode => "unknown child face.",
            _ when node.Kind == PartJoin.Slot => "slot requires a matching module with no child face.",
            _ => "incompatible joining faces."
        };
        if (result != PartEdit.Done) return false;
        if (node.Kind == PartJoin.Slot) layouts[p.Parent] = p.Size;
        else occupied.Add(new(i, join.Using!, 0, 0));
        return true;
    }

    // Whether two interfaces can meet at all, before any question of place or turn. A slot takes no child face.
    internal static PartEdit Joins(in PartNode node, PartDefinition child, int face, string? layout)
    {
        if (node.Kind == PartJoin.Slot)
            return child.Module == null || face >= 0 ? PartEdit.WrongKind :
                child.Size != node.Size ? PartEdit.WrongClass :
                layout != null && layout != node.Size ? PartEdit.BayFull : PartEdit.Done;
        if (child.Module is { External: false }) return PartEdit.NeedsBay;
        if (face < 0) return PartEdit.UnknownNode;
        var socket = child.Nodes[face];
        if (socket.Kind != PartJoin.Stack || node.Kind == PartJoin.Surface && !socket.OnSurface) return PartEdit.WrongKind;
        return node.FacePolicy == null && socket.Size != node.Size ? PartEdit.WrongClass : PartEdit.Done;
    }

    // The pointer and final admission must agree on both the refusal and the resulting pose. The pose is also given
    // with a refusal, so the editor can show what is refused. It is all zero only where no two interfaces meet.
    internal static PartEdit Fit(in PartNode node, in PartAttachment join, in ResolvedPart child,
        string? layout, bool taken, in PartPose parent, out PartPose pose)
    {
        pose = default;
        if (!join.Angles.Valid) return PartEdit.BadRotation;
        bool slot = node.Kind == PartJoin.Slot;
        int face = child.Definition.Index(join.Using);
        if (slot) pose = parent.Compose(node.Frame());
        else if (face >= 0) pose = parent.Compose(node.Frame(join.U, join.V)).Mate(join.Angles, child.Node(face).Frame());
        if (slot && join.Angles != default || node.Kind == PartJoin.Stack && (join.Angles.X != 0 || join.Angles.Y != 0))
            return PartEdit.BadRotation;
        if (join.U < -node.HalfU || join.U > node.HalfU || join.V < -node.HalfV || join.V > node.HalfV)
            return PartEdit.Outside;
        var fit = slot && join.Using != null ? PartEdit.WrongKind : Joins(node, child.Definition, face, layout);
        if (fit == PartEdit.Done && node.PlatesOnly && !child.Definition.Plate) return PartEdit.NeedsPlate;
        if (fit == PartEdit.Done && node.FacePolicy != null)
        {
            if (node.FacePolicy == "none") return PartEdit.WrongKind;
            if (node.FacePolicy == "plates" && !child.Definition.Plate) return PartEdit.NeedsPlate;
            if (!PartFaces.Limits(node, join.Angles, child, face).Contains(join.U, join.V)) return PartEdit.Outside;
        }
        return fit == PartEdit.Done && taken ? PartEdit.Taken : fit;
    }

    internal static bool Within(ResolvedPart part, in PartPose pose, double limit)
    {
        for (int i = 0; i < part.Definition.Boxes.Length; i++)
        {
            var b = part.Box(i);
            for (int mask = 0; mask < 8; mask++)
            {
                var p = pose.Point(new PartPoint((mask & 1) == 0 ? b.Min.X : b.Max.X,
                    (mask & 2) == 0 ? b.Min.Y : b.Max.Y, (mask & 4) == 0 ? b.Min.Z : b.Max.Z).Metres);
                if (Math.Abs(p.X) > limit || Math.Abs(p.Y) > limit || Math.Abs(p.Z) > limit) return false;
            }
        }
        return true;
    }
}
