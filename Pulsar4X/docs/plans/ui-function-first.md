# UI redesign: function-first, two clicks

Status: plan 2026-12-17, branch `ui-work` (from DamageBranch `785c83114`). Not started. No code changed. Open questions at the end.

Inputs: [design/ui-inventory.md](../design/ui-inventory.md) (every window, control and click count today) and [design/ui-dense-information-research.md](../design/ui-dense-information-research.md) (principles §7, layouts §8). Layout examples from other games are in the "Four UI layouts" artifact.

## 1. Goal and decisions

Goal: every action and every piece of information at most 2 clicks from the map, 3 for a named few. Windows restructured so they can be scanned.

Decided (17 Dec):
- Layout D: a docked frame around the map, and a wide mode in which a panel's table covers the map. Esc goes back.
- The top level is by function, not by entity. Colony Management and Fleets and Ships stop being windows with tabs.
- Eleven function icons: Production, Mining & Survey, Stock & Logistics, Market, People, Power, Defence, Fleets & Orders, Research, Design, Finance.
- Ship construction is in Production. The ship designer is in Design. Research and Design are separate icons.
- Dev and SM windows stay behind Esc, unchanged.
- Floating windows stay allowed (tutorial, Officer Comms, Hit Replay, dev tools, modals) but are never the default home of a function.

## 2. Counting rule

Same as the inventory: baseline "MAP" is a loaded game, map visible, nothing open or selected. One click per button, icon, row, tab, or open/pick of a list. Typing a value is "type" and adds no click. A hotkey is 0 clicks.

Two rules of the new frame change the counts, and every count below assumes them:
- A function panel remembers its last selection and filter. Coming back to it costs only the icon click.
- Location groups start expanded while a faction has at most 6 locations in the view. Above that they start collapsed with a summary row, and opening one costs 1.

## 3. The frame

```
+------------------------------------------------------------------------------------------------+
| [=] 12 Mar 2151 >> 1d | Sol > Saturn > Titan | $ 3.2M | Lab 2 idle | (!) 3 alerts | Comms (2)  |
+--+-----------------------+---------------------------+----------------+-------------------------+
|Pr| FUNCTION PANEL        |                           | DETAIL PANE    | NAVIGATOR               |
|Mi| filter [______] chips |                           | header: what is| search [________]       |
|St| group: Sol > Earth    |           MAP             | selected, key  | All Mine Colonies Ships |
|Mk|   rows...             |                           | figures        | v Sol                   |
|Pe| group: Sol > Mars     |                           | one row of     |   * Sun                 |
|Pw|   rows...             |                           | sections       |     o Earth   [colony]  |
|Df|                       |                           | section content|       > Luna            |
|Fl| [wide]                |                           | [pin]          |       - ship (fleet)    |
|Re+-----------------------+---------------------------+----------------+ > Alpha Centauri       |
|De| LOG  (game log, filtered to the selection when one is set) [pause] |                         |
|Fi+--------------------------------------------------------------------+-------------------------+
```

- **Activity bar** (left edge): the eleven icons, each with a hotkey and a badge for its alerts (for example Production "2 short"). The active icon is highlighted. Clicking it again collapses the function panel.
- **Function panel**: the selected function's table for all locations, grouped by system and then location, with a filter box and filter chips. Inline row actions for the common verbs. A **wide** button (or Shift + the hotkey) turns it into wide mode.
- **Detail pane** (right, docked): whatever is selected: a row from a function panel, or an entity clicked on the map. A header with the key figures, then one row of sections. It follows the selection unless pinned.
- **Navigator** (right edge, always open, where the Selector is today): the place to find things. A searchable tree of every known system › star › planets › moons, with your colonies, ships and fleets under the body they are at. Filter chips: All, Mine, Colonies, Ships. Each row carries one status glyph. Click a row to select it, centre the map on it and open it (a colony opens its colony view, a fleet its fleet view, a body or ship its detail). Right-click gives the map's right-click menu for that entity, so ship windows no longer need the ship's label on screen. Any planet, colony or ship is 1 click from the map, 2 with a collapsed system. It replaces the Selector; the Selector's funds row moves to the status strip once that exists and stays at the top of the Navigator until then.
- **Breadcrumb** (in the status strip): the path of the current selection, `System › body › colony or ship`. It names the system the map is showing, which several features act on today without saying so. Clicking a segment opens a list of everything at that level (systems for the first segment, siblings for the others), with a filter box when the list is long; picking one selects it. Hover only shows a tooltip. Hopping to a neighbouring moon or another system is 2 clicks. The breadcrumb and the detail pane share back and forward history.
- **Map** in the centre, always visible outside wide mode.
- **Log** (bottom, collapsible): the game log. When something is selected it filters to that entity, and a chip clears the filter. Pause settings are a button on its header, not a closed header.
- **Status strip** (top): a `[=]` button for the Esc menu (Save, Load, Settings, Quit) so the mouse reaches it; time controls; funds (opens Finance); research state (opens Research); alert icons, each linking to the place to fix it; Officer Comms with its unread count.
- **Map toolbar** (top of the map, small): System Viewer, Galaxy, Factions, distance ruler, entity filter bar. These are map tools, not functions.
- **Command palette** (Ctrl+K): fuzzy search over entities, functions, sections and commands. 0 clicks for anything.

### One navigation call
Every entry point (icon, row, map click, palette, alert, link in a log line, hotkey) goes through one call with a target of (function, location filter, item, section). A new feature added to a function is reachable from all of them at once. The detail pane keeps back and forward history.

### Entity detail pane
Clicking a colony, ship, body or star on the map opens it in the detail pane. This replaces EntityCard and absorbs Colony Management's Summary and Layout tabs:
- Header: name, owner, and the figures that matter for that kind (a colony: population, administrator, power ring, infrastructure, stock fill; a ship: orders now, Δv, fuel, crew).
- Sections: Overview (the old Summary content and planet data, once), Layout (3D site; opens in wide mode), Log.
- A row of **links into the functions**, each with its count: "Production 3 jobs, 1 short", "Stock 82%", "Market 12 listed", "People 1 post empty", "Power +4 MW". A link opens that function filtered to this location. This is how "everything about Mars" stays two clicks away.

### Wide mode
Any function panel can widen to cover the map. The same table is drawn at a larger width with more columns, by the same code, so the two never drift apart. Esc (or the wide button) folds it back. First candidates: Fleets & Orders, Production, Stock & Logistics, Market, Finance, Design (the designers need the room).

### Floating windows
Allowed but never the default home of a function: Officer Comms and the tutorial, the Appraisal window, Hit Replay, Feedback, dev and SM windows, modals. Any docked panel can be undocked by drag, as ImGui docking allows, but the default layout is docked.

## 4. The eleven functions

Each lists: what moves into it, its table, its grouping, inline actions, and what the detail pane shows for a selected row.

### 4.1 Production
- Holds: Production tab (lines, jobs, refit, upgrade, recycle, launch pads, industry head), Construction tab (installation queue), the ship Construction tab (a ship with a construction office is a location like a colony), Appraisal from the design picker.
- Table, grouped System › Location › Line: Job, Batch, Status/progress, **Short of** (a column, no longer hover-only), ETA, ^ v x. Each location group also has a Construction sub-group (queue rows with Est and ^ v x) and a Launch pads row in its header.
- Group header (location): industry head chip (click to seat), points per day, idle-line count.
- Line row actions: + Job, + Refit (yards), Upgrade.
- Detail pane for a line: the design picker as a searchable list (not a combo). Selecting a design shows inputs and outputs at once; each design row has an inline **Queue** button with quantity and repeat beside the list. Refit and upgrade forms live here too.
- Wide mode: every line of every colony in one table, sortable by Short of or ETA.

### 4.2 Mining & Survey
- Holds: Mining tab, EntityCard Minerals, survey progress and layers, geo-chart intel offers.
- Table, grouped System › Body: Mineral, Stockpile, Available, Accessibility, Annual output (header says so), Years left. Bodies without a colony show deposits only.
- Chips: Mined, Surveyed not mined, Unsurveyed.
- Inline: Buy survey intel (offer line), Send surveyor (opens the Fleets & Orders survey order with this body set).
- Wide mode: body × mineral grid.

### 4.3 Stock & Logistics
- Holds: Warehouse tab, Summary Stockpile and Installations lists, ship cargo, CreateTransferWindow, Fleet Move goods / Load / Unload forms, Shipping hauls.
- Table, grouped System › Location (colonies and ships) › Store: Item, Stock, Queued, Mass, Volume, Days of stock, Rule (Make, Buy, Sell, Recycle bounds), Listed.
- Store rows show fill (now, after buy and make, after sell and recycle).
- Inline: **Install** (no longer right-click only), Move to storage, Transfer (one transfer form for both colonies and ships, with range checked), Clear rule.
- Rule edit: one editor for the stock rule, used here and in Market (see open question 3).
- Hauls section: open hauls with Claim (pick the ship in the row, so no hidden "selected ship" precondition) and Cancel.
- Wide mode: location × item grid of stock.

### 4.4 Market
- Holds: Market tab (listings, chart, compare, editor, supply orders, market head), Price intel, Intel trading, Buy and ship for foreign markets, relocation listings (moved here from Shipping), MarketBars.
- Table, grouped by location; a toggle groups by good across locations instead. Columns: Good, Bid, Ask, Last, Stock, Reserve, Buy qty, Sell qty, Best elsewhere (from price intel).
- Group header: market head chip, listings used / cap, supply order (Run markets / Balance / Stockpile) as a toggle.
- Inline: edit a cell and Enter commits (the same rule editor as Stock), Remove (with confirm), Appraise.
- Detail pane for a row: chart with range presets, compare, the full listing editor.
- Foreign markets: a "Foreign" group; a row's Buy and ship takes the good from the row.
- Intel book: a section of the panel, not a closed header at the bottom.

### 4.5 People
- Holds: Commanders window, the person chooser, Staffing tab (seats, crew pool, recruitment, naval academy), crew market, Workforce tab, and the welfare figures now filed under Workforce (food, water, consumer goods, satisfaction, deaths, growth).
- Sections (one row of sections in the panel): **Posts** (every seat: administrator, industry head, market head, captain, fleet commander, lab scientist; empty ones first), **Roster** (sortable table of all people with skills), **Workforce & welfare** (per colony: required, employed, target, staffed %, food and water days, satisfaction), **Crew & training** (pool, academy, recruitment, crew market).
- Choosing a person: the detail pane shows candidates with their skills and a list-plus-detail layout (the unused `PeopleChooser` in `DisplayHelpers.cs` is the start). Assign is one click on the candidate.
- The same chooser opens from a post chip anywhere (Production head, ship captain, lab).

### 4.6 Power
- Holds: colony and ship Power tabs. PowerGenWindow is removed.
- Table, grouped System › Location: Generation, Demand, Balance, Storage, State (grey when fine, colour when short).
- Detail pane: history chart, generation rows, priority order with ^ v buttons as well as drag.

### 4.7 Defence
- Holds: ship Fire Control tab, colony Defences tab.
- Table, grouped System › Location › Fire control: Target, State (firing, holding, no lock), Weapons, PD mode.
- Inline: Target picker, Open fire / Cease fire.
- Detail pane: the full fire-control layout, plus **Assign all unassigned to this fire control**.
- Map: right-click a hostile, "Engage with <selected ship>".

### 4.8 Fleets & Orders
- Holds: Fleets and Ships window, OrdersListWindow, NavWindow, WarpOrderWindow, ChangeCurrentOrbitWindow, ManeuverNodePanel, ship Crew tab, Standing Orders, Bootstrap.
- Table: the fleet tree with columns: Name, Location, Current order, ETA, Δv, Fuel, Crew badge.
- Inline: rename (double-click the name), Move to fleet, Disband (confirm).
- Detail pane for a ship or fleet: header figures, then sections **Orders** (the one order queue component, also used in the entity pane), **Give order**, **Crew**, **Standing orders** (fleets), **Log**.
- Give order: one list of verbs, no This ship / This well / This system bands repeating the same items. Captain orders and manual plots are one list, with "manual" shown on the plotted ones.
- Move to: one target list with search, flat with indent, moons visible without expanding. Choosing a target with default trip options is the order; Execute is only needed after changing an option. Trip options (mode, timing, porkchop, arrival orbit) sit under the target.
- Movement UIs merged to two: **Move to** (the trip planner, porkchop included, replacing Warp Order and Nav's Hohmann, Transfer Windows and Interplanetary modes) and **Manual burn** (one prograde/radial editor: the map node plus its numeric panel, replacing Change Orbit and Nav's Manual Thrust). Map gestures stay: click the selected ship's orbit line for a node, with a visible hint.
- Bootstrap and Standing orders get table editors: crates as rows with an inline quantity, rules as rows with condition and action pickers.
- Wide mode: every ship in one table.
- First pass on the kit 2026-12-21 (frame, list, selection card, Summary): see `docs/design/ui-fleet-window.md`.

### 4.9 Research
- Holds: Research window.
- Table: every lab in every system (not only the viewed one): Lab, Location, Scientist, Funding, Current tech, Progress, ETA.
- Detail pane for a lab: queue with ^ v x, available techs with a search box and an inline **Queue** button (double-click still works).

### 4.10 Design
- Holds: Ship designer, Component designer, Missile designer, Component library (dev today; merged into the component list as a read-only view).
- Table: all designs grouped by kind (Ships, Components by type, Missiles): Name, Version, Prototype, Obsolete, In service count.
- Inline: New, Copy, Obsolete toggle, Delete (confirm).
- Opening a design opens its designer in wide mode. The designers' insides are not redesigned in this plan's first slices (see 6).

### 4.11 Finance
- Holds: Ledger window; the Funds row in the Selector moves to the status strip.
- Panel: balance and the Finances summary at the top, Assets valuation shown (not behind a closed header), then a flat transaction table: Date, Category, Description, Amount; filter box and period chips (30 days, this year, all). The Year › Month › Category tree goes.
- Detail pane: the Flow (Sankey) chart for the chosen period.

### Not one of the eleven
- Map toolbar: System Viewer (body names become links), Galaxy, Factions, ruler, entity filter bar.
- Status strip: Esc menu, time, funds, research, alerts, Officer Comms.
- Floating: Officer Comms and the tutorial, Hit Replay, Appraisal, Feedback, dev and SM, Rename and other modals.

## 5. Where things go, and the clicks

"Today" is from the inventory. "New" assumes the two rules in §2. Rows over 2 are marked ▲ with the reason.

| Task | Today | New path | New |
|---|---|---|---|
| See a colony's production lines | 2–3 | Production | 1 |
| Queue a production job | 6 | Production, design row Queue (line remembered) | 2 |
| Queue a job on another line | 7 | Production, line row, design row Queue | ▲ 3: line and design are two choices |
| A design's inputs and costs | 5 | Production, design row (shown on selection) | 2 |
| What a job is short of | hover after 2 | Production (Short of column) | 1 |
| Reorder or cancel a job | 3 | Production, ^ v x | 2 |
| Queue a refit | 6–8 | Production, yard + Refit, ship row, target row Queue | ▲ 4: ship and target are two choices |
| Upgrade a facility | 6 | Production, Upgrade, target row Queue | ▲ 3 |
| Recycle | 3 + type | Production, Recycle (type quantity) | 2 |
| Add an installation to the construction queue | 4 | Production, crate row Add | 2 |
| Launch pad state | 2 + scroll | Production (group header) | 1 |
| Ship construction bay | 3 | Production (the ship is a location) | 1 |
| Mining at a colony | 3 | Mining & Survey | 1 |
| Minerals of an uncolonised body | 2 (+E) | Mining & Survey, or click the body (pane) | 1 |
| A colony's stockpile | 2–3 | Stock & Logistics | 1 |
| Edit a stock rule | 3 + drag | Stock, rule cell | 2 + type |
| Install a component from cargo | 4 | Stock, row Install | 2 |
| Transfer cargo | 4–6 | Stock, Transfer on the source row, destination, Create | ▲ 4 + type: source, destination and amounts |
| Claim a haul | 3 + a hidden selection | Stock, haul row ship pick | 2–3 |
| Change a market listing | 4 | Market, cell, Enter | 2 + type |
| A good's price chart | 3 | Market, row | 2 |
| Appraise make or buy | 4 | Market or Production, Appraise on the row | 2 |
| Price intel | 4 | Market (Best elsewhere column) | 1 |
| Add an intel listing | 6 | Market, Intel section, Add, secret pick | ▲ 4: a secret has to be picked |
| Buy and ship from a foreign market | 8 | Market, foreign row Buy, deliver-to pick, Buy | ▲ 4: destination has to be picked |
| Supply order (run markets, balance, stockpile) | 3 | Market, group header toggle | 2 |
| Roster of people | 1 | People | 1 |
| Assign a captain, administrator, head or scientist | 3–4 | People, Posts row, candidate | ▲ 3: post and person are two choices |
| Workforce target | 2 + type | People, Workforce cell | 2 + type |
| Food, water, satisfaction | 2–3 | People (Workforce & welfare) | 1 |
| Hire | 3 | People, Crew & training, Hire | ▲ 3 (2 if the section is remembered) |
| Crew market buy | 4 | People, Crew & training, Buy | ▲ 3 (2 if remembered) |
| Colony or ship power | 2–3 | Power | 1 |
| Power priority order | 2–3 + drag | Power, location, ^ v | ▲ 3 (2 if remembered) |
| Fire control | 3 | Defence | 1 |
| Open fire | 6 | Defence, target pick, Open fire | ▲ 3: target has to be picked; map right-click is 2 (+E) |
| Assign weapons to a fire control | 2 per weapon | Defence, FC row, Assign all | ▲ 3 |
| A ship's orders, fuel, Δv | 2 | Fleets & Orders (columns) | 1 |
| Move a ship to a body | ~6 | Fleets & Orders, ship, target row | ▲ 3: ship and target are two choices; 2 when the ship is selected |
| Move with a hand-picked transfer window | 8 | Fleets, ship, target, Pick timing, cell, Execute | ▲ 6: a planning tool; Move to with defaults stays 3 |
| Manual burn | 2 (+E) | Select ship on map, click its orbit line | 2 (+E) |
| Cancel or pause an order | 3 | Fleets, ship, x | ▲ 3; 2 from the map-selected ship |
| Edit a fleet's Bootstrap list | 11–13 | Fleets, fleet, Bootstrap, quantities, Bootstrap | ▲ 4 + type |
| Add a standing-orders rule | 11 | Fleets, fleet, Standing orders, + rule, condition, action | ▲ ~6: two pickers per rule |
| Rename a fleet | 4 + type | Fleets, double-click name | 2 + type |
| Research labs, all systems | 1 (viewed system only) | Research | 1 |
| Queue a tech | 2–4 | Research, tech row Queue | 2 |
| Lab funding | 2 | Research, lab funding | 2 |
| Open a ship design | 2 | Design, design row | 2 |
| New ship / component / missile design | 2 / 2 / Esc + 3 | Design, New ship / component / missile | 2 |
| Delete a design | 3, no confirm | Design, Delete, confirm | 2 + confirm |
| Finance overview | 1 | Finance (or funds in the status strip) | 1 |
| One transaction | 4–5 | Finance, period chip or search | 2 |
| Assets valuation | 2 | Finance | 1 |
| Whole colony at a glance | 1–2 | Navigator row, map click, or a group header | 1 |
| Find and select a planet, moon or ship | 1 (viewed system), more elsewhere or label needed | Navigator row (search when the name is known) | 1–2 |
| A neighbouring body or another system | 2–3 | Breadcrumb segment, pick | 2 |
| Right-click actions for a ship whose label is off screen | not possible | Navigator row right-click, item | 2 |
| Colony 3D layout | 2–3 | Colony pane, Layout | 2 |
| Save, Load, Settings, Quit | Esc only | `[=]`, item (Esc still works) | 2 |
| Game log | F3, or hidden | Log panel | 0–1 |
| Pause settings | F3 + 2 | Log header, Pause on | 2 |
| Officer Comms | 1 | Status strip | 1 |
| Galaxy, System Viewer, Factions, ruler | 1 | Map toolbar | 1 |
| Power generation window | unreachable | removed (Power covers it) | – |
| Dev and SM windows | Esc + 3 | unchanged | Esc + 3 |

Over 2: queue on another line, refit, upgrade, transfer, intel listing, foreign buy, assign a person, hire and crew market (first visit), power priority, open fire, assign weapons, move a ship, hand-picked transfer, cancel an order, Bootstrap edit, standing-orders rule. Each needs two independent choices or is a planning tool. All of them are 0 clicks from the palette.

## 6. Removed or merged

- Windows removed once their function is built: Colony Management, Fleets and Ships, OrdersListWindow, NavWindow, WarpOrderWindow, ChangeCurrentOrbitWindow, PowerGenWindow, EntityUIWindowSelector (dead), CommanderWindow, CreateTransferWindow, LedgerWindow, ResearchWindow, EntityCard (absorbed by the entity detail pane), the HUD toolbar (replaced by the activity bar and the status strip), the Selector (replaced by the Navigator, slice 0).
- Order queues: four views, three column sets → one queue component.
- Movement: five UIs, three prograde/radial editors → Move to and Manual burn.
- Power: five places → the Power panel and one figure in each entity header.
- Cargo transfer: two UIs → one transfer form.
- Market listing: two editors with different names → one rule editor with one set of names.
- Recycling: one-shot recycle (Production) and the warehouse Recycle bound stay as two features, but both show in Production's Recycle row.
- Hiring: two places → People.
- Planet data: four places → the entity pane Overview (map tooltip keeps a short form).
- The dead controls filed in [agent-notes.md](../agent-notes.md) are removed or wired as the views that hold them are built.

## 7. Shared rules for every panel

From the research principles (§7 of the research note), applied everywhere:
- At most two levels in a panel: the summary header and one row of sections. Anything deeper is a tooltip, a popup editor or a link to another entity.
- Every list is an ImGui table: right-aligned numbers, units in the header, sticky header, sortable, hideable and reorderable columns with saved settings, filter box, compact rows, row hover, row context menu that repeats the inline actions (never the only path).
- Grey when normal, colour only for warning and critical, each with a glyph.
- Values against their limit (stock against capacity, power against demand, fuel against range home) as bars, not bare numbers.
- Every entity name is a link: hover gives a summary, click opens it, right-click lists actions.
- Section titles carry a count or key figure ("Construction (3)", "Stock 82%").
- No number that matters is shown only on hover.
- One way to commit an edit: a cell commits on Enter or focus loss; a form commits on its one button.
- One refusal line style (`CommandRefusalNotice`) under the control that was refused.
- Confirm before anything destructive (delete design, disband, cancel job, remove listing, unseat, colonize, stance change).
- Group with space and `SeparatorText`, not frames inside frames. Three font sizes. Dim labels, bright values.

## 8. Hotkeys

- `1`–`9`, `0`, `-` open the eleven functions in bar order. Shift + the same key opens it in wide mode.
- Ctrl+K palette. `` ` `` log panel. Esc: closes a popup, then wide mode, then opens the Esc menu.
- Today's `1` (component designer), `2` (ship designer), `3` colony, `4` research, `5` fleet, `6` commanders are replaced. F3 stays the log. F1, F2, F4, F5 stay dev. F8 stays feedback. Space and Ctrl+Space stay.
- Every hotkey shows in its tooltip and palette row.

## 9. Single-location games

With one colony and no ships elsewhere, a function panel shows no group headers: just the rows. Headers appear when a second location exists. Location filters stay available.

## 10. Build order

Each slice can ship alone. Old windows stay reachable until the slice that replaces them is done.

0. **Navigator**: replaces the Selector in its place on the right edge. Tree of systems, bodies, colonies, ships and fleets, search, filter chips, right-click menu. Built first because it stands alone and the frame needs it.
   Progress: built 2026-12-17 (`Interface/HUD/Navigator.cs`), not played. The Selector is removed. Known systems as tree roots (the viewed one open); bodies by orbit with colonies, then ships, under the body they are at; nodes holding something of yours start open; two or more asteroids fold as before; the map's body filter still applies. Search and chips All, Mine, Colonies, Ships, Fleets (Fleets is the old fleet tree plus ships not in a fleet). Click: a system shows it on the map, a body or ship is selected and centred (switching system when needed), a colony opens Colony Management, a fleet the fleet window. Right-click on a body, colony or ship gives the map's right-click menu, in any system. Funds row kept at the top until the status strip exists. Tutorial ids kept (`selector-*`); the tutorial text now says Navigator. The tutorial autotest (`--dev-autotest --dev-autotest-tutorial`) passes through it. Not done yet: a status glyph per row; settings for the chips are not saved.
1. **Frame and navigation**: breadcrumb in the status strip, activity bar, status strip with the `[=]` menu, docked function panel and detail pane, log panel, map toolbar, the navigation call with history, remembered selection. At first each icon hosts the existing display for the selected location (Production shows `ColonyProductionDisplay`), so the frame is usable before any view is rebuilt.
   Progress, first part, built 2026-12-17, not played:
   - `StatusStrip` across the top (left of the Navigator): `=` game menu (Esc still works), funds (opens the ledger; moved here from the Navigator), Comms with its unread count, back and forward through what was selected (map clicks included, 50 deep), the breadcrumb (system › … › selection; each segment opens a list of the others at that level, with a filter past 12), then the clock. `TimeControl` draws into it (`DrawContent`); its own window is off. Redone 2026-12-20 across the full width, the Navigator under it: see `docs/design/ui-status-strip.md`.
   - `FunctionBar` down the left edge with the eleven functions. For now each opens the window that holds it today: Production, Mining & Survey, Stock & Logistics, Market and Power open Colony Management on that tab (`OpenOnTab`), on the selected colony or the colony on the selected body; People opens Commanders; Defence the selected ship's fire control, else the colony's Defences tab; Fleets & Orders the fleet window on the selected ship; Research, Finance their windows; Design a menu of the three designers. The lit button closes its window. Tutorial ids `toolbar:colony` and `toolbar:fleet` moved to Production and Fleets & Orders.
   - Map tools (System, Galaxy, Factions, Ruler) on the map filter bar, which now sits under the strip. The old toolbar shows only the game-master buttons.
   - `Navigation` (`Interface/HUD/Navigation.cs`): select, focus and "the selected colony" shared by the Navigator, breadcrumb and bar.
   Progress, second part (slice 1 done), built 2026-12-17, not played:
   - `DockLayout` (`Interface/HUD/DockLayout.cs`), asked by `Window.Begin` for every window: Colony Management, Commanders, Fleets and Ships, Research and Transactions sit in the function panel, right of the function bar and under the strip, full height down to the log. The player can drag its right edge; NoMove. The designers (ship, component, missile) always open wide. Docked windows never come in front of floating ones (Officer Comms, popups).
   - The panel holds one window: opening another closes the one there (`FunctionBar.KeepOneInPanel`), from any entry point.
   - Wide mode: the bar's Wide button or a shift-click on a function stretches the panel over the map to the Navigator. Esc leaves wide mode before it opens the game menu. Wide ends when the panel empties.
   - Detail pane: the entity card now hangs under the map filter bar, left of the Navigator, 420 wide, down to the log; it no longer sits at the bottom right, and the Navigator runs full height.
   - Log panel: the game log docks along the bottom (24% of the screen, at least 160 px) from the left edge to the Navigator; the strip's Log button and F3 toggle it. It starts closed.
   - Still to come with later slices: the detail pane's own header and sections (slice 3), the function panel's own tables (slices 2 and on), the navigation call carrying a section. Fixed-position windows, not ImGui docking (not enabled in this client). Hotkeys unchanged until open question 8 is answered. The debug build's version text sits behind the function bar.
2. **Production**: the first full function view, with the Construction sub-group, Short of column, searchable design picker with inline Queue, wide mode. Sets the table conventions the others copy.
   Progress, built 2026-12-17, not played:
   - `ProductionPanel` (`Interface/Windows/ProductionPanel.cs`), docked, opened by the bar's Production button on the selected colony (or the last one shown). One table of every owned colony and ship with production lines or a construction queue: system and location rows only when there is more than one, then each line with its jobs, then the location's construction queue. Columns: Line / job, Batch, Status, Short of (the job's missing inputs with the amount short; hover for have and need, and which line here can make it), Points left, and ^ v x per job (x asks first; shift on ^ v goes to top or bottom). Batch and Points left show when the table is wide enough. Filter box and "Short only". The location row says the industry head and idle lines, and how many jobs are short.
   - Beside the table (side by side from 900 px, else under it): for a line, New job / Refit / Upgrade. New job is the quantity, Repeat and "Install when done", a design search, and a table of designs, each with its points and a Queue button; designs short of an input for the quantity are amber; selecting one shows its inputs against stock, output and crew. Refit and Upgrade reuse `ColonyProductionDisplay.RefitSection` / `UpgradeSection`. For a location: the industry head seat, recycling, launch pads, yard lists. For a construction queue: `ColonyConstructionDisplay` (add, reorder, remove).
   - Remembered: the selected location and line. Production, then Queue: 2 clicks on the remembered line.
   - Dev autotest `--dev-autotest --dev-autotest-ui-frame` (`DevAutotest.UiFrame.cs`): Early Tech, Production narrow, wide, with a short job, with the log.
   - Not yet: Appraise from a design row; a Queue button in Short of (the missing-inputs feature is switched off, `MissingInputsUi.Enabled`, so it waits for a yes); drag reorder of jobs. Colony Management's Production and Construction tabs are still there.
   - Tutorial: the steps still teach Colony Management. The Production button no longer carries `toolbar:colony`; the autotest opens the colony from the Navigator. With that, the tutorial autotest stops at the warehouse step (the Warehouse tab click does not switch tabs). Left for the end, as asked (17 Dec).

3. **Entity detail pane**: replaces EntityCard and the colony Summary and Layout tabs; links into functions.
   Progress, built 2026-12-17, not played:
   - The entity card is the detail pane (docked in slice 1). For a colony of yours, or a body with one: a row of sections, Overview, Layout and Log. Layout opens the colony's 3D site in Colony Management, wide over the map (Esc comes back). Log shows the colony's (or ship's) log in the pane, 320 px tall.
   - Under the overview, "At <colony>": one row per function with what it holds there now, a click opening it on that colony. Production (jobs, how many short) opens the Production panel; Mining & Survey (mines), Stock & Logistics (% full), Market (listed / capacity), People (empty posts: administrator, industry head, market head) and Power (generation less demand) open Colony Management on that tab until their own panels exist. Warnings are red.
   - For a ship of yours: Fleets & Orders (how many orders), Defence (fire controls) and Production (when it has lines or a construction office).
   - A colony picked in the Navigator or the breadcrumb now selects it and opens the detail pane, not Colony Management (one click more to Colony Management, from the pane's button or a link).
   - Dynamic coloured text in the Production panel and the pane is drawn unformatted (a "%" in it was read as a format code).
   - Not yet: the administrator chip with Assign in the pane; pinning the pane; removing Colony Management's Summary and Layout tabs (with slice 11). The tutorial's "open Colony Management" step can no longer be done from the Navigator (left for the end).

4. **Fleets & Orders**: fleet table, one order queue, Give order list, Move to and Manual burn, Bootstrap and Standing orders editors. Removes five windows.
   Progress, part A, built 2026-12-17, not played (rebuilt in place in `FleetWindow`, so every entry point still works):
   - The fleet list is a table: Fleet / ship (the tree, with drag, drop, right-click and the crew and captain badges as before), Where (the body it is at), Now (its goal, else its first order; hover for the goal's status) and Orders (how many queued).
   - The window stacks the table over the selection's tabs below 1100 px and puts them side by side above it. The ship Summary's three columns stack below 900 px. The Orders tab keeps three columns from 1000 px; narrower, the queue goes across the top (sized to its orders) and the order list and its form share the rest.
   - Give order is one list: Move to, Wait, Refuel at, Jump, Mine asteroids, Geo and Grav survey, Trade, Haul, Move goods, Bootstrap. The This ship / This well / This system bands that repeated the same orders are gone; an order that can reach further shows a Reach choice (greyed with the reason where the command span does not cover it) and the band's sentence. "Plotted moves" (the captain does not replan them) are listed under it, no longer behind a closed Actions header.
   - Target lists have a search box that opens the path to every match, and planets start open, so moons show without a click.
   - `FleetWindow.ShowOrders` opens a ship on its Orders tab: used by the detail pane's Fleets & Orders row, the map menu's Give orders and the bar's Fleets & Orders on a selected ship.
   - The detail pane hides while wide mode is on (it would cover the wide panel).
   Progress, part B, built 2026-12-17, not played:
   - The ship plotting tools open in the detail pane's place beside the map (`DockLayout`, titles "Nav Control: " and "Change Orbit: "), 30% of the screen wide (520 to 860 px); the card waits under them. Their names say what they do: "Burn planner..." (Nav Control: manual thrust, Hohmann, transfer windows, interplanetary, phase change, escape), "Burn now..." (Change Orbit: prograde and radial from the present orbit, newly listed under Plotted moves) and "Warp to a new orbit (pick on the map)..." (Warp Order, still a small floating map tool).
   - A ship's right-click menu no longer offers "Orders Window": its queue is the fleet window's Orders tab (Give orders). Other entities keep their orders list.
   - Disband is a submenu: the second click confirms.
   - Fixed while there: Nav Control's "+Apsis" moved the burn date back (agent-notes, done); "Availible".
   - Not done, left for a later pass with a decision each: folding the three tools into Move to's form (each has map state and its own maths; Nav Control's phase change and escape have no Move to equivalent yet); table editors for Bootstrap and Standing orders (they change how those lists are edited); rename in the table.

5. **Stock & Logistics and Market**, together because they share the rule editor.
   Progress, built 2026-12-17, not played:
   - `StockPanel` ("Stock & Logistics", docked): every colony and ship of yours that holds cargo, grouped by system and location, one row per good (stores summed): Held (red when under its Make or Buy level), Rule as numbers ("make 50 · buy 20 · sell above 100 · recycle above 5"), Mass and Volume when wide, and Install on a colony's component. The location row shows each store's fill. Filter, "With a rule", "Below make or buy". Beside it: for a colony, Transfer cargo..., the warehouse rules (the existing sliders; a picked good fills its search) and the installations; for a ship, its hold. A good with a market office has a link to its listing. Redone 2026-12-20 like Production: see `docs/design/ui-stock-window.md`.
   - `MarketPanel` ("Market", docked): every office you can see (yours first, then "Other factions"), by office or by good (cheapest ask first): Bid, Ask, Stock, and when wide Reserve, Buying, Selling. Beside it: the office as Colony Management showed it (market head, price intel, listings with chart and editor, supply orders, intel, and buy and ship for another faction's office), on the picked good. Redone 2026-12-21 like Production: see `docs/design/ui-market-window.md`.
   - Open question 3 (one stock-rule editor) is not decided: the tables show rules as numbers and both editors stay where they were.
   - The Production and Market panels draw their seat chooser and the appraisal window themselves (they were drawn only by Colony Management, so Seat did nothing outside it).
   - The detail pane's Stock and Market rows open these panels.
   - Not yet: hauls and relocations (Colony Management's Shipping tab); a colony x good grid in wide mode; inline rule editing.

6. **People**: posts, roster, chooser with skills, workforce and welfare, crew and training.
   Progress, built 2026-12-17, not played:
   - `PeoplePanel` ("People", docked), four sections in one row. Posts: every administrator, industry head, market head, captain (not automated ships) and lab scientist, empty ones first in red, each with Fill or Change opening where the post is filled (Colony Management Summary or Staffing, the fleet window on the ship, Research). Roster: the Commanders window's table and card (`CommanderWindow.DrawContent`). Workforce & welfare: each colony's staffed %, civilians, food and water days and supply state (red when short), with the colony's full workforce display under it. Crew & training: each colony, with candidates to recruit, opening its Staffing tab. Redone 2026-12-21 like Production: see `docs/design/ui-people-window.md`.
   - The bar's People button opens it; the detail pane's People row still opens the colony's Staffing tab (that colony's posts).
   - Not yet: choosing a person in the panel itself, with skills (the unused `PeopleChooser`); crew pool, academy and crew market in the panel rather than in Staffing.

7. **Power, Defence, Mining & Survey**.
   Progress, built 2026-12-17, not played:
   - `MiningPanel` ("Mining & Survey"): every body you mine or know deposits on, by system: mines, output a year, survey state; show All, Mined, Deposits not mined, Not surveyed; a filter. Beside it: the colony's mining table and the body's deposits. Redone inside 2026-12-20 like Production: see `docs/design/ui-mining-window.md`.
   - `PowerPanel` ("Power"): every colony and ship of yours, short ones first: generation, demand, balance (red when short). Beside it: the colony's or ship's power display (history, priority order, plants, storage). Redone 2026-12-21: see `docs/design/ui-power-window.md`.
   - `DefencePanel` ("Defence"): every armed colony and ship, engaging first, each fire control's target, firing or holding, and weapons assigned. Beside it: the fire-control display.
   - The bar's Mining & Survey, Power and Defence buttons and the detail pane's Mining, Power and ship Defence rows open these panels. Colony Management's tabs for them stay until slice 11.

8. **Research and Finance**.
   Progress, built 2026-12-17, not played:
   - Research lists the labs in every known system (it listed only the system on the map). Available techs have a search box and a Queue button on each row (double-click still queues); the empty-queue and idle hints say so.
   - Finance (the ledger) opens on a Transactions tab: one table, newest first, for the last 30 days, this year or all, with a search on description and category, and the period's count, income, spending and net above it; only the rows on screen are drawn. The Year › Month › Category tree stays as "By month"; Flow is unchanged. Assets valuation starts open.

9. **Design**: the list and wide-mode hosting of the existing designers. Redesigning the designers' insides is a later plan.
   Progress, built 2026-12-18, not played (API addition approved 18 Dec):
   - API: the design snapshot (`ComponentDesignsSnapshot`, pushed as `ComponentDesignsChanged`) now also carries `ShipDesigns` (id, name, version, obsolete, valid, mass, crew, cost, industry points, component count) and `MissileDesigns` (id, name, version, obsolete, mass). It is pushed again after a ship design is saved, deleted or marked obsolete. `ShipView.DesignId` names the design a ship was built from, so the client counts ships in service. The designers still compute on the client; only the list comes through the API.
   - `DesignPanel` ("Design", docked): New ship / component / missile; filter by name or type; hide obsolete. One table: Ships (version or P for prototype, in service, mass, Mark obsolete, Delete with a second click to confirm), Components grouped by type (mass, Mark obsolete), Missiles. A row opens its designer on that design, wide over the map (2 clicks from the map). Unsaved changes in the ship designer are asked about first.
   - Designers take an `OpenDesign` hook on their registration (`DevToolRegistration.OpenDesign`), used by the panel and by the palette, which now finds ship and missile designs by name.
   - Tabs, built 2026-12-25, not seen in the GUI: All designs | Ship | Component | Facility over the panel (`DesignTabs`). A tab shows its designer as it was left; Component and Facility are the component designer with a draft each (`ComponentDesignWindow.DrawEmbedded(facility)`). A facility is a template that mounts on a planet and not on a ship, fighter or missile. The missile designer has no tab. A part saved in one tab is in the ship designer's list when it is next drawn. The Component Designer window opened from the palette has its own draft.
   - The detail card hides while a designer is open (it drew over it).
   - Not yet: Copy from the list; a component's prototype mark (needs the engine's design data); deleting a component or missile design (no command exists).

10. **Palette, alerts linked to their fix, pinning.**
   Progress, built 2026-12-17, not played:
   - `CommandPalette` (Ctrl+K, or "Go to..." on the strip): type part of a name; arrows and Enter, or a click. It finds the eleven functions (Design opens the ship designer), the game log, Officer Comms, the game menu, the map tools, Colony Management, the designers, every known system, and every named body, colony and ship in them (yours marked), ranked: starts with, then a word starting with, then contains. Esc or a click elsewhere closes it.
   - Alerts on the strip ("Alerts (N)", red; "No alerts" otherwise). Each line opens where it is fixed: funds below zero (ledger), colonies short of food or water (People, Workforce), colonies or ships short of power (Power, on the first), jobs short of an input (Production, short only), empty colony posts (People, Posts), ships without a captain (fleet window on the first), labs with nothing queued (Research).
   - `FunctionBar.Activate` and `FunctionBar.Functions` let the palette open a function and light its button.
   - Not done: pinning; per-type alert settings (show, pause, hide), which the research suggests and which need a yes.

11. **Remove the old windows and the HUD toolbar and Selector.**
   Written 2026-12-18. Every piece of Colony Management (CMW), each with its new home. Slice 11 is done when nothing in this list still opens CMW, and then CMW, CommanderWindow and CreateTransferWindow are deleted. Rows marked (new) are things no panel does yet.

   CMW tabs:
   - Summary, Colony: name, administrator with Assign (new: the administrator chooser moves out of CMW into a shared `AdministratorChooser`, drawn by the detail pane and the People panel); `ColonyView.Display` figures, power ring, infrastructure, planet and atmosphere. Home: the detail pane's Overview (most is already there; administrator and the planet rows for an owned colony are new).
   - Summary, Installations and Stockpile, Initiate Transfer. Home: Stock & Logistics (already there: installations, hold, Transfer cargo...).
   - Workforce. Home: People, Workforce & welfare (already there).
   - Production, Construction. Home: Production (done).
   - Warehouse. Home: Stock & Logistics (done).
   - Market, including another faction's office with Buy and ship. Home: Market (done).
   - Shipping (relocations and hauls of one office). Home: Stock & Logistics, a Relocations and hauls view over every office (decided 18 Dec).
   - Mining. Home: Mining & Survey (done). Power: Power (done). Defences: Defence (done).
   - Staffing, Industry and Market seats. Home: People, Posts: picking an industry or market head row shows `IndustrySeatDisplay.DrawStaffing` / `MarketSeatDisplay.DrawStaffing` beside the table (new); the seat choosers are drawn by the People panel too.
   - Staffing, Crew pool, Recruitment, Naval Academy, Crew market. Home: People, Crew & training: picking a colony shows these four for it beside the list (new). The code moves out of CMW into `ColonyStaffingDisplay` (crew pool, recruitment, academy with its class, command and crew courses), unchanged.
   - Layout (the 3D site). Home: a `ColonyLayoutWindow` ("Colony Layout", wide only, like the designers) hosting `ColonyLayoutDisplay`, opened from the detail pane's Layout section (new window, same display).
   - Log. Home: the detail pane's Log (done).
   - The colony list (yours by system, other factions by faction). Home: the Navigator (Colonies chip) and the detail pane.
   - Other factions' colonies (CMW showed Summary, Market and Shipping read-only). Home: the detail pane for the summary; Market for the market and shipping (the panel already lists other factions' offices).

   Links into CMW today, each repointed:
   - `EntityCard`: the Colony Management button and the colony links on a body → select the colony (detail pane). People row → People panel, Posts. Layout → the Colony Layout window.
   - `PeoplePanel`: administrator Fill/Change → the administrator chooser; industry and market head → the seat detail in Posts; crew rows → Crew & training on that colony.
   - `CommanderWindow.OpenRecruitment` → People, Crew & training on that colony.
   - `SystemWindow` colony link → `Navigation.Select` (detail pane).
   - `CommandPalette` "Colony Management" entry → removed (colonies are found by name).
   - `FunctionBar` docked list and `DockLayout` panel titles → drop "Manage Colonies" and "Commanders".
   - Hotkey `3` (toggles CMW) → the Production panel until open question 8 is answered; `6` (Commanders) → People.
   - Tutorial: the `ColonyWindowOpened` trigger and the `card-colony` highlight → the colony's detail pane being open. Rewritten with the tutorial fixes at the end; until then the trigger reads the detail pane.

   Progress, built 2026-12-18, not played:
   - Colony Management is deleted, and so is EntityUIWindowSelector (dead). Nothing opens Colony Management.
   - `ColonyStaffingDisplay` (moved from CMW unchanged): crew pool, recruitment, naval academy, crew market. People's Crew & training is a table of colonies (crew pool, academies, candidates) with the chosen colony's staffing beside it. `PeoplePanel.OpenCrew` replaces `OpenRecruitment` (the roster's Recruit button).
   - `AdministratorChooser` (moved from CMW): the administrator button sits in the detail pane's colony overview, and People's Fill/Change on an administrator post opens it. Colonies with no administrative post no longer list an empty administrator post.
   - People, Posts: Fill/Change on an industry or market head shows that seat under the table (the seat displays CMW used); the seat choosers are drawn by the panel.
   - `ColonyLayoutWindow` ("Colony Layout", wide only) holds the 3D site; the pane's Layout section opens it. The card hides under it, as under the designers.
   - The card's Colony Management button is gone (the pane is the colony view); the colony links on a body select the colony. The System Viewer's colony link selects it. The pane's People row opens People.
   - Relocations and hauls (decided 18 Dec: Stock & Logistics): the Stock panel has two views, Goods and "Relocations and hauls (n)", the second listing every office you can see with any (yours first, then other factions' offices that grant you trade), each with `ShippingDisplay`. A haul's "Claim with..." lists your ships with a hold in that system (it used the hidden primary selection). The Market office detail links there when the office has any.
   - Hotkeys: `3` opens Production, `6` People (open question 8 still decides the full scheme).
   - Tutorial: the "colony window opened" step now passes when a colony is selected. The steps that point at Colony Management tabs (`colony-tab:*`) point at nothing until the tutorial is rewritten.
   - CommanderWindow stays as the roster's drawing code (People draws it) and is no longer opened on its own. CreateTransferWindow stays: Stock & Logistics uses it.

   Other windows removed in this slice: CommanderWindow (its content is drawn by People; `OpenRecruitment` moves to `PeoplePanel`), CreateTransferWindow only if Stock's transfer no longer uses it (check first; it stays if it does), EntityUIWindowSelector (dead), the HUD toolbar's non-SM buttons (already gone). Not removed in this slice: OrdersListWindow (still used for non-ship entities), NavWindow and ChangeCurrentOrbitWindow (wait on folding them into Move to), LedgerWindow and ResearchWindow (they are the Finance and Research panels).

12. **Finishing (asked for 18 Dec: "finish up what's left")**, built 2026-12-18, not played:
   - Hotkeys as §8 (open question 8 taken as proposed): `1`–`9`, `0`, `-` press the eleven functions in bar order (a second press closes, Shift opens wide); `` ` `` and F3 the log. The designer keys `1` and `2` are gone (Design is `0`). Each function's tooltip and palette row names its key.
   - The detail pane's Keep button holds it on its entity while others are selected; closing the pane lets it follow again. (The pin icon beside it still pins the camera.)
   - Status strip: "Labs busy/all" (amber with an idle lab), hovering lists what each lab is on, a click opens Research.
   - Log: "Follow selection" (on by default) sets the log's entity filter to the selected colony or ship when it has events, and clears it when it has none.
   - Fleets & Orders: double-click a fleet in the table to rename it. Standing orders rows have ^ v x inline (the right-click menu stays). The fleet Bootstrap crate list is a table: crate, count, ^ v x. (Folding the plotting tools into Move to is still not done: see the slice 4 note.)
   - Navigator: a red "!" at the right of a colony or ship of yours that is short of food, water or power; hovering says which. The alerts, the pane's People row and People's Posts now all count an administrator post only where the colony has one, and a market head only where there is a market.
   - Stock rules (open question 3 taken as proposed): a colony's Rule cell in Stock & Logistics opens an editor with the four bounds as numbers (make up to, buy below, sell above, recycle above for parts), Save, Clear, Cancel; the pairs are checked before sending. The four-handle sliders beside the table stay.
   - Production: a selected design has Appraise (not for ship designs).
   - Tutorial rewritten for the function-first frame: select the colony, then Production (+ Job, the design, Queue; the colony row for the industry seat), Stock & Logistics (the colony row, the Make handle), Market (the office's Seat), then the ship steps as before. New outline ids: `function:<Function>` on every bar button, `production-location:`, `stock-location:`, `market-office:`. A step now finishes on the mouse release over its target, not the press: the next briefing takes focus, and a button pressed but not yet released lost its click. Officer Comms now opens at the bottom right of the map (first use only; a saved position stays), clear of the docked panel. The dev autotest plays the whole tutorial to Completed.
   - Map tools (System, Galaxy, Factions, Ruler) moved to the right end of the status strip. The map filter bar (the body-type toggles) is gone; the same filters stay in Settings > Map. The detail pane now starts just under the strip.
   - Design panel hosts the designers: a row or New button shows the designer to the right of the list in the same window, which goes wide (over the map; the detail pane hides). The designers drop their own design lists there; the component designer keeps its template list only for a new component, and the ship designer keeps Copy Design as a button above it. "Close designer" goes back to the list alone. The palette and the missile designer's "Open Component Designer" open the panel. The designers' own windows remain for the GM toolbar.
   - The person chooser (administrator, heads, captains) shows each person's experience, skills and bonuses on hover and under the list for the one picked.

13. **Inside the windows (asked 18 Dec)**: each window redone from what the player asks of it, not from its old layout; the
    frame's open questions wait. Production first, built 2026-12-18: [design/ui-production-window.md](../design/ui-production-window.md).

Engine work these depend on, not part of the slices: per-value history for sparklines and per-type alert settings (show, pause, hide). Both are research suggestions and need a yes before they are built.

## 11. Open questions

1. **Factions** (stance and grants): map toolbar as proposed, a twelfth icon, or inside Market?
2. **System Viewer and Galaxy**: map toolbar as proposed, or rows in Mining & Survey (bodies) and a galaxy section?
3. **One stock-rule editor**: numbers in cells (proposed for the tables) with the four-handle slider kept in the detail pane, or one of the two only?
4. **Officer Comms**: a status-strip item that opens the floating window (proposed), or a tab of the log panel?
5. **Ship construction**: the ship's construction office appears as a location in Production (proposed). Should it also show in the ship's entity pane?
6. **Foreign colonies**: their markets in a Foreign group in Market (proposed). Anything else of theirs beyond the entity pane?
7. **Tech tree**: the visualiser is a dev tool. Make it a wide-mode section of Research?
8. **Hotkeys**: replace today's `1`–`6` with the function order (proposed)?
9. **Group threshold**: expand location groups by default up to 6 locations (proposed)?
10. **Designers' insides**: the ship designer is the densest single screen (five panels and a toolbar). A separate plan after slice 9?
11. **Hit Replay Viewer** (about 40 controls): leave as a floating window for now?
12. **Missile designer** cannot save (no create-ordnance command). Moving it to Design does not fix that; it stays a known gap.
