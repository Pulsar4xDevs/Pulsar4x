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

## Fluid tank contents and the short fluid (30 Dec 2026)

Jon: "maybe the individual tanks should show how full they are and of what". At Red Coast Base the warning said the tanks were 86 % full and blamed waste water and oxygen, while the warehouse showed 22 %. The real cause was water: oxygen (312 m³) had taken the 5,000 m³ tank, leaving water the three 100 m³ tanks.

### What each tank holds

The engine keeps one amount per fluid, not per tank, so we derive one allocation (`FluidTanks.Allocate`) by the rules of `FluidTanks.Room`. The rules themselves are unchanged. Fluids go in id order, the order `Room` places the other fluids in. Each fluid fills the tanks set to it first, smallest first, then takes Any tanks as `Claim` picks them (now shared through `Pick`). Tanks of equal volume go by instance id. A fluid that no longer fits (a tank was set to another fluid or lost) overfills the last tank it took, or is left unplaced when it took none.

A fluid's usable room is what it holds, plus the free room of its own tanks, of the tanks set to it and of the Any tanks nobody holds, no more than the store's free volume. That equals `Room` for every fluid whose tank did not change which tank a fluid of higher id takes, and always for the highest id. We cannot match it for every fluid at once, because `Room` places each fluid after all the others. Example: tanks 100, 100 and 5,000, holding 150 m³ of one fluid and 50 m³ of another. The first fluid takes both 100s and the second the 5,000, so the first can use 200, while `Room` gives it 5,100 (pinned in `FluidTankContentsTests`).

### What the warehouse shows

- `FluidTankView` has `HeldGoodId`, `HeldGoodName`, `HeldM3` and `FillFraction`. The "Fluid tanks" table has a new Holds column, filling the available width: a label such as "Water 58.3KL (58%)", "Empty" or "(over full)", with a fill bar under it. Labels and tooltips use the same units as the rest of the panel. The tooltip of a partly filled tank says its spare room only takes more of that fluid until it is emptied.
- `CargoTypeStoreView.FluidRooms` has one entry per stored fluid, shown above the tank list as a fill bar with its name and amounts above it, e.g. "Water", "258.3KL / 300KL". The bars wrap onto another row in a narrow panel. A fluid at the warning's early level (85 %) or more has its bar in the warning colour. Its tooltip says what holds the tanks it cannot use.
- The overall percentage is unchanged. The allocation is computed once per fluid store per projection.

### The warning

When one fluid gives the store's fill, the warning names it in the title and body. It gives what that fluid holds of what it can use, what holds the other tanks, and the store's overall fill. The overall fill is left out when it shows the same percentage. For a fluid other than waste water it suggests more fluid tanks. It suggests setting a tank's Stores to that fluid only when doing so would be accepted and give it more room. Otherwise, when another fluid crowds it out, it suggests reducing that fluid and then setting the freed tank to the short one, and lowering that fluid's Make slider.

A fluid counts as crowding it out when, with that fluid's shared tanks free, the short fluid would be under the early level. The waste water explanation and suggestions, and the administrator's forced review of the waste water Make, now come only when waste water is the short fluid or crowds it out in this sense. Waste water in a tank set to it never triggers them. With no one fluid giving the fill, we keep the old "largest fluid" rule. It is still one message per fill.

## First fluid tanks warning: a one-off lesson (30 Dec 2026)

Jon: "can we do something that's a tutorial if the fluid warning comes up the first time? have it get you to expand that fluid tanks". The first fluid tanks warning of a game also brings one Tutorial briefing from the colony's administrator, "Fluid tanks hold one fluid each": "Each fluid tank holds one fluid at a time, so one fluid can run out of room while the tanks as a whole still have space." It outlines Stock & Logistics, then the colony in the place switcher, then the folded "Fluid tanks (N)" list. Opening the list, or finding it open already, finishes the lesson; there is no step after it. "Skip lesson" ends it.

How it is built:

- `TutorialLessons` (GameEngine/Comms) is a small registry of one-off lessons, apart from the first-steps tutorial and its step index. Each faction keeps `FactionCommsDB.Lessons` (lesson id to state, the colony it is about and its message), saved with the faction. A lesson with an entry is not asked for again, so it is once per game. If we want another event lesson, we add a `TutorialLesson` (text, targets, an "applies" rule) and call `TutorialLessons.Request` where the event happens.
- `ColonyStorageWarning.Warn` asks for the lesson after it posts a fluid tanks warning. No other store asks for it.
- While the first-steps tutorial runs, the lesson waits. `TutorialLessons.Check` runs on every clock advance and after every command, so it shows as soon as the first steps are finished or skipped, paused or not. It is shown when the first steps were skipped or never started, too.
- The client outlines the lesson's targets with the same `TutorialHighlight` path as a first-steps step (`CommsSnapshot.LessonId` and `LessonTargets`; a step's targets come first). The list reports `fluid-tanks:<colony>`, and `TutorialHighlight.Opened` counts an outlined list that is open as clicked. The client then sends `FinishTutorialLessonCommand`.
- The warning's "Show <colony>" button selects that colony on the map, and the Stock & Logistics button opens on the selected colony, so both lead to the colony the outline names. The list is at the top of the colony's warehouse card. An outlined target cut off by its window is scrolled into view, as for any step.

Defaults we chose:

- The lesson is one Tutorial briefing, not another alert, and is not marked NEEDS YOU. Like other briefings it has no Show button, and no Acknowledge either: doing what it asks, or "Skip lesson", ends it.
- The "Show Tutorial Briefings" setting does not stop the lesson. Turning that setting off skips the first steps, and the lesson is still shown then.
- If the warning clears or the colony is lost while the lesson waits (before it was ever shown), another colony with a fluid tanks warning up takes it. With none, it is forgotten, so the next fluid tanks warning brings it. If that happens while the lesson is up, it is put away with no message and does not come back.
- A save made before the lesson existed, or one whose fluid tanks warning was already up, gets the lesson when it is loaded, if one of our colonies has a fluid tanks warning up and the lesson has no record yet. The check runs when the client first gets the faction's comms, on every clock advance and after every command.
- If the first steps start while the lesson is up (the lesson was shown before they began), the lesson steps aside: its briefing is put away and it waits. It comes back, with the same briefing, once the first steps are finished or skipped.
