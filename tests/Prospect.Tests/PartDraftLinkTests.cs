using System.Numerics;
using System.Text.Json.Nodes;
using Prospect.Engine.IO;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>Symmetry links, selection and events of the part draft, on the shipped parts where they can show the case.</summary>
public sealed class PartDraftLinkTests
{
    private static readonly string Shipped = File.ReadAllText(AppPaths.Content("parts", "industrial.json"));
    private static readonly string Fixture = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures/part-catalog.json"));
    private static readonly PartCatalog Industrial = PartCatalog.Load(Shipped);
    private static readonly PartAttachment Tail = new("tail", "nose");
    private static readonly PartAttachment Port = new("tailPort", "nose"), Starboard = new("tailStarboard", "nose");

    private static PartDraft Draft(string size, PartCatalog? catalog = null, string type = "cockpit")
    {
        Assert.True(PartRules.TryCreate(catalog ?? Industrial, [new(type, size)], out var tree, out var error), error);
        return new(tree!);
    }

    private static void Done(PartEdit result) => Assert.Equal(PartEdit.Done, result);
    private static byte[] Bytes(PartDraft d) => PartBytes.Encode(d.Tree, out _);
    private static int Find(PartDraft d, string on, int parent) =>
        d.Tree.Parts.ToArray().ToList().FindIndex(p => p.Parent == parent && p.Join.On == on);

    private static int Total(PartDraft d)
    {
        int total = d.Count;
        for (int i = 0; i < d.LooseCount; i++) total += d.LooseParts(i).Length;
        return total;
    }

    private static PartEdit Place(PartDraft d, int parent, PartAttachment join, PartSymmetry symmetry)
    {
        d.SetSymmetry(symmetry);
        return d.Drop(parent, join);
    }

    // Cockpit, truss, and the two S sockets at its tail.
    private static PartDraft Twin()
    {
        var d = Draft("M");
        Done(d.Attach(0, Tail, "truss", "M", 2));
        return d;
    }

    // Cockpit, fuselage, and four pads round it.
    private static PartDraft Pads()
    {
        var d = Draft("S");
        Done(d.Attach(0, Tail, "fuselage", "S", 4));
        return d;
    }

    /// <summary>A pair torn apart and stacked in one line is no pair, so nothing is taken up or deleted twice.</summary>
    [Fact]
    public void NoMemberInsideAnother()
    {
        var d = Twin();
        Done(d.Attach(1, Port, "truss", "S", 2, PartSymmetry.Mirror()));
        Done(d.Attach(2, Tail, "truss", "S", 2, PartSymmetry.Mirror()));
        Assert.Equal(6, d.Count);
        Done(d.Grab(2));
        Done(d.Park());
        Done(d.Attach(1, Starboard, "truss", "S", 2));
        Done(d.TakeLoose(0));
        Done(d.Drop(1, Port));
        Assert.Equal(1, d.Skipped);
        int b = Find(d, "tail", Find(d, "tailPort", 1));
        Done(d.TakeLoose(0));
        Done(d.Drop(b, Tail));
        Assert.Equal(7, Total(d));
        var before = Bytes(d);
        Done(d.Grab(b));
        Assert.Equal(4, d.Count);
        Assert.Equal(PartEdit.Unchanged, d.Drop(Find(d, "tailPort", 1), Tail));
        Assert.Equal(7, Total(d));
        Assert.Equal(before, Bytes(d));
        Done(d.Delete(b));
        Assert.Equal(4, d.Count);
    }

    /// <summary>A ring inside a branch that is placed twice becomes two rings.</summary>
    [Fact]
    public void RingsAreNotShared()
    {
        var d = Twin();
        Done(d.Attach(1, Port, "fuselage", "S", 4));
        Done(d.Attach(2, new("portFore", "base"), "thruster", "S", symmetry: new(Radial: 2)));
        Done(d.Grab(2));
        Done(Place(d, 1, Port with { Angles = new(Z: 90) }, new(Radial: 2)));
        Assert.Equal(8, d.Count);
        Done(d.Grab(3));
        Assert.Equal(6, d.Count);
        Done(d.Drop(2, new("portAft", "base")));
        Assert.Equal((8, 0, 0), (d.Count, d.LooseCount, d.Skipped));
        int far = Find(d, "tailStarboard", 1);
        Assert.True(Find(d, "portFore", far) > 0 && Find(d, "starboardFore", far) > 0);
        Done(d.Delete(3));
        Assert.Equal(6, d.Count);
    }

    /// <summary>A copy that would lie on its original is no copy, and the part stays free to be mirrored elsewhere.</summary>
    [Fact]
    public void CentreLine()
    {
        var d = Pads();
        Done(d.Attach(0, new("top", "base"), "thruster", "S", symmetry: PartSymmetry.Mirror()));
        Assert.Equal((3, 0), (d.Count, d.Skipped));
        int top = Find(d, "top", 0);
        Assert.Equal(default, d.Symmetry(top));
        Done(d.Grab(top));
        Done(Place(d, 1, new("portFore", "base"), PartSymmetry.Mirror()));
        Assert.Equal((4, 0), (d.Count, d.Skipped));
        d = Draft("S");
        Done(d.Attach(0, Tail, "fuselage", "S", 4, new(Radial: 4)));
        Assert.Equal((2, 0), (d.Count, d.Skipped));
        Assert.Equal(default, d.Symmetry(1));
    }

    /// <summary>A part can hang on the plane by a socket beside it. Its copy would be itself there as well.</summary>
    [Fact]
    public void CentredByAnOuterSocket()
    {
        var d = Twin();
        Done(d.Attach(1, new("tailStarboard", "tailPort"), "truss", "M", 2, PartSymmetry.Mirror()));
        Assert.Equal((3, 0), (d.Count, d.Skipped));
        Assert.Equal(0, d.Tree.Poses[2].Origin.X, 9);
        Assert.Equal(default, d.Symmetry(2));
    }

    /// <summary>Only one member fits on the plane. Its peer stays in the workspace.</summary>
    [Fact]
    public void PairOntoThePlane()
    {
        var d = Pads();
        Done(d.Attach(1, new("portFore", "base"), "thruster", "S", symmetry: PartSymmetry.Mirror()));
        Done(d.Grab(2));
        Done(d.Drop(0, new("top", "base")));
        Assert.Equal((3, 1, 1), (d.Count, d.LooseCount, d.Skipped));
        Assert.Equal(4, Total(d));
        Assert.Equal(default, d.Symmetry(Find(d, "top", 0)));
        Assert.True(d.Undo());
        Assert.Equal(4, d.Count);
    }

    /// <summary>A pair can be placed as one part, and a part whose copy was once in the way can be mirrored later.</summary>
    [Fact]
    public void SymmetryIsThePlayers()
    {
        var d = Pads();
        PartAttachment port = new("portFore", "base");
        Done(d.Attach(1, port, "thruster", "S", symmetry: PartSymmetry.Mirror()));
        Done(d.Grab(2));
        Done(Place(d, 1, new("portAft", "base"), default));
        Assert.Equal((3, 1, 1), (d.Count, d.LooseCount, d.Skipped));
        Assert.Equal(4, Total(d));
        Assert.Equal(default, d.Symmetry(2));

        d = Pads();
        Done(d.Attach(1, new("starboardFore", "base"), "reactor", "S"));
        Done(d.Attach(1, port, "thruster", "S", symmetry: PartSymmetry.Mirror()));
        Assert.Equal((4, 1), (d.Count, d.Skipped));
        Assert.Equal(default, d.Symmetry(Find(d, "portFore", 1)));
        Done(d.Delete(Find(d, "starboardFore", 1)));
        Done(d.Grab(2));
        Done(Place(d, 1, port, PartSymmetry.Mirror()));
        Assert.Equal((4, 0), (d.Count, d.Skipped));
    }

    /// <summary>The same ship edits the same way, whether its arms were mirrored whole or part by part.</summary>
    [Fact]
    public void BranchesLinkTheirChildren()
    {
        var step = Twin();
        Done(step.Attach(1, Port, "fuselage", "S", 4, PartSymmetry.Mirror()));
        Done(step.Attach(2, Tail, "engine", "S", symmetry: PartSymmetry.Mirror()));
        Done(step.Attach(2, new("portFore", "base"), "thruster", "S", symmetry: PartSymmetry.Mirror()));
        var whole = Twin();
        Done(whole.Attach(1, Port, "fuselage", "S", 4));
        Done(whole.Attach(2, Tail, "engine", "S"));
        Done(whole.Attach(2, new("portFore", "base"), "thruster", "S"));
        Done(whole.Grab(2));
        Done(Place(whole, 1, Port, PartSymmetry.Mirror()));
        Assert.Equal(8, step.Count);
        Assert.Equal(Bytes(step), Bytes(whole));
        for (int i = 2; i < 8; i++)
        {
            Assert.Equal(step.Symmetry(i), whole.Symmetry(i));
            foreach (var edit in new Func<PartDraft, PartEdit>[] { d => d.Delete(i), d => d.Resize(i, 6), d => d.Rotate(i, new(Z: 30)) })
            {
                Assert.Equal(edit(step), edit(whole));
                Assert.Equal(step.Skipped, whole.Skipped);
                Assert.Equal(Bytes(step), Bytes(whole));
                while (step.Count != 8 || step.UndoDepth > 4) Assert.True(step.Undo());
                while (whole.UndoDepth > 5) Assert.True(whole.Undo());
            }
        }
        Done(whole.Delete(Find(whole, "tail", 2)));
        Assert.Equal(6, whole.Count);
    }

    /// <summary>A group turns as one. Members passing through each other's old places do not stop it.</summary>
    [Fact]
    public void GroupsTurnTogether()
    {
        var data = JsonNode.Parse(Fixture)!;
        var parts = data["parts"]!.AsArray();
        JsonObject Node(string id, int x, int z, int y) => new()
        {
            ["id"] = id,
            ["kind"] = "stack",
            ["size"] = "S",
            ["angles"] = new JsonObject { ["y"] = y },
            ["at"] = new JsonObject { ["x"] = x, ["z"] = z }
        };
        var cab = parts[0]!["nodes"]!.AsArray();
        cab.Add(Node("left", 1500, 1000, 0));
        cab.Add(Node("right", -1500, 1000, 0));
        parts[4]!["nodes"]!.AsArray().Add(Node("side", 300, 500, 90));
        var box = parts[4]!["boxes"]![0]!;
        foreach (string axis in new[] { "x", "y" }) (box["min"]![axis], box["max"]![axis]) = (-300, 300);
        var catalog = PartCatalog.Load(data.ToJsonString());
        PartDraft At(int angle)
        {
            var d = Draft("S", catalog, "cab");
            Done(d.Attach(0, new("left", "nose"), "tube", "S", 1));
            Done(d.Attach(1, new("side", "nose"), "tube", "S", 2));
            Done(d.Grab(1));
            if (Place(d, 0, new("left", "nose", new(Z: angle)), new(Radial: 2)) == PartEdit.Done && d.Skipped == 0) return d;
            return null!;
        }
        var stands = Enumerable.Range(0, 24).Select(i => i * 15).Where(a => At(a) != null).ToArray();
        Assert.True(stands.Length is > 4 and < 24);
        int turned = 0;
        foreach (int from in stands)
            foreach (int to in stands.Where(a => a != from))
            {
                var d = At(from);
                Done(d.Rotate(1, new(Z: to)));
                Assert.Equal(0, d.Skipped);
                Assert.Equal(Bytes(At(to)), Bytes(d));
                turned++;
            }
        Assert.True(turned > 20);
    }

    /// <summary>Nothing changed, nothing is told, and what was selected stays selected.</summary>
    [Fact]
    public void SelectionStays()
    {
        var d = Pads();
        Done(d.Attach(1, Tail, "engine", "S"));
        int told = 0;
        d.TreeChanged += _ => told++;
        Assert.True(d.Select(1));
        Assert.Equal(PartEdit.Unchanged, d.Rotate(1, default));
        Assert.Equal(PartEdit.Unchanged, d.Resize(1, 4));
        Assert.Equal(PartEdit.Unchanged, d.Replace(1, "fuselage"));
        Assert.Equal(0, told);
        Assert.True(d.Selection[1]);
        Done(d.Grab(1));
        d.Cancel();
        Assert.True(d.Selection[1]);
        Done(d.Grab(1));
        Assert.Equal(PartEdit.Unchanged, d.Drop(0, Tail));
        Assert.True(d.Selection[1]);
        Done(d.Rotate(1, new(Z: 90)));
        Assert.True(d.Selection[1]);
        // The thruster on "top" comes after the fuselage on "tail", and the engine moves along with neither.
        Done(d.Attach(0, new("top", "base"), "thruster", "S"));
        Assert.Equal([false, true, false, false], d.Selection.ToArray());
        Assert.True(d.Select(3));
        Done(d.Delete(1));
        Assert.Equal([false, true], d.Selection.ToArray());
    }

    /// <summary>A listener reads the finished draft, on undo and redo too, and one that throws breaks nothing.</summary>
    [Fact]
    public void EventsComeLast()
    {
        var d = Draft("S");
        List<(int, int, int, bool)> seen = [];
        void Read(PartTree tree) => seen.Add((tree.Parts.Length, d.UndoDepth, d.RedoDepth, d.Dirty));
        d.TreeChanged += Read;
        Done(d.Attach(0, Tail, "fuselage", "S", 4));
        Assert.True(d.Undo());
        Assert.True(d.Redo());
        Assert.Equal([(2, 1, 0, true), (1, 0, 1, false), (2, 1, 0, true)], seen);
        d.TreeChanged -= Read;
        static void Fail(PartTree tree) => throw new InvalidOperationException();
        d.TreeChanged += Fail;
        Assert.Throws<InvalidOperationException>(() => d.Undo());
        Assert.Equal((1, 0, 1), (d.Count, d.UndoDepth, d.RedoDepth));
        Assert.Throws<InvalidOperationException>(() => d.Redo());
        Assert.Throws<InvalidOperationException>(() => d.Grab(1));
        Assert.Throws<InvalidOperationException>(d.Cancel);
        Assert.Equal((2, 1, 0, false), (d.Count, d.UndoDepth, d.RedoDepth, d.Holding));
        Assert.Throws<InvalidOperationException>(() => d.Delete(1));
        d.TreeChanged -= Fail;
        Assert.True(d.Undo());
        Assert.Equal(2, d.Count);
    }

    /// <summary>Every selected part is replaced, in the branches that lose their place too.</summary>
    [Fact]
    public void ReplaceReachesParkedBranches()
    {
        var data = JsonNode.Parse(Fixture)!;
        var parts = data["parts"]!.AsArray();
        var closed = parts[4]!.DeepClone();
        closed["id"] = "closed";
        closed["variant"] = "closed";
        closed["nodes"]!.AsArray().RemoveAt(1);
        parts.Add(closed);
        var d = Draft("S", PartCatalog.Load(data.ToJsonString()), "cab");
        for (int i = 0; i < 3; i++) Done(d.Attach(i, Tail, "tube", "S", 1));
        Assert.True(d.SelectType(1));
        Done(d.ReplaceSelected("closed"));
        Assert.Equal(4, Total(d));
        Assert.Equal("closed", d.Tree.Parts[1].Type);
        Assert.Equal(2, d.LooseCount);
        for (int i = 0; i < 2; i++) Assert.Equal("closed", Assert.Single(Types(d, i)));
        Assert.True(d.Undo());
        Assert.Equal((4, 0), (d.Count, d.LooseCount));
    }

    private static string[] Types(PartDraft d, int loose) => Array.ConvertAll(d.LooseParts(loose).ToArray(), p => p.Definition.Id);
}
