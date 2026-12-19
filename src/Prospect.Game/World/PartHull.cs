using System.Numerics;

namespace Prospect.Game.World;

/// <summary>
/// A part ship as a hull in play. Its design is a <see cref="HullDesign"/> with one stand-in block a part, so
/// everything that names a block (the alive bits, hit points, losses, the wire's block ids, a tank's index) names
/// the part with that index, and the tree's hidden boxes are its solids. What a block ship reads off its blocks, a
/// part ship reads here: its figures (<see cref="Figures"/>) and its step (<see cref="Step"/>), both from the parts.
/// <para>
/// A tick of a part hull starts from what a block hull's does: its <see cref="HullState"/>, its alive bits and the
/// kilograms in its tanks and racks. The owner takes its cargo from reliable hold updates and its beam demand
/// from the loose bodies, as for blocks.
/// </para>
/// </summary>
internal static class PartHull
{
    /// <summary>
    /// The most parts a design in play may have, whatever its catalogue allows (<see cref="PartAdmission.MaxParts"/>):
    /// the figures are worked out on the stack, a word of alive bits at a time.
    /// </summary>
    internal const int MaxParts = PartAdmission.MaxParts;

    /// <summary>The most tanks a part design may have: what a snapshot's header has room for in double precision.</summary>
    internal const int MaxTanks = PartAdmission.MaxTanks;

    /// <summary>The side, in stand-in blocks, of the grid the stand-ins are laid out in.</summary>
    private const int Row = 8;

    /// <summary>
    /// The stand-in blocks of a tree: one a part, in the tree's order, each a unit cell in a grid that means nothing.
    /// A stand-in carries what the block state is laid out by: the part's dry mass, its hit points (the dry mass
    /// times the catalogue's <see cref="PartCatalog.HullPerTonne"/>), and for a tank its fuel and capacity. The
    /// command part is the core.
    /// </summary>
    internal static BoxDesign Carrier(string name, HullClass kind, Vector3 color, PartTree tree, PartDrives drives, DesignLimits limits, string source)
    {
        var catalog = tree.Catalog;
        if (tree.Parts.Length > MaxParts) throw new InvalidDataException($"{source}: a part ship in play has at most {MaxParts} parts");
        if (drives.Tanks.Length > MaxTanks) throw new InvalidDataException($"{source}: a part ship in play has at most {MaxTanks} tanks");
        if (!(catalog.HullPerTonne > 0)) throw new InvalidDataException($"{source}: the part catalogue names no hit points (hullPerTonne)");
        var blocks = new DesignBox[tree.Parts.Length];
        var tank = 0;
        for (var i = 0; i < blocks.Length; i++)
        {
            ref readonly var part = ref tree.Resolved[i];
            var mass = part.Figure("mass");
            var fuel = FuelKind.None;
            var capacity = 0f;
            if (tank < drives.Tanks.Length && drives.Tanks[tank].Block == i)
            {
                fuel = drives.Tanks[tank].Kind;
                capacity = drives.Tanks[tank].Capacity;
                tank++;
            }

            var type = new BlockType
            {
                Id = part.Definition.Id,
                Name = part.Definition.Role,
                Core = i == 0,
                Cargo = part.Definition.Rack?.Capacity(part, catalog.Cargo) ?? 0,
                Tractor = part.Definition.Tractor,
                // A laser, a hopper and a bin answer as a block ship's do: its lasers are listed from these, a tractor
                // beam asks for a hopper and a bin before it looks at a chunk, and a lost bin is found by its capacity.
                Laser = part.Definition.Laser?.Spec(),
                Hopper = part.Definition.Hopper is not null,
                OreCapacity = (float)(1000 * part.Figure(PartMining.OreFigure)),
                // A bay answers as a block ship's does: the design lists its bays from these, and every bay rule
                // reads its figures here.
                Bay = part.Definition.Bay?.Spec(),
                Mass = (float)mass,
                Hull = (float)(mass * catalog.HullPerTonne),
                Tank = fuel,
                FuelCapacity = capacity,
                // What a block ship's sensor and charting blocks say of it, a part ship's sensing parts say: whoever
                // asks whether a hull has a live sensor or can chart asks its blocks, and so these.
                Sensor = part.Figure(PartDefinition.SensorFigure) > 0,
                Charting = part.Definition.Charts,
            };
            blocks[i] = new DesignBox(new GridPoint(i % Row, i / Row % Row, i / (Row * Row)), new GridSize(1, 1, 1), type);
        }

        return new BoxDesign(name, 1f, blocks, limits, source, kind, color);
    }

    /// <summary>
    /// The box each part's solids lie in, in the hull's frame and metres about the command pivot: what stands in for
    /// a block's place and size wherever one is asked of a part (a contact's mark, the middle of what was touched).
    /// </summary>
    internal static void Bounds(ReadOnlySpan<HullCollider> solids, Span<Vector3> centers, Span<Vector3> halves)
    {
        Span<Vector3> low = centers;
        Span<Vector3> high = halves;
        low.Fill(new Vector3(float.PositiveInfinity));
        high.Fill(new Vector3(float.NegativeInfinity));
        foreach (ref readonly var solid in solids)
        {
            var reach = BoxCollision.OrientedBounds(solid.Half, solid.Orientation);
            low[solid.Owner] = Vector3.Min(low[solid.Owner], solid.Center - reach);
            high[solid.Owner] = Vector3.Max(high[solid.Owner], solid.Center + reach);
        }

        for (var i = 0; i < centers.Length; i++)
        {
            var (a, b) = (low[i], high[i]);
            centers[i] = (a + b) * 0.5f;
            halves[i] = (b - a) * 0.5f;
        }
    }

    /// <summary>
    /// A part hull's flight figures and data sheet, from the parts it still has and what its tanks hold: mass, centre
    /// and moments from the live parts and their fuel, a push in each direction from the nozzles that point that way,
    /// turning from the gyros and the nozzles' levers, power and storage from the modules. A pure function of its
    /// arguments, in a fixed order, that takes no memory: the server and a predicting client read the same figures
    /// from the same hull, every tick. <paramref name="kilograms"/> may be empty, for full tanks.
    /// </summary>
    internal static void Figures(HullDesign design, FlightRules rules, ReadOnlySpan<ulong> alive, ReadOnlySpan<double> kilograms, out FlightParams flight, out HullStats stats, ReadOnlySpan<HoldContainer> cargo = default,
        ReadOnlySpan<OreBin> ore = default)
    {
        var drives = design.Drives!;
        var tanks = drives.Tanks;
        Span<double> fills = stackalloc double[tanks.Length];
        Span<double> held = stackalloc double[Fuels.Count + 1];
        Span<double> room = stackalloc double[Fuels.Count + 1];
        held.Clear();
        room.Clear();
        for (var i = 0; i < tanks.Length; i++)
        {
            ref readonly var tank = ref tanks[i];
            if (!BlockSet.Has(alive, tank.Block))
            {
                fills[i] = 0;
                continue;
            }

            var level = kilograms.IsEmpty ? tank.Capacity : Level(kilograms[i], tank.Capacity);
            fills[i] = level / tank.Capacity;
            held[(int)tank.Kind] += level;
            room[(int)tank.Kind] += tank.Capacity;
        }

        var mass = design.PartSums!.Evaluate(alive, fills).Merge(design.PartSums.Payload(alive, cargo, ore));

        double generated = 0, storage = 0, gyro = 0, idle = 0, shield = 0, recharge = 0, draw = 0;
        foreach (ref readonly var module in drives.Modules.AsSpan())
        {
            if (!BlockSet.Has(alive, module.Owner)) continue;
            generated += module.Generation;
            storage += module.Storage;
            gyro += module.Torque;
            idle += module.Power;
            shield += module.Shield;
            recharge += module.Recharge;
            draw += module.ShieldPower;
        }

        // The drive, by the rule a ship of blocks has: the first drive the hull still has says the kind and the
        // reach, and every live drive adds to how fast the charge is taken in. Admission holds a tree to one kind.
        var jump = FtlKind.None;
        double jumpPower = 0, jumpSectors = 0;
        foreach (ref readonly var drive in drives.Ftl.AsSpan())
        {
            if (!BlockSet.Has(alive, drive.Owner)) continue;
            if (jump == FtlKind.None) (jump, jumpSectors) = (drive.Kind, drive.Sectors);
            jumpPower += drive.Power;
        }

        // The same sums the allocator starts a tick from, with every fuel counted as held: a rating does not fall
        // with an empty tank, as a block ship's does not.
        Span<double> push = stackalloc double[Facings.Count * ThrustTable.Kinds];
        Span<double> burnt = stackalloc double[Facings.Count * ThrustTable.Kinds];
        Span<double> power = stackalloc double[Fuels.Count + 1];
        push.Clear();
        burnt.Clear();
        power.Clear();
        Double3 turnPlus = new(gyro, gyro, gyro), turnMinus = turnPlus;
        foreach (ref readonly var jet in drives.Jets.AsSpan())
        {
            if (!BlockSet.Has(alive, jet.Owner)) continue;
            var kind = jet.Fuel == FuelKind.None ? Fuels.Count : (int)jet.Fuel - 1;
            Along(push, burnt, kind, 0, jet.Push.X, jet);
            Along(push, burnt, kind, 1, jet.Push.Y, jet);
            Along(push, burnt, kind, 2, jet.Push.Z, jet);
            power[(int)jet.Fuel] += jet.Power;
            var arm = PartPose.Cross(jet.Position - mass.Center, jet.Push) * jet.Thrust;
            turnPlus += new Double3(Math.Max(0, arm.X), Math.Max(0, arm.Y), Math.Max(0, arm.Z));
            turnMinus += new Double3(Math.Max(0, -arm.X), Math.Max(0, -arm.Y), Math.Max(0, -arm.Z));
        }

        var tonnes = Math.Max((float)mass.Mass, 0.01f);
        var thrust = default(ThrustTable);
        var burn = default(ThrustTable);
        var strongest = 0f;
        for (var direction = 0; direction < Facings.Count; direction++)
        {
            var sum = 0f;
            for (var kind = 0; kind < ThrustTable.Kinds; kind++)
            {
                var at = direction * ThrustTable.Kinds + kind;
                thrust[at] = (float)push[at] / tonnes;
                burn[at] = (float)burnt[at];
                sum += thrust[at];
            }

            strongest = Math.Max(strongest, sum);
        }

        var inertia = Vector3.Max(new Vector3((float)mass.Inertia.XX, (float)mass.Inertia.YY, (float)mass.Inertia.ZZ), new Vector3(0.001f));
        var turnAcceleration = new Vector3(
            (float)Math.Min(turnPlus.X, turnMinus.X), (float)Math.Min(turnPlus.Y, turnMinus.Y), (float)Math.Min(turnPlus.Z, turnMinus.Z)) / inertia;
        var turnRate = new Vector3(MathF.Sqrt(turnAcceleration.X), MathF.Sqrt(turnAcceleration.Y), MathF.Sqrt(turnAcceleration.Z)) * rules.TurnRatePerRootAcceleration;
        var maxSpeed = rules.SpeedPerRootAcceleration * MathF.Sqrt(strongest);

        // A part's hit points when intact, for each part the hull still has, in part order.
        var hull = 0f;
        var capacityUnits = 0f;
        var parts = 0;
        var points = design.IntactHitPoints;
        for (var i = 0; i < points.Length; i++)
        {
            if (!BlockSet.Has(alive, i)) continue;
            hull += points[i];
            capacityUnits += design.Types[i].Cargo;
            parts++;
        }

        // The scanner of each family, by the rule a ship of blocks has: the best quality, then the highest mark, then
        // the first in the tree's order. It is equipment exactly while its part is; it is named by its part, one more
        // than the part's index, as a block ship's is by its mount.
        ModuleEquipment gasScanner = default, asteroidScanner = default, asteroidLocator = default;
        foreach (ref readonly var scanner in drives.Scanners.AsSpan())
        {
            if (!BlockSet.Has(alive, scanner.Owner)) continue;
            ref var chosen = ref asteroidLocator;
            if (scanner.Spec.Family == ModuleFamily.GasScanner) chosen = ref gasScanner;
            else if (scanner.Spec.Family == ModuleFamily.AsteroidScanner) chosen = ref asteroidScanner;
            if (chosen.Mount == 0 || scanner.Spec.Quality > chosen.Quality
                || scanner.Spec.Quality == chosen.Quality && scanner.Spec.Mark > chosen.Mark)
                chosen = ModuleEquipment.Of(scanner.Owner + 1, scanner.Spec);
        }

        var byFuel = TankFuel.Fuel(power);
        var capacity = TankFuel.Fuel(room);
        flight = new FlightParams
        {
            Thrust = thrust,
            Burn = burn,
            FuelCapacity = capacity,
            BoostFuelMultiplier = rules.BoostFuelMultiplier,
            ShedAcceleration = strongest * BoxHullSums.ShedShare,
            BoostMultiplier = rules.BoostThrustMultiplier,
            MaxSpeed = maxSpeed,
            BoostMaxSpeed = maxSpeed * rules.BoostSpeedMultiplier,
            TurnRate = turnRate,
            TurnAcceleration = turnAcceleration,
            HeatRate = 1f / rules.BoostHeatSeconds,
            CoolRate = 1f / rules.CoolSeconds,
            ColdHeating = rules.ColdCloudHeating,
            ColdCooling = rules.ColdCloudCooling,
            Mass = tonnes,
            Inertia = inertia,
            CenterOfMass = Single(mass.Center),
            Radius = design.Collision.Radius,
            HullPoints = hull,
            ShieldCapacity = (float)shield,
            ShieldRecharge = (float)recharge * rules.ShieldRechargeMultiplier,
            ShieldPower = (float)draw * rules.ShieldRechargeMultiplier,
            ShieldRestartPower = (float)draw * rules.ShieldRechargeMultiplier * rules.ShieldRestartPowerMultiplier,
            ShieldDelay = rules.ShieldRechargeDelaySeconds,
            PowerGenerated = (float)generated,
            IdlePower = (float)idle,
            ThrustPower = byFuel.Nitrogen + byFuel.Hydrazine + byFuel.Bipropellant + (float)power[0],
            ThrustPowerByFuel = byFuel,
            ShieldRestartFraction = rules.ShieldRestartFraction,
            BoostPowerMultiplier = rules.BoostPowerMultiplier,
            EnergyStorage = (float)storage,
            BoostEnergyFloor = rules.BoostEnergyFloor * (float)storage,
            LaserEnergyFloor = rules.LaserResumeBattery * (float)storage,
            ShieldContactSpeed = rules.ShieldContactSpeed,
            ShieldImpactEnergyFraction = rules.ShieldImpactEnergyFraction,
            CollisionSafeSpeed = rules.CollisionSafeSpeed,
            CollisionDamagePerTonneSpeedSquared = rules.CollisionDamagePerTonneSpeedSquared,
            CollisionBounce = rules.CollisionBounce,
            CollisionShieldCost = rules.CollisionShieldCost,
            Ftl = jump,
            // A drive that takes power faster charges sooner; what a jump costs in all is the same.
            FtlPower = (float)jumpPower * rules.FtlChargeMultiplier,
            FtlEnergy = rules.FtlEnergyPerTonne * tonnes,
            FtlMaxDistance = (float)jumpSectors * rules.SectorSize,
            FtlAlignCosine = MathF.Cos(rules.FtlAlignDegrees * MathF.PI / 180f),
            FtlCalculateSeconds = rules.FtlCalculateSeconds,
            FtlTunnelSeconds = rules.FtlTunnelSeconds,
            FtlSpeed = rules.FtlSpeed,
            FtlArriveSeconds = rules.FtlArriveSeconds,
        };

        stats = new HullStats
        {
            CargoHold = capacityUnits,
            HullPoints = hull,
            Mass = tonnes,
            Size = design.PartExtent,
            Blocks = parts,
            Acceleration = flight.Push(BlockFacing.Front),
            Deceleration = flight.Push(BlockFacing.Back),
            LateralAcceleration = Math.Min(flight.Acceleration.X, flight.Acceleration.Y),
            FuelCapacity = capacity,
            MaxSpeed = maxSpeed,
            BoostMaxSpeed = maxSpeed * rules.BoostSpeedMultiplier,
            TurnRate = turnRate,
            ShieldCapacity = flight.ShieldCapacity,
            ShieldRecharge = flight.ShieldRecharge,
            PowerRequired = flight.PowerRequired,
            PowerGenerated = (float)generated,
            EnergyStorage = (float)storage,
            Ftl = jump,
            FtlEnergy = flight.FtlEnergy,
            FtlPower = flight.FtlPower,
            FtlMaxDistance = flight.FtlMaxDistance,
            GasScanner = gasScanner,
            AsteroidScanner = asteroidScanner,
            AsteroidLocator = asteroidLocator,
        };
    }

    /// <summary>
    /// How far a part hull senses, in metres: the longest reach among the sensing parts it still has, and nothing
    /// when it has none. The figure is the catalogue's (<see cref="PartDefinition.SensorFigure"/>). Whoever asks
    /// gives a hull without one the content's proximity radius, as a ship of blocks with no sensor block has.
    /// Takes no memory.
    /// </summary>
    internal static double SensorReach(HullDesign design, ReadOnlySpan<ulong> alive)
    {
        var reach = 0.0;
        foreach (ref readonly var sensor in design.Drives!.Sensors.AsSpan())
            if (alive.IsEmpty || BlockSet.Has(alive, sensor.Owner))
                reach = Math.Max(reach, sensor.Reach);
        return reach;
    }

    // What one nozzle adds along one axis: its thrust and burn in the direction its push has a share in.
    private static void Along(Span<double> push, Span<double> burnt, int kind, int axis, double share, in PartDrives.Jet jet)
    {
        if (share == 0) return;
        var at = (2 * axis + (share > 0 ? 0 : 1)) * ThrustTable.Kinds + kind;
        push[at] += Math.Abs(share) * jet.Thrust;
        burnt[at] += Math.Abs(share) * jet.Burn;
    }

    /// <summary>
    /// What a tank holds, as flight may read it: between nothing and its capacity, and nothing for a figure that is
    /// no number. A client's tanks come off the wire.
    /// </summary>
    internal static double Level(double kilograms, double capacity) => kilograms >= 0 ? Math.Min(kilograms, capacity) : 0;

    /// <summary>
    /// One tick of a part hull under <paramref name="input"/>, in place of <see cref="FlightModel.Step"/>: the hull's
    /// state, alive bits and tanks go into <paramref name="ship"/>, <see cref="PartFlight.Step"/> flies it, and what
    /// comes out is rounded back into the state, once. <paramref name="flight"/> takes the mass, centre and moments
    /// the tick ends with, since a burn moves them and the velocity is that of the new centre. The server and a
    /// predicting client both call exactly this. Takes no memory.
    /// </summary>
    /// <remarks>
    /// Figures that <see cref="FlightParams.MakeWreck"/> has run on (a hull with no owner) make the tick a wreck's:
    /// it drifts and turns freely, and nothing of it works, whatever <paramref name="input"/> asks. A server makes
    /// no wreck of a part ship yet, but a client is told a hull's owner by a server and must not fly on trust.
    /// </remarks>
    internal static void Step(PartFlight ship, ref HullState state, in FlightInput input, ReadOnlySpan<ulong> alive, Span<double> tanks,
        ref FlightParams flight, out PowerFlow power, out FuelFlow fuel, ReadOnlySpan<HoldContainer> cargo = default,
        ReadOnlySpan<OreBin> ore = default)
    {
        var drives = ship.Drives;
        for (var i = 0; i < tanks.Length; i++)
            tanks[i] = Level(tanks[i], drives.Tanks[i].Capacity);
        state.Orientation = Settle(state.Orientation);
        var before = Pose(state.Orientation);
        ship.Restore(new PartMotion(state.Position, Double(state.Velocity), Double(state.AngularVelocity), before,
            state.Energy, state.Heat, state.Boosting, state.BoostLocked), alive, tanks, cargo, ore);
        ship.Step(input, input.ComputerOff && drives.Switch, cold: flight.Cold, wreck: flight.Wreck);

        state.Position = ship.Position;
        state.Velocity = Single(ship.Velocity);
        state.AngularVelocity = Single(ship.Spin);
        // A hull that did not turn keeps the very quaternion it had: going by way of the matrix and back would
        // walk it a rounding at a time.
        if (ship.Orientation != before)
        {
            var turned = HullCollider.TurnOf(ship.Orientation);
            // Of the two quaternions for one attitude, the one on the old one's side, so nothing that blends
            // attitudes between snapshots goes the long way round.
            var old = state.Orientation;
            if (turned.X * old.X + turned.Y * old.Y + turned.Z * old.Z + turned.W * old.W < 0f)
                turned = new Quaternion(-turned.X, -turned.Y, -turned.Z, -turned.W);
            state.Orientation = Settle(turned);
        }

        state.Heat = (float)ship.Heat;
        state.Boosting = ship.Boosting;
        state.BoostLocked = ship.Locked;
        ship.Kilograms.CopyTo(tanks);
        state.Fuel = ship.Fuel.Amount;
        power = ship.Power;
        // A reactor can feed an emitter even with no battery. Spend the surplus before limiting storage.
        var available = (float)ship.Available;
        if (flight.ShieldCapacity <= 0f) state.Shield = 0f;
        FlightModel.Recharge(ref state, flight, HullSim.Dt, ref available, ref power);
        FlightModel.PayTractors(flight, HullSim.Dt, ref available, ref power);
        FlightModel.PayLasers(flight, HullSim.Dt, ref available, ref power);
        state.Energy = Math.Min(available, flight.EnergyStorage);
        fuel = ship.Fuel;

        // Which way the hull was pushed, as the share of what that direction could give, and what fired.
        var force = ship.Force;
        var (plus, minus) = (ship.Positive, ship.Negative);
        var ion = false;
        var throttles = ship.Throttles;
        for (var i = 0; i < throttles.Length && !ion; i++)
            ion = throttles[i] > 0 && drives.Jets[i].Fuel == FuelKind.None;
        state.Thrust = ThrustState.Of(Share(force.X, plus.X, minus.X), Share(force.Y, plus.Y, minus.Y), Share(force.Z, plus.Z, minus.Z),
            fuel.Burn.Nitrogen > 0f, fuel.Burn.Hydrazine > 0f, fuel.Burn.Bipropellant > 0f, ion, ship.Boosting);

        var mass = ship.Mass;
        flight.Mass = Math.Max((float)mass.Mass, 0.01f);
        flight.CenterOfMass = Single(mass.Center);
        flight.Inertia = Vector3.Max(new Vector3((float)mass.Inertia.XX, (float)mass.Inertia.YY, (float)mass.Inertia.ZZ), new Vector3(0.001f));
    }

    /// <summary>
    /// How many floats either way the largest component of an attitude is tried before <see cref="Settle"/> gives
    /// up. Eight are enough by the argument there; where the component lies just under a half its floats are half as
    /// far apart, so twice that. Two were the most any of the attitudes <c>PartShipTests</c> settles needed.
    /// </summary>
    private const int SettleSteps = 16;

    /// <summary>
    /// The attitude <paramref name="q"/> as one that bringing it to unit length in single precision leaves exactly as
    /// it is. A hull record's reader does that to every attitude it takes (<c>HullRecord.TryRead</c>), and
    /// normalising is not its own fixed point: an attitude rounded from doubles came back a rounding away on the
    /// pilot's client, which then stepped from other floats than the server had, and where a discrete choice hung on
    /// them (a spin coming to rest) one side came to rest while the other fired. So a step starts from and leaves
    /// only attitudes the wire carries unchanged.
    /// <para>
    /// Normalising again until nothing changes does not get there: it can end in two attitudes a rounding apart that
    /// turn into each other for ever. What it leaves alone is known exactly (<see cref="Kept"/>), so one is looked
    /// for: the attitude brought to unit length in doubles and rounded once, then its largest component moved a
    /// float at a time, down and up. That finds one, because the sum of the squares rises with that component, never
    /// by more than three of its roundings a float, and the sums that are kept span three and a half of them: it
    /// cannot step over them, and the first try is within four roundings of them. The same plain arithmetic on the
    /// server and on a client, so both end on the same floats.
    /// </para>
    /// <para>
    /// What is no attitude (no length, or no number) settles as none, as the record's reader takes it. The last
    /// line is a kept attitude too; by the argument above it is never reached.
    /// </para>
    /// </summary>
    internal static Quaternion Settle(Quaternion q)
    {
        // What a step or the wire left: nearly always.
        if (Kept(q)) return q;

        double x = q.X, y = q.Y, z = q.Z, w = q.W;
        var length = Math.Sqrt(x * x + y * y + z * z + w * w);
        if (!(length > 0) || double.IsPositiveInfinity(length)) return Quaternion.Identity;
        q = new Quaternion((float)(x / length), (float)(y / length), (float)(z / length), (float)(w / length));
        if (Kept(q)) return q;

        // The largest component: a half at least, so a float of it moves the sum by one to two of its roundings.
        var axis = 0;
        var largest = MathF.Abs(q.X);
        if (MathF.Abs(q.Y) > largest) (axis, largest) = (1, MathF.Abs(q.Y));
        if (MathF.Abs(q.Z) > largest) (axis, largest) = (2, MathF.Abs(q.Z));
        if (MathF.Abs(q.W) > largest) (axis, largest) = (3, MathF.Abs(q.W));
        var sign = Component(q, axis) < 0f ? -1f : 1f;
        var (down, up) = (largest, largest);
        for (var step = 0; step < SettleSteps; step++)
        {
            down = MathF.BitDecrement(down);
            var lower = With(q, axis, sign * down);
            if (Kept(lower)) return lower;

            // At one the sum is one at least: nothing above it is ever wanted.
            if (up >= 1f) continue;
            up = MathF.BitIncrement(up);
            var higher = With(q, axis, sign * up);
            if (Kept(higher)) return higher;
        }

        return Quaternion.Identity;
    }

    /// <summary>
    /// Whether bringing <paramref name="q"/> to unit length in single precision leaves it exactly as it is: its
    /// squares, summed in pairs as the runtime sums them (x64 and ARM64 alike), come to a float whose root is one,
    /// which is one itself or the float after it. Every component is then divided by one. Plain arithmetic in a fixed
    /// order, so it is the same answer on every machine; <c>PartShipTests</c> holds it against the runtime's own.
    /// </summary>
    private static bool Kept(Quaternion q) => MathF.Sqrt(q.X * q.X + q.Y * q.Y + (q.Z * q.Z + q.W * q.W)) == 1f;

    private static float Component(Quaternion q, int axis) => axis switch { 0 => q.X, 1 => q.Y, 2 => q.Z, _ => q.W };

    private static Quaternion With(Quaternion q, int axis, float value) => axis switch
    {
        0 => new Quaternion(value, q.Y, q.Z, q.W),
        1 => new Quaternion(q.X, value, q.Z, q.W),
        2 => new Quaternion(q.X, q.Y, value, q.W),
        _ => new Quaternion(q.X, q.Y, q.Z, value),
    };

    private static float Share(double force, double plus, double minus) =>
        force > 0 && plus > 0 ? (float)(force / plus) : force < 0 && minus > 0 ? (float)(force / minus) : 0f;

    /// <summary>
    /// A hull's attitude as the frame flight turns in: the quaternion brought to unit length in doubles, then its
    /// three axes, in plain arithmetic. <see cref="HullCollider.TurnOf"/> is the way back.
    /// </summary>
    internal static PartPose Pose(Quaternion q)
    {
        double x = q.X, y = q.Y, z = q.Z, w = q.W;
        var length = Math.Sqrt(x * x + y * y + z * z + w * w);
        if (!(length > 0)) return PartPose.Frame(default, default);
        (x, y, z, w) = (x / length, y / length, z / length, w / length);
        return new PartPose(default,
            new Double3(1 - 2 * (y * y + z * z), 2 * (x * y + z * w), 2 * (x * z - y * w)),
            new Double3(2 * (x * y - z * w), 1 - 2 * (x * x + z * z), 2 * (y * z + x * w)),
            new Double3(2 * (x * z + y * w), 2 * (y * z - x * w), 1 - 2 * (x * x + y * y)));
    }

    private static Double3 Double(Vector3 v) => new(v.X, v.Y, v.Z);

    private static Vector3 Single(Double3 v) => new((float)v.X, (float)v.Y, (float)v.Z);
}
