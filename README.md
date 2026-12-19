<img src="assets/icon.svg" width="64" height="64" alt="">

# PROSPECT

A multiplayer space sandbox: you start in one small ship, mine asteroids, build hulls and run a fleet across star
systems. C# on .NET 10, built on the [BRUTAL](https://github.com/ahwootech/BRUTAL) framework (Vulkan, GLFW,
Dear ImGui, RakNet). Windows x64, Linux x64 and Apple Silicon macOS.

Singleplayer is a server running inside the game process; multiplayer is the same server as a separate binary,
or that local game opened to other players. There is one simulation and one code path.

## Status

**Part workshop** is available from the menu in a private local game.
Build a part tree in place, or start from an S or M cockpit under Load.
Parts come in three classes: XS (1 m across), S (2 m) and M (4 m). XS parts come in two skins, industrial and sleek: right-click
a part to choose, or press Whole ship to give every part that skin. A skin is the look only. S and M parts have one skin.
Hold a turret, thruster, mast or external module over a flat face. The outline shows the face under the pointer.
The foot must fit. With SNAP on, a nearby matching pad takes the part at its centre.
Turn SNAP off to place freely even on a pad. Slide moves the foot along the face.
Tanks, trusses, engines and tail caps need a plate first, on a face or on one of their striped pads.
Search **plate** in Structure to fit a flat seat on a tank or tilt equipment by 15°, 30° or 45°.
A hardpoint starts an S branch on a side pad. Losing it sheds that branch as a wreck.
Look for striped pads on fuselages, tanks and the underside of cargo racks, ore bins and hoppers.
Part cards show a preview picture of each part, and resting the pointer on a card opens a hover panel beside the list with a larger view and its figures.
Save and load designs in the config folder under `designs/parts`. Only the attached ship is saved.
Opened from the menu it builds designs, not ships, and leaves your flying ship alone.
Right-click a placed part (a click without moving; a right drag still orbits) for its options, its other variants
and **Select all of this type**. A module bay's **Cover** is **Open** or **Closed**: closed draws a cover over its
slots, empty ones too, and hides the modules in them. It is the look only: mass, collision and the shield are
unchanged. A mining laser's **Action group** is **1** to **9**, **0** (group 10) or **None**: the group the laser
fires with once the ship is launched, group 1 unless changed. Each choice is one undo step, follows symmetry, and
is kept by copies, saved designs, the server and saved worlds. Designs saved before options load with every bay
open and every laser in group 1. Design files from versions 1 and 2 still load. Worlds saved before free placement are incompatible.

**Build a ship of parts and fly it.** In the escape drone, `B` opens New ship: choose **Parts**, type a name, `Enter`.
The server places a lone cockpit ahead of the drone and the part workshop opens on it, where it floats.

- Build, then **Launch**. The server checks the design, replaces the cockpit by your ship and you fly it.
  Other players are sent the design and see it.
- In your ship, `B` opens the workshop on it again. **Apply** rebuilds it where it flies, at the speed it had.
  Fuel stays in each tank that is still in its place; the rest is pumped into the room other tanks have.
- Leave, `Esc` or `B` ends the edit. With changes the workshop asks "Discard changes?" first.
- Building is free. A new ship's tanks are empty and nothing refuels: a private local game has a debug
  **Fill tanks** button in the workshop's bar.
- The server refuses a design that is too large, has parts inside each other, or has more than 128 parts, 127 tanks
  or 128 engine and thruster nozzles, and says why. A ship need not be able to fly.
- A ship that has lost a part is repaired first: the workshop shows **Repair** in place of Apply. Repair is free,
  rebuilds the lost parts where the ship is, and a rebuilt tank is empty. As for any ship, the edit opens only
  30 s after the last damage.
- Not built: a warning before Apply dumps fuel, and a mark on the parts a damaged ship has lost.
- A ship of blocks never becomes one of parts, nor the other way round.

**Ships built of parts fly and are saved.** Every new player starts in one, the Starter (see "The starting ship").
The example part ship is the Skiff (`content/parts/skiff.json`: a cockpit, a fuselage, three service
bays with a reactor, a gyro, a battery and a shield emitter, eight thruster blocks of five nozzles each, a tank, a main engine
and a hyperspace drive; 21 parts, 66.8 t full). A part ship is a hull the server owns like any other.

- It flies on the ordinary flight keys: thrust pushes where each jet sits, fuel has mass, and the client predicts it
  with the server's own code. It is drawn from its parts, with a plume at each firing jet.
- Its flight computer has a switch, the grave accent key (`` ` ``). On, the computer stops the ship, steadies it and
  balances a push that is off its centre. Off, the keys fire the thruster groups directly and nothing stops or
  steadies the ship; "COMPUTER OFF" shows above the flight console. Thrust then no longer turns the hull onto the view:
  only the held align button does, and nothing stops that turn. An order and the drone are flown with the computer.
- It is saved with its world: place, motion, spin, lost parts, damage and what each tank holds. A world loaded
  again flies on exactly as one that was never saved. Worlds saved by older builds are refused, as after every
  change of the save layout. The new emitter catalogue also changes the save identity.

**Sensor and jump drive**

- Its cockpit senses 5 km, as a block ship's sensor does: what you are sent, the ring and fog of the command view
  and the map all follow it. The cockpit also charts its sector (`K`), with the usual cooldown.
- Its drive is a hyperspace drive: 100 MJ at 8 MW, about 12.5 s to charge, 800 km at the default sector size.
  Plot a jump or order one as for any ship; the range, risk and refusals are the same.
- A drive lost while charging drops the jump and the charge. With no drive part a ship cannot jump.
- The Ship window shows jump range, sensor range and whether the hull can scan its sector, for every ship.

**Shield and damage**

- The Skiff starts with 1,500 shield points. The shield absorbs impacts before the hull takes damage.
  After a break it waits eight seconds, then draws extra power until it reaches 25% and comes online.
  The flight computer switch leaves it running. Losing the last emitter removes it.
- It strikes rocks and block ships and takes damage part by part. A part at zero is gone, and what hung on it
  breaks off: each branch drifts away as one unowned wreck with its hit points and fuel. The ship flies on with
  what is left. A wreck that loses a part splits again.
- Losing the cockpit the ship was built from ends the ship: all of it is wreckage and you are in the escape drone.
- Other players are sent its design and see it. You can step out into the escape drone, order it to a point and step
  back in.

**Cargo on part ships.** In the workshop, fit a cargo rack between stack nodes and a tractor beam on a surface
with a view of the opening. Open Cargo with `U` to release a container. After 10 seconds a powered beam can recover it.
An edit keeps a loaded rack's cargo only in the same rack: on the same joints under the same kinds of part.
An edit that would move a loaded rack down the chain is refused; unload first.
The scripted view `--fly-parts --open cargo --jettison 6` uses the Freighter, a Skiff layout with a 54 u rack and a roof beam.

**Mining on part ships.** In the workshop, fit mining lasers on surfaces, an ore hopper and ore bins between stack
nodes, and a tractor beam with a view of the hopper's top face. A laser starts in group 1; right-click it in the workshop to give it
another group or none. Press the group's key (`1`), then hold the left mouse button to cut. The beam leads loose chunks into the hopper and the bins fill. Lasers overheat and wait
for power as a block ship's do; the action group strip shows both. The scripted view `--fly-parts --open ore` flies
the Miner (`content/parts/miner.json`).

**Drones and scanners on part ships.** In the workshop, fit a drone bay between stack nodes (its top face is the
hatch: keep the 3 m above it clear) and the scanners on surfaces: gas scanner, asteroid scanner, and an asteroid
locator or an advanced one, never both. `.` launches the drones, `,` recalls them, `/` sends them for a loose
container, which they hand to a tractor beam, and `;` starts a drone scan of the targeted rock. `C`, `X` and `Y` are
the module scans, as on a ship of blocks. A sensor mast reaches 8 km (S) or 12 km (M) where the cockpit reaches 5 km.
The scripted view `--fly-parts --open drones` flies the Surveyor (`content/parts/surveyor.json`).

**Limits of part ships**

- The beam head stays fixed and the workshop has no tractor reach preview.
- Another player's loaded part ship can sit up to half a metre off between snapshots: only its owner is sent the load.
- The laser's head stays fixed. The two lasers of a mirrored pair take one group in the workshop.
- Another player's part ship is flown by its dry mass between snapshots: only its owner is sent its ore.
- An S drone bay keeps four drones, enough to scan a rock of about 20 m; a larger rock needs more bays or an M bay.
  The workshop shows no hatch clearance, scan range or sensor reach: a blocked hatch is found at launch.
- A bay moved or swapped in the workshop is a new bay and starts full; its drones that were out are lost.
- Not built: a sector scanner part and a passive sensor part (the cockpit charts). Only the hyperspace drive
  exists as a part.
- The escape drone and the work drone are ships of one part each (`escapeDrone`, `workDrone` in
  `content/parts/industrial.json`): they fly, jump and carry as they did, with the same push. The escape drone turns
  faster than before (about 90 to 155 degrees a second), has no lit glow, and is lost whole when its one part is.
  The workshop opens on it and warns of no engine or reactor it does not need. Older saved worlds are refused.
  A part is lost only when its hit points are gone: joints do not tear, and a wreck cannot be joined on again.
- Not built: keys for pitch and yaw with the computer off. Plumes show only where the ship is pushed along its own
  axes, so jets that only turn it show none. The Ship window lists its parts as "Blocks" and its volume as 0.
- A world saved before the Starter gains it when opened: its players keep the ships they had.
- A local game has the Skiff only in a scripted run (`--open part-fly` or `--fly-parts`, with `--capture` or `--bench`). A ship of
  parts of your own you can build in any game, from the drone.

Ships of blocks split into unowned wrecks when block loss disconnects shared faces (a ship of parts splits by its
tree, above). Wrecks retain HP, fuel and spin,
collide, split again, and survive saves. Cleanup is configurable; salvage and reclaiming fuel are not built.

Cargo racks are closed boxes with one open face (chosen like a bay's hatch: away from what the rack is set against), a framed,
lit rim with hazard stripes and rails inside; content-defined container sizes and shared deterministic packing. Containers
go in and out only through the open face, and are seen doing it: the beam brings one to the opening, it slides in to its
slot and its mag-locks light up; a repack slides containers to their new slots; a jettisoned one slides out to where it
floats free. The Cargo window's tiles say TRANSFERRING, POSITIONING or LOCKED meanwhile. No sounds yet.
Cargo payload mass affects flight and client prediction through the same shared simulation.
Own hull cargo is held by the server, saved, replicated and drawn; local debug loading is available in the editor.
Open the Cargo window (U), select a container and jettison it, in local or remote games.
Destroyed racks eject intact containers; wreck splits retain cargo. Free containers drift, collide, take damage,
and persist in saves. Middle-click a free container to see its size, resource, amount and HP.
Containers are drawn the same racked or loose: a dark chamfered body with orange corner caps and light strips, the size
in units ("16u"), and a plate in the resource's colour with its name, or its code (FE, CU, NI, TI, AG, AU, ICE, set in
`galaxy.json`) where the name does not fit, over hazard stripes; an empty one says EMPTY.
Put the cursor on one (hold `Shift` in flight; the command view and interface mode already show it) for a tooltip: resource,
kg and fill, size and u, HP and, for a loose one, who claims it and the pickup delay left. A rack's own hull blocks in front
of a stowed container do not hide it from the cursor yet.
Cleanup defaults to 60 unattended minutes (`containerLifetimeMinutes`, 0 means never).
Place a Tractor beam face mount from the editor's Hull tab. It automatically pulls nearby free containers into
racks it can see and fit them in. Every release waits 10 seconds before pickup; unclaimed cargo is open to anyone.
The Cargo window (`U` or the Cargo tab) shows the flown ship's hold on its CONTAINERS tab and lets you jettison containers (`Jettison` or `Jettison, keep claim`). Its ORE tab shows the ore bins; the window remembers the tab.
Six tractor qualities scale range, pull, maximum mass and power: Common starts at 40 m; Alien Tech reaches 100 m.
Power rises with load mass. The mount is a turret: an octagonal base, a yoke and a head with three glowing bars that
turns and tilts toward what its beam holds, and rests looking along the hull. One size only; tier badges are not built yet.
Editor lines show reachable racks; amber racks have no tractor access. Move the ship for blocked or distant cargo.
The energy tooltip lists TRACTORS. No pickup key or pickup by touch; no allow-list/block-list filter yet.

Drone bays (editor, Storage tab) are box blocks with one hatch: it faces away from the face the bay is placed on,
and the model shows it (frame, orange doors, a light). A Common bay keeps 4 drones, launches 2 at once and rebuilds
a lost one in 90 s; tiers are content, only Common is in the palette. `.` launches every drone inside; they leave through the hatch and hold station 14 m out in front of it. `,` calls
them home: they line up in front of the hatch, fly in and dock. A blocked hatch
(a block or a part of the ship in front of it) refuses a launch, and the chip says why. Drones are small real hulls
(drawn as the MD-7 utility drone, a model of their own: while a drone carries a container or an ore chunk, the tractor
array under its nose brightens and a beam, drawn as a ship's tractor beam is, runs from that array to the body)
flown by the server: they collide, can be destroyed (the bay rebuilds them) and use power. A player has at most 12
out. A jump calls them home; one still out when the ship leaves is lost. A saved world docks every drone.

Drones fetch loose containers, from up to 3 km away. Point at one with the pointer shown (`Shift`, `Tab`) or target it
(middle click) and press `/`, or click FETCH WITH DRONES on the target panel. Drones holding station go first, then
drones from the bays. Each Common drone carries 5 t; a heavier container takes two or more (at most 8), and they only
lift it together, faster the more they are. They bring it 10 m out in front of the ship's tractor beam and hand it over;
the beam stows it as it stows any container. The DRONES chip shows how many are fetching, and why a fetch is refused:
no tractor beam, no rack room, too heavy, too few drones, someone else's claim, already taken, out of range. Drones wait
out a container's pickup delay before lifting it. Losing a carrier, or the ship jumping, drops the container where it is.
When a fetch is over, delivered or not, its drones go back to holding station instead of docking, ready for the next
load; only `,`, a jump or losing the ship brings them in.

A click on the DRONES chip (pointer shown: `Shift` or `Tab`) opens the drone settings popup over it: a Launch / Recall
button (the same as `.` and `,`), the "Pick up cargo" checkbox, and how many drones are in, out and fetching, the
rebuild timer and the server's last answer. A click on the chip again, a click elsewhere or `Esc` closes it. With
"Pick up cargo" on, the ship's drones fetch loose containers on their own, one at a time, whenever one is in range and
in sensor sight, is yours to take (no one else's claim, pickup delay over) and is out of reach of your own tractor beam
(which takes it by itself). A container a fetch is refused for is left alone for 20 s. Recalling by hand holds it off
for 30 s, or until you launch again. The setting is per ship and is saved with the world. A second checkbox, "Pick up
ores", does the same for loose ore chunks: the drones carry a chunk to the tractor beam, which leads it into the ore
hopper. It needs a hopper, a bin with room for the whole chunk and a tractor beam; a chunk the beam reaches by itself
is left to the beam. There is no key to send drones for one chunk by hand.
A saved world keeps a carried container loose where it was. Not built: a ship without a tractor beam cannot be fetched
to, choosing the hold point in the interface, a drone panel, drone battery limits, charges (a later drone step),
and any avoidance: a drone flies straight to its place and may bump the ship it came from.


Drones scan asteroids. Target one and press `;` (or DRONE SCAN on the target panel). The server works out how many
drones the rock takes from its size, shape and line of sight (a 10 m rock: 4; a 100 m rock: 6), sends drones holding station
and drones from the bays to places spread around it, and says why when it cannot (not in sight, over 3 km away, too
few drones, rock too large). Drones fly around the rock, never through it. The chip and the panel show SCAN 2/4, then
READY; press the key or SCAN to run it (6 s). The scan gives the rock's true composition to 0.1 %, its veins and pockets,
and a hologram over the rock: veins in their ore's colour, ore pockets, unstable pockets in red and a heat map of where
rich ore lies near the surface (green) or an unstable pocket lies under it (red). `\` turns the hologram on or off. Results are yours, kept for your last 32 rocks and saved
with the world; the drones come home and are used again. Not built: giants (they need over a hundred drones), drone
power use for a scan, and checking places against other rocks or ships.

Rocks can be mined with a mining laser: a small turret mounted on a block's face (a base ring, a yoke and a head with
an octagonal barrel that turns and tilts to lie along its beam, and rests pointing straight out; its lens brightens
while it fires and reddens as it heats), in an action group (1 to 9 and 0)
chosen per part in the editor. The number keys turn groups on and off; while any group is on, the left mouse button
fires every group that is on at the view's centre, and with all off it turns the hull onto the view as before. A
laser reaches 60 m, turns at most 40° off its face, draws 6 MW while it fires, and cuts a groove 1 m wide into the
first rock its beam meets, seen by everyone who has the rock in view and saved with the world. A laser heats while
it fires: after 20 s it has overheated and shuts down until it has cooled to 30 %, about 10 s (figures per laser in
`blocks.json`: `heatSeconds`, `coolSeconds`, `unlockHeat`). Heat is per laser, so lasers in two groups can take
turns. The Prospector's two lasers take about 7 MW more than its generators spare, so its battery lasts about 35 s
of cutting, less while the tractor beams pull chunks. Lasers that run the battery empty shut off and wait: they fire
again once it has refilled to 20 % (`laserResumeBattery` in `content/blocks/blocks.json`), about 9 s on the
Prospector at rest, longer while its tractor beams draw. Laser heat and that wait are not saved: a loaded world's
lasers are cool and ready. What it cuts away
yields ore from the rock's interior; every 300 kg of one ore breaks off as a loose ore chunk that drifts and bounces
off rocks and ships. Each chunk in sensor cover wears a diamond in its ore's colour, fading with distance (chunks off
screen show as small arrows at the window's edge, with how many lie that way); a shown pointer over one shows its ore,
grade and kilograms, and the DRONES chip says "N CHUNKS NEAR" while any are within 500 m (figures in
`content/visuals/ore_chunks.json`). A chunk the ship cannot take says so: its diamond is dimmed, hollow and crossed
out, its tooltip says "BINS FULL", "NO BIN FOR <ORE>: BINS HOLD <ORES>" or "NO ORE BINS", and while chunks near the
ship are kept out the DRONES chip shows their count beside "BINS FULL", "OTHER ORE" or "NO BINS" in red. When the bins
first fill, or a near chunk's ore has no bin because the bins hold other ores, a notice says so once and opens the
Cargo window's ORE tab when clicked. The temporary debug scrape (`F10`, held in the pilot view, private local games only)
still exists. Not there: cracks, scraping ice shards, beams blocked by other ships, and the pointer
and exhaust marks following a groove.

Ore is collected into ore bins through an ore hopper. A bin is a box block of any size (2,400 kg of raw ore a cubic
metre) that holds one ore at a time, with the grade of everything put in it, weighted by mass; an empty bin takes
any ore, and a lost bin loses what it held. A hopper is a box block with one intake face, chosen when it is placed
like a drone bay's hatch. A tractor beam that sees the intake takes loose chunks by itself, after any loose
container: it leads a chunk to a point outside the intake and then in, and the chunk's kilograms go into a bin of
that ore, else an empty one. A chunk is taken only when the bins have room for all of it, so a full ship stops
pulling. Ore in the bins weighs the ship down. The Ship window (`I`) lists each bin's ore, grade and kilograms
under ORE, and the Cargo window's ORE tab (`U`) shows a totals row per ore (kilograms, grade weighted by mass, bins used of all
bins) and a tile per bin in the ore's colour with a fill bar; an empty bin reads EMPTY. Bins are saved with the world, and an edit or repair keeps the ore where
its bins remain. Drones do not haul ore chunks (switched off, `oreFetch` in `content/blocks/drones.json`); tractor beams take them into the hopper. Not there: selling, moving or dumping ore and a preview in the editor of ore an
edit would dump. A rock holds at most 2,048 scrapes and a world 65,536
(`content/rules/rock_edits.json`); laser and chunk figures are in `content/rules/mining.json` and `blocks.json`. See
[drones and mining](docs/roadmap/drones-mining.md).

Propulsion burns fuel and is directional: engines, hot thrusters and cold gas thrusters each push the opposite way
to the way they face, and burn bipropellant, hydrazine and nitrogen from tank blocks. Engines are blocks of any
size; thrusters are small parts mounted on the faces of blocks, several to a face, that fill no cell and point out
of the face they sit on. A thruster is lost with the block it sits on; it has no hit points of its own and is left
out of collisions. A part with no fuel of its
kind gives no thrust. Ion parts (an ion drive block and ion thrusters) are the exception: they burn no fuel and push
on power alone, weakly and at a high draw, so only light craft gain from them; with no power they give nothing. The
escape drone is all ion and has no tanks, so fuel can never strand it. Fuel is spent by the shared flight code, predicted by the client and saved with the world.
Fuel is kept tank by tank: thrust draws from every tank of its fuel in proportion to what each holds, and a tank
that is destroyed loses what it held. Nothing refuels a ship yet: only a first spawn starts with full tanks. An edit
keeps the fuel of every tank that is still there and a new tank starts empty; a repair restores blocks, not fuel,
so a tank it builds again is empty; a ship built new from the drone starts empty. A design has at most 255 tanks. Engines and both
thruster kinds have low-poly models of their own: an engine fills its block flush (a square bolted mount plate, a ring collar
with orange bands and a cyan light on each side, and an eight-sided bell whose cyan-lit throat glows brighter with thrust; the
bell does not gimbal), a hot thruster is a pod on a faceted plate,
and a cold gas thruster is an array: a stepped grey plate with orange corner caps and a cyan slot in each side, carrying
one, two by two or three by three short flared nozzle cups, whichever size it was placed in. Thrust, fuel burn, power
draw and mass follow the nozzle count (25 kN a nozzle; the two by two array is what the old single thruster was). The cyan
bands on its cups brighten while it fires. Models show in flight and in the ship editor (placed parts and mounts, and the ghost). They show what they fire: an engine ignites with a few sparks and
opens a wide, soft, blue-violet vacuum plume, a hot thruster a small one with an orange core, every nozzle of a cold gas array a
faint, streaked cone of expanding gas lit by the star that bursts as its valve opens and clears when it closes, and an
ion part (a flat grid in a short ring) a faint, steady blue-violet glow with a thin straight beam; boost makes plumes longer and
brighter without burning out to white, for every hull in view. Tanks have low-poly models too: an open frame of beams
round painted round vessels (a sphere in a cube, a capsule in a longer block, capsules side by side in a slab; never an
oval), held by clamp bands and struts, with a pipe stub toward the way the tank faces. Nitrogen is pale with a blue stripe,
hydrazine yellow with a dark one, bipropellant orange with a white one. The pilot console shows each fuel's amount and flow.
With `Shift` held, each fuel's cell of the fuel row has its own tooltip (stored, burn, minutes left, its tanks and how
many are lost), and a click on it calls that fuel's tanks out on the hull: each tank block outlined in the fuel's
colour, a label with what it holds (`BIPROP 340 / 1000 KG`, a lost one `LOST` in red) and a thin line to it. More than
eight tanks share labels by where they sit (`4 TANKS · 1200 KG`). The callout stays open after `Shift` is let go and
in the command view; the same fuel again, or `Esc`, closes it, another fuel switches.
Not there: thruster torque, fuel transfer between tanks, refineries and stations. The figures are a first balance. See
[propulsion](docs/roadmap/propulsion.md).

Scanning modules have a non-visual backend: four Common Mk I face-mounted scanners (a small part on a block face, like a thruster), gas composition, targeted asteroid analysis, bounded locator pulses (a basic locator and an advanced one that filters by diameter and ore), and personal saved observations. The interface is wired: a **Module** tab in the ship editor, keys and chips for the three scanners, the asteroid analysis on the target panel, the **Gas** window and the locator's vision over the flight and command views (see *Ship modules* below). No ship in the shipped fleet carries a module: build one in the editor. Mining, upgrades and sharing knowledge are not there. See [module contract](docs/roadmap/modules.md).

New ships from a drone: server/session creation, remote editor grant, persistence, the New ship dialog and its keys are implemented. Closing the editor of a ship just built puts you in control of it.

Exploration has a server/client backend: personal saved charts, manual scan intent, owned-ship sensors and dynamic visibility filtering.
The galaxy map shows it: fog over uncharted space, charted sectors, live sensor coverage, lost contacts, a sector card
with the scan control, layer navigation and a tilted view. The card and the course menus show a jump's distance
against the drive's range and a blind jump's risk. Seed secrecy remains unfinished. The map's galaxy edge is drawn, not enforced.
See [exploration contract](docs/hosting.md#exploration-foundation-protocol-37) for the map API and disclosure limits.

Each sector has a 6% chance to propose a gas cloud. Separation removes some candidates.
Ordinary clouds span 64–90 km and huge clouds 90–120.2 km, capped at one sector width.
At the default 80 km this gives 64–80 km and 80 km respectively.
Clouds can cross sector borders and hold asteroids. Generation 11 requires new worlds.

Gas clouds are lopsided and self-shadowed, with billowy edges and wisps. They are seen from up to five sectors away, at three levels of detail that hand over without a step. All default clouds show extra strands close up. Settings, Video, has a **Gas cloud quality** choice kept per client (`settings.json`, `GasQuality`) and applied at once: Low marches a sixteenth of the pixels with fewer steps and less fine noise at a distance, Medium (the default) a quarter, High every pixel, Ultra every pixel with half as many steps again. Inside a cloud at 5096x1390 on an RTX 5070 Ti, Low and Medium reach 144 FPS (about 340 and 210 FPS); High (about 80 to 95) and Ultra (about 55 to 65) do not, and are for stronger setups or smaller windows. The figures per preset are in `content/visuals/gas.json` (`quality`). Visual acceptance is pending. See [gas clouds](docs/gas-clouds.md).

Explicit private local claims have a nonvisual API backed by account-service tickets and an exact durable save commit. No player-facing claim UI exists; remote saved-world admission remains missing. Linked local owners still play offline. Save layout 3 refuses older layouts without migration.

In-game tips: the first time the map, the command view or the ship editor opens, or a shield goes down or the
battery runs low, a small panel explains it. Several at once stack with a counter and Next; Close shows the tip again
next time, "Don't show this again" hides it on this client, and Settings, Tips, **Reset tips** shows all again and puts panels back in place.
Drag a tip by its title bar (hold Shift in flight) and the next tip at that spot appears where you left it.
Settings, Tips and panels, **Reset panel positions** (or `L` on the map) puts the galaxy map's panels back too.
Tips are data in `content/visuals/tips.json`. Every press of `B` in the escape drone opens the New ship dialog and
brings up the "edit the drone with Ctrl+B" tip beside it, unless you hid that tip.

Notices: small, muted messages stack at the top right (newest on top, four at a time, more wait their turn) for
things like a finished module scan, a scan with no power, a charted sector or a ship you built. Each fades after
about six seconds; the pointer over one holds it, its X closes it, and a click on one with an action (gas results:
the Gas window; a charted sector: Charts) runs it. Kinds, words, colours and durations are data in
`content/visuals/notices.json`. Not there yet: a notice with a number or name in it (credits, ship names).

Chat, the player roster and parties work end to end: the server decides, the client shows them.

- **Navigation bar** along the top. In a game: Fleet (command view; press it again for the pilot view), Map,
  Charts, Cargo, Player, Social and Settings. Out of a game: Play (main menu), Social (Friends) and
  Settings. At the right, your Discord display name; signed out, Sign in with Discord. An amber dot on Social
  means a friend request or a party invitation is waiting. No tab starts or leaves a game. Charts, Cargo,
  Player and Social open their window in interface mode.
- **Interface mode** (`Tab`): the pointer is freed and stays free, and every window that is open and not
  pinned appears. `Tab` or `Esc` ends it: unpinned windows hide, the pointer is captured again. While it is on,
  flight keys are off (as with the old social workspace) and a click never reaches the world. Hold `Shift`
  instead to click a pinned window and keep flying.
- **Windows**: Social (a navigator and separate windows for Friends, Party, Players, Chat and a card for one
  account or player), Charts, Cargo and Player. Drag a window by its title bar, close it with its X; its
  pin keeps it on screen outside interface mode. Which windows are open and pinned, and where they are, are
  saved per client (`settings.json`, `Windows`) and kept on screen when the window or scale changes.
- **Pinned windows** stay over the view after interface mode ends. In flight they take nothing: W, Space and
  the mouse still fly. Hold `Shift` to drag or click one. `Esc` never closes a pinned window; its X does.
- **Charts** (`G`): every chart you own, with its name, coordinates and layer, distance, star, fields, gas
  (normal, cold or lightning) and how long ago it was surveyed. It is your knowledge: no ship or station holds it.
  Sort by nearest, newest or name (the same button turns it round), filter by name. *Show on map* opens the
  galaxy map centred on the sector with its card pinned; *Plot jump* plots a course for the ship you fly (or,
  with ships selected, orders them) through the same plan the course menus use. The title shows how many of the
  limit you hold.
- **Cargo** (`U`): the flown ship's hold as a grid of size-stepped, resource-coloured container tiles with
  used/total volume and mass, container details (size, resource, mass, fill %, HP, rack) and **Jettison** /
  **Jettison, keep claim** controls. **Player** (`J`) is a placeholder ("Coming soon").
- **Players** (`P`): everyone on this server and who left this session, with Invite and a pending
  invitation's Accept and Decline. These are session names, not accounts. **Party** (`O`): your party, Remove
  for the leader, Leave Party.
- **Chat** (`Enter`): everyone or party channel, the last 64 lines, typed lines checked before sending.
- **Party list** at the top left: each other member's name, ship, shield, hull and sector. In a short window
  or at a large interface scale it shrinks to one-line rows with a count of the rest. Recent chat lines show
  at the bottom left for a few seconds while the chat window is not on screen. The left column narrows at a
  large interface scale so the middle of the view stays clear.
- **Friends** (Social, or the account name in the bar): sign in with Discord in your browser, then add friends
  by their 16-character friend code, search your lists, answer requests and remove friends. A name opens its
  card. The list belongs to your account and lasts across games and restarts. It needs the account service
  beside the listing server ([accounts](docs/accounts.md)); with `--listing off` there are no accounts.
- **Not there:** whether a friend is online or in a game, avatars, direct messages, joining a friend, blocking,
  voice or video calls, player information (the Player window is a placeholder).
- **Sign-in for playing with others.** Join Server and hosting an unlisted or public game ask for a Discord
  sign-in first, on the same screen; a private game never does, offline included. Servers do not check the
  account yet: in a game, names and ids are still the session's, not verified accounts.
- **Text:** names, chat and server names show Latin and Japanese (kana, kanji, CJK punctuation; bundled Noto
  Sans JP). Other characters the fonts lack show a fallback glyph (`?` in the main font); no emoji.

Not there yet: whether a friend is online or on your server, adding a friend from the player list, factions and
alliances. The sign-in lasts while the game runs; after a restart, sign in again. Names and player ids in a game
last only for the session, and presence covers only the server you are on.

Stage 1 of blocks at scale exists in tooling and tests: versioned boxes, content limits and size rules,
with seeded 4,096-block and 150,000-block fixtures. Its solid-box evaluation and running sums are how every
hull's figures are now worked out. Stage 2 supports mixed-size designs of hundreds of boxes through loading,
network transfer, collision and drawing. Shared resource budgets replace the old 64-block restriction.
See [docs/blocks-at-scale.md](docs/blocks-at-scale.md#final-admission-evidence-and-limits) for current limits,
measurements and the remaining stages.

**New ships from the drone.** In the escape drone, `B` opens a **New ship** dialog: choose Blocks or Parts, type a
name (1 to 32 characters, different from your other ships; the field checks it as you type), then `Enter` or Build
ship. For Parts see "Build a ship of parts and fly it" above. For Blocks the
server places a one-block ship just ahead of the drone and the ship editor opens on it. When you close that editor
you are put in control of the new ship, the way `T` takes control of a target (the drone is removed): Apply rebuilds
the ship from your design and you fly the result; Cancel, `Esc` or `B` leaves the ship as a single block and you fly
that (with changes in the draft, each of those asks "Discard changes?" first; see below). If the switch cannot be made (the ship is gone or in another sector) the editor's notice says why and you stay
in the drone. Editing an ordinary ship, or the drone with `Ctrl`+`B`, never moves you.
If the server refuses (name already used, ship limit, no clear space ahead, full design catalogue, ...) the dialog
says why and you can try another name. Cancel is off while the server is working. `Ctrl`+`B` in the drone edits the
drone itself.

**Ship editor (second slice).** In a ship, `B` asks the server to edit the ship you fly; it opens only when the server says
yes (no damage for 30 seconds, no jump ordered or running). The world keeps running around you and other players
are never blocked. The editor works in space, around your ship:

- Leaving with changes asks first. `B`, `Esc` and the Cancel button, and Leave Session or Quit in the in-game menu while
  an edit is open, show **Discard changes?** with **Discard** and **Keep editing** when the draft differs from the ship
  as it is. `Enter`, `Esc` and `B` all choose Keep editing. With no changes (or every change undone) they leave at once.
  An edit the server ends is not asked about. Closing the window (its close button, or Alt+F4) asks the same, and only
  Discard quits.
- The part list has a search at the top and a rail of icon buttons down its left side, one per category: All, Hull,
  Power, Thrust, Tanks, Shield, Jump and Sensors. Hover an icon for its name and what is in it. It lists only parts that
  fit the craft: editing a ship shows no drone parts, editing the drone shows only drone parts (a category with none is
  not shown), and the search obeys the same rule. The fuel tanks are one **Tank** card; the details panel beside the
  ship has a button per fuel the craft has a tank for (the choice is kept for the next tank). A part of the other kind is also
  refused if placed some other way. Each card shows the part's figures at the size parts are placed at (whole cells on X, Y, Z).
- Click a card, then click a block face; or drag the card onto the ship. The ghost shows green where the part
  fits and red with the reason where it does not. Let go over a panel, or press `Esc`, and nothing changes.
- Size the part before placing it: hold `S` with its ghost on a face. The ghost holds still; the face of the
  ghost under the pointer is highlighted, with an arrow along the axis it moves on and the size on X, Y and Z
  beside the pointer. Left-drag that face: it moves out or in by whole cells, 1 to the largest box side, and the
  opposite face stays where it is. The pointer is followed along the face's axis as it shows on screen; a face
  pointing nearly straight at the camera is dragged up (grow) and down instead. A wedge's slant moves the box
  side it stands for, and the wedge stays the same wedge. Let go of the button or `S`: nothing is placed; the
  size and place stay, and a new click while the pointer is still or on the ghost places it there. `Esc` puts
  back the size and place from before `S`. The right button still orbits while `S` is held.
- Turn the part before placing it: `R` with its ghost on a face shows three rings around the ghost, about the
  grid's x (red), y (green) and z (blue). Left-drag a ring round: the ghost follows the pointer, and the part itself turns
  in exact quarter turns (90 degrees) as the drag passes each half way. Let go, and the ghost glides onto the
  quarter turn; nothing else happens. The wheel over a ring turns a quarter either way; a click on it a quarter
  forward, `Shift`+click back. The x and y rings alone reach all twelve wedge orientations; z saves the detour. Each turn glides over
  `turnSeconds` in `content/visuals/editor.json`; the glide is only drawn, the part placed is always the quarter
  turn. The right button orbits the camera without ending the turn. Every turn counts at once; nothing confirms
  it. A click on the ghost places it as it is drawn and ends the turn. `R` again, or a left or middle click
  anywhere else (the sidebar included), ends the turn and keeps it, without placing: the ghost then follows the
  pointer as usual, so the next click places. `Esc`, or choosing another part, shape or the select tool, puts
  back the shape and size from before `R`.
- A ship takes FTL drives of one kind: several hyperspace drives, say, but not a hyperspace drive and a rift
  cutter. The editor refuses a part of another kind at once, and the server and the design files refuse such a
  design.
- The middle button selects a block, also while placing; `Shift` adds or removes one; a middle drag still pans.
  Every selected block is outlined blue. A middle click on empty space clears the selection.
- Box select: with the **Select blocks** tool, drag the left button over empty space or over blocks (not from a
  selected block, which moves the selection) and every block whose centre falls inside the rectangle is selected,
  hidden ones behind other blocks too. While placing, hold `Ctrl` for the same drag; a plain drag still does
  nothing. A plain drag replaces the selection, `Shift` adds, `Alt` removes (the rectangle is red). Only blocks are
  box selected: mounted parts keep their own selection (middle click) and a box clears them. `Shift`+left click
  with the select tool adds or removes one block. `Ctrl+A` selects every block; `Ctrl+Shift+A` (or a double click
  on a block with the select tool) selects every block of that block's type, which is how to select the tanks
  of one kind before **Merge**. Selecting is not an undo step.
- Drag a selected block with the left button to move the whole selection onto another face. `Ctrl+C` and
  `Ctrl+V` copy and paste it; `Delete` deletes it; **Merge** joins blocks of one type that fill a box exactly,
  and shows how the figures change. Each is one step to undo. Undo and redo clear the selection.
- Right-click a placed block or a mounted part (a click without moving; a right drag still orbits) for its menu.
  A click while placing also leaves placing. If the block is in the selection the menu acts on the whole selection,
  otherwise the block becomes the selection first. Rows: **Resize** (`S`), **Copy**, **Merge** (two or more blocks),
  **Select same type**, **Delete**; for tanks also **Fuel** and **Split**. A row that cannot apply stays and says why.
  `Esc`, or a click anywhere else, closes it. A mounted part's menu has Select same type and Delete only.
  - **Fuel** lists the fuels this craft has a tank for (a ship: bipropellant, hydrazine, nitrogen; the drone: its
    own bipropellant and nitrogen tanks), the current one checked. Choosing one turns every selected tank into that
    fuel's tank, with the same place, size and facing. One undo step.
  - **Split** lists the axes along which a selected tank is over one cell long ("Along X (3 pieces)") and cuts each
    selected tank into one-cell-thick tanks of the same type. Mounted parts stay on the piece they sit on where they
    still fit; one that would span a cut is removed. One undo step.
  - A changed or split tank starts empty when the edit is applied (fuel carries over only for the same type, shape
    and cells). Fuel, Split and Resize are not mirrored.
- Resize a placed block: with exactly one block selected and no ghost to size, hold `S` and left-drag a face of it
  (the face under the pointer is highlighted, as for a ghost): the face moves by whole cells, 1 to the type's
  largest side, the opposite face stays, and it stops at the last size that fits, never overlapping. Let go of `S`
  to keep it; `Esc` while held puts the block back. The whole drag is one undo step. The menu's **Resize** starts
  the same gesture without `S`: it ends when the drag is let go, with `Enter`, or on a click away from the block;
  `Esc` puts it back. With several blocks selected `S` does nothing; a mounted part is never sized.
- `F` (the Follow key) turns the camera to the selection, or to the whole draft with nothing selected, keeping
  its angle. The camera's range grows with the draft.
- The draft is the ship's full blueprint: blocks the ship lost are in it, outlined red, and the panel shows hull
  points now against built. A damaged ship (lost blocks or hull points; a shield that is down does not count) is
  repaired first: the editor opens on it to look, select and **Repair**, and nothing can be changed or applied
  until it is whole. The server refuses a design for a damaged hull too. **Repair** rebuilds the ship as built,
  for free. Changes kept from before the damage hold it back until **Discard changes** throws them away.
- Fuel carries over tank by tank: applying a change keeps what each tank holds as long as the tank stays where it
  is (a new, moved or resized tank starts empty), and a repair leaves the tanks as they are, building a lost tank
  again empty. A ship built new from the drone starts with empty
  tanks. Nothing refuels a ship yet.
- The right panel shows the checked figures, with braking, sideways and vertical acceleration and the room in each
  kind of tank. Low power, no battery for the shield, low or no forward acceleration, a direction with no part
  pushing that way, thrust parts with no tank of their fuel, low top speed and slow turning show in red with the
  reason. These warnings never stop Apply.
  Figures of an older version are labelled as such. Thresholds are in `content/visuals/editor.json`.
- The shield shape's complexity is shown against its limit. Over the limit the draft cannot be applied, and the
  panel says why.
- Apply sends the design, shows its progress, and the server rebuilds the ship; you fly the new design at once.
- Damage, a jump or leaving the ship closes the edit and says why; your changes are kept for the next `B`
  on the same hull and design, including after block loss. `B`, `Esc` or Cancel throws the draft away.

- **Facing.** Every block faces one of six ways, and turns with `R` like its shape and size. An engine pushes the
  ship the opposite way to its facing: its ghost, and a selected one, show the side the nozzle is on in orange with
  a line out of it, and the part list says which way it pushes (FACES BACK: PUSHES FORWARD). A new part faces back.
  Engines and tanks take any size. Engines and thrusters are under **Thrust**, tanks under **Tanks**.
- **Thrusters mount on faces.** With a cold gas or hot thruster chosen, the ghost is only the thruster, on the
  face under the pointer, snapped to tenths of a cell, with a line the way it points: out of that face. A click
  mounts it; four fit a one-cell face. It has no turn, so `R` does nothing for it, and only a cold gas array has a
  size. A middle
  click selects it, Delete removes it, and copying it picks it as the part to place. It belongs to its block: a
  moved block takes its thrusters along, a deleted one takes them with it in the same undo step, and a block put
  where a thruster stands removes that thruster in the same step. A turned block drops its thrusters.
- **A cold gas array has three sizes:** 1 x 1, 2 x 2 or 3 x 3 nozzles (0.2, 0.4 or 0.6 of a cell wide). While placing,
  choose with the **ARRAY SIZE** buttons in the details panel or step with `S`; the ghost, the part card's figures and
  the footprint follow. A placed one is resized with the same buttons when selected, or with **Size** in its
  right-click menu: it keeps its middle, is one undo step, and a size with no room on the face is off. Older designs
  load every cold gas thruster as a 2 x 2 array, so they fly as they did. The Prospector carries only 2 x 2 arrays.

- **Wedges.** Part shape Box or Wedge sits under the part list, with the size, the shape and the sizing and
  turning keys. A wedge fills half its box, with half the box's figures; the part cards show them. A selected
  block turns with its own Turn X/Y/Z, keeping
  its low corner; a turn that would overlap is refused. Copy, paste, move and undo keep each block's shape.
  Merge joins boxes only. A part placed on a slope snaps against the wedge's box, on the larger box side.
  Tanks, cargo racks, the sensor and the sector scanner are never slanted (a module scanner is a face mount, not a block): with one chosen the Wedge button is off ("NEVER SLANTED: NO WEDGE"),
  it is placed and turned as a box, and a design file or a received design with a slanted one is refused.

- **Snap step.** Three buttons under the mirror boxes, **1**, **1/2** and **1/4** of a cell, or `H` to step through
  them. It is the step a placed, pasted or moved block snaps to across the face it is laid against, so with **1/2** an
  engine can sit half a cell over and centre on a side two cells wide, or across two blocks standing side by side.
  Steps are counted from the corner of the block under the pointer: at **1** a part lines up with that block even
  when the block itself sits between cells. Only the place changes; a block's size stays whole cells. The details
  panel shows a selected block's place ("AT 0.5 1 -6"). A client preference, never sent. Everything works on a block
  between cells: touching, overlap, mounts, racks, bays, hoppers, mirror, the shield, collision and damage.
- **Mirror.** Three checkboxes under the part list, X, Y and Z, in any mix (all three: up to eight copies). The planes
  pass through the centre of the draft's core, drawn faintly while on. Placing a block or a mounted part, and
  deleting, act on the mirrored copies too: a thrust part's facing and a wedge's slant are mirrored, a mount goes on
  the mirrored block, face and place. The ghost shows every copy, green or red. One action is one undo step. A copy with
  no room is left out and a notice counts them; a copy on a plane is not doubled. A client preference, never sent.
  Painting does not exist yet, so nothing mirrors it; copy, paste and move are not mirrored.

**Not there in the editor:** other shapes, stock or custom meshes,
dragging a face of a placed block with the mouse (its resize is numeric), saved designs, renaming or recolouring a ship,
a block size that is part of a cell (only a block's place snaps to 1/2 or 1/4), a snap step for mounted parts (they keep their tenths of a cell). Ships stay at
the current limits of a few hundred boxes. A server's design catalogue only grows, so it can fill up until it
restarts; the editor then says so. The editor has not been checked on screen by a person yet.

Milestone 1 (skeleton) is complete. On top of it, the first slice of the world is in:

- **Sectors.** The galaxy is a grid of 20–160 km cells (80 km by default) generated from the server's seed: name, star, character and
  contents. Nothing is stored or sent, and nothing stops at a sector's edge. The client keeps the sectors around
  the camera generated on worker threads.
- **World generation.** Space is filled by a list of modules named in `content/galaxy/galaxy.json`, each
  drawing from its own random streams: asteroid fields and gas clouds. Both are things in world space: a field or
  a cloud is centred anywhere in a sector and lies across its walls without a seam, and every sector is still
  generated alone. The same seed gives the same world to the last bit on every machine. See
  [world generation](docs/world-generation.md).
- **The sky.** The sky is the generated galaxy seen from where you are, not a painting. The band of light is the
  galaxy's own disc and arms gathered along every line of sight, with a dust lane along it: wide and bright inside
  an arm, thin and dim between arms, warm toward the core, a glowing floor from above the disc, and at the rim on
  one side only. It is shown as an eye adapted to it would see it: the band reads from inside with dark sky beside it,
  and from far above the disc the spiral arms read with dark between them. The points are the stars of the sectors
  around you, each inside its own sector in its class's colour, so a star lies in the sector the map shows that way;
  they are drawn by magnitude, so faint ones are still points and the brightest few are larger with a glow; they
  shift as you fly and stream past in a jump. It
  is baked on worker threads into a small cube map, in slices of a few milliseconds so nothing else waits for it,
  and baked again every half sector flown, cross-fading; a jump bakes once, for where it ends, and that sky is there
  when the tunnel opens. A frame only reads it. Not there: a taller glow round the core than the disc has, stars as places, planets, and a
  sector's own star as a point (inside its sector it is the sun, as before). Figures in
  `content/visuals/sky.json`.
- **Sector character.** Every sector has a richness, from barren to very rich, and a set of resources that can
  occur there. Rich and poor space come in regions. Some sectors have every resource, some none, most a few; the
  sector panel shows both; the map card never shows resources or shares, as no mineral scan exists yet. The sector panel is closed by default: `F2` shows it.
  There is no closed-state hint or reserved row.
- **Asteroid fields.** Thin scatters, clusters, dense belts and great fields, tens of kilometres long at most,
  wherever they fall: a sector holds parts of none, one or several, up to 20,480 asteroids. Density follows
  noise in world space, from almost empty to full, and a field fades out toward its edge. Some gas clouds hold
  asteroids too. The map's counts are estimates; crowded placements are omitted. The default size table runs
  from pebbles 12 m across to giants 12 km across, limited by field fit; most are tiny and a giant is rare. The
  middle of every sector, where ships arrive, is kept clear.
- **Rogue giants.** About one sector in 60 near home holds a lone asteroid 10–12 km across, far from fields
  and gas. Chart the sector to see its diameter on the map card. Scan the rock to see what makes up its
  65–70% ore. Try sector `-21,0,10` with the default seed.
- **Hulls from blocks.** A hull is a list of typed blocks (engine, fuel tanks, gyro, generator, battery, shield
  emitter, cargo, quarters, plating), each facing one of six ways, and of hot and cold gas thrusters mounted on
  their faces. Mass, moments of
  inertia, acceleration in each direction, turn rates, top speed, hull and shield points, tank room and the power
  budget are all computed from them and shown on the ship's data sheet.
- **Flight.** A ship of blocks such as the Prospector flies with inertia: thrust on all three axes, roll, dampeners, and a boost that heats
  up and locks out. Each direction is pushed by the parts that face away from it: two engines and four hot thrusters
  face back and push forward; cold gas thrusters push every other way, and the ion drive in the nose and two ion
  thrusters brake on power alone. It accelerates at about 12.1 m/s², brakes at 9.3 and strafes at 6.5. Thrust burns fuel, boost four and a half times as much, and the dampeners burn it while they brake;
  with a tank dry its parts give nothing, and with every tank dry the hull drifts and can still turn. The shipped
  ship carries about 83 minutes of full engine thrust (34 boosting whenever the drive allows). The drone is electric: its ion drive holds full forward thrust on
  its two generators, while pushing sideways too, or the shield recharging, runs its battery down in tens of seconds and
  boost empties it in about three. Once moving, the pilot view marks the direction of travel
  (prograde: a circle with three ticks) and its opposite (retrograde: a circle with a cross), where to point the
  engine to stop; Settings, Steering turns both off. Thrust, boost and shield recharge also draw
  power; the generator refills the battery with the
  surplus. Boost needs the battery above 5% to start (`boostEnergyFloor` in `content/blocks/blocks.json`), runs
  until the battery is empty, then waits for the battery to pass 5% again; a hull without a battery cannot
  boost. The pilot console at the bottom shows shield and hull on the left, energy and boost heat on the right
  and speed with its unit in a hexagon between them, as slanted segmented bars. The energy bar marks the 5%. Under the
  energy figure the console shows the live power flow in MW with an arrow: what the generators make less everything
  drawn (idle, thrust and boost, shield recharge or restart, the jump drive). It reads out even while a full battery
  turns the surplus away, so a shield recharging off spare power is visible. A strip under the bar draws that flow,
  with a muted blue mark for the shield's share. The heat bar turns from cyan to red and says
  when boost is overheated (with the mark where it unlocks) or out of energy. Inside a cold gas cloud boost heats
  slower and cools faster, and the tooltip shows the rates that apply there. The boost heat row also says
  whether the dampeners are on; off is amber. With `Shift` held in the pilot view, the bar under the cursor is
  lit and its live figures show above the console: shield charge, recharge rate, delay after damage, draw and
  restart rule; hull points, mass and safe impact speed; stored energy, the battery's own rate, generation, each draw (idle, thrust or boost, shield
  recharge or restart, jump drive), net flow and boost floor; heat, heating and cooling rates, boost draw and why boost is unavailable. A window covering a bar keeps
  it from the cursor. Heads-up panels share the unit list's look: a muted dark panel, a
  thin quiet border and a small tick in the colour of their state. Nothing glows.
- **Collisions and damage.** Hulls collide block by block against each asteroid's real surface, and block
  against block with each other. An impact bounces and turns the hull; damage grows with the square of the speed
  over a safe limit and lands on the blocks that touched, after the shield. A block at zero is gone, and the hull
  flies on what is left. Losing the core destroys the hull; its pilot gets out in a drone.
- **Shields break and restart.** A shield that pays out everything it had breaks and goes offline. Offline it
  takes no hits, even with charge in it: every hit lands on the blocks. After 8 s without damaging hits it
  charges back at its normal rate on 4.5 times its normal power, and comes online only at 25% of its capacity
  (`shieldRestartFraction` and `shieldRestartPowerMultiplier` in `content/blocks/blocks.json`). Online it tops up
  using energy proportional to points restored. FTL and propulsion take priority; insufficient energy slows or
  stops recovery. The world recharge multiplier changes speed and power together, keeping MJ/point fixed.
  The console says `OFFLINE` in red, dims the charge being rebuilt, marks the restart point on the bar
  (the hull's own `shieldRestartFraction`) and how far the charge is towards it (`RESTART 60 %`: 60% of the way). No
  countdown is shown: the delay after the last hit is not published. Target and fleet gauges dim too,
  and the party list shows a broken shield as empty. Snapshots carry the offline state and the newest shield contact
  (where, how hard, how long ago), so every client agrees on both.
- **Shield looks.** Every hull with a shield shows a faint, neutral translucent shell a margin off its blocks: the
  blocks grown round, with gaps of about a block bridged, slopes followed, and the same shell however the shape
  is split into blocks (`shieldRoundness` and `shieldBlend` in `content/blocks/blocks.json`, shared). A damaged hull's
  shell is built on a worker from the blocks it still has; until then, or if it would not fit, it keeps the shell
  it had or its intact one, so heavy damage can keep the original outline. A design whose intact shell does not fit
  is refused before Apply: some four hundred or more separate parts need more than the room. It shimmers and bends what is
  behind it by a few pixels, most at its rim. A contact lights a tangent patch along the touching side and paired fading ripples
  whose brightness follows impact energy (a tap is faint), on the pilot's hull and everyone else's, aged from the server event (old hits never
  restart on joining). Another hull's exhaust stops at the shield and makes a bright, soft splash where its axis enters;
  ion exhaust is fainter violet. Own exhaust never lights or clips against the own shield. On nearby fine-detail rocks, hot exhaust raises dust and leaves a glowing mark that cools to scorch; cold gas raises dust only, and ion exhaust makes a faint surface shimmer. This is visual only, with no heat or damage.
  Below 80% charge it shifts gradually from neutral through amber, visible by half charge,
  then towards red near empty, with slow waves; a break, or the loss of the last emitter, collapses it red and it is
  gone until the simulation brings it back online, when it fades in. While it comes back and while its charge
  keeps rising it shivers gently: the whole shell squashes and stretches very slightly and faint bands drift across
  it (`recoveryWobble`, `recoveryHz`, and `recoveryShimmer` for the bands' light and bend), settling
  once the charge is full or stops rising (a delay, no energy). Charging is read from the charge rising twice
  running, so a correction that raises it can read as charging too. Collapses and fade-ins are timed from when
  the server says the change happened: a remote one waits for the hull as drawn, an old one is not replayed.
  Light taps also show feedback without changing damage, charge or recharge delay. The minimum closing speed
  is `shieldContactSpeed` in `content/blocks/blocks.json`; offline and bypassed shields show no contact.
  Durations, colours, ripple speed and width, the wavering threshold, the bend, the rounding and the shiver are in
  `content/visuals/shields.json`. In the pilot's own hyperspace tunnel their shield's glow and ripples stay all
  round the hull; its bend of the old world fades as the tunnel covers it, so at full cover only its light shows.
  Not checked on a GPU yet: how it looks, its cost per frame, Vulkan validation.
- **Ramming.** Two hulls that meet share the impulse by mass and inertia and both take the same damage, which
  goes by the pair's reduced mass: about the lighter hull's when the other is far heavier. A drone bounces off a
  freighter and a freighter shoves a drone aside. Below the safe speed hulls only nudge each other and can rest
  in contact. A hull in a jump tunnel is not there to be hit, and
  one that has just come out does no damage and takes none. The client predicts the contact by stepping its own
  hull and the hulls near it with the server's code.
- **Asteroids with mass.** An impact pushes hull and asteroid by their share of the momentum, so a pod bounces off
  and a heavy ship shoves a boulder aside. A pushed asteroid drifts and settles. The server tells clients only
  when an asteroid is hit; its motion from then on is a formula, and new players are sent the displaced ones. The server is authoritative; the client predicts its own hull with the same
  flight code and reconciles against snapshots; other players' hulls are interpolated.
- **Faster-than-light.** A drive is a block. There are three kinds, each with its own look: hyperspace (the stars
  stretch into lines that stream back from the hull's nose and become a tunnel), wormhole (a sphere that bends
  the stars around it) and rift (an orange window torn into space). With a wormhole or a rift the pilot sees their
  hull fly into the opening, rides through the throat behind it and comes out of a second opening that closes
  behind them. Every effect is laid out around the hull's nose, and the view stays the pilot's through the whole
  jump, so looking around shows it from the side or from behind. Another hull's rift or wormhole sits in the world
  where that hull opened it, seen in perspective from wherever the viewer is, in front of or behind what is
  around it; the hull flies into it, cut off where it is through, and out of the one it arrives through.
  Another hull's hyperspace jump shows as light gathering ahead of its nose that it lunges into, drawn out, and
  that fades where it left; at the far end it streaks in from behind and settles. Markers and targeting follow
  a jumping hull where it is drawn, and targeting takes its shape as drawn: what is cut off at an opening cannot be
  targeted, what still shows can, and a drawn-out hull can along its whole length. Only faces on screen count:
  looking into an opening shows the hull hollow, with nothing drawn across the cut, and nothing there is a target. A hull between the ends of its
  jump cannot be targeted. The pilot plots a jump on the map or from the command view's right-click menu
  (**Plot jump**), which shows a NAV marker in the pilot view; aimed at it, the boost key starts the jump. Ships
  flown by the server jump as soon as they are ordered. A started jump is a standing order: the hull brakes and
  turns its nose to the destination, then calculates for 12 seconds while charging from the hull's power.
  Both must finish; jump charge speed affects charging only. A bigger ship needs more energy, and a weak or
  drained battery charges slower. Once ready, the hull is
  moving along the straight route at 40 km/s by default: duration is distance divided by speed.
  `ftlSpeedKmPerSecond` sets that speed for the world; there is no distance energy cost.
  Visible travelling ships have an FTL marker, destination line and fading trail; transit has no collision.
  The server requires at least 5 km and at most the live drive’s derived range (ten sectors, 800 km by default). Blind jumps through one sector width (80 km by default) are safe; farther ones risk
  proportional block damage, never below 10% intact hull HP. Personal destination charts remove blind risk.
  The map card, the map's course menu and the command view's right-click menu show the distance against the
  drive's range, charted or blind, and a blind jump's hit chance and damage, from the same function the server checks
  with; too close, too far or driveless is greyed out with the reason, and the server's refusal of a plot or a jump
  start shows for a few seconds. Once started, a jump
  is ended only by Halt (`H`, `Backspace`, `B` on a gamepad), before the drive fires, which loses the charge: boost
  (pressed, held, tapped or let go) and thrust do nothing to it. The client generates the destination while the
  drive charges.
- **World settings.** A world has settings, chosen when a server or a local game starts: collision damage,
  shields against collisions (full, weak, none), shield recharge, jump charge speed, hull strength, asteroid generation
  and how wispy gas clouds look. The
  server owns them and tells each client on joining; the client predicts by the server's figures, and the data
  sheet and the readouts show the numbers in force. The New game screen sets them for a local game; in a game,
  the menu's World Settings shows the ones in force. See [World settings](#world-settings).
- **Resources.** Asteroids carry iron, copper, nickel, titanium, silver or gold, or are bare rock. Which of them
  a sector has, and in what shares, is part of its character; the rarer ones grow more common toward the core, and
  a richer sector has ore in more of its rocks and at a better grade. An ore-bearing asteroid has one main ore and
  up to two others mixed in (nickel or titanium in iron, silver or gold in copper), only ones its sector has, and
  at least 30 % of every asteroid is rock. Nothing can be mined yet.
- **The starting ship.** Each player starts in one ship of parts, the Starter (`content/parts/starter.json`), and no
  other hull. It only flies: 9 XS parts in the sleek skin (a cockpit with a small reactor, battery and gyro built in, a
  drive unit that is tank and engine in one, a clip-on hyperspace drive and six thrusters), 2.5 t full, 4.2 m long. It
  pushes 8.8 m/s² forward, 4.8 back, 4.0 up and down, 3.2 sideways; 2 MW made, a 12 MJ battery, 550 kg fuel (17 minutes
  of the engine), an 800 km jump, no shield. No lasers, cargo, drones or scanners: build a ship that has them from the drone.
- **The Prospector.** The ship of blocks (`content/ships/prospector.json`), still the block editor's template and
  the block captures' ship (`--fly-blocks`). It carries every part a ship of blocks can take: 45 blocks (boxes and wedges) and 80 mounted parts, 192.6 t,
  7 x 4 x 10 m. Rated 205 m/s (409 boosting), turning 68 to 119 degrees a second. Two generators make 12 MW against
  6.8 MW idle (twelve cells of gyros, six scanners), four batteries hold 240 MJ, one shield emitter gives 1,500 points.
  Fuel: 2,000 kg bipropellant (two engines), 450 kg nitrogen (52 cold gas arrays of 2 x 2 nozzles), 300 kg hydrazine (four hot
  thrusters); the ion drive and ion thrusters need none. Two 2 x 2 x 2 cargo racks (128 units, up to XXL containers),
  a tractor beam over each, a drone bay (four drones) opening upward, the passive sensor and sector scanner, two of
  each scan module, a hyperspace drive, an ore hopper on the stern deck (intake up, in view of both tractor beams)
  with four ore bins under the keel (19.2 t of raw ore), and two mining lasers in the nose, either side of the ion
  drive, facing ahead in action group 1 (key `1`). Firing both draws 6 MW: at rest with the shield full that is 0.8 MW more than the
  generators spare, about five minutes on a full battery. A ship takes FTL drives of one kind only, so it has no wormhole generator
  or rift cutter; those can still be built.
- **Fleet.** More hulls come from the ship editor (New ship). Hulls nobody is flying are flown by the server under
  their standing orders.
- **Command view.** One key pulls the camera back from the ship into a free orbiting view over the same space.
  Click or drag a box to select hulls, right-click a point for a menu: **Move here** (in formation), and **Plot jump**
  (the ship you fly) or **Jump here** (ships nobody flies) with the range and blind risk shown; a fleet list on the right
  selects and focuses too.
- **Galaxy.** A spiral disc 800 sectors across. Asteroid fields follow its arms and core; between the arms and
  outside the disc space is nearly empty.
- **Galaxy map.** Every grid cell is a sector of the chosen layer. Uncharted space lies under a veil and is an
  anonymous destination; a sector you scanned is charted and shows its name, a small muted icon in its top right
  corner for its star (a shape for the class, a dot in the star's colour) and the real outlines of the asteroid
  fields (amber, a denser core inside) and gas clouds (violet) that reach it, as surveyed, never later changes. A
  field or cloud that runs across a wall is drawn only inside charted sectors: its part in a sector you have not
  charted stays hidden. A map index on the left, under the unit list, names the shades, shapes and star types.
  Resting the pointer on one of your own ships names it beside it; the sector card stays away while it does. Green regions show sensor reach cut through the layer, shaped by gas (shorter inside and behind clouds, a faint amber line at the plain range where gas cut it short); gas can hide ships within them,
  and a lost contact stays as a fading hollow marker for 15 seconds (a station's indefinitely). Hover a sector for
  its card beside it; click to pin the card (coordinates, distance, sensor state, what the chart holds, the jump
  warning, the scan control in your own sector, Move here and Jump here, and a scrolling list of your ships, then
  live and lost contacts). Right-click a sector for the same course in a menu. The layer bar (bottom right) and
  `Page Up` / `Page Down` change layer; things on other layers show as up and down chevrons. The tilted view (`V`
  or **Tilt**) shows three layers above and below with their charted sectors and ships on stalks; the chosen
  layer stays fully interactive. The galaxy edge ring marks where the disc ends; nothing stops flight there yet. A
  unit list on the left shows every ship you own; click a row to add or remove that ship. The unit list, the map
  index and the layer bar are dragged by their title strip (not by their buttons or rows) and stay on screen at any
  window size or interface scale; where you leave them is kept in this client's settings for every game, and `L` or
  Settings, **Reset panel positions** puts them back. A plotted jump shows as a
  dotted route from the ship you fly to its NAV point until the jump is made, replaced or cleared.
- **Scanning.** Press `K` (D-pad left; rebindable) in the flight or command view, or pin your own sector's card and
  press **Scan sector**: 5 seconds, flight continues. Press `K` again, or the card's button (it reads **Cancel scan**
  while scanning), to cancel: the progress is lost. Leaving the sector or losing the charting block cancels it too;
  the card and the top of the flight view say which (the reason is inferred on the client, the server only says
  cancelled). Switching ship ends it without a word. A scan belongs to the ship that began it: a small muted readout
  under the top of the flight and command views shows its bar, then "SCAN CANCELLED" or the result, then
  "NEXT SCAN IN n S", and only while you fly that ship, also after you leave the map. The server keeps a 10 s cooldown
  on the sector after a scan ends, completed or cancelled (a request in it is refused); the key and the button wait
  it out and say how long is left. Resting the cursor on the readout or the button names the key. In an uncharted sector, a tip names the key. A completed scan sends one
  blue pulse out from where your ship was, to sensor range in about 2.6 s. It shows only where it touches something:
  asteroids and hulls get a crisp edge and a grid as the front passes over them; the larger ones on screen get a
  wireframe ripple instead, which starts where the front touched them and crawls over them to their far side. Gas
  lights up with a coarser globe-like grid where the front passes through it. Empty space shows nothing. Only you see it, in the flight and
  command views (`content/visuals/scan.json`). The command view shows the gas-shaped
  sensor boundary of the selected ships (the flown one when none is selected), darkens space beyond it, and merges ships
  within 10 km of each other into one outline; lost contacts show at their last position.
- **Renderer.** Floating-point scene target and tone mapping, camera-relative rendering from double-precision
  positions, a star field and sky, instanced hull and asteroid meshes. Asteroids have five levels of detail, from
  a speck in the distance to a giant seen from its surface.

- **Hosting.** A game is private (the host alone, no network listener), unlisted (joined by address) or public
  (also on the list). A local game can be hosted for others: the same in-process server, listening on UDP as
  well. A server has a name its host chooses. The New Game screen sets who can join, the name, a password, the
  player slots and the port; see [Hosting and joining](#hosting-and-joining) and [docs/hosting.md](docs/hosting.md).
- **Saved worlds.** A private game is a saved world: New Game creates it with a name and the chosen settings,
  and it saves itself every 30 seconds while it changes (Settings, Saved worlds: 15 s to 5 min) and when you
  leave or quit. There is no save button. The main menu's Continue opens the world played last; Load World lists
  every world with when it was saved, and keeps one that is in use, damaged or from another version in the list
  with the reason. Each world can be deleted from its row, and every OTHER VERSION world at once with Delete
  Incompatible; both ask first and cannot be undone. Leaving shows the save in progress; a save that failed or could not be confirmed is reported,
  never passed over. Worlds live in the user data folder (`~/.local/share/prospect/worlds` on Linux,
  `%APPDATA%\prospect\worlds` on Windows); see [docs/save-foundation.md](docs/save-foundation.md).
- **Dedicated saves.** `--world <folder>` loads an existing world; add `--create-world` to create if absent.
  Autosave defaults to 30 seconds (`--autosave 1..3600`). Saved mode refuses all remote players until verified
  ownership exists; it is not playable multiplayer. See [hosting](docs/hosting.md#dedicated-saved-worlds).
- **Server browser.** Join Server opens on the list of public games: name, players, a lock for a password, version.
  Refresh, loading, failed and empty states; entries the game dropped as invalid are counted. Joining a game with a
  password asks for it first. Direct connect (address, port, optional password) sits beside the list.
- **Passwords.** An unlisted or public game can have one. It is never sent: the server challenges, the client
  answers with a keyed hash, and wrong tries are slowed down per address. It protects the password, not the
  traffic: game packets are not encrypted.
- **Connection limits.** A connection that is not a player yet never holds a player's slot. One address can
  keep only a few waiting and open only so many; network input is read within a budget each tick. One address
  cannot keep others from connecting, and no flood holds up a tick. Many addresses can still keep newcomers
  out, and a server without a password lets anyone in until it is full: see
  [docs/hosting.md](docs/hosting.md#connection-limits).
- **Listing server.** A small HTTP service (and its container image) that keeps the list of public games. A
  public server announces itself to it, refreshes every 30 seconds and removes itself on shutdown; the client
  fetches and checks the list. Ours is `https://prospect.mvl.sh`, the default in `content/net/listing.json`. See
  [docs/listing-server.md](docs/listing-server.md).
- **Releases.** Pushing a tag (`server-v…`, `list-v…` or `v…`) publishes the game server and listing server container
  images to GitHub Container Registry. See [docs/releasing.md](docs/releasing.md).

Not there yet: NAT traversal or automatic port forwarding (a host needs a UDP port others can reach), encryption of game traffic, IPv6, selling ore, taking control of ships owned by other players (permissions), jump range and cost, gates,
saving hosted games (an unlisted or public game is not saved: a saved world cannot yet tell who a returning player
is), playable saved multiplayer, deleting or renaming a world from the game, restoring a recovery copy
from the game. Stations are not generated yet; gas reduces passive sensor reach; asteroids do not crack into pieces, and ore shows only as
a tint. Asteroids come in a shared set of shapes until mining gives each one its own body. Every asteroid has a fixed interior from the seed (crust, mantle, veins of high-grade ore, sometimes a core pocket of its rarer mix-in, and unstable ice or gas pockets), but only as shared data: no scan, drill or crack reads it yet, and only `--open rock-interior` captures show it. Mixed-size designs of hundreds of blocks now load, transfer, fly and take replicated damage.
Shared admission bounds geometry work, the intact shield shell and total catalogue resources before play.
The default shell budget is 32,768 vertices and 196,608 indices per hull, and at most 910 blocks. A separate
box-shaped part uses a triangulated rounded box of 80 surface vertices, so about four hundred separate boxes fit; separate
non-box parts cost more. The catalogue is limited to 192 KiB encoded data
and a conservative 8,192-box decoded budget. These are practical stage 2 limits, not unlimited scale.
Client meshes, damaged transforms, picking and smooth shields have headless integration coverage.
Full-scale geometry and performance remain stages 3–5.

## Controls

`F1` opens the Controls quick reference from pilot, command or map view. It is read-only and shows the
bindings as they are now, remaps included, in tabs: Flight, Camera, Jump & navigation, Command view, Galaxy map,
Scanning & exploration, Ship editor, Social and Interface. The search box looks through every tab by action, key,
button or category: a tab with no match is greyed (and can still be opened), a tab with matches shows how many, and
the matching rows are lit. `F1`, `Esc` or Close returns to the previous view; the session keeps running.

**Changing controls:** Settings, Controls (or "Change controls" in `F1`) has the same tabs and search, with every
action remappable. Click a control, press the new key, mouse button or gamepad button (Escape or a left click
cancels); `x` removes one, `+` adds one (up to four), Reset puts a row back, Reset all controls puts everything back.
A control another action already uses in the same view asks: Swap, Clear the other, or Cancel. Changes apply at
once and are saved per client in `settings.json` (`ControlOverrides`, only what differs from the defaults).
Limits: mouse gestures, Ctrl chords and the editor's `S` and `R` are fixed; Escape and the left mouse button cannot
be bound; Menu / back always keeps one control; sticks, triggers and the roll bumpers stay as they are (invert
pitch is its own setting); one capture takes one control, so a chord cannot be bound. A gamepad-only player cannot
cancel a capture with the pad. Rules: `docs/controls.md`.
The cursor is hidden only in the pilot view. The command view, the map and every menu show it.

- **Pilot view:** the hidden cursor steers the view. Hold either `Shift` to show it: mouse flight and targeting
  stop, keyboard flight still works, and the bar and pinned windows can be clicked. With `Shift` held, a right drag that
  starts over space turns the camera, as free look does; letting go of the button or of `Shift` leaves the view
  where it is. Press `Shift` before the right button: a click in the same instant as `Shift` is dropped.
- **Interface mode (`Tab`), pilot view:** a right drag that starts over space turns the camera as free look does (the hull does not turn, no flight input is sent); letting go leaves the view where it is. A press that starts on a window never turns it.
- **Command view:** the cursor is shown as soon as it opens (`N`), and the mouse works in the world: select,
  box-select, order, rotate, pan and zoom. `Shift` there only adds to a selection or moves the plane; it never
  hides the cursor or ends a drag. Back in the pilot view the cursor is hidden again unless `Shift` is held or
  something is open.
- **Menus, map, Controls, the Social workspace, Chat while typing:** the cursor shows until they
  close, and the world gets no mouse. Pinned windows do not count: they leave the cursor hidden.
- **Ship editor:** the cursor is shown and the mouse works on the ship, except over the editor's panels. The ship
  gets no controls while it is open. A press on a panel never reaches the ship, with one exception: a part card
  dragged out of the part list. When the editor closes, flight keys still held from it do nothing until they are
  let go.

Notices take no key. In the pilot view they take no input either: hold `Shift` to click one's X or body.

Tips: `Esc` closes a tip before anything else. In the pilot view a tip takes no input, so flight is not
interrupted: hold `Shift` to click its Next, Close and "Don't show this again".

Gameplay has no bottom-left keybind strip. Bindings come from `content/input/bindings.json`.

Click again at the same place to step through overlapping targets, then wrap to the first.
This works with middle mouse in pilot view and left-click in command view; moving more than four pixels resets it.

| | Keyboard and mouse | Gamepad |
| --- | --- | --- |
| Forward / back, strafe | `W` `S`, `A` `D` | Left stick |
| Up / down | `R`, `F` | Right / left trigger |
| Look around | Mouse, or arrow keys | Right stick |
| Free look (hull holds its heading; the view stays where you leave it) | Hold right mouse button | |
| Turn the hull onto the view (hold, or click) | Left mouse button | |
| Zoom camera | Mouse wheel | |
| Roll | `Q` `E` | Bumpers |
| Boost | `Space` | Left stick click |
| Show the cursor (pilot view) | Hold `Shift`; with it, right-drag over space turns the camera, and pointing at a console bar shows its figures | |
| Dampeners on / off | `Z` | `X` |
| Flight computer on / off (a ship built of parts only) | `` ` `` | |
| Scan the sector you are in; again to cancel (flight, command view, map) | `K` | D-pad left |
| Asteroid scanner: scan the targeted asteroid (flight, command view) | `X` | |
| Gas scanner: sample the gas cloud you are in or beside | `C` | |
| Asteroid locator: pulse | `Y` | |
| Drones: launch every drone in the bays / call them all home (flight, command view) | `.` / `,` | |
| Drones: fetch the loose container under the pointer, else the targeted one (flight, command view) | `/` | |
| Drones: scan the targeted asteroid (bulk composition, veins and pockets); when the drones are READY the key starts the scan, the same key again cancels | `;` | |
| Drone scan hologram on the targeted asteroid on or off | `\` | |
| Gas window: clouds you have sampled | `F4` | |
| Command view | `N` or `F9` | `Back` |
| Galaxy map | `M` | `Y` |
| Halt (cancel order; the only way to cancel a started jump) | `H` or `Backspace` | `B` |
| Ship window (stats of the ship flown, or the selection in the command view) | `I` | D-pad up |
| Target the ship under the reticle, or the asteroid if there is no ship | Middle mouse button | |
| Take control of the target (same sector only), or leave in a drone | `T` | D-pad down |
| Menu or back | `Esc` | `Start` |
| Interface mode: free pointer, show every window that is not pinned (`Tab` or `Esc` leaves) | `Tab` | |
| Charts window / Cargo window / Player window (coming soon) | `G` / `U` / `J` | |
| Social: Players window | `P` | |
| Social: Party window | `O` | |
| Chat: open, send, close | `Enter`; `Enter` sends, `Esc` closes | |
| Leave interface mode (hides the windows that are not pinned) | `Esc` (never closes a pinned window) | |
| Ship editor: ask to edit / cancel (in the drone: `B` is New ship, `Ctrl`+`B` edits the drone) | `B`; `Esc` also cancels | |
| New ship dialog (drone only): build / close; Blocks or Parts with the mouse | `Enter` / `Esc` | |
| Part workshop on a ship (New ship, Parts; or `B` in a ship of parts): leave | `Esc` or `B`; Launch, Apply and Repair are buttons | |

On menu screens the arrow keys or the D-pad move between rows, left and right change the focused setting, and
`Enter` or `A` selects. The mouse works too: click a row's arrows, or drag a slider. In the server browser, the
row with focus is the one picked: `Enter` or a double-click joins it.

The pointer turns the view, not the hull. The hull swings its nose onto the view line whenever it is under
thrust, so looking around while coasting costs nothing; hold the right mouse button to look around under thrust
without turning. The left mouse button turns the hull onto the view without thrust: held, it follows the view; a
click keeps turning after release until the nose is within 2 degrees of the view (`alignStopDegrees` in
`content/visuals/pilot.json`). Thrust, free look, a shown pointer (`Shift`) and a jump end it. It is the
remappable action `AlignToView`.

`V` turns the align lock on and off (remappable action `AlignLock`; per session, it starts off in every world).
While on, the hull follows the view as if the left button were held, and an `AUTO-ALIGN [V]` tag shows above the
reticle. Free look (right mouse button) and a shown pointer (`Shift`) pause it (the tag dims for them), a jump
holds it off, and the command view, map and editor keep its state but never act on it. Turning it off stops the
turn at once.

The number keys `1` to `9` and `0` turn action groups on and off (remappable actions `ActionGroup1` to
`ActionGroup0`). A group exists while a part of the ship is assigned to it; a strip above the console shows
each one with its key, whether it is on, and its parts ("LASER x2"). While any group is on, the left mouse
button fires every group that is on instead of aligning the ship; with all off it aligns as before. With the
pointer shown (`Shift`, interface mode or the command view), clicking the strip opens a popup that changes which
group each laser fires with, without a rebuild. A bar along the foot of each cell shows the heat of the group's
hottest laser (cyan, amber, then red); a group whose lasers have all overheated turns red, says "OVERHEAT" and
marks the heat it fires again at. While the lasers wait for an emptied battery the cell turns violet, says
"NO POWER" and its bar shows the battery on its way to where they fire again. The cell's tooltip and the popup give
each laser's heat, and the tooltip the battery and the level the lasers wait for.

A ship near the reticle is bracketed; the middle mouse button targets it and shows its shield and hull. A target
out of view, behind you, or under a panel, the jump strip or the console, shows as an arrow at the edge of the clear
part of the view pointing the way to turn; it slides back into the bracket as the target comes into view. The
plotted jump's NAV marker does the same. With one
of your own ships targeted, `T` puts you at its controls and the ship you left is flown by the server. With nothing
targeted, `T` leaves your ship in a drone: a tiny craft with little hull and shield that is removed when you take
a ship again. In the command view `T` takes control of the first selected ship.

Command view (the cursor is always shown):

| | |
| --- | --- |
| Select a hull or an asteroid | Left-click it; hulls also by their row in the fleet list |
| Select several | Drag a box (your hulls first; asteroids if the box holds no hull); `Ctrl` + drag adds to the selection; `Shift` + click adds or removes one; `Ctrl` + `A` selects all |
| Move or jump the selection | Right-click the destination, then pick **Move here** or **Plot jump** / **Jump here** |
| Close the menu | `Esc` (the view stays), or click anywhere else |
| Rotate the view | Right-drag |
| Zoom | Mouse wheel |
| Pan | `W` `A` `S` `D`, arrow keys, or middle-drag |
| Lower / raise the plane | `Q` / `E`, or `Shift` + left-drag |
| Focus the camera on the selection | `Space` or `F`, or double-click a row in the fleet list |
| Halt the selection | `H` or `Backspace` |

Part workshop (private local game, `Esc`, **Part workshop**; or on a ship of parts, see above):

- Right drag orbits, middle drag pans, wheel zooms. `F` frames the selection or the whole ship.
- `1` Move, `2` Slide, `3` Rotate, `4` Length, `5` Select.
- Click or drag a card. Click a joint to place, empty space to park, the palette to discard.
  Click a branch to move it, Alt-click to copy, Shift-click to repeat. `Esc` or a right click cancels a hold.
- `W/S`, `A/D` tilt, `Q/E` twist. Shift turns in fine steps. Space resets, `C` toggles snapping to angles and pads.
  `G` cycles the joining face. `X` raises the symmetry count, `Shift`+`X` lowers it, `R` switches mirror and radial.
- With Slide, Rotate or Length, click a part and drag its handle: an axis, a ring or the end.
  Right-click a placed part for its options panel (a bay's cover, a mining laser's action group, variants, select
  all of its type); `Esc` or a press elsewhere closes it. The shipped set has one variant per role and size.
- In Select, Shift-click adds a part to the selection or takes it out.
- Save asks for a name: `Enter` saves, and `Enter` again overwrites a name that is taken.
- Ctrl with `A` selects the same type, `C/V` copies and pastes a branch, `Z/Y` undoes and redoes. Delete discards or removes.

Ship editor (`B` in a ship, `Ctrl`+`B` in the drone, or the New ship dialog's `Enter`; the cursor is always shown):

| | |
| --- | --- |
| Place the chosen part | Left-click a block face, or drag a part card onto one; new and pasted blocks are not automatically selected |
| Size the part to place | Hold `S` over a face, then left-drag a highlighted face of the ghost (the opposite face stays); click again to place, `Esc` puts it back |
| Snap step for placing and moving: 1 cell, 1/2, 1/4 | `H` (remappable action `EditorSnapStep`), or the **SNAP** buttons under the part list |
| Turn the part to place | `R` over a face, then left-drag a ring round (exact quarter turns), or the wheel or a click on it (`Shift`+click back); click the ghost to place it, `R` keeps the turn, `Esc` puts it back |
| Select a block / add or remove one | Middle-click / `Shift` + middle-click (left-click too after a right-click stops placing) |
| Move the selection | Left-drag a selected block onto a face; `Esc` or right-click drops it unchanged |
| Copy / paste the selection | `Ctrl` + `C` / `Ctrl` + `V`, then click a face |
| Delete the selection | `Delete` |
| Focus the camera on the selection, or the whole ship | `F` or `Space` (the Follow key) |
| Orbit / pan / zoom the camera | Right-drag / middle-drag / mouse wheel |
| Undo / redo | `Ctrl` + `Z` / `Ctrl` + `Y` or `Ctrl` + `Shift` + `Z` |
| Save the draft as a design on this computer / load a saved one into it | The bar's **Save...** and **Load...** buttons (no key). Save asks for a name and asks again before it overwrites. Load lists your designs (name, blocks, block size), greys out the ones that are unreadable or built on another block size than your ship's, and asks before it replaces the draft (`Ctrl` + `Z` brings the old draft back). The ship changes only on Apply, which the server checks as ever |
| Put back a turn, drop what is carried, then cancel the edit | `Esc`; `B` or Cancel ends the edit at once |
| Debug: fill tank | The details panel's **FILL TANK (DEBUG)**, with a tank selected: the server fills it (or each selected tank, up to 32) to capacity. Debug: fill tank, local games only (private games on this computer; a dedicated server needs `--debug-fill`). A tank that is only in the unapplied draft says to apply first. Temporary: remove with `EditorRequestKind.FillTank` |
| Debug: scrape rock | `F10` held in the pilot view (remappable action `DebugScrape`): scrapes the rock at the view's centre, a metre-wide groove that deepens with every pass. Private local games only; temporary, until the mining laser |

Saved designs are version 5 design files (the format of `content/ships`) in a `designs` folder beside `settings.json`
in the user config folder (`$XDG_CONFIG_HOME/prospect/designs`, `%APPDATA%/prospect/designs`). They stay on your
computer: the server and saved worlds never see them. A captured or benchmarked run has no folder unless given
`--designs <folder>`. Not there yet: sharing designs between players, deleting or renaming one in the game (delete the
file), loading one built on another block size.

Galaxy map:

| | |
| --- | --- |
| Select ships | Left-click a ship, or drag a box; `Shift` or `Ctrl` adds to the selection; a click on empty space keeps the selection |
| Add or remove one ship | Click its row in the unit list; **All** and **Clear** change the whole list |
| Set course | Right-click a sector, then pick **Move here**, or **Plot jump** (the ship you fly) / **Jump here** (selected fleet ships) in the menu |
| Close the menu | Left-click elsewhere, or `Esc` (then `Esc` closes a pinned card, then the map) |
| Take control of a ship | Select exactly one other ship of yours in the sector you are in, then `T`; the map stays open. Another sector: travel there first |
| Pan / zoom | `W` `A` `S` `D`, arrow keys or middle-drag / mouse wheel |
| Sector card | Hover a sector to preview; left-click a sector to pin it (in place of any pinned card). Any click on the map outside the card closes it: a right click only closes it (and opens the course menu), a left click pins what it hits, outside the galaxy it closes. Clicks on the card's own controls never close it; its **X** or `Esc` does |
| Scan your sector | `K` or D-pad left, or pin your own sector's card, then **Scan sector** (again to cancel; 10 s wait before the same sector again) |
| Change layer, centre on your ship | `Page Up` / `Page Down` or the layer bar, `Space` |
| Flat or tilted view | `V`, or **Flat** / **Tilt** on the layer bar; flattening shows the pinned card's layer |
| Move the unit list, map index or layer bar | Left-drag its title strip; the place is kept for next time |
| Put the map's panels back | `L` (rebindable), or Settings, **Reset panel positions** |

Map orders go to exactly the selected ships. Opening the map with nothing selected selects the ship you fly.
After **Clear**, **Move here** and **Jump here** are greyed out and nothing is ordered. Jumps also require a
working drive, a destination between the drive's minimum and maximum distance and outside the current sector;
ineligible ships keep their orders.
The ship you fly gets a plotted course instead: a NAV marker, or an arrow at the edge of the view, shows the way.
Turn its nose onto the marker and press boost (`Space`) to start the jump. Forward (`W`) and boost pressed together,
in either order, start it too. From then on boost and thrust are ignored by the jump, whatever you do with them;
`H` or `Backspace` (`B`) is the only cancel. Forward held from the start is also not sent until it and boost are
both let go, so it does not fly the ship out of its own arrival. Off the marker, boost works as usual
and the HUD says to aim first. A card beside the marker names the destination and its distance. A strip above
the pilot console says what to do: `OFF COURSE` with the boost key to press once aimed, `COURSE ALIGNED` with
what the drive will need, then calculation and charge as two gauges filling together, and that halt cancels.
It shows only while a course is plotted, a jump is under way or the ship flies a move order. The course clears
on arrival. Outside the map, a move with nothing selected
still goes to the ship you fly.

Where the command plane cuts through an asteroid or a hull, the cut is drawn as a bright line and the part below
the plane is dimmed, so it is clear what sits on the plane. `I` opens the Ship window, which then shows the first selected hull or
asteroid.

`F2` shows or hides the sector panel (name,
coordinates, rocks, server, players, richness and resources) in the pilot, command and map views. It starts each
game closed and stays as set when switching views. No closed-state hint is drawn. It takes no flight
keys: `F` is still down and Follow. `F3` shows the
performance overlay, `F11` toggles fullscreen, `F12` takes a screenshot. Bindings live in
`content/input/bindings.json` and their tabs and labels in `content/input/controls.json`; block types and flight rules in `content/blocks`, hull designs in `content/ships`,
galaxy rules in `content/galaxy`, world settings in `content/rules`, the listing server's address in `content/net`.

## Ship modules

Four modules exist, each a small part you mount on a block face in the ship editor (**Sensors** tab; a card shows the family, the quality
as a coloured badge, the mark, range, scan time, power draw and cooldown). All are Common Mk I today; the six
qualities (Common, Uncommon, Rare, Epic, Legendary, Alien Tech) and their colours are content
(`content/visuals/modules.json`, `moduleTiers` in `content/blocks/blocks.json`). A ship carries locators of one kind
only, the basic one or the advanced one; the editor refuses the other kind and says why.

- **Chips.** Over the flight console, one chip for each module the ship you fly carries (none otherwise): its key,
  name, tier colour and what it would do now: READY, the seconds left while it runs, COOL while that module's
  own cooldown runs, or why not (NO TARGET, NO CLOUD, OUT OF RANGE, NO POWER). Resting the pointer on a chip shows
  its figures. Clicking a chip does what the key does; in flight hold `Shift` first. Each module cools down on its own, so a gas scan never holds back a locator pulse; they take one request at a time.
  A scan draws 6 MW (gas), 9 MW (asteroid) or 12 MW (locator) while it runs: the energy readout's net figure drops by that
  much, an amber mark on the flow strip shows the share, and the energy tooltip has a MODULES row.
- **Asteroid scanner (`X`).** Scans the asteroid you target (middle mouse, or the first one selected in the command
  view). The target panel then shows the main ore with its grade as a bar, what is left of the rock, mass, the ore
  mass, the resources mixed in with their shares, how good the scanner was and how long ago. A share below what
  the scanner resolves (five points for a Common one) is named as a *trace* with no figure. The mix-ins are one
  plain line of text for now; the panel is not laid out for them yet. Until then it says *Unscanned - press X to scan* and shows only the asteroid's
  size and distance; the ore and mass the sector generated are not read off it. The panel has a **Scan** button.
- **Gas scanner (`C`).** Samples the cloud you are in or beside, if its envelope is within the scanner's reach.
  The **Gas** window (`F4`, pinnable like Charts) lists every cloud you sampled, newest first: its kind, how many
  of its eight regions you sampled and how long ago, each resolved gas as a bar with its share, the unresolved
  remainder, purity and density. A better scanner resolves more gases; what it could not resolve stays
  unresolved, never spread over the rest. The cloud's sector card on the map shows the same, the Charts window
  marks the sector *sampled*.
- **Asteroid locator (`Y`).** One pulse. Every asteroid within its range (at most 256 listed; the readout says
  PARTIAL when more may be there) gets a mark in the colour of its class: ice, common metal, rare metal, precious
  metal or bare rock. Marks appear nearest first, stay for about nine seconds and fade; in the command view they
  fade to a faint mark and stay as your knowledge, in flight they go. A mark is where the asteroid was
  observed, not a live track. The map index lists the classes once you have a locator or a mark. Its chip pulses
  when clicked.
- **Advanced locator (`Y`).** The same pulse with a filter and with each mark's diameter: a click on its chip opens
  a popup with a smallest and a largest diameter (stepped, so "any" is no bound) and a checkbox for every ore of the
  galaxy in its own colour, with **All** and **None**. Only rocks that answer the filter are reported, so the 256
  places go to rocks you want; **None** means no ore narrowing, bare rock included. The filter is your own setting,
  kept with the client and sent with the pulse; it costs a little more power and mass than the basic locator. The
  key pulses with the filter as it stands.
- **Tips.** Each module has a tip the first time it can be used.

## World settings

Settings are fixed for the life of a server or a local game. Defaults and ranges live in
`content/rules/settings.json`.

Asteroid 1× is the former maximum multiplier preset: amount, radius, occurrence, spacing, ore share and
grade at old 2×; field dimensions at old 1.5×. Material abundance and paired minimum/maximum defaults stay unchanged.
All seven multipliers now reach 5× of that baseline. The old 4,096 count clipping is removed: dense 1× sectors
can contain more rocks than the former preset. Probabilities and grade saturate at 100%; radius remains capped
at 6,000 m and field dimensions fit the sector. Large rocks and spacing compete for room, so 5× requested amount
does not guarantee five times the placed count. Rendering still has a shared 32,768-instance frame budget;
the generation cap does not mean every rock in every visible sector draws simultaneously.

| Id | Values | Default | What it does |
| --- | --- | --- | --- |
| `collisionDamage` | 0 to 4 | 1 | Multiplies collision damage. At 0 collisions push but never damage. |
| `collisionShields` | `Full`, `Weak`, `None` | `Full` | `Full`: the shield absorbs a collision. `Weak`: it absorbs it but drains four times as fast. `None`: collisions pass the shield and hit the blocks. |
| `shieldRecharge` | 0.25 to 4 | 1 | Multiplies how fast shields recharge. |
| `ftlSpeedKmPerSecond` | 1 to 400 km/s | 40 | Straight-line jump transit speed; preparation and arrival unchanged. |
| `jumpChargeSpeed` | 0.25 to 4 | 1 | Multiplies how fast a jump drive charges. A jump takes the same energy. |
| `wreckLifetimeMinutes` | 0 to 1440 | 30 | Unattended wreck lifetime; 0 never expires. Local host can change it live. |
| `wreckMaxPerSector` | 1 to 255 | 64 | Sector wreck cap; oldest removed first. Local host can change it live. |
| `hullStrength` | 0.25 to 4 | 1 | Multiplies every block's hit points. |
| `asteroidAmount` | 0 to 5 | 1 | Requested asteroid counts, including home; 0 disables rocks. |
| `asteroidCap` | 0 to 20480, integer | 20480 | Per-sector upper count limit, never above shared content. |
| `asteroidSize` | 0.25 to 5 | 1 | Radius multiplier, limited by field fit. |
| `asteroidFieldSize` | 0.5 to 5 | 1 | Field dimension multiplier, including home. A field reaches at most one sector from its centre. |
| `asteroidFrequency` | 0 to 5 | 1 | Field occurrence probability multiplier, capped at 100%; home is exempt. |
| `asteroidSpacing` | 0.5 to 5 | 1 | Spacing multiplier, with a nonoverlap minimum. |
| `asteroidOreShare` | 0 to 5 | 1 | Ore-bearing fraction multiplier, capped at 100%; no new resource kinds. |
| `asteroidOreGrade` | 0.25 to 5 | 1 | Grade multiplier within ore-bearing rocks. A rock is never more than 70 % ore, mix-ins included. |
| `asteroidCountMin` | 0 to 20480, integer | 0 | Lower requested count for the fields a sector anchors, which may land next door; pairs with `asteroidCap`. |
| `asteroidRadiusMin`, `asteroidRadiusMax` | 0.75 to 6000 metres | 0.75, 6000 | Clamp sampled radii after the size multiplier. Diameter is twice radius. Rocks that cannot fit are omitted. |
| `oreRichnessMin`, `oreRichnessMax` | 0 to 1 | 0, 1 | Clamp sector richness after the home floor; affects map character, ore-bearing fraction and grade. |
| `oreGradeMin`, `oreGradeMax` | 0 to 1 | 0, 1 | Clamp a rock's ore (all its resources together) after the grade multiplier; 1 means 100%, and the 70 % limit still applies. |
| `<material>Abundance` | 0 to 4 | 1 | Relative share among already available materials. Zero removes that material from the sector character and rocks. |
| `<material>GradeMin`, `<material>GradeMax` | 0 to 1 | 0, 1 | Per-material clamp for rocks with that main ore, applied after the global grade range. |
| `sectorSize` | 20 to 160 km | 80 | Sector edge length. Drive range and the blind-safe band scale with it; minimum jump distance stays fixed. |
| `gasSizeMin` | 1 to 90 km | 64 | Longest box diameter; sampled uniformly, capped to one sector width to preserve neighbour queries. |
| `gasSizeMax` | 1 to 90 km | 90 | Longest box diameter; sampled uniformly, capped to one sector width to preserve neighbour queries. |
| `gasHugeSizeMin` | 1 to 160 km | 90 | Longest box diameter; sampled uniformly, capped to one sector width to preserve neighbour queries. |
| `gasHugeSizeMax` | 1 to 160 km | 120.2 | Longest box diameter; sampled uniformly, capped to one sector width to preserve neighbour queries. |
| `gasHugeChance` | 0 to 1 0–1 | 0.12 | Chance a candidate cloud uses the huge size range; separation can remove candidates. |
| `gasWispinessMin` | 0 to 2 x | 1 | Deterministic per-cloud multiplier on gasWispiness. Drawing only; final wispiness capped at 2. |
| `gasWispinessMax` | 0 to 2 x | 1.75 | Deterministic per-cloud multiplier on gasWispiness. Drawing only; final wispiness capped at 2. |
| `gasWispiness` | 0 to 2 | 1 | How soft and frayed gas clouds are drawn: 0 dense with a hard outline (the look before this setting), 1 thin outer gas broken into strands and gaps, 2 the most. Drawing only: where clouds are and what is in them stays the same. |

Materials come from galaxy content: `iron`, `copper`, `nickel`, `titanium`, `silver`, `gold`.
New Game has collapsible Asteroids and Resources / Materials sections, and one expandable section per material.
Ranges use paired handles on one track; click the nearest handle and drag, or focus MIN / MAX and use arrow keys.
Ranges clamp existing sampled distributions, not uniform replacement draws. Crossed input limits lower the minimum to the maximum.
A count minimum never creates fields; amount or cap zero disables rocks. Frequency zero keeps the baseline home field but does not raise it to the minimum.
Requested minimum counts can fail to fit. Radius minimums that cannot fit a field omit the rock rather than shrink below the minimum.

Generation settings are shared gameplay rules, not local graphics settings.
`gasWispiness` changes only how clouds are drawn, but it is the server's too, so every player of a world sees the same clouds.
Counts are requests: changed amount, size, field size or spacing uses bounded placement and can produce fewer rocks.
The map and sector readouts mark counts as "ABOUT": they are estimates made without placing a rock. Generated sector summaries report actual counts.
Default settings preserve the original generated world, including its crowded-field placement fallback.

How to set them:

```sh
make run ARGS="--start local --set collisionShields=None --set hullStrength=2"    # a local game
make run ARGS="--start newgame --set hullStrength=2"                             # the New game screen, preset
make server ARGS="--set collisionDamage=0.5 --set jumpChargeSpeed=2"              # a server
make server ARGS="--settings my-world.json"                                       # a server, from a file
```

- `--set <id>=<value>` can be repeated; the last one for an id wins. On a server it is applied after the file.
- The file is one JSON object: `{ "collisionDamage": 0.5, "collisionShields": "Weak" }`.
- An unknown id is ignored with a warning. A value out of range is brought into range with a warning. A value
  of the wrong kind, or a file that is not valid JSON, stops the start with a message that says what is wrong.
- A server logs every setting that is not at its default when it starts.
- A client that joins plays by the server's settings; its own `--set` only applies to local games.
- In the client, New Game opens a screen with every setting, starting from the defaults plus any `--set`.
  Changed ones are marked and can be reset one at a time or all at once. Choices are kept until the game exits;
  there are no saved presets. A saved world keeps the settings it was created with, its seed and its spawn
  sector for good: loading it never takes them from `--set` or the screen.
- In a game, `Esc` then World Settings shows the settings in force, read-only. On someone else's server these
  are the server's.

## Hosting and joining

Dedicated server options and defaults: `make server ARGS="--help"`.
Every new player starts in the Starter, with or without `--world`; there is no flag for it.
CLI options override the settings file. Password precedence is CLI, then nonempty `PROSPECT_PASSWORD`, then file.
An empty CLI password clears it.

| Visibility | Listens on UDP | On the list | Who can join |
| --- | --- | --- | --- |
| `private` | no | no | Nobody: the host alone. A local game's default. |
| `unlisted` | yes | no | Anyone with the address. A dedicated server's default. |
| `public` | yes | yes | Anyone: it is announced to the listing server. |

```sh
make run ARGS="--host unlisted --host-name 'Ceres Station'"                # host a local game, joined by address
PROSPECT_PASSWORD='open sesame' make run ARGS="--host public --host-players 8"  # on the list, with a password
PROSPECT_PASSWORD='open sesame' make run ARGS="--join 203.0.113.7"         # join by address
make server ARGS="--name 'Ceres Station' --visibility public"              # a dedicated public server
PROSPECT_PASSWORD='open sesame' make server ARGS="--visibility public"     # with a password
make run ARGS="--host public --listing http://127.0.0.1:8080"              # against `make listing` on this machine
```

- **A host needs a UDP port others can reach** (default 27420; `--host-port`, or `--port` on a server): a public
  address or a forwarded port. There is no NAT traversal, and the list does not check that a game is reachable.
- The host of a local game is never asked for its password. Everyone else is.
- A name is 1 to 48 characters. A password is 1 to 64.
- The password is never sent and a captured answer opens nothing. Game traffic itself is not encrypted.
- Give the password in `PROSPECT_PASSWORD`, on the client and on the server: arguments show in process lists.
  `--password <text>` still works; `make run` and `make server` then print none of the arguments.
- `--listing <url>` picks another listing server; `--listing off` turns it off. HTTPS only, except on this machine.
- A server's settings file can hold `name`, `visibility`, `port`, `maxPlayers`, `password`, `listing` and
  `limits` under `"server"`. An argument wins over `PROSPECT_PASSWORD`, which wins over the file.
- In a game, the sector panel (`F2`) shows the server's name, its visibility and the player slots. The `Esc` menu shows
  them too, and for a public game you host, whether the listing server has it right now.
- Joining and hosting unlisted or public need a Discord sign-in in the client; private does not. `--join` and
  `--host` without one open Join Server or New Game filled in, to sign in there. A dedicated server needs none.
- In the client: New Game sets the hosting, Join Server lists public games and joins by address. A join that ends
  with "password required" or "wrong password" asks for the password on the spot; after too many wrong ones it
  counts down the server's wait before the next try.

How the password, the connection limits and the list work: [docs/hosting.md](docs/hosting.md).

## Headless social scripts

Use `--social-run <seconds>` with `--join <host[:port]>`, or without `--join` for a private local game.
This path creates no window. Other hosting and world options are not applied by the headless script.

- `--player <name>` chooses the script's callsign (default Prospector).
- `--say <text>` sends one everyone-chat line after joining.
- `--invite <name>` invites the first connected matching name other than yourself. Repeat it for more names; they go out one a second, in order.
- `--accept-invites` accepts incoming invitations; `--party-say <text>` sends one line after a party forms.
  With `--capture` instead of `--social-run`, the capturing client accepts too.
- Script exit prints roster, chat and party counts plus the last refusal. `--verbose` enables chat metadata logs.
  Routine `make run` output hides arguments containing `--say`, `--party-say` or `--password`, even with `V=1`;
  `make -n`, `make --trace` and process listings can still expose them.

Limits come from `content/net/social.json`: 256 UTF-16 units and 768 UTF-8 bytes per chat line,
four social requests at once, replenishing one per second, eight members per party, 30-second invitations,
and four party updates per second. Requests beyond the rate limit are dropped before parsing or replying.
The same allowance covers malformed requests and party operations. Control and Unicode formatting characters
are removed, whitespace is trimmed, and empty lines are refused. Chat text is never logged; accepted chat
metadata is Debug, invitation and membership changes are Information.

The roster retains connected players and up to 32 spare slots for recent departures. The chat log holds 64
lines. Names are looked up by stable session player id. Party members use content design indices for ship names;
departed members leave the party and remain marked disconnected in the roster while retained.
See [docs/social-interface.md](docs/social-interface.md) for the interface contract and wire sizes.

## Requirements

- `make`, and a GPU and driver with Vulkan 1.3
- Everything else comes from `make setup`: it detects the OS, installs the system packages (Linux: the Vulkan loader,
  `vulkaninfo` and validation layers through apt-get, dnf, pacman or zypper), installs the .NET SDK named in
  `global.json` into `~/.dotnet` without root, and restores packages. `make doctor` checks the result.
- Vulkan validation layers are optional for debug builds. Without root, `make tools` fetches them into `.tools/` on
  x86-64 Linux. Without them a debug build logs a warning and runs unvalidated.
- Apple Silicon Macs build for arm64 and render through MoltenVK; `make setup` installs it, the Vulkan loader and the
  validation layers with Homebrew.

## Running

```sh
make setup                                 # first time: SDK, system packages, restore
make run                                   # the game
make run ARGS="--start local"              # straight into a new local game (a saved world)
make run ARGS="--start continue"           # the world played last
make server                                # headless dedicated server on UDP 27420
make server ARGS="--set hullStrength=2"    # the same, in a world with its own settings
make run ARGS="--join 127.0.0.1"           # join it, after a Discord sign-in
make run ARGS="--host unlisted"            # a local game others can join by address (sign-in first)
make check                                 # formatting, warnings-as-errors build, tests
make bench                                 # release benchmark, also while resizing, and while the sky is rebaked; fails under 144 fps or on any per-frame allocation
make bench-scans                           # the same with the gas scanner, asteroid scanner and locator each repeating; fails on any allocation
make bench-gas                             # the same inside gas clouds; fails under 144 fps or on any allocation
make listing                               # the listing server on http://127.0.0.1:8080
make listing-image                         # its container image (docker/listing.Dockerfile)
make server-image                          # the dedicated server's container image (docker/server.Dockerfile)
make help                                  # every target
```

`prospect --help` and `prospect-server --help` list the command-line options.

## Layout

| Path | Contents |
| --- | --- |
| `src/Prospect.Engine` | Fixed-step loop, job graph, thread hand-off, transports (in-process and RakNet), atomic files |
| `src/Prospect.Game` | The simulation shared by client and server: galaxy, flight model, hull storage, protocol, server host, client prediction, and the game's side of the listing server (announcer, server browser) |
| `src/Prospect.Server` | Headless dedicated server |
| `src/Prospect.Client` | Window, Vulkan renderer, cameras, input, interface |
| `src/Prospect.Listing` | Listing server: the HTTP list of public games (ASP.NET Core) |
| `tests/Prospect.Tests` | Unit and integration tests, including real client and server sessions over UDP and the real listing server in-process |
| `tests/Prospect.Listing.Tests` | The listing server run in-process and driven over HTTP |
| `docker/` | Container images |
| `content/` | Game data, loaded at run time |
| `assets/` | Fonts, branding and GLSL shaders (compiled at startup) |

## Threads

| Thread | Owns |
| --- | --- |
| Main | Window events, input, interface, Vulkan. Reads simulation snapshots; never touches simulation state. |
| ClientSim | The client's 60 Hz simulation and its connection to the server. Publishes a snapshot every tick. |
| Server | The authoritative 60 Hz simulation (in a local game, or in `prospect-server`). |
| Job workers | Work scheduled on the job graph. |
| Thread pool | Requests to the listing server: a public server's announcements and the server browser's fetch. Never the simulation or the frame loop. |

## Licences

PROSPECT is built with BRUTAL, a game development framework by Ahwoo Limited, used under the BRUTAL License v1.0.
`NOTICE.txt` ships beside the binaries, the BRUTAL logo is shown at startup and the copyright notice is on the
credits screen. Third-party licence texts, including those of the bundled fonts, are in `LICENSES/`.


Wedges are drawn, picked, collided, edited and shielded as their real shape; see
[wedges](docs/blocks-at-scale.md#wedges-protocol-27).

### Visual collision damage

Authoritative collision contacts now retain up to 16 strongest block dents per hull and recent spark metadata.
State replicates independently of poses and block losses; repair clears it. Shields prevent dents until damage reaches the hull.
Collision shapes and asteroids stay unchanged. Far clients retain state; the renderer culls detail by distance.
Nearby surviving blocks draw inward dents at the replicated contact point; recent hull/hull and hull/asteroid contacts emit short sparks.
Detail fades between 400 and 800 metres from the hull bounds and between 8 and 16 projected pixels.
Repair restores dents too, and a dent-only ship must repair before editing.
Physics, picking and shield geometry retain the original surfaces.

Client budgets and current rendering limits: [collision visuals](docs/collision-visuals.md).
Backend/API and bounded transfer costs: [hosting](docs/hosting.md#visual-collision-damage-backend-protocol-33).
Appearance and GPU performance have not yet been checked in a running client.

Pilot networking uses protocol 33: controls target explicit world intervals, and every hull advances once per interval.
Missing controls brake while standing orders, jumps and recharge continue.
Prediction replays intervals from authoritative snapshots, including missing controls; input batches no longer create extra pilot steps.
Snapshot block health lets prediction reproduce losses on isolated copies; reconciliation restores them without changing authoritative published blocks.
The client schedules controls 3–16 intervals ahead based on RTT and predicts them immediately.
Unknown remote intent and omitted state can still cause corrections. Timing limits are in [hosting.md](docs/hosting.md).

## Protected disk world identity foundation

Linux disk worlds now have an immutable P256 public key in database schema 2 and a separate `world.key`.
Snapshot codec 2 and its account/owner bindings are unchanged; older database schemas are refused without migration.
`SqliteWorldStore.Identity` exposes UUID, canonical 91-byte SPKI (base64), SHA256 fingerprint and key status.
Missing, malformed, mismatched or unsafe keys never regenerate; private gameplay remains loadable.
This status is an observation at open, not hosting authorization. Saved multiplayer remains locked.

- Key creation uses mode 0600 from the first byte, file flush and durable publication before database publication.
- Only Linux protection is supported. Windows and macOS creation are refused; copied worlds can open privately with status Unsafe.
- Automatic database copies are gameplay-only: they cannot recover a lost private key. Protected identity recovery artifacts are not implemented.
- Move or copy the complete stopped folder, preserving key permissions, to retain identity. A bare database is insufficient.
- Independent Claude security review remains required. No admission, TLS, key rotation or destructive recovery is included.

The commented default server file is `content/server/server-settings.jsonc`; copy it and pass `--settings <file>`. JSON comments and trailing commas are accepted.

Gas-kind simulation is present: cold/normal mixtures, shared icicle shapes and lightning sensor bursts. A cold
cloud cools: a ship inside one builds boost heat and laser heat at half the rate and sheds it twice as fast
(`coldCloudHeating`, `coldCloudCooling` in `content/blocks/blocks.json`); the boost heat tooltip and an action
group's tooltip say "COLD CLOUD: COOLING ×2" while it applies.
The renderer draws the kinds: lightning clouds flash and throw branching bolts on the server's burst clock, cold clouds are bluish
white with an ice halo and glints, overlapping cold and normal clouds are integrated together along each ray, and icicles are drawn
as the exact ice shard. Fleet/RTS status indicators for the environment flags and the sensor outline's tracking of bursts await
integration.

| New world setting | Range | Default |
| --- | --- | --- |
| `gasColdChance` | 0–1 | 0.20 |
| `gasLightningChance` (among non-cold candidates) | 0–1 | 0.10 |
| `iceAbundance` | 0–4 | 1 |
| `iceGradeMin` / `iceGradeMax` | 0–1 | 0 / 1 |

### Cargo holds and tractor pickup (steps 1–3)

- Own hulls carry server-owned containers: shared packing, payload mass in flight and prediction, reliable updates.
- Local editor: select an applied rack, choose size/resource, then **ADD CONTAINER (DEBUG)**. Empty is available.
- Flight and editor draw the contents; ship data shows used/capacity u and cargo kg.
- Apply refuses cargo loss; repair and wreck splits retain surviving racks' contents. Rack destruction ejects intact free containers.
- Protocol 60 shows active tractor beams; save codec 14 keeps bodies and holds, restarting interrupted pulls on load.
