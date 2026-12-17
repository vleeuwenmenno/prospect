namespace Prospect.Game.World;

using static PartAllocator;
using static PartPose;

/// <summary>One part hull and its reusable flight scratch. Positions track the command pivot,
/// velocities the live mass centre. All angular quantities are in ship axes.</summary>
internal sealed class PartFlight
{
    private const double Dt = HullSim.Dt;
    private readonly PartDrives _drives;
    private readonly FlightRules _rules;
    private readonly PartMassSums _sums;
    private readonly double[] _fills;
    private readonly PartAllocator _allocator;

    internal readonly ulong[] Alive;
    internal readonly double[] Kilograms;
    internal Double3 Position, Velocity, Spin;
    internal PartPose Orientation = Frame(default, default);
    internal double Energy, Heat;
    internal bool Boosting, Locked;
    internal PartMass Mass;
    internal PowerFlow Power;
    internal FuelFlow Fuel;
    internal Double3 Force, Torque;
    internal double SpeedLimit;
    internal ReadOnlySpan<double> Throttles => _allocator.Throttles;
    internal Double3 Gyro => _allocator.Gyro;

    internal PartFlight(PartDrives drives, FlightRules rules)
    {
        _drives = drives;
        _rules = rules;
        _allocator = new(drives.Jets.Length);
        _sums = new(drives.Tree);
        Alive = new ulong[BlockSet.WordCount(drives.Tree.Parts.Length)];
        BlockSet.Fill(Alive, drives.Tree.Parts.Length);
        _fills = new double[_sums.TankCount];
        Kilograms = new double[_fills.Length];
        for (int i = 0; i < Kilograms.Length; i++) Kilograms[i] = drives.Tanks[i].Capacity;
        foreach (var module in drives.Modules) Energy += module.Storage;
        Mass = Refresh();
    }

    private PartMass Refresh()
    {
        for (int i = 0; i < _fills.Length; i++)
        {
            var tank = _drives.Tanks[i];
            if (!BlockSet.Has(Alive, tank.Block)) Kilograms[i] = 0;
            _fills[i] = Kilograms[i] / tank.Capacity;
        }
        return _sums.Refresh(Alive, _fills);
    }

    private static double Peak(Double3 v) => Math.Max(v.X, Math.Max(v.Y, v.Z));
    private static Double3 Local(in PartPose p, Double3 v) => new(Dot(v, p.X), Dot(v, p.Y), Dot(v, p.Z));
    internal static Double3 Multiply(in InertiaTensor i, Double3 a) => new(
        i.XX * a.X + i.XY * a.Y + i.XZ * a.Z,
        i.XY * a.X + i.YY * a.Y + i.YZ * a.Z,
        i.XZ * a.X + i.YZ * a.Y + i.ZZ * a.Z);

    // As in HullField.Refit, a different centre samples a different point velocity.
    private void Refit()
    {
        var previous = Mass.Center;
        Mass = Refresh();
        Velocity += Orientation.Turn(Cross(Spin, Mass.Center - previous));
    }

    internal void Step(in FlightInput input, bool computerOff = false, bool cold = false)
    {
        Refit();
        Span<double> held = stackalloc double[Fuels.Count + 1];
        TankFuel.Sum(Kilograms, _drives.Tanks, held);

        double generated = 0, storage = 0, gyro = 0, gyroPower = 0;
        foreach (var m in _drives.Modules)
        {
            if (!BlockSet.Has(Alive, m.Owner)) continue;
            generated += m.Generation;
            storage += m.Storage;
            gyro += m.Torque;
            gyroPower += m.Power;
        }
        Energy = Math.Min(storage, Energy);
        // Gyros are always-on loads like block gyros. A dead bus cannot turn a wheel.
        if (gyroPower > generated && Energy + (generated - gyroPower) * Dt <= 0)
            gyro *= generated / gyroPower;
        var push = new Double3(input.Strafe, input.Vertical, -input.Forward) * (1d / 127);
        var turn = new Double3(input.Pitch, -input.Yaw, -input.Roll) * (1d / 127);
        bool damp = input.Dampeners && !computerOff;
        _allocator.Prepare(_drives, Mass.Center, Alive, held, gyro, 1);
        var plus = _allocator.Positive;
        var minus = _allocator.Negative;
        var strongest = Mass.Mass == 0 ? 0 : Math.Max(Peak(plus), Peak(minus)) / Mass.Mass;
        var boost = input.Boost && !Locked && Energy > 0 && (Boosting || Energy >= storage * _rules.BoostEnergyFloor)
            && (Asked(push.X, plus.X, minus.X) || Asked(push.Y, plus.Y, minus.Y) || Asked(push.Z, plus.Z, minus.Z));
        if (boost) _allocator.Prepare(_drives, Mass.Center, Alive, held, gyro, _rules.BoostThrustMultiplier);
        SpeedLimit = _rules.SpeedPerRootAcceleration * Math.Sqrt(strongest) * (boost ? _rules.BoostSpeedMultiplier : 1);
        if (damp && (Energy > 0 || generated > gyroPower)) Settle(push);
        if (computerOff) _allocator.Direct(_drives, push, turn);
        else if (Mass.Mass > 0) Steer(push, turn, damp);

        // After idle loads, a flat battery cuts all jets to the remaining generation.
        double demand = 0;
        for (int i = 0; i < _drives.Jets.Length; i++) demand += _allocator.Throttles[i] * _drives.Jets[i].Power;
        if (boost) demand *= _rules.BoostPowerMultiplier;
        var available = Math.Max(0, Energy + (generated - gyroPower - demand) * Dt);
        var scale = available == 0 && demand > 0 ? Math.Clamp((generated - gyroPower) / demand, 0, 1) : 1;
        Energy = Math.Min(available, storage);
        Power = new() { Generated = (float)generated, Idle = (float)gyroPower, Thrust = (float)(scale * demand) };
        Boosting = boost && available > 0;
        Heat = Math.Clamp(Heat + Dt * (boost ? (cold ? _rules.ColdCloudHeating : 1d) / _rules.BoostHeatSeconds
            : -(cold ? _rules.ColdCloudCooling : 1d) / _rules.CoolSeconds), 0, 1);
        if (Heat == 1) Locked = true;
        else if (Heat <= FlightModel.BoostUnlockHeat) Locked = false;

        Span<double> burn = stackalloc double[Fuels.Count + 1];
        _allocator.Deliver(_drives, scale, burn, out Force, out Torque);
        Drain(held, burn, boost);
        if (Mass.Mass > 0) Integrate(damp, strongest);
        // A snapshot at the tick boundary must refer to the remaining fuel, so a
        // replay never needs the last tick's centre as hidden state.
        if (burn.ContainsAnyExcept(0d)) Refit();
    }

    private static bool Asked(double key, double plus, double minus) => key > 0 && plus > 0 || key < 0 && minus > 0;

    private void Drain(ReadOnlySpan<double> held, Span<double> burn, bool boost)
    {
        Span<double> capacity = stackalloc double[Fuels.Count + 1];
        capacity.Clear();
        foreach (var tank in _drives.Tanks)
            if (BlockSet.Has(Alive, tank.Block)) capacity[(int)tank.Kind] += tank.Capacity;
        if (boost)
            for (int i = 1; i < burn.Length; i++) burn[i] *= _rules.BoostFuelMultiplier;
        Fuel = new() { Capacity = TankFuel.Fuel(capacity), Burn = TankFuel.Fuel(burn) };
        for (int i = 1; i < burn.Length; i++) burn[i] *= Dt;
        Fuel.Amount = TankFuel.Drain(Kilograms, _drives.Tanks, held, TankFuel.Fuel(burn));
    }

    // Match FlightModel.Drive at rest. Only an uncommanded axis with a powered
    // opposing jet can shed the last rounding drift without burning fuel.
    private void Settle(Double3 push)
    {
        if (Velocity == default) return;
        static double Axis(double v, double key, double plus, double minus) =>
            key == 0 && Math.Abs(v) < FlightModel.RestSpeed && (v > 0 ? minus : plus) > 0 ? 0 : v;

        var p = _allocator.Positive;
        var n = _allocator.Negative;
        var v = Local(Orientation, Velocity);
        var settled = new Double3(Axis(v.X, push.X, p.X, n.X), Axis(v.Y, push.Y, p.Y, n.Y), Axis(v.Z, push.Z, p.Z, n.Z));
        if (settled != v) Velocity = Orientation.Turn(settled);
    }

    private void Steer(Double3 push, Double3 turn, bool damp)
    {
        var v = Local(Orientation, Velocity);
        var p = _allocator.Positive;
        var n = _allocator.Negative;
        double Request(double key, double speed, double plus, double minus)
        {
            if (key != 0) return key * (key > 0 ? plus : minus);
            if (!damp || Math.Abs(speed) < FlightModel.RestSpeed) return 0;
            return Math.Clamp(-speed * Mass.Mass / Dt, -minus, plus);
        }
        var force = new Double3(Request(push.X, v.X, p.X, n.X), Request(push.Y, v.Y, p.Y, n.Y),
            Request(push.Z, v.Z, p.Z, n.Z));

        var inertia = Mass.Inertia;
        p = _allocator.TurnPositive;
        n = _allocator.TurnNegative;
        double Turn(double key, double speed, double plus, double minus, double moment)
        {
            var rate = _rules.TurnRatePerRootAcceleration * Math.Sqrt((key > 0 ? plus : minus) / moment);
            return Math.Clamp((key * rate - speed) / Dt, -minus / moment, plus / moment);
        }
        var alpha = new Double3(Turn(turn.X, Spin.X, p.X, n.X, inertia.XX),
            Turn(turn.Y, Spin.Y, p.Y, n.Y, inertia.YY), Turn(turn.Z, Spin.Z, p.Z, n.Z, inertia.ZZ));
        var torque = Multiply(inertia, alpha) + Cross(Spin, Multiply(inertia, Spin));
        // Seed braking at the requested share too, including the last partial tick.
        static double Share(double f, double positive, double negative) =>
            f == 0 ? 0 : f / (f > 0 ? positive : negative);
        var seed = new Double3(Share(force.X, _allocator.Positive.X, _allocator.Negative.X),
            Share(force.Y, _allocator.Positive.Y, _allocator.Negative.Y),
            Share(force.Z, _allocator.Positive.Z, _allocator.Negative.Z));
        _allocator.Solve(_drives, seed, force, torque);
    }

    private void Integrate(bool damp, double strongest)
    {
        var old = Orientation;
        var speedBefore = Velocity.Length;
        Velocity += old.Turn(Force) * (Dt / Mass.Mass);
        var speed = Velocity.Length;
        var cap = Math.Max(SpeedLimit, speedBefore);
        if (speed > cap)
        {
            Velocity *= cap / speed;
            speed = cap;
        }
        if (damp && speed > SpeedLimit)
            Velocity *= Math.Max(SpeedLimit, speed - strongest * BoxHullSums.ShedShare * Dt) / speed;

        // Advance the local spin before turning, as in FlightModel. Transport the kicked
        // momentum into the new axes instead of accumulating Euler drift in free rotation.
        var inertia = Mass.Inertia;
        var momentum = Multiply(inertia, Spin);
        var next = Spin + inertia.Solve(Torque - Cross(Spin, momentum)) * Dt;
        var half = next * (.5 * Dt);
        if (Dot(half, half) > 2.5e-15)
        {
            // Unit quaternion proportional to (half, 1). Its angle is 2 atan(|half|),
            // within O(dt³) of the axis-angle step, without platform trigonometry.
            double factor = 2 / (1 + Dot(half, half));
            Double3 Rotate(Double3 axis) => old.Turn(axis + Cross(half, axis + Cross(half, axis)) * factor);
            var x = Rotate(new(1, 0, 0));
            x *= 1 / x.Length;
            var z = Cross(x, Rotate(new(0, 1, 0)));
            z *= 1 / z.Length;
            Orientation = new(default, x, Cross(z, x), z);
            Spin = inertia.Solve(Local(Orientation, old.Turn(momentum + Torque * Dt)));
        }
        else Spin = next;
        Position += Velocity * Dt + (old.Turn(Mass.Center) - Orientation.Turn(Mass.Center));
    }
}
