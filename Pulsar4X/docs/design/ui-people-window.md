# People: what it shows, in what order, and why

Status: built 2026-12-21 on `ui-work`, **not played**. Same principles as Production, Stock and Market: hierarchy first,
pages, state in words with the fix beside it, the kit. `Interface/Windows/PeoplePanel*.cs`.

## What the player comes here to answer

1. **Which seats are empty, and who can fill them?** Every administrator, industry and market head, captain and lab
   scientist, filled from here.
2. **Who is in my service?** Each person's rank, post, experience, skills and bonuses.
3. **Is each colony staffed and fed?** Jobs filled, food and water, satisfaction.
4. **Crew and officers:** the crew pool, the academy, candidates to hire, the crew market.

## What the old window got wrong

- Posts as a four-column table with "empty" in red and Fill / Change sending you elsewhere (a captain to the fleet
  window, a scientist to Research); the industry and market seat opened a second panel under the table.
- The roster was the Commanders window pasted in, with a 2010s person card.
- Workforce and crew as a colony table above the colony's old display, with no figure said in words.

## Layout

- **Header**: title and a Posts · N empty | Roster · N | Workforce | Crew & training switch.
- **Headline tiles**: Empty posts (the first named, "and 3 more"), In service (how many are free to seat), Workforce
  (staffed across colonies, or the colony most short), Food and water (the least supplied colony in days, Short in red
  with the colony's state). Each opens its page on the colony it names.
- **Posts page**: an Empty card (yellow edge) above a Filled card. An empty row leads with the job ("Industry head"), then
  where, "empty", and what goes undone ("Nobody queues short inputs or works the Make rules"); a filled row leads with
  the person. Fill / Change opens the right chooser here (administrator, industry and market head choosers; the shared
  person chooser for captains and scientists), greyed with the reason when a ship cannot take a captain. The chevron
  goes where the post's work is (the ship, Research, the colony's Production or Market).
- **Roster page**: chips All / Free / Officers / Scientists / Civilians with counts, and Recruit. The chosen person's card
  (portrait, name, rank and kind, post or "Free to seat", experience, service, time in rank, skill domains as bars,
  skills, bonuses), and the list beside it when wide (above it when narrow).
- **Workforce page**: a chip per colony (yellow when short of staff, food or water); tiles Staffed, Civilians (and
  wages), Food, Water ("Self-supplied" when the world provides it); a red callout with what a shortage costs and Open
  Stock & Logistics; satisfaction; then the colony's jobs, wages, consumption, tiers and facilities (the existing
  workforce display, in a card).
- **Crew & training page**: a chip per colony; tiles Crew pool, Naval academy (seats in use), Candidates; then the
  existing crew pool, recruitment, academy and crew market display, in a card.

Not rebuilt yet: the insides of the workforce and crew displays (`ColonyWorkforceDisplay`, `ColonyStaffingDisplay`) keep
their own tables and widgets, only restyled frames.

Autotest (`--dev-autotest-ui-frame`): 16 posts, 16b roster, 16c workforce, 25 crew.
