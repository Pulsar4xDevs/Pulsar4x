# Regolith as a mining by-product

Status: plan only (Jon's decisions of 7 Dec 2026). Nothing here is built. Do not build the flooding part until Jon picks from "Decisions for Jon".

Jon's decisions:
- Remove the Regolith Mine.
- Regolith becomes a by-product of the other mines.
- A refining job takes Regolith and returns small amounts of other minerals.
- Nothing may flood. Every by-product needs a sink or a cap: Regolith, and Earth's water too.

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

## Decisions for Jon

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

## Tweaker flags

- By-product ratio r: 0.10 / 0.25 / 0.50.
- By-product Recovery scaling (today 25% to 50%), and whether it applies to regolith.
- Regolith in mine power draw (adds +r to `MineRateFactor`).
- Refining batch size: 1,000 kg.
- Refining returns: 30 / 70 / 100 kg per 1,000 kg, and the per-mineral split.
- Refining cost: 10 / 25 / 50 IP and 20 / 50 / 100 kWh per batch.
- By-product cap: 50 / 200 / 1,000 t, or 30 / 90 / 180 days of output.
- Earth local water: `LocalWaterPerDay` 10,000, `LocalWaterStock` 30,000 (unchanged unless decision 11).
- Space-Crete recipe: 70 regolith per 100 (unchanged; it is now the second sink).
- Regolith VolumePerUnit 0.0004 m³ (unchanged; it sets how fast a store floods).
