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

    private static double Dot(Double3 a, Double3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    private static Double3 Local(in PartPose frame, Double3 v) => new(Dot(frame.X, v), Dot(frame.Y, v), Dot(frame.Z, v));
    private static bool Near(Double3 a, Double3 b) => (a - b).Length < 0.00001;

    // A radial copy can land between millimetres. Allow half a millimetre per local axis,
    // while keeping the attitude check tight enough to reject any fractional degree.
    private static bool SamePoint(Double3 a, Double3 b) => (a - b).Length <= 0.00087;

    // Recover the rotation between the opposed parent frame and child face. Round once,
    // then require the forward evaluator to reproduce it. A fractional angle never sneaks in.
    private static bool Angles(in PartPose joint, in PartPose desired, in PartPose socket, out PartAngles angles)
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
        return Near(actual.X, desired.X) && Near(actual.Y, desired.Y) && SamePoint(actual.Origin, desired.Origin);
    }

    // The join on this node that puts a child's pivot at the desired pose and its face in the desired joint.
    private static bool Match(in PartNode node, in PartPose frame, in PartPose joint, in PartPose desired,
        in ResolvedPart child, string? face, out PartAttachment join)
    {
        join = default;
        if (!Near(frame.Z, joint.Z)) return false;
        var uv = Local(frame, joint.Origin - frame.Origin);
        if (Math.Abs(uv.X * 1000) > node.HalfU + 1 || Math.Abs(uv.Y * 1000) > node.HalfV + 1) return false;
        int u = (int)Math.Round(uv.X * 1000), v = (int)Math.Round(uv.Y * 1000);
        if (u < -node.HalfU || u > node.HalfU || v < -node.HalfV || v > node.HalfV) return false;
        var at = frame with { Origin = frame.Point(new(u / 1000d, v / 1000d, 0)) };
        if (!SamePoint(at.Origin, joint.Origin)) return false;
        PartAngles angles = default;
        if (face != null)
        {
            int k = child.Definition.Index(face);
            if (k < 0 || !Angles(at, desired, child.Node(k).Frame(), out angles)) return false;
        }
        else if (!Near(at.X, desired.X) || !Near(at.Y, desired.Y)) return false;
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
            var joint = mirror.Pose(source.Poses[p.Parent].Compose(on.Frame(p.Join.U, p.Join.V)));
            var pivot = mirror.Pose(source.Poses[p.Parent]);
            bool found = false;
            for (int k = 0; k < parent.Definition.Nodes.Length && !found; k++)
            {
                var node = parent.Node(k);
                if (node.Kind != on.Kind || node.Size != on.Size || !Match(node, pivot.Compose(node.Frame()), joint,
                    mirror.Pose(source.Poses[i]), source.Resolved[i], p.Join.Using, out var join)) continue;
                parts[i] = p with { Join = join };
                found = true;
            }
            if (!found) return null;
        }
        return new(Catalog, parts, source.Links);
    }

    // A group needs two members, none of them in the branch of another. Anything else is no group.
    private static Link[] Settle(int[] parents, Link[] links)
    {
        var result = (Link[])links.Clone();
        for (int i = 0; i < links.Length; i++)
            for (int up = parents[i]; up >= 0 && links[i].Group != 0; up = parents[up])
                if (links[up].Group == links[i].Group) result[i] = new(links[i].Id);
        var count = result.CountBy(l => l.Group).ToDictionary();
        for (int i = 0; i < links.Length; i++)
            if (result[i].Group != 0 && count[result[i].Group] < 2) result[i] = new(links[i].Id);
        return result.AsSpan().SequenceEqual(links) ? links : result;
    }

    // The links of every placed copy, in the plan's order. A moved group keeps its own. Where copies are made, each
    // child without a group of its own is linked with its counterparts, so the copies go on being edited together;
    // a group inside the branch is made again inside each copy, never shared with it.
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
        var inner = new bool[lead.Length];
        if (copied) Inner(held.Own.Members[0], lead, inner, held.Regroups);
        lead[0] = new(lead[0].Id, group, held.Mode, start, held.Up);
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
                    if (link.Group == 0) link = new(link.Id, ++_next, held.Mode, start, held.Up + depth[j]);
                    links[j] = new(++_next);
                    if (inner[j])
                    {
                        if (!fresh.TryGetValue(link.Group, out int own)) fresh.Add(link.Group, own = ++_next);
                        // A reflection turns a ring the other way round.
                        int ordinal = held.Mode.Plane == MirrorAxes.None ? link.Ordinal : (link.Mode.Count - link.Ordinal) % link.Mode.Count;
                        links[j] = new(links[j].Id, own, link.Mode, ordinal, link.Up);
                    }
                    else if (link.Mode == held.Mode)
                        links[j] = new(links[j].Id, link.Group, link.Mode, (link.Ordinal + copy.Ordinal) % count, link.Up);
                }
                links[0] = new(++_next);
            }
            links[0] = new(links[0].Id, group, held.Mode, (start + copy.Ordinal) % count, held.Up);
            result.Add(links);
        }
        return result;
    }

    // Which children belong to a group inside the branch. Unless peers move along, a link to a part elsewhere ends
    // here, and so does a mirror pair whose plane is no longer between its halves: its members are then free to pair
    // with the copy's, as they would have been placed one at a time.
    private static void Inner(Branch branch, Link[] links, bool[] inner, bool regroups)
    {
        links[0] = new(links[0].Id);
        for (int i = 1; i < links.Length; i++)
        {
            int group = links[i].Group;
            if (group == 0 || inner[i]) continue;
            int other = Array.FindIndex(links, i + 1, l => l.Group == group);
            bool stands = other >= 0;
            if (stands && !regroups && links[i].Mode.Plane != MirrorAxes.None)
            {
                var across = new Transform(links[i].Mode, default, 1).Pose(branch.Poses[i]);
                var pose = branch.Poses[other];
                stands = SamePoint(across.Origin, pose.Origin) && Near(across.X, pose.X) && Near(across.Y, pose.Y);
            }
            for (int j = i; j < links.Length; j++)
            {
                if (links[j].Group != group) continue;
                if (stands) inner[j] = true;
                else if (!regroups) links[j] = new(links[j].Id);
            }
        }
    }
}
