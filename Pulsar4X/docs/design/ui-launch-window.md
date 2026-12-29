# Launch window

Split out of Production's Facilities page on 2026-12-28 (`LaunchPanel.cs`). Production builds the hulls; Launch gets them to
orbit. A docked function window like the others, drawn with `Widgets/Kit.cs`.

**Places**: every colony or ship of yours with a launch pad or a Spaceport, a shipyard on the ground (its hulls need a pad),
or a finished hull waiting (`LaunchPanel.Launches`). A place with a held launch or a hull that cannot launch needs you.

Top to bottom, for one place:

- **Headline tiles**: Launch pads (free of total, held), Waiting to launch, Largest ship from here (what limits it; on hover the slip
  and pads as bars, and what to build for more: `LaunchLimitUi.Tooltip`),
  Launch fuel in store (all the fuels the pads burn; on hover the mass each fuel's stock lifts, as bars).
- **Finished hulls waiting to launch**: each with why it cannot go, or that it takes the next free pad.
- **Launch pads**: a tile each, with its status light and three lines. None: a yellow callout.
  - Capacity: the heaviest ship it lifts here.
  - Next Launch: the date of the daily run that sends its next ship up (`LaunchComplexProcessor.NextLaunches`), "Available"
    with none due, or why the ship on it is held. The ship's name and the hour are in the tooltip.
  - Fuel: a drop down that sets this pad's launch fuel alone (`SetLaunchPadFuelCommand`), and how much of it the colony has. A
    pad has no tank: every pad burns from the colony's store.
- **What limits ship size**: the ground slips, the pads and the climb, the capping one in yellow.
- **Spaceport**: the cargo fuel (picking one sets every pad too), what it burns up and down a tonne, and the Spaceport's look on the map.

**Ways in**: the function bar (key 8), the Launch pads tile on Production's board, **Open Launch** on its Facilities page, and
the Launch tile on a colony's card.

## Function bar order

The bar is in four groups with a line between them (`FunctionBar.Group`). Keys follow the order: 1 to 9, 0, -, =, [.

| Group | Functions |
|---|---|
| Colonies | Production 1, Mining & Survey 2, Stock & Logistics 3, Power 4, People 5 |
| Money | Market 6, Finance 7 |
| Forces | Launch 8, Fleets & Orders 9, Defence 0, Ground Forces - |
| Knowledge | Research =, Design [ |
