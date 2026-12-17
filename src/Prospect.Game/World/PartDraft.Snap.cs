using System.Numerics;

namespace Prospect.Game.World;

/// <summary>Nearest hidden box and its outward normal in command space.</summary>
public readonly record struct PartHit(int Part, int Box, Vector3 Point, Vector3 Normal, float Distance);

/// <summary>
/// A pair of interfaces, the joint frame and the pose of the held pivot in command space. Without a joint under the
/// pointer Parent is -1 and the pose is the one in space.
/// </summary>
public readonly record struct PartSnap(PartEdit Result, int Parent, PartAttachment Join, PartPose Joint, PartPose Pose);

/// <summary>An open node of a part, in command space. Frame Z points out of it.</summary>
public readonly record struct PartFreeNode(int Part, PartNode Node, PartPose Frame);

public sealed partial class PartDraft
{
    private readonly record struct Target(int Parent, PartNode Node, PartPose Frame, Vector3 Point, Vector3 Normal, bool Taken);

    // Everything worked out once for a frozen ship. Going back to a revision finds it still there.
    private sealed class Site
    {
        internal readonly PartTree Tree;
        internal readonly BoxCollision Collision;
        internal readonly ulong[] Alive;
        internal readonly Target[] Targets;
        internal readonly int[] Depth;
        internal readonly string?[] Layout;
        private readonly HashSet<(int, string, int, int)> _used = [];
        private Figures? _figures;

        internal Figures Figures => _figures ??= new(this);

        internal Site(PartTree tree)
        {
            Tree = tree;
            Collision = new(HullCollider.Expand(tree), true);
            Alive = new ulong[BlockSet.WordCount(tree.Parts.Length)];
            BlockSet.Fill(Alive, tree.Parts.Length);
            Depth = new int[tree.Parts.Length];
            Layout = new string?[Depth.Length];
            int count = 0;
            for (int i = 0; i < Depth.Length; i++)
            {
                var p = tree.Parts[i];
                count += tree.Resolved[i].Definition.Nodes.Length;
                Depth[i] = i == 0 ? 1 : Depth[p.Parent] + 1;
                if (i == 0) continue;
                _used.Add((p.Parent, p.Join.On!, p.Join.U, p.Join.V));
                if (p.Join.Using != null) _used.Add((i, p.Join.Using, 0, 0));
                else Layout[p.Parent] = p.Size;
            }
            Targets = new Target[count];
            int next = 0;
            for (int i = 0; i < Depth.Length; i++)
                for (int j = 0; j < tree.Resolved[i].Definition.Nodes.Length; j++)
                {
                    var node = tree.Resolved[i].Node(j);
                    var frame = tree.Poses[i].Compose(node.Frame());
                    // A pad holds many parts. A slot goes with the size its bay is laid out for.
                    bool taken = node.Kind != PartJoin.Surface && _used.Contains((i, node.Id, 0, 0)) ||
                        node.Kind == PartJoin.Slot && Layout[i] != null && Layout[i] != node.Size;
                    Targets[next++] = new(i, node, frame, frame.Origin.RelativeTo(default), frame.Z.RelativeTo(default), taken);
                }
        }

        // Poses and solids of the whole branch first, so a refusal can be shown. The pose is all zero where no two
        // interfaces meet. Parts and boxes are those of the copies placed in the same edit.
        internal PartSnap Check(Branch branch, int parent, PartAttachment join, int parts = 0, int boxes = 0)
        {
            PartSnap result = new(PartEdit.UnknownPart, parent, join, default, default);
            if ((uint)parent >= Depth.Length) return result;
            var part = Tree.Resolved[parent];
            int index = part.Definition.Index(join.On);
            if (index < 0) return result with { Result = PartEdit.UnknownNode };
            var node = part.Node(index);
            var reason = PartRules.Fit(node, join, branch.Resolved[0], Layout[parent],
                _used.Contains((parent, node.Id, join.U, join.V)), Tree.Poses[parent], out var pose);
            if (reason == PartEdit.Taken && node.Kind == PartJoin.Slot) reason = PartEdit.BayFull;
            var joint = Tree.Poses[parent].Compose(node.Frame(join.U, join.V));
            result = new(reason, parent, join, joint, pose);
            if (pose == default) return result;
            branch.Place(pose);
            if (reason != PartEdit.Done) return result;
            if (join.Using != null && !branch.Free(branch.Resolved[0].Definition.Index(join.Using))) return result with { Result = PartEdit.Taken };
            var limits = Tree.Catalog.Limits;
            int count = Tree.Parts.Length + branch.Parts.Length + parts;
            if (count > limits.MaxParts || PartBytes.Length(count) > limits.MaxBytes ||
                branch.Solids.Length + boxes > limits.MaxBoxes - Tree.BoxCount || Depth[parent] + branch.Depth > limits.MaxDepth)
                return result with { Result = PartEdit.Limit };
            for (int i = 0; i < branch.Parts.Length; i++)
                if (!PartRules.Within(branch.Resolved[i], branch.Poses[i], limits.MaxExtentMm / 1000d))
                    return result with { Result = PartEdit.Limit };
            branch.Expand();
            foreach (ref readonly var box in branch.Solids.AsSpan())
                if (Blocked(Collision, Alive, Tree.Parts, box, -1, box.Owner == 0 ? parent : -1, node.Kind, joint, join.Angles) >= 0)
                    return result with { Result = PartEdit.Collides };
            return result;
        }

        internal bool Clash(int start, out int self, out int other) =>
            PartDraft.Clash(Collision, Alive, Tree.Parts, Tree.Resolved, Tree.Poses, start, start + Tree.Branch(start).Length, out self, out other);
    }

    // The collision tree and SAT use floats. Ignore penetrations up to a tenth of a millimetre.
    private static bool Overlap(in HullCollider a, in HullCollider b)
    {
        var turn = HullCollider.Compose(Quaternion.Conjugate(b.Orientation), a.Orientation);
        return BoxCollision.Contact<PartFrame>(b.Local(a.Center - b.Center), a.Half, turn, b.Half, out _, out float depth) && depth > 0.0001f;
    }

    // The part a box runs into, or -1. A slot is inside the bay solid. A tilted surface foot may bite into its own
    // pad only while the box centre remains outside. Neither exception extends to another part.
    private static int Blocked(BoxCollision solids, ReadOnlySpan<ulong> alive, ReadOnlySpan<PartInstance> parts, in HullCollider box,
        int self, int parent, PartJoin kind, in PartPose joint, PartAngles angles)
    {
        var half = PartFrame.Bounds(box.Half, box.Orientation);
        int cursor = 0, visits = solids.NodeCount;
        while (solids.Next(ref cursor, box.Center - half, box.Center + half, alive, ref visits, out int id))
        {
            ref readonly var other = ref solids.Boxes[id];
            if (other.Owner == self) continue;
            // Internal pairs are checked from the child, which knows its pad or slot.
            if (self >= 0 && parts[other.Owner].Parent == self) continue;
            if (other.Owner == parent && (kind == PartJoin.Slot || kind == PartJoin.Surface &&
                (angles.X != 0 || angles.Y != 0) &&
                Vector3.Dot(box.Center - joint.Origin.RelativeTo(default), joint.Z.RelativeTo(default)) > 0)) continue;
            if (Overlap(box, other)) return other.Owner;
        }
        return -1;
    }

    // The first two parts that overlap, of which the first lies between start and end.
    private static bool Clash(BoxCollision solids, ReadOnlySpan<ulong> alive, ReadOnlySpan<PartInstance> parts,
        ReadOnlySpan<ResolvedPart> resolved, ReadOnlySpan<PartPose> poses, int start, int end, out int self, out int other)
    {
        for (self = start; self < end; self++)
        {
            var p = parts[self];
            var node = default(PartNode);
            var joint = default(PartPose);
            if (p.Parent >= 0)
            {
                var parent = resolved[p.Parent];
                node = parent.Node(parent.Definition.Index(p.Join.On));
                joint = poses[p.Parent].Compose(node.Frame(p.Join.U, p.Join.V));
            }
            var (first, last) = solids.Of(self);
            for (int j = first; j < last; j++)
                if ((other = Blocked(solids, alive, parts, solids.Boxes[j], self, p.Parent, node.Kind, joint, p.Join.Angles)) >= 0) return true;
        }
        other = -1;
        return false;
    }

    private static void Nearest(ReadOnlySpan<HullCollider> boxes, Vector3 origin, Vector3 direction, ref PartHit hit)
    {
        foreach (ref readonly var box in boxes)
        {
            if (!box.Enter(origin, direction, out float distance, out int side) || !(distance < hit.Distance)) continue;
            var normal = Vector3.Zero;
            normal[side / 2] = box.Local(direction)[side / 2] > 0 ? -1 : 1;
            hit = new(box.Owner, box.Box, origin + direction * distance, box.Turn(normal), distance);
        }
    }

    /// <summary>The attached part under a ray in ship metres. Ignore boxes containing the camera, as in HullCollider.Enter.</summary>
    public bool Pick(Vector3 origin, Vector3 direction, out PartHit hit)
    {
        hit = new(-1, -1, default, default, float.PositiveInfinity);
        Nearest(_current.Site.Collision.Boxes, origin, Vector3.Normalize(direction), ref hit);
        return hit.Part >= 0;
    }

    /// <summary>
    /// The parked assembly under a ray: Part in the hit is its index for TakeLoose and DeleteLoose. Compare Distance
    /// with Pick's to tell which is in front.
    /// </summary>
    public bool PickLoose(Vector3 origin, Vector3 direction, out PartHit hit)
    {
        hit = new(-1, -1, default, default, float.PositiveInfinity);
        direction = Vector3.Normalize(direction);
        for (int i = 0; i < _current.Loose.Length; i++)
            foreach (var member in _current.Loose[i].Members)
            {
                float before = hit.Distance;
                Nearest(member.Solids, origin, direction, ref hit);
                if (hit.Distance < before) hit = hit with { Part = i };
            }
        return hit.Part >= 0;
    }

    /// <summary>
    /// Try a specific placement of what is held, with its symmetry, without committing it. The ghosts move there. The
    /// angles must be ones the joint allows.
    /// </summary>
    public PartSnap Check(int parent, PartAttachment join)
    {
        if (_held == null) return new(PartEdit.Empty, parent, join, default, default);
        var lead = _current.Site.Check(_held.Own.Members[0], parent, join);
        return Plan(lead.Pose != default ? lead : lead with { Joint = _previous.Pose, Pose = _previous.Pose });
    }

    // Each joint takes the freedoms it has: a slot none, a stack the twist, a surface all three.
    private PartAttachment Wanted(in PartNode node, int u, int v)
    {
        var held = _held!;
        string? face = held.Own.Members[0].Face(node, held.Face, out _);
        var angles = node.Kind == PartJoin.Slot ? default : node.Kind == PartJoin.Stack ? new(Z: held.Angles.Z) : held.Angles;
        return new(node.Id, face, angles, u, v);
    }

    // Interfaces that could never meet, as against a fitting joint that refuses this time.
    private static bool Alien(PartEdit result) => result is PartEdit.WrongKind or PartEdit.WrongClass or PartEdit.NeedsBay or PartEdit.UnknownNode;

    // A slot is seen through its bay's open side, the rest when nothing stands before it. A bay is one solid box.
    private bool Seen(in Target target, Vector3 origin)
    {
        var offset = target.Point - origin;
        if (Vector3.Dot(offset, target.Normal) >= 0) return false;
        return !Pick(origin, offset, out var hit) || hit.Distance > offset.Length() - 0.01f || Into(target, hit);
    }

    private static bool Into(in Target target, in PartHit hit) => target.Node.Kind == PartJoin.Slot &&
        hit.Part == target.Parent && Vector3.Dot(hit.Normal, target.Normal) > 0.9999f;

    /// <summary>
    /// Move what is held to the best joint under the pointer, in its wanted turn and symmetry. Reach is the snap radius
    /// for each metre of distance, so it is the same number of pixels near and far. With no joint in reach the branch
    /// floats with its pivot at the given point. A joint that fits in plain sight wins. One in sight that refuses comes
    /// next and is reported, so the ghost never jumps to a joint behind the hull, which is the last choice.
    /// </summary>
    public PartSnap Snap(Vector3 origin, Vector3 direction, float reach, Vector3 pivot)
    {
        if (_held == null) return new(PartEdit.Empty, -1, default, default, default);
        var floating = Loosely(default(Double3) + pivot);
        if (!(reach > 0) || !float.IsFinite(reach) || !(direction.LengthSquared() > 0)) return Plan(floating);
        var best = floating;
        var branch = _held.Own.Members[0];
        var site = _current.Site;
        direction = Vector3.Normalize(direction);
        bool picked = Pick(origin, direction, out var hit);
        float score = float.PositiveInfinity, depth = float.PositiveInfinity;
        int rank = 0;
        foreach (ref readonly var target in site.Targets.AsSpan())
        {
            var node = target.Node;
            // A joint inside a stack is out of sight and of no use: pointing at the hull there is pointing at nothing.
            if (target.Taken && node.Kind == PartJoin.Stack) continue;
            var offset = target.Point - origin;
            float along = Vector3.Dot(offset, direction);
            float aside = (offset - direction * along).Length() / along;
            int u = 0, v = 0;
            bool into = picked && Into(target, hit), pointed = into;
            if (into)
            {
                // The whole open side of a bay is its slots. How far aside only tells them from each other.
                var across = hit.Point - target.Point;
                along = hit.Distance;
                aside = reach * 0.001f * (across - target.Normal * Vector3.Dot(across, target.Normal)).Length();
            }
            else if (node.Kind == PartJoin.Surface)
            {
                if (!picked || hit.Part != target.Parent || Vector3.Dot(hit.Normal, target.Normal) < 0.9999f) continue;
                var delta = hit.Point - target.Point;
                if (Math.Abs(Vector3.Dot(delta, target.Normal)) > 0.001f) continue;
                u = (int)MathF.Round(1000 * Vector3.Dot(delta, target.Frame.X.RelativeTo(default)));
                v = (int)MathF.Round(1000 * Vector3.Dot(delta, target.Frame.Y.RelativeTo(default)));
                if (u < -node.HalfU || u > node.HalfU || v < -node.HalfV || v > node.HalfV) continue;
                pointed = true;
                (along, aside) = (hit.Distance, 0);
            }
            else if (!(along > 0) || !(aside <= reach)) continue;
            float cost = aside + reach * 0.05f * Vector3.Dot(direction, target.Normal);
            // Holding on to the last joint keeps a jittering pointer steady. Between a bay's slots the pointer is exact.
            if (!into && _previous.Result == PartEdit.Done && _previous.Parent == target.Parent && _previous.Join.On == node.Id)
                cost -= 0.15f * reach;
            bool nearer = cost < score || cost == score && along < depth;
            if (rank == 4 && !nearer) continue;

            var candidate = site.Check(branch, target.Parent, Wanted(node, u, v));
            bool fits = candidate.Result == PartEdit.Done;
            int priority = Alien(candidate.Result) ? 1 : pointed || Seen(target, origin) ? fits ? 4 : 3 : fits ? 2 : 1;
            if (priority < rank || priority == rank && !nearer) continue;
            if (candidate.Pose == default) candidate = candidate with { Joint = floating.Pose, Pose = floating.Pose };
            (rank, score, depth, best) = (priority, cost, along, candidate);
        }
        return Plan(best);
    }

    /// <summary>
    /// Every open node that what is held could join, or every open node when nothing is held, without moving the
    /// ghosts. Solids in the way are not looked at. Fills the span as far as it goes and returns how many there are.
    /// </summary>
    public int FreeNodes(Span<PartFreeNode> nodes)
    {
        int count = 0;
        foreach (ref readonly var target in _current.Site.Targets.AsSpan())
        {
            bool meets = true;
            if (target.Taken) continue;
            _held?.Own.Members[0].Face(target.Node, null, out meets);
            if (!meets) continue;
            if (count < nodes.Length) nodes[count] = new(target.Parent, target.Node, target.Frame);
            count++;
        }
        return count;
    }
}

public sealed partial class PartDraft
{
    /// <summary>The joint of an attached part, including its slide, in command space for editor handles.</summary>
    public PartFreeNode JointOf(int index)
    {
        var part = Tree.Parts[index];
        var parent = Tree.Resolved[part.Parent];
        var node = parent.Node(parent.Definition.Index(part.Join.On));
        return new(part.Parent, node, Tree.Poses[part.Parent].Compose(node.Frame(part.Join.U, part.Join.V)));
    }
}
