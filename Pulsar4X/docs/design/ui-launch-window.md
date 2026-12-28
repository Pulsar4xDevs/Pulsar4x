# Launch window

Split out of Production's Facilities page on 2026-12-28 (`LaunchPanel.cs`). Production builds the hulls; Launch gets them to
orbit. A docked function window like the others, drawn with `Widgets/Kit.cs`.

**Places**: every colony or ship of yours with a launch pad or a Spaceport, a shipyard on the ground (its hulls need a pad),
or a finished hull waiting (`LaunchPanel.Launches`). A place with a held launch or a hull that cannot launch needs you.

Top to bottom, for one place:

- **Headline tiles**: Launch pads (free of total, held), Waiting to launch, Largest ship from here (and what limits it),
  Launch fuel in store.
- **Finished hulls waiting to launch**: each with why it cannot go, or that it takes the next free pad.
- **Launch pads**: a tile each, with its status light, what it lifts and the ship on it. None: a yellow callout.
- **What limits ship size**: the ground slips, the pads and the climb, the capping one in yellow.
- **Spaceport**: the launch fuel, what it burns up and down a tonne, and the Spaceport's look on the map.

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
