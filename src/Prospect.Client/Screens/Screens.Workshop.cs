using System.Numerics;
using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using Prospect.Client.Designs;
using Prospect.Client.Input;
using Prospect.Client.Render;
using Prospect.Client.Ui;
using Prospect.Client.World;
using Prospect.Game.World;

namespace Prospect.Client.Screens;

internal sealed partial class ScreenHost
{
    private readonly ImInputString _workSearch = new(64);
    private readonly string[] _workKeys = new string[(int)InputAction.Count];
    private bool _workTip;
    private bool _palettePress;

    internal void OpenWorkshop(string? sample = null)
    {
        _sessionMenuOpen = false;
        var w = _app.World.OpenWorkshop();
        if (_app.Designs.Store is { } store) w.Store = new(Path.Combine(store.Root, "parts"), w.Catalog);
        if (sample != null) w.Setup(sample);
        _workSearch.SetValue(w.Search);
        if (w.Name.IsEmpty) w.Rename("Prospector");
        for (int i = 0; i < _workKeys.Length; i++)
        {
            var keys = _app.Actions.Bindings((InputAction)i);
            _workKeys[i] = keys.IsEmpty ? "–" : ActionGroupKeys.Short(keys[0].DisplayName);
        }
        _tips.Clear();
        if (!_workTip) { _tips.Fire(TipTriggers.WorkshopOpened); _workTip = true; }
    }

    private void DrawWorkshop(PartWorkshop w)
    {
        var screen = _ui.DisplaySize;
        float savedScale = Kit.Scale;
        // Keep enough logical width for the two rails and the ship even in a small 2x window.
        w.Scale = w.Look.PanelScale(screen.X, screen.Y, savedScale);
        _ui.SetPanelScale(w.Scale);
        var world = _app.World;
        var draw = ImGui.GetBackgroundDrawList();
        w.Measure();
        DrawPartMarks(draw, world, world.OwnDrawnPosition, Quaternion.Identity, w.Marks(), w.Draft.Dry.Center.RelativeTo(default), ShipPartLook.Current, w.Look.MarkScale);
        DrawHandles(w, draw);
        float gap = Kit.Px(8), bar = Kit.Px(w.Look.BarHeight);
        bool dialog = w.Dialog != default;
        if (dialog) ImGui.BeginDisabled();
        WorkshopBar(w, new(gap, gap, screen.X - gap, gap + bar));
        w.Palette = new(gap, bar + 2 * gap, gap + Kit.Px(w.Look.PaletteWidth), screen.Y - gap);
        WorkshopPalette(w, w.Palette);
        WorkshopFigures(w, new(screen.X - gap - Kit.Px(w.Look.StatsWidth), bar + 2 * gap, screen.X - gap, screen.Y - gap));
        if (dialog) ImGui.EndDisabled();
        if (w.Dialog != default) WorkshopFiles(w);
        if (BackPressed()) w.Escape(_ui.WantsTextInput);
        if (w.QuitNow)
        {
            w.QuitNow = false;
            _app.Quit();
        }
        _ui.SetPanelScale(savedScale);
        if (!w.Shown) { _tips.Withdraw(TipTriggers.WorkshopOpened); return; }
        PlanTip(world);
        DrawTip();
    }

    private static void DrawHandles(PartWorkshop w, ImDrawListPtr draw)
    {
        for (int axis = 0; axis < 3; axis++)
        {
            if ((w.Handles & (1 << axis)) == 0) continue;
            var ink = Kit.Color(w.Hot == axis ? Theme.Accent : axis == 0 ? Theme.Bad : axis == 1 ? Theme.Good : Theme.Info);
            var lines = w.Lines.AsSpan(axis * (PartWorkshop.Segments + 1), w.Tool == WorkshopTool.Rotate ? PartWorkshop.Segments + 1 : 2);
            for (int j = 1; j < lines.Length; j++)
            {
                float2 p = new(lines[j - 1].X, lines[j - 1].Y), q = new(lines[j].X, lines[j].Y);
                draw.AddLine(p, q, Kit.Color(Theme.Void), Kit.Px(5));
                draw.AddLine(p, q, ink, Kit.Px(2));
                if (lines.Length == 2) draw.AddCircleFilled(q, Kit.Px(w.Look.HandlePixels), ink);
            }
        }
    }

    private bool WorkButton(ReadOnlySpan<byte> label, float width, bool chosen = false, bool enabled = true)
        => EditorPalette.HandBack(EditorButton(label, label, new(width, Kit.Px(26)), enabled, false, chosen));

    private void WorkshopBar(PartWorkshop w, HudRect rect)
    {
        BeginEditorPanel("##workbar"u8, "##workbarbody"u8, rect);
        var d = w.Draft;
        var origin = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        float gap = Kit.Px(5), cell = (width - 9 * gap) / 10;
        for (int i = 0; i < PartWorkshop.ToolKeys.Length; i++)
        {
            var tool = (WorkshopTool)i;
            ReadOnlySpan<byte> name = tool switch { WorkshopTool.Select => "Select"u8, WorkshopTool.Rotate => "Rotate"u8, WorkshopTool.Length => "Length"u8, WorkshopTool.Slide => "Slide"u8, _ => "Move"u8 };
            if (WorkButton(Kit.F($"{Key(PartWorkshop.ToolKeys[i])}  {name}"), cell, w.Tool == tool)) w.Choose(tool);
            ImGui.SameLine(0, gap);
        }
        if (WorkButton("Undo"u8, cell, false, d.UndoDepth > 0 || d.Holding)) w.History(false);
        ImGui.SameLine(0, gap);
        if (WorkButton("Redo"u8, cell, false, d.RedoDepth > 0)) w.History(true);
        ImGui.SameLine(0, gap);
        if (WorkButton("Save"u8, cell, false, !d.Holding && w.Store != null)) w.Dialog = WorkshopDialog.Save;
        ImGui.SameLine(0, gap);
        if (WorkButton("Load"u8, cell, false, !d.Holding)) w.Dialog = WorkshopDialog.Load;
        ImGui.SameLine(0, gap);
        if (WorkButton("Leave"u8, cell)) w.Leave();
        ImGui.SetCursorScreenPos(origin + new float2(0, Kit.Px(34)));
        string Key(InputAction action) => _workKeys[(int)action];
        if (WorkButton(Kit.F($"{Key(InputAction.WorkshopSnap)}  {(w.SnapAngles ? "Snap" : "Free")}"), cell, w.SnapAngles)) w.SnapAngles = !w.SnapAngles;
        ImGui.SameLine(0, gap);
        if (WorkButton(Kit.F($"{Key(InputAction.WorkshopMode)}  {(w.Radial ? "Radial" : "Mirror")}"), cell, w.Copies > 1)) w.Symmetry(true);
        ImGui.SameLine(0, gap);
        if (WorkButton(Kit.F($"{Key(InputAction.WorkshopCount)}   ×{w.Copies}"), cell, w.Copies > 1)) w.Symmetry(false);
        ImGui.SameLine(0, gap);
        if (WorkButton(Kit.F($"{Key(InputAction.WorkshopFrame)}  Frame"), cell)) w.Camera.Frame = true;
        ImGui.SameLine(0, gap);
        var at = ImGui.GetCursorScreenPos();
        ReadOnlySpan<byte> status = d.Holding ? Kit.F($"HELD   {w.Look.Cards[d.GhostParts()[0].Definition.Id].Title}  {d.GhostParts()[0].Definition.Size}    {Key(InputAction.WorkshopFace)}  {d.HeldFace ?? "slot"}    {(w.Repeat ? "REPEAT" : "")}") :
            w.Selected >= 0 ? Kit.F($"SELECTED   {w.Look.Cards[d.Tree.Parts[w.Selected].Type].Title}  {d.Tree.Parts[w.Selected].Size}    ×{d.Selection.Count(true)}") : "EMPTY HAND"u8;
        Kit.Text(ImGui.GetWindowDrawList(), _ui.SansBold, Theme.FontSmall, at, Theme.Accent, status);
        uint tint = Theme.TextDim;
        ReadOnlySpan<byte> info;
        if (w.Feedback is { } feedback)
        {
            tint = w.FeedbackInk;
            info = Kit.F($"{feedback}");
        }
        else if (d.Holding && w.OverPanel) info = "Move over the ship to attach"u8;
        else if (d.Holding && w.Result == PartEdit.Miss && w.Hover < 0) info = "Click to park in space"u8;
        else if (!PartWorkshop.Fits(w.Result))
        {
            tint = Theme.Bad;
            info = Kit.F($"{PartWorkshop.Reason(w.Result)}");
        }
        else if (d.Holding)
        {
            int blocked = w.RefusedCopies;
            tint = blocked > 0 ? Theme.Accent : Theme.Good;
            info = blocked > 0 ? Kit.F($"Fits   /   {blocked} symmetry {(blocked == 1 ? "copy" : "copies")} blocked") : "Fits • click to attach"u8;
        }
        else if (w.Selected >= 0 && w.Handles == 0 && w.Tool is WorkshopTool.Length or WorkshopTool.Slide or WorkshopTool.Rotate)
            info = w.Tool switch
            {
                WorkshopTool.Length => "Choose a part with adjustable length"u8,
                WorkshopTool.Slide => "Choose a surface attachment"u8,
                _ => "Choose a stack or surface attachment"u8
            };
        else info = w.Tool switch
        {
            WorkshopTool.Move => "Click to move   /   Alt copies   /   Shift repeats"u8,
            WorkshopTool.Select => "Click to select   /   Shift adds or removes"u8,
            _ => w.Selected >= 0 ? "Drag a handle   /   Shift for fine steps"u8 : "Select a part and drag a handle"u8
        };
        Kit.Text(ImGui.GetWindowDrawList(), _ui.Sans, Theme.FontSmall, at + new float2(0, Kit.Px(16)), tint, info);
        EndEditorPanel();
    }

    internal static void WorkshopSearch(PartWorkshop w, ImInputString search)
    {
        if (ImGui.InputTextWithHint("##worksearch"u8, "Search parts"u8, search.Buffer, ImGuiInputTextFlags.NoUndoRedo))
        { search.EvaluateLength(); w.Search = search.ToString().Trim(); }
    }

    // The caret stays in the field while nothing else is used. Enter saves as the button does, and once more overwrites.
    internal static void WorkshopName(PartWorkshop w, float width)
    {
        if (!ImGui.IsAnyItemActive()) ImGui.SetKeyboardFocusHere();
        if (Kit.TextField("DESIGN NAME"u8, "##workname"u8, w.Name, width / Kit.Scale, ImGuiInputTextFlags.NoUndoRedo)) w.Save(w.Name.ToString());
    }

    // A row as wide as its panel, less the pixel its right border needs inside the clip.
    private static float RowWidth() => MathF.Floor(ImGui.GetContentRegionAvail().X) - 1;

    private void WorkshopPalette(PartWorkshop w, HudRect rect)
    {
        BeginEditorPanel("##workparts"u8, "##workcards"u8, rect);
        var width = RowWidth();
        var draw = ImGui.GetWindowDrawList();
        var d = w.Draft;
        var groups = w.Look.Groups;
        var gap = Kit.Px(4);
        float tab = (width - gap * (groups.Length - 1)) / groups.Length;
        for (int i = 0; i < groups.Length; i++)
        {
            ImGui.PushID(i);
            if (i > 0) ImGui.SameLine(0, gap);
            if (EditorButton("##tab"u8, [], new(tab, Kit.Px(34)), true, false, w.Group == i))
            { w.Group = i; w.Search = ""; _workSearch.SetValue(""); }
            EditorIcons.Draw(draw, groups[i].Symbol, (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) * .5f, Kit.Px(10), Kit.Color(w.Group == i ? Theme.Accent : Theme.TextDim), Kit.Px(2));
            ImGui.PopID();
        }
        Kit.Space(6);
        ImGui.SetNextItemWidth(width);
        WorkshopSearch(w, _workSearch);
        Kit.Space(6);
        Kit.Caption(w.Search.Length == 0 ? Kit.F($"{groups[w.Group].Title}") : "SEARCH RESULTS"u8, Theme.Accent);
        Kit.Space(6);
        ImGui.BeginChild("##catalog"u8, default, ImGuiChildFlags.None, ImGuiWindowFlags.NoBackground);
        width = RowWidth();
        var parts = w.Catalog.Parts;
        bool shift = _app.Devices.KeyDown(GlfwKey.LeftShift) || _app.Devices.KeyDown(GlfwKey.RightShift);
        bool any = false;
        for (int i = 0; i < parts.Length; i++)
        {
            var p = parts[i];
            var card = w.Look.Cards[p.Id];
            if (!w.Look.Shows(p, w.Group, w.Search)) continue;
            bool seen = false;
            for (int j = 0; j < i; j++) if (parts[j].Id == p.Id) seen = true;
            if (seen) continue;
            any = true;
            var start = ImGui.GetCursorScreenPos();
            var size = new float2(width, Kit.Px(w.Look.CardHeight));
            var end = start + size;
            draw = ImGui.GetWindowDrawList();
            Kit.ChamferFill(draw, start, end, Kit.Color(Theme.PanelRaised), Kit.Px(5));
            float x = end.X - gap;
            for (int j = parts.Length - 1; j >= i; j--)
            {
                var variant = parts[j];
                if (variant.Id != p.Id) continue;
                x -= Kit.Px(30);
                ImGui.SetCursorScreenPos(new(x, start.Y + gap));
                ImGui.PushID(j);
                bool chosen = d.Holding && d.GhostParts()[0].Definition == variant;
                var pressed = EditorButton("##class"u8, Kit.F($"{variant.Size}"), new(Kit.Px(30), Kit.Px(24)), true, false, chosen);
                Card(w, variant, pressed, shift);
                if (chosen || ImGui.IsItemHovered()) p = variant;
                ImGui.PopID();
                x -= gap;
            }
            ImGui.SetCursorScreenPos(start);
            ImGui.PushID(i);
            bool click = ImGui.InvisibleButton("##part"u8, new(x - start.X, size.Y));
            Card(w, p, click, shift);
            Kit.ChamferOutline(draw, start, end, Kit.Color(ImGui.IsItemHovered() ? Theme.Accent : Theme.Line), Kit.Px(5));
            Kit.Text(draw, _ui.SansBold, Theme.FontBody, start + new float2(Kit.Px(8), Kit.Px(7)), Theme.Text, Kit.F($"{card.Title}"));
            var mass = p.Figures["mass"];
            var steps = p.Length?.MinSteps ?? 0;
            var info = Kit.F($"{p.Variant}");
            if (card.Figure is { } stat)
            {
                var value = p.Figures[stat];
                info = Kit.F($"{stat} {value.Fixed + steps * value.PerStep:0.##} {card.Unit}");
            }
            Kit.ClippedText(draw, _ui.Mono, Theme.FontCaption, start + new float2(Kit.Px(8), Kit.Px(35)), Theme.TextDim, Kit.F($"{p.Size}  {mass.Fixed + steps * mass.PerStep:0.##} t   {info}"), width - Kit.Px(12));
            ImGui.PopID();
            ImGui.SetCursorScreenPos(new(start.X, end.Y + gap));
        }
        ImGui.Dummy(default);
        if (!any) Kit.Body("No matching parts"u8);
        ImGui.EndChild();
        if (w.Dialog != default) _palettePress = false;
        if (_palettePress && !_app.Devices.RawMouseDown(GlfwMouseButton.Left))
        {
            if (rect.Contains(_app.Devices.MousePosition) && d.Holding) d.Discard();
            _palettePress = false;
        }
        if (w.Dialog == default && d.Holding && !w.CardDrag && rect.Contains(_app.Devices.MousePosition) && ImGui.IsMouseClicked(ImGuiMouseButton.Left)) _palettePress = true;
        EndEditorPanel();
    }

    internal static void Card(PartWorkshop w, PartDefinition part, bool clicked, bool shift)
    {
        // ImGui keeps the originating item active through cancellation and may click it on release.
        if (ImGui.IsItemActivated()) w.CardConsumed = false;
        if (w.CardConsumed || w.Draft.Holding || w.Dialog != default || w.Dragging) return;
        if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left, w.Scale * w.Look.DragPixels))
        { w.Hold(part, shift); w.CardConsumed = w.CardDrag = true; }
        else if (EditorPalette.HandBack(clicked)) w.Hold(part, shift);
    }

    private void WorkshopFigures(PartWorkshop w, HudRect rect)
    {
        BeginEditorPanel("##workfigures"u8, "##workstats"u8, rect, scroll: true);
        var d = w.Draft;
        Kit.Caption("WORKSHOP"u8, Theme.Accent);
        Kit.Body("Part ships cannot fly yet"u8);
        Kit.Space(14);
        Kit.Caption("SHIP"u8, Theme.Info);
        var size = d.Bounds.Max - d.Bounds.Min;
        Kit.Body(Kit.F($"{d.Count} / {w.Catalog.Limits.MaxParts} parts"), Theme.Text);
        Kit.Body(Kit.F($"{size.X:0.#} × {size.Y:0.#} × {size.Z:0.#} m"));
        Kit.Body(Kit.F($"Dry     {d.Dry.Mass:0.##} t"));
        Kit.Body(Kit.F($"Full    {w.Full:0.##} t"));
        Kit.Body(Kit.F($"Fuel   {w.Full - d.Dry.Mass:0.##} t"));
        if (d.LooseCount > 0) Kit.Caption(Kit.F($"{d.LooseCount} loose • excluded"), Theme.Accent);
        Kit.Space(14);
        Kit.Caption("RAW ORE"u8, Theme.Info);
        foreach (var ore in w.Ores) Kit.Body(Kit.F($"{ore.Key}   {ore.Value:0.##} t"));
        Kit.Space(14);
        float width = RowWidth();
        Kit.Caption("HAND"u8, Theme.Info);
        if (d.Holding)
        {
            var a = d.HeldAngles;
            Kit.Body(Kit.F($"{a.X}°   {a.Y}°   {a.Z}°"));
            var held = d.GhostParts()[0];
            if (held.Definition.Length != null)
            {
                if (WorkButton("Shorter"u8, width * .46f)) w.ResizeHeld(held.Steps - 1);
                ImGui.SameLine();
                if (WorkButton("Longer"u8, width * .46f)) w.ResizeHeld(held.Steps + 1);
            }
        }
        string K(InputAction a) => _workKeys[(int)a];
        Kit.Caption(Kit.F($"{K(InputAction.WorkshopPitchUp)} {K(InputAction.WorkshopPitchDown)}  /  {K(InputAction.WorkshopYawLeft)} {K(InputAction.WorkshopYawRight)}  /  {K(InputAction.WorkshopRollLeft)} {K(InputAction.WorkshopRollRight)}    TURN"), Theme.TextDim);
        Kit.Caption(Kit.F($"Shift  Fine    {K(InputAction.WorkshopReset)}  Reset"), Theme.TextDim);
        Kit.Caption("Right drag  Orbit"u8, Theme.TextDim);
        Kit.Caption("Middle drag  Pan"u8, Theme.TextDim);
        Kit.Caption(d.Holding ? "Right click  Cancel"u8 : "Right click  Variants"u8, Theme.TextDim);
        Kit.Space(14);
        Kit.Caption("WARNINGS"u8, Theme.Accent);
        if (d.Warnings.IsEmpty) Kit.Body("None"u8);
        foreach (var kind in PartWorkshop.WarningKinds)
        {
            var (count, next) = w.WarningGroup(kind);
            if (count == 0) continue;
            var text = kind switch { PartWarningKind.NoEngine => "No engine", PartWarningKind.NoPower => "No reactor", PartWarningKind.NoTank => "Missing tank", PartWarningKind.EmptyBay => "Empty bay", _ => "Module needs bay" };
            if (next < 0) Kit.Body(Kit.F($"{text}"));
            else if (WorkButton(Kit.F($"{text}   ×{count}"), width, false, !d.Holding && !w.Dragging)) w.FocusWarning(next);
        }
        EndEditorPanel();
    }

    private void WorkshopFiles(PartWorkshop w)
    {
        var size = new float2(Kit.Px(360), Math.Min(_ui.DisplaySize.Y - Kit.Px(32), Kit.Px(w.Dialog == WorkshopDialog.Load ? 380 : 232)));
        var corner = (_ui.DisplaySize - size) * .5f;
        BeginEditorPanel("##workdialog"u8, "##workdialogbody"u8, new(corner.X, corner.Y, corner.X + size.X, corner.Y + size.Y), scroll: true);
        float width = RowWidth();
        if (WorkButton("Back"u8, Kit.Px(80))) w.Back();
        Kit.Space(8);
        if (w.Saving) Kit.Body("Saving…"u8);
        else if (w.Reading) Kit.Body("Reading…"u8);
        else
        {
            switch (w.Dialog)
            {
                case WorkshopDialog.Leave:
                    Kit.Heading(w.Quit ? "Discard changes and quit?"u8 : "Discard changes?"u8);
                    if (w.Draft.LooseCount > 0) Kit.Body("Loose parts will also be lost."u8);
                    Kit.Space(12);
                    if (Kit.Button("Discard"u8, ButtonKind.Primary, 160)) w.Discard();
                    break;
                case WorkshopDialog.Variants:
                    Kit.Caption("SWAP VARIANT"u8, Theme.Accent);
                    var current = w.Draft.Tree.Resolved[w.Selected].Definition;
                    bool any = false;
                    foreach (var option in w.Catalog.Parts)
                    {
                        if (option.Role != current.Role || option.Size != current.Size || option.Id == current.Id) continue;
                        any = true;
                        if (WorkButton(Kit.F($"{option.Variant}"), width)) { w.Result = w.Draft.ReplaceSelected(option.Id); w.Dialog = default; }
                    }
                    if (!any) Kit.Body(Kit.F($"Only {current.Variant} available"));
                    if (WorkButton("Select all of this type"u8, width)) { w.Draft.SelectType(w.Selected); w.Dialog = default; w.Tool = WorkshopTool.Select; }
                    break;
                case WorkshopDialog.Save:
                    WorkshopName(w, width);
                    Kit.Space(8);
                    bool taken = w.Taken != null && w.Name.ValueSpan.Trim((byte)' ').SequenceEqual(Kit.F($"{w.Taken}"));
                    if (taken) Kit.Body("That name is taken. Save again to overwrite it."u8, Theme.Accent);
                    if (WorkButton(taken ? "Overwrite"u8 : "Save design"u8, width)) w.Save(w.Name.ToString());
                    if (w.Draft.LooseCount > 0) Kit.Body("Loose parts are excluded."u8);
                    break;
                case WorkshopDialog.Load:
                    Kit.Heading("Load design"u8);
                    Kit.Caption("Ctrl+Z restores the previous ship"u8, Theme.TextDim);
                    Kit.Space(8);
                    if (WorkButton("Prospector   /   example"u8, width)) { w.Load(w.Example); w.Rename("Prospector"); }
                    foreach (var root in w.Catalog.Parts)
                        if (root.Role == "cockpit" && WorkButton(Kit.F($"New ship   /   {root.Size} cockpit"), width)
                          && PartRules.TryCreate(w.Catalog, [new(root.Id, root.Size)], out var fresh, out _))
                        {
                            w.Load(fresh!, saved: false);
                            w.Rename("Untitled");
                        }
                    if (w.Listing) Kit.Body("Reading folder…"u8);
                    else for (int i = 0; i < w.Files.Length; i++)
                    {
                        // A file may be called anything, so its name is drawn and never an item's id.
                        ImGui.PushID(i);
                        if (EditorPalette.HandBack(EditorButton("##file"u8, Kit.F($"{w.Files[i].Title}"), new(width, Kit.Px(26)), true))) w.Read(w.Files[i].File);
                        ImGui.PopID();
                    }
                    break;
            }
            if (w.Message.Length > 0) Kit.Body(Kit.F($"{w.Message}"), Theme.Bad);
        }
        EndEditorPanel();
    }
}
