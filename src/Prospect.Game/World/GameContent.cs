using System.Numerics;
using Prospect.Engine.IO;
using Prospect.Engine.Time;

namespace Prospect.Game.World;

/// <summary>The data both the server and the client need to run the simulation, loaded from <c>content/</c>.</summary>
public sealed class GameContent
{
    private GameContent(
        Galaxy galaxy,
        ShipRules shipRules,
        WorldSettingCatalog settingCatalog,
        in WorldSettings settings,
        FlightRules rules,
        HullDesign[] designs,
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
        PartCatalog parts, ResearchRules research,
        PartShipFile? partShip,
        PartShipFile starterFile,
        int starter
    )
    {
        Parts = parts;
        Research = research;
        PartShip = partShip;
        StarterFile = starterFile;
        StarterDesign = starter;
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
        ShipRules = shipRules;
        SettingCatalog = settingCatalog;
        Settings = settings;
        Rules = rules;
        Designs = designs;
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

    /// <summary>Index of the design of the small craft a player flies after leaving a hull.</summary>
    public int DroneDesign { get; }

    /// <summary>Index of the design of the drones a drone bay keeps and launches.</summary>
    public int WorkDroneDesign { get; }

    /// <summary>How drones leave, hold, come home and are limited (<c>content/rules/drones.json</c>).</summary>
    public DroneRules Drones { get; }

    /// <summary>Designs of the hulls a new player is given besides the first ship: none in the shipped files.</summary>
    public int[] StartingFleet { get; }

    /// <summary>The flight rules before any world's settings, and the limits on a ship's shell, beams and racks.</summary>
    public ShipRules ShipRules { get; }

    /// <summary>Shared container sizes and packing grid.</summary>
    public CargoCatalog Cargo { get; }

    /// <summary>The galaxy's rules. Apply a server's seed with <see cref="Galaxy.WithSeed"/> to get its galaxy.</summary>
    public Galaxy Galaxy { get; }

    /// <summary>
    /// The catalogue of ship parts (<c>content/parts/industrial.json</c>): what a part design is read under and a
    /// part ship flies by. Shared content, so in <see cref="Identity"/>, and what a saved part ship is rebuilt
    /// under, so in <see cref="SaveIdentity"/>.
    /// </summary>
    public PartCatalog Parts { get; }
    public ResearchRules Research { get; }

    /// <summary>
    /// The example part ship <c>fleet.json</c> names (<c>partShip</c>), or null when it names none. It is no design
    /// of the catalogue until <see cref="WithPartShip"/> makes it one.
    /// </summary>
    public PartShipFile? PartShip { get; }

    /// <summary>
    /// The ship every new owner starts in as the files give it (<c>starter</c> in <c>fleet.json</c>,
    /// <c>content/parts/starter.json</c>): what a saved world is given when its own catalogue lacks it. Ship files are
    /// in no identity.
    /// </summary>
    public PartShipFile StarterFile { get; }

    /// <summary>Index of the starting ship's design: the third of the catalogue, after the two drones.</summary>
    public int StarterDesign { get; }

    /// <summary>The ship every new owner starts in.</summary>
    public HullDesign Starter => Designs[StarterDesign];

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
        var rules = ShipRules.Rules.Under(SettingCatalog, clean);
        var designs = new HullDesign[Designs.Length];
        for (var i = 0; i < designs.Length; i++)
            designs[i] = Designs[i].WithRules(rules);
        return new GameContent(Galaxy.Under(SettingCatalog, clean), ShipRules, SettingCatalog, clean, rules, designs, DroneDesign, StartingFleet, Social, Identity, BlockTransfers, Editor, Exploration, Cargo, SaveIdentity, Drones, WorkDroneDesign, RockEdits, Mining, Parts, Research, PartShip, StarterFile, StarterDesign);
    }

    /// <summary>
    /// Whether a catalogue gives each role a design it can play, or what is wrong: the drone a pilot is put in and the
    /// drone a bay launches are small craft, the bay's without a jump drive. A saved world and a server's manifest are
    /// each held to this one rule, so neither can hand a role a design its code was not written for. Null when every
    /// role fits.
    /// </summary>
    internal static string? RoleKinds(HullDesign[] designs, int drone, int workDrone, int starter)
    {
        if ((uint)starter >= (uint)designs.Length || designs[starter].Class == HullClass.Fighter) return "starting ship is not a ship";
        if (designs[drone].Class != HullClass.Fighter) return "drone is not a small craft";
        if (designs[workDrone].Class != HullClass.Fighter || designs[workDrone].Flight.Ftl != FtlKind.None)
            return "work drone is not a small craft without a jump drive";
        return null;
    }

    internal GameContent WithCatalogue(HullDesign[] designs, int drone, int[] fleet, int workDrone, int starter) =>
        new(Galaxy, ShipRules, SettingCatalog, Settings, Rules, (HullDesign[])designs.Clone(), drone,
            (int[])fleet.Clone(), Social, Identity, BlockTransfers, Editor, Exploration, Cargo, SaveIdentity, Drones, workDrone, RockEdits, Mining, Parts, Research, PartShip, StarterFile, starter);

    /// <summary>This content with another design as the starting ship (<see cref="StarterDesign"/>).</summary>
    internal GameContent WithStarter(int starter) => WithCatalogue(Designs, DroneDesign, StartingFleet, WorkDroneDesign, starter);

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
        return new GameContent(Galaxy, ShipRules, SettingCatalog, Settings, Rules, designs, DroneDesign, StartingFleet, Social, Identity, BlockTransfers, Editor, Exploration, Cargo, SaveIdentity, Drones, WorkDroneDesign, RockEdits, Mining, Parts, Research, PartShip, StarterFile, StarterDesign);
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
        return WithDesign(DesignBytes.Decode(bytes, System.Security.Cryptography.SHA256.HashData(bytes), this));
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
        var built = HullDesign.OfParts(ship.Name, ship.Class, ship.Color, ship.Tree, Rules, ShipRules.Limits, "part ship");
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
            // identity, the part catalogue included: a saved ship's parts, hit points and tanks only fit the parts as
            // they were.
            if (name == "rules/cargo.json") return bytes;
            saveIdentity.Add(name, bytes);
            return bytes;
        }

        var cargo = CargoCatalog.Parse(Shared("rules", "cargo.json"));
        var shipRules = ShipRules.Parse(Shared("rules", "ships.json"), At("rules", "ships.json"));
        var drones = DroneRules.Parse(Shared("rules", "drones.json"));
        var settingCatalog = WorldSettingCatalog.Parse(Shared("rules", "settings.json"), At("rules", "settings.json"));
        var exploration = ExplorationRules.Parse(Shared("rules", "exploration.json"));
        var rockEdits = RockEditing.RockEditRules.Parse(Shared("rules", "rock_edits.json"));
        var mining = MiningRules.Parse(Shared("rules", "mining.json"));
        var settings = settingCatalog.Defaults;
        var rules = shipRules.Rules.Under(settingCatalog, settings);
        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(At("ships", "fleet.json")));
        var root = document.RootElement;
        var transfers = BlockTransferRules.Parse(Shared("net", "blocks.json"));

        var galaxy = Galaxy.Parse(Shared("galaxy", "galaxy.json"), At("galaxy", "galaxy.json")).Under(settingCatalog, settings);
        galaxy = galaxy.WithInteriors(RockInteriorRules.Parse(Shared("galaxy", "interiors.json"), At("galaxy", "interiors.json")));
        foreach (var resource in galaxy.Resources)
            if (cargo.Density(resource.Id) <= 0)
                throw new InvalidDataException("Every galaxy resource needs a cargo density.");

        // The part catalogue: a part design names its parts by their place in it, and both sides fly a part ship
        // by its figures. The example part ship is a design file like those of ships/, read under the catalogue.
        var parts = PartCatalog.Load(System.Text.Encoding.UTF8.GetString(Shared("parts", "industrial.json")).TrimStart('\uFEFF'), cargo);
        foreach (var (id, size) in parts.Sizes)
            if (!(size.JointStrength > 0)) throw new InvalidDataException($"industrial.json: size {id} names no jointStrength.");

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

        // Every role is a ship of parts: a design file under parts/ with its name, class and colour in fleet.json.
        // The drone a pilot is put in comes first, then the drone a bay launches, the starting ship and the starting
        // fleet, each
        // appended as any received design is, once the content exists to admit it.
        var research = ResearchRules.Parse(Shared("rules", "research.json"), parts);
        var content = new GameContent(
            galaxy,
            shipRules,
            settingCatalog,
            settings,
            rules,
            [],
            0,
            [],
            social,
            identity.Build(),
            transfers,
            editor,
            exploration,
            cargo,
            saveIdentity.Build(),
            drones,
            1,
            rockEdits,
            mining,
            parts,
            research,
            partShip,
            PartShipFile.Read(root.GetProperty(StarterKey), parts, directory),
            2
        );
        content = content.WithPartShip(PartShipFile.Read(root.GetProperty("drone"u8), parts, directory));
        content = content.WithPartShip(PartShipFile.Read(root.GetProperty("workDrone"u8), parts, directory));
        if (!research.Allows(research.Start, content.StarterFile.Tree) || !research.Allows(research.Start, lone))
            throw new InvalidDataException("Starting research must cover the Starter and the new ship root.");
        content = content.WithPartShip(content.StarterFile);
        var fleet = new List<int>();
        if (root.TryGetProperty("startingFleet"u8, out var starting))
            foreach (var entry in starting.EnumerateArray())
            {
                content = content.WithPartShip(PartShipFile.Read(entry, parts, directory));
                fleet.Add(content.Designs.Length - 1);
            }
        content = content.WithCatalogue(content.Designs, 0, [.. fleet], 1, 2);

        long catalogueBytes = 0;
        foreach (var design in content.Designs)
        {
            catalogueBytes += DesignBytes.Encode(design).Length;
            if (!transfers.AllowsCatalogue(catalogueBytes) || (long)BlockSet.WordCount(design.BlockCount) * sizeof(ulong) > transfers.MaxBytes)
                throw new InvalidDataException("Catalogue exceeds shared resource budgets.");
        }

        if (RoleKinds(content.Designs, content.DroneDesign, content.WorkDroneDesign, content.StarterDesign) is { } wrong)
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
    /// The flight scratch of the hull's design, which <see cref="PartHull.Step"/> flies it with.
    /// </summary>
    internal PartFlight Parts;

    /// <summary>
    /// The hull's one set of flight figures, to write to: a burn moves its mass, centre
    /// and moments within the tick, and its contacts later in that tick read them.
    /// </summary>
    internal Span<FlightParams> Figures;

    /// <summary>
    /// Set by <see cref="HullSim.Damage"/> when the body took damage, absorbed by its shield or not. A contact
    /// that only shows on the shield leaves it clear. Whoever steps the body reads it afterwards.
    /// </summary>
    public bool Damaged;

    /// <summary>
    /// The joints of the hull that broke in this round, and whether any did: the field's, which takes the hull apart
    /// by them. Empty for a body with nobody to do that, whose joints then hold.
    /// </summary>
    internal Span<ulong> Torn;
    internal Span<bool> Tears;

    /// <summary>The hull's cracked parts (<see cref="BlockStateStore.Cracked"/>). Empty for a body that has none to know of.</summary>
    internal ReadOnlySpan<ulong> Cracked;

    /// <summary>
    /// The rams the hull is in and what each took of each part, and the ship it is to those it strikes. Empty for a
    /// body with nobody to keep them, for which every contact is a crash of its own.
    /// </summary>
    internal Span<RamTable> Rams;
    internal Span<uint> RamShares;
    internal ulong Family;

    /// <summary>The places of the rams that broke a joint or a part since the hull was last taken apart, a bit each (<see cref="HullInfo.Broke"/>).</summary>
    internal Span<byte> Broke;

    /// <summary>
    /// The hull is in pieces and will be taken apart when the round is over (<see cref="HullField.ShedBranches"/>). Its
    /// drive waits for that: the ship enters the tunnel with what is left of it, if that has a drive, or not at all.
    /// </summary>
    internal bool ComingApart;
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
        if (Jump(ref state, ref order, ref input, flight, body.ComingApart))
        {
            // The drive turns the nose onto the destination as it fires. A ship of parts keeps only attitudes the
            // wire carries unchanged (PartHull.Settle), and no part step runs in the tunnel to settle this one: left
            // as the drive wrote it, the pilot's client would arrive on an attitude a rounding from the server's.
            if (state.Orientation != attitude)
                state.Orientation = PartHull.Settle(state.Orientation);

            // In the tunnel nothing flies, nothing burns and nothing generates; the drive may still have taken its last charge.
            body.Power = new PowerFlow { Ftl = (energyBefore - state.Energy) / Dt };
            body.Fuel = new FuelFlow { Amount = state.Fuel, Capacity = flight.FuelCapacity };
            state.Thrust = default;
            return false;
        }

        var ftl = (energyBefore - state.Energy) / Dt;
        PartHull.Step(body.Parts, ref state, input, body.Alive, body.Tanks, ref body.Figures[0], out var flow, out var fuel, body.Cargo, body.Ore, body.Cracked);
        flow.Ftl = ftl;
        body.Power = flow;
        body.Fuel = fuel;

        // The mass, centre and moments are those the step ended with: a burn moves them.
        ref readonly var live = ref body.Figures[0];

        // How far the hull came this tick, for finding what it would otherwise have flown straight through.
        var travel = state.Velocity * Dt;
        if (rocks is not null && Collide(ref state, live, ref body, rocks, tick, impulses))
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
    /// drops the order. With <paramref name="hold"/> set a drive that is ready does not fire in this tick.
    /// </summary>
    internal static bool Jump(ref HullState state, ref HullOrder order, ref FlightInput input, in FlightParams flight, bool hold = false)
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
                    if (hold || state.JumpTimer < flight.FtlEnergy || state.JumpCalculation < flight.FtlCalculateSeconds)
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

    /// <summary>
    /// Resolves the hull running into asteroids, block by block against each asteroid's real surface. The impact
    /// pushes hull and asteroid apart by their share of the momentum and turns the hull if it lands off-centre.
    /// Damage grows with the square of the closing speed and lands on the blocks that touched, after the shield.
    /// Returns true if the hull was destroyed. Changes to the asteroids' motion are written to
    /// <paramref name="impulses"/> when given; a predicting client passes none and waits to be told.
    /// </summary>
    private static bool Collide(ref HullState state, in FlightParams flight, ref HullBody body, RockField rocks, double tick, RockImpulses? impulses)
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
                        if (Strike(ref state, flight, ref body, rocks, new RockRef(coord, i), content.Asteroids[i], default, default, tick, impulses, ref local))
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
                        if (Strike(ref state, flight, ref body, rocks, new RockRef(coord, i), rock, rockOffset, rockVelocity, tick, impulses, ref local))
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
    private static bool Strike(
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
    )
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
        var rockInHull = PartFrame.Rotate(-toHull, Quaternion.Conjugate(state.Orientation));
        var reach = new Vector3(rock.Radius);
        while (tests > 0 && design.Collision.Next(ref cursor, rockInHull - reach, rockInHull + reach, body.Alive, ref visits, out var b, body.CollisionCounts))
        {
            ref readonly var box = ref design.Collision.Boxes[b];
            var arm = PartFrame.Rotate(box.Center, state.Orientation);
            if (Clear(toHull + arm, box.Half, rock.Radius)) continue;
            tests--;
            if (!BoxCollision.Rock<PartFrame>(toHull + arm, box.Half, box.In(state.Orientation), rock, out var direction, out var depth, out var point, cut))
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
                Point = PartFrame.Rotate(arm + point, Quaternion.Conjugate(state.Orientation)),
                Normal = PartFrame.Rotate(-direction, Quaternion.Conjugate(state.Orientation))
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
            var corrected = Free(ref state, ref local, design, body, rock, rockOffset, cut, ref tests);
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
        var impulse = Bounce(ref state, flight, contact, normal, StruckBody.Solid(rockVelocity, movable ? 1f / rockMass : 0f), 0f, rules.CrashSpinLimit, out var closing, out var blow, out _);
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
        var shieldPoint = PartFrame.Rotate(shieldPointSum / touchCount, Quaternion.Conjugate(state.Orientation));
        ShieldContact(ref state, flight, body.Design, touching, closing, shieldPoint, movable ? flight.Mass * rockMass / (flight.Mass + rockMass) : flight.Mass);
        var damage = ImpactDamage(closing, flight.Mass, flight, body.Design.CollisionRules);
        var crash = new Crash { Shock = PartFrame.Rotate(normal * Shock(blow, closing, body.Design.CollisionRules), Quaternion.Conjugate(state.Orientation)) };
        return damage > 0 && Damage(ref state, flight, ref body, touching, owners, damage, shieldPoint, crash);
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
    /// than the marks hold (<see cref="NearWords"/> words) looks at all of them.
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
            while (design.Collision.Next(ref walk, rockNow - reach, rockNow + reach, body.Alive, ref visits, out var found, body.CollisionCounts))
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
                if (!BoxCollision.Rock<PartFrame>(at, box.Half, box.In(state.Orientation), rock, out var outward, out var overlap, out _, cut) || overlap < 0.001f) continue;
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
        for (var candidate = 0; candidate < field.CandidateCount; candidate++)
        {
            var j = field.Candidate(candidate);
            if (j < 0 || j == field.Self || !store.IsAliveAt(j))
                continue;

            // With nowhere left to write the other hull's share, the rest wait for the next step rather than
            // take an impulse nobody answers.
            if (field.IsFull)
                break;

            if (Meet(ref state, flight, ref body, field, j, ref travel))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Resolves the hull against one other hull of the field, <paramref name="j"/>. <paramref name="travel"/> is
    /// what is left of the hull's flight this tick and is cut short where it strikes. Returns true if the hull was
    /// destroyed.
    /// </summary>
    private static bool Meet(ref HullState state, in FlightParams flight, ref HullBody body, HullField field, int j, ref Vector3 travel)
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
        // had its tick and stands where it ended. Where the other struck this one before its step, the two have met
        // up to there and only the rest of the tick is searched: the rest of this hull's flight, and of the other's
        // no more than it was moved since, as a hull stops where it strikes.
        var unmet = field.Unmet(j, ref otherTravel);
        var path = field.IsFirstStep ? travel * unmet - otherTravel : travel;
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
        var relativeRotation = PartFrame.Unit(toOtherFrame, state.Orientation);

        // A fast hull covers more than a block in a tick. Walk the path in strides too short to step over
        // a block, and stop at the first place it strikes.
        // Between solids a stride is a quarter of the two thinnest sides that can meet. The thinnest each hull has
        // anywhere is the shortest it can come to; where that asks for more than one stride, the solids the flight
        // brings together are looked up and only they count, so an aerial at the far end of a ship does not shorten
        // every stride of it.
        var stride = (design.Collision.MinimumSide + otherDesign.Collision.MinimumSide) * 0.25f;
        if (pathLength > stride)
        {
            var sides = Meeting(design, relativeRotation, mine, body.CollisionCounts, PartFrame.Rotate(apart - path * 0.5f, toOtherFrame), PartFrame.Rotate(path, toOtherFrame),
                otherDesign, theirs, theirCounts);
            if (float.IsPositiveInfinity(sides))
                return false;
            stride = sides * 0.25f;
        }

        var strides = Strides(pathLength, stride, design.CollisionRules.CollisionStrides);
        var pushed = Vector3.Zero;
        for (var k = 1; k <= strides; k++)
        {
            var remaining = 1f - (float)k / strides;
            var back = path * remaining;
            var centre = apart - back + pushed;
            var centreInFrame = PartFrame.Rotate(centre, toOtherFrame);
            if (!TouchSolids(design, relativeRotation, mine, body.CollisionCounts, centreInFrame, otherDesign, theirs, theirCounts, touchMine, touchTheirs, scratch, out var touch))
                continue;

            // Where the blocks' own directions mostly cancel the hulls are inside each other, and the way
            // out is along the line between their centres.
            var normal =
                touch.NormalSum.LengthSquared() > 0.01f * touch.Weight * touch.Weight ? Vector3.Normalize(PartFrame.Rotate(touch.NormalSum, other.Orientation))
                : centre.LengthSquared() > 1e-6f ? Vector3.Normalize(centre)
                : Vector3.UnitY;
            var clearance = 0f;
            var localNormal = PartFrame.Rotate(normal, toOtherFrame);
            var ownNormal = PartFrame.Rotate(localNormal, Quaternion.Conjugate(relativeRotation));
            for (var pair = 0; pair < touch.Pairs; pair++)
            {
                ref readonly var a = ref design.Collision.Boxes[scratch.PairA[pair]];
                ref readonly var b = ref otherDesign.Collision.Boxes[scratch.PairB[pair]];
                var between = centreInFrame + PartFrame.Rotate(a.Center, relativeRotation) - b.Center;
                var reachAlong = b.Support(localNormal) + a.Support(-ownNormal);
                clearance = Math.Max(clearance, reachAlong - Vector3.Dot(between, localNormal));
            }
            pushed += normal * clearance;
            centre += normal * clearance;

            // The point of contact as each hull sees it, and how freely the other gives way there.
            var otherArm = PartFrame.Rotate(touch.PointSum / touch.Weight, other.Orientation);
            var otherSpin = PartFrame.Rotate(other.AngularVelocity, other.Orientation);
            var otherComArm = otherArm - HullRotation.Rotate(otherFlight.CenterOfMass, other.Orientation);
            var struckBody = StruckBody.Hull(other.Velocity + Vector3.Cross(otherSpin, otherComArm), otherFlight,
                other.AngularVelocity, -Lever(other.Orientation, otherComArm, normal));

            // Hulls that only lean on each other do not bounce: at rest they would never settle.
            var impulse = Bounce(
                ref state,
                flight,
                otherArm - centre,
                normal,
                struckBody,
                flight.CollisionSafeSpeed,
                design.CollisionRules.CrashSpinLimit,
                out var closing,
                out var blow,
                out var otherTurn
            );
            if (impulse <= 0)
                continue;

            // It struck here: the rest of this tick's flight is lost.
            var lost = travel * (unmet * remaining);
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
            var at = stepped ? 0f : field.IsFirstStep ? 1f - remaining : 1f;
            var shift =
                !stepped ? normal * (impulse / otherFlight.Mass * Dt * at)
                : field.IsFirstStep ? -otherTravel * remaining
                : Vector3.Zero;
            var shock = Shock(blow, closing, design.CollisionRules);
            field.Add(
                new HullImpulse
                {
                    Hull = j,
                    Shift = shift,
                    At = at,
                    Velocity = -normal * (impulse / otherFlight.Mass),
                    AngularVelocity = otherTurn,
                    ContactSpeed = closing,
                    ContactMass = involved,
                    ShieldPoint = touch.ShieldTheirsSum / touch.Weight,
                    Damage = harmless ? 0f : ImpactDamage(closing, involved, otherFlight, otherDesign.CollisionRules),
                    Crash = new Crash { Shock = localNormal * -shock, Partner = body.Family, BrokenBy = field.BrokenBy(field.Self, j) },
                },
                touchTheirs
            );

            body.Contacts = Scratch(body).OwnContacts.AsSpan(0, Scratch(body).ContactCount);
            var shieldPoint = touch.ShieldMineSum / touch.Weight;
            ShieldContact(ref state, flight, body.Design, touchMine, closing, shieldPoint, involved);
            var damage = harmless ? 0f : ImpactDamage(closing, involved, flight, design.CollisionRules);
            var crash = new Crash { Shock = ownNormal * shock, Partner = field.Family(j), BrokenBy = field.BrokenBy(j, field.Self) };
            if (damage > 0 && Damage(ref state, flight, ref body, touchMine, BlockSet.Count(touchMine), damage, shieldPoint, crash))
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
            tests--;

            // The first solid's axes and middle in the other hull's frame, then in the second solid's own axes.
            SolidAxes(design.Collision, a, other.Collision, b, frame, centre, out var between, out var x, out var y, out var z, out var turned, out var bx, out var by, out var bz);

            if (!BoxCollision.Contact(between, first.Half, x, y, z, second.Half, out var normal, out var depth)) continue;

            // The point and the way out are in the second solid's own axes, where the first's axes are at hand: each
            // solid's surface point is found there, in its own axes, before anything is turned out into a hull's.
            var point = BoxCollision.Overlap(between, first.Half, x, y, z, second.Half);
            var mineSurface = BoxSurface(Into(point - between, x, y, z), first.Half, -Into(normal, x, y, z));
            var otherSurface = BoxSurface(point, second.Half, normal);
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

    // A bounded visual contact estimate on the box, without changing the physical contact manifold.
    private static Vector3 BoxSurface(Vector3 point, Vector3 half, Vector3 outward)
    {
        point = BoxShape.Closest(half, point);
        var distance = float.PositiveInfinity;
        for (var axis = 0; axis < 3; axis++)
            if (MathF.Abs(outward[axis]) > 1e-6f)
                distance = Math.Min(distance, (half[axis] - MathF.Sign(outward[axis]) * point[axis]) / MathF.Abs(outward[axis]));
        return point + outward * (float.IsFinite(distance) ? distance : 0f);
    }

    /// <summary>
    /// One impulse along the contact normal between the hull and what it touched, shared by inverse mass with the
    /// hull free to turn. <paramref name="contact"/> is the point of contact from the hull's centre and
    /// <paramref name="struck"/> the other body as the contact finds it. A contact slower than
    /// <paramref name="restSpeed"/> does not bounce. Returns the
    /// impulse in tonne metres per second, or zero when the two are not closing; <paramref name="struckTurn"/> is what it
    /// adds to the spin of the struck body, about that body's own axes.
    /// </summary>
    /// <remarks>
    /// None spins either past <paramref name="spinLimit"/> or the spin it has. A contact that would is worked out again
    /// with the spins both are left with (<see cref="CrashTurn"/>), so the two part as fast as they should and never with
    /// more energy than they met with, by the moments of inertia a contact uses. Every other contact is the plain one, to
    /// the bit.
    /// <para>
    /// A contact knows a hull's moments about its own three axes (<see cref="FlightParams.Inertia"/>) and no more. A ship
    /// of parts flies by its full tensor, and by that one a contact, limited or not, may leave a little more energy than
    /// there was: at most a few hundredths of it on the shipped ships (<c>CrashTurnTests</c> holds the bound).
    /// </para>
    /// <para>
    /// <paramref name="blow"/> is the impulse the contact would have without the limit, and what the joints feel
    /// (<see cref="Shock"/>). A ship that may not turn away is pushed harder instead, by a rule of the game and not by
    /// the crash, so it breaks no joint that a ship free to turn would have kept.
    /// </para>
    /// </remarks>
    internal static float Bounce(
        ref HullState state,
        in FlightParams flight,
        Vector3 contact,
        Vector3 normal,
        in StruckBody struck,
        float restSpeed,
        float spinLimit,
        out float closing,
        out float blow,
        out Vector3 struckTurn
    )
    {
        blow = 0f;
        struckTurn = default;
        contact -= HullRotation.Rotate(flight.CenterOfMass, state.Orientation);
        // Closing speed at the point of contact, including the hull's spin.
        var spin = PartFrame.Rotate(state.AngularVelocity, state.Orientation);
        closing = -Vector3.Dot(state.Velocity + Vector3.Cross(spin, contact) - struck.Velocity, normal);
        if (closing <= 0)
            return 0f;

        var lever = Lever(state.Orientation, contact, normal);
        var turning = Vector3.Dot(lever / flight.Inertia, lever);
        var bounce = closing > restSpeed ? flight.CollisionBounce : 0f;
        var impulse = closing * (1f + bounce) / (1f / flight.Mass + struck.InverseMass + turning);
        blow = impulse;
        var turn = lever * impulse / flight.Inertia;
        if (struck.Turns) struckTurn = struck.Lever * impulse / struck.Inertia;

        var own = new CrashTurn(state.AngularVelocity, flight.Inertia, lever, spinLimit);
        var other = struck.Turns ? new CrashTurn(struck.Spin, struck.Inertia, struck.Lever, spinLimit) : default;
        if (own.Free(turn) && other.Free(struckTurn))
        {
            state.AngularVelocity += turn;
        }
        else
        {
            impulse = (float)CrashTurn.Solve(own, other, closing, bounce, 1.0 / flight.Mass + struck.Give, impulse, out var ownSpin, out var struckSpin);
            state.AngularVelocity = ownSpin;
            if (struck.Turns) struckTurn = struckSpin - struck.Spin;
        }

        state.Velocity += normal * (impulse / flight.Mass);
        return impulse;
    }

    /// <summary>
    /// The turning effect on a hull, about its own axes, of a unit push along <paramref name="normal"/> at
    /// <paramref name="arm"/> from its centre.
    /// </summary>
    private static Vector3 Lever(Quaternion orientation, Vector3 arm, Vector3 normal)
    {
        var toHullFrame = Quaternion.Conjugate(orientation);
        return Vector3.Cross(PartFrame.Rotate(arm, toHullFrame), PartFrame.Rotate(normal, toHullFrame));
    }

    /// <summary>
    /// The damage of an impact: none up to the safe speed, then growing with the square of the speed over it,
    /// for each tonne that had to be stopped, up to the most one crash does (<see cref="FlightRules.CollisionDamageCap"/>).
    /// </summary>
    private static float ImpactDamage(float closing, float mass, in FlightParams flight, FlightRules rules)
    {
        var excess = closing - flight.CollisionSafeSpeed;
        return excess > 0 ? Math.Min(excess * excess * mass * flight.CollisionDamagePerTonneSpeedSquared, rules.CollisionDamageCap) : 0f;
    }

    /// <summary>
    /// What a crash sends through a hull's joints of the impulse it gave the hull: the share of it that belongs to the
    /// speed over the safe speed, so docking and leaning load nothing, up to the most one crash does.
    /// </summary>
    private static float Shock(float impulse, float closing, FlightRules rules)
    {
        var excess = closing - rules.CollisionSafeSpeed;
        return excess > 0 ? Math.Min(impulse * (excess / closing), rules.CollisionShockCap) * rules.CollisionShockScale : 0f;
    }

    /// <summary>
    /// Applies impact damage: the shield takes what it can, the rest is split between the blocks that touched.
    /// What the shield pays for each point it takes is the world's choice, and so is whether it stands in the
    /// way of a collision at all. A shield that pays out everything it had breaks and goes offline; an offline
    /// shield takes nothing, whatever charge it is building back. Every hit, absorbed or not, restarts the
    /// recharge delay. A block at zero is gone, and its loss is counted in the body's block state. Only the blocks
    /// that touched are looked at: the hull's total comes from the running total its block state keeps.
    /// <paramref name="touching"/> is the <see cref="BlockSet"/> of the blocks that touched. Returns true if the
    /// hull is destroyed: no live blocks remain. <paramref name="crash"/> says what else the hit does: the share of its
    /// shock the shield let through runs through the joints (<see cref="PartJoints.Tear"/>), as the ship was when
    /// it was struck. A crash with another hull is one contact of a ram (<see cref="RamTable"/>), which has
    /// one budget over all of them and takes no more than its share of any part; one with a rock stands alone.
    /// </summary>
    internal static bool Damage(ref HullState state, in FlightParams flight, ref HullBody body, scoped ReadOnlySpan<ulong> touching, int touchCount, float amount,
        Vector3? shieldPoint = null, in Crash crash = default)
    {
        if (state.Jump == JumpPhase.Tunnel) return false;
        body.Damaged = true;

        // Two ships that ram each other touch more than once: the struck one spins and swings its tail into the other.
        // All of it is one ram, with one budget of damage, shock and breaks that every contact draws on, shield or not.
        var rules = body.Design.CollisionRules;
        var shock = crash.Shock;
        var breaks = rules.JointBreaks;
        var ram = -1;
        if (crash.Partner != 0 && !body.Rams.IsEmpty)
        {
            ram = RamTable.Open(ref body.Rams[0], body.Family, crash.Partner, crash.BrokenBy, rules, body.RamShares);
            ref var record = ref body.Rams[0][ram];
            amount = Math.Min(amount, record.Damage);
            record.Damage -= amount;
            var length = shock.Length();
            if (length > record.Shock) shock *= record.Shock / length;
            record.Shock = Math.Max(0f, record.Shock - length);
            breaks = record.Breaks;
        }

        state.ShieldCooldown = flight.ShieldDelay;
        var remaining = amount;
        var cost = flight.CollisionShieldCost;

        // The share of the shock that reaches the joints is the share of the damage that gets past the shield. A ram
        // that has done all its damage may have shock left: a shield that still stands stops it.
        var through = cost > 0 && flight.ShieldCapacity > 0 && !state.ShieldOffline ? 0f : 1f;
        if (amount > 0 && through == 0f)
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

            through = remaining / amount;

            if (absorbed > 0)
                RecordShieldHit(ref state, flight, body.Design, touching, absorbed, shieldPoint);
        }

        if (remaining <= 0 && through <= 0)
            return false;

        if (body.States is not { } states)
        {
            // Predicting: the server decides which blocks are lost; show the hull total falling meanwhile.
            state.Hull = Math.Max(0f, state.Hull - remaining);
            return false;
        }

        if (!body.Torn.IsEmpty && body.Scratch is { } scratch && body.Design.Joints.Tear(body.Alive, body.Tanks, body.Cargo, body.Ore, body.Contacts,
            shock * through, breaks, body.Torn, scratch.Joints, body.Cracked, rules.CrackedJointShare) is > 0 and var broken)
        {
            body.Tears[0] = true;
            if (ram >= 0)
            {
                body.Rams[0][ram].Breaks -= (byte)broken;
                body.Broke[0] |= (byte)(1 << ram);
            }
        }

        if (remaining <= 0)
            return false;

        var share = remaining / touchCount;
        var blocks = body.Design.BlockCount;
        foreach (var b in BlockSet.Each(touching))
        {
            // A set handed in from outside may name blocks the design does not have; they touched nothing.
            if (b >= blocks)
                break;
            var hit = share;
            if (ram >= 0)
            {
                // What a part has left is out of reach of a ram that has had its share of it, and asks for no more.
                if (!BlockSet.Has(body.Alive, b)) continue;
                hit = RamTable.Take(ref body.RamShares[b], ram, hit, body.Design.BlockHitPoints(b) * rules.RamPartShare);
            }

            states.Hit(body.State, b, hit);
            if (ram >= 0 && !BlockSet.Has(body.Alive, b)) body.Broke[0] |= (byte)(1 << ram);

            // A dent is as deep as what the part was really dealt: a ram that has had its share of it dents it no more.
            if (body.Visual.IsEmpty) continue;
            ref var visual = ref body.Visual[0];
            var retain = BlockSet.Has(states.Alive(body.State), b);
            foreach (var contact in body.Contacts)
                if (contact.Block == b)
                    visual.Hit(body.Design, b, hit, contact.Point, -contact.Normal, body.ContactTick, retain);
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
