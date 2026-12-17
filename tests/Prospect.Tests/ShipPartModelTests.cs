using System.Numerics;
using Prospect.Client.Render;
using Prospect.Client.World;
using Prospect.Engine.IO;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// The industrial ship parts of the ship rework, built from the shipped catalogue (<c>content/parts/industrial.json</c>)
/// and look (<c>content/visuals/ship_parts.json</c>): every part builds, stays about its hidden boxes, meets a part of
/// its class flush at every stack joint, has no faces that fight for a pixel, and grows by rule with its length.
/// </summary>
public sealed class ShipPartModelTests
{
    private static readonly PartCatalog Catalog = PartShowcase.LoadCatalog();
    private static readonly ShipPartLook Look = ShipPartLook.Load(AppPaths.Content("visuals", "ship_parts.json"));

    private static Vector3 P(MeshVertex v) => new(v.Position.X, v.Position.Y, v.Position.Z);

    // Every part of the catalogue as the sheet resolves it (procedural ones at the given steps), with its model.
    private static List<(ResolvedPart Part, List<MeshVertex> Vertices, List<uint> Indices)> Built(int steps = 3)
    {
        var sheet = PartShowcase.Sheet(Catalog, Look, null, steps);
        var built = new List<(ResolvedPart, List<MeshVertex>, List<uint>)>();
        foreach (var item in sheet.Items)
        {
            var vertices = new List<MeshVertex>();
            var indices = new List<uint>();
            Assert.True(PropulsionModels.BuildShipPart(item.Part, Catalog.Sizes, Look, vertices, indices), item.Part.Definition.Id);
            built.Add((item.Part, vertices, indices));
        }
        return built;
    }

    private static MeshVertex[] Triangles(ShipPartDraw item)
    {
        var mesh = new MeshData();
        Assert.True(PropulsionModels.BuildShipPart(item.Part, Catalog.Sizes, Look, mesh.Vertices, mesh.Indices));
        return PartModels.Soup(mesh.Vertices, mesh.Indices);
    }

    private static float Half(in ResolvedPart part) => Catalog.Sizes[part.Definition.Size].WidthMm / 2000f;

    private static string Name(in ResolvedPart part) => $"{part.Definition.Id} {part.Definition.Size}";

    [Theory]
    [InlineData("prospector.json", 12)]
    [InlineData("modules.json", 16)]
    public void TheShippedCatalogueAndExampleShipLoad(string file, int count)
    {
        Assert.Contains(Catalog.Parts.ToArray(), p => p.Role == "cockpit");
        var bytes = File.ReadAllBytes(AppPaths.Content("parts", file));
        Assert.True(PartBytes.TryJson(Catalog, bytes, out var tree, out var error), error);
        Assert.Equal(count, tree!.Parts.Length);
        var ship = PartShowcase.Ship(Catalog, Look, tree, file);
        Assert.All(ship.Items, item => Assert.NotEmpty(Triangles(item)));
    }

    [Fact]
    public void EveryRoleHasAModelInEveryClassTheCatalogueOffers()
    {
        var built = Built();
        foreach (var role in ShipPartLook.Roles)
            Assert.Contains(built, b => b.Part.Definition.Role == role);
        Assert.Equal(Catalog.Parts.ToArray().Count(p => ShipPartLook.Roles.Contains(p.Role)), built.Count);
        foreach (var (part, vertices, indices) in built)
        {
            Assert.True(indices.Count >= 300, $"{Name(part)} has only {indices.Count / 3} triangles");
            Assert.Equal(0, indices.Count % 3);
            Assert.All(vertices, v => Assert.True(float.IsFinite(v.Position.X) && float.IsFinite(v.Position.Y) && float.IsFinite(v.Position.Z)));
        }
    }

    [Theory]
    [InlineData("S", "S", "S1")]
    [InlineData("M", "M", "M1")]
    [InlineData("M", "S", "S1")]
    [InlineData("M", "S", "S2")]
    public void EachModuleFitsTheClearVolumeOfItsSlot(string baySize, string size, string slot)
    {
        foreach (var role in new[] { "reactor", "battery", "gyro", "shield", "ftl" })
        {
            PartInstance[] parts =
            [
                new("cockpit", baySize),
                new("serviceBay", baySize, 0, 0, new("tail", "nose")),
                new(role, size, 0, 1, new(slot))
            ];
            Assert.True(PartRules.TryCreate(Catalog, parts, out var tree, out var error), error);
            var ship = PartShowcase.Ship(Catalog, Look, tree!, role);
            var bayVertices = Triangles(ship.Items[1]);
            var bay = ship.Items[1];
            var module = ship.Items[2];
            var intoBay = Quaternion.Conjugate(bay.Rotation);
            var socket = Vector3.Transform(module.Position - bay.Position, intoBay);
            var rotation = intoBay * module.Rotation;
            var h = Half(bay.Part);
            var box = bay.Part.Box(0);
            var centre = (box.Max.Z + box.Min.Z) / 2000f;
            // Clear from the deck to the lip, between the lifting rails and end walls.
            // Each small socket in a pair owns only its half of the opening.
            var low = new Vector3(slot == "S2" ? 0 : -.63f * h, socket.Y, centre - .7f * h);
            var high = new Vector3(baySize != size && slot == "S1" ? 0 : .63f * h, h, centre + .7f * h);
            const float Epsilon = 1e-5f;
            foreach (var vertex in Triangles(module))
            {
                var p = socket + Vector3.Transform(P(vertex), rotation);
                for (int axis = 0; axis < 3; axis++)
                    Assert.InRange(p[axis], low[axis] - Epsilon, high[axis] + Epsilon);
            }
            // Even the bounding box of each bay triangle must stay out of that space.
            for (int i = 0; i < bayVertices.Length; i += 3)
            {
                var a = P(bayVertices[i]);
                var b = P(bayVertices[i + 1]);
                var c = P(bayVertices[i + 2]);
                var min = Vector3.Min(a, Vector3.Min(b, c));
                var max = Vector3.Max(a, Vector3.Max(b, c));
                bool outside = false;
                for (int axis = 0; axis < 3; axis++)
                    outside |= min[axis] >= high[axis] - Epsilon || max[axis] <= low[axis] + Epsilon;
                Assert.True(outside, $"{baySize} bay triangle {i / 3} reaches into {slot} at {a}");
            }
        }
    }

    [Fact]
    public void BareModulesStandOnTheirBasesAndFitTheirBoxesWithoutAMargin()
    {
        var built = Built();
        var bayIndices = built.Where(p => p.Part.Definition.Role == "serviceBay").Max(p => p.Indices.Count);
        foreach (var (part, vertices, indices) in built)
        {
            if (part.Definition.Module is null) continue;
            Assert.True(indices.Count <= bayIndices, $"{Name(part)} exceeds the largest service bay triangle count");
            var box = part.Box(0);
            Assert.Equal(0f, vertices.Min(v => v.Position.Z));
            foreach (var vertex in vertices)
            {
                var p = P(vertex) * 1000f;
                Assert.InRange(p.X, box.Min.X, box.Max.X);
                Assert.InRange(p.Y, box.Min.Y, box.Max.Y);
                Assert.InRange(p.Z, box.Min.Z, box.Max.Z);
            }
            var sheet = PartShowcase.Sheet(Catalog, Look, part.Definition.Size, roleFilter: part.Definition.Role);
            Assert.Same(part.Definition, Assert.Single(sheet.Items).Part.Definition);
        }
    }

    [Fact]
    public void EveryModelStaysAboutItsHiddenBoxes()
    {
        foreach (var (part, vertices, _) in Built())
        {
            var margin = Look.DetailMargin * Half(part) + 1e-3f;
            var low = new Vector3(float.MaxValue);
            var high = new Vector3(float.MinValue);
            foreach (var v in vertices)
            {
                var p = P(v);
                low = Vector3.Min(low, p);
                high = Vector3.Max(high, p);
                var inside = false;
                for (var b = 0; b < part.Definition.Boxes.Length && !inside; b++)
                {
                    var box = part.Box(b);
                    var min = new Vector3(box.Min.X, box.Min.Y, box.Min.Z) / 1000f - new Vector3(margin);
                    var max = new Vector3(box.Max.X, box.Max.Y, box.Max.Z) / 1000f + new Vector3(margin);
                    inside = p.X >= min.X && p.Y >= min.Y && p.Z >= min.Z && p.X <= max.X && p.Y <= max.Y && p.Z <= max.Z;
                }
                Assert.True(inside, $"{Name(part)}: {p} lies past its boxes by more than the margin");
            }
            // The model fills its boxes: on every axis it reaches within the margin of their outer faces.
            var boxLow = new Vector3(float.MaxValue);
            var boxHigh = new Vector3(float.MinValue);
            for (var b = 0; b < part.Definition.Boxes.Length; b++)
            {
                var box = part.Box(b);
                boxLow = Vector3.Min(boxLow, new Vector3(box.Min.X, box.Min.Y, box.Min.Z) / 1000f);
                boxHigh = Vector3.Max(boxHigh, new Vector3(box.Max.X, box.Max.Y, box.Max.Z) / 1000f);
            }
            for (var axis = 0; axis < 3; axis++)
            {
                Assert.True(low[axis] <= boxLow[axis] + margin, $"{Name(part)} falls short of its boxes on axis {axis} (low)");
                Assert.True(high[axis] >= boxHigh[axis] - margin, $"{Name(part)} falls short of its boxes on axis {axis} (high)");
            }
        }
    }

    [Fact]
    public void JointFacesOfOneClassAreTheSameOutlineAndMeetFlush()
    {
        // The points in a stack joint's plane, rounded to a tenth of a millimetre, for every joint on the part's axis.
        var faces = new Dictionary<string, (string Part, HashSet<(int, int)> Points)>();
        Span<Vector2> corners = stackalloc Vector2[8];
        foreach (var (part, vertices, _) in Built())
        {
            for (var n = 0; n < part.Definition.Nodes.Length; n++)
            {
                var node = part.Node(n);
                // A part set on a surface stands on its own base, not on a class's flange.
                if (node.Kind != PartJoin.Stack || node.OnSurface || node.At.X != 0 || node.At.Y != 0)
                    continue;
                var plane = node.At.Z / 1000f;
                var half = Catalog.Sizes[node.Size].WidthMm / 2000f;
                var cut = half * Look.Chamfer;
                var points = new HashSet<(int, int)>();
                foreach (var v in vertices)
                {
                    var p = P(v);
                    if (MathF.Abs(p.Z - plane) > 1e-4f)
                        continue;
                    // Nothing in the plane reaches past the class's outline: a square with its corners cut.
                    var ax = MathF.Abs(p.X);
                    var ay = MathF.Abs(p.Y);
                    Assert.True(ax <= half + 1e-4f && ay <= half + 1e-4f && ax + ay <= 2f * half - cut + 1e-4f,
                        $"{Name(part)} node {node.Id}: {p} lies outside the {node.Size} outline");
                    points.Add(((int)MathF.Round(p.X * 1e4f), (int)MathF.Round(p.Y * 1e4f)));
                }
                // The outline's eight corners are there, so the rim fills the outline.
                corners[0] = new(half, half - cut); corners[1] = new(half - cut, half); corners[2] = new(cut - half, half); corners[3] = new(-half, half - cut);
                corners[4] = new(-half, cut - half); corners[5] = new(cut - half, -half); corners[6] = new(half - cut, -half); corners[7] = new(half, cut - half);
                foreach (var c in corners)
                    Assert.Contains(((int)MathF.Round(c.X * 1e4f), (int)MathF.Round(c.Y * 1e4f)), points);
                if (faces.TryGetValue(node.Size, out var first))
                    Assert.True(first.Points.SetEquals(points), $"{Name(part)} node {node.Id} differs from {first.Part}'s {node.Size} joint face");
                else
                    faces[node.Size] = ($"{Name(part)} node {node.Id}", points);
            }
        }
        Assert.True(faces.ContainsKey("S") && faces.ContainsKey("M"));
    }

    [Fact]
    public void NoTwoFacesOfAPartFightForAPixel()
    {
        // The shortest length and a longer one, which has ribs, frames and bands between its steps.
        foreach (var (part, vertices, indices) in Built(1).Concat(Built(3)))
        { var fight = ModelFaces.Fight(vertices, indices); Assert.True(fight is null, $"{Name(part)}: {fight}"); }
    }

    [Fact]
    public void ProceduralLengthAddsTheSameGeometryEveryStep()
    {
        foreach (var definition in Catalog.Parts)
        {
            if (definition.Length is not { } length || !ShipPartLook.Roles.Contains(definition.Role))
                continue;
            var counts = new List<int>();
            var first = Math.Max(length.MinSteps, 2);
            for (var steps = first; steps < first + 3 && steps <= length.MaxSteps; steps++)
            {
                var part = Built(steps).First(b => b.Part.Definition == definition);
                Assert.Equal(steps * length.StepMm, part.Part.LengthMm);
                var far = part.Vertices.Max(v => v.Position.Z);
                var near = part.Vertices.Min(v => v.Position.Z);
                Assert.Equal(part.Part.LengthMm / 1000f, far, 3);
                Assert.Equal(0f, near, 3);
                counts.Add(part.Vertices.Count);
            }
            Assert.Equal(3, counts.Count);
            Assert.True(counts[1] > counts[0], $"{definition.Id} {definition.Size} does not grow with its length");
            Assert.True(counts[1] - counts[0] == counts[2] - counts[1], $"{definition.Id} {definition.Size} grows unevenly: {string.Join(", ", counts)} vertices");
        }
    }

    [Fact]
    public void TheLookIsValidatedOnLoad()
    {
        var text = File.ReadAllText(AppPaths.Content("visuals", "ship_parts.json"));
        var folder = Directory.CreateTempSubdirectory("prospect-ship-parts");
        try
        {
            var path = Path.Combine(folder.FullName, "ship_parts.json");
            File.WriteAllText(path, text);
            ShipPartLook.Load(path);
            // A chamfer that eats the outline, a colour past one, a bell wider than its box, an oversized cooling slot and a broken file.
            foreach (var (from, to) in new[] { ("\"chamfer\": 0.3", "\"chamfer\": 0.8"), ("\"accent\": [0.80", "\"accent\": [1.80"), ("\"bellExit\": 0.86", "\"bellExit\": 0.99"), ("\"coolingSlot\": 0.28", "\"coolingSlot\": 1.2"), ("\"driveCoils\": 3", "\"driveCoils\": 0"), ("{", "[") })
            {
                Assert.Contains(from, text);
                File.WriteAllText(path, ReplaceFirst(text, from, to));
                Assert.Throws<InvalidDataException>(() => ShipPartLook.Load(path));
            }
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [Fact]
    public void TheSheetLaysEveryPartOutApart()
    {
        var sheet = PartShowcase.Sheet(Catalog, Look);
        Assert.Equal(Catalog.Parts.ToArray().Count(p => ShipPartLook.Roles.Contains(p.Role)), sheet.Items.Length);
        Assert.All(PartShowcase.Sheet(Catalog, Look, "S").Items, item => Assert.Equal("S", item.Part.Definition.Size));
        Assert.Throws<InvalidDataException>(() => PartShowcase.Sheet(Catalog, Look, "XL"));
        Assert.True(sheet.Radius > 5f);
    }

    private static string ReplaceFirst(string text, string from, string to)
    {
        var at = text.IndexOf(from, StringComparison.Ordinal);
        return text[..at] + to + text[(at + from.Length)..];
    }
}
