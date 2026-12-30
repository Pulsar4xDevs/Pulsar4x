# The entity card: a glance at whatever is selected

Status: built 2026-12-21 on `ui-work`, **not played**. `Interface/Windows/EntityCard.cs`.

## Where

The screen's bottom-right corner, flush with the right edge and above the log when it is open, under the Navigator: the
two share the right edge as a stack. The card slides in from the edge, hugs its content and grows upward (measured each
frame, pinned to the bottom). While it shows, the Navigator stops just above it and its tree scrolls
(`EntityCard.ScreenTop`); the card stops 220 px under the status strip so the Navigator keeps its search, chips and a
few rows, and scrolls past that. Wide panels, the docked tools and the designers still cover it.

## What it answers

What is this, how does it stand, and where do I go to act on it. The full story lives in the function windows; the
card is a glance and a door.

Every card, top to bottom:

- **Head**: the kind's glyph in its colour, the name, and a line saying what and where ("Starship · orbiting Earth",
  "Moon of Jupiter", "Colony on Earth", foreign owner after). Zoom, follow, keep and close as icons on the right.
- **State**: one line in words with a dot; grey when all is well, yellow or red with the problem named.
- **Figures**: three to a row, a small label over the value. One that names a place (Orbits) selects it on click.
- **Kind parts**, below.
- **Verbs**: the button that opens the full window, then Site layout and Log where they exist. Log swaps the card's body
  for the ship's or colony's log, with Back to overview. A jump point has "View (system)", which shows the system on the
  other side with the paired jump point selected; "Leads to an unexplored star", disabled, while we do not know that
  system (no ship of ours has been through yet).

By kind:

| Kind | State | Figures | Then |
|---|---|---|---|
| Ship | goal or order with its status, idle, refit, being taken apart, automated | captain, crew, power; fuel (tanks only), Δv, cargo hold (holds only, `ShipHolds`); condition as a status label (Intact, Worn, N parts down, Crippled, Disabled) | **Give orders** (Fleets & Orders), or Inspect for others' ships |
| Colony | "2 things need you: a job is short, 2 posts empty", or "Running: nothing needs you" | people, power balance, output | administrator; a tile per function (Production, Mining, Stock, Market, People, Power) with its state, one click opens it here |
| Planet, moon, asteroid | your colony here, or the survey in words ("Not surveyed: send a ship with a geo surveyor") | gravity, surface, day, mass, radius, orbits | the survey tree with Colonize; colonies here as tiles; atmosphere and minerals folded |
| Star | habitable zone | class, surface, luminosity, best solar wavelength, age, mass, radius | |
| Person, contact, debris, salvage | their existing displays, restyled | | |

A planet with your colony shows the colony as a tile, not its functions: one click opens the colony's card and its
function tiles, a second opens the function.

Tutorial targets kept: `card-zoom`, `card-pin`, `card-colony` (the colony tiles), `card-colonize` (survey tree),
`card-fleet` (Give orders).
