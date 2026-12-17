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
