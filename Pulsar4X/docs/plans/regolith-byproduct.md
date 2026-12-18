# Regolith as a mining by-product

Status: decisions 1–11 built 2026-12-09 (see "As built" and "Open questions from the build"). Decisions 12–16 (water supply) are parked and folded into a future water redesign; do not build them from this plan.

Jon's decisions of 7 Dec 2026:
- Remove the Regolith Mine.
- Regolith becomes a by-product of the other mines.
- A refining job takes Regolith and returns small amounts of other minerals.
- Nothing may flood. Every by-product needs a sink or a cap: Regolith, and Earth's water too.

## As built (2026-12-09)

Jon's answers 1–11 (9 Dec 2026) are incorporated: S1, A2, delete the kit, M1, R2 0.25, power counts, 7% sifting split by the crust, the refinery line, C2 discard, C3 auto-sift above IndustryMax, and free water following the water IndustryMax. The sections below "Current stock flows" describe the game before this build and are kept for the reasoning.

**Answers 1–3: the Regolith Mine is retired.**
- Removed from basemod: `default-design-regolith-mine` (`scenarios/warp-tech-start/designs/componentDesigns.json`, which early-tech shares), every start colony's `ComponentDesigns` list (both `colonies.json`), the `"Regolith"` entry in the dedicated-mine Mineral Type DataDict (`installations.json`), and the `npc-kit-mining-regolith` kit (both `npc-company-kits.json`). The `earlytech-crust-extend` playthrough script no longer builds one.
- Saves: `ObsoleteDesigns.RetiredDesignIds` and `ObsoleteDesigns.AfterLoad`, called from `Game.Rehydrate`, mark that design obsolete in every faction that has it (a missing design is fine). The daily obsolete sweep deletes it once nothing uses it. Built mines keep mining. Faction designs are saved with the game (`FactionInfoDB.InternalComponentDesigns`), not rebuilt from data on load.
- RoboMiner: unchanged, it still mines regolith (A2). Its runtime focus setting is separate work and was not built here.

**Answers 4–6: regolith as a data by-product.**
- `minerals.json`: `"regolith": 0.25` in the `ByProducts` of iron, aluminium, copper, titanium, lithium, chromium, fissionables, silicon, graphite, tungsten, nickel and rare-earth-elements. Not on hydrocarbons, cobalt, water, spice or regolith itself.
- No engine change: `MineRates.Dict`/`Factor` fold it into a new design's rates and power draw, and By-product Recovery scales it with the other by-products. A mine only digs it from a regolith deposit in its own layer (crust only).

**Answers 7–8: Regolith Sifting.**
- `materials.json`: ProcessedMaterial `regolith-sifting`: 1,000 regolith, 25 IP, 50 kWh, industry type `refining`, `OutputAmount` 0, `SiftReturnFraction` 0.07. Unlocked from the start in both scenarios (`StartingItems`, next to `space-crete`).
- `GameEngine/Industry/Sifting.cs`: a finished batch returns floor(1,000 × 0.07) = 70 kg, split by amount × accessibility over the crust deposits of the colony's body that the faction knows, leaving out the input, water and spice (largest-remainder rounding, so the total is exact). Deposits are not depleted. `ProcessedMaterialBlueprint.SiftReturnFraction`; `ProcessedMaterial.OnConstructionComplete` calls `Sifting.AddReturns`.
- `IndustryTools.ConstructStuff`: a sifting job with nothing to return waits (`Sifting.NoDeposits`) and takes no regolith.
- `CargoMath.AddCargoByUnit`: when the whole amount fits it is stored whole (a float rounding stored 3 kg as 2).

**Answer 9: C2, never stop mining.** `MineResourcesProcessor` mines each mine's main products first (`MainProducts`: a mineral at a mine design's top rate). A by-product depletes its full minable amount; what the store cannot take is thrown away.

**Answer 10: C3, auto-sift.** `Sifting.QueueAboveIndustryMax`, run by `IndustryProcessor` after `RecycleAboveIndustryMax`: stock − (what sifting jobs still need) − IndustryMax, in whole batches, goes onto the warehouse's own tagged sifting job (`StockRuleCargoId`) or a new one on the fastest refining line. `StockRules.HasIndustryMax` lets regolith (and water) carry an IndustryMax; `GameProjector` reports it as `IsRecyclable`.

**Answer 11 (interim): water.** `ColonyNeeds.LocalWaterCap`: Earth's free water stops at the colony's water IndustryMax when a rule sets one, else at `LocalWaterStock` 30,000.

Tests: `RetiredDesignTests`, `DedicatedMineTests`, `LayerMiningTests`, `RegolithSiftingTests`, `EarthWaterTests`, plus the power and rate tests the 0.25 by-product moves (`MineRateDictTests`, `MiningTechCurveTests`, `MineDesignerDropdownTests`, `ColonyPowerTests`, `FacilityIdleStateTests`, `EarlyTechPowerSizingTests`, `MultiFactionEarthPhase4Tests`).

## Concrete (built 2026-12-19)

Jon's decision of 9 Dec 2026: "Space-Crete: rename to 'Concrete'; new recipe regolith + water + power at the refinery, no silicon."

- `materials.json`: the good shows as **Concrete** (Name and Description). The id stays `space-crete`, so installation costs, scenario `StartingItems`, NPC kits, tests and saves keep working unchanged.
- Recipe: **95 regolith + 5 water = 100 Concrete**, industry type `refining`. Silicon, aluminium and iron are gone. Unchanged: 25 IP, 50 kWh (`EnergyCost`), `FuelEnergyCost` 30, `MassPerUnit` 1, `VolumePerUnit` 0.000417, `PartMatUniqueID` `concrete`.
- Defaults: 95/5 keeps the old 5 water per 100 and keeps input mass equal to output mass. Starting stocks unchanged (no colony starts with Concrete).
- Effect: Concrete is now the main regolith sink (9.5 t regolith per 10 t, where Space-Crete took 7 t). A dedicated mine's 10 t of Concrete no longer needs 1 t silicon, 1 t aluminium and 0.5 t iron, which eases the EarlyTech silicon loop (agent-notes "Silicon is a second loop").
- Shown name updated in the `earlytech-crust-extend` (stock rule item) and `earlytech-market-charter` playthrough scripts, and in docs that describe the current game.
- Tests: `ConcreteTests` (name, recipe, made from regolith and water on an EarlyTech Earth refinery, the name resolves for scripts); `EmbodiedEnergyTests` hand value updated.

## Current stock flows

### Regolith

Data:
- `basemod/TemplateFiles/minerals.json`, `regolith`: MassPerUnit 1 kg, VolumePerUnit 0.0004 m³ (2.5 t per m³), ExtractionEnergy 0.02.
- Abundance: Terrestrial 0.9, Moon 0.8, Asteroid 0.8, DwarfPlanet 0.7, IceGiant 0.3, Comet 0.2.
- LayerAbundance Mantle 0, Seabed 0, so regolith is crust only.

Sources today:
- Dedicated mine with Mineral Type "Regolith". The `installations.json` dedicated-mine template lists it in its Mineral Type DataDict. The design is `default-design-regolith-mine` (`scenarios/warp-tech-start/designs/componentDesigns.json`; early-tech uses the same file).
- The Prefab RoboMiner (automine). Its `MiningAmountDict` includes regolith (`installations.json`).
- The NPC kit `npc-kit-mining-regolith` (early-tech and warp-tech `npc-company-kits.json`). It installs `default-design-regolith-mine` when unmet regolith demand charters a company.
- Market buys.
- No by-product source exists today. The only `ByProducts` in minerals.json are:
  - titanium gives iron .25;
  - nickel gives copper .25 and cobalt .25;
  - rare-earth-elements gives fissionables .25.

No colony starts with a built Regolith Mine. The design only appears in the start colonies' `ComponentDesigns` lists:
- early-tech `colonies.json` lines 312, 585, 768, 959;
- warp-tech `colonies.json` lines 198, 448, 781, 997, 1221.

EarlyTech Earth starts with no regolith in stock.

Sinks today:
- Space-Crete only (`materials.json`): 70 regolith + 10 silicon + 10 aluminium + 5 iron + 5 water make 100 Space-Crete, for 25 IP and 50 kWh, on the refining line.
  - Space-Crete is made on demand (construction and mine costs: a dedicated mine needs 0.20 × Mass = 10 t Space-Crete per km²).
  - A full Earth refinery, about 501 points/day, could burn about 1,400 kg regolith/day. In practice it burns only what queued Space-Crete needs.
- The market, when the colony sells above its Stock Max.

The only physical cap is the store being full. Mining then stops for every general-storage mineral, not just regolith (`AddCargoByUnit` returns what fits).

### Water

Sources:
- Ice mines. No cap apart from storage.
- Earth "local water" (`ColonyNeeds.LocalWaterDays`): 10,000 kg/day until the stock reaches 30,000 (`LocalWaterPerDay`, `LocalWaterStock`). This only applies to a habitable ocean world that is SelfSupplied, so Earth's water is **already capped** at 30,000.
- Market buys. The `marketMin` playthrough step now sets Earth to 35,000.

Sinks:
- Farms (`ColonyNeeds.FarmDays`): 1 kg water per kg food, capped by FoodCap.
- Space-Crete: 5 per 100.
- Off-world people: 1 kg/person/day, with a 180-day hold.
- Earth's people draw none (SelfSupplied).
- The market above Stock Max.

Stock Max is a sale threshold, not a cap.

## 1. Removing the Regolith Mine

Data (basemod only; sol-trade unchanged):
- `installations.json`: drop `"Regolith": "'regolith'"` from the dedicated-mine Mineral Type DataDict. The template id stays the same, so no `FormerIds` are needed.
- `componentDesigns.json`: delete `default-design-regolith-mine`.
- early-tech and warp-tech `colonies.json`: drop it from every `ComponentDesigns` list.
- `npc-company-kits.json`, `npc-kit-mining-regolith`: delete the kit. Unmet regolith demand would then charter a general mining kit, which yields regolith as a by-product. Alternatively, leave that demand unmet and let refining stay the sink.
- RoboMiner: keep regolith in its `MiningAmountDict` (option A2 below) or remove it (A1).

Saves that already have one:
- **S1 (recommended): keep, and let it die out.** A built mine carries its own baked `MineResourcesAtbDB`, so it keeps mining. On load, mark the design obsolete through the existing `ObsoleteDesigns` toggle, so it cannot be rebuilt. Item 32's daily sweep then deletes the design once no colony has one installed, stored, queued or crated. This adds no migration code. A load hook only marks it obsolete. Whether a save's faction design list is rebuilt from data on load is still to check; if it is, the hook must accept a missing design.
- **S2: convert on load.** Swap each installed regolith mine for the starter iron mine design of the same area, through a `TechIdMigration`-style id map. This is more code, and it changes saved colonies.
- **S3: refund on load.** Remove each installed regolith mine and refund its Space-Crete and parts into the colony store. This is the most player-visible option.

Tests to update:
- `DedicatedMineTests` (lines 35 and 50 list `regolith-mine`).
- `EmbodiedEnergyTests` and `MultiFactionEarthPhase4Tests:332` if they name the design.

## 2. Regolith as a by-product of the other mines

### Mechanism

- **M1, data `ByProducts` (recommended).** Add `"regolith": r` to each crust mineral's `ByProducts` in minerals.json (iron, aluminium, copper, silicon, titanium, ...).
  - No engine change: `MineRates.Dict` already folds by-products into the design's `MineResourcesAtbDB`.
  - The By-product Recovery tech scales it with the others (25% up to 50% today). That tech's numbers are shared, so regolith scales too.
  - Power draw counts it, since `MineRateFactor` includes by-products.
  - It is baked at design time, so existing mine designs get regolith only when they are redesigned (or on a reload that rebuilds designs).
  - It needs a regolith deposit in the same crust layer. Regolith is crust-only, so seabed and mantle mines give none.
- **M2, engine tailings rule.** `MineResourcesProcessor` adds `r × mined mass` of regolith from any crust mine, needing no regolith deposit and no By-product Recovery.
  - It is simpler for players.
  - It is new engine code, and it bypasses deposit depletion.

### Ratio options

The ratio is kg of regolith per kg of the main mineral, before By-product Recovery.

Two reference cases:
- EarlyTech Earth: 3 starter mines (iron, aluminium, copper), 4,500 kg/day nominal each, 13,500 kg/day in total.
- A new 1 km² dedicated mine at early tech: 22,500 kg/day.

| Option | r | Earth start, kg/day | 1 km² mine, kg/day | Volume/day (Earth) |
|---|---|---|---|---|
| R1 | 0.10 | 1,350 | 2,250 | 0.54 m³ |
| R2 | 0.25 | 3,375 | 5,625 | 1.35 m³ |
| R3 | 0.50 | 6,750 | 11,250 | 2.7 m³ |

These figures are nominal. Infrastructure, power, staff and output factor scale them down.

With M1, R2 matches the existing 0.25 by-products. Full By-product Recovery would double each row.

Power draw:
- R2 adds about 25% to each mine's power draw.
- R3 adds about 50%. This is a Tweaker flag: either accept it, or keep regolith out of `MineRateFactor`, which needs an engine change.

## 3. A Regolith refining job

Shape:
- A refining-line recipe with one input and several outputs, modelled on Recycling's `RecycleJob.Returns`. This is the existing multi-output precedent.
- The job takes a batch of regolith and adds each return to the store when the batch completes.
- Space-Crete stays as a second sink.

Facility:
- The existing refinery line (industry type `refining`, the line that makes Space-Crete). Power and workers are that facility's own; no new facility.
- Alternative: a dedicated "Regolith Sifter" refining installation with its own small power draw and staff. That needs new data and a new design, and it is not recommended for a first pass.

Batch: 1,000 kg regolith.

| Option | Returns per 1,000 kg | Total | IP / batch | kWh / batch |
|---|---|---|---|---|
| F1 | silicon 12, iron 8, aluminium 7, titanium 3 | 30 kg (3%) | 10 | 20 |
| F2 | silicon 28, iron 18, aluminium 16, titanium 5, copper 3 | 70 kg (7%) | 25 | 50 |
| F3 | silicon 40, iron 25, aluminium 20, titanium 10, copper 5 | 100 kg (10%) | 50 | 100 |

The rest (970, 930 or 900 kg) is tailings and is gone. The job itself is the sink.

Rates on Earth's start refinery (about 501 points/day, energy budget about 3,000 kWh/day):

| Option | Regolith refined | Minerals returned | Power use |
|---|---|---|---|
| F1 | ~50 t/day | 1,500 kg/day | 1,000 kWh/day |
| F2 | ~20 t/day | 1,400 kg/day | 1,000 kWh/day |
| F3 | ~10 t/day | 1,000 kg/day | 1,000 kWh/day |

Every option out-refines R1 to R3. The risk is the other way round: F1 is cheap enough to become a mineral source in its own right, if regolith can be bought. F2 is the middle ground.

## 4. Flooding: a sink or cap for every by-product

How fast a store fills:
- A 2,000 m³ prefab store holds about 5,000 t of regolith (if nothing else is stored).
  - At R1 from one 1 km² mine (2,250 kg/day) it fills in about 6 years.
  - At R3 (11,250 kg/day) it fills in about 15 months.
- When the store fills, **all** general-storage mining stops. That is the real flood risk, mostly off-world.
- Earth's 1,000,000 m³ warehouse holds about 2.5 Mt, so Earth floods slowly. Even so, regolith crowds out other goods long before that.

Options (they can be combined):
- **C1, the by-product stops at a cap.** In `MineResourcesProcessor`, a by-product is not mined while its stock is at or above the cap. The main mineral keeps mining. Cap options:
  - (a) the colony's Stock Max for that good, else a default;
  - (b) a fixed default of 50 t, 200 t or 1,000 t;
  - (c) N days of output (30, 90 or 180).

  This is certain and cheap. Regolith simply stops appearing.
- **C2, discard above the cap.** The same test, but the by-product is mined and thrown away, so power is still spent. This adds nothing over C1 except "realism".
- **C3, auto-refine above a threshold.** When regolith is above the colony's IndustryMax (the Recycle bound), queue the refining job from §3, as `StockRules.RangeRefusal` and Recycle do today.
  - This is a sink that turns the flood into minerals.
  - It is not a cap: it only works while the colony has a refinery line, power and staff.
  - It needs C1 behind it.
- **C4, the market sells above Stock Max.** This exists today, but it is not guaranteed, because it needs a buyer. It is fine as an extra, not as the guard.
- **C5, landfill.** Raw regolith counts as infrastructure or a construction filler. This changes the design and is out of scope; it is listed for completeness.

Water:
- Earth's local water is already capped at `LocalWaterStock` 30,000. No change is needed unless Jon wants it to follow the colony's Stock Max or MarketMin instead, so a player's 35,000 Market Min is not bought on top of free water.
- Ice-mine water is a main product, not a by-product, and it is uncapped. Applying C1 to it would need the cap to cover main products too. That is a behaviour change, and it is listed as a decision.

Recommended: C1 with cap (a)/(b), plus C3 as the useful sink. C4 stays as it is.

## 5. Water shortage

Flooding is one half of the water problem. The other half is that off-Earth colonies run short. One design has to cover both: each colony's water should sit in a **band**. Below the floor X it is bought or made. Above the ceiling Y, free and by-product sources stop (the C1 rule) and the market sells.

Luna and Ceres exist only in the warp-tech start (`GameData/scenarios/warp-tech-start/colonies.json`). The early-tech start has Earth colonies only.

### Water use per person and per facility

- Off-world people drink 1 kg/person/day (`ColonyNeeds.WaterPerPersonPerDay`). A self-supplied world (every species has colony cost 0, so Earth) draws none.
- Farms: 1 kg water per kg food (`materials.json` food). A standard Farm (`farm-site`, Size 5,000) grows 2,000 kg/day and uses 500 staff. The Prefab Farm (Size 2,500) grows 1,000 kg/day. Farms stop at `FoodCap`: the food Make if one is set, else the food row's Max, else 180 days of food use (at least 30 t).
- Space-Crete: 5 water per 100 (`materials.json`). Only as much is made as queued jobs need.
- Nothing else uses water. The only recipes that list it are food and Space-Crete.
- Hold: an off-world colony keeps 180 days of water use back from sale (`HoldUnits`). This does not apply when a demand row with a Min sets the hold instead, as Luna's does.

### Current flow per colony (warp-tech start)

| Colony | People | Sources | Uses | Net, t/day | Start stock | Lasts |
|---|---|---|---|---|---|---|
| Player Earth | 8,000 (self-supplied) | free local water: 10 t/day, fills to 30 t | Space-Crete only (~0.1 t/day, Tweaker's figure); no farms | +9.9 spare, but stock is held at 30 t | 0 (fills in 3 days) | never runs out |
| Americas Compact (Earth) | 1,000,000 (self-supplied) | free local water: 10 t/day, fills to 30 t | 2 Farms + 1 Prefab Farm = up to 5 t/day while food is under its Make; Space-Crete; **sells water** (`"Role": "Sell"`) | about +5 for sale while the farms run, up to +10 when they stop | 100 t | never runs out; it is the only Earth seller |
| Sino-Pacific, Euro (Earth) | 1,000,000 each | free local water: 10 t/day each, fills to 30 t | Space-Crete only; no farms; **no water row**, so nothing is sold | about +10 each, unused | 0 | never runs out |
| Luna Concord | 12,000 | the market only: a Buy row with `GapPerDay` 16,000, so Min = 180 × 16 t = 2,880 t | people 12 t + 2 Farms 4 t = **16 t/day** | −16 + whatever it buys | 2,880 t (exactly its Min, so it bids from day 1) | 180 days with no imports; about 260 days if it buys Americas' 5 t/day; about 480 days at 10 t/day |
| Ceres Depot | 800 | none in data (see below) | people 0.8 t/day; Space-Crete from its 5 refineries when they build | −0.8 or more | 145 t | about 180 days, less if it builds |
| Mars Outpost (not a bloc) | 1,000 | its own 1 km² Ice Mine: 22.5 t/day × accessibility 0.16 ≈ 3.6 t/day | people 1 t + Prefab Farm 1 t = 2 t/day | about +1.6 | 280 t | self-sufficient; the only off-Earth water source today |

**Why Luna drains.** It uses 16 t/day and has no source of its own:
- `systems/sol/luna.json` lists no water deposit, crust or mantle. Its two Prefab RoboMiners list water in `MiningAmountDict`, but they mine nothing there. An Ice Mine on Luna would also mine nothing.
- The only water for sale is Americas Compact's. Americas gets 10 t/day free at most, the free water stops at 30 t, and up to 5 t/day of it goes to Americas' own farms. So Luna can buy 5 to 10 t/day at best, against a use of 16 t/day.
- Sino-Pacific and Euro each top up 10 t/day to 30 t and use almost none of it. They list no water, so none of it reaches the market.
- Even with every Earth colony selling, the 30 t cap per colony means a slow hauler empties each seller and then waits for the 10 t/day refill.

**Why Ceres has no buy order.** Its blueprint `Market` list has food, consumer goods, medical supplies and luxuries, but no water row. Water is only in its starting cargo (145 t, about 180 days).

From reading the code (not checked in a run), the market may still buy for it:
- Ceres is an NPC colony, so its warehouse administrator is on by default (`StockRules.AdminManagesWarehouse`).
- `ManageWarehousePlan` raises the water MarketMin to `HoldUnits`, which is 180 × 0.8 t = 144 t.
- `StockRules.AddSellRows` then adds an auto-priced water row at the seed bid.
- So Ceres probably bids once its stock falls below 144 t, which is within a few days.
- That bid is a tier-1 row with no `GapPerDay`. Ceres is in the main belt, and the only seller is on Earth.

What Ceres really lacks is a seller in reach and a hauler. Whether a hauler takes a 1 t/day job that far is untested.

### Tweaker's balance notes (7 Dec 2026) against the code

Matches:
- 10 t/day free water on ocean worlds with hydrosphere ≥ 30 that are self-supplied.
- A standard Farm uses about 2 t/day.
- Space-Crete uses 5 water per 100.
- Luna uses about 16 t/day and buys only Earth's water.
- Ceres has no water row in its data.

Differences:
- **Free water cap.** The notes say it fills "up to the Make target or 30 t". Since `dea438983` it fills to 30 t only. A water Make rule does not raise it (`LocalWaterStock`).
- **Who uses water.** The notes say "only Space-Crete and food". People also drink: off-world colonists use 1 kg/day each. That is 12 of Luna's 16 t/day.
- **Why Luna buys only Earth's water.** It has no water deposit at all (`luna.json`), so neither its RoboMiners nor an Ice Mine could supply it.
- **Ceres' bid.** Ceres probably still gets an automatic bid from its warehouse administrator (see above). This is from reading the code; it was not run.
- **Space-Crete's ~100 kg/day** was not checked in a run.

### Options

The options can be combined. Each one says what it changes, and how it fits the band.

**W1. Let Earth's free water reach the market (data only).**
- Add `{ "CargoId": "water", "Role": "Sell" }` to the Sino-Pacific and Euro Consortium blueprints in warp-tech `colonies.json` (early-tech too, for consistency).
- Earth's sellable free water rises from about 5–10 t/day (Americas only) to about 25–30 t/day across three sellers, which covers Luna's 16 t/day.
- The free source, its 10 t/day rate and its 30 t cap do not change. Each Earth colony still stops at 30 t, so this adds no flooding.
- Band: X = 0 on Earth (self-supplied people drink none), Y = 30 t.
- Trade-offs: free water stays limited to self-supplied ocean worlds, as the agent-notes item asks. Earth stays the system's only water exporter, so Luna depends on haulers. It does nothing for a colony outside hauler range.
- Changes: `GameData/scenarios/warp-tech-start/colonies.json` (and early-tech).

**W2. Raise or scale Earth's free water so it can export (engine constants).**
- **W2a:** `LocalWaterPerDay` 10 → 20 t/day and `LocalWaterStock` 30 → 60 t. Each Earth colony then has 20 t/day to spare and a 3-day buffer for a hauler to collect.
- **W2b:** keep 10 t/day, and let the cap follow the colony's water Stock Max (Sell, `MarketMax`) when one is set, else 30 t. The cap is still hard. A player who wants to export sets Stock Max, which raises Y, and the market sells above it.
  - This is not the Make rule that `dea438983` removed (free water never fills to a Make). It reads the Sell line instead. Jon should confirm this does not reopen that decision.
- Band: Y = `LocalWaterStock` (W2a) or Stock Max (W2b). This is a C1 cap applied to a main product, so it is consistent with §4.
- Trade-offs: more free water, made by fiat. It weakens any reason to build ice mining. It does not help Ceres unless haulers reach it. W2a is a balance change to a number Tweaker set on purpose.
- Changes: `GameEngine/Colonies/ColonyNeeds.cs` (`LocalWaterPerDay`, `LocalWaterStock`, `LocalWaterDays`; for W2b, read `StockRules.Get(colony, "water")?.Max`). Update `EarthWaterTests`.

**W3. An off-Earth water source.** This is the "later step" in agent-notes.
- **W3a: Ice Mine where there is ice.** The existing 1 km² Ice Mine (`dedicated-mine`, water):
  - output 22,500 kg/day × accessibility;
  - 100 workers (the water rate is 0.0001 per m²);
  - about 940 kW installed (1 kWh/kg);
  - cost: 50 t mass, including 10 t Space-Crete (which needs 0.5 t water) and 22.5 t iron.

  Luna needs a water deposit added for this to work, for example `{ "Id": "water", "Abundance": 0.05, "Accessibility": 0.3 }` (polar ice) in `systems/sol/luna.json`. That gives about 6.75 t/day per km², so about 2.5 km² covers 16 t/day.

  Ceres uses `"MineralGeneration": "random"`. Dwarf-planet water abundance is 0.3, so it probably has ice, but this is not guaranteed.

  Trade-off: it still needs Space-Crete, so Space-Crete needs water first. That is the closed loop agent-notes describes.
- **W3b: a Prefab Ice Harvester.** An `automine`-style template that digs water only. It needs no Space-Crete, can be carried as freight, and has crew 0.
  - Proposed: `MiningAmount` = Size × 500 kg/day × tech, which is 5× the RoboMiner's per-mineral rate, as the dedicated mine is.
  - Size 5 gives 2.5 t/day at accessibility 1, with about 104 kW installed and a mass of 4 t (Size × 800, the RoboMiner's mass rule).
  - Ceres needs one unit. Luna needs about 7 at accessibility 1, and still needs a water deposit.
  - This breaks the Space-Crete loop.
- Band: a mine is a main product, so it needs the C1 cap on main products (decision 11) with Y = max(X, Stock Max). Otherwise an ice mine floods exactly as regolith would.
- Changes: `basemod/TemplateFiles/installations.json` (new template, W3b), `scenarios/*/designs/componentDesigns.json` (new design), the colonies' `ComponentDesigns` lists, `systems/sol/luna.json` (deposit, W3a), and `MineResourcesProcessor.cs` for the cap.

**W4. Water as a by-product of regolith refining** (ties into §3).
- Add water to the refining returns, for example 20 kg per 1,000 kg regolith (2%, "volatiles").
- Earth's start refinery at F2 (~20 t regolith/day) would return about 0.4 t/day water. Ceres' 0.8 t/day would need about 40 t/day of regolith refined.
- It cannot carry Luna: 16 t/day at 2% is 800 t/day of regolith. Also, `luna.json` lists no regolith deposit either, so with M1 Luna mines no regolith.
- A water by-product on the mines themselves (`ByProducts` water on a crust mineral) has the same deposit problem, and adds a second flood source.
- Band: the returned water counts toward the same C1 cap Y. Above Y, the refining job's water return is lost (it becomes tailings).
- Trade-off: a small, thematic trickle that cannot be the fix on its own.
- Changes: the refining recipe from §3 (`materials.json` returns), the C1 cap.

**W5. Default water buy rows for colonies that use water (data, plus the playthrough runner).**
- Give Ceres a Buy row like Luna's: `{ "CargoId": "water", "Role": "Buy", "HoldDays": 180, "BidFactor": 0.75, "GapPerDay": 800 }`. That gives Min = X = 144 t, as a demand row with a reorder lot, instead of relying on the admin's auto-priced row.
- The player's off-world colonies get no admin rules. There the playthrough `marketMin` step, or the player, sets X.
- Trade-offs: a bid is not a supply. W5 only helps together with W1 or W2 (a seller) and a hauler that reaches the belt. It is cheap and makes the demand visible.
- Changes: warp-tech `colonies.json` (Ceres Market list).

### The band, in one rule

| Colony kind | Floor X (buy or make below) | Ceiling Y (free and by-product sources stop; sell above) |
|---|---|---|
| Earth (self-supplied ocean world) | 0 for people; Space-Crete jobs' needs | `LocalWaterStock` 30 t (W1), 60 t (W2a), or Stock Max (W2b) |
| Off-world colony | 180 days of use (`HoldUnits`), or a demand row's Min (Luna 2,880 t, Ceres 144 t with W5) | max(X, Stock Max); without a Stock Max, X + 30 days of use (Luna 3,360 t, Ceres 168 t) |

Rules for X and Y:
- X < Y always, so no source fills while the market sells the same good.
- Free water and by-products stop at Y (C1).
- The market sells only above Y (C4).

Recommended:
- First pass: W1 + W5. These are data only, cover Luna's 16 t/day and give Ceres a visible bid.
- Later: W3b, the real off-Earth industry, once the C1 cap covers main products.
- W4 only as a small extra.
- W2 only if W1's haulage proves too slow.

## Files and classes each option touches

| Option | Files |
|---|---|
| Remove mine | `basemod/TemplateFiles/installations.json`, `basemod/scenarios/*/designs/componentDesigns.json`, `basemod/scenarios/*/colonies.json`, `basemod/scenarios/*/npc-company-kits.json`; tests `DedicatedMineTests`, `EmbodiedEnergyTests`, `MultiFactionEarthPhase4Tests` |
| S1 | a load hook marking the design obsolete (`GameEngine/Industry/ObsoleteDesigns.cs` plus the save-load path in `Engine/Save`) |
| S2 | the same load path, plus an id map like `TechIdMigration` |
| S3 | the same load path, plus a refund through `CargoStorageDB` |
| M1 | `basemod/TemplateFiles/minerals.json` (`ByProducts`) only; By-product Recovery tech data if it scales differently |
| M2 | `GameEngine/Industry/MineResourcesProcessor.cs` (`MineResources`, `CalcMaxRate`), `MiningHelper.CalculateActualMiningRates`, `MineRates` |
| Refining job | `basemod/TemplateFiles/materials.json` or processedMaterials (new recipe with returns), `IndustryTools` / the job type (multi-output on completion, as `RecycleJob.Returns`), the Client industry list (Uxie, not here) |
| C1 / C2 | `MineResourcesProcessor.cs` (cap check per mined good), `StockRules` (cap lookup) |
| C3 | `StockRules.RangeRefusal` and the job queueing that Recycle uses, `RunMarketPlan` (so the market does not buy back what refining burns) |
| Water cap change | `GameEngine/Colonies/ColonyNeeds.cs` (`LocalWaterDays`, `LocalWaterStock`) |
| W1 | `GameData/scenarios/warp-tech-start/colonies.json` (and early-tech): water Sell rows on Sino-Pacific and Euro |
| W2 | `GameEngine/Colonies/ColonyNeeds.cs` (`LocalWaterPerDay`, `LocalWaterStock`, `LocalWaterDays`; W2b reads the water Stock Max via `StockRules`); `EarthWaterTests` |
| W3a | `GameData/systems/sol/luna.json` (water deposit); C1 cap on main products in `MineResourcesProcessor.cs` |
| W3b | `basemod/TemplateFiles/installations.json` (Prefab Ice Harvester template), `scenarios/*/designs/componentDesigns.json`, colonies' `ComponentDesigns`; C1 cap |
| W4 | the §3 refining recipe (water return); C1 cap |
| W5 | `GameData/scenarios/warp-tech-start/colonies.json` (Ceres water Buy row) |

## Decisions for Jon

Answered 9 Dec 2026 and incorporated (see "As built"): 1 S1; 2 A2; 3 delete the kit; 4 M1; 5 R2 0.25; 6 counts toward power; 7 7% per 1,000 kg split by crust deposits (amount × accessibility, no regolith or water, no depletion), 25 IP and 50 kWh; 8 the existing refinery line; 9 C2 discard; 10 yes; 11 free water follows the water IndustryMax, else 30,000. 12–16 are parked and folded into the future water redesign.

1. Saves with a Regolith Mine: S1 keep and let it go obsolete (recommended), S2 convert to an iron mine, or S3 refund.
2. RoboMiner: A1 remove regolith from it, or A2 keep it.
3. NPC regolith kit: delete it and let by-products cover demand (recommended), or keep it pointing at a general mine.
4. Mechanism: M1 data `ByProducts` (recommended; depends on deposit and tech), or M2 an engine tailings rule.
5. Ratio: R1 0.10, R2 0.25 (recommended, matching the other by-products), or R3 0.50.
6. Should regolith by-product count toward mine power draw (as now with M1), or be free?
7. Refining returns: F1 3%, F2 7% (recommended), or F3 10%. Also which minerals: silicon/iron/aluminium/titanium/copper as in the table, or another mix.
8. Refining facility: the existing refinery line (recommended), or a new Regolith Sifter.
9. Flood guard: C1 stop the by-product at a cap (recommended), or C2 discard. Cap source: (a) Stock Max, (b) a fixed default (50/200/1,000 t), or (c) N days of output.
10. Auto-refine (C3) above IndustryMax: yes or no.
11. Water: leave Earth's local cap at 30,000 as it is, or tie it to the colony's Market Min / Stock Max. Should ice-mine water get a C1-style cap?
12. Water supply for Luna: W1 let Sino-Pacific and Euro sell their free water (recommended, data only), W2a raise the free water to 20 t/day / 60 t, or W2b let the cap follow Stock Max. Does W2b reopen `dea438983` (free water never fills to a Make)?
13. Off-Earth water source: W3a Ice Mines (needs a water deposit on Luna; which abundance and accessibility?), W3b a Prefab Ice Harvester with no Space-Crete (recommended later step), or neither for now.
14. Water from regolith refining (W4): yes at 2% (20 kg per 1,000 kg), another rate, or no.
15. Ceres water: W5 an explicit Buy row (GapPerDay 800, Min 144 t; recommended), or rely on the admin's automatic row.
16. The water band: floor X = 180 days of use (or a demand row's Min); ceiling Y = max(X, Stock Max), else X + 30 days of use. Should free water and by-products stop at Y (C1)?

## Open questions from the build

Defaults picked during the 2026-12-09 build. Each is built as stated; change any on Jon's word.

17. Which ores carry regolith: the twelve crust ores listed in "As built". Hydrocarbons, cobalt, water and spice carry none. Keep that list?
18. A mantle or seabed mine designed from an ore with regolith pays power for regolith it can never dig (regolith is crust only). Accept, or leave by-products without a deposit in that layer out of the power draw (an engine change)?
19. Answer 6's extra draw (×1.25 on the starter mines) drops the EarlyTech Earth brownout bank from about 8 to about 6.2 days and research during the brownout to about 50%. `EarlyTechPowerSizingTests` was widened to match. Is that acceptable, or should the start get more power?
20. By-product test for discard: a mineral below its mine design's top rate is a by-product unless another mine on the colony digs it as a main product. Saved Regolith Mines and RoboMiners count as main, so their regolith is never thrown away before the main ores. Right rule?
21. When the main ore has no room the mine idles on it, but its by-product is still dug and discarded, so the deposit depletes. Fine, or should a mine whose main product is blocked stop altogether?
22. Sifting when there is nothing to return (no known crust deposit): the job waits and takes no regolith. Spice is never returned. Only unlocked minerals and known deposits count, weighted by raw accessibility (not the tech-boosted value). Agree?
23. Auto-sift needs no industry head (auto-recycle does). Keep?
24. With no IndustryMax rule there is no auto-sift and no default IndustryMax for regolith. If the market's Max is lower, the market sells the surplus first (as for recycling). Should regolith get a default IndustryMax?
25. Sifting returns that do not fit the store are lost with no log line. Add a note or a wait?
26. Existing saves: `regolith-sifting` is not unlocked, and existing mine designs gain regolith only when redesigned (designs are saved, not rebuilt). Add a load hook to unlock the recipe?
27. Client (Uxie): a warehouse row with no rule cannot turn on IndustryMax for regolith or water yet (`WarehouseRangeUi.CanRecycle`, `GameProjector.AddableCargo`), and the refinery list shows the sifting recipe's output as 0.
28. A water IndustryMax is allowed on any colony but only changes anything on a free-water ocean world. An IndustryMax of 0 stops free water entirely. Keep?
29. `CargoMath.AddCargoByUnit` now stores the whole amount when it fits; before, a float truncation could store one unit fewer. This touches every cargo add. Keep?

## Tweaker flags

- By-product ratio r: 0.10 / 0.25 / 0.50.
- By-product Recovery scaling (today 25% to 50%), and whether it applies to regolith.
- Regolith in mine power draw (adds +r to `MineRateFactor`).
- Refining batch size: 1,000 kg.
- Refining returns: 30 / 70 / 100 kg per 1,000 kg, and the per-mineral split.
- Refining cost: 10 / 25 / 50 IP and 20 / 50 / 100 kWh per batch.
- By-product cap: 50 / 200 / 1,000 t, or 30 / 90 / 180 days of output.
- Earth local water: `LocalWaterPerDay` 10,000, `LocalWaterStock` 30,000 (unchanged unless decision 11).
- Concrete (was Space-Crete) recipe: 95 regolith + 5 water per 100 (2026-12-19; was 70 regolith + 10 silicon + 10 aluminium + 5 iron + 5 water).
- Regolith VolumePerUnit 0.0004 m³ (unchanged; it sets how fast a store floods).
- Water use: 1 kg/person/day off-world, 1 kg per kg of food, 5 per 100 Concrete (all unchanged).
- Luna water: 16 t/day use (12 t people + 4 t farms), `GapPerDay` 16,000, Min and start stock 2,880 t (180 days). These are unchanged; they are listed because the shortage is sized from them.
- Ceres water: 0.8 t/day, 145 t start stock; W5 adds `GapPerDay` 800, Min 144 t.
- W2a: `LocalWaterPerDay` 10 → 20 t/day, `LocalWaterStock` 30 → 60 t.
- W3a: a Luna water deposit of Abundance 0.05, Accessibility 0.3, giving about 6.75 t/day per km² of Ice Mine (about 2.5 km² for Luna's 16 t/day).
- W3b: Prefab Ice Harvester at Size × 500 kg/day × tech; Size 5 gives 2.5 t/day, about 104 kW, 4 t mass, crew 0.
- W4: water return of 20 kg per 1,000 kg regolith refined.
- Water band: X = 180 days of use; Y = max(X, Stock Max), else X + 30 days of use.
