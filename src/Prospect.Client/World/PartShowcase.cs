using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Prospect.Client.Render;
using Prospect.Engine.IO;
using Prospect.Game.World;

namespace Prospect.Client.World;

/// <summary>
/// The render-only capture fixture of the ship rework's parts (<c>--part-sheet</c>, <c>--part-ship</c>): every part of the
/// industrial set laid out in rows or a part design assembled from its poses.
/// </summary>
internal sealed partial class PartShowcase
{
    internal readonly PartCatalog Catalog;
    internal readonly ShipPartLook Look;
    internal readonly ShipPartDraw[] Items;

    /// <summary>Where the showcase is in the world; set when it is shown.</summary>
    public Double3 Anchor;

    /// <summary>The middle of every part's hidden boxes, relative to the anchor, and how far they reach from it.</summary>
    public readonly Vector3 Centre;

    /// <summary>See <see cref="Centre"/>.</summary>
    public readonly float Radius;

    /// <summary>What was laid out, for the capture's log.</summary>
    public readonly string Description;

    private PartShowcase(PartCatalog catalog, ShipPartLook look, ShipPartDraw[] items, string description)
    {
        Catalog = catalog;
        Look = look;
        Items = items;
        Description = description;
        var low = new Vector3(float.MaxValue);
        var high = new Vector3(float.MinValue);
        foreach (var item in items)
        {
            for (var b = 0; b < item.Part.Definition.Boxes.Length; b++)
            {
                var box = item.Part.Box(b);
                for (var corner = 0; corner < 8; corner++)
                {
                    var local = new Vector3((corner & 1) == 0 ? box.Min.X : box.Max.X, (corner & 2) == 0 ? box.Min.Y : box.Max.Y, (corner & 4) == 0 ? box.Min.Z : box.Max.Z) / 1000f;
                    var p = item.Position + Vector3.Transform(local, item.Rotation);
                    low = Vector3.Min(low, p);
                    high = Vector3.Max(high, p);
                }
            }
        }
        Centre = 0.5f * (low + high);
        Radius = 0.5f * (high - low).Length();
    }

    private static PartCatalog? _shared;

    /// <summary>
    /// Names the catalogue the game's content was loaded with as the one live views draw from. A part ship in
    /// a session is read under that very catalogue, and the part renderer keeps one cache a catalogue, so the
    /// workshop and hulls in flight must all hand it the same one.
    /// </summary>
    public static void Share(PartCatalog catalog) => Volatile.Write(ref _shared, catalog);

    /// <summary>
    /// The industrial catalogue (<c>content/parts/industrial.json</c>): the loaded content's own once
    /// <see cref="Share"/> has named it, else read from the file.
    /// </summary>
    public static PartCatalog LoadCatalog() => Volatile.Read(ref _shared) ?? PartCatalog.Load(File.ReadAllText(AppPaths.Content("parts", "industrial.json")));

    // Only the muted showcase reads this extension. Leave the session catalogue and its wire indices alone.
    // A zero hull rating also prevents the merged catalogue from being used to build a live hull.
    internal static PartCatalog LoadCaptureCatalog()
    {
        static JsonObject Read(string file)
        {
            try
            {
                if (JsonNode.Parse(File.ReadAllText(AppPaths.Content("parts", file))) is JsonObject root && root["parts"] is JsonArray)
                    return root;
                throw new InvalidDataException($"{file}: expected a parts array.");
            }
            catch (JsonException e)
            {
                throw new InvalidDataException($"{file}: {e.Message}", e);
            }
        }
        var root = Read("industrial.json");
        var parts = root["parts"]!.AsArray();
        foreach (var part in Read("industrial_round2.json")["parts"]!.AsArray())
            parts.Add(part?.DeepClone());
        root["hullPerTonne"] = 0;
        return PartCatalog.Load(root.ToJsonString());
    }

    /// <summary>
    /// Every part of the catalogue that has a model, procedural parts at <paramref name="steps"/> steps (within their
    /// limits), surface parts upright and hulls side on (noses toward -x). Each size class is a grid of five columns,
    /// its rows going back along -z; the classes stand side by side, smallest first. <paramref name="only"/> keeps one class.
    /// </summary>
    public static PartShowcase Sheet(PartCatalog catalog, ShipPartLook look, string? only = null, int steps = 3, string? roleFilter = null)
    {
        const int Columns = 5;
        var items = new List<ShipPartDraw>();
        var classes = catalog.Sizes.OrderBy(s => s.Value.WidthMm).Select(s => s.Key).Where(s => only is null || s == only).ToArray();
        // A quarter turn about y takes a part's +z (nose to tail) to +x.
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2f);
        var blockX = 0f;
        var count = 0;
        var used = 0;
        foreach (var size in classes)
        {
            var parts = new List<ResolvedPart>();
            foreach (var role in ShipPartLook.Roles)
                foreach (var definition in catalog.Parts)
                    if (definition.Role == role && definition.Size == size && (roleFilter is null || role == roleFilter))
                    {
                        parts.Add(Resolve(catalog, definition, steps));
                        // A bay stands on the sheet twice: with its cover closed it is another model of the same part.
                        if (definition.Option(PartOption.Cover) >= 0)
                            parts.Add(Resolve(catalog, definition, steps, default(PartChoices).With(PartOption.Cover, PartOption.Closed)));
                    }
            if (parts.Count == 0)
                continue;
            used++;
            var width = catalog.Sizes[size].WidthMm / 1000f;
            var column = 0f;
            foreach (var part in parts)
            {
                Extent(part, out var near, out var far);
                column = MathF.Max(column, far - near);
            }
            column += .58f * width;
            // Face the module heads up and give them the near row.
            var upright = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 2f);
            if (parts.Count > 1)
                upright = Quaternion.CreateFromAxisAngle(Vector3.UnitY, .39f) * upright;
            for (var i = 0; i < parts.Count; i++)
            {
                var part = parts[i];
                Extent(part, out var near, out var far);
                // Each part is centred in its cell along its axis, so long and short parts line up.
                var rowCount = Math.Min(Columns, parts.Count - i / Columns * Columns);
                var x = blockX + (i % Columns + .5f * (Columns - rowCount + 1)) * column;
                var middle = .5f * (near + far);
                var z = -(i / Columns) * 2.18f * width;
                items.Add(!part.Definition.Nodes.Any(node => node.OnSurface)
                    ? new ShipPartDraw { Part = part, Position = new Vector3(x - middle, 0f, z), Rotation = turn }
                    : new ShipPartDraw { Part = part, Position = new Vector3(x, -middle, z), Rotation = upright });
                count++;
            }
            blockX += Columns * column + width;
        }
        if (count == 0)
            throw new InvalidDataException($"part-sheet: no matching part for class {only}, role {roleFilter}.");
        return new PartShowcase(catalog, look, items.ToArray(), $"part-sheet: {count} parts in {used} size classes, procedural parts at {steps} steps");
    }

    /// <summary>A part design assembled from its poses: ship space is the command part's.</summary>
    public static PartShowcase Ship(PartCatalog catalog, ShipPartLook look, PartTree tree, string name)
    {
        var items = new ShipPartDraw[tree.Parts.Length];
        for (var i = 0; i < items.Length; i++) items[i] = ShipPartDraw.From(tree, i);
        return new PartShowcase(catalog, look, items, $"part-ship: {name}, {items.Length} parts");
    }

    private static ResolvedPart Resolve(PartCatalog catalog, PartDefinition definition, int steps, PartChoices options = default)
    {
        var want = definition.Length is { } l ? Math.Clamp(steps, l.MinSteps, l.MaxSteps) : 0;
        // A resolved part is only made through a design; a one-part design of a command part is enough, and anything else
        // is resolved as a child of the smallest cockpit, then taken out of the tree.
        PartInstance[] parts = definition.Role is "cockpit" or "droneCore"
            ? [new(definition.Id, definition.Size, want)]
            : [new("cockpit", definition.Size == "S" || definition.Role == "adapter" ? "S" : definition.Size), new(definition.Id, definition.Size, want, 0, Join(definition), options)];
        if (!PartRules.TryCreate(catalog, parts, out var tree, out var error))
            throw new InvalidDataException($"part-sheet: {definition.Id} {definition.Size}: {error}");
        return tree!.Resolved[^1];
    }

    // How a part is hung on a cockpit's tail for the sheet: by its nose, or its base for a part set on surfaces, or on the
    // cockpit's roof.
    private static PartAttachment Join(PartDefinition definition)
    {
        foreach (var node in definition.Nodes)
            if (node.OnSurface)
                return new PartAttachment("top", node.Id);
        foreach (var node in definition.Nodes)
            if (node.Kind == PartJoin.Stack && node.Id == "nose")
                return new PartAttachment("tail", node.Id);
        throw new InvalidDataException($"part-sheet: {definition.Id} has no nose or base.");
    }

    private static float Width(in ResolvedPart part)
    {
        var low = float.MaxValue;
        var high = float.MinValue;
        for (var b = 0; b < part.Definition.Boxes.Length; b++)
        {
            low = MathF.Min(low, part.Box(b).Min.X / 1000f);
            high = MathF.Max(high, part.Box(b).Max.X / 1000f);
        }
        return high - low;
    }

    private static void Extent(in ResolvedPart part, out float near, out float far)
    {
        near = float.MaxValue;
        far = float.MinValue;
        for (var b = 0; b < part.Definition.Boxes.Length; b++)
        {
            near = MathF.Min(near, part.Box(b).Min.Z / 1000f);
            far = MathF.Max(far, part.Box(b).Max.Z / 1000f);
        }
    }
}
