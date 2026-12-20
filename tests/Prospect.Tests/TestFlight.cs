using Prospect.Game.World;

namespace Prospect.Tests;

/// <summary>
/// Steps a hull state a test holds of its own through the one shared step (<see cref="HullSim.Step"/>), with the
/// body of a ship of parts kept in a store of one hull. Each thread keeps its own store a design, so tests that run
/// side by side never share a body. The body's tanks are full at every step, so what a test flew before never
/// runs a later one dry.
/// </summary>
internal static class TestFlight
{
    [ThreadStatic] private static Dictionary<HullDesign, (HullStore Hulls, HullField Field)>? _bodies;

    /// <summary>One tick of <paramref name="design"/> under <paramref name="input"/>, with no order.</summary>
    public static void Step(HullDesign design, ref HullState state, in FlightInput input)
    {
        var order = default(HullOrder);
        Step(design, ref state, ref order, input, design.Flight);
    }

    /// <summary>One tick under an order, with the flight figures a jump reads given by the test.</summary>
    public static void Step(HullDesign design, ref HullState state, ref HullOrder order, in FlightInput input, in FlightParams flight)
    {
        var body = Body(design).Body(0);
        var tanks = design.Tanks;
        for (var i = 0; i < tanks.Length; i++)
            body.Tanks[i] = tanks[i].Capacity;
        HullSim.Step(ref state, ref order, input, flight, ref body);
    }

    /// <summary>The figures the body's parts give now, as the step reads them.</summary>
    public static ref FlightParams Figures(HullDesign design)
    {
        Body(design);
        return ref _bodies![design].Hulls.Flight(0);
    }

    /// <summary>
    /// One tick of the jump rule alone (<see cref="HullSim.Jump"/>) under the figures the test gives, then the battery
    /// refilled by what the generator has to spare over idle draw, as a hull at rest that fires nothing. A ship of
    /// parts reads its power figures from its parts every step, so a test of the drive's arithmetic with figures of
    /// its own runs the rule this way. Returns true while the hull is in the tunnel.
    /// </summary>
    public static bool Charge(ref HullState state, ref HullOrder order, in FlightParams flight)
    {
        var input = default(FlightInput);
        if (HullSim.Jump(ref state, ref order, ref input, flight)) return true;
        state.Energy = Math.Clamp(state.Energy + (flight.PowerGenerated - flight.IdlePower) * HullSim.Dt, 0, flight.EnergyStorage);
        return false;
    }

    /// <summary>
    /// One tick of the shield's recharge alone (<see cref="FlightModel.Recharge"/>) under the figures the test gives,
    /// with what the generator has spare over idle draw added to the battery first, as the step pays it. A ship of
    /// parts reads its power figures from its parts every step, so a test of the recharge's arithmetic with figures of
    /// its own runs the rule this way.
    /// </summary>
    public static void Recharge(ref HullState state, in FlightParams flight)
    {
        var available = state.Energy + (flight.PowerGenerated - flight.IdlePower) * HullSim.Dt;
        var power = default(PowerFlow);
        FlightModel.Recharge(ref state, flight, HullSim.Dt, ref available, ref power);
        state.Energy = Math.Min(available, flight.EnergyStorage);
    }

    private static HullField Body(HullDesign design)
    {
        _bodies ??= [];
        if (_bodies.TryGetValue(design, out var kept))
            return kept.Field;
        var hulls = new HullStore(1);
        var field = new HullField(hulls, [design]);
        hulls.Create(1, 0, design, Double3.Zero);
        _bodies[design] = (hulls, field);
        return field;
    }
}
