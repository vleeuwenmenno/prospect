using Brutal.Numerics;
using Microsoft.Extensions.Logging;
using Prospect.Client.Screens;
using Prospect.Engine.Diagnostics;
using Prospect.Engine.Time;
using Prospect.Game.Protocol;

namespace Prospect.Client;

internal static class Program
{
    private const string Usage = """
        prospect [options]
          --start <screen>        Open on: menu, join, settings, newgame, credits, account (friends), load (Load World),
                                  continue (the world played last), or local (start a new local game: a saved world
                                  when saved worlds are on, see --worlds)
          --worlds <folder>       The folder of saved worlds instead of the player's own. Captures and benchmarks
                                  save nothing and list no world unless given one
          --designs <folder>      The folder of saved ship designs instead of the player's own. Captures and benchmarks have none unless given
                                  one, so Save and Load in the editor are off in them (--open edit-save, edit-load, edit-load-confirm).
          --save-fault <kind>     With --capture and --worlds: make a world's final save slow (8 s), fail, end
                                  unknown or degraded, to capture the saving screen and the close report. Pair with
                                  --open leave, which leaves the game once in space
          --join <host[:port]>    Join a server after the splash. Joining needs a Discord sign-in, which the game
                                  never has at launch, so this opens Join Server filled in: sign in, then Connect
          --host <visibility>     Start a local game others can join: unlisted (by address) or public (also in the
                                  server browser); private is the host alone, as --start local. Needs a UDP port
                                  that others can reach, and a Discord sign-in: without one it opens New Game
                                  filled in. With --start newgame, fills in the New Game screen instead
          --host-name <text>      With --host: the game's name, 1 to 48 characters
          --host-players <n>      With --host: player slots, the host included (default 8)
          --host-port <n>         With --host: the UDP port to listen on (default 27420)
          --password <text>       With --host: the password others need. With --join: the server's password.
                                  Arguments show in process lists; PROSPECT_PASSWORD in the environment works too
          --account-authority <url|off>  Account service (defaults to --listing); local claims require an HTTPS origin
          --listing <url|off>     The listing server for public games and the server browser (default: content/net/listing.json)
          --set <id>=<value>      A world setting for local games started in this run; repeat for more (ids and ranges: content/rules/settings.json)
          --open <view>           With --start local or --join: open the command view, the map or the ship data sheet (command, map, map-menu, map-hover, galaxy, info), the map with the own sector's card pinned (map-card), a sector 144 km away pinned (map-card-near) or one 460 km away, out of drive range (map-card-far), the command view's right-click menu open on a blind jump 60 km ahead for the ship being flown (command-menu), for the rest of the fleet (command-menu-fleet), on a point 3 km away (command-menu-close) or 450 km away (command-menu-far), tilted (map-tilt), zoomed in on the own position to show the shape of sensor reach (map-reach, map-reach-tilt) or with a scan of the own sector started (scan), the command view pulled back to show sensor rings and fog (command-fog), the same with only the flown ship selected (command-fog-one), with it and another ship that jumps 6 km away selected (command-fog-pair, capture after 28 s) or 14 km away (command-fog-far, capture after 28 s), start a jump (jump, jump-wormhole, jump-rift), send the rest of the fleet on short jumps 6 km along -x for another client to watch (jump-fleet) or straight ahead of the camera so their openings overlap (jump-fleet-ahead), or show Controls (controls), the ship editor on its Modules tab (modules), the command view pulled back to see locator marks (module-command), the Gas window (gas, pinned-gas), ask to edit the own ship in the ship editor (edit), leave in the drone and open the New ship dialog empty (new-ship), showing a refusal (new-ship-refused) or built, the editor open on the new ship (new-ship-editor) or that edit cancelled so you fly the new ship (new-ship-closed), the in-game menu (menu), the world settings in force (world-settings), the player list (players), the party
                                  panel (social), the Friends tab (friends), chat (chat) or the world with only the always-shown party and chat (hud).
                                  With --start load, for captures with --worlds: the confirmation before deleting the first world (delete-world) or every
                                  incompatible one (delete-incompatible), or the list after the incompatible ones are deleted (deleted-incompatible)
          --browser-sample <s>    The server browser shows a fixed sample instead of asking the listing server, for captures:
                                  ready, loading, failed, empty, off, or password (the sample with the password prompt open)
          --account-sample <s>    With --capture or --bench: the account and friends show a fixed sample instead of the
                                  account service, and nothing signs in: signed-out, waiting, signed-in, friends (full
                                  lists of hostile names), failed or off
          --notices-sample <s>    With --capture or --bench: show notices (on, or stack: six at once), which a scripted run hides otherwise.
          --tips-sample <s>       With --capture or --bench: show the in-game tips, which a scripted run hides otherwise.
                                  on lets them fire as in play (--open map shows the map's tips), stack fires the command
                                  view's three at once, and reset (with --start settings) opens the Reset tips question
          --gas-fixture <1..13>    With --capture only: controlled production-shader regression inputs (13: real-source overlay check)
          --gas-quality <q>       With --capture or --bench: draw gas at low, medium, high or ultra instead of the setting
          --gas-compare           With --capture only: hold the gas clock and draw even captures at high quality (every
                                  pixel marches), odd ones at --gas-quality (default medium), to compare them pixel for pixel
          --gas-view <view>       Muted cloud camera: outside, inside, edge, offscreen, absent, inside-absent, pilot-absent,
                                  pilot, pair, pair-through (through a pair's normal cloud at its cold one), ice
          --gas-distance <radii>  With --gas-view outside, absent, pair, pair-through or ice: the camera's distance in
                                  largest half-extents of the cloud
          --gas-distance-to <radii>  Move from --gas-distance to this distance over the captures, in equal ratios
          --sector <x>,<y>,<z>    With --start local or --bench: start in this sector instead of the home sector
          --charted <n>           With --capture or --bench and a new local game: every sector within n sectors (0 to 4) of the start is charted, to look at the Charts window
          --jump-to <x>,<y>,<z>   With --open jump, jump-wormhole or jump-rift: jump to this sector's centre instead of current sector + (6,0,-4); normal jump limits apply
          --size <W>x<H>          Start windowed at this size
          --validation            Enable Vulkan validation layers (default in debug builds)
          --no-validation         Disable Vulkan validation layers
          --visual-scene <spec>  With --bench/--capture: 30|50,clean|dents|impacts|repair|jump,near|far|behind[,large]
          --bench <seconds>       Start a local game, measure frame pacing and allocation, print a report and exit
          --bench-resize <n>      With --bench: resize the window n times while measuring, and rebuild the swapchain
                                  and the render targets at the same size after each, so rebuilding them is
                                  measured too; fails unless they were rebuilt n times
          --capture <file.png>    Save a screenshot after --capture-after seconds, then exit
          --capture-after <sec>   Delay for --capture, counted from the end of the splash (default 1.5)
          --capture-count <n>     Take n numbered screenshots instead of one (file-00.png, file-01.png, ...)
          --capture-every <sec>   Time between numbered screenshots (default 0.25)
          --capture-hit-age <s>   With --capture/--bench: wait for a real shield hit to reach this age (0 to 1 s)
          --ram <m/s>            Unsaved private scripted run: settle by a giant at 3 s, strike it at 6 s (0 to 100 m/s)
          --coast <m/s>          Unsaved private scripted run: dampeners off, own hull set coasting along its nose at 2 s (0 to 400 m/s)
          --sky-drift <sectors/s> With --capture or --bench: the sky alone is given a camera that moves through the galaxy at this
                                  many sector edges a second (0.01 to 8), so bakes, uploads, fades and star sets follow one another
          --bench-sky drift|jump  With --bench: judge the run by the sky. drift (with --sky-drift): bakes and star sets must
                                  finish inside the measurement. jump (with --open jump): the far side's sky must show when the
                                  jump ends, and the process's memory is not judged (a jump makes its sectors). Both fail on memory
                                  taken by the sky's own work, a slice or a worker's wait over twice the look's slice limit, or a
                                  frame over 33 ms and half again the run's others while a worker is on the sky
          --workers <n>           With --capture or --bench: the job system has this many workers (1 to 16) in place of the
                                  machine's own count, as on a processor with few threads
          --cold-cloud           Unsaved private scripted run: own hull set at rest in the middle of the nearest cold gas cloud at 2.5 s
                                  (within 4 sectors of the start: use --sector -57,-1,-74 with the default seed)
          --map-cell <pixels>     With --capture or --bench and a map view: open the map at this many pixels per sector (1.4 to 190)
          --close-map-at <sec>    With --capture or --bench and a map view: close the map at this time after the splash (captures of the first frames back in the world)
          --cancel-scan-at <sec>  With --capture or --bench and a scan view (scan, scan-pilot): cancel the scan at this time after the splash, as the scan key pressed again would
          --map-tilt, --map-hover With --open scan and --capture or --bench: tilt the map, or rest the pointer on its centre
          --target-rock           With --capture or --bench: target the asteroid nearest the ship once its sector has loaded
          --module <gas|asteroid|locator> With --capture or --bench: run that module as its key would (asteroid needs --target-rock); --module-at <sec> says when (default 1)
          --bench-no-fps-target   With --bench: report the frame rate but do not fail below 144 fps; for a scene whose cost is not what the run measures (allocation still must be zero)
          --module-repeat         With --bench and --module: run it again each time its cooldown ends, and fail the run if fewer than 5 scans completed
          --look <degrees>        Pilot view: hold the camera this many degrees to the right of the hull's nose
          --look-height <m>      With --look and --capture/--bench: camera height above hull centre, without chase lag
          --look-to <degrees>     With --look and --capture: turn the camera from --look to this angle, evenly
                                  over the time the captures take
          --thrust <axes>         With --capture or --bench, pilot view: hold the flight keys, a comma list of forward,
                                  back, left, right, up, down and boost; --thrust-at <sec> and --thrust-until <sec>
                                  after the splash say when (default from 0, to the end)
          --open new-part-ship    With --capture or --bench, unsaved private local game: leave in the drone and open
                                  the New ship dialog with Parts chosen. part-build builds the cockpit through the
                                  dialog and the server and loads the example ship into the part workshop's draft
                                  (Launch lit); part-build-edit launches it, flies it, opens the workshop on it again
                                  and fills its tanks (Apply); part-build-fly then leaves that edit, so --thrust
                                  moves a ship built in the session
          --open part-edit-face   Hold a laser on a free face, part-edit-pad on a pad, part-edit-tank on a round tank.
          --open part-build-face  Like part-build-fly, with two lasers on the fuselage's sides.
          --part-covers           With the part-edit and part-build views: close the cover of every bay of the
                                  ship in the workshop, through the draft's own edit; a launched ship carries it.
                                  --open part-edit-options opens the options panel on the example ship's bay
                                  --open part-edit-skin opens it on the Starter's cockpit: Skin and Whole ship
          --part-groups <g,g,..>  With the part-build views: build the example ship that mines and put its mining
                                  lasers, in the tree's order, in these action groups (1 to 10, 0 for none)
                                  through the draft's own edit before Launch. --open part-edit-groups opens the
                                  options panel on a mining laser of a mirrored pair
          --open part-fly         With --capture or --bench, private local game: start in the example ship built
                                  of parts (content/parts/skiff.json) in place of the starter; --thrust, --look,
                                  --zoom, --ram and --target work as for any ship; part-fly-info opens the Ship window
                                  on it, part-fly-command the command view. With --worlds the world keeps the ship:
                                  --start continue finds it where it was
          --fly-parts             With --capture or --bench, private local game: the example ship of parts for
                                  whatever view --open names (the Skiff, or the Freighter, Miner or Surveyor where
                                  the view needs their role) in place of the starting ship; escorts are copies of it
          --fly-blocks            With --capture or --bench, private local game: the Prospector, the ship of blocks,
                                  for captures of what only ships of blocks have (--cut-hull, --fuel-callout); the
                                  block editor's views fly it unasked. No benchmark uses it
          --fire-group <0..9>     With --capture or --bench: turn this action group on (its key's digit) and hold the
                                  fire button from --fire-at <sec> after the splash (default 3); --open laser puts the
                                  hull 25 m over a rock nose first and fires group 1, laser-command watches from the
                                  command camera (--rock-scrape-distance <m>, default 40)
          --hover-chunk           With --open ore, laser or laser-command and --capture or --bench: rest the pointer on
                                  the first ore chunk in view, so its tooltip shows
          --laser-camera <d,y,p>  With --capture or --bench: hold the command camera d metres from the flown hull's first
                                  mining laser, at yaw y and pitch p degrees in the hull's frame (yaw 180 looks at the
                                  nose from ahead); with --open laser, from the moment its beam is on
          --align-at <sec>        With --capture or --bench, pilot view: click the align button for a moment this many
                                 seconds after the splash (use with --look <degrees>)
          --computer-off <sec>    With --capture or --bench and --open part-fly: switch the ship's flight computer off
                                  this many seconds after the splash, as its key would (0 to 600)
         --zoom <0.5..8>         With --capture or --bench, pilot view: the camera's distance, as the scroll wheel sets it
          --mount-size <n>        With --open edit-mount and --capture or --bench: hold the cold gas array's ghost in
                                  this size (1, 2 or 3 nozzles a side) instead of the default
          --snap <1|0.5|0.25>     With --open edit-turn (or edit-ion, edit-mirror) and --capture or --bench: the editor's
                                  snap step in cells; under 1 the engine is placed one step over on its face and
                                  selected, so the details panel shows its place
          --rts-script <json>     Private muted capture poses; --rts-seed <n> selects the diagnostic seed
          --target                Pilot view: target the nearest other hull once in space
          --fuel-callout <fuel>   With --capture or --bench: call out the flown hull's tanks of nitrogen, hydrazine or
                                  bipropellant, as a click on that fuel's cell of the fuel row does
          --fuel-tip <fuel>       With --capture or --bench, pilot view: show that fuel's details, as the pointer on
                                  its cell does
          --heat-tip <what>       With --capture or --bench, pilot view: show the boost heat row's details (boost)
                                  or the tooltip of an action group's cell (its digit), as the pointer on it does
          --cut-hull <sec>        Scripted unsaved private local game: cut the flown hull across its middle.
          --cut-part <part>,<sec> Scripted unsaved private local game, with --open part-fly: the flown ship of parts
                                  loses that part of its tree (0 is the command part) that many seconds in; with
                                  --open part-build-edit the workshop then opens on the damaged ship, Repair lit
          --hurt-fleet <sec>      With --capture or --bench: hurt the other owned hulls that many seconds in;
                                  --hurt-kind damaged, broken, or tank (the flown hull loses its last fuel tank)
          --fill-bins <sec>       With --capture or --bench: fill the flown hull's ore bins that many seconds in, so the
                                  ore around it cannot be taken home; --bins-kind full or other (every bin half full of
                                  another ore, which leaves room in kilograms but none for that chunk's ore)
          --social-run <seconds>  Run a headless client script, then exit; uses --join or a private local game
          --player <name>         Player name for the headless script
          --say <text>            Send one everyone-chat line after admission (with --social-run)
          --party-say <text>      Send one party-chat line after forming a party (with --social-run)
          --invite <name>         Invite the first matching roster name once (with --social-run); repeat for more
          --accept-invites        Accept invitations automatically (with --social-run, or with --capture)
          --verbose               Log debug messages
          --help                  Show this text
        """;

    private static int Main(string[] args)
    {
        var options = new AppOptions();
#if DEBUG
        options.Validation = true;
#endif
        var verbose = false;
        var socialScript = new SocialScript();

        for (var i = 0; i < args.Length; i++)
        {
            var hasValue = i + 1 < args.Length;
            switch (args[i])
            {
                case "--start" when hasValue:
                    switch (args[++i])
                    {
                        case "menu":
                            options.StartScreen = Screen.MainMenu;
                            break;
                        case "join":
                            options.StartScreen = Screen.Join;
                            break;
                        case "settings":
                            options.StartScreen = Screen.Settings;
                            break;
                        case "newgame":
                            options.StartScreen = Screen.NewGame;
                            break;
                        case "credits":
                            options.StartScreen = Screen.Credits;
                            break;
                        case "account":
                            options.StartScreen = Screen.Account;
                            break;
                        case "local":
                            options.StartLocalGame = true;
                            break;
                        case "load":
                            options.StartScreen = Screen.LoadWorld;
                            break;
                        case "continue":
                            options.ContinueWorld = true;
                            break;
                        default:
                            return Fail($"Unknown screen: {args[i]}");
                    }

                    break;
                case "--join" when hasValue:
                    {
                        var target = args[++i];
                        var colon = target.LastIndexOf(':');
                        options.JoinPort = ProtocolInfo.DefaultPort;
                        if (colon > 0)
                        {
                            if (!ushort.TryParse(target.AsSpan(colon + 1), out var port) || port == 0)
                                return Fail($"Invalid port in: {target}");
                            options.JoinPort = port;
                            target = target[..colon];
                        }

                        options.JoinHost = target;
                        break;
                    }
                case "--host" when hasValue && Visibilities.TryParse(args[i + 1], out var visibility):
                    options.Hosting.Visibility = visibility;
                    options.StartLocalGame = true;
                    i++;
                    break;
                case "--host-name" when hasValue:
                    if (!ServerNames.TryNormalize(args[++i], out var hostName))
                        return Fail($"A game's name is 1 to {ServerNames.MaxLength} characters: {args[i]}");
                    options.Hosting.Name = hostName;
                    break;
                case "--host-players" when hasValue && int.TryParse(args[i + 1], out var slots) && slots is > 0 and <= 256:
                    options.Hosting.MaxPlayers = slots;
                    i++;
                    break;
                case "--host-port" when hasValue && ushort.TryParse(args[i + 1], out var hostPort) && hostPort > 0:
                    options.Hosting.Port = hostPort;
                    i++;
                    break;
                case "--password" when hasValue:
                    if (!Passwords.IsUsable(args[++i]))
                        return Fail($"A password is 1 to {Passwords.MaxChars} characters.");
                    options.Password = args[i];
                    break;
                case "--save-fault" when hasValue && Enum.TryParse<StoreFault>(args[i + 1], true, out var fault) && fault != StoreFault.None:
                    options.SaveFault = fault;
                    i++;
                    break;
                case "--worlds" when hasValue:
                    options.WorldsRoot = args[++i];
                    break;
                case "--designs" when hasValue:
                    options.DesignsRoot = args[++i];
                    break;
                case "--account-authority" when hasValue:
                    options.AccountAuthority = args[++i];
                    break;
                case "--listing" when hasValue:
                    options.Listing = args[++i];
                    break;
                case "--set" when hasValue:
                    options.WorldSettingArgs.Add(args[++i]);
                    break;
                case "--exhaust-kind" when hasValue && args[i + 1] is "engine" or "hot" or "cold" or "ion":
                    options.ExhaustKind = args[++i];
                    break;
                case "--rock-interior-size" when hasValue && args[i + 1] is "small" or "medium" or "giant":
                    options.RockInteriorSize = args[++i];
                    break;
                case "--rock-interior-resource" when hasValue:
                    options.RockInteriorResource = args[++i];
                    break;
                case "--open" when hasValue && args[i + 1] is "part-fly" or "part-fly-info" or "part-fly-command" or "part-edit" or "part-edit-face" or "part-edit-pad" or "part-edit-tank" or "part-build-face" or "part-edit-fit" or "part-edit-refused" or "part-edit-mirror" or "part-edit-radial" or "part-edit-loose" or "part-edit-slide" or "part-edit-rotate" or "part-edit-length" or "part-edit-bay" or "part-edit-cargo" or "part-edit-laser" or "part-edit-hopper" or "part-edit-bin" or "part-edit-drone-bay" or "part-edit-scanner" or "part-edit-locator" or "part-edit-mast" or "part-edit-search" or "part-edit-load" or "part-edit-full" or "part-edit-hover" or "part-edit-options" or "part-edit-skin" or "part-edit-groups" or "rock-interior" or "exhaust-rock" or "rock-scrape" or "laser" or "laser-command" or "ore" or "action-groups" or "action-groups-popup" or "locator-popup" or "exhaust-shield" or "exhaust-shield-cold" or "command" or "drone" or "map" or "map-ftl" or "map-menu" or "map-hover" or "map-card" or "map-card-near" or "map-card-far" or "map-tilt" or "map-reach" or "map-reach-tilt" or "scan" or "command-fog" or "command-fog-one" or "command-fog-pair" or "command-fog-far" or "command-menu" or "command-menu-fleet" or "command-menu-close" or "command-menu-far" or "info" or "galaxy" or "jump" or "jump-wormhole" or "jump-rift" or "jump-fleet" or "jump-fleet-ahead" or "world-settings" or "menu" or "controls" or "players" or "social" or "friends" or "chat" or "hud" or "edit" or "edit-drone" or "edit-fill" or "edit-fill-done" or "edit-turn" or "edit-rings" or "edit-ion" or "edit-tank" or "edit-cargo" or "cargo" or "edit-rack" or "edit-tank-long" or "edit-tank-slab" or "edit-tank-fuel" or "edit-advanced-locator" or "edit-palette-tip" or "edit-scanner" or "edit-bay" or "drones" or "drone-scan" or "edit-mount" or "edit-laser" or "edit-laser-group" or "edit-mirror" or "edit-box-select" or "edit-select-all" or "edit-menu" or "edit-resize" or "edit-dump" or "edit-discard" or "edit-save" or "edit-load" or "edit-load-confirm" or "new-ship" or "new-ship-refused" or "new-ship-editor" or "new-ship-closed" or "new-part-ship" or "part-build" or "part-build-edit" or "part-build-fly" or "scan-pilot" or "scan-command" or "interface" or "charts" or "pinned-charts" or "cargo-window" or "modules" or "module-command" or "gas" or "pinned-gas" or "leave" or "delete-world" or "delete-incompatible" or "deleted-incompatible":
                    options.OpenView = args[++i];
                    break;
                case "--browser-sample" when hasValue:
                    options.BrowserSample = args[++i] switch
                    {
                        "ready" => BrowserSample.Ready,
                        "loading" => BrowserSample.Loading,
                        "failed" => BrowserSample.Failed,
                        "empty" => BrowserSample.Empty,
                        "off" => BrowserSample.Off,
                        "password" => BrowserSample.Password,
                        _ => BrowserSample.None,
                    };
                    if (options.BrowserSample == BrowserSample.None)
                        return Fail($"Unknown browser sample: {args[i]}");
                    break;
                case "--controls-search" when hasValue:
                    options.ControlsSearch = args[++i];
                    break;
                case "--controls-tab" when hasValue:
                    options.ControlsTab = args[++i];
                    break;
                case "--controls-sample" when hasValue && args[i + 1] is "capture" or "conflict":
                    options.ControlsSample = args[++i];
                    break;
                case "--tips-sample" when hasValue && args[i + 1] is "on" or "stack" or "reset":
                    options.TipsSample = args[++i];
                    break;
                case "--notices-sample" when hasValue && args[i + 1] is "on" or "stack":
                    options.NoticesSample = args[++i];
                    break;
                case "--account-sample" when hasValue && args[i + 1] is "signed-out" or "waiting" or "signed-in" or "friends" or "failed" or "off":
                    options.AccountSample = args[++i];
                    break;
                case "--gas-fixture" when hasValue:
                    if (!int.TryParse(args[++i], out var gasFixture) || gasFixture < 1 || gasFixture > Prospect.Client.Render.GasShaderFixture.OverlayCheck)
                        return Fail("Invalid --gas-fixture: expected 1..13.");
                    options.GasFixture = gasFixture;
                    break;
                case "--gas-quality" when hasValue:
                    if (!Prospect.Client.Render.GasQualityTable.TryParse(args[++i], out var gasQuality))
                        return Fail("Invalid --gas-quality: low, medium, high, ultra.");
                    options.GasQuality = gasQuality;
                    break;
                case "--gas-compare":
                    options.GasCompare = true;
                    break;
                case "--gas-view" when hasValue:
                    options.GasView = args[++i];
                    if (options.GasView is not ("outside" or "inside" or "edge" or "offscreen" or "absent" or "inside-absent" or "pilot-absent" or "pilot" or "pair" or "pair-through" or "ice"))
                        return Fail("Invalid --gas-view: outside, inside, edge, offscreen, absent, inside-absent, pilot-absent, pilot, pair, pair-through, ice.");
                    break;
                case "--gas-flash" when hasValue:
                case "--gas-flash-to" when hasValue:
                    {
                        var option = args[i];
                        if (!float.TryParse(args[++i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var seconds) || !(seconds is >= 0f and <= 60f))
                            return Fail($"Invalid {option}: 0 to 60 seconds into a lightning burst.");
                        if (option == "--gas-flash-to") options.GasFlashTo = seconds;
                        else options.GasFlash = seconds;
                        break;
                    }
                case "--gas-distance" when hasValue:
                case "--gas-distance-to" when hasValue:
                    {
                        var option = args[i];
                        var to = option == "--gas-distance-to";
                        if (!float.TryParse(args[++i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var radii) || !(radii is >= 0.1f and <= 200f))
                            return Fail($"Invalid {option}: a distance of 0.1 to 200 cloud radii.");
                        if (to) options.GasDistanceTo = radii;
                        else options.GasDistance = radii;
                        break;
                    }
                case "--jump-to" when hasValue:
                    {
                        var parts = args[++i].Split(',');
                        if (parts.Length != 3 || !int.TryParse(parts[0], out var x) || !int.TryParse(parts[1], out var y) || !int.TryParse(parts[2], out var z))
                            return Fail($"Invalid jump target: {args[i]} (expected x,y,z)");
                        options.JumpTo = new Prospect.Game.World.SectorCoord(x, y, z);
                        break;
                    }
                case "--charted" when hasValue:
                    if (!int.TryParse(args[++i], out var charted) || charted is < 0 or > 4)
                        return Fail($"Invalid --charted: {args[i]} (expected 0 to 4)");
                    options.ChartedRadius = charted;
                    break;
                case "--sector" when hasValue:
                    {
                        var parts = args[++i].Split(',');
                        if (parts.Length != 3 || !int.TryParse(parts[0], out var x) || !int.TryParse(parts[1], out var y) || !int.TryParse(parts[2], out var z))
                            return Fail($"Invalid sector: {args[i]} (expected x,y,z)");
                        options.SpawnSector = new Prospect.Game.World.SectorCoord(x, y, z);
                        break;
                    }
                case "--size" when hasValue:
                    {
                        var parts = args[++i].Split('x');
                        if (parts.Length != 2 || !int.TryParse(parts[0], out var w) || !int.TryParse(parts[1], out var h) || w < 960 || h < 540)
                            return Fail($"Invalid size: {args[i]} (minimum 960x540)");
                        options.WindowSize = new int2(w, h);
                        break;
                    }
                case "--validation":
                    options.Validation = true;
                    break;
                case "--no-validation":
                    options.Validation = false;
                    break;
                case "--visual-scene" when hasValue:
                    var scene = args[++i].Split(',');
                    if (scene.Length is not (3 or 4) || scene.Length == 4 && scene[3] != "large" || !int.TryParse(scene[0], out var hulls)) return Fail("Expected hulls,activity,view");
                    options.VisualBenchmark = new Prospect.Game.Server.VisualBenchmarkScene(hulls, scene[1], scene[2], scene.Length == 4 && scene[3] == "large");
                    try { options.VisualBenchmark.Validate(); } catch (InvalidDataException e) { return Fail(e.Message); }
                    options.StartLocalGame = true;
                    break;
                case "--bench" when hasValue && float.TryParse(args[i + 1], out var seconds) && seconds is > 0 and <= 600:
                    options.BenchSeconds = seconds;
                    i++;
                    break;
                case "--bench-resize" when hasValue && int.TryParse(args[i + 1], out var resizes) && resizes is > 0 and <= 64:
                    options.BenchResizes = resizes;
                    i++;
                    break;
                case "--capture" when hasValue:
                    options.CapturePath = args[++i];
                    break;
                case "--capture-after" when hasValue && float.TryParse(args[i + 1], out var after) && after >= 0:
                    options.CaptureAfter = after;
                    i++;
                    break;
                case "--capture-count" when hasValue && int.TryParse(args[i + 1], out var captures) && captures is > 0 and <= 400:
                    options.CaptureCount = captures;
                    i++;
                    break;
                case "--capture-every" when hasValue && float.TryParse(args[i + 1], out var every) && every > 0:
                    options.CaptureEvery = every;
                    i++;
                    break;
                case "--rts-seed" when hasValue && ulong.TryParse(args[i + 1], out var rtsSeed):
                    options.RtsSeed = rtsSeed; i++; break;
                case "--rts-script" when hasValue:
                    options.RtsScript = args[++i]; break;
                case "--map-cell" when hasValue && float.TryParse(args[i + 1], out var mapCell) && mapCell is >= 1.4f and <= 190f:
                    options.MapCell = mapCell;
                    i++;
                    break;
                case "--close-map-at" when hasValue && float.TryParse(args[i + 1], out var closeMapAt) && closeMapAt >= 0:
                    options.CloseMapAt = closeMapAt;
                    i++;
                    break;
                case "--cancel-scan-at" when hasValue && float.TryParse(args[i + 1], out var cancelScanAt) && cancelScanAt >= 0:
                    options.CancelScanAt = cancelScanAt;
                    i++;
                    break;
                case "--map-tilt":
                    options.MapTilt = true;
                    break;
                case "--map-hover":
                    options.MapHover = true;
                    break;
                case "--look-height" when hasValue && float.TryParse(args[i + 1], out var lookHeight) && lookHeight is >= -100f and <= 100f:
                    options.LookHeight = lookHeight;
                    i++;
                    break;
                case "--capture-hit-age" when hasValue && float.TryParse(args[i + 1], out var hitAge) && hitAge is >= 0f and <= 1f:
                    options.CaptureHitAge = hitAge;
                    i++;
                    break;
                case "--look" when hasValue && float.TryParse(args[i + 1], out var look):
                    options.LookDegrees = look;
                    i++;
                    break;
                case "--hold-thrust" when hasValue && float.TryParse(args[i + 1], out var holdThrust) && holdThrust is >= -1f and <= 1f:
                    options.HoldThrust = holdThrust;
                    i++;
                    break;
                case "--rock-scrape-radius" when hasValue && float.TryParse(args[i + 1], System.Globalization.CultureInfo.InvariantCulture, out var scrapeRadius) && scrapeRadius is > 0f and <= 100_000f:
                    options.RockScrapeRadius = scrapeRadius;
                    i++;
                    break;
                case "--rock-scrape-standoff" when hasValue && float.TryParse(args[i + 1], System.Globalization.CultureInfo.InvariantCulture, out var scrapeStandoff) && scrapeStandoff is >= 1f and <= 5000f:
                    options.RockScrapeStandoff = scrapeStandoff;
                    i++;
                    break;
                case "--rock-scrape-passes" when hasValue && int.TryParse(args[i + 1], out var scrapePasses) && scrapePasses is >= 1 and <= 100:
                    options.RockScrapePasses = scrapePasses;
                    i++;
                    break;
                case "--rock-scrape-rest" when hasValue && float.TryParse(args[i + 1], System.Globalization.CultureInfo.InvariantCulture, out var scrapeRest) && scrapeRest is >= 0f and <= 600f:
                    options.RockScrapeRest = scrapeRest;
                    i++;
                    break;
                case "--fire-group" when hasValue && int.TryParse(args[i + 1], out var fireGroup) && fireGroup is >= 0 and <= 9:
                    options.FireGroup = fireGroup == 0 ? 10 : fireGroup;
                    i++;
                    break;
                case "--fire-at" when hasValue && float.TryParse(args[i + 1], System.Globalization.CultureInfo.InvariantCulture, out var fireAt) && fireAt is >= 0f and <= 600f:
                    options.FireAt = fireAt;
                    i++;
                    break;
                case "--rock-scrape-distance" when hasValue && float.TryParse(args[i + 1], System.Globalization.CultureInfo.InvariantCulture, out var scrapeDistance) && scrapeDistance is >= 2f and <= 100_000f:
                    options.RockScrapeDistance = scrapeDistance;
                    i++;
                    break;
                case "--drone-scan-camera" when hasValue && TryParseScanCamera(args[i + 1], out var scanCamera):
                    options.DroneScanCamera = scanCamera;
                    i++;
                    break;
                case "--drone-camera" when hasValue && TryParseScanCamera(args[i + 1], out var droneCamera, 0.5f, 80f):
                    options.DroneCamera = droneCamera;
                    i++;
                    break;
                case "--laser-camera" when hasValue && TryParseScanCamera(args[i + 1], out var laserCamera, 0.5f, 80f):
                    options.LaserCamera = laserCamera;
                    i++;
                    break;
                case "--drone-scan-hold" when hasValue && float.TryParse(args[i + 1], System.Globalization.CultureInfo.InvariantCulture, out var scanHold) && scanHold is >= 0f and <= 120f:
                    options.DroneScanHold = scanHold;
                    i++;
                    break;
                case "--drone-scan-camera-at" when hasValue && float.TryParse(args[i + 1], System.Globalization.CultureInfo.InvariantCulture, out var scanCameraAt) && scanCameraAt is >= 0f and <= 600f:
                    options.DroneScanCameraAt = scanCameraAt;
                    i++;
                    break;
                case "--fly-parts":
                    options.FlyParts = true;
                    break;
                case "--fly-blocks":
                    options.FlyBlocks = true;
                    break;
                case "--part-covers":
                    options.PartCovers = true;
                    break;
                case "--part-groups" when hasValue && args[i + 1].Split(',') is { Length: >= 1 and <= 64 } partGroups
                    && Array.TrueForAll(partGroups, group => int.TryParse(group, out var number) && Prospect.Game.World.ActionGroups.Valid(number)):
                    options.PartGroups = Array.ConvertAll(partGroups, int.Parse);
                    i++;
                    break;
                case "--cold-cloud":
                    options.ColdCloud = true;
                    break;
                case "--bench-sky" when hasValue && args[i + 1] is "drift" or "jump":
                    options.SkyBench = args[i + 1] == "drift" ? Diagnostics.SkyBench.Drift : Diagnostics.SkyBench.Jump;
                    i++;
                    break;
                case "--workers" when hasValue && int.TryParse(args[i + 1], out var jobWorkers) && jobWorkers is >= 1 and <= 16:
                    options.Workers = jobWorkers;
                    i++;
                    break;
                case "--sky-drift" when hasValue && float.TryParse(args[i + 1], System.Globalization.CultureInfo.InvariantCulture, out var skyDrift) && skyDrift is >= 0.01f and <= 8f:
                    options.SkyDrift = skyDrift;
                    i++;
                    break;
                case "--coast" when hasValue && float.TryParse(args[i + 1], out var coastSpeed) && coastSpeed is >= 0f and <= 400f:
                    options.CoastSpeed = coastSpeed;
                    i++;
                    break;
                case "--ram" when hasValue && float.TryParse(args[i + 1], out var ramSpeed) && ramSpeed is >= 0f and <= 100f:
                    options.RamSpeed = ramSpeed;
                    i++;
                    break;
                case "--break-shield" when hasValue && float.TryParse(args[i + 1], out var breakAt) && breakAt is >= 0f and <= 600f:
                    options.BreakShieldSeconds = breakAt;
                    i++;
                    break;
                case "--drone-recall" when hasValue && float.TryParse(args[i + 1], out var recallAt) && recallAt is >= 2f and <= 600f:
                    options.DroneRecallSeconds = recallAt;
                    i++;
                    break;
                case "--drone-fetch" when hasValue && float.TryParse(args[i + 1], out var fetchAt) && fetchAt is >= 2f and <= 600f:
                    options.DroneFetchSeconds = fetchAt;
                    i++;
                    break;
                case "--drone-autopickup" when hasValue && float.TryParse(args[i + 1], out var autoAt) && autoAt is >= 2f and <= 600f:
                    options.DroneAutoPickupSeconds = autoAt;
                    i++;
                    break;
                case "--drone-ores" when hasValue && float.TryParse(args[i + 1], out var oresAt) && oresAt is >= 2f and <= 600f:
                    options.DroneOresSeconds = oresAt;
                    i++;
                    break;
                case "--ore-window":
                    options.OreWindow = true;
                    break;
                case "--drone-popup":
                    options.DronePopup = true;
                    break;
                case "--locator-ores" when hasValue:
                    options.LocatorOres = args[++i];
                    break;
                case "--locator-diameter" when hasValue && args[i + 1].Split(',') is { Length: 2 } halves
                    && int.TryParse(halves[0], out var locatorMin) && int.TryParse(halves[1], out var locatorMax)
                    && locatorMin is >= 0 and <= ushort.MaxValue && locatorMax is >= 0 and <= ushort.MaxValue && locatorMin <= (locatorMax == 0 ? ushort.MaxValue : locatorMax):
                    options.LocatorMinMetres = locatorMin;
                    options.LocatorMaxMetres = locatorMax;
                    i++;
                    break;
                case "--jettison" when hasValue && float.TryParse(args[i + 1], out var jettisonAt) && jettisonAt is >= 4f and <= 600f:
                    options.JettisonSeconds = jettisonAt;
                    i++;
                    break;
                case "--container-sheet" when hasValue && int.TryParse(args[i + 1], out var sheet) && sheet is >= 0 and < 8:
                    options.ContainerSheet = sheet;
                    i++;
                    break;
                case "--ore-sheet":
                    options.OreSheet = true;
                    break;
                case "--part-sheet":
                    options.PartSheet = true;
                    break;
                case "--part-class" when hasValue:
                    options.PartClass = args[i + 1];
                    i++;
                    break;
                case "--part-role" when hasValue:
                    options.PartRole = args[++i];
                    break;
                case "--part-nodes": options.Preview.Nodes = true; break;
                case "--part-com": options.Preview.Mass = true; break;
                case "--part-mirror": options.Preview.Mirror = true; break;
                case "--part-refused": options.Preview.Refused = true; break;
                case "--part-ghost" when hasValue: options.Preview.Ghost = args[++i]; break;
                case "--part-target" when hasValue: options.Preview.Target = args[++i]; break;
                case "--part-select" when hasValue && int.TryParse(args[i + 1], out var selectedPart) && selectedPart >= 0:
                    options.Preview.Selected = selectedPart; i++; break;
                case "--part-hover" when hasValue && int.TryParse(args[i + 1], out var hoveredPart) && hoveredPart >= 0:
                    options.Preview.Hovered = hoveredPart; i++; break;
                case "--part-ship" when hasValue:
                    options.PartShip = args[i + 1];
                    i++;
                    break;
                case "--part-camera" when hasValue && TryParseScanCamera(args[i + 1], out var partCamera, 0.5f, 89f):
                    options.PartCamera = partCamera;
                    i++;
                    break;
                case "--cargo-wide":
                    options.CargoWide = true;
                    break;
                case "--hover-container" when hasValue && args[i + 1] is "stowed" or "free":
                    options.HoverContainer = args[i + 1];
                    i++;
                    break;
                case "--hover-chunk":
                    options.HoverChunk = true;
                    break;
                case "--cargo-sample":
                    options.CargoSample = true;
                    break;
                case "--cargo-tab" when hasValue && args[i + 1] is "containers" or "ore":
                    options.CargoTab = args[i + 1];
                    i++;
                    break;
                case "--cut-hull" when hasValue && float.TryParse(args[i + 1], out var cutAt) && cutAt is >= 0f and <= 600f:
                    options.HurtFleetSeconds = cutAt;
                    options.CutHull = true;
                    i++;
                    break;
                case "--cut-part" when hasValue && args[i + 1].Split(',') is { Length: 2 } cut
                    && int.TryParse(cut[0], out var cutPart) && cutPart is >= 0 and < 1024
                    && float.TryParse(cut[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var cutPartAt) && cutPartAt is >= 0f and <= 600f:
                    options.HurtFleetSeconds = cutPartAt;
                    options.CutPart = cutPart;
                    i++;
                    break;
                case "--hurt-fleet" when hasValue && float.TryParse(args[i + 1], out var hurtAt) && hurtAt is >= 0f and <= 600f:
                    options.HurtFleetSeconds = hurtAt;
                    i++;
                    break;
                case "--fill-bins" when hasValue && float.TryParse(args[i + 1], out var fillAt) && fillAt is >= 0f and <= 600f:
                    options.FillBinsSeconds = fillAt;
                    i++;
                    break;
                case "--bins-kind" when hasValue && args[i + 1] is "full" or "other":
                    options.FillBinsOther = args[i + 1] == "other";
                    i++;
                    break;
                case "--hurt-kind" when hasValue && (args[i + 1] is "damaged" or "broken" or "tank" or "cargo"):
                    options.HurtFleetBroken = args[i + 1] == "broken";
                    options.HurtFleetTank = args[i + 1] == "tank";
                    options.HurtFleetCargo = args[i + 1] == "cargo";
                    i++;
                    break;
                case "--fuel-callout" when hasValue && ParseFuel(args[i + 1]) is var called and not Prospect.Game.World.FuelKind.None:
                    options.FuelCallout = called;
                    i++;
                    break;
                case "--fuel-tip" when hasValue && ParseFuel(args[i + 1]) is var tipped and not Prospect.Game.World.FuelKind.None:
                    options.FuelTip = tipped;
                    i++;
                    break;
                case "--heat-tip" when hasValue && (args[i + 1] == "boost" || args[i + 1].Length == 1 && char.IsAsciiDigit(args[i + 1][0])):
                    // A digit is the key of the group: 0 is the tenth.
                    options.HeatTip = args[i + 1] == "boost" ? 0 : args[i + 1][0] == '0' ? 10 : args[i + 1][0] - '0';
                    i++;
                    break;
                case "--thrust" when hasValue && Prospect.Client.World.ScriptedThrust.TryParse(args[i + 1], out var thrust):
                    options.Thrust = thrust;
                    i++;
                    break;
                case "--align-lock":
                    options.AlignLock = true;
                    break;
                case "--computer-off" when hasValue && float.TryParse(args[i + 1], out var computerOffAt) && computerOffAt is >= 0f and <= 600f:
                    options.ComputerOffAt = computerOffAt;
                    i++;
                    break;
                case "--align-at" when hasValue && float.TryParse(args[i + 1], out var alignAt) && alignAt is >= 0f and <= 600f:
                    options.AlignAt = alignAt;
                    i++;
                    break;
                case "--zoom" when hasValue && float.TryParse(args[i + 1], out var zoom) && zoom is >= 0.5f and <= 8f:
                    options.Zoom = zoom;
                    i++;
                    break;
                case "--mount-size" when hasValue && int.TryParse(args[i + 1], out var mountSize) && mountSize is >= 1 and <= Prospect.Game.World.MountSpec.MaxSize:
                    options.MountSize = mountSize;
                    i++;
                    break;
                case "--snap" when hasValue && args[i + 1] is "1" or "0.5" or "0.25":
                    options.Snap = args[i + 1] switch { "1" => 4, "0.5" => 2, _ => 1 };
                    i++;
                    break;
                case "--thrust-at" when hasValue && float.TryParse(args[i + 1], out var thrustAt) && thrustAt is >= 0f and <= 600f:
                    options.ThrustAt = thrustAt;
                    i++;
                    break;
                case "--thrust-until" when hasValue && float.TryParse(args[i + 1], out var thrustUntil) && thrustUntil is >= 0f and <= 600f:
                    options.ThrustUntil = thrustUntil;
                    i++;
                    break;
                case "--look-to" when hasValue && float.TryParse(args[i + 1], out var lookTo):
                    options.LookToDegrees = lookTo;
                    i++;
                    break;
                case "--social-run" when hasValue && int.TryParse(args[i + 1], out var seconds) && seconds is > 0 and <= 3600:
                    socialScript.Seconds = seconds; i++; break;
                case "--player" when hasValue:
                    socialScript.Name = args[++i]; break;
                case "--say" when hasValue:
                    socialScript.Say = args[++i]; break;
                case "--party-say" when hasValue:
                    socialScript.PartySay = args[++i]; break;
                case "--invite" when hasValue:
                    socialScript.Invite.Add(args[++i]); break;
                case "--accept-invites":
                    socialScript.Accept = true; options.AcceptInvites = true; break;
                case "--target-rock":
                    options.TargetRock = true;
                    break;
                case "--module" when hasValue && args[i + 1] is "gas" or "asteroid" or "locator":
                    options.ModuleRun = args[++i];
                    break;
                case "--bench-no-fps-target":
                    options.BenchNoFpsTarget = true;
                    break;
                case "--module-repeat":
                    options.ModuleRepeat = true;
                    break;
                case "--module-at" when hasValue && float.TryParse(args[i + 1], out var moduleAt) && moduleAt >= 0:
                    options.ModuleAt = moduleAt;
                    i++;
                    break;
                case "--target":
                    options.TargetNearest = true;
                    break;
                case "--verbose":
                    verbose = true;
                    break;
                case "--help" or "-h":
                    Console.WriteLine(Usage);
                    return 0;
                default:
                    return Fail($"Unknown or incomplete option: {args[i]}");
            }
        }

        if (options.OpenView?.StartsWith("part-edit", StringComparison.Ordinal) == true &&
            (!options.StartLocalGame && options.BenchSeconds <= 0 || options.JoinHost != null || options.Hosting.Visibility != ServerVisibility.Private || (options.CapturePath == null && options.BenchSeconds <= 0)))
            return Fail("Part workshop samples require a private local capture or benchmark.");
        if (options.OpenView == "rock-interior" && options.CapturePath is null)
            return Fail("--open rock-interior works only with --capture.");

        if (options.OpenView == "exhaust-rock" && options.CapturePath is null && options.BenchSeconds <= 0)
            return Fail("--open exhaust-rock works only with --capture or --bench.");

        if ((options.JumpTo is not null || options.OpenView == "jump-fleet-ahead") && options.CapturePath is null && options.BenchSeconds <= 0)
            return Fail("--jump-to and --open jump-fleet-ahead work only with --capture or --bench.");

        if ((options.MapTilt || options.MapHover) && (options.OpenView != "scan" || (options.CapturePath is null && options.BenchSeconds <= 0)))
            return Fail("--map-tilt and --map-hover work only with --open scan and --capture or --bench.");

        if (options.MapCell is not null && options.CapturePath is null && options.BenchSeconds <= 0)
            return Fail("--map-cell works only with --capture or --bench.");

        if (options.CloseMapAt is not null && options.CapturePath is null && options.BenchSeconds <= 0)
            return Fail("--close-map-at works only with --capture or --bench.");

        if (options.CancelScanAt is not null && options.CapturePath is null && options.BenchSeconds <= 0)
            return Fail("--cancel-scan-at works only with --capture or --bench.");

        if ((options.TargetRock || options.ModuleRun is not null) && options.CapturePath is null && options.BenchSeconds <= 0)
            return Fail("--target-rock and --module work only with --capture or --bench.");

        if (options.BenchNoFpsTarget && options.BenchSeconds <= 0)
            return Fail("--bench-no-fps-target works only with --bench.");

        if (options.ModuleRepeat && (options.ModuleRun is null || options.BenchSeconds <= 0))
            return Fail("--module-repeat works only with --bench and --module.");

        if (options.GasFixture > 0 && (options.CapturePath is null || options.BenchSeconds > 0))
            return Fail("--gas-fixture works only with --capture, without --bench.");

        if ((options.GasDistance is not null || options.GasDistanceTo is not null) && options.GasView is not ("outside" or "absent" or "pair" or "pair-through" or "ice"))
            return Fail("--gas-distance works only with --gas-view outside, absent, pair, pair-through or ice.");
        if ((options.GasFlash is not null || options.GasFlashTo is not null) && options.CapturePath is null && options.BenchSeconds <= 0)
            return Fail("--gas-flash works only with --capture or --bench.");
        if (options.GasFlashTo is not null && options.GasFlash is null)
            return Fail("--gas-flash-to needs --gas-flash.");
        if (options.GasDistanceTo is not null && options.GasDistance is null)
            return Fail("--gas-distance-to needs --gas-distance.");
        if (options.GasQuality is not null && options.CapturePath is null && options.BenchSeconds <= 0)
            return Fail("--gas-quality works only with --capture or --bench.");
        if (options.GasCompare && options.CapturePath is null)
            return Fail("--gas-compare works only with --capture.");
        if (options.GasView is not null && (options.CapturePath is null && options.BenchSeconds <= 0))
            return Fail("--gas-view works only with --capture or --bench.");

        if (options.BenchResizes > 0 && (options.BenchSeconds <= 0 || options.VisualBenchmark is not null))
            return Fail("--bench-resize works only with --bench, without --visual-scene.");

        if (options.FireGroup is not null && options.CapturePath is null && options.BenchSeconds <= 0)
            return Fail("--fire-group works only with --capture or --bench: it holds the fire button.");

        if (options.OpenView is "laser" or "laser-command" or "ore" && (options.CapturePath is null && options.BenchSeconds <= 0 || options.JoinHost is not null || options.Hosting.Visibility != ServerVisibility.Private || options.WorldsRoot is not null))
            return Fail("--open laser and --open ore work only with --capture or --bench, in an unsaved private local game.");

        if (options.PartCovers && !options.PartBuild && options.OpenView?.StartsWith("part-edit", StringComparison.Ordinal) != true)
            return Fail("--part-covers works only with the part-edit and part-build views.");

        if (options.PartGroups is not null && (!options.PartBuild || options.OpenView == "new-part-ship"))
            return Fail("--part-groups works only with the part-build views.");

        if (options.PartBuild && (options.CapturePath is null && options.BenchSeconds <= 0 || options.JoinHost is not null || options.Hosting.Visibility != ServerVisibility.Private || options.WorldsRoot is not null))
            return Fail("--open new-part-ship and --open part-build work only with --capture or --bench, in an unsaved private local game.");

        if (options.FlyParts && options.FlyBlocks)
            return Fail("--fly-parts and --fly-blocks ask for two ships: give one.");

        if (options.ShipAsked && (options.CapturePath is null && options.BenchSeconds <= 0 || options.JoinHost is not null || options.Hosting.Visibility != ServerVisibility.Private))
            return Fail("--open part-fly, --fly-parts and --fly-blocks work only with --capture or --bench, in a private local game.");

        if (options.OpenView is "rock-scrape" or "drone-scan" && (options.CapturePath is null && options.BenchSeconds <= 0 || options.JoinHost is not null || options.Hosting.Visibility != ServerVisibility.Private || options.WorldsRoot is not null))
            return Fail("--open rock-scrape and --open drone-scan work only with --capture or --bench, in an unsaved private local game.");

        if (options.OpenView is "action-groups" or "action-groups-popup" && options.CapturePath is null && options.BenchSeconds <= 0)
            return Fail("--open action-groups and action-groups-popup work only with --capture or --bench.");

        if (options.SkyDrift is not null && options.CapturePath is null && options.BenchSeconds <= 0)
            return Fail("--sky-drift works only with --capture or --bench.");
        if (options.SkyBench != Diagnostics.SkyBench.None && options.BenchSeconds <= 0)
            return Fail("--bench-sky works only with --bench.");
        if (options.Workers is not null && options.CapturePath is null && options.BenchSeconds <= 0)
            return Fail("--workers works only with --capture or --bench.");

        if (options.HoldThrust is not null && options.CapturePath is null && options.BenchSeconds <= 0)
            return Fail("--hold-thrust works only with --capture or --bench: it replaces the pilot's forward key.");

        if ((options.BreakShieldSeconds is not null || options.RamSpeed is not null || options.CoastSpeed is not null || options.ColdCloud) && (options.CapturePath is null && options.BenchSeconds <= 0 || options.JoinHost is not null || options.Hosting.Visibility != ServerVisibility.Private || options.WorldsRoot is not null))
            return Fail("--break-shield, --ram, --coast and --cold-cloud work only with --capture or --bench, in an unsaved private local game.");

        if ((options.Thrust is not null || options.Zoom is not null || options.LookHeight is not null || options.CaptureHitAge is not null || options.MountSize is not null || options.Snap is not null) && options.CapturePath is null && options.BenchSeconds <= 0)
            return Fail("--thrust, --zoom, --mount-size and --snap work only with --capture or --bench.");

        if ((options.FuelCallout != Prospect.Game.World.FuelKind.None || options.FuelTip != Prospect.Game.World.FuelKind.None) && options.CapturePath is null && options.BenchSeconds <= 0)
            return Fail("--fuel-callout and --fuel-tip work only with --capture or --bench.");

        if (options.HeatTip is not null && options.CapturePath is null && options.BenchSeconds <= 0)
            return Fail("--heat-tip works only with --capture or --bench.");

        if (options.JettisonSeconds is not null && (options.CapturePath is null && options.BenchSeconds <= 0 || options.JoinHost is not null
            || options.Hosting.Visibility != ServerVisibility.Private || options.WorldsRoot is not null || options.OpenView is not ("cargo" or "edit-cargo")))
            return Fail("--jettison requires --capture or --bench and --open cargo or edit-cargo in an unsaved private local game.");

        if (options.DroneFetchSeconds is not null && (options.JettisonSeconds is null || options.OpenView != "cargo"))
            return Fail("--drone-fetch requires --jettison and --open cargo.");

        if (options.DroneAutoPickupSeconds is not null && (options.CapturePath is null && options.BenchSeconds <= 0 || options.JoinHost is not null
            || options.Hosting.Visibility != ServerVisibility.Private || options.WorldsRoot is not null))
            return Fail("--drone-autopickup requires --capture or --bench in an unsaved private local game.");

        if (options.DroneOresSeconds is not null && (options.CapturePath is null && options.BenchSeconds <= 0 || options.JoinHost is not null
            || options.Hosting.Visibility != ServerVisibility.Private || options.WorldsRoot is not null))
            return Fail("--drone-ores requires --capture or --bench in an unsaved private local game.");

        if (options.OreWindow && (options.CapturePath is null || options.OpenView != "ore"))
            return Fail("--ore-window works only with --capture and --open ore.");

        if (options.CargoTab is not null && (options.CapturePath is null || options.OpenView is not ("cargo-window" or "ore")))
            return Fail("--cargo-tab works only with --capture and --open cargo-window or ore.");

        if (options.DronePopup && options.CapturePath is null && options.BenchSeconds <= 0)
            return Fail("--drone-popup works only with --capture or --bench.");

        if ((options.LocatorOres is not null || options.LocatorMinMetres is not null)
            && options.CapturePath is null && options.BenchSeconds <= 0)
            return Fail("--locator-ores and --locator-diameter work only with --capture or --bench.");

        if (options.OreSheet && options.CapturePath is null && options.BenchSeconds <= 0)
            return Fail("--ore-sheet works only with --capture or --bench.");

        if (options.ContainerSheet is not null && options.CapturePath is null && options.BenchSeconds <= 0)
            return Fail("--container-sheet works only with --capture or --bench.");

        if (options.Preview.Active && options.PartShip is null) return Fail("Part previews require --part-ship.");
        if ((options.Preview.Mirror || options.Preview.Refused || options.Preview.Target is not null) && options.Preview.Ghost is null) return Fail("--part-mirror, --part-target and --part-refused require --part-ghost id[:size].");
        if ((options.PartSheet || options.PartShip is not null || options.PartCamera is not null || options.PartClass is not null) && options.CapturePath is null && options.BenchSeconds <= 0)
            return Fail("--part-sheet, --part-class, --part-ship and --part-camera work only with --capture or --bench.");
        if ((options.PartClass is not null || options.PartRole is not null) && !options.PartSheet)
            return Fail("--part-class and --part-role need --part-sheet.");

        if (options.PartSheet && options.PartShip is not null)
            return Fail("--part-sheet and --part-ship cannot be used together.");

        if ((options.CargoWide || options.HoverContainer is not null) && (options.CapturePath is null && options.BenchSeconds <= 0 || options.JoinHost is not null
            || options.Hosting.Visibility != ServerVisibility.Private || options.WorldsRoot is not null || options.OpenView is not ("cargo" or "edit-cargo")))
            return Fail("--cargo-wide and --hover-container require --capture or --bench and --open cargo or edit-cargo in an unsaved private local game.");

        if (options.HoverChunk && (options.CapturePath is null && options.BenchSeconds <= 0 || options.JoinHost is not null
            || options.Hosting.Visibility != ServerVisibility.Private || options.WorldsRoot is not null || options.OpenView is not ("ore" or "laser" or "laser-command")))
            return Fail("--hover-chunk requires --capture or --bench and --open ore, laser or laser-command in an unsaved private local game.");

        if (options.CargoSample && (options.CapturePath is null && options.BenchSeconds <= 0 || options.JoinHost is not null
            || options.Hosting.Visibility != ServerVisibility.Private || options.WorldsRoot is not null || options.OpenView != "cargo-window"))
            return Fail("--cargo-sample requires --capture or --bench and --open cargo-window in an unsaved private local game.");

        if (options.HurtFleetSeconds is not null && (options.CapturePath is null && options.BenchSeconds <= 0 || options.JoinHost is not null || options.Hosting.Visibility != ServerVisibility.Private || options.WorldsRoot is not null))
            return Fail("--hurt-fleet works only with --capture or --bench, in an unsaved private local game.");

        if ((options.FillBinsSeconds is not null || options.FillBinsOther) && (options.CapturePath is null && options.BenchSeconds <= 0 || options.JoinHost is not null || options.Hosting.Visibility != ServerVisibility.Private || options.WorldsRoot is not null))
            return Fail("--fill-bins and --bins-kind work only with --capture or --bench, in an unsaved private local game.");

        if (options.RtsSeed is not null && options.RtsScript is null) return Fail("--rts-seed requires --rts-script.");
        if (options.RtsScript is not null && (options.CapturePath is null || options.BenchSeconds > 0 || options.JoinHost is not null || options.Hosting.Visibility != ServerVisibility.Private))
            return Fail("--rts-script requires --capture and private local play, without --bench.");

        if (options.VisualBenchmark is not null && (options.BenchSeconds <= 0 && options.CapturePath is null || options.JoinHost is not null || options.Hosting.Visibility != ServerVisibility.Private))
            return Fail("--visual-scene requires --bench or --capture and private local play.");

        // A sample stands in for the account service only where nobody can act on it.
        if (options.AccountSample is not null && options.CapturePath is null && options.BenchSeconds <= 0)
            return Fail("--account-sample works only with --capture or --bench.");

        // The Controls screens take their search, tab and sample from the command line only in a scripted run.
        if ((options.ControlsSearch is not null || options.ControlsTab is not null || options.ControlsSample is not null)
            && (options.OpenView != "controls" || (options.CapturePath is null && options.BenchSeconds <= 0)))
            return Fail("--controls-search, --controls-tab and --controls-sample work only with --open controls and --capture or --bench.");
        if (options.ControlsSample is not null && options.StartScreen != Screen.Settings)
            return Fail("--controls-sample works only with --start settings.");

        // Tips show in a scripted run only where the run asks for them; the reset question lives on Settings.
        if (options.TipsSample is not null && options.CapturePath is null && options.BenchSeconds <= 0)
            return Fail("--tips-sample works only with --capture or --bench.");
        if (options.NoticesSample is not null && options.CapturePath is null && options.BenchSeconds <= 0)
            return Fail("--notices-sample works only with --capture or --bench.");
        if (options.TipsSample == "reset" && options.StartScreen != Screen.Settings)
            return Fail("--tips-sample reset works only with --start settings.");

        // The delete views act on a folder of worlds of the capture's own, never on the player's.
        if (options.OpenView is "delete-world" or "delete-incompatible" or "deleted-incompatible"
            && (options.StartScreen != Screen.LoadWorld || options.CapturePath is null || options.WorldsRoot is null))
            return Fail("--open delete-world, delete-incompatible and deleted-incompatible work only with --start load, --capture and --worlds.");

        // A broken store is for captures of what the player is told, in a folder of the capture's own.
        if (options.DesignsRoot is not null && options.CapturePath is null && options.BenchSeconds <= 0)
            return Fail("--designs works only with --capture or --bench.");
        if (options.OpenView is "edit-save" or "edit-load" or "edit-load-confirm" && (options.DesignsRoot is null || options.CapturePath is null))
            return Fail("--open edit-save, edit-load and edit-load-confirm work only with --capture and --designs.");
        if (options.SaveFault != StoreFault.None && (options.CapturePath is null || options.WorldsRoot is null))
            return Fail("--save-fault works only with --capture and --worlds.");

        // The New Game screen shows the hosting --host asked for and lets the player start it from there.
        if (options.StartScreen == Screen.NewGame)
            options.StartLocalGame = false;

        // A diagnostic run is an unsaved private local game started at launch: it never lists, opens, creates or
        // saves a world, and never leaves to the menu, so its measurement ends with its own world.
        var diagnostic = options.RtsScript is not null || options.VisualBenchmark is not null;
        if (diagnostic && (options.WorldsRoot is not null || options.ContinueWorld || options.SaveFault != StoreFault.None || options.OpenView == "leave"
            || options.StartScreen != Screen.MainMenu || (!options.StartLocalGame && options.BenchSeconds <= 0)))
            return Fail("--rts-script and --visual-scene need a new private local game (--start local or --bench), without --worlds, --save-fault, --start continue, load or newgame, or --open leave.");

        if (options.ChartedRadius > 0 && ((options.CapturePath is null && options.BenchSeconds <= 0) || options.WorldsRoot is not null))
            return Fail("--charted works only with --capture or --bench, without --worlds.");

        // The password may come from the environment instead, where a process list does not show it.
        if (options.Password is null && Environment.GetEnvironmentVariable("PROSPECT_PASSWORD") is { Length: > 0 } fromEnvironment)
        {
            if (!Passwords.IsUsable(fromEnvironment))
                return Fail($"PROSPECT_PASSWORD: a password is 1 to {Passwords.MaxChars} characters.");
            options.Password = fromEnvironment;
        }

        Logs.Initialize(verbose ? LogLevel.Debug : LogLevel.Information);
        PreciseSleep.EnableHighResolutionTimer();

        // BRUTAL's job runners borrow thread-pool threads; make sure enough exist up front so the first burst of
        // jobs does not wait on the pool's slow thread injection.
        ThreadPool.GetMinThreads(out var workers, out var completion);
        ThreadPool.SetMinThreads(Math.Max(workers, Environment.ProcessorCount), completion);

        try
        {
            if (socialScript.Seconds > 0) return socialScript.Run(options);
            using var app = new App(options);
            app.Run();
            return app.ExitCode;
        }
        catch (InvalidDataException e)
        {
            // Content or a world setting given with --set that cannot be used: the message says which and why.
            Logs.App.Error(e.Message);
            Console.Error.WriteLine(e.Message);
            return 1;
        }
        catch (Exception e)
        {
            // The console logger writes from a background queue that the exit can cut off, so a fatal error also
            // goes straight to stderr.
            Logs.App.Error($"Fatal: {e}");
            Console.Error.WriteLine($"Fatal: {e}");
            return 1;
        }
    }

    /// <summary>A fuel as the command line names it, or none for any other word.</summary>
    private static Prospect.Game.World.FuelKind ParseFuel(string name) => name switch
    {
        "nitrogen" => Prospect.Game.World.FuelKind.Nitrogen,
        "hydrazine" => Prospect.Game.World.FuelKind.Hydrazine,
        "bipropellant" => Prospect.Game.World.FuelKind.Bipropellant,
        _ => Prospect.Game.World.FuelKind.None,
    };

    /// <summary>A command camera for the drone scan capture, "distance,yaw,pitch" in metres and degrees.</summary>
    private static bool TryParseScanCamera(string text, out System.Numerics.Vector3 camera, float nearest = 2f, float highest = 0f)
    {
        camera = default;
        var parts = text.Split(',');
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        if (parts.Length != 3 || !float.TryParse(parts[0], culture, out var distance) || !float.TryParse(parts[1], culture, out var yaw) || !float.TryParse(parts[2], culture, out var pitch))
            return false;
        if (distance < nearest || distance > 100_000f || yaw is < -360f or > 360f || pitch < -90f || pitch > highest)
            return false;
        camera = new System.Numerics.Vector3(distance, yaw, pitch);
        return true;
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine($"{message}\n\n{Usage}");
        return 2;
    }
}
