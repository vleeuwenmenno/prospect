using System.Numerics;
using Brutal.Concurrency.Jobs;
using Prospect.Client.Render;
using Prospect.Engine.IO;
using Prospect.Game.World;

namespace Prospect.Client.World;

/// <summary>
/// The render-only capture fixture of the ship rework's parts (<c>--part-sheet</c>, <c>--part-ship</c>): every part of the
/// industrial set laid out in rows, one grid per size class, or a part design assembled from its poses. Its models are built
/// on a worker (<see cref="PropulsionModels.BuildShipPart"/>) and drawn through <see cref="SceneRenderer.AddTriangles"/>
/// in place of the world's hulls and rocks. Nothing here is simulated, sent or saved; the catalogue is read for this alone.
/// </summary>
internal sealed class PartShowcase : IJob
{
    /// <summary>One part where it is drawn, relative to <see cref="Anchor"/>.</summary>
    public struct Item
    {
        public ResolvedPart Part;
        public Vector3 Position;
        public Quaternion Rotation;
        public MeshVertex[] Vertices;
    }

    private readonly PartCatalog _catalog;
    private readonly ShipPartLook _look;

    /// <summary>The parts, in drawing order.</summary>
    public readonly Item[] Items;

    /// <summary>Where the showcase is in the world; set when it is shown.</summary>
    public Double3 Anchor;

    /// <summary>The middle of every part's hidden boxes, relative to the anchor, and how far they reach from it.</summary>
    public readonly Vector3 Centre;

    /// <summary>See <see cref="Centre"/>.</summary>
    public readonly float Radius;

    /// <summary>What was laid out, for the capture's log.</summary>
    public readonly string Description;

    private PartShowcase(PartCatalog catalog, ShipPartLook look, Item[] items, string description)
    {
        _catalog = catalog;
        _look = look;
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

    /// <summary>The shipped industrial catalogue (<c>content/parts/industrial.json</c>).</summary>
    public static PartCatalog LoadCatalog() => PartCatalog.Load(File.ReadAllText(AppPaths.Content("parts", "industrial.json")));

    /// <summary>
    /// Every part of the catalogue that has a model, procedural parts at <paramref name="steps"/> steps (within their
    /// limits), modules upright and hulls side on (noses toward -x). Each size class is a grid of five columns,
    /// its rows going back along -z; the classes stand side by side, smallest first. <paramref name="only"/> keeps one class.
    /// </summary>
    public static PartShowcase Sheet(PartCatalog catalog, ShipPartLook look, string? only = null, int steps = 3, string? roleFilter = null)
    {
        const int Columns = 5;
        var items = new List<Item>();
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
                        parts.Add(Resolve(catalog, definition, steps));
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
                var z = -(i / Columns) * 1.9f * width;
                items.Add(part.Definition.Module is null
                    ? new Item { Part = part, Position = new Vector3(x - middle, 0f, z), Rotation = turn }
                    : new Item { Part = part, Position = new Vector3(x, -middle, z), Rotation = upright });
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
        var items = new Item[tree.Parts.Length];
        for (var i = 0; i < items.Length; i++)
        {
            var pose = tree.Poses[i];
            // The pose's columns are where the part's axes go: the rows of a row-vector matrix.
            var m = new Matrix4x4((float)pose.X.X, (float)pose.X.Y, (float)pose.X.Z, 0f, (float)pose.Y.X, (float)pose.Y.Y, (float)pose.Y.Z, 0f,
                (float)pose.Z.X, (float)pose.Z.Y, (float)pose.Z.Z, 0f, 0f, 0f, 0f, 1f);
            items[i] = new Item
            {
                Part = tree.Resolved[i],
                Position = new Vector3((float)pose.Origin.X, (float)pose.Origin.Y, (float)pose.Origin.Z),
                Rotation = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m)),
            };
        }
        return new PartShowcase(catalog, look, items, $"part-ship: {name}, {items.Length} parts");
    }

    private static ResolvedPart Resolve(PartCatalog catalog, PartDefinition definition, int steps)
    {
        var want = definition.Length is { } l ? Math.Clamp(steps, l.MinSteps, l.MaxSteps) : 0;
        // A resolved part is only made through a design; a one-part design of a command part is enough, and anything else
        // is resolved as a child of the smallest cockpit, then taken out of the tree.
        PartInstance[] parts = definition.Role is "cockpit" or "droneCore"
            ? [new(definition.Id, definition.Size, want)]
            : [new("cockpit", definition.Size == "S" || definition.Role == "adapter" ? "S" : definition.Size), new(definition.Id, definition.Size, want, 0, Join(definition))];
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

    /// <summary>Builds every part's model. Run on a worker; the frame reads <see cref="Items"/> only once it is complete.</summary>
    public void Run()
    {
        var vertices = new List<MeshVertex>();
        var indices = new List<uint>();
        for (var i = 0; i < Items.Length; i++)
        {
            vertices.Clear();
            indices.Clear();
            PropulsionModels.BuildShipPart(Items[i].Part, _catalog.Sizes, _look, vertices, indices);
            Items[i].Vertices = PartModels.Soup(vertices, indices);
        }
    }
}
