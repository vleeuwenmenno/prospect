using Brutal.ImGuiApi;
using Brutal.Numerics;
using Prospect.Client.World;
using Prospect.Game.World;

namespace Prospect.Client.Render;

/// <summary>Pixel rectangles of one catalogue entry inside the single preview atlas.</summary>
internal readonly record struct PartPreviewCell(
    int HoverX,
    int HoverY,
    int HoverSize,
    int CardX,
    int CardY,
    int CardSize);

/// <summary>Planned dimensions and non-overlapping cell positions for a preview atlas.</summary>
internal readonly record struct PartPreviewPlan(
    int Width,
    int Height,
    int Count,
    int HoverCols,
    int HoverBandHeight,
    int HoverSize,
    int CardCols,
    int CardSize,
    int Padding)
{
    /// <summary>Returns the hover and card pixel cells for entry <paramref name="index"/>.</summary>
    public PartPreviewCell Cell(int index)
    {
        if ((uint)index >= (uint)Count)
            throw new ArgumentOutOfRangeException(nameof(index));
        var hStep = HoverSize + Padding;
        var cStep = CardSize + Padding;
        return new PartPreviewCell(
            Padding + index % HoverCols * hStep,
            Padding + index / HoverCols * hStep,
            HoverSize,
            Padding + index % CardCols * cStep,
            HoverBandHeight + index / CardCols * cStep,
            CardSize);
    }
}

/// <summary>Precomputed UV coordinates for one catalogue entry in the uploaded preview atlas.</summary>
internal readonly record struct PartPreviewEntry(
    string Id,
    string Size,
    bool HasPicture,
    float2 CardUvMin,
    float2 CardUvMax,
    float2 HoverUvMin,
    float2 HoverUvMax);

/// <summary>
/// CPU-built preview atlas ready to upload to a single <see cref="Texture2D"/>. Packs every catalogue entry's hover
/// and card images into one RGBA8 image with a transparent gutter between cells so linear filtering never bleeds.
/// </summary>
internal sealed class PartPreviewAtlas
{
    public int Width { get; }
    public int Height { get; }
    public byte[] Pixels { get; }
    public PartPreviewEntry[] Entries { get; }

    private PartPreviewAtlas(int width, int height, byte[] pixels, PartPreviewEntry[] entries)
    {
        Width = width;
        Height = height;
        Pixels = pixels;
        Entries = entries;
    }

    /// <summary>
    /// Sizes an atlas from the catalogue entry count and look figures. Returns false when the catalogue cannot fit
    /// inside <see cref="WorkshopPreviewLook.MaxAtlasPixels"/>.
    /// </summary>
    public static bool TryPlan(int count, WorkshopPreviewLook look, out PartPreviewPlan plan)
    {
        plan = default;
        if (count < 1 || look is null || !look.Valid())
            return false;

        var pad = look.CellPadding;
        var hSize = look.HoverAtlasPixels;
        var cSize = look.CardAtlasPixels;
        var maxDim = look.MaxAtlasPixels;
        var hStep = hSize + pad;
        var cStep = cSize + pad;

        var maxHoverCols = (maxDim - pad) / hStep;
        if (maxHoverCols < 1)
            return false;

        // Aim for a roughly square texture so GPU memory stays compact, then widen up to maxHoverCols if needed.
        var area = (double)count * ((double)hStep * hStep + (double)cStep * cStep);
        var idealCols = (int)Math.Ceiling((Math.Sqrt(area) - pad) / hStep);
        var hoverCols = Math.Clamp(idealCols, 1, Math.Min(count, maxHoverCols));

        if (!TryLayout(count, hoverCols, hSize, cSize, pad, maxDim, out plan))
        {
            var widestCols = Math.Min(count, maxHoverCols);
            if (widestCols == hoverCols || !TryLayout(count, widestCols, hSize, cSize, pad, maxDim, out plan))
                return false;
        }
        return true;
    }

    private static bool TryLayout(
        int count,
        int hoverCols,
        int hSize,
        int cSize,
        int pad,
        int maxDim,
        out PartPreviewPlan plan)
    {
        plan = default;
        var hStep = hSize + pad;
        var cStep = cSize + pad;
        var rawWidth = pad + hoverCols * hStep;
        var width = (rawWidth + 3) & ~3;
        if (width > maxDim)
        {
            if (rawWidth > maxDim)
                return false;
            width = rawWidth;
        }

        var hoverRows = (count + hoverCols - 1) / hoverCols;
        var hoverBandHeight = pad + hoverRows * hStep;
        var cardCols = (width - pad) / cStep;
        if (cardCols < 1)
            return false;
        var cardRows = (count + cardCols - 1) / cardCols;
        var rawHeight = hoverBandHeight + cardRows * cStep;
        var height = (rawHeight + 3) & ~3;
        if (height > maxDim)
        {
            if (rawHeight > maxDim)
                return false;
            height = rawHeight;
        }

        plan = new PartPreviewPlan(width, height, count, hoverCols, hoverBandHeight, hSize, cardCols, cSize, pad);
        return true;
    }

    /// <summary>
    /// Builds and rasterises every catalogue entry at its default length into one RGBA8 atlas on the calling thread
    /// (intended for a worker job). Throws <see cref="InvalidDataException"/> if the catalogue does not fit.
    /// </summary>
    public static PartPreviewAtlas Build(PartCatalog catalog, ShipPartLook shipLook, WorkshopPreviewLook previewLook)
    {
        var parts = catalog.Parts;
        if (!TryPlan(parts.Length, previewLook, out var plan))
            throw new InvalidDataException($"Part preview atlas cannot fit {parts.Length} catalogue entries within {previewLook.MaxAtlasPixels} px.");

        var pixels = new byte[checked(plan.Width * plan.Height * 4)];
        var entries = new PartPreviewEntry[parts.Length];
        var scratch = new PartPreviewRasteriser.Scratch();
        var vertices = new List<MeshVertex>(2048);
        var indices = new List<uint>(4096);
        var invW = 1f / plan.Width;
        var invH = 1f / plan.Height;

        for (var i = 0; i < parts.Length; i++)
        {
            var definition = parts[i];
            var resolved = definition.ResolveDefault();
            vertices.Clear();
            indices.Clear();
            var built = PropulsionModels.BuildShipPart(resolved, catalog.Sizes, shipLook, vertices, indices) && indices.Count >= 3;
            var cell = plan.Cell(i);
            if (built)
            {
                PartPreviewRasteriser.RenderPair(
                    vertices,
                    indices,
                    previewLook,
                    PartPreviewRasteriser.NeedsUpright(definition),
                    PartPreviewRasteriser.NeedsFaceFlip(resolved),
                    pixels,
                    plan.Width,
                    cell.HoverX,
                    cell.HoverY,
                    cell.HoverSize,
                    cell.CardX,
                    cell.CardY,
                    cell.CardSize,
                    scratch);
            }

            entries[i] = new PartPreviewEntry(
                definition.Id,
                definition.Size,
                built,
                new float2(cell.CardX * invW, cell.CardY * invH),
                new float2((cell.CardX + cell.CardSize) * invW, (cell.CardY + cell.CardSize) * invH),
                new float2(cell.HoverX * invW, cell.HoverY * invH),
                new float2((cell.HoverX + cell.HoverSize) * invW, (cell.HoverY + cell.HoverSize) * invH));
        }

        return new PartPreviewAtlas(plan.Width, plan.Height, pixels, entries);
    }
}

/// <summary>Uploaded preview atlas handle and zero-allocation UV lookup used by the workshop UI.</summary>
internal sealed class PartPreviewSheet
{
    private readonly PartPreviewEntry[] _entries;

    /// <summary>ImGui texture reference for the single atlas texture.</summary>
    public ImTextureRef Texture { get; }

    public PartPreviewSheet(PartPreviewEntry[] entries, ImTextureRef texture)
    {
        _entries = entries;
        Texture = texture;
    }

    /// <summary>Finds the card thumbnail UVs for <paramref name="part"/> without allocating; false if none exists.</summary>
    public bool TryGetCard(int catalogIndex, PartDefinition part, out float2 uvMin, out float2 uvMax)
    {
        var idx = Find(catalogIndex, part);
        if (idx < 0 || !_entries[idx].HasPicture)
        {
            uvMin = default;
            uvMax = default;
            return false;
        }
        ref readonly var e = ref _entries[idx];
        uvMin = e.CardUvMin;
        uvMax = e.CardUvMax;
        return true;
    }

    /// <summary>Finds the larger hover-panel UVs for <paramref name="part"/> without allocating; false if none exists.</summary>
    public bool TryGetHover(int catalogIndex, PartDefinition part, out float2 uvMin, out float2 uvMax)
    {
        var idx = Find(catalogIndex, part);
        if (idx < 0 || !_entries[idx].HasPicture)
        {
            uvMin = default;
            uvMax = default;
            return false;
        }
        ref readonly var e = ref _entries[idx];
        uvMin = e.HoverUvMin;
        uvMax = e.HoverUvMax;
        return true;
    }

    private int Find(int hint, PartDefinition part)
    {
        if ((uint)hint < (uint)_entries.Length
            && string.Equals(_entries[hint].Id, part.Id, StringComparison.Ordinal)
            && string.Equals(_entries[hint].Size, part.Size, StringComparison.Ordinal))
            return hint;
        for (var i = 0; i < _entries.Length; i++)
            if (string.Equals(_entries[i].Id, part.Id, StringComparison.Ordinal)
                && string.Equals(_entries[i].Size, part.Size, StringComparison.Ordinal))
                return i;
        return -1;
    }
}
