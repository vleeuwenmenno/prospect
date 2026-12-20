using System.Diagnostics;
using System.Numerics;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// Admission of a part design's shield: an answer and a spacing, never triangles; the same solids asked once; no
/// design waiting for another's; and the quick refusal of a spacing that cannot fit. Run alone, as the count of
/// admissions worked out is the process's.
/// </summary>
[Collection(TimingBudgets.Name)]
public sealed class PartShellAdmissionTests(ITestOutputHelper output)
{
    private static readonly GameContent Content = PartShipRig.Shipped;

    // Room no other test asks about, so no answer here is another test's.
    private static DesignLimits Room(int less) => Content.ShipRules.Limits with { SurfaceVertices = Content.ShipRules.Limits.SurfaceVertices - 100 - less };

    private static HullDesign Admit(string name, PartTree tree, DesignLimits limits) =>
        HullDesign.OfParts(name, HullClass.Ship, Vector3.One, tree, Content.Rules, limits);

    [Fact]
    public void AdmissionKeepsTheSpacingAndNoTriangleUntilSomeoneWhoDrawsBuildsThem()
    {
        var tree = Content.PartShip!.Tree;
        var limits = Room(1);
        var design = Admit("Kept", tree, limits);
        Assert.True(design.ShieldAdmitted);
        Assert.Equal(1f / 3, design.ShellStep);
        Assert.Equal(limits.Shield, design.ShellShape);
        Assert.True(design.IntactShell.IsEmpty && design.IntactIndices.IsEmpty);

        Assert.True(GeometryAdmission.Shell(design));
        var vertices = new ShellVertex[GeometryAdmission.MaxVertices];
        var indices = new ushort[GeometryAdmission.MaxIndices];
        var count = new PartShieldSurface().Build(design.Colliders.Span, design.FullSet, limits.Shield,
            vertices.AsSpan(0, limits.SurfaceVertices), indices.AsSpan(0, limits.SurfaceIndices), out var used, grid: tree.Catalog.ShieldGrid);
        Assert.True(design.IntactShell.Span.SequenceEqual(vertices.AsSpan(0, count)));
        Assert.True(design.IntactIndices.Span.SequenceEqual(indices.AsSpan(0, used)));

        // Built once: asked again, and admitted again, the design keeps the very triangles it has.
        var kept = design.IntactShell;
        Assert.True(GeometryAdmission.Shell(design));
        GeometryAdmission.Validate(design, limits);
        Assert.True(kept.Equals(design.IntactShell));
        Assert.Equal(1f / 3, design.ShellStep);
    }

    [Fact]
    public void TheSameSolidsAreWorkedOutOnceAndOtherSolidsGetAnAnswerOfTheirOwn()
    {
        var limits = Room(2);
        var skiff = Content.PartShip!.Tree;
        var spine = PartShieldCostProbe.LimitTree("spineS");
        var before = GeometryAdmission.PartShellsWorked;
        var first = Admit("First", skiff, limits);
        Assert.Equal(before + 1, GeometryAdmission.PartShellsWorked);
        var again = Admit("The same ship under another name", skiff, limits);
        Assert.Equal(before + 1, GeometryAdmission.PartShellsWorked);
        Assert.Equal(first.ShellStep, again.ShellStep);

        // Other solids under the same grid, shape and room are another question.
        var other = Admit("Spine", spine, limits);
        Assert.Equal(before + 2, GeometryAdmission.PartShellsWorked);
        Assert.NotEqual(first.ShellStep, other.ShellStep);
        Assert.Equal(new PartShieldSurface().Fit(other.Colliders.Span, limits.Shield, limits.SurfaceVertices, limits.SurfaceIndices, 0, spine.Catalog.ShieldGrid), other.ShellStep);

        // Other room is another question too, and a refusal is remembered like an answer: sent again, it costs a look.
        var tight = limits with { SurfaceIndices = 3 };
        var refused = Assert.Throws<InvalidDataException>(() => Admit("Refused", skiff, tight)).Message;
        Assert.Equal(before + 3, GeometryAdmission.PartShellsWorked);
        Assert.Equal(refused, Assert.Throws<InvalidDataException>(() => Admit("Refused", skiff, tight)).Message);
        Assert.Equal(before + 3, GeometryAdmission.PartShellsWorked);
    }

    [Fact]
    public void ADesignsAdmissionNeverWaitsForAnothers()
    {
        // The same work under four rooms, so four questions. Held one after another by a lock the last would take
        // four times as long as the first; sharing cores fairly they take about as long as each other.
        var tree = PartRules.TryCreate(Content.Parts, PartAdmissionTests.Dense(Content.Parts, 30), out var dense, out var error) ? dense! : throw new InvalidDataException(error);
        Admit("Warm", tree, Room(3));
        var took = new double[4];
        using var start = new Barrier(took.Length);
        var threads = Enumerable.Range(0, took.Length).Select(i => new Thread(() =>
        {
            var limits = Room(10 + i);
            start.SignalAndWait();
            var clock = Stopwatch.StartNew();
            Admit("At once", tree, limits);
            took[i] = clock.Elapsed.TotalMilliseconds;
        })).ToArray();
        foreach (var thread in threads) thread.Start();
        foreach (var thread in threads) thread.Join();
        output.WriteLine($"four admissions at once: {string.Join(", ", took.Select(t => t.ToString("F1")))} ms");
        Assert.True(took.Max() < 2.5 * took.Min(), $"the slowest admission took {took.Max():F1} ms, the fastest {took.Min():F1} ms");
    }

    [Fact]
    public void TheQuickRefusalNeverChangesTheSpacingAndCountsNoMoreThanThePreflightCharges()
    {
        var limits = Content.ShipRules.Limits;
        var grid = Content.Parts.ShieldGrid;
        var trees = new List<(string Name, PartTree Tree)>();
        foreach (var name in new[] { "skiff", "prospector", "modules" }) trees.Add((name, PartShieldCostProbe.Example(name)));
        foreach (var name in new[] { "spineS", "spineM", "original", "trusses", "span", "dense" }) trees.Add((name, PartShieldCostProbe.LimitTree(name)));
        for (var seed = 1; seed <= 3; seed++) trees.Add(($"wideS {seed}", PartShieldCostProbe.LimitTree("wideS", seed)));
        trees.Add(("wideM 4", PartShieldCostProbe.LimitTree("wideM", 4)));
        trees.Add(("random 100", PartShieldCostProbe.RandomTree(100)));
        var quick = new PartShieldSurface();
        var whole = new PartShieldSurface { Exhaustive = true };
        int refusedEarly = 0, compared = 0;
        foreach (var (name, tree) in trees)
        {
            var boxes = HullCollider.Expand(tree);
            // Less room as well, so that more spacings are refused and each kind of refusal is met.
            foreach (var room in new[] { limits.SurfaceVertices, limits.SurfaceVertices / 3 })
            {
                var step = whole.Fit(boxes, limits.Shield, room, limits.SurfaceIndices, 0, grid);
                var reason = whole.Work.Overflow;
                Assert.Equal(step, quick.Fit(boxes, limits.Shield, room, limits.SurfaceIndices, 0, grid));
                Assert.Equal(reason, quick.Work.Overflow);
                foreach (var spacing in grid.Steps)
                {
                    var one = new PartShieldGrid([spacing], grid.Tiles, grid.References);
                    var lines = quick.Crossings(boxes, spacing, int.MaxValue);
                    if (spacing < step || step < 0)
                    {
                        refusedEarly += lines > room ? 1 : 0;
                        continue;
                    }

                    // Where the preflight finds room, the lines counted are no more than it charged.
                    if (whole.Fit(boxes, limits.Shield, room, limits.SurfaceIndices, 0, one) < 0) continue;
                    Assert.True(lines <= whole.Work.Vertices, $"{name} at {spacing} m: {lines} lines against {whole.Work.Vertices} charged");
                    Assert.True(lines > 0);
                    compared++;
                }
            }
        }

        output.WriteLine($"{trees.Count} trees: {refusedEarly} spacings refused by the count of lines, {compared} spacings with room compared");
        Assert.True(refusedEarly > 10 && compared > 100);
    }
}
