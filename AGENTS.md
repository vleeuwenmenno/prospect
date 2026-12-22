# PROSPECT: notes for agents

A multiplayer space sandbox in C# on .NET 10, built on the BRUTAL framework (Vulkan, GLFW, Dear ImGui, RakNet).
`README.md` describes what exists, the controls and the layout. This file is how to work on it.

## docs/

Read `docs/*.md` before designing or building a feature. They say where the game is going; this file says how
to work.

- `docs/direction.md`: what the game is, what is decided, what is still open, networking goals.
- `docs/blocks-at-scale.md`: large ships of parts: data, limits, network, collision, shields.
- `docs/listing-server.md`: the listing server: its HTTP contract for the game side, configuration, deployment.
- `docs/hosting.md`: visibility, hosting a local game, the password handshake, the game's side of the listing server.
- `docs/releasing.md`: release tags, the workflow, the container images and how to run them.
- `docs/save-foundation.md`: saved worlds: the snapshot, the store contract, limits, the world clock, closing.
- `docs/windows.md`: interface mode (`Tab`), the windows and their pins, the Charts window.
- `docs/controls.md`: the Controls screens, tabs, search, remapping, clashes and their limits.
- `docs/world-generation.md`: fields and clouds in world space: anchors, which sector takes a rock, the gas query.
- `docs/roadmap/drones-mining.md`: drones, rock edits, interiors and mining lasers: decided, built, open.
- `docs/roadmap/mining-rework.md`: the rework of mining, ore collection and ship parts; overrides the page above where they differ.
- `docs/roadmap/ships-rework.md`: ships as trees of parts; the current focus. Overrides the block and editor pages.
- `docs/roadmap/stations.md`: player-built stations and the projector that builds them; not started.
- `docs/roadmap/world-filling.md`: the real-galaxy sky, rogue giants, dust lanes, comets, ice belts, bigger gas.
- An item under "Open" is not decided. Ask; do not guess and build.
- When a decision is made in conversation, move it from "Open" to "Decided" in the same change.

How to write docs here. The reader has ADHD:

- Lead with the point. One idea per line. Short sections.
- Lists of five or fewer. Split longer ones.
- Separate decided from open. Never mix them.
- Leave nothing important out, and add nothing that is not needed. No essays, no history.

## Commands

Use the Makefile, not raw `dotnet` commands.

| Command | Use |
| --- | --- |
| `make setup` | First run on a machine: system packages for the OS (Vulkan; MoltenVK on macOS), the .NET SDK into `~/.dotnet`, restore. `make doctor` checks the toolchain and GPU. |
| `make check` | Formatting, warnings-as-errors build and all tests. Must pass before work is called done. Takes about two minutes. |
| `make bench` | Release benchmarks: an empty scene and resizing (`--bench-resize`) in the Starter, then the workshop with 128 parts and mirror ghosts (`part-edit-full`, four measured seconds after four for scripted edits and workers to settle). Then, on the Freighter (`--fly-parts --open cargo --jettison 5`), 25 s of cargo: jettison, drift, tractor pull and stow; it also fails unless the container was seen loose and is back in the hold. Then 25 s of drones on the Surveyor: launch, hold station, recall and dock (`--fly-parts --open drones --drone-recall 12 --sector -5,0,0`); it also fails unless a drone was seen out and the bay is full again. Then 30 s of a drone scan (`--fly-parts --open drone-scan`); it also fails unless the result arrived. Then 50 s of a drone fetch on a copy fitted by `tools/prepare_drone_fetch_capture.py`. Then 14 s of a rock being scraped thirty passes (`--open rock-scrape`): edits, bricks and patch rebuilds on every thread; it also fails unless all 480 edits came back from the server and the patch was rebuilt and is drawn. Then, on the Miner (its two lasers in group 1), 16 s of a laser cutting a 199 m rock (`--fly-parts --open laser --rock-scrape-radius 100`); it also fails unless a beam was seen, eight scrapes came back and a chunk broke off. Then 25 s of ore collection (`--fly-parts --open ore`): the same cut with the tractor beams leading chunks into the hopper; it also fails unless a beam held a chunk and a bin holds ore. Then 12 s of the Starter under boost (`--open part-fly --thrust forward,boost`): the server's part step, the client's prediction, its parts and plumes drawn; it also fails unless every part was drawn from a built model and the ship moved. Then 38 s of the Skiff through a jump (`--bench-sky jump --open jump --fly-parts`; it charges for 12.5 s and is through about 33 s in): it also fails unless it arrived, drawn from its parts. Last, the sky in the Starter: 24 s of rebakes on one worker and 16 s on the machine's own (`--bench-sky drift`), then 38 s through its jump (`--bench-sky jump --open jump`; it charges for 12 s and is through about 35 s in, as the Skiff); see "The sky" for what they fail on. Fails under 144 fps or on any managed allocation in the frame loop. Run it after touching anything that executes every frame or every tick. |
| `make bench-scans` | Release benchmark with each module scan type repeating (gas, asteroid, locator) on the Surveyor (`--fly-parts`), on a copy of the build whose scans and cooldowns are short (`tools/prepare_scan_bench.py`, which shortens every scanner part). Fails on any managed allocation on any thread, or under five completed scans. Run it after touching module scans, their server worker or the module interface. |
| `make bench-gas` | Release benchmark inside gas clouds (ordinary from inside, pilot and command view, huge, lightning, cold, inside a pair). Fails under 144 fps or on any managed allocation. Run it after touching the gas shaders or how gas is drawn. |
| `make run ARGS="..."` | The client. `make server` is the dedicated server. |
| `make listing` | The listing server on 127.0.0.1:8080. `make listing-image` builds its container. |
| `make server-image` | The dedicated server's container image. |
| `make fmt` | Format. `make check` only verifies. |
| `make tools` | Fetches Vulkan validation layers into `.tools/` (not installed system-wide on the dev machine). |

Run one test class or method with the test binary directly:
`dotnet artifacts/bin/Prospect.Tests/debug/Prospect.Tests.dll -class Prospect.Tests.JumpTests` (or `-method <full name>`).
Always wrap long test runs in `timeout`; a session test that waits on the simulation can otherwise sit for minutes.
A test that code takes no memory measures through `AllocationProbe` (`tests/Prospect.Tests`), never
`GC.GetAllocatedBytesForCurrentThread` directly: a collection pause adds up to 8 KiB the code never took, and the
probe measures such a stretch again. Measure a loop an iteration at a time; a step that happens once goes in a
scenario run with `Run`, `Start` and `Stop`. `TEST_ENV` in the Makefile keeps collections, and so repeats, rare.

## Rules that are not negotiable

- **One simulation.** Singleplayer is a server in the game process joined by an in-process link. Never add a code
  path that only exists offline.
- **The server decides.** Damage, orders, ownership, block state, asteroid motion and jumps are computed on the
  server. The client predicts its own hull with the *same* shared code (`HullSim.Step`) and is corrected by
  snapshots. Anything the client sends is validated (`NetReader` never throws; check `IsValid`).
- **Shared code lives in `Prospect.Game`.** If the server and the client must agree on it (flight, collisions,
  galaxy generation, asteroid shapes), it is one function there, not two copies.
- **No allocation in the frame loop or the tick.** No LINQ, closures, `string` formatting, boxing or `new` on hot
  paths. Format interface text with `Kit.F($"...")`, never a bare interpolated string into ImGui.
- **The render thread never owns game state.** It reads `SessionSnapshot` and sends intent through
  `PlayerInputBridge`. It does not touch simulation objects.
- **Positions are `Double3`.** Convert to single precision only relative to the camera.
- **Content is data.** Blocks, hull designs, galaxy rules, resources, bindings and tuning numbers live under
  `content/`. Do not hard-code a figure that a designer would want to change.
- **No stubs.** A feature is wired end to end and tested, or it is left out and named as missing in `README.md`.

## When you change something

- **FTL transit:** `HullSim.Jump` advances Double3 positions at `FlightParams.FtlSpeed`, shared by authority
  and prediction. Transit keeps its jump order; control changes cannot discard its destination.
  `ServerHost.MaySeeHull` is the one replication visibility policy for ordinary and FTL hulls.
  Today it uses ownership and sensor coverage (brief contact visibility only outside transit).
  Party/friend/alliance visibility is undecided; add any future rule there.
  `WorldView.UpdateStream` pauses sector requests in transit. Markers read only replicated hulls.
  Capture own transit with `--open jump`; observer captures use `--open jump-fleet` on another client.
  Local map evidence: `--start local --open map-ftl --set ftlSpeedKmPerSecond=10`, capture 16–24 seconds.


- **Wreckage:** a ship of parts comes apart by its tree ("Loss follows the tree (P4)"). `ServerHost.TickWreckage`
  runs after the hull round; every wreck is made through `ServerHost.MakeWreck` (`CreateHull` with owner zero and the
  same design), keeping hit points, tanks and the velocity of the piece's mass centre. Wrecks have no active systems.
  Codec 9 saves birth/age; protocol 55 uses owner zero and reliable setting message 35. Cleanup settings apply through
  `FlightRules.Under`; host edits travel through `PlayerInputBridge`, are checked after admission, broadcast reliably,
  and captured by setting index. Tests: `WreckageTests`, `PartShipLossTests`, `SaveLifecycleTests`. Capture with
  `--cut-part`.

- **Cargo holds:** `content/rules/cargo.json` is shared through `GameContent.Cargo`. `CargoPacking` owns
  capacity and largest-first X/Z/Y fixed-orientation packing with caller buffers. A rack is the `cargoRack` part
  ("Cargo on a ship of parts (P7)"): `PartRack` gives its clear grid, its one opening and the slot pose. Containers
  are built on workers (`PropulsionModels.Cargo.cs`), with the `rack` look in `visuals/propulsion.json` (`RackLook`).
  `ContainerModelTests` holds the container's budget. No two faces of a container lie in one plane facing the same
  way unless they are painted alike: those fight for the pixel. `ModelFaces.Fight` in the tests holds it.
  A container (`PropulsionModels.ContainerModel`, one model for racked and free ones, per size and resource, built
  on workers) is a dark body chamfered along its long edges, orange corner caps, light strips, a panel with its size in
  units (`"16u"`, `ContainerSize.Units`), a plate in `Galaxy.Resources[i].Color` with the resource's name (its code from
  content, `Resource.Code`, when the name does not fit), hazard stripes, raised strokes (`StrokeFont`). `RackLook.Attach`
  gives the look the galaxy's resources; never read a resource's colour or code elsewhere for a container. `--container-sheet n` (scripted only) draws every resource's size-n container
  before the camera; `--cargo-wide` loads a rack with one of each resource and jettisons four;
  `--hover-container stowed|free` puts the scripted pointer on one (with `--open cargo`, `--zoom` sets the command
  camera's distance in four-metre steps).
  Hover: `WorldView.UpdateContainerHover` (a shown pointer only: `WorldView.PointerShown`, set by `App.Run` when the
  window is focused, devices are not muted and `PointerRouter.Captured` is false; no window under it, not in the
  editor) picks free containers and own racks' slots with `TargetPicking.Container`, drops it when a rock or other
  ship is nearer, and fills `HoverContainer` from `ContainerHover` (font-free: fill, claim, pickup seconds). The
  tooltip is `ScreenHost.DrawContainerHover`. Shift already shows the pointer in flight (`ReleasePointer`), so no new
  binding. Own hull blocks in front of a stowed container do not hide it. Tests: `ContainerHoverTests`,
  `ContainerModelTests`, `ResourceCodeTests`, `FrameOrderTests` (own-rack hover). `BlockStateStore.Cargo` holds at most 255 containers per hull without tick
  allocations; adds validate payload/health and repack atomically. Density is shared cargo content. Payload is kg,
  galaxy resource index (-1 for empty), size, HP and rack/slot. `CargoTransfer` repacks retained racks by
  `PartFuel.Match`; the server's preflight refuses cargo loss. Repair preserves cargo, wreck pieces keep their racks'
  containers, damage-only rack loss ejects them; generic loss and wreck splitting never eject. Shared
  `PartMassSums.Payload` adds cargo mass and rack-distributed moments on both simulation sides. Protocol 58 sends the own hold reliably on change (`CargoMessage`, 6135 B max),
  never in the full 255-hull snapshot. Codec 12 captures hold records and old cargo rules; corrupt originals refuse,
  current retunes repack and log drops. `GameContent.SaveIdentity` allows only cargo tuning/capacity retunes.
  Container meshes are built on a worker; own holds draw in flight and in the workshop. No drone rack.
  The Cargo window (`SocialPane.Cargo`, `ToggleCargo`, `U`, `--open cargo-window`) uses font-free `CargoHoldView` for hold totals, size-stepped tile layout, selection lifetime and FTL gating; `DrawCargoPane` renders tiles coloured by `Galaxy.Resources[i].Color` and calls `PlayerInputBridge.JettisonCargo` (`Abandon` / `KeepClaim`).
  The selected tile is called out on the ship by `CargoCallout` (font-free: follows `CargoHoldView.SelectedIndex` while the window is shown; hull or `OwnCargoTick` change, window closed, second click on the tile and Escape through `BackStep.CargoCallout` clear it). The box is `CargoSlots.Centre`/`Half`, the one rule `WorldView.DrawCargo` draws containers by, never a second packing rule. `DrawCargoCallout` (`Screens.CargoCallout.cs`) shares `BeginCalloutClip`, `DrawCalloutLabelFrame`, `DrawBlockOutline` and `FuelCalloutLayout.Place` with the fuel callout; figures are the `callout*` ones plus `cargoCalloutOutline*` in `power.json`. Check with `--open cargo-window --cargo-sample --capture ...` (first tile auto-selected). Tests: `CargoCalloutTests`.
  The window has two tabs, CONTAINERS (all of the above) and ORE. The tab is `FloatingWindow.Tab` (saved as `WindowState.Tab`
  by `WindowLayout`, clamped to `ClientSettings.MaxWindowTab`; `OreHoldView.TabOf` turns anything but 1 into CONTAINERS); the
  strip is drawn by `DrawCargoTabs` from `OreHoldView.TabRect`. On ORE `DrawCargoPane` lets go of the container selection
  every frame, so no callout is left on the ship. The ORE tab is `DrawOreTab` over the font-free `OreHoldView`: totals per
  ore (kg, grade weighted by mass, bins used), a tile per bin, wrapped layout, all from `HullView.Ore` and the design's bins
  (held and capacity through `ShipSheet`, never a second sum), in fixed buffers. Figures are `content/visuals/cargo_window.json`
  (`CargoWindowLook`). Capture: `--open cargo-window --cargo-tab ore|containers`, or `--open ore --cargo-tab ore` (pinned,
  bins fill; scratch `XDG_CONFIG_HOME`, the tab is saved). Tests: `OreHoldViewTests`, `InterfaceWindowTests`, `FrameOrderTests`.
  Tests: `CargoHoldTests`, `CargoWireTests`, `CargoWindowTests`, `PartCargoTests`, `WreckageTests`, `SaveLifecycleTests`, `FrameOrderTests`.


- **Rock edits (scrapes):** the edit list is the truth (`RockEditLog`, `Prospect.Game/World/RockEditing`): it only
  grows, the wire and the save carry it, and bricks and meshes are caches worked out from it. A scrape (`RockScrape`)
  is a capsule in the rock's own frame in whole numbers (1/64 m, millimetres), fixed when the server makes it.
  Edits are made only through `ServerHost.ScrapeRock` (rules, the world's limits, `HasRoom`, all or none of a stroke);
  the mining laser (R3) must call it too. Figures are shared content, `content/rules/rock_edits.json`
  (`RockEditRules`: cell size, radius and stroke limits, edits and bricks a rock and a world).
  `RockBricks` holds the **cut field only**, never the base shape: a sample is the distance to the nearest scrape
  (negative inside a cut), a brick exists only where a sample is inside a cut or within a cell of one (so rock
  beside a wall always reads its distance to it; the mesher skips bricks without a cut, `HasCut`), and the edited
  rock is "inside the base shape and outside every cut". The bricks are a function of the set of edits alone, worked out in `RockCutMath.Lower`
  with doubles, `+ - * /` and `Math.Sqrt` in a fixed order: never `MathF`, `Vector3.Dot` or `Length` there, and never
  let which bricks exist depend on the base shape. Contact reads it through `RockCut` (`RockField.Edits`,
  `BoxCollision.Rock`, `FreeContainers.RockContact`, `RockPicking.Hit` with a cut): server and prediction, one code.
  Wire: protocol 65, reliable message 41 `RockEditsMessage` (at most 64 edits, 1,362 bytes; 21 B a stroke start, 9 B
  a continuing segment), sent by `SendRockEdits` to each connection whose sensor reaches the rock's surface
  (`RockInView`, from the rock's place kept when it was first scraped: never generate a sector for it in the
  tick), in order and each once (`Connection.RockEditsSent`), at most 256 edits a tick; the client takes a
  run only if it continues what it holds (`ClientWorld.OnRockEdits`) and checks every edit against the rules.
  A client takes at most 8 edits a tick into its bricks; a longer list is replayed on a thread of its own
  (`RockEditReplay`, made with the session, never a pool thread: the pool makes a worker when it first needs one
  more, a kilobyte in the middle of play on four cores) and copied in. Save: codec 18, `WorldSnapshot.EditedRocks`/`RockEdits`, limits
  `SaveLimits.MaxEditedRocks`/`MaxRockEdits`; `RestoreRockEdits` is the load rule (every edit valid on a rock this
  galaxy has, else the save is refused) and rebuilds the bricks. Bricks are never sent or saved.
  Drawing: `RockPatches` (render side) reads the log through `SessionSnapshot.RockEdits`, keeps mirror bricks only its
  job touches, and has `RockPatchMesher` build one rock's patch at a time on a worker: the reached base facets less
  the cuts, on their own planes with the base mesh's normals, and the cuts' walls (marching tetrahedra) clipped to the
  base shape, both clipped by the same planes in each tetrahedron so they meet in one line. Unreached facets stay the
  shared mesh, drawn as runs of its index buffer (`SceneRenderer.AddRockPatch`, `DrawRockPatches`); a patch lives in
  one shared vertex buffer and its range is reused only after the frames in flight. Never draw a second copy of the
  unedited surface from bricks: that was the spike's seam. Level of detail and memory are client figures,
  `content/visuals/rock_edits.json` (`RockPatchLook`): beyond `drawMetresPerPixel` a rock is its plain facets.
  Ice shards cannot be scraped (`RockEditRules.Scrapable`). Tests: `RockEditTests`, `RockEditWireTests`,
  `RockEditSaveTests`, `RockEditSessionTests`, `SaveLifecycleTests`, `ContentIdentityTests`; `make bench` scrapes a rock.
  Cracks (R2) add a kind to `RockEditCodec` (3 is kept for it) and rocks past the generated list; nothing here builds them.
- **Mining lasers, action groups and ore chunks (R3):** a laser is the `miningLaser` part (`LaserSpec` from its
  `laser` data; "Mining on a ship of parts (P8)"); `HullDesign.Lasers` lists them in tree order, and a laser's "part"
  on the wire and in a save is its place there. Groups are `ActionGroups` (1 to 10, key `0` is 10; 0 is none). The
  design's group is `DesignMount.Group`, from the part's group option ("A part's options"); a hull's change without a
  rebuild is the server's override table
  (`ServerLasers.cs`, `SetActionGroupMessage` 45, `ActionGroupsMessage` 48 to the flown hull, cleared by
  `CreateHull`); read a part's group only through `ServerHost.GroupOf` / `SessionSnapshot.GroupOf`.
  Input is `WorldView.Lasers.cs`: number keys (`ActionGroup1..0`) toggle groups the hull has; while any is on, the
  `AlignToView` button fires them and does not align (the align lock still aligns); the intent goes through
  `PlayerInputBridge.AimLasers` when it changes (`LaserAimMessage` 44: groups, camera offset, unit ray).
  The server: `PlanLasers` before the hull round (flown hull, owner, no transit, part's block there, group on,
  not overheated, the hull's lasers not waiting for power (`LaserHeat.MayFire`), `LaserSpec.WithinGimbal`, own hull clear by `TractorReach.Clear`; demand into `HullInfo.LaserDemand`), the flight
  step bills `PowerFlow.Laser` all or nothing after the tractors, `FireLasers` after the round fires from the hull's
  new pose toward the aim found before (`LaserAim`, `RockRay.First`) and cuts through `ScrapeRock` only, strokes
  chained so the wire sends 9 B a scrape. Ore: `MiningRules.ScrapeKg` shared out by `RockInterior.Sample` at the
  cut's deepest point, per laser and ore, times `chunks.yieldShare` (0.125: an eighth of the ore a scrape's rock holds
  comes free, the rest is lost; the share is low because the 1 m cut takes four times the rock the old 0.5 m one did,
  and the ore a second is `face * cutRate`, so widening the cut without lowering the share multiplies the mining rate). A chunk carries exactly `chunks.oreKg` of one ore (400 kg) and only the rock that keeps it
  within `MiningRules.ChunkMaxMassKg` (`chunks.oreKg / (1 - chunks.rockShare)` = 533 kg): the rock above that is left
  in space, its grade is its ore over its mass, and `mining.json` is refused unless that heaviest chunk goes through
  `chunks.intakeMetres` less `chunks.intakeMarginMetres`. Never spawn a chunk of the whole rock again, and never work
  its size out anywhere but `MiningRules.ChunkHalf`. Figures: `content/rules/mining.json` (shared,
  identity). Chunks are `OreChunks` (fixed 256, their own pool; how they are taken in is "Ore collection (R4)") and
  `OreChunkSimulation` (bounded contacts, no damage); `OreChunkMessage` 47 every 6 ticks by `Covered`; beams
  `LaserBeamsMessage` 46 unreliable each tick by `MaySeeHull`, held 6 ticks on the client, which predicts its own
  laser draw from them (`ClientWorld.Lasers.cs`). Save codec 20 (`WorldSnapshotCodec.Mining.cs`, `RestoreMining`).
  Nothing here takes memory in the tick or the frame. Captures: with `--fly-parts` (the Miner's lasers are in
  group 1), `--open laser` (hull over a rock, group 1 fires from `--fire-at`, default 3 s; `--fire-group <digit>` works in any
  scripted view) or `--open laser-command` (command camera on the cut, `--rock-scrape-distance`); `make bench` runs
  `--open laser`. Tests: `MiningLaserTests` and friends. Gaps in `docs/roadmap/drones-mining.md`, "R3 as built".
- **Laser heat and cold clouds:** a laser heats while it fires and shuts down at full heat; a cold gas cloud cools.
  - State is `HullInfo.Lasers` (`LaserHeatState`: a heat per laser in `HullDesign.Lasers` order, at most
    `LaserHeat.MaxLasers` 64; `Locked` bits; `Firing` bits prepared before the step like `LaserDemand`).
  - The one rule is `LaserHeat.Step` (`World/LaserHeat.cs`), called by `HullField.Step` after the flight step, so the
    server and the predicted hull run the same lines. A laser heats in a step it was asked in and the hull paid its
    lasers (`PowerFlow.Laser`); else it cools. At 1 it locks; it unlocks at its `unlockHeat`. Never step heat elsewhere.
  - Figures are the laser part's own in `parts/industrial.json` (`laser.heatSeconds`, `coolSeconds`, `unlockHeat`; `LaserSpec`).
    No tier scales them. `PlanLasers` leaves a locked laser out: no beam, no demand.
  - Cold: `FlightParams.Cold` with `ColdHeating` / `ColdCooling` (rules `coldCloudHeating`, `coldCloudCooling`).
    Boost heat uses `HeatRateHere` / `CoolRateHere` in `FlightModel.Step`; laser heat takes the same figures.
    The server's `TickColdClouds` (`ServerVisibility.cs`) fills `HullInfo.Cold` once every `coldCloudCheckSeconds`
    a hull, staggered by slot, from `GasSensors.EnvironmentAt`; the step never asks the gas. A client sets it from
    the record's `HullEnvironment.InColdCloud`. Never read a cloud from the render side for this.
  - Wire: protocol 72. The snapshot header carries the flown hull's laser heat after its tanks
    (`SnapshotHeader.SetLasers` / `Lasers`: count, 16 bits a laser, a lock bit each; 137 bytes at most, the header
    1,272 with the rams). `ClientWorld` starts prediction from it (`_ownLasers`, `BuildNear`), takes the lasers that fire from its
    own beams (`OwnLaserDemand`) and publishes `SessionSnapshot.LaserHeat` / `LaserHeatHull`. Nothing is sent for cold.
  - Not saved: a loaded world's lasers are cool. `ReplaceHull` calls `LaserHeat.Carry`: a repair keeps each laser's
    heat, an edit starts every laser at the old hull's hottest. `ContentIdentity.EvaluatorVersion` is 21 for this.
  - Interface: `ActionGroupCell.Heat` / `Locked` / `Overheated` / `UnlockHeat`, the bar and the red OVERHEAT cell in
    `ActionGroupPanel.DrawCell`, per-laser heat in `DrawTip` and the section rows. `ConsoleTip.Heat` shows the rates
    that apply and "COLD CLOUD: COOLING ×N"; `DrawTip` shows the same line. Tip `laserOverheated`.
  - Tests: `LaserHeatTests` (rule, cold, content, header, three session tests), `ActionGroupStripTests`.
  - Capture: `--open laser` (each capture prints the hottest laser, how many are shut down, boost heat and whether
    the hull is in a cold cloud; overheats about 23 s in, fires again about 34 s in). `--heat-tip boost|<digit>`
    shows the boost heat tooltip or that group's tooltip. `--cold-cloud` (unsaved private local game) sets the hull
    in the middle of the nearest cold cloud at 2.5 s: `--sector -57,-1,-74 --cold-cloud --fire-group 1 --heat-tip 1`,
    or `--thrust forward,boost --thrust-at 4 --heat-tip boost`.
- **Lasers wait for power:** lasers that run the battery empty shut off and fire again once it has refilled to a floor.
  - Decided by the user: as boost waits. Without it, fire held on a flat battery flickered on the generator's trickle.
  - State is `LaserHeatState.AwaitingPower` (one flag a hull, in `HullInfo.Lasers`). The rule is in `LaserHeat.Step`:
    a step in which lasers were asked (`Firing` not zero) and not paid (`PowerFlow.Laser` zero) sets it; the first
    step that ends with `HullState.Energy` at `FlightParams.LaserEnergyFloor` or above clears it. Never set or clear
    it elsewhere.
  - Whoever prepares a hull's lasers asks `LaserHeat.MayFire` and leaves every laser out while it waits: the
    server's `PlanLasers` (no beam, no demand) and the client's `OwnLaserDemand`. A new caller must ask it too.
  - The floor is content: `laserResumeBattery` in `rules/ships.json` (0.2, a share of the battery, 0 to 1;
    `FlightRules.LaserResumeBattery`). A file without it has no floor. `ContentIdentity.EvaluatorVersion` is 23.
  - Wire: protocol 75. Bit 1 of the snapshot header's flags byte (`SnapshotHeader.OwnLasersAwaitingPower`; bit 0 is
    the drone flag). No byte added. A header that sets it for a hull with no laser is refused.
  - Not saved, like heat. `LaserHeat.Carry` keeps the wait through a repair or an edit while the hull has a laser.
  - Interface: `ActionGroupCell.AwaitingPower` / `NoPower` / `Battery` / `ResumeBattery` / `PowerProgress`, read by
    `ActionGroupStrip.AwaitsPower` from `SessionSnapshot.LaserHeat`, `Flight` and the own hull's energy. The cell
    says "NO POWER" and its foot bar shows the battery's way to the floor (in the heat bar's place); OVERHEAT comes
    first. `DrawTip` adds "BATTERY n %   LASERS FIRE AGAIN AT n %"; the section rows say it too. Figures:
    `noPowerColor`, `noPowerAlpha`, `noPowerLabel`, `noPowerShortLabel` in `action_groups.json`. Tip `laserNoPower`.
  - Tests: `LaserHeatTests` (rule, field, carry, content, header flag, a session test in which server and
    predicting client agree through the whole cycle), `ActionGroupStripTests`, `PartMiningTests`.
  - Capture: `--open laser` or `--open ore` (each capture prints "waiting for power" and the battery). The battery
    is empty about 36 s in, the lasers fire again about 66 s in (the tractor beams take most of the spare power while
    they lead chunks in) and wait again about 71 s in. `--heat-tip 1` shows the tooltip.
- **Ore chunk marks (R4, client only):** no wire or save change. `WorldView.UpdateOreMarkers` (`WorldView.OreMarkers.cs`, end
  of `Update`) places every chunk in `OreChunkVisuals` once a frame into a fixed `OreMarker` set, from the very pose
  `DrawOreChunks` draws the mesh at (`OreChunkVisuals.ShownTick`), so a mark sits on the chunk. Rules are font-free in
  `OreChunkMarks` (`Place`, `Alpha` fade and cull, `CountNear`, `Pick`, `DiamondHalf`) and `OreEdgeArrows` (eight direction
  sectors for chunks off screen; `Place` is only for a sector with a count). Figures and validation:
  `content/visuals/ore_chunks.json` (`OreChunkLook`; fade start/end, cull, arrow, near radius, hover grab, blocked mark).
  Drawing: `DrawOreMarkers` (diamond framing the lump, edge arrows with counts) and `DrawOreChunkHover`
  (`Screens.OreMarkers.cs`) in the pilot and command views. Hover uses the container's rules (shown pointer, not over a
  window, a rock or ship in front hides it; a hovered container wins). Never place a mark a second way.
- **Why a chunk cannot be taken (client only):** `OreIntake` (`World/OreIntake.cs`, font-free) answers one chunk or counts
  the near ones, from the server's own room rule `OreBins.Room` and never a second copy of it: `Fits`, `BinsFull` (no room
  in kilograms), `OtherOres` (room exists, but only in bins holding another ore and none is empty) or `NoBins` (no bin, or
  no hopper). `UpdateOreMarkers` fills `OreMarker.Intake` and `WorldView.OreIntakeCounts` (`OreIntake.Count`, `OreIntakeCounts`
  for the DRONES chip: `Near`, `Fit`, `Full`, `Other`, `None`) and `OreBlockedOther` (`NearestOtherOres`, the ore the "no
  bin for" notice names). A blocked mark is dimmed, hollow and cross-struck (`blockedAlpha`, `blockedFillAlpha`,
  `blockedMarkPixels`, `blockedColor`, `DrawBlockedMark`). The chunk tooltip adds the reason in `blockedColor`
  (`OreIntake.WriteReason`) and, for `OtherOres`, "BINS HOLD <ORES>" (`OreIntake.WriteHeld`: at most two names, then "+N",
  all upper case like the rest of the caption). The DRONES chip's status row says "N CHUNKS NEAR" (within `nearMetres` of
  the flown hull) when nothing more urgent (reply, scan, fetch, rebuild) is shown; while near chunks are blocked it says the
  count at the left and the reason at the right ("BINS FULL", "OTHER ORE", "NO BINS"), which fits a 124 px chip at every
  interface scale. Notices `oreBinsFull` and `oreNoBin` (`NoticeTracker.TrackOre`, once per crossing, flown hull only,
  the ore named in the text) open the Cargo window on its ORE tab (`NoticeAction.OpenCargoOreWindow`). Check with
  `--open laser` (capture at 8 s and 14 s; `--look 0 --look-to 180 --capture-count 5 --capture-every 1.2` from
  9 s swings the camera for edge arrows; `--hover-chunk` rests the pointer on the first chunk in view) and, for the blocked
  states, `--open ore --fill-bins 8 [--bins-kind full|other] --notices-sample on --hover-chunk` (the scripted fill is
  `ServerHost.ScriptedFillBins.cs`: unsaved private local game only, bins only, `other` gives each bin an ore of its own
  half full). Tests: `OreChunkMarkTests`, `OreIntakeTests`, `NoticeTests`.
- **Ore collection (R4):** chunks go into ore bins through an ore hopper, led there by a tractor beam.
  - **Drone ore hauling is switched off** (`oreFetch: false` in `content/rules/drones.json`, `DroneRules.OreFetch`, shared
    content, so in the identity; docs/roadmap/mining-rework.md). `TickAutoOre` returns and `StartOreFetch` answers
    `DroneReply.NotFound`; the popup draws no "Pick up ores" checkbox (its height shrinks by that row) and the DRONES chip
    never says "N CHUNKS NEAR". A saved or sent `PickUpOres` flag stays valid and is ignored: no wire, save or protocol change.
    Tests of the fetch path use `FleetContent.WithOreFetch` (a copy with the switch on); `--drone-ores` captures need the
    switch on in a copy of the build. The bullets on drones below describe the code that is disabled, not deleted.
  - Parts (`parts/industrial.json`): `oreBin` (the `ore` figure, tonnes) and `oreHopper` (`"hopper"`); "Mining on a
    ship of parts (P8)". `HullDesign.Bins` (`DesignBin`: part, capacity) and `Hoppers` list them in tree order, at
    most `OreBins.MaxBins`.
  - A hopper's intake is its part's face (`HullDesign.HopperFace`, turned by its solid). Never test it by the grid.
  - Bin state is block state (`BlockStateStore.Ore.cs`): one `OreBin` a design bin (kilograms of everything, the ore's
    index, the mass-weighted grade; empty is resource -1). `OreBins` is the one rule: `Room`, `Add` (bins of that ore
    first, then empty ones, spill to the next), `Valid` (wire and save), `Transfer` (an edit). `Lose` empties a lost
    bin. Read bins only through `Bins`, change them only through `AddOre` / `TrySetOre`, which bump `OreRevision`.
  - Mass: `PartMassSums.Payload` takes the bins beside the hold (`HullDesign.PartFigures(..., cargo, ore)`), spread
    through each bin's solid. `HullField.Refit` fits again when `OreRevision` moves. Any new call of `Figures` for a hull that
    flies must pass its bins. `ContentIdentity.EvaluatorVersion` is 20 for this.
  - Tractor: `TractorSimulation.Ore.cs`. A free mount scans containers first; only a mount that took none looks at
    chunks, and only on a hull with a hopper and a bin. A chunk is taken when the beam sees it, sees an intake
    (`TractorReach.PartIntake`, the rack-opening rule on the one face; `ChooseHopper`) and `OreRoom` less what the hull's
    beams already hold fits the whole chunk. `TractorPath.TryGuideIntake` gives staging outside the face, then the
    glide in; the deposit is `AddOre` then `Refit`. Budgets: 256 containers and 256 chunks a tick, each scan reserved
    whole before a mount starts. `OreChunkSimulation` skips a powered held chunk against its own hull. Claim fields
    on `OreChunk` are transient; `RetryTick`, `TractorBest`, `TractorIdle`, `FetchHull`, `FetchMount` are server only.
    A chunk is 533 kg and 0.56 m across at most ("Mining lasers, action groups and ore chunks"), so it fits the
    one-metre hopper face `TractorReach.Intake` takes it through; the content's own words are `chunks.intakeMetres`
    less its margin. A design with a smaller hopper than that figure still takes chunks: the figure is the smallest
    intake the game supports, and the rim the hopper model draws is not counted in it.
  - Prediction: the client adds `spec.Power(mass)` for each chunk its own beams hold (`ClientWorld.OwnChunkDemand`),
    as the server's `Plan` does, and weighs the bins it was told (`ClientWorld.Ore.cs`, `ApplyOre`).
  - Drones: `OrderTask.FetchOre`, in the one executor. `StartOreFetch` (`ServerOre.cs`) and the container fetch share
    `AssignCarriers`, `FetchBody`, `CarryGroup` and `EndFetch`; `TickOreCarries` hands the chunk to a beam
    (`TractorSimulation.OreReceiver`), which leads it in. "Pick up ores" is `BayPage.PickUpOres`: `TickAutoOre` calls
    `StartOreFetch`, never a second path, and skips chunks a beam reaches, with no room, or refused lately. Several
    fetches run at once (see "Orders and drones", auto pickup), each chunk going to a beam no other running fetch
    already targets (`OreReceiver`'s `busy` mounts); a chunk whose beam is busy waits at the hand-over point.
    `DroneSettingsMessage` carries both flags; whoever flips one sends the other as `BayView` has it
    (`DronePopup.ToggleOres`, `PlayerInputBridge.SetDroneSettings`).
  - Wire: protocol 70. `OreBinsMessage` (51, reliable, the flown hull's bins on change, at most 847 bytes, never in
    the snapshot); the chunk record carries hull, mount, stage and powered (85 bytes); `BayView.PickUpOres`.
  - Save: codec 22. Each hull's bins (`WorldSnapshot.OreBins`, `SavedHull.BinStart`/`Bins`) and `PickUpOres`. Load
    rule: `TrySetOre` (one record a design bin, an ore of this galaxy, at most the capacity, nothing in a lost bin);
    ore pickup only on a hull with bays. A chunk's claim is not kept: `OreChunks.Restore` clears it.
  - Edit or repair: `ServerHost.CarryOre` before `RestoreFigures` (`OreBins.Transfer`: overlap first, then `Add`);
    what finds no room is dumped and logged. The editor does not preview it.
  - A beam takes a body only if it can still stop it. `Approach` (shared) is the one approach rule: `Speed` closes at
    `approachBrakeShare` of the speed that stops on the goal (`rules/cargo.json`, `tractor.approachBrakeShare` 0.7),
    `StopsIn` is whether the room left is enough, and `NeededProgress` is the least a path may shrink in a tick to count
    as progress (never more than `Speed` closes in one), so a slow glide is never a stall. `Carry` and `Left` are the
    held body's rules while its ship moves ("Tractor beams: cargo step 3"). `TractorSimulation.Steer` and `DroneFetch.Pull` both brake by
    `Speed`, so a tick in which the pull is skipped costs room they have to spare instead of leaving the body too fast
    to stop. `AcquireChunk` and `TractorSimulation.Reaches` refuse a body whose closing speed cannot be stopped before
    it reaches the emitter, less the body's own half edge: a beam that took one dragged it out of its reach,
    dropped it after the stall and never saw it again, and the drones were never sent while it held it.
    Never work out a stopping distance a second way.
  - Client: Ship window ORE section (`ShipSheet.Section.Ore`, `HullView.Ore`), the parts' models in
    `PropulsionModels.ShipParts.cs`, beams to held chunks in `WorldView.DrawTractorBeams`; the Cargo window's ORE tab shows the same bins as tiles (see "Cargo holds").
  - Tests: `OreCollectionTests`, `PartMiningTests`, `PartMiningReviewTests`.
  - Capture: `--fly-parts --open ore --rock-scrape-radius 100` (the Miner in the laser view; each capture prints
    chunks, chunks in a beam and what the bins hold). `--ore-window` (captures only, scratch `XDG_CONFIG_HOME`: a pinned window
    is saved) pins the Ship window on its ORE section. Gaps in `docs/roadmap/drones-mining.md`, "R4 as built".
- **Debug: scrape rock (temporary, local games only):** `MessageId.RockScrape` (42, `RockScrapeRequest`: rays in the
  rock's frame) through `PlayerInputBridge.DebugScrape`; `ServerHost.DebugScrape` checks `AllowDebugFill`, the
  in-process link, a live flown hull not in transit, the interval (`debug.intervalSeconds`), the radius, and that every
  hit lies within `debug.rangeMetres` of the hull, finds the surface itself (`RockPicking.Hit` with the cut) and calls
  `ScrapeRock`. Client: the `DebugScrape` action (`F10`, held in the pilot view, `WorldView.UpdateDebugScrape`).
  Capture: `--open rock-scrape` (below). Remove the message, the bridge call, the action, `WorldView.RockScrape.cs`,
  `ServerHost.ScriptedRockScrape.cs` and the `debug` figures together when the mining laser exists.
- **The sky:** the far galaxy and the stars are the generated galaxy seen from the camera, baked on workers.
  - Far galaxy: `GalaxySkyBake` (`World/GalaxySky.cs`) gathers light along each direction through
    `GalaxyDensityTable`, which is `GalaxyShape.Density` and `LayerFalloff` tabulated. Never write a second density
    for it. Dust is the same matter in a thinner, wandering layer, its patches keyed by the seed.
  - Structure: a table cell is a `SkyCell` from `GalaxySkyStructure.At` (`World/GalaxySkyStructure.cs`): the shape's
    matter split into thick-disc stars (cool and warm), thin-layer stars, young stars, glow and dust, plus the thin
    layer's lift and its spread (`dust.puff*`: the layer in puffs, so its outline is ragged). Arms come from `GalaxyShape.ArmPhase` (the one phase `Density` uses; generation is unchanged):
    young knots on the crest, the dust lane `dust.laneShift` inside it. Every other break-up is noise keyed by the
    seed in galaxy-plane sector coordinates (`GalaxySkyStructure.Value`, simplex: value noise drew squares), so it
    is the same for every player and fixed as the camera moves. Never key it by the camera or by time.
  - Two tables: the fine one (`tableSize`, about a sector a cell) and a coarse average (`coarseFactor`). A step at
    least `coarseStride` long reads the coarse one, so a long step never picks out one knot. Cells are eight floats so
    a corner is one 256-bit load; all eight are taken (`Spread` is the last), so a ninth value costs a second load.
  - Near the eye the glow fades in from `nearFromSectors` to `nearToSectors` and the dust to `dust.nearSectors`:
    nearer, a table cell is a column across the band. The point stars are the galaxy there.
  - Layers: dust lies in the thin layer (`dust.thickness`, swollen and thinned by `Spread`); thin and young stars in
    a thicker one of their own (`structure.thinThickness`). One shared layer drew the far thin stars as one bright
    line and its arm ridges as streaks fanning from a point in perspective.
  - Reddening: `SkyLight.Red`/`Blue` carry the light through dust at `1 - dust.reddening` and `1 + dust.reddening`
    times its depth; `Color` tints by their shares of `Total`. Half a sector of travel changes under 12 % of the
    light (near dust and star clouds move against the far band); the puffs' lift is most of that.
  - The bulge (`bulge`) is light only, a flattened ball added along the ray, warm (`coreColor`). Above `white` the
    light rolls off by `exposure.headroom` instead of clipping, so the core is not a white-out.
  - Grain: `background.frag` (`skyGrain`, `grainPoint`) multiplies the cube's light by points on a lattice of equal
    angles on the cube's faces, mean one (`grain` in the look, `frame.skyGrain`, `frame.skyPoints.xyw`). The share of
    cells holding a point is the light over `fullLight` to `power`, never under `least`, so the grain is dense over
    the band and sparse beside it. No loop, no texture: the test reads the shader for `for (`. It lets go where a
    point would be smaller than a pixel.
  - Exposure: the table job also works out `GalaxySkyBake.Reference` (the mean light of the brightest
    `exposure.brightestShare` of a fixed Fibonacci spread of `exposure.samples` directions, never under `least`) and
    every face job maps light against it: black at `black` times it, `brightness` at `white` times it, by doublings
    (log) between, to the power `curve`. So the band reads from inside and the spiral from far above with one look.
    Never map against a fixed figure again: the arms seen from above gather what the band's wings do from inside.
  - It is a cube map (`SkyCubes`: two of RGBA16F, face size from the look, not sized by the swapchain). A cube
    needs one filtered fetch and has no pole; half floats because the light is dim and would band in eight bits.
  - Hand-over is `SkyDome`. A bake goes up ONE face a drawn frame into the cube not shown, then cross-fades
    (`frame.skyBlend.x`). Only the first bake of a galaxy shows at once. A bake starts only when every slice of the
    last one is gone and more drawn frames than frames in flight have passed since the last face was copied: a
    submitted frame may still read that memory.
  - A new bake is asked for `cube.rebakeSectors` from where the sky is wanted: the camera, or a jump's end.
  - A bake is made in slices, never as whole jobs: a face job held a worker for a quarter second, and on a machine
    with one worker everything else waited a second behind six of them.
    - A slice (`SkyDome.RunSlice`) takes rows of the table, runs of the exposure's samples or rows of a face off
      shared counters until its time is up, then asks for its own next turn, so the worker is free in between.
    - At most `SkyDome.SlicesAtOnce` run at once: `cube.workerShare` of the workers, never all of them where there
      are two or more, never more than six. A set of stars under way has one of those seats.
    - A slice lasts `cube.sliceMaxMilliseconds` where a worker is always left free, and `cube.sliceFrameShare` of
      the frame where the sky has the only worker.
    - Each slice keeps to a face of its own while it has rows. The tables are filled once a galaxy
      (`GalaxyDensityTable.Holds`): fine rows, then coarse rows (`BuildCoarseRows`), then `Finish`.
    - The bytes are the same however many slices share a bake (`SkyTests`).
  - Yielding costs worker time: about 2.3 s a bake against 1.6 s unbroken on the laptop it was measured on, which
    clocks its cores down between slices. That is the price of never holding a worker; do not "fix" it by
    lengthening slices without measuring the wait of other work (`make bench`, the `Sky, yielding` line).
  - Abandoning: a bake or a set of stars nobody wants any more sets `_cancel` (slices return at their next row) or
    is dropped when its slice ends; nothing of it is uploaded or shown, and `Abandoned` counts it. Another galaxy
    (a new session) abandons a bake being made, going up, fading or kept back, and its sky is dark until its own
    first bake. A bake for a place the camera has left is still shown if it is nearer than what shows.
  - A jump (`SkyView`, from `WorldView.SkyViewNow`): from the moment the own drive charges, the sky is wanted for
    the jump's END, never for the way. That one bake and one set of stars are made during the charge, kept back
    (`CubeStage.Held`, `StarStage.Held`) and shown at once, with no fade, the moment nothing of the sky can be
    seen (`SkyView.Hidden`: the hyperspace tunnel covers the view; a wormhole or rift's exit is still a point and
    far off). Where the sky stays in view all the way, it fades in once the camera is nearer the end than the start.
    A jump called off drops it. Never bake for a place in transit again: nine bakes a jump, none of them seen.
  - First use: `SkyDome.Compile` prepares every method of the sky's types when the dome is made, and the workers'
    loops are `AggressiveOptimization`. Otherwise the runtime compiles them again in the middle of a bake and
    takes managed memory on a worker. A new method a slice calls needs neither only if it is in those types.
  - Stars: `SkyStarBake`. One a sector, at `Place` inside its sector (never at the middle: rows of dots), class from
    `Galaxy.StarClassOf` (the first draw of the star stream, what `Summarize` reads). An instance is a POSITION and
    its own brightness; `stars.vert` works out direction, brightness, size, the fade at the search horizon and the
    hiding of the camera's own sector's star (that one is the sun) from `frame.skyCamera`. What is drawn is
    `light` times the shown brightness to `lightPower` (`frame.skyStarLight`); `stars.frag` draws a core of sigma
    `corePixels` and a halo of share `halo` that fills the sprite and fades as the fourth power to its rim, gone in a
    jump's line. The colour is the class's paled toward white by `stars.saturation` (`frame.skyPoints.z`), brightness
    kept; the instance keeps the class's colour. `SkyStarBake.Shown` is
    the same figure on the CPU: change both or stars pop when a set is swapped.
  - A set holds every star that shows from within `stars.marginSectors` of its origin sector's middle, so taking
    a new set changes nothing on screen. Over `stars.max` the faintest are left out and that no longer holds: keep
    the densest space under it (`SkyTests` builds the core's set).
  - The search is `SkyStarBake.Advance`, a slice at a time. It leaves a sector out by two tables (a bound by
    squared distance, a power by matter share) before it draws anything for it, and every star that passes goes
    through the old expressions unchanged: the set is the same to the bit, and
    `SkyTests.TheQuickSearchMakesTheVerySetTheLongOneDoes` keeps a copy of the search without tables to prove it.
    A bound must stay an over-estimate (`BoundOver`): tighten one only with that test.
  - Figures: `content/visuals/sky.json` (`SkyLook`, validated). The seven sky vectors (the last `skyPoints`) close
    `FrameConstants` and the `Frame` block of `frame.glsl`. The background's pipeline layout has set 1 for the two cubes.
  - The sun's light and disc are unchanged: `WorldView` takes them from the sector's star class and `SunDirection`.
  - Tests: `SkyTests` (the bake is a pure function, a star is the star of its sector, the look, the hand-over
    through a real `JobSystem`, slices, another galaxy at every stage, the jump's sky, no memory; the structure is
    the seed's, young stars on crests and lanes inside them, a warm core, half a sector of travel changes under 12 %).
  - Benchmark: `--bench-sky drift|jump` (three runs of `make bench`). `--sky-drift <sectors per second>` moves
    the sky's camera so bakes and star sets chain; `--workers <n>` sets the job system's workers (the first run
    uses one). `drift` fails on any managed memory on any thread, on a frame slower with the sky at work than
    without (and than two 60 Hz frames), on a slice over twice its limit, on other work waiting for a worker
    longer than that, and under two bakes and a star set. `jump` fails unless the sky shown on arrival was baked
    for the place arrived at, and on any memory the sky's own work took; it does not judge the process because
    `SectorSlot.Run` and `RockField.Sector` can grow asteroid buffers on arrival.
    The current and plotted sector names use separate UTF-8 buffers reserved when the galaxy changes.
  - Capture: each capture prints the sky's state. Arm `--sector -34,0,-38`, between arms `30,0,100`, rim
    `290,0,100`, above `0,14,0`; all with `--look 0 --look-to 270 --capture-count 4`. Stars without rocks:
    `--sector -5,0,0`. The whole spiral from above: `--sector -150,500,100 --laser-camera 400,180,-89` (the
    shipped hull spawns level, so that looks straight down). A jump: `--open jump --capture-after 6 --capture-count 44
    --capture-every 0.55` (two bakes in all; the cube and the stars change at the first tunnel frame, and the far
    side's sky is there in the first arrival frame). To compare two builds, run them at the same time: the
    compositor then gives both windows one size.
- **Social messages:** validate new kinds after admission and the receive/rate budgets; publish through `SessionSnapshot.Social` and send intent through `PlayerInputBridge`.
- **Wire format:** bump `ProtocolInfo.Version` in `Protocol/Messages.cs`, and update `MaxWireSize` constants.
- **The handshake or the password:** the scheme is written down in `Passwords` and `docs/hosting.md`; change
  both, bump `ProtocolInfo.Version`, and keep `HostingTests` passing. Keep the first field of `Hello` and of
  `Reject` where they are, so two versions can still tell each other they differ. A proof is checked once per
  connection, and never while the address is locked out.
- **Content both sides simulate from:** a new file goes through `Shared(...)` in `GameContent.Load`, which puts
  it in the content identity; list it in `docs/hosting.md` and give `ContentIdentityTests` a case. Bump
  `ContentIdentity.EvaluatorVersion` when the arithmetic that turns parts into figures (`PartHull.Figures`,
  `PartDrives`, `FlightRules.Under`) changes what comes out while the files stay the same.
- **What a server does before a player is let in:** the limits are in `ConnectionLimits` and
  `docs/hosting.md`; change both. Nothing may be read, allocated or logged for a connection before the limits
  are checked, and a refusal never allocates. `ConnectionLimitTests` runs a server by hand (`ScriptedServer`:
  the test plays the network and moves the clock), so a change must pass there without any waiting.
- **Anything that talks to the listing server:** it goes through `ListingHttp` (time-out, size limit, no
  redirects) and runs off the tick and the frame loop. Nothing the service sends is trusted. `ListingTests` runs
  the real service in-process, so a change to the contract on either side must pass there; `Prospect.Tests`
  therefore builds `Prospect.Listing` and needs the ASP.NET Core runtime.
- **Accounts and friends:** `AccountClient` owns the token in memory only; the interface reads its immutable
  `View`. The sign-in comes back through `LoopbackReceiver` on 127.0.0.1, never a polled link. Contract and rules
  in `docs/accounts.md`. `AccountClientTests` signs in through the real service and a fake Discord, browser
  steps included; a change on either side must pass there.
- **Anything sized by the window or the swapchain:** a resize, a fullscreen toggle and a swapchain that went out
  of date are rebuilt inside the frame loop (`App.Run`: `FrameRenderer.Recreate`, then `SceneRenderer.Resize`),
  so a rebuild takes no managed memory. Keep what there is one of per swapchain image in arrays that outlive the
  rebuild, sized by `Swapchain.ImageCapacity`; log nothing above debug level there; a native import first called
  there must be in an assembly `NativeBindings.Prelink` is given. `--bench-resize <n>` (the second run of
  `make bench`) resizes the window n times and rebuilds both at the same size n times while measuring; a window
  manager that keeps the window's size is reported, and the same-size rebuilds still count. The scale the interface
  is given is the window's content scale (`InterfaceScale.Framebuffer`, `UiPlatform.NewFrame`), never this frame's
  framebuffer-to-window ratio: GLFW reports the two sizes a frame apart while a compositor resizes, and the ratio
  then jumps far enough that Dear ImGui re-bakes its font atlas into a new page, which its renderer backend builds
  with managed memory inside the frame loop and destroys three frames later (the 424 bytes in 4 frames the resize
  benchmark failed on). `InterfaceScaleTests` holds the rule.
- **Shaders:** files in `assets/shaders/` are compiled at startup. Check them first with
  `glslc -I assets/shaders assets/shaders/<file> -o /dev/null`. `frame.glsl` must match `FrameConstants` field for
  field.
- **The pointer, the mouse or the order of a client frame:** `PointerRouter` decides capture, quarantines a
  poll's mouse when the owner changes, then starts the interface frame and reads ownership, all before the world
  reads input, and checks capture again after the world's update, since the command key and taking control
  change the view there; `UiPointerInput` is what Dear ImGui is told. Only the pilot view captures the pointer.
  `FrameOrderTests` runs that frame headless: real devices, router, `WorldView` and a Dear ImGui context, events fed as a poll delivers them. Dear ImGui has one
  global context, so keep every test that uses it in that class.
- **Anything that covers the whole window with opaque interface** (today only the galaxy map, once its fade-in
  ends): `ScreenHost.CoversWorld` is set by the surface itself (`WorldCover.MapHides`), and `App.Run` then skips
  `WorldView.Draw` and `SceneRenderer.Present` (`WorldCover.Draws`), so scene, gas, shields and tone mapping cost
  nothing while it is open. Only drawing is skipped: the update, prediction, streaming and snapshots run. Keep
  everything the world needs from a frame in `WorldView.Update`, never in `Draw` (shield ripples and the rock
  frame already are). A surface that dims the world instead (menus, controls, world settings) must not set it.
  A covering surface must be opaque over the whole display from the first frame it sets the flag. Check with
  `--bench 8 --open map --sector -66,1,37` (the report names the frames skipped) and
  `--open map --close-map-at 2.0 --capture f.png --capture-after 1.5 --capture-count 12 --capture-every 0.12`, which
  captures the map and then the first frames back in the world. `WorldCoverTests` holds the rule.
- **The galaxy map and exploration display:** it shows only what `SessionSnapshot.Exploration` and the owned
  hulls say; never draw an uncharted sector's name, star, fields or resources. Its rules live in font-free
  helpers (`MapExploration.cs`: `MapCardState`, `MapSectorCard`, `MapLayerBar`, `MapNavigation`,
  `MapProjection`), which `FrameOrderTests` drives with the production `MapPointer`; a window over the map
  blocks its rectangle before `MapPointer.Begin` and calls `Claim`. A hover preview card is never a window.
  Figures are in `content/visuals/map.json` (`MapTuning`). Field and cloud outlines come from `MapFootprint`
  (shared) through `MapFeatureCache` (worker, cached; the frame only projects and draws, clipped to the charted
  sector's cell); the legend is `MapLegend`, a surface the map blocks; the hull name label is `MapUnitHover`;
  the pinned card's X is `MapSectorCard.Close`. Rules in `docs/roadmap/exploration.md`. Check with `--open map-card`, `map-card-near`, `map-card-far`, `map-tilt`, `scan`
  and `command-fog`.
- **Movable map panels** (unit list, map index, layer bar): each is a window with a `MapPanels.Grip` over its title
  strip, never over a control in it; `MapPanels.Place` applies last frame's held drag before the frame is laid
  out and the map blocks exactly that rectangle. Positions are a client preference (`ClientSettings.PanelPositions`,
  a shift from the default place in unscaled pixels), clamped every frame by `PanelShift` (the tips use it too),
  saved when the grip is let go (`MapPanels.TakeChanged`). Defaults of other things (heading, the index's default)
  follow the unit list's default place, never its dragged one. A new movable panel gets a `MapPanel` entry and key,
  a grip, a place and a block in `ScreenHost.DrawMap` and in `FrameOrderTests.DrawMapSurface`; `ResetMapPanels`
  (`L`) and Settings, Reset panel positions clear them all. `FrameOrderTests` holds the rules.
- **Scans:** the server owns the cooldown (`scanCooldownSeconds`, `ScanView.CooldownSector`/`CooldownUntilTick`,
  `ScanState.Cooldown`); the client only reads it through `ScanRules` (`Gate`, `CooldownSeconds`, `Strip`,
  `HandleKey`), so the `ScanSector` key, the card's button and the flight readout (`DrawScanStrip`) agree. The key or
  button again while scanning sends `CancelScan` (`PlayerInputBridge.CancelScan`), which the server honours only for the
  sender's running scan. A scan is bound to its hull (`ScanView.Hull`): `Strip` shows nothing for another hull, and a
  control change ends the scan as `Idle`, so no result is shown for it. A change
  to the wire bumps `ProtocolInfo.Version`. The card closes on any click outside it (`MapCardState.Click`,
  `RightClick`); rules in `docs/roadmap/exploration.md`. Check with `--open scan-pilot` and `--open scan`.
  The scan pulse is `ScanPulse` (when it shows, driven from `WorldView.Update`; figures in
  `content/visuals/scan.json`) and `scan_pulse.frag`, its own pass after tone mapping in `SceneRenderer.Present`. It
  reads the scene's depth, which is kept only on frames with a pulse, and stays out of the gas, shield and lens
  passes. It draws only on surfaces (scene depth) and in gas (the sensors' envelope), never on empty space, and is
  one pulse per completed scan, none while a scan runs. Surface ripples come from `ScanWaves` (fixed 32, offered by
  `AddRock` and the hull loop, largest on screen kept), uploaded per frame slot to set 2 of the pulse pass. `ScanPulseTests` holds when it starts. Check with
  `--open scan-pilot` (pulse about 6 s in; also with `--sector 127,-1,-127` and `133,0,-77` for gas) and
  `--open scan-command` (the command view pulled back over the ship).
- **Orders and drones:** an order is a `TaskOrder` (`World/Orders.cs`): task, phase, issuer, actor, base hull and bay,
  point (base frame, metres from its pivot), subject, until. `ServerHost.TickDrones` (`ServerDrones.cs`) is the one
  executor: it runs a fixed table of 256 before the hull round, whoever issued the order, and turns each into the
  drone's `HullOrder` (`MoveTo`), so clients predict drones with the same autopilot. A new task (fetch, scan, charge,
  a mining laser) is an `OrderTask` value and one executor case, never a new path. Bays: the `droneBay` part (`BaySpec`
  from `PartBay`; "Drones and scanners on a ship of parts (P9)"), at most `DroneBayRules.MaxBays` a design, listed
  in `HullDesign.Bays`. The hatch is the part's face (`PartBays.Hatch`). `DroneBayRules` holds the shared geometry (hatch, `HatchClear` through the collision tree, launch, staging,
  dock and hold points). The server keeps a page of `BayRecord`s per hull with bays (`HullInfo.BayPage`): stocked,
  out, pending, rebuild tick. `CreateHull` attaches it (full), `ReplaceHull` calls `CarryBays` before destroying the
  old hull; lost bay parts empty their bay. Drones are hulls of the `workDrone` design (`HullInfo.WorkDrone`):
  never piloted, refused by `TakeControl` and fleet orders, left out of the fleet list, replicated as ordinary hulls
  and seen through `MaySeeHull`. Caps are `rules/drones.json` (shared): per player, and `HullReserve` below the
  255-hull ceiling. Wire: protocol 64, `DroneCommandMessage` (39, reliable, after admission, one command per
  `commandSeconds`) and `BayMessage` (40, the flown hull's bays and the newest `DroneReply`, reliable on change).
  Save: codec 17 keeps each bay's drones and rebuild; drones out are docked by the capture and never saved. A lost
  bay is saved empty, and its drones out are docked in the hull's other live bays as far as those have room
  (`ServerSave`): counted back into the lost bay, the load rule refused the world.
  Fetch (D2): `OrderTask.Fetch` on a free container (`ServerDroneFetch.cs`, shared rules in `DroneFetch`). Drones
  never stow: they carry a container to the hand-over point straight out from a tractor mount (`DroneFetch.Handover`,
  `handoverMetres`) and set that beam's claim (`TractorSimulation.Receiver` picks the mount and rack), so packing,
  staging and stowing stay the tractor's one rule. `FreeContainer.FetchHull`/`FetchMount` are server-only, never sent
  or saved (`Restore` clears them): no tractor acquires a fetched body and no second fetch takes it; claims and
  `MayPickup` are the tractor's. Carry is per bay tier (`bay.carryKg`, `bayTiers.carry`); the group lifts only when the
  drones within `tetherMetres` of their places (`DroneFetch.Place`, phase 1) carry its mass, at
  `carryAcceleration` times their carry over the mass, never above `carryFollowShare` of the weakest holder's push
  (`DroneFetch.CarryAcceleration`), at most `carrySpeed`, round the hull when the straight way crosses it
  (`DroneFetch.CarryGoal`). `TickCarries` runs after the tractors pull
  and before loose cargo drifts; a group whose drones (out or launching) no longer carry the mass drops it
  (`DroneReply.Dropped`). Every drone is flown through `ServerHost.Steer`, never `Fly` straight: it hands the
  autopilot a target that makes it ask for the place's frame velocity plus closing on it (`DroneSteering.Wanted`,
  `Target`; a slow drone is never given a target under the arrival distance), so drones keep up with a moving hull or
  body with no wire change. On its way a drone keeps `separationMetres` from its hull's other drones
  (`DroneSteering.Apart`), goes round its own hull's capsule plus `clearanceMetres` (`DroneSteering.Around`, the one
  rule for both kinds of ship; `HullDesign.KeepOut`, `KeepOutShape.Holding`: the capsule along the longest axis of the
  box round every block or part and mount, a sphere for a compact hull) and round its load to a place on the far side.
  Out from inside is out from the capsule's core, so from a long hull's side; a target inside it is come at only from
  its own side (straight within the cone over it, inside or out), else round; a leg round turns at most to the tangent
  and never under 20 degrees, so it never dips back in. Never measure "out" from the mass centre again. A fetch that is over parks its drones: `EndFetch` puts every drone that was on
  it back on `OrderTask.Hold` at the place a launch gives it (`ToHold`), whether the load was delivered, dropped,
  refused or timed out, so they stay out and wait for the next container or chunk. They dock only when they are called
  home: a recall (`,`, the popup's button), a jump or the loss of the base hull (`ToRecall`). Any drone called home
  flies to its own slot beside its bay's hold point first (`HomeSlot`, recall phase `RecallFromAfar`), and only one
  drone of a bay lines up at a time (`LaneTaken`).
  Tests: `DroneFlightTests` (one per cause: moving hull, light load, crossing, far side, docking) and
  `DroneSteeringTests`; rules and numbers in `docs/roadmap/drones-mining.md`, "Drone flight as built". Wire: protocol 66, `DroneCommandMessage.Subject`,
  `BayView.Fetching`, replies 11–20; protocol 77 tells every client which drones carry which body
  (`DroneCarryMessage` 52), sent only to those that may see both, and never saved. Interface: `FetchContainer` (`/`)
  on the hovered free container (`WorldView.HoverContainerId`) or the targeted one, the target panel's FETCH WITH
  DRONES button
  (`DrawFetchButton`), the chip's "N FETCHING". Tests: `DroneFetchTests`. Capture:
  `tools/prepare_drone_fetch_capture.py` then `--open cargo --jettison 5 --drone-fetch 12` (jettisoned at 6 m/s, out of
  beam range before its pickup delay ends; delivered about 42 s in); `make bench` runs it for 50 s.
  Interface: `LaunchDrones` (`.`), `RecallDrones` (`,`), the DRONES chip in the module strip (`DroneUi`,
  `DroneTracker`). Tests: `DroneBayTests`, `PartDroneTests`.
  Drone settings popup and auto pickup: a click on the chip toggles `DronePopup` (font-free state: open, `Follow` the
  hull, `Press` outside closes, never the chip's own press) and `DrawDronePopup` (`Screens.Modules.cs`, fixed height,
  an ImGui window placed over the chip; Escape is `BackStep.DronePopup`). Its button is `DronePopup.LaunchOrRecall`
  (the keys' own calls); its checkbox is `DronePopup.ToggleAutoPickup`, which asks `PlayerInputBridge.SetDroneAutoPickup`
  and reads the answer back from `BayView.AutoPickup`, never a copy of its own. Server: per hull, `BayPage.AutoPickup`
  (carried by `CarryBays`, saved: codec 19, `SavedHull.AutoPickup`, refused on a hull with no bays), set by
  `ReceiveDroneSettings` (protocol 67, message 43, own `DroneSettingsNext` rate limit, owner's live non-drone
  non-wreck hull with bays only). `ServerHost.TickAutoPickup` (`ServerDroneAuto.cs`) looks at `autoPickupWindow`
  containers a tick from a rotating cursor and starts a fetch through `StartFetch`, the one body of the manual `/`
  fetch: never a second path. Skips containers a tractor or drones have, the owner may not take (`MayPickup`), out of
  range or sensor sight (`Covered`), reached by the hull's own beam (`TractorSimulation.Reaches`), or refused lately
  (four-slot `AutoSkip`, `autoPickupRetrySeconds`). Every free drone goes out, one fetch a body: it starts as many
  fetches at once as the hull has drones free (those holding station first, then those still in the bays), up to
  `autoPickupMaxFetches` (4) a hull, which is a fixed table of `DroneBayRules.MaxFetches` fetch records in `BayPage`
  (`Fetches`: body, launches still to come, place, end). `FetchesOf` counts them and forgets a record whose drones are
  all out and gone; `FreeCarriers` says whether a drone is left. Ore fetches share the cap, and the bins' room is
  promised once: `TickAutoOre` takes off `OreOnItsWay` (chunks fetched or beam-held), so several fetches never promise
  more than the bins hold. A manual `/` fetch runs beside them and is not capped. A fetch that is over frees its drones
  at once, and the ones holding station go before any more are launched; a manual recall pauses it
  (`autoPickupPauseSeconds`), a manual launch ends the pause. The second checkbox, "Pick up ores", is in
  "Ore collection (R4)". Tests:
  `DroneFetchTests` (auto pickup), `DronePopupTests`. Capture: `tools/prepare_drone_fetch_capture.py`, then
  `--open cargo --jettison 5 --drone-autopickup 3 --drone-popup` (scripted runs only); `--drone-ores <s>` turns
  "Pick up ores" on, for `--open ore`. Capture:
  `--fly-parts --open drones` (the Surveyor: launch 3 at 1.5 s, recall at `--drone-recall`, default 14 s); `make
  bench` runs it.
- **Drone scans (D3):** one scan, a group job: the true bulk composition at `scans.resolution` (0.1 %) and a map
  (veins as polylines with a radius per point, pockets with kind and ore, a 64-cell surface heat map: unstable pocket
  under a cell, how near rich ore is). There is no second level: never add a kind or a cheaper scan beside it.
  Shared rules are `World/DroneScans.cs`: `DroneScanning.Needed` (drones from size, shape stretch and line of sight:
  each drone covers the smaller of the cap it sees from the standoff and its sensors' `coverageSquareMetres`; together
  `cover` times; at least `minDrones`, more than `maxDrones` refuses TooLarge), `Place` (golden-spiral directions, the
  standoff off the surface `RockInteriorSurface` gives that way), `Travel` (around the bounding shell, at most
  `travelStepDegrees` a leg, so no leg cuts the rock). Figures are the `scans` entry of `rules/drones.json` (shared;
  `DroneScanRules` holds coverage, cover, drone limits and scan time directly).
  The server is `ServerDroneScans.cs`: one `ScanGroup` per bay page (one scan per hull), `StartDroneScan` (the one way
  in: sight through `Covered`, range, count, holders first then launches, else TooFew with the count), orders
  `OrderTask.Scan` in the one executor (`ScanOrder`), `TickDroneScan` (Moving, Ready when all hold,
  Scanning only on the player's order, then `CompleteDroneScan`), `EndDroneScan` (drones fly around the rock to the
  ship's side, `ScanOrderPhase.ScanLeaving`, then an ordinary recall). The result is `DroneScanResults.Build` from
  `RockInterior` on the server only; a client shows `SessionSnapshot.DroneScans` and never describes an interior.
  Kept per owner (`DroneScanRecordRules.KnowledgePerOwner`, 32; a newer scan of a rock replaces the old; otherwise the
  oldest gives way). Wire: protocol 71, `DroneScanCommandMessage` (49, own rate limit: request names a rock, start and
  cancel none), `DroneScanResultMessage` (50, one record, `DroneScanCodec`, at most 1,279 bytes), scan fields in
  `BayView` (40). Save: codec 23 (older saves, survey records included, are refused by layout like any older codec),
  `WorldSnapshot.DroneScans`,
  `RestoreDroneScans` is the load rule (owner, rock, resources, time, each rock once). A scan group is never saved: a
  saved world docks its drones. Tests: `DroneScanTests`. Client: keys `DroneScan` (`;`) and
  `ToggleScanHologram` (`\`) through `DroneScanUi.Press` (Ready starts, the key again cancels); the target panel's
  DRONE SCAN button and the drone result rows are `Screens.DroneScans.cs` (a drone record is shown in place of the module
  analysis, through `DroneScanRecord.AsObservation` and `RockComposition`); the hologram is `ScanHologram` (font-free,
  fixed buffers) drawn with the ImGui draw list from `WorldView.TryGetRockPose`; figures are `droneScan` in
  `content/visuals/modules.json`. Tests: `DroneScanUiTests`. Capture:
  `--open drone-scan` (the rock-scrape placement without scraping; `--drone-scan-hold <s>`
  stays READY that long, `--drone-scan-camera dist,yaw,pitch` with `--drone-scan-camera-at <s>` moves the command
  camera); `make bench` runs it for 30 s and fails unless the result arrived.
- **Debug: add container (temporary, local games only):** `EditorRequestKind.AddContainer` asks for size/resource in
  one rack of the edited hull. Only scripted captures send it (`--open cargo`, through `PlayerInputBridge.AddContainer`);
  `ServerHost.AddContainer` checks the edit token, owner, controlled hull, in-process transport, `AllowDebugFill`, rate
  and `HasRoom`, then uses `TryAddCargo` and the shared packing rule; a ship with no rack answers `PartShip`. Empty is
  resource -1; other choices fill to content density. Remove with the debug fill feature.
- **Debug: fill tank (temporary, local games only):** `EditorRequestKind.FillTank` (protocol 54) asks the server to fill
  the listed tank parts of the edited hull; `ServerHost.FillTanks` checks everything first (edit open and the sender's,
  token, each part in range and a live tank, a quarter second apart) and writes through `BlockStateStore.TankLevels`
  and `TankFuel.Total`. `ServerConfig.AllowDebugFill` gates it: on for private local games (`App`, `LocalWorlds`), off
  for hosted ones, a dedicated server needs `--debug-fill`; every `EditorState` carries the flag
  (`EditorView.DebugFill`). The workshop's Fill tanks button is `ShipEditor.CanFillParts` / `FillParts`; answers come
  back as `EditorReason.FillDone`/`FillOff`/`FillRefused`, kept out of the edit's own refusals and posted as notices.
  Remove the button, request, reasons, flag, notices and setting together when it is no longer needed.
- **Research:** `content/rules/research.json` is shared. Every buildable part id and size must appear once.
  Keep prerequisites earlier in the file. Index is the bit in `ResearchState.Held`. Free rows cover the Starter and new ship root.
  `ServerHost.UnlockResearch` charges through `ResearchRules.Unlock`. Check both paths in `ServerEditor` before catalogue admission or reuse.
  Protocol 91 sends the owner their state after catalogue admission and on change. Codec 29 keeps it in `SavedOwner`.
  `FirstShipChoice.Example` grants new owners the full tree for scripted runs and tests. Existing owners keep their progress.
  `ResearchView` and `PartWorkshop` use the session snapshot. Capture `--open research` and `--open part-edit-laser`.
  Tests live in `ResearchTests`, `ContentIdentityTests`, `SaveLifecycleTests` and `FrameOrderTests`.

- **Part workshop:** private local game menu, `--start local --open part-edit` with a muted capture.
  Append `-fit`, `-refused`, `-mirror`, `-radial`, `-loose`, `-slide`, `-rotate`, `-length`, `-bay`, `-search`, `-load`, `-hover`, `-options` or `-groups`.
  `--part-covers` closes every bay's cover through the draft's own edit (part-edit and part-build views).
  Set `UiScale` to 2 in scratch settings for the large interface. `make bench` includes `part-edit-full` (128 parts, mirror).
  `PartWorkshop` drives `PartDraft` and emits poses for `ShipPartRenderer`. `JointOf` supplies the frame for handles;
  Slide draws double-ended U and V arrow handles on surface attachments, Rotate draws rings, Length draws a handle.
  `Screens.Workshop.cs` draws with `EditorLayout.Of` and the shared pieces in `Screens.EditorKit.cs` (category rail, search
  field, card frame, equal button rows, `StatRow`, bottom bar), under `DrawTopBar` (which stays visible and leaves Settings active).
  Left panel: vertical icon rail with tooltips, search, category caption, scrolling cards (rasterised part picture following the
  chosen or hovered size chip, falling back to the swatch when not ready; name, description, size chips, mass and real figures only),
  then TOOL, SYMMETRY and SNAP rows below. Right panel: SHIP, RAW ORE, HAND and wrapped WARNINGS in `Theme.Bad`.
  Centred bottom bar: status, key hints and Save…, Load…, Undo, Redo, Leave.
  Part pictures are built once on a worker (`PartPreviewJob` in `App.cs`, `PartPreviewRasteriser`, `PartPreviewAtlas`, uploaded
  with `Texture2D.FromRgba` and registered once with `UiContext.Register` as `PartPreviewSheet`, outside the frame loop): fixed
  three-quarter view fitted to the margin, paint/metal/emissive normal-length decoding matching `mesh.vert`/`mesh.frag`, supersampled
  straight-alpha RGBA8, one atlas sized from the catalogue count (refused at load if it cannot fit) with card and hover cells per
  catalogue entry at default length. Resting on a card shows a non-interactive hover info panel (`WorkshopCardHover`, `WorkshopPartSpec`,
  `HoverPanelFlags` with `NoInputs`) to the right of the left panel, top-aligned with the card and clamped inside the screen (never under
  the pointer, hidden while holding or dragging), showing the larger picture, name, class sizes, description and real catalogue stats
  through `StatRow`. Capture it with `--open part-edit-hover`.
  Figures, `preview` settings and card/group copy live in `content/visuals/part_editor.json` (`WorkshopLook`, `WorkshopPreviewLook`). The free-standing workshop stays out of flight, wire and world saves; bound to an edit it is the view of a real ship ("Built by the player (P3)").
  `PartStore` uses the design folder's `parts` subfolder and `PartBytes`. Tests: `PartWorkshopTests`, `PartPreviewTests`, `FrameOrderTests`.
  Saves, loads and the window's close request are in `PartWorkshop.Files.cs`: work on workers, taken by `Follow` in
  `Update`. Nothing may wait for a disk, and `Quit` ends with its dialog (the `Dialog` setter).
  `Radial` and `Copies` read the held group's mode. Only `Symmetry` may write the player's own setting.
  What an action did goes through `Tell` and stays for `feedbackSeconds`; `Result` is the aim's answer each frame.

- **Editing a ship:** every ship is edited in the workshop ("Built by the player (P3)"). The limits are in
  `EditorRules`, `content/net/editor.json` and `docs/hosting.md`; change all three. A design reaches the catalogue
  only through `DesignBytes.Decode` on a worker, the catalogue only grows (`DesignCatalogue.Append`,
  `GameContent.WithDesign`), and a hull never changes design: it is replaced. A client is sent hulls of a new design
  only after `DesignReady`; never use `CatalogueReady` for that, it stops everything else the client sends. A repair
  (`RepairEdit`) replaces the hull by the design it already has: same number, nothing appended;
  `HullDesign.NeedsRepair` is the one test of damage for both sides. A design need not fly: `DesignBytes.Decode` checks
  structure and finite figures, not capability, so shared flight code must stay right at zero thrust, torque and
  power. `EditorSessionTests` ticks a server and clients by hand and says a mesh is installed through
  `PlayerInputBridge.ReportInstalledDesigns`, as the renderer does. The client side is `ShipEditor` (the edit's
  protocol: grant, upload, answers) and `PartWorkshop` (the draft and the view).
- **The New ship dialog and the drone's keys:** `NewShipDialog.HandleKeys` is the one place the editor key is
  read in the shortcut phase (`ScreenHost.HandleEditorShortcut` only calls it): in the escape drone
  (`SessionSnapshot.OwnIsDrone`, from the snapshot header's flag, protocol 42) the plain key opens the dialog and
  fires `TipTriggers.DroneEditHint` every time, `Ctrl` with it edits the drone through `ShipEditor.Request`; in a
  ship, and with an edit open, the workshop reads it. The dialog is a surface:
  `WorldInputEnabled` is false while it is open, so the pointer is shown and no click or flight key reaches the
  world, and it keeps the caret in the name field (`NewShipPanel.DrawBody`). Enter and Escape are read in the
  shortcut phase, never from the field; a tip's Escape comes first (`_tipBack`). The name is checked as typed by
  `NewShipDialog.Check`, the server's own rules (`ShipName`); a server refusal comes back through
  `SessionSnapshot.NewShip` (`Serial` above the sent one) and is shown in the dialog. Cancel and Escape do nothing
  while the server works (`Busy`), so a grant is never left unclaimed. A created ship is handed to the editor
  (`ShipEditor.AwaitCreated`), which opens the workshop only when that hull is in the snapshot, and then tracks the
  *granted* hull, not the flown one: `WorldView.EditedPosition` and `EditedOrientation` (`WorkshopAnchor`,
  `WorkshopTurn`) are the pose the workshop draws at; never read `Own*` in editor code.
  Closing the edit of a ship just built, by Launch or Leave only, hands control to it (`ShipEditor.FollowHull`,
  taken by `WorldView.FollowBuiltShip` with the usual control request; a refusal is `ShipEditor.FollowNotice`).
  No other edit, and no edit the server ended, ever does. A new ship's
  draft is never kept for "press the key to go on". `FrameOrderTests` runs the dialog headless with the
  production keys and panel helper through a real server, and `EditorSessionTests` has the flag through a session.
  Check with `--open new-ship`, `new-ship-refused` and `new-ship-editor`.
- **Saved worlds:** the contract is in `docs/save-foundation.md`; change it with the code. State the server
  must not lose goes into `WorldSnapshot`, its codec (bump `WorldSnapshotCodec.Version`), `ServerHost.Capture`
  and `RestoreWorld`, with a load rule for it; `SaveLifecycleTests` saves a world with one of everything and
  loads it back through an in-memory store. Anything that makes a saved world grow asks `HasRoom` first. The
  tick never touches the store and takes no memory to capture; the store is used by `SaveWorker` alone. A hull
  created on the server goes through `CreateHull`, and a connection is seated with `SetHull`. Never let a
  remote connection in as an owner by a name, an address or an account the server did not verify. The store on
  disk is `SqliteWorldStore`: the lease before anything is opened, a read-only look before the writing
  connection, `Failed` only when it knows nothing changed, and nothing after a commit may report it undone.
  A new SQLite package means reading what changed and updating `AuditedSqliteVersion` and its source id
  together; `SqliteWorldStoreTests` runs on a real disk and in a second process, so keep it passing there.
- **Deleting saved worlds:** only `WorldLibrary.Delete` (via `WorldShelf.Delete`, on a worker); the contract is
  "Deleting worlds" in `docs/save-foundation.md`. Take the lease, rename `world.db` to its tombstone, then remove
  files, so a crash never leaves a world the library lists; `RecoverDeletions` finishes the rest. Never follow a
  link, never delete a folder without a `world.db` or tombstone, never delete a leased world. `WorldDeletionTests`
  holds the rules; its `WorldDeletion.Trace` hook makes a step fail.
- **Opening, leaving or replacing a session:** only through `SessionLifecycle` (`App.Lifecycle`): close with
  `BeginClose`, stop reading the session, dispose it on a worker, and open the next only after that, so a world's
  lease is free. Disk and network work for it runs on workers (`LocalWorlds`, `WorldShelf`), never on the frame.
  A close that is not clean is reported (`CloseReport`) and holds back what was to follow, quitting too. An open
  takes a cancellation token and stops before the disk and before the server starts; whatever an abandoned open
  still makes is closed by its own cleanup. `--save-fault slow|fail|unknown|degraded` with `--open leave`,
  `--capture` and a scratch `--worlds` captures the saving screen and the reports. `SavedWorldPlayTests`
  runs it against real servers on a temporary folder.
- **A jump offered anywhere in the interface:** the command view's right-click menu (`WorldView.CourseMenu`),
  the map's course menu and the pinned sector card all read one `JumpPlan` (`WorldView.PlanJump`, which calls
  `JumpRules.Evaluate` per selected ship) and one set of rows (`ScreenHost.DrawCourseRows`); never work out range or
  risk a second way. The ship being flown is only plotted (`PlotJump`, answered through
  `Exploration.Navigation`); other owned ships get `IssueFleetOrder`. A right click in the command view opens the
  menu and orders nothing; Escape (`ScreenHost.NextBackStep`) and a press elsewhere close it. `FrameOrderTests` runs
  it. Do not build text inside another `Kit.F`: build the inner figures first.
- **Notices** (snackbar messages at the top right): kinds, text, accent, duration and click action are data in
  `content/visuals/notices.json` (`NoticeCatalogue`: refuses an unknown kind, action, accent or action key, a repeated
  id, a kind of `NoticeKinds` with no entry). Code posts through one call, `ScreenHost.Notify(NoticeKinds.X)` (or
  `NoticeBoard.Post`); new message = new `NoticeKinds` constant, an entry in the file, and a case in
  `NoticeTracker` or a `Notify` call. A new click action is a `NoticeAction` plus its case in
  `ScreenHost.RunNoticeAction`. `NoticeBoard` (font-free) is one fixed ring of 32: four shown newest on top, the rest
  wait and start their timer only when shown; the oldest waiting is dropped when full, a shown one never. Hover holds
  a notice, the X or an action click fades it out at once. `NoticeTracker` turns snapshot changes into posts, once
  each and only for the own hull (`ModuleScanView` Completed, NoPower, Cancelled; `ScanView` Completed; `NewShip`
  Created); it never reads cooldown fields. The ship editor's outcomes post through `EditorNoticeTracker` (font-free,
  fed `ShipEditor`'s stamps, `NoticeAt`/`FollowNoticeAt`, once each): `shipFlown` (built ship applied), `shipRebuilt`,
  `editRefused` (a server refusal or end, posted with its reason as the text), `followOutOfSector`, `followMissing`, and
  `editAsking`, a waiting notice posted after 0.4 s of waiting and withdrawn (`NoticeBoard.Withdraw`) when the server
  answers. A message whose words are only known when it happens passes them to `NoticeBoard.Post(kind, text)`: UTF-8,
  copied into the entry, at most `NoticeCatalogue.MaxText` bytes, read back through `TextAt`. Nothing is drawn at the
  top centre for these any more. The panel is `NoticePanel`: one window, placed by `PlanNotices` under the
  bar, the performance overlay and the command view's fleet list, left of the editor's details panel. It takes no
  input while the pilot pointer is captured, never changes `PointerFrame`, and the map blocks its rectangle
  (`BlockMapForNotices`, `Claim`). Posting, updating and drawing take no memory. A scripted run shows none unless
  `--notices-sample on|stack` (`stack` posts six at once). `NoticeTests` and the notice tests in `FrameOrderTests`
  hold the rules.
- **In-game tips:** text, anchor and trigger of every tip are data in `content/visuals/tips.json` (`TipCatalogue`:
  refuses unknown triggers, actions, repeated ids and a trigger with no tip). Key names in text are `{InputAction}`
  placeholders, resolved from the loaded bindings. A tip belongs to its surface: `TipSurfaces` fires the map's, command view's and editor's tips when each opens and
  withdraws them (`TipBoard.Withdraw`, nothing hidden) when it closes, so a map tip never waits behind the command view's. Code only fires a trigger from `TipTriggers`: one call,
  `ScreenHost.FireTip(TipTriggers.X)` (or `TipBoard.Fire`); new moment = new constant, new tip entry. The rules
  (stack, Next, Close, tick) are `TipBoard`, font-free; the panel is `TipPanel`, placed by `TipPlacement` before the
  map and panels are laid out. Hidden ids are `ClientSettings.HiddenTips`, saved by the client when they change.
  The title bar drags the panel (`TipPanel.Draw` returns true while held; only with the pointer free): the shift from
  the anchor's place, in unscaled pixels, is saved per anchor (`TipPlacement.KeyOf`, `ClientSettings.TipPositions`,
  `TipBoard.Shift`/`SetShift`) once the bar is let go, kept on screen by `TipPlacement.Place`, and cleared by Reset tips.
  The panel is one window without keyboard navigation and takes no input while the pilot pointer is captured; it
  must never change `PointerFrame`. A surface under it that does its own pointer routing blocks its rectangle (the
  map: `BlockMapForTip`, `Claim`). Escape goes to `HandleTipShortcut` first; every other Escape reads
  `BackPressed()`, which stays quiet on that press, and the editor's shortcut skips the frame. A scripted run shows
  no tips unless given `--tips-sample`. `TipTests` and the tip tests in `FrameOrderTests` hold the rules.
- **Power and the energy readout:** the draws are `FlightModel.Step`'s, which also fills `PowerFlow` (generation, idle,
  thrust, shield, jump drive; gross, so a full battery does not hide it). Thrust includes ion parts' draw, which for
  them is all thrust costs. `HullSim.Step` keeps it in `HullBody.Power`,
  `HullField.Step` in `HullInfo.Power`, and `ClientWorld` smooths the own hull's into `HullView.Power`. Never work a
  draw out a second way for the interface: the net figure, its arrow, the strip's shield mark (`FlightConsole.NetPower`,
  `ShieldDraw`, `Flow`) and the Energy tooltip (`ConsoleTip.Energy`) all read it. Look and thresholds are in
  `content/visuals/power.json` (`PowerReadout`). A shield emitter's `powerDraw` and `shieldRestartPowerMultiplier` are
  tuning (`docs/direction.md`, "shield power must be felt and seen"); `PartShipShieldTests` and `StarterShipTests` hold
  the shipped designs' figures, so retuning a design or the content runs them. Check with `--break-shield` (below).
- **The fuel readout:** `ConsoleFuel` (font-free) reads `HullView.Fuel` only: tank present, level (`FuelLevel`, low mark
  `fuelLowFraction` in `content/visuals/power.json`), signed flow (negative while burning, zero under
  `fuelSteadyKgPerSecond`), minutes left. The row is `ScreenHost.DrawFuelRow`, part of `FlightConsoleLayout`
  (`FuelTop`, `FuelRow`; `ConsoleTop` includes it); each fuel's cell (`ConsoleFuel.CellRect`, `CellAt`) is its own
  hover target with its own tooltip (`ConsoleBar.Fuel` plus a `FuelPick`, `ConsoleTip.Fuel`); a gap between cells is
  none. A click on a cell opens that fuel's callout: `FuelCallout` (font-free state, `Point` reads the click the way
  `FlightConsole.Hovered` reads the hover, `Follow` keeps it to the flown hull), drawn by `ScreenHost.DrawFuelCallout`
  in the pilot and command views from `HullView.Tanks` and the tank parts' bounds (outlines are projected lines, never a
  mesh; clipped above the console in the pilot view). Grouping and label places are `FuelCalloutLayout` (fixed
  buffers, at most `MaxLabels` 8, grouped in the hull's frame); figures are `callout*` in `power.json`. Escape closes it
  through `BackStep.FuelCallout`. In the pilot view a shown pointer reaches no world button, so a click on the row needs
  no blocking; never change `PointerFrame` for it. `FuelCalloutTests` and the fuel tests in `FrameOrderTests` hold the
  rules. Low and empty notices come from `NoticeTracker` (own hull, once per crossing; six kinds in `notices.json`). A hull
  with no tank (the electric drone) shows one cell, "FUEL NO TANKS", and posts no fuel notice.
  Check with `--hold-thrust 1` (scripted runs only: holds the forward axis, as the window is never focused) at
  `"UiScale": 1` and `2`, and the callout with `--fuel-callout <fuel>` and `--fuel-tip <fuel>` (scripted runs only;
  add `--open command` for the command view), with `--hurt-fleet 1 --hurt-kind tank` to lose the last tank.
- **Thrust and fuel:** a jet part pushes the hull along its nozzles and burns its part's fuel (only bipropellant
  today); `PartDrives` lists jets and tanks once a design, `ThrustTable` keeps thrust and burn per push direction and
  fuel, `PartAllocator` shares the pilot's demand out among the jets, and `FlightModel.Step` and `PartFlight.Step`
  (through `PartHull.Step`) are the one place that moves a hull and spends fuel, dampener braking included. Rated
  speed caps thrust there: thrust never raises speed past the limit (boost: twice), only the dampeners shed speed
  above it, and dampeners off keep it (`FlightLimitTests`).
  - Fuel is kept per tank: a design lists its tank parts in tree order (`HullDesign.Tanks`, at most
    `TankFuel.MaxTanks` 127), a hull keeps the kilograms in each with its block state (`BlockStateStore.Tanks`,
    doubles; a lost tank holds nothing), and `HullState.Fuel` is only their sum per fuel (`TankFuel.Total`): whoever
    changes a tank writes the sum again, and nothing sends or saves it. Never spend or add fuel another way, and keep
    the arithmetic plain and in tank order, as the client predicts with it.
  - The step fills `FuelFlow` (`HullBody.Fuel`, `HullInfo.Fuel`, `HullView.Fuel`, like `PowerFlow`) and writes
    `HullState.Thrust` (`ThrustState`: which way the hull is pushed and which kinds of part fire), which every hull
    record carries, so effects read it for any hull and never work thrust out a second way.
  - Only the own hull's tanks are sent, in the snapshot header (`SnapshotHeader.OwnTanks`: a count and a double a
    tank; the header with the own lasers' heat and rams is 1,272 bytes at most): 255 records and that header fit a snapshot
    (`ProtocolTests`). Other part ships' tanks follow the records ("Other part ships' tanks (protocol 82)").
  - An ion jet names no fuel, burns none and pushes on power alone: `ThrustTable`'s ion column (`IonIndex`), its draw
    kept per push direction (`FlightParams.IonPower`), cut with all thrust when the battery is flat. Never give it a
    fuel or a tank; `ThrustState` bit 4 says it fires. The drones are all ion and have no tanks.
  - Flight turns the velocity into the hull's frame and back with `HullRotation` (exact, keeps zero at zero), never
    `Vector3.Transform`, which on .NET 10 returns about 7.5e-9 for a zero vector: a hull that had turned never came
    to rest. The dampeners take a drift under `FlightModel.RestSpeed` (1e-4 m/s per axis) to zero without firing.
  - Nothing refuels. `ServerHost.CreateHull` says whether tanks start full: a first spawn (`SpawnFleet`) and an escape
    drone are full; a ship built new from the drone starts empty; a hull that replaces another (edit or repair) keeps
    fuel by `PartFuel.Transfer` ("Built by the player (P3)"). A repaired lost tank stays empty. A save holds each
    tank (`WorldSnapshot.TankFuel`, load rule `BlockStateStore.TryRestoreTanks`).
  - A new fuel needs a `FuelKind`, a slot in `FuelTanks` and `ThrustTable`, the wire, the save codec and a load rule.
    Tests: `PartFlightTests`, `FlightLimitTests`, `PartShipTests`, `PartFuelTests`.
- **Exhaust on rock:** `RockExhaust` uses the exact drawn plume and its shield clip, with at most 16 nearest
  candidate ray/rock pairs per frame. `RockExhaustSurface` caches bounds over shared finest facets; ice uses
  its exact eight planes. Only fine-detail drawn rocks participate. The 4,096 dust slots and 64 rock-local
  marks are fixed pools; nearby marks merge and the oldest is replaced. Peak intensity survives fading exhaust.
  `RockExhaustLook` validates each kind's response in propulsion.json: cooling over 5 s, soot held for 20 s then
  faded by 30 s. Marks shade the actual rock in `mesh.frag`, selected by four exact 16-bit masks in `MeshInstance`;
  frame binding 3 holds 64 three-vector records. No tangent quads or scene-depth copy. `rock_effect` draws only
  additive, depth-tested dust; it never darkens the existing scene. No wire or save changes.
- **Plumes:** a part ship's catalogue mesh lists one `ThrustNozzle` a jet (`MeshBuilder.PartHull`), so plumes read
  only `HullView.Thrust` and the design's nozzles (`ThrustEffects`, fixed tables, no memory in a frame) and are drawn by
  `plume.vert`/`plume.frag` after the solid scene, nothing when nothing fires. An ion jet's plume kind is `ion`: a
  steady glow and a beam worked out from the ray's closest approach, with no sparks, shock nodes, flicker or burst.
  Looks are `content/visuals/propulsion.json` (`PropulsionLook`). Check with `--thrust` captures (below).
  Paint and light colours in the looks are linear values, as `mesh.vert` reads them: a colour taken from a picture
  must be converted from sRGB first, or it comes out pale.
  Shield exhaust reads those same drawn plumes (`ThrustEffects.Capsules`), never recalculates thrust or nozzle geometry.
  `ShieldExhaust` ray-tests the actual cached shell triangles, rejecting own hull ids and bounding spheres first.
  Cached groups of 64 triangles, and a bound round every eight groups (`ExhaustParentGroups`), reject most work; at
  most 262,144 triangle tests a frame. An incomplete search installs neither a clip nor a splash. Queries read CPU
  caches, never write-combined GPU upload memory.
  First foreign entry supplies one tangent clipping plane to `plume.vert/.frag` (gas, ion beam and sparks) and a
  splash at that exact point. Its radius follows the drawn plume profile there, multiplied by `shieldSpread`;
  `shieldStrength` and `shieldColor` tune the response. Reach is the plume's own grown length, with no second reach.
  Each shell keeps eight nearest splashes in fixed per-frame storage (25 vec4s, set 0 binding 2, `gl_InstanceIndex`).
  Zero strength disables both clipping and splash for comparisons. The mask pass never reads the data.
  No scene-copy, pass-order or frame.glsl change.
- **Interface mode and the windows:** `InterfaceMode` is the latch and its key; `ScreenHost` treats it as the old
  social workspace (a surface: pointer shown, `WorldInputEnabled` false). Every window is a `SocialPane` drawn
  through `BeginPane`, pinned and placed by `FloatingWindow`, kept in `SocialPanes` and saved by `WindowLayout`
  (`ClientSettings.Windows`, unscaled). The Ship window (`I`, `SocialPane.Ship`, `Screens.Ship.cs`) replaces the old data sheet: `ShipSheet` (font-free) picks its subject (flown hull, command selection, selected rock) and which sections show; figures are `HullView.Stats`, the design and the flown hull's live state, never a second computation. Capture with `--open info`; tests `InterfaceWindowTests`. A new window: add a `SocialPane`, its name in `SocialPanes.NameOf`, its
  size and fallback place, a top bar tab, an action in `controls.json`/`bindings.json`. The Charts list is
  `ChartCatalogue` (font-free, allocation-free); its jump goes through `ChartActions` and `JumpPlan`, never a
  second range check. Rules in `docs/windows.md`; `InterfaceWindowTests` and the interface tests in
  `FrameOrderTests` hold them.
- **Module interface:** the scanners are parts ("Drones and scanners on a ship of parts (P9)"): `HullStats.Module(family)`
  is the equipment, chosen by `PartHull.Figures` from the parts a hull still has (best quality, mark, then tree
  order), and `ModuleEquipment.Mount` is the part's index plus one; a scan ends when that equipment changes, which
  losing the part does. Charting is the cockpit's (`Charting`). What the player sees of a scan is `SessionSnapshot.Modules` and nothing generated: the target panel
  never reads ore or mass from the sector (`FindAnalysis`), gas shows only resolved shares (`GasLedger`), the locator draws
  observations (`DrawLocatorVision`), never live positions. A key or chip asks through `ModuleRules.Request`, which sends
  only when `ModuleRules.Gate` says Ready; the server still decides. The gas scanner's target is `GasTargeting`, which uses
  the server's own `GasCloudQuery.SamplePoint`. Tier colours, locator classes, gas colours and strip figures live in
  `content/visuals/modules.json` (`ModuleLook`). A new module family needs a `ModuleFamily` slot in `ModuleRules`, an action,
  a chip, a tip and a `ModuleInterfaceTests` case. Scans take no memory, the first one included: the survey worker's sector
  buffer is sized for the largest sector in its constructor (`Galaxy.Reserve`), the tick compares equipment by hand
  (`ModuleEquipment.Equals`) and finds a connection by reference, and the interface keeps no cache that the first mark or
  gas bar would build (`ModuleLook.ClassOf`, `GasColor`, `GasLedger`'s fixed kind table). Do not add a `Dictionary`, a
  lazy table or an `EqualityComparer`-backed compare to these paths; `ModuleScanAllocationTests` and `make bench-scans`
  hold it. Check with `--fly-parts` and `--open modules|gas|module-command`, `--target-rock`, `--module` on the
  Surveyor (`tools/prepare_scan_bench.py` makes a copy with short scans).
- **The advanced locator:** the `advancedLocator` part, of the same `asteroidLocator` family with `"filter": true`
  (`ModuleSpec.Filter`, `ModuleEquipment.Filter`), so cooldowns, chips, `HullStats.Module` and the equipment selection
  stay one locator.
  - One kind a ship: `PartRefusal.MixedLocators` from `PartAdmission.Check` (beside the one drive kind). Several of
    one kind stay allowed.
  - The filter is `LocatorFilter` (shared, font-free): a smallest and a largest diameter in whole metres and one bit a
    resource. A zero diameter is no bound; an empty mask is no ore narrowing (bare rock included), and with bits set
    only those mains are reported. `Valid` refuses bits this galaxy has not. It is a client preference
    (`ClientSettings.LocatorFilter`, sent with each pulse) and no server keeps it.
  - Wire: protocol 78, `ModuleScan` (33) 26 bytes: the two diameters and the mask after the family and the target. The
    reader refuses a range the wrong way round; `StartModuleScan` refuses a filter for a locator without one or for an
    ore this galaxy lacks as `InvalidTarget`, before dispatch and before any cooldown. `ModuleSurveyWorker` applies it
    in the locator's candidate loop, before the 256-place limit.
  - `ModuleScanRules.Disclose` keeps the radius for an advanced pulse and zeroes it for a basic one;
    `ModuleObservationRules.Valid` holds a locator record to no mass, grade or mix-in and to any radius, so a save may
    keep one (save layout unchanged). `DrawLocatorVision` words the diameter (`ScreenHost.DiameterWords`).
  - Interface: an advanced locator's chip opens `LocatorPopup` over it (Escape, `BackStep.LocatorPopup`) with the two
    diameter steps, every resource as a checkbox in its colour, All and None, and the pulse button; the key pulses with
    the filter. Figures are `locatorFilter` in `visuals/modules.json` (`LocatorFilterLook`).
  - Tests: `AdvancedLocatorTests`, `PartScannerTests`. Check with `--fly-parts --open locator-popup` (the Surveyor
    carries an advanced locator) and `--fly-parts --module locator --locator-ores <ids|all|none>
    --locator-diameter <min>,<max>`.

- **Action groups (interface):** the strip above the console shows only groups the flown hull has a part in.
  - State is `ActionGroupStrip` (font-free, no memory): cells in key order (1 to 9, then 0), on, firing, cutting.
    It reads `SessionSnapshot.GroupOf` (override else design), `WorldView.ActionGroupsOn`/`LasersFiring` and `LaserBeams`.
  - Place: `ScreenHost.ActionGroupsRect`, above the module chips, or above the status-chip slot with none. Tips
    (`ConsoleArea`) and the party list keep clear of it. Never draw anything else in that row.
  - Drawing is `ActionGroupPanel` (static, so `FrameOrderTests` draws the production code). Figures, colours and
    the part-kind words are `content/visuals/action_groups.json` (`ActionGroupLook`).
  - Key names come from `ActionMap` (`ActionGroupKeys`, rebuilt on `ActionMap.Version`); a number-row key reads as its digit.
  - A click on a cell opens the popup (`ScreenHost._actionGroupsOpen`, Escape closes it first, `BackStep.ActionGroups`).
    It takes input only where the pointer is shown. Never change `PointerFrame` for it.
  - `ActionGroupPanel.DrawActionGroupsSection` lists each laser with a selector (groups, NONE, DESIGN) and calls
    `PlayerInputBridge.SetActionGroup`. It shows the server's answer, never the click. The Ship window calls it too.
  - Tip: `actionGroupReady`, fired when the hull first has a group. Tests: `ActionGroupStripTests`, `FrameOrderTests`.
  - Heat: each cell has a bar for its hottest laser and turns red ("OVERHEAT") when all its lasers are shut down;
    see "Laser heat and cold clouds". A cell says "NO POWER" while the lasers wait for the battery; see "Lasers wait
    for power". Figures are `heat*`, `overheated*`, `coldColor` and `tipWidth` in the look file.
  - Check with `--open action-groups` and `--open action-groups-popup` on the shipped ship (two lasers in group 1), at `"UiScale"` 1 and 2.
- **A new action or key:** add it to `content/input/bindings.json` and to `content/input/controls.json` (tab, label,
  scope; a fixed mouse or chord row goes there too). Loading refuses an action the catalogue lacks. Read it through
  `ActionMap` only; never cache a key name without rebuilding it on `ActionMap.Changed`. Anything that reads input
  while the Controls page may be capturing must go through `ActionMap` (`Suspended`), not raw `InputDevices`.
  Contract in `docs/controls.md`; `ControlsCatalogueTests`, `ControlRemapTests` and the capture tests in `FrameOrderTests`.
- **A new per-tick system:** add a unit test in `tests/Prospect.Tests/WorldTests.cs` and, if it crosses the
  network, a session test that runs a real server and client.
- **A new sector module** (stations): derive from `SectorModule` in `Prospect.Game/World`, name its
  type in `SectorModule.Read`, and list it under `sectorModules` in `content/galaxy/galaxy.json` with its own
  `id`. Draw only from `Stream(sector, purpose)`. Give `SectorSummary` and `SectorContent` the fields it fills.
- **Anything that lies across sector walls** (fields, clouds): anchor it in the sector its centre lies in, keep it
  within one sector of that anchor, and draw it from the anchor's streams (`Stream(galaxy, coord, purpose)`),
  so a sector finds it among its 27 without generating a neighbour. Work positions out in the anchor's frame,
  and give each thing a stream of its own (`SectorRandom.Numbered`): two sectors must get the same numbers and
  exactly one takes each thing. A rock stays wholly inside its sector. `WorldSpaceGenerationTests` holds the
  rules; `docs/world-generation.md` has the design.
- **World generation:** it must come out the same to the last bit on every machine. Plain arithmetic in a fixed
  order and `DetMath`; no `MathF.Exp`, `Pow`, `Sin` or `Vector3.Length` where a discrete choice hangs on the
  result. If what a seed generates changes, bump `ProtocolInfo.Version` and `Galaxy.GenerationVersion` (saved worlds
  name asteroids by index) and record the new hash in
  `GalaxyTests.GenerationMatchesTheRecordedGalaxyOnEveryMachine`. Retuning `galaxy.json` needs neither: that test
  runs on a frozen copy in `tests/Prospect.Tests/fixtures`.
- **What an asteroid is made of:** a main ore (`Resource`, `Grade`), up to two mix-ins (`Mix1`, `Mix2` and their
  shares) and always rock; every share is a share of the rock's mass. Figures are content (`resources[].partners`,
  `ore.maxOre`, `ore.mixIns` in `galaxy.json`); a mix-in is only ever a partner the sector's character carries, and
  its draws come from `MixDraws` alone, so they never move a rock. A scan publishes each share rounded down to the
  scanner's resolution (`ModuleScanRules.Resolved`); a named resource with share zero is a trace, never shown as a
  figure. `-1` means none, and a record built by hand must set `Mix1` and `Mix2` to it.
  The target panel and the data sheet read it through `RockComposition` (font-free): one stacked bar (main ore, mix-ins,
  rock; a trace is a thin sliver), then a row per resource with share and ore mass, then ROCK. Wording, used everywhere:
  a resolved share is "40 %", a trace is "TRACE" with no mass, and rock is "45 %" only when every share is resolved,
  "UP TO 45 %" while a trace exists (the remainder is then rock and traces). Colours and sizes are in
  `content/visuals/modules.json` (`rockColor`, `traceMarkPixels`, `composition*`). `RockCompositionTests` holds it.
  `ModuleObservationRules.Valid` holds the shape for the wire and the save. Rules in `docs/roadmap/modules.md`;
  `AsteroidCompositionTests` holds them.
- **Rock interiors:** `RockInterior` (shared, query-only) describes crust, mantle, veins and pockets of a rock from
  the seed, sector and rock index, on its own streams: never draw from the generation streams, and nothing here may
  change a rock. Figures are `content/galaxy/interiors.json` (`RockInteriorRules`, shared, in the identity); the
  surface it measures depth from is `RockInteriorSurface` (cube map per shape, `DetMath`), never `AsteroidShape`'s
  `MathF` surface, because the layer of a point is a discrete choice. `Describe` once per rock, then `Sample` or
  `Average`; neither takes memory. Shares must integrate to the rock's published composition within
  `bulkTolerance`. `RockInteriorTests` holds it, with a recorded hash on frozen fixtures
  (`tests/Prospect.Tests/fixtures/interiors.json`): change the interior on purpose, record the new hash. Check with
  `--open rock-interior --rock-interior-size small|medium|giant [--rock-interior-resource <id>]`, captures only
  (render-only fixture `RockInteriorCapture`). Rules in `docs/roadmap/drones-mining.md`, "I1".

- **A new hull design:** a part design file under `content/parts/`, named in `content/ships/fleet.json`. Figures are
  derived from the parts; do not add stat fields to the design file.
- **The starting ship:** every new owner gets one ship, the Starter, a ship of parts (`content/parts/starter.json`,
  `starter` in `fleet.json`), and no starting fleet. Rules and figures: docs/roadmap/ships-rework.md, "P10 as built"
  and "XS and skins as built".
  - It only flies: 9 XS parts in the sleek skin (cockpit with reactor, battery and gyro built in, drive unit, a
    clip-on hyperspace drive, six thrusters), no shield and no role. Never resize or retune a part for it.
  - The server's choice is `ServerConfig.FirstShip` (`FirstShipChoice`: `Starter`, the default; `Example`).
    Every server gives `Starter`; tests and scripted runs may ask for the example.
  - Its design is the catalogue's starter role (`GameContent.StarterDesign`, saved as the world's starter role byte);
    the drones are the other two roles ("The drones").
  - `StarterShipTests` prints its figures (`STARTER` lines) and holds them, and flies it through a real server.
  - Which ship a scripted run flies is `AppOptions.ScriptedShip`: role views (cargo, mining, drones, scans) fly the
    example with the role (the Freighter, the Miner, the Surveyor); `exhaust-shield*`, `--fly-parts`, `part-fly*`
    and the `part-build*` views (and `new-part-ship`) an example (the Skiff where no role is needed); every other
    view the Starter (`rock-scrape` among them). A capture below written for a role flies the example with the role.
  - A run that flies an example starts its owner with every research node bought (`ServerHost._initialResearch`);
    one that flies the Starter starts with the free nodes only, so the `part-edit*` views show locked cards. Their
    scripted samples hold parts through `PartDraft.Hold` directly and so may hold a part the player could not.
- **The drones** are ships of one part each, a craft (`"craft"` in `industrial.json`: `escapeDrone`, `workDrone`;
  ship files `content/parts/escape_drone.json`, `work_drone.json`; `drone` and `workDrone` in `fleet.json` are
  objects naming them). Rules and figures: docs/roadmap/ships-rework.md, "P11a as built".
  - A craft carries its own torque, power, battery and shield (`PartDrives`, the craft case), no tank, and is the
    whole tree (`PartRefusal.CraftPart`). Only the escape drone may have a drive. The workshop hides both.
  - No flight computer switch: `HullDesign.ComputerSwitch` is false for a craft, and `PartHull.Step` ignores the bit.
  - Roles are held to their kind by one rule, `GameContent.RoleKinds` (content, save load, catalogue download): the
    drones small crafts, the work drone with no drive, the starter no small craft.
  - Tests: `EscapeDroneTests`, `PartDroneTests`, `PartDroneModelTests`, `StarterShipTests`, `PartShipLossTests`.
- **Tests that need a fleet** (several owned hulls, every drive kind) use `FleetContent` (the Skiff as the starting
  ship and two vessels beside it, a mining vessel with a wormhole drive and a survey vessel with a rift drive; catalogue
  order drone 0, work drone 1, Skiff 2, mining 3, survey 4) or `new ContentCopy(fleet: true)`, never the shipped
  content. `FleetContent.SeeingFar` is a copy whose sensing parts reach the catalogue's limit. Small ships for one
  test are `TestShips` (`Chain`, `Example`, `Starting`).
- **A new world setting:** one entry in `content/rules/settings.json`, its number applied in `FlightRules.Under` (flight) or `Galaxy.Under` / `AsteroidFieldsModule.Under` (generation),
  a unit test in `WorldSettingsTests.cs`, a row in the README table. Read setting ids only in those shared application paths, never in generation or simulation loops.
- **README:** keep the Status and Controls sections true. Say what is not there.

## Checking the client without a person at the screen

The client opens a real window on the developer's desktop, and they are usually working on that machine.

- Only launch it with `--capture <file.png>` or `--bench <seconds>`. Both mute every input device, so the window
  cannot grab the pointer or react to their typing. Never start it any other way from an agent session.
- Such a run gives its window the Wayland app id and X11 class `agent.prospect` (`App.ScriptedAppId`) and the
  title `PROSPECT capture`; a manual run is `prospect` / `PROSPECT`. Keep them: the developer's compositor routes
  `agent.*` windows to a hidden workspace. The hints are set before the window maps; never rename it later.
- **Before the first capture on a machine, check the window is hidden.** On Hyprland the rule lives in the
  developer's own config (`~/.config/hypr/windows.lua`: class `^agent\\..*` to `special:agents silent`); check it
  is there, and smoke-test with `foot --app-id agent.test sleep 5` and `hyprctl clients -j`. A window on a hidden
  special workspace still renders, and a capture still saves its image (scripted runs present without vsync).
  Do not create a headless output: a monitor manager such as hyprmoncfg adopts it and moves the developer's
  workspaces. Without such a rule (GNOME, macOS, Windows), tell the developer windows will appear first.
- Which ship a run flies: the Starter, unless its view needs a role ("The starting ship"). The Starter has no rack,
  laser or shield. A capture that needs a shield (`--break-shield`, `--hurt-fleet`) takes `--fly-parts`, which gives
  the Skiff.
- `--break-shield <seconds>` (0 to 600) makes the server break the own shield that many seconds into the run, as a
  hit that empties it would (`ServerConfig.ScriptedShieldBreakSeconds`): only with `--capture` or `--bench`, in an
  unsaved private local game (refused with `--worlds`, `--join`, `--host`). The shield restarts after the 8 s delay and
  takes about 12 s with the battery draining: `--start local --break-shield 1 --capture f.png --capture-after 11
  --capture-count 4 --capture-every 7` shows the energy readout while the restart drains the battery (about 11 s),
  runs it dry (18 s) and recharges the shield (25 s and later); a `"UiScale": 2` settings copy checks the console at
  scale 2.
- `--hurt-fleet <seconds>` (0 to 600; `--hurt-kind damaged|broken|tank`, default damaged) hurts the player's other hulls once, for
  the target panel (`--target`, its bars are `TargetGauges`, drawn with the console's `ConsoleBars`; figures in
  `content/visuals/target.json`): damaged is a half shield and 60 % hull, broken is a shield restarting and 20 % hull;
  tank instead takes the flown hull's last fuel tank (design order) as a destroying hit would, for the fuel callout.
  Same limits as `--break-shield`. Check at `"UiScale": 2` too.
- `--fill-bins <seconds>` (0 to 600; `--bins-kind full|other`, default full) fills the flown hull's ore bins that many
  seconds in, so a capture can show ore around a ship that cannot take it home (`ServerConfig.ScriptedFillBinsSeconds`):
  full fills every bin with the ore of the chunk nearest the hull; other gives each bin half a bin of an ore of its own,
  which leaves room in kilograms that the chunks' ore cannot have. Only with `--capture` or `--bench`, in an unsaved
  private local game. With `--open ore --hover-chunk --notices-sample on` it shows the blocked marks, the tooltip's
  reason, the DRONES chip's warning and the notice; check at `"UiScale": 2` too.
- `make run ARGS="--start local --open <view> --capture /path/shot.png --capture-after 2.5"` saves a screenshot
  and exits. Views: `command`, `edit` (asks to edit the own ship; the workshop opens on the grant; the `part-edit*` and `part-build*` views are in "Part workshop" and "Built by the player (P3)"), `drone` (steps out of the hull into the escape drone), `map`, `map-hover` (the map with the pointer on your own sector, a preview card), `map-card` (your own sector's card pinned), `map-card-near` (a sector 144 km away: a blind jump with risk) and `map-card-far` (460 km: out of drive range), `command-menu` (the command view's right-click menu on a blind jump 60 km ahead for the ship being flown: Plot jump), `command-menu-fleet` (the same for the other ships: Jump here), `command-menu-close` (3 km, too close) and `command-menu-far` (450 km, too far), `new-ship` (leaves the pod in the drone and opens the New ship dialog empty; `--tips-sample on` shows the drone-edit tip beside it), `new-ship-refused` (the same with a refusal shown, put there by the hook rather than sent by a server) `new-ship-editor` (builds a ship through the real dialog and server: the workshop opens on its lone cockpit, drone still flown; capture after 4 s) and `new-ship-closed` (the same, then cancels that edit: you fly the new ship; capture after 6 s), `map-tilt` (the same, tilted), `map-reach` and `map-reach-tilt` (zoomed in on the own position to show the shape of sensor reach), `scan` (pinned card and a scan started: capture after 2.5 s for progress, after 7 s for the charted result; add `--map-cell 190` to see field and cloud outlines, `scan-command` (the command view 9 km back with a scan started: the pulse from outside, capture after 6.2 s), `scan-pilot` (the flight view with a scan started: capture after 2.5 s for the bar, 6.5 s for result and cooldown, 12 s for the cooldown alone; `--tips-sample on` shows the scan tip), `--map-tilt`, `--map-hover` to rest the pointer on the own ship), `command-fog` (the command view pulled back to show sensor rings and fog, all owned ships selected), `command-fog-one` (only the flown ship selected), `command-fog-pair` and `command-fog-far` (it and another ship that jumps 6 km or 14 km away along -x, selected; capture after 28 s), `galaxy`, `info`, `jump`, `jump-wormhole`, `jump-rift`, `world-settings`, `menu`,
  `players`, `social`, `friends`, `chat`, `hud` (the world with the party list and recent chat only). The social views and
  `hud` leave the performance overlay off. Screens
  without a session: `--start menu|join|settings|newgame|credits|account|load`; `--set id=value` shows on `newgame`, and so
  does `--host public --host-name ... --password ...` (with `--start newgame` it fills the hosting section
  instead of starting a game; the password shows masked). `--open menu` opens the in-game menu, which says
  whether a hosted public game is listed.
- Tips in a capture: a scripted run hides them. `--tips-sample on` lets them fire as in play (`--open map`,
  `--open command`, `--open edit`, `scan`, show their tips); `stack` also fires the command view's three at once
  (use with `--open command`); `reset` with `--start settings` opens the Reset tips question, scrolled into view. Point
  `XDG_CONFIG_HOME` at a scratch copy: hiding a tip saves settings.
- Accounts without the network or a browser: `--account-sample <state>` (`signed-out`, `waiting`, `signed-in`,
  `friends` with full lists of hostile names, `failed`, `off`), with `--start account` for the Friends screen or
  `--open friends` in a game. Only with `--capture` or `--bench`; a scripted run never opens a browser.
- The server browser without the network: `--start join --browser-sample <state>`, with `ready` (a fixed list:
  a name with `##`, `###` and `%`, a 48-character name, one in Japanese with a symbol the fonts lack, a password, a full game
  and one entry the browser drops), `loading`, `failed`, `empty`, `off` or `password` (the list with the
  password prompt open). The list goes through `ServerBrowser.Parse`; its addresses are documentation ranges.
- The password prompt after a join: run a dedicated server with a password
  (`PROSPECT_PASSWORD=... make server ARGS="--port 27441 --listing off"`), then
  `--join 127.0.0.1:27441 --capture ...` ("password required"), the same with a wrong `PROSPECT_PASSWORD`
  ("wrong password"), and four or more wrong ones within a few seconds for the countdown.
- A short window: point `XDG_CONFIG_HOME` at a copy of the settings with `"UiScale": 2`; every layout must still
  hold.
- A sequence: add `--capture-count <n> --capture-every <sec>` for numbered stills (`shot-00.png`, ...); each one
  prints the own hull's jump stage and progress. Preparation takes at least 12 s, the default transit about 10.2 s,
  then 1.5 s of arrival. `--open jump --capture-after 6 --capture-count 70 --capture-every 0.3` covers the default jump.
- Another player's jump: run a dedicated server with `--listing off`, join it with a capturing client, then join a
  second client with `--open jump-fleet` (and a late `--capture` to keep it connected): its two escorts (copies of
  the ship, `ServerConfig.ScriptedEscorts`, given to scripted runs that need other owned hulls) jump 6 km along -x. An
  observer needs sensor coverage at each endpoint to see departure and arrival; the default 5 km sensor at the
  starting ship cannot see the arrival. The second player starts 160 m along -x
  of the first; `--look` points the watcher at them.
- Social data for a capture: run a dedicated server with `--listing off`, join it with the capturing client,
  and run headless clients against it (`--social-run 40 --join ... --player <name>` with `--invite <name>`
  (repeatable), `--accept-invites`, `--say`, `--party-say`). `--accept-invites` on the capturing client makes it
  accept, so the party list fills. Point `XDG_CONFIG_HOME` at a scratch copy of the settings: a capture saves
  them on exit.
- Own scripted jumps aim at the centre of the current sector plus (6,0,-4), about 288 km from its centre,
  within the production 5–400 km range even with `--sector`. `--jump-to x,y,z` selects an absolute sector centre;
  use `--sector` to start within range. An invalid explicit destination is logged and not ordered, never silently replaced.
  `--open jump-fleet-ahead` targets points 6 km and 10 km ahead of and above the camera; `jump-fleet` targets 6 km along -x.
  These replace the old sub-minimum-distance capture jumps. Their openings are farther from the watcher.
- Scan across the map and a cancel: `--open scan --close-map-at 0.8 --capture-after 0.5 --capture-count 4 --capture-every 1.2` shows the strip
  after leaving the map mid-scan; add `--cancel-scan-at 2.5` for the "SCAN CANCELLED" readout and its cooldown line.
- `--open rock-scrape` (scripted runs only, unsaved private local game): two seconds in the server puts the hull above
  the spawn sector's rock nearest `--rock-scrape-radius <m>` (default 10; the home sector has rocks of 20 m, 199 m and
  1,897 m: use 10, 100, 1000), nose to it, `--rock-scrape-standoff <m>` off its surface (default 25); the client then
  asks for a 17-ray groove under the hull through the real debug scrape, `--rock-scrape-passes <n>` times (default 3).
  `--rock-scrape-distance <m>` looks at the groove from the command camera (grid off) at that distance: 20 for a close
  look, 300 for the patch from afar, 2500 for the plain facets beyond the level of detail. `--rock-scrape-rest <s>`
  sets the hull down across the groove at that time and presses it there for three seconds (capture four seconds
  later). Each capture prints the edits known, the patches drawn and built, and the hull's speed. Capture after 8 s.
- `--thrust <keys>` (`forward`, `back`, `left`, `right`, `up`, `down`, `boost`, comma separated; `turn` steers the
  nose up and left all the while, as a mouse would, so `--thrust turn --thrust-until 4` and a capture at 8 s show a hull
  at rest after turning, which must fire nothing) holds those flight
  keys in the pilot view from `--thrust-at <s>` to `--thrust-until <s>` after the splash, with the hull holding its
  heading; each capture then prints the own hull's thrust and the plumes drawn. `--zoom <0.5..8>` sets the pilot
  camera's distance as the scroll wheel does. Both only with `--capture` or `--bench`. The chase camera sits
  opposite the look: `--look 75` shows the hull's left side and its back-facing plumes from the side, `--look 100
  --thrust right` the left-facing puffs. Ignition sparks last 0.3 s: capture about 0.1 s after `--thrust-at`.  The
  Starter's drive unit faces back and its six XS thrusters push every way; a plume kind the Starter lacks needs a
  `--fly-parts` example or a copy of the build with its ship file changed.
- `--open exhaust-shield` holds the Skiff and an escort (a copy of it) one behind the other, 0.8 m apart, and holds forward
  thrust; `exhaust-shield-cold` places the escort 1 m to the left and holds right thrust. Scripted runs only, unsaved private local server.
  These fixtures pin poses/velocities each tick, but normal flight computes thrust and spends fuel; they inject no hits.
  Engine: `--look 110 --look-height 1 --zoom 1.2`; cold/hot: `--look 170 --look-height 1.5 --zoom 1.3`.
  Capture at 4 s, three frames 0.6 s apart. Oblique engine: `--look 145 --look-height 1 --zoom 1.3`.
  Compare with a second copy whose plume entries all have `shieldStrength: 0`. Own-shield control:
  `--thrust forward --look 150`, without the fixture. Crop original pixels; report actual capture times.
- `--ram <speed>` (0–100 m/s) sets the own hull against the largest rock of the spawn sector at simulation
  second 3, aligned with the rock's tangent, then applies the contact velocity at second 6 and lets ordinary
  collision resolve it. The lead-in lets streaming and camera tracking settle before the hit. Only with `--capture`
  or `--bench`, in an unsaved private local game. Use `--open drone` for the drone, `--sector 3,0,1` for a giant,
  `--look 90`, and `--capture-after 6.1 --capture-count 6 --capture-every 0.1`. Capture logs include hit strength
  and age; PNG writing can make actual intervals longer. The fixture changes pose/velocity, never injects hits.
  For a side-on view use `--look 90 --look-height 0 --zoom 1`: scripted height is in metres relative to the hull
  centre and disables chase orientation lag. For exact effect samples run separate captures with
  `--capture-after 0 --capture-hit-age 0.05|0.2|0.5|1` (one numeric value each run); each waits for a real hit,
  and logs its actual age. Main comparisons add these diagnostic hooks only to a scratch archive of main.
- `--align-at <s>` (scripted runs only) clicks the align button for 0.15 s that many seconds after the splash, through
  `PilotAlign`, the latch the left mouse button (`AlignToView`) uses: the hull turns onto the view without thrust, so
  `--look 60 --align-at 3 --capture-after 2.5 --capture-count 3 --capture-every 1.5` shows the world swinging after 3 s.
  `AlignLock` (`V`, `WorldView.AlignLockOn`, per session, not saved) is the same latch held on: it adds to the held
  button, so free look, a shown pointer and a jump block it through the same `alignBlocked`, and turning it off clears
  the latch. Its tag is drawn over the reticle in `DrawFlightReadouts`, named from `WorldView.AlignLockKeyName`
  (rebuilt on `ActionMap.Changed`); `--align-lock` turns it on in a scripted run.
  The stop angle is `content/visuals/pilot.json`; `PilotAlignTests` and `FrameOrderTests` hold the rules (pilot view,
  pointer captured, no Shift, no free look, no jump, thrust ends it).
- `--look <degrees>` holds the pilot camera that far to the right of the hull's nose, as free look would (`0`
  looks along the nose, `150` nearly back). Use it to check that an effect follows the hull, not the view.
- `--target` targets the nearest other hull once in space (in a local game one of the two escorts it brings, 45 m
  to the side and 40 m back). `--open menu` opens the in-game Esc menu. `--look-to <degrees>` with `--look` turns the
  camera evenly from one angle to the other over the captures: `--target --look 40 --look-to 130
  --capture-count 16 --capture-every 0.12` brings the target into view from the right edge, and `--look -90
  --look-to -30` sweeps it past straight behind.
- Deleting worlds in a capture: `--start load --worlds <scratch copy> --capture ...` with `--open delete-world`
  (confirmation for the first world listed), `--open delete-incompatible` (confirmation for every OTHER VERSION
  world) or `--open deleted-incompatible` (confirms it, shows the list after). They need `--capture` and
  `--worlds`, and really delete: always use a scratch copy. Make an incompatible world by playing one into the
  scratch folder, then `sqlite3 <folder>/world.db "update world set generator_version=generator_version+1"`
  (or `pragma user_version=999`); a damaged one is a folder whose `world.db` holds garbage.
- Saved worlds in a capture: a capture or a benchmark saves nothing and lists no world unless given
  `--worlds <scratch folder>`; never point it at the player's own. With one, `--start local` creates a world there
  (named by `--host-name`), `--start continue` opens the one played last and `--start load` shows the list. A
  capture's quit closes and saves the world first, as the player's would.
- Captures time themselves by the wall clock and present without vsync, so they also run while the display is
  asleep.
- "PREDICT OFF BY" in the performance overlay is a held peak, not the newest correction.
  - `ClientWorld.PredictionError` takes each snapshot's correction of the flown hull, and otherwise falls 2 % a
    snapshot: to 0.30 of itself each second. Red is over 0.05 m.
  - A fixture that sets the hull down elsewhere shows as its whole move, for about ten seconds. The rock placement
    of `rock-scrape`, `laser`, `laser-command`, `ore` and `drone-scan` (2 s in) moves it 4.8 km in the home sector:
    1.5 m is still shown seven seconds after the splash, for the Starter and the Miner alike.
  - That is not a fault. Judge prediction from a capture 14 s or more in, or from a series: the mining views' `laser`
    line prints `tick` and `predict off by` with each capture. A tail falls by the same share each second; a fault
    does not.
  - Prediction itself is held by session tests, tick by tick (`PartShipRig.AssertNeverCorrected`), never by the overlay.
- The yellow line across a rock in `laser-command` is the command plane's cut through the surface (`mesh.frag`,
  `frame.gridPlane`), as in any command view. `--laser-camera` and the `rock-scrape` view leave it out.
- `--host unlisted|public` hosts the local game for others and opens UDP 27420 on the developer's machine; add
  `--host-port <n>` to stay clear of a server running there, and `--listing off` unless the capture is about
  the list. `--bench` is always a private game.
- Joining (`--join`) and hosting unlisted or public (`--host`) need a real Discord sign-in, which a capture
  cannot make: such a capture stops on Join Server or New Game with the sign-in shown. `--account-sample
  signed-in` never counts as one. Private local games are unaffected.
- Cloud kinds, default seed (80 km sectors): `-64,1,-60` anchors a lightning cloud (`--gas-view outside|inside`, add
  `--gas-flash 0 --gas-flash-to 1.3 --capture-count 27 --capture-every 0.6` to step through a burst); `-57,-1,-74` a cold
  cloud with an ice-shard field (`--gas-view inside|outside|ice`); `--set gasLightningChance=1 --sector 133,0,-77`
  makes the huge cloud there lightning (`inside`, `outside --gas-distance 0.6` for its surface, `1.1` just outside).
  Cold/normal overlaps: `--sector -105,0,25 --gas-view pair` at 80 km, or `--set sectorSize=20 --sector -21,2,35 --gas-view pair` (deep overlap) or
  `-7,2,4` (fringes touching); `--gas-view inside` at the first 20 km pair is inside the cold cloud with shards.
- `--sector x,y,z` starts the local game in that sector instead of the home sector; it works with `--capture`
  and `--bench`. With the default seed: `-40,0,-29` is dense (about 6,800 rocks of five fields), `8,0,-8`
  is very rich with five resources, a large field lies across the wall between `2,0,1` and `3,0,1`, and `3,0,1`
  has a giant 8 km across. Gas: `127,-1,-127` (ordinary cloud around arrival, rocks in it), `133,0,-77` (huge
  cloud around arrival), `-66,1,37` (huge, with rocks).
- The window size is whatever the tiling compositor gives it; check with `magick identify` before cropping.
- Debug builds run with validation layers when `.tools/` exists. Any validation message is a bug.
- What cannot be checked this way and needs the developer: how flight feels, mouse and keyboard interaction,
  gamepad, interactive resize, Windows.

## BRUTAL pitfalls already hit

- `Brutal.ImGuiApi.Backends.GlfwBackend` allocates every frame. The client uses its own `UiPlatform`.
- `ImString` interpolation (`ImGui.Text($"...")`) allocates. Use `Kit.F`.
- `ShaderStages` destroys its modules when disposed: create a fresh module per pipeline.
- Idle thread-pool workers exit after 20 s, and the runtime takes 64 bytes of managed memory as one leaves (a bare
  console app shows it). A measurement of "no allocation on any thread" that spans that moment failed at random
  (`make bench-scans`). `Directory.Build.props` sets `System.Threading.ThreadPool.ThreadsToKeepAlive` to -1 so
  workers never exit; keep it, and `ThreadPoolConfigurationTests` reads it back.
- A lock is a plain `object` and `lock (it)`, never `System.Threading.Lock`: the first time a thread has to wait
  for a `Lock`, the runtime allocates the lock's wait event on that thread (56 bytes, and 224 more the first time
  in the process). It needs the holder to be descheduled while holding it, so it showed only on a busy machine, as
  "280 bytes in 1 frame" on the render thread or 312 bytes on the simulation thread in `make bench`. A plain
  object's monitor waits on native state. `LockContentionTests` holds a lock on another thread and measures the
  wait, and fails on any `Lock` field in the game's assemblies.
- `JobScheduler` only accepts work while idle. `JobSystem` in `Prospect.Engine` adds dependencies and
  per-runner dispatch on top; schedule through that.
- The framework source is the documentation. Clone `https://github.com/ahwootech/BRUTAL` and grep it rather than
  guessing a signature.
- Licence: the BRUTAL logo shows before gameplay, its copyright is on the credits screen and `NOTICE.txt` ships
  beside the binaries. Do not remove any of the three.

## Gas clouds

- See `docs/gas-clouds.md` for the bounded visual pass and muted capture scenarios. Gas has no wire field. Some clouds hold asteroids, so a change to where clouds are changes asteroid lists: bump as for any generation change.
- A cloud is anchored in the sector its centre lies in and may reach the sectors around it. `SectorContent.GasCloud` is the anchored one; `GasCloudModule.Intersecting` lists every cloud that reaches a sector or a sphere.
- Generation keeps all pairs apart (`GasCloudModule.SeparationMargin`) except cold/normal pairs, which may overlap. The renderer pairs them (`GasCloudField.Pair`) and integrates both along each ray in every pass, composition and shield refraction included; see "Drawing the kinds" in `docs/gas-clouds.md`.
- Every gas consumer calls `gasSegment`, which makes exactly one `gasMarch` call: a second call site, or a second copy of the march, multiplies the driver's compile time of `tonemap.frag` (it hung startup for minutes once). The fixtures are compiled into the tone mapper only with `--gas-fixture` (`GasFixtures` specialization constant). Check `glslc -O` time of `tonemap.frag` after touching `gas.glsl`.
- `gasHash` is `precise` with its dot product written out: it multiplies rounding by about two thousand, and a cloud's rotation and lean (`gasShape`) come from it. Fused or reordered, the driver gave one seed two hashes on alternate frames and the whole cloud jumped between two looks. Keep any hash a cloud's look hangs on evaluated as written; no `dot()` in it.
- A cold cloud cools boost heat and laser heat for a hull inside its smooth envelope: see "Laser heat and cold clouds". The simulation reads `HullInfo.Cold`, never a render-side cloud.
- Lightning follows `GasSensors.LightningCycle` on the snapshot clock; bolts are `LightningBolts` (CPU, no allocation), seeded by cloud, cycle and cell, never by wall time. `GasKindVisualTests` holds the timing, determinism and allocation rules.
- Gas uses its RGB-only pass without portals or shields; frames with either defer bounded gas segments to HDR composition. Preserve the gas-free shield copies, frame.glsl layout, and per-sample own-passage checks. The fixed 1 MiB noise lattice is renderer-owned, immutable, and independent of resize.
- The primary cloud (any kind: normal, lightning, cold, or a cold/normal pair) is marched at half resolution (`gas_half.frag`, `gas_half.glsl`, `SceneRenderer.MarchHalf`) and read back per pixel by `gas.frag` and by composition's plain interval only; anything else marches itself. The fixtures never take it. Ice glints, dots a pixel across, are never blurred into the half target: each texel keeps its strongest glint (screen place, depth, brightness weighted by the chance a full-resolution ray would have caught it) in a second target (depth in kilometres: half floats end at 65,504), and a pixel draws the glints of the three by three texels around it with the full march's own dot (`gasGlintSeen`). A kept glint's brightness carries the transmission of every stretch in front of it, a pair's earlier stretches included (`gasGlintFront`). Shield refraction marches without glints (`gasGlintsOn`): composition draws them unbent. `--gas-compare` captures High and Medium in turn in one process with the gas clock held. Rules in "Half-resolution march" in `docs/gas-clouds.md`; check visual parity with in-process captures, as frames of separate runs differ.
- Gas quality (`ClientSettings.GasQuality`, Low/Medium/High/Ultra): per-preset figures are `quality` in `content/visuals/gas.json`, sent to the shaders in `frame.gasQuality` (resolution of the march, step scale, noise fade), so it changes live with no rebuild or allocation. Medium's figures are the pre-setting behaviour and are fixed. Fixtures always get `GasQualityFigures.Exact`. Rules in "Graphics quality" in `docs/gas-clouds.md`; check with `--gas-quality` and `make bench-gas ARGS="--gas-quality high --bench-no-fps-target"`.
- Far gas: three levels of detail by distance in cloud radii, figures in `content/visuals/gas.json` (`GasTiers`). Which clouds exist comes from `IGasCloudSource` only (today `GeneratedGasClouds`: `GasCloudQuery.Collect` over `GasCloudModule.TryGetCloud`, by anchor sector); never read clouds from sector slots. Composition takes one cloud, the primary (`GasQueue`); every other draw is in the scene or, at the far level, in the sky. A new level or draw order needs a case in `GasLevelsTests` and a `--gas-distance` sweep capture. Large clouds (x half-extent over 7 km) gain strands, bent steps and clearing near the camera (`closeUp` in the same file, `gasStrands` in `gas.glsl`); a cloud below 7 km must keep taking the unbent expressions exactly, so check fixtures 1–13 after touching the march.

## Known limits to design around

- Wreck creation has a 255-total-hull ceiling plus saved-world growth bounds. Old wrecks are evicted for room;
  when owned hulls fill the budget, excess detached fragments are discarded. Each fragment keeps the original
  design's part storage. Sector caps evict even near players; lifetime alone pauses within connected-player sensor range.

- A design holds at most `PartAdmission.MaxParts` parts (the catalogue's limit for player designs is lower);
  see docs/blocks-at-scale.md.
- A server's design catalogue only grows: an edited ship takes a design number (255 at most) and catalogue
  bytes for as long as the server runs, and a full catalogue refuses every new design.
- Snapshots are full state, not delta-compressed. Personal sensor filtering is the first interest management; see docs/hosting.md for disclosure and scale limits.
- Server charts persist per owner. The existing map discovery UI remains session-local until it consumes SessionSnapshot.Exploration.
- Asteroids do not collide with each other.
- A shield shell is the smooth closing of the parts' solids (`PartShieldSurface`), indexed, at most
  `GeometryAdmission.MaxVertices` vertices and `MaxIndices` indices. Admission answers whether it fits at some
  spacing (see "Shields (P5)"); a design whose shell does not fit is refused. Shells are built on client workers and
  damaged ones fall back to the hull's earlier or intact shell; nothing builds a shell in a frame or a tick.
- A shell is copied to the renderer once, not once a frame. The renderer keeps one vertex and one index buffer of
  `ShieldVisuals.Pages` pages (128: a shell a page, for every shell a frame may draw and each frame in flight) and
  `ShieldPages` keeps the book (`SceneRenderer.BeginShields`, handed to `ShieldVisuals.Begin`): a shell is named by a
  number no other shell ever had (`Shell.Version`, set by `Store` alone), hulls with the same shell draw from the same
  page, and a page is written again only when no frame slot reads it. Never copy a shell into a frame's own memory
  again (0.06 ms a frame for the Skiff's), never write shell vertices anywhere but `Store`, and never hand out a page
  a frame in flight reads. A shell no page is free for is left out of that frame whole. `ShieldPagesTests` and the
  page tests in `ShieldVisualsTests` hold it.
- A hull with no shield capacity whose collapse is over has no shell at all (`HullShield.Bare`, decided at the top of
  `ShieldVisuals.Update`): none is looked up, kept in a slot or built on the worker. That is every wreck, each piece
  of a ship of parts that came apart among them. Anything new that reads a hull's shell asks `Bare` first: its
  `Shell` slot says nothing then.
- A shield's ripple shows the newest hit a snapshot reports; hits between two snapshots of a remote hull (three
  ticks) show as the last of them, and impacts in one tick are one event. A client keeps four ripples per hull.
  `ShieldImpact` maps max(contact energy, absorbed shield charge) through a square root; full strength is
  `shieldImpactEnergyFraction` times capacity (`rules/ships.json`). No wire or save field changed.
  New hits query loaded rocks and nearby hull blocks once (`WorldView.ContactPatch`, `ShieldPatch`; a struck ship
  of parts is asked by its oriented solids, lost parts left out: `ShieldPatch.Hull`, the one rule for both kinds); a tangent
  disk lights the touching side and starts the ring. Both flash and ring stay in the plane band; the ring
  spreads tangentially from the disk edge, never through the hull to its back. Missing geometry falls back to the point. This is a local
  tangent approximation, not the full curved contact manifold. Four packed normals/extents extend only the GPU
  instance (`ShieldInstance`, shader attributes 12–15); frame.glsl is unchanged.
- Shield exhaust is light in that same shell pass, at most eight foreign plume splash patches per shield;
  no extra scene copy or pass. `ShieldExhaustTests` holds selection, attenuation, data validation and allocation rules.
- Shields copy the scene's colour and depth once a frame whenever one is drawn, to bend what is behind them, and
  are drawn last in the scene. Overlapping shields each bend that one copy; dust, the command grid and jump marks
  have no depth, so one in front of a shield is bent as if it were behind it. In the pilot's own hyperspace
  tunnel a second copy is taken just before their own shield; where another jump's lens bends that pixel, the own
  shield's light is lifted off and put back at the unbent pixel.
- Hull against hull contact tests every hull against every other each tick, bounding spheres first. It needs a
  spatial index before there are thousands of hulls.
- A sector holds at most 20,480 asteroids (`maxPerSector`; the wire format allows 65,535). An asteroid is named by
  its index in its sector's generated list, so that list can never change for a given seed and build.
- A field runs through a sector wall, a rock does not: its surface stays inside its sector, so giants thin out
  toward walls. Spacing is kept within a sector only, and a sector over its cap drops its smallest rocks while
  its neighbour keeps them.
- A sector's summary estimates its asteroids without placing one. It knows nothing of crowding; the map says
  "ABOUT". Only cold/normal cloud pairs may overlap.
- The client draws at most 32,768 instances a frame and shows at most 512 pushed asteroids out of place.
  Its prediction history retains the server's 16,384 rocks across 256 sectors. `RockField` reserves motion arrays,
  dictionaries and sector-list headers before ticking; `MovedRocks` links global delta entries in insertion order.
  First contact on a resident sector never allocates. Unsaved servers use the default save bounds too.
- A pushed asteroid still belongs to the sector it was generated in. One that drifts across the sector's edge is
  not hit by a hull that is wholly in the next sector.
- Collision prunes a per-design tree of the parts' oriented solids with live branch counts and content budgets.
  Asteroids use
  centre, nearest-point and corner samples against the finest shared mesh facets (`AsteroidMesh`, six subdivisions), with facet normals;
  narrow ridges between samples can be missed. Large-hull tick
  performance is not yet established.
- The client predicts contact only with hulls near its own, and flies only its own fleet's hulls forward exactly;
  another player's hull is assumed to keep its velocity until the next snapshot.
- Snapshot T is state after interval T. Pilot records name their target interval and control epoch.
  Every eligible hull steps once per interval in authoritative slot order; missing controls use dampeners.
  Replay advances intervals, including missing ones. Sparse snapshot health restores isolated prediction block
  states; speculative losses must never mutate published blocks or revision acknowledgements.
  See docs/hosting.md for the wire and scheduling limits.
- A hull knocked back by a hit is not checked against a third hull until the next tick, so the two can overlap
  for one tick. Three small hulls in line at speed can even go through each other in it: contacts are settled in slot
  order, not in the order they happen (drones at x = -2.5, 0 and 3.75 m going 100, 0 and -300 m/s). Two hulls never do.
- Hulls that strike one asteroid in the same tick each push it from the velocity it had at the tick's start
  (`RockImpulses`, applied after the round by `RockField.Set`), so only the last push counts.
- A player's hulls are removed when they disconnect.
- Networking is IPv4 only (BRUTAL's RakNet binding), there is no NAT traversal, and game traffic is not
  encrypted: a password protects itself, nothing else.
- A server holds one address to 8 pending connections and to 20 new ones plus 1 a second. Many addresses, or
  forged ones, can still fill the 32 pending slots and RakNet's own connection table, which the game cannot
  see into. Network input over the tick's budget is read a tick late, not dropped.

## Who does the work

Delegate by default. The main model plans, writes the brief, reviews what comes back and integrates it; it does
not do work a cheaper model can do. Pick the lowest tier that fits the task, never a stronger one "to be safe".
Be conservative: Sonnet is very capable and is the default; reach for Opus or Fable only when the table says so.
This adds to the roles in the global instructions (scouting, second opinions); it does not replace them.

| Tier | Model | Effort | Use for |
| --- | --- | --- | --- |
| Scout | Pi DeepSeek Flash, else `claude-haiku-5-5` | low | Finding code, reading BRUTAL source for a signature, gathering context. Read-only. |
| Default | `claude-sonnet-5-5` | medium; high when the task has safety rules (deleting files, saved worlds) | Most work: content JSON and tuning numbers, interface text and layouts, a new screen, HUD element or menu, a gameplay feature that follows an existing pattern (a new order, a map feature, a new block type with its stats), key bindings, README and docs, tests, contained fixes. |
| Hard | `claude-opus-5-5` | high | Only what Sonnet cannot do well: shader effects judged by subtle visual quality, large multi-file refactors that do not change threading or the wire format, or a task Sonnet failed twice. |
| Tough and core | `claude-fable-5-2` | high (xhigh when hard to reverse) | Networking: protocol, prediction, reconciliation, snapshots, interest management. Engine core: threading, the job graph, lock-free hand-off, unmanaged memory. Renderer core: Vulkan resources, frame flow, synchronisation. Simulation determinism. Architecture decisions and anything where a mistake is a desync, a crash or corrupted memory. |

Codex `gpt-6-astra` may take work from any tier that is not graphics or interface, and should when Claude is
short on limits:

- **Yes:** simulation, networking, the server, the listing server, generation, content, tools, CI, tests.
- **Never:** shaders, rendering, screens, HUD, anything judged by looking at it.
- **Effort:** `reasoningEffort` medium for the easy and medium tiers, high for tough and core.
- **Its second opinion comes from Claude** (Opus at high), not from Codex: the reviewer is never the same model
  family as the author.

How to apply it:

- Decide the tier from what can go wrong, not from how long the task is. A long list of JSON edits is easy; a
  three-line change to reconciliation is not.
- If a task is mixed, split it: the tough part to the tough tier, the rest down a tier.
- Escalate one tier when a model fails the same task twice or its result does not pass `make check`. Do not
  start at the top.
- Tasks that run at the same time each get their own worktree, started from a commit.
- Every brief states the goal, the files to read, what is already ruled out, and the checks that must pass
  (`make check`; `make bench` for per-frame or per-tick code). The subagent reports what it verified and what it
  did not.
- The main model verifies before accepting: read the diff, run the checks itself, and for anything visual take a
  screenshot with `--capture`.
- The only work the main model does inline is an edit of a few lines in a file it already has open, where
  writing the brief would cost more than the change.

## Style

- Comments explain why, in full sentences. No commented-out code, no TODO markers.
- Public types and members get a `<summary>`.
- Report results plainly: what passed, what failed, what was not verified.
- Commit and push only when asked.


## Mining laser visuals (R3)

- The laser and the tractor beam are turrets baked into their part's model at rest (look only; reach and
  `LaserSpec.WithinGimbal` are the part's). `PropulsionModels.BuildShipTurret` (`PropulsionModels.Instruments.cs`)
  builds the shared base and yoke (`BuildTurretBase`, `BuildTurretYoke`, figures `TurretFrame`: `LaserLook.Turret`,
  `TractorLook.Turret`), then the head and its light (`BuildLaserHead` and `BuildLaserLens`, or `BuildTractorHead` and
  `BuildTractorBars`). Figures are the `laser` and `tractor` entries of `visuals/propulsion.json` (`LaserLook`,
  `TractorLook`, validated). Nothing poses the head in flight: that is listed as not built in the rework page.
- Beams: `WorldView.DrawLaserBeams` writes one `LaserInstance` a beam (`LaserBeamLook.Instance`) from the emitter
  `LaserAim.World` gives on the drawn hull pose to `drawn position + End`; `laser.vert`/`laser.frag` make everything
  (ribbon, pulses, the cut's glow, sparks) from time and a seed, so nothing is pooled or allocated. A free beam fades
  toward its end, a cutting one has glow and sparks.
- Check with `--laser-camera <metres>,<yaw>,<pitch>` (scripted runs only: the command camera held on the flown hull's
  first laser, angles in the hull's frame, yaw 180 from straight ahead, the command plane's mark left out; with
  `--open laser` it waits for the beam): `--fly-parts --open laser --laser-camera 2.2,125,-18 --capture-after 7`.
  Tests: `LaserVisualTests`.
- The cut itself (client look only, no wire or save field): `WorldView.CutMarks.cs` reads the session's `RockEditLog`
  as it grows and gives each new scrape a hot mark in the same 64-mark pool the exhaust uses (`RockExhaust.HeatCut`),
  centred on the scrape's own point and `edit.Radius * cut.markRadius` wide, so the rock round the rim of the hole
  glows. `LaserCutLook` (`laser.cut` in `propulsion.json`) holds the cooling (white-hot, then orange, then a dull red,
  dark by `hotSeconds`), the fractures (`crackSeconds`, held then faded, their reach, width and darkness) and the dust
  a broken chunk throws. `mesh.frag` draws the glow with a hot core and carves the fractures as wobbling, broken
  radial lines from a seed the client works out from the cut's place in the rock's frame (`WorldView.Seed`), so every
  player sees the same cracks. Marks a frame takes in are capped (`CutMarksPerFrame`); a jump larger than
  `CutMarksBehind` is a join or a load, whose cuts are old and none of them glows. A chunk the newest set of
  `OreChunkVisuals` brought in (`NewCount`, `NewAt`, `ConsumeNew`; empty on a session's first set) throws a burst from
  the same fixed dust pool (`RockExhaust.Burst`): `burstParticles` motes and `debrisParticles` larger, slower ones,
  tinted by the rock and its ore. Never add a second particle pool or mark buffer for any of it, and never read
  anything but the edits and the rock's pose for a mark. Captures: `--open rock-scrape` (the debug groove takes the
  same marks: white-hot at 3 s, orange at 5 s, dull red at 7 s, fractures left by 9 s) and `--open laser` with
  `--capture-count`/`--capture-every` for a real cut. Tests: `RockExhaustTests`.
- Ore chunks: `OreChunkVisuals` keeps two sets and matches chunks by id once per set (and carries them tumbling at the replicated
  spin); `WorldView.OreChunks.cs` draws the worker-built `OreChunkModels` lump scaled to `OreChunks.Half`. A lump is a convex
  polyhedron cut from a box by random planes (sharp break faces, each split into a fan round a pushed middle), `variants` of them
  by id; richer chunks add ore crystals on the biggest faces, so the mesh is chosen by id and grade band
  (`PartModels.TryGetOreChunk(variant, band)`, `OreChunkModelLook.Band`). Crystal facets carry a normal of length 1.25
  (`OreChunkModels.CrystalTag`). Figures (cuts, box, crystal counts per grade band, vein scale and cover, glint) are
  `content/visuals/ore_chunk_models.json` (`OreChunkModelLook`, validated). A chunk's grade is its ore over its mass, so
  it is 0.75 at least and the grade bands sit above that (0.7 and 0.9): most chunks show the middle band. The instance is material `OreChunkVisuals.Material(grade)`
  (0.03 to 0.12), tint = the ore's own colour, `RockMarks` = (vein scale, cover at grade 0, cover at grade 1, glint) instead of rock
  marks; `mesh.vert`/`mesh.frag` draw bare rock with ore veins (more cover the higher the grade), crystals, a sheen, a sharp flash
  as a facet lines up with the star and a faint twinkling glow. Capture a sheet of every ore at three grades with `--ore-sheet`
  (scripted only; `--look`/`--zoom` as usual). Tests: `LaserVisualTests`.

## Work drone model

A work drone is drawn as one model of its own. It is a ship of one part ("The drones"): collision, picking, the
shield and the server know the part's solids. The fixture fleet's block work drone takes the same model.

- Model: `PropulsionModels.BuildWorkDrone` (`PropulsionModels.Drone.cs`), a pure function of the drone's bounds
  (`DroneBounds`: the part's first box) and the `workDrone` entry of
  `visuals/propulsion.json` (`WorkDroneLook`, validated). Lengths are shares of the bounds, so the model stays about
  the box that is picked and collided. A craft part's model is `BuildCraft` (the escape drone takes the same frame
  with its own look, `escapeDrone`: no tray, "ESC").
- A part drone is drawn as any part hull, through `ShipPartRenderer` with the craft's model; `WorldView.Draw` adds
  its glow (`IsModelledDrone` takes both kinds). A block work drone (the fixture fleet's) is the design's mesh,
  `MeshBuilder.WorkDrone`, built by `CatalogueMeshes` (`Prepare(designs, workDrone)`); with under half its blocks it
  is debris and drawn block by block.
- Plumes: one nozzle a jet. A part drone's are the part's own jets (`MeshBuilder.PartHull`, radius `CraftNozzle`,
  the `ion` plume for an electric jet); a block drone's are its mounts on the pods. Never add a nozzle with no jet.
- Lights that change are parts of their own (`BuildWorkDroneGlow`, `PartModels.TryGetDroneGlow`, worker-built), drawn
  by `WorldView.DrawWorkDroneGlow` with `MaterialLight`: the tractor array under the nose (brighter and pulsing while
  carrying) and the strips on the pods (brighter with `HullView.Thrust`). The eye, the lamps and the antenna tip are
  in the mesh. Dark on a wreck (owner zero) and under `glowPixels` on screen.
- Carrying is what the server says (`SessionSnapshot.DroneCarries`, `IsCarrying`): a drone on a fetch order holding on
  to its body (`ServerHost.GatherCarries`), sent as `DroneCarryMessage` (52). Never guess it from nearness: a drone
  parked beside a loose container carries nothing.
- A carrying drone draws a beam, as a ship's tractor beam is drawn: `DroneCarryBeams.Fill` writes one `TractorInstance`
  a carry, from the middle of the drone's belly tray (`PropulsionModels.WorkDroneArrayPoint`) to the body at the pose it
  is drawn at (`FreeContainerVisuals.Pose`, `OreChunkVisuals.Pose`, both at the own hull's instant), into the scene's
  tractor buffer in `WorldView.DrawTractorBeams`. `--drone-camera` captures show it.
- The escape drone is a craft too; it has no lit glow parts.
- Tests: `WorkDroneModelTests`, `PartDroneModelTests`, `DroneCarryTests`. Check with `--open drones --drone-camera <metres>,<yaw>,<pitch>` (scripted runs only:
  the command camera held on the first work drone out, nearer than a player may come, pitch up to 80 for the
  underside; capture after 10 s), and carrying with `tools/prepare_drone_fetch_capture.py` then
  `--open cargo --jettison 5 --drone-fetch 12 --drone-camera 10,120,-8 --capture-after 16 --capture-count 7
  --capture-every 2` (the beam is out from about 20 s until the beam takes the container, about 29 s), and an ore chunk
  with `--open ore --drone-ores 3 --drone-camera 7,150,-22 --capture-after 36 --capture-count 5 --capture-every 3`.
- Keep the draw path free of new `static readonly` fields with initialisers (`WorldView`, the look): the first read
  set the type up inside the frame that drew the first drone, 88 bytes on the render thread, which `make bench`'s
  drone scan run caught. The model's instance colour is `WorkDroneLook.Tint`, worked out when asked.
- In the command view the command plane's mark crosses a drone that sits on the plane; that is the view's rule for
  every hull, not the model.

## Ship rework part models (capture only)

The industrial parts of `docs/roadmap/ships-rework.md` as code-built models. P1 draws the shared set in play.

- Data: catalogue `content/parts/industrial.json` (shared content since part ships fly: `GameContent.Parts`, in the
  network identity; `PartShowcase.LoadCatalog` hands out that one instance once `PartShowcase.Share` has it), example ship
  `content/parts/prospector.json` and module example `content/parts/modules.json`, look `content/visuals/ship_parts.json` (`ShipPartLook`, validated; linear colours).
- Plates use a surface foot. A seat or wedge offers `top`, a hardpoint offers `out` for an S stack.
  Keep each wedge box below the tilted plane or the workshop refuses a flush mount.
  Check with `--part-ship content/parts/outrigger.json --part-camera 13,140,-31` or `--open part-edit-search`.
- XS (1 m) is the smallest class: cockpit, drive unit, thruster, clip-on FTL and an adapter to S. No bay fits it.
  `PartDefinition.Tank`, `Jet` and `MainEngine` are the one tests of what holds fuel and what pushes (a drive unit is
  both); never ask the role. `generation`, `storage` and `torque` are read from any part (`PartDefinition.PowerFigures`,
  `PartDrives`); a jet may not carry torque.
- Skins (`PartOption.Skin`: industrial, sleek) are look only. XS, S and M ship parts offer both except the XS adapter.
  The two drone craft have their own models. Sizes of one id may differ in skin alone (`PartOption.Same`).
  `BuildShipPart` hands a sleek part to `BuildSleekPart`
  (`PropulsionModels.Sleek.cs`: `SleekHull` lofts octagonal sections with seams, `SleekJoint`, `SleekPads`), figures
  `sleek` in `ship_parts.json` (`SleekLook`). A role with no sleek builder falls back to its industrial model. Read a
  part's skin through `PartCovers.Sleek`. The industrial XS drive unit and FTL pod are `BuildDriveUnit` and
  `BuildFtlPod` (an `ftl` module no bay fits: `InABay`). The sheet shows both skins and both cover states in each skin.
  `SleekSegment` adds one panel per step. `SleekWell` leaves the lift path clear and `SleekCover` adds the doors.
  `SleekInstrument` fits the socket or surface box. Check the module and hold clearances in both skins.
- Models: `PropulsionModels.BuildShipPart` (`PropulsionModels.ShipParts.cs`, one builder a role; `ShipPartLook.Roles`
  lists them), shared pieces in `PropulsionModels.ShipKit.cs` (outline, `Flange`/`JointFace`, `Plate`,
  `Stripes`, `Pads`). Module builders share `ModuleCradle` in `PropulsionModels.Modules.cs`.
  A model is a pure function of the `ResolvedPart` and the look, built on a worker.
- Rules the tests hold (`ShipPartModelTests`): structure inside the hidden boxes, details past them by at most
  `detailMargin` times half the class width; a stack joint's plane holds only the class's outline, the same points for
  every part of the class (so parts meet flush); no fighting faces (`ModelFaces.Fight`); a procedural part adds the
  same geometry every step. A part's node frames are worked out by `PropulsionModels.NodeFrame` (the part format's
  angle order), as `PartNode.Frame` is internal to `Prospect.Game`.
- Drawing: call `SceneRenderer.PrepareShipParts` at setup. Each catalogue and look revision gets a new cache.
  `ShipPartMeshes` builds by definition (id and size) and steps on workers. While a new length is
  built the nearest finished length of that part is drawn (`Nearest`); a part with none stays hidden.
  Each of 128 slots waits for all frame fences that used it before eviction. Tests: `ShipPartRendererTests`.
  `ShipPartRenderer.Draw` takes a span of `ShipPartDraw` (or fill it with `ShipPartDraw.From(tree, index)`),
  hull origin, turn and camera. Up to 8,192 instances per frame share one indexed draw per model.
  `WorldView.DrawPartShowcase` submits the ship and tinted ghosts. `ScreenHost.DrawPartMarks` takes free
  compatible node frames in ship space and optional centre of mass; a crowded mark shrinks to a dot, never vanishes. Only the capture fixture calls these today.
- Modules: local +Z points out of the socket. The bay supplies the whole pose, with no `using` node.
  S1 in S and M1 in M sit in the middle. S1 and S2 in M sit side by side across X.
  Socket pins and rails stop at the deck plane. Tests keep every bay triangle clear of the slot volume.
  A bare module uses `base`. All five allow both mounts for captures only. Which require a bay in play stays open.

Scripted captures with `--start local --sector 290,0,100` and `--capture-after 6`:

- `--part-sheet` uses eight columns for full S and M sheets, five for smaller sets. Procedural parts use three steps.
  Use `--part-class S --part-camera 31,0,-67` or `--part-class M --part-camera 60,0,-67` for the full sheet.
  `--part-class XS --part-camera 9,-4,-53` shows both skins of every XS part side by side.
- For a close-up, use `--part-sheet --part-class S --part-role reactor --part-camera 2.81,-30,-27`.
  The other module roles are `battery`, `gyro`, `shield` and `ftl`.
- `--part-ship content/parts/modules.json` draws the example from `PartTree.Poses`.
  Use `--part-camera 24,145,-20` for the bow, `22,-35,-18` for the stern or `16,92,-63` for the open bays.
  The camera takes metres, yaw and pitch. Yaw 0 looks along -Z.
- `--part-ship content/parts/hauler.json` draws the example that carries every hold and surface part. All its parts
  are in the one catalogue now: there is no second file and no private merge.
  Cameras: bow `26,145,-22`, stern `27,-37,-19`, above `23,90,-74`.
- Close-ups of those parts: `--part-sheet --part-class S --part-role droneBay --part-camera 4,34,-61`.
  Other holds: `cargoRack`, `oreHopper`, `oreBin`. Surface parts: `tractorBeam`, `miningLaser`, `gasScanner`,
  `asteroidScanner`, `asteroidLocator`, `advancedLocator` (try `1.5,30,-35`) and `sensorMast` (`2.14,30,-18`).
- Add `--part-select 3 --part-hover 0 --part-com` for blue selection, gold hover and dry centre of mass.
  Indices are zero-based in canonical tree order.
- Add `--part-nodes --part-ghost reactor:M --part-target 4.starboard --part-mirror` for a held pair on the bow view.
  `--part-refused` turns ghosts red. Target defaults to the first compatible node. Size defaults to S.
  Nodes alone assume a held S thruster. For empty bay slots use `prospector.json` and `--part-nodes --part-ghost gyro:S`.

## Part ships in play (P1 to P7)

A ship built of parts is a real hull in a session and in a saved world. The plan, what is built and what is not:
`docs/roadmap/ships-rework.md`, "Into play: stages" and "P1 as built" to "P7 as built". Wire: `docs/hosting.md`,
"Part ships (protocol 82)". Saves: `docs/save-foundation.md`, "Part ships (codec 24)".

- **The design.** `HullDesign.OfParts` makes a `HullDesign` with `Parts` (the `PartTree`) and its drives. It has one
  stand-in block a part (`PartHull.Carrier`), so a part's index is its block index everywhere: alive bits, hit points,
  `BlockOffsets` / `BlockHalfExtents` (the part's real bounds in the hull's frame, `PartHull.Bounds`), nozzles, drawing.
  Never read a part design's `Boxes` for geometry: they are stand-ins on a grid. Ask `design.Parts is not null`.
- **Collision** is the tree's hidden boxes as oriented solids (`BoxCollision(HullCollider.Expand(tree), oriented: true)`,
  `Collide<PartFrame>`).
- **The step** is `PartHull.Step`, reached only through `HullSim.Step` with a `HullBody` whose `Parts` is set
  (`HullField.Body`): `HullState` in, `PartFlight` in doubles, rounded back once. Server and client run the same lines.
  - Figures are read again from the alive bits and the tank kilograms at the start of every `HullField.Step`
    (`PartHull.Figures`); the step writes mass, centre and inertia back. Never keep a part hull's `FlightParams`
    across a tick.
  - After its step, and after `AgeParts`, a part hull's figures are read once more (`HullField.ReadFigures`): between
    ticks they are those of the parts and tanks it has now, never what the tick started from. A hull that strikes it
    first, a client told its tanks and a world loaded from a save all read these. Any new place a part hull is
    stepped must end the same way, or a loaded world parts from the one that was never saved.
  - Both reads stay; neither may be dropped (the wreck tests and the save's side-by-side test fail). The work is
    not repeated: `ReadFigures` keeps each slot's figures with the design, wreck flag, alive bits and tank
    kilograms they came from, and copies them where all four are the same to the bit (`FiguresWorked` counts the
    rest). A ship at rest is worked out no more, a burning one once a tick (`PartShipTests`, 254 ships).
  - An attitude goes through `PartHull.Settle` before and after the step. `HullRecord.TryRead` normalises every
    attitude and normalising is not idempotent: without it server and client parted by 0.0004 rad/s where a spin came
    to rest. Any new float a part step starts from must be a fixed point of what the wire does to it.
  - `Settle` ends only on an attitude `Quaternion.Normalize` leaves alone to the bit (`Kept`: the squares, summed in
    pairs as the runtime sums them, round to a root of exactly one). It normalises once in doubles, then steps the
    largest component a float at a time, nearest first, at most `SettleSteps` either way. Never "normalise a few
    times": single precision has pairs that swap for ever, and 27 of 3,600 turning ticks ended on one.
    `HullRecord.TryRead` is unchanged. An attitude written outside a step (a scripted fixture) is settled by the
    hull's next step, not before.
  - A wreck's data sheet is inert too: `HullStats.MakeWreck` is the one
    place that says what it shows (no shield, power, thrust, turning, drive or scanner; hull points, mass, size and
    tank room stay). A client calls it with `FlightParams.MakeWreck` in `ClientWorld.Inert`, after every time it
    works a hull's figures out. Never zero a single figure of a wreck's sheet anywhere else.
  - A hull with no owner is a wreck and inert: `FlightParams.MakeWreck` sets `FlightParams.Wreck`, and the part step
    then drifts (`PartFlight.Drift`): no reactor, battery, wheel or jet works, whatever the input asks; it keeps its
    speed, turns freely, cools and burns nothing. A block wreck needs no flag, its figures being zero; a part hull
    flies by its parts' figures, so any new part system must be off in `Drift` too.
  - Any hull flown forward outside `HullField.Step` goes through `HullField.AgeParts` (`ClientWorld.BuildNear`, `RefitNear`: nearby hulls brought from their sample to the snapshot's tick).
    The five-argument `HullSim.Step` is block arithmetic: on the Skiff it was 0.026 m and 0.28 m/s off in 12 ticks.
  - Tanks are doubles (`BlockStateStore.TankLevels`); the own hull's go out to the last bit
    (`SnapshotHeader.SetTanks(..., exact: true)`, at most `TankFuel.MaxTanks` 127).
- **The flight computer's switch** is `FlightInput.ComputerOff`: bit 2 of the pilot record's flags, seven bytes as
  before (protocol 82). `PartHull.Step` hands it to `PartFlight.Step`.
  - Off: no dampening, no rate control, and `PartAllocator.Direct` fires the key groups. On: the computer as in P1.
  - Only a pilot's record sets it. `InputTimeline.Fallback`, `Autopilot.Steer` and a jump's input keep the computer
    on, so an order, the drone and a hull nobody flies are flown with it. A new source of input must say which it is.
  - The switch is the pilot's (`ClientWorld._computerOff`, per session, not saved): thrown only in a part hull, and
    as it was left after a spell in the drone. `SessionSnapshot.ComputerOff` is what the interface reads.
  - The server notes `HullInfo.ComputerOff` each step (the pilot's input, no order, a part design) and every record
    carries it (`HullRecord.ComputerOff`, bit 1 of the byte that says health follows). A client flies its copy of
    such a ship with `Adrift` (`ClientWorld.Unflown`): a copy flown with the computer on would steady itself.
- **Server.** `ServerConfig.PartShips` (`ServerPartShips.cs`): `GameContent.WithPartShip` appends the content's example
  (`partShip` in `fleet.json`, `content/parts/skiff.json`) through `DesignBytes.Decode(parts: true)`, and `SpawnFleet`
  gives each new owner one (`FirstShip`) through `CreateHull` and `SetHull`. `SplitWreckage` takes a part ship
  apart by its tree ("Loss follows the tree (P4)" below). Both catalogues require an admitted intact shell.
  - With a saved world (`WithWorldPartShip`) the ship is found in the world's catalogue by its bytes, or appended
    once. The flag is asked at every start and nothing in a save says it: it only decides what a new owner is given.
- **Bytes.** A design's bytes start with `DesignBytes.Version` (-2) and carry the tree (`PartBytes`). There is no
  other kind: `Decode` refuses any other first int32, from a server's catalogue (`DesignDownload`, `DesignAppend`), a
  saved world's (`ServerSave.RestoreContent`) or an editor upload.
- **Saved worlds (codec 24, now 25).** A part hull is saved as any hull: no field of its own. What changed is around it.
  - Roles are held to their kind (`GameContent.RoleKinds`): the drones small crafts, the starter no small craft. A
    save that gives a role the wrong kind is refused.
  - `SaveCompatibility.DesignEncoding` is `DesignBytes.SaveEncoding` (block encoding, part encoding and
    `PartBytes.Version` in one number). A change to the tree's records must bump `PartBytes.Version`.
  - `SavedHull.Cold` keeps `HullInfo.Cold` (bit 1 of the hull's flags byte): the server looks at the gas once in a
    while, and a load without it flew by other heat rates until the next look.
  - A loaded server and one that never saved must agree to the bit (`PartShipSaveTests`, two servers side by
    side). Anything a part step reads that a save does not hold breaks that: save it, or work it out again.
- **Content.** `parts/industrial.json` goes through `Shared(...)` into the network identity and the save identity:
  a retuned part file refuses saved worlds, as `rules/ships.json` does.
  Its `hullPerTonne` (100 hit points a tonne) stays until the damage stage, as decided in the rework page. Ship
  files are not in the identity, the Skiff included.
- **Client.** `PartShowcase.Share(Content.Parts)` makes one catalogue instance the renderer, the workshop and a
  session's designs share. `MeshBuilder.PartHull` is the design's catalogue mesh: no geometry, one `ThrustNozzle` a jet
  (`HullDesign.PartNozzles`), so `ThrustEffects` draws its plumes from `HullView.Thrust` as for any hull.
  `WorldView.InstallPartHulls` (called where meshes are installed, never in a frame) lists each design's
  `ShipPartDraw`s (`ListPartHulls`) and readies the part renderer under the trees' own catalogue (`PartTree.Catalog`),
  never a copy read again: the renderer finds a model by its definition object and builds it from that catalogue's
  sizes. `WorldView.DrawPartHull` draws the parts a hull still has through `ShipPartRenderer.Draw`.
- **Shields (P5).** The S emitter replaces the second Skiff battery (part 11 in bay 5).
  - `PartDrives` reads `shield`, `shieldRecharge` and `power` from industrial.json. `PartHull.Figures` sums
    live emitters. `PartHull.Step` spends `PartFlight.Available` through `FlightModel.Recharge` before storage.
    The power bill is `PowerFlow.Shield`. Never bill an emitter as idle power.
  - `HullDesign.OfParts` admits the shield after the tree checks. Admission is a question, never a mesh:
    `PartShieldSurface.Fit` gives the finest spacing of the catalogue's grid at which the shell fits whatever parts
    are lost. Only that spacing is kept (`HullDesign.ShellStep`, `ShieldAdmitted`). A server builds no triangle.
  - The answer is a function of the solids, the shape, the grid and the room alone. Never make it depend on time,
    load or the machine: every server and client must give an upload the same answer.
  - `GeometryAdmission` keeps the last 64 answers, refusals too, by solids, shape, room and grid. No lock is held
    while an answer is worked out: each admission rents a builder of its own. Tens of milliseconds; keep it off
    ticks and frames. `PartAdmission.MaxParts` already uses the block limit that sizes `ShieldVisuals.ShellWords`.
  - `Fit` refuses a spacing far too fine by counting lattice lines through the solids (`Crossings`), before the
    costly pass. It is a proven lower bound of what that pass charges; `PartShellAdmissionTests` holds both to
    the same answer. Tighten it only with that test.
  - Whoever draws builds the triangles: `GeometryAdmission.Shell(design)` on the client's mesh worker
    (`CatalogueMeshes`), once a design. Until then `IntactShell` of a part design is empty and the damage worker
    builds the whole shell. Read `ShieldAdmitted`, never `IntactShell.IsEmpty`, to ask whether a design was admitted.
  - `PartShieldSurface` takes the oriented solids and owner bits. Damage is built at exactly `HullDesign.ShellStep`
    (`Build(..., admitted: true)`: the preflight is not run again) on the one damage worker. A shell that fits is
    always built: samples are held a millimetre off the surface. Contacts still use `HullSim.TouchSolids`, never the mesh.
  - Check `PartShipShieldTests`, `PartShipSessionTests`, `PartShipSaveTests`. Capture `--open part-fly --zoom 0.5
    --look 70 --look-height 2` with `--break-shield 1`, `--ram 8` or `--cut-part 6,4` separately.
- **Other part ships' tanks (protocol 82).** After a snapshot's last record comes `SnapshotTanks`: a count, then
  for each other part ship its record's place, its tank count and the kilograms as doubles.
  - The server writes it in `ServerHost.WriteTanks`, only into the room the records left: a tank never costs a hull
    its record, and the 255-record budget has no tank in it. Never count tanks into `HullRecord.WireBound`.
  - Where room is short a turn goes round the hull slots (`Connection.TankCursor`). The rule is `TankTurn.Plan`
    (pure; `TankTurnTests` holds it over random mixes and pieces): ships in slot order from the turn, the turn
    stops at the first that would have fit, a ship larger than the whole room is passed over and counted
    (`TanksPassedOver`), and in a snapshot sent in pieces only the piece that holds the turn tells. Never tell a
    ship again before every ship that fits has been told.
  - The client reads it in `ClientWorld.ReadTanks` after every record was read: only for a record it kept, of a
    part design, with that design's tank count. A bad entry ends the section; the hulls are kept.
  - A test of a near copy empties the server's tanks part way first (`PartShipRig.Drain`), so a client that took
    them as full is caught: three tests fail by up to 0.24 m when `ReadTanks` is left out.
- **The switch in the client.** `InputAction.ToggleFlightComputer` (the grave accent key; every letter was taken),
  read in the pilot view into `PlayerControls.ToggleComputer`, a one-shot like the dampeners'.
  - With the computer off, thrust no longer sets `PlayerControls.Align` (`WorldView`): only the held align button
    or the align lock does, and letting go clears the latch. Pitch and yaw have no keys (Open 5 in the rework page).
  - The tag is `ScreenHost.DrawFlightTags` ("COMPUTER OFF" and the key, in the slot above the left of the console,
    before the AUTO-ALIGN tag), named from `WorldView.ComputerKeyName`. The console's dampeners word reads off
    while the computer is off: nothing dampens then.
- **Not built** is listed in the rework page and README. A role reaches a part design only through a part that has
  it: the Skiff carries no laser, drone bay, hopper, bin or module scanner, and `PartShipSessionTests` asks for each
  and gets nothing. Ships that carry them: "Cargo on a ship of parts (P7)" and the two sections after it.
- **Tests:** `PartShipSaveTests` (round trip to the bit, two servers side by side, its refusals, a real client), `PartShipComputerTests` (the bit, agreement off, on and
  thrown in mid-manoeuvre, a lost thruster, an order, the drone, another player's ship with it off), `PartShipTankWireTests` (entries, a full world of 255
  hulls, the turn where room is short, in a snapshot sent in pieces, with ships of mixed sizes and with a piece
  that has no room, a section a client cannot trust), `TankTurnTests` (the turn's rule over random worlds),
  `PartShipTests` (design, figures, step, bytes, header, settled attitudes, a hull with no owner),
  `PartShipSessionTests` (a real server and clients ticked by hand: a long manoeuvre with no correction, a knock
  corrected, a rock, a lost part, parts lost in mid-manoeuvre with the client ahead, the drone and back
  with an order between, the client's copy of a nearby part ship against the server's (`NearWatch`: its own under an
  order, another player's coasting, one with no owner), a commit that names the part ship's bytes, every role
  refused, a second client, no memory), `PartShipDrawTests`, `ContentIdentityTests`, `DedicatedWorldTests`.
- **Capture:** `--open part-fly` (scripted runs only, private local game, saved with `--worlds`): the Skiff in the
  pilot view.
  `--thrust`, `--look`, `--zoom`, `--ram` and `--target` work as for any ship; `--sector -5,0,0` is open space.
  `part-fly-info` opens the Ship window on it, `part-fly-command` the command view. Each capture prints the parts and
  hulls drawn, whether every model was built, speed, hull points, fuel, place, attitude and whether the computer is
  on. The views wait for the hull: its design is downloaded first, so it arrives later than a shipped ship's.
  `make bench` runs `part-fly` for 12 s under boost.
  - `--computer-off <s>` (scripted runs only) throws the switch that many seconds after the splash: with
    `--thrust forward --thrust-until 6 --computer-off 3` the ship keeps its speed after the keys are let go.
  - Saved: `--worlds <scratch folder> --start local --open part-fly` makes a world with the Skiff in it, and
    `--start continue --open part-fly` opens it again: the same place, attitude and fuel in the printed line.
- A capture cannot join a dedicated server (the sign-in), so another player's part ship is held by the two-client
  session test, not by a picture.

### Built by the player (P3)

A player makes a ship of parts from the drone, launches it and edits it again. Wire: `docs/hosting.md`, "Part ships
built by players (protocol 83)". What the player sees and every figure: the rework page, "P3 as built".

- **One admission rule.** `PartAdmission.Check` (`World/PartAdmission.cs`), called by `HullDesign.OfParts`, so an
  upload, a saved catalogue, a downloaded catalogue and the content's own ship all pass it. Limits there:
  `MaxParts` 910, `MaxTanks` 127, `MaxNozzles` 128. A new limit of the wire or the field goes there and nowhere else.
  - Overlap is `PartOverlap` (same file): `First` for a whole tree, and the calls `PartDraft` makes while a part is
    held. Never write a second test of parts inside each other.
  - A design need not fly, and may have several command parts (Open 10 in the rework page).
- **Bytes.** `PartDesigns` (`World/PartDesigns.cs`): `Encode`, `Claims` (the first int32 says the kind, read before
  any decode), `Length`, `MaxBytes`, `TryLone` (the lone command part a new ship starts as).
- **Limits** are `EditorRules` and `content/net/editor.json`: `newPartShipRoot`, `newPartShipSize`,
  `partDesignBytes`. The last lies between the lone part and the largest design the catalogue admits, both with a
  255-byte name (`PartDesigns.MaxBytes`: 3,869 shipped), or loading refuses.
  Change all three places with `docs/hosting.md`.
- **Server** (`ServerEditor.cs`, `ServerNewShip.cs`). `EditorRequestKind.NewPartShip` (8) makes the lone command
  part through `CreateHull`, by the new-ship checks (`CheckNewShip`). `BeginEdit` opens a part hull, damaged
  or not; `AddContainer` on one with no rack answers `PartShip`. Repair is in "Loss follows the tree (P4)" below.
  - `CommitEdit` finds a hash the catalogue has first, then holds the announced size to `partDesignBytes` for a
    part hull before it takes a buffer. `ReceiveEditorData` holds it to `PartDesigns.MaxBytes(catalog, name)` once
    the name's length byte is in.
  - `ReceiveEditorData` asks `PartDesigns.Claims` against the hull's kind before the worker decodes: `WrongKind`.
  - Kinds are asked again at `SameKind` (a commit by hash decodes nothing), `ReplaceHull` (before it hands a part
    hull to `ReplacePartHull`) and `CreateNewShip`. A new way for a client to name a design must ask too.
  - `ReplacePartHull` keeps the command part where it was, with the heading and spin, and gives the new mass
    centre the velocity the old hull had at that point. Then it carries fuel with `PartFuel.Transfer`.
    `FinishReplace` is the tail both kinds share.
- **Fuel across an edit** is `PartFuel` (`World/PartFuel.cs`). Same part first, then spill in tree order, then dump.
  `Plan` gives the totals for a preview nobody draws yet (Open 12).
- **The same part across an edit** is `PartFuel.Match`, the one rule for fuel, ore (`PartOre.Transfer`) and cargo
  (`CargoTransfer`, server and editor alike). Never match a part a second way.
  - Same part: its parent is the same part, the same node, U and V, and the same kind (`PartFuel.Kind`: definition
    id and size). So the kind is asked at every step from the command part; the root is always itself.
  - Length, turn and options do not count. Another variant is another kind.
  - Without the kind, a segment put into a chain moved each bin's ore, tank's fuel and rack's load one part along.
  - What is no longer the same part spills by the old second rule: fuel in tree order, ore through `OreBins.Add`;
    a loaded rack refuses the edit (`CargoFull`, and `CargoTransfer.Fits` false in the editor).
  - A part put in before a chain of its own kind still shifts the chain: two trees cannot tell which is new.
  - Tests: `PartEditMatchTests` (a copy of the path-only rule beside it, and a Miner, a tanker and a Freighter with
    a segment put in through a real server edit), `PartFuelTests`.
- **A replaced hull's first tick** runs on the fallback input (computer on, dampeners on).
  With fuel aboard it burns a little and changes velocity. A test of an exact carry uses a dry ship.
- **Client: the editor keeps the protocol.** `ShipEditor.Parts.cs`: `Parts` (the hull's tree), `Building`,
  `BuildingNew`, `CanBuild`, `PartsProblem`, `ApplyParts`, `Unchanged`, `CanFillParts`, `FillParts`.
  `ShipEditor.Enter` opens it. Grant, commit, answers, notices and `FollowHull` are the edit protocol's.
- **Client: the workshop has the draft and the view.** `PartWorkshop.Bind` / `Unbind` / `Bound` / `Fresh`. Bound,
  `Saved` is the hull's tree, so `Dirty` and the leave question measure against the ship; a file save or load does
  not move it. The free-standing draft is set aside and comes back.
  - It is drawn where the hull is: `WorldView.WorkshopAnchor` / `WorkshopTurn` (`EditedPosition`,
    `EditedOrientation`). The workshop's camera stays in the draft's frame. Never read `Own*` for a bound workshop.
  - `PartBuildLink` (font-free) is the one rule that joins them: `Opens`, `Begin`, `Track`, `Apply`. Leaving the
    workshop cancels the edit; an edit that ends takes the workshop away. `ScreenHost.TrackPartBuild` only opens
    the workshop for it. The bar's buttons are `ScreenHost.WorkshopBuildButtons` (static; `FrameOrderTests` draws it).
  - While a tree is being sent the draft takes no input. `App.Run` reads no editor key while a workshop is shown;
    a bound workshop reads the editor key itself, as Escape.
- **The dialog.** `NewShipDialog.Parts` / `Choose`; the buttons are in `NewShipPanel.DrawBody`. Everything after
  the name is the edit protocol: `AwaitCreated`, then `Enter`.
- **Saved worlds:** no codec change. A player-built design is catalogue bytes; `PartShipBuildTests` saves and loads one.
- **Tests:** `PartAdmissionTests` (with `HostileParts`, which writes design bytes by hand), `PartFuelTests`,
  `PartShipBuildTests` (with `PartYard`, the rig: drone, new ship, raw uploads, apply, levels), `PartShipUploadTests`,
  and the New ship tests in `FrameOrderTests`.
- **Capture** (scripted runs only, unsaved private local game; `--sector -5,0,0` is open space):
  - `--open new-part-ship --capture-after 5`: the dialog with Parts chosen.
  - `--open part-build --capture-after 7`: the workshop on the new cockpit, the example ship loaded, Launch lit.
  - `--open part-build-edit --capture-after 12`: launched, flown, the workshop on it again, tanks filled (Apply).
  - `--open part-build-fly --thrust forward,boost --thrust-at 16 --look 60 --zoom 2 --capture-after 14
    --capture-count 4 --capture-every 2.5`: flying the ship built in the session.
  - Each capture prints the workshop's hull and draft, the edit's stage, what is flown, parts drawn, speed and fuel.

### Free faces and pads

- `PartDefinition.Faces` is `none` by default, `plates` for a round host or `all`.
  A plate has `plate: true`, an `onSurface` socket and `faces: "all"`.
  `TargetIndex` finds parent nodes and box faces. Use `Index` for authored child sockets only.
- `PartFaces.Node` makes the surface frame from the expanded box. Another box covering the whole face closes it.
  `PartRules.Fit` checks host, socket and foot. `PartFaces.Limits` bounds both placement and Slide.
  `PartOverlap.Blocked` is still the one rule for a tilted foot.
- File version 3 names `face:<box>:<side>` in `join.on`. Protocol 86 stores node count + 6 × box + side.
  Side order is +X, −X, +Y, −Y, +Z, −Z. Records stay 28 bytes. `PartFuel.Match` already compares On, U and V.
- `PartDraft.Snap` uses the nearest hit. SNAP takes matching pads at their centres.
  `PointedFace` gives `DrawPartMarks` the outline. Symmetry searches faces separately from pads.
- Tests include `PartFaceTests`, `PartShipUploadTests` and `FrameOrderTests`.
  Capture with `--open part-edit-face`, `part-edit-pad`, `part-edit-tank` or `part-build-face` (after 18 seconds).

### Loss follows the tree (P4)

A ship of parts that loses a part loses the branch that hung on it, and each branch leaves as one wreck. What the
player sees and every figure: the rework page, "P4 as built". Wire: `docs/hosting.md`, "Part ships that come apart
(protocol 84)". Saves: `docs/save-foundation.md`, the load rule under "Part ships (codec 24)".

- **One rule of what hangs together.** `PartBranches.Find(tree, alive, wreck)` (`World/PartBranches.cs`): a live part
  whose parent is lost, and the root, each start a piece; pieces are numbered by their lowest part.
  - `Kept` is the piece the hull keeps: 0 when the root lives or the hull is a wreck, -1 when an owned ship has lost
    its root. `Whole` is the load rule. One forward pass, fixed storage sized by `PartAdmission.MaxParts`.
  - The command part is the tree's root. A cockpit lower down is an ordinary part (Open 10 in the rework page).
- **Server.** `ServerHost.SplitWreckage` (`ServerWreckage.cs`) runs after
  the hull round. It uses `MakeRoomForWreck` for ceilings and eviction, and
  `StartWreck` for the velocity of the piece's mass centre.
  - Part ships reserve slots, generations, entity numbers and block budgets in piece order before shedding.
    The server keeps one copy of the parent's labels, hit points, loss log and fuel. Only reservations that
    survive eviction and sector cleanup get a block state (`BuildBranch`, `BlockStateStore.SetBranch`).
    Never read a reserved slot's block state. Block wrecks still go through `MakeWreck` immediately.
  - The root lost: every piece is a wreck, then `EndHull`. `LoseHull` sets the pilot’s drone at
    the lost cockpit (`design.BlockOffsets[0]`), its own radius further from the old mass centre, going as that
    point went. Total destruction and collision use the same rule.
  - A wreck made under boost has `Boosting` cleared: nothing of a wreck works.
- **Shedding is shared.** `HullField.ShedBranches(index)`: `Refit`, lose every part of a piece above 0
  (`BlockStateStore.ShedParts`: the sums built once, the same bits as one loss at a time), `Refit`, hull points
  summed again. It does nothing for a hull whose revision it has seen
  (`HullInfo.ConnectivityRevision`), or a ship that lost its root: only the server ends a ship.
- **Prediction.** `ClientWorld.StepNear` calls `ShedBranches` on every hull of its isolated field after its round,
  so a hull it saw lose a part flies on without the branch in the same tick the server's does. `BuildNear` and
  `RefitNear` set `ConnectivityRevision`, so a hull just told by the server is not shed again.
  - The client never makes a wreck and never ends a ship: it is told. Published blocks are never changed by it.
  - A record carries up to 16 losses. Hold the pose until the replica reaches its revision through records or recovery.
- **A reused slot.** A hull's id is its server slot (low 16 bits) and that slot's generation (`HullHandle.Older`).
  - `BlockReplica.Accept`: a newer generation takes the older one's entry and clears its transfers; a late record
    of the older one is refused. The own hull's record takes the least recently seen entry when none is free.
  - `ClientWorld.StoreRemote`: the same, for the remote table, also when the table is full.
  - `SwitchHull` forgets a remote in the own hull's slot. This is for every hull: without it an
    ended ship stood beside its own wreck for `RemoteExpiryTicks`, and in a full world its pilot flew it on.
- **Repair.** `BeginEdit` opens a damaged part hull; `CommitEdit` on it answers `RepairFirst`; `RepairEdit` goes
  through `Publish` to `ReplacePartHull` with the hull's own design (`PartFuel.Transfer`: a surviving tank keeps
  its level, a lost one is empty). `AddContainer` answers `PartShip` only for a ship with no rack (P7).
  - Client: `ShipEditor.CanRepairParts` / `RepairParts`, `PartBuildLink.Repair` (refuses with a changed draft),
    and `ScreenHost.WorkshopBuildButtons` draws Repair in the place of Launch or Apply while `editor.Damaged`. `CanFillParts` waits for repair.
  - A repair is a commit: within `commitSeconds` of the last one it is `TooSoon`; within `quietSeconds` (30)
    of damage the edit does not open (`Quiet`), and damage ends an open one (`Damaged`).
- **Saved worlds.** No codec change. `RestoreWorld` refuses a part hull that is not `PartBranches.Whole`
  (`wreck:` owner zero): a tick never leaves one standing, so a save that holds one is not ours.
- **Tests:** `PartBranchesTests` (the rule on three trees, random losses against a second copy, no memory),
  `PartBranchStateTests` (a branch built by `SetBranch` against one copied and cut, to the bit),
  `PartShipLossTests` (two clients, conservation, the command part, ceilings, a full saved world, repair, no
  memory), the load rule and the side-by-side servers in `PartShipSaveTests`, the Repair click in
  `FrameOrderTests`. A test of a part ship in flight uses `PartShipRig.OpenSpace`: the home sector has rocks, and
  a ship that strikes one nose first now ends.
- **Capture:** `--cut-part <part>,<seconds>` (scripted runs only, unsaved private local game, with
  `--open part-fly`): the server hits that part of the flown part ship away
  (`ServerConfig.ScriptedCutPart`, `ServerHost.ScriptedFleetHurt.cs`). Each capture prints what is flown, its
  live parts, and the wrecks seen with their parts. On the Skiff, part 0 is the cockpit, 4 the middle bay, 6 the tank.
  - A branch: `--open part-fly --sector -5,0,0 --thrust forward,turn --thrust-at 3 --thrust-until 9
    --cut-part 4,6 --look 70 --zoom 0.7 --capture-after 5.5 --capture-count 5 --capture-every 1.5`.
  - The command part: the same with `--cut-part 0,6 --thrust-until 5.9 --look 20 --zoom 4 --capture-every 1`.
  - Repair: `--open part-build-edit --cut-part 6,6 --capture-after 45`. The cut ends the scripted edit, and the
    script asks again every 3 s until the 30 s of `quietSeconds` are over: the workshop on the damaged ship, Repair lit.

### Joints and ramming (P12a)

A crash breaks joints, and the branch behind a broken joint leaves by the split of P4. The rule, the figures and the
measured table: the rework page, "P12a as built".

- **One rule.** `PartJoints.Tear` (`World/PartJoints.cs`, compiled once a design as `HullDesign.Joints`) is the only
  way a joint breaks. A weapon will call it through `HullSim.Damage` with a `Crash`. Flying and turning never do:
  whether they may is not decided.
- **Contacts.** `GameContent.cs`: the rock contact passes a shock, and hull against hull adds `Crash.Partner`
  (`HullField.Family` of the other hull; zero is no ram). `HullSim.Damage` draws on the ram's budget, takes the shield
  first, then tears, then takes hit points. Never add a second place that decides what a crash does.
- **A torn joint lives inside one tick.** The set is with the hull's block state (`BlockStateStore.Torn`), so every
  admitted slot has one; `HullInfo.Tears` says it is not empty. `BeginRound` clears it, `Branches` reads it, and
  `ShedBranches` and `SplitWreckage` mend it. Never send or save it.
  - Whoever steps a round must shed after it, or the joint is whole again: a test that steps `HullField` by hand
    calls `ShedBranches`.
- **One ram is one `RamRecord`** (`World/Rams.cs`): a `RamTable` of 4 a hull (`HullInfo.Rams`) and a byte a ram a part
  (`BlockStateStore.RamShares`: how much of the 60 % it took, in 255ths, rounded up).
  - `RamTable.Open` finds or opens it, `Take` draws a part's share, `Age` counts it down once a round (`BeginRound`).
    A contact never renews one and a rock never opens one. Never read the shield's cooldown for this.
  - A full table opens nothing: a fifth ship draws on the ram with the most damage left. Never evict a ram or reset one
    before it is over, or a light touch buys a fresh budget (`CrashRecordTests`).
  - A hull that comes off a ship is that ship to whoever it rams: `HullInfo.Family`, set for a wreck, the escape drone
    (`TakeControl`, `LoseHull`) and a work drone (`LaunchOne`). A new way for a ship to put out a hull must set it.
  - A wreck keeps its ship's rams and shares, and `HullInfo.BrokenBy`: the partner of the ram that broke it off
    (`HullField.TakeBreaker`). Contacts between pieces of one ship count to that ram. Ask `HullField.RamOf`, never
    `RamTable.Find` with a family alone.
  - The client has its own hull's: `SnapshotHeader.OwnRams` (`RamWire`), put into the near field by
    `ClientWorld.StartRams`, where a partner is the ram's place plus one (`ClientWorld.Family`), never the server's number.
  - `RamWire.Room` is what the largest header leaves the rams. `Tell` the parts last, with the room that is left.
  - **A snapshot has 514 bytes to spare:** the largest header (1,272) and 255 bare records (250 each, since P12c) are
    65,022 of `SnapshotHeader.MaxSnapshotBytes`. A byte more in a hull record costs 255. Before adding a field to either, take the
    room from `RamWire.Room` or use a message of its own. `PartShipTankWireTests` fails and says by how much.
  - The reader refuses rams no content allows and a header over its bound; the client asks `RamWire.Fits` for its world's rules.
  - A save has every hull's (`WorldSnapshotCodec.Rams.cs`); the load rule is `RamTable.Valid` and, for the ship a hull
    came off, a number lower than its own.
- **No tick ends in transit without a drive.** `HullField.Step` holds the drive of a hull that is in pieces
  (`HullBody.ComingApart`), and `HullField.Refit` ends the transit of one with no drive. Keep both: without the first the
  hull still moves a tick's worth of transit.
- **Figures.** `rules/ships.json`: `collisionDamageCap`, `collisionShockCap`, `ramPartShare`, `ramSeconds`,
  `jointPushShare`, `jointBreaks`. `parts/industrial.json`: `jointStrength` a size class. All required and checked at
  load. Retune only with `RamBalanceTests`: it prints the whole table (`-showliveoutput`) and holds the owner's rules.
- Plain doubles in tree order, no memory: server and client must break the same joints. Evaluator 35,
  protocol 88, codec 27 (since moved: see the next section).
- **A loaded rammer:** the client flies another player's ship without its load and may predict other breaks. Accepted;
  `RamSessionTests` holds that nothing of it stays. Open in the rework page, "Open cargo choices".
- **A wreck is in no jump:** `StartWreck` clears every jump clock. One left over makes a record no client reads, and
  the rest of the snapshot is lost with it.
- **Tests:** `PartJointTests`, `CrashRecordTests`, `RamBudgetTests`, `JointSessionTests`, `RamSessionTests`, `RamBalanceTests` (whole
  collisions, never the first contact alone).
- **Capture:** `--ram-ship <m/s>` (1 to 400; scripted runs only, unsaved private local game): a wreck of the flown ship's
  design strikes its right side from 4 s on. The Skiff snaps with
  `--open part-fly --sector -5,0,0 --break-shield 3 --ram-ship 150 --look 30 --look-height 6 --zoom 1.6
  --capture-after 4 --capture-count 8 --capture-every 0.3`. Each capture prints the ship's live parts and the wrecks.
  `--ram 100` against a rock, belly first, costs the Skiff modules and breaks no joint.

### Cracked parts, crash spin and the drone's wait (P12b)

What the player sees and every figure: the rework page, "P12b as built". Evaluator 40, protocol 89, codec 27.

- **One rule.** `HullDesign.IsCracked(part, hitPoints)`: under `crackedBelow` of its intact points and not gone. It is
  worked out from the hit points, which records and saves carry as the same floats. Never send, save or guess a stage.
  - The set is `BlockStateStore.Cracked(handle)`, kept beside the hit points: whatever writes hit points calls `Crack`.
    A new way to write them must too. The interface reads `HullView.Cracked` and `Leaking`.
  - It is in the key of `HullField.ReadFigures`, which a crash calls again: a part that cracked gives less in that very tick.
  - It is also the one place a hull's figures become its own, so it spills what no longer fits (`Energy`, `Shield`). The load
    rule refuses a hull that holds more than its figures. New state bounded by a figure is clamped there too.
- **One share.** `PartFlight.Gives(rules, cracked, part)` is the only place a crack becomes a figure: 1 or
  `crackedOutput`. `PartHull.Figures`, the step and `PartAllocator.Prepare` ask it. A part gives less and takes what it
  took: burn, power draw, shield capacity, jump range and energy stay. A new figure of a part asks `Gives` or is listed as
  unchanged under Open 50 of the rework page.
- **The leak** is `PartFlight.Leak`, after the burn: capacity / `crackedTankSeconds` a second until empty. It is in the
  books as `FuelFlow.Leak`, beside `Burn`. None from a wreck (`Drift`) and none in the tunnel;
  `ClientWorld.PublishLeaks` says so too.
- **Joints** beside a cracked part hold `crackedJointShare` (`PartJoints.Load`), once and not twice.
- **Spin.** `CrashTurn` (`World/CrashTurn.cs`), called by `HullSim.Bounce`, is the one way a crash changes a hull's spin: rock,
  hull and wreck alike. It bounds the spin at the larger of `crashSpinLimit` and what the hull had, so it keeps no budget.
  - Where the limit bites, the push is solved with the spin each body really takes. Never bound a spin and keep the push: that
    makes energy. Never clamp a spin after the fact: that brakes a pilot. `CrashTurnTests` holds the energy and the momentum.
    That is by the diagonal inertia a contact uses (`FlightParams.Inertia`), an older approximation that stays. By the full
    tensor a part ship flies with, any contact may gain a few hundredths: the same tests hold 3 % limited, 5 % plain.
  - Joints and hit points are asked with `blow`, the push the contact would make with no limit. The limited push is larger and
    snapped a Skiff at 35 m/s.
  - A contact the limit does not touch goes the plain way, bit for bit.
  - A hull struck before its own step meets the one that struck it only in the rest of the tick (`HullField.Unmet`).
    Only its own flight is cut to that rest. The striker stopped where it struck, so it counts with what moved it since
    (`HullInfo.StruckFlown`): cut short as well, the two went through each other. `HullCollisionTests` holds pairs of
    hulls at up to 400 m/s, in both slot orders.
  - Retune with `RamBalanceTests`; `ramSeconds` hangs on it: 3.5 is the shortest at which one ram kills no small ship.
- **The drone's wait.** `TakeControl` holds `Connection.NextEscapeDrone` (`escapeDroneWaitSeconds`). `LoseHull` never asks it.
  A refusal goes through `RefuseControl` (`ControlRefusedMessage`, 53) and is read as `WorldView.ControlRefused`. A new
  reason to refuse a control request is a `ControlRefusal` and its words in `Screens.World.cs`, never silence.
- **Drawing.** `ShipPartDraw.Crack` (a seed from the part, `CrackSeed`; zero is whole) goes in the instance's `RockMarks`;
  `mesh.frag`'s `fractures` draws them from the part's own frame. Never from the camera or the time. Figures: `cracks` in
  `ship_parts.json` (`CrackLook`).
  - A leaking tank's vent is `ThrustEffects.AddLeaks`: the `vent` plume of `propulsion.json` at `MeshData.Vents`, worked
    out once a design on the tank's most open side.
  - A module under a closed cover is not drawn, so its cracks are not either; the Ship window lists it.
- **Words.** `ShipDamage` (font-free, fixed buffers) reads the sets for the Ship window's DAMAGE section and the
  `partsCracked` notice (`Track`: once a crossing, one a crash). It names a cost from the part's figures, never its role.
- **Tests:** `PartCrackTests`, `PartCrackViewTests`, `PartCrackSaveTests` (a save in any tick loads), `CrashTurnTests` (spin), `RamBalanceTests` (thrust and fuel left after a ram),
  `ControlRangeTests` (the wait), `PartShipLossTests` (repair), `PartShipSaveTests` (a leak across a save).
- **Capture:** `--crack-part <parts joined by +|all>,<seconds>` (scripted runs only, unsaved private local game; with
  `--capture` or `--bench`): the server hits those parts of the flown ship down until they are cracked.
  - `--open part-fly --sector -5,0,0 --crack-part all,2 --look 60 --zoom 0.6 --capture-after 6` (the Skiff). Without
    `part-fly` the Starter flies: the sleek skin.
  - `--open part-fly-info` for the DAMAGE rows, `--fuel-tip bipropellant` for the leak, `--notices-sample on` for the notice.
  - Each capture prints the ship's cracked parts and what leaks. A real crash: `--ram-ship 50` with `--break-shield 3`.

### Dents (P12c)

A crash dents the parts it strikes; every player sees the same. Rules, bounds, figures and cost: the rework page,
"P12c as built". Wire: `docs/hosting.md`, "Dents". Save: `docs/save-foundation.md`, "Dents of parts (codec 28)".

- **Look only.** A dent is `Dent` (`World/VisualDamage.cs`, one `ulong`: part, place in the part's box, way, strength) in
  `HullInfo.Visual` (`VisualDamageState`). Nothing in `HullSim`, `HullField`, figures, collision, picking or the shield
  reads one. Never let one in: prediction would part from the server.
- **One writer.** `VisualDamageState.Hit`, called by `HullSim.Damage` on the server with the contact's point and way.
  Fixed storage: `Capacity` 16 a hull, `PartCapacity` 4 a part; near dents merge, the deeper stands. A wreck takes
  `Torn()`, then `Prune` keeps the dents that still reach a live part (`Dent.ReachesAny`), for the parent and each piece.
- **Sent by version.** Every record carries `VisualVersion`; the client asks; `BlockSender` sends the set as 16 words
  (`VisualState`, 26) at most every `visualTicks`. `VisualDamageState.Read` refuses anything `Valid` would.
- **Figures.** What the server records: `dentThreshold`, `dentFullDamage`, `dentMaxDepth`, `dentReach` in
  `rules/ships.json`. How the metal looks: `dents` in `visuals/ship_parts.json` (`DentLook`, validated). Depth and
  radius are shares of the part's class width (`HullDesign.PartWidths`).
- **Drawing.**
  - `WorldView.BendParts` (only for a hull with dents) turns each dent into a `DentShape` (`Render/DentRecord.cs`) and
    hands every part it reaches (`DentShape.Reaches`) the same dent in that part's frame (`ShipPartRenderer.Bend`), so
    parts at a joint bend as one and a module stays under its cover. Never bend the struck part alone.
  - Records go into a mapped storage buffer, set 0 binding 4 (`SceneRenderer._dentBuffers`, `DentRecord.Limit` 4,096 a
    frame; record 0 is the look). A part's first record rides in `RockMarks.Z` above the crack's darkness (under 1).
  - Dented parts are drawn by `_dentedPipeline` (specialisation constant 3, `Dented`, on `mesh.vert` and `mesh.frag`;
    `dents.glsl`). Every other part keeps the plain pipeline, bit for bit. Never move dent code into the plain path.
  - Near, a finer copy of the model (`PartMeshRefiner`, conformal splits that keep the paint tags in the normals'
    lengths) is built on a worker into `ShipPartMeshes`' 64 fine slots, 4 at once. `Dents` negative on a
    `ShipPartDraw` bends the ordinary model. `Bend` writes all of a part's records or none.
  - A dent depends on the record and the drawn pose. Only the choice of model and the fade use the camera.
  - `localPosition` stays unbent, so cracks and paint keep their place on the bent metal. The dented fragment shader
    works out how hard each pixel was struck from it (`dentAt`). Never pass that as a new interpolated value from
    `mesh.vert`: one `vec2` more cost every mesh, rocks too, a millisecond in `make bench`'s laser run.
- **Not bent:** nozzles and plumes, racked containers, drone lights, the shield shell, the workshop.
- **Tests:** `VisualDamageTests`, `PartDentDrawTests`, `PartShipLossTests` (two players, a branch, repair),
  `PartShipSaveTests` (the load rule), `SaveLifecycleTests`, `PartShipTankWireTests` (the snapshot budget).
- **Capture** (scripted runs only, unsaved private local game):
  - `--dent-part <parts joined by +|all>,<1-255>,<seconds>` dents those parts of every ship the player owns from the
    right side at that strength (`ServerHost.ScriptedFleetHurt.cs`): 1 is the lightest dent a blow makes, 255 the deepest.
  - `--dent-camera <metres>,<yaw>,<pitch>` holds the camera on the deepest dent. Each capture prints the dents.
  - `--escorts <0-120>` brings that many copies of the ship, in rows ahead: a frame-cost run with `--bench`.
  - Heavy, close: `--open part-fly --sector -5,0,0 --dent-part all,255,2 --dent-camera 9,60,-15 --capture-after 5`.
    Without `part-fly` the Starter flies (sleek). A real ram: `--ram-ship 60 --break-shield 3`.
  - Cost: `--bench 15 --open part-fly --sector -5,0,0 --zoom 3 --escorts 100`, with and without `--dent-part all,255,2`.

### Sensors and FTL (P6)

A part ship senses, charts its sector and jumps. What the player sees and every
figure: the rework page, "P6 as built". No wire or save layout changed: protocol 84 and codec 24 stay.

- **Data.** `parts/industrial.json`: a part's `sensor` figure (km), `"charts": true`, an `ftl` module's
  `"drive"` (`hyperspace`, `wormhole`, `rift`), `ftlPower` (MW) and `ftlRange` (sectors). `PartCatalog.Check`
  refuses a drive with no figures, figures with no drive, a drive range over `PartCatalog.MaxFtlSectors` (its
  metres must stay finite at the widest sector), a part that charts without sensing and a reach over
  `PartCatalog.MaxSensorKilometres` (100: a memory cap on the gas cache, which itself refuses only past eight sectors).
- **Read once a design.** `PartDrives.Ftl` and `PartDrives.Sensors` (`Drive`, `Sensor`: the part and its figures; whether a part
  charts is `PartDefinition.Charts` alone, read where the stand-in block is made).
  `PartAdmission.Check` refuses two kinds of drive (`PartRefusal.MixedDrives`).
- **The drive is figures.** `PartHull.Figures` fills `FlightParams.FtlKind`, `FtlMaxDistance`, `FtlPower` and
  `FtlEnergy` from the live drives each tick, the first live one says kind and
  range, every live one adds power, the energy is `ftlEnergyPerTonne` times the mass now. A wreck has none.
  Everything after that is the one jump path: `JumpRules.Evaluate`, `HullSim.Jump`, `PowerFlow.Ftl`, the order.
  Never add a jump rule for a part hull; give it the figure.
- **The tunnel's attitude.** `HullSim.Jump` writes the attitude at the end of the charge and no part step runs in
  the tunnel. `HullSim.Step` puts a part hull's through `PartHull.Settle` there: 339 of 2,000 drive attitudes are
  ones a record's reader would change. Any new place shared code writes a part hull's attitude must settle it.
- **The sensor is a radius a hull.** `PartHull.SensorReach` (`HullDesign.PartSensorReach(alive)`): the longest
  reach among live sensing parts, in metres. The stand-in blocks carry `BlockType.Sensor` and `Charting`, so
  "has a live sensor" and "can chart" are asked as of any hull.
  - One rule, `HullDesign.SensorRadius(alive, rules)`: the longest reach of a live sensing part,
    and no hull's is under the proximity radius. The server, `SensorCoverage.RangeOf` and
    `SensorCoverage.Collect` all call it; never clamp or choose a radius a second way.
  - Server: `ServerHost.SensorRadius(slot)` applies it to a hull (`ServerVisibility.cs`). The cleanups a nearby
    pilot pauses (loose containers, ore chunks, wrecks) read the pilot's own reach through `GatherPilots`, one
    pass over the connections and never over the bodies.
    `GasSensors.Covers` / `Reach` take the radius; gas costs a share of it. Never read `rules.SensorRadius` for a
    hull anywhere else. The gas cache is sized for the longest reach any catalogue part has (`RangeFor`).
  - Client: `SensorCoverage.RangeOf` (the Ship window's row too), `RadiusOf` and `SetReach` for rings, fog and
    the map. Never draw a sensor by `rules.SensorRadius` without asking them. `SensorCoverage.Collect(snapshot,
    galaxy, ownPosition)` is the form a test gives a real session's snapshot.
- **Sector scans** need a live charting part (`Charting`). Module scans
  need a scanner part: "Drones and scanners on a ship of parts (P9)".
- **Drawing.** `ShipPartRenderer.Draw` takes the hull's material and stretch; `Instance` stretches a part about
  its ship's length, never its own. A jump's effects read the hull, so they need nothing else.
- **Evaluator 29.** The catalogue is in the network and save identities: worlds saved before P6 are refused.
- **Tests:** `PartShipJumpTests`, `PartShipSensorTests`, the mid-jump theory in `PartShipSaveTests` (saved while
  aligning, charging and in the tunnel; two servers to the bit), `PartShipDrawTests`.
- **Capture:** the Starter flies these views by default, its escorts copies of it
  (`ServerConfig.ScriptedEscorts`). `--fly-parts` (scripted runs only, private local game) gives the
  Skiff for any of them. A scripted run's escorts are always copies of the ship it flies. All with
  `--sector -5,0,0`:
  - `--open jump --fly-parts --capture-after 6 --capture-count 60 --capture-every 0.55` (charge to 19 s, tunnel
    to 34 s, then arrival).
  - `--open jump-fleet --fly-parts --look -110 --zoom 3 --capture-after 20 --capture-count 16 --capture-every 0.8`.
  - `--open command-fog`, `--open info`, `--open scan`, `--open scan-pilot`, each with `--fly-parts`.

### Cargo on a ship of parts (P7)

- `industrial.json` owns the racks and beams. `PartRack` gives the clear grid and the slot pose.
  Never use the stand-in grid for sight or packing. Use `HullDesign.RackSize`, `RackCell`, `RackFace` and the turned solids.
- `CargoPacking`, `CargoEjection`, `TractorReach`, `TractorPath` and `TractorSimulation` serve both designs.
  `FlightModel.PayTractors` spends after shield recharge. The fixed emitter is `MountOffsets` on a part hull.
- `PartMassSums.Payload` feeds both figures and the step. Never reuse empty figures for a loaded rack.
  `CargoTransfer` uses `PartFuel.Match`. `SetBranch` keeps only the reserved branch's cargo. Only damage ejects.
- `PartCargoTests`, `PartCargoReviewTests`, `make bench`, `--fly-parts --open cargo --jettison 6`,
  `--fly-parts --open cargo-window --cargo-sample`, `--open part-edit-cargo`. Cargo captures use the Freighter.
  Its rack is part 2: `--cut-part 2,9` with the cargo view shoots it away loaded. Keep the Skiff unchanged.

Rules the second reading added. Each has a test in `PartCargoReviewTests`.

- A refusal in `ReplacePartHull` sets `EditPhase` to `Open` first, as `ReplaceHull` does. A hold can grow while a
  design is published; left publishing, the hull was asked again every tick and the edit never opened.
- `HullField.ReadFigures` keeps figures only for a hull with an empty hold. Never key that cache on
  `CargoRevision`: `BlockStateStore.CopyFrom` copies revisions, so a client's own field would take old figures.
- A rack is the same rack across an edit by `PartFuel.Match` (path and kind; "Built by the player (P3)"), never by
  its number. A loaded rack that is not the same part refuses the edit.
- A slot, a pull and a release are worked out in the rack's frame. A rack may be rolled onto its side: test one.
- Only the owner is sent a hold. A near copy of another player's loaded part ship flies by its dry mass, so a
  `NearWatch` test of a loaded ship does not hold. Whether to send the load is open in the rework page.

### Mining on a ship of parts (P8)

- `industrial.json` owns the parts: `miningLaser` (`"laser"`, the block laser's names and bounds, `PartLaser`),
  `oreHopper` (`"hopper": {"face": "up"}`, `PartHopper`) and `oreBin` (the `ore` figure, tonnes). `PartCatalog.Load`
  refuses a role without its data or data on another role; `GameContent.Load` refuses a cut radius `rock_edits.json`
  does not allow. Shared rules are `PartMining` (`Outward`, `Intake`) and `PartOre` (`World/PartMining.cs`).
- A laser is a mount beside the beams (`HullDesign` part branch: one mount a beam or laser part, tree order, group
  `ActionGroups.Default`). Its emitter is `MountOffsets`, its axis `PartMining.Outward`. `LaserAim.Local`, `Pivot`
  (zero for parts), `Clear` (the laser's own part left out) and `OwnSpan` answer both kinds: the server's plan calls them.
- A hopper's face is `HullDesign.HopperFace`, turned by its solid. `TractorReach.PartIntake` is the rack-opening rule
  asked of that face (`PartFace`, shared with `PartOpening`); `ChooseHopper(design, ...)` and
  `TractorPath.TryGuideIntake` take either kind. Never test an intake by the stand-in grid.
- A bin's capacity is the part's figure in doubles (`DesignBin`), never the stand-in's float. Ore is weighed by
  `PartMassSums.Payload` (bins in tree order) through `HullBody.Ore`, `PartHull.Figures` and `PartFlight.Restore`.
  `HullField.ReadFigures` keeps figures only while the hold is empty and no bin holds ore (`HoldsOre`).
- Lasers are paid by `FlightModel.PayLasers`, after the beams, in both steps. Never bill them anywhere else.
- Loss: `SplitWreckage` copies the parent's bins once (`_splitOre`) and `SetBranch` gives each piece its bins.
  Edit and repair: `CarryOre` calls `PartOre.Transfer` (the same part first, by `PartFuel.Match`, then `OreBins.Add`,
  then dump and log);
  `ReplacePartHull` calls `CarryLaserHeat`, as `ReplaceHull` does.
- Captures: `--fly-parts` with `laser`, `laser-command`, `ore`, `action-groups`, `action-groups-popup` flies the Miner
  (`GameContent.MiningShipKey`, `content/parts/miner.json`), from `--look-height 8 --zoom 1` unless told otherwise
  (`App.PartMiningCamera`): the default chase camera's centre lies outside the lasers' gimbal. Use
  `--rock-scrape-radius 100`. Workshop cards: `--open part-edit-laser|part-edit-hopper|part-edit-bin`.
- Tests: `PartMiningTests`, `PartMiningReviewTests`. `make bench` runs `--fly-parts --open ore`.
- Prediction: a Miner that mines at rest is corrected by no snapshot, through chunks landing, an overheat and a flat
  battery. Under way, the snapshot of the tick a chunk lands turns it by a few thousandths of a degree (the pilot
  flew its three ticks ahead without that weight) and no other does.
- A laser's group is chosen in the workshop: "A part's options", the group. In flight the server's override table changes it.
- Not built: the laser head is not posed (the turret is baked at rest), other players are not sent a part
  ship's ore.

### Drones and scanners on a ship of parts (P9)

- `industrial.json` owns the parts: `droneBay` (`"bay"`: the block bay's names and bounds, and the hatch's `face`;
  `PartBay`), the four scanner roles (`"scanner"`: the block module's names and bounds, `PartScanner`; the role is
  the family, `PartScanner.FamilyOf`; `"filter": true` on `advancedLocator` and nothing else) and `sensorMast` (a
  `sensor` figure). `PartCatalog.Load` refuses a role without its data, data on another role and a figure out of bounds.
- A bay is the stand-in's `BlockType.Bay` (`PartHull.Carrier`): `HullDesign.Bays`, the bay page, the wire and the save
  are as before P9. Its geometry is never the stand-in grid. `DroneBayRules` (`Normal(design, block)`,
  `HatchPoint`, `HatchClear`, `HoldSlot(design, block, ...)`, launch, staging, dock) asks `PartBays.Hatch` and
  `PartBays.HatchClear` of the bay's turned solid (`HullDesign.CargoSolids`, `BayFace`). A new caller takes the forms
  that take the design, never `Normal(Hatch(design, block))`: a bay may be rolled onto its side.
- Drones and what they carry keep out of `ServerHost.KeepOut(hull, pad)` (`HullDesign.KeepOut`, the capsule along
  the ship), never a part hull's `Flight.Radius`: that is measured from the nose, nearly the ship's whole length. On
  the Surveyor it is 4.4 m round a core 16.6 m either way of the box's middle.
- A fetch's hand-over is `DroneFetch.Handover` (the beam part's `MountOffsets` along
  `PartMining.Outward`); `TractorSimulation.Receiver` hands the design to `ChooseRack` for the part racks.
- Equipment: `PartDrives.Scanners` (part order), chosen each tick in `PartHull.Figures`: quality, then mark, then the
  first in tree order; `ModuleEquipment.Mount` is the part's index plus one. A scanner's `power` figure is idle draw.
  After that it is the one scan path (`StartModuleScan`, `TickModules`). Never add a scan rule for a part hull.
- Admission: `PartRefusal.TooManyBays` (`DroneBayRules.MaxBays` and the block limit) and `MixedLocators`. The
  workshop's words are in `ShipEditor.RefusalText`, which has a case for every refusal.
- Edit and repair: `ReplacePartHull` calls `CarryBays`. A bay is the same bay by `PartBays.Match`: `PartFuel.Match`
  (the path of attachments) and then the same part, by id and size. Never pair a part ship's bays by its boxes.
- Saves: codec 24 unchanged. A lost bay is saved empty ("Orders and drones"); a load refuses one that holds anything.
- Versions: protocol 85, codec 24 and part bytes 2 unchanged. Evaluator 32. The catalogue is in both identities.
- `--fly-parts` flies the Surveyor (`GameContent.SurveyShipKey`, `content/parts/surveyor.json`) with `drones`,
  `drone-scan`, `modules`, `gas`, `module-command`, `locator-popup`, any `--module` run, and `cargo` with
  `--drone-fetch` or `--drone-autopickup`. It has one S bay, four drones: the `drone-scan` rock is the largest it scans.
  - `--open modules` asks for an edit, which on a part ship opens the workshop. For a scan's result:
    `--fly-parts --target-rock --module asteroid`, `--fly-parts --module locator`,
    `--fly-parts --open gas --module gas --sector 127,-1,-127`. Capture from 5 s.
  - Fetch: `tools/prepare_drone_fetch_capture.py`, then `--fly-parts --open cargo --jettison 5 --drone-fetch 12
    --sector -5,0,0`; add `--drone-camera 10,120,-8` for the carry beam (16 s to 30 s), or
    `--drone-autopickup 3 --drone-popup` in place of the fetch for the popup.
  - Workshop cards: `--open part-edit-drone-bay|part-edit-scanner|part-edit-locator|part-edit-mast`.
- `--target-rock` waits for the flown hull and for its own sector: a part ship arrives after its design, and a
  neighbour sector with fewer rocks is ready first.
- Tests: `PartDroneTests`, `PartScannerTests`, `PartDroneReviewTests`. `make bench` runs `--fly-parts --open drones`;
  `make bench-scans` runs each module scan on the Surveyor.
- Not built: no hatch, scan range or sensor reach preview in the workshop; no sector scanner part.

### A part's options (bay covers, laser groups)

A right click on a placed part in the workshop opens its options. A module bay's cover (open or closed) is the
first, a mining laser's action group the second, a part's skin the third (see "Ship rework part models"; its
Whole ship button is `PartWorkshop.ChooseEverywhere`, one `PartDraft.SetOptionEverywhere`, one undo step). Rules and figures: the rework page, "Options as built". Wire: `docs/hosting.md`, "A part's options (protocol 85)".

- **Data.** A definition declares `options` (`PartOption`: id, choices, the first the default; at most
  `PartOption.Limit` 4, two to `MaxChoices` 16 choices). `PartCatalog` orders them by id. Sizes may differ in skin alone.
  `PartOption.CheckMeaning` is the one list of options the game knows: a new option is a case there, its
  words in `part_editor.json` (`options`) and whatever reads it. Never declare an option nothing reads.
- **The tree.** `PartInstance.Options` (`PartChoices`) keeps only choices that are not the first, sorted by option
  id; `PartRules.TryCreate` puts every part in that form and refuses an undeclared option or choice.
  `ResolvedPart.Options` is the same as one byte an option in definition order: what records carry.
  `ResolvedPart.Look` is that word less the options that do not show (`PartOption.Shows`): what a model is keyed on.
  Read a choice through `ResolvedPart.Chosen` / `Chose`.
- **Bytes.** A record is 28 bytes, the choices last (`PartBytes.Version` 2). `TryDecode` refuses a byte past the
  part's options or choices. A version 1 design file loads with every option at its first choice; records of
  version 1 are not read. `partDesignBytes` 3,869; protocol 85; `DesignBytes.SaveEncoding` moved, so older worlds
  are refused; no codec change.
- **The draft.** `PartDraft.SetOption(part, option, choice)` is the one edit: one undo step, on symmetry peers
  (a peer without the option is counted in `Skipped`), `PartEdit.UnknownOption` for one the part lacks.
  Copies, moves, parking, mirror, radial, undo, files and the server keep the choice because it is in the instance.
  A variant swap keeps what the new variant declares (`PartDefinition.Keep`).
- **The panel.** `PartMenu` (font-free state: part, tree it was opened for, where) on `PartWorkshop.Menu`;
  `PartWorkshop.Menu.cs` opens it on a right click without moving (the old Variants dialog is gone: variants are
  rows of the panel), closes it on any edit (`Menu.Stands` compares the tree), a dialog, a held part, a press off it
  (that press goes no further) and Escape (`Back` closes it first). Choices go through `ChooseOption`,
  `ChooseVariant`, `SelectMenuType`. The window is `WorkshopMenuPanel` (the screens hold one; `FrameOrderTests`
  draws the same class); a row acts on release and the draft is changed after `ImGui.End`. Figures: `menu` in
  `part_editor.json` (`WorkshopMenuLook`; `closeOnChoice`).
- **Covers.** `PartCovers` (shared) is the one rule: `Closed(part)`, `Over(parts, resolved, i)` (the bay whose closed
  cover lies over a part in one of its slots). The cover model is `PropulsionModels.BuildBayCover`
  (`PropulsionModels.BayCover.cs`, figures `bayCover` in `ship_parts.json`, `BayCoverLook`), added to the bay's own
  model, so a closed bay is a model of its own; `ShipPartMeshes.Find` and `Nearest` key on `Look`. A covered part is
  never drawn (`ShipPartDraw.Covered`, skipped in `ShipPartRenderer.Draw`), so it cannot fight the cover; on a hull it is
  drawn again once its bay is lost (`WorldView.PartsLeft`). The workshop's hover on a covered module is its bay.
  Look only: boxes, mass, shield, collision and figures never read a choice.
- **A laser's action group.** `PartOption.Group` on both `miningLaser` definitions; choices `PartOption.GroupChoices`
  ("1" to "10", then "none"), so the first is group 1 and designs made before it are unchanged to the byte.
  - `CheckMeaning` admits it only on a part with `laser` data and only with exactly those choices in that order:
    the place of a choice is the group. `PartOption.GroupOf(resolved)` reads it (no option: group 1).
  - One reader: the part branch of `HullDesign` gives the laser's mount that group (`DesignMount.Group`); a beam's
    mount has none. The server's plan, both `GroupOf`s, the strip and the popup's DESIGN read the mount.
  - Never read the choice anywhere else, and never draw by it: `Shows` is false, so lasers in every group share a model.
  - No version moved (protocol 85, `PartBytes.Version` 2, codec 24, evaluator 31). `industrial.json` changed, so the
    content identity did: older worlds and older clients are refused.
  - A per-hull override (`SetActionGroupMessage`) is saved with the hull and cleared by an edit (`CreateHull`).
  - The panel: `options.group` in `part_editor.json`; `perRow` 5 (`WorkshopOptionWords.Across`, 0 to 6; 0 is the
    panel's `choicesPerRow`). Group 10's word is "0", its key.
  - Tests: `PartLaserGroupTests`, `LasersInDifferentGroupsAreOneModel` in `ShipPartRendererTests`,
    `WorkshopRightClickOnAMiningLaser...` in `FrameOrderTests`.
- **Tests:** `PartOptionTests`, the option tests in `PartShipBuildTests` (server, another player, save and load),
  `PartShipDrawTests`, `ShipPartRendererTests`, `ShipPartModelTests`, `PartWorkshopTests`, and
  `WorkshopRightClick...` in `FrameOrderTests`.
- **Capture:** `--open part-edit-options` (the panel on the example's first bay, opened through the click's own
  call 1.5 s in; capture after 3 s), `--open part-edit --part-covers`, and
  `--sector -5,0,0 --open part-build-fly --part-covers --thrust forward,boost --thrust-at 16 --look 60 --zoom 2
  --capture-after 14` (launched with closed bays, flown). `--bench 30 --open part-build-fly --part-covers --sector -5,0,0
  --thrust forward,boost --thrust-at 17` measures only the flight (16 s warm-up while the ship is built): 0 bytes.
  The group: `--open part-edit-groups` (a mirrored pair of lasers on the example, group 3, the panel on one; capture
  after 3 s) and `--sector -5,0,0 --open part-build-fly --part-groups 2,3 --capture-after 16` (`--part-groups`,
  part-build views only: the example is then the Miner and its lasers, in tree order, are put in those groups, 0
  for none, through the draft's own edit before Launch; the strip shows a cell for each).
  The skin: `--open part-edit-skin` (the Starter loaded, the panel on its cockpit with the SKIN row and Whole ship;
  capture after 3 s).

## Free containers: cargo step 2

- `FreeContainers` is a fixed 256-body pool, separate from hull records. `ContainerSimulation` drifts and uses
  shared rock/box contacts with rotating bounded work. `rules/cargo.json` owns cap, contact and release tuning.
- `BlockStateStore.Hit` invokes `CargoEjection` only on positive-to-zero rack HP, before generic `Lose`.
  Never eject inside `Lose`: wreck splitting copies racks with cargo and removes generic source blocks.
- `ServerHost.ReleaseCargo` (`ServerCargoEjection.cs`) validates jettison token, owner, controlled hull, rack, slot and the hold tick/revision.
  `PlayerInputBridge.JettisonCargo` accepts `JettisonMode.Abandon` (default) or `KeepClaim`, locally and remotely.
  KeepClaim uses the hull owner identity, saved and restored like hull ownership. Destroyed racks are unclaimed.
  Every release waits `pickupDelaySeconds` (default 10, finite 0–3600) before any tractor can acquire it.
- Flight release uses `PlayerInputBridge.JettisonCargo(hull, rack, index, tick, mode)` without an editor token.
  Reliable message 38 is 19 bytes. Both release paths call `ServerHost.ReleaseCargo`: owned controlled live hull,
  current hold tick/revision, live rack/slot, shared quarter-second rate limit and no FTL transit.
  Pass the displayed hold's `OwnCargoTick`; successful releases arrive through normal hold/free snapshots.
- Protocol 62: reliable message 37, 104-byte body records, 26,635-byte full-set maximum at 10 Hz; sensor/gas coverage
  through `MaySeeContainer`/`Covered`, as used by `MaySeeHull`. No ownership bypass and no hull snapshot growth.
- Codec 15 saves bodies, birth/age/id clocks, ClaimOwner and PickupReadyTick; tractor pulls restart on load. `containerLifetimeMinutes` defaults to 60, zero never;
  connected pilots within the base sensor radius pause aging. Oldest-first caps remain active.
- `FreeContainerVisuals` interpolates between the last two sets, flies the newest on at its velocity (at most
  `MaxAheadTicks`) and detects contact velocity changes; existing worker container meshes draw the result. Every
  drawing, pick, hover and beam end reads one pose, `WorldView.ContainerPose`, at `FreeContainerVisuals.ShownTick`: the
  instant of the hull it is seen against (the beam's hull, else the own hull, which is predicted ahead), never the
  server's tick less an interval. Drawn one interval behind, a container riding along at 240 m/s trailed by 37 m and
  was out of beam range where it was drawn. Middle-click shows the target panel. Tractor pickup is described below; no weapon support yet.
- Tests: `FreeContainerTests`, `FreeContainerWireTests`, `FreeContainerSaveTests`, `FreeContainerEjectionTests`,
  `FreeContainerVisualTests`, and two-client jettison in `EditorSessionTests`.
  Capture: `--open cargo --jettison 6`, or `--open cargo --hurt-fleet 7 --hurt-kind cargo`, always with `--capture`.


## Loading and unloading: cargo motion

- A rack's one open face is the only way in and out: the tractor stages outside it and glides in along its normal
  (`TractorPath.TryGuide`), and a jettisoned container leaves there (`CargoEjection.Make`: in line with its slot, a
  tenth of a unit outside, pushed out along the normal). `CargoEjection.MayLeave` refuses a release whose footprint
  on the face lies against a live block or whose face carries a mount. A destroyed rack's containers start in their
  slots (its walls went with it) and are kicked out of the open face. Protocol 78.
- The animation is client look only (`CargoMotion`, `WorldView.CargoMotion.cs`): font-free, fixed buffers, no memory.
  Stages are `CargoStage`: Approaching and Transferring (a loose body on the own beam, by its tractor stage), then
  Transferring, Positioning, Locked and Stored for a hold record, and Unlocking for a released one.
  - It reads only the own hold (`OwnCargo`, `OwnCargoTick`) and the loose bodies where they are drawn. The first hold
    of a hull (joining, loading, control, an applied edit) is never animated.
  - Matching: same rack, size, resource, kilograms and hull points; the same place first. Matched elsewhere, it slides
    (a repack). A new record takes over from the own beam's body with the same figures, where it was drawn; with
    none it comes in through the opening. A record gone waits `matchSeconds` for the body it became and slides out to
    it, handing over at that body's drawn pose (`WorldView.ContainerPose`); the body is hidden meanwhile
    (`CargoMotion.Hides`, only on frames the hold was drawn).
  - Durations and lock light colours are the `motion` entry of the `rack` look (`CargoMotionLook`, validated).
  - Readers: `DrawCargo` (pose and lock light per container), the Cargo window tiles (TRANSFERRING, POSITIONING,
    LOCKED). Tests: `CargoMotionTests`, `FreeContainerEjectionTests`, `PartCargoTests`.
- Capture: `--open cargo --jettison 6 --zoom 2` releases through the flight path once the editor has closed (about
  7 s: the slide out), the beam takes it back from about 17 s and it is stowed about 26 s in.

## Tractor beams: cargo step 3

- `tractorBeam` is a surface part (`tractor` data in `parts/industrial.json`, `TractorSpec` from the part), beam,
  reach and warning look in `visuals/propulsion.json`. One quality ships; there are no tiers.
- The turret is baked into the part's model at rest; see "Mining laser visuals (R3)".
- `TractorReach` is the shared range, view and opening rule. A rack is in view only through its one open face
  (`PartOpening`), by the same rule as a hopper's intake (`PartIntake`): the emitter outside it, a clear line from the
  mount (`Clear`, `Sees`). Both mount-to-container and mount-to-rack paths must be clear. Never load by contact.
- `TractorSimulation.Plan` preserves existing exclusive claims, then acquires in hull/mount/body order from the
  fixed 256-body pool, rejecting distant positions before geometry. At most 256 candidate positions per tick;
  the next tick resumes at the deferred mount so unsuitable cargo cannot starve later hulls.
  Each mount holds one body; same-hull pulls reserve packing space. `FreeContainer.MayPickup` checks the ready
  tick and durable claim owner. Only that owner may recover claimed cargo; unclaimed cargo is open to all.
- `FlightModel.Step` alone bills `PowerFlow.Tractor`; `Pull` uses only that paid power, before container contacts.
  Base plus per-tonne demand includes payload and collision shell mass. Insufficient power means no tractor force.
  A held body follows `TractorPath.TryGuide` (never the emitter once a rack is chosen): a staging point outside the
  rack's face (the slot centre pushed out along the face normal by the container's half size plus
  `tractor.stagingMarginMetres`), by way of the emitter's exit point only when the straight line to it is blocked, then a
  glide along the normal at most `tractor.finalSpeed` into the slot `TryAddCargo` will give it (stored containers first,
  largest first, the new one after its size). Stage 1 is that glide; it needs only range from the beam (the slot can lie
  behind the hull's own corner as the emitter sees it), stage 0 range and line of sight. The body turns onto the hull's
  axes at `alignRate`; it is stowed (only `TryAddCargo` followed by removing the free body does it) within
  `toleranceMetres` of the slot and aligned, or inside the slot's cell and slower than `settleSpeed`.
  `ContainerSimulation` ignores contacts between a powered held body and the hull holding it (rocks and other hulls
  still hit it): the ridge between a body and its slot used to jam it. A held body the beam loses sight of (out of range,
  or behind its own blocks) is still pulled (powered, so it keeps passing its own hull) toward the emitter's exit
  point, the one place the beam always sees, and the ordinary guide resumes when the line comes back. A body is let
  go only when the beam cannot bring it closer for `stallSeconds`: a tick without the power to pull, or one in which the
  pull gains nothing on the way the body is taking. It then gets `PickupReadyTick` = now + `retrySeconds`. A change of
  leg (`TractorRoute`: staging, by the exit, final glide) measures from what the new leg leaves to do, so a detour is
  not mistaken for a stall; nothing else but an uncarried manoeuvre (below) may raise `TractorBest`, so a body pushed
  back and pulled in on one leg (pressed against a rock) still reaches the stall and never holds a beam for ever. The
  least shrink that counts is `Approach.NeededProgress`, capped by `tractor.progressMetres` but never more than the
  approach rule closes in a tick, so the final glide's creep is progress too. `TractorBest`, `TractorIdle` and
  `TractorRoute` (on containers and chunks) are server-only (not on the wire, not saved). Figures are the `tractor` entry of `rules/cargo.json`
  (`TractorGuidance`, validated). `TractorReach.Rack` skips an aim point lying against another live box (a face
  against a neighbour is a deck, not an entrance). The pull runs after the hulls step and before the bodies drift, so it
  measures a body where it will be at the end of the tick (`Position + Velocity * Dt`) against the hull's new pose;
  the stale position sat `hull speed * Dt` astern (4 m at 240 m/s), lost sight behind the hull and stowed metres
  off. Above a hull's rated speed `FlightModel` sheds speed faster than the beam's 4 m/s² can follow, so at boost
  speed a held body can still be outrun. Tests: `PartCargoTests`, `PartCargoReviewTests`, `OreCollectionTests`.
- A held body goes along with its ship (containers and chunks, one code: `TractorSimulation.Carry`, `Stalled`,
  `Wanted`, `Steer`). The player's words: "the tractor beam barely works when the ship slightly moves".
  - Cause: the pull is 4 m/s²; the ship thrusts at 11.6, brakes at 9 and a turn's onset moves a rack at 15 and more.
    A load fell behind every time the ship moved, never settled at the staging point, and the stall rule (the least
    path left ever, not beaten for 4 s) let a healthy load go; ten seconds of retry later it was out of range.
  - The carry: `TractorSimulation.Plan` keeps each hull's motion before the round (`HullInfo.Before`, `HullMotion`;
    never sent or saved; call `Plan` before the hulls step, every tick). `Pull` adds to the body the change the step
    made to the velocity of the point the body is steered against (`Approach.Carry`), at most
    `tractor.carryAcceleration` (25 m/s², `rules/cargo.json`: the shipped ship's boost is 23) and none on a tick
    without power. Only then is the body steered, by the beam's own acceleration. Never steer a held body without it.
  - That point is the leg's target on the way to the staging point (so a load far out is not swung round with the
    ship) and the body's own place on the final glide (so it goes straight into the opening however the ship turns).
  - The stall measures `Approach.Left`: the path left plus the room the body needs to turn the velocity it has into
    the one the approach rule asks (`error² / 2a`). An unhindered pull shrinks it every tick, braking included; the
    path alone grew while a body was still being braked. A manoeuvre the beam could not carry over (past the limit,
    or without power) measures anew from where it leaves the body, and with power such a tick is not counted.
  - Limits, as rules: the carry's figure; a beam's view (a container jettisoned by a ship that then turns its deck
    away is not taken until it is seen again within 40 m); power (with the battery flat, thrust is paid first: a beam
    holding a chunk asks 2.27 MW of the 5.2 MW the ship has spare, full thrust takes 4.8 MW, full reverse 8.6 MW; a
    beam unpaid for `stallSeconds` lets go). Measured on the shipped ship: full yaw, pitch and roll, full thrust and
    boost all stow in under 12 s; only a container 30 m out from a ship rolling at its full 119°/s takes 53 s.
  - The client draws a held body between sets by its velocity, so it may trail a hard-turning hull by a fraction of a
    metre on screen; that is drawing, not the simulation.
- Protocol 62 replicates pickup ownership and ready tick as well as transient pulls for beams and prediction;
  redact only transient pulls whose hull/design is unavailable to a client.
  Codec 15 preserves pickup ownership and ready tick; restore clears only transient pulls and restarts acquisition.
  Tests: `PartCargoTests`, `PartCargoReviewTests`, free-container wire/save tests and `EditorSessionTests`.

Capture: the Freighter (`--fly-parts`) has its rack under a tractor beam. Run `--fly-parts --open cargo --jettison 6
--capture ...` for pickup. Keep `agent.prospect` hidden as for other captures.
At speed: add `--coast <m/s>` (0–400; scripted, unsaved private game: dampeners off, the server sets the own hull
flying along its nose at 2 s) and `--sector -5,0,0` (no rocks), with `--look 60 --look-height 2 --zoom 1.5`. Each
capture prints the container's offset from the own hull and the own speed.
