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
5. **Bulk stays local, parts travel.** About 60% of a site-built facility is local bulk (Concrete and Structural Steel, which is iron and nothing else); prefabs are built at the origin and travel as one crate each.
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
| Structural | structural-steel | iron 105 → 100 (26 Dec; was stainless 105) | Smelter |
| Structural | light-structure | aluminium 80, titanium 20, carbon fibre 5 | Smelter |
| Fluid | fluid-system | stainless 70, copper 20, plastic 15 | Factory |
| Power | power-harness | copper 70, plastic 25, aluminium 10 | Factory → Electronics Fab |
| Motion | electric-motor | stainless 58, copper 40, rare earths 7 | Factory |
| Control | control-unit | electronics 40, power-harness 25, aluminium 40 (26 Dec) | Factory → Electronics Fab |

- Site-built facilities: Structural Steel and Concrete as local bulk, the rest parts (section 8). Prefab facilities: parts only (light-structure, power-harness, control-unit, motor, plus fluid-system for refinery, farm and water).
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
6. **Built** (23 Dec 2026, see §7 "Follow-ups built"). Bottleneck text naming the shortage and the nearest surplus / best offer / "no source anywhere".
7. Food variety: leave as the trial has it (Open).

### v2: Factorio-style progression

1. **Built.** `ByProducts` / `ScrapShare` field.
2. **Built.** `oxygen`; electrolysis, regolith smelting, air separation; rebalanced RP-1, methalox, hydrolox; Atmosphere Processor with argon and xenon sourcing; Earth and Mars starts get one; Luna regolith deposit.
3. **Built.** Sector tags and specialists (Smelter & Foundry, Chemical & Propellant Plant, Electronics Fab).
4. **Built** (23 Dec 2026). Six intermediate part families for facilities only; Bootstrap deriving parts and leaving iron and Concrete to the destination (see §7 "Follow-ups built").
5. **Built** (the six parts). Process scrap for solid recipes.
6. **Built.** Higher-tier specialist recycler that re-processes dump residue for the harder constituents.
7. **Built** (23 Dec 2026). Simple repeat-job efficiency (per line × recipe, with decay, capped).

### v3: depth and space

- **Built.** pressure-vessel, precision-assembly and Precision Works; ship components move to parts; armor stays raw.
- **Built.** Fertiliser and its routes; population scrap; Hydroponics and Bio-lab; Construction Yard; Munitions Plant.
- **Built.** Stations: Zero-G Module, zero-g-alloy and zero-g-crystal, zero-G armor, orbital drydock and the surface mass cap.
- **Built.** Research gates, administrator automation tiers, optional lab instruments, NTP from water.

## 6. Open questions

1. **Food variety** (Open): by food type, by origin colony, or type with an origin trade bonus?
2. **Background systems**: may the daily processors (industry, research, mining) switch to elapsed-time catch-up? Unfocused systems run daily processors every 10 days without catching up, while `ColonyNeeds` does catch up, so water runs at full rate where industry runs at a tenth.
3. **Fluid tanks on ships**: should the generic one-fluid tank also cover ship fuel tanks, or stay colony-only?
4. **Dwarf planets**: `dwarfPlanets.json`'s `MineralGeneration` key is never read; a separate data bug.
5. **NPC scrap pricing** (answered 23 Dec 2026): an NPC-managed market prices a scrap or residue lot by its assay (the melt value of the lot's own blend), on both the buy and the sell side, so a rich lot cannot be bought cheap and a poor one cannot be sold dear. See §7 "Follow-ups built".

## 7. Build status and defaults (22 Dec 2026)

v1 is commits `27d8d7e23` (recipe mass fixes) and `71bf79ce4` (tanks, buffer, scrap, residue, dumps); v2 is `58354f738`. v3 is built (23 Dec 2026), see "v3 built" below, and the polish pass after it.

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
- Light structure is aluminium 85 + titanium 20 (no carbon fibre, which is tech-gated). Control units had no electronics until 26 Dec; every start can now make both (section 8).
- Only the three new specialist buildings cost parts at first. The 23 Dec follow-ups moved the other facilities over, with starting stockpiles of parts so no colony stalls (below).
- The Advanced Recycler is tech-gated and not in the starting design lists.

### Follow-ups built (23 Dec 2026)

**Repeat-job efficiency** (v2 item 7, `GameEngine/Industry/RepeatEfficiency.cs`).
- Each production line remembers one recipe (`RepeatItemId`, `RepeatBatches`, saved with the line). A finished batch of that recipe (a job order met, or one round of a repeat job) adds 2.5% to the line's job points on it, up to +25% after ten batches in a row.
- A batch of another recipe retools the line: the count starts again at one for the new recipe.
- Each daily pass in which the line does no work at all takes one batch off; at zero the line forgets the recipe.
- The bonus is more job points per line point at the same energy per job point, so a practised line makes more in a day without drawing more per kilogram. The colony's production view shows "Practised: <recipe> +N%".

**Bottleneck text** (v1 item 6, `GameEngine/Industry/Bottlenecks.cs`).
- A stalled job's missing input reads: "Short N <good> (have M)", what makes it here, "Mined here." where a mine digs it, then the nearest colony of the same faction with stock to spare above its own needs and stock rules ("Nearest surplus: <colony> has N spare."), and the best market offer it can trade with ("Buy: <market> sells N at P cr."). With none of these it reads "No source anywhere."
- The routes (surplus, offer, mined here) are cached per colony and good for the game day, so the UI can ask every frame. It shows in the missing-inputs panel (under the table and as a tooltip on the input) and in the production line's status tooltip.

**NPC pricing** (§6 question 5).
- Oxygen and the six parts keep their embodied-energy seed prices; they come out sensible (oxygen about 2.4 cr/kg, parts 11 to 33 cr/kg).
- Residue's market yield is 0.35 (what the Advanced Recycler gets back from it at 70%, halved for the hard constituents' extra work), so its seed price is about 80 cr/kg rather than a full-yield scrap price.
- Scrap and residue lots (`ScrapRecycling.AssayedPrice`): where an NPC runs the market, a lot is priced by the melt value of its own blend. The market buys at no more than that melt value times the bid share and sells at no less than it. This applies in the market exchange and in market freight sealing. A colony's own scrap rows are seeded from its pile's melt value.

**Facility parts split** (§4.5, v2 item 4).
- Site-built facilities are 30% iron, 30% Concrete and 40% parts. The parts are chosen by role: structural steel for most; fluid systems for refineries, farms, water works and the landfill liner; motors for mines, factories and yards; power harness and control units for labs, offices and survey stations. Infrastructure keeps its hostility factor on every share.
- Prefabs are parts only: light structure (35-75%), plus motors, power harness and control units, and fluid systems for the refinery, farm, water works, ice and moisture harvesters, treatment plant and atmosphere processor.
- Each part has a physics material (structural steel and motors: steel; light structure: aluminium; fluid system: stainless; harness: copper; control unit: silicon).
- Bootstrap works out and hauls the parts; iron and Concrete are local bulk, made at the destination (`BootstrapSiteBuildList.IsLocalBulk`), and the default Bootstrap list gains a prefab refinery to make the Concrete. Ship components stay raw until v3.
- Starting colonies (player Earth in both starts, the blocs, Luna, Mars, Ceres) and every NPC company kit hold parts to build with. Every start has the techs to make all six parts.

**Tiered water** (`ColonyNeeds`, `WaterSector`).
- A person draws 10 kg of water a day from stock at comfort.
  - Under 10 kg they ration: satisfaction −10, and 5% want to leave while another need (food, consumer goods, medical supplies, luxuries) is also unmet.
  - Under 4 kg the colony is short: the old shortage ladder applies (growth stops, people leave from day 30), with satisfaction −30.
  - Under 1 kg people die of thirst from the first 10-day step instead of day 90. Water deaths are counted against the 1 kg a day people need to live.
- **How demand scales with supply.** The 10 kg comfort comes out of stock. Above it people use only what the colony's pumps and moisture harvesters could also have made that day but had no room to store, up to 200 kg a person a day. This gives a satisfaction bonus that rises with the log of the amount: +5 at about 45 kg, +10 at 200 kg. The stock, its hold and anything for sale are never drunk for luxury. An Ice Harvester has no spare, as ice is only dug when stored.
- 90% of the water people use comes back as waste water on every world. The municipal-sewage special case for Earth is gone.
- With ten times the waste water, two fluid-tank details mattered:
  - A fluid now fills the smallest tanks in order when they hold it in less room than one bigger tank. Before, 200 m³ of oxygen took a treatment plant's 2,400 m³ basin rather than two 100 m³ tanks, and the waste water had nowhere to go.
  - The Atmosphere Processor leaves the treatment basins' volume free.
- Farms stop at the warehouse Make on top of 30 days of the colony's own eating. A bloc's Make was sized for its abstract sales (75 days of 6 t a day); on its own it would have starved a million people, and as a floor alone it left a selling bloc nothing above its hold to sell.
- Earth is no longer exempt: its people eat 0.5 kg of food and draw 10 kg of water a day from stock like anyone. On a habitable world the food hold is 30 days of eating rather than 180, and the water hold is 30 days of the use its own pumps, ice and moisture harvesters do not cover. Without that, a bloc whose Water Works match its draw bid for 30 days of it (about 275,000 t of water each for Euro and Sino). The Survive guard still leaves habitable worlds to their farms, and the farm option now also fires on Earth.
- **Earth's starting supply.**
  - Player Earth (8,000 people, both starts): three Water Works (30 t/day), a 40,000-size Town Treatment Plant (80 t/day), three farms (6 t/day), 30 days of water and 180 days of food.
  - Each bloc (1,000,000 people): a City Water Works (2,000,000 size, 4,000 t/day), City Farms (farm-site at 1,500,000 size, 600 t/day) and five City Treatment Works at 2,000,000 size (20,000 t/day), with 2 days of water and 30 days of food on hand. The Water Works and farm-site size limits went up to 2,000,000 for this.
  - Site farms, Water Works and treatment plants now staff as size^0.75, the Prefab Farm's economies of scale. A standard size is unchanged; City Farms need about 36,000 staff rather than 150,000. At linear staffing a bloc paid about 10M cr a month in wages for its food and water and went broke within a year.
  - Bloc tax is 3 cr a person a month (was the 2 cr default). The residents pay for their municipal water and food staff.
  - The Warp Tech blocs start with 1,500 kg of fissile fuel (was 359). The City Farms draw 25 MW, so the old stock ran a bloc's plant dry in about two years and its water plants stopped.
  - On a habitable world the water ceiling is 40 days of use, not 210. Its Water Works never stop, and at 210 days a bloc's water (2 Mt) filled the warehouse until the food had no room. The pumping above the ceiling is the spare the people use.
  - Luna gets four ice harvesters, a 60,000-size treatment plant and a 60,000 m³ Luna Warehouse (water is general cargo; its old 12,500 m³ could not hold the 120-day water guard at 10 kg a person, and the water crowded out its iron). Luna starts with 48,000 t of water, about 380 days at its 126 t a day. Mars and Ceres start with 180 days of water at comfort (Ceres a little over, so it still lists a surplus), and Mars' and Ceres' small treatment plant is now size 5,000. Every company kit carries a treatment plant and 180 days of water.

### v3 built (23 Dec 2026)

Commits: `23273eeba` (parts), `7f234c50b` (fertiliser, biology, yards), `1bdd7f423` (orbit), `22867acf7` (gates, automation, instruments, NTP).

Build status: the solution builds with 0 errors. The focused tests give 894 passed and 16 failed, and all 16 failed before v3 too. The five slow hands-off tests, run separately, pass. We have not run the full suite or looked at any of this in the GUI. The new tests are in `Pulsar4X.Tests/Industry/IndustryProgressionV3Tests.cs`; tests that pinned the old raw-material costs now pin the part costs.

**Precision parts and ship components.**
- `pressure-vessel` (90 stainless steel + 15 titanium) and `precision-assembly` (55 stainless, 10 tungsten, 20 motors, 20 control units): 100 kg a batch with the usual 4.5% process scrap. A Factory makes both; the **Precision Works** (`precision` sector, site-built, `tech-precision-manufacturing`) is their specialist.
- Every ship component now costs parts. Only its working core stays raw: lithium in batteries, graphite and fissile fuel in reactors, magnets, detector silicon, tungsten slugs, a carbon-fibre tank shell. A steel fuel-tank shell is pressure vessel, an aluminium one light structure. Armor stays raw.
- A component's inputs add up to its mass. The steam-turbine reactor's did not (the core cost 1.36 times its mass, the generator 0.75), so we fixed it.
- Scrap from a part, or from a component made of parts, melts back to the raw metals in it (`ScrapRecycling.MeltParts`), so recycling never hands back finished parts.
- Both goods are known from the start, because ships need them; only the building is behind a tech. Every start colony that held the first six parts holds the two new ones too.

**Fertiliser, biology, yards.**
- `fertiliser` (behind `tech-agronomy`, after Life Sciences) has three routes: a chemical recipe (60 hydrocarbons + 50 water), biosolids from waste-water treatment (0.2% of the water treated, out of what the plant already loses, up to 60 days of the farms' use), and bioleaching of regolith in a Bio-lab (300 regolith + 20 water).
- Farms spread 20 g per kg of food and grow up to 25% more, with water to match. It is optional: a farm without it runs at its old rate, and a part-stock gives a part of the bonus (`GameEngine/Colonies/Fertiliser.cs`).
- **Population scrap** (`PopulationScrap.cs`): 80% of the consumer and luxury goods people draw comes back as scrap with the blend of what the goods were made of. Medical supplies are used up. The scrap cap and the dumps handle it like any scrap.
- New site-built specialists: **Hydroponics Hall** and **Bio-lab** (`bio`: food, medical supplies, bioleaching), **Construction Yard** (`construction`: installations and Concrete, from `tech-construction-yards`) and **Munitions Plant** (`munitions`: explosives, missile parts, ordnance, from `tech-munitions-production`). A generalist still does everything they do.
- `explosives` (75 hydrocarbons + 30 plastic). Missile parts moved to parts and explosives at twice their mass; they used to cost eight times it in stainless steel.

**Orbit.**
- An orbital facility (`OrbitalAtb`) is a colony facility that hangs over its colony. It needs a Spaceport to go up, is made of parts only, and shares the colony's stores, power and crew. This is not [stations.md](stations.md): no station design, no new entity, nothing a colony does not own.
- **Zero-G in the sectors** (Dec 24): there is no zero-g industry type any more. A recipe carries `ZeroG`: `required` (zero-g-alloy in smelting, zero-g-crystal in electronics) runs only on a line in orbit that is not a shipyard; `bonus` (light-structure, control-unit, precision-assembly, medical-supplies) runs on the ground too, and in orbit at 1.25x points on top of the sector factor with half the process scrap, the saved mass being more product. The factors are in `Sectors`. The current list of recipes, and the sector workshops on stations, are in [stations.md](stations.md) (slice 2).
- **Zero-G Module** (`tech-orbital-industry`): the early maker of `zero-g-alloy` (85 titanium + 20 tungsten) and `zero-g-crystal` (100 silicon + 5 rare earths); a station's sector workshop makes them too. The alloy makes **zero-G armor** (`tech-zero-g-armor`), stronger than titanium for its mass; its material numbers are our estimate.
- **Orbital Drydock** (`tech-orbital-drydock`): a slip four times what the same slip research gives on the ground. As in stations.md, a finished hull leaves with no pad and no tonnage limit. It still burns the launch fuel of its mass, for shuttling the parts up.
- **Surface mass cap**: a slip on the ground of Earth stops at 220 t however much slip research we have. On other bodies the slip and pad limits grow as the climb to orbit gets easier (`SurfaceLimits`: Mars about 380 t, Luna about 820 t, none that matters on Ceres). Every stock hull is far below that.
- **Spaceport payload class** (25 Dec 2026): the pads' cargo and ship launches use one rocket curve (`TransferBay`).
  - **Payload Class** is a slider: the cargo a launch carries at the Rated Delta-v. It runs from 10 t to 100 t, 50 t by default, and slip research (`tech-shipyard-slip-max-size`) adds 5 t a level up to 220 t at level 24. The vehicle holds twice the class at most and weighs half of it empty. Pad volume and transfer rate scale with it, and the port's size, stores, power and cost follow; the default pad is still 22,500 m³.
  - **Ship Launch Mass** is that curve at Earth's climb: `propellant / (exp(9400 / Ve) - 1) - dry`, with `propellant = (dry + class) * (exp(rated / Ve) - 1)`, held between the class and twice it, and to 220 t. A 50 t pad launches 100 t from Earth at 14,000 m/s and about 65 t at 10,000 m/s; a 110 t pad at 14,000 m/s launches the full 220 t. `SurfaceLimits` scales it on other bodies as before.
  - A pad rated below Earth's climb keeps its class as its Earth rating, so a cheap 50 t / 2,500 m/s pad works on Luna. Each pad launches ships only where its own Rated Delta-v reaches low orbit, so a short pad gains nothing from a better Spaceport beside it.
  - The shipyard views show the slip and the pads side by side and mark the one that limits ship size.

**Research, administrators, instruments, propellant.**
- **Gates**: every v3 building and good is behind a tech except the two precision parts. The new techs cost 1,000 to 5,000 RP times (level + 1) and hang under Industrial Base or Life Sciences.
- **Colony Automation** (`tech-colony-automation`, three levels, `GameEngine/Industry/ColonyAutomation.cs`): 1, the administrator in the city-hall chair does the industry head's work while that seat is empty; 2, the jobs they queue go to the line that makes them fastest, sector and practice included; 3, the work already queued on each line counts too. It writes no bids and starts no building, as colony-administrator.md asks.
- **Laboratory Instruments** (40 precision assemblies + 45 control units + 20 zero-g optics, which are made from zero-g crystal): a lab with a project uses 10 kg a day from its colony and gets 20% more research points. With less than 10 kg in stock it runs as before and uses none.
- **NTP** is 892 water + 1 fissionables for 100 kg, with 792 oxygen kept, in the `chemical` sector. It takes 2,700 kWh a batch (was 1,200 from hydrocarbons), so a refinery makes a little under half as much a day.

Defaults we took:
- The two precision parts are open from the start and only their building is gated.
- Biosolids, population scrap and fertiliser use have fixed shares in code, not tech levels. Fertiliser is worth nothing to a colony that has no farm, so its biosolids stop at 1,000 kg there.
- The surface cap is one number for every body, not scaled by gravity, and covers hulls only.
- Instruments are used up rather than installed, and need zero-g crystal, which gives the crystal a use.

### Polish pass built (23 Dec 2026)

Commits: `ad23c7f3d` (speed, launch fuel, one-click line), `5036fcf37` (power, tanks and prefab infrastructure on parts), `ebeeb016d` (NPC planning), `e963e7e5f` (assay, Luna's slots), `1678c43cf` (kits and scenarios).

Build status: the solution builds with 0 errors. Of 747 focused tests, 732 pass and 15 fail; none of the 15 comes from this pass (nine also fail on an untouched copy of `ee1ddc2f3`, the other six are the Early Tech power sizing tests already in agent-notes). They include 45-day runs of the three test scenarios with nobody short of food, water or power (the flashpoint run without its ships, as the battle steps too slowly), and the hands-off Luna and Earth runs of two and three years. We have not run the full suite or looked at any of this in the GUI. The new tests are in `Pulsar4X.Tests/Industry/IndustryPolishTests.cs`.

**Scenarios and NPC companies.**
- Every company kit holds all eight parts, a Town Treatment Plant (80 t a day), two Water Works and a farm, with 90 days of food and 54 of water. Food and water grow with the number of people a scaled charter sends; before, 40,000 people got the food of 5,000.
- `expanse-flashpoint`: Earth, Mars and Ceres have farms, water (Water Works or ice harvesters), a treatment plant, a warehouse, 180 days of food, 180 days of water (30 on Earth) and stocks of parts and zero-g goods.
- `orbital-strike-qa`: the target colony has farms, Water Works, treatment, 90 days of food, 30 of water, parts and enough infrastructure for its 20,000 people. It also has a fuel tank now. Without one its fissile fuel was never stored, and its reactor ran on nothing once the battery was flat.
- `testing` adds only ships and designs to the Warp Tech start, so it already had the stocks and needed no edit.
- Luna lists its methalox again in both starts. Parts are a colony's own building stock, so automatic listings offer them only in a slot nothing else fills. This holds for every NPC market.

**NPC planning** (`GameEngine/Factions/Ai/SpecialistPlan.cs`).
- A colony puts up a sector's specialist once its plain lines have 15 days a month of that sector's work (queued now plus made last month), one a sector. Its automated jobs then go to that line.
- Hydroponics comes before another farm when food is short and the tech is there.
- With a Spaceport and twice the usual money runway: one Zero-G Module for a faction with labs, and one Orbital Drydock when it holds a hull no ground slip of its own takes. The launch fuel to lift them is stocked like any material.
- A colony that can make zero-g optics, or has some in store, keeps 300 kg of Laboratory Instruments a lab.

**Assay for an NPC buyer.** An NPC buying a scrap or residue lot on a market it does not run compares the ask with what the lot's own blend melts for, and passes by a dearer lot. This applies to its ships and to freight sealing.

**Mechanics.**
- A specialist is a true 1.5x. The line keeps the unused part of a point (`ProductionLine.PointCredit`) for its next batch, and energy follows the job points done.
- Lifting an orbital facility burns the colony's launch fuel for its mass (about 13 kg a kg from Earth), spread over the assembly. With no fuel the job waits and says so ("Not enough RP-1"). A free-standing station stays with [stations.md](stations.md).
- The one-click "queue this input" button uses the automation tiers when an industry head or administrator runs the colony's industry, and the plain fastest line otherwise.
- Power plants and the site batteries are iron, Concrete and parts; the prefab generators and prefab infrastructure are parts only; a fuel farm is structural steel and fluid systems. Solar cells, lithium and graphite stay raw. Masses are unchanged. Fuel and fluid tanks were already on parts.

Defaults we took:
- An NPC declines a dear lot. It does not haggle the ask down.
- Orbital facilities are one of each a faction, not one a colony.
- Company kits hold no zero-g goods, as those are behind a tech.
- The NPC thresholds (15 days of work, twice the runway) are first guesses, if we want to tune them.

Left for later:
- No start or tech unlocks the missile templates (the weapon techs wait on the damage model), so for now a Munitions Plant only has explosives and ordinary factory work to do.
- NPCs do not plan the Advanced Recycler: they queue no residue work for it.
- The refit panel's "Queue the missing parts" button still picks the plain fastest line.

## 8. Part tiers (26 Dec 2026)

Each tier is made from the one before it, and each product needs parts of about its own tier. This section wins over the recipes listed above.

| Tier | Parts | Made from |
|---|---|---|
| 1 Basic | Structural Steel, Stainless Steel, Plastic, Concrete, Power Harness, Light Structure | ores |
| 2 Mechanical | Electric Motor, Fluid System, Pressure Vessel, Heat-Resistant Alloy (`superalloy`) | tier 1 and alloy metals |
| 3 Electronic | Electronics, Control Unit, Magnet Coil (`magnet-coil`) | tier 1, silicon, rare earths, cobalt |
| 4 Precision | Precision Assembly, Advanced Control Unit (`advanced-control-unit`), Carbon Fibre | tiers 2 and 3 |
| 5 Orbital | Zero-G Alloy, Crystal and Optics, Casimir Lattice | a zero-g workshop |

Recipes for 100 kg, in kg:

- Structural Steel: iron 105. No carbon, so a new colony with one iron mine can always make it.
- Electronics: copper 35, plastic 30, silicon 30, aluminium 10. 400 points and 1,500 kWh. It was 5 kg for 100 points and 1,000 kWh, which would have made a Control Unit about ten times dearer.
- Control Unit: electronics 40, power harness 25, aluminium 40.
- Magnet Coil: rare earths 20, cobalt 25, power harness 60.
- Heat-Resistant Alloy: nickel 55, chromium 20, cobalt 15, tungsten 15.
- Advanced Control Unit: electronics 60, control unit 40, rare earths 5.

What uses them:

- Site-built mines, factories, refineries, warehouses, farms, smelters, chemical plants and burning power plants take no Control Units, and no site-built facility takes raw iron. `BootstrapOrderList.IsLocalBulk` leaves Structural Steel out of the haul.
- The Mantle Mine, Seabed Mine, Spice Harvester and the surveyors each have a recipe of their own.
- Magnet Coils: ion and plasma engines, warp, jump and FTL drives, railgun, fusion reactor, gravitational surveyor.
- Advanced Control Units: lasers, beam fire control, active sensors, surveyors, plasma engine, warp, jump and FTL drives, fusion reactor.
- Heat-Resistant Alloy: nuclear thermal and plasma engines, liquid missile engines, both kinds of reactor.
- Every tech that unlocks a product also unlocks the advanced parts it needs.

Costs put right: ship armour is charged in its material; missile parts cost their mass, not twice it; Ordnance Storage scales with its size; the Prefab Power Generator and Prefab Construction Office no longer cost more than they weigh.

### The blocs

Between them the blocs sell every ore the player has a small stock of and no mine for. Each has a trade of its own, on top of the goods they traded before:

| Bloc | Trade | Makes for sale | New buys |
|---|---|---|---|
| Americas Compact | farms and mines | food, nickel, chromium, titanium, lithium, cobalt | Structural Steel |
| Sino-Pacific Coalition | heavy industry | stainless and Structural Steel, plastic, silicon, graphite | nickel, aluminium |
| Euro Consortium | high technology | rare earths, tungsten, electronics, Control Units | aluminium, copper |

The player's own mines give iron, aluminium and copper, and all three have a buyer, as does Structural Steel. Rates are `OutputPerDayPerMillion` in both `colonies.json` files; keep the two in step.

Since the blocs stopped chasing a farm (30 Dec 2026), their own use is what buys iron and copper. Sino-Pacific's 5 t of iron a day was filled from the other blocs' spare piles until about day 70, and the 0.5 t of copper a day that Sino-Pacific and Euro Consortium used only matched what Americas Compact's mines give. Euro Consortium now uses 4 t of iron a day for its own upkeep, and copper use is 1 t a day at Euro Consortium and 0.75 t at Sino-Pacific, so both are bought from about day 20 to 30 on.
