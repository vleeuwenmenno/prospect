namespace Prospect.Game.World;

/// <summary>Right-handed whole degrees. Local X tilt is applied first, then Y tilt, then Z twist.</summary>
public readonly record struct PartAngles(int X = 0, int Y = 0, int Z = 0)
{
    internal bool Valid => (uint)X < 360 && (uint)Y < 360 && (uint)Z < 360;

    /// <summary>
    /// These angles with a step added to any of a joint's three freedoms, for a turn key on a held or a placed part.
    /// Each is a whole degree of its own, so steps never drift and the opposite step always goes back.
    /// </summary>
    public PartAngles Turned(int x = 0, int y = 0, int z = 0)
    {
        static int Wrap(int from, int by) => ((from % 360 + by % 360) % 360 + 360) % 360;
        return new(Wrap(X, x), Wrap(Y, y), Wrap(Z, z));
    }
}

/// <summary>A rigid frame in metres. Columns X and Y are surface tangents and Z points out of a joint.</summary>
public readonly record struct PartPose(Double3 Origin, Double3 X, Double3 Y, Double3 Z)
{
    private static readonly double[] Sines = BuildSines();

    private static double[] BuildSines()
    {
        // Reflect one quadrant so that opposite angles cancel and quarter turns are exact.
        var table = new double[360];
        for (int i = 1; i < 90; i++)
            table[i] = table[180 - i] = DetMath.Sin(i * (Math.PI / 180));
        table[90] = 1;
        for (int i = 1; i < 180; i++) table[180 + i] = -table[i];
        return table;
    }

    /// <summary>Expresses a local point in the enclosing frame.</summary>
    public Double3 Point(Double3 p) => Origin + Turn(p);

    internal Double3 Turn(Double3 v) => X * v.X + Y * v.Y + Z * v.Z;

    internal PartPose Compose(in PartPose b) => new(Point(b.Origin), Turn(b.X), Turn(b.Y), Turn(b.Z));

    internal static PartPose Frame(Double3 origin, PartAngles a)
    {
        var sx = Sines[a.X];
        var cx = Sines[(a.X + 90) % 360];
        var sy = Sines[a.Y];
        var cy = Sines[(a.Y + 90) % 360];
        var sz = Sines[a.Z];
        var cz = Sines[(a.Z + 90) % 360];
        return new(origin, new(cz * cy, sz * cy, -sy),
            new(cz * sy * sx - sz * cx, sz * sy * sx + cz * cx, cy * sx),
            new(cz * sy * cx + sz * sx, sz * sy * cx - cz * sx, cy * cx));
    }

    internal PartPose Mate(PartAngles angles, in PartPose child)
    {
        // Half a turn about Y opposes normals. The inverse child frame takes us back to its pivot.
        var aligned = Compose(Frame(default, new(Y: 180))).Compose(Frame(default, angles));
        var x = aligned.Turn(new(child.X.X, child.Y.X, child.Z.X));
        var y = aligned.Turn(new(child.X.Y, child.Y.Y, child.Z.Y));
        // Keep a long chain rigid even when the trigonometric approximation is slightly off unit length.
        x *= 1 / x.Length;
        var z = Cross(x, y);
        z *= 1 / z.Length;
        var pose = new PartPose(aligned.Origin, x, Cross(z, x), z);
        return pose with { Origin = aligned.Origin - pose.Turn(child.Origin) };
    }

    // The attitude of the joint at which Mate gives this pose: what a part keeps when it is taken off its joint.
    internal PartPose Unmate(PartAngles angles, in PartPose child)
    {
        var turn = Frame(default, default).Mate(angles, child);
        return new(default, Turn(new(turn.X.X, turn.Y.X, turn.Z.X)), Turn(new(turn.X.Y, turn.Y.Y, turn.Z.Y)),
            Turn(new(turn.X.Z, turn.Y.Z, turn.Z.Z)));
    }

    internal static Double3 Cross(Double3 a, Double3 b) =>
        new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
}
