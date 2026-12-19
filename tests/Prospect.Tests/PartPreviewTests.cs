using System.Numerics;
using System.Text;
using Brutal.Numerics;
using Prospect.Client.Render;
using Prospect.Client.Screens;
using Prospect.Client.World;
using Prospect.Engine.IO;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// Font-free checks for the part workshop's software rasteriser, preview atlas layout, real-figure specs
/// and hover info panel timing and placement rules.
/// </summary>
public sealed class PartPreviewTests
{
    private static readonly PartCatalog Catalog = PartShowcase.LoadCatalog();
    private static readonly ShipPartLook ShipLook = ShipPartLook.Load(AppPaths.Content("visuals", "ship_parts.json"));
    private static readonly WorkshopLook Look = WorkshopLook.Load(Catalog);

    private static (List<MeshVertex> Vertices, List<uint> Indices, ResolvedPart Resolved) BuildPart(PartDefinition def)
    {
        var resolved = def.ResolveDefault();
        var vertices = new List<MeshVertex>();
        var indices = new List<uint>();
        Assert.True(PropulsionModels.BuildShipPart(resolved, Catalog.Sizes, ShipLook, vertices, indices), $"{def.Id} {def.Size}");
        return (vertices, indices, resolved);
    }

    [Theory]
    [InlineData("seatPlate", 0)]
    [InlineData("wedgePlate", 15)]
    [InlineData("wedgePlate30", 30)]
    [InlineData("wedgePlate45", 45)]
    [InlineData("hardpoint", 0)]
    public void PlateCardsOfferUsableJoints(string id, int tilt)
    {
        var structure = Array.FindIndex(Look.Groups, group => group.Title == "Structure");
        foreach (var size in id == "seatPlate" ? new[] { "S", "M" } : new[] { "S" })
        {
            var plate = Assert.Single(Catalog.Parts.ToArray(), p => p.Id == id && p.Size == size);
            Assert.True(Look.Shows(plate, structure, ""));
            Assert.True(Look.Shows(plate, 0, "plate"));
            Assert.True(plate.Nodes[0].OnSurface);
            Assert.Equal(tilt, plate.Nodes[1].Angles.X);
            var branch = id == "hardpoint";
            Assert.Equal(branch ? PartJoin.Stack : PartJoin.Surface, plate.Nodes[1].Kind);
            Assert.False(plate.Nodes[1].OnSurface);
            PartInstance[] parts = [
                new("cockpit", size),
                new(id, size, 0, 0, new("top", "base")),
                branch ? new("truss", size, 2, 1, new("out", "nose")) : new("tractorBeam", size, 0, 1, new("top", "base"))
            ];
            Assert.True(PartRules.TryCreate(Catalog, parts, out var tree, out var error), error);
            Assert.False(PartOverlap.First(tree!, out _, out _));
        }
    }

    [Fact]
    public void RasteriserIsPureAndDeterministic()
    {
        var ids = new[] { "engine", "thruster", "serviceBay", "reactor", "truss", "seatPlate", "wedgePlate", "wedgePlate30", "wedgePlate45", "hardpoint" };
        var size = Look.Preview.CardAtlasPixels;
        foreach (var id in ids)
        {
            var def = Catalog.Parts.ToArray().First(p => p.Id == id);
            var (vertices, indices, resolved) = BuildPart(def);
            var upright = PartPreviewRasteriser.NeedsUpright(def);
            var flip = PartPreviewRasteriser.NeedsFaceFlip(resolved);

            var first = new byte[size * size * 4];
            var second = new byte[size * size * 4];
            PartPreviewRasteriser.RenderCell(vertices, indices, Look.Preview, upright, flip, first, size, 0, 0, size);
            PartPreviewRasteriser.RenderCell(vertices, indices, Look.Preview, upright, flip, second, size, 0, 0, size);

            Assert.True(first.AsSpan().SequenceEqual(second), $"Non-deterministic output for {def.Id} {def.Size}");
        }
    }

    [Fact]
    public void EveryPartFillsItsFrameWithinMarginStaysInCellAndLeavesTransparentCorners()
    {
        var cellSize = Look.Preview.CardAtlasPixels;
        const int Gutter = 6;
        var atlasW = cellSize + Gutter * 2;
        var atlasH = cellSize + Gutter * 2;
        const byte Sentinel = 0xAA;
        var buffer = new byte[atlasW * atlasH * 4];
        var scratch = new PartPreviewRasteriser.Scratch();
        var marginPx = Look.Preview.Margin * cellSize;
        var expectedMinSpan = cellSize * (1f - 2f * Look.Preview.Margin) - 4f;

        foreach (var def in Catalog.Parts)
        {
            var (vertices, indices, resolved) = BuildPart(def);
            Array.Fill(buffer, Sentinel);

            PartPreviewRasteriser.RenderCell(
                vertices,
                indices,
                Look.Preview,
                PartPreviewRasteriser.NeedsUpright(def),
                PartPreviewRasteriser.NeedsFaceFlip(resolved),
                buffer,
                atlasW,
                Gutter,
                Gutter,
                cellSize,
                scratch);

            // Nothing outside the cell rectangle may be touched.
            for (var y = 0; y < atlasH; y++)
            {
                for (var x = 0; x < atlasW; x++)
                {
                    if (x >= Gutter && x < Gutter + cellSize && y >= Gutter && y < Gutter + cellSize)
                        continue;
                    var idx = (y * atlasW + x) * 4;
                    Assert.True(buffer[idx] == Sentinel && buffer[idx + 1] == Sentinel && buffer[idx + 2] == Sentinel && buffer[idx + 3] == Sentinel,
                        $"{def.Id} {def.Size} wrote outside its cell at ({x},{y})");
                }
            }

            // All four corners of the cell stay completely transparent.
            foreach (var (cx, cy) in new[] { (0, 0), (cellSize - 1, 0), (0, cellSize - 1), (cellSize - 1, cellSize - 1) })
            {
                var idx = ((Gutter + cy) * atlasW + (Gutter + cx)) * 4;
                Assert.Equal(0, buffer[idx + 3]);
                Assert.Equal(0, buffer[idx]);
                Assert.Equal(0, buffer[idx + 1]);
                Assert.Equal(0, buffer[idx + 2]);
            }

            // Every covered pixel lies within the margin and the part spans across its fitted frame.
            int minX = cellSize, maxX = -1, minY = cellSize, maxY = -1, covered = 0;
            var distinctLum = new HashSet<int>();
            for (var y = 0; y < cellSize; y++)
            {
                for (var x = 0; x < cellSize; x++)
                {
                    var idx = ((Gutter + y) * atlasW + (Gutter + x)) * 4;
                    if (buffer[idx + 3] == 0)
                        continue;
                    covered++;
                    minX = Math.Min(minX, x);
                    maxX = Math.Max(maxX, x);
                    minY = Math.Min(minY, y);
                    maxY = Math.Max(maxY, y);
                    distinctLum.Add((buffer[idx] + buffer[idx + 1] + buffer[idx + 2]) / 12);
                }
            }

            Assert.True(covered > cellSize * cellSize / 16, $"{def.Id} {def.Size} covered too few pixels ({covered})");
            Assert.True(minX >= marginPx - 2f && maxX <= cellSize - 1 - marginPx + 2f,
                $"{def.Id} {def.Size} X bounds [{minX},{maxX}] exceeded margin {marginPx:F1}");
            Assert.True(minY >= marginPx - 2f && maxY <= cellSize - 1 - marginPx + 2f,
                $"{def.Id} {def.Size} Y bounds [{minY},{maxY}] exceeded margin {marginPx:F1}");
            var spanX = maxX - minX + 1;
            var spanY = maxY - minY + 1;
            Assert.True(Math.Max(spanX, spanY) >= expectedMinSpan,
                $"{def.Id} {def.Size} span ({spanX}x{spanY}) did not fill frame (expected >= {expectedMinSpan:F1})");
            Assert.True(distinctLum.Count >= 4, $"{def.Id} {def.Size} rendered flat ({distinctLum.Count} tones)");
        }
    }

    [Fact]
    public void RasteriserDecodesPaintAndTreatsEmissiveFacetsAsLit()
    {
        // A quad facing directly along +Z viewed straight on (yaw 0, pitch 0); diffuse light off-axis so specular does not wash out albedo.
        var backLit = Look.Preview with { Yaw = 0f, Pitch = 0f, Fov = 0f, LightYaw = 180f, LightPitch = 0f, FillLight = 0f, RimLight = 0f };
        var diffuseLit = Look.Preview with { Yaw = 0f, Pitch = 0f, Fov = 0f, LightYaw = -32f, LightPitch = 36f };
        const int Size = 48;

        static (List<MeshVertex> V, List<uint> I) Quad(float tag)
        {
            var n = new float3(0f, 0f, tag);
            var v = new List<MeshVertex>
            {
                new() { Position = new float3(-1f, -1f, 0f), Normal = n },
                new() { Position = new float3(1f, -1f, 0f), Normal = n },
                new() { Position = new float3(1f, 1f, 0f), Normal = n },
                new() { Position = new float3(-1f, 1f, 0f), Normal = n },
            };
            return (v, [0u, 1u, 2u, 0u, 2u, 3u]);
        }

        // Painted red-orange quad illuminated from the front must read strongly red over blue.
        var (pv, pi) = Quad(PropulsionModels.Paint([0.92f, 0.12f, 0.04f]));
        var painted = new byte[Size * Size * 4];
        PartPreviewRasteriser.RenderCell(pv, pi, diffuseLit, false, false, painted, Size, 0, 0, Size);
        var center = (Size / 2 * Size + Size / 2) * 4;
        Assert.Equal(255, painted[center + 3]);
        Assert.True(painted[center] > painted[center + 1] + 50 && painted[center] > painted[center + 2] + 80,
            $"Painted colour not decoded: RGB=({painted[center]},{painted[center + 1]},{painted[center + 2]})");

        // Emissive cyan quad with key light behind it and zero fill/rim must still glow brightly.
        var (ev, ei) = Quad(PropulsionModels.Glow([0.1f, 0.9f, 1.0f], 1f));
        var emissive = new byte[Size * Size * 4];
        PartPreviewRasteriser.RenderCell(ev, ei, backLit, false, false, emissive, Size, 0, 0, Size);
        Assert.Equal(255, emissive[center + 3]);
        Assert.True(emissive[center + 1] > 180 && emissive[center + 2] > 180,
            $"Emissive facet did not stay lit: RGB=({emissive[center]},{emissive[center + 1]},{emissive[center + 2]})");
    }

    [Fact]
    public void AtlasLayoutHoldsCatalogueScalesForGrowthAndRefusesOverflow()
    {
        foreach (var count in new[] { Catalog.Parts.Length, 100, 200 })
        {
            Assert.True(PartPreviewAtlas.TryPlan(count, Look.Preview, out var plan), $"Failed to fit {count} parts");
            Assert.InRange(plan.Width, 1, Look.Preview.MaxAtlasPixels);
            Assert.InRange(plan.Height, 1, Look.Preview.MaxAtlasPixels);

            // Verify every hover and card cell sits inside the atlas with at least CellPadding between all pairs.
            var rects = new (int X, int Y, int S)[count * 2];
            for (var i = 0; i < count; i++)
            {
                var c = plan.Cell(i);
                rects[i * 2] = (c.HoverX, c.HoverY, c.HoverSize);
                rects[i * 2 + 1] = (c.CardX, c.CardY, c.CardSize);
            }
            var pad = Look.Preview.CellPadding;
            foreach (var r in rects)
            {
                Assert.True(r.X >= pad && r.Y >= pad);
                Assert.True(r.X + r.S + pad <= plan.Width);
                Assert.True(r.Y + r.S + pad <= plan.Height);
            }
            for (var a = 0; a < rects.Length; a++)
            {
                for (var b = a + 1; b < rects.Length; b++)
                {
                    var ra = rects[a];
                    var rb = rects[b];
                    var separated = ra.X + ra.S + pad <= rb.X || rb.X + rb.S + pad <= ra.X
                        || ra.Y + ra.S + pad <= rb.Y || rb.Y + rb.S + pad <= ra.Y;
                    Assert.True(separated, $"Cells {a} and {b} overlap or violate gutter padding");
                }
            }
        }

        // Refuses when the catalogue cannot fit inside MaxAtlasPixels.
        Assert.False(PartPreviewAtlas.TryPlan(0, Look.Preview, out _));
        Assert.False(PartPreviewAtlas.TryPlan(1000, Look.Preview, out _));
        var tinyAtlas = Look with { Preview = Look.Preview with { MaxAtlasPixels = 256 } };
        Assert.False(PartPreviewAtlas.TryPlan(Catalog.Parts.Length, tinyAtlas.Preview, out _));
        Assert.False(tinyAtlas.Covers(Catalog));
        Assert.Throws<InvalidDataException>(() => PartPreviewAtlas.Build(Catalog, ShipLook, tinyAtlas.Preview));
    }

    [Fact]
    public void BuiltAtlasCoversEveryShippedPartWithValidUvsAndNonEmptyCells()
    {
        var atlas = PartPreviewAtlas.Build(Catalog, ShipLook, Look.Preview);
        Assert.Equal(Catalog.Parts.Length, atlas.Entries.Length);
        var sheet = new PartPreviewSheet(atlas.Entries, default);

        for (var i = 0; i < Catalog.Parts.Length; i++)
        {
            var def = Catalog.Parts[i];
            Assert.True(sheet.TryGetCard(i, def, out var cMin, out var cMax), $"Missing card picture for {def.Id} {def.Size}");
            Assert.True(sheet.TryGetHover(i, def, out var hMin, out var hMax), $"Missing hover picture for {def.Id} {def.Size}");
            Assert.True(cMin.X > 0f && cMin.Y > 0f && cMax.X < 1f && cMax.Y < 1f && cMax.X > cMin.X && cMax.Y > cMin.Y);
            Assert.True(hMin.X > 0f && hMin.Y > 0f && hMax.X < 1f && hMax.Y < 1f && hMax.X > hMin.X && hMax.Y > hMin.Y);

            // Sample inside the hover cell to confirm pixels were actually rasterised.
            var hx0 = (int)MathF.Round(hMin.X * atlas.Width);
            var hy0 = (int)MathF.Round(hMin.Y * atlas.Height);
            var hx1 = (int)MathF.Round(hMax.X * atlas.Width);
            var hy1 = (int)MathF.Round(hMax.Y * atlas.Height);
            var opaque = 0;
            for (var y = hy0; y < hy1; y++)
                for (var x = hx0; x < hx1; x++)
                    if (atlas.Pixels[(y * atlas.Width + x) * 4 + 3] > 0)
                        opaque++;
            Assert.True(opaque > 100, $"Hover cell for {def.Id} {def.Size} appears blank");
        }
    }

    [Fact]
    public void HoverHelperRespectsRestTimeChipSwitchesAndSuppression()
    {
        var hover = new WorkshopCardHover();
        const float Delay = 0.25f;

        Assert.False(hover.Visible);
        hover.Update(cardIndex: 2, variantIndex: 2, cardTop: 200f, dt: 0.1f, delaySeconds: Delay, suppressed: false);
        Assert.False(hover.Visible);
        Assert.Equal(2, hover.CardIndex);

        hover.Update(2, 2, 200f, 0.15f, Delay, suppressed: false);
        Assert.False(hover.Visible);

        hover.Update(2, 2, 200f, 0.12f, Delay, suppressed: false);
        Assert.True(hover.Visible);
        Assert.Equal(2, hover.VariantIndex);

        // Moving onto another size chip of the same card updates the variant immediately without resetting the timer.
        hover.Update(cardIndex: 2, variantIndex: 3, cardTop: 200f, dt: 0.016f, delaySeconds: Delay, suppressed: false);
        Assert.True(hover.Visible);
        Assert.Equal(3, hover.VariantIndex);

        // Switching to a different card resets the rest delay.
        hover.Update(cardIndex: 5, variantIndex: 5, cardTop: 320f, dt: 0.016f, delaySeconds: Delay, suppressed: false);
        Assert.False(hover.Visible);
        Assert.Equal(0f, hover.Elapsed);

        hover.Update(5, 5, 320f, 0.30f, Delay, suppressed: false);
        Assert.True(hover.Visible);

        // Holding a part or starting a drag hides and resets immediately.
        hover.Update(5, 5, 320f, 0.016f, Delay, suppressed: true);
        Assert.False(hover.Visible);
        Assert.Equal(-1, hover.CardIndex);

        // Once unsuppressed, resting must start over before the panel returns.
        hover.Update(5, 5, 320f, 0.10f, Delay, suppressed: false);
        Assert.False(hover.Visible);
        hover.Update(5, 5, 320f, 0.26f, Delay, suppressed: false);
        Assert.True(hover.Visible);

        // Leaving all cards clears immediately.
        hover.Update(-1, -1, 0f, 0.016f, Delay, suppressed: false);
        Assert.False(hover.Visible);
    }

    [Theory]
    [InlineData(960, 540, 1)]
    [InlineData(960, 540, 2)]
    [InlineData(1280, 720, 1)]
    [InlineData(1280, 720, 2)]
    [InlineData(1655, 688, 2)]
    [InlineData(1920, 1080, 1)]
    [InlineData(1920, 1080, 2)]
    public void HoverPlacementAvoidsCardListPointerAndScreenEdges(float width, float height, float scale)
    {
        var display = new float2(width, height);
        var layout = EditorLayout.Of(display, scale);
        var gap = MathF.Round(Look.Preview.HoverGap * scale);
        var panelW = MathF.Round(Look.Preview.HoverPanelWidth * scale);
        var panelH = MathF.Round(240f * scale);
        var pointerInPalette = new float2((layout.Parts.Left + layout.Parts.Right) * 0.5f, (layout.Parts.Top + layout.Parts.Bottom) * 0.5f);

        foreach (var cardTop in new[] { layout.Parts.Top - 40f, layout.Parts.Top + 100f, layout.Parts.Bottom - 20f, height + 50f })
        {
            Assert.True(WorkshopCardHover.Place(layout.Parts, layout.Bar, display, scale, cardTop, panelW, panelH, gap, pointerInPalette, out var rect));
            Assert.True(rect.Left >= layout.Parts.Right + gap - 0.5f, "Hover panel overlapped the left panel");
            Assert.True(rect.Right <= width, "Hover panel left the right edge of the screen");
            Assert.True(rect.Top >= HudLayout.TopBarBottom(scale), "Hover panel overlapped the top bar");
            Assert.True(rect.Bottom <= height, "Hover panel left the bottom edge of the screen");
            Assert.False(rect.Contains(pointerInPalette), "Hover panel appeared under the pointer");
        }

        // Top-aligned with the card when vertically unobstructed.
        var midCardTop = MathF.Round(layout.Parts.Top + 40f * scale);
        if (midCardTop + panelH <= layout.Bar.Top - gap)
        {
            Assert.True(WorkshopCardHover.Place(layout.Parts, layout.Bar, display, scale, midCardTop, panelW, panelH, gap, pointerInPalette, out var aligned));
            Assert.Equal(midCardTop, aligned.Top);
        }

        // Never shown if the pointer somehow lies inside the candidate panel rectangle.
        Assert.True(WorkshopCardHover.Place(layout.Parts, layout.Bar, display, scale, layout.Parts.Top + 20f, panelW, panelH, gap, pointerInPalette, out var placed));
        var insidePanel = new float2((placed.Left + placed.Right) * 0.5f, (placed.Top + placed.Bottom) * 0.5f);
        Assert.False(WorkshopCardHover.Place(layout.Parts, layout.Bar, display, scale, layout.Parts.Top + 20f, panelW, panelH, gap, insidePanel, out _));
    }

    [Fact]
    public void PartSpecsIncludeOnlyRealCatalogueFigures()
    {
        var specs = WorkshopPartSpec.BuildAll(Catalog, Look);
        Assert.Equal(Catalog.Parts.Length, specs.Length);

        Dictionary<string, string> RowsOf(string id, string size)
        {
            for (var i = 0; i < Catalog.Parts.Length; i++)
                if (Catalog.Parts[i].Id == id && Catalog.Parts[i].Size == size)
                    return specs[i].Rows.ToDictionary(r => Encoding.UTF8.GetString(r.Label), r => Encoding.UTF8.GetString(r.Value));
            throw new InvalidOperationException($"{id} {size} not found");
        }

        var engine = RowsOf("engine", "M");
        Assert.Equal("6.4 t", engine["MASS"]);
        Assert.Equal("4 × 4 × 5.8 m", engine["SIZE"]);
        Assert.Equal("1×M", engine["STACK"]);
        Assert.Equal("Bipropellant", engine["FUEL"]);
        Assert.Equal("1", engine["NOZZLES"]);
        Assert.Equal("480 kN", engine["THRUST"]);
        Assert.Equal("12 kg/s", engine["FUEL BURN"]);
        Assert.Equal("8 MW", engine["POWER DRAW"]);
        Assert.False(engine.ContainsKey("CAPACITY"));
        Assert.False(engine.ContainsKey("GENERATION"));
        Assert.False(engine.ContainsKey("LENGTH"));

        var thruster = RowsOf("thruster", "S");
        Assert.Equal("5", thruster["NOZZLES"]);
        Assert.Equal("4 kN/jet", thruster["THRUST"]);
        Assert.Equal("Surface or S stack", thruster["MOUNT"]);

        var bay = RowsOf("serviceBay", "M");
        Assert.Equal("1×M or 2×S", bay["BAY SLOTS"]);
        Assert.Equal("2×M pads", bay["SURFACE"]);
        Assert.False(bay.ContainsKey("THRUST"));

        var truss = RowsOf("truss", "M");
        Assert.Equal("2×M, 2×S", truss["STACK"]);
        Assert.True(truss.ContainsKey("LENGTH"));

        var shield = RowsOf("shield", "S");
        Assert.Equal(["MASS", "SIZE", "MOUNT", "SHIELD", "RECHARGE", "POWER DRAW"], shield.Keys.ToArray());

        var tank = RowsOf("tank", "M");
        Assert.Contains("+10.4/step", tank["CAPACITY"]);
        Assert.Contains("+1.4/step", tank["MASS"]);
    }

    [Fact]
    public void PreviewLookRejectsInvalidFigures()
    {
        var p = Look.Preview;
        Assert.True(p.Valid());
        Assert.False((p with { CardPixels = 0 }).Valid());
        Assert.False((p with { CardAtlasPixels = 300, HoverAtlasPixels = 224 }).Valid());
        Assert.False((p with { Supersample = 0 }).Valid());
        Assert.False((p with { Supersample = 5 }).Valid());
        Assert.False((p with { Margin = 0.5f }).Valid());
        Assert.False((p with { Pitch = 90f }).Valid());
        Assert.False((p with { KeyLight = float.NaN }).Valid());
        Assert.False((p with { HoverDelaySeconds = 0f }).Valid());
        Assert.False((p with { HoverPanelWidth = 50f }).Valid());
        Assert.False((Look with { Preview = p with { Supersample = 0 } }).Valid());
    }
}
