using System.Numerics;
using Prospect.Client.Render;
using Prospect.Client.World;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// What a client draws of a ship built of parts that is not its parts' own models: the design's entry in the mesh
/// catalogue, which holds no geometry and one nozzle a jet, so the plumes every hull has leave the part ship's
/// engines and thrusters where their models end.
/// </summary>
public sealed class PartShipDrawTests(ITestOutputHelper output)
{
    private static readonly GameContent Content = GameContent.Load().WithPartShip();
    private static readonly HullDesign Ship = Content.Designs[^1];
    private static readonly PropulsionLook Look = PropulsionLook.Load();
    private static readonly ShipPartLook Parts = ShipPartLook.Current;

    [Fact]
    public void ThePartShipsMeshHasNoGeometryAndANozzleForEveryJet()
    {
        Assert.NotNull(Ship.Parts);
        var mesh = MeshBuilder.PartHull(Ship, Look, Parts);
        Assert.Empty(mesh.Vertices);
        Assert.Empty(mesh.Indices);
        Assert.Equal(Ship.Flight.Radius, mesh.BoundingRadius);
        Assert.True(Ship.PartNozzles.Length > 6, $"the example ship has {Ship.PartNozzles.Length} jets");
        Assert.Equal(Ship.PartNozzles.Length, mesh.Nozzles.Length);

        var engines = 0;
        for (var i = 0; i < mesh.Nozzles.Length; i++)
        {
            var nozzle = mesh.Nozzles[i];
            var jet = Ship.PartNozzles[i];
            var role = Ship.Parts!.Resolved[nozzle.Block].Definition.Role;
            Assert.True(role is "engine" or "thruster", $"nozzle {i} is on a {role}");
            if (role == "engine") engines++;

            // The stand-in block of a part is the part: what says whether a nozzle's part is still there.
            Assert.Equal(jet.Part, nozzle.Block);
            Assert.Equal(jet.Exit, nozzle.Exit);
            Assert.Equal(i, nozzle.Index);
            Assert.Equal(FuelKind.Bipropellant, nozzle.Fuel);
            Assert.True(nozzle.ExitRadius > 0.02f && nozzle.ExitRadius < 0.5f * jet.ClassWidth, $"nozzle {i} is {nozzle.ExitRadius:0.000} m wide");
            Assert.True(nozzle.Plume >= 0, $"nozzle {i} has a plume the propulsion look knows");

            // A plume leaves along a hull axis: the one the jet's exhaust goes nearest to.
            var along = Vector3.Dot(Facings.Vector(nozzle.Facing), jet.Out);
            Assert.True(along > 0.57f, $"nozzle {i} faces {nozzle.Facing}, {along:0.00} along its exhaust");
        }

        Assert.Equal(1, engines);
    }

    [Fact]
    public void ANozzleLiesOnTheBoundsOfThePartItsModelIsDrawnIn()
    {
        var mesh = MeshBuilder.PartHull(Ship, Look, Parts);
        var worst = 0f;
        foreach (var nozzle in mesh.Nozzles)
        {
            var centre = Ship.BlockOffsets[nozzle.Block];
            var half = Ship.BlockHalfExtents[nozzle.Block];
            var out3 = Vector3.Abs(nozzle.Exit - centre) - half;
            var outside = Math.Max(out3.X, Math.Max(out3.Y, out3.Z));
            worst = Math.Max(worst, outside);

            // The exit is where the bell or the cup ends: on the part's own box, never out in space or deep inside it.
            Assert.True(outside < 0.05f, $"a nozzle of part {nozzle.Block} lies {outside:0.000} m outside its part");
            Assert.True(outside > -0.6f * Math.Min(half.X, Math.Min(half.Y, half.Z)) - 0.05f, $"a nozzle of part {nozzle.Block} lies {-outside:0.000} m inside its part");
        }

        output.WriteLine($"{mesh.Nozzles.Length} nozzles, the furthest {worst:0.000} m outside its part's bounds");
    }

    [Fact]
    public void ThePartRendererIsReadiedUnderTheCatalogueTheDesignsWereReadWith()
    {
        var lists = WorldView.ListPartHulls(Content.Designs, out var catalog, out var longest);

        // The tree's own catalogue, which is the content's: a second copy of the file is another set of definitions
        // and sizes, and the renderer finds a model by the definition object.
        Assert.Same(Ship.Parts!.Catalog, catalog);
        Assert.Same(Content.Parts, catalog);
        Assert.Equal(Content.Designs.Length, lists.Length);
        for (var i = 0; i < lists.Length - 1; i++)
            Assert.Null(lists[i]);
        var draws = lists[^1];
        Assert.NotNull(draws);
        Assert.Equal(Ship.Parts.Parts.Length, draws!.Length);
        Assert.Equal(draws.Length, longest);
        for (var i = 0; i < draws.Length; i++)
        {
            var definition = draws[i].Part.Definition;
            var found = false;
            foreach (var own in catalog!.Parts)
                found |= ReferenceEquals(own, definition);
            Assert.True(found, $"part {i} is drawn by a definition of another catalogue");
        }

        // Block ships alone ready no part renderer.
        var blocks = WorldView.ListPartHulls(GameContent.Load().Designs, out var none, out var nothing);
        Assert.Null(none);
        Assert.Equal(0, nothing);
        Assert.All(blocks, Assert.Null);

        // One renderer, one catalogue: a design read with another copy is left out, never built from the first's.
        var other = GameContent.Load().WithPartShip().Designs[^1];
        Assert.NotSame(Ship.Parts.Catalog, other.Parts!.Catalog);
        var mixed = WorldView.ListPartHulls([Ship, other], out var first, out _);
        Assert.Same(Ship.Parts.Catalog, first);
        Assert.NotNull(mixed[0]);
        Assert.Null(mixed[1]);
    }

    [Fact]
    public void ADesignThatIsNoPartShipIsRefused() =>
        Assert.Throws<ArgumentException>(() => MeshBuilder.PartHull(Content.Designs[Content.PodDesign], Look, Parts));
}
