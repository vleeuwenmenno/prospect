using System.Numerics;
using Brutal.Numerics;
using Prospect.Game.World;

namespace Prospect.Client.Render;

/// <summary>
/// The container's and its clamps' proportions and paint, loaded before mesh workers start. A container keeps a
/// clearance from its slot (<see cref="Gap"/> of the slot's smallest half-side, the smallest being a one-unit
/// container's). The clearance is split: clamps take the outer half of the smallest container's
/// (<see cref="RackBudget"/>, in units), a container's details its inner half of its own (<see cref="DetailShare"/>),
/// so neither reaches into the other. Every clamp thickness is a share of one cargo unit. Paint and light colours are linear, as <c>mesh.vert</c> reads them.
/// </summary>
internal sealed class RackLook
{
    /// <summary>Share of a container's own clearance its details may stand off its body.</summary>
    public const float DetailShare = .5f;

    /// <summary>Hazard stripe RGB.</summary>
    public float[] Hazard { get; init; } = [];
    /// <summary>Accent RGB: the rim's corner plates and the containers' corner caps.</summary>
    public float[] Accent { get; init; } = [];
    /// <summary>Light strip RGB: the rim's edges, its strips, the rails' guide lights and the containers' strips.</summary>
    public float[] Light { get; init; } = [];
    /// <summary>Mag-lock jaw thickness, in units.</summary>
    public float Jaw { get; init; }
    /// <summary>Jaw width as a share of the container side it grips.</summary>
    public float JawWidth { get; init; }
    /// <summary>Jaw height as a share of the container's depth in the rack.</summary>
    public float JawHeight { get; init; }
    /// <summary>Jaw brightness.</summary>
    public float JawShade { get; init; }
    /// <summary>Lock light edge length, in units.</summary>
    public float LightSize { get; init; }
    /// <summary>Container clearance as a share of its smallest half-side.</summary>
    public float Gap { get; init; }
    /// <summary>The body's chamfer along its long edges, as a share of its smallest half-side.</summary>
    public float Chamfer { get; init; }
    /// <summary>Corner cap half-size as a share of the container's smallest half-side.</summary>
    public float Corner { get; init; }
    /// <summary>How far a corner cap stands off the body, as a share of its own half-size.</summary>
    public float CornerLift { get; init; }
    /// <summary>How far the body takes its resource's colour: 0 is the plain body, 1 the resource colour.</summary>
    public float BodyTint { get; init; }
    /// <summary>Container body RGB.</summary>
    public float[] Body { get; init; } = [];
    /// <summary>Side panel RGB.</summary>
    public float[] Panel { get; init; } = [];
    /// <summary>Side panel thickness as a share of the container's clearance.</summary>
    public float PanelDepth { get; init; }
    /// <summary>Height of the band above and below a side panel that carries a light strip, as a share of the smallest half-side.</summary>
    public float StripBand { get; init; }
    /// <summary>Length of a side light strip as a share of the container's length.</summary>
    public float StripLength { get; init; }
    /// <summary>Label plate thickness as a share of the container's clearance.</summary>
    public float PlateDepth { get; init; }
    /// <summary>Stroke width as a share of a glyph's height.</summary>
    public float Stroke { get; init; }
    /// <summary>Brightness of the resource's name or code on its plate.</summary>
    public float TextShade { get; init; }
    /// <summary>RGB of the size in units ("16u").</summary>
    public float[] SizeText { get; init; } = [];
    /// <summary>Plate RGB for an empty container.</summary>
    public float[] EmptyPlate { get; init; } = [];
    /// <summary>How containers are seen going into and out of racks.</summary>
    public CargoMotionLook? Motion { get; init; }

    /// <summary>The thickest any rack part may be, in units: the outer half of a one-unit container's clearance.</summary>
    public float RackBudget => .5f * (1 - DetailShare) * Gap;

    /// <summary>The galaxy's resources, in index order: colour, name and code for each container plate. Set at load.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public Resource[] Galaxy { get; private set; } = [];

    /// <summary>The cargo catalogue, for sizes in units. Set at load.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public CargoCatalog? Cargo { get; private set; }

    /// <summary>Gives the look what its container plates read: resources and sizes.</summary>
    public void Attach(Resource[] resources, CargoCatalog cargo) { Galaxy = resources; Cargo = cargo; }

    /// <summary>Refuses proportions or colours outside model bounds.</summary>
    public void Check()
    {
        if (!(Gap is > 0 and <= .2f)) throw new InvalidDataException("Invalid rack proportions.");
        var budget = RackBudget;
        if (!(Jaw > 0 && Jaw <= budget)) throw new InvalidDataException("A clamp is thicker than the clearance a container keeps.");
        if (!(JawWidth is > 0 and <= 1) || !(JawHeight is > 0 and <= 1)
            || !(JawShade is > 0 and <= 1) || !(LightSize is > 0 and <= 1))
            throw new InvalidDataException("Invalid rack proportions.");
        if (!(Chamfer is >= 0 and <= .3f) || !(Corner is > 0 and <= .35f) || !(CornerLift is > 0 and <= 1) || !(BodyTint is >= 0 and <= 1)
            || !(PanelDepth > 0) || !(PlateDepth > 0) || PanelDepth + 1.5f * PlateDepth > DetailShare
            || !(StripBand is > 0 and <= .3f) || !(StripLength is > 0 and <= 1) || !(Stroke is > 0 and <= .3f) || !(TextShade is >= 0 and <= 1))
            throw new InvalidDataException("Invalid container detail proportions.");
        foreach (var paint in new[] { Hazard, Accent, Light, Body, Panel, SizeText, EmptyPlate }) CheckPaint(paint);
        if (Motion is null) throw new InvalidDataException("A rack look needs its motion.");
        Motion.Check();
    }
    private static void CheckPaint(float[] paint)
    {
        if (paint.Length != 3 || paint.Any(c => !float.IsFinite(c) || c < 0 || c > 1))
            throw new InvalidDataException("Invalid cargo paint.");
    }

    /// <summary>An emissive colour for a light RGB.</summary>
    internal static uint Rgb(float[] c) => ((uint)MathF.Round(c[0] * 255) << 16) | ((uint)MathF.Round(c[1] * 255) << 8) | (uint)MathF.Round(c[2] * 255);
}

internal static partial class PropulsionModels
{
    /// <summary>The most hazard stripes along one edge, so cosmetic detail stays bounded for extreme boxes.</summary>
    public const int MaxHazardStripes = 48;

    private static void Slab(List<MeshVertex> vertices, List<uint> indices, Vector3 centre, Vector3 half, float tag) =>
        Bar(vertices, indices, centre, 0, half.X, half.Y, half.Z, tag);

    /// <summary>
    /// The mag-lock jaws holding one container of <paramref name="shape"/> (cargo units) in its slot, centred on the
    /// slot, for a rack whose back is <paramref name="back"/> (the face opposite its opening): four thin jaws grip the
    /// sides next to the back, in the container's half of the clearance. Their lights are a model of their own
    /// (<paramref name="lights"/>), lit by the stage the container is in (<see cref="World.CargoMotion"/>). An empty
    /// slot has none. Built only on model workers.
    /// </summary>
    public static void ClampModel(GridSize shape, BlockFacing back, RackLook look, CargoCatalog cargo, List<MeshVertex> vertices, List<uint> indices,
        List<MeshVertex>? lightVertices = null, List<uint>? lightIndices = null)
    {
        var unit = cargo.UnitSize;
        var slot = new Vector3(shape.X, shape.Y, shape.Z) * (unit * .5f);
        var inset = MathF.Min(slot.X, MathF.Min(slot.Y, slot.Z)) * look.Gap;
        var body = slot - new Vector3(inset);
        var axis = (int)back >> 1;
        var sign = ((int)back & 1) == 0 ? 1f : -1f;
        var jaw = MathF.Min(look.Jaw * unit, inset * RackLook.DetailShare);
        var height = MathF.Max(look.JawHeight * 2 * body[axis], jaw);
        var light = MathF.Min(look.LightSize * unit * .5f, height * .25f);
        var tag = Tag(look.JawShade);
        var lit = Emissive(RackLook.Rgb(look.Light));
        for (var k = 1; k <= 2; k++)
        {
            var w = (axis + k) % 3;
            var other = (axis + 3 - k) % 3;
            for (var side = -1; side <= 1; side += 2)
            {
                var centre = Vector3.Zero;
                centre[w] = side * (body[w] + jaw * .5f);
                // From the back's side of the container, no further out than its share of the clearance, along its side.
                centre[axis] = sign * (body[axis] + jaw - height * .5f);
                var half = Vector3.Zero;
                half[w] = jaw * .5f; half[axis] = height * .5f; half[other] = look.JawWidth * body[other];
                Slab(vertices, indices, centre, half, tag);
                centre[axis] = sign * (body[axis] + jaw - height - light);
                half = new Vector3(light);
                half[w] = MathF.Min(light, jaw * .5f);
                if (lightVertices is not null && lightIndices is not null) Slab(lightVertices, lightIndices, centre, half, lit);
                else Slab(vertices, indices, centre, half, lit);
            }
        }
    }

    /// <summary>A container of <paramref name="size"/> with no resource, at a packed slot.</summary>
    public static void ContainerModel(in PartBox box, int size, RackLook look, List<MeshVertex> vertices, List<uint> indices) =>
        ContainerModel(box, size, -1, look, vertices, indices);

    /// <summary>
    /// A cargo container at a packed slot, long along X: a dark body chamfered along its long edges, orange corner caps
    /// (its locking corners), and on both long sides a panel with the size in units ("16u") large, a plate in the
    /// resource's colour with its name (its code when the name does not fit; EMPTY for none) and hazard stripes, light
    /// strips above and below the panel, three light bars on each end and one along the top. Every detail stands off
    /// the body by at most the container's share of the clearance (<see cref="RackLook.DetailShare"/>), so nothing
    /// reaches a neighbour or the rack. One model for racks and for free containers; built only on workers.
    /// </summary>
    public static void ContainerModel(in PartBox box, int size, int resource, RackLook look, List<MeshVertex> vertices, List<uint> indices)
    {
        var slot = box.Half;
        var inset = MathF.Min(slot.X, MathF.Min(slot.Y, slot.Z)) * look.Gap;
        var h = slot - new Vector3(inset);
        var centre = box.Center;
        var m = MathF.Min(h.X, MathF.Min(h.Y, h.Z));
        var pro = inset * RackLook.DetailShare;
        var res = (uint)resource < (uint)look.Galaxy.Length ? look.Galaxy[resource] : null;
        var plain = new Vector3(look.Body[0], look.Body[1], look.Body[2]);
        var tinted = res is null ? plain : Vector3.Lerp(plain, res.Color, look.BodyTint);
        Span<float> rgb = stackalloc float[3];
        rgb[0] = tinted.X; rgb[1] = tinted.Y; rgb[2] = tinted.Z;
        var bodyTag = Paint(rgb);

        // The body: an octagonal prism along X, its long edges chamfered.
        var chamfer = look.Chamfer * m;
        var g = new Geometry(vertices, indices, new Frame(centre, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, h.X));
        Span<Vector2> outline = stackalloc Vector2[8];
        Octagon(outline, h.Y, h.Z, chamfer);
        g.Loft(outline, 0, outline, 2 * h.X, Vector2.Zero, bodyTag, 1);
        g.Cap(outline, Vector2.Zero, 0, -1, bodyTag);
        g.Cap(outline, Vector2.Zero, 2 * h.X, 1, bodyTag);

        // Corner caps: the locking corners a container is held and stacked by, a little longer along its length.
        var cap = look.Corner * m;
        var lift = MathF.Min(cap * look.CornerLift, pro);
        var accent = Paint(look.Accent);
        var capHalf = new Vector3(MathF.Min(cap * 1.4f, h.X * .45f), cap, cap);
        for (var i = 0; i < 8; i++)
        {
            var sign = new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1);
            Slab(vertices, indices, centre + sign * (h - capHalf + new Vector3(lift)), capHalf, accent);
        }

        var lightTag = Emissive(RackLook.Rgb(look.Light));
        var strip = pro * .5f;
        var band = look.StripBand * m;
        // The panel on each long side, between the corner caps and inside the strip bands.
        var panelDepth = MathF.Max(inset * look.PanelDepth, 1e-4f);
        var plateDepth = MathF.Max(inset * look.PlateDepth, 1e-4f);
        var panelHalf = new Vector2(MathF.Max(h.X - 2.2f * capHalf.X, h.X * .2f), MathF.Max(h.Y - chamfer - band, h.Y * .3f));
        var units = look.Cargo is { } cargo && (uint)size < (uint)cargo.Sizes.Length ? cargo.Sizes[size].Units : 0;
        var label = units > 0 ? units + "u" : "";
        var plateColour = res is null ? look.EmptyPlate : new[] { res.Color.X, res.Color.Y, res.Color.Z };
        var name = res is null ? "EMPTY" : res.Name.ToUpperInvariant();
        var hazard = Paint(look.Hazard);
        var wide = panelHalf.X >= 1.6f * panelHalf.Y;
        for (var side = -1; side <= 1; side += 2)
        {
            var normal = new Vector3(0, 0, side);
            var right = new Vector3(side, 0, 0);
            var up = Vector3.UnitY;
            var plane = centre + normal * h.Z;
            Plate(vertices, indices, plane, panelHalf, normal, right, up, panelDepth, Paint(look.Panel));
            var top = plane + normal * panelDepth;

            // Light strips above and below the panel.
            for (var row = -1; row <= 1; row += 2)
                Plate(vertices, indices, plane + up * (row * (panelHalf.Y + band * .5f)), new Vector2(h.X * look.StripLength, band * .2f),
                    normal, right, up, strip, lightTag);

            Vector3 sizeAt, plateAt, hazardAt;
            Vector2 sizeRoom, plateHalf, hazardHalf;
            if (wide)
            {
                // Long: the size on the left third, the plate on the right with hazard stripes under it.
                sizeAt = top - right * (panelHalf.X * .52f);
                sizeRoom = new Vector2(panelHalf.X * .4f, panelHalf.Y * .75f);
                plateAt = top + right * (panelHalf.X * .42f) + up * (panelHalf.Y * .22f);
                plateHalf = new Vector2(panelHalf.X * .52f, panelHalf.Y * .52f);
                hazardAt = top + right * (panelHalf.X * .42f) - up * (panelHalf.Y * .68f);
                hazardHalf = new Vector2(panelHalf.X * .5f, panelHalf.Y * .22f);
            }
            else
            {
                // Square: the size above, the plate below it, hazard stripes along the foot.
                sizeAt = top + up * (panelHalf.Y * .42f);
                sizeRoom = new Vector2(panelHalf.X * .8f, panelHalf.Y * .48f);
                plateAt = top - up * (panelHalf.Y * .38f);
                plateHalf = new Vector2(panelHalf.X * .9f, panelHalf.Y * .3f);
                hazardAt = top - up * (panelHalf.Y * .86f);
                hazardHalf = new Vector2(panelHalf.X * .85f, panelHalf.Y * .1f);
            }
            Label(vertices, indices, label, sizeAt, sizeRoom, normal, right, up, panelDepth * .5f, look.Stroke * 1.25f, Paint(look.SizeText));
            Plate(vertices, indices, plateAt, plateHalf, normal, right, up, plateDepth, Paint(plateColour));
            // The name when it can be read at the plate's height, else the code.
            var text = res is null || Fit(name, plateHalf) >= .35f * Fit(res.Code, plateHalf) ? name : res.Code;
            Label(vertices, indices, text, plateAt, plateHalf * .82f, normal, right, up, plateDepth, look.Stroke, Tag(look.TextShade));
            Stripes(vertices, indices, hazardAt, hazardHalf, normal, right, up, plateDepth, hazard);
        }

        // Three light bars across each end, and one along the top.
        for (var end = -1; end <= 1; end += 2)
        {
            var normal = new Vector3(end, 0, 0);
            var plane = centre + normal * h.X;
            for (var bar = -1; bar <= 1; bar++)
                Plate(vertices, indices, plane + Vector3.UnitY * (bar * h.Y * .18f), new Vector2(h.Z * .32f, h.Y * .045f),
                    normal, new Vector3(0, 0, -end), Vector3.UnitY, strip, lightTag);
        }
        Plate(vertices, indices, centre + Vector3.UnitY * h.Y, new Vector2(h.X * look.StripLength * .8f, MathF.Max(h.Z - chamfer, h.Z * .3f) * .12f),
            Vector3.UnitY, Vector3.UnitX, Vector3.UnitZ, strip, lightTag);
    }

    // The glyph scale a text is written at in a room (half width, half height), as Label fits it.
    private static float Fit(string text, Vector2 room) => text.Length == 0 ? 0
        : MathF.Min(room.Y * 2 / StrokeFont.Height, room.X * 2 / (text.Length * StrokeFont.Width + (text.Length - 1) * 1.2f));

    // Hazard stripes in a box on a side face: diagonal bars of the given half extents, raised by depth.
    private static void Stripes(List<MeshVertex> vertices, List<uint> indices, Vector3 on, Vector2 half, Vector3 normal, Vector3 right, Vector3 up, float depth, float tag)
    {
        var width = half.Y * .45f;
        var margin = width * .75f;
        var reach = 2 * half.Y - 2 * margin;
        if (reach <= 0) return;
        var pitch = width * 3.2f;
        var count = Math.Min((int)((2 * half.X - reach - 2 * margin) / pitch) + 1, MaxHazardStripes);
        if (count <= 0) return;
        var used = (count - 1) * pitch + reach;
        var lift = normal * (depth * .5f);
        for (var k = 0; k < count; k++)
        {
            var x = -used * .5f + k * pitch;
            var from = on + right * x - up * (half.Y - margin) + lift;
            var to = on + right * (x + reach) + up * (half.Y - margin) + lift;
            BeamBetween(vertices, indices, from, to, normal, depth * .5f, width, tag);
        }
    }

    // A thin slab lying on a side face: half width and height across it, standing `depth` off it.
    private static void Plate(List<MeshVertex> vertices, List<uint> indices, Vector3 on, Vector2 half, Vector3 normal, Vector3 right, Vector3 up, float depth, float tag)
    {
        // From half a depth inside the face to one depth out of it.
        var centre = on + normal * (depth * .25f);
        var extent = Vector3.Abs(right) * half.X + Vector3.Abs(up) * half.Y + Vector3.Abs(normal) * (depth * .75f);
        Slab(vertices, indices, centre, extent, tag);
    }

    // Text as raised strokes on a plate: fitted into <paramref name="room"/> (half width, half height) about <paramref name="on"/>.
    private static void Label(List<MeshVertex> vertices, List<uint> indices, string text, Vector3 on, Vector2 room, Vector3 normal, Vector3 right, Vector3 up,
        float plateDepth, float stroke, float tag)
    {
        if (text.Length == 0) return;
        const float space = 1.2f;
        var unit = MathF.Min(room.Y * 2 / StrokeFont.Height, room.X * 2 / (text.Length * StrokeFont.Width + (text.Length - 1) * space));
        var half = unit * StrokeFont.Height * stroke * .5f;
        var total = text.Length * StrokeFont.Width + (text.Length - 1) * space;
        // Strokes stand on the plate's top (one depth out) and rise half a depth more.
        var raised = plateDepth * .25f;
        var origin = on - right * (total * unit * .5f) - up * (StrokeFont.Height * unit * .5f) + normal * (plateDepth + raised);
        for (var k = 0; k < text.Length; k++)
        {
            var left = k * (StrokeFont.Width + space);
            foreach (var line in StrokeFont.Of(text[k]).Split('|', StringSplitOptions.RemoveEmptyEntries))
            {
                Vector3 previous = default;
                var first = true;
                foreach (var point in line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    var p = origin + right * ((left + (point[0] - '0')) * unit) + up * ((point[1] - '0') * unit);
                    if (!first)
                    {
                        var direction = Vector3.Normalize(p - previous);
                        BeamBetween(vertices, indices, previous - direction * half, p + direction * half, normal, raised, half, tag);
                    }
                    previous = p;
                    first = false;
                }
            }
        }
    }
}
