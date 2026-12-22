using System.Numerics;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using Prospect.Client.Input;
using Prospect.Client.Ui;
using Prospect.Client.World;
using Prospect.Game.Client;
using Prospect.Game.Protocol;
using Prospect.Game.World;

namespace Prospect.Client.Screens;

internal sealed partial class ScreenHost
{
    private const ImGuiWindowFlags EditorPanelFlags = RootFlags | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav;

    /// <summary>Seconds a commit the server turned down stays explained in the bar.</summary>
    private const float RefusalSeconds = 8f;

    /// <summary>The colour of what is selected in the workshop.</summary>
    internal const uint SelectionBlue = 0x4D8DFF;

    private bool _editorHandled;
    private string? _editorKey;

    /// <summary>True when the editor's key or Escape was used this frame; the world and the menu then leave it alone.</summary>
    public bool EditorHandled => _editorHandled;

    /// <summary>The editor key as the bindings name it, for the interface's sentences.</summary>
    private string EditorKey
    {
        get
        {
            if (_editorKey is null)
            {
                var bindings = _app.Actions.Bindings(InputAction.ToggleEditor);
                _editorKey = bindings.IsEmpty ? "the editor key (unbound)" : bindings[0].DisplayName.ToUpperInvariant();
            }

            return _editorKey;
        }
    }

    /// <summary>
    /// The editor's key opens a request to edit the flown ship, or cancels the edit at any stage; Escape cancels
    /// too. In the escape drone the plain key opens the New ship dialog and Ctrl with it edits the drone
    /// (<see cref="NewShipDialog.HandleKeys"/>). Read before flight, and only with nothing else open: the menu, the
    /// map, a data sheet, Controls or the social workspace keep their own keys, and a text field keeps its letters.
    /// </summary>
    public void HandleEditorShortcut(bool active, SessionSnapshot? snapshot, PlayerInputBridge? bridge)
    {
        _editorHandled = false;
        // Escape that closed a tip was the tip's.
        if (!active || _tipBack || _screen != Screen.Session || snapshot is not { OwnHull: >= 0 } || bridge is null)
            return;
        if (_controlsHandled || _controlsOpen || _sessionMenuOpen || _mapOpen || SocialSurfaceOpen || _socialHandled)
            return;
        _editorHandled = _newShip.HandleKeys(_app.Actions, _app.Devices, snapshot, _app.World.Editor, bridge, _tips, _newShipName, _ui.WantsTextInput, _ui.PointerOverInterface);
    }

    private readonly EditorNoticeTracker _editorNotices = new();

    /// <summary>The sentence for a refused or ended edit; the tracker asks for it only when it posts.</summary>
    private ReadOnlySpan<byte> RefusalSentence(EditorReason reason, int wait) => ReasonText(reason, wait);

    private readonly WorkshopMenuPanel _workshopMenu;

    private static void BeginEditorPanel(ImString window, ImString body, in HudRect rect, bool frame = true, bool scroll = false)
    {
        var min = new float2(rect.Left, rect.Top);
        var size = new float2(rect.Width, rect.Height);
        ImGui.SetNextWindowPos(min);
        ImGui.SetNextWindowSize(size);
        ImGui.Begin(window, EditorPanelFlags);
        if (frame)
            Kit.PanelFrame(ImGui.GetWindowDrawList(), min, min + size);
        var pad = Kit.Px(EditorLayout.Pad);
        ImGui.SetCursorScreenPos(min + new float2(pad, pad));
        ImGui.BeginChild(body, size - new float2(pad * 2, pad * 2), ImGuiChildFlags.None, ImGuiWindowFlags.NoBackground | (scroll ? 0 : ImGuiWindowFlags.NoScrollbar));
    }

    private static void EndEditorPanel()
    {
        ImGui.EndChild();
        ImGui.End();
    }

    /// <summary>The search field at the top of an editor's part list, accented while focused. True when text changed.</summary>
    private bool DrawEditorSearch(ImString id, ImInputString search, float width)
    {
        ImGui.SetNextItemWidth(width);
        ImGui.PushFont(_ui.Sans, Theme.FontSmall);
        var changed = ImGui.InputTextWithHint(id, "Search parts"u8, search.Buffer, ImGuiInputTextFlags.NoUndoRedo);
        if (changed)
            search.EvaluateLength();
        ImGui.PopFont();
        if (ImGui.IsItemActive())
            ImGui.GetWindowDrawList().AddRect(ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), Kit.Color(Theme.Accent));
        return changed;
    }

    /// <summary>One icon button on the left category rail, with its accent bar when chosen. True when pressed.</summary>
    private bool DrawRailButton(ImDrawListPtr draw, int id, float2 min, float2 size, EditorIcon glyph, float radius, float stroke, bool chosen, out bool hot)
    {
        var max = min + size;
        ImGui.SetCursorScreenPos(min);
        ImGui.PushID(id);
        var pressed = ImGui.InvisibleButton("##category"u8, size);
        hot = ImGui.IsItemHovered();
        ImGui.PopID();
        Kit.ChamferFill(draw, min, max, Kit.Color(chosen || hot ? Theme.PanelRaised : Theme.Panel, chosen ? 0.95f : 0.8f), Kit.Px(5));
        Kit.ChamferOutline(draw, min, max, Kit.Color(chosen ? Theme.Accent : hot ? Theme.LineStrong : Theme.Line), Kit.Px(5));
        if (chosen)
            draw.AddRectFilled(min + new float2(0, Kit.Px(4)), min + new float2(Kit.Px(2), size.Y - Kit.Px(4)), Kit.Color(Theme.Accent));
        var tone = chosen ? Theme.Accent : hot ? Theme.AccentBright : Theme.TextDim;
        EditorIcons.Draw(draw, glyph, new float2(MathF.Floor((min.X + max.X) * 0.5f) + 0.5f, MathF.Floor((min.Y + max.Y) * 0.5f) + 0.5f), radius, Kit.Color(tone), stroke);
        return HandBack(pressed);
    }

    /// <summary>The tooltip beside a hovered category rail button, clamped inside the window.</summary>
    private void DrawRailTooltip(float2 tipMin, ReadOnlySpan<byte> nameText, ReadOnlySpan<byte> tipText)
    {
        var fore = ImGui.GetForegroundDrawList();
        var title = Kit.Measure(_ui.SansMedium, Theme.FontSmall, nameText);
        var line = Kit.Measure(_ui.Sans, Theme.FontCaption, tipText);
        var pad = Kit.Px(Theme.Space2);
        var box = new float2(MathF.Ceiling(Math.Max(title.X, line.X)) + pad * 2, pad * 2 + Kit.Px(20) + Kit.Px(16));
        tipMin.X = Math.Min(tipMin.X, Math.Max(0f, _ui.DisplaySize.X - box.X - Kit.Px(6)));
        tipMin.Y = Math.Min(tipMin.Y, Math.Max(0f, _ui.DisplaySize.Y - box.Y - Kit.Px(6)));
        Kit.PanelFrame(fore, tipMin, tipMin + box);
        Kit.Text(fore, _ui.SansMedium, Theme.FontSmall, tipMin + new float2(pad, pad), Theme.Text, nameText);
        Kit.Text(fore, _ui.Sans, Theme.FontCaption, tipMin + new float2(pad, pad + Kit.Px(20)), Theme.TextDim, tipText);
    }

    /// <summary>The width of each button in an equal-width row.</summary>
    private static float EqualCell(float width, int count, float gap) =>
        MathF.Floor((width - (count - 1) * gap) / count);

    /// <summary>One button of an equal-width toggle row, handing keyboard focus back to the world on click.</summary>
    private bool EditorRowButton(int id, ImString key, ReadOnlySpan<byte> label, float width, float height, float gap, bool sameLine, bool enabled, bool chosen)
    {
        if (sameLine)
            ImGui.SameLine(0, gap);
        ImGui.PushID(id);
        var pressed = HandBack(EditorButton(key, label, new float2(width, height), enabled, false, chosen));
        ImGui.PopID();
        return pressed;
    }

    /// <summary>A part card's chamfered frame and colour swatch, shared by both editors.</summary>
    private static void DrawPartCardFrame(ImDrawListPtr draw, float2 at, float2 size, bool chosen, bool hot, bool accent, uint swatchRgb, float swatchPixels = 10f)
    {
        var max = at + size;
        Kit.ChamferFill(draw, at, max, Kit.Color(chosen || hot ? Theme.PanelRaised : Theme.Panel, chosen ? 0.95f : 0.8f), Kit.Px(5));
        Kit.ChamferOutline(draw, at, max, Kit.Color(accent ? Theme.Accent : hot ? Theme.LineStrong : Theme.Line), Kit.Px(5));
        var swatch = at + new float2(Kit.Px(8), Kit.Px(9));
        draw.AddRectFilled(swatch, swatch + new float2(Kit.Px(swatchPixels), Kit.Px(swatchPixels)), Kit.Color(swatchRgb));
    }

    /// <summary>The two lines at the left of a bottom editor bar: status on top, key hints beneath.</summary>
    private void DrawEditorBarLines(ImDrawListPtr draw, float2 origin, float left, float width, uint tone, ReadOnlySpan<byte> status, ReadOnlySpan<byte> hints)
    {
        Kit.ClippedText(draw, _ui.SansMedium, Theme.FontSmall, origin + new float2(left, Kit.Px(2)), tone, status, Math.Max(0f, width - left));
        Kit.ClippedText(draw, _ui.Sans, Theme.FontCaption, origin + new float2(0, Kit.Px(24)), Theme.TextMute, hints, width);
    }

    /// <summary>A checkbox cell: a square that is filled and ticked when on, and its label. True when pressed.</summary>
    private bool EditorCheckbox(ImString id, ReadOnlySpan<byte> label, float2 size, bool enabled, bool on)
    {
        var draw = ImGui.GetWindowDrawList();
        var position = ImGui.GetCursorScreenPos();
        if (!enabled)
            ImGui.BeginDisabled();
        var pressed = ImGui.InvisibleButton(id, size);
        var hot = enabled && ImGui.IsItemHovered();
        if (!enabled)
            ImGui.EndDisabled();
        var chamfer = Kit.Px(5);
        Kit.ChamferFill(draw, position, position + size, Kit.Color(hot ? Theme.PanelRaised : Theme.Panel), chamfer);
        Kit.ChamferOutline(draw, position, position + size, Kit.Color(on ? Theme.Accent : hot ? Theme.LineStrong : Theme.Line), chamfer);
        var box = Kit.Px(12);
        var min = position + new float2(Kit.Px(8), (size.Y - box) * 0.5f);
        var max = min + new float2(box, box);
        var tone = !enabled ? Theme.TextMute : on ? Theme.Accent : Theme.TextDim;
        if (on)
        {
            draw.AddRectFilled(min, max, Kit.Color(tone));
            // The tick, in the ink the primary buttons use over the accent.
            var thick = Kit.Px(1.75f);
            var a = min + new float2(box * 0.2f, box * 0.55f);
            var b = min + new float2(box * 0.42f, box * 0.78f);
            var c = min + new float2(box * 0.8f, box * 0.25f);
            draw.AddLine(a, b, Kit.Color(Theme.AccentInk), thick);
            draw.AddLine(b, c, Kit.Color(Theme.AccentInk), thick);
        }
        else
            draw.AddRect(min, max, Kit.Color(tone), 0, 0, Kit.Px(1.5f));
        var measured = Kit.Measure(_ui.SansMedium, Theme.FontSmall, label);
        Kit.Text(draw, _ui.SansMedium, Theme.FontSmall, new float2(max.X + Kit.Px(8), position.Y + (size.Y - measured.Y) * 0.5f), on || hot ? Theme.Text : Theme.TextDim, label);
        return pressed && enabled;
    }

    /// <summary>A compact chamfered button; returns true when pressed while enabled.</summary>
    private bool EditorButton(ImString id, ReadOnlySpan<byte> label, float2 size, bool enabled, bool primary = false, bool chosen = false) =>
        EditorButton(_ui, id, label, size, enabled, primary, chosen);

    /// <summary>The same button for a helper that is handed the interface's fonts.</summary>
    internal static bool EditorButton(UiContext ui, ImString id, ReadOnlySpan<byte> label, float2 size, bool enabled, bool primary = false, bool chosen = false)
    {
        var draw = ImGui.GetWindowDrawList();
        var position = ImGui.GetCursorScreenPos();
        if (!enabled)
            ImGui.BeginDisabled();
        var pressed = ImGui.InvisibleButton(id, size);
        var hot = enabled && ImGui.IsItemHovered();
        var held = enabled && ImGui.IsItemActive();
        if (!enabled)
            ImGui.EndDisabled();

        var max = position + size;
        var chamfer = Kit.Px(5);
        uint text;
        if (!enabled)
        {
            Kit.ChamferFill(draw, position, max, Kit.Color(Theme.Panel), chamfer);
            Kit.ChamferOutline(draw, position, max, Kit.Color(Theme.Line), chamfer);
            text = Theme.TextMute;
        }
        else if (primary)
        {
            Kit.ChamferFill(draw, position, max, Kit.Color(held ? Theme.Accent : hot ? Theme.AccentBright : Theme.Accent), chamfer);
            text = Theme.AccentInk;
        }
        else
        {
            Kit.ChamferFill(draw, position, max, Kit.Color(hot || chosen ? Theme.PanelRaised : Theme.Panel), chamfer);
            Kit.ChamferOutline(draw, position, max, Kit.Color(chosen ? Theme.Accent : hot ? Theme.LineStrong : Theme.Line), chamfer);
            text = chosen || hot ? Theme.Text : Theme.TextDim;
        }

        var measured = Kit.Measure(ui.SansMedium, Theme.FontSmall, label);
        if (measured.X <= size.X - Kit.Px(4))
            Kit.Text(draw, ui.SansMedium, Theme.FontSmall, position + (size - measured) * 0.5f, text, label);
        else
            Kit.ClippedText(draw, ui.SansMedium, Theme.FontSmall, position + new float2(Kit.Px(2), (size.Y - measured.Y) * 0.5f), text, label, size.X - Kit.Px(4));
        return pressed && enabled;
    }

    /// <summary>A label and its value on one line, the value at the right edge.</summary>
    private void StatRow(ReadOnlySpan<byte> label, ReadOnlySpan<byte> value, uint tone, float width)
    {
        var draw = ImGui.GetWindowDrawList();
        var at = ImGui.GetCursorScreenPos();
        var height = Kit.Px(18);
        var labelWidth = Kit.Measure(_ui.SansMedium, Theme.FontCaption, label).X;
        Kit.Text(draw, _ui.SansMedium, Theme.FontCaption, at, Theme.TextMute, label);
        var room = width - labelWidth - Kit.Px(Theme.Space2);
        var size = Kit.Measure(_ui.Mono, Theme.FontCaption, value);
        if (size.X <= room)
            Kit.Text(draw, _ui.Mono, Theme.FontCaption, at + new float2(width - size.X, 0), tone, value);
        else
            Kit.ClippedText(draw, _ui.Mono, Theme.FontCaption, at + new float2(labelWidth + Kit.Px(Theme.Space2), 0), tone, value, room);
        ImGui.Dummy(new float2(width, height));
    }

    /// <summary>Wrapped body text of the current window's width, in a colour.</summary>
    private void Paragraph(uint tone, ReadOnlySpan<byte> text, float width) =>
        Kit.Paragraph(_ui.Sans, Theme.FontSmall, tone, text, width / Kit.Scale);

    private static uint Packed(Vector3 color) =>
        ((uint)Math.Clamp(color.X * 255f, 0f, 255f) << 16) | ((uint)Math.Clamp(color.Y * 255f, 0f, 255f) << 8) | (uint)Math.Clamp(color.Z * 255f, 0f, 255f);

    /// <summary>
    /// After a pointer choice on a panel (a card, a tab, a button), gives the keyboard back to the world: the click
    /// left the panel's window focused, and keyboard navigation in a focused window claims the keyboard, which keeps
    /// the world's input off until a click elsewhere. Nothing when <paramref name="chosen"/> is false, while a text
    /// field or any other item is still active, or when keyboard navigation made the choice, whose focus stays where
    /// it is. Returns <paramref name="chosen"/>.
    /// </summary>
    internal static bool HandBack(bool chosen)
    {
        if (chosen && !ImGui.IsAnyItemActive() && !ImGui.GetIO().NavVisible)
            ImGui.Internal.FocusWindow(default);
        return chosen;
    }

    /// <summary>Why the server refused or ended an edit, in a sentence; with the wait it asked for where there is one.</summary>
    internal ReadOnlySpan<byte> ReasonText(EditorReason reason, int wait) => reason switch
    {
        EditorReason.NotPiloting => "You can only edit the ship you are flying."u8,
        EditorReason.Jumping => "A ship cannot be edited during a jump or with a jump ordered."u8,
        EditorReason.Quiet => wait > 0
            ? Kit.F($"The ship took damage too recently. Try again in {wait} s.")
            : "The ship took damage too recently. Try again shortly."u8,
        EditorReason.Cancelled => "The edit was cancelled."u8,
        EditorReason.Damaged => "The ship took damage, so the edit was closed."u8,
        EditorReason.HullChanged => "You left the ship, or it was lost, so the edit was closed."u8,
        EditorReason.Busy => "The server is busy checking other designs. Apply again in a moment."u8,
        EditorReason.TooSoon => wait > 0
            ? Kit.F($"Too soon after the last apply. Try again in {wait} s.")
            : "Too soon after the last apply. Try again shortly."u8,
        EditorReason.TooLarge => "The design is too large to send."u8,
        EditorReason.UploadFailed => "The design did not arrive whole. Apply again."u8,
        EditorReason.UploadTimedOut => "Sending the design took too long. Apply again."u8,
        EditorReason.Invalid => "The server does not accept this design."u8,
        EditorReason.WrongKind => "The design is not the same kind of ship."u8,
        EditorReason.ResearchRequired => "Research the locked parts before applying this design."u8,
        EditorReason.CargoFull => "Cargo would not fit. Keep occupied racks in place with enough room."u8,
        EditorReason.NoChange => "The design is the ship as it already is."u8,
        EditorReason.CatalogueFull => "This server has no room for more designs until it restarts."u8,
        EditorReason.ClientNotReady => "Your game was not ready to show the new ship in time."u8,
        EditorReason.ClientFailed => "Your game could not prepare the new ship."u8,
        EditorReason.HullLimit => "The world has no room for another ship."u8,
        EditorReason.RepairFirst => "The ship is damaged. Repair it before you apply an edit."u8,
        EditorReason.Unavailable => "The server did not answer. Try again."u8,
        _ => "The edit ended."u8,
    };
}
