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

    /// <summary>
    /// What a hull draws of its design's list: the parts it still has, less the modules under a closed bay's cover.
    /// A module whose bay was shot away is in the open, a wreck of its own, and is drawn. No memory a hull.
    /// </summary>
    [Fact]
    public void AHullDrawsNoModuleUnderAClosedCoverUnlessItsBayIsGone()
    {
        var draft = new PartDraft(Ship.Parts!, 8);
        for (var i = 0; i < draft.Count; i++)
            if (draft.Option(i, PartOption.Cover) == PartOption.Open)
                Assert.Equal(PartEdit.Done, draft.SetOption(i, PartOption.Cover, PartOption.Closed));
        var tree = draft.Tree;
        var design = HullDesign.OfParts("Covered", HullClass.Ship, Vector3.One, tree, Content.Rules, Content.ShipRules.Limits);
        var list = WorldView.ListPartHulls([design], out _, out var longest)[0]!;
        Assert.Equal(tree.Parts.Length, longest);
        var covered = 0;
        for (var i = 0; i < list.Length; i++)
        {
            Assert.Equal(PartCovers.Over(tree, i) >= 0, list[i].Covered);
            if (list[i].Covered) covered++;
        }

        Assert.Equal(3, PartCovers.Count(tree));
        Assert.True(covered >= 3, $"only {covered} modules under the Skiff's three covers");

        // The open Skiff draws every part.
        var open = WorldView.ListPartHulls([Ship], out _, out _)[0]!;
        Assert.DoesNotContain(open, part => part.Covered);
        var left = new ShipPartDraw[longest];
        Span<ulong> alive = stackalloc ulong[BlockSet.WordCount(list.Length)];
        alive.Fill(ulong.MaxValue);
        Assert.Equal(open.Length, WorldView.PartsLeft(open, Ship.Parts!, alive, left));

        // Whole, the covered ship draws all but its covered modules, and none of what it draws is covered.
        Assert.Equal(list.Length - covered, WorldView.PartsLeft(list, tree, alive, left));
        Assert.DoesNotContain(left[..(list.Length - covered)], part => part.Covered);

        // A bay shot away: its modules are drawn, the other bays' stay hidden.
        var module = Array.FindIndex(list, part => part.Covered);
        var bay = tree.Parts[module].Parent;
        var under = 0;
        for (var i = 0; i < list.Length; i++)
            if (PartCovers.Over(tree, i) == bay) under++;
        alive[bay >> 6] &= ~(1UL << (bay & 63));
        var count = WorldView.PartsLeft(list, tree, alive, left);
        Assert.Equal(list.Length - 1 - covered + under, count);
        Assert.DoesNotContain(left[..count], part => part.Covered);
        Assert.Contains(left[..count], part => ReferenceEquals(part.Part.Definition, list[module].Part.Definition) && part.Position == list[module].Position);

        // The lost module itself is not drawn, covered or not.
        alive[module >> 6] &= ~(1UL << (module & 63));
        Assert.Equal(count - 1, WorldView.PartsLeft(list, tree, alive, left));

        var probe = new AllocationProbe();
        var words = new ulong[BlockSet.WordCount(list.Length)];
        Array.Fill(words, ulong.MaxValue);
        var sum = 0;
        while (probe.Measuring())
            sum += WorldView.PartsLeft(list, tree, words, left);
        Assert.Equal(0, probe.Bytes);
        Assert.True(sum > 0);
        output.WriteLine($"COVERS Skiff: {list.Length} parts, {covered} under 3 covers, {list.Length - covered} drawn whole");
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
        // A ship of blocks has no list; the drones, ships of one part each, have theirs.
        for (var i = 0; i < lists.Length - 1; i++)
            if (i == Content.DroneDesign || i == Content.WorkDroneDesign) Assert.Single(lists[i]!);
            else Assert.Null(lists[i]);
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
        var blocks = WorldView.ListPartHulls(FleetContent.Value.Designs, out var none, out var nothing);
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
    public void APartIsDrawnWithItsShipsJumpMaterialAndDrawnOutAlongTheShipsLengthNotItsOwn()
    {
        // A part off the ship's axis, turned a quarter over, on a ship that is itself turned: the cases a stretch
        // about the part's own axis would get wrong.
        var at = new Vector3(40f, -12f, 300f);
        var turn = Quaternion.Normalize(new Quaternion(0.21f, -0.48f, 0.13f, 0.84f));
        var place = new Vector3(1.5f, -0.75f, 6f);
        var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2);
        var tint = new Vector3(0.5f);
        static Vector3 Drawn(MeshInstance instance, Vector3 point) => new(
            Vector3.Dot(new Vector3(instance.Row0.X, instance.Row0.Y, instance.Row0.Z), point) + instance.Row0.W,
            Vector3.Dot(new Vector3(instance.Row1.X, instance.Row1.Y, instance.Row1.Z), point) + instance.Row1.W,
            Vector3.Dot(new Vector3(instance.Row2.X, instance.Row2.Y, instance.Row2.Z), point) + instance.Row2.W);

        // Unstretched it is the pose every part ship was drawn by before a jump stretched one, to the bit, and the
        // material is whatever the hull says: its own jump's inside, or the opening that cuts it.
        var own = WorldView.Material(true, -1);
        var plain = ShipPartRenderer.Instance(at, turn, place, rotation, tint, own, 1f);
        var before = WorldView.MeshTransform(at + Vector3.Transform(place, turn), turn * rotation, Vector3.One, tint, own, 1);
        Assert.Equal((before.Row0, before.Row1, before.Row2, before.Tint), (plain.Row0, plain.Row1, plain.Row2, plain.Tint));
        Assert.Equal(own, plain.Tint.W);
        Assert.Equal(WorldView.Material(false, 3), ShipPartRenderer.Instance(at, turn, place, rotation, tint, WorldView.Material(false, 3), 2f).Tint.W);

        // Stretched, a point of the part's model goes where the same point of one mesh of the whole ship would:
        // its place in the ship first, that drawn out along the ship's length, then the ship's turn.
        foreach (var stretch in new[] { 0.25f, 3f, 40f })
        {
            var instance = ShipPartRenderer.Instance(at, turn, place, rotation, tint, own, stretch);
            var whole = WorldView.MeshTransform(at, turn, Vector3.One, tint, own, stretch);
            foreach (var point in new[] { Vector3.Zero, new Vector3(0.4f, 0.1f, -0.9f), new Vector3(-1.2f, 2f, 0.3f) })
            {
                var inShip = place + Vector3.Transform(point, rotation);
                var expected = Drawn(whole, inShip);
                var drawn = Drawn(instance, point);
                Assert.True((expected - drawn).Length() < 1e-3f * stretch, $"stretch {stretch}: {drawn} for {expected}");
            }

            // Along the ship's length, which for this part is not its own: the part's own long axis is not stretched.
            var along = Drawn(instance, Vector3.UnitY) - Drawn(instance, Vector3.Zero);
            var across = Drawn(instance, Vector3.UnitX) - Drawn(instance, Vector3.Zero);
            Assert.Equal(stretch, along.Length(), 3 * stretch * 1e-4f + 1e-4f);
            Assert.Equal(1f, across.Length(), 1e-4f);
        }
    }

    [Fact]
    public void ADesignThatIsNoPartShipIsRefused() =>
        Assert.Throws<ArgumentException>(() => MeshBuilder.PartHull(Content.Designs[Content.StarterDesign], Look, Parts));
}
