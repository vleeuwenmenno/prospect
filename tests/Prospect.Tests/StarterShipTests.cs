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
    private static readonly GameContent Fitted = Shipped.WithPartShip(Shipped.Starter!);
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
}
