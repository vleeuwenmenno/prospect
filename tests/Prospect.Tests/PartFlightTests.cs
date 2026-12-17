using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Prospect.Engine.IO;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>Tests shared part flight without a block carrier or a session.</summary>
public sealed class PartFlightTests
{
    private static readonly FlightRules Rules = BlockCatalog.Load(AppPaths.Content("blocks", "blocks.json")).Rules;
    private static readonly string Industrial = File.ReadAllText(AppPaths.Content("parts", "industrial.json"));
    private static readonly FlightInput Forward = new() { Forward = 127 };

    // Give the industrial parts a symmetric test stand with room for an arbitrary row of engines.
    private static PartDrives Stand(int count = 2, double gyro = 200, int offset = 0, bool varied = false,
        bool generator = true, bool electric = false, bool reverse = false)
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
            Add("engine", x, varied ? new(i * 13 % 360, i * 47 % 360) : reverse ? new(Y: 180) : default);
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
    [InlineData("battery", "storage")]
    [InlineData("reactor", "generation")]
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
    public void OutletsFollowTheModelAndItsPose()
    {
        var catalog = PartCatalog.Load(Industrial);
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

        BlockSet.Remove(ship.Alive, layout.Jets[0].Owner);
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
        Array.Clear(ship.Kilograms);
        ship.Step(Forward);
        Assert.Equal(default, ship.Force);
        ship.Kilograms[1] = 1;
        BlockSet.Remove(ship.Alive, layout.Tanks[1].Block);
        ship.Step(Forward);
        Assert.Equal(0, ship.Kilograms[1]);
        Assert.Equal(default, ship.Force);
        Array.Clear(ship.Alive);
        ship.Step(Forward);
        Assert.Equal(default, ship.Mass);
        Assert.Equal(default, ship.Velocity);
        var wheel = new PartFlight(Stand(0), Rules);
        wheel.Step(new() { Pitch = 127 });
        Assert.True(wheel.Spin.X > 0);
        Assert.Equal(default, wheel.Velocity);
        var ion = new PartFlight(Stand(electric: true), Rules);
        Array.Clear(ion.Kilograms);
        ion.Step(Forward);
        Assert.Equal(-240, ion.Force.Z, 10);
        Assert.Equal(0, ion.Fuel.Burn.Bipropellant);
    }

    [Fact]
    public void FlatPowerScalesEverything()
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
            Assert.InRange(Math.Abs(ship.Throttles[0] - first), 0, 1e-12);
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
        BlockSet.Remove(ship.Alive, layout.Jets[3].Owner);
        ship.Step(yaw, computerOff: true);
        Assert.Equal(new double[] { 0, 0, 1, 0 }, ship.Throttles.ToArray());
        Assert.True(ship.Torque.Y > 0);
    }

    [Fact]
    public void BoostAndTheLastDropPayForTheWholeTick()
    {
        var ship = new PartFlight(Stand(), Rules);
        ship.Kilograms[0] = .001;
        ship.Kilograms[1] = .003;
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
    [InlineData(2, "48A24D4E68F51638511DAFD80560AE0A8A47DB6AE4CADF191D30670AB8B71A27")]
    [InlineData(8, "66A5A7AB8ED532281D55745DC87D921E57369EBB0CA9D4AF5AFF8AEED4A8E879")]
    public void TenThousandTicks(int count, string expected)
    {
        var layout = Stand(count, varied: count > 2);
        var ship = new PartFlight(layout, Rules);
        var draws = new CollisionDraws((ulong)count);
        sbyte Axis() => (sbyte)(draws.Below(255) - 127);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        void Write(Double3 v)
        {
            writer.Write(v.X);
            writer.Write(v.Y);
            writer.Write(v.Z);
        }

        var input = default(FlightInput);
        for (int tick = 0; tick < 10000; tick++)
        {
            if (tick == 3701) BlockSet.Remove(ship.Alive, layout.Jets[0].Owner);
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
            Assert.True(double.IsFinite(ship.Position.Length + ship.Spin.Length));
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
            foreach (double throttle in ship.Throttles)
            {
                Assert.InRange(throttle, 0, 1);
                writer.Write(throttle);
            }
        }
        var hash = Convert.ToHexString(SHA256.HashData(stream.GetBuffer().AsSpan(0, (int)stream.Length)));
        Assert.True(expected == hash, hash);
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
            var seed = new Double3(0, -.2, -.7);
            var force = new Double3(0, -25 * count, -50 * count);
            var torque = new Double3(0, 60 * count, -45 * count);
            allocator.Prepare(layout, ship.Mass.Center, ship.Alive, [0, 0, 0, 100], 200, 1);
            var solve = new double[9];
            var samples = new double[9];
            for (int run = -1; run < samples.Length; run++)
            {
                var start = Stopwatch.GetTimestamp();
                for (int i = 0; i < 1000; i++) allocator.Solve(layout, seed, force, torque);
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
