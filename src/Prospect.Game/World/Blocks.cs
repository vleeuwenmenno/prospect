using System.Numerics;
using System.Text.Json;

namespace Prospect.Game.World;

/// <summary>The faster-than-light drives. Each crosses any distance; they differ in how the jump looks.</summary>
public enum FtlKind : byte
{
    None = 0,

    /// <summary>The stars stretch into lines and the hull is gone.</summary>
    Hyperspace = 1,

    /// <summary>A round gate opens ahead and the hull flies through it.</summary>
    Wormhole = 2,

    /// <summary>A tear opens in space and swallows the hull.</summary>
    Rift = 3,
}

/// <summary>
/// What one part of a ship is to the block state and to the rules that ask of a part by its index: worked out from the
/// part when its design is made (<see cref="PartHull.Types"/>), never loaded from a file. The name is the block era's:
/// a hull's alive bits, hit points and losses are still kept "by block", one block a part.
/// </summary>
public sealed class BlockType
{
    /// <summary>The part's definition id in the part catalogue.</summary>
    public required string Id { get; init; }

    /// <summary>The part's role in the part catalogue.</summary>
    public required string Name { get; init; }

    /// <summary>Tonnes, dry.</summary>
    public required float Mass { get; init; }

    /// <summary>Hit points before the world's hull strength.</summary>
    public required float Hull { get; init; }

    /// <summary>The fuel a tank holds, and how many kilograms of it.</summary>
    public FuelKind Tank { get; init; }
    public float FuelCapacity { get; init; }

    /// <summary>A tractor beam's figures, for a beam part.</summary>
    public TractorSpec? Tractor { get; init; }

    /// <summary>A drone bay's figures, for a bay part.</summary>
    public BaySpec? Bay { get; init; }

    /// <summary>A mining laser's figures, for a laser part. Such a part belongs to an action group.</summary>
    public LaserSpec? Laser { get; init; }

    /// <summary>Kilograms of raw ore an ore bin holds when full (its <c>ore</c> figure); zero for every part that is no bin.</summary>
    public float OreCapacity { get; init; }

    /// <summary>True for an ore hopper: a part with one intake face, through which ore chunks reach the hull's bins.</summary>
    public bool Hopper { get; init; }

    /// <summary>True for the command part, the tree's root: losing it ends the ship.</summary>
    public bool Core { get; init; }

    /// <summary>True for a part that senses (<c>sensor</c> figure), and for one that charts its sector.</summary>
    public bool Sensor { get; init; }
    public bool Charting { get; init; }

    /// <summary>Containers a cargo rack holds, in u.</summary>
    public float Cargo { get; init; }
}

/// <summary>
/// Constants that turn a hull's raw figures into how it flies. Data, so they can be tuned without code. The
/// figures in <c>content/blocks</c> are the same for every world; <see cref="Under"/> gives the rules of one
/// world, with its settings applied.
/// </summary>
public sealed record FlightRules
{
    public required float SpeedPerRootAcceleration { get; init; }
    public required float TurnRatePerRootAcceleration { get; init; }
    public required float BoostThrustMultiplier { get; init; }
    public required float BoostSpeedMultiplier { get; init; }
    public required float BoostPowerMultiplier { get; init; }

    /// <summary>How many times its normal rate thrust burns fuel while boosted, 1 to 100.</summary>
    public float BoostFuelMultiplier { get; init; } = 1f;

    /// <summary>Share of the battery's capacity it must hold before boost will engage, from 0 to 1.</summary>
    public required float BoostEnergyFloor { get; init; }

    /// <summary>
    /// Share of the battery's capacity it must hold again before mining lasers that ran it empty fire once more, from
    /// 0 to 1. Zero without the figure: lasers then wait only for a tick the battery can pay.
    /// </summary>
    public float LaserResumeBattery { get; init; }
    public required float BoostHeatSeconds { get; init; }
    public required float CoolSeconds { get; init; }

    /// <summary>
    /// What a cold gas cloud does to heat, for a hull whose centre is inside one: how many times as fast boost heat
    /// and laser heat build (at most 1) and how many times as fast they are shed (at least 1). Both 1 without the
    /// figures, which leaves a cold cloud with no effect on heat.
    /// </summary>
    public float ColdCloudHeating { get; init; } = 1f;

    public float ColdCloudCooling { get; init; } = 1f;

    /// <summary>
    /// Seconds between two looks at whether a hull is inside a cold cloud. The server keeps the answer with the
    /// hull between looks, so the flight step never asks the gas.
    /// </summary>
    public float ColdCloudCheckSeconds { get; init; } = 0.25f;
    public required float ShieldRechargeDelaySeconds { get; init; }

    /// <summary>
    /// Share of its capacity a broken shield must charge back to before it comes online again, above 0 and at
    /// most 1. Below it the shield takes no hits, so it cannot flicker on and off at one point of charge.
    /// </summary>
    public float ShieldRestartFraction { get; init; } = 0.25f;

    /// <summary>How many times its normal recharge power a broken shield draws while it charges back, 1 to 10.</summary>
    public float ShieldRestartPowerMultiplier { get; init; } = 2f;
    /// <summary>Minimum closing speed for a contact glint, independent of damage.</summary>
    public float ShieldContactSpeed { get; init; } = 0.1f;

    /// <summary>Impact energy per shield capacity that produces a full contact flash.</summary>
    public float ShieldImpactEnergyFraction { get; init; } = 0.9f;

    /// <summary>Maximum tree visits per hull pair stride or asteroid query.</summary>
    public int CollisionTreeVisits { get; init; } = 8192;
    /// <summary>Maximum narrow-phase tests per query.</summary>
    public int CollisionBoxTests { get; init; } = 2048;
    /// <summary>The least blow that leaves a dent, as damage over the part's intact hit points.</summary>
    public required float DentThreshold { get; init; }
    /// <summary>The blow that leaves the deepest dent, as damage over the part's intact hit points.</summary>
    public required float DentFullDamage { get; init; }
    /// <summary>The depth of the deepest dent, as a share of the struck part's class width.</summary>
    public required float DentMaxDepth { get; init; }
    /// <summary>How far the widest dent reaches across the blow, as a share of the struck part's class width.</summary>
    public required float DentReach { get; init; }
    /// <summary>Maximum touching pairs retained per query.</summary>
    public int CollisionContacts { get; init; } = 256;
    /// <summary>Storage ceiling for a query's retained contact pairs.</summary>
    public const int MaxCollisionContacts = 4096;
    /// <summary>Maximum translation samples per hull pair step.</summary>
    public int CollisionStrides { get; init; } = 32;
    public required float CollisionSafeSpeed { get; init; }
    public required float CollisionDamagePerTonneSpeedSquared { get; init; }
    public required float CollisionBounce { get; init; }

    /// <summary>The most each of the figures of a crash may be: what bounds what a server can say of a ram.</summary>
    internal const float MaxCrashCap = 1e9f, MaxRamSeconds = 60f, MaxCrashSpin = 100f;
    internal const int MaxJointBreaks = 64;

    /// <summary>The shortest a full tank may take to leak out, in seconds.</summary>
    internal const float MinLeakSeconds = 60f;

    /// <summary>The most damage one crash does to a hull in all, before its shield. More speed or mass adds nothing past it.</summary>
    public float CollisionDamageCap { get; init; } = float.PositiveInfinity;

    /// <summary>The most impulse one crash sends through a hull's joints, in tonne metres per second.</summary>
    public float CollisionShockCap { get; init; } = float.PositiveInfinity;

    /// <summary>What the world's collision damage multiplies that shock by, cap included.</summary>
    public float CollisionShockScale { get; init; } = 1f;

    /// <summary>
    /// The most one crash between two hulls takes of any part, as a share of the part's hit points when whole. Under
    /// 1, so a ram cripples a part it finds whole and never destroys it. A rock is no weapon and has no such limit.
    /// </summary>
    public float RamPartShare { get; init; } = 1f;

    /// <summary>
    /// How long a ram lasts from its first contact, in seconds: a rammed hull spins and swings into the other, and all
    /// of that together is one crash under the caps here (<see cref="RamTable"/>). No contact makes it last longer. A
    /// budget that is spent also spares a hull from a second hit by the same ship inside that time.
    /// </summary>
    public float RamSeconds { get; init; }

    /// <summary>The share a push along a joint counts for when it presses the two parts together, 0 to 1.</summary>
    public float JointPushShare { get; init; } = 1f;

    /// <summary>The most joints one crash breaks in a hull.</summary>
    public int JointBreaks { get; init; } = 1;

    /// <summary>
    /// The spin a crash may leave a hull with, in radians a second. A crash adds to a hull's spin only up to this, and
    /// leaves one that already turns faster no faster than it was: see <see cref="CrashTurn"/>.
    /// </summary>
    public float CrashSpinLimit { get; init; } = float.PositiveInfinity;

    /// <summary>
    /// Seconds between one escape drone a pilot gets out in and the next. A drone takes the ship's speed and place, so
    /// drones as fast as a key repeats were a free shove. A pilot whose ship is lost never waits.
    /// </summary>
    public float EscapeDroneWaitSeconds { get; init; }

    /// <summary>
    /// The share of its hit points below which a part is cracked, from 0 (none ever is) to under 1. A part is cracked
    /// exactly while this says so (<see cref="HullDesign.IsCracked"/>): it is worked out from the hit points, which
    /// both sides hold to the bit, and never sent or saved.
    /// </summary>
    public float CrackedBelow { get; init; }

    /// <summary>
    /// What a cracked part still gives of what it gave: a jet's thrust, a gyro's torque, a reactor's power, what a
    /// battery holds, how fast an emitter refills its shield and a drive its charge. What it takes, it takes in full.
    /// </summary>
    public float CrackedOutput { get; init; } = 1f;

    /// <summary>What a joint still holds of what it held while the part on either side of it is cracked.</summary>
    public float CrackedJointShare { get; init; } = 1f;

    /// <summary>Seconds in which a cracked tank that was full has leaked out: the leak is the same however much is left.</summary>
    public float CrackedTankSeconds { get; init; } = float.PositiveInfinity;

    /// <summary>Megajoules a jump takes per tonne of hull; the drive charges this much before it fires.</summary>
    public required float FtlEnergyPerTonne { get; init; }

    /// <summary>How closely the hull must point at its destination before the drive will charge, in degrees.</summary>
    public required float FtlAlignDegrees { get; init; }
    /// <summary>Seconds of calculation required alongside charging after alignment.</summary>
    public required float FtlCalculateSeconds { get; init; }
    /// <summary>Transit speed in metres per second.</summary>
    public float FtlSpeed { get; init; } = 40000f;
    public required float FtlTunnelSeconds { get; init; }
    public required float FtlArriveSeconds { get; init; }

    /// <summary>
    /// How far, in hull radii, the pulse of a hyperspace arrival reaches for the heaviest hull: lighter ones reach
    /// less, down to the arrival mark's own <see cref="MinArrivalReach"/>. Only how the arrival looks.
    /// </summary>
    public required float FtlArrivalReach { get; init; }

    /// <summary>The mass in tonnes whose arrival pulse reaches halfway to <see cref="FtlArrivalReach"/>.</summary>
    public required float FtlArrivalPulseMass { get; init; }

    /// <summary>The bounds <see cref="FtlArrivalReach"/> must lie in, in hull radii.</summary>
    public const float MinArrivalReach = 2.5f;
    public const float MaxArrivalReach = 16f;

    /// <summary>
    /// Shield points a collision takes for each point of damage the shield absorbs. Zero means the shield does
    /// not stand in the way of a collision at all: the damage goes to the blocks and the shield is left alone.
    /// </summary>
    public float CollisionShieldCost { get; init; } = 1f;

    /// <summary>What a world's settings multiply block hit points, shield recharge and jump drive power by.</summary>
    public float HullStrength { get; init; } = 1f;
    public float ShieldRechargeMultiplier { get; init; } = 1f;
    public float FtlChargeMultiplier { get; init; } = 1f;
    public float SectorSize { get; init; } = 80000f;
    /// <summary>Unattended loose-container lifetime in ticks; zero means never expire.</summary>
    public long ContainerLifetimeTicks { get; init; } = 60 * 60 * 60;
    /// <summary>Unattended wreck lifetime in ticks; zero means never expire.</summary>
    public long WreckLifetimeTicks { get; init; } = 30 * 60 * 60;
    /// <summary>Maximum wrecks retained in one sector.</summary>
    public int WreckMaxPerSector { get; init; } = 64;
    /// <summary>Cached setting positions for allocation-free persistence of mutable wreck settings.</summary>
    public int WreckLifetimeIndex { get; init; }
    public int WreckMaxIndex { get; init; }

    /// <summary>
    /// These rules as one world plays by them. This is the one place a world setting takes effect: to add a
    /// setting, list it in <c>content/rules/settings.json</c> and apply its number here.
    /// </summary>
    public FlightRules Under(WorldSettingCatalog catalog, in WorldSettings settings) =>
        this with
        {
            CollisionDamagePerTonneSpeedSquared = CollisionDamagePerTonneSpeedSquared * catalog.Number(settings, "collisionDamage"),
            CollisionDamageCap = CollisionDamageCap * catalog.Number(settings, "collisionDamage"),
            CollisionShockScale = catalog.Number(settings, "collisionDamage"),
            CollisionShieldCost = catalog.Number(settings, "collisionShields"),
            ShieldRechargeMultiplier = catalog.Number(settings, "shieldRecharge"),
            FtlSpeed = catalog.Number(settings, "ftlSpeedKmPerSecond") * 1000,
            FtlChargeMultiplier = catalog.Number(settings, "jumpChargeSpeed"),
            HullStrength = catalog.Number(settings, "hullStrength"),
            SectorSize = catalog.Number(settings, "sectorSize") * 1000,
            ContainerLifetimeTicks = (long)catalog.Number(settings, "containerLifetimeMinutes") * 3600,
            WreckLifetimeTicks = (long)catalog.Number(settings, "wreckLifetimeMinutes") * 3600,
            WreckMaxPerSector = (int)catalog.Number(settings, "wreckMaxPerSector"),
            WreckLifetimeIndex = catalog.Find("wreckLifetimeMinutes")!.Index,
            WreckMaxIndex = catalog.Find("wreckMaxPerSector")!.Index,
        };
}

public sealed class ShipRules
{
    private ShipRules(FlightRules rules) => Rules = rules;

    /// <summary>The rules as the content files give them, before any world's settings.</summary>
    public FlightRules Rules { get; }

    /// <summary>Content limits for versioned box designs.</summary>
    public DesignLimits Limits { get; private init; } = null!;

    public static ShipRules Load(string path) => Parse(File.ReadAllBytes(path), path);

    /// <summary>Reads the catalogue from a file's bytes. <paramref name="path"/> names where they came from in error messages.</summary>
    public static ShipRules Parse(ReadOnlyMemory<byte> json, string path)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var r = root.GetProperty("rules"u8);
        var rules = new FlightRules
        {
            SpeedPerRootAcceleration = r.GetProperty("speedPerRootAcceleration"u8).GetSingle(),
            TurnRatePerRootAcceleration = r.GetProperty("turnRatePerRootAcceleration"u8).GetSingle(),
            BoostThrustMultiplier = r.GetProperty("boostThrustMultiplier"u8).GetSingle(),
            BoostSpeedMultiplier = r.GetProperty("boostSpeedMultiplier"u8).GetSingle(),
            BoostPowerMultiplier = r.GetProperty("boostPowerMultiplier"u8).GetSingle(),
            BoostFuelMultiplier = r.GetProperty("boostFuelMultiplier"u8).GetSingle(),
            BoostEnergyFloor = Math.Clamp(r.GetProperty("boostEnergyFloor"u8).GetSingle(), 0f, 1f),
            LaserResumeBattery = r.TryGetProperty("laserResumeBattery"u8, out var laserResume) ? laserResume.GetSingle() : 0f,
            BoostHeatSeconds = r.GetProperty("boostHeatSeconds"u8).GetSingle(),
            CoolSeconds = r.GetProperty("coolSeconds"u8).GetSingle(),
            ColdCloudHeating = r.TryGetProperty("coldCloudHeating"u8, out var coldHeating) ? coldHeating.GetSingle() : 1f,
            ColdCloudCooling = r.TryGetProperty("coldCloudCooling"u8, out var coldCooling) ? coldCooling.GetSingle() : 1f,
            ColdCloudCheckSeconds = r.TryGetProperty("coldCloudCheckSeconds"u8, out var coldCheck) ? coldCheck.GetSingle() : 0.25f,
            ShieldRechargeDelaySeconds = r.GetProperty("shieldRechargeDelaySeconds"u8).GetSingle(),
            ShieldRestartFraction = r.GetProperty("shieldRestartFraction"u8).GetSingle(),
            ShieldRestartPowerMultiplier = r.GetProperty("shieldRestartPowerMultiplier"u8).GetSingle(),
            ShieldImpactEnergyFraction = r.TryGetProperty("shieldImpactEnergyFraction"u8, out var impactFraction) ? impactFraction.GetSingle() : 0.9f,
            ShieldContactSpeed = r.TryGetProperty("shieldContactSpeed"u8, out var contactSpeed) ? contactSpeed.GetSingle() : 0.1f,
            CollisionTreeVisits = r.GetProperty("collisionTreeVisits"u8).GetInt32(),
            CollisionBoxTests = r.GetProperty("collisionBoxTests"u8).GetInt32(),
            DentThreshold = r.GetProperty("dentThreshold"u8).GetSingle(),
            DentFullDamage = r.GetProperty("dentFullDamage"u8).GetSingle(),
            DentMaxDepth = r.GetProperty("dentMaxDepth"u8).GetSingle(),
            DentReach = r.GetProperty("dentReach"u8).GetSingle(),
            CollisionContacts = r.GetProperty("collisionContacts"u8).GetInt32(),
            CollisionStrides = r.GetProperty("collisionStrides"u8).GetInt32(),
            CollisionSafeSpeed = r.GetProperty("collisionSafeSpeed"u8).GetSingle(),
            CollisionDamagePerTonneSpeedSquared = r.GetProperty("collisionDamagePerTonneSpeedSquared"u8).GetSingle(),
            CollisionBounce = r.GetProperty("collisionBounce"u8).GetSingle(),
            CollisionDamageCap = r.GetProperty("collisionDamageCap"u8).GetSingle(),
            CollisionShockCap = r.GetProperty("collisionShockCap"u8).GetSingle(),
            RamPartShare = r.GetProperty("ramPartShare"u8).GetSingle(),
            RamSeconds = r.GetProperty("ramSeconds"u8).GetSingle(),
            JointPushShare = r.GetProperty("jointPushShare"u8).GetSingle(),
            JointBreaks = r.GetProperty("jointBreaks"u8).GetInt32(),
            CrashSpinLimit = r.GetProperty("crashSpinLimit"u8).GetSingle(),
            EscapeDroneWaitSeconds = r.GetProperty("escapeDroneWaitSeconds"u8).GetSingle(),
            CrackedBelow = r.GetProperty("crackedBelow"u8).GetSingle(),
            CrackedOutput = r.GetProperty("crackedOutput"u8).GetSingle(),
            CrackedJointShare = r.GetProperty("crackedJointShare"u8).GetSingle(),
            CrackedTankSeconds = r.GetProperty("crackedTankSeconds"u8).GetSingle(),
            FtlEnergyPerTonne = r.GetProperty("ftlEnergyPerTonne"u8).GetSingle(),
            FtlAlignDegrees = r.GetProperty("ftlAlignDegrees"u8).GetSingle(),
            FtlCalculateSeconds = r.GetProperty("ftlCalculateSeconds"u8).GetSingle(),
            FtlSpeed = r.GetProperty("ftlSpeed"u8).GetSingle(),
            FtlTunnelSeconds = r.GetProperty("ftlTunnelSeconds"u8).GetSingle(),
            FtlArriveSeconds = r.GetProperty("ftlArriveSeconds"u8).GetSingle(),
            FtlArrivalReach = r.GetProperty("ftlArrivalReach"u8).GetSingle(),
            FtlArrivalPulseMass = r.GetProperty("ftlArrivalPulseMass"u8).GetSingle(),
        };
        if (!(rules.ColdCloudHeating > 0f && rules.ColdCloudHeating <= 1f) || !(rules.ColdCloudCooling >= 1f && rules.ColdCloudCooling <= 100f)
            || !(rules.ColdCloudCheckSeconds >= 1f / 60f && rules.ColdCloudCheckSeconds <= 10f))
            throw new InvalidDataException($"{path}: coldCloudHeating is above 0 and at most 1, coldCloudCooling 1 to 100, coldCloudCheckSeconds a sixtieth of a second to 10.");
        if (!(rules.LaserResumeBattery >= 0f && rules.LaserResumeBattery <= 1f))
            throw new InvalidDataException($"{path}: laserResumeBattery is a share of the battery, 0 to 1.");
        if (!float.IsFinite(rules.DentThreshold) || rules.DentThreshold <= 0 || !float.IsFinite(rules.DentFullDamage) || rules.DentFullDamage < rules.DentThreshold
            || !(rules.DentReach > 0f && rules.DentReach <= 2f) || !(rules.DentMaxDepth > 0f && rules.DentMaxDepth <= rules.DentReach * 0.5f))
            throw new InvalidDataException($"{path}: dentThreshold is above 0 and at most dentFullDamage, dentReach at most 2 class widths, dentMaxDepth at most half of dentReach: a deeper dent would fold the metal through itself.");
        if (rules.CollisionTreeVisits is < 1 or > 1000000 || rules.CollisionBoxTests is < 1 or > 1000000 || rules.CollisionContacts is < 1 or > FlightRules.MaxCollisionContacts || rules.CollisionStrides is < 1 or > 1024)
            throw new InvalidDataException($"{path}: invalid collision budgets");
        if (!(rules.CollisionDamageCap > 0 && rules.CollisionDamageCap <= FlightRules.MaxCrashCap) || !(rules.CollisionShockCap > 0 && rules.CollisionShockCap <= FlightRules.MaxCrashCap))
            throw new InvalidDataException($"{path}: collisionDamageCap and collisionShockCap must be above 0 and at most a thousand million");
        if (!(rules.RamPartShare > 0 && rules.RamPartShare < 1))
            throw new InvalidDataException($"{path}: ramPartShare is a share of a part's hit points, above 0 and under 1");
        if (!(rules.RamSeconds >= 0 && rules.RamSeconds <= FlightRules.MaxRamSeconds))
            throw new InvalidDataException($"{path}: ramSeconds is from 0 to 60");
        if (!(rules.JointPushShare >= 0 && rules.JointPushShare <= 1) || rules.JointBreaks is < 0 or > FlightRules.MaxJointBreaks)
            throw new InvalidDataException($"{path}: jointPushShare is from 0 to 1 and jointBreaks from 0 to 64");
        if (!(rules.CrashSpinLimit > 0 && rules.CrashSpinLimit <= FlightRules.MaxCrashSpin))
            throw new InvalidDataException($"{path}: crashSpinLimit is in radians a second, above 0 and at most {FlightRules.MaxCrashSpin}");
        if (!(rules.EscapeDroneWaitSeconds >= 0 && rules.EscapeDroneWaitSeconds <= 60))
            throw new InvalidDataException($"{path}: escapeDroneWaitSeconds is from 0 to 60");
        if (!(rules.CrackedBelow >= 0 && rules.CrackedBelow < 1))
            throw new InvalidDataException($"{path}: crackedBelow is a share of a part's hit points, from 0 to under 1");
        if (!(rules.CrackedOutput > 0 && rules.CrackedOutput <= 1) || !(rules.CrackedJointShare > 0 && rules.CrackedJointShare <= 1))
            throw new InvalidDataException($"{path}: crackedOutput and crackedJointShare are above 0 and at most 1");
        if (!(rules.CrackedTankSeconds >= FlightRules.MinLeakSeconds && float.IsFinite(rules.CrackedTankSeconds)))
            throw new InvalidDataException($"{path}: crackedTankSeconds is {FlightRules.MinLeakSeconds} at least: a leak leaves a pilot minutes");
        if (!(rules.BoostFuelMultiplier >= 1 && rules.BoostFuelMultiplier <= 100))
            throw new InvalidDataException($"{path}: boostFuelMultiplier must be from 1 to 100");
        if (!float.IsFinite(rules.ShieldImpactEnergyFraction) || rules.ShieldImpactEnergyFraction <= 0)
            throw new InvalidDataException($"{path}: shieldImpactEnergyFraction must be finite and positive");
        if (!float.IsFinite(rules.ShieldContactSpeed) || rules.ShieldContactSpeed <= 0)
            throw new InvalidDataException($"{path}: shieldContactSpeed must be finite and positive");
        if (!float.IsFinite(rules.ShieldRechargeDelaySeconds) || rules.ShieldRechargeDelaySeconds < 0)
            throw new InvalidDataException($"{path}: shieldRechargeDelaySeconds must be finite and nonnegative");
        if (!(rules.ShieldRestartFraction > 0 && rules.ShieldRestartFraction <= 1))
            throw new InvalidDataException($"{path}: shieldRestartFraction must be above 0 and at most 1");
        if (!(rules.ShieldRestartPowerMultiplier >= 1 && rules.ShieldRestartPowerMultiplier <= 10))
            throw new InvalidDataException($"{path}: shieldRestartPowerMultiplier must be from 1 to 10");
        if (!float.IsFinite(rules.FtlCalculateSeconds) || rules.FtlCalculateSeconds < 0)
            throw new InvalidDataException($"{path}: ftlCalculateSeconds must be finite and nonnegative");

        if (!float.IsFinite(rules.FtlSpeed) || rules.FtlSpeed <= 0)
            throw new InvalidDataException($"{path}: ftlSpeed must be finite and positive");
        if (!(rules.FtlArrivalReach >= FlightRules.MinArrivalReach && rules.FtlArrivalReach <= FlightRules.MaxArrivalReach))
            throw new InvalidDataException($"{path}: ftlArrivalReach must be from {FlightRules.MinArrivalReach} to {FlightRules.MaxArrivalReach} hull radii");
        if (!float.IsFinite(rules.FtlArrivalPulseMass) || rules.FtlArrivalPulseMass <= 0)
            throw new InvalidDataException($"{path}: ftlArrivalPulseMass must be finite and positive");
        if (!float.IsFinite(rules.FtlTunnelSeconds) || rules.FtlTunnelSeconds < 0 || rules.FtlTunnelSeconds > HullSim.MaxJumpTravelSeconds)
            throw new InvalidDataException($"{path}: ftlTunnelSeconds is outside the supported duration");

        var limits = DesignLimits.Read(root.GetProperty("limits"u8), path);
        return new ShipRules(rules) { Limits = limits };
    }
}

/// <summary>
/// One tractor beam or mining laser of a ship: <paramref name="Parent"/> is its part's index, <paramref name="Type"/>
/// that part's figures, and <paramref name="Group"/> its action group (<see cref="ActionGroups"/>): 1 to 10, or 0 for
/// none; only a mining laser has one. A mount has no state of its own: a hull has it exactly while it has its part.
/// </summary>
public readonly record struct DesignMount(int Parent, BlockType Type, byte Group = 0);

/// <summary>
/// One nozzle of a part ship in the hull's frame: the part it is on, where its exit is in metres, the way its gas
/// leaves as a unit vector (the hull is pushed the other way), what it burns, and the width in metres of its part's
/// size class, which a model's proportions are shares of.
/// </summary>
public readonly record struct HullNozzle(int Part, Vector3 Exit, Vector3 Out, FuelKind Fuel, float ClassWidth);

/// <summary>The figures on a hull's data sheet. All of them follow from its blocks.</summary>
public struct HullStats
{
    /// <summary>The selected surviving equipment for each family; duplicates provide redundancy, not stacking.</summary>
    public ModuleEquipment GasScanner, AsteroidScanner, AsteroidLocator;

    /// <summary>Reads one family from the shared block evaluator.</summary>
    public readonly ModuleEquipment Module(ModuleFamily family) => family switch
    {
        ModuleFamily.GasScanner => GasScanner,
        ModuleFamily.AsteroidScanner => AsteroidScanner,
        ModuleFamily.AsteroidLocator => AsteroidLocator,
        _ => default
    };

    public float HullPoints;
    public float ShieldCapacity;
    public float ShieldRecharge;

    /// <summary>Tonnes.</summary>
    public float Mass;

    /// <summary>Width, height and length in metres.</summary>
    public Vector3 Size;
    public int Blocks;
    public float CargoHold;
    public float Acceleration;
    public float Deceleration;
    public float LateralAcceleration;

    /// <summary>What the tanks the hull still has can hold of each fuel, in kilograms.</summary>
    public FuelTanks FuelCapacity;
    public float MaxSpeed;
    public float BoostMaxSpeed;

    /// <summary>Pitch, yaw and roll rates in rad/s.</summary>
    public Vector3 TurnRate;

    /// <summary>Megawatts and megajoules.</summary>
    public float PowerRequired;
    public float PowerGenerated;
    public float EnergyStorage;

    /// <summary>The hull's faster-than-light drive, or none.</summary>
    public FtlKind Ftl;

    /// <summary>Megajoules one jump takes, and megawatts the drive draws while charging.</summary>
    public float FtlEnergy;
    public float FtlPower;

    /// <summary>The longest jump the selected surviving drive block allows, in metres; zero without a working drive.</summary>
    public float FtlMaxDistance;

    /// <summary>
    /// Makes this the sheet of a wreck, a hull with no owner, on which nothing works: what
    /// <see cref="FlightParams.MakeWreck"/> does to the figures a hull flies by, done to the figures a player reads,
    /// so the two never disagree. A piece that broke off may still hold an emitter, a reactor or a drive; none of
    /// them is on its sheet. Hull points, mass, size, hold and tank room stay: they are what is left of the hull.
    /// The one place that says what a wreck's sheet is.
    /// </summary>
    public void MakeWreck()
    {
        GasScanner = AsteroidScanner = AsteroidLocator = default;
        ShieldCapacity = ShieldRecharge = 0;
        Acceleration = Deceleration = LateralAcceleration = 0;
        MaxSpeed = BoostMaxSpeed = 0;
        TurnRate = default;
        PowerRequired = PowerGenerated = EnergyStorage = 0;
        Ftl = FtlKind.None;
        FtlEnergy = FtlPower = FtlMaxDistance = 0;
    }
}

/// <summary>What kind of thing a hull is. It decides how the hull is shown and, later, what it can do.</summary>
public enum HullClass : byte
{
    /// <summary>A ship: flies between sectors under a pilot or an order.</summary>
    Ship,

    /// <summary>A small craft: a drone or fighter, short-ranged and fragile.</summary>
    Fighter,

    /// <summary>A station: built to stay where it is.</summary>
    Station,
}

/// <summary>
/// A hull design loaded from <c>content/ships</c>: its blocks as boxes, and everything that follows from them.
/// A design never changes and is shared by every hull built to it; a hull adds only which blocks it still has.
/// </summary>
public sealed class HullDesign
{
    internal int CargoCapacity { get; }
    internal readonly int[] SensorBlocks;
    internal readonly int[] ChartingBlocks;
    private FlightRules _rules = null!;
    internal BoxCollision Collision { get; }

    /// <summary>The hull's solids, owner by owner (a part's owner is its index): what collides and is picked, whatever is drawn.</summary>
    public ReadOnlyMemory<HullCollider> Colliders => Collision.Boxes;

    /// <summary>
    /// The ship's tree of parts. A hull names a part by its index here wherever the code says "block": alive bits,
    /// hit points, losses, the wire's block ids and a tank's index.
    /// </summary>
    public PartTree Parts { get; }

    /// <summary>The nozzles, tanks and modules of the ship, laid out once.</summary>
    internal PartDrives Drives { get; }

    /// <summary>
    /// Whether the pilot's flight computer switch does anything in a hull of this design: any ship that is no drone.
    /// A drone is flown with its computer on.
    /// </summary>
    public bool ComputerSwitch => Drives.Switch;

    /// <summary>The ship's mass by part, compiled once and only ever read.</summary>
    internal PartMassSums PartSums { get; }

    /// <summary>The joints its parts hang on and what each holds in a crash.</summary>
    internal PartJoints Joints { get; }

    /// <summary>The box the ship's solids lie in, in metres.</summary>
    internal Vector3 PartExtent { get; }

    private readonly HullNozzle[] _nozzles;

    /// <summary>The ship's nozzles in the hull's frame, in the order flight fires them, for whoever draws their exhaust.</summary>
    public ReadOnlySpan<HullNozzle> PartNozzles => _nozzles;

    /// <summary>
    /// A ship of parts as a design a hull can be made of: the tree's hidden boxes as its solids, the figures of a
    /// part (<see cref="Types"/>) for the block state, and its flight figures from the parts. Refused by
    /// <see cref="PartAdmission.Check"/> when the tree has more parts, tanks or nozzles than a ship in play may or
    /// parts that lie inside each other, and when its catalogue names no hit points. It need not fly. This is the one
    /// place a design is made, so nothing a file, a catalogue, a saved world or a player hands in gets past that check.
    /// </summary>
    internal static HullDesign OfParts(string name, HullClass kind, Vector3 color, PartTree tree, FlightRules rules, DesignLimits limits, string source = "part ship")
    {
        if (PartAdmission.Check(tree, out var problem, out var solids, limits) != PartRefusal.None) throw new InvalidDataException($"{source}: {problem}");
        PartDrives drives;
        try { drives = new PartDrives(tree); }
        catch (ArgumentException error) { throw new InvalidDataException($"{source}: {error.Message}", error); }
        var design = new HullDesign(name, kind, color, PartHull.Types(tree, drives, source), rules, tree, drives,
            solids ?? new BoxCollision(HullCollider.Expand(tree)));
        // Only the completed design has both the oriented solids and the shared surface budgets.
        // The workshop's cheap tree checks must never build a shell while drawing a frame.
        GeometryAdmission.Validate(design, limits);
        return design;
    }

    internal FlightRules CollisionRules => _rules;
    private float[] _hitPoints = [];

    // The hit points under which each part is cracked, worked out once, so both sides compare with the same float.
    private float[] _crackPoints = [];
    private readonly ulong[] _fullSet;
    private readonly ulong[] _coreSet;

    private HullDesign(string name, HullClass kind, Vector3 color, BlockType[] types, FlightRules rules, PartTree parts, PartDrives drives, BoxCollision solids)
    {
        Name = name;
        Class = kind;
        Color = color;
        Types = types;
        Parts = parts;
        Drives = drives;
        PartSums = new PartMassSums(parts);
        Joints = new PartJoints(parts, PartSums, rules.JointPushShare);
        // Admission built the tree of the solids already.
        Collision = solids;
        BlockOffsets = new Vector3[types.Length];
        BlockHalfExtents = new Vector3[types.Length];
        PartHull.Bounds(Collision.Boxes, BlockOffsets, BlockHalfExtents);
        PartWidths = new float[types.Length];
        for (var i = 0; i < types.Length; i++)
            PartWidths[i] = parts.Catalog.Sizes[parts.Resolved[i].Definition.Size].WidthMm / 1000f;
        _fullSet = new ulong[BlockSet.WordCount(types.Length)];
        _coreSet = new ulong[_fullSet.Length];
        BlockSet.Fill(_fullSet, types.Length);
        for (var i = 0; i < types.Length; i++)
        {
            if (types[i].Cargo > 0) CargoCapacity = BlockStateStore.MaxContainers;
            if (types[i].Core) BlockSet.Add(_coreSet, i);
        }

        SensorBlocks = Enumerable.Range(0, types.Length).Where(i => types[i].Sensor).ToArray();
        ChartingBlocks = Enumerable.Range(0, types.Length).Where(i => types[i].Charting).ToArray();

        // The bays, in part order: a bay's index here names it in the server's records, on the wire and in a save.
        // The ore bins and hoppers are found the same way; a bin holds what its own figure says, in double
        // precision from the catalogue on every machine.
        var bays = new List<int>();
        var bins = new List<DesignBin>();
        var hoppers = new List<int>();
        for (var i = 0; i < types.Length; i++)
        {
            if (types[i].Bay is not null) bays.Add(i);
            if (types[i].OreCapacity > 0) bins.Add(new DesignBin(i, 1000 * parts.Resolved[i].Figure(PartMining.OreFigure)));
            if (types[i].Hopper) hoppers.Add(i);
        }

        Bays = [.. bays];
        _bins = [.. bins];
        Hoppers = [.. hoppers];

        _cargoSolids = new HullCollider[types.Length];
        var beams = new List<DesignMount>();
        foreach (ref readonly var solid in Collision.Boxes.AsSpan())
        {
            var owner = solid.Owner;
            _cargoSolids[owner] = solid;
            // A beam and a laser are each one solid (the catalogue holds them to it), so each is one mount here,
            // in the order of the parts. A laser's group is the one chosen for the part (PartOption.Group), group 1
            // unless the player chose another; a beam has none.
            if (types[owner].Tractor != null || types[owner].Laser != null)
                beams.Add(new(owner, types[owner], types[owner].Laser != null ? PartOption.GroupOf(parts.Resolved[owner]) : ActionGroups.None));
        }

        _mounts = [.. beams];
        var tractors = new List<int>();
        var lasers = new List<int>();
        for (var m = 0; m < beams.Count; m++) (beams[m].Type.Tractor != null ? tractors : lasers).Add(m);
        Tractors = [.. tractors];
        Lasers = [.. lasers];
        MountOffsets = new Vector3[beams.Count];
        MountHalfExtents = new Vector3[beams.Count];
        for (var m = 0; m < beams.Count; m++)
        {
            // The middle of the part's outer face: where a beam leaves it, a tractor's and a laser's alike.
            var emitter = CargoSolids[beams[m].Parent];
            MountOffsets[m] = emitter.Center + Vector3.Transform(Vector3.UnitZ * emitter.Half.Z, emitter.Orientation);
        }

        var low = new Vector3(float.PositiveInfinity);
        var high = new Vector3(float.NegativeInfinity);
        for (var i = 0; i < BlockOffsets.Length; i++)
        {
            low = Vector3.Min(low, BlockOffsets[i] - BlockHalfExtents[i]);
            high = Vector3.Max(high, BlockOffsets[i] + BlockHalfExtents[i]);
        }

        PartExtent = high - low;
        _nozzles = new HullNozzle[drives.Jets.Length];
        for (var i = 0; i < _nozzles.Length; i++)
        {
            ref readonly var jet = ref drives.Jets[i];
            _nozzles[i] = new HullNozzle(jet.Owner, jet.Position.RelativeTo(default), new Vector3((float)-jet.Push.X, (float)-jet.Push.Y, (float)-jet.Push.Z), jet.Fuel,
                parts.Catalog.Sizes[parts.Resolved[jet.Owner].Definition.Size].WidthMm / 1000f);
        }

        _tanks = [.. drives.Tanks];
        KeepOut = KeepOutShape.Holding(BlockOffsets, BlockHalfExtents, MountOffsets, MountHalfExtents);
        Apply(rules);
    }

    private readonly DesignBin[] _bins;

    /// <summary>
    /// The design's ore bins in block order: which block each is and the kilograms it holds when full. A hull keeps
    /// what each holds with its block state, in this order. At most <see cref="OreBins.MaxBins"/>.
    /// </summary>
    public ReadOnlySpan<DesignBin> Bins => _bins;

    /// <summary>The index in <see cref="Bins"/> of the bin a block is, or -1 for a block that is no bin.</summary>
    public int BinOf(int block)
    {
        for (var i = 0; i < _bins.Length; i++)
            if (_bins[i].Block == block) return i;
        return -1;
    }

    /// <summary>The blocks that are ore hoppers, in block order. At most <see cref="OreBins.MaxHoppers"/>.</summary>
    public int[] Hoppers { get; }

    /// <summary>
    /// A hopper's intake face in its own frame: the block's facing, or the face a hopper part names. On a ship of
    /// parts that frame is the part's turned solid (<see cref="CargoSolids"/>), never the stand-in grid.
    /// </summary>
    public BlockFacing HopperFace(int hopper) => Parts.Resolved[hopper].Definition.Hopper!.Face;

    /// <summary>The blocks that are drone bays, in block order. At most <see cref="DroneBayRules.MaxBays"/>.</summary>
    public int[] Bays { get; }

    /// <summary>
    /// A bay's hatch face in its own frame: the block's facing, or the face a bay part names. On a ship of parts that
    /// frame is the part's turned solid (<see cref="CargoSolids"/>), never the stand-in grid.
    /// </summary>
    public BlockFacing BayFace(int bay) => Parts.Resolved[bay].Definition.Bay!.Face;

    private readonly DesignTank[] _tanks;

    /// <summary>
    /// The design's tanks in block order: which block each is, its fuel and what it holds when full. A hull keeps
    /// the kilograms in each with its block state, in this order. At most <see cref="TankFuel.MaxTanks"/>.
    /// </summary>
    public ReadOnlySpan<DesignTank> Tanks => _tanks;

    /// <summary>The index in <see cref="Tanks"/> of the tank a block is, or -1 for a block that is no tank.</summary>
    public int TankOf(int block)
    {
        var low = 0;
        var high = _tanks.Length - 1;
        while (low <= high)
        {
            var middle = (low + high) >> 1;
            var at = _tanks[middle].Block;
            if (at == block) return middle;
            if (at < block) low = middle + 1;
            else high = middle - 1;
        }

        return -1;
    }

    /// <summary>
    /// The smooth shield shell of the intact hull, kept by admission (<see cref="GeometryAdmission.Measure"/>), in
    /// the hull's frame and metres; empty for a design that was never admitted, and for a part design nobody has
    /// built it for (<see cref="GeometryAdmission.Shell"/>: a server never does). A damaged hull whose own shell would
    /// not fit, or is still being built, is drawn with this one: what is left of a hull is inside it.
    /// </summary>
    public ReadOnlyMemory<ShellVertex> IntactShell => _intact.Vertices;

    /// <summary>The triangles of <see cref="IntactShell"/>, three indices each, kept with it.</summary>
    public ReadOnlyMemory<ushort> IntactIndices => _intact.Indices;

    /// <summary>The shape <see cref="IntactShell"/> was built with, and every shell of this design is built with.</summary>
    public ShellShape ShellShape => _intact.Shape;

    /// <summary>The intact part shell's spacing in metres. A block shell uses its own cell grid.</summary>
    public float ShellStep => _intact.Step;

    /// <summary>
    /// Whether admission found room for this design's shield. The design then
    /// has its spacing, and its shell only where <see cref="GeometryAdmission.Shell"/> built it for drawing.
    /// </summary>
    public bool ShieldAdmitted => _intact.Step > 0;

    // One object, swapped whole, so a reader on another thread never sees vertices of one build with indices of another.
    private IntactShellData _intact = new([], [], ShellShape.Default);

    private sealed record IntactShellData(ShellVertex[] Vertices, ushort[] Indices, ShellShape Shape, float Step = 0);

    internal void Admit(ShellVertex[] vertices, ushort[] indices, ShellShape shape, float step = 0) => _intact = new IntactShellData(vertices, indices, shape, step);

    /// <summary>The ship's name.</summary>
    public string Name { get; }

    /// <summary>What kind of hull the ship is.</summary>
    public HullClass Class { get; }

    /// <summary>The ship's colour, linear.</summary>
    public Vector3 Color { get; }

    /// <summary>
    /// The tractor beams and mining lasers, one a part, in part order. A hull has a mount exactly while it has the
    /// mount's part: there is no other state for one, on the wire or in a saved world.
    /// </summary>
    private readonly DesignMount[] _mounts;
    public ReadOnlySpan<DesignMount> Mounts => _mounts;

    /// <summary>
    /// The capsule round the box that holds every block or part and mount, lost ones included, in the hull's own frame:
    /// what drones and what they carry go round (<see cref="DroneSteering.Around"/>). The same rule for both kinds of
    /// ship; a long ship gets a long capsule, a compact one a sphere about its middle.
    /// </summary>
    public KeepOutShape KeepOut { get; }

    /// <summary>One solid of each part, by part, in the hull's frame: where racks, bays and hoppers are read from.</summary>
    public ReadOnlySpan<HullCollider> CargoSolids => _cargoSolids;
    private readonly HullCollider[] _cargoSolids = [];

    /// <summary>Usable rack dimensions in packing cells.</summary>
    public GridSize RackSize(int rack) => Parts.Resolved[rack].Definition.Rack!.Size(Parts.Resolved[rack]);

    /// <summary>Metres per packing cell. A part rack measures in millimetres.</summary>
    public float RackCell => PartRack.Cell;

    /// <summary>The open face in the rack's frame.</summary>
    public BlockFacing RackFace(int rack) => Parts.Resolved[rack].Definition.Rack!.Face;

    /// <summary>Each mount's emitter about the command pivot, in metres, in the hull's own frame: the middle of its part's outer face.</summary>
    public Vector3[] MountOffsets { get; }

    /// <summary>Half of each mount's width, height and length, in metres: zero, since a mount is its part's face.</summary>
    public Vector3[] MountHalfExtents { get; }

    /// <summary>
    /// What each part is to the block state and the rules that ask of one, in part order: its dry mass, hit points,
    /// tank, rack, beam, laser, bay, bin, hopper, sensor and charting, worked out from the part (<see cref="PartHull.Types"/>).
    /// </summary>
    public BlockType[] Types { get; }

    /// <summary>How many parts the design has. A part's id is its index in the tree.</summary>
    public int BlockCount => Types.Length;

    /// <summary>Tractor mount indices, prepared with the immutable design off the tick.</summary>
    public int[] Tractors { get; }

    /// <summary>Mining laser mount indices, in mount order, prepared with the immutable design off the tick.</summary>
    public int[] Lasers { get; }

    /// <summary>The middle of the box each part's solids lie in, about the command pivot, in metres, in the hull's own frame.</summary>
    public Vector3[] BlockOffsets { get; }

    /// <summary>Half of the width, height and length of the box each part's solids lie in, in metres.</summary>
    public Vector3[] BlockHalfExtents { get; }

    /// <summary>The class width of each part in metres: what the size of a dent in it goes by.</summary>
    public float[] PartWidths { get; }

    /// <summary>The <see cref="BlockSet"/> of the intact hull: every block of the design. Never changes.</summary>
    public ReadOnlySpan<ulong> FullSet => _fullSet;

    /// <summary>The <see cref="BlockSet"/> of the blocks whose loss destroys the hull. Never changes.</summary>
    public ReadOnlySpan<ulong> CoreSet => _coreSet;

    /// <summary>The intact hull's data sheet and flight figures.</summary>
    public HullStats Stats { get; private set; }
    public FlightParams Flight { get; private set; }

    /// <summary>
    /// The first fuel that parts of a hull burn and none of its tanks holds, or <see cref="FuelKind.None"/> when
    /// every thrust part can be fed. Such parts never fire: the workshop warns of it, and no shipped design has it.
    /// </summary>
    public static FuelKind MissingTank(in FlightParams flight)
    {
        for (var kind = FuelKind.Nitrogen; kind <= FuelKind.Bipropellant; kind++)
            if (flight.Burns(kind) && !(flight.FuelCapacity[kind] > 0f))
                return kind;
        return FuelKind.None;
    }

    /// <summary>
    /// The same design in a world with other rules: the same parts in the same places, with the figures that
    /// follow from them worked out again. The original is left as it was, so two worlds in one process, or a
    /// server and a client that disagree, each keep their own.
    /// </summary>
    public HullDesign WithRules(FlightRules rules)
    {
        var design = (HullDesign)MemberwiseClone();
        design.Apply(rules);
        return design;
    }

    /// <summary>
    /// Whether a hull of this design has anything to repair: it has lost a block, which its
    /// <paramref name="revision"/> counts, or has fewer <paramref name="hullPoints"/> than the design as built.
    /// A shield that is down is no damage to the hull. The server decides a repair by this, and a client asks
    /// the same of the hull it was sent to know whether a repair would be taken.
    /// </summary>
    public bool NeedsRepair(uint revision, float hullPoints, int dentCount = 0) => revision > 0 || hullPoints < Flight.HullPoints || dentCount > 0;

    /// <summary>The hit points a block of this design has when intact, in the world the design was evaluated for.</summary>
    public float BlockHitPoints(int block) => _hitPoints[block];

    /// <summary>
    /// Whether a block with so many hit points left is cracked: the one rule, for every part and on both sides. A block
    /// that is gone (no hit points) is not cracked but lost.
    /// </summary>
    public bool IsCracked(int block, float points) => points > 0f && points < _crackPoints[block];

    /// <summary>Every block's hit points when intact, in block order, and what they add up to.</summary>
    internal ReadOnlySpan<float> IntactHitPoints => _hitPoints;
    internal double IntactHitTotal { get; private set; }

    /// <summary>
    /// How far a ship senses with the parts it still has, in metres: the longest <c>sensor</c> figure among them,
    /// from the part catalogue, and zero with no sensing part left. An empty <paramref name="alive"/> is the whole
    /// ship. The server decides what is seen by this; a client draws its coverage by it. Takes no memory.
    /// </summary>
    public double PartSensorReach(ReadOnlySpan<ulong> alive) => PartHull.SensorReach(this, alive);

    /// <summary>
    /// How far a hull of this design senses with the parts it still has, in metres: the one rule the server (what an
    /// owner is sent, what is covered) and the client (rings, fog, the map, the Ship window) both read, so they never
    /// differ. A ship senses as far as its longest live sensing part says, and no hull senses less than the proximity
    /// radius, whatever a catalogue's figure is. Takes no memory.
    /// </summary>
    public double SensorRadius(ReadOnlySpan<ulong> alive, ExplorationRules rules) => Math.Max(PartSensorReach(alive), rules.ProximityRadius);

    /// <summary>
    /// The ship's flight figures and data sheet, from the parts it still has (<paramref name="alive"/>) and the
    /// kilograms in its tanks, in the world the design was evaluated for; an empty <paramref name="kilograms"/> is
    /// full tanks. A hull in play asks <see cref="BlockStateStore.Figures"/>, which knows its tanks and loads.
    /// </summary>
    internal void PartFigures(ReadOnlySpan<ulong> alive, ReadOnlySpan<double> kilograms, out FlightParams flight, out HullStats stats,
        ReadOnlySpan<HoldContainer> cargo = default, ReadOnlySpan<OreBin> ore = default, ReadOnlySpan<ulong> cracked = default) =>
        PartHull.Figures(this, _rules, alive, kilograms, out flight, out stats, cargo, ore, cracked);

    private void Apply(FlightRules rules)
    {
        _rules = rules;

        // A part's hit points are its type's (its dry mass times the catalogue's hit points a tonne), times the
        // world's hull strength. Its figures count them, so they come first.
        var points = new float[BlockCount];
        var total = 0.0;
        for (var i = 0; i < points.Length; i++)
        {
            points[i] = Types[i].Hull * rules.HullStrength;
            total += points[i];
        }

        _hitPoints = points;
        _crackPoints = new float[points.Length];
        for (var i = 0; i < points.Length; i++) _crackPoints[i] = points[i] * rules.CrackedBelow;
        IntactHitTotal = total;
        FlightParams flight;
        HullStats stats;
        PartFigures(_fullSet, default, out flight, out stats);
        Flight = flight;
        Stats = stats;
    }
}
