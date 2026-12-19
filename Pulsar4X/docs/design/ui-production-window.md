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

Level 0, the summary line at the top: the whole picture in one sentence ("2 of 3 lines working · 1 job waiting for
inputs"), with "Waiting only" beside it when anything waits.

Level 1, the overview (always visible): places, their lines, and each line's queue. One row per line says its state in a
word. One row per job: what, how many made, progress or the reason it waits, when it finishes. A waiting job has a fix row
under it.

Level 2, the detail pane (beside the overview when wide, under it when narrow): one thing at a time, its header naming it:
- a **line**: the line's facts and the job form ("Add a job to Factory"), or its Refit or Upgrade form;
- a **job**: everything about it and its actions;
- a **place**: industry head (with what the head does), shipyards and launch pads, recycling;
- an **installation queue**: the queue, crates to mount, designs to assemble.

Nothing deeper than that; breakdowns are tooltips.

## 5. Overview

Columns: **Line / job** (name), **Progress** (bar, or the waiting reason), **Done in** (time), and the row's actions.

- **Place row** (only with more than one place): name; Progress says "n of m lines working", and "n waiting" in the
  warning colour. Click: the place in the detail pane.
- **Line row**: name, then its rate in grey ("100 pts/day"; hover explains industry points). Progress says the line's
  state in a word: **Working**, **Idle - nothing queued** (grey), **Waiting for inputs** (warning colour), **Paused:
  funds negative**. Action: **Add job** (a real button). Click the row: the line and its job form.
- **Job row**: name with the count ("Passive Sensor S50, 1 of 2 made"; "repeating" for a repeat job). Progress: a bar with
  the current item's percent, or in the warning colour **"Needs Plastic"**; refits and recycling say their own wait reason.
  Done in: "about 3 days" for the whole job, counted down the line's queue at the line's rate (jobs ahead that are waiting
  take no points; a repeating job ahead means "after the repeating job"). Actions: **up**, **down**, **cancel** with
  tooltips; cancel asks first. Click: the job in the detail pane.
- **Fix row** under a waiting job, one per short input: "Plastic: 36 short." then the fix:
  - buildable here and not yet covered: **Make 36 Plastic** (button, on the line the engine names, with that line's name
    in the tooltip);
  - already covered by queued jobs: "coming: 36 queued on Refinery";
  - not buildable here: "no line here makes it: bring some in (Stock & Logistics) or buy it (Market)", the two words links.
- **Installation queue row** (a place's construction queue): "Installation queue", rate in grey, state word, **Add**; its jobs as
  rows with progress and time. Click: the installation queue in the detail pane.

## 6. Detail pane

Header always names the thing: "Factory at Earth HQ", "Passive Sensor S50 on Factory", "Earth HQ", "Installation queue at
Earth HQ".

### The pane grammar (every pane, so one is learnt once)

Asked 18 Dec, after the first pass left the place pane's old displays in place: "PROFESSIONALLY design these windows in
their entirety". Every pane is built from the same few parts:
- **Header**: the name (16 px), one grey line of facts joined with " · ", then the state sentence when there is one.
- **Sections** are `SeparatorText` with a noun for what they hold. No collapsing headers: a pane shows one thing, and it scrolls.
  A form's sections are numbered in the order the player decides ("1. Which ship", "2. Refit to", ...).
- A section opens with **at most one grey sentence** on what it is for, only where its name does not say.
- **Lists are tables** with a header row. Number columns are right-aligned and so is their header label, with the unit in the
  cell ("85 T", "1,749 pts"); cells get 8 px side padding so a number does not run into the text after it. Masses use one
  decimal.
- **An empty list is one grey sentence** saying what would fill it and how ("No installation crates in the warehouse. A
  factory makes them: the Prefab designs under Add a job.").
- **A row's action is a button in its last column**, a verb ("Recycle", "Mount", "Assemble", "Refit a ship"). A disabled one
  keeps its label and says why on hover; where a form's commit is blocked, the reasons are also written in red under it.
- A **refused command** shows in red under the section that sent it (`CommandRefusalNotice`).
- Grey text on a selected row is drawn in the normal colour, since grey cannot be read on the selection blue.

### Line: Add a job (the main action)
A line of facts under the header: rate, facility design, for a yard its slip and refit rate. Then three tabs, as ImGui tabs
(a recognisable control): **Add a job**, **Refit a ship** (yards only), **Upgrade facility** (disabled with the reason in
its tooltip). The tab body explains itself in its first sentence.

Add a job, top to bottom in the order the player decides:
1. **What to make**: search, "Hide obsolete" when any are, then a list: Design, One takes (time for one at this line's
   rate), Inputs here ("on hand for one" in grey, "short of X" in plain text: not an alarm until it is queued, so no red).
   Selecting a row opens the steps below.
2. **How many**: quantity with - and +; **Keep making (repeat)** ("starts again each time it finishes, until you cancel
   it; the jobs below it wait"); **Install when done**, disabled with the reason when it can't.
3. **What it needs**: work in points against the line's rate, then each input for the chosen quantity against what is
   here now, short ones in red with the shortfall; "Makes N Design"; crew for ships.
4. **Commit**: one button that says the whole action, "Queue 2 x Passive Sensor S50 (about 4 days)", Appraise beside it
   for non-ship designs. Under it, when an input is short, the consequence: with an industry head, "the industry head
   will queue them"; without, "nobody runs industry here, so they will not be queued for you".

### Job
State sentence ("Working: 45% of the current item, about 3 days for the job." or "Waiting: needs Plastic"), the count,
what it still needs (Input, Needed, Free here, What to do: the fix button on the short input's own row), then Move up,
Move down, Cancel job. A refit lists its parts (Part, Change: comes off / goes on / goes on: not here yet) and the refit
points left; a recycling job lists what each one returns.

### Line: Refit a ship (yards)
1. **Which ship**: Ship, Mass, Fits the slip ("no: too heavy" with the slip reason on hover). Empty: no ship in range, move
   one here.
2. **Refit to**: "Pick the parts by hand", then each design with what it would change: Parts off, Parts on, To build first.
   The counts let the player compare designs before choosing one.
3. **Parts**: the ship's parts with a Remove tick, the warehouse's with a Mount tick, ticked rows first and unticked ones grey;
   choosing a design ticks them ("Ticked to match Newton Tug. Change a tick to keep or add a part."). Parts nowhere here: Part,
   Needed, Queued here, Made on, and **Queue the missing parts** (the old rule: the fastest non-yard line, counting queued
   output). The refit is queued now and waits for them.
4. **Queue it**: "Work: 8 refit pts, under a day at 10 a day", the button "Queue refit: Starship I to Newton Tug", and any
   blocking reason in red under it (over the slip, obsolete design, nothing ticked).

### Line: Upgrade facility
"Now: Factory", then 1. **Upgrade to** (Design, How: mount a crate / assemble here, Takes at this place's installation rate,
Can it start: yes / no with the reason), 2. **What changes** (Stat, Now, After; After green when better, red when worse),
3. **What it uses** (a crate, or the recipe against stock), then "Queue the upgrade to X (about N days)". While an upgrade is
queued the tab says so with a link to the installation queue. The tab is disabled, reason on hover, when there is no other
design.

### Place
1. **Industry head**: portrait (click: their card), the name or "Nobody" in the heading font, "Industry head" or "The
   industry head's seat is empty", **Appoint...** or **Replace...** and **Dismiss**. Under it the three duties as bullets:
   "X does this at Earth HQ:" in the normal colour, or, with nobody seated, "Nobody is seated, so none of this happens at
   Earth HQ:" in yellow with the bullets grey and the way round it ("queue a short input yourself: the Make button under the
   waiting job"). The tutorial's step says "press Appoint under Industry head".
2. **Shipyards and launch pads**: what a slip and a pad are, in one sentence. Shipyard, Heaviest hull, Refits (pts/day),
   **Refit a ship** (opens the yard's Refit tab). Launch pad, Lifts up to, On the pad (ship, design and mass, or "empty"),
   Status ("ready for the next hull", "launching", the hold reason in red, "launching short of crew" in yellow). No pad: a
   yellow sentence that hulls cannot leave. Finished hulls waiting: Hull, Design, Mass, Why it waits.
3. **Recycling**: the return fraction and which line does it, then What, Here (count, or "ship"), Returns (wrapped, for the
   quantity), Work, How many, **Recycle**.

### Installation queue
Header with installation pts/day and the count, then one sentence: one at a time, top first; a crate is mounted, a design
that cannot be cargo is assembled. For a ship, "Install at" picks the colony in range. Then **Queue** (Installation, How,
Progress, Done in counted down the queue, ^ v x), **Mount a crate from the warehouse** (Crate, Work, Takes, **Mount**), and
**Assemble on site** (Design, Work, Takes, Inputs here, **Assemble**). One click on a row's button queues it; there is no
select-then-Add step. A refusal (a seabed mine on a dry body) shows as "can't here" with the reason on hover, and the
button is disabled.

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

Built 2026-12-18 on `ui-work` (`ProductionPanel.cs`), checked in the UI-frame autotest's shots 03 to 03d (overview,
job form with a design picked, a waiting job, the place) and the tutorial autotest; not played. The tutorial's first-job
text now says Add job and What to make. Job rows carry the outline id `production-job:<job id>`.

The second pass, the same day, redid the rest to the pane grammar above: the place pane, the Refit and Upgrade tabs, the
installation queue, and the job pane's refit and recycle parts (`ProductionPanel.Panes.cs`; the head card is
`IndustrySeatDisplay.DrawProduction`). Checked in the UI-frame shots 03b to 03e and 03g (refit with a ship and a design
picked; the installation queue) and the tutorial autotest. Shot 03f, the upgrade tab, is skipped in EarlyTech: no line there
has another facility design, so the upgrade tab has not been seen with a design picked. `ColonyProductionDisplay` and
`RecycleDisplay` were removed; `ColonyConstructionDisplay` stays for the ship window. New outline ids:
`production-refit:<line>`, `production-refit-ship:<ship>`, `production-refit-target:<design>`, `production-tab:<AddJob|Refit|Upgrade>`,
`production-upgrade:<design>`, `production-installations:<place>`.
