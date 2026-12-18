using System.Numerics;
using System.Text;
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
    private byte[]? _workshopHints;
    private byte[]? _workshopHeldHints;
    private byte[]? _workshopTurnHint;
    private byte[]? _workshopResetHint;
    private bool _workTip;
    private bool _palettePress;

    private struct SizeChip
    {
        public float2 Min;
        public float2 Size;
        public int PartIndex;
        public bool Chosen;
        public bool Hot;
    }

    internal void OpenWorkshop(string? sample = null)
    {
        _sessionMenuOpen = false;
        var w = _app.World.OpenWorkshop();
        if (_app.Designs.Store is { } store) w.Store = new(Path.Combine(store.Root, "parts"), w.Catalog);
        if (sample != null) w.Setup(sample);
        _workSearch.SetValue(w.Search);
        if (w.Name.IsEmpty) w.Rename("Prospector");
        RefreshWorkshopKeys();
        _tips.Clear();
        if (!_workTip) { _tips.Fire(TipTriggers.WorkshopOpened); _workTip = true; }
    }

    private void RefreshWorkshopKeys()
    {
        for (int i = 0; i < _workKeys.Length; i++)
        {
            var keys = _app.Actions.Bindings((InputAction)i);
            _workKeys[i] = keys.IsEmpty ? "–" : ActionGroupKeys.Short(keys[0].DisplayName);
        }
        _workshopHints = null;
        _workshopHeldHints = null;
        _workshopTurnHint = null;
        _workshopResetHint = null;
    }

    private void EnsureWorkshopHints()
    {
        if (_workshopHints is not null) return;
        string K(InputAction action) => (_workKeys[(int)action] ?? "–").ToUpperInvariant();
        _workshopHints = Encoding.UTF8.GetBytes(
            $"RIGHT DRAG ORBIT   MIDDLE DRAG PAN   WHEEL ZOOM   {K(InputAction.WorkshopFrame)} FRAME   RIGHT CLICK VARIANTS   CTRL+C / CTRL+V COPY / PASTE   CTRL+Z UNDO   CTRL+Y REDO   {K(InputAction.WorkshopDelete)} REMOVE   ESC LEAVE");
        _workshopHeldHints = Encoding.UTF8.GetBytes(
            $"{K(InputAction.WorkshopPitchUp)}/{K(InputAction.WorkshopPitchDown)} {K(InputAction.WorkshopYawLeft)}/{K(InputAction.WorkshopYawRight)} {K(InputAction.WorkshopRollLeft)}/{K(InputAction.WorkshopRollRight)} TURN   SHIFT FINE   {K(InputAction.WorkshopReset)} RESET   {K(InputAction.WorkshopFace)} FACE   RIGHT CLICK CANCEL   RIGHT DRAG ORBIT   MIDDLE DRAG PAN   WHEEL ZOOM");
        _workshopTurnHint = Encoding.UTF8.GetBytes(
            $"{K(InputAction.WorkshopPitchUp)}/{K(InputAction.WorkshopPitchDown)} {K(InputAction.WorkshopYawLeft)}/{K(InputAction.WorkshopYawRight)} {K(InputAction.WorkshopRollLeft)}/{K(InputAction.WorkshopRollRight)}");
        _workshopResetHint = Encoding.UTF8.GetBytes($"SHIFT / {K(InputAction.WorkshopReset)}");
    }

    private void DrawWorkshop(PartWorkshop w)
    {
        EnsureWorkshopHints();
        var screen = _ui.DisplaySize;
        w.Scale = Kit.Scale;
        var world = _app.World;
        var draw = ImGui.GetBackgroundDrawList();
        w.Measure();
        DrawPartMarks(draw, world, world.OwnDrawnPosition, Quaternion.Identity, w.Marks(), w.Draft.Dry.Center.RelativeTo(default), ShipPartLook.Current, w.Look.MarkScale);
        DrawHandles(w, draw);
        var layout = EditorLayout.Of(screen, Kit.Scale);
        w.Palette = layout.Parts;
        bool dialog = w.Dialog != default;
        if (dialog) ImGui.BeginDisabled();
        WorkshopPalette(w, layout.Parts);
        WorkshopFigures(w, layout.Details);
        WorkshopBottomBar(w, layout.Bar);
        if (dialog) ImGui.EndDisabled();
        if (w.Dialog != default) WorkshopFiles(w);
        if (BackPressed()) w.Escape(_ui.WantsTextInput);
        if (w.QuitNow)
        {
            w.QuitNow = false;
            _app.Quit();
        }
        if (!w.Shown) { _tips.Withdraw(TipTriggers.WorkshopOpened); return; }
        PlanTip(world);
        DrawTip();
    }

    private static void DrawHandles(PartWorkshop w, ImDrawListPtr draw)
    {
        if (w.Handles == 0) return;
        float tip = Kit.Px(w.Look.HandlePixels);
        bool slide = w.Tool == WorkshopTool.Slide;
        bool rotate = w.Tool == WorkshopTool.Rotate;
        for (int axis = 0; axis < 3; axis++)
        {
            if ((w.Handles & (1 << axis)) == 0) continue;
            var ink = Kit.Color(w.Hot == axis ? Theme.Accent : axis == 0 ? Theme.Bad : axis == 1 ? Theme.Good : Theme.Info);
            var lines = w.Lines.AsSpan(axis * (PartWorkshop.Segments + 1), rotate ? PartWorkshop.Segments + 1 : 2);
            if (rotate)
            {
                for (int j = 1; j < lines.Length; j++)
                {
                    float2 p = new(lines[j - 1].X, lines[j - 1].Y), q = new(lines[j].X, lines[j].Y);
                    draw.AddLine(p, q, Kit.Color(Theme.Void), Kit.Px(5));
                    draw.AddLine(p, q, ink, Kit.Px(2));
                }
            }
            else
            {
                float2 p = new(lines[0].X, lines[0].Y), q = new(lines[1].X, lines[1].Y);
                float2 delta = q - p;
                float len = MathF.Sqrt(delta.X * delta.X + delta.Y * delta.Y);
                float2 dir = len > 1e-3f ? delta / len : new float2(1f, 0f);
                float2 a = slide ? p + dir * (tip * 0.5f) : p;
                float2 b = slide ? q - dir * (tip * 0.5f) : q;
                draw.AddLine(a, b, Kit.Color(Theme.Void), Kit.Px(5));
                draw.AddLine(a, b, ink, Kit.Px(2));
                if (slide)
                {
                    DrawHandleArrow(draw, p, -dir, ink, tip);
                    DrawHandleArrow(draw, q, dir, ink, tip);
                }
                else
                {
                    draw.AddCircleFilled(q, tip + Kit.Px(2), Kit.Color(Theme.Void));
                    draw.AddCircleFilled(q, tip, ink);
                }
            }
        }
        if (!rotate)
        {
            float2 hub = new(w.Hub.X, w.Hub.Y);
            draw.AddCircleFilled(hub, Kit.Px(4.5f), Kit.Color(Theme.Void));
            draw.AddCircleFilled(hub, Kit.Px(2.5f), Kit.Color(Theme.Text));
        }
    }

    private static void DrawHandleArrow(ImDrawListPtr draw, float2 tip, float2 dir, ImColor8 ink, float size)
    {
        float2 perp = new(-dir.Y, dir.X);
        float2 apex = tip + dir * (size * 0.45f);
        float2 back = tip - dir * (size * 1.05f);
        float2 left = back + perp * (size * 0.72f);
        float2 right = back - perp * (size * 0.72f);
        var outline = Kit.Color(Theme.Void);
        draw.AddTriangleFilled(apex, left, right, outline);
        draw.AddTriangle(apex, left, right, outline, Kit.Px(3));
        draw.AddTriangleFilled(apex, left, right, ink);
    }

    private bool WorkButton(ReadOnlySpan<byte> label, float width, bool chosen = false, bool enabled = true)
        => EditorPalette.HandBack(EditorButton(label, label, new(width, Kit.Px(26)), enabled, false, chosen));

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

    private void DrawWorkshopRail(PartWorkshop w, float2 origin, float height)
    {
        var draw = ImGui.GetWindowDrawList();
        var groups = w.Look.Groups;
        var size = new float2(Kit.Px(EditorLayout.RailWidth), EditorLayout.RailButtonHeight(height, groups.Length, Kit.Scale));
        var gap = Kit.Px(EditorLayout.RailButtonGap);
        var stroke = MathF.Max(1f, Kit.Px(1.25f));
        var radius = MathF.Floor(Math.Min(size.X, size.Y) * 0.3f);
        var y = 0f;
        var tipped = -1;
        var tipMin = default(float2);
        for (var i = 0; i < groups.Length; i++)
        {
            var min = origin + new float2(0, y);
            var chosen = w.Search.Length == 0 && w.Group == i;
            if (DrawRailButton(draw, i, min, size, groups[i].Symbol, radius, stroke, chosen, out var hot))
            {
                w.Group = i;
                w.Search = "";
                _workSearch.Clear();
            }

            if (hot)
            {
                tipped = i;
                tipMin = new float2(min.X + size.X + Kit.Px(6), min.Y);
            }

            y += size.Y + gap;
        }

        if (tipped < 0) return;
        DrawRailTooltip(tipMin, groups[tipped].NameText, groups[tipped].TipText);
    }

    private void WorkshopPalette(PartWorkshop w, in HudRect rect)
    {
        BeginEditorPanel("##workparts"u8, "##workcards"u8, rect);
        var origin = ImGui.GetCursorScreenPos();
        var whole = ImGui.GetContentRegionAvail();
        DrawWorkshopRail(w, origin, whole.Y);

        var railSpace = Kit.Px(EditorLayout.RailWidth + EditorLayout.RailGap);
        var btnH = Kit.Px(w.Look.ControlButtonHeight);
        var gap = Kit.Px(Theme.Space1);
        var space2 = Kit.Px(Theme.Space2);
        var captionH = Kit.Px(16);
        var footer = space2 + captionH + gap + btnH + gap + btnH
            + space2 + captionH + gap + btnH
            + space2 + captionH + gap + btnH;
        var header = Kit.Px(32) + space2 + captionH + gap;
        var cardHeight = Kit.Px(w.Look.CardHeight);
        var split = whole.Y - header - footer >= cardHeight;

        ImGui.SetCursorScreenPos(origin + new float2(railSpace, 0));
        ImGui.BeginChild("##workpartsmain"u8, new float2(Math.Max(1f, whole.X - railSpace), whole.Y), ImGuiChildFlags.None,
            ImGuiWindowFlags.NoBackground | (split ? ImGuiWindowFlags.NoScrollbar : ImGuiWindowFlags.None));
        var width = ImGui.GetContentRegionAvail().X;

        if (DrawEditorSearch("##worksearch"u8, _workSearch, width))
            w.Search = _workSearch.ToString().Trim();
        Kit.Space(Theme.Space2);

        var groups = w.Look.Groups;
        Kit.Caption(w.Search.Length > 0 ? "SEARCH RESULTS"u8 : (ReadOnlySpan<byte>)groups[w.Group].Label);
        Kit.Space(Theme.Space1);

        var listHeight = ImGui.GetContentRegionAvail().Y - footer;
        if (split)
            ImGui.BeginChild("##catalog"u8, new float2(width, Math.Max(1f, listHeight)), ImGuiChildFlags.None, ImGuiWindowFlags.NoBackground);
        var cardWidth = ImGui.GetContentRegionAvail().X;
        var parts = w.Catalog.Parts;
        bool shift = _app.Devices.KeyDown(GlfwKey.LeftShift) || _app.Devices.KeyDown(GlfwKey.RightShift);
        bool any = false;
        for (int i = 0; i < parts.Length; i++)
        {
            var p = parts[i];
            if (!w.Look.Shows(p, w.Group, w.Search)) continue;
            bool seen = false;
            for (int j = 0; j < i; j++) if (parts[j].Id == p.Id) seen = true;
            if (seen) continue;
            any = true;
            DrawWorkshopCard(w, parts, i, cardWidth, cardHeight, shift);
            Kit.Space(Theme.Space1);
        }

        if (!any)
            Paragraph(Theme.TextMute, w.Search.Length > 0 ? "No part matches the search."u8 : "No part on this tab."u8, cardWidth);
        if (split)
            ImGui.EndChild();

        DrawWorkshopControls(w, width, gap, btnH);
        ImGui.EndChild();

        var d = w.Draft;
        if (w.Dialog != default) _palettePress = false;
        if (_palettePress && !_app.Devices.RawMouseDown(GlfwMouseButton.Left))
        {
            if (rect.Contains(_app.Devices.MousePosition) && d.Holding) d.Discard();
            _palettePress = false;
        }
        if (w.Dialog == default && d.Holding && !w.CardDrag && rect.Contains(_app.Devices.MousePosition) && ImGui.IsMouseClicked(ImGuiMouseButton.Left)) _palettePress = true;
        EndEditorPanel();
    }

    private void DrawWorkshopCard(PartWorkshop w, ReadOnlySpan<PartDefinition> parts, int first, float cardWidth, float cardHeight, bool shift)
    {
        var d = w.Draft;
        var p = parts[first];
        var card = w.Look.Cards[p.Id];
        var start = ImGui.GetCursorScreenPos();
        var size = new float2(cardWidth, cardHeight);
        var draw = ImGui.GetWindowDrawList();
        var chipW = Kit.Px(w.Look.SizeChipWidth);
        var chipH = Kit.Px(w.Look.SizeChipHeight);
        var chipGap = Kit.Px(Theme.Space1);
        var chipY = start.Y + Kit.Px(4);
        var x = start.X + cardWidth - Kit.Px(6);
        Span<SizeChip> chips = stackalloc SizeChip[8];
        int chipCount = 0;
        bool anyChipHot = false;
        var shown = p;
        for (int j = parts.Length - 1; j >= first; j--)
        {
            var variant = parts[j];
            if (variant.Id != p.Id) continue;
            x -= chipW;
            var chipMin = new float2(x, chipY);
            ImGui.SetCursorScreenPos(chipMin);
            ImGui.PushID(j);
            var pressed = ImGui.InvisibleButton("##class"u8, new float2(chipW, chipH));
            var chipHot = ImGui.IsItemHovered();
            Card(w, variant, pressed, shift);
            ImGui.PopID();
            bool chosen = d.Holding && d.GhostParts()[0].Definition == variant;
            if (chosen || chipHot) shown = variant;
            anyChipHot |= chipHot;
            if (chipCount < chips.Length)
                chips[chipCount++] = new SizeChip { Min = chipMin, Size = new float2(chipW, chipH), PartIndex = j, Chosen = chosen, Hot = chipHot };
            x -= chipGap;
        }

        var chipLeft = x + chipGap;
        ImGui.SetCursorScreenPos(start);
        ImGui.PushID(first);
        var bodyClick = ImGui.InvisibleButton("##part"u8, new float2(Math.Max(1f, chipLeft - start.X), cardHeight));
        var bodyHot = ImGui.IsItemHovered();
        Card(w, shown, bodyClick, shift);
        ImGui.PopID();

        bool cardChosen = d.Holding && d.GhostParts()[0].Definition.Id == p.Id;
        DrawPartCardFrame(draw, start, size, cardChosen, bodyHot || anyChipHot, cardChosen, card.Swatch, w.Look.SwatchPixels);

        var chipChamfer = Kit.Px(3);
        for (int c = 0; c < chipCount; c++)
        {
            ref readonly var chip = ref chips[c];
            var max = chip.Min + chip.Size;
            Kit.ChamferFill(draw, chip.Min, max, Kit.Color(chip.Chosen || chip.Hot ? Theme.PanelRaised : Theme.Panel, chip.Chosen ? 0.95f : 0.75f), chipChamfer);
            Kit.ChamferOutline(draw, chip.Min, max, Kit.Color(chip.Chosen ? Theme.Accent : chip.Hot ? Theme.LineStrong : Theme.Line), chipChamfer);
            var label = Kit.F($"{parts[chip.PartIndex].Size}");
            var measured = Kit.Measure(_ui.SansMedium, Theme.FontCaption, label);
            var tone = chip.Chosen ? Theme.Accent : chip.Hot ? Theme.Text : Theme.TextMute;
            Kit.Text(draw, _ui.SansMedium, Theme.FontCaption, chip.Min + (chip.Size - measured) * 0.5f, tone, label);
        }

        var left = Kit.Px(26);
        var titleRoom = Math.Max(0f, chipLeft - (start.X + left) - Kit.Px(4));
        var fullRoom = Math.Max(0f, cardWidth - left - Kit.Px(6));
        Kit.ClippedText(draw, _ui.SansMedium, Theme.FontSmall, start + new float2(left, Kit.Px(4)), cardChosen ? Theme.Text : Theme.TextDim, card.TitleText, titleRoom);
        Kit.ClippedText(draw, _ui.Sans, Theme.FontCaption, start + new float2(left, Kit.Px(22)), Theme.TextMute, card.DescriptionText, fullRoom);

        var mass = shown.Figures["mass"];
        var steps = shown.Length?.MinSteps ?? 0;
        var massVal = mass.Fixed + steps * mass.PerStep;
        ReadOnlySpan<byte> figures;
        if (card.Figure is { } stat)
        {
            var value = shown.Figures[stat];
            var statVal = value.Fixed + steps * value.PerStep;
            figures = stat == "capacity"
                ? Kit.F($"{shown.Size}  {massVal:0.##} t   holds {statVal:0.##} {card.Unit}")
                : Kit.F($"{shown.Size}  {massVal:0.##} t   {statVal:0.##} {card.Unit}");
        }
        else if (shown.Length is { } len)
        {
            figures = Kit.F($"{shown.Size}  {massVal:0.##} t   {len.MinSteps * len.StepMm / 1000f:0.#}–{len.MaxSteps * len.StepMm / 1000f:0.#} m");
        }
        else
        {
            figures = Kit.F($"{shown.Size}  {massVal:0.##} t");
        }
        Kit.ClippedText(draw, _ui.Mono, Theme.FontCaption, start + new float2(left, Kit.Px(40)), Theme.TextDim, figures, fullRoom);
        ImGui.SetCursorScreenPos(new float2(start.X, start.Y + cardHeight));
        ImGui.Dummy(default);
    }

    private void DrawWorkshopControls(PartWorkshop w, float width, float gap, float buttonHeight)
    {
        string Key(InputAction action) => _workKeys[(int)action];
        Kit.Space(Theme.Space2);
        Kit.Caption("TOOL"u8);
        Kit.Space(Theme.Space1);
        var triple = EqualCell(width, 3, gap);
        for (int i = 0; i < 3; i++)
        {
            var tool = (WorkshopTool)i;
            var name = tool switch { WorkshopTool.Slide => "Slide"u8, WorkshopTool.Rotate => "Rotate"u8, _ => "Move"u8 };
            if (EditorRowButton(i, "##worktool"u8, Kit.F($"{Key(PartWorkshop.ToolKeys[i])} {name}"), triple, buttonHeight, gap, i > 0, true, w.Tool == tool))
                w.Choose(tool);
        }

        Kit.Space(Theme.Space1);
        var pair = EqualCell(width, 2, gap);
        for (int i = 3; i < PartWorkshop.ToolKeys.Length; i++)
        {
            var tool = (WorkshopTool)i;
            var name = tool == WorkshopTool.Length ? "Length"u8 : "Select"u8;
            if (EditorRowButton(i, "##worktool"u8, Kit.F($"{Key(PartWorkshop.ToolKeys[i])} {name}"), pair, buttonHeight, gap, i > 3, true, w.Tool == tool))
                w.Choose(tool);
        }

        Kit.Space(Theme.Space2);
        Kit.Caption("SYMMETRY"u8);
        Kit.Space(Theme.Space1);
        if (EditorRowButton(0, "##worksym"u8, Kit.F($"{Key(InputAction.WorkshopMode)} {(w.Radial ? "Radial" : "Mirror")}"), pair, buttonHeight, gap, false, true, w.Copies > 1))
            w.Symmetry(true);
        if (EditorRowButton(1, "##worksym"u8, Kit.F($"{Key(InputAction.WorkshopCount)} ×{w.Copies}"), pair, buttonHeight, gap, true, true, w.Copies > 1))
            w.Symmetry(false);

        Kit.Space(Theme.Space2);
        Kit.Caption("SNAP"u8);
        Kit.Space(Theme.Space1);
        if (EditorRowButton(0, "##worksnap"u8, Kit.F($"{Key(InputAction.WorkshopSnap)} {(w.SnapAngles ? "Snap" : "Free")}"), pair, buttonHeight, gap, false, true, w.SnapAngles))
            w.SnapAngles = !w.SnapAngles;
        if (EditorRowButton(1, "##worksnap"u8, Kit.F($"{Key(InputAction.WorkshopFrame)} Frame"), pair, buttonHeight, gap, true, true, false))
            w.Camera.Frame = true;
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

    private void WorkshopFigures(PartWorkshop w, in HudRect rect)
    {
        BeginEditorPanel("##workfigures"u8, "##workstats"u8, rect, scroll: true);
        var width = ImGui.GetContentRegionAvail().X;
        var d = w.Draft;
        var size = d.Bounds.Max - d.Bounds.Min;
        Kit.Caption("SHIP"u8, Theme.Accent);
        Kit.Space(Theme.Space1);
        StatRow("PARTS"u8, Kit.F($"{d.Count} / {w.Catalog.Limits.MaxParts}"), Theme.Text, width);
        StatRow("SIZE"u8, Kit.F($"{size.X:0.#} × {size.Y:0.#} × {size.Z:0.#} m"), Theme.Text, width);
        StatRow("DRY MASS"u8, Kit.F($"{d.Dry.Mass:0.##} t"), Theme.Text, width);
        StatRow("FULL MASS"u8, Kit.F($"{w.Full:0.##} t"), Theme.Text, width);
        StatRow("FUEL"u8, Kit.F($"{w.Full - d.Dry.Mass:0.##} t"), Theme.Text, width);
        if (d.LooseCount > 0)
            StatRow("LOOSE"u8, Kit.F($"{d.LooseCount} (excluded)"), Theme.Accent, width);
        Kit.Space(Theme.Space1);
        Paragraph(Theme.TextMute, "Part ships cannot fly yet."u8, width);

        Kit.Space(Theme.Space4);
        Kit.Caption("RAW ORE"u8, Theme.Accent);
        Kit.Space(Theme.Space1);
        for (int i = 0; i < w.Ores.Length; i++)
            StatRow(w.OreLabels[i], Kit.F($"{w.Ores[i].Value:0.##} t"), Theme.Text, width);

        Kit.Space(Theme.Space4);
        Kit.Caption("HAND"u8, Theme.Accent);
        Kit.Space(Theme.Space1);
        if (d.Holding)
        {
            var held = d.GhostParts()[0];
            var a = d.HeldAngles;
            StatRow("PART"u8, Kit.F($"{w.Look.Cards[held.Definition.Id].Title} ({held.Definition.Size})"), Theme.Accent, width);
            StatRow("FACE"u8, Kit.F($"{d.HeldFace ?? "slot"} ({_workKeys[(int)InputAction.WorkshopFace]})"), Theme.TextDim, width);
            StatRow("ANGLES"u8, Kit.F($"{a.X}° {a.Y}° {a.Z}°"), Theme.Text, width);
            if (w.Repeat) StatRow("REPEAT"u8, "ON"u8, Theme.Accent, width);
            StatRow("TURN"u8, _workshopTurnHint!, Theme.TextDim, width);
            StatRow("FINE / RESET"u8, _workshopResetHint!, Theme.TextDim, width);
            if (held.Definition.Length != null)
            {
                Kit.Space(Theme.Space1);
                var gap = Kit.Px(Theme.Space1);
                var pair = EqualCell(width, 2, gap);
                var btnH = Kit.Px(w.Look.ControlButtonHeight);
                if (EditorRowButton(0, "##shorter"u8, "Shorter"u8, pair, btnH, gap, false, true, false)) w.ResizeHeld(held.Steps - 1);
                if (EditorRowButton(1, "##longer"u8, "Longer"u8, pair, btnH, gap, true, true, false)) w.ResizeHeld(held.Steps + 1);
            }
        }
        else if (w.Selected >= 0)
        {
            var sel = d.Tree.Parts[w.Selected];
            var selCount = d.Selection.Count(true);
            StatRow("SELECTED"u8, selCount > 1 ? Kit.F($"{w.Look.Cards[sel.Type].Title} ×{selCount}") : Kit.F($"{w.Look.Cards[sel.Type].Title} ({sel.Size})"), SelectionBlue, width);
            if (d.Tree.Resolved[w.Selected].Definition.Length is { } len)
                StatRow("LENGTH"u8, Kit.F($"{sel.Steps * len.StepMm / 1000f:0.#} m"), Theme.Text, width);
        }
        else
        {
            StatRow("STATE"u8, "Empty"u8, Theme.TextDim, width);
        }

        Kit.Space(Theme.Space4);
        Kit.Caption("WARNINGS"u8, Theme.Accent);
        Kit.Space(Theme.Space1);
        if (d.Warnings.IsEmpty)
        {
            Paragraph(Theme.TextMute, "None."u8, width);
        }
        else
        {
            foreach (var kind in PartWorkshop.WarningKinds)
            {
                var (count, next) = w.WarningGroup(kind);
                if (count == 0) continue;
                var text = kind switch
                {
                    PartWarningKind.NoEngine => "No main engine: nothing pushes the ship forward."u8,
                    PartWarningKind.NoPower => "No reactor: nothing makes power."u8,
                    PartWarningKind.NoTank => count == 1 ? "Missing fuel tank for a fuelled part."u8 : Kit.F($"Missing fuel tank for {count} fuelled parts."),
                    PartWarningKind.EmptyBay => count == 1 ? "Empty service bay: no module fitted."u8 : Kit.F($"{count} empty service bays: no module fitted."),
                    _ => count == 1 ? "Module requires a service bay to run."u8 : Kit.F($"{count} modules require a service bay to run."),
                };
                Paragraph(Theme.Bad, text, width);
                if (next >= 0)
                {
                    Kit.Space(Theme.Space1);
                    ImGui.PushID((int)kind);
                    if (EditorPalette.HandBack(EditorButton("##warn"u8, count > 1 ? Kit.F($"Show next ({count})") : "Show part"u8,
                        new float2(width, Kit.Px(w.Look.ControlButtonHeight)), !d.Holding && !w.Dragging)))
                        w.FocusWarning(next);
                    ImGui.PopID();
                }

                Kit.Space(Theme.Space1);
            }
        }

        EndEditorPanel();
    }

    private void WorkshopBottomBar(PartWorkshop w, in HudRect rect)
    {
        BeginEditorPanel("##workbar"u8, "##workbarbody"u8, rect);
        var draw = ImGui.GetWindowDrawList();
        var origin = ImGui.GetCursorScreenPos();
        var inner = ImGui.GetContentRegionAvail();
        var gap = Kit.Px(EditorLayout.ButtonGap);
        var rawButtons = EditorLayout.WorkshopButtonsWidth(Kit.Scale);
        var fit = rawButtons > inner.X && rawButtons > 0 ? inner.X / rawButtons : 1f;
        var buttons = rawButtons * fit;
        var statusWidth = Math.Max(0f, inner.X - buttons - Kit.Px(Theme.Space3));

        var d = w.Draft;
        var status = WorkshopStatus(w, out var tone);
        var hints = d.Holding ? (ReadOnlySpan<byte>)_workshopHeldHints! : (ReadOnlySpan<byte>)_workshopHints!;
        DrawEditorBarLines(draw, origin, 0f, statusWidth, tone, status, hints);

        var height = Kit.Px(EditorLayout.ButtonHeight);
        var x = origin.X + inner.X - buttons;
        var y = origin.Y + MathF.Round((inner.Y - height) * 0.5f);
        var widths = EditorLayout.WorkshopButtonWidths;
        var buttonGap = MathF.Floor(gap * fit);
        ImGui.SetCursorScreenPos(new float2(x, y));
        if (EditorPalette.HandBack(EditorButton("##worksave"u8, "Save..."u8, new float2(MathF.Floor(Kit.Px(widths[0]) * fit), height), !d.Holding && w.Store != null)))
            w.Dialog = WorkshopDialog.Save;
        ImGui.SameLine(0, buttonGap);
        if (EditorPalette.HandBack(EditorButton("##workload"u8, "Load..."u8, new float2(MathF.Floor(Kit.Px(widths[1]) * fit), height), !d.Holding)))
            w.Dialog = WorkshopDialog.Load;
        ImGui.SameLine(0, buttonGap);
        if (EditorPalette.HandBack(EditorButton("##workundo"u8, "Undo"u8, new float2(MathF.Floor(Kit.Px(widths[2]) * fit), height), d.UndoDepth > 0 || d.Holding)))
            w.History(false);
        ImGui.SameLine(0, buttonGap);
        if (EditorPalette.HandBack(EditorButton("##workredo"u8, "Redo"u8, new float2(MathF.Floor(Kit.Px(widths[3]) * fit), height), d.RedoDepth > 0)))
            w.History(true);
        ImGui.SameLine(0, buttonGap);
        if (EditorPalette.HandBack(EditorButton("##workleave"u8, "Leave"u8, new float2(MathF.Floor(Kit.Px(widths[4]) * fit), height), true)))
            w.Leave();
        EndEditorPanel();
    }

    private ReadOnlySpan<byte> WorkshopStatus(PartWorkshop w, out uint tone)
    {
        var d = w.Draft;
        if (w.Feedback is { } feedback)
        {
            tone = w.FeedbackInk;
            if (d.Holding)
            {
                var held = d.GhostParts()[0].Definition;
                return Kit.F($"{w.Look.Cards[held.Id].Title} {held.Size} · {feedback}");
            }
            return Kit.F($"{feedback}");
        }

        if (d.Holding)
        {
            var held = d.GhostParts()[0].Definition;
            var title = w.Look.Cards[held.Id].Title;
            if (w.OverPanel)
            {
                tone = Theme.TextDim;
                return Kit.F($"{title} {held.Size} · Move over the ship to attach");
            }
            if (w.Result == PartEdit.Miss && w.Hover < 0)
            {
                tone = Theme.Info;
                return Kit.F($"{title} {held.Size} · Click to park in space");
            }
            if (!PartWorkshop.Fits(w.Result))
            {
                tone = Theme.Bad;
                return Kit.F($"{title} {held.Size} · {PartWorkshop.Reason(w.Result)}");
            }
            int blocked = w.RefusedCopies;
            if (blocked > 0)
            {
                tone = Theme.Accent;
                return Kit.F($"{title} {held.Size} · Fits · {blocked} symmetry {(blocked == 1 ? "copy" : "copies")} blocked");
            }
            tone = Theme.Good;
            return Kit.F($"{title} {held.Size} · Fits · click to attach");
        }

        if (w.Selected >= 0)
        {
            var part = d.Tree.Parts[w.Selected];
            var title = w.Look.Cards[part.Type].Title;
            if (w.Handles == 0 && w.Tool is WorkshopTool.Slide or WorkshopTool.Rotate or WorkshopTool.Length)
            {
                tone = Theme.Accent;
                return w.Tool switch
                {
                    WorkshopTool.Slide => Kit.F($"{title} {part.Size} · Slide: select a part mounted on a surface"),
                    WorkshopTool.Length => Kit.F($"{title} {part.Size} · Length: select a part with adjustable length"),
                    _ => Kit.F($"{title} {part.Size} · Rotate: select a stack or surface attachment"),
                };
            }

            tone = Theme.Text;
            return w.Tool switch
            {
                WorkshopTool.Slide => Kit.F($"{title} {part.Size} · Drag a handle to slide along the surface"),
                WorkshopTool.Rotate => Kit.F($"{title} {part.Size} · Drag a ring to rotate · Shift for fine steps"),
                WorkshopTool.Length => Kit.F($"{title} {part.Size} · Drag the handle to change length"),
                WorkshopTool.Select => Kit.F($"{title} {part.Size} (×{d.Selection.Count(true)}) · Click to select · Shift adds or removes"),
                _ => Kit.F($"{title} {part.Size} · Click a branch to move · Alt copies · Shift repeats"),
            };
        }

        tone = Theme.TextDim;
        return w.Tool switch
        {
            WorkshopTool.Slide => "Slide: select a part mounted on a surface"u8,
            WorkshopTool.Rotate => "Rotate: select a stack or surface attachment"u8,
            WorkshopTool.Length => "Length: select a part with adjustable length"u8,
            WorkshopTool.Select => "Click a part to select · Shift adds or removes"u8,
            _ => "Drag a part onto the ship · Click a branch to move · Alt copies"u8,
        };
    }

    private void WorkshopFiles(PartWorkshop w)
    {
        var display = _ui.DisplaySize;
        var margin = Kit.Px(FloatingWindow.Margin);
        var top = HudLayout.TopBarBottom(Kit.Scale) + margin;
        var width = Math.Min(Kit.Px(w.Look.DialogWidth), Math.Max(0f, display.X - margin * 2));
        var wantHeight = w.Dialog == WorkshopDialog.Load ? w.Look.LoadDialogHeight : w.Look.SmallDialogHeight;
        var height = Math.Min(Kit.Px(wantHeight), Math.Max(0f, display.Y - top - margin));
        var left = MathF.Round((display.X - width) * 0.5f);
        var y = Math.Max(top, MathF.Round(display.Y * 0.45f - height * 0.5f));
        BeginRoot("##workdialog"u8, ImGuiWindowFlags.NoScrollbar);
        ImGui.Internal.BringWindowToDisplayFront(ImGui.Internal.GetCurrentWindow());
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(new float2(0f, HudLayout.TopBarBottom(Kit.Scale)), display, Kit.Opaque(Theme.Void, 0.55f));
        var min = new float2(left, y);
        var panelSize = new float2(width, height);
        Kit.PanelFrame(draw, min, min + panelSize);
        var pad = Kit.Px(EditorLayout.Pad);
        ImGui.SetCursorScreenPos(min + new float2(pad, pad));
        ImGui.BeginChild("##workdialogbody"u8, panelSize - new float2(pad * 2, pad * 2), ImGuiChildFlags.None, ImGuiWindowFlags.NoBackground);
        float innerWidth = RowWidth();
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
                        if (WorkButton(Kit.F($"{option.Variant}"), innerWidth)) { w.Result = w.Draft.ReplaceSelected(option.Id); w.Dialog = default; }
                    }
                    if (!any) Kit.Body(Kit.F($"Only {current.Variant} available"));
                    if (WorkButton("Select all of this type"u8, innerWidth)) { w.Draft.SelectType(w.Selected); w.Dialog = default; w.Tool = WorkshopTool.Select; }
                    break;
                case WorkshopDialog.Save:
                    WorkshopName(w, innerWidth);
                    Kit.Space(8);
                    bool taken = w.Taken != null && w.Name.ValueSpan.Trim((byte)' ').SequenceEqual(Kit.F($"{w.Taken}"));
                    if (taken) Kit.Body("That name is taken. Save again to overwrite it."u8, Theme.Accent);
                    if (WorkButton(taken ? "Overwrite"u8 : "Save design"u8, innerWidth)) w.Save(w.Name.ToString());
                    if (w.Draft.LooseCount > 0) Kit.Body("Loose parts are excluded."u8);
                    break;
                case WorkshopDialog.Load:
                    Kit.Heading("Load design"u8);
                    Kit.Caption("Ctrl+Z restores the previous ship"u8, Theme.TextDim);
                    Kit.Space(8);
                    if (WorkButton("Prospector   /   example"u8, innerWidth)) { w.Load(w.Example); w.Rename("Prospector"); }
                    foreach (var root in w.Catalog.Parts)
                        if (root.Role == "cockpit" && WorkButton(Kit.F($"New ship   /   {root.Size} cockpit"), innerWidth)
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
                        if (EditorPalette.HandBack(EditorButton("##file"u8, Kit.F($"{w.Files[i].Title}"), new(innerWidth, Kit.Px(26)), true))) w.Read(w.Files[i].File);
                        ImGui.PopID();
                    }
                    break;
            }
            if (w.Message.Length > 0) Kit.Body(Kit.F($"{w.Message}"), Theme.Bad);
        }
        ImGui.EndChild();
        EndRoot();
    }
}
