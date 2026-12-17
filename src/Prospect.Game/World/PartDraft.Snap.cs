using System.Numerics;

namespace Prospect.Game.World;

/// <summary>Nearest hidden box and its outward normal in command space.</summary>
public readonly record struct PartHit(int Part, int Box, Vector3 Point, Vector3 Normal, float Distance);

/// <summary>A pair of interfaces, the joint frame and the pose of the held pivot in command space.</summary>
public readonly record struct PartSnap(PartEdit Result, int Parent, PartAttachment Join, PartPose Joint, PartPose Pose);

public sealed partial class PartDraft
{
    // Poses and scratch boxes belong to the drag. Only the root attachment changes on a pointer move.
    private sealed class Branch
    {
        internal readonly PartInstance[] Parts;
        internal readonly Link[] Links;
        internal readonly ResolvedPart[] Resolved;
        internal readonly PartPose[] Poses;
        internal readonly HullCollider[] Scratch;
        internal readonly int Depth, Boxes;
        internal readonly HashSet<string> Used = new(StringComparer.Ordinal);

        internal Branch(PartCatalog catalog, PartInstance[] parts, Link[] links)
        {
            Parts = parts;
            Links = links;
            Resolved = new ResolvedPart[parts.Length];
            Poses = new PartPose[parts.Length];
            int[] depth = new int[parts.Length];
            int largest = 0;
            for (int i = 0; i < parts.Length; i++)
            {
                var p = parts[i];
                if (p.Parent == 0) Used.Add(p.Join.On!);
                Resolved[i] = catalog.Parts[catalog.Index(p.Type, p.Size)].Resolve(p.Steps);
                int n = Resolved[i].Definition.Boxes.Length;
                Boxes += n;
                largest = Math.Max(largest, n);
                depth[i] = i == 0 ? 1 : 1 + depth[p.Parent];
                Depth = Math.Max(Depth, depth[i]);
            }
            Scratch = new HullCollider[largest];
        }

    }

    private readonly record struct Target(int Parent, PartNode Node, PartPose Frame, Vector3 Point, Vector3 Normal);
    private sealed class Site
    {
        internal readonly PartTree Tree;
        internal readonly BoxCollision Collision;
        internal readonly ulong[] Alive;
        internal readonly Target[] Targets;
        internal readonly int[] Depth;
        internal readonly string?[] Layout;
        internal readonly HashSet<(int, string, int, int)> Used = [];

        internal Site(PartTree tree)
        {
            Tree = tree;
            Collision = new(HullCollider.Expand(tree), true);
            Alive = new ulong[BlockSet.WordCount(tree.Parts.Length)];
            BlockSet.Fill(Alive, tree.Parts.Length);
            Depth = new int[tree.Parts.Length];
            Layout = new string?[Depth.Length];
            int count = 0;
            foreach (var part in tree.Resolved) count += part.Definition.Nodes.Length;
            Targets = new Target[count];
            int next = 0;
            for (int i = 0; i < Depth.Length; i++)
            {
                var p = tree.Parts[i];
                Depth[i] = i == 0 ? 1 : Depth[p.Parent] + 1;
                if (i > 0)
                {
                    Used.Add((p.Parent, p.Join.On!, p.Join.U, p.Join.V));
                    if (p.Join.Using != null) Used.Add((i, p.Join.Using, 0, 0));
                    else Layout[p.Parent] = p.Size;
                }
                var part = tree.Resolved[i];
                for (int j = 0; j < part.Definition.Nodes.Length; j++)
                {
                    var node = part.Node(j);
                    var frame = tree.Poses[i].Compose(node.Frame());
                    Targets[next++] = new(i, node, frame, frame.Origin.RelativeTo(default), frame.Z.RelativeTo(default));
                }
            }
        }

        internal PartSnap Check(Branch branch, int parent, PartAttachment join)
        {
            PartSnap result = new(PartEdit.UnknownPart, parent, join, default, default);
            if ((uint)parent >= Depth.Length) return result;
            var part = Tree.Resolved[parent];
            int index = part.Definition.Index(join.On);
            if (index < 0) return result with { Result = PartEdit.UnknownNode };
            var node = part.Node(index);
            bool taken = Used.Contains((parent, node.Id, join.U, join.V));
            var reason = PartRules.Fit(node, join, branch.Resolved[0], Layout[parent], taken, Tree.Poses[parent], out var pose);
            if (reason == PartEdit.Taken && node.Kind == PartJoin.Slot) reason = PartEdit.BayFull;
            if (reason != PartEdit.Done) return result with { Result = reason };
            var joint = Tree.Poses[parent].Compose(node.Frame(join.U, join.V));
            result = new(PartEdit.Done, parent, join, joint, pose);
            if (join.Using != null && branch.Used.Contains(join.Using)) return result with { Result = PartEdit.Taken };
            var limits = Tree.Catalog.Limits;
            int count = Tree.Parts.Length + branch.Parts.Length;
            if (count > limits.MaxParts || PartBytes.Length(count) > limits.MaxBytes ||
                branch.Boxes > limits.MaxBoxes - Tree.BoxCount || Depth[parent] + branch.Depth > limits.MaxDepth)
                return result with { Result = PartEdit.Limit };

            branch.Poses[0] = pose;
            for (int i = 0; i < branch.Parts.Length; i++)
            {
                var p = branch.Parts[i];
                if (i != 0)
                {
                    var upstream = branch.Resolved[p.Parent];
                    var on = upstream.Node(upstream.Definition.Index(p.Join.On));
                    PartRules.Fit(on, p.Join, branch.Resolved[i], null, false, branch.Poses[p.Parent], out branch.Poses[i]);
                }
                if (!PartRules.Within(branch.Resolved[i], branch.Poses[i], limits.MaxExtentMm / 1000d))
                    return result with { Result = PartEdit.Limit };
                int n = HullCollider.Expand(branch.Resolved[i], branch.Poses[i], i, branch.Scratch);
                for (int j = 0; j < n; j++)
                    if (Blocked(branch.Scratch[j], -1, i == 0 ? parent : -1, node.Kind, joint, join.Angles))
                        return result with { Result = PartEdit.Collides };
            }
            return result;
        }

        // The collision tree and SAT use floats. Ignore penetrations up to a tenth of a millimetre.
        // A slot is inside the bay solid. A tilted surface foot may bite into its own pad only
        // while the box centre remains outside. Neither exception extends to another part.
        internal bool Blocked(in HullCollider box, int self, int parent, PartJoin kind, in PartPose joint, PartAngles angles)
        {
            var half = PartFrame.Bounds(box.Half, box.Orientation);
            int cursor = 0, visits = Collision.NodeCount;
            while (Collision.Next(ref cursor, box.Center - half, box.Center + half, Alive, ref visits, out int id))
            {
                ref readonly var other = ref Collision.Boxes[id];
                if (other.Owner == self) continue;
                // Internal pairs are checked from the child, which knows its pad or slot.
                if (self >= 0 && Tree.Parts[other.Owner].Parent == self) continue;
                if (other.Owner == parent && (kind == PartJoin.Slot || kind == PartJoin.Surface &&
                    (angles.X != 0 || angles.Y != 0) &&
                    Vector3.Dot(box.Center - joint.Origin.RelativeTo(default), joint.Z.RelativeTo(default)) > 0)) continue;
                var turn = HullCollider.Compose(Quaternion.Conjugate(other.Orientation), box.Orientation);
                if (BoxCollision.Contact<PartFrame>(other.Local(box.Center - other.Center), box.Half, turn, other.Half,
                    out _, out float depth) && depth > 0.0001f) return true;
            }
            return false;
        }
    }

    private PartSnap _previous;

    /// <summary>Ray in ship metres. Ignore boxes containing the camera, as in HullCollider.Enter.</summary>
    public bool Pick(Vector3 origin, Vector3 direction, out PartHit hit)
    {
        hit = default;
        direction = Vector3.Normalize(direction);
        float best = float.PositiveInfinity;
        foreach (ref readonly var box in _site.Collision.Boxes.AsSpan())
        {
            if (!box.Enter(origin, direction, out float distance, out int side) || !(distance < best)) continue;
            best = distance;
            var normal = Vector3.Zero;
            normal[side / 2] = box.Local(direction)[side / 2] > 0 ? -1 : 1;
            hit = new(box.Owner, box.Box, origin + direction * best, box.Turn(normal), best);
        }
        return float.IsFinite(best);
    }

    /// <summary>Check a specific held branch placement without committing it.</summary>
    public PartSnap Check(int parent, PartAttachment join) => _held == null ?
        new(PartEdit.Empty, parent, join, default, default) : _site.Check(_held.Members[0], parent, join);

    /// <summary>Poses of the dragged branch after a successful Snap or Check.</summary>
    public ReadOnlySpan<PartPose> Ghost => _held?.Members[0].Poses;

    /// <summary>Find a free joint within radius metres of a ray. Angles are whole degrees after the screen's angle snap.</summary>
    public PartSnap Snap(Vector3 origin, Vector3 direction, float radius, PartAngles angles = default)
    {
        PartSnap best = new(_held == null ? PartEdit.Empty : PartEdit.Miss, -1, default, default, default);
        if (_held == null || !(radius > 0) || !float.IsFinite(radius) || !(direction.LengthSquared() > 0))
            return _previous = best;
        var branch = _held.Members[0];
        var child = branch.Resolved[0].Definition;
        direction = Vector3.Normalize(direction);
        bool picked = Pick(origin, direction, out var hit);
        float score = float.PositiveInfinity, depth = float.PositiveInfinity;
        int rank = 0;
        foreach (ref readonly var target in _site.Targets.AsSpan())
        {
            var node = target.Node;
            var point = target.Point;
            int u = 0, v = 0;
            if (node.Kind == PartJoin.Surface)
            {
                if (!picked || hit.Part != target.Parent || Vector3.Dot(hit.Normal, target.Normal) < 0.9999f) continue;
                var delta = hit.Point - point;
                if (Math.Abs(Vector3.Dot(delta, target.Normal)) > 0.001f) continue;
                u = (int)MathF.Round(1000 * Vector3.Dot(delta, target.Frame.X.RelativeTo(default)));
                v = (int)MathF.Round(1000 * Vector3.Dot(delta, target.Frame.Y.RelativeTo(default)));
                if (u < -node.HalfU || u > node.HalfU || v < -node.HalfV || v > node.HalfV) continue;
                point = hit.Point;
            }
            var offset = point - origin;
            float along = Vector3.Dot(offset, direction);
            if (along < 0) continue;
            float distance = (offset - direction * along).LengthSquared();
            if (!(distance <= radius * radius)) continue;
            float cost = MathF.Sqrt(distance) + radius * 0.05f * Vector3.Dot(direction, target.Normal);
            if (_previous.Result == PartEdit.Done && _previous.Parent == target.Parent && _previous.Join.On == node.Id)
                cost -= 0.15f * radius;
            if (rank == 3 && (cost > score || cost == score && along >= depth)) continue;

            // Slots have no child face. Iterate sockets in catalogue order to break an exact tie.
            int faces = node.Kind == PartJoin.Slot ? 0 : child.Nodes.Length;
            for (int k = faces == 0 ? -1 : 0; k < faces; k++)
            {
                if (k >= 0 && child.Nodes[k].Kind != PartJoin.Stack) continue;
                PartAttachment join = new(node.Id, k < 0 ? null : child.Nodes[k].Id, angles, u, v);
                var candidate = Check(target.Parent, join);
                int priority = candidate.Result switch
                {
                    PartEdit.Done => 3,
                    PartEdit.WrongClass or PartEdit.WrongKind or PartEdit.UnknownNode => 1,
                    _ => 2
                };
                if (priority < rank || priority == rank && (cost > score || cost == score && along >= depth)) continue;
                (rank, score, depth, best) = (priority, cost, along, candidate);
                if (priority == 3) break;
            }
        }
        // A later rejected candidate may have overwritten the branch's scratch poses.
        if (rank == 3 && branch.Parts.Length > 1) best = Check(best.Parent, best.Join);
        else branch.Poses[0] = best.Pose;
        return _previous = best;
    }
}
