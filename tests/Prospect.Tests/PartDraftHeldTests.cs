using System.Numerics;
using System.Text.Json.Nodes;
using Prospect.Engine.IO;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>What the screen draws and offers while something is in the player's hand, on the shipped parts.</summary>
public sealed class PartDraftHeldTests
{
    private static readonly string Shipped = File.ReadAllText(AppPaths.Content("parts", "industrial.json"));
    private static readonly PartCatalog Industrial = PartCatalog.Load(Shipped);
    private static readonly PartAttachment Tail = new("tail", "nose");
    private static readonly PartAttachment PortFore = new("portFore", "base"), PortAft = new("portAft", "base");
    private static readonly Vector3 Space = new(40, 5, 6);

    private static PartDraft Draft(PartCatalog? catalog = null, string size = "S")
    {
        Assert.True(PartRules.TryCreate(catalog ?? Industrial, [new("cockpit", size)], out var tree, out var error), error);
        return new(tree!);
    }

    // Cockpit, fuselage of four metres, and a mirrored pair of thrusters on its fore pads.
    private static PartDraft Pair()
    {
        var d = Draft();
        Done(d.Attach(0, Tail, "fuselage", "S", 4));
        Done(d.Attach(1, PortFore, "thruster", "S", symmetry: PartSymmetry.Mirror()));
        return d;
    }

    private static void Done(PartEdit result) => Assert.Equal(PartEdit.Done, result);
    private static byte[] Bytes(PartDraft d) => PartBytes.Encode(d.Tree, out _);

    private static void Near(Double3 expected, Double3 actual) =>
        Assert.True((expected - actual).Length < 1e-6, $"{expected} is not {actual}");

    // Turns are right angles and the whole branch stands behind its root.
    private static void Posed(PartDraft d, int copy, Double3 pivot)
    {
        var poses = d.GhostPoses(copy);
        Assert.Equal(d.GhostParts(copy).Length, poses.Length);
        Near(pivot, poses[0].Origin);
        foreach (var p in poses)
        {
            Assert.Equal(1, p.X.Length, 6);
            Assert.Equal(1, p.Y.Length, 6);
            Assert.Equal(1, p.Z.Length, 6);
        }
    }

    /// <summary>A branch has every pose in space, at a joint that refuses it, and at one that cannot take it at all.</summary>
    [Fact]
    public void GhostsAreWhole()
    {
        var d = Draft(size: "M");
        Done(d.Attach(0, Tail, "truss", "M", 2));
        Done(d.Attach(1, new("tailPort", "nose"), "fuselage", "S", 2));
        Done(d.Attach(2, Tail, "truss", "S", 2));
        Done(d.Attach(3, Tail, "engine", "S"));
        Done(d.Copy(2));
        Done(d.Paste());
        Posed(d, 0, default);

        Assert.Equal(PartEdit.Miss, d.Snap(Space, Vector3.UnitX, 0.02f, Space).Result);
        Posed(d, 0, new(40, 5, 6));
        Near(new(40, 5, 8), d.GhostPoses()[1].Origin);
        Near(new(40, 5, 10), d.GhostPoses()[2].Origin);

        d.HeldAngles = new(Y: 90);
        d.Snap(Space, Vector3.UnitX, 0.02f, Space);
        Assert.Equal(1, Math.Abs(d.GhostPoses()[0].Z.X), 6);
        Assert.Equal(2, (d.GhostPoses()[1].Origin - d.GhostPoses()[0].Origin).Length, 6);
        d.HeldAngles = default;

        Assert.Equal(PartEdit.Holding, d.Hold("engine", "S"));
        Assert.Equal(PartEdit.Taken, d.Check(1, new("tailPort", "nose")).Result);
        Posed(d, 0, new(-1, 0, 2));
        Near(new(-1, 0, 4), d.GhostPoses()[1].Origin);
        Assert.Equal(PartEdit.WrongClass, d.Check(1, Tail).Result);
        Posed(d, 0, new(0, 0, 2));
        Near(new(0, 0, 6), d.GhostPoses()[2].Origin);
        Assert.Equal(PartEdit.BadRotation, d.Check(1, new("tailStarboard", "nose", new(X: 15))).Result);
        Assert.NotEqual(default, d.GhostPoses()[2]);
    }

    /// <summary>A branch that runs into the hull shows all of itself there, also past the part that hits.</summary>
    [Fact]
    public void RefusedBranchIsWhole()
    {
        var d = Draft(size: "M");
        Done(d.Attach(0, Tail, "truss", "M", 2));
        Done(d.Attach(1, new("tailPort", "nose"), "fuselage", "S", 2));
        Done(d.Attach(2, Tail, "truss", "S", 2));
        Done(d.Attach(3, Tail, "engine", "S"));
        Done(d.Copy(2));
        // It stands out of the port branch into the place of the starboard one.
        Done(d.Attach(2, new("starboardFore", "base"), "reactor", "S"));
        Done(d.Paste());
        var snap = d.Snap(new(1, 0, 30), -Vector3.UnitZ, 0.02f, default);
        Assert.Equal((PartEdit.Collides, "tailStarboard"), (snap.Result, snap.Join.On));
        Posed(d, 0, new(1, 0, 2));
        Near(new(1, 0, 4), d.GhostPoses()[1].Origin);
        Near(new(1, 0, 6), d.GhostPoses()[2].Origin);
        Assert.Equal(PartEdit.Collides, d.GhostResult());
    }

    /// <summary>The copies are seen before the drop, with a result each, and stand where the drop puts them.</summary>
    [Fact]
    public void CopiesAreSeenFirst()
    {
        var d = Draft();
        Done(d.Attach(0, Tail, "fuselage", "S", 4));
        Done(d.Attach(1, new("starboardAft", "base"), "reactor", "S"));
        Done(d.Hold("thruster", "S"));
        Done(d.SetSymmetry(PartSymmetry.Mirror()));
        d.Snap(Space, Vector3.UnitX, 0.02f, Space);
        Assert.Equal(2, d.GhostCount);
        Posed(d, 0, new(40, 5, 6));
        Posed(d, 1, new(-40, 5, 6));

        Assert.Equal(PartEdit.Done, d.Check(1, PortAft).Result);
        Assert.Equal((PartEdit.Done, PartEdit.Taken), (d.GhostResult(0), d.GhostResult(1)));
        Posed(d, 1, new(1, 0, 3.4));

        var snap = d.Snap(new(-9, 0.1f, 0.5f), Vector3.UnitX, 0.02f, default);
        Done(snap.Result);
        Done(d.GhostResult(1));
        PartPose[] shown = [d.GhostPoses(0)[0], d.GhostPoses(1)[0]];
        Done(d.Drop(snap.Parent, snap.Join));
        Assert.Equal(5, d.Count);
        Assert.Equal(d.Placed, d.Tree.Poses.ToArray().ToList().IndexOf(shown[0]));
        Assert.Contains(shown[1], d.Tree.Poses.ToArray());

        var before = Bytes(d);
        Done(d.Grab(d.Placed));
        Assert.Equal((2, 3), (d.GhostCount, d.Count));
        Assert.Equal((shown[0], shown[1]), (d.GhostPoses(0)[0], d.GhostPoses(1)[0]));
        d.Snap(new(-9, 0, 3.4f), Vector3.UnitX, 0.02f, default);
        Posed(d, 1, new(1, 0, 3.4));
        d.Cancel();
        Assert.Equal(before, Bytes(d));
        Assert.Equal(0, d.GhostCount);
    }

    /// <summary>A handed model has a ghost for its copy as well, which says why there will be none.</summary>
    [Fact]
    public void HandedCopiesSayWhy()
    {
        var data = JsonNode.Parse(Shipped)!;
        foreach (var p in data["parts"]!.AsArray())
            if (p!["id"]!.GetValue<string>() == "thruster") p["handed"] = true;
        var d = Draft(PartCatalog.Load(data.ToJsonString()));
        Done(d.Attach(0, Tail, "fuselage", "S", 4));
        Done(d.Hold("thruster", "S"));
        Done(d.SetSymmetry(PartSymmetry.Mirror()));
        Done(d.Check(1, PortFore).Result);
        Assert.Equal(PartEdit.BadSymmetry, d.GhostResult(1));
        Posed(d, 1, new(1, 0, 0.6));
        Done(d.Drop(1, PortFore));
        Assert.Equal((3, 1), (d.Count, d.Skipped));
    }

    /// <summary>A grabbed pair keeps its own mode until the player asks for another, and gets its peer back on return.</summary>
    [Fact]
    public void HeldSymmetry()
    {
        var d = Pair();
        Done(d.Grab(3));
        Assert.Equal(PartSymmetry.Mirror(), d.HeldSymmetry);
        Assert.Equal(PartEdit.BadSymmetry, d.SetSymmetry(new(Radial: 5)));
        Assert.Equal(PartSymmetry.Mirror(), d.HeldSymmetry);
        Done(d.SetSymmetry(default));
        Assert.Equal(1, d.GhostCount);
        Done(d.SetSymmetry(new(Radial: 2)));
        Assert.Equal(2, d.GhostCount);
        Done(d.SetSymmetry(PartSymmetry.Mirror()));
        Assert.Equal(PartEdit.Unchanged, d.Drop(1, new("starboardFore", "base")));
        Assert.Equal(2, d.UndoDepth);
        Done(d.Hold("thruster", "S"));
        Assert.Equal(default, d.HeldSymmetry);
    }

    /// <summary>The player picks the end to attach by, and walks through those that can meet the joint.</summary>
    [Fact]
    public void Faces()
    {
        var d = Draft();
        Done(d.Hold("fuselage", "S", 4));
        PartSnap Aim() => d.Snap(new(0, 0, 9), -Vector3.UnitZ, 0.03f, default);
        Assert.Equal("nose", Aim().Join.Using);
        Assert.Equal("tail", d.CycleFace());
        Assert.Equal("tail", Aim().Join.Using);
        Assert.Equal("nose", d.CycleFace());
        Assert.Equal(PartEdit.UnknownNode, d.SetFace("portFore"));
        Done(d.SetFace("tail"));
        Done(d.Drop(0, Aim().Join));
        Assert.Equal("tail", d.Tree.Parts[1].Join.Using);
        Done(d.Grab(1));
        Assert.Equal("tail", d.HeldFace);
        d.Cancel();

        // A face that holds a child is not free to attach by.
        Done(d.Attach(1, new("nose", "nose"), "engine", "S"));
        Done(d.Grab(1));
        Assert.Equal("tail", d.CycleFace());
        Assert.Equal(PartEdit.UnknownNode, d.SetFace("nose"));
    }

    /// <summary>A parked pair can be drawn, clicked, taken up and thrown away, each as one undo step.</summary>
    [Fact]
    public void Loose()
    {
        var d = Pair();
        Done(d.Grab(2));
        d.Snap(Space, Vector3.UnitX, 0.02f, new(-6, 1, 2));
        Done(d.Park());
        Assert.Equal((2, 1, 2, 3), (d.Count, d.LooseCount, d.LooseMembers(0), d.UndoDepth));
        Near(new(-6, 1, 2), d.LoosePoses(0, 0)[0].Origin);
        Near(new(6, 1, 2), d.LoosePoses(0, 1)[0].Origin);
        Assert.Equal("thruster", d.LooseParts(0, 1)[0].Definition.Id);

        // The pads face aside, so a thruster lies along X. Both members are the same assembly.
        Vector3 above = new(6.2f, 9, 2);
        Assert.False(d.Pick(above, -Vector3.UnitY, out _));
        Assert.True(d.PickLoose(above, -Vector3.UnitY, out var hit));
        Assert.Equal(0, hit.Part);
        Assert.Equal(7.7f, hit.Distance, 3);
        Assert.True(d.PickLoose(above with { X = -6.2f }, -Vector3.UnitY, out _));
        Assert.False(d.PickLoose(above with { X = 0 }, -Vector3.UnitY, out _));

        Done(d.TakeLoose(0));
        Assert.Equal((0, 2, PartSymmetry.Mirror()), (d.LooseCount, d.GhostCount, d.HeldSymmetry));
        Near(new(6, 1, 2), d.GhostPoses(1)[0].Origin);
        d.Cancel();
        Assert.Equal(1, d.LooseCount);
        Done(d.TakeLoose(0));
        Done(d.Drop(1, PortFore));
        Assert.Equal(4, d.Count);
        Assert.Equal(PartSymmetry.Mirror(), d.Symmetry(2));
        Assert.True(d.Undo());

        Done(d.DeleteLoose(0));
        Assert.Equal((0, 4), (d.LooseCount, d.UndoDepth));
        Assert.Equal(PartEdit.UnknownPart, d.DeleteLoose(0));
        Assert.True(d.Undo());
        Done(d.TakeLoose(0));
        Done(d.Discard());
        Assert.Equal((0, 4, false), (d.LooseCount, d.UndoDepth, d.Holding));
        Assert.True(d.Undo());
        Assert.True(d.Undo());
        Done(d.Grab(2));
        Done(d.Discard());
        Assert.Equal((2, 0, 3), (d.Count, d.LooseCount, d.UndoDepth));
        Assert.True(d.Undo());
        Assert.Equal(4, d.Count);
        Done(d.Hold("engine", "S"));
        Assert.Equal(PartEdit.Unchanged, d.Discard());
        Assert.Equal(PartEdit.Empty, d.Discard());
        Assert.Equal(1, d.RedoDepth);
    }

    /// <summary>A drag on a handle shows every step, moves the peers along, and ends as one undo step or as nothing.</summary>
    [Fact]
    public void Gestures()
    {
        var d = Pair();
        var before = Bytes(d);
        var tree = d.Tree;
        Done(d.BeginAdjust(2));
        Assert.Equal(PartEdit.Holding, d.Delete(1));
        Assert.Equal(PartEdit.Holding, d.Grab(1));
        Assert.False(d.Undo());
        for (int i = 1; i <= 130; i++)
        {
            Done(d.Adjust(angles: new(Z: i)));
            Assert.Equal(i, d.Tree.Parts[d.Adjusting].Join.Angles.Z);
        }
        Assert.Equal(230, d.Tree.Parts[3].Join.Angles.Z);
        Assert.Equal(2, d.UndoDepth);
        d.Cancel();
        Assert.Same(tree, d.Tree);
        Assert.Equal((2, 0, -1), (d.UndoDepth, d.RedoDepth, d.Adjusting));

        // Along the pad, from the start each time. Past the edge it stays at the last place that fitted.
        Done(d.BeginAdjust(2));
        Done(d.Adjust(u: 100));
        Done(d.Adjust(v: 200));
        Assert.Equal((0, 200), (d.Tree.Parts[2].Join.U, d.Tree.Parts[2].Join.V));
        Assert.Equal((0, 200), (d.Tree.Parts[3].Join.U, d.Tree.Parts[3].Join.V));
        Done(d.Adjust(u: 150));
        Assert.Equal((150, -150), (d.Tree.Parts[2].Join.U, d.Tree.Parts[3].Join.U));
        Assert.Equal(PartEdit.Outside, d.Adjust(u: 401));
        Assert.Equal(150, d.Tree.Parts[2].Join.U);
        Done(d.EndAdjust());
        Assert.Equal((3, 0), (d.UndoDepth, d.Skipped));
        Assert.True(d.Undo());
        Assert.Equal(before, Bytes(d));

        Assert.True(d.Select(1));
        Done(d.BeginAdjust(1));
        for (int i = 5; i < 12; i++) Done(d.Adjust(steps: i));
        Assert.Equal(PartEdit.BadLength, d.Adjust(steps: 13));
        Assert.Equal(11, d.Tree.Parts[1].Steps);
        Assert.Equal(PartEdit.Unchanged, d.Adjust(steps: 4));
        Assert.Equal(4, d.Tree.Parts[1].Steps);
        Assert.Equal(PartEdit.Unchanged, d.EndAdjust());
        Assert.Equal((2, 1, true), (d.UndoDepth, d.RedoDepth, d.Selection[1]));
        Assert.Equal(PartEdit.Empty, d.Adjust(steps: 5));
        Assert.Equal(PartEdit.Root, d.BeginAdjust(0) == PartEdit.Done ? d.Adjust(angles: new(Z: 5)) : PartEdit.Done);
    }

    /// <summary>A pointer move takes no memory, whatever it finds: space, a bay, a refusal or copies that do not fit.</summary>
    [Fact]
    public void PointerTakesNoMemory()
    {
        var d = Draft(size: "M");
        Done(d.Attach(0, Tail, "serviceBay", "M"));
        Done(d.Attach(1, Tail, "truss", "M", 2));
        Done(d.Attach(2, new("tailPort", "nose"), "fuselage", "S", 4));
        Done(d.Attach(3, PortFore, "reactor", "S"));
        (Vector3 From, Vector3 To)[] rays =
        [
            (Space, Space + Vector3.UnitX), (new(0.6f, 9, 2), new(0.6f, 2, 2)), (new(-9, 0.4f, 6.6f), new(-2, 0.4f, 6.6f)),
            (new(1, 0, 30), new(1, 0, 6)), (new(9, 0.3f, 2), new(2, 0.3f, 2)), (new(0, 0, -30), default)
        ];
        HashSet<PartEdit> seen = [];
        foreach (string type in new[] { "reactor", "fuselage", "thruster" })
            foreach (var mode in new[] { default, PartSymmetry.Mirror(), new PartSymmetry(Radial: 8) })
            {
                Done(d.Hold(type, "S", type == "fuselage" ? 3 : 0));
                d.SetSymmetry(mode);
                d.HeldAngles = new(15, 0, 30);
                foreach (var (from, to) in rays)
                {
                    for (int i = 0; i < 2; i++) seen.Add(d.Snap(from, to - from, 0.05f, to).Result);
                    var probe = new AllocationProbe();
                    while (probe.Measuring()) d.Snap(from, to - from, 0.05f, to);
                    Assert.Equal(0, probe.Bytes);
                    for (int i = 0; i < d.GhostCount; i++) seen.Add(d.GhostResult(i));
                }
                d.Cancel();
            }
        Assert.Superset(new HashSet<PartEdit> { PartEdit.Done, PartEdit.Miss, PartEdit.Collides }, seen);
    }

    /// <summary>A peer whose new place is taken to the millimetre stays behind, as one that would run into something does.</summary>
    [Fact]
    public void PeerStaysBehind()
    {
        var d = Draft();
        Done(d.Attach(0, Tail, "fuselage", "S", 4));
        Done(d.Attach(1, PortFore with { U = -400 }, "thruster", "S", symmetry: PartSymmetry.Mirror()));
        Assert.Equal(400, d.Tree.Parts[3].Join.U);
        Done(d.Attach(1, new("starboardFore", "base", U: -400), "thruster", "S"));
        Assert.Equal(5, d.Count);
        Done(d.BeginAdjust(2));
        Done(d.Adjust(u: 400));
        Assert.Equal((400, 1), (d.Tree.Parts[2].Join.U, d.Skipped));
        Done(d.Adjust(u: 300));
        Assert.Equal((300, 1), (d.Tree.Parts[2].Join.U, d.Skipped));
        Done(d.Adjust(u: -300));
        Assert.Equal((-300, 0), (d.Tree.Parts[2].Join.U, d.Skipped));
        Done(d.EndAdjust());
        Assert.Contains(d.Tree.Parts.ToArray(), p => p.Join.On == "starboardFore" && p.Join.U == 300);
    }

    /// <summary>The joints to mark, for what is held or in general, and the ghost stays where it is.</summary>
    [Fact]
    public void FreeNodes()
    {
        var d = Draft(size: "M");
        Done(d.Attach(0, Tail, "serviceBay", "M"));
        Done(d.Attach(1, Tail, "truss", "M", 2));
        var nodes = new PartFreeNode[32];
        string[] Names()
        {
            int count = d.FreeNodes(nodes);
            return [.. nodes[..count].Select(n => n.Part + n.Node.Id).Order(StringComparer.Ordinal)];
        }
        Assert.Equal(["0top", "1M1", "1S1", "1S2", "1port", "1starboard", "2tail", "2tailPort", "2tailStarboard"], Names());
        Done(d.Hold("engine", "S"));
        var snap = d.Snap(new(1, 0, 20), -Vector3.UnitZ, 0.02f, default);
        Assert.Equal("tailStarboard", snap.Join.On);
        var ghost = d.GhostPoses()[0];
        Assert.Equal(["2tailPort", "2tailStarboard"], Names());
        Assert.Equal(ghost, d.GhostPoses()[0]);
        Near(new(0, 0, 1), nodes[0].Frame.Z);
        Assert.Equal(2, d.FreeNodes(default));
        d.Cancel();
        Done(d.Attach(1, new("S1"), "gyro", "S"));
        Done(d.Hold("gyro", "S"));
        var left = Names();
        Assert.Contains("1S2", left);
        Assert.DoesNotContain("1S1", left);
        Assert.DoesNotContain("1M1", left);
        var probe = new AllocationProbe();
        while (probe.Measuring()) d.FreeNodes(nodes);
        Assert.Equal(0, probe.Bytes);
    }

    /// <summary>A saved design replaces the ship in one step, and undo brings the old one back.</summary>
    [Fact]
    public void Load()
    {
        var saved = Pair();
        Done(saved.Rotate(2, new(Z: 20)));
        var d = Pair();
        Done(d.Grab(2));
        Done(d.Park());
        var before = Bytes(d);
        Done(d.Copy(1));
        int depth = d.UndoDepth;
        Assert.True(PartBytes.TryJson(Industrial, PartBytes.ToJson(saved.Tree), out var tree, out var error), error);
        Done(d.Load(tree!));
        Assert.Equal(Bytes(saved), Bytes(d));
        Assert.Equal((depth + 1, true, 1), (d.UndoDepth, d.Dirty, d.LooseCount));
        Assert.Equal(PartEdit.Unchanged, d.Load(tree!));
        Assert.True(d.Undo());
        Assert.Equal(before, Bytes(d));
        Assert.True(d.Redo());
        Assert.Equal(Bytes(saved), Bytes(d));
        Done(d.Paste());
        Assert.Equal(PartEdit.Holding, d.Load(tree!));
    }

    /// <summary>The screen finds what it just placed, wherever canonical order puts it.</summary>
    [Fact]
    public void Placed()
    {
        var d = Draft();
        Assert.Equal(-1, d.Placed);
        Done(d.Attach(0, new("top", "base"), "thruster", "S"));
        Assert.Equal(1, d.Placed);
        Done(d.Attach(0, Tail, "fuselage", "S", 4));
        Assert.Equal("fuselage", d.Tree.Parts[d.Placed].Type);
        Done(d.Attach(d.Placed, PortFore, "thruster", "S", symmetry: PartSymmetry.Mirror()));
        Assert.Equal("portFore", d.Tree.Parts[d.Placed].Join.On);
        int placed = d.Placed;
        Done(d.Delete(placed));
        Assert.Equal(-1, d.Placed);
        Assert.True(d.Undo());
        Assert.Equal(placed, d.Placed);
    }

    /// <summary>Length and variant change in the hand, with the children following and peers alike.</summary>
    [Fact]
    public void Reshape()
    {
        var data = JsonNode.Parse(Shipped)!;
        var parts = data["parts"]!.AsArray();
        foreach (var p in parts.ToArray())
        {
            if (p!["id"]!.GetValue<string>() != "truss" || p["size"]!.GetValue<string>() != "S") continue;
            var light = p.DeepClone();
            light["id"] = "lightTruss";
            light["variant"] = "light";
            parts.Add(light);
            var closed = p.DeepClone();
            closed["id"] = "closedTruss";
            closed["variant"] = "closed";
            closed["nodes"]!.AsArray().RemoveAt(1);
            parts.Add(closed);
        }
        var d = Draft(PartCatalog.Load(data.ToJsonString()), "M");
        Done(d.Attach(0, Tail, "truss", "M", 2));
        Done(d.Attach(1, new("tailPort", "nose"), "truss", "S", 2, PartSymmetry.Mirror()));
        Done(d.Attach(2, Tail, "engine", "S", symmetry: PartSymmetry.Mirror()));
        Assert.Equal(PartEdit.Empty, d.ResizeHeld(3));
        Done(d.Grab(2));
        var snap = d.Check(1, new("tailPort", "nose"));
        Done(snap.Result);
        Assert.Equal(PartEdit.Unchanged, d.ResizeHeld(2));
        Assert.Equal(PartEdit.BadLength, d.ResizeHeld(17));
        Done(d.ResizeHeld(5));
        Near(new(-1, 0, 7), d.GhostPoses(0)[1].Origin);
        Near(new(1, 0, 7), d.GhostPoses(1)[1].Origin);
        Assert.Equal(PartEdit.WrongRole, d.ReplaceHeld("engine"));
        Assert.Equal(PartEdit.UnknownPart, d.ReplaceHeld("none"));
        Assert.Equal(PartEdit.InvalidBranch, d.ReplaceHeld("closedTruss"));
        Done(d.ReplaceHeld("lightTruss"));
        Assert.Equal("lightTruss", d.GhostParts(1)[0].Definition.Id);
        Done(d.Drop(snap.Parent, snap.Join));
        Assert.Equal(6, d.Count);
        Assert.Equal(2, d.Tree.Parts.ToArray().Count(p => p is { Type: "lightTruss", Steps: 5 }));
        Assert.Equal(PartSymmetry.Mirror(), d.Symmetry(2));
        Assert.Equal(4, d.UndoDepth);
    }

    /// <summary>The turn keys add steps about one axis and wrap at a full circle.</summary>
    [Fact]
    public void TurnSteps()
    {
        Assert.Equal(new PartAngles(345, 0, 10), new PartAngles(0, 350, 355).Turned(-15, 10, 15));
        Assert.Equal(new PartAngles(0, 0, 0), new PartAngles(90, 0, 0).Turned(x: -450));
        var d = Draft();
        Done(d.Hold("engine", "S"));
        for (int i = 0; i < 25; i++) d.HeldAngles = d.HeldAngles.Turned(z: 15);
        Assert.Equal(new PartAngles(Z: 15), d.HeldAngles);
    }

    /// <summary>The two real branches stay together even where a new mirror would make no copy.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ParkOnPlane(bool single)
    {
        var d = Draft(size: "M");
        Done(d.Attach(0, Tail, "truss", "M", 2));
        Done(d.Attach(1, new("tailPort", "nose"), "fuselage", "S", 4, PartSymmetry.Mirror()));
        var ids = d.Links[2..].ToArray().Select(l => l.Id).ToArray();
        Done(d.Grab(2));
        if (single) Done(d.SetSymmetry(default));
        d.Snap(new(0, 20, 10), -Vector3.UnitY, 0.02f, new(0, 5, 10));
        Done(d.Park());
        Assert.Equal(2, d.LooseMembers(0));
        Assert.Equal(ids, new[] { d.LooseLinks(0, 0)[0].Id, d.LooseLinks(0, 1)[0].Id });
        Done(d.TakeLoose(0));
        Done(d.Drop(1, new("tailPort", "nose")));
        Assert.Equal(4, d.Count);
    }

    /// <summary>A quarter turn changes the mirror plane. A turn between command planes ends the link.</summary>
    [Fact]
    public void TurnParent()
    {
        var d = Pair();
        Done(d.Rotate(1, new(Z: 90)));
        var before = Bytes(d);
        Done(d.Grab(2));
        Assert.Equal(2, d.GhostCount);
        Assert.Equal(PartSymmetry.Mirror(MirrorAxes.Y), d.HeldSymmetry);
        Assert.Equal(PartEdit.Unchanged, d.Drop(1, PortFore));
        Assert.Equal(before, Bytes(d));
        Done(d.Rotate(1, new(Z: 45)));
        Assert.Equal(default, d.Symmetry(2));
        Assert.Equal(default, d.Symmetry(3));
    }

    /// <summary>A failed drop previews the refusal. A bad parent cannot restrict face selection.</summary>
    [Fact]
    public void UnknownParent()
    {
        var d = Draft();
        Done(d.Hold("fuselage", "S", 4));
        Done(d.Check(0, Tail).Result);
        Assert.Equal(PartEdit.UnknownPart, d.Drop(999, Tail));
        Assert.Equal(PartEdit.UnknownPart, d.GhostResult());
        Assert.Equal("tail", d.CycleFace());
    }

    private static PartCatalog Variant(string type, Action<JsonNode> edit)
    {
        var data = JsonNode.Parse(Shipped)!;
        var parts = data["parts"]!.AsArray();
        var alt = parts.Single(p => p!["id"]!.GetValue<string>() == type && p["size"]!.GetValue<string>() == "S")!.DeepClone();
        alt["id"] = "alt";
        alt["variant"] = "alt";
        edit(alt);
        parts.Add(alt);
        return PartCatalog.Load(data.ToJsonString());
    }

    /// <summary>A real mirror peer needs a mirrorable replacement too.</summary>
    [Fact]
    public void HandedVariant()
    {
        var d = Draft(Variant("thruster", alt => alt["handed"] = true));
        Done(d.Attach(0, Tail, "fuselage", "S", 4));
        Done(d.Attach(1, PortFore, "thruster", "S", symmetry: PartSymmetry.Mirror()));
        Done(d.Grab(2));
        Assert.Equal(PartEdit.BadSymmetry, d.ReplaceHeld("alt"));
        Assert.Equal(PartEdit.Unchanged, d.Drop(1, PortFore));
    }

    /// <summary>Turn keys, face, length and variant all take effect under a stationary pointer.</summary>
    [Fact]
    public void StationaryPointer()
    {
        var d = Draft(Variant("truss", alt => alt["nodes"]![0]!["id"] = "fore"));
        Done(d.Hold("truss", "S", 2));
        var snap = d.Snap(new(0, 0, 10), -Vector3.UnitZ, 0.05f, default);
        Done(snap.Result);
        d.HeldAngles = new(5, 15, 90);
        var turned = d.GhostPoses()[0];
        Assert.NotEqual(snap.Pose.X, turned.X);
        Done(d.SetSymmetry(PartSymmetry.Mirror()));
        Assert.Equal(turned, d.GhostPoses()[0]);
        Done(d.SetFace("tail"));
        Assert.NotEqual(turned.Z, d.GhostPoses()[0].Z);
        Done(d.ResizeHeld(4));
        Assert.NotEqual(turned.Z, d.GhostPoses()[0].Z);
        Assert.Equal("tailPort", d.CycleFace());
        Assert.Equal("tailStarboard", d.CycleFace());
        Assert.Equal("nose", d.CycleFace());
        Assert.Equal(turned, d.GhostPoses()[0]);
        Done(d.ReplaceHeld("alt"));
        Done(d.GhostResult());
        Assert.Equal("fore", d.HeldFace);
        Done(d.Drop(0, new("tail", "fore", new(Z: 90))));
        Assert.Equal(turned, d.Tree.Poses[1]);
    }

    /// <summary>A displaced peer keeps the turn from the drop even when no turn key was pressed.</summary>
    [Fact]
    public void DisplacedTurn()
    {
        var d = Pair();
        Done(d.Attach(1, new("starboardAft", "base"), "reactor", "S"));
        Done(d.Grab(2));
        Done(d.Drop(1, PortAft with { Angles = new(Z: 45) }));
        Done(d.TakeLoose(0));
        Assert.Equal(new PartAngles(Z: 315), d.HeldAngles);
    }

    /// <summary>A listener may start another drag when Attach finishes.</summary>
    [Fact]
    public void NextDrag()
    {
        var d = Draft();
        d.TreeChanged += _ => Done(d.Hold("engine", "S"));
        Done(d.Attach(0, Tail, "fuselage", "S", 4));
        Assert.True(d.Holding);
        Assert.Equal("engine", d.GhostParts()[0].Definition.Id);
    }

    /// <summary>Parking a branch off the plane keeps its inner mirror pair; landing judges the plane.</summary>
    [Fact]
    public void ParkedBranchKeepsInnerMirror()
    {
        var d = Pair();
        Done(d.Grab(1));
        d.Snap(new(10, 0, 20), -Vector3.UnitZ, 0.02f, new(10, 0, 5));
        Done(d.Park());
        var looseLinks = d.LooseLinks(0, 0);
        Assert.True(looseLinks[1].Group != 0 && looseLinks[1].Group == looseLinks[2].Group);
        Assert.Equal(PartSymmetry.Mirror(), looseLinks[1].Mode);

        // Back on the centreline: linked again as before.
        Done(d.Attach(0, Tail, "serviceBay", "S"));
        Done(d.TakeLoose(0));
        Done(d.Drop(1, Tail));
        Assert.Equal(PartSymmetry.Mirror(MirrorAxes.X), d.Symmetry(3));
        Assert.Equal(PartSymmetry.Mirror(MirrorAxes.X), d.Symmetry(4));

        // Turned a quarter: mirror plane remaps to Y.
        Assert.True(d.Undo());
        Done(d.TakeLoose(0));
        Done(d.Drop(1, Tail with { Angles = new(Z: 90) }));
        Assert.Equal(PartSymmetry.Mirror(MirrorAxes.Y), d.Symmetry(3));
        Assert.Equal(PartSymmetry.Mirror(MirrorAxes.Y), d.Symmetry(4));

        // At an odd angle: link ends on landing.
        Assert.True(d.Undo());
        Done(d.TakeLoose(0));
        Done(d.Drop(1, Tail with { Angles = new(Z: 45) }));
        Assert.Equal(default, d.Symmetry(3));
        Assert.Equal(default, d.Symmetry(4));

        // Off the command plane: link ends on landing.
        var d2 = Draft(size: "M");
        Done(d2.Attach(0, new("tail", "tail"), "adapter", "S"));
        Done(d2.Attach(1, new("nose", "nose"), "fuselage", "S", 4));
        Done(d2.Attach(2, PortFore, "thruster", "S", symmetry: PartSymmetry.Mirror()));
        Done(d2.Grab(2));
        d2.Snap(new(10, 0, 20), -Vector3.UnitZ, 0.02f, new(10, 0, 5));
        Done(d2.Park());
        Done(d2.Delete(1));
        Done(d2.Attach(0, Tail, "truss", "M", 2));
        Done(d2.TakeLoose(0));
        Done(d2.Drop(1, new("tailPort", "nose")));
        int portFuselage = Array.FindIndex(d2.Tree.Parts.ToArray(), p => p.Join.On == "tailPort");
        Assert.Equal(default, d2.Symmetry(portFuselage + 1));
        Assert.Equal(default, d2.Symmetry(portFuselage + 2));
    }

    /// <summary>Taking up a parked branch validates its stored face when occupied or removed by a variant swap.</summary>
    [Fact]
    public void StartValidatesStoredFace()
    {
        // Occupied face carried by Alone().
        var d = Draft(size: "M");
        Done(d.Attach(0, Tail, "truss", "M", 2));
        Done(d.Attach(1, new("tailPort", "nose"), "fuselage", "S", 2, PartSymmetry.Mirror()));
        int port = Array.FindIndex(d.Tree.Parts.ToArray(), p => p.Join.On == "tailPort");
        int stbd = Array.FindIndex(d.Tree.Parts.ToArray(), p => p.Join.On == "tailStarboard");
        Done(d.Attach(stbd, Tail, "engine", "S"));
        Done(d.Grab(port));
        Done(d.SetSymmetry(default));
        Done(d.Drop(1, new("tailPort", "tail")));
        Assert.Equal(1, d.LooseCount);
        Done(d.TakeLoose(0));
        Assert.Equal("nose", d.HeldFace);
        Done(d.SetFace(d.HeldFace!));
        Done(d.Check(1, new("tailStarboard", d.HeldFace)).Result);

        // Nonexistent face after ReplaceSelected() parks a cut branch.
        var fixture = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures/part-catalog.json")))!;
        var tube = fixture["parts"]![4]!;
        tube["nodes"]!.AsArray().Add(new JsonObject
        {
            ["id"] = "east",
            ["kind"] = "stack",
            ["size"] = "S",
            ["at"] = new JsonObject { ["x"] = 2000, ["y"] = 0, ["z"] = 500 }
        });
        foreach (string ax in new[] { "x", "y" }) (tube["boxes"]![0]!["min"]![ax], tube["boxes"]![0]!["max"]![ax]) = (-100, 100);
        var alt = tube.DeepClone();
        alt["id"] = "closedFore";
        alt["variant"] = "closedFore";
        alt["nodes"]![0]!["id"] = "fore";
        alt["nodes"]!.AsArray().RemoveAt(2);
        fixture["parts"]!.AsArray().Add(alt);
        var cat = PartCatalog.Load(fixture.ToJsonString());
        Assert.True(PartRules.TryCreate(cat, [new("cab", "S")], out var tree, out var err), err);
        var d2 = new PartDraft(tree!);
        Done(d2.Attach(0, new("tail", "tail"), "tube", "S", 1));
        Done(d2.Attach(1, new("east", "nose"), "tube", "S", 1));
        Assert.True(d2.SelectBranch(1));
        Done(d2.ReplaceSelected("closedFore"));
        Assert.Equal(1, d2.LooseCount);
        Done(d2.TakeLoose(0));
        Assert.Equal("fore", d2.HeldFace);
        Done(d2.SetFace(d2.HeldFace!));
        Done(d2.Check(1, new("fore", d2.HeldFace)).Result);
    }

    [Fact]
    public void AModuleHeldIntoASlotIsRefusedWhereAnotherPartOfTheBayReachesIntoIt()
    {
        // A slotted module may lie inside its own bay, and only there: the exemption is for its parent. A reactor
        // tilted on the bay's port wall bites into the bay (its middle stands outside the wall) and reaches into the
        // first small slot; a module held there runs into the reactor, which is not its parent.
        var d = Draft();
        Done(d.Attach(0, Tail, "serviceBay", "S"));
        Done(d.Attach(1, Tail, "adapter", "S"));
        Done(d.Attach(2, Tail, "serviceBay", "M"));
        var reactor = new PartAttachment("port", "base", new(X: 60, Z: 90));
        Done(d.Attach(3, reactor, "reactor", "M"));
        Done(d.Hold("gyro", "S"));
        Assert.Equal(PartEdit.Collides, d.Check(3, new("S1", null)).Result);
        Assert.Equal(PartEdit.Done, d.Check(3, new("S2", null)).Result);

        // Admission says the same of the tree with the module in either slot.
        foreach (var (slot, admitted) in new[] { ("S1", false), ("S2", true) })
        {
            PartInstance[] parts = [.. d.Tree.Parts, new("gyro", "S", 0, 3, new PartAttachment(slot, null))];
            Assert.True(PartRules.TryCreate(Industrial, parts, out var tree, out var error), error);
            Assert.Equal(admitted ? PartRefusal.None : PartRefusal.Overlap, PartAdmission.Check(tree!, out _));
        }
    }
}
