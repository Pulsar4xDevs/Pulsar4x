# The Thrumbrood (backlog item 18), engine plan

## Current engine plan (1 Jan 2027, checked against the code at DevBranch 999422899)

This section is the current state. Everything below it is the history of slices 1–3, kept for the reasons it records. Where a later paragraph is out of date it is marked **(stale)**, with a pointer back here.

**What a creature is.** An ordinary ship entity (`ShipFactory.CreateShip`) of the Thrumbrood faction, carrying a `ThrumbroodDB` (stage, growth mass, organs, queen flag and timers, mode and target, carried food, repair pool). Each organ is a real component with its own component design, sized to the organ's mass. Since combat slice B each creature also has its own hidden body design (`ThrumbroodFactionDB.Bodies`), which is on no design list and is laid out again only at growth steps (a trigger, +`RelayoutGrowth_pct` of organ mass, or an organ lost or regrown). Larvae are born from the shared "Thrumbrood Larva" design. Every number is in `ThrumbroodSettings`, saved on the faction. The combat plan lists them all ([Every setting](thrumbrood-combat-plan.md#every-setting-tweaker)), and `ThrumbroodSliceHTests` checks that table against the code.

**Size and organs.** There are 12 stages (`StageThresholds_kg`, cumulative growth) and 12 organs, one per stage (`EvolutionOrgans`). Reaching a stage fires its trigger once, in order (`ThrumbroodGrowth.FireTrigger`, `TriggersFired`). Stage 1 fires at birth. A meal is split into `EnlargeChunk_kg` chunks, and each chunk enlarges one random living organ (system RNG). The organs, and what they do in the code today:

| Stage | Organ | Effect today |
|---|---|---|
| 1 | `solar-skin` | solar panel (area per kg) + a small biomass store |
| 2 | `ion-drive` | newtonian thrust burning biomass (ve 40 km/s). Since this run's slice 2 the thrust follows the organ's mass at each growth step (`ThrumbroodOrgans.RefreshThrust`), and a lost drive takes its thrust with it |
| 3 | `energy-store` | battery |
| 4 | `mandibles` | eats rock and wrecks; the bite (contact hit) |
| 5 | `carapace` | the body's chitin armour, as thick as the carapace's mass makes it |
| 6 | `sensor-pits` | passive sensor + beam fire control with a torch |
| 7 | `gut` | the main biomass store |
| 8 | `spine-launcher` | kinetic gun throwing chitin spines grown from stored biomass |
| 9 | `solar-fins` | a second solar panel |
| 10 | `heat-vents` | point defence |
| 11 | `brood-sac` | a marker part; since this run's stretch slice it holds the queen's spawn reserve (`BroodSacReserve_kgPerKg`) |
| 12 | `resonance-crown` | beam weapon drawing power |
| (any ≥ 6 / ≥ 5) | `jump-organ` / `reactor-organ` | grown at a later trigger once the faction has eaten one (combat slice D) |

**Queen and spawning** (`ThrumbroodProcessor.QueenStep`, `ThrumbroodQueens`, `ThrumbroodFactory`). One queen per faction per system (`TryMakeQueen` refuses a second). A queen is always stage 12 (`SeedQueen` grows her; a candidate is crowned only at stage 12, or by the `NewQueenGrowth_days` fallback). She loses any jump organ and jump ability when crowned and never migrates. Her reserve fills from her solar intake (`ReserveKgPerKWh`) and from whatever she eats. She spawns one stage-1 larva round her body when `SpawnInterval_days` has passed, the reserve holds `SpawnMassCost_kg`, and the system has fewer than `MaxPerSystem` creatures (her included). With no queen in a system (lost, or a newly reached system), the biggest creature becomes the candidate and the others bring her `CandidateShare` of their meals. Two or more top-stage creatures that can fight are rivals and fight first.

**Solar energy.** Solar organs are `EnergySolarGenerationAtb` panels, so the engine's own inverse-square fall-off (`EnergyGenHotloopProcessor.SolarAt`) applies: about a ninth of the power at 3 AU. That is what makes asteroid grazing slow.

**Eating** (`ThrumbroodProcessor.Eat`). One food a day: the nearest wreck within `BiteRange_m` (when no armed enemy is near), else the rock the creature orbits or one within `EatRange_km`. A creature with no living mandibles (a larva below stage 4) grazes rock at `LarvaGraze_kgPerDay` (built in this run's slice 2) and eats no wrecks. Rock goes through `MiningHelper.Deplete` at the `AsteroidGrowthYield` (0.2), a wreck through `Wrecks.Take` at the `WreckGrowthYield` (0.6), and a sibling's wreck at the `SiblingGrowthYield` (0.8). Food fills the biomass stores first, then the repair pool while injured, then growth (or the queen's reserve).

**Movement** (`ThrumbroodAI`). A daily mode for each creature (guard, rival fight, flee, migrate, feed the candidate, eat, hunt, graze). Moves go through the ordinary order handler: `MovePlanner.TryBuildMoveActions` to a body, `ThrustToTargetCmd` to intercept a ship or wreck, and `ShipJumpAction` to migrate. The 5 s combat pass (`ThrumbroodCombatProcessor`) runs only while a creature is in a fight.

### What is missing (found in the code, 1 Jan 2027)

1. **Larvae cannot grow.** Mandibles come at stage 4, and nothing else feeds a creature, so a stage 1–3 larva never eats and never grows in play. Only tests (which call `Grow`) and the queen's candidate feeding move them on.
2. **The ion drive keeps its first thrust.** `NewtonionThrustAtb` sums thrust at install, and its `OnComponentUninstallation` is empty. Resizing the organ therefore changes nothing, and a lost ion-drive organ still leaves its thrust on the ship.
3. **A refused move is never retried.** `ThrumbroodDB.MoveNote` blocks the next move until the target changes. A grazer whose first move failed (for example with no biomass to burn yet) keeps the same best rock and never tries again.
4. **A queen crowned while on the move** spawns wherever her transfer has her parented (the star, mid-transfer), not at the body she was heading for.
5. Not missing, but noted: the 12-trigger rule has tests for order and once-only, but no test that each trigger brings its stage's ability.

Found while building slice 4 (all fixed in that slice):

6. **The stores weighed nothing.** `ThrumbroodGrowth.UpdateMass` set a new `MassVolumeDB` whose total mass was the dry mass alone, and a meal stored as biomass never updated it. The drive's Δv was therefore worked out as if the propellant weighed nothing. Once the stores outweighed the body, it came out NaN and the planner refused every move ("have NaN m/s"). Now the total adds the stores' cargo.
7. **Rivals far apart never met.** The combat pass dropped any target beyond `HuntRange_km`, so two rival candidates further apart than that (round different planets) went back to their daily "hunt" every day and never closed. A rival candidate is now followed across the system.
8. **A refusal for one body blocked moves to another.** A carrier whose grazing move to a rock was refused could not set off for the candidate, because the target id (the candidate) had not changed. A note now holds only for the body it was refused for (`MoveNoteBodyId`).

**Still Kepler's (request 1, not changed here):** the ordinary planner refuses a creature's low-thrust spiral to another body. From Earth orbit it says "the spiral misses" both an asteroid and Mercury (`LowThrustPlanner.TryHandoverDown`). So grazers and carriers ask for the right body, note the refusal and retry, but in today's engine they do not actually fly between bodies. Intercepts of ships, wrecks and rivals (`ThrustToTargetCmd`) are ordered.

### Slices for this run (item 18, 1 Jan 2027)

1. **Queen spawning.** Verify and test: one queen, never jumps, spawns only stage-1 larvae and at most one per pass, the cap, regrowth. Fix: she does not spawn while a move order is still running (gap 4).
2. **Growth.** Larval grazing (gap 1): a creature with no living mandibles grazes the rock it is at with `LarvaGraze_kgPerDay`. The ion drive follows its organ (gap 2): the Thrumbrood code recomputes the creature's thrust ability from its installed drive organs at each growth step, so nothing is counted twice. `NewtonionThrustAtb` itself is not changed, so normal ships behave as before.
3. **The 12 triggers.** A test that walks the stages and checks that each trigger brings its organ's ability and that nothing new appears between triggers.
4. **Movement.** A refused move is retried after `MoveRetry_days` (gap 3), plus gaps 6–8. Tests (`ThrumbroodMovementTests`): a grazer with no food in reach asks the planner for the best rock; a refused move is tried again after the retry time; a full carrier asks for the candidate's body; rival candidates round different planets close on each other with an intercept.
5. **Numbers.** Reviewed; no default number changed. The findings and questions are below ("Questions for Jon, 1 Jan 2027"). The biggest is question 4: the ion drive draws about 30 times what its creature's solar skin makes.

**Not in this run:** jump-drive and reactor harvesting wait on item 19. **Discrepancy:** combat slice D already built harvesting (`ThrumbroodProcessor.Harvest`, `CanGrowJumpDrive`/`CanGrowReactor`, the jump and reactor organs, tests in `ThrumbroodSliceDTests`), although the burn backlog says it waits on item 19. It is left as it is and not extended. Portraits are Bonestell's and are unchanged.

---

Status: plan 2026-12-07. Slice 1 (queen, spawning, growth, the 12 evolution triggers, new-queen growth) built 2026-12-07 (tests: `ThrumbroodTests`). Slice 2 (organs as real components, solar reserve) plus slow asteroid eating (planned as slice 3) built 2026-12-07 on `progex/thrumbrood-2-20261207` (tests: `ThrumbroodSlice2Tests`). The combat slices A–H of [thrumbrood-combat-plan.md](thrumbrood-combat-plan.md) are built (A, B, C, F on 18 Dec 2026; D, E, G, H on 19 Dec 2026, branch `thrumbrood-degh-1219`): they cover slices 4–6 here (wrecks and eating, the AI, rivalry, migration and the start setting). **(stale)** Movement still waits on Kepler requests 1 and 4 (since combat slice E it uses the ordinary move orders; see the current plan). Not played. Warp Tech Start and Early Tech seed one nest 3 jumps from Sol (2026-12-19, "Where they start" below). The defaults below wait on Jon, and the numbers wait on Tweaker.

Jon's design (5 Dec 2026, from the burn backlog): an NPC faction of space creatures that look a bit like cicada larvae. The ships are the creatures. They have 12 size stages: many small ones, fewer big ones. One queen per system, and she never jumps. She spawns the smallest size. Slow growth comes from eating asteroids, faster growth from eating ships and dead siblings. Each stage adds an organ, and between stages growth only enlarges existing organs. Power comes mostly from the star. They gain jump drives and reactors only by eating ships that carry them. They move with efficient ion drives and an energy store.

## 1. Representation: ships, with the creature state in a datablob

Recommendation: **each creature is an ordinary ship entity** (`ShipFactory.CreateShip`), owned by the Thrumbrood faction and carrying a `ThrumbroodDB`. The datablob holds the stage, the growth mass, the organs and their sizes, the queen flag and her timers.

Why not a new entity type:
- A ship already has position, orbit, `ActionQueueDB` (move orders), `EntityDamageProfileDB` (it can be shot and killed), sensors, fleets and save/load. A new type would have to re-create each of these. Movement is Kepler's area and would need changes to know about it.
- Combat, targeting and the projector already list ships, so creatures show up with no new UI code.

Why the stage and organs live in the datablob, not in a new design version for every growth step:
- Growth happens often (every feed). A new `ShipDesign` per step would fill `FactionInfoDB.ShipDesigns` with thousands of one-off designs and make the save grow with every meal.
- The 12 evolution triggers are rare. The plan was a new ship design version at each trigger. **As built in slice 2** (a change from that plan): each organ of each creature gets its own component design when its trigger fires. That design is installed with `Entity.AddComponent(ComponentInstance)`, the same install path a refit uses, so each attribute's install hook runs. The creature keeps the larva ship design. Why:
  - Organ masses differ for every creature, so a ship design per trigger would still be one design per creature per trigger. With 30 creatures that is up to 360 designs in `FactionInfoDB.ShipDesigns`, in the save, and in the obsolete-design and design lists. None of them could ever be built.
  - `ShipInfoDB.SetDesign` changes only the label. The installed components carry the abilities, so a new ship design adds nothing that the components do not already give.
  - The organ component designs are not registered in `FactionInfoDB` either. They live on the component instance, which the save keeps by reference.
- Enlarging between triggers resizes the organ's own design in place (attribute and `MassPerUnit`; see section 2). Growth therefore makes no new design.

Slice 1 built the hull only: every creature is born from one shared birth design, "Thrumbrood Larva", with no components and the faction's armour at thickness 0. The organs are records in `ThrumbroodDB`. Slice 2 gives each record a `ComponentId`, the `ComponentInstance.UniqueID` of its component on the creature. Dry mass is still the larva hull plus the organ masses (`MassVolumeDB.MassDry`), so a creature gets heavier as it grows. The organ components are not counted twice. Volume comes from `Density_kgm3`.

## 2. Size stages and organs

- `ThrumbroodSettings.StageThresholds_kg`: 12 cumulative growth masses. Stage 1 is 0 (birth). A creature is at the highest stage whose threshold its `GrowthMass_kg` has reached.
- `ThrumbroodSettings.EvolutionOrgans`: 12 organ ids, one per stage. **Evolution trigger** = reaching a stage. It fires once per stage, in order, and adds that stage's organ at `NewOrganMass_kg`. Stage 1's trigger fires at birth. A meal that crosses several thresholds fires each trigger in order, and `ThrumbroodDB.TriggersFired` records which ones have fired so that none fires twice.
- Default organs, in stage order: `solar-skin`, `ion-drive`, `energy-store`, `mandibles`, `carapace`, `sensor-pits`, `gut`, `spine-launcher`, `solar-fins`, `heat-vents`, `brood-sac`, `resonance-crown`. These are placeholder names. The organ looks in the portrait art (section 11) will change once the real names are set, and Bonestell's stage-contrast pass waits until all organs are in.
- **Enlarging**: a meal is split into chunks of `EnlargeChunk_kg`. Each chunk is added to the growth mass and to one existing organ, chosen at random from the system's RNG stream. The stage threshold is checked after each chunk. Between triggers the number of organs never changes; organs only get bigger. Since slice 2 an organ's output scales with its mass (table below).

### Organ → component (slice 2, `ThrumbroodOrgans`)

`ThrumbroodSettings.OrganTemplates` maps an organ id to a basemod template id. The template id picks the attribute that the organ's component carries, built from the existing attribute class. The numbers come from settings, not from the template's formulas: the Thrumbrood faction has no research, and the formulas need tech levels. An organ missing from the map gets only the marker `ThrumbroodOrganAtb` (new, in `GameEngine/Thrumbrood/`), which does nothing on install. `Sync` runs after every feed, at birth, and in each daily pass. It installs a component for any organ that has none (a new organ, or a slice-1 save) and resizes every other organ's component to the organ's mass.

| Organ | Template | Attribute (install effect) | Scales with organ mass m |
|---|---|---|---|
| `solar-skin`, `solar-fins` | `solarArray` | `EnergySolarGenerationAtb` (joins `EnergyGenAbilityDB.SolarPanels`) | area = m × `SolarArea_m2PerKg`; output from `SolarAt` |
| `energy-store` | `battery-bank` | `EnergyStoreAtb` (adds to the store and its rates) | capacity = m × `StoreKJPerKg`; charge = discharge = capacity × `StoreCRate` / 3600 |
| `ion-drive` | `ion-engine` | `NewtonionThrustAtb` (sets `NewtonThrustAbilityDB`) | **sized once, when it grows in**: burn = m × `IonFuelBurn_kgPerSPerKg`, thrust = ve × burn, power = thrust × ve / (2 × `IonEfficiency`). Enlarging does not change thrust (see Kepler-area notes). |
| `sensor-pits` | `passive-sensor` | `SensorReceiverAtb` (joins `SensorAbilityDB`) | area = m × `SensorArea_m2PerKg`; best sensitivity = `SensorSensitivity_W` / area, worst = 10 × best |
| `mandibles` | `thrumbrood-mandibles` (no basemod template) | `ThrumbroodMandiblesAtb` (new; read by the daily pass) | bite = `AsteroidBite_kgPerDay` × m / `NewOrganMass_kg` |
| `carapace`, `gut`, `spine-launcher`, `heat-vents`, `brood-sac`, `resonance-crown` | none | `ThrumbroodOrganAtb` marker only | mass only |

**(stale)** Since combat slices B and C only the brood sac is a marker. The carapace is armour, the gut a store, and the spine launcher, heat vents and crown are weapons (see the current plan at the top). The ion-drive row changes in this run's slice 2.

Why the six were marker-only (slice 2; **stale**):
- Armour is a ship-design property (`ShipDesign.Armor`), not a component, so the carapace cannot add armour without a new design.
- A beam weapon needs a fire control and targeting, which belong with slice 5's AI.
- The gut, heat vents, brood sac and resonance crown have no existing attribute that fits.

The resize happens in place on the organ's own design. Solar and the battery first bank the plant's energy so far (`EnergyGenProcessor.CatchUp`). Solar output is then refreshed at once (`RefreshSolar`), and the store max and rates are adjusted by the difference. Stored energy is kept.
- Data format: the settings object (C#, with defaults and JSON-serializable) is saved on the faction (`ThrumbroodFactionDB.Settings`). A test or a scenario can replace it. A later slice can load it from a basemod `thrumbrood.json`, and its id strings point to basemod component templates.

## 3. The queen and spawning

- A queen is a creature with `IsQueen`. **One queen per system**: making a queen is refused while a living queen of the same faction is in that system.
- She never jumps: making a queen removes any `JumpDriveAbilityDB`, and jump harvesting (6) skips queens. With no jump drive, `JumpOrder` skips her and `CommandTranslator` refuses her (item 19 gates).
- Spawning: each queen keeps a `SpawnReserve_kg`. Since slice 2 it fills from her solar organs (section 4); slice 1 used a flat `QueenReservePerDay_kg`. Every meal fed to her goes into the reserve rather than into her own growth. She spawns one stage-1 larva into a circular orbit around the body she is near (`ShipFactory.CreateShip(design, faction, parent)`, which calls no Movement code) when all of these hold:
  - the spawn interval has passed (`SpawnInterval_days`, timed from her last spawn or from her becoming queen),
  - her reserve holds the larva's cost (`SpawnMassCost_kg`),
  - the faction has fewer than `MaxPerSystem` creatures in this system (the queen counts).
  
  She spawns at most one larva per processor pass.
- **Queens are always full size, stage 12** (Jon, 9 Dec 2026; open question 2). Since everything a queen eats goes to her reserve, she does not grow after crowning, so she must be stage 12 when she is crowned. Built 2026-12-19 (combat slice G): `SeedQueen` grows her to stage 12 before crowning her, and a candidate is crowned only at stage 12 (open question 15).
- **New-queen growth** (built 2026-12-19 as combat slice G, `ThrumbroodQueens`; tests: `ThrumbroodSliceGTests`. The others feed her `CandidateShare` of their meals; rival candidates of the top stage fight and the winner eats the dead; the timer is now a fallback that grows her to full size. Movement is the engine's, with the gaps in the combat plan's E status.)
  - **(stale; slice G replaced the crown-at-any-stage rule)** Built in slice 1 (timer only): in a system that has Thrumbrood but no queen, `ThrumbroodProcessor.GrowQueen` picks a candidate (the highest stage, then the most growth mass, then the lowest id) and stamps `QueenGrowthStartedAt`. Once `NewQueenGrowth_days` (365 by default) have passed, it calls `ThrumbroodFactory.TryMakeQueen`, which crowns her at her current stage. Until then she is an ordinary creature and her meals go to her own growth. If the candidate dies first, the next pass picks a new one and the time starts over. A lost queen is regrown this way, and so is the first queen in a newly reached system.
  - Planned (Jon, 9 Dec 2026): in a system with no queen, the other creatures fast-forward the candidate by bringing her the best resources until she reaches full size (stage 12). Then she becomes queen. If two or more similar-sized candidates are in a system, they seek each other out and fight, and the winner eats the dead.
  - Needs: the AI (slice 5) to choose what to fetch and whom to fight, movement to carry food to her and to bring the candidates together (Kepler's area; see Kepler-area notes), and for the fight and the eating of the dead, slice 4's wrecks. Open questions 16–21.

## 4. Solar power and distance from the star

- The engine already has distance fall-off: `EnergyGenHotloopProcessor.SolarAt` attenuates every star's emission by distance (`SensorTools.AttenuatedForDistanceList`, inverse square) and multiplies by the panel's area and efficiency. It runs hourly from the ship's position. It is in `GameEngine/Energy/`, not Movement.
- **Built in slice 2.** The `solar-skin` and `solar-fins` organs are `EnergySolarGenerationAtb` components, and their area grows with organ mass. A creature in the asteroid belt gets about (1 AU / r)² of its power at 1 AU (around 0.1 at 3 AU) with no new formula. That is the "eating asteroids is slow" knob Jon described.
- **Queen's reserve**: each daily pass adds `ThrumbroodProcessor.SolarKW(queen)` × 24 × days × `ReserveKgPerKWh`. `SolarKW` is `EnergyGenHotloopProcessor.SolarAt(system, her position now, her solar organs' attributes)`, taken at the moment of the pass, so a queen far from the star fills her reserve more slowly. The slice-1 setting `QueenReservePerDay_kg` is gone. An old save still names it, and the load ignores unknown members, so the default `ReserveKgPerKWh` applies.
- Measured (EarlyTech Sol, test `SolarIntake_FallsOffWithDistance`): a new 100 kg solar skin takes in 16.2 kW at 1 AU and 1.8 kW at 3 AU. With `ReserveKgPerKWh` = 0.05, a stage-1 queen at Earth gains about 19.4 kg a day, close to slice 1's 20. At 3 AU she gains about 2.2 kg a day.
- The same panels also feed the creature's ordinary energy plant (`EnergyGenAbilityDB`) hourly, which charges the energy-store organ. Nothing uses that store yet.

## 5. Eating

- Slice 1 has only the API: `ThrumbroodGrowth.Feed(creature, kg)`. A queen's meal goes to her reserve. Any other creature grows.
- **Asteroids (built in slice 2; the plan had it as slice 3).** Each daily pass, a creature with installed mandibles eats from its food. Its food is the body it orbits (`PositionDB.Parent`) when that body has a `MineralsDB` and its type is in `EdibleBodyTypes` (asteroid, comet). Failing that, it is the nearest such body within `EatRange_km` of the creature's current position (ties go to the lowest id). The rule reads positions only; nothing moves.
  - Bite = the sum of the installed `ThrumbroodMandiblesAtb.Bite_kgPerDay` × the days since the creature's last pass (`ThrumbroodDB.LastStepAt`, now kept for every creature).
  - The bite is taken from the crust deposits in mineral-id order, in whole units (kg = units × the mineral's `MassPerUnit`; every basemod mineral is 1 kg). Each deposit goes down through `MiningHelper.Deplete`, the same call as colony and asteroid mining, so its accessibility falls the same way.
  - The creature is fed eaten kg × `AsteroidGrowthYield` through `ThrumbroodGrowth.Feed`. A queen's meal goes to her reserve.
  - A bare rock gives nothing. A part of a unit not eaten that day is not carried over to the next.
  - Not built (optional): an energy cost per kg eaten. The store organ charges but nothing draws on it.
- **(stale; built as combat slice D, see the current plan)** Ships and dead siblings (slice 4): today nothing spawns a wreck (the empty `DamageProcessor.SpawnWreck` stub was removed with the legacy damage sim on 2026-12-12), so a destroyed ship leaves nothing. Slice 4 needs a wreck entity: a position, the dead ship's dry mass, and its component designs. A creature that stays on site for `WreckEatTime_hours` per tonne, with no hostile armed ship within `WreckSafeRange_km`, eats it, at `WreckGrowthYield` (more than the asteroid yield). A dead sibling's wreck yields `SiblingGrowthYield`. Winning the fight is implied: the wreck must be there and unguarded.

## 6. Harvesting jump drives and reactors

- When a creature finishes eating a wreck, slice 4 walks the wreck's component designs:
  - A `JumpDriveAtb` gives `HarvestChance_Jump`, rolled on the system RNG, to unlock the faction trait `CanGrowJumpDrive`. A reactor (`EnergyGenerationAtb` with fuel) works the same way and unlocks `CanGrowReactor`.
- With a trait unlocked, a creature's next evolution trigger at or above `JumpOrganMinStage` (or `ReactorOrganMinStage`) adds a `jump-organ` (or `reactor-organ`) as well as the stage's own organ. In slice 2 terms that is a `JumpDriveAtb` sized to the creature: `MaxJumpMass_kg` = organ mass × the template ratio. It then gets `JumpDriveAbilityDB` by the normal install, and every item-19 gate (energy per tonne, hull limit) applies with no special case.
- **Queens never get a jump organ.** A creature that becomes queen loses its `JumpDriveAbilityDB` (built in slice 1).
- The trait is faction-wide. Losing fights to the Thrumbrood is therefore what lets them spread, as Jon wants.

## 7. Ion drives and the energy store

**(stale)** Since combat slice C the drive burns biomass from the stores, and slice E orders moves. This run's slice 2 makes the drive's thrust follow the organ. Slice 2 maps `ion-drive` to the ion-engine values (`NewtonionThrustAtb`, ve 40 km/s, xenon) and `energy-store` to the battery (`EnergyStoreAtb`). The store scales with organ mass. The drive is sized once, when it grows in (see the Kepler-area notes). No creature is ordered to move in this slice; no Movement code changes. Creatures cannot move yet in practice either: they carry no xenon and no fuel store.

## 8. Faction

- `ThrumbroodFactory.CreateFaction(game, settings)` makes an ordinary basic faction (`FactionFactory.CreateBasicFaction`, no player, no funds) plus `ThrumbroodFactionDB` (the settings and the larva design id). It unlocks the armour named in the settings and registers the larva design.
- `ThrumbroodFactory.SeedQueen(faction, parentBody)` puts a queen in a system.
- No diplomacy, no market, no research, no crew. **(stale; the AI is built as combat slice E)** Aggression is a placeholder setting for slice 5 (AI: graze, defend the queen, attack ships that come near, migrate through known jump points once jump-capable).
- Where they start (**built 2026-12-19**, job quickstart-canopus-thrumbrood-1219; tests: `QuickstartCanopusThrumbroodTests`): Warp Tech Start's `DefaultStart` has `"ThrumbroodJumps": 3, "ThrumbroodLarvae": 3`, which Early Tech (the Quickstart) and the Testing scenario inherit; the combat, orbital-strike and doom-asteroid test starts set `"ThrumbroodJumps": 0` (none). `ThrumbroodStart.Apply` (end of `GameSetup.Create`) makes the faction and picks its nest: a procedural star at least 3 jumps from the starting system (exactly 3 when the galaxy has one; slice G searches up to `StartJumpsSearch` further), by `SeedTree.Derive(root, "thrumbrood-nest", 0)` among those stars in id order (`GalaxyGraph.StarsAtExactJumps`). No star that far: no faction. The nest is seeded when that system is first built (`LazyGalaxy.Build` calls `ThrumbroodStart.SeedNestsAt`), so only the pre-made systems are built at the start as before and Sol has no Thrumbrood: a queen (`SeedQueen`, full size, stage 12, since slice G) and 3 stage-1 larvae round the system's first asteroid (else comet, else first body, else the star), and the faction then knows that system. `ThrumbroodFactionDB.NestStar`/`NestLarvae` hold the wait across a save. Larvae are counted per system since slice G (known gap below, closed). This stands in for slice 5's game setting until that is built.

## 9. Save/load and determinism

- `ThrumbroodDB` and `ThrumbroodFactionDB` are plain datablobs (public fields and properties, `Clone`), saved with the entity like any other.
- Every random draw (the organ to enlarge, and in later slices harvest rolls and spawn placement) uses the creature's system stream `entity.Manager.RNG`. That is the saved per-system PCG stream, so the same seed gives the same creatures, and a game that is saved and loaded goes on to the same result.
- The processor is a hotloop on `ThrumbroodDB`. It is found by reflection (`ProcessorManager`), so `ManagerSubPulse` is not edited. It runs daily at a 12 h offset, the same instant as the obsolete-design sweep, so it adds no new step boundary to games with no Thrumbrood. With no creatures it runs once and stops.
- Known gap, **closed 2026-12-19** (combat slice G: `ThrumbroodFactionDB.BornIn`, a count per system, under a lock; names are `Thrumbrood Larva <system>-<n>`). It was, for slice 5 (more than one system with a queen): larva names use the faction-wide counter `ThrumbroodFactionDB.Born`. Two systems that spawn in the same step on separate threads would race on it, and names could then differ between threaded and single-threaded runs. The fix is a counter per system (or per queen).

## 10. Slices

1. **Built 2026-12-07**: settings, `ThrumbroodDB`/`ThrumbroodFactionDB`, faction and queen setup, `Feed`, 12 triggers, enlarge-only growth, one queen per system, queen spawning (interval, reserve cost, cap), new-queen growth, and the queen's loss of jump. Tests.
2. **Built 2026-12-07**: organs are real components, one design per organ resized in place (see section 1 for why that replaced a ship design per trigger). Solar, battery, ion drive, sensor and mandibles have working attributes; armour, weapon and the rest are markers. Output scales with organ mass. The queen's reserve comes from solar. Slice-1 saves get their components on the next pass. Tests: `ThrumbroodSlice2Tests`.
3. **Built with slice 2**: asteroid grazing (mandibles, plus the orbited asteroid or one within `EatRange_km`; minerals really removed). Going *to* an asteroid is not built (Kepler-area notes).
4. **Built 2026-12-19 as combat slice D**: wrecks (an engine wreck entity spawned where a ship is destroyed), eating wrecks and siblings, and jump-drive and reactor harvesting.
5. **Built 2026-12-19 as combat slices E and G**: AI and placement: aggression, defending the queen, migration through jump points, and the game setting that seeds them. The planned new-queen growth (section 3: creatures feed the candidate up to stage 12, rival candidates fight) belongs here.
6. Tech tree (Tweaker) and portraits (Bonestell). Portrait art and the client side done 9 Dec 2026; the engine portrait hook built 9 Dec 2026 (section 11).

## 11. Portraits

Added 9 Dec 2026 (Bonestell). A Thrumbrood ship has no commander: the creature is its own captain, so wherever a captain portrait shows, it shows the creature.

- Art: the pack `Pulsar4X.Client/Resources/Portraits/species/thrumbrood/` has one picture per role: `stage-1` … `stage-12` and `queen`. Its species.json declares those roles, and each stage adds its organ in the section 2 order. A seed varies only the hide, plate and glow colours and the starfield (8 × 6 × 5 × 3 looks per stage). The stage art itself never changes with the seed. The organ looks will change once the real organ names are set (section 2), and the stage-contrast pass waits until all organs are in.
- Queens always being stage 12 (section 3) fits: the queen has her own `queen` picture, separate from `stage-12`, and the engine picks it from `IsQueen` whatever her stage. So the queen portrait is used whether or not her stage is 12. (Since slice G every queen is stage 12.)
- Client (built): `PortraitIdentity.Thrumbrood(shipId, stage, isQueen)` gives `PortraitRef(shipId, "stage-N" | "queen", "thrumbrood")`. Packs may now declare their own `roles`, and for those packs an unknown role falls back to the first one (stage-1). The scenario race-pack list leaves out packs that declare their own roles.
- Engine hook (**built 9 Dec 2026**; tests: `PortraitThrumbroodEngineHookTests`): in `GameProjector.ShipCaptainPortrait(ship, commanderId)`, before the commander lookup, a ship with a `ThrumbroodDB` returns `(ship.Id, db.IsQueen ? "queen" : "stage-" + Math.Clamp(db.Stage, 1, 12), "thrumbrood")`. The stage is clamped to 1..12, as the client's `PortraitIdentity.ThrumbroodRole` does. Every captain view uses that function: `ShipView`, the fleet flagship's `FleetSnapshot` and `ShipSnapshot`. The `FleetWindow` captain card and the other `PortraitIdentity.Commander(...)` callers then draw the creature with no UI change. The stage is re-read on every projection, so a creature's portrait changes when it evolves. The seed is the entity id, so the colours stay the same for life.
- Not covered: the debug Portrait Builder's role list shows the leader roles only, so in that window the thrumbrood pack shows stage 1 unless a body file is pinned.

## Questions for Jon, 1 Jan 2027 (item 18 run; each with the default taken)

Numbers worked out from the defaults in `ThrumbroodSettings`. All of them are settings, so we can tune them in play.

1. **Larval grazing.** A creature with no living mandibles grazes the rock it is at at `LarvaGraze_kgPerDay` = 20 kg a day, at the rock yield (0.2): 4 kg of growth a day. That is about 125 days to stage 2, and about 2.4 years to stage 4 (mandibles), on rock alone. Default: built as stated. Do we want larvae faster (a higher rate), or fed by the queen or the others?
2. **A creature that lost its mandibles** also grazes at the larva rate, rather than eating nothing. Default: yes.
3. **Ion-drive thrust follows the organ.** At each growth step the creature's thrust is the sum of its installed drive organs (16 N per 100 kg of drive), and a lost drive takes its thrust away. The engine's `NewtonionThrustAtb.OnComponentUninstallation` stays empty for every other ship. Default: fixed in Thrumbrood code only. Should a normal ship whose engine is shot off also lose that thrust? That would be a Movement change (Kepler), and it changes how combat plays.
4. **The drive is power-starved.** A 100 kg drive organ draws about 457 kW at full thrust (ve 40 km/s, efficiency 0.7: the ion-engine template), while 100 kg of solar skin makes about 16 kW at 1 AU. The low-thrust spiral throttles to the power the plant gives, so a creature thrusts at a few percent of its nameplate. Default: unchanged. Suggested tune: a lower `IonExhaustVelocity_ms` (for example 15 km/s, about an eighth of the power for the same thrust) or more `SolarArea_m2PerKg`. Do we want "efficient" to mean high exhaust velocity (little biomass, little thrust) or cheap power?
5. **Travel between bodies is Kepler's.** The ordinary planner refuses a creature's spiral from Earth orbit to an asteroid and even to Mercury ("the spiral misses …"). Creatures ask for the right body, note the refusal and retry every `MoveRetry_days` = 5 days, but they do not yet fly between bodies. Intercepts of ships, wrecks and rivals are ordered. Default: left to Kepler request 1; nothing in Movement changed.
6. **Retry time.** `MoveRetry_days` = 5. Default as stated.
7. **Rivals across the system.** A rival candidate is now followed beyond `HuntRange_km`, so rivals round different planets close on each other (with the intercept, which may overshoot, as the combat plan notes). Default: yes.
8. **A queen crowned on the move** waits until the move is over before she spawns. Default: yes. (The alternative is to cancel her move at crowning, which would leave her drifting on a half-flown transfer.)
9. **The queen's reserve was not capped**, so it grew for ever while the system was at `MaxPerSystem`. Since the stretch slice the brood sac holds it: at most `BroodSacReserve_kgPerKg` = 1 kg per kg of living sac (about 5 t on a seeded queen, a dozen larvae). The rest is lost, and a queen whose sac is shot off cannot spawn until it regrows (healing, slice F). Default: built so. This replaces combat Q8's "the brood sac stays a marker".
10. **Spawn rate.** Measured: a seeded, full-size queen at Earth's distance takes in about 5.8 t of reserve a day (her skin and fins share her 160 t of growth). The reserve is therefore never the limit; `SpawnInterval_days` = 30 is. At 2–3 AU (the start nest is round an asteroid) it is a ninth or less, still far above 400 kg a larva. The "solar is weaker out there" knob only bites on small queens. Default: unchanged. Do we want the reserve to matter, for example `ReserveKgPerKWh` lowered about 100-fold?
11. **New-queen fallback.** `NewQueenGrowth_days` = 365 ("about a year or more"). Default: unchanged.
12. **Yields.** Rock 0.2, wreck 0.6, sibling 0.8, and a wreck eats at 1 t a day per 100 kg of mandibles against 50 kg of rock. `TheDefaults_GrowSlowlyOnRock_AndFasterOnShipsAndSiblings` (FastCheck) keeps that order. Default: unchanged.
13. **Harvesting.** Jump and reactor harvesting are already built (combat slice D) although the backlog says they wait on item 19. Default: left as it is, not extended. Do we keep it, or switch it off until item 19 is settled?
14. **Brood sac** (stretch slice): no longer a marker; it holds the queen's reserve (question 9). It still does nothing for a creature that is not a queen. Default: as built. Should it also do something before crowning, for example let a candidate store food brought to her?

## Open questions for Jon

None of these blocks slice 1. Each has the default that was built or planned.

1. Does stage 1's trigger fire at birth, so a larva is born with `solar-skin`? Default: yes. That gives 12 triggers for 12 stages.
2. **ANSWERED (Jon, 9 Dec 2026).** Does a queen grow herself, or does everything she eats go to spawning? Answer: queens are always full size, stage 12. A queen no longer stays at the stage she had when crowned (the old default, still what the code does); in a system with no queen, the other creatures bring the candidate the best resources until she reaches stage 12. Everything a queen eats still goes to her spawn reserve. Jon also answered for rival candidates: two or more similar-sized candidates in a system seek each other out and fight, and the winner eats the dead. See section 3, and questions 15–21.
3. Is the new queen chosen from the biggest creature in the system (default), or does a new larva grow into one?
4. Is the creature cap per system (default `MaxPerSystem` = 30, the queen included), or per faction?
5. Is the jump/reactor trait faction-wide once one creature has eaten a drive (default), or only for that creature's descendants?
6. Where do they start? Default: nowhere until a game setting turns them on, then one queen in a system at least `MinStartJumps` jumps from home.
7. Diplomacy: none (default). Do they ever ignore a faction that leaves them alone?
8. Wrecks: is a wreck the whole dead ship's dry mass (default), or a share of it?

Added with slice 2 (each has the default that was built):

9. Does a creature take a new ship design at each trigger (the original plan), or keep the larva design with organ components installed and resized (default, built)? See section 1.
10. Should the carapace be real armour? Default: a marker. Armour is a ship-design property, so real armour needs a design per creature or a component armour attribute.
11. Which body types are food? Default: asteroids and comets. Dwarf planets and moons are not food.
12. Should eating cost stored energy (kJ per kg)? Default: no cost. The energy-store organ charges, but nothing uses it yet.
13. Does the queen eat? Default: yes, if she has mandibles. What she eats goes to her spawn reserve, like any meal she is fed.
14. **(answered by combat slice C: the drive burns biomass from the skin and gut stores.)** Where does an ion-drive creature get propellant? Default: nowhere yet, so they cannot move. Choices for slice 5: the gut as a xenon store that is filled by eating, or a propellant-free drive (a Kepler request).

Raised by Jon's answers of 9 Dec 2026 (new-queen growth, section 3; none of these is built):

15. Does crowning set a queen's stage to 12, or must she reach 12 by growth first? Suggested default: a regrown queen must reach stage 12 by growth before she is crowned; a queen placed by `SeedQueen` (tests, and slice 5's start setting) is grown to stage 12 at once, firing all 12 triggers.
16. How close in size counts as "similar-sized" candidates? Suggested default: the same stage.
17. How is a fight between candidates resolved: the ordinary combat system, or an abstract roll? Suggested default: ordinary combat once creatures have a working weapon (the `spine-launcher` is a marker today; section 2).
18. Does the winner eat all of the dead rival or a share? Suggested default: the whole wreck, at `SiblingGrowthYield`, like any dead sibling (slice 4; question 8).
19. What are "the best resources", and are they taken from what the bringer eats? Suggested default: the richest food a bringer can reach (wrecks before asteroids); what it brings is fed to the candidate instead of to itself.
20. What happens when the candidate is the only creature in the system, so no one can bring her food? Suggested default: she grows by eating on her own until stage 12. Whether the built 365-day timer stays as a fallback is part of this question.
21. Does a creature that is not the candidate keep growing normally while it feeds her? Suggested default: yes, from whatever it eats and does not bring her.

## Tweaker flags (all placeholders, all in `ThrumbroodSettings`)

**(stale)** This is the slice-2 table (it still shows plastic armour and xenon, for example). The current, test-checked list is [Every setting](thrumbrood-combat-plan.md#every-setting-tweaker) in the combat plan.

| Setting | Default |
|---|---|
| `StageThresholds_kg` | 0, 500, 1 500, 3 500, 7 000, 12 000, 20 000, 32 000, 50 000, 75 000, 110 000, 160 000 |
| `EvolutionOrgans` | the 12 ids in section 2 |
| `NewOrganMass_kg` | 100 |
| `EnlargeChunk_kg` | 100 |
| `SpawnInterval_days` | 30 |
| `SpawnMassCost_kg` | 400 |
| `ReserveKgPerKWh` (replaced `QueenReservePerDay_kg` = 20 in slice 2) | 0.05 (about 19 kg a day for a new queen at 1 AU) |
| `MaxPerSystem` | 30 |
| `NewQueenGrowth_days` (built timer; the planned rule crowns at stage 12 instead, section 3) | 365 |
| `Density_kgm3` (volume from mass) | 1 000 |
| `ArmorId` (larva design armour) | `plastic-armor`, thickness 0 |
| `FactionName` / `Abbreviation` / `LarvaDesignName` | "The Thrumbrood" / "THB" / "Thrumbrood Larva" |
| Processor cadence (`ThrumbroodSettings.ProcessorRunFrequency`, static, because the processor exists before any faction) | 1 day, first run at 12 h |
| `OrganTemplates` (slice 2) | the map in section 2 |
| `SolarArea_m2PerKg` | 1 |
| `SolarPeakWavelength_nm` / `SolarBandwidth_nm` | 550 / 300 |
| `SolarBestEfficiency_pct` / `SolarWorstEfficiency_pct` | 24.4 / 12.2 (makes 12 % of the Sun's light, with a flat top of 0.5) |
| `StoreKJPerKg` / `StoreCRate` / `StoreEfficiency` | 500 / 1 / 0.9 (the battery-bank template) |
| `IonExhaustVelocity_ms` / `IonFuelBurn_kgPerSPerKg` / `IonFuelType` / `IonEfficiency` | 40 000 / 0.000004 / `xenon-propellant` / 0.7 (the ion-engine template) |
| `SensorArea_m2PerKg` / `SensorSensitivity_W` | 0.05 / 8e-12 (0.01 × the 8e-10 sensor scale, [sensor-rework.md](sensor-rework.md)) |
| `SensorPeakWavelength_nm` / `SensorBandwidth_nm` | 600 / 250 |
| `AsteroidBite_kgPerDay` (per `NewOrganMass_kg` of mandibles) | 50 |
| `AsteroidGrowthYield` | 0.2 |
| `EatRange_km` | 100 |
| `EdibleBodyTypes` | Asteroid, Comet |
| Later slices (named, not built) | `WreckEatTime_hours`, `WreckSafeRange_km`, `WreckGrowthYield`, `SiblingGrowthYield`, `HarvestChance_Jump`, `HarvestChance_Reactor`, `JumpOrganMinStage`, `ReactorOrganMinStage`, `MinStartJumps`, aggression, an energy cost per kg eaten |

## Kepler-area notes

- No file in Kepler's area changes in slice 1. Spawning uses `ShipFactory.CreateShip(design, faction, parent)`, which builds the orbit with `OrbitDB.FromPosition` (called, not changed). The processor is registered by `ProcessorManager`'s reflection scan, so `ManagerSubPulse` is not touched.
- Slice 2's ion drive uses the existing newtonian/low-thrust components and orders. Should creatures later need AI-driven moves (slice 5), they will issue the ordinary move orders through the order handler. If a "follow and orbit a target asteroid" behaviour turns out to need a new move action, that is a request to Kepler, not a Thrumbrood edit.
- No file in Kepler's area changes in slice 2 either. The ion-drive organ installs a `NewtonionThrustAtb` (a Movement class, used as is), and eating reads `PositionDB` (parent and absolute position) only.
- **Needs Kepler (not built; partly stale):** 1 and 4 are worked round with the ordinary move orders (combat slice E). 3 is answered (biomass). For 2, this run fixes the creature's thrust in Thrumbrood code, with no Movement edit.
  1. **Travelling to an asteroid.** Today a creature eats only the body it was born orbiting, or one that happens to be within `EatRange_km`. A larva that a queen spawns around a planet starves unless a rock passes by. Slice 5 needs creatures to pick a rock and go to it (a move order to orbit a small body). Placing the queen around an asteroid works with no movement.
  2. **Resizing the ion drive.** `NewtonionThrustAtb.OnComponentUninstallation` is empty, and `NewtonThrustAbilityDB` sums thrust at install. Removing and re-installing a bigger drive therefore adds thrust twice, and changing the attribute in place changes nothing. A symmetric uninstall (subtracting burn, thrust and power), or a recompute of the ability from the installed parts, would let the drive grow with its organ. Until then it keeps the thrust it grew in with.
  3. **Propellant.** Creatures carry no xenon (open question 14).
  4. **New-queen growth (Jon, 9 Dec 2026; section 3).** In a system with no queen, creatures must carry food to the candidate, and rival candidates of similar size must seek each other out to fight. Both need slice 5's AI to issue move orders to reach a moving target (another creature) and stay with it. If that needs a new move action, it is a request to Kepler, not a Thrumbrood edit.

## Files

Slice 1. New: `GameEngine/Thrumbrood/ThrumbroodSettings.cs`, `ThrumbroodDB.cs` (with `ThrumbroodOrgan` and `ThrumbroodFactionDB`), `ThrumbroodFactory.cs`, `ThrumbroodGrowth.cs`, `ThrumbroodProcessor.cs`; `Pulsar4X.Tests/ThrumbroodTests.cs`. Changed: `docs/master-plan.md` (a row for this plan).

Slice 2. New: `GameEngine/Thrumbrood/ThrumbroodOrgans.cs` (install, resize, the organ map), `ThrumbroodOrganAtb.cs` (`ThrumbroodOrganAtb` marker, `ThrumbroodMandiblesAtb`); `Pulsar4X.Tests/ThrumbroodSlice2Tests.cs`. Changed: `ThrumbroodSettings.cs` (organ map and scaling, solar reserve, eating; `QueenReservePerDay_kg` removed), `ThrumbroodDB.cs` (`ThrumbroodOrgan.ComponentId`), `ThrumbroodGrowth.cs` and `ThrumbroodFactory.cs` (call `ThrumbroodOrgans.Sync`), `ThrumbroodProcessor.cs` (per-creature pass: sync, solar reserve, eating), `ThrumbroodTests.cs` (reserve expectations from solar), this plan, and the master-plan row.
