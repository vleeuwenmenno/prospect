namespace Prospect.Game.World;

/// <summary>The single admission path for draft edits, design files and canonical bytes.</summary>
public static class PartRules
{
    private readonly record struct Place(int Parent, string Node, int U, int V);

    /// <summary>Checks a preorder tree and freezes it with canonical sibling order. Errors use input indices.</summary>
    public static bool TryCreate(PartCatalog catalog, ReadOnlySpan<PartInstance> input, out PartTree? tree, out string error)
    {
        tree = null;
        var limits = catalog.Limits;
        int count = input.Length;
        error = "Part count outside limits.";
        if (count < 1 || count > limits.MaxParts) return false;
        error = "Encoded tree exceeds byte limit.";
        if (PartBytes.Length(count) > limits.MaxBytes) return false;

        var parts = input.ToArray();
        var resolved = new ResolvedPart[count];
        var poses = new PartPose[count];
        var path = new int[count];
        var children = new List<int>?[count];
        var occupied = new HashSet<Place>();
        var layouts = new string?[count];
        int depth = 0, boxes = 0;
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
            resolved[i] = definition.Resolve(p.Steps);

            if (i == 0)
            {
                error = "Root must be an unattached cockpit or drone core.";
                if (p.Parent != -1 || p.Join != default || definition.Role is not ("cockpit" or "droneCore") ||
                    definition.Module != null) return false;
                poses[i] = PartPose.Frame(default, default);
            }
            else
            {
                // An ancestor popped from this path has closed its subtree and cannot gain another child.
                while (depth > 0 && path[depth - 1] != p.Parent) depth--;
                if (depth == 0)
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
            if (depth >= limits.MaxDepth)
            {
                error = $"Part {i}: tree too deep.";
                return false;
            }
            path[depth++] = i;
            if (!Within(resolved[i], poses[i], limits.MaxExtentMm / 1000d))
            {
                error = $"Part {i}: collision box beyond design extent.";
                return false;
            }
        }

        // Iterative traversal keeps hostile chains off the call stack. Occupancy makes the sort key unique.
        var order = new Stack<(int Index, int Parent)>();
        order.Push((0, -1));
        var sorted = new PartInstance[count];
        var geometry = new ResolvedPart[count];
        var frames = new PartPose[count];
        int next = 0;
        while (order.TryPop(out var entry))
        {
            int i = entry.Index;
            sorted[next] = parts[i] with { Parent = entry.Parent };
            geometry[next] = resolved[i];
            frames[next] = poses[i];
            if (children[i] is { } list)
            {
                var parent = resolved[i].Definition;
                list.Sort((a, b) => Compare(parent, parts[a].Join, parts[b].Join));
                for (int j = list.Count - 1; j >= 0; j--) order.Push((list[j], next));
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
        int kind = parent.Nodes[parent.Index(a.On)].Kind.CompareTo(parent.Nodes[parent.Index(b.On)].Kind);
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
        int on = parent.Definition.Index(join.On);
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

    // The pointer and final admission must agree on both the refusal and the resulting pose.
    internal static PartEdit Fit(in PartNode node, in PartAttachment join, in ResolvedPart child,
        string? layout, bool taken, in PartPose parent, out PartPose pose)
    {
        pose = default;
        if (!join.Angles.Valid || node.Kind == PartJoin.Slot && join.Angles != default ||
            node.Kind == PartJoin.Stack && (join.Angles.X != 0 || join.Angles.Y != 0)) return PartEdit.BadRotation;
        if (join.U < -node.HalfU || join.U > node.HalfU || join.V < -node.HalfV || join.V > node.HalfV)
            return PartEdit.Outside;
        if (taken) return PartEdit.Taken;
        if (node.Kind == PartJoin.Slot)
        {
            if (child.Definition.Module == null || join.Using != null) return PartEdit.WrongKind;
            if (child.Definition.Size != node.Size) return PartEdit.WrongClass;
            if (layout != null && layout != node.Size) return PartEdit.BayFull;
            pose = parent.Compose(node.Frame());
            return PartEdit.Done;
        }
        if (child.Definition.Module is { External: false }) return PartEdit.NeedsBay;
        int face = child.Definition.Index(join.Using);
        if (face < 0) return PartEdit.UnknownNode;
        var socket = child.Node(face);
        if (socket.Kind != PartJoin.Stack || node.Kind == PartJoin.Surface && !socket.OnSurface) return PartEdit.WrongKind;
        if (socket.Size != node.Size) return PartEdit.WrongClass;
        pose = parent.Compose(node.Frame(join.U, join.V)).Mate(join.Angles, socket.Frame());
        return PartEdit.Done;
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
