# Canopus / Arrakis spice (backlog item 17)

Status: plan 2026-12-07; slice 1 built 2026-12-07 with placeholder numbers (tests: `CanopusSpiceTests`). Slice 3 (UI)
built 2026-12-09 (tests: `CanopusSpiceUiTests`). Slice 2 partly built 2026-12-19: Warp Tech Start (and so Early Tech, the
Quickstart) includes the pack, with the small-galaxy guard (tests: `QuickstartCanopusThrumbroodTests`). Slice 4 (ground-unit
harvester and sandworms, agreed 30 Dec 2026) partly built 2026-12-31: the "spice found" event and a market-row test; the
ground units, the worm-attack event and NPCs are still open. The fixed spice harvester facility was removed on 2027-01-01: only ground vehicles with the Spice Harvester Rig harvest spice, and the good inspector lists the rig as spice's source. A curiosity, not a game-changer.

Jon's design (5 Dec 2026): a Canopus blueprint system with Arrakis. Spice is a deposit only Arrakis has, hidden until the
planet is geo-surveyed. The survey unlocks a "Spice Harvesting" tech that is off the tech tree until then. A spice
harvester facility (not a normal mine) collects it. Worms are a planet hazard that now and then wear harvesting down.
Spice is a tradeable luxury that populations consume for a small satisfaction bonus, with no penalty when it is missing.

## What the engine already has

- **Blueprint systems.** A system pack is a folder under `GameData/systems/` with `systemInfo.json`; a scenario lists it
  in `IncludedSystems`. `SystemBlueprint.JumpsFrom`/`Jumps` places it exactly N jumps from another anchored system
  (`GameSetup.Create` builds the `AnchorRequest`, `GalaxyGraph.PlaceAnchors` places it: N-1 jumps out over the graph,
  picked by seed hash, then one link). Alpha Centauri uses it at 1 jump. Pre-made systems are built at game start but a
  faction only knows its start system (`FactionInfoDB.KnownSystems`) until it jumps in.
- **Deposits.** `MineralsDB` crust/mantle/seabed; each amount is `Masked<long>` per faction. L1 (Surface) recon reveals
  only deposits with accessibility >= `ReconSurveyMinAccessibility` (0.7); L2 (Crust) reveals the whole crust. Every
  crust grant (ship survey, ground station, colony founding) goes through `GeoSurveyLevels.GrantCrustAccess`.
- **Techs off the tree.** Every tech starts in `FactionDataStore.LockedTechs`; one moves to `Techs` (researchable) when
  something unlocks it. A tech nothing unlocks stays off the tree. Minerals and materials are locked cargo until a tech
  or a colony's `StartingItems` unlocks them.
- **Mines.** A facility with `MineResourcesAtbDB` extracts exactly the minerals in its rate dictionary
  (`MineResourcesProcessor`), scaled by accessibility, infrastructure, power, staffing and the satisfaction factor.
- **Population stat.** There is one: colony **satisfaction** (0-100) in `ColonyNeedsDB`, with a monthly target built
  from `ColonyNeeds.Breakdown` (base 50, consumer/medical/luxury goods met or short, wages, crowding). It already drives
  growth, output (x0.9 below 20, x1.05 above 80) and people leaving. Luxury goods give +10 met / -5 short.
- **Prices.** A mineral's market price comes from its `ExtractionEnergy` (embodied energy x credits per kWh). No new
  price code is needed (price finding stays unbuilt).

## Design

1. **Canopus and Arrakis (data).** New pack `GameData/systems/canopus/` (`Pulsar4x.System.Canopus`): star Canopus, one
   body Arrakis (a dry terrestrial, colonizable, `CanStartHere` false, fixed crust list so nothing is random).
   `"JumpsFrom": "system-sol", "Jumps": 8`. No galaxy code changes: placement is the existing override. Deterministic
   for a seed because the graph and the override pick are pure functions of the seed and the anchor names.
2. **Spice (data + 4 small generation guards).** A mineral `spice` in basemod `minerals.json` with an empty `Abundance`,
   so no body ever rolls it. The four random crust/homeworld generators index `Abundance[bodyType]`; they now skip a
   mineral with no entry for the body type *before* drawing from the RNG, so every existing seed generates exactly what
   it did. Arrakis lists spice in its blueprint crust with accessibility below the recon cut, so L1 does not show it
   and L2 does.
3. **Survey-gated tech.** `tech-spice-harvesting` (MaxLevel 1), unlocked by nothing in data. When
   `GrantCrustAccess` grants L2 on a body whose crust has spice (ship survey, ground station), or the faction founds a
   colony there (`ColonyFactory.CreateColony`, which grants full crust directly), `Spice.RevealTech` calls the faction's
   `Unlock("tech-spice-harvesting")` and puts it on the tree (level 0). `TechTreeFoundationTests` lists it as the one
   survey-gated root. Researching it unlocks the `spice` cargo good; the Spice Harvester Rig needs it too (`NeedsTech`).
4. **Spice harvester.** A `spice-harvester` facility template with a `MineResourcesAtbDB` that lists only spice, so it
   reuses mining (rate, accessibility, depletion, storage, power, staffing) and normal mines never touch spice. **Removed 2027-01-01**, replaced by the ground-unit harvester (slice 4).
5. **Worm hazard (engine, settings).** Once a day per planet, `Spice.WormFactor(body, date)` rolls a seeded stream
   (`SeedTree` from the system seed node, the body name and the day number: no runtime stream, same result whatever the
   query order). On a strike that day's spice harvest is cut by `SpiceWormOutputLoss`. Only spice is affected.
   Facility damage is slice 2 (open question 3).
6. **Consumption bonus (engine, settings).** Monthly, beside the three population goods, a colony whose faction has
   unlocked spice draws `SpicePer1000PerMonth` per 1,000 people. Met: `ColonyNeedsDB.SpiceMet = true` and the
   breakdown adds `("Spice", bonus)`; the bonus is a flat setting clamped to 0..10 (never more than luxury goods).
   Short or absent: no line, no penalty. A faction without spice records nothing (`SpiceMet` stays null).
7. **Nothing shows before discovery.** Canopus is not in `KnownSystems`; the spice deposit is `AccessLevel.None` until
   L2; the tech is in `LockedTechs`; spice cargo is locked until the tech is researched;
   the satisfaction line appears only when spice was consumed. Blueprint NPC factions that "unlock all" do get the
   tech and cargo, like every other tech (they never reach Arrakis today).
8. **Save/load.** New state is `ColonyNeedsDB.SpiceMet` (`[JsonProperty]`, null on old saves) and four `GameSettings`
   values (defaults on old saves). The worm roll is a pure function of seed, body and date, so it needs no saved state.
   Old saves have no Canopus (systems are fixed at creation) and no spice deposits; the new tech sits locked.

## Slices

1. **Engine and data (this run).** Pack, mineral, generation guards, tech, harvester template, survey hook, worm
   factor wired into `MineResourcesProcessor`, satisfaction hook, settings, tests (`CanopusSpiceTests`). Canopus is
   **not** added to any shipped scenario yet (open question 1); tests load the pack themselves.
2. **Into the game.** **Built 2026-12-19:** the pack is in Warp Tech Start's `IncludedSystems` (after Sol, so Sol and
   Alpha Centauri load first as before). Guard: when `GalaxyGraph` finds no star `Jumps - 1` from Sol (a small galaxy),
   `GameSetup.Create` makes the galaxy again without the far-override systems and with their place given back to the
   procedural stars, so a small galaxy comes out exactly as it did before Canopus. As open question 1 says, a galaxy that
   has Canopus has one fewer procedural star and Sol's anchor id moves (-2 to -3), so every seed's galaxy shifts. Still open: events for "spice found"
   and "worms struck"; worm facility damage if wanted; NPC handling; market rows for spice.
3. **UI (Uxie). Done 2026-12-09**, except worm events, which wait for slice 2's events. Nothing new for the tech tree
   (the tech appears once unlocked).
   - *Deposits and mining.* The projector lists the spice deposit once the faction's own Crust survey (or colony
     founding) grants it, also while spice is still locked cargo before the research. Before that it is hidden in the
     body's deposit view and in the colony mining table (the mining table now hides an unknown spice row; other crust
     rows still always list, masked, as before).
   - *Warehouse.* Spice in storage is a `Mineral` row, sector Mining; no client change was needed (test only).
   - *Designer.* Originally the Spice Harvester facility template was listed once Spice Harvesting was researched. Since
     2027-01-01 there is no such facility; harvesters are ground vehicles with the Spice Harvester Rig.
   - *Colony Workforce tab, Consumption.* A Spice row (use, stock, days, Met / "Short (no penalty)", never red) once
     the faction has spice as cargo; a "Spice bonus" row (+3 satisfaction or "None (no penalty)"); a "Worms" row on a
     planet where the faction knows a spice deposit (struck today in red with the harvest share lost, else the odds).
     The satisfaction tooltip already showed the engine's "Spice" breakdown line.
   - Api: `ColonyNeedsView` gains `SpiceKnown`, `SpicePerDay`, `SpiceStock`, `SpiceDaysOfStock`, `SpiceMet`,
     `SpiceBonus`, `WormsHere`, `WormChancePerDay`, `WormOutputLoss`, `WormHarvestFactorToday` (read-only, additive).

4. **Ground-unit harvester and sandworms (agreed with Jon 30 Dec 2026).** Built 2026-12-31: the "spice found" event
   (`EventType.SpiceFound`, published once by `Spice.RevealTech` when it unlocks the tech; Surveys topic in the game
   log; test `CanopusSpiceTests.FindingSpice_LogsOneSpiceFoundEvent_ForTheFaction`) and a market test (spice is
   offered and lists as a normal row once unlocked; no market code was needed;
   `ApiMarketViewTests.Spice_IsAddableOnceUnlocked_AndListsAsAMarketRow`). **Not built yet** (no time left on that run):
   1. *Harvester as a ground unit.* A `spice-harvester` ground design (a vehicle built from stock truck parts) and
      group in basemod `groundCombat.json`, raised at a colony on Arrakis like any army (`GroundArmies.Raise`). Daily,
      an army on Arrakis that is out of battle and has harvester members works the spice deposit: members that are
      not lost x a rate setting x the deposit's accessibility, taken from the deposit and put in the home colony's
      stock (`ArmyDB.HomeColonyId`). It replaces the fixed `spice-harvester` facility and the daily output-loss roll.
   2. *Sandworms.* Drawn by harvesting: the seeded daily roll (`Spice.WormsStrike`, kept) is tried only on a day an
      army harvested. A strike hits an army that harvested that day, never a colony.
   3. *Escorts.* Other groups in the same army (or an army standing with it) guard the harvesters: with escorts the
      worm is driven off at the cost of an escort member; without, a harvester is lost.
   4. *Worm-attack event.* A new appended `EventType` beside `SpiceFound`, Combat topic, naming the army, what it lost
      and whether escorts drove the worm off.
   Clean-up when it is built (the old fixed harvester and its remnants; the facility part was done 2027-01-01, see 15 below): the `spice-harvester` template
   (`installations.json`) and its id in `tech-spice-harvesting`'s unlocks; `Spice.HarvesterTemplateId` /
   `CoreIds.SpiceHarvester`; `Spice.WormFactor` and its use in `MineResourcesProcessor` (spice hazard line);
   `GameSettings.SpiceWormOutputLoss`; `ColonyNeedsView.WormOutputLoss` / `WormHarvestFactorToday` and the colony
   "Worms" row in `ColonyWorkforceDisplay`; tests `SpiceHarvester_GathersOnlySpice`,
   `AWormStrike_CutsThatDaysSpiceHarvest_AndNothingElse`, and the designer and harvester checks in
   `CanopusSpiceUiTests`. Saves that already have a built facility need it marked obsolete on load, as the Regolith
   Mine was.
   Questions for Jon before that run (defaults in brackets):
   a. Sandworms as real ground units (a hazard faction's army that fights a clash in the battle engine), or a
      simple loss roll on the army? [simple roll first; a worm army later if the roll feels flat]
   b. Who can raise a harvester? [only a faction that has researched Spice Harvesting, and only at a colony on a body
      with spice; there is no per-design tech gate for ground designs today, so this needs a small raising check]
   c. Harvest rate per crawler? [1,000 kg/day, the old facility's default output]
   d. Does a worm strike also hurt an escort's army in a nearby, separate army? [no: only the army that harvested]
   e. Retire the fixed facility in old saves (obsolete on load), or leave built ones working? [obsolete on load]

Overlaps found on 2026-12-31 (not duplicates, but spice code in more than one place): the luxury-goods origin tag
`"<body> Spice Delicacies"` (`Blends.cs`, `BlendMath.SpiceTag` / `SpiceOriginBonus`) is a second spice feature,
keyed on spice cargo plus a spice deposit, separate from the harvester; `GoodSources` and `Sifting` both exclude spice
by id so no sifter or ordinary miner is offered as a source of it; `WarehouseAdmin` reserves a colony's daily spice
use. The ground-unit harvester was added as a spice source in `GoodSources` on 2027-01-01.

## Open questions for Jon

1. Ship Canopus in Warp Tech Start (so every new game)? It shifts every seeded galaxy (one fewer procedural star, Sol's
   anchor id moves), and a galaxy too small to have a star 7 jumps from Sol fails to create. **Default:** pack ships,
   no scenario includes it until you say; slice 2 adds it with a guard (skip Canopus when the galaxy is too small).
2. Jumps from Sol: 8 exactly? **Default:** 8 (data, `canopus.json`).
3. Worms: output loss only, or also damage the harvester (it then needs repair)? **Default:** output loss only.
4. Spice bonus: satisfaction only, or also a small growth or migration effect like luxuries? **Default:** satisfaction only.
5. Should NPC factions ever harvest or buy spice? **Default:** no, until the market slice.
6. Should sharing survey data (intel, sponsor hand-over) also reveal the tech to the receiver? **Default:** no; only a
   faction's own L2 survey or colony founding on Arrakis does.
7. (Slice 3) The deposit and mining views list surveyed spice even before the research, as the only locked mineral
   shown. Should every surveyed-but-locked mineral be listed the same way? **Default:** spice only, so no other
   scenario's views change.
8. (Slice 3) Where does the worm hazard belong? **Default:** a "Worms" row in the colony Consumption summary (beside
   the spice bonus), shown only where the faction knows the spice deposit; the mining table and the body view show
   nothing. Struck days are red with the share lost; calm days show the odds.
9. (Slice 3) Spice short shows "Short (no penalty)" in normal colour rather than the red "Short" of the other goods.
   **Default:** yes, because missing spice costs nothing.
10. (Slice 3) The designer's "higher is better" upgrade list (`ComponentUpgradeHelper`, Client.Host) has `MiningAmount`
    but not the harvester's `HarvestAmount`. No tech scales it today, so it is not added. **Default:** leave it.
11. (Item 67, 2027-01-01) What makes a ground unit a harvester? The Spice Harvester Rig carries `HarvestKgPerDay`
    (1,000), and the daily harvest adds up the rigs of every fit member. So a vehicle we design ourselves with the rig
    harvests as well as the stock crawler does, and the same goes for NPCs. Before this, only the stock design id
    `spice-harvester` harvested, and the designer refused that design ("It needs a gun, …"). **Default:** the rig
    decides, and the designer counts it as a role, as it counts supplies or seats.
12. (Item 67) Should the designer's "It needs a gun, supplies, …" message also name the harvester rig? Doing so would
    mention spice to factions that have not found it. **Default:** no, leave the message as it is.
13. (Item 67) Should the rig say what it does in the equipment list (its `Text`, for example "harvests 1,000 kg of spice
    a day")? **Default:** not yet. Like other components that need a tech, it should be out of sight until Spice Harvesting is
    found (`GroundTech.OutOfSight`). No test checks this for the rig: in the ArmyTests world the faction is not
    locked out of it.
14. (Item 67) The slice 4 text above still says "Not built yet", but the ground unit and the sandworms are now built.
    The worms are real ground armies (`SpiceHarvesting.SpawnSandwormNear`), not a loss roll. The cleanup list is only
    partly done. The worm hazard is gone from `MineResourcesProcessor`. But the `spice-harvester` facility
    (`installations.json`, and the unlocks of `tech-spice-harvesting`) still harvests spice beside the ground unit.
    `Spice.WormFactor`, `GameSettings.SpiceWormOutputLoss` and the colony "Worms" view (`GameProjector`) are still
    there, and they now describe a loss that mining no longer applies. **Default:** leave these for the cleanup run;
    this item does not cover them.
15. (2027-01-01) We removed the old `spice-harvester` facility, its unlock, `Spice.HarvesterTemplateId` /
    `CoreIds.SpiceHarvester` and its tests. The stock crawler keeps the ground design id `spice-harvester`, and the
    Spice Harvesting tech still unlocks spice and the rig. No save migration was added. The unused worm-loss code
    named in 14 is still there and was left alone on purpose.
16. (2 Jan 2027) Jon asked for work on the harvester, and for a model of its own for the mining part, outside the armour. The rig is now
    [a head in front of the hull](../design/ground-kit-templates.md#parts-adjusted-on-the-unit), and the stock crawler a vehicle of 53 t on three sets of
    tracks. **Defaults:** it still harvests 1,000 kg a day, though it weighs and costs far more than before; a wrecked head harvests
    nothing until it is repaired; one head on a vehicle; on battle maps it still looks like a supply truck.
17. Built 2 Jan 2027: the worm is no longer a tank hull with a crew, but an articulated animal that burrows. See
    [sandworms](../design/ground-combat-clash.md#sandworms). A strike prefers armies that stand on sand, and the worm
    is gone once its battle is over.
18. (2 Jan 2027) Jon asked for a processor on the harvester. It is [a part of its own](../design/ground-kit-templates.md#parts-adjusted-on-the-unit)
    in the hull, and the stock crawler has one and weighs 78 t on four sets of tracks. **Defaults:** without a working processor half the
    yield; the stock crawler still harvests 1,000 kg a day; the processor takes 200 kW of the engine at all times. Crawlers in
    older saves have no processor, so they deliver half until they are refitted.

## Tweaker flags (all placeholders)

- `canopus.json` `Jumps`: **8**.
- Arrakis `GeoSurveyPointsRequired`: **600**; crust spice abundance **0.4**, accessibility **0.3** (below the 0.7 recon cut).
- `spice` mineral: `ExtractionEnergy` **25** kWh/kg (sets the price), `VolumePerUnit` **0.002**, `MassPerUnit` 1.
- `tech-spice-harvesting`: `CostFormula` **(1 + [Level]) * 1500**, MaxLevel 1.
- `spice-harvester-rig`: `HarvestKgPerDay` **1,000 kg/day**, times the deposit's accessibility and the two settings of `fitting-harvester` (width 50 to 150 %, drum 70 to 150 %).
- `spice-processor`: `ProcessKgPerDay` **1,000 kg/day**, **200 kW**, **8 t**, times its capacity (25 to 250 %). `SpiceHarvesting.RawYieldShare` **0.5** without it.
- `GameSettings.SpiceWormChancePerDay` **0.05**, `SpiceWormOutputLoss` **0.5**.
- `GameSettings.SpicePer1000PerMonth` **0.1** kg, `SpiceSatisfactionBonus` **3** (clamped 0..10).

## Kepler-area notes

No Movement, orbit, SOI or jump-point creation code changes. Placement uses the existing `JumpsFrom`/`Jumps` data
override only. Arrakis's orbit is data in `canopus.json`. The mineral generation guards are in
`MineralDepositFactory.GenerateRandom`/`GenerateRandomHW` and `SystemBodyFactory.MineralGeneration`/
`HomeworldMineralGeneration` (galaxy generation, not jump points or orbits). `ModLoader.ApplySystemPack` becomes
`internal` so tests can add the pack to a store.
