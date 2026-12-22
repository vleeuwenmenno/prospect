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
    private static readonly PartCatalog Catalog = PartCatalog.Load(File.ReadAllText(AppPaths.Content("parts", "industrial.json")));
    private static readonly ShipPartLook Look = ShipPartLook.Load(AppPaths.Content("visuals", "ship_parts.json"));

    private static Vector3 P(MeshVertex v) => new(v.Position.X, v.Position.Y, v.Position.Z);

    // Every part of the catalogue as the sheet resolves it (procedural ones at the given steps), with its model.
    private static List<(ResolvedPart Part, List<MeshVertex> Vertices, List<uint> Indices)> Built(int steps = 3, string? size = null, string? role = null)
    {
        var sheet = PartShowcase.Sheet(Catalog, Look, size, steps, role);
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

    private static string Name(in ResolvedPart part) => $"{part.Definition.Id} {part.Definition.Size}{(PartCovers.Closed(part) ? " closed" : "")}{(PartCovers.Sleek(part) ? " sleek" : "")}";

    [Fact]
    public void EveryPartWithAModelIsSharedAndTheShowcaseShipStaysOutOfTheIdentity()
    {
        var content = GameContent.Load();
        using var copy = new ContentCopy();
        foreach (var file in new[] { "parts/hauler.json", "visuals/ship_parts.json" })
            copy.Write(file, "invalid");
        var without = copy.Load();
        Assert.Equal(content.Identity, without.Identity);
        Assert.Equal(content.SaveIdentity, without.SaveIdentity);
        static (string Id, string Size)[] Keys(PartCatalog catalog) => catalog.Parts.ToArray().Select(p => (p.Id, p.Size)).ToArray();
        var shared = Keys(content.Parts);
        Assert.Equal(shared, Keys(without.Parts));
        var workshop = new PartWorkshop();
        Assert.Equal(shared, Keys(workshop.Catalog));
        // No catalogue beside the shared one: what a sheet draws is what a session flies and the workshop offers.
        Assert.Equal(shared, Keys(Catalog));
        Assert.False(File.Exists(AppPaths.Content("parts", "industrial_round2.json")));
        foreach (var id in new[] { "cargoRack", "tractorBeam", "miningLaser", "oreHopper", "oreBin", "droneBay", "gasScanner", "asteroidScanner", "asteroidLocator", "advancedLocator", "sensorMast" })
        {
            Assert.Contains((id, "S"), shared);
            Assert.Contains((id, "M"), shared);
            Assert.True(workshop.Look.Cards.ContainsKey(id), id);
        }

        // The showcase ship is a tree of the shared catalogue, and no hull: it carries both kinds of locator.
        var bytes = File.ReadAllBytes(AppPaths.Content("parts", "hauler.json"));
        Assert.True(PartBytes.TryJson(content.Parts, bytes, out var tree, out var error), error);
        Assert.Equal(PartRefusal.MixedLocators, PartAdmission.Check(tree!, out _));
    }

    [Theory]
    [InlineData("hauler.json")]
    [InlineData("outrigger.json")]
    public void EveryJointPassesTheWorkshopOverlapCheck(string file)
    {
        var bytes = File.ReadAllBytes(AppPaths.Content("parts", file));
        Assert.True(PartBytes.TryJson(Catalog, bytes, out var tree, out var error), error);
        // Prefixes of a canonical tree keep the same parent indices.
        for (int i = 1; i < tree!.Parts.Length; i++)
        {
            Assert.True(PartRules.TryCreate(Catalog, tree.Parts[..i], out var prefix, out error), error);
            var draft = new PartDraft(prefix!);
            var item = tree.Parts[i];
            Assert.Equal(PartEdit.Done, draft.Hold(item.Type, item.Size, item.Steps));
            Assert.Equal(PartEdit.Done, draft.Check(item.Parent, item.Join).Result);
        }
    }

    // Use the bounding box of every triangle so that even a panel whose corners are
    // outside the opening cannot bridge it. The path extends beyond the lip.
    private static void Clear(ShipPartDraw item, Vector3 low, Vector3 high)
    {
        var vertices = Triangles(item);
        for (int i = 0; i < vertices.Length; i += 3)
        {
            var a = P(vertices[i]);
            var b = P(vertices[i + 1]);
            var c = P(vertices[i + 2]);
            var min = Vector3.Min(a, Vector3.Min(b, c));
            var max = Vector3.Max(a, Vector3.Max(b, c));
            bool outside = false;
            for (int axis = 0; axis < 3; axis++)
                outside |= min[axis] >= high[axis] - 1e-5f || max[axis] <= low[axis] + 1e-5f;
            Assert.True(outside, $"{Name(item.Part)} triangle {i / 3} reaches into the opening at {a}");
        }
    }

    [Theory]
    [InlineData("S", 3)]
    [InlineData("M", 6)]
    public void TheEntirePackedGridCanPassThroughTheRack(string size, int across)
    {
        var cargo = Look.Instruments.Cargo;
        for (int steps = 2; steps <= 6; steps++)
        {
            var racks = PartShowcase.Sheet(Catalog, Look, size, steps, "cargoRack").Items;
            Assert.Equal(2, racks.Length);
            var grid = new GridSize(across, across, 2 * steps - 1);
            var units = CargoPacking.Capacity(cargo, grid, cargo.UnitSize);
            Assert.Equal(across * across * (2 * steps - 1), units);
            var largest = CargoPacking.Largest(cargo, grid, cargo.UnitSize);
            Assert.Equal(size == "S" ? "M" : steps == 2 ? "XL" : "XXL", cargo.Sizes[largest].Name);
            Assert.True(CargoPacking.TryPack(cargo, grid, cargo.UnitSize, [largest], new byte[units], new CargoPlacement[1]));
            var half = across * cargo.UnitSize / 2;
            foreach (var rack in racks)
            {
                var end = (rack.Part.LengthMm / 1000f - grid.Z * cargo.UnitSize) / 2;
                Clear(rack, new(-half, -half, end), new(half, float.PositiveInfinity, steps - end));
            }
        }
    }

    [Theory]
    [InlineData("S")]
    [InlineData("M")]
    public void TheIntakeAndLaunchPathAreClear(string size)
    {
        var content = GameContent.Load();
        var hoppers = PartShowcase.Sheet(Catalog, Look, size, roleFilter: "oreHopper").Items;
        var bays = PartShowcase.Sheet(Catalog, Look, size, roleFilter: "droneBay").Items;
        Assert.Equal(2, hoppers.Length);
        Assert.Equal(2, bays.Length);
        var h = Half(bays[0].Part);
        var throat = content.Mining.ChunkIntakeMetres * h / 2;
        foreach (var hopper in hoppers) Clear(hopper, new(-throat, -throat, h - throat), new(throat, float.PositiveInfinity, h + throat));
        var drone = content.Designs[content.WorkDroneDesign];
        var half = .55f * h;
        var p = drone.BlockHalfExtents[0];
        Assert.True(p.X < half && p.Y < half && p.Z < half);
        foreach (var bay in bays) Clear(bay, new(-half, -.48f * h, h - half), new(half, float.PositiveInfinity, h + half));
    }

    [Theory]
    [InlineData("prospector.json", 12)]
    [InlineData("modules.json", 16)]
    [InlineData("hauler.json", 24)]
    [InlineData("skiff.json", 21)]
    [InlineData("freighter.json", 23)]
    [InlineData("miner.json", 32)]
    [InlineData("surveyor.json", 33)]
    [InlineData("outrigger.json", 17)]
    public void TheShippedCatalogueAndExampleShipLoad(string file, int count)
    {
        Assert.Contains(Catalog.Parts.ToArray(), p => p.Role == "cockpit");
        var bytes = File.ReadAllBytes(AppPaths.Content("parts", file));
        Assert.True(PartBytes.TryJson(Catalog, bytes, out var tree, out var error), error);
        Assert.Equal(count, tree!.Parts.Length);
        var ship = PartShowcase.Ship(Catalog, Look, tree, file);
        Assert.All(ship.Items, item => Assert.NotEmpty(Triangles(item)));
    }

    // How many models of a definition the sheet shows: every combination of skin and cover.
    private static int Shown(PartDefinition p) => (p.Option(PartOption.Cover) >= 0 ? 2 : 1) * (p.Option(PartOption.Skin) >= 0 ? 2 : 1);

    [Fact]
    public void EveryRoleHasAModelInEveryClassTheCatalogueOffers()
    {
        var built = Built();
        foreach (var role in ShipPartLook.Roles)
            Assert.Contains(built, b => b.Part.Definition.Role == role);
        Assert.Equal(Catalog.Parts.ToArray().Sum(p => !ShipPartLook.Roles.Contains(p.Role) ? 0 : Shown(p)), built.Count);
        foreach (var group in built.GroupBy(b => (b.Part.Definition, Closed: PartCovers.Closed(b.Part))))
        {
            var industrial = Assert.Single(group, b => !PartCovers.Sleek(b.Part));
            if (group.Key.Definition.Option(PartOption.Skin) < 0) continue;
            var sleek = Assert.Single(group, b => PartCovers.Sleek(b.Part));
            Assert.NotEqual(industrial.Indices.Count, sleek.Indices.Count);
        }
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
        foreach (var skin in new[] { default(PartChoices), default(PartChoices).With(PartOption.Skin, PartOption.Sleek) })
            foreach (var role in new[] { "reactor", "battery", "gyro", "shield", "ftl" })
            {
                PartInstance[] parts =
                [
                    new("cockpit", baySize),
                new("serviceBay", baySize, 0, 0, new("tail", "nose"), skin),
                new(role, size, 0, 1, new(slot), skin)
                ];
                Assert.True(PartRules.TryCreate(Catalog, parts, out var tree, out var error), error);
                var ship = PartShowcase.Ship(Catalog, Look, tree!, role);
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
                Clear(bay, low, high);
            }
    }

    [Fact]
    public void SurfacePartsStandOnTheirBasesAndFitTheirBoxesWithoutAMargin()
    {
        var built = Built();
        var bayIndices = built.Where(p => p.Part.Definition.Role == "serviceBay").Max(p => p.Indices.Count);
        foreach (var (part, vertices, indices) in built)
        {
            if (!part.Definition.Nodes.Any(n => n.OnSurface) || part.Definition.Role == "thruster") continue;
            Assert.True(indices.Count <= bayIndices, $"{Name(part)} exceeds the largest service bay triangle count");
            Assert.Equal(0f, vertices.Min(v => v.Position.Z));
            foreach (var vertex in vertices)
            {
                var p = P(vertex) * 1000f;
                Assert.True(Enumerable.Range(0, part.Definition.Boxes.Length).Any(i =>
                {
                    var box = part.Box(i);
                    return p.X >= box.Min.X && p.X <= box.Max.X && p.Y >= box.Min.Y && p.Y <= box.Max.Y
                        && p.Z >= box.Min.Z && p.Z <= box.Max.Z;
                }), $"{Name(part)}: {p} mm lies outside its boxes");
            }
            var sheet = PartShowcase.Sheet(Catalog, Look, part.Definition.Size, roleFilter: part.Definition.Role);
            Assert.Equal(Shown(part.Definition), sheet.Items.Length);
            Assert.All(sheet.Items, item => Assert.Same(part.Definition, item.Part.Definition));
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
        Assert.True(faces.ContainsKey("XS") && faces.ContainsKey("S") && faces.ContainsKey("M"));
    }

    [Fact]
    public void NoTwoFacesOfAPartFightForAPixel()
    {
        // The shortest length and a longer one, which has ribs, frames and bands between its steps.
        Assert.All(Built(1).Concat(Built(3)), item =>
        { var fight = ModelFaces.Fight(item.Vertices, item.Indices); Assert.True(fight is null, $"{Name(item.Part)}: {fight}"); });
    }

    [Fact]
    public void ProceduralLengthAddsTheSameGeometryEveryStep()
    {
        foreach (var definition in Catalog.Parts)
        {
            if (definition.Length is not { } length || !ShipPartLook.Roles.Contains(definition.Role))
                continue;
            foreach (bool sleek in new[] { false, true })
            {
                var counts = new List<int>();
                var first = Math.Max(length.MinSteps, 2);
                for (var steps = first; steps < first + 3 && steps <= length.MaxSteps; steps++)
                {
                    var part = Built(steps, definition.Size, definition.Role).Single(b => PartCovers.Sleek(b.Part) == sleek);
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
            foreach (var (from, to) in new[] { ("\"chamfer\": 0.3", "\"chamfer\": 0.8"), ("\"accent\": [0.80", "\"accent\": [1.80"), ("\"bellExit\": 0.86", "\"bellExit\": 0.99"), ("\"coolingSlot\": 0.28", "\"coolingSlot\": 1.2"), ("\"driveCoils\": 3", "\"driveCoils\": 0"), ("\"rackRollers\": 4", "\"rackRollers\": 0"),
                // A cover narrower than the bay it lies over, one that stands past the detail margin, one that reaches
                // the bulkheads' joint planes, and stripes too few to read.
                ("\"halfWidth\": 0.94", "\"halfWidth\": 0.7"), ("\"top\": 0.95", "\"top\": 1.2"), ("\"endGap\": 0.03", "\"endGap\": 0"), ("\"stripes\": 9", "\"stripes\": 1"),
                // Fractures as dark as black or darker, which would carry over into the dent the instance names; creases
                // deeper than the dent; a finer model with no triangles to spare.
                ("\"depth\": 0.92", "\"depth\": 1"), ("\"crumple\": 0.8", "\"crumple\": 1.5"), ("\"triangles\": 16000", "\"triangles\": 10"),
                ("{", "[") })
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

    /// <summary>
    /// A closed bay is the open bay with a cover added: the bay's own geometry is the same to the vertex, and the
    /// cover lies between the bulkheads (never on a stack joint's plane), across the whole width of the slots and
    /// over the top of everything the open bay draws, in every class and at every length a bay is made in.
    /// </summary>
    [Fact]
    public void ABaysCoverIsAddedToTheBayAndLiesOverItsSlots()
    {
        var bays = Built(role: "serviceBay");
        Assert.Equal(8, bays.Count);
        foreach (bool sleek in new[] { false, true })
            foreach (var size in new[] { "S", "M" })
            {
                var open = bays.Single(b => b.Part.Definition.Size == size && PartCovers.Sleek(b.Part) == sleek && !PartCovers.Closed(b.Part));
                var closed = bays.Single(b => b.Part.Definition.Size == size && PartCovers.Sleek(b.Part) == sleek && PartCovers.Closed(b.Part));
                Assert.Same(open.Part.Definition, closed.Part.Definition);
                Assert.Equal(open.Vertices, closed.Vertices.GetRange(0, open.Vertices.Count));
                Assert.Equal(open.Indices, closed.Indices.GetRange(0, open.Indices.Count));
                var cover = closed.Vertices.GetRange(open.Vertices.Count, closed.Vertices.Count - open.Vertices.Count).Select(P).ToArray();
                Assert.NotEmpty(cover);
                float h = Half(open.Part), length = open.Vertices.Max(v => v.Position.Z);

                // Between the bulkheads: the joint planes at both ends keep the class's outline and nothing else.
                Assert.True(cover.Min(v => v.Z) > 0.01f * h, $"{size}: the cover reaches the nose joint");
                Assert.True(cover.Max(v => v.Z) < length - 0.01f * h, $"{size}: the cover reaches the tail joint");
                Assert.True(cover.Max(v => v.Z) - cover.Min(v => v.Z) > length * 0.8f, $"{size}: the cover leaves the bay's ends open");

                // Over every slot, and above everything the open bay draws between its bulkheads.
                foreach (var node in open.Part.Definition.Nodes)
                {
                    if (node.Kind != PartJoin.Slot) continue;
                    PropulsionModels.NodeFrame(node, out var at, out _, out _, out _);
                    Assert.True(cover.Min(v => v.X) < at.X && cover.Max(v => v.X) > at.X, $"{size}: slot {node.Id} lies beside the cover");
                    Assert.True(cover.Max(v => v.Y) > at.Y, $"{size}: slot {node.Id} lies above the cover");
                }

                float z0 = cover.Min(v => v.Z), z1 = cover.Max(v => v.Z);
                float inside = open.Vertices.Select(P).Where(v => v.Z > z0 && v.Z < z1).Max(v => v.Y);
                Assert.True(cover.Max(v => v.Y) >= inside, $"{size}: the bay stands {inside - cover.Max(v => v.Y):F3} m through its cover");
            }
    }

    [Fact]
    public void TheSheetLaysEveryPartOutApart()
    {
        var sheet = PartShowcase.Sheet(Catalog, Look);
        Assert.Equal(Catalog.Parts.ToArray().Sum(p => !ShipPartLook.Roles.Contains(p.Role) ? 0 : Shown(p)), sheet.Items.Length);
        Assert.All(PartShowcase.Sheet(Catalog, Look, "S").Items, item => Assert.Equal("S", item.Part.Definition.Size));
        Assert.Throws<InvalidDataException>(() => PartShowcase.Sheet(Catalog, Look, "XL"));
        Assert.True(sheet.Radius > 5f);

        // No two parts on the sheet may overlap in their laid-out boxes (e.g. an adapter's wider tail into the next row).
        var bounds = new (Vector3 Low, Vector3 High)[sheet.Items.Length];
        for (var i = 0; i < sheet.Items.Length; i++)
        {
            var item = sheet.Items[i];
            var low = new Vector3(float.MaxValue);
            var high = new Vector3(float.MinValue);
            for (var b = 0; b < item.Part.Definition.Boxes.Length; b++)
            {
                var box = item.Part.Box(b);
                for (var corner = 0; corner < 8; corner++)
                {
                    var local = new Vector3((corner & 1) == 0 ? box.Min.X : box.Max.X, (corner & 2) == 0 ? box.Min.Y : box.Max.Y, (corner & 4) == 0 ? box.Min.Z : box.Max.Z) / 1000f;
                    var p = item.Position + Vector3.Transform(local, item.Rotation);
                    low = Vector3.Min(low, p);
                    high = Vector3.Max(high, p);
                }
            }
            bounds[i] = (low, high);
        }
        for (var i = 0; i < bounds.Length; i++)
            for (var j = i + 1; j < bounds.Length; j++)
            {
                var separate = bounds[i].High.X <= bounds[j].Low.X || bounds[j].High.X <= bounds[i].Low.X
                    || bounds[i].High.Y <= bounds[j].Low.Y || bounds[j].High.Y <= bounds[i].Low.Y
                    || bounds[i].High.Z <= bounds[j].Low.Z || bounds[j].High.Z <= bounds[i].Low.Z;
                Assert.True(separate, $"{Name(sheet.Items[i].Part)} overlaps {Name(sheet.Items[j].Part)} on the sheet");
            }
    }

    private static string ReplaceFirst(string text, string from, string to)
    {
        var at = text.IndexOf(from, StringComparison.Ordinal);
        return text[..at] + to + text[(at + from.Length)..];
    }
}
