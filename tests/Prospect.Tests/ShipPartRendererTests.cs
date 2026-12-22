using System.Numerics;
using Prospect.Client.Render;
using Prospect.Client.World;
using Prospect.Engine.Jobs;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

public sealed class ShipPartRendererTests
{
    private static readonly PartCatalog Catalog = PartShowcase.LoadCatalog();
    private static readonly ShipPartLook Look = ShipPartLook.Current;

    private static ResolvedPart Truss(int steps) => PartShowcase.Sheet(Catalog, Look, "S", steps, "truss").Items[0].Part;

    [Fact]
    public void CacheHitsAndRepeatedDrawPreparationTakeNoMemory()
    {
        using var jobs = new JobSystem(1, "PartMeshes");
        int uploads = 0;
        var cache = new ShipPartMeshes(jobs, Catalog, Look, (_, mesh) =>
        {
            Assert.NotEmpty(mesh.Indices);
            uploads++;
        });
        var a = Truss(2);
        var b = Truss(3);
        cache.Begin(0);
        Assert.Equal(-1, cache.Find(a));
        Assert.Equal(-1, cache.Find(a));
        Assert.Equal(-1, cache.Find(b));
        cache.Flush();
        jobs.CompleteAll();
        cache.Begin(1);
        Assert.Equal(2, uploads);
        Assert.NotEqual(cache.Find(a), cache.Find(b));
        int frame = 0, misses = 0;
        var probe = new AllocationProbe();
        while (probe.Measuring())
        {
            cache.Begin(frame);
            frame ^= 1;
            if (cache.Find(a) < 0 || cache.Find(b) < 0) misses++;
            cache.Flush();
        }
        Assert.Equal(0, probe.Bytes);
        Assert.Equal(0, misses);
        Assert.Equal(2, uploads);
    }

    [Fact]
    public void AModelAskedForAheadIsKeptWhileAnySlotIsEmpty()
    {
        // The drones' models are asked for when a catalogue is installed and first drawn much later. The cache took
        // the least recently used slot for every new model, empty or not, so those were the first to be given up,
        // and a drone launched minutes in had its model built again on a worker, with memory, in the middle of play.
        using var jobs = new JobSystem(1, "PartAhead");
        int uploads = 0;
        var cache = new ShipPartMeshes(jobs, Catalog, Look, (_, _) => uploads++, 8);
        var ahead = Truss(1);
        // Asked for before any frame, as a catalogue is installed: its slot's last use is the same as an empty one's.
        Assert.Equal(-1, cache.Find(ahead));
        cache.Flush();
        jobs.CompleteAll();
        for (int steps = 2, frame = 1; steps <= 6; steps++, frame ^= 1)
        {
            cache.Begin(frame);
            Assert.Equal(-1, cache.Find(Truss(steps)));
            cache.Flush();
            jobs.CompleteAll();
        }
        cache.Begin(0);
        Assert.Equal(6, uploads);
        Assert.True(cache.Find(ahead) >= 0);
        Assert.Equal(6, uploads);
    }

    [Fact]
    public void SlotWaitsForBothFencesBeforeReplacingALength()
    {
        using var jobs = new JobSystem(1, "PartEviction");
        int uploads = 0;
        var cache = new ShipPartMeshes(jobs, Catalog, Look, (_, _) => uploads++, 1);
        var a = Truss(2);
        var b = Truss(3);
        cache.Begin(0);
        Assert.Equal(-1, cache.Find(a));
        cache.Flush();
        jobs.CompleteAll();
        cache.Begin(1);
        Assert.Equal(0, cache.Find(a));
        cache.Begin(0);
        Assert.Equal(0, cache.Find(a));
        cache.Begin(1);
        Assert.Equal(-1, cache.Find(b));
        cache.Flush();
        jobs.CompleteAll();
        cache.Begin(0);
        Assert.Equal(1, uploads);
        Assert.Equal(-1, cache.Find(b));
        cache.Flush();
        jobs.CompleteAll();
        cache.Begin(1);
        Assert.Equal(2, uploads);
        Assert.Equal(0, cache.Find(b));
    }

    [Fact]
    public void ANewLengthShowsTheNearestFinishedOneUntilItIsBuilt()
    {
        using var jobs = new JobSystem(1, "PartNearest");
        var cache = new ShipPartMeshes(jobs, Catalog, Look, (_, _) => { }, 4);
        ResolvedPart two = Truss(2), five = Truss(5), four = Truss(4);
        cache.Begin(0);
        Assert.Equal(-1, cache.Nearest(two));
        cache.Find(two);
        cache.Find(five);
        cache.Flush();
        jobs.CompleteAll();
        cache.Begin(1);
        Assert.Equal(-1, cache.Find(four));
        Assert.Equal(cache.Find(five), cache.Nearest(four));
        cache.Flush();
        jobs.CompleteAll();
        cache.Begin(0);
        int built = cache.Find(four);
        Assert.True(built >= 0);
        Assert.Equal(built, cache.Nearest(four));
    }

    /// <summary>
    /// A bay with its cover closed is a model of its own, beside the open one of the same definition and length:
    /// the cache keys on the part's choices. Until the closed one is built the open one stands in, and never the
    /// other way round once both are there.
    /// </summary>
    [Fact]
    public void AClosedBayIsAModelOfItsOwnBesideTheOpenOne()
    {
        using var jobs = new JobSystem(1, "PartCovers");
        var meshes = new Dictionary<int, MeshData>();
        var cache = new ShipPartMeshes(jobs, Catalog, Look, (slot, mesh) => meshes[slot] = mesh, 4);
        var bays = PartShowcase.Sheet(Catalog, Look, "M", 0, "serviceBay").Items;
        Assert.Equal(4, bays.Length);
        ResolvedPart open = bays[0].Part, closed = bays[1].Part;
        Assert.Same(open.Definition, closed.Definition);
        Assert.False(PartCovers.Closed(open));
        Assert.True(PartCovers.Closed(closed));

        cache.Begin(0);
        Assert.Equal(-1, cache.Find(open));
        cache.Flush();
        jobs.CompleteAll();
        cache.Begin(1);
        var first = cache.Find(open);
        Assert.True(first >= 0);
        Assert.Equal(-1, cache.Find(closed));
        Assert.Equal(first, cache.Nearest(closed));
        cache.Flush();
        jobs.CompleteAll();
        cache.Begin(0);
        var second = cache.Find(closed);
        Assert.True(second >= 0);
        Assert.NotEqual(first, second);
        Assert.Equal(second, cache.Nearest(closed));
        Assert.Equal(first, cache.Nearest(open));
        Assert.Equal(first, cache.Find(open));

        // The cover is added to the bay: the open bay's geometry comes first and unchanged.
        MeshData bay = meshes[first], covered = meshes[second];
        Assert.True(covered.Vertices.Count > bay.Vertices.Count);
        Assert.Equal(bay.Vertices, covered.Vertices.GetRange(0, bay.Vertices.Count));
        Assert.Equal(bay.Indices, covered.Indices.GetRange(0, bay.Indices.Count));
    }

    /// <summary>
    /// A mining laser's action group is no part of its look: lasers in different groups are one model, built once.
    /// </summary>
    [Fact]
    public void LasersInDifferentGroupsAreOneModel()
    {
        using var jobs = new JobSystem(1, "PartGroups");
        var uploads = 0;
        var cache = new ShipPartMeshes(jobs, Catalog, Look, (_, _) => uploads++, 4);
        PartInstance[] parts =
        [
            new("cockpit", "S"),
            new("fuselage", "S", 2, 0, new("tail", "nose")),
            new("miningLaser", "S", 0, 1, new("portFore", "base")),
            new("miningLaser", "S", 0, 1, new("starboardFore", "base"), default(PartChoices).With(PartOption.Group, "3")),
            new("miningLaser", "S", 0, 1, new("roof", "base"), default(PartChoices).With(PartOption.Group, PartOption.NoGroup)),
        ];
        Assert.True(PartRules.TryCreate(Catalog, parts, preorder: true, out var tree, out _, out var error), error);
        // The tree puts siblings in its own order: each laser is found by the group it was given.
        ResolvedPart In(int group) => tree!.Resolved.ToArray().Single(part => part.Definition.Laser is not null && PartOption.GroupOf(part) == group);
        ResolvedPart one = In(1), three = In(3), none = In(ActionGroups.None);
        Assert.NotEqual(one.Options, three.Options);

        cache.Begin(0);
        Assert.Equal(-1, cache.Find(three));
        Assert.Equal(-1, cache.Find(none));
        cache.Flush();
        jobs.CompleteAll();
        cache.Begin(1);
        var slot = cache.Find(one);
        Assert.True(slot >= 0);
        Assert.Equal(slot, cache.Find(three));
        Assert.Equal(slot, cache.Find(none));
        Assert.Equal(slot, cache.Nearest(three));
        cache.Flush();
        jobs.CompleteAll();
        Assert.Equal(1, uploads);
    }

    /// <summary>A part under a closed cover is in the list and not drawn: the renderer makes no instance for it.</summary>
    [Fact]
    public void AShipWithClosedBaysListsItsModulesAsCovered()
    {
        var closed = default(PartChoices).With(PartOption.Cover, PartOption.Closed);
        PartInstance[] parts =
        [
            new("cockpit", "M"),
            new("serviceBay", "M", 0, 0, new("tail", "nose"), closed),
            new("battery", "S", 0, 1, new("S1")),
            new("serviceBay", "M", 0, 1, new("tail", "nose")),
            new("gyro", "S", 0, 3, new("S1"))
        ];
        Assert.True(PartRules.TryCreate(Catalog, parts, out var tree, out var error), error);
        var ship = PartShowcase.Ship(Catalog, Look, tree!, "covers");
        Assert.Equal(tree!.Parts.Length, ship.Items.Length);
        for (var i = 0; i < ship.Items.Length; i++)
        {
            Assert.Equal(tree.Parts[i].Type == "battery", ship.Items[i].Covered);
            Assert.Equal(ship.Items[i].Covered, ShipPartDraw.From(tree, i).Covered);
        }
    }

    [Fact]
    public void CaptureUsesRealSocketsAndDryMass()
    {
        PartInstance[] parts = [new("cockpit", "M"), new("serviceBay", "M", 0, 0, new("tail", "nose"))];
        Assert.True(PartRules.TryCreate(Catalog, parts, out var tree, out var error), error);
        var ship = PartShowcase.Ship(Catalog, Look, tree!, "empty bay");
        ship.Preview(tree!, new() { Nodes = true, Mass = true, Ghost = "battery:S", Mirror = true });
        Assert.Equal(2, ship.Marks.Length);
        Assert.All(ship.Marks, m => Assert.Equal(PartJoin.Slot, m.Kind));
        Assert.Single(ship.Marks, m => m.Target);
        Assert.Equal(2, ship.Ghosts.Length);
        Assert.Equal(Vector3.Reflect(ship.Ghosts[0].Position, Vector3.UnitX), ship.Ghosts[1].Position);
        Assert.Equal(new PartMassSums(tree!).Refresh([3]).Center.RelativeTo(default), ship.Mass);
    }

    [Fact]
    public void BadEditorFiguresAreRefused()
    {
        Assert.Throws<InvalidDataException>(() => new ShipPartLook { Ghost = [1, 2, 0] }.Validate());
        Assert.Throws<InvalidDataException>(() => new ShipPartLook { LineWidth = float.NaN }.Validate());
        Assert.Throws<InvalidDataException>(() => new ShipPartLook { SnapRadius = 1 }.Validate());
    }
}
