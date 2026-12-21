namespace Prospect.Game.World;

using static PartAllocator;
using static PartPose;

/// <summary>How a part hull moves and what its battery and drives hold at a tick boundary. With the live owner
/// bits and the tank levels this is all the next tick starts from.</summary>
internal readonly record struct PartMotion(Double3 Position, Double3 Velocity, Double3 Spin, PartPose Orientation,
    double Energy, double Heat, bool Boosting, bool Locked);

/// <summary>One part hull and its reusable flight scratch. Positions track the command pivot,
/// velocities the live mass centre. All angular quantities are in ship axes. The mass always belongs to the live
/// parts and tank levels: whatever changes those goes through <see cref="Step"/>, <see cref="Lose"/> or
/// <see cref="Restore"/>.</summary>
internal sealed class PartFlight
{
    private const double Dt = HullSim.Dt;

    /// <summary>Spin about each ship axis below this, in rad/s, is rest, as <see cref="FlightModel.RestSpeed"/> is
    /// for drift. It moves a hull's end ten metres out at that same speed.</summary>
    internal const double RestSpin = 1e-5;

    /// <summary>How fast a hull above its rated speed sheds the excess, as a share of its strongest acceleration.</summary>
    internal const float ShedShare = 1.125f;

    // Below this, in m/s, a hull without a working gyro may spend drift to end a spin.
    private const double SlowDrift = .01;

    private readonly PartDrives _drives;
    private readonly FlightRules _rules;
    private readonly PartMassSums _sums;
    private readonly double[] _fills;
    private readonly PartAllocator _allocator;

    private readonly ulong[] _alive;
    private readonly ulong[] _cracked;
    private readonly double[] _kilograms;

    internal ReadOnlySpan<ulong> Alive => _alive;
    internal ReadOnlySpan<double> Kilograms => _kilograms;
    internal Double3 Position, Velocity, Spin;
    internal PartPose Orientation = Frame(default, default);
    internal double Energy, Heat;

    // The hull may spend the tick's surplus on its shield before the battery clips it.
    internal double Available;
    internal bool Boosting, Locked;
    internal PartMass Mass { get; private set; }
    internal PowerFlow Power;
    internal FuelFlow Fuel;
    internal Double3 Force, Torque;
    internal double SpeedLimit;
    internal ReadOnlySpan<double> Throttles => _allocator.Throttles;
    internal Double3 Gyro => _allocator.Gyro;

    /// <summary>The layout this hull flies by.</summary>
    internal PartDrives Drives => _drives;

    /// <summary>The world's rules this hull flies under.</summary>
    internal FlightRules Rules => _rules;

    /// <summary>The most the live, fuelled nozzles could push along each ship axis in the last step, boost included.</summary>
    internal Double3 Positive => _allocator.Positive;

    /// <summary>As <see cref="Positive"/>, the other way along each axis.</summary>
    internal Double3 Negative => _allocator.Negative;

    internal PartFlight(PartDrives drives, FlightRules rules)
    {
        _drives = drives;
        _rules = rules;
        _allocator = new(drives.Jets.Length);
        _sums = new(drives.Tree);
        _alive = new ulong[BlockSet.WordCount(drives.Tree.Parts.Length)];
        BlockSet.Fill(_alive, drives.Tree.Parts.Length);
        _cracked = new ulong[_alive.Length];
        _fills = new double[_sums.TankCount];
        _kilograms = new double[_fills.Length];
        for (int i = 0; i < _kilograms.Length; i++) _kilograms[i] = drives.Tanks[i].Capacity;
        foreach (var module in drives.Modules) Energy += module.Storage;
        Mass = Refresh();
    }

    /// <summary>The motion and charge at this tick boundary.</summary>
    internal PartMotion Motion => new(Position, Velocity, Spin, Orientation, Energy, Heat, Boosting, Locked);

    /// <summary>Puts the hull where a tick boundary left it. Every later tick then gives the same bits as on the
    /// hull the state was read from.</summary>
    internal void Restore(in PartMotion motion, ReadOnlySpan<ulong> alive, ReadOnlySpan<double> kilograms, ReadOnlySpan<HoldContainer> cargo = default,
        ReadOnlySpan<OreBin> ore = default, ReadOnlySpan<ulong> cracked = default)
    {
        if (alive.Length != _alive.Length || kilograms.Length != _kilograms.Length)
            throw new ArgumentException("The owner set or tank levels do not match this part tree.");
        alive.CopyTo(_alive);
        if (cracked.IsEmpty) Array.Clear(_cracked);
        else cracked.CopyTo(_cracked);
        _payload = _sums.Payload(alive, cargo, ore);
        kilograms.CopyTo(_kilograms);
        (Position, Velocity, Spin, Orientation) = (motion.Position, motion.Velocity, motion.Spin, motion.Orientation);
        (Energy, Heat, Boosting, Locked) = (motion.Energy, motion.Heat, motion.Boosting, motion.Locked);
        // The velocity is already that of this state's centre.
        Mass = Refresh();
    }

    /// <summary>Takes parts away, with what their tanks held. The mass and the velocity of its centre change at
    /// once, so a state read before the next tick holds together.</summary>
    internal void Lose(params ReadOnlySpan<int> parts)
    {
        foreach (int part in parts)
        {
            BlockSet.Remove(_alive, part);
            BlockSet.Remove(_cracked, part);
        }

        Refit();
    }

    private PartMass _payload;

    private PartMass Refresh()
    {
        for (int i = 0; i < _fills.Length; i++)
        {
            var tank = _drives.Tanks[i];
            if (!BlockSet.Has(_alive, tank.Block)) _kilograms[i] = 0;
            _fills[i] = _kilograms[i] / tank.Capacity;
        }
        return _sums.Refresh(_alive, _fills).Merge(_payload);
    }

    /// <summary>
    /// The share a part gives of what it gives intact: all of it, or <see cref="FlightRules.CrackedOutput"/> while it is
    /// cracked. The one place the crack of a part becomes a figure: <see cref="PartHull.Figures"/>, the step and the
    /// allocator all ask it.
    /// </summary>
    internal static double Gives(FlightRules rules, ReadOnlySpan<ulong> cracked, int part) =>
        !cracked.IsEmpty && BlockSet.Has(cracked, part) ? rules.CrackedOutput : 1d;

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
        if (Mass.Mass == 0) return;
        Velocity += Orientation.Turn(Cross(Spin, Mass.Center - previous));
    }

    internal void Step(in FlightInput input, bool computerOff = false, bool cold = false, bool wreck = false)
    {
        Span<double> held = stackalloc double[Fuels.Count + 1];
        TankFuel.Sum(_kilograms, _drives.Tanks, held);
        if (wreck)
        {
            Drift(held, cold);
            return;
        }

        double generated = 0, storage = 0, gyro = 0, gyroPower = 0;
        foreach (var m in _drives.Modules)
        {
            if (!BlockSet.Has(_alive, m.Owner)) continue;
            var gives = Gives(_rules, _cracked, m.Owner);
            generated += m.Generation * gives;
            storage += m.Storage * gives;
            gyro += m.Torque * gives;
            gyroPower += m.Power;
        }
        Energy = Math.Min(storage, Energy);
        // Gyros are always-on loads like block gyros. A dead bus cannot turn a wheel.
        if (gyroPower > generated && Energy + (generated - gyroPower) * Dt <= 0)
            gyro *= generated / gyroPower;
        var push = new Double3(input.Strafe, input.Vertical, -input.Forward) * (1d / 127);
        var turn = new Double3(input.Pitch, -input.Yaw, -input.Roll) * (1d / 127);
        bool damp = input.Dampeners && !computerOff;
        _allocator.Prepare(_drives, Mass.Center, _alive, held, gyro, 1, _cracked, _rules.CrackedOutput);
        var plus = _allocator.Positive;
        var minus = _allocator.Negative;
        var strongest = Mass.Mass == 0 ? 0 : Math.Max(Peak(plus), Peak(minus)) / Mass.Mass;
        var boost = input.Boost && !Locked && Energy > 0 && (Boosting || Energy >= storage * _rules.BoostEnergyFloor)
            && (Asked(push.X, plus.X, minus.X) || Asked(push.Y, plus.Y, minus.Y) || Asked(push.Z, plus.Z, minus.Z));
        if (boost) _allocator.Prepare(_drives, Mass.Center, _alive, held, gyro, _rules.BoostThrustMultiplier, _cracked, _rules.CrackedOutput);
        SpeedLimit = _rules.SpeedPerRootAcceleration * Math.Sqrt(strongest) * (boost ? _rules.BoostSpeedMultiplier : 1);
        // Whether the idle loads leave anything for the jets this tick.
        bool powered = Energy + (generated - gyroPower) * Dt > 0;
        if (damp && powered) Settle(push);
        if (computerOff) _allocator.Direct(_drives, push, turn);
        else if (Mass.Mass > 0) Steer(push, turn, gyro, damp, powered || gyro > 0);

        // After idle loads, a flat battery cuts all jets to the remaining generation. The wheels are an idle load:
        // they already have their share.
        double demand = 0;
        for (int i = 0; i < _drives.Jets.Length; i++) demand += _allocator.Throttles[i] * _drives.Jets[i].Power;
        if (boost) demand *= _rules.BoostPowerMultiplier;
        var available = Math.Max(0, Energy + (generated - gyroPower - demand) * Dt);
        var scale = available == 0 && demand > 0 ? Math.Clamp((generated - gyroPower) / demand, 0, 1) : 1;
        Available = available;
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
        var leaked = Leak();
        if (Mass.Mass > 0) Integrate(damp, strongest);
        // The state at a tick boundary belongs to the fuel that is left, as Lose sees to for the parts,
        // so a replay never needs an older centre.
        if (leaked || burn.ContainsAnyExcept(0d)) Refit();
    }

    // A tick of a wreck, which has no working system, as a block wreck has none (FlightParams.MakeWreck): no
    // reactor, battery, wheel or jet does anything, whatever the input asks and whatever parts are left. It keeps
    // its speed and turns freely, holds no charge, cools, and burns nothing: its tanks stay as they are to the bit.
    private void Drift(ReadOnlySpan<double> held, bool cold)
    {
        _allocator.Idle();
        Available = Energy = 0;
        Power = default;
        Boosting = false;
        SpeedLimit = 0;
        Heat = Math.Clamp(Heat - Dt * (cold ? _rules.ColdCloudCooling : 1d) / _rules.CoolSeconds, 0, 1);
        if (Heat == 1) Locked = true;
        else if (Heat <= FlightModel.BoostUnlockHeat) Locked = false;
        Force = Torque = default;
        Span<double> burn = stackalloc double[Fuels.Count + 1];
        burn.Clear();
        Drain(held, burn, boost: false);
        if (Mass.Mass > 0) Integrate(damp: false, strongest: 0);
    }

    private static bool Asked(double key, double plus, double minus) => key > 0 && plus > 0 || key < 0 && minus > 0;

    private void Drain(ReadOnlySpan<double> held, Span<double> burn, bool boost)
    {
        Span<double> capacity = stackalloc double[Fuels.Count + 1];
        capacity.Clear();
        foreach (var tank in _drives.Tanks)
            if (BlockSet.Has(_alive, tank.Block)) capacity[(int)tank.Kind] += tank.Capacity;
        if (boost)
            for (int i = 1; i < burn.Length; i++) burn[i] *= _rules.BoostFuelMultiplier;
        Fuel = new() { Capacity = TankFuel.Fuel(capacity), Burn = TankFuel.Fuel(burn) };
        for (int i = 1; i < burn.Length; i++) burn[i] *= Dt;
        Fuel.Amount = TankFuel.Drain(_kilograms, _drives.Tanks, held, TankFuel.Fuel(burn));
    }

    // A cracked tank lets go of its fuel into space, at one rate however much is left, until it is empty. It leaves
    // with the ship's own velocity, so it pushes nothing. What went is in the books beside the burn. A wreck's tanks
    // do not leak (Drift), and no step is taken in the tunnel.
    private bool Leak()
    {
        Span<double> lost = stackalloc double[Fuels.Count + 1];
        lost.Clear();
        var any = false;
        for (int i = 0; i < _kilograms.Length; i++)
        {
            ref readonly var tank = ref _drives.Tanks[i];
            if (_kilograms[i] == 0 || !BlockSet.Has(_cracked, tank.Block)) continue;
            var gone = Math.Min(_kilograms[i], tank.Capacity / (double)_rules.CrackedTankSeconds * Dt);
            _kilograms[i] -= gone;
            lost[(int)tank.Kind] += gone / Dt;
            any = true;
        }

        if (!any) return false;
        Fuel.Leak = TankFuel.Fuel(lost);
        Fuel.Amount = TankFuel.Total(_kilograms, _drives.Tanks);
        return true;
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

    // The last turn rate goes as Settle takes the last drift, once nothing else is asked of the jets. A push may
    // spin the hull that slowly each tick, and wiping that away would balance it for nothing.
    private bool SettleSpin()
    {
        if (Math.Abs(Spin.X) >= RestSpin || Math.Abs(Spin.Y) >= RestSpin || Math.Abs(Spin.Z) >= RestSpin) return false;
        static double Axis(double speed, double plus, double minus) => (speed > 0 ? minus : plus) > 0 ? 0 : speed;
        var p = _allocator.TurnPositive;
        var n = _allocator.TurnNegative;
        Spin = new(Axis(Spin.X, p.X, n.X), Axis(Spin.Y, p.Y, n.Y), Axis(Spin.Z, p.Z, n.Z));
        return true;
    }

    private void Steer(Double3 push, Double3 turn, double gyro, bool damp, bool powered)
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
        if (powered && force == default && turn == default && SettleSpin()) return;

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
        _allocator.Solve(force, torque);
        // A turn the player asks for comes first, also where it pushes the ship along a drift nothing can brake.
        if (push != default || turn != default || !damp) return;

        // Each axis brakes as hard as it can, so together they may not point against the drift, and a ship that
        // can only half obey might answer with a push along it. It then brakes straight against the whole drift, as
        // hard as its weakest axis allows. The best answer to that adds speed only where killing a spin does.
        bool Quickens()
        {
            var given = _allocator.Push();
            return Dot(given, v * 2 + given * (Dt / Mass.Mass)) > 0;
        }
        if (!Quickens()) return;
        double share = 1;
        void Weakest(double asked, double speed)
        {
            if (asked != 0) share = Math.Min(share, asked / (-speed * Mass.Mass / Dt));
        }
        Weakest(force.X, v.X);
        Weakest(force.Y, v.Y);
        Weakest(force.Z, v.Z);
        var straight = v * (-share * Mass.Mass / Dt);
        _allocator.Solve(straight, torque);
        // Killing a spin with jets can push the ship along. The end of a spin no wheel can take may do that, once
        // the ship is nearly at rest. Otherwise the jets brake and leave the spin to the wheels. The wheels can always meet that part of the order, so the jets give the best answer to
        // a force straight against the drift, which never adds speed.
        if (gyro == 0 && v.Length < SlowDrift || !Quickens()) return;
        _allocator.Solve(straight, Clip(torque, gyro));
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
            Velocity *= Math.Max(SpeedLimit, speed - strongest * ShedShare * Dt) / speed;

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
