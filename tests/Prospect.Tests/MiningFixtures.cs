using System.Numerics;
using System.Reflection;
using System.Text.Json.Nodes;
using Prospect.Engine.Net;
using Prospect.Engine.Time;
using Prospect.Game.Client;
using Prospect.Game.Server;
using Prospect.Game.World;
using Prospect.Game.World.RockEditing;
using Xunit;

namespace Prospect.Tests;

/// <summary>
/// What the mining laser tests share: the shipped content with the Miner as the starting ship and a third mining laser
/// under its fuselage (<see cref="Make"/>), a rock to aim at, and a real server with real clients ticked by hand.
/// </summary>
internal static class MiningFixtures
{
    private static readonly Lazy<GameContent> Standard = new(() => Make());

    /// <summary>The content of <see cref="Make"/> with no change: the Miner with lasers in groups 1 and 2 and one in none.</summary>
    public static GameContent Content => Standard.Value;

    /// <summary>Where each laser sits along the fuselage's top face, in thousandths of a metre from its middle.</summary>
    private static readonly int[] Along = [-1000, 0, 1000];

    /// <summary>
    /// The shipped content whose starting ship is the Miner with its starboard laser in group 2 and a third laser under
    /// its fuselage in no group. A laser here draws <see cref="LaserPower"/> megawatts, less than the shipped one;
    /// <paramref name="parts"/> may change that like any other figure of the catalogue, <paramref name="laser"/> each
    /// mining laser part's <c>laser</c> figures, and <paramref name="rules"/> the shared flight rules' file.
    /// </summary>
    public static GameContent Make(Action<JsonArray>? parts = null, Action<ContentCopy>? other = null, Action<JsonNode>? laser = null,
        Action<JsonNode>? rules = null)
    {
        using var copy = new ContentCopy();
        copy.Write("parts/laser_miner.json", MinerJson(copy));
        var fleet = JsonNode.Parse(copy.Read("ships/fleet.json"))!;
        fleet["starter"] = JsonNode.Parse("""{ "file": "laser_miner", "name": "Miner", "class": "ship", "color": [0.46, 0.48, 0.52] }"""u8);
        // A second hull for each player, with no laser: one the player owns and does not fly.
        fleet["startingFleet"] = JsonNode.Parse("""[{ "file": "skiff", "name": "Skiff", "class": "ship", "color": [0.5, 0.42, 0.3] }]"""u8);
        copy.Write("ships/fleet.json", fleet.ToJsonString());
        var node = JsonNode.Parse(copy.Read("parts/industrial.json"))!;
        var catalog = node["parts"]!.AsArray();
        foreach (var part in catalog)
            if ((string?)part!["id"] == "miningLaser")
            {
                part["laser"]!["power"] = LaserPower;
                laser?.Invoke(part["laser"]!);
            }
        parts?.Invoke(catalog);
        copy.Write("parts/industrial.json", node.ToJsonString());

        if (rules is not null)
        {
            var file = JsonNode.Parse(copy.Read("rules/ships.json"))!;
            rules(file);
            copy.Write("rules/ships.json", file.ToJsonString());
        }

        other?.Invoke(copy);
        FleetContent.GrantCatalogue(copy.Root);
        return copy.Load();
    }

    /// <summary>The figures of the starting ship's first laser, as every laser rule reads them.</summary>
    public static LaserSpec Laser(GameContent content) => content.Starter.Mounts[content.Starter.Lasers[0]].Type.Laser!;

    /// <summary>Megawatts a laser of these fixtures draws while it fires.</summary>
    public const float LaserPower = 3f;

    /// <summary>
    /// The Miner's design file with its two lasers moved onto the top face of its fuselage and a third put beside them,
    /// all three pointing straight up out of the hull (+Y), as the tests aim: A in group 1, B in group 2, C in none.
    /// </summary>
    private static string MinerJson(ContentCopy copy)
    {
        var miner = JsonNode.Parse(copy.Read("parts/miner.json"))!;
        miner["version"] = 3;
        var tree = miner["parts"]!.AsArray();
        Assert.Equal("fuselage", (string?)tree[1]!["type"]);
        Assert.Equal("miningLaser", (string?)tree[2]!["type"]);
        Assert.Equal("miningLaser", (string?)tree[3]!["type"]);
        JsonNode Laser(int at, string group) => new JsonObject
        {
            ["type"] = "miningLaser",
            ["size"] = "S",
            ["parent"] = 1,
            ["join"] = new JsonObject { ["on"] = "face:0:2", ["using"] = "base", ["v"] = Along[at] },
            ["options"] = new JsonObject { ["group"] = group },
        };
        tree[2] = Laser(0, "1");
        tree[3] = Laser(1, "2");
        TestShips.Insert(tree, 4, Laser(2, "none"));
        return miner.ToJsonString();
    }

    /// <summary>
    /// The place in <see cref="HullDesign.Lasers"/> of the laser the design puts in <paramref name="group"/>. The
    /// fixture's three lasers are in three groups, so the group names one; the tree's canonical order moves parts
    /// from where the design file has them.
    /// </summary>
    private static int OfGroup(HullDesign design, int group)
    {
        for (var k = 0; k < design.Lasers.Length; k++)
            if (design.Mounts[design.Lasers[k]].Group == group) return k;
        throw new InvalidOperationException($"No laser is in group {group}.");
    }

    /// <summary>Laser A, in group 1.</summary>
    public static int PartA(HullDesign design) => OfGroup(design, 1);

    /// <summary>Laser B, in group 2.</summary>
    public static int PartB(HullDesign design) => OfGroup(design, 2);

    /// <summary>Laser C, in no group.</summary>
    public static int PartC(HullDesign design) => OfGroup(design, ActionGroups.None);

    /// <summary>The part of the tree laser C is, under the fuselage with nothing hanging on it.</summary>
    public static int PartOfC(HullDesign design) => design.Mounts[design.Lasers[PartC(design)]].Parent;

    /// <summary>The mask with these groups set.</summary>
    public static ushort Mask(params int[] groups)
    {
        ushort mask = 0;
        foreach (var group in groups) mask |= ActionGroups.Bit(group);
        return mask;
    }

    /// <summary>
    /// A scrapable rock near home of at least <paramref name="minRadius"/> metres that holds at least one ore, the
    /// nearest to the home sector and the smallest of its sector, so a ray finds it cheaply.
    /// </summary>
    public static (RockRef Rock, Asteroid Asteroid) FindRock(RockField rocks, float minRadius = 20f, float maxRadius = 400f)
    {
        for (var ring = 0; ring <= 6; ring++)
            for (var x = -ring; x <= ring; x++)
                for (var z = -ring; z <= ring; z++)
                {
                    if (Math.Max(Math.Abs(x), Math.Abs(z)) != ring) continue;
                    var coord = new SectorCoord(x, 0, z);
                    var sector = rocks.Sector(coord);
                    for (var i = 0; i < sector.AsteroidCount; i++)
                    {
                        ref readonly var rock = ref sector.Asteroids[i];
                        if (RockEditRules.Scrapable(rock.Shape) && rock.Radius >= minRadius && rock.Radius <= maxRadius && rock.Resource >= 0 && rock.Grade > 0.2f)
                            return (new RockRef(coord, i), rock);
                    }
                }

        throw new InvalidOperationException("No rock near home.");
    }

    /// <summary>The distance from a rock's centre to its surface along a world direction.</summary>
    public static float Surface(Asteroid rock, Vector3 direction) =>
        rock.Radius * AsteroidShape.RadiusAlong(rock.Shape, Vector3.Normalize(Vector3.Transform(direction, Quaternion.Conjugate(rock.Rotation))));

    /// <summary>
    /// Whether the edit list of a rock holds a scrape: a position is in a metre-radius pit when the rock's cut says
    /// it is inside one.
    /// </summary>
    public static int EditsOn(ServerHost server, RockRef rock)
    {
        var slot = server.RockEdits.Log.SlotOf(rock);
        return slot < 0 ? 0 : server.RockEdits.Log.EditsOf(slot);
    }

    /// <summary>The edits of a rock in the order they were made.</summary>
    public static List<RockScrape> EditList(ServerHost server, RockRef rock)
    {
        var edits = new List<RockScrape>();
        var log = server.RockEdits.Log;
        var slot = log.SlotOf(rock);
        if (slot < 0) return edits;
        for (var index = log.FirstOf(slot); index >= 0; index = log.NextOf(index)) edits.Add(log.EditAt(index));
        return edits;
    }

    /// <summary>A private field of a server.</summary>
    public static T Field<T>(ServerHost server, string name) =>
        (T)typeof(ServerHost).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(server)!;
}

/// <summary>A real server and two real clients on in-process links, ticked by hand with a clock that moves only when the test says so.</summary>
internal sealed class MiningRig : IDisposable
{
    internal readonly GameContent Content;
    internal readonly ServerHost Server;
    internal readonly ClientSession[] Clients;
    internal readonly HullStore Hulls;
    internal readonly RockField Rocks;
    private readonly ManualTime _clock = new();
    private readonly LoopbackLink[] _links;
    internal long Tick;

    internal MiningRig(GameContent? content = null, int clients = 2)
    {
        Content = content ?? MiningFixtures.Content;
        _links = new LoopbackLink[clients];
        for (var i = 0; i < clients; i++) _links[i] = new LoopbackLink();
        Server = new ServerHost(new ServerConfig { MaxPlayers = clients, Clock = _clock }, Content, [.. _links.Select(l => l.Server)]);
        Clients = [.. _links.Select((l, i) => new ClientSession(l.Client, Content, $"Miner{i}", clock: _clock))];
        Hulls = MiningFixtures.Field<HullStore>(Server, "_hulls");
        Rocks = MiningFixtures.Field<RockField>(Server, "_rocks");
        Until(() => Clients.All(c => c.AcquireSnapshot().OwnHull >= 0 && c.AcquireSnapshot().Hulls[c.AcquireSnapshot().OwnHull].Id != 0));
    }

    internal SessionSnapshot Snap(int client = 0) => Clients[client].AcquireSnapshot();

    internal uint Own(int client = 0) { var s = Snap(client); return s.Hulls[s.OwnHull].Id; }

    internal int Slot(int client = 0) => (int)(Own(client) & 0xFFFF);

    internal HullDesign DesignOf(int client = 0) => Content.Designs[Hulls.Info(Slot(client)).Design];

    internal PlayerInputBridge Input(int client = 0) => Clients[client].Input;

    internal void Step(int count = 1)
    {
        for (var n = 0; n < count; n++)
        {
            _clock.Advance(ManualTime.Tick);
            ((ITickHandler)Server).Tick(Tick);
            foreach (var client in Clients) ((ITickHandler)client).Tick(Tick);
            Tick++;
        }
    }

    internal void Until(Func<bool> condition, int steps = 4000)
    {
        for (var n = 0; n < steps && !condition(); n++) { Step(); Thread.Sleep(1); }
        Assert.True(condition());
    }

    /// <summary>
    /// Puts a client's flown hull at rest, nose to -Z and turned to the world's axes, <paramref name="standoff"/>
    /// metres from the rock's surface on the line through the rock's centre that runs along <paramref name="aim"/>
    /// (a unit vector from the hull to the rock), and lets the clients learn of it.
    /// </summary>
    internal void Place(int client, RockRef rock, Vector3 aim, float standoff, Quaternion? orientation = null)
    {
        var asteroid = Rocks.Sector(rock.Sector).Asteroids[rock.Index];
        var centre = Content.Galaxy.CenterOf(rock.Sector) + asteroid.LocalPosition;
        ref var state = ref Hulls.State(Slot(client));
        state.Position = centre - aim * (MiningFixtures.Surface(asteroid, -aim) + standoff);
        state.Orientation = orientation ?? Quaternion.Identity;
        state.Velocity = Vector3.Zero;
        state.AngularVelocity = Vector3.Zero;
        Step(12);
    }

    /// <summary>Sends the pilot's firing intent: the groups, and a camera at the hull looking along <paramref name="direction"/>.</summary>
    internal void Aim(int client, ushort groups, Vector3 direction, uint? hull = null) =>
        Input(client).AimLasers(hull ?? Own(client), groups, Vector3.Zero, direction);

    /// <summary>The edits the server holds for a rock, counted.</summary>
    internal int Edits(RockRef rock) => MiningFixtures.EditsOn(Server, rock);

    public void Dispose()
    {
        foreach (var client in Clients) client.Dispose();
        Server.Dispose();
        foreach (var link in _links) link.Dispose();
    }
}
