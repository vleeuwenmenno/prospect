using System.Numerics;

namespace Prospect.Tests;

/// <summary>Whole-number random draws, so a scenario is the same on every machine and in every build.</summary>
internal struct CollisionDraws(ulong seed)
{
    private ulong _state = seed;

    public ulong Next()
    {
        var z = _state += 0x9E3779B97F4A7C15UL;
        z = (z ^ z >> 30) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ z >> 27) * 0x94D049BB133111EBUL;
        return z ^ z >> 31;
    }

    public int Below(int count) => (int)(Next() % (ulong)count);

    /// <summary>A share in [0, 1): 24 bits, exact in single precision.</summary>
    public float Share() => (Next() >> 40) * (1f / (1 << 24));

    public float Between(float low, float high) => low + (high - low) * Share();

    public Vector3 Vector(float reach) => new(Between(-reach, reach), Between(-reach, reach), Between(-reach, reach));

    public Vector3 Direction()
    {
        while (true)
        {
            var v = Vector(1);
            var squared = v.X * v.X + v.Y * v.Y + v.Z * v.Z;
            if (squared is < 0.01f or > 1f) continue;
            var scale = 1f / MathF.Sqrt(squared);
            return new(v.X * scale, v.Y * scale, v.Z * scale);
        }
    }

    public Quaternion Turn()
    {
        while (true)
        {
            var q = new Quaternion(Between(-1, 1), Between(-1, 1), Between(-1, 1), Between(-1, 1));
            var squared = q.X * q.X + q.Y * q.Y + q.Z * q.Z + q.W * q.W;
            if (squared is < 0.01f or > 1f) continue;
            var scale = 1f / MathF.Sqrt(squared);
            return new(q.X * scale, q.Y * scale, q.Z * scale, q.W * scale);
        }
    }
}
