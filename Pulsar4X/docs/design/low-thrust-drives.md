# Low-thrust drives

Status: phase 1 (planning estimates) and phase 2 (continuous thrust in the sim) are both built, 2026-11-25. Jon chose two phases (easier to keep each one small). This file is the movement-side brief for Tweaker's ion and plasma/VASIMR components; the phase 2 section below describes what the sim does now.

Phase 1 estimates long spirals in the planner and the transfer-window query. The 1 s Newtonian integrator is left alone. Phase 2 puts continuous thrust into the sim; it is scoped here, not built this week.

## Why two phases

Chemical and nuclear-thermal engines in this tree already produce enough acceleration that a Hohmann or Lambert burn is a short impulse, then a Kepler coast. Ion and plasma drives do the opposite: high exhaust velocity, tiny thrust, burns that last weeks or months. Treating those as impulses understates both the Δv and the time, and the current `NewtonionMovementProcessor` cannot run a months-long burn — it integrates `NewtonMoveDB` in forced 1 s steps (`IntegrateOneStep`), after a variable step was tried and dropped as unstable and energy-losing.

Planning estimates are cheap and isolated (new math next to `HohmannWindow`, then call sites in `MovePlanner` and `TransferWindowQuery`). Continuous thrust in the sim is a different problem: a new propagator, SOI crossings under thrust, and action/order changes. Splitting them keeps each change reviewable.

## Model (Edelbaum)

Phase 1 uses an analytic Edelbaum-style estimate for low-TWR ships. Put the math in `Pulsar4X.OrbitalMath` beside `HohmannWindow` (metres, seconds, m/s, radians). Suggested type: `Edelbaum`.

For a transfer between two circular orbits, the classic formula is

```
Δv = sqrt(v1² + v2² − 2 v1 v2 cos(π/2 · Δi))
```

with `v = sqrt(μ / r)` the circular speed at each radius and `Δi` the inclination change (radians in the code, written in degrees only in UI). Coplanar (`Δi = 0`) reduces to `|v1 − v2|`.

Transfer time under constant thrust and constant mass flow (the existing engine model: `ThrustInNewtons = ExhaustVelocity * FuelBurnRate`) uses the rocket equation, not `m Δv / F`:

```
t = (m0 / ṁ) · (1 − exp(−Δv / ve))
```

If `ṁ` is zero or missing, fall back to `t = m0 · Δv / F`. Mass drop at ion-level `ve` is usually small, so the two are close; the exponential form stays consistent with `OrbitMath.BurnTime`.

Compose a parking-to-parking planet transfer the same way `HohmannWindow.DeltaV` already does, but without the Oberth / hyperbolic-excess shortcut, which low thrust does not get:

1. Spiral around the origin from the parking radius out to the sphere (or to escape): `|v_park − v_soi|` (or `|v_park|` as `r → ∞`).
2. Heliocentric (or common-parent) Edelbaum between the two body SMAs, plus a plane term if the orbits are inclined.
3. Capture spiral at the target, the same as (1) in reverse.

Moon-of-origin / origin's-parent cases stay "any time", with the parking spiral in place of the current Hohmann parking + capture Δv.

### Assumptions and limits

- Circular, coplanar orbits unless `Δi` is passed in. Eccentric or inclined bodies (Mars) get a rough number, as they already do from `HohmannWindow`.
- Continuous, constant thrust and a constant exhaust velocity for the whole transfer. No mid-course coast, no throttle profile, no VASIMR Isp/thrust trade in phase 1.
- No third-body or atmosphere. The SOI split above is a convenience, not a patched-conic trajectory.
- Edelbaum Δv is *higher* than Hohmann for the same circular transfer (Earth–Mars heliocentric is close; escaping a well is much worse, because there is almost no Oberth gain). That is the point of the estimate, not an error.
- Low-thrust "windows" are weak. A long spiral can usually start any day and eat the phase error during the burn. Phase 1 should treat sibling-planet rows as `AnyTime` (wait 0) and report the spiral duration as the coast/transfer time, not a Hohmann phase wait. A tighter low-thrust window can wait for phase 2.

## Drive-stat fields

Movement already reads a live ship from `NewtonThrustAbilityDB` (filled by `NewtonionThrustAtb` on install, and copied into `MoveCostShip` by `MoveCostShip.FromEntity`). Component templates live in `GameData/basemod/TemplateFiles/engines.json`. Keep those names. Do not invent a parallel thrust blob.

| Field | Where | Units | Role |
|---|---|---|---|
| `ExhaustVelocity` | `NewtonionThrustAtb`, `NewtonThrustAbilityDB`, `MoveCostShip` | m/s | Canonical specific-impulse quantity. Template property **"Exhaust Velocity"**. `Isp` in seconds is derived only: `Isp = ExhaustVelocity / g0` with `g0 = 9.80665 m/s²`. Do not store Isp. (The current template description that calls this "Specific Impulse in m/s" is already this quantity, poorly worded.) |
| `FuelBurnRate` | same Atb / ability / `MoveCostShip` | kg/s | Mass flow. Template property **"Fuel Consumption"**. |
| `FuelType` | same | cargo id | Unchanged. One fuel type per ship still applies. |
| `ThrustInNewtons` | ability DB and `MoveCostShip` (not stored on the Atb) | N | Derived on install as `ExhaustVelocity * FuelBurnRate` and summed across engines. Template property **"Thrust"** is display-only; the Atb constructor is still `AtbConstrArgs(Exhaust Velocity, Fuel Type, Fuel Consumption)`. Movement should keep using `ThrustInNewtons`, not re-parse the template. |
| `PowerDraw_kW` | **new**, on `NewtonionThrustAtb` and aggregated on `NewtonThrustAbilityDB` / `MoveCostShip` | kW | Nameplate electrical draw while thrusting. Template property **"Power Draw"**, units **kW**, same spelling as sensors and surveyors. |
| `Efficiency` | **optional**, on the Atb only | 0–1 | Lets Tweaker keep power and thrust consistent: `Power_W = ThrustInNewtons * ExhaustVelocity / (2 * Efficiency)`, then `PowerDraw_kW = Power_W / 1000`. Not read by the planner if `PowerDraw_kW` is set directly. |

Power is in **kW**, not W, because the energy system is already in kW (`PowerConsumerAtb.Draw_kW`, `EnergyGenAbilityDB`, `MoveCostShip.EnergyOutputMax`). Converting to watts here would be the odd unit out.

Do not feed drive power only through `PowerConsumerAtb`. That attribute adds `AuxDemand`, which on a ship "runs on spare output once the batteries are full" and is shed during warp — fine for a sensor, wrong for a primary drive. Phase 1 only *reads* the nameplate and the plant: if `PowerDraw_kW > 0`, derate thrust by `min(1, available_kW / PowerDraw_kW)` where `available_kW` is `EnergyOutputMax` minus life support, the same leftover `MoveCostShip` already computes for warp. If `PowerDraw_kW` is zero (every current chemical and NTR engine), do not derate. Hooking the draw into `EnergyGenProcessor` during a burn is phase 2.

Existing conventional and solid-core NTR templates stay as they are. Tweaker adds ion and plasma/VASIMR templates that fill the same Atb, plus **Power Draw**.

## Low-TWR threshold and who uses which estimate

Compute ship acceleration as `a = ThrustInNewtons / MassTotal_kg` (after any power derate). A ship is low-thrust when

```
a < LowThrustAccelerationThreshold
LowThrustAccelerationThreshold = 0.01 m/s²   // 1 milligee
```

That line sits in a gap that already exists in this tree. A conventional engine at the template defaults is ~260 kN. A 1,000 t ship with one is about 0.26 m/s²; falling under 0.01 m/s² would take an absurdly heavy hull and almost no engine, so every current chemical and NTR design stays impulsive. Ion and plasma drives Tweaker will add sit at roughly 10⁻⁴ to 10⁻³ m/s². At 0.01 m/s², a 3 km/s burn already takes about 3.5 days — long compared with a Luna transfer (~5 d) and a real fraction of a Mars Hohmann coast (~259 d) — so the impulsive approximation has already failed.

Use the threshold in one place (`Edelbaum.IsLowThrust`, or a similarly named helper) and call it from the planner and the query. A possible later refinement is "Hohmann burn time > 5 % of transfer time", for a very heavy chemical ship; phase 1 does not need it.

**MovePlanner** (`EvaluateNewtonian` and the preview / cost path). If the ship is low-thrust, quote Edelbaum Δv and time for `NewtonianTransfer`. Still prefer warp when `EvaluateWarp` is feasible. Do not invent a new `MoveMode` in phase 1. Feasibility against the tank should use the Edelbaum Δv (conservative: the sim, for now, still flies the cheaper impulsive path — see below).

**TransferWindowQuery**. Today's `Get(origin)` is body-only and cached on `(systemId, originId)`. Keep that table as the Hohmann numbers Uxie already shows (no ship, no threshold). Add an overload that takes a ship, a `MoveCostShip`, or a plain acceleration: when `a` is below the threshold, reuse the same origin/target cases but swap in Edelbaum Δv and spiral time, and mark sibling-planet rows `AnyTime`. The cache key must include a quantized acceleration (or an "impulsive / low-thrust" bucket) so two ships do not share a stale time. `Settings.EnforceSingleThread` and the existing snapshot/`Parallel.For` pattern stay as they are.

## Phase 1 in the sim (the mismatch, closed by phase 2)

_Historical: phase 2 replaced the impulsive flight for low-TWR ships. Kept so the reasoning is on record._

Phase 1 does **not** change `NewtonionMovementProcessor`, `NewtonMoveDB`, or `NewtonSimpleMoveDB`. A planned move still emits the current impulsive actions (`NewtonSimpleAction` / short `NewtonThrustAction` burns and a Kepler coast), at the current Hohmann or Lambert epoch.

So a low-TWR ship will be told "414 days and 5.6 km/s" is the wrong story — the preview will say something closer to a continuous spiral (often more Δv, a different duration, no wait for a Hohmann window) — and then the sim will still fire two impulses and coast, arriving on the impulsive timeline and burning the impulsive fuel. That is a real mismatch, not a temporary rounding error. It is acceptable only because the alternative is to pretend a 1 s integrator can run a three-month burn.

Until phase 2 lands, previews and the ship-specific window query should be honest about this (a short "estimate; the ship still flies an impulsive burn" note is enough). Using Edelbaum Δv as a fuel gate is conservative relative to what the sim will actually spend.

## Phase 2 (built): continuous thrust in the sim

A low-TWR ship (same `Edelbaum.IsLowThrust` test as phase 1, on power-derated thrust) now flies the spiral it is quoted. Chemical and NTR ships are unchanged.

### Model

The analytic option from the original scope: tangential thrust on a quasi-circular orbit (`Pulsar4X.OrbitalMath/LowThrustSpiral.cs`). Under low thrust a circular orbit stays circular and its speed changes by exactly the Δv spent (`v = v0 ∓ Δv`, `r = μ / v²`), so a leg's Δv is Edelbaum's coplanar `|v1 − v2|` and its time is the rocket equation — the same numbers `Edelbaum.TransferSeconds` quotes. The angle swept is `∫ v³/μ dt` (Simpson, 64 intervals; the integrand is smooth and monotonic). No adaptive Newtonian integration was needed: nothing in phase 2 thrusts inside a sphere crossing (see hand-overs).

### Legs (`LowThrustPlanner`, `LowThrustTransferAction`)

One order (`LowThrustTransferAction`) asks `LowThrustPlanner.Next` for a leg from the ship's real state, flies it, and repeats:

- target is the ship's parent → **descend** (or climb) to the parent's low orbit;
- target is not under the parent → **climb** to 0.98 of the parent's sphere, then **hand over up**;
- otherwise the parent's child toward the target is **phased**: wait on the parking orbit, then spiral to the child's radius *at arrival*, arriving 1.05 spheres behind it (**approach**, then **hand over down** into it) or alongside it for a ship, station or a moon whose sphere is inside it (**rendezvous**). The wait is the first root of the arrival-phase miss (`LowThrustSpiral.TrySolveWait`), within 1.25 synodic periods.
- No phase solution (already co-orbital, e.g. after a miss) → a **phasing** leg 5% inward (outward if that would hit the parent), then phase again.

`LowThrustPlanner.Quote` dry-runs the same legs on a virtual state, so the planner's Δv, burn time and departure wait are the sim's by construction. The move preview shows one leg row per spiral (`climb`, `approach`, `rendezvous`, `descend`, `phasing`).

### Hand-overs (approximation, on purpose)

Edelbaum spirals to the sphere and treats the ship as circular there in both frames; the sim does the same, so the hand-overs are deliberate position/velocity resets, not physics:

- **Up:** from 0.98 of the sphere, the ship goes to the point 1.05 spheres from the body on the far side for the next leg (outward if it climbs next, inward if it descends), on a circular orbit around the grandparent in the body's sense. The jump is up to about two sphere radii; the leftover circular speed around the body (~0.2 km/s at Earth's sphere) is dropped.
- **Down:** arriving within 2.5 spheres, the ship goes to 0.98 of the sphere along its bearing from the body, on a circular orbit around it. The relative speed (zero for a co-orbital arrival, up to Mars's `e·v` ≈ 2 km/s for an eccentric target) is not paid for.

Both are documented gaps against a real patched-conic capture; the Δv quoted and spent are Edelbaum's.

### Timing (`LowThrustSpiralProcessor`)

- A coarse **hourly hotloop** on `LowThrustSpiralDB`, not the 1 s Newtonian step (a 1 s hotloop pins the whole system's sub-pulse to one second for months). Waiting legs return 0 so a long phase wait does not keep the hourly tick; the start interrupt re-arms it.
- **Start and arrival are entity interrupts** at the exact instant (the `WarpMoveProcessor` pattern). Arrival is pinned when it falls before the next tick, scaled by `ManagerSubPulse.FrequencyMultiplier` for background systems. The arrival interrupt wakes the action queue, so the next leg starts at the same instant.
- Between ticks the ship coasts on the circular `OrbitDB` the last tick set (replaced every tick), so position, the map and SOI scans keep working. Radius drift between ticks is well under a kilometre at ion thrust.

### Propellant and power

- **Propellant:** the rocket equation at constant exhaust velocity; each tick removes `ṁ·t` from the hold (`CargoTransferProcessor.AddRemoveCargoMass`, which also updates mass and tank Δv).
- **Power (registered load, fixed 2026-11-25):** while a leg burns, the drive's load is booked into the plant's must-run demand (`EnergyGenAbilityDB.Demand` via `AddDemand`, the mechanism warp and life support use), held in `LowThrustSpiralDB.DriveDemand_kW`. Each tick re-books it as `min(PowerDraw_kW, TotalOutputMax − other must-run demand)`, and that share of `PowerDraw_kW` is the **throttle** for the next span: thrust and mass flow scale together, so `ve` is unchanged and the burn simply takes longer. Not burning (waiting, arrived, out of propellant, aborted, or the leg removed by any path, including a cancel, through `OnRemovedFromEntity`): 0 kW. The plant integrates the load continuously (output, fuel burn, histogram) and the ship's power tab lists the drive under "Engines and warp". The drive no longer goes through `ShipPower.DrawEnergy`.
- **Batteries do not feed the drive.** The booked load never exceeds what the plant makes beyond life support and warp, so the batteries stay the reserve for life support and the drive never trips "life support failing". Sensors and other `AuxDemand` loads get only what the drive leaves (as during a warp).
- **Power short:** throttled burn, longer spiral; the order shows "thrust N% (power short)". No spare output: the burn **stalls** (no thrust, no propellant) and the order shows "waiting for power"; it resumes at the next tick with spare output. A planned leg longer than 100 years of thrust is refused ("drive is too weak … check the power supply"). The planner's derate (`TotalOutputMax − life support`) and the sim's booking now agree.
- **Propellant short:** the leg burns what is left and stops; the ship is left on a **circular orbit at the radius it reached** and the order **fails** ("out of propellant at … km from …"). The planner still refuses up front when the plan's Δv exceeds the tank.
- **Missed arrival** (the sim ran slower than planned, e.g. plant output fell mid-leg): the order replans from where the ship is, at most three times, then fails.

### Map

A burning leg projects a `NewtonMoveView` (`GameProjector.ToSpiralNewtonMoveView`): the osculating circle as the trajectory, the remaining Δv along the thrust (prograde climbing, retrograde descending) as the manoeuvre, and thrust × throttle. The map draws it with `NewtonMoveIcon`, which classes it as Newtonian thrust, so the ship map settings for that trajectory type apply. Waiting and finished legs are plain orbits. The focused system re-pushes spiraling ships each sub-step, like other thrust movers.

### Saves

`LowThrustSpiralDB` (parent, target radius, sense, start, planned arrival, radius/angle at the last tick, Δv, propellant, energy, throttle, status) and the order's leg bookkeeping are plain `[JsonProperty]` fields with one `[JsonConstructor]` private constructor each, so a save mid-spiral reloads exactly and the order rebinds to the saved leg in `Rehydrate`.

### Limits

Coplanar (the parent's X-Y plane; inclination is flattened), circular-to-circular, constant thrust and `ve` (no VASIMR throttle), no mid-course coast. Orbits are flattened to a circle at the start of each leg (eccentricity above 0.1 is refused). The ship-specific `TransferWindowQuery` rows still report sibling and moon targets as `AnyTime`; the sim (and the planner quote) phase the departure, so the actual wait can be up to about a synodic period. Body-only `TransferWindowQuery` and `PreviewTransferWindows` stay Hohmann.

## Test plan (phase 1, when it is built)

Focused tests only. No full suite, no playthrough.

- New `EdelbaumTests` in `Pulsar4X.Tests`: coplanar Earth–Mars heliocentric Δv is `|v_E − v_M|`; the inclination form matches the formula; parking-to-parking Δv is larger than `HohmannWindow.DeltaV` for the same radii; time matches the rocket-equation expression; bad inputs (`μ`, `r`, thrust) fail closed.
- `TransferWindowQueryTests`: existing body-only Hohmann cases stay as they are. Add a low-`a` overload case (Mars is `AnyTime`, Δv and duration match Edelbaum) and a high-`a` / body-only case that still matches the textbook Hohmann window.
- A small `MovePlanner` / `NewtonianTransferTests` slice: a low-TWR preview reports Edelbaum eta and Δv; a current chemical ship is unchanged; `TryBuildMoveActions` still emits the existing impulsive actions (document the mismatch in the test name or comment).

## Ownership

- **Kepler** owns movement and planning, and defines the fields in this file (`ExhaustVelocity`, `FuelBurnRate`, `ThrustInNewtons`, `PowerDraw_kW`, optional `Efficiency`, and the 0.01 m/s² threshold). Phase 1 and later phase 2 code land on Kepler branches.
- **Tweaker** owns the ion and plasma/VASIMR component templates, tech placement, and balance, on its own branch off this one, after this doc lands. Tweaker does not change `MovePlanner`, `TransferWindowQuery`, or the integrator. If a field name here is awkward for a template formula, change the formula, not the movement-side name, and say so on the Tweaker branch.
