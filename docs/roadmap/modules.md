# Scanning modules

> Ships of blocks were deleted in P11 ([ships rework](ships-rework.md), "P11 as built"). Where this page names block
> parts, block code or block tests, those are gone; the part ship sections there say what replaced them.

## Status

The non-visual implementation is complete: face-mounted scanners, derived equipment, generated gas composition,
server scans, private session publication and saved knowledge.
The interface is built (see UI below). Mining, inventory installation and knowledge sharing remain open.

## Decided: equipment

- Modules are face mounts: small parts on a block's face with mass and power draw, no hit points of their own and no size,
  installed through the ship editor now. A hull has one exactly while it has the block it sits on.
- Family, quality and mark/variant are independent axes. Only Common Mk I blocks ship now.
- Families: gasScanner, asteroidScanner, asteroidLocator; future families extend the schema and server behavior.
- Quality order: Common, Uncommon, Rare, Epic, Legendary, Alien Tech.
- Inventory installation and upgrades come later; mining remains deferred.

## Decided: surveys

- A gas scan reveals local cloud composition, purity and density, with detail determined by equipment quality.
- An asteroid scan targets sector + generated index and reveals main ore, mix-ins and their shares, mass and size.
- A locator pulse reveals coarse dominant-resource classifications and sampled positions in its sphere.
- Knowledge belongs to its owner, ages by observation tick, survives saves and is never automatically shared.
- Future mining must increment asteroid content revisions and invalidate observed analysis when that change is learned.

## Decided: asteroid composition

- An ore-bearing asteroid holds one main ore plus zero to two mix-ins, e.g. iron 40 %, nickel 12 %, copper 3 %, rock 45 %.
- Mix-ins come from affinities in content (`galaxy.json`): each resource lists its likely partners (iron with nickel,
  copper with silver or gold, titanium with iron). Ice takes none.
- Every asteroid keeps rock: total ore never exceeds a content figure, 0.7 at first. Bare-rock asteroids stay.
- Scanner accuracy decides what is seen: a share below the scanner's resolution shows as trace or unresolved, as gas
  shares do. Better scanners reveal more of the mix.

## Equipment contract and provisional figures

`BlockType.Module` is a `ModuleSpec`; Family None means absent.
Its family, quality, positive mark (1–255), nonblank variant (up to 32 characters) and figures come from `blocks.json`.
`moduleTiers` multiplies range, accuracy, scanSeconds, powerDraw and cooldownSeconds.
The decoder rejects unknown identities, nonfinite/nonpositive figures and accuracy above one.

`HullStats.GasScanner`, `AsteroidScanner`, `AsteroidLocator` contain `ModuleEquipment`; `Module(family)` selects one.
Mount is a one-based index into the design's mounts (`BoxDesign.Mounts`); zero means absent.
`BoxHullSums` selects highest surviving quality, then mark, then lowest mount index; duplicates provide redundancy only.
A mount is added to the sums with its block, so losing the block takes the scanner, its mass and its 0.1 MW standby draw.
Short display names fit existing editor cards; quality and mark remain module metadata.
The editor's All list already enumerates these mount types. Designs still pass through `DesignBytes.Decode`.

| Common Mk I mount id | Mass t | Side tenths | Range m | Scan s | Active MW | Cooldown s |
| --- | --- | --- | --- | --- | --- | --- |
| gasScanner | 0.4 | 5 | 1500 | 4 | 6 | 10 |
| asteroidScanner | 0.5 | 5 | 3000 | 5 | 9 | 10 |
| asteroidLocator | 0.6 | 6 | 5000 | 2 | 12 | 15 |

Active draw is large on purpose: the Prospector's generators make 12 MW against 6.8 MW of idle draw (gyros, six scanners),
5.2 MW spare, so a scan must move the net energy figure, as shield recovery does (`docs/direction.md`, "shield power must be felt and seen").
On it a gas scan nets about -0.8 MW, an asteroid scan -3.8 MW, a locator pulse -6.8 MW; one scan costs under a tenth of the battery.
The scan tests pin the Prospector's spare power between 4.8 and 5.45 MW.
`PowerFlowTests` holds this for every quality (the multiplier takes Alien Tech to 24 MW for a 0.5 s pulse).

Base accuracy is 0.2: percentage observations resolve 5 percentage points; Alien Tech resolves one point.
All six tier multipliers are content data, not hard-coded quality tables.
Asteroids carry a main ore (`Resource`, `Grade`) and up to two mix-ins (`Mix1`, `Mix1Share`, `Mix2`, `Mix2Share`).
Every share is a share of the asteroid's mass; `Asteroid.Ore` is their sum and never exceeds `ore.maxOre` (0.7).
Bare rock has resource -1 and no mix-in; ice is the existing ice resource and takes none.

## Composition readout

- Target panel: one stacked bar (main ore, mix-ins, rock), then one row per resource: share and ore mass, then ROCK.
- A trace shows as "TRACE", a thin sliver in the bar and no mass.
- Rock is a figure ("45 %") only when every share is resolved; with a trace it reads "UP TO 45 %".
- Bare rock is one "Bare rock" row. The data sheet's Grade, Mixed in and Rock rows use the same words.

## Generated asteroid composition

Content, all in `galaxy/galaxy.json`:

- `resources[].partners`: `[{ "id", "weight" }]`, the resources that may be mixed in when this one is the main ore.
- `ore.maxOre`: the most of a rock that is ore. No world setting lifts it; grade settings clamp below it.
- `ore.mixIns`: `firstChance`, `secondChance` (a second only after a first), `firstShare`, `secondShare`.
- The two shares are parts of the rock's ore. `secondShare` lies under `firstShare` and their maxima stay under 0.5,
  so shares always run main ≥ first ≥ second. Loading refuses content that breaks this.

Rules:

- A rock's ore is drawn as before (richness, its own draw, grade settings), capped at `maxOre`, then split.
- A mix-in is one of the main ore's partners that the sector's character carries (`character.Has`), by weight.
  A resource a sector does not have is never found there, mixed in or not; setting its abundance to zero removes it.
- Mix-ins use their own stream (`MixDraws`), six draws a rock: placement, shape, order and main ore are unchanged.
- Measured, seed 42, default settings: 36 % of ore rocks have a mix-in, 6 % have two; 18 % of ore sectors have none.

## Generated gas contract

`Galaxy.GasComposition.Sample(galaxy, placement, worldPosition)` returns a value-only `GasSample`.
Eight Shares follow `GasComposition.Names`; full generated shares sum to one.
Purity and Density are separate 0–1 figures. Eight anchor-frame octants have independent seeded mixtures and purity.
Density follows the smooth sensor envelope; outside samples have zero density.
Named gases, weights by kind and purity bounds are shared content in `galaxy/galaxy.json.gasComposition`.
Cold favors water vapour/ammonia; lightning favors ionised hydrogen/xenon. Sampling allocates nothing.

Gas composition and asteroid mix-ins add generated natural data, so generation is 8 even though placement and asteroid ordering are unchanged.
The frozen galaxy hash includes asteroid mixes, mixture shares, purity and density: `14592807372771131472` on Linux x64.
Cross-platform execution of the new hash remains unverified.

## Server execution

Generation runs on a dedicated worker with preallocated connection mailboxes, never on the tick thread.
The worker's sector buffer is sized for the largest sector when the server is made (`Galaxy.Reserve`, about 2.7 MB),
so the first scan takes no memory and neither does any later one. Only a sector whose candidate rocks exceed twice
`maxPerSector` would grow the key buffer, once.
`make bench-scans` runs each family repeating and fails on any managed allocation; `ModuleScanAllocationTests` covers the
worker, the tick and the interface.
Preparing takes no active energy; Scanning runs for the equipment duration rounded up to simulation ticks.
Each scanning interval consumes active MW / 60 from stored energy after ordinary flight/shield spending.
Active module spending is shared with client prediction through `ModuleScanRules.Spend`; `PowerFlow.Modules` contributes to total draw/net flow. The net energy readout includes it; the Energy tooltip has a MODULES row
while a scan draws, and the flow strip an amber mark (after the shield's) from the flow to the flow without scans. Both read `PowerFlow` only;
look and colour are in `content/visuals/power.json` (`moduleMark*`).
Generators replenish through ordinary simulation. Insufficient energy refuses/cancels as NoPower without partial-interval spending.
A jump, control change or selected module loss/change cancels the operation.

Each family has its own owner cooldown (gas, asteroid, locator): a scan of one never blocks another family's request, and the
sector scan's cooldown (`K`) is separate again. Completion and any end after worker dispatch start the scanning family's cooldown;
pre-dispatch refusals preserve it. One scan still runs per owner at a time; a request meanwhile reports Busy.
Repeating a running request preserves progress and reports Busy in Refusal.
States: Idle, Preparing, Scanning, Completed, Cancelled, NoEquipment, NoPower, OutOfRange, Cooldown,
InvalidTarget, Busy, KnowledgeLimit, Unavailable.

A gas request names a cloud anchor. Its sample is the starting hull position or a radial point at 95% of the smooth envelope.
Range is checked against that sample each tick. Asteroid range uses its current displaced surface, including at completion.
Locator origin stays at the starting hull position. Range is bounded to one applied sector width; at most 27 sectors are prepared.
There are at most 256 locator candidates. Partial explicitly reports truncation or possible omissions from displaced asteroids.
Candidates are checked at their current positions before publication, so out-of-range current positions are not disclosed.

## Client API and wire

- `PlayerInputBridge.StartGasScan(SectorCoord anchor)`.
- `PlayerInputBridge.StartAsteroidScan(RockRef target)`.
- `PlayerInputBridge.PulseAsteroidLocator(LocatorFilter filter)`; the empty filter is the basic pulse.
- `SessionSnapshot.Modules.Scan`: state, Refusal, Serial, Hull, quality, start/end ticks, one cooldown tick per family (`CooldownUntil(family)`), origin, Partial.
- `SessionSnapshot.Modules.Records[0..Count]`: retained observations; `Find(family, sector, index)` locates one.

Progress uses authoritative world tick and StartedTick/CompletesTick only while Scanning.
Gas shares omitted by accuracy remain unresolved; do not renormalize them or infer missing gas names.
An asteroid analysis names every resource in the rock: `Resource`, `Mix1`, `Mix2` (-1 for none).
Each share (`Grade`, `Mix1Share`, `Mix2Share`) is whole steps of the scanner's resolution, rounded down (`ModuleScanRules.Resolved`).
A named resource with share zero is a trace: present, under one step, no figure claimed. Never show it as 0 % or guess.
Ore mass of a resource is `Mass` times its share. What the shares leave of one is rock plus traces, not rock alone.
A basic locator's records contain zero radius/mass/grade and no mix-in; an advanced one's carry the radius its marks
word as the diameter. Their positions are observations, not live tracking.

Protocol 78: ModuleScan (33), reliable, 26 bytes (the family, what it targets, and the advanced locator's filter);
ModuleSurvey (34), reliable, at most 1143 bytes.
The publication is a 95-byte header (three cooldown ticks, one per family) plus at most eight 131-byte observations.
Admission, catalogue readiness and normal receive/rate budgets precede request decoding.
Only the receiving owner's records are sent; the client rejects a packet containing a foreign owner.
Snapshot buffers are copied, not shared with simulation state. Publication and active ticks allocate nothing.
Existing clients receive the galaxy seed; this does not solve seed secrecy.

## Knowledge and persistence

Each owner has 1024 observation slots, keyed by family + sector + index.
Gas index is octant; asteroid index is its generated identity. Locator and detailed analysis have distinct keys.
Capacity is checked before growth; a completion that does not fit is refused without evicting old knowledge.
RecordedTick preserves age. ContentRevision is zero while composition is immutable; mining must supply revision/invalidation rules.

WorldSnapshot holds the counted ModuleObservations prefix. Save codec 5 owns its layout (131 bytes an observation) independently of network messages.
Capture copies into a preallocated buffer; the save worker alone writes it.
Loading checks owner, uniqueness, capacity, finite values, a possible mix, observation tick, resource catalogue (mix-ins too) and generated target existence.
Active scans and cooldowns are transient and reset on load. Generated mixtures are recomputed; observed values are retained unchanged.
Evaluator version is 18; protocol 65; generation 8; save codec 18. Older incompatible saves are refused untouched, without migration.

## Decided: interface

- Editor: a Sensors category (`PartRole.Module`); cards show family, quality badge (tier colour), mark, range, scan time, draw, cooldown. A scanner is placed with the mount ghost on a block face; it is neither sized nor turned.
- Keys: `X` asteroid scan on the target, `C` gas scan, `Y` locator pulse, `F4` Gas window. All rebindable. They work in flight and the command view.
- Chips over the console, only for modules the ship flown has; click or key does the same. A known no (no target, no cloud, out of range) is said on the chip and sends nothing.
- Target panel: analysis from `SessionSnapshot.Modules` only. Unscanned asteroids show size and distance, never generated ore or mass.
- Gas: window, map card section and Charts mark come from `GasLedger`, a mean over the regions sampled. Unresolved share stays unresolved.
- Locator: screen-space marks by class (`content/visuals/modules.json`). Fresh marks fade; the command view keeps a faint mark. Classes are in the map index.
- Tier colours, classes, gas colours and strip figures are content (`content/visuals/modules.json`).
- Captures: `--open modules|gas|pinned-gas|module-command`, `--target-rock`, `--module gas|asteroid|locator [--module-at s]`, on a copy of the client build whose pod carries modules.

## Decided: scanners mount on faces

- Built. The three scanners are face mounts (`mount` in `blocks.json`, see `propulsion.md`, "Decided: scanners mount"), like
  thrusters and the tractor beam. Design file version 6.
- Old design files with a scanner block load converted: plating plus one scanner on the first face with room, or refused
  if no face is free. Old saved worlds are refused (save layout 18).
- The sector scanner (`charting`) and the passive `sensor` stay blocks for now.

## Decided: advanced locator

Decided 2026-11-18; built (see "As built" below).

- An advanced locator is a second locator part in the editor's Sensors tab: heavier, with more power draw.
- A ship carries one kind of locator, never both: the editor refuses the second kind and says why, and a design
  with both is refused wherever designs are checked.
- Its pulse takes a filter: a diameter range and the main ores to look for. Only matching rocks are reported, so
  the pulse's candidate limit is spent on rocks the player wants.
- Each of its marks shows the rock's diameter. The basic locator still reports no size.
- Clicking its LOCATOR chip opens a popup, as the DRONES chip does: the pulse button and the filter.
  The basic locator's chip pulses as before.
- Range, scan time and cooldown stay the basic locator's; the extra is the filter and the diameter.

### As built

- The part is `advancedLocator`, a face mount of the `asteroidLocator` family with `"filter": true` and variant
  `advanced`: one `ModuleFamily`, so cooldowns, chips, `HullStats.Module` and the equipment selection stay one
  locator. 1.1 t, 0.3 MW standing, 18 MW while pulsing, 7 tenths wide; range 5 km, 2 s, 15 s cooldown as the basic
  one. Its own look in the `scanners` entry of `visuals/propulsion.json`: a two-ring, eight-picket array.
- One kind a ship: `BoxDesign.RequireOneLocatorKind` (beside the one drive kind), asked by design files, by
  `DesignBytes.Decode` and by the draft's `Export`; the draft answers `DraftEdit.MixedLocators` from `CanAddMount`,
  from a paste of the other kind and from a loaded design that has both. Several of one kind stay allowed.
- The filter is `LocatorFilter` (shared): a smallest and a largest diameter in whole metres and a bit mask over the
  galaxy's resources. A zero diameter is no bound, and an empty mask is no ore narrowing (every rock, bare rock
  included); with ore bits set only those mains are reported and bare rock is not. `Valid` refuses unknown ore bits.
  It is a client preference (`ClientSettings.LocatorMinMetres`/`LocatorMaxMetres`/`LocatorOres`), sent with each pulse
  and kept by no server.
- Wire: protocol 78. `ModuleScan` (33) grows by eight bytes, to 26: the two diameters (16 bits each) and the mask.
  The reader refuses a range the wrong way round; the server refuses a filter for a ship whose locator has none, and
  one naming an ore this galaxy lacks, as `InvalidTarget` before anything is dispatched or cooled.
- Server: `ModuleSurveyWorker` applies the filter in the locator's candidate loop, before the 256-place limit.
  `ModuleScanRules.Disclose` keeps the radius for an advanced pulse and zeroes it for a basic one.
  `ModuleObservationRules.Valid` holds a locator record to no mass, grade or mix-in and to any radius, so a save may
  keep one; the save layout is unchanged (codec 18).
- Interface: the chip of an advanced locator opens `LocatorPopup` over it (Escape closes it, `BackStep.LocatorPopup`);
  the key pulses with the filter as it stands. The popup edits both bounds in steps of `stepMetres` and shows every
  resource of the galaxy as a checkbox in its own colour, with All and None. Figures are `locatorFilter` in
  `content/visuals/modules.json`. A mark of a fresh advanced pulse reads "COMMON METAL  180 M  2.4 KM".
- Captures: `tools/prepare_locator_capture.py` swaps the shipped ship's two locators for advanced ones, then
  `--open locator-popup`, `--module locator` with `--locator-ores`/`--locator-diameter`, and (on the shipped build)
  `--open edit-advanced-locator` for the one-kind refusal.
- Gaps: the popup has no text entry for a diameter, only steps; the filter is not shown on the chip; a pulse that
  matches nothing still runs and cools; and the ore set cannot name bare rock on its own.

## Open

- Whether the sector scanner (`charting`) and the passive `sensor` also become face mounts. Not decided: they stay blocks.
- Converting old saved worlds: not built. A world saved with scanner blocks is refused; a migration would have to rebuild
  each hull's design and block hit points.
- Gameplay balance of the provisional figures and quality multipliers.
- UI controls, presentation and locator overlay treatment of partial/stale observations: the advanced locator's
  filter popup is the first cut.
- Inventory, upgrades, mining revisions and explicit knowledge sharing/trading.
- Whether a filtered pulse that matches nothing should be refused before it spends power and starts a cooldown.
- Exhaustive locator coverage of displaced asteroids beyond the bounded generated candidate set.
