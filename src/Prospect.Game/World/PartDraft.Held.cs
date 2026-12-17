using System.Numerics;

namespace Prospect.Game.World;

public sealed partial class PartDraft
{
    // A branch off the ship, root detached. The choices never change; the poses and solids belong to whoever holds
    // it, so a drag works on twins and history never sees them move.
    private sealed class Branch
    {
        internal readonly PartInstance[] Parts;
        internal readonly Link[] Links;
        internal readonly ResolvedPart[] Resolved;
        internal readonly PartPose[] Poses;
        internal readonly HullCollider[] Solids;
        internal readonly int Depth;
        internal Vector3 Low, High;
        // Faces of the root that hold its children, and so cannot join it to a parent.
        private readonly HashSet<string> _used = new(StringComparer.Ordinal);

        internal Branch(PartCatalog catalog, PartInstance[] parts, Link[] links)
        {
            Parts = parts;
            Links = links;
            Resolved = new ResolvedPart[parts.Length];
            Poses = new PartPose[parts.Length];
            int[] depth = new int[parts.Length];
            int boxes = 0;
            for (int i = 0; i < parts.Length; i++)
            {
                var p = parts[i];
                if (p.Parent == 0) _used.Add(p.Join.On!);
                Resolved[i] = catalog.Parts[catalog.Index(p.Type, p.Size)].Resolve(p.Steps);
                boxes += Resolved[i].Definition.Boxes.Length;
                depth[i] = i == 0 ? 1 : 1 + depth[p.Parent];
                Depth = Math.Max(Depth, depth[i]);
            }
            Solids = new HullCollider[boxes];
        }

        private Branch(Branch from, Link[] links)
        {
            (Parts, Links, Resolved, Depth, _used) = (from.Parts, links, from.Resolved, from.Depth, from._used);
            Poses = [.. from.Poses];
            Solids = new HullCollider[from.Solids.Length];
        }

        // The same branch in the same place, with poses of its own.
        internal Branch Twin(Link[]? links = null) => new(this, links ?? Links);

        // Through the rule that admits a ship, so a placed branch stands exactly where its ghost did.
        internal bool Place(in PartPose root)
        {
            Poses[0] = root;
            bool sound = true;
            for (int i = 1; i < Parts.Length; i++)
            {
                var p = Parts[i];
                var parent = Resolved[p.Parent];
                int on = parent.Definition.Index(p.Join.On);
                if (on < 0) return false;
                sound &= PartRules.Fit(parent.Node(on), p.Join, Resolved[i], null, false, Poses[p.Parent], out Poses[i]) == PartEdit.Done;
            }
            return sound;
        }

        internal void Expand()
        {
            Low = new(float.PositiveInfinity);
            High = new(float.NegativeInfinity);
            int next = 0;
            for (int i = 0; i < Parts.Length; i++)
                next += HullCollider.Expand(Resolved[i], Poses[i], i, Solids.AsSpan(next));
            foreach (ref readonly var box in Solids.AsSpan())
            {
                var extent = PartFrame.Bounds(box.Half, box.Orientation);
                Low = Vector3.Min(Low, box.Center - extent);
                High = Vector3.Max(High, box.Center + extent);
            }
        }

        internal bool Meets(Branch other)
        {
            if (Low.X > other.High.X || Low.Y > other.High.Y || Low.Z > other.High.Z ||
                High.X < other.Low.X || High.Y < other.Low.Y || High.Z < other.Low.Z) return false;
            foreach (ref readonly var a in Solids.AsSpan())
                foreach (ref readonly var b in other.Solids.AsSpan())
                    if (Overlap(a, b)) return true;
            return false;
        }

        internal bool Free(int face) => Resolved[0].Definition.Nodes[face].Kind == PartJoin.Stack &&
            !_used.Contains(Resolved[0].Definition.Nodes[face].Id);

        // The wanted face when it can meet this node, otherwise the first that can, otherwise the wanted one again:
        // the refusal then names what the player asked for.
        internal string? Face(in PartNode node, string? wanted, out bool meets)
        {
            var root = Resolved[0].Definition;
            meets = node.Kind == PartJoin.Slot && PartRules.Joins(node, root, -1, null) == PartEdit.Done;
            if (node.Kind == PartJoin.Slot) return null;
            string? first = null;
            for (int i = 0; i < root.Nodes.Length; i++)
            {
                if (!Free(i) || PartRules.Joins(node, root, i, null) != PartEdit.Done) continue;
                meets = true;
                if (root.Nodes[i].Id == wanted) return wanted;
                first ??= root.Nodes[i].Id;
            }
            return first ?? wanted;
        }
    }

    // What is taken up or parked together. The leading member comes first. Axis is what a radial group turns about
    // while nothing is under the pointer. Every member stands at its own pose.
    private sealed record Bundle(Branch[] Members, PartSymmetry Mode, int Up, PartPose Axis, PartAngles Angles, string? Face);

    private sealed class Placement(Branch branch, int ordinal, bool real, bool possible)
    {
        internal readonly Branch Branch = branch;
        internal readonly int Ordinal = ordinal;
        // A member that came off the ship, as against a copy that exists only once it is placed.
        internal readonly bool Real = real;
        internal readonly bool Possible = possible;
        internal PartEdit Result;
        internal int Parent;
        internal PartAttachment Join;
    }

    private sealed class Drag
    {
        internal required Bundle Own;
        internal required PartSymmetry Mode;
        internal int Up => Regroups ? Own.Up : 1;
        internal required PartAngles Angles;
        internal required string? Face;
        // The joint attitude at which the wanted face and angles give the attitude the branch was taken up in.
        internal required PartPose Home;
        internal Placement[] Copies = [], Plan = [];
        internal int Planned;
        // The members that came along move as themselves until the player asks for another symmetry.
        internal bool Regroups => Own.Members.Length > 1 && Mode == Own.Mode;
    }

    private Drag? _held;
    private Branch? _copy;
    private PartAttachment _copyJoin;

    /// <summary>Start a drag from the palette. The branch waits at the command pivot for the first Snap.</summary>
    public PartEdit Hold(string type, string size, int steps = 0)
    {
        if (Busy) return PartEdit.Holding;
        int id = Catalog.Index(type, size);
        if (id < 0) return PartEdit.UnknownPart;
        if (!Catalog.Parts[id].Allows(steps)) return PartEdit.BadLength;
        Take(new Branch(Catalog, [new(type, size, steps)], Fresh(1)), default);
        return PartEdit.Done;
    }

    /// <summary>Copy a branch without removing it. Pasted copies start independent of the originals.</summary>
    public PartEdit Copy(int i)
    {
        if (!Has(i)) return PartEdit.UnknownPart;
        if (i == 0) return PartEdit.Root;
        _copy = Extract(Tree.Parts, i, new bool[Count]);
        _copyJoin = Tree.Parts[i].Join;
        return PartEdit.Done;
    }

    /// <summary>Start a drag from the clipboard.</summary>
    public PartEdit Paste()
    {
        if (Busy) return PartEdit.Holding;
        if (_copy == null) return PartEdit.Empty;
        Take(new Branch(Catalog, _copy.Parts, Fresh(_copy.Parts.Length)), _copyJoin);
        return PartEdit.Done;
    }

    // A single branch in the attitude its join would have on an upright joint.
    private void Take(Branch branch, PartAttachment join)
    {
        var upright = PartPose.Frame(default, default);
        string? face = ValidFace(branch, join.Using);
        branch.Place(upright.Mate(join.Angles, Socket(branch, face)));
        Start(new([branch], default, 1, upright, join.Angles, face), _current);
    }

    private void Start(Bundle own, Revision rest)
    {
        var root = own.Members[0];
        string? face = ValidFace(root, own.Face);
        _held = new()
        {
            Own = own with { Members = Array.ConvertAll(own.Members, m => m.Twin()) },
            Mode = own.Mode,
            Angles = own.Angles,
            Face = face,
            Home = root.Poses[0].Unmate(own.Angles, Socket(root, face))
        };
        Arrange();
        Plan(new(PartEdit.Miss, -1, default, root.Poses[0], root.Poses[0]));
        Show(rest);
    }

    // Stored faces can become occupied or disappear after a variant swap; fall back to the next free stack face.
    private static string? ValidFace(Branch branch, string? face)
    {
        int i = branch.Resolved[0].Definition.Index(face);
        return i >= 0 && branch.Free(i) ? face : NextFace(branch, null, default);
    }

    // A part without a stack face only fits a slot, which takes it as if by a face at its pivot.
    private static PartPose Socket(Branch branch, string? face)
    {
        int i = branch.Resolved[0].Definition.Index(face);
        return i < 0 ? PartPose.Frame(default, new(Y: 180)) : branch.Resolved[0].Node(i).Frame();
    }

    /// <summary>Detach a branch and its linked copies until Drop, Park, Discard or Cancel. It keeps its face and angles.</summary>
    public PartEdit Grab(int i)
    {
        if (Busy) return PartEdit.Holding;
        if (!Has(i)) return PartEdit.UnknownPart;
        if (i == 0) return PartEdit.Root;
        var members = Members(i);
        var cut = new bool[Count];
        foreach (int j in members) cut[j] = true;
        var link = _current.Links[i];
        var join = Tree.Parts[i].Join;
        Bundle own = new(Array.ConvertAll(members, j => Extract(Tree.Parts, j, cut)), link.Mode, link.Up,
            Tree.Poses[Ancestor(Tree.Parts[i].Parent, link.Up - 1)], join.Angles, join.Using);
        _before = _current;
        Start(own, Without(cut));
        return PartEdit.Done;
    }

    /// <summary>Put the held branches or the part being adjusted back exactly as they were, selection included.</summary>
    public void Cancel()
    {
        var before = _before;
        _held = null;
        _before = null;
        _adjusted = 0;
        if (before != null) Show(before);
    }

    /// <summary>Throw away what is held, as one undo step when it came off the ship or the workspace.</summary>
    public PartEdit Discard()
    {
        if (_held == null) return PartEdit.Empty;
        Skipped = 0;
        return Commit(_current);
    }

    /// <summary>The symmetry what is held will be placed with. A grabbed group starts with its own, anything else without.</summary>
    public PartSymmetry HeldSymmetry => _held?.Mode ?? default;

    /// <summary>
    /// Another symmetry makes new copies from the leader. Its former peers will be parked unless the player
    /// returns to the original setting.
    /// </summary>
    public PartEdit SetSymmetry(PartSymmetry mode)
    {
        if (_held == null) return PartEdit.Empty;
        if (mode.Count == 0) return PartEdit.BadSymmetry;
        if (mode == _held.Mode) return PartEdit.Unchanged;
        _held.Mode = mode;
        Arrange();
        Repeat();
        return PartEdit.Done;
    }

    /// <summary>The turn the player wants. A joint takes the part of it that it allows; a ghost in space shows all of it.</summary>
    public PartAngles HeldAngles
    {
        get => _held?.Angles ?? default;
        set
        {
            var angles = value.Turned();
            if (_held == null || _held.Angles == angles) return;
            _held.Angles = angles;
            Repeat();
        }
    }

    /// <summary>The face the player wants to attach by. Another one is used only where this one cannot meet the node.</summary>
    public string? HeldFace => _held?.Face;

    /// <summary>Choose the face to attach by, from the stack faces that hold no child.</summary>
    public PartEdit SetFace(string face)
    {
        if (_held == null) return PartEdit.Empty;
        var root = _held.Own.Members[0];
        int i = root.Resolved[0].Definition.Index(face);
        if (i < 0 || !root.Free(i)) return PartEdit.UnknownNode;
        _held.Face = face;
        Repeat();
        return PartEdit.Done;
    }

    /// <summary>Attach by the next free face, of those that can meet the node the ghost is on.</summary>
    public string? CycleFace()
    {
        if (_held == null) return null;
        var node = _previous.Join.Using != null && !Alien(_previous.Result) ? PreviousNode() : default;
        var from = node.Id != null ? _previous.Join.Using : _held.Face;
        _held.Face = NextFace(_held.Own.Members[0], from, node);
        Repeat();
        return _held.Face;
    }

    private static string? NextFace(Branch branch, string? from, in PartNode node)
    {
        var root = branch.Resolved[0].Definition;
        int start = root.Index(from);
        for (int i = 1; i <= root.Nodes.Length; i++)
        {
            int k = (start + i) % root.Nodes.Length;
            if (branch.Free(k) && (node.Id == null || PartRules.Joins(node, root, k, null) == PartEdit.Done)) return root.Nodes[k].Id;
        }
        return from;
    }

    /// <summary>Change the length of the held branch's root, its children moving with the end anchors.</summary>
    public PartEdit ResizeHeld(int steps)
    {
        if (_held == null) return PartEdit.Empty;
        foreach (var member in _held.Own.Members)
        {
            var def = member.Resolved[0].Definition;
            if (def.Length == null || !def.Allows(steps)) return PartEdit.BadLength;
        }
        return Reshape(p => p with { Steps = steps });
    }

    /// <summary>Swap the variant of the held branch's root. Refused when a child would lose its interface.</summary>
    public PartEdit ReplaceHeld(string type)
    {
        if (_held == null) return PartEdit.Empty;
        var root = _held.Own.Members[0].Parts[0];
        int id = Catalog.Index(type, root.Size);
        if (id < 0) return PartEdit.UnknownPart;
        var def = Catalog.Parts[id];
        if (def.Role != _held.Own.Members[0].Resolved[0].Definition.Role) return PartEdit.WrongRole;
        if (def.Handed && (_held.Mode.Plane != MirrorAxes.None || _held.Own.Mode.Plane != MirrorAxes.None))
            return PartEdit.BadSymmetry;
        foreach (var member in _held.Own.Members)
            if (!def.Allows(member.Parts[0].Steps)) return PartEdit.BadLength;
        return Reshape(p => p with { Type = type });
    }

    private PartEdit Reshape(Func<PartInstance, PartInstance> change)
    {
        var held = _held!;
        if (Array.TrueForAll(held.Own.Members, m => change(m.Parts[0]) == m.Parts[0])) return PartEdit.Unchanged;
        var members = new Branch[held.Own.Members.Length];
        for (int i = 0; i < members.Length; i++)
        {
            var old = held.Own.Members[i];
            PartInstance[] parts = [change(old.Parts[0]), .. old.Parts[1..]];
            members[i] = new(Catalog, parts, old.Links);
            var reason = Sound(members[i], old.Poses[0]);
            if (reason != PartEdit.Done) return reason;
        }
        held.Own = held.Own with { Members = members };
        held.Face = ValidFace(members[0], held.Face);
        Arrange();
        Repeat();
        return PartEdit.Done;
    }

    // Joins and solids inside a branch off the ship. Placing it only looks at what it meets there.
    private static PartEdit Sound(Branch branch, in PartPose pose)
    {
        if (!branch.Place(pose)) return PartEdit.InvalidBranch;
        branch.Expand();
        var solids = new BoxCollision(branch.Solids, true);
        var alive = new ulong[BlockSet.WordCount(branch.Parts.Length)];
        BlockSet.Fill(alive, branch.Parts.Length);
        return Clash(solids, alive, branch.Parts, branch.Resolved, branch.Poses, 0, branch.Parts.Length, out _, out _)
            ? PartEdit.Collides : PartEdit.Done;
    }

    // One copy an ordinal: the member that came along where there is one, otherwise made from the leading branch.
    private void Arrange()
    {
        var held = _held!;
        var lead = held.Own.Members[0];
        int count = held.Mode.Count;
        held.Copies = new Placement[count];
        held.Plan = new Placement[count];
        held.Copies[0] = new(lead, 0, true, true);
        var made = count == 1 || held.Mode.Plane == MirrorAxes.None ? lead : Mirrored(lead);
        for (int i = 1; i < count; i++)
        {
            var real = !held.Regroups ? null :
                held.Own.Members.FirstOrDefault(m => (m.Links[0].Ordinal - lead.Links[0].Ordinal + count) % count == i);
            held.Copies[i] = new(real ?? (made ?? lead).Twin(), i, real != null, real != null || made != null);
        }
    }

    private PartSnap _previous = new(PartEdit.Miss, -1, default, default, default);

    private PartNode PreviousNode()
    {
        if (!Has(_previous.Parent)) return default;
        var parent = Tree.Resolved[_previous.Parent];
        int index = parent.Definition.Index(_previous.Join.On);
        return index < 0 ? default : parent.Node(index);
    }

    // What is held has changed under a pointer that has not moved.
    private void Repeat()
    {
        var node = PreviousNode();
        if (node.Id != null) Check(_previous.Parent, Wanted(node, _previous.Join.U, _previous.Join.V));
        else Plan(Loosely(_previous.Pose.Origin));
    }

    // Away from every joint the branch keeps the attitude it was taken up in, turned as the player wants.
    private PartSnap Loosely(Double3 pivot)
    {
        var held = _held!;
        var pose = held.Home.Mate(held.Angles, Socket(held.Own.Members[0], held.Face)) with { Origin = pivot };
        return new(PartEdit.Miss, -1, default, pose, pose);
    }

    private static bool Same(in PartPose a, in PartPose b) => SamePoint(a.Origin, b.Origin) && Near(a.Z, b.Z);

    private static bool SameJoint(int pa, in PartAttachment a, int pb, in PartAttachment b) =>
        pa == pb && a.On == b.On && a.U == b.U && a.V == b.V;

    private static bool Claimed(Drag held, int parent, in PartAttachment join)
    {
        for (int j = 0; j < held.Planned - 1; j++)
        {
            var prior = held.Plan[j];
            if (prior.Result == PartEdit.Done && SameJoint(parent, join, prior.Parent, prior.Join)) return true;
        }
        return false;
    }

    // Snap, Check and Drop use the same plan. A new copy on the leading joint or in the leading part's
    // own place is no copy. A real peer there needs a pose for parking and a refusal of its own.
    private PartSnap Plan(PartSnap lead)
    {
        var held = _held!;
        var first = held.Copies[0];
        first.Branch.Place(lead.Pose);
        (first.Result, first.Parent, first.Join) = (lead.Result, lead.Parent, lead.Join);
        held.Plan[0] = first;
        held.Planned = 1;
        _previous = lead;
        if (held.Copies.Length == 1) return lead;

        bool placing = lead.Result == PartEdit.Done;
        int axis = (uint)lead.Parent < (uint)Count ? Ancestor(lead.Parent, held.Up - 1) : -1;
        var on = default(PartNode);
        var onFrame = default(PartPose);
        int parts = 0, boxes = 0;
        if (placing)
        {
            var parent = Tree.Resolved[lead.Parent];
            on = parent.Node(parent.Definition.Index(lead.Join.On));
            onFrame = Tree.Poses[lead.Parent].Compose(on.Frame());
            first.Branch.Expand();
            parts = first.Branch.Parts.Length;
            boxes = first.Branch.Solids.Length;
        }
        for (int i = 1; i < held.Copies.Length; i++)
        {
            var copy = held.Copies[i];
            Transform transform = new(held.Mode, axis < 0 ? held.Own.Axis : Tree.Poses[axis], i);
            var joint = transform.Pose(lead.Joint);
            var desired = transform.Pose(lead.Pose);
            bool coincides = Same(joint, lead.Joint) || Same(desired, lead.Pose);
            if (coincides && !copy.Real) continue;
            held.Plan[held.Planned++] = copy;
            copy.Join = default;
            copy.Result = !placing ? lead.Result : coincides ? PartEdit.Taken : copy.Possible ? PartEdit.Miss : PartEdit.BadSymmetry;
            if (copy.Result == PartEdit.Miss && placing)
                Find(copy, lead.Parent, on, transform.Pose(onFrame), joint, desired, lead.Join.Using, axis, parts, boxes);
            if (copy.Result == PartEdit.Done)
            {
                for (int j = 0; j < held.Planned - 1; j++)
                {
                    var prior = held.Plan[j];
                    if (prior.Result != PartEdit.Done) continue;
                    // Reject a second claim on the same joint here so ghosts and Drop agree.
                    if (SameJoint(copy.Parent, copy.Join, prior.Parent, prior.Join)) { copy.Result = PartEdit.Taken; break; }
                    if (copy.Branch.Meets(prior.Branch)) copy.Result = PartEdit.Collides;
                }
            }
            else if (copy.Join.On == null) copy.Branch.Place(desired);
            if (copy.Result != PartEdit.Done) continue;
            parts += copy.Branch.Parts.Length;
            boxes += copy.Branch.Solids.Length;
        }
        return lead;
    }

    // Only the ship is searched, never an earlier copy, so no copy can hang on another.
    // Among nodes within tolerance the nearest wins so nodes 1 or 2 mm apart are not mixed up.
    private void Find(Placement copy, int leadParent, in PartNode on, in PartPose sourceFrame, in PartPose joint,
        in PartPose desired, string? face, int axis, int parts, int boxes)
    {
        var held = _held!;
        double best = double.PositiveInfinity;
        int bestParent = -1, ties = 0;
        PartAttachment bestJoin = default;
        foreach (ref readonly var target in _current.Site.Targets.AsSpan())
        {
            if (target.Node.Kind != on.Kind || target.Node.Size != on.Size ||
                held.Mode.Radial != 0 && Ancestor(target.Parent, held.Up - 1) != axis) continue;
            PartPose? source = target.Parent != leadParent || target.Node.Id != on.Id ? sourceFrame : null;
            if (!Match(target.Node, target.Frame, joint, desired, copy.Branch.Resolved[0], face, out var join, out double distance, source))
                continue;
            if (distance < best - 1e-9)
            {
                best = distance;
                bestParent = target.Parent;
                bestJoin = join;
                ties = 1;
            }
            else if (distance <= best + 1e-9) ties++;
        }
        if (bestParent < 0) return;
        if (ties > 1)
        {
            // On an exact distance tie, prefer an unclaimed joint that fits.
            foreach (ref readonly var target in _current.Site.Targets.AsSpan())
            {
                if (target.Node.Kind != on.Kind || target.Node.Size != on.Size ||
                    held.Mode.Radial != 0 && Ancestor(target.Parent, held.Up - 1) != axis) continue;
                PartPose? source = target.Parent != leadParent || target.Node.Id != on.Id ? sourceFrame : null;
                if (!Match(target.Node, target.Frame, joint, desired, copy.Branch.Resolved[0], face, out var join, out double distance, source) ||
                    Math.Abs(distance - best) > 1e-9) continue;
                var result = _current.Site.Check(copy.Branch, target.Parent, join, parts, boxes).Result;
                if (result == PartEdit.Done && !Claimed(held, target.Parent, join))
                {
                    copy.Result = result;
                    (copy.Parent, copy.Join) = (target.Parent, join);
                    return;
                }
            }
        }
        copy.Result = _current.Site.Check(copy.Branch, bestParent, bestJoin, parts, boxes).Result;
        (copy.Parent, copy.Join) = (bestParent, bestJoin);
    }

    private int Ancestor(int i, int up)
    {
        for (; up > 0 && i > 0; up--) i = Tree.Parts[i].Parent;
        return i;
    }

    /// <summary>
    /// The copies to draw of what is held, the leading branch first. Every part of every copy always has a pose: at
    /// its joint, at the joint that refuses it, or in space.
    /// </summary>
    public int GhostCount => _held?.Planned ?? 0;

    /// <summary>What Drop would do with a copy. No copy is placed while the leading one is refused.</summary>
    public PartEdit GhostResult(int copy = 0) => Ghost(copy).Result;

    /// <summary>A held copy's parts in preorder, its root first.</summary>
    public ReadOnlySpan<ResolvedPart> GhostParts(int copy = 0) => Ghost(copy).Branch.Resolved;

    /// <summary>The pose of each of a held copy's parts in command space.</summary>
    public ReadOnlySpan<PartPose> GhostPoses(int copy = 0) => Ghost(copy).Branch.Poses;

    private Placement Ghost(int copy) => copy < GhostCount ? _held!.Plan[copy] : throw new ArgumentOutOfRangeException(nameof(copy));

    /// <summary>
    /// Place what is held, with the copies Check shows for this join. Copies that do not fit are counted in Skipped;
    /// those that came off the ship are parked where they were wanted. Like Check, even a refused Drop
    /// moves the ghosts to the requested joint.
    /// </summary>
    public PartEdit Drop(int parent, PartAttachment join)
    {
        if (_held is not { } held) return PartEdit.Empty;
        var lead = Check(parent, join);
        if (lead.Result != PartEdit.Done) return lead.Result;
        var parts = new List<PartInstance>(Tree.Parts.ToArray());
        var links = new List<Link>(_current.Links);
        var loose = new List<Bundle>(_current.Loose);
        var placed = Relink(held);
        int skipped = 0;
        for (int i = 0; i < held.Planned; i++)
        {
            var copy = held.Plan[i];
            if (copy.Result != PartEdit.Done) { skipped++; continue; }
            int at = parts.Count;
            foreach (var p in copy.Branch.Parts)
                parts.Add(p.Parent < 0 ? p with { Parent = copy.Parent, Join = copy.Join } : p with { Parent = at + p.Parent });
            links.AddRange(placed[i - skipped]);
        }
        // Only a real member with a place of its own leaves the hand for the ship.
        foreach (var peer in held.Own.Members.Skip(1))
        {
            var copy = Array.Find(held.Copies, c => c.Branch == peer);
            if (copy?.Result == PartEdit.Done) continue;
            loose.Add(Alone(peer, held.Own.Mode, lead.Join, copy?.Join ?? default));
            if (copy == null) skipped++;
        }
        // All of the plan or nothing. Only a catalogue whose file size binds before its part count ends here.
        if (Build(parts, links, loose.Count == LooseCount ? _current.Loose : loose.ToArray()) is not { } next) return PartEdit.Limit;
        Skipped = skipped;
        _placed = placed[0][0].Id;
        return Commit(next);
    }

    private Bundle Alone(Branch branch, PartSymmetry mode, PartAttachment lead, PartAttachment join)
    {
        var a = lead.Angles;
        if (mode.Plane != MirrorAxes.None) a = new PartAngles(a.X).Turned(y: -a.Y, z: -a.Z);
        return new(Settled([branch]), default, 1, PartPose.Frame(default, default),
            join.On == null ? a : join.Angles, join.On == null ? lead.Using : join.Using);
    }

    // Twins for the workspace, with only the groups that are whole among them.
    private Branch[] Settled(Branch[] branches, PartPose axis = default)
    {
        List<int> parents = [];
        foreach (var b in branches)
        {
            int at = parents.Count;
            foreach (var p in b.Parts) parents.Add(p.Parent < 0 ? -1 : at + p.Parent);
        }
        var links = Settle(parents.ToArray(), branches.SelectMany(b => b.Links).ToArray(),
            branches.SelectMany(b => b.Poses).ToArray(), axis).AsSpan();
        var result = new Branch[branches.Length];
        for (int i = 0; i < result.Length; i++)
        {
            result[i] = branches[i].Twin(links[..branches[i].Links.Length].ToArray());
            result[i].Expand();
            links = links[branches[i].Links.Length..];
        }
        return result;
    }

    /// <summary>
    /// Set what is held aside where its ghosts float, outside the exported ship. Members that came off the ship stay
    /// together; a copy that was never placed is not kept.
    /// </summary>
    public PartEdit Park()
    {
        if (_held is not { } held) return PartEdit.Empty;
        Skipped = 0;
        var own = held.Own;
        var axis = Has(_previous.Parent) ? Tree.Poses[Ancestor(_previous.Parent, own.Up - 1)] : own.Axis;
        var lead = own.Members[0];
        // With another mode active the original peers have no ghosts. Park them around the leader as before.
        if (!held.Regroups)
            foreach (var peer in own.Members.Skip(1))
            {
                int ordinal = (peer.Links[0].Ordinal - lead.Links[0].Ordinal + own.Mode.Count) % own.Mode.Count;
                peer.Place(new Transform(own.Mode, axis, ordinal).Pose(lead.Poses[0]));
            }
        var bundle = own with { Members = Settled(own.Members, axis), Axis = axis, Angles = held.Angles, Face = held.Face };
        return Commit(_current with { Loose = [.. _current.Loose, bundle] });
    }

    /// <summary>Number of parked assemblies. Draw these translucent.</summary>
    public int LooseCount => _current.Loose.Length;
    /// <summary>Number of branches parked together.</summary>
    public int LooseMembers(int index) => _current.Loose[index].Members.Length;
    /// <summary>The parts of a parked branch in preorder.</summary>
    public ReadOnlySpan<ResolvedPart> LooseParts(int index, int member = 0) => _current.Loose[index].Members[member].Resolved;
    /// <summary>The pose of each part of a parked branch in command space.</summary>
    public ReadOnlySpan<PartPose> LoosePoses(int index, int member = 0) => _current.Loose[index].Members[member].Poses;

    /// <summary>Resume dragging a parked assembly, from where it stands.</summary>
    public PartEdit TakeLoose(int index)
    {
        if (Busy) return PartEdit.Holding;
        if ((uint)index >= LooseCount) return PartEdit.UnknownPart;
        _before = _current;
        Start(_current.Loose[index], WithoutLoose(index));
        return PartEdit.Done;
    }

    /// <summary>Throw away a parked assembly.</summary>
    public PartEdit DeleteLoose(int index)
    {
        if (Busy) return PartEdit.Holding;
        if ((uint)index >= LooseCount) return PartEdit.UnknownPart;
        Skipped = 0;
        return Commit(WithoutLoose(index));
    }

    private Revision WithoutLoose(int index) =>
        _current with { Loose = [.. _current.Loose[..index], .. _current.Loose[(index + 1)..]] };

    /// <summary>Place one palette item without a drag. A slot takes a join with no child face.</summary>
    public PartEdit Attach(int parent, PartAttachment join, string type, string size, int steps = 0, PartSymmetry symmetry = default)
    {
        var result = Hold(type, size, steps);
        if (result != PartEdit.Done) return result;
        result = SetSymmetry(symmetry);
        if (result is PartEdit.Done or PartEdit.Unchanged) result = Drop(parent, join);
        if (result is not (PartEdit.Done or PartEdit.Unchanged)) Cancel();
        return result;
    }
}
