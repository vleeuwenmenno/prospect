using System.Diagnostics;
using System.Numerics;
using System.Text.Json.Nodes;
using Prospect.Engine.IO;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>Part editing without a client, a live catalogue or a server.</summary>
public sealed class PartDraftTests
{
    private static readonly string Fixture = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures/part-catalog.json"));
    private static readonly PartCatalog Catalog = PartCatalog.Load(Fixture);
    private static readonly PartCatalog Industrial = PartCatalog.Load(File.ReadAllText(AppPaths.Content("parts", "industrial.json")));
    private static readonly PartAttachment Tail = new("tail", "nose");
    private static readonly PartAttachment Deck = new("deck", "nose");

    private static PartDraft Draft(PartCatalog? catalog = null, string type = "cab", string size = "S", int history = 128)
    {
        Assert.True(PartRules.TryCreate(catalog ?? Catalog, [new(type, size)], out var tree, out var error), error);
        return new(tree!, history);
    }

    private static void Done(PartEdit result) => Assert.Equal(PartEdit.Done, result);
    private static byte[] Bytes(PartDraft d) => PartBytes.Encode(d.Tree, out _);

    /// <summary>Dry figures, branch motion, rejected edits and history all read the same tree.</summary>
    [Fact]
    public void Edit()
    {
        var d = Draft();
        Assert.Equal(PartEdit.Root, d.Delete(0));
        Assert.Equal(PartEdit.Root, d.Grab(0));
        Assert.Equal(PartEdit.Root, d.Rotate(0, default));
        Assert.Equal(PartEdit.UnknownPart, d.Delete(-1));
        Assert.Equal(PartEdit.UnknownPart, d.Hold("bad", "S"));
        Assert.Equal(PartEdit.UnknownNode, d.Attach(0, new("bad"), "tube", "S", 2));
        Assert.Equal(PartEdit.WrongClass, d.Attach(0, Tail, "tube", "M", 2));
        Assert.Equal(PartEdit.BadLength, d.Attach(0, Tail, "tube", "S"));
        Assert.Equal(PartEdit.WrongKind, d.Attach(0, Deck, "tube", "S", 1));
        Assert.Equal(PartEdit.Outside, d.Attach(0, Deck with { V = 1001 }, "cell", "S"));
        Assert.False(d.Dirty);
        Done(d.Attach(0, Tail, "tube", "S", 2));
        Done(d.Attach(1, Tail, "cell", "S"));
        Assert.Equal(PartEdit.Taken, d.Attach(1, new("nose", "nose"), "cell", "S"));
        Assert.Equal(PartEdit.BadLength, d.Resize(1, 13));
        Assert.Equal(PartEdit.BadRotation, d.Rotate(1, new(1)));
        Assert.Equal(PartEdit.BadRotation, d.Rotate(1, new(Z: 360)));
        Assert.Equal(PartEdit.Unchanged, d.Rotate(1, default));
        Assert.Equal(PartEdit.WrongRole, d.Replace(1, "cell"));
        Assert.Equal(PartEdit.UnknownPart, d.Replace(1, "missing"));
        Assert.Equal(2, d.UndoDepth);
        Done(d.Resize(1, 3));
        Done(d.Rotate(1, new(Z: 45)));
        Assert.Equal(4, d.Tree.Poses[2].Origin.Z);
        Assert.Equal(9, d.Dry.Mass, 10);
        Assert.Equal(new PartMassSums(d.Tree).Refresh([7]), d.Dry);
        Assert.Equal(["iron", "nickel"], d.Ores.Keys);
        Assert.Equal(7.2, d.Ores["iron"], 9);
        Assert.Equal(5, d.Bounds.Max.Z, 4);
        Assert.True(d.Bounds.Max.X > 1.4f);
        Assert.Contains(new PartWarning(PartWarningKind.NoPower), d.Warnings.ToArray());
        Assert.Contains(new PartWarning(PartWarningKind.NoEngine), d.Warnings.ToArray());
        var bytes = Bytes(d);
        Done(d.Delete(1));
        Assert.Equal(1, d.Count);
        Assert.True(d.Undo());
        Assert.Equal(bytes, Bytes(d));
        Assert.True(d.Redo());
        Assert.Equal(1, d.Count);
        while (d.Undo()) { }
        Assert.False(d.Dirty);
        Done(d.Attach(0, Deck, "cell", "S"));
        Assert.False(d.Redo());
    }

    /// <summary>Put back, move, copy and park the entire subtree. Parking is never in the design file.</summary>
    [Fact]
    public void Branch()
    {
        var d = Draft();
        Assert.Equal(PartEdit.Empty, d.Paste());
        Assert.Equal(PartEdit.Root, d.Copy(0));
        Done(d.Attach(0, Tail, "tube", "S", 1));
        Done(d.Attach(1, Tail, "tube", "S", 1));
        Done(d.Attach(2, Tail, "tube", "S", 2));
        var bytes = Bytes(d);
        Done(d.Grab(2));
        Assert.Equal(2, d.GhostParts().Length);
        Assert.False(d.Undo());
        Assert.Equal(PartEdit.Holding, d.Delete(1));
        Assert.Equal(PartEdit.Taken, d.Drop(1, new("tail", "tail")));
        d.Cancel();
        Assert.Equal(bytes, Bytes(d));
        Done(d.Grab(2));
        d.Snap(default, default, 0, new(5, 6, 7));
        Done(d.Park());
        Assert.Equal(2, d.Count);
        Assert.Equal(2, d.LooseParts(0).Length);
        Assert.Equal(new Double3(5, 6, 7), d.LoosePoses(0)[0].Origin);
        Assert.True(d.Undo());
        Assert.Equal(bytes, Bytes(d));
        Assert.True(d.Redo());
        Done(d.TakeLoose(0));
        d.Cancel();
        Assert.Equal(1, d.LooseCount);
        Done(d.TakeLoose(0));
        Done(d.Drop(1, Tail));
        Assert.Equal(bytes, Bytes(d));
        Done(d.Copy(2));
        Done(d.Paste());
        Done(d.Drop(3, Tail));
        Assert.Equal(6, d.Count);
        Done(d.Grab(4));
        Assert.Equal(PartEdit.Taken, d.Drop(1, Tail));
        Done(d.Drop(3, Tail with { Angles = new(Z: 180) }));
        Assert.Equal(180, d.Tree.Parts[4].Join.Angles.Z);
        Assert.True(d.SelectBranch(3));
        Assert.True(d.Select(1));
        Assert.True(d.Select(1, false));
        Assert.Equal(3, d.Selection.ToArray().Count(x => x));
        Done(d.DeleteSelected());
        Assert.Equal(3, d.Count);
        Assert.True(d.SelectType(1));
        Assert.Equal(2, d.Selection.ToArray().Count(x => x));
        Done(d.DeleteSelected());
        Assert.Equal(1, d.Count);
        Assert.Equal(PartEdit.Empty, d.DeleteSelected());
    }

    /// <summary>Each alternative layout works. A physically internal slot can use the enclosing bay's volume.</summary>
    [Theory]
    [InlineData("S", "S", 1)]
    [InlineData("M", "M", 1)]
    [InlineData("M", "S", 2)]
    [InlineData("L", "L", 1)]
    [InlineData("L", "M", 2)]
    [InlineData("L", "S", 4)]
    public void Slots(string size, string module, int count)
    {
        var d = Draft(Catalog, "core", size);
        Done(d.Attach(0, Tail, "bay", size));
        Assert.Contains(new PartWarning(PartWarningKind.EmptyBay, 1), d.Warnings.ToArray());
        for (int i = 1; i <= count; i++) Done(d.Attach(1, new(module + i), "cell", module));
        Assert.DoesNotContain(new PartWarning(PartWarningKind.EmptyBay, 1), d.Warnings.ToArray());
        Assert.Equal(PartEdit.BadRotation, d.Rotate(2, new(Z: 1)));
        Assert.Equal(PartEdit.BayFull, d.Attach(1, new(module + 1), "cell", module));
        if (size != module) Assert.Equal(PartEdit.BayFull, d.Attach(1, new(size + 1), "cell", size));
    }

    /// <summary>The ray chooses the front face, snaps to whole millimetres and respects occupied child faces.</summary>
    [Fact]
    public void Pointer()
    {
        var d = Draft();
        Done(d.Hold("tube", "S", 1));
        Assert.Equal(PartEdit.Miss, d.Snap(new(2, 0, 5), -Vector3.UnitZ, 0.02f, default).Result);
        var end = d.Snap(new(0, 0, 5), -Vector3.UnitZ, 0.02f, default);
        Done(end.Result);
        Assert.Equal(Tail, end.Join);
        Assert.Equal(new Double3(0, 0, 1), end.Pose.Origin);
        Assert.Equal(end.Pose, d.GhostPoses()[0]);
        Done(d.Drop(end.Parent, end.Join));
        Assert.Equal(end.Pose, d.Tree.Poses[1]);
        Done(d.Delete(1));
        Done(d.Hold("cell", "S"));
        var top = new Vector3(0.3332f, 4, 0.4f);
        Assert.True(d.Pick(top, -Vector3.UnitY, out var hit));
        Assert.Equal(Vector3.UnitY, hit.Normal);
        Assert.Equal(0, hit.Part);
        d.HeldAngles = new(15, 5, 20);
        var deck = d.Snap(top, -Vector3.UnitY, 0.02f, default);
        Done(deck.Result);
        Assert.Equal(Deck with { Angles = new(15, 5, 20) }, deck.Join);
        Assert.Equal(new Double3(0, 1, 0), deck.Joint.Z);
        Done(d.Drop(0, deck.Join));
        Assert.Equal(PartEdit.Collides, d.Attach(0, Deck with { U = 333, V = -400 }, "cell", "S"));
        Assert.Equal(PartEdit.Taken, d.Attach(0, deck.Join, "cell", "S"));
        d = Draft();
        Assert.Equal(PartEdit.NeedsBay, d.Attach(0, Tail, "gyro", "S"));
        Done(d.Attach(0, Tail, "bay", "S"));
        Done(d.Hold("gyro", "S"));
        var slot = d.Snap(new(0, 3, 1), -Vector3.UnitY, 0.02f, default);
        Done(slot.Result);
        Assert.Equal(new PartAttachment("S1"), slot.Join);
    }

    /// <summary>Mirror the industrial pads, including tilt, and move the pair from the fore to the aft pads.</summary>
    [Fact]
    public void Mirror()
    {
        var d = Draft(Industrial, "cockpit");
        Done(d.Attach(0, Tail, "fuselage", "S", 4));
        Done(d.Attach(1, new("portFore", "base", new(10, 5, 20), 120), "thruster", "S", symmetry: PartSymmetry.Mirror()));
        Assert.Equal(0, d.Skipped);
        Assert.Equal(4, d.Count);
        Assert.Equal("starboardFore", d.Tree.Parts[3].Join.On);
        Assert.Equal(-120, d.Tree.Parts[3].Join.U);
        Assert.Equal(new PartAngles(10, 355, 340), d.Tree.Parts[3].Join.Angles);
        Done(d.Rotate(3, new(15, 5, 30)));
        Assert.Equal(new PartAngles(15, 355, 330), d.Tree.Parts[2].Join.Angles);
        var before = Bytes(d);
        Done(d.Grab(3));
        Assert.Equal(2, d.GhostCount);
        Assert.Equal(2, d.Count);
        d.Cancel();
        Assert.Equal(before, Bytes(d));
        Done(d.Grab(2));
        Done(d.Drop(1, new("portAft", "base")));
        Assert.Equal(4, d.Count);
        Assert.Equal("starboardAft", d.Tree.Parts[3].Join.On);
        Assert.True(d.Undo());
        Assert.Equal(before, Bytes(d));
        Done(d.Delete(3));
        Assert.Equal(2, d.Count);
        Assert.True(d.Undo());
        Assert.True(d.Undo());
        Assert.True(d.Undo());
        Assert.Equal(2, d.Count);
    }

    private static JsonArray Parts(JsonNode data) => data["parts"]!.AsArray();

    private static PartCatalog Ring(bool handed = false)
    {
        var data = JsonNode.Parse(handed ? Fixture.Replace("\"handed\": false", "\"handed\": true") : Fixture)!;
        var nodes = Parts(data)[0]!["nodes"]!.AsArray();
        nodes.Clear();
        foreach (var (name, x, y) in new[] { ("east", 3000, 0), ("north", 0, 3000), ("west", -3000, 0), ("south", 0, -3000) })
            nodes.Add(new JsonObject
            {
                ["id"] = name,
                ["kind"] = "stack",
                ["size"] = "S",
                ["at"] = new JsonObject { ["x"] = x, ["y"] = y, ["z"] = 1000 }
            });
        return PartCatalog.Load(data.ToJsonString());
    }

    /// <summary>Four poses around the parent's axis. A blocked copy is skipped and stays independent.</summary>
    [Fact]
    public void Radial()
    {
        var d = Draft(Ring());
        var east = new PartAttachment("east", "nose");
        Assert.Equal(PartEdit.BadSymmetry, d.Attach(0, east, "tube", "S", 1, new(Radial: 5)));
        Done(d.Attach(0, east, "tube", "S", 1, new(Radial: 4)));
        Assert.Equal(5, d.Count);
        Assert.Equal(1, d.UndoDepth);
        Assert.Equal(270, d.Tree.Parts[2].Join.Angles.Z);
        Done(d.Resize(2, 2));
        Done(d.Rotate(1, new(Z: 15)));
        Assert.Equal(285, d.Tree.Parts[2].Join.Angles.Z);
        Assert.All(d.Tree.Parts[1..].ToArray(), p => Assert.Equal(2, p.Steps));
        Done(d.Grab(2));
        Assert.Equal(4, d.GhostCount);
        d.Cancel();
        Done(d.Delete(1));
        Assert.Equal(1, d.Count);
        Done(d.Attach(0, new("north", "nose"), "tube", "S", 1));
        Done(d.Attach(0, east, "tube", "S", 2, new(Radial: 4)));
        Assert.Equal(1, d.Skipped);
        Done(d.Delete(1));
        Assert.Equal(2, d.Count);
        Assert.Equal("north", d.Tree.Parts[1].Join.On);
        Assert.True(d.Undo());
        Assert.True(d.Undo());
        Assert.Equal(2, d.Count);
    }

    /// <summary>Small pointer jitter does not alternate between two otherwise equal candidates.</summary>
    [Fact]
    public void Hysteresis()
    {
        var d = Draft(Ring());
        Done(d.Hold("tube", "S", 1));
        PartSnap Aim(float x) => d.Snap(new(x, 1.5f, 5), -Vector3.UnitZ, 0.75f, default);
        Assert.Equal("east", Aim(1.52f).Join.On);
        Assert.Equal("east", Aim(1.48f).Join.On);
        Assert.Equal("north", Aim(1).Join.On);
        Assert.Equal("north", Aim(1.52f).Join.On);
        Assert.Equal(PartEdit.Miss, Aim(20).Result);
        Assert.Equal("east", Aim(1.52f).Join.On);
    }

    /// <summary>Swap variants without losing a branch when the new part lacks its node.</summary>
    [Fact]
    public void Variants()
    {
        var data = JsonNode.Parse(Fixture)!;
        var parts = Parts(data);
        var variant = parts[4]!.DeepClone();
        variant["id"] = "smooth";
        variant["variant"] = "smooth";
        parts.Add(variant);
        var cap = variant.DeepClone();
        cap["id"] = "closed";
        cap["nodes"]!.AsArray().RemoveAt(1);
        parts.Add(cap);
        var d = Draft(PartCatalog.Load(data.ToJsonString()));
        Done(d.Attach(0, Tail, "tube", "S", 2));
        Done(d.Attach(1, Tail, "tube", "S", 1));
        Done(d.Attach(2, Tail, "cell", "S"));
        var before = Bytes(d);
        Assert.True(d.SelectType(1));
        Done(d.ReplaceSelected("smooth"));
        Assert.Equal("smooth", d.Tree.Parts[2].Type);
        Assert.Equal(4, d.Count);
        Assert.True(d.Undo());
        Assert.Equal(before, Bytes(d));
        Done(d.Replace(1, "closed"));
        Assert.Equal(2, d.Count);
        Assert.Equal(2, d.LooseParts(0).Length);
        Assert.True(d.Undo());
        Assert.Equal(before, Bytes(d));
        Assert.Equal(0, d.LooseCount);
    }

    /// <summary>Advisory fuel and operating requirements do not forbid an external mounting.</summary>
    [Fact]
    public void Warnings()
    {
        var data = JsonNode.Parse(File.ReadAllText(AppPaths.Content("parts", "industrial.json")))!;
        foreach (var p in Parts(data))
        {
            var role = p!["role"]!.GetValue<string>();
            if (role == "reactor") p["module"]!["requiresBayToRun"] = true;
        }
        var d = Draft(PartCatalog.Load(data.ToJsonString()), "cockpit");
        Done(d.Attach(0, Tail, "engine", "S"));
        Assert.Contains(new PartWarning(PartWarningKind.NoTank, 1, "bipropellant"), d.Warnings.ToArray());
        Done(d.Delete(1));
        Done(d.Attach(0, Tail, "tank", "S", 3));
        Done(d.Attach(1, Tail, "engine", "S"));
        Done(d.Attach(0, new("top", "base"), "reactor", "S"));
        Assert.Equal(new PartWarning[] { new(PartWarningKind.BareModule, 3), new(PartWarningKind.NoPower) }, d.Warnings.ToArray());
    }

    /// <summary>Files have a strict version and budget. Trees loaded through them are editable.</summary>
    [Fact]
    public void DesignFile()
    {
        var d = Draft();
        Done(d.Attach(0, Tail, "tube", "S", 2));
        Done(d.Attach(0, Deck, "cell", "S"));
        var file = PartBytes.ToJson(d.Tree);
        Assert.True(PartBytes.TryJson(Catalog, file, out var tree, out var error), error);
        var loaded = new PartDraft(tree!);
        Assert.False(loaded.Dirty);
        Assert.Equal(Bytes(d), Bytes(loaded));
        Assert.False(PartBytes.TryJson(Catalog, new byte[Catalog.Limits.MaxJsonBytes + 1], out _, out _));
        Assert.False(PartBytes.TryJson(Catalog, file[..^1], out _, out _));
        Assert.False(PartBytes.TryJson(Catalog, "{\"version\":4,\"parts\":[{\"type\":\"cab\",\"size\":\"S\"}]}"u8, out _, out _));
        Assert.False(PartBytes.TryJson(Catalog, "{\"version\":1,\"parts\":[{\"type\":\"cab\",\"size\":\"S\",\"parent\":0}]}"u8, out _, out _));
        Assert.False(PartBytes.TryJson(Catalog, "{\"version\":1,\"version\":1,\"parts\":[]}"u8, out _, out _));
    }

    /// <summary>After history eviction, undoing all reachable steps still leaves a changed design.</summary>
    [Fact]
    public void Bounded()
    {
        var d = Draft(history: 2);
        Done(d.Attach(0, Tail, "tube", "S", 1));
        Done(d.Resize(1, 2));
        Done(d.Resize(1, 3));
        Assert.True(d.Undo());
        Assert.True(d.Undo());
        Assert.False(d.Undo());
        Assert.True(d.Dirty);
    }

    /// <summary>Canonical bytes are the oracle for every history position, through mixed edits and forks.</summary>
    [Fact]
    public void RandomScript()
    {
        var catalog = Ring();
        var d = Draft(catalog, history: 4096);
        var random = new Random(1234);
        var initial = Bytes(d);
        List<byte[]> states = [initial];
        string[] nodes = ["east", "north", "west", "south"];
        int edits = 0;
        for (int n = 0; n < 3000; n++)
        {
            int i = random.Next(d.Count), depth = d.UndoDepth;
            string name = nodes[random.Next(nodes.Length)];
            var on = new PartAttachment(name, "nose");
            int action = random.Next(12);
            switch (action)
            {
                case 0: d.Undo(); break;
                case 1: d.Redo(); break;
                case 2: d.Rotate(i, new(Z: random.Next(360))); break;
                case 3: d.Resize(i, random.Next(1, 6)); break;
                case 4: case 5: d.Delete(i); break;
                case 6: d.Attach(0, on, "tube", "S", 1, new(Radial: 4)); break;
                case 7:
                    if (d.Grab(i) == PartEdit.Done) { d.Drop(0, on); d.Cancel(); }
                    break;
                case 8:
                    if (d.Copy(i) == PartEdit.Done) { d.Paste(); d.Drop(0, on); d.Cancel(); }
                    break;
                case 9: d.Attach(i, Tail, "tube", "S", 1); break;
                default: d.Attach(0, on, "tube", "S", 1); break;
            }
            var bytes = PartBytes.Encode(d.Tree, out var hash);
            if (action > 1 && d.UndoDepth > depth)
            {
                states.RemoveRange(depth + 1, states.Count - depth - 1);
                states.Add(bytes);
                edits++;
            }
            Assert.Equal(states[d.UndoDepth], bytes);
            Assert.True(PartBytes.TryDecode(catalog, bytes, hash, out var copy, out var error), error);
            Assert.Equal(bytes, Bytes(new PartDraft(copy!)));
        }
        Assert.True(edits > 500);
        while (d.Undo()) Assert.Equal(states[d.UndoDepth], Bytes(d));
        Assert.Equal(initial, Bytes(d));
        Assert.False(d.Dirty);
    }

    /// <summary>
    /// The complete pick, snap and ghost check of a pointer move, alone, mirrored and eight times round: no memory, the
    /// copies included. A deep chain has two nodes per part.
    /// </summary>
    [Theory]
    [InlineData(20, 1)]
    [InlineData(20, 2)]
    [InlineData(20, 8)]
    [InlineData(128, 1)]
    [InlineData(128, 2)]
    [InlineData(128, 8)]
    [InlineData(2000, 1)]
    public void PointerCost(int count, int copies)
    {
        var data = JsonNode.Parse(Fixture)!;
        var limits = data["limits"]!;
        foreach (string key in new[] { "maxParts", "maxBoxes", "maxDepth" }) limits[key] = 3000;
        foreach (string key in new[] { "maxBytes", "maxJsonBytes", "maxExtentMm" }) limits[key] = 3000000;
        var ring = Parts(data)[0]!["nodes"]!.AsArray();
        for (int i = 0; i < 8; i++) ring.Add(RingNode(i, 8));
        var catalog = PartCatalog.Load(data.ToJsonString());
        var parts = new PartInstance[count];
        parts[0] = new("cab", "S");
        for (int i = 1; i < count; i++) parts[i] = new("tube", "S", 1, i - 1, Tail);
        Assert.True(PartRules.TryCreate(catalog, parts, out var tree, out var error), error);
        var draft = new PartDraft(tree!);
        Done(draft.Hold("tube", "S", 1));
        if (copies > 1) Done(draft.SetSymmetry(copies == 2 ? PartSymmetry.Mirror() : new(Radial: copies)));
        var origin = copies == 1 ? new Vector3(4, 0, count) : new Vector3(5, 0, 9);
        var direction = copies == 1 ? -Vector3.UnitX : -Vector3.UnitZ;
        bool Frame()
        {
            var snap = draft.Snap(origin, direction, 0.05f, default);
            bool picked = draft.Pick(origin, direction, out var hit);
            bool ok = snap.Result == PartEdit.Done && draft.Check(snap.Parent, snap.Join).Result == PartEdit.Done &&
                (copies == 1 ? picked && hit.Part == count - 1 && snap.Parent == count - 1 : snap.Parent == 0);
            for (int i = 0; i < draft.GhostCount; i++)
                ok &= draft.GhostResult(i) == PartEdit.Done && draft.GhostParts(i).Length == draft.GhostPoses(i).Length;
            return ok && draft.GhostCount == copies;
        }
        for (int i = 0; i < 30; i++) Assert.True(Frame());
        var probe = new AllocationProbe();
        bool ok = true;
        const int runs = 500;
        var start = Stopwatch.GetTimestamp();
        for (int i = 0; i < runs; i++)
            while (probe.Measuring()) ok &= Frame();
        double us = Stopwatch.GetElapsedTime(start).TotalMicroseconds / runs;
        Assert.True(ok);
        Assert.Equal(0, probe.Bytes);
        if (Environment.GetEnvironmentVariable("PROSPECT_DRAFT_COST") is { } path)
            File.AppendAllText(path, $"{count} parts, {copies} copies: {us:F2} us/frame, {probe.Bytes} bytes\n");
    }

    private static JsonObject RingNode(int i, int count, int radius = 5000)
    {
        var a = i * Math.Tau / count;
        return new()
        {
            ["id"] = $"n{i}",
            ["kind"] = "stack",
            ["size"] = "S",
            ["at"] = new JsonObject
            {
                ["x"] = Whole(radius * Math.Cos(a)),
                ["y"] = Whole(radius * Math.Sin(a)),
                ["z"] = 1000
            }
        };
    }

    /// <summary>Radial copies round their points to the nearest millimetre, retaining exact whole degrees.</summary>
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(8)]
    public void RingSizes(int count)
    {
        var data = JsonNode.Parse(Fixture)!;
        var nodes = Parts(data)[0]!["nodes"]!.AsArray();
        nodes.Clear();
        for (int i = 0; i < count; i++) nodes.Add(RingNode(i, count));
        var d = Draft(PartCatalog.Load(data.ToJsonString()));
        Done(d.Attach(0, new("n0", "nose"), "tube", "S", 1, new(Radial: count)));
        Assert.Equal(count + 1, d.Count);
        Assert.Equal(0, d.Skipped);
        Done(d.Rotate(1, new(Z: 47)));
        Assert.Equal(0, d.Skipped);
        for (int i = 0; i < count; i++) Assert.Equal((407 - i * 360 / count) % 360, d.Tree.Parts[i + 1].Join.Angles.Z);
    }

    /// <summary>Only the model's local X symmetry can be assumed. A handed model has no twin yet.</summary>
    [Fact]
    public void HandedAndPlanes()
    {
        var d = Draft(Ring());
        Done(d.Attach(0, new("north", "nose"), "tube", "S", 1, PartSymmetry.Mirror(MirrorAxes.Y)));
        Assert.Equal("south", d.Tree.Parts[2].Join.On);
        Assert.Equal(180, d.Tree.Parts[2].Join.Angles.Z);
        Done(d.Grab(1));
        Assert.Equal(PartEdit.Unchanged, d.Drop(0, new("north", "nose")));
        Assert.Equal(1, d.UndoDepth);
        Done(d.Delete(1));
        Done(d.Attach(0, new("east", "nose"), "tube", "S", 1, PartSymmetry.Mirror(MirrorAxes.Z)));
        Assert.Equal(1, d.Skipped);
        d = Draft(Ring(true));
        Done(d.Attach(0, new("east", "nose"), "tube", "S", 1, PartSymmetry.Mirror()));
        Assert.Equal(1, d.Skipped);
        Assert.Equal(2, d.Count);
    }

    /// <summary>Contact at a face is free. One millimetre of penetration is refused, including at a turned joint.</summary>
    [Fact]
    public void Overlap()
    {
        var d = Draft();
        Done(d.Hold("tube", "S", 1));
        Done(d.Check(0, Tail with { Angles = new(Z: 37) }).Result);
        var data = JsonNode.Parse(Fixture)!;
        Parts(data)[0]!["nodes"]![0]!["at"]!["z"] = 999;
        d = Draft(PartCatalog.Load(data.ToJsonString()));
        Done(d.Hold("tube", "S", 1));
        Assert.Equal(PartEdit.Collides, d.Check(0, Tail with { Angles = new(Z: 37) }).Result);
        Assert.Equal(PartEdit.Collides, d.Snap(new(0, 0, 3), -Vector3.UnitZ, 0.02f, default).Result);
        Assert.Equal(PartEdit.Collides, d.Drop(0, Tail));
        Assert.True(d.Holding);
        Assert.False(d.Dirty);
    }

    /// <summary>A copied branch is checked all the way to its tip. Its occupied socket is not available.</summary>
    [Fact]
    public void GhostBranch()
    {
        var d = Draft(Ring());
        Done(d.Attach(0, new("east", "nose"), "tube", "S", 1));
        Done(d.Attach(1, Tail, "tube", "S", 2));
        Done(d.Copy(1));
        Done(d.Paste());
        var ray = new Vector3(-3, 0, 6);
        var snap = d.Snap(ray, -Vector3.UnitZ, 0.02f, default);
        Done(snap.Result);
        Assert.Equal("nose", snap.Join.Using);
        Assert.Equal(new Double3(-3, 0, 2), d.GhostPoses()[1].Origin);
        var probe = new AllocationProbe();
        while (probe.Measuring()) snap = d.Snap(ray, -Vector3.UnitZ, 0.02f, default);
        Assert.Equal(0, probe.Bytes);
        Done(d.Drop(snap.Parent, snap.Join));
        Assert.Equal(5, d.Count);
        Assert.Equal(new Double3(-3, 0, 2), d.Tree.Poses[4].Origin);
    }

    private static JsonObject Socket(string name, int x, int y, int z) => new()
    {
        ["id"] = name,
        ["kind"] = "stack",
        ["size"] = "S",
        ["at"] = new JsonObject { ["x"] = x, ["y"] = y, ["z"] = z }
    };

    private static JsonNode Arms(int count, int radius = 5000)
    {
        var data = JsonNode.Parse(Fixture)!;
        var nodes = Parts(data)[0]!["nodes"]!.AsArray();
        for (int i = 0; i < count; i++) nodes.Add(RingNode(i, count, radius));
        var tube = Parts(data)[4]!;
        var sides = tube["nodes"]!.AsArray();
        sides.Add(Socket("east", 2000, 0, 1000));
        sides.Add(Socket("west", -2000, 0, 1000));
        sides.Add(Socket("north", 0, 2000, 1000));
        sides.Add(Socket("south", 0, -2000, 1000));
        foreach (string axis in new[] { "x", "y" })
        {
            tube["boxes"]![0]!["min"]![axis] = -100;
            tube["boxes"]![0]!["max"]![axis] = 100;
        }
        return data;
    }

    private static readonly PartAttachment First = new("n0", "nose");

    private static void PlaceRing(PartDraft d, int count)
    {
        Done(d.Attach(0, First, "tube", "S", 1));
        int arm = d.Placed;
        Done(d.Attach(arm, Tail, "tube", "S", 1));
        Done(d.Grab(arm));
        Done(d.SetSymmetry(new(Radial: count)));
        Done(d.Drop(0, First));
        Assert.Equal(0, d.Skipped);
    }

    /// <summary>Millimetre rounding on a diagonal can exceed half a millimetre along a rotated tangent.</summary>
    [Theory]
    [InlineData(3, 5001)]
    [InlineData(6, 5001)]
    [InlineData(8, 5000)]
    public void DiagonalNodes(int count, int radius)
    {
        var d = Draft(PartCatalog.Load(Arms(count, radius).ToJsonString()));
        PlaceRing(d, count);
        Done(d.Rotate(2, new(Z: 30)));
        Assert.Equal(0, d.Skipped);
        Assert.Equal(1 + 2 * count, d.Count);
    }

    /// <summary>Returning to the original symmetry also restores the axis above the parent.</summary>
    [Fact]
    public void RestoreAxis()
    {
        var d = Draft(PartCatalog.Load(Arms(2).ToJsonString()));
        PlaceRing(d, 2);
        Done(d.Grab(2));
        Done(d.SetSymmetry(default));
        Done(d.SetSymmetry(new(Radial: 2)));
        Done(d.Check(1, Tail).Result);
        Assert.Equal(2, d.GhostCount);
        Assert.Equal(PartEdit.Unchanged, d.Drop(1, Tail));
    }

    /// <summary>The shorter of two linked tubes rules out a variant that only fits the longer one.</summary>
    [Fact]
    public void ShortPeer()
    {
        var data = Arms(2);
        var longer = Parts(data)[4]!.DeepClone();
        longer["id"] = "longTube";
        longer["variant"] = "long";
        longer["length"]!["minSteps"] = 4;
        Parts(data).Add(longer);
        Parts(data)[0]!["nodes"]!.AsArray().Add(Socket("block", -5000, 0, 4000));
        var d = Draft(PartCatalog.Load(data.ToJsonString()));
        Done(d.Attach(0, new("block", "nose"), "tube", "S", 1));
        Done(d.Attach(0, First, "tube", "S", 2, PartSymmetry.Mirror()));
        Done(d.Resize(d.Placed, 5));
        Assert.Equal(1, d.Skipped);
        Done(d.Delete(1));
        Done(d.Grab(1));
        Assert.Equal(PartEdit.BadLength, d.ReplaceHeld("longTube"));
    }

    /// <summary>ResizeHeld and ReplaceHeld answer Unchanged only when every member already matches.</summary>
    [Fact]
    public void ResizeHeldSyncsMismatchedPeer()
    {
        var data = Arms(2);
        var longer = Parts(data)[4]!.DeepClone();
        longer["id"] = "longTube";
        longer["variant"] = "long";
        longer["length"]!["minSteps"] = 4;
        Parts(data).Add(longer);
        Parts(data)[0]!["nodes"]!.AsArray().Add(Socket("block", -5000, 0, 4000));
        var d = Draft(PartCatalog.Load(data.ToJsonString()));
        Done(d.Attach(0, new("block", "nose"), "tube", "S", 1));
        Done(d.Attach(0, First, "tube", "S", 2, PartSymmetry.Mirror()));
        Done(d.Resize(d.Placed, 5));
        Assert.Equal(1, d.Skipped);
        Done(d.Delete(1));
        Done(d.Grab(On(d, "n0")));
        Assert.Equal((5, 2), (d.GhostParts(0)[0].Steps, d.GhostParts(1)[0].Steps));
        Done(d.ResizeHeld(5));
        Assert.Equal((5, 5), (d.GhostParts(0)[0].Steps, d.GhostParts(1)[0].Steps));
        Assert.Equal(PartEdit.Unchanged, d.ResizeHeld(5));
        Done(d.ReplaceHeld("longTube"));
        Assert.Equal(PartEdit.Unchanged, d.ReplaceHeld("longTube"));
    }

    private static int On(PartDraft d, string name) => Enumerable.Range(1, d.Count - 1).First(i => d.Tree.Parts[i].Join.On == name);

    /// <summary>Rebuilding a missing arm does not duplicate the ordinal of its former child.</summary>
    [Fact]
    public void MissingArm()
    {
        var d = Draft(PartCatalog.Load(Arms(4).ToJsonString()));
        PlaceRing(d, 4);
        Done(d.Grab(2));
        Done(d.Park());
        Done(d.Delete(1));
        Done(d.Attach(0, new("n1", "nose"), "tube", "S", 1));
        Done(d.Attach(0, First, "tube", "S", 1, new(Radial: 4)));
        Done(d.TakeLoose(0));
        Done(d.Drop(On(d, "n0"), Tail));
        Assert.Equal(0, d.Skipped);
        Done(d.Grab(On(d, "n1")));
        Done(d.Drop(0, Tail));
        Done(d.Grab(On(d, "n0")));
        Done(d.Drop(0, First));
        foreach (var group in d.Links.ToArray().Where(l => l.Group != 0).GroupBy(l => l.Group))
            Assert.Equal(group.Count(), group.Select(l => l.Ordinal).Distinct().Count());
    }

    /// <summary>Cutting a ring in half ends its link across the cut, even when each half has two members.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SplitRing(bool replace)
    {
        var data = Arms(4);
        var closed = Parts(data)[4]!.DeepClone();
        closed["id"] = "closed";
        closed["variant"] = "closed";
        while (closed["nodes"]!.AsArray().Count > 2) closed["nodes"]!.AsArray().RemoveAt(2);
        Parts(data).Add(closed);
        var d = Draft(PartCatalog.Load(data.ToJsonString()));
        Done(d.Attach(0, Tail, "tube", "S", 1));
        Done(d.Attach(1, new("east", "nose"), "tube", "S", 1));
        Done(d.Attach(1, new("west", "nose"), "tube", "S", 1));
        PlaceRing(d, 4);
        Done(d.Grab(On(d, "n0") + 1));
        Done(d.Drop(On(d, "east"), new("north", "nose")));
        Assert.Equal(0, d.Skipped);
        if (replace) Done(d.Replace(d.Tree.Parts[On(d, "east")].Parent, "closed"));
        else
        {
            Done(d.Grab(On(d, "east")));
            Done(d.Park());
        }
        Assert.Equal(replace ? 2 : 1, d.LooseCount);
        for (int i = 0; i < d.LooseCount; i++)
            Assert.All(d.LooseLinks(i, 0).ToArray(), l => Assert.Equal(0, l.Group));
    }

    /// <summary>A ring moved onto a single parent turns about that parent in every copy.</summary>
    [Fact]
    public void InnerAxis()
    {
        var d = Draft(PartCatalog.Load(Arms(2).ToJsonString()));
        PlaceRing(d, 2);
        Done(d.Attach(0, Tail, "tube", "S", 1));
        Done(d.Grab(2));
        Done(d.Drop(d.Count - 1, new("north", "nose")));
        Assert.Equal(0, d.Skipped);
        Done(d.Delete(1));
        Done(d.Grab(1));
        Done(d.SetSymmetry(new(Radial: 2)));
        Done(d.Drop(0, First));
        int north = On(d, "north");
        Assert.Equal(1, d.Links[north].Up);
        Assert.Equal(2, d.Symmetry(north).Radial);
        Done(d.Rotate(north, new(Z: 90)));
        Assert.Equal(0, d.Skipped);
    }

    /// <summary>Quarter turns carry the mirror plane inside a branch with them.</summary>
    [Fact]
    public void InnerPlane()
    {
        var d = Draft(PartCatalog.Load(Arms(4).ToJsonString()));
        Done(d.Attach(0, First, "tube", "S", 1));
        Done(d.Attach(1, new("north", "nose"), "tube", "S", 1, PartSymmetry.Mirror(MirrorAxes.Y)));
        Done(d.Grab(1));
        Done(d.SetSymmetry(new(Radial: 4)));
        Done(d.Drop(0, First));
        int child = On(d, "n1") + 1;
        Assert.Equal(PartSymmetry.Mirror(), d.Symmetry(child));
        Done(d.Rotate(child, new(Z: 90)));
        Assert.Equal(0, d.Skipped);
    }

    /// <summary>A blocked peer can leave another peer without a free joint on the next pass.</summary>
    [Fact]
    public void BlockedSlide()
    {
        var data = Arms(2);
        var nodes = Parts(data)[0]!["nodes"]!.AsArray();
        var pad = Socket("pad", 0, 0, 1000);
        pad["kind"] = "surface";
        pad["halfU"] = 900;
        pad["halfV"] = 900;
        nodes.Add(pad);
        nodes.Add(Socket("block", 0, -500, 2500));
        Parts(data)[4]!["nodes"]![0]!["onSurface"] = true;
        var d = Draft(PartCatalog.Load(data.ToJsonString()));
        Done(d.Attach(0, new("block", "nose"), "tube", "S", 1));
        Done(d.Attach(0, new("pad", "nose", U: 500), "tube", "S", 1, new(Radial: 4)));
        int At(int u) => Enumerable.Range(1, d.Count - 1).First(i => d.Tree.Parts[i].Join.U == u);
        Done(d.Attach(At(-500), Tail, "tube", "S", 1));
        Done(d.BeginAdjust(At(500)));
        Assert.Equal(PartEdit.Taken, d.Adjust(u: 0, v: 500));
    }

    /// <summary>The largest authored pad still accepts a mirror near its centre.</summary>
    [Fact]
    public void WidePad()
    {
        var data = JsonNode.Parse(Fixture)!;
        var pad = Parts(data)[0]!["nodes"]![1]!;
        pad["halfU"] = int.MaxValue;
        pad["halfV"] = int.MaxValue;
        var d = Draft(PartCatalog.Load(data.ToJsonString()));
        Done(d.Hold("cell", "S"));
        Done(d.SetSymmetry(PartSymmetry.Mirror()));
        Done(d.Check(0, Deck with { U = 200 }).Result);
        Assert.Equal(PartEdit.Collides, d.GhostResult(1));
        Done(d.Drop(0, Deck with { U = 1200 }));
        Assert.Equal((3, 0), (d.Count, d.Skipped));
    }

    /// <summary>Opposite faces of the command part can mirror through its XY plane.</summary>
    [Fact]
    public void ForeAndAft()
    {
        var data = Arms(2);
        var fore = Socket("fore", 5000, 0, -1000);
        fore["angles"] = new JsonObject { ["y"] = 180 };
        Parts(data)[0]!["nodes"]!.AsArray().Add(fore);
        var d = Draft(PartCatalog.Load(data.ToJsonString()));
        var mode = PartSymmetry.Mirror(MirrorAxes.Z);
        Done(d.Attach(0, First, "tube", "S", 1, mode));
        Assert.Equal(mode, d.Symmetry(On(d, "fore")));
        Done(d.Rotate(d.Placed, new(Z: 30)));
        Assert.Equal(0, d.Skipped);
        Assert.Equal(mode, d.Symmetry(On(d, "fore")));
    }

    /// <summary>The parked arms and their children still share the original axis.</summary>
    [Fact]
    public void ParkRing()
    {
        var d = Draft(PartCatalog.Load(Arms(4).ToJsonString()));
        PlaceRing(d, 4);
        Done(d.Grab(1));
        Done(d.Park());
        Done(d.TakeLoose(0));
        Done(d.Drop(0, First));
        Done(d.Grab(2));
        Assert.Equal(5, d.Count);
        Assert.Equal(4, d.GhostCount);
    }

    /// <summary>A copy landing on a joint already claimed by an earlier copy is Taken, so ghosts and Drop agree.</summary>
    [Fact]
    public void DuplicateJointIsTaken()
    {
        // Standard pad where banker's rounding maps two radial copies to the same millimetre coordinate.
        var data = JsonNode.Parse(Fixture)!;
        var pad = Socket("bigpad", 0, 0, 1000);
        pad["kind"] = "surface";
        pad["halfU"] = 1000;
        pad["halfV"] = 1000;
        Parts(data)[0]!["nodes"]!.AsArray().Add(pad);
        var tube = Parts(data)[4]!;
        tube["nodes"]![0]!["onSurface"] = true;
        tube["boxes"]![0]!["min"]!["x"] = 200;
        tube["boxes"]![0]!["max"]!["x"] = 300;
        tube["boxes"]![0]!["min"]!["y"] = 200;
        tube["boxes"]![0]!["max"]!["y"] = 300;
        var d = Draft(PartCatalog.Load(data.ToJsonString()));
        Done(d.Hold("tube", "S", 1));
        Done(d.SetSymmetry(new(Radial: 6)));
        PartAttachment at = new("bigpad", "nose", U: 1, V: 0);
        Done(d.Check(0, at).Result);
        Assert.Equal(6, d.GhostCount);
        Assert.Equal(PartEdit.Taken, d.GhostResult(2));
        Assert.Equal(PartEdit.Taken, d.GhostResult(5));
        int done = Enumerable.Range(0, d.GhostCount).Count(i => d.GhostResult(i) == PartEdit.Done);
        Assert.Equal(4, done);
        Done(d.Drop(0, at));
        Assert.False(d.Holding);
        Assert.Equal(1 + done, d.Count);
        Assert.Equal(0, d.GhostCount);
        Assert.Equal(2, d.Skipped);

        // Two stack nodes 2 mm apart with an offset box that does not collide across copies.
        var data2 = JsonNode.Parse(Fixture)!;
        var nodes2 = Parts(data2)[0]!["nodes"]!.AsArray();
        nodes2.Clear();
        nodes2.Add(Socket("sPos", 0, 1, 1000));
        nodes2.Add(Socket("sNeg", 0, -1, 1000));
        var tube2 = Parts(data2)[4]!;
        tube2["boxes"]![0]!["min"]!["x"] = 50;
        tube2["boxes"]![0]!["max"]!["x"] = 150;
        tube2["boxes"]![0]!["min"]!["y"] = 50;
        tube2["boxes"]![0]!["max"]!["y"] = 150;
        var d2 = Draft(PartCatalog.Load(data2.ToJsonString()));
        Done(d2.Hold("tube", "S", 1));
        Done(d2.SetSymmetry(new(Radial: 8)));
        PartAttachment pos = new("sPos", "nose");
        Done(d2.Check(0, pos).Result);
        int done2 = Enumerable.Range(0, d2.GhostCount).Count(i => d2.GhostResult(i) == PartEdit.Done);
        int taken2 = Enumerable.Range(0, d2.GhostCount).Count(i => d2.GhostResult(i) == PartEdit.Taken);
        Assert.Equal(2, done2);
        Assert.True(taken2 > 0);
        int expectedSkipped = d2.GhostCount - done2;
        Done(d2.Drop(0, pos));
        Assert.False(d2.Holding);
        Assert.Equal(1 + done2, d2.Count);
        Assert.Equal(expectedSkipped, d2.Skipped);
    }

    /// <summary>When two nodes are 1 mm apart, the nearer node wins rather than the first listed.</summary>
    [Fact]
    public void NearestNodeWins()
    {
        var data = JsonNode.Parse(Fixture)!;
        var nodes = Parts(data)[0]!["nodes"]!.AsArray();
        nodes.Add(Socket("decoy", 1, 5000, 1000));
        for (int i = 0; i < 4; i++) nodes.Add(RingNode(i, 4, 5000));
        var tube = Parts(data)[4]!;
        foreach (string axis in new[] { "x", "y" }) (tube["boxes"]![0]!["min"]![axis], tube["boxes"]![0]!["max"]![axis]) = (-100, 100);
        var d = Draft(PartCatalog.Load(data.ToJsonString()));
        Done(d.Attach(0, First, "tube", "S", 1, new(Radial: 4)));
        Assert.Equal((5, 0), (d.Count, d.Skipped));
        Assert.Contains(d.Tree.Parts.ToArray(), p => p.Join.On == "n1");
        Assert.DoesNotContain(d.Tree.Parts.ToArray(), p => p.Join.On == "decoy");

        // Occupying n1 makes that copy Taken on n1 instead of jumping onto the decoy 1 mm away.
        Done(d.Delete(1));
        Done(d.Attach(0, new("n1", "nose"), "tube", "S", 1));
        Done(d.Hold("tube", "S", 1));
        Done(d.SetSymmetry(new(Radial: 4)));
        Done(d.Check(0, First).Result);
        Assert.Equal(PartEdit.Taken, d.GhostResult(1));
        Done(d.Drop(0, First));
        Assert.DoesNotContain(d.Tree.Parts.ToArray(), p => p.Join.On == "decoy");
    }

    private static JsonObject OffsetRingNode(int i, int count, int radius, int offsetDeg)
    {
        var a = offsetDeg * (Math.PI / 180) + i * Math.Tau / count;
        return new()
        {
            ["id"] = $"n{i}",
            ["kind"] = "stack",
            ["size"] = "S",
            ["at"] = new JsonObject
            {
                ["x"] = Whole(radius * Math.Cos(a)),
                ["y"] = Whole(radius * Math.Sin(a)),
                ["z"] = 1000
            }
        };
    }

    /// <summary>A mirrored part nudged one millimetre while its twin is blocked leaves the twin: it can never take it off later.</summary>
    [Fact]
    public void ABlockedMillimetreEndsTheLink()
    {
        Assert.True(PartRules.TryCreate(Industrial, [new("cockpit", "S")], out var tree, out _));
        var d = new PartDraft(tree!);
        Done(d.Attach(0, new("tail", "nose"), "fuselage", "S", 2));
        Done(d.Attach(1, new("starboardAft", "base", U: 200, V: -500), "thruster", "S"));
        Done(d.Attach(1, new("portFore", "base"), "thruster", "S", symmetry: PartSymmetry.Mirror()));
        Assert.Equal(0, d.Skipped);
        int lead = On(d, "portFore");
        Done(d.BeginAdjust(lead));
        Done(d.Adjust(u: 1));
        Assert.Equal(1, d.Skipped);
        Done(d.EndAdjust());

        lead = On(d, "portFore");
        Assert.Equal(1, d.Symmetry(lead).Count);
        var own = d.Tree.Parts[lead].Join;
        int count = d.Count;
        Done(d.Grab(lead));
        Assert.Equal(PartEdit.Unchanged, d.Drop(1, own));
        Assert.Equal((count, 0), (d.Count, d.LooseCount));
    }

    // Ties round the same way on every side, so nodes a quarter turn apart stay exact images of each other.
    private static int Whole(double v) => (int)Math.Round(Math.Round(v, 6), MidpointRounding.AwayFromZero);

    /// <summary>Every member of a whole-millimetre ring attaches, rotates, and grabs back unchanged at any offset angle.</summary>
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(8)]
    public void RoundedRingWorksFromEveryMember(int count)
    {
        foreach (int offsetDeg in new[] { 0, 15, 22, 30 })
            foreach (int radius in new[] { 3001, 5001, 5003 })
            {
                var data = JsonNode.Parse(Fixture)!;
                var nodes = Parts(data)[0]!["nodes"]!.AsArray();
                for (int i = 0; i < count; i++) nodes.Add(OffsetRingNode(i, count, radius, offsetDeg));
                var tube = Parts(data)[4]!;
                foreach (string axis in new[] { "x", "y" }) (tube["boxes"]![0]!["min"]![axis], tube["boxes"]![0]!["max"]![axis]) = (-100, 100);
                var d = Draft(PartCatalog.Load(data.ToJsonString()));
                PlaceRing(d, count);
                Assert.Equal(1 + 2 * count, d.Count);
                Assert.Equal(count, d.Symmetry(On(d, "n0")).Radial);
                for (int k = 0; k < count; k++)
                {
                    int arm = On(d, $"n{k}");
                    int child = arm + 1;
                    Done(d.Rotate(arm, new(Z: 30)));
                    Assert.Equal(0, d.Skipped);
                    Assert.Equal(count, d.Symmetry(arm).Radial);
                    Assert.True(d.Undo());

                    Done(d.Rotate(child, new(Z: 30)));
                    Assert.Equal(0, d.Skipped);
                    Assert.Equal(count, d.Symmetry(child).Radial);
                    Assert.True(d.Undo());

                    var orig = d.Tree.Parts[arm].Join;
                    Done(d.Grab(arm));
                    Assert.Equal(PartEdit.Unchanged, d.Drop(0, orig));
                    Assert.Equal((0, 0), (d.Skipped, d.LooseCount));
                }
            }
    }

    /// <summary>Repeated rotations and slides from each member in turn do not let a radial ring creep.</summary>
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(8)]
    public void RepeatedEditsDoNotCreep(int count)
    {
        const double tolerance = 0.00174;
        // Single surface pad: rotate and slide from each member in turn across many rounds.
        var data = JsonNode.Parse(Fixture)!;
        var pad = Socket("bigpad", 0, 0, 1000);
        pad["kind"] = "surface";
        pad["halfU"] = 2000;
        pad["halfV"] = 2000;
        Parts(data)[0]!["nodes"]!.AsArray().Add(pad);
        var tube = Parts(data)[4]!;
        tube["nodes"]![0]!["onSurface"] = true;
        foreach (string axis in new[] { "x", "y" }) (tube["boxes"]![0]!["min"]![axis], tube["boxes"]![0]!["max"]![axis]) = (-100, 100);
        var d = Draft(PartCatalog.Load(data.ToJsonString()));
        const int startU = 361, startV = 0;
        Done(d.Attach(0, new("bigpad", "nose", U: startU, V: startV), "tube", "S", 1, new(Radial: count)));
        Assert.Equal((1 + count, 0), (d.Count, d.Skipped));
        double idealRadius = double.Hypot(startU, startV) / 1000d;
        double idealAngle = Math.Atan2(startV, startU);
        int[] memberIds = Enumerable.Range(1, count).Select(i => d.Links[i].Id).ToArray();
        int IndexOf(PartDraft draft, int id) => Enumerable.Range(0, draft.Count).First(i => draft.Links[i].Id == id);
        int[] origUs = memberIds.Select(id => d.Tree.Parts[IndexOf(d, id)].Join.U).ToArray();
        int[] origVs = memberIds.Select(id => d.Tree.Parts[IndexOf(d, id)].Join.V).ToArray();

        for (int round = 0; round < 10; round++)
            for (int k = 0; k < count; k++)
            {
                int idx = IndexOf(d, memberIds[k]);
                int twist = (d.Tree.Parts[idx].Join.Angles.Z + 15) % 360;
                Done(d.Rotate(idx, new(Z: twist)));
                Assert.Equal(0, d.Skipped);
                Assert.Equal(count, d.Symmetry(IndexOf(d, memberIds[k])).Radial);
            }
        // Pure rotations must never shift U/V at all.
        for (int k = 0; k < count; k++)
        {
            var p = d.Tree.Parts[IndexOf(d, memberIds[k])];
            Assert.Equal((origUs[k], origVs[k]), (p.Join.U, p.Join.V));
        }

        // Now alternate sliding out and back from each member in turn.
        for (int round = 0; round < 10; round++)
            for (int k = 0; k < count; k++)
            {
                int idx = IndexOf(d, memberIds[k]);
                int ord = d.Links[idx].Ordinal;
                double a = idealAngle + ord * Math.Tau / count;
                int outU = (int)Math.Round(700 * Math.Cos(a)), outV = (int)Math.Round(700 * Math.Sin(a));
                Done(d.BeginAdjust(idx));
                Done(d.Adjust(u: outU, v: outV));
                Done(d.EndAdjust());
                Assert.Equal(0, d.Skipped);

                int next = IndexOf(d, memberIds[(k + 1) % count]);
                int nextOrd = d.Links[next].Ordinal;
                double a2 = idealAngle + nextOrd * Math.Tau / count;
                int backU = (int)Math.Round(idealRadius * 1000 * Math.Cos(a2));
                int backV = (int)Math.Round(idealRadius * 1000 * Math.Sin(a2));
                Done(d.BeginAdjust(next));
                var adj = d.Adjust(u: backU, v: backV);
                Assert.True(adj is PartEdit.Done or PartEdit.Unchanged);
                Done(d.EndAdjust());
                Assert.Equal(0, d.Skipped);
            }
        for (int k = 0; k < count; k++)
        {
            int idx = IndexOf(d, memberIds[k]);
            Assert.Equal(count, d.Symmetry(idx).Radial);
            var origin = d.Tree.Poses[idx].Origin;
            double r = double.Hypot(origin.X, origin.Y);
            Assert.True(Math.Abs(r - idealRadius) <= tolerance, $"R{count} member {k} radius drifted to {r:F6} vs {idealRadius:F6}");
            double expectedAngle = idealAngle + d.Links[idx].Ordinal * Math.Tau / count;
            double diff = Math.Atan2(origin.Y, origin.X) - expectedAngle;
            diff = (diff + Math.PI) % Math.Tau;
            if (diff < 0) diff += Math.Tau;
            diff -= Math.PI;
            Assert.True(Math.Abs(diff) * idealRadius <= tolerance, $"R{count} member {k} angle drifted by {Math.Abs(diff) * idealRadius:F6} m");
        }

        // Separate surface pads on rounded arms (r=5001, 15 deg offset): axial and tangential slides must not creep.
        var armData = JsonNode.Parse(Fixture)!;
        var armNodes = Parts(armData)[0]!["nodes"]!.AsArray();
        for (int i = 0; i < count; i++) armNodes.Add(OffsetRingNode(i, count, 5001, 15));
        var armTube = Parts(armData)[4]!;
        armTube["nodes"]![0]!["onSurface"] = true;
        var sidePad = Socket("side", 200, 0, 500);
        sidePad["kind"] = "surface";
        sidePad["halfU"] = 400;
        sidePad["halfV"] = 400;
        sidePad["angles"] = new JsonObject { ["y"] = 90 };
        armTube["nodes"]!.AsArray().Add(sidePad);
        foreach (string axis in new[] { "x", "y" }) (armTube["boxes"]![0]!["min"]![axis], armTube["boxes"]![0]!["max"]![axis]) = (-200, 200);
        var d2 = Draft(PartCatalog.Load(armData.ToJsonString()));
        Done(d2.Attach(0, First, "tube", "S", 1));
        int arm0 = d2.Placed;
        Done(d2.Attach(arm0, new("side", "nose"), "tube", "S", 1));
        Done(d2.Grab(arm0));
        Done(d2.SetSymmetry(new(Radial: count)));
        Done(d2.Drop(0, First));
        Assert.Equal((1 + 2 * count, 0), (d2.Count, d2.Skipped));
        int[] padIds = Enumerable.Range(1, d2.Count - 1).Where(i => d2.Tree.Parts[i].Join.On == "side").Select(i => d2.Links[i].Id).ToArray();
        Assert.Equal(count, padIds.Length);
        for (int round = 0; round < 10; round++)
            for (int k = 0; k < count; k++)
            {
                int idx = IndexOf(d2, padIds[k]);
                Done(d2.Rotate(idx, new(Z: (d2.Tree.Parts[idx].Join.Angles.Z + 15) % 360)));
                Assert.Equal(0, d2.Skipped);
                Done(d2.BeginAdjust(IndexOf(d2, padIds[k])));
                Done(d2.Adjust(u: 100, v: 150));
                Done(d2.EndAdjust());
                Assert.Equal(0, d2.Skipped);
                Done(d2.BeginAdjust(IndexOf(d2, padIds[(k + 1) % count])));
                Done(d2.Adjust(u: 0, v: 0));
                Done(d2.EndAdjust());
                Assert.Equal(0, d2.Skipped);
            }
        for (int k = 0; k < count; k++)
        {
            int idx = IndexOf(d2, padIds[k]);
            Assert.Equal(count, d2.Symmetry(idx).Radial);
            Assert.Equal((0, 0), (d2.Tree.Parts[idx].Join.U, d2.Tree.Parts[idx].Join.V));
        }
    }

    /// <summary>Blocking one peer in Rotate or Adjust unlinks only that peer; remaining peers stay linked.</summary>
    [Fact]
    public void BlockedPeerKeepsRemainingLinks()
    {
        var data = Arms(4);
        var tube = Parts(data)[4]!;
        tube["boxes"]![0]!["min"]!["x"] = -100;
        tube["boxes"]![0]!["max"]!["x"] = 600;
        var cell = Parts(data)[8]!;
        foreach (string ax in new[] { "x", "y" }) (cell["boxes"]![0]!["min"]![ax], cell["boxes"]![0]!["max"]![ax]) = (-100, 100);
        Parts(data)[0]!["nodes"]!.AsArray().Add(Socket("blocker", -400, -5000, 1000));
        var d = Draft(PartCatalog.Load(data.ToJsonString()));
        Done(d.Attach(0, new("blocker", "nose"), "cell", "S"));
        Done(d.Attach(0, First, "tube", "S", 1, new(Radial: 4)));
        Assert.Equal(0, d.Skipped);
        int group = d.Links[On(d, "n0")].Group;

        Done(d.Rotate(On(d, "n0"), new(Z: 90)));
        Assert.Equal(1, d.Skipped);
        Assert.Equal(group, d.Links[On(d, "n0")].Group);
        Assert.Equal(group, d.Links[On(d, "n1")].Group);
        Assert.Equal(group, d.Links[On(d, "n2")].Group);
        Assert.Equal(0, d.Links[On(d, "n3")].Group);

        Assert.True(d.Undo());
        Done(d.BeginAdjust(On(d, "n0")));
        Done(d.Adjust(angles: new(Z: 90)));
        Assert.Equal(1, d.Skipped);
        Assert.Equal(group, d.Links[On(d, "n0")].Group);
        Assert.Equal(group, d.Links[On(d, "n1")].Group);
        Assert.Equal(group, d.Links[On(d, "n2")].Group);
        Assert.Equal(0, d.Links[On(d, "n3")].Group);
        Done(d.EndAdjust());
        Assert.Equal(group, d.Links[On(d, "n0")].Group);
        Assert.Equal(group, d.Links[On(d, "n1")].Group);
        Assert.Equal(group, d.Links[On(d, "n2")].Group);
        Assert.Equal(0, d.Links[On(d, "n3")].Group);

        // Blocking two peers leaves both the moved pair and the blocked pair linked as separate groups.
        Assert.True(d.Undo());
        var data2 = Arms(4);
        var tube2 = Parts(data2)[4]!;
        tube2["boxes"]![0]!["min"]!["x"] = -100;
        tube2["boxes"]![0]!["max"]!["x"] = 600;
        var cell2 = Parts(data2)[8]!;
        foreach (string ax in new[] { "x", "y" }) (cell2["boxes"]![0]!["min"]![ax], cell2["boxes"]![0]!["max"]![ax]) = (-100, 100);
        Parts(data2)[0]!["nodes"]!.AsArray().Add(Socket("b2", -5000, 400, 1000));
        Parts(data2)[0]!["nodes"]!.AsArray().Add(Socket("b3", -400, -5000, 1000));
        var d2 = Draft(PartCatalog.Load(data2.ToJsonString()));
        Done(d2.Attach(0, new("b2", "nose"), "cell", "S"));
        Done(d2.Attach(0, new("b3", "nose"), "cell", "S"));
        Done(d2.Attach(0, First, "tube", "S", 1, new(Radial: 4)));
        Done(d2.Rotate(On(d2, "n0"), new(Z: 90)));
        Assert.Equal(2, d2.Skipped);
        int movedGroup = d2.Links[On(d2, "n0")].Group;
        int stayedGroup = d2.Links[On(d2, "n2")].Group;
        Assert.True(movedGroup != 0 && movedGroup == d2.Links[On(d2, "n1")].Group);
        Assert.True(stayedGroup != 0 && stayedGroup == d2.Links[On(d2, "n3")].Group);
        Assert.NotEqual(movedGroup, stayedGroup);
    }

    /// <summary>Moving half of a cross-branch ring keeps both the moved pair and the untouched pair linked.</summary>
    [Fact]
    public void SplitCrossBranchKeepsBothGroups()
    {
        var d = Draft(PartCatalog.Load(Arms(4).ToJsonString()));
        PlaceRing(d, 4);
        Done(d.Grab(2));
        Done(d.Park());
        Done(d.Delete(1));

        Done(d.Attach(0, Tail, "tube", "S", 1));
        Done(d.Attach(0, First, "tube", "S", 1, new(Radial: 2)));
        Done(d.Attach(0, new("n1", "nose"), "tube", "S", 1, new(Radial: 2)));
        Done(d.TakeLoose(0));
        Done(d.Drop(On(d, "n0"), Tail));
        Assert.Equal(0, d.Skipped);
        int childGroup = d.Links[On(d, "n0") + 1].Group;

        // Dropping back onto the same nodes must stay Unchanged with all four linked.
        Done(d.Grab(On(d, "n0")));
        Assert.Equal(PartEdit.Unchanged, d.Drop(0, First));
        Assert.Equal(childGroup, d.Links[On(d, "n0") + 1].Group);
        Assert.Equal(childGroup, d.Links[On(d, "n1") + 1].Group);

        int hub = On(d, "tail");
        Done(d.Grab(On(d, "n0")));
        Done(d.Drop(hub, new("east", "nose")));
        Assert.Equal(0, d.Skipped);
        var c1 = d.Links[On(d, "n1") + 1];
        var c3 = d.Links[On(d, "n3") + 1];
        var c0 = d.Links[On(d, "east") + 1];
        var c2 = d.Links[On(d, "west") + 1];
        Assert.True(c1.Group != 0 && c1.Group == c3.Group);
        Assert.True(c0.Group != 0 && c0.Group == c2.Group);
        Assert.NotEqual(c1.Group, c0.Group);
        Assert.Equal(new PartSymmetry(Radial: 4), c1.Mode);
        Assert.Equal(new PartSymmetry(Radial: 4), c0.Mode);
    }

    /// <summary>Partial regrouping with an outside peer does not collide with the live part's group and ordinal.</summary>
    [Fact]
    public void PartialRegroupingKeepsChildGroup()
    {
        var d = Draft(PartCatalog.Load(Arms(4).ToJsonString()));
        PlaceRing(d, 4);
        Done(d.Grab(2));
        Done(d.Park());
        Done(d.Delete(1));

        Done(d.Attach(0, Tail, "tube", "S", 1));
        Done(d.Attach(0, new("n1", "nose"), "tube", "S", 1));
        Done(d.Attach(0, First, "tube", "S", 1, new(Radial: 4)));
        Done(d.TakeLoose(0));
        Done(d.Drop(On(d, "n0"), Tail));
        Assert.Equal(0, d.Skipped);

        int hub = On(d, "tail");
        Done(d.Grab(On(d, "n0")));
        Done(d.Drop(hub, new("east", "nose")));
        Assert.Equal(0, d.Skipped);
        int[] hubChildren = [On(d, "east") + 1, On(d, "north") + 1, On(d, "west") + 1, On(d, "south") + 1];
        int group = d.Links[hubChildren[0]].Group;
        Assert.NotEqual(0, group);
        Assert.All(hubChildren, c => Assert.Equal((group, new PartSymmetry(Radial: 4)), (d.Links[c].Group, d.Links[c].Mode)));
        Assert.Equal(4, hubChildren.Select(c => d.Links[c].Ordinal).Distinct().Count());
        Assert.Equal(0, d.Links[On(d, "n1") + 1].Group);

        // Two outside members on cab stay linked together when two grabbed peers regroup with clones on hub.
        var d2 = Draft(PartCatalog.Load(Arms(4).ToJsonString()));
        PlaceRing(d2, 4);
        Done(d2.Grab(2));
        Done(d2.Park());
        Done(d2.Delete(1));
        Done(d2.Attach(0, Tail, "tube", "S", 1));
        Done(d2.Attach(0, new("n1", "nose"), "tube", "S", 1, new(Radial: 2)));
        Done(d2.Attach(0, First, "tube", "S", 1, new(Radial: 4)));
        Done(d2.TakeLoose(0));
        Done(d2.Drop(On(d2, "n0"), Tail));
        Assert.Equal(0, d2.Skipped);
        int oldGroup = d2.Links[On(d2, "n1") + 1].Group;
        int hub2 = On(d2, "tail");
        Done(d2.Grab(On(d2, "n0")));
        Done(d2.Drop(hub2, new("east", "nose")));
        Assert.Equal(0, d2.Skipped);
        int[] hub2Children = [On(d2, "east") + 1, On(d2, "north") + 1, On(d2, "west") + 1, On(d2, "south") + 1];
        int hub2Group = d2.Links[hub2Children[0]].Group;
        Assert.NotEqual(0, hub2Group);
        Assert.All(hub2Children, c => Assert.Equal((hub2Group, new PartSymmetry(Radial: 4)), (d2.Links[c].Group, d2.Links[c].Mode)));
        Assert.Equal(4, hub2Children.Select(c => d2.Links[c].Ordinal).Distinct().Count());
        Assert.Equal(oldGroup, d2.Links[On(d2, "n1") + 1].Group);
        Assert.Equal(oldGroup, d2.Links[On(d2, "n3") + 1].Group);
        Assert.NotEqual(oldGroup, hub2Group);
    }
}
