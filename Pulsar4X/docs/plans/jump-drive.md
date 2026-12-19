# Separate jump drive (backlog item 19)

Status: built 2026-12-07 on `progex/jump-drive-20261207` with placeholder numbers (tests: `JumpDriveTests`). Not played. Waiting on Jon for the defaults and open questions below, and on Tweaker for the numbers.

Client (2026-12-07, `uxie/jump-drive-ui-20261207`): the fleet window's Warp mode reads `WarpAbilityView`; Jump is greyed with "no jump drive" when `CanJump` is false. The ship designer has a Jump section (max hull mass, energy per tonne, energy per jump at the design's dry mass, with too-heavy and store-too-small flags) and the component designer adds the energy of a jump at max hull (`JumpDriveStats`, `JumpDriveUiTests`). Since `uxie/jump-tooltips-20261207` the Jump tooltip gives the server's refusal (no drive, hull too heavy, store too small), charging is a note that leaves Jump enabled, the fleet row follows `AnyShipCanJump`, and the Jump panel shows the ship's `JumpDriveView` (`JumpDriveGate`, `JumpDriveSnapshotStats`).

Jon's decision (5 Dec 2026): the jump drive is its own component and research, alongside warp. A ship needs warp to move and the jump drive to jump. It is energy hungry. Jump gates and jump tenders are out of scope.

## Today

- Nothing but `WarpAbilityDB` stands between a ship and a jump point.
  - `JumpPoints/JumpOrder.cs` `JumpOrder.Execute` (~line 71): a ship not at the gate and with no `WarpAbilityDB` is skipped. Every other ship gets a warp to the gate and a `ShipJumpAction`.
  - `ShipJumpAction.Execute` (same file) transfers whichever ship it is given. It checks no ability and draws no energy.
  - `Api/CommandTranslator.cs` `TranslateJump` (~1552) refuses a fleet or ship with no warp anywhere. `PlotShipJump` (~1928) asks for warp only when the ship is not already at the gate.
  - `Api/GameProjector.cs` `CanJump` (~3249 fleet, ~3358 ship) is `HasOrChildHasAbility<WarpAbilityDB>()`.
  - `Logistics/JumpRoute.cs` `TryConnect` finds a known-jump path for any ship. `TryTravelHours`, `CanReach`, `LegToward` (it queues the `ShipJumpAction`), `FreighterPlan`, `TradePlan`, `MoveGoodsPlan`, `DeliverShipmentPlan`, `FleetBootstrapPlan`, `MarketRun`, and `TravelTime.TryHours` (and through it `MineAsteroidsPlan`) all go through `TryConnect`.
- Movement/ (Kepler's area) has no jump planning. `PathfindingManager` builds the graph and `InterSystemJumpProcessor` is an unused interrupt pair. **No file in Kepler's area needs to change.**
- Warp energy: `WarpDriveAtb` sums `BubbleCreationCost` and the other costs into `WarpAbilityDB`. `WarpMoveAction.Execute` waits (`Status = Queued`) while `EnergyStored[EnergyType]` is short of the creation cost, and fails when the store can never hold it or nothing generates. `ShipPower.DrawEnergy` is the plain draw-from-the-store pattern.
- Warp-tech start ships, measured on this branch: dry mass 48–84 t (Sensor Sat 0.2 t, no warp). Stores 2.0–3.6 GJ. Bubble creation 1.27–1.33 GJ. Plants 33–70 kW.

## Design

### Component attribute and ability (new, `GameEngine/JumpPoints/`)

- `JumpDriveAtb : IComponentDesignAttribute`, built from the template by `AtbConstrArgs(maxJumpMass_kg, energyType, energyPerTonne_kJ)`.
  - On install it adds or updates `JumpDriveAbilityDB`. `MaxJumpMass_kg` is summed over the drives. `EnergyPerTonne_kJ` is the largest of the drives (the hungriest drive sets the draw, as warp's `Coupling` takes the larger number).
  - On uninstall (refit) it subtracts its rated mass and removes the blob when nothing is left. Warp's uninstall is empty today. The jump drive does not copy that, because a refit that removes the drive must remove the ability.
- `JumpDriveAbilityDB : BaseDataBlob, IAbilityDescription` holds `MaxJumpMass_kg`, `EnergyType`, and `EnergyPerTonne_kJ`.
- `JumpDrive` (static rules, used by every gate below):
  - `EnergyNeeded(ship)` = `EnergyPerTonne_kJ × MassDry / 1000`. It uses dry mass, like warp speed, so cargo never changes it.
  - `CanJump(ship, out reason)` is false for: no drive; a hull heavier than `MaxJumpMass_kg`; a jump that needs energy when the ship has no store of that type, or a store too small ever to hold the cost, or nothing generating. A ship with no `MassVolumeDB` counts as mass 0, so bare test fixtures pass. A drive with energy 0 needs no store.
  - `TryPayEnergy(ship, at)` brings the plant up to `at` (`EnergyGenProcessor.EnergyGen`), and when the store holds the cost it takes the cost from `EnergyStored` and books the recharge (as `ShipPower.DrawEnergy` does). Otherwise it returns false and nothing is taken.

### Gates

- `ShipJumpAction.Execute`: it fails with the `CanJump` reason when the drive is missing, the hull is too heavy, or the store can never hold the cost. When the store is only short, it waits ("Charging the jump drive"). The action stays queued, `Execute` runs again on the next pass (the same pattern as the lazy-galaxy stub wait), and the ship jumps once charged. The energy is taken in the same pass as the transfer request, so a cancelled jump that never transfers has already paid. That is accepted: the jump is committed from that instant.
- `JumpOrder.Execute`: a ship with no `JumpDriveAbilityDB` is skipped (no warp to the gate, no `ShipJumpAction`), like the existing no-warp skip. Its `ShipJumpAction` would only fail. If no ship gets a jump queued, the order fails ("No ship in the fleet has a jump drive."). Without that, the fleet entity would jump on its own.
- `CommandTranslator.TranslateJump`: refuses unless the ship, or some ship in the fleet, has a jump drive ("No ship in this fleet has a jump drive, so it cannot jump." / "This ship has no jump drive, so it cannot jump."). `PlotShipJump`: refuses a ship with no jump drive. The warp check for a ship away from the gate stays.
- `GameProjector`: `CanJump = HasOrChildHasAbility<JumpDriveAbilityDB>()` for both the fleet and the ship. The fleet keeps today's "any ship" meaning.
- `JumpRoute.TryConnect`: a path with one or more hops is refused when `JumpDrive.CanJump` is false. Every route planner and `TravelTime` go through it, so a warp-only ship is never planned through a jump point. Same-system paths are unchanged. Energy shortage is not checked at plan time, because it is temporary and `ShipJumpAction` waits it out.
- `AgentProcessor` capability checks are unchanged. A warp-only freighter still trades in its own system.

### Data (basemod)

- New template `jump-drive` ("Jump Drive") in `TemplateFiles/engines.json`, `ComponentType: Engine`:
  - `Mass` (kg), designer slider 100–50,000, default 1,000.
  - `Max Jump Mass` = `[Mass] × 100` kg. A drive is 1 % of the hull it can jump, so its size scales with hull mass.
  - `Jump Energy` = 15,000 kJ per tonne of the ship's dry mass (15 kJ/kg).
  - Volume `Max(1, [Mass] / 2)`, HTK 0.5, CrewReq 0 (so no warp-tech design loses crew balance).
  - Research, credit, and build-point formulas follow the warp drive's shape, scaled at 1,000 kg.
  - Resources per kg: copper 0.3, tungsten 0.2, stainless steel 0.5.
  - Energy type `electricity`, like warp.
- New tech `tech-jump-drive` ("Jump Drive"), category power & propulsion, MaxLevel 1, cost `(1 + [Level]) * 6000`. It unlocks `jump-drive`. It is unlocked by `tech-early-warp-drive` level 1, beside the two Alcubierre lines, so it sits in column 4 of the tree and needs warp first. There is no jump-drive improvement line yet (Open question 4).

### Scenarios

- `warp-tech-start`:
  - New component design `default-design-jump-drive-1k` ("Jump Drive 1k", 1,000 kg, jumps up to 100 t).
  - One is added to every ship design that has an Alcubierre drive: courier, freighter, colony ship, tanker, gunship, dropship, surveyor, crust surveyor, miner, prospector, target drone. The heaviest is the dropship at 84 t + 1 t.
  - The Starship and Sensor Sat have no warp and get none.
  - Every colony entry that starts with `alcubierre-warp-drive` also starts with the `jump-drive` template and the design. `factions.json` NPC factions that list the 500 kg Alcubierre design also get the jump drive design. Ships built at start then carry `JumpDriveAbilityDB` through normal component install.
  - Energy check: the 85 t dropship needs about 1.27 GJ against its 3.0 GJ store. The 81.7 t tanker needs 1.23 GJ against 2.0 GJ. After the bubble to the gate, a ship recharges the shortfall at its plant rate, a few hours. That is the intended "energy hungry" wait.
- `early-tech`: no change. No ship has warp or a jump drive. `tech-jump-drive` is two steps away (Spacetime Metric Theory, then Alcubierre Warp Drive, then Jump Drive).
- `testing`: inherits the warp-tech designs. Its own `shipDesigns.json` is checked during the build, and any warp design there gets the drive.

### Old saves (`JumpDriveMigration.AfterLoad`, called from `Game.Rehydrate` after `TechUnlockRecheck`)

1. Ships: every entity with `WarpAbilityDB` and no `JumpDriveAbilityDB` gets one. It has `MaxJumpMass_kg = double.MaxValue` (no hull limit), energy type `electricity`, and `EnergyPerTonne_kJ` at the template default (15,000). No ship loses the ability to jump. It pays jump energy from then on.
2. Faction tech: a faction whose `ComponentTemplates` (unlocked) holds `alcubierre-warp-drive` gets `jump-drive` unlocked. This uses the faction's locked copy if it has one. Otherwise the template is taken from the save's `StartingGameData` or, failing that, from the current mod data on disk (`TechUnlockRecheck.LoadCurrentTechs`), and added to both the faction and the save's data, as `TechUnlockRecheck` does for new items. `TechUnlockRecheck` already makes `tech-jump-drive` researchable for a faction that researched `tech-early-warp-drive`.
3. Designs are **not** changed in place. Adding a component to a saved design would make the design disagree with the ships already built from it, and would change the mass, cost, and build energy of jobs already queued. A ship built later from an old warp design has no jump drive until the player adds one in the designer (the template is unlocked). See Open question 2.

The migration is idempotent: a second load finds nothing to do.

### API / CommandTranslator

- No new command and no new snapshot field. `CanJump` keeps its name and now means "has a jump drive".
- Rejection texts change as above.
- Later (for the jump-drive UI): `ShipSnapshot.JumpDrive` (`JumpDriveView`: max jump mass, energy per tonne, energy type id, energy for one jump; null without a drive), `ShipSnapshot.JumpRefusal` (`JumpRefusalReason`: None, NoDrive, HullTooHeavy, BatteriesTooSmall, StillCharging) with `JumpRefusalText`, and `FleetSnapshot.AnyShipCanJump`. They come from `JumpDrive.Refusal`, which reads `CanJump` and adds StillCharging (store below one jump's energy now) only where `CanJump` is true. `CanJump` on both snapshots is unchanged; question 5 stays open.
- Client follow-up (not in this branch; Client is off limits here): `FleetWindow.cs` ~3143 uses `CanJump` as "can warp" for the Warp mode button. After this change a warp-only ship would show Warp greyed out. It should read `WarpAbilityView != null` instead. This goes to agent-notes for the UI owner.

## Defaults for Jon

1. `JumpDriveAbilityDB` gates `JumpOrder` (skip), `ShipJumpAction` (fail or wait), the API jump commands, the projector `CanJump`, and the logistics route planners.
2. On load, every ship with warp gets a jump drive ability (no hull limit), and every faction that can build warp drives can build jump drives.
3. The warp-tech start designs that have warp each get one 1 t jump drive. The early-tech start gets none.
4. A tech in the normal tree, `tech-jump-drive`, unlocks it. It comes after `tech-early-warp-drive`.
5. Drive size and jump energy scale with hull dry mass: a drive jumps 100× its own mass, and a jump costs 15 kJ per kg of the ship.

## Open questions

1. Fleet with mixed ships: `JumpOrder` skips a ship with no jump drive, as it already skips one with no warp, and the fleet entity still follows the ships that jumped. Should the order instead refuse the whole fleet, so no ship is left behind in the old system?
2. Old designs: should a load-time migration also add a jump drive to saved warp designs (a new design version, old one obsolete) instead of leaving that to the player?
3. Should jump energy use total mass (cargo included) instead of dry mass?
4. Should there be a jump-drive improvement line (energy per tonne, mass ratio) like the Alcubierre lines?
5. Should the projector `CanJump` also need warp (to reach the gate) or the hull mass limit? Today it is only "has a drive".
6. Is a paid jump that is then cancelled during the same step acceptable, or should the energy be taken only when the transfer applies?

## Tweaker flags (placeholders)

| Number | Where | Value |
|---|---|---|
| Max jump mass per kg of drive | `engines.json` `jump-drive` `Max Jump Mass` | 100 |
| Jump energy per tonne of ship dry mass | `engines.json` `jump-drive` `Jump Energy` | 15,000 kJ/t |
| Drive mass slider | `engines.json` `jump-drive` `Mass` | min 100, max 50,000, default 1,000 kg |
| Volume | `engines.json` `jump-drive` | `Max(1, [Mass] / 2)` |
| Crew | `engines.json` `jump-drive` | 0 |
| Research / credit / build-point costs | `engines.json` `jump-drive` | `[Mass] × Pow(Mass/1000, 0.3 / 0.1 / 0.15)` |
| Resources per kg | `engines.json` `jump-drive` | copper 0.3, tungsten 0.2, stainless steel 0.5 |
| Tech cost | `techs.json` `tech-jump-drive` | `(1 + [Level]) * 6000` |
| Start design | `warp-tech-start` `default-design-jump-drive-1k` | 1,000 kg (jumps 100 t) |
| Migration energy per tonne | `JumpDriveMigration` | 15,000 kJ/t (template default) |

Knock-on, not a new number: the stock miner is 1 t heavier (51,813 kg with armour), so `EnergyPricing.ReferenceHauler.DryMass_kg` follows it, and the Ceres depot delivery price rises from 0.013415 to 0.013665 kWh/kg (`EmbodiedEnergyTests`, `EnergyPriceOracle`). Every warp-tech warp design is about 1 t heavier and warps about 2 % slower.

## Files

New: `GameEngine/JumpPoints/JumpDriveAtb.cs`, `JumpDriveAbilityDB.cs`, `JumpDrive.cs`, `JumpDriveMigration.cs`; `Pulsar4X.Tests/JumpDriveTests.cs`.

Changed: `GameEngine/JumpPoints/JumpOrder.cs`, `GameEngine/Api/CommandTranslator.cs`, `GameEngine/Api/GameProjector.cs`, `GameEngine/Logistics/JumpRoute.cs`, `GameEngine/Engine/Game.cs` (one migration call in `Rehydrate`); `GameData/basemod/TemplateFiles/engines.json`, `techs.json`; `GameData/scenarios/warp-tech-start/` (`designs/componentDesigns.json`, `designs/shipDesigns.json`, `colonies.json`, `factions.json`), and `testing/` if it has warp designs; existing tests whose ships jump get a jump drive; `docs/master-plan.md` (row for this plan); `docs/agent-notes.md` (the FleetWindow follow-up).

Kepler's area (`GameEngine/Movement/`, orbits, SOI, `ManagerSubPulse`, move/warp order code): **none**.
