# The Thrumbrood (backlog item 18), engine plan

Status: plan 2026-12-07. Slice 1 (queen, spawning, growth, the 12 evolution triggers, new-queen growth) is being built on `progex/thrumbrood-20261207` with placeholder numbers (tests: `ThrumbroodTests`). Later slices are not built. Not played. The defaults below wait on Jon, and the numbers wait on Tweaker.

Jon's design (5 Dec 2026, from the burn backlog): an NPC faction of space creatures that look a bit like cicada larvae. The ships are the creatures. They have 12 size stages: many small ones, fewer big ones. One queen per system, and she never jumps. She spawns the smallest size. Slow growth comes from eating asteroids, faster growth from eating ships and dead siblings. Each stage adds an organ, and between stages growth only enlarges existing organs. Power comes mostly from the star. They gain jump drives and reactors only by eating ships that carry them. They move with efficient ion drives and an energy store.

## 1. Representation: ships, with the creature state in a datablob

Recommendation: **each creature is an ordinary ship entity** (`ShipFactory.CreateShip`), owned by the Thrumbrood faction and carrying a `ThrumbroodDB`. The datablob holds the stage, the growth mass, the organs and their sizes, the queen flag and her timers.

Why not a new entity type:
- A ship already has position, orbit, `ActionQueueDB` (move orders), `EntityDamageProfileDB` (it can be shot and killed), sensors, fleets and save/load. A new type would have to re-create each of these. Movement is Kepler's area and would need changes to know about it.
- Combat, targeting and the projector already list ships, so creatures show up with no new UI code.

Why the stage and organs live in the datablob, not in a new design version for every growth step:
- Growth happens often (every feed). A new `ShipDesign` per step would fill `FactionInfoDB.ShipDesigns` with thousands of one-off designs and make the save grow with every meal.
- The 12 evolution triggers are rare. **Slice 2** gives each creature a new design version at each trigger: the organs become real component designs, installed with `ship.AddComponent`, and the creature takes the new design through `ShipInfoDB.SetDesign` (as a refit does). Enlarging between triggers changes the organ's mass and output in place, through the component's attribute (see 2).

Slice 1 builds the hull only: every creature is born from one shared birth design, "Thrumbrood Larva", with no components and the faction's armour at thickness 0. The organs are records in `ThrumbroodDB`. Dry mass is the larva hull plus the organ masses (`MassVolumeDB.MassDry`), so a creature gets heavier as it grows. Volume comes from `Density_kgm3`.

## 2. Size stages and organs

- `ThrumbroodSettings.StageThresholds_kg`: 12 cumulative growth masses. Stage 1 is 0 (birth). A creature is at the highest stage whose threshold its `GrowthMass_kg` has reached.
- `ThrumbroodSettings.EvolutionOrgans`: 12 organ ids, one per stage. **Evolution trigger** = reaching a stage. It fires once per stage, in order, and adds that stage's organ at `NewOrganMass_kg`. Stage 1's trigger fires at birth. A meal that crosses several thresholds fires each trigger in order, and `ThrumbroodDB.TriggersFired` records which ones have fired so that none fires twice.
- Default organs, in stage order: `solar-skin`, `ion-drive`, `energy-store`, `mandibles`, `carapace`, `sensor-pits`, `gut`, `spine-launcher`, `solar-fins`, `heat-vents`, `brood-sac`, `resonance-crown`. These are placeholder names. Slice 2 maps each id to a component template (solar panel, ion drive, battery, a mining/eating attribute, armour, sensor, a beam weapon, and so on).
- **Enlarging**: a meal is split into chunks of `EnlargeChunk_kg`. Each chunk is added to the growth mass and to one existing organ, chosen at random from the system's RNG stream. The stage threshold is checked after each chunk. Between triggers the number of organs never changes; organs only get bigger. In slice 2 an organ's output scales with its mass (for example, solar area = mass × m² per kg).
- Data format: the settings object (C#, with defaults and JSON-serializable) is saved on the faction (`ThrumbroodFactionDB.Settings`). A test or a scenario can replace it. A later slice can load it from a basemod `thrumbrood.json`, and its id strings point to basemod component templates.

## 3. The queen and spawning

- A queen is a creature with `IsQueen`. **One queen per system**: making a queen is refused while a living queen of the same faction is in that system.
- She never jumps: making a queen removes any `JumpDriveAbilityDB`, and jump harvesting (6) skips queens. With no jump drive, `JumpOrder` skips her and `CommandTranslator` refuses her (item 19 gates).
- Spawning (slice 1): each queen keeps a `SpawnReserve_kg`. It fills at `QueenReservePerDay_kg` (a stand-in for her solar intake), and every meal fed to her goes into it rather than into her own growth. She spawns one stage-1 larva into a circular orbit around the body she is near (`ShipFactory.CreateShip(design, faction, parent)`, which calls no Movement code) when all of these hold:
  - the spawn interval has passed (`SpawnInterval_days`, timed from her last spawn or from her becoming queen),
  - her reserve holds the larva's cost (`SpawnMassCost_kg`),
  - the faction has fewer than `MaxPerSystem` creatures in this system (the queen counts).
  
  She spawns at most one larva per processor pass.
- **New-queen growth**: in a system that has Thrumbrood but no queen, the processor picks a candidate (the highest stage, then the most growth mass, then the lowest id) and stamps `QueenGrowthStartedAt`. After `NewQueenGrowth_days` (365 by default) she becomes queen. If the candidate dies first, the next pass picks a new one and the time starts over. A lost queen is regrown this way, and so is the first queen in a newly reached system.

## 4. Solar power and distance from the star

- The engine already has distance fall-off: `EnergyGenHotloopProcessor.SolarAt` attenuates every star's emission by distance (`SensorTools.AttenuatedForDistanceList`, inverse square) and multiplies by the panel's area and efficiency. It runs hourly from the ship's position. It is in `GameEngine/Energy/`, not Movement.
- Slice 2: the `solar-skin` and `solar-fins` organs become `EnergySolarGenerationAtb` components, and their area grows with organ mass. A creature in the asteroid belt then gets about (1 AU / r)² of its power at 1 AU (around 0.1 at 3 AU) with no new formula. That is the "eating asteroids is slow" knob Jon described. The queen's reserve rate then follows her solar output instead of the slice-1 constant `QueenReservePerDay_kg`. The proposed formula is reserve per day = solar kWh per day × `ReserveKgPerKWh`.

## 5. Eating

- Slice 1 has only the API: `ThrumbroodGrowth.Feed(creature, kg)`. A queen's meal goes to her reserve. Any other creature grows.
- Asteroids (slice 3): a creature with `mandibles` in orbit around an asteroid that has `MineralsDB` removes minerals at `AsteroidBite_kgPerDay × mandible scale`. Each kg removed feeds `AsteroidGrowthYield` kg (less than 1: most of the rock is waste). It uses the existing mineral removal (the same path mining uses), and the asteroid's minerals really go down.
- Ships and dead siblings (slice 4): today `DamageProcessor.SpawnWreck` is an empty stub, so a destroyed ship leaves nothing. Slice 4 needs a wreck entity: a position, the dead ship's dry mass, and its component designs. A creature that stays on site for `WreckEatTime_hours` per tonne, with no hostile armed ship within `WreckSafeRange_km`, eats it, at `WreckGrowthYield` (more than the asteroid yield). A dead sibling's wreck yields `SiblingGrowthYield`. Winning the fight is implied: the wreck must be there and unguarded.

## 6. Harvesting jump drives and reactors

- When a creature finishes eating a wreck, slice 4 walks the wreck's component designs:
  - A `JumpDriveAtb` gives `HarvestChance_Jump`, rolled on the system RNG, to unlock the faction trait `CanGrowJumpDrive`. A reactor (`EnergyGenerationAtb` with fuel) works the same way and unlocks `CanGrowReactor`.
- With a trait unlocked, a creature's next evolution trigger at or above `JumpOrganMinStage` (or `ReactorOrganMinStage`) adds a `jump-organ` (or `reactor-organ`) as well as the stage's own organ. In slice 2 terms that is a `JumpDriveAtb` sized to the creature: `MaxJumpMass_kg` = organ mass × the template ratio. It then gets `JumpDriveAbilityDB` by the normal install, and every item-19 gate (energy per tonne, hull limit) applies with no special case.
- **Queens never get a jump organ.** A creature that becomes queen loses its `JumpDriveAbilityDB` (built in slice 1).
- The trait is faction-wide. Losing fights to the Thrumbrood is therefore what lets them spread, as Jon wants.

## 7. Ion drives and the energy store

Slice 2 maps `ion-drive` to the existing newtonian thruster template with a high-Isp, low-thrust setting (the low-thrust drive path already exists). It maps `energy-store` to the battery (`EnergyStoreAtb`). Both scale with organ mass. Movement orders are the ordinary ship orders; no Movement code changes. Creatures with no ion drive (stage 1) cannot move. They drift in the orbit they were born into.

## 8. Faction

- `ThrumbroodFactory.CreateFaction(game, settings)` makes an ordinary basic faction (`FactionFactory.CreateBasicFaction`, no player, no funds) plus `ThrumbroodFactionDB` (the settings and the larva design id). It unlocks the armour named in the settings and registers the larva design.
- `ThrumbroodFactory.SeedQueen(faction, parentBody)` puts a queen in a system.
- No diplomacy, no market, no research, no crew. Aggression is a placeholder setting for slice 5 (AI: graze, defend the queen, attack ships that come near, migrate through known jump points once jump-capable).
- Where they start: **nowhere by default.** No scenario calls the factory, so early-tech and warp-tech starts are unchanged. Slice 5 adds a game setting (off by default) that seeds one queen in a generated system at least `MinStartJumps` jumps from the player's home system. Until then they exist only in tests (and can be added to the `testing` scenario on request).

## 9. Save/load and determinism

- `ThrumbroodDB` and `ThrumbroodFactionDB` are plain datablobs (public fields and properties, `Clone`), saved with the entity like any other.
- Every random draw (the organ to enlarge, and in later slices harvest rolls and spawn placement) uses the creature's system stream `entity.Manager.RNG`. That is the saved per-system PCG stream, so the same seed gives the same creatures, and a game that is saved and loaded goes on to the same result.
- The processor is a hotloop on `ThrumbroodDB`. It is found by reflection (`ProcessorManager`), so `ManagerSubPulse` is not edited. It runs daily at a 12 h offset, the same instant as the obsolete-design sweep, so it adds no new step boundary to games with no Thrumbrood. With no creatures it runs once and stops.
- Known gap, for slice 5 (more than one system with a queen): larva names use the faction-wide counter `ThrumbroodFactionDB.Born`. Two systems that spawn in the same step on separate threads would race on it, and names could then differ between threaded and single-threaded runs. The fix is a counter per system (or per queen).

## 10. Slices

1. **This run**: settings, `ThrumbroodDB`/`ThrumbroodFactionDB`, faction and queen setup, `Feed`, 12 triggers, enlarge-only growth, one queen per system, queen spawning (interval, reserve cost, cap), new-queen growth, and the queen's loss of jump. Tests.
2. Organs become real components (solar, ion drive, battery, armour, sensors, weapon), with a new design version at each trigger and output scaled with organ mass. The queen's reserve comes from solar.
3. Asteroid grazing (mandibles plus orbiting an asteroid, minerals really removed).
4. Wrecks (an engine wreck entity in `DamageProcessor.SpawnWreck`), eating wrecks and siblings, and jump-drive and reactor harvesting.
5. AI and placement: aggression, defending the queen, migration through jump points, and the game setting that seeds them.
6. Tech tree (Tweaker) and portraits (Bonestell).

## Open questions for Jon

None of these blocks slice 1. Each has the default that was built or planned.

1. Does stage 1's trigger fire at birth, so a larva is born with `solar-skin`? Default: yes. That gives 12 triggers for 12 stages.
2. Does a queen grow herself, or does everything she eats go to spawning? Default: everything goes to her spawn reserve, and she stays at the stage she had when crowned.
3. Is the new queen chosen from the biggest creature in the system (default), or does a new larva grow into one?
4. Is the creature cap per system (default `MaxPerSystem` = 30, the queen included), or per faction?
5. Is the jump/reactor trait faction-wide once one creature has eaten a drive (default), or only for that creature's descendants?
6. Where do they start? Default: nowhere until a game setting turns them on, then one queen in a system at least `MinStartJumps` jumps from home.
7. Diplomacy: none (default). Do they ever ignore a faction that leaves them alone?
8. Wrecks: is a wreck the whole dead ship's dry mass (default), or a share of it?

## Tweaker flags (all placeholders, all in `ThrumbroodSettings`)

| Setting | Default |
|---|---|
| `StageThresholds_kg` | 0, 500, 1 500, 3 500, 7 000, 12 000, 20 000, 32 000, 50 000, 75 000, 110 000, 160 000 |
| `EvolutionOrgans` | the 12 ids in section 2 |
| `NewOrganMass_kg` | 100 |
| `EnlargeChunk_kg` | 100 |
| `SpawnInterval_days` | 30 |
| `SpawnMassCost_kg` | 400 |
| `QueenReservePerDay_kg` | 20 |
| `MaxPerSystem` | 30 |
| `NewQueenGrowth_days` | 365 |
| `Density_kgm3` (volume from mass) | 1 000 |
| `ArmorId` (larva design armour) | `plastic-armor`, thickness 0 |
| `FactionName` / `Abbreviation` / `LarvaDesignName` | "The Thrumbrood" / "THB" / "Thrumbrood Larva" |
| Processor cadence (`ThrumbroodSettings.ProcessorRunFrequency`, static, because the processor exists before any faction) | 1 day, first run at 12 h |
| Later slices (named, not built) | `AsteroidBite_kgPerDay`, `AsteroidGrowthYield`, `WreckEatTime_hours`, `WreckSafeRange_km`, `WreckGrowthYield`, `SiblingGrowthYield`, `HarvestChance_Jump`, `HarvestChance_Reactor`, `JumpOrganMinStage`, `ReactorOrganMinStage`, `ReserveKgPerKWh`, `MinStartJumps`, aggression |

## Kepler-area notes

- No file in Kepler's area changes in slice 1. Spawning uses `ShipFactory.CreateShip(design, faction, parent)`, which builds the orbit with `OrbitDB.FromPosition` (called, not changed). The processor is registered by `ProcessorManager`'s reflection scan, so `ManagerSubPulse` is not touched.
- Slice 2's ion drive uses the existing newtonian/low-thrust components and orders. Should creatures later need AI-driven moves (slice 5), they will issue the ordinary move orders through the order handler. If a "follow and orbit a target asteroid" behaviour turns out to need a new move action, that is a request to Kepler, not a Thrumbrood edit.

## Files (slice 1)

New: `GameEngine/Thrumbrood/ThrumbroodSettings.cs`, `ThrumbroodDB.cs` (with `ThrumbroodOrgan` and `ThrumbroodFactionDB`), `ThrumbroodFactory.cs`, `ThrumbroodGrowth.cs`, `ThrumbroodProcessor.cs`; `Pulsar4X.Tests/ThrumbroodTests.cs`. Changed: `docs/master-plan.md` (a row for this plan).
