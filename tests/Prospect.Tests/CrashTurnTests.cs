using System.Numerics;
using Prospect.Game.Persistence;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// The limit on the spin a crash gives (<see cref="CrashTurn"/>), as laws every contact keeps: two bodies never part with
/// more energy than they met with, by the moments of inertia about its own axes a contact knows a hull by, what one is pushed the other is pushed back, no spin passes the limit or the spin
/// there was, the two do part, and a contact the limit has no business with is the plain one to the last bit.
/// </summary>
public sealed class CrashTurnTests(ITestOutputHelper output)
{
    private const float Limit = 3, Elastic = 0.3f;

    /// <summary>Two hulls or a hull and a rock: masses from a drone's to a freighter's, long thin moments and round ones, spins under and over the limit.</summary>
    [Theory]
    [InlineData(true, Elastic)]
    [InlineData(false, Elastic)]
    [InlineData(true, 0f)]
    [InlineData(true, 1f)]
    [InlineData(false, 1f)]
    public void NoContactMakesEnergyAndTheLimitHolds(bool rock, float elastic)
    {
        var random = new Random(rock ? 3 : 4);
        var (met, limited, both, largest) = (0, 0, 0, 0.0);
        for (var n = 0; n < 200_000; n++)
        {
            var flight = Body(random) with { CollisionBounce = elastic };
            var struck = Body(random);
            var normal = Way(random);
            var state = new HullState { Orientation = Turn(random), Velocity = Way(random) * Size(random, 300), AngularVelocity = Way(random) * Size(random, 9) };
            var arm = Way(random) * Size(random, 25);

            // The other body turns about its own middle, at an arm of its own.
            var otherVelocity = Way(random) * Size(random, 300);
            var otherSpin = Way(random) * Size(random, 9);
            var otherTurn = Turn(random);
            var otherArm = Way(random) * Size(random, 25);
            var inverse = random.Next(4) == 0 ? 0f : 1f / struck.Mass;
            var into = Quaternion.Conjugate(otherTurn);
            var lever = -Vector3.Cross(PartFrame.Rotate(otherArm, into), PartFrame.Rotate(normal, into));
            var body = rock
                ? StruckBody.Solid(otherVelocity, inverse)
                : StruckBody.Hull(otherVelocity + Vector3.Cross(PartFrame.Rotate(otherSpin, otherTurn), otherArm), struck, otherSpin, lever);

            var before = state;
            var push = HullSim.Bounce(ref state, flight, arm, normal, body, 0, Limit, out var closing, out var blow, out var turned);
            if (push <= 0)
            {
                Assert.Equal(before, state);
                continue;
            }

            met++;
            var struckSpin = otherSpin + turned;
            var struckVelocity = otherVelocity - normal * (push * (rock ? inverse : 1f / struck.Mass));

            // Energy, each about its own inertia. A rock that gives nothing is held, and does no work if it stands.
            double Energy(Vector3 a, Vector3 w, Vector3 b, Vector3 u) =>
                Linear(flight.Mass, a) + Round(flight.Inertia, w) + (rock ? inverse == 0 ? 0 : Linear(1 / inverse, b) : Linear(struck.Mass, b) + Round(struck.Inertia, u));
            if (!rock || inverse != 0 || otherVelocity == Vector3.Zero)
            {
                var had = Energy(before.Velocity, before.AngularVelocity, otherVelocity, otherSpin);
                var has = Energy(state.Velocity, state.AngularVelocity, struckVelocity, struckSpin);
                largest = Math.Max(largest, (has - had) / had);
                Assert.True(has <= had * (1 + 2e-6), $"case {n}: {had} kJ became {has} kJ");
            }

            Within(before.AngularVelocity, state.AngularVelocity, n);
            Within(otherSpin, struckSpin, n);

            // The plain contact, as it was before there was a limit.
            var own = Vector3.Cross(PartFrame.Rotate(arm, Quaternion.Conjugate(before.Orientation)), PartFrame.Rotate(normal, Quaternion.Conjugate(before.Orientation)));
            var plain = closing * (1f + elastic) / (1f / flight.Mass + body.InverseMass + Vector3.Dot(own / flight.Inertia, own));
            Assert.Equal(plain, blow);
            var turn = own * plain / flight.Inertia;
            var back = rock ? Vector3.Zero : lever * plain / struck.Inertia;
            var (fits, struckFits) = (Fits(before.AngularVelocity, turn), Fits(otherSpin, back));
            if (fits && struckFits)
            {
                Assert.Equal((plain, before.Velocity + normal * (plain / flight.Mass), before.AngularVelocity + turn, otherSpin + back), (push, state.Velocity, state.AngularVelocity, struckSpin));
                continue;
            }

            limited++;
            if (!fits && !struckFits) both++;

            // They part as fast as the bounce says, whichever of the two could not turn.
            var point = state.Velocity + Vector3.Cross(PartFrame.Rotate(state.AngularVelocity, before.Orientation), arm);
            var other = rock ? struckVelocity : struckVelocity + Vector3.Cross(PartFrame.Rotate(struckSpin, otherTurn), otherArm);
            var parting = Vector3.Dot(point - other, normal);
            Assert.True(MathF.Abs(parting - closing * elastic) <= 2e-4f * (closing + 100), $"case {n}: closed at {closing}, parted at {parting}");
        }

        output.WriteLine($"{met} contacts, {limited} limited, {both} on both sides; the most energy one gained is {largest:0.0e0} of what there was");
        Assert.True(met > 80_000 && limited > 20_000 && (rock || both > 3_000));
    }

    /// <summary>The case the plain push and a clipped spin got wrong: a Skiff that spins its side into a rock at rest gained 352 kJ.</summary>
    [Fact]
    public void AShipThatSpinsAgainstARockIsNotThrownOffWithMoreThanItsSpin()
    {
        var design = TestShips.Example(GameContent.Load(), "skiff");
        var flight = design.Flight;
        var struck = 0;
        for (var part = 0; part < design.BlockCount; part++)
        {
            var at = design.BlockOffsets[part] - Vector3.UnitY * design.BlockHalfExtents[part].Y;
            var arm = at - flight.CenterOfMass;
            var spin = new Vector3(MathF.CopySign(2.4f, arm.Z), 0, MathF.CopySign(1.8f, arm.X));
            var state = new HullState { Orientation = Quaternion.Identity, AngularVelocity = spin };
            if (HullSim.Bounce(ref state, flight, at, Vector3.UnitY, StruckBody.Solid(Vector3.Zero, 0), 0, Limit, out _, out _, out _) <= 0) continue;
            struck++;
            var (had, has) = (Round(flight.Inertia, spin), Linear(flight.Mass, state.Velocity) + Round(flight.Inertia, state.AngularVelocity));
            Assert.True(has <= had * (1 + 1e-6), $"part {part}: {had:0} kJ became {has:0} kJ, spin {state.AngularVelocity}, going {state.Velocity}");
        }

        Assert.True(struck > 5);
    }

    /// <summary>
    /// A contact knows a ship's inertia about its own three axes and the ship flies by the full tensor, so by that one a
    /// contact may make a little energy. The plain one did before there was a limit; this holds how little, for the shipped
    /// ships with full and with empty tanks, struck at every corner of every part.
    /// </summary>
    [Theory]
    [InlineData("starter")]
    [InlineData("outrigger")]
    [InlineData("miner")]
    [InlineData("skiff")]
    [InlineData("freighter")]
    [InlineData("surveyor")]
    public void ByItsFullTensorAShippedShipGainsAFewHundredthsAtMost(string ship)
    {
        var content = GameContent.Load();
        var design = TestShips.Example(content, ship);
        using var hulls = new HullStore(1);
        var parts = hulls.Blocks(hulls.Create(1, 0, design, Double3.Zero).Index);
        var random = new Random(829);
        var (plain, limited, limits) = (0.0, 0.0, 0);
        foreach (var fill in new[] { 0.0, 1.0 })
        {
            var tanks = Enumerable.Range(0, design.Tanks.Length).Select(tank => fill * design.Tanks[tank].Capacity).ToArray();
            PartHull.Figures(design, content.Rules, parts, tanks, out var flight, out _);
            var mass = design.PartSums.Evaluate(parts, tanks.Select(_ => fill).ToArray());
            for (var n = 0; n < 100_000; n++)
            {
                // Every other blow is a soft one along an axis on a ship that spins at the limit: what the spin holds is
                // then nearly all there is, and the limit turns it from one axis to another.
                var soft = n % 2 == 0;
                var normal = soft ? new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ }[random.Next(3)] * (random.Next(2) * 2 - 1) : Way(random);
                var part = random.Next(design.BlockCount);
                var corner = new Vector3(random.Next(2) * 2 - 1, random.Next(2) * 2 - 1, random.Next(2) * 2 - 1);
                var at = design.BlockOffsets[part] + design.BlockHalfExtents[part] * (soft ? -normal : corner);
                var state = new HullState
                {
                    Orientation = Quaternion.Identity,
                    Velocity = soft ? -normal * (random.NextSingle() * 12) : Way(random) * Size(random, n % 4 == 1 ? 12 : 300),
                    AngularVelocity = Way(random) * (soft ? Limit * 0.9999f : random.NextSingle() * 9),
                };
                var had = Full(state);
                var push = HullSim.Bounce(ref state, flight, at, normal, StruckBody.Solid(Vector3.Zero, 0), 0, Limit, out _, out var blow, out _);
                if (push <= 0) continue;
                var gain = Full(state) / had - 1;
                if (push == blow) plain = Math.Max(plain, gain);
                else (limited, limits) = (Math.Max(limited, gain), limits + 1);
            }

            double Full(in HullState state)
            {
                var spin = new Double3(state.AngularVelocity.X, state.AngularVelocity.Y, state.AngularVelocity.Z);
                var momentum = mass.Inertia.Times(spin);
                return Linear(mass.Mass, state.Velocity) + 0.5 * (spin.X * momentum.X + spin.Y * momentum.Y + spin.Z * momentum.Z);
            }
        }

        output.WriteLine($"{ship}: by the full tensor at most {plain:0.0000} gained in a plain contact, {limited:0.0000} in one of {limits} limited");
        Assert.True(limits > 10_000);
        Assert.True(plain < 0.05 && limited < 0.03, $"{ship} gained {plain:0.0000} of its energy in a plain contact, {limited:0.0000} in a limited one");
    }

    /// <summary>
    /// The fastest spin and the highest speed a saved world may give a hull (<see cref="SaveLimits.MaxMotion"/>) still
    /// come out of a contact as numbers, for the lightest and the heaviest shipped ship. A spin of the largest float did not.
    /// </summary>
    [Theory]
    [InlineData("starter")]
    [InlineData("surveyor")]
    public void TheMostMotionASaveMayHoldComesOutOfAContactAsNumbers(string ship)
    {
        var design = TestShips.Example(GameContent.Load(), ship);
        var random = new Random(5);
        var met = 0;
        for (var n = 0; n < 20_000; n++)
        {
            var state = new HullState
            {
                Orientation = Turn(random),
                Velocity = Way(random) * (n % 2 == 0 ? SaveLimits.MaxMotion : 10),
                AngularVelocity = Way(random) * (n % 3 != 0 ? SaveLimits.MaxMotion : 1),
            };
            var other = random.Next(2) == 0
                ? StruckBody.Solid(Vector3.Zero, 0)
                : StruckBody.Hull(Way(random) * SaveLimits.MaxMotion, design.Flight, Way(random) * SaveLimits.MaxMotion, Way(random) * 10);
            var push = HullSim.Bounce(ref state, design.Flight, Way(random) * 15, Way(random), other, 0, Limit, out _, out var blow, out var turned);
            if (push > 0) met++;
            Assert.True(float.IsFinite(push + blow + state.Velocity.LengthSquared() + state.AngularVelocity.LengthSquared() + turned.LengthSquared()), $"case {n}: pushed by {push}, going {state.Velocity}, turning {state.AngularVelocity}");
        }

        Assert.True(met > 5_000);
    }

    /// <summary>
    /// The same laws through the field, where the struck hull's share is applied after the striking one's step: two
    /// wrecks, on which nothing works, drift, spin and strike each other, either one stepped first.
    /// </summary>
    [Fact]
    public void TwoWrecksThatStrikeEachOtherKeepTheirMomentumAndMakeNoEnergy()
    {
        var content = GameContent.Load();
        HullDesign[] designs = [TestShips.Example(content, "skiff"), TestShips.Example(content, "starter"), TestShips.Example(content, "miner")];
        var random = new Random(8);
        var (contacts, limited) = (0, 0);
        for (var n = 0; n < 1500; n++)
        {
            using var hulls = new HullStore(2);
            var field = new HullField(hulls, designs);
            var (a, b) = (random.Next(3), random.Next(3));
            var way = Way(random);
            var speed = 5 + Size(random, 200);
            var reach = (designs[a].Collision.Radius + designs[b].Collision.Radius) * (0.3f + 0.5f * random.NextSingle());
            for (var i = 0; i < 2; i++)
            {
                var slot = hulls.Create(0, (byte)(i == 0 ? a : b), designs[i == 0 ? a : b], i == 0 ? Double3.Zero : new Double3(way.X, way.Y, way.Z) * reach).Index;
                hulls.Info(slot).Wreck = true;
                hulls.State(slot).Energy = hulls.State(slot).Shield = 0;
                hulls.State(slot).Orientation = PartHull.Settle(Turn(random));
                hulls.State(slot).AngularVelocity = Way(random) * Size(random, 4);
                hulls.State(slot).Velocity = i == 0 ? Way(random) * 20 : -way * speed;
                field.ReadFigures(slot);
            }

            var struck = false;
            field.ContactObserved = (_, _, _) => struck = true;
            for (var tick = 0; tick < 10 && !struck; tick++)
            {
                // A free spin wanders between its axes, which is the drift's own rounding and none of the contact's.
                var had = Energy(0) + Energy(1);
                var momentum = Momentum(0) + Momentum(1);
                var spins = (hulls.State(0).AngularVelocity.Length(), hulls.State(1).AngularVelocity.Length());
                field.BeginRound();
                field.Step(0, default, tick: tick);
                field.Step(1, default, tick: tick);
                var has = Energy(0) + Energy(1);
                Assert.True(has <= had * 1.0005, $"pair {n}, tick {tick}: {had} kJ became {has} kJ");
                Assert.True((Momentum(0) + Momentum(1) - momentum).Length() <= 1e-4f * (hulls.Flight(0).Mass + hulls.Flight(1).Mass) * 100, $"pair {n}: {momentum} became {Momentum(0) + Momentum(1)}");
                if (!struck) continue;
                contacts++;
                var now = (hulls.State(0).AngularVelocity.Length(), hulls.State(1).AngularVelocity.Length());
                Assert.True(now.Item1 <= Math.Max(spins.Item1, Limit) * 1.01f && now.Item2 <= Math.Max(spins.Item2, Limit) * 1.01f, $"pair {n}: {spins} became {now}");
                if (now.Item1 > Limit * 0.99f || now.Item2 > Limit * 0.99f) limited++;
            }

            double Energy(int i) => Linear(hulls.Flight(i).Mass, hulls.State(i).Velocity) + Round(hulls.Flight(i).Inertia, hulls.State(i).AngularVelocity);
            Vector3 Momentum(int i) => hulls.State(i).Velocity * hulls.Flight(i).Mass;
        }

        output.WriteLine($"{contacts} contacts, {limited} at the limit");
        Assert.True(contacts > 300 && limited > 100, $"{contacts} contacts, {limited} at the limit");
    }

    private static void Within(Vector3 had, Vector3 has, int n) =>
        Assert.True(has.Length() <= Math.Max(had.Length(), Limit) * (1 + 1e-5f), $"case {n}: a spin of {had.Length()} became {has.Length()}");

    // Asked in doubles, as the limit asks it: a spin over the limit may be left where it is by a hair or not.
    private static bool Fits(Vector3 had, Vector3 added)
    {
        double x = (double)had.X + added.X, y = (double)had.Y + added.Y, z = (double)had.Z + added.Z;
        return x * x + y * y + z * z <= Math.Max(Squared(had), (double)Limit * Limit);
    }

    private static double Squared(Vector3 v) => (double)v.X * v.X + (double)v.Y * v.Y + (double)v.Z * v.Z;

    private static double Linear(double mass, Vector3 v) => 0.5 * mass * Squared(v);

    private static double Round(Vector3 inertia, Vector3 w) => 0.5 * ((double)inertia.X * w.X * w.X + (double)inertia.Y * w.Y * w.Y + (double)inertia.Z * w.Z * w.Z);

    private static FlightParams Body(Random random)
    {
        var mass = 1 + Size(random, 2000);
        return new FlightParams { Mass = mass, Inertia = new Vector3(Reach(), Reach(), Reach()) * mass };

        // The square of how far the mass lies from an axis: a decimetre to twenty metres.
        float Reach() => 0.01f + MathF.Pow(random.NextSingle(), 3) * 400;
    }

    private static float Size(Random random, float most) => random.NextSingle() * random.NextSingle() * most;

    private static Quaternion Turn(Random random) => Quaternion.Normalize(new Quaternion(Way(random), random.NextSingle()));

    private static Vector3 Way(Random random)
    {
        while (true)
        {
            var way = new Vector3(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f);
            if (way.LengthSquared() is > 0.01f and < 0.25f) return Vector3.Normalize(way);
        }
    }
}
