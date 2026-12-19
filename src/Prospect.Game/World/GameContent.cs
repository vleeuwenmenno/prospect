using System.Numerics;
using Prospect.Engine.IO;
using Prospect.Engine.Time;

namespace Prospect.Game.World;

/// <summary>The data both the server and the client need to run the simulation, loaded from <c>content/</c>.</summary>
public sealed class GameContent
{
    private GameContent(
        Galaxy galaxy,
        BlockCatalog blocks,
        WorldSettingCatalog settingCatalog,
        in WorldSettings settings,
        FlightRules rules,
        HullDesign[] designs,
        int pod,
        int drone,
        int[] startingFleet,
        SocialRules social,
        ContentIdentity identity,
        BlockTransferRules blockTransfers,
        EditorRules editor,
        ExplorationRules exploration,
        CargoCatalog cargo,
        ContentIdentity saveIdentity,
        DroneRules drones,
        int workDrone,
        RockEditing.RockEditRules rockEdits,
        MiningRules mining,
        PartCatalog parts,
        PartShipFile? partShip,
        PartShipFile? starter
    )
    {
        Parts = parts;
        PartShip = partShip;
        Starter = starter;
        RockEdits = rockEdits;
        Mining = mining;
        Drones = drones;
        WorkDroneDesign = workDrone;
        Cargo = cargo;
        SaveIdentity = saveIdentity;
        Exploration = exploration.ForSectorSize(galaxy.SectorSize);
        Editor = editor;
        BlockTransfers = blockTransfers;
        Identity = identity;
        Social = social;
        DroneDesign = drone;
        Galaxy = galaxy;
        Blocks = blocks;
        SettingCatalog = settingCatalog;
        Settings = settings;
        Rules = rules;
        Designs = designs;
        PodDesign = pod;
        StartingFleet = startingFleet;
    }

    /// <summary>
    /// Every hull design, indexed by the design number hulls carry on the wire, with its figures worked out
    /// under <see cref="Settings"/>.
    /// </summary>
    public HullDesign[] Designs { get; }

    /// <summary>Shared block recovery budgets.</summary>
    public BlockTransferRules BlockTransfers { get; }

    /// <summary>
    /// The ship editor's limits as this machine's files have them. A server enforces its own and tells a client
    /// what it refused and how long to wait, so they are not part of <see cref="Identity"/>.
    /// </summary>
    public EditorRules Editor { get; }
    public ExplorationRules Exploration { get; }

    /// <summary>What a scrape of a rock may be, the size of the bricks it is kept in and how much a world may hold.</summary>
    public RockEditing.RockEditRules RockEdits { get; }

    /// <summary>How a mining laser's beam turns into scrapes, and how the ore it frees adds up into loose chunks.</summary>
    public MiningRules Mining { get; }

    /// <summary>
    /// Social limits as this machine's files have them. A server enforces its own; a client's only shape what
    /// its interface offers, so they are not part of <see cref="Identity"/>.
    /// </summary>
    public SocialRules Social { get; }

    /// <summary>
    /// What the shared content comes to: the block catalogue with its rules and limits, the world setting
    /// catalogue, galaxy rules, bulk transfer limits and the evaluator's version. Designs arrive separately. A
    /// server lets a client in only when theirs are the same. A world's settings are not part of it: they travel
    /// in the welcome, so <see cref="WithSettings"/> keeps it.
    /// </summary>
    public ContentIdentity Identity { get; }

    /// <summary>Save compatibility excludes cargo tuning, which has its own validated migration.</summary>
    public ContentIdentity SaveIdentity { get; }

    /// <summary>Every setting a world can have: what it is called, its range and its default.</summary>
    public WorldSettingCatalog SettingCatalog { get; }

    /// <summary>
    /// The world settings this content is evaluated under. Loaded content has the defaults; a server and each
    /// client that joins it get their own with <see cref="WithSettings"/>.
    /// </summary>
    public WorldSettings Settings { get; }

    /// <summary>The flight rules with <see cref="Settings"/> applied.</summary>
    public FlightRules Rules { get; }

    /// <summary>Index of the command pod's design.</summary>
    public int PodDesign { get; }

    /// <summary>Index of the design of the small craft a player flies after leaving a hull.</summary>
    public int DroneDesign { get; }

    /// <summary>Index of the design of the drones a drone bay keeps and launches.</summary>
    public int WorkDroneDesign { get; }

    /// <summary>How drones leave, hold, come home and are limited (<c>content/blocks/drones.json</c>).</summary>
    public DroneRules Drones { get; }

    /// <summary>Designs of the hulls a new player is given besides the pod.</summary>
    public int[] StartingFleet { get; }

    public BlockCatalog Blocks { get; }

    /// <summary>Shared container sizes and packing grid.</summary>
    public CargoCatalog Cargo { get; }

    /// <summary>The galaxy's rules. Apply a server's seed with <see cref="Galaxy.WithSeed"/> to get its galaxy.</summary>
    public Galaxy Galaxy { get; }

    /// <summary>The command pod every player starts in.</summary>
    public HullDesign Pod => Designs[PodDesign];

    /// <summary>
    /// The catalogue of ship parts (<c>content/parts/industrial.json</c>): what a part design is read under and a
    /// part ship flies by. Shared content, so in <see cref="Identity"/>, and what a saved part ship is rebuilt
    /// under, so in <see cref="SaveIdentity"/>.
    /// </summary>
    public PartCatalog Parts { get; }

    /// <summary>
    /// The example part ship <c>fleet.json</c> names (<c>partShip</c>), or null when it names none. It is no design
    /// of the catalogue until <see cref="WithPartShip"/> makes it one.
    /// </summary>
    public PartShipFile? PartShip { get; }

    /// <summary>
    /// The ship of parts every new owner starts in (<c>starter</c> in <c>fleet.json</c>, <c>content/parts/starter.json</c>),
    /// or null when the files name none, as the test fleet's do: a new owner is then given the pod. It is no design of
    /// the catalogue until a server adds it (<see cref="WithPartShip(PartShipFile)"/>); ship files are in no identity.
    /// </summary>
    public PartShipFile? Starter { get; }

    /// <summary>
    /// This content as a world with the given settings plays by it: the same blocks, designs and galaxy rules,
    /// with every figure that a setting touches worked out again. Nothing here is changed, so one process can
    /// hold several worlds: a server and its client in a local game, or one server after another. The settings
    /// are brought into range first, wherever they came from.
    /// </summary>
    public GameContent WithSettings(in WorldSettings settings)
    {
        var clean = SettingCatalog.Sanitize(settings);
        if (clean == Settings)
            return this;

        // Always from the rules as the files give them, so settings never stack on earlier settings.
        var rules = Blocks.Rules.Under(SettingCatalog, clean);
        var designs = new HullDesign[Designs.Length];
        for (var i = 0; i < designs.Length; i++)
            designs[i] = Designs[i].WithRules(rules);
        return new GameContent(Galaxy.Under(SettingCatalog, clean), Blocks, SettingCatalog, clean, rules, designs, PodDesign, DroneDesign, StartingFleet, Social, Identity, BlockTransfers, Editor, Exploration, Cargo, SaveIdentity, Drones, WorkDroneDesign, RockEdits, Mining, Parts, PartShip, Starter);
    }

    /// <summary>
    /// Whether a catalogue gives each role the kind of design the content's own files give it, or what is wrong. The
    /// pod is a ship of blocks: it is the template of a new ship of blocks, and goes with the block editor. The
    /// starting fleet is ships of blocks: only the test fleet has one. The drone a pilot is put in and the drone a bay
    /// launches are of the kind <paramref name="content"/> gives them (ships of parts in the shipped files, ships of
    /// blocks in the test fleet), and both are small craft, the bay's without a jump drive. A saved world and a server's manifest are each held to
    /// this one rule, so neither can hand a role a design its code was not written for. Null when every role fits.
    /// </summary>
    internal static string? RoleKinds(HullDesign[] designs, int pod, int drone, int workDrone, ReadOnlySpan<int> fleet, GameContent content)
    {
        static string Kind(HullDesign design) => design.Parts is null ? "a ship of blocks" : "a ship built of parts";
        if (designs[pod].Parts is not null) return "pod is a ship built of parts";
        foreach (var design in fleet)
            if (designs[design].Parts is not null) return "starting fleet is a ship built of parts";
        var ownDrone = content.Designs[content.DroneDesign];
        var ownWork = content.Designs[content.WorkDroneDesign];
        if ((designs[drone].Parts is null) != (ownDrone.Parts is null))
            return $"drone is {Kind(designs[drone])}, and this content's is {Kind(ownDrone)}";
        if ((designs[workDrone].Parts is null) != (ownWork.Parts is null))
            return $"work drone is {Kind(designs[workDrone])}, and this content's is {Kind(ownWork)}";
        if (designs[drone].Class != HullClass.Fighter) return "drone is not a small craft";
        if (designs[workDrone].Class != HullClass.Fighter || designs[workDrone].Flight.Ftl != FtlKind.None)
            return "work drone is not a small craft without a jump drive";
        return null;
    }

    internal GameContent WithCatalogue(HullDesign[] designs, int pod, int drone, int[] fleet, int workDrone) =>
        new(Galaxy, Blocks, SettingCatalog, Settings, Rules, (HullDesign[])designs.Clone(), pod, drone,
            (int[])fleet.Clone(), Social, Identity, BlockTransfers, Editor, Exploration, Cargo, SaveIdentity, Drones, workDrone, RockEdits, Mining, Parts, PartShip, Starter);

    /// <summary>
    /// This content with one more design at the end of the catalogue. Every design it had keeps its number and is
    /// the same object, so whatever holds a design or its number stays right. Nothing here is changed.
    /// </summary>
    internal GameContent WithDesign(HullDesign design)
    {
        if (Designs.Length >= byte.MaxValue) throw new InvalidOperationException("The design catalogue is full.");
        var designs = new HullDesign[Designs.Length + 1];
        Designs.CopyTo(designs, 0);
        designs[^1] = design;
        return new GameContent(Galaxy, Blocks, SettingCatalog, Settings, Rules, designs, PodDesign, DroneDesign, StartingFleet, Social, Identity, BlockTransfers, Editor, Exploration, Cargo, SaveIdentity, Drones, WorkDroneDesign, RockEdits, Mining, Parts, PartShip, Starter);
    }

    /// <summary>
    /// This content with its example part ship (<see cref="PartShip"/>) as one more design at the end of the
    /// catalogue, admitted the way a received design is: encoded and taken back through
    /// <see cref="DesignBytes.Decode"/>. A server that gives players a part ship
    /// (<see cref="Server.ServerConfig.PartShips"/>) starts from this; the shipped catalogue is without it, and a
    /// saved world has it once such a server has run it. Throws <see cref="InvalidDataException"/> when the content
    /// names no part ship.
    /// </summary>
    public GameContent WithPartShip() =>
        WithPartShip(PartShip ?? throw new InvalidDataException("fleet.json names no part ship (partShip)."));

    /// <summary>
    /// As <see cref="WithPartShip()"/>, for any ship of parts the files give (<see cref="PartShip"/> or
    /// <see cref="Starter"/>): one more design at the end, admitted as a received design is.
    /// </summary>
    public GameContent WithPartShip(PartShipFile ship)
    {
        var bytes = PartShipBytes(ship);
        return WithDesign(DesignBytes.Decode(bytes, System.Security.Cryptography.SHA256.HashData(bytes), this, parts: true));
    }

    /// <summary>
    /// The canonical bytes of the example part ship as this content's rules build it: what a catalogue holds for it,
    /// so a saved world that has the ship already is found to have it. Throws <see cref="InvalidDataException"/>
    /// when the content names no part ship or the ship is too large to be sent.
    /// </summary>
    internal byte[] PartShipBytes() =>
        PartShipBytes(PartShip ?? throw new InvalidDataException("fleet.json names no part ship (partShip)."));

    /// <summary>As <see cref="PartShipBytes()"/>, for any ship of parts the files give.</summary>
    internal byte[] PartShipBytes(PartShipFile ship)
    {
        var built = HullDesign.OfParts(ship.Name, ship.Class, ship.Color, ship.Tree, Rules, Blocks.Limits, "part ship");
        var bytes = DesignBytes.Encode(built);
        if (bytes.Length > BlockTransfers.MaxBytes)
            throw new InvalidDataException("The part ship exceeds the bulk transfer limit.");
        return bytes;
    }

    /// <summary>Loads the content shipped beside the executable.</summary>
    public static GameContent Load() => Load(AppPaths.Content());

    /// <summary>
    /// Loads the content in a directory laid out as <c>content/</c> is, and works out its
    /// <see cref="Identity"/> from the same files.
    /// </summary>
    public static GameContent Load(string directory, bool cargoShip = false) => Load(directory, cargoShip ? CargoShipKey : PartShipKey);

    /// <summary>The <c>fleet.json</c> entry of the example ship of parts a server gives a new owner.</summary>
    public const string PartShipKey = "partShip";

    /// <summary>The <c>fleet.json</c> entry of the ship of parts every new owner starts in (<see cref="Starter"/>).</summary>
    public const string StarterKey = "starter";

    /// <summary>The entry of the example that carries a rack and a tractor beam.</summary>
    public const string CargoShipKey = "cargoShip";

    /// <summary>The entry of the example that mines: lasers, a tractor beam, a hopper and bins.</summary>
    public const string MiningShipKey = "miningShip";

    /// <summary>The entry of the example with a drone bay, the module scanners, a sensor mast, a rack and a tractor beam.</summary>
    public const string SurveyShipKey = "surveyShip";

    /// <summary>
    /// As the other form, naming which of <c>fleet.json</c>'s example ships of parts is the content's part ship
    /// (<see cref="PartShipKey"/>, <see cref="CargoShipKey"/>, <see cref="MiningShipKey"/> or
    /// <see cref="SurveyShipKey"/>). Ship files are not in
    /// the identity, so the choice changes neither it nor what a saved world needs.
    /// </summary>
    public static GameContent Load(string directory, string example)
    {
        AsteroidShape.Prepare();
        RockInteriorSurface.Prepare();
        // Every file the server and the client must agree on is loaded through this, which is what puts it in
        // the identity: a file the shared simulation reads cannot be added here and left out there. The order
        // of the calls is the order the files are hashed in.
        var identity = new ContentIdentityBuilder();
        var saveIdentity = new ContentIdentityBuilder();
        string At(string folder, string file) => Path.Combine(directory, folder, file);
        byte[] Shared(string folder, string file)
        {
            var name = folder + "/" + file;
            var bytes = identity.Add(name, At(folder, file));

            // Cargo tuning has its own migration. Everything else a saved hull is rebuilt under is in a save's
            // identity, the part catalogue included: a saved part ship's parts, hit points and tanks only fit the
            // parts as they were, as a block ship's only fit the blocks.
            if (name == "blocks/cargo.json") return bytes;
            if (name == "blocks/blocks.json")
            {
                var node = System.Text.Json.Nodes.JsonNode.Parse(bytes)!;
                foreach (var entry in node["blocks"]!.AsObject())
                    if (entry.Value?["cargo"] is { } capacity && capacity.GetValue<double>() > 0) entry.Value!["cargo"] = 1;
                saveIdentity.Add(name, System.Text.Encoding.UTF8.GetBytes(node.ToJsonString()));
            }
            else saveIdentity.Add(name, bytes);
            return bytes;
        }

        var cargo = CargoCatalog.Parse(Shared("blocks", "cargo.json"));
        var blocks = BlockCatalog.Parse(Shared("blocks", "blocks.json"), At("blocks", "blocks.json"));
        var drones = DroneRules.Parse(Shared("blocks", "drones.json"));
        foreach (var type in blocks.Types)
            if (type.Cargo > 0 && (type.Cargo != CargoPacking.Capacity(cargo, new GridSize(1, 1, 1), 1f)
                || !type.BoxOnly || (type.SizeRules.TryGetValue("cargo", out var exponent) && exponent != 1)))
                throw new InvalidDataException("Rack capacity must match the cargo grid and scale linearly.");
        var settingCatalog = WorldSettingCatalog.Parse(Shared("rules", "settings.json"), At("rules", "settings.json"));
        var exploration = ExplorationRules.Parse(Shared("rules", "exploration.json"));
        var rockEdits = RockEditing.RockEditRules.Parse(Shared("rules", "rock_edits.json"));
        var mining = MiningRules.Parse(Shared("rules", "mining.json"));
        foreach (var type in blocks.Types)
            if (type.Laser is { } laser && (laser.CutRadius * 1000 < rockEdits.MinRadiusMm || laser.CutRadius * 1000 > rockEdits.MaxRadiusMm
                || mining.BiteMetres > laser.CutRadius * 2))
                throw new InvalidDataException($"{type.Id}: a laser's cut radius must be a scrape radius rock_edits.json allows, and mining.json's bite at most its width.");
        var settings = settingCatalog.Defaults;
        var rules = blocks.Rules.Under(settingCatalog, settings);
        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(At("ships", "fleet.json")));
        var root = document.RootElement;
        var transfers = BlockTransferRules.Parse(Shared("net", "blocks.json"));
        long catalogueBytes = 0;
        var ids = new List<string>();
        var designs = new List<HullDesign>();
        foreach (var id in root.GetProperty("designs"u8).EnumerateArray())
        {
            if (designs.Count == 255) throw new InvalidDataException("Too many designs.");
            ids.Add(id.GetString()!);
            designs.Add(HullDesign.Parse(File.ReadAllBytes(At("ships", ids[^1] + ".json")), At("ships", ids[^1] + ".json"), blocks, rules));
            var size = DesignBytes.Encode(designs[^1]).Length;
            catalogueBytes += size;
            if (size > transfers.MaxBytes || !transfers.AllowsCatalogue(catalogueBytes))
                throw new InvalidDataException("Catalogue exceeds shared resource budgets.");
        }

        int Index(string id) =>
            ids.IndexOf(id) is >= 0 and var index ? index : throw new InvalidDataException($"fleet.json: unknown design \"{id}\"");

        var fleet = new List<int>();
        foreach (var id in root.GetProperty("startingFleet"u8).EnumerateArray())
            fleet.Add(Index(id.GetString()!));
        if (designs.Count is 0 or > byte.MaxValue)
            throw new InvalidDataException("fleet.json: needs between 1 and 255 designs");

        var galaxy = Galaxy.Parse(Shared("galaxy", "galaxy.json"), At("galaxy", "galaxy.json")).Under(settingCatalog, settings);
        galaxy = galaxy.WithInteriors(RockInteriorRules.Parse(Shared("galaxy", "interiors.json"), At("galaxy", "interiors.json")));
        foreach (var resource in galaxy.Resources)
            if (cargo.Density(resource.Id) <= 0)
                throw new InvalidDataException("Every galaxy resource needs a cargo density.");

        // The part catalogue: a part design names its parts by their place in it, and both sides fly a part ship
        // by its figures. The example part ship is a design file like those of ships/, read under the catalogue.
        var parts = PartCatalog.Load(System.Text.Encoding.UTF8.GetString(Shared("parts", "industrial.json")).TrimStart('\uFEFF'), cargo);
        // A laser part cuts by the rules a laser block does: a radius a scrape may have, and a bite no wider than the cut.
        foreach (var part in parts.Parts)
            if (part.Laser is { } beam && (beam.CutRadius * 1000 < rockEdits.MinRadiusMm || beam.CutRadius * 1000 > rockEdits.MaxRadiusMm
                || mining.BiteMetres > beam.CutRadius * 2))
                throw new InvalidDataException($"{part.Id}: a laser's cut radius must be a scrape radius rock_edits.json allows, and mining.json's bite at most its width.");
        var partShip = root.TryGetProperty(example, out var named) ? PartShipFile.Read(named, parts, directory) : null;

        // Not shared: the server enforces its own social limits and the wire's bounds are fixed in code, so a
        // client with other numbers shows another party size or chat counter and nothing in the simulation moves.
        var social = SocialRules.Load(Path.Combine(directory, "net", "social.json"));

        // Not shared either: only the server applies the editor's limits, and it tells a client what it decided.
        var editor = EditorRules.Load(Path.Combine(directory, "net", "editor.json"), transfers);

        // The part a new ship of parts starts as must be a ship on its own, and small enough to be sent under the
        // editor's own limit with the longest name a ship may have: found here, not when the first player asks. The
        // limit is never more than the largest design the catalogue admits, so it bounds the parts an upload carries.
        if (!PartDesigns.TryLone(parts, editor.NewPartShipRoot, editor.NewPartShipSize, out var lone, out var loneError))
            throw new InvalidDataException($"net/editor.json: newPartShipRoot is no ship on its own: {loneError}");
        if (PartDesigns.Length(new string('x', 255), lone!.Parts.Length) > editor.PartDesignBytes)
            throw new InvalidDataException("net/editor.json: partDesignBytes is less than a new ship of parts takes.");
        if (editor.PartDesignBytes > PartDesigns.MaxBytes(parts))
            throw new InvalidDataException($"net/editor.json: partDesignBytes is more than the largest design the part catalogue admits ({PartDesigns.MaxBytes(parts)}).");

        foreach (var design in designs)
            if ((long)BlockSet.WordCount(design.BlockCount) * sizeof(ulong) > transfers.MaxBytes)
                throw new InvalidDataException("A design's block set exceeds the bulk transfer limit.");
        // The drone a pilot is put in and the drone a bay launches are each either a ship of blocks the designs list
        // names, or a ship of parts: a design file under parts/ with its name, class and colour, as the starter is.
        // A ship of parts is appended to the catalogue as any received design is, once the content exists to admit it.
        var podIndex = Index(root.GetProperty("pod"u8).GetString()!);
        var droneEntry = root.GetProperty("drone"u8);
        var workEntry = root.GetProperty("workDrone"u8);
        int Role(System.Text.Json.JsonElement entry) =>
            entry.ValueKind == System.Text.Json.JsonValueKind.String ? Index(entry.GetString()!) : podIndex;
        var content = new GameContent(
            galaxy,
            blocks,
            settingCatalog,
            settings,
            rules,
            [.. designs],
            podIndex,
            Role(droneEntry),
            [.. fleet],
            social,
            identity.Build(),
            transfers,
            editor,
            exploration,
            cargo,
            saveIdentity.Build(),
            drones,
            Role(workEntry),
            rockEdits,
            mining,
            parts,
            partShip,
            root.TryGetProperty(StarterKey, out var starter) ? PartShipFile.Read(starter, parts, directory) : null
        );
        if (droneEntry.ValueKind == System.Text.Json.JsonValueKind.Object)
        {
            content = content.WithPartShip(PartShipFile.Read(droneEntry, parts, directory));
            content = content.WithCatalogue(content.Designs, content.PodDesign, content.Designs.Length - 1, content.StartingFleet, content.WorkDroneDesign);
        }

        if (workEntry.ValueKind == System.Text.Json.JsonValueKind.Object)
        {
            content = content.WithPartShip(PartShipFile.Read(workEntry, parts, directory));
            content = content.WithCatalogue(content.Designs, content.PodDesign, content.DroneDesign, content.StartingFleet, content.Designs.Length - 1);
        }

        // The drone a bay launches is a small craft with no drive to leave its base behind with.
        var workDrone = content.Designs[content.WorkDroneDesign];
        if (content.WorkDroneDesign == podIndex && workEntry.ValueKind != System.Text.Json.JsonValueKind.String
            || workDrone.Class != HullClass.Fighter || workDrone.Flight.Ftl != FtlKind.None)
            throw new InvalidDataException("fleet.json: workDrone must be a small craft without a jump drive");
        if (content.PodDesign >= designs.Count || content.Pod.Parts is not null)
            throw new InvalidDataException("fleet.json: pod must be a ship of blocks the designs list names");
        if (RoleKinds(content.Designs, content.PodDesign, content.DroneDesign, content.WorkDroneDesign, content.StartingFleet, content) is { } wrong)
            throw new InvalidDataException($"fleet.json: {wrong}");
        return content;
    }
}

/// <summary>
/// A part ship as the files give it: the tree of a design file under <c>content/parts/</c>, and the name, class and
/// colour <c>fleet.json</c> gives it, which a part design file does not carry.
/// </summary>
public sealed record PartShipFile(string Name, HullClass Class, Vector3 Color, PartTree Tree)
{
    /// <summary>Reads the <c>partShip</c> entry of <c>fleet.json</c> and the design file it names.</summary>
    internal static PartShipFile Read(System.Text.Json.JsonElement entry, PartCatalog parts, string directory)
    {
        var file = entry.GetProperty("file"u8).GetString()!;
        if (file.Length == 0 || file.AsSpan().IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || file.Contains('.'))
            throw new InvalidDataException("fleet.json: partShip.file is a design's name under parts/, without a folder or an extension");
        var kind = entry.GetProperty("class"u8).GetString() switch
        {
            "ship" => HullClass.Ship,
            "fighter" => HullClass.Fighter,
            "station" => HullClass.Station,
            _ => throw new InvalidDataException("fleet.json: partShip has an unknown class"),
        };
        var color = entry.GetProperty("color"u8);
        if (color.GetArrayLength() != 3)
            throw new InvalidDataException("fleet.json: partShip.color is three numbers");
        var path = Path.Combine(directory, "parts", file + ".json");
        if (!PartBytes.TryJson(parts, File.ReadAllBytes(path), out var tree, out var error))
            throw new InvalidDataException($"{path}: {error}");
        return new PartShipFile(entry.GetProperty("name"u8).GetString()!, kind,
            new Vector3(color[0].GetSingle(), color[1].GetSingle(), color[2].GetSingle()), tree!);
    }
}

/// <summary>What a hull is made of right now: its design and which of the design's blocks it still has.</summary>
public ref struct HullBody
{
    public HullDesign Design;
    internal Span<VisualDamageState> Visual;
    internal ReadOnlySpan<VisualContact> Contacts;
    internal long ContactTick;

    /// <summary>Where the hull's power went in its last step; written by the hull's step.</summary>
    public PowerFlow Power;

    /// <summary>What the hull's tanks hold and what its parts burnt in its last step; written by the hull's step.</summary>
    public FuelFlow Fuel;

    /// <summary>
    /// The kilograms in each tank of <see cref="Design"/>, which the step burns from: the hull's own, kept with its
    /// block state. A body given none is flown from <see cref="HullState.Fuel"/> alone.
    /// </summary>
    public Span<double> Tanks;

    /// <summary>The hold of a ship of parts, read for its mass through the step.</summary>
    public ReadOnlySpan<HoldContainer> Cargo;

    /// <summary>What the bins of a ship of parts hold, read for its mass through the step, as <see cref="Cargo"/> is.</summary>
    public ReadOnlySpan<OreBin> Ore;

    /// <summary>
    /// The blocks the hull still has: a <see cref="BlockSet"/>. For a body that takes damage it is the set of
    /// <see cref="State"/> itself, so a block that is destroyed is gone from it at once.
    /// </summary>
    public ReadOnlySpan<ulong> Alive;

    /// <summary>
    /// Where the hull's block state is kept, for a hull that is decided here: its blocks have hit points there,
    /// and a block that runs out is taken through the store, which counts the loss and keeps the hull's sums and
    /// hit total in step. A predicting client passes none and leaves block damage to the server.
    /// </summary>
    public BlockStateStore? States;

    /// <summary>The hull's block state in <see cref="States"/>.</summary>
    public BlockStateHandle State;

    /// <summary>
    /// Working memory for contacts, large enough for the design. Needed by a step that can run into anything;
    /// a hull stepped through a <see cref="HullField"/> gets the field's.
    /// </summary>
    public ContactScratch? Scratch;

    /// <summary>Live branch counts borrowed from the block state, including on prediction.</summary>
    internal ReadOnlySpan<int> CollisionCounts;

    /// <summary>
    /// For the hull of a part ship, the flight scratch of its design: the step then flies it with
    /// <see cref="PartHull.Step"/> in place of <see cref="FlightModel.Step"/>. Null for a block ship, and for a part
    /// ship stepped with nothing to run into (<see cref="HullSim.Step(ref HullState, ref HullOrder, in FlightInput, in FlightParams, long)"/>),
    /// which is then flown from its figures alone.
    /// </summary>
    internal PartFlight? Parts;

    /// <summary>
    /// The one set of flight figures of a hull with <see cref="Parts"/>, to write to: a burn moves its mass, centre
    /// and moments within the tick, and its contacts later in that tick read them.
    /// </summary>
    internal Span<FlightParams> Figures;

    /// <summary>
    /// Set by <see cref="HullSim.Damage"/> when the body took damage, absorbed by its shield or not. A contact
    /// that only shows on the shield leaves it clear. Whoever steps the body reads it afterwards.
    /// </summary>
    public bool Damaged;
}

/// <summary>One simulation step of a hull under its pilot or its standing order.</summary>
public static class HullSim
{
    public const float Dt = (float)TickLoop.SimulationDt;


    /// <summary>
    /// How much further than the hull's own radius the search for nearby asteroids reaches, in metres: more than
    /// any contact pushes a hull back out in one tick.
    /// </summary>
    private const float ContactPad = 32f;

    /// <summary>
    /// Advances a hull one tick. With an order in force the autopilot flies and the pilot's input is ignored; the
    /// order clears itself on arrival. The server and the predicting client both call exactly this. Returns true
    /// if a collision destroyed the hull. With <paramref name="hulls"/> given the hull also runs into the hulls
    /// stored there.
    /// </summary>
    public static bool Step(
        ref HullState state,
        ref HullOrder order,
        in FlightInput pilot,
        in FlightParams flight,
        ref HullBody body,
        RockField? rocks = null,
        double tick = 0,
        RockImpulses? impulses = null,
        HullField? hulls = null
    )
    {
        var input = pilot;
        if (order.Kind == OrderKind.MoveTo)
        {
            input = Autopilot.Steer(state, order, flight, Dt, out var arrived);
            if (arrived)
                order.Kind = OrderKind.None;
        }

        var energyBefore = state.Energy;
        var attitude = state.Orientation;
        if (Jump(ref state, ref order, ref input, flight))
        {
            // The drive turns the nose onto the destination as it fires. A ship of parts keeps only attitudes the
            // wire carries unchanged (PartHull.Settle), and no part step runs in the tunnel to settle this one: left
            // as the drive wrote it, the pilot's client would arrive on an attitude a rounding from the server's.
            if (body.Parts is not null && state.Orientation != attitude)
                state.Orientation = PartHull.Settle(state.Orientation);

            // In the tunnel nothing flies, nothing burns and nothing generates; the drive may still have taken its last charge.
            body.Power = new PowerFlow { Ftl = (energyBefore - state.Energy) / Dt };
            body.Fuel = new FuelFlow { Amount = state.Fuel, Capacity = flight.FuelCapacity };
            state.Thrust = default;
            return false;
        }

        var ftl = (energyBefore - state.Energy) / Dt;
        PowerFlow flow;
        FuelFlow fuel;
        if (body.Parts is { } parts)
            PartHull.Step(parts, ref state, input, body.Alive, body.Tanks, ref body.Figures[0], out flow, out fuel, body.Cargo, body.Ore);
        else if (body.Tanks.IsEmpty)
            FlightModel.Step(ref state, input, flight, Dt, out flow, out fuel);
        else
            FlightModel.Step(ref state, input, flight, Dt, body.Tanks, body.Design.Tanks, out flow, out fuel);
        flow.Ftl = ftl;
        body.Power = flow;
        body.Fuel = fuel;

        // A part ship's mass, centre and moments are those its step ended with; a block ship's did not move.
        ref readonly var live = ref flight;
        if (body.Parts is not null)
            live = ref body.Figures[0];

        // How far the hull came this tick, for finding what it would otherwise have flown straight through.
        var travel = state.Velocity * Dt;
        // A part ship's contacts are worked out with plain arithmetic; a block ship's as they always were.
        if (rocks is not null && (body.Design.Collision.Oriented
            ? Collide<PartFrame>(ref state, live, ref body, rocks, tick, impulses)
            : Collide<GridFrame>(ref state, live, ref body, rocks, tick, impulses)))
            return true;
        return hulls is not null && Collide(ref state, live, ref body, hulls, travel);
    }

    /// <summary>
    /// Advances cosmetic event ages once at the start of a world tick, before any hull can be struck.
    /// Input replay owns its predicted ticks; physical steps may run zero or several times within a server tick.
    /// </summary>
    public static void AdvanceShieldClock(ref HullState state)
    {
        if (state.ShieldHit.AgeTicks < ShieldHit.MaxAgeTicks)
            state.ShieldHit.AgeTicks++;
        if (state.ShieldChangeTicks < ShieldHit.MaxAgeTicks)
            state.ShieldChangeTicks++;
    }

    /// <summary>Numerical duration ceiling: double elapsed time retains sub-tick precision up to this value.</summary>
    public const float MaxJumpTravelSeconds = 1099511627776f;

    /// <summary>Euclidean world distance over speed; NaN means numerically unsupported.</summary>
    public static float JumpTravelSeconds(Double3 departure, Double3 target, in FlightParams flight)
    {
        var speed = flight.FtlSpeed;
        var delta = target - departure;
        var scale = Math.Max(Math.Abs(delta.X), Math.Max(Math.Abs(delta.Y), Math.Abs(delta.Z)));
        if (!double.IsFinite(scale) || !float.IsFinite(speed) || speed <= 0 ||
            !float.IsFinite(flight.FtlTunnelSeconds) || flight.FtlTunnelSeconds < 0)
            return float.NaN;
        var unit = scale > 0 ? new Double3(delta.X / scale, delta.Y / scale, delta.Z / scale) : Double3.Zero;
        var seconds = scale / speed * unit.Length;
        return double.IsFinite(seconds) && seconds <= MaxJumpTravelSeconds ? (float)seconds : float.NaN;
    }

    /// <summary>
    /// True when a pilot's input takes the controls back and so ends the standing <paramref name="order"/>: any
    /// strafe, vertical, forward or roll input ends a move order. A jump order is never ended by input: once it is
    /// given, boost (pressed, held, tapped or let go) and thrust alike are ignored until the jump is over, and only
    /// an explicit order (halt, which sends <see cref="OrderKind.None"/>) cancels it. The server never reads input to
    /// cancel an order, it applies the orders in the pilot's records; the client calls this once per tick to decide
    /// whether to send a cancel, so prediction and authority cannot disagree about a jump.
    /// </summary>
    public static bool InputEndsOrder(in HullOrder order, in FlightInput input) =>
        order.Kind is not (OrderKind.None or OrderKind.Jump)
        && (input.Strafe != 0 || input.Vertical != 0 || input.Forward != 0 || input.Roll != 0);

    /// <summary>Replaces an order, discarding unfinished jump work when its destination or kind changes.</summary>
    public static void SetOrder(ref HullState state, ref HullOrder current, in HullOrder next)
    {
        if ((current.Kind != next.Kind || !current.Target.Equals(next.Target)) && state.Jump is JumpPhase.Align or JumpPhase.Charge)
        {
            state.Jump = JumpPhase.None;
            state.JumpTimer = 0;
            state.JumpCalculation = 0;
            state.JumpTunnelSeconds = 0;
            state.JumpTunnelElapsed = 0;
        }
        if (state.Jump is JumpPhase.Tunnel or JumpPhase.Arrive) return;
        current = next;
    }

    /// <summary>
    /// Runs a faster-than-light jump. The hull brakes and turns its nose to the destination; the drive then
    /// charges from the hull's power, as fast as the drive can take it and the battery and generator can give
    /// it. Calculation runs concurrently; once both finish the hull is gone for the length of the tunnel,
    /// and then it is at its destination.
    /// Returns true while the hull is in the tunnel, when it neither flies nor collides. A hull without a drive
    /// drops the order.
    /// </summary>
    private static bool Jump(ref HullState state, ref HullOrder order, ref FlightInput input, in FlightParams flight)
    {
        if (state.Jump is JumpPhase.Align or JumpPhase.Charge && (flight.Ftl == FtlKind.None || flight.FtlPower <= 0))
            order.Kind = OrderKind.None;
        if (order.Kind == OrderKind.Jump && state.Jump == JumpPhase.None)
        {
            if (flight.Ftl == FtlKind.None || flight.FtlPower <= 0)
            {
                order.Kind = OrderKind.None;
            }
            else
            {
                var duration = JumpTravelSeconds(state.Position, order.Target, flight);
                if (!float.IsFinite(duration))
                {
                    order = default;
                    return false;
                }
                state.Jump = JumpPhase.Align;
                state.JumpTimer = 0;
                state.JumpCalculation = 0;
                state.JumpTunnelElapsed = 0;
                state.JumpTunnelSeconds = duration;
            }
        }
        else if (order.Kind != OrderKind.Jump && state.Jump is JumpPhase.Align or JumpPhase.Charge)
        {
            // The order was withdrawn before the drive fired; whatever it had taken in is lost.
            state.Jump = JumpPhase.None;
            state.JumpTimer = 0;
            state.JumpCalculation = 0;
            state.JumpTunnelSeconds = 0;
            state.JumpTunnelElapsed = 0;
        }

        switch (state.Jump)
        {
            case JumpPhase.Align:
            case JumpPhase.Charge:
                {
                    // Hold still and keep the nose on the destination for as long as the drive is working.
                    input = new FlightInput { Dampeners = true };
                    var toTarget = order.Target.RelativeTo(state.Position);
                    var distance = toTarget.Length();
                    var aligned = true;
                    if (distance > 1f)
                    {
                        var direction = toTarget / distance;
                        var local = System.Numerics.Vector3.Transform(direction, System.Numerics.Quaternion.Conjugate(state.Orientation));
                        input.Yaw = FlightInput.Quantize(MathF.Atan2(local.X, -local.Z) * 2.5f);
                        input.Pitch = FlightInput.Quantize(MathF.Atan2(local.Y, MathF.Sqrt(local.X * local.X + local.Z * local.Z)) * 2.5f);
                        aligned = -local.Z >= flight.FtlAlignCosine;
                    }

                    if (state.Jump == JumpPhase.Align)
                    {
                        state.JumpTimer += Dt;
                        if (!aligned)
                            return false;
                        state.Jump = JumpPhase.Charge;
                        state.JumpTimer = 0;
                    }

                    // The drive takes what the battery holds, up to its own limit. With the battery flat that is
                    // whatever the generator puts back each tick, so a starved hull charges slowly but still charges.
                    state.JumpCalculation = Math.Min(flight.FtlCalculateSeconds, state.JumpCalculation + Dt);
                    var taken = Math.Min(Math.Min(flight.FtlPower * Dt, state.Energy), Math.Max(0f, flight.FtlEnergy - state.JumpTimer));
                    state.Energy -= taken;
                    state.JumpTimer += taken;
                    if (state.JumpTimer < flight.FtlEnergy || state.JumpCalculation < flight.FtlCalculateSeconds)
                        return false;

                    state.JumpTunnelSeconds = JumpTravelSeconds(state.Position, order.Target, flight);
                    var forward = System.Numerics.Vector3.Normalize(order.Target.RelativeTo(state.Position));
                    if (float.IsFinite(forward.X))
                    {
                        var up = MathF.Abs(forward.Y) > 0.99f ? System.Numerics.Vector3.UnitX : System.Numerics.Vector3.UnitY;
                        state.Orientation = System.Numerics.Quaternion.CreateFromRotationMatrix(
                            System.Numerics.Matrix4x4.CreateWorld(System.Numerics.Vector3.Zero, forward, up));
                    }
                    state.Velocity = System.Numerics.Vector3.Zero;
                    state.AngularVelocity = System.Numerics.Vector3.Zero;
                    state.Jump = JumpPhase.Tunnel;
                    state.JumpTimer = 0;
                    goto case JumpPhase.Tunnel;
                }

            case JumpPhase.Tunnel:
                var delta = order.Target - state.Position;
                var remaining = delta.Length;
                var travel = (double)flight.FtlSpeed * Dt;
                state.Position = remaining <= travel ? order.Target : state.Position + delta * (travel / remaining);
                state.JumpTunnelElapsed = Math.Min(state.JumpTunnelSeconds, state.JumpTunnelElapsed + Dt);
                state.JumpTimer = (float)state.JumpTunnelElapsed;
                if (remaining <= travel)
                {
                    state.Jump = JumpPhase.Arrive;
                    state.JumpTimer = 0;
                    order.Kind = OrderKind.None;
                }

                return true;

            case JumpPhase.Arrive:
                state.JumpTimer += Dt;
                if (state.JumpTimer >= flight.FtlArriveSeconds)
                {
                    state.Jump = JumpPhase.None;
                    state.JumpTunnelSeconds = 0;
                    state.JumpTunnelElapsed = 0;
                }
                return false;

            default:
                return false;
        }
    }

    /// <summary>Steps a hull with nothing to run into.</summary>
    public static void Step(ref HullState state, ref HullOrder order, in FlightInput pilot, in FlightParams flight, long tick = 0)
    {
        var body = default(HullBody);
        Step(ref state, ref order, pilot, flight, ref body, tick: tick);
    }

    /// <summary>
    /// Resolves the hull running into asteroids, block by block against each asteroid's real surface. The impact
    /// pushes hull and asteroid apart by their share of the momentum and turns the hull if it lands off-centre.
    /// Damage grows with the square of the closing speed and lands on the blocks that touched, after the shield.
    /// Returns true if the hull was destroyed. Changes to the asteroids' motion are written to
    /// <paramref name="impulses"/> when given; a predicting client passes none and waits to be told.
    /// </summary>
    private static bool Collide<T>(ref HullState state, in FlightParams flight, ref HullBody body, RockField rocks, double tick, RockImpulses? impulses) where T : struct, IContactFrame
    {
        var galaxy = rocks.Galaxy;
        var reach = new Double3(flight.Radius, flight.Radius, flight.Radius);
        var low = galaxy.SectorOf(state.Position - reach);
        var high = galaxy.SectorOf(state.Position + reach);

        // A hull spans at most two sectors along an axis. Anything else means its position is not a number,
        // and walking that range would never end.
        if (high.X - low.X is < 0 or > 1 || high.Y - low.Y is < 0 or > 1 || high.Z - low.Z is < 0 or > 1)
            return false;

        // Asteroids are generated wholly inside their sector, so only the sectors the hull itself touches matter.
        for (var x = low.X; x <= high.X; x++)
            for (var y = low.Y; y <= high.Y; y++)
                for (var z = low.Z; z <= high.Z; z++)
                {
                    var coord = new SectorCoord(x, y, z);
                    var content = rocks.Sector(coord);
                    if (content.AsteroidCount == 0)
                        continue;

                    var moved = rocks.MovedIn(coord);
                    var local = state.Position.RelativeTo(galaxy.CenterOf(coord));

                    // The asteroids still where the seed put them, found through the sector's index rather than
                    // by looking at every rock of a field of thousands. A contact pushes the hull back out, so
                    // the search reaches a little further than the hull does now.
                    var near = content.Rocks.Near(local, flight.Radius + ContactPad);
                    while (near.Next(out var i))
                    {
                        if (moved is not null && moved.EntryOf(i) > 0)
                            continue;
                        if (Strike<T>(ref state, flight, ref body, rocks, new RockRef(coord, i), content.Asteroids[i], default, default, tick, impulses, ref local))
                            return true;
                    }

                    if (moved is null)
                        continue;

                    // The asteroids that have been pushed are not where the index has them. There are few, and
                    // most are ruled out by how far each could ever have drifted, without working out where it is.
                    for (var entry = moved.First; entry >= 0; entry = moved.Next(entry))
                    {
                        var i = rocks.DeltaAt(entry).Rock.Index;
                        if (i >= content.AsteroidCount)
                            continue;
                        ref readonly var rock = ref content.Asteroids[i];
                        var bound = rock.Radius + flight.Radius + ContactPad + rocks.ReachAt(entry);
                        if ((local - rock.LocalPosition).LengthSquared() >= bound * bound)
                            continue;
                        rocks.DeltaAt(entry).Evaluate(tick, galaxy.DriftDecay, out var rockOffset, out var rockVelocity);
                        if (Strike<T>(ref state, flight, ref body, rocks, new RockRef(coord, i), rock, rockOffset, rockVelocity, tick, impulses, ref local))
                            return true;
                    }
                }

        return false;
    }

    /// <summary>
    /// Resolves the hull against one asteroid. <paramref name="local"/> is the hull's position relative to the
    /// asteroid's sector and moves with the hull when the contact pushes it out. Returns true if the hull was
    /// destroyed.
    /// </summary>
    private static bool Strike<T>(
        ref HullState state,
        in FlightParams flight,
        ref HullBody body,
        RockField rocks,
        RockRef name,
        in Asteroid rock,
        Vector3 rockOffset,
        Vector3 rockVelocity,
        double tick,
        RockImpulses? impulses,
        ref Vector3 local
    ) where T : struct, IContactFrame
    {
        // Broad phase: the hull's sphere against the sphere the asteroid fits in.
        var toHull = local - (rock.LocalPosition + rockOffset);
        var bound = rock.Radius + flight.Radius;
        if (toHull.LengthSquared() >= bound * bound)
            return false;

        // Narrow phase: every remaining block against the asteroid's surface in the block's direction; a scraped
        // rock's surface is the base shape less its cuts.
        var cut = rocks.Edits is { } edits ? edits.CutOf(name) : default;
        var design = body.Design;
        var deepest = 0f;
        var normalSum = Vector3.Zero;
        var armSum = Vector3.Zero;
        var shieldPointSum = Vector3.Zero;
        var touching = Scratch(body).Mine.AsSpan(0, body.Alive.Length);
        touching.Clear();
        var touchCount = 0;
        var owners = 0;
        var rules = design.CollisionRules;
        var visits = rules.CollisionTreeVisits;
        var tests = rules.CollisionBoxTests;
        var cursor = 0;
        var rockInHull = T.Rotate(-toHull, Quaternion.Conjugate(state.Orientation));
        var reach = new Vector3(rock.Radius);
        while (tests > 0 && design.Collision.Next<T>(ref cursor, rockInHull - reach, rockInHull + reach, body.Alive, ref visits, out var b, body.CollisionCounts))
        {
            ref readonly var box = ref design.Collision.Boxes[b];
            var arm = T.Rotate(box.Center, state.Orientation);
            if (typeof(T) != typeof(GridFrame) && Clear(toHull + arm, box.Half, rock.Radius)) continue;
            tests--;
            if (!BoxCollision.Rock<T>(toHull + arm, box.Half, Facing<T>(box, state.Orientation), rock, out var direction, out var depth, out var point, box.Shape, cut))
                continue;
            deepest = Math.Max(deepest, depth);
            // Contact storage limits damage and effects, never which blocks need separation.
            if (touchCount >= rules.CollisionContacts) continue;
            normalSum += direction;
            armSum += arm;
            shieldPointSum += arm + point;
            Scratch(body).OwnContacts[touchCount] = new VisualContact
            {
                Block = box.Owner,
                Box = box.Box,
                Point = T.Rotate(arm + point, Quaternion.Conjugate(state.Orientation)),
                Normal = T.Rotate(-direction, Quaternion.Conjugate(state.Orientation))
            };
            // A part may touch with several of its boxes; what the damage is shared between is the owners.
            if (!BlockSet.Has(touching, box.Owner)) owners++;
            BlockSet.Add(touching, box.Owner);
            touchCount++;
        }

        if (touchCount == 0)
            return false;

        var normal = normalSum.LengthSquared() > 1e-6f ? Vector3.Normalize(normalSum) : Vector3.UnitY;
        var contact = armSum / touchCount;
        state.Position += normal * deepest;
        local += normal * deepest;

        // Averaged normals are for impulse response. On a long hull they need not clear the
        // deepest facet. Spend the remaining narrow-phase budget correcting residual contacts.
        for (var pass = 0; pass < rules.CollisionStrides && tests > 0; pass++)
        {
            var corrected = false;
            if (typeof(T) == typeof(GridFrame))
            {
                // A block ship looks at its blocks one after another, as it always has: a change of order here
                // would change where it comes to rest.
                for (var b = 0; b < design.Collision.Boxes.Length && tests > 0; b++)
                {
                    if (!BlockSet.Has(body.Alive, b)) continue;
                    tests--;
                    ref readonly var box = ref design.Collision.Boxes[b];
                    var arm = T.Rotate(box.Center, state.Orientation);
                    if (!BoxCollision.Rock<T>(local - rock.LocalPosition - rockOffset + arm, box.Half, state.Orientation,
                        rock, out var outward, out var overlap, out _, box.Shape, cut) || overlap < 0.001f) continue;
                    var correction = outward * (overlap + 0.001f);
                    state.Position += correction;
                    local += correction;
                    corrected = true;
                }
            }
            else
            {
                corrected = Free(ref state, ref local, design, body, rock, rockOffset, cut, ref tests);
            }

            if (!corrected) break;
        }

        // Whether the asteroid can take its share is settled before anything is exchanged. Where its motion
        // is decided, it must be possible to write that motion down: there is a place left for it among this
        // tick's impulses, and the field can still take it, the motions already promised in this tick counted.
        // One that cannot move is struck as a body that does not give way, at the velocity it has, so the hull
        // gets the whole of an impact whose other half nobody would otherwise carry. A predicting client has
        // no say in it and assumes the asteroid moves; the server's snapshot corrects it if not.
        var listed = impulses is null || impulses.Count < impulses.Items.Length;
        var movable = listed && (impulses is null || rocks.CanMove(name, impulses.Items.AsSpan(0, impulses.Count)));

        // One impulse along the contact normal; the asteroid takes its share without turning.
        var rockMass = rocks.Mass(rock.Radius);
        var impulse = Bounce<T>(ref state, flight, contact, normal, rockVelocity, movable ? 1f / rockMass : 0f, 0f, out var closing);
        if (impulse <= 0)
            return false;

        if (!movable)
        {
            // Counted only when it was the field that had no room, which is what a full world looks like.
            if (listed)
                impulses!.Refused++;
        }
        else if (impulses is not null)
        {
            impulses.Items[impulses.Count++] = new RockDelta
            {
                Rock = name,
                Offset = rockOffset,
                Velocity = rockVelocity - normal * (impulse / rockMass),
                StartTick = (long)tick,
            };
        }

        body.Contacts = Scratch(body).OwnContacts.AsSpan(0, touchCount);
        var shieldPoint = T.Rotate(shieldPointSum / touchCount, Quaternion.Conjugate(state.Orientation));
        ShieldContact(ref state, flight, body.Design, touching, closing, shieldPoint, movable ? flight.Mass * rockMass / (flight.Mass + rockMass) : flight.Mass);
        var damage = ImpactDamage(closing, flight.Mass, flight);
        return damage > 0 && Damage(ref state, flight, ref body, touching, owners, damage, shieldPoint);
    }

    /// <summary>The most words of solids, sixty-four a word, that a pass of <see cref="Free"/> marks on the stack.</summary>
    private const int NearWords = 512;

    /// <summary>
    /// One pass of a part ship's way out of a rock it is still in after the bounce: every solid near the rock, one
    /// after another in the ship's own order, is moved clear of it, the next looked at where the last left the hull.
    /// True if any was moved, and then another pass follows.
    /// </summary>
    /// <remarks>
    /// The solids near the rock are found by walking the tree about it and marked, so the tests left go to them
    /// wherever they stand in the ship's order: a ship of thousands of solids is freed whichever of them are in the
    /// rock. They are then taken in the ship's order and not the tree's, because where a hull comes to rest in a pit
    /// hangs on that order, and the tree's follows how the solids happen to lie and be turned. A ship of more solids
    /// than the marks hold (<see cref="NearWords"/> words) looks at all of them, as a block ship does.
    /// <para>
    /// Each pass has the rules' looks at the tree (<see cref="FlightRules.CollisionTreeVisits"/>) to itself. Shared
    /// with the search of the bounce and the passes before, as they were, a ship with many solids about the rock
    /// used them up, a later pass marked nothing and the way out stopped with tests to spare. What is left is one
    /// walk's reach: a pass marks the solids its looks get to, two looks a solid and a few for the way down, so
    /// with 8,192 looks some four thousand solids within the box about the rock; the rest are not moved clear.
    /// </para>
    /// </remarks>
    private static bool Free(ref HullState state, ref Vector3 local, HullDesign design, in HullBody body, in Asteroid rock, Vector3 rockOffset, RockEditing.RockCut cut, ref int tests)
    {
        var visits = design.CollisionRules.CollisionTreeVisits;
        var boxes = design.Collision.Boxes;
        var words = BlockSet.WordCount(boxes.Length);
        Span<ulong> near = words <= NearWords ? stackalloc ulong[words] : default;
        if (!near.IsEmpty)
        {
            near.Clear();
            var rockNow = PartFrame.Rotate(rock.LocalPosition + rockOffset - local, Quaternion.Conjugate(state.Orientation));
            var reach = new Vector3(rock.Radius);
            var walk = 0;
            while (design.Collision.Next<PartFrame>(ref walk, rockNow - reach, rockNow + reach, body.Alive, ref visits, out var found, body.CollisionCounts))
                BlockSet.Add(near, found);
        }

        var corrected = false;
        for (var word = 0; word < words && tests > 0; word++)
        {
            var marks = near.IsEmpty ? ulong.MaxValue : near[word];
            while (marks != 0 && tests > 0)
            {
                var b = word * 64 + BitOperations.TrailingZeroCount(marks);
                marks &= marks - 1;
                if (b >= boxes.Length) break;
                if (near.IsEmpty && !BlockSet.Has(body.Alive, design.Collision.Owner(b))) continue;
                ref readonly var box = ref boxes[b];
                var at = local - rock.LocalPosition - rockOffset + PartFrame.Rotate(box.Center, state.Orientation);
                if (Clear(at, box.Half, rock.Radius)) continue;
                tests--;
                if (!BoxCollision.Rock<PartFrame>(at, box.Half, box.In(state.Orientation), rock, out var outward, out var overlap, out _, box.Shape, cut) || overlap < 0.001f) continue;
                var correction = outward * (overlap + 0.001f);
                state.Position += correction;
                local += correction;
                corrected = true;
            }
        }

        return corrected;
    }

    /// <summary>
    /// Whether a solid lies wholly outside the sphere a rock fits in, so no point of it can touch the rock: its
    /// middle further from the rock's than the radius and the solid's own reach, taken generously. Costs no test.
    /// </summary>
    private static bool Clear(Vector3 centre, Vector3 half, float radius)
    {
        var bound = radius + (half.X + half.Y + half.Z) + 1e-3f;
        return BoxCollision.Dot(centre, centre) >= bound * bound;
    }

    /// <summary>
    /// Resolves the hull running into other hulls, oriented box against oriented box. The rules are those of an asteroid impact: one impulse shared by mass and inertia,
    /// the hull pushed back out, and damage on the blocks that touched. The other hull's share of the impulse and
    /// its damage are written to <paramref name="field"/> when it collects them; a predicting client's does not,
    /// and waits to be told. Returns true if the hull was destroyed.
    /// </summary>
    private static bool Collide(ref HullState state, in FlightParams flight, ref HullBody body, HullField field, Vector3 travel)
    {
        var store = field.Hulls;
        var oriented = body.Design.Collision.Oriented;
        for (var candidate = 0; candidate < field.CandidateCount; candidate++)
        {
            var j = field.Candidate(candidate);
            if (j < 0 || j == field.Self || !store.IsAliveAt(j))
                continue;

            // With nowhere left to write the other hull's share, the rest wait for the next step rather than
            // take an impulse nobody answers.
            if (field.IsFull)
                break;

            // A contact with a part ship in it is worked out with plain arithmetic; two block ships' as it always was.
            if (oriented || field.Designs[store.Info(j).Design].Collision.Oriented
                ? Meet<PartFrame>(ref state, flight, ref body, field, j, ref travel)
                : Meet<GridFrame>(ref state, flight, ref body, field, j, ref travel))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Resolves the hull against one other hull of the field, <paramref name="j"/>. <paramref name="travel"/> is
    /// what is left of the hull's flight this tick and is cut short where it strikes. Returns true if the hull was
    /// destroyed.
    /// </summary>
    private static bool Meet<T>(ref HullState state, in FlightParams flight, ref HullBody body, HullField field, int j, ref Vector3 travel) where T : struct, IContactFrame
    {
        var store = field.Hulls;
        var design = body.Design;
        var scratch = Scratch(body);
        var touchMine = scratch.Mine.AsSpan(0, body.Alive.Length);

        // A hull in the tunnel is not here, whatever its position says.
        ref var other = ref store.State(j);
        if (other.Jump == JumpPhase.Tunnel)
            return false;

        // Hulls step one after another, and two of them must be compared at the same moment whichever goes
        // first. This hull is at the end of its tick. One that has stepped this round is at the end of its
        // own, and how far it came is on record. One that has not is met where its tick will end, as near
        // as its velocity tells.
        var stepped = field.HasStepped(j);
        var otherTravel = stepped ? store.Info(j).Flown : other.Velocity * Dt;
        var apart = state.Position.RelativeTo(other.Position);
        if (!stepped)
            apart -= otherTravel;

        // Both flew during the tick, so the path to search is the one between them: two hulls that keep
        // station have none, however fast they go. In a further step of the same round the other has
        // had its tick and stands where it ended.
        var path = field.IsFirstStep ? travel - otherTravel : travel;
        var pathLength = path.Length();

        // Broad phase: the two spheres, with room for the distance flown this tick. Written so that a
        // position that is not a number fails it.
        ref var otherFlight = ref store.Flight(j);
        var bound = flight.Radius + otherFlight.Radius + pathLength;
        if (!(apart.LengthSquared() < bound * bound))
            return false;

        ref var otherInfo = ref store.Info(j);
        var otherDesign = field.Designs[otherInfo.Design];
        ReadOnlySpan<ulong> theirs = store.Blocks(j);
        var theirCounts = store.BlockStates.CollisionCounts(otherInfo.BlockState);
        var touchTheirs = scratch.Theirs.AsSpan(0, theirs.Length);
        ReadOnlySpan<ulong> mine = body.Alive;

        // The narrow phase runs in the other hull's frame, where its blocks are where its design puts them.
        var toOtherFrame = Quaternion.Conjugate(other.Orientation);
        var relativeRotation = T.Unit(toOtherFrame, state.Orientation);

        // A fast hull covers more than a block in a tick. Walk the path in strides too short to step over
        // a block, and stop at the first place it strikes.
        float stride;
        if (typeof(T) == typeof(GridFrame))
        {
            stride = (design.BlockSize * 0.5f + otherDesign.BlockSize * 0.5f) * 0.5f;
        }
        else
        {
            // Between solids a stride is a quarter of the two thinnest sides that can meet. The thinnest each
            // hull has anywhere is the shortest it can come to; where that asks for more than one stride, the
            // solids the flight brings together are looked up and only they count, so an aerial at the far end
            // of a ship does not shorten every stride of it.
            stride = (design.Collision.MinimumSide + otherDesign.Collision.MinimumSide) * 0.25f;
            if (pathLength > stride)
            {
                var sides = Meeting(design, relativeRotation, mine, body.CollisionCounts, T.Rotate(apart - path * 0.5f, toOtherFrame), T.Rotate(path, toOtherFrame),
                    otherDesign, theirs, theirCounts);
                if (float.IsPositiveInfinity(sides))
                    return false;
                stride = sides * 0.25f;
            }
        }

        // Two block ships count their strides as they always have, to the bit: a block is never thin enough for
        // the count to outgrow a whole number.
        var strides = typeof(T) != typeof(GridFrame) ? Strides(pathLength, stride, design.CollisionRules.CollisionStrides)
            : pathLength > stride ? Math.Min(design.CollisionRules.CollisionStrides, (int)MathF.Ceiling(pathLength / stride)) : 1;
        var pushed = Vector3.Zero;
        for (var k = 1; k <= strides; k++)
        {
            var remaining = 1f - (float)k / strides;
            var back = path * remaining;
            var centre = apart - back + pushed;
            var centreInFrame = T.Rotate(centre, toOtherFrame);
            if (!Touch<T>(design, relativeRotation, mine, body.CollisionCounts, centreInFrame, otherDesign, theirs, theirCounts, touchMine, touchTheirs, scratch, out var touch))
                continue;

            // Where the blocks' own directions mostly cancel the hulls are inside each other, and the way
            // out is along the line between their centres.
            var normal =
                touch.NormalSum.LengthSquared() > 0.01f * touch.Weight * touch.Weight ? Vector3.Normalize(T.Rotate(touch.NormalSum, other.Orientation))
                : centre.LengthSquared() > 1e-6f ? Vector3.Normalize(centre)
                : Vector3.UnitY;
            var clearance = 0f;
            var localNormal = T.Rotate(normal, toOtherFrame);
            var ownNormal = T.Rotate(localNormal, Quaternion.Conjugate(relativeRotation));
            for (var pair = 0; pair < touch.Pairs; pair++)
            {
                ref readonly var a = ref design.Collision.Boxes[scratch.PairA[pair]];
                ref readonly var b = ref otherDesign.Collision.Boxes[scratch.PairB[pair]];
                var between = centreInFrame + T.Rotate(a.Center, relativeRotation) - b.Center;
                var reachAlong = Support<T>(b, localNormal) + Support<T>(a, -ownNormal);
                clearance = Math.Max(clearance, reachAlong - Vector3.Dot(between, localNormal));
            }
            pushed += normal * clearance;
            centre += normal * clearance;

            // The point of contact as each hull sees it, and how freely the other gives way there.
            var otherArm = T.Rotate(touch.PointSum / touch.Weight, other.Orientation);
            var otherSpin = T.Rotate(other.AngularVelocity, other.Orientation);
            var otherComArm = otherArm - HullRotation.Rotate(otherFlight.CenterOfMass, other.Orientation);
            var otherLever = Lever<T>(other.Orientation, otherComArm, normal);
            var otherInverseMass = 1f / otherFlight.Mass + Vector3.Dot(otherLever / otherFlight.Inertia, otherLever);

            // Hulls that only lean on each other do not bounce: at rest they would never settle.
            var impulse = Bounce<T>(
                ref state,
                flight,
                otherArm - centre,
                normal,
                other.Velocity + Vector3.Cross(otherSpin, otherComArm),
                otherInverseMass,
                flight.CollisionSafeSpeed,
                out var closing
            );
            if (impulse <= 0)
                continue;

            // It struck here: the rest of this tick's flight is lost.
            var lost = travel * remaining;
            pushed -= lost;
            travel -= lost;

            // The mass that had to be stopped is the pair's reduced mass: all of a light hull that hits a
            // far heavier one, half of each when they match. Both take the same damage from it, so a drone
            // cannot wreck a freighter by flying into it. A hull just out of a jump does no harm and takes
            // none: nobody could have avoided where it came out.
            var harmless = state.Jump == JumpPhase.Arrive || other.Jump == JumpPhase.Arrive;
            var involved = flight.Mass * otherFlight.Mass / (flight.Mass + otherFlight.Mass);

            // The other hull is put where it was when they met. One that has flown its tick loses the
            // rest of it too, unless this is a further step and it stood still throughout. One that has
            // yet to fly will fly all of its tick at the velocity the impact leaves it with: up to the
            // impact it had the one it came with, and that difference is made up now, so it leaves from
            // where it was struck and not from a tick's flight short of there.
            var shift =
                !stepped ? normal * (impulse / otherFlight.Mass * Dt * (field.IsFirstStep ? 1f - remaining : 1f))
                : field.IsFirstStep ? -otherTravel * remaining
                : Vector3.Zero;
            field.Add(
                new HullImpulse
                {
                    Hull = j,
                    Shift = shift,
                    Velocity = -normal * (impulse / otherFlight.Mass),
                    AngularVelocity = -otherLever * impulse / otherFlight.Inertia,
                    ContactSpeed = closing,
                    ContactMass = involved,
                    ShieldPoint = touch.ShieldTheirsSum / touch.Weight,
                    Damage = harmless ? 0f : ImpactDamage(closing, involved, otherFlight),
                },
                touchTheirs
            );

            body.Contacts = Scratch(body).OwnContacts.AsSpan(0, Scratch(body).ContactCount);
            var shieldPoint = touch.ShieldMineSum / touch.Weight;
            ShieldContact(ref state, flight, body.Design, touchMine, closing, shieldPoint, involved);
            var damage = harmless ? 0f : ImpactDamage(closing, involved, flight);
            if (damage > 0 && Damage(ref state, flight, ref body, touchMine, BlockSet.Count(touchMine), damage, shieldPoint))
            {
                state.Position += pushed;
                return true;
            }

            break;
        }

        state.Position += pushed;
        return false;
    }

    /// <summary>
    /// How many strides a path is walked in, <paramref name="most"/> at most and one for a path no longer than a
    /// stride. The path is held against the most strides' length before the count is made a whole number: over a
    /// solid thin enough the count is more than a whole number holds, and what the conversion makes of that must
    /// never be none, or two hulls would pass through each other unsearched.
    /// </summary>
    internal static int Strides(float pathLength, float stride, int most) =>
        !(pathLength > stride) ? 1
        : pathLength >= most * stride ? most
        : Math.Min(most, (int)MathF.Ceiling(pathLength / stride));

    /// <summary>
    /// The working memory a body brings for its contacts. A hull that can run into something must bring some
    /// that holds its design; a hull stepped through a field always does.
    /// </summary>
    private static ContactScratch Scratch(in HullBody body)
    {
        var scratch = body.Scratch;
        if (scratch is null || scratch.Blocks < body.Design.BlockCount)
            throw new InvalidOperationException("A hull that can run into something needs working memory for its design; see HullBody.Scratch.");
        return scratch;
    }

    /// <summary>What the blocks of two hulls have to say about a contact between them, in the other hull's frame.</summary>
    private struct BlockTouch
    {
        /// <summary>The sum of the directions from the other hull's blocks to this hull's, one per touching pair.</summary>
        public Vector3 NormalSum;

        /// <summary>The penetration-weighted sum of the pairs' contact points.</summary>
        public Vector3 PointSum;
        /// <summary>Penetration-weighted visual surface points in each hull's own frame.</summary>
        public Vector3 ShieldMineSum, ShieldTheirsSum;
        public int Pairs;
        public float Weight;
    }

    /// <summary>
    /// Finds overlapping box pairs. The relative rotation and <paramref name="centre"/> place this hull
    /// in the other hull's frame. The
    /// blocks of this hull and of the other that touch are written to <paramref name="touchMine"/> and
    /// <paramref name="touchTheirs"/>, each a <see cref="BlockSet"/> of its hull's design.
    /// </summary>
    private static bool Touch<T>(
        HullDesign design, Quaternion rotation, ReadOnlySpan<ulong> mine, ReadOnlySpan<int> mineCounts, Vector3 centre,
        HullDesign other, ReadOnlySpan<ulong> theirs, ReadOnlySpan<int> theirCounts, Span<ulong> touchMine, Span<ulong> touchTheirs, ContactScratch scratch,
        out BlockTouch touch) where T : struct, IContactFrame
    {
        if (typeof(T) != typeof(GridFrame))
            return TouchSolids(design, rotation, mine, mineCounts, centre, other, theirs, theirCounts, touchMine, touchTheirs, scratch, out touch);

        // Two block ships: every block of this hull near the other, against the other's blocks near it. A block is
        // its own solid, and its place, size and shape are read from the design's own lists as they always were:
        // they are smaller than the solids and a broad contact reads many of them.
        touch = default;
        touchMine.Clear(); touchTheirs.Clear();
        scratch.ContactCount = 0;
        var rules = design.CollisionRules;
        var visits = rules.CollisionTreeVisits;
        var tests = rules.CollisionBoxTests;
        var cursor = 0;
        var inverse = Quaternion.Conjugate(rotation);
        var query = T.Rotate(-centre, inverse);
        var reach = new Vector3(other.Flight.Radius);
        while (tests > 0 && touch.Pairs < rules.CollisionContacts && design.Collision.Next<T>(ref cursor, query - reach, query + reach, mine, ref visits, out var a, mineCounts))
        {
            var block = centre + T.Rotate(design.BlockOffsets[a], rotation);
            var bounds = T.Bounds(design.BlockHalfExtents[a], rotation);
            var otherCursor = 0;
            while (tests > 0 && touch.Pairs < rules.CollisionContacts && other.Collision.Next<T>(ref otherCursor, block - bounds, block + bounds, theirs, ref visits, out var b, theirCounts))
            {
                var cost = design.Boxes[a].Shape == BlockShape.Box && other.Boxes[b].Shape == BlockShape.Box ? 1 : 4;
                if (tests < cost) break;
                tests -= cost;
                var between = block - other.BlockOffsets[b];
                if (!BoxCollision.Contact<T>(between, design.BlockHalfExtents[a], rotation, other.BlockHalfExtents[b], design.Boxes[a].Shape, other.Boxes[b].Shape, out var normal, out var depth)) continue;
                // Weight the manifold by penetration so grazing edges do not dominate a broad face contact.
                touch.NormalSum += normal * depth;
                touch.Weight += depth;
                touch.PointSum += (block + other.BlockOffsets[b]) * (0.5f * depth);
                // The visual event uses each box's surface; the impulse keeps its existing manifold point.
                var middle = (block + other.BlockOffsets[b]) * 0.5f;
                var minePoint = T.Rotate(middle - centre, inverse) - design.BlockOffsets[a];
                var ownNormal = T.Rotate(-normal, inverse);
                var ownSurface = design.BlockOffsets[a] + BoxSurface(minePoint, design.BlockHalfExtents[a], ownNormal, design.Boxes[a].Shape);
                var otherSurface = other.BlockOffsets[b] + BoxSurface(middle - other.BlockOffsets[b], other.BlockHalfExtents[b], normal, other.Boxes[b].Shape);
                touch.ShieldMineSum += ownSurface * depth;
                touch.ShieldTheirsSum += otherSurface * depth;
                scratch.OwnContacts[touch.Pairs] = new VisualContact
                {
                    Block = a,
                    Point = ownSurface,
                    Normal = ownNormal
                };
                scratch.OtherContacts[touch.Pairs] = new VisualContact
                {
                    Block = b,
                    Point = otherSurface,
                    Normal = normal
                };
                scratch.ContactCount = touch.Pairs + 1;
                scratch.PairA[touch.Pairs] = a; scratch.PairB[touch.Pairs] = b;
                BlockSet.Add(touchMine, a); BlockSet.Add(touchTheirs, b); touch.Pairs++;
            }
        }
        return touch.Pairs > 0;
    }

    /// <summary>
    /// The pairs of a contact with a part ship in it. The two hulls' trees are walked together, so a hull's solids
    /// far from the other cost nothing, and a pair is tested in the second solid's own axes from axes kept with the
    /// trees: no turn is composed and no root taken before a pair's bounds have met. The point of a pair is where
    /// the two solids overlap (<see cref="BoxCollision.Overlap"/>), not the middle between their centres, which for
    /// a long box struck at its tip lies metres from the blow.
    /// </summary>
    private static bool TouchSolids(
        HullDesign design, Quaternion rotation, ReadOnlySpan<ulong> mine, ReadOnlySpan<int> mineCounts, Vector3 centre,
        HullDesign other, ReadOnlySpan<ulong> theirs, ReadOnlySpan<int> theirCounts, Span<ulong> touchMine, Span<ulong> touchTheirs, ContactScratch scratch,
        out BlockTouch touch)
    {
        touch = default;
        touchMine.Clear(); touchTheirs.Clear();
        scratch.ContactCount = 0;
        var rules = design.CollisionRules;
        var visits = rules.CollisionTreeVisits;
        var tests = rules.CollisionBoxTests;
        var frame = new BoxCollision.PairFrame(rotation, centre, default, design.Collision, other.Collision);
        var walk = new BoxCollision.PairWalk(stackalloc int[BoxCollision.PairWalk.Room(design.Collision, other.Collision)]);
        while (tests > 0 && touch.Pairs < rules.CollisionContacts
            && walk.Next(design.Collision, other.Collision, frame, mine, mineCounts, theirs, theirCounts, ref visits, out var a, out var b))
        {
            ref readonly var first = ref design.Collision.Boxes[a];
            ref readonly var second = ref other.Collision.Boxes[b];
            var boxes = first.Shape == BlockShape.Box && second.Shape == BlockShape.Box;
            var cost = boxes ? 1 : 4;
            if (tests < cost) break;
            tests -= cost;

            // The first solid's axes and middle in the other hull's frame, then in the second solid's own axes.
            SolidAxes(design.Collision, a, other.Collision, b, frame, centre, out var between, out var x, out var y, out var z, out var turned, out var bx, out var by, out var bz);

            Vector3 normal;
            float depth;
            if (boxes)
            {
                if (!BoxCollision.Contact(between, first.Half, x, y, z, second.Half, out normal, out depth)) continue;
            }
            else
            {
                // A block's wedge, which only a block ship has: the test that knows slants takes a turn.
                var facing = first.In(rotation);
                var relative = turned ? HullCollider.Compose(Quaternion.Conjugate(second.Orientation), facing) : facing;
                if (!BoxCollision.Contact<PartFrame>(between, first.Half, relative, second.Half, first.Shape, second.Shape, out normal, out depth)) continue;
            }

            // The point and the way out are in the second solid's own axes, where the first's axes are at hand: each
            // solid's surface point is found there, in its own axes, before anything is turned out into a hull's.
            var point = BoxCollision.Overlap(between, first.Half, x, y, z, second.Half, first.Shape, second.Shape);
            var mineSurface = BoxSurface(Into(point - between, x, y, z), first.Half, -Into(normal, x, y, z), first.Shape);
            var otherSurface = BoxSurface(point, second.Half, normal, second.Shape);
            if (turned)
            {
                normal = bx * normal.X + by * normal.Y + bz * normal.Z;
                point = bx * point.X + by * point.Y + bz * point.Z;
                otherSurface = bx * otherSurface.X + by * otherSurface.Y + bz * otherSurface.Z;
            }

            otherSurface += second.Center;
            var ownSurface = first.Center + (design.Collision.Turned(a, out var ax, out var ay, out var az) ? ax * mineSurface.X + ay * mineSurface.Y + az * mineSurface.Z : mineSurface);

            // Weight the manifold by penetration so grazing edges do not dominate a broad face contact.
            point += second.Center;
            touch.NormalSum += normal * depth;
            touch.Weight += depth;
            touch.PointSum += point * depth;
            var ownNormal = frame.Back(-normal);
            touch.ShieldMineSum += ownSurface * depth;
            touch.ShieldTheirsSum += otherSurface * depth;
            scratch.OwnContacts[touch.Pairs] = new VisualContact
            {
                Block = first.Owner,
                Box = first.Box,
                Point = ownSurface,
                Normal = ownNormal
            };
            scratch.OtherContacts[touch.Pairs] = new VisualContact
            {
                Block = second.Owner,
                Box = second.Box,
                Point = otherSurface,
                Normal = normal
            };
            scratch.ContactCount = touch.Pairs + 1;
            scratch.PairA[touch.Pairs] = a; scratch.PairB[touch.Pairs] = b;
            BlockSet.Add(touchMine, first.Owner); BlockSet.Add(touchTheirs, second.Owner); touch.Pairs++;
        }

        return touch.Pairs > 0;
    }

    /// <summary>
    /// The two thinnest sides, added, of any pair of solids that the flight of one hull past the other brings
    /// together: what the strides of that flight are sized by. The trees are walked together with every box drawn
    /// out along the way flown, so a pair counts when its bounds meet anywhere on it. Infinite when no pair does,
    /// and then nothing of the two hulls can touch this tick; the thinnest of each hull when the walk ran out of
    /// visits, which is never too long a stride.
    /// </summary>
    private static float Meeting(
        HullDesign design, Quaternion rotation, ReadOnlySpan<ulong> mine, ReadOnlySpan<int> mineCounts, Vector3 middle, Vector3 way,
        HullDesign other, ReadOnlySpan<ulong> theirs, ReadOnlySpan<int> theirCounts)
    {
        var least = design.Collision.MinimumSide + other.Collision.MinimumSide;
        var sides = float.PositiveInfinity;
        var visits = design.CollisionRules.CollisionTreeVisits;
        var frame = new BoxCollision.PairFrame(rotation, middle, way, design.Collision, other.Collision);
        var walk = new BoxCollision.PairWalk(stackalloc int[BoxCollision.PairWalk.Room(design.Collision, other.Collision)]);
        var half = way * 0.5f;
        while (walk.Next(design.Collision, other.Collision, frame, mine, mineCounts, theirs, theirCounts, ref visits, out var a, out var b))
        {
            // A pair that cannot shorten the stride is not looked at further.
            var pair = design.Collision.Side(a) + other.Collision.Side(b);
            if (pair >= sides) continue;

            // The tree's boxes lie along the design's axes and are looser the more a solid is turned; the solids
            // themselves decide, so the stride is the same however a ship's parts were turned when it was built.
            SolidAxes(design.Collision, a, other.Collision, b, frame, middle, out var between, out var x, out var y, out var z, out var turned, out var bx, out var by, out var bz);
            var sweep = turned ? Into(half, bx, by, bz) : half;
            if (!BoxCollision.Meets(between, design.Collision.Boxes[a].Half, x, y, z, other.Collision.Boxes[b].Half, sweep)) continue;
            sides = pair;
            if (sides <= least) return least;
        }

        return walk.Done ? sides : least;
    }

    /// <summary>
    /// A solid of one hull as a solid of another sees it: its axes and its middle in the second solid's own axes,
    /// from the axes kept with the trees. <paramref name="turned"/> says the second solid is turned on its hull, and
    /// then its axes there come back too, for taking a result out again.
    /// </summary>
    private static void SolidAxes(BoxCollision first, int a, BoxCollision second, int b, in BoxCollision.PairFrame frame, Vector3 centre,
        out Vector3 between, out Vector3 x, out Vector3 y, out Vector3 z, out bool turned, out Vector3 bx, out Vector3 by, out Vector3 bz)
    {
        if (first.Turned(a, out var ax, out var ay, out var az))
            (x, y, z) = (frame.Turn(ax), frame.Turn(ay), frame.Turn(az));
        else
            (x, y, z) = (frame.X, frame.Y, frame.Z);
        between = centre + frame.Turn(first.Boxes[a].Center) - second.Boxes[b].Center;
        turned = second.Turned(b, out bx, out by, out bz);
        if (!turned) return;
        between = Into(between, bx, by, bz);
        (x, y, z) = (Into(x, bx, by, bz), Into(y, bx, by, bz), Into(z, bx, by, bz));
    }

    /// <summary>A vector in the frame whose axes are <paramref name="x"/>, <paramref name="y"/> and <paramref name="z"/>.</summary>
    private static Vector3 Into(Vector3 v, Vector3 x, Vector3 y, Vector3 z) => new(BoxCollision.Dot(v, x), BoxCollision.Dot(v, y), BoxCollision.Dot(v, z));

    /// <summary>
    /// A solid's own axes in the space <paramref name="frame"/> turns its hull's design into. A block is never
    /// turned, so between block ships this is the hull's frame itself, untouched.
    /// </summary>
    private static Quaternion Facing<T>(in HullCollider box, Quaternion frame) where T : struct, IContactFrame =>
        typeof(T) == typeof(GridFrame) ? frame : box.In(frame);

    /// <summary>
    /// How far a solid reaches from its middle along a direction of its design's space. A block is never turned,
    /// so between block ships the direction is its own.
    /// </summary>
    private static float Support<T>(in HullCollider box, Vector3 direction) where T : struct, IContactFrame =>
        typeof(T) == typeof(GridFrame) ? BlockShapes.Support(box.Shape, box.Half, direction) : box.Support(direction);

    // A bounded visual contact estimate on the box, without changing the physical contact manifold.
    private static Vector3 BoxSurface(Vector3 point, Vector3 half, Vector3 outward, BlockShape shape)
    {
        point = BlockShapes.Closest(shape, half, point);
        var distance = float.PositiveInfinity;
        for (var axis = 0; axis < 3; axis++)
            if (MathF.Abs(outward[axis]) > 1e-6f)
                distance = Math.Min(distance, (half[axis] - MathF.Sign(outward[axis]) * point[axis]) / MathF.Abs(outward[axis]));
        if (shape != BlockShape.Box)
        {
            var n = BlockShapes.Slant(shape, half);
            var rate = Vector3.Dot(n, outward);
            if (rate > 1e-6f) distance = Math.Min(distance, Math.Max(0, -Vector3.Dot(n, point) / rate));
        }
        return point + outward * (float.IsFinite(distance) ? distance : 0f);
    }

    /// <summary>
    /// One impulse along the contact normal between the hull and what it touched, shared by inverse mass with the
    /// hull free to turn. <paramref name="contact"/> is the point of contact from the hull's centre,
    /// <paramref name="otherVelocity"/> the other body's velocity there and <paramref name="otherInverseMass"/>
    /// how freely it gives way. A contact slower than <paramref name="restSpeed"/> does not bounce. Returns the
    /// impulse in tonne metres per second, or zero when the two are not closing.
    /// </summary>
    private static float Bounce<T>(
        ref HullState state,
        in FlightParams flight,
        Vector3 contact,
        Vector3 normal,
        Vector3 otherVelocity,
        float otherInverseMass,
        float restSpeed,
        out float closing
    ) where T : struct, IContactFrame
    {
        contact -= HullRotation.Rotate(flight.CenterOfMass, state.Orientation);
        // Closing speed at the point of contact, including the hull's spin.
        var spin = T.Rotate(state.AngularVelocity, state.Orientation);
        closing = -Vector3.Dot(state.Velocity + Vector3.Cross(spin, contact) - otherVelocity, normal);
        if (closing <= 0)
            return 0f;

        var lever = Lever<T>(state.Orientation, contact, normal);
        var turning = Vector3.Dot(lever / flight.Inertia, lever);
        var bounce = closing > restSpeed ? flight.CollisionBounce : 0f;
        var impulse = closing * (1f + bounce) / (1f / flight.Mass + otherInverseMass + turning);
        state.Velocity += normal * (impulse / flight.Mass);
        state.AngularVelocity += lever * impulse / flight.Inertia;
        return impulse;
    }

    /// <summary>
    /// The turning effect on a hull, about its own axes, of a unit push along <paramref name="normal"/> at
    /// <paramref name="arm"/> from its centre.
    /// </summary>
    private static Vector3 Lever<T>(Quaternion orientation, Vector3 arm, Vector3 normal) where T : struct, IContactFrame
    {
        var toHullFrame = Quaternion.Conjugate(orientation);
        return Vector3.Cross(T.Rotate(arm, toHullFrame), T.Rotate(normal, toHullFrame));
    }

    /// <summary>
    /// The damage of an impact: none up to the safe speed, then growing with the square of the speed over it,
    /// for each tonne that had to be stopped.
    /// </summary>
    private static float ImpactDamage(float closing, float mass, in FlightParams flight)
    {
        var excess = closing - flight.CollisionSafeSpeed;
        return excess > 0 ? excess * excess * mass * flight.CollisionDamagePerTonneSpeedSquared : 0f;
    }

    /// <summary>
    /// Applies impact damage: the shield takes what it can, the rest is split between the blocks that touched.
    /// What the shield pays for each point it takes is the world's choice, and so is whether it stands in the
    /// way of a collision at all. A shield that pays out everything it had breaks and goes offline; an offline
    /// shield takes nothing, whatever charge it is building back. Every hit, absorbed or not, restarts the
    /// recharge delay. A block at zero is gone, and its loss is counted in the body's block state. Only the blocks
    /// that touched are looked at: the hull's total comes from the running total its block state keeps.
    /// <paramref name="touching"/> is the <see cref="BlockSet"/> of the blocks that touched. Returns true if the
    /// hull is destroyed: no live blocks remain.
    /// </summary>
    internal static bool Damage(ref HullState state, in FlightParams flight, ref HullBody body, scoped ReadOnlySpan<ulong> touching, int touchCount, float amount, Vector3? shieldPoint = null)
    {
        if (state.Jump == JumpPhase.Tunnel) return false;
        body.Damaged = true;
        state.ShieldCooldown = flight.ShieldDelay;
        var remaining = amount;
        var cost = flight.CollisionShieldCost;
        if (cost > 0 && flight.ShieldCapacity > 0 && !state.ShieldOffline)
        {
            // What the shield can still take at that price. A shield that cannot take it all goes to exactly
            // zero, not to whatever the division left over.
            var holds = state.Shield / cost;
            float absorbed;
            if (holds > amount)
            {
                absorbed = amount * cost;
                state.Shield -= absorbed;
                remaining = 0;
            }
            else
            {
                absorbed = state.Shield;
                state.Shield = 0;
                state.ShieldOffline = true;
                state.ShieldChangeTicks = 0;
                remaining = amount - holds;
            }

            if (absorbed > 0)
                RecordShieldHit(ref state, flight, body.Design, touching, absorbed, shieldPoint);
        }

        if (remaining <= 0)
            return false;

        if (body.States is not { } states)
        {
            // Predicting: the server decides which blocks are lost; show the hull total falling meanwhile.
            state.Hull = Math.Max(0f, state.Hull - remaining);
            return false;
        }

        var share = remaining / touchCount;
        var blocks = body.Design.BlockCount;
        foreach (var b in BlockSet.Each(touching))
        {
            // A set handed in from outside may name blocks the design does not have; they touched nothing.
            if (b >= blocks)
                break;
            states.Hit(body.State, b, share);
        }

        if (!body.Visual.IsEmpty)
        {
            ref var visual = ref body.Visual[0];
            visual.Prune(states.Alive(body.State));
            foreach (var contact in body.Contacts)
                if ((uint)contact.Block < blocks)
                    visual.Hit(body.Design, contact.Block, share, contact.Point, contact.Normal, body.ContactTick, BlockSet.Has(states.Alive(body.State), contact.Block));
        }
        state.Hull = (float)states.HitTotal(body.State);

        // Whether anything is left is counted, not read off the total: the total is kept by subtraction, and
        // beside one enormous block the others can round out of it while they are still there.
        return states.Revision(body.State) == (uint)states.Blocks(body.State);
    }

    /// <summary>Reports a light contact without changing charge, damage or the recharge delay.</summary>
    internal static void ShieldContact(ref HullState state, in FlightParams flight, HullDesign design, ReadOnlySpan<ulong> touching, float closing, Vector3? shieldPoint = null, float contactMass = 0f)
    {
        if (state.Jump == JumpPhase.Tunnel) return;
        if (closing < flight.ShieldContactSpeed || closing <= 0 || flight.CollisionShieldCost <= 0 || flight.ShieldCapacity <= 0 || state.ShieldOffline || state.Shield <= 0)
            return;
        RecordShieldHit(ref state, flight, design, touching, 0f, shieldPoint, 0.5f * (contactMass > 0 ? contactMass : flight.Mass) * closing * closing);
    }

    /// <summary>
    /// Records a contact or absorbed impact at its surface point, or the middle of touched blocks for callers
    /// without one. Impacts in the same tick are one event: the strongest individual impact supplies both strength and position.
    /// </summary>
    private static void RecordShieldHit(ref HullState state, in FlightParams flight, HullDesign? design, ReadOnlySpan<ulong> touching, float absorbed, Vector3? surfacePoint, float energy = 0f)
    {
        var point = Vector3.Zero;
        var count = 0;
        if (surfacePoint is null && design is not null)
        {
            var offsets = design.BlockOffsets;
            foreach (var b in BlockSet.Each(touching))
            {
                // A set handed in from outside may name blocks the design does not have; they touched nothing.
                if (b >= offsets.Length)
                    break;
                point += offsets[b];
                count++;
            }
        }

        if (count > 0)
            point /= count;
        point = surfacePoint ?? point;
        var scale = flight.Radius > 0 ? 127f / flight.Radius : 0f;
        point = Vector3.Clamp(point * scale, new Vector3(-127f), new Vector3(127f));

        // Damage and kinetic energy describe the same impact; use the larger, never their sum.
        var strength = ShieldImpact.Strength(energy, absorbed, flight.ShieldCapacity, flight.ShieldImpactEnergyFraction);
        ref var hit = ref state.ShieldHit;
        var sameTick = hit.Strength > 0 && hit.AgeTicks == 0;
        if (sameTick && strength <= hit.Strength)
            return;

        if (!sameTick)
            hit.Serial++;
        hit.Strength = (byte)strength;
        hit.X = (sbyte)MathF.Round(point.X);
        hit.Y = (sbyte)MathF.Round(point.Y);
        hit.Z = (sbyte)MathF.Round(point.Z);
        hit.AgeTicks = 0;
    }
}
