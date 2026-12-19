using System.Security.Cryptography;
using System.Text;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>Frozen examples exercise the part format without loading a live game's content.</summary>
public sealed class PartTreeTests
{
    private static readonly string Content = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures/part-catalog.json"));
    private static readonly PartCatalog Catalog = PartCatalog.Load(Content);
    private static readonly PartInstance Cab = new("cab", "S");
    private static readonly PartInstance Tube = new("tube", "S", 3, 0, new("tail", "nose"));
    private static readonly PartInstance Deck = new("cell", "S", 0, 0, new("deck", "nose"));
    private static readonly PartInstance Bay = new("bay", "M", 0, 0, new("tail", "nose"));
    private static readonly PartInstance Cell = new("cell", "S", 0, 1, new("S1"));

    private static PartTree Fixture()
    {
        var json = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures/part-ship.json"));
        Assert.True(PartBytes.TryJson(Catalog, json, out var tree, out var error), error);
        return tree!;
    }

    private static PartTree Build(params PartInstance[] parts)
    {
        Assert.True(PartRules.TryCreate(Catalog, parts, out var tree, out var error), error);
        return tree!;
    }

    private static void Refuse(string reason, params PartInstance[] parts)
    {
        Assert.False(PartRules.TryCreate(Catalog, parts, out var tree, out var error));
        Assert.Null(tree);
        Assert.Contains(reason, error);
    }

    /// <summary>Every local and composed frame is pinned, including non-cardinal tilt and twist.</summary>
    [Fact]
    public void RecordedDesignAndPoses()
    {
        var ship = Fixture();
        var bytes = PartBytes.Encode(ship, out var hash);
        Assert.Equal(SHA256.HashData(bytes), hash);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        foreach (var pose in ship.Poses)
            foreach (var v in new[] { pose.Origin, pose.X, pose.Y, pose.Z })
            {
                writer.Write(v.X);
                writer.Write(v.Y);
                writer.Write(v.Z);
            }
        Assert.Equal("34808B48255F2D0C110F48236F5BD5262E7F34E441BECBFFAE5204F597540607", Convert.ToHexString(hash));
        Assert.Equal("AAA7015611A66D31CADB8617443FDA111964020E6997AA82992FCED271FA0C3F", Convert.ToHexString(SHA256.HashData(stream.ToArray())));
    }

    /// <summary>Geometry, figures and node frames use one length, with independent mass shares.</summary>
    [Fact]
    public void ExpansionAndClassChanges()
    {
        var ship = Fixture();
        Assert.Equal(8, ship.BoxCount);
        var tube = ship.Resolved[1];
        Assert.Equal("fuselage", tube.Definition.Role);
        Assert.Equal("industrial", tube.Definition.Variant);
        Assert.Equal(8000, tube.Definition.Materials["iron"]);
        Assert.Equal(3000, tube.LengthMm);
        Assert.Equal(3000, tube.Box(0).Max.Z);
        Assert.Equal(3000, tube.Node(1).At.Z);
        Assert.Equal(5, tube.Figure("mass"));
        Assert.Equal(12, tube.Figure("capacity"));
        Assert.Equal(0, tube.Figure("thrust"));
        Assert.Equal(7000, ship.Resolved[2].Box(1).MassShare);
        Assert.Equal(new Double3(0, 0, 4.5), ship.Poses[2].Origin);
        Assert.Equal(new Double3(0, 0, 5), ship.Poses[3].Origin);
        var medium = Tube with { Size = "M" };
        Refuse("incompatible", Cab, medium);
        var changed = Build(new("core", "M"), medium);
        Assert.Equal(9, changed.Resolved[1].Figure("mass"));
        Assert.Equal(2000, changed.Resolved[1].Box(0).Max.X);
        Refuse("incompatible", new("core", "M"), medium, Tube with { Parent = 1 });
        Assert.Equal(12000, Build(Cab, Tube with { Steps = 12 }).Resolved[1].LengthMm);
    }

    /// <summary>Opposed faces cancel at zero twist. Each positive twist turns about the child's outward normal.</summary>
    [Fact]
    public void HandWorkedPoses()
    {
        var turn = Tube with { Join = new("tail", "nose", new(Z: 90)) };
        var ship = Build(Cab, turn, turn with { Parent = 1 }, Deck with { Join = new("deck", "nose", new(X: 90), 200, -300) });
        Assert.Equal(new Double3(0, -1, 0), ship.Poses[1].X);
        Assert.Equal(new Double3(-1, 0, 0), ship.Poses[2].X);
        Assert.Equal(new Double3(0, 0, 4), ship.Poses[2].Origin);
        Assert.Equal(new Double3(0.2, 1, 0.3), ship.Poses[3].Origin);
        Assert.Equal(new Double3(0, 0, -1), ship.Poses[3].Z);
        Assert.Equal(new Double3(0, 0, 1), Build(Cab, Deck with { Join = new("deck", "nose", new(Y: 90)) }).Poses[1].Y * -1);
    }

    /// <summary>Reparenting preserves every descendant and remaps indices on both sides of a splice.</summary>
    [Fact]
    public void BranchesAndCanonicalOrder()
    {
        var ship = Fixture();
        Assert.Equal(5, ship.Branch(1).Length);
        Assert.Equal(3, ship.Branch(3).Length);
        Assert.False(ship.TryDetach(0, out _, out _, out _));
        Assert.True(ship.TryDetach(1, out var rest, out var branch, out var error), error);
        Assert.Equal(2, rest!.Parts.Length);
        Assert.Equal(-1, branch[0].Parent);
        Assert.Equal(2, branch[4].Parent);
        Assert.True(rest.TryAttach(0, ship.Parts[1].Join, branch, out var copy, out error), error);
        Assert.Equal(ship.Parts.ToArray(), copy!.Parts.ToArray());
        Assert.Equal(ship.Poses.ToArray(), copy.Poses.ToArray());
        Assert.False(copy.TryAttach(0, ship.Parts[1].Join, branch, out _, out _));
        Assert.False(rest.TryAttach(2, default, branch, out _, out _));
        branch[1] = branch[1] with { Parent = 1 };
        Assert.False(rest.TryAttach(0, ship.Parts[1].Join, branch, out _, out _));
        var two = Build(Cab, Deck, Tube);
        Assert.Equal(Tube, two.Parts[1]);
        Assert.True(two.TryAttach(1, Tube.Join, [new("tube", "S", 1)], out var three, out error), error);
        Assert.Equal(1, three!.Parts[2].Parent);
        Assert.Equal(Deck, three.Parts[3]);
    }

    /// <summary>Every permitted layout fills exactly once. Extra slots and mixed layouts are refused.</summary>
    [Theory]
    [InlineData("S", "S", 1, 2000)]
    [InlineData("M", "S", 2, 4000)]
    [InlineData("M", "M", 1, 4000)]
    [InlineData("L", "S", 4, 8000)]
    [InlineData("L", "M", 2, 8000)]
    [InlineData("L", "L", 1, 8000)]
    public void BayLayouts(string size, string module, int count, int width)
    {
        Assert.Equal(width, Catalog.Sizes[size].WidthMm);
        var parts = new List<PartInstance> { new("core", size), Bay with { Size = size } };
        for (int i = 1; i <= count; i++) parts.Add(Cell with { Size = module, Join = new(module + i) });
        var ship = Build(parts.ToArray());
        Assert.Equal(new Double3((1 - count) * Catalog.Sizes[module].WidthMm / 2000d, 0, 1), ship.Poses[2].Origin);
        Refuse("occupied", [.. parts, parts[^1]]);
        Refuse("unknown parent interface", [.. parts, parts[^1] with { Join = new(module + (count + 1)) }]);
    }

    /// <summary>Module mode, class, layout and fixed poses are independent checks.</summary>
    [Fact]
    public void SlotRefusals()
    {
        var core = new PartInstance("core", "M");
        Refuse("matching module", core, Bay, Cell with { Size = "L", Join = new("M1") });
        Refuse("matching module", core, Bay, Cell with { Type = "cab" });
        Refuse("matching module", core, Bay, Cell with { Join = new("S1", "nose") });
        Refuse("conflicting", core, Bay, Cell, Cell with { Size = "M", Join = new("M1") });
        Refuse("rotation", core, Bay, Cell with { Join = new("S1", Angles: new(Z: 1)) });
        Refuse("requires a bay", Cab, Deck with { Type = "gyro" });
        Assert.Equal("cell", Build(Cab, Deck with { Join = Tube.Join }).Parts[1].Type);
    }

    /// <summary>Neither catalogue nor interface enumeration order can change encoded indices.</summary>
    [Fact]
    public void CatalogueOrderIsIrrelevant()
    {
        var data = System.Text.Json.Nodes.JsonNode.Parse(Content)!;
        var definitions = data["parts"]!.AsArray();
        foreach (var definition in definitions)
        {
            var nodes = definition!["nodes"]!.AsArray();
            definition["nodes"] = new System.Text.Json.Nodes.JsonArray(nodes.Reverse().Select(n => n!.DeepClone()).ToArray());
        }
        data["parts"] = new System.Text.Json.Nodes.JsonArray(definitions.Reverse().Select(d => d!.DeepClone()).ToArray());
        var reordered = PartCatalog.Load(data.ToJsonString());
        var ship = Fixture();
        var bytes = PartBytes.Encode(ship, out var hash);
        Assert.True(PartBytes.TryDecode(reordered, bytes, hash, out var read, out var error), error);
        Assert.Equal(ship.Parts.ToArray(), read!.Parts.ToArray());
        Assert.Equal(ship.Poses.ToArray(), read.Poses.ToArray());
    }

    /// <summary>Splicing before another branch remaps that branch's internal parent references.</summary>
    [Fact]
    public void SpliceBeforeAnotherBranch()
    {
        var catalog = PartCatalog.Load(Content.Replace("\"at\": {}}", "\"at\": {}, \"onSurface\": true}"));
        var first = Tube with { Join = Deck.Join with { U = -1 } };
        var second = Tube with { Join = Deck.Join };
        Assert.True(PartRules.TryCreate(catalog, [Cab, first, second, Tube with { Parent = 2 }], out var ship, out var error), error);
        Assert.True(ship!.TryAttach(1, Tube.Join, [new("tube", "S", 1)], out var full, out error), error);
        Assert.Equal(3, full!.Parts[4].Parent);
        Assert.True(full.TryDetach(2, out var rest, out _, out error), error);
        Assert.Equal(ship.Parts.ToArray(), rest!.Parts.ToArray());
    }

    /// <summary>The root and every parent must lie on the currently open preorder path.</summary>
    [Fact]
    public void StructuralRefusals()
    {
        Refuse("count");
        Refuse("count", new PartInstance[65]);
        Refuse("unknown", new PartInstance[1]);
        Refuse("unknown", Cab with { Size = "XXL" });
        Refuse("Root", Tube with { Parent = -1, Join = default });
        Refuse("Root", Cab with { Parent = 0 });
        Refuse("Root", Cab with { Join = Tube.Join });
        Refuse("parent", Cab, Cab);
        Refuse("parent", Cab, Tube with { Parent = 1 });
        Refuse("parent", Cab, Tube with { Parent = int.MaxValue });
        Refuse("parent", Cab, Tube with { Parent = 2 }, Tube with { Parent = 1 });
        Refuse("preorder", Cab, Tube, Deck, Tube with { Parent = 1 });
        Refuse("length", Cab with { Steps = 1 });
        foreach (int steps in new[] { int.MinValue, 0, 13, int.MaxValue })
            Refuse("length", Cab, Tube with { Steps = steps });
    }

    /// <summary>Both halves of a joint are occupied. Surface coordinates distinguish point attachments.</summary>
    [Fact]
    public void JointRefusals()
    {
        Refuse("occupied", Cab, Tube, Tube);
        Refuse("occupied", Cab, Tube, Tube with { Parent = 1, Join = new("nose", "tail") });
        Refuse("occupied", Cab, Deck, Deck);
        Refuse("parent interface", Cab, Tube with { Join = new("bad", "nose") });
        Refuse("child face", Cab, Tube with { Join = new("tail") });
        Refuse("incompatible", Cab, Tube with { Join = Deck.Join });
        Refuse("incompatible", Cab, Cab with { Parent = 0, Join = new("tail", "deck") });
        Refuse("coordinates", Cab, Tube with { Join = Tube.Join with { V = 1 } });
        Refuse("coordinates", Cab, Deck with { Join = Deck.Join with { U = int.MinValue } });
        Refuse("coordinates", Cab, Deck with { Join = Deck.Join with { V = 1001 } });
        Refuse("rotation", Cab, Tube with { Join = Tube.Join with { Angles = new(1) } });
        Refuse("rotation", Cab, Tube with { Join = Tube.Join with { Angles = new(Y: 1) } });
        Refuse("rotation", Cab, Deck with { Join = Deck.Join with { Angles = new(Z: -1) } });
        Refuse("rotation", Cab, Deck with { Join = Deck.Join with { Angles = new(360) } });
        var ship = Build(Cab, Deck, Deck with { Join = new("deck", "nose", new(359, 359, 359), -1000, 1000) });
        Assert.Equal(-1000, ship.Parts[1].Join.U);
    }

    /// <summary>Each budget applies independently even when a short input implies a large expansion.</summary>
    [Theory]
    [InlineData("maxDepth", 2, "deep")]
    [InlineData("maxBytes", 79, "byte")]
    [InlineData("maxBoxes", 3, "boxes")]
    [InlineData("maxExtentMm", 4500, "extent")]
    [InlineData("maxJsonBytes", 10, "file")]
    public void Limits(string key, int value, string reason)
    {
        var data = System.Text.Json.Nodes.JsonNode.Parse(Content)!;
        data["limits"]![key] = value;
        var catalog = PartCatalog.Load(data.ToJsonString());
        Assert.False(PartRules.TryCreate(catalog, [Cab, Tube, new("adapter", "S", 0, 1, Tube.Join)], out _, out var error));
        Assert.Contains(reason, error);
    }

    /// <summary>Content errors fail at load time, before evaluating any ship.</summary>
    [Theory]
    [InlineData("\"maxDepth\": 16", "\"maxDepth\": 0")]
    [InlineData("\"maxBoxesPerPart\": 4", "\"maxBoxesPerPart\": 1")]
    [InlineData("\"widthMm\": 2000", "\"widthMm\": 0")]
    [InlineData("\"S\": 4", "\"S\": 3")]
    [InlineData("\"M\": 2", "\"X\": 2")]
    [InlineData("\"id\": \"deck\"", "\"id\": \"tail\"")]
    [InlineData("\"id\": \"cab\"", "\"id\": \"core\"")]
    [InlineData("\"kind\": \"surface\"", "\"kind\": \"unknown\"")]
    [InlineData("\"halfU\": 1000", "\"halfU\": 0")]
    [InlineData("\"iron\": 8000", "\"ice\": 8000")]
    [InlineData("\"nickel\": 2000", "\"nickel\": 1")]
    [InlineData("\"massShare\": 3000", "\"massShare\": 0")]
    [InlineData("\"fixed\": 2", "\"fixed\": -1")]
    [InlineData("\"perStep\": 4", "\"perStep\": 1e308")]
    [InlineData("\"stepMm\": 1000", "\"stepMm\": 2147483647")]
    [InlineData("\"maxSteps\": 12", "\"maxSteps\": 0")]
    [InlineData("\"x\": -1000", "\"x\": 1000")]
    [InlineData("\"z\": 1000", "\"end\": true")]
    public void BadContent(string before, string after)
    {
        Assert.Contains(before, Content);
        Assert.Throws<InvalidDataException>(() => PartCatalog.Load(Content.Replace(before, after)));
    }

    /// <summary>Both serializations preserve every choice and the exact resulting canonical records.</summary>
    [Fact]
    public void RoundTrips()
    {
        var ship = Fixture();
        var json = PartBytes.ToJson(ship);
        var bytes = PartBytes.Encode(ship, out var hash);
        Assert.True(PartBytes.TryJson(Catalog, json, out var fromJson, out var error), error);
        Assert.True(PartBytes.TryDecode(Catalog, bytes, hash, out var fromBytes, out error), error);
        foreach (var read in new[] { fromJson!, fromBytes! })
        {
            Assert.Equal(ship.Parts.ToArray(), read.Parts.ToArray());
            Assert.Equal(ship.Poses.ToArray(), read.Poses.ToArray());
            Assert.Equal(json, PartBytes.ToJson(read));
            Assert.Equal(bytes, PartBytes.Encode(read, out var digest));
            Assert.Equal(hash, digest);
        }
    }

    /// <summary>Truncation, invalid indices, dishonest counts and even valid but unsorted siblings fail closed.</summary>
    [Fact]
    public void HostileBytes()
    {
        static void Reject(byte[] data)
        {
            Assert.False(PartBytes.TryDecode(Catalog, data, SHA256.HashData(data), out var tree, out var error));
            Assert.Null(tree);
            Assert.NotEmpty(error);
        }
        var bytes = PartBytes.Encode(Fixture(), out var hash);
        Assert.False(PartBytes.TryDecode(Catalog, bytes, hash[..31], out _, out _));
        Assert.False(PartBytes.TryDecode(Catalog, bytes, new byte[32], out _, out _));
        for (int i = 0; i < bytes.Length; i++) Reject(bytes[..i]);
        Reject([.. bytes, 0]);
        Reject(new byte[4097]);
        foreach (int offset in new[] { 0, 2, 4, 8, 10, 12, 14, 16, 18, 32, 34, 36, 38, 42, 48 })
        {
            var bad = bytes.ToArray();
            bad[offset] ^= 0x7f;
            Reject(bad);
        }
        var wrongCount = bytes.ToArray();
        wrongCount[4]++;
        Reject(wrongCount);
        var unsorted = PartBytes.Encode(Build(Cab, Tube, Deck), out _);
        Reject([.. unsorted[..36], .. unsorted[64..], .. unsorted[36..64]]);
        for (int i = 0; i < bytes.Length; i++)
        {
            var mutated = bytes.ToArray();
            mutated[i] ^= 0xff;
            if (PartBytes.TryDecode(Catalog, mutated, SHA256.HashData(mutated), out var read, out _))
                Assert.Equal(mutated, PartBytes.Encode(read!, out _));
        }
    }

    /// <summary>Design files cannot bypass structural checks or smuggle fractional degrees into the tree.</summary>
    [Fact]
    public void HostileJson()
    {
        var valid = Encoding.UTF8.GetString(PartBytes.ToJson(Fixture()));
        foreach (var bad in new[] { "", "null", "{}", valid[..^1], valid.Replace("\"version\":2", "\"version\":3"),
            valid.Replace("\"z\":17", "\"z\":0.5"), valid.Replace("\"parent\":0", "\"parent\":2"),
            valid.Replace("\"cab\"", "null"), valid.Replace("\"cab\"", "\"cab\",\"type\":\"core\""),
            valid.Replace("\"cab\"", "\"bad\""), valid.Replace("\"tail\"", "\"\\uD800\"") })
        {
            Assert.False(PartBytes.TryJson(Catalog, Encoding.UTF8.GetBytes(bad), out var tree, out var error), bad);
            Assert.Null(tree);
            Assert.NotEmpty(error);
        }
        Assert.False(PartBytes.TryJson(Catalog, new byte[32769], out _, out _));
    }

    /// <summary>Expanded geometry, figures and pose arithmetic need no per-use scratch allocation.</summary>
    [Fact]
    public void EvaluationAllocatesNothing()
    {
        var ship = Fixture();
        var part = ship.Resolved[1];
        var probe = new AllocationProbe();
        double result = 0;
        while (probe.Measuring())
        {
            var frame = part.Node(1).Frame().Mate(new(11, 23, 37), part.Node(0).Frame());
            result = frame.Point(part.Box(0).Max.Metres).Z + part.Figure("mass") + ship.Branch(1).Length;
        }
        Assert.True(result > 10);
        Assert.Equal(0, probe.Bytes);
    }
}
