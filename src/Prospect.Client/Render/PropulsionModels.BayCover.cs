using System.Numerics;
using Prospect.Game.World;

namespace Prospect.Client.Render;

// The cover of a module bay whose cover is closed (PartOption.Cover): a builder of its own, added to the bay's model
// and never mixed into it, so the cover can be restyled without touching the bay. It is look only: the bay's hidden
// boxes, mass, shield shell and collision are the same open or closed.
internal static partial class PropulsionModels
{
    /// <summary>
    /// Adds a closed bay's cover: a flat-topped hood between the bay's two end bulkheads, standing over its walls and
    /// its lifting rails, so nothing of the well shows. Two door leaves meet along the middle of its top, hinged at
    /// its shoulders, with a latch a panel and a hazard band at each end. Every figure is the look's
    /// (<see cref="BayCoverLook"/>), a share of the class's half width. The modules under it are not drawn
    /// (<see cref="PartCovers"/>), so nothing of them can show through or fight with it.
    /// </summary>
    private static void BuildBayCover(ShipKit k, in ResolvedPart part)
    {
        var c = k.L.BayCover;
        var h = k.H;
        var end = Reach(part, out _);
        // Short of the bulkheads at both ends: the bolt heads on their backs stand in the gap, clear of the cover.
        var z0 = h * (k.L.Flange + c.EndGap);
        var z1 = end - z0;
        float w = c.HalfWidth * h, top = c.Top * h, low = c.Bottom * h, cut = c.Chamfer * h;
        float margin = c.Margin * h, seam = h * k.L.Seam, bevel = h * k.L.PanelBevel, band = c.Band * h;
        if (z1 - z0 < 4f * margin + 2f * band)
            return;

        // The shell is closed all round, its ends and its underside too: no view leads into the well.
        var g = k.Space;
        Span<Vector2> section = [new(w, low), new(w, top - cut), new(w - cut, top), new(cut - w, top), new(-w, top - cut), new(-w, low)];
        var centre = new Vector2(0f, 0.5f * (low + top));
        g.Loft(section, z0, section, z1, centre, k.Dark, 1f);
        g.Cap(section, centre, z0, -1f, k.Dark);
        g.Cap(section, centre, z1, 1f, k.Dark);

        // A hazard band across each end of the top, where the doors run up to the bulkheads.
        var flat = w - cut;
        for (var side = -1; side <= 1; side += 2)
        {
            var a = side < 0 ? z0 + margin : z1 - margin - band;
            k.Stripes(new(margin - flat, top, a), new(flat - margin, top, a), new(flat - margin, top, a + band), new(margin - flat, top, a + band),
                Vector3.UnitY, 0.25f * k.Lift, c.Stripes);
        }

        // The doors: two leaves a panel, either side of the middle, with the shoulders and the skirts panelled to match.
        var from = z0 + 2f * margin + band;
        var to = z1 - 2f * margin - band;
        var panels = Math.Max(1, (int)MathF.Round((to - from) / (c.PanelLength * h)));
        var run = (to - from) / panels;
        var slope = cut * MathF.Sqrt(2f);
        for (var i = -1; i <= 1; i += 2)
        {
            var shoulderLow = new Vector2(i * w, top - cut);
            var shoulderHigh = new Vector2(i * flat, top);
            var normal = Vector3.Normalize(new Vector3(i, 1f, 0f));
            for (var p = 0; p < panels; p++)
            {
                var a = from + p * run + (p == 0 ? 0f : 0.5f * seam);
                var b = from + (p + 1) * run - (p == panels - 1 ? 0f : 0.5f * seam);
                k.Plate(new(i * seam, top, a), new(i * (flat - margin), top, a), new(i * (flat - margin), top, b), new(i * seam, top, b),
                    Vector3.UnitY, k.Lift, bevel, k.Hull, k.Frame);
                if (slope > 3f * margin)
                {
                    var near = Vector2.Lerp(shoulderLow, shoulderHigh, margin / slope);
                    var far = Vector2.Lerp(shoulderLow, shoulderHigh, 1f - margin / slope);
                    k.Plate(new(near, a), new(far, a), new(far, b), new(near, b), normal, 0.5f * k.Lift, 0.5f * bevel, k.Alt, k.Frame);
                }
                if (top - cut - low > 3f * margin)
                    k.Plate(new(i * w, low + margin, a), new(i * w, top - cut - margin, a), new(i * w, top - cut - margin, b), new(i * w, low + margin, b),
                        i * Vector3.UnitX, k.Lift, bevel, k.Alt, k.Frame);
            }
            // The hinge along the shoulder's upper edge, where a leaf swings up.
            k.Pipe(new(i * flat, top, z0 + margin), new(i * flat, top, z1 - margin), c.Hinge * h, k.Frame, caps: true);
        }

        // The strip the leaves close on, and a latch across it for every panel.
        k.Bar(new(0f, top, from), new(0f, top, to), Vector3.UnitY, 0.5f * seam, 0.5f * k.Lift, k.TankBand);
        for (var p = 0; p < panels; p++)
        {
            var z = from + (p + 0.5f) * run;
            k.Bar(new(-c.Latch * h, top, z), new(c.Latch * h, top, z), Vector3.UnitY, 0.35f * c.Latch * h, 1.4f * k.Lift, k.Accent);
        }
    }
}
