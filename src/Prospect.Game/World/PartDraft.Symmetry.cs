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
    /// <summary>The symmetry setting of an existing group. Links live only in the editor session.</summary>
    public PartSymmetry Symmetry(int i) => _current.Links[i].Mode;

    // Transform a point and both tangents, never a mesh. A reflection in local X restores
    // handedness. A handed model needs a twin and cannot be copied by this operation.
    private readonly record struct Transform(PartSymmetry Mode, PartPose Parent, int Ordinal)
    {
        internal Double3 Turn(Double3 p) => Mode.Plane switch
        {
            MirrorAxes.X => p with { X = -p.X },
            MirrorAxes.Y => p with { Y = -p.Y },
            MirrorAxes.Z => p with { Z = -p.Z },
            _ => Rotate(p)
        };

        private Double3 Rotate(Double3 p)
        {
            var r = PartPose.Frame(default, new(Z: Ordinal * 360 / Mode.Radial));
            var local = r.Point(Local(Parent, p));
            return Parent.X * local.X + Parent.Y * local.Y + Parent.Z * local.Z;
        }

        internal Double3 Point(Double3 p) => Mode.Radial == 0 ? Turn(p) : Parent.Origin + Turn(p - Parent.Origin);

        internal PartPose Pose(PartPose p) => new(Point(p.Origin),
            Turn(p.X) * (Mode.Radial == 0 ? -1 : 1), Turn(p.Y), Turn(p.Z));
    }

    private static double Dot(Double3 a, Double3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    private static Double3 Local(PartPose frame, Double3 v) => new(Dot(frame.X, v), Dot(frame.Y, v), Dot(frame.Z, v));
    private static bool Near(Double3 a, Double3 b) => (a - b).Length < 0.00001;

    // A radial copy can land between millimetres. Allow half a millimetre per local axis,
    // while keeping the attitude check tight enough to reject any fractional degree.
    private static bool SamePoint(Double3 a, Double3 b) => (a - b).Length <= 0.00087;

    // Recover the rotation between the opposed parent frame and child face. Round once,
    // then require the forward evaluator to reproduce it. A fractional angle never sneaks in.
    private static bool Angles(PartPose joint, PartPose desired, PartPose socket, out PartAngles angles)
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

    private static bool Match(ResolvedPart parent, PartPose pivot, PartNode original, PartPose joint,
        ResolvedPart child, string? face, PartPose desired, out PartAttachment join)
    {
        join = default;
        for (int i = 0; i < parent.Definition.Nodes.Length; i++)
        {
            var node = parent.Node(i);
            if (node.Kind != original.Kind || node.Size != original.Size) continue;
            var frame = pivot.Compose(node.Frame());
            if (!Near(frame.Z, joint.Z)) continue;
            var uv = Local(frame, joint.Origin - frame.Origin);
            int u = (int)Math.Round(uv.X * 1000), v = (int)Math.Round(uv.Y * 1000);
            if (u < -node.HalfU || u > node.HalfU || v < -node.HalfV || v > node.HalfV) continue;
            frame = pivot.Compose(node.Frame(u, v));
            if (!SamePoint(frame.Origin, joint.Origin)) continue;
            PartAngles angles = default;
            if (face != null)
            {
                int k = child.Definition.Index(face);
                if (k < 0 || !Angles(frame, desired, child.Node(k).Frame(), out angles)) continue;
            }
            else if (!Near(frame.X, desired.X) || !Near(frame.Y, desired.Y)) continue;
            join = new(node.Id, face, angles, u, v);
            return true;
        }
        return false;
    }

    // Mirror descendants too: a port child becomes a starboard child on the reflected branch.
    private Branch? MirrorBranch(Branch source, Transform transform)
    {
        var parts = source.Parts.ToArray();
        for (int i = 0; i < parts.Length; i++)
        {
            if (source.Resolved[i].Definition.Handed) return null;
            if (i == 0) continue;
            var p = parts[i];
            var parent = source.Resolved[p.Parent];
            var pivot = source.Poses[p.Parent];
            var node = parent.Node(parent.Definition.Index(p.Join.On));
            var joint = pivot.Compose(node.Frame(p.Join.U, p.Join.V));
            if (!Match(parent, transform.Pose(pivot), node, transform.Pose(joint), source.Resolved[i],
                p.Join.Using, transform.Pose(source.Poses[i]), out var join)) return null;
            parts[i] = p with { Join = join };
        }
        return new(Catalog, parts, new Link[parts.Length]);
    }

    private static int Child(PartTree tree, int parent, PartAttachment join)
    {
        int end = parent + tree.Branch(parent).Length;
        for (int i = parent + 1; i < end; i += tree.Branch(i).Length)
            if (tree.Parts[i].Join == join) return i;
        throw new InvalidOperationException("Missing attached branch.");
    }

    /// <summary>Commit a checked placement. Failed secondary copies are counted. Displaced originals stay loose.</summary>
    public PartEdit Drop(int parent, PartAttachment join, PartSymmetry symmetry = default)
    {
        if (_held == null) return PartEdit.Empty;
        var bundle = _held;
        if (bundle.Mode != default) symmetry = bundle.Mode;
        if (symmetry.Count == 0) return PartEdit.BadSymmetry;
        var first = Check(parent, join);
        if (first.Result != PartEdit.Done) return first.Result;
        var source = bundle.Members[0];
        var pivot = Tree.Poses[parent];
        var definition = Tree.Resolved[parent];
        var node = definition.Node(definition.Definition.Index(join.On));
        var next = _current;
        var site = _site;
        int group = symmetry.Count == 1 ? 0 : ++_nextGroup;
        Skipped = 0;
        int count = bundle.Mode == default ? symmetry.Count : bundle.Members.Length;
        for (int i = 0; i < count; i++)
        {
            bool moving = bundle.Mode != default;
            int ordinal = moving ? (bundle.Members[i].Links[0].Ordinal - source.Links[0].Ordinal + symmetry.Count) % symmetry.Count : i;
            var transform = new Transform(symmetry, pivot, ordinal);
            var branch = moving ? bundle.Members[i] : source;
            var on = join;
            int at = parent;
            bool fits = true;
            if (i > 0)
            {
                var desired = transform.Pose(first.Pose);
                var joint = transform.Pose(first.Joint);
                if (!moving && symmetry.Plane != MirrorAxes.None)
                {
                    var mirrored = MirrorBranch(source, transform);
                    if (mirrored == null) { Skipped++; continue; }
                    branch = mirrored;
                }
                fits = false;
                for (int k = 0; k < next.Tree.Parts.Length; k++)
                {
                    if (next.Links[k].Group == group)
                    {
                        // A peer must never become a descendant of another peer.
                        k += next.Tree.Branch(k).Length - 1;
                        continue;
                    }
                    if (symmetry.Radial != 0 && k != parent) continue;
                    if (!Match(next.Tree.Resolved[k], next.Tree.Poses[k], node, joint, branch.Resolved[0],
                        join.Using, desired, out on) || site.Check(branch, k, on).Result != PartEdit.Done) continue;
                    at = k;
                    fits = true;
                    break;
                }
            }
            if (!fits || !next.Tree.TryAttach(at, on, branch.Parts, out var tree, out _))
            {
                if (i == 0) return PartEdit.Limit;
                Skipped++;
                if (moving) next = next with { Loose = [.. next.Loose, new(new([branch], default), transform.Pose(first.Pose))] };
                continue;
            }
            int insert = Child(tree!, at, on);
            Link[] links = [.. next.Links.AsSpan(0, insert), .. branch.Links, .. next.Links.AsSpan(insert)];
            links[insert] = new(group, symmetry, ordinal);
            next = new(tree!, links, next.Loose);
            if (insert <= parent) parent += branch.Parts.Length;
            if (i + 1 < count) site = new(tree!);
        }
        if (_beforeGrab is { } previous && next.Loose == previous.Loose && previous.Tree.Parts.SequenceEqual(next.Tree.Parts))
        {
            Cancel();
            return PartEdit.Unchanged;
        }
        return Commit(next);
    }
}
