# Physical thrust and flight computer

**Recommend a bounded, deterministic least-squares allocator in `Prospect.Game`.** One independently controlled thruster per engine or thruster assembly. Gyros supply bounded torque alongside them. Recompute allocation from the live hull every tick. Start with a 128-thruster ceiling and four solver sweeps, subject to benchmarks.

Build the mathematics and tests against today's ships now. Ship the flight change after the part format and rotated collision are ready, following [ships-rework.md](/home/menno/Projects/prospect/docs/roadmap/ships-rework.md).

Two important findings:

- **Fuel currently has no mass.** Cargo, ore and damage move the centre of mass. Burning fuel does not.
- **The snapshot has only 93 bytes spare** at its current maximum population without sparse health. Per-thruster replication needs a separate budget.

Everything below marked **proposed** needs agreement where it changes flight behaviour. No implementation, benchmark or client launch performed.

## 1. Existing simulation

Verified by reading the current checkout.

| Responsibility | Current implementation |
|---|---|
| Flight controls and integration | [Flight.cs](/home/menno/Projects/prospect/src/Prospect.Game/World/Flight.cs) — `FlightInput`, `FlightParams`, `HullState`, `HullRotation`, `FlightModel.Step`, `Autopilot.Steer` |
| Orders, jump and collisions | [GameContent.cs](/home/menno/Projects/prospect/src/Prospect.Game/World/GameContent.cs) — `HullBody`, `HullSim.Step`, `HullSim.Jump` |
| Live hull evaluation | [BoxHullSums.cs](/home/menno/Projects/prospect/src/Prospect.Game/World/BoxHullSums.cs) — `ScaledFigures`, `MountFigures`, `Evaluate` |
| Design and world rules | [Blocks.cs](/home/menno/Projects/prospect/src/Prospect.Game/World/Blocks.cs) — `HullDesign`, `FlightRules.Under` |
| Tick and refit | [HullField.cs](/home/menno/Projects/prospect/src/Prospect.Game/World/HullField.cs) — `Step`, `Body`, `Refit`, `RestoreFigures` |
| Fuel and effects state | [Propulsion.cs](/home/menno/Projects/prospect/src/Prospect.Game/World/Propulsion.cs) — `TankFuel`, `ThrustTable`, `DirectionFigures`, `ThrustState`, `FuelFlow` |
| Prediction and reconciliation | [ClientWorld.cs](/home/menno/Projects/prospect/src/Prospect.Game/Client/ClientWorld.cs) — `Reconcile`, `BuildNear`, `RefitNear`, `StepNear`, `BuildViews` |

### What already works

- `BoxHullSums` uses fixed-order double-precision sums. Losing a block rebuilds its group and ancestors. Loss order cannot accumulate subtraction error.
- `Evaluate` derives live mass, first moments and diagonal inertia about the live COM. Cargo and ore contribute in their racks and bins.
- `HullField.Refit` updates these figures on block, cargo or ore revision changes. It adjusts COM velocity while preserving the design origin.
- `FlightModel.Step` rotates about that COM and integrates a `Double3` position.
- Authority and prediction share `HullField.Step` and `HullSim.Step`.

Keep all five.

### What must change

Today `ThrustTable` contains six push directions times four propulsion kinds. Its values are accelerations, already divided by mass. Engine positions are lost.

`BoxHullSums.Evaluate` derives turning entirely from gyro torque:

```text
turnAcceleration = gyroTorque / inertia
turnRate         = sqrt(turnAcceleration) * turnRatePerRootAcceleration
```

`FlightModel.Step` approaches the requested angular rate directly, before calculating propulsion. It cannot produce angular acceleration from an engine.

Replace that direct angular adjustment and the three independent `Drive` calls with one shared force-and-torque calculation.

## 2. Thruster data

### Proposed design representation

Add `DesignThruster` and `ThrusterLayout` under `Prospect.Game/World`.

Build once with `HullDesign`, beside its existing `Tanks`, `Lasers` and `Tractors` lists.

```csharp
public readonly record struct DesignThruster(
    int Owner,
    Vector3 Position,
    Vector3 PushDirection,
    float MaxForce,
    float PowerMW,
    float BurnKgPerSecond,
    FuelKind Fuel
);
```

- `Owner` identifies the block or future part whose loss disables the thruster.
- `Position` is the force application point in metres relative to the design origin.
- `PushDirection` is a canonical unit vector in hull coordinates, opposite the exhaust.
- `MaxForce` is in kN. With mass in tonnes, division gives m/s².
- `FuelKind.None` identifies an ion thruster, with zero fuel burn.

A cold gas array is one actuator. Every visible cup follows its actuator's throttle. Independently controlled nozzles require independent entries.

For existing ships, use `HullDesign.BlockOffsets`, `MountOffsets`, `DesignBox.Facing`, `DesignMount.Face` and the existing scaling rules. Extract a shared evaluation helper from `BoxHullSums.ScaledFigures` and `MountFigures` to avoid duplicating stat calculations.

For future parts, transform authored application points and exhaust axes through the admitted part tree. Each part contributes its mass and thrust once, regardless of its collision-box count.

### Live geometry

For thruster `i`:

```text
rᵢ = positionᵢ − liveCOM
Fᵢ = pushDirectionᵢ × maxForceᵢ
τᵢ = cross(rᵢ, Fᵢ)
```

Here `×` between a vector and scalar means scaling. `cross` is the three-dimensional cross product.

One throttle `uᵢ` produces both `uᵢ Fᵢ` and `uᵢ τᵢ`. Their relationship must survive every fuel, boost and power adjustment.

Keep the design position immutable. COM-relative lever arms belong to the evaluated hull or solver scratch space.

### Limits and memory

**Proposed initial cap of 128 independently controlled thrusters.**

Counts from the actual shipped JSON:

| Design | Engines and thruster assemblies |
|---|---:|
| Prospector | 73 |
| Escape drone | 25 |
| Work drone | 24 |

The Prospector currently has 64 cold gas arrays, four hot thrusters, two ion thrusters, two engines and one ion drive. Some roadmap figures are older.

Current `maxMounts` is 1,024. A 128-actuator limit therefore changes which custom designs are admitted. Make it an explicit content limit bounded by compiled storage. Reject over-limit designs during admission, including editor checks and network decoding. Never silently discard excess thrusters.

Approximate storage at 128 actuators:

| Storage | Size |
|---|---:|
| Immutable design entries at approximately 44 bytes each | 5.5 KiB/design |
| Six double-precision solver coefficients per actuator | 6 KiB/worker |
| Double throttles and inverse squared norms | 2 KiB/worker |
| Quantized display throttles | 128 B/hull |

Use preallocated scratch owned by the simulation worker or field. Keep output in fixed storage associated with the hull, copied into snapshot-owned memory for rendering.

`HullStore` uses unmanaged arrays of `HullState`, `HullInfo` and `FlightParams`. Do not put managed array references in those structs. Pass layout spans through `HullBody` or a separate stack-only propulsion context.

Avoid storing a full solver matrix per hull initially. At `HullStore.MaxHulls` of 65,536, even 6 KiB each would consume 384 MiB.

### Rotation determinism

Whole-degree input alone does not guarantee identical floating-point transforms.

The part evaluator should provide canonical rotation values from a shared, versioned degree table or equivalent deterministic arithmetic. Compose transforms in canonical tree order. Use the same admitted transform for mass, collision and thrust.

Do not independently evaluate trigonometry in the editor, flight model and renderer.

## 3. Allocation algorithm

### The problem

The pilot requests six quantities in the hull's frame:

```text
b = [Fx, Fy, Fz, Tx, Ty, Tz]
```

Every available thruster supplies one column:

```text
Aᵢ = [Fᵢ.x, Fᵢ.y, Fᵢ.z, τᵢ.x, τᵢ.y, τᵢ.z]
```

Find throttles satisfying:

```text
0 ≤ uᵢ ≤ 1
```

while minimizing the difference between requested and delivered forces and torques.

A ship with missing engines, insufficient propellant or poorly placed thrusters can have no exact solution. The solver must return a useful bounded result in that case.

### Options

| Method | Determinism | Tick cost | Unreachable requests | Damage and moving COM |
|---|---|---|---|---|
| Precomputed pseudo-inverse plus clamping | Possible with custom fixed-order arithmetic. Decomposition is sensitive near singular layouts. | Very low, O(6N) | Clamping breaks the original solution and can leave avoidable torque. | Recompute after losses and geometry changes. |
| Bounded non-negative least squares | Strong with fixed iteration count, order and scalar arithmetic. | O(6NK) | Explicit weighted compromise within throttle limits. | Use current columns directly. |
| Group by direction and lever arm | Deterministic with fixed bin boundaries and ordering. | O(N + 6BK) for B groups. | Loses independent control within each group. | Rebuild affected groups. COM changes alter lever arms. |
| Admission-time lookup | Deterministic with canonical lookup and interpolation. | Low for simple requests. | Blending independent axis solutions can exceed throttle limits or waste opposing thrust. | Tables become stale as availability and geometry change. |

**Recommend bounded least squares.**

The problem has six outputs and many actuators. Maintaining a six-element residual makes each actuator update cheap. No matrix inversion, dynamic active sets or convergence-dependent iteration count needed.

### Proposed solver

Use cyclic coordinate descent with box constraints. Start with four sweeps, alternating forward and reverse design order.

Normalize the force and torque rows before solving. Otherwise changing hull size or measurement units silently changes the allocator's priorities.

```text
minimize
    || W (A u − b) ||² + λ Σ(cᵢ uᵢ²)

subject to
    0 ≤ uᵢ ≤ 1
```

- `W` scales linear and angular errors against reference capabilities.
- `λ` adds a small effort penalty.
- `cᵢ` permits future content-defined preferences between propulsion kinds.
- Unavailable engines have zero throttle.
- Gyros contribute bounded signed torque columns, described below.

Reference force and torque scales should remain positive even for a hull missing an axis. Derive them from the intact design and shared rules. Never divide by a missing live capability.

Suggested implementation, with weighted columns already prepared:

```text
u = deterministic initial allocation
r = requested − A u

repeat K fixed sweeps:
    visit each actuator in canonical or reverse order:
        denominator = dot(aᵢ, aᵢ) + λ cᵢ
        skip unavailable or zero columns

        delta = (dot(aᵢ, r) − λ cᵢ uᵢ) / denominator
        next  = clamp(uᵢ + delta, lowerᵢ, upperᵢ)
        r    -= aᵢ * (next − uᵢ)
        uᵢ    = next

sum physical force and torque in canonical design order
```

Start from a deterministic allocation based on the current request, for example projected translation throttles with a bounded gyro correction. Compare with zero initialization during testing.

**Avoid previous-tick warm starts initially.** They create additional simulation state that reconciliation must restore exactly.

### Determinism requirements

- Fixed actuator ordering and fixed sweep count.
- Scalar double arithmetic in explicit order for column construction, dot products, residuals and final sums.
- No SIMD reductions, parallel reductions, platform-specific linear algebra or fused multiply-add substitutions.
- No random tie-breaking or iteration termination based on wall time.
- Canonical zero handling, finite admission bounds and deterministic treatment of degenerate columns.

Match the arithmetic discipline already used by `HullRotation`, `TankFuel` and `BoxHullSums`.

The existing orientation integrator still uses quaternion normalization and axis-angle creation. A deterministic allocator alone cannot establish last-bit agreement for the whole simulation across architectures. Verify full trajectories separately.

### Cost estimate

Four sweeps, excluding gyros and initial preparation:

| Active hulls | Thrusters each | Coordinate updates/tick | Updates/s at 60 Hz |
|---|---:|---:|---:|
| 100 | 73 | 29,200 | 1.75 million |
| 255 | 73 | 74,460 | 4.47 million |
| 255 | 128 | 130,560 | 7.83 million |
| 500 | 128 | 256,000 | 15.36 million |

These are operation counts, **not measured timings**.

Skip allocation entirely for wrecks, transit and settled zero-demand hulls. Clear their output. Precompute immutable force vectors and origin moments where profiling supports it.

If the worst case is too expensive, first cache live columns on refit and measure two versus four sweeps. Grouping is a later fallback because it reduces steering authority.

### Unreachable requests

The final physical result always comes from actual throttles.

A damaged ship may:

- Accelerate more slowly while maintaining heading.
- Yaw or pitch under full throttle when correction authority runs out.
- Drift while turning because its remaining actuators cannot form a pure torque couple.
- Lose movement or turning along an axis entirely.

Never inject the residual as free corrective acceleration.

The relative penalty for unwanted rotation versus lost acceleration is a flight-feel decision.

## 4. Turning and gyros

### Proposed control model

Keep the current rate-command interpretation with the flight computer enabled.

```text
wantedAngularVelocity = pilotAxes × ratedTurnRate

wantedAngularAcceleration =
    clamp((wantedAngularVelocity − angularVelocity) / dt,
          −availableAngularAcceleration,
          +availableAngularAcceleration)

wantedTorque = inertia × wantedAngularAcceleration
```

Preserve current axis conventions:

- Translation uses strafe, vertical and negative forward.
- Rotation uses pitch, negative yaw and negative roll.

Compute the requested force and torque from the same pre-step orientation. Solve together, apply power limits, then integrate delivered angular acceleration and translation once.

Continue using `HullRotation.Rotate` and `Unrotate` for body/world conversion. Preserve the existing design-origin correction during rotation.

### Gyros alongside thrusters

Retain gyro torque as an explicit live figure in `FlightParams`, derived from `BoxHullSums.Torque`.

Represent gyro control with three signed variables bounded by available torque about each hull axis. Their columns produce torque only.

```text
gyroPitch ∈ [−G, +G]
gyroYaw   ∈ [−G, +G]
gyroRoll  ∈ [−G, +G]
```

This preserves today's independent-axis gyro model.

**Proposed preference:** use gyros for fine stabilization and small corrections. Use differential thrust when gyro authority is insufficient or when thrust already contributes useful torque.

Implement this through deterministic gyro-first initialization and relative effort costs. Re-evaluate the bounded gyro residual during the sweeps.

Consequences:

- A gyro-only hull retains turning authority.
- A ship with no gyros can turn using suitably arranged thrusters.
- Losing a gyro reduces available correction.
- A lone off-centre engine cannot have its unwanted torque removed without an actual counteracting actuator.

Current gyro power is part of `IdlePower`. Preserve that initially. Reaction-wheel momentum saturation, desaturation and variable gyro power are additional mechanics requiring separate approval.

### Rated turning and inertia

Current `TurnRate` depends only on gyros. That would make a thruster-only ship impossible to aim through `ClientWorld`, which guards against zero rate.

Calculate positive and negative torque capabilities from live actuator columns plus gyro authority. Derive a usable bidirectional rate or directional rates using the existing square-root tuning.

Distinguish three figures:

1. Raw maximum torque available.
2. Torque achievable while keeping translation near zero.
3. Torque actually delivered this tick.

Use conservative capability for steering and editor readouts. Never substitute capability for delivered torque.

`BoxHullSums` currently provides diagonal inertia. This supports a first implementation consistent with existing collision behaviour. Arbitrarily rotated, asymmetric parts may eventually need a full symmetric inertia tensor and angular momentum integration. Coordinate that decision with rotated collision work.

## 5. Flight computer on and off

The following is a **proposed control contract**, not an existing product decision.

| Situation | Computer on | Computer off |
|---|---|---|
| Translation | Request body-frame force. Compensate unwanted torque and lateral force. | Fire engines according to positive projection onto the requested direction. No balancing. |
| Pitch, yaw, roll | Request angular rate with automatic braking. | Request direct torque using gyro and positively aligned thruster moments. Release permits continued rotation. |
| Linear dampeners | Existing toggle. Request braking on uncommanded axes. | Inactive. Retain preference for re-enabling the computer. |
| Rated speed | Existing cap. | Same cap. |
| Boost | Existing heat, battery and speed rules. | Same rules applied to manually selected engines. |
| Automatic alignment | Existing thrust alignment, click latch and lock. | Suppressed. Clear active latch. |
| Move and jump orders | Automatic steering. | Temporarily use automatic steering for the order. Restore manual preference afterward. |

### Direct manual mixing

For translation, use the positive projection of the requested hull-local vector onto each engine's push direction.

For rotation, use the positive projection of the requested torque direction onto each thruster's moment, normalized against its available contribution. Combine the channels using a defined saturating rule.

This must allow an asymmetric ship to pull visibly under thrust. No optimizer or hidden stabilization when off.

**Input gap:** today's pilot does not provide independent manual pitch and yaw channels through the ordinary controls. `ClientWorld` derives them from `controls.Align` and `controls.Aim`.

Turning off alignment without adding manual steering would leave the player with roll only. The manual pitch/yaw mapping must be decided and implemented alongside the toggle.

### Existing alignment paths

Relevant files:

- [PilotAlign.cs](/home/menno/Projects/prospect/src/Prospect.Client/World/PilotAlign.cs)
- [WorldView.cs](/home/menno/Projects/prospect/src/Prospect.Client/World/WorldView.cs)
- [PlayerInputBridge.cs](/home/menno/Projects/prospect/src/Prospect.Game/Client/PlayerInputBridge.cs)
- [ClientWorld.cs](/home/menno/Projects/prospect/src/Prospect.Game/Client/ClientWorld.cs)

`PilotAlign` handles held and latched alignment. `WorldView` also aligns automatically while thrusting and implements align lock. All three routes need explicit mode handling.

Clear the click latch on mode changes. Leave laser aiming independent of steering.

### Server-controlled hulls

- `MoveTo` always uses the computer through `Autopilot.Steer`.
- Autonomous drones always use it through `DroneSteering` and their existing orders.
- Jump alignment and charging always use it through `HullSim.Jump`.
- Missing input retains `InputTimeline.Fallback`, with zero axes, boost off and dampeners on.
- Wrecks have no active propulsion or gyro control. Preserve `FlightParams.MakeWreck`.

An inhabited escape drone can follow the pilot's chosen mode if manual control is permitted for it.

Keep jump cancellation rules unchanged. A mode switch cannot discard an active jump or transit destination.

## 6. Autopilot and braking

Current `Autopilot.Steer` estimates stopping speed using the weakest relevant directional acceleration:

```text
desiredSpeed = min(maxSpeed, 0.8 × sqrt(2 × brakingAcceleration × distance))
```

`DroneSteering.Wanted` and `DroneSteering.Target` use the same relationship in opposite directions.

Replacing six directional thrust sums with the sum of positive projections would overestimate what an angled ship can actually deliver. A pair of canted engines can have substantial forward projection while requiring additional steering effort.

### Proposed capability evaluator

Add a shared `ThrusterCapabilities` evaluator that measures six pure translation requests and positive/negative rotation requests through the same allocation rule.

Run it:

- At design evaluation.
- After relevant damage or payload changes.
- On a change in available fuel kinds.
- When future crack stages change engine strength.

Cache results with the evaluated hull. Keep the per-tick requested-force calculation separate from this more expensive evaluation.

Use achieved acceleration, residual lateral acceleration and angular error to determine a conservative braking capability. Compute the weakest figure consistently for `Autopilot`, `DroneSteering` and server drone hauling.

Avoid running twelve full solves per hull per tick. Repeated speculative refits during prediction also need measurement.

### Jump alignment

`HullSim.Jump` currently enters charge when the nose satisfies `FtlAlignCosine`. It commands dampeners and alignment but does not require zero speed before charging.

A damaged ship can lack enough turning authority to reach this threshold. Preserve the existing explicit halt path. Whether an incapable ship should report failure, time out or continue attempting alignment is open.

## 7. Fuel, electricity, boost and heat

Keep `FlightModel.Step` as the single authority for propulsion expenditure.

### Proposed tick sequence

1. Read available tanks with `TankFuel.Sum`. Mask destroyed, disabled and dry actuators.
2. Establish boost eligibility. Build requested forces, torques and the candidate throttle allocation.
3. Calculate gross propulsion power. Apply available-power scaling to actual thruster throttles.
4. Recompute delivered force, torque, burn and display state from those final throttles. Integrate motion.
5. Complete existing shield, tractor, mining-laser and battery accounting in its established priority order.

FTL charging remains before ordinary flight. `LaserHeat.Step` remains in `HullField.Step`.

### Fuel

```text
burn[kind] = Σ(actualThrottleᵢ × burnRateᵢ × fuelMultiplier)
```

Only include engines consuming that fuel. Ion engines consume zero kilograms.

Use `TankFuel.Drain` once per tick, preserving proportional drainage in tank order. Keep today's rule that a fuel available at tick start can supply the entire tick.

`FuelFlow.Burn`, `Amount` and `Capacity` continue feeding `HullBody`, `HullInfo`, `HullView` and `ConsoleFuel`.

### Power

```text
thrustDemandMW = Σ(requestedThrottleᵢ × powerMWᵢ × powerMultiplier)
```

Current fuelled engines charge all available pumps by the largest commanded throttle. Fuelled dampener braking is effectively free electrically. Ion engines already pay by direction, including braking.

Per-actuator billing changes that balance. It should include:

- Main engine thrust.
- Steering and counter-thrust.
- Dampener braking.
- Ion thrust.

Use the same power scale for a thruster's force, torque and burn. When power limits the thruster solution, recompute the bounded gyro contribution against the resulting torque where possible.

Preserve `PowerFlow.Thrust` as actual supplied propulsion power. Keep the UI reading `PowerFlow`, including the existing smoothing and energy tooltip.

`FlightParams.ThrustPower` and `PowerRequired` need redefinition for the editor. Opposing engines can fire simultaneously to turn, so `DirectionFigures.AtOnce` is no longer a sufficient upper bound.

### Boost and heat

Retain the existing content figures, battery floor, hysteresis, cold-cloud rates and cooldown.

Proposed initial rule:

- Boost requires a nonzero pilot translation request with available propulsion.
- Steering or dampeners alone cannot start boost.
- Solve with boosted force and torque columns for eligible engines.
- Determine heat and visual boost from actual supplied boosted thrust.
- Charge boosted fuel and power using the established multipliers.

Mixed translation and steering needs an explicit policy. A thruster used simultaneously for both has one physical throttle. Applying boost to the entire firing set is simple, but changes how assisted braking behaves during boost.

### Rated speed

Preserve `FlightModel.Step`'s current invariants:

```text
speedCap = max(speedBefore, activeRatedSpeed)
```

Thrust may redirect velocity but cannot increase speed beyond that cap. Only enabled dampeners shed existing excess speed.

Continue billing propulsion that the speed cap wastes. Keep torque from those firing engines physical.

Retain the exact-rest behaviour around `FlightModel.RestSpeed`. A settled balanced ship should consume no propulsion fuel or power and show no plumes. Add an equivalent bounded angular settling rule if solver residuals require it.

## 8. Throttle state, plumes and networking

### Local representation

Keep `HullState.Thrust` as a four-byte aggregate summary for compatibility and coarse indicators.

Add a separate per-actuator output buffer, for example `ThrusterOutput`, with one byte per actuator and a design-defined index.

Physics uses the unquantized solution. Only presentation uses quantized throttles.

A zero net force does not mean zero firing. Opposing engines may be turning the ship. `ThrustState.Firing(fuel, facing)` cannot express this.

### Rendering changes

[ThrustEffects.cs](/home/menno/Projects/prospect/src/Prospect.Client/World/ThrustEffects.cs) currently groups ignition and fading by fuel and facing. [PropulsionModels.cs](/home/menno/Projects/prospect/src/Prospect.Client/Render/PropulsionModels.cs) defines `ThrustNozzle` with a block, fuel and facing.

Change these together:

- Give each nozzle an actuator index and actual exhaust orientation.
- Track ignition, stopping and fading by hull identity and actuator index.
- Read `HullView`'s snapshot-owned throttle slice.
- Replace the directional array-glow representation with indexed per-actuator intensity.
- Clear state on hull replacement, lost parts, wreck creation and transit.

Today's `ThrustEffects.Glow` supplies one directional vector through `MeshInstance.RockMarks` to `mesh.vert`. That cannot distinguish two same-facing arrays with different throttles. The mesh/shader path needs corresponding work.

Keep plume coverage and ranking budgets. A three-by-three array still produces nine puffs when its single actuator fires.

### What clients can reproduce

**Own hull:** prediction has the pilot's quantized inputs, design, known damage, tanks and simulation state. It can calculate its own firing state through shared flight code.

**Remote hull:** exact reconstruction is generally impossible. Other players' controls are undisclosed. Their fuel and cargo state may be unavailable. Their order targets are withheld outside transit. The net force and torque do not uniquely identify which engines fired.

Even sending all six delivered force/torque values would fail to reconstruct an underdetermined allocation exactly.

### Verified snapshot budget

From [WorldMessages.cs](/home/menno/Projects/prospect/src/Prospect.Game/Protocol/WorldMessages.cs) and `ServerHost.SendSnapshot`:

| Existing quantity | Bytes |
|---|---:|
| Snapshot send buffer | 65,536 |
| Maximum header | 1,183 |
| Hull record with all loss slots and zero sparse health entries | 252 |
| 255 such records | 64,260 |
| Total | 65,443 |
| Spare | **93** |

A record at maximum sparse health is 5,712 bytes. Eleven fit beside the current maximum header.

One extra byte per hull already breaks the 255-record bound.

### Proposed replication

Keep the existing four-byte `ThrustState` in every hull record.

For detailed throttles, use packed four-bit intensities. Zero means off. Preserve a minimum nonzero code for firing engines.

| Actuators | Packed intensities |
|---|---:|
| 24 | 12 B |
| 73 | 37 B |
| 128 | 64 B |

**Own hull:** preferentially use prediction. If an authoritative display fallback is needed on a snapshot with no replayed intervals, the header can accommodate one count byte and 64 packed bytes.

That would raise the maximum header to 1,248 bytes and the maximum combined snapshot to 65,508 bytes, leaving 28 bytes. It retains the 255-record and eleven-full-health-record guarantees.

**Remote hulls:** send a separate bounded unreliable visual message, only for visible, sufficiently near hulls with admitted designs.

Example payload:

```text
message type     1 B
server tick      8 B
record count     1 B

per hull:
    hull handle  4 B
    design       1 B
    revision     4 B
    count        1 B
    throttles    ceil(count / 2) B
```

A 128-actuator hull costs 74 bytes per update before transport overhead. Thirty-two such hulls at 10 Hz cost approximately 23.7 kB/s per viewer.

That is an illustrative budget, subject to measurement.

Use bounded packet batches, prioritize nearby visible hulls and refresh active effects regularly. Send stop updates and expire stale values. Reject malformed counts, stale handles, wrong designs and incompatible revisions.

Visual messages must never influence prediction, movement, damage or admission.

For distant hulls, use coarse output or omit detailed plumes. Never pretend a direction summary identifies precisely which engine fired.

## 9. Prediction and reconciliation

### Input wire

`FlightInput.WireSize` is seven bytes. The last byte currently uses bits 0 and 1 for boost and dampeners.

Add `ComputerOffBit = 4`.

Using an off flag preserves computer-on behaviour for default-constructed inputs, automated orders and missing-input fallback.

No increase in input record size.

Carry the mode as an absolute state in each `InputRecord`. A toggle event alone would be unsafe under packet loss and replay.

Update `FlightInput.Write`, its reader and `InputMessage.TryRead` validation. Reject unknown flag combinations according to the selected control contract.

Follow the existing `PlayerInputBridge.ToggleDampeners` pattern for accumulating UI toggle events. Store the resulting preference in the client simulation layer.

### Reconciliation

Current sequence:

1. Restore authoritative state after interval T.
2. Apply matching block losses, cargo, ore, health, tank levels and laser state.
3. `BuildNear` creates an isolated predictive copy.
4. `Reconcile` replays T+1 through the prediction horizon.
5. `StepNear` processes hulls in authoritative slot order.

Keep this contract.

Every replayed interval reconstructs its own allocation using that interval's recorded input. No previous solver solution, integrator wind-up or mutable global cache should influence it.

Speculative damage must invalidate live thrust capabilities immediately in the predictive copy. Reconciliation must restore them from the authoritative copy.

### Important existing call sites

`ClientWorld.BuildNear` and `RefitNear` advance stale remote poses through the bodyless `HullSim.Step` overload.

Today a bodyless step has enough information in `FlightParams`. Physical thrust requires engine layout and availability as well.

Update these overloads and callers explicitly. Do not retain the current six-axis model as a fallback simulation. Use the same allocator with the available layout, live ownership and existing aggregate-fuel approximation.

Likewise, an empty tank span does not identify a hull without propulsion. The shipped drones are entirely electric.

### Precision limits

Verified current constraints:

- Own tank values are wire floats restored into double storage.
- Server tank storage uses doubles.
- Other hulls may be extrapolated with full tanks or undisclosed intent.
- Cargo, ore, damage and environmental updates can arrive independently of a particular prediction interval.

These already limit exact agreement under some circumstances.

The allocator can be bit-identical given identical inputs. Full session agreement must distinguish identical-state determinism from corrections caused by incomplete or quantized state.

If fuel later contributes to COM, float tank snapshots become a much larger concern. Either canonicalize the mass calculation to replicated precision or revise tank replication. Do not quietly introduce mass-dependent prediction drift.

### Versioning

Current checkout:

- `ProtocolInfo.Version = 78` in [Messages.cs](/home/menno/Projects/prospect/src/Prospect.Game/Protocol/Messages.cs).
- `ContentIdentity.EvaluatorVersion = 28` in [ContentIdentity.cs](/home/menno/Projects/prospect/src/Prospect.Game/World/ContentIdentity.cs).

For one combined release, advance to protocol 79 and evaluator 29, assuming no intervening bumps.

Protocol changes cover the input flag, visual replication and any header extension. Evaluator changes cover thrust, torque, capability calculation, billing and integration.

Keep tuning in shared content and `FlightRules`. `FlightRules.Under` should continue deriving world-specific settings from the same content. No new world setting is required solely for the pilot toggle.

The saved `HullState` already contains four bytes of `ThrustState`. Preserve that field if retaining the summary. Detailed firing state can be transient. A persistent flight-computer preference or solver history would require extra save decisions.

## 10. Editor aids

Use the checked design's shared figures and physical actuator layout.

Relevant entry points:

- [EditorReadouts.cs](/home/menno/Projects/prospect/src/Prospect.Client/World/EditorReadouts.cs) — `DesignWarnings.Of`
- [Screens.Editor.cs](/home/menno/Projects/prospect/src/Prospect.Client/Screens/Screens.Editor.cs) — `DrawEditorFigures`
- [BuildDraft.cs](/home/menno/Projects/prospect/src/Prospect.Game/World/BuildDraft.cs) — draft admission and export

Compute preview results when the checked draft changes. Draw from cached values. Never run a full allocation study every render frame.

### Centre of mass

Display `FlightParams.CenterOfMass` in design coordinates. Mark it with a crosshair and optional axis guides.

For a loaded ship, distinguish the empty design from the current payload if both are displayed. Use the existing evaluated rack and ore-bin mass distribution.

### Centre of thrust

For parallel engines, a thrust-weighted centroid gives a useful application point:

```text
centre = Σ(positionᵢ × forceMagnitudeᵢ) / Σ(forceMagnitudeᵢ)
```

For angled thrusters, that formula can be misleading. Compute resultant force and torque for the selected direction instead.

```text
F = Σ Fᵢ
T = Σ cross(positionᵢ − COM, Fᵢ)

closestPoint = COM + cross(F, T) / dot(F, F)
```

Draw the resultant line through `closestPoint` along `F`.

The distance between that line and the COM is:

```text
offset = length(cross(F, T)) / dot(F, F)
```

Also calculate the torque parallel to the force:

```text
axialTorque = F × (dot(T, F) / dot(F, F))
```

A resultant force line cannot represent this remaining torque. Display a separate rotation warning.

When net force is negligible, show pure torque or unavailable thrust. Never divide by zero.

### Suggested presentation

Default to forward thrust. Allow selecting reverse, left, right, up or down.

Show:

1. COM marker.
2. Raw full-throttle thrust line.
3. Optional computer-assisted thrust line.
4. Offset in metres and predicted angular acceleration in degrees/s².
5. Remaining acceleration after correction.

Warnings should distinguish:

- Unbalanced thrust that the computer can compensate.
- Unbalanced thrust that exceeds correction authority.
- Missing translation or turning capability.
- A design whose available torque depends on fuel or power it lacks.

Thresholds belong in editor content. Warnings remain advisory. Preserve the existing rule that a player may apply a poor design.

`HullDesign.Parse` currently checks for a positive pitch turn rate and reports that a gyro is required. Revise this shipped-design validation to account for thruster-derived turning.

## 11. Staged implementation

**Each stage must pass `make check` and `make bench`.** Use isolated GUI testing as required by the repository. Add allocation tests through `AllocationProbe`.

### Stage 1 — Shared actuator data and geometry

Worth doing against today's block ships.

- Add `DesignThruster`, canonical layout and admission bounds.
- Extract shared scaling arithmetic.
- Add COM-relative force and torque calculations.
- Verify aggregate force, burn and power against existing figures.
- Leave active flight unchanged.

**Exit:** existing ships fly identically. Tests prove engine positions and mounted-array ownership are correct.

### Stage 2 — Allocator and capability tests

Also worthwhile before parts.

- Implement bounded least squares and gyro columns.
- Test synthetic asymmetric and angled layouts.
- Measure solver residuals against higher-iteration test references.
- Benchmark active, damaged and idle hull populations.
- Establish the acceptable actuator limit and sweep count.

**Exit:** measured cost and determinism support an implementation decision. No second playable simulation.

### Stage 3 — Shared physical flight

Prefer after the part format and rotated collision work.

- Wire the allocator through `FlightModel`, `HullSim` and `HullField`.
- Integrate physical torque and COM-relative translation.
- Update power, fuel, boost, heat and capabilities.
- Update autopilot, drone steering, jump alignment and prediction.
- Advance evaluator identity.

**Exit:** authority, prediction and automated hulls fly with the same physical rule. Existing speed, collision, jump, drone and mining benchmarks remain functional.

### Stage 4 — Pilot modes and effects

- Add manual input mapping and computer toggle.
- Carry mode in input history and wire records.
- Publish per-actuator throttles and update plume/glow rendering.
- Introduce bounded remote visual updates.
- Advance protocol version and verify packet budgets.

**Exit:** computer-on and computer-off behaviour is demonstrable. Same-facing engines can visibly fire at different throttles. Remote visual loss cannot affect simulation.

Stages 3 and 4 should ship together if the intermediate flight change would otherwise expose incorrect firing effects.

### Stage 5 — Editor and balance

- Add COM, resultant thrust lines and imbalance warnings.
- Connect capability figures to editor and flight readouts.
- Evaluate the rebuilt Prospector and drones.
- Test damaged engines and payload shifts.
- Tune shared content after measured flight trials.

**Exit:** the player can identify a bad layout before applying it and observe its predicted behaviour in flight.

Avoid spending time building a complete new overlay for the retiring block editor. The shared preview mathematics and warning model are reusable.

## 12. Test plan

### Geometry and solver

New `ThrusterLayoutTests` and `ThrustAllocationTests`:

- Centred engine produces zero torque. An offset engine produces the expected signed moment. A symmetric pair cancels.
- Opposing thrust forms a pure torque couple. A gyro-only hull turns. A thruster-only hull turns where geometry permits.
- Rotated engines at 1°, 15°, 45°, 90° and arbitrary compound orientations produce canonical columns.
- Missing engines, dry tanks, unavailable power, singular layouts and unreachable commands return finite bounded throttles.
- Different loss histories leading to identical surviving layouts produce identical allocations.

Compare fixed-sweep outputs against a high-iteration reference in tests. Establish tolerances for translation, unwanted torque and wasted opposing thrust.

### Flight and resources

Extend `PropulsionTests`, `PowerFlowTests` and `FlightLimitTests`:

- Exact-rest behaviour and zero idle propulsion expenditure.
- Per-actuator fuel and electrical billing, including manual steering and damping.
- Power starvation scales both force and moment. Dry fuel cannot contribute.
- Boost, hysteresis, heat, cold clouds and repeated speed-cap crossings.
- COM movement under cargo, ore and structural loss. Wrecks and transit remain inactive.

### Orders and drones

Extend `DroneSteeringTests`, `PilotAlignTests` and `JumpTests`:

- Angled ship reaches and holds its `MoveTo` point without a persistent oscillation.
- Work drones launch, hold position, fetch and dock.
- Manual mode has usable pitch, yaw and roll.
- Turning the computer off clears automatic pilot alignment.
- Jump alignment overrides manual preference and preserves its destination through control changes.

### Wire and presentation

Extend `ProtocolTests`, `InputTimelineTests` and `PropulsionVisualTests`:

- Input bit survives redundant commands, packet reordering and replay.
- Maximum header, 255-record snapshot and eleven-sparse-health-record bounds.
- Malformed counts, stale design and handle reuse are refused.
- Two identical same-facing thrusters can display different firing intensities.
- Visual packet loss, stale values and hull replacement cannot leave permanently firing engines.

### Real session agreement

Extend the existing [PredictionCorrectionTests.cs](/home/menno/Projects/prospect/tests/Prospect.Tests/PredictionCorrectionTests.cs) hand-ticked `ServerHost`, `ClientSession`, `LoopbackLink` and manual clock rig.

Use a deliberately asymmetric design. Exercise:

1. Assisted forward acceleration, steering and boost.
2. Computer switching and direct manual rotation.
3. Damage removing an engine during prediction lead.
4. Cargo movement, refit and subsequent acceleration.
5. Reconciliation across missing input, epoch changes and deliberately delayed snapshots.

Compare position, orientation, linear velocity, angular velocity, energy, fuel and throttle output at matching simulation intervals.

For identical restored state, require bit equality of allocation results. For session motion, retain existing correction tolerances and distinguish expected authoritative corrections from persistent divergence.

Run canonical trajectory fixtures on x64 and ARM64 before claiming cross-machine last-bit determinism.

### Performance

The ordinary benchmark does not establish worst-case solver cost.

Add a bounded simulation workload covering 100, 255 and 500 active hulls, with representative and maximum actuator layouts. Include sustained steering, simultaneous engine losses, cargo revisions and prediction replay.

Measure median and high-percentile server tick time, solver time, refit cost, replay time and allocations.

Keep the existing 60 Hz simulation and 144 fps rendering gates. Verify object memory independently from managed allocations.

## 13. Risks and unresolved technical findings

| Risk | Mitigation |
|---|---|
| Four sweeps may leave visible unwanted torque or favour early actuators | Alternate traversal direction. Compare against reference solutions. Test mirrored layouts. |
| Capability calculation during repeated refits may dominate cost | Cache by relevant revisions and fuel availability. Measure replay separately. |
| Existing asymmetric ships may become difficult to fly | Measure actual assisted authority and rebuild layouts before changing tuning. |
| Diagonal inertia may give unrealistic coupled motion on rotated parts | Coordinate full-tensor requirements with collision design. |
| Remote throttle detail may become bandwidth-heavy | Distance limits, bounded batches, quantization and expiry. |

Could not determine through code reading alone:

- Whether four sweeps meet accuracy and tick-time targets.
- Whether the proposed 128-actuator ceiling accommodates intended future capital ships.
- Whether existing orientation integration produces identical results across target architectures.
- How future cracked parts expose reduced thrust and revision changes.
- Whether the eventual part format represents independently controllable nozzles within one part.

## 14. Product decisions needed

### Flight feel

1. **Compensation priority.** Should a damaged ship sacrifice acceleration to hold heading, or visibly pull under full throttle even when stronger compensation is available?
2. **Computer off.** Should it disable linear dampeners, rotational stabilization and alignment together? What controls provide direct pitch and yaw?
3. **Gyro behaviour.** Should gyros remain continuously powered torque sources, or gain active power consumption and reaction-wheel saturation?
4. **Boost.** Should steering and counter-thrust receive boost while the main engines boost?
5. **Incapable orders.** When a ship cannot brake or align, should the order wait, fail immediately or time out?

### Ship construction and simulation scope

1. Is 128 independently controlled thrusters an acceptable initial design ceiling?
2. Should one thruster assembly always share a throttle across all its nozzles?
3. Should fuel gain mass and move COM in this rework?
4. Should arbitrary part rotation require full inertia tensors from the first physical-thrust release?
5. Should the editor preview only empty designs, actual payloads, or both?

**First decision to settle:** compensation priority. It determines the solver weights, acceleration readouts, damaged-ship behaviour and how players judge whether the flight computer works.