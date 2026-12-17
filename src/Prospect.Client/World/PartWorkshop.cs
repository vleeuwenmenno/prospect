using System.Numerics;
using Brutal.GlfwApi;
using Brutal.Numerics;
using Prospect.Client.Input;
using Prospect.Client.Render;
using Prospect.Engine.IO;
using Prospect.Game.World;

namespace Prospect.Client.World;

internal enum WorkshopTool { Move, Slide, Rotate, Length, Select }
internal enum WorkshopDialog { None, Save, Load, Leave, Variants }

internal sealed partial class PartWorkshop
{
    internal readonly PartCatalog Catalog = PartShowcase.LoadCatalog();
    internal readonly WorkshopLook Look = WorkshopLook.Load();
    internal readonly WorkshopCamera Camera;
    internal PartDraft Draft;
    internal readonly PartTree Example;
    internal PartTree Saved;
    internal WorkshopTool Tool;
    internal WorkshopDialog Dialog;
    internal bool Shown, Quit, SnapAngles = true, Repeat, CardDrag, CardConsumed;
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
    internal double Full;
    internal KeyValuePair<string, double>[] Ores = [];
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
        if (!PartBytes.TryJson(Catalog, File.ReadAllBytes(AppPaths.Content("parts", "prospector.json")), out var tree, out var error))
            throw new InvalidDataException(error);
        Example = Saved = tree!;
        Draft = new(Example);
        Camera = new(Look);
        int max = Catalog.Limits.MaxParts;
        _nodes = new PartFreeNode[max * Catalog.Parts.ToArray().Max(p => p.Nodes.Length)];
        _marks = new PartMark[_nodes.Length];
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
        Ores = Draft.Ores.ToArray();
    }

    internal void Select(int index)
    {
        Draft.ClearSelection();
        if (index >= 0) Draft.Select(index);
    }

    internal void Load(PartTree tree)
    {
        Result = Draft.Load(tree);
        if (Result is not (PartEdit.Done or PartEdit.Unchanged)) return;
        Saved = tree;
        Select(-1);
        Camera.Frame = true;
        Dialog = default;
    }

    internal void Back()
    {
        if (Dialog != default) { Dialog = default; Quit = false; }
        else if (Dragging || Draft.Holding) { Draft.Cancel(); Dragging = CardDrag = false; Result = default; }
        else if (Dirty) Dialog = WorkshopDialog.Leave;
        else Shown = false;
    }

    internal void Discard()
    {
        Draft.Cancel();
        Draft = new(Saved);
        Shown = Dragging = CardDrag = false;
        Dialog = default;
    }

    internal void Hold(PartDefinition part, bool repeat)
    {
        Draft.Cancel();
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
        Draft.Cancel();
        CardDrag = false;
        Tool = tool;
        Result = default;
    }

    internal void History(bool redo)
    {
        if (Draft.Holding || Dragging) { Draft.Cancel(); Dragging = CardDrag = false; return; }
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
            if (d.KeyPressed(GlfwKey.C)) Result = Draft.Copy(Selected);
            if (d.KeyPressed(GlfwKey.V)) { Result = Draft.Paste(); if (Result == PartEdit.Done) { Draft.SetSymmetry(Mode); Repeat = shift; } }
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
        if (Draft.Holding)
        {
            Snap = Draft.Snap(origin, ray, reach, origin + ray * (Camera.Distance / Vector3.Dot(Camera.Forward, ray)));
            Result = Snap.Result;
        }
    }

    internal void Click(bool alt, bool shift)
    {
        if (Draft.Holding)
        {
            if (Snap.Result == PartEdit.Miss && Hover < 0 && Loose < 0) { Result = Draft.Park(); return; }
            if (Snap.Result != PartEdit.Done) return;
            Result = Draft.Drop(Snap.Parent, Snap.Join);
            if (!Draft.Holding && Draft.Placed >= 0)
            {
                int placed = Draft.Placed;
                Select(placed);
                if ((Repeat || shift) && Draft.Copy(placed) == PartEdit.Done) { Draft.Paste(); Draft.SetSymmetry(Mode); Repeat = true; }
            }
            return;
        }
        if (Loose >= 0) Result = Draft.TakeLoose(Loose);
        else if (Tool == WorkshopTool.Select && shift && !alt)
        {
            if (Hover >= 0) Draft.Select(Hover, !Draft.Selection[Hover]);
            return;
        }
        else if (Hover < 0 || (Tool != WorkshopTool.Move && !alt && !shift) || Hover == 0) { Select(Hover); return; }
        else if (alt || shift)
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
        bool active = enabled && Dialog == default;
        bool shift = d.KeyDown(GlfwKey.LeftShift) || d.KeyDown(GlfwKey.RightShift);
        if (active && !_typing) Keys(actions, d, shift);
        OverPanel = over || Dialog != default;
        if (Dragging) _right = _pan = false;
        if (active && CardDrag && d.RawMouseDown(GlfwMouseButton.Right)) { Back(); return; }
        if (Dragging && actions.Pressed(d, InputAction.Pause, true)) return;
        var pointer = d.MousePosition;
        if (active && !Dragging && !over && d.MousePressed(GlfwMouseButton.Right)) { _press = pointer; _right = true; }
        if (active && !Dragging && !over && d.MousePressed(GlfwMouseButton.Middle)) _pan = true;
        _pan &= active && d.RawMouseDown(GlfwMouseButton.Middle);
        var delta = new Vector2(d.MouseDelta.X, d.MouseDelta.Y);
        Camera.Update(Draft.Bounds, Selected >= 0 ? Centre(Selected) : null, _right && active ? delta : default, _pan ? delta : default,
            active && !over ? d.Scroll : 0, tangent, screen.Y, dt);
        HandlesAt(screen, screen.Y / (2 * tangent), pointer);
        if (d.Muted) { Sample(tangent, screen.Y); return; }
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
                else if (Hover >= 0) { Select(Hover); Dialog = WorkshopDialog.Variants; }
            }
        }
        if (Dragging) { Adjust(pointer, active && d.RawMouseDown(GlfwMouseButton.Left), shift); return; }
        bool released = CardDrag && !d.RawMouseDown(GlfwMouseButton.Left);
        if (released)
        {
            CardDrag = false;
            if (Palette.Contains(pointer)) { Result = Draft.Discard(); return; }
        }
        if (!active || over || Dialog != default) return;
        if (released || d.MousePressed(GlfwMouseButton.Left))
        {
            if (!Draft.Holding && BeginHandle(pointer)) return;
            Click(d.KeyDown(GlfwKey.LeftAlt) || d.KeyDown(GlfwKey.RightAlt), shift);
            if (Draft.Holding) Aim(Camera.Position, ray, Look.SnapPixels * Scale / pixels);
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
        return _marks.AsSpan(0, n);
    }

    internal void Draw(ShipPartRenderer renderer, Double3 anchor, Double3 camera)
    {
        var tree = Draft.Tree;
        for (int i = 0; i < Draft.Count; i++) _batch[i] = ShipPartDraw.From(tree, i);
        renderer.Draw(_batch.AsSpan(0, Draft.Count), anchor, Quaternion.Identity, camera, hovered: Hover, selection: Draft.Selection);
        for (int i = 0; i < Draft.LooseCount; i++)
            for (int j = 0; j < Draft.LooseMembers(i); j++)
                Branch(Draft.LooseParts(i, j), Draft.LoosePoses(i, j), true, false);
        if (OverPanel) return;
        for (int i = 0; i < Draft.GhostCount; i++)
            Branch(Draft.GhostParts(i), Draft.GhostPoses(i), false, Draft.GhostResult(i) != PartEdit.Done);
        void Branch(ReadOnlySpan<ResolvedPart> parts, ReadOnlySpan<PartPose> poses, bool loose, bool refused)
        {
            for (int i = 0; i < parts.Length; i++) _batch[i] = ShipPartDraw.From(parts[i], poses[i]);
            renderer.Draw(_batch.AsSpan(0, parts.Length), anchor, Quaternion.Identity, camera, ghost: true, refused: refused, loose: loose ? Look.LooseTint : null);
        }
    }
}
