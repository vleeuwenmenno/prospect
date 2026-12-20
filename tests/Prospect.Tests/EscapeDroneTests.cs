using System.Numerics;
using Brutal.Numerics;
using Prospect.Game.Server;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// The shipped drones as ships of one craft part (docs/roadmap/ships-rework.md, "P11 as built"): the escape drone
/// has the figures of the drone it replaced, flies on power alone through
/// the part step, and is saved and loaded to the bit; the work drone pushes the same every way and turns nowhere while
/// it does.
/// </summary>
public sealed class EscapeDroneTests(ITestOutputHelper output)
{
    private static readonly GameContent Shipped = GameContent.Load();
    private static HullDesign Escape => Shipped.Designs[Shipped.DroneDesign];
    private static HullDesign Work => Shipped.Designs[Shipped.WorkDroneDesign];

    private static readonly BlockFacing[] Directions = [BlockFacing.Front, BlockFacing.Back, BlockFacing.Left, BlockFacing.Right, BlockFacing.Up, BlockFacing.Down];

    /// <summary>A drone in a field of its own, as the server and a predicting client hold one.</summary>
    private sealed class Alone : IDisposable
    {
        internal readonly HullStore Hulls = new(2);
        internal readonly HullField Field;

        internal Alone(HullDesign design)
        {
            Field = new HullField(Hulls, [design]);
            Hulls.Create(1, 0, design, new Double3(1000, -2000, 3000));
        }

        internal ref HullState State => ref Hulls.State(0);

        internal ref FlightParams Flight => ref Hulls.Flight(0);

        internal void Step(in FlightInput input, int ticks = 1)
        {
            for (var i = 0; i < ticks; i++)
            {
                Field.BeginRound();
                Field.Step(0, input);
            }
        }

        public void Dispose() => Hulls.Dispose();
    }

    [Fact]
    public void TheEscapeDroneHasTheFiguresOfTheDroneItReplaced()
    {
        var parts = Escape;
        using var alone = new Alone(parts);
        var flight = alone.Flight;
        output.WriteLine($"ESCAPE: {flight.Mass:0.000} t, push {flight.Acceleration} m/s2, reverse {flight.ReverseAcceleration:0.00}, turn {flight.TurnRate * 180 / MathF.PI} deg/s, hull {flight.HullPoints:0}");

        // One part, no tank, small craft, electric: what the drone of blocks it replaced weighed, pushed and carried.
        Assert.Equal(HullClass.Fighter, parts.Class);
        Assert.Single(parts.Parts.Parts.ToArray());
        Assert.True(parts.Tanks.IsEmpty);
        Assert.Equal(default, flight.FuelCapacity);
        Assert.Equal(5.17f, flight.Mass, 0.001f);
        Assert.Equal(60f / 5.17f, flight.Acceleration.Z, 0.01f);
        Assert.Equal(15f / 5.17f, flight.Acceleration.X, 0.01f);
        Assert.Equal(15f / 5.17f, flight.Acceleration.Y, 0.01f);
        Assert.Equal(30f / 5.17f, flight.ReverseAcceleration, 0.01f);
        Assert.Equal(120f, flight.ShieldCapacity, 0.001f);
        Assert.Equal(2.4f, flight.PowerGenerated, 0.001f);
        Assert.True(parts.ShieldAdmitted);

        // Hull points are the catalogue's per tonne, as for every part.
        Assert.Equal(5.17f * Shipped.Parts.HullPerTonne, flight.HullPoints, 0.5f);

        // It senses what any hull with no sensor does, and charts nothing.
        Assert.Equal(Shipped.Exploration.ProximityRadius, parts.SensorRadius(parts.FullSet, Shipped.Exploration));
        Assert.False(parts.ComputerSwitch);
    }

    [Fact]
    public void TheEscapeDroneIsElectricHoldsForwardOnItsGeneratorAndRunsItsBatteryDownWithMore()
    {
        using var alone = new Alone(Escape);
        // A minute of full forward thrust: the generator carries it, and the battery stays full.
        alone.Step(new FlightInput { Forward = 127, Dampeners = true }, 60 * 60);
        Assert.Equal(alone.Flight.EnergyStorage, alone.State.Energy, 3);
        Assert.True(alone.State.Velocity.Length() > 100f, $"{alone.State.Velocity.Length():0.0} m/s");
        Assert.Equal(default, alone.State.Fuel);

        float Empties(FlightInput input)
        {
            using var drone = new Alone(Escape);
            for (var tick = 1; tick <= 60 * 600; tick++)
            {
                drone.Step(input);
                if (drone.State.Energy <= 0f)
                    return tick / 60f;
            }
            return float.PositiveInfinity;
        }

        // Forward, sideways and up at once run it down, and boost empties it in seconds.
        var three = Empties(new FlightInput { Forward = 127, Strafe = 127, Vertical = 127, Dampeners = true });
        var boost = Empties(new FlightInput { Forward = 127, Boost = true, Dampeners = true });
        output.WriteLine($"ESCAPE three axes empty the battery in {three:0.0} s, boost in {boost:0.0} s");
        Assert.True(three is > 10f and < 120f, $"three axes: {three} s");
        Assert.True(boost < 6f, $"boost: {boost} s");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADronePushedAnyWayGoesThatWayWithoutTurning(bool work)
    {
        // Its jets lie about its mass centre (the work drone's pods are aft of its body, and an aft box of its mass
        // puts the centre among them), so the part allocator need not cut a push to hold its attitude.
        var design = work ? Work : Escape;
        var old = design.Flight;
        foreach (var push in Directions)
        {
            using var drone = new Alone(design);
            var start = drone.State.Orientation;
            var vector = Facings.Vector(push);
            var input = new FlightInput
            {
                Forward = (sbyte)(vector.Z < 0 ? 127 : vector.Z > 0 ? -127 : 0),
                Strafe = (sbyte)(127 * vector.X),
                Vertical = (sbyte)(127 * vector.Y),
            };
            drone.Step(input, 60);
            var velocity = Vector3.Transform(drone.State.Velocity, Quaternion.Conjugate(drone.State.Orientation));
            var along = Vector3.Dot(velocity, vector);
            var expected = push == BlockFacing.Back ? old.ReverseAcceleration : Math.Abs(Vector3.Dot(old.Acceleration, vector));
            output.WriteLine($"{(work ? "WORK" : "ESCAPE")} {push}: {along:0.000} m/s after 1 s (design {expected:0.000}), across {(velocity - along * vector).Length():0.0000}, turned {Quaternion.Dot(start, drone.State.Orientation):0.000000}");
            Assert.InRange(along, 0.9f * expected, 1.02f * expected);
            Assert.True((velocity - along * vector).Length() < 0.02f * along, $"{push}: pushed across");
            Assert.True(MathF.Abs(Quaternion.Dot(start, drone.State.Orientation)) > 0.99999f, $"{push}: turned");
        }
    }

    [Fact]
    public void TheWorkDroneIsAnUnshieldedElectricSmallCraftWithNoDrive()
    {
        using var alone = new Alone(Work);
        var flight = alone.Flight;
        Assert.Equal(HullClass.Fighter, Work.Class);
        Assert.True(Work.Tanks.IsEmpty);
        Assert.Equal(FtlKind.None, flight.Ftl);
        Assert.Equal(0f, flight.ShieldCapacity);
        foreach (var push in Directions)
            Assert.True(flight.Push(push) > 0, push.ToString());
        Assert.True(flight.PowerGenerated > 0);
        Assert.False(Work.ComputerSwitch);
    }

    [Fact]
    public void APilotInTheDroneOfPartsIsSavedAndLoadedAndFliesOnBitForBitAsTheOneNeverSaved()
    {
        // The pilot steps out of the starter into the escape drone, which is a ship of parts like the one it left;
        // a world saved then and loaded on a second server flies the drone on to the bit, as the first server does.
        var folder = SaveRig.NewWorld(Shipped);
        using var first = new SaveRig(folder, Shipped);
        first.Join();
        first.Tick(20);
        first.Link.Control(0);
        first.Tick(5);
        var slot = (int)(first.Link.Welcome.HullId & 0xFFFF);
        var drone = -1;
        for (var i = 0; i < first.Hulls.Slots; i++)
            if (first.Hulls.IsAliveAt(i) && first.Hulls.Info(i).Design == Shipped.DroneDesign) drone = i;
        Assert.True(drone >= 0, "the pilot stepped out into the drone");
        Assert.True(first.Hulls.Info(drone).EscapeDrone);
        Assert.NotNull(first.Field.Designs[first.Hulls.Info(drone).Design].Parts);

        // Moving and turning when the save is taken, its battery part used, its shield struck.
        ref var state = ref first.Hulls.State(drone);
        state.Velocity = new Vector3(6f, -2f, -14f);
        state.AngularVelocity = new Vector3(0.3f, -0.5f, 0.2f);
        state.Orientation = PartHull.Settle(Quaternion.Normalize(new Quaternion(0.1f, 0.3f, -0.2f, 0.9f)));
        state.Energy *= 0.6f;
        state.Shield *= 0.5f;
        state.ShieldOffline = true;

        var flown = new Dictionary<long, PartShipSaveTests.Print>();
        void Fly(int ticks)
        {
            for (var n = 0; n < ticks; n++)
            {
                first.Tick();
                flown[first.WorldTick] = PartShipSaveTests.Print.Of(first, drone);
            }
        }

        Fly(30);
        flown[first.WorldTick] = PartShipSaveTests.Print.Of(first, drone);
        first.Autosave(wait: false);
        flown[first.WorldTick] = PartShipSaveTests.Print.Of(first, drone);
        first.WaitIdle();
        var saved = folder.Bytes!.ToArray();
        Fly(900);

        using var second = new SaveRig(new MemoryWorld { Bytes = saved, Generation = 1 }, Shipped);
        var loaded = -1;
        for (var i = 0; i < second.Hulls.Slots; i++)
            if (second.Hulls.IsAliveAt(i) && second.Hulls.Info(i).Design == Shipped.DroneDesign) loaded = i;
        Assert.True(loaded >= 0, "the saved world has the drone");
        Assert.True(flown.ContainsKey(second.WorldTick), $"the save is of tick {second.WorldTick}");
        Assert.True(flown[second.WorldTick] == PartShipSaveTests.Print.Of(second, loaded), $"as loaded:\n{flown[second.WorldTick]}\n{PartShipSaveTests.Print.Of(second, loaded)}");
        // The world stands still until its player is back, as the first server's never left.
        second.Join();
        var compared = 0;
        while (flown.ContainsKey(second.WorldTick + 1) && compared < 5000)
        {
            second.Tick();
            Assert.True(flown[second.WorldTick] == PartShipSaveTests.Print.Of(second, loaded), $"tick {second.WorldTick}:\n{flown[second.WorldTick]}\n{PartShipSaveTests.Print.Of(second, loaded)}");
            compared++;
        }

        Assert.True(compared >= 800, $"{compared} ticks were compared");
        Assert.True(first.Hulls.State(drone).Velocity.Length() < 0.05f, "its computer brought it to rest");
        output.WriteLine($"{compared} ticks of the drone of parts after the load agree to the bit");
        Assert.True(first.Hulls.IsAliveAt(slot), "the starter stays, flown by nobody");
    }
}
