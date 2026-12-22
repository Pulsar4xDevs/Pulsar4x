# The person chooser: seating a captain, a head, a scientist

Status: built 2026-12-21 on `ui-work`, **not played**. `Interface/Windows/PersonAssignmentWindow.cs`, shared by every
seat: captain, flag officer, administrator, industry head, market head, lab scientist. Callers are unchanged; the post
is read from the chooser's title (`PersonJob`), or passed.

## What the player comes here to answer

Who is best for this post, and what do they bring to it? The old chooser was a list of names with everything in a hover.

## Layout

- **Header**: the post ("Captain of Starship I") and who holds it now, or "Empty seat" in yellow; a line on which skills
  the post uses and what they do ("Nav leads warp drops onto the target, Survey finishes surveys faster…").
- **Candidates, left**: search, and Best fit / Name. Best fit ranks by the post's skill points (the first counts most),
  bonuses for a scientist or administrator, rank for a flag officer, then experience. One row each: portrait, name,
  rank and "free" (blue) or "now Captain of X"; on the right the post's skills as small bars with points (the first
  bonus for a scientist; rank for a flag officer). "best fit" in green beside the leader when someone stands out.
  The best fit is chosen when the chooser opens, so seating them is one click.
- **The chosen person, right**: portrait, name, rank and kind, Free or Now …, Best fit; "Seating them here leaves X
  empty" in yellow when they hold a post; FOR THIS POST: each of the post's skills as a bar with points of cap, the
  multiplier and what it does; a flag officer's rank and the reach it gives; bonuses; other skills (grey); skills known;
  experience.
- **Footer**: "Seat Varix Tark" (blue), "Empty the seat" when someone holds it, Cancel. Double-click a row seats at once.
- The administrator's "hire a candidate" table stays under the list.

Tutorial targets `assign-person` (each row) and `assign-confirm` (Seat) are unchanged.
