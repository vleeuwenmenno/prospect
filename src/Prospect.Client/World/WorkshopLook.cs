using System.Numerics;
using System.Text.Json;
using Prospect.Client.Screens;
using Prospect.Engine.IO;
using Prospect.Game.World;

namespace Prospect.Client.World;

internal sealed record WorkshopCard(string Title, string? Figure = null, string? Unit = null);

internal sealed record WorkshopGroup(string Title, string Icon, string[] Roles)
{
    public EditorIcon Symbol { get; set; }
    internal bool Matches(PartDefinition part, string query) => query.Length == 0
        ? Roles.Length == 0 || Array.IndexOf(Roles, part.Role) >= 0
        : part.Id.Contains(query, StringComparison.OrdinalIgnoreCase) || part.Role.Contains(query, StringComparison.OrdinalIgnoreCase)
          || part.Variant.Contains(query, StringComparison.OrdinalIgnoreCase);
}

internal sealed record WorkshopLook(float Yaw, float Pitch, float Orbit, float Zoom, float Response, float Framing, float Clearance, float FarScale,
    float SnapPixels, float DragPixels, float RingPixels, float HandlePixels, int Turn, int Fine, float StepPixels, int SlideMm,
    float MinimumWidth, float MinimumHeight, float PaletteWidth, float StatsWidth, float BarHeight, float CardHeight, float MarkScale, float[] LooseTint,
    float FeedbackSeconds, WorkshopGroup[] Groups, Dictionary<string, WorkshopCard> Cards)
{
    internal static WorkshopLook Load(PartCatalog catalog)
    {
        var path = AppPaths.Content("visuals", "part_editor.json");
        var t = JsonSerializer.Deserialize<WorkshopLook>(File.ReadAllBytes(path), JsonSerializerOptions.Web);
        if (t is null || !t.Valid() || !t.Covers(catalog)) throw new InvalidDataException(path);
        return t;
    }

    internal float PanelScale(float width, float height, float scale) =>
        Math.Min(scale, Math.Max(.5f, MathF.Floor(4 * Math.Min(width / MinimumWidth, height / MinimumHeight)) / 4));

    // A new ship starts from a cockpit under Load, so none is on the palette.
    internal bool Shows(PartDefinition part, int group, string query) => part.Role != "cockpit" &&
        (Groups[group].Matches(part, query) || query.Length > 0 && Cards[part.Id].Title.Contains(query, StringComparison.OrdinalIgnoreCase));

    internal bool Covers(PartCatalog catalog)
    {
        foreach (var p in catalog.Parts)
            if (!Cards.TryGetValue(p.Id, out var card) || card.Figure != null && !p.Figures.ContainsKey(card.Figure)) return false;
        return true;
    }

    internal bool Valid()
    {
        if (Cards == null || FeedbackSeconds is not (>= .5f and <= 10)) return false;
        foreach (var card in Cards.Values)
            if (card == null || string.IsNullOrWhiteSpace(card.Title) || card.Title.Length > 24 ||
                (card.Figure == null ? card.Unit != null : string.IsNullOrWhiteSpace(card.Figure) || string.IsNullOrWhiteSpace(card.Unit))) return false;
        if (Groups is not { Length: > 0 and <= 8 } || LooseTint is not { Length: 3 } || !LooseTint.All(x => x is >= 0 and <= 1)) return false;
        foreach (var g in Groups)
        {
            if (g == null || string.IsNullOrWhiteSpace(g.Title) || g.Roles == null || g.Roles.Any(string.IsNullOrWhiteSpace) || !EditorIcons.TryParse(g.Icon, out var icon)) return false;
            g.Symbol = icon;
        }
        return MarkScale is >= .25f and <= 2 && Yaw is >= -360 and <= 360 && Pitch is >= -89 and <= 89 && Orbit is > 0 and <= 1 && Zoom is > 0 and < 1 &&
            Response is > 0 and <= 100 && Framing is >= 1 and <= 4 && Clearance is > 0 and <= 10 && FarScale is >= 4 and <= 100 &&
            SnapPixels is > 0 and <= 200 && DragPixels is > 0 and <= 50 && RingPixels is >= 20 and <= 200 && HandlePixels is > 0 and <= 20 &&
            Turn is > 0 and <= 180 && Fine > 0 && Fine <= Turn && StepPixels is >= 1 and <= 200 && SlideMm is > 0 and <= 1000 &&
            MinimumWidth is >= 800 and <= 1600 && MinimumHeight is >= 400 and <= 1000 && PaletteWidth + StatsWidth < MinimumWidth * .6f && PaletteWidth is >= 180 and <= 400 && StatsWidth is >= 160 and <= 400 && BarHeight is >= 80 and <= 150 && CardHeight is >= 50 and <= 150;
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
