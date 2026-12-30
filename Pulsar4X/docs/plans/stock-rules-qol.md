# Stock rules improvements

We want the administrator's stock rules to be useful at once, to show who set each rule, and to have mines and other producers that run on their own follow the Make slider.

## What we build

1. **Administrator targets at once.** Turning on "The administrator sets the rules" runs the administrator straight away, so the rules show while the game is paused. It looks at every good the colony holds, makes or uses (`WarehouseAdmin`).
2. **Who set each rule.** The goods table and a good's page tag each rule "Admin" or "You". A rule we set ourselves shows the administrator's recommendation as faint rings on the slider, and "Reset to admin" hands it back and applies that recommendation at once. The recommendation changes nothing and is kept until the day or the rules change.
3. **Passive producers follow Make.** They pause at Make and resume below it (`StockRules.PassiveCap`, `PassiveStock`).

## Passive producers

| Producer | At Make |
| --- | --- |
| Mines | Stop exactly at Make. A by-product over its Make is thrown away and the main output goes on; a by-product stops with its main output. |
| Farms | Stop exactly at Make. |
| Water buildings | Store up to Make. Pumps and moisture harvesters still give people their spare water. |
| Waste water | Kept up to Make. |
| Air separation | Each gas kept up to its own Make. |
| Biosolids (fertiliser) | Kept up to Make; treatment goes on. |
| Scrap and residue | Over Make goes to the dump. |
| Policy row output | Already stopped at Make. |

Recipe by-products, sifting and recycling are industry jobs we queue on purpose, so we leave them alone.

## Defaults we chose

- Player colonies only. The gate is `StockRules.UsesPlayerStockRules`.
- Buy only for real needs: food and water reserves, 30 days of the people's goods, plant fuel, demand rows, and queued job inputs the colony cannot make.
- Make for every good made passively and every material a line here can make. Components get a Make only as queued inputs. Goods we cannot make and do not need get no rule.
- Make is 75 days of a passive producer's output plus 30 days of use and queued inputs. Food and water keep their population reserve. An industry material keeps 7 days of its line's output, or last month's output if more. Make is at least twice Buy.
- No new selling. An administrator rule with no Sell only buys.
- Each store's free room is shared fairly, Buy needs first.
- With no Make, today's behaviour stays, except that an old IndustryMax on a good whose Recycle slider we hide does nothing (below).
- A paused mine, air separator or ice harvester draws its idle share, in proportion when only some outputs are paused. Farms already draw the idle share. Pumps and treatment keep running.
- "Reset to admin" works whether or not the administrator manages the warehouse. With no recommendation it removes the rule.

## Waste water and the Recycle slider (30 Dec 2026)

Jon: hide the Recycle slider where it is only a leftover storage cap, explain waste water in the full-tank warning, and have the administrator set the waste water Make low enough that it never warns, or suggest it when the administrator is not in charge.

### Recycle slider

On player colonies we hide the Recycle (IndustryMax) slider for goods whose Make now sets where they stop (`StockRules.LeftoverIndustryMax`, projected as `StockRuleView.IsRecyclable` through `StockRules.ShowsIndustryMax`):

| Good | Recycle slider | Why |
| --- | --- | --- |
| Water, waste water | Hidden | Only a storage cap; Make sets it. |
| Air separation gases | Hidden | Only a storage cap; Make sets it. |
| Biosolids (fertiliser) | Hidden | It already had no slider (`HasIndustryMax` was false), but `Fertiliser.Cap` still read a stored IndustryMax. Nothing is recycled. |
| Scrap, residue | Hidden | Above the cap they go to the dump; that is not recycling, and Make already sets the same line. If we want a separate "dump above" bound later, we would add it as its own control. |
| Components, installations | Shown | Recycled above it. |
| Regolith | Shown | Sifted above it. |

The client draws the handle, its tag, "Clear Recycle" and the tooltips from `IsRecyclable`, so nothing in the client changed. NPC colonies keep the slider and their IndustryMax caps.

A hidden good's stored IndustryMax is ignored when it is read (`StockRules.IndustryMax`): water ceiling, waste water cap, gases, biosolids, dumps, the administrator's wants and the projected rule (shown as null). We keep the saved value and do not refuse it in `SetRange`; the next edit from the client, or the administrator's next pass on its own rule, writes it out.

### Full-tank warning

When the store is the fluid tanks and waste water is its largest fluid, or as full as the store, the warning adds where waste water comes from (the people's water, troops included, and the farms' irrigation, with the day's amount), what the treatment plants turn back into water (or that there is no plant), that overflow is let go with no harm, and that it can crowd out other fluids in shared tanks. No industry makes waste water today, so the text does not say so. Then:

- Administrator in charge of the waste water rule ("The administrator sets the rules" on, rule not ours): it runs its review at once and says the Make it set. Action hint: nothing to do for the waste water.
- Administrator off: suggest lowering the Make slider in Stock & Logistics, or turning on "The administrator sets the rules".
- Our own rule: the administrator leaves it alone and suggests lowering the Make slider, or "Reset to admin".

It is still one message per fill, posted until the store falls below `RearmFill`.

### The administrator's waste water Make

Make = min(the old target: 30 days of treatment, or 5 days of waste with no plant; 70 % of waste water's tank room), but never under 2 days of waste water output (`WarehouseAdmin.WasteFillShare`, `WasteMinDays`). The room is what waste water holds plus its free room, so it does not change with how much is held, and the Make stays the same from one pass to the next.

- 70 % is under `RearmFill` (75 %), so waste water held at its Make never reaches the early (85 %) or full (99 %) warning, and a warning posted before the cap took hold is cleared once it settles. Below 50 % the projection warning could not fire at all, but the buffer would be smaller than we need.
- Waste water is stored before treatment each day, so a cap under one day's output throws water away. Two days give some margin for growth between the administrator's 10-day passes. When 70 % of the tanks is less than two days, the two days win, and the warning may come. That is right, because the tanks are too small.
- If other fluids share the tanks and the store is short of room, the fair share can still give waste water less than two days. We left that as it is.
