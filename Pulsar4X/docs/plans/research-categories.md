# Research categories

Date: 9 Dec 2026 NZDT. Status: **built 10 Dec 2026** from Jon's answers of 9 Dec (see "As built" and "Open questions
from the build" at the end). The sections from "Today" to "Questions for Jon" are the proposal as written, describing
the code before the build.

Question: should the research categories change or grow? Short answer: yes, but only a little, and mostly in data.
Five techs are in the wrong category, two categories are overloaded, and three categories are empty but still given
to scientists. Before any of that matters, one engine bug has to be fixed: at standard funding the category bonus
currently adds nothing (see "How bonuses apply").

Related plans: component research cost (`git show 26af9e8c8:Pulsar4X/docs/plans/component-research-cost.md`, pending
Jon), faction start mines (`git show tweaker/start-mines-20261207:Pulsar4X/docs/plans/faction-start-mines.md`,
approved with changes), mining tech rework (29 Nov 2026, outside the repo, `notes/mining-tech-rework-proposal-20261129.md`;
its engine side is in `docs/plans/mining-tech-engine-spec.md`). This plan does not repeat them.

## Today

### How categories are defined

Categories are data, not an enum. `basemod/TemplateFiles/techCategories.json` has 10 `TechCategory` entries. Each
entry is loaded as a `TechCategoryBlueprint` (`GameEngine/Engine/Blueprints/TechCategoryBlueprint.cs`: UniqueID, Name,
Description) by `ModLoader` (line 720) into `ModDataStore.TechCategories`. `Game.ApplyModData` (Game.cs:237) copies
them to `Game.TechCategories`.

A tech names its category by id in `TechBlueprint.Category` (a plain string, `TechBlueprint.cs:12`). Nothing checks
that the id exists. No scenario defines a tech or a category: `GameData/scenarios/*` have no `Tech` or
`TechCategory` entries and only list tech ids in `StartingItems` / `StartingResearchable`. All 82 techs live in two
files: `techs.json` (81) and `techs-bureaucracy.json` (1).

Where category ids are used:

| use | where | what it does |
|---|---|---|
| tech's category | `Tech.Category` (copied from the blueprint, `Tech.cs:27`) | the bonus match and the research window filter |
| design research | `ComponentDesigner.cs:141` | every runtime design tech is hard-coded to `tech-category-designs` |
| lab specialty | `research-lab` template property `Research Specialty`, GuiHint `GuiTechCategorySelection`, default `UniqueID('tech-category-power-propulsion')` (installations.json:285–289) | baked into the design (`ResearchPointsAtbDB._bonusCategory`), then copied to `ResearcherDB.BonusCategories` at +0.1 when the lab is installed (`ResearchPointsAtbDB.cs:78`) |
| start scientist | `GameSetup.cs:372–378` | the player's first scientist gets a hard-coded +10% `Bonus` with `FilterId = tech-category-power-propulsion` |
| colony start scientists | `ColonyFactory.cs:186` → `CommanderFactory.CreateScientist(faction, location)` | a housed `Scientist` team with `Bonuses[category] = 1.1`, from `RandomTechCategory` |
| recruits | `Recruitment.Roll` (line 141) sets `Candidate.LabCategory = RandomTechCategory`; on hire `SeatLabTechnician` (line 258) adds a +10% `Bonus` with that `FilterId` | |
| random pick | `CommanderFactory.RandomTechCategory` (line 136) | uniform over **all** `game.TechCategories` keys, sorted, including empty ones |
| UI | `GameProjector.cs:2858–2873` → `ResearchWindow.cs:52–72` category filter; tech tree node `CategoryName` | lists every category, empty or not |

The only ones the engine hard-codes are `tech-category-designs` (ComponentDesigner) and `tech-category-power-propulsion`
(GameSetup, and the lab template default in data). The only lab design in any scenario, `default-design-research-lab`
"Power & Propulsion Lab" (warp-tech-start `componentDesigns.json:548`), sets no properties, so every starting lab in
every scenario specialises in Power & Propulsion.

### How bonuses apply

`ResearchProcessor.RefreshPointModifiers` (lines 284–372) runs when a lab's queue, funding or scientist changes. For
the tech at the front of the queue it adds:

1. funding (priority 1): ×1 to ×5;
2. lab specialty (priority 2): +10% if `ResearcherDB.BonusCategories` has the tech's category;
3. seated scientist (priority 3): +10% for each `BonusesDB` bonus whose `FilterId` equals the tech's category.

Points are assigned per lab, to one tech at a time (the head of `ResearcherDB.TechQueue`), not per category. The
category only decides whether 2 and 3 apply. `Scientist.Bonuses` (the housed team's 1.1 dictionary) is not read by
`ResearchProcessor`; only the commander's `BonusesDB` is.

**The bonus is lost to integer maths.** `PointsPerDay` is a `ModifiableValue<int>`, and both percentage modifiers are
`current + (current * 10 / 100)` in `int` (`Modifier.cs`, `ModifiableValue.Calculate`). The lab makes 5 RP/day
(installations.json:276). At funding 1 that is 5 + 50/100 = 5, then 5 again, so a matching lab and scientist add
**nothing**. At funding 2 they make 10 → 11 → 12 (+20%); at funding 5, 25 → 27 → 29 (+16%). `ResearchPointCarry` keeps
only the fraction lost to power and staff, which is applied after this rounding. This is from reading the code, not
from a run.

### How saves hold categories

| what | saved? | on load |
|---|---|---|
| category list | yes: `Game.TechCategories` and `Game.StartingGameData.TechCategories` are `[JsonProperty]` (Game.cs:58–59, 97–98) | the save's own list is used; a category added to the data later is not in it |
| a faction's techs | yes: the whole `Tech` object, including `Category`, in `FactionDataStore.Techs` / `LockedTechs` | `TechUnlockRecheck.AfterLoad` refreshes only `Unlocks` from the current data; `TechIdMigration` rewrites renamed or removed **tech** ids. `Category`, `Name`, `CostFormula` keep the saved values |
| a tech added to the data later | added locked by `TechUnlockRecheck.AddFromCurrent` → `AddLockedTech`, when a researched tech now unlocks it | it carries the **current** data's category |
| lab specialty | yes: `ResearchPointsAtbDB._bonusCategory` on the design, `ResearcherDB.BonusCategories` on the lab | unchanged |
| scientist | yes: `Bonus.FilterId` in `BonusesDB`; `Candidate.LabCategory`; `Scientist.Bonuses` keys | unchanged |

What a change does to an old save:

* **Moving a tech to another category:** nothing. The old save keeps its techs' saved categories. New games get the new
  ones.
* **Adding a category:** nothing in an old save. A new tech that reaches an old save through the unlock re-check
  carries the new id, which the save's list lacks. It then shows an empty category name (`GameProjector.cs:2871`
  falls back to `""`) and appears only under "All" in the research window. It cannot crash: the name lookup that
  throws (`ResearchProcessor.cs:321`, a plain `Dictionary` indexer) only runs when a lab's specialty equals the tech's
  category, and no lab in that save can have the new id.
* **Renaming a category's Name only:** harmless. An old save keeps showing the old name.
* **Renaming, removing or merging a category id:** an old save is unaffected (its list, techs, labs and scientists all
  use the old id). In new games, any data or code still pointing at the old id silently loses its bonus. That means
  the lab template default, `GameSetup.cs:377` and `Benchmarks.cs:146` for `power-propulsion`, and
  `ComponentDesigner.cs:141` for `designs`. `ResearchProcessor.cs:321` throws `KeyNotFoundException` only if a tech and
  a lab both still carry an id that the category list no longer has. So **keep both hard-coded ids**.

## Every tech by category

82 techs. Max level and first-level RP (cost formula at level 0) are given for scale.

| category (id suffix) | techs | share |
|---|---:|---:|
| Power & Propulsion (`power-propulsion`) | 39 | 48% |
| Construction & Production (`construction-production`) | 18 | 22% |
| Missiles & Kinetic Weapons (`missiles-kinetic-weapons`) | 8 | 10% |
| Biology & Genetics (`biology-genetics`) | 7 | 9% |
| Designs (`designs`) | 5 static, plus one per runtime component design | 6% |
| Sensors (`sensors`) | 4 | 5% |
| Bureaucracy (`bureaucracy`) | 1 | 1% |
| Energy Weapons (`energy-weapons`) | 0 | – |
| Ground Combat (`ground-combat`) | 0 | – |
| Defensive System (`defensive-systems`) | 0 | – |

**Power & Propulsion (39).**
Electricity and power plants (16): `tech-electrical-engineering` Electrical Engineering, `tech-capacitors` Capacitors,
`tech-battery-capacity` Advanced Battery Technology, `tech-conductors` Conductors, `tech-grid-distribution` Grid
Distribution, `tech-panel-efficiency` / `-bandwidth` / `-density` Solar Panel Efficiency, Bandwidth and Density,
`tech-thermal-efficiency` Thermal Plant Efficiency, `tech-combined-cycle` Combined Cycle, `tech-fuel-cells` Fuel Cells,
`tech-nuclear-theory` Nuclear Theory, `tech-early-nuclear-power` Nuclear Power, `tech-fission-power-plant` Fission
Power Plant, `tech-reactor-power-density` Reactor Power Density, `tech-power-conversion` Reactor Power Conversion.
Rockets (8): `tech-conventional-engine` Chemical Rocketry, `tech-conventional-engine-max-power` / `-min-power` /
`-max-size` / `-min-size` / `-exhaust-velocity` / `-fuel-consumption` (the six Rocket Engine tuning techs),
`tech-solid-fuel` Solid Fuel.
Nuclear and electric drives (6): `tech-nuclear-engines` Nuclear Engines, `tech-nuclear-solid-engine` Nuclear Solid Core
Engine Technology, `tech-nuclear-pulse-engine` Nuclear Pulse Engine Technology, `tech-electric-thrusters` Electric
Thrusters, `tech-ion-engine` Ion Drive Technology, `tech-plasma-engine` Plasma Drive Technology.
FTL physics and warp (9): `tech-gravitic-theory` Gravitic Theory, `tech-spacetime-metric-theory` Spacetime Metric
Theory, `tech-early-warp-drive` Alcubierre Warp Drive, and the six Alcubierre line techs (`-miniaturization`,
`-bubble-creation-cost`, `-sustain-cost`, `-gravitational-coupling`, `-bleed`, `-collapse-efficiency`).

**Construction & Production (18).**
Industry (6): `tech-industry-basics` Industrial Base, `tech-factory-max-size` Factory Maximum Size,
`tech-shipyard-slip-max-size` Shipyard Slip Maximum Size, `tech-construction-automation` Construction Automation,
`tech-construction-bay` Construction Bay, `tech-industrial-energy-efficiency` Industrial Energy Efficiency.
Mining (6): `tech-mining-production` Mining Production Efficiency, `tech-byproduct-recovery` By-product Recovery,
`tech-crust-mining` Crust Mining, `tech-mantle-mining` Mantle Mining, `tech-seabed-mining` Seabed Mining,
`tech-asteroid-mining` Asteroid Mining.
Academy (3): `tech-academy-larger-classes` Larger Academy Classes, `tech-academy-better-instruction` Better Academy
Instruction, `tech-academy-candidate-search` Academy Candidate Search.
Jump points (3, no effect yet, no module): `tech-jumppoint-stabilization` JumpPoint Stabilization,
`tech-jumppoint-stabilization-size-reduction`, `tech-jumppoint-stabilization-time-reduction`.

**Missiles & Kinetic Weapons (8):** `tech-high-explosives`, `tech-high-explosives-warheads`,
`tech-fragmentation-warheads`, `tech-fission-warheads`, `tech-laser-warheads`, `tech-triggers`, `tech-guidance`, and
`tech-early-directed-energy` Directed Energy (lasers and beam fire control, even though Energy Weapons exists).

**Biology & Genetics (7):** `tech-life-sciences` Life Sciences, `tech-life-support-efficiency` Closed-Loop Life Support,
`tech-infra-gravity-range`, `tech-infra-gravity-min-extension`, `tech-infra-gravity-max-extension`,
`tech-infra-pressure-range`, `tech-infra-pressure-max-extension` (the habitat tolerance techs).

**Designs (5 static):** `tech-geo-surveyor` Surface Surveyor, `tech-crust-survey` Crust Survey, `tech-mantle-survey`
Mantle Survey, `tech-seabed-survey` Seabed Survey, `tech-gravitational-surveyor` Gravitational Surveyor. These are
survey techs, and their parents are in Sensors (EM Sensors → Surface Surveyor) and Power & Propulsion (Gravitic Theory →
Gravitational Surveyor). Every runtime design tech (`tech-<designId>`, "<name> Design Research") also goes here.

**Sensors (4):** `tech-electromagnetic-sensors` Electromagnetic Sensors, `tech-antenna-sensitivity`,
`tech-antenna-efficiency`, `tech-antenna-bandwidth`.

**Bureaucracy (1):** `tech-administration-level` Administration Level, `50000 * Pow([Level] + 1, 3)`, so the first level
is 50,000 RP: 10,000 lab-days on one lab at 5 RP/day.

## Gaps and overloads

| problem | evidence | effect |
|---|---|---|
| Three empty categories are still given to scientists | `RandomTechCategory` picks uniformly from all 10 ids | 3 in 10 recruits and colony start scientists get a bonus that can never apply. Another 1 in 10 gets Bureaucracy (one 50,000 RP tech) |
| Power & Propulsion is half the tree | 39 of 82; covers the grid, colony plants, ship drives and warp physics | every starting lab and the player's first scientist are on it, so the only bonus a new player has covers 48% of the techs |
| Mining is hidden inside Construction & Production | 6 mining techs next to factories, academy and jump points; 3 more mining techs are approved | a mining NPC or player cannot specialise in mining; C&P is four unrelated lines |
| Survey techs are in Designs | 5 static techs, with parents in Sensors / P&P | Designs mixes fixed survey techs with runtime design research. That gets worse once the research-cost proposal makes more designs cost RP |
| Jump point stabilization is in C&P | its parent is Gravitational Surveyor (Designs), and it is FTL | misfiled; no effect yet |
| Academy techs are in C&P | they train people | Bureaucracy, the people/admin category, has one tech |
| Directed Energy is in Missiles & Kinetic while Energy Weapons is empty | techs.json:1035 | weapons stay as they are until the damage model rework (`docs/plans/damage-system.md`) |
| No materials/refining or computing category | no tech touches refining output, Space-Crete or computing | an empty category would only add another dead scientist roll. Not proposed |

## Mining work on this branch

From the 29 Nov rework, what is already in the data (techs.json:201–271, installations.json):

| rework item | status |
|---|---|
| 3.1 flatten Mining Production (MaxLevel 8, `(1+L)*500`, `1 + L*0.25`; templates read `TechData`) | in (installations.json:81, 149, 2040, 2130) |
| 3.3A apply at run time | only the layer techs are applied at run time (`ResearchProcessor.cs:144–147` → `MiningHelper.RefreshFactionMiningRates`). Mining Production and By-product Recovery are still baked into the design |
| 3.3B By-product Recovery | in, at `(1+L)*600` (the rework said 800), unlocked by Mining Production level 2 |
| 3.3C Deep Mining | in, split by layer: Crust Mining (Mining Production level 4), Mantle Mining (Mantle Survey), Seabed Mining (Seabed Survey), each +0.05 accessibility per level, up to 5 levels |
| 3.3D per-group efficiency | **not in the data**: no `tech-bulk-ore`, `tech-base-metals` or `tech-strategic-minerals` anywhere |

All six mining techs are in Construction & Production. Mantle and seabed mining are unlocked from survey techs in
Designs.

**The three group techs (approved 9 Dec).** `tech-bulk-ore` (iron, aluminium, silicon, graphite, hydrocarbons, water,
regolith), `tech-base-metals` (copper, nickel, chromium, tungsten, titanium, lithium, cobalt),
`tech-strategic-minerals` (fissionables, rare-earth-elements). Rework 3.3D: MaxLevel 4, `(1 + [Level]) * 600`,
+0.10 × level on the group, stacking with Mining Production.

* **Today** they would go in **Construction & Production**, with the rest of the mining line.
* **With proposal 2** they go in the new **Mining** category.
* The group table and the multiplier need engine work (`MiningHelper` or `MineRates`, GrokBuildBot). That is not part
  of this plan.
* Start: Americas Compact gets Base Metals in place of `tech-mining-production` in its `StartingItems` (its 1.25x),
  Sino-Pacific gets Bulk Ore, Euro Consortium gets Strategic Minerals, and the player gets none. The start-mines plan
  covers the mine sets. The category does not change any of this.

**Space-Crete → Concrete.** No tech unlocks, reads or changes Space-Crete: there is no hit in `techs*.json`. It is
unlocked as cargo through scenario `StartingItems` (early-tech `colonies.json` 262, 525, 714, 902; warp-tech 128, 709,
928, 1155) and the NPC kits (`npc-company-kits.json:1209`). The rename and new recipe have no tech or category
implication. If the material id changes, those lists change too, but that is outside this plan. (Built 2026-12-19 with the id kept: see regolith-byproduct.md, "Concrete".)

## Proposed changes

All data proposals edit basemod only (`techCategories.json`, `techs.json`, `techs-bureaucracy.json`) and keep every
existing category id. Sizes: S = under half a day.

| # | change | reason | size | save impact | balance impact |
|---|---|---|---|---|---|
| 1 | **Fix the bonus rounding.** Apply the lab and scientist percentages to the day's points as a double (e.g. in `DoResearch` on `rawPoints`, with the existing `ResearchPointCarry`), not as `int` modifiers | without it, categories do nothing at funding 1 | S, engine (GrokBuildBot) | none if `PointsPerDay` stays `ModifiableValue<int>` and only the bonus step moves | a matching lab and scientist give +21% (5 → 6.05 RP/day) at every funding level. Today it is +0% at funding 1 and +16–20% above that |
| 2 | **New category `tech-category-mining` "Mining".** Move the 6 mining techs from C&P. The 3 group techs go here when they are added | lets a scientist, lab or NPC company specialise in mining; the line grows to 9 | S, data | old saves keep the old categories. Group techs reaching an old save show a blank category name (see above) | C&P specialists lose 6 techs; mining specialists appear. One more category in the scientist roll |
| 3 | **Survey techs to Sensors.** Move the 5 survey techs from Designs | they are sensor techs, with sensor parents; Designs is left holding only runtime design research, which is what the research-cost proposal needs | S, data | none for old saves | Sensors goes 4 → 9 techs; Designs keeps 0 static techs |
| 4 | **Split Power & Propulsion.** Keep id `tech-category-power-propulsion` with Name "Propulsion" (rockets, nuclear and electric drives, gravitic theory, warp: 23). Add `tech-category-power` "Power & Energy" (the 16 electricity and plant techs) | 48% of the tree in one category | S, data, plus test rows | keeping the id means `GameSetup.cs:377`, the lab default and old saves keep working. An old save shows the old name | the start lab and the player's first scientist cover Propulsion only (26 techs once proposal 5 is in) unless Jon moves the default to Power (question 4) |
| 5 | **Jump point stabilization to Propulsion** (3 techs, from C&P) | FTL, with gravitic parents | S, data | none | none (no effect yet) |
| 6 | **Academy techs to Bureaucracy** (3, from C&P). Optionally rename Bureaucracy's Name to "Administration & Training" (id kept) | they train people; gives Bureaucracy something besides a 50,000 RP tech | S, data | Name change: old saves keep the old name | Bureaucracy becomes a usable roll |
| 7 | **Scientist roll skips unused categories.** `RandomTechCategory` picks only from categories that some tech in `StartingGameData.Techs` uses, plus `tech-category-designs` (filled at run time) | 3 in 10 scientists today get a dead bonus | S, engine (GrokBuildBot) | candidates and scientists already rolled keep their categories. Seeded rolls in new games change, so check `CivilianRecruitmentTests` determinism | every recruit's bonus can apply. Empty categories stay defined, so weapons work later needs no data change |
| 8 | **Optional UI:** the research window filter (`ResearchWindow.cs:52`) and lab specialty combo (`ComponentDesignDisplay.cs:1169`) hide categories with no tech | less clutter | S, UI (Uxie) | none | none |

After 2–6 (85 techs, counting the three group techs):

| category | today | proposed |
|---|---:|---:|
| Propulsion (id `power-propulsion`) | 39 (as P&P) | 26 |
| Power & Energy (new) | – | 16 |
| Mining (new) | – | 9 (6 + 3 group) |
| Sensors | 4 | 9 |
| Missiles & Kinetic Weapons | 8 | 8 |
| Biology & Genetics | 7 | 7 |
| Construction & Production | 18 | 6 |
| Bureaucracy | 1 | 4 |
| Designs | 5 + runtime | runtime only |
| Energy Weapons, Ground Combat, Defensive System | 0 | 0 (kept, not rolled after 7) |

Order: 1 first (without it nothing here changes play), then 2–6 as one data pass, then 7. Data and engine passes are
independent.

Tests that pin categories (Tweaker updates rows on the data pass): `EnergyTechTests.cs:79–86` (thermal, combined cycle,
fission plant, reactor density, conversion, grid, fuel cells → `power`; industrial energy stays C&P),
`MultiFactionEarthBlocDataTests.cs:97` (asteroid mining → `mining`). Unchanged: `NuclearTechTreeTests.cs:75` (electric
thrusters keep `power-propulsion`), `TechTreeFoundationTests.cs:82, 126` (sensors), `CrewLifeSupportTests.cs:192`. No
unlock lists change, so the `TechTreeFoundationTests` parent checks hold.

### Not proposed

* **Renaming or removing any category id**, including merging the three empty weapon/defence categories. It is
  save-safe, but it breaks the hard-coded ids in new games for no gain. Weapons are out of scope until the damage
  rework.
* **Materials/refining, computing or industry categories.** There are no techs for them. Revisit when a refining or
  Concrete tech exists (the mining rework, 3.3E, kept a refining tech out).
* **Per-template design research categories.** See below.

## Designs and the research-cost proposal

`ComponentDesigner.CreateDesign` files every design tech under `tech-category-designs` (line 141). The research-cost
proposal (26af9e8c8) keeps that and makes about 26 templates cost research for new designs (engines, plants, sensors,
surveyors, survey stations, mines). Start and NPC catalog designs stay free (`StartResearched`). So with it:

* Designs becomes "engineering": a Designs lab or scientist speeds up every new complicated design, across all
  families. Proposal 3 makes that the only thing in Designs.
* The proposal's costs are capped at the unlock tech (a typical design is 50–600 RP). That keeps a Designs specialist
  useful but not dominant.
* The alternative is a design tech that takes the category of its template's family (a mine design → Mining, an
  engine → Propulsion). That needs a template field or a lookup in `ComponentDesigner` (M, engine, GrokBuildBot), and
  old saves keep `designs` on their design techs. I recommend not doing it now. Decide after the research-cost
  proposal is settled (question 8).

Nothing here depends on Jon's answers to the research-cost questions, and nothing here changes a cost.

## Questions for Jon

Jon's answers (answer log, 9 Dec 2026), all **incorporated** in the build of 10 Dec:

| # | answer | built |
|---|---|---|
| 1 | Yes, fix the rounding first | incorporated |
| 2 | Yes, Mining with all six mining techs (Asteroid Mining included) and the three group techs | incorporated |
| 3 | Group techs open at Mining Production level 1 | incorporated |
| 4 | Yes, split; Propulsion keeps the id; starting labs and the first scientist stay on Propulsion | incorporated |
| 5 | Yes, the five survey techs to Sensors | incorporated |
| 6 | Jump point stabilization to Propulsion | incorporated |
| 7 | Academy techs to Bureaucracy, renamed "Administration & Training" (id kept) | incorporated |
| 8 | Keep all design research in Designs for now; revisit after the research-cost questions | incorporated (no change) |
| 9 | Roll only categories with techs plus Designs; Administration & Training stays in. Follow-up: weight by the square root of each category's tech count, Designs an average share | incorporated |
| 10 | No new empty categories (taken as confirmed) | incorporated (none added) |
| 11 | Leave the weapon categories until the damage rework | incorporated (no change) |

Bloc start group techs (D8, approved 9 Dec): incorporated.

1. **Bonus rounding.** Fix the integer rounding first (proposal 1), so a matching lab and scientist give a real
   +10% each at funding 1? Today they give nothing there.
2. **Mining category.** Add "Mining" (proposal 2) with the six mining techs and the three group techs? Default:
   yes, Asteroid Mining included.
3. **Group tech parent.** Which tech opens Bulk Ore, Base Metals and Strategic Minerals? Default: Mining Production
   Efficiency level 1 (Industrial Base is the other choice). Their category is Mining with proposal 2, otherwise
   Construction & Production.
4. **Split Power & Propulsion** (proposal 4)? If so, should starting labs and the player's first scientist stay on
   Propulsion (default: yes, no code change), or move to Power & Energy? Early players need plant efficiency as much as
   rockets. Moving them is a lab template default and a `GameSetup.cs:377` change.
5. **Survey techs to Sensors** (proposal 3), leaving Designs for runtime design research only?
6. **Jump point stabilization** to Propulsion (default) or to Sensors, next to the Gravitational Surveyor?
7. **Academy techs to Bureaucracy**, and rename Bureaucracy to "Administration & Training" (Name only)?
8. **Designs under research cost.** Keep all design research in Designs (default), or later give design techs their
   template family's category?
9. **Scientist roll** (proposal 7): only categories that have techs? Should Bureaucracy stay in the roll while it has
   so few techs?
10. **No new materials, computing or industry categories** until techs exist for them. Confirm.
11. **Weapons.** Leave Directed Energy in Missiles & Kinetic, and Energy Weapons, Ground Combat and Defensive System
    empty, until the damage rework. Confirm.

## Not verified

* The bonus rounding is from reading `Modifier`, `ModifiableValue` and `ResearchProcessor`, not from a run.
* Old-save behaviour (blank category name for a newly added tech; no throw at `ResearchProcessor.cs:321`) is from
  reading the load path (`TechUnlockRecheck`, `TechIdMigration`, `Game` `[JsonProperty]`s), not from loading a save.
* `DisplayHelpers.cs:267` reads a `person.Bonuses`. I did not trace whether that is `Scientist.Bonuses` or a snapshot.
* I did not check which `StartingItems` / `StartingResearchable` list each of the four `tech-mining-production` hits in
  the scenario colonies belongs to. The start-mines plan covers that.
* This doc was not linked from `docs/master-plan.md` when written; the build added the link.

## As built (10 Dec 2026)

Branch `ada/research-categories-build-20261210`. Old saves are not migrated (Jon, 10 Dec: no saves to keep); an old
save keeps its own category list, names and tech categories, as described under "How saves hold categories".

**1. Bonus rounding (proposal 1).** `RefreshPointModifiers` no longer adds the lab specialty and scientist
percentages as `Modifier<int>` on `PointsPerDay`. It fills `ResearcherDB.PointBonuses` (shown name → fraction, 0.1 is
+10%; two with the same name compound into one). `DoResearch` multiplies the day's points by
`PointBonusMultiplier()` (the product of 1 + each bonus) as a double, before the power share and the existing
`ResearchPointCarry`. `PointsPerDay` stays `ModifiableValue<int>` with only the funding multiplier (and a flat
`BonusType.Number` scientist bonus, which nothing creates today). A matching lab and scientist give ×1.21 at every
funding level: 5 → 6.05 RP/day at funding 1, 25 → 30.25 at funding 5. The research window's Progress per Day shows the
bonuses as modifiers and the value to two decimals (`GameProjector.ToResearcherView`, `ResearchWindow`). Tests:
`ResearchCategoryBonusTests` (funding 1, 2, 3, 5; a tech in another category gets nothing).

**2. Categories (proposals 2–6), basemod only.** `techCategories.json`: `tech-category-power-propulsion` renamed
"Propulsion" (id kept), new `tech-category-power` "Power & Energy" (the id this plan names in proposal 4), new
`tech-category-mining` "Mining", `tech-category-bureaucracy` renamed "Administration & Training" (id kept). The 16
electricity and plant techs moved to Power & Energy, the 6 mining techs to Mining, the 5 survey techs from Designs to
Sensors, the 3 jump point stabilization techs from C&P to Propulsion, the 3 academy techs from C&P to Administration
& Training. Design research stays in Designs; weapon categories unchanged. Starting labs (the `research-lab` default)
and the player's first scientist (`GameSetup`) stay on `tech-category-power-propulsion`.

Tech count per category (static techs, 88 in all; pinned by `ResearchCategoryRollTests`):

| category | id | techs |
|---|---|---:|
| Propulsion | `power-propulsion` | 27 |
| Power & Energy | `power` | 16 |
| Mining | `mining` | 9 |
| Sensors | `sensors` | 9 |
| Construction & Production | `construction-production` | 8 |
| Missiles & Kinetic Weapons | `missiles-kinetic-weapons` | 8 |
| Biology & Genetics | `biology-genetics` | 7 |
| Administration & Training | `bureaucracy` | 4 |
| Designs | `designs` | 0 static, plus runtime design research |
| Energy Weapons, Ground Combat, Defensive System | | 0 (defined, not rolled, not listed) |

The plan's table said 26 / 6 because the data had three techs this plan did not list: Jump Drive (Propulsion), Spice
Harvesting and Composite Materials (both left in C&P; see question 2 below).

**3. Mineral group techs.** `techs.json`: `tech-bulk-ore` "Bulk Ore", `tech-base-metals` "Base Metals",
`tech-strategic-minerals` "Strategic Minerals", all Mining, MaxLevel 4, `(1 + [Level]) * 600`, DataFormula
`1 + [Level] * 0.1`, unlocked by Mining Production Efficiency level 1. The mineral table is in code,
`MiningHelper.MineralGroups` (a mineral blueprint has no group field):

| tech | minerals |
|---|---|
| Bulk Ore | iron, aluminium, silicon, graphite, hydrocarbons, water, regolith |
| Base Metals | copper, nickel, chromium, tungsten, titanium, lithium, cobalt |
| Strategic Minerals | fissionables, rare-earth-elements |

Every id matches a basemod mineral (checked by `MineralGroupTechTests`); no mismatch. `MiningHelper.GroupMultipliers`
turns the faction's researched levels into a per-mineral multiplier, and `CalculateActualMiningRates` multiplies each
colony mine rate by it, after accessibility and with Mining Production already in the design's base rate (so the two
multiply). `ResearchProcessor` refreshes the faction's mine rates when a group tech levels up, as it does for the layer
techs, so existing mines change at once.

Bloc starts (StartingItems, warp-tech-start and early-tech): Americas Compact `tech-base-metals` in place of
`tech-mining-production`; Sino-Pacific Coalition `tech-bulk-ore`; Euro Consortium `tech-strategic-minerals`; the player
none. Start mine sets unchanged. In early-tech, AMC also gets `tech-mining-production` in StartingResearchable, as SPC
and ECN already have (in warp-tech it opens from Industrial Base, which every bloc has researched). Earth's iron at
start rates (seed 12345678) goes from 3,431,000 to 2,940,805 a year (`MultiFactionEarthPhase4Tests`).

**4. Scientist roll (proposal 7 and the weighting).** `CommanderFactory.TechCategoryRollWeights(game)` lists, in
ordinal id order, every defined category named by at least one tech in `StartingGameData.Techs` (runtime design techs
are not there), weight = √(tech count), plus `tech-category-designs` with weight = the arithmetic mean of the other
listed categories' weights. `RandomTechCategory` draws one `NextDouble() × total` over that list (deterministic for a
seeded `Random`; one draw, as before). If no category qualifies it falls back to the old uniform pick. Weights now:

| category | weight | share |
|---|---:|---:|
| Propulsion | √27 = 5.196 | 18.1% |
| Power & Energy | 4.000 | 13.9% |
| Designs | mean = 3.187 | 11.1% |
| Mining | 3.000 | 10.5% |
| Sensors | 3.000 | 10.5% |
| Construction & Production | 2.828 | 9.9% |
| Missiles & Kinetic Weapons | 2.828 | 9.9% |
| Biology & Genetics | 2.646 | 9.2% |
| Administration & Training | 2.000 | 7.0% |

No existing determinism test pinned a rolled category, so none changed (`CivilianRecruitmentTests` passes as is).

**5. UI (proposal 8).** `GameProjector.ProjectResearch` lists only the `TechCategoryRollWeights` categories, so the
research window filter hides the empty weapon categories. The lab specialty combo
(`ComponentDesignDisplay.GuiHintTechCategorySelection`) uses the same list; a minimal edit to that file, which
the playtest-fixes branch also touches.

## Open questions from the build

Defaults taken without asking; each is built as described and easy to change.

1. **Power & Energy id.** Built as `tech-category-power` (the id in this plan's proposal 4), not
   `tech-category-power-energy`. Keep?
2. **Three techs this plan did not list.** Spice Harvesting and Composite Materials stay in Construction & Production;
   Jump Drive stays in Propulsion. Should Spice Harvesting go to Mining?
3. **Group techs stack multiplicatively** with Mining Production: rate × (1 + 0.25 MP) × (1 + 0.1 group), not
   1 + 0.25 MP + 0.1 group. Right reading of "stacking with Mining Production"?
4. **Where group techs apply.** Colony mines only (`CalculateActualMiningRates`), including a mineral that comes as a
   by-product (iron from a titanium mine gets Bulk Ore). Not asteroid miners (the layer techs do not touch them either),
   and charter sizing (`FactionSpawner.EstimateKitOutputPerDay`) does not include them, so a kit for a group mineral is
   sized about 10% low. Extend to either?
5. **AMC's start output falls.** Base Metals 1 replaces Mining Production 1, so its iron and aluminium mines go from
   1.25× to 1×, and copper from 1.25× to 1.1×. That is the approved swap; confirm it is the intended size of cut.
6. **Factions that open every tech** (`UnlockAll` then one level each: Luna Concord, Ceres Depot and any blueprint
   faction without `TechFromStartingItems`) now get all three group techs at level 1, +10% on those minerals, as
   they already get Mining Production 1. Intended?
7. **AMC in early-tech** gets Mining Production in StartingResearchable so it is open at once, like SPC and ECN. Keep,
   or make AMC research Industrial Base first?
8. **Designs' weight** is the mean of the other rolled categories' √counts (3.187, 11.1%). Mean of √counts was taken
   over "√ of the mean count" (√(88/8) = 3.317) or the median. Keep?
9. **Counts come from the whole data**, not what a faction can see: hidden techs (Spice Harvesting) count, and so
   does every scenario's data the same way.
10. **The scenario lab design is still named "Power & Propulsion Lab"** (warp-tech `componentDesigns.json`), but it
    specialises in Propulsion only. Rename to "Propulsion Lab"?
11. **Research window shows decimals** now (Progress per Day 6.05). Round to whole points instead?
12. **Scientist percentage bonuses compound** with the lab (1.1 × 1.1 = 1.21, the +21% in proposal 1) rather than add
    (1.20).
13. **The housed `Scientist.Bonuses` (1.1)** of colony start scientists is still not read by `ResearchProcessor`;
    only a seated commander's `BonusesDB` counts. Unchanged by this build.
