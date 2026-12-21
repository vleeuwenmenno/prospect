using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Prospect.Client.Render;
using Prospect.Client.Screens;
using Prospect.Engine.IO;
using Prospect.Game.World;

namespace Prospect.Client.World;

/// <summary>
/// Tuning figures for the part workshop's rasterised card thumbnails, atlas layout and hover info panel, read from
/// the <c>preview</c> block of <c>content/visuals/part_editor.json</c>.
/// </summary>
internal sealed record WorkshopPreviewLook(
    float CardPixels,
    int CardAtlasPixels,
    float HoverPixels,
    int HoverAtlasPixels,
    int MaxAtlasPixels,
    int CellPadding,
    int Supersample,
    float Yaw,
    float Pitch,
    float Fov,
    float Margin,
    float LightYaw,
    float LightPitch,
    float KeyLight,
    float FillLight,
    float RimLight,
    float HoverDelaySeconds,
    float HoverPanelWidth,
    float HoverGap)
{
    /// <summary>True when every preview, atlas and hover figure is finite and within sensible bounds.</summary>
    internal bool Valid()
    {
        static bool Within(float v, float low, float high) => float.IsFinite(v) && v >= low && v <= high;
        return Within(CardPixels, 24f, 96f)
            && CardAtlasPixels is >= 32 and <= 256
            && Within(HoverPixels, 64f, 240f)
            && HoverAtlasPixels is >= 64 and <= 512
            && CardAtlasPixels <= HoverAtlasPixels
            && MaxAtlasPixels is >= 256 and <= 8192
            && CellPadding is >= 0 and <= 8
            && Supersample is >= 1 and <= 4
            && Within(Yaw, -360f, 360f)
            && Within(Pitch, -89f, 89f)
            && Within(Fov, 0f, 60f)
            && Within(Margin, 0.02f, 0.35f)
            && Within(LightYaw, -180f, 180f)
            && Within(LightPitch, -89f, 89f)
            && Within(KeyLight, 0.1f, 5f)
            && Within(FillLight, 0f, 2f)
            && Within(RimLight, 0f, 2f)
            && Within(HoverDelaySeconds, 0.05f, 2f)
            && Within(HoverPanelWidth, 180f, 480f)
            && Within(HoverGap, 2f, 32f);
    }
}

internal sealed record WorkshopCard(string Title, string? Figure = null, string? Unit = null, string? Description = null, string? Color = null)
{
    [JsonIgnore] public byte[] TitleText { get; set; } = [];
    [JsonIgnore] public byte[] DescriptionText { get; set; } = [];
    [JsonIgnore] public uint Swatch { get; set; }
}

internal sealed record WorkshopGroup(string Title, string Icon, string Tip, string[] Roles)
{
    [JsonIgnore] public EditorIcon Symbol { get; set; }
    [JsonIgnore] public byte[] Label { get; set; } = [];
    [JsonIgnore] public byte[] NameText { get; set; } = [];
    [JsonIgnore] public byte[] TipText { get; set; } = [];

    internal bool Matches(PartDefinition part, string query) => query.Length == 0
        ? Roles.Length == 0 || Array.IndexOf(Roles, part.Role) >= 0
        : part.Id.Contains(query, StringComparison.OrdinalIgnoreCase) || part.Role.Contains(query, StringComparison.OrdinalIgnoreCase)
          || part.Variant.Contains(query, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// The figures of the options panel a right click on a placed part opens (the <c>menu</c> block of
/// <c>part_editor.json</c>), in unscaled pixels. <paramref name="ChoicesPerRow"/> is how many of an option's choices
/// stand side by side before the next row. <paramref name="CloseOnChoice"/> closes the panel when a choice is made
/// in it; without it the panel stays on the part, and any other edit still closes it.
/// </summary>
internal sealed record WorkshopMenuLook(float Width, float HeaderHeight, float CaptionHeight, float ChoiceHeight, float RowHeight,
    float Pad, float Gap, int ChoicesPerRow, bool CloseOnChoice)
{
    internal bool Valid() => Width is >= 180 and <= 420 && HeaderHeight is >= 18 and <= 40 && CaptionHeight is >= 12 and <= 32
        && ChoiceHeight is >= 18 and <= 40 && RowHeight is >= 18 and <= 40 && Pad is >= 2 and <= 16 && Gap is >= 0 and <= 12
        && ChoicesPerRow is >= 1 and <= 4;
}

/// <summary>
/// The words for one of a part's options (<see cref="PartOption"/>) in the options panel, by the option's
/// identifier in the <c>options</c> block of <c>part_editor.json</c>: its title and a label for each choice.
/// <paramref name="PerRow"/> is how many of its choices stand side by side, for an option with many short ones (an
/// action group's digits); zero takes the panel's own figure (<see cref="WorkshopMenuLook.ChoicesPerRow"/>).
/// </summary>
internal sealed record WorkshopOptionWords(string Title, Dictionary<string, string> Choices, int PerRow = 0)
{
    /// <summary>The most choices of one option that may stand in a row: narrower buttons would not hold a label.</summary>
    internal const int MaxPerRow = 6;

    /// <summary>How many of this option's choices stand in a row in a panel with this look.</summary>
    internal int Across(WorkshopMenuLook menu) => PerRow > 0 ? PerRow : menu.ChoicesPerRow;

    /// <summary>The title in capitals, as a section's caption is drawn.</summary>
    [JsonIgnore] public byte[] TitleText { get; set; } = [];

    /// <summary>Each choice's label, by the choice's identifier.</summary>
    [JsonIgnore] public Dictionary<string, byte[]> ChoiceText { get; } = new(StringComparer.Ordinal);

    /// <summary>What the bar says once a choice is made ("Cover: Closed"), by the choice's identifier, built at load.</summary>
    [JsonIgnore] public Dictionary<string, string> Said { get; } = new(StringComparer.Ordinal);
}

internal sealed record WorkshopLook(float Yaw, float Pitch, float Orbit, float Zoom, float Response, float Framing, float Clearance, float FarScale,
    string SnapLabel, float SnapPixels, float DragPixels, float RingPixels, float HandlePixels, int Turn, int Fine, float StepPixels, int SlideMm,
    float CardHeight, float SwatchPixels, float SizeChipWidth, float SizeChipHeight, float ControlButtonHeight,
    float DialogWidth, float LoadDialogHeight, float SmallDialogHeight,
    float MarkScale, float[] LooseTint, float FeedbackSeconds, WorkshopPreviewLook Preview, WorkshopGroup[] Groups, Dictionary<string, WorkshopCard> Cards,
    WorkshopMenuLook Menu, Dictionary<string, WorkshopOptionWords> Options)
{
    internal static WorkshopLook Load(PartCatalog catalog)
    {
        var path = AppPaths.Content("visuals", "part_editor.json");
        var t = JsonSerializer.Deserialize<WorkshopLook>(File.ReadAllBytes(path), JsonSerializerOptions.Web);
        if (t is null || !t.Valid() || !t.Covers(catalog)) throw new InvalidDataException(path);
        return t;
    }

    /// <summary>The names of the parts alone, by part id, for the interface outside the workshop.</summary>
    internal static Dictionary<string, WorkshopCard> ReadCards()
    {
        var path = AppPaths.Content("visuals", "part_editor.json");
        var t = JsonSerializer.Deserialize<WorkshopLook>(File.ReadAllBytes(path), JsonSerializerOptions.Web);
        return t is not null && t.Valid() ? t.Cards : throw new InvalidDataException(path);
    }

    // A new ship starts from a cockpit under Load, so none is on the palette.
    internal bool Shows(PartDefinition part, int group, string query) => part.Role != "cockpit" && !part.Craft &&
        (Groups[group].Matches(part, query) || query.Length > 0 && (
            Cards[part.Id].Title.Contains(query, StringComparison.OrdinalIgnoreCase)
            || (Cards[part.Id].Description?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)));

    internal bool Covers(PartCatalog catalog)
    {
        if (Preview is null || !PartPreviewAtlas.TryPlan(catalog.Parts.Length, Preview, out _)) return false;
        foreach (var p in catalog.Parts)
        {
            if (!Cards.TryGetValue(p.Id, out var card) || card.Figure != null && !p.Figures.ContainsKey(card.Figure)) return false;
            // Every option a part declares has its words, and every choice of it a label: the panel never shows an identifier.
            foreach (var option in p.Options)
            {
                if (!Options.TryGetValue(option.Id, out var words)) return false;
                foreach (var choice in option.Choices)
                    if (!words.ChoiceText.ContainsKey(choice)) return false;
            }
        }
        return true;
    }

    internal bool Valid()
    {
        if (string.IsNullOrWhiteSpace(SnapLabel) || Cards == null || Preview == null || !Preview.Valid() || FeedbackSeconds is not (>= .5f and <= 10)) return false;
        if (Menu == null || !Menu.Valid() || Options == null) return false;
        foreach (var words in Options.Values)
        {
            if (words == null || string.IsNullOrWhiteSpace(words.Title) || words.Title.Length > 24 || words.Choices is not { Count: >= 2 }
                || words.PerRow is < 0 or > WorkshopOptionWords.MaxPerRow) return false;
            words.TitleText = Encoding.UTF8.GetBytes(words.Title.ToUpperInvariant());
            foreach (var (choice, label) in words.Choices)
            {
                if (string.IsNullOrWhiteSpace(label) || label.Length > 16) return false;
                words.ChoiceText[choice] = Encoding.UTF8.GetBytes(label);
                words.Said[choice] = $"{words.Title}: {label}";
            }
        }
        foreach (var card in Cards.Values)
        {
            if (card == null || string.IsNullOrWhiteSpace(card.Title) || card.Title.Length > 24
                || string.IsNullOrWhiteSpace(card.Description) || card.Description.Length > 60
                || !TryHexRgb(card.Color, out var swatch)
                || (card.Figure == null ? card.Unit != null : string.IsNullOrWhiteSpace(card.Figure) || string.IsNullOrWhiteSpace(card.Unit)))
                return false;
            card.Swatch = swatch;
            card.TitleText = Encoding.UTF8.GetBytes(card.Title);
            card.DescriptionText = Encoding.UTF8.GetBytes(card.Description);
        }
        if (Groups is not { Length: > 0 and <= 8 } || LooseTint is not { Length: 3 } || !LooseTint.All(x => x is >= 0 and <= 1)) return false;
        foreach (var g in Groups)
        {
            if (g == null || string.IsNullOrWhiteSpace(g.Title) || g.Title.Length > 24
                || string.IsNullOrWhiteSpace(g.Tip) || g.Tip.Length > 80
                || g.Roles == null || g.Roles.Any(string.IsNullOrWhiteSpace) || !EditorIcons.TryParse(g.Icon, out var icon))
                return false;
            g.Symbol = icon;
            g.Label = Encoding.UTF8.GetBytes(g.Title.ToUpperInvariant());
            g.NameText = Encoding.UTF8.GetBytes(g.Title);
            g.TipText = Encoding.UTF8.GetBytes(g.Tip);
        }
        return MarkScale is >= .25f and <= 2 && Yaw is >= -360 and <= 360 && Pitch is >= -89 and <= 89 && Orbit is > 0 and <= 1 && Zoom is > 0 and < 1 &&
            Response is > 0 and <= 100 && Framing is >= 1 and <= 4 && Clearance is > 0 and <= 10 && FarScale is >= 4 and <= 100 &&
            SnapPixels is > 0 and <= 200 && DragPixels is > 0 and <= 50 && RingPixels is >= 20 and <= 200 && HandlePixels is > 0 and <= 20 &&
            Turn is > 0 and <= 180 && Fine > 0 && Fine <= Turn && StepPixels is >= 1 and <= 200 && SlideMm is > 0 and <= 1000 &&
            CardHeight is >= 50 and <= 150 && SwatchPixels is >= 6 and <= 20 && SizeChipWidth is >= 16 and <= 48 && SizeChipHeight is >= 14 and <= 32 &&
            ControlButtonHeight is >= 20 and <= 36 && DialogWidth is >= 280 and <= 640 && LoadDialogHeight is >= 240 and <= 720 && SmallDialogHeight is >= 160 and <= 480;
    }

    private static bool TryHexRgb(string? hex, out uint rgb)
    {
        rgb = 0;
        return hex is { Length: 6 } && uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out rgb);
    }
}

// Ship-local camera. Zoom stops where the camera ray leaves the ship bounds, even after a pan or a change of focus.
internal sealed class WorkshopCamera(WorkshopLook look)
{
    private float _yaw = look.Yaw * MathF.PI / 180, _pitch = look.Pitch * MathF.PI / 180;
    private float _distance;
    private Vector3 _target;
    internal Vector3 Focus, Position, Right, Up, Forward;
    internal float Distance;
    internal bool Frame = true;
    internal void Update((Vector3 Min, Vector3 Max) bounds, Vector3? selection, Vector2 orbit, Vector2 pan, float scroll, float tangent, float height, float dt)
    {
        var centre = (bounds.Min + bounds.Max) * .5f;
        float radius = Math.Max(look.Clearance, (bounds.Max - centre).Length());
        _yaw -= orbit.X * look.Orbit;
        _pitch = Math.Clamp(_pitch + orbit.Y * look.Orbit, -1.55f, 1.55f);
        var q = Quaternion.CreateFromYawPitchRoll(_yaw, -_pitch, 0);
        Forward = Vector3.Transform(-Vector3.UnitZ, q);
        Right = Vector3.Transform(Vector3.UnitX, q);
        Up = Vector3.Transform(Vector3.UnitY, q);
        if (Frame)
        {
            _target = selection ?? centre;
            _distance = selection.HasValue ? radius : radius * look.Framing / tangent;
            Frame = false;
        }
        _target += (Up * pan.Y - Right * pan.X) * (2 * tangent * Distance / height);
        _target = Vector3.Clamp(_target, centre - new Vector3(radius * 2), centre + new Vector3(radius * 2));
        float blend = Distance == 0 ? 1 : 1 - MathF.Exp(-dt * look.Response);
        Focus = Vector3.Lerp(Focus, _target, blend);
        float limit = float.PositiveInfinity, enter = 0;
        for (int i = 0; i < 3; i++)
        {
            float d = -Forward[i], lo = bounds.Min[i] - Focus[i] - look.Clearance, hi = bounds.Max[i] - Focus[i] + look.Clearance;
            if (Math.Abs(d) < 1e-6f) { if (lo > 0 || hi < 0) limit = 0; continue; }
            enter = Math.Max(enter, Math.Min(lo / d, hi / d));
            limit = Math.Min(limit, Math.Max(lo / d, hi / d));
        }
        var floor = limit >= enter ? Math.Max(look.Clearance, limit) : look.Clearance;
        _distance = Math.Clamp(_distance * MathF.Pow(look.Zoom, scroll), floor, Math.Max(floor, radius * look.FarScale));
        Distance = Math.Max(floor, float.Lerp(Distance, _distance, blend));
        Position = Focus - Forward * Distance;
    }
}
