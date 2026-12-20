using System.Numerics;
using Brutal.Numerics;
using Prospect.Client.Designs;
using Prospect.Client.Input;
using Prospect.Client.Screens;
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
    [InlineData("part-edit-face", "face:0:0", PartEdit.Done)]
    [InlineData("part-edit-pad", "starboardAft", PartEdit.Done)]
    [InlineData("part-edit-tank", "face:0:0", PartEdit.NeedsPlate)]
    public void FaceCapturePointsAtTheShownHost(string view, string target, PartEdit expected)
    {
        var w = new PartWorkshop();
        w.Setup(view);
        w.Update(new() { Muted = true }, Keys, false, true, .5f, Size, .016f);
        Assert.Equal(expected, w.Result);
        Assert.Equal(target, w.Snap.Join.On);
        var outline = Assert.Single(w.Marks().ToArray(), m => m.HalfU > 0);
        Assert.Equal(expected != PartEdit.Done, outline.Refused);
    }

    [Fact]
    public void TheFlightSampleHasTwoFreeLaserMounts()
    {
        var w = new PartWorkshop();
        Assert.True(PartBytes.TryJson(w.Catalog, File.ReadAllBytes(AppPaths.Content("parts", "skiff.json")), out var tree, out _));
        Assert.True(w.Load(tree!));
        w.AddFaceLasers();
        Assert.Equal(2, w.Draft.Tree.Parts.ToArray().Count(p => p.Type == "miningLaser"));
        Assert.Equal(PartRefusal.None, PartAdmission.Check(w.Draft.Tree, out _));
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
        w.Update(new() { Muted = true }, Keys, false, true, .5f, Size, .016f);
        Assert.False(w.OverPanel);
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

    /// <summary>
    /// The options panel's state without a window: it opens on a placed part and selects it, never while a part is
    /// in hand or a dialog is up; a choice is one edit and closes it, or leaves it on the part where the look says
    /// so; Back closes it before anything else; any other edit of the draft leaves it without a part to stand on.
    /// </summary>
    [Fact]
    public void TheOptionsPanelOpensOnAPlacedPartAndAChoiceIsOneEdit()
    {
        var w = new PartWorkshop { Shown = true };
        var devices = new InputDevices();
        w.Update(devices, Keys, true, false, .5f, Size, .016f);
        var bay = Array.FindIndex(w.Draft.Tree.Parts.ToArray(), p => p.Type == "serviceBay");
        var tank = Array.FindIndex(w.Draft.Tree.Parts.ToArray(), p => p.Type == "tank");
        Assert.False(w.Menu.IsOpen);
        Assert.Equal(PartEdit.UnknownPart, w.ChooseOption(PartOption.Cover, PartOption.Closed));

        w.OpenMenu(-1, new(10, 10));
        w.OpenMenu(w.Draft.Count, new(10, 10));
        Assert.False(w.Menu.IsOpen);
        w.Hold(w.Catalog.Parts.ToArray().First(p => p.Id == "thruster"), false);
        w.OpenMenu(bay, new(10, 10));
        Assert.False(w.Menu.IsOpen);
        w.Back();
        w.Dialog = WorkshopDialog.Load;
        w.OpenMenu(bay, new(10, 10));
        Assert.False(w.Menu.IsOpen);
        w.Dialog = WorkshopDialog.None;

        w.OpenMenu(bay, new(300, 200));
        Assert.True(w.Menu.IsOpen);
        Assert.Equal((bay, bay), (w.Menu.Part, w.Selected));
        Assert.Equal(new float2(300, 200), w.Menu.At);
        Assert.True(w.Menu.Stands(w.Draft.Tree));

        // A choice the part does not offer changes nothing and says so; the right one is one undo step.
        Assert.Equal(PartEdit.UnknownOption, w.ChooseOption(PartOption.Cover, "ajar"));
        Assert.Equal(0, w.Draft.UndoDepth);
        Assert.NotNull(w.Feedback);
        w.OpenMenu(bay, new(300, 200));
        Assert.Equal(PartEdit.Done, w.ChooseOption(PartOption.Cover, PartOption.Closed));
        Assert.Equal(1, w.Draft.UndoDepth);
        Assert.Equal(PartOption.Closed, w.Draft.Option(bay, PartOption.Cover));
        Assert.Equal("Cover: Closed", w.Feedback);
        Assert.False(w.Menu.IsOpen);
        Assert.True(w.Dirty);

        // Where the look keeps the panel, it follows the part into the tree the edit made.
        w.MenuStays = true;
        w.OpenMenu(bay, new(300, 200));
        Assert.Equal(PartEdit.Unchanged, w.ChooseOption(PartOption.Cover, PartOption.Closed));
        Assert.True(w.Menu.IsOpen);
        Assert.Equal(PartEdit.Done, w.ChooseOption(PartOption.Cover, PartOption.Open));
        Assert.True(w.Menu.Stands(w.Draft.Tree));
        Assert.Equal(bay, w.Menu.Part);
        Assert.Equal(2, w.Draft.UndoDepth);

        // Back closes the panel and nothing else. Again, it goes on to what it did before: it leaves, and without
        // a question, since a cover closed and opened again is the ship as it was saved.
        w.Back();
        Assert.False(w.Menu.IsOpen);
        Assert.True(w.Shown);
        Assert.Equal(WorkshopDialog.None, w.Dialog);
        Assert.False(w.Dirty);
        w.Back();
        Assert.False(w.Shown);
        w.Shown = true;

        // An edit made any other way leaves the panel on a tree that is gone, and the next frame closes it.
        w.OpenMenu(bay, new(300, 200));
        w.History(false);
        Assert.False(w.Menu.Stands(w.Draft.Tree));
        w.Update(devices, Keys, true, false, .5f, Size, .016f);
        Assert.False(w.Menu.IsOpen);

        // The row that selects every part of a kind is no edit.
        w.OpenMenu(tank, new(300, 200));
        var depth = w.Draft.UndoDepth;
        w.SelectMenuType();
        Assert.False(w.Menu.IsOpen);
        Assert.Equal(WorkshopTool.Select, w.Tool);
        Assert.Equal(depth, w.Draft.UndoDepth);
        Assert.True(w.Draft.Selection[tank]);
    }

    /// <summary>
    /// The scripted views a capture uses go through the same calls: <c>part-edit-options</c> opens the panel on the
    /// bay where it is on screen once the camera rests, and <c>--part-covers</c> closes every bay by the draft's edit.
    /// </summary>
    [Fact]
    public void TheCaptureViewsOpenThePanelAndCloseTheCoversThroughTheDraft()
    {
        var w = new PartWorkshop { Shown = true };
        w.Setup("part-edit-options", covers: true);
        var bay = Array.FindIndex(w.Draft.Tree.Parts.ToArray(), p => p.Type == "serviceBay");
        Assert.Equal(bay, w.Selected);
        Assert.Equal(PartOption.Closed, w.Draft.Option(bay, PartOption.Cover));
        Assert.Equal(1, PartCovers.Count(w.Draft.Tree));
        Assert.Equal(1, w.Draft.UndoDepth);
        var muted = new InputDevices { Muted = true };
        w.Update(muted, Keys, false, false, .5f, Size, .016f);
        Assert.False(w.Menu.IsOpen);
        for (var i = 0; i < 120; i++) w.Update(muted, Keys, false, false, .5f, Size, .016f);
        Assert.True(w.Menu.IsOpen);
        Assert.Equal(bay, w.Menu.Part);
        Assert.InRange(w.Menu.At.X, 0, Size.X);
        Assert.InRange(w.Menu.At.Y, 0, Size.Y);
        for (var i = 0; i < 120; i++) w.Update(muted, Keys, false, false, .5f, Size, .016f);
        Assert.True(w.Menu.IsOpen);

        var open = new PartWorkshop();
        open.Setup("part-edit-options");
        Assert.Equal(0, PartCovers.Count(open.Draft.Tree));
        Assert.False(open.Dirty);
        Assert.Equal(1, new PartWorkshop().CloseCovers());
    }

    /// <summary>The look has words for every option the catalogue declares, and bad panel figures are refused.</summary>
    [Fact]
    public void TheLookNamesEveryOptionAndBadPanelFiguresFail()
    {
        var w = new PartWorkshop();
        var look = w.Look;
        Assert.True(look.Valid());
        Assert.True(look.Covers(w.Catalog));
        Assert.Equal("COVER"u8.ToArray(), look.Options[PartOption.Cover].TitleText);
        Assert.Equal("Closed"u8.ToArray(), look.Options[PartOption.Cover].ChoiceText[PartOption.Closed]);
        Assert.False((look with { Menu = look.Menu with { Width = 0 } }).Valid());
        Assert.False((look with { Menu = look.Menu with { ChoicesPerRow = 0 } }).Valid());
        Assert.False((look with { Menu = look.Menu with { ChoiceHeight = float.NaN } }).Valid());
        Assert.False((look with { Menu = null! }).Valid());
        Assert.False((look with { Options = null! }).Valid());
        Assert.False((look with { Options = new() { [PartOption.Cover] = new("", new() { [PartOption.Open] = "Open", [PartOption.Closed] = "Closed" }) } }).Valid());
        Assert.False((look with { Options = new() { [PartOption.Cover] = new("Cover", new() { [PartOption.Open] = "Open" }) } }).Valid());
        Assert.False((look with { Options = new() { [PartOption.Cover] = new("Cover", new() { [PartOption.Open] = "Open", [PartOption.Closed] = "A label far too long to fit" }) } }).Valid());

        // Words for an option are not enough: every choice the catalogue offers needs its label.
        var none = look with { Options = new() };
        Assert.True(none.Valid());
        Assert.False(none.Covers(w.Catalog));
        var other = look with { Options = new() { [PartOption.Cover] = new("Cover", new() { [PartOption.Open] = "Open", ["ajar"] = "Ajar" }) } };
        Assert.True(other.Valid());
        Assert.False(other.Covers(w.Catalog));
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
    [InlineData(960, 540, 1)]
    [InlineData(960, 540, 2)]
    [InlineData(1280, 720, 1)]
    [InlineData(1280, 720, 2)]
    [InlineData(1655, 688, 2)]
    [InlineData(1920, 1080, 2)]
    public void PanelsLeaveTheMiddleClear(float width, float height, float scale)
    {
        var t = new PartWorkshop().Look;
        var layout = EditorLayout.Of(new float2(width, height), scale);
        float Px(float design) => MathF.Round(design * scale);
        Assert.True(layout.Parts.Top >= HudLayout.TopBarBottom(scale));
        Assert.True(layout.Details.Top >= HudLayout.TopBarBottom(scale));
        Assert.False(layout.Parts.Overlaps(layout.Details));
        Assert.False(layout.Parts.Overlaps(layout.Bar));
        Assert.False(layout.Details.Overlaps(layout.Bar));
        Assert.True(layout.Details.Left - layout.Parts.Right >= width / 3f);
        Assert.True(EditorLayout.WorkshopButtonsWidth(scale) <= layout.Bar.Width - Px(EditorLayout.Pad) * 2);
        var railHeight = layout.Parts.Height - Px(EditorLayout.Pad) * 2;
        var button = EditorLayout.RailButtonHeight(railHeight, t.Groups.Length, scale);
        Assert.InRange(button, Px(EditorLayout.RailMinButton), Px(EditorLayout.RailButton));
    }

    [Fact]
    public void SlideShowsTwoHandlesOnSurfacePartsAndMovesThePart()
    {
        var w = new PartWorkshop();
        w.Setup("part-edit-slide");
        var devices = new InputDevices();
        w.Update(devices, Keys, true, false, .5f, Size, .016f);
        Assert.Equal(WorkshopTool.Slide, w.Tool);
        Assert.Equal(0b11, w.Handles);
        int selected = w.Selected;
        Assert.Equal(PartJoin.Surface, w.Draft.JointOf(selected).Node.Kind);

        // Both axes span both sides of the hub so either direction can be grabbed.
        for (int axis = 0; axis < 2; axis++)
        {
            int first = axis * (PartWorkshop.Segments + 1);
            var neg = w.Lines[first];
            var pos = w.Lines[first + 1];
            Assert.True(Vector2.Distance(neg, w.Hub) > 20f);
            Assert.True(Vector2.Distance(pos, w.Hub) > 20f);
            Assert.True(Vector2.Distance(neg + pos, w.Hub * 2) < 0.01f);
        }

        // Dragging the positive U handle moves U and commits one undo step.
        var startU = w.Draft.Tree.Parts[selected].Join.U;
        var uPos = w.Lines[1];
        var uDir = Vector2.Normalize(uPos - w.Hub);
        w.HandlesAt(Size, 720, new(uPos.X, uPos.Y));
        Assert.Equal(0, w.Hot);
        Assert.True(w.BeginHandle(new(uPos.X, uPos.Y)));
        w.Adjust(new(uPos.X + uDir.X * 20f, uPos.Y + uDir.Y * 20f), true, false);
        w.Adjust(new(uPos.X + uDir.X * 20f, uPos.Y + uDir.Y * 20f), false, false);
        Assert.NotEqual(startU, w.Draft.Tree.Parts[selected].Join.U);
        Assert.Equal(1, w.Draft.UndoDepth);

        // Dragging the negative V handle moves V and commits a second undo step.
        w.Update(devices, Keys, true, false, .5f, Size, .016f);
        var startV = w.Draft.Tree.Parts[selected].Join.V;
        var vNeg = w.Lines[PartWorkshop.Segments + 1];
        var vDir = Vector2.Normalize(w.Lines[PartWorkshop.Segments + 2] - w.Hub);
        w.HandlesAt(Size, 720, new(vNeg.X, vNeg.Y));
        Assert.Equal(1, w.Hot);
        Assert.True(w.BeginHandle(new(vNeg.X, vNeg.Y)));
        w.Adjust(new(vNeg.X - vDir.X * 20f, vNeg.Y - vDir.Y * 20f), true, false);
        w.Adjust(new(vNeg.X - vDir.X * 20f, vNeg.Y - vDir.Y * 20f), false, false);
        Assert.NotEqual(startV, w.Draft.Tree.Parts[selected].Join.V);
        Assert.Equal(2, w.Draft.UndoDepth);

        // A fuselage surface thruster also gets both handles; a stack part gets none.
        int noseThruster = Array.FindIndex(w.Draft.Tree.Parts.ToArray(), p => p.Type == "thruster" && p.Join.On == "starboardFore");
        Assert.True(noseThruster > 0);
        w.Select(noseThruster);
        w.Update(devices, Keys, true, false, .5f, Size, .016f);
        Assert.Equal(0b11, w.Handles);

        int stackTank = Array.FindIndex(w.Draft.Tree.Parts.ToArray(), p => p.Type == "tank");
        Assert.True(stackTank > 0);
        w.Select(stackTank);
        w.Update(devices, Keys, true, false, .5f, Size, .016f);
        Assert.Equal(0, w.Handles);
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
        w.Symmetry(false);
        Assert.Equal(1, w.Copies);
        w.Select(-1);
        w.Tool = WorkshopTool.Move;
        w.Hover = placed;
        w.Click(false, false);
        Assert.True(w.Draft.Holding);
        Assert.Equal(2, w.Copies);
        w.Back();
        Assert.False(w.Draft.Holding);
        w.Hold(w.Catalog.Parts.ToArray().First(p => p.Id == "tank"), false);
        Assert.Equal(1, w.Copies);
        Assert.Equal(default, w.Draft.HeldSymmetry);
        w.Back();

        // A count the player sets while holding the pair is the player's own, and stays.
        w.Hover = placed;
        w.Click(false, false);
        Assert.Equal(2, w.Copies);
        w.Symmetry(true);
        Assert.True(w.Radial);
        w.Symmetry(false);
        Assert.Equal(3, w.Copies);
        w.Back();
        Assert.Equal(3, w.Copies);
        Assert.True(w.Radial);
    }

    [Fact]
    public void RepeatingAGroupKeepsItsSymmetry()
    {
        var w = new PartWorkshop();
        int count = w.Draft.Count;
        for (int i = 0; i < 2; i++) Assert.Equal(PartEdit.Done, w.Draft.Delete(Array.FindIndex(w.Draft.Tree.Parts.ToArray(), p => p is { Type: "thruster", Size: "M" })));
        Assert.Equal(PartEdit.Done, w.Draft.Attach(Bay(), new("starboard", "base"), "thruster", "M", symmetry: PartSymmetry.Mirror()));
        Assert.Equal(count, w.Draft.Count);
        w.Hover = w.Draft.Placed;
        w.Click(false, false);
        Assert.Equal(2, w.Copies);
        w.Snap = w.Draft.Check(Bay(), new("starboard", "base"));
        Assert.Equal(PartEdit.Done, w.Snap.Result);
        w.Click(false, true);
        Assert.Equal(count, w.Draft.Count);
        Assert.True(w.Draft.Holding);
        Assert.Equal(2, w.Copies);
        w.Back();
        Assert.Equal(1, w.Copies);
        int Bay() => Array.FindIndex(w.Draft.Tree.Parts.ToArray(), p => p.Type == "serviceBay");
    }

    // The service bay of the example with nothing on its starboard pad, and a mirrored thruster held at it.
    private static PartWorkshop HalfTaken(out int bay)
    {
        var w = new PartWorkshop();
        var parts = w.Draft.Tree.Parts.ToArray();
        Assert.Equal(PartEdit.Done, w.Draft.Delete(Array.FindIndex(parts, p => p.Type == "thruster" && p.Join.On == "starboard")));
        bay = Array.FindIndex(w.Draft.Tree.Parts.ToArray(), p => p.Type == "serviceBay");
        w.Hold(w.Catalog.Parts.ToArray().First(p => p is { Id: "thruster", Size: "M" }), false);
        w.Symmetry(false);
        w.Snap = w.Draft.Check(bay, new("starboard", "base"));
        Assert.Equal(PartEdit.Done, w.Snap.Result);
        return w;
    }

    [Fact]
    public void CopiesThatDoNotFollowAreCounted()
    {
        var w = HalfTaken(out int bay);
        w.Click(false, false);
        Assert.False(w.Draft.Holding);
        Assert.Equal("1 symmetry copy did not fit", w.Feedback);

        // Make it a pair, with a third thruster on the way of the copy on the port side.
        w.History(false);
        Assert.Equal(PartEdit.Done, w.Draft.Delete(Array.FindIndex(w.Draft.Tree.Parts.ToArray(), p => p.Type == "thruster" && p.Join.On == "port")));
        bay = Array.FindIndex(w.Draft.Tree.Parts.ToArray(), p => p.Type == "serviceBay");
        Assert.Equal(PartEdit.Done, w.Draft.Attach(bay, new("starboard", "base", U: -500), "thruster", "M", symmetry: PartSymmetry.Mirror()));
        int lead = w.Draft.Placed;
        w.Select(lead);
        bay = Array.FindIndex(w.Draft.Tree.Parts.ToArray(), p => p.Type == "serviceBay");
        int sign = -Math.Sign(w.Draft.Tree.Parts.ToArray().First(p => p.Type == "thruster" && p.Join.On == "port").Join.U);
        Assert.Equal(PartEdit.Done, w.Draft.Attach(bay, new("port", "base", U: sign * 600), "thruster", "M"));
        w.Tool = WorkshopTool.Slide;
        w.Update(new InputDevices(), Keys, true, false, .5f, Size, .016f);
        var from = w.Lines[1];
        var along = Vector2.Normalize(from - w.Hub);
        void Drag(int to)
        {
            float2 at = new(from.X, from.Y);
            w.HandlesAt(Size, 720, at);
            Assert.True(w.BeginHandle(at));
            for (int i = 0; i <= Math.Abs(to); i++) w.Adjust(new(from.X + Math.Sign(to) * i * along.X, from.Y + Math.Sign(to) * i * along.Y), true, false);
            w.Adjust(at, false, false);
        }
        Drag(25);
        if (w.Feedback == null)
        {
            w.History(false);
            Drag(-25);
        }
        Assert.Equal("1 symmetry copy stayed behind", w.Feedback);
        w.Update(new InputDevices(), Keys, true, false, .5f, Size, .016f);
        from = w.Lines[1];

        // A handle let go where it was taken says nothing, whatever the drag before it left behind.
        Drag(0);
        Assert.Null(w.Feedback);
    }

    [Fact]
    public void WarningsAreCountedByKindAndSteppedThrough()
    {
        var w = new PartWorkshop();
        Assert.Equal(PartEdit.Done, w.Draft.Delete(Array.FindIndex(w.Draft.Tree.Parts.ToArray(), p => p.Type == "tank")));
        var parts = w.Draft.Tree.Parts.ToArray();
        int[] dry = [.. Enumerable.Range(0, parts.Length).Where(i => parts[i].Type is "engine" or "thruster")];
        Assert.True(dry.Length > 2);
        for (int round = 0; round < 2; round++)
            foreach (int part in dry)
            {
                var (count, next) = w.WarningGroup(PartWarningKind.NoTank);
                Assert.Equal((dry.Length, part), (count, next));
                w.FocusWarning(next);
            }
        Assert.Equal((1, -1), w.WarningGroup(PartWarningKind.NoPower));
        Assert.Equal(0, w.WarningGroup(PartWarningKind.BareModule).Count);
    }

    [Fact]
    public void CardsAreDataAndCoverTheCatalogue()
    {
        var w = new PartWorkshop();
        Assert.Equal(("thrust", "kN/jet"), (w.Look.Cards["thruster"].Figure, w.Look.Cards["thruster"].Unit));
        var tail = w.Catalog.Parts.ToArray().First(p => p.Id == "tailCap");
        int fuel = Array.FindIndex(w.Look.Groups, g => g.Title == "Fuel");
        Assert.False(w.Look.Shows(tail, fuel, ""));
        Assert.True(w.Look.Shows(tail, fuel, "tail cap"));
        Assert.False((w.Look with { Cards = new(w.Look.Cards.Where(c => c.Key != "tailCap")) }).Covers(w.Catalog));
        Assert.False((w.Look with { Cards = new(w.Look.Cards) { ["tank"] = new("Tank", "thrust", "kN", "Fuel tank", "83A0A6") } }).Covers(w.Catalog));
        Assert.False((w.Look with { Cards = new(w.Look.Cards) { ["tank"] = new("Tank", "capacity", null, "Fuel tank", "83A0A6") } }).Valid());
        Assert.False((w.Look with { Cards = new(w.Look.Cards) { ["tank"] = new("Tank", "capacity", "t", "", "83A0A6") } }).Valid());
        Assert.False((w.Look with { Cards = new(w.Look.Cards) { ["tank"] = new("Tank", "capacity", "t", "Fuel tank", "BAD") } }).Valid());
        Assert.False((w.Look with { Groups = [.. w.Look.Groups.Select(g => g with { Tip = "" })] }).Valid());
        Assert.All(w.Look.Cards.Values, c =>
        {
            Assert.NotEmpty(c.TitleText);
            Assert.NotEmpty(c.DescriptionText);
        });
        Assert.All(w.Look.Groups, g =>
        {
            Assert.NotEmpty(g.Label);
            Assert.NotEmpty(g.NameText);
            Assert.NotEmpty(g.TipText);
        });
    }

    [Fact]
    public void TheShieldRowIsTheSumOfTheDraftsEmittersAndWhatTheShipWillHave()
    {
        var w = new PartWorkshop();
        w.Measure();
        Assert.Equal(0, w.Shield);

        var content = PartShipRig.Shipped;
        var parts = content.PartShip!.Tree.Parts.ToArray();
        Check(1500);
        var battery = Array.FindIndex(parts, p => p.Type == "battery");
        parts[battery] = parts[battery] with { Type = "shield" };
        Check(3000);
        var reactor = Array.FindIndex(parts, p => p.Type == "reactor");
        parts[reactor] = parts[reactor] with { Type = "shield" };
        Check(9000);

        void Check(double shield)
        {
            Assert.True(PartRules.TryCreate(w.Catalog, parts, out var tree, out var error), error);
            Assert.Equal(PartEdit.Done, w.Draft.Load(tree!));
            w.Measure();
            Assert.Equal(shield, w.Shield);
            // The figure the server flies the launched ship by: the row promises nothing else.
            Assert.True(PartRules.TryCreate(content.Parts, parts, out var same, out error), error);
            Assert.Equal(shield, HullDesign.OfParts("Shielded", HullClass.Ship, System.Numerics.Vector3.One, same!, content.Rules, content.ShipRules.Limits).Flight.ShieldCapacity);
        }
    }

    [Fact]
    public void RawOreIsListedLargestFirst()
    {
        var w = new PartWorkshop();
        w.Measure();
        Assert.Equal(["iron", "nickel", "titanium", "copper"], w.Ores.Select(ore => ore.Key));
        Assert.Equal(["IRON", "NICKEL", "TITANIUM", "COPPER"], w.OreLabels.Select(System.Text.Encoding.UTF8.GetString));
    }

    [Fact]
    public void ClosingTheWindowWaitsForASaveAndThenAsks()
    {
        var w = new PartWorkshop { Shown = true };
        Assert.Equal(PartEdit.Done, w.Draft.Delete(1));
        using var disk = new ManualResetEventSlim();
        w.Dialog = WorkshopDialog.Save;
        w.Save("Test", () => { disk.Wait(); return new(DesignSaveStatus.Failed, "Disk full"); });
        Assert.True(w.Close());
        Idle(w);
        Assert.Equal(WorkshopDialog.Save, w.Dialog);
        disk.Set();
        Until(w, () => !w.Saving);
        Assert.Equal(WorkshopDialog.Leave, w.Dialog);
        Assert.Equal("Disk full", w.Message);
        Assert.True(w.Quit);

        // Back ends the request with its question. Leaving later does not quit the game.
        w.Back();
        Assert.False(w.Quit);
        w.Leave();
        w.Discard();
        Assert.False(w.Shown);
        Assert.False(w.QuitNow);

        // A save that leaves nothing to ask about lets the game go.
        w.Shown = true;
        Assert.Equal(PartEdit.Done, w.Draft.Delete(1));
        disk.Reset();
        w.Dialog = WorkshopDialog.Save;
        w.Save("Test", () => { disk.Wait(); return new(DesignSaveStatus.Saved, ""); });
        Assert.True(w.Close());
        disk.Set();
        Until(w, () => !w.Saving);
        Assert.Equal(WorkshopDialog.None, w.Dialog);
        Assert.False(w.Dirty);
        Assert.True(w.QuitNow);
    }

    [Fact]
    public void AStuckDiskTrapsNobody()
    {
        var w = new PartWorkshop { Shown = true };
        Assert.Equal(PartEdit.Done, w.Draft.Delete(1));
        int count = w.Draft.Count;
        using var disk = new ManualResetEventSlim();
        using var done = new ManualResetEventSlim();
        w.Dialog = WorkshopDialog.Load;
        w.Read("Late", () => { disk.Wait(); done.Set(); return w.Example; });
        Idle(w);
        Assert.True(w.Reading);
        w.Back();
        Assert.Equal(WorkshopDialog.None, w.Dialog);
        disk.Set();
        done.Wait(TestContext.Current.CancellationToken);
        Thread.Sleep(50);
        Idle(w);
        Assert.Equal(count, w.Draft.Count);

        // A close request does not wait for a read, nor twice for a save.
        disk.Reset();
        w.Dialog = WorkshopDialog.Load;
        w.Read("Late", () => { disk.Wait(); return w.Example; });
        Assert.True(w.Close());
        Assert.Equal(WorkshopDialog.Leave, w.Dialog);
        Assert.False(w.Reading);
        w.Back();
        w.Dialog = WorkshopDialog.Save;
        w.Save("Test", () => { disk.Wait(); return new(DesignSaveStatus.Saved, ""); });
        Assert.True(w.Close());
        Assert.Equal(WorkshopDialog.Save, w.Dialog);
        Assert.True(w.Close());
        Assert.Equal(WorkshopDialog.Leave, w.Dialog);
        Assert.True(w.Quit);
        disk.Set();
    }

    private static void Idle(PartWorkshop w)
    {
        for (int i = 0; i < 3; i++) w.Update(new InputDevices(), Keys, true, false, .5f, Size, .016f);
    }

    private static void Until(PartWorkshop w, Func<bool> ended) => Assert.True(SpinWait.SpinUntil(() => { Idle(w); return ended(); }, 5000));

    [Fact]
    public async Task OnlyARegularFileIsRead()
    {
        if (OperatingSystem.IsWindows()) return;
        var w = new PartWorkshop();
        var root = Directory.CreateTempSubdirectory().FullName;
        using (var mkfifo = System.Diagnostics.Process.Start("mkfifo", [Path.Combine(root, "Pipe.json")]))
            await mkfifo.WaitForExitAsync(TestContext.Current.CancellationToken);
        var store = new PartStore(root, w.Catalog);
        var read = Task.Run(() => store.Read("Pipe.json"), TestContext.Current.CancellationToken);
        Assert.Same(read, await Task.WhenAny(read, Task.Delay(5000, TestContext.Current.CancellationToken)));
        Assert.Null(await read);
        Directory.Delete(root, true);
    }

    [Fact]
    public void ListedNamesAreSafeToShow()
    {
        if (OperatingSystem.IsWindows()) return;
        var w = new PartWorkshop();
        var root = Directory.CreateTempSubdirectory().FullName;
        File.WriteAllText(Path.Combine(root, "A ## B\n.json"), "");
        File.WriteAllText(Path.Combine(root, new string('x', 200) + ".json"), "");
        var files = new PartStore(root, w.Catalog).List();
        Assert.Equal(["A ## B?", new string('x', DesignFiles.MaxShownChars)], files.Select(f => f.Title));
        w.Rename(Path.GetFileNameWithoutExtension(files[1].File));
        Assert.Equal(32, w.Name.ToString().Length);
        Directory.Delete(root, true);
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
        var loaded = store.Read(Assert.Single(store.List()).File);
        Assert.NotNull(loaded);
        Assert.Equal(PartEdit.Done, w.Draft.Delete(1));
        int n = w.Draft.Count;
        w.Load(loaded);
        Assert.Equal(w.Example.Parts.Length, w.Draft.Count);
        w.History(false);
        Assert.Equal(n, w.Draft.Count);
    }
}
