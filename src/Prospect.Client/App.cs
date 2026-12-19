using System.Diagnostics;
using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using Brutal.StbApi;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Vma;
using Prospect.Client.Designs;
using Prospect.Client.Diagnostics;
using Prospect.Client.Input;
using Prospect.Client.Platform;
using Prospect.Client.Render;
using Prospect.Client.Screens;
using Prospect.Client.Settings;
using Prospect.Client.Ui;
using Prospect.Client.World;
using Prospect.Engine.Diagnostics;
using Prospect.Engine.IO;
using Prospect.Engine.Jobs;
using Prospect.Engine.Time;
using Prospect.Game.Client;
using Prospect.Game.Lobby;
using Prospect.Game.Persistence;
using Prospect.Game.Protocol;
using Prospect.Game.Server;
using Prospect.Game.World;
using IJob = Brutal.Concurrency.Jobs.IJob;

namespace Prospect.Client;

/// <summary>Command-line options for the client.</summary>
internal sealed class AppOptions
{
    public bool Validation { get; set; }
    public Screen StartScreen { get; set; } = Screen.MainMenu;
    public bool StartLocalGame { get; set; }

    /// <summary>Continue the world played last once the splash is over (<c>--start continue</c>).</summary>
    public bool ContinueWorld { get; set; }

    /// <summary>
    /// The folder of saved worlds (<c>--worlds</c>), or null for the player's own. A scripted run (a capture or a
    /// benchmark) without one saves nothing and reads no saved world, so it never touches the player's saves.
    /// </summary>
    public string? WorldsRoot { get; set; }

    /// <summary>
    /// The folder of saved ship designs (<c>--designs</c>), or null for the player's own. A scripted run without one
    /// has no saved designs: Save and Load in the editor are off, so a capture never touches the player's folder.
    /// </summary>
    public string? DesignsRoot { get; set; }

    /// <summary>What goes wrong with a world's final save (<c>--save-fault</c>); captures with their own <see cref="WorldsRoot"/> only.</summary>
    public StoreFault SaveFault { get; set; }
    public string? JoinHost { get; set; }
    public ushort JoinPort { get; set; }

    /// <summary>World settings for local games, each as <c>id=value</c>, in the order they were given.</summary>
    public List<string> WorldSettingArgs { get; } = [];

    /// <summary>How local games started in this run are hosted, as <c>--host</c> and its companions set it.</summary>
    public HostingOptions Hosting { get; } = new();

    /// <summary>
    /// The password for <c>--join</c>, or for the game <c>--host</c> starts; null for none. The application
    /// takes it from here when it starts and sets this to null: the launch options are not where it is kept.
    /// The command line or the environment it came from still holds it, and so does the text itself until the
    /// collector frees it; neither can be cleared from here.
    /// </summary>
    public string? Password { get; set; }

    /// <summary>The listing server's address, <c>off</c>, or null for the content's default.</summary>
    public string? Listing { get; set; }
    public string? AccountAuthority { get; set; }
    /// <summary>What the server browser shows instead of the listing server's answer; for scripted screenshots.</summary>
    public BrowserSample BrowserSample { get; set; }

    /// <summary>A fixed account view instead of the account service (<c>--account-sample</c>); captures and benchmarks only.</summary>
    public string? AccountSample { get; set; }

    /// <summary>
    /// Tips in a scripted run (<c>--tips-sample</c>), which shows none otherwise: <c>on</c> lets them fire as in play,
    /// <c>stack</c> also fires the command view's three at once, <c>reset</c> opens the Settings reset question.
    /// </summary>
    public string? TipsSample { get; set; }

    /// <summary>
    /// Notices in a scripted run (<c>--notices-sample</c>), which shows none otherwise: <c>on</c> lets them post as in
    /// play, <c>stack</c> also posts six at once (four shown, two waiting).
    /// </summary>
    public string? NoticesSample { get; set; }

    /// <summary>
    /// For captures of the Controls screens: <c>--controls-search</c> fills the search box, <c>--controls-tab</c> opens a
    /// tab by the start of its name, <c>--controls-sample capture|conflict</c> shows the Settings page waiting for a
    /// control or asking about a clash.
    /// </summary>
    public string? ControlsSearch { get; set; }
    public string? ControlsTab { get; set; }
    public string? ControlsSample { get; set; }

    /// <summary>Open the command view or the map once in space; for scripted screenshots.</summary>
    public string? OpenView { get; set; }

    /// <summary>
    /// The ship a scripted run's server gives its owner (<see cref="ServerConfig.FirstShip"/>). A player's game always
    /// starts in the starting ship of parts, and so does a scripted run unless its view needs something the starter
    /// lacks: a view about a role (cargo, mining, drones, module scans) flies the example ship of parts that has it, a
    /// view about the block editor or a block fixture flies the Prospector, the ship of blocks, until block ships go
    /// (P11); so does the populated scene that repairs the pilot's dented hull (<see cref="VisualBenchmark"/>
    /// <c>repair</c>), dents being a ship of blocks' look. Every other populated scene flies the starter.
    /// <c>--fly-parts</c> asks for the example for any view (the Skiff where no role is needed), and
    /// <c>--fly-blocks</c> for the Prospector. Only scripted runs ask: a game a player starts is never given another.
    /// </summary>
    public FirstShipChoice ScriptedShip =>
        FlyBlocks || VisualBenchmark is { Activity: "repair" } || (!FlyParts && BlockView) ? FirstShipChoice.Pod
        : FlyParts || RoleView || OpenView is "part-fly" or "part-fly-info" or "part-fly-command" or "exhaust-shield" or "exhaust-shield-cold" ? FirstShipChoice.Example
        : FirstShipChoice.Starter;

    /// <summary>Whether a scripted run flies a ship of parts: the starter or an example, anything but the Prospector.</summary>
    public bool PartFly => ScriptedShip != FirstShipChoice.Pod;

    /// <summary>Whether the run asked for its ship by name (<c>--fly-parts</c>, <c>--fly-blocks</c> or a <c>part-fly</c> view).</summary>
    public bool ShipAsked => FlyParts || FlyBlocks || OpenView is "part-fly" or "part-fly-info" or "part-fly-command";

    /// <summary>
    /// Views that need a role the starting ship has not: they fly the example ship of parts that has it (the
    /// Freighter, the Miner or the Surveyor, chosen when the content is loaded).
    /// </summary>
    public bool RoleView => ModuleRun is not null || OpenView is "cargo" or "cargo-window" or "drones" or "drone-scan" or "modules"
        or "gas" or "module-command" or "locator-popup" or "laser" or "laser-command" or "ore" or "action-groups" or "action-groups-popup";

    /// <summary>
    /// Views about the block editor (the block New ship path among them): they fly the Prospector, the ship of
    /// blocks, and die with the block editor. Plain <c>edit</c> is not one: it edits the ship flown, which on the
    /// starter opens the workshop. The debug scrape flies the starter; the exhaust pair flies the Skiff, which has the
    /// shield the starter lacks.
    /// </summary>
    public bool BlockView => OpenView is { } view && (view.StartsWith("edit-", StringComparison.Ordinal)
        || view is "new-ship" or "new-ship-refused" or "new-ship-editor" or "new-ship-closed");

    /// <summary>
    /// A scripted run's ship is the example ship built of parts whatever view it opens (<c>--fly-parts</c>): the
    /// Skiff, or the example with the role its view needs. Its escorts, where a view brings any, are copies of it.
    /// </summary>
    public bool FlyParts { get; set; }

    /// <summary>
    /// A scripted run's ship is the Prospector, the ship of blocks, whatever view it opens (<c>--fly-blocks</c>):
    /// what captures of block-only features ask for (block wreckage, the fuel callout) until block ships go. No
    /// benchmark line asks for it any more.
    /// </summary>
    public bool FlyBlocks { get; set; }

    /// <summary>
    /// Whether a scripted run asked to build a ship of parts from the drone (<c>--open new-part-ship</c> and the
    /// <c>part-build</c> views): through the real dialog, server and workshop.
    /// </summary>
    public bool PartBuild => OpenView is "new-part-ship" or "part-build" or "part-build-edit" or "part-build-fly" or "part-build-face";

    /// <summary>
    /// A scripted run closes the cover of every bay of the ship it builds (<c>--part-covers</c>, with the
    /// <c>part-edit</c> and <c>part-build</c> views): through the draft's own edit, so a launched ship carries the
    /// choice to the server and back as a player's would.
    /// </summary>
    public bool PartCovers { get; set; }

    /// <summary>
    /// A scripted run builds the example ship that mines and puts its mining lasers, in the tree's order, in these
    /// action groups before Launch (<c>--part-groups</c>, with the <c>part-build</c> views): through the draft's own
    /// edit, so the launched ship's design carries the groups as a player's would.
    /// </summary>
    public int[]? PartGroups { get; set; }

    /// <summary>Muted deterministic camera placement around a generated cloud.</summary>
    public string? GasView { get; set; }
    /// <summary>Muted run only: the gas quality to draw with, in place of the setting (which is neither read nor saved over).</summary>
    public GasQuality? GasQuality { get; set; }
    /// <summary>
    /// Capture only: the gas clock held still, even captures drawn at high quality (every pixel marches its own ray) and
    /// odd ones at <see cref="GasQuality"/> (medium by default), so a reduced-rate march can be compared pixel for pixel
    /// with the full one in one process.
    /// </summary>
    public bool GasCompare { get; set; }
    /// <summary>With the outside cloud camera: its distance in the cloud's largest half-extents, and where it moves to.</summary>
    public float? GasDistance { get; set; }
    public float? GasDistanceTo { get; set; }
    /// <summary>Muted only: seconds into its burst every lightning cloud is held at, instead of the server's clock.</summary>
    public float? GasFlash { get; set; }
    /// <summary>With <see cref="GasFlash"/>: where the held moment has moved to by the last capture, evenly.</summary>
    public float? GasFlashTo { get; set; }
    /// <summary>Muted production-shader regression fixture, zero when disabled.</summary>
    public int GasFixture { get; set; }
    public float BenchSeconds { get; set; }

    /// <summary>
    /// With a benchmark: how many times the window is resized while it measures (<c>--bench-resize</c>), and how
    /// many times the swapchain and the render targets are rebuilt at the size they have in between, so that
    /// rebuilding them is held to the same targets as any other frame.
    /// </summary>
    public int BenchResizes { get; set; }
    /// <summary>Opt-in private populated diagnostic, restricted to muted scripted runs.</summary>
    public ulong? RtsSeed { get; set; }
    public string? RtsScript { get; set; }
    public VisualBenchmarkScene? VisualBenchmark { get; set; }

    /// <summary>Scripted runs only (<c>--break-shield</c>): seconds into the run at which the own shield is broken.</summary>
    public float? BreakShieldSeconds { get; set; }
    public float? RamSpeed { get; set; }

    /// <summary>Scripted runs only (<c>--coast</c>): the speed the own hull is set coasting at, dampeners off.</summary>
    public float? CoastSpeed { get; set; }

    /// <summary>
    /// Scripted runs only (<c>--sky-drift</c>): sector edges a second the camera the sky is baked for moves through
    /// the galaxy, so a run measures bakes, uploads, fades and star sets one after another. Nothing else moves.
    /// </summary>
    public float? SkyDrift { get; set; }

    /// <summary>
    /// With <c>--bench</c> (<c>--bench-sky drift|jump</c>): the run is judged by what the sky does in it; see
    /// <see cref="Benchmark.Report"/>.
    /// </summary>
    public SkyBench SkyBench { get; set; }

    /// <summary>
    /// Scripted runs only (<c>--workers</c>): how many workers the job system has, in place of the machine's own
    /// count, so a run can measure the game as a processor with few threads has it.
    /// </summary>
    public int? Workers { get; set; }

    /// <summary>Scripted runs only (<c>--cold-cloud</c>): the own hull is set in the middle of the nearest cold gas cloud.</summary>
    public bool ColdCloud { get; set; }

    /// <summary>Scripted runs only (<c>--hurt-fleet</c>): seconds into the run at which the other owned hulls are hurt.</summary>
    public float? HurtFleetSeconds { get; set; }

    /// <summary>Scripted runs only (<c>--fill-bins</c>): seconds into the run at which the flown hull's ore bins are filled.</summary>
    public float? FillBinsSeconds { get; set; }

    /// <summary>With <c>--fill-bins</c>, <c>--bins-kind other</c> fills every bin half full of another ore instead of full.</summary>
    public bool FillBinsOther { get; set; }

    /// <summary>With <c>--hurt-fleet</c>, <c>--hurt-kind broken</c> breaks the shields instead of half-charging them.</summary>
    public bool HurtFleetBroken { get; set; }
    public string? CapturePath { get; set; }
    public float CaptureAfter { get; set; } = 1.5f;

    /// <summary>With more than one capture, the screenshots are numbered and taken this many seconds apart.</summary>
    public int CaptureCount { get; set; } = 1;
    public float CaptureEvery { get; set; } = 0.25f;

    /// <summary>Opens the galaxy map this many pixels per sector instead of the default zoom; for captures.</summary>
    public float? MapCell { get; set; }

    /// <summary>Closes the galaxy map at this many seconds after the splash, as Escape would; for captures across the close.</summary>
    public float? CloseMapAt { get; set; }

    /// <summary>Cancels the running scan at this many seconds after the splash, as the scan key again does; for captures of the cancelled readout.</summary>
    public float? CancelScanAt { get; set; }

    /// <summary>Opens the galaxy map tilted, and with the pointer resting on its centre; for captures.</summary>
    public bool MapTilt { get; set; }
    public bool MapHover { get; set; }

    /// <summary>
    /// Scripted runs only (<c>--hold-thrust</c>, -1 to 1): holds the forward axis at this value in the pilot view, as a
    /// held key would, so a capture shows the fuel burning. Input devices are muted there, so nothing else sets it.
    /// </summary>
    public float? HoldThrust { get; set; }

    /// <summary>In the pilot view, holds the camera this many degrees to the side of the hull's nose; for captures.</summary>
    public float? LookDegrees { get; set; }
    /// <summary>Scripted camera height in metres above the hull centre.</summary>
    public float? LookHeight { get; set; }
    /// <summary>Wait for a real hit of at least this age before capturing.</summary>
    public float? CaptureHitAge { get; set; }

    /// <summary>Flight keys held in the pilot view, from <see cref="ThrustAt"/> to <see cref="ThrustUntil"/> seconds after the splash; for captures of plumes.</summary>
    public ScriptedThrust? Thrust { get; set; }

    /// <summary>The pilot camera's distance as a multiple of the usual, set once in space; for captures.</summary>
    public float? Zoom { get; set; }

    /// <summary>The size the scripted mount ghost of <c>--open edit-mount</c> is held in; null for the part's default. For captures.</summary>
    public int? MountSize { get; set; }

    /// <summary>
    /// The snap step a scripted editor view holds its ghost at (<c>--snap</c>), in quarter cells: 4, 2 or 1; null
    /// leaves the saved one. With <c>--open edit-turn</c> the engine is placed one step over and selected.
    /// For captures.
    /// </summary>
    public int? Snap { get; set; }
    public float ThrustAt { get; set; }
    public float? ThrustUntil { get; set; }
    public string ExhaustKind { get; set; } = "engine";

    /// <summary>Scripted captures only (<c>--open rock-interior</c>): which size of rock to cut open.</summary>
    public string RockInteriorSize { get; set; } = "medium";

    /// <summary>Scripted captures only: the resource id the cut rock's main ore must be, or null for any.</summary>
    public string? RockInteriorResource { get; set; }

    /// <summary>Scripted runs only (<c>--open rock-scrape</c>): the radius in metres of the rock to scrape; the spawn sector's nearest in size is taken.</summary>
    public float RockScrapeRadius { get; set; } = 10f;

    /// <summary>Scripted runs only: how far off the rock's surface the hull is put, in metres.</summary>
    public float RockScrapeStandoff { get; set; } = 25f;

    /// <summary>Scripted runs only: how many passes the scripted groove is scraped.</summary>
    public int RockScrapePasses { get; set; } = 3;

    /// <summary>Scripted runs only: seconds in at which the hull is set down into the groove, or null to leave it hanging.</summary>
    public float? RockScrapeRest { get; set; }

    /// <summary>Scripted runs only: the command camera's distance from the groove in metres, or null for the pilot view.</summary>
    public float? RockScrapeDistance { get; set; }

    /// <summary>Scripted runs only (<c>--drone-scan-camera</c>): the command camera's distance in metres, yaw and pitch in degrees, looking at the rock; null for the pilot view.</summary>
    public System.Numerics.Vector3? DroneScanCamera { get; set; }

    /// <summary>
    /// Scripted runs only (<c>--drone-camera</c>): the command camera's distance in metres, yaw and pitch in degrees,
    /// held on the player's first work drone in space from the moment there is one; null leaves the camera alone.
    /// </summary>
    public System.Numerics.Vector3? DroneCamera { get; set; }

    /// <summary>
    /// Scripted runs only (<c>--laser-camera</c>): the command camera's distance in metres, yaw and pitch in degrees,
    /// held on the flown hull's first mining laser (once its beam is on, in a run that fires); null leaves the camera alone.
    /// </summary>
    public System.Numerics.Vector3? LaserCamera { get; set; }

    /// <summary>Scripted runs only (<c>--drone-scan-hold</c>): seconds the drones are left in place, ready, before the scan is ordered.</summary>
    public float DroneScanHold { get; set; }

    /// <summary>Scripted runs only (<c>--drone-scan-camera-at</c>): seconds after the splash from which the command camera is held.</summary>
    public float DroneScanCameraAt { get; set; }
    /// <summary>Scripted runs only (<c>--fire-group</c>): the action group (1 to 10) turned on and fired, or null.</summary>
    public int? FireGroup { get; set; }

    /// <summary>Scripted runs only (<c>--fire-at</c>): seconds after the splash at which the scripted group starts firing.</summary>
    public float FireAt { get; set; } = 3f;

    /// <summary>Scripted runs only (<c>--align-at</c>): seconds after the splash at which the align button is clicked for a moment.</summary>
    public float? AlignAt { get; set; }

    /// <summary>Scripted runs only: turn the pilot align lock on for the whole run.</summary>
    public bool AlignLock { get; set; }

    /// <summary>
    /// Capture only (<c>--computer-off</c>): seconds after the splash at which the flight computer of the flown ship
    /// of parts is switched off, as its key would switch it.
    /// </summary>
    public float? ComputerOffAt { get; set; }

    /// <summary>
    /// With <see cref="LookDegrees"/>, the angle the camera turns to, evenly over the time the captures take; for
    /// capturing how a marker moves as the view turns.
    /// </summary>
    public float? LookToDegrees { get; set; }

    /// <summary>Target the nearest other hull once in space; for captures of the target's markers.</summary>
    public bool TargetNearest { get; set; }

    /// <summary>
    /// Scripted runs only (<c>--fuel-callout</c>): the fuel whose tanks are called out on the flown hull once it has
    /// a tank of it, as a click on its cell of the fuel row would.
    /// </summary>
    public Prospect.Game.World.FuelKind FuelCallout { get; set; }

    /// <summary>Scripted runs only (<c>--fuel-tip</c>): the fuel whose cell of the fuel row shows its details, as the pointer on it would.</summary>
    public Prospect.Game.World.FuelKind FuelTip { get; set; }

    /// <summary>
    /// Scripted runs only (<c>--heat-tip</c>): zero shows the boost heat row's details, 1 to 10 the tooltip of that
    /// action group's cell, as the pointer on it would; null shows neither.
    /// </summary>
    public int? HeatTip { get; set; }

    /// <summary>With <c>--hurt-fleet</c>, <c>--hurt-kind tank</c> takes the flown hull's last fuel tank instead.</summary>
    public bool HurtFleetTank { get; set; }
    public bool HurtFleetCargo { get; set; }
    public float? JettisonSeconds { get; set; }

    /// <summary>
    /// Scripted runs only, with <c>--open drones</c> (<c>--drone-recall</c>): seconds after the splash at which the
    /// three drones launched at 1.5 s are called home.
    /// </summary>
    public float DroneRecallSeconds { get; set; } = 14f;

    /// <summary>
    /// Scripted runs only, with <c>--open cargo --jettison</c> (<c>--drone-fetch</c>): seconds after the splash at which
    /// drones are sent, through the fetch key's bridge call, for the first loose container.
    /// </summary>
    public float? DroneFetchSeconds { get; set; }

    /// <summary>
    /// Scripted runs only (<c>--drone-autopickup</c>): seconds after the splash at which auto pickup is turned on for the
    /// flown hull, through the popup checkbox's bridge call. With <c>--open cargo --jettison</c> the drones then fetch the
    /// jettisoned container on their own.
    /// </summary>
    public float? DroneAutoPickupSeconds { get; set; }

    /// <summary>
    /// Scripted runs only (<c>--drone-ores</c>): seconds after the splash at which "Pick up ores" is turned on for the
    /// flown hull, through the popup checkbox's bridge call. With <c>--open ore</c> the drones then fetch the chunks the
    /// laser cuts that no beam reaches.
    /// </summary>
    public float? DroneOresSeconds { get; set; }

    /// <summary>Scripted runs only (<c>--drone-popup</c>): opens the drone settings popup over the DRONES chip once the chip is there.</summary>
    public bool DronePopup { get; set; }

    /// <summary>
    /// Scripted runs only (<c>--locator-ores all|none|iron,nickel,...</c>): the main ores the advanced locator's filter
    /// names, by resource id. With <c>--module locator</c> the pulse keeps only the rocks of those ores.
    /// </summary>
    public string? LocatorOres { get; set; }

    /// <summary>
    /// Scripted runs only (<c>--locator-diameter &lt;min&gt;,&lt;max&gt;</c>): the diameter range in metres the advanced locator's
    /// filter reports. A zero means no bound, as the popup's own controls have it.
    /// </summary>
    public int? LocatorMinMetres { get; set; }

    public int? LocatorMaxMetres { get; set; }

    /// <summary>
    /// Captures only (<c>--ore-window</c>, with <c>--open ore</c>): pins the Ship window on its ORE section, where the
    /// bins fill. Not for the benchmark: a pinned window is saved with the settings.
    /// </summary>
    public bool OreWindow { get; set; }
    public bool CargoSample { get; set; }

    /// <summary>
    /// Captures only (<c>--cargo-tab containers|ore</c>, with <c>--open cargo-window</c> or <c>--open ore</c>): the tab the Cargo
    /// window shows; with <c>--open ore</c> it is pinned, so the bins fill in view. Use a scratch <c>XDG_CONFIG_HOME</c>: the
    /// tab and the pin are saved with the settings.
    /// </summary>
    public string? CargoTab { get; set; }
    /// <summary>Capture only: <c>--cargo-wide</c> loads a rack with one container of each resource and jettisons several.</summary>
    public bool CargoWide { get; set; }
    /// <summary>Capture only: <c>--ore-sheet</c> draws ore chunks of every resource at three grades before the camera.</summary>
    public bool OreSheet { get; set; }
    /// <summary>Capture only: <c>--container-sheet n</c> draws every resource's container of size n before the camera.</summary>
    public int? ContainerSheet { get; set; }
    /// <summary>Capture only: <c>--part-sheet</c> draws every industrial ship part in a grid, one block a size class, instead of the world's hulls and rocks.</summary>
    public bool PartSheet { get; set; }
    /// <summary>Capture only: <c>--part-class S|M</c> keeps the part sheet to one size class.</summary>
    public string? PartClass { get; set; }
    public string? PartRole { get; set; }
    /// <summary>Capture only: <c>--part-ship file</c> draws a part design assembled from its poses instead of the world's hulls and rocks.</summary>
    public string? PartShip { get; set; }
    internal PartPreview Preview { get; } = new();
    /// <summary>Capture only: <c>--part-camera metres,yaw,pitch</c> holds the command camera on the part sheet or ship (degrees; pitch -90 to 89).</summary>
    public System.Numerics.Vector3? PartCamera { get; set; }
    /// <summary>Capture only: <c>--hover-container stowed|free</c> puts the scripted pointer on such a container.</summary>
    public string? HoverContainer { get; set; }

    /// <summary>Scripted runs only (<c>--hover-chunk</c>): the pointer rests on the first ore chunk in view.</summary>
    public bool HoverChunk { get; set; }
    /// <summary>Scripted private capture: cut the flown hull.</summary>
    public bool CutHull { get; set; }

    /// <summary>Scripted private capture (<c>--cut-part index,seconds</c>): the flown ship of parts loses this part; below zero for none.</summary>
    public int CutPart { get; set; } = -1;

    /// <summary>Target the asteroid nearest the ship once its sector has loaded; for captures of the target panel.</summary>
    public bool TargetRock { get; set; }

    /// <summary>Run this module (gas, asteroid or locator) as its key would at <see cref="ModuleAt"/> seconds after the splash; for captures of the module interface.</summary>
    public string? ModuleRun { get; set; }

    public float ModuleAt { get; set; } = 1f;

    /// <summary>With <c>--bench</c> and <see cref="ModuleRun"/>: run the module again whenever its cooldown has ended, so the benchmark measures many scans, not one.</summary>
    public bool ModuleRepeat { get; set; }

    /// <summary>With <c>--bench</c>: the frame rate is reported but not judged. For a scene, such as the inside of a gas cloud, whose cost is not what the run is about.</summary>
    public bool BenchNoFpsTarget { get; set; }

    /// <summary>With <c>--capture</c>: accept party invitations as they arrive; for captures of the party interface.</summary>
    public bool AcceptInvites { get; set; }

    /// <summary>The sector a local game starts in; for scripted screenshots and benchmarks of a particular sector.</summary>
    public SectorCoord SpawnSector { get; set; }

    /// <summary>For captures: chart every sector this near the start sector (<c>--charted</c>); 0 charts none.</summary>
    public int ChartedRadius { get; set; }
    /// <summary>The sector whose centre the scripted own jumps (<c>--open jump*</c>) aim at; offset (6, 0, -4) from the current sector when unset.</summary>
    public SectorCoord? JumpTo { get; set; }

    internal Double3 JumpTarget(Galaxy galaxy, Double3 position)
    {
        var from = galaxy.SectorOf(position);
        return galaxy.CenterOf(JumpTo ?? new SectorCoord(from.X + 6, from.Y, from.Z - 4));
    }
    public int2? WindowSize { get; set; }
}

/// <summary>
/// How a local game is hosted: for the host alone, or with a UDP listener so other players can join it. A screen
/// that lets the player choose reads and writes <see cref="App.NewGameHosting"/>, beside the world settings.
/// </summary>
internal sealed class HostingOptions
{
    /// <summary>Private: nobody can join. Unlisted: joined by address. Public: also shown in the server browser.</summary>
    public ServerVisibility Visibility { get; set; } = ServerVisibility.Private;

    /// <summary>
    /// The game's name, 1 to 48 characters (<see cref="ServerNames"/>). Empty for the default: "Local game" for
    /// a private one, the player's callsign and "game" for one that others can join.
    /// </summary>
    public string Name { get; set; } = "";

    /// <summary>The password others must know to join, or empty for none. Not used by a private game.</summary>
    public string Password { get; set; } = "";

    /// <summary>Player slots, the host included. A private game always has one.</summary>
    public int MaxPlayers { get; set; } = 8;

    /// <summary>The UDP port an unlisted or public game listens on.</summary>
    public ushort Port { get; set; } = ProtocolInfo.DefaultPort;

    /// <summary>A copy, so a screen can edit one without changing the game's until the player confirms.</summary>
    public HostingOptions Clone() => (HostingOptions)MemberwiseClone();
}

/// <summary>
/// The client application: window, renderer, interface and the main loop. The main thread polls input, builds the
/// interface and draws; simulation runs on the session's own threads and reaches this one only as snapshots.
/// </summary>
internal sealed class App : IDisposable
{
    /// <summary>
    /// Scripted fixtures that need other owned hulls (fleet jumps, the command view's coverage of a pair, the fleet's
    /// course menu, the exhaust-on-shield pair, the hurt fleet and the target panel) get two copies of the ship
    /// beside it, since the shipped content gives a player one ship and no fleet.
    /// </summary>
    private static int ScriptedEscorts(AppOptions options) =>
        options.OpenView is "jump-fleet" or "jump-fleet-ahead" or "map-ftl" or "command-fog-pair" or "command-fog-far"
            or "command-menu-fleet" or "exhaust-shield" or "exhaust-shield-cold"
        || options.HurtFleetSeconds is not null && !options.HurtFleetTank && !options.HurtFleetCargo && !options.CutHull && options.CutPart < 0
        || options.TargetNearest ? 2 : 0;

    public const string VersionLabel = "PROSPECT 0.1.0";

    /// <summary>The window title of a capture or benchmark run, which a compositor rule can match to hide it.</summary>
    public const string ScriptedWindowTitle = "PROSPECT capture";

    /// <summary>
    /// The Wayland app id and X11 class of a capture or benchmark run. Agent windows begin with <c>agent.</c>, which
    /// the developer's compositor routes to a hidden workspace.
    /// </summary>
    public const string ScriptedAppId = "agent.prospect";
    private const float BenchWarmupSeconds = 2f;
    private static readonly float4 ClearColor = new(0.0196f, 0.0275f, 0.0392f, 1f);

    private readonly AppOptions _options;
    private readonly GlfwWindow _window;
    private readonly GraphicsDevice _gpu;
    private readonly Swapchain _swapchain;
    private readonly FrameRenderer _renderer;
    private readonly UiContext _ui;
    private readonly ScreenHost _screens;
    private readonly SceneRenderer _scene;
    private readonly Texture2D _galaxyImage;
    private readonly Texture2D _partPreviewTexture;
    private long _lastFrameTimestamp;
    private bool _viewOpened;
    private bool _partsOpened;

    // Capture only: lays out the part sheet or reads the part design, and shows it at the flown hull.
    private void ShowParts()
    {
        try
        {
            var catalog = PartShowcase.LoadCatalog();
            var look = ShipPartLook.Current;
            PartShowcase showcase;
            if (_options.PartShip is { } file)
            {
                if (!Prospect.Game.World.PartBytes.TryJson(catalog, File.ReadAllBytes(file), out var tree, out var error))
                {
                    Console.WriteLine($"part-ship: {file}: {error}");
                    return;
                }
                showcase = PartShowcase.Ship(catalog, look, tree!, Path.GetFileName(file));
                showcase.Preview(tree!, _options.Preview);
            }
            else
                showcase = PartShowcase.Sheet(catalog, look, _options.PartClass, roleFilter: _options.PartRole);
            World.ShowParts(showcase, World.OwnPosition);
            Console.WriteLine($"{showcase.Description}; reach {showcase.Radius:F1} m");
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Console.WriteLine($"part showcase: {e.Message}");
        }
    }
    private bool _laserCameraOn;

    // A capture of the New ship dialog first leaves the pod in the drone, then opens the dialog once it flies it.
    private string? _newShipView;
    private bool _editDroneView;
    private bool _tipsSampled;
    private bool _noticesSampled;
    private bool _mapClosed;
    private bool _scanCancelled;
    private bool _moduleRan;
    private uint _moduleSerialSeen;
    private int _moduleScansDone;
    private readonly CatalogueMeshes _catalogueMeshes;

    /// <summary>Whether the acquired catalogue can be drawn safely.</summary>
    public bool MeshesReady { get; private set; }

    /// <summary>A preparation failure shown instead of entering the world.</summary>
    public string? MeshError => _catalogueMeshes.Error;
    private readonly ScreenshotJob _screenshotJob = new();
    private int2 _framebufferSize;
    private int2 _windowedSize;
    private bool _swapchainDirty;
    private bool _targetsDirty;
    private bool _quit;
    private long _frameStart;
    private readonly SessionPump _pump;
    private readonly Func<int2> _pollFrame;
    private bool _vsync;

    private readonly PointerRouter _pointer;
    private ulong _acceptedInvitation;
    private float _sinceSplash = -1f;
    private long _splashFinishedAt;
    private bool _captureRequested;
    private int _capturesTaken;
    private Benchmark? _benchmark;
    private int2 _benchmarkSize;
    private int _benchmarkResizes;
    private PopulatedMeasurement? _populated;
    private readonly RtsCapture? _rts;
    private bool _benchmarkEditRequested, _benchmarkRepairRequested;

    /// <summary>Whether a run with <c>--jettison</c> has seen the released container loose in space; its report needs it.</summary>
    private bool _benchmarkSawFreeContainer;
    private int _skyBakesAtStart, _skyStarSetsAtStart;
    private bool _skySawTransit, _skyArrived;
    private float _skyArrivalAway = float.PositiveInfinity;

    // The run time at which a scripted diagnostic run reached its own end (all captures saved, or the benchmark
    // finished), or null before that. Closing the session afterwards takes more frames, which are not measured.
    private float? _diagnosticEnd;

    public App(AppOptions options)
    {
        _options = options;
        if (options.RtsScript is { } script) { _rts = new RtsCapture(script); options.CaptureCount = _rts.Count; }
        if (options.VisualBenchmark is not null) _populated = new PopulatedMeasurement();
        Settings = ClientSettings.Load();
        Jobs = new JobSystem(options.Workers ?? Math.Clamp(Environment.ProcessorCount - 3, 1, 16), "Job");

        _catalogueMeshes = new CatalogueMeshes(Jobs);
        // A scripted run that flies a ship of parts takes the example its view is about: the one with a rack for the
        // cargo views, the one that mines for the laser, ore and action group views, the one with a drone bay and
        // scanners for the drone and module views (a fetch too: it has a rack and a beam), else the plain one. A run
        // that builds a ship and gives its lasers groups (--part-groups) builds the one that mines.
        Content = !options.PartFly
            ? options.PartGroups is null ? GameContent.Load() : GameContent.Load(AppPaths.Content(), GameContent.MiningShipKey)
            : GameContent.Load(AppPaths.Content(), options.OpenView switch
            {
                "cargo" when options.DroneFetchSeconds is not null || options.DroneAutoPickupSeconds is not null => GameContent.SurveyShipKey,
                "drones" or "drone-scan" or "modules" or "gas" or "module-command" or "locator-popup" => GameContent.SurveyShipKey,
                _ when options.ModuleRun is not null => GameContent.SurveyShipKey,
                "cargo" or "cargo-window" => GameContent.CargoShipKey,
                "laser" or "laser-command" or "ore" or "action-groups" or "action-groups-popup" => GameContent.MiningShipKey,
                _ => GameContent.PartShipKey,
            });
        // A capture can set the advanced locator's filter from the command line; it is still the client's own
        // preference, so it goes where the popup writes it.
        ApplyLocatorFilterOptions(options);
        if (options.VisualBenchmark is { } scenario) Content = scenario.PrepareContent(Content);
        // One part catalogue for the workshop, the capture sheets and part ships in flight: the content's own.
        PartShowcase.Share(Content.Parts);
        NewGameSettings = Content.SettingCatalog.Build(null, options.WorldSettingArgs, message => Logs.App.Warning(message));
        NewGameHosting = options.Hosting.Clone();
        if (options.JoinHost is null)
        {
            // A host's password becomes the next game's, where a hosting screen can change it; a joiner's is
            // handed to the one session it is for, in SplashFinished.
            if (options.Password is not null)
                NewGameHosting.Password = options.Password;
            options.Password = null;
        }

        // Saved worlds live under the user's data folder. A scripted run has none unless it is given a folder of
        // its own, so captures and benchmarks are reproducible and never touch the player's saves.
        var scriptedRun = options.BenchSeconds > 0 || options.CapturePath is not null;
        var worldsRoot = options.WorldsRoot ?? (scriptedRun ? null : AppPaths.UserData("worlds"));
        Worlds = new WorldShelf(worldsRoot is null ? null : new WorldLibrary(worldsRoot), SaveCompatibility.Of(Content));
        Worlds.Refresh();

        // Saved designs sit beside the settings, in the user's config folder. A scripted run has none unless it is
        // given a folder of its own, for the same reason as the worlds.
        var designsRoot = options.DesignsRoot ?? (scriptedRun ? null : AppPaths.UserConfig("designs"));
        Designs = new DesignShelf(designsRoot is null ? null : new DesignStore(designsRoot, Content));

        // Nothing is fetched until a screen asks: making the browser opens no connection.
        Listing = ListingConfig.Resolve(options.Listing);
        AccountAuthority = options.AccountAuthority is null ? Listing : ListingConfig.Resolve(options.AccountAuthority);
        Browser = new ServerBrowser(Listing);

        // One account for the life of the game, so joining and leaving games keeps the sign-in. A scripted run
        // never opens a browser; nothing is asked of the service until the player signs in.
        var scripted = options.BenchSeconds > 0 || options.CapturePath is not null;
        Accounts = options.AccountSample is { } accountSample
            ? ScreenHost.AccountSample(accountSample)
            : new AccountClient(AccountAuthority, scripted ? static _ => false : BrowserLauncher.Open);

        // Decode the logo, parse the bindings, compile the shaders and build the meshes on workers while the
        // window and the GPU come up on this thread.
        var logoJob = new DecodeImageJob(AppPaths.Asset("branding", "brutal-logo-white.png"));
        var bindingsJob = new LoadBindingsJob(AppPaths.Content("input", "bindings.json"));
        Jobs.Schedule(logoJob, 4);
        Jobs.Schedule(bindingsJob);

        var shaderJobs = new List<ShaderJob>();
        foreach (var file in Directory.GetFiles(AppPaths.Asset("shaders")))
        {
            if (Path.GetExtension(file) is ".vert" or ".frag")
                shaderJobs.Add(new ShaderJob(Path.GetFileName(file)));
        }

        var meshJobs = new MeshJob?[WorldView.MeshCount()];

        for (var shape = 0; shape < Galaxy.AsteroidShapes; shape++)
        {
            var index = shape;
            for (var detail = 0; detail < WorldView.AsteroidDetail.Length; detail++)
            {
                var subdivisions = WorldView.AsteroidDetail[detail];
                meshJobs[WorldView.AsteroidMesh(shape, detail)] = new MeshJob(() => MeshBuilder.Asteroid(index, subdivisions));
            }
        }

        var galaxyJob = new GalaxyImageJob(Content.Galaxy.Shape);
        Jobs.Schedule(galaxyJob, 20);
        var partPreviewJob = new PartPreviewJob();
        Jobs.Schedule(partPreviewJob, 20);
        for (var shape = 0; shape <= (int)BlockShape.WedgeZMinusMinus; shape++)
        {
            var block = (BlockShape)shape;
            meshJobs[WorldView.BlockMesh(block)] = new MeshJob(() => MeshBuilder.Primitive(block));
        }
        foreach (var job in shaderJobs)
            Jobs.Schedule(job, 6);
        foreach (var job in meshJobs)
            if (job is not null)
                Jobs.Schedule(job, 3);
        Jobs.Pump();

        if (!Glfw.Init())
        {
            var code = Glfw.GetError(out var message);
            throw new InvalidOperationException($"Failed to initialize GLFW: {code}, {message}");
        }

        // Scripted runs never wait for the display: with the monitor asleep the compositor stops asking for
        // frames, and a run that presents in step with it would hang instead of taking its screenshot.
        _vsync = options.BenchSeconds <= 0 && options.CapturePath is null && Settings.VSync;
        _windowedSize = options.WindowSize ?? new int2(Settings.WindowWidth, Settings.WindowHeight);
        Glfw.WindowHint(GlfwWindowHint.ClientApi, Glfw.Constants.GLFW_NO_API);
        // A scripted run carries its own app id, class and title so the developer's compositor can keep it off
        // their screen (see "Checking the client without a person at the screen" in AGENTS.md). The hints must be
        // set before the window first maps; a rule cannot match a name given afterwards.
        var appId = scripted ? ScriptedAppId : "prospect";
        Glfw.PInvoke.WindowHintString(Glfw.Constants.GLFW_WAYLAND_APP_ID, appId);
        Glfw.PInvoke.WindowHintString(Glfw.Constants.GLFW_X11_CLASS_NAME, appId);
        _window = Glfw.CreateWindow(new GlfwWindow.CreateInfo { Title = scripted ? ScriptedWindowTitle : "PROSPECT", Size = _windowedSize });
        // BRUTAL's refresh handler reads every window property back from GLFW, the title too, and marshalling the
        // title makes a new string each time the compositor asks for a redraw (an expose, a resize, a change of
        // focus). The game draws every frame anyway, and size, position, focus and closing have callbacks of their
        // own, so the window takes no refresh callback at all.
        Glfw.PInvoke.SetWindowRefreshCallback(_window, null!);
        _window.SetSizeLimits(new int2(960, 540), new int2(-1, -1));
        if (Settings.Fullscreen && options.WindowSize is null)
            EnterFullscreen();

        _gpu = new GraphicsDevice(_window, options.Validation);
        _framebufferSize = _window.FramebufferSize;
        if (options.GasView is not null || options.GasFixture > 0) Logs.App.Info($"Gas capture {options.GasView}, fixture {options.GasFixture}: framebuffer {_framebufferSize.X}x{_framebufferSize.Y}");
        _swapchain = new Swapchain(_gpu, _framebufferSize, _vsync);
        _renderer = new FrameRenderer(_gpu, _swapchain);
        Devices = new InputDevices(_window) { Muted = options.BenchSeconds > 0 || options.CapturePath is not null };
        _ui = new UiContext(_window, Devices, _gpu, _swapchain, Settings.UiScale);
        // Input events reach GLFW and Dear ImGui functions nothing else calls (the pointer leaving the window, a
        // change of focus), and the first resize is the first time a render target is freed through the memory
        // allocator; bound now, their first call costs the frame loop nothing. See NativeBindings.
        var prelinked = NativeBindings.Prelink(typeof(Glfw).Assembly, typeof(ImGui).Assembly, typeof(VkDevice).Assembly, typeof(VmaAllocation).Assembly);
        Logs.App.Debug($"Bound {prelinked} native imports of GLFW, Dear ImGui, Vulkan and its memory allocator ahead of use");
        GpuLabel = _gpu.DeviceName.ToUpperInvariant();

        Jobs.CompleteAll();
        Actions = bindingsJob.Result!;
        // The player's remaps sit on top of the shipped bindings and are applied before anything reads them.
        Actions.ApplyOverrides(Settings.ControlOverrides);
        _pointer = new PointerRouter(Devices, Actions, _ui);
        BrutalLogo = Texture2D.FromRgba(_gpu, logoJob.Width, logoJob.Height, logoJob.Pixels);
        BrutalLogoRef = _ui.Register(BrutalLogo);
        _galaxyImage = Texture2D.FromRgba(_gpu, GalaxyImage.Size, GalaxyImage.Size, galaxyJob.Pixels);
        GalaxyImageRef = _ui.Register(_galaxyImage);
        var partAtlas = partPreviewJob.Atlas!;
        _partPreviewTexture = Texture2D.FromRgba(_gpu, partAtlas.Width, partAtlas.Height, partAtlas.Pixels);
        PartPreviews = new PartPreviewSheet(partAtlas.Entries, _ui.Register(_partPreviewTexture));

        var shaders = new Dictionary<string, byte[]>();
        foreach (var job in shaderJobs)
            shaders[job.FileName] = job.Result!;
        var meshes = new MeshData[meshJobs.Length];
        var emptyShipSlot = new MeshData();
        for (var i = 0; i < meshes.Length; i++)
            meshes[i] = meshJobs[i]?.Result ?? emptyShipSlot;
        _scene = new SceneRenderer(_gpu, _swapchain, shaders, meshes, _options.GasFixture > 0);
        World = new WorldView(Devices, Actions, Settings, Jobs, _scene, Content.Designs, Content.Blocks.Limits.MaxMounts);
        if (Devices.Muted && _options.OpenView == "exhaust-rock") World.ExhaustRock = new ExhaustRockCapture(Content, _options.ExhaustKind);

        _screens = new ScreenHost(this, _ui);
        _pump = new SessionPump(Lifecycle, Worlds, scriptedRun, () => _screens.Show(Screen.Session));
        _pollFrame = PollFrame;
        if (options.BrowserSample != BrowserSample.None)
            _screens.UseBrowserSample(options.BrowserSample);
        if (options.BenchSeconds > 0)
            _benchmark = new Benchmark(options.BenchSeconds, options.BenchResizes, options.ModuleRepeat ? Benchmark.ModuleScansRequired : 0, options.BenchNoFpsTarget, options.SkyBench);
    }

    public ClientSettings Settings { get; }
    public GameContent Content { get; }

    /// <summary>The fuel a scripted run calls out (<c>--fuel-callout</c>), or none.</summary>
    public Prospect.Game.World.FuelKind ScriptedFuelCallout => _options.FuelCallout;

    /// <summary>The fuel whose details a scripted run shows (<c>--fuel-tip</c>), or none.</summary>
    public Prospect.Game.World.FuelKind ScriptedFuelTip => _options.FuelTip;

    /// <summary>The heat details a scripted run shows (<c>--heat-tip</c>): zero for boost heat, 1 to 10 for that action group's cell, or null.</summary>
    public int? ScriptedHeatTip => _options.HeatTip;

    /// <summary>True when a scripted run asked for tips; a capture or benchmark shows none otherwise.</summary>
    public bool TipsInScriptedRuns => _options.TipsSample is not null;

    /// <summary>True when a scripted run asked for notices (<c>--notices-sample</c>); a capture or benchmark shows none otherwise.</summary>
    public bool NoticesInScriptedRuns => _options.NoticesSample is not null;

    /// <summary>
    /// The world settings the next local game starts with: the content's defaults with whatever <c>--set</c>
    /// changed. A screen that lets the player choose them reads and writes this, or passes its own to
    /// <see cref="StartLocalGame(in WorldSettings)"/>. What each setting is called and may be set to is in
    /// <see cref="GameContent.SettingCatalog"/>.
    /// </summary>
    public WorldSettings NewGameSettings { get; set; }

    /// <summary>
    /// How the next local game is hosted: private unless <c>--host</c> said otherwise. A screen that lets the
    /// player host a game reads and writes this, or passes its own to
    /// <see cref="StartLocalGame(in WorldSettings, HostingOptions, out string)"/>.
    /// </summary>
    public HostingOptions NewGameHosting { get; set; }

    /// <summary>The listing server in use, or null when it is turned off.</summary>
    public ListingConfig? Listing { get; }

    /// <summary>Account service configuration, separate from game advertisement.</summary>
    public ListingConfig? AccountAuthority { get; }

    /// <summary>
    /// The list of public games for a server browser. <see cref="ServerBrowser.Refresh"/> starts a fetch and
    /// returns at once; <see cref="ServerBrowser.State"/> and <see cref="ServerBrowser.List"/> are read every
    /// frame without waiting. Join an entry with <see cref="JoinGame(ListedGame, string?, out string)"/>.
    /// </summary>
    public ServerBrowser Browser { get; }

    /// <summary>
    /// The player's account and friends at the account service. Lives as long as the game; its token stays in
    /// memory and never reaches a game server. Read <see cref="AccountClient.View"/> every frame without waiting.
    /// </summary>
    public AccountClient Accounts { get; }
    public WorldView World { get; }
    public JobSystem Jobs { get; }
    public InputDevices Devices { get; }
    public ActionMap Actions { get; }
    public FrameStats Stats { get; } = new();

    /// <summary>Frames in space that left the 3D world undrawn because the interface hid all of it; see <see cref="WorldCover"/>.</summary>
    public int WorldFramesSkipped { get; private set; }
    public Texture2D BrutalLogo { get; }
    public ImTextureRef BrutalLogoRef { get; }

    /// <summary>The galaxy seen from above, the backdrop of the galaxy map.</summary>
    public ImTextureRef GalaxyImageRef { get; }

    /// <summary>The part workshop's rasterised thumbnail atlas, built once on a worker at startup.</summary>
    public PartPreviewSheet? PartPreviews { get; }
    public string GpuLabel { get; }
    /// <summary>
    /// The session the frame reads, or null. A session that is closing, saving or being opened is never this:
    /// see <see cref="Lifecycle"/>.
    /// </summary>
    public GameSession? Session => Lifecycle.Session;

    /// <summary>Opens, closes and replaces the play session, off the frame; every way a session ends goes through it.</summary>
    public SessionLifecycle Lifecycle { get; } = new();

    /// <summary>The saved worlds, read off the frame, for Continue and Load World.</summary>
    public WorldShelf Worlds { get; }

    /// <summary>The player's saved ship designs, read and written off the frame, for the editor's Save and Load.</summary>
    public DesignShelf Designs { get; }

    /// <summary>True when saved worlds are on in this run: a private game is then a saved world.</summary>
    public bool SavesWorlds => Worlds.Library is not null;
    public bool ShowPerformance { get; private set; }

    /// <summary>True while the pointer is hidden and steers the view; the interface then cannot be pointed at.</summary>
    public bool PointerCaptured => _pointer.Captured;

    /// <summary>
    /// True while the pilot holds the release key (Shift by default) and the pointer is shown: the heads-up display
    /// may then be pointed at.
    /// </summary>
    public bool PointerReleased => _pointer.ReleaseHeld && !_pointer.Captured;

    /// <summary>Process exit code: non-zero when a benchmark missed its targets.</summary>
    public int ExitCode { get; private set; }

    /// <summary>Starts a local game with <see cref="NewGameSettings"/>, hosted as <see cref="NewGameHosting"/> says.</summary>
    public void StartLocalGame() => StartLocalGame(NewGameSettings);

    /// <summary>
    /// Starts a local game in a world with the given settings, which also become the next game's, hosted as
    /// <see cref="NewGameHosting"/> says. A game that cannot be hosted is logged and not started.
    /// </summary>
    public void StartLocalGame(in WorldSettings settings)
    {
        if (!StartLocalGame(settings, NewGameHosting, out var error))
        {
            Logs.App.Error(error);
            Console.Error.WriteLine(error);
        }
    }

    /// <summary>
    /// Starts a local game in a world with the given settings, hosted as <paramref name="hosting"/> says; both
    /// also become the next game's. A private game is a new saved world when saved worlds are on: created with
    /// its name, seed, settings and spawn sector, and saved automatically from then on. An unlisted or public one
    /// is the same server with a UDP listener, which other players join by address; it is not saved, since a
    /// saved world cannot yet tell one remote player from another. Hosting for others needs a Discord sign-in
    /// (<see cref="NetworkPlay"/>): without one this returns false and the session that runs is left running.
    /// Otherwise the session that runs is closed (and saved) and the new one is opened off the frame; a failure
    /// there opens the New Game screen with the reason.
    /// </summary>
    public bool StartLocalGame(in WorldSettings settings, HostingOptions hosting, out string error)
    {
        NewGameSettings = Content.SettingCatalog.Sanitize(settings);
        NewGameHosting = hosting.Clone();

        var hosted = hosting.Visibility != ServerVisibility.Private;
        var saved = !hosted && Worlds.Library is not null;
        var raw = hosting.Name.Trim().Length > 0 ? hosting.Name : hosted ? $"{Settings.PlayerName}'s game" : saved ? "New world" : "Local game";
        if (!ServerNames.TryNormalize(raw, out var name))
        {
            error = $"A name is 1 to {ServerNames.MaxLength} characters.";
            return false;
        }

        if (hosting.Visibility == ServerVisibility.Public && Listing is null)
            Logs.App.Warning("The game is public but the listing server is turned off: it will not show in any server browser");

        var player = Settings.PlayerName;
        var chosen = NewGameSettings;
        var spawn = _options.SpawnSector;
        Func<CancellationToken, SessionStart> open;
        if (saved)
        {
            var library = Worlds.Library!;
            var autosave = Settings.AutosaveSeconds;
            var fault = _options.SaveFault;
            var firstShip = ScriptedFirstShip;
            open = cancel => LocalWorlds.Create(library, Content, name, chosen, spawn, autosave, player, cancel, fault, AccountAuthority, firstShip);
        }
        else
        {
            // Diagnostic scenes only ever run here, unsaved: Program refuses them with saved-world options.
            var config = new ServerConfig
            {
                Name = name,
                MaxPlayers = hosted ? Math.Clamp(hosting.MaxPlayers, 1, 256) : 1,
                Settings = chosen,
                GalaxySeed = _options.RtsSeed ?? new ServerConfig().GalaxySeed,
                VisualBenchmark = _options.VisualBenchmark,
                ScriptedShieldBreakSeconds = _options.BreakShieldSeconds,
                ScriptedRamSpeed = _options.RamSpeed,
                ScriptedCoastSpeed = _options.CoastSpeed,
                ScriptedColdCloud = _options.ColdCloud,
                // The drone scan and laser captures only need the hull put above the rock: the scrape's placement, with no scraping.
                ScriptedRockScrapeRadius = Devices.Muted && _options.OpenView is "rock-scrape" or "drone-scan" or "laser" or "laser-command" or "ore" ? _options.RockScrapeRadius : null,
                ScriptedRockScrapeStandoff = _options.RockScrapeStandoff,
                ScriptedRockScrapeRest = Devices.Muted && _options.OpenView == "rock-scrape" ? _options.RockScrapeRest : null,
                ScriptedExhaustShield = Devices.Muted ? _options.OpenView switch { "exhaust-shield" => 1, "exhaust-shield-cold" => 2, _ => 0 } : 0,
                ScriptedEscorts = Devices.Muted && !hosted ? ScriptedEscorts(_options) : 0,
                // A game gives the starting ship of parts; a scripted run may ask for an example ship or the Prospector.
                // Its escorts are copies of whatever it flies, so a fleet order is seen on ships of the same design.
                FirstShip = hosted ? FirstShipChoice.Starter : ScriptedFirstShip,
                ScriptedEscortsAsFirstShip = Devices.Muted && !hosted,
                ScriptedFleetHurtSeconds = _options.HurtFleetSeconds,
                ScriptedFillBinsSeconds = _options.FillBinsSeconds,
                ScriptedFillBinsOther = _options.FillBinsOther,
                ScriptedFleetHurtBroken = _options.HurtFleetBroken,
                ScriptedFleetHurtTank = _options.HurtFleetTank,
                ScriptedFleetHurtCargo = _options.HurtFleetCargo,
                ScriptedCutHull = _options.CutHull,
                ScriptedCutPart = _options.CutPart,
                SpawnSector = spawn,
                ChartedRadius = _options.ChartedRadius,
                Visibility = hosting.Visibility,
                Password = hosted && hosting.Password.Length > 0 ? hosting.Password : null,
                Port = hosting.Port,
                Listing = Listing,
                AllowDebugFill = hosting.Visibility == ServerVisibility.Private,
            };
            open = _ => new SessionStart(GameSession.StartLocal(config, Content, player), "");
        }

        return NetworkPlay.TryEnter(Accounts, hosted, true, () => Lifecycle.Enter(name, null, open, failed => _screens.OpenNewGame(failed)), out error);
    }

    /// <summary>
    /// The ship a new owner is given in a game this client starts: the starting ship of parts, or for a scripted run
    /// the ship its view asks for (<see cref="AppOptions.ScriptedShip"/>), in an unsaved game and in a saved world alike.
    /// </summary>
    private FirstShipChoice ScriptedFirstShip => Devices.Muted ? _options.ScriptedShip : FirstShipChoice.Starter;

    /// <summary>
    /// Continues the world played last. Which one that is is read off the frame; a world that is no longer
    /// there is reported, never made again. A failure shows on the main menu.
    /// </summary>
    public void ContinueWorld()
    {
        if (Worlds.Library is not { } library)
            return;
        var title = Worlds.LastWorld?.Name ?? "Last world";
        var player = Settings.PlayerName;
        var autosave = Settings.AutosaveSeconds;
        var firstShip = ScriptedFirstShip;
        Lifecycle.Enter(
            title,
            Worlds.List.LastWorld,
            cancel => LocalWorlds.Continue(library, Content, autosave, player, cancel, _options.SaveFault, AccountAuthority, firstShip),
            failed => _screens.ShowMenuError(failed)
        );
    }

    /// <summary>Opens a saved world from the list. A failure shows on the Load World screen.</summary>
    public void LoadWorld(WorldEntry world)
    {
        if (Worlds.Library is not { } library)
            return;
        var player = Settings.PlayerName;
        var autosave = Settings.AutosaveSeconds;
        var folder = world.FolderId;
        var firstShip = ScriptedFirstShip;
        Lifecycle.Enter(world.Name, folder, cancel => LocalWorlds.Open(library, Content, folder, autosave, player, cancel, _options.SaveFault, AccountAuthority, firstShip), failed => _screens.ShowLoadError(failed));
    }

    /// <summary>Joins a server by address, without a password.</summary>
    public bool JoinGame(string host, ushort port, out string error) => JoinGame(host, port, null, out error);

    /// <summary>
    /// Joins a server by address. <paramref name="password"/> is null or empty for none. A server that has a
    /// password and is not given one ends the session with <see cref="SessionEndReason.PasswordRequired"/>; a
    /// wrong one ends it with <see cref="SessionEndReason.WrongPassword"/>, and too many wrong ones with
    /// <see cref="SessionEndReason.TooManyAttempts"/>. A screen that sees one of these asks the player and
    /// calls <see cref="RejoinWithPassword"/>. Joining needs a Discord sign-in (<see cref="NetworkPlay"/>); a
    /// refused join, or an unusable password, leaves the session that runs as it was.
    /// </summary>
    public bool JoinGame(string host, ushort port, string? password, out string error)
    {
        if (!CheckPassword(ref password, out error))
            return false;
        var player = Settings.PlayerName;
        return NetworkPlay.TryEnter(
            Accounts,
            true,
            false,
            () => Lifecycle.Enter($"{host}:{port}", null, _ => new SessionStart(GameSession.Join(host, port, Content, player, password), ""), failed => _screens.ShowJoinError(failed)),
            out error
        );
    }

    /// <summary>
    /// Joins a game the player picked in the server browser, with a password when the entry says it needs one.
    /// Nothing is sent to a listed game before this, and nothing at all without a Discord sign-in.
    /// </summary>
    public bool JoinGame(ListedGame game, string? password, out string error)
    {
        if (!CheckPassword(ref password, out error))
            return false;
        var player = Settings.PlayerName;
        return NetworkPlay.TryEnter(
            Accounts,
            true,
            false,
            () => Lifecycle.Enter(game.Name, null, _ => new SessionStart(GameSession.Join(game, Content, player, password), ""), failed => _screens.ShowJoinError(failed)),
            out error
        );
    }

    /// <summary>
    /// Joins the server of the current remote session again, this time with a password: for the moment that
    /// session has ended because the server wants one or the one given was wrong.
    /// </summary>
    public bool RejoinWithPassword(string password, out string error)
    {
        if (Session is not { RemoteHost: { } host, RemotePort: var port })
        {
            error = "There is no server to join again.";
            return false;
        }

        return JoinGame(host, port, password, out error);
    }

    private static bool CheckPassword(ref string? password, out string error)
    {
        error = "";
        if (string.IsNullOrEmpty(password))
        {
            password = null;
            return true;
        }

        if (Passwords.IsUsable(password))
            return true;
        error = $"A password is 1 to {Passwords.MaxChars} characters.";
        return false;
    }

    /// <summary>
    /// Leaves the session: a local world is frozen and saved before the client lets go, and the session is
    /// disposed off the frame. The menu shows how that goes. Cancels a session that is still being opened.
    /// </summary>
    public void LeaveSession()
    {
        Lifecycle.Leave();
        _screens.Show(Screen.MainMenu);
    }

    /// <summary>Asks the game to end: the session is closed and saved first, as by <see cref="LeaveSession"/>.</summary>
    public void Quit() => _quit = true;

    /// <summary>Applies vsync, fullscreen and interface-scale settings that changed, and saves them.</summary>
    public void ApplyVideoSettings()
    {
        if (_vsync != Settings.VSync && _benchmark is null)
        {
            _vsync = Settings.VSync;
            _swapchainDirty = true;
        }

        if (Settings.Fullscreen != _window.IsFullscreen)
        {
            if (Settings.Fullscreen)
                EnterFullscreen();
            else
                _window.SetWindowed(new int2(80, 80), _windowedSize);
        }

        _ui.SetUserScale(Settings.UiScale);
        Settings.Save();
    }

    /// <summary>Called once when the framework logo has finished showing.</summary>
    public void SplashFinished()
    {
        _sinceSplash = 0;
        _splashFinishedAt = Stopwatch.GetTimestamp();
        if (_benchmark is not null)
        {
            // The benchmark measures the game alone: never a listener, never the listing server.
            NewGameHosting = new HostingOptions();
            StartLocalGame();
        }
        else if (_options.StartLocalGame)
        {
            // A game that cannot be hosted (port busy, a name or password that cannot be used) opens the New
            // Game screen with the reason, where the player can change what is wrong.
            if (!StartLocalGame(NewGameSettings, NewGameHosting, out var error))
            {
                Logs.App.Error(error);
                _screens.OpenNewGame(error);
            }
        }
        else if (_options.ContinueWorld)
        {
            ContinueWorld();
        }
        else if (_options.JoinHost is { } host)
        {
            // Without a sign-in (and a sign-in never outlives the game) this opens the Join screen with the address
            // and password filled in, where the player signs in and presses Connect. Nothing joins by itself later.
            var password = _options.Password;
            _options.Password = null;
            if (!JoinGame(host, _options.JoinPort, password, out var error))
            {
                Logs.App.Error(error);
                _screens.OpenJoin(host, _options.JoinPort, password, error);
            }
        }
        else if (_options.StartScreen == Screen.Settings)
        {
            _screens.OpenSettings(Screen.MainMenu);
            if (_options.OpenView == "controls")
                _screens.PreviewSettingsControls(_options.ControlsSample, _options.ControlsSearch, _options.ControlsTab);
            if (_options.TipsSample == "reset")
                _screens.PreviewTipReset();
        }
        else if (_options.StartScreen == Screen.NewGame)
            _screens.OpenNewGame();
        else if (_options.StartScreen == Screen.LoadWorld)
        {
            _screens.OpenLoadWorld();
            _screens.PreviewDelete(_options.OpenView);
        }
        else
            _screens.Show(_options.StartScreen);
    }

    public void Run()
    {
        while (true)
        {
            // Closing the window, Quit and the end of a scripted run all close the session the same way: it is
            // saved, then released, and only then does the loop end. The window stays until then.
            //
            // The close button and Alt+F4 are one more way out of an open edit: with changes to lose they ask the
            // same question as the menu's Quit and the window stays open, so only Discard ends the game.
            if (_window.ShouldClose)
            {
                _window.ShouldClose = false;
                if (World.Workshop?.Close() == true)
                {
                    // The workshop asks its own question and quits through the screen.
                }
                else if (ScreenHost.CloseAsksFirst(World.Editor))
                    _screens.ExpectQuitOnDiscard();
                else
                    _quit = true;
            }

            // The session moves on whether or not there is anything to draw: a minimised window still saves,
            // closes, opens and quits. See SessionPump.
            var step = _pump.Next(ref _quit, _pollFrame);
            if (step == FrameStep.Exit)
                break;
            if (step == FrameStep.Skip)
            {
                // Minimised: nothing to draw into. Idle without spinning.
                Thread.Sleep(50);
                continue;
            }

            var frameStart = _frameStart;
            var framebuffer = _window.FramebufferSize;
            if (framebuffer != _framebufferSize || _renderer.NeedsRecreate || _swapchainDirty)
            {
                _renderer.Recreate(framebuffer, _vsync);
                _scene.Resize(_swapchain.Extent, _targetsDirty);
                _framebufferSize = framebuffer;
                _swapchainDirty = false;
                _targetsDirty = false;
                if (!_window.IsFullscreen)
                    _windowedSize = _window.Size;
            }

            // A sky run asks how long a job waits for a worker; it is sent just before the hand-out it will be part of.
            _benchmark?.Probe(Jobs, World.SkyWorking);
            Jobs.Pump();
            HandleGlobalActions();

            var dt = _lastFrameTimestamp == 0 ? 1f / 60f : Math.Min((float)Stopwatch.GetElapsedTime(_lastFrameTimestamp, frameStart).TotalSeconds, 0.1f);
            _lastFrameTimestamp = frameStart;

            // The world is drawn whenever the session has put the player's hull in space.
            var snapshot = Session?.Client.AcquireSnapshot();
            var designs = snapshot is { State: SessionState.Active } ? snapshot.Content.Designs : null;
            var prepared = _catalogueMeshes.Prepare(designs, designs is null ? -1 : snapshot!.Content.WorkDroneDesign);
            if (prepared is not null)
            {
                _scene.ReplaceShipMeshes(prepared);
                World.ShipMeshes = prepared;
                World.InstallPartHulls(designs!);
                _catalogueMeshes.Accept(designs!, prepared);
            }

            // A catalogue that grew during play keeps the world on screen: the meshes that are installed stay in
            // use while a worker prepares the longer catalogue, and hulls of the new designs are not drawn, nor
            // sent by the server, until this says they are installed. Only the first catalogue of a session is
            // waited for.
            var installed = _catalogueMeshes.Installed(designs);
            MeshesReady = installed > 0;
            World.InstalledDesigns = installed;
            if (designs is not null && Session is { } playing)
            {
                playing.Client.Input.ReportInstalledDesigns(installed);
                if (installed > 0 && installed < designs.Length && _catalogueMeshes.Error is not null)
                    playing.Client.Input.ReportDesignFailure(designs.Length);
            }

            var inSpace = MeshesReady && snapshot is { State: SessionState.Active, OwnHull: >= 0, Galaxy: not null };
            var focused = _window.IsFocused;

            // Whether the pointer is shown depends on what is open, the release key and focus; a frame in which
            // world input is merely blocked keeps it hidden. The router also starts the interface frame, so the
            // shortcuts and world below use this frame's pointer ownership. See PointerRouter.
            var pointerFrame = new PointerFrame
            {
                InSpace = inSpace,
                Focused = focused,
                SurfaceOpen = !_screens.WorldInputEnabled,
                CommandView = World.PointerView,
                InterfaceMode = _screens.InterfaceCameraDragAllowed,
            };
            _pointer.Update(pointerFrame);
            // Escape closes a tip before any other surface takes it.
            _screens.HandleTipShortcut(inSpace && focused);
            _screens.HandleControlsShortcut(inSpace && focused && !World.BuildingParts);
            _screens.HandleSocialShortcuts(inSpace && focused && !World.BuildingParts);
            _screens.HandleSectorInfoShortcut(inSpace && focused && !World.BuildingParts);
            // B and Escape for the ship editor, before flight reads the keys; the editor itself opens only when the
            // server allows it, inside the world's update.
            _screens.HandleEditorShortcut(inSpace && focused && !World.BuildingParts, snapshot, Session?.Client.Input);
            // A shortcut can open or close a surface after NewFrame; its cursor change belongs to this frame.
            pointerFrame.SurfaceOpen = !_screens.WorldInputEnabled;
            pointerFrame.InterfaceMode = _screens.InterfaceCameraDragAllowed;
            _pointer.RefreshCapture(pointerFrame);
            // A part card held for a drag keeps an interface item active, which claims the keyboard; the world still
            // takes that one press over, as the editor's palette hands it (WorldView.HoldsInterfacePress).
            var worldInput = inSpace && _screens.WorldInputEnabled && focused && !_screens.ControlsHandled && !_screens.SocialHandled
                && !_screens.EditorHandled && (!_ui.WantsKeyboardInput || World.HoldsInterfacePress);
            // Opening or closing an interface consumes its frame, including any simultaneous mouse click.
            worldInput &= !Actions.Pressed(Devices, InputAction.Pause, true)
                && !Actions.Pressed(Devices, InputAction.ToggleMap, true)
                && !Actions.Pressed(Devices, InputAction.ShipInfo, true);

            if (World.Workshop is { Shown: true } workshopInput)
                worldInput = inSpace && focused && workshopInput.InputEnabled(_ui.WantsTextInput, Actions, Devices);
            if (inSpace)
            {
                // Pixels for the GPU; the window size is the pointer's and the interface's space (points on Retina).
                var viewport = new float2(_swapchain.Extent.Width, _swapchain.Extent.Height);
                var windowSize = _window.Size;
                var screen = windowSize.X > 0 && windowSize.Y > 0 ? new float2(windowSize.X, windowSize.Y) : viewport;
                _pointer.BeginWorldMouse(worldInput);
                World.PointerOverPanel = _pointer.PointerOverWindow;
                // Only a real, focused window with a shown pointer hovers; a scripted run's pointer is muted.
                World.PointerShown = focused && !Devices.Muted && !_pointer.Captured;
                World.Update(snapshot!, Session!.Client.Input, dt, worldInput, viewport, screen, _pointer.PointerOverInterface);
                _pointer.EndWorldMouse();
                // The command key and taking control change the view inside the update; the pointer follows in
                // the same frame, quarantining whatever that poll still held.
                pointerFrame.CommandView = World.PointerView;
                _pointer.RefreshCapture(pointerFrame);
            }

            _screens.Draw(snapshot);
            // A menu opened during drawing releases the pointer before this frame is presented.
            if (!_screens.WorldInputEnabled)
                _pointer.SurfaceOpened();

            // The galaxy map hides the whole window behind an opaque backdrop: its frames skip the scene, gas, shields
            // and tone mapping, which are the frame's cost. Nothing else changes: the simulation, prediction and
            // sector streaming above ran, and the world's next draw starts from scratch (Render transitions every
            // target from undefined and queues nothing across frames).
            var drawWorld = WorldCover.Draws(inSpace, _screens.CoversWorld);
            if (inSpace && !drawWorld)
                WorldFramesSkipped++;
            var worldDrawn = false;
            if (_renderer.Begin(out var commands))
            {
                if (drawWorld)
                {
                    World.Draw(commands, _renderer.FrameIndex, snapshot!, _ui.Time);
                    worldDrawn = true;
                }
                _renderer.BeginPresentPass(ClearColor);
                if (drawWorld)
                    _scene.Present(commands, World.ExposureValue);
                _ui.Render(commands);
                _renderer.End();
            }
            else
            {
                _ui.Discard();
            }

            if (_renderer.TakeScreenshot(out var shot))
                StartScreenshotEncode(shot);

            Stats.EndFrame();
            Automate(MeshesReady ? snapshot : null, worldDrawn);

            if (!_vsync && Settings.FrameCap > 0 && _benchmark is null)
                PreciseSleep.Until(frameStart + Stopwatch.Frequency / Settings.FrameCap);
        }

        // Measurements end at the last frame of the diagnostic world, not after the session closed and saved. A
        // run that ended any other way reports an end just after its last frame, so a prefix is never complete.
        var measuredEnd = _diagnosticEnd ?? MathF.BitIncrement(_sinceSplash);
        if (_rts is not null && !_rts.Report(_gpu.ValidationEnabled, GraphicsDevice.ValidationErrorCount, measuredEnd, Volatile.Read(ref _screenshotJob.Saved), Volatile.Read(ref _screenshotJob.Failed)))
            ExitCode = 1;
        if (_populated is not null && !_populated.Report(_options.VisualBenchmark!, _gpu, _swapchain, measuredEnd))
            ExitCode = 1;
        if (!_window.IsFullscreen)
        {
            Settings.WindowWidth = _windowedSize.X;
            Settings.WindowHeight = _windowedSize.Y;
        }

        Settings.Save();
    }

    /// <summary>Starts a frame: the frame's clock, the statistics and the input. Returns the framebuffer's size.</summary>
    private int2 PollFrame()
    {
        _frameStart = Stopwatch.GetTimestamp();
        Stats.BeginFrame();
        Devices.BeginFrame();
        Glfw.PollEvents();
        Devices.PollGamepad();
        return _window.FramebufferSize;
    }

    public void Dispose()
    {
        Lifecycle.Dispose();
        Worlds.Wait();
        Browser.Dispose();
        Accounts.Dispose();
        Jobs.CompleteAll();
        _gpu.Device.WaitIdle();
        BrutalLogo.Dispose();
        _galaxyImage.Dispose();
        _partPreviewTexture.Dispose();
        _scene.Dispose();
        _ui.Dispose();
        _renderer.Dispose();
        _swapchain.Dispose();
        _gpu.Dispose();
        Jobs.Dispose();
        _window.Dispose();
        Glfw.Terminate();
    }

    private void HandleGlobalActions()
    {
        var keyboard = !_ui.WantsTextInput;
        if (Actions.Pressed(Devices, InputAction.TogglePerformance, keyboard))
            ShowPerformance = !ShowPerformance;

        if (Actions.Pressed(Devices, InputAction.ToggleFullscreen, keyboard))
        {
            Settings.Fullscreen = !_window.IsFullscreen;
            ApplyVideoSettings();
        }

        if (Actions.Pressed(Devices, InputAction.Screenshot, keyboard))
        {
            var directory = AppPaths.UserData("screenshots");
            AppPaths.CreatePrivateDirectory(directory);
            RequestScreenshot(Path.Combine(directory, $"prospect-{DateTime.Now:yyyyMMdd-HHmmss-fff}.png"));
        }
    }

    private void RequestScreenshot(string path)
    {
        if (_screenshotJob.Busy)
            return;
        _screenshotJob.Path = path;
        if (_options.GasFixture == GasShaderFixture.OverlayCheck)
            File.Delete(path + ".json");
        _renderer.RequestScreenshot();
    }

    private void StartScreenshotEncode(in Screenshot shot)
    {
        _screenshotJob.Busy = true;
        _screenshotJob.Shot = shot;
        _screenshotJob.Overlay = _options.GasFixture == GasShaderFixture.OverlayCheck;
        if (_screenshotJob.Overlay)
        {
            var mode = World.LastGasMode;
            _screenshotJob.CaptureIndex = _capturesTaken - 1;
            _screenshotJob.Deferred = mode.Deferred;
            _screenshotJob.HasGas = mode.HasGas;
            _screenshotJob.Shields = mode.Shields;
            _screenshotJob.Opening = World.GasOverlayOpening;
        }
        Jobs.Schedule(_screenshotJob, 8);
    }

    private void EnterFullscreen()
    {
        var monitor = Glfw.PrimaryMonitor;
        var mode = monitor.VideoMode;
        _window.SetFullscreen(monitor, new int2(mode.Width, mode.Height), mode.RefreshRate);
    }

    private bool _benchmarkSawChunk, _benchmarkSawBeam, _benchmarkSawChunkPull;
    private int _laserEditsSeen;
    private bool _dronesLaunched, _dronesRecalled, _benchmarkSawDrones, _dronesHome, _droneFetchSent, _benchmarkSawFetch, _droneAutoSent, _droneOresSent, _dronePopupRequested;

    /// <summary>
    /// Puts <c>--locator-diameter</c> and <c>--locator-ores</c> into this client's filter, for a capture of a filtered
    /// pulse. An ore named by an id this content does not have is named in a warning and left out.
    /// </summary>
    private void ApplyLocatorFilterOptions(AppOptions options)
    {
        if (options.LocatorMinMetres is not { } min && options.LocatorMaxMetres is not { } max && options.LocatorOres is null)
            return;
        var filter = Settings.LocatorFilter;
        if (options.LocatorMinMetres is not null || options.LocatorMaxMetres is not null)
            filter = new((ushort)(options.LocatorMinMetres ?? 0), (ushort)(options.LocatorMaxMetres ?? 0), filter.Ores);
        if (options.LocatorOres is { } ores && Content.Galaxy is { } galaxy)
        {
            if (ores is "all")
                filter = LocatorPopup.AllOres(galaxy, filter);
            else if (ores is "none")
                filter = LocatorPopup.NoOres(filter);
            else
            {
                var mask = 0u;
                foreach (var id in ores.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    var index = Array.FindIndex(galaxy.Resources, r => r.Id == id);
                    if (index < 0) Logs.App.Warning($"--locator-ores: no resource {id}");
                    else mask |= LocatorFilter.BitOf(index);
                }

                filter = filter with { Ores = mask };
            }
        }

        Settings.SetLocatorFilter(filter);
    }
    private int _dronesOut;

    /// <summary>
    /// Capture and bench only (<c>--open drones</c>): launches three drones from the flown hull's bays 1.5 s after the
    /// splash and calls them home at <see cref="AppOptions.DroneRecallSeconds"/>, through the same bridge calls as the
    /// keys, and keeps count of the drones seen out and whether the bays are full again.
    /// </summary>
    private void ScriptDrones(SessionSnapshot snapshot, Prospect.Game.World.GameContent content)
    {
        var own = snapshot.Hulls[snapshot.OwnHull].Id;
        if (!_dronesLaunched && _sinceSplash >= 1.5f && DroneUi.Present(snapshot.Bays, own))
        {
            _dronesLaunched = true;
            Session!.Client.Input.LaunchDrones(own, 3);
        }
        if (_dronesLaunched && !_dronesRecalled && _sinceSplash >= _options.DroneRecallSeconds)
        {
            _dronesRecalled = true;
            Session!.Client.Input.RecallDrones(own);
        }
        _dronesOut = 0;
        for (var i = 0; i < snapshot.HullCount; i++)
            if (snapshot.Hulls[i].Owner == snapshot.PlayerId && snapshot.Hulls[i].Design == content.WorkDroneDesign) _dronesOut++;
        _benchmarkSawDrones |= _dronesOut > 0;
        snapshot.Bays.Totals(out var stocked, out var outside, out _, out var capacity);
        _dronesHome = _dronesRecalled && outside == 0 && stocked == capacity && capacity > 0;
    }

    private bool _droneScanRequested, _droneScanStarted, _droneScanRecord;
    private float _droneScanReadyAt = -1f;
    private Prospect.Game.World.RockRef _droneScanRock;

    /// <summary>
    /// Capture and bench only (<c>--open drone-scan</c>): once the server has put the hull above its rock, targets that
    /// rock, asks for the scan the key would at 3 s, orders it when every drone
    /// is in place, and notes whether the result came back. All through the same bridge calls as the keys; the hologram
    /// turns itself on when a result arrives, as it does in play.
    /// </summary>
    private void ScriptDroneScan(SessionSnapshot snapshot)
    {
        var own = snapshot.Hulls[snapshot.OwnHull].Id;
        if (World.TargetRock is not { } rock)
        {
            if (_sinceSplash >= 2.5f)
                World.ScriptTargetRockNearHull(_options.RockScrapeStandoff + 5f);
            return;
        }

        if (!_droneScanRequested && _sinceSplash >= 3f && DroneUi.Present(snapshot.Bays, own))
        {
            _droneScanRequested = true;
            _droneScanRock = rock;
            Session!.Client.Input.RequestDroneScan(own, rock);
        }

        if (snapshot.Bays.ScanPhase != Prospect.Game.World.DroneScanPhase.Ready)
            _droneScanReadyAt = -1f;
        else if (_droneScanReadyAt < 0f)
            _droneScanReadyAt = _sinceSplash;
        if (_droneScanRequested && !_droneScanStarted && snapshot.Bays.ScanPhase == Prospect.Game.World.DroneScanPhase.Ready && _sinceSplash - _droneScanReadyAt >= _options.DroneScanHold)
        {
            _droneScanStarted = true;
            Session!.Client.Input.StartDroneScan(own);
        }

        var index = _droneScanRequested ? snapshot.DroneScans.Find(_droneScanRock) : -1;
        _droneScanRecord = index >= 0 && true;
    }

    /// <summary>Drives the scripted runs: a timed screenshot (<c>--capture</c>) and the benchmark (<c>--bench</c>).</summary>
    private void Automate(SessionSnapshot? snapshot, bool worldDrawn)
    {
        if (_sinceSplash < 0)
            return;
        // Wall-clock time, so scripted captures line up with the simulation whatever the frame pacing.
        _sinceSplash = (float)Stopwatch.GetElapsedTime(_splashFinishedAt).TotalSeconds;
        if (_options.JettisonSeconds is not null && World.FreeContainerCount > 0)
            _benchmarkSawFreeContainer = true;
        if (snapshot is not null && snapshot.Bays.Fetching > 0)
            _benchmarkSawFetch = true;

        // Nothing is sampled once the diagnostic run has ended: the frames that follow close the session.
        var measuring = _diagnosticEnd is null;
        if (_populated is not null && measuring && snapshot is { State: SessionState.Active })
            _populated.Record(_sinceSplash, Stats, snapshot, World, _scene, Session?.LocalServerStatus?.Loop.LastMs ?? 0, worldDrawn);
        if (_options.VisualBenchmark?.Activity == "repair" && measuring && snapshot is { OwnHull: >= 0 } && Session is not null)
        {
            if (!_benchmarkEditRequested && _sinceSplash > 2)
            {
                _benchmarkEditRequested = true;
                Session.Client.Input.RequestEdit(snapshot.Hulls[snapshot.OwnHull].Id);
            }
            if (!_benchmarkRepairRequested && _sinceSplash > 4 && snapshot.Editor.Phase == EditorPhase.Open)
            {
                _benchmarkRepairRequested = true;
                Session.Client.Input.RepairEdit(snapshot.Editor.Token);
            }
        }

        if (_options.CloseMapAt is { } closeMap && _viewOpened && !_mapClosed && _sinceSplash >= closeMap)
        {
            _mapClosed = true;
            _screens.CloseMap();
        }

        if (_options.CancelScanAt is { } cancelScan && _viewOpened && !_scanCancelled && _sinceSplash >= cancelScan)
        {
            _scanCancelled = true;
            Session?.Client.Input.CancelScan();
        }

        if (World.ConsumeCargoWindowReady())
            _screens.OpenCargoWindow(selectFirst: true);
        if (_options.OpenView == "drones" && _viewOpened && Session is not null && snapshot is { OwnHull: >= 0, Content: { } content })
            ScriptDrones(snapshot, content);
        if (_options.OpenView == "drone-scan" && _viewOpened && Session is not null && snapshot is { OwnHull: >= 0 })
            ScriptDroneScan(snapshot);
        if (_options.DroneFetchSeconds is { } fetchAt && !_droneFetchSent && _sinceSplash >= fetchAt && Session is not null
            && snapshot is { OwnHull: >= 0, FreeContainerCount: > 0 })
        {
            _droneFetchSent = true;
            Session.Client.Input.FetchContainer(snapshot.Hulls[snapshot.OwnHull].Id, snapshot.FreeContainers[0].Id);
        }
        if (_options.DroneAutoPickupSeconds is { } autoAt && !_droneAutoSent && _sinceSplash >= autoAt && Session is not null
            && snapshot is { OwnHull: >= 0 } && DroneUi.Present(snapshot.Bays, snapshot.Hulls[snapshot.OwnHull].Id))
        {
            _droneAutoSent = true;
            Session.Client.Input.SetDroneAutoPickup(snapshot.Hulls[snapshot.OwnHull].Id, true);
        }
        if (_options.DroneOresSeconds is { } oresAt && !_droneOresSent && _sinceSplash >= oresAt && Session is not null
            && snapshot is { OwnHull: >= 0 } && DroneUi.Present(snapshot.Bays, snapshot.Hulls[snapshot.OwnHull].Id))
        {
            _droneOresSent = true;
            Session.Client.Input.SetDroneSettings(snapshot.Hulls[snapshot.OwnHull].Id, snapshot.Bays.AutoPickup, true);
        }
        if (_options.DronePopup && !_dronePopupRequested && _viewOpened && _sinceSplash >= 1f)
        {
            _dronePopupRequested = true;
            _screens.RequestDronePopup();
        }
        if (_editDroneView && Session is not null && snapshot is { OwnHull: >= 0, OwnIsDrone: true })
        {
            // Capture only: the drone has stepped out of the pod, so edit it.
            _editDroneView = false;
            World.Editor.Request(snapshot.Hulls[snapshot.OwnHull], Session.Client.Input);
        }

        if (_newShipView is { } newShip && Session is not null && snapshot is { OwnHull: >= 0, OwnIsDrone: true })
        {
            _newShipView = null;
            if (_options.PartBuild)
                _screens.PreviewPartBuild(newShip, snapshot, Session.Client.Input, _options.PartCovers, _options.PartGroups);
            else
                _screens.PreviewNewShip(newShip, snapshot, Session.Client.Input);
        }

        if ((_options.PartSheet || _options.PartShip is not null) && !_partsOpened && Session is not null && Devices.Muted && _sinceSplash > 0.6f)
        {
            // Render-only: the ship rework's parts, in rows or assembled into a design, in place of hulls and rocks.
            _partsOpened = true;
            ShowParts();
        }

        // A ship built of parts is a design the server adds when it starts, so its hull is sent only once the client
        // has that design's models: its views wait for the hull, where the others open on the shipped ship at once.
        var partHullAwaited = _options.PartFly && World.Own.Id == 0;
        if (_options.OpenView is { } view && !_viewOpened && Session is not null && _sinceSplash > 0.6f && !partHullAwaited)
        {
            _viewOpened = true;
            if (_options.MapCell is { } mapCell && view != "galaxy")
                _screens.SetMapCell(mapCell);
            if (Devices.Muted && view.StartsWith("part-edit", StringComparison.Ordinal))
                _screens.OpenWorkshop(view, _options.PartCovers);
            else if (Devices.Muted && view is "exhaust-shield" or "exhaust-shield-cold")
            {
                ScriptedThrust.TryParse(view == "exhaust-shield-cold" ? "right" : "forward", out var exhaustThrust);
                _options.Thrust = exhaustThrust;
            }
            else if (view == "rock-interior" && Devices.Muted && World.Galaxy is { } interiorGalaxy)
            {
                // Render-only: a real rock of this world, cut open in front of the command camera.
                var cut = RockInteriorCapture.Find(interiorGalaxy, _options.RockInteriorSize, _options.RockInteriorResource);
                if (cut is null)
                    Console.WriteLine($"rock-interior: no {_options.RockInteriorSize} rock of {_options.RockInteriorResource ?? "any ore"} near home");
                else
                {
                    cut.Anchor = World.OwnPosition;
                    World.RockInterior = cut;
                    World.SetCommandCapturePose(cut.Anchor, cut.Radius * 2.9f, 0.4f, -0.3f);
                    Console.WriteLine($"rock-interior: rock {cut.Rock.Index} of sector {cut.Rock.Sector}");
                    foreach (var line in cut.Lines)
                        Console.WriteLine("rock-interior: " + System.Text.Encoding.UTF8.GetString(line));
                }
            }
            else if (view == "exhaust-rock" && World.ExhaustRock is { } exhaustRock)
            {
                exhaustRock.Anchor = World.OwnPosition;
                World.SetCommandCapturePose(exhaustRock.Anchor, 12f, 2.85f, -0.4f);
            }
            else if (view == "command")
            {
                World.SetMode(ViewMode.Command);
                World.SelectAllOwned();
            }
            else if (view == "command-fog")
            {
                // The command view pulled back far enough to show the sensor rings and the fog beyond them.
                World.SelectAllOwned();
                World.SetCommandCapturePose(World.OwnPosition, 14000f, 0.6f, -0.95f);
            }
            else if (view.StartsWith("command-fog-", StringComparison.Ordinal) && snapshot is { OwnHull: >= 0 })
            {
                // Coverage of the selected ships only: just the flown one, or it and the first other ship, which
                // jumps 6 km (linked with the flown ship) or 14 km (apart) along -x. The jump takes about 25 s.
                var from = snapshot.Hulls[snapshot.OwnHull].Position;
                var jump = view == "command-fog-far" ? 14000 : 6000;
                World.ClearSelection();
                World.AddToSelection(snapshot.Hulls[snapshot.OwnHull].Id);
                for (var i = 0; view != "command-fog-one" && i < snapshot.HullCount; i++)
                {
                    ref var hull = ref snapshot.Hulls[i];
                    if (hull.IsOwn || hull.Owner != snapshot.PlayerId)
                        continue;
                    World.AddToSelection(hull.Id);
                    Session.Client.Input.IssueFleetOrder(hull.Id, new HullOrder { Kind = OrderKind.Jump, Target = from + new Double3(-jump, 0, 0) });
                    break;
                }

                World.SetCommandCapturePose(World.OwnPosition + new Double3(view == "command-fog-one" ? 0 : -jump * 0.5, 0, 0), view == "command-fog-far" ? 26000f : 15000f, 0.6f, -0.95f);
            }
            else if (view.StartsWith("command-menu", StringComparison.Ordinal))
            {
                // The command view's right-click menu, opened by the harness since the pointer is muted: the ship
                // being flown (or with -fleet the others) selected, and a point 60 km ahead, 3 km or 450 km away.
                World.PrepareCourseMenuCapture(view, Session.Client.Input);
            }
            else if (view == "controls")
            {
                _screens.OpenControls();
                if (_options.ControlsSearch is not null || _options.ControlsTab is not null)
                    _screens.PreviewControlsSearch(_options.ControlsSearch ?? "", _options.ControlsTab);
            }
            else if (view == "edit" && snapshot is { OwnHull: >= 0 })
                World.Editor.Request(snapshot.Hulls[snapshot.OwnHull], Session.Client.Input);
            else if (view == "edit-drone")
            {
                // The editor on the escape drone: the part list shows drone parts only. Steps out first, then edits.
                _editDroneView = true;
                Session.Client.Input.RequestControl(0);
            }
            else if (view is "cargo" or "edit-cargo" && snapshot is { OwnHull: >= 0 })
            {
                World.Editor.Request(snapshot.Hulls[snapshot.OwnHull], Session.Client.Input);
                World.CaptureCargoWide = _options.CargoWide;
                World.CaptureCargoDistance = _options.Zoom is { } cargoZoom ? cargoZoom * 4f : null;
                World.ScriptedHover = _options.HoverContainer;
                World.ScriptCargoForCapture(view == "cargo");
                World.CaptureJettisonSeconds = _options.JettisonSeconds;
                World.CaptureCargoSpace = _options.HurtFleetCargo || _options.JettisonSeconds is not null;
            }
            else if (view == "drone-scan")
            {
                // Nothing to open: the pilot view is the capture, and ScriptDroneScan drives the scan.
            }
            else if (view is "laser" or "laser-command" or "ore")
            {
                // The pilot view: the server puts the hull over a rock, and the scripted group fires from --fire-at on.
                // A capture of the ore view may pin the Ship window on its ORE section, where the bins fill.
                if (view == "ore" && _options.OreWindow) _screens.OpenShipWindowOnOre();
                if (view == "ore" && _options.CargoTab is { } oreTab) _screens.OpenCargoWindowPinned(oreTab == "ore" ? CargoTab.Ore : CargoTab.Containers);
            }
            else if (view == "rock-scrape")
            {
                // The debug scrape through the real request: the server has put the hull above a rock by now.
                World.ScriptRockScrape(_options.RockScrapePasses);
            }
            else if (view is "edit-fill" or "edit-fill-done" && snapshot is { OwnHull: >= 0 })
            {
                // Debug fill: the editor with the pod's first tank selected (the button shows, local game), and for
                // edit-fill-done the server asked to fill it 1.5 s in (the notice shows after).
                World.Editor.Request(snapshot.Hulls[snapshot.OwnHull], Session.Client.Input);
                World.ScriptFillForCapture(view == "edit-fill-done");
            }
            else if (view is "edit-turn" or "edit-rings" or "edit-mount" or "edit-mirror" or "edit-ion" && snapshot is { OwnHull: >= 0 })
            {
                // The editor on the Thrust tab with an engine turned to face right, or with a cold gas thruster to
                // mount, its ghost held on the ship: the pointer is muted, so the harness holds it there.
                // edit-mirror is the engine with the X and Z planes on, so its copies show, each facing the mirrored way;
                // edit-ion holds an ion drive instead of the engine.
                World.Editor.Request(snapshot.Hulls[snapshot.OwnHull], Session.Client.Input);
                World.HoldGhostForCapture(view == "edit-mount", view == "edit-ion", view == "edit-rings", _options.MountSize ?? 0, _options.Snap ?? 0);
                if (view == "edit-mirror")
                    World.Editor.SetMirror(MirrorAxes.X | MirrorAxes.Z);
                _screens.SelectEditorTab("Thrust");
            }
            else if (view == "drones")
            {
                // A prepared build's pod has a bay whose hatch faces left: the camera looks at that side from above
                // and ahead, so the drones are seen leaving, holding and coming home.
                // The Surveyor (--fly-parts) is longer and its hatch faces up: the camera stands further off and looks at
                // the air above the bay, where its drones hold.
                if (_options.PartFly) World.SetCommandCapturePose(World.OwnPosition + new Double3(0, 6, 4), 46f, -0.9f, -0.25f);
                else World.SetCommandCapturePose(World.OwnPosition + new Double3(-8, 0, 0), 20f, -0.6f, -0.3f);
            }
            else if (view is "edit-rack" or "edit-tank" or "edit-tank-long" or "edit-tank-slab" or "edit-scanner" or "edit-bay" or "edit-laser" or "edit-laser-group" && snapshot is { OwnHull: >= 0 })
            {
                // The editor holding the ghost of a bipropellant tank (1, 2 by 1 by 1, or a 2 by 1 by 2
                // slab) or of an asteroid scanner on the ship, with the wedge chosen first: the part stays a box and the
                // Wedge button is off.
                World.Editor.Request(snapshot.Hulls[snapshot.OwnHull], Session.Client.Input);
                World.Editor.SetPartShape(BlockShape.WedgeXPlusPlus);
                if (view == "edit-rack") World.PreviewCargo();
                World.HoldPartGhostForCapture(view == "edit-rack" ? "cargo" : view == "edit-scanner" ? "asteroidScanner" : view == "edit-bay" ? "droneBay" : view is "edit-laser" or "edit-laser-group" ? "miningLaser" : "bipropellantTank",
                    view switch { "edit-rack" => new GridSize(2, 2, 2), "edit-tank-long" => new GridSize(2, 1, 1), "edit-tank-slab" => new GridSize(2, 1, 2), _ => new GridSize(1, 1, 1) });
                // edit-laser-group places the laser through the editor's click and selects it: the group selector shows.
                if (view == "edit-laser-group")
                    World.PlaceHeldPartForCapture();
                if (view is "edit-laser" or "edit-laser-group")
                    _screens.SearchEditorParts("laser");
                World.CaptureGhostDistance = _options.Zoom;
                _screens.SelectEditorTab(view == "edit-scanner" ? "Sensors" : "Storage");
            }
            else if (view == "edit-advanced-locator" && snapshot is { OwnHull: >= 0 })
            {
                // The editor on the part list's Sensors category, holding the advanced locator's ghost on a top face of
                // a ship that already carries basic locators: the ghost is refused, and the note says which rule.
                World.Editor.Request(snapshot.Hulls[snapshot.OwnHull], Session.Client.Input);
                World.HoldPartGhostForCapture("advancedLocator", new GridSize(1, 1, 1));
                // The harness clicks it where it is held; the placement is refused, so the ghost stays and the details
                // panel says which rule it broke.
                World.PlaceHeldPartForCapture();
                World.CaptureGhostDistance = _options.Zoom;
                _screens.SelectEditorTab("Sensors");
            }
            else if (view is "edit-palette-tip" or "edit-tank-fuel" && snapshot is { OwnHull: >= 0 })
            {
                // edit-palette-tip: the Thrust category chosen with its rail tooltip held open (no pointer in a scripted
                // run). edit-tank-fuel: the Tanks category with a hydrazine tank as the part to place, so the details
                // panel shows the fuel choice with Hydrazine lit.
                World.Editor.Request(snapshot.Hulls[snapshot.OwnHull], Session.Client.Input);
                if (view == "edit-palette-tip")
                {
                    _screens.SelectEditorTab("Thrust");
                    _screens.ShowEditorRailTip("Thrust");
                }
                else
                {
                    World.HoldPartGhostForCapture("hydrazineTank", new GridSize(1, 1, 1));
                    _screens.SelectEditorTab("Storage");
                }
            }
            else if (view is "edit-box-select" or "edit-select-all" && snapshot is { OwnHull: >= 0 })
            {
                // The editor in the select tool, with a scripted box drag over the middle of the ship (the rectangle
                // shows from 1 s to 2.5 s into the edit, the selection after) or Ctrl+A.
                World.Editor.Request(snapshot.Hulls[snapshot.OwnHull], Session.Client.Input);
                World.ScriptSelectionForCapture(view == "edit-select-all");
            }
            else if (view is "edit-menu" or "edit-resize" or "edit-dump" or "edit-discard" && snapshot is { OwnHull: >= 0 })
            {
                // The editor with the pod's first tank right-clicked (its menu and Fuel flyout out), or a block
                // selected and grown one cell by the face-drag resize, the harness playing what the muted pointer cannot.
                World.Editor.Request(snapshot.Hulls[snapshot.OwnHull], Session.Client.Input);
                World.ScriptEditForCapture(view is "edit-resize" or "edit-discard", view == "edit-dump", view == "edit-discard");
            }
            else if (view is "edit-save" or "edit-load" or "edit-load-confirm" && snapshot is { OwnHull: >= 0 })
            {
                // The editor with the Save design question, the saved designs list, or the question before one replaces the draft.
                World.Editor.Request(snapshot.Hulls[snapshot.OwnHull], Session.Client.Input);
                _screens.PreviewDesigns(view);
            }
            else if (view == "modules" && snapshot is { OwnHull: >= 0 })
            {
                // The editor on the part list's Sensors category.
                World.Editor.Request(snapshot.Hulls[snapshot.OwnHull], Session.Client.Input);
                _screens.SelectEditorTab("Sensors");
            }
            else if (view == "module-command")
            {
                // The command view pulled back over the flown ship, so the locator's marks are seen as the fleet's picture.
                World.SetCommandCapturePose(World.OwnPosition, 9000f, 0.6f, -0.95f);
            }
            else if (view is "gas" or "pinned-gas")
                _screens.OpenGasWindow(view == "pinned-gas");
            else if (view == "drone")
            {
                // Steps out of the hull into an escape drone, so a capture shows the drone from behind.
                Session.Client.Input.RequestControl(0);
            }
            else if (view.StartsWith("new-ship", StringComparison.Ordinal) || (_options.PartBuild && Devices.Muted))
            {
                _newShipView = view;
                Session.Client.Input.RequestControl(0);
            }
            else if (view == "info")
                _screens.OpenShipWindow();
            else if (view == "world-settings")
                _screens.RequestWorldSettings();
            else if (view == "menu")
                _screens.OpenSessionMenu();
            else if (view == "leave")
                LeaveSession();
            else if (view == "interface")
                _screens.OpenInterfaceMode();
            else if (view == "charts")
                _screens.OpenChartsWindow(false);
            else if (view == "pinned-charts")
                _screens.OpenChartsWindow(true);
            else if (view == "cargo-window")
            {
                if (_options.CargoSample && snapshot is { OwnHull: >= 0 })
                {
                    World.Editor.Request(snapshot.Hulls[snapshot.OwnHull], Session.Client.Input);
                    World.ScriptCargoWindowForCapture();
                }
                else
                {
                    _screens.OpenCargoWindow(false, _options.CargoTab is { } cargoTab ? cargoTab == "ore" ? CargoTab.Ore : CargoTab.Containers : null);
                }
            }
            else if (view == "players")
                _screens.OpenSocial(false);
            else if (view == "social")
                _screens.OpenSocial(true);
            else if (view == "friends")
                _screens.OpenFriends();
            else if (view == "chat")
                _screens.OpenChat();
            else if (view == "action-groups")
            {
                // The pilot view of a ship with lasers: the action group strip above the console, every group off.
                // Add --tips-sample on to see the tip.
            }
            else if (view == "action-groups-popup")
                _screens.OpenActionGroupsPopup();
            else if (view == "locator-popup")
            {
                // The advanced locator's filter popup over its chip, on a ship that carries one.
                _screens.RequestLocatorPopup();
            }
            else if (view == "hud")
            {
                // The world with only what is always shown: the navigation bar, the party list, the passive chat
                // lines and any pinned social window.
            }
            else if (view == "part-fly")
            {
                // The pilot view of the ship built of parts the server spawned: nothing to open, the flight keys
                // of --thrust and the camera of --look do the rest.
            }
            else if (view == "part-fly-info")
                _screens.OpenShipWindow();
            else if (view == "part-fly-command")
            {
                World.SetMode(ViewMode.Command);
                World.SelectAllOwned();
            }
            else if (view == "galaxy")
                _screens.OpenGalaxyOverview();
            else if (view is "map-reach" or "map-reach-tilt")
                _screens.OpenMapReach(view == "map-reach-tilt");
            else if (view == "map-menu")
                _screens.OpenMapMenuNear(3, 2);
            else if (view == "map-hover")
                _screens.OpenMapHover();
            else if (view == "map-card")
                _screens.OpenMapCard();
            else if (view == "map-card-near")
                _screens.OpenMapCard(3, 2);
            else if (view == "map-card-far")
                _screens.OpenMapCard(11, 3);
            else if (view == "map-tilt")
                _screens.OpenMapTilt();
            else if (view == "scan")
            {
                _screens.OpenScan();
                _screens.SetMapPresentation(_options.MapTilt, _options.MapHover);
            }
            else if (view == "scan-pilot")
                _screens.OpenScanPilot();
            else if (view == "scan-command")
            {
                // The command view pulled back over the flown ship, so the scan pulse's front is seen from outside.
                World.SetCommandCapturePose(World.OwnPosition, 9000f, 0.6f, -0.95f);
                _screens.OpenScanPilot();
            }
            else if (view == "jump-fleet-ahead" && snapshot is { OwnHull: >= 0 })
            {
                // The player's other hulls jump to points ahead of and above the camera, 6 km and 10 km away along
                // nearly the same line of sight, so the pilot sees their exit openings overlap.
                var forward = World.CameraForward;
                var up = World.CameraUp;
                var right = World.CameraRight;
                var lane = 0;
                for (var i = 0; i < snapshot.HullCount; i++)
                {
                    ref var hull = ref snapshot.Hulls[i];
                    if (hull.IsOwn || hull.Owner != snapshot.PlayerId)
                        continue;
                    var distance = 6000f + 4000f * lane;
                    var offset = forward * distance + up * (distance * 0.3f) + right * (4f * lane++);
                    Session.Client.Input.IssueFleetOrder(hull.Id, new HullOrder { Kind = OrderKind.Jump, Target = World.CameraPosition + new Double3(offset.X, offset.Y, offset.Z) });
                }
            }
            else if (view is "jump-fleet" or "map-ftl" && snapshot is { OwnHull: >= 0 })
            {
                // The player's other hulls make short jumps side by side to 6 km along -x from the pod, so another
                // player's client can watch them leave and arrive from the server's snapshots. The second player
                // to join a server starts 160 m along -x of the first.
                if (view == "map-ftl") _screens.OpenMap();
                var from = snapshot.Hulls[snapshot.OwnHull].Position;
                var lane = 0;
                for (var i = 0; i < snapshot.HullCount; i++)
                {
                    ref var hull = ref snapshot.Hulls[i];
                    if (hull.IsOwn || hull.Owner != snapshot.PlayerId)
                        continue;
                    var target = from + new Double3(view == "map-ftl" ? -160000 : -6000, 0, -60 + 120 * lane++);
                    Session.Client.Input.IssueFleetOrder(hull.Id, new HullOrder { Kind = OrderKind.Jump, Target = target });
                }
            }
            else if (view.StartsWith("jump", StringComparison.Ordinal))
            {
                World.FtlPreview = view switch
                {
                    "jump-wormhole" => FtlKind.Wormhole,
                    "jump-rift" => FtlKind.Rift,
                    _ => FtlKind.None,
                };
                if (snapshot is { OwnHull: >= 0 })
                {
                    var position = snapshot.Hulls[snapshot.OwnHull].Position;
                    var target = _options.JumpTarget(snapshot.Galaxy!, position);
                    var eligibility = snapshot.Exploration.JumpEligibility(snapshot.Galaxy!, position, target, snapshot.Flight, snapshot.Content.Exploration);
                    if (eligibility.CanIssueOrder)
                        Session.Client.Input.IssueOrder(new HullOrder { Kind = OrderKind.Jump, Target = target });
                    else
                        Logs.App.Warning(eligibility.Reason switch
                        {
                            JumpRefusal.TooClose => "Scripted jump refused: destination is too close",
                            JumpRefusal.TooFar => "Scripted jump refused: destination is too far",
                            JumpRefusal.NoDrive => "Scripted jump refused: no working drive",
                            _ => "Scripted jump refused: invalid destination",
                        });
                }
            }
            else
                _screens.OpenMap();
        }

        // The command view's tips, all at once, in whatever view was opened: a stack to look at.
        if (_options.TipsSample == "stack" && !_tipsSampled && Session is not null && _sinceSplash > 1.2f)
        {
            _tipsSampled = true;
            _screens.FireTip(TipTriggers.CommandViewOpened);
        }

        // The notices, all at once: a stack with some waiting behind it.
        if (_options.NoticesSample == "stack" && !_noticesSampled && Session is not null && _sinceSplash > 1.2f)
        {
            _noticesSampled = true;
            _screens.PostSampleNotices();
        }

        World.GasView = Devices.Muted ? _options.GasView : null;
        World.GasQualityOverride = Devices.Muted ? _options.GasQuality : null;
        if (Devices.Muted && _options.GasCompare)
            World.GasQualityOverride = _capturesTaken % 2 == 0 ? Prospect.Client.Render.GasQuality.High : _options.GasQuality ?? Prospect.Client.Render.GasQuality.Medium;
        World.GasClockHeld = Devices.Muted && _options.GasCompare;
        World.GasFixture = Devices.Muted ? _options.GasFixture : 0;
        World.GasDistance = Devices.Muted ? _options.GasDistance : null;
        if (World.GasDistance is { } gasFrom && _options.GasDistanceTo is { } gasTo)
        {
            // Equal ratios per capture, so a sweep spends as many captures on each level of detail's hand-over.
            var span = Math.Max(_options.CaptureEvery * (_options.CaptureCount - 1), 1e-3f);
            World.GasDistance = gasFrom * MathF.Pow(gasTo / gasFrom, Math.Clamp((_sinceSplash - _options.CaptureAfter) / span, 0f, 1f));
        }
        World.LightningPin = Devices.Muted ? _options.GasFlash : null;
        if (World.LightningPin is { } flashFrom && _options.GasFlashTo is { } flashTo)
        {
            var span = Math.Max(_options.CaptureEvery * (_options.CaptureCount - 1), 1e-3f);
            World.LightningPin = flashFrom + (flashTo - flashFrom) * Math.Clamp((_sinceSplash - _options.CaptureAfter) / span, 0f, 1f);
        }
        // Advance only after the first image is saved, never from elapsed capture time.
        World.GasOverlayOpening = _options.GasFixture == GasShaderFixture.OverlayCheck
            && Volatile.Read(ref _screenshotJob.Saved) > 0;
        World.ScriptedForward = Devices.Muted && Session is not null ? _options.HoldThrust : null;
        World.CaptureCoast = Devices.Muted && Session is not null && _options.CoastSpeed is not null;
        World.SkyDrift = Devices.Muted ? _options.SkyDrift ?? 0f : 0f;
        // The laser fixtures look along the nose unless told otherwise: the hull is turned onto the rock, and the aim
        // is the view's centre.
        if ((_options.LookDegrees ?? (_options.OpenView is "laser" or "laser-command" or "ore" ? 0f : null)) is { } look && Session is not null)
        {
            if (_options.LookToDegrees is { } lookTo)
            {
                var span = Math.Max(_options.CaptureEvery * (_options.CaptureCount - 1), 1e-3f);
                look += (lookTo - look) * Math.Clamp((_sinceSplash - _options.CaptureAfter) / span, 0f, 1f);
            }

            World.LookDegrees = look;
            World.LookHeight = _options.LookHeight ?? PartMiningCamera(8f);
        }

        World.ContainerSheetSize = Devices.Muted ? _options.ContainerSheet : null;
        World.OreSheet = Devices.Muted && _options.OreSheet;
        if ((_options.Zoom ?? PartMiningCamera(1f)) is { } zoom && Session is not null)
            World.ChaseZoom = zoom;
        World.ScriptedAlignLock = Devices.Muted && Session is not null && _options.AlignLock;
        World.ScriptedComputerOff = Devices.Muted && Session is not null && _options.ComputerOffAt is { } computerOffAt && _sinceSplash >= computerOffAt;
        var fireGroup = _options.FireGroup ?? (_options.OpenView is "laser" or "laser-command" or "ore" ? 1 : null);
        World.ScriptedHoverChunk = Devices.Muted && _options.HoverChunk;
        World.ScriptedFireGroup = Devices.Muted && Session is not null && fireGroup is { } group && _sinceSplash >= _options.FireAt ? group : 0;
        if (Devices.Muted && _options.OpenView == "laser-command" && snapshot is not null && World.TryOwnCut(snapshot, out var laserCut))
        {
            // The command camera on the cut, from the side the star lights, once the beam is on the rock.
            if (World.Mode != ViewMode.Command) World.SetMode(ViewMode.Command);
            World.SetCommandCapturePose(laserCut, _options.RockScrapeDistance ?? 40f, 0.5f, -0.85f);
        }
        if (snapshot is not null)
        {
            _laserEditsSeen = Math.Max(_laserEditsSeen, World.RockEditsKnown);
            _benchmarkSawChunk |= snapshot.OreChunkCount > 0;
            _benchmarkSawBeam |= snapshot.LaserBeamCount > 0;
            for (var c = 0; c < snapshot.OreChunkCount && !_benchmarkSawChunkPull; c++)
                _benchmarkSawChunkPull = snapshot.OreChunks[c].TractorHull != 0;
        }
        World.ScriptedAlignClick = Devices.Muted && Session is not null && _options.AlignAt is { } alignAt
            ? _sinceSplash >= alignAt && _sinceSplash < alignAt + 0.15f : null;
        World.ScriptedThrust = _options.Thrust is { } held && Session is not null && _sinceSplash >= _options.ThrustAt
            && (_options.ThrustUntil is not { } until || _sinceSplash < until) ? held : null;
        if (_options.TargetNearest && Session is not null && _sinceSplash > 0.6f && World.TargetHull == 0)
            World.TargetNearestHull();
        // Nearest the hull, so only once there is one: a ship of parts arrives after its design was downloaded.
        if (_options.TargetRock && Session is not null && _sinceSplash > 0.6f && World.TargetRock is null && snapshot is { OwnHull: >= 0 })
            World.TargetNearestRock();
        // A scripted module request goes through the very path the key takes, so a module that cannot run says so on its
        // chip and the script tries again on the next frame until the gate is open.
        if (_options.ModuleRun is { } moduleRun && Session is not null)
        {
            // With --module-repeat a scan that has ended, whatever way, lets the script ask again, and the gate on the
            // chip says when that is. Completed scans are counted, so a run whose scans never ran does not pass.
            if (_moduleRan && _options.ModuleRepeat && snapshot is { State: SessionState.Active })
            {
                var scan = snapshot.Modules.Scan;
                if (scan.Serial != _moduleSerialSeen && scan.State is not (ModuleScanState.Idle or ModuleScanState.Preparing or ModuleScanState.Scanning))
                {
                    _moduleSerialSeen = scan.Serial;
                    if (scan.State == ModuleScanState.Completed)
                        _moduleScansDone++;
                    _moduleRan = false;
                }
            }

            if (!_moduleRan && _sinceSplash >= _options.ModuleAt)
                _moduleRan = _screens.RunModuleScript(moduleRun);
        }

        // Scripted captures of the party interface answer an invitation the way a click on Accept does: with the
        // identity of the invitation shown in this frame's snapshot.
        if (_options.AcceptInvites && Session is not null && snapshot is { State: SessionState.Active } && snapshot.Social.Invitation.Player != 0
            && snapshot.Social.Invitation.InvitationId != _acceptedInvitation)
        {
            _acceptedInvitation = snapshot.Social.Invitation.InvitationId;
            Session.Client.Input.AcceptInvitation(_acceptedInvitation);
        }

        var rtsReady = true;
        if (_rts is not null && measuring && snapshot is { State: SessionState.Active })
        {
            _rts.Record(World, _sinceSplash, Stats, (int)_swapchain.Extent.Width, (int)_swapchain.Extent.Height, worldDrawn);
            rtsReady = worldDrawn && _rts.Advance(World, _capturesTaken, _sinceSplash);
        }
        else if (_rts is not null)
            rtsReady = false;

        if (_options.CapturePath is { } path)
        {
            var count = _options.CaptureCount;
            var due = _options.CaptureAfter + _capturesTaken * _options.CaptureEvery;
            var captureClock = World.ExhaustRock is { Started: >= 0 } fixtureClock ? _ui.Time - fixtureClock.Started : _sinceSplash;
            if (World.ExhaustRock is not null && count == 3) due = _capturesTaken switch { 0 => 3, 1 => 8, _ => 25 };
            if (World.ExhaustRock is not null && count == 4) due = _capturesTaken switch { 0 => 0.8f, 1 => 3, 2 => 8, _ => 25 };
            // The scripted groove seen from the command camera, from the side the star lights.
            if (_options.RockScrapeDistance is { } scrapeDistance && World.RockScrapeFocus is { } scrapeFocus && _viewOpened)
                World.SetCommandCapturePose(scrapeFocus, scrapeDistance, 0.5f, -0.85f);
            // The drone scan's rock seen from the command camera, at the angle and distance asked for.
            if (_options.OpenView == "drone-scan" && _options.DroneScanCamera is { } scanCamera && _viewOpened && _sinceSplash >= _options.DroneScanCameraAt
                && World.TargetRock is { } scanRock && World.TryGetRockPose(scanRock, out var scanFocus, out _, out _))
                World.SetCommandCapturePose(scanFocus, scanCamera.X, scanCamera.Y * (MathF.PI / 180f), scanCamera.Z * (MathF.PI / 180f));
            // The part sheet seen from the angle asked for, else from above and in front; a ship from ahead on its starboard bow.
            if (World.Parts is { } parts)
            {
                var partCamera = _options.PartCamera ?? (_options.PartShip is null ? new System.Numerics.Vector3(parts.Radius * 1.7f, -20f, -38f) : new System.Numerics.Vector3(parts.Radius * 2.2f, 145f, -22f));
                World.SetPartCapturePose(partCamera.X, partCamera.Y * (MathF.PI / 180f), partCamera.Z * (MathF.PI / 180f));
            }
            // A work drone seen close, wherever it flies.
            if (_options.DroneCamera is { } droneCamera && _viewOpened)
                World.SetDroneCapturePose(droneCamera.X, droneCamera.Y * (MathF.PI / 180f), droneCamera.Z * (MathF.PI / 180f));
            // A mining laser's turret seen close; a run that fires aims in the pilot view first, so the beam keeps that aim.
            _laserCameraOn |= fireGroup is null || snapshot is { LaserBeamCount: > 0 };
            if (_options.LaserCamera is { } laserCamera && (_viewOpened || _options.OpenView is null) && _sinceSplash > 1f && _laserCameraOn)
                World.SetLaserCapturePose(laserCamera.X, laserCamera.Y * (MathF.PI / 180f), laserCamera.Z * (MathF.PI / 180f));
            if (_capturesTaken < count && rtsReady && (_options.CaptureHitAge is not { } hitAge || World.Own.ShieldHit.Strength > 0 && World.Own.ShieldHitAge >= hitAge) && captureClock >= due && !_screenshotJob.Busy && !_renderer.ScreenshotPending)
            {
                ShowPerformance |= !World.BuildingParts && Session is not null && World.Parts is null && _options.MountSize is null && _options.Snap is null && _options.OpenView is not ("controls" or "players" or "social" or "friends" or "chat" or "hud" or "interface" or "charts" or "pinned-charts" or "inventory" or "edit-tank-fuel" or "edit-laser-group");
                var file = Path.GetFullPath(path);
                if (count > 1)
                {
                    file = Path.Combine(Path.GetDirectoryName(file)!, $"{Path.GetFileNameWithoutExtension(file)}-{_capturesTaken:D2}{Path.GetExtension(file)}");
                    Console.WriteLine($"capture {_capturesTaken:D2} at {_sinceSplash:F2}s: {World.Own.Jump} {WorldView.JumpProgress(World.Own, World.OwnFlight):F3}");
                }

                // The sky in the frame before this capture, and what its bakes cost the workers.
                if (Session is not null)
                    Console.WriteLine($"capture {_capturesTaken:D2} sky: baked {World.SkyShown.Baked}, fade {World.SkyShown.Blend:F2}, stars {World.SkyShown.Stars}; bakes {World.SkyWork.Bakes} (last {World.SkyWork.BakeMilliseconds:F0} ms, {World.SkyWork.BakeWorkMilliseconds:F0} ms of work), star sets {World.SkyWork.StarSets} (last {World.SkyWork.StarMilliseconds:F1} ms); camera sector {World.Galaxy?.SectorOf(World.CameraPosition)}");
                // What the gas levels of detail drew in the frame before this capture; read by scripted checks.
                var gasDraws = World.GasDraws;
                if (gasDraws != default)
                    Console.WriteLine($"capture {_capturesTaken:D2} gas draws: full {gasDraws.Full}, middle {gasDraws.Middle}, far {gasDraws.Far}; pairs {World.GasKinds.Pairs}, lit {World.GasKinds.Flashes}, bolts {World.GasKinds.Bolts}; composed {World.LastGasMode.Deferred}, half {World.LastGasHalf}");
                // What the own hull fired and how many plumes were drawn; read by scripted checks of the plumes.
                if (World.ExhaustRock is { } exhaustCapture)
                    Console.WriteLine($"capture {_capturesTaken:D2} exhaust-rock {_options.ExhaustKind}: age {_ui.Time - exhaustCapture.Started:F3} s; firing {exhaustCapture.Hull.Thrust.Flags != 0}; plumes {World.DrawnPlumes}");
                if (_options.RamSpeed is not null)
                    Console.WriteLine($"capture shield: strength {World.Own.ShieldHit.Strength}, age {World.Own.ShieldHitAge}, position {World.Own.Position}, patch {World.Shields.LatestPatch(World.Own.Id)}");
                if (_options.PartBuild)
                {
                    var built = World.Workshop is { Shown: true, Bound: true } bound ? $"workshop on hull {World.Editor.Hull} ({(bound.Fresh ? "new" : "flown")}), draft {bound.Draft.Count} parts with {Prospect.Game.World.PartCovers.Count(bound.Draft.Tree)} covers closed" : "workshop closed";
                    Console.WriteLine($"capture {_capturesTaken:D2} part build at {_sinceSplash:F1}s: {built}; edit {World.Editor.Stage}; flying {(snapshot is { OwnIsDrone: true } ? "the drone" : snapshot is { OwnHull: >= 0 } ? snapshot.Content.Designs[World.Own.Design].Name : "nothing")} of {(snapshot is { OwnHull: >= 0 } && snapshot.Content.Designs[World.Own.Design].Parts is { } flown ? $"{flown.Parts.Length} parts with {Prospect.Game.World.PartCovers.Count(flown)} covers closed" : "blocks")}; {World.DrawnParts} parts of {World.DrawnPartHulls} hulls drawn, models built {World.PartHullsBuilt}; speed {World.Own.Velocity.Length():F1} m/s, fuel {World.Own.Fuel.Amount.Bipropellant:F0} kg");
                }

                if (_options.PartFly && _options.CutPart >= 0 && snapshot is not null)
                {
                    // What a lost part left: the wrecks this client was told of, and what the player flies now.
                    var wrecks = 0;
                    var wreckParts = 0;
                    for (var h = 0; h < snapshot.HullCount; h++)
                    {
                        if (snapshot.Hulls[h].Owner != 0 || snapshot.Content.Designs[snapshot.Hulls[h].Design].Parts is null) continue;
                        wrecks++;
                        wreckParts += BlockSet.Count(snapshot.Hulls[h].Blocks.Span);
                    }

                    var ownParts = snapshot.OwnHull >= 0 ? BlockSet.Count(World.Own.Blocks.Span) : 0;
                    Console.WriteLine($"capture {_capturesTaken:D2} part loss at {_sinceSplash:F1}s: part {_options.CutPart} cut at {_options.HurtFleetSeconds:F1}s; flying {(snapshot.OwnIsDrone ? "the drone" : $"a hull of {ownParts} live parts")}; {wrecks} wrecks of {wreckParts} parts seen");
                }

                if (_options.PartFly)
                    Console.WriteLine($"capture {_capturesTaken:D2} part ship at {_sinceSplash:F1}s: shield {World.Own.Shield:F1}/{World.Own.Stats.ShieldCapacity:F0}, offline {World.Own.ShieldOffline}, {World.Shields.Draws.Length} shells, grid {snapshot?.Content.Designs[World.Own.Design].ShellStep:F3} m; {World.DrawnParts} parts of {World.DrawnPartHulls} hulls drawn, models built {World.PartHullsBuilt}; speed {World.Own.Velocity.Length():F1} m/s, hull {World.Own.Hull:F0} of {World.Own.Stats.HullPoints:F0}, fuel {World.Own.Fuel.Amount.Bipropellant:F0} kg; at {World.OwnPosition.X:F2} {World.OwnPosition.Y:F2} {World.OwnPosition.Z:F2}, attitude {World.Own.Orientation.X:F4} {World.Own.Orientation.Y:F4} {World.Own.Orientation.Z:F4} {World.Own.Orientation.W:F4}; computer {(snapshot is { ComputerOff: true } ? "off" : "on")}");
                if (_options.Thrust is not null)
                {
                    var thrust = World.Own.Thrust;
                    Console.WriteLine($"capture {_capturesTaken:D2} thrust: {thrust.X} {thrust.Y} {thrust.Z}, flags {thrust.Flags}; plumes {World.DrawnPlumes}; shield contacts {World.ExhaustContacts}; splash radius/strength/contact distance/plume length {World.ExhaustSample}");
                }
                if ((_options.JettisonSeconds is not null || _options.HurtFleetCargo) && Session is not null)
                {
                    if (World.TryGetContainer(1, out var loose)) Console.WriteLine($"capture cargo position: {loose.Position.RelativeTo(World.OwnPosition)}; own speed {World.Own.Velocity.Length():F1} m/s; on screen {World.Project(loose.Position, out var screen)} at {screen}; tractor {loose.TractorHull}/{loose.TractorMount}, stage {loose.TractorStage}, powered {loose.TractorPowered}");
                    Console.WriteLine($"capture cargo: held {World.Own.Cargo.Length}, free {World.FreeContainerCount}, drawn {World.DrawnFreeContainers}, target {World.TargetContainer}");
                    if (_options.DroneFetchSeconds is not null && snapshot is not null)
                        Console.WriteLine($"capture drones: fetching {snapshot.Bays.Fetching}, reply {snapshot.Bays.Reply} ({snapshot.Bays.ReplyCount}), since splash {_sinceSplash:F1} s");
                }
                if (_options.OpenView == "ore" && snapshot is not null)
                {
                    var pulled = 0;
                    for (var c = 0; c < snapshot.OreChunkCount; c++) if (snapshot.OreChunks[c].TractorHull != 0) pulled++;
                    Console.WriteLine($"capture {_capturesTaken:D2} ore at {_sinceSplash:F1}s: chunks {snapshot.OreChunkCount} ({pulled} in a beam), bins hold {ShipSheet.OreHeld(World.Own.Ore.Span):F0} kg of {ShipSheet.OreCapacity(snapshot.Content.Designs[World.Own.Design]):F0} kg, mass {World.Own.Stats.Mass:F2} t");
                }
                if ((_options.OpenView is "laser" or "laser-command" or "ore" || _options.HeatTip is not null || _options.ColdCloud) && snapshot is not null)
                {
                    Console.WriteLine($"capture {_capturesTaken:D2} laser: groups on {World.ActionGroupsOn}, firing {World.LasersFiring}, beams {snapshot.LaserBeamCount}, edits {World.RockEditsKnown}, chunks {snapshot.OreChunkCount}, energy {World.Own.Energy:F1}, own speed {World.Own.Velocity.Length():F2} m/s, tick {snapshot.ClientTick}, predict off by {snapshot.PredictionError:F3} m");
                    var hottest = LaserHeat.Hottest(snapshot.LaserHeat, ulong.MaxValue, out _);
                    Console.WriteLine($"capture {_capturesTaken:D2} heat at {_sinceSplash:F1}s: hottest laser {hottest * 100f:F0} %, shut down {System.Numerics.BitOperations.PopCount(snapshot.LaserHeat.Locked)}, waiting for power {snapshot.LaserHeat.AwaitingPower}, battery {(snapshot.Flight.EnergyStorage > 0f ? World.Own.Energy / snapshot.Flight.EnergyStorage * 100f : 0f):F0} %, boost {World.Own.Heat * 100f:F0} %, cold cloud {(World.Own.Environment & HullEnvironment.InColdCloud) != 0}");
                }
                if (_options.OpenView == "rock-scrape")
                {
                    var work = World.RockPatchWork;
                    Console.WriteLine($"capture {_capturesTaken:D2} rock-scrape: asked {World.RockScrapeAsked}; edits {World.RockEditsKnown}; patches drawn {World.RockPatchesDrawn}, ready {World.RockPatchesReady}, built {work.Built} (last {work.Milliseconds:F1} ms, {work.Vertices} vertices); own speed {World.Own.Velocity.Length():F2} m/s");
                }
                if (_options.OpenView == "drone-scan" && snapshot is not null)
                {
                    var bays = snapshot.Bays;
                    Console.WriteLine($"capture {_capturesTaken:D2} drone-scan at {_sinceSplash:F1}s: phase {bays.ScanPhase}, in place {bays.ScanInPlace}/{bays.ScanDrones}, record known {_droneScanRecord}, hologram {_screens.ScanHologramOn}, reply {bays.Reply} ({bays.ReplyCount})");
                }
                if (World.PulseShown.Strength > 0f)
                    Console.WriteLine($"capture {_capturesTaken:D2} scan pulse: radius {World.PulseShown.Radius:F0} m, strength {World.PulseShown.Strength:F2}");
                _capturesTaken++;
                _captureRequested = true;
                RequestScreenshot(file);
            }
            else if (_captureRequested && _capturesTaken >= count && _sinceSplash >= due - _options.CaptureEvery + 0.25f && !_screenshotJob.Busy && !_renderer.ScreenshotPending)
            {
                EndDiagnosticRun();
            }
        }

        if (_benchmark is null || Session is null)
            return;

        // Editor fixtures fill cargo through 2.2 s and resize at 2 s; their worker rebuilds must settle
        // before steady-state allocation is measured.
        // part-build-fly builds, launches and leaves an edit through the server first (about 14 s): only flight is measured.
        var warmup = _options.OpenView is "part-build-fly" or "part-build-face" ? 16f
            : _options.OpenView?.StartsWith("part-edit", StringComparison.Ordinal) == true || _options.OpenView?.StartsWith("edit", StringComparison.Ordinal) == true ? 4f : BenchWarmupSeconds;
        if (_sinceSplash < warmup)
            return;

        var skyMeasured = _benchmark.Measuring;
        _benchmark.Record(Stats, _swapchain.Rebuilds, _scene.TargetRebuilds, World.SkyWorking);
        if (!skyMeasured)
        {
            // The sky's worst figures and its memory count start with the measurement, not with the game's loading.
            World.SkyBeginMeasure();
            (_skyBakesAtStart, _skyStarSetsAtStart) = (World.SkyWork.Bakes, World.SkyWork.StarSets);
        }

        // A jump's sky is judged in the first frame the transit is over: the far side's sky must be the one shown.
        _skySawTransit |= World.Own.Jump == JumpPhase.Tunnel;
        if (_skySawTransit && !_skyArrived && World.Own.Jump != JumpPhase.Tunnel)
        {
            _skyArrived = true;
            _skyArrivalAway = World.SkyBakedAway;
        }

        if (!_benchmark.Finished)
        {
            if (_benchmark.ResizeDue())
                ResizeForBenchmark();
            else if (_benchmark.RebuildDue())
                _swapchainDirty = _targetsDirty = true;
            return;
        }

        if (_populated is null)
        {
            var skyResult = new SkyBenchResult
            {
                Bakes = World.SkyWork.Bakes - _skyBakesAtStart,
                StarSets = World.SkyWork.StarSets - _skyStarSetsAtStart,
                LongestSliceMs = World.SkyCost.LongestSlice,
                SliceLimitMs = World.SkyLimits.SliceMilliseconds,
                Bytes = World.SkyCost.Allocated,
                Arrived = _skyArrived,
                ArrivalAway = _skyArrivalAway,
                RebakeSectors = World.SkyLimits.RebakeSectors,
            };
            ExitCode = _benchmark.Report(_gpu, _swapchain, _moduleScansDone, skyResult) ? 0 : 1;
            var editorReady = _options.OpenView switch
            {
                // Jettison, drift, tractor pull and stow all happen inside the measurement: the container was seen loose
                // and is back in the hold, so a run that never released or never picked it up cannot pass.
                "cargo" when _options.JettisonSeconds is not null => _benchmarkSawFreeContainer && World.Own.Cargo.Length == 3 && World.FreeContainerCount == 0
                    && (_options.DroneFetchSeconds is null || _benchmarkSawFetch),
                // Every pass was asked for, the edits came back from the server, and the worker built the rock's patch
                // again and again inside the measurement: a run that scraped nothing cannot pass.
                // The laser fired, cut the rock through the real aim and freed at least one chunk inside the run.
                "laser" or "laser-command" => _benchmarkSawBeam && _laserEditsSeen >= 8 && _benchmarkSawChunk,
                // The lasers freed chunks, a beam took at least one to the hopper, and its ore is in a bin.
                "ore" => _benchmarkSawBeam && _benchmarkSawChunk && _benchmarkSawChunkPull && ShipSheet.OreHeld(World.Own.Ore.Span) > 0,
                "rock-scrape" => World.RockScrapeAsked && World.RockEditsKnown >= 16 * _options.RockScrapePasses && World.RockPatchWork.Built >= 2 && World.RockPatchesDrawn == 1,
                "edit-cargo" => World.Editor.CanEdit && World.Editor.LiveCargo.Length == World.CaptureCargoSampleCount && World.Editor.CargoRack >= 0,
                "edit-menu" => World.Editor.Menu.IsOpen && World.Editor.Menu.Sub == EditorMenuSub.Fuel,
                "edit-dump" => World.Editor.ConfirmDump,
                "edit-discard" => World.Editor.ConfirmDiscard,
                "edit-mirror" => World.Editor.HasGhost && World.Editor.Mirror == (MirrorAxes.X | MirrorAxes.Z),
                "part-edit-full" => World.Workshop is { Shown: true, Draft.Count: 128, Draft.GhostCount: 2, Snap.Result: PartEdit.Limit } workshop
                    && workshop.Draft.HeldSymmetry == PartSymmetry.Mirror(),
                // A ship of parts jumped: it was seen in the tunnel, it is out of it at rest in the jump's sense, far
                // from where it started, and it is drawn from its parts on the far side.
                "jump" when _options.PartFly => _skySawTransit && World.Own.Jump == JumpPhase.None && World.DrawnPartHulls >= 1 && World.PartHullsBuilt
                    && snapshot is { OwnHull: >= 0 } && snapshot.Content.Designs[World.Own.Design].Parts is not null,
                // The flown hull is a part ship, every part of it was drawn from a built model, and it flew.
                "part-fly" or "part-fly-info" or "part-fly-command" => World.DrawnPartHulls >= 1 && World.PartHullsBuilt && World.DrawnParts >= 2
                    && (World.Own.Stats.ShieldCapacity <= 0 || World.Own.ShieldOffline || World.Shields.Draws.Length > 0)
                    && (_options.Thrust is null || World.Own.Velocity.Length() > 1f),
                // Launch, hold and recall all happen inside the measurement: drones were seen out and every one is home.
                "drones" => _benchmarkSawDrones && _dronesOut == 0 && _dronesHome,
                // The scan was asked for, ordered once the drones held their places, and its result came back for the rock.
                "drone-scan" => _droneScanRecord,
                _ => true,
            };
            if (!editorReady)
            {
                Console.WriteLine("  Editor fixture       FAIL: the requested fixture did not reach its prepared state");
                ExitCode = 1;
            }
            if (_options.OpenView is "laser" or "laser-command" or "ore")
                Console.WriteLine($"  Mining laser         beam seen {_benchmarkSawBeam}, {_laserEditsSeen} edits, chunk seen {_benchmarkSawChunk}");
            if (_options.OpenView == "ore")
                Console.WriteLine($"  Ore collection       chunk in a beam {_benchmarkSawChunkPull}, bins hold {ShipSheet.OreHeld(World.Own.Ore.Span):F0} kg");
            if (_options.PartFly)
                Console.WriteLine($"  Part ship            {World.DrawnParts} parts of {World.DrawnPartHulls} hulls drawn, models built {World.PartHullsBuilt}, {World.Own.Velocity.Length():F1} m/s, {World.DrawnPlumes} plumes, {World.Shields.Draws.Length} shields");
            if (_options.OpenView == "rock-scrape")
                Console.WriteLine($"  Rock scrape          {World.RockEditsKnown} edits, patch built {World.RockPatchWork.Built} times (last {World.RockPatchWork.Milliseconds:F1} ms, {World.RockPatchWork.Vertices} vertices)");
            Console.WriteLine($"  Sky                  {World.SkyWork.Bakes} bakes (last {World.SkyWork.BakeMilliseconds:F0} ms, {World.SkyWork.BakeWorkMilliseconds:F0} ms of work on workers; longest {World.SkyCost.LongestBake:F0} ms, most work {World.SkyCost.MostWork:F0} ms), {World.SkyWork.StarSets} star sets (last {World.SkyWork.StarMilliseconds:F1} ms), {World.SkyShown.Stars} stars drawn");
            Console.WriteLine($"  Sky, yielding        longest slice {World.SkyCost.LongestSlice:F2} ms on a worker, {World.SkyCost.Abandoned} dropped unshown, sky baked {World.SkyBakedAway:F2} sectors from the camera, {World.SkyCost.Allocated} bytes taken by the sky's own work, {Jobs.WorkerCount} workers");
            Console.WriteLine($"  World drawing        skipped in {WorldFramesSkipped} frames since the start (the map hid it)");
            Console.WriteLine();
        }
        EndDiagnosticRun();
    }

    /// <summary>
    /// Gives the window another size, as a compositor or a drag of its edge would. The next frame finds a
    /// framebuffer of another size and rebuilds the swapchain and the render targets, inside the measurement. A
    /// window manager may keep the window as it is (a tiled window under X11); the benchmark counts what happened.
    /// </summary>
    // A long ship of parts puts the chase camera high above its nose, and the view's centre, which is the aim, then
    // lies on the rock far outside the lasers' gimbal. The mining fixtures fly the Miner from a lower, nearer camera.
    private float? PartMiningCamera(float figure) =>
        _options.PartFly && _options.OpenView is "laser" or "laser-command" or "ore" ? figure : null;

    private void ResizeForBenchmark()
    {
        if (_benchmarkResizes == 0)
            _benchmarkSize = _window.Size;
        var size = _benchmarkSize;
        // Never the size it has: the last resize returns to the first size, the others take two smaller ones in
        // turn (or larger ones, at the smallest size a window may have).
        var last = ++_benchmarkResizes == _options.BenchResizes && _benchmarkResizes > 1;
        if (!last)
        {
            var step = _benchmarkResizes % 2 == 1 ? 2 : 1;
            var grow = size.X - 128 < 960 || size.Y - 72 < 540 ? 1 : -1;
            size = new int2(size.X + grow * 64 * step, size.Y + grow * 36 * step);
        }

        // Not through GlfwWindow.Size: it skips a size equal to the one it remembers, and on Wayland it remembers
        // the size before the last one set here, since GLFW reports no size for a resize the program asked for.
        Glfw.PInvoke.SetWindowSize(_window, size.X, size.Y);
    }

    /// <summary>
    /// Ends a scripted run at this frame: what it measured ends here, at the frame of its last sample, and the
    /// session is then closed as by Quit. Later calls while the session closes keep the first end.
    /// </summary>
    private void EndDiagnosticRun()
    {
        _diagnosticEnd ??= _sinceSplash;
        _quit = true;
    }

    private sealed class DecodeImageJob(string path) : IJob
    {
        public byte[] Pixels { get; private set; } = [];
        public int Width { get; private set; }
        public int Height { get; private set; }

        public void Run()
        {
            using var image = Stb.Load(path, 4);
            Width = image.Width;
            Height = image.Height;
            Pixels = image.AsSpan().ToArray();
        }
    }

    private sealed class GalaxyImageJob(GalaxyShape shape) : IJob
    {
        public byte[] Pixels { get; private set; } = [];

        public void Run() => Pixels = GalaxyImage.Generate(shape);
    }

    private sealed class PartPreviewJob : IJob
    {
        public PartPreviewAtlas? Atlas { get; private set; }

        public void Run()
        {
            var catalog = PartShowcase.LoadCatalog();
            var look = WorkshopLook.Load(catalog);
            var shipLook = ShipPartLook.Current;
            Atlas = PartPreviewAtlas.Build(catalog, shipLook, look.Preview);
        }
    }

    private sealed class ShaderJob(string fileName) : IJob
    {
        public string FileName => fileName;
        public byte[]? Result { get; private set; }

        public void Run() => Result = ShaderCompiler.Compile(fileName);
    }

    private sealed class MeshJob(Func<MeshData> build) : IJob
    {
        public MeshData? Result { get; private set; }

        public void Run() => Result = build();
    }

    private sealed class LoadBindingsJob(string path) : IJob
    {
        public ActionMap? Result { get; private set; }

        public void Run() => Result = ActionMap.Load(path);
    }

    /// <summary>Encodes a captured frame to PNG off the main thread.</summary>
    private sealed class ScreenshotJob : IJob
    {
        public volatile bool Busy;
        public string Path = "";
        public Screenshot Shot;

        // PNGs written and PNGs that failed, for a scripted run's report and the gas overlay check; read with
        // Volatile.Read. With Overlay, a PNG counts as saved only once its metadata is written too.
        public int Saved;
        public int Failed;

        // The gas overlay check's metadata: the mode of the frame this shot was taken from, and this run's identity.
        public bool Overlay, Deferred, HasGas, Opening;
        public int CaptureIndex, Shields;
        private readonly Guid _run = Guid.NewGuid();

        public void Run()
        {
            var saved = false;
            try
            {
                var pixels = Shot.Pixels.AsSpan(0, Shot.Width * Shot.Height * 4);
                for (var i = 0; i < pixels.Length; i += 4)
                {
                    if (Shot.IsBgra)
                        (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
                    pixels[i + 3] = 255;
                }

                if (!Stb.WritePng(Path, Shot.Width, Shot.Height, 4, pixels))
                    Logs.App.Warning($"Could not write screenshot to {Path}");
                else if (Overlay && !TryWriteOverlayMetadata())
                    Logs.App.Warning($"Screenshot written to {Path}, but not its metadata: it counts as failed");
                else
                {
                    saved = true;
                    Logs.App.Info($"Screenshot saved to {Path}");
                }
            }
            finally
            {
                if (saved)
                    Interlocked.Increment(ref Saved);
                else
                    Interlocked.Increment(ref Failed);
                Shot.Release();
                Busy = false;
            }
        }

        /// <summary>
        /// Writes the overlay check's sidecar after the PNG: the hash is of the file as saved. A sidecar that cannot
        /// be written is removed, so the checker finds no evidence rather than stale or partial evidence.
        /// </summary>
        private bool TryWriteOverlayMetadata()
        {
            var sidecar = Path + ".json";
            try
            {
                var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Path)));
                var metadata = new { Run = _run, Index = CaptureIndex, Deferred, HasGas, Shields, Opening, Saved = true, Sha256 = hash };
                File.WriteAllText(sidecar, System.Text.Json.JsonSerializer.Serialize(metadata));
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Logs.App.Warning($"Could not write {sidecar}: {e.Message}");
                try
                {
                    File.Delete(sidecar);
                }
                catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
                {
                    Logs.App.Warning($"Could not remove {sidecar}: {cleanup.Message}");
                }

                return false;
            }
        }
    }
}
