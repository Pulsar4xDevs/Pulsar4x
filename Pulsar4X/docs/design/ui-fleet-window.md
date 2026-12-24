# Fleets & Orders: what it shows, and why

Status: first pass built 2026-12-21 on `ui-work`, **not played**. `Interface/Windows/FleetWindow.cs` and
`FleetWindow.Shell.cs`. The frame, the list, the selection's card and the Summary pages are on the kit; the order queue,
the order editors (Move to, surveys, goods, bootstrap, wait…) and the Crew, Power, Fire Control, Sensors, Standing
Orders and Log tabs keep their own displays inside kit panels (`Kit.PushInherited`). Tutorial targets are unchanged.

## Layout

- **Header**: "Fleets & Orders" and New fleet (in the system on the map).
- **Headline tiles**: Ships (in how many fleets, how many unassigned), Idle (no goal and nothing queued: the first
  named, click to open it), No captain (plotted moves only), Under-crewed (top up at a colony). Each opens the first.
- **List**: the fleet tree (drag, drop, right-click and double-click rename as before) as a kit table: small-caps heads,
  taller rows, the whole row lit when chosen; Where, Now (idle in grey, holding yellow, failing red) and Queued; "no
  captain" and "crew" as pills; the flagship named "(flagship)", not "(F)".
- **Selection card**: glyph, name, design · fleet · where; "Now: Move to Luna  active" or "Idle: nothing queued"; the
  ship's captain on the right as a portrait and a button, "Seat a captain" in blue when the chair is empty. A fleet shows
  its Flag Officer there instead ("Seat a Flag Officer", or a greyed "No Flag Bridge"), never the flagship's captain.
  The captain moved here from the Orders pane and the Summary so it is always in reach; `captain-seat` is on it.
- **Orders in two clicks**: the card carries the common verbs, on every tab: Move to, Survey (geo and grav), Refuel at,
  Jump (when it can), Mine (one click), and More orders (the Orders tab). A verb opens a target list under it: a search
  field with the focus, planets out from the star with their moons and colonies indented under them, a hint beside each
  ("Here", "Same sphere"), asteroids and comets only when searched for. A click on a target is the order, with the
  default trip (best window, circular arrival). Ship or fleet: whichever is selected. An empty chair plots: Move to
  sends a plotted trip, and Survey and Refuel open their plotted editors on the Orders tab. A verb the unit cannot take
  is greyed with why. Selecting a unit, then verb, then target: the order is given without opening a tab.
- **Summary, ship**: Δv (of full tanks), Power (state in words, served of demand), Crew, Cargo; Command (level, reach,
  limit, flag bridge); Cargo with Transfer cargo; Components with how many work.
- **Design card** (ship Summary, under the tiles): what the design makes the ship, in groups side by side — Hull (dry
  and loaded mass, size, armor, components), Drive (thrust, acceleration at today's mass, exhaust velocity, Δv on full
  tanks, tank size), Warp and jump (top warp speed, heaviest hull the jump drive takes), Power (generation, what every
  load needs, batteries), Crew and holds (crew needed, berths, officer seats, each hold's volume), Role and cost
  (weapons, surveys, mining, construction bay, credits and industry points to build one). The design's name and version,
  "obsolete" in yellow. Each figure has a hover saying what it means.
- **Summary, fleet**: Ships, Idle, No captain, System (shows it on the map); Command; the ships as rows (open one).

Next passes: the Orders tab's three panes (queue, give order, editor) as kit lists, the Move to target list (§4.8 of
the plan), Bootstrap and Standing orders as table editors, wide mode as one table of every ship.

Autotest (`--dev-autotest-ui-frame`): 08 orders, 09 wide, 10 ship summary, 10b fleet summary; the tutorial run's
survey, captain and refuel shots.
