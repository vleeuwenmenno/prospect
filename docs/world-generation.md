# World generation: fields and clouds in world space

Asteroid fields and gas clouds are things in world space, not contents of a sector.
A sector is still generated alone, from the seed, without generating its neighbours.
Generation version 11, protocol 80. The code is `AsteroidFieldsModule` and `GasCloudModule` in `Prospect.Game/World`.

## Decided: what the player gets

- Fields and clouds lie across sector walls. No seam at a wall.
- A field sits where it falls, not around a sector's centre.
- Asteroid density follows noise in world space: from almost none, through some, to a field's full density.
- A field fades out toward its edge.
- Some gas clouds hold asteroids. How many clouds, and how dense, is content.

Gas clouds:

- Ordinary clouds span 64–80 km at the default sector size.
- Huge clouds span the full 80 km at that size.
- Any cloud can lie across a wall.

## Decided: anchors

- Every field and every cloud has an anchor: the sector its centre lies in.
- What a sector anchors is drawn from that sector's own stream. It needs no generated contents.
- A field or a cloud reaches at most one sector from its anchor, on every axis.
- So a sector finds all that reaches it by asking 27 sectors: itself and the 26 around it.
- Positions of a field are worked out relative to its anchor: the same numbers whichever sector asks.

## Decided: which sector takes a rock

A field proposes a set number of rocks. Rock number `i` of a field has streams of its own, keyed by the field and `i`.

1. Its first position is drawn in the field's frame. It follows the field's shape and nothing else.
2. The sector that position lies in takes the rock. A wall belongs to the sector on its upper side.
3. That sector keeps or drops the rock by the density noise at that position, against the rock's own draw.
4. It then looks for room: clear of its walls, of its arrival point and of larger rocks already placed.
5. No room there: up to nine more tries a short way off, inside the same sector. Then the rock is left out.

Why this has no seam:

- Steps 1 and 3 are functions of a point in world space. Both sides of a wall use the same ones.
- A crowded rock stays near where it landed. It never moves to another part of its field.
- Every rock is taken exactly once. A test counts a lone field's rocks over the sectors it reaches.

What stays per sector:

- The list: largest first, at most `maxPerSector` (20,480). An asteroid is still named by its index in it.
- Arrival clearance around the sector's centre.
- Ore: a rock takes its ore from the character of the sector it lands in.
- A rock is wholly inside its sector. Hull collision looks only at the sectors a hull touches.

## Rogue giants

A rogue giant is the only asteroid in its sector. It uses index 0 in the ordinary list.
Existing field rocks keep their positions, indices and interiors.

- `AsteroidFieldsModule` first checks that no field reaches the sector, including fields in gas and across walls.
- `rogueGiant.chance` in `galaxy.json` is 9% where there is room and the sector carries ore.
  The default seed gives 163 giants in 10,000 sectors on layer 0, x and z from −50 through 49.
- The radius is 5–6 km. The surface stays 8 km inside every wall (`fieldClearance`), so rocks beyond it stay that far away.
  Reject a draw within 6 km of a gas box (`gasClearance`) or inside arrival clearance.
- `rogueGiant.ore` gives 65–70% ore by mass, split by the usual partner rules.
  Chance, radius, position, appearance, ore and mix-ins use separate streams.
- The charted sector card shows the diameter in place of the field count. An asteroid scan gives composition.

The 6 km radius ceiling comes from `asteroidRadiusMax`. Size and grade multipliers apply to the rogue ranges.
A radius below the configured rogue minimum, no ore, or zero amount, frequency or cap rules out a giant.
A 20 km sector cannot fit the default clearance.
The usual 2,048 edits and 1,024 bricks per rock limit how much can be mined, regardless of its size.

## Decided: a field's shape

- A bent ribbon through four seeded sections, tapered at both ends, as before.
- Its length is cut into 24 pieces, each holding a set run of the field's rocks.
- A sector looks only at the pieces whose box reaches it. A piece wholly inside needs no test per rock.
- `distribution.fade` draws that share of rocks toward the ribbon's spine: density falls to nothing at the rim.
- `distribution.jitter` is how far a crowded rock looks for room, in units of its spacing reach.

## Decided: the density noise

- Two lattices in world space: `density.broadCells` and `density.cells` along a sector's edge (10 km and 2.5 km).
- Lattice points on a wall are the neighbour's points too, so the noise runs through it.
- A value below `from` keeps `sparse` of the rocks; above `to` all of them; a smooth step between.
- Thinning only removes. The field kinds' counts are the full density; about 65% are kept on average.
- The home field is not thinned: the starter field stays whole beside arrival.

## Decided: rocks in gas

- The asteroid module draws field presence from its own stream. At `inGas.hugeFromHalfSize` and above
  it uses `inGas.hugeChance` in place of `inGas.chance`, regardless of the size range drawn.
- The field uses `inGas.fill` of each half-extent. Its ellipsoid volume in km³ times `inGas.perCubicKm` and
  the amount multiplier gives the proposal count, capped at `inGas.max`.
- It is a field like any other: thinned, spaced, capped, scaled by the amount setting.
- With no gas module, gas changes no asteroid. A field chance of 0 removes gas fields; cold envelopes can still turn ordinary-field rocks into icicles.
- A sector no cloud reaches has the same asteroids with and without the gas module.

## Decided: gas clouds

- Each sector proposes one cloud with 6% probability (`chance`), centred anywhere in it (`centerReach`).
- `Galaxy.Under` sets diameters in km before the size draw, independently of normal, cold or lightning kind.
  Raw galaxies use `halfSizeShare` (0.2–0.28) or `huge.halfSizeShare` instead.
- Except cold/normal pairs, clouds stand apart: any two centres are further apart than both x half-extents plus 56% of a sector edge. Where two would stand closer, the larger stays.
- Cold/normal pairs alone bypass separation and can mix. All other pairs remain separated; see [gas clouds](gas-clouds.md).
- Rivalry looks at most two sectors away. It skips a layer if even a sector-wide rival on its nearest face
  would stand far enough away. It removes clouds and never moves them.
- Larger clouds have lower extinction per metre (`GasCloudModule.ExtinctionOf`).

### Generation 11 sample

Default seed, 80 km sectors, x and z from −100 through 99, y from −12 through 12.
Pairs count intersecting boxes by cold anchor, including neighbours beyond the sample.

| Per million sectors | Generation 10 | Generation 11 |
| --- | ---: | ---: |
| Candidates | 39,764 | 59,510 |
| Removed by separation | 2,657 | 13,223 |
| Surviving clouds | 37,107 | 46,287 |
| Cold/normal box overlaps | 117 | 909 |
| Cold anchors with overlapping normal gas envelopes | 10 | 57 |

- An x half-extent of at least 30 km raises the gas field chance from 50% to 90%. All default clouds now qualify.
- Ordinary clouds with fields rose from 16,204 to 35,343. Every field hit the 6,000 proposal cap in both samples.
- After placement, ordinary clouds with fields held 1,490 and 1,561 rocks on average inside the smooth gas envelope.
  Density fell from 0.496 to 0.081 rocks/km³. This count includes all rock sources, across walls.
  It uses layer 0, x and z from −50 through 49, with 160 and 338 such clouds respectively.

## The API for gas

```csharp
public readonly record struct GasCloud(Vector3 Center, Vector3 HalfSize, float Seed, GasCloudKind Kind = GasCloudKind.Normal);
public readonly record struct GasCloudPlacement(SectorCoord Anchor, GasCloud Cloud);

bool TryGetCloud(Galaxy galaxy, SectorCoord anchor, out GasCloud cloud);
int Intersecting(Galaxy galaxy, SectorCoord sector, Span<GasCloudPlacement> output);
int Intersecting(Galaxy galaxy, Double3 center, double radius, Span<GasCloudPlacement> output);
float ExtinctionOf(in GasCloud cloud, float sectorSize);
```

- `GasCloud.Center` is relative to the anchor's centre. The box may reach into the sectors around it.
- `SectorContent.GasCloud` and `SectorSummary.GasCloudCount` are the cloud the sector anchors, as before.
- `Intersecting` for a sector lists every cloud whose box reaches it, at most `MaxPerSector` (27).
- `Intersecting` for a sphere lists clouds wherever they are centred, up to 8 sector edges out.
- All are pure and take no memory. The sphere query asks hundreds of sectors: use it on a worker or when the
  camera changes sector, not every frame.

## Decided: the map's counts

- `Galaxy.Summarize` estimates. It weighs the pieces of each field by how much of their box is in the sector.
- No field rock is placed for it. A rogue giant counts exactly as one. It costs about 20 microseconds in a debug build; the map caches it.
- A sector it calls empty is empty. One it gives rocks can come out with none.
- It knows nothing of crowding: with size and spacing at 5× it can say twice what is there.
- After generation `SectorContent.Summary` holds the actual counts. Readouts say "ABOUT" for an estimate.

## Decided: world settings

They apply through `Galaxy.Under` and `AsteroidFieldsModule.Under`, as before.

| Setting | What it does now |
| --- | --- |
| `asteroidAmount` | Scales what every field proposes, gas fields too. |
| `asteroidFieldSize` | Scales fields. One reaches at most a sector from its centre, not to its sector's walls. |
| `asteroidFrequency` | Chance a sector anchors fields, and that a cloud holds one. Home is exempt. |
| `asteroidCap` | Most rocks a sector keeps and most a sector's own fields propose. |
| `asteroidCountMin` | Least the fields a sector anchors propose together. They may land next door. |

Size, spacing, radius, ore and material settings are unchanged.
Grade settings clamp a rock's whole ore, mix-ins included, and never lift it over `ore.maxOre`.

## Decided: what a rock is made of

- One main ore, zero to two mix-ins, and always rock: all ore together is at most `ore.maxOre` (0.7).
- Mix-ins are partners of the main ore (`resources[].partners`) that the sector's character carries.
- They are drawn from the rock's own `MixDraws` stream, so they change no position, size, shape, order or main ore.
- Ice takes none. Figures and the scan rules are in [modules](roadmap/modules.md).

## Decided: saved worlds

- A save names a pushed asteroid by its index, so it is held to `Galaxy.GenerationVersion`.
- A world saved under another version is refused, untouched: `OpenOutcome.Incompatible`, "OTHER VERSION" in the list.
- There is no migration. Worlds saved before generation 11 do not open in this build.
- `galaxy.json` is in the content identity: retuning it refuses older saves the same way.

## Limits

- A rock is never cut by a wall: one of radius r keeps its centre r from every wall. Giants thin out there.
- Spacing is kept between rocks of one sector only. Two rocks either side of a wall can be closer.
- A sector over its cap loses its smallest rocks. Its neighbour keeps them: a step in pebbles at that wall.
- `asteroidCountMin` is per anchoring sector, so a sector's own count can be under it.
- Cold/normal mixtures use joint ray integration for paired clouds.

## Measured

Development machine, default content. Before is generation version 3.

| What | Before | Now |
| --- | --- | --- |
| Densest sector near home, seed 11, debug | 11,129 rocks, 13.5 ms | 8,711 rocks, 11.7 to 12.4 ms |
| The same, release | not measured | 4.5 ms |
| A summary, debug | 1.4 µs | 21 µs |
| A summary, release | not measured | 5 µs |
| 1,089 sectors around home, seed 42 | 611,688 rocks, 690 with rock | 587,177 rocks, 950 with rock |

- The budget at the time was 15 ms in a debug build for the densest sector near home.
- A rock costs about what it did. Fields now spread over more sectors, so the fullest sector holds fewer.
- Generation takes no memory once a sector's buffers are warm.
- `make bench`: 1,018 fps at 5096x1390, no allocation in the frame loop.

## Open

- Whether the map should show a field as one shape across sectors rather than a count per sector.
- Whether the current sector's readout should switch to the actual count once the sector is generated.
- Broad regions of dense and empty space beyond the galaxy's arms: a third, sector-scale noise is not there.

## Decided: variable sector and cloud sizes

- `sectorSize` is 20–160 km, default 80 km, step 10 km; `Galaxy.Under` owns its applied metre value.
- Ordinary and huge cloud diameters each have a minimum/maximum pair in km; huge chance is 0–1.
- Defaults: ordinary 64 to 90 km, huge 90 to 120.2 km (both ends of the huge range cap at one 80 km sector, so every huge cloud is a sector across), huge chance 0.12, per-cloud wispiness 1 to 1.75.
- The gas field proposal count follows volume until it reaches the cap.
- Both endpoints are capped at the applied sector width before sampling. The cloud remains within one neighbour of its anchor; the 27-sector query remains complete.
- Anchors, gas queries, field density, exploration, maps and saved positions use the same applied `Galaxy.SectorSize`.
- Saved settings already store ids and values. No snapshot codec change is needed; generation and content identity refuse older saves.

### Sector-size budget and supported range

The selectable range is 20–160 km; the default stays 80 km.
Every selectable 10 km step tests a 20 ms Debug regression budget.
The timing test prints the best of 20 generations, asteroid count and byte hash.
It selects the densest summary within 40 sectors of home, seed 11; this is a sampled budget, not a bound on all seeds and settings.

Placement profiling at 160 km before optimization:

- Placement: about 9.4 ms, 648,386 prefix checks and 851,202 grid-cell visits.
- Neighbour plans and field bounds: 0.03 ms; size draws: 0.85 ms.
- Sorting: 0.62 ms after warm-up; density lattice: 0.23 ms.
- The 11,109 rocks do not reach the 20,480 cap.

Placement now remembers the last blocker across one rock's retries.
It checks giants before calculating grid bounds, skips empty grids, and checks the coarse grid first.
Each grid independently chooses between visiting cells and scanning its contiguous, largest-first run of rocks.
No random draws, floating-point distance operations, placement order or generated bytes change.
All state remains local to a placement or its existing sector index; no shared cache or new allocation.

Anchor-plan caching and additional noise caches were not justified by the profile.
Generation version and existing recorded hashes remain unchanged.
New byte hashes pin the 20, 80 and 160 km dense sectors too.


Serial measurements on the development machine (milliseconds, best of 20; other worktrees were active):

| Sector edge | Rocks | Debug before | Debug after | Release before | Release after |
| --- | ---: | ---: | ---: | ---: | ---: |
| 20 km | 6,450 | 10.524 | 9.359 | 4.121 | 3.218 |
| 80 km | 10,166 | 14.276 | 10.735 | 5.717 | 4.198 |
| 160 km | 11,109 | 15.800 | 11.755 | 6.194 | 4.576 |

The 160 km result has 3.245 ms of budget headroom; the approximately 11 ms optimization target was not fully reached.
The full serial check independently measured 11.856 ms there.

### Generation 6 after integration

The placement optimization above preserves generation 5's output by itself.
The combined gas-kind branch uses generation 6 and protocol 44; ice and cloud kinds intentionally change the recorded bytes.
The frozen whole-galaxy hash remains `16723476013675883020` after merging the optimization.

Debug, best of 20 on seed 11, dense sector `(-39,0,-19)`, gas kinds enabled:

| Sector edge | Rocks | Generation time | Generation 6 hash |
| --- | ---: | ---: | --- |
| 20 km | 6,450 | 8.203 ms | `86A13E900A92B076` |
| 80 km | 10,166 | 10.724 ms | `9030D0483872B74C` |
| 160 km | 11,109 | 11.555 ms | `7ADDD50EB8C590C0` |

All fifteen supported 10 km steps passed the 15 ms Debug budget.
`AsteroidRetuningTests.SectorSizeOptimizationKeepsRecordedBytes` pins the new 20/80/160 km hashes.

## Decided: contact surface

- `AsteroidMesh` owns the fixed icosphere tessellation; the finest level has 81,920 triangles.
- Collision and picking intersect these flat facets, not the smooth noise function between their vertices.
- Contact normals and shield tangents use the same facet. Nearby rocks of every size draw this finest level.
- Tables are prepared when content loads; queries allocate nothing and descend six levels, never scan a rock mesh.
- Placement, shape vertices, radii, random draws and generation identity are unchanged.

## Contact work limits

- Positional separation checks continue after the 256 stored damage/effect contacts.
- Blocks sample their centre, closest point and corners against mesh facets.
- Residual separation spends the remaining 2,048 box tests; the initial tree walk has 8,192 visits.
- A 910-block admitted hull has at most 1,819 tree nodes; a full initial scan leaves 1,138 box tests.
- Finite samples and exhausted correction budgets still limit pathological intersections; this is not continuous triangle collision.
