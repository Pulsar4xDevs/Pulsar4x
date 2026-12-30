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

## What a 180-day headless run showed

We ran Warp Tech Start and Early Tech for 180 days (seed 12345, home system focused, stepped 5 days at a time) with an iron, a stainless steel and a consumer goods company chartered by Americas Compact on day 0. No brain faulted and no command was refused.

- **Labs sit idle.** No NPC lab had a tech queued at day 90 or day 180. The blocs spent their two commands a pass on the Economy goal. Luna and Ceres held their labs for the runway guard. The companies researched for about a month before Survive stopped them.
- **Little is built.** Each bloc waited the whole run for materials for City Farms. Luna gave up a second lab after 140 days. Companies queued a farm or two, but no NPC had more installations at day 180 than at the start.
- **Companies lose money on trade.** After 180 days the three companies had 1.7 to 2.5 M of their 5 M left in Warp Tech Start and about 0.7 M in Early Tech. In Early Tech most of that went on hydrocarbons for the thermal plant. In Warp Tech Start the iron company kept buying food. We forced these charters, so there may have been no demand for their goods.
- **Power holds.** Every NPC colony kept a positive power balance.

## Food for the Earth blocs

Jon asked on 30 Dec 2026 that the blocs start with enough food in stock and enough farms to keep it up.

- **Why they were short.** Each bloc has a million people eating 500 t of food a day and started with 15,000 t, 30 days, against the 90 days the bloc's brain wants. Americas Compact's farms also stopped at about 31 days, because its food Make was sized from the 6 t a day it sells. Sino-Pacific Coalition and Euro Consortium had room to grow 180 days, but their spare 100 t a day filled that slowly, and their food row held back only 90 t from sale.
- **Starting data** (Built). In Warp Tech Start and Early Tech each bloc starts with 75,000 t, 150 days. Its food row holds back 60,000 t, 120 days, through `GapPerDay`. Americas Compact's farms now grow up to 150 days and the other two up to 180. We left the farms, water and power as they were: the farms grow 600 to 605 t a day, the Water Works keep the water up, and the plants deliver 69 MW against a demand of about 22 MW. The player's starting colony is unchanged.
- **The brain's farm threshold** (Built). Where a colony's farms feed it, `EconomyPlanner` wants another farm only below three quarters of the food those farms grow up to, if that is less than the profile's days. The farms themselves are unchanged.
- **The same 180-day run again.** No bloc chased a farm. Americas Compact kept 143 days of food and the other two 169. Americas Compact and Sino-Pacific Coalition now waited for a second lab and Euro Consortium for an Electronics Fab, and none was built. Euro Consortium queued a tech on its first pass, the other two on their second. The companies ended with less money (1.3 to 1.9 M in Warp Tech Start), and the Early Tech steel company had no power at day 180.

## Research's own commands

Ada asked on 30 Dec 2026 that Research get commands of its own each pass, as Survive has, so Economy cannot use up the whole budget.

- **The allowance** (Built). Every profile with the Research goal gives it two commands a pass (`ResearchCommandsPerPass`), enough to staff one lab and queue a tech. Research runs after the other goals and neither takes from nor adds to their budget, so it is never passed over. The Survive gate and the lab runway guard still stop it.
- **The same 180-day run again, on top of the food fix.** Every bloc queued two techs on its first pass and had a lab working at day 90 and day 180. By day 180 each bloc had queued three or four techs, and Euro Consortium's second lab was working in Warp Tech Start. The research cost each of Americas Compact and Sino-Pacific Coalition about 1.2 M. Luna, Ceres and the companies were unchanged: the runway guard and Survive hold their labs.

## Open questions

1. **Need-aligned research.** Jon said later. The brain now picks the cheapest tech with a bonus for the profile's categories. Should it pick techs from what the faction's goals need?
2. **Growth goals.** Should Economy add refineries, factories, warehouses and ordinary mines where the margin is best, and should a company grow its own good to meet demand?
3. **Prefab twins.** The brain only uses a prefab for infrastructure, and only when it has no site-only one. Should it fall back to prefab farms and other prefab twins? The prefab infrastructure designs are made for one body each, and the brain takes the first by id.
4. **Own designs.** Catalog designs are granted already researched. Should NPCs design their own components and ships and research those designs like the player (the runtime designer behind `IAiShipDesignSource`)?
5. **Old facilities.** Should NPCs upgrade, recycle or obsolete facilities?
6. **Survey trade.** Should NPCs buy and sell surveys?
7. **Expand.** What should Expand do beyond `CreateColonyCommand` on a surveyed body? Moving ships there is Kepler's area.
8. **Unfocused systems.** Research, industry and construction run at a tenth of their rate in a system nobody watches (agent-notes). NPCs outside the home system grow slowly because of it.
9. **Research's allowance.** Research now has two commands of its own a pass. Should that number differ by profile or difficulty? A bloc wants three techs on each lab, so its queue fills over two passes.
10. **Farms on Earth.** The blocs now start fed. Their people grow about 3% every 90 days, so the farms will be outgrown in time. Should the blocs add smaller farms then instead of a whole City Farms?
11. **Company running costs.** Should the kits' fuel and food be cheaper to keep up, or should the brain buy less of them? These numbers are Tweaker's.
