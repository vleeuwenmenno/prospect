using System.Numerics;
using Brutal.GlfwApi;
using Brutal.Numerics;
using Prospect.Client.Input;
using Prospect.Client.Render;
using Prospect.Client.Ui;
using Prospect.Engine.IO;
using Prospect.Game.World;

namespace Prospect.Client.World;

internal enum WorkshopTool { Move, Slide, Rotate, Length, Select }
internal enum WorkshopDialog { None, Save, Load, Leave }

internal sealed partial class PartWorkshop
{
    internal readonly PartCatalog Catalog = PartShowcase.LoadCatalog();
    internal readonly WorkshopLook Look;
    internal readonly Screens.WorkshopPartSpec[] Specs;
    internal readonly WorkshopCamera Camera;
    internal ResearchRules? Research;
    internal ResearchState Unlocks;
    internal ResearchNode? Locked(PartDefinition part) => Research?.Locked(Unlocks, part);
    internal PartDraft Draft;
    internal readonly PartTree Example;
    internal PartTree Saved;
    internal WorkshopTool Tool;
    internal bool Shown, SnapAngles = true, Repeat, CardDrag, CardConsumed;
    private bool _radial, _typing;
    private int _copies = 1;
    internal bool Radial => Draft.HeldSymmetry == default ? _radial : Draft.HeldSymmetry.Radial != 0;
    internal int Copies => Draft.HeldSymmetry == default ? _copies : Radial ? Draft.HeldSymmetry.Radial : 2;
    internal int Hover = -1, Loose = -1;
    internal PartSnap Snap;
    internal PartEdit Result;
    internal string Search = "";
    internal int Group;
    internal float Scale = 1;
    internal Screens.HudRect Palette;
    private readonly PartFreeNode[] _nodes;
    private readonly PartMark[] _marks;
    private readonly ShipPartDraw[] _batch;
    private PartTree? _measured;
    internal double Full, Shield;
    internal KeyValuePair<string, double>[] Ores = [];
    internal byte[][] OreLabels = [];
    private bool _right, _pan;
    private float2 _press;
    internal int Selected => Draft.Selection.IndexOf(true);
    internal int RefusedCopies
    {
        get
        {
            int count = 0;
            for (int i = 1; i < Draft.GhostCount; i++) if (Draft.GhostResult(i) != PartEdit.Done) count++;
            return count;
        }
    }
    internal bool Dirty => Draft.Holding || Dragging || Draft.LooseCount > 0 || !Saved.Parts.SequenceEqual(Draft.Tree.Parts);
    private PartSymmetry Mode => _copies == 1 ? default : _radial ? new(Radial: _copies) : PartSymmetry.Mirror();

    internal PartWorkshop()
    {
        Look = WorkshopLook.Load(Catalog);
        MenuStays = !Look.Menu.CloseOnChoice;
        Specs = Screens.WorkshopPartSpec.BuildAll(Catalog, Look);
        if (!PartBytes.TryJson(Catalog, File.ReadAllBytes(AppPaths.Content("parts", "prospector.json")), out var tree, out var error))
            throw new InvalidDataException(error);
        Example = Saved = tree!;
        Draft = new(Example);
        Camera = new(Look);
        int max = Catalog.Limits.MaxParts;
        _nodes = new PartFreeNode[max * Catalog.Parts.ToArray().Max(p => p.Nodes.Length)];
        _marks = new PartMark[_nodes.Length + 1];
        _batch = new ShipPartDraw[max];
    }

    internal void Measure()
    {
        if (_measured == Draft.Tree) return;
        _measured = Draft.Tree;
        var sums = new PartMassSums(_measured);
        var alive = new ulong[(Draft.Count + 63) / 64];
        Array.Fill(alive, ulong.MaxValue);
        var fills = new double[sums.TankCount];
        Array.Fill(fills, 1d);
        Full = sums.Refresh(alive, fills).Mass;
        Shield = 0;
        foreach (ref readonly var part in _measured.Resolved)
            if (part.Definition.Role == "shield") Shield += part.Figure("shield");
        Ores = [.. Draft.Ores.OrderByDescending(ore => ore.Value).ThenBy(ore => ore.Key, StringComparer.Ordinal)];
        OreLabels = new byte[Ores.Length][];
        for (int i = 0; i < Ores.Length; i++) OreLabels[i] = System.Text.Encoding.UTF8.GetBytes(Ores[i].Key.ToUpperInvariant());
    }

    internal static readonly PartWarningKind[] WarningKinds = Enum.GetValues<PartWarningKind>();

    internal (int Count, int Next) WarningGroup(PartWarningKind kind)
    {
        int selected = Selected, count = 0, first = -1, next = -1;
        foreach (var warning in Draft.Warnings)
        {
            if (warning.Kind != kind) continue;
            if (count++ == 0) first = warning.Part;
            if (next < 0 && warning.Part > selected) next = warning.Part;
        }
        return (count, next < 0 ? first : next);
    }

    internal void FocusWarning(int part)
    {
        Select(part);
        Tool = WorkshopTool.Select;
        Camera.Frame = true;
    }

    // A fresh aim answers every frame. What the last action said stands beside it until it has been read.
    private float _remaining;
    internal string? Feedback { get; private set; }
    internal uint FeedbackInk { get; private set; }

    // What the session has to say about the edit the workshop is bound to: a refusal, in the bar like any other answer.
    internal void Say(string message, uint ink = Theme.Bad) => Tell(message, ink);

    private void Tell(string? message, uint ink = Theme.Bad)
    {
        Feedback = message;
        FeedbackInk = ink;
        _remaining = Look.FeedbackSeconds;
    }

    private void TellSkipped(string what)
    {
        int n = Draft.Skipped;
        Tell(n == 0 ? null : $"{n} symmetry {(n == 1 ? "copy" : "copies")} {what}", Theme.Accent);
    }

    internal static bool Fits(PartEdit result) => result is PartEdit.Done or PartEdit.Unchanged;

    internal static string Reason(PartEdit result) => result switch
    {
        PartEdit.Holding => "Empty your hand first",
        PartEdit.Empty or PartEdit.UnknownPart => "Select a branch first",
        PartEdit.Root => "Command root stays attached",
        PartEdit.WrongClass => "Size mismatch",
        PartEdit.WrongRole => "Not a variant of this part",
        PartEdit.BadLength => "Length outside range",
        PartEdit.BadRotation => "Joint cannot turn that way",
        PartEdit.Outside => "Outside mounting surface",
        PartEdit.Taken => "Joint occupied",
        PartEdit.BayFull => "Bay full",
        PartEdit.NeedsPlate => "Needs a seat plate",
        PartEdit.NeedsBay => "Needs a bay",
        PartEdit.Collides => "Parts overlap",
        PartEdit.Miss => "No joint here",
        PartEdit.Limit => "Ship limit reached",
        PartEdit.InvalidBranch => "Another joint of the branch would break",
        PartEdit.BadSymmetry => "No symmetry for this part",
        _ => "Incompatible joint"
    };

    internal void ResizeHeld(int steps)
    {
        Result = Draft.ResizeHeld(steps);
        Tell(Fits(Result) ? null : Reason(Result));
    }

    internal void Select(int index)
    {
        Draft.ClearSelection();
        if (index >= 0) Draft.Select(index);
    }

    internal bool Load(PartTree tree, bool saved = true)
    {
        if (Research?.Allows(Unlocks, tree) == false)
        {
            Message = "Research the locked parts first";
            return false;
        }
        Result = Draft.Load(tree);
        if (!Fits(Result)) return false;
        if (saved && !Bound) Saved = tree;
        Select(-1);
        Camera.Frame = true;
        Dialog = default;
        return true;
    }

    internal void Back()
    {
        // The options panel is the topmost thing there is: Escape closes it and nothing else.
        if (Menu.Close()) return;
        if (Dialog != default) CloseDialog();
        else if (Dragging || Draft.Holding) LetGo();
        else Leave();
    }

    // Escape in a text field only ends the typing, unless the field is a dialog's.
    internal void Escape(bool typing)
    {
        if (Dialog != default || !typing) Back();
    }

    internal void Leave()
    {
        if (Dirty) Dialog = WorkshopDialog.Leave;
        else Shown = false;
    }

    // An edit of a ship of parts (ShipEditor.Building) shows through the workshop: its draft is the edited hull's
    // tree, drawn where the hull is, and the bar gains the buttons that send it. The draft the player had in the
    // free-standing workshop is set aside meanwhile and comes back when the edit is over.
    internal bool Bound { get; private set; }

    // With Bound: the edit is of a ship just asked for from the drone, whose first apply launches it.
    internal bool Fresh { get; private set; }
    private PartDraft? _aside;
    private PartTree? _asideSaved;
    private string _asideName = "";

    internal void Bind(PartTree tree, string name, bool fresh)
    {
        if (!Bound)
        {
            _aside = Draft;
            _asideSaved = Saved;
            _asideName = Name.ToString();
        }

        LetGo();
        Draft = new(tree);
        Saved = tree;
        Bound = true;
        Fresh = fresh;
        Tool = WorkshopTool.Move;
        Hover = Loose = -1;
        Result = default;
        Feedback = null;
        Rename(name);
        Camera.Frame = true;
    }

    internal void Unbind()
    {
        if (!Bound) return;
        Bound = Fresh = false;
        LetGo();
        Draft = _aside ?? new(Example);
        Saved = _asideSaved ?? Example;
        // The workshop already bounded this name. Restore it without enumerating and rebuilding the string.
        Name.SetValue(_asideName);
        _aside = null;
        _asideSaved = null;
        Hover = Loose = -1;
        Result = default;
        Feedback = null;
    }

    internal void Reopen()
    {
        LetGo();
        Dialog = default;
        ScriptedHoverPart = null;
        QuitNow = _closing = false;
        Shown = true;
    }

    private void LetGo()
    {
        Draft.Cancel();
        Dragging = CardDrag = false;
        Result = default;
    }

    internal void Discard()
    {
        LetGo();
        Draft = new(Saved);
        Shown = false;
        QuitNow = Quit;
        Dialog = default;
    }

    internal void Hold(PartDefinition part, bool repeat)
    {
        if (Locked(part) is not null) return;
        Draft.Cancel();
        Tell(null);
        Result = Draft.Hold(part.Id, part.Size, part.Length?.MinSteps ?? 0);
        if (Draft.Holding) Draft.SetSymmetry(Mode);
        Repeat = repeat;
        Tool = WorkshopTool.Move;
    }

    // A grabbed group supplies its own mode only until the hand empties. Only an explicit change sticks.
    internal void Symmetry(bool switchMode, bool down = false)
    {
        int count = Copies;
        _radial = switchMode ? !Radial : Radial;
        if (switchMode) _copies = count == 1 ? 1 : 2;
        else
        {
            ReadOnlySpan<int> counts = _radial ? [1, 2, 3, 4, 6, 8] : [1, 2];
            _copies = counts[(counts.IndexOf(count) + (down ? -1 : 1) + counts.Length) % counts.Length];
        }
        if (Draft.Holding) Draft.SetSymmetry(Mode);
    }

    internal static readonly InputAction[] ToolKeys = [InputAction.WorkshopMove, InputAction.WorkshopSlide, InputAction.WorkshopRotate, InputAction.WorkshopLength, InputAction.WorkshopSelect];

    internal void Choose(WorkshopTool tool)
    {
        // The tools work on attached parts. What is in the hand is never thrown away for one.
        if (Draft.Holding) { Tell("Place or drop the part first"); return; }
        LetGo();
        Tool = tool;
    }

    internal void History(bool redo)
    {
        if (Draft.Holding || Dragging) { LetGo(); return; }
        if (redo) Draft.Redo(); else Draft.Undo();
        Result = default;
    }

    internal void Keys(ActionMap actions, InputDevices d, bool shift)
    {
        if (Dragging || Dialog != default) return;
        if (d.KeyDown(GlfwKey.LeftControl) || d.KeyDown(GlfwKey.RightControl))
        {
            if (d.KeyPressed(GlfwKey.Z)) History(shift);
            if (d.KeyPressed(GlfwKey.Y)) History(true);
            if (d.KeyPressed(GlfwKey.C))
            {
                Result = default;
                switch (Draft.Copy(Selected))
                {
                    case PartEdit.Done: Tell("Branch copied", Theme.Good); break;
                    case PartEdit.Root: Tell("Cannot copy the command root"); break;
                    default: Tell("Select a branch to copy"); break;
                }
            }
            if (d.KeyPressed(GlfwKey.V))
            {
                switch (Draft.Paste())
                {
                    case PartEdit.Done: Draft.SetSymmetry(Mode); Repeat = shift; Tell(null); break;
                    case PartEdit.Holding: Tell("Empty your hand before pasting"); break;
                    default: Tell("Copy a branch first"); break;
                }
            }
            if (d.KeyPressed(GlfwKey.A)) Draft.SelectType(Selected >= 0 ? Selected : Hover);
            return;
        }
        bool Key(InputAction a) => actions.Pressed(d, a, true);
        if (Key(InputAction.WorkshopFrame)) Camera.Frame = true;
        if (Key(InputAction.WorkshopSnap)) SnapAngles = !SnapAngles;
        if (Key(InputAction.WorkshopCount)) Symmetry(false, shift);
        for (int i = 0; i < ToolKeys.Length; i++)
            if (Key(ToolKeys[i])) Choose((WorkshopTool)i);
        if (Key(InputAction.WorkshopMode)) Symmetry(true);
        if (Key(InputAction.WorkshopDelete))
        {
            Result = Draft.Holding ? Draft.Discard() : Loose >= 0 ? Draft.DeleteLoose(Loose) : Draft.DeleteSelected();
            CardDrag = false;
        }
        if (!Draft.Holding) return;
        if (Key(InputAction.WorkshopFace)) Draft.CycleFace();
        int unit = shift ? Look.Fine : SnapAngles ? Look.Turn : 1;
        int Axis(InputAction a, InputAction b) => (Key(a) ? unit : 0) - (Key(b) ? unit : 0);
        Draft.HeldAngles = Key(InputAction.WorkshopReset) ? default : Draft.HeldAngles.Turned(
            Axis(InputAction.WorkshopPitchUp, InputAction.WorkshopPitchDown),
            Axis(InputAction.WorkshopYawRight, InputAction.WorkshopYawLeft),
            Axis(InputAction.WorkshopRollRight, InputAction.WorkshopRollLeft));
    }

    internal void Aim(Vector3 origin, Vector3 ray, float reach)
    {
        Draft.Pick(origin, ray, out var hull);
        Loose = Draft.PickLoose(origin, ray, out var piece) && piece.Distance < hull.Distance ? piece.Part : -1;
        Hover = Loose < 0 ? hull.Part : -1;
        // A module under a closed cover is not seen, so the pointer is on the bay that hides it.
        if (Hover >= 0 && PartCovers.Over(Draft.Tree, Hover) is >= 0 and var bay) Hover = bay;
        if (Draft.Holding)
        {
            Snap = Draft.Snap(origin, ray, reach, origin + ray * (Camera.Distance / Vector3.Dot(Camera.Forward, ray)), SnapAngles);
            Result = Snap.Result;
        }
    }

    internal void Click(bool alt, bool shift)
    {
        if (Draft.Holding)
        {
            if (Snap.Result == PartEdit.Miss && Hover < 0 && Loose < 0) { Result = Draft.Park(); return; }
            if (Snap.Result != PartEdit.Done) return;
            foreach (ref readonly var part in Draft.GhostParts())
                if (Locked(part.Definition) is not null)
                {
                    Tell("Research the locked parts first");
                    return;
                }
            var mode = Draft.HeldSymmetry;
            Result = Draft.Drop(Snap.Parent, Snap.Join);
            if (Fits(Result)) TellSkipped("did not fit");
            else Tell(Reason(Result));
            if (!Draft.Holding && Draft.Placed >= 0)
            {
                int placed = Draft.Placed;
                Select(placed);
                if ((Repeat || shift) && Draft.Copy(placed) == PartEdit.Done) { Draft.Paste(); Draft.SetSymmetry(mode); Repeat = true; }
            }
            return;
        }
        Result = default;
        Tell(null);
        // Shift repeats in the Move tool and adds in the Select tool. The others use it for fine steps.
        bool copy = alt || shift && Tool == WorkshopTool.Move;
        if (Loose >= 0) Result = Draft.TakeLoose(Loose);
        else if (Tool == WorkshopTool.Select && shift && !alt)
        {
            if (Hover >= 0) Draft.Select(Hover, !Draft.Selection[Hover]);
            return;
        }
        else if (Hover < 0 || (Tool != WorkshopTool.Move && !copy) || Hover == 0) { Select(Hover); return; }
        else if (copy)
        {
            Result = Draft.Copy(Hover);
            if (Result == PartEdit.Done) { Result = Draft.Paste(); Draft.SetSymmetry(Mode); }
        }
        else Result = Draft.Grab(Hover);
        Repeat = shift;
        if (Draft.Holding && Draft.HeldSymmetry == default) Draft.SetSymmetry(Mode);
    }

    internal bool InputEnabled(bool typing, ActionMap actions, InputDevices devices)
    {
        _typing = typing;
        return !actions.Pressed(devices, InputAction.Pause, true);
    }

    internal bool OverPanel { get; private set; }

    internal void Update(InputDevices d, ActionMap actions, bool enabled, bool over, float tangent, float2 screen, float dt)
    {
        Follow();
        if (_remaining > 0 && (_remaining -= dt) <= 0) Feedback = null;
        bool active = enabled && Dialog == default;
        bool shift = d.KeyDown(GlfwKey.LeftShift) || d.KeyDown(GlfwKey.RightShift);
        if (active && !_typing) Keys(actions, d, shift);
        OverPanel = !d.Muted && over || Dialog != default;
        if (Dragging) _right = _pan = false;
        if (active && CardDrag && d.RawMouseDown(GlfwMouseButton.Right)) { Back(); return; }
        if (Dragging && actions.Pressed(d, InputAction.Pause, true)) return;
        var pointer = d.MousePosition;
        bool closed = TrackMenu(d, pointer, dt);
        if (active && !Dragging && !over && d.MousePressed(GlfwMouseButton.Right)) { _press = pointer; _right = true; }
        if (active && !Dragging && !over && d.MousePressed(GlfwMouseButton.Middle)) _pan = true;
        _pan &= active && d.RawMouseDown(GlfwMouseButton.Middle);
        var delta = new Vector2(d.MouseDelta.X, d.MouseDelta.Y);
        Camera.Update(Draft.Bounds, Selected >= 0 ? Centre(Selected) : null, _right && active ? delta : default, _pan ? delta : default,
            active && !over ? d.Scroll : 0, tangent, screen.Y, dt);
        HandlesAt(screen, screen.Y / (2 * tangent), pointer);
        if (d.Muted) { Sample(tangent, screen); return; }
        float pixels = screen.Y / (2 * tangent);
        var ray = Vector3.Normalize(Camera.Forward + Camera.Right * ((pointer.X - screen.X / 2) / pixels) - Camera.Up * ((pointer.Y - screen.Y / 2) / pixels));
        if (OverPanel)
        {
            Hot = Hover = Loose = -1;
            Snap = default;
        }
        else Aim(Camera.Position, ray, Look.SnapPixels * Scale / pixels);
        if (_right && (!active || !d.RawMouseDown(GlfwMouseButton.Right)))
        {
            _right = false;
            var move = pointer - _press;
            if (active && !over && move.X * move.X + move.Y * move.Y < Look.DragPixels * Look.DragPixels * Scale * Scale)
            {
                if (Draft.Holding) Back();
                else if (Hover >= 0) OpenMenu(Hover, pointer);
            }
        }
        if (Dragging) { Adjust(pointer, active && d.RawMouseDown(GlfwMouseButton.Left), shift); return; }
        bool released = CardDrag && !d.RawMouseDown(GlfwMouseButton.Left);
        if (released)
        {
            CardDrag = false;
            if (Palette.Contains(pointer)) { Result = Draft.Discard(); return; }
        }
        if (!active || over || Dialog != default || closed) return;
        if (released || d.MousePressed(GlfwMouseButton.Left))
        {
            if (!Draft.Holding && BeginHandle(pointer)) return;
            Click(d.KeyDown(GlfwKey.LeftAlt) || d.KeyDown(GlfwKey.RightAlt), shift);
            if (Draft.Holding) Aim(Camera.Position, ray, Look.SnapPixels * Scale / pixels);
            else HandlesAt(screen, pixels, pointer);
        }
    }

    internal ReadOnlySpan<PartMark> Marks()
    {
        if (!Draft.Holding || OverPanel) return [];
        int n = Draft.FreeNodes(_nodes);
        for (int i = 0; i < n; i++)
        {
            ref var node = ref _nodes[i];
            var f = node.Frame;
            _marks[i] = new(node.Node.Kind, f.Origin.RelativeTo(default), f.X.RelativeTo(default), f.Y.RelativeTo(default),
                node.Part == Snap.Parent && node.Node.Id == Snap.Join.On);
        }
        var face = Draft.PointedFace;
        if (face.Node.Id != null && Snap.Parent == face.Part)
        {
            var f = face.Frame;
            _marks[n++] = new(PartJoin.Surface, f.Origin.RelativeTo(default), f.X.RelativeTo(default), f.Y.RelativeTo(default),
                true, face.Node.HalfU * .001f, face.Node.HalfV * .001f, Snap.Result != PartEdit.Done);
        }
        return _marks.AsSpan(0, n);
    }

    // The draft is drawn where the anchor is, turned as the turn says: the edited hull's own place and attitude when
    // the workshop is bound to an edit, so the ship is built where it floats.
    internal void Draw(ShipPartRenderer renderer, Double3 anchor, Quaternion turn, Double3 camera)
    {
        var tree = Draft.Tree;
        for (int i = 0; i < Draft.Count; i++) _batch[i] = ShipPartDraw.From(tree, i);
        renderer.Draw(_batch.AsSpan(0, Draft.Count), anchor, turn, camera, hovered: Hover, selection: Draft.Selection);
        for (int i = 0; i < Draft.LooseCount; i++)
            for (int j = 0; j < Draft.LooseMembers(i); j++)
                Branch(Draft.LooseInstances(i, j), Draft.LooseParts(i, j), Draft.LoosePoses(i, j), true, false);
        if (OverPanel) return;
        for (int i = 0; i < Draft.GhostCount; i++)
            Branch(Draft.GhostInstances(i), Draft.GhostParts(i), Draft.GhostPoses(i), false, Draft.GhostResult(i) != PartEdit.Done);
        // A held or parked bay keeps its cover closed over its modules, as it would on the ship.
        void Branch(ReadOnlySpan<PartInstance> placed, ReadOnlySpan<ResolvedPart> parts, ReadOnlySpan<PartPose> poses, bool loose, bool refused)
        {
            for (int i = 0; i < parts.Length; i++)
                _batch[i] = ShipPartDraw.From(parts[i], poses[i]) with { Covered = PartCovers.Over(placed, parts, i) >= 0 };
            renderer.Draw(_batch.AsSpan(0, parts.Length), anchor, turn, camera, ghost: true, refused: refused, loose: loose ? Look.LooseTint : null);
        }
    }
}
