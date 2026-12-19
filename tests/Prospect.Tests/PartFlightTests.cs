using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Prospect.Engine.IO;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>Tests shared part flight without a block carrier or a session. The rules and parts are frozen copies in
/// the fixtures, so retuning the game moves no recorded flight.</summary>
public sealed class PartFlightTests
{
    internal static readonly FlightRules Rules = BlockCatalog.Load(Fixture("part-flight-blocks.json")).Rules;
    internal static readonly string Industrial = File.ReadAllText(Fixture("part-flight-catalog.json"));
    private static readonly FlightInput Forward = new() { Forward = 127 };

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "fixtures", name);

    // Sets what the tanks hold, as a restore does.
    private static void Fill(PartFlight ship, params double[] kilograms) =>
        ship.Restore(ship.Motion, ship.Alive.ToArray(), kilograms);

    // Give the industrial parts a symmetric test stand with room for an arbitrary row of engines.
    private static PartDrives Stand(int count = 2, double gyro = 200, int offset = 0, bool varied = false,
        bool generator = true, bool electric = false, bool reverse = false, bool opposed = false)
    {
        var json = JsonNode.Parse(Industrial)!;
        json["limits"]!["maxParts"] = 256;
        json["limits"]!["maxBoxes"] = 512;
        json["limits"]!["maxBytes"] = 16384;
        JsonNode Part(string id) => json["parts"]!.AsArray().First(p => p!["id"]!.GetValue<string>() == id)!;
        var cab = Part("cockpit");
        cab["boxes"] = JsonNode.Parse("""
            [{"min":{"x":-1000,"y":-1000,"z":-1000},"max":{"x":1000,"y":1000,"z":0},"massShare":10000}]
            """u8);
        cab["nodes"] = JsonNode.Parse("""
            [{"id":"rail","kind":"surface","size":"S","at":{},"halfU":80000,"halfV":1000}]
            """u8);
        foreach (var id in new[] { "engine", "tank" }) Part(id)["nodes"]![0]!["onSurface"] = true;
        if (electric)
        {
            Part("engine").AsObject().Remove("fuel");
            Part("engine")["figures"]!.AsObject().Remove("burn");
        }
        if (gyro > 0) Part("gyro")["figures"]!["torque"]!["fixed"] = gyro;
        var parts = new List<PartInstance> { new("cockpit", "S") };
        void Add(string type, int x, PartAngles angle = default) => parts.Add(new(type, "S", type == "tank" ? 2 : 0,
            0, new("rail", type is "engine" or "tank" ? "nose" : "base", angle, x)));
        if (gyro > 0) Add("gyro", 0);
        Add("battery", -1);
        if (generator) Add("reactor", 1);
        // The tank offset is measured from the rail centre.
        Add("tank", -100 + offset);
        Add("tank", 100 + offset);
        for (int i = 0; i < count; i++)
        {
            int x = count == 1 ? 1000 : (2 * i - count + 1) * (count > 2 ? 500 : 1000) + (count % 2 == 1 ? 10 : 0);
            Add("engine", x, varied ? new(i * 13 % 360, i * 47 % 360) : reverse || opposed && i % 2 == 1 ? new(Y: 180) : default);
        }
        Part("reactor")["figures"]!["mass"]!["fixed"] = 1.2;
        Assert.True(PartRules.TryCreate(PartCatalog.Load(json.ToJsonString()), parts.ToArray(), out var tree, out var error), error);
        return new(tree!);
    }

    [Theory]
    [InlineData("engine", "thrust")]
    [InlineData("engine", "burn")]
    [InlineData("thruster", "power")]
    [InlineData("gyro", "torque")]
    [InlineData("gyro", "power")]
    [InlineData("shield", "shield")]
    [InlineData("shield", "shieldRecharge")]
    [InlineData("shield", "power")]
    [InlineData("battery", "storage")]
    [InlineData("reactor", "generation")]
    [InlineData("tank", "capacity")]
    public void RequiredPositiveFigures(string role, string field)
    {
        var json = JsonNode.Parse(Industrial)!;
        var figures = json["parts"]!.AsArray().First(p => p!["role"]!.GetValue<string>() == role)!["figures"]!;
        figures[field]!["fixed"] = 1e80;
        Assert.Throws<InvalidDataException>(() => PartCatalog.Load(json.ToJsonString()));
        figures.AsObject().Remove(field);
        Assert.Throws<InvalidDataException>(() => PartCatalog.Load(json.ToJsonString()));
    }

    [Fact]
    public void InvalidOutletsFuelAndOverflowAreRefused()
    {
        foreach (var change in new[] { Industrial.Replace("bipropellant", "unknown"),
            Industrial.Replace("\"nozzles\": [", "\"nozzles\": [{\"at\":{},\"angles\":{\"x\":360}},"),
            Industrial.Replace("\"nozzles\": [", "\"nozzles\": [{},"),
            Industrial.Replace("      \"fuel\": \"bipropellant\",", "") })
            Assert.Throws<InvalidDataException>(() => PartCatalog.Load(change));
        Assert.Throws<ArgumentException>(() => Stand(129));
    }

    [Fact]
    public void ATankLeavesRoomForAWholeTreeOfThem()
    {
        PartCatalog With(double capacity)
        {
            var json = JsonNode.Parse(Industrial)!;
            foreach (var part in json["parts"]!.AsArray())
                if (part!["role"]!.GetValue<string>() == "tank")
                    part["figures"]!["capacity"] = new JsonObject { ["fixed"] = capacity };
            return PartCatalog.Load(json.ToJsonString());
        }
        // One of these fits the single-precision totals the interface and the fuel flow use. Two do not.
        Assert.Throws<InvalidDataException>(() => With(3e35));
        double most = float.MaxValue / 65536d / 1000d;
        Assert.Throws<InvalidDataException>(() => With(most * 1.01));
        var catalog = With(most * .99);
        PartInstance[] parts = [new("cockpit", "S"), new("tank", "S", 2, 0, new("tail", "nose")),
            new("tank", "S", 2, 1, new("tail", "nose")), new("tank", "S", 2, 2, new("tail", "nose"))];
        Assert.True(PartRules.TryCreate(catalog, parts, out var tree, out var error), error);
        var ship = new PartFlight(new(tree!), Rules);
        ship.Step(Forward);
        Assert.True(float.IsFinite(ship.Fuel.Capacity.Bipropellant));
        Assert.True(float.IsFinite(ship.Fuel.Amount.Bipropellant));
        Assert.True(double.IsFinite(ship.Mass.Mass + ship.Mass.Center.Length + ship.Mass.Inertia.XX));
    }

    [Fact]
    public void AnOutletBelongsInOrOnItsPart()
    {
        PartCatalog With(string outlet, bool grows = false)
        {
            var json = JsonNode.Parse(Industrial)!;
            var engine = json["parts"]!.AsArray().First(p => p!["id"]!.GetValue<string>() == "engine")!;
            engine["nozzles"] = JsonNode.Parse($$"""[{"at": {{outlet}}}]""");
            if (grows)
            {
                engine["length"] = JsonNode.Parse("""{"stepMm": 1000, "minSteps": 1, "maxSteps": 4}"""u8);
                engine["boxes"] = JsonNode.Parse("""
                    [{"min": {"x": -1000, "y": -1000, "z": 0}, "max": {"x": 1000, "y": 1000, "z": 0, "end": true}, "massShare": 10000}]
                    """u8);
            }
            return PartCatalog.Load(json.ToJsonString());
        }
        // The corner of the engine's outer box, then one millimetre past each face.
        _ = With("""{"x": 950, "y": -950, "z": 3000}""");
        foreach (var outside in new[] { """{"x": 951, "z": 3000}""", """{"y": -951, "z": 3000}""", """{"z": 3001}""",
            """{"z": -1}""", """{"z": 2000000000}""" })
            Assert.Throws<InvalidDataException>(() => With(outside));
        // On a part that grows, the shortest and the longest must both hold it.
        _ = With("""{"z": 0, "end": true}""", grows: true);
        _ = With("""{"z": 1000}""", grows: true);
        Assert.Throws<InvalidDataException>(() => With("""{"z": 1001}""", grows: true));
        Assert.Throws<InvalidDataException>(() => With("""{"z": 1, "end": true}""", grows: true));
    }

    [Fact]
    public void EveryCatalogueAndShipOfOursLoads()
    {
        foreach (var path in new[] { AppPaths.Content("parts", "industrial.json"), Fixture("part-catalog.json"),
            Fixture("part-flight-catalog.json") })
            Assert.NotEmpty(PartCatalog.Load(File.ReadAllText(path)).Parts.ToArray());
        var catalog = PartCatalog.Load(File.ReadAllText(AppPaths.Content("parts", "industrial.json")));
        foreach (var name in new[] { "prospector.json", "modules.json" })
        {
            Assert.True(PartBytes.TryJson(catalog, File.ReadAllBytes(AppPaths.Content("parts", name)), out var ship,
                out var error), error);
            _ = new PartFlight(new(ship!), Rules);
        }
    }

    [Fact]
    public void OutletsFollowTheModelAndItsPose()
    {
        var catalog = PartCatalog.Load(File.ReadAllText(AppPaths.Content("parts", "industrial.json")));
        Assert.True(PartBytes.TryJson(catalog, File.ReadAllBytes(AppPaths.Content("parts", "prospector.json")),
            out var ship, out var error), error);
        var layout = new PartDrives(ship!);
        Assert.Equal(22, layout.Jets.Length);
        foreach (var group in layout.Jets.GroupBy(j => j.Owner))
        {
            var pose = ship!.Poses[group.Key];
            var jets = group.ToArray();
            Assert.Equal(pose.Z * -1, jets[^1].Push);
            if (jets.Length == 1) continue;
            Assert.Equal(5, jets.Length);
            Assert.Equal(pose.X * -1, jets[0].Push);
            Assert.Equal(pose.Y, jets[3].Push);
            var box = ship.Resolved[group.Key].Box(0);
            Assert.Equal(pose.Point(new(box.Max.X * .001, 0, box.Max.Z * .00056)).RelativeTo(default),
                jets[0].Position.RelativeTo(default));
        }
    }

    [Fact]
    public void ForceIsPaidAndLossChangesTheNextStep()
    {
        var layout = Stand();
        var ship = new PartFlight(layout, Rules);
        double mass = ship.Mass.Mass;
        ship.Step(Forward);
        Assert.True(ship.Mass.Mass < mass);
        Assert.Equal(new Double3(0, 0, -240), ship.Force);
        Assert.Equal(default, ship.Spin);
        Assert.Equal(-240d * HullSim.Dt, ship.Velocity.Z * mass, 12);
        Assert.Equal(4, ship.Power.Thrust);
        Assert.Equal(6, ship.Fuel.Burn.Bipropellant);
        Assert.Equal(5200 - (double)(3 * HullSim.Dt), ship.Kilograms[0], 10);
        Assert.Equal(ship.Kilograms[0], ship.Kilograms[1]);

        ship.Lose(layout.Jets[0].Owner);
        ship.Step(Forward);
        Assert.Equal(0, ship.Throttles[0]);
        Assert.Equal(-120, ship.Force.Z, 10);
        Assert.InRange(ship.Spin.Length, 0, 1e-12);
        Assert.True(ship.Gyro.Y < 0);
        ship.Step(Forward, computerOff: true);
        Assert.True(ship.Spin.Y > 0);
        Assert.Equal(default, ship.Gyro);
        ship.Step(new() { Dampeners = true }, computerOff: true);
        Assert.Equal(default, ship.Force);
        Assert.True(ship.Spin.Length > 0);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(20)]
    public void InadequateGyrosStillAllowSomePush(double gyro)
    {
        var ship = new PartFlight(Stand(1, gyro), Rules);
        ship.Step(Forward);
        Assert.InRange(ship.Throttles[0], .01, .4);
        Assert.Equal(-gyro, ship.Gyro.Y);
        Assert.True(ship.Spin.Y > 0);
        Assert.Equal(-120 * ship.Throttles[0], ship.Force.Z, 12);
    }

    [Fact]
    public void DryLostEmptyAndUnreachable()
    {
        var layout = Stand();
        var ship = new PartFlight(layout, Rules);
        ship.Step(new() { Strafe = 127 });
        Assert.Equal(default, ship.Velocity);
        Fill(ship, 0, 0);
        ship.Step(Forward);
        Assert.Equal(default, ship.Force);
        Fill(ship, 0, 1);
        ship.Lose(layout.Tanks[1].Block);
        ship.Step(Forward);
        Assert.Equal(0, ship.Kilograms[1]);
        Assert.Equal(default, ship.Force);
        ship.Lose([.. Enumerable.Range(0, layout.Tree.Parts.Length)]);
        ship.Step(Forward);
        Assert.Equal(default, ship.Mass);
        Assert.Equal(default, ship.Velocity);
        var wheel = new PartFlight(Stand(0), Rules);
        wheel.Step(new() { Pitch = 127 });
        Assert.True(wheel.Spin.X > 0);
        Assert.Equal(default, wheel.Velocity);
        var ion = new PartFlight(Stand(electric: true), Rules);
        Fill(ion, 0, 0);
        ion.Step(Forward);
        Assert.Equal(-240, ion.Force.Z, 10);
        Assert.Equal(0, ion.Fuel.Burn.Bipropellant);
    }

    [Fact]
    public void FlatPowerStopsTheJets()
    {
        var ship = new PartFlight(Stand(generator: false), Rules) { Energy = 0 };
        ship.Step(new() { Forward = 127, Pitch = 127 });
        Assert.Equal(default, ship.Force);
        Assert.Equal(default, ship.Torque);
        Assert.Equal(0, ship.Fuel.Burn.Bipropellant);
        Assert.Equal(0, ship.Power.Thrust);
        var cut = new PartFlight(Stand(8, gyro: 0), Rules) { Energy = 0 };
        cut.Step(Forward, computerOff: true);
        Assert.Equal(10, cut.Power.Thrust);
        Assert.Equal(15, cut.Fuel.Burn.Bipropellant);
        Assert.Equal(-600, cut.Force.Z);
    }

    [Fact]
    public void AFlatBatteryLeavesTheWheelsTheirShare()
    {
        // Eight engines ask 16 MW and the wheel 1 of the 10 there are. Only the engines are cut.
        foreach (bool computerOff in new[] { false, true })
        {
            var flat = new PartFlight(Stand(8), Rules) { Energy = 0 };
            var full = new PartFlight(Stand(8), Rules);
            var both = new FlightInput { Forward = 127, Pitch = 127 };
            flat.Step(both, computerOff);
            full.Step(both, computerOff);
            Assert.Equal(200, full.Gyro.X);
            Assert.Equal(200, flat.Gyro.X);
            Assert.InRange((full.Gyro - flat.Gyro).Length, 0, 1e-9);
            Assert.InRange((full.Spin - flat.Spin).Length, 0, 1e-12);
            Assert.InRange(full.Force.Z, -960.001, -959.999);
            Assert.InRange(flat.Force.Z / full.Force.Z, 9d / 16 - 1e-9, 9d / 16 + 1e-9);
            Assert.Equal(1, flat.Power.Idle);
            Assert.Equal(9, flat.Power.Thrust);
        }
    }

    [Fact]
    public void AWheelAnswersWhatTheCutJetsReallyGive()
    {
        // With one side's engines gone the wheel holds the rest straight. Cutting their power must not leave it
        // holding against a push that never came.
        var layout = Stand(8, gyro: 5000);
        var ship = new PartFlight(layout, Rules) { Energy = 0 };
        ship.Lose(layout.Jets[0].Owner, layout.Jets[1].Owner);
        ship.Step(Forward);
        Assert.Equal(9, ship.Power.Thrust);
        Assert.InRange(ship.Force.Z, -540.001, -539.999);
        Assert.True(ship.Gyro.Y < -300);
        Assert.InRange(ship.Torque.Length, 0, 1e-9);
    }

    [Fact]
    public void ABrownoutCutsTheWheelsOnceWhateverTheJetsAsk()
    {
        // Three large gyros want 12 MW of a small reactor's 10 and there is no battery: five sixths of their torque,
        // and nothing for the thrusters the same keys light.
        PartInstance[] parts = [new("cockpit", "M"), new("serviceBay", "M", 0, 0, new("tail", "nose")),
            new("gyro", "M", 0, 1, new("M1")), new("serviceBay", "M", 0, 1, new("tail", "nose")),
            new("gyro", "M", 0, 3, new("M1")), new("serviceBay", "M", 0, 3, new("tail", "nose")),
            new("gyro", "M", 0, 5, new("M1")), new("serviceBay", "M", 0, 5, new("tail", "nose")),
            new("reactor", "S", 0, 7, new("S1")), new("thruster", "M", 0, 7, new("port", "base")),
            new("thruster", "M", 0, 7, new("starboard", "base")), new("tank", "M", 2, 7, new("tail", "nose"))];
        Assert.True(PartRules.TryCreate(PartCatalog.Load(Industrial), parts, out var tree, out var error), error);
        foreach (bool computerOff in new[] { false, true })
        {
            var ship = new PartFlight(new(tree!), Rules);
            Assert.Equal(0, ship.Energy);
            ship.Step(new() { Pitch = 127 }, computerOff);
            Assert.Equal(800, ship.Gyro.X, 9);
            Assert.Equal(default, ship.Force);
            Assert.Equal(0, ship.Power.Thrust);
            Assert.Equal(0, ship.Fuel.Burn.Bipropellant);
            Assert.True(ship.Spin.X > 0);
        }
    }

    [Fact]
    public void PartialThrottlesStaySteadyUnderAnUnbalancedLoad()
    {
        // With a single off-axis jet and no wheel, the requested translation and
        // zero torque are incompatible. The compromise must not pulse on and off.
        var ship = new PartFlight(Stand(1, gyro: 0), Rules);
        ship.Step(Forward);
        double first = ship.Throttles[0];
        Assert.InRange(first, .05, .06);
        for (int i = 0; i < 3000; i++)
        {
            ship.Step(Forward);
            Assert.InRange(Math.Abs(ship.Throttles[0] - first), 0, 1e-9);
        }
    }

    [Fact]
    public void ThrustersCanTurnWithoutAWheel()
    {
        var ship = new PartFlight(Stand(2, gyro: 0), Rules);
        ship.Step(new() { Yaw = -127 });
        Assert.True(ship.Spin.Y > 0);
        Assert.Equal(0, ship.Throttles[0]);
        Assert.InRange(ship.Throttles[1], .9, 1);
        Assert.Equal(default, ship.Gyro);
    }

    [Fact]
    public void MovingCenterAndSteadyThrottles()
    {
        var ship = new PartFlight(Stand(offset: 400), Rules);
        ship.Step(Forward);
        var center = ship.Mass.Center;
        var moment = ship.Gyro.Y;
        double maxChange = 0;
        for (int i = 0; i < 3000; i++)
        {
            double a = ship.Throttles[0], b = ship.Throttles[1];
            ship.Step(Forward);
            maxChange = Math.Max(maxChange, Math.Max(Math.Abs(ship.Throttles[0] - a), Math.Abs(ship.Throttles[1] - b)));
            Assert.InRange(ship.Spin.Length, 0, 1e-11);
        }
        Assert.True(ship.Mass.Center.X < center.X);
        Assert.True(Math.Abs(ship.Gyro.Y) < Math.Abs(moment));
        Assert.Equal(0, maxChange);
    }

    [Fact]
    public void SettlingNeedsPowerAndAnOpposingJet()
    {
        var layout = Stand(generator: false);
        var ship = new PartFlight(layout, Rules) { Energy = 0 };
        var tiny = FlightModel.RestSpeed * .5;
        var brake = new FlightInput { Dampeners = true };
        ship.Velocity = new(tiny, 0, tiny);
        ship.Step(brake);
        Assert.Equal(new Double3(tiny, 0, tiny), ship.Velocity);
        ship.Energy = 10;
        ship.Step(brake);
        Assert.Equal(new Double3(tiny, 0, 0), ship.Velocity);
        Assert.Equal(0, ship.Power.Thrust);
        Assert.Equal(default, ship.Fuel.Burn);
    }

    [Fact]
    public void AnEndingSpinNeedsPowerAndNoKey()
    {
        // Two engines side by side can turn the stand about Y only, and not at all without power.
        var tiny = PartFlight.RestSpin * .5;
        PartFlight Turning(double energy) =>
            new(Stand(gyro: 0, generator: false), Rules) { Energy = energy, Spin = new(tiny, tiny, 0) };
        var flat = Turning(0);
        flat.Step(new() { Dampeners = true });
        Assert.InRange(flat.Spin.Y, .99 * tiny, 1.01 * tiny);
        var powered = Turning(10);
        powered.Step(new() { Dampeners = true });
        Assert.InRange(powered.Spin.X, .99 * tiny, 1.01 * tiny);
        Assert.InRange(Math.Abs(powered.Spin.Y), 0, 1e-12);
        Assert.Equal(0, powered.Power.Thrust);
        var turning = Turning(10);
        turning.Step(new() { Yaw = -1, Dampeners = true });
        Assert.True(turning.Spin.Y > tiny);
        var off = Turning(10);
        off.Step(new() { Dampeners = true }, computerOff: true);
        Assert.InRange(off.Spin.Y, .99 * tiny, 1.01 * tiny);
    }

    private static Double3 Solved(PartDrives layout, PartAllocator allocator, Double3 force, Double3 torque = default)
    {
        allocator.Prepare(layout, default, [ulong.MaxValue], [0, 0, 0, 100], 0, 1);
        allocator.Solve(force, torque);
        return allocator.Push();
    }

    [Fact]
    public void AVanishingOrderLightsNothing()
    {
        // Squares of such orders underflow. One NaN throttle would spread to the whole state of the hull.
        foreach (bool opposed in new[] { false, true })
        {
            var layout = Stand(4, gyro: 0, opposed: opposed);
            var allocator = new PartAllocator(layout.Jets.Length);
            for (int power = -320; power < -15; power++)
                foreach (double sign in new[] { 2.44, -2.44 })
                {
                    double order = sign * Math.Pow(10, power);
                    foreach (bool turn in new[] { false, true })
                    {
                        Solved(layout, allocator, turn ? default : new(0, 0, order), turn ? new(0, order, 0) : default);
                        Assert.False(allocator.Throttles.AsSpan().ContainsAnyExcept(0d));
                    }
                }
        }
    }

    [Fact]
    public void AnOrderNoJetCanAnswerLeavesTheOthersAlone()
    {
        // Engines that push fore and aft only, and a push to the side asked of them.
        var layout = Stand(4, gyro: 0, opposed: true);
        var allocator = new PartAllocator(layout.Jets.Length);
        foreach (double order in new[] { -180d, -40, 100, 230 })
        {
            var best = Solved(layout, allocator, new(0, 0, order));
            foreach (double beyond in new[] { 1e5, 5e7, 1e9, 1e11 })
                Assert.InRange((Solved(layout, allocator, new(beyond, 0, order)) - best).Length, 0, .01);
        }
    }

    [Fact]
    public void NoOrderClearsTheLastOne()
    {
        var layout = Stand(gyro: 0);
        var allocator = new PartAllocator(layout.Jets.Length);
        Assert.NotEqual(default, Solved(layout, allocator, new(0, 0, -240)));
        allocator.Solve(default, default);
        Assert.Equal(default, allocator.Push());
    }

    [Fact]
    public void TheLastOfTheChargeSettlesNothing()
    {
        // The wheel's idle draw takes more than is left, so neither it nor a jet works in this tick.
        var (drift, spin) = (new Double3(0, 0, 5e-5), new Double3(0, PartFlight.RestSpin * .5, 0));
        var ship = new PartFlight(Stand(generator: false), Rules) { Energy = .005, Velocity = drift, Spin = spin };
        ship.Step(new() { Dampeners = true });
        Assert.Equal(0, ship.Energy);
        Assert.InRange(ship.Velocity.Z, .99 * drift.Z, 1.01 * drift.Z);
        Assert.InRange(ship.Spin.Y, .99 * spin.Y, 1.01 * spin.Y);
    }

    [Fact]
    public void ALossMovesTheCentreAtOnce()
    {
        var layout = Stand(8, varied: true);
        var ship = new PartFlight(layout, Rules) { Velocity = new(3, -2, 5), Spin = new(.3, -.7, .2) };
        for (int i = 0; i < 100; i++) ship.Step(Forward, computerOff: true);
        var (center, velocity, spin, mass) = (ship.Mass.Center, ship.Velocity, ship.Spin, ship.Mass.Mass);
        ship.Lose(layout.Tanks[0].Block, layout.Jets[7].Owner);
        Assert.Equal(0, ship.Kilograms[0]);
        Assert.True(ship.Mass.Mass < mass);
        Assert.NotEqual(center, ship.Mass.Center);
        Assert.Equal(spin, ship.Spin);
        var moved = velocity + ship.Orientation.Turn(PartPose.Cross(spin, ship.Mass.Center - center));
        Assert.InRange((ship.Velocity - moved).Length, 0, 1e-12);
        // A step without force then leaves that velocity alone.
        var now = ship.Velocity;
        ship.Step(default, computerOff: true);
        Assert.Equal(now, ship.Velocity);
        Assert.Throws<ArgumentException>(() => ship.Restore(ship.Motion, ship.Alive, new double[1]));
    }

    [Fact]
    public void DampenersStopAndStayOffAtRest()
    {
        var ship = new PartFlight(Stand(reverse: true), Rules) { Velocity = new(0, 0, -2) };
        var brake = new FlightInput { Dampeners = true };
        ship.Step(brake, computerOff: true);
        Assert.Equal(-2, ship.Velocity.Z);
        for (int i = 0; i < 120; i++) ship.Step(brake);
        Assert.Equal(default, ship.Velocity);
        Assert.Equal(0, ship.Power.Thrust);
        Assert.Equal(0, ship.Fuel.Burn.Bipropellant);
        var atRest = new PartFlight(Stand(), Rules);
        for (int i = 0; i < 500; i++)
        {
            atRest.Step(new() { Yaw = (sbyte)(i % 2 == 0 ? 1 : -1), Dampeners = true });
            Assert.Equal(default, atRest.Velocity);
            Assert.Equal(0, atRest.Fuel.Burn.Bipropellant);
            Assert.Equal(0, atRest.Power.Thrust);
            Assert.Equal(100, atRest.Energy);
        }
        var cap = new PartFlight(Stand(), Rules);
        for (int i = 0; i < 2000; i++)
        {
            cap.Step(Forward);
            Assert.True(cap.Velocity.Length <= cap.SpeedLimit + 1e-10);
        }
    }

    [Fact]
    public void FreeRotationConservesWorldMomentum()
    {
        var ship = new PartFlight(Stand(1, offset: 500), Rules) { Spin = new(.24, -.51, .92) };
        Double3 Momentum() => ship.Orientation.Turn(PartFlight.Multiply(ship.Mass.Inertia, ship.Spin));
        var start = Momentum();
        var center = ship.Mass.Center;
        for (int i = 0; i < 10000; i++) ship.Step(default, computerOff: true);
        Assert.InRange((Momentum() - start).Length / start.Length, 0, 1e-10);
        Assert.InRange((ship.Position + ship.Orientation.Turn(center) - center).Length, 0, 1e-10);
        Assert.Equal(0, ship.Power.Thrust);
    }

    [Fact]
    public void NoTickAllocations()
    {
        var ship = new PartFlight(Stand(128, varied: true), Rules);
        var order = new FlightInput { Vertical = 31, Forward = 98, Yaw = -61, Dampeners = true };
        var probe = new AllocationProbe();
        for (int i = 0; i < 100; i++)
        {
            ship.Step(order);
            while (probe.Measuring()) ship.Step(order, computerOff: i % 2 == 0);
        }
        Assert.Equal(0, probe.Bytes);
    }

    [Fact]
    public void DirectTurnGroupsStayFixedAcrossLoss()
    {
        var layout = Stand(4, gyro: 0);
        var ship = new PartFlight(layout, Rules);
        var yaw = new FlightInput { Yaw = -127 };
        ship.Step(yaw, computerOff: true);
        Assert.Equal(new double[] { 0, 0, 1, 1 }, ship.Throttles.ToArray());
        ship.Lose(layout.Jets[3].Owner);
        ship.Step(yaw, computerOff: true);
        Assert.Equal(new double[] { 0, 0, 1, 0 }, ship.Throttles.ToArray());
        Assert.True(ship.Torque.Y > 0);
    }

    [Fact]
    public void BoostAndTheLastDropPayForTheWholeTick()
    {
        var ship = new PartFlight(Stand(), Rules);
        Fill(ship, .001, .003);
        var boost = new FlightInput { Forward = 127, Boost = true };
        ship.Step(boost, computerOff: true);
        Assert.True(ship.Boosting);
        Assert.Equal(-480, ship.Force.Z);
        Assert.Equal(27, ship.Fuel.Burn.Bipropellant);
        Assert.Equal(18, ship.Power.Thrust);
        Assert.Equal(0, ship.Fuel.Amount.Bipropellant);
        ship.Step(boost, computerOff: true);
        Assert.False(ship.Boosting);
        Assert.Equal(0, ship.Power.Thrust);
        Assert.Equal(default, ship.Force);
    }

    [Theory]
    [InlineData(2, "CB6C55B1A95B20F0389D04F2A167755E270F50A82A99AC87AF96061965595E7F")]
    [InlineData(8, "3F3FB63E3955D15857D953C850ECC242AA79FC9BF85104AC2CC769FE671F1BB4")]
    public void TenThousandTicks(int count, string expected)
    {
        var layout = Stand(count, varied: count > 2);
        var ship = new PartFlight(layout, Rules);
        // A new hull every so often, put where the first is and flown on with the same keys, as a replay is. It
        // shares none of the first one's past, so whatever it would miss shows.
        var replay = new PartFlight(layout, Rules);
        var draws = new CollisionDraws((ulong)count);
        sbyte Axis() => (sbyte)(draws.Below(255) - 127);
        using var all = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var first = new MemoryStream();
        using var second = new MemoryStream();

        var input = default(FlightInput);
        for (int tick = 0; tick < 10000; tick++)
        {
            bool lost = true;
            if (tick == 3701) ship.Lose(layout.Jets[0].Owner);
            else if (tick == 6007) ship.Lose(layout.Tanks[1].Block);
            else lost = false;
            if (lost || tick % 97 == 0)
            {
                replay = new(layout, Rules);
                replay.Restore(ship.Motion, ship.Alive, ship.Kilograms);
            }
            if (tick % 23 == 0)
                input = new()
                {
                    Strafe = Axis(),
                    Vertical = Axis(),
                    Forward = Axis(),
                    Pitch = Axis(),
                    Yaw = Axis(),
                    Roll = Axis(),
                    Boost = Axis() > 64,
                    Dampeners = Axis() > 0
                };
            ship.Step(input, computerOff: tick % 133 < 47);
            replay.Step(input, computerOff: tick % 133 < 47);
            Assert.True(double.IsFinite(ship.Position.Length + ship.Spin.Length));
            foreach (double throttle in ship.Throttles) Assert.InRange(throttle, 0, 1);
            Record(ship, first);
            Record(replay, second);
            var bits = first.GetBuffer().AsSpan(0, (int)first.Length);
            Assert.True(bits.SequenceEqual(second.GetBuffer().AsSpan(0, (int)second.Length)), $"tick {tick}");
            all.AppendData(bits);
        }
        var hash = Convert.ToHexString(all.GetHashAndReset());
        Assert.True(expected == hash, hash);
    }

    private static void Record(PartFlight ship, MemoryStream stream)
    {
        stream.SetLength(0);
        using var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        void Write(Double3 v)
        {
            writer.Write(v.X);
            writer.Write(v.Y);
            writer.Write(v.Z);
        }
        Write(ship.Position);
        Write(ship.Velocity);
        Write(ship.Spin);
        Write(ship.Orientation.X);
        Write(ship.Orientation.Y);
        Write(ship.Orientation.Z);
        Write(ship.Mass.Center);
        Write(ship.Force);
        Write(ship.Torque);
        Write(ship.Gyro);
        writer.Write(ship.Energy);
        writer.Write(ship.Heat);
        writer.Write(ship.Boosting);
        writer.Write(ship.Locked);
        writer.Write(ship.Power.Thrust);
        foreach (double level in ship.Kilograms) writer.Write(level);
        foreach (double throttle in ship.Throttles) writer.Write(throttle);
    }

    [Fact]
    public void FlightCost()
    {
        if (Environment.GetEnvironmentVariable("PROSPECT_FLIGHT_COST") is not { } path) return;
        foreach (int count in new[] { 8, 32, 128 })
        {
            var layout = Stand(count, varied: true);
            var ship = new PartFlight(layout, Rules);
            var input = new FlightInput { Forward = 92, Vertical = -28, Yaw = 55, Roll = 73 };
            var allocator = new PartAllocator(count);
            var force = new Double3(0, -25 * count, -50 * count);
            var torque = new Double3(0, 60 * count, -45 * count);
            allocator.Prepare(layout, ship.Mass.Center, ship.Alive, [0, 0, 0, 100], 200, 1);
            var solve = new double[9];
            var samples = new double[9];
            for (int run = -1; run < samples.Length; run++)
            {
                var start = Stopwatch.GetTimestamp();
                for (int i = 0; i < 1000; i++) allocator.Solve(force, torque);
                if (run >= 0) solve[run] = Stopwatch.GetElapsedTime(start).TotalMicroseconds / 1000;
                start = Stopwatch.GetTimestamp();
                for (int i = 0; i < 1000; i++) ship.Step(input);
                if (run >= 0) samples[run] = Stopwatch.GetElapsedTime(start).TotalMicroseconds / 1000;
            }
            Assert.True(ship.Power.Thrust > 0);
            Array.Sort(samples);
            Array.Sort(solve);
            File.AppendAllText(path, $"{count} jets: {solve[4]:F3} us solve, {samples[4]:F3} us per step{Environment.NewLine}");
        }
    }
}
