# Production window: what it shows, in what order, and why

Status: design 2026-12-18 on `ui-work`, built the same day in two passes (see the end). The first window redone under "hierarchy first"
(asked 18 Dec: do not assume the current layout means anything; the player should never wonder what something is or does).
General research is in `ui-dense-information-research.md`; this note only adds what the inside of one window needs.

## 1. Research used for the inside of a window

- **Visibility of system status** (Nielsen heuristic 1): the state of every job is said, not implied. A job that cannot
  advance says why in words, never only by colour. Silence or an ambiguous word ("Queued" on a head job that is stalled)
  makes the player doubt the game. https://www.nngroup.com/articles/visibility-system-status/
- **Empty states carry status and a path** (NN/g): "idle" is a state with a next step ("nothing queued, Add job"), not a blank
  cell. https://www.nngroup.com/articles/empty-state-interface-design/
- **Signifiers** (NN/g, flat-UI eyetracking): anything clickable looks like a button or a link; icon-only controls ("^", "x")
  get a text label or a tooltip that names the action. https://www.nngroup.com/articles/clickable-elements/
- **Preview the cost before committing** (strategy-UI guidance, Victoria 3's predictive tooltips): the player sees what a job
  needs, what is on hand and how long it takes before pressing Queue, and the commit button says exactly what it will do.
  https://qubugames.com/game-ui-for-strategy-games-clarity-before-decoration/ ,
  https://forum.paradoxplaza.com/forum/threads/victoria-3-dev-diary-5-production-methods.1480760
- **Shortage shown where it bites, with the fix beside it** (Factorio's missing-ingredient threads: red counts are not
  enough, players ask which ingredient and what to do): each waiting job lists the input it lacks, how many, and the one
  action that fixes it here. https://forums.factorio.com/viewtopic.php?p=640571
- From the earlier research: Shneiderman's overview, then detail on demand; two disclosure levels; grey when normal,
  colour when abnormal (ISA-101), always with a word; numbers right-aligned with units in the header; labels carry scent.

## 2. What the player comes here to answer

In order of how often:

1. **Is my industry working?** For each line: is it working, idle or stuck; on what; when will it finish.
2. **Why is this stuck, and what do I do?** Which input is short, by how much, and the one action that fixes it.
3. **Make something.** Pick what, see what it needs and how long, choose how many, commit.
4. **Change the order.** Reorder, cancel.
5. **Rarely:** who runs industry here and what that changes; shipyard slips and refits; upgrading a facility; recycling;
   launch pads; the installation (construction) queue.

So the overview must answer 1 and 2 at a glance, 3 is the main action, 4 is inline, 5 is reachable but out of the way.

## 3. What the old window got wrong (no layout kept for its own sake)

- A head job stalled for Plastic said **"Queued"** while its line said "100 points/day": two signals that contradict each other.
- **"0/2"**, **"90"** (points left) and "points/day" had no labels or units a new player can read; no time estimate anywhere.
- The **fix was hidden**: that the Refinery here can make the Plastic lived only in a tooltip, though the API gives the
  one-click queue (`MissingInputView.QueueQuantity`).
- The detail pane **changed meaning with what was clicked** (a location row showed the industry head, a line row the job
  form, the construction row the installation queue) and its header did not always say which.
- The job form asked **how many before what** (quantity, repeat and install above the design list), and had two ways to
  queue (the row's Queue, or select then nothing), with costs only after selecting.
- Designs short of an input were **yellow with no legend**.
- The **industry head's effect was never stated**: without one, missing inputs are not queued and "make up to" stock rules
  do nothing. A player cannot know that from "No industry head".
- "Install when done", "Repeat", "Upgrade", "Refit" were bare words with no say on what happens.

## 4. Hierarchy

Asked 18 Dec, after the second pass (tables in a two-pane layout): "you mostly just kept the original UI and dusted it up...
RADICALLY redesign the windows contents... If something in imgui doesn't support what you want add it." The window is now
drawn like a modern web dashboard, on a widget kit of its own (`Widgets/Kit.cs`, section 6), and works as **pages** instead
of an overview with a detail pane:

- **Header** on every page: "Production" (24 px), the place chips (one per colony or ship that makes anything, with a red
  count of its waiting jobs) and, on the two top pages, a **Lines | Schedule** segmented switch.
- **Lines** (the board) and **Schedule** are the top pages. Every other page (Add a job, Job, Facilities, Installation
  queue, Refit a ship, Upgrade facility) has a breadcrumb row instead: "< Lines   / Earth HQ / Factory / Add a job".
- Nothing deeper than one page; breakdowns are tooltips.

## 5. The top pages

**Headline tiles** (four across, two when narrower than 700 px): Lines ("0 of 3 working", "2 idle"), Waiting ("1 job",
the first wait reason; click to show only waiting jobs, again for all), Next done (the earliest job that finishes, and
when), Industry head (the name or "Nobody" in yellow; click: Facilities).

**Lines** (the board):
- With nobody seated at a colony, a yellow **banner**: "Nobody runs industry at Earth HQ", what that costs, and **Appoint a
  head** (outline id `industry-seat:<colony>`, so the tutorial lights it directly).
- **One card per line**, its accent stripe and icon tile coloured by kind (shipyard violet with a rocket, refinery teal with
  layers, factory blue with a gear). Its header: name, a state pill (Idle, Working, "Working · a job waits", "Stuck:
  waiting for inputs", "Paused: funds negative"), "500 industry pts/day", and on the right, for a yard, its slip as a chip ("Slip limit **85 t**",
  `LaunchLimitUi.DrawSlip`; "Slip 85 t" where the header is tight; pads that lift less are named only on hover), then
  **Upgrade** (when the line has another design), **Refit** (yards), **Add job**.
- The line's jobs are **cards on a belt**, left to right in the order they get points, joined by chevrons over a dashed
  line, ending in a dashed + slot. A card: "#1", the state dot and word, the name, the count; then either a progress ring with
  "Done in 3.2d" and the points left on this item, or in red the wait reason and the fix button (Make 36 Plastic, a
  "36 coming" pill, or Bring in / Buy). Hover shows a cancel ×; click opens the Job page; **drag a card onto another to move
  it** in the queue. An idle line is one slim dashed strip, "Refinery is idle · add a job".
  A line that repeats a recipe says "Practised: Plastic +5%" above its cards. A short job's tooltip and Job page say the
  bottleneck: the shortage, and making, spare stock and buying side by side.
- A colony's **farms** share one card (`FarmCard`), as they take no jobs, fill one store and are paused together: how many
  ("3 Farms", also in the heading over the lines), state pill, what becomes of the store ("Store full in about 15 days"),
  **Pause all** on the right, and two bars across the card, today's growth of them all and the food in store, in one unit.
  Hover anywhere on it for growing (by kind, where there are several) against eating and what to do. The Lines headline and
  the Schedule leave farms out.
- **Installation queue** card: rate, state pill, **Open**, and the first four installations with bars and times.
- **Facilities** tiles: Shipyards (slip, hulls waiting), Launch pads (free of total), Recycling (what could be taken apart).
  Launch pads opens the Launch window ([ui-launch-window.md](ui-launch-window.md)); the others open Facilities.

**Schedule**: a Gantt chart, one row per line, a day axis with round ticks from "now". A running job is a solid bar in its
line's colour (a thin white strip for the current item's progress), a waiting one a striped red bar to the edge, a repeating
one hatched at its end; jobs under a repeat are counted ("+2 after the repeat"). Hover: when it starts and ends. Click: the
Job page.

## 6. The other pages

### The widget kit (`Widgets/Kit.cs`)
ImGui has no cards, pills, rings or toggles, so the kit draws them with the draw list, in Roboto Medium at whole pixel sizes
(14 body, 12 small, 17 title, 24 hero: fractional sizes blurred the small capitals). Palette: a dark canvas, raised
surfaces, one blue accent, and green, yellow, red, violet and teal for meaning. Parts: `BeginCard`/`EndCard` (rounded,
with an accent stripe), `BeginTile`/`EndTile` (a clickable surface with content placed on top), `StatTile`, `Callout`
(icon, title, body, one action), `Empty` (dashed placeholder), `Pill`, `Chip`, `Button` in five tones, `IconButton`,
`Toggle`, `Segmented`, `Stepper`, `Ring`, `Bar`, `Hatch`, `Avatar`, and 23 vector glyphs. A `Segmented` segment carries
the outline id `<id>:<label>` (the switch is `prod-view:Lines|Schedule`).

### Add a job
The line's icon and "Add a job to Factory" with its rate and queue length; a shipyard's slip limit at the header's right. Search, "Show obsolete" when any are, and chips:
All, **Inputs on hand** (only what this place can start now), and one per category with its count. Then a **grid of design
tiles**: name, kind (a ship: its mass, red when over the slip), in the upper right corner the line's efficiency for it as a pill ("105%": green above 100, yellow below,
red under 50), the time for one at that efficiency, and in the bottom right corner a dot with "inputs on hand" (green), "short: Plastic"
(yellow) or "too big for the slip" (red). On hover (`DesignTip`): the first sentence of its description, up to six or seven
inputs for one as bars with the short ones first, what makes up the efficiency (`ProductionEfficiency` in the engine: specialist,
zero-G, practice, infrastructure, power, workers, needs, a job that takes more power than the facility can draw), and what queueing it would wait for. Choosing a tile opens the **configure card** under the grid (the grid then scrolls
on its own, so the card stays in view): description (four lines at most, whole on hover); **How many** stepper with 5 / 10 / 25 chips; **Keep making it
(repeat)** and **Install it when done** toggles; **Needs for N** as bars of have against need, short ones in red; and the
commit row: where it goes and how long, the head consequence when short ("nobody will queue what is short for you" in
yellow), **Appraise**, and **Queue 1 × Passive Sensor S50**.

### Job
A hero card: a large ring with the percent, the state pill, the name, "Job 1 of 1 on Factory at Earth HQ", and three facts
(Made, Done, Work left on this item). A callout says why it waits, is paused or is in line. Then what it still needs as bars
with the fix beside the short one; a refit's parts as − and + rows; a recycling job's returns. **Place in the queue**: To the
top, Up, Down, and Cancel job (asks first).

### Facilities
- **Industry head** card: portrait (click: their card) or a dashed empty avatar, the name or "Nobody", **Appoint a head** /
  **Replace** and **Dismiss**, then the three duties with a tick each, or crosses in grey and "Nobody is seated, so none of
  this happens" in yellow with the way round it.
- **Shipyards** as tiles: the slip mass large, what it means small, a yard's **Refit** button. With finished hulls waiting,
  a callout with **Open Launch**. The pads, the waiting hulls and the launch fuel are in the Launch window since 2026-12-28.
- **Recycling** tiles: what comes back as chips (two rows, then "+N more"), a stepper for warehouse items, the work, and
  **Recycle**.

### Installation queue
Header with the rate and the rule (one at a time, top first; crate mounted, site-only design assembled). For a ship,
"Install at". The queue as rows with a bar, points, time counted down the queue, and ^ v × buttons. Then **Mount a crate**
and **Assemble on site** as tile grids: time and points, a dot with the inputs state or "can't be built here", and the verb
button (disabled with the reason on hover).

### Refit a ship
Numbered steps with a check when done: 1. **Which ship** (tiles: mass, fits the slip or not); 2. **Refit to** ("Pick the
parts by hand", then each design with pills "8 off", "3 on", "3 to build"); 3. **Parts** as a diff, "Coming off" in red and
"Going on, from the warehouse" in green, each row toggling, ticked rows first; parts nowhere here under "Still to build" with
the line that makes them and **Queue the missing parts**; 4. **Queue it**: the counts, the time, any blocking reason in red,
and **Queue refit: Starship I to Newton Tug**.

### Upgrade facility
1. **Upgrade to** tiles (how, time at the installation rate, can it start); 2. **Now against after**, a table of stats with
a ±% pill green when better, red when worse; 3. **What it uses** as bars; then **Queue the upgrade to X · about N days**.
While an upgrade is queued the page is one callout with **Show the queue**.

## 7. Wording rules used

- State words: Working, Idle, Waiting for inputs, Paused. A job that has not been reached is "In line".
- Units in words: "pts/day", "days", "t". "Industry points" is explained on hover wherever "pts" appears.
- Buttons are verbs with their object: Add job, Make 36 Plastic, Queue 2 x Name, Cancel job.
- Colour: red (the alert colour the status strip uses for the same condition) for a job or line that waits and for a
  shortfall; idle and secondary facts are grey. Every coloured cell has a word.

## 8. API added for this

`IndustryJobView.DesignId` (to find a job's per-item cost for its time, and to open its design) and `IndustryJobView.WaitReason`
(a normal job's own wait, such as a sifting job on a body with nothing to sift). `LaunchPadStateView.ShipName`,
`ShipDesignName` and `ShipMass` (what is on a pad; the pad's `MaxTonnage` and the ship's mass are kg, shown as "100 T": the
old pad row said "100,000 t").

## 9. Build status

Built 2026-12-18 on `ui-work`. The third pass (sections 4 to 6) replaced the first two: `ProductionPanel.cs` (shell,
header, headline tiles, schedule maths), `.Board.cs` (lines and schedule), `.Catalog.cs` (Add a job), `.Job.cs`,
`.Facilities.cs` (facilities and the installation queue), `.Yard.cs` (refit and upgrade), on `Widgets/Kit.cs`.
`ProductionPanel.Panes.cs` and `IndustrySeatDisplay.DrawProduction` were removed. Checked in the UI-frame autotest's shots 01
to 03h (board, composer with a design picked, job, schedule, refit with a ship and a design picked, installation queue,
facilities) and the tutorial autotest (Completed); not played. Shot 03f, the upgrade page, is skipped in EarlyTech: no line
there has another facility design. The tutorial's first-job and industry-head texts name the tile and the banner.

Outline ids: `production-location:<place>`, `prod-view:<Lines|Schedule>`, `production-new-job:<line>`,
`production-design:<design>`, `production-queue:<design>`, `production-job:<job>`, `production-facilities:<place>`,
`industry-seat:<colony>`, `production-refit:<line>`, `production-refit-ship:<ship>`, `production-refit-target:<design>`,
`production-upgrade-open:<line>`, `production-upgrade:<design>`, `production-installations:<place>`.
