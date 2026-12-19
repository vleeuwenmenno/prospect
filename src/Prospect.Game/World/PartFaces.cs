namespace Prospect.Game.World;

// The wire ordinal follows the authored nodes. Side order is HullCollider.Enter's +X, -X, +Y, -Y, +Z, -Z.
internal static class PartFaces
{
    internal static PartNode Node(in ResolvedPart part, int face)
    {
        int box = face / 6, side = face % 6;
        var b = part.Box(box);
        var angles = side switch
        {
            0 => new PartAngles(Y: 90),
            1 => new PartAngles(Y: 270),
            2 => new PartAngles(X: 270),
            3 => new PartAngles(X: 90),
            4 => default,
            _ => new PartAngles(Y: 180)
        };
        var frame = PartPose.Frame(default, angles);
        var half = (b.Max.Metres - b.Min.Metres) * 0.5;
        var centre = b.Min.Metres + half + frame.Z * Math.Abs(PartSolid.Dot(half, frame.Z));
        int u = Half(half, frame.X), v = Half(half, frame.Y);
        string policy = part.Definition.Faces;
        for (int i = 0; i < part.Definition.Boxes.Length; i++)
            if (i != box && Covers(part.Box(i), b, side)) policy = "none";

        return new(part.Definition.FaceIds[face], PartJoin.Surface, "", default, angles, u, v)
        {
            FaceCentre = centre,
            FacePolicy = policy
        };

        static int Half(Double3 half, Double3 axis) => (int)Math.Floor(Math.Abs(PartSolid.Dot(half, axis)) * 1000 + 1e-7);
    }

    private static bool Covers(PartCollider other, PartCollider box, int side)
    {
        for (int axis = 0; axis < 3; axis++)
        {
            int low = At(other.Min, axis), high = At(other.Max, axis);
            int min = At(box.Min, axis), max = At(box.Max, axis);
            if (axis != side / 2)
            {
                if (low > min || high < max) return false;
            }
            else if (side % 2 == 0 ? low > max || high <= max : high < min || low >= min) return false;
        }
        return true;

        static int At(PartPoint p, int axis) => axis == 0 ? p.X : axis == 1 ? p.Y : p.Z;
    }

    // Measure the foot in the joint frame, before composing with the parent. Only solids touching the
    // socket plane contribute. Project their base rectangles with the actual tilt and twist.
    internal readonly record struct Bounds(int MinU, int MaxU, int MinV, int MaxV)
    {
        internal bool Contains(int u, int v) => u >= MinU && u <= MaxU && v >= MinV && v <= MaxV;
    }

    internal static Bounds Limits(in PartNode node, PartAngles angles, in ResolvedPart child, int socket)
    {
        double minU = -node.HalfU, maxU = node.HalfU, minV = -node.HalfV, maxV = node.HalfV;
        var root = child.Node(socket).Frame();
        var turn = PartPose.Frame(default, angles);
        bool found = false;
        for (int i = 0; i < child.Definition.Boxes.Length; i++)
        {
            var b = child.Box(i);
            var half = (b.Max.Metres - b.Min.Metres) * 0.5;
            var delta = b.Min.Metres + half - root.Origin;
            if (Math.Abs(PartSolid.Dot(delta, root.Z)) > Radius(half, root.Z) + 1e-9) continue;
            found = true;
            var middle = turn.Turn(new(PartSolid.Dot(delta, root.X), PartSolid.Dot(delta, root.Y), 0));
            double x = Radius(half, root.X), y = Radius(half, root.Y);
            // Mate turns halfway about Y after the joint angles, so the foot's X is reversed.
            double roomU = node.HalfU - 1000 * (x * Math.Abs(turn.X.X) + y * Math.Abs(turn.Y.X));
            double roomV = node.HalfV - 1000 * (x * Math.Abs(turn.X.Y) + y * Math.Abs(turn.Y.Y));
            minU = Math.Max(minU, 1000 * middle.X - roomU);
            maxU = Math.Min(maxU, 1000 * middle.X + roomU);
            minV = Math.Max(minV, -1000 * middle.Y - roomV);
            maxV = Math.Min(maxV, -1000 * middle.Y + roomV);
        }
        return found ? new(Low(minU), High(maxU), Low(minV), High(maxV)) : new(1, 0, 1, 0);

        static int Low(double v) => (int)Math.Ceiling(v - 1e-6);
        static int High(double v) => (int)Math.Floor(v + 1e-6);

        static double Radius(Double3 half, Double3 axis) =>
            half.X * Math.Abs(axis.X) + half.Y * Math.Abs(axis.Y) + half.Z * Math.Abs(axis.Z);
    }
}
