using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Prospect.Engine.IO;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>Mass properties in the command frame, independent of the block carrier used by collision.</summary>
public sealed class PartMassTests
{
    private static readonly string Source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures/part-catalog.json"));
    private static readonly PartCatalog Catalog = PartCatalog.Load(Source);
    private static readonly PartInstance Cab = new("cab", "S");
    private static readonly PartInstance Bay = new("bay", "S", Parent: 0, Join: new("tail", "nose"));

    private static PartTree Build(PartCatalog catalog, params PartInstance[] parts)
    {
        Assert.True(PartRules.TryCreate(catalog, parts, out var tree, out var error), error);
        return tree!;
    }

    private static PartTree Read(PartCatalog catalog, string path)
    {
        Assert.True(PartBytes.TryJson(catalog, File.ReadAllBytes(path), out var tree, out var error), error);
        return tree!;
    }

    private static PartTree Fixture() => Read(Catalog, Path.Combine(AppContext.BaseDirectory, "fixtures/part-ship.json"));

    private static void Near(Double3 expected, Double3 actual, double tolerance = 1e-11) =>
        Assert.InRange((actual - expected).Length, 0, tolerance);

    private static void Near(InertiaTensor expected, InertiaTensor actual, double tolerance = 1e-11)
    {
        Near(new Double3(expected.XX, expected.YY, expected.ZZ), new Double3(actual.XX, actual.YY, actual.ZZ), tolerance);
        Near(new Double3(expected.XY, expected.XZ, expected.YZ), new Double3(actual.XY, actual.XZ, actual.YZ), tolerance);
    }

    private static Double3 Multiply(InertiaTensor i, Double3 a) => new(
        i.XX * a.X + i.XY * a.Y + i.XZ * a.Z,
        i.XY * a.X + i.YY * a.Y + i.YZ * a.Z,
        i.XZ * a.X + i.YZ * a.Y + i.ZZ * a.Z);

    [Fact]
    public void OneBoxAndTwoEqualBoxes()
    {
        var one = new PartMassSums(Build(Catalog, Cab)).Refresh([1]);
        Assert.Equal(2, one.Mass);
        Near(new Double3(0, 0, .5), one.Center);
        Near(new InertiaTensor(5d / 6, 5d / 6, 4d / 3, 0, 0, 0), one.Inertia);
        var both = new PartMassSums(Build(Catalog, Cab, Bay)).Refresh([3]);
        Assert.Equal(4, both.Mass);
        Near(new Double3(0, 0, 1), both.Center);
        Near(new InertiaTensor(8d / 3, 8d / 3, 8d / 3, 0, 0, 0), both.Inertia);
    }

    [Fact]
    public void SharesSetTheCenterEvenWhenVolumesDisagree()
    {
        var tree = Build(Catalog, Cab, new("adapter", "S", Parent: 0, Join: new("tail", "nose")));
        var adapter = new PartMassSums(tree).Refresh([2]);
        Assert.Equal(2, adapter.Mass);
        Near(new Double3(0, 0, 1.6), adapter.Center);
        // The two centres are 0.5 m apart. The reduced mass is 0.42 t.
        double transverse = (.6 * 4.25 + 1.4 * 16.25) / 12 + .42 * .25;
        Near(new InertiaTensor(transverse, transverse, (.6 * 8 + 1.4 * 32) / 12, 0, 0, 0), adapter.Inertia);
    }

    [Fact]
    public void QuarterAndEighthTurns()
    {
        var tree = Build(Catalog, Cab);
        PartMass Turn(int degrees) => new PartMassSums(tree, PartPose.Frame(default, new(Y: degrees))).Refresh([1]);
        var quarter = Turn(90);
        Near(new Double3(.5, 0, 0), quarter.Center);
        Near(new InertiaTensor(4d / 3, 5d / 6, 5d / 6, 0, 0, 0), quarter.Inertia);
        var eighth = Turn(45);
        Near(new Double3(Math.Sqrt(2) / 4, 0, Math.Sqrt(2) / 4), eighth.Center);
        Near(new InertiaTensor(13d / 12, 5d / 6, 13d / 12, 0, .25, 0), eighth.Inertia);
    }

    [Fact]
    public void OffsetTiltAndCrossAxisResponse()
    {
        var tree = Build(Catalog, Cab, new("cell", "S", Parent: 0, Join: new("deck", "nose", new(X: 90), 200, -300)));
        var both = new PartMassSums(tree).Refresh([3]);
        Near(new Double3(.1, .5, .15), both.Center);
        Near(new InertiaTensor(5d / 3 + 1.49, 5d / 3 + .53, 8d / 3 + 1.04, -.2, .14, .7), both.Inertia);
        var torque = new Double3(1, 0, 0);
        var a = both.Inertia.Solve(torque);
        Assert.NotEqual(0, a.Y);
        Near(torque, Multiply(both.Inertia, a));
    }

    [Fact]
    public void WholeTreeTurnAndIndependentParallelAxisSum()
    {
        var tree = Fixture();
        var sums = new PartMassSums(tree);
        var all = sums.Refresh([127]);
        var turn = PartPose.Frame(default, new(Y: 90));
        var turned = new PartMassSums(tree, turn).Refresh([127]);
        Assert.Equal(all.Mass, turned.Mass);
        Near(turn.Point(all.Center), turned.Center);
        var i = all.Inertia;
        Near(new InertiaTensor(i.ZZ, i.YY, i.XX, i.YZ, -i.XZ, -i.XY), turned.Inertia);

        InertiaTensor Shift(PartMass half)
        {
            var (x, y, z) = half.Center - all.Center;
            var m = half.Mass;
            return half.Inertia.Plus(new(m * (y * y + z * z), m * (x * x + z * z), m * (x * x + y * y),
                -m * x * y, -m * x * z, -m * y * z));
        }
        Near(i, Shift(sums.Refresh([7])).Plus(Shift(sums.Refresh([120]))));
    }

    [Fact]
    public void BlockOracleWithOneBoxLost()
    {
        var blocks = TestDesigns.Content.Blocks;
        var design = TestDesigns.Of(
            new DesignBox(new GridSize(-1, -1, 0), new(2, 2, 1), blocks.Get("core")),
            new DesignBox(new GridSize(-1, -1, 1), new(2, 2, 1), blocks.Get("hull")));
        var json = JsonNode.Parse(Source)!;
        foreach (var part in json["parts"]!.AsArray())
            if (part!["size"]!.GetValue<string>() == "S" && part["id"]!.GetValue<string>() is "cab" or "bay")
                part["figures"]!["mass"]!["fixed"] = design.Sums.BlockMass(part["id"]!.GetValue<string>() == "cab" ? 0 : 1);
        var sums = new PartMassSums(Build(PartCatalog.Load(json.ToJsonString()), Cab, Bay));
        foreach (ulong bits in new ulong[] { 3, 2, 1 })
        {
            var live = new HullSum[design.Sums.NodeCount];
            design.Sums.Build(live, [bits]);
            design.Figures(live, out var flight, out _);
            var part = sums.Refresh([bits]);
            Assert.Equal(flight.Mass, (float)part.Mass);
            Near(design.Pivot + new Double3(.5, .5, .5) + flight.CenterOfMass, part.Center, 1e-6);
            Near(new Double3(flight.Inertia.X, flight.Inertia.Y, flight.Inertia.Z),
                new Double3(part.Inertia.XX, part.Inertia.YY, part.Inertia.ZZ), 1e-6);
        }
    }

    [Fact]
    public void IndustrialTankFollowsFillAndOwner()
    {
        var catalog = PartCatalog.Load(File.ReadAllText(AppPaths.Content("parts", "industrial.json")));
        var ship = Read(catalog, AppPaths.Content("parts", "prospector.json"));
        var sums = new PartMassSums(ship);
        Assert.Equal(1, sums.TankCount);
        int tank = Array.FindIndex(ship.Parts.ToArray(), p => p.Type == "tank");
        ulong bit = 1UL << tank;
        var dry = sums.Refresh([bit], [0]);
        var half = sums.Refresh([bit], [.5]);
        Assert.Equal(5.4, dry.Mass, 10);
        Assert.Equal(21, half.Mass, 10);
        Near(dry.Center, half.Center);
        Near(dry.Inertia.Scale(21 / 5.4), half.Inertia);
        var full = sums.Refresh([bit | 1], [1]);
        Near((dry.Center * 36.6 + sums.Refresh([1], [0]).Center * ship.Resolved[0].Figure("mass")) * (1 / full.Mass), full.Center);
        Assert.Equal(sums.Refresh([1], [0]), sums.Refresh([1], [1]));
        Assert.Equal(default, sums.Refresh([0], [1]));
        Assert.Throws<ArgumentException>(() => sums.Refresh([bit]));
        Assert.Throws<ArgumentOutOfRangeException>(() => sums.Refresh([bit], [double.NaN]));
    }

    [Fact]
    public void InvalidCapacityOrExtremeMassIsRefused()
    {
        Assert.Throws<InvalidDataException>(() => PartCatalog.Load(Source.Replace("\"fuselage\"", "\"tank\"").Replace("\"perStep\": 4", "\"perStep\": -1")));
        Assert.Throws<InvalidDataException>(() => PartCatalog.Load(Source.Replace("\"fixed\": 2", "\"fixed\": 1e308")));
    }

    private static PartTree Chain(int count)
    {
        var json = JsonNode.Parse(Source)!;
        json["limits"] = JsonNode.Parse("""
            {"maxParts":5000,"maxDepth":5000,"maxBoxes":5000,"maxBoxesPerPart":4,
             "maxBytes":150000,"maxJsonBytes":2000000,"maxExtentMm":6000000}
            """u8);
        var parts = json["parts"]!.AsArray();
        var tank = parts.First(p => p!["id"]!.GetValue<string>() == "tube")!.DeepClone();
        tank["id"] = "tank";
        tank["role"] = "tank";
        parts.Add(tank);
        var instances = new PartInstance[count];
        instances[0] = Cab;
        for (int i = 1; i < count; i++)
            instances[i] = new(i % 128 == 1 ? "tank" : "tube", "S", 1, i - 1, new("tail", "nose", new(Z: i % 360)));
        return Build(PartCatalog.Load(json.ToJsonString()), instances);
    }

    [Fact]
    public void EveryLossAndDrainMatchesFreshReductionBitForBit()
    {
        var tree = Chain(303);
        var sums = new PartMassSums(tree);
        var fresh = new PartMassSums(tree);
        var alive = new ulong[BlockSet.WordCount(tree.Parts.Length)];
        BlockSet.Fill(alive, tree.Parts.Length);
        double[] fills = [1, .75, .5];
        var draws = new CollisionDraws(279);
        var order = Enumerable.Range(0, tree.Parts.Length).OrderBy(_ => draws.Next()).ToArray();
        foreach (int owner in order)
        {
            var a = sums.Refresh(alive, fills);
            var b = fresh.Rebuild(alive, fills);
            Assert.True(System.Runtime.InteropServices.MemoryMarshal.AsBytes(new ReadOnlySpan<PartMass>(in a))
                .SequenceEqual(System.Runtime.InteropServices.MemoryMarshal.AsBytes(new ReadOnlySpan<PartMass>(in b))));
            BlockSet.Remove(alive, owner);
            for (int i = 0; i < fills.Length; i++) fills[i] *= .99;
        }
        Assert.Equal(default, sums.Refresh(alive, fills));
        BlockSet.Fill(alive, tree.Parts.Length);
        Assert.Equal(fresh.Rebuild(alive, fills), sums.Refresh(alive, fills));
    }

    [Fact]
    public void ThinRodAndDistantLastMillimetreCube()
    {
        var json = JsonNode.Parse(Source)!;
        json["limits"]!["maxExtentMm"] = 2000000000;
        var box = json["parts"]![0]!["boxes"]![0]!;
        box["min"] = JsonNode.Parse("""{"z":1000000000}"""u8);
        box["max"] = JsonNode.Parse("""{"x":1,"y":1,"z":1000000001}"""u8);
        var cube = new PartMassSums(Build(PartCatalog.Load(json.ToJsonString()), Cab, Bay)).Refresh([1]);
        Near(new Double3(.0005, .0005, 1000000.0005), cube.Center, 1e-9);
        Near(new Double3(3e6, 0, 0), cube.Inertia.Solve(new(1, 0, 0)), .01);
        box["max"]!["z"] = 2000000000;
        var rod = Build(PartCatalog.Load(json.ToJsonString()), Cab);
        var straight = new PartMassSums(rod).Refresh([1]);
        Near(new Double3(0, 0, 3e6), straight.Inertia.Solve(new(0, 0, 1)), .01);
        var turned = new PartMassSums(rod, PartPose.Frame(default, new(37, 51, 19))).Refresh([1]);
        foreach (var tensor in new[] { straight.Inertia, turned.Inertia, default })
        {
            var a = tensor.Solve(new(1, 2, 3));
            Assert.True(double.IsFinite(a.Length));
        }
        Assert.Equal(default, default(InertiaTensor).Solve(new(1, 2, 3)));
    }

    [Fact]
    public void RecordedMassCenterTensorAndSolve()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        void Record(PartTree tree, ulong bits, params double[] fills)
        {
            var sums = new PartMassSums(tree);
            var (m, c, i) = sums.Refresh([bits], fills);
            var a = i.Solve(new(3, -2, 7));
            foreach (double v in new[] { m, c.X, c.Y, c.Z, i.XX, i.YY, i.ZZ, i.XY, i.XZ, i.YZ, a.X, a.Y, a.Z })
                writer.Write(v);
        }
        Record(Fixture(), 127);
        Record(Fixture(), 94);
        Record(Chain(50), (1UL << 50) - 1, .625);
        var draws = new CollisionDraws(70019);
        for (int run = 0; run < 128; run++)
        {
            var parts = new List<PartInstance> { Cab };
            int count = draws.Below(10);
            for (int j = 0; j < count; j++)
                parts.Add(new("tube", "S", 1 + draws.Below(4), j, new("tail", "nose", new(Z: draws.Below(360)))));
            parts.Add(new("cell", "S", 0, 0, new("deck", "nose", new(draws.Below(360), draws.Below(360), draws.Below(360)),
                draws.Below(2001) - 1000, draws.Below(2001) - 1000)));
            Record(Build(Catalog, parts.ToArray()), (draws.Next() | 1UL << (parts.Count - 1)) & ((1UL << parts.Count) - 1));
        }
        var hash = Convert.ToHexString(SHA256.HashData(stream.ToArray()));
        Assert.Equal("5CF1006D6E3AA2E1E92D82C318BCA2A059C6FE36D2F4F4D374BFE5DAD02FC48D", hash);
    }

    [Fact]
    public void LossDrainAndSolveTakeNoMemory()
    {
        var sums = new PartMassSums(Chain(151));
        ulong[] alive = [ulong.MaxValue, ulong.MaxValue, (1UL << 23) - 1];
        double[] fills = [1, .5];
        var probe = new AllocationProbe();
        var result = default(Double3);
        for (int i = 0; i < 1000; i++)
            while (probe.Measuring())
            {
                alive[0] ^= 2;
                fills[1] *= .999;
                result = sums.Refresh(alive, fills).Inertia.Solve(new(1, 2, 3));
            }
        Assert.Equal(0, probe.Bytes);
        Assert.True(result.Length > 0);
    }

    /// <summary>Optional Release timings with the same owner changes and tank fills for both algorithms.</summary>
    [Fact]
    public void RefreshCost()
    {
        if (Environment.GetEnvironmentVariable("PROSPECT_MASS_COST") is not { } path) return;
        foreach (int count in new[] { 1000, 5000 })
        {
            var sums = new PartMassSums(Chain(count));
            var alive = new ulong[BlockSet.WordCount(count)];
            var fills = new double[sums.TankCount];
            const int runs = 2000;
            double Measure(bool rebuild, bool change)
            {
                BlockSet.Fill(alive, count);
                sums.Rebuild(alive, fills);
                var start = Stopwatch.GetTimestamp();
                for (int i = 0; i < runs; i++)
                {
                    if (change) alive[(i / 2) % (alive.Length - 1)] ^= 1UL << 7;
                    Array.Fill(fills, 1 - (double)i / runs);
                    if (rebuild) sums.Rebuild(alive, fills);
                    else sums.Refresh(alive, fills);
                }
                return Stopwatch.GetElapsedTime(start).TotalMicroseconds / runs;
            }
            for (int round = 0; round < 6; round++)
            {
                double full = Measure(true, true), loss = Measure(false, true), drain = Measure(false, false);
                if (round > 0) File.AppendAllText(path, $"{count} {full:F3} {loss:F3} {drain:F3}\n");
            }
        }
    }
}
