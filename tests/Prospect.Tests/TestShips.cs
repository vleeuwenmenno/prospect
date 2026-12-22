using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>Small ships of parts for tests, written as a design file is and built as a server builds them.</summary>
internal static class TestShips
{
    /// <summary>A design from the text of a part design file.</summary>
    internal static HullDesign Of(GameContent content, string json, string name = "Test", FlightRules? rules = null)
    {
        Assert.True(PartBytes.TryJson(content.Parts, Encoding.UTF8.GetBytes(json), out var tree, out var error), error);
        return HullDesign.OfParts(name, HullClass.Ship, Vector3.One, tree!, rules ?? content.Rules, content.ShipRules.Limits);
    }

    /// <summary>One of the shipped example ships (<c>content/parts/&lt;file&gt;.json</c>) as a design of <paramref name="content"/>.</summary>
    internal static HullDesign Example(GameContent content, string file, FlightRules? rules = null) =>
        Of(content, File.ReadAllText(Prospect.Engine.IO.AppPaths.Content("parts", file + ".json")), file, rules);

    /// <summary>
    /// A design of an S cockpit with a chain of parts behind it, each joined to the tail of the one before by its
    /// nose: the chain the Miner's hopper and bins make.
    /// </summary>
    internal static HullDesign Chain(GameContent content, params string[] types) => Of(content, ChainJson(content, types));

    /// <summary>The design file of <see cref="Chain"/>.</summary>
    internal static string ChainJson(GameContent content, params string[] types)
    {
        var text = new StringBuilder("""{ "version": 1, "parts": [ { "type": "cockpit", "size": "S" }""");
        for (var i = 0; i < types.Length; i++)
        {
            // A part made in lengths takes its shortest.
            var steps = 0;
            foreach (var definition in content.Parts.Parts)
                if (definition.Id == types[i] && definition.Size == "S" && definition.Length is { } length) steps = length.MinSteps;
            var stepsField = steps > 0 ? $$""", "steps": {{steps}}""" : "";
            text.Append($$""", { "type": "{{types[i]}}", "size": "S"{{stepsField}}, "parent": {{i}}, "join": { "on": "tail", "using": "nose" } }""");
        }
        text.Append("] }");
        return text.ToString();
    }

    /// <summary>Puts <paramref name="part"/> into a design file's tree at <paramref name="index"/>, renumbering the parents after it.</summary>
    internal static void Insert(JsonArray tree, int index, JsonNode part)
    {
        foreach (var node in tree)
            if (node!["parent"] is { } parent && (int)parent >= index) node["parent"] = (int)parent + 1;
        var named = part["parent"];
        tree.Insert(index, part);
        Assert.True(named is null || (int)named < index, "a part's parent comes before it");
    }

    /// <summary>Takes the part at <paramref name="index"/>, which carries nothing, out of a design file's tree.</summary>
    internal static void Remove(JsonArray tree, int index)
    {
        foreach (var node in tree)
        {
            if (node!["parent"] is not { } parent) continue;
            Assert.NotEqual(index, (int)parent);
            if ((int)parent > index) node["parent"] = (int)parent - 1;
        }

        tree.RemoveAt(index);
    }

    /// <summary>
    /// A copy of the content whose starting ship is the design file <paramref name="file"/> under <c>parts/</c>,
    /// changed by <paramref name="edit"/>, named <paramref name="name"/>.
    /// </summary>
    internal static GameContent Starting(string file, string name, Action<JsonArray>? edit = null, bool fleet = true, Action<ContentCopy>? other = null) =>
        StartingFrom(copy => copy.Read($"parts/{file}.json"), name, edit, fleet, other);

    /// <summary>A copy of the content whose starting ship is the design file <paramref name="json"/>, named <paramref name="name"/>.</summary>
    internal static GameContent StartingAs(string json, string name, bool fleet = true) => StartingFrom(_ => json, name, null, fleet, null);

    private static GameContent StartingFrom(Func<ContentCopy, string> read, string name, Action<JsonArray>? edit, bool fleet, Action<ContentCopy>? other)
    {
        using var copy = new ContentCopy(fleet);
        other?.Invoke(copy);
        var design = JsonNode.Parse(read(copy))!;
        edit?.Invoke(design["parts"]!.AsArray());
        copy.Write("parts/test_starter.json", design.ToJsonString());
        var ships = JsonNode.Parse(copy.Read("ships/fleet.json"))!;
        ships["starter"] = new JsonObject { ["file"] = "test_starter", ["name"] = name, ["class"] = "ship", ["color"] = new JsonArray(0.46, 0.48, 0.52) };
        copy.Write("ships/fleet.json", ships.ToJsonString());
        FleetContent.GrantCatalogue(copy.Root);
        return copy.Load();
    }
}
