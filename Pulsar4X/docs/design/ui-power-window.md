# Power: what it shows, in what order, and why

Status: built 2026-12-21 on `ui-work`; made plainer 2026-12-29. **Not played**. Same principles as Production, Stock, Market and
People. `Interface/Windows/PowerPanel.cs`, `ColonyPowerDisplay.cs`, `ShipPowerDisplay.cs`; the shared drawing is
`Widgets/PowerCards.cs`, the states and all the wording `Widgets/PowerPicture.cs` (ImGui-free, tested by `PowerPanelTests`).

## What the player comes here to answer

1. **Is there enough power, and how much is spare?** One sentence and one bar.
2. **If not, what do I do about it?** Fuel, another plant, batteries, or another order.
3. **What makes it and what uses it?** For one colony or ship.

## What the window before it got wrong

It read as if for an electrician. The same figures stood there two or three times under other names (Makes / Generation, Uses /
Demand, Balance / Available / Running at / Potential); battery charge and discharge were rows among the consumers; the bars were
all full and green, so they said nothing; and the history marked days the batteries carried as shortfalls.

## The words

"Makes", "uses", "needs", "to spare", "missing". Not generation, demand, load, potential, balance, dispatch or grid. Figures have
three digits at most (`PowerWords.Kw`), and times one unit ("6.8 years"). Batteries are given as time ("could run everything here
for 17 hours"), with the energy only in the hover.

## Layout

- **Under the title**, when nothing is short: that, and the colony with the most to spare (where a new facility goes best). When
  something is, the place switcher says how many need you and the worst stand as tiles.
- **How it stands**: name, state pill, the sentence, and the bar. The bar is what the place can use (a colony's after grid loss,
  which its hover explains), filled as far as it is used, the rest to spare. When there is not enough, the bar is what it needs and
  the missing part is striped: red when it is missing, teal when the batteries give it. Under it, only when it would not be
  enough, what everything running at once would need. Then what to do, when something is wrong: a plant without fuel asks for fuel (Open Stock), a shortage for a plant
  (Open Production), dark nights for batteries.
- **Production** and **Consumption**: the heading alone, then a graph with a line for each entry of the list under it, then the list.
  The dots of the list are the graph's key, so there is no other. Pointing at an entry draws its line out and dims the rest; pointing
  at the graph gives a day's figures. No captions: neither card explains itself in words.
  - Production lists each plant (what it makes of what it can, how long the fuel lasts, day or night for solar), then the batteries,
    whose line is what they gave. An empty battery says what fills it: on a colony only spare solar power does.
  - Consumption lists each group, first in line on top, with its share of all use as a bar. The graph shows what a group got, so a
    shortage is a line that falls; the day's hover adds what went without. **Change order** turns the list into the priority order to
    drag, under the same graph; Usual order puts it back.

The history behind the graphs: a colony keeps each plant's and tier's kW in its daily sample (`ColonyPowerSample.Made_kW`, `Used_kW`,
90 days, rolled up with the rest). A ship keeps ten days of stretches (`ShipPowerLog`): a steady ship is one, and changes within an
hour are one, so a warp bubble's second does not dwarf the graph. Samples from before they were kept are not drawn, so an old save
has no graph until two days have passed. An asteroid miner's digs are not kept, so Miners has no line.

States: Enough power, Charging (a ship filling its batteries before anything else), On batteries (they can cover all that is
missing), Short at night (enough over the day, but solar farms stop), Short of power, No power. A colony on its batteries needs you; a
ship on them is only under way.

The fleet window's Power tab shows the same page for a ship.

Autotest (`--dev-autotest-ui-frame`): 18 power, 18b wide, 18c a ship. Pictures without the game: `PowerPanelTests.Draw` and
`DrawTrouble` (explicit), into the folder in `PULSAR_SHOTS`.
