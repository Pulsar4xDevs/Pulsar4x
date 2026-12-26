# Balance

Philosophy for costs, recipes, and time. Written 2026-10-25. This is not a plan. Do not retune data or redesign a system because this file exists. Read it when the task is costs, recipes, industry time, mining, fuel supply, research costs, or blueprint numbers.

Repo markdown wins. If a number here disagrees with the JSON, trust the JSON and fix this file.

## The rule

Physical ratios, game clock.

Kilograms, composition, density, exhaust velocity, thrust, and fuel flow come from the world and stay in a real ballpark. How long a job takes at the keyboard is a game choice. A real factory's tons per hour is not the target. A real bill of materials is.

The ladder below is in colony calendar days. `IndustryProcessor` currently spends points once a day. If that tick changes, scale the budgets so the calendar stays. A Merlin is still one day.

Three rules when a number is actually being set:

1. Mass is kilograms. Minerals and processed materials are 1 kg per unit, and mineral `VolumePerUnit` is 1/density. A structural recipe's resource coefficients sum to about 1. A refine recipe states a yield.
2. Difficulty is a tier. Build points are `mass_kg * tier`. Proposed tiers, not applied: 0.01 bulk structure, 0.1 ordinary machines, 1 engines and precision parts, 10 enrichment and electronics, 100 a project. A new blueprint picks a tier. It does not invent a `BuildPointCost` formula.
3. Facilities are sized against stock Earth: one factory, one refinery, one mine, one yard. A new part is "a Merlin", "a freighter", or "a second factory".

Fitting stays a shorter job than manufacturing. Hull assembly is `mass * 0.1` in `ShipDesign.Recalculate`. A mount or refit part is `max(1, MassPerUnit / 100000)`.

## Propulsion stays

Newtonian engines are the less-fluid part. A balance pass fixes mining, refining, and construction so they can feed these numbers. It does not slow an engine down so a refinery can keep up.

Changing exhaust velocity, burn rate, engine mass, or the thrust equation is a propulsion change. Call it out. Do not fold it into a recipe tweak.

The model lives in `GameData/basemod/TemplateFiles/engines.json` and `GameEngine/Movement/NewtonMove/NewtonionThrustAtb.cs`. Thrust in newtons is exhaust velocity times fuel kg/s. Delta-v is Tsiolkovsky (`NewtonThrustAbilityDB`, `OrbitMath`).

Stock conventional engine, level-0 techs:

- Exhaust velocity is the fuel's, from `materials.json`: RP-1 3510, methalox 3615, hydrolox 4462, NTP 7000 m/s. `tech-conventional-engine-exhaust-velocity` adds `level * 100`.
- Fuel burn is `mass_kg * 0.3` kg/s, times `tech-conventional-engine-fuel-consumption` (`1 - level * 0.01`), and exhaust velocity is divided by the same factor: the thrust stays and each kg of fuel gives more of it. Level 0 is the full burn. The SRB and Missile Liquid Engine do the same, and shuttle range divides by it too. The Spaceport's vehicles use it as exhaust velocity: a higher top Rated Delta-v, smaller pads, and a longer tail past the rated delta-v.
- A Spaceport launch carries the design's Payload Class (50 t by default) at its Rated Delta-v, by the rocket equation up to twice that below it and down to 1 kg above it (`TransferBay`). The heaviest ship a pad launches is the same curve at Earth's climb, never under the class, 220 t at most. Ship shuttlebays, ordnance racks and the Prefab Spaceport keep a flat rate out to their range.
- Solid-core NTR burn is `mass_kg * 0.017` kg/s. Fuel is NTP.
- Volume is `max(1, mass / 150)` for a conventional engine.
- The Merlin design (`default-design-merlin`) is 470 kg on RP-1. That is 141 kg/s and about 495 kN. The fuel flow is the real-engine neighborhood. Leave it.

The warp drives' speed stays with engine power over ship mass. Since the two-tier warp change (24 Dec 2026) the Alcubierre drive is `mass * 25000` at efficiency 1 and the Superluminal drive `mass * 175000` times its wall-density tech. Their electrical budget is below. Do not retune creation, sustain, or the stock reactor to chase a different recharge without saying so.

## The rest can change

Simulation code is fluid when a different shape plays better. Say so in the session. Open examples:

- The industry tick. One day is a choice, not a law. The calendar ladder is the constraint.
- Reactors. The generic reactor no longer bills its lifetime fuel as a construction cost. `EnergyGenProcessor` still subtracts `LocalFuel` and does not stop when that counter is empty, and it does not draw cargo. A cargo tank, a real burnup, or a different lifetime model are still open. The Lifetime description says seconds. Default 8760 is one year if it is read as hours. RTG and steam-turbine fuel stay part of the machine's mass. The stock steam plant is the 15 kW warp reactor below, not the generic 50 kW/kg design.
- Build points as integers per day, and mine rates stored as `long`. A fractional rate becomes 0 in `MineResourcesAtbDB`.
- Two research clocks. A tech blueprint unlocks templates. `ComponentDesigner` also prices a specific design from `ResearchCost`. Either clock can be reshaped.
- Electricity as a refined cargo in `materials.json`. Power is already a flow on reactors, RTGs, and solar arrays.

## Component volume

Component `Volume` is m³ (ship layout, cargo holds, missile bodies and bay fit all read it as m³). Solid parts are mass over a bulk density (2026-12-12 normalization, `ComponentVolumeNormalizationTests`):

- Kinetics 2500, batteries 2896.6, missile parts 1500 (missile electronics 600), fuel cell and laser 1000 kg/m³.
- Point defence, CIWS and missile launcher 600; reactors and power plants 400; RTG, warp and jump drives 250 kg/m³.
- Sensors, fire control and surveyors 300; asteroid miner 500; crates and site buildings 300 kg/m³.
- Conventional engines stay `max(1, mass / 150)`; ion, plasma and NTR keep their own figures.
- Hollow parts are their space: cargo, fuel and ordnance holds are their capacity; crew quarters, bridge and construction bay `mass * 0.1`; passenger hold `mass * 0.1` too, with mass `200 * Berths^0.85` (four fifths of crew quarters' `250 * Berths^0.85`: about 100 kg and 10 m³ a berth at 100 berths; its passenger store stays 0.065 m³ a person, and each passenger aboard draws life support like a crew member); a submunition bay `Bay Capacity / 500`; solar array `Area * 0.02`.

## Cargo drop pods

Packing cargo in drop pods uses up Drop Pod Parts (`drop-pod-parts`, a Factory good, 1 kg a unit): 1 kg of parts for 1 kg of pod shell. The shell, as a share of the cargo's mass, depends on the destination. The numbers are in `Pulsar4X.Api/DropPodPacking.cs`, and `DropPods.ShellShare` picks them for a trip.

- A world with air: `0.10 + 0.025 * log10(1 atm / pressure)`, never under 0.10. Earth 10%, 0.006 atm (the real Mars) about 16%. The game's Mars has 0.87 atm in its data, so it comes out just over 10% (12% after rounding). Composite Materials multiplies it by 0.8.
- An airless world: the rocket equation, `1.10 * exp(dv / ve) - 1`, over the climb from the surface (`SurfaceLaunch.LaunchDv_mps`), with a 10% frame. `ve` is 2900 m/s (Isp about 296 s) plus the Rocket Engine Exhaust Velocity tech, divided by the Fuel Consumption tech, as for the engines. Before techs Ceres takes about 26% and Luna about 108%: more pod than cargo.
- No destination named (Create Transfer, a load to wait aboard), or a world drop pods cannot land on: as for thick air. The share is fixed when the goods are packed, and the packs can still be dropped anywhere drop pods can.
- A pack is 50 kg of goods and its shell is whole kg, so shares round up in steps of 2%.
- Prefab facilities and colonists use no parts and keep the mass they had.
- Dropped pods become scrap in the receiving colony's store, kept over capacity if need be, with the mix Drop Pod Parts are made of (`DropPods.ScrapShells`). In air the whole shell counts, up to 17.5% of the cargo (the heaviest shell made for air). On an airless world only the 10% frame is left, because the rest was propellant.
- No scrap from prefab drop pods (they become part of the facility), from colonists' pods (no parts or mass of their own), or from packs carried down by shuttle, to a Spaceport or not (they were not dropped).

## Clock ladder

Targets for stock Earth, one of each starting building. Applied 2026-10-25 except the rows that already matched. `BalanceBaselineTests` pins the numbers that changed.

| Job | Target | Now |
|---|---|---|
| Merlin, materials on hand | 1 day | about 1 day (470 points, factory 500/day). Engines were not retuned. |
| Fuel for 1 minute of that Merlin | 1 refinery-day | one batch. RP-1, methalox, and hydrolox are 500 points, 4,250 kg hydrocarbons in, 8,500 kg out. Yield stays 2. Exhaust velocities are unchanged. |
| Ore for that engine, from the mine | a few days | the dedicated mine is 22,500 kg/day of its one mineral before accessibility (starting iron, aluminium and copper mines are a 1/5-area starter design, 4,500 kg/day at mining-production level 0, 5,625 at AMC's start level 1), plus 25% of that for each by-product (nickel: copper and cobalt; titanium: iron; rare earths: fissionables). The old general mine (4,500 kg/day of all 15) is gone. A size-5 robo-miner is 500 kg/day. `tech-mining-production` multiplies both by `1 + level * 0.25` (read by the templates with `TechData`, fixed into the design when it is made): 8 levels, 1.0× to 3.0×, 500 / 1,500 / 3,000 / 5,000 / 7,500 / 10,500 / 14,000 / 18,000 cumulative RP (100 to 3,600 days of one 5 RP lab). A design made earlier keeps its rate. Two techs open from it: By-product Recovery (level 2; 5 levels, `1 + level * 0.2` on each by-product fraction, 25% to the 50% cap; 600 / 1,800 / 3,600 / 6,000 / 9,000 RP) and Crust Mining (level 4; 5 levels, +0.05 accessibility on crust / surface deposits each; 1,000 / 3,000 / 6,000 / 10,000 / 15,000 RP). Both are staged until the engine reads them: see [mining-tech-engine-spec](../plans/mining-tech-engine-spec.md). |
| Freighter hull, parts already built | a couple of weeks | about 20 days (`mass * 0.1` / 200 assembly points) |
| A tech step | a week to a month | 25 days for a 500-point step with both labs |
| A second factory | a season | 90 days. Size is kilograms, same as the refinery. Default 5,000 kg, 500 points/day, build `Size * 9`, iron 3,750 kg. |
| A new slip | about a year | 400 days. Yard mass stays `slip * 8` (800,000 kg). Build is `mass * 0.25` (200,000 points) on the factory's 500 installation points/day. |
| Naval Academy, factory then install | a season | 90 factory days plus one mount day. Mass 90,000 kg, build `mass * 0.5` (45,000 points). |
| Mount a crate that already exists | about a day | already about that. Yard refit stays 5 points/day. |

A facility is manufactured once. `BuildPointCost` is that cost, paid by the factory. When the completion checkbox queues construction, the follow-up is `max(1, mass_kg / 100000)` installation points, including a planet-only design. The recipe is not spent again. Queuing that design from the Construction tab, with no factory job, still pays `BuildPointCost` and the recipe, because that tab is the build. Earth's Construction Office design is level 5, 25 points a day. A job already copied onto a queue keeps its old cost.

Earth's RP-1 stock is 50 million kg, about 100 hours of one Merlin. One refinery replaces about one minute of that burn per day. A homeworld deposit is at least accessibility 0.5, so a poor bulk deposit is about half the table.

`tech-crust-survey` (Crust Survey) is the ship survey tier for crust (surface) minerals, including asteroids. It is one level, cost `(1 + [Level]) * 500` (500 RP), unlocked by Geological Surveyor level 2. `Unlocks` is keyed by the tech's level after increment (Level 0 is the first level, so key 2 fires when Geological Surveyor reaches 2). It unlocks the separate Crust Surveyor ship component (see the scanner note below); it does not upgrade Surface Surveyors already fitted. Warp Earth starts (player and the three blocs) begin with it researched, as do the four Warp blueprint factions (Ceres Depot, Lode Mining, Luna Concord, Strata Survey), so those start fleets keep surveying minerals. Early-tech Earth starts (player and the three blocs) only open it in `StartingResearchable` (unlocked, level 0): the early start stays blank, and `IsResearchable` only requires the tech to be in `Techs` with Level < MaxLevel, so it is directly researchable for 500 RP even though Geological Surveyor stays locked. Ceres Depot, Luna Concord, Lode Mining and Strata Survey are removed from the early scenario. Crust Survey level 1 unlocks the Crust Survey Station and opens Mantle Survey and Seabed Survey (siblings, 3 levels each, data `[Level]`; costs since the 2 Dec 2026 scanner change are in the scanner note below). Each of those two unlocks its own colony survey station at level 1 (`mantle-survey-station`, `seabed-survey-station`); the Crust Survey Station is unlocked by Crust Survey itself. All three are Facility templates (installation-construction) with one property, Survey Speed in survey points per day, carried to the engine by `Pulsar4X.GeoSurveys.GroundSurveyAtb(layer, speed)`. Speed max: crust `20 * TechData('tech-geo-surveyor')` (twice the ship Geological Surveyor, whose speed is also points per day in practice), mantle `10 * TechData('tech-mantle-survey')`, seabed `10 * TechData('tech-seabed-survey')`. Seabed costs 3P and mantle 4P survey points (Luna P=250: 750 and 1,000), so a speed-10 station takes 75 and 100 days and a level-3 speed-30 station 25 and 33 days. The early start stays blank and neither tech is in `StartingResearchable`; warp Earth starts get the Crust Survey Station and can research Mantle and Seabed Survey (level 0), and the four warp blueprint factions get all three (the blueprint level-1 raise). Following the tree, Geological Surveyor costs 100 then 400 RP to reach level 2; Crust Survey is another 500, 1,000 RP after Electromagnetic Sensors.

Survey scanners (2 Dec 2026). A ship's survey tier comes from the scanners it carries, not from tech. The `geo-surveyor` template is now the Surface Surveyor (tier 1: the Surface survey that a colony needs, plus the large, easy-to-reach crust deposits). `crust-surveyor` is a separate ship component unlocked by `tech-crust-survey`: tier 2, it does the Surface and then the Crust survey. It is the Surface Surveyor with 1.5x the mass and twice the credit and research cost. `GeoSurveyAtb` carries `Tier` (second `AtbConstrArgs` argument), `GeoSurveyAbilityDB` keeps `Speed` plus `CrustSpeed`, and `GeoSurveyLevels.ShipSurveyTier(ship)` (a fleet takes the best of its ships) replaces the old faction-wide tier. `GeoSurveyLevels.FactionSurveyTierCap` still reports whether the faction can field a Crust Surveyor, for the UI and for colony survey stations (stations still reach Crust once the tech is known). There is no new deposit layer: layers stay Crust, Mantle and Seabed, one crust mine (`dedicated-mine`) mines only deposits the faction can see, and Surface vs Crust is just which crust deposits each survey reveals. L1 is shown as "Surface" (it was "Recon"); the tech and component ids keep their old names.

Seabed is the early, cheap deep survey and mantle the later, dear one. Both are still 3 levels and both are unlocked by Crust Survey. Tech `CostFormula`: seabed `(1 + [Level]) * 500` (500 / 1,000 / 1,500 RP, 3,000 cumulative), mantle `(1 + [Level]) * 2500` (2,500 / 5,000 / 7,500, 15,000 cumulative). Station per survey point of speed: seabed mass 6,000 kg, crew `12 * (speed / 10)^0.7`, credits `150 * (speed / 10)^1.1`, power `180 * (speed / 10)^0.85` kW; mantle mass 15,000 kg, crew 30, credits 360, power 450 kW (the old seabed numbers). Survey points per body: seabed 3P, mantle 4P (was the other way round).

Layer mines (`mantle-mine`, `seabed-mine`, unlocked at level 1 of Mantle Survey and Seabed Survey) are copies of `dedicated-mine` with the layer passed to the atb as a second argument (`'mantle'` or `'seabed'`; `dedicated-mine` stays crust). The Mineral Type list holds only minerals with a `LayerAbundance` above zero for that layer (regolith has none, so neither mine can dig it; water has Mantle 0.3 and Seabed 0, so only the Mantle Mine lists it, and its crew stays the crust water rate of 0.0001). Mantle Mine: base rate 0.6x (13,500 kg/day at 1 km² and level 0), power 0.1 kWh/kg of nominal output (twice the crust mine's 0.05), mass, volume and credits 2x, crew as the crust mine. Seabed Mine: rate 1.0x, power 0.075 kWh/kg (1.5x), mass, volume and credits 3x, crew as the crust mine; BuildPointCost follows mass, so it is 2x and 3x as well. The resource mix is the crust mine's. `tech-mantle-mining` and `tech-seabed-mining` mirror Crust Mining (5 levels, `(1 + [Level]) * 1000`: 1,000 / 3,000 / 6,000 / 10,000 / 15,000 RP, data `[Level] * 0.05`, accessibility on that layer only). They unlock from level 1 of Mantle Survey and Seabed Survey, are not in the early start or in `StartingResearchable`, and (like every tech the blueprint factions hold) start at level 1 for the four warp blueprint factions. Balance: on Earth a mantle mine at its first tech digs 7% (iron) to 30% (nickel) of a crust mine's rate for 2x the cost, so it never beats a rich crust; it pays once the crust deposit is mined down (its accessibility falls toward 0.1 below half the original amount) and it works 3x the reserves.


## Warp electrical budget

Two-tier warp, 24 Dec 2026 (approved proposal `warp-speed-power-proposal-20261224`). `BalanceBaselineTests` pins the level-0 designs. Batteries, the steam reactor and the Newtonian engines were not changed.

| Piece | Alcubierre (Tier 1) | Superluminal (Tier 2, `ftl-warp-drive`) |
|---|---|---|
| Engine power | `EvP * mass * 25000` | `EvP * mass * 175000 * wall density` (`1 + 0.2 L`) |
| Bubble creation, kJ | `power * 0.04 * creation tech` (`0.88^L`). A 2 t drive at EvP 1 is 2 GJ, the stock pair of 2 t batteries. | `power * 0.0008 * field efficiency` (`0.85^L`) |
| Bubble sustain, kW | `power * 6e-7 * sustain tech` (`0.88^L`). The same 2 t drive is 30 kW. | `power * 8e-8 * field efficiency` |
| Gravitational coupling | `0.0001 * coupling tech` | 0 (no climb) |
| Bleed, collapse | shared techs: bleed `0.7 + 0.03 L`, collapse `0.05 L` | shared |

Per unit of speed the drive mass is small; the battery that opens the bubble is the limiter, then the reactor that holds it. Tier 1 stays below light speed by its energy curve (about 0.3 c with the whole hull in drive, battery and fusion plant). Tier 2 passes c and is built from Casimir Lattice (zero-g industry); it draws nothing per bubble. The Fusion Reactor (`fusion-reactor`, 0.15 kW/kg at 10 t and level 0, fuel built in) is the late plant.

Warp Tech Start begins with creation and sustain at level 2, bleed and coupling at level 1, battery capacity and engine max power at level 2 (Earth and the three blocs). The stock drives are sized to what each hull's batteries open, at EvP 4: the 880 kg drive on the Courier and Colony Ship, four 330 kg drives on the Gunship, Dropship, Surveyor, Miner and Tanker, four 250 kg drives on the Freighter, Crust Surveyor and Prospector (these also fly for Luna Concord and the companies, whose techs are all level 1). Reactors hold sustain plus life support with 10% to spare, and the start fuel loads are trimmed so every stock warp ship climbs out of 1 AU at 100 km/s or more (`StockWarpSpeedTests`).

`EnergyGenProcessor` adds `(generation − demand) * seconds` to the store. A backwards timestamp only moves the mark. Warp still raises the demand for one second, so the creation cost is paid once as a lump. Matched sustain does not drain the bank and does not refill it.

Warp still spends no fuel, so the cruise length stays open. Stopping still spends methalox. That range was left alone.

## Where the numbers live

Data, under `GameData/basemod/`:

- `TemplateFiles/materials.json` — refine recipes. `IndustryPointCosts` is the batch. `OutputAmount` is kg out. `ResourceCosts` is kg in. One completion adds `OutputAmount` (`ProcessedMaterial`).
- `TemplateFiles/minerals.json` — 1 kg per unit. Abundance by body class.
- `TemplateFiles/industryTypes.json` — labels only (`refining`, `component-construction`, `installation-construction`, `ordnance-construction`, `ship-assembly`). Rates are not here.
- `TemplateFiles/installations.json` — mine, automine, refinery, factory, shipyard, research lab. Daily points are property formulas.
- `TemplateFiles/engines.json` — propulsion, and the Alcubierre electrical coefficients. Leave the newtonian formulas. Creation and sustain are the warp budget above.
- `TemplateFiles/energy.json` — reactor, battery, RTG, steam turbine, solar. The stock steam plant is 15 kW. The generic reactor's fuel-as-construction removal stays. Its 50 kW/kg operating stat was left alone.
- `TemplateFiles/storage.json`, `weapons.json`, `electronics.json`, `armor.json`, `ordnance.json` — other templates.
- `TemplateFiles/techs.json`, `techs-bureaucracy.json`, `techCategories.json` — research. `Unlocks` is sparse. There is no gate tech: each scenario colony lists its researched techs in `StartingItems` and the techs it opens (unlocked, level 0) in `StartingResearchable`.
- `GameData/scenarios/warp-tech-start/designs/componentDesigns.json` and `shipDesigns.json` — stock designs (Merlin, factory, mine, yard), loaded by the Warp Tech Start scenario.
- `GameData/scenarios/warp-tech-start/colonies.json` — starting installations and cargo. Earth's minerals stay in `GameData/systems/sol/earth.json` (`randomHW`).
- `Industry.mmd` — hand-drawn chain. Stale. Trust the JSON.

Code:

- `GameEngine/Industry/IndustryProcessor.cs` — once a day, first run at three hours. `IndustryTools.ConstructStuff`.
- `GameEngine/Industry/IndustryJob.cs` — points and recipe copied off the design.
- `GameEngine/Industry/MineResourcesProcessor.cs`, `MineResourcesAtbDB.cs`, `MiningHelper.cs` — daily mine. Accessibility multiplies the rate, then `Convert.ToInt64` rounds. Under 0.5 becomes 0.
- `GameEngine/Industry/LocalConstructionProcessor.cs` — mount and assemble. Separate from the factory line.
- `GameEngine/Engine/Components/ComponentDesign.cs` — a checked factory completion of a planet-only design queues the mount cost. The Construction tab still pays `BuildPointCost`.
- `GameEngine/Ships/ShipDesign.cs` — hull points are `mass * 0.1`.
- `GameEngine/Engine/Components/ComponentDesigner.cs` — evaluates `BuildPointCost`, `ResearchCost`, and `ResourceCost`.
- `GameEngine/Movement/NewtonMove/NewtonionThrustAtb.cs` — thrust and delta-v.
- `GameEngine/Energy/EnergyGenProcessor.cs` — store change is kilowatts times seconds. Warp's one-second creation spike depends on the backwards timestamp only moving the mark.
- `GameEngine/Tech/Tech.cs` — `CostFormula` sees the current `Level`. A formula `(1 + [Level]) * 500` costs 500 at level 0.

Behavior of construction, refit, and the yard is in [industry-overview.md](industry-overview.md) and the code. That file is not this one. Costs and time stay here.

UI, for a later readout. Do not build until asked:

- `Pulsar4X.Client.Host/Designer/ComponentsWindow.cs` and `ComponentDesignDisplay.cs` — credit, research, industry points, resource table. No "days on Earth".
- `Pulsar4X.Client.Host/DevTools/BlueprintsWindow.cs` — one blueprint, key and value.
- `Pulsar4X.Client.Host/ModFileEditing/` — JSON editors (`ComponentBluprintUI`, `ProcessedMaterialsUI`, `TechBlueprintUI`).

The useful readout is days on Earth's factory, refinery, or yard, plus kilograms of each ore after walking refine recipes, plus the three reference rows (Merlin, freighter, this factory). A generated chain replaces `Industry.mmd`. A tech tree waits until `Unlocks` has edges.

## Still off, after the 2026-10-25 pass

Not a work order.

- The tier table is not applied to every template. Cargo-hold and warehouse mass stay as they are. Changing them changes stock ship mass and delta-v.
- NTP: 101 kg in, 100 kg out, 100 points. About 500 kg/day on the default refinery, under the chemical fuels.
- Fissile fuel: 110 kg in, 1 kg out, 10 points, `WealthCost` 1000. About 50 kg/day. The yield shape (enrichment discards mass) can stay. The batch size is a clock decision.
- Stainless steel: 88 iron + 11 chromium + 1 hydrocarbons → 100 kg, 20 points. About 2,500 kg/day. This shape is a fine alloy.
- Plastic: 1 kg in, 2 kg out, 5 points. Electronics: 6 kg in, 5 kg out, 100 points, on the refining line.
- Chemical fuel still invents oxidizer mass at yield 2. The batch size is the clock fix. A real oxygen or water input is a later recipe.
- `MineResourcesAtbDB` still casts the rate to `long`. The default mine and robo-miner are whole kilograms, so the cast keeps them. A fraction still becomes 0.
- Shipyard rates stay `crew * 0.01` component, `crew * 0.02` assembly, `crew * 0.0005` refit. `IndustryAtb` casts to int, so a small crew refit truncates to 0.
- A dedicated mine lists its main mineral at one rate and any by-products at a quarter of it. Accessibility scales each. Homeworlds floor at 0.5, so a rare mineral on Earth is not rare.
- Warehouse design: 1,000,000 m³. Mass is 1.5% of volume (15,000 kg). Build cost is `mass * 4.5`.
- Research lab: 10 points/day, mass 100,000 kg, build `mass / 2`, operating cost 10,000. Earth has two. Antenna Bandwidth has 95 levels. The step at level 94 costs 47,500 points, about 2,400 days with both labs. That is a slider.
- Generic reactor: power is 50 kW per kg. Fuel kg/s is `power * 1e-7`, about ten thousand times a real fission burn. Construction no longer pays that load. The operating stat was left alone.

## When a session does touch this

1. Read this file. Do not re-walk the JSON unless a figure here is in doubt.
2. Leave `engines.json` and `NewtonionThrustAtb` alone unless the task is the propulsion model.
3. Prefer a data change that hits the ladder over a new cost system. Rework the processor, the tick, or the reactor when that plays better. Keep the calendar.
4. A new blueprint picks a tier and a reference row.
5. The days-on-Earth column, the generated chain, and the tech tree are not started.
