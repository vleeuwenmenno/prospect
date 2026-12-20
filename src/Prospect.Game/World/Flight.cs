using System.Numerics;
using System.Text.Json;
using Prospect.Engine.Net;

namespace Prospect.Game.World;

/// <summary>
/// One tick of pilot input, quantised to the bytes that travel on the wire so the client's prediction and the
/// server's simulation step from exactly the same numbers.
/// </summary>
public struct FlightInput
{
    public const int WireSize = 7;
    private const byte BoostBit = 1;
    private const byte DampenersBit = 2;
    private const byte ComputerOffBit = 4;

    public sbyte Strafe;
    public sbyte Vertical;
    public sbyte Forward;
    public sbyte Pitch;
    public sbyte Yaw;
    public sbyte Roll;
    public bool Boost;
    public bool Dampeners;

    /// <summary>
    /// The pilot has switched the flight computer off: the keys fire a ship of parts' thruster groups directly, with
    /// no auto-stop and no balancing (<see cref="PartFlight.Step"/>). It travels in the pilot's record with the
    /// keys, so the server and the predicting client fly the tick the same way. Only a pilot sets it: an order's
    /// autopilot, a jump and a missing record all fly with the computer on.
    /// </summary>
    public bool ComputerOff;

    /// <summary>Converts an axis value in -1..1 to its wire form.</summary>
    public static sbyte Quantize(float value) => (sbyte)MathF.Round(Math.Clamp(value, -1f, 1f) * 127f);

    public readonly bool HasManualInput => Strafe != 0 || Vertical != 0 || Forward != 0 || Pitch != 0 || Yaw != 0 || Roll != 0;

    public readonly void Write(ref NetWriter writer)
    {
        writer.WriteByte((byte)Strafe);
        writer.WriteByte((byte)Vertical);
        writer.WriteByte((byte)Forward);
        writer.WriteByte((byte)Pitch);
        writer.WriteByte((byte)Yaw);
        writer.WriteByte((byte)Roll);
        writer.WriteByte((byte)((Boost ? BoostBit : 0) | (Dampeners ? DampenersBit : 0) | (ComputerOff ? ComputerOffBit : 0)));
    }

    public static FlightInput Read(ref NetReader reader)
    {
        FlightInput input;
        input.Strafe = Sanitize(reader.ReadByte());
        input.Vertical = Sanitize(reader.ReadByte());
        input.Forward = Sanitize(reader.ReadByte());
        input.Pitch = Sanitize(reader.ReadByte());
        input.Yaw = Sanitize(reader.ReadByte());
        input.Roll = Sanitize(reader.ReadByte());
        var flags = reader.ReadByte();
        input.Boost = (flags & BoostBit) != 0;
        input.Dampeners = (flags & DampenersBit) != 0;
        input.ComputerOff = (flags & ComputerOffBit) != 0;
        return input;
    }

    // -128 would be a hair over full deflection; a legitimate client never sends it.
    private static sbyte Sanitize(byte raw) => Math.Max((sbyte)raw, (sbyte)-127);
}

/// <summary>
/// Everything the simulation needs to know about a hull design, worked out from its blocks: how it accelerates and
/// turns, what it can take, and its power budget.
/// </summary>
public struct FlightParams
{
    /// <summary>Prepared active tractor demand, paid after shields and before battery clipping.</summary>
    public float TractorPower;

    /// <summary>Prepared mining laser demand, paid after the tractors, all or nothing; never durable.</summary>
    public float LaserPower;
    /// <summary>
    /// Thrust acceleration in m/s² for each direction the hull can be pushed and each kind of part that pushes it (each
    /// fuel, then ion), at full throttle. A direction's parts are those facing the other way; a fuel that has run out
    /// adds nothing, and ion parts push only as far as there is power for them.
    /// </summary>
    public ThrustTable Thrust;

    /// <summary>Kilograms a second the parts of each push direction burn of each fuel at full throttle, without boost.</summary>
    public ThrustTable Burn;

    /// <summary>What the hull's tanks can hold of each fuel, in kilograms.</summary>
    public FuelTanks FuelCapacity;

    /// <summary>How many times its normal rate thrust burns fuel while boosted.</summary>
    public float BoostFuelMultiplier;

    /// <summary>How fast a hull above its rated speed sheds the excess, in m/s².</summary>
    public float ShedAcceleration;
    public float BoostMultiplier;
    public float MaxSpeed;
    public float BoostMaxSpeed;

    /// <summary>Maximum pitch, yaw and roll rates in rad/s.</summary>
    public Vector3 TurnRate;

    /// <summary>How quickly the hull reaches a commanded pitch, yaw and roll rate, in rad/s².</summary>
    public Vector3 TurnAcceleration;

    /// <summary>Heat gained per second of boost; the hull overheats at 1.</summary>
    public float HeatRate;
    public float CoolRate;

    /// <summary>
    /// True while the hull's centre is inside a cold gas cloud, as whoever steps the hull last heard: prepared
    /// before the step like the tractor and laser demand, never a figure of the design. Heat then builds
    /// <see cref="ColdHeating"/> times as fast and is shed <see cref="ColdCooling"/> times as fast, boost heat here
    /// and laser heat in <see cref="LaserHeat"/>.
    /// </summary>
    public bool Cold;

    /// <summary>How many times as fast heat builds inside a cold cloud, at most 1; and how many times as fast it is shed, at least 1.</summary>
    public float ColdHeating;
    public float ColdCooling;

    /// <summary>Boost heat gained a second where the hull is: <see cref="HeatRate"/>, less inside a cold cloud.</summary>
    public readonly float HeatRateHere => Cold ? HeatRate * ColdHeating : HeatRate;

    /// <summary>Boost heat shed a second where the hull is: <see cref="CoolRate"/>, more inside a cold cloud.</summary>
    public readonly float CoolRateHere => Cold ? CoolRate * ColdCooling : CoolRate;

    /// <summary>Mass in tonnes.</summary>
    public float Mass;

    /// <summary>Moments of inertia about the hull's own axes, in tonne square metres.</summary>
    public Vector3 Inertia;

    /// <summary>Live centre of mass in metres relative to the unchanged design origin.</summary>
    public Vector3 CenterOfMass;

    /// <summary>
    /// True once <see cref="MakeWreck"/> has run on these figures: the hull has no working system. A block hull's
    /// step needs no flag, since every figure it would act by is then zero. A ship of parts flies by its parts' own
    /// figures, which no zero here reaches, so <see cref="PartHull.Step"/> reads this instead.
    /// </summary>
    public bool Wreck;

    /// <summary>Disables active systems while retaining live mass, collision figures and tank capacities.</summary>
    public void MakeWreck()
    {
        Wreck = true;
        Thrust = default; Burn = default; TurnRate = default; TurnAcceleration = default;
        ShedAcceleration = 0; ShieldCapacity = 0; ShieldRecharge = 0; ShieldPower = 0;
        PowerGenerated = 0; IdlePower = 0; ThrustPower = 0; ThrustPowerByFuel = default;
        IonPower = default; EnergyStorage = 0; Ftl = FtlKind.None; FtlPower = 0;
    }

    /// <summary>Radius of the sphere around the centre of mass that contains the hull, in metres.</summary>
    public float Radius;
    public float HullPoints;
    public float ShieldCapacity;

    /// <summary>Shield points restored per second while recharging.</summary>
    public float ShieldRecharge;

    /// <summary>Seconds after taking damage before the shield starts to recharge.</summary>
    public float ShieldDelay;

    /// <summary>
    /// Share of <see cref="ShieldCapacity"/> a broken shield must charge back to before it is online again.
    /// </summary>
    public float ShieldRestartFraction;

    /// <summary>Megawatts a broken shield draws while it charges back to its restart threshold.</summary>
    public float ShieldRestartPower;

    /// <summary>Generator output in megawatts.</summary>
    public float PowerGenerated;

    /// <summary>
    /// Megawatts drawn all the time, by thrusters at full thrust, and by shields while recharging. The thrust figure
    /// counts fuelled parts' pumps all at once and ion parts along three axes at once (<see cref="IonPower"/>).
    /// </summary>
    public float IdlePower;
    public float ThrustPower;

    /// <summary>
    /// Megawatts the ion parts pushing each way draw at full thrust. Power is all they spend, so each direction pays
    /// for its own throttle, the dampeners' included.
    /// </summary>
    public DirectionFigures IonPower;

    /// <summary>
    /// <see cref="ThrustPower"/> split by the fuel the parts burn: megawatts for pumps, valves and ignition at full
    /// thrust. Parts whose fuel has run out draw nothing.
    /// </summary>
    public FuelTanks ThrustPowerByFuel;
    public float ShieldPower;
    public float BoostPowerMultiplier;

    /// <summary>Battery capacity in megajoules.</summary>
    public float EnergyStorage;

    /// <summary>
    /// Megajoules the battery must hold before boost will engage. Boost that is already running carries on below
    /// it until the battery is empty, so a hull does not flicker in and out of boost at the threshold.
    /// </summary>
    public float BoostEnergyFloor;

    /// <summary>
    /// Megajoules the battery must hold again before mining lasers that ran it empty fire once more
    /// (<see cref="LaserHeatState.AwaitingPower"/>), so they do not flicker on what the generator trickles in.
    /// </summary>
    public float LaserEnergyFloor;

    /// <summary>Minimum closing speed for visual shield contact feedback.</summary>
    public float ShieldContactSpeed;

    /// <summary>Impact energy per shield capacity for a full contact flash.</summary>
    public float ShieldImpactEnergyFraction;

    /// <summary>Impacts slower than this do no damage, in m/s.</summary>
    public float CollisionSafeSpeed;
    public float CollisionDamagePerTonneSpeedSquared;
    public float CollisionBounce;

    /// <summary>
    /// Shield points a collision takes for each point of damage the shield absorbs; zero when collisions pass
    /// the shield and hit the blocks.
    /// </summary>
    public float CollisionShieldCost;

    /// <summary>The hull's faster-than-light drive, and how long each stage of a jump takes.</summary>
    public FtlKind Ftl;

    /// <summary>Megawatts the drive draws while charging, and megajoules it must take in before it can fire.</summary>
    public float FtlPower;
    public float FtlMaxDistance;
    public float FtlEnergy;

    /// <summary>Cosine of the largest angle between nose and destination at which the drive will charge.</summary>
    public float FtlAlignCosine;
    /// <summary>Seconds of calculation required alongside charging after alignment.</summary>
    public float FtlCalculateSeconds;
    public float FtlTunnelSeconds;
    /// <summary>Positive transit speed in metres per second, supplied by content.</summary>
    public float FtlSpeed;
    public float FtlArriveSeconds;

    /// <summary>Megawatts needed with everything running at once, without boost.</summary>
    public readonly float PowerRequired => IdlePower + ThrustPower + ShieldPower;

    /// <summary>Acceleration toward <paramref name="direction"/> in m/s² with fuel of every kind in the tanks.</summary>
    public readonly float Push(BlockFacing direction) => Thrust.Sum(direction);

    /// <summary>Acceleration toward <paramref name="direction"/> in m/s² from the parts whose fuel <paramref name="fuel"/> still holds.</summary>
    public readonly float Push(BlockFacing direction, in FuelTanks fuel) => Thrust.Sum(direction, fuel);

    /// <summary>
    /// Thrust acceleration with full tanks, in m/s²: sideways and vertical, each the weaker of its two directions,
    /// and forward. For readouts; flight uses each direction's own figure.
    /// </summary>
    public readonly Vector3 Acceleration => new(
        Math.Min(Push(BlockFacing.Right), Push(BlockFacing.Left)),
        Math.Min(Push(BlockFacing.Up), Push(BlockFacing.Down)),
        Push(BlockFacing.Front));

    /// <summary>Acceleration available for braking and reversing with full tanks, in m/s²: the parts that face the nose.</summary>
    public readonly float ReverseAcceleration => Push(BlockFacing.Back);

    /// <summary>The weakest of the six directions' accelerations with full tanks, in m/s²; zero when one has no thrust.</summary>
    public readonly float WeakestPush =>
        Math.Min(Math.Min(Acceleration.X, Acceleration.Y), Math.Min(Acceleration.Z, ReverseAcceleration));

    /// <summary>The strongest of the six directions' accelerations with full tanks, in m/s²; zero for a hull with no thrust.</summary>
    public readonly float StrongestPush =>
        Math.Max(Math.Max(Math.Max(Push(BlockFacing.Right), Push(BlockFacing.Left)), Math.Max(Push(BlockFacing.Up), Push(BlockFacing.Down))), Math.Max(Push(BlockFacing.Front), Push(BlockFacing.Back)));

    /// <summary>True when the hull has ion parts in any direction.</summary>
    public readonly bool HasIon
    {
        get
        {
            for (var direction = 0; direction < Facings.Count; direction++)
                if (Thrust[ThrustTable.IonIndex((BlockFacing)direction)] > 0f) return true;
            return false;
        }
    }

    /// <summary>True when the hull has parts burning <paramref name="fuel"/> in any direction.</summary>
    public readonly bool Burns(FuelKind fuel)
    {
        for (var direction = 0; direction < Facings.Count; direction++)
            if (Thrust[ThrustTable.Index((BlockFacing)direction, fuel)] > 0f) return true;
        return false;
    }
}

/// <summary>The stages of a faster-than-light jump.</summary>
public enum JumpPhase : byte
{
    None = 0,

    /// <summary>The hull is braking and turning its nose toward the destination.</summary>
    Align = 1,

    /// <summary>The drive is taking in power. Taking the controls cancels the jump and wastes the charge.</summary>
    Charge = 2,

    /// <summary>The hull has left; it is nowhere until it arrives.</summary>
    Tunnel = 3,

    /// <summary>The hull has just come out at its destination.</summary>
    Arrive = 4,
}

/// <summary>
/// The newest contact a hull's shield reported, for drawing its ripple. Simulation state like the rest of the hull:
/// the server and the predicting client write it with the same code, and snapshots carry it as it is stored, so
/// every viewer agrees on where and how long ago the shield was hit. Impacts in one tick are one event.
/// </summary>
public struct ShieldHit
{
    /// <summary>Ticks after which a hit is too old to show; the age stops counting there.</summary>
    public const byte MaxAgeTicks = 120;

    /// <summary>Counts contact ticks, wrapping, so a viewer can tell a new hit from one it has seen.</summary>
    public byte Serial;

    /// <summary>How hard the hit was, 1 for a light contact, up to 255 for absorbed damage; 0 means no hit.</summary>
    public byte Strength;

    /// <summary>Where it landed: the hull-local point, divided by the hull's radius, times 127.</summary>
    public sbyte X;
    public sbyte Y;
    public sbyte Z;

    /// <summary>Ticks since the hit, up to <see cref="MaxAgeTicks"/>.</summary>
    public byte AgeTicks;

    /// <summary>The hull-local point the hit landed at, in metres.</summary>
    public readonly Vector3 Point(float radius) => new Vector3(X, Y, Z) * (radius / 127f);
}

/// <summary>The moving state of one hull.</summary>
public struct HullState
{
    public Double3 Position;
    public Vector3 Velocity;
    public Quaternion Orientation;

    /// <summary>Angular velocity about the hull's own axes, in rad/s.</summary>
    public Vector3 AngularVelocity;

    /// <summary>Boost heat from 0 to 1.</summary>
    public float Heat;

    /// <summary>Set when the hull overheated; boost stays off until it has cooled most of the way down.</summary>
    public bool BoostLocked;

    /// <summary>
    /// True while boost ran on the last tick. Boost that is running holds on until the battery is empty; boost
    /// that is not needs the battery above <see cref="FlightParams.BoostEnergyFloor"/> to start.
    /// </summary>
    public bool Boosting;

    /// <summary>Stored energy in megajoules.</summary>
    public float Energy;

    /// <summary>
    /// What the hull has of each fuel, in kilograms: its tanks of that fuel added up (<see cref="TankFuel.Total"/>).
    /// A part whose fuel is gone gives no thrust. The kilograms themselves are kept tank by tank with the hull's
    /// block state, in double precision; this is their sum in single, written by <see cref="FlightModel.Step"/>
    /// and by whoever else changes a tank, and never sent or saved. A hull stepped without its tanks is flown
    /// from this figure alone.
    /// </summary>
    public FuelTanks Fuel;

    /// <summary>What the thrust parts did in the last step; see <see cref="ThrustState"/>.</summary>
    public ThrustState Thrust;
    public float Shield;
    public float Hull;

    /// <summary>Seconds until the shield may start recharging.</summary>
    public float ShieldCooldown;

    /// <summary>
    /// Set when the shield broke. It takes no hits until it has charged back to its restart threshold, which
    /// draws more power than an online shield's top-up; any charge it holds meanwhile is not protection.
    /// </summary>
    public bool ShieldOffline;

    /// <summary>The newest contact reported by the shield.</summary>
    public ShieldHit ShieldHit;

    /// <summary>
    /// Ticks since the shield last changed between shown and gone: it broke, came back online, or lost its last
    /// emitter. Counts up to <see cref="ShieldHit.MaxAgeTicks"/> and stops, so viewers can time the change
    /// against the moment they draw, and never take an old change for a new one.
    /// </summary>
    public byte ShieldChangeTicks;

    /// <summary>
    /// Where the hull is in a faster-than-light jump. The timer counts seconds in the stage, except while
    /// charging, when it counts the megajoules the drive has taken in so far.
    /// </summary>
    public JumpPhase Jump;
    public float JumpTimer;

    /// <summary>Completed calculation seconds, saturated at the configured duration.</summary>
    public float JumpCalculation;

    /// <summary>Total transit seconds, latched at alignment and retained through arrival.</summary>
    public float JumpTunnelSeconds;

    /// <summary>Precise transit elapsed seconds; replicated so long trips and replay keep advancing.</summary>
    public double JumpTunnelElapsed;

    /// <summary>A hull at rest with full hull points, shield, battery and tanks.</summary>
    public static HullState Spawn(Double3 position, in FlightParams p) =>
        new()
        {
            Position = position,
            Orientation = Quaternion.Identity,
            Energy = p.EnergyStorage,
            Fuel = p.FuelCapacity,
            Shield = p.ShieldCapacity,
            Hull = p.HullPoints,
            ShieldChangeTicks = ShieldHit.MaxAgeTicks,
        };

    /// <summary>The hull's nose direction. Hulls face along their own -Z axis.</summary>
    public readonly Vector3 Forward => Vector3.Transform(-Vector3.UnitZ, Orientation);
}

/// <summary>
/// Turns a vector by a unit quaternion in plain single-precision arithmetic, in a fixed order, so the server and every
/// predicting client get the same bits. Why not <see cref="Vector3.Transform(Vector3, Quaternion)"/>: on .NET 10 it
/// returns a vector of about 7.5e-9 for a zero vector and any turn but none, an error of fixed size that does not
/// shrink with the vector. Flight turns a hull's velocity into its own frame and back every tick, so a hull at rest
/// that had ever turned was never at rest: its dampeners fired against that error every tick, burning fuel and power
/// and lighting parts on opposite sides. Here a zero vector stays exactly zero.
/// </summary>
public static class HullRotation
{
    /// <summary>
    /// <paramref name="v"/> turned by <paramref name="q"/>: <c>v + w t + u × t</c> with <c>t = 2 u × v</c>, where
    /// <c>u</c> is the quaternion's vector part and <c>w</c> its scalar.
    /// </summary>
    public static Vector3 Rotate(Vector3 v, Quaternion q)
    {
        var tx = 2f * (q.Y * v.Z - q.Z * v.Y);
        var ty = 2f * (q.Z * v.X - q.X * v.Z);
        var tz = 2f * (q.X * v.Y - q.Y * v.X);
        return new Vector3(
            v.X + q.W * tx + (q.Y * tz - q.Z * ty),
            v.Y + q.W * ty + (q.Z * tx - q.X * tz),
            v.Z + q.W * tz + (q.X * ty - q.Y * tx));
    }

    /// <summary><paramref name="v"/> turned back by <paramref name="q"/>: from the world into the frame <paramref name="q"/> turns to it.</summary>
    public static Vector3 Unrotate(Vector3 v, Quaternion q) => Rotate(v, new Quaternion(-q.X, -q.Y, -q.Z, q.W));

    /// <summary>
    /// What a unit quaternion turns the three axes into, written out: the columns of its matrix, in plain arithmetic
    /// in a fixed order. A third of the work of turning each axis through <see cref="Rotate"/>, and within rounding
    /// of it; a zero turn gives the axes exactly.
    /// </summary>
    public static void Axes(Quaternion q, out Vector3 x, out Vector3 y, out Vector3 z)
    {
        var xx = q.X * q.X;
        var yy = q.Y * q.Y;
        var zz = q.Z * q.Z;
        var xy = q.X * q.Y;
        var xz = q.X * q.Z;
        var yz = q.Y * q.Z;
        var wx = q.W * q.X;
        var wy = q.W * q.Y;
        var wz = q.W * q.Z;
        x = new Vector3(1f - 2f * (yy + zz), 2f * (xy + wz), 2f * (xz - wy));
        y = new Vector3(2f * (xy - wz), 1f - 2f * (xx + zz), 2f * (yz + wx));
        z = new Vector3(2f * (xz + wy), 2f * (yz - wx), 1f - 2f * (xx + yy));
    }
}

/// <summary>
/// What every ship's flight shares with its interface: the heat boost unlocks at, the speed below which a drift is
/// rest, and the power bills a step pays after thrust, in the order it pays them (shield, tractors, lasers).
/// <see cref="PartFlight"/> flies a ship; the server runs it for authority and the client to predict.
/// </summary>
public static class FlightModel
{
    /// <summary>Heat an overheated drive must cool to before boost unlocks.</summary>
    public const float BoostUnlockHeat = 0.35f;

    /// <summary>
    /// Speeds along one of a hull's own axes below this, in m/s, are rest: the dampeners take them to exactly zero
    /// without firing a part, so nothing is burnt, drawn or shown for a drift of a micrometre a second left over by
    /// arithmetic (a collision's push-out, a turn of the frame). Real drift is far above it and is braked as before.
    /// </summary>
    public const float RestSpeed = 1e-4f;

    /// <summary>The tractor beams' bill, all or nothing and after the shield.</summary>
    internal static void PayTractors(in FlightParams p, float dt, ref float available, ref PowerFlow flow)
    {
        if (p.TractorPower > 0 && available >= p.TractorPower * dt)
        {
            flow.Tractor = p.TractorPower;
            available -= p.TractorPower * dt;
        }
    }

    /// <summary>
    /// The mining lasers' bill, all or nothing and after the tractors: what the step pays is what
    /// <see cref="LaserHeat.Step"/> heats by and the server cuts by. One place.
    /// </summary>
    internal static void PayLasers(in FlightParams p, float dt, ref float available, ref PowerFlow flow)
    {
        if (p.LaserPower > 0 && available >= p.LaserPower * dt)
        {
            flow.Laser = p.LaserPower;
            available -= p.LaserPower * dt;
        }
    }

    /// <summary>Spends energy left by propulsion on the live emitters, before storage and lower priority loads.</summary>
    internal static void Recharge(ref HullState state, in FlightParams p, float dt, ref float available, ref PowerFlow flow)
    {
        state.ShieldCooldown = Math.Max(0f, state.ShieldCooldown - dt);
        if (p.ShieldCapacity <= 0f)
            state.ShieldOffline = false;
        if (state.ShieldCooldown <= 0f && p.ShieldRecharge > 0f)
        {
            // Stop the expensive phase exactly at the existing restart threshold. No extra phase state is needed.
            var ceiling = state.ShieldOffline ? p.ShieldCapacity * p.ShieldRestartFraction : p.ShieldCapacity;
            var restored = Math.Min(Math.Max(0f, ceiling - state.Shield), p.ShieldRecharge * dt);
            var power = state.ShieldOffline ? p.ShieldRestartPower : p.ShieldPower;
            var energyPerPoint = power / p.ShieldRecharge;
            if (energyPerPoint > 0f)
            {
                restored = Math.Min(restored, available / energyPerPoint);
                available = Math.Max(0f, available - restored * energyPerPoint);
                flow.Shield = restored * energyPerPoint / dt;
            }
            state.Shield += restored;
        }

        // Outside the recharge so that a shield whose capacity shrank under its charge still comes back.
        if (state.ShieldOffline && state.ShieldCooldown <= 0f && state.Shield >= p.ShieldCapacity * p.ShieldRestartFraction)
        {
            state.ShieldOffline = false;
            state.ShieldChangeTicks = 0;
        }
    }
}

public enum OrderKind : byte
{
    None = 0,

    /// <summary>Fly to a point and hold there.</summary>
    MoveTo = 1,

    /// <summary>Jump faster than light to an eligible point and hold there.</summary>
    Jump = 2,
}

/// <summary>A standing order for a hull: what it should be doing without a pilot's hands on it.</summary>
public struct HullOrder
{
    public OrderKind Kind;
    public Double3 Target;
}

/// <summary>Flies a hull toward its order by producing the same inputs a pilot would.</summary>
public static class Autopilot
{
    /// <summary>Within this many metres of its target, a hull slower than <see cref="ArrivalSpeed"/> has arrived.</summary>
    public const float ArrivalDistance = 3f;

    /// <summary>The speed, in metres a second, under which a hull within <see cref="ArrivalDistance"/> has arrived.</summary>
    public const float ArrivalSpeed = 1.5f;

    /// <summary>
    /// Returns the input for this tick. <paramref name="arrived"/> is true once the hull is at rest at the target,
    /// at which point the order is complete.
    /// </summary>
    public static FlightInput Steer(in HullState state, in HullOrder order, in FlightParams p, float dt, out bool arrived)
    {
        var input = new FlightInput { Dampeners = true };
        var toTarget = order.Target.RelativeTo(state.Position);
        var distance = toTarget.Length();
        var speed = state.Velocity.Length();
        arrived = distance < ArrivalDistance && speed < ArrivalSpeed;
        if (arrived)
            return input;

        // Aim for the fastest speed from which the weakest thrusters can still stop in the distance left. Only the
        // parts with fuel count: a hull that cannot brake some way is flown no faster than it can stop, which is
        // not at all.
        var right = p.Push(BlockFacing.Right, state.Fuel);
        var left = p.Push(BlockFacing.Left, state.Fuel);
        var up = p.Push(BlockFacing.Up, state.Fuel);
        var down = p.Push(BlockFacing.Down, state.Fuel);
        var back = p.Push(BlockFacing.Back, state.Fuel);
        var front = p.Push(BlockFacing.Front, state.Fuel);
        var weakest = Math.Min(Math.Min(right, left), Math.Min(Math.Min(up, down), back));
        var direction = toTarget / Math.Max(distance, 1e-3f);
        var desired = direction * Math.Min(p.MaxSpeed, MathF.Sqrt(2f * weakest * distance) * 0.8f);

        var toLocal = Quaternion.Conjugate(state.Orientation);
        var error = Vector3.Transform(desired - state.Velocity, toLocal);
        input.Strafe = Axis(error.X, (error.X > 0 ? right : left) * dt);
        input.Vertical = Axis(error.Y, (error.Y > 0 ? up : down) * dt);
        input.Forward = Axis(-error.Z, (error.Z < 0 ? front : back) * dt);

        // Point the nose along the route while there is still some way to go.
        if (distance > 25f)
        {
            var local = Vector3.Transform(direction, toLocal);
            var yaw = MathF.Atan2(local.X, -local.Z);
            var pitch = MathF.Atan2(local.Y, MathF.Sqrt(local.X * local.X + local.Z * local.Z));
            input.Yaw = FlightInput.Quantize(yaw * 2.5f);
            input.Pitch = FlightInput.Quantize(pitch * 2.5f);
        }

        return input;
    }

    /// <summary>
    /// The share of one tick's push that closes an error in speed. A hull that cannot push along the axis is
    /// asked for nothing: dividing by its zero would ask for a number that is none, and thrust it does not
    /// have would still be charged for.
    /// </summary>
    private static sbyte Axis(float error, float push) => push > 0f ? FlightInput.Quantize(error / push) : (sbyte)0;
}
