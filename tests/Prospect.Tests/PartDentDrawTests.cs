using System.Numerics;
using Brutal.Numerics;
using Prospect.Client.Render;
using Prospect.Client.World;
using Prospect.Engine.Jobs;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// How a dent is drawn (docs/roadmap/ships-rework.md, "P12c as built"): one dent in the ship's frame handed to every
/// part it reaches, a finer copy of a model that keeps its shape and paint, and nothing at all for a part that is whole.
/// </summary>
public sealed class PartDentDrawTests
{
    private static readonly GameContent Shipped = GameContent.Load().WithPartShip();
    private static readonly ShipPartLook Look = ShipPartLook.Current;

    private static HullDesign Skiff => Shipped.Designs.First(d => d.Parts is { } tree && tree.Parts.Length > 12);

    private static ShipPartDraw[] Draws(HullDesign design) =>
        [.. Enumerable.Range(0, design.Parts!.Parts.Length).Select(i => ShipPartDraw.From(design.Parts!, i))];

    private static Dent Blow(HullDesign design, int part, byte strength) =>
        Dent.At(design, part, design.BlockOffsets[part] + design.BlockHalfExtents[part] * new Vector3(1f, 0.2f, 0.1f), -Vector3.UnitX, strength);

    [Fact]
    public void EveryPartADentReachesIsHandedTheSameDentInItsOwnFrame()
    {
        var design = Skiff;
        var draws = Draws(design);
        var struck = 4;
        var dent = DentShape.Of(design, Blow(design, struck, 255));
        var records = new DentRecord[64];
        var used = 1;
        var reached = 0;
        for (var i = 0; i < draws.Length; i++)
        {
            var before = used;
            var bent = ShipPartRenderer.Bend(records, ref used, Look.Dents, draws[i], design, [dent], 1000f);
            Assert.Equal(dent.Reaches(design, i), bent.Dents != 0);
            if (bent.Dents == 0)
            {
                Assert.Equal(draws[i], bent);
                continue;
            }

            reached++;
            Assert.Equal(before, Math.Abs(bent.Dents));
            Assert.Equal(before + 1, used);

            // Turned back into the ship's frame, the record is the one dent: the same place, the same way, the same reach.
            var record = records[before];
            var place = draws[i].Position + Vector3.Transform(new Vector3(record.CentreRadius.X, record.CentreRadius.Y, record.CentreRadius.Z), draws[i].Rotation);
            var into = Vector3.Transform(new Vector3(record.IntoDepth.X, record.IntoDepth.Y, record.IntoDepth.Z), draws[i].Rotation);
            var across = Vector3.Transform(new Vector3(record.AcrossSeed.X, record.AcrossSeed.Y, record.AcrossSeed.Z), draws[i].Rotation);
            Assert.True(Vector3.Distance(place, dent.Point) < 1e-4f, $"part {i}: {place} for {dent.Point}");
            Assert.True(Vector3.Distance(into, dent.Into) < 1e-5f && Vector3.Distance(across, dent.Across) < 1e-5f);
            Assert.Equal((dent.Radius, dent.Depth, dent.Seed), (record.CentreRadius.W, record.IntoDepth.W, record.AcrossSeed.W));
        }

        // The struck part and its neighbours along the ship, not only the one that was hit.
        Assert.True(reached >= 3, $"{reached} parts bent");
        Assert.True(dent.Reaches(design, struck - 1) && dent.Reaches(design, struck + 1));
    }

    [Fact]
    public void APartsDentsLieTogetherTheLastMarkedAndNoneAreWrittenWithoutRoom()
    {
        var design = Skiff;
        var draws = Draws(design);
        DentShape[] dents = [DentShape.Of(design, Blow(design, 4, 255)), DentShape.Of(design, Blow(design, 4, 40)), DentShape.Of(design, Blow(design, 0, 90))];
        var records = new DentRecord[4];
        var used = 1;
        var bent = ShipPartRenderer.Bend(records, ref used, Look.Dents, draws[4], design, dents, 1000f);
        Assert.Equal(1, bent.Dents);
        var count = used - 1;
        Assert.True(count >= 2);
        for (var i = 1; i < used; i++)
            Assert.Equal(i < used - 1, records[i].CentreRadius.W < 0f);

        // No room for all of a part's dents: none are written and it is drawn whole.
        var full = used;
        var again = ShipPartRenderer.Bend(records, ref used, Look.Dents, draws[4], design, dents, 1000f);
        Assert.Equal(draws[4], again);
        Assert.Equal(full, used);
    }

    [Fact]
    public void AFarPartBendsItsOrdinaryModelAndANearOneItsFinerOne()
    {
        var design = Skiff;
        var draws = Draws(design);
        var dent = DentShape.Of(design, Blow(design, 4, 255));
        var records = new DentRecord[8];
        var used = 1;
        var widthPixels = Look.Dents.FinePixels / (Look.Dents.Fineness * design.PartWidths[4]);
        Assert.True(ShipPartRenderer.Bend(records, ref used, Look.Dents, draws[4], design, [dent], widthPixels * 1.01f).Dents > 0);
        Assert.True(ShipPartRenderer.Bend(records, ref used, Look.Dents, draws[4], design, [dent], widthPixels * 0.99f).Dents < 0);
    }

    [Fact]
    public void BendingAShipTakesNoMemory()
    {
        var design = Skiff;
        var draws = Draws(design);
        var dents = new DentShape[VisualDamageState.Capacity];
        for (var i = 0; i < dents.Length; i++)
            dents[i] = DentShape.Of(design, Blow(design, i % design.BlockCount, (byte)(16 + i * 15)));
        var records = new DentRecord[DentRecord.Limit];
        var parts = new ShipPartDraw[draws.Length];
        var probe = new AllocationProbe();
        while (probe.Measuring())
        {
            var used = 1;
            for (var i = 0; i < draws.Length; i++)
                parts[i] = ShipPartRenderer.Bend(records, ref used, Look.Dents, draws[i], design, dents, 200f);
        }

        Assert.Equal(0, probe.Bytes);
    }

    [Fact]
    public void ThePartsFirstDentRidesAboveTheFracturesDarknessWithoutChangingIt()
    {
        // mesh.vert takes the whole number for the dent and the rest for the darkness: both come back.
        Assert.True(Look.Cracks.Depth < 1f);
        foreach (var first in new[] { 1, 2, 17, 1000, DentRecord.Limit - 1 })
            foreach (var depth in new[] { 0f, 0.5f, Look.Cracks.Depth, 0.99f })
            {
                var z = depth + first;
                Assert.Equal(first, (int)z);
                Assert.True(Math.Abs(z - first - depth) < 1e-3f, $"{first} {depth}");
            }
    }

    [Fact]
    public void ARefinedModelKeepsItsShapeAndPaintAndSharesEveryEdgeItCuts()
    {
        // A closed box whose faces share their edges by place, as a part's panels do: cut finer, it still closes.
        var mesh = Box(new Vector3(1f, 0.3f, 2f), 3.6f);
        var area = Area(mesh);
        new PartMeshRefiner().Refine(mesh, 0.1f, 100000);
        Assert.True(Math.Abs(Area(mesh) - area) < 1e-3f * area);
        Assert.Equal(0, Unpaired(mesh));
        for (var i = 0; i < mesh.Indices.Count; i += 3)
            for (var k = 0; k < 3; k++)
                Assert.True(Vector3.Distance(At(mesh, mesh.Indices[i + k]), At(mesh, mesh.Indices[i + (k + 1) % 3])) <= 0.1f + 1e-5f);
        foreach (var vertex in mesh.Vertices)
            Assert.Equal(3.6f, new Vector3(vertex.Normal.X, vertex.Normal.Y, vertex.Normal.Z).Length(), 4);

        // A cap it cannot keep at that fineness cuts it less fine, never part of it.
        var capped = Box(new Vector3(1f, 0.3f, 2f), 1f);
        new PartMeshRefiner().Refine(capped, 0.02f, 2000);
        Assert.True(capped.Indices.Count / 3 <= 2000);
        Assert.Equal(0, Unpaired(capped));
    }

    [Fact]
    public void APartsFinerModelIsItsOwnShapeAndPaintAndIsNeverTakenForTheOrdinaryOne()
    {
        var catalog = PartShowcase.LoadCatalog();
        var part = PartShowcase.Sheet(catalog, Look, "S", 2, "truss").Items[0].Part;
        using var jobs = new JobSystem(1, "PartDents");
        var meshes = new Dictionary<int, MeshData>();
        var cache = new ShipPartMeshes(jobs, catalog, Look, (slot, mesh) => meshes[slot] = mesh);
        cache.Begin(0);
        Assert.Equal(-1, cache.Find(part));
        Assert.Equal(-1, cache.Find(part, fine: true));
        cache.Flush();
        jobs.CompleteAll();
        cache.Begin(1);
        int plain = cache.Find(part), fine = cache.Find(part, fine: true);
        Assert.True(plain >= 0 && fine >= ShipPartMeshes.Capacity);
        Assert.Equal(plain, cache.Nearest(part));
        Assert.True(meshes[fine].Indices.Count > meshes[plain].Indices.Count);
        Assert.True(Math.Abs(Area(meshes[fine]) - Area(meshes[plain])) < 1e-3f * Area(meshes[plain]));
        var paints = meshes[plain].Vertices.Select(v => new Vector3(v.Normal.X, v.Normal.Y, v.Normal.Z).Length()).ToHashSet();
        foreach (var vertex in meshes[fine].Vertices)
        {
            var length = new Vector3(vertex.Normal.X, vertex.Normal.Y, vertex.Normal.Z).Length();
            if (PropulsionModels.PaintOf(length, out var paint))
                Assert.Contains(paints, kept => PropulsionModels.PaintOf(kept, out var other) && other == paint);
        }
    }

    // A box of 24 vertices, four a face, each with its face's normal at this length.
    private static MeshData Box(Vector3 size, float tag)
    {
        var mesh = new MeshData();
        var half = size / 2f;
        for (var axis = 0; axis < 3; axis++)
            for (var sign = -1; sign <= 1; sign += 2)
            {
                var n = Vector3.Zero;
                n[axis] = sign;
                var u = Vector3.Zero;
                u[(axis + 1) % 3] = 1f;
                var v = Vector3.Cross(n, u);
                var start = (uint)mesh.Vertices.Count;
                foreach (var (a, b) in new[] { (-1f, -1f), (1f, -1f), (1f, 1f), (-1f, 1f) })
                {
                    var p = (n + u * a + v * b) * half;
                    mesh.Vertices.Add(new MeshVertex { Position = new float3(p.X, p.Y, p.Z), Normal = new float3(n.X * tag, n.Y * tag, n.Z * tag) });
                }

                mesh.Indices.AddRange([start, start + 1, start + 2, start, start + 2, start + 3]);
            }

        return mesh;
    }

    private static Vector3 At(MeshData mesh, uint index) => new(mesh.Vertices[(int)index].Position.X, mesh.Vertices[(int)index].Position.Y, mesh.Vertices[(int)index].Position.Z);

    private static float Area(MeshData mesh)
    {
        var area = 0f;
        for (var i = 0; i < mesh.Indices.Count; i += 3)
            area += Vector3.Cross(At(mesh, mesh.Indices[i + 1]) - At(mesh, mesh.Indices[i]), At(mesh, mesh.Indices[i + 2]) - At(mesh, mesh.Indices[i])).Length() / 2f;
        return area;
    }

    // Edges, by the places of their ends, that are not met by exactly one edge going the other way: a gap or a T.
    private static int Unpaired(MeshData mesh)
    {
        var edges = new Dictionary<(Vector3, Vector3), int>();
        for (var i = 0; i < mesh.Indices.Count; i += 3)
            for (var k = 0; k < 3; k++)
            {
                var key = (At(mesh, mesh.Indices[i + k]), At(mesh, mesh.Indices[i + (k + 1) % 3]));
                edges[key] = edges.GetValueOrDefault(key) + 1;
            }

        return edges.Count(e => e.Value != 1 || edges.GetValueOrDefault((e.Key.Item2, e.Key.Item1)) != 1);
    }
}
