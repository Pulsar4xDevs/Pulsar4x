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

- **Header**: title and a Leadership · N empty | Roster | Workforce | Crew & training switch. The count shows only when a seat
  is empty. No tiles above the pages: the alerts on the status strip say when a colony is short of food or water, or a post
  is empty.
- **Leadership page**: a card per kind of post (administrators, industry heads, market heads, captains, scientists; yellow edge
  when a seat is empty) with its jobs always listed under the name, nothing to open. A job keeps its place: where it is
  ("Earth HQ"), over the person who holds it or "Seat is empty" in amber. What an empty seat leaves undone is in the hover.
  Past six jobs the list scrolls, with a search and the empty seats first. Fill / Change opens the right chooser here,
  greyed with the reason when a ship cannot take a captain. The chevron goes where the post's work is (the ship, Research,
  the colony's Production or Market).
- **Roster page**: chips All / Free / Officers / Scientists / Civilians with counts, and Recruit. The chosen person's card
  (portrait, name, rank and kind, post or "Free to seat", experience, service, time in rank, skill domains as bars,
  skills, bonuses), and the list beside it when wide (above it when narrow).
- **Workforce page**: a chip per colony (yellow when short of staff, food or water); tiles Staffed, Civilians (and
  wages), Food, Water ("Self-supplied" when the world provides it); a red callout with what a shortage costs and Open
  Stock & Logistics. Then cards, no explanatory text in any of them (detail is in the hovers). The two the player changes
  things in come first, with a blue edge and a gear:
  - **Your settings**: Wages, the month's total large with the day's wage each under it, and − 100% + and Standard; Employed /
    needed, both large (and "you want N" when a target is set), with a number box, Apply and Match the facilities.
  - **Staff from other blocs** (only when another faction has a colony on the same body): per bloc, hired and available,
    a count, Hire, End and Relocate, greyed with the reason on hover.
  - **Food, water and goods**: the shortage state, satisfaction and its target as a bar (its parts in the hover), each good
    with use a day, in store, how long it lasts and a status pill (a monthly good is Supplied while any is in store), then
    Status Effects as pills.
  - **Jobs**: filled of needed, then each staffing tier, first served on top, as a bar; the whole line's hover lists its
    facilities and the staff each needs.
  - **Migration**: waiting to leave, taking in, open jobs, the pull, and a line per route.
- **Crew & training page**: a chip per colony, then cards, all of them settings (blue edge and gear), no tiles and no
  explanatory text (reasons in the hovers):
  - **Crew pool**: trained crew large, by species under it, with a count, Discharge and Discharge all.
  - **Naval academy** (one per academy, or an empty box saying to build one): Officer class as seats in use of seats with
    the months and people a recruit, a recruit count and Run class; Command course, only when an officer can take one, a
    row per officer with what it does and Start; Crew course as seats with the months and next graduation, a count and
    Train crew. Courses under way are a line each with Cancel.
  - **Candidates** (only when there are any): portrait, name and age, lab, wage and any fee, Hire as admin and Hire as lab tech.
  - **Crew market**: Selling (Not listed, or how many for sale and the fee and your share) with a Listed switch, then Keep
    back, Ask and Update (lit only on a change); Buy, only when another colony on the world offers crew, a row per offer
    with a count and Buy.

The Workforce cards are drawn by `Displays/ColonyWorkforceDisplay.cs`, the Crew & training cards by `ColonyStaffingDisplay.cs` and
`ColonyCrewMarketDisplay.cs` (both rebuilt 2026-12-31), with the kit's settings rows (`Kit.CardHead`, `SettingHead`, `NumberBox`, `Row`).

Autotest (`--dev-autotest-ui-frame`): 16 leadership, 16b roster, 16c workforce, 25 crew.
