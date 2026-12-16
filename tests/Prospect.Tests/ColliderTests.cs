using System.Diagnostics;
using System.Numerics;
using Prospect.Client.World;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// Oriented solids through the shared contact code: a part ship's hidden boxes against rocks, block ships, part
/// ships and loose bodies, with turned parts, parts of several boxes and deep chains. A part ship here is a block
/// design carrying a tree's solids (<see cref="HullDesign.WithColliders(PartTree)"/>): parts have no sums of their
/// own yet, so mass and hit points are the carrier's, one block a part.
/// <para>
/// Two things stand in for a recorded answer. A part ship whose solids are a block ship's own boxes must collide as
/// that block ship does, which is held to the bit elsewhere (<see cref="CollisionRecordTests"/>). And turning the
/// solids one way and the hull the other puts every box where it was, so nothing that follows may change.
/// </para>
/// </summary>
public sealed class ColliderTests(ITestOutputHelper output)
{
    private static readonly GameContent Content = GameContent.Load();
    private static readonly Lazy<RockField> Rocks = new(() => new RockField(Content.Galaxy.WithSeed(11)));

    // The example catalogue with room for the long chains and many boxes these tests build.
    private static readonly PartCatalog Catalog = PartCatalog.Load(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures/part-catalog.json"))
        .Replace("\"maxParts\": 64", "\"maxParts\": 256").Replace("\"maxDepth\": 16", "\"maxDepth\": 256")
        .Replace("\"maxBoxes\": 80", "\"maxBoxes\": 256").Replace("4096", "65536").Replace("32768", "131072").Replace("50000", "600000"));

    /// <summary>A column of blocks to carry a part ship's mass and hit points: one block a part.</summary>
    private static HullDesign Carrier(int owners, float hull = 100, bool tank = false)
    {
        var boxes = Enumerable.Range(0, owners).Select(i => new DesignBox(new(0, i % 16 * 2, i / 16 * 2),
            new(2, 2, 2), new BlockType { Id = "test", Name = "Hull", Core = i == 0, Mass = 10, Hull = hull, Tank = tank && i == 1 ? FuelKind.Nitrogen : FuelKind.None, FuelCapacity = tank && i == 1 ? 5 : 0 })).ToArray();
        return HullDesign.Of(new BoxDesign("Carrier", 1, boxes, Content.Blocks.Limits, "test"), Content.Rules);
    }

    /// <summary>
    /// Eight cubes about the pivot, by default too strong to lose one: a carrier that turns as easily about every axis, so a
    /// hull of it answers a push the same way however its solids are turned on it.
    /// </summary>
    private static HullDesign Even(float hull = 1e6f)
    {
        var boxes = new DesignBox[8];
        for (var i = 0; i < 8; i++)
            boxes[i] = new(GridPoint.Quarters((i & 1) * 4 - 2, (i >> 1 & 1) * 4 - 2, (i >> 2 & 1) * 4 - 2), new(1, 1, 1),
                new BlockType { Id = "test", Name = "Hull", Core = i == 0, Mass = 10, Hull = hull });
        var design = HullDesign.Of(new BoxDesign("Even", 2, boxes, Content.Blocks.Limits, "test"), Content.Rules);
        Assert.True(design.Flight.CenterOfMass.Length() < 1e-6f);
        Assert.Equal(design.Flight.Inertia.X, design.Flight.Inertia.Y);
        Assert.Equal(design.Flight.Inertia.X, design.Flight.Inertia.Z);
        return design;
    }

    private static PartTree Tree(params PartInstance[] parts)
    {
        Assert.True(PartRules.TryCreate(Catalog, parts, out var tree, out var error), error);
        return tree!;
    }

    /// <summary>A cab and a line of tubes, each twisted on the one before; the last may be the two-box adapter.</summary>
    private static PartTree Chain(int count, int twist, bool adapter)
    {
        var parts = new PartInstance[count];
        parts[0] = new("cab", "S");
        for (var i = 1; i < count; i++)
        {
            var wide = adapter && i == count - 1;
            parts[i] = new(wide ? "adapter" : "tube", "S", wide ? 0 : 2, i - 1, new("tail", "nose", new(Z: turnOf(twist))));
        }

        return Tree(parts);

        static int turnOf(int twist) => (twist % 360 + 360) % 360;
    }

    /// <summary>
    /// Eight parts and nine boxes with every kind of turn: twisted stack joints, the adapter's two boxes, modules in
    /// a bay's slots, and a part on the cab's deck tilted both ways and twisted.
    /// </summary>
    private static PartTree Ship(int twist, PartAngles tilt) => Tree(
        new("cab", "S"),
        new("tube", "S", 2, 0, new("tail", "nose", new(Z: twist))),
        new("tube", "S", 1, 1, new("tail", "nose", new(Z: twist))),
        new("adapter", "S", 0, 2, new("tail", "nose", new(Z: (twist * 2 + 15) % 360))),
        new("bay", "M", 0, 3, new("tail", "nose", new(Z: twist))),
        new("cell", "S", 0, 4, new("S1")),
        new("gyro", "S", 0, 4, new("S2")),
        new("cell", "S", 0, 0, new("deck", "nose", tilt, 150, -400)));

    private static HullCollider[] Turned(ReadOnlySpan<HullCollider> solids, Quaternion turn)
    {
        var turned = new HullCollider[solids.Length];
        for (var i = 0; i < solids.Length; i++)
            turned[i] = solids[i] with { Center = HullRotation.Rotate(solids[i].Center, turn), Orientation = HullCollider.Compose(turn, solids[i].Orientation) };
        return turned;
    }

    private static Double3 Surface(RockField rocks, Vector3 outward, out Asteroid rock)
    {
        var sector = rocks.Sector(default);
        rock = sector.Asteroids.Take(sector.AsteroidCount).First(a => a.Radius >= 80);
        var radius = rock.Radius * AsteroidShape.RadiusAlong(rock.Shape, HullRotation.Unrotate(outward, rock.Rotation));
        return rocks.Galaxy.CenterOf(default) + rock.LocalPosition + outward * radius;
    }

    /// <summary>Hulls, loose bodies and the simulations that step them, as a server's tick has them.</summary>
    private sealed class World : IDisposable
    {
        public readonly HullStore Hulls;
        public readonly HullField Field;
        public readonly FreeContainers Cargo = new();
        public readonly OreChunks Chunks = new();
        public readonly RockImpulses Impulses = new();
        private readonly ContainerSimulation _containers = new(Content.Galaxy);
        private readonly OreChunkSimulation _ore = new(Content.Galaxy);
        private readonly RockField _empty = new(Content.Galaxy);

        public World(params HullDesign[] designs)
        {
            Hulls = new HullStore(designs.Length);
            Field = new HullField(Hulls, designs);
            for (var i = 0; i < designs.Length; i++)
                Hulls.Create((uint)(i + 1), (byte)i, designs[i], default);
        }

        public void Tick(long tick, RockField? rocks = null)
        {
            Field.BeginRound();
            Impulses.Count = 0;
            for (var i = 0; i < Hulls.Slots; i++)
                Field.Step(i, default, rocks, tick, Impulses);
            _containers.Step(Cargo, Content, Field, _empty, tick);
            _ore.Step(Chunks, Content, Field, _empty, tick);
        }

        public void Dispose() => Hulls.Dispose();
    }

    private static void Set(World world, int hull, Double3 position, Quaternion orientation, Vector3 velocity, Vector3 spin)
    {
        ref var state = ref world.Hulls.State(hull);
        state.Position = position;
        state.Orientation = orientation;
        state.Velocity = velocity;
        state.AngularVelocity = spin;
        state.Shield = 0;
        state.ShieldOffline = true;
    }

    /// <summary>
    /// How far two worlds are apart, in metres and metres a second: hull <c>i</c> of <paramref name="b"/> carries the
    /// solids of <paramref name="a"/>'s turned by <c>turns[i]</c> and is itself turned back by it. The same blocks
    /// must be left, and each must have lost the same hit points, to a five-hundredth of the loss.
    /// </summary>
    private static float Apart(World a, World b, ReadOnlySpan<Quaternion> turns, ref float damage)
    {
        var worst = 0f;
        for (var i = 0; i < a.Hulls.Slots; i++)
        {
            ref readonly var x = ref a.Hulls.State(i);
            ref readonly var y = ref b.Hulls.State(i);
            worst = Math.Max(worst, x.Position.RelativeTo(y.Position).Length());
            worst = Math.Max(worst, (x.Velocity - y.Velocity).Length());
            worst = Math.Max(worst, (HullRotation.Rotate(x.AngularVelocity, x.Orientation) - HullRotation.Rotate(y.AngularVelocity, y.Orientation)).Length());
            var facing = HullCollider.Compose(y.Orientation, turns[i]);
            worst = Math.Max(worst, 1 - MathF.Abs(Quaternion.Dot(x.Orientation, facing)));
            Assert.Equal(a.Hulls.Blocks(i).ToArray(), b.Hulls.Blocks(i).ToArray());
            var design = a.Field.Designs[a.Hulls.Info(i).Design];
            for (var block = 0; block < a.Hulls.BlockHp(i).Length; block++)
            {
                // Hit points are single precision: a loss is known no finer than a few steps of the block's full figure.
                var full = design.BlockHitPoints(block);
                var lost = full - a.Hulls.BlockHp(i)[block];
                var differs = MathF.Abs(a.Hulls.BlockHp(i)[block] - b.Hulls.BlockHp(i)[block]);
                Assert.True(differs <= full * 2.5e-7f + lost * 2e-3f, $"hull {i} block {block} lost {lost}, the other {differs} more or less");
                damage = Math.Max(damage, lost);
            }
        }

        Assert.Equal(a.Cargo.Items.Length, b.Cargo.Items.Length);
        for (var i = 0; i < a.Cargo.Items.Length; i++)
        {
            worst = Math.Max(worst, a.Cargo.Items[i].Position.RelativeTo(b.Cargo.Items[i].Position).Length());
            worst = Math.Max(worst, (a.Cargo.Items[i].Velocity - b.Cargo.Items[i].Velocity).Length());
            worst = Math.Max(worst, MathF.Abs(a.Cargo.Items[i].Hull - b.Cargo.Items[i].Hull) / Math.Max(1, a.Cargo.Items[i].Hull));
        }

        Assert.Equal(a.Chunks.Items.Length, b.Chunks.Items.Length);
        for (var i = 0; i < a.Chunks.Items.Length; i++)
        {
            worst = Math.Max(worst, a.Chunks.Items[i].Position.RelativeTo(b.Chunks.Items[i].Position).Length());
            worst = Math.Max(worst, (a.Chunks.Items[i].Velocity - b.Chunks.Items[i].Velocity).Length());
        }

        return worst;
    }

    /// <summary>
    /// Sets two worlds up alike, hull for hull, and flies both: against a rock, or hull into hull. Returns how far
    /// apart they ever came, how many ticks changed a velocity by a contact and the most hit points a block lost.
    /// </summary>
    private static (float Apart, int Contacts, float Damage) Fly(ref CollisionDraws draws, bool rock, World a, World b, ReadOnlySpan<Quaternion> turns, float reach)
    {
        var rocks = rock ? Rocks.Value : null;
        var origin = Content.Galaxy.CenterOf(new(0, 100, 0));
        var outward = draws.Direction();
        if (rocks is not null) origin = Surface(rocks, outward, out _) + outward * (draws.Between(0.1f, 0.8f) * reach);
        for (var i = 0; i < a.Hulls.Slots; i++)
        {
            var away = draws.Direction();
            var position = i == 0 ? origin : origin + away * (reach * draws.Between(0.5f, 1.4f));
            var velocity = i == 0 ? (rocks is null ? draws.Vector(2) : outward * -draws.Between(4, 30)) : away * -draws.Between(4, 30);
            var orientation = draws.Turn();
            var spin = draws.Vector(0.3f);
            Set(a, i, position, orientation, velocity, spin);
            Set(b, i, position, HullCollider.Compose(orientation, Quaternion.Conjugate(turns[i])), velocity, HullRotation.Rotate(spin, turns[i]));
        }

        var worst = 0f;
        var contacts = 0;
        var damage = 0f;
        Span<Vector3> before = stackalloc Vector3[a.Hulls.Slots];
        for (var tick = 0; tick < 10; tick++)
        {
            for (var i = 0; i < before.Length; i++) before[i] = a.Hulls.State(i).Velocity;
            a.Tick(tick, rocks);
            b.Tick(tick, rocks);
            for (var i = 0; i < before.Length; i++)
                if ((a.Hulls.State(i).Velocity - before[i]).LengthSquared() > 1e-4f) contacts++;
            worst = Math.Max(worst, Apart(a, b, turns, ref damage));
        }

        return (worst, contacts, damage);
    }

    /// <summary>
    /// One loose body, a container or an ore chunk, set at a solid of the hull in two worlds alike, and one tick of
    /// both. One body and one tick, because loose bodies share a budget of tree nodes a tick and bounce off the first
    /// solid the tree gives, as they do off a block ship: two trees of the same solids may spend the budget
    /// differently and give another solid first. For the second reason a body that could reach two solids in the
    /// tick is left out. Returns how far apart the worlds came, how many bodies were compared, how many of those
    /// were bounced and the most hit points a block lost.
    /// </summary>
    private static (float Apart, int Compared, int Contacts, float Damage) Loose(ref CollisionDraws draws, bool ore, World a, World b, Quaternion turn, int trials)
    {
        var design = a.Field.Designs[0];
        var solids = design.Colliders.Span;
        var origin = Content.Galaxy.CenterOf(new(0, 100, 0));
        var worst = 0f;
        var damage = 0f;
        int compared = 0, contacts = 0;
        Quaternion[] turns = [turn];
        for (var trial = 0; trial < trials; trial++)
        {
            var orientation = draws.Turn();
            var velocity = draws.Vector(1);
            var spin = draws.Vector(0.05f);
            Set(a, 0, origin, orientation, velocity, spin);
            Set(b, 0, origin, HullCollider.Compose(orientation, Quaternion.Conjugate(turn)), velocity, HullRotation.Rotate(spin, turn));
            ref readonly var solid = ref solids[draws.Below(solids.Length)];
            var size = draws.Below(Content.Cargo.Sizes.Length);
            var mass = draws.Between(120, 533);
            var half = ore ? new Vector3(OreChunks.Half(Content.Mining, mass)) : FreeContainers.Half(Content.Cargo, size);
            // Somewhere in the solid or just outside it, flying any way: about half of them close on it.
            var local = solid.Center + solid.Turn((solid.Half + half) * draws.Vector(1.1f));
            var facing = draws.Turn();
            var speed = draws.Direction() * draws.Between(1, 25);
            var position = origin + HullRotation.Rotate(local, orientation);
            foreach (var world in (ReadOnlySpan<World>)[a, b])
            {
                if (ore)
                {
                    var chunk = new OreChunk { Mass = mass, Grade = 0.8f, Position = position, Velocity = speed, Orientation = facing };
                    if (world.Chunks.Items.Length == 0) Assert.True(world.Chunks.Add(Content, chunk, out _));
                    else world.Chunks.At(0) = chunk with { Id = world.Chunks.At(0).Id };
                }
                else
                {
                    var container = new FreeContainer { Size = size, Resource = -1, Hull = Content.Cargo.Sizes[size].Hull, Position = position, Velocity = speed, Orientation = facing };
                    if (world.Cargo.Items.Length == 0) Assert.True(world.Cargo.Add(Content, container, out _));
                    else world.Cargo.At(0) = container with { Id = world.Cargo.At(0).Id };
                }
            }

            // Everything the body can come to in the tick: itself grown by the way it and the hull's solids go.
            var grown = half + new Vector3((speed.Length() + velocity.Length() + spin.Length() * (design.Flight.Radius + 1)) * HullSim.Dt + 0.05f);
            var near = 0;
            foreach (ref readonly var other in solids)
                if (BoxCollision.Contact<PartFrame>(other.Local(local - other.Center), grown,
                    HullCollider.Compose(Quaternion.Conjugate(other.Orientation), HullCollider.Compose(Quaternion.Conjugate(orientation), facing)), other.Half, out _, out _)) near++;
            if (near > 1) continue;

            a.Tick(trial);
            b.Tick(trial);
            compared++;
            var after = ore ? (a.Chunks.Items.Length > 0 ? a.Chunks.Items[0].Velocity : default) : a.Cargo.Items.Length > 0 ? a.Cargo.Items[0].Velocity : default;
            if ((after - speed).LengthSquared() > 1e-4f) contacts++;
            var apart = Apart(a, b, turns, ref damage);
            Assert.True(apart < 2e-3f, $"trial {trial}: {apart} apart");
            worst = Math.Max(worst, apart);
        }

        return (worst, compared, contacts, damage);
    }

    /// <summary>A block ship's solids are its blocks: one a block, in block order, never turned, wedges keeping their slant.</summary>
    [Fact]
    public void ABlockShipsSolidsAreItsBlocks()
    {
        var draws = new CollisionDraws(5);
        var design = CollisionRecordTests.Grow(ref draws, 30, 1, 40, 100, true);
        var solids = design.Colliders.Span;
        Assert.Equal(design.BlockCount, solids.Length);
        Assert.Equal(design.BlockCount, design.Collision.Owners);
        Assert.False(design.Collision.Oriented);
        for (var i = 0; i < solids.Length; i++)
        {
            Assert.Equal(new HullCollider(i, 0, design.BlockOffsets[i], design.BlockHalfExtents[i], Quaternion.Identity, design.Shapes[i]), solids[i]);
            Assert.Equal(i, design.Collision.Owner(i));
            Assert.Equal((i, i + 1), design.Collision.Of(i));
        }
    }

    /// <summary>
    /// A part ship's solids are its parts' hidden boxes, part by part and box by box, each where its part's pose
    /// puts it: at 15 degree steps, at odd angles, tilted, and behind a half turn.
    /// </summary>
    [Theory]
    [InlineData(0, 0, 0, 0)]
    [InlineData(15, 0, 0, 15)]
    [InlineData(45, 30, 0, 90)]
    [InlineData(90, 0, 345, 180)]
    [InlineData(180, 15, 15, 270)]
    [InlineData(17, 11, 343, 85)]
    [InlineData(233, 91, 7, 131)]
    [InlineData(359, 1, 359, 1)]
    public void APartShipsSolidsAreItsPartsBoxesWhereThePosesPutThem(int twist, int tiltX, int tiltY, int tiltZ)
    {
        var tree = Ship(twist, new(tiltX, tiltY, tiltZ));
        var solids = HullCollider.Expand(tree);
        Assert.Equal(tree.BoxCount, solids.Length);
        var next = 0;
        for (var part = 0; part < tree.Parts.Length; part++)
        {
            for (var box = 0; box < tree.Resolved[part].Definition.Boxes.Length; box++)
            {
                var solid = solids[next++];
                Assert.Equal((part, box), (solid.Owner, solid.Box));
                Assert.Equal(BlockShape.Box, solid.Shape);
                Assert.True(MathF.Abs(solid.Orientation.Length() - 1) < 1e-6f);
                var local = tree.Resolved[part].Box(box);
                var low = local.Min.Metres;
                var high = local.Max.Metres;
                Assert.Equal(new Vector3((float)((high.X - low.X) / 2), (float)((high.Y - low.Y) / 2), (float)((high.Z - low.Z) / 2)), solid.Half);
                for (var corner = 0; corner < 8; corner++)
                {
                    var exact = tree.Poses[part].Point(new((corner & 1) == 0 ? low.X : high.X, (corner & 2) == 0 ? low.Y : high.Y, (corner & 4) == 0 ? low.Z : high.Z));
                    var sign = new Vector3((corner & 1) == 0 ? -1 : 1, (corner & 2) == 0 ? -1 : 1, (corner & 4) == 0 ? -1 : 1);
                    var point = solid.Center + solid.Turn(solid.Half * sign);
                    Assert.True(Vector3.Distance(point, new((float)exact.X, (float)exact.Y, (float)exact.Z)) < 4e-6f);
                }
            }
        }
    }

    /// <summary>
    /// The quaternion made from a pose turns as the pose does, at every whole degree about each axis and at compound
    /// angles: the branch near a half turn included, where the trace alone would lose the axis.
    /// </summary>
    [Fact]
    public void ATurnMadeFromAPoseTurnsAsThePoseDoes()
    {
        var draws = new CollisionDraws(9);
        for (var n = 0; n < 360 * 3 + 4000; n++)
        {
            var angles = n < 360 ? new PartAngles(n, 0, 0) : n < 720 ? new PartAngles(0, n - 360, 0) : n < 1080 ? new PartAngles(0, 0, n - 720)
                : new PartAngles(draws.Below(360), draws.Below(360), draws.Below(24) * 15);
            var pose = PartPose.Frame(default, angles);
            var turn = HullCollider.TurnOf(pose);
            Assert.True(MathF.Abs(turn.Length() - 1) < 1e-6f);
            Assert.True(Vector3.Distance(HullRotation.Rotate(Vector3.UnitX, turn), new((float)pose.X.X, (float)pose.X.Y, (float)pose.X.Z)) < 1e-6f);
            Assert.True(Vector3.Distance(HullRotation.Rotate(Vector3.UnitY, turn), new((float)pose.Y.X, (float)pose.Y.Y, (float)pose.Y.Z)) < 1e-6f);
            Assert.True(Vector3.Distance(HullRotation.Rotate(Vector3.UnitZ, turn), new((float)pose.Z.X, (float)pose.Z.Y, (float)pose.Z.Z)) < 1e-6f);
        }
    }

    /// <summary>The overlap of two boxes on the fifteen axes, in doubles: negative when one of them separates the two.</summary>
    private static double Overlap(Vector3 between, Vector3 a, Quaternion turn, Vector3 b, out bool slender)
    {
        Span<double> q = [turn.X, turn.Y, turn.Z, turn.W];
        var scale = Math.Sqrt(q[0] * q[0] + q[1] * q[1] + q[2] * q[2] + q[3] * q[3]);
        double x = q[0] / scale, y = q[1] / scale, z = q[2] / scale, w = q[3] / scale;
        Span<double> axes =
        [
            1, 0, 0, 0, 1, 0, 0, 0, 1,
            1 - 2 * (y * y + z * z), 2 * (x * y + z * w), 2 * (x * z - y * w),
            2 * (x * y - z * w), 1 - 2 * (x * x + z * z), 2 * (y * z + x * w),
            2 * (x * z + y * w), 2 * (y * z - x * w), 1 - 2 * (x * x + y * y),
        ];
        var least = double.PositiveInfinity;
        slender = false;
        Span<double> axis = stackalloc double[3];
        for (var i = 0; i < 15; i++)
        {
            if (i < 6)
            {
                axes.Slice(i * 3, 3).CopyTo(axis);
            }
            else
            {
                var p = axes.Slice((i - 6) / 3 * 3, 3);
                var r = axes.Slice((3 + (i - 6) % 3) * 3, 3);
                axis[0] = p[1] * r[2] - p[2] * r[1];
                axis[1] = p[2] * r[0] - p[0] * r[2];
                axis[2] = p[0] * r[1] - p[1] * r[0];
            }

            var length = Math.Sqrt(axis[0] * axis[0] + axis[1] * axis[1] + axis[2] * axis[2]);
            // Two edges nearly in line give an axis of rounding noise; the single-precision test may or may not take it.
            if (length < 1e-3) { slender = true; continue; }
            for (var k = 0; k < 3; k++) axis[k] /= length;
            var radius = Math.Abs(axis[0]) * b.X + Math.Abs(axis[1]) * b.Y + Math.Abs(axis[2]) * b.Z;
            for (var k = 0; k < 3; k++)
                radius += a[k] * Math.Abs(axis[0] * axes[9 + k * 3] + axis[1] * axes[10 + k * 3] + axis[2] * axes[11 + k * 3]);
            least = Math.Min(least, radius - Math.Abs(between.X * axis[0] + between.Y * axis[1] + between.Z * axis[2]));
        }

        return least;
    }

    /// <summary>
    /// Two boxes turned any way against each other touch when they overlap and not when an axis separates them, by
    /// the depth the same axes give in doubles; and a push by the contact's own normal and depth parts them.
    /// </summary>
    [Fact]
    public void TurnedBoxesTouchWhenTheyOverlapAndTheContactPartsThem()
    {
        var draws = new CollisionDraws(21);
        int touching = 0, apart = 0;
        for (var n = 0; n < 40000; n++)
        {
            var a = new Vector3(draws.Between(0.05f, 6), draws.Between(0.05f, 6), draws.Between(0.05f, 6));
            var b = new Vector3(draws.Between(0.05f, 6), draws.Between(0.05f, 6), draws.Between(0.05f, 6));
            // Whole-degree turns as parts have them, and any turn at all as a flying hull has.
            var turn = n % 3 == 0 ? HullCollider.TurnOf(PartPose.Frame(default, new(draws.Below(24) * 15, draws.Below(24) * 15, draws.Below(360)))) : draws.Turn();
            var between = draws.Vector(1) * (a.Length() + b.Length()) * 0.8f;
            var exact = Overlap(between, a, turn, b, out var slender);
            var hit = BoxCollision.Contact<PartFrame>(between, a, turn, b, out var normal, out var depth);
            if (exact < -1e-4) Assert.False(hit);
            if (exact > 1e-4) Assert.True(hit);
            if (!hit) { apart++; continue; }
            touching++;
            Assert.True(MathF.Abs(normal.Length() - 1) < 1e-5f);
            Assert.True(Vector3.Dot(normal, between) >= -1e-4f);
            if (!slender) Assert.True(Math.Abs(depth - exact) < 1e-4, $"{depth} against {exact}");
            Assert.True(depth <= exact + 1e-4);
            // The normal points from the second box to the first: that way out, by the depth, they no longer overlap.
            Assert.True(Overlap(between + normal * (depth + 1e-3f), a, turn, b, out _) < 1e-4);
            Assert.False(BoxCollision.Contact<PartFrame>(between + normal * (depth + 1e-3f), a, turn, b, out _, out _));
        }

        Assert.True(touching > 5000 && apart > 5000, $"{touching} touching, {apart} apart");
    }

    /// <summary>
    /// The tree's bounds hold every turned solid: a query at any point of a solid, on its corners too, finds it, at
    /// every whole degree of twist. Rounded the wrong way, a corner would stand outside and a contact be missed.
    /// </summary>
    [Fact]
    public void TheTreeFindsATurnedSolidFromAnyPointOfIt()
    {
        var draws = new CollisionDraws(33);
        var all = new ulong[] { ulong.MaxValue };
        for (var angle = 0; angle < 360; angle++)
        {
            var tree = Ship(angle, new(draws.Below(360), draws.Below(360), draws.Below(360)));
            var collision = new BoxCollision(HullCollider.Expand(tree), true);
            for (var box = 0; box < collision.Boxes.Length; box++)
            {
                ref readonly var solid = ref collision.Boxes[box];
                for (var sample = 0; sample < 12; sample++)
                {
                    var local = sample < 8 ? BlockShapes.Corner(sample, solid.Half) : solid.Half * draws.Vector(1);
                    var point = solid.Center + solid.Turn(local);
                    var visits = 64;
                    var cursor = 0;
                    var found = false;
                    while (collision.Next(ref cursor, point, point, all, ref visits, out var id)) found |= id == box;
                    Assert.True(found, $"twist {angle}, solid {box}, sample {sample}");
                    Assert.True(point.Length() <= collision.Radius);
                }
            }
        }
    }

    /// <summary>
    /// A lost part takes every one of its solids out of the tree, and the packed state keeps its places whatever the
    /// tree's size: the tank that lies straight after the collision counts survives a loss and a prediction copy.
    /// </summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void ALostPartTakesAllItsSolidsAndThePackedStateKeepsItsPlaces(bool hitPoints, bool odd)
    {
        // Three or four parts, the last the two-box adapter: four or five solids, so both paddings are met.
        var parts = odd ? 4 : 3;
        var design = Carrier(parts, tank: true).WithColliders(Chain(parts, 15, true));
        Assert.Equal(parts + 1, design.Colliders.Length);
        using var source = new BlockStateStore();
        using var copy = new BlockStateStore();
        var original = source.Create(design, hitPoints);
        var target = copy.Create(design, hitPoints);
        source.TankLevels(original)[0] = 1.125;
        var nodes = (parts + 1) * 2 - 1;
        Assert.Equal(nodes, source.CollisionCounts(original).Length);
        Assert.Equal(parts + 1, source.CollisionCounts(original)[0]);
        Assert.Equal(1.125, source.Tanks(original)[0]);
        if (hitPoints) Assert.Equal(design.BlockHitPoints(parts - 1), source.HitPoints(original)[parts - 1]);

        Assert.True(source.Lose(original, parts - 1));
        Assert.Equal(parts - 1, source.CollisionCounts(original)[0]);
        Assert.Equal(1.125, source.Tanks(original)[0]);
        copy.CopyFrom(target, source, original);
        Assert.Equal(1.125, copy.Tanks(target)[0]);
        Assert.Equal(source.CollisionCounts(original).ToArray(), copy.CollisionCounts(target).ToArray());

        int cursor = 0, visits = 64, found = 0;
        while (design.Collision.Next(ref cursor, new(-100), new(100), copy.Alive(target), ref visits, out var id, copy.CollisionCounts(target)))
        {
            Assert.NotEqual(parts - 1, design.Collision.Owner(id));
            found++;
        }

        Assert.Equal(parts - 1, found);

        // The parts between go one by one; the tank's part is the last of them, and the fuel goes with it.
        for (var part = parts - 2; part >= 2; part--) Assert.True(source.Lose(original, part));
        Assert.Equal(2, source.CollisionCounts(original)[0]);
        Assert.Equal(1.125, source.Tanks(original)[0]);
        Assert.True(source.Lose(original, 1));
        Assert.Equal(1, source.CollisionCounts(original)[0]);
        Assert.Equal(0, source.Tanks(original)[0]);
    }

    /// <summary>
    /// A part ship whose solids are a block ship's own boxes, none turned, collides as that block ship does: against
    /// a rock, another hull of either kind, loose containers and ore chunks. Only the arithmetic of the turns differs,
    /// so the two stay within rounding of each other, damage included.
    /// </summary>
    [Theory]
    [InlineData("rock")]
    [InlineData("pair")]
    [InlineData("mixed")]
    [InlineData("cargo")]
    [InlineData("ore")]
    public void AnUnturnedPartShipCollidesAsTheBlockShipOfTheSameBoxes(string scenario)
    {
        Quaternion[] same = [Quaternion.Identity, Quaternion.Identity];
        var worst = 0f;
        var damage = 0f;
        int contacts = 0, compared = 0;
        for (var seed = 0; seed < 40; seed++)
        {
            var draws = new CollisionDraws(1000 + (ulong)seed);
            var hulls = scenario is "pair" or "mixed" ? 2 : 1;
            var blocks = new HullDesign[hulls];
            var parts = new HullDesign[hulls];
            var reach = 0f;
            for (var i = 0; i < hulls; i++)
            {
                // Loose bodies are compared where they can reach one box only, so their hulls are small; and they hit
                // too softly to show in the hit points of a block that cannot be lost.
                var loose = scenario is "cargo" or "ore";
                blocks[i] = CollisionRecordTests.Grow(ref draws, loose ? 1 + draws.Below(4) : 3 + draws.Below(24), loose ? 2 : 1, seed % 3 == 0 ? 30 : 0, loose ? 2000 : 1e6f, seed % 2 == 0);
                // In "mixed" the second hull stays a block ship in both worlds: a part ship against a block ship.
                parts[i] = scenario == "mixed" && i == 1 ? blocks[i] : blocks[i].WithColliders(blocks[i].Colliders.ToArray());
                reach = Math.Max(reach, blocks[i].Flight.Radius);
            }

            using var a = new World(blocks);
            using var b = new World(parts);
            if (scenario is "cargo" or "ore")
            {
                var (apart, bodies, seen, lost) = Loose(ref draws, scenario == "ore", a, b, Quaternion.Identity, 150);
                (worst, compared, contacts, damage) = (Math.Max(worst, apart), compared + bodies, contacts + seen, Math.Max(damage, lost));
            }
            else
            {
                var (apart, seen, lost) = Fly(ref draws, scenario == "rock", a, b, same, reach);
                Assert.True(apart < 2e-3f, $"seed {seed}: {apart} apart");
                (worst, contacts, damage) = (Math.Max(worst, apart), contacts + seen, Math.Max(damage, lost));
            }
        }

        output.WriteLine($"{scenario}: {contacts} contacts{(compared > 0 ? $" of {compared} bodies" : "")}, at most {worst:E2} apart, a block lost up to {damage:F1} hit points");
        Assert.True(contacts >= 20, $"Only {contacts} contacts.");
        // A loose body hurts a hull little, an ore chunk not at all: what it does to hit points is compared, not asked for.
        Assert.True(compared > 0 || damage > 50, "Nothing was damaged.");
    }

    /// <summary>
    /// Turning a part ship's solids one way and its hull the other puts every box where it was, so the ship
    /// collides as before, against a rock, a block ship, a part ship, containers and ore chunks: with parts at 15
    /// degree steps and at odd angles, a part of two boxes and parts tilted on a surface.
    /// </summary>
    [Theory]
    [InlineData("rock", 15, 0, 0, 90)]
    [InlineData("rock", 233, 91, 7, 131)]
    [InlineData("block", 45, 30, 0, 180)]
    [InlineData("block", 17, 11, 343, 85)]
    [InlineData("part", 90, 0, 345, 15)]
    [InlineData("part", 101, 59, 277, 3)]
    [InlineData("cargo", 30, 15, 15, 270)]
    [InlineData("cargo", 17, 11, 343, 85)]
    [InlineData("ore", 105, 0, 0, 45)]
    [InlineData("ore", 233, 91, 7, 131)]
    public void TurningTheSolidsOneWayAndTheHullTheOtherChangesNothing(string scenario, int twist, int tiltX, int tiltY, int tiltZ)
    {
        var carrier = Even(scenario is "cargo" or "ore" ? 5000 : 1e6f);
        var solids = HullCollider.Expand(Ship(twist, new(tiltX, tiltY, tiltZ)));
        var worst = 0f;
        var damage = 0f;
        int contacts = 0, compared = 0;
        for (var seed = 0; seed < 30; seed++)
        {
            var draws = new CollisionDraws(2000 + (ulong)seed);
            var turn = draws.Turn();
            var otherTurn = scenario == "part" ? draws.Turn() : Quaternion.Identity;
            var ship = carrier.WithColliders(solids);
            var block = CollisionRecordTests.Grow(ref draws, 12, 2, 20, 1e6f, true);
            var other = HullCollider.Expand(Ship((twist + 40) % 360, new(tiltY, tiltZ, tiltX)));
            HullDesign[] first = scenario switch { "block" => [ship, block], "part" => [ship, carrier.WithColliders(other)], _ => [ship] };
            HullDesign[] second = scenario switch
            {
                "block" => [carrier.WithColliders(Turned(solids, turn)), block],
                "part" => [carrier.WithColliders(Turned(solids, turn)), carrier.WithColliders(Turned(other, otherTurn))],
                _ => [carrier.WithColliders(Turned(solids, turn))],
            };
            using var a = new World(first);
            using var b = new World(second);
            if (scenario is "cargo" or "ore")
            {
                var (apart, bodies, seen, lost) = Loose(ref draws, scenario == "ore", a, b, turn, 200);
                (worst, compared, contacts, damage) = (Math.Max(worst, apart), compared + bodies, contacts + seen, Math.Max(damage, lost));
            }
            else
            {
                var (apart, seen, lost) = Fly(ref draws, scenario == "rock", a, b, [turn, otherTurn], ship.Flight.Radius);
                Assert.True(apart < 2e-3f, $"seed {seed}: {apart} apart");
                (worst, contacts, damage) = (Math.Max(worst, apart), contacts + seen, Math.Max(damage, lost));
            }
        }

        output.WriteLine($"{scenario} {twist}: {contacts} contacts{(compared > 0 ? $" of {compared} bodies" : "")}, at most {worst:E2} apart, a part lost up to {damage:F1} hit points");
        Assert.True(contacts >= 15, $"Only {contacts} contacts.");
        // A loose body hurts a hull little, an ore chunk not at all: what it does to hit points is compared, not asked for.
        Assert.True(compared > 0 || damage > 50, "Nothing was damaged.");
    }

    /// <summary>
    /// A contact names the part and the box: the wide second box of a twisted adapter touches first, whichever hull
    /// steps, against a block ship or another part ship, and only that part is hurt.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void AContactBetweenHullsNamesThePartAndTheBox(bool both, bool reverse)
    {
        var parts = Carrier(2).WithColliders(Chain(2, 15, true));
        var other = both ? Carrier(2).WithColliders(Chain(2, 17, true)) : Carrier(1);
        using var hulls = new HullStore(2);
        var field = new HullField(hulls, [parts, other]);
        hulls.Create(1, 0, parts, new(both ? 4.25 : 3.1, 0, 0));
        hulls.Create(2, 1, other, new(0, 0, both ? 0 : 1.75));
        var mine = reverse ? 1 : 0;
        hulls.State(mine).Velocity = Vector3.UnitX * (reverse ? 20 : -20);
        field.BeginRound();
        field.Step(mine, default);
        var scratch = field.Body(mine).Scratch!;
        Assert.True(scratch.ContactCount > 0);
        var contact = (reverse ? scratch.OtherContacts : scratch.OwnContacts)[0];
        Assert.Equal((1, 1), (contact.Block, contact.Box));
        // The point lies on that box, in its hull's frame.
        var box = parts.Colliders.Span[2];
        var local = box.Local(contact.Point - box.Center);
        Assert.True(MathF.Abs(local.X) <= box.Half.X + 1e-3f && MathF.Abs(local.Y) <= box.Half.Y + 1e-3f && MathF.Abs(local.Z) <= box.Half.Z + 1e-3f);
        Assert.Equal(parts.BlockHitPoints(0), hulls.BlockHp(0)[0]);
        Assert.True(hulls.BlockHp(0)[1] < parts.BlockHitPoints(1));
        Assert.True(hulls.State(0).Velocity.X > (reverse ? 0 : -20));
    }

    /// <summary>
    /// A rock contact names part and box too, and a part that touches with two of its boxes is still one part hurt:
    /// the damage is shared between the parts that touched, not between the boxes.
    /// </summary>
    [Fact]
    public void ARockContactNamesPartAndBoxAndSharesDamageBetweenParts()
    {
        var design = Carrier(2).WithColliders(Chain(2, 17, true));
        using var hulls = new HullStore(1);
        var field = new HullField(hulls, [design]);
        var rocks = Rocks.Value;
        hulls.Create(1, 0, design, Surface(rocks, Vector3.UnitX, out _));
        ref var state = ref hulls.State(0);
        state.Velocity = -Vector3.UnitX * 20;
        state.Shield = 0;
        state.ShieldOffline = true;
        var body = field.Body(0);
        var order = default(HullOrder);
        HullSim.Step(ref state, ref order, default, design.Flight, ref body, rocks);
        Assert.Equal(3, body.Contacts.Length);
        Assert.Contains(body.Contacts.ToArray(), c => c.Block == 0 && c.Box == 0);
        Assert.Contains(body.Contacts.ToArray(), c => c.Block == 1 && c.Box == 0);
        Assert.Contains(body.Contacts.ToArray(), c => c.Block == 1 && c.Box == 1);
        Assert.Equal(2, BlockSet.Count(body.Scratch!.Mine));
        Assert.True(hulls.BlockHp(0)[0] < design.BlockHitPoints(0));
        Assert.Equal(hulls.BlockHp(0)[0], hulls.BlockHp(0)[1]);
    }

    /// <summary>
    /// After a part ship has run into a rock it stands clear of it: no solid is left more than the contact's slack
    /// inside the surface, whatever the parts' angles.
    /// </summary>
    [Theory]
    [InlineData(15, 0, 0, 0)]
    [InlineData(17, 11, 343, 85)]
    [InlineData(233, 91, 7, 131)]
    public void APartShipIsPushedClearOfTheRockItHits(int twist, int tiltX, int tiltY, int tiltZ)
    {
        var design = Carrier(8, 1e6f).WithColliders(Ship(twist, new(tiltX, tiltY, tiltZ)));
        var rocks = Rocks.Value;
        var hit = 0;
        for (var seed = 0; seed < 24; seed++)
        {
            var draws = new CollisionDraws(3000 + (ulong)seed);
            using var world = new World(design);
            var outward = draws.Direction();
            var surface = Surface(rocks, outward, out var rock);
            Set(world, 0, surface + outward * (draws.Between(0.2f, 0.9f) * design.Flight.Radius), draws.Turn(), outward * -draws.Between(3, 25), default);
            var centre = rocks.Galaxy.CenterOf(default) + rock.LocalPosition;
            for (var tick = 0; tick < 12; tick++)
            {
                var before = world.Hulls.State(0).Velocity;
                world.Tick(tick, rocks);
                ref readonly var state = ref world.Hulls.State(0);
                if ((state.Velocity - before).LengthSquared() <= 1e-4f) continue;
                hit++;
                Assert.True(Vector3.Dot(state.Velocity, outward) > Vector3.Dot(before, outward));
                foreach (ref readonly var box in design.Colliders.Span)
                {
                    var arm = HullRotation.Rotate(box.Center, state.Orientation);
                    if (BoxCollision.Rock<PartFrame>(state.Position.RelativeTo(centre) + arm, box.Half, box.In(state.Orientation), rock, out _, out var depth, out _))
                        Assert.True(depth < 0.02f, $"seed {seed}, tick {tick}: part {box.Owner} box {box.Box} is {depth} m inside");
                }
            }
        }

        Assert.True(hit >= 12, $"Only {hit} hits.");
    }

    /// <summary>
    /// The tip of a long twisted chain is where its pose says, to well under a millimetre, and collides there: a
    /// block ship set against the far end touches the last part and no other.
    /// </summary>
    [Theory]
    [InlineData(64, 23)]
    [InlineData(200, 15)]
    public void ADeepChainsTipCollidesWhereItsPoseSaysItIs(int count, int twist)
    {
        var tree = Chain(count, twist, false);
        var design = Carrier(count).WithColliders(tree);
        var tip = design.Colliders.Span[^1];
        Assert.Equal((count - 1, 0), (tip.Owner, tip.Box));
        var box = tree.Resolved[count - 1].Box(0);
        var (low, high) = (box.Min.Metres, box.Max.Metres);
        var exact = tree.Poses[count - 1].Point(new((low.X + high.X) / 2, (low.Y + high.Y) / 2, (low.Z + high.Z) / 2));
        Assert.True(Vector3.Distance(tip.Center, new((float)exact.X, (float)exact.Y, (float)exact.Z)) < 1e-4f);
        Assert.True(tip.Center.Length() > count);

        var other = Carrier(1);
        using var hulls = new HullStore(2);
        var field = new HullField(hulls, [design, other]);
        hulls.Create(1, 0, design, default);
        // One block, two metres a side, a little way into the tip's far face.
        hulls.Create(2, 1, other, default(Double3) + tip.Center + new Vector3(0, 0, tip.Half.Z + 0.9f));
        hulls.State(1).Velocity = -Vector3.UnitZ * 10;
        field.BeginRound();
        field.Step(1, default);
        var scratch = field.Body(1).Scratch!;
        Assert.True(scratch.ContactCount > 0);
        for (var i = 0; i < scratch.ContactCount; i++)
            Assert.Equal((count - 1, 0), (scratch.OtherContacts[i].Block, scratch.OtherContacts[i].Box));
        Assert.True(hulls.State(1).Velocity.Z > -10);
        Assert.True(hulls.State(0).Velocity.Z < 0);
    }

    /// <summary>Loose bodies bounce off a turned face, clear of the smaller box beside it, and push the hull back.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LooseBodiesBounceOffATurnedFace(bool ore)
    {
        var design = Carrier(2).WithColliders(Chain(2, 17, true));
        var box = design.Colliders.Span[2];
        var normal = box.Turn(Vector3.UnitX);
        var origin = Content.Galaxy.CenterOf(new(0, 100, 0));
        using var hulls = new HullStore(1);
        var field = new HullField(hulls, [design]);
        hulls.Create(1, 0, design, origin);
        var rocks = new RockField(Content.Galaxy);
        var half = ore ? OreChunks.Half(Content.Mining, 400) : FreeContainers.Half(Content.Cargo, 0).X;
        var position = origin + box.Center + normal * (2 + half + 10 * HullSim.Dt - 0.05f);
        var velocity = -normal * 10;
        if (ore)
        {
            var chunks = new OreChunks();
            Assert.True(chunks.Add(Content, new OreChunk { Mass = 400, Grade = 1, Position = position, Velocity = velocity, Orientation = box.Orientation }, out _));
            new OreChunkSimulation(Content.Galaxy).Step(chunks, Content, field, rocks, 1);
            velocity = chunks.At(0).Velocity;
        }
        else
        {
            var cargo = new FreeContainers();
            Assert.True(cargo.Add(Content, new FreeContainer { Resource = -1, Hull = 50, Position = position, Velocity = velocity, Orientation = box.Orientation }, out _));
            new ContainerSimulation(Content.Galaxy).Step(cargo, Content, field, rocks, 1);
            velocity = cargo.At(0).Velocity;
        }

        Assert.True(Vector3.Dot(velocity, normal) > 0);
        Assert.True(Vector3.Dot(hulls.State(0).Velocity, normal) < 0);
    }

    /// <summary>
    /// Picking works on the same solids: a ray onto a corner of a turned box that an unturned one would not have
    /// names the solid, and through it the part and the box, in the editor's pick and the world's; a part masked out
    /// is not picked.
    /// </summary>
    [Fact]
    public void PickingATurnedSolidNamesItsPartAndBox()
    {
        var design = Carrier(16).WithColliders(Chain(16, 17, true));
        var boxes = design.Colliders;
        var box = boxes.Span[^1];
        var origin = box.Center + box.Turn(new(1.9f, 1.9f, 4));
        var ray = -Vector3.UnitZ;
        Assert.True(Math.Max(Math.Abs(origin.X), Math.Abs(origin.Y)) > 2);
        Assert.True(EditorGeometry.Pick(boxes.Span, origin, ray, default, out var index, out var side, out var t));
        Assert.Equal(16, index);
        Assert.Equal((15, 1), (boxes.Span[index].Owner, boxes.Span[index].Box));
        Assert.Equal(4, side);
        Assert.Equal(3.75f, t, 4);
        var hull = new PickHull(1, default, Quaternion.Identity, [], 1, new ulong[] { 1 << 15 }, design.Flight.Radius, Colliders: boxes);
        var hits = new PickHit[1];
        Assert.Equal(1, TargetPicking.Pick(ray, default(Double3) + origin, ray, 1000, [hull], [], hits));
        Assert.Equal(t, hits[0].Distance, 4);
        Assert.False(EditorGeometry.Pick(boxes.Span, origin, ray, new ulong[] { 1 << 15 }, out _, out _, out _));
        Assert.Equal(0, TargetPicking.Pick(ray, default(Double3) + origin, ray, 1000, [hull with { Mask = new ulong[] { 1 << 14 } }], [], hits));
    }

    /// <summary>
    /// What a contact of a ship of 256 solids costs and that it takes no memory, hull against hull and hull against
    /// rock. A plate of blocks, the same boxes as part solids, and those turned on a hull turned back lie in the
    /// same places, so their costs compare; a chain of tubes, straight and each twisted 17 degrees on the one
    /// before, is what a part ship looks like.
    /// </summary>
    [Theory]
    [InlineData(false, "plate of blocks")]
    [InlineData(false, "plate of parts")]
    [InlineData(false, "plate of parts, turned")]
    [InlineData(false, "chain of parts")]
    [InlineData(false, "chain of parts, twisted")]
    [InlineData(true, "plate of blocks")]
    [InlineData(true, "plate of parts")]
    [InlineData(true, "plate of parts, turned")]
    [InlineData(true, "chain of parts")]
    [InlineData(true, "chain of parts, twisted")]
    public void AContactOfAShipOfSomeHundredSolidsTakesNoMemory(bool rock, string kind)
    {
        var design = Carrier(256);
        var turn = Quaternion.Identity;
        if (kind == "plate of parts") design = design.WithColliders(design.Colliders.ToArray());
        if (kind == "plate of parts, turned")
        {
            turn = HullCollider.TurnOf(PartPose.Frame(default, new(37, 11, 73)));
            design = design.WithColliders(Turned(design.Colliders.Span, turn));
        }

        if (kind.StartsWith("chain")) design = design.WithColliders(Chain(256, kind.EndsWith("twisted") ? 17 : 0, false));
        Assert.Equal(256, design.Colliders.Length);
        var rocks = Rocks.Value;
        using var hulls = new HullStore(2);
        var field = new HullField(hulls, [design], authoritative: false);
        hulls.Create(1, 0, design, default);
        if (!rock) hulls.Create(2, 0, design, default);
        var start = HullState.Spawn(rock ? Surface(rocks, Vector3.UnitX, out _) + Vector3.UnitX * 0.6f : new(1.8, 0, 0), design.Flight);
        start.Orientation = Quaternion.Conjugate(turn);
        start.Velocity = new(-20, 0, 0);
        start.Shield = 0;
        start.ShieldOffline = true;
        var other = HullState.Spawn(default, design.Flight);
        other.Orientation = start.Orientation;
        void Step()
        {
            hulls.State(0) = start;
            if (!rock) hulls.State(1) = other;
            field.BeginRound();
            field.Step(0, default, rock ? rocks : null);
        }

        for (var i = 0; i < 40; i++) Step();
        Assert.NotEqual(start.Velocity, hulls.State(0).Velocity);
        var probe = new AllocationProbe();
        // The best of several batches: the machine is rarely idle, and the least time is the nearest to the cost.
        var best = double.MaxValue;
        for (var batch = 0; batch < 8; batch++)
        {
            var time = Stopwatch.StartNew();
            for (var i = 0; i < 25; i++)
                while (probe.Measuring()) Step();
            best = Math.Min(best, time.Elapsed.TotalMicroseconds / 25);
        }

        output.WriteLine($"COST {(rock ? "rock" : "hull")}, {kind}: {best:F1} us a step");
        Assert.Equal(0, probe.Bytes);
    }

    /// <summary>Loose containers and ore chunks against a ship of turned parts take no memory either.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LooseBodiesAgainstTurnedSolidsTakeNoMemory(bool ore)
    {
        var design = Carrier(8, 1e6f).WithColliders(Ship(17, new(11, 343, 85)));
        using var world = new World(design);
        var origin = Content.Galaxy.CenterOf(new(0, 100, 0));
        var draws = new CollisionDraws(77);
        var solids = design.Colliders.Span;
        // One body in or beside each solid, closing on it: every step is all contacts.
        for (var i = 0; i < solids.Length; i++)
        {
            var outward = solids[i].Turn(Vector3.UnitX);
            var position = origin + solids[i].Center + outward * (solids[i].Half.X * 0.9f);
            if (ore) Assert.True(world.Chunks.Add(Content, new OreChunk { Mass = 400, Grade = 0.8f, Position = position, Velocity = outward * -8, Orientation = draws.Turn() }, out _));
            else Assert.True(world.Cargo.Add(Content, new FreeContainer { Resource = -1, Hull = 50, Position = position, Velocity = outward * -8, Orientation = draws.Turn() }, out _));
        }

        var containers = world.Cargo.Items.ToArray();
        var chunks = world.Chunks.Items.ToArray();
        var bounced = 0;
        void Step()
        {
            Set(world, 0, origin, Quaternion.Identity, default, default);
            for (var i = 0; i < containers.Length; i++) world.Cargo.At(i) = containers[i];
            for (var i = 0; i < chunks.Length; i++) world.Chunks.At(i) = chunks[i];
            world.Tick(1);
            if (world.Hulls.State(0).Velocity != default && world.Cargo.Items.Length == containers.Length && world.Chunks.Items.Length == chunks.Length) bounced++;
        }

        for (var i = 0; i < 40; i++) Step();
        Assert.Equal(40, bounced);
        var probe = new AllocationProbe();
        for (var i = 0; i < 100; i++)
            while (probe.Measuring()) Step();
        Assert.Equal(0, probe.Bytes);
    }
}
