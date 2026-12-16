using System.Diagnostics;
using System.Numerics;
using System.Security.Cryptography;
using Prospect.Client.World;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>Collision regression records and repeatable, allocation-free contact workloads.</summary>
public sealed class ColliderTests(ITestOutputHelper output)
{
    private static readonly GameContent Content = GameContent.Load();
    private static readonly Quaternion Turn = new(0, 0, 0.28f, 0.96f);

    private static HullDesign Design(int count, BlockShape shape = BlockShape.Box, bool tank = false)
    {
        var boxes = Enumerable.Range(0, count).Select(i => new DesignBox(new(0, i % 16 * 2, i / 16 * 2),
            new(2, 2, 2), new BlockType { Id = "test", Name = "Hull", Core = i == 0, Mass = 10, Hull = 100, Tank = tank && i == 1 ? FuelKind.Nitrogen : FuelKind.None, FuelCapacity = tank && i == 1 ? 5 : 0 }, shape)).ToArray();
        return HullDesign.Of(new BoxDesign("Collision", 1, boxes, Content.Blocks.Limits, "test"), Content.Rules);
    }

    private static Double3 Surface(RockField rocks)
    {
        var sector = rocks.Sector(default);
        var rock = sector.Asteroids.Take(sector.AsteroidCount).First(a => a.Radius >= 80);
        var radius = rock.Radius * AsteroidShape.RadiusAlong(rock.Shape, HullRotation.Unrotate(Vector3.UnitX, rock.Rotation));
        return rocks.Galaxy.CenterOf(default) + rock.LocalPosition + Vector3.UnitX * radius;
    }

    private static HullState Moving(HullDesign design, Double3 position)
    {
        var state = HullState.Spawn(position, design.Flight);
        state.Orientation = Turn;
        state.Velocity = new(-20, 0, 0);
        state.Shield = 0;
        state.ShieldOffline = true;
        return state;
    }

    /// <summary>Recorded before adding part collision. Hash explicit fields so struct padding never enters the comparison.</summary>
    [Theory]
    [InlineData("rock", "ED8560A15D64824318D911E036037832E8A038A8D9023A3A29B4BF6B6F52D0A5")]
    [InlineData("pair", "4162EA3C5B577CDA9D359FC9068DA46006C0956724A4937F3E9F5482D6D32970")]
    [InlineData("wedge", "16C76A5CE89E369B0AE92163F59D3390299900F25C8D7FDD11BDA20193FA72AE")]
    [InlineData("cargo", "C758DABD58C2D6A4092D18F914F47C18DB20EBCE036755E9BF9192361F67D3D7")]
    public void GridRecord(string scenario, string expected)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        void Position(Double3 p) { writer.Write(p.X); writer.Write(p.Y); writer.Write(p.Z); }
        void Vector(Vector3 p) { writer.Write(p.X); writer.Write(p.Y); writer.Write(p.Z); }
        void Contact(VisualContact c) { writer.Write(c.Block); Vector(c.Point); Vector(c.Normal); }

        var design = Design(3, scenario == "wedge" ? BlockShape.WedgeXPlusPlus : BlockShape.Box);
        using var hulls = new HullStore(2);
        var field = new HullField(hulls, [design]);
        var rocks = new RockField(Content.Galaxy.WithSeed(11));
        hulls.Create(1, 0, design, default);
        ref var state = ref hulls.State(0);
        state = Moving(design, new(1.8, 0, 0));
        if (scenario == "rock")
        {
            state.Position = Surface(rocks) + Vector3.UnitX * 0.6f;
            var body = field.Body(0);
            var impulses = new RockImpulses();
            var order = default(HullOrder);
            HullSim.Step(ref state, ref order, default, design.Flight, ref body, rocks, impulses: impulses);
            Assert.True(body.Contacts.Length > 0);
            foreach (var contact in body.Contacts) Contact(contact);
            Assert.Equal(1, impulses.Count);
            Vector(impulses.Items[0].Velocity);
        }
        else if (scenario == "cargo")
        {
            state.Position = default;
            state.Velocity = default;
            var cargo = new FreeContainers();
            var item = new FreeContainer { Position = new(1.6, 0, 0), Velocity = new(-20, 0, 0), Orientation = Quaternion.Identity, Resource = -1, Hull = 50 };
            Assert.True(cargo.Add(Content, item, out _));
            new ContainerSimulation(Content.Galaxy).Step(cargo, Content, field, new RockField(Content.Galaxy), 1);
            Assert.True(state.Velocity.X < 0);
            Position(cargo.Items[0].Position); Vector(cargo.Items[0].Velocity); writer.Write(cargo.Items[0].Hull);
        }
        else
        {
            hulls.Create(2, 0, design, default);
            field.BeginRound();
            field.Step(0, default);
            var scratch = field.Body(0).Scratch!;
            Assert.True(scratch.ContactCount > 0);
            for (int i = 0; i < scratch.ContactCount; i++)
            {
                Contact(scratch.OwnContacts[i]);
                Contact(scratch.OtherContacts[i]);
            }
        }
        for (int i = 0; i < hulls.Slots; i++)
        {
            if (!hulls.IsAliveAt(i)) continue;
            var s = hulls.State(i);
            Position(s.Position); Vector(s.Velocity); Vector(s.AngularVelocity);
            foreach (var hp in hulls.BlockHp(i)) writer.Write(hp);
            foreach (var word in hulls.Blocks(i)) writer.Write(word);
        }
        Assert.Equal(expected, Convert.ToHexString(SHA256.HashData(stream.ToArray())));
    }

    private static readonly PartCatalog Catalog = PartCatalog.Load(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures/part-catalog.json"))
        .Replace("\"maxParts\": 64", "\"maxParts\": 256").Replace("\"maxDepth\": 16", "\"maxDepth\": 256")
        .Replace("\"maxBoxes\": 80", "\"maxBoxes\": 256").Replace("4096", "65536").Replace("32768", "131072").Replace("50000", "600000"));

    private static PartTree Chain(int count, int turn, bool adapter)
    {
        var parts = new PartInstance[count];
        parts[0] = new("cab", "S");
        for (int i = 1; i < count; i++)
        {
            bool wide = adapter && i == count - 1;
            parts[i] = new(wide ? "adapter" : "tube", "S", wide ? 0 : 2, i - 1, new("tail", "nose", new(Z: turn)));
        }
        Assert.True(PartRules.TryCreate(Catalog, parts, out var tree, out var error), error);
        return tree!;
    }

    /// <summary>Check the full rotation range against the double-precision poses, including the half-turn branch.</summary>
    [Fact]
    public void CornersStayInTheTree()
    {
        var all = new ulong[] { 3 };
        for (int angle = 0; angle < 360; angle++)
        {
            var tree = Chain(2, angle, true);
            var collision = new BoxCollision(HullCollider.Expand(tree), true);
            var box = collision.Boxes[2];
            Assert.Equal((1, 1), (box.Owner, box.Box));
            for (int i = 0; i < 8; i++)
            {
                var corner = BlockShapes.Corner(i, box.Half);
                var point = box.Center + box.Turn(corner);
                var expected = tree.Poses[1].Point(new(corner.X, corner.Y, corner.Z + 0.25));
                Assert.True(Vector3.Distance(point, expected.RelativeTo(default)) < 2e-6f);
                var visits = 8;
                int cursor = 0;
                Assert.True(collision.Next(ref cursor, point, point, all, ref visits, out int id));
                Assert.Equal(2, id);
            }
        }
    }

    /// <summary>Both pick paths can reach a corner outside the unrotated box, far from the root.</summary>
    [Fact]
    public void PickRotatedTip()
    {
        var design = Design(16).WithColliders(Chain(16, 17, true));
        var boxes = design.Colliders;
        var box = boxes.Span[^1];
        var origin = box.Center + box.Turn(new(1.9f, 1.9f, 4));
        var ray = -Vector3.UnitZ;
        Assert.True(Math.Max(Math.Abs(origin.X), Math.Abs(origin.Y)) > 2);
        Assert.True(EditorGeometry.Pick(boxes.Span, origin, ray, default, out int index, out int side, out float t));
        Assert.Equal(16, index);
        Assert.Equal(4, side);
        Assert.Equal(3.75f, t, 4);
        var hull = new PickHull(1, default, Quaternion.Identity, [], 1, new ulong[] { 1 << 15 }, design.Flight.Radius, Colliders: boxes);
        var hits = new PickHit[1];
        Assert.Equal(1, TargetPicking.Pick(ray, default(Double3) + origin, ray, 1000, [hull], [], hits));
        Assert.Equal(t, hits[0].Distance, 4);
        Assert.False(EditorGeometry.Pick(boxes.Span, origin, ray, new ulong[] { 1 << 15 }, out _, out _, out _));
    }

    /// <summary>Two leaves share a single loss. Prediction copies retain counts and the tank immediately after them.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LossAndCopy(bool hp)
    {
        var design = Design(3, tank: true).WithColliders(Chain(3, 15, true));
        using var source = new BlockStateStore();
        using var copy = new BlockStateStore();
        var original = source.Create(design, hp);
        var target = copy.Create(design, hp);
        source.TankLevels(original)[0] = 1.125;
        Assert.Equal(7, source.CollisionCounts(original).Length);
        Assert.Equal(4, source.CollisionCounts(original)[0]);
        Assert.True(source.Lose(original, 2));
        copy.CopyFrom(target, source, original);
        Assert.Equal(1.125, copy.Tanks(target)[0]);
        Assert.Equal(2, copy.CollisionCounts(target)[0]);
        int cursor = 0, visits = 20, found = 0;
        while (design.Collision.Next(ref cursor, new(-100), new(100), copy.Alive(target), ref visits, out int id))
        {
            Assert.InRange(id, 0, 1);
            found++;
        }
        Assert.Equal(2, found);
    }

    /// <summary>The second box of the rotated tip touches first. Only that owner loses HP.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void RotatedPairs(bool both, bool reverse)
    {
        var parts = Design(2).WithColliders(Chain(2, 15, true));
        var other = both ? Design(2).WithColliders(Chain(2, 17, true)) : Design(1);
        using var hulls = new HullStore(2);
        var field = new HullField(hulls, [parts, other]);
        hulls.Create(1, 0, parts, new(both ? 4.25 : 3.1, 0, 0));
        hulls.Create(2, 1, other, new(0, 0, both ? 0 : 1.75));
        int mine = reverse ? 1 : 0;
        hulls.State(mine).Velocity = Vector3.UnitX * (reverse ? 20 : -20);
        field.BeginRound();
        field.Step(mine, default);
        var scratch = field.Body(mine).Scratch!;
        Assert.True(scratch.ContactCount > 0);
        var contact = (reverse ? scratch.OtherContacts : scratch.OwnContacts)[0];
        Assert.Equal((1, 1), (contact.Block, contact.Box));
        Assert.Equal(parts.BlockHitPoints(0), hulls.BlockHp(0)[0]);
        Assert.True(hulls.BlockHp(0)[1] < parts.BlockHitPoints(1));
        Assert.True(hulls.State(0).Velocity.X > (reverse ? 0 : -20));
    }

    /// <summary>Multiple physical samples on one owner must not dilute the impact.</summary>
    [Fact]
    public void RockDamageUsesDistinctOwners()
    {
        var design = Design(2).WithColliders(Chain(2, 17, true));
        using var hulls = new HullStore(1);
        var field = new HullField(hulls, [design]);
        var rocks = new RockField(Content.Galaxy.WithSeed(11));
        hulls.Create(1, 0, design, Surface(rocks));
        ref var state = ref hulls.State(0);
        state.Velocity = -Vector3.UnitX * 20;
        var body = field.Body(0);
        var order = default(HullOrder);
        HullSim.Step(ref state, ref order, default, design.Flight, ref body, rocks);
        Assert.Equal(3, body.Contacts.Length);
        Assert.Contains(body.Contacts.ToArray(), c => c.Block == 1 && c.Box == 1);
        Assert.Equal(2, BlockSet.Count(body.Scratch!.Mine));
        Assert.True(hulls.BlockHp(0)[0] < design.BlockHitPoints(0));
        Assert.Equal(hulls.BlockHp(0)[0], hulls.BlockHp(0)[1]);
    }

    /// <summary>Loose objects bounce from the same rotated face, clear of the smaller first box.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LooseObjects(bool ore)
    {
        var design = Design(2).WithColliders(Chain(2, 17, true));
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

    /// <summary>Time one stepping hull against a second hull or a fixed rock, with sector generation warmed.</summary>
    [Theory]
    [InlineData(false, -1)]
    [InlineData(true, -1)]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(false, 17)]
    [InlineData(true, 17)]
    public void ContactCost(bool rock, int twist)
    {
        var design = Design(256);
        if (twist >= 0) design = design.WithColliders(Chain(256, twist, false));
        var rocks = new RockField(Content.Galaxy.WithSeed(11));
        using var hulls = new HullStore(2);
        var field = new HullField(hulls, [design], authoritative: false);
        hulls.Create(1, 0, design, default);
        if (!rock) hulls.Create(2, 0, design, default);
        var start = Moving(design, rock ? Surface(rocks) + Vector3.UnitX * 0.6f : new(1.8, 0, 0));
        start.Orientation = Quaternion.Identity;
        void Step()
        {
            hulls.State(0) = start;
            if (!rock) hulls.State(1) = HullState.Spawn(default, design.Flight);
            field.BeginRound();
            field.Step(0, default, rock ? rocks : null);
        }
        for (int i = 0; i < 40; i++) Step();
        Assert.NotEqual(start.Velocity, hulls.State(0).Velocity);
        var probe = new AllocationProbe();
        const int runs = 200;
        var time = Stopwatch.StartNew();
        for (int i = 0; i < runs; i++)
            while (probe.Measuring()) Step();
        output.WriteLine($"{time.Elapsed.TotalMicroseconds / runs:F2} us/step");
        Assert.Equal(0, probe.Bytes);
    }
}
