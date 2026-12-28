# Power: what it shows, in what order, and why

Status: built 2026-12-21 on `ui-work`, **not played**. Same principles as Production, Stock, Market and People.
`Interface/Windows/PowerPanel.cs`.

## What the player comes here to answer

1. **Is anything short of power, and what does it cost?** A short grid slows industry, mining and research.
2. **Where is there room for another facility?** The colony with the most power to spare.
3. **For one colony or ship: what makes the power, what uses it, and in what order is it served?**

## What the old window got wrong

A four-column table (generation, demand, balance) above the old power display: the state was a signed number, the
colony balance left out the grid loss, nothing said what a shortfall costs or what to do about it.

## Layout

- **Headline tiles**: Short of power (how many, the worst named with its state; opens it), Colony grids (used against
  made, and the share in use), Most spare (the colony with the most headroom), Batteries (charge across every grid).
- **Grid list**: chips All / Short / Colonies / Ships with counts; one tile per grid, worst first: colony or ship glyph,
  name, its state in words (grey "Fully powered" when fine, yellow when batteries cover or it is charging, red when
  short), a hairline of the share served, the balance on the right. Beside the chosen grid when wide, above it when
  narrow.
- **Chosen grid**: name, kind and system, the state as a pill; Makes, Uses, Balance (after grid loss for a colony),
  Batteries. When short, a callout with what goes short first and the fix (build a plant: Open Production; for a ship,
  refit or reorder). Charging ships say the loads are waiting for the batteries, not short.
- **Its power display** in a card: summary, history, priority order (drag), plants or sources, storage, ship loads.
  Not rebuilt yet: the insides keep their own rows and bars.

Autotest (`--dev-autotest-ui-frame`): 18 power, 18b wide, 18c a ship.
