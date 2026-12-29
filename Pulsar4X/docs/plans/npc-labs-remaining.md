# NPC labs and industry: what remains

Status: this pass is built, 30 Dec 2026, branch `progex/npc-labs-20261230` (from DevBranch `2639226ff`). We wrote this to replace the stale 2 Dec 2026 NPC labs to-do list, which was kept outside the repo.

Jon's ruling of 2 Dec 2026 still holds: NPCs use the player's rules, with the same research pace and cost and no NPC-only shortcuts. The faction brain's decisions of 18 Dec 2026 ([ai-faction-goals-proposal](ai-faction-goals-proposal.md), section 8) say the same and add a lab runway guard.

## What we have already built

- **Real labs.** NPCs queue research on their own labs and pay the player's lab costs. `ResearchPlanner` staffs empty chairs and keeps the queues filled while the money lasts. `NpcGeoPlan.ResearchStep` does the geo-only version for a faction without a brain.
- **Real construction.** Buildings go on the colony's construction site and are paid for with materials in the warehouse. `EconomyPlanner` raises Make targets and market buys for what is missing and gives a building up when the wait is too long.
- **Company kits.** Every kit has a construction site, a lab and the facility its output needs. Chartered companies run `NpcEconomy`.
- **Luna Concord and Ceres Depot** have a lab and a construction site and run `NpcEconomy`.
- **Faction goals.** Most of the old "Session D" list is now the faction brain in `GameEngine/Factions/Ai/`: Survive (lab runway guard, food and water), Economy (infrastructure, farms, labs, a shipyard for prospecting, specialist and orbital facilities, geo stations and mines), Research, Explore, Expand, Defend, Raid and Prospect.
- **Crate path.** `EconomyPlanner.Queue` already sends a prefab design to a production line with `AutoInstall`, so the finished crate goes on the installation queue.
- **Crust Surveyor.** `NpcCatalogDesigns.GrantMissing` already grants the Crust Surveyor to a company that inherited its template.
- **Construction holds above the kit stock.** `FactionSpawner.RequestHold` raises a stock rule's Max along with its MarketMin, so the hold is not refused.
- **Visibility.** Jon decided on 18 Dec 2026 (Q8) that AI decisions show only in the dev panel and the SpaceMaster log.

## What this pass does

1. **Surface Surveyor for chartered companies** (Built). `GrantMissing` left out the Surface Surveyor (`geo-surveyor`), which `ResearchProcessor` grants to any faction that unlocks it. We add it to the catch-up list.
2. **Crate path, finished** (Built). While a prefab was still being made, the colony's construction queue was empty, so the next pass could start another building. We count a factory job that will be installed as a busy site. We also send prefabs through the player's installation queue (`AddToConstructionQueueCommand`), which mounts a crate already in the warehouse or has the industry head make one on the best line. A colony with no industry head keeps the direct factory job.
3. **Power check for every kit** (Built). A test puts up every company kit of Warp Tech Start and Early Tech at the largest scale a charter funds and checks that its plant covers every facility working at once. The heaviest, manufacturing, draws 27 MW of the 69 MW its plant delivers.

## What remains

- The Economy role list in the proposal also names a refinery, a factory and a warehouse. We do not build those yet.
- Companies have no goal of their own that sizes their capacity to the demand for their founding good.
- We do not recycle or replace old facilities.
- NPCs do not trade surveys.
- The fallback `NpcGeoPlan.TryQueueBuild` only assembles site-only designs. Every geo station and layer mine is site-only, so we left it as it is.

## Open questions

1. **Need-aligned research.** Jon said later. The brain now picks the cheapest tech with a bonus for the profile's categories. Should it pick techs from what the faction's goals need?
2. **Growth goals.** Should Economy add refineries, factories, warehouses and ordinary mines where the margin is best, and should a company grow its own good to meet demand?
3. **Prefab twins.** The brain only uses a prefab for infrastructure, and only when it has no site-only one. Should it fall back to prefab farms and other prefab twins? The prefab infrastructure designs are made for one body each, and the brain takes the first by id.
4. **Own designs.** Catalog designs are granted already researched. Should NPCs design their own components and ships and research those designs like the player (the runtime designer behind `IAiShipDesignSource`)?
5. **Old facilities.** Should NPCs upgrade, recycle or obsolete facilities?
6. **Survey trade.** Should NPCs buy and sell surveys?
7. **Expand.** What should Expand do beyond `CreateColonyCommand` on a surveyed body? Moving ships there is Kepler's area.
8. **Unfocused systems.** Research, industry and construction run at a tenth of their rate in a system nobody watches (agent-notes). NPCs outside the home system grow slowly because of it.
