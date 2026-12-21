namespace Prospect.Game.World;

using static PartPose;

/// <summary>One tick's force and moment columns in ship axes, with a signed gyro on each axis.</summary>
internal sealed class PartAllocator(int count)
{
    /// <summary>The most Newton steps one solve may take, so its cost is bounded. The hardest of some 150,000
    /// random layouts and orders took 40, the median eleven.</summary>
    internal const int MaxSteps = 48;

    // What a full throttle costs beside the same error in force from the strongest jet. It only settles what the
    // force and torque leave open: opposed jets stay shut, and alike jets share a load evenly.
    private const double Effort = 1e-7;

    // The share of the order still owed at which the answer is exact for play, and how many times that is left to
    // rounding once a whole Newton step met no stop, when no further step can win anything.
    private const double Tolerance = 1e-9, Rounding = 1000;

    // A throttle this near a stop is at it. Near the lower one it is a share of the order beside the strongest jet:
    // a small order is all small throttles, and shutting some of them would spoil the balance of the rest.
    private const double Closed = 1e-8;

    // An order below this, beside the strongest jet, is none. Squares of much smaller ones underflow.
    private const double Least = 1e-12;

    private const int Rows = 6;

    private struct Column
    {
        internal double Force0, Force1, Force2, Torque0, Torque1, Torque2; // A unit vector over the six rows.
        internal double Size;   // How far the whole jet moves the rows, beside the strongest jet. Zero if it cannot fire.
        internal double Asked;  // The throttle before its limits.
        internal Double3 Force, Torque;

        internal readonly double Dot(ReadOnlySpan<double> v) => Force0 * v[0] + Force1 * v[1] + Force2 * v[2]
            + Torque0 * v[3] + Torque1 * v[4] + Torque2 * v[5];
    }

    // A place along a search line where its slope bends or jumps.
    private readonly record struct Turn(double Along, double Bend, double Jump);

    private readonly Column[] _columns = new Column[count];
    private readonly Turn[] _bends = new Turn[2 * count + 3];
    internal readonly double[] Throttles = new double[count];
    internal Double3 Gyro;
    internal Double3 Positive, Negative, TurnPositive, TurnNegative;
    private Double3 _wanted;
    private bool _direct;
    private double _limit, _weight;

    /// <summary>Newton steps the last solve took.</summary>
    internal int Steps { get; private set; }

    internal static double Dot(Double3 a, Double3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    private static Double3 Plus(Double3 a) => new(Math.Max(0, a.X), Math.Max(0, a.Y), Math.Max(0, a.Z));
    internal static Double3 Clip(Double3 a, double limit) => new(Math.Clamp(a.X, -limit, limit),
        Math.Clamp(a.Y, -limit, limit), Math.Clamp(a.Z, -limit, limit));

    // A cracked jet pushes with a share of its thrust and burns and draws what it always did (Deliver).
    internal void Prepare(PartDrives drives, Double3 center, ReadOnlySpan<ulong> alive,
        ReadOnlySpan<double> held, double gyro, double gain, ReadOnlySpan<ulong> cracked = default, double crackedShare = 1)
    {
        _limit = gyro;
        _direct = false;
        Steps = 0;
        _wanted = Gyro = Positive = Negative = default;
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
            var thrust = jet.Thrust * gain * (!cracked.IsEmpty && BlockSet.Has(cracked, jet.Owner) ? crackedShare : 1);
            c.Force = jet.Push * thrust;
            c.Torque = arm * thrust;
            Positive += Plus(c.Force);
            Negative += Plus(c.Force * -1);
            TurnPositive += Plus(c.Torque);
            TurnNegative += Plus(c.Torque * -1);
        }
        // Express moment error as force at the longest live lever, weighted four to one.
        // The floor keeps roundoff on an axial engine from making it look off-centre.
        _weight = Math.Sqrt(16 / Math.Max(1e-12, longest));
    }

    /// <summary>
    /// In place of <see cref="Prepare"/> for a hull with no working system: no jet and no wheel can give anything,
    /// and none is asked to.
    /// </summary>
    internal void Idle()
    {
        _limit = 0;
        _direct = false;
        Steps = 0;
        _wanted = Gyro = Positive = Negative = TurnPositive = TurnNegative = default;
        Array.Clear(_columns);
        Array.Clear(Throttles);
    }

    internal void Direct(PartDrives drives, Double3 push, Double3 turn)
    {
        _direct = true;
        Gyro = Clip(turn, 1) * _limit;
        for (int i = 0; i < _columns.Length; i++)
        {
            if (_columns[i].Force == default) continue;
            ref readonly var jet = ref drives.Jets[i];
            Throttles[i] = Math.Clamp(Math.Max(0, Dot(push, jet.Push)) + Math.Max(0, Dot(turn, jet.Turn)), 0, 1);
        }
    }

    // Bounded least squares: the throttles from 0 to 1 and the gyro torque within its limit whose force and torque
    // miss the order by the least. Sweeping the jets one at a time creeps when their levers are nearly parallel, so
    // solve the dual, which has six unknowns however many jets there are. A price per row sets every throttle at
    // once (the price along its column, cut to 0 and 1), and the prices that deliver the order are
    // the least point of a convex, piecewise quadratic function. Newton steps with an exact line search reach it
    // in a few passes over the jets, each adding the jets that are between their stops into a six by six matrix.
    // A gyro is free, so its price is exactly zero until it saturates, and its axis is then left out.
    // Only this tick's order and columns go in, so a replay needs no solver history.
    // A second order in one tick starts from zero too: the first one's prices proved a slower start.
    internal void Solve(Double3 force, Double3 torque)
    {
        Array.Clear(Throttles);
        Steps = 0;
        _wanted = torque;
        if (force == default && torque == default) return;
        double strongest = 0, reach = 0;
        for (int i = 0; i < _columns.Length; i++)
        {
            ref var c = ref _columns[i];
            if (c.Force == default) continue;
            var t = c.Torque * _weight;
            c.Size = Math.Sqrt(Dot(c.Force, c.Force) + Dot(t, t));
            (c.Force0, c.Force1, c.Force2) = (c.Force.X / c.Size, c.Force.Y / c.Size, c.Force.Z / c.Size);
            (c.Torque0, c.Torque1, c.Torque2) = (t.X / c.Size, t.Y / c.Size, t.Z / c.Size);
            strongest = Math.Max(strongest, c.Size);
            reach += c.Size;
        }
        if (strongest == 0) return;
        for (int i = 0; i < _columns.Length; i++) _columns[i].Size /= strongest;

        double unit = 1 / strongest, limit = _limit * _weight * unit;
        Span<double> order = [force.X * unit, force.Y * unit, force.Z * unit,
            torque.X * _weight * unit, torque.Y * _weight * unit, torque.Z * _weight * unit];
        double largest = 0;
        foreach (double row in order) largest = Math.Max(largest, Math.Abs(row));
        if (largest < Least) return;
        // Orders far beyond what the ship can give must not excuse a miss in what it can.
        double enough = Math.Min(largest, reach * unit + limit) * Tolerance;

        Span<double> price = stackalloc double[Rows];
        Span<double> owed = stackalloc double[Rows];
        Span<double> step = stackalloc double[Rows];
        Span<double> curve = stackalloc double[Rows * Rows];
        price.Clear();
        bool again = false, whole = false;
        for (Steps = 0; Steps < MaxSteps; Steps++)
        {
            Measure(order, price, owed, curve);
            int idle = 0;
            double worst = 0;
            for (int k = 0; k < Rows; k++)
            {
                // A wheel within its limit takes what its axis is owed. A saturated one gives its limit.
                if (k >= 3)
                {
                    owed[k] -= price[k] == 0 ? Math.Clamp(owed[k], -limit, limit) : Math.CopySign(limit, price[k]);
                    if (price[k] == 0 && owed[k] == 0) idle |= 1 << k;
                }
                worst = Math.Max(worst, Math.Abs(owed[k]));
            }
            if (worst <= enough * (whole ? Rounding : 1))
            {
                if (again) break;
                // The penalty left the answer a hair short, more where the levers nearly line up. Asking for that
                // much more takes it away, mostly in one step, and moves nothing that was out of reach anyway.
                again = true;
                whole = false;
                for (int k = 0; k < Rows; k++) order[k] += Effort * price[k];
                continue;
            }
            Direction(curve, owed, price, idle, step);
            if (!Advance(price, step, owed, limit, out whole)) break;
        }

        double shut = Closed * Math.Min(1, largest);
        for (int i = 0; i < _columns.Length; i++)
        {
            ref readonly var c = ref _columns[i];
            if (c.Size == 0) continue;
            // Rounding in the prices must neither crack a shut valve nor hold a full one short.
            var u = c.Dot(price);
            Throttles[i] = u < shut ? 0 : u > 1 - Closed ? 1 : u;
        }
    }

    // What the order is still owed at these prices, before the gyros, and how that changes with them.
    private void Measure(ReadOnlySpan<double> order, ReadOnlySpan<double> price, Span<double> owed, Span<double> curve)
    {
        curve.Clear();
        for (int k = 0; k < Rows; k++)
        {
            owed[k] = order[k] - Effort * price[k];
            curve[k * Rows + k] = Effort;
        }
        for (int i = 0; i < _columns.Length; i++)
        {
            ref var c = ref _columns[i];
            if (c.Size == 0) continue;
            c.Asked = c.Dot(price);
            if (c.Asked > 0)
            {
                double given = Math.Min(c.Asked, 1) * c.Size;
                owed[0] -= c.Force0 * given;
                owed[1] -= c.Force1 * given;
                owed[2] -= c.Force2 * given;
                owed[3] -= c.Torque0 * given;
                owed[4] -= c.Torque1 * given;
                owed[5] -= c.Torque2 * given;
            }
            if (c.Asked is < 0 or > 1) continue;
            double a = c.Force0 * c.Size;
            curve[0] += a * c.Force0;
            a = c.Force1 * c.Size;
            curve[6] += a * c.Force0;
            curve[7] += a * c.Force1;
            a = c.Force2 * c.Size;
            curve[12] += a * c.Force0;
            curve[13] += a * c.Force1;
            curve[14] += a * c.Force2;
            a = c.Torque0 * c.Size;
            curve[18] += a * c.Force0;
            curve[19] += a * c.Force1;
            curve[20] += a * c.Force2;
            curve[21] += a * c.Torque0;
            a = c.Torque1 * c.Size;
            curve[24] += a * c.Force0;
            curve[25] += a * c.Force1;
            curve[26] += a * c.Force2;
            curve[27] += a * c.Torque0;
            curve[28] += a * c.Torque1;
            a = c.Torque2 * c.Size;
            curve[30] += a * c.Force0;
            curve[31] += a * c.Force1;
            curve[32] += a * c.Force2;
            curve[33] += a * c.Torque0;
            curve[34] += a * c.Torque1;
            curve[35] += a * c.Torque2;
        }
    }

    // The Newton step over the rows that are not idle. A wheel leaving zero must leave toward what it is owed,
    // else its axis stays idle this time. Each pass idles at least one more of the three axes.
    private static void Direction(ReadOnlySpan<double> curve, ReadOnlySpan<double> owed, ReadOnlySpan<double> price,
        int idle, Span<double> step)
    {
        Span<double> root = stackalloc double[Rows * Rows];
        for (; ; )
        {
            for (int i = 0; i < Rows; i++)
            {
                step[i] = 0;
                if ((idle >> i & 1) != 0) continue;
                double b = owed[i];
                for (int j = 0; j <= i; j++)
                {
                    if ((idle >> j & 1) != 0) continue;
                    double sum = curve[i * Rows + j];
                    for (int k = 0; k < j; k++)
                        if ((idle >> k & 1) == 0) sum -= root[i * Rows + k] * root[j * Rows + k];
                    // A row no free jet reaches keeps only its effort term. Do not let rounding eat that.
                    root[i * Rows + j] = i == j ? Math.Sqrt(Math.Max(sum, Effort * .001)) : sum / root[j * Rows + j];
                    if (j < i) b -= root[i * Rows + j] * step[j];
                }
                step[i] = b / root[i * Rows + i];
            }
            for (int i = Rows - 1; i >= 0; i--)
            {
                if ((idle >> i & 1) != 0) continue;
                double b = step[i];
                for (int k = i + 1; k < Rows; k++)
                    if ((idle >> k & 1) == 0) b -= root[k * Rows + i] * step[k];
                step[i] = b / root[i * Rows + i];
            }
            int wrong = 0;
            for (int k = 3; k < Rows; k++)
                if (price[k] == 0 && step[k] * owed[k] < 0) wrong |= 1 << k;
            if (wrong == 0) return;
            idle |= wrong;
        }
    }

    // Moves the prices to the least point along the step. The slope there only rises: steadily between the jets'
    // stops, by a jump where a wheel's price changes sign. So the least point is found exactly by halving the list
    // of those places. "Whole" says the step went all the way, no further, and met none of them. False when rounding leaves
    // nothing to gain.
    private bool Advance(Span<double> price, ReadOnlySpan<double> step, ReadOnlySpan<double> owed, double limit,
        out bool whole)
    {
        // The slope a distance t along the line is at + bend * t until the next bend.
        double at = 0, bend = 0;
        int count = 0;
        for (int k = 0; k < Rows; k++)
        {
            at -= owed[k] * step[k];
            bend += Effort * step[k] * step[k];
            if (k >= 3 && price[k] * step[k] < 0)
                _bends[count++] = new(-price[k] / step[k], 0, 2 * limit * Math.Abs(step[k]));
        }
        whole = true;
        for (int i = 0; i < count; i++) whole &= _bends[i].Along > 1;
        if (!(at < 0)) return false;
        double least = bend;
        for (int i = 0; i < _columns.Length; i++)
        {
            ref readonly var c = ref _columns[i];
            if (c.Size == 0) continue;
            double change = c.Dot(step);
            // Measure the throttle from the stop it is moving away from.
            double from = change > 0 ? c.Asked : 1 - c.Asked;
            double speed = Math.Abs(change), weight = change * change * c.Size;
            if (!(from < 1) || weight == 0) continue;
            if (from < 0) _bends[count++] = new(-from / speed, weight, 0);
            else bend += weight;
            _bends[count++] = new((1 - from) / speed, -weight, 0);
            whole &= (from < 0 ? -from : 1 - from) > speed;
        }

        // A whole Newton step is the best first guess.
        double cut = 1;
        for (; ; )
        {
            double start = at, rise = bend, jump = 0;
            for (int i = 0; i < count; i++)
            {
                ref readonly var b = ref _bends[i];
                if (b.Along > cut) continue;
                if (b.Along == cut) jump += b.Jump;
                else start += b.Jump;
                start -= b.Bend * b.Along;
                rise += b.Bend;
            }
            double slope = start + rise * cut;
            bool past = slope >= 0;
            if (!past && slope + jump >= 0)
            {
                // The wheel comes to rest inside its limit, at a price of exactly zero.
                whole = false;
                for (int k = 0; k < Rows; k++)
                    price[k] = k >= 3 && price[k] * step[k] < 0 && -price[k] / step[k] == cut ? 0 : price[k] + cut * step[k];
                return true;
            }
            if (!past) (at, bend) = (start + jump, rise);
            int kept = 0;
            for (int i = 0; i < count; i++)
                if (past ? _bends[i].Along < cut : _bends[i].Along > cut) _bends[kept++] = _bends[i];
            count = kept;
            if (count == 0) break;
            cut = _bends[count / 2].Along;
        }
        double distance = -at / Math.Max(bend, least);
        whole &= distance < 1 + 1e-6;
        for (int k = 0; k < Rows; k++) price[k] += distance * step[k];
        return true;
    }

    /// <summary>The force of the throttles as they stand.</summary>
    internal Double3 Push()
    {
        var force = default(Double3);
        for (int i = 0; i < _columns.Length; i++) force += _columns[i].Force * Throttles[i];
        return force;
    }

    // Only the final throttles buy motion. The optimizer's residual is never applied to the hull. With the computer
    // on, the wheels answer what the jets really gave, so a cut in the jets' power leaves the ship as steady as the
    // wheels can hold it. With it off they give what the keys asked.
    internal void Deliver(PartDrives drives, double scale, Span<double> burn, out Double3 force, out Double3 torque)
    {
        force = default;
        torque = default;
        burn.Clear();
        for (int i = 0; i < _columns.Length; i++)
        {
            var u = Throttles[i] *= scale;
            force += _columns[i].Force * u;
            torque += _columns[i].Torque * u;
            burn[(int)drives.Jets[i].Fuel] += drives.Jets[i].Burn * u;
        }
        if (!_direct) Gyro = Clip(_wanted - torque, _limit);
        torque += Gyro;
    }
}
