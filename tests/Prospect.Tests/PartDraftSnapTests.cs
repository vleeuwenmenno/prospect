using System.Numerics;
using Prospect.Engine.IO;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>Which joint the pointer finds, on the shipped parts.</summary>
public sealed class PartDraftSnapTests
{
    private static readonly PartCatalog Industrial = PartCatalog.Load(File.ReadAllText(AppPaths.Content("parts", "industrial.json")));
    private static readonly PartAttachment Tail = new("tail", "nose");

    private static PartDraft Draft(string size, params (string Type, string Size, int Steps)[] chain)
    {
        Assert.True(PartRules.TryCreate(Industrial, [new("cockpit", size)], out var tree, out var error), error);
        var d = new PartDraft(tree!);
        for (int i = 0; i < chain.Length; i++) Done(d.Attach(i, Tail, chain[i].Type, chain[i].Size, chain[i].Steps));
        return d;
    }

    private static void Done(PartEdit result) => Assert.Equal(PartEdit.Done, result);

    // Look from a point at another, with a snap radius in metres at that other point.
    private static PartSnap Aim(PartDraft d, Vector3 from, Vector3 at, float radius, PartAngles? angles = null)
    {
        if (angles is { } wanted) d.HeldAngles = wanted;
        return d.Snap(from, at - from, radius / Vector3.Distance(from, at), at);
    }

    /// <summary>Each joint takes the part of the wanted turn it allows, and gives the rest back at the next one.</summary>
    [Fact]
    public void TurnsAreReduced()
    {
        var d = Draft("S", ("serviceBay", "S", 0));
        Done(d.Hold("reactor", "S"));
        var snap = Aim(d, new(0, 8, 1.2f), new(0, 0, 1.2f), 2, new(15, 0, 90));
        Done(snap.Result);
        Assert.Equal(new PartAttachment("S1"), snap.Join);
        snap = Aim(d, new(0, 0, 10), new(0, 0, 2.4f), 0.5f, new(15, 0, 90));
        Done(snap.Result);
        Assert.Equal(new PartAttachment("tail", "base", new(Z: 90)), snap.Join);
        snap = Aim(d, new(-9, 0, 1.2f), new(-1, 0, 1.2f), 0.5f, new(15, 0, 90));
        Done(snap.Result);
        Assert.Equal(new PartAttachment("port", "base", new(15, 0, 90)), snap.Join);
    }

    /// <summary>Anywhere on the open side of a bay is the bay: its one slot, or the nearer of two.</summary>
    [Theory]
    [InlineData("S", "S")]
    [InlineData("M", "M")]
    [InlineData("M", "S")]
    public void TheOpenSideOfABay(string bay, string module)
    {
        var d = Draft(bay, ("serviceBay", bay, 0));
        Done(d.Hold("reactor", module));
        float half = bay == "S" ? 1 : 2, length = bay == "S" ? 2.4f : 4;
        foreach (var offset in new Vector3[] { new(0, 12, 0), new(-9, 9, 0), new(9, 9, 3), new(0, 9, -9) })
            for (float x = -0.95f; x < 1; x += 0.211f)
                for (float z = 0.05f; z < 1; z += 0.1f)
                {
                    Vector3 at = new(x * half, half, z * length);
                    var snap = Aim(d, at + offset, at, 0.5f);
                    Done(snap.Result);
                    Assert.Equal(bay == module ? module + "1" : x < 0 ? "S1" : "S2", snap.Join.On);
                }
    }

    /// <summary>A refused place on the pad under the pointer is told as refused. The ghost does not jump behind the hull.</summary>
    [Fact]
    public void RefusedPadsStay()
    {
        var d = Draft("S", ("fuselage", "S", 2));
        Done(d.Attach(1, new("portAft", "base"), "thruster", "S"));
        Done(d.Hold("thruster", "S"));
        for (float z = 1.2f; z < 1.75f; z += 0.1f)
        {
            Vector3 at = new(-1, -0.4f, z);
            var snap = Aim(d, at + new Vector3(-8, -4, -4), at, 1);
            Assert.Equal((PartEdit.Collides, "portAft"), (snap.Result, snap.Join.On));
        }
    }

    /// <summary>A joint in sight goes before one behind the hull, which is still there when nothing else is.</summary>
    [Fact]
    public void SightGoesFirst()
    {
        var d = Draft("M", ("serviceBay", "M", 0), ("truss", "M", 3));
        Done(d.Hold("reactor", "S"));
        // Both the slot in the bay and the truss's own socket are in reach, the slot closer to the line.
        var snap = Aim(d, new(0.8f, -0.3f, 20), new(0.8f, -0.3f, 7), 1.5f);
        Done(snap.Result);
        Assert.Equal("tailStarboard", snap.Join.On);
        d = Draft("S", ("fuselage", "S", 4));
        Done(d.Hold("engine", "S"));
        snap = Aim(d, new(0, 0, -20), new(0, 0, 4), 0.5f);
        Done(snap.Result);
        Assert.Equal("tail", snap.Join.On);
    }

    /// <summary>The wanted face is used where it fits, and a part taken off comes back the way it was joined.</summary>
    [Fact]
    public void FacesAreRemembered()
    {
        var d = Draft("S");
        PartAttachment join = new("tail", "tail", new(Z: 30));
        Done(d.Attach(0, join, "fuselage", "S", 4));
        Done(d.Grab(1));
        var snap = Aim(d, new(0, 0, 10), default, 0.5f);
        Done(snap.Result);
        Assert.Equal(join, snap.Join);
    }

    /// <summary>The radius is an angle, so the same spot beside a joint works from near and far.</summary>
    [Fact]
    public void ReachIsAnAngle()
    {
        foreach (float distance in new[] { 5f, 50f, 500f })
        {
            var d = Draft("S");
            Done(d.Hold("engine", "S"));
            Vector3 from = new(0, 0, distance);
            Done(Beside(d, from, 0.02f));
            Assert.Equal(PartEdit.Miss, Beside(d, from, 0.04f));
        }
    }

    private static PartEdit Beside(PartDraft d, Vector3 from, float aside) =>
        d.Snap(from, new Vector3(aside, 0, -1), 0.03f, default).Result;

    /// <summary>An occupied slot only claims modules matching its class.</summary>
    [Fact]
    public void OccupiedBay()
    {
        var d = Draft("M", ("serviceBay", "M", 0));
        Done(d.Attach(1, new("S1"), "reactor", "S"));
        Done(d.Hold("engine", "M"));
        Assert.Equal(PartEdit.WrongKind, d.Check(1, new("S1")).Result);
        Assert.Equal("tail", d.Snap(new(-0.64f, 6, 3.8f), new(0, -1, 0.05f), 0.5f, default).Join.On);
        d.Cancel();
        Done(d.Hold("reactor", "M"));
        var snap = d.Snap(new(-0.64f, 10, 2), -Vector3.UnitY, 0.05f, default);
        Assert.Equal((PartEdit.BayFull, "M1"), (snap.Result, snap.Join.On));
    }
}
