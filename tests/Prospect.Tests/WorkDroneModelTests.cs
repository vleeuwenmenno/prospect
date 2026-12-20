using System.Numerics;
using Prospect.Client.Render;
using Prospect.Engine.Jobs;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// The work drone's own model, drawn in place of the design's blocks: it stays about the box the blocks fill, lists
/// the design's thrusters as nozzles on its pods, keeps its changing lights as parts of their own, and belongs to the
/// work drone's design alone. The shipped drones are ships of parts (<see cref="PartDroneModelTests"/>); a work drone
/// of blocks is the test fleet's, which keeps the block path until block ships go.
/// </summary>
public sealed class WorkDroneModelTests
{
    private static readonly GameContent Content = FleetContent.Value;
    private static readonly PropulsionLook Look = PropulsionLook.Load();
    private static readonly HullDesign Drone = Content.Designs[Content.WorkDroneDesign];

    private static Vector3 P(MeshVertex v) => new(v.Position.X, v.Position.Y, v.Position.Z);

    private static (Vector3 Centre, Vector3 Half) Bounds()
    {
        var low = new Vector3(float.MaxValue);
        var high = new Vector3(float.MinValue);
        for (var b = 0; b < Drone.BlockCount; b++)
        {
            low = Vector3.Min(low, Drone.BlockOffsets[b] - Drone.BlockHalfExtents[b]);
            high = Vector3.Max(high, Drone.BlockOffsets[b] + Drone.BlockHalfExtents[b]);
        }
        return (0.5f * (low + high), 0.5f * (high - low));
    }

    [Fact]
    public void TheLookComesFromContentAndRefusesBadFigures()
    {
        var look = Assert.IsType<WorkDroneLook>(Look.WorkDrone);
        look.Check("propulsion.json");
        Assert.Throws<InvalidDataException>(() => new WorkDroneLook().Check("empty"));
        var text = File.ReadAllText(Prospect.Engine.IO.AppPaths.Content("visuals", "propulsion.json"));
        var folder = Directory.CreateTempSubdirectory("prospect-drone-look");
        try
        {
            var path = Path.Combine(folder.FullName, "propulsion.json");
            // A marking the stroke font cannot write, a pod that runs into the nose cap, and light that dims with work.
            foreach (var (from, to) in new[] { ("\"marking\": \"MD-7\"", "\"marking\": \"md?7\""), ("\"podAt\": -0.46", "\"podAt\": 0.9"), ("\"carryGlow\": 1.6", "\"carryGlow\": 0.1") })
            {
                Assert.Contains(from, text);
                File.WriteAllText(path, text.Replace(from, to));
                Assert.Throws<InvalidDataException>(() => PropulsionLook.Load(path));
            }
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [Fact]
    public void TheArrayBrightensWithCarryingAndTheStripsWithThrust()
    {
        var look = Look.WorkDrone!;
        // Only what the server says is carrying lights the array; nearness to a loose body does not.
        Assert.Equal(look.IdleGlow, look.ArrayLevel(false, 0.37f));
        for (var time = 0f; time < 3f; time += 0.05f)
        {
            Assert.InRange(look.ArrayLevel(true, time), look.CarryGlow * (1f - look.PulseDepth) - 1e-4f, look.CarryGlow * (1f + look.PulseDepth) + 1e-4f);
            Assert.True(look.ArrayLevel(true, time) > look.IdleGlow);
        }
        // A beam from the drone starts in the array's own light: on the tray's glowing plane, among its segments, under
        // the body rather than in a surface.
        var (centre, half) = Bounds();
        var array = PropulsionModels.WorkDroneArrayPoint(Drone, look);
        var vertices = new List<MeshVertex>();
        var stripVertices = new List<MeshVertex>();
        PropulsionModels.BuildWorkDroneGlow(Drone, look, vertices, [], stripVertices, []);
        Assert.All(vertices, vertex => Assert.Equal(array.Y, vertex.Position.Y, 4));
        Assert.InRange(array.X, vertices.Min(vertex => vertex.Position.X), vertices.Max(vertex => vertex.Position.X));
        Assert.InRange(array.Z, vertices.Min(vertex => vertex.Position.Z), vertices.Max(vertex => vertex.Position.Z));
        Assert.True(array.Y < centre.Y - half.Y * look.Height);
        Assert.Equal(look.IdleGlow, look.StripLevel(0f));
        Assert.Equal(look.ThrustGlow, look.StripLevel(1f));
        Assert.Equal(look.ThrustGlow, look.StripLevel(3f));
        Assert.True(look.StripLevel(0.5f) > look.IdleGlow && look.StripLevel(0.5f) < look.ThrustGlow);
    }

}

/// <summary>
/// The shipped drones, each a ship of one craft part: the part's model is the drone's own (the same builder a drone
/// of blocks is drawn by), built about the part's first hidden box, and every jet of the part is a nozzle on its pods,
/// one for one, leaving the ion plume.
/// </summary>
public sealed class PartDroneModelTests
{
    private static readonly GameContent Content = GameContent.Load();
    private static readonly PropulsionLook Look = PropulsionLook.Shared;

    public static TheoryData<bool> Drones => new() { false, true };

    private static HullDesign Of(bool work) => Content.Designs[work ? Content.WorkDroneDesign : Content.DroneDesign];

    private static WorkDroneLook LookOf(bool work) => work ? Look.WorkDrone! : Look.EscapeDrone!;

    private static (Vector3 Centre, Vector3 Half) Box(HullDesign design)
    {
        // The tree's root lies at the hull's origin, so the part's first box is in the hull's frame.
        var box = design.Parts!.Resolved[0].Box(0);
        var min = new Vector3(box.Min.X, box.Min.Y, box.Min.Z) / 1000f;
        var max = new Vector3(box.Max.X, box.Max.Y, box.Max.Z) / 1000f;
        return (0.5f * (min + max), 0.5f * (max - min));
    }

    private static Vector3 P(MeshVertex v) => new(v.Position.X, v.Position.Y, v.Position.Z);

    [Theory]
    [MemberData(nameof(Drones))]
    public void TheDroneIsOneCraftPartWhoseModelStaysAboutItsBox(bool work)
    {
        var design = Of(work);
        var tree = Assert.IsType<PartTree>(design.Parts);
        Assert.Single(tree.Resolved.ToArray());
        Assert.True(tree.Resolved[0].Definition.Craft);
        var vertices = new List<MeshVertex>();
        var indices = new List<uint>();
        Assert.True(PropulsionModels.BuildShipPart(tree.Resolved[0], tree.Catalog.Sizes, ShipPartLook.Current, vertices, indices));
        Assert.InRange(vertices.Count, 400, 6000);
        var (centre, half) = Box(design);
        var reach = Vector3.Zero;
        foreach (var vertex in vertices)
            reach = Vector3.Max(reach, Vector3.Abs(P(vertex) - centre));
        // As a drone of blocks about its blocks: as wide as the box, a little longer and flatter, the antenna above.
        Assert.InRange(reach.X / half.X, 0.9f, 1.02f);
        Assert.InRange(reach.Z / half.Z, 0.95f, 1.45f);
        Assert.InRange(reach.Y / half.Y, 0.5f, 1.3f);
        Assert.DoesNotContain(vertices, vertex => MathF.Abs(new Vector3(vertex.Normal.X, vertex.Normal.Y, vertex.Normal.Z).Length() - 1f) < 0.01f);
    }

    [Theory]
    [MemberData(nameof(Drones))]
    public void EveryJetIsANozzleOnAPodOneForOne(bool work)
    {
        var design = Of(work);
        var look = LookOf(work);
        var mesh = MeshBuilder.PartHull(design);
        var (centre, half) = Box(design);
        Assert.NotEmpty(design.PartNozzles.ToArray());
        Assert.Equal(design.PartNozzles.Length, mesh.Nozzles.Length);
        Assert.Equal(design.PartNozzles.Length, design.Parts!.Resolved[0].Definition.Nozzles.Length);
        var ion = Look.PlumeIndex(MeshBuilder.IonPlume);
        Span<int> perFacing = stackalloc int[Facings.Count];
        for (var i = 0; i < mesh.Nozzles.Length; i++)
        {
            var nozzle = mesh.Nozzles[i];
            Assert.Equal(i, nozzle.Index);
            Assert.Equal(0, nozzle.Block);
            Assert.Equal(FuelKind.None, nozzle.Fuel);
            Assert.Equal(ion, nozzle.Plume);
            Assert.True(nozzle.ExitRadius > 0);
            // The jet's own exit, pushing the way the part's nozzle points.
            Assert.Equal(design.PartNozzles[i].Exit, nozzle.Exit);
            Assert.True(Vector3.Dot(Facings.Vector(nozzle.Facing), design.PartNozzles[i].Out) > 0.99f);
            perFacing[(int)nozzle.Facing]++;
            // On a pod: outside the body's side, within the model's width; a sideways jet on its own side's pod.
            var across = MathF.Abs(nozzle.Exit.X - centre.X);
            Assert.InRange(across, half.X * look.Width - 1e-3f, half.X * (look.Width + look.PodWidth) + 1e-3f);
            if (Facings.Axis(nozzle.Facing) == 0)
                Assert.Equal(Facings.Sign(nozzle.Facing), MathF.Sign(nozzle.Exit.X - centre.X));
        }
        // Every way is pushed, and no two nozzles share a place.
        for (var f = 0; f < Facings.Count; f++)
            Assert.True(perFacing[f] > 0, $"no jet pushes {(BlockFacing)f}");
        for (var i = 0; i < mesh.Nozzles.Length; i++)
            for (var j = i + 1; j < mesh.Nozzles.Length; j++)
                Assert.True(Vector3.Distance(mesh.Nozzles[i].Exit, mesh.Nozzles[j].Exit) > 1e-3f || mesh.Nozzles[i].Facing != mesh.Nozzles[j].Facing);
    }

    [Fact]
    public void TheWorkDroneOfPartsKeepsItsLightsAndItsBeamStartsInTheArray()
    {
        var design = Of(true);
        var look = Look.WorkDrone!;
        var (centre, half) = Box(design);
        var array = new List<MeshVertex>();
        var arrayIndices = new List<uint>();
        var strips = new List<MeshVertex>();
        var stripIndices = new List<uint>();
        PropulsionModels.BuildWorkDroneGlow(design, look, array, arrayIndices, strips, stripIndices);
        Assert.Equal(look.BellySegments * 12, arrayIndices.Count);
        Assert.Equal(2 * 12, stripIndices.Count);
        var vertices = new List<MeshVertex>();
        PropulsionModels.BuildShipPart(design.Parts!.Resolved[0], design.Parts.Catalog.Sizes, ShipPartLook.Current, vertices, []);
        var lowest = vertices.Min(vertex => vertex.Position.Y);
        var widest = vertices.Max(vertex => MathF.Abs(vertex.Position.X - centre.X));
        Assert.All(array, vertex => Assert.True(vertex.Position.Y < lowest));
        Assert.All(strips, vertex => Assert.True(MathF.Abs(vertex.Position.X - centre.X) > widest));
        var point = PropulsionModels.WorkDroneArrayPoint(design, look);
        Assert.All(array, vertex => Assert.Equal(point.Y, vertex.Position.Y, 4));
        Assert.True(point.Y < centre.Y - half.Y * look.Height);
    }
}
