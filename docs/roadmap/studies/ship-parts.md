# PROSPECT — ship parts technical design

**Recommendation — keep `HullDesign` as the immutable, evaluated ship. Replace its input with a tree of parts. Give each part one state index and one or more oriented collision boxes.**

Three different indices become necessary.

| Index | Identifies | Used by |
|---|---|---|
| Part | One installed part | HP, equipment, damage, editor, saves |
| Collider | One hidden box | Collision, picking, shield geometry |
| Joint | Connection to parent | Structural damage, wreck splitting |

A joint can use its child’s part index. The root has no joint.

**Do not flatten parts into independent `DesignBox` records.** That would multiply HP, equipment, damage events and mass. It would also lose the attachment tree needed by the editor and wreckage.

This report proposes technical choices. Product decisions marked open remain open.

## 1. Current architecture verified

[BoxDesign.cs](/home/menno/Projects/prospect/src/Prospect.Game/World/BoxDesign.cs) owns immutable grid boxes and face mounts. It validates geometry, calculates the intact mass centre and reads design files through version 10.

[Blocks.cs](/home/menno/Projects/prospect/src/Prospect.Game/World/Blocks.cs#L602) constructs `HullDesign` from that data. It builds collision bounds, exposed faces, equipment indices, intact state and running sums.

[DesignBytes.cs](/home/menno/Projects/prospect/src/Prospect.Game/World/DesignBytes.cs) encodes version 7. It verifies SHA-256, validates the design, builds its shield, checks figures and requires byte-identical re-encoding.

[BlockStateStore.cs](/home/menno/Projects/prospect/src/Prospect.Game/World/BlockStateStore.cs) stores alive bits, HP, losses, running sums, collision counts, tanks, cargo and ore in packed memory.

[BuildDraft.cs](/home/menno/Projects/prospect/src/Prospect.Game/World/BuildDraft.cs) edits mutable boxes and mounts. Frozen `DraftCopy` exports through the same decode path as the server.

### Current limits

| Limit | Current value |
|---|---:|
| Design transfer | 32,768 bytes |
| Catalogue | 196,608 bytes, 8,192 estimated boxes |
| Live design | 910 blocks maximum before other admission checks |
| Shield | 32,768 vertices, 196,608 indices |
| Collision | 8,192 tree visits, 2,048 box tests, 256 contacts |

The 150,000-block content limit is a tooling ceiling. It is not the live admission limit.

Current versions verified in code are protocol **78**, world codec **23**, content evaluator **28**.

## 2. Part content

Add a shared `PartCatalog` in `Prospect.Game/World`. Load through `GameContent.Load` and `Shared(...)`.

Proposed files under `content/parts/`:

| File | Responsibility |
|---|---|
| `classes.json` | Joining classes, dimensions, allowed transitions |
| `roles.json` | Functional kinds, figure rules, scaling |
| `industrial.json` | Hull variants, geometry, nodes |
| `systems.json` | Engines, tanks, modules and service bays |
| `limits.json` | Part, collider, attachment and expansion budgets |

Keep material definitions shared. Reuse galaxy resource identifiers where they represent the intended materials. Introduce a material catalogue if manufactured materials differ from raw resources.

### Example definition

Illustrative schema and values only. No balance decisions implied.

```json
{
  "id": "industrial.fuselage.round",
  "role": "fuselage",
  "variant": "round",
  "family": "industrial",
  "model": "industrialFuselage",
  "sizes": ["S", "M"],
  "referenceSize": "S",
  "length": {
    "axis": "z",
    "minSteps": 1,
    "maxSteps": 12,
    "stepMm": 1000
  },
  "nodes": [
    {
      "id": "nose",
      "class": "$size",
      "atMm": [0, 0, 0],
      "rotationDeg": [0, 180, 0]
    },
    {
      "id": "tail",
      "class": "$size",
      "atMm": [0, 0, "$length"],
      "rotationDeg": [0, 0, 0]
    }
  ],
  "surfaces": [
    {
      "id": "top",
      "frame": "topDeck",
      "accepts": ["smallSurface"]
    }
  ],
  "boxes": [
    {
      "minMm": [-900, -900, 0],
      "maxMm": [900, 900, "$length"],
      "massShare": 10000
    }
  ],
  "figures": {
    "mass": 2,
    "hull": 150
  },
  "materials": {
    "iron": 8000,
    "nickel": 2000
  }
}
```

Use integer millimetres in authored geometry. Permit a small closed vocabulary of length anchors and size substitutions. Avoid an expression language.

The example’s named surface frame would resolve to an authored plane with origin, tangent axes, normal and bounded footprint.

### Definitions and evaluated parts

- `PartDefinition` holds authored data and allowed configurations.
- `PartRole` defines supported capabilities and scaling rules.
- `PartInstance` holds player choices.
- `ResolvedPart` contains immutable dimensions, figures, attachment frames and collider range.
- `PartPose` contains the evaluated ship-space orientation and translation.

Resolve configuration on a worker. A running hull refers only to evaluated arrays.

### Size classes and adapters

Store S, M and L as ordered content entries with widths of 2,000, 4,000 and 8,000 mm.

Joining nodes declare a class. Matching requires identical classes. An adapter provides two differently sized nodes.

A scalable part lists its supported classes. A fixed part lists one.

For each role and figure, allow an explicit table of ratios relative to the reference class. This avoids committing every role to area or volume scaling.

For length, support independent fixed and per-step contributions. Resolve all resulting geometry, nodes, mass and figures from the same configuration.

A size or length change revalidates the whole attached branch. Never silently delete incompatible children.

### Materials and geometry

Keep two independent distributions.

1. Material shares describe what the part is made of.
2. Collider mass shares describe where its mass lies.

Use integer shares totalling 10,000 for each distribution. Require positive total mass and valid dimensions.

Multiple colliders can approximate a complex silhouette. Explicit mass shares prevent overlapping approximation boxes from creating additional mass.

### Models and trim

Functional definitions reference a model builder and supported trim families.

Client visual data owns paint, panel dimensions, bevels, lighting and detail. Shared data owns dimensions, node frames, collision boxes and functional points.

A trim change must leave all simulation geometry and figures unchanged.

## 3. Bays and modules

Represent a service bay as a normal part with internal attachment slots.

```json
{
  "role": "serviceBay",
  "slots": [
    {
      "id": "a",
      "acceptsSizes": ["S"],
      "acceptsRoles": ["reactor", "battery", "gyro"],
      "frame": "slotA"
    },
    {
      "id": "b",
      "acceptsSizes": ["S"],
      "acceptsRoles": ["reactor", "battery", "gyro"],
      "frame": "slotB"
    }
  ]
}
```

The example illustrates two slots. Actual capacities are undecided.

A module declares its size, installation modes and compatible attachment interface.

| Mode | Placement |
|---|---|
| `bay` | Compatible internal slot |
| `external` | Compatible exterior node or surface |
| Both | Either installation |

Use explicit size compatibility. A larger bay can support smaller modules where its authored layout permits them.

If one large module occupies several smaller positions, author alternative slot layouts or occupancy masks. Reject conflicting occupancy in shared validation.

### Module ownership

Each module is a child part with its own index and figures.

The bay contributes its own structure, mass and consumption. Each installed module contributes its figures exactly once.

A reactor contributes generation. A battery adds storage. A gyro adds torque. A shield emitter adds capacity, recharge and demand. Drives retain the current one-drive-kind restriction.

Keep existing capability-specific aggregation where appropriate. In particular, [Modules.cs](/home/menno/Projects/prospect/src/Prospect.Game/World/Modules.cs) currently describes scanners. Its `ModuleSpec` is too narrow to become the universal installed-module type.

**Internal collision proposal:** author bay walls as separate hidden boxes around actual slot cavities. Modules occupy those cavities. This avoids overlapping solid bay and module colliders while retaining module HP and location.

Whether enclosed modules can be hit directly remains a product decision.

## 4. Ship tree and storage

### Canonical design

Use a flat array in depth-first preorder.

```text
Part 0  Cockpit
Part 1    Fuselage
Part 2      Service bay
Part 3        Reactor
Part 4        Battery
Part 5      Tank
Part 6        Engine
```

Each record stores its parent index. Computed `SubtreeEnd` gives an exclusive end index for the branch.

A branch becomes a contiguous range. Copying, moving, deleting and selecting branches become bounded array operations.

Sibling order must be canonical. Sort by attachment kind, parent attachment identifier, surface coordinates, child interface and local rotation. Reject duplicate occupancy. Preserve no incidental editor insertion order.

### Proposed design JSON

Use design file version 11 with a `parts` array.

```json
{
  "version": 11,
  "name": "Prospector",
  "class": "ship",
  "color": [0.42, 0.38, 0.30],
  "parts": [
    {
      "type": "industrial.cockpit",
      "size": "S"
    },
    {
      "type": "industrial.fuselage.round",
      "size": "S",
      "steps": 3,
      "parent": 0,
      "join": {
        "kind": "node",
        "on": "tail",
        "using": "nose",
        "rotationDeg": [0, 0, 15]
      }
    }
  ]
}
```

Surface joins add integer local coordinates. Bay joins identify a slot. Adapter node classes come from the definition.

Remove design-wide `blockSize`. Parts have real dimensions in metres.

### Wire encoding

Successor to `DesignBytes`, version 8.

Use little-endian fields, canonical identifiers from the shared catalogue and a count-prefixed part array.

One possible fixed record layout:

| Field | Bytes |
|---|---:|
| Definition, parent, parent interface, child interface | 8 |
| Size, trim, join kind, action group | 4 |
| Length steps, three degree angles | 8 |
| Surface U and V, signed millimetres | 8 |
| **Total** | **28** |

Use `ushort.MaxValue` for an absent parent or interface. Require unused fields to have one canonical value.

The header retains version, name, hull class and colour. Add declared part and expanded collider counts.

At 910 parts, records occupy 25,480 bytes. That fits the current transfer budget before further fields. Exact limits still require admission tests.

Definition ordinals must derive from a canonical ordering of stable IDs under shared content identity. JSON continues to use readable IDs.

Never encode derived poses, expanded boxes, equipment lists or evaluated stats.

Keep SHA-256, exact re-encoding and existing catalogue transfer mechanics.

### One validator

Introduce `PartRules` and `PartCompiler` in `Prospect.Game`.

Files, received designs and frozen drafts all call the same compiler.

**Structure**

- Exactly one root, with the required core capability.
- Parent must precede child. Canonical preorder and bounded depth.
- Known definitions, valid size, step count, trim and installation mode.
- Compatible interfaces, valid surface footprint, no duplicate node or slot.
- Whole-degree canonical rotations and legal action groups.

**Geometry and figures**

- Checked arithmetic before expanding procedural parts.
- Finite positive mass, finite capabilities, valid material and collider shares.
- No forbidden overlap between parts, including their descendants.
- Existing equipment caps, drive-kind and locator-kind restrictions.
- Bounded physical extent, collision work, shield work and encoded bytes.

Keep the current rule that a structurally valid ship may lack power, thrust or torque.

Draft previews can call allocation-free subsets of those same rules. Final Apply always requires full worker validation.

### Limits that must change

[BlockTransferRules.cs](/home/menno/Projects/prospect/src/Prospect.Game/World/BlockTransferRules.cs#L17) currently estimates catalogue boxes as `bytes / 27`.

That estimate fails as soon as a short part record expands to several colliders.

Track actual cumulative part and collider counts in the catalogue manifest and append messages. Validate declared counts before allocation and compare with resolved contents afterward.

Initially retain the existing live ceiling of **910 expanded colliders** and **8,192 catalogue colliders**, with separate part, depth, per-part collider and mesh-work ceilings. Raise only after measurement.

Update `DesignCatalogue`, `DesignDownload`, `DesignAppend`, `ServerEditor`, `ServerSave` and `GameContent.Load` together.

## 5. Deterministic rotation

Whole degrees make the input exact. They do not automatically make composite transforms deterministic.

### Stored orientation

Store three integer angles relative to the attachment frame. Define one documented composition order, handedness, zero direction and normal alignment.

Default editor snap is 15°. Simulation accepts every legal integer degree.

Never save an accumulated quaternion derived from editor manipulation.

### Evaluation

1. Build a 360-entry sine/cosine table using the double overload of [DetMath.cs](/home/menno/Projects/prospect/src/Prospect.Game/World/DetMath.cs). Derive cosine from the shifted sine. Set cardinal values exactly.
2. Construct rotation matrices in scalar double arithmetic with fixed multiplication order.
3. Compose parent pose, parent interface, join alignment, requested rotation and inverse child interface.
4. Resolve local collider centres and axes through the resulting pose.
5. Convert to runtime single-precision values once, relative to the design pivot.

Use scalar arithmetic for overlap admission, geometry ordering, quantisation and other discrete design decisions. Avoid platform trigonometry, SIMD dot products and implicit quaternion normalization in those decisions.

For very deep trees, bound depth and apply a specified deterministic orthonormalisation rule. Rebuild from stored angles every time.

Keep world positions `Double3`.

### Attachment transform

Using column-vector notation:

```text
childPose =
    parentPose
    × parentInterface
    × matingAlignment
    × requestedRotation
    × inverse(childInterface)
```

`matingAlignment` makes outward normals oppose.

A surface attachment supplies its frame and local U/V coordinates. A socket supplies an authored frame.

Exact restrictions on node tilt versus axial twist need agreement. Full unrestricted tilt can undermine flush joining.

### Symmetry

Mirror complete transforms using a reflection on both sides of the rotation matrix, with explicit corresponding attachment identifiers.

A reflected rotation alone cannot represent an asymmetric mirrored model. Allow definitions to name their mirrored variant and interface mapping.

Radial symmetry must define how integer angles are distributed when the requested count does not divide 360.

## 6. Hidden boxes and collision

Introduce immutable `HullCollider` records containing:

```text
PartIndex
LocalBoxIndex
Centre
HalfExtents
Orientation
BoundsMin
BoundsMax
```

`HullDesign` stores contiguous collider ranges per part.

Retain the existing median collision tree. Build it over conservative ship-space AABBs enclosing each oriented box.

```text
AABB half extent = abs(rotation matrix) × local half extent
```

Compute conservative outward-rounded bounds. Use stable collider index as the last sort key.

### Hull against hull — large

[BoxCollision.cs](/home/menno/Projects/prospect/src/Prospect.Game/World/BoxCollision.cs#L67) already implements the fifteen-axis separating-axis test for two differently oriented boxes.

Reuse it.

For each candidate, transform A into B’s collider frame using both hull rotations and both collider rotations.

```text
relativeRotation = transpose(Rb) × Ra
relativeCentre   = transpose(Rb) × (Ca - Cb)
```

Transform the resulting normal back into the required hull or world frame.

[GameContent.cs](/home/menno/Projects/prospect/src/Prospect.Game/World/GameContent.cs#L1018) also needs changes to pair queries, support distances, separation, contact surfaces, shield impact locations and lever arms.

The existing SAT routine alone is insufficient.

### Rock contacts — medium

`BoxCollision.Rock` already accepts an orientation.

Pass `hullOrientation × colliderOrientation`. Rotate the centre with the hull pose.

Update both the initial tree walk and the residual correction loop in [GameContent.cs](/home/menno/Projects/prospect/src/Prospect.Game/World/GameContent.cs#L705).

Preserve existing asteroid and scrape sampling. The existing finite-sample ridge limitation remains.

### Contact ownership — large

Maintain collider indices in narrow-phase scratch arrays. Convert to part indices for HP and alive masks.

Currently rock damage divides by contact count while applying damage through a unique block bitset. Several boxes belonging to one part would reduce damage incorrectly.

Use unique damaged-part counts or aggregate contact weights by owner before damage division. Keep the existing physical contact budget separate.

### State storage — large, high risk

[BlockStateStore.cs](/home/menno/Projects/prospect/src/Prospect.Game/World/BlockStateStore.cs#L496) assumes exactly `2 * blockCount - 1` collision nodes in packed-memory offsets.

`BytesFor` already uses the actual collision count, but `CollisionCountsOf`, `TanksOf` and padding calculations still assume one collider per block.

Add an explicit collision-node count to the state layout. Recalculate every offset and alignment from actual counts.

On part loss, decrement collision ancestors for every collider belonging to that part. The collision tree’s alive check must map leaf to owner.

Keep HP, loss revisions and alive words indexed by part.

## 7. Shield shell

**Very large change. Most difficult geometry dependency.**

[ShieldSurface.cs](/home/menno/Projects/prospect/src/Prospect.Game/World/ShieldSurface.cs) has 1,862 lines. Multiple independent optimisations depend on quarter-cell geometry.

| Existing path | Required change |
|---|---|
| `Begin` | Build bounds and local coordinates from transformed colliders |
| `Boxes` | Restrict volume-merging shortcut to proven aligned solids |
| `Flats` | Restrict integer coplanar face merging to aligned surfaces |
| `Discover` | Discover cells around oriented surfaces with bounded work |
| `Field`, `Distance` | Transform samples into each collider’s local frame |

Retain the sampled field, closing, mesh extraction, worker storage and intact-shell fallback.

For individual rotated boxes, compute distance in collider-local coordinates. With local growth `q`, use:

```text
d = max(abs(localPoint) - halfExtents - q, 0)
distance = sqrt(dx² + dy² + dz²)
```

The interpretation of `q` matters. Local box growth and the existing ship-axis cube growth are different for arbitrary rotations. Establish the intended shield contract with comparison fixtures.

Use a shared physical sampling scale instead of `design.BlockSize`. Specify margin, resolution and blend in content.

**Start with the sampled path for mixed orientations.** Recover rounded-box and large planar optimisations where geometry proves they apply.

Do not admit a design whose intact shell exceeds the shared storage or work budget. A damaged shell may keep the existing intact fallback.

Measure long diagonal trusses early. Scanning their entire enclosing AABB can turn surface work into volume work.

## 8. Mass, inertia and physical thrust

### Running sums — large

[BoxHullSums.cs](/home/menno/Projects/prospect/src/Prospect.Game/World/BoxHullSums.cs) uses fixed groups of 32 blocks and a binary sum tree.

Retain the tree and update granularity. Replace each input with a precomputed part contribution.

Compute dry mass, first moments and inertia from collider mass shares. Use actual part figures once.

For a rectangular mass element:

```text
Ilocal = m/12 × diag(y²+z², x²+z², x²+y²)
Iship  = R × Ilocal × transpose(R)
Iorigin = Iship + m × ((r·r)Identity - r×transpose(r))
```

Store six independent elements of the symmetric inertia tensor. Sum about the fixed design origin. Subtract the parallel-axis term at live COM.

The existing `Vector3 Inertia` represents diagonal values only. Arbitrary rotations introduce cross-axis terms even when the original box is symmetric about its local axes.

Update collision angular impulses and torque integration to use the inverse live inertia tensor.

Keep the original intact design pivot stable. Update `ServerEditor.ReplaceHull` to preserve the root’s world location when an edit moves the pivot.

### Equipment and propulsion — very large

[Propulsion.cs](/home/menno/Projects/prospect/src/Prospect.Game/World/Propulsion.cs) currently groups thrust by six directions and fuel. [Flight.cs](/home/menno/Projects/prospect/src/Prospect.Game/World/Flight.cs) consumes those aggregates.

That representation cannot describe off-centre or arbitrarily rotated engines.

Compile a bounded actuator list containing part index, application point, push direction, maximum force, fuel and power demand.

For each firing actuator:

```text
force  = direction × ratedForce × throttle
torque = cross(applicationPoint - liveCOM, force)
```

Use the same shared solver for server and prediction. Retain power, fuel, heating and speed rules where compatible.

Replace six-direction visual firing state with sufficient authoritative per-actuator information for remote plumes. Budget replication before selecting the encoding.

Flight-computer allocation and manual mode remain undecided.

## 9. Other consumers found

Size estimates are engineering judgement from code inspection.

- **Small** — local data or coordinate change.
- **Medium** — several methods and focused tests.
- **Large** — subsystem contract changes.
- **Very large** — core algorithm or editor replacement.

### Shared gameplay

| Files under `Prospect.Game/World` | Size | Change |
|---|---|---|
| `BoxDesign.cs`, `FaceMounts.cs`, `OpenFaces.cs`, `Mirroring.cs` | Very large | Replace grid placement, face occupation and reflection |
| `Blocks.cs`, `GeometryAdmission.cs` | Large | Separate part and collider arrays, remove exposed-face grid calculations |
| `BlockShapes.cs` | Medium | Retain box support, closest point and corner helpers, retire wedges |
| `ContainerSimulation.cs`, `FreeContainers.cs`, `Mining.cs` | Medium | Compose collider pose for container and ore contacts |
| `TargetPicking.cs`, `VisualDamage.cs` | Large | Local-space ray tests, owner mapping and collider-local damage |

### Cargo, drones and mining

| Files | Size | Change |
|---|---|---|
| `TractorReach.cs`, `TractorPath.cs` | Large | Replace grid planes and slab tests with transformed emitters, openings and OBB segments |
| `TractorSimulation.cs`, `TractorSimulation.Ore.cs`, `DroneFetch.cs` | Large | Remove grid-pivot conversions, use attachment frames |
| `DroneBays.cs`, `CargoEjection.cs` | Large | Transform hatch plane, clearance volume and exit trajectory |
| `CargoCatalog.cs`, `BlockStateStore.Cargo.cs`, `CargoTransfer.cs`, `SavedCargoRules.cs` | Large | Local rack dimensions, placement transforms and retained-part matching |
| `EditFuel.cs`, `OreBins.cs` | Large | Replace grid-overlap transfer rules with agreed part-retention rules |

`TractorReach.Clear` needs the same shared segment-versus-OBB primitive used by other gameplay visibility checks. Preserve its open-segment semantics and explicit exclusions.

Packing remains axis-aligned **inside the rack’s local frame**. A rotated rack does not require a new packing algorithm.

### Server and prediction

| Files | Size | Change |
|---|---|---|
| `ServerEditor.cs`, `ServerNewShip.cs` | Large | Root templates, pivot preservation, catalogue checks |
| `ServerDrones.cs`, `ServerHost.cs` | Medium | Bay matching and startup reservations |
| `ServerLasers.cs`, `LaserAim.cs`, `Laser.cs`, `LaserHeat.cs` | Large | Part indices, muzzle frames, gimbal directions and clearance |
| `ClientSession.cs`, `ClientWorld.cs`, `ClientWorld.Lasers.cs`, `ClientWorld.Ore.cs` | Medium | Replace mount-parent ownership and equipment references |
| `ServerHost.ScriptedFleetHurt.cs`, `ServerHost.ScriptedRam.cs`, `ServerHost.ScriptedRockScrape.cs`, `ServerHost.VisualBenchmark.cs` | Medium | Replace assumed box faces and axis extrema in fixtures |

Existing `HullDesign.Bays` identifies **drone bays**. Give service bays a separate index list.

### Client rendering

| Files under `Prospect.Client` | Size | Change |
|---|---|---|
| `Render/MeshBuilder.cs`, `Render/PartModels.cs`, `Render/PropulsionModels*.cs` | Very large | Authored model construction and cache keys |
| `Render/DamageMeshes.cs`, `World/CollisionSparks.cs` | Large | Deform authored meshes from part-local impact data |
| `World/HullVisuals.cs`, `World/WorldView.cs`, `World/ShieldPatch.cs`, `World/ShieldVisuals.cs` | Large | Rotated support, clipping, FTL stretch, contact previews |
| `World/CargoMotion.cs`, `World/CargoSlots.cs`, `World/ContainerHover.cs`, `World/WorldView.CargoMotion.cs` | Large | Local rack poses, openings, clamps and hover |
| `World/ThrustEffects.cs`, `World/WorldView.Turrets.cs`, `World/WorldView.LaserTurrets.cs`, `World/WorldView.LaserBeams.cs`, `World/WorldView.Tractors.cs` | Large | Model sockets, actuator state and transformed directions |

Picking needs special care during FTL. Apply inverse hull stretch to the ray before testing rotated collider coordinates. Stretching individual box dimensions along local Z gives incorrect results.

### Editor and interface

| Files | Size | Change |
|---|---|---|
| `BuildDraft.cs`, `ShipEditor.cs`, `EditorGeometry.cs`, editor sections of `WorldView.cs` | Very large | Replace grid editing with branch transactions and node snapping |
| `EditorFill.cs`, `EditorReadouts.cs`, `GhostMotion.cs`, `TractorPreview.cs` | Large | Preview resolved parts and shared placement rules |
| `EditorPalette.cs`, `EditorMenuPanel.cs`, `Screens.Editor.cs`, `ClientSettings.cs` | Large | Variants, classes, rotation snap and symmetry |
| `DesignStore.cs`, `DesignShelf.cs`, `DesignDialog.cs`, `DesignPanel.cs` | Medium | New design schema and metadata |
| `ActionGroupPanel.cs`, `ActionGroupStrip.cs`, `Screens.ActionGroups.cs`, `Screens.FuelCallout.cs`, `Screens.Ship.cs`, `Screens.Tractors.cs`, `CargoHoldView.cs` | Medium | Part references and rotated selection bounds |

Also update scripted paths in `App.cs`, `ExhaustRockCapture.cs` and machine-driven editor fixtures.

This inventory covers direct references found through design, grid, facing and geometry searches. Indirect consumers of derived figures still need compiler-guided auditing during implementation.

## 10. Model construction

Current [MeshBuilder.Hull](/home/menno/Projects/prospect/src/Prospect.Client/Render/MeshBuilder.cs#L39) generates visible box faces unless `PropulsionModels` supplies a specialised model.

[PropulsionModels.cs](/home/menno/Projects/prospect/src/Prospect.Client/Render/PropulsionModels.cs#L486) already supplies useful procedural construction and nozzle information.

[PartModels.cs](/home/menno/Projects/prospect/src/Prospect.Client/Render/PartModels.cs) already builds cached models on workers.

### Keep

- Worker construction and GPU installation lifecycle.
- Existing procedural engine, tank, rack, scanner and turret primitives.
- Material tagging, lighting and plume configuration.
- Catalogue mesh ownership and stale-job rejection.

### Replace

Introduce builders consuming resolved model dimensions and functional sockets in part-local coordinates.

```text
PartModelKey
    definition
    size
    lengthSteps
    trim
    visualRevision
```

Orientation and ship position are instance transforms. Identical parts share local meshes.

For intact ships, combine transformed models into catalogue meshes with recorded per-part ranges. For damage, rebuild surviving ranges or use cached part draws within measured budgets.

Remove the existing plain-box fallback for missing models. Hidden colliders never appear in the render path.

Prebuild required models before accepting a catalogue installation. Preview misses can keep the previous rendered ghost until the correct model arrives.

The current 96-entry `PartModels` cache and box-derived damage mesh budgets require measurement against the new variants.

## 11. Damage and wreck splitting

### State

Store immutable joint definitions with each child’s evaluated part.

Reserve runtime state for:

- Part HP and alive bit.
- Damage stage and functional degradation.
- Joint condition or remaining strength.
- Bounded authoritative impact records.
- Existing role-dependent fuel, cargo and ore state.

Do not introduce independent collider HP.

[DentProfile](/home/menno/Projects/prospect/src/Prospect.Game/World/VisualDamage.cs) currently identifies a block face with quantised U/V. Extend it with a collider-local identifier or replace it with quantised part-local contact coordinates and normal.

The latter better supports authored curved surfaces. Both choices affect wire and saved worlds.

### Connectivity

Replace [HullConnectivity.cs](/home/menno/Projects/prospect/src/Prospect.Game/World/HullConnectivity.cs) face searches with a preorder pass.

```text
For every live part in preorder:
    if parent is absent, dead or joint is broken:
        begin component
    otherwise:
        inherit parent's component
```

Use reserved component and mass arrays. Complexity becomes O(parts).

A joint-only break must trigger connectivity processing even if no HP or alive bit changed. Current `TickWreckage` watches the block loss revision. Add a structural revision or dirty flag.

### Preserve existing wreck machinery

[ServerWreckage.cs](/home/menno/Projects/prospect/src/Prospect.Game/Server/ServerWreckage.cs) already provides most of the required behaviour.

Keep original design references, partial alive sets, copied HP and tanks, owner-zero creation, COM point velocity, capacity checks and cleanup.

Preserve existing component selection policy until changed explicitly. A broken part producing multiple independent fragments needs a later representation decision.

## 12. Staged implementation

Every stage ends with `make check`. Run `make bench` for hot-path changes, `make bench-scans` for scanner changes and the relevant session, allocation and visual evidence.

No stage enables incomplete part gameplay in ordinary sessions.

### Stage 1 — part format and tree, data and tests only

Add `PartCatalog`, `PartDefinition`, `PartTree`, `PartRules`, deterministic poses, procedural expansion and canonical bytes.

Use test-owned example definitions. Exercise parsing, malformed trees, adapters, slots, class changes, angle composition and branch operations.

Existing ships and editor remain untouched.

**Versions:** no live wire, save or identity change.

### Stage 2 — rotated-box collision

Introduce the common oriented collider representation. Adapt existing boxes as identity-oriented colliders retaining their legacy wedge shapes during coexistence.

Convert collision tree ownership, state layout, rock and hull contacts, containers and picking.

Exercise synthetic multi-box parts and rotated fixtures through the shared simulation.

**Versions:** no wire or save change if old designs remain the only live input. Bump evaluator identity when live arithmetic changes.

### Stage 2b — shield and evaluated figures

Complete rotated shield admission, part-based sums, full inertia and stable pivot handling.

Keep old design input available. Test rotated parts on workers and through headless simulation.

**Versions:** evaluator bump for changed live evaluation. Shared content identity changes when part catalogues enter `GameContent.Load`.

### Stage 3 — physical thrust

Compile actuator arrays. Implement the agreed flight computer, off-centre forces, gyros and compact remote firing state.

Run existing ships through the shared flight model with converted actuator definitions.

**Versions:** protocol bump for firing-state changes. Evaluator bump. Save bump only if persistent flight state changes.

### Stage 4 — editor and end-to-end part designs

Add the new branch draft, node snapping, surface placement, class changes, symmetry, undo and authored previews.

Enable part designs through normal server validation, catalogue append, repair and replacement. Include a complete small industrial test ship.

Keep legacy stock ships temporarily functional through their existing editor.

**Versions:** design file 11, canonical bytes 8, protocol bump, world codec bump and shared content identity. Update design manifests, append messages, health and save limits.

### Stage 5 — industrial family and Prospector

Build the agreed S/M industrial set and replace the starting ship.

Convert or replace the mandatory `drone.json` and `work_drone.json` designs. [fleet.json](/home/menno/Projects/prospect/content/ships/fleet.json) currently requires all three catalogue entries.

Bring back cargo, scanners, drone bays and mining parts in their agreed second round.

Remove the legacy path once all required live designs, representative tests and benchmark scenarios use parts.

**Versions:** shared content identity. Bump protocol and save codec again if removing a temporary dual-format representation changes their contracts.

### Stage 6 — damage

Implement structural failures, crack stages, degradation and replicated visual deformation.

Replace face connectivity with tree connectivity. Test multiple breaks, detached equipment, wreck limits, save round trips and prediction correction.

**Versions:** protocol, save codec and evaluator bump.

### Stage 7 — sleek family

Add alternate cross-sections, models, compatible interfaces and trim.

**Versions:** shared identity when simulation definitions change. Visual-only additions need no protocol or save change.

## 13. Code retirement

| Keep | Adapt | Delete after cutover |
|---|---|---|
| `HullDesign` | Evaluated part arrays and collider ranges | `Cells`, grid-facing caches |
| `BlockStateStore`, `BlockSet` | Part-index semantics and collision storage | One-leaf-per-state assumption |
| `BoxCollision`, `HullField` | OBB frames and owner mapping | Legacy wedge branches |
| `BoxHullSums` reduction tree | Part contribution and tensor arithmetic | Cell-size and mount scaling |
| `DesignCatalogue`, `DesignStore` | New encoding and actual counts | Legacy conversion readers |

Replace `BoxDesign`, `DesignBox`, `DesignMount`, `FaceMounts`, `BuildDraft`, grid `Mirroring` and `OpenFaces` once their last live callers migrate.

Retain grid types needed exclusively for cargo packing under a cargo-specific name.

Remove block palette definitions and legacy placement controls together with the old editor. Keep shared flight and gameplay rules currently housed in `blocks.json`, moving them to appropriately named content files.

## 14. Verification targets

### Determinism

- Golden canonical bytes and collider poses across Windows, Linux and macOS.
- All 360 degree rotations, cardinal exactness and compound deep branches.
- Identical validator results for JSON, network and draft.
- Near-touching, reflected and nearly parallel geometry.
- Repeated edits without transform drift.

### Simulation

- Rotated hull against hull, rock, scraped rock, container and ore.
- Multiple colliders hit on one part, with conserved damage.
- Part loss removes every owned collider.
- Off-axis inertia, asymmetric engine loss and loaded rack COM.
- Detached branches retain HP, payload and point velocity.

### Admission and runtime

- Malformed counts, oversized expansion and catalogue exhaustion.
- Multi-collider packed-state alignment and prediction copies.
- Rotated shield budget, damaged fallback and long diagonal beams.
- Server edit, remote installation, repair and save round trip.
- Allocation probes and release benchmarks with realistic part counts.

Reuse existing `DesignBytesTests`, `HullSumsTests`, `SmoothShieldTests`, `EditorSessionTests`, `FrameOrderTests`, `WreckageTests`, `SaveLifecycleTests` and `CatalogueMeshTests` as regression anchors.

## 15. Risks and uncertainties

### Highest technical risks

1. **Shield admission.** Existing performance relies heavily on axis-aligned geometry and integer plane merging.
2. **Packed state.** Incorrect collider count offsets can corrupt tanks and cargo.
3. **Physical thrust.** Per-engine control affects prediction, remote effects and bandwidth.
4. **Migration order.** Current starting ship covers gameplay systems deliberately deferred from the first part set.
5. **Visual fidelity.** Hidden-box picking, authored silhouettes and damage locations can disagree.

### Not determined by reading

- Maximum practical rotated collider count under current shield work limits.
- Required visual mesh budget for the industrial family.
- Acceptable cross-platform tolerance for long stacked attachment chains.
- Bandwidth for per-actuator firing under populated scenes.
- Whether all current mining and cargo benchmarks can run against the first part-based Prospector.

No builds, benchmarks or game launches were performed. This was a read-only design study.

## 16. Product decisions needed

### Before format implementation

1. Which parts can be roots or carry the mandatory core capability?
2. Which rotations are legal at rigid nodes, surfaces and internal slots?
3. Which bay sizes, layouts and module occupancy combinations exist?
4. How does each role scale across classes and length steps?
5. Which materials exist, and are they raw resources or manufactured goods?

### Before gameplay integration

1. How does the flight computer distribute thrust, and what remains when switched off?
2. How are joint strengths, loads and failure thresholds calculated?
3. Can enclosed modules be damaged independently of their bay?
4. What survives moving, resizing or replacing a loaded tank, rack or bay?
5. Does the new Prospector temporarily lose second-round systems, or does the old starting ship stay until those systems return?

### Before advanced damage

Confirm tree-based wreck splitting, fragment representation and whether crushed collider sets are ever required.

**Recommended first milestone — prove the tree, deterministic transforms and bounded collider expansion with data and tests only. The first major feasibility test is a rotated, multi-box industrial hull passing collision and shield admission under existing budgets.**