using System.Diagnostics;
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

    [Fact]
    public void Cost()
    {
        if (Environment.GetEnvironmentVariable("PROSPECT_PART_SHIELD_COST") is not { } path) return;
        using var log = File.CreateText(path);
        var vertices = new ShellVertex[GeometryAdmission.MaxVertices];
        var indices = new ushort[GeometryAdmission.MaxIndices];
        foreach (var name in new[] { "skiff", "skiff", "prospector", "modules", "100", "500", "2000" })
        {
            var tree = int.TryParse(name, out int count) ? RandomTree(count) : Example(name);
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
                    if (lost != 0 || n < 0) continue;
                    BlockSet.Remove(bits, tree.Parts.Length - 1);
                    long then = Stopwatch.GetTimestamp();
                    int rebuilt = builder.Build(boxes, bits, ShellShape.Default, vertices, indices, out _, builder.Step);
                    log.WriteLine($"last part lost: {Stopwatch.GetElapsedTime(then).TotalMilliseconds:F2} ms, {builder.Work.Samples} samples, {rebuilt} v");
                }
            }
        }
    }
}
