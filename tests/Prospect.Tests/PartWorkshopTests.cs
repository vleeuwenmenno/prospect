using System.Numerics;
using Brutal.Numerics;
using Prospect.Client.Designs;
using Prospect.Client.Input;
using Prospect.Client.World;
using Prospect.Engine.IO;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

public sealed class PartWorkshopTests
{
    private static readonly ActionMap Keys = ActionMap.Load(AppPaths.Content("input", "bindings.json"));
    private static readonly float2 Size = new(1280, 720);

    [Fact]
    public void OrbitAndPanStayOutsideAndFrameReturnsToTheShip()
    {
        var w = new PartWorkshop();
        var camera = w.Camera;
        var (lo, hi) = w.Draft.Bounds;
        for (int i = 0; i < 500; i++)
        {
            camera.Update((lo, hi), null, new(12, 2), new(1, 1), 1, .5f, 720, .02f);
            Assert.True(Vector3.Distance(camera.Position, Vector3.Clamp(camera.Position, lo, hi)) >= .64f);
            Assert.InRange(camera.Forward.Length(), .999f, 1.001f);
        }
        camera.Frame = true;
        camera.Update((lo, hi), null, default, default, 0, .5f, 720, 2);
        Assert.True(Vector3.Distance(camera.Focus, (lo + hi) / 2) < .001f);
    }

    [Fact]
    public void SearchCrossesGroupsAndBadTuningFails()
    {
        var w = new PartWorkshop();
        var engine = w.Catalog.Parts.ToArray().First(p => p.Role == "engine");
        var tanks = w.Look.Groups.Single(g => g.Title == "Fuel");
        Assert.False(tanks.Matches(engine, ""));
        Assert.True(tanks.Matches(engine, "Eng"));
        Assert.False((w.Look with { Zoom = 0 }).Valid());
        Assert.False((w.Look with { SnapPixels = float.NaN }).Valid());
    }

    [Theory]
    [InlineData("part-edit-fit", 1)]
    [InlineData("part-edit-mirror", 2)]
    [InlineData("part-edit-radial", 4)]
    [InlineData("part-edit-bay", 1)]
    public void CaptureUsesActualPlacement(string view, int count)
    {
        var w = new PartWorkshop();
        w.Setup(view);
        w.Update(new() { Muted = true }, Keys, false, false, .5f, Size, .016f);
        Assert.Equal(PartEdit.Done, w.Snap.Result);
        Assert.Equal(count, w.Draft.GhostCount);
        int before = w.Draft.Count;
        w.Click(false, true);
        Assert.True(w.Draft.Holding);
        Assert.True(w.Draft.Count > before);
        w.Back();
        w.History(false);
        Assert.Equal(before, w.Draft.Count);
    }

    [Fact]
    public void LengthDragMakesOneEditAndBackAsksBeforeDiscard()
    {
        var w = new PartWorkshop();
        w.Setup("part-edit-length");
        var devices = new InputDevices();
        w.Update(devices, Keys, true, false, .5f, Size, .016f);
        var end = w.Lines[2 * (PartWorkshop.Segments + 1) + 1];
        var dir = Vector2.Normalize(end - w.Hub);
        float2 Point(int n) => new(end.X + n * dir.X * w.Look.StepPixels, end.Y + n * dir.Y * w.Look.StepPixels);
        w.HandlesAt(Size, 720, Point(0));
        Assert.True(w.BeginHandle(Point(0)));
        w.Adjust(Point(1), true, false);
        w.Adjust(Point(2), true, false);
        w.Adjust(Point(2), false, false);
        Assert.Equal(1, w.Draft.UndoDepth);
        Assert.Equal(5, w.Draft.Tree.Parts[w.Selected].Steps);
        w.Back();
        Assert.Equal(WorkshopDialog.Leave, w.Dialog);
        w.Back();
        w.History(false);
        Assert.False(w.Dirty);
    }

    [Fact]
    public void PointerAndMirrorTakeNoMemoryAtLimit()
    {
        var w = new PartWorkshop();
        w.Setup("part-edit-full");
        Assert.Equal(128, w.Draft.Count);
        Assert.Equal(PartSymmetry.Mirror(), w.Draft.HeldSymmetry);
        w.Update(new() { Muted = true }, Keys, false, false, .5f, Size, .016f);
        Assert.Equal(PartEdit.Limit, w.Snap.Result);
        Assert.Equal(2, w.Draft.GhostCount);
        var d = new InputDevices();
        var probe = new AllocationProbe();
        void Tick()
        {
            w.Update(d, Keys, true, false, .5f, Size, .016f);
            w.Measure();
            w.Marks();
        }
        for (int i = 0; i < 30; i++) Tick();
        for (int i = 0; i < 200; i++) while (probe.Measuring()) Tick();
        Assert.Equal(0, probe.Bytes);
    }

    [Theory]
    [InlineData(800, 480, 2)]
    [InlineData(1280, 720, 1)]
    [InlineData(1920, 1080, 2)]
    public void PanelsLeaveTheMiddleClear(float width, float height, float scale)
    {
        var t = WorkshopLook.Load();
        float used = t.PanelScale(width, height, scale);
        Assert.InRange(used, .5f, scale);
        Assert.True((t.PaletteWidth + t.StatsWidth + 32) * used < width * .6f);
        Assert.True((t.BarHeight + 6 * t.CardHeight) * used <= height);
    }

    [Fact]
    public void RefusalKeepsTheBranchAndDoesNotCommit()
    {
        var w = new PartWorkshop();
        w.Setup("part-edit-refused");
        w.Update(new() { Muted = true }, Keys, false, false, .5f, Size, .016f);
        Assert.Equal(PartEdit.Outside, w.Snap.Result);
        w.Click(false, false);
        Assert.True(w.Draft.Holding);
        Assert.Equal(0, w.Draft.UndoDepth);
    }

    [Fact]
    public void GrabbingAGroupRestoresThePlayersSymmetry()
    {
        var w = new PartWorkshop();
        w.Setup("part-edit-mirror");
        w.Update(new() { Muted = true }, Keys, false, false, .5f, Size, .016f);
        w.Click(false, false);
        Assert.False(w.Draft.Holding);
        int placed = w.Draft.Placed;
        w.Symmetry(false); // the player turns symmetry off: x1
        Assert.Equal(1, w.Copies);
        w.Select(-1);
        w.Tool = WorkshopTool.Move;
        w.Hover = placed;
        w.Click(false, false); // pick up one of the mirrored pair
        Assert.True(w.Draft.Holding);
        Assert.Equal(2, w.Copies);
        w.Back(); // and put it back with Escape
        Assert.False(w.Draft.Holding);
        w.Hold(w.Catalog.Parts.ToArray().First(p => p.Id == "tank"), false);
        Assert.True(w.Copies == 1 && w.Draft.HeldSymmetry == default, $"next palette part comes with copies {w.Copies} radial {w.Radial} mode {w.Draft.HeldSymmetry}");
    }

    [Fact]
    public void FilesAreBoundedAndLoadUndoesInOneStep()
    {
        var w = new PartWorkshop();
        var root = Directory.CreateTempSubdirectory().FullName;
        var store = new PartStore(root, w.Catalog);
        Assert.Equal(DesignSaveStatus.Saved, store.Save("Test", w.Example, false).Status);
        Assert.Equal(DesignSaveStatus.Exists, store.Save("Test", w.Example, false).Status);
        Assert.Null(store.Read("../Test.json"));
        var loaded = store.Read(Assert.Single(store.List()));
        Assert.NotNull(loaded);
        Assert.Equal(PartEdit.Done, w.Draft.Delete(1));
        int n = w.Draft.Count;
        w.Load(loaded);
        Assert.Equal(w.Example.Parts.Length, w.Draft.Count);
        w.History(false);
        Assert.Equal(n, w.Draft.Count);
    }
}
