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
- With no Make, today's behaviour stays, old IndustryMax caps included.
- A paused mine, air separator or ice harvester draws its idle share, in proportion when only some outputs are paused. Farms already draw the idle share. Pumps and treatment keep running.
- "Reset to admin" works whether or not the administrator manages the warehouse. With no recommendation it removes the rule.
