using System.Text.Json.Nodes;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>Holds the flight computer to the best answer the jets and wheels have, on long and lopsided ships whose
/// levers nearly line up. Runs on the frozen rules and catalogue of <see cref="PartFlightTests"/>.</summary>
public sealed class PartSteeringTests
{
    private static readonly FlightInput Brake = new() { Dampeners = true };

    private static readonly PartCatalog Catalog = Roomy();

    /// <summary>Short tanks to long ones, with the gyro and without it.</summary>
    public static TheoryData<int, bool> Haulers
    {
        get
        {
            var data = new TheoryData<int, bool>();
            foreach (int tank in new[] { 3, 4, 6, 8, 12 })
            {
                data.Add(tank, true);
                data.Add(tank, false);
            }
            return data;
        }
    }

    private static PartCatalog Roomy()
    {
        var json = JsonNode.Parse(PartFlightTests.Industrial)!;
        json["limits"]!["maxParts"] = 256;
        json["limits"]!["maxBoxes"] = 512;
        json["limits"]!["maxBytes"] = 16384;
        return PartCatalog.Load(json.ToJsonString());
    }

    // Parts may be added in any order. A tree lists each before its children, branch by branch.
    private sealed class Build
    {
        private readonly List<PartInstance> _parts = [];

        internal int Add(string type, string size, int parent = -1, string on = "", string? own = null, int steps = 0,
            PartAngles angles = default, int u = 0, int v = 0)
        {
            _parts.Add(parent < 0 ? new(type, size) : new(type, size, steps, parent, new(on, own, angles, u, v)));
            return _parts.Count - 1;
        }

        internal PartDrives Done()
        {
            var order = new List<int>();
            void Walk(int part)
            {
                order.Add(part);
                for (int i = 0; i < _parts.Count; i++)
                    if (_parts[i].Parent == part) Walk(i);
            }
            Walk(0);
            var parts = order.Select(i => _parts[i] with { Parent = order.IndexOf(_parts[i].Parent) }).ToArray();
            Assert.True(PartRules.TryCreate(Catalog, parts, out var tree, out var error), error);
            return new(tree!);
        }
    }

    // A hauler: thrusters on two bays near the nose, a tank behind them and the engines at the far end. The longer
    // the tank, the further the thrusters sit ahead of the mass centre, all on one side of it.
    private static PartDrives Hauler(int tank, bool bigEngine = false)
    {
        var build = new Build();
        var across = new PartAngles(Z: 90);
        int cockpit = build.Add("cockpit", "S");
        int small = build.Add("serviceBay", "S", cockpit, "tail", "nose");
        build.Add("gyro", "S", small, "S1");
        build.Add("thruster", "S", small, "port", "base", angles: across);
        build.Add("thruster", "S", small, "starboard", "base", angles: across);
        int adapter = build.Add("adapter", "S", small, "tail", "nose");
        int bay = build.Add("serviceBay", "M", adapter, "tail", "nose");
        build.Add("reactor", "S", bay, "S1");
        build.Add("battery", "S", bay, "S2");
        build.Add("thruster", "M", bay, "port", "base", angles: across);
        build.Add("thruster", "M", bay, "starboard", "base", angles: across);
        int fuel = build.Add("tank", "M", bay, "tail", "nose", tank);
        if (bigEngine) build.Add("engine", "M", fuel, "tail", "nose");
        else
        {
            int truss = build.Add("truss", "M", fuel, "tail", "nose", 2);
            build.Add("engine", "S", truss, "tailPort", "nose");
            build.Add("engine", "S", truss, "tailStarboard", "nose");
        }
        return build.Done();
    }

    // One engine off to a side, and thruster blocks anywhere on the hull, turned any way.
    private static PartDrives Lopsided(int seed, int thrusters)
    {
        var draws = new CollisionDraws((ulong)seed);
        int Any(int span) => draws.Below(2 * span + 1) - span;
        var build = new Build();
        int cockpit = build.Add("cockpit", "M");
        int bay = build.Add("serviceBay", "M", cockpit, "tail", "nose");
        build.Add("reactor", "M", bay, "M1");
        int body = build.Add("fuselage", "M", bay, "tail", "nose", 2 + draws.Below(11));
        int fuel = build.Add("tank", "M", body, "tail", "nose", 2 + draws.Below(11));
        int truss = build.Add("truss", "M", fuel, "tail", "nose", 1 + draws.Below(8));
        build.Add("engine", "S", truss, "tailPort", "nose");
        string[] faces = ["portFore", "starboardFore", "portAft", "starboardAft", "port", "starboard"];
        for (int i = 0; i < thrusters; i++)
        {
            int face = draws.Below(6);
            build.Add("thruster", "M", face < 4 ? body : bay, faces[face], "base",
                angles: new(draws.Below(40), draws.Below(40), draws.Below(360)), u: Any(400), v: Any(700));
        }
        return build.Done();
    }

    private static int Wheel(PartDrives layout) => layout.Modules.First(m => m.Torque > 0).Owner;

    // The same bounded least squares, one jet at a time with no shortcut, until the sweeps run out.
    private static (Double3 Force, Double3 Torque) Reference(PartDrives layout, PartFlight ship, double gyro,
        Double3 force, Double3 torque, int sweeps)
    {
        double longest = 0;
        var columns = new List<(Double3 Force, Double3 Torque, double Size)>();
        foreach (var jet in layout.Jets)
        {
            if (!BlockSet.Has(ship.Alive, jet.Owner)) continue;
            var arm = PartPose.Cross(jet.Position - ship.Mass.Center, jet.Push);
            longest = Math.Max(longest, PartAllocator.Dot(arm, arm));
            columns.Add((jet.Push * jet.Thrust, arm * jet.Thrust, 0));
        }
        double weight = 16 / longest;
        for (int i = 0; i < columns.Count; i++)
        {
            var (f, t, _) = columns[i];
            columns[i] = (f, t, PartAllocator.Dot(f, f) + weight * PartAllocator.Dot(t, t));
        }
        var throttles = new double[columns.Count];
        var (missingForce, missingTorque, wheel) = (force, torque, default(Double3));
        for (int sweep = 0; sweep < sweeps; sweep++)
        {
            var free = missingTorque + wheel;
            wheel = PartAllocator.Clip(free, gyro);
            missingTorque = free - wheel;
            for (int i = 0; i < columns.Count; i++)
            {
                var (f, t, size) = columns[i];
                double gain = PartAllocator.Dot(f, missingForce) + weight * PartAllocator.Dot(t, missingTorque);
                double next = Math.Clamp(throttles[i] + gain / size, 0, 1), change = next - throttles[i];
                throttles[i] = next;
                missingForce -= f * change;
                missingTorque -= t * change;
            }
        }
        return (force - missingForce, torque - missingTorque);
    }

    private static void Matches(PartDrives layout, PartFlight ship, double gyro, Double3 force, Double3 torque, int sweeps)
    {
        var allocator = new PartAllocator(layout.Jets.Length);
        allocator.Prepare(layout, ship.Mass.Center, ship.Alive, [0, 0, 0, 100], gyro, 1);
        allocator.Solve(force, torque);
        Assert.InRange(allocator.Steps, 0, PartAllocator.MaxSteps - 1);
        Span<double> burn = stackalloc double[4];
        allocator.Deliver(layout, 1, burn, out var given, out var moment);
        var (best, bestMoment) = Reference(layout, ship, gyro, force, torque, sweeps);
        // A moment counts as force at four metres, about what it is worth to the solver on these ships.
        double size = Math.Max(best.Length, bestMoment.Length / 4);
        Assert.InRange((given - best).Length, 0, .02 * size);
        Assert.InRange((moment - bestMoment).Length / 4, 0, .02 * size);
        // A key never pushes the ship backwards unless the best answer does.
        if (PartAllocator.Dot(best, force) >= 0) Assert.True(PartAllocator.Dot(given, force) >= -1e-6 * force.Length);
    }

    [Theory]
    [MemberData(nameof(Haulers))]
    public void ALongHaulerGetsTheBestAnswerOnEveryAxis(int tank, bool gyro)
    {
        var layout = Hauler(tank);
        var ship = new PartFlight(layout, PartFlightTests.Rules);
        if (!gyro) ship.Lose(Wheel(layout));
        var all = new PartAllocator(layout.Jets.Length);
        all.Prepare(layout, ship.Mass.Center, ship.Alive, [0, 0, 0, 100], gyro ? 80 : 0, 1);
        foreach (int sign in new[] { 1, -1 })
            for (int axis = 0; axis < 6; axis++)
            {
                var one = new Double3(axis % 3 == 0 ? 1 : 0, axis % 3 == 1 ? 1 : 0, axis % 3 == 2 ? 1 : 0);
                var most = axis < 3 ? sign > 0 ? all.Positive : all.Negative : sign > 0 ? all.TurnPositive : all.TurnNegative;
                var order = one * (sign * PartAllocator.Dot(one, most));
                Matches(layout, ship, gyro ? 80 : 0, axis < 3 ? order : default, axis < 3 ? default : order, 1000);
            }
    }

    [Theory]
    [InlineData(1, 5)]
    [InlineData(2, 12)]
    [InlineData(3, 18)]
    [InlineData(4, 25)]
    [InlineData(5, 25)]
    [InlineData(6, 25)]
    public void LopsidedShipsGetTheBestAnswerToAnyMixOfKeys(int seed, int thrusters)
    {
        var layout = Lopsided(seed, thrusters);
        Assert.Equal(5 * thrusters + 1, layout.Jets.Length);
        var ship = new PartFlight(layout, PartFlightTests.Rules);
        var draws = new CollisionDraws((ulong)seed + 100);
        double Key(double plus, double minus)
        {
            double key = (draws.Below(3) - 1) * (1 + draws.Below(127)) / 127d;
            return key * (key > 0 ? plus : minus);
        }
        foreach (double gyro in new[] { 0, 150d })
        {
            var all = new PartAllocator(layout.Jets.Length);
            all.Prepare(layout, ship.Mass.Center, ship.Alive, [0, 0, 0, 100], gyro, 1);
            var (p, n, tp, tn) = (all.Positive, all.Negative, all.TurnPositive, all.TurnNegative);
            for (int i = 0; i < 12; i++)
            {
                var force = new Double3(Key(p.X, n.X), Key(p.Y, n.Y), Key(p.Z, n.Z));
                var torque = i < 6 ? default : new Double3(Key(tp.X, tn.X), Key(tp.Y, tn.Y), Key(tp.Z, tn.Z));
                if (force == default && torque == default) continue;
                Matches(layout, ship, gyro, force, torque, 5000);
            }
        }
    }

    // Up, in kN after ten seconds, as a thousand sweeps of the old solver gave it. Its eight sweeps gave 0.26, -1.98
    // and -3.12 on the three longest without a gyro: the key pushed the ship down.
    [Theory]
    [InlineData(3, 32.90, 15.83)]
    [InlineData(4, 30.18, 12.57)]
    [InlineData(6, 26.21, 9.12)]
    [InlineData(8, 22.69, 7.24)]
    [InlineData(12, 16.14, 5.18)]
    public void UpLiftsALongHauler(int tank, double steady, double lost)
    {
        foreach (bool gyro in new[] { true, false })
        {
            var layout = Hauler(tank);
            var ship = new PartFlight(layout, PartFlightTests.Rules);
            if (!gyro) ship.Lose(Wheel(layout));
            for (int i = 0; i < 600; i++)
            {
                ship.Step(new() { Vertical = 127, Dampeners = true });
                Assert.True(ship.Force.Y > 0);
            }
            double best = gyro ? steady : lost;
            Assert.InRange(ship.Force.Y, .98 * best, 1.02 * best);
        }
    }

    [Theory]
    [MemberData(nameof(Haulers))]
    public void DampenersOnlyEverSlowAHaulerAndBringItToExactRest(int tank, bool gyro)
    {
        foreach (var key in new FlightInput[] { new() { Vertical = 127 }, new() { Pitch = 127, Yaw = 60 },
            new() { Forward = 127, Vertical = -60, Roll = 127 }, new() { Strafe = -127, Vertical = 90 } })
        {
            var layout = Hauler(tank);
            var ship = new PartFlight(layout, PartFlightTests.Rules);
            if (!gyro) ship.Lose(Wheel(layout));
            for (int i = 0; i < 120; i++) ship.Step(key with { Dampeners = true });
            Assert.True(ship.Velocity.Length + ship.Spin.Length > 0);
            int ticks = 0;
            while (ship.Velocity != default || ship.Spin != default)
            {
                Assert.True(++ticks < 60 * 20, $"{ship.Velocity.Length} m/s and {ship.Spin.Length} rad/s left");
                double before = ship.Velocity.Length;
                ship.Step(Brake);
                // Only a ship without a wheel, and nearly at rest, may spend some drift to end its spin.
                if (gyro || before > .01) Assert.InRange(ship.Velocity.Length, 0, before + 1e-9);
            }
            ship.Step(Brake);
            var (at, facing, fuel) = (ship.Position, ship.Orientation, ship.Kilograms.ToArray());
            for (int i = 0; i < 200; i++)
            {
                ship.Step(Brake);
                Assert.Equal(default, ship.Velocity);
                Assert.Equal(default, ship.Spin);
                Assert.Equal(default, ship.Gyro);
                Assert.Equal(0, ship.Power.Thrust);
                Assert.Equal(default, ship.Fuel.Burn);
                Assert.False(ship.Throttles.ContainsAnyExcept(0d));
            }
            Assert.Equal(at, ship.Position);
            Assert.Equal(facing, ship.Orientation);
            Assert.Equal(fuel, ship.Kilograms);
        }
    }

    [Theory]
    [MemberData(nameof(Haulers))]
    public void DampenersNeverSpeedUpADriftInAnyDirection(int tank, bool gyro)
    {
        var draws = new CollisionDraws((ulong)tank);
        for (int run = 0; run < 8; run++)
        {
            var layout = Hauler(tank);
            var ship = new PartFlight(layout, PartFlightTests.Rules);
            if (!gyro) ship.Lose(Wheel(layout));
            double Any() => (draws.Below(2001) - 1000) / 200d;
            ship.Velocity = new(Any(), Any(), Any());
            for (int i = 0; i < 1200; i++)
            {
                double before = ship.Velocity.Length;
                ship.Step(Brake);
                if (gyro || before > .01) Assert.InRange(ship.Velocity.Length, 0, before + 1e-9);
            }
        }
    }

    [Fact]
    public void ATurnKeyDoesNotLightACentredEngineWithTheComputerOff()
    {
        foreach (int tank in new[] { 3, 12 })
        {
            var layout = Hauler(tank, bigEngine: true);
            int engine = Array.FindIndex(layout.Jets, jet => jet.Thrust == 480);
            var ship = new PartFlight(layout, PartFlightTests.Rules);
            foreach (sbyte key in new sbyte[] { 127, -127 })
                foreach (var turn in new FlightInput[] { new() { Pitch = key }, new() { Yaw = key }, new() { Roll = key } })
                {
                    ship.Step(turn, computerOff: true);
                    Assert.Equal(0, ship.Throttles[engine]);
                    Assert.True(ship.Throttles.ContainsAnyExcept(0d));
                }
            ship.Step(new() { Forward = 127 }, computerOff: true);
            Assert.Equal(1, ship.Throttles[engine]);
            // The groups belong to the intact ship: with a side's thrusters gone the engine still stays out.
            ship.Lose(layout.Jets[0].Owner);
            ship.Step(new() { Pitch = 127 }, computerOff: true);
            Assert.Equal(0, ship.Throttles[engine]);
        }
    }

    private static (Double3 Force, Double3 Torque) Solved(PartDrives layout, PartFlight ship, PartAllocator allocator,
        double gyro, Double3 force, Double3 torque)
    {
        allocator.Prepare(layout, ship.Mass.Center, ship.Alive, [0, 0, 0, 100], gyro, 1);
        allocator.Solve(force, torque);
        Span<double> burn = stackalloc double[4];
        allocator.Deliver(layout, 1, burn, out var given, out var moment);
        return (given, moment);
    }

    [Fact]
    public void ASmallOrderGetsTheSameAnswerAsALargeOne()
    {
        var layout = Lopsided(3, 18);
        var ship = new PartFlight(layout, PartFlightTests.Rules);
        var allocator = new PartAllocator(layout.Jets.Length);
        var (force, torque) = (new Double3(.5, -.3, .4), new Double3(.6, -.2, .9));
        var (large, turn) = Solved(layout, ship, allocator, 0, force, torque);
        Assert.InRange((large - force).Length, 0, 1e-6);
        Assert.InRange((turn - torque).Length, 0, 1e-6);
        foreach (double scale in new[] { 1e-3, 1e-5, 1e-7 })
        {
            var (given, moment) = Solved(layout, ship, allocator, 0, force * scale, torque * scale);
            Assert.InRange((given * (1 / scale) - force).Length, 0, 1e-3);
            Assert.InRange((moment * (1 / scale) - torque).Length, 0, 1e-3);
        }
    }

    [Fact]
    public void ATurnKeyTurnsADriftingShipThatCannotBrake()
    {
        // Only the two engines are left. Turning with one of them adds to the drift, and the key still comes first.
        var layout = Hauler(8);
        PartFlight Drifting()
        {
            var ship = new PartFlight(layout, PartFlightTests.Rules) { Velocity = new(0, 0, -50) };
            foreach (var jet in layout.Jets)
                if (jet.Thrust != 120) ship.Lose(jet.Owner);
            ship.Lose(Wheel(layout));
            return ship;
        }
        var (damped, free) = (Drifting(), Drifting());
        damped.Step(new() { Yaw = -127, Dampeners = true });
        free.Step(new() { Yaw = -127 });
        Assert.True(free.Spin.Y > 0);
        Assert.InRange(damped.Spin.Y / free.Spin.Y, .9, 1.1);
    }

    [Fact]
    public void BrakingTakesNoMemory()
    {
        var layout = Lopsided(4, 25);
        var ship = new PartFlight(layout, PartFlightTests.Rules) { Velocity = new(3, -4, 2) };
        var probe = new AllocationProbe();
        for (int i = 0; i < 300; i++)
            while (probe.Measuring()) ship.Step(Brake);
        while (probe.Measuring()) ship.Lose(layout.Jets[0].Owner);
        Assert.Equal(0, probe.Bytes);
    }
}
