using System.Numerics;
using System.Reflection;
using Prospect.Game.World;

namespace Prospect.Tests;

/// <summary>
/// Designs no file or player could make, for tests of the shared contact code: a tree's parts with hit points the test
/// chooses, and solids the test lays out in place of the tree's own boxes. Mass, centre and turning still come from
/// the tree; only what collides and what a part may take changes. Such a design never reaches a session.
/// </summary>
internal static class TestDesigns
{
    /// <summary>The shipped content, loaded once for the tests that share it.</summary>
    public static readonly GameContent Content = GameContent.Load();

    private static readonly ConstructorInfo Make = typeof(HullDesign).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance)
        .Single(c => c.GetParameters().Length == 8);

    /// <summary>
    /// A design of <paramref name="tree"/> whose every part has <paramref name="hull"/> hit points (the first is the
    /// command part), colliding by <paramref name="solids"/> when given, one owner a part, else by the tree's boxes, and
    /// of the class <paramref name="kind"/>.
    /// </summary>
    public static HullDesign Of(PartTree tree, FlightRules rules, float hull, HullCollider[]? solids = null, HullClass kind = HullClass.Ship)
    {
        var drives = new PartDrives(tree);
        var types = PartHull.Types(tree, drives, "test").Select((type, i) => new BlockType
        {
            Id = type.Id,
            Name = type.Name,
            Mass = type.Mass,
            Hull = hull,
            Core = i == 0,
            Tank = type.Tank,
            FuelCapacity = type.FuelCapacity,
        }).ToArray();
        var collision = new BoxCollision(solids ?? HullCollider.Expand(tree));
        if (collision.Owners != types.Length) throw new ArgumentException("A design needs one owner of solids a part.", nameof(solids));
        return (HullDesign)Make.Invoke(["Test", kind, Vector3.One, types, rules, tree, drives, collision]);
    }

    // The test catalogue with room for chains of thousands of parts.
    private static readonly PartCatalog Wide = PartCatalog.Load(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures/part-catalog.json"))
        .Replace("\"maxParts\": 64", "\"maxParts\": 4096").Replace("\"maxDepth\": 16", "\"maxDepth\": 4096")
        .Replace("\"maxBoxes\": 80", "\"maxBoxes\": 8192").Replace("\"maxBytes\": 4096", "\"maxBytes\": 262144")
        .Replace("\"maxJsonBytes\": 32768", "\"maxJsonBytes\": 1048576").Replace("\"maxExtentMm\": 50000", "\"maxExtentMm\": 50000000"));

    /// <summary>
    /// A cab and a straight line of tubes of the test catalogue, <paramref name="owners"/> parts in all, every part
    /// with <paramref name="hull"/> hit points: what a test lays its own solids on.
    /// </summary>
    public static HullDesign Carrier(int owners, float hull = 1e6f)
    {
        var parts = new PartInstance[owners];
        parts[0] = new("cab", "S");
        for (var i = 1; i < owners; i++) parts[i] = new("tube", "S", 2, i - 1, new("tail", "nose"));
        if (!PartRules.TryCreate(Wide, parts, out var tree, out var error)) throw new InvalidOperationException(error);
        return Of(tree!, Content.Rules, hull);
    }

    /// <summary>The same design colliding by <paramref name="solids"/>, one owner a part.</summary>
    public static HullDesign WithSolids(this HullDesign design, HullCollider[] solids, HullClass? kind = null) =>
        Of(design.Parts, design.CollisionRules, design.BlockHitPoints(0), solids, kind ?? design.Class);

    /// <summary>The same design colliding by the boxes of <paramref name="tree"/>, which has as many parts.</summary>
    public static HullDesign WithSolids(this HullDesign design, PartTree tree) => WithSolids(design, HullCollider.Expand(tree));
}
