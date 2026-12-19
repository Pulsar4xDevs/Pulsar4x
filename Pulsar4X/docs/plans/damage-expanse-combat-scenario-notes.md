# Sol Flashpoint (Expanse combat test): notes

Status: built on `damage/expanse-combat-scenario`. The focused tests pass. **Not played in the client.**

This is a selectable test scenario. Three mutually hostile navies loosely inspired by The Expanse fight over Ceres from the first tick. It shows off railguns, autocannons, lasers, torpedoes, MIRV and bomb-pumped-laser (BPL) missiles, and PD/CIWS in one place.

## Factions

| Side | Home colony | Home body | Ammo | Task force at Ceres | Reserve at home |
|---|---|---|---|---|---|
| United Nations Navy (UNN) | UN Earth Command | Earth | tungsten | UNN Third Fleet: Truman "UNS Agatha King", Leonidas "UNS Thomas Prince", Xerxes "UNS Xerxes" | UNN Home Fleet: Leonidas "UNS Seung Un", Xerxes "UNS Okimbo" |
| Martian Congressional Republic Navy (MCRN) | MCRN Mars Command | Mars | tungsten | MCRN Jupiter Fleet: Donnager "MCRN Donnager", Tachi "MCRN Tachi", Morrigan "MCRN Morrigan" | MCRN Home Guard: Morrigan "MCRN Hammurabi", Tachi "MCRN Raptor" |
| Outer Planets Alliance (OPA) | Ceres Station | Ceres | stainless steel | OPA Belt Strike Group: Tynan "OPAS Medina", Pella "Pella", Skiffs "Screaming Firehawk" and "Guanshiyin" | OPA Ceres Defence: Skiff "Tsundoku", Pella "Marasmus" |

- **Stances:** every pair of factions is Hostile.
- **Tech:** each home colony sets `UnlockAllTech`, so every faction has every template, armour, cargo type and tech unlocked.
- **Removed from Warp Tech Start:** the colonies and the two NPC factions that this scenario builds on are removed (see `removeWarpTechStart.json`), so Sol holds only these three sides.

## Ship classes and loadouts

All designs live in `GameData/scenarios/expanse-flashpoint/designs/`. Every class carries a bridge, crew quarters, passive sensors, fire controls, a fuel tank, fusion reactors, batteries and raptor drives.

| Class | Side | Armour | Weapons | Mass |
|---|---|---|---|---|
| Truman Dreadnought | UNN | steel 6 | 4× heavy railgun (W 25 mm, 6 km/s), 4× MIRV launcher, 2× PD mount, 4× CIWS, 4× magazine (2 before the ordnance rack normalization) | 257 t |
| Leonidas Cruiser | UNN | steel 4 | 2× IR laser, 2× torpedo tube, 1× PD mount, 2× CIWS | 104 t |
| Xerxes Destroyer | UNN | steel 3 | 2× torpedo tube, 2× light autocannon (W 20 mm), 2× CIWS | 75 t |
| Donnager Battleship | MCRN | aluminium 5 | 4× high-velocity railgun (W 15 mm, 12 km/s), 2× BPL launcher, 2× MIRV launcher, 3× PD mount, 6× CIWS | 239 t |
| Tachi / Rocinante Corvette | MCRN | aluminium 3 | 1× keel railgun (W 20 mm, 9 km/s), 2× light autocannon, 2× torpedo tube, 2× CIWS | 78 t |
| Morrigan Patrol Destroyer | MCRN | aluminium 3 | 1× precision laser, 2× BPL launcher, 2× CIWS | 72 t |
| Tynan / Medina Heavy Gunship | OPA | steel 3 | 6× heavy autocannon (steel 40 mm), 2× MIRV launcher, 2× swarm rack, 2× improvised PD | 166 t |
| Pella Raider | OPA | steel 2 | 1× salvaged railgun (steel 20 mm, 5 km/s), 2× torpedo tube, 1× improvised PD | 70 t |
| Skiff Gunboat | OPA | steel 2 | 2× heavy autocannon, 2× swarm rack, 1× CIWS | 56 t |

Accelerations run from about 1.8 to 4.7 m/s². Every layout solves with 0 errors. The only warnings left are "no mirror twin".

### Ordnance

The ordnance is made at start for each side, with ids like `flashpoint-<side>-<kind>`:

| Missile | Fuel | Warhead | Fired from |
|---|---|---|---|
| Dart | 20 kg | fragmentation, proximity | swarm rack; also the MIRV submunition |
| Torpedo | 60 kg | fragmentation, proximity | torpedo tube |
| Lance BPL | 60 kg | bomb-pumped laser, 8 km standoff | BPL launcher |
| Hydra MIRV | 150 kg | bus of 4 darts, released at 8 km | MIRV launcher |

Each launcher starts with 8 missiles in its magazine.

### Placement

- The task forces sit in a triangle about 10 km per side, 1,500 km from Ceres: UNN at (R, −5 km), MCRN at (R, +5 km), OPA at (R + 8.66 km, 0).
- Within a task force, ships are 300 m apart.
- Every ship starts with fuel (methalox) and gun ammunition.
- Fire controls are linked to their weapons:
  - kinetic weapons, beams and launchers each get their own fire control;
  - if a ship has more weapon groups than fire controls, the extra groups go on the last fire control.
- Every fire control of a task-force ship already targets the nearest enemy ships and is engaging.
- PD mounts are set to Point Defence. On the area-defence classes (Truman, Donnager, Tynan) they are set to Area Defence.

## How to launch

1. Main menu → **New Game**.
2. In **Select Scenario**, pick one of:
   - **Sol Flashpoint (Expanse Combat Test) - UNN** (play the UNN);
   - **... - MCRN** (play the MCRN, starting at Mars);
   - **... - OPA** (play the OPA, starting at Ceres).
3. Click **Create**.
4. Set the time step in the time control (top bar). Set the slider to 1 and the combo box to **Seconds**. Otherwise one step covers the whole fight.
5. Unpause. Combat starts on the first tick; there is nothing else to click.
6. To watch hits, open the **Hit Replay Viewer**: dev tools → **Show Hit Replay Viewer**, or the button in the game log window. Replays are recorded only when the target is a player-faction ship or a ship the player has a sensor contact on.

## As built

- **Scenario data (additive):** `GameData/scenarios/expanse-flashpoint/` holds `scenarioInfo.json`, `removeWarpTechStart.json`, `designs/componentDesigns.json`, `designs/shipDesigns.json` and `colonies.json`. Two folders, `expanse-flashpoint-mcrn/` and `expanse-flashpoint-opa/`, require it and only override `DefaultStart`.
- **`ColonyBlueprint.UnlockAllTech`:** a new flag that `ColonyFactory.CreateFromBlueprint` honours before it builds designs.
- **`Factions/ExpanseFlashpointStart.cs`:** called from `GameSetup.Create` when the colony is a flashpoint colony. In order, it:
  1. creates the two NPC sides;
  2. sets the stances;
  3. builds the ordnance;
  4. spawns the task forces;
  5. arms the ships: magazines, fire controls and PD modes;
  6. opens fire.
- **Engine fixes found while building it** (commit `dc0a454a9`):
  - `GenericFiringWeaponsDB.AddWeapons` copied a byte count as an element count, so adding a second fire control's weapons zeroed the first. That caused a divide by zero in `GenericFiringWeaponsProcessor`.
  - `MissileProcessor.LaunchMissile` threw `KeyNotFound` once a launcher's stock had been emptied (the store entry is removed at 0).
  - `NewtonianMovementProcessor`:
    - A launched missile has no `CargoStorageDB`; it now burns its own fuel.
    - Guided missiles stay Newtonian when their burn ends, instead of being turned into an orbit (which faulted on `OrbitUpdateOftenDB`).
- **Client:** no changes.

## Tests

`Pulsar4X.Tests/ExpanseCombatScenarioTests.cs`, 6 cases:

- **Scenario start (3 cases, UNN / MCRN / OPA):** each start gives three mutually hostile sides with home colonies, has the right player side, and has the new templates unlocked.
- **Designs:** every class for every side has a layout with no errors, plus weapons, a fire control, sensors, thrust, power and PD. The ordnance is valid, with Δv > 1000 m/s, and the MIRV carries darts.
- **Task forces:** they spawn fuelled, armed, within range and with fire controls engaged.
- **A 2-minute fight, stepped in 1 s ticks.** Expectations:
  - no faults;
  - railguns and autocannons fire, and beams fire;
  - all four missile designs launch, and submunitions release;
  - PD engages and kills;
  - Kinetic and Beam hits are recorded.

  In the run the numbers were:
  - **Launches:** every missile type launched, with 1344 submunition samples.
  - **Beams:** 132 beam samples.
  - **PD:** 112 engagements and 112 kills.
  - **Hits:** 313 hit replays.
  - **Ships destroyed:** none in 120 s.

Results:
- Focused tests: 6/6 pass.
- Focused tests plus the related classes: 91/91 pass. The related classes are ScenarioSelection, ApiFireControl, MissileRework, PointDefence, MirvCarrier, BplWarhead, MissileDamageWiring and NewtonSimpleProcessor.
- Solution build: 0 errors.
- The full suite was not run.

## Open questions

1. **Launcher ordnance is shared per design.** `MissileLauncherAtb.AssignedOrdnance` sits on the shared design attribute, so every launcher of one design in a faction fires the same missile. The workaround is one launcher design per missile kind (torpedo tube, MIRV launcher, BPL launcher, swarm rack). Should the assigned ordnance move to the component instance? **Done 15 Dec:** the loaded missile is held per launcher (`WeaponState.AssignedOrdnance`, saved with the game); the per-kind launcher designs remain as the start loadout.
2. **The layout solver struggles with crowded noses.** When the nose runs out of room for fore weapons with clear arcs (lasers need 270°), it falls back to overlapping or arc-blocked spots. The workaround: Leonidas has no railguns, Donnager has no laser, and Morrigan has one laser and no autocannons. The solver was left unchanged.
3. **PD is very lethal.** Every engagement in the test killed its missile, and without the 8 km release and standoff, MIRV buses die before they release. Should PD have a miss chance, or the CIWS less tracking?
4. **No warp or jump drives** (for the Expanse feel). The reserves can only reach Ceres by Newtonian burns, which take a long time. Is that what we want for a test scenario?
5. **Missile mass does not drop as its propellant burns.** `MassTotal` is private, so only the fuel figure goes down.
6. **Fire controls are targeted only at start.** When a target dies, that fire control stops firing until the player retargets it. Do we want auto-retargeting?
7. **Save and load were not tested.** `GenericFiringWeaponsDB.Clone` throws.
8. **Balance is placeholder.** That covers the weapon calibres, armour, missile counts and ranges. No ship was destroyed in 2 minutes.
9. **"No mirror twin" layout warnings remain** on several classes.
10. **The client was not run.** The scenario was checked through tests only.
11. **Start-up targeting skips sensors.** It does not check for a sensor contact; it picks the nearest enemy ships directly.
12. **Warp Tech Start content is removed.** The scenario drops the Warp Tech Start colonies and the Strata Survey and Lode Mining NPC factions so that Sol holds only the three sides. Should any of them stay?
