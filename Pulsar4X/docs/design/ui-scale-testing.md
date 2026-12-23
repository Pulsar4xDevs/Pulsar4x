# Testing the interface at scale: the Sol Empire start

Status: added 2026-12-21 on `ui-work`.

The starts we play test with have one colony and a handful of ships. The interface has to hold up mid-game and late,
so `GameData/scenarios/sol-empire` ("Sol Empire (UI Test)" in New Game) is the Warp Tech start plus:

- **Ten more colonies of yours** (twelve with Earth HQ and Mars HQ): Tranquility Yards (Luna), Caloris Forge (Mercury),
  Ishtar Aerostat (Venus), Piazzi Station (Ceres), Vesta Quarry, Ganymede Hub, Valhalla Base (Callisto), Europa Deep,
  Titan Refinery, Enceladus Wells. From 800 people to 120,000.
- **114 ships in 26 fleets**: patrols, freight lines, tankers, miners, survey wings, sensor pickets, an assault group of
  dropships, a colony flotilla and an outer expedition of Starships, orbiting the colony that owns them.
- **Problems on purpose**, so the warnings have something to say: Caloris Forge is short of power, Ishtar Aerostat has
  little food, Vesta Quarry has no infrastructure; about one ship in seven waits for a captain (the officer is ashore),
  three in ten are part-fuelled or near dry, and a few are dry.

Colonies here take their own names (`"UseName": true` on a player colony blueprint; start colonies keep "Planet HQ").

## Running it

- **Play it**: New Game, pick Sol Empire (UI Test).
- **Shots and frame times**: from `Pulsar4X.Client.Host`,
  `dotnet run --no-build -- --dev-autotest <folder> --dev-autotest-empire`. It shoots the map, the Navigator's fleets,
  each function window (beside and wide), the entity card on Ganymede Hub, its moon and a Thunderer, then runs time and
  shoots the strip and the inbox. Frame times for the map paused, Fleets & Orders, and the map with time running go to
  `autotest.log`.
- **Changing it**: `tools/make-sol-empire.py` writes `colonies.json`; edit the colony list there and run it.
- `Pulsar4X.Tests/Scenarios/SolEmpireScenarioTests` checks the twelve colonies, the hundred ships and that a day runs.

## First run (2026-12-21, 2560 × 1408)

| | ms a frame |
|---|---|
| Sol map, paused | 16.7 (60 fps) |
| Fleets & Orders open | 18.4 |
| Sol map, time running | 24.9 (40 fps; update 8.9 ms) |

Seen in the shots, for the windows' next passes:

- Stock & Logistics: the place chips list every colony and every ship with a hold (well over a hundred chips) above the
  page.
- People: the posts page is a long column of empty industry and market heads, one per colony.
- The Navigator's All list is long enough that the tree needs its scroll; Fleets is the better default at this size.

## The rule: a window looks the same with two places or two hundred

Only the Navigator lists everything the player owns. A window never grows with the empire: a collection either lives
in one control of fixed size, or the page shows what needs the player and sums the rest up. Three patterns:

1. **The place switcher** (`Widgets/PlaceSwitcher.cs`) chooses which colony, ship or office a window shows: arrows,
   a button naming the current place and where it is, and "3 of 12 colonies need you" after them. The button opens a
   list with search, the places that need you first (with why, and a count), then the rest in groups (Colonies, Ships;
   Your offices, Trading partners). Enter picks the first match, Escape closes it. Production, Stock & Logistics,
   Market (Offices and Intel) and People (Workforce, Crew & training) use it. A tutorial step that names a place
   outlines the button, then the place's row; when the place is the one shown, the button's click is the step's.
2. **Problems first**: `PlaceSwitcher.Problems` draws the places that need you as one row of at most four tiles
   (what is wrong, in words), the last one "N more" opening the switcher's list. Power (short grids) and Mining
   (mines stopped or held back) show the switcher, that row, then the one chosen grid or colony in full, as Production
   does. People › Posts lists jobs, not seats: one row per kind of post (never more than five) with how many seats
   are empty and Fill next; the open row lists its seats in a box of fixed height, with a search past six.
3. **Lists inside fixed boxes, with search and filter chips**: the roster (its table scrolls in a box of fixed height,
   with a search by name or post); the Fleets & Orders list (a search, Idle and No captain filters; fleets start
   closed, saying "8 ships · 1 no captain", once the tree outgrows its box). A fleet's Ships card has one row per design
   ("Bulwark × 8 · all idle") that opens to its ships in a box that scrolls past six.

Smaller caps of the same kind: a good's "Also held at" shows the five places holding most, and the rest in a list.

### Research

The labs go behind the place switcher, with idle labs (and labs with no scientist) in the "needs you" row. The queue and the
techs to research each sit in a box of fixed height that scrolls, with a search and field chips over the techs. The tech
tree is a canvas that pans and zooms instead of a page that grows: finished techs are hidden by default, so it starts at
what can be researched now.
