using System.Numerics;
using Prospect.Game.Client;
using Prospect.Game.Persistence;
using Prospect.Game.Server;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// The ship every new owner starts in (docs/roadmap/ships-rework.md, "P10 as built"): a ship of parts, small and just
/// enough to fly. It is admitted as any part design is, it pushes and turns on every axis, its reactor carries it, its
/// tanks last, and it can leave the home sector by its own drive.
/// </summary>
public sealed class StarterShipTests(ITestOutputHelper output)
{
    private static readonly GameContent Shipped = GameContent.Load();
    private static readonly GameContent Fitted = Shipped;

    [Fact]
    public void ThePlayerStartsInOneShipAndTheCatalogueHoldsOnlyItAndTheDrones()
    {
        Assert.Empty(Shipped.StartingFleet);
        Assert.Equal(3, Shipped.Designs.Length);
        Assert.Equal(HullClass.Ship, Shipped.Starter.Class);
        Assert.Equal(3, new[] { Shipped.StarterDesign, Shipped.DroneDesign, Shipped.WorkDroneDesign }.Distinct().Count());
    }
    private static HullDesign Ship => Fitted.Designs[^1];

    [Fact]
    public void ItsFiguresAreReported()
    {
        var ship = Ship;
        var flight = ship.Flight;
        var tree = ship.Parts!;
        var engines = flight.Burn[ThrustTable.Index(BlockFacing.Front, FuelKind.Bipropellant)];
        output.WriteLine($"STARTER {ship.Name}: {tree.Parts.Length} parts, {tree.BoxCount} boxes, {DesignBytes.Encode(ship).Length} bytes, {flight.Mass:0.0} t full, size {ship.Stats.Size.X:0.0} x {ship.Stats.Size.Y:0.0} x {ship.Stats.Size.Z:0.0} m, radius {flight.Radius:0.0} m");
        output.WriteLine($"STARTER push m/s2: forward {flight.Push(BlockFacing.Front):0.00} back {flight.Push(BlockFacing.Back):0.00} right {flight.Push(BlockFacing.Right):0.00} left {flight.Push(BlockFacing.Left):0.00} up {flight.Push(BlockFacing.Up):0.00} down {flight.Push(BlockFacing.Down):0.00}");
        output.WriteLine($"STARTER rated {flight.MaxSpeed:0} m/s (boost {flight.BoostMaxSpeed:0}), turn {flight.TurnRate * (180f / MathF.PI)} deg/s, turn acceleration {flight.TurnAcceleration}");
        output.WriteLine($"STARTER power: made {flight.PowerGenerated:0.00} MW, idle {flight.IdlePower:0.00}, all jets {flight.ThrustPower:0.00}, battery {flight.EnergyStorage:0} MJ, shield {flight.ShieldCapacity:0}, hull {flight.HullPoints:0}");
        output.WriteLine($"STARTER fuel {flight.FuelCapacity.Bipropellant:0} kg; forward burn {engines:0.000} kg/s ({flight.FuelCapacity.Bipropellant / engines / 60f:0.0} min)");
        output.WriteLine($"STARTER drive {flight.Ftl}: {flight.FtlPower:0.0} MW charging, {flight.FtlEnergy:0.0} MJ a jump ({flight.FtlEnergy / flight.FtlPower:0.0} s), {flight.FtlMaxDistance / 1000:0} km; sensor {PartHull.SensorReach(ship, default) / 1000:0.0} km");
    }

    /// <summary>The parts a ship that only flies needs, and nothing that gives it a role.</summary>
    private static readonly string[] Flying = ["cockpit", "fuselage", "thruster", "serviceBay", "reactor", "battery", "gyro", "ftl", "shield", "tank", "engine", PartDefinition.DriveUnitRole];

    [Fact]
    public void ItIsAShipOfSmallPartsThatOnlyFlies()
    {
        var ship = Ship;
        Assert.Equal("Starter", ship.Name);
        Assert.NotNull(ship.Parts);
        Assert.True(ship.ShieldAdmitted, "its shell was admitted, as every part design's must be");
        foreach (var part in ship.Parts!.Resolved)
        {
            Assert.Equal("XS", part.Definition.Size);
            Assert.Contains(part.Definition.Role, Flying);
            // It ships in the sleek skin (docs/roadmap/ships-rework.md, "XS and skins as built").
            Assert.True(PartCovers.Sleek(part), $"{part.Definition.Id} is not sleek");
        }

        // No shield: the drive's clip-on pod needs no bay, and the starter has none to hold an emitter.
        Assert.Equal(0f, ship.Flight.ShieldCapacity);
        Assert.InRange(ship.Parts!.Parts.Length, 8, 12);
        Assert.InRange(ship.Stats.Size.Z, 4f, 5f);
        Assert.Empty(ship.Lasers);
        Assert.Empty(ship.Bays);
        Assert.Equal(0, ship.Bins.Length);
        Assert.Empty(ship.Hoppers);
        foreach (var family in new[] { ModuleFamily.GasScanner, ModuleFamily.AsteroidScanner, ModuleFamily.AsteroidLocator })
            Assert.Equal(0, ship.Stats.Module(family).Mount);
        Assert.InRange(DesignBytes.Encode(ship).Length, 1, Shipped.Editor.PartDesignBytes);

        // It is the smallest ship a player is given: lighter than the example ship.
        Assert.True(ship.Flight.Mass < Shipped.WithPartShip().Designs[^1].Flight.Mass, "lighter than the Skiff");
    }

    [Fact]
    public void ItPushesAndTurnsOnEveryAxisItsReactorCarriesItAndItsTanksLast()
    {
        var flight = Ship.Flight;
        Assert.True(flight.Push(BlockFacing.Front) >= 5f, $"forward {flight.Push(BlockFacing.Front)}");
        foreach (var way in new[] { BlockFacing.Back, BlockFacing.Up, BlockFacing.Down })
            Assert.True(flight.Push(way) >= 1f, $"{way} {flight.Push(way)}");
        foreach (var way in new[] { BlockFacing.Left, BlockFacing.Right })
            Assert.True(flight.Push(way) >= 0.5f, $"{way} {flight.Push(way)}");
        // It brakes at half its forward push at least, so a pilot can stop what the engine started.
        Assert.True(flight.Push(BlockFacing.Back) >= 0.5f * flight.Push(BlockFacing.Front), $"back {flight.Push(BlockFacing.Back)}");
        var degrees = flight.TurnRate * (180f / MathF.PI);
        Assert.True(degrees.X >= 10f && degrees.Y >= 10f && degrees.Z >= 10f, $"turn {degrees}");

        // The reactor runs the ship and every jet at once, and has room left for the drive to charge.
        Assert.True(flight.PowerGenerated >= flight.IdlePower + flight.ThrustPower, $"made {flight.PowerGenerated} MW");
        Assert.True(flight.PowerGenerated - flight.IdlePower >= flight.FtlPower, $"spare {flight.PowerGenerated - flight.IdlePower} MW");

        // Its engine burns at full for a quarter of an hour.
        var burn = flight.Burn[ThrustTable.Index(BlockFacing.Front, FuelKind.Bipropellant)];
        Assert.True(flight.FuelCapacity.Bipropellant / burn >= 15 * 60, $"{flight.FuelCapacity.Bipropellant / burn / 60:0.0} min");
    }

    [Fact]
    public void ItsDriveTakesItOutOfTheHomeSectorOnWhatItsBatteryHolds()
    {
        var flight = Ship.Flight;
        Assert.Equal(FtlKind.Hyperspace, flight.Ftl);
        Assert.True(flight.FtlEnergy <= flight.EnergyStorage, $"{flight.FtlEnergy} MJ against {flight.EnergyStorage}");
        Assert.True(flight.FtlMaxDistance >= 10 * Shipped.Galaxy.SectorSize - 1, $"{flight.FtlMaxDistance / 1000:0} km");
        Assert.Contains(Ship.Parts!.Resolved.ToArray(), part => part.Definition.Charts);
        Assert.Equal(5000f, PartHull.SensorReach(Ship, default));
    }

    private static ServerConfig Open(ManualTime clock, int clients) =>
        new() { MaxPlayers = clients, Clock = clock, SpawnSector = new SectorCoord(-5, 0, 0) };

    [Fact]
    public void ANewOwnerIsGivenTheStarterFliesItWithNoCorrectionStepsIntoTheDroneAndBack()
    {
        Assert.Equal(FirstShipChoice.Starter, new ServerConfig().FirstShip);
        using var rig = new PartShipRig(configure: Open);
        Assert.Equal("Starter", rig.Design.Name);
        Assert.Equal(DesignBytes.Encode(Ship), DesignBytes.Encode(rig.Design));
        Assert.Equal(1, rig.Server.Content.Designs.Count(design => design.Name == "Starter"));

        var place = rig.State.Position;
        rig.Fly(new PlayerControls { Forward = 1, Boost = true }, 300);
        rig.Fly(new PlayerControls { Strafe = 1, Vertical = -1, Roll = 1 }, 240);
        rig.Fly(new PlayerControls { Align = true, Aim = rig.Aim(0.5f, 0.3f), Strafe = -1 }, 240);
        rig.Fly(new PlayerControls { Forward = -1 }, 240);
        // It brakes at under 1.5 m/s², as the Skiff does: left alone, its computer takes a while to stop it.
        var ticks = 0;
        for (; ticks < 6000 && (rig.State.Velocity.Length() >= 0.05f || rig.State.AngularVelocity.Length() >= 0.01f); ticks += 60)
            rig.Fly(default, 60);
        rig.Fly(default, 60);
        rig.AssertNeverCorrected("the starter flown about");
        Assert.True((rig.State.Position - place).Length > 300, "the starter went somewhere");
        Assert.True(rig.State.Velocity.Length() < 0.05f && rig.State.AngularVelocity.Length() < 0.01f,
            $"its computer brought it to rest: {rig.State.Velocity.Length():0.000} m/s, {rig.State.AngularVelocity.Length():0.0000} rad/s");
        output.WriteLine($"flown, at rest after {ticks} ticks: {rig.Figures}");

        rig.Clients[0].Input.RequestControl(0);
        for (var n = 0; n < 200 && !rig.Snap().OwnIsDrone; n++) rig.Step();
        Assert.True(rig.Snap().OwnIsDrone, "the client flies the drone");
        // The drone is a ship of one part, the escape drone, and its prediction is the part step's like any part ship.
        var drone = rig.Snap().Content.Designs[rig.Snap().Hulls[rig.Snap().OwnHull].Design];
        Assert.Equal(PartDefinition.EscapeDroneRole, Assert.Single(drone.Parts!.Resolved.ToArray()).Definition.Role);
        rig.Step(30);
        rig.Reset();
        rig.Fly(new PlayerControls { Forward = 1 }, 240);
        rig.Fly(new PlayerControls { Strafe = 1, Vertical = 1, Roll = -1 }, 180);
        rig.Fly(new PlayerControls { Align = true, Aim = rig.Aim(-0.4f, 0.2f) }, 180);
        rig.Fly(new PlayerControls { Forward = -1 }, 120);
        rig.Fly(default, 120);
        rig.AssertNeverCorrected("the drone of parts flown about");
        output.WriteLine($"drone flown: {rig.Figures}");
        rig.Clients[0].Input.RequestControl(rig.Own);
        for (var n = 0; n < 200 && (rig.Snap().OwnIsDrone || rig.Snap().OwnHull < 0 || rig.View().Id != rig.Own); n++) rig.Step();
        Assert.Equal(rig.Own, rig.View().Id);
        rig.Step(30);
        rig.Reset();
        rig.Fly(new PlayerControls { Forward = 1, Roll = -1 }, 240);
        rig.Fly(default, 300);
        rig.AssertNeverCorrected("back in the starter");
    }

    [Fact]
    public void TheStarterJumpsAndArrivesAsItsPilotPredicted()
    {
        using var rig = new PartShipRig(configure: Open);
        var direction = Vector3.Normalize(rig.Aim(-0.7f, 0.25f));
        var target = rig.State.Position + new Double3(direction.X, direction.Y, direction.Z) * 30_000;
        rig.Reset();
        rig.Clients[0].Input.IssueOrder(new HullOrder { Kind = OrderKind.Jump, Target = target });
        var stages = new List<JumpPhase>();
        for (var n = 0; n < 3000 && !(stages.Contains(JumpPhase.Arrive) && rig.State.Jump == JumpPhase.None); n++)
        {
            rig.Step();
            if (stages.Count == 0 || stages[^1] != rig.State.Jump) stages.Add(rig.State.Jump);
        }

        Assert.Equal([JumpPhase.None, JumpPhase.Align, JumpPhase.Charge, JumpPhase.Tunnel, JumpPhase.Arrive, JumpPhase.None], stages);
        Assert.Equal(target, rig.State.Position);
        Assert.Equal(target, rig.View().Position);
        rig.AssertNeverCorrected("through a jump");
        output.WriteLine($"jumped: {rig.Figures}");
    }

    [Fact]
    public void AWorldKeepsTheStarterOnceAndItsOwnerBuildsASecondShipBesideIt()
    {
        MemoryWorld folder;
        uint starter, built;
        byte[] bytes;
        using (var yard = new PartYard(world: content => SaveRig.NewWorld(content), firstShip: FirstShipChoice.Starter))
        {
            var rig = yard.Rig;
            folder = yard.World!;
            starter = rig.Own;
            Assert.Equal("Starter", rig.Design.Name);
            yard.ToDrone(0);
            var created = yard.NewShip(0, "Kestrel");
            for (var node = 1; node < yard.Content.Research.Nodes.Length; node++)
            {
                rig.Clients[0].Input.UnlockResearch(node);
                yard.Step(yard.Content.Research.RequestTicks + 2);
            }
            built = yard.Apply(0, yard.Skiff, yard.DesignOf(created));
            yard.Board(0, built);
            yard.Fill(built);
            rig.Step(60);
            rig.Reset();
            rig.Fly(new PlayerControls { Forward = 1, Roll = 1 }, 240);
            rig.Fly(default, 300);
            rig.AssertNeverCorrected("the second ship");
            bytes = DesignBytes.Encode(yard.DesignOf(built));
            Assert.True(rig.Hulls.IsAlive(PartYard.Handle(starter)), "the starter waits where it was left");
            yard.Close();
        }

        var saved = folder.Decode();
        var shipped = DesignBytes.Encode(Ship);
        Assert.Equal(1, saved.Designs.Count(design => design.AsSpan().SequenceEqual(shipped)));
        Assert.Contains(saved.Designs, design => design.AsSpan().SequenceEqual(bytes));

        using (var yard = new PartYard(world: _ => folder, firstShip: FirstShipChoice.Starter))
        {
            // The starter is found in the world's catalogue by its bytes, never appended a second time.
            var rig = yard.Rig;
            Assert.Equal("Kestrel", rig.Design.Name);
            Assert.Equal(1, rig.Server.Content.Designs.Count(design => design.Name == "Starter"));
            Assert.Equal(2, rig.Hulls.Count);
            rig.Fly(new PlayerControls { Forward = -1 }, 120);
            rig.Fly(default, 240);
            rig.AssertNeverCorrected("after the load");
        }
    }
}
