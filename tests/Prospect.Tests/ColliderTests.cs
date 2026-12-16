using System.Diagnostics;
using System.Numerics;
using Prospect.Client.World;
using Prospect.Game.World;
using Prospect.Game.World.RockEditing;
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
    private static HullDesign Even(float hull = 1e6f, float shield = 0)
    {
        var boxes = new DesignBox[8];
        for (var i = 0; i < 8; i++)
            boxes[i] = new(GridPoint.Quarters((i & 1) * 4 - 2, (i >> 1 & 1) * 4 - 2, (i >> 2 & 1) * 4 - 2), new(1, 1, 1),
                new BlockType { Id = "test", Name = "Hull", Core = i == 0, Mass = 10, Hull = hull, Shield = i == 0 ? shield : 0 });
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

    private static Double3 Surface(RockField rocks, Vector3 outward, out Asteroid rock) => Surface(rocks, outward, out rock, -1);

    /// <summary>
    /// The point of a rock's surface in a direction. With a <paramref name="pick"/> the rock is one of the sector's
    /// middling ones, another for each pick, and a field with edits gets a pit cut there: a scraped rock.
    /// </summary>
    private static Double3 Surface(RockField rocks, Vector3 outward, out Asteroid rock, int pick)
    {
        var sector = rocks.Sector(default);
        var index = -1;
        for (var round = 0; round < 2 && index < 0; round++)
        {
            // The first round counts the rocks to choose from, the second takes the one the pick falls on.
            var seen = 0;
            for (var i = 0; i < sector.AsteroidCount && index < 0; i++)
            {
                ref readonly var candidate = ref sector.Asteroids[i];
                if (pick < 0 ? candidate.Radius < 80 : candidate.Radius is < 30 or > 400 || !RockEditRules.Scrapable(candidate.Shape)) continue;
                if (pick < 0 || (round == 1 && seen == pick)) index = i;
                seen++;
            }

            Assert.True(seen > 0, "The sector has no such rock.");
            pick %= seen;
        }

        rock = sector.Asteroids[index];
        var radius = rock.Radius * AsteroidShape.RadiusAlong(rock.Shape, HullRotation.Unrotate(outward, rock.Rotation));
        if (pick >= 0 && rocks.Edits is not null) Assert.True(CollisionRecordTests.Cut(rocks, index, rock, outward, radius) > 0, "No pit was cut.");
        return rocks.Galaxy.CenterOf(default) + rock.LocalPosition + outward * radius;
    }

    /// <summary>A rock field of a test's own to cut pits into: the cuts stay with it.</summary>
    private static RockField Scraped() => new(Content.Galaxy.WithSeed(11)) { Edits = new RockEdits(Content.RockEdits) };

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
            Begin();
            for (var i = 0; i < Hulls.Slots; i++)
                Step(i, tick, rocks);
            Finish(tick);
        }

        /// <summary>Starts a tick; <see cref="Step"/> for every hull and <see cref="Finish"/> make up the rest of it.</summary>
        public void Begin()
        {
            Field.BeginRound();
            Impulses.Count = 0;
        }

        public void Step(int hull, long tick, RockField? rocks = null) => Field.Step(hull, default, rocks, tick, Impulses);

        public void Finish(long tick)
        {
            _containers.Step(Cargo, Content, Field, _empty, tick);
            _ore.Step(Chunks, Content, Field, _empty, tick);
        }

        public void Dispose() => Hulls.Dispose();
    }

    private static void Set(World world, int hull, Double3 position, Quaternion orientation, Vector3 velocity, Vector3 spin, bool shield = false)
    {
        ref var state = ref world.Hulls.State(hull);
        state.Position = position;
        state.Orientation = orientation;
        state.Velocity = velocity;
        state.AngularVelocity = spin;
        state.Shield = shield ? world.Hulls.Flight(hull).ShieldCapacity : 0;
        state.ShieldOffline = !shield;
        state.ShieldHit = default;
    }

    /// <summary>What a comparison saw happen: the most hit points a block lost and the most charge a shield gave.</summary>
    private struct Tally
    {
        public float Damage, Charge;
    }

    /// <summary>
    /// Two hulls' shields after the same hits: the same charge to a five-hundredth of what was taken, down or up
    /// alike, as many hits recorded and as strong to a step. Where a hit landed is kept an eighth-bit a hull radius
    /// fine, in the hull's own frame, so the two points are compared in metres, the second hull's solids being
    /// turned by <paramref name="turn"/>; a null turn leaves the place out.
    /// </summary>
    private static void SameShield(World a, World b, int i, Quaternion? turn, ref Tally tally)
    {
        ref readonly var x = ref a.Hulls.State(i);
        ref readonly var y = ref b.Hulls.State(i);
        var capacity = a.Hulls.Flight(i).ShieldCapacity;
        var taken = x.ShieldOffline ? capacity : capacity - x.Shield;
        Assert.Equal(x.ShieldOffline, y.ShieldOffline);
        Assert.True(MathF.Abs(x.Shield - y.Shield) <= capacity * 2.5e-7f + taken * 2e-3f, $"hull {i} has {x.Shield} of shield, the other {y.Shield}");
        Assert.Equal(x.ShieldHit.Serial, y.ShieldHit.Serial);
        Assert.True(Math.Abs(x.ShieldHit.Strength - y.ShieldHit.Strength) <= 1, $"hull {i}'s shield was hit {x.ShieldHit.Strength} hard, the other {y.ShieldHit.Strength}");
        tally.Charge = Math.Max(tally.Charge, taken);
        if (turn is not { } turned || x.ShieldHit.Strength == 0) return;
        float radius = a.Hulls.Flight(i).Radius, other = b.Hulls.Flight(i).Radius;
        var apart = (HullRotation.Rotate(x.ShieldHit.Point(radius), turned) - y.ShieldHit.Point(other)).Length();
        Assert.True(apart <= (radius + other) / 127f + 0.02f, $"hull {i}'s shield was hit {apart} m from where the other's was");
    }

    /// <summary>
    /// How far two worlds are apart, in metres and metres a second: hull <c>i</c> of <paramref name="b"/> carries the
    /// solids of <paramref name="a"/>'s turned by <c>turns[i]</c> and is itself turned back by it. The same blocks
    /// must be left, and each must have lost the same hit points, to a five-hundredth of the loss.
    /// </summary>
    private static float Apart(World a, World b, ReadOnlySpan<Quaternion> turns, ref Tally tally)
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
                tally.Damage = Math.Max(tally.Damage, lost);
            }

            SameShield(a, b, i, turns[i], ref tally);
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
    /// <remarks>
    /// With <paramref name="firstTouch"/> the hulls start without spin and the flight ends at the first step of a
    /// hull with a contact, which is compared by <see cref="Struck"/>: for two worlds that put the point of a contact at
    /// different places, and so agree only on what does not hang on it.
    /// </remarks>
    private static (float Apart, int Contacts, Tally Seen) Fly(ref CollisionDraws draws, RockField? rocks, World a, World b, ReadOnlySpan<Quaternion> turns, float reach,
        bool firstTouch = false, bool shield = false, int pick = -1)
    {
        var origin = Content.Galaxy.CenterOf(new(0, 100, 0));
        var outward = draws.Direction();
        if (rocks is not null) origin = Surface(rocks, outward, out _, pick) + outward * (draws.Between(0.1f, 0.8f) * reach);
        for (var i = 0; i < a.Hulls.Slots; i++)
        {
            var away = draws.Direction();
            var position = i == 0 ? origin : origin + away * (reach * draws.Between(0.5f, 1.4f));
            var velocity = i == 0 ? (rocks is null ? draws.Vector(2) : outward * -draws.Between(4, 30)) : away * -draws.Between(4, 30);
            var orientation = draws.Turn();
            var spin = draws.Vector(0.3f);
            if (firstTouch) spin = Vector3.Zero;
            Set(a, i, position, orientation, velocity, spin, shield);
            Set(b, i, position, HullCollider.Compose(orientation, Quaternion.Conjugate(turns[i])), velocity, HullRotation.Rotate(spin, turns[i]), shield);
        }

        var worst = 0f;
        var contacts = 0;
        var damage = new Tally();
        Span<Vector3> before = stackalloc Vector3[a.Hulls.Slots];
        Span<Vector3> beforeOther = stackalloc Vector3[a.Hulls.Slots];
        for (var tick = 0; tick < 10; tick++)
        {
            if (firstTouch)
            {
                // Hull by hull, so that the first contact is seen before a second one can follow from it.
                a.Begin();
                b.Begin();
                for (var hull = 0; hull < before.Length; hull++)
                {
                    for (var i = 0; i < before.Length; i++) (before[i], beforeOther[i]) = (a.Hulls.State(i).Velocity, b.Hulls.State(i).Velocity);
                    a.Step(hull, tick, rocks);
                    b.Step(hull, tick, rocks);
                    var struck = 0;
                    for (var i = 0; i < before.Length; i++)
                        if ((a.Hulls.State(i).Velocity - before[i]).LengthSquared() > 1e-4f) struck++;
                    if (struck == 0) continue;
                    Struck(a, b, hull, before, beforeOther, ref damage);
                    return (worst, contacts + struck, damage);
                }

                a.Finish(tick);
                b.Finish(tick);
            }
            else
            {
                for (var i = 0; i < before.Length; i++) before[i] = a.Hulls.State(i).Velocity;
                a.Tick(tick, rocks);
                b.Tick(tick, rocks);
                for (var i = 0; i < before.Length; i++)
                    if ((a.Hulls.State(i).Velocity - before[i]).LengthSquared() > 1e-4f) contacts++;
            }

            worst = Math.Max(worst, Apart(a, b, turns, ref damage));
        }

        return (worst, contacts, damage);
    }

    /// <summary>
    /// The step of a first contact in two worlds that agree on everything but the point the hulls touched at: hulls
    /// without spin close at the same speed wherever they touch, so the same blocks are left, each lost the same hit
    /// points, every hull was pushed the same way and the hull that stepped stands in the same place. How hard they
    /// were pushed and how they turn hangs on the point, and is not compared.
    /// </summary>
    private static void Struck(World a, World b, int stepped, ReadOnlySpan<Vector3> before, ReadOnlySpan<Vector3> beforeOther, ref Tally tally)
    {
        Assert.True(a.Hulls.State(stepped).Position.RelativeTo(b.Hulls.State(stepped).Position).Length() < 2e-3f, "The hull that stepped stands elsewhere.");
        for (var i = 0; i < a.Hulls.Slots; i++)
        {
            var pushed = a.Hulls.State(i).Velocity - before[i];
            var other = b.Hulls.State(i).Velocity - beforeOther[i];
            Assert.True(pushed.LengthSquared() > 1e-4f == other.LengthSquared() > 1e-4f, $"hull {i} was struck in one world only");
            if (pushed.LengthSquared() > 1e-4f)
                Assert.True(Vector3.Dot(Vector3.Normalize(pushed), Vector3.Normalize(other)) > 0.9999f, $"hull {i} was pushed along {pushed} and along {other}");
            Assert.Equal(a.Hulls.Blocks(i).ToArray(), b.Hulls.Blocks(i).ToArray());
            var design = a.Field.Designs[a.Hulls.Info(i).Design];
            for (var block = 0; block < a.Hulls.BlockHp(i).Length; block++)
            {
                var full = design.BlockHitPoints(block);
                var lost = full - a.Hulls.BlockHp(i)[block];
                var differs = MathF.Abs(a.Hulls.BlockHp(i)[block] - b.Hulls.BlockHp(i)[block]);
                Assert.True(differs <= full * 2.5e-7f + lost * 2e-3f, $"hull {i} block {block} lost {lost}, the other {differs} more or less");
                tally.Damage = Math.Max(tally.Damage, lost);
            }

            // Where the shield was hit hangs on the point too.
            SameShield(a, b, i, null, ref tally);
        }
    }

    /// <summary>
    /// One loose body, a container or an ore chunk, set at a solid of the hull in two worlds alike, and one tick of
    /// both. One body and one tick, because loose bodies share a budget of tree nodes a tick and bounce off the first
    /// solid the tree gives, as they do off a block ship: two trees of the same solids may spend the budget
    /// differently and give another solid first. For the second reason a body that could reach two solids in the
    /// tick is left out. Returns how far apart the worlds came, how many bodies were compared, how many of those
    /// were bounced and the most hit points a block lost.
    /// </summary>
    private static (float Apart, int Compared, int Contacts, Tally Seen) Loose(ref CollisionDraws draws, bool ore, World a, World b, Quaternion turn, int trials, bool shield = false)
    {
        var design = a.Field.Designs[0];
        var solids = design.Colliders.Span;
        var origin = Content.Galaxy.CenterOf(new(0, 100, 0));
        var worst = 0f;
        var damage = new Tally();
        int compared = 0, contacts = 0;
        Quaternion[] turns = [turn];
        for (var trial = 0; trial < trials; trial++)
        {
            var orientation = draws.Turn();
            var velocity = draws.Vector(1);
            var spin = draws.Vector(0.05f);
            Set(a, 0, origin, orientation, velocity, spin, shield);
            Set(b, 0, origin, HullCollider.Compose(orientation, Quaternion.Conjugate(turn)), velocity, HullRotation.Rotate(spin, turn), shield);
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
    /// a rock, loose containers and ore chunks. Only the arithmetic of the turns differs, so the two stay within
    /// rounding of each other, damage included. Against another hull the two differ on purpose: block ships put the
    /// point of a contact midway between two boxes' middles, part ships on the overlap. There the same pairs touch,
    /// push the same way and do the same damage at the first contact, and nothing after it is compared.
    /// <para>
    /// A scraped rock is left to <see cref="TurningTheSolidsOneWayAndTheHullTheOtherChangesNothing"/>. The two
    /// kinds turn a point into the rock's frame with different arithmetic, whose rounding grows with the rock's
    /// size, and in a pit that is enough for a corner to take a wall in one world and the facet above it in the
    /// other. Tried here, 38 flights of 40 stayed within rounding and two parted by metres
    /// after six contacts; with one arithmetic for both kinds they agreed again. Two part ships share theirs.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("rock")]
    [InlineData("pair")]
    [InlineData("mixed")]
    [InlineData("cargo")]
    [InlineData("ore")]
    [InlineData("rock shield")]
    [InlineData("pair shield")]
    [InlineData("mixed shield")]
    [InlineData("cargo shield")]
    public void AnUnturnedPartShipCollidesAsTheBlockShipOfTheSameBoxes(string scenario)
    {
        // The first word is what the ship runs into; "shield" gives the hulls emitters and starts them with the
        // shield up.
        var kind = scenario.Split(' ')[0];
        var shield = scenario.Contains("shield");
        Quaternion[] same = [Quaternion.Identity, Quaternion.Identity];
        var worst = 0f;
        var tally = new Tally();
        int contacts = 0, compared = 0;
        for (var seed = 0; seed < 40; seed++)
        {
            var draws = new CollisionDraws(1000 + (ulong)seed);
            var hulls = kind is "pair" or "mixed" ? 2 : 1;
            var blocks = new HullDesign[hulls];
            var parts = new HullDesign[hulls];
            var reach = 0f;
            var loose = kind is "cargo" or "ore";
            for (var i = 0; i < hulls; i++)
            {
                // Loose bodies are compared where they can reach one box only, so their hulls are small; and they hit
                // too softly to show in the hit points of a block that cannot be lost.
                blocks[i] = CollisionRecordTests.Grow(ref draws, loose ? 1 + draws.Below(4) : 3 + draws.Below(24), loose ? 2 : 1, seed % 3 == 0 ? 30 : 0, loose ? 2000 : 1e6f, seed % 2 == 0,
                    shield ? loose ? 40 : 300 : 0);
                // In "mixed" the second hull stays a block ship in both worlds: a part ship against a block ship.
                parts[i] = kind == "mixed" && i == 1 ? blocks[i] : blocks[i].WithColliders(blocks[i].Colliders.ToArray());
                reach = Math.Max(reach, blocks[i].Flight.Radius);
            }

            using var a = new World(blocks);
            using var b = new World(parts);
            if (loose)
            {
                var (apart, bodies, seen, lost) = Loose(ref draws, kind == "ore", a, b, Quaternion.Identity, 150, shield);
                (worst, compared, contacts) = (Math.Max(worst, apart), compared + bodies, contacts + seen);
                (tally.Damage, tally.Charge) = (Math.Max(tally.Damage, lost.Damage), Math.Max(tally.Charge, lost.Charge));
            }
            else
            {
                var (apart, seen, lost) = Fly(ref draws, kind == "rock" ? Rocks.Value : null, a, b, same, reach, kind != "rock", shield);
                Assert.True(apart < 2e-3f, $"seed {seed}: {apart} apart");
                (worst, contacts) = (Math.Max(worst, apart), contacts + seen);
                (tally.Damage, tally.Charge) = (Math.Max(tally.Damage, lost.Damage), Math.Max(tally.Charge, lost.Charge));
            }
        }

        output.WriteLine($"{scenario}: {contacts} contacts{(compared > 0 ? $" of {compared} bodies" : "")}, at most {worst:E2} apart, a block lost up to {tally.Damage:F1} hit points, a shield up to {tally.Charge:F1}");
        Assert.True(contacts >= 20, $"Only {contacts} contacts.");
        // A loose body hurts a hull little, an ore chunk not at all, and a shield may take every hit: what they do to
        // hit points is compared, not asked for.
        Assert.True(compared > 0 || shield || tally.Damage > 50, "Nothing was damaged.");
        Assert.True(!shield || tally.Charge > 0.1f, "No shield took a hit.");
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
    [InlineData("rock shield", 15, 0, 0, 90)]
    [InlineData("rock cut", 233, 91, 7, 131)]
    [InlineData("rock cut shield", 17, 11, 343, 85)]
    [InlineData("block shield", 17, 11, 343, 85)]
    [InlineData("part shield", 101, 59, 277, 3)]
    [InlineData("cargo shield", 30, 15, 15, 270)]
    public void TurningTheSolidsOneWayAndTheHullTheOtherChangesNothing(string scenario, int twist, int tiltX, int tiltY, int tiltZ)
    {
        // As in the unturned comparison: what the ship runs into, then "shield" for a shield that is up and "cut" for
        // a rock with a pit scraped into it where the ship comes down.
        var kind = scenario.Split(' ')[0];
        var shield = scenario.Contains("shield");
        var scraped = scenario.Contains("cut") ? Scraped() : null;
        var loose = kind is "cargo" or "ore";
        var carrier = Even(loose ? 5000 : 1e6f, shield ? loose ? 60 : 1500 : 0);
        var solids = HullCollider.Expand(Ship(twist, new(tiltX, tiltY, tiltZ)));
        var worst = 0f;
        var tally = new Tally();
        int contacts = 0, compared = 0;
        for (var seed = 0; seed < 30; seed++)
        {
            var draws = new CollisionDraws(2000 + (ulong)seed);
            var turn = draws.Turn();
            var otherTurn = kind == "part" ? draws.Turn() : Quaternion.Identity;
            var ship = carrier.WithColliders(solids);
            var block = CollisionRecordTests.Grow(ref draws, 12, 2, 20, 1e6f, true, shield ? 500 : 0);
            var other = HullCollider.Expand(Ship((twist + 40) % 360, new(tiltY, tiltZ, tiltX)));
            HullDesign[] first = kind switch { "block" => [ship, block], "part" => [ship, carrier.WithColliders(other)], _ => [ship] };
            HullDesign[] second = kind switch
            {
                "block" => [carrier.WithColliders(Turned(solids, turn)), block],
                "part" => [carrier.WithColliders(Turned(solids, turn)), carrier.WithColliders(Turned(other, otherTurn))],
                _ => [carrier.WithColliders(Turned(solids, turn))],
            };
            using var a = new World(first);
            using var b = new World(second);
            if (loose)
            {
                var (apart, bodies, seen, lost) = Loose(ref draws, kind == "ore", a, b, turn, 200, shield);
                (worst, compared, contacts) = (Math.Max(worst, apart), compared + bodies, contacts + seen);
                (tally.Damage, tally.Charge) = (Math.Max(tally.Damage, lost.Damage), Math.Max(tally.Charge, lost.Charge));
            }
            else
            {
                var (apart, seen, lost) = Fly(ref draws, kind == "rock" ? scraped ?? Rocks.Value : null, a, b, [turn, otherTurn], ship.Flight.Radius, false, shield, scraped is null ? -1 : seed);
                Assert.True(apart < 2e-3f, $"seed {seed}: {apart} apart");
                (worst, contacts) = (Math.Max(worst, apart), contacts + seen);
                (tally.Damage, tally.Charge) = (Math.Max(tally.Damage, lost.Damage), Math.Max(tally.Charge, lost.Charge));
            }
        }

        output.WriteLine($"{scenario} {twist}: {contacts} contacts{(compared > 0 ? $" of {compared} bodies" : "")}, at most {worst:E2} apart, a part lost up to {tally.Damage:F1} hit points, a shield up to {tally.Charge:F1}");
        Assert.True(contacts >= 15, $"Only {contacts} contacts.");
        // A loose body hurts a hull little, an ore chunk not at all, and a shield may take every hit: what they do to
        // hit points is compared, not asked for.
        Assert.True(compared > 0 || shield || tally.Damage > 50, "Nothing was damaged.");
        Assert.True(!shield || tally.Charge > 0.1f, "No shield took a hit.");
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
    /// A part ship of more solids than a contact may test is pushed clear of a rock by the solids that are in it,
    /// wherever they stand in the ship's order: two pads, the last two solids of three thousand, set into a rock
    /// some fifty degrees apart. The push that follows the averaged direction leaves a pad a little inside; the
    /// pass that corrects what is left must find it, and it went through the solids in order until its tests ran out.
    /// </summary>
    [Fact]
    public void AShipOfThousandsOfSolidsIsPushedClearOfTheRockItsLastSolidsAreIn()
    {
        const int count = 3000;
        var rocks = Rocks.Value;
        var up = Vector3.Normalize(new Vector3(0.2f, 1, 0.1f));
        var side = Vector3.Normalize(Vector3.Cross(up, Vector3.UnitZ));
        Surface(rocks, up, out var rock, 0);
        var centre = rocks.Galaxy.CenterOf(default) + rock.LocalPosition;
        var origin = centre + up * (rock.Radius * 1.5f);
        var solids = new HullCollider[count];
        // A block of small solids well clear of the rock, then the two pads, each half in the rock.
        for (var i = 0; i < count - 2; i++)
            solids[i] = new(i, 0, new Vector3(i % 15 - 7, i / 15 % 15 - 7, i / 225 - 7), new(0.5f), Quaternion.Identity, BlockShape.Box);
        for (var i = 0; i < 2; i++)
        {
            var outward = Vector3.Normalize(up * 0.9f + side * (i == 0 ? 0.43f : -0.43f));
            var draws = new CollisionDraws(40 + (ulong)i);
            solids[count - 2 + i] = new(count - 2 + i, 0, Surface(rocks, outward, out _, 0).RelativeTo(origin), new(1), draws.Turn(), BlockShape.Box);
        }

        var design = Carrier(count, 1e6f).WithColliders(solids);
        Assert.True(count > design.CollisionRules.CollisionBoxTests);
        using var world = new World(design);
        Set(world, 0, origin, Quaternion.Identity, up * -3, default);
        var pads = design.Colliders.Span[(count - 2)..];
        Span<Vector3> normals = stackalloc Vector3[2];
        for (var i = 0; i < 2; i++)
        {
            Assert.True(BoxCollision.Rock<PartFrame>(origin.RelativeTo(centre) + pads[i].Center, pads[i].Half, pads[i].Orientation, rock, out normals[i], out var depth, out _));
            Assert.True(depth > 0.3f, $"Pad {i} starts only {depth} m in.");
        }

        // The two are pushed out different ways, so one push along the average cannot clear both; and not against
        // each other, where a hull is clamped on the rock and comes free only slowly.
        Assert.True(Vector3.Dot(normals[0], normals[1]) is < 0.9f and > 0, $"The pads are pushed along {normals[0]} and {normals[1]}.");
        world.Tick(0, rocks);
        ref readonly var state = ref world.Hulls.State(0);
        // A push that far from the middle mostly turns the hull.
        Assert.True(state.AngularVelocity.LengthSquared() > 0 && state.Velocity != up * -3, "The rock was not struck.");
        for (var i = 0; i < 2; i++)
            if (BoxCollision.Rock<PartFrame>(state.Position.RelativeTo(centre) + pads[i].Center, pads[i].Half, pads[i].Orientation, rock, out _, out var depth, out _))
                Assert.True(depth < 0.02f, $"Pad {i} is left {depth} m inside.");
    }

    /// <summary>
    /// The way out of a rock does not live on what the search before it left over. Given just the looks at the tree
    /// that the bounce's search needs to find both of two pads set in a rock, that search used them all and none was
    /// left to find the pads again: the hull stayed in the rock. Each pass of the way out now has the rules' looks to
    /// itself, and frees the hull as it does with looks to spare.
    /// </summary>
    [Fact]
    public void TheWayOutOfARockHasItsOwnLooksAtTheTree()
    {
        const int count = 60;
        var rocks = Rocks.Value;
        var up = Vector3.Normalize(new Vector3(0.2f, 1, 0.1f));
        var side = Vector3.Normalize(Vector3.Cross(up, Vector3.UnitZ));
        Surface(rocks, up, out var rock, 0);
        var centre = rocks.Galaxy.CenterOf(default) + rock.LocalPosition;
        var origin = centre + up * (rock.Radius * 1.5f);
        var solids = new HullCollider[count];
        // Small solids about the pivot, then the two pads, each half in the rock.
        for (var i = 0; i < count - 2; i++)
            solids[i] = new(i, 0, new Vector3(i % 8 - 3.5f, i / 8 - 3.5f, 0) * 1.5f, new(0.5f), Quaternion.Identity, BlockShape.Box);
        for (var i = 0; i < 2; i++)
        {
            var outward = Vector3.Normalize(up * 0.9f + side * (i == 0 ? 0.43f : -0.43f));
            var draws = new CollisionDraws(40 + (ulong)i);
            solids[count - 2 + i] = new(count - 2 + i, 0, Surface(rocks, outward, out _, 0).RelativeTo(origin), new(1), draws.Turn(), BlockShape.Box);
        }

        var boxes = Enumerable.Range(0, count).Select(i => new DesignBox(new(0, i % 16 * 2, i / 16 * 2),
            new(2, 2, 2), new BlockType { Id = "test", Name = "Hull", Core = i == 0, Mass = 10, Hull = 1e6f })).ToArray();
        var least = 0;
        for (var looks = 1; looks <= 4 * count; looks++)
        {
            var design = HullDesign.Of(new BoxDesign("Carrier", 1, boxes, Content.Blocks.Limits, "test"), Content.Rules with { CollisionTreeVisits = looks }).WithColliders(solids);
            using var hulls = new HullStore(1);
            var field = new HullField(hulls, [design]);
            hulls.Create(1, 0, design, origin);
            ref var state = ref hulls.State(0);
            (state.Velocity, state.Shield, state.ShieldOffline) = (up * -3, 0, true);
            var body = field.Body(0);
            var order = default(HullOrder);
            HullSim.Step(ref state, ref order, default, design.Flight, ref body, rocks);
            // The fewest looks with which the bounce's search finds both pads, and then every count from there on.
            if (body.Contacts.Length < 2) continue;
            if (least == 0) least = looks;
            var pads = design.Colliders.Span[(count - 2)..];
            for (var i = 0; i < 2; i++)
                if (BoxCollision.Rock<PartFrame>(state.Position.RelativeTo(centre) + pads[i].Center, pads[i].Half, pads[i].Orientation, rock, out _, out var depth, out _))
                    Assert.True(depth < 0.02f, $"With {looks} looks, {looks - least} more than the search needs, pad {i} is left {depth} m inside.");
        }

        Assert.True(least is > 2 and < 2 * count, $"Both pads were found with {least} looks.");
    }

    /// <summary>
    /// The point two turned boxes touch at lies in both of them: within each one's faces, grown by no more than
    /// the depth of the contact and a rounding.
    /// </summary>
    [Fact]
    public void ThePointTwoBoxesTouchAtLiesInBoth()
    {
        var draws = new CollisionDraws(91);
        var touching = 0;
        for (var i = 0; i < 4000; i++)
        {
            var a = new Vector3(draws.Between(0.05f, 3), draws.Between(0.05f, 3), draws.Between(0.05f, 3));
            var b = new Vector3(draws.Between(0.05f, 3), draws.Between(0.05f, 3), draws.Between(0.05f, 3));
            var turn = draws.Turn();
            var between = draws.Vector(1) * (a + b);
            HullRotation.Axes(turn, out var x, out var y, out var z);
            if (!BoxCollision.Contact(between, a, x, y, z, b, out _, out var depth)) continue;
            touching++;
            var point = BoxCollision.Overlap(between, a, x, y, z, b);
            var slack = depth + 1e-4f;
            Assert.True(MathF.Abs(point.X) <= b.X + slack && MathF.Abs(point.Y) <= b.Y + slack && MathF.Abs(point.Z) <= b.Z + slack, $"pair {i}: {point} is outside the second box {b}");
            var own = point - between;
            Assert.True(MathF.Abs(Vector3.Dot(own, x)) <= a.X + slack && MathF.Abs(Vector3.Dot(own, y)) <= a.Y + slack && MathF.Abs(Vector3.Dot(own, z)) <= a.Z + slack,
                $"pair {i}: {point} is outside the first box");
        }

        Assert.True(touching > 500, $"Only {touching} pairs touched.");

        // Face on, a small box a quarter of a metre into a large one's side: in the slab they share, at the middle of
        // the small one's face. And as good as there when the two end flush on one side, where a face lies on a
        // face, whichever of the two is given first: the short edges across the slab count on one side only.
        var middle = BoxCollision.Overlap(new(2.75f, 0.5f, -1), new(1), Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, new(2, 4, 4));
        Assert.True(middle.X is >= 1.75f and <= 2 && MathF.Abs(middle.Y - 0.5f) < 1e-4f && MathF.Abs(middle.Z + 1) < 1e-4f, $"{middle}");
        var flush = BoxCollision.Overlap(new(2.75f, 0.5f, 3), new(1), Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, new(2, 4, 4));
        Assert.True(flush.X is >= 1.75f and <= 2 && MathF.Abs(flush.Y - 0.5f) < 1e-4f && MathF.Abs(flush.Z - 3) < 0.1f, $"{flush}");
        var back = BoxCollision.Overlap(new(-2.75f, -0.5f, -3), new(2, 4, 4), Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, new(1));
        Assert.True(back.X is >= -1 and <= -0.75f && MathF.Abs(back.Y) < 1e-4f && MathF.Abs(back.Z) < 0.1f, $"{back}");
    }

    /// <summary>How far a point lies outside a solid, in the solid's own axes: nothing inside it, a wedge's slant counted.</summary>
    private static float Outside(BlockShape shape, Vector3 half, Vector3 point) => Vector3.Distance(point, BlockShapes.Closest(shape, half, point));

    /// <summary>
    /// A graze is said to be where it is. A wide plate laid on the corner edge of a long box, five hundredths of a
    /// millimetre in: no edge of the plate is near, and the box's edge is in the plate by less than the room rounding
    /// is given, so neither counted. The point was then the plate's nearest the box's middle, ten metres from the
    /// touch and seven outside the box.
    /// </summary>
    [Fact]
    public void AGrazeOnAWideFaceIsSaidToBeWhereItIs()
    {
        var a = new Vector3(10, 10, 1);
        var b = new Vector3(1, 1, 20);
        HullRotation.Axes(Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 4)), out var x, out var y, out var z);
        var between = new Vector3(1, 0, 20) + z * (1 - 5e-5f);
        Assert.True(BoxCollision.Contact(between, a, x, y, z, b, out _, out var depth));
        Assert.True(depth is > 1e-5f and < 1e-4f, $"The plate is {depth} m in.");
        var point = BoxCollision.Overlap(between, a, x, y, z, b);
        Assert.True(MathF.Abs(point.X - 1) < 1e-3f && MathF.Abs(point.Y) < 1e-3f && MathF.Abs(point.Z - 20) < 1e-3f, $"The graze is said to be at {point}.");

        // The last resort, which nothing above reaches: between the two solids' nearest points, and so at the touch too.
        var nearest = BoxCollision.Nearest(between, a, x, y, z, b, BlockShape.Box, BlockShape.Box);
        Assert.True(MathF.Abs(nearest.X - 1) < 1e-3f && MathF.Abs(nearest.Y) < 1e-3f && MathF.Abs(nearest.Z - 20) < 1e-3f, $"The nearest points meet at {nearest}.");
    }

    /// <summary>
    /// The point of a contact lies in both solids, grown by no more than the depth of the contact and the room
    /// rounding is given, whatever the solids: cubes, rods and plates up to thirty metres long, some thinner than
    /// that room, wedges among them, and half of the pairs drawn apart until only a graze is left, down to the
    /// least depth that counts as a touch.
    /// </summary>
    [Fact]
    public void ThePointOfContactLiesInBothSolidsHoweverTheyGraze()
    {
        var draws = new CollisionDraws(417);
        int touching = 0, grazing = 0, slanted = 0, thin = 0;
        var worst = 0f;
        for (var i = 0; i < 200000; i++)
        {
            var a = Size(ref draws);
            var b = Size(ref draws);
            var shapeA = draws.Below(5) == 0 ? (BlockShape)(1 + draws.Below(12)) : BlockShape.Box;
            var shapeB = draws.Below(5) == 0 ? (BlockShape)(1 + draws.Below(12)) : BlockShape.Box;
            // Whole quarter turns, where edges run along faces, whole degrees as parts have them, and any turn at all.
            var turn = (i % 4) switch
            {
                0 => HullCollider.TurnOf(PartPose.Frame(default, new(draws.Below(4) * 90, draws.Below(4) * 90, draws.Below(4) * 90))),
                1 => HullCollider.TurnOf(PartPose.Frame(default, new(draws.Below(24) * 15, draws.Below(24) * 15, draws.Below(360)))),
                _ => draws.Turn(),
            };
            HullRotation.Axes(turn, out var x, out var y, out var z);
            var reach = Vector3.Abs(x) * a.X + Vector3.Abs(y) * a.Y + Vector3.Abs(z) * a.Z + b;
            var between = draws.Vector(1) * reach;
            if (!BoxCollision.Contact<PartFrame>(between, a, turn, b, shapeA, shapeB, out var normal, out var depth)) continue;
            var graze = i % 2 == 0;
            if (graze)
            {
                // Back along the way out until a little is left: from the least that touches to past the room for rounding.
                var room = 2e-6f * (MathF.Abs(between.X) + MathF.Abs(between.Y) + MathF.Abs(between.Z) + a.X + a.Y + a.Z + b.X + b.Y + b.Z) + 1e-6f;
                between += normal * (depth - draws.Between(1.1e-5f, Math.Max(3e-5f, 2 * room)));
                if (!BoxCollision.Contact<PartFrame>(between, a, turn, b, shapeA, shapeB, out _, out depth)) continue;
                grazing++;
            }

            touching++;
            if (shapeA != BlockShape.Box || shapeB != BlockShape.Box) slanted++;
            var slack = 2e-6f * (MathF.Abs(between.X) + MathF.Abs(between.Y) + MathF.Abs(between.Z) + a.X + a.Y + a.Z + b.X + b.Y + b.Z) + 1e-6f;
            if (Math.Min(Math.Min(a.X, a.Y), a.Z) < slack || Math.Min(Math.Min(b.X, b.Y), b.Z) < slack) thin++;
            var point = BoxCollision.Overlap(between, a, x, y, z, b, shapeA, shapeB);
            var tolerance = depth + 2 * slack + 1e-5f;
            var own = point - between;
            var outside = Math.Max(Outside(shapeB, b, point), Outside(shapeA, a, new(Vector3.Dot(own, x), Vector3.Dot(own, y), Vector3.Dot(own, z))));
            Assert.True(outside <= tolerance, $"pair {i}: {point} lies {outside} m outside a solid, the contact {depth} m deep; {a} {shapeA} at {between} turned {turn}, on {b} {shapeB}");
            worst = Math.Max(worst, outside - depth);
        }

        output.WriteLine($"{touching} pairs touch, {grazing} of them grazing, {slanted} with a wedge, {thin} with a solid thinner than the room for rounding; a point at most {worst:E2} m further out than the contact is deep");
        Assert.True(touching > 20000 && grazing > 5000 && slanted > 5000 && thin > 500, $"{touching} touching, {grazing} grazing, {slanted} slanted, {thin} thin");

        // A cube, a rod, a plate or a sheet thinner than the room rounding is given beside a long solid.
        static Vector3 Size(ref CollisionDraws draws)
        {
            var kind = draws.Below(4);
            var size = kind switch
            {
                0 => new Vector3(draws.Between(0.05f, 3), draws.Between(0.05f, 3), draws.Between(0.05f, 3)),
                1 => new Vector3(draws.Between(2, 30), draws.Between(0.02f, 1), draws.Between(0.02f, 1)),
                2 => new Vector3(draws.Between(2, 30), draws.Between(2, 30), draws.Between(0.02f, 1)),
                _ => new Vector3(draws.Between(1, 30), draws.Between(1, 30), draws.Between(2e-6f, 2e-4f)),
            };
            return draws.Below(3) switch { 0 => size, 1 => new(size.Y, size.Z, size.X), _ => new(size.Z, size.X, size.Y) };
        }
    }

    /// <summary>
    /// A sheet thinner than the room rounding is given has no inside left once that room is taken off it. Nothing of
    /// another solid then counts as in it on the first look, and the box that pierces it is still said to touch it
    /// where it does: in the sheet, in the middle of the box's four edges through it.
    /// </summary>
    [Theory]
    [InlineData(0f)]
    [InlineData(0.25f)]
    [InlineData(-0.9988f)]
    public void ASheetThinnerThanRoundingIsTouchedWhereItIsPierced(float along)
    {
        var a = new Vector3(0.001f, 500, 500);
        var b = new Vector3(1, 1, 1);
        var between = new Vector3(along, 3, -7);
        Assert.True(BoxCollision.Contact(between, a, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, b, out _, out var depth));
        var point = BoxCollision.Overlap(between, a, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, b);
        var slack = 2e-6f * (MathF.Abs(along) + 10 + 1000.001f + 3) + 1e-6f;
        Assert.True(slack > a.X);
        Assert.True(MathF.Abs(point.X - along) <= a.X + 2 * slack && MathF.Abs(point.Y) < 1e-4f && MathF.Abs(point.Z) < 1e-4f, $"The sheet at {along} is said to be touched at {point}, {depth} m deep.");
    }

    /// <summary>
    /// A contact between part ships acts where the solids overlap, not midway between their middles: a small hull
    /// that strikes the tip of a long box squarely, through its own centre of mass, is not set spinning, and the
    /// long box is turned about its middle by a push nine metres out, whichever of the two steps and however they
    /// lie in space.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AHitAtTheTipOfALongBoxActsThereAndNotMidwayBetweenTheMiddles(bool reverse)
    {
        var carrier = Carrier(1, 1e6f);
        var middle = carrier.Flight.CenterOfMass;
        var bar = carrier.WithColliders([new HullCollider(0, 0, middle, new(1, 1, 10), Quaternion.Identity, BlockShape.Box)]);
        var cube = carrier.WithColliders([new HullCollider(0, 0, middle, new(1), Quaternion.Identity, BlockShape.Box)]);
        var origin = Content.Galaxy.CenterOf(new(0, 100, 0));
        for (var seed = 0; seed < 8; seed++)
        {
            var draws = new CollisionDraws(600 + (ulong)seed);
            var turn = seed == 0 ? Quaternion.Identity : draws.Turn();
            using var hulls = new HullStore(2);
            var field = new HullField(hulls, [bar, cube]);
            hulls.Create(1, 0, bar, origin);
            // Beside the bar's tip, a fifth of a metre off its side, closing at 20 m/s: a third of a metre a tick.
            hulls.Create(2, 1, cube, origin + HullRotation.Rotate(new(2.2f, 0, 9), turn));
            for (var i = 0; i < 2; i++)
            {
                ref var state = ref hulls.State(i);
                (state.Orientation, state.Shield, state.ShieldOffline) = (turn, 0, true);
            }

            var mine = reverse ? 0 : 1;
            hulls.State(mine).Velocity = HullRotation.Rotate(new(reverse ? 20 : -20, 0, 0), turn);
            Span<Vector3> before = [hulls.State(0).Velocity, hulls.State(1).Velocity];
            field.BeginRound();
            field.Step(mine, default);

            // What each was pushed by, from how its velocity changed; the two are one push and its answer.
            var onBar = HullRotation.Unrotate(hulls.State(0).Velocity - before[0], turn) * bar.Flight.Mass;
            var onCube = HullRotation.Unrotate(hulls.State(1).Velocity - before[1], turn) * cube.Flight.Mass;
            Assert.True(onBar.X < -1 && MathF.Abs(onBar.Y) + MathF.Abs(onBar.Z) < 1e-3f * -onBar.X, $"seed {seed}: the bar was pushed by {onBar}");
            Assert.True((onBar + onCube).Length() < 1e-3f * -onBar.X, $"seed {seed}: {onBar} and {onCube}");

            // The cube was struck through its middle. Midway between the middles would be four and a half metres
            // from it, and would spin it by that arm.
            var spun = hulls.State(1).AngularVelocity * cube.Flight.Inertia;
            Assert.True(spun.Length() < 0.01f * 4.5f * -onBar.X, $"seed {seed}: the cube was turned by {spun}");

            // The bar was struck nine metres from its middle, on its side.
            var turned = hulls.State(0).AngularVelocity * bar.Flight.Inertia;
            var expected = Vector3.Cross(new(1, 0, 9), onBar);
            Assert.True((turned - expected).Length() < 0.01f * expected.Length(), $"seed {seed}: the bar was turned by {turned}, not {expected}");

            // And the contact is named on both, at the tip.
            var scratch = field.Body(mine).Scratch!;
            Assert.Equal(1, scratch.ContactCount);
            var onTheBar = (reverse ? scratch.OwnContacts : scratch.OtherContacts)[0].Point - middle;
            var onTheCube = (reverse ? scratch.OtherContacts : scratch.OwnContacts)[0].Point - middle;
            Assert.True(MathF.Abs(onTheBar.X - 1) < 0.35f && MathF.Abs(onTheBar.Y) <= 1.001f && MathF.Abs(onTheBar.Z - 9) <= 1.001f, $"seed {seed}: on the bar at {onTheBar}");
            Assert.True(MathF.Abs(onTheCube.X + 1) < 0.35f && MathF.Abs(onTheCube.Y) <= 1.001f && MathF.Abs(onTheCube.Z) <= 1.001f, $"seed {seed}: on the cube at {onTheCube}");
        }
    }

    /// <summary>A solid without thickness, with a size that is not a number, or out of its owner's order is refused before anything is built from it.</summary>
    [Theory]
    [InlineData("zero")]
    [InlineData("negative")]
    [InlineData("not a number")]
    [InlineData("endless")]
    [InlineData("owner out of order")]
    [InlineData("owner skipped")]
    [InlineData("box out of order")]
    [InlineData("no place")]
    [InlineData("no turn")]
    public void ASolidWithoutThicknessOrOutOfOrderIsRefused(string fault)
    {
        HullCollider Solid(int owner, int box) => new(owner, box, new(owner * 3, box * 3, 0), new(1), Quaternion.Identity, BlockShape.Box);
        HullCollider[] solids = [Solid(0, 0), Solid(1, 0), Solid(1, 1), Solid(2, 0)];
        _ = new BoxCollision([.. solids], oriented: true);
        solids[2] = fault switch
        {
            "zero" => solids[2] with { Half = new(1, 0, 1) },
            "negative" => solids[2] with { Half = new(1, 1, -0.5f) },
            "not a number" => solids[2] with { Half = new(float.NaN, 1, 1) },
            "endless" => solids[2] with { Half = new(1, float.PositiveInfinity, 1) },
            "owner out of order" => solids[2] with { Owner = 0 },
            "owner skipped" => solids[2] with { Owner = 1_000_000, Box = 0 },
            "box out of order" => solids[2] with { Box = 2 },
            "no place" => solids[2] with { Center = new(0, float.NaN, 0) },
            _ => solids[2] with { Orientation = default },
        };
        Assert.Throws<ArgumentException>(() => new BoxCollision(solids, oriented: true));
        // A block ship's solids are held to the same.
        if (fault is "zero" or "negative" or "not a number")
            Assert.Throws<ArgumentException>(() => new BoxCollision([Solid(0, 0), Solid(1, 0) with { Half = solids[2].Half }]));
    }

    /// <summary>
    /// The first solid is held to the order too: it is the first of owner zero, whatever it says of itself. One that
    /// names no owner and a later place among its solids used to be compared with the solid before it, which is none.
    /// </summary>
    [Theory]
    [InlineData(-1, 1)]
    [InlineData(-1, 0)]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    [InlineData(int.MinValue, int.MaxValue)]
    public void AFirstSolidThatIsNotTheFirstOfOwnerZeroIsRefused(int owner, int box)
    {
        var first = new HullCollider(owner, box, default, new(1), Quaternion.Identity, BlockShape.Box);
        Assert.Throws<ArgumentException>(() => new BoxCollision([first], oriented: true));
        Assert.Throws<ArgumentException>(() => new BoxCollision([first, first with { Owner = owner + 1, Box = 0 }], oriented: true));
        Assert.Throws<ArgumentException>(() => new BoxCollision([first]));
    }

    /// <summary>
    /// A stride is as short as the solids the flight brings together need, not as the thinnest solid the ship has
    /// anywhere: a ship whose far end carries an aerial a tenth of a metre thick strikes exactly as it does with a
    /// thick box there, to the bit, at a speed where the aerial's thickness would have asked for twice the strides.
    /// </summary>
    [Fact]
    public void AThinSolidFarFromTheContactDoesNotShortenTheStride()
    {
        var carrier = Carrier(2, 1e6f);
        var single = Carrier(1, 1e6f);
        var cube = single.WithColliders([new HullCollider(0, 0, default, new(1), Quaternion.Identity, BlockShape.Box)]);
        var origin = Content.Galaxy.CenterOf(new(0, 100, 0));
        Span<HullState> ends = stackalloc HullState[4];
        for (var thin = 0; thin < 2; thin++)
        {
            var far = new HullCollider(1, 0, new(0, 0, 60), thin == 1 ? new(0.05f, 0.05f, 2) : new(1, 1, 2), Quaternion.Identity, BlockShape.Box);
            var ship = carrier.WithColliders([new HullCollider(0, 0, default, new(1), Quaternion.Identity, BlockShape.Box), far]);
            Assert.Equal(thin == 1 ? 0.1f : 2f, ship.Collision.MinimumSide);
            using var hulls = new HullStore(2);
            var field = new HullField(hulls, [ship, cube]);
            hulls.Create(1, 0, ship, origin);
            // 100 m/s is 1.67 m a tick: two strides for two-metre solids, four if the aerial counted.
            hulls.Create(2, 1, cube, origin + new Vector3(3.1f, 0.3f, 0.2f));
            hulls.State(1).Velocity = new(-100, 0, 0);
            for (var i = 0; i < 2; i++) (hulls.State(i).Shield, hulls.State(i).ShieldOffline) = (0, true);
            field.BeginRound();
            field.Step(1, default);
            Assert.True(hulls.State(1).Velocity.X > -99, "Nothing was struck.");
            (ends[thin * 2], ends[thin * 2 + 1]) = (hulls.State(0), hulls.State(1));
        }

        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(ends[i].Position, ends[2 + i].Position);
            Assert.Equal(ends[i].Velocity, ends[2 + i].Velocity);
            Assert.Equal(ends[i].AngularVelocity, ends[2 + i].AngularVelocity);
        }
    }

    /// <summary>
    /// Thin solids are not stepped over up to the speed the strides allow: two plates a tenth of a metre thick,
    /// closing at 60 m/s, pass a metre in a tick, five times what the two are thick together, and still strike. The
    /// limit is thirty-two strides of a quarter of the two thicknesses: 1.6 m a tick here, 96 m/s.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ThinPlatesThatCloseFastStillStrike(bool turned)
    {
        var carrier = Carrier(2, 1e6f);
        var tilt = turned ? HullCollider.TurnOf(PartPose.Frame(default, new(0, 0, 37))) : Quaternion.Identity;
        // A plate each, and a thick solid a long way off that must not hide it: on opposite sides, so they never meet.
        HullDesign Plated(float far) => carrier.WithColliders([new HullCollider(0, 0, default, new(0.05f, 2, 2), tilt, BlockShape.Box), new HullCollider(1, 0, new(0, far, 0), new(1), Quaternion.Identity, BlockShape.Box)]);
        var origin = Content.Galaxy.CenterOf(new(0, 100, 0));
        using var hulls = new HullStore(2);
        var field = new HullField(hulls, [Plated(40), Plated(-40)]);
        hulls.Create(1, 0, field.Designs[0], origin);
        hulls.Create(2, 1, field.Designs[1], origin + new Vector3(0.6f, 0.4f, -0.3f));
        hulls.State(1).Velocity = new(-60, 0, 0);
        for (var i = 0; i < 2; i++) (hulls.State(i).Shield, hulls.State(i).ShieldOffline) = (0, true);
        field.BeginRound();
        field.Step(1, default);
        Assert.True(hulls.State(1).Velocity.X > -59, "The plates passed through each other.");
        // The struck plate flies on at what the impact left it with; the round over, neither has passed the other.
        field.Step(0, default);
        Assert.True(hulls.State(1).Position.RelativeTo(hulls.State(0).Position).X > 0, "The plate ended beyond the other.");
        Assert.Equal(0, field.Body(1).Scratch!.OwnContacts[0].Block);
    }

    /// <summary>
    /// Solids too thin to count strides for are still walked: two sheets a few millionths of a millimetre thick, one
    /// across the other's way, ask for more strides of a three-metre flight than a whole number holds. The count is
    /// the most a tick may take, never none, so the sheet that flies edge on into the other strikes it.
    /// </summary>
    [Fact]
    public void SolidsTooThinToCountStridesForStillStrike()
    {
        var carrier = Carrier(1, 1e6f);
        var wall = carrier.WithColliders([new HullCollider(0, 0, default, new(1e-9f, 2, 2), Quaternion.Identity, BlockShape.Box)]);
        var floor = carrier.WithColliders([new HullCollider(0, 0, default, new(2, 1e-9f, 2), Quaternion.Identity, BlockShape.Box)]);
        var origin = Content.Galaxy.CenterOf(new(0, 100, 0));
        using var hulls = new HullStore(2);
        var field = new HullField(hulls, [wall, floor]);
        hulls.Create(1, 0, wall, origin);
        hulls.Create(2, 1, floor, origin + new Vector3(3.5f, 0.3f, 0.2f));
        hulls.State(1).Velocity = new(-180, 0, 0);
        for (var i = 0; i < 2; i++) (hulls.State(i).Shield, hulls.State(i).ShieldOffline) = (0, true);
        // Three metres in the tick over a stride of a millionth of a millimetre: three thousand million strides.
        Assert.True(180 * HullSim.Dt / ((wall.Collision.MinimumSide + floor.Collision.MinimumSide) * 0.25f) > int.MaxValue);
        field.BeginRound();
        field.Step(1, default);
        Assert.True(hulls.State(1).Velocity.X > -179, "The sheets passed through each other.");
    }

    /// <summary>
    /// The count of strides is the most allowed for any path that asks for more, however much more, one for a path
    /// within a stride or one that is no number, and otherwise what the division always gave.
    /// </summary>
    [Fact]
    public void TheCountOfStridesIsNeverNoneAndNeverOverTheMost()
    {
        Assert.Equal(32, HullSim.Strides(3, 1e-9f, 32));
        Assert.Equal(32, HullSim.Strides(3, float.Epsilon, 32));
        Assert.Equal(32, HullSim.Strides(3, 0, 32));
        Assert.Equal(32, HullSim.Strides(float.MaxValue, 1e-30f, 32));
        Assert.Equal(32, HullSim.Strides(float.PositiveInfinity, 1, 32));
        Assert.Equal(1, HullSim.Strides(float.NaN, 1, 32));
        Assert.Equal(1, HullSim.Strides(0, 0, 32));
        Assert.Equal(1, HullSim.Strides(1, 2, 32));
        Assert.Equal(1, HullSim.Strides(2, 2, 32));
        Assert.Equal(3, HullSim.Strides(2.5f, 1, 32));
        Assert.Equal(32, HullSim.Strides(32, 1, 32));
        Assert.Equal(1, HullSim.Strides(5, 1, 1));
        var draws = new CollisionDraws(77);
        for (var i = 0; i < 200000; i++)
        {
            var most = 1 + draws.Below(1024);
            var stride = draws.Between(0.001f, 4);
            // About the most strides' length as often as anywhere, where the two ways of counting could part.
            var path = i % 2 == 0 ? most * stride * draws.Between(0.999f, 1.001f) : draws.Between(0, 2 * most * stride);
            var old = path > stride ? Math.Min(most, (int)MathF.Ceiling(path / stride)) : 1;
            Assert.Equal(old, HullSim.Strides(path, stride, most));
        }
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
    /// before, is what a part ship looks like. For figures to compare, run with <c>DOTNET_TieredCompilation=0</c>:
    /// the run is too short for the runtime to have optimised the code otherwise.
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
