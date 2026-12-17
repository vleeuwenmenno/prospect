using System.Numerics;

namespace Prospect.Game.World;

/// <summary>One root plane or a number of copies about the parent's local +Z axis. Default is single placement.</summary>
public readonly record struct PartSymmetry(MirrorAxes Plane = MirrorAxes.None, int Radial = 0)
{
    /// <summary>Left and right unless a different root plane is selected.</summary>
    public static PartSymmetry Mirror(MirrorAxes plane = MirrorAxes.X) => new(plane);
    internal int Count => Plane switch
    {
        MirrorAxes.None when Radial == 0 => 1,
        MirrorAxes.None when Radial is 2 or 3 or 4 or 6 or 8 => Radial,
        MirrorAxes.X or MirrorAxes.Y or MirrorAxes.Z when Radial == 0 => 2,
        _ => 0
    };
}

public sealed partial class PartDraft
{
    /// <summary>The symmetry setting of a placed part's group. Links live only in the editor session.</summary>
    public PartSymmetry Symmetry(int i) => _current.Links[i].Mode;

    // Transform a point and both tangents, never a mesh. A reflection in local X restores
    // handedness. A handed model needs a twin and cannot be copied by this operation.
    private readonly record struct Transform(PartSymmetry Mode, PartPose Axis, int Ordinal)
    {
        private Double3 Turn(Double3 p) => Mode.Plane switch
        {
            MirrorAxes.X => p with { X = -p.X },
            MirrorAxes.Y => p with { Y = -p.Y },
            MirrorAxes.Z => p with { Z = -p.Z },
            _ => Rotate(p)
        };

        private Double3 Rotate(Double3 p)
        {
            var r = PartPose.Frame(default, new(Z: Ordinal * 360 / Mode.Radial));
            return Axis.Turn(r.Point(Local(Axis, p)));
        }

        internal PartPose Pose(in PartPose p) => Mode.Radial == 0
            ? new(Turn(p.Origin), Turn(p.X) * -1, Turn(p.Y), Turn(p.Z))
            : new(Axis.Origin + Turn(p.Origin - Axis.Origin), Turn(p.X), Turn(p.Y), Turn(p.Z));
    }

    private static readonly MirrorAxes[] Planes = [MirrorAxes.X, MirrorAxes.Y, MirrorAxes.Z];

    private static double Dot(Double3 a, Double3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    private static Double3 Local(in PartPose frame, Double3 v) => new(Dot(frame.X, v), Dot(frame.Y, v), Dot(frame.Z, v));
    private static bool Near(Double3 a, Double3 b) => (a - b).Length < 0.00001;

    // One point rounded to whole millimetres against an exact point can differ by half a millimetre per axis:
    // sqrt(0.5^2 + 0.5^2 + 0.5^2) = sqrt(3)/2 mm (~0.866 mm).
    private const double OneRounded = 0.00087;
    // Two independently millimetre-rounded points (fixed catalogue nodes against a copy of a rounded node, and Settle)
    // can each be sqrt(3)/2 mm from the ideal, so up to sqrt(3) mm (~1.732 mm) apart by the triangle inequality.
    private const double TwoRounded = 0.00174;

    private static bool SamePoint(Double3 a, Double3 b, double limit = OneRounded) => (a - b).Length <= limit;

    // Recover the rotation between the opposed parent frame and child face. Round once,
    // then require the forward evaluator to reproduce it. A fractional angle never sneaks in.
    private static bool Angles(in PartPose joint, in PartPose desired, in PartPose socket, out PartAngles angles, double limit = OneRounded)
    {
        static int Degree(double a) => ((int)Math.Round(a * (180 / Math.PI)) + 360) % 360;
        var opposed = joint.Compose(PartPose.Frame(default, new(Y: 180)));
        var face = desired.Compose(socket);
        var x = Local(opposed, face.X);
        var y = Local(opposed, face.Y);
        var z = Local(opposed, face.Z);
        double cos = Math.Sqrt(x.X * x.X + x.Y * x.Y);
        angles = new(cos < 1e-8 ? 0 : Degree(Math.Atan2(y.Z, z.Z)), Degree(Math.Atan2(-x.Z, cos)),
            cos < 1e-8 ? Degree(Math.Atan2(-y.X, y.Y)) : Degree(Math.Atan2(x.Y, x.X)));
        var actual = joint.Mate(angles, socket);
        return Near(actual.X, desired.X) && Near(actual.Y, desired.Y) && SamePoint(actual.Origin, desired.Origin, limit);
    }

    private static bool MatchPose(in PartPose at, in PartPose joint, in PartPose desired,
        in ResolvedPart child, string? face, double limit, out PartAngles angles, out double distance)
    {
        angles = default;
        distance = (at.Origin - joint.Origin).Length;
        if (!Near(at.Z, joint.Z) || distance > limit) return false;
        if (face == null) return Near(at.X, desired.X) && Near(at.Y, desired.Y);
        int k = child.Definition.Index(face);
        return k >= 0 && Angles(at, desired, child.Node(k).Frame(), out angles, limit);
    }

    // The join on this node that puts a child's pivot at the desired pose and its face in the desired joint.
    // Fixed catalogue nodes and counterpart pads on rounded parents compare two independently rounded points.
    private static bool Match(in PartNode node, in PartPose frame, in PartPose joint, in PartPose desired,
        in ResolvedPart child, string? face, out PartAttachment join, out double distance, in PartPose? sourceFrame = null)
    {
        join = default;
        distance = double.PositiveInfinity;
        if (!Near(frame.Z, joint.Z)) return false;
        int u = 0, v = 0;
        double limit = TwoRounded;
        if (node.Kind == PartJoin.Surface)
        {
            // On a counterpart pad whose parent was independently rounded, project the slide from the transformed
            // pad centre so parent-node rounding does not shift U or V and make repeated edits creep.
            bool counterpart = sourceFrame is { } src && SamePoint(src.Origin, frame.Origin, TwoRounded);
            var uv = Local(frame, joint.Origin - (counterpart ? sourceFrame!.Value.Origin : frame.Origin));
            u = (int)Math.Clamp(Math.Round(uv.X * 1000), -node.HalfU, node.HalfU);
            v = (int)Math.Clamp(Math.Round(uv.Y * 1000), -node.HalfV, node.HalfV);
            if (counterpart)
            {
                double du = uv.X - u / 1000d, dv = uv.Y - v / 1000d;
                if (Math.Sqrt(du * du + dv * dv) > OneRounded) return false;
            }
            limit = counterpart ? TwoRounded : OneRounded;
        }
        var at = frame with { Origin = frame.Point(new(u / 1000d, v / 1000d, 0)) };
        if (!MatchPose(at, joint, desired, child, face, limit, out var angles, out distance)) return false;
        join = new(node.Id, face, angles, u, v);
        return true;
    }

    // Mirror descendants too: a port child becomes a starboard child on the reflected branch. Within a branch every
    // plane gives the same joins, so one reflection serves every place the pointer goes to. Null when a model is
    // handed or a mirrored child finds no node.
    private Branch? Mirrored(Branch source)
    {
        source.Place(PartPose.Frame(default, default));
        Transform mirror = new(PartSymmetry.Mirror(), default, 1);
        var parts = source.Parts.ToArray();
        for (int i = 0; i < parts.Length; i++)
        {
            if (source.Resolved[i].Definition.Handed) return null;
            if (i == 0) continue;
            var p = parts[i];
            var parent = source.Resolved[p.Parent];
            var on = parent.Node(parent.Definition.Index(p.Join.On));
            var pivot = mirror.Pose(source.Poses[p.Parent]);
            var sourceFrame = mirror.Pose(source.Poses[p.Parent].Compose(on.Frame()));
            var joint = mirror.Pose(source.Poses[p.Parent].Compose(on.Frame(p.Join.U, p.Join.V)));
            var desired = mirror.Pose(source.Poses[i]);
            double best = double.PositiveInfinity;
            PartAttachment bestJoin = default;
            for (int k = 0; k < parent.Definition.Nodes.Length; k++)
            {
                var node = parent.Node(k);
                if (node.Kind != on.Kind || node.Size != on.Size || !Match(node, pivot.Compose(node.Frame()), joint,
                    desired, source.Resolved[i], p.Join.Using, out var join, out double distance,
                    node.Id != on.Id ? sourceFrame : null)) continue;
                if (distance < best) (best, bestJoin) = (distance, join);
            }
            if (double.IsPositiveInfinity(best)) return null;
            parts[i] = p with { Join = bestJoin };
        }
        return new(Catalog, parts, source.Links);
    }

    private Revision Settled(Revision revision) => revision with
    {
        Links = Settle(Array.ConvertAll(revision.Tree.Parts.ToArray(), p => p.Parent), revision.Links, revision.Tree.Poses)
    };

    // A link describes the finished geometry. Moving a parent, leaving a blocked peer behind or cutting
    // a branch can invalidate it even if the members themselves were never edited. Partition each stored
    // group into its largest valid subsets rather than wiping the whole group when part of it still holds.
    private Link[] Settle(int[] parents, Link[] links, ReadOnlySpan<PartPose> poses, PartPose? parkedAxis = null)
    {
        var result = (Link[])links.Clone();
        Dictionary<int, List<int>> groups = [];
        List<int> order = [];
        for (int i = 0; i < links.Length; i++)
        {
            int g = links[i].Group;
            if (g == 0) continue;
            if (!groups.TryGetValue(g, out var list))
            {
                groups.Add(g, list = []);
                order.Add(g);
            }
            list.Add(i);
        }

        foreach (int groupId in order)
        {
            var remaining = groups[groupId];
            bool kept = false;
            while (remaining.Count >= 2 && BestSubset(remaining, poses, out var subset, out var mode, out int height))
            {
                // The largest subset (ties: lowest index) keeps the group id on the ship; other surviving subsets
                // and every parked group get a fresh id so two places never share one.
                int id = parkedAxis != null || kept ? ++_next : groupId;
                kept = true;
                foreach (int i in subset)
                {
                    result[i] = links[i] with { Group = id, Mode = mode, Up = height };
                    remaining.Remove(i);
                }
            }
            foreach (int i in remaining) result[i] = new(links[i].Id);
        }
        return result;

        bool BestSubset(List<int> remaining, ReadOnlySpan<PartPose> poses, out List<int> best, out PartSymmetry bestMode, out int bestHeight)
        {
            best = [];
            bestMode = default;
            bestHeight = 1;
            for (int m = 0; m < remaining.Count; m++)
            {
                var mode = links[remaining[m]].Mode;
                if (mode.Count < 2) continue;
                bool seen = false;
                for (int p = 0; p < m && !seen; p++) seen = links[remaining[p]].Mode == mode;
                if (seen) continue;
                if (mode.Radial == 0)
                    BestMirror(remaining, mode, poses, ref best, ref bestMode, ref bestHeight);
                else
                    BestRadial(remaining, mode, poses, ref best, ref bestMode, ref bestHeight);
            }
            return best.Count >= 2;
        }

        void BestMirror(List<int> remaining, PartSymmetry mode, ReadOnlySpan<PartPose> poses,
            ref List<int> best, ref PartSymmetry bestMode, ref int bestHeight)
        {
            if (best.Count > 2) return;
            for (int a = 0; a < remaining.Count; a++)
            {
                int ia = remaining[a];
                if (links[ia].Mode != mode || (uint)links[ia].Ordinal >= 2) continue;
                if (best.Count == 2 && ia > best[0]) break;
                for (int b = a + 1; b < remaining.Count; b++)
                {
                    int ib = remaining[b];
                    if (links[ib].Mode != mode || (uint)links[ib].Ordinal >= 2 || links[ia].Ordinal == links[ib].Ordinal) continue;
                    if (best.Count == 2 && (ia > best[0] || ia == best[0] && ib >= best[1])) break;
                    if (Nested(ia, ib)) continue;
                    // Parking and taking up are rigid moves, so parked mirror pairs are judged by structure only.
                    var plane = mode.Plane;
                    if (parkedAxis == null && !MirrorPlane(poses[ia], poses[ib], plane, out plane)) continue;
                    (best, bestMode, bestHeight) = ([ia, ib], PartSymmetry.Mirror(plane), 1);
                    return;
                }
            }
        }

        void BestRadial(List<int> remaining, PartSymmetry mode, ReadOnlySpan<PartPose> poses,
            ref List<int> best, ref PartSymmetry bestMode, ref int bestHeight)
        {
            int count = mode.Count, maxUp = 0;
            for (int k = 0; k < remaining.Count; k++)
                if (links[remaining[k]].Mode == mode) maxUp = Math.Max(maxUp, links[remaining[k]].Up);
            List<int> bucket = [], current = [], bucketBest = [];
            HashSet<int> axes = [];
            // Prefer the nearest shared axis when two heights hold the exact same members.
            for (int step = 1; step <= maxUp; step++)
            {
                axes.Clear();
                for (int k = 0; k < remaining.Count; k++)
                {
                    int idx = remaining[k];
                    if (links[idx].Mode != mode || (uint)links[idx].Ordinal >= (uint)count) continue;
                    int axis = Above(idx, step);
                    if (axis >= 0 ? links[idx].Up < step : parkedAxis == null || links[idx].Up != step) continue;
                    if (!axes.Add(axis)) continue;

                    bucket.Clear();
                    for (int j = k; j < remaining.Count; j++)
                    {
                        int other = remaining[j];
                        if (links[other].Mode != mode || (uint)links[other].Ordinal >= (uint)count) continue;
                        if (Above(other, step) != axis) continue;
                        if (axis >= 0 ? links[other].Up < step : links[other].Up != step) continue;
                        bucket.Add(other);
                    }
                    if (bucket.Count < 2 || bucket.Count < best.Count) continue;
                    var axisPose = axis < 0 ? parkedAxis!.Value : poses[axis];
                    if (AllFit(bucket, mode, axisPose, axis < 0, poses))
                    {
                        if (Better(bucket, best)) (best, bestMode, bestHeight) = ([.. bucket], mode, step);
                        continue;
                    }
                    int m = bucket.Count;
                    var ok = new bool[m, m];
                    for (int a = 0; a < m; a++)
                        for (int b = a + 1; b < m; b++)
                            ok[a, b] = ok[b, a] = links[bucket[a]].Ordinal != links[bucket[b]].Ordinal &&
                                PairMatches(poses[bucket[a]], links[bucket[a]].Ordinal, poses[bucket[b]], links[bucket[b]].Ordinal, mode, axisPose);
                    bucketBest.Clear();
                    current.Clear();
                    Search(0, 0);
                    if (bucketBest.Count < 2) continue;
                    List<int> mapped = new(bucketBest.Count);
                    for (int c = 0; c < bucketBest.Count; c++) mapped.Add(bucket[bucketBest[c]]);
                    if (Better(mapped, best)) (best, bestMode, bestHeight) = (mapped, mode, step);

                    void Search(int start, int usedOrds)
                    {
                        if (current.Count >= 2 && (axis >= 0 || SpansBranches(current, bucket)) && Better(current, bucketBest))
                            bucketBest = [.. current];
                        int avail = 0;
                        for (int j = start; j < m; j++)
                        {
                            int bit = 1 << links[bucket[j]].Ordinal;
                            if ((usedOrds & bit) == 0 && Fits(j)) avail |= bit;
                        }
                        if (current.Count + BitOperations.PopCount((uint)avail) < Math.Max(2, bucketBest.Count)) return;
                        for (int j = start; j < m; j++)
                        {
                            int bit = 1 << links[bucket[j]].Ordinal;
                            if ((avail & bit) == 0 || !Fits(j)) continue;
                            current.Add(j);
                            Search(j + 1, usedOrds | bit);
                            current.RemoveAt(current.Count - 1);
                        }
                    }

                    bool Fits(int j)
                    {
                        for (int c = 0; c < current.Count; c++) if (!ok[current[c], j]) return false;
                        return true;
                    }
                }
            }
        }

        bool AllFit(List<int> bucket, PartSymmetry mode, in PartPose axisPose, bool parked, ReadOnlySpan<PartPose> poses)
        {
            if (bucket.Count > mode.Count) return false;
            int used = 0;
            for (int a = 0; a < bucket.Count; a++)
            {
                int bit = 1 << links[bucket[a]].Ordinal;
                if ((used & bit) != 0) return false;
                used |= bit;
            }
            if (parked && !SpansBranches(bucket, null)) return false;
            for (int a = 0; a < bucket.Count; a++)
                for (int b = a + 1; b < bucket.Count; b++)
                    if (!PairMatches(poses[bucket[a]], links[bucket[a]].Ordinal, poses[bucket[b]], links[bucket[b]].Ordinal, mode, axisPose))
                        return false;
            return true;
        }

        bool Nested(int a, int b)
        {
            for (int up = parents[a]; up >= 0; up = parents[up]) if (up == b) return true;
            for (int up = parents[b]; up >= 0; up = parents[up]) if (up == a) return true;
            return false;
        }

        // Only members on separate parked branches can turn about an axis outside those branches.
        bool SpansBranches(List<int> items, List<int>? map)
        {
            int root = map == null ? items[0] : map[items[0]], depth = 0;
            while (parents[root] >= 0) { root = parents[root]; depth++; }
            bool other = false;
            for (int k = 0; k < items.Count; k++)
            {
                int r = Above(map == null ? items[k] : map[items[k]], depth);
                if (r < 0 || parents[r] >= 0) return false;
                if (r != root) other = true;
            }
            return other;
        }

        int Above(int i, int steps)
        {
            while (steps-- > 0 && i >= 0) i = parents[i];
            return i;
        }
    }

    private static bool Better(List<int> a, List<int> b)
    {
        if (a.Count != b.Count) return a.Count > b.Count;
        for (int i = 0; i < a.Count; i++)
            if (a[i] != b[i]) return a[i] < b[i];
        return false;
    }

    private static bool MirrorPlane(in PartPose a, in PartPose b, MirrorAxes preferred, out MirrorAxes plane)
    {
        if (preferred != MirrorAxes.None && PairMatches(a, 0, b, 1, PartSymmetry.Mirror(preferred), default))
        {
            plane = preferred;
            return true;
        }
        foreach (var candidate in Planes)
        {
            if (candidate == preferred) continue;
            if (!PairMatches(a, 0, b, 1, PartSymmetry.Mirror(candidate), default)) continue;
            plane = candidate;
            return true;
        }
        plane = MirrorAxes.None;
        return false;
    }

    private static bool PairMatches(in PartPose a, int ordA, in PartPose b, int ordB, PartSymmetry mode, in PartPose axis)
    {
        int ordinal = (ordB - ordA + mode.Count) % mode.Count;
        var across = new Transform(mode, axis, ordinal).Pose(a);
        return SamePoint(across.Origin, b.Origin, TwoRounded) && Near(across.X, b.X) && Near(across.Y, b.Y);
    }

    // The links of every placed copy, in the plan's order. A moved group keeps its own. Where copies are made, each
    // child without a group of its own is linked with its counterparts, so the copies go on being edited together;
    // a group inside the branch is made again inside each copy, never shared with it. A clone never takes the group
    // and ordinal of a live part elsewhere.
    private List<Link[]> Relink(Drag held)
    {
        List<Link[]> result = [];
        var lead = (Link[])held.Own.Members[0].Links.Clone();
        result.Add(lead);
        int count = held.Mode.Count, placed = 1;
        bool copied = false;
        for (int i = 1; i < held.Planned; i++)
            if (held.Plan[i].Result == PartEdit.Done)
            {
                placed++;
                copied |= !held.Plan[i].Real;
            }
        if (placed == 1)
        {
            lead[0] = new(lead[0].Id);
            return result;
        }
        int group = held.Regroups ? lead[0].Group : ++_next, start = held.Regroups ? lead[0].Ordinal : 0;
        int rootUp = held.Mode.Radial == 0 ? 1 : held.Up;
        // Only links that still hold within this branch can be repeated inside each new copy.
        // A link to another branch survives only when the original peers come along too.
        var branch = held.Own.Members[0];
        var inner = copied ? Settle(Array.ConvertAll(branch.Parts, p => p.Parent), lead, branch.Poses) : [];
        if (copied && !held.Regroups) inner.CopyTo(lead, 0);

        Dictionary<int, int>? remap = null;
        if (copied && held.Regroups)
        {
            for (int j = 1; j < lead.Length; j++)
            {
                var link = lead[j];
                if (link.Group == 0 || inner[j].Group != 0 || link.Mode != held.Mode) continue;
                if (remap != null && remap.ContainsKey(link.Group)) continue;
                for (int i = 1; i < held.Planned; i++)
                {
                    var copy = held.Plan[i];
                    if (copy.Result != PartEdit.Done || copy.Real) continue;
                    int ord = (link.Ordinal + copy.Ordinal) % count;
                    if (!HasLive(held, link.Group, ord)) continue;
                    (remap ??= []).Add(link.Group, ++_next);
                    break;
                }
            }
            if (remap != null)
                for (int j = 1; j < lead.Length; j++)
                    if (inner[j].Group == 0 && remap.TryGetValue(lead[j].Group, out int freshId)) lead[j] = lead[j] with { Group = freshId };
        }

        lead[0] = new(lead[0].Id, group, held.Mode, start, rootUp);
        for (int i = 1; i < held.Planned; i++)
        {
            var copy = held.Plan[i];
            if (copy.Result != PartEdit.Done) continue;
            var links = (Link[])copy.Branch.Links.Clone();
            if (!copy.Real)
            {
                Dictionary<int, int> fresh = [];
                int[] depth = new int[links.Length];
                for (int j = 1; j < links.Length; j++)
                {
                    depth[j] = depth[copy.Branch.Parts[j].Parent] + 1;
                    ref var link = ref lead[j];
                    int up = held.Mode.Radial == 0 ? 1 : rootUp + depth[j];
                    if (link.Group == 0) link = new(link.Id, ++_next, held.Mode, start, up);
                    links[j] = new(++_next);
                    if (inner[j].Group != 0)
                    {
                        var ownLink = inner[j];
                        if (!fresh.TryGetValue(ownLink.Group, out int own)) fresh.Add(ownLink.Group, own = ++_next);
                        // A reflection turns a ring the other way round.
                        int ordinal = held.Mode.Plane == MirrorAxes.None ? ownLink.Ordinal : (ownLink.Mode.Count - ownLink.Ordinal) % ownLink.Mode.Count;
                        links[j] = new(links[j].Id, own, ownLink.Mode, ordinal, ownLink.Up);
                    }
                    else if (link.Mode == held.Mode)
                        links[j] = new(links[j].Id, link.Group, link.Mode, (link.Ordinal + copy.Ordinal) % count, link.Up);
                }
                links[0] = new(++_next);
            }
            else if (remap != null)
                for (int j = 1; j < links.Length; j++)
                    if (remap.TryGetValue(links[j].Group, out int freshId)) links[j] = links[j] with { Group = freshId };
            links[0] = new(links[0].Id, group, held.Mode, (start + copy.Ordinal) % count, rootUp);
            result.Add(links);
        }
        return result;
    }

    private bool HasLive(Drag held, int group, int ordinal)
    {
        foreach (var l in _current.Links)
            if (l.Group == group && l.Ordinal == ordinal) return true;
        for (int i = 0; i < held.Planned; i++)
        {
            var copy = held.Plan[i];
            if (copy.Result != PartEdit.Done || !copy.Real) continue;
            foreach (var l in copy.Branch.Links)
                if (l.Group == group && l.Ordinal == ordinal) return true;
        }
        return false;
    }
}
