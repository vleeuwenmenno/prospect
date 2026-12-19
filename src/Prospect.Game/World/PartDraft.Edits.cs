namespace Prospect.Game.World;

public sealed partial class PartDraft
{
    /// <summary>Delete a branch and its symmetry peers.</summary>
    public PartEdit Delete(int i) => !Has(i) ? PartEdit.UnknownPart : DeleteParts(Members(i));
    /// <summary>Delete the selection, including descendants and peers, once each.</summary>
    public PartEdit DeleteSelected() => DeleteParts(Selected());

    private PartEdit DeleteParts(int[] indices)
    {
        if (Busy) return PartEdit.Holding;
        if (indices.Length == 0) return PartEdit.Empty;
        if (indices.Contains(0)) return PartEdit.Root;
        var cut = new bool[Count];
        foreach (int i in indices) cut[i] = true;
        Skipped = 0;
        return Commit(Without(cut));
    }

    /// <summary>Change the number of procedural steps, moving all end anchors and their branches.</summary>
    public PartEdit Resize(int i, int steps) => Once(i, null, steps);

    /// <summary>Change the joint angles of an attached branch and its symmetry peers.</summary>
    public PartEdit Rotate(int i, PartAngles angles) => Once(i, angles, null);

    private PartEdit Once(int i, PartAngles? angles, int? steps)
    {
        if (Busy) return PartEdit.Holding;
        var result = Changed(i, angles, steps, null, null, out var next, out int skipped);
        if (result is not (PartEdit.Done or PartEdit.Unchanged)) return result;
        Skipped = skipped;
        return Commit(next);
    }

    /// <summary>Start turning, stretching or sliding a placed part under the pointer. End with EndAdjust or Cancel.</summary>
    public PartEdit BeginAdjust(int i)
    {
        if (Busy) return PartEdit.Holding;
        if (!Has(i)) return PartEdit.UnknownPart;
        _before = _current;
        _adjusted = _current.Links[i].Id;
        return PartEdit.Done;
    }

    /// <summary>
    /// Show the part and its peers with these figures, the rest as they were when the gesture began: nothing adds up
    /// between calls. Tree and everything read from it follow, with no history until the end. U and V are millimetres
    /// along the pad. A refused step leaves the last one that fitted.
    /// </summary>
    public PartEdit Adjust(PartAngles? angles = null, int? steps = null, int? u = null, int? v = null)
    {
        if (_adjusted == 0) return PartEdit.Empty;
        var shown = _current;
        _current = _before!;
        var result = Changed(Adjusting, angles, steps, u, v, out var next, out int skipped);
        _current = shown;
        if (result is not (PartEdit.Done or PartEdit.Unchanged)) return result;
        Skipped = skipped;
        Show(Settled(next));
        return result;
    }

    /// <summary>Slide in whole steps from the start of a gesture, stopping at the last step the foot fits.</summary>
    public PartEdit Slide(bool alongU, int distance, int step)
    {
        if (_adjusted == 0 || step <= 0) return PartEdit.Empty;
        var tree = _before!.Tree;
        int index = _before.Index(_adjusted);
        var part = tree.Parts[index];
        if (part.Parent < 0) return PartEdit.Root;
        var parent = tree.Resolved[part.Parent];
        var node = parent.Node(parent.Definition.TargetIndex(part.Join.On));
        if (node.Kind != PartJoin.Surface) return PartEdit.WrongKind;
        var join = part.Join;
        var child = tree.Resolved[index];
        if (node.FacePolicy != null)
        {
            var bounds = PartFaces.Limits(node, join.Angles, child, child.Definition.Index(join.Using));
            distance = alongU ? Math.Clamp(distance, bounds.MinU - join.U, bounds.MaxU - join.U)
                : Math.Clamp(distance, bounds.MinV - join.V, bounds.MaxV - join.V);
        }
        distance = distance / step * step;
        return alongU ? Adjust(u: join.U + distance) : Adjust(v: join.V + distance);
    }

    /// <summary>Keep what is shown, as one undo step. Unchanged when the part is back where it was.</summary>
    public PartEdit EndAdjust() => _adjusted == 0 ? PartEdit.Empty : Commit(_current);

    // The change on the leader and every peer at once, checked as the finished ship. A peer in the way stays behind;
    // the leader in the way refuses everything.
    private PartEdit Changed(int i, PartAngles? angles, int? steps, int? u, int? v, out Revision next, out int skipped)
    {
        next = _current;
        skipped = 0;
        if (!Has(i)) return PartEdit.UnknownPart;
        bool moves = angles != null || u != null || v != null;
        if (moves && i == 0) return PartEdit.Root;
        var definition = Tree.Resolved[i].Definition;
        if (steps is int length && (definition.Length == null || !definition.Allows(length))) return PartEdit.BadLength;

        var lead = Tree.Parts[i] with { Steps = steps ?? Tree.Parts[i].Steps };
        PartPose pose = default, joint = default, leadFrame = default;
        bool slides = false;
        if (moves)
        {
            var old = lead.Join;
            lead = lead with { Join = old with { Angles = angles ?? old.Angles, U = u ?? old.U, V = v ?? old.V } };
            slides = lead.Join.U != old.U || lead.Join.V != old.V;
            var parent = Tree.Resolved[lead.Parent];
            var node = parent.Node(parent.Definition.TargetIndex(old.On));
            var reason = PartRules.Fit(node, lead.Join, definition.Resolve(lead.Steps), null, false, Tree.Poses[lead.Parent], out pose);
            if (reason != PartEdit.Done) return reason;
            leadFrame = Tree.Poses[lead.Parent].Compose(node.Frame());
            joint = Tree.Poses[lead.Parent].Compose(node.Frame(lead.Join.U, lead.Join.V));
        }
        var link = _current.Links[i];
        List<(int Index, PartInstance Part)> changes = [];
        foreach (int peer in Members(i))
        {
            if (peer == i) continue;
            var p = Tree.Parts[peer];
            var part = Tree.Resolved[peer].Definition;
            bool follows = part.Allows(steps ?? p.Steps);
            if (follows) p = p with { Steps = steps ?? p.Steps };
            if (follows && moves)
            {
                Transform transform = new(link.Mode, Tree.Poses[Ancestor(i, link.Up)],
                    (_current.Links[peer].Ordinal - link.Ordinal + link.Mode.Count) % link.Mode.Count);
                var parent = Tree.Resolved[p.Parent];
                var node = parent.Node(parent.Definition.TargetIndex(p.Join.On));
                if (slides)
                {
                    PartPose? source = p.Parent != lead.Parent || p.Join.On != lead.Join.On ? transform.Pose(leadFrame) : null;
                    follows = Match(link.Mode, node, Tree.Poses[p.Parent].Compose(node.Frame()), transform.Pose(joint), transform.Pose(pose),
                        part.Resolve(p.Steps), p.Join.Using, out var join, out _, source);
                    p = p with { Join = join };
                }
                else
                {
                    // Pure rotation keeps each peer's millimetre coordinates so repeated rotations cannot creep.
                    var at = Tree.Poses[p.Parent].Compose(node.Frame(p.Join.U, p.Join.V));
                    follows = MatchPose(at, transform.Pose(joint), transform.Pose(pose), part.Resolve(p.Steps),
                        p.Join.Using, Slack(link.Mode), out var peerAngles, out _);
                    p = p with { Join = p.Join with { Angles = peerAngles } };
                }
                if (follows && node.FacePolicy != null)
                    follows = PartRules.Fit(node, p.Join, part.Resolve(p.Steps), null, false, Tree.Poses[p.Parent], out _) == PartEdit.Done;
                // To the millimetre where a part stands that does not move along.
                for (int k = 1; k < Count && follows; k++)
                    follows = !Joint(Tree.Parts[k], p) || _current.Links[k].Group == link.Group;
            }
            if (follows) changes.Add((peer, p));
            else skipped++;
        }
        changes.Add((i, lead));
        while (true)
        {
            var parts = new List<PartInstance>(Tree.Parts.ToArray());
            foreach (var (index, part) in changes) parts[index] = part;
            if (parts.SequenceEqual(Tree.Parts.ToArray())) return PartEdit.Unchanged;
            // A peer which stayed behind on the last pass may now occupy any of the moving joints.
            if (moves && changes.Any(c => parts.Count(p => Joint(p, c.Part)) > 1)) return PartEdit.Taken;
            if (Build(parts, [.. _current.Links], _current.Loose) is not { } built) return PartEdit.Limit;
            int blocked = -1;
            bool clash = false;
            for (int k = 0; k < changes.Count && !clash; k++)
            {
                int at = built.Index(_current.Links[changes[k].Index].Id);
                clash = built.Site.Clash(at, out int self, out int other);
                if (!clash) continue;
                // Whichever peer of the two branches it is, never the leader.
                blocked = changes.FindIndex(c =>
                {
                    int start = built.Index(_current.Links[c.Index].Id), end = start + built.Tree.Branch(start).Length;
                    return c.Index != i && (self >= start && self < end || other >= start && other < end);
                });
            }
            if (!clash)
            {
                next = built;
                return PartEdit.Done;
            }
            if (blocked < 0) return PartEdit.Collides;
            changes.RemoveAt(blocked);
            skipped++;
        }
    }

    private static bool Joint(in PartInstance a, in PartInstance b) => SameJoint(a.Parent, a.Join, b.Parent, b.Join);

    /// <summary>
    /// Choose for one of a placed part's options (<see cref="PartOption"/>), on its symmetry peers too: one undo
    /// step. Nothing moves, so nothing can collide. A peer that has no such option stays as it is and is counted
    /// in Skipped. Unchanged when the part and its peers already have the choice.
    /// </summary>
    public PartEdit SetOption(int i, string option, string choice)
    {
        if (Busy) return PartEdit.Holding;
        if (!Has(i)) return PartEdit.UnknownPart;
        if (!Offers(i, option, choice)) return PartEdit.UnknownOption;
        var parts = new List<PartInstance>(Tree.Parts.ToArray());
        int skipped = 0;
        foreach (int peer in Members(i))
        {
            if (Offers(peer, option, choice)) parts[peer] = parts[peer] with { Options = parts[peer].Options.With(option, choice) };
            else skipped++;
        }
        // The rules put the choices in their one form, so choosing what a part already has changes nothing.
        if (Build(parts, [.. _current.Links], _current.Loose) is not { } next) return PartEdit.Limit;
        Skipped = skipped;
        return Commit(next);
    }

    /// <summary>
    /// Choose for one option on every part of the ship that declares it (a skin for the whole ship): one undo step.
    /// A part without the option stays as it is and is not counted. Unchanged when every such part has the choice.
    /// </summary>
    public PartEdit SetOptionEverywhere(string option, string choice)
    {
        if (Busy) return PartEdit.Holding;
        var parts = new List<PartInstance>(Tree.Parts.ToArray());
        bool any = false;
        for (int i = 0; i < parts.Count; i++)
        {
            if (!Offers(i, option, choice)) continue;
            any = true;
            parts[i] = parts[i] with { Options = parts[i].Options.With(option, choice) };
        }
        if (!any) return PartEdit.UnknownOption;
        if (Build(parts, [.. _current.Links], _current.Loose) is not { } next) return PartEdit.Limit;
        Skipped = 0;
        return Commit(next);
    }

    /// <summary>What a placed part has for one of its options, or null for an option the part has not.</summary>
    public string? Option(int i, string option) => Has(i) ? Tree.Resolved[i].Chosen(option) : null;

    private bool Offers(int i, string option, string choice)
    {
        var definition = Tree.Resolved[i].Definition;
        int index = definition.Option(option);
        return index >= 0 && definition.Options[index].Index(choice) >= 0;
    }

    /// <summary>Swap variants of a role at the same size. Branches losing their interface are parked.</summary>
    public PartEdit Replace(int i, string type) => !Has(i) ? PartEdit.UnknownPart : ReplaceParts(Members(i), type);

    /// <summary>Replace the whole selection or nothing, at each part's current size, in branches that get parked too.</summary>
    public PartEdit ReplaceSelected(string type) => ReplaceParts(Selected(), type);

    private PartEdit ReplaceParts(int[] indices, string type)
    {
        if (Busy) return PartEdit.Holding;
        if (indices.Length == 0) return PartEdit.Empty;
        var parts = Tree.Parts.ToArray();
        var cut = new bool[parts.Length];
        foreach (int i in indices)
        {
            int id = Catalog.Index(type, parts[i].Size);
            if (id < 0) return PartEdit.UnknownPart;
            var def = Catalog.Parts[id];
            if (def.Role != Tree.Resolved[i].Definition.Role) return PartEdit.WrongRole;
            if (!def.Allows(parts[i].Steps)) return PartEdit.BadLength;
            if (def.Handed && _current.Links[i].Mode.Plane != MirrorAxes.None) return PartEdit.BadSymmetry;
            parts[i] = parts[i] with { Type = type, Options = def.Keep(parts[i].Options) };
            int end = i + Tree.Branch(i).Length;
            for (int j = i + 1; j < end; j += Tree.Branch(j).Length)
            {
                var join = parts[j].Join;
                int target = def.TargetIndex(join.On);
                if (target < 0) cut[j] = true;
                else if (target >= def.Nodes.Length)
                {
                    // A different variant can lose a face even if its box number still exists.
                    var face = def.Resolve(parts[i].Steps).Node(target);
                    cut[j] = PartRules.Fit(face, join, Tree.Resolved[j], null, false, Tree.Poses[i], out _) != PartEdit.Done;
                }
            }
        }
        var loose = new List<Bundle>(_current.Loose);
        for (int i = 1; i < parts.Length; i++)
        {
            if (!cut[i]) continue;
            var branch = Extract(parts, i, cut);
            var reason = Sound(branch, Tree.Poses[i]);
            if (reason != PartEdit.Done) return reason;
            loose.Add(new(Settled([branch]), default, 1, PartPose.Frame(default, default), parts[i].Join.Angles, parts[i].Join.Using));
        }
        var (kept, links) = Cut(parts, 0, cut);
        if (Build(kept, links, loose.Count == LooseCount ? _current.Loose : loose.ToArray()) is not { } next) return PartEdit.InvalidBranch;
        foreach (int i in indices)
            if (next.Index(_current.Links[i].Id) is >= 0 and var at && next.Site.Clash(at, out _, out _)) return PartEdit.Collides;
        Skipped = 0;
        return Commit(next);
    }
}
