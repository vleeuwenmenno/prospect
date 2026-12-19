using Brutal.ImGuiApi;
using Brutal.Numerics;
using Prospect.Client.Ui;
using Prospect.Client.World;
using Prospect.Game.World;

namespace Prospect.Client.Screens;

/// <summary>
/// The window of the part workshop's options panel (<see cref="PartMenu"/>): the part's name and class, a section
/// for each option its definition declares with a button a choice, the other variants of its role where there are
/// any, and a row that selects every part of its kind. A class of its own, so a headless test draws the very window
/// the game draws and clicks it through the real pointer path. Every figure is the workshop look's
/// (<see cref="WorkshopMenuLook"/>), every word of an option the look's too (<see cref="WorkshopOptionWords"/>).
/// </summary>
internal sealed class WorkshopMenuPanel(UiContext ui)
{
    /// <summary>What a control of the panel does, for a test that looks one up.</summary>
    internal enum Control : byte
    {
        /// <summary>A choice of one of the part's options.</summary>
        Choice,

        /// <summary>Another variant of the part's role.</summary>
        Variant,

        /// <summary>The row that selects every part of this kind.</summary>
        SameType,

        /// <summary>The button under a skin that gives every part of the ship that skin.</summary>
        WholeShip,
    }

    private const ImGuiWindowFlags Flags = (ScreenHost.RootFlags & ~ImGuiWindowFlags.NoBringToFrontOnFocus) | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoFocusOnAppearing;

    private struct Spot
    {
        internal Control Kind;
        internal int Section, Item;
        internal float2 Centre;
    }

    // Every control drawn last frame: at most a button a choice of every option, a button a variant and one row.
    private readonly Spot[] _spots = new Spot[PartOption.Limit * PartOption.MaxChoices + 64];
    private int _spotCount;

    /// <summary>
    /// The middle of a control as it was drawn last frame, in screen pixels: the choice at <paramref name="item"/> of
    /// the option at <paramref name="section"/> among the part's, the variant at <paramref name="item"/> among those
    /// drawn, or the row. False when the panel drew no such control.
    /// </summary>
    internal bool TryCentre(Control kind, int section, int item, out float2 centre)
    {
        for (var i = 0; i < _spotCount; i++)
        {
            if (_spots[i].Kind != kind || _spots[i].Section != section || _spots[i].Item != item)
                continue;
            centre = _spots[i].Centre;
            return true;
        }

        centre = default;
        return false;
    }

    private void Note(Control kind, int section, int item, float2 min, float2 size)
    {
        if (_spotCount < _spots.Length)
            _spots[_spotCount++] = new Spot { Kind = kind, Section = section, Item = item, Centre = min + size * 0.5f };
    }

    private static int Rows(int count, int across) => (count + across - 1) / across;

    /// <summary>
    /// Draws the panel when it is open on a part of the draft as it stands. A press on a choice acts on release:
    /// one edit of the draft through the workshop, which also decides whether the panel then closes. The panel is
    /// kept inside <paramref name="area"/> (the view between the workshop's side panels and above its bar), or the
    /// whole display without one, so it never lies over another window.
    /// </summary>
    public void Draw(PartWorkshop w, HudRect? area = null)
    {
        _spotCount = 0;
        var menu = w.Menu;
        var tree = w.Draft.Tree;
        if (!menu.Stands(tree))
            return;
        var look = w.Look.Menu;
        var part = tree.Resolved[menu.Part];
        var definition = part.Definition;
        var options = definition.Options;
        var variants = 0;
        foreach (var other in w.Catalog.Parts)
            if (other.Role == definition.Role && other.Size == definition.Size)
                variants++;
        if (variants < 2)
            variants = 0;

        var scale = Kit.Scale;
        float R(float pixels) => MathF.Round(pixels * scale);
        float pad = R(look.Pad), header = R(look.HeaderHeight), caption = R(look.CaptionHeight), choice = R(look.ChoiceHeight), gap = R(look.Gap), row = R(look.RowHeight);
        var height = header + pad;
        foreach (var option in options)
            height += Section(option.Choices.Length, w.Look.Options[option.Id].Across(look)) + (option.Id == PartOption.Skin ? choice + gap : 0f);
        if (variants > 0)
            height += Section(variants, look.ChoicesPerRow);
        if (options.Length == 0 && variants == 0)
            height += caption + pad;
        height += row + pad;
        var size = new float2(R(look.Width), height);
        var inner = size.X - 2f * pad;
        var region = area ?? new HudRect(0f, 0f, ui.DisplaySize.X, ui.DisplaySize.Y);
        var corner = new float2(region.Left, region.Top);
        var placed = corner + MapCourseMenu.Place(menu.At - corner, size, new float2(region.Width, region.Height), scale);
        var since = w.Clock - menu.OpenedAt;
        var appear = MapCourseMenu.Appear(since);
        var min = MapCourseMenu.Shown(placed, since, scale);
        // A press is on the panel by where it stands, not by where it is sliding in from.
        menu.Min = placed;
        menu.Size = size;

        ImGui.SetNextWindowPos(min);
        ImGui.SetNextWindowSize(size);
        ImGui.Begin("##workshopmenu"u8, Flags);
        if (ImGui.IsWindowAppearing())
            ImGui.Internal.BringWindowToDisplayFront(ImGui.Internal.GetCurrentWindow());
        var previousFade = Kit.Fade;
        Kit.Fade = appear;
        var draw = ImGui.GetWindowDrawList();
        Kit.PanelFrame(draw, min, min + size);

        // The part by the name on its card, and its class at the right.
        var text = min + new float2(pad + Kit.Px(4), Kit.Px(7));
        var classWidth = Kit.Measure(ui.Mono, Theme.FontCaption, Kit.F($"{definition.Size}")).X;
        Kit.ClippedText(draw, ui.Mono, Theme.FontCaption, new float2(min.X + size.X - pad - Kit.Px(4) - classWidth, text.Y), Theme.TextDim, Kit.F($"{definition.Size}"), classWidth + 1f);
        if (w.Look.Cards.TryGetValue(definition.Id, out var card))
            Kit.ClippedText(draw, ui.SansMedium, Theme.FontCaption, text, Theme.Accent, card.TitleText, inner - classWidth - Kit.Px(16));
        draw.AddLine(new float2(min.X + pad, min.Y + header - 0.5f), new float2(min.X + size.X - pad, min.Y + header - 0.5f), Kit.Color(Theme.Line));

        var left = min.X + pad;
        var top = min.Y + header + pad;
        int chosenOption = -1, chosenChoice = -1, chosenVariant = -1;
        var wholeShip = false;
        for (var o = 0; o < options.Length; o++)
        {
            var option = options[o];
            var words = w.Look.Options[option.Id];
            Kit.ClippedText(draw, ui.SansMedium, Theme.FontCaption, new float2(left + Kit.Px(4), top + Kit.Px(2)), Theme.TextMute, words.TitleText, inner);
            top += caption;
            var across = Math.Min(option.Choices.Length, words.Across(look));
            var width = MathF.Floor((inner - gap * (across - 1)) / across);
            var current = part.Choice(o);
            ImGui.PushID(o);
            for (var c = 0; c < option.Choices.Length; c++)
            {
                var at = new float2(left + (c % across) * (width + gap), top + (c / across) * (choice + gap));
                var button = new float2(width, choice);
                ImGui.SetCursorScreenPos(at);
                ImGui.PushID(c);
                if (EditorPalette.HandBack(ScreenHost.EditorButton(ui, "##choice"u8, words.ChoiceText[option.Choices[c]], button, true, false, c == current)))
                    (chosenOption, chosenChoice) = (o, c);
                ImGui.PopID();
                Note(Control.Choice, o, c, at, button);
            }

            top += Section(option.Choices.Length, words.Across(look)) - caption;
            // A skin is a look the whole ship usually shares: one press gives every part that has one this part's.
            if (option.Id == PartOption.Skin)
            {
                var at = new float2(left, top - pad);
                var button = new float2(inner, choice);
                ImGui.SetCursorScreenPos(at);
                if (EditorPalette.HandBack(ScreenHost.EditorButton(ui, "##wholeship"u8, "Whole ship"u8, button, true, false, false)))
                    wholeShip = true;
                Note(Control.WholeShip, o, 0, at, button);
                top += choice + gap;
            }

            ImGui.PopID();
        }

        if (variants > 0)
        {
            Kit.ClippedText(draw, ui.SansMedium, Theme.FontCaption, new float2(left + Kit.Px(4), top + Kit.Px(2)), Theme.TextMute, "VARIANT"u8, inner);
            top += caption;
            var across = Math.Min(variants, look.ChoicesPerRow);
            var width = MathF.Floor((inner - gap * (across - 1)) / across);
            var shown = 0;
            ImGui.PushID(PartOption.Limit);
            for (var i = 0; i < w.Catalog.Parts.Length; i++)
            {
                var other = w.Catalog.Parts[i];
                if (other.Role != definition.Role || other.Size != definition.Size)
                    continue;
                var at = new float2(left + (shown % across) * (width + gap), top + (shown / across) * (choice + gap));
                var button = new float2(width, choice);
                ImGui.SetCursorScreenPos(at);
                ImGui.PushID(i);
                if (EditorPalette.HandBack(ScreenHost.EditorButton(ui, "##variant"u8, Kit.F($"{other.Variant}"), button, true, false, ReferenceEquals(other, definition)))
                    && !ReferenceEquals(other, definition))
                    chosenVariant = i;
                ImGui.PopID();
                Note(Control.Variant, 0, shown, at, button);
                shown++;
            }

            ImGui.PopID();
            top += Section(variants, look.ChoicesPerRow) - caption;
        }

        if (options.Length == 0 && variants == 0)
        {
            Kit.ClippedText(draw, ui.SansMedium, Theme.FontCaption, new float2(left + Kit.Px(4), top + Kit.Px(2)), Theme.TextMute, "NO OPTIONS"u8, inner);
            top += caption + pad;
        }

        // Every part of this kind, as the block editor's menu offers every block of a type.
        draw.AddLine(new float2(left, top - 0.5f), new float2(min.X + size.X - pad, top - 0.5f), Kit.Color(Theme.Line));
        var rowMin = new float2(left, top + MathF.Floor(pad * 0.5f));
        var rowSize = new float2(inner, row);
        ImGui.SetCursorScreenPos(rowMin);
        var same = EditorPalette.HandBack(ImGui.InvisibleButton("##sametype"u8, rowSize));
        var hot = Kit.Animate(ImGui.GetItemID(), ImGui.IsItemHovered() ? 1f : 0f);
        if (hot > 0.01f)
        {
            draw.AddRectFilled(rowMin, rowMin + new float2(rowSize.X * (0.35f + 0.65f * hot), rowSize.Y), Kit.Color(Theme.PanelRaised, 0.9f * hot));
            draw.AddRectFilled(rowMin, rowMin + new float2(Kit.Px(3), rowSize.Y), Kit.Color(Theme.Accent, hot));
        }

        var middle = rowMin.Y + rowSize.Y * 0.5f;
        Kit.Text(draw, ui.SansMedium, Theme.FontSmall, new float2(rowMin.X + Kit.Px(Theme.Space2) + Kit.Px(6) * hot, middle - Kit.Px(Theme.FontSmall) * 0.55f),
            Kit.Mix(Theme.TextDim, Theme.Text, 0.55f + 0.45f * hot), "Select all of this type"u8);
        var noteWidth = Kit.Measure(ui.Mono, Theme.FontCaption, "CTRL A"u8).X;
        Kit.ClippedText(draw, ui.Mono, Theme.FontCaption, new float2(rowMin.X + rowSize.X - Kit.Px(Theme.Space2) - noteWidth, middle - Kit.Px(Theme.FontCaption) * 0.55f),
            Kit.Mix(Theme.TextMute, Theme.Accent, hot), "CTRL A"u8, noteWidth + 1f);
        Note(Control.SameType, 0, 0, rowMin, rowSize);

        ImGui.End();
        Kit.Fade = previousFade;

        // The draft is changed once the window is closed: a change makes a new tree, which this frame's rows are not of.
        if (wholeShip)
            w.ChooseEverywhere(PartOption.Skin);
        else if (chosenOption >= 0)
            w.ChooseOption(options[chosenOption].Id, options[chosenOption].Choices[chosenChoice]);
        else if (chosenVariant >= 0)
            w.ChooseVariant(w.Catalog.Parts[chosenVariant].Id);
        else if (same)
            w.SelectMenuType();

        // A section: its caption, its choices in rows of so many, and the space under it.
        float Section(int choices, int perRow) => caption + Rows(choices, Math.Min(choices, perRow)) * (choice + gap) - gap + pad;
    }
}
