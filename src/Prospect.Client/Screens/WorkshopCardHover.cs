using System.Globalization;
using System.Text;
using Brutal.Numerics;
using Prospect.Client.Ui;
using Prospect.Client.World;
using Prospect.Game.World;

namespace Prospect.Client.Screens;

/// <summary>One pre-encoded label/value row shown in the workshop card hover panel.</summary>
internal readonly record struct WorkshopStatRow(byte[] Label, byte[] Value, uint Tone);

/// <summary>
/// Precomputed display metadata and real catalogue figures for one <see cref="PartDefinition"/>, encoded as UTF-8
/// once at workshop startup so drawing the hover panel allocates nothing per frame.
/// </summary>
internal sealed class WorkshopPartSpec
{
    public byte[] TitleText { get; }
    public byte[] DescriptionText { get; }
    public byte[][] SizeLabels { get; }
    public int ActiveSizeIndex { get; }
    public WorkshopStatRow[] Rows { get; }

    internal WorkshopPartSpec(byte[] titleText, byte[] descriptionText, byte[][] sizeLabels, int activeSizeIndex, WorkshopStatRow[] rows)
    {
        TitleText = titleText;
        DescriptionText = descriptionText;
        SizeLabels = sizeLabels;
        ActiveSizeIndex = activeSizeIndex;
        Rows = rows;
    }

    /// <summary>Builds pre-encoded specs in canonical <see cref="PartCatalog.Parts"/> order.</summary>
    public static WorkshopPartSpec[] BuildAll(PartCatalog catalog, WorkshopLook look)
    {
        var parts = catalog.Parts;
        var specs = new WorkshopPartSpec[parts.Length];
        for (var i = 0; i < parts.Length; i++)
            specs[i] = BuildOne(catalog, look, parts[i]);
        return specs;
    }

    private static WorkshopPartSpec BuildOne(PartCatalog catalog, WorkshopLook look, PartDefinition part)
    {
        var card = look.Cards[part.Id];
        var sizes = CollectSizes(catalog, part.Id);
        var sizeLabels = new byte[sizes.Count][];
        var activeSize = 0;
        for (var i = 0; i < sizes.Count; i++)
        {
            sizeLabels[i] = Encoding.UTF8.GetBytes(sizes[i]);
            if (sizes[i] == part.Size)
                activeSize = i;
        }

        var resolved = part.ResolveDefault();
        var steps = resolved.Steps;
        var rows = new List<WorkshopStatRow>(10);

        double Eval(PartFigure f) => f.Fixed + steps * f.PerStep;
        static string Num(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

        // Mass (always validated present by PartCatalog).
        var massFig = part.Figures["mass"];
        var massText = part.Length is not null && massFig.PerStep > 0
            ? $"{Num(Eval(massFig))} t (+{Num(massFig.PerStep)}/step)"
            : $"{Num(Eval(massFig))} t";
        rows.Add(Row("MASS", massText, Theme.Text));

        if (part.Rack is { } rack && catalog.Cargo is { } cargo)
            rows.Add(Row("HOLD", $"{CargoPacking.Capacity(cargo, rack.Size(resolved), PartRack.Cell)} u", Theme.Good));
        if (part.Tractor is { } tractor)
        {
            rows.Add(Row("TRACTOR", $"{tractor.Quality}  {Num(tractor.Range)} m", Theme.Good));
            rows.Add(Row("PULL", $"{Num(tractor.Acceleration)} m/s²  {Num(tractor.MaxMass / 1000)} t", Theme.Text));
            rows.Add(Row("DRAW", $"{Num(tractor.BasePower)} MW + {Num(tractor.PowerPerTonne)} MW/t", Theme.Text));
        }

        if (part.Laser is { } laser)
        {
            rows.Add(Row("LASER", $"{laser.Quality}  {Num(laser.Range)} m", Theme.Good));
            rows.Add(Row("CUT", $"{Num(laser.CutRadius * 2)} m wide  {Num(laser.CutRate)} m/s", Theme.Text));
            rows.Add(Row("AIM", $"{Num(laser.GimbalDegrees)}° off its axis", Theme.Text));
            rows.Add(Row("DRAW", $"{Num(laser.Power)} MW firing", Theme.Text));
            rows.Add(Row("HEAT", $"{Num(laser.HeatSeconds)} s firing  {Num(laser.CoolSeconds)} s to cool", Theme.Text));
        }

        if (part.Hopper is { } hopper)
            rows.Add(Row("INTAKE", $"{IntakeSide(hopper.Face)} face  {Num(IntakeMetres(resolved, hopper.Face, 0))} × {Num(IntakeMetres(resolved, hopper.Face, 1))} m", Theme.Good));
        if (part.Figures.TryGetValue(PartMining.OreFigure, out var ore))
        {
            var oreText = part.Length is not null && ore.PerStep > 0
                ? $"{Num(Eval(ore))} t (+{Num(ore.PerStep)}/step)"
                : $"{Num(Eval(ore))} t";
            rows.Add(Row("ORE", oreText, Theme.Good));
        }

        if (part.Bay is { } bay)
        {
            rows.Add(Row("DRONES", $"{bay.Capacity} kept  {bay.LaunchRate} leave at once", Theme.Good));
            rows.Add(Row("REBUILD", $"{Num(bay.RebuildSeconds)} s a lost drone", Theme.Text));
            rows.Add(Row("CARRY", $"{Num(bay.CarryKg / 1000)} t a drone", Theme.Text));
            rows.Add(Row("HATCH", $"{IntakeSide(bay.Face)} face  {Num(IntakeMetres(resolved, bay.Face, 0))} × {Num(IntakeMetres(resolved, bay.Face, 1))} m", Theme.Good));
        }

        if (part.Scanner is { } scanner)
        {
            rows.Add(Row("SCANNER", $"{scanner.Quality}  {Num(scanner.Range)} m", Theme.Good));
            rows.Add(Row("SCAN", $"{Num(scanner.ScanSeconds)} s at {Num(scanner.PowerDraw)} MW", Theme.Text));
            rows.Add(Row("COOLDOWN", $"{Num(scanner.CooldownSeconds)} s", Theme.Text));
            if (scanner.Filter) rows.Add(Row("FILTER", "Size and ore", Theme.Info));
        }

        if (part.Figures.TryGetValue(PartDefinition.SensorFigure, out var sensor))
            rows.Add(Row("SENSOR", $"{Num(Eval(sensor))} km", Theme.Good));

        // Bounding dimensions of the part's real collision boxes at default length.
        int minX = int.MaxValue, minY = int.MaxValue, minZ = int.MaxValue;
        int maxX = int.MinValue, maxY = int.MinValue, maxZ = int.MinValue;
        for (var b = 0; b < part.Boxes.Length; b++)
        {
            var box = resolved.Box(b);
            minX = Math.Min(minX, box.Min.X);
            minY = Math.Min(minY, box.Min.Y);
            minZ = Math.Min(minZ, box.Min.Z);
            maxX = Math.Max(maxX, box.Max.X);
            maxY = Math.Max(maxY, box.Max.Y);
            maxZ = Math.Max(maxZ, box.Max.Z);
        }
        rows.Add(Row("SIZE", $"{Num((maxX - minX) / 1000.0)} × {Num((maxY - minY) / 1000.0)} × {Num((maxZ - minZ) / 1000.0)} m", Theme.Text));

        if (part.Length is { } len)
        {
            var minM = len.MinSteps * len.StepMm / 1000.0;
            var maxM = len.MaxSteps * len.StepMm / 1000.0;
            var stepM = len.StepMm / 1000.0;
            rows.Add(Row("LENGTH", $"{Num(minM)}–{Num(maxM)} m ({Num(stepM)} m step)", Theme.TextDim));
        }

        // Mounting / joints offered by the part's real nodes and bay slot layouts.
        if (part.Module is { } mod)
        {
            var mount = !mod.External
                ? $"{part.Size} bay only"
                : mod.RequiresBayToRun
                    ? $"{part.Size} bay (surface off)"
                    : $"{part.Size} bay or surface";
            rows.Add(Row("MOUNT", mount, Theme.Info));
        }
        else if (part.Nodes.Length == 1 && part.Nodes[0].OnSurface)
        {
            rows.Add(Row("MOUNT", $"Surface or {part.Nodes[0].Size} stack", Theme.Info));
        }
        else
        {
            var stackSummary = SummarizeNodes(catalog, part, PartJoin.Stack);
            if (stackSummary.Length > 0)
                rows.Add(Row("STACK", stackSummary, Theme.TextDim));

            var surfaceSummary = SummarizeNodes(catalog, part, PartJoin.Surface, out var surfaceCount);
            if (surfaceCount > 0)
                rows.Add(Row("SURFACE", $"{surfaceSummary} {(surfaceCount == 1 ? "pad" : "pads")}", Theme.TextDim));

            if (part.Role == "serviceBay" && catalog.Sizes.TryGetValue(part.Size, out var sizeInfo) && sizeInfo.Fits.Count > 0)
            {
                var fitEntries = sizeInfo.Fits
                    .OrderByDescending(f => catalog.Sizes[f.Key].WidthMm)
                    .ThenBy(f => f.Key, StringComparer.Ordinal)
                    .Select(f => $"{f.Value}×{f.Key}");
                rows.Add(Row("BAY SLOTS", string.Join(" or ", fitEntries), Theme.Info));
            }
        }

        // Role figures directly from the catalogue definition; never invent placeholder stats.
        if (!string.IsNullOrWhiteSpace(part.Fuel))
        {
            var fuel = char.ToUpperInvariant(part.Fuel[0]) + part.Fuel[1..];
            rows.Add(Row("FUEL", fuel, Theme.TextDim));
        }

        var nozzles = part.Nozzles.IsDefault ? 0 : part.Nozzles.Length;
        if (nozzles > 0)
            rows.Add(Row("NOZZLES", nozzles.ToString(CultureInfo.InvariantCulture), Theme.TextDim));

        var perJet = nozzles > 1;
        if (part.Figures.TryGetValue("thrust", out var thrust))
            rows.Add(Row("THRUST", $"{Num(Eval(thrust))} {(perJet ? "kN/jet" : "kN")}", Theme.Accent));

        if (part.Figures.TryGetValue("burn", out var burn) && Eval(burn) > 0)
            rows.Add(Row("FUEL BURN", $"{Num(Eval(burn))} {(perJet ? "kg/s/jet" : "kg/s")}", Theme.Text));

        if (part.Figures.TryGetValue("capacity", out var cap))
        {
            var capText = part.Length is not null && cap.PerStep > 0
                ? $"{Num(Eval(cap))} t (+{Num(cap.PerStep)}/step)"
                : $"{Num(Eval(cap))} t";
            rows.Add(Row("CAPACITY", capText, Theme.Accent));
        }

        if (part.Figures.TryGetValue("generation", out var gen))
            rows.Add(Row("GENERATION", $"{Num(Eval(gen))} MW", Theme.Good));

        if (part.Figures.TryGetValue("storage", out var storage))
            rows.Add(Row("STORAGE", $"{Num(Eval(storage))} MJ", Theme.Good));

        if (part.Figures.TryGetValue("torque", out var torque))
            rows.Add(Row("TORQUE", $"{Num(Eval(torque))} kN·m", Theme.Accent));

        if (part.Figures.TryGetValue("shield", out var shield))
            rows.Add(Row("SHIELD", $"{Num(Eval(shield))} hp", Theme.Good));

        if (part.Figures.TryGetValue("shieldRecharge", out var recharge))
            rows.Add(Row("RECHARGE", $"{Num(Eval(recharge))} hp/s", Theme.Good));

        if (part.Figures.TryGetValue("power", out var power) && Eval(power) > 0)
            rows.Add(Row("POWER DRAW", $"{Num(Eval(power))} {(perJet ? "MW/jet" : "MW")}", Theme.Text));

        foreach (var entry in part.Figures.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            if (entry.Key is "mass" or "thrust" or "burn" or "capacity" or "generation" or "storage" or "torque" or "power" or "shield" or "shieldRecharge" or PartMining.OreFigure or PartDefinition.SensorFigure)
                continue;
            var valText = part.Length is not null && entry.Value.PerStep > 0
                ? $"{Num(Eval(entry.Value))} (+{Num(entry.Value.PerStep)}/step)"
                : Num(Eval(entry.Value));
            rows.Add(Row(entry.Key.ToUpperInvariant(), valText, Theme.Text));
        }

        return new WorkshopPartSpec(card.TitleText, card.DescriptionText, sizeLabels, activeSize, rows.ToArray());
    }

    /// <summary>The side of a hopper its intake is on, as a player names it.</summary>
    private static string IntakeSide(BlockFacing face) => face switch
    {
        BlockFacing.Up => "Top",
        BlockFacing.Down => "Bottom",
        BlockFacing.Left => "Port",
        BlockFacing.Right => "Starboard",
        BlockFacing.Front => "Fore",
        _ => "Aft",
    };

    /// <summary>One side of a hopper's intake face in metres: the first or the second of the box's two axes that lie in it.</summary>
    private static double IntakeMetres(ResolvedPart part, BlockFacing face, int side)
    {
        var box = part.Box(0);
        var axis = Facings.Axis(face);
        Span<int> sides = [box.Max.X - box.Min.X, box.Max.Y - box.Min.Y, box.Max.Z - box.Min.Z];
        var first = axis == 0 ? 1 : 0;
        var second = axis == 2 ? 1 : 2;
        return sides[side == 0 ? first : second] / 1000.0;
    }

    private static WorkshopStatRow Row(string label, string value, uint tone) =>
        new(Encoding.UTF8.GetBytes(label), Encoding.UTF8.GetBytes(value), tone);

    private static List<string> CollectSizes(PartCatalog catalog, string id)
    {
        var list = new List<string>(4);
        foreach (var p in catalog.Parts)
            if (p.Id == id && !list.Contains(p.Size))
                list.Add(p.Size);
        list.Sort((a, b) =>
        {
            var cmp = catalog.Sizes[a].WidthMm.CompareTo(catalog.Sizes[b].WidthMm);
            return cmp != 0 ? cmp : string.CompareOrdinal(a, b);
        });
        return list;
    }

    private static string SummarizeNodes(PartCatalog catalog, PartDefinition part, PartJoin kind) =>
        SummarizeNodes(catalog, part, kind, out _);

    private static string SummarizeNodes(PartCatalog catalog, PartDefinition part, PartJoin kind, out int total)
    {
        total = 0;
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var node in part.Nodes)
        {
            if (node.Kind != kind)
                continue;
            total++;
            counts[node.Size] = counts.GetValueOrDefault(node.Size) + 1;
        }
        if (counts.Count == 0)
            return "";
        var ordered = counts
            .OrderByDescending(c => catalog.Sizes[c.Key].WidthMm)
            .ThenBy(c => c.Key, StringComparer.Ordinal)
            .Select(c => $"{c.Value}×{c.Key}");
        return string.Join(", ", ordered);
    }
}

/// <summary>
/// Font-free timing and placement logic for the workshop part card hover panel: tracks pointer rest time on a
/// card, hides immediately while a part is held or dragged, and clamps the panel to the right of the left panel
/// inside the viewport without overlapping the card list or the pointer.
/// </summary>
internal sealed class WorkshopCardHover
{
    /// <summary>Catalog index of the first variant of the currently hovered card, or -1 for none.</summary>
    public int CardIndex { get; private set; } = -1;

    /// <summary>Catalog index of the specific size variant currently shown, or -1 for none.</summary>
    public int VariantIndex { get; private set; } = -1;

    /// <summary>Screen Y coordinate of the top edge of the hovered card.</summary>
    public float CardTop { get; private set; }

    /// <summary>Seconds the pointer has rested on <see cref="CardIndex"/>.</summary>
    public float Elapsed { get; private set; }

    /// <summary>True when the pointer has rested long enough for the hover info panel to be shown.</summary>
    public bool Visible { get; private set; }

    /// <summary>Clears any active hover state and resets the rest timer.</summary>
    public void Reset()
    {
        CardIndex = -1;
        VariantIndex = -1;
        CardTop = 0f;
        Elapsed = 0f;
        Visible = false;
    }

    /// <summary>
    /// Advances the hover state for this frame. Switching to a different card resets the rest timer; moving onto
    /// a size chip of the same card updates <see cref="VariantIndex"/> without resetting the timer. Suppression
    /// (holding a part, dragging, open dialog, or pressed button) hides and resets immediately.
    /// </summary>
    public void Update(int cardIndex, int variantIndex, float cardTop, float dt, float delaySeconds, bool suppressed)
    {
        if (suppressed || cardIndex < 0 || variantIndex < 0)
        {
            Reset();
            return;
        }

        if (cardIndex != CardIndex)
        {
            CardIndex = cardIndex;
            VariantIndex = variantIndex;
            CardTop = cardTop;
            Elapsed = 0f;
            Visible = false;
            return;
        }

        VariantIndex = variantIndex;
        CardTop = cardTop;
        Elapsed += MathF.Max(0f, dt);
        Visible = Elapsed >= delaySeconds;
    }

    /// <summary>Forces the hover panel open for a scripted capture view without requiring a real pointer.</summary>
    public void ShowScripted(int cardIndex, int variantIndex, float cardTop, float delaySeconds)
    {
        CardIndex = cardIndex;
        VariantIndex = variantIndex;
        CardTop = cardTop;
        Elapsed = delaySeconds;
        Visible = cardIndex >= 0 && variantIndex >= 0;
    }

    /// <summary>
    /// Computes the vertical room available beside the left panel (preferring above the bottom bar, falling back
    /// to the full screen below the top bar on short windows).
    /// </summary>
    public static void VerticalBounds(in HudRect palette, in HudRect bar, float2 display, float scale, float gap,
        out float minTop, out float aboveBarBottom, out float screenBottom)
    {
        var margin = MathF.Min(MathF.Round(HudLayout.Margin * scale), MathF.Round(display.X * 0.02f));
        minTop = MathF.Max(palette.Top, HudLayout.TopBarBottom(scale) + gap);
        aboveBarBottom = MathF.Max(minTop, bar.Top - gap);
        screenBottom = MathF.Max(minTop, display.Y - margin);
    }

    /// <summary>
    /// Places the hover panel to the right of <paramref name="palette"/>, top-aligned with <paramref name="cardTop"/>
    /// and clamped to the screen. Never overlaps <paramref name="palette"/> and, when <paramref name="checkPointer"/>
    /// is true, returns false if the resulting rectangle would lie under <paramref name="pointer"/>.
    /// </summary>
    public static bool Place(
        in HudRect palette,
        in HudRect bar,
        float2 display,
        float scale,
        float cardTop,
        float desiredWidth,
        float desiredHeight,
        float gap,
        float2 pointer,
        out HudRect rect,
        bool checkPointer = true)
    {
        rect = default;
        var margin = MathF.Min(MathF.Round(HudLayout.Margin * scale), MathF.Round(display.X * 0.02f));
        var left = MathF.Round(palette.Right + gap);
        var maxRight = MathF.Max(left, display.X - margin);
        var width = MathF.Min(MathF.Round(desiredWidth), MathF.Max(0f, maxRight - left));
        if (width < MathF.Round(120f * scale))
            return false;

        VerticalBounds(palette, bar, display, scale, gap, out var minTop, out var aboveBarBottom, out var screenBottom);
        var maxBottom = desiredHeight <= aboveBarBottom - minTop ? aboveBarBottom : screenBottom;
        var height = MathF.Min(MathF.Round(desiredHeight), MathF.Max(0f, maxBottom - minTop));
        if (height < 1f)
            return false;

        var top = Math.Clamp(MathF.Round(cardTop), minTop, MathF.Max(minTop, maxBottom - height));
        var candidate = new HudRect(left, top, left + width, top + height);
        if (checkPointer && candidate.Contains(pointer))
            return false;
        rect = candidate;
        return true;
    }
}
