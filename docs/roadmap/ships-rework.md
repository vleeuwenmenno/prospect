# Ships: the rework

Agreed 2026-12-15. Ships stop being built from blocks and are built from parts.
This page overrides [direction](../direction.md), [blocks at scale](../blocks-at-scale.md) and
[the mining rework](mining-rework.md) where they differ.

## Why

- Ships look like boxes on boxes.
- Building by placing and stretching blocks is tedious.
- References for feel: Kerbal Space Program and Kitten Space Agency (parts, nodes, symmetry), Star Citizen
  (bays and modules). References, not clone targets.

## Focus

- Now: good-looking ships, a good editor, good parts.
- After that: mining, trading, hauling, combat, building.
- Stations and wrecks as world content wait for the part system and its parts list.

## Decided: what a part is

- A ship is a tree of parts. Each part hangs on one parent.
- A part has an authored model: what the player sees.
- A part has hidden boxes: what collides, takes damage and shapes the shield. They are never drawn.
- A part has attach nodes: where other parts snap on.
- A part has figures: mass, thrust, power, capacity.

More:

- Models are generated in code first. Importing model files comes later, as an option.
- A part declares what it is made of, as shares of its mass. Nothing charges for it yet. Building and repair
  cost will come from it.
- Old ships, saved designs and saved worlds do not survive. The Prospector is rebuilt from parts.
- The block editor goes once the part editor replaces it.

## Decided: kinds of part

- **Authored parts** have a fixed shape per size class.
- **Procedural parts** stretch along their length in whole steps. Their cross-section stays a size class.
  Fuselage, truss, tank. They are the option for power users, not the default.
- **Variants.** A part has a role (engine, reactor) and a variant (model and figures). Many variants may share a
  role. A new variant is data and a model builder, never a new rule.
- Start small: few parts, generic ones welcome. Variety comes later.

## Decided: size classes

- Every joining face has a size class: XS, S, M, L. XL later.
- Classes are content, not code: XS 1 m, S 2 m, M 4 m, L 8 m across for now.
- The same class joins flush. An adapter part goes between classes.
- No free scaling. A part that allows it steps up or down a class; its model is rebuilt and its figures follow
  a rule in content.

## Decided: bays and modules

Reference: Star Citizen's components.

- Internal systems (reactor, battery, gyro, shield emitter, FTL drive and the like) are modules.
- A bay is a part that holds modules. Bays and modules have sizes.
- A bigger module needs a bigger bay.
- Some bays hold one module, some hold several.
- Some modules also run outside a bay, mounted in the open: that looks industrial. Some require a bay.
- A bay can be closed (decided 2026-12-19): doors or covers over its modules, for a cleaner hull.
  The player chooses it for each bay in the editor. Built: "Options as built".
- A cover is the look only: hidden boxes, mass, shield shell, collision and figures are the same open or closed.
- Module bays only. Drone bays, racks and hoppers get working doors with stages of their own.
- A closed bay covers every slot, empty ones too. An open one shows them as before.

## Decided: styles

- A style is a family of hull parts with its own cross-section and paint.
- Two families: industrial (trusses, exposed tanks, radiators) and sleek (faceted hulls, flush panels).
- Families may be mixed on one ship. Functional parts are shared, with a trim per family.
- Industrial comes first.

## Decided: rotation

- Parts turn as in Kerbal Space Program, with angle snap.
- Angles are whole degrees, so every machine gets the same ship. Default snap 15 degrees; finer steps exist.
- Collision learns rotated boxes for this.

## Decided: physical thrust

- An engine pushes at the place it sits. Thrust off the centre of mass turns the ship.
- Turning comes from thrusters and gyros together.
- A flight computer picks which thrusters fire to give what the pilot asks. It is on by default and the pilot
  can switch it off.
- The editor shows the centre of mass and the centre of thrust, and warns when they are out of line.
- A ship that loses an engine pulls to one side.

## Decided: damage

- **Tearing is real.** Joints between parts have a strength. Overload breaks the joint; the branch flies off as
  a wreck.
- **Cracking is real, in stages.** Intact, cracked, broken. A cracked part shows fractures and works worse: an
  engine loses thrust, a tank leaks. A broken part splits into fragments.
- **Bending is seen, not collided.** The model crumples where the server says it was hit; every player sees the
  same dent. The hidden boxes do not bend.
- Damage weakens: a cracked part tears sooner (P12b).
- **A dent weakens nothing (2026-12-22).** It is look only, and no joint holds less for it. A crack does.
- **Stronger S joints instead (2026-12-22).** The owner chose them over dents that weaken. S holds 3,200, a third
  more, so a bare Skiff rammed at 50 m/s seldom snaps. Built: "P12a as built".
- **Joints are rigid (2026-12-21).** A ship never flexes, sways or wobbles, however long it is. No floppy rockets.
  A joint holds fully or it breaks; there is nothing in between.
- **Crashes come first (2026-12-21).** They are the main thing that breaks a joint. Weapon hits come second.
- **Ramming is never the best weapon (2026-12-21).** A giant ship does not kill a small one in one ram at normal flying
  speeds. It cripples it, and the small ship's pilot keeps a chance to get away.
- **The escape drone is that chance (2026-12-21).** A small ship that snaps may be dead in the water.
- **One crash can only spin a ship so fast (2026-12-21).** A limit, as content. Built: "P12b as built".
- **The escape drone waits a second or two between launches (2026-12-21).** Never after losing a ship. Built: "P12b as built".

The rules that hold ramming down. The figures are tuned by a test in which a giant wedge rams small and equal ships:

- The shock runs through both ships, so a long wedge can snap its own spine.
- A joint's strength comes from its size class only. Heavier parts do not make a stronger ram.
- Shields take the shock first. A joint feels only what gets through.
- One crash has a cap on the damage it does. More mass or speed past it adds nothing.

## Decided: the editor

- Pick a part, drag it near a node, it snaps on.
- Small parts attach to surfaces.
- Symmetry: mirror and radial.
- Grabbing a part takes its whole branch.
- Undo, copy and saved designs stay.

Agreed 2026-12-17.

- **Where you build: in place, for now.** A ship is edited where it floats, as today.
  Later a ship is edited at a shipyard and a station in place. Neither exists yet.
- **Camera: as in KSP.** It orbits the ship; the wheel zooms.
- **Turning a held part: KSP's keys.** WASDQE turn it in steps, Shift turns it in fine steps.
- **Snapping: as in KSP.** Angle snap is a toggle; node snap and surface attach work as there.

Agreed 2026-12-19.

- **A part's options: right click, as in KSP.** A right click on a part opens its options: toggles and
  selectors with several choices. A bay's open or closed is the first. Built: "Options as built".

Said 2026-12-19, in brainstorm. The direction is decided; how is under "Open attachment choices".

- **Turrets are freely placed.** A laser, a tractor beam or a scanner goes anywhere on a part's outer faces.
  Snapping to a pad is optional. It also goes on an adapter plate.
- **Adapter plates.** A plate goes on a part and gives it a place to mount things.
- **More attachment points.** Parts get more nodes, so a ship can grow from them.

### Decided attachment choices (2026-12-19)

- **Round parts take no turret directly.** A part that looks round (a tank) needs a flat seat plate first.
  Its hidden box is square, so a turret on the box face would float.
- **Pads stay as marked spots.** With SNAP on, a turret near a pad jumps to its centre. With SNAP off it is free.
- **A hardpoint plate branches sideways.** It gives a stack node on a part's side, so a fuselage or truss can
  start there, as KSP's radial attachment does. S class only at first.
- **Plates are parts.** They have mass and hull points like any part, and will cost resources later.
- **First plates:** flat seat, tilt wedge, hardpoint. One seat into several and a change of size class come later.

### Attachment round as built

- A surface part can sit on any exposed box face of a cockpit, fuselage, service bay, rack, hopper, bin, adapter or drone bay.
  Tanks, trusses, engines and tail caps take only plates on their faces.
- Hold a part to outline the face. SNAP takes it to the centre of a matching pad. Turn SNAP off to place freely.
  A wrong size for a pad can still fit the face. A refusal keeps the ghost and names the reason.
- The foot must fit on one face. Slide stops at the last whole step that fits.
  Rotate, mirror and radial use the same surface frame as the server.
- Files keep the box, side and whole millimetres from the face centre. Old pad placements keep their offsets.
  Changing the box, side or either offset changes which part survives an edit.
- The rules accept plates. The plate models and their extra nodes are separate work.

### Part sizes: to come back to (said 2026-12-19)

- Some parts should be much smaller. Beginner ships should be pretty small.
- The sensor part is huge and never needs to be.
- Existing S and M parts are not resized until the owner says which and how far.

### Decided: the XS class and a small starter (2026-12-20)

The owner flew the 22 m Starter: "looks huge, like a late game ship", "VERY clunky".

- **A new class, XS**, about half the width of S. Its parts are tiny.
- **An XS cockpit has the basics built in**: a small reactor, a battery and a gyro. No service bays on a beginner ship.
- **An XS drive unit**: tank and engine as one short part.
- **The Starter is rebuilt from XS parts**: about a fifth of its length now, 4 to 5 m, about ten parts.
- **Mass follows size.** Service bays and separate modules are the upgrade path, on S and M.

### Decided: skins (2026-12-20)

- The owner wants parts "more flush and clean. More like Star Citizen", as a skin.
- A skin is a look only: the same hidden boxes, nodes, figures and cost. Never a second set of rules.
- Two skins to begin with: industrial (what exists) and sleek (flush panels, faceted hull, little exposed detail).
- Built as a part option that shows (`PartOption`, chosen in the right-click panel), so files, the wire and saves keep it.
- This replaces "the sleek family" as a set of separate variants. A variant still means other figures or nodes.

### Next after XS: XS modules in bays (owner's idea, 2026-12-20)

- One S service bay houses about four XS modules: scanner, shield, battery and the like.
- It is the slot rule that exists (an M bay takes two S modules), one class down.
- Not built. It follows the first XS parts; the slot counts for S and M bays are then to be settled.

### Open: XS and skins

Built as recommended (see "XS and skins as built"); the owner has not yet looked and said yes:

- FTL and shield on the XS Starter. Built: one small clip-on hyperspace drive, no shield.
- Which skin the Starter ships in. Built: sleek.
- One skin a ship, or one a part? Built: a part, with Whole ship in the right-click panel.
- XS width. Built: 1 m, half of S.
- The cockpit's built-in reactor, battery and gyro. Built: 2 MW, 12 MJ, 3 kN·m.

Still open:

- More XS parts (a fuselage, a tank, a bay of its own size). None built: the Starter needs none.
- An XS shield, and whether a beginner ship should have one.

### Open attachment choices

- How close should a pad attract the pointer? Built: its rectangle plus the existing snap reach.
  Recommended: keep this until tested with the new pads.
- Which part of a tilted foot must fit? Built: its base projected onto the face after turning.
  Recommended: keep the base test so a barrel may extend past the edge.
- **Wedge angles.** Built: S plates at 15°, 30° and 45° as separate cards.
  Recommended: keep all three until pilots have tried aiming from them.
- **New pads.** Built: tank sides, fuselage roofs and bellies, and the undersides of racks, bins and hoppers.
  Recommended: keep those spots clear of intakes and openings.
- **S truss.** Built: two offset S sockets 0.5 m either side of centre on the same tail flange.
  Recommended: use one at a time. Two straight S sections there would overlap.

### Plates and nodes as built

Search **plate** in Structure. Each plate has its own mass, materials, collision boxes and hull points.

- The flat seat (S or M) gives equipment a level pad on a tank.
- A wedge gives an inclined pad. Four steps keep its hidden boxes below the mounting plane.
- The S hardpoint gives a stack joint facing out from the pad. Destroying it releases the surviving branch as one wreck.
- The S truss gets `tailPort` and `tailStarboard`. The M fuselage gains `roof`. Both fuselages gain `belly`.
- Tanks gain `port` and `starboard`. Cargo racks, ore bins and ore hoppers gain `belly`, clear of the top opening.

The capture ship `content/parts/outrigger.json` has two hardpoints, a laser on a tank seat and a tractor on a wedge.
A pad on a part whose faces take only plates (a tank) takes only plates too: a turret there needs a seat first.

JSON examples name their nodes. Adding nodes changes sorted indices in binary records.
The catalogue changes the network and save identities. Face placement moved the record layout to version 3.

## Starting set

Industrial family, classes S and M.

Hull:

1. Cockpit nose
2. Fuselage (procedural length)
3. Adapter S to M
4. Truss (procedural length)
5. Tail cap

Function:

1. Main engine
2. Thruster block
3. Tank (procedural length)
4. Service bay
5. Modules: reactor, battery, gyro, shield emitter, FTL drive

Cargo racks, turrets, scanners, drone bays and mining parts return as parts in a second round.

## Order of work

1. Part format and tree: data and tests only.
2. Collision with rotated boxes.
3. Physical thrust and the flight computer.
4. The part editor: nodes, snap, symmetry.
5. The industrial family and the rebuilt Prospector.
6. Damage: joints, crack stages, visual bending.
7. Sleek skins for XS, S and M ship parts (see "S and M skins as built").

A step is seen working before the next starts, as [the mining rework](mining-rework.md) already demands.

## Stage 1 as built

- Only tests load the [example parts](../../tests/Prospect.Tests/fixtures/part-catalog.json) and [ship](../../tests/Prospect.Tests/fixtures/part-ship.json).
- Each supported size has its own figures and boxes. Length steps move end anchors along local +Z.
- A bay uses one slot layout at a time. The first module selects the layout by size.
- `PartRules` checks edits, JSON and hashed bytes. A branch occupies one range in the ordered tree.
- Poses use whole degrees from 0 to 359. Local X tilt comes first, then Y tilt, then Z twist.

## Models as built

The workshop draws the industrial set, classes S and M, as code-built models.

- **Where.** Catalogue `content/parts/industrial.json`, example ship `content/parts/prospector.json`,
  look `content/visuals/ship_parts.json` (`ShipPartLook`). Builders: `PropulsionModels.ShipParts.cs`, shared
  pieces `PropulsionModels.ShipKit.cs`.
- **Shared since P1.** The catalogue is in the network identity. The models and look stay on the client.
- **Pure.** A model is a function of the resolved part (class, length, nodes, boxes) and the look. Built on workers.
- **Bounds.** Structure stays inside the hidden boxes; details reach past them by at most `detailMargin` of half
  the class width.
- **Seen.** `--part-sheet [--part-class S|M]` and `--part-ship <file>`, with `--part-camera`. Tests: `ShipPartModelTests`.

The renderer takes part poses from a tree or draft and groups instances by model.
Workers build each size and length once per cache entry. A new length shows the nearest finished one until it is ready.
Captures show selection, hover, accepted and refused branches, symmetry and dry centre of mass.
Free compatible nodes show as rings for stack joints, diamonds for surfaces and squares for slots.

Choices made here, not by an earlier decision:

- **Section.** Every hull part is a square with cut corners (`chamfer`), the same outline for a whole class.
- **Joints.** A stack face is a flange: a rim of that outline in the joint's plane round a recessed port. Two parts of
  one class meet rim to rim, flush.
- **Surface nodes.** Each sits on a striped pad, so a part set there stands flush on it.
- **Nodes.** The M truss carries two S tail nodes for twin engines. Fuselages have fore and aft side nodes,
  0.6 m in from each end, and are at least two steps long.
- **Interiors.** A tank is one vessel (S) or a cluster of four (M) in an open frame. A service bay has an open top and a common socket plane.

Modules in [the example ship](../../content/parts/modules.json), built by `PropulsionModels.Modules.cs`:

- The S bay holds a shield emitter with a segmented dish and a lit feed.
- The first M bay holds a reactor with a finned core. A bank of FTL coils sits on each outer wall.
- The second M bay holds two S modules side by side, a spoked reaction wheel and a battery with bus bars.
- All five come in S and M. The same cradle exposes its coolant lines and radiator outside a bay.
- The capture catalogue allows both mounts for comparison. Mass and ore shares are sample values.

Round two is capture only. `PartShowcase` adds `industrial_round2.json` to a private copy for sheets and [the hauler](../../content/parts/hauler.json).
The workshop and server keep the P1 catalogue.

- The rack and sealed bin grow in metre steps. The rack, hopper and drone hatch open upward.
- Both turrets use the block models on industrial feet, frozen straight out from the skin.
- The gas dome, asteroid dish, two locator variants and sensor mast mount on surfaces.
- Mass and ore shares are examples. Cargo, mining, drones and scanning still need P6–P9.

Left out: models above M and the rules for which modules need a bay to run.

## Stage 2 as built

Collision knows turned boxes. Nothing a player sees has changed.

- One solid for both kinds of ship: `HullCollider`. A block is one unturned solid. A part's hidden boxes are solids at its pose.
- The collision tree, hull against hull, rocks, loose containers, ore chunks and picking all read solids.
- A contact names an owner and a box: the block and 0 on a block ship, the part and its box on a part ship.
- Block ships keep their old arithmetic and collide the same to the bit. `CollisionRecordTests` holds hashes recorded before the change.
- A contact with a part ship in it uses plain arithmetic in a fixed order. `ColliderTests` holds it.

Part ship against part ship (`HullSim.TouchSolids`):

- **Search.** The two collision trees are walked together (`BoxCollision.PairWalk`). Two long ships that touch at
  their tips test the solids at the tips, not every solid against every other. A node of the first tree is
  looked at once.
- **Point.** The contact acts where the two solids overlap: the middle of each solid's edges inside the other
  (`BoxCollision.Overlap`). A hit on the tip of a long box turns it; a hit through the middle does not.
- **Block ships** keep the middle between the two block centres, to the bit.

The point of a contact, in detail:

- **Graze.** A touch too shallow for any edge to count is looked at again with room for rounding given to both
  solids (`Graze`). A wide face laid on an edge is said to touch at the edge, not at the face's middle.
- **Bound.** The point lies in both solids, grown by the contact's depth and that room: 0.1 mm for 30 m solids.
- **Wedges.** A wedge's edges are the box edges it keeps and the two its slant makes across its ends.
- **Last resort.** With no edge found at 64 times that room, the point midway between the solids' nearest
  points (`Nearest`). No test pair has reached it.

Fast ships (`HullSim.Meet`, `Meeting`):

- **Stride.** A tick's flight is walked in strides of a quarter of the two thinnest sides, of the solids the
  flight brings together. A thin aerial at the far end of a ship no longer shortens every stride.
- **Limit.** At most 32 strides a tick (`collisionStrides`). Two solids are sure to be caught while the path
  between the hulls in a tick is under eight times their two thinnest sides together.
- **Never none.** Solids too thin to count strides for get all 32 (`HullSim.Strides`): the path is compared
  with 32 strides' length before the count is made a whole number.
- **In figures.** Two plates 0.1 m thick: 1.6 m a tick, 96 m/s. Two 1 m boxes: 960 m/s. Faster than that, thin
  solids can pass through each other.

Rocks, for a part ship (`HullSim.Strike`):

- **Search.** The push out of a rock walks the tree about the rock and marks the solids near it (`HullSim.Free`).
  A ship of thousands of solids is freed whichever of them are in the rock.
- **Order.** The marked solids are moved clear one after another in the ship's own order, as a block ship's
  blocks are. The tree's order would hang on how the solids happen to lie.
- **Looks.** Every pass of the push out has its own looks at the tree (`collisionTreeVisits`, 8,192). The
  bounce's search before it spends none of them.
- **Block ships** look at their blocks one after another, as before, to the bit.

Limits of the push out:

- **Marks.** The marks hold 32,768 solids. A ship of more looks at all of them, in order, until its tests run out.
- **Reach.** A pass reaches about 4,000 solids inside the box about the rock. Any beyond are not moved clear.
- **Passes.** At most 32 a rock a tick (`collisionStrides`), and 2,048 tests in all (`collisionBoxTests`).

Refused (`BoxCollision`, `ArgumentException`):

- A solid with a half extent that is zero, negative or not a number.
- A centre that is not finite, or a turn that is not a unit rotation.
- Solids out of owner order, the first included: it is the first solid of owner zero.
- All of this is checked before anything is sized from it.

Tests:

- **Records.** `CollisionRecordTests` holds 19 hashes. The 8 new ones have a shield up or a scraped rock. They
  were recorded by running the same scenario code on the commit before stage 2 (d9c7313), Release and Debug.
- **Unturned oracle.** A part ship of unturned solids against the same block ship. Rock, cargo and ore: the whole
  flight. Hull against hull: the first contact only, since the point of contact now differs on purpose.
- **Rotation oracle.** The solids turned one way and the hull the other must fly the same. It holds the scraped
  rock for part ships. Block and part ships round a turn into the rock's frame differently, and in a pit that
  flips a corner between a wall and a facet.
- **Scale.** `ColliderScaleTests`: two ships of 1,000 solids, 500 m long, pass close or touch at their tips.
- **Point.** 115,000 touching pairs, 70,000 of them grazing: cubes, rods, plates to 30 m, sheets thinner than
  the room for rounding, wedges. The point is within both solids by the bound above. In `ColliderTests`.

Cost, measured (Release, one core, microseconds a step):

- **Two ships of 1,000 solids.** Passing close: 84 before, 0.3 now. Tips touching: 12.3 before, 5.2 now.
- **Two part ships of 256 solids in broad contact.** 7 to 23 % slower than before the real point. The review's
  follow-up took 3 to 5 % of a step back: a result is turned out of a solid's axes once, not three times.
- **Wedges on a part ship.** 0.4 to 2 % slower than before the follow-up: the slanted end edges are counted.
- **A part ship of 256 solids pressed into a rock.** 1 to 5 % slower than before the follow-up: passes of the push
  out that used to be cut off now run.
- **Block ships.** Within 2 % of the commit before stage 2, and within 1 % across the follow-up: the noise.

How it is measured:

- **Probes.** `CollisionCostProbe` for block ships, `PartCollisionCostProbe` for part ships. Set
  `PROSPECT_COLLISION_COST` to a file.
- **Runs.** Several processes a build, in turn, on one core. Medians are compared.
- **Compiled code.** `DOTNET_TieredCompilation=0`. Without it the first case of a run is measured on code the
  runtime has not optimised yet.

Not built yet:

- Only tests make a part ship: `HullDesign.WithColliders` puts a tree's solids on a block design, one block a part.
  The blocks lend mass and hit points.
- The shield shell, flight, wreck splitting and drone bays still read blocks.
- A lost part takes its own boxes away. The parts below it stay.
- The wire, saves and the content identity are unchanged.

## Stage 2b as built (mass)

`PartMassSums.Refresh` gives live tonnes, centre from the command pivot and all six inertia entries.
Only tests use it. Playable ships still use block figures.

- Each hidden box carries its catalogue mass share. Its pose turns its inertia into design axes.
- A changed owner bit rebuilds one group of 64 parts and its ancestors. Fuel is added in tank order.
- Each sum keeps inertia about its own centre. Losing parts gives the same bits as rebuilding from scratch.
- `InertiaTensor.Solve` turns torque into angular acceleration. An empty hull gives zero.

Decided 2026-12-17:

- `mass` is dry tonnes. A tank's `capacity` is tonnes of fuel at full fill.
- Fuel sits where the tank's own mass sits, at every fill. No sloshing.
- Only a tank gains mass from what it holds. Other roles' capacities add none for now.

Release timings from `PartMassTests.RefreshCost` with `PROSPECT_MASS_COST` set to a file, one core:

- 1,000 parts, 8 tanks. Full rebuild 19.01 µs, one owner change with drain 1.63 µs, drain alone 0.20 µs.
- 5,000 parts, 40 tanks. Full rebuild 95.20 µs, one owner change with drain 2.24 µs, drain alone 0.95 µs.

## Stage 3 as built

`PartFlight.Step` flies a part tree. Block flight is unchanged.
Since P1 it also flies part ships in sessions: see "P1 as built".

- `PartDrives` compiles each nozzle from its part pose. Local +Z is exhaust. The engine has one outlet and the thruster block five.
- Each tick uses the surviving parts and tank levels. The lever runs from the live centre to the nozzle.
- Actual throttles set the push, turn, power and proportional tank drain. Rotation carries angular momentum into the new axes.
- `PartCatalog` refuses an outlet outside its part's boxes, and a tank too large for a whole tree of them to fit the totals.

How the throttles are found (`PartAllocator`):

- It is the best answer to force and torque together, not an approach to it in passes.
- It solves six prices, one per force and torque axis. A jet's throttle is the price along its push, cut to 0 and 1.
- Newton steps with an exact line search find the prices: 11 in the median, 40 at most in 150,000 random orders, 48 allowed.
- A wheel is free up to its limit. Opposed jets stay shut.
- Nothing is kept from the tick before.

Coming to rest:

- The dampeners brake each axis as hard as it can. If that would add speed, they brake straight against the drift.
- If that adds speed too, the jets only brake and the wheels alone take the spin.
- A turn key comes first: while one is held, turning may add to a drift.
- So with a working gyro and no turn key they never add speed. Without one they may, below 1 cm/s, to end a spin.
- Spin under 1e-5 rad/s goes to exactly zero, only with power, a jet or wheel against it, and no key held.

Power, loss and replay:

- A flat battery cuts only the jets. The wheels keep their share and answer what the jets really give.
- `PartFlight.Lose` takes parts away and moves the mass centre and its velocity at once. Nothing else may remove a part.
- `PartFlight.Restore` takes `Motion`, the live parts and the tank levels, and gives the same bits from there on.

Tests run on frozen rules and parts in `tests/Prospect.Tests/fixtures` (`part-flight-*.json`).

- `PartFlightTests`: two 10,000-tick records with replays from new hulls, losses, power, rest, catalogue limits.
- `PartSteeringTests`: long haulers and lopsided ships against a slow reference solve, within 2 %.

Release, one core, 8 / 32 / 128 jets, microseconds. Medians of `FlightCost`.
Set `PROSPECT_FLIGHT_COST` to a file and `DOTNET_TieredCompilation` to 0.

- Allocation alone took 1.3 / 4.2 / 14.7. The full step took 2.2 / 4.0 / 14.0.
- Random keys on random lopsided ships of up to 122 jets: median 23, 99 % 59.
- Braking such ships of up to 127 jets may solve three times: median 24, 99 % 117.

Known limits:

- A ship without a gyro whose jets cannot brake without turning it may never come to rest.
  Of 400 random ships, 48 still moved after a minute. None of them had a gyro.
- A jet a million times weaker than the ship's strongest gets too little throttle. No catalogue part comes near that.

## Stage 4 as built (part workshop)

Open **Part workshop** in a private local game. The draft floats where the flown ship is.
The player starts with the Prospector. Load also offers a single S or M cockpit.
There is no Apply. Flight, the server and saved worlds still use block ships.

- Pick a card or branch. A green copy fits, a red one does not. Click empty space to park.
- Use Slide, Rotate or Length on attached parts; clicking a part selects it in place. Each drag is one undo step.
- Slide shows double-ended U and V arrow handles on surface attachments and explains when a selected part cannot slide.
- Designs in `designs/parts` use `PartBytes` JSON. Loading is one undo step. Loose branches stay out of files.
- See the [controls](../controls.md#part-workshop). Only the industrial variant ships.

Layout, matching the block ship editor:

- Left panel: category icon rail, search, part cards with S/M chips and TOOL, SYMMETRY, SNAP rows below.
- Right panel: aligned SHIP, RAW ORE, HAND rows and wrapped WARNINGS; clicking a warning button goes to the next part.
- Bottom bar: centred status line, key hints and Save…, Load…, Undo, Redo and Leave.

What the screen promises:

- A grabbed group shows its own symmetry. Your setting is back when the hand is empty, unless you changed it meanwhile.
- The bar says how many symmetry copies did not fit or stayed behind, and why an edit was refused.
- A cancelled card drag stays cancelled until the button is up.
- A tool key never empties the hand.
- Closing the window waits for a save, then asks about unsaved work. A stuck disk never holds you.

Card titles, descriptions, swatches, figures and group tips are data: `cards` and `groups` in `content/visuals/part_editor.json`.

The screen sends gestures to `PartDraft`.

- Start with a `PartTree`. Every committed ship goes through `PartRules`. Indices belong to one revision.
- `Tree` is the attached ship, without what is held. `PartBytes` reads and writes it as bounded version 3 JSON or hashed bytes.
  Version 2 files keep their options. Version 1 files take each first choice.
- `Load` puts a saved design in the open draft as one undo step.
- A refusal leaves the ship and history alone. A refused `Drop` moves the ghosts like `Check`.
- `TreeChanged` comes last in every call, and only for another ship.

Holding a part:

- `Hold`, `Paste`, `Grab` and `TakeLoose` start a drag. A grab takes the whole branch and its linked copies.
- `Drop`, `Park`, `Discard` or `Cancel` ends it. `Discard` throws it away as one undo step.
- `SetSymmetry`, `HeldAngles`, `SetFace`, `CycleFace`, `ResizeHeld` and `ReplaceHeld` update the ghosts immediately.
- A grabbed part starts with its own symmetry, face and angles.
- `PartAngles.Turned` adds a step about an axis, for the turn keys.

Ghosts:

- `GhostCount`, `GhostResult`, `GhostParts` and `GhostPoses` give every copy, the leading one first.
- Every part always has a pose: at its joint, at the joint that refuses it, or in space.
- `Snap`, `Check` and `Drop` use one plan. Only the final file size check can still refuse the whole drop.
- `FreeNodes` lists the joints open to what is held, or all open ones. It leaves the ghosts alone.

Snapping:

- `Snap` takes a ray, a reach in radius per metre of distance, and the pivot to float at.
- A joint takes the part of the wanted turn it allows: a slot none, a stack the twist, a surface all.
- A bay favours the nearest slot matching the module's class, even when occupied.
- A joint in sight that fits wins, then one in sight that refuses. A hidden one is the last choice.

Symmetry:

- Mirror looks across a command plane. Radial turns round the parent's local Z axis for 2, 3, 4, 6 or 8 placements.
- A group lives on the ship or in one parked assembly. Each member has its own ordinal; none sits inside another's branch.
- When part of a group breaks or moves away, each subset of two or more that still holds stays linked. Leftovers become single.
- A turn can remap a mirror plane on the ship. Mirrored parts and rings of 2 or 4 match to the millimetre; rings of 3, 6 and 8 round both ends and match within √3 mm. The nearest node wins; a joint already claimed by an earlier copy is `Taken`.
- Copied children link without taking a live peer's group and ordinal. Each copy keeps its own inner groups.

Keeping parts:

- `Park` keeps every branch taken up together, even where two coincide.
- Parked mirror pairs keep their link by structure across rigid moves; the plane is checked when they land.
- `Drop` parks each real peer without a place of its own and counts it in `Skipped`.
- Changing symmetry makes fresh copies. Returning to the original setting restores the peers and their axis.
- A new copy on its original does not count as skipped. Taking up a parked branch picks a free face if the stored one is gone or taken.

Editing in place:

- `Attach`, `Delete`, `Resize`, `Rotate` and `Replace` work without a drag, on the peers too.
- `BeginAdjust`, `Adjust` and `EndAdjust` turn, stretch or slide a part under the pointer, measured from the start.
  It is one undo step, or nothing after `Cancel`.
- Collisions are checked on the finished layout. A blocked peer stays behind; a blocked leader refuses the edit.
- The selection stays with each part for as long as it is on the ship. `Placed` is the part just placed.
- Parked branches have poses, `PickLoose`, `TakeLoose` and `DeleteLoose`.

Readouts:

- `Dry` is `PartMassSums` with empty tanks. `Ores` gives raw tonnes in ore ID order. `Bounds` encloses the solids.
- `Warnings` names missing engines, reactors and matching tanks, empty bays and bare modules that cannot run.
- Optional catalogue fields are `fuel`, `handed` and `module.requiresBayToRun`. `module.external` still controls physical attachment.
- `TreeChanged` supplies a frozen input for the flight evaluator. Centre of thrust and direction warnings await that connection.
- `PartMassSums` supplies full mass too. The gold marker shows dry centre of mass.

Tests:

- `PartDraftTests`, `PartDraftLinkTests`, `PartDraftSnapTests` and `PartDraftHeldTests` hold the rules above.
- `PartDraftRandomTests` builds at random from seeds. After every step it checks links, parts, history, ghosts, overlap and files.
  Set `PROSPECT_DRAFT_SEEDS` for more seeds and `PROSPECT_DRAFT_COUNTS` to a file for what they covered.
- `PointerCost` holds a pointer move (pick, snap, check, all ghosts) to no memory. Set `PROSPECT_DRAFT_COST` to a file for timings.

Release, one core, tiering off, microseconds a pointer move on a synthetic ship, alone / mirrored / eight round:

- 20 parts took 4.2 / 3.8 / 20.
- 128 parts took 7.2 / 7.0 / 23.

## Decided: the tree, bays and cost

Agreed 2026-12-16.

- **Root.** Every ship grows from one command part: a cockpit, or a drone core for unmanned craft.
- **Turning a part.** On a stack node: twist only. On a surface: twist and tilt. In a bay slot: none.
- **Bays.** S holds 1 S module. M holds 1 M or 2 S. L holds 1 L, 2 M or 4 S. The table is content.
- **Cost.** A part's materials are raw ores for now. Refined materials come with trading.

## Decided: flight

Agreed 2026-12-16.

- **Fuel has mass.** A full tank is heavier and moves the centre of mass.
- **Computer off.** Keys fire thruster groups directly: forward, strafe, rotate. No auto-stop, no balancing.
  Off-centre thrust then turns the ship.

Agreed 2026-12-17.

- **Computer on: acceleration first.** The ship thrusts the way the pilot asks at once, with the thrusters that
  face that way. It does not turn first.
- **An order the ship cannot fly is tried.** The ship gives what its thrusters can; nothing is refused.
  The editor warns about a direction a ship cannot push or turn in.

Agreed 2026-12-18.

- **No gyro, no guarantee.** A ship without a gyro stops with its thrusters alone.
  If they cannot bring it to rest, it does not come to rest. Nothing helps it.

## Decided: research

Agreed 2026-12-18.

- **Parts are unlocked by a research tree.** A player starts with a few small parts.
- Research opens more parts, bigger parts and more modules on one part.
- The shipped catalogue needs more parts than it has: the tree needs something to hand out.

Agreed 2026-12-22.

- Each player has their own research, saved with the owner in that world. Friends do not share it.
- For now each new player gets enough points for the whole tree. Content sets the grant.
- The workshop greys out locked parts and shows a lock and the cost. They cannot be placed.
- The Research window shows the tree and buys unlocks.

## Research as built

- Press `F5` or choose Research. Each row shows the parts, their sizes, the prerequisites and the cost.
- One purchase unlocks the whole row. A size is a separate unlock. Skins and options follow the part.
- The server checks every part before accepting a new design or applying one from the catalogue.
  Ships already in play can still fly and be repaired.
- The escape drone and work drone are outside the tree. A drone bay is a researchable part.
- More modules on one part remain future work.

### Open research questions

1. Which parts should be free? The draft gives all five XS parts and the S cockpit used for new ships.
   Keep these so the Starter can be rebuilt and a new ship can always be started.
2. How should the tree branch? The draft has 14 purchases for 4,750 of 10,000 points.
   Small frames lead to mounts, drives and power. Power opens hauling, mining through hauling, and survey.
   Medium frames need small drives and power. Keep the role branches so a miner can skip survey.
3. How should players earn points? Nothing earns them yet.
   Try a first delivery of each ore to a bin when mining rewards are decided.

## Decided: into play

Agreed 2026-12-18. The owner tried the workshop: it feels good, and its basics stay.

- **Hidden boxes feed what works on boxes today:** collision tree, shield shell, hull sums. Only what is drawn
  and edited is replaced. The wire and saves carry the part tree; the boxes are worked out from it.
- **Order.** Part ships in play (server, wire, saves, prediction, drawing). Then every role works from parts.
  Then the starting ship is a part ship. Then the workshop replaces the block editor. Then research and more parts.
- **Later, not now:** parts to build up and sideways, more and better parts, the research questions below.

## Decided: loss, sensing and building

Agreed 2026-12-19. The owner said yes to all six recommendations.
Built: the two loss rules (P4), the two building rules (P3) and the command part's sensor (P6).
The rest belongs to its stage.

Loss:

- **A lost part takes its branch with it.** The branch leaves as one wreck. Wreck splitting follows the part tree,
  not touching faces. (P4)
- **Losing the command part ends the ship.** Each branch below it becomes a wreck. The pilot is in the escape
  drone, as after any loss. (P4)
- **A part has 100 hit points a tonne** (`hullPerTonne`) until the damage stage. Then a figure a part. (P12)

Sensing and building:

- **The command part carries a 5 km sensor.** Longer reach is a part of its own, later. (P6)
- **A player starts a part ship in the New ship dialog:** a "built of parts" choice.
  It opens the workshop on a lone cockpit. (P3)
- **Building is free in P3.** It stays free until mining works with parts. (P8)

## Into play: stages

How a part ship becomes a hull the server owns. Twelve stages, in the order agreed above.
Each is seen working before the next starts. P1 to P11 and the first two slices of P12 are built; the rest is the plan.

What every stage stands on:

- A part design is a `HullDesign` with a part tree (`HullDesign.Parts`). A part's index is its block index, everywhere.
- Its collision solids are the tree's hidden boxes. Its mass, thrust and step come from the parts.
- Between ticks a part hull is an ordinary hull: `HullState`, alive bits and tank kilograms.
  So snapshots, prediction and saves carry it as they carry any hull.
- Since P11 there are no block ships: every hull is a ship of parts.

### Flight and persistence

**P1. Flies in a session. Built.**

- See: `--open part-fly`. The server spawns the Skiff through `CreateHull` and flies it with `PartFlight.Step`.
  The client predicts it with the same code, draws it from its parts with plumes, and it strikes rocks and block ships.
  A second client is sent the design and sees it fly.
- Changes: protocol 81. The network identity gains `parts/industrial.json`.
  Save codec 23, the save identity and evaluator 28 are unchanged.
- Where: a scripted local run, or a dedicated server with `--part-ships` (gone in P10: every server gives the starter).
- Risk: a choice made on a rounded value parts server and client. Found and fixed: the wire normalises an
  attitude, so a step starts and ends on one that normalising leaves alone to the bit (`PartHull.Settle`).
- Left out: shield, FTL, sensors, every role, editing, repair and break-up. "P2 as built" has the list.

**P2. Saved, and the computer's switch. Built.**

- See: fly off, quit, continue. The same ship, place, spin, fuel and lost parts. The grave accent key (`` ` ``) turns the computer off.
- Changes: save codec 24, protocol 82. The saved catalogue holds part design bytes.
  The save identity gains the part catalogue.
- Load rule: the bytes pass the one validator, and alive bits and tanks fit the design. Else the save is refused.
- The switch: a key, a bit in the pilot record, a tag on the HUD.
- Risk, as it is now: a retuned part file refuses every saved world, as `blocks.json` does.

**P3. Built by the player. Built.**

- See: `--open part-build`, `part-build-edit`, `part-build-fly`. In the drone, New ship, Parts: the workshop opens
  on a lone cockpit. Launch, and you fly it. Another client is sent the design and sees it.
- Changes: protocol 83. An editor request carries part design bytes. One validator admits them on a worker.
  Limits are in `EditorRules`, `net/editor.json` and hosting.md. Save codec 24 and the evaluator are unchanged.
- The validator has the workshop's overlap check: one function, `PartOverlap`, for both.
- An applied edit replaces the hull. Fuel is carried tank to tank, by part.
- Risks, as met: a hostile design at every limit at once costs 5 to 9 ms off the tick; a full catalogue (255
  designs) refuses with its reason. "P3 as built" has the figures.

**P4. Loss follows the tree. Built.**

- See: `--open part-fly --cut-part 4,6`. A branch breaks off and drifts as a wreck. The ship flies on with what is left.
- Changes: protocol 84, with no layout change: both sides now shed a branch by one shared rule, and the editor
  reason `PartDamaged` is gone. Save codec 24 is unchanged; it gains a load rule.
- A wreck is the same design with only its branch alive and no owner, as a block wreck is.
- Repair rebuilds lost parts with empty tanks. A damaged ship is repaired first, as a block ship is.
- Risk, as met: a predicting client sheds the same branch by the same rule, in the tick it sees the part go.
  A loss only the server saw costs one corrected snapshot. "P4 as built" has the figures.

### Roles

Each role is a part or a module. Its rule is the one its block has today, fed from the hidden boxes.

1. **P5. Shield. Built.** The emitter module and a shell round the hidden boxes. See: the bubble, `--break-shield`.
2. **P6. Sensors and FTL. Built.** The drive module, sensing, sector scans. See: `--open jump --fly-parts`.
3. **P7. Cargo. Built.** Racks, tractor beams and containers. See `--fly-parts --open cargo --jettison 6`.
4. **P8. Mining. Built.** Lasers, action groups, hopper, bins. See: `--fly-parts --open ore`.
5. **P9. Drones and scanners. Built.** Bays, work drones, module scanners. See: `--fly-parts --open drones`.

What they change, and their risks:

- P5 uses the existing hull record. Later roles may need a protocol change. Each adds to the save codec only where a part holds new state, and asks `HasRoom` first.
- P5 uses `PartShieldSurface` for turned boxes, held to the same limits as blocks.
- All: one rule a role, not two. While block ships live, a role's rule takes its boxes from either kind of design.
- P6: the command part's 5 km sensor is decided above.

### Handover

1. **P10. The starting ship is a part ship. Built.** See: a new game starts in the Starter. Role views fly an example ship.
2. **P11. The workshop replaces the block editor. Built.** See: the editor key opens the workshop; no block is left.
3. **P12. Damage in full. Built.** See: a hit cracks a part, a joint tears, every player sees the same dent.
   **P12a, built:** joints tear in a crash and ramming is held down.
   **P12b, built:** cracked parts work worse, leak and show it.
   **P12c, built:** a crash dents the parts it strikes.

What they change, and their risks:

- P10, decided 2026-12-19: the starting ship is minimal, just enough to fly. It does not carry every role.
  Views and benchmarks that need a role fly an example ship that has it (Freighter, Miner), not the starter.
  It has an FTL drive, so a new player can leave the home sector. Whether it has a shield is open.
- P10: `fleet.json` and the ship's file only; ship files are in no identity. Risk: every scripted view and
  benchmark flies the starting ship, so each must pass in the part ship first.
- P11, confirmed 2026-12-19: block ships, old designs and old saved worlds are deleted with no converter.
  The game is unreleased.
- P11: the two drones become part designs first. Then block ships, the block editor, their messages and their
  design encoding are deleted: protocol, save codec and evaluator all move, and every older world is refused.
- P12: protocol and save codec gain dents a part. A crack stage needed neither: it follows from the hit points.
  P12a moved both for its record of each ram, P12b the protocol for the refusal of a drone, P12c both for dents.
- After P12: research.

## P1 as built

A ship built of parts is a real hull in a real session. How to work on it is in `AGENTS.md`, "Part ships in play".

What is there:

- The Skiff, [content/parts/skiff.json](../../content/parts/skiff.json): 20 parts, 23 hidden boxes, 65.2 t full.
- `ServerConfig.PartShips` gave every player one in place of the Prospector (P10 replaced it: `FirstShip`). Escorts stay block ships.
- The step is `PartHull.Step`: `HullState` in, `PartFlight` in doubles, rounded back once. Authority and prediction share it.
- A session test flies 4,110 snapshots of hard manoeuvre. None corrects the client.
- A hull with no part left is destroyed. A lost part takes its branch with it: "P4 as built".

Rules the review of P1 added:

- **No edit makes or replaces a part hull.** A commit that names a part design's bytes is refused (`WrongKind`).
  `ReplaceHull` and `CreateNewShip` refuse one too.
- **An attitude is kept only if normalising leaves it alone to the bit.** Normalising four times did not get there:
  single precision has pairs that swap for ever.
- **A nearby part ship is flown forward by the part step,** as the server flies it (`HullField.AgeParts`).
- **A part hull with no owner is a wreck:** nothing of it works, and it drifts and turns freely.
- **Parts lost in mid-manoeuvre** cost one corrected snapshot each, with the client three ticks ahead. Then none.

Limits of a part ship in play:

- At most the part catalogue's `maxParts` (128 shipped), 127 tanks and 128 nozzles.
- No content can raise parts past 910: a server's catalogue admits no design of more blocks
  (`GeometryAdmission.Count`, the same figure as `HullRecord.MaxHealth`). `PartHull.MaxParts` (1,024) is never reached.
- 127 tanks is the room of the snapshot header: a part ship's own tanks are sent as doubles.
- Contact turns a part ship by the diagonal of its inertia only.
- A capture cannot join a dedicated server. The second client is shown by a session test, not a picture.

What is not there is listed once, under "P2 as built".

## P2 as built

A part ship is saved with its world, its flight computer has a switch, and a client is told every part ship's tanks.
How to work on it is in `AGENTS.md`, "Part ships in play". Wire: `docs/hosting.md`. Saves: `docs/save-foundation.md`.

### Saved worlds (codec 24)

- A world's catalogue may hold a part design. Its bytes pass the one validator when the world is loaded.
- A part hull is saved as any hull is: motion, alive bits, hit points, tank kilograms as doubles, its owner.
- A server that hands out part ships finds the example ship in the world's catalogue by its bytes. Else it adds it once.
- A loaded server and one that never saved agree to the bit: a ship with a thruster gone, 1,019 ticks, tested.
- Older worlds are refused by layout, as with every codec. Nothing is converted.

What the bit-for-bit load needed:

- **A part hull's figures between ticks are those of the parts and tanks it has now.** They are read again after
  its step. Before, they were the ones the tick started from, and a load read others.
- **Each hull's cold-cloud flag is saved.** The server looks once in a while; a load flew by other heat rates until then.

No world remembers what it hands out: since P10 every server gives the starter. See "P10 as built".

### The computer's switch (protocol 82)

- The grave accent key, `` ` `` (`ToggleFlightComputer`, rebindable), in a part ship only. See Open 7.
- It is bit 2 of the pilot record's flags (`FlightInput.ComputerOff`). No byte added.
- Off: keys fire thruster groups directly. Nothing stops the ship. Nothing balances a push that is off its centre.
- The pilot's own keys only. An order, the drone and a hull nobody flies are flown by the computer whatever it says.
- The switch is the pilot's, for the session: it is as it was left after a spell in the drone. It is not saved.

What shows and what else changes while it is off:

- **The HUD says "COMPUTER OFF"** above the left of the flight console. The console says the dampeners are off.
- **Thrust no longer turns the hull onto the view.** Only the align button, held, fires the turn groups toward it.
  Nothing stops that turn. So pitch and yaw have no keys of their own: see Open 5.
- **A record says a ship's pilot has it off** (`HullRecord.ComputerOff`, a bit of a byte it had).
  A client's copy of that ship then tumbles on as the server's does, instead of steadying itself.

Tested: server and client never part with it off and on again (0 of 5,610 snapshots corrected).
Nor with it thrown 18 times in mid-manoeuvre (0 of 1,491).
With a thruster lost the computer still flies straight; off, the same push turns the ship at 0.17 rad/s.

### Other part ships' tanks (protocol 82)

Not in the plan's P2. It was the limit P1 left, fixed with the same protocol bump.

- After a snapshot's hull records comes a section: each other part ship in it, and its tanks as doubles (`SnapshotTanks`).
- It takes only the room the records left. 255 records and the largest header still fit: no tank is in that sum.
- A full world, 254 Skiffs round the player's ship, is one snapshot of 44,417 bytes with every ship's tanks in it.
- Where room is short a turn goes round the hull slots (`TankTurn`). 200 ships of 40 tanks each: 100 told a
  snapshot, none waits more than two. Sent in three pieces with 30 broken block ships between: none waits more than
  eight rounds.
- No ship is told twice before every ship that fits has been told once. A ship whose entry is larger than its
  snapshot's whole room is passed over and counted; nothing waits for it.
- A client's copy of another part ship now keeps to the server's with over a tonne of fuel gone: 0.000000 m apart.

### What is not there

Each is named in `README.md`.

1. No FTL, sensor (the proximity radius only), cargo, tractor, laser, bay or scanner.
2. No pitch or yaw key with the computer off (Open 5).
3. Plumes show net thrust along the hull's axes only. Jets that only turn the ship show none.
4. Tanks are told in the room a snapshot has left. A world whose snapshots are full to the last hundred bytes
   tells none, and a client then flies its copy on the levels it was last told (full, if never told).

## P3 as built

A player builds a ship of parts from the escape drone, launches it, flies it and edits it again.
How to work on it is in `AGENTS.md`, "Built by the player (P3)". Wire: `docs/hosting.md`, "Part ships built by
players (protocol 83)".

### What the player does

1. In the drone, the editor key opens New ship. **BUILT OF: Blocks or Parts.** A name, then Enter.
2. The server makes a lone cockpit 50 m ahead. The part workshop opens on it, where it floats. You stay in the drone.
3. Build. **Launch** sends the tree. The server replaces the cockpit by the ship, and you are handed it.
4. In your ship, the editor key opens the workshop on it again. **Apply** rebuilds it where it flies.
5. Leave, Escape or the editor key ends the edit. With changes the workshop asks first, by its own dialog.

- Building is free. A new ship's tanks are empty; a local game has a debug **Fill tanks** button (Open 11).
- A design saved in the free-standing workshop is loaded with Load in either workshop.
- The free-standing workshop (the menu, `--open part-edit`) is unchanged. It builds designs, not ships.

### One admission rule

`PartAdmission.Check` is the one rule a tree passes to become a design. `HullDesign.OfParts` calls it, so every
way in asks it: an editor upload, a saved world's catalogue, a downloaded catalogue, the content's own ship.

- **Limits:** 910 parts (the field's block storage), 127 tanks (the snapshot header), 128 nozzles (the allocator).
  The part catalogue's own `maxParts` (128), `maxBoxes` (256) and `maxBytes` (4,096) are held before it, by `PartRules`.
- **Overlap:** no two parts' hidden boxes inside each other, joints apart. `PartOverlap.First`, which the workshop's
  draft asks too.
- **A design need not fly.** No engine, no tank, no reactor: admitted. Shared flight code is right at zero thrust.
- More than one command part is admitted. See Open 10.

### A hostile upload

The bytes are the attacker's. Nothing is decoded on the tick.

- **Before a buffer is taken:** the announced size is held to `partDesignBytes` (3,357: a 255-byte name and 128
  parts). Once the name's length is in, to the largest design of that name. So at most 128 records arrive, and at
  most 128 parts, 256 hidden boxes and 65,280 pair tests reach the worker, whatever the bytes say.
- **Before a decode:** the first four bytes must claim the kind the edited hull is. Else `WrongKind`.
- **On the worker:** hash, canonical bytes, the tree's rules (a tree, known ids and sizes, lengths, angles, a
  command part at the root), then the admission rule, then finite figures.
- **Measured** (best and worst of twenty, debug then release):
  - the shipped limits all at once (128 parts, 130 boxes, 126 nozzles, 3,109 bytes): 5.0 to 5.2 ms, 4.1 to 4.2 ms;
  - a catalogue enlarged to the box limit (253 parts, 255 boxes): 11.9 to 13.0 ms, 9.6 to 18.3 ms;
  - the overlap test's worst case, 64 four-box plates tilted 45 degrees, so 24,196 pairs of boxes whose bounds
    meet reach the exact test: 27 to 31 ms, 7.6 to 11 ms (`PartAdmissionTests`; it fails over 100 ms).
- A design admitted keeps the tree of boxes admission built as its collision tree: nothing is built twice.
- A refusal leaves the edit open and the connection alive: 32 hostile uploads in a row, then the same client
  builds and flies with no correction (`PartShipUploadTests`).
- A refused announcement takes no memory on the tick.

### An edit applied

- **Kinds never cross.** A block ship is never rebuilt as parts, nor a part ship as blocks: by upload, by a
  commit that names a catalogue design by its hash, or by New ship. `SameKind`, `ReplaceHull` and `CreateNewShip`
  each ask. The answer is `WrongKind` or `PartShip`.
- **The new hull goes on as the old one went.** The command part keeps its place, heading and spin. The new
  mass centre gets the velocity the old hull had at that point, spin included. Dry, that is exact to the float.
- **Fuel by part.** A tank that is the same part keeps what it held, up to its new room.
  The rest is pumped into same-fuel room in tree order. Only a shortage dumps. `PartFuel.Transfer`.
  What "the same part" is: "The same part across an edit" below.
- **A full catalogue** refuses a new ship and a new design with `CatalogueFull`, and the player reads why.
- **A damaged part ship** is repaired first, as a block ship is. See "P4 as built".

### Saved worlds

- No codec bump. A player-built design is catalogue bytes that pass the one validator; its hull is a hull.
- Tested: save, load, the same design bytes, state and tanks; then flown with no correction and edited again.

### Tested

- `PartAdmissionTests`: each refusal, the worst case's time.
- `PartFuelTests`: same part, spill, dump, a moved tank.
- `PartShipBuildTests`: built from the drone, launched and flown (0 snapshots corrected); a second client held back
  until its client has the design; three edits with fuel carried; the point at the mass centre; save and load.
- `PartShipUploadTests`: every limit, both kinds both ways, a full catalogue, no memory.
- `FrameOrderTests`: the dialog's choice by the pointer, Launch by the pointer, the editor key, the leave question.

### What is not there

1. No fuel-loss preview in the workshop before Apply. The server logs what was dumped. See Open 12.
2. Launch within two seconds of the ship being made is refused as too soon (`commitSeconds`), and says so.
3. The workshop's figures panel shows full tanks. What the ship holds is on the flight console.

## P4 as built

A ship of parts comes apart by its tree, flies on with what is left, and is repaired.
How to work on it is in `AGENTS.md`, "Loss follows the tree (P4)". Wire: `docs/hosting.md`. Saves: `docs/save-foundation.md`.

### The rule

`PartBranches.Find` is the one rule of what hangs together. Server, predicting client and the load rule ask it.

- A live part whose parent is lost starts a piece. So does the root. A piece is that part and all that hangs on it.
- The ship keeps the root's piece. Every other piece leaves as one wreck.
- The root lost: the ship has ended. Every piece is a wreck. The pilot is in the escape drone.
- A wreck has no command part. It keeps the piece with its lowest part and sheds the rest by the same rule.
- One forward pass over the tree, in fixed storage: no memory in the tick.

On the Skiff (20 parts): the tank lost leaves the engine as a wreck. The middle bay lost leaves four wrecks:
the last bay with tank, engine, two thrusters, the battery and the emitter; two lone thrusters; the gyro.

### What a wreck is

- A hull of the same design, owner zero, only its piece alive. Slots are reserved in piece order.
- It keeps each part's hit points and each tank's kilograms, to the bit.
- It starts where the ship is, turning as it turns. Its mass centre goes as that point of the ship went.
- Nothing of it works (`FlightParams.Wreck`, `PartFlight.Drift`). No plume. It drifts and is cleaned up as any wreck.
- Ceilings are the block rule's: 255 hulls, `HasRoom`, the oldest wrecks give way, and with none to give a piece is lost.

Only pieces that survive eviction and sector cleanup get a block state.
Even evicted pieces use their slot generation and entity number, so the survivors keep the same identities.

### Conserved by the split

Measured by `PartShipLossTests`, the split alone, a ship moving and turning:

| Lost | Hulls after | Mass | Mass off | Centre off | Momentum off |
| --- | --- | --- | --- | --- | --- |
| Tank | 2 | 40.920 t | 5.8e-8 | 2.6e-18 m | 1.2e-7 |
| Middle bay | 5 | 49.371 t | 1.8e-8 | 9.5e-7 m | 9.6e-8 |
| Fuselage | 4 | 52.171 t | 2.7e-8 | 9.5e-7 m | 9.9e-8 |
| Command part | 1 | 50.571 t | exact | exact | exact |

- "Off" is a share of the whole, single-precision rounding of each hull's state. The lost part's own mass is gone.
- Each piece's velocity is its point's velocity to the float. Fuel and hit points are kept to the bit.
- Spin is copied to each wreck. Angular momentum is not worked out again: the block rule. See Open 23.

### Prediction

- **The client sheds a branch by the same rule.** `HullField.ShedBranches`, called by the server after it reserved the
  wrecks, and by `ClientWorld.StepNear` after its own round, on the copy it predicts with. Never on published blocks.
- **A wreck, and a ship that ended, it is told.** It makes no hull and ends none on its own.
- **A loss only the server saw** takes effect on the server that tick. A record carries at most 16 losses.
  The client waits for the full revision before using the pose. With three ticks of prediction in mid-manoeuvre:
  - tank lost: 1 of 12 snapshots corrected (0.049 m, 1.19 m/s), then 0 of 300;
  - last bay lost: 1 of 12 (0.016 m, 0.84 m/s), then 0 of 300;
  - adapter lost: 1 of 12 (0.0009 m, 0.41 m/s), then 0 of 300.
- **A client's copy of a wreck** drifts as the server's does: 146 ticks compared, at most 0.000003° apart.
- **A hull whose server slot is used again is forgotten at once.** A client kept a hull it no longer heard of for
  120 ticks; an ended ship stood beside its own wreck that long. This holds for ships of blocks too.

### The pilot after the command part is lost

- Even on total destruction, the drone starts at the cockpit, one drone radius farther out when there is a direction.
- It goes as that point of the ship went. So it is clear of the wreck: no contact, tested.
- A block ship's drone starts at the pivot at half speed. Here that place is inside the wreck. See Open 20.

### Repair

- `BeginEdit` opens a damaged part ship. A commit on it answers `RepairFirst`. `HullDesign.NeedsRepair` is the one test.
- `RepairEdit` replaces the hull by its own design: same number, nothing appended.
- A surviving tank keeps its kilograms to the bit. A lost tank comes back empty; its fuel is in the wreck.
- A whole ship answers `NoChange`. A container request on a ship with no rack answers `PartShip`. Kinds never cross.
- The workshop shows **Repair** in place of Launch or Apply, and disables **Fill tanks** until repair.
  An edit opens 30 s after the last damage (`quietSeconds`), as for a block ship.

Editor reason `PartDamaged` (30) is gone. That and the shared shedding rule are why the protocol is 84.

### Saved worlds

- No codec change. A split ship and its wrecks are hulls.
- Load rule: a part hull's live parts are one piece (`PartBranches.Whole`). An owned one has its command part.
  Else the save is refused. A world saved before P4 with a part lost above live parts is refused too. See Open 21.
- Tested: a ship that came apart and its eight wrecks, on a loaded server and one that never saved, 590 ticks
  with more losses after the load: equal to the bit.

### Tested

- `PartBranchesTests`: the rule on three trees, 4,000 random losses a tree against a second copy, no memory.
- `PartShipLossTests`: two clients watching a branch leave; conservation; the command part; the ceilings; a saved
  world without room; repair; no memory in the wreckage pass or in 480 ticks of server and predicting client.
- `PartShipSaveTests`: the load rule's three refusals, and the two servers side by side.
- `FrameOrderTests`: the Repair button by the pointer, on a ship whose tank and engine are gone.
- `WreckageTests` and every block test pass unchanged.

### What is not there

1. Settled by P12a: a crash tears joints. See "P12a as built".
2. The workshop does not mark which parts are lost. It shows the whole design and a Repair button.
3. Repair is free and at once, wherever the ship is. A part comes back inside its own drifting wreck. See Open 22.
4. No salvage: a wreck cannot be joined to a ship again.
5. No picture of another player's view of a break-up: two clients in a session test hold it.

## P5 as built

A live emitter shields the ship. Try `--open part-fly --break-shield 1`.

- The Skiff has an S emitter in its last bay. It starts with 1,500 points.
- Live emitters add capacity, recharge and draw. The world recharge multiplier scales rate and draw together.
- The shared flight step pays propulsion first, then the shield, then stores the surplus.
  The computer switch changes nothing about shield operation.
- Impacts spend shield points first. After a break the shield takes no hits until it restarts.
  At default settings it waits 8 s and draws 4.5 times normal power to reach 25%.
- The last emitter going away takes the shield with it. An unowned branch never has a working shield.

**Shell and contacts**

- `HullDesign.OfParts` has the oriented solids and surface limits together. It admits the shield once per design.
  Workshop tree checks can run without it. The server validates the upload on a worker.
- Admission answers one question: the finest grid spacing at which the shell fits whatever parts are lost.
  It builds no triangle and keeps only the spacing. A dedicated server never holds shield geometry.
- The answer depends on the solids, the shape, the grid and the room alone, so every machine gives the same one.
- A client builds the intact triangles once a design, on its mesh worker, before a hull of it is drawn.
- Admissions never wait for each other. The last 64 answers are kept, refusals too.
- A spacing far too fine is refused by counting grid lines through the solids, before the costly pass.
- `PartShieldSurface` closes the boxes with 53 probes and cuts the grid into tetrahedra.
  The limits are 32,768 vertices and 196,608 indices. Coarser levels through 16 m keep thin tips inside.
- The damage worker keeps the samples of its last build while it stays on one ship: a later loss samples only
  the tiles the lost part reached, then rebuilds triangles and normals. 23 ms for the Skiff, in Release.
- Its first loss on a ship, or its first after another ship's, samples the whole grid: 51 to 62 ms.
  It is not seeded from the intact shell: that would cost the same 30 ms on the same worker, only sooner.
- The last enclosing shell or the intact one stays visible while it works.
- Impacts use the solids. A ripple against another part ship tests each live box in its own axes.
  Foreign exhaust, scans and gas use the ordinary shield pass.
- A hull with no emitter left has no shell once its shield has gone out: a wreck's pieces build and keep none.
  Block ships follow the same rule.

**Cost in a frame**

Release, 2530x1538, GPU timestamps, one ship flying under boost.

- A shield on screen costs the same for the Skiff and the Prospector: 0.18 ms to copy the scene behind it,
  0.04 ms for its colour pass, 0.005 to 0.01 ms for its mask pass.
- The Skiff's shell has 16,842 vertices and 101,040 indices, eight times the Prospector's. The GPU does not notice.
- The CPU did: every frame copied every drawn shell into that frame's memory, 0.057 ms for the Skiff and 0.010 ms
  for the Prospector. A shell is now copied to a page of the renderer once (`ShieldPages`): 0.0002 ms a frame for both.
- Another ship's plume searching the Skiff's shell: 34 µs for 16 plumes passing beside the hull, 252 µs for 16
  that strike it. They took 78 µs and 297 µs. The Prospector's shell takes 14 µs and 239 µs.
- `part-fly` in the benchmark's sector: 3.1 to 3.4 ms a frame, 0 bytes. 1.1 to 1.5 ms of it is gas, not the shell:
  see "Gas behind a shield" under "Open shield choices".

**Checks**

- Protocol 84 and codec 24 already carry every shield field. Both content identities include the part catalogue.
- Two clients saw the break. All 1,496 compared predictions matched through the delay and restart.
  The rock hit cost shield charge and no hull points, with no correction in 360 snapshots.
- Two servers flew on alike for over 1,000 ticks from each of three saves, charged, broken and restarting.
- In Release, in a fresh process, the 128-part tree with 130 solids takes 52 ms to decode and admit and the
  121-part ship 60 ms. They took 321 ms and 267 ms.
- Later designs of about 100 parts take 47 ms each. They took 68 ms. An answer kept from before takes 4 ms.
- Four such designs sent at once take 57 ms together. They took 296 ms: each waited for the one before.
- A server keeps no triangle for a design. It was 702 KiB for the 128-part tree and 379 KiB for the 121-part ship.

## P6 as built

A part ship senses, charts its sector and jumps. Try `--open jump --fly-parts`.

### Sensing

- A part senses when it has a `sensor` figure, in kilometres. Both cockpits have 5 (`industrial.json`).
- A ship senses as far as the longest reach among its live sensing parts (`PartHull.SensorReach`).
- With no live sensing part it senses the proximity radius, 250 m. That is the block rule for a hull with no sensor.
- A shipped part ship always has one: the cockpit is the command part, and losing it ends the ship.
- That reach is the hull's radius everywhere the server asks: `MaySeeHull`, `Covered`, contacts, loose cargo, rocks.
- No hull senses under the proximity radius (250 m), whatever a figure says. One rule, `HullDesign.SensorRadius`,
  read by the server and the client alike.
- Loose containers, ore chunks and wrecks stop ageing within the connected pilot's own reach.
  A ship of blocks pauses them by the content's one radius, as before.
- Gas cuts it as it cuts a block ship's: the cost is a share of the sensor's own reach.
- A figure may be 0.001 to 100 km (`PartCatalog.MaxSensorKilometres`). 100 km is a memory cap, not a hard limit:
  at 20 km sectors the gas cache keeps a shell of six sectors round a sensor at that reach and refuses only past eight.
- The client draws each sensor by its own reach: ring, fog, the map's live sensors (`SensorCoverage.RadiusOf`).

### Sector scans

- A part charts when its entry says `"charts": true`. Both cockpits do. A part that charts must sense.
- Time, cooldown, cancel and the pulse are the block rules, from `exploration.json`. Nothing is new on the wire.
- A ship with no live charting part answers `NoEquipment`, as a block ship without the sector scanner does.
- Module scans (gas, asteroid, locator) came with P9: a ship needs the scanner part.

### The drive

- The `ftl` module names its kind: `"drive": "hyperspace"`, `"wormhole"` or `"rift"`. Shipped: hyperspace only.
- Figures, both in `industrial.json`: `ftlPower` in MW and `ftlRange` in sectors.
  S is 8 MW and 10 sectors. M is 32 MW and 10 sectors.
  A range may not pass `PartCatalog.MaxFtlSectors`, so its metres stay finite at the widest sector.
- One kind a ship. Admission refuses two (`PartRefusal.MixedDrives`), for uploads, saves and downloads alike.
- Several drives of one kind are allowed. The first live one says kind and range. Every live one adds its power.
  That is the block rule (`BoxHullSums`).
- A jump costs `ftlEnergyPerTonne` times the ship's mass now, fuel included. The world's charge and sector
  settings scale power and range as they do for blocks.
- The charge is taken from the battery by the shared `HullSim.Jump`, before the part step. `PowerFlow.Ftl` shows it.
- Transit, arrival, range, risk and blind damage are the shared rules. `JumpRules.Evaluate` reads the part hull's figures.
- The flown ship is plotted, other owned ships take a fleet order: the block paths, unchanged.

Refusals, by the reasons a block ship gets:

- No live drive: `NoDrive`. Too close, too far and busy as for blocks.
- A drive lost in mid-charge: the order is dropped and what was charged is lost. Measured: 32.1 MJ.
- A ship with no battery never charges: the drive takes from the battery only. The same holds for blocks.
- A wreck has no drive.

### What had to change

- **Wire: nothing.** Protocol 84 stays. The hull record already carries the jump and the order.
- **Save: nothing.** Codec 24 stays. A load works the drive's figures out again from the parts.
- **Evaluator 29.** The part catalogue's figures now give a hull a drive and a sensor.
- **Content identity.** `industrial.json` changed, so worlds saved with the older catalogue are refused.
- **One fixed point.** The drive writes the attitude at tunnel entry and no part step runs in the tunnel.
  `HullSim.Step` settles it (`PartHull.Settle`). Of 2,000 drive attitudes, 339 are ones a record's reader would change.

### The Skiff

- It has an S drive on the cockpit's `top` node: part 20, the 21st. No other part changed its number.
- 21 parts, 66.8 t full. Jump: 100.2 MJ at 8 MW, 12.5 s to charge, 800 km at 80 km sectors.
- Power: 40 MW made, 4 MW idle. Charging leaves +28 MW at rest. The 100 MJ battery is one jump's worth less 0.2 MJ;
  the reactor covers the rest while it charges.
- Losing the cockpit now leaves two wrecks: the hull behind it and the drive.

### Drawing

- A part ship in a jump takes its hull's material and stretch (`ShipPartRenderer.Instance`).
  Before, it was a dark shell in its own tunnel and was not drawn out into a jump's opening.
- The Ship window names the jump range, the sensor range and whether the hull charts, for both kinds of ship.
- `--fly-parts` (scripted runs) gives the Skiff for any `--open` view. A view's escorts are then Skiffs too.

### Tested

- `PartShipJumpTests`: a whole jump with the pilot predicting, 0 of 1,164 snapshots corrected; an observer saw
  it leave and saw nothing of the far end, 62 km off; a second player's ship seen arriving. Each refusal.
  A drive lost in mid-charge. A fleet order. No battery; a wreck. The tunnel attitude. Blind damage. No memory.
- `PartShipSensorTests`: reach from the catalogue, 2 and 8 km sessions, a ship with no sensing part, the scan
  with cancel and cooldown, drive data refused at load, mixed drives, gas, the client's rings.
  Also: the longest live reach in either order, a lost sensing part, a ship that senses but does not chart,
  the proximity floor on server and client, the pilot's own reach pausing ageing, two drives of different range,
  every refusal worded in the workshop.
- `PartShipSaveTests`: saved while turning, charging and in the tunnel. Two servers agree to the bit for
  1,941 to 3,072 ticks after the load, through arrival.
- `PartShipDrawTests`: a part stretched about its ship, not itself.
- `make bench` flies the Skiff through a jump and fails unless it arrived drawn from its parts.

### What is not there

- No sensor part with a longer reach, no sector scanner part, no passive sensor. The cockpit does all three jobs.
- No wormhole or rift drive part. The data allows them; none is shipped or drawn.
- Module scanners, lasers and drones came later, in P8 and P9.
- The drive has no model of its own beyond the `ftl` module's, and no light that follows the charge.
- That the renderer is handed the hull's jump material is held by captures only, not by a test.
- A blind jump's damage roll uses the hull's number, which a load may change. Both kinds of ship.
  Not looked into: a jump charged across a save may roll differently from one that was never saved.

## P7 as built

A ship built of parts can carry, release and recover containers. Open Cargo with `U`.

### The parts

- Fit a rack between stack nodes. Its local +Y face opens outwards. Keep that face clear.
- S weighs 0.5 t plus 2.25 t per step. M weighs 2 t plus 9 t per step.
- A step is 1 m, from two to six steps. The end flanges take 0.5 m each.
- S packs 3 by 3 units across, M packs 5 by 6. Each metre between flanges takes two layers of 0.5 m units.
  Capacity is 18 to 90 u for S and 60 to 300 u for M. The ship still carries at most 255 containers.
- The surface beam weighs 0.15 t in S and 0.6 t in M. Both parts use the catalogue's 100 hull points per tonne.

### In flight

- The Common beam reaches 40 m, pulls at 4 m/s² and takes up to 100,000 kg.
  It costs 2 MW plus 0.5 MW per tonne including the loose shell. Shields take power first.
- The beam must see the loose body and a rack opening. Its origin is the outer end of its own solid.
  The pull follows the same staging, carry, braking and stow rules as a block ship.
- Slots turn with the rack. Cargo adds its payload mass and moments across the rack's hidden box.
  The owner receives the hold. Other pilots see the loose body and beam within sensor coverage.
- Destroy a rack and its containers fly loose. Break off its branch and they stay in the wreck.
  Repair and Apply keep a loaded rack that is the same part ("The same part across an edit").
  An edit that cannot keep everything is refused.
- Protocol 84, codec 24 and part bytes 1 carry the same records. Evaluator 30 counts cargo in flight.
  Earlier identities are incompatible. Loading restarts pulls from saved loose poses and velocities.

### Prediction

- The pilot predicts with the hold the server sent. Mass and moments are the same on both sides.
- A loaded ship under thrust, boost and turn is never corrected: 0 of 900 snapshots, six 3.9 t containers aboard.
- A stow or a release reaches the pilot a tick late. One snapshot corrects it: 0.4 mm at a release under thrust and roll.
- Other pilots are not sent the load. Their copy flies by the dry mass until the next snapshot.
  Measured on a tumbling loaded Freighter: up to 0.55 m and 0.27° off.

### Example and checks

- `content/parts/freighter.json` adds a four-step S rack and a roof beam to the Skiff layout.
  Its 54 u hold sits behind the beam. The Skiff keeps its original 21 parts.
- `--fly-parts --open cargo --jettison 6` flies the Freighter. `--open cargo-window --fly-parts --cargo-sample` opens the hold.
  `--open part-edit-cargo` shows the workshop cards. These views need a capture or benchmark.
  Add `--cut-part 2,9` to the cargo view to shoot the loaded rack away: its containers fly loose.
- `PartCargoTests` covers the hold, beam, prediction, wrecks, edits and a save during a pull.
  `make bench` requires a loose container and all three containers back aboard.
- `PartCargoReviewTests` holds what a second reading found. Thirty-four changed copies of the rules each fail a test.
  It covers a rolled rack end to end, a lost beam, a wreck's beam, a loaded wreck through a save and bad saved holds.

### What it costs

- A ship with cargo aboard has its figures worked out twice a tick. The kept figures serve empty holds only.
- The tractor plan looks at 256 container places a tick, as for blocks. Each asks every rack and every solid.
- Measured: a 76-part ship of 45 beams and 15 full racks beside 12 loose containers takes 1.1 ms a plan.
  That is a release build; a debug build takes 5.8 ms. Nothing is taken, since every rack is full.
- A tree is at most 32 parts deep, which is what held that ship to 15 racks in a line.

### What is not there

- The model's head stays fixed. The beam follows the target.
- No reach preview on a workshop draft. The block editor still has its preview.
- Part lasers, hoppers and bins came in P8, drone bays and module scanners in P9.
- Other pilots' clients do not know a ship's load. See "Prediction".

## P8 as built

A ship built of parts mines by the block ship's rules. Press `1` for group 1, then hold the left mouse button to fire.

### The parts

- **Mining laser** (S 0.2 t, M 0.8 t), a surface part. Both sizes carry the block laser's figures: 60 m, a 2 m cut,
  0.25 m/s, 6 MW, 40° gimbal, overheats after 20 s of firing, cools in 15 s, fires again at 30 %.
- **Ore hopper** (S 6 t, 2 m cube; M 24 t, 4 m cube), a stack part. Its local +Y face is the intake (`"hopper": {"face": "up"}`).
- **Ore bin** (S 0.5 t + 4 t a step, M 2 t + 16 t a step), a stack part, two to six 1 m steps. It holds 9.6 t of ore
  a step in S and 38.4 t in M: the block bin's 2,400 kg a cubic metre over the part's box. The `ore` figure says it.
- Figures live in `parts/industrial.json`. The three parts moved there from the capture-only round-two file.

### In flight

- A laser fires from the middle of its outer face, along its own +Z. Gimbal, own-hull clearance and the cut are the
  block rules, asked of the turned solids (`LaserAim`, `PartMining`). Its own part is left out of the clearance.
- A laser fires with the group its builder chose in the workshop: group 1 unless changed ("Options as built").
- The popup and the Ship window move it to another group in flight (the server's override table).
  DESIGN there gives the builder's group back.
- Power: shields, then tractor beams, then lasers, all or nothing (`FlightModel.PayLasers`, one place for both kinds).
- Heat, overheat, the wait for power and cold clouds are `LaserHeat.Step`, unchanged. A wreck fires nothing.
- A beam leads a chunk to a hopper's intake by the rack-opening rule (`TractorReach.PartIntake`): staging outside the
  face along its turned normal, then the glide in. A hopper rolled onto its side is entered through that side.
- What the bins hold is weighed in the figures and in the step (`PartMassSums.Payload`), spread through the bin's box.
  The pilot predicts with the bins the server sent (`OreBinsMessage`).

### Loss, edit, save

- A lost bin loses its ore. A branch that breaks off keeps the ore of the bins in it, as its wreck.
- Repair and Apply carry ore by bin (`PartOre.Transfer`): the same bin first, up to its room ("The same part across
  an edit"), then into other bins (`OreBins.Add`), then dumped and logged.
- A repair keeps each laser's heat; an edit starts every laser at the old hull's hottest, as for blocks.
- Saved as a block ship's bins: codec 24 unchanged. Laser heat is not saved, as for blocks.

### Versions

- Protocol 84, codec 24 and part bytes 1 unchanged: lasers, hoppers and bins travel and save as the stand-ins' records.
- Evaluator 31: a part hull's figures carry its ore and it pays its lasers. The catalogue changed, so the network and
  save identities change: worlds saved before P8 are refused.

### Example and checks

- `content/parts/miner.json`, the Miner: 32 parts, 106 t with full tanks. Two S lasers on the fuselage's fore pads,
  20° off the nose; an S beam on the cockpit roof; an S hopper behind the fuselage, intake up; three two-step S bins,
  57.6 t in all. Its reactor carries both lasers: 21.7 MW spare while they fire.
- `--fly-parts --open ore` (and `laser`, `laser-command`, `action-groups`, `action-groups-popup`) fly the Miner.
  The mining views fly it from a lower camera (`--look-height 8 --zoom 1`): from the default chase camera the
  view's centre, which is the aim, lies outside the lasers' gimbal.
- Measured at a 199 m rock (`--fly-parts --open ore --rock-scrape-radius 100`): 0.5 t in the bins at 18 s, 1.6 t at
  26 s, 2.1 t at 32 s; both lasers are shut down by heat from about 24 s. `make bench`: 195 fps, no memory taken.
- `make bench` runs the ore view on the Miner and fails unless a beam was seen, a chunk was held and a bin holds ore.
- `PartMiningTests` and `PartMiningReviewTests`: a whole cut, overheat and power cycle with no correction, a rolled
  hopper, a group moved in flight, loss and wrecks, edits and repair, a save flown on to the bit, six bad saves refused.

### What is not there

- The laser's head stays fixed along its axis. The beam turns within the gimbal.
- No gimbal or reach preview in the workshop, and no preview of ore an edit would dump.
- Other players are not sent a part ship's ore. Their copy of a loaded Miner flies by its dry mass, as for cargo.
- Drone ore hauling stays switched off. Drone bays and module scanners came in P9.

## P9 as built

A ship built of parts keeps work drones and scans by the block ship's rules.
`.` launches, `,` recalls, `/` fetches, `;` is the drone scan; `C`, `X` and `Y` are the module scans.

### The bay and the mast

- **Drone bay**, a stack part. S: 5 t, a 2 m cube, 4 drones, 2 leave at once. M: 20 t, a 4 m cube, 8 drones, 4 at once.
- Both: a lost drone is rebuilt in 90 s, a drone carries 5 t. The S bay carries the block bay's figures.
- Its local +Y face is the hatch (`"bay": {"face": "up"}`), turned as the part is.
- **Sensor mast**, a surface part. S: 2 t, 8 km. M: 8 t, 12 km. The cockpit's own reach stays 5 km.
- A mast only senses. It does not chart: the cockpit still does (`"charts": true`).

### The scanners

- Four surface parts, S and M: gas scanner, asteroid scanner, asteroid locator, advanced locator.
- Each S part carries its block scanner's figures. An M part scans the same and weighs four times as much.
- Gas: 1.5 km, 4 s at 6 MW, 10 s cooldown. Asteroid: 3 km, 5 s at 9 MW, 10 s cooldown.
- Locator: 5 km, 2 s at 12 MW, 15 s cooldown. Advanced: the same at 18 MW, and its pulse carries the filter.
- Standing by, a scanner draws 0.1 MW (the advanced locator 0.3 MW), as idle power.

Figures live in `parts/industrial.json` (`"bay"`, `"scanner"`, the `sensor` and `power` figures).
The capture-only round-two file is gone: every part is in the one catalogue.

### Drones in flight

- Hatch, launch, hold, staging and dock points are the block rule, asked of the bay's turned solid
  (`PartBays.Hatch`, through `DroneBayRules`). A bay rolled onto its side launches and docks through that side.
- A hatch is clear when no other live part's solid stands in the box 3 m out from it (`PartBays.HatchClear`).
  A part that only touches that box does not block it; a part that reaches over the hatch does, until it is lost.
- Drones go round the ship by its own shape (`HullDesign.KeepOut`): a capsule along the box round its parts,
  4.4 m round a core 16.6 m either way on the Surveyor. The flight radius is measured from the nose: 35.5 m.
- A fetch ends at the point straight out of a beam part's outer face (`DroneFetch.Handover`). The beam stows.
- Auto pickup, the cap of 12 drones a player, the DRONES chip, its popup, the drone scan and its hologram are the
  block ship's code, unchanged.

### Scans in flight

- A family's equipment is its best live scanner: quality, then mark, then the first in tree order (`PartHull.Figures`).
- Scans, cooldowns, power, results and the filter are the block path. Nothing was written for a part ship.
- A ship takes locators of one kind (`PartRefusal.MixedLocators`), as a ship of blocks does.
- A live mast gives the hull its reach: rings, fog, the map and what the server shows it (P6's one radius).

### Loss, edit, save

- A lost bay empties. Its drones out stay out. A lost scanner ends its scan; the next best of its family takes over.
- A branch that breaks off is a wreck: no bay and no scanner works. A ship that loses its command part loses its drones.
- A bay is the same bay across Apply and repair when it is the same part, by type and size, at the same path of
  attachments (`PartBays.Match`, which calls `PartFuel.Match` and then compares the part). It keeps its drones in,
  out and being rebuilt. A new bay starts full. Drones out of a bay that is gone are given another bay with room.
- Saved as a block ship's bays: codec 24 unchanged. A drone scan is never saved; drones out are docked by the save.
- A lost bay is saved empty, and its drones out are docked in the ship's other bays as far as those have room.
  Before, a world saved in that moment was refused when loaded. That was so for ships of blocks too.

### Versions

- Protocol 85, codec 24 and part bytes 2 unchanged: bays and scans travel and save as the stand-ins' records.
- Evaluator 32: a part ship's scanners are its module equipment and draw idle power, and its bays are bays.
- The catalogue changed, so the network and save identities change: worlds saved before P9 are refused.

### Example and checks

- `content/parts/surveyor.json`, the Surveyor: 33 parts, 38.6 m, 72.8 t dry and 93.6 t with full tanks.
  An S bay behind the fore fuselage, hatch up; an S rack (54 u) and an S beam; a gas scanner, an asteroid scanner, an
  advanced locator and an S mast (8 km). 40 MW generated, 29.1 MW with everything running.
- `--fly-parts` with `drones`, `drone-scan`, `modules`, `gas`, `module-command`, `locator-popup` or any `--module`
  flies the Surveyor. `--open modules` is the editor's Sensors list: on a part ship that is the workshop.
- Workshop cards: `--open part-edit-drone-bay`, `part-edit-scanner`, `part-edit-locator`, `part-edit-mast`.
- `make bench` runs the drones view on the Surveyor. It fails unless a drone was seen out and the bay is full again.
  `make bench-scans` repeats each module scan on the Surveyor too.
- `PartDroneTests`, `PartScannerTests`, `PartDroneReviewTests`: launch to dock with no correction, a fetch, a
  rolled bay, a blocked hatch, a drone scan, loss and wrecks, edits, saves flown on to the bit, every refusal, no memory.

### What is not there

- One S bay scans only small rocks: a drone scan takes 4 drones at a 20 m rock and 6 at an 80 m one.
- The workshop shows no hatch clearance, scan range or sensor reach. A blocked hatch is only found at launch.
- No sector scanner part and no passive sensor part. The cockpit charts.
- The work drone and the escape drone are ships of blocks (P11). Drone ore hauling stays switched off.
- Scanner models do not move. The laser's head is still fixed (P8).

## The same part across an edit

An edit keeps fuel, cargo and ore in the part that held them. This is what "the same part" means.

### The rule

- A part of the new tree is the same part as one of the old tree when its parent is the same part, it sits on the
  same node at the same U and V, and it is the same kind: the same definition id and size class.
- So the kind is asked at every step from the command part. A part behind another kind of part is another part.
- The command part is always itself: nothing is put in before the root, and an edit keeps it where it was.
- One function: `PartFuel.Match`, with `PartFuel.Kind`. Fuel, ore and cargo all ask it; so does the editor.

### What does not count

- Length. A longer tank, rack or bin is the part where it stands; its nodes keep their names.
- How it is turned, and its options (a cover, an action group).

### What does count

- Another variant of the same role is another kind: a variant has figures, nodes and a fuel of its own.
- Two trees cannot tell a swap from taking a part out and putting another in.

### What is no longer the same part

- Fuel is pumped into same-fuel room in the tree's order, then dumped (`PartFuel.Transfer`).
- Ore goes to bins of that ore first, then empty ones, then is dumped and logged (`PartOre.Transfer`).
- A loaded rack refuses the edit, on the server and in the editor's check alike (`CargoTransfer`): unload first.
- Laser heat does not ask the match: an edit starts every laser at the old hull's hottest.

### What it changes

- A segment put into a chain no longer moves each bin's ore, each tank's fuel or each rack's containers one place
  down the chain. Before, the path alone took the next part for the one that stood there.
- A Miner with a fuselage put in before its hopper keeps each bin's ore: every bin is "another part", and its ore
  goes back into the bins front first. Bins of one ore then fill front first, and their grades mix by mass.
- Tanks behind a new segment are pumped front first: 1,000, 0 and 3,000 kg become 4,000, 0 and 0. No fuel is lost.
- A ship with a segment put in before its racks is refused while a rack is loaded. Before, with the front rack
  empty, the front rack was given the load of the rack behind it.

### Limits

- A part put in before a chain of its own kind still shifts what the chain holds: a fourth bin before three bins.
  Two trees cannot say which bin is new. See Open 8.
- Swapping a part for another kind spills everything behind it too, though nothing behind it moved.

### Versions and tests

- No version moves: the rule is what a server does with an edit. Nothing on the wire or in a save changed.
- `PartEditMatchTests`: the rule against a copy of the old one over random edits, and a Miner, a tanker and a
  Freighter with a segment put in, each through a real server edit. `PartFuelTests` holds the old cases.

## Options as built

A placed part has options. A right click on it opens them. A module bay's cover is the first.

### What the player does

- Right-click a placed part in the workshop: press and release without moving. A right drag still orbits.
- The panel shows the part's name and class, a row of buttons for each option, its role's other variants and
  **Select all of this type**. A part with neither options nor variants says "NO OPTIONS".
- A choice acts on release. It is one undo step and takes the part's symmetry peers with it.
- Escape, a press outside the panel, any edit, taking a part in hand and a dialog close it.
  A tree being sent to the server offers no options.
- The same panel works on a free-standing draft and on a real ship's edit.
- Every module bay has **Cover**: **Open** (as before) or **Closed**.
- Every mining laser has **Action group**: **1** to **9**, **0** (group 10) or **None**. It starts in group 1.
  A mirrored pair takes the choice together; place the lasers without mirror to give each its own group.

### The data

- A part declares its options in `parts/industrial.json`: `"options": [{"id": "cover", "choices": ["open", "closed"]}]`.
  The first choice is the default. At most four options a part, two to sixteen choices each.
- The catalogue refuses an option the game gives no meaning (`PartOption.CheckMeaning`), sizes of one part that
  differ in their options, and `cover` on a part without slots. A new option is a case there and its words.
- A placed part keeps only what differs from the default (`PartInstance.Options`, `PartChoices`). Two parts with the
  same choices compare equal, so a choice taken back leaves the very tree it was.
- Words and panel figures are client data: `menu` and `options` in `content/visuals/part_editor.json`
  (`WorkshopMenuLook`, `WorkshopOptionWords`). The look is refused when an option or a choice has no words.
  An option's `perRow` (0 to 6) lays its choices out in rows: the group's eleven stand five to a row.

### A laser's action group

- Declared on both mining lasers: `{"id": "group", "choices": ["1", ..., "10", "none"]}`. Eleven choices of sixteen.
- The catalogue admits it only on a part with `laser` data and only with exactly these choices in this order
  (`PartOption.GroupChoices`): the place of a choice is the group.
- A part design's laser mount reports it as `DesignMount.Group` (`PartOption.GroupOf`, read in `HullDesign`).
  Everything else reads the mount, as for blocks: the server's fire plan, `GroupOf` on both sides, the strip, the popup.
- A laser that declares no option is in group 1. **None** never fires until the pilot gives it a group in flight.
- A group changed in flight is the hull's own setting, saved with it, and gone with an edit: the new hull starts in
  its design's groups.

### Files, wire and saves

- Records gain four bytes: one byte a choice, in the definition's option order (`ResolvedPart.Options`).
  A record is 28 bytes. `PartBytes.Version` is 2.
- Decoding refuses a byte past the part's options or an option's choices. So does `PartRules` for a file.
- A design file of version 1 still loads, every bay open. A version 1 file that names options is refused.
- `partDesignBytes` is 3,869 (128 records of 28 bytes). Protocol 85: design bytes travel in uploads and catalogue
  downloads, and an older build would read 28-byte records as 24.
- The group moved none of these. It is the choice byte a record already has, and the first choice is group 1, so
  every design made before it reads as it did: `PartBytes.Version` 2, protocol 85, codec 24, evaluator 31.
- `industrial.json` changed, so the network and save identities changed: a world saved before the group is refused,
  and a client of the older build is refused at the handshake.
- `DesignBytes.SaveEncoding` moves with `PartBytes.Version`, so every older saved world is refused.
  No codec change: the choice is in the catalogue's bytes.
- No content identity change beyond `industrial.json` itself, which gained the options. No evaluator change: nothing
  the flight reads depends on a choice.

### Edits that keep the choice

- Mirror and radial copies, copy and paste, grabbing a branch, parking it, undo and redo, save and load.
- A variant swap keeps the choices the new variant also declares (`PartDefinition.Keep`).
- Fuel, cargo and ore follow the same part (`PartFuel.Match`), and a choice does not make a part another part.

### Drawing

- A closed bay is another model of the same part: the bay and its cover (`PropulsionModels.BuildBayCover`, figures
  `bayCover` in `content/visuals/ship_parts.json`). `ShipPartMeshes` keys a model on definition, length and the choices that
  show (`ResolvedPart.Look`, `PartOption.Shows`): lasers in different groups are one model.
- Modules in a closed bay's slots are not drawn (`PartCovers.Over`, `ShipPartDraw.Covered`), so a cover never fights a
  module. They stay on the ship: mass, power, collision and the shield are unchanged.
- The pointer over a covered module is on its bay.
- A module whose bay is lost is drawn again: it is in the open, a wreck of its own (`WorldView.PartsLeft`).
- The workshop, a flying part ship, other players and a loaded world draw the same.

### Tested

- `PartOptionTests`: the catalogue's rules, one undo step, the default not written down, peers, copies, moves,
  variants, files of both versions, records that name an undeclared choice, fuel matching.
- `PartShipBuildTests`: a closed cover reaches the server and another player; a world saved with closed bays loads
  them closed.
- `PartShipDrawTests`, `ShipPartRendererTests`, `ShipPartModelTests`: covered modules, the model cache, the cover's
  model rules.
- `PartWorkshopTests` and `FrameOrderTests`: the panel through the real pointer path, a laser's group row included.
- `PartLaserGroupTests`: the catalogue's rules, the design's mounts for every choice, bytes and files, a mirrored
  pair, an upload seen by another player, firing only with the group, a world saved and loaded.

### Captures

- `--start local --open part-edit-options --capture-after 3`: the panel open on the example ship's bay.
- `--start local --open part-edit --part-covers --capture-after 3`: the example ship with its bays closed.
- `--start local --sector -5,0,0 --open part-build-fly --part-covers --thrust forward,boost --thrust-at 16 --look 60
  --zoom 2 --capture-after 14`: the ship built in the session, bays closed, in flight.
- `--start local --open part-edit-groups --capture-after 3`: the panel on a laser of a mirrored pair in group 3.
- `--start local --sector -5,0,0 --open part-build-fly --part-groups 2,3 --capture-after 16`: the Miner built in the
  session with its lasers in groups 2 and 3; the strip shows both cells. `--part-groups` takes one group a laser,
  in the tree's order, 0 for none.

### What is not there

- Two options: the cover and a laser's group. Tank fuel is a later option of the same kind.
- No way to give the two lasers of a mirrored pair different groups but to place them without mirror.
- Drone bays, racks and hoppers have no doors.
- The cover does not open or close in flight; it is chosen in the editor.

## P10 as built

Every new owner starts in the Starter, a ship of parts that only flies. How to work on it: `AGENTS.md`,
"The starting ship".

### The ship

[content/parts/starter.json](../../content/parts/starter.json), `starter` in `fleet.json`. Every part is XS, in the
sleek skin. Since 2026-12-20; see "XS and skins as built".

- Cockpit (reactor, battery and gyro built in), a drive unit on its tail, a clip-on hyperspace drive on the drive unit.
- Six thrusters: on the cockpit's port, starboard and top, on the drive unit's port, starboard and belly.
- 9 parts, 11 hidden boxes, 289 bytes, 2.5 t full, 1.5 x 1.5 x 4.2 m.
- No shield. No laser, rack, beam, drone bay, hopper, bin or scanner. The cockpit senses 5 km and charts.

Figures (`StarterShipTests` prints them as `STARTER` lines):

- Push: 8.84 m/s² forward, 4.82 back, 4.02 up and down, 3.21 each side. Rated 178 m/s, 357 boosting.
- Turn: about 55, 59 and 139 degrees a second (pitch, yaw, roll).
- Power: 2 MW made, 0.1 MW idle, 1.5 MW with every jet firing. Battery 12 MJ.
- Fuel: 550 kg bipropellant, 17 minutes of the engine at full.
- Drive: hyperspace, 800 km, 3.7 MJ a jump, charged at 1 MW in about 3.7 s.

### Who gets it

- Every server, local or dedicated, saved or not (`ServerConfig.FirstShip`, default `Starter`).
- `--part-ships` is gone. A saved world finds the starter by its bytes or appends it once, at every start.
- Content with no `starter` entry (the test fleet) gives the pod.
- The pod stays a block design: the block New ship template, the block captures and the escorts of block views.
- The save rule "pod, drones and starting fleet are block designs" was kept here; P11a changed it ("P11a as built").

### What flies what (scripted runs)

- The Starter: every view not named below, `--open jump`, `info`, `command`, `map`, `scan` and `edit` (the workshop on it) among them.
- The example with the role: `cargo` (Freighter); `laser`, `ore`, `action-groups` (Miner); `drones`, `drone-scan`,
  `modules`, `gas`, any `--module` run (Surveyor). `part-fly*` and `--fly-parts` fly an example too.
- The Prospector: `edit-*`, `new-ship*`, `exhaust-shield*`, `rock-scrape`, and any view with `--fly-blocks`
  (P11a moved `exhaust-shield*` to the Skiff and `rock-scrape` to the Starter).
- A player never meets `--fly-blocks` or `--fly-parts`: both need `--capture` or `--bench` in a private local game.
- `make bench` kept its block lines on the Prospector with `--fly-blocks` until P11a removed them.

### Versions

None moved. Ship files are in no identity, the starter is an ordinary appended design, and no layout or
arithmetic changed: protocol 85, save codec 24, `PartBytes.Version` 2 and evaluator 32 stay.

### Tested

- `StarterShipTests`: XS parts in the sleek skin and their roles, 8 to 12 parts, 4 to 5 m, no shield, push and turn
  on every axis, braking at half the forward push at least, power for every jet and for the drive, 15 minutes of fuel
  at least, the drive's range and energy, bytes under `partDesignBytes`.
- The same class, through a real server and client: a long manoeuvre never corrected and brought to rest, the
  drone and back, a 30 km jump, a second ship built in the workshop, a world saved and opened with the starter once.
- `DedicatedWorldTests`: a dedicated server gives the starter and refuses `--part-ships`.
- Tests of block behaviour ask for the pod (`FirstShipChoice.Pod`); tests of part roles for the example.

### What is not there

- Nothing refuels it: 550 kg is all it has (Open 11).
- No laser or rack: a new player builds a ship that mines from the drone, for free (P3, P8).

## XS and skins as built

What the owner asked on 2026-12-20 ("Decided: the XS class and a small starter", "Decided: skins"). How to work on
it: `AGENTS.md`, "Ship rework part models" and "The starting ship".

### The class

- XS is 1 m across (`industrial.json`, `sizes`), half of S. It has no bay: nothing fits a slot in it.
- Its joint outline is the class's own, so XS parts meet flush as S parts do. An XS adapter steps up to S.

### The parts

All in `industrial.json`. Figures are what the file says; nothing of S or M changed.

- **Cockpit XS**: 1.0 t, 1 x 1 x 1.6 m. Senses 5 km and charts. Built in: a 2 MW reactor, a 12 MJ battery and a
  3 kN·m gyro drawing 0.1 MW. Pads: top, port, starboard.
- **Drive unit XS** (`driveUnit`): 0.45 t dry, 550 kg bipropellant, one 10 kN main engine burning 0.25 kg/s,
  0.3 MW. 1 x 1 x 2.6 m. Pads: top, belly, port, starboard. It is a tank and a jet in one: `PartDefinition.Tank`
  and `Jet` say so, never the role.
- **Thruster XS**: 0.04 t, five nozzles, 2 kN, 0.05 kg/s, 0.04 MW. 0.3 x 0.3 x 0.23 m, on a surface.
- **FTL drive XS**: 0.25 t, hyperspace, 10 sectors, 1 MW to charge. 0.4 x 0.7 x 0.24 m. Clipped onto a surface:
  no bay of any class fits it, so it is always external.
- **Adapter XS**: 0.35 t, XS nose to S tail. One skin.

### Figures any part may carry

- `generation` (MW), `storage` (MJ) and `torque` (kN·m, drawing the part's `power`) are read from any part
  (`PartDefinition.PowerFigures`, `PartDrives`). A reactor, battery or gyro module has them as before.
- A jet's `power` is its own draw, so a jet may not carry torque. `PartCatalog` refuses it. A craft of one part
  (a drone) is the exception: its figures go in one module of its own and its idle draw is `idlePower`.
- The same figures come out for every existing part: `ContentIdentity.EvaluatorVersion` did not move.

### Skins

- `PartOption.Skin`: choices `industrial`, then `sleek`. The four XS parts with their own models offer both.
- It shows (`PartOption.Shows`), so a skin is a model of its own; it never changes a box, node, figure or cost.
- Definitions of one id and other sizes may differ in skin alone (`PartOption.Same`).
- Sleek: flush faceted panels lofted through octagonal sections, thin seams, a few light strips, a recessed bell,
  dark thruster ports. No trusses, pipes or rails. Figures are `sleek` in `ship_parts.json` (`SleekLook`).
- The right-click panel shows Skin, and under it Whole ship: every part that offers a skin takes this part's, in
  one undo step (`PartDraft.SetOptionEverywhere`).

### Versions

- Protocol, save codec, `PartBytes.Version` and evaluator did not move: no layout or arithmetic changed.
- `industrial.json` changed, so the content identity did: older worlds and older clients are refused.

### Tested

- `ShipPartModelTests`: both skins of every XS part under the model rules; the XS joint face.
- `PartOptionTests`: the skin is declared where it should be, Whole ship is one undo step and look only, the
  cockpit's built-in figures.
- `StarterShipTests`, and `WorkshopWholeShipGivesEveryPartTheSkinOfThePartClicked` in `FrameOrderTests`.

### What is not there

- XS fuselage, tank, bay, shield and role parts.
- The industrial XS thruster and FTL pod are plain: they were built to pass the rules, not judged by the owner.

## S and M skins as built

All 55 S and M ship part definitions offer industrial and sleek. The two drone craft keep their own models.
Whole ship changes every eligible part together, including mixed-size ships like the Skiff.

- The cockpit, engine and thruster share the XS shapes. The adapter meets both class outlines.
- Fuselage, truss, tank and ore bin add a panel per length step. The truss has an enclosed spine.
- The rack, hopper and drone bay stay open. Service bays have separate open and closed models in each skin.
- Modules, instruments, turrets, plates and hardpoints keep their original sockets and mounting planes.

Covers and laser groups survive a skin change. Boxes, mass, nodes, shields and flight stay the same.
The catalogue changes the content identity, so older worlds and clients are refused. The record layout stays the same.

`ShipPartModelTests` checks both skins, mixed joint outlines and clear openings.
`FrameOrderTests` clicks Whole ship on the Starter and Skiff. `PartOptionTests` checks the Miner's covers and groups.

## P11a as built

The first half of P11: the two drones are ships of parts, and no view, benchmark or tool flies a ship of blocks
unless it is about the block editor. Block ships still exist. How to work on it: `AGENTS.md`, "The drones".

### The drones

Each drone is a ship of one part, a **craft** (`"craft"` in `industrial.json`):

- `escapeDrone`: the pilot's drone. 0.75 x 0.75 x 1.0 m, 40 electric jets, a rift drive (0.8 MW, 10 sectors).
- `workDrone`: a bay's drone. A body box and an aft mass box (the mass centre sits on its pods), 24 electric jets.
- Ship files `content/parts/escape_drone.json` and `content/parts/work_drone.json`, each one part.
- `fleet.json` names them as objects (`file`, `name`, `class`, `color`); a string still names a block design.
- New definitions: these two, nothing else. Their cards in `part_editor.json`; the escape drone's look in `propulsion.json`.

Rules of a craft (`PartCatalog`, `PartAdmission`):

- A craft carries its own figures: torque, idle power, generation, storage, shield. No tank, no fuel.
- It is the whole tree: a craft in a tree of more parts is refused (`PartRefusal.CraftPart`).
- Only the escape drone may have a drive. The workshop hides both.
- A drone has no flight computer switch (`HullDesign.ComputerSwitch`): its pilot or its order flies it with the computer on.

Figures (`EscapeDroneTests` prints them as `ESCAPE` and `WORK` lines):

- Escape drone: 5.17 t, 11.6 m/s² forward, 5.8 back, 2.9 each side. The block drone's push, to the third decimal.
- It turns faster: 90, 155 and 124 degrees a second (pitch, yaw, roll) against 51, 52 and 59, as jets add torque.
- 517 hull points (100 a tonne) against 500. Three axes empty its battery in 32 s; boost in 2.7 s.
- Work drone: 2.82 t, 5.3 m/s² every way, the block work drone's push. 282 hull points.
- A one-part drone is lost whole: a hit that takes its part takes the drone.

What stays the same:

- The pilot is put in the escape drone on loss and on stepping out; it jumps by rift; the New ship dialog opens from
  it; `Ctrl` with the editor key edits it (the workshop).
- Work drones launch, hold, recall, dock, fetch and scan by the bay's rules, with the same caps, wire and save.
- A work drone is drawn by its own model (`BuildWorkDrone`), one nozzle a jet, with its glow and carry beam.
- Collision, picking and the shield come from the part's solids.

### Roles are held to their kind

The rule "pod, drones and starting fleet are block designs" became "each role is the right kind"
(`GameContent.RoleKinds`, asked by `GameContent.Load`, `ServerSave.RestoreContent` and `DesignDownload`):

- The pod and the starting fleet are of blocks: the block New ship template and block tests use them.
- The drone and the work drone are of the kind this content gives them: a save or a server whose drone is of the
  other kind is refused. Two clients and a server never disagree on how a drone flies.
- The escape drone is a small craft; the work drone a small craft with no drive.
- A saved hull that calls itself an escape drone must be of the drone's design.

### The pod

Kept until P11b, which deleted it with the block editor ("P11 as built").

### What flies what (scripted runs)

- The Starter: every view not named below, `rock-scrape` among them. The populated scene (`--visual-scene`) went in P11b.
- The Skiff: `exhaust-shield*` (it has the shield the starter lacks), `--fly-parts`, `part-fly*`, the gas pilot line.
- The example with the role: as in P10. `make bench` and `make bench-scans` fly only these and the Starter.
- The Prospector: the block editor's views (`edit-*`, `new-ship*`, the bench's `edit-cargo`, `edit-menu`,
  `edit-dump`, `edit-mirror`), the populated scene's `repair` (dents are a block look), and `--fly-blocks`.
  All of them die with the block editor.

### Versions

None moved by hand. `industrial.json` changed, so the content and save identities did: older worlds and clients
are refused. No layout or arithmetic changed: protocol 85, save codec 24, `PartBytes.Version` 2, evaluator 32.

### Tested

- `EscapeDroneTests`: figures against the block drone, electric flight, a push either way that never turns, a save
  and load with the pilot in the drone, 899 ticks after the load to the bit.
- `StarterShipTests`, `PartShipLossTests`: the pilot's drone is an `escapeDrone` part, flown and never corrected.
- `PartDroneTests`: launch, hold, recall, fetch and scan with `workDrone` parts through real servers and clients.
- `PartDroneModelTests`: one nozzle a jet, the model about the part's box.
- The role rules in `DesignTransferTests`, `PartShipSaveTests` and `SaveLifecycleTests`.

### What is not there

- The escape drone has no lit glow parts; the work drone keeps its own.
- The workshop on the escape drone warns of no main engine and no reactor: its warnings do not read a craft's own
  figures (Open 34). Parts added to it are refused (`CraftPart`); a design loaded over it can be applied, as before.
- The fixture fleet's drones (`tests/Prospect.Tests/fixtures/ships`) stay of blocks, for block tests.

## P11 as built

The second half of P11 (P11b): block ships, the block editor and everything only they used are deleted. Every
hull is a ship of parts. How to work on it: `AGENTS.md`, "Part ships in play" and "The starting ship".

### What the player sees

- A new game starts in the Starter, as since P10. Nothing a player owns or meets is of blocks.
- The editor key in a ship opens the part workshop on it. In the drone it opens New ship, which builds a lone
  cockpit and opens the workshop on it. The dialog has no Blocks or Parts choice any more.
- `Ctrl` with the editor key opens the workshop on the drone, as before.
- Worlds and designs saved by older builds are refused.

### What went

- Designs of blocks: `BoxDesign`, block design files, the block catalogue (`blocks.json`), the Prospector and the pod.
- The block editor: `BuildDraft`, the block `ShipEditor`, its screens, menus, palette, mirror, snap, box select and
  saved block designs.
- Block simulation: `BoxHullSums`, `HullConnectivity`, `FaceMounts`, `OpenFaces`, `EditFuel`, the block shield
  shell (`ShieldSurface`) and the block wreck split. Collision keeps one path: oriented part solids.
- Block drawing: block meshes, damage meshes, block part models (engines, tanks, cold gas arrays, racks, bays,
  scanners, turrets) and their looks.
- Tooling only blocks used: `--fly-blocks`, `FirstShipChoice.Pod`, the populated scene and its tools, the locator
  capture copy (`tools/prepare_locator_capture.py`), the block half of `tools/prepare_scan_bench.py`.

### What stayed, with block names

- `HullDesign` keeps one stand-in block a part (`PartHull.Carrier`), so alive bits, hit points and the wire stay
  as they were: "block" there means "part". Renaming it touches every system; it is left for its own change.
- `content/net/blocks.json` (catalogue and transfer budgets) and `BlockStateStore` keep their names for the same reason.
- `GridFrame` stays: containers collide as axis-aligned boxes with it.

### Rules carried over

- Rules of flight, power, cargo, mining and drones that were written for blocks now live in
  `content/rules/ships.json` (the old `blocks.json` rules, limits and tiers) and `content/parts/industrial.json`.
- Tanks are one table: at most `TankFuel.MaxTanks` (127), sent as doubles in the snapshot header.

### Open 34, fixed

The workshop's warnings on a craft read the craft's own push and generation: the escape drone no longer warns of a
missing engine or reactor.

### Versions

- Protocol 87: the snapshot header's tanks are always doubles (at most 1,179 bytes), the block design encoding and
  the block editor's messages are gone.
- Save codec 25: no block hull, block design or block catalogue in a world.
- `DesignBytes.Version` -2: only part designs exist; bytes of the old part encoding (-1) are refused.
- Evaluator 32, unchanged: part figures come out the same. The content identity moved with the content files.

### Tested

Tests of block-only rules were deleted. Tests of rules that still exist fly ships of parts: the Starter, the Skiff,
the Miner, the Surveyor, the Freighter, or small trees from `TestShips`. `FleetContent` keeps a starting fleet of
part ships (Skiff, Miner, Surveyor) for tests that need several owned hulls and every drive kind.

### What is not there

- Dents are replicated but not drawn: a ship of parts has no dented model. Built in P12c.
- Fuel kinds other than bipropellant have no part.

## P12a as built

A hard crash breaks joints: what hung on a broken joint leaves as one wreck. Ramming is held down by caps.
How to work on it: `AGENTS.md`, "Joints and ramming (P12a)".

### What the player sees

- A ship struck hard from the side snaps in two. A straight nose hit crumples it and leaves it in one piece.
- Both ships feel the shock: a long wedge that strikes at an angle snaps its own tip off.
- A giant's ram never kills a small ship. Past about 100 m/s it can leave the pilot with half a ship.
- That half has no power or no fuel in every case measured. The way out is then the escape drone, as decided.
- Flying, turning and docking never break anything.

### The rule

- **The ship is one rigid body.** So what a joint carries is arithmetic: what the parts behind it gain in the
  blow, less what the blow gave them itself. That is an impulse and a moment about the joint.
- **Load** = (impulse + moment / half the class width) / what the size class holds. Over 1, it breaks.
- **Pressed together counts for a tenth** (`jointPushShare`). A pull, a push sideways and a bend count in full.
- **Strength** is the smaller size class of the two parts, never their weight.
- Fuel, cargo and ore count in the weights.

Which joints break in one crash:

- The most overloaded breaks first. Of equals, the first in the tree.
- Its far side is then on its own. The rest is asked again, as each piece that was touched takes only its own share
  of the blow. So a break eases the others.
- At most `jointBreaks` (3) a crash: a ship leaves in a few large pieces.
- A module never breaks out of its bay. It leaves with the bay.

### What holds ramming down

- **A cap on damage** (`collisionDamageCap`, 3,000 points) and **on shock** (`collisionShockCap`, 6,000 t·m/s).
- **A ram never takes more than 60 % of a part** (`ramPartShare`). So one ram destroys no part it found whole.
  A second ram can.
- **The caps hold for the whole ram**, however often the two ships touch in it. See the next section.
- **The shield goes first.** Joints feel the share of the shock that got through.
- The world setting `collisionDamage` scales both, so at 0 nothing breaks.

### One ram, one record

Each ship keeps a record of every ram it is in: at most 4, one a ship on the other side.

- **Opens** at the first contact between two ships over the safe speed. **Ends** `ramSeconds` (3.5) later.
  No contact renews it: whoever still pushes after that starts a second ram.
- **A spent budget also spares a ship from a second honest hit** by the same ship inside those 3.5 seconds:
  what the first took is not taken twice.
- **Holds** what is left of the damage, the shock and the breaks, and how much of its 60 % each part has given.
- **Another ship is another ram**, with a whole budget of its own. A scrape along one ship spares nobody from the next.
- **A rock opens none** and has no 60 %. Flying into one nose first at 100 m/s still kills.

**What comes off a ship is still that ship** to whoever it rams, so none of it brings a budget of its own:

- the pieces that broke off it, however often they break again;
- its escape drone, launched or got out in after a loss, every tick if the pilot likes;
- its work drones.

**Pieces of one ship** that strike each other are still in the ram that broke them apart, until that ram is over.
A light touch by a third ship in between changes nothing.

**A fifth ship** at the same moment gets no record. Its contact draws on the one with the most damage left.

- So nothing makes a spent ram whole before its 3.5 seconds are over: not a light touch, not twenty.
- Light touches cannot protect a ship either: what they left unspent is there for the next.
- A ship is never hurt by more than four whole rams at once. Only with all four spent does a fifth ship do nothing.

Strength by class, in `parts/industrial.json` (`jointStrength`, t·m/s): XS 150, S 3,200, M 9,600, L 38,400.
S was 2,400 until 2026-12-22: see "Stronger S joints" below.

### Measured: before

The old rule: excess speed squared × reduced mass × 0.02, the same to both ships, split over the touched parts.

- What went over a part's hit points was lost. The ship's total never mattered.
- So a small ship died of its **cockpit's own hit points**: 100 on the Starter, 320 on the Skiff.
- The giant killed the Starter from 50 m/s, nose on and glancing, and the Skiff from 50 m/s, from the cockpit's side too.
- A shield of 1,500 hardly changed it.
- An equal giant died nose on from 20 m/s.

### Measured: now

Measured again with the cracks, the spin limit and the limited push of P12b, and the S joint at 3,200.

A 968 t wedge rams each ship (`RamBalanceTests`). Each figure is the whole collision: every contact until the ships
have been apart for 3 seconds. No ship is killed and no part destroyed, at any speed up to 356 m/s (boost), from any of
26 directions at the cockpit, with or without a shield. "Snaps" is parts left of all parts.

| Struck | 20 and 50 m/s | 100 m/s | 178 m/s (rated) | 356 m/s (boost) |
| --- | --- | --- | --- | --- |
| Starter, nose on | crumples | crumples | crumples | snaps, 4 of 9 |
| Starter, from the side or glancing | crumples | crumples | snaps, 4 of 9 | snaps, 4 of 9 |
| Skiff, nose on | crumples | crumples | crumples | crumples |
| Skiff, at the cockpit or the middle | crumples | snaps, 6 of 21 | snaps, 6 of 21 | snaps, 6 of 21 |
| Skiff, at the tail | crumples | crumples | snaps, 6 of 21 | snaps, 6 of 21 |
| Skiff, glancing | crumples | crumples | crumples | crumples |
| Skiff with shield: nose, middle, tail, glancing | crumples | crumples | crumples | crumples |
| Skiff with shield, at the cockpit | crumples | crumples | crumples | snaps, 6 of 21 |
| Equal giant: cockpit, middle, tail | snaps, 21, 23 and 32 of 46 | the same | the same | the same |

- **Crumples:** parts down to 40 % at worst, every jet still firing.
- **Several contacts:** 17 of the 100 collisions from 20 m/s up touch more than once. No ship lost more than
  3,000 points in one.
- **The ram's own spine:** glancing on an equal giant, its tip snaps off from 20 m/s (33 of 46 parts left).
  It can lose parts on a Skiff too, from 100 m/s (33 of 46 left).
- **A shield does not always save it.** Struck at the cockpit under boost, the Skiff snaps.
- **Ships of one size:** Skiff on Skiff crumples at 50 m/s. It snaps at the cockpit from 100, in the middle from 150.
- **Rocks:** 4 m/s does nothing. Nose first at 100 m/s kills the Starter and the Skiff, as before.

### Stronger S joints (2026-12-22)

The owner's choice, over dents that weaken joints. Only the S figure moved: 2,400 to 3,200.

- A bare Skiff rammed by the giant at 50 m/s snaps from 9 of 196 odd directions. Before, 53.
- A hard crash still snaps it: from most odd directions at 100 m/s and up, and `--ram-ship 150` (Skiff on Skiff).
- Nothing is killed and no part destroyed, as before. XS, M and L are unchanged, so the Starter is too.

Snaps from the 196 odd directions (98 ways, at the cockpit and at the mass centre), before and after:

| Struck | 30 m/s | 50 m/s | 100 m/s | 150 m/s |
| --- | --- | --- | --- | --- |
| Starter, bare (XS) | 0 and 0 | 0 and 0 | 0 and 0 | 15 and 15 |
| Skiff, bare | 0 and 0 | **53 and 9** | 131 and 107 | 153 and 141 |
| Skiff with shield | 0 and 0 | 2 and 1 | 60 and 17 | 97 and 59 |

Why 3,200 and not more:

- 3,400 still snaps `--ram-ship 150`; 3,500 and up do not. Nor does 4,800 at 300 m/s: equal ships could not snap
  each other by a ram into the middle.
- At 4,800 the bare Skiff at 50 m/s would snap from none of the 196; at 3,400 from 3.
- A Skiff that snaps keeps 6 of its 21 parts, the cockpit's half, and cannot fly. The escape drone is the way out.

`RamBalanceTests` holds it: at 50 m/s a bare Skiff snaps from at most one side in twenty, and still snaps at 178.
Over all its 2,482 rams 686 snap the ship. Before, 773.

### One tick, both sides

- A torn joint lives only inside a tick. The split that a lost part uses takes the ship apart in the same tick.
- So a tick never ends with a ship in two pieces, and a torn joint is never sent or saved.
- **No tick ends in the tunnel without a drive.** A ship in pieces does not fire its drive in that tick. It jumps a tick
  later if what is left of it has one. A ship that lost its drive while turning or charging drops the jump.
- A client breaks the joints of its own ship by the same code and sheds the branch in the same tick.
  It makes no wreck and ends no ship.
- A client is told the rams of its own ship in the snapshot header and predicts later contacts with the same budget.
- A save keeps every ship's rams, so a world closed in the middle of one plays on to the bit.
- **A loaded rammer** can fool a client: it does not know another player's cargo and ore, so it may predict other
  breaks. The server's word replaces them within a few snapshots, with nothing left over.

### Versions

- Evaluator 35: a crash is worked out differently from the same files.
- Protocol 88: the own ship's rams in the snapshot header.
- Save codec 27: every ship's rams, the ship a hull came off and what broke it off.
- `ships.json` and `industrial.json` changed too. Older worlds and clients are refused, with no migration.
- The S joint of 2026-12-22 changed `industrial.json` again, so the content identity moved: older worlds are refused.
  No version was bumped: the arithmetic is the same.

### Tested

- `PartJointTests`: the load against a second copy written the long way, a dumbbell, a chain struck on the nose, an arm
  struck side on, class-only strength, the order and number of breaks, the shield, a second ram, bad content, no memory.
- `JointSessionTests`: a client that predicts sheds the same parts for the same tick and is corrected by nothing
  afterwards; fuel, ore and cargo kept to the last kilogram; a world saved in the tick of the break flies on to the bit;
  no memory.
- `CrashRecordTests`: the record's rules (nothing renews it, rocks open none, a full table, pieces of one ship), joints
  in hull slots past 255, and no tick that ends in transit without a drive.
- `RamBudgetTests`: a drone launched every tick at 250 m/s, every hull that comes off a ship, a ship's own tail after a
  light touch, and wrecks made in the middle of a jump that every client can read.
- `RamSessionTests`: a client that joins in the middle of a ram agrees, a save in the middle of one plays on to the bit,
  hostile bytes and saves are refused, a drive lost as it fires, and a loaded rammer.
- `RamBalanceTests`: the table above over whole collisions, and the owner's rules at every speed in it.
- Capture: `--open part-fly --ram-ship 150` (a copy of the ship strikes yours from the right).

### What is not there

1. Weapons do not break joints: there are none. `PartJoints.Tear` is the one call a hit will use.
2. The workshop does not show what a joint holds.
3. No drawn dents. Built in P12c. Cracks are "P12b as built".
4. Nothing is seen or heard at the break itself: no sparks, no sound.

## P12b as built

A part under half its hit points is cracked: it shows, it works worse, its tank leaks and it tears off sooner.
A crash can no longer spin a ship wildly, and escape drones cannot be launched back to back.
How to work on it: `AGENTS.md`, "Cracked parts, crash spin and the drone's wait (P12b)".

### What the player sees

- **Fractures** on a cracked part: dark, angular breaks over its whole skin. Every player sees the same ones.
- **A vent** on a cracked tank: a thin pale puff from one spot, until the tank is empty.
- **The Ship window (`I`), DAMAGE:** each cracked part and what it costs, such as "60 % thrust" or "leaks 34.7 kg/s".
- **The fuel readout** counts the leak in its flow and in its minutes left. The flow is red while a tank leaks.
- **One notice** when parts crack. A crash leaves one, not twenty. A click opens the Ship window.
- After a hard crash the ship tumbles for some seconds, and the gyro stops it.

### The rule for cracks

**A cracked part gives 60 % and takes what it always took.**

| Part | While cracked |
| --- | --- |
| Engine, thruster, drive unit | 60 % thrust for the same fuel and power |
| Reactor | 60 % power |
| Battery | room for 60 % of the energy |
| Gyro | 60 % torque |
| Shield emitter | recharges at 60 %; the shield is as large |
| Jump drive | charges at 60 %; same range, same energy |

- **Cockpits and drones** follow the same rule through what is built into them.
- **Tanks leak** into space at one rate: ten minutes from full to empty. A leak pushes nothing.
- **Joints** beside a cracked part hold 75 %. Two cracked neighbours count once.
- **Everything else works as before:** sensors, scanners, lasers, tractor beams, racks, hoppers, bays and bins.
- **Repair** in the workshop mends cracks, as it mends lost parts.

What does not leak:

- A wreck. Nothing of a wreck works, its leaks among it.
- A ship in the jump tunnel. No tank changes there.
- A lost tank: its fuel went with it, as before.

**A battery that cracks spills what no longer fits,** in that very tick. A shield does the same if it ever holds more than
the ship can. So no tick ends with more in a ship than it has room for, and every tick can be saved and loaded.

Top speed falls with the push: a Skiff with every part cracked is rated 137 m/s, not 177.

### The rule for spin

- **A crash leaves a ship turning at most at 3 rad/s** (`crashSpinLimit`), against ships and rocks alike.
- **A ship that already turned faster keeps its spin.** The limit brakes nothing.
- **It cannot steer.** It only takes away from what the blow would have added.
- It needs no budget a ram: it asks the spin there is, so many contacts cannot stack past it.
- **The limit makes no energy, by the moments a contact uses.** Where it takes spin away, the push is worked out with
  the spin that is left. Before, the push stayed whole: a spinning Skiff came off a rock with 352 kJ more than it had.
- **A small gain is left, and is older than the limit.** A contact knows a ship's inertia about its three own axes only.
  A ship flies by the full tensor, and measured by that a crash can add a little:

| Measured by the full tensor, shipped ships | Most energy gained |
| --- | --- |
| A contact the limit changes | 1.7 % of what the ship had (the Starter, empty) |
| Any other contact, as before this slice | 3.2 % (the same ship) |
| The Skiff | 1.1 % |

- **What one ship gains the other gives.** Each has its own limit, and the push on the two stays equal and opposite.
- **Under the limit nothing changed,** to the last bit.
- **Joints and parts feel the blow the crash alone would give.** The limit is a rule of the game, so it spares no joint
  and breaks none.
- **A struck ship flies only the rest of its tick.** A light hull thrown back at 400 m/s could come out on the far side of
  the ship that threw it. The ship that struck stands still for that rest, so two hulls never pass through each other.

### How long a ram lasts

**3.5 seconds** (`ramSeconds`). It was 2 in P12a and 5 for a while in this slice.

- Too short, and one long crash counts as two rams. The second may kill.
- Too long, and it spares a ship from hits it should feel.
- The shortest value at which one ram kills nobody was measured. The same rams at each value:

| Seconds | Killed, of 2,482 from every side | Killed, of 4,000 at random |
| --- | --- | --- |
| 1 | 11 | 0 |
| 2 | 6 | 0 |
| 2.5 | 0 | 0 |
| 3 | 2 | 0 |
| **3.5** | **0** | **0** |
| 5 | 0 | 0 |

- At 3.5 another 16,000 random rams killed nobody either.
- The longest crash of the 2,482 is now 6 seconds; before the limited push was worked out right it was 52.
- So 12 of them do outlast one ram, and 2 of those go below the 40 % where one ram stops: a part at 39 % and one at 34 %.
  Of the 20,000 random ones a single ram did, at 31 %.

### The rule for the drone

- **1.5 seconds between two launches** (`escapeDroneWaitSeconds`). The server decides.
- **Never after losing a ship:** that pilot gets a drone at once.
- **A refusal is said,** where the game says a ship is out of your sector: "The next escape drone is ready in 1.2 s".
  A world too full for a drone now says so too; before, nothing happened.

### Measured: rams

The same 968 t wedge, before this slice and after. Spin is the most at any moment, in rad/s. "Push" is what is left of
the ship's strongest push and "fuel" of its full tanks when the crash ends.

| Struck, no shield | Spin before | Spin now | Cracked | Push | Fuel |
| --- | --- | --- | --- | --- | --- |
| Starter, side, 50 m/s | 16.3 | 3.0 | 3 | 75 % | 99 % |
| Starter, glancing, 100 m/s | 61.5 | 3.0 | 1 | 100 % | 100 % |
| Starter, glancing, 356 m/s | 237.8 | 3.0 | 1, snapped | 27 % | 0 % |
| Skiff, cockpit side, 50 m/s | 4.3 | 3.0 | 3 | 100 % | 100 % |
| Skiff, tail side, 50 m/s | 5.2 | 3.0 | 3 | 67 % | 99 % |
| Skiff, tail side, 356 m/s | 37.1 | 3.2 | 0, snapped | 1 % | 0 % |

- **No ship killed, no part destroyed** by one crash: 2,482 rams from every side, up to boost speed,
  130 of them on a Skiff with its shield up.
- **Up to 50 m/s** the five ways of the table leave every ship able to fly, with at least 67 % push, 99 % fuel and
  nearly ten minutes before the leaking tank is dry.
- **From 196 odd directions** the Starter flies on at 100 m/s and under. The Skiff does at 35; at 50 it snaps in 9
  (53 before the S joint of 2026-12-22; Open 53).
- **Weaker joints change nothing here:** 686 of the 2,482 rams snap the ship, and the same 686 without cracks.
- **A ship that snapped** may tumble at up to 3.2 rad/s: no blow turns it faster than 3, but an uneven piece wobbles.
- **A ship that did not snap** stops tumbling within 9.1 seconds.

### Measured: the rest

- Skiff: a full tank (20,800 kg) leaks 34.7 kg/s. Starter: 0.92 kg/s of 550 kg. Ten minutes each.
- Two seconds of full thrust: 17.5 m/s whole, 10.5 m/s cracked, for the same 29.2 kg.
- A client flying a cracked, leaking ship: 900 snapshots, none corrected. Through a tank running dry: 300, none.
- Drawing: a cracked, leaking Skiff under boost runs at 163 fps with 0 bytes taken in the frame loop.

### Why nothing new is sent or saved

- **The crack is worked out from the hit points.** Every hull record and every save carries those in full, as the very
  floats the server has. So both sides find the same parts cracked, to the bit.
- No byte was added to a hull record or to the header, so 255 hulls still fit a snapshot.
- The fractures' pattern comes from the part's number and place, so every player sees the same.

### Versions

- Evaluator 40: 36 is the spin limit, 37 the cracks, 38 the spilled charge, 39 the limited push, 40 the rest of a struck
  ship's tick.
- Protocol 89: the refusal of a drone (message 53).
- Save codec 27: unchanged.
- `ships.json` gained six figures. Older worlds and clients are refused, with no migration.

### Tested

- `PartCrackTests`: the rule, each share, the leak's books to the kilogram, wrecks, joints, a leaking ship no snapshot
  corrects, another player's cracked ship, no memory.
- `PartCrackViewTests`: which parts are drawn cracked, the vent's place on every shipped ship, the words, one notice a crash.
- `CrashTurnTests`: a million random contacts, ship on rock and ship on ship: momentum kept, the spin limit held, the
  same bits where the limit does not bite, and no energy made by the moments a contact uses. By the full tensor of the
  shipped ships, at most 3 % where the limit bites and 5 % elsewhere.
- `RamBalanceTests`: the owner's rules, now with thrust and fuel left. `HullCollisionTests`: no two hulls inside
  each other, and no pair at up to 400 m/s on the wrong side of each other after a tick.
- `PartCrackSaveTests`: worlds saved in every tick of a crash and of a blind jump all load.
- `PredictionCorrectionTests`: a client that stalls up to 12 ticks catches up and is compared at the same tick.
  After a longer silence it takes the server's word, with no correction.
- `FleetInViewTests`: 64 of the largest ships come into view and the client's tick takes no memory.
- `ControlRangeTests`: the drone's wait. `PartShipLossTests`: repair mends cracks.
- `PartShipSaveTests`: a world saved in the middle of a leak plays on to the bit, two servers side by side.
- Capture: `--open part-fly --crack-part all,2`.

### What is not there

1. No dents. Built in P12c.
2. No fragments, sparks or sound when a part cracks.
3. The workshop does not mark cracked parts on a damaged ship.
4. The target panel does not say which parts of another ship are cracked. The model shows it.

## P12c as built

A hard crash crumples a ship where it was struck, and every player sees the same dents.
How to work on it: `AGENTS.md`, "Dents (P12c)".

### What the player sees

- The metal is pushed in where the ship was struck, the way the blow went. A harder blow goes deeper and wider.
- A dent is creased and folded, darker in its folds, with scored bare metal on the creases of a hard one.
- Cracks (P12b) stay where they were and lie over the dent.
- A dent spans parts: two parts at a joint bend as one, and a module stays under its bay's cover.
- A branch that tears off keeps its dents. A repair takes them all away.
- The workshop shows the ship whole.

### The design

- **A dent is a mark on the ship, eight bytes:** the part struck, the place on it, the way of the blow and how hard it was.
- **Only the server makes one,** from the contacts it already works out. Nothing that flies, collides or hurts reads one.
- **Whatever is near is bent by it, not the struck part alone.** The same bend is worked out for every part in reach, so
  two parts that meet at a joint move as one: no gap opens, and a module stays under its bay's cover.
- **Known from the version number every hull record already carries.** A player who sees a ship with a newer number asks
  for its set: one reliable message of 128 bytes. So a late arrival needs no rule of its own.
- **The old dents were reused.** Sending, recovery and saving were built for ships of blocks and drawn by nothing. The record
  is new: one a block, on the face of a box, could not say where on a part or which way.

### The record

- Part: 10 bits. Place: three times 10 bits across the part's box in the hull's frame. Way: two bytes (octahedral).
  Strength: a byte, 1 to 255.
- A blow that takes 2 % of a part's hit points dents it (`dentThreshold`); all of them makes the deepest dent
  (`dentFullDamage` 1). A blow that destroys the part leaves no dent.
- The share is of what the part was really dealt: a ram takes at most 60 % of a part, so it dents no deeper than
  that, and a contact after its share is used up dents nothing.
- Depth: up to 0.3 of the part's class width (`dentMaxDepth`). Radius: 0.35 to 0.7 of it (`dentReach` 0.7).
  It reaches half as far again along the blow.
- Figures are `rules/ships.json`: what the server records. How the metal looks is `visuals/ship_parts.json`.

### Bounds

- 16 dents a ship, 4 struck on one part.
- Two dents nearer than half their reach are one, and the deeper stands. A ram that touches on many ticks leaves one.
- Full: a harder blow takes the place of the lightest. A lighter one leaves nothing.
- A set is 128 bytes, sent at most once every 6 ticks a connection (`visualTicks` in `net/blocks.json`), counted from
  the last set the transport took.
- A world saves at most 255 × 128 bytes of dents.
- A hull record shrank from 252 bytes to 250: a spark's contact is a dent now. A snapshot has 514 bytes to spare.

### Drawing

- A frame's dents are records in a storage buffer (set 0, binding 4), one for each part a dent reaches, at most 4,096.
- Only a dented part is drawn by the dented pipeline. Every other part takes the shader it always did, bit for bit.
- Near, a dented part is drawn from a finer copy of its model, built once on a worker (64 kept, 4 built at once).
  Far, its own model is bent. The finer copy is taken when an edge of it is 3 pixels or more on screen (`finePixels`).
- A dent shallower than a pixel on screen is not drawn; it fades in over one doubling of nearness.
- Depends only on the dent and the drawn pose. Never on the time or the camera, but for which model is bent.

### Measured

On this laptop, Release, 15 s at the pilot camera, 100 Skiffs in view (`--escorts 100`):

| | Mean frame | 99th percentile | Memory |
| --- | --- | --- | --- |
| No dents | 4.38 ms | 7.8 ms | none |
| Every part of every ship dented, strength 255 | 4.97 ms | 8.4 ms | none |

- One undamaged ship: 2.70 ms before P12c, 2.50 to 3.11 ms after. The same, within noise.
- The part sheet drawn by both builds differs in 57 pixels, all in a drifting dust cloud: no ship pixel moved.
- `make bench`'s mining-laser run: 4.5 to 4.6 ms, as before P12c. A first try passed how hard a pixel was struck from
  the vertex shader; that one interpolated value cost every mesh about a millisecond there, rocks included.

### Versions

- Protocol 90: the dent record and the shorter hull record.
- Save codec 28: a hull's dents as the eight bytes they are sent in.
- Evaluator 40: unchanged. No figure reads a dent.
- `rules/ships.json` gained `dentReach` and changed `dentMaxDepth`: older worlds and clients are refused.

### Tested

- `VisualDamageTests`: the record, merging, full sets, every bad set refused, collisions bit for bit the same with and
  without dents, and a real session in which a player who joins late gets the set.
- `PartDentDrawTests`: every part in reach gets the same dent in its own frame; the finer model keeps shape, paint and
  every edge it cuts; which model is bent; no memory.
- `PartShipLossTests`: two players see the same dents; the torn branch keeps its own; a repair clears them.
- `PartShipSaveTests`, `SaveLifecycleTests`: dents saved and loaded; a dent that bends no part it has is refused.
- `PartShipTankWireTests`, `ProtocolTests`: 255 hulls and the largest header still fit a snapshot.

### What is not there

1. Plumes, nozzles, racked containers, drone lights and the shield shell are not bent.
2. No sparks, sound or fragments when metal bends.
3. The workshop and the Ship window do not show dents.

A dent weakens no joint: decided (2026-12-22), see "Decided: damage".

## Decided: the gap

- Block ships stay playable beside part ships until cargo, scanners, drone bays and mining exist as parts.
- Then the block ship and the block editor are deleted. Done in P11.

## Design studies

Background, not decisions. Where a study and this page differ, this page wins.

- [Ship parts](studies/ship-parts.md): the part format, tree, rotated boxes, consumers, stages.
- [Physical thrust](studies/physical-thrust.md): thrust allocation, the flight computer, fuel mass, the wire.

## Proposed

Technical recommendations. Each needs a yes before it is built.

- If a crumpled part's unchanged collision shape shows, a part may swap to a "crushed" box set in steps.

## Open

Not decided. Ask; do not guess and build.

1. The scale rule per role when a part steps a class (thrust, mass, power).
2. Settled in part (2026-12-21): a joint is rigid, rated by size class, and crashes and weapon hits break it. Crashes are built: "P12a as built".
   Still open: whether thrust and turning may ever load a joint. Recommended: never, so flying cannot tear a ship.
3. The largest thruster count a ship may have (the study proposes 128).
4. When the computer cannot give both the push and the turn asked: which gives way.
5. Pitch and yaw with the computer off. Today only the held align button fires the turn groups, toward the view.
   Recommended: keys of their own (or the mouse while a key is held), so "rotate" is a key as the decision says.
6. Settled by P10: every server gives the starter, and nothing in a world says so. The flag is gone.
7. The switch's default key. Every letter was bound, so it is the grave accent key, and the HUD names it
   "GRAVEACCENT". Recommended: the owner picks one; it is one line in `bindings.json`.

From P3. Each is built one way so the stage works; none was decided by the owner.

8. Settled in part: the same part is the same path of attachments under the same kinds of part. See "The same
   part across an edit". Still open: a part put in before a chain of its own kind shifts what the chain holds.
   Recommended: keep it. The other choice is a part id kept in the draft and sent, which costs bytes a part.
9. Settled by P4: a damaged part ship is repaired first, as a block ship is. See "P4 as built".
10. May a ship have more than one command part? Built: yes, the part rules allow a cockpit as a child.
    But only the tree's root is "the" command part: losing it ends the ship, and a cockpit lower down is an
    ordinary part. Recommended: keep it; a second seat that keeps a ship alive is a rule of its own, later.
11. A new part ship starts with empty tanks and nothing refuels. Built: a debug Fill tanks button in the workshop,
    local games only, as the block editor has. Recommended: keep it until refuelling exists, then remove both.
12. Should Apply ask twice when it would dump fuel, as the block editor does? Built: no preview, no question.
    Recommended: yes, with the same worker plan (`PartFuel.Plan` is there for it).
13. A new part ship takes the pod's class and colour, and its root is `newPartShipRoot` (`cockpit`, size `S`).
    Recommended: keep it; a choice of cockpit belongs with research.
14. Settled by P10: "Built of parts" is offered on every server, and every server gives the starter.
15. A replaced hull's first tick is flown by the computer with dampeners on, as a block ship's is. A ship edited
    with the computer off is steadied for one tick. Recommended: carry the switch across the edit.

From P4: the tree. Each is built one way so the stage works; none was decided by the owner.

16. A module lost takes only itself; a bay lost takes its modules. Built: a module is a child of its bay in the
    tree, so the one rule gives this. Recommended: keep it.
17. One wreck a branch. A part lost with three live branches below it leaves three wrecks, and a branch with no
    live part leaves none. Recommended: keep it; it is what "the branch leaves as one wreck" says of each branch.
18. A wreck that loses a part splits again and never "ends": it keeps the piece with its lowest part and is gone
    with its last part. Recommended: keep it; any other choice needs a field a wreck does not have.
19. At the 255-hull ceiling a ship that lost its command part makes its wrecks before its own hull is gone. With
    no older wreck to give way, one piece is lost that the freed slot could have held.
    Recommended: keep it; the pilot's drone needs that slot first, and the block rule is the same.
20. Where the drone starts after the command part is lost. Built: at the lost cockpit, clear of the wreck, going
    as that point went; a block ship's drone starts at the pivot at half speed. A pilot who touches nothing
    then brakes on the dampeners while the wreck drifts on, and can still be struck by it.
    Recommended: keep the place; decide whether a drone that leaves a wreck starts with its dampeners off.

From P4: around it.

21. A world saved before P4 that holds a part ship with a part lost above live parts is refused. Built: the load
    rule, no conversion. Recommended: keep it; only test worlds of P2 and P3 can hold one. The other choice is
    to split such a hull on load.
22. Repair rebuilds a part where it was, also when its wreck still drifts there. Built: as for blocks.
    Recommended: keep it until repair costs something; then the wreck is what is spent.
23. A wreck takes the ship's spin as it is; the angular momentum is not shared out again. Built: the block rule.
    Recommended: keep it until damage in full (P12).
24. The workshop shows a damaged ship whole. Recommended: mark the lost parts.
25. A client forgets a hull the moment its server slot is used by a newer one. Built for every hull, of blocks
    too. Recommended: keep it; the 120-tick wait still covers a hull that only went out of sight.
26. A client whose block table is full gives the hull it now flies the entry of the hull it saw least lately.
    That hull's blocks are then fetched again in full, and its pose waits until they are. Built: so a pilot in a
    world of 255 hulls is never left flying a ship that ended. Recommended: keep it; a table of 256 entries is full
    only while entries of hulls gone from view wait to expire (`BlockTransferRules.TransferTicks`).
27. A pilot who gets out of a ship is no longer written to the server's log: the line took memory in the tick.
    Recommended: keep it out until the log has a way to write without taking memory.

From P10.

28. Decided 2026-12-20: the starter carries one S shield emitter in a fifth service bay. Built.
    Recommended: one S shield emitter in a fifth service bay (about 1,500 points), as the Skiff carries.
    That needs no retune: an emitter draws 3 MW while it recharges, and the reactor spares 3.8 MW with every jet firing.
29. Settled by P11: `--fly-blocks`, the Prospector and the block views are deleted.

From P11a.

30. The escape drone turns faster than the block drone did (90 to 155 degrees a second against about 51 to 59):
    its jets add torque. Recommended: keep it; a faster drone is easier to fly away from a wreck.
31. A drone of one part is lost whole when that part is. Since P12b it is cracked first: under half its points it
    pushes, turns and charges at 60 %. Recommended: keep it.
32. Settled by P11: the pod is deleted with the block editor.
33. The drones' ship files are in no identity, as other ship files; `industrial.json` is. Recommended: keep it so.
34. Settled by P11: the workshop's warnings read a craft's own push and generation.

From P12a: joints and ramming. Each is built one way so the stage works; none was decided by the owner.

35. The figures: strengths 150, 3,200, 9,600 and 38,400; caps 3,000 and 6,000; 3 breaks a crash.
    S was raised on 2026-12-22 (Open 53); the rest stands as built. Recommended: keep them until ramming has been
    played, then tune with `RamBalanceTests`.
36. Settled (2026-12-21): the escape drone is enough of a chance to get away. See "Decided: damage".
37. A ram lasts 3.5 seconds from its first contact, and a ship keeps 4 at once; a fifth ship shares one of those. So four
    ships at once can take four budgets off one ship. And the same ship's second hit inside 3.5 seconds costs nothing
    once the first took all. Recommended: keep both; ganging up should work, and a
    shorter time lets one long crash kill.
38. Rocks are outside that limit, so a rock kills where a ship cannot. Recommended: keep it; a rock is nobody's weapon.
39. Joints pressed together count a tenth, so ships hold nose on and snap from the side. Recommended: keep it.
40. A module never breaks out of its bay. Recommended: keep it; cracks hurt modules now.
41. Settled (2026-12-21): the spin one crash gives is limited. Built: "P12b as built".
42. A loose container that strikes a ship loads no joint. Recommended: keep it.
43. A player's ships are each a rammer of their own, 16 at most. Handing control between them gives none a new budget,
    but two that ram together bring two. Recommended: keep it; each risks a ship.
44. A ship shoved into a rock is hurt by the rock without the ram's limits, so a shove can kill where the ram cannot.
    Recommended: keep it with 38, and look at it again when ramming has been played.
45. Settled (2026-12-21): a wait between launches, never after losing a ship. Built: "P12b as built".

From P12b: cracks, the spin limit and the drone's wait. Each is built one way; none was decided by the owner.

46. The crack figures: cracked under 50 % of its hit points, gives 60 %, joints hold 75 %, a full tank empties in 10 minutes.
    Recommended: keep them until played. They are four numbers in `rules/ships.json`.
47. The spin limit: 3 rad/s (about half a turn a second), the same for every ship. Recommended: keep it.
48. The drone's wait: 1.5 seconds. Recommended: keep it.
49. A cracked jet burns full fuel, and draws full power, for 60 % of the push. So damage costs range too.
    Recommended: keep it. The other choice, less burn as well, makes a cracked engine only a smaller one.
50. Sensors, scanners, lasers, tractor beams, racks, hoppers, drone bays and ore bins work as before while cracked.
    Only their joints are weaker. Recommended: keep it for now, then give the laser and the tractor beam the same 60 %
    (cut and pull are one figure each). A rack or bin that spills is a rule of its own.
51. A leak cannot be stopped but by repair, and a parked ship leaks too. Recommended: keep it. If it annoys, let the
    computer pump a cracked tank into whole ones with room.
52. A leak pushes nothing. Recommended: keep it; a push would steer the ship by its damage.
53. Settled (2026-12-22): the owner chose a stronger S joint, 3,200 (was 2,400). A bare Skiff rammed at 50 m/s
    now snaps from 9 of 196 odd directions, not 53, and still snaps in a hard crash. Built: "P12a as built".
54. A cracked module under a closed bay cover shows no fractures; the Ship window lists it. Recommended: keep it.
55. A blind jump that goes wrong hurts all parts alike, so it can crack the whole ship at once.
    Recommended: keep it; it is what the risk now means.
56. Three small hulls in one line can go through each other in one tick at speed. Seen with drones at 100, 0 and
    -300 m/s, 2.5 and 3.75 m apart. Older than P12b: the end places are the same without it. Two hulls never do.
    Recommended: leave it until fights with many small hulls are played. It needs contacts in the order they happen.
57. Several ships that strike one asteroid in the same tick each push it from the velocity it had before, and only the last
    push counts. Older than P12b. Recommended: leave it; a rock that three ships ram at once is rare.
58. A hundred ships dented all over cost about 0.6 ms a frame more on this laptop. Recommended: keep it. If fleets grow,
    raise `pixels` in `visuals/ship_parts.json` so far dents are left out sooner.
59. A light dent on the sleek XS skin is hard to see from the chase camera. Recommended: keep it; a light blow
    should look light. Raise `dentMaxDepth` in `rules/ships.json` if play says otherwise.
60. Plumes, nozzles and racked containers are not bent. Recommended: keep it. A bent plume would say the thrust changed.
61. 64 finer models are kept, and one is built on a worker the first time a dented part is seen close. Recommended:
    keep it; raise the number only if near ships are seen bent on their coarse model.

Working assumptions for stage 3 only

- Allow up to 128 independent nozzles. Reject a larger layout when compiling it for flight.
- Favour turning. Divide torque error by the longest live lever (at least 1 µm), then weight it four times as much as force error before squaring.
  A lone off-axis engine still pushes and turns.
- With the computer off, project the movement keys onto the push direction and the turn keys onto the unit moment about the intact dry centre.
  Add the positive shares, capped at one. Damage never changes these groups.
- A nozzle whose lever about that centre is under 2 % of the longest one answers no turn key, so a centred engine stays out.
  It is `PartDrives.LeastLever`, not content: a new figure in `blocks.json` would refuse every saved world.
- Give each nozzle its part's full thrust (kN), burn (kg/s) and power (MW).
  The sample uses bipropellant. A tank defaults to it. A jet without fuel runs on electricity alone.
- Gyros take idle power and supply their rated torque (kN·m) independently per axis.
  Boost covers every firing jet during a commanded push. Speed and turn ratings use the block rules and live directional limits.

### Open shield choices

Working choices for the owner to confirm

- Reference size. Keep one metre and the block margin, roundness and blend. The Skiff shell follows the hull closely.
- Grid. Keep ⅓, ½ and ⅔ m first, then the coarser levels. The protective offset reaches 0.588 m at ⅔ m.
  At ½ m the 128-part spine showed a narrow continuous rim. Its small side modules blend together at flight distance.
  At 1.25 m the 121-part ship with 95 drives and an emitter kept a continuous outline.
  It rounds over the gaps between drives. Coarser grids remain unverified.
- Work. Keep the steps, 4,096 four-cell tiles and 24,576 box references per attempt in `industrial.json`.
- Admission. Refuse a design whose shell cannot fit at any spacing, even without an emitter, so every design
  has a shell. "Fits" is the builder's own bound over every set of lost parts, not the intact shell's size.
- Damage. Keep the intact step as the finest allowed so losing parts does not change the grid.
- Detail. Keep "the finest spacing that fits", with no rule by size on screen. Recommended: no change.
  The fine shell costs no GPU time and no longer any CPU time a frame (see "Cost in a frame").
  A coarser first step would change how the Skiff's bubble looks and save nothing measured.
- Gas behind a shield. Not built; a proposal. With a primary cloud in the sector, any drawn shield moves the
  cloud's march into tone mapping at full resolution, for block ships too, since before P5.
  Measured: tone mapping 0.24 ms with the Skiff's shield broken, 1.8 ms with it up, in the benchmark's sector;
  4.9 ms for the Prospector at `0,14,0`. The same run read 1.7 and 4.9 ms on this laptop, so compare alternating runs.
  Proposal: march at full resolution only inside the screen rectangle of the shields that the cloud's
  interval reaches, and read the half-resolution target elsewhere. It would show as a seam at that rectangle
  unless the two marches match there, so it needs in-process comparison captures. `docs/gas-clouds.md` records
  gas performance as put off by the owner.

Other P5 choices to confirm

- Ratings. Keep S at 1,500 points, 37.5 points/s and 3 MW, like one block emitter. M gives four times each.
- Loadout. Keep the S emitter in place of the second battery. The Skiff keeps 100 MJ and all 20 part indices.
  Its reactor covers the 13.5 MW restart draw at rest.
- Edits and repairs. Keep the block rule. Charge is capped at the new capacity and a pending restart survives.
  Installing a new shield on a bare hull gives no free charge.

### Open sensing and FTL choices

Working choices of P6 for the owner to confirm. Each is data or one line to change.

- **Where the Skiff's drive sits.** Built: on the cockpit's `top` node, so no part number moved.
  Then losing the cockpit leaves the drive as a wreck of its own. Other way: in the middle bay beside an S gyro.
  Recommended: keep it until bays are reworked. A drive needing a bay in play is the older open question on modules.
- **Who charts.** Built: the cockpit (`"charts": true`). A block ship needs a sector scanner block.
  P9 brought module scanners and the mast, but no sector scanner part. Recommended: decide before P10.
- **Drive figures.** Built: S 8 MW, M 32 MW, both 10 sectors, as the block drives reach. Recommended: keep.
  Should a larger drive reach further, or only charge faster?
- **Jump cost follows mass with fuel.** Built: the block rule. A ship with empty tanks jumps cheaper.
  Recommended: keep.
- **Sensor reach.** Built: 5 km on both cockpits, as decided. Should the M cockpit reach further?
  Recommended: no; a longer reach is the sensor part's job.
- **Wormhole and rift drives as parts.** Not shipped. Recommended: add them with their models, not before.
- **Gas and a long sensor.** Built: a stretch of gas costs a share of the sensor's own reach, so a longer sensor
  pays more metres for the same cloud. Should it? Recommended: keep. It is the block rule, one setting tunes it, and
  a flat cost in metres would blind a short sensor in a cloud a long one crosses.
- **The 100 km sensor cap.** Built: `PartCatalog.MaxSensorKilometres`, a memory cap. At 100 km and 20 km sectors the
  gas cache keeps a shell of six sectors round a sensor (13 a side). It refuses only past eight sectors, 160 km at 20 km.
  Recommended: keep 100 km until a sensor part needs more; raising it is one number and the cube's memory.

### Open editor choices

Workshop defaults to confirm:

- Keep `G` for the joining face and `F` for framing?
- Keep 15° turns, 5° fine turns and 1° with snap off?
- Keep new cockpits under Load and remember the last design only while the client runs?
- Keep Move as the initial tool? (A right click now opens the options panel, which lists the variants too.)

These are working assumptions in the core. Each is a yes or no for the owner.

- Keep branches dropped in space as translucent loose assemblies, excluded from designs?
- Park children that lose their node on a variant swap, and peers that cannot follow a move?
- Keep symmetry links for the session only and paste independent branches?
- Use one mirror plane at a time, X by default, and skip handed models until the catalogue names twins?
- Use the parent's local Z axis for radial copies, rounding their positions to millimetres?

Placement and figures:

- Keep the current node until a rival wins by 15% of the reach, with a small preference for camera-facing nodes?
- Ignore up to 0.1 mm of overlap, allow a seated module inside its bay and a tilted foot with its centre outside its pad?
- Count a reactor as power and a main engine as propulsion until flight supplies capability checks?
- Use a single fuel identifier per engine or tank? Industrial fuel assignments and which modules need bays to run remain open.

### Open cargo choices

- Should larger beams pull harder? Keep Common figures in both sizes until there is a reason to scale them.
- Should the Skiff carry cargo by default? Keep the Freighter separate to preserve the Skiff's mass and handling.
- Should a longer rack gain more room at the ends? Keep the fixed flange clearance so every added metre is usable.
- Should other pilots be sent a part ship's load? Built: no. It would be a section beside the tanks' and a new protocol.
  - Without it a client flies another player's loaded ship too light. When that ship rams yours, your client may break
    other joints than the server for a few snapshots (measured: 7 parts left against 3). Accepted for now.

### Open mining choices

- Should an M laser cut more than an S one? Built: the same figures, as the beams. Recommended: keep until a reason.
- The chase camera of a long ship puts the aim outside forward lasers' gimbal. Built: nothing; the pilot looks lower.
  Recommended: aim from the laser group's middle, or a mining camera, when mining is reworked.
- The collector of the mining rework would replace the hopper and the beam's share in ore. Built: hopper and beam.

### Open drone and scanner choices

- Should an M scanner reach further or scan faster than an S one? Built: the same figures, as beams and lasers.
- The mast's reach, 8 km and 12 km, is a first figure. Recommended: tune it in play, with the map and the fog.
- A bay moved along the tree, or swapped for another kind, is a new bay and starts full: an edit can refill a ship.
  That is the block rule ("a new bay starts full"). Recommended: a new bay on a ship that already flew starts empty.
- Take a bay out and the bay that now sits on its node counts as that bay, if it is the same part.
- `PartFuel.Match` now compares the part's kind too, so the type check in `PartBays.Match` is spare.
  Recommended: make `PartBays.Match` call it.

More, smaller:

- One S bay cannot scan a rock over about 20 m. Should the Surveyor carry an M bay, or two? Built: one S bay.
- A drone arrives within 3 m of its place and holds within 2 m, so one may rest outside its slack. The block rule, unchanged.
- The gas cache is sized for the longest reach in the catalogue, now 12 km, where it was 5 km. That is memory.
- Only the owner is told a ship's bays, as for blocks. Another player sees the drones, not the bay's count.
