# Industry progression: Factorio-style colony industry (canonical plan)

Status: canonical plan, written 22 Dec 2026 on branch `ada-industry-progression-1222` (a trial branch; it stays on its own branch until we say it goes into DevBranch).
Base: DevBranch `6f9f41141` with the water / blended-goods trial `industry-water-blended-trial` merged in (merge `ea4c2ccc4`).

This is the one plan for colony industry progression in the repo. It folds together the earlier outside notes (the Factorio-style colony industry exploration and its archive versions, the production chain map, the industry sectors and water plan, the campaign goals and progression puzzles note, and the water trial report), the design review and resource map of 22 Dec 2026, and the design decisions settled on 22 Dec 2026. Where those notes disagree, this doc wins.

Related repo docs: [industry overview](../design/industry-overview.md), [regolith as a by-product](regolith-byproduct.md), [colony facility components](colony-facility-components.md), [stations](stations.md), [wrecks and salvage](wrecks-salvage-spec.md), [industry attribute split](industry-attribute-split.md).

## 1. Goals and rules

The aim is Factorio's rhythm of **shortage → next goal → automate**, at 4X scale: progression through new recipes, buildings and goods, not hand-placed belts. The colony layout work stays; the Flow view (a per-colony daily net-flow readout) is the only "visual" step.

Rules the plan follows:

1. **Progression, not belts.** Depth comes from chains of goods and specialist buildings, not placement.
2. **The generalist never loses a recipe.** Specialists are faster and cheaper to run (about 1.5× points, 0.8× energy) and carry a `Sector` tag; the Refinery, Factory, Farm and mines keep every recipe they have today.
3. **Mass is conserved per batch.** Input mass is at least output mass. Losses in solid manufacturing become blended `scrap`; losses in chemical and thermal work are vented (lost), so fuel refining does not fill warehouses with scrap.
4. **No by-product can flood.** Waste water, scrap, residue and regolith each have a cap; above it the extra is dumped, sold or sent to a dump, never stored without limit in general storage.
5. **Bulk stays local, parts travel.** About 60% of a site-built facility is local bulk (Concrete and iron); prefabs are built at the origin and travel as one crate each.
6. **Trade is a first-class route.** Bottleneck text lists buying next to building.
7. **No waste deadlocks.** A by-product can never block production.
8. **No save compatibility** is needed until a major release.

## 2. What the merged water trial already has

From `industry-water-blended-trial` (commits `c5961998a`, `567f6ac64`, `28d3b3031`):

- **Water & Waste Water sector** (`GameEngine/Colonies/WaterSector.cs`): the interim free Earth water is gone. Water Works (site and prefab, open-water worlds), Prefab Ice Harvester (crew 0, no Concrete, draws down the body's water deposit), Atmospheric Moisture Harvester (H2O air). Water stops at a ceiling (water IndustryMax, else max(30 t, 210 days of use)).
- **Waste water**: 90% of drinking water off-world, 2 kg/person/day municipal sewage on Earth where a treatment plant exists, 60% of farm water, and 50% of a recipe's water input. Waste Water Treatment Plants treat it back to clean water at 80% rising to 95% with Closed-Loop Life Support.
- **Starting kit**: Earth colonies start with a Water Works, a treatment plant and 30 t of water; Luna, Mars and Ceres get treatment plants; Ceres an Ice Harvester and a pinned water deposit; Luna a polar-ice deposit; farm companies a Water Works. The Prefab Ice Harvester closes the loop where a new colony could not build an Ice Mine without Concrete, which needs water.
- **Blended goods**: scrap, food and luxury goods keep a per-store blend map (`CargoStorageDB.BlendMaps`, `Blends`, `BlendMath`: mass-weighted mix on add, proportional slice on a move, top 8 plus Other). The map travels through same-body moves, escrow, market exchanges and sealed shipments.
- **Scrap sources**: salvage gives scrap at 60% of a part's mass in the wreck (destroyed parts keep 15%) with its build composition; colony recycling gives the item's build mass as scrap.
- **Scrap sinks**: Scrap Smelting (Refinery, 25%) and Scrap Recycling (new Recycler, industry type `recycling`, 60%) melt scrap back by its blend.
- **Food and luxury origins**: farms tag food by origin colony; made luxuries carry a body origin; a varied pantry adds a Food variety line up to +10 with diminishing returns.
- **UI**: blended warehouse badges with breakdown and composition bar; the hybrid Market view (grade buckets, assayed scrap lots with melt value, origin luxury lots, food lots by grade, quick Buy cheapest / Sell at melt). Dev autotest `--dev-autotest-blended-market`.
- Tests: `WaterSectorTests`, `BlendedGoodsTests`; `EarthWaterTests`, `MarketBuyTests`, `MultiFactionEarthPhase7aTests`, `SalvageTests`, `RecycleTests`, `WarehouseSectorTests` follow the trial.

Merge notes (22 Dec 2026): merged onto DevBranch with 9 conflicted files, resolved keeping DevBranch's newer drop-pod, spaceport and warehouse-seat changes and all of the trial's water and blend changes. The trial branch lacked a closing brace in `BlendedGoodsTests.cs`; it was restored in the merge. The merged solution builds, and the 74 focused water / blend / salvage / recycle / market tests pass.

## 3. Settled decisions (22 Dec 2026)

1. **Waste water and fluid tanks.** Waste water is **haulable**. Each colony keeps a **capped waste-water buffer** so it never floods general storage. There is **one generic fluid tank component**, and **each tank holds one fluid type** (clean water, waste water, fuels, and so on: one fluid type per tank).
2. **Oxygen and fuel rebalance (v2).** Included in v2, to fit the Factorio-style progression: an `oxygen` good, and RP-1, methalox and hydrolox rebalanced to use it. **Luna gets a regolith deposit.**
3. **Intermediates.** About **six part families for facilities first in v2**; ship components move to parts later, in v3. This keeps new-colony transport complexity manageable.
4. **Recycler.** Available **from the start**, balanced so **fresh mining is cheaper initially** (power and workforce). **Early recyclers strip out the materials they can recover and leave behind residue / scrap** that still holds the harder-to-recover stuff. That residue can sit in **dumps / landfills** and be **re-processed later** once higher-tier specialist recyclers unlock.
5. **Food variety: Open.** We are leaning toward variety by food *type* (so variety can be grown locally), with a possible origin-colony trade bonus. The trial tags food by origin colony only. Do not implement speculative food-variety changes until this is settled.

Superseded by these decisions: the 21 Dec wording that untreated waste water is only lost water (it is now a haulable, capped buffer); grades as separate order books (grades stay a view over seller piles); recycler gating behind a tier-2 tech (the Recycler is available from the start).

## 4. Design details

### 4.1 Water and waste water

- Water comes from the water buildings above; people and farms consume it and produce waste water.
- **Drop the recipe waste water** (the 50% of a recipe's water input). It adds mass on top of the product (Concrete: 95 regolith + 5 water → 100 Concrete + 2.5 waste water) and breaks mass conservation.
- **Capped colony buffer**: waste water goes into the colony's waste-water buffer, capped (default: about 30 days of the colony's treatment capacity, or a fixed size per waste-water tank if tanks are built). Anything above the cap is lost water, as before. The buffer never counts against, or fills, general storage.
- **Haulable**: waste water in the buffer can be loaded, shipped and unloaded like other cargo, into a fluid tank holding waste water (one fluid type per tank), and treated at another colony. Treatment plants draw from the local buffer.
- **Fluid tanks**: one generic fluid tank component / facility. A tank is bound to one fluid type while it holds any of it (clean water, waste water, a fuel, later oxygen); it can be emptied and then reused for another fluid. Colony water and waste-water storage use these tanks; ship fuel tanks stay as they are unless we decide to unify them.
- Treatment: unchanged from the trial (80–95% recovery, biosolids later as a fertiliser by-product in v3).

### 4.2 Scrap, residue, recyclers and dumps

- **Blended scrap** stays the trial's one good with a share map.
- **Early Recycler (from the start)**: recovers the easy bulk constituents of scrap (for example iron, aluminium, copper, steel) at the trial's yields, and **leaves the rest as residue**: a blended good (or scrap with a changed blend) still holding the harder constituents (rare earths, tungsten, titanium, electronics traces and so on). Balance it so that, early on, mining fresh ore costs less power and workforce per kg than recycling.
- **Dumps / landfills**: a colony facility that stockpiles residue (and scrap above its cap) outside general storage, so residue never floods the warehouse. Dumped residue keeps its blend and can be taken out again later.
- **Higher-tier specialist recyclers** (later in v2 / v3): unlock recovering the harder constituents from residue, so stockpiled dumps become worth re-processing.
- **Scrap cap**: scrap above an IndustryMax-style cap goes to the dump (or is auto-sold), never into general storage without limit.
- **Blend fixes**: capture a recycling job's blend when it takes its inputs (not at completion, which allows swapping in richer scrap mid-job); keep trace exotic constituents instead of folding shares under 1.5% into "Other"; clear a pile's blend map when it empties so a later plain add does not inherit an old blend.
- Process scrap (3–10%) only for solid manufacturing recipes; chemistry vents losses.

### 4.3 Oxygen loop and fuels (v2)

- New good `oxygen`. Sources: water electrolysis (water → oxygen + hydrogen for hydrolox), air separation by an **Atmosphere Processor** on worlds with O2/N2 air, regolith smelting (lunar regolith is about 40% oxygen by mass), later CO2 cracking on Mars.
- Fuels rebalanced so they conserve mass (today chemical fuel "invents oxidizer mass"): RP-1 from hydrocarbons + oxygen, methalox from hydrocarbons + oxygen, hydrolox from water with surplus oxygen as a by-product.
- The Atmosphere Processor also gives argon and xenon a real source (they have no inputs today). The atmosphere is a site condition read from `AtmosphereDB`, not a new gas good.
- Earth and Mars starts get an Atmosphere Processor, the same way Earth got a Water Works.
- **Luna regolith deposit** added so Luna can export regolith oxygen and Concrete feedstock.
- Engine support: an optional `ByProducts` map on `ProcessedMaterial` (mirroring `minerals.json`) plus a `ScrapShare` for solid recipes, carrying surplus oxygen, biosolids, smelting returns and process scrap.

### 4.4 Specialists and sectors (v2)

- `Sector` tag on recipes; specialists: **Smelter & Foundry** (structural-steel, light-structure, regolith smelting), **Chemical & Propellant Plant** (one building for oxygen, fuels, plastic), **Electronics Fab** (electronics, control-unit, power-harness), the Recycler as the recycling specialist. Specialists are site-built only; prefabs stay bootstrap kit.

### 4.5 Intermediates (v2, facilities only)

Six part families, facilities first:

| Family | Good(s) | Inputs (starting point) | Building |
|---|---|---|---|
| Structural | structural-steel | stainless 105 → 100 | Smelter |
| Structural | light-structure | aluminium 80, titanium 20, carbon fibre 5 | Smelter |
| Fluid | fluid-system | stainless 70, copper 20, plastic 15 | Factory |
| Power | power-harness | copper 70, plastic 25, aluminium 10 | Factory → Electronics Fab |
| Motion | electric-motor | stainless 58, copper 40, rare earths 7 | Factory |
| Control | control-unit | electronics 50, power-harness 20, aluminium 35 | Factory → Electronics Fab |

- Site-built facilities: iron ~30% and Concrete ~30% local bulk + ~40% parts. Prefab facilities: parts only (light-structure, power-harness, control-unit, motor, plus fluid-system for refinery, farm and water).
- Bootstrap derives parts instead of raw materials for the site-built list, so a new colony's haul stays small.
- Ship components stay on raw materials until v3.

### 4.6 Data fixes to existing recipes (v1)

- Plastic 100 from hydrocarbons 105 (today 1 → 2); consumer goods 50 from plastic 33 + stainless 17; luxury goods 20 from plastic 16 + rare earths 1 + titanium 3.

## 5. Implementation phases

### v1: land the water trial safely (on top of the merged water branch)

1. **Built.** Capped waste-water colony buffer (about 30 days of treatment capacity; extra is lost), kept out of general storage; waste water haulable; one generic fluid tank holding one fluid type per tank.
2. **Built.** Drop the recipe waste water (50% of a recipe's water input).
3. **Built** (dump, not auto-sell). Scrap cap with dump / auto-sell above it; blend captured at input time; trace constituents kept; stale blend map cleared when a pile empties.
4. **Built.** Recycler from the start, balanced so fresh mining is cheaper early; early recycling leaves residue; dump / landfill facility to stockpile residue and surplus scrap.
5. **Built.** Recipe mass fixes: plastic, consumer goods, luxury goods.
6. **Not built** (time). Bottleneck text naming the shortage and the nearest surplus / best offer / "no source anywhere" (if time allows).
7. Food variety: leave as the trial has it (Open).

### v2: Factorio-style progression

1. **Built.** `ByProducts` / `ScrapShare` field.
2. **Built.** `oxygen`; electrolysis, regolith smelting, air separation; rebalanced RP-1, methalox, hydrolox; Atmosphere Processor with argon and xenon sourcing; Earth and Mars starts get one; Luna regolith deposit.
3. **Built.** Sector tags and specialists (Smelter & Foundry, Chemical & Propellant Plant, Electronics Fab).
4. **Partly built.** Six intermediate part families for facilities only; Bootstrap deriving parts. The six parts exist; only the three new specialists cost them (see §7).
5. **Built** (the six parts). Process scrap for solid recipes.
6. **Built.** Higher-tier specialist recycler that re-processes dump residue for the harder constituents.
7. **Not built.** Simple repeat-job efficiency (per line × recipe, with decay, capped), if it fits.

### v3: depth and space

- pressure-vessel, precision-assembly and Precision Works; ship components move to parts; armor stays raw.
- Fertiliser and its routes; population scrap; Hydroponics and Bio-lab; Construction Yard; Munitions Plant.
- Stations: Zero-G Module, zero-g-alloy and zero-g-crystal, zero-G armor, orbital drydock and the surface mass cap.
- Research gates, administrator automation tiers, optional lab instruments, NTP from water.

## 6. Open questions

1. **Food variety** (Open): by food type, by origin colony, or type with an origin trade bonus?
2. **Background systems**: may the daily processors (industry, research, mining) switch to elapsed-time catch-up? Unfocused systems run daily processors every 10 days without catching up, while `ColonyNeeds` does catch up, so water runs at full rate where industry runs at a tenth.
3. **Fluid tanks on ships**: should the generic one-fluid tank also cover ship fuel tanks, or stay colony-only?
4. **Dwarf planets**: `dwarfPlanets.json`'s `MineralGeneration` key is never read; a separate data bug.
5. **NPC scrap pricing**: NPC buyers do not value lots by assay yet, so scrap could be arbitraged.

## 7. Build status and defaults (22 Dec 2026)

v1 is commits `27d8d7e23` (recipe mass fixes) and `71bf79ce4` (tanks, buffer, scrap, residue, dumps); v2 is `58354f738`. v3 is not started.

### What v1 built

- **Fluid tanks** (`GameEngine/Storage/FluidTanks.cs`): a `fluid-storage` cargo type and one `fluid-tank` component (colony, ship cargo bay). Each tank adds its own volume to the store's `TankSizes`; a fluid may only use tanks no other fluid holds (others are fitted greedily, smallest tank that fits first). The treatment plant's 30-day holding basin is a fluid tank.
- **Waste water** lives in `fluid-storage`, so it is haulable in tanks and never fills general storage. Its cap is the waste-water IndustryMax if set, else the room in the tanks (by default the plants' 30-day basins); above that it is lost. Recipes no longer make waste water.
- **Scrap**: a job keeps the blend it took (`IndustryJob.InputBlend`); `BlendMath.Cap` always keeps exotic traces; an emptied pile drops its blend map.
- **Residue**: the early recyclers (`ScrapLeavesResidue`) recover the easy constituents at their yield and leave the hard ones (exotics and titanium) at full mass as blended `residue`.
- **Dumps** (`GameEngine/Industry/Dumps.cs`, `landfill` facility, 50,000 t): each day, scrap above 50 t and residue above 10 t (or their IndustryMax) go to the dump with their blend; queued jobs take back what they need first. With no dump room the surplus is written off.

### What v2 built

- **Recipes**: `ByProducts` (unit map) and `ScrapShare` (share of input mass as blended process scrap) on `ProcessedMaterial`, both optional.
- **Oxygen** (`fluid-storage`): water electrolysis (900 water → 800 oxygen), regolith smelting (1,000 regolith → 400 oxygen + 120 iron, 100 silicon, 60 aluminium), air separation.
- **Fuels**: RP-1 = 2,500 hydrocarbons + 6,110 oxygen; methalox = 1,950 hydrocarbons + 6,650 oxygen; hydrolox = 10,926 water with 2,426 oxygen by-product. Each makes 8,500. Batch energy is lowered (567, 1,748, 18,771 kWh) so energy per kg of fuel is unchanged once the oxygen's own energy is counted.
- **Atmosphere Processor** (`GameEngine/Colonies/AirSeparation.cs`): separates its Size in kg of the body's air a day, keeps 90% of the oxygen, argon and xenon by mass share, and is the only source of argon and xenon now. Earth starts, Mars Outpost and the NPC refining kit get one, with three 100 m³ fluid tanks.
- **Luna** has a regolith deposit (abundance 2.0).
- **Sectors** (`GameEngine/Industry/Sectors.cs`): Smelter & Foundry (`smelting`), Chemical & Propellant Plant (`chemical`), Electronics Fab (`electronics`). A specialist runs its own sector at 1.5× points and 0.8× energy a job point, and other recipes at 0.5×; generalists are unchanged.
- **Parts**: structural-steel, light-structure, fluid-system, electric-motor, power-harness, control-unit (100 kg a batch, 4.5% process scrap). The three specialists are 30% iron, 30% Concrete and 40% parts; Bootstrap already hauls whatever a design costs, so it ships their parts.
- **Advanced Recycler** (tech `tech-advanced-recycling`, after Industrial Basics): scrap reclamation (75% of every constituent, no residue) and residue reprocessing (70%).

### Defaults we took

- Clean water stays in general storage; only waste water and oxygen use fluid tanks. Moving clean water too would strand every tankless freighter and colony.
- Above the scrap / residue cap: dump, then write-off. No auto-sell.
- Hard constituents: the exotics plus titanium.
- Recycler: 1,500 kWh per tonne of scrap (about 2.8 kWh per kg recovered, against about 1 for a mine) and about 12× a mine's crew per kg a day, so fresh mining stays cheaper.
- Oxygen 0.48 kWh/kg (0.1 kWh per kg of Earth air); argon 50 and xenon 2,000 kWh/kg, the values of their old recipes.
- Light structure is aluminium 85 + titanium 20 (no carbon fibre, which is tech-gated). Control unit is silicon 40 + copper 10 + power harness 20 + aluminium 35 (no electronics, which the player's start cannot make).
- Only the three new specialist buildings cost parts. Moving every existing site-built facility to parts would stop every colony building until it has a parts chain, and breaks NPC builders; that is a follow-up.
- The Advanced Recycler is tech-gated and not in the starting design lists.

### Follow-ups

- Move the existing site-built facilities and the prefabs to the §4.5 parts split, and make Bootstrap leave local bulk (iron, Concrete) at the destination.
- Bottleneck text (v1 item 6) and repeat-job efficiency (v2 item 7).
- A specialist batch rounds its line points up (`ceil(points left / 1.5)`), so it lands at about 1.43× rather than 1.5×.
- NPC buyers do not price oxygen, residue or parts by anything but embodied energy yet.
