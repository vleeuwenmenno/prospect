using System.Diagnostics;
using System.Numerics;
using System.Text.Json.Nodes;
using Prospect.Engine.IO;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>Set PROSPECT_PART_SHIELD_COST to an output path and run in Release. No client or session.</summary>
public sealed class PartShieldCostProbe
{
    private static readonly string Source = File.ReadAllText(AppPaths.Content("parts", "industrial.json"));

    internal static PartTree Example(string file)
    {
        Assert.True(PartBytes.TryJson(PartCatalog.Load(Source), File.ReadAllBytes(AppPaths.Content("parts", file + ".json")),
            out var tree, out var error), error);
        return tree!;
    }

    // Randomly twisted fuselage sections, with four independently turned jets on each section.
    // Only the 500 and 2,000 part stress cases use larger limits, in memory alone.
    internal static PartTree RandomTree(int count)
    {
        var data = JsonNode.Parse(Source)!;
        if (count > 128)
        {
            var limits = data["limits"]!;
            limits["maxParts"] = 2000;
            limits["maxDepth"] = 2000;
            limits["maxBoxes"] = 4000;
            limits["maxBytes"] = 100000;
            limits["maxJsonBytes"] = 2000000;
            limits["maxExtentMm"] = 1000000;
        }
        var random = new Random(457);
        var parts = new List<PartInstance> { new("cockpit", "S") };
        int parent = 0;
        while (parts.Count < count)
        {
            int section = parts.Count;
            parts.Add(new("fuselage", "S", 2, parent, new("tail", "nose", new(Z: random.Next(360)))));
            parent = section;
            foreach (var node in new[] { "portFore", "starboardFore", "portAft", "starboardAft" })
                if (parts.Count < count)
                    parts.Add(new("thruster", "S", 0, parent, new(node, "base", new(Z: random.Next(360)), random.Next(-80, 81))));
        }
        Assert.True(PartRules.TryCreate(PartCatalog.Load(data.ToJsonString()), parts.ToArray(), out var tree, out var error), error);
        return tree!;
    }

    internal static PartTree LimitTree(string name, int seed = 0)
    {
        var catalog = TestDesigns.Content.Parts;
        string size = name.EndsWith('S') ? "S" : "M";
        var parts = new List<PartInstance> { new("cockpit", size) };
        int parent = 0;
        if (name.StartsWith("spine", StringComparison.Ordinal))
        {
            // Both the depth limit (including the cockpit) and the +100 m plane.
            for (int i = 0; i < 31; i++)
                parts.Add(new("truss", size, i < 4 ? 16 : i == 4 ? 10 : 1, i, new("tail", "nose")));
        }
        else if (name == "dense")
        {
            // Surface occupancy is keyed by the exact millimetre. Overlap is legal.
            for (int i = 1; i < catalog.Limits.MaxParts; i++)
                parts.Add(new("reactor", size, 0, 0, new("top", "base", U: i % 12, V: i / 12)));
        }
        else if (name is "trusses" or "span")
        {
            // Pack the catalogue's largest box (4 x 4 x 16 m), or stretch to both extent planes.
            // Mate S sockets across the tails. Alternate the direction of the long branches.
            for (int i = 0; parts.Count < catalog.Limits.MaxParts; i++)
            {
                var socket = i % 2 == 1 ? "tailPort" : "tailStarboard";
                int next = parts.Count;
                parts.Add(new("truss", size, 16, parent, i == 0 ? new("tail", "nose") : new(socket, socket)));
                parent = next;
                if (i == 0) continue;
                int full = name == "span" && i == 2 ? 6 : 4;
                for (int j = 0; j < full && parts.Count < catalog.Limits.MaxParts; j++)
                    parts.Add(new("truss", size, 16, parts.Count - 1, new("nose", "tail")));
                if (name == "span" && i <= 2)
                    parts.Add(new("truss", size, 4, parts.Count - 1, new("nose", "tail")));
            }
        }
        else
        {
            var random = new Random(seed);
            string[] nodes = ["portFore", "starboardFore", "portAft", "starboardAft"];
            int limit = name == "original" ? 121 : catalog.Limits.MaxParts;
            int length = 0;
            for (int i = 0; parts.Count < limit; i++)
            {
                int steps = seed == 0 ? (i < 24 ? 4 : 2) : random.Next(2, Math.Min(7, 96 - length - (25 - i) * 2) + 1);
                length += steps;
                int next = parts.Count;
                parts.Add(new("fuselage", size, steps, parent, new("tail", "nose", new(Z: seed == 0 ? 90 : random.Next(360)))));
                parent = next;
                foreach (var node in nodes)
                {
                    if (parts.Count == limit) break;
                    PartAngles turn = seed == 0 ? default : new(random.Next(360), random.Next(360), random.Next(360));
                    parts.Add(new(seed == 0 || random.Next(2) == 0 ? "ftl" : "thruster", size, 0, parent,
                        new(node, "base", turn, seed == 0 ? 0 : random.Next(-80, 81))));
                }
            }
        }
        Assert.True(PartRules.TryCreate(catalog, parts.ToArray(), out var tree, out var error), error);
        return tree!;
    }

    // Bracket the largest shell-to-solid distance within 1 cm. Distance to one box is convex:
    // a box near all three corners certifies the whole triangle, even where the nearest box changes.
    private static float Gap(ShellVertex[] vertices, ushort[] indices, int count, HullCollider[] boxes, ulong[] bits)
    {
        var live = boxes.Where(box => BlockSet.Has(bits, box.Owner)).ToArray();
        float largest = 0;
        for (int i = 0; i < count; i += 3)
            Visit(vertices[indices[i]].Position, vertices[indices[i + 1]].Position, vertices[indices[i + 2]].Position);
        return largest;

        void Visit(Vector3 a, Vector3 b, Vector3 c)
        {
            float da = float.PositiveInfinity, db = da, dc = da, upper = da;
            foreach (var box in live)
            {
                float x = PartShieldSurfaceTests.Distance(a, box);
                float y = PartShieldSurfaceTests.Distance(b, box);
                float z = PartShieldSurfaceTests.Distance(c, box);
                da = Math.Min(da, x);
                db = Math.Min(db, y);
                dc = Math.Min(dc, z);
                upper = Math.Min(upper, Math.Max(x, Math.Max(y, z)));
            }
            largest = Math.Max(largest, Math.Max(da, Math.Max(db, dc)));
            if (upper <= largest + 0.01f) return;
            var ab = (a + b) / 2;
            var ac = (a + c) / 2;
            var bc = (b + c) / 2;
            Visit(a, ab, ac);
            Visit(ab, b, bc);
            Visit(ac, bc, c);
            Visit(ab, bc, ac);
        }
    }

    [Fact]
    public void Cost()
    {
        if (Environment.GetEnvironmentVariable("PROSPECT_PART_SHIELD_COST") is not { } path) return;
        using var log = File.CreateText(path);
        var vertices = new ShellVertex[GeometryAdmission.MaxVertices];
        var indices = new ushort[GeometryAdmission.MaxIndices];
        foreach (var name in new[] { "skiff", "skiff", "prospector", "modules", "spineS", "spineM", "original", "wideS", "wideM", "dense", "trusses", "span", "100", "500", "2000" })
        {
            var tree = int.TryParse(name, out int count) ? RandomTree(count) :
                name is "skiff" or "prospector" or "modules" ? Example(name) : LimitTree(name);
            var boxes = HullCollider.Expand(tree);
            var bits = new ulong[BlockSet.WordCount(tree.Parts.Length)];
            var order = Enumerable.Range(0, tree.Parts.Length).ToArray();
            new Random(246).Shuffle(order);
            foreach (var lost in new[] { 0, tree.Parts.Length / 3 })
            {
                BlockSet.Fill(bits, tree.Parts.Length);
                foreach (int i in order.AsSpan(0, lost)) BlockSet.Remove(bits, i);
                var times = new double[5];
                for (int run = 0; run < times.Length; run++)
                {
                    var probe = new AllocationProbe();
                    PartShieldSurface builder = null!;
                    int n = 0, m = 0;
                    // A cold build can allocate enough to trigger a collection on every attempt.
                    Assert.True(GC.TryStartNoGCRegion(32 * 1024 * 1024));
                    try
                    {
                        while (probe.Measuring())
                        {
                            long start = Stopwatch.GetTimestamp();
                            builder = new PartShieldSurface();
                            n = builder.Build(boxes, bits, ShellShape.Default, vertices, indices, out m);
                            times[run] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                        }
                    }
                    finally
                    {
                        GC.EndNoGCRegion();
                    }
                    if (run != times.Length - 1) continue;
                    Array.Sort(times);
                    log.WriteLine($"{name} lost {lost}: {times[2]:F2} ms, {probe.Bytes} B scratch, {n} v {m} i, {builder.Step} m {builder.Work.Overflow}");
                    if (n > 0 && tree.Parts.Length <= 128)
                        log.WriteLine($"gap {Gap(vertices, indices, m, boxes, bits):F3} m (+0.01 m)");
                    if (lost != 0 || n < 0) continue;
                    BlockSet.Remove(bits, tree.Parts.Length - 1);
                    long then = Stopwatch.GetTimestamp();
                    int rebuilt = builder.Build(boxes, bits, ShellShape.Default, vertices, indices, out _, builder.Step);
                    log.WriteLine($"last part lost: {Stopwatch.GetElapsedTime(then).TotalMilliseconds:F2} ms, {builder.Work.Samples} samples, {rebuilt} v");
                }
                if (name is "wideS" or "wideM" or "trusses")
                {
                    BlockSet.Fill(bits, tree.Parts.Length);
                    foreach (int i in order.AsSpan(0, lost)) BlockSet.Remove(bits, i);
                    var builder = new PartShieldSurface();
                    foreach (float step in new float[] { 0.8f, 1, 1.5f, 2, 4, 6, 8, 12, 16 })
                    {
                        if (builder.Build(boxes, bits, ShellShape.Default, vertices, indices, out var m, step) <= 0 || builder.Step != step) continue;
                        log.WriteLine($"{name} lost {lost} forced {step} m gap {Gap(vertices, indices, m, boxes, bits):F3} m (+0.01 m)");
                    }
                }
            }
        }
    }
}
