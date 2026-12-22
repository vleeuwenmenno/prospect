using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Prospect.Game.World;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// The content most session tests were written against: a player starts in the Skiff and is given two vessels
/// beside it, a mining vessel with a wormhole drive and a survey vessel with a rift drive. The game ships one ship and
/// no fleet; this fleet exists only for tests that need a player with several hulls or every drive kind. The two drive
/// modules are the S jump drive with another drive, put into the copy's part catalogue here. The catalogue keeps the
/// order the content gives it: drone 0, work drone 1, the Skiff as the starting ship 2, mining vessel 3, survey vessel 4.
/// </summary>
internal static class FleetContent
{
    private static readonly Lazy<GameContent> Loaded = new(() =>
    {
        var copy = new ContentCopy(fleet: true);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => copy.Dispose();
        return copy.Load();
    });

    private static readonly Lazy<GameContent> OreLoaded = new(() =>
    {
        var copy = new ContentCopy(fleet: true).Replace("rules/drones.json", "\"oreFetch\": false", "\"oreFetch\": true");
        AppDomain.CurrentDomain.ProcessExit += (_, _) => copy.Dispose();
        return copy.Load();
    });

    /// <summary>
    /// <see cref="Value"/> with drone ore hauling switched on (<c>oreFetch</c>), for the tests that keep that code path
    /// alive while the shipped content has it off.
    /// </summary>
    public static GameContent WithOreFetch => OreLoaded.Value;

    /// <summary>The shipped content with the test fleet in place of the shipped ship, loaded once.</summary>
    public static GameContent Value => Loaded.Value;

    /// <summary>
    /// A fresh copy of <see cref="Value"/> in which hulls see across a jump of a sector or more: every sensing part
    /// reaches the catalogue's limit (a ship of parts senses as far as its parts say), the content's own radius is
    /// two thousand kilometres, and gas hides nothing. With <paramref name="ftlSectors"/> every drive reaches that far.
    /// </summary>
    public static GameContent SeeingFar(int ftlSectors = 10)
    {
        using var files = new ContentCopy();
        files.Replace("rules/exploration.json", "5000", "2000000");
        files.Replace("rules/exploration.json", "\"gasOpticalPenalty\": 1.0", "\"gasOpticalPenalty\": 0.0");
        var catalog = Regex.Replace(files.Read("parts/industrial.json"), "\"sensor\": \\{\"fixed\": [0-9.]+\\}", "\"sensor\": {\"fixed\": 100}");
        files.Write("parts/industrial.json", catalog.Replace("\"ftlRange\": {\"fixed\": 10}", $"\"ftlRange\": {{\"fixed\": {ftlSectors}}}"));
        Fit(files.Root);
        return files.Load();
    }

    /// <summary>The design number of the mining vessel, which jumps by wormhole.</summary>
    public const int Mining = 3;

    /// <summary>The design number of the survey vessel, which jumps by rift.</summary>
    public const int Survey = 4;

    // Fixtures that replace the Starter or add test-only parts also need a matching starting grant.
    internal static void GrantCatalogue(string root)
    {
        var parts = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "parts", "industrial.json")))!["parts"]!.AsArray();
        var grant = parts.Where(p => (string?)p!["role"] is not ("escapeDrone" or "workDrone"))
            .Select(p => $"{p!["id"]} {p["size"]}").ToArray();
        var rules = new { startingPoints = 10000, requestTicks = 6, nodes = new[] { new { name = "Fixture", cost = 0, requires = Array.Empty<string>(), parts = grant } } };
        File.WriteAllText(Path.Combine(root, "rules", "research.json"), System.Text.Json.JsonSerializer.Serialize(rules));
    }

    /// <summary>Puts the test fleet into a copy of the content laid out as <c>content/</c> is.</summary>
    public static void Fit(string root)
    {
        // Two more S drive modules, the jump drive's twins with another drive each.
        var catalogPath = Path.Combine(root, "parts", "industrial.json");
        var catalog = JsonNode.Parse(File.ReadAllText(catalogPath))!;
        var parts = catalog["parts"]!.AsArray();
        var jump = parts.First(part => (string?)part!["id"] == "ftl" && (string?)part["size"] == "S")!;
        foreach (var (id, drive) in new[] { ("ftlWormhole", "wormhole"), ("ftlRift", "rift") })
        {
            var twin = jump.DeepClone();
            twin["id"] = id;
            twin["drive"] = drive;
            parts.Add(twin);
        }
        File.WriteAllText(catalogPath, catalog.ToJsonString());
        GrantCatalogue(root);

        foreach (var (file, from, module) in new[] { ("mining_vessel", "miner", "ftlWormhole"), ("survey_vessel", "surveyor", "ftlRift") })
        {
            var text = File.ReadAllText(Path.Combine(root, "parts", from + ".json"));
            const string drive = "{ \"type\": \"ftl\", \"size\": \"S\"";
            Assert.Equal(1, text.Split(drive).Length - 1);
            File.WriteAllText(Path.Combine(root, "parts", file + ".json"), text.Replace(drive, $"{{ \"type\": \"{module}\", \"size\": \"S\""));
        }

        var fleet = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "ships", "fleet.json")))!;
        fleet["starter"] = JsonNode.Parse("""{ "file": "skiff", "name": "Skiff", "class": "ship", "color": [0.46, 0.48, 0.52] }"""u8);
        fleet["startingFleet"] = JsonNode.Parse("""
            [
              { "file": "mining_vessel", "name": "Mining Vessel", "class": "ship", "color": [0.5, 0.42, 0.3] },
              { "file": "survey_vessel", "name": "Survey Vessel", "class": "ship", "color": [0.3, 0.42, 0.5] }
            ]
            """u8);
        File.WriteAllText(Path.Combine(root, "ships", "fleet.json"), fleet.ToJsonString());
    }
}
