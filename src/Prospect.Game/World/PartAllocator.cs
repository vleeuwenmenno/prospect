namespace Prospect.Game.World;

using static PartPose;

/// <summary>One tick's force and moment columns in ship axes, with a signed gyro on each axis.</summary>
internal sealed class PartAllocator(int count)
{
    private struct Column
    {
        internal Double3 Force, Torque;
        internal double Inverse;
    }

    private readonly Column[] _columns = new Column[count];
    internal readonly double[] Throttles = new double[count];
    internal Double3 Gyro;
    internal Double3 Positive, Negative, TurnPositive, TurnNegative;
    private double _limit, _weightSquared;

    internal static double Dot(Double3 a, Double3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    private static Double3 Plus(Double3 a) => new(Math.Max(0, a.X), Math.Max(0, a.Y), Math.Max(0, a.Z));
    private static Double3 Clip(Double3 a, double limit) => new(Math.Clamp(a.X, -limit, limit),
        Math.Clamp(a.Y, -limit, limit), Math.Clamp(a.Z, -limit, limit));

    internal void Prepare(PartDrives drives, Double3 center, ReadOnlySpan<ulong> alive,
        ReadOnlySpan<double> held, double gyro, double gain)
    {
        _limit = gyro;
        Gyro = Positive = Negative = default;
        TurnNegative = TurnPositive = new(gyro, gyro, gyro);
        double longest = 0;
        for (int i = 0; i < _columns.Length; i++)
        {
            ref readonly var jet = ref drives.Jets[i];
            ref var c = ref _columns[i];
            Throttles[i] = 0;
            c = default;
            if (!BlockSet.Has(alive, jet.Owner) || jet.Fuel != FuelKind.None && held[(int)jet.Fuel] == 0) continue;
            var arm = Cross(jet.Position - center, jet.Push);
            longest = Math.Max(longest, Dot(arm, arm));
            c.Force = jet.Push * (jet.Thrust * gain);
            c.Torque = arm * (jet.Thrust * gain);
            Positive += Plus(c.Force);
            Negative += Plus(c.Force * -1);
            TurnPositive += Plus(c.Torque);
            TurnNegative += Plus(c.Torque * -1);
        }
        // Express moment error as force at the longest live lever, weighted four to one.
        // The floor keeps roundoff on an axial engine from making it look off-centre.
        _weightSquared = 16 / Math.Max(1e-12, longest);
    }

    internal void Direct(PartDrives drives, Double3 push, Double3 turn)
    {
        Gyro = Clip(turn, 1) * _limit;
        for (int i = 0; i < _columns.Length; i++)
        {
            if (_columns[i].Force == default) continue;
            ref readonly var jet = ref drives.Jets[i];
            Throttles[i] = Math.Clamp(Math.Max(0, Dot(push, jet.Push)) + Math.Max(0, Dot(turn, jet.Turn)), 0, 1);
        }
    }

    // Bounded least squares. Keep the six residuals instead of forming a normal matrix.
    // Start from this tick's projected translation only, so replay needs no solver history.
    internal void Solve(PartDrives drives, Double3 translation, Double3 force, Double3 torque)
    {
        if (force == default && torque == default) return;
        for (int i = 0; i < _columns.Length; i++)
        {
            ref var c = ref _columns[i];
            if (c.Force == default) continue;
            c.Inverse = 1 / (Dot(c.Force, c.Force) + _weightSquared * Dot(c.Torque, c.Torque));
            var u = Math.Clamp(Dot(translation, drives.Jets[i].Push), 0, 1);
            Throttles[i] = u;
            force -= c.Force * u;
            torque -= c.Torque * u;
        }
        for (int pass = 0; pass < 8; pass++)
        {
            Gyro = Clip(torque, _limit);
            var residual = torque - Gyro;
            int step = (pass & 1) == 0 ? 1 : -1;
            for (int i = step > 0 ? 0 : _columns.Length - 1; (uint)i < _columns.Length; i += step)
            {
                ref readonly var c = ref _columns[i];
                if (c.Inverse == 0) continue;
                var gradient = Dot(c.Force, force) + _weightSquared * Dot(c.Torque, residual);
                var old = Throttles[i];
                var next = Math.Clamp(old + gradient * c.Inverse, 0, 1);
                Throttles[i] = next;
                force -= c.Force * (next - old);
                residual -= c.Torque * (next - old);
            }
            torque = residual + Gyro;
        }
        Gyro = Clip(torque, _limit);
    }

    // Only the final throttles buy motion. The optimizer's residual is never applied to the hull.
    internal void Deliver(PartDrives drives, double scale, Span<double> burn, out Double3 force, out Double3 torque)
    {
        force = default;
        Gyro *= scale;
        torque = Gyro;
        burn.Clear();
        for (int i = 0; i < _columns.Length; i++)
        {
            var u = Throttles[i] *= scale;
            force += _columns[i].Force * u;
            torque += _columns[i].Torque * u;
            burn[(int)drives.Jets[i].Fuel] += drives.Jets[i].Burn * u;
        }
    }
}
