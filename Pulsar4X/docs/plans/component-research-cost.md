# Component design research cost (backlog item 27)

Date: 7 Dec 2026. Status: **built 10 Dec 2026** with the defaults for all ten questions, plus carbon fibre tanks
(Jon, 10 Dec 2026: "do your defaults on the research cost changes"). See [As built](#as-built) at the end. No
engine change was needed.

Jon, 6 Dec 2026: "many components don't require research for a new design that should. I think very basic things
shouldn't but complicated things should." Fuel tanks (item 25) follow what is decided here.

## Today

**How it works.** Every `ComponentTemplate` has a `Formulas.ResearchCost` string. `ComponentDesigner` (GameEngine/Engine/Components/ComponentDesigner.cs)
builds a `ChainedExpression` from it in the constructor (line 47). `SetResearchCost()` evaluates it into
`ComponentDesign.ResearchCostValue` (a long) on every `EvalAll()`. The language is the usual template one: `[Mass]`,
`PropertyValue('X')`, `TechData('id')`, `Pow`, `Min`, `Max`, `if()` and so on.

There is no default. The constructor reads `componentSD.Formulas["ResearchCost"]` with the dictionary indexer, so a
template without the key throws `KeyNotFoundException` when a designer opens. It does not default to 0. All 62
templates have the key.

**Creating a design.** `ComponentDesigner.CreateDesign(faction)` (line 134) always makes a one-level tech named
`tech-<designId>`, "<name> Design Research". Its category is `tech-category-designs`, its
`CostFormula = ResearchCostValue.ToString()` and its `Unlocks` is the design id. The tech goes into
`faction.Data.Techs`. Then (line 251):

* if `ResearchCostValue == 0 || ComponentDesigner.StartResearched`, the tech is set to MaxLevel and the design goes
  into `IndustryDesigns` and `CargoGoods`, so it can be built straight away;
* otherwise the design goes into `LockedCargoGoods`. When the tech completes, `ResearchProcessor` (line 135,
  `RegisterConstructableDesign`) moves it into `IndustryDesigns`.

Every design goes into `InternalComponentDesigns` either way. The ship designer lists all of them
(`ShipDesignWindow.AllShipComponents` reads `FactionInfoDB.ComponentDesigns`), including designs that are not yet
researched. A player's new design comes in through `CommandTranslator.TranslateCreateComponentDesign` →
`DesignerInputs.Build` → `CreateDesign`. `StartResearched` is false there, so a non-zero cost has to be researched.
`Tech.ResearchCost` is an `int` (the long value is passed through a string).

**How starting designs stay pre-researched.** `ComponentDesigner.StartResearched` is an internal static flag. It is
set to true around every start-time design creation:

* `ColonyFactory.CreateFromBlueprint` (lines 63–79), for each id in the colony's `ComponentDesigns`;
* `FactionFactory` (lines 284–301), for each id in a blueprint faction's `ComponentDesigns`;
* `NpcCatalogDesigns.GrantForTemplate` (lines 117–125). When an AutoHires NPC (not the player) unlocks a template, it
  receives every catalog `ComponentDesign` of that template, already researched.

There is no other runtime design creation in GameEngine (`new ComponentDesigner(` appears only in
`ComponentDesignFromJson` and `DesignerInputs`). Every start and NPC catalog design is therefore free whatever the
template formula says. A new `ResearchCost` changes only new designs that a player creates in play.

**Who is affected.** Every scenario takes its designs from `warp-tech-start/designs/componentDesigns.json`
(114 designs). Early-tech and Testing both `RequiredScenarios` WarpTechStart.

| scenario | colonies / factions with `ComponentDesigns` |
|---|---|
| Early Tech Start (Default Earth Start, `colony-early-earth`) | early-earth 69, AMC 32, SPC 29, ECN 29; plus 4 early designs in `early-tech/componentDesigns.json` |
| Warp Tech Start | earth 86, luna-concord 29, mars-outpost 2, ceres-depot 11, AMC 32, SPC 29, ECN 29; factions strata-survey 16, lode-mining 16 |
| Testing | earth 9 (from `testing/componentDesigns.json`) |

No scenario defines a component template. All 62 are in `basemod/TemplateFiles`. armor.json holds `Armor`
entries, not templates.

**Counts.** 62 templates: 37 at `0`, 25 non-zero. The zeros are almost all planetary installations, including the
mines, power plants and survey stations, so these are what Jon means by "don't require research". The non-zero ones
are mostly ship parts. Their scale is far from the techs: a new 8,400 kg rocket is 12,054 RP against Chemical
Rocketry's 500, while a new Surface Surveyor at speed 1 costs 1 RP.

**Tech RP for comparison.** `Tech.TechCostFormula` is evaluated at the current level, so the first level of
`(1 + [Level]) * 500` costs 500. Typical first levels: 500. Cheap ones: 100 (engine min/max power, fuel consumption),
200 (battery capacity), 100 (Surface Surveyor level 1, `Pow(1+[Level],2)*100`). The research lab template gives
5 RP/day (`Research Points`, `ResearchProcessor` runs daily) before bonuses. Both player Earth starts have one lab,
so 500 RP is about 100 lab-days. (`docs/design/balance.md` says 10 points/day and two labs, which looks stale.)

Unlock costs for the templates classed complicated below:

| template | unlocked by | RP (level 1) |
|---|---|---|
| conventional-engine, passive-sensor, solarArray, thermal-plant, oxidiser-turbine, solar-farm, dedicated-mine | start items (family techs: Chemical Rocketry, EM Sensors, Electrical Engineering, Industrial Base) | 500 |
| steam-turbine-reactor, rtg, scntr-engine | `tech-early-nuclear-power` | 2,000 |
| fuel-cell | `tech-fuel-cells` | 1,500 |
| ion-engine | `tech-ion-engine` (after Electric Thrusters 2,000) | 4,000 |
| plasma-engine | `tech-plasma-engine` | 6,000 |
| alcubierre-warp-drive | `tech-early-warp-drive` (after Spacetime Metric Theory 8,500) | 5,000 |
| fission-plant | `tech-fission-power-plant` | 3,000 |
| geo-surveyor | `tech-geo-surveyor` (opened by EM Sensors 500) | 100 |
| crust-surveyor, crust-survey-station | `tech-crust-survey` | 500 |
| gravitational-surveyor | `tech-gravitational-surveyor` | 500 |
| mantle-survey-station, mantle-mine | `tech-mantle-survey` | 2,500 |
| seabed-survey-station, seabed-mine | `tech-seabed-survey` | 500 |
| asteroid-miner | `tech-asteroid-mining` | 500 |
| reactor | nothing (no tech unlock, no start list) | — |
| automine | warp start item only | — |

Size limits from tech data: conventional engine mass 100 to 8,400 at level 0 (`tech-conventional-engine-min/max-size`),
reaching 50 to 10,400; SCNTR minimum 1,500; warp minimum mass `250 - 20 * level`; Surface Surveyor speed
`10 * Max(0.3, level)` (3 at level 0, 50 at level 5); crust station speed up to `20 *` that; mantle and seabed station
speed `10 * level`.

## Classification rules

* **Basic** (`ResearchCost` 0): storage and holds (cargo, fuel, ordnance racks, warehouses, passengers), crew
  quarters, bridge, armour, infrastructure, batteries, and the core colony industry buildings (factory, refinery,
  shipyard, farm, lab, construction office, logistics, spaceport, launch complex, academy, admin). Their designs only
  pick a size or a level. What they can do comes from tech data and from the tech that unlocks the template.
* **Complicated** (research scaled by size and key stat): engines, warp drive, ship reactors and generators,
  planetary power plants (including solar), sensors, ship surveyors, survey stations, mines and miners.
* **Complicated-deferred**: weapons and ordnance (`weapons.json`, `beam-fire-control`, and the three missile parts in
  `ordnance.json`). Their formula waits for the damage model rework (`docs/plans/damage-system.md`). No numbers here.

## The formula

One shape for every complicated template. Only the stat and three constants change:

    Min(CAP, BASE * Pow(STAT / REF, 0.5))

* `STAT`: the one player-set input that makes the design bigger or better. For engines, reactors and generators that
  is `[Mass]`; thrust and power are linear in mass for these templates. For the others it is output, area, speed,
  antenna or engine power.
* `REF`: the template default, or the common starting size.
* `BASE`: the cost at REF. It is 10% of the RP of the tech that unlocks the template, or of the family's level-1 tech
  when it is a start item, but never below 50.
* `CAP`: the RP of that unlock tech, so no design costs more than unlocking its template.
* Square root: four times the stat costs twice the research. A small design is cheap, and the template's full range
  (often 100x) spans about 10x in cost before the cap.

Every function used already appears in basemod formulas (`Min`, `Pow`, `[Mass]`, `PropertyValue`). Each table below
gives examples at small / medium (REF) / large values of STAT. Where a value matches a scenario design, the design
is named.

### Engines (STAT `[Mass]`, kg)

| template | formula | small | medium | large |
|---|---|---|---|---|
| conventional-engine | `Min(500, 50 * Pow([Mass] / 250, 0.5))` | 100 kg: 31 | 250: 50 (470 start: 68) | 8,400 start: 289; 10,400: 322 |
| scntr-engine | `Min(2000, 200 * Pow([Mass] / 2000, 0.5))` | 1,500: 173 (1,800 start: 189) | 2,000: 200 | 8,400: 409 |
| ion-engine | `Min(4000, 400 * Pow([Mass] / 1000, 0.5))` | 100: 126 | 1,000: 400 | 10,000: 1,264 |
| plasma-engine | `Min(6000, 600 * Pow([Mass] / 2000, 0.5))` | 400: 268 | 2,000: 600 | 20,000: 1,897 |

Today's costs are 125, 1,866 and 12,054 for a 250, 2,000 and 8,400 kg rocket, and a 20,000 kg plasma drive is
39,905. Those are far above the unlock techs and are cut. A small ion drive goes up (40 → 126).

### Warp (STAT `PropertyValue('Engine Power')` = `Efficiency vs Power * [Mass] * 1000`)

| template | formula | small | medium | large |
|---|---|---|---|---|
| alcubierre-warp-drive | `Min(5000, 500 * Pow(PropertyValue('Engine Power') / 2500000, 0.5))` | 250 kg, EvP 1: 158 (500 kg start: 223) | 2,500 kg: 500 (2,000 start: 447) | 25,000 kg EvP 1: 1,581; at max EvP 11.5: 5,000 (cap) |

Engine power is used rather than mass because `Efficiency vs Power` is the other lever the design has. Today:
`[Mass] * Pow([Mass]/2500, 0.3)` gives 1,870 at 2,000 kg and 49,881 at 25,000 kg. There is no jump drive template.
The jump-point techs exist, but nothing in the data is a component.

### Ship power (STAT `[Mass]`, or `PropertyValue('Area')` for the solar array)

| template | formula | small | medium | large |
|---|---|---|---|---|
| steam-turbine-reactor | `Min(2000, 200 * Pow([Mass] / 2000, 0.5))` | 2,000 start: 200 | 7,000 start: 374 | 50,000: 1,000; 500,000: 2,000 (cap) |
| rtg | `Min(2000, 200 * Pow([Mass] / 1000, 0.5))` | 25: 31 | 1,000: 200 | 25,000: 1,000 |
| reactor | `Min(2000, 200 * Pow([Mass] / 1500, 0.5))` | 1,000: 163 | 1,500: 200 | 25,000: 816 |
| fuel-cell | `Min(1500, 150 * Pow([Mass] / 250, 0.5))` | 50: 67 | 250: 150 | 20,000: 1,341 |
| solarArray | `Min(500, 50 * Pow(PropertyValue('Area') / 100, 0.5))` | 1 m²: 5 | 100 start: 50 | 10,000: 500 |

Today a 500,000 kg Testing reactor is 1,310,152 RP and a 2,000 kg one is 1,000.

### Planetary power (STAT is output in MW: `PropertyValue('Output')` for thermal, `PropertyValue('Size')` for methalox and fission, `PropertyValue('Area')` m² for the solar farm)

All three fuelled plants use REF 75 MW, so the research per MW is the same before the BASE difference.

| template | formula | small | medium | large |
|---|---|---|---|---|
| thermal-plant | `Min(500, 50 * Pow(PropertyValue('Output') / 75, 0.5))` | 7 (early start): 15 | 75 start: 50 | 2,000: 258 |
| oxidiser-turbine | `Min(500, 50 * Pow(PropertyValue('Size') / 75, 0.5))` | 1: 5; 5 (default): 12 | 75: 50 | 500: 129 |
| fission-plant | `Min(3000, 300 * Pow(PropertyValue('Size') / 75, 0.5))` | 2 start: 48 | 75 start: 300 | 2,000: 1,549 |
| solar-farm | `Min(500, 50 * Pow(PropertyValue('Area') / 100000, 0.5))` | 1,000 m²: 5 | 100,000: 50 | 10,000,000: 500 |

All four are 0 today.

### Sensors (STAT `PropertyValue('Antenna Size')`)

| template | formula | small | medium | large |
|---|---|---|---|---|
| passive-sensor | `Min(500, 50 * Pow(PropertyValue('Antenna Size') / 5.5, 0.5))` | 1: 21 | 5.5 start: 50 | 50: 150; 5,000 start: 500 (cap) |

Today the formula is `[Mass] * 2` with `Mass = 90 + 0.01 * Antenna²`, which gives 180 / 180 / 230 / 500,180.

### Ship survey (STAT `PropertyValue('Survey Speed')`)

| template | formula | small | medium | large |
|---|---|---|---|---|
| geo-surveyor | `Min(500, 50 * Pow(PropertyValue('Survey Speed') / 1, 0.5))` | 1 start: 50 | 3 (early Mk0): 86 | 10: 158; 50: 353 |
| crust-surveyor | `Min(500, 100 * Pow(PropertyValue('Survey Speed') / 1, 0.5))` | 1 start: 100 | 3 (early): 173 | 10: 316; 50: 500 (cap) |
| gravitational-surveyor | `Min(500, 50 * Pow(PropertyValue('Survey Speed') / 1, 0.5))` | 1: 50 | 3: 86 | 10 start (template max): 158 |

The crust surveyor keeps "twice the Surface Surveyor's research" (balance.md, 2 Dec scanner note). Today all three are
near free: `speed * Pow(speed, 0.3)` gives 1 / 4 / 19, and double that for crust. The Surface Surveyor's own tech is
only 100 RP at level 1, so CAP uses EM Sensors (500) instead. See question 4.

### Survey stations (STAT `PropertyValue('Survey Speed')`)

| template | formula | small | medium | large |
|---|---|---|---|---|
| crust-survey-station | `Min(500, 50 * Pow(PropertyValue('Survey Speed') / 10, 0.5))` | 2: 22 | 10 start: 50 | 20: 70; 100: 158 |
| mantle-survey-station | `Min(2500, 250 * Pow(PropertyValue('Survey Speed') / 10, 0.5))` | 5: 176 | 10 start: 250 | 30: 433 |
| seabed-survey-station | `Min(500, 50 * Pow(PropertyValue('Survey Speed') / 10, 0.5))` | 5: 35 | 10 start: 50 | 30: 86 |

All three are 0 today.

### Mining (STAT `PropertyValue('Area')` m², `PropertyValue('Size')` for the RoboMiner, `PropertyValue('Mining Rate')` for the asteroid miner)

| template | formula | small | medium | large |
|---|---|---|---|---|
| dedicated-mine | `Min(500, 50 * Pow(PropertyValue('Area') / 1000000, 0.5))` | 10,000: 5; 200,000 start: 22 | 1,000,000 start: 50 | 100,000,000: 500 |
| mantle-mine | `Min(2500, 250 * Pow(PropertyValue('Area') / 1000000, 0.5))` | 10,000: 25 | 1,000,000 start: 250 | 100,000,000: 2,500 |
| seabed-mine | `Min(500, 50 * Pow(PropertyValue('Area') / 1000000, 0.5))` | 10,000: 5 | 1,000,000 start: 50 | 100,000,000: 500 |
| automine | `Min(500, 50 * Pow(PropertyValue('Size') / 5, 0.5))` | 5 start: 50 | 50: 158 | 5,000: 500 (cap) |
| asteroid-miner | `Min(500, 50 * Pow(PropertyValue('Mining Rate') / 100, 0.5))` | 1: 5 | 100 start: 50 | 1,000: 158 |

`Mineral Type` is a design input, so each mineral is a separate design and a separate research project. See question 5.
Today the asteroid miner is `100 * Pow(rate, 0.3)` (100 / 398 / 794), and the rest are 0.

## Every template

Key input is the player-set property: default, then range. `n/a` means basic. `DEFERRED` means weapons and ordnance.

| id | name | file | category | key input | current ResearchCost | class | proposed | S / M / L RP |
|---|---|---|---|---|---|---|---|---|
| passive-sensor | Passive Sensor | electronics | Sensor | Antenna Size 5.5 (1–50,000) | `[Mass] * 2` | complicated | Sensors | 21 / 50 / 500 |
| beam-fire-control | Laser Weapon Turret | electronics | Weapon | Range 20, Tracking Speed 5,000 | `[Mass]` | complicated-deferred | DEFERRED | DEFERRED |
| geo-surveyor | Surface Surveyor | electronics | Science | Survey Speed 1 (1–10×TechData) | `PropertyValue('Survey Speed') * Pow(PropertyValue('Survey Speed') / 1, 0.3)` | complicated | Ship survey | 50 / 86 / 158 |
| crust-surveyor | Crust Surveyor | electronics | Science | Survey Speed 1 | `2 * PropertyValue('Survey Speed') * Pow(…, 0.3)` | complicated | Ship survey | 100 / 173 / 316 |
| gravitational-surveyor | Gravitational Surveyor | electronics | Science | Survey Speed 1 (1–10) | same as geo | complicated | Ship survey | 50 / 86 / 158 |
| reactor | Reactor | energy | Energy Generator | Mass 1,500 (1,000–25,000) | `[Mass] * 0.5 * Pow(PropertyValue('Mass') / 1500, 0.3)` | complicated | Ship power | 163 / 200 / 816 |
| battery-bank | Battery Bank | energy | Energy Storage | Mass 1,500 (1,000–25,000) | `[Mass] * 0.25 * Pow(PropertyValue('Mass') / 1500, 0.3)` | basic | 0 | n/a |
| rtg | RTG | energy | Energy Generator | Mass 1,000 (25–25,000) | `[Mass] * 0.5 * Pow(PropertyValue('Mass') / 1000, 0.3)` | complicated | Ship power | 31 / 200 / 1,000 |
| fuel-cell | Fuel Cell | energy | Energy Generator | Mass 250 (50–20,000) | `[Mass] * 0.5 * Pow(PropertyValue('Mass') / 250, 0.3)` | complicated | Ship power | 67 / 150 / 1,341 |
| steam-turbine-reactor | Steam Turbine Reactor | energy | Energy Generator | Mass 2,000 (2,000–500,000), Output vs Efficiency | `[Mass] * 0.5 * Pow(PropertyValue('Mass') / 2000, 0.3)` | complicated | Ship power | 200 / 374 / 1,000 |
| solarArray | Solar Array | energy | Energy Generator | Area 100 (1–10,000) | `[Mass] * 0.5 * Pow(PropertyValue('Area') / 100, 0.3)` | complicated | Ship power | 5 / 50 / 500 |
| thermal-plant | Thermal Power Plant | energy | Energy Generator | Output 75 MW (1–2,000) | `0` | complicated | Planetary power | 15 / 50 / 258 |
| oxidiser-turbine | Methalox Turbine | energy | Energy Generator | Size 5 MW (1–500) | `0` | complicated | Planetary power | 5 / 50 / 129 |
| fission-plant | Fission Power Plant | energy | Energy Generator | Size 75 MW (1–2,000) | `0` | complicated | Planetary power | 48 / 300 / 1,549 |
| solar-farm | Solar Farm | energy | Energy Generator | Area 100,000 m² (1,000–10,000,000) | `0` | complicated | Planetary power | 5 / 50 / 500 |
| grid-battery | Grid Battery | energy | Energy Storage | Mass 1,000,000 (10,000–10,000,000) | `0` | basic | 0 | n/a |
| conventional-engine | Conventional Rocket Engine | engines | Engine | Mass 250 (TechData 100–8,400), Fuel Type | `[Mass] * 0.5 * Pow(PropertyValue('Mass') / 250, 0.3)` | complicated | Engines | 31 / 50 / 289 |
| scntr-engine | Solid Core Nuclear Thermal Engine | engines | Engine | Mass 2,000 (min-size+1,400 – max-size) | `[Mass] * 0.7 * Pow(PropertyValue('Mass') / 2000, 0.3)` | complicated | Engines | 173 / 200 / 409 |
| alcubierre-warp-drive | Alcubierre Warp Drive | engines | Engine | Mass 2,500 (TechData–25,000), Efficiency vs Power 1 | `[Mass] * 1 * Pow(PropertyValue('Mass') / 2500, 0.3)` | complicated | Warp | 158 / 500 / 1,581 |
| ion-engine | Ion Drive | engines | Engine | Mass 1,000 (100–10,000) | `[Mass] * 0.8 * Pow(PropertyValue('Mass') / 1000, 0.3)` | complicated | Engines | 126 / 400 / 1,264 |
| plasma-engine | Plasma Drive | engines | Engine | Mass 2,000 (400–20,000) | `[Mass] * 1.0 * Pow(PropertyValue('Mass') / 2000, 0.3)` | complicated | Engines | 268 / 600 / 1,897 |
| dedicated-mine | Mine | installations | Facility | Area 1,000,000 (10,000–100,000,000), Mineral Type | `0` | complicated | Mining | 5 / 50 / 500 |
| automine | Prefab RoboMiner | installations | Facility | Size 5 (5–5,000) | `0` | complicated | Mining | 50 / 158 / 500 |
| asteroid-miner | Asteroid Miner | installations | Science | Mining Rate 1 (1–1,000) | `100 * Pow(PropertyValue('Mining Rate') / 1, 0.3)` | complicated | Mining | 5 / 50 / 158 |
| research-lab | Research Lab | installations | Facility | Research Specialty only | `10` | basic | 0 | n/a |
| refinery | Prefab Refinery | installations | Facility | Size 1,000 (1,000–10,000) | `0` | basic | 0 | n/a |
| refinery-site | Refinery | installations | Facility | Size 5,000 (1,000–10,000) | `0` | basic | 0 | n/a |
| factory | Prefab Factory | installations | Facility | Size 200 (200–TechData) | `0` | basic | 0 | n/a |
| factory-site | Factory | installations | Facility | Size 1,000 (1,000–TechData) | `0` | basic | 0 | n/a |
| shipyard | Ship Yard | installations | Facility | Slip Size 85,000, Crew Size 2,000 | `0` | basic | 0 | n/a |
| logistics-office | Prefab Logistics Office | installations | Facility | Logistic Capacity 2 (2–5) | `0` | basic | 0 | n/a |
| logistics-office-site | Logistics Office | installations | Facility | Logistic Capacity 20 (10–80) | `0` | basic | 0 | n/a |
| fuel-tank | Fuel Tank | installations | Fuel Storage | Tank Volume 2,500, Shell Material | `0` | basic | 0 | n/a |
| naval-academy | Naval Academy | installations | Facility | Class Size 2 (1–8+TechData) | `PropertyValue('Class Size') * 0.5` | basic | 0 | n/a |
| planetary-spaceport-crate | Prefab Spaceport | installations | Facility | Cargo Transfer Rate 10 (1–25) | `0` | basic | 0 | n/a |
| infrastructure | Prefab Infrastructure | installations | Infrastructure | gravity / pressure range | `0` | basic | 0 | n/a |
| infrastructure-site | Infrastructure | installations | Infrastructure | gravity / pressure range | `0` | basic | 0 | n/a |
| admin-complex | Administrative Complex | installations | Facility | Office Space 1,000 (10–10,000), Admin Level | `PropertyValue('Office Space') * 0.5 * Pow(PropertyValue('Office Space') / 1000, 0.3)` | basic | 0 | n/a |
| local-construction | Prefab Construction Office | installations | Facility | Level 1 (1–5) | `0` | basic | 0 | n/a |
| local-construction-site | Construction Office | installations | Facility | Level 1 (1–256) | `0` | basic | 0 | n/a |
| ship-construction | Construction Bay | installations | Facility | Size 1 (1–20) | `0` | basic | 0 | n/a |
| launch-complex | Launch Complex | installations | Facility | Max Tonnage 100,000 | `0` | basic | 0 | n/a |
| farm-site | Farm | installations | Facility | Size 5,000 (1,000–10,000) | `0` | basic | 0 | n/a |
| crust-survey-station | Crust Survey Station | installations | Facility | Survey Speed 2 (2–20×TechData) | `0` | complicated | Survey stations | 22 / 50 / 70 |
| mantle-survey-station | Mantle Survey Station | installations | Facility | Survey Speed 10 (5–10×TechData) | `0` | complicated | Survey stations | 176 / 250 / 433 |
| seabed-survey-station | Seabed Survey Station | installations | Facility | Survey Speed 10 (5–10×TechData) | `0` | complicated | Survey stations | 35 / 50 / 86 |
| mantle-mine | Mantle Mine | installations | Facility | Area 1,000,000, Mineral Type | `0` | complicated | Mining | 25 / 250 / 2,500 |
| seabed-mine | Seabed Mine | installations | Facility | Area 1,000,000, Mineral Type | `0` | complicated | Mining | 5 / 50 / 500 |
| missile-payload | Missile Payload | ordnance | Weapon | Payload Type, Explosive Mass, Frag … | `0` | complicated-deferred | DEFERRED | DEFERRED |
| missile-srb | Missile SRB | ordnance | Engine | Engine Mass 5 (1–10) | `[Mass] * 0.5` | complicated-deferred | DEFERRED | DEFERRED |
| missile-electronics-suite | Missile Electronics Suite | ordnance | Sensor | Guidance Type, Antenna Size | `[Mass] * 2` | complicated-deferred | DEFERRED | DEFERRED |
| ordnance-cargo-hold | Ordnance Storage | ordnance | Cargo Hold | Rack Size 50,000 | `0` | basic | 0 | n/a |
| warehouse-facility | Prefab Warehouse | storage | Cargo Hold | Storage Volume 500 | `0` | basic | 0 | n/a |
| warehouse-site | Warehouse | storage | Cargo Hold | Storage Volume 1,000,000 | `0` | basic | 0 | n/a |
| general-cargo-hold | General Cargo Hold | storage | Cargo Hold | Storage Volume 500 (10–10,000) | `0` | basic | 0 | n/a |
| crew-quarters | Crew Quarters | storage | Habitation | Berths 10 (1–1,000) | `0` | basic | 0 | n/a |
| passenger-hold | Passenger Quarters | storage | Cargo Hold | Berths 100 | `0` | basic | 0 | n/a |
| spaceport | Spaceport | storage | Cargo Hold | Launch Pads 4 (1–40), Rated Delta-v 14,000 (1,000–18,000) | `0` | basic | 0 | n/a |
| cargo-Shuttlebay | Cargo Shuttlebay | storage | Cargo Hold | Size 2,000, Rate vs Range | `0` | basic | 0 | n/a |
| ship-command | Ship Bridge | storage | Admin | Console Space 5 (1–20), Command Span | `PropertyValue('Console Space') * 0.5 * Pow(PropertyValue('Console Space') / 5, 0.3)` | basic | 0 | n/a |
| laser-weapon | EMaser Weapon | weapons | Weapon | Power Input, Chamber Volume, … | `[Mass]` | complicated-deferred | DEFERRED | DEFERRED |
| missile-launcher | Missile Launcher | weapons | Weapon | Max Calibre, Max Mass | `[Mass]` | complicated-deferred | DEFERRED | DEFERRED |

Totals: 62 templates, 30 basic, 26 complicated, 6 complicated-deferred.

The five non-zero templates proposed to go to 0, with today's cost at the default (and at the max):

* battery-bank: 375 (14,535)
* admin-complex: 500 (9,976)
* research-lab: 10
* naval-academy: 1 (about 5)
* ship-command: 2 (15)

The six deferred templates keep today's formula until the damage rework.

Grey calls (each is also a question below):

* Batteries are basic: they are storage, like tanks.
* Solar is complicated: it is a power plant and has layers, wiring and tuning to choose ([solar panels](../design/solar-panels.md)).
* The Construction Bay is basic: tech-gated, and only a 1–20 size.
* automine is complicated even though it is a prefab crate: it is a mine.
* The other prefab crates are basic.
* ordnance-cargo-hold is basic: it is a rack (storage), not ordnance.

## Effect on starting designs

They stay pre-researched without any change. Every start, blueprint-faction and NPC-catalog design is created
inside `StartResearched = true`, and `CreateDesign` then ignores `ResearchCostValue`. Nothing in the engine, the
scenarios or the design JSON needs a new flag. No Progex request.

To check when the data is applied:

* `GeoSurveyorCostTests.AssertCosts` pins research to `speed * Pow(speed, 0.3)`. Its research line must follow the
  new survey formula.
* `ResearchedComponentQueueTests` needs geo-surveyor to stay above 0. It does.
* `FuelTankMergeTests` pins fuel-tank `"0"`. It does not change.
* Any test that makes a new mine, plant or station design with `StartResearched` false and then expects it to be
  buildable would now get a locked design. I found none by name, but the full suite should be run.
* Designs already in a save keep their stored `ResearchCostValue`. Only designs created after the change use the
  new formula. I did not find a recompute path, but I did not trace save loading.

## Open questions for Jon

1. **Shape and scale.** Is `Min(CAP, BASE * Pow(stat / REF, 0.5))` right, with BASE = 10% of the unlock tech (at
   least 50) and CAP = the unlock tech? For scale: a new 2,000 kg rocket becomes 141 RP, about 28 lab-days on one lab.
2. **Big cuts to existing ship parts.** Today's ship formulas run far above the techs (an 8,400 kg rocket is 12,054
   RP, a 25,000 kg warp drive 49,881). The proposal brings them to 289 and 1,581. Do you want that, or should big
   designs stay expensive, with CAP lifted to 2–3x the unlock tech?
3. **Basic installations.** Should factory, refinery, shipyard, farm, lab, construction offices, logistics,
   spaceports, launch complex, naval academy and admin complex all be free? Admin complex (500 RP today at default)
   and battery bank (375) are the two real cuts.
4. **Surveyor cap.** The Surface Surveyor's own tech is 100 RP. The proposal caps its designs at EM Sensors' 500,
   so a speed-10 design is 158, above the 100 tech. Is that acceptable, or should the cap be 100?
5. **Mines and per-mineral designs.** Each mineral is its own design and so its own research. The warp start
   already ships 18 crust, 6 mantle and 4 seabed mine designs pre-researched. Do mines stay complicated (crust 50 RP
   at 1 km²), or is the crust mine basic with only mantle and seabed costing?
6. **Grey calls.** Batteries basic and solar (array and farm) complicated? Construction Bay basic? Prefab RoboMiner
   (automine) complicated while the other prefab crates are basic?
7. **Sensor stat.** The proposal scales only on `Antenna Size`. Should `Resolution` count too? It is a 0.1–1,000
   slider, and I could not tell from the data which end is better.
8. **Warp stat.** Is using `Engine Power` (mass × Efficiency vs Power) rather than `[Mass]` right?
9. **Planetary plants.** Should thermal, methalox and fission plants share REF 75 MW, so that a small methalox
   turbine (5 MW, 12 RP) is cheaper than its default today suggests?
10. **Fuel tanks (item 25).** Fuel tanks stay basic at `0`, matching `FuelTankMergeTests`. Confirm.

Not in scope, noted only: the `reactor` template is unlocked by no tech and no start list. There is no jump drive
template. (By the build there was one; see open question 1 from the build.)

**Answers used (10 Dec 2026, Jon: "do your defaults").** 1 yes, the shape and scale as written. 2 yes, the cuts,
CAP stays the unlock tech. 3 yes, all free, battery bank too. 4 cap 500 (EM Sensors). 5 mines stay complicated,
per-mineral designs each cost. 6 batteries basic, solar array and solar farm complicated, Construction Bay basic,
automine complicated, other prefab crates basic. 7 `Antenna Size` only. 8 `Engine Power`. 9 shared REF 75 MW.
10 fuel tanks basic at 0, except carbon fibre (11 below).

11 (Jon, 10 Dec 2026 6:19 PM: "can we make the carbon fibre tanks cost design research without the other simpler
ones costing design research?"). Yes: only a carbon fibre shell costs research.

## As built

10 Dec 2026, branch `ada/research-cost-build-20261210`. Data only (basemod `TemplateFiles`), plus tests. sol-trade
and the other mods are unchanged.

**Formulas.** Every complicated template in the tables above now has exactly the formula in its table. The engine
truncates the result to a whole number (`ChainedExpression.LongResult`), so a proposal example that was rounded up
is one lower in game (a 100 kg rocket is 31, not 32). The basic templates listed as `0` above are `0`: battery-bank,
admin-complex, research-lab, naval-academy and ship-command changed; the rest already were.

| template | before | after |
|---|---|---|
| conventional-engine | `[Mass] * 0.5 * Pow(PropertyValue('Mass') / 250, 0.3)` | `Min(500, 50 * Pow([Mass] / 250, 0.5))` |
| scntr-engine | `[Mass] * 0.7 * Pow(PropertyValue('Mass') / 2000, 0.3)` | `Min(2000, 200 * Pow([Mass] / 2000, 0.5))` |
| ion-engine | `[Mass] * 0.8 * Pow(PropertyValue('Mass') / 1000, 0.3)` | `Min(4000, 400 * Pow([Mass] / 1000, 0.5))` |
| plasma-engine | `[Mass] * 1.0 * Pow(PropertyValue('Mass') / 2000, 0.3)` | `Min(6000, 600 * Pow([Mass] / 2000, 0.5))` |
| alcubierre-warp-drive | `[Mass] * 1 * Pow(PropertyValue('Mass') / 2500, 0.3)` | `Min(5000, 500 * Pow(PropertyValue('Engine Power') / 2500000, 0.5))` |
| reactor | `[Mass] * 0.5 * Pow(PropertyValue('Mass') / 1500, 0.3)` | `Min(2000, 200 * Pow([Mass] / 1500, 0.5))` |
| rtg | `[Mass] * 0.5 * Pow(PropertyValue('Mass') / 1000, 0.3)` | `Min(2000, 200 * Pow([Mass] / 1000, 0.5))` |
| fuel-cell | `[Mass] * 0.5 * Pow(PropertyValue('Mass') / 250, 0.3)` | `Min(1500, 150 * Pow([Mass] / 250, 0.5))` |
| steam-turbine-reactor | `[Mass] * 0.5 * Pow(PropertyValue('Mass') / 2000, 0.3)` | `Min(2000, 200 * Pow([Mass] / 2000, 0.5))` |
| solarArray | `[Mass] * 0.5 * Pow(PropertyValue('Area') / 100, 0.3)` | `Min(500, 50 * Pow(PropertyValue('Area') / 100, 0.5))` |
| thermal-plant | `0` | `Min(500, 50 * Pow(PropertyValue('Output') / 75, 0.5))` |
| oxidiser-turbine | `0` | `Min(500, 50 * Pow(PropertyValue('Size') / 75, 0.5))` |
| fission-plant | `0` | `Min(3000, 300 * Pow(PropertyValue('Size') / 75, 0.5))` |
| solar-farm | `0` | `Min(500, 50 * Pow(PropertyValue('Area') / 100000, 0.5))` |
| passive-sensor | `[Mass] * 2` | `Min(500, 50 * Pow(PropertyValue('Antenna Size') / 5.5, 0.5))` |
| geo-surveyor, gravitational-surveyor | `PropertyValue('Survey Speed') * Pow(PropertyValue('Survey Speed') / 1, 0.3)` | `Min(500, 50 * Pow(PropertyValue('Survey Speed') / 1, 0.5))` |
| crust-surveyor | `2 * PropertyValue('Survey Speed') * Pow(…, 0.3)` | `Min(500, 100 * Pow(PropertyValue('Survey Speed') / 1, 0.5))` |
| crust-survey-station, seabed-survey-station | `0` | `Min(500, 50 * Pow(PropertyValue('Survey Speed') / 10, 0.5))` |
| mantle-survey-station | `0` | `Min(2500, 250 * Pow(PropertyValue('Survey Speed') / 10, 0.5))` |
| dedicated-mine, seabed-mine | `0` | `Min(500, 50 * Pow(PropertyValue('Area') / 1000000, 0.5))` |
| mantle-mine | `0` | `Min(2500, 250 * Pow(PropertyValue('Area') / 1000000, 0.5))` |
| automine | `0` | `Min(500, 50 * Pow(PropertyValue('Size') / 5, 0.5))` |
| asteroid-miner | `100 * Pow(PropertyValue('Mining Rate') / 1, 0.3)` | `Min(500, 50 * Pow(PropertyValue('Mining Rate') / 100, 0.5))` |
| fuel-tank | `0` | `if(PropertyValue('Shell Material') = 'carbon-fibre', Min(1000, 100 * Pow(PropertyValue('Tank Volume') / 2500, 0.5)), 0)` |
| battery-bank | `[Mass] * 0.25 * Pow(PropertyValue('Mass') / 1500, 0.3)` | `0` |
| admin-complex | `PropertyValue('Office Space') * 0.5 * Pow(PropertyValue('Office Space') / 1000, 0.3)` | `0` |
| research-lab | `10` | `0` |
| naval-academy | `PropertyValue('Class Size') * 0.5` | `0` |
| ship-command | `PropertyValue('Console Space') * 0.5 * Pow(PropertyValue('Console Space') / 5, 0.3)` | `0` |

Unchanged: the six deferred weapon and ordnance templates (`beam-fire-control`, `laser-weapon`, `missile-launcher`,
`missile-payload`, `missile-srb`, `missile-electronics-suite`), `jump-drive` and `spice-harvester` (questions 1 and 2
below), and every template that was already `0` and is classed basic.

**Carbon fibre tanks.** The unlock tech is Composite Materials (`tech-composite-materials`, 1,000 RP at level 1), so
BASE 100 and CAP 1,000. STAT is `Tank Volume` (m³), REF the template default 2,500 m³. Volume is used rather than
mass because it is the player's input (a radius input sets it through the link) and the mass already depends on the
shell. A 250 m³ carbon tank is 31 RP, 2,500 m³ is 100, and from 250,000 m³ up it is the 1,000 cap. Stainless,
aluminium and the two legacy shells stay 0.

**Prototypes and start designs (checked).** A player's design comes through `CreateComponentDesignCommand` →
`DesignerInputs.Build` → `CreateDesign` with `StartResearched` false, so a design with a cost above 0 goes into
`LockedCargoGoods`, not `IndustryDesigns`, and its `tech-<id>` starts at level 0 until researched. A 0-cost design
(a stainless tank, a farm) is buildable at once. Start colony, blueprint faction and NPC catalog designs
(`ColonyFactory`, `FactionFactory`, `NpcCatalogDesigns.GrantForTemplate`) are all created inside
`StartResearched = true` and stay researched. No other runtime design creation exists in GameEngine (NPCs never
create designs of their own), so the engine and NPCs need no change. Old saves keep their stored costs; Jon is not
keeping saves.

**Tests.** New `ComponentResearchCostTests`: the proposal's small / medium / large examples for every complicated
template (with a check that the input was not clamped), 0 for a set of basic templates, the fuel tank per shell, the
player prototype path through `CommandTranslator`, and warp-start designs staying researched with a cost above 0.
Changed: `GeoSurveyorCostTests` (research line follows `Min(500, 50 * sqrt(speed))`), `FuelTankMergeTests` (the
template formula is now the carbon fibre `if`; every non-carbon tank there still asserts 0),
`ResearchedComponentQueueTests` (the test lab gives 100 RP a day, so one day still finishes a 50 RP Surface Surveyor
design), and `ApiComponentDesignTests` (the paused build-list test creates a farm, not a mine, because a new mine
design is now a prototype).

## Open questions from the build

1. **Jump drive.** A `jump-drive` template now exists (engines.json; the proposal said there was none). It keeps
   today's `[Mass] * 1 * Pow(PropertyValue('Mass') / 1000, 0.3)`, so a default 1,000 kg drive is 1,000 RP and a
   50,000 kg one about 162,000. Should it get the shape too, and from which unlock tech?
2. **Spice harvester.** `spice-harvester` (installations.json, an Arrakis mine) is not in the proposal and stays `0`. This facility was removed on 2027-01-01.
   Mines are complicated, so should it cost like `dedicated-mine` (`Min(500, 50 * Pow(PropertyValue('Area') /
   1000000, 0.5))`)? Left alone because it is Arrakis content.
3. **Asteroid miner REF.** REF is the proposal's 100, the warp-start design's rate, but the template default is 1, so
   a new design at the default costs 5 RP. Keep REF 100?
4. **Station sliders.** At tech level 0 the crust survey station slider runs 2 to 6, below its REF of 10, so a new
   station design costs at most 38 RP until the survey tech rises. The start stations at 10 are pre-researched. Fine?
5. **Rounding.** Costs are truncated, so a few proposal examples are 1 lower (31 not 32). Leave as is?
