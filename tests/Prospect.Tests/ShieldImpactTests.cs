using System.Numerics;
using Prospect.Client.World;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>Visual hit locations follow actual collision surfaces without changing collision damage.</summary>
public sealed class ShieldImpactTests
{
    private static readonly GameContent Content = GameContent.Load();
    [Fact]
    public void EnergyCurveIsMonotonicAndDroneTapsAreFaint()
    {
        var drone = Content.Designs[Content.DroneDesign].Flight;
        // The Skiff: the Starter carries no shield.
        var pod = Content.WithPartShip().Designs[^1].Flight;
        byte Strength(float speed, FlightParams flight) => ShieldImpact.Strength(0.5f * flight.Mass * speed * speed, 0, flight.ShieldCapacity, flight.ShieldImpactEnergyFraction);
        Console.WriteLine($"Shield calibration: drone mass {drone.Mass}, capacity {drone.ShieldCapacity}, tap {Strength(0.3f, drone)}, ram {Strength(8, drone)}; pod mass {pod.Mass}, capacity {pod.ShieldCapacity}, ram {Strength(8, pod)}");
        Assert.InRange(Strength(0.3f, drone), (byte)1, (byte)12);
        Assert.Equal(1, Strength(0, drone));
        Assert.Equal(255, Strength(8, pod));
        var previous = (byte)0;
        for (var i = 0; i < 1000; i++)
        {
            var next = Strength(i * 0.1f, drone);
            Assert.True(next >= previous);
            previous = next;
        }
        Assert.Equal(ShieldImpact.Strength(20, 0, 100, 2), ShieldImpact.Strength(20, 10, 100, 2));
    }

    [Fact]
    public void GiantRockPatchFollowsItsSurfaceAndCoversTheTouchingSide()
    {
        var rock = new Asteroid { Radius = 10000, Rotation = Quaternion.Identity, Shape = 0 };
        var sphere = AsteroidMesh.Sphere(AsteroidMesh.Subdivisions);
        var point = (AsteroidShape.Point(rock.Shape, sphere.Points[sphere.Indices[0]])
            + AsteroidShape.Point(rock.Shape, sphere.Points[sphere.Indices[1]])
            + AsteroidShape.Point(rock.Shape, sphere.Points[sphere.Indices[2]])) * (rock.Radius / 3);
        var direction = Vector3.Normalize(point);
        var patch = ShieldPatch.Rock(rock, point, Quaternion.Identity, 5, 0.45f);
        Assert.InRange(patch.Normal.Length(), 0.999f, 1.001f);
        Assert.True(Vector3.Dot(patch.Normal, direction) > 0.8f);
        Assert.Equal(10f, patch.Extent);
        var probe = new AllocationProbe();
        while (probe.Measuring())
            _ = ShieldPatch.Rock(rock, point, Quaternion.Identity, 5, 0.45f);
        Assert.Equal(0, probe.Bytes);
        var tangent = Vector3.Normalize(Vector3.Cross(patch.Normal, Vector3.UnitX));
        Assert.InRange(MathF.Abs(ShieldPatch.Distance(rock, point + tangent) - ShieldPatch.Distance(rock, point - tangent)), 0, 0.05f);
    }

    [Fact]
    public void AHitAgainstAShipOfPartsLightsTheFaceOfThePartItTouchedTurnedAsThatPartIs()
    {
        // The Skiff with everything behind its nose twisted on the spine: its solids then have axes of their own.
        var content = PartShipRig.Shipped;
        var parts = content.PartShip!.Tree.Parts.ToArray();
        parts[4] = parts[4] with { Join = parts[4].Join with { Angles = new(Z: 30) } };
        Assert.True(PartRules.TryCreate(content.Parts, parts, out var tree, out var error), error);
        var design = HullDesign.OfParts("Twisted", HullClass.Ship, Vector3.One, tree!, content.Rules, content.ShipRules.Limits);
        var solids = design.Colliders.Span;
        var other = Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(0.7f, -0.3f, 0.2f));
        var hull = Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(-1.1f, 0.4f, 0.9f));
        const float Gap = 0.04f, Band = 0.45f, Radius = 5f;

        // A face of a turned solid with nothing else of the ship near the point just off its middle: the answer
        // there is that face, turned by the solid, by its ship and into the struck hull's frame.
        int turned = -1, plain = -1;
        Vector3 turnedPoint = default, turnedAxis = default, plainPoint = default, plainAxis = default;
        for (var i = 0; i < solids.Length; i++)
        {
            ref readonly var solid = ref solids[i];
            if (solid.Shape != BlockShape.Box) continue;
            for (var face = 0; face < 6; face++)
            {
                var axis = Vector3.Zero;
                axis[face / 2] = face % 2 == 0 ? -1f : 1f;
                var point = solid.Center + Vector3.Transform(axis * (solid.Half[face / 2] + Gap), solid.Orientation);
                if (!Alone(solids, i, point, 4 * Gap)) continue;
                var world = Vector3.Transform(axis, solid.Orientation);
                var skew = MathF.Max(MathF.Abs(world.X), MathF.Max(MathF.Abs(world.Y), MathF.Abs(world.Z))) < 0.999f;
                if (skew && turned < 0) (turned, turnedPoint, turnedAxis) = (i, point, world);
                if (!skew && plain < 0) (plain, plainPoint, plainAxis) = (i, point, world);
            }
        }

        Assert.True(plain >= 0 && turned >= 0, "the twisted Skiff should have a free face on a straight part and on a turned one");
        foreach (var (index, point, axis) in new[] { (turned, turnedPoint, turnedAxis), (plain, plainPoint, plainAxis) })
        {
            var best = Radius + Band;
            var patch = default(ShieldPatch);
            ShieldPatch.Hull(design, design.FullSet, point, other, hull, Radius, Band, content.Rules.CollisionBoxTests, ref best, ref patch);
            var expected = Vector3.Transform(Vector3.Transform(axis, other), Quaternion.Conjugate(hull));
            Assert.InRange(best, Gap * 0.9f, Gap * 1.1f);
            Assert.InRange(Vector3.Dot(patch.Normal, expected), 0.9999f, 1.0001f);
            Assert.Equal(Math.Min(2f * Radius, solids[index].Half.Length()), patch.Extent);
            Assert.Equal(Band, patch.Band);

            // A part the ship has lost is not there to be touched: the same point finds nothing so near.
            var alive = design.FullSet.ToArray();
            BlockSet.Remove(alive, solids[index].Owner);
            best = Radius + Band;
            patch = default;
            ShieldPatch.Hull(design, alive, point, other, hull, Radius, Band, content.Rules.CollisionBoxTests, ref best, ref patch);
            Assert.True(best > 4 * Gap, $"a lost part answered at {best} m");
        }

        // Something nearer already found (a rock) is kept.
        var near = Gap / 2;
        var kept = new ShieldPatch(Vector3.UnitZ, 1, Band);
        ShieldPatch.Hull(design, design.FullSet, plainPoint, other, hull, Radius, Band, content.Rules.CollisionBoxTests, ref near, ref kept);
        Assert.Equal(Gap / 2, near);
        Assert.Equal(Vector3.UnitZ, kept.Normal);

        var probe = new AllocationProbe();
        var full = design.FullSet;
        while (probe.Measuring())
        {
            var best = Radius + Band;
            var patch = default(ShieldPatch);
            ShieldPatch.Hull(design, full, plainPoint, other, hull, Radius, Band, content.Rules.CollisionBoxTests, ref best, ref patch);
        }

        Assert.Equal(0, probe.Bytes);
    }

    private static bool Alone(ReadOnlySpan<HullCollider> solids, int index, Vector3 point, float clear)
    {
        for (var i = 0; i < solids.Length; i++)
        {
            if (i == index) continue;
            var delta = Vector3.Transform(point - solids[i].Center, Quaternion.Conjugate(solids[i].Orientation));
            if (Vector3.Distance(delta, BlockShapes.Closest(solids[i].Shape, solids[i].Half, delta)) < clear) return false;
        }

        return true;
    }

    [Fact]
    public void HullPatchNormalSurvivesPointQuantizationOntoTheFace()
    {
        Assert.Equal(Vector3.UnitY, ShieldPatch.BlockNormal(new Vector3(0, 1, 0), Vector3.One, BlockShape.Box));
        Assert.Equal(Vector3.UnitY, ShieldPatch.BlockNormal(new Vector3(0, 0.99f, 0), Vector3.One, BlockShape.Box));
        Assert.Equal(Vector3.UnitY, ShieldPatch.BlockNormal(new Vector3(0, 1.01f, 0), Vector3.One, BlockShape.Box));
    }

    /// <summary>
    /// The escape drone, a craft of one part with a shield of its own, colliding as one solid of
    /// <paramref name="width"/> by 2 by 2 metres centred on the hull.
    /// </summary>
    private static HullDesign Box(int width) => Content.Designs[Content.DroneDesign].WithSolids(
        [new HullCollider(0, 0, Vector3.Zero, new Vector3(width, 2, 2) * 0.5f, Quaternion.Identity, BlockShape.Box)]);

    [Theory]
    [InlineData(1, 0f, 2f)]
    [InlineData(4, 0.7f, 2f)]
    [InlineData(4, 0.7f, 20f)]
    public void BothHullsReportTheirFacingSurfaceIncludingRotatedSizedBoxes(int width, float angle, float speed)
    {
        var design = Box(width);
        using var store = new HullStore(2);
        var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, angle);
        var direction = Vector3.Transform(Vector3.UnitX, rotation);
        var a = store.Create(1, 0, design, new Double3(direction.X, direction.Y, direction.Z) * (width - 0.05));
        var b = store.Create(2, 0, design, Double3.Zero);
        store.State(a.Index).Orientation = store.State(b.Index).Orientation = rotation;
        store.State(a.Index).Velocity = -direction * speed;
        var field = new HullField(store, [design]);
        field.BeginRound();
        field.Step(a.Index, default);
        foreach (var (index, sign) in new[] { (a.Index, -1), (b.Index, 1) })
        {
            var hit = store.State(index).ShieldHit;
            Assert.True(hit.Strength > 0);
            var point = hit.Point(design.Flight.Radius);
            var tolerance = design.Flight.Radius / 127f + 0.001f;
            Assert.InRange(point.X * sign, width * 0.5f - tolerance, width * 0.5f + tolerance);
            Assert.InRange(MathF.Abs(point.Y), 0, tolerance);
            Assert.InRange(MathF.Abs(point.Z), 0, tolerance);
            if (speed < design.Flight.CollisionSafeSpeed)
            {
                Assert.Equal(design.Flight.ShieldCapacity, store.State(index).Shield);
                Assert.Equal(0, store.State(index).ShieldCooldown);
            }
        }
    }

    [Theory]
    [InlineData(1, 0f)]
    [InlineData(4, 0.7f)]
    public void AsteroidHitUsesTheBoxSurfaceSample(int width, float angle)
    {
        var design = Box(width);
        var galaxy = Content.Galaxy.WithSeed(11);
        var rocks = new RockField(galaxy);
        var sector = rocks.Sector(default);
        var rock = sector.Asteroids.Take(sector.AsteroidCount).First(a => a.Radius >= 80f);
        var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, angle);
        var outward = -Vector3.Transform(Vector3.UnitX, rotation);
        var radius = rock.Radius * AsteroidShape.RadiusAlong(rock.Shape, Vector3.Transform(outward, Quaternion.Conjugate(rock.Rotation)));
        var center = galaxy.CenterOf(default) + rock.LocalPosition;
        var state = HullState.Spawn(center + outward * (radius + width * 0.5f - 0.1f), design.Flight);
        state.Orientation = rotation;
        state.Velocity = -outward * 2;
        using var states = new BlockStateStore();
        var body = states.Body(design);
        var order = default(HullOrder);
        for (var tick = 0; tick < 30 && state.ShieldHit.Strength == 0; tick++)
            HullSim.Step(ref state, ref order, default, design.Flight, ref body, rocks, tick);
        Assert.True(state.ShieldHit.Strength > 0);
        var point = state.ShieldHit.Point(design.Flight.Radius);
        var tolerance = design.Flight.Radius / 127f + 0.001f;
        var half = design.BlockHalfExtents[0];
        Assert.True(MathF.Abs(MathF.Abs(point.X) - half.X) <= tolerance
            || MathF.Abs(MathF.Abs(point.Y) - half.Y) <= tolerance
            || MathF.Abs(MathF.Abs(point.Z) - half.Z) <= tolerance, $"hit {point} remained inside box {half}");
        Assert.True(point.X > 0, "the hit should face the asteroid in hull coordinates");
        Assert.Equal(design.Flight.ShieldCapacity, state.Shield);
        Assert.Equal(0, state.ShieldCooldown);
    }
}
