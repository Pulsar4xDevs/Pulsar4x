# UI inventory: windows, controls and click depth

Status: reference, 2026-12-17, on branch `ui-work` (from `DamageBranch` at `785c83114`). Read-only survey, no code changed. Input for the UI redesign; the research it pairs with is [ui-dense-information-research.md](ui-dense-information-research.md).

Goal of the redesign: every action and every piece of information at most 2 clicks from the map (3 for a few), and dense windows restructured so they can be scanned.

## How to read this

- **Baseline "MAP"**: a game is loaded, the system map is visible, no windows are open, nothing is selected.
- Every click is 1: a button, a tab, a tree node or header that starts closed, opening a combo (1) and picking from it (1), a list row, a right-click menu (1) and its item (1). Hover is 0. A keyboard shortcut is written `K:<key>` and kept apart from clicks.
- "+E" means the path needs the target's label on the map (or its row in the right-edge Selector).
- Part 1 gives the clicks to **open** each window. Parts 2 and 3 count clicks **inside** a window or tab once it is open. The total is the sum. The table below does the sums for the worst items; they are approximate.

Paths: `Pulsar4X.Client/` unless marked `Host/` (`Pulsar4X.Client.Host/`).

## Summary: items more than 2 clicks from the map

Sorted worst first. Entry cost + in-window depth = total.

| Item | Path | Total clicks |
|---|---|---|
| Edit a fleet's Bootstrap list | Fleet (1) + 10–12 in window | 11–13 |
| Add a Standing Orders rule | Fleet (1) + 10 | 11 |
| Nav Control transfer window: compute and commit | right-click ship +E, Nav Window (2) + Transfer Windows → target → Compute → cell → Make it so (6) | 8 |
| Foreign market bars (good combo) | Colony (1) + pick foreign colony (1) + Market (1) + 5 | 8 |
| Queue a refit | Colony (1) + Production (1) + 4–6 | 6–8 |
| Queue a production job | Colony (1) + Production (1) + New Job → design combo → pick → Queue (4) | 6 |
| Add intel (Market → Intel) | Colony (1) + Market (1) + 4 | 6 |
| Order a weapon to fire | Fleet (1) + ship (1) + Fire Control (1) + target → Open Fire (3) | 6 |
| Move a ship to a moon | Fleet (1) + ~5 (planets start collapsed in the target tree) | ~6 |
| A design's inputs and costs (Production) | Colony (1) + Production (1) + 3 | 5 |
| Ledger: one transaction | Funds row (1) + year → month → category (3), no search | 4–5 |
| Warp or Nav plotter from the Fleet window | Fleet (1) + ship + Orders + [Actions] + plotter | 4–5 |
| Seat a colony officer / run a course | Colony (1) + Staffing (1) + 2–3 | 4–5 |
| Ship design style rules | Ship designer (1) + Rules → inherit → value (3–4) | 4–5 |
| Install a component from colony cargo | Colony (1) + Stockpile (closed) → right-click → Install (3) | 4 |
| Component designer: property choice | Component designer (1) + template → property combo → pick (3) | 4 |
| Crew market, price intel, warehouse category, construction queue edit | Colony (1) + tab (1) + 2 | 4 |
| Queue a tech | Research (1) + category combo (2) + double-click (1) | 2–4 |
| Any colony tab for a colony other than the first | Colony (1) + pick colony (1) + tab (1); via the Selector row it is 2 | 3 |
| Fire Control tab | Fleet (1) + ship (1) + tab (1) | 3 |
| Assign a ship captain | Fleet (1) + ship (1) + captain button (1) | 3 |
| Change faction stance; read an Officer Comms message | window (1) + 2 | 3 |
| Settings (mouse only) | System Viewer → View Options → Edit... | 3 (or `K:Esc` + 1) |
| Game Log without F3 | Esc → Settings → Debug → Show Log | 3 + Esc |
| Dev windows | Esc → Settings → Debug → checkbox | 3 + Esc |
| SM system preview map | SM mode + Galaxy → star → Preview → Open map | 4 + Esc |
| Power generation window | none | unreachable |

Map-only entries (no other way in, need the ship's label on screen): Change Orbit, Orders List, maneuver nodes (click the selected ship's orbit line). Warp and Nav also open from the Fleet window but at 4–5 clicks.

## Main problems found

1. **No mouse route to the main menu in a game.** Save, Load, Settings and Quit are behind `K:Esc` only.
2. **Hidden or single entry points.** The Ledger opens only from the Selector's Funds row. The Game Log has no button. Ship plotting windows open only from the map right-click menu, which needs a visible label; the Selector has no right-click menu.
3. **Two deep windows.** Fleets and Ships (4,577 lines): 3-column Orders tab with ~18 order forms, repeated order lists, a closed "Actions" header, a tab set that changes with the selection. Manage Colonies: 13 tabs, with five displays stacked in the Market tab and six sections in Staffing.
4. **Duplication.** Order queues in four places with three column sets. Movement split across five UIs (Fleet Trip, Warp Order, Nav Control, Change Orbit, maneuver node panel), three with their own prograde/radial editor. Power shown in five places. Planet data in four. Two cargo transfer UIs. Two editors for the same market listing (Market fields + Set; Warehouse 4-handle slider) with different names.
5. **Misfiled content.** Food, water and satisfaction under Workforce; relocation listings under Shipping; intel under Market while hauls are under Shipping; crew market at the bottom of Staffing.
6. **Hidden interactions.** Double-click to queue research; drag-only power priority; ctrl-click/double-click/Alt on warehouse sliders; Install only by right-click; Warp Order by map clicks, Shift+click and right-click; maneuver nodes by clicking an orbit line.
7. **Inconsistency.** About nine ways to show a refused command; six ways to commit an edit (Apply, Update listing, Set, Set+checkbox, drag-release, quantity+button). The right-click menu closes for some items and not others.
8. **No confirmation** on delete ship design, disband fleet, Colonize, change stance, cancel job, remove from queue, unseat, remove listing.
9. **Hotkeys mostly undocumented**; only F8 is named in the UI. No hotkey for Galaxy, Factions, Comms, Ruler, System Viewer, Ledger, Settings, Save, Missile designer. Commanders and Officer Comms share a toolbar icon.
10. **People are picked blind.** The person chooser shows no skills; Commanders is a read-only roster with no assign or jump-to-post. An unused `PeopleChooser` (list + detail) is in `Interface/DisplayHelpers.cs`.

Dead and broken controls are filed as open items in [agent-notes.md](../agent-notes.md).

## Building blocks already in the code

`PowerBars.Rows` (compact rows, click to expand, drag to reorder); `CrewBars.GatedButton` (disabled button with the reason on hover); `CommandRefusalNotice` (shared refusal line); `ReorderDrop`; `DesignFilterWidget`; the Market tab's segmented buttons, fact boxes and chart; radial gauges; `DotSlider`; the multi-handle range slider; `TabItem.Begin` (open a window on a given tab; CMW has its own copy); the `TutorialHighlight` click-path model; the unused `PeopleChooser`.

---

## Part 1: Getting to each window


Scope: how the player gets to each window. Paths are relative to `Pulsar4X/Pulsar4X.Client/` unless prefixed `Host/` (= `Pulsar4X/Pulsar4X.Client.Host/`).
Click convention as specified. Baseline **MAP** = game loaded, map visible, no windows open, nothing selected. `K:<key>` = keyboard shortcut. "entity on screen" = the target's map label/disc must be visible (labels are hidden below per-type zoom thresholds and when filtered out; see section 6).

---

### 1. Main screen at baseline (what is always visible)

Opened by `GlobalUIState.ActivateGameUI` (State/GlobalUIState.cs:89-102): TimeControl, ToolBarWindow, Selector, EntityFilterBar. MainMenuItems is opened at start-up (GlobalUIState.cs:255) and re-opened whenever no game is loaded (PulsarMainWindow.cs:176-187). **There is no menu bar.** In-game, the main menu can only be opened with K:Esc.

#### 1a. Toolbar (ToolBarWindow, Interface/HUD/ToolBarWindow.cs) – floating, no fixed position (none set; imgui.ini decides), 32x32 image buttons, hover = tooltip, button shows "pressed" colour while its window is open. Each button toggles its window (1 click open, 1 click close).

Order is by `Order` value (built-ins 130–190, host-registered tools merged in; ToolBarWindow.cs:46-157):

| # | Order | Tooltip text | Opens (toggle) | Defined at | Hotkey |
|---|---|---|---|---|---|
| 1 | 100 | "Design a new component or facility" | ComponentDesignWindow (host) | Host/DevToolWindows.cs:102-110 | K:1 |
| 2 | 110 | "Design a new Ship" | ShipDesignWindow (host) | Host/DevToolWindows.cs:112-120 | K:2 |
| 3 | 120 | "Design a new Missile" | MissileDesignWindow (host) | Host/DevToolWindows.cs:122-130 | – |
| 4 | 130 | "Colony Management" | ColonyManagementWindow | ToolBarWindow.cs:48-57 | K:3 |
| 5 | 140 | "Research" | ResearchWindow | ToolBarWindow.cs:59-67 | K:4 |
| 6 | 150 | "Fleet & Ship Management" | FleetWindow | ToolBarWindow.cs:69-78 | K:5 |
| 7 | 160 | "Commanders" | CommanderWindow | ToolBarWindow.cs:80-87 | K:6 |
| 8 | 165 | "Factions" | FactionStanceWindow | ToolBarWindow.cs:89-96 | – |
| 9 | 167 | "Officer Comms: briefings and reports from your administrators and captains" | OfficerCommsWindow | ToolBarWindow.cs:98-105 | – |
| 10 | 170 | "Galaxy Browser" | GalaxyWindow | ToolBarWindow.cs:107-115 | – |
| 11 | 180 | "Measure distance" | DistanceRuler | ToolBarWindow.cs:117-125 | – |
| 12 | 190 | "View objects in the system" | SystemWindow ("System Viewer") | ToolBarWindow.cs:127-135 | – |

Second toolbar `##SMToolbar` only while SM (game-master) mode is on (ToolBarWindow.cs:178-181): "View SM debug info about a body" → SMWindow (Host/DevToolWindows.cs:144-148).

Note: #7 Commanders and #9 Officer Comms use the **same icon** (`Img_Commanders`, ToolBarWindow.cs:82,100).

#### 1b. TimeControl (Interface/HUD/TimeControl.cs) – top-left, no title bar
| Control | Clicks | Line |
|---|---|---|
| Expand arrow (shows clock time + tick-frequency slider + unit combo) | 1 | 78 |
| Date text | 0 (display) | 83 |
| Tick length slider 1–60 (drag; Ctrl+click = type value via DotSlider) | 1 drag | 88 |
| Tick unit combo (ms … years) | 1 + 1 | 93 |
| Play/Pause image button | 1 (K:Space) | 100 |
| Single step (only while paused) | 1 (K:Ctrl+Space) | 112 |
| Pause reason "Paused: <reason> — <msg>" (only when paused by an event) → selects+centres the entity (opens EntityCard) and opens GameLogWindow on that event | 1 | 240-264 |
| (expanded) frequency slider / unit combo | 1 / 1+1 | 144 / 153 |

#### 1c. Selector (Interface/HUD/Selector.cs) – right edge, 256 px wide, transparent, height stops above an open EntityCard. Five collapsing sections, all open by default (line 136):
| Section | Row click (1) does | Line |
|---|---|---|
| Corporation "<Name> [ABBR]" | "Funds …" row → **LedgerWindow** (only entry point). Hover tooltip: banner, exact funds, running costs, days until broke | 222-237 |
| Systems | switch map to that system | 249-251 |
| Celestial Bodies (tree of stars/planets/moons…, filtered by EntityFilterBar; ≥2 asteroids folded into closed "Asteroids (N)" node = +1) | select body, open EntityCard, centre camera | 398-403, 351 |
| Colonies (owned only) | switch system + open ColonyManagementWindow on that colony | 443-447 |
| Fleets (fleet → sub-fleets → ships, flagship ⚑) | fleet row → FleetWindow on fleet; ship row → switch system, select, open EntityCard, centre | 470-473, 523-551 |
| Gear "⚙" on first header ("Configure sections") | 1 → checkboxes per section (1 each) → "Save" (1) | 151-157, 159-181 |
Selector can be hidden only via Settings > Debug "Show Selector" (SettingsWindow.cs:380-383).

#### 1d. EntityFilterBar (Interface/HUD/EntityFilterBar.cs) – top-right, left of Selector
Nine 1-click toggle buttons `? * P D M A C H S` (Unknown, Stars, Planets, Dwarf Planets, Moons, Asteroids, Comets, Colonies, Ships), tooltip "Hide X"/"Show X" (line 76-88). Affects map labels/clickability and the Selector body tree.

#### 1e. Map (mouse)
| Action | Effect | Code |
|---|---|---|
| Left-click entity label, or body disc (planets/moons/asteroids/comets only) | select (LastClickedEntity; becomes PrimaryEntity unless an order window is active), opens/reuses the single **EntityCard** (bottom-right) | GlobalUIState.cs:888-911; Rendering/Labels/EntityLabel.cs:152-161; Rendering/Icons/SysBodyIcon.cs:93-106 |
| Right-click entity label or body disc (no drag) | selects (Alt button) and opens **map context menu** (EntityContextMenu) | EntityLabelExtCombo.cs:54-59; SysBodyIcon.cs:101-105; GlobalUIState.cs:859-886 |
| Hover a grouped label (several entities share a spot) | hover popup: "View <name>" + one item per grouped entity (click = select + EntityCard) | EntityLabelExtCombo.cs:84-130 |
| Left-click on the selected thrust-capable ship's orbit line | places maneuver node, opens **ManeuverNodePanel**; drag node marker to move | GlobalUIState.cs:575-676 |
| Left-drag | pan; right-drag: orbit/tilt 3D view; wheel: zoom | GlobalUIState.cs:291-387 |
Stars and ships are clickable **only via their label** (icon itself is not interactable: SystemMapRendering.cs:248-258, 320, 343). Labels are disabled when hidden by zoom threshold / filter (SystemMapRendering.cs:530-541).

#### 1f. EntityCard (Interface/Windows/EntityCard.cs) – appears on any primary selection, bottom-right, one at a time
Header (all types): Zoom-to-this (418), Pin camera (434), Close X (450). Body content by type (556-583):
- Ship: orbit parent link (956, re-selects parent), "Fleet & Ship Management" → FleetWindow.OrderShip (owned, 997) / InspectShip read-only (foreign, 1004).
- Colony: "Colony Management" → ColonyManagementWindow on that colony (593).
- Planet/Dwarf/Moon/Asteroid/Comet: "Your colonies" / "Other factions" buttons per colony on the body → ColonyManagementWindow (611, 628); "Minerals" collapsing header (+1).
- Star / generic: orbit parent link, Actions (orders) header.
EntityCard entry points: map left-click (1), Selector body/ship row (1), pause-reason text (1), Officer Comms "Focus: <target>" (OfficerCommsWindow.cs:256, 292-302), EntityCard/Fleet/Colony "orbiting"/planet name links (EntityCard.cs:654,956; FleetWindow.cs:449-453, 3807; ColonyManagementWindow.cs:478-481), map hover-popup items, Fleet tree ship right-click "View Ship" (FleetWindow.cs:4068-4071), SystemWindow foreign-colony button (SystemWindow.cs:231-233).

---

### 2. Window / panel entry table

Min clicks from MAP. "+E" = needs the entity on screen (or found in Selector).

| Window / panel | Class file | Entry paths | Min | Hotkey |
|---|---|---|---|---|
| Main menu ("Pulsar4X Main Menu") | Interface/Menus/MainMenuItems.cs | K:Esc toggle (Input/SystemMapHotKeys.cs:26-28); auto when no game loaded (PulsarMainWindow.cs:186); Load cancel (LoadGame.cs:115); New Game cancel (NewGameMenu.cs:548). **No mouse path in-game.** | key only | Esc |
| ColonyManagementWindow ("Manage Colonies") | Interface/Windows/ColonyManagementWindow.cs | Toolbar "Colony Management" (1) [auto-selects first owned colony; another colony +1 in left tree]; Selector Colonies row (1) [that colony]; map click colony/body +E (1) → card "Colony Management"/colony button (1) = 2; SystemWindow: toolbar (1) → colony button in table (1) = 2 (SystemWindow.cs:223-229); Commanders "Recruit" → Staffing tab (CommanderWindow.cs:116-117) = 2 | 1 | K:3 |
| ResearchWindow | Interface/Windows/ResearchWindow.cs | Toolbar "Research" (1) | 1 | K:4 |
| FleetWindow ("Fleet & Ship Management") | Interface/Windows/FleetWindow.cs | Toolbar (1); Selector fleet row (1); map ship +E: click (1) → card "Fleet & Ship Management" (1) = 2; map right-click ship +E (1) → "Give orders" (1) = 2 (EntityContextMenu.cs:50-55); Selector ship row (1) → card button (1) = 2; OrdersListWindow "Give orders" (OrdersListWindow.cs:201-204) | 1 | K:5 |
| FleetWindow on a specific ship | same | Selector ship (1) → card button (1) = 2; Toolbar (1) → ship in tree (1) = 2 (fleet nodes DefaultOpen, FleetWindow.cs:3891) | 2 | – |
| Fleet "Fire Control" tab | FleetWindow.cs:513-526 | Toolbar (1) → ship (1) → "Fire Control" tab (1) = 3; card route = 3. (The direct entry `FireControlBlankMenuHelper` exists only in the dead EntityUIWindowSelector.) | 3 | – |
| CommanderWindow | Interface/Windows/CommanderWindow.cs | Toolbar "Commanders" (1) | 1 | K:6 |
| FactionStanceWindow | Interface/Windows/FactionStanceWindow.cs | Toolbar "Factions" (1) | 1 | – |
| OfficerCommsWindow | Interface/Windows/OfficerCommsWindow.cs | Toolbar (1); **auto-opens** on new Tutorial/Alert message (OfficerCommsWindow.cs:128-144); dev Comms Preview (Host/DevTools/CommsPreviewWindow.cs:55) | 0/1 | – |
| GalaxyWindow ("Galaxy Browser") | Interface/Windows/GalaxyWindow.cs | Toolbar (1) | 1 | – |
| SmSystemPreviewMapWindow | Interface/Windows/SmSystemPreviewMapWindow.cs | SM mode only: Galaxy Browser (1) → star row (1) → "Preview (detached)" (1) → "Open map" (1) = 4 (GalaxyWindow.cs:155, 239, 288) + SM mode on | 4 + K:Esc | – |
| DistanceRuler ("Measure distance") | Interface/Windows/DistanceRuler.cs | Toolbar (1) | 1 | – |
| SystemWindow ("System Viewer") | Interface/Windows/SystemWindow.cs | Toolbar "View objects in the system" (1) | 1 | – |
| LedgerWindow (finances) | Interface/Windows/LedgerWindow.cs | Selector Corporation "Funds" row (1) – **only entry** (Selector.cs:222-223). Tabs Statement/Flow (+1) | 1 | – |
| GameLogWindow | Interface/Windows/GameLogWindow.cs | K:F3; pause-reason text in TimeControl (1, only when event-paused); K:Esc → Settings (1) → Debug tab (1) → "Show Log" (1) = 3 (SettingsWindow.cs:364-368). **No toolbar button.** | 1 (cond.) / F3 | F3 |
| EntityCard | Interface/Windows/EntityCard.cs | see §1f; map/Selector click (1) | 1 (+E) | – |
| Map context menu | Interface/Menus/EntityContextMenu.cs | right-click entity label/disc +E (1) | 1 (+E) | – |
| RenameWindow (popup "Rename") | Interface/Windows/RenameWindow.cs | right-click entity +E (1) → "Rename" (1) = 2; Fleet tree: toolbar (1) → right-click fleet (1) → "Rename" (1) = 3 (FleetWindow.cs:4040-4046) | 2 (+E) | – |
| CreateTransferWindow (cargo) | Interface/Windows/CreateTransferWindow.cs | right-click ship/colony with cargo +E (1) → "Cargo" (1) = 2; Fleet: toolbar (1) → ship (1) → Summary "Initiate Transfer" (1) = 3 (FleetWindow.cs:787-792); Colony: toolbar (1) → Summary "Initiate Transfer" (1) = 2 for auto-selected colony, else +2 (ColonyManagementWindow.cs:542-545) | 2 | – |
| WarpOrderWindow ("Warp to a new orbit") | Interface/Windows/WarpOrderWindow.cs | right-click warp-capable ship +E (1) → "Warp to a new orbit" (1) = 2; Fleet: toolbar (1) → ship (1) → Orders tab (1) → [captained: "Actions" header (1)] → "Warp plotter..." (1) = 4–5 (FleetWindow.cs:850-853, 1020-1021, 1120-1131) | 2 (+E) | – |
| NavWindow ("Nav Window") | Interface/Windows/NavWindow.cs | right-click thrust ship +E (1) → "Nav Window" (1) = 2; Fleet → ship → Orders → [Actions] → "Nav plotter..." = 4–5 (FleetWindow.cs:1022-1023) | 2 (+E) | – |
| ChangeCurrentOrbitWindow ("Change Orbit: …") | Interface/Windows/NewtonOrderWindow.cs | right-click thrust ship +E (1) → "Change current orbit" (1) = 2 – **only entry** | 2 (+E) | – |
| OrdersListWindow (named, one per entity) | Interface/Windows/OrdersListWindow.cs | right-click entity with orders +E (1) → "Orders Window" (1) = 2 – **only entry** (EntityUIWindows.cs:186-189) | 2 (+E) | – |
| ManeuverNodePanel | Interface/Windows/ManeuverNodePanel.cs | click thrust ship +E (1) → click its orbit line (1) = 2 (GlobalUIState.cs:575-676); Fleet → ship → Orders tab → click editable maneuver order (FleetWindow.cs:3718-3719) = 4 | 2 (+E) | – |
| PowerGenWindow | Interface/Windows/PowerGenWindow.cs | Only via EntityUIWindowSelector, which is **never instantiated** → **unreachable** | ∞ | – |
| EntityUIWindowSelector ("Actions" icon palette) | Interface/Menus/EntityUIWindowSelector.cs | `GetInstance()` has no caller → **dead, never shown** | ∞ | – |
| HeadCardWindow (person card for a colony seat) | Interface/Windows/HeadCardWindow.cs | Colony toolbar (1) → admin portrait on Summary (1) = 2 (ColonyManagementWindow.cs:573); Production tab (1) → industry-head portrait (1) = 3 (IndustrySeatDisplay.cs:82); Market tab (1) → market-head portrait (1) = 3 (MarketSeatDisplay.cs:86). Seat must be held. | 2 | – |
| PersonAssignmentWindow (chooser) | Interface/Windows/PersonAssignmentWindow.cs | Colony (1) → Summary admin button (1) = 2 (ColonyManagementWindow.cs:578-580, 607); Colony → Staffing tab → industry/market seat button = 3; Research (1) → "Assign Scientist"/name button (1) = 2 (ResearchWindow.cs:216-225); Fleet (1) → ship (1) → captain button (1) = 3 (FleetWindow.cs:1415-1416, 1437) | 2 | – |
| SettingsWindow ("Game Settings") | Interface/Menus/SettingsWindow.cs | K:Esc → "Settings" (1) (MainMenuItems.cs:86-90); **mouse-only path**: toolbar System Viewer (1) → "View Options" combo (1) → "Edit..." (1) = 3, lands on Map tab (SystemViewPreferences.cs:394-397, SettingsWindow.cs:24-28) | 1 + K:Esc / 3 | (Esc) |
| SystemViewPreferences (window) | Interface/Menus/SystemViewPreferences.cs | Its own Display() just forwards to Settings > Map tab (369-375); editor lives in Settings Map tab (SettingsWindow.cs:562). View combo also in SystemWindow (SystemWindow.cs:50). | 3 | – |
| SaveGame (file dialog) | Interface/Menus/SaveGame.cs | K:Esc → "Save Game..." (1) (MainMenuItems.cs:68-84) | 1 + Esc | – |
| LoadGame (file dialog) | Interface/Menus/LoadGame.cs | K:Esc → "Load Game..." (1); "Resume Last Save" (1) loads newest directly (falls back to dialog) (MainMenuItems.cs:105-122) | 1 + Esc | – |
| NewGameMenu | Interface/Menus/NewGameMenu.cs | Main menu "New Game..." (1) (MainMenuItems.cs:49-56); ScenarioCreator "Save and play" path (ScenarioCreatorWindow.cs:1093) | 1 + Esc | – |
| ScenarioCreatorWindow | Interface/Menus/ScenarioCreatorWindow.cs | Main menu "New Game..." (1) → "Scenario creator..." (1) = 2 (NewGameMenu.cs:419-420); New Game → scenario row "Edit" (1) = 2 (NewGameMenu.cs:318-321) | 2 + Esc | – |
| FeedbackWindow | Feedback/FeedbackWindow.cs | K:F8 (PulsarMainWindow.cs:160-166; works in and out of game unless typing); main menu "Send Feedback... (F8)" (1); on quit (TryHoldQuit) | F8 | F8 |
| Quickstart | MainMenuItems.cs:57-65 | main menu (1) | 1 + Esc | – |
| GroundUnitDesignWindow, GroundKitDesignWindow (added 2026-12-27) | Interface/GroundCombat/ | Design (K:0) → tab Ground Units (parts are adjusted in its tab Inspect, since 2026-12-28) or Ground Parts; Ground Forces → "Open Ground Unit Designer" | 2 | – |
| GroundFormationBuilder (in GroundForcesWindow) | Interface/GroundCombat/ | Ground Forces (K:=) → Formations; Design (K:0) → tab Ground Groups, or All designs → Ground Groups → a tile | 2 | – |
| ComponentDesignWindow (host) | Host/Designer/ComponentDesignWindow.cs | Toolbar #1 (1); K:1; MissileDesign "Open Component Designer" (Host/Designer/MissileDesignWindow.cs:200-201) | 1 | K:1 |
| ShipDesignWindow (host) | Host/Designer/ShipDesignWindow.cs | Toolbar #2 (1); K:2 | 1 | K:2 |
| MissileDesignWindow (host) | Host/Designer/MissileDesignWindow.cs | Toolbar #3 (1) | 1 | – |
| ModFileEditor ("Editor", host) | Host/ModFileEditing/ModFileEditor.cs | K:Esc → "Editor" (1) (main menu DevTool, Host/DevToolWindows.cs:138-142) | 1 + Esc | – |
| SM Mode toggle + SMWindow (host) | Host/DevTools/SMWindow.cs | K:Esc → "SM Mode" (1) (Host/DevToolWindows.cs:150-160) – toggles game-master mode and opens SMWindow; then SM toolbar button (1) | 1 + Esc | – |
| DebugWindow (host) | Host/DevTools/DebugWindow.cs | K:F1; Esc → Settings (1) → Debug tab (1) → checkbox (1) = 3 | F1 | F1 |
| PerformanceWindow (host) | Host/DevTools/PerformanceWindow.cs | K:F2; Settings > Debug checkbox (3) | F2 | F2 |
| BlueprintsWindow (host) | Host/DevTools/BlueprintsWindow.cs | K:F4; Settings > Debug (3) | F4 | F4 |
| ComponentsWindow (host) | Host/Designer/ComponentsWindow.cs | K:F5; Settings > Debug (3) | F5 | F5 |
| DataViewerWindow, SensorDraw, ComponentShapeEditorWindow, DebugGUIWindow, CommsPreviewWindow, PortraitBuilderWindow, TechTreeVisualizerWindow (host-registered) | Host/DevTools/*.cs; Interface/Windows/PortraitBuilderWindow.cs | Esc → Settings (1) → Debug tab (1) → checkbox (1) = 3 (Host/DevToolWindows.cs:23-88) | 3 + Esc | – |
| OrbitalDebugWindow (host) | Host/DevTools/OrbitalDebugWindow.cs | same 3, checkbox only listed while LastClickedEntity has orbit/newton move (Host/DevToolWindows.cs:29-44) → click entity first (+1) = 4 | 4 + Esc | – |
| DamageReplayWindow (host) | Host/DevTools/DamageReplayWindow.cs | Settings > Debug checkbox (3 + Esc); Fleet → ship → Log tab → hit line (`ShipLogDisplay.OpenHitReplay`, Host/DevToolWindows.cs:58) = 4 | 3 + Esc / 4 | – |
| ImGui Metrics / ImgDebug / Demo / Sizes demo | SettingsWindow.cs:370-378 | Settings > Debug checkboxes (3 + Esc) | 3 + Esc | – |
| TextModal / ResultModal | Interface/Widgets/*.cs | Programmatic (e.g. new view preference name, SystemViewPreferences.cs:323) | n/a | – |

---

### 3. Context menus

#### 3a. Map context menu – EntityContextMenu (Interface/Menus/EntityContextMenu.cs:40-55)
Opened by right-click (release without drag) on an entity's label (any entity type) or on a planet/moon/asteroid/comet disc. ImGui popup "MapEntityContext##<id>" (GlobalUIState.cs:866-886). Items are SmallButtons in this order; visibility from `EntityUIWindows.CheckIfCanOpenWindow` (Interface/Windows/EntityUIWindows.cs:62-91), labels from `GlobalUIState.NamesForMenus` (GlobalUIState.cs:33-45):

| Item | Shown when | Does |
|---|---|---|
| Select as primary | always | sets PrimaryEntity (feeds active order window) |
| Zoom to this | always | MapZoomTo.ZoomAndPin, closes popup |
| Pin camera | always | Camera.PinToEntity, closes popup |
| Rename | always (any entity, incl. stars/foreign) | RenameWindow.SetTarget, closes popup |
| Cargo | entity has CargoStorageView (ships with cargo holds, colonies) | CreateTransferWindow with entity as left side |
| Go to system | GravSurveyView.JumpPointToSystemId != null (surveyed jump point) | SetActiveSystem(destination) |
| Warp to a new orbit | WarpAbilityView | toggles WarpOrderWindow; sets ActiveWindow |
| Change current orbit | ThrustView | toggles ChangeCurrentOrbitWindow; sets ActiveWindow |
| Nav Window | ThrustView | toggles NavWindow; sets ActiveWindow |
| Orders Window | OrdersView | opens a new/reused OrdersListWindow |
| Give orders | BodyType == Ship (**any** ship, own or foreign; not gated on ownership) | FleetWindow.OrderShip, closes popup |

Typical sets (views are faction-projected, so foreign entities expose fewer):
- Own ship: Select, Zoom, Pin, Rename, [Cargo], [Warp], [Change orbit], [Nav], [Orders], Give orders.
- Own colony: Select, Zoom, Pin, Rename, Cargo, [Orders].
- Planet/moon/star/asteroid/comet: Select, Zoom, Pin, Rename.
- Jump point: Select, Zoom, Pin, Rename, Go to system (if surveyed).
- Foreign ship: Select, Zoom, Pin, Rename, Give orders (opens FleetWindow.OrderShip on a non-owned id).

Only Zoom/Pin/Rename/Give orders call `CloseCurrentPopup`; Cargo/Warp/Change orbit/Nav/Orders/Go to system/Select leave the popup open until clicked away.

#### 3b. EntityUIWindowSelector ("Actions" palette) – dead code
Interface/Menus/EntityUIWindowSelector.cs. Would show for LastClickedEntity: image buttons Select ("Selects the entity"), Pin ("Focuses and Pins camera to this entity"), Rename ("Renames the entity") (lines 82-84); conditional image buttons Power ("Shows power stats" → PowerGenWindow, EnergyView), Cargo ("Shows cargo"), Fire Control ("Opens the ship's Fire Control tab", FireControlView + Ship) (86-88); small buttons Go to system, Warp to a new orbit, Change current orbit (150-152). **No code calls `EntityUIWindowSelector.GetInstance()`**, so it never appears; PowerGenWindow and the direct Fire Control shortcut are therefore unreachable.

#### 3c. Other right-click menus (inside windows)
- FleetWindow fleet row: Rename, Disband (FleetWindow.cs:4040-4052).
- FleetWindow ship row: Give orders, View Ship, Promote to Flagship, Remove from fleet, Re-assign ships ▸ <fleet> (FleetWindow.cs:4064-4135).
- FleetWindow Standing Orders row: Move Up, Move Down, Delete Order (FleetWindow.cs:4384-4404).
- Map grouped-label hover popup (hover, not right-click): "View <name>" + grouped entities (EntityLabelExtCombo.cs:84-130).

---

### 4. Keyboard shortcuts

Global map hotkeys: Input/SystemMapHotKeys.cs, dispatched from PulsarMainWindow.cs:207 via `GlobalUIState.HotKeys` stack (only one handler ever pushed, GlobalUIState.cs:251). Fire on **KeyUp**, only when `!ImGui.IsAnyItemActive()` (SystemMapHotKeys.cs:11), and only once a game is loaded (PulsarMainWindow.cs:176-187 returns before dispatch otherwise). Not suppressed while an ImGui window has focus. Number keys are the top row (Alpha1..6), not keypad.

| Key | Action | Where active | Code |
|---|---|---|---|
| Space | Play/Pause | in game | SystemMapHotKeys.cs:13-24 |
| Ctrl+Space | single step | in game | SystemMapHotKeys.cs:16-19 |
| Esc | toggle Main Menu | in game | :26-28 |
| F1 | toggle DebugWindow (dev) | in game | :30-32 |
| F2 | toggle PerformanceWindow (dev) | in game | :34-36 |
| F3 | toggle GameLogWindow | in game | :38-40 |
| F4 | toggle BlueprintsWindow (dev) | in game | :42-44 |
| F5 | toggle ComponentsWindow (dev) | in game | :46-48 |
| 1 | toggle ComponentDesignWindow | in game | :50-52 |
| 2 | toggle ShipDesignWindow | in game | :54-56 |
| 3 | toggle ColonyManagementWindow | in game | :58-60 |
| 4 | toggle ResearchWindow | in game | :62-64 |
| 5 | toggle FleetWindow | in game | :66-68 |
| 6 | toggle CommanderWindow | in game | :70-72 |
| F8 | open Feedback form | always (menus too) unless ImGui wants text input | PulsarMainWindow.cs:160-166 |

None of these hotkeys appears in any tooltip except "Send Feedback... (F8)" (MainMenuItems.cs:143).

Modifier / in-widget keys:
| Key | Effect | Where | Code |
|---|---|---|---|
| Shift+click on map entity | WarpOrderWindow: pick target without the quick auto-warp | Warp order window active | WarpOrderWindow.cs:584-603 |
| Shift+click ▲/▼ | move construction job to top/bottom | Colony > Construction | ColonyConstructionDisplay.cs:195-215 |
| Shift+click ^/v | move production job to top/bottom | Colony > Production | ColonyProductionDisplay.cs:451, 469 |
| Ctrl+click slider | type a value | any DotSlider (e.g. TimeControl) | DotSlider.cs:163 |
| Esc | cancel slider text edit | DotSlider, WarehouseRangeSlider | DotSlider.cs:258; WarehouseRangeSlider.cs:339 |
| Ctrl+click / double-click | edit warehouse range value; Alt-drag = no snap | Warehouse range slider | WarehouseRangeSlider.cs:177, 204 |
| Shift/Ctrl+click, double-click, Enter | range/toggle select, open, accept | FileDialog (load/save) | FileDialog.cs:238-267, 404 |
| Shift / Ctrl | larger step on +/- | Component & Ship designer | Host/Designer/ComponentDesignDisplay.cs:757,815,1136; ShipDesignWindow.cs:689,750 |
| Shift+▲/▼ | move component row to end | Ship designer | Host/Designer/ShipDesignWindow.cs:842,853 |
| Arrows (+Ctrl), Shift | nudge slot / free drag, no mirror | Ship layout editor | Host/Designer/ShipLayoutEditor.cs:444,579-638 |
| Alt | invert grid snap | Component shape editor (dev) | Host/DevTools/ComponentShapeEditorWindow.cs:371 |
| Enter / KeypadEnter | commit field | Mod file editor | Host/ModFileEditing/*EditWidget.cs |
| Mouse wheel | zoom (map); also captured by 3D views | map; Host/Designer/Model3DView.cs:97 | GlobalUIState.cs:352-358 |

No keyboard camera control, no keyboard selection cycling, no hotkey for Galaxy, Factions, Comms, Ruler, System Viewer, Ledger, Settings, Save/Load, Missile design.

---

### 5. Pre-game / rarely used menus

**Main menu** (MainMenuItems.cs; 400-px buttons, centred): New Game... (49) · Quickstart (57) · [in game only] Save Game... (68) · [in game] Settings (86) · [in game] host MainMenu dev tools: "Editor" (ModFileEditor), "SM Mode" (93-102) · Resume Last Save (disabled if no .sav; 105-115) · Load Game... (118) · Discord (opens browser, 125) · Send Feedback... (F8) (143) · Exit to Desktop (149). Each item = 1 click after K:Esc. Opening any item closes the menu.

**Settings** (SettingsWindow.cs:76-104) – tabs: Display & Interface (default) · Map · Game (in game only) · Audio · Debug; footer Apply / Save / Reset to Defaults. Any setting = Esc + 1 (Settings) + 0–1 (tab) + 1 (control) = 2–3 clicks. Map tab holds view-preference editor + per-body/per-trajectory orbit trees (TreeNode +1 each, 573/592) + "Save Map Changes". Debug tab = list of host dev-tool checkboxes + Show Log, ImGui Metrics, ImgDebug, Demo, Sizes demo, Show Selector.

**New Game** (NewGameMenu.cs:291-445) – single scrolling page: Select Scenario list (row 1, "Edit" 1 → ScenarioCreator) · Mods collapsing header (+1, checkboxes) · Corporation name/abbrev inputs · Game Seed + Reroll · galaxy options (Galaxy Shape combo etc.) · Cancel · "Scenario creator..." · Create. Typical start: Esc/menu → New Game (1) → scenario (1) → Create (1) = 3.

**Load / Save** – FileDialog (LoadGame.cs:95, SaveGame.cs:30); save name pre-filled "<Corp> - <date>". Save: Esc → Save Game (1) → Save/OK (1) = 2. Load: Esc → Load (1) → file (1) → Load (1) = 3, or "Resume Last Save" = 1.

**Scenario Creator** (ScenarioCreatorWindow.cs) – one window, header sections LOAD (New scenario) · SCENARIO (Base scenario combo) · RANDOMISE (New seed / Roll from seed / Randomise all) · START (system/body/colony/theme combos, Start) · RACE (name, portrait, breathes, stats, "Other faces") · CORPORATION · DESIGNS (collapsing: Component designs / Ship designs / Starting colonies and factions, each +1) · score ("Score the start") · Save / Save and play. Reached in 2 clicks from main menu (3 incl. opening it).

---

### 6. Problems for the 2-click goal

1. **Main menu, Save, Load, Settings, Quit have no mouse entry in game** – K:Esc only (SystemMapHotKeys.cs:26). No menu bar or toolbar "menu" button. The only mouse path to Settings is the obscure System Viewer → View Options combo → "Edit..." (3 clicks, Map tab only).
2. **Dead/unreachable windows**: EntityUIWindowSelector is never instantiated; consequently **PowerGenWindow is unreachable** and the one-click "Fire Control" entry is gone (Fire Control now = 3 clicks via Fleet tab). SystemViewPreferences' own window is a stub that redirects to Settings.
3. **Game log has no button** – F3, a conditional pause-reason click, or 3 clicks deep in Settings > Debug ("Show Log" checkbox, presented as a debug option).
4. **Ledger/finances only via clicking the "Funds" row in the Selector** – not discoverable (no button styling; only the hover tooltip mentions "Transaction history").
5. **Ship order windows only via map right-click on a visible label**: ChangeCurrentOrbitWindow and OrdersListWindow have no other entry; Warp/Nav have a 4–5-click alternative inside FleetWindow (Orders tab → "Actions" header → plotter). Requires the ship's label to be on screen: labels hide below zoom thresholds (GlobalUIState.cs:181-189 zoom levels) and when filtered, and stacked ships are only in a hover popup. The Selector can select a ship but offers no right-click/context menu, so it cannot reach these windows.
6. **Context menu inconsistent**: some items close the popup, others don't; "Give orders" shown for foreign ships; "Rename" shown for stars/foreign bodies; "Select as primary" is meaningful only when an order window is active.
7. **Ships and stars are clickable only by their label**, not their icon/disc (SystemMapRendering.cs:248-258); planets/moons/etc. accept both.
8. **Hidden entry points behind portraits**: HeadCardWindow opens only by clicking a seat-holder portrait (tooltip on hover). PersonAssignment choosers are behind name buttons in 3 different windows with different depths (2–3).
9. **Duplicated / ambiguous toolbar**: Commanders and Officer Comms share the same icon; designers (3) sit in the same row as management windows; toolbar has no fixed position; no labels, tooltips only.
10. **Hotkeys undocumented** in UI (except F8); several frequently used windows (Galaxy, Factions, Comms, Ruler, System Viewer, Missile design, Ledger, Settings, Save) have no hotkey; dev tools occupy F1/F2/F4/F5 in release builds. Hotkeys fire whenever no widget is active, i.e. also with a game window focused; Esc both closes ImGui popups and toggles the main menu.
11. **Colony Management picker**: owned colonies sit under per-system TreeNodes that start open (ColonyManagementWindow.cs:155-158), so a different colony = +1; foreign colonies are under faction → system nodes (+2–3). Toolbar opens on the *first* owned colony, not the selected one; Selector "Colonies" is the 1-click path to a specific colony but it is a different list (owned only, flat).
12. **Single EntityCard**: clicking any entity replaces the card; no way to compare two entities; card occupies the bottom-right and pushes the Selector height.
13. **Fleet window ship-specific tabs** (Fire Control, Power, Crew, Construction) appear only after a ship is selected and only when the ship has the view → 3 clicks min, and tab set changes between ships.
14. **SM / dev windows** reached through 3-deep Settings > Debug list after K:Esc; OrbitalDebug checkbox appears only if the last clicked entity has an orbit (invisible otherwise).
15. **Maneuver node** creation is an invisible gesture (click the orbit line of the selected ship) with no button or hint.

---

## Part 2: Inside each window


Scope: every window in `Pulsar4X.Client/Interface/Windows/`, the editor/helper UIs in `Pulsar4X.Client/Interface/*.cs`, and the player-facing designer windows in `Pulsar4X.Client.Host/Designer/` (ship, component, missile, component library). Embedded `Interface/Displays/*` and `Interface/Widgets/*` are named only, not inventoried.

Paths below are relative to `C:\Users\jbrown\code\Pulsar4x\Pulsar4X\`. `C/` = `Pulsar4X.Client/Interface/`, `W/` = `Pulsar4X.Client/Interface/Windows/`, `H/` = `Pulsar4X.Client.Host/Designer/`.

**Click counting** starts once the window is open. Each click counts as 1: a tab, a tree node or collapsing header, opening a combo (1) and picking an item (1), a list row, a popup, a button. Hover = 0 ("hover"). "type" means a text or number field. K:x means a keyboard shortcut. "DefaultOpen" headers cost 0. A header that starts closed costs 1.

---

### 1. ColonyManagementWindow: "Manage Colonies"
- File: `W/ColonyManagementWindow.cs` (996 lines). **Unique.** Default size 1200x780.
- Layout:
  - Left child "Colonies" (`:111`). It holds a "Your colonies" header (DefaultOpen) with one TreeNode per system, opened on first appearance. Under it is an "Other factions" header (DefaultOpen) with Faction, then System, then colony leaf. A single named foreign colony sits flat under that header (`:151-206`).
  - The right side has a tab bar (`:226`), shown only once a colony is selected. The window auto-selects the first owned colony (`:95-108`).
  - Inline it also draws three top-level pop-out windows: MarketAppraisalDisplay.DrawWindow, the administrator chooser (through PersonAssignmentWindow), and the Industry/Market seat choosers (`:137-141`).
- Tabs differ for owned and foreign colonies (`ForeignEntities.ColonyTabsFor`, `W/ForeignEntities.cs:189`). Owned colonies get Summary, Workforce\*, Production, Construction, Warehouse, Market, Shipping, Mining\*, Staffing, Power\*, Defences\*, Layout, Log. \* means the tab shows only when that data exists. Foreign colonies get Summary, Market and Shipping only.

#### Left list
| Item | Depth | Notes |
|---|---|---|
| Colony name and population, grouped by system / faction | 0 | Leaf rows (`:216`) |
| Select colony | 1 | Click a leaf (`:217`) |
| Collapse or expand a system or faction | 1 | Collapse only. Nodes start open. |

#### Tab: Summary (default) `:379-564`
The tab is three equal columns. Each column is a stack of collapsing headers, all DefaultOpen.

| Column / header | Information (depth 0) | Controls |
|---|---|---|
| Col 1 "Colony" | Name. Administrator portrait and name. | **Administrator button** (owned) opens the PersonAssignmentWindow chooser (1). Disabled when there is no admin post (hover tooltip). Clicking the portrait opens HeadCardWindow (1). |
| (ColonyView.Display, Displays) | Colony info block | n/a |
| "Power" (owned) | PowerRing, Available, Demand, state words, life-support line. "After grid loss" on hover. | none |
| "Infrastructure" | Provided / Used / Available capacity, efficiency % or over-capacity warning | none |
| "<Planet> Information" | Name as a SmallButton, Type, Tectonics, Gravity, Temperature, Day length, Tilt, Magnetic field, Radiation, Dust (9 rows) | **Planet name** button selects the planet on the map and opens its EntityCard (1) |
| AtmosphereView.Display or "Atmosphere: No Atmosphere" | Atmosphere composition (Displays) | n/a |
| Col 2 "Installations" | InstallationsView.Display (Displays, ComponentInstancesDBDisplay) | Owned via that display |
| Col 3 "Stockpile" | Total mass, Transfer rate, Transfer range (tooltip literally reads "This is confusing as hell :D", `:553`), then CargoStorageView.Display | **Initiate Transfer** (owned) opens CreateTransferWindow with this colony on the left (1) |

#### Other tabs (each costs 1 click; contents come from Displays unless noted)
| Tab | Embedded display | Line |
|---|---|---|
| Workforce | ColonyWorkforceDisplay | `:233` |
| Production | ColonyProductionDisplay (also feeds MarketAppraisalDisplay window and industry seat refusal) | `:240` |
| Construction | ColonyConstructionDisplay | `:247` |
| Warehouse | WarehouseTabDisplay. Scans the industry views of every known system each frame. | `:253` |
| Market | MarketSeatDisplay.DrawMarket, then PriceIntelDisplay.Draw (owned), MarketTabDisplay, and MarketBarsDisplay.DisplayBuyAndShip (foreign) | `:278` |
| Shipping | ShippingDisplay | `:307` |
| Mining | ColonyMiningView.Display (Displays: ColonyMiningDisplay) | `:317` |
| Staffing | In-window, see below. CommanderWindow's Recruit can force-select this tab. | `:327` |
| Power | ColonyPowerDisplay (W/, see §21) | `:334` |
| Defences | Note text plus ShipFireControlDisplay (same as the Fleet Fire Control tab) | `:342` |
| Layout | ColonyLayoutDisplay (3D site) | `:351` |
| Log | ShipLogDisplay (§20) | `:357` |

#### Tab: Staffing `:647-697`
Six DefaultOpen collapsing headers stacked in one scrolling child.

| Header | Information | Controls (depth from tab) |
|---|---|---|
| Industry | IndustrySeatDisplay.DrawStaffing (Displays) | n/a |
| Market | MarketSeatDisplay.DrawStaffing (Displays) | n/a |
| Crew pool | "N trained crew" (hover explains), stacked bar by species, rows | none |
| Recruitment | Per candidate: portrait, name, age, lab category, max labs, wage | **Hire as administrator** (1), **Hire as lab technician** (1) |
| Naval Academy | Colony population. Per academy: seats used / class size, months, mean cap. Running cohorts with graduation dates. "Officer training": people per recruit, people needed. List of officers eligible for a command course with their course label. "Crew training": seats row, running crew cohorts. | Per cohort **Cancel** (1). **Recruits** DotSlider (1, drag). Officer row Selectable (1, toggles). **Run class (N recruits) / Run command course** gated button (1). Crew cohort **Cancel** SmallButton (1). Trainee **InputInt** (type or ±, 1). **Train crew** (1). |
| Crew market | ColonyCrewMarketDisplay (Displays) | n/a |

Deepest Staffing path: tab (1), officer row (2), Run command course (3).

#### Administrator chooser (PersonAssignmentWindow footer) `:588-639`
Civilians list plus a footer, "Or hire a candidate:". Each candidate shows a portrait, **Hire** (1), and "name, location, wage". Path: admin button (1), row (2), Assign (3), or admin button (1), Hire (2).

#### Observations
- Summary is a dense 3-column wall of about 9 headers. The installations and stockpile lists can be very long. Planet physical data (9 rows) duplicates EntityCard, SystemWindow and the map tooltip.
- 13 tabs for an owned colony. Market tab piles 3 to 4 displays vertically. Staffing piles 6 sections.
- Hiring exists in two places with different affordances: Staffing → Recruitment (two hire buttons) and the admin chooser footer (one Hire). CommanderWindow's "Recruit" sends you here.
- Picking an administrator gives no skill data, because the chooser shows names only (see §13).
- The Defences tab reuses the ship fire-control UI. Power and Log are shared with the Fleet window, which is consistent.
- Colony selection is lost when the colony list changes; the window falls back to the first owned colony.

---

### 2. FleetWindow: "Fleets and Ships"
- File: `W/FleetWindow.cs` (**4,577 lines**, the largest window). **Unique.** Default size 1000x600.
- Three modes in one window:
  - (a) **Fleet** selected: tabs Summary / Orders / Standing Orders / Log.
  - (b) **Ship** selected ("orderShip"): tabs Summary / Orders / Construction\* / Crew\* / Power\* / Fire Control\* / Log.
  - (c) **Foreign ship inspect**: a single Summary tab.
  - Entry points are `OrderShip`, `ShowFireControl`, `InspectShip` and `InspectShip` again for owned ships (`:230-268`). The first fleet is auto-selected when nothing else is (`:367`).
- Layout: left child "FleetListSelection" (fleet tree) plus a "Create New Fleet" button beneath it (`:3839-3883`). Right: tab bar (`:401-545`). The captain chooser opens as PersonAssignmentWindow (`:1419`).

#### Left: fleet tree `:3839-4160`
| Item / control | Depth | Notes |
|---|---|---|
| Fleets (nested sub-fleets), ships, "(F)" flagship prefix, "Unassigned" branch | 0 | DefaultOpen. A fleet opens with its arrow or a double-click. |
| Hover a fleet: its order names | hover | `:3917` |
| Hover a ship: design, crew line, officers, "No captain" | hover | DisplayHelpers.ShipTooltip |
| "crew" / "captain" warning badges on ship rows (hover for numbers) | 0 / hover | `:3971-3983` |
| Select fleet | 1 | `:3919` |
| Select ship (also toggles its multi-select tick for drag) | 1 | `:3951`. The pane follows the ship. |
| **Right-click fleet** menu: Rename (opens RenameWindow modal), Disband (red) | 2 | `:4038`. Rename: 2 + type + Save = 4. |
| **Right-click ship** menu: Give orders, View Ship (EntityCard), Promote to Flagship (gated with a tooltip), Remove from fleet, **Re-assign ships ▸** submenu listing every fleet | 2 (3 for re-assign) | `:4059-4114`. Re-assigns all ticked ships. |
| Drag and drop: fleet onto fleet (nest), ship onto fleet or ship row, onto Unassigned, onto empty area (un-nest) | drag | `:4160-4300` |
| **Create New Fleet** | 1 | Created in the currently *viewed* system (`:3877`), not the selection's system |

#### Tab: Summary
**Fleet** (`:415-461`), header "Fleet Information": Name, Flagship, Fleet commander (portrait plus a captain button that opens the chooser, 1), Command span (hover), Current System (button switches the map system, 1), Orbiting (button selects that body, 1), Ships count.

**Ship** (`:670-799`), three columns:
| Column | Information | Controls |
|---|---|---|
| 1 "Ship" header | Name, Design, Captain (portrait and button), Current System (button), crew indicator "Crew x/y aboard" with Under-crewed / No captain badges (hover sends you to the Crew tab) | **Captain** button opens the chooser (1). System button (1). |
| 1 "Power" header | ΔV ring, Power ring, short state (long form on hover), Available x / y | none |
| 2 "Components" | InstallationsView.Display (Displays) | via the display |
| 3 (no header) | CargoStorageView.Display (Displays) | **Initiate Transfer** opens CreateTransferWindow (1) |

**Foreign inspect** (`:3757-3837`): "Not your ship. View only." Name, Owner, Design, Captain, Status x/y components, Current System (button), Orbiting (button), Activity. A "Cargo" header with read-only cargo.

#### Tab: Orders (1 click) `:465-482`. Three columns: queue | order menu | order form
**Column 1, queue** (`DisplayOrders`, `:3656-3755`):
| Item | Depth (from tab) |
|---|---|
| Header = ship name or "Fleet orders". Goal table: Goal, Status (hover shows the message) | 0 |
| **Cancel now** / **Cancel when convenient** (only when the goal can be cancelled) | 1 |
| Orders table **columns: # · Order (progress bar behind the label) · Pause · Cancel** | 0 |
| Hover an order: status, Running, Finished, or details | hover |
| Editable-maneuver order: click the row to open ManeuverNodePanel (§23) | 1 |
| Pause checkbox / Cancel SmallButton per row | 1 |

**Column 2, order menu** (`DisplayOrderChoices`, `:801-886`). Three collapsing "bands", opened once; each is disabled with a tooltip when the command span doesn't reach it:
- **This ship**: Move to …, Wait…, Refuel at …, Jump… (gated with tooltips), Trade …, Haul …, Move goods …, Bootstrap colony … (ship) or Bootstrap … (fleet), Mine asteroids\*, Geo Survey …\*, Grav Survey …\*. Below them, for a ship, sits a closed **"Actions"** collapsing header (`:850`) holding the manual plot list.
- **This well**: Geo\*, Grav\*, Trade, Haul, Move goods, Bootstrap.
- **This system**: the same list as This well.
- With no captain, column 2 shows **only** the manual "Actions" list (`:808-814`). An automated ship shows a "no orders" text.
- Manual "Actions" list (`:971-1024`): Go to …, Warp to …, Circularise, Change altitude …, Match orbit …, Geo survey <site>, Grav survey <site>, Jump… (uncaptained), Move goods (plot) …, Load at colony in range, Unload at colony in range, Refuel, Wait…, **Warp plotter...** (opens WarpOrderWindow), **Nav plotter...** (opens NavWindow).
- Each item is a GatedSelectable: 1 click. Inside "Actions" an item costs 2 (header, then item).

**Column 3, order form** (`IssueOrdersDisplay`, `:1140-1371`). It always starts with Captain / Fleet commander and its chooser button, plus the span line. Then it shows the form for the chosen order:
| Order | Form contents | Clicks to send (from tab, after choosing the menu item) |
|---|---|---|
| Move to (default) | Target tree (star, then bodies nested by orbit; planets closed, so moons and asteroid bands need expanding) with hints. Then the **Trip** panel: Mode radios Auto/Warp/Newtonian. Timing radios Best window/Depart now/Pick. Porkchop (when Pick) with click-to-pick. Δv have/need, Departure, Arrival, other-mode line. Timing table **cols: Timing · Wait · Depart · Arrive · Δv · Fuel**. Best-window saving line, legs, notes. Refusal plus alternative-orbit buttons. Arrival radios Orbit / Flyby (disabled, "not built") / Stop (disabled). Periapsis (km) input, Eccentricity slider, Apoapsis readout, "Low circular". **Execute**. (`:3210-3425`) | Target (1, +1 per tree level), then Execute (1). Default options: 2 to 3. With options: 5 to 8. |
| Warp to (plot) | Target tree; clicking a target submits | 1 to 2 |
| Circularise (plot) | **Queue circularise** | 1 |
| Change altitude (plot) | Orbit radius (km) input, **Low orbit**, **Queue change altitude** | 1 to 2 + type |
| Match orbit (plot) | Target tree; click submits | 1 to 2 |
| Geo / Grav survey | Tier note, target tree with "surveyed" marks; click submits. Plot mode: **Queue geo/grav survey** | 1 to 2 |
| Mine asteroids | Text, then **Mine asteroids** | 1 |
| Jump | Jump drive stat rows (hover each), charging note, jump-point tree | 1 to 2 |
| Refuel at | Colony tree (click submits). Plot: source pile, **Refuel** | 1 to 2 |
| Trade (ship) / Haul | One button per (source → dest: good (units)) pair | 1 |
| Trade (fleet) | Body tree | 1 to 2 |
| Move goods | **From** tree, **To** tree, Cargo amounts (All / None, per-item InputInt and All), **Move goods** | 4 to 6 + type |
| Load / Unload (plot) | From or To colony, cargo amounts, **Load** / **Unload** | 3 to 4 + type |
| Bootstrap colony (ship) | From tree, To tree, crates with InputInt and All per crate, problem text, **Bootstrap colony** | 4 to 6 |
| Bootstrap (fleet) | From, To. "Infrastructure design" combo plus **Best fit**. "Crates, in priority order": per row InputInt, **Up**, **Down**, **Remove**. Add-crate combo plus **Add crate**. **Reset to default list**. "Built on site": per row InputInt and **Remove**, facility combo plus **Add facility**. Hide-obsolete checkbox. Resources-to-haul bullets. **Bootstrap**. (`:2272-2545`) | 4 at minimum; **8 to 12** typical when editing the list |
| Wait | Three sub-forms. **Wait until**: date and Year/Month/Day/Hour inputs, then button. **Duration**: amount, unit combo, then **Wait**. **Wait for stock**: colony tree, Item combo, Units, then **Wait for stock**. (`:2627-2800`) | 2 to 5 + type |

#### Ship-only tabs
| Tab | Contents | Line |
|---|---|---|
| Construction\* | ColonyConstructionDisplay for a ship with a construction bay | `:484` |
| Crew\* | Left: crew line, officers line, people aboard, badges, compact rows (Needed/Berths/Aboard/Drives), warning, **Top up** and **To pool** (gated, hover tooltips). Right: "Crew by part", "Bunks by part", "Officer slots by part" bar rows. | `:598-668` |
| Power\* | ShipPowerDisplay (§21) | `:504` |
| Fire Control\* | ShipFireControlDisplay (§22). Can be forced selected. | `:515` |
| Log | ShipLogDisplay (§20). Fleets and ships both have it. | `:532` |

#### Fleet-only tab: Standing Orders `:4356-4573`
- Left list: "1. name" Selectable (1). Right-click menu: Move Up / Move Down / Delete Order (2). **Create New Order** (1).
- Right editor (after selecting): name InputText (type). Conditions: each row has a condition label (a dead Button), a comparison Combo (2), a value InputInt, an **AND/OR** toggle (1) and **x** (1). **Add Condition** (1) plus a type Combo (2). Actions: each row has a label and **x**; **Add Action** (1) plus a combo (2). **Save / Save\*** (1).
- Path to add one rule: tab (1), Create (2), select (3), condition combo (5), Add Condition (6), action combo (8), Add Action (9), Save (10).

#### Observations
- **Worst density in the client.** The Orders tab has three side-by-side columns, nested collapsing bands, a hidden "Actions" header, and a third column whose form varies across about 18 order types. Fleet Bootstrap alone has about 15 controls.
- Choosing a body inside a planet's well needs tree expansion. Planets start closed, so a moon costs +1 click. Full "move ship to a moon" from window open: select ship (1), Orders tab (2), expand planet (3), click moon (4), Execute (5).
- Order menu entries appear 2 to 3 times (in all three bands). Manual "Actions" duplicates captain goals (Move/Go to, Jump, Move goods, Refuel, Wait) with slightly different labels ("Move to …" vs "Go to …", "Move goods …" vs "Move goods (plot) …").
- Order queues appear in three places with different columns: this tab (#/Order/Pause/Cancel), OrdersListWindow (Name/Details/Mov/IE/IS/Pause/Cancel) and the EntityCard "Actions" table (#/Order/Details). Goal-cancel buttons are duplicated in this tab and OrdersListWindow.
- The Standing Orders condition label is a Button that does nothing (`:4449`). The editor uses manual SetCursorPos and is fragile.
- "Create New Fleet" uses the viewed system, not the selected fleet's.
- Mode (b) shows no fleet tabs, and mode (a) has no Crew/Power/Fire tabs. The tab set changes under the player when a ship row is clicked.

---

### 3. EntityCard: bottom-right summary card
- File: `W/EntityCard.cs` (1,200 lines). **Named, multi-instance**, but only one is shown at a time; opening one hides the others (`:24-62`). No title bar, auto-height, slides in from the right edge (`:221-312`).
- Header row (`:346-479`): title in upper case, subtitle (rank / design / spectral class / "Orbiting: X" / body type), **Zoom-to** image button (1), **Pin camera** image button (1), **X** close (1). Hover gives labels.
- Content depends on the entity type (`:546-580`):
| Entity type | Information (depth 0 unless noted) | Controls |
|---|---|---|
| Commander (person) | DisplayHelpers.PersonCard: portrait, Type, Rank, Commissioned/Promoted (hover shows years), Experience x/cap, Status, Assignment, Skills (domains, with quality on hover), Bonuses. "Actions" table (#, Order, Details; hover shows IsRunning/IsFinished). | none |
| Ship | Status ring row: ΔV, HTK, COMP, ARMOR, SHIELD (always "N/A"), Power (owned). Captain or Crew. Owner (foreign). "Now" goal/order line with "+N" (hover shows message). Warping speed or Orbiting (button). Refit progress (hover lists parts) or Recycling (hover). | **Orbiting <parent>** button selects the parent (1). **Fleet & Ship Management**: FleetWindow.OrderShip (owned) or InspectShip (foreign) (1). |
| Star | 2-column rows: Spectral type, Class, Temperature, Ideal solar wavelength (hover), Luminosity, Age, Mass, Radius, Density, Habitable zone. Orbit info. Survey progress. | parent button (1) |
| Planet / moon / dwarf | Progress indicator, layered survey tree (SurveyProgressTree), crust note, geo-chart intel offer line, gravity · temperature, mass · radius, atmosphere (if surveyed and not an owned colony). Colony links. **"Minerals"** collapsing header, closed (1). | **Colony Management** (owned, 1). Per-colony buttons under "Your colonies" / "Other factions" (1). Intel offer (IntelDisplay). |
| Asteroid / comet | Same as a planet minus the atmosphere, plus body type | same |
| Colony | Population, Owner, infrastructure "used/provided · % output", power ring, orbit info, colony links | Colony Management (1) |
| Generic | mass · radius, orbit, Actions table, colony links, Minerals (1) | n/a |
- Observations: a compact card and generally good. SHIELD is a permanent N/A placeholder. Minerals sit behind a closed header (1). A card cannot open OrdersListWindow or the EntityUIWindows actions. There is no "Give orders" shortcut except through "Fleet & Ship Management".

---

### 4. EntityUIWindows (not a window): action registry
- File: `W/EntityUIWindows.cs` (225 lines). Do-nothing marker windows: PinCamera, ZoomToThis, GotoSystem, SelectPrimary, FireControl (`:8-48`).
- `CheckIfCanOpenWindow` gates per entity (`:62-91`):
  - Pin, Zoom, SelectPrimary and Rename are always offered.
  - PowerGen needs EnergyView.
  - GotoSystem needs a jump point to a known system.
  - Warp needs WarpAbility.
  - ChangeOrbit and Nav need Thrust.
  - FireControl needs a ship with a FireControlView.
  - CreateTransfer needs CargoStorage.
  - OrdersList needs OrdersView.
- `OpenUIWindow` (`:96-191`) maps each of these to an action. Used by EntityContextMenu and EntityUIWindowSelector, which the other agents cover.
- Observation: PowerGenWindow picks its entity from `LastClickedEntity`, not from the passed entity (`W/PowerGenWindow.cs:21`).

---

### 5. CommanderWindow: "Commanders"
- `W/CommanderWindow.cs` (232 lines). **Unique.** 960x500.
- Top: **Recruit** button (`:116`). It is disabled when no owned colony offers recruitment and has a hover reason. It opens ColonyManagement → Staffing for the best colony (1).
- Left "Personnel" table (`:135`), **columns: Name (portrait+name) · Type · Rank · Assignment · Yrs of Service · Yrs in Rank**. Hover over the name shows rank and assignment; hover over the years columns shows the date. Click a row to select (1). The first row is auto-selected.
- Right: PersonCard (large portrait), same content as the EntityCard commander view (depth 0 for the selected person, 1 for any other).
- Observations: **read-only roster**. You cannot assign, unassign, or jump to the person's post or ship from here. No sorting or filtering of the table. Hiring lives in ColonyManagement.

---

### 6. CreateTransferWindow: "Create Transfer Order"
- `W/CreateTransferWindow.cs` (263 lines). **Unique.** Opened from ColonyManagement or Fleet "Initiate Transfer" and from the entity menu.
- Layout: three children. Left target | centre "Transfer Details" | right target (`:59-106`).
| Region | Information | Controls |
|---|---|---|
| Left / right child | Partner combo ("Select transfer partner") listing every entity in the system with cargo storage, with no range filter (TODO `:144`). Per-store DefaultOpen header listing items with units (hover for description). | Combo (2). **+** per item adds it to the transfer (1). The right combo is disabled until the left is set. |
| Centre | Two columns, both titled "Items to Transfer" (duplicate header, `:71-73`). Per selected item: **-** remove, name, InputInt amount (type), hover description. | **Create** (shown when anything is selected) sends both directions (1) |
- Minimum path: right combo (2), + item (3), type amount, Create (4).
- Observations: no range or validity feedback, unlabelled direction, duplicated header. This overlaps the Fleet "Move goods", "Load" and "Unload" forms.

---

### 7. DistanceRuler: "Map Scale"
- `W/DistanceRuler.cs` (143 lines). **Unique.**
- Information: screen width and height in distance units (0).
- **Measure** (1), then click on the map and move the mouse. The distance shows as a tooltip next to the cursor with a line drawn. No reset or cancel control; there are commented-out lines.

---

### 8. FactionStanceWindow: "Factions"
- `W/FactionStanceWindow.cs` (135 lines). **Unique**, auto-resizing.
- Table (`:52-107`), **columns: Faction · Status (Combo) · Grants (5 checkboxes: Trade, Ships, Geo, Grav, Research) · Their status · Their grants (disabled checkboxes)**.
- Actions: Status combo (2), grant checkbox (1). Every edit submits immediately with no confirm.
- Observation: compact and fine. Grant labels sit in one long row per faction.

---

### 9. GalaxyWindow: "Galaxy Browser"
- `W/GalaxyWindow.cs` (362 lines). **Unique.** 900x600.
- **Normal mode** (`:61-73`): a flat list of SmallButtons, one per known system. Clicking one switches the viewed system (1). No other information is shown: no star type, colonies or distance.
- **SM mode** (`:81-326`):
  - Summary, seed and notes text.
  - Filter combo (2) and search box (type), "Jumps from: X", **From Sol** (1).
  - Left star table, **cols: Id · Name · State · Jumps · Links**. Select a row (1).
  - Right detail: facts line, target/actual links, **Count jumps from here** (2), **Open system** (2).
  - Links table, **cols: To · Jump point · Jumps · (dead end)**. Click "To" to select that star (2).
  - **Preview (detached)** (2), then **Open map** (3, opens §25) and **Close preview**.
  - Preview bodies table, **cols: Body · Kind · Orbits · a (AU) · Radius (km)**, plus a jump-point list.
- Observation: normal mode is nearly empty; SM mode is rich. The normal player gets no galaxy overview beyond names.

---

### 10. GameLogWindow: "GameLog"
- `W/GameLogWindow.cs` (338 lines) plus `LogFilter.cs` (148), `LogFilterBar.cs` (62), `LogRuns.cs` (39). **Unique.** 800x600 at (0,0).
- Top: **"Pause on"** collapsing header, closed (`:317`). Inside it are about 20 checkboxes in 5 groups: Research, Surveys and exploration, Orders and movement, Economy, Combat (`:23-60`). Toggling one costs 2 (header, then checkbox).
- **Hit replays...** SmallButton (when the host registers it) opens the Hit Replay Viewer (1).
- LogFilterBar (`LogFilterBar.cs:13-60`):
  - Search box (type).
  - Entity combo (2).
  - **Clear filters** (1) and "Showing x of y", only while a filter is on.
  - Six category checkboxes (1 each): Detections, Point defence, Weapons fire, Incoming, Outgoing, Other. Hover for descriptions.
- Pause-reason note plus **Dismiss** (1) (`:250-268`).
- "Number of events: N". This counts all events, not the shown ones (`:176`).
- Legacy `ImGui.Columns` table, **cols: DateTime · Type · Faction · Entity · Event Message**. Runs of shoot-downs and contacts fold into a TreeNode (1 to expand). Highlighted (pause-reason) rows are yellow with a "[pause]" tag (hover).
- Observations: the Type column shows the raw event type id, while the pause labels are friendly names. Rows have no click-through to the entity. The pause settings are buried in a closed header (2 clicks) and are the only place to set auto-pause.

---

### 11. HeadCardWindow (+ HeadCardUi)
- `W/HeadCardWindow.cs` (96 lines), logic in `C/HeadCardUi.cs` (170 lines, no ImGui). **Unique**; a second portrait click retargets it.
- Opened by clicking the portrait of a colony administrator, industry head or market head (`:32-44`). Hover tooltip: "Click for this head's card."
- Content: title "<Seat>: <Name>". PersonCard (large), or "Nobody holds this seat." / "not in roster". A **Chatter** section: market head price-intel lines (best bid/ask per good) and the last 5 relevant log entries.
- No controls. Observation: you cannot reseat from the card; reseating goes back through the colony window.

---

### 12. LedgerWindow: "Transactions" (+ LedgerTree, LedgerSankeyLayout, AssetsValuationLines)
- `W/LedgerWindow.cs` (375), `LedgerTree.cs` (159), `LedgerSankeyLayout.cs` (749, layout maths), `AssetsValuationLines.cs` (46). **Unique.** 820x520.
- Top (depth 0): corporation name, Balance (red if negative, exact amount on hover), then `Finances.Draw(faction)` (Widgets).
- **"Assets valuation"** collapsing header, closed (1). It holds a value note, a 2-column table of category rows (detail rows indented and greyed), and a population line.
- Tabs (`:69-82`):
  - **Statement** (default). Tree: Year "label income/expense" (1), then year-level Income/Expense category nodes (2) **or** Month nodes (2), then month category nodes (3). Each category opens an entries table, **cols: Date · Description (hover full) · Amount (hover exact)**.
  - **Flow** (1). Period combo (2 to change) and a Sankey diagram of income → expense / net saved / shortfall. Hover shows exact amounts.
- Deepest: Statement → year → month → category = **3 clicks** to see a single transaction. There is no search, filter or "last 30 days" shortcut.
- Observation: the year node mixes year totals with month children at the same level as the categories, which is hard to scan.

---

### 13. PersonAssignmentWindow: shared person chooser (+ PersonAssignmentUi)
- `W/PersonAssignmentWindow.cs` (221 lines). Logic in `C/PersonAssignmentUi.cs` (73 lines: size clamp, name filter, exclude current). **Unique.** Resizable, 70% height cap.
- Used for: Assign Captain (Fleet), Assign Administrator (Colony, with a hire footer), Assign Scientist (Research), and the Industry and Market seats (Displays).
- Content: "Post <x>", a Filter text box (type), and a list of portrait plus row label ("Rank Name, Assignment"). Hover on an assigned person: "Currently X. Choosing them moves them."
- Actions:
  - Select a row (1), then **Assign** (2).
  - **Double-click** a row or portrait assigns at once (1, two quick clicks).
  - **Unseat** (1).
  - Optional footer child (hire).
- Observations: **no person details** (skills, experience, bonuses) in the chooser, so choosing by merit means opening CommanderWindow separately. `DisplayHelpers.PeopleChooser` (`C/DisplayHelpers.cs:298-430`) already has a list-plus-detail-pane chooser with Assign/Cancel but is **unused** (dead code).

---

### 14. NavWindow: "Nav Control: <ship>"
- `W/NavWindow.cs` (939 lines). **Unique** (retargets). 860x560. Opened from the entity menu or Fleet "Nav plotter...".
- Two legacy columns. Left: maneuver sequence tree (Selectables; clicking the root sequence returns to the mode list; clicking a node enters Edit mode). Right: a mode panel.
- Footer (always visible): Available Δv (label typo "Availible", `:317`), Dry mass, Total mass, Non-fuel cargo, fuel, total thrust.
- Mode buttons (only in None mode, 1 each): **Manual Thrust**, **Hohmann Transfer**, **Transfer Windows**, **Interplanetary Transfer**, **Phase Change**, **Escape SOI**.
| Mode | Controls (depth from mode) | Info |
|---|---|---|
| Edit / Thrust | -1/+1 and Prograde Δv DotSlider. -1/+1 and Radial Δv slider. Time with -1/+1/-Apsis/+Apsis. **Make it so** (Thrust only). | Thrust mode prints 7 unlabelled raw numbers (`:505-511`), "node in:". Bug: **+Apsis subtracts** time (`:412`, `:494`). |
| Hohmann | Target Object combo (2), Target SMA slider, **Make it so** | Δv / fuel / burn seconds per burn, total Δv (red if over budget) |
| Phase Change | PhaseAngle SliderAngle, **Make it so** | Δv and seconds per manoeuvre, total |
| Transfer Windows (porkchop) / Interplanetary | Target combo (2). Departure span, TOF min/max, Grid size and Δv ceiling sliders. Prograde checkbox. **Compute** (1). Click a porkchop cell (1). **Make it so** (1). | Porkchop (§24), Depart/Arrive/Δv or Escape/Correction/Capture |
| Escape SOI | **Make it so** | Δv totals |
- There is no explicit Back/Cancel button: you return by clicking the sequence-tree root. Deepest: Transfer Windows (1), target combo (3), Compute (4), cell (5), Make it so (6).
- Observation: this overlaps heavily with Fleet → Move to → Trip (which has its own porkchop), ChangeCurrentOrbitWindow and ManeuverNodePanel. It is developer-flavoured (raw numbers, typos).

---

### 15. ChangeCurrentOrbitWindow: "Change Orbit: <ship>" (file NewtonOrderWindow.cs)
- `W/NewtonOrderWindow.cs` (279 lines; also defines `NewtonionOrderUI` and an unused `NewtonionRadialOrderUI`). **Unique.** Auto-resizing.
- Prograde DV and Radial DV DotSliders (drag). Info: Fuel to burn, Burn time, DeltaV x of max, Eccentricity. Draws an orbit widget on the map. **Action Command** (1) submits a NewtonThrustCommand and closes.
- Observation: a third prograde/radial editor (NavWindow, ManeuverNodePanel, here), each with different labels ("Prograde DV" / "Prograde Δv" / "Prograde").

---

### 16. WarpOrderWindow: "Warp Order: <ship>"
- `W/WarpOrderWindow.cs` (685 lines). **Unique.** Small (200x100) and centred.
- A state machine driven by **map clicks** (`:578-660`). Click a body to target it. **Quick path**: one click submits a WarpMoveCommand when the estimate fits. **Shift+click** gives the full flow. Then click the insertion point, then **Action Order**. **Right-click** steps back a state (`:90-93`). The window tooltip shows the current step ("Select target to orbit" / "Select Insertion Point" / "Action to give order").
- Info: "Target: name". **"Orbit Data"** header, closed (1), with about 15 raw debug values: insertion speeds, eccentricity, Ap/Pe, departure vector and angle (radians and degrees), insertion vector and position XYZ, LoAN, AoP, LoP, retrograde flag.
- Observation: the map-click interaction is invisible until you hover the window. The debug-grade data duplicates the Fleet Warp-to plot.

---

### 17. OfficerCommsWindow: "Officer Comms"
- `W/OfficerCommsWindow.cs` (322 lines). **Unique.** NoFocusOnAppearing. Auto-opens on new Tutorial or Alert messages.
- Message view, 2-column table: large portrait | speaker name, title, [Category] coloured, date, "Step n of m", title, body, "> action hint" (`:191-225`). Reading a message marks it read.
- Actions (1 each):
  - **Next/Finish** and **Skip Tutorial** for the current tutorial step.
  - **Acknowledge** for undismissed messages.
  - **Focus: <target>** (non-tutorial messages): switches system, selects and pins the camera.
- **Inbox (N unread)** toggle (1) shows a 180 px child listing "* date speaker: title". Click a row to show that message (2).
- Observation: the inbox is hidden by default. There is no category filter and no "acknowledge all".

---

### 18. OrdersListWindow: "Orders: <entity>"
- `W/OrdersListWindow.cs` (225 lines). **Named, per entity; several can be open.** 550x325.
- **Cancel now** / **Cancel when convenient** for a cancellable goal (1).
- Table, **cols: Name (progress behind it) · Details/status · Mov · IE · IS (lane markers "|" / "--" in red) · Pause (checkbox) · Cancel**. The name Selectable does nothing (`:151-153`). Colonies get no Cancel.
- Empty table: a "Give orders" Selectable opens FleetWindow.OrderShip (1).
- Observations: the cryptic Mov/IE/IS columns have no header tooltips. No goal row is shown (only the cancel buttons). It duplicates the FleetWindow queue with different columns.

---

### 19. ResearchWindow: "Research and Development"
- `W/ResearchWindow.cs` (518 lines). **Unique.** 1050x675.
- Left "Research Labs": per lab, the design name (hover shows template and description), location, a current-tech progress bar (hover shows tech) or "Idle". Select (1). The first lab is auto-selected.
- **Only labs in the currently viewed star system** are listed (`:97-100`). Labs elsewhere need a system switch outside the window.
- Right detail:
  - 4-column grid: Location, **Scientist** (portrait plus button that opens the chooser, 1), Cost per month (hover shows breakdown and modifiers), Progress per day (hover shows modifiers), **Funding** DotSlider 0 to 5 (No Funding … Spared No Expense) (1, drag).
  - Current research bar, or "Idle — double click a tech to begin research".
  - "Tech Queue" table, **cols: # · Name (hover tech) · Options (^ v x)** (1 each).
  - "Available Techs": category Combo (2) and a list of progress-bar rows. Hover shows category, description, unlocks and max level. **Double-click adds the tech to the queue** (1 double-click). There is no button alternative.
- Observations: double-click is the only way to queue a tech, and it is discoverable only from the header tooltip and the idle text. No tech tree link (the Tech Tree visualiser is a dev tool). No search box.

---

### 20. ShipLogDisplay (embedded Log tab)
- `W/ShipLogDisplay.cs` (100 lines). Used by the Fleet (ship and fleet) Log tab and the Colony Log tab.
- LogFilterBar without the entity combo (search plus 6 categories, shared filter state across all ship logs).
- Lines are "date text", with foreign lines indented. Runs fold into a TreeNode (1). **Replay** SmallButton on hit lines (opens the Hit Replay Viewer, 1). The view auto-scrolls to the bottom.

---

### 21. Power: ColonyPowerDisplay, ShipPowerDisplay, PowerGenWindow
- **ColonyPowerDisplay** (`W/ColonyPowerDisplay.cs`, 421 lines; Colony Power tab):
  - Top table: summary and history.
  - Summary: state words with a "[?]" (hover), Demand, Generation, Potential, Running at, Available, Balance, Grid storage (each with hover), life-support line, shortfall warning.
  - History chart (hover).
  - "Priority order (served top first)": demand stacked bar plus PowerBars rows. **Drag a row onto another to reorder** (drag), **Reset order** (1).
  - "Generation": stacked bar plus plant rows.
  - Storage block (Widgets: PowerBars).
- **ShipPowerDisplay** (`W/ShipPowerDisplay.cs`, 462 lines; Fleet Power tab): summary and history, "Sources" bar and rows, storage, "Priority order" drag rows plus **Reset order**, "Loads" bar and rows. The short-state helper is reused in the Fleet Summary.
- **PowerGenWindow** "Power Display <name>" (`W/PowerGenWindow.cs`, 115 lines, **unique**): legacy raw numbers for Load, Output/Max, Demand and Stored/Max, plus an unlabelled 3-line plot. No legend, no controls. **Redundant** with the Power tabs, and it takes its entity from the last clicked entity.

---

### 22. ShipFireControlDisplay (Fleet "Fire Control" tab and Colony "Defences" tab)
- `W/ShipFireControlDisplay.cs` (400 lines). Two-column table (`:40`).
- **Left, fire controls**:
  - "List own and friendly ships as targets" checkbox (1).
  - Per fire control: a SeparatorText name.
  - Target combo (2): hostiles first, then a "Colonies below" section with horizon and range notes.
  - **Open Fire / Cease Fire** (1), or a red "No target".
  - Lock line (hover for a long explanation) and torch state (hover).
  - Ground target only: **Aim at** combo (Whole colony or installation with health %) (2) and **Missiles strike** combo (Earliest, In 15/30/60/90/120/240 min) (2), each with long hover text. Horizon and range warnings.
  - Weapons table, **cols: Weapon ([PD] tag, hover) · Magazine (bar) · Fire control (combo, 2) · Ordnance (combo, 2)**.
  - "Unassigned weapons" table (same columns), then "Ordnance in the hold" list.
- **Right, "Point Defence / Anti-Missile"** ([?] hover):
  - Counts: working PD mounts, interceptor launchers, in flight.
  - Targeting priority combo (2), PD Mode combo (2) with help text.
  - Interceptor doctrine radios Hold/Tight/Free (1).
  - Shots per incoming InputInt (1 per step).
- Engage path: target combo (2), then Open Fire (3), plus the tab click (+1) and ship selection (+1) = 5 from window open.
- Observation: dense but well grouped. Weapon-to-FC assignment through a per-row combo means N weapons cost 2N clicks; there is no multi-select or "assign all".

---

### 23. ManeuverNodePanel: floating "##ManeuverNode" panel
- `W/ManeuverNodePanel.cs` (386 lines). Not a PulsarGuiWindow. It is a raw `ImGui.Begin` positioned next to the node on the map, 280 px wide (`:59-90`). One per edited node.
- Contents:
  - **X** close (1).
  - Prograde -1/+1 and DragFloat (Ctrl+click to type).
  - Radial -1/+1 and DragFloat.
  - Dv cost, Burn seconds, Time (all with hover help; time changes by dragging the node marker on the map).
  - "Encounters:" list (hover shows closest approach). "Trajectory:" segment list.
- Buttons: editing an existing order shows **Update** / **Delete Order**; a new node shows **Commit** / **Delete** (1 each).
- Opened from the map or by clicking an editable maneuver row in the Fleet Orders queue.

---

### 24. PorkchopPanel (embedded)
- `W/PorkchopPanel.cs` (331 lines). Used by NavWindow (Transfer Windows, Interplanetary) and the FleetWindow Trip "Pick" timing.
- Draws a departure × time-of-flight Δv heatmap with axis dates. Hover shows a tooltip: Depart, Arrive, Δv or Trip, depart Δv, vInf. Left-click selects a cell (`:214`). The best window is auto-selected (`SelectBestWhenReady`).

---

### 25. SmSystemPreviewMapWindow (SM only)
- `W/SmSystemPreviewMapWindow.cs` (175 lines). **Unique.** It shows a GalaxyWindow preview as a map.
- Info line. **Fit** (1), **Labels** checkbox (1), zoom readout, "(drag to pan, wheel to zoom)". Canvas: drag to pan, wheel to zoom, hover a body for its description.

---

### 26. SystemWindow: "System Viewer"
- `W/SystemWindow.cs` (321 lines). **Unique.** 1350x750.
- Top bar:
  - "View Options:" SystemViewPreferences combo (Menus) (2).
  - "Origin:" combo (Default, or a body; unsurveyed bodies disabled) (2).
  - "Using: X" (hover gives the reason).
  - **Refresh** (1).
- Table (`:102`), **cols: Name (indented by orbit depth; unsurveyed greyed) · Type · Colony · GeoSurvey (badge, hover detail) · Window (transfer-window estimate, hover) · Gravity · Temperature · Atm Pressure · Oxygen · Minerals ("Yes")**.
- Colony column: a colony-name SmallButton (owned opens ColonyManagement; foreign opens an EntityCard) (1), or **Colonize** (1, submits CreateColony with **no confirmation**).
- Observations: **body names are not clickable** (no select, zoom or card), although this is the natural system index. Minerals is just "Yes" with no detail. The colonize button sits mixed in with the data. The table only covers the viewed system; there is no system picker.

---

### 27. RenameWindow: "Rename" modal
- `W/RenameWindow.cs` (87 lines). **Unique** popup modal.
- InputText with auto-select and auto-focus (type). **Save** (1, ignores an empty name), **Cancel** (1). There is no K:Enter handling; Enter does not submit.

---

### 28. PortraitBuilderWindow: "Portrait Builder" (dev tool)
- `W/PortraitBuilderWindow.cs` (250 lines). **Unique.** Opened from DevToolWindows.
- Species combo (2), Role combo (2), Seed InputInt, **Random** (1), **Reload packs** (1).
- Per layer: < > stepper and a "None" checkbox. Per palette: < swatch >.
- Preview at 256/128/48 px. "Picked files" list. Not player-facing.

---

### 29. Interface/*.cs helpers (named for completeness)
| File | Lines | Role | Draws UI? |
|---|---|---|---|
| `C/Displays.cs` | 221 | **Map hover tooltips**: gravitational anomaly (survey state plus intel offer), ship (Δv bar), system body (Colony, Geo Survey, Gravity, Temperature, Atmosphere, Oxygen, Hydrosphere, Minerals, Colonizable, plus intel offer), star (Spectral, Class, Temperature, Luminosity, Habitable Zone) | yes, hover only |
| `C/DisplayHelpers.cs` | 431 | Header with "[?]" hover, PrintRow, ShipTooltip, DescriptiveTooltip, TechTooltip, **PersonCard** (shared by EntityCard, CommanderWindow and HeadCard), **PeopleChooser** (unused) | yes |
| `C/ShipDesignUi.cs` | 277 | Ship designer pure helpers (add row, search, cargo grouping, reorder, stat sections) | no |
| `C/PrototypeDesignUi.cs` | 46 | Prototype label, colour and tooltip | no |
| `C/ObsoleteDesignUi.cs` | 117 | Hide-obsolete label, row label, toggle command | no |
| `C/ShipDesignSaveUi.cs` | 36 | "Save" vs "Save as copy" label and tooltip, select after save | no |
| `C/DesignerModifierStep.cs` | 22 | **K:Shift ×10, K:Ctrl ×100** step for designer +/− buttons | no |
| `C/GeoSurveyUi.cs` / `C/GeoSurveyTree.cs` | 348 / 306 | Survey summary, badge, tooltip and tier logic; survey tree for EntityCard | no |
| `C/HeadCardUi.cs` | 170 | Head card text logic | no |
| `C/PersonAssignmentUi.cs` | 73 | Chooser sizing and filter | no |
| `C/PriceIntelUi.cs` | 214 | Price-intel state, text and sort (used by PriceIntelDisplay and HeadCard chatter) | no |
| `C/WaitOrderUi.cs` | 107 | Wait-order validation, duration units, order labels | no |
| `C/CommandRefusalNotice.cs` | 98 | Holds the last server refusal for one UI spot | no |

---

### 30. Designer windows (`Pulsar4X.Client.Host/Designer/`)

#### 30a. ShipDesignWindow: "Ship Design"
- `H/ShipDesignWindow.cs` (1,645 lines) plus `ShipLayoutEditor.cs` (987), `LayoutStylePanel.cs` (329), `Model3DView.cs` (133). **Unique.** It sizes itself to fit left of the selector.
- Layout:
  - Far left: "Existing Designs" child (`:471-566`).
  - Then three columns: "Available Components" at full height (`:865`), "Current Design" (`:641`), and "Statistics + Details" (`:965`, `:1222`).
  - A layout band spans the bottom of columns 2 and 3 (`:353`). Its height is 45%, or most of the window when expanded.
- **Existing Designs**:
  - Design list with a version column ("P" for prototype).
  - Hide-obsolete checkbox (1, shown only when obsolete designs exist).
  - Select a design (1; an unsaved-changes modal asks to Discard or Cancel).
  - **Right-click** menu: Delete (no confirmation), Mark obsolete/current (2).
  - **Create New Design** (1), **Copy Design** (1, gated, hover).
- **Available Components**:
  - Category Combo (2), search box (type), hide-obsolete checkbox (1).
  - Table, **cols: Name · Type · (+ Add)**. Hover shows mass, volume, crew, bunks, officer slots, bridge. **+ Add** (1).
- **Current Design**:
  - Components table, **cols: Name (prototype label; drag source) · Count (+/−) · Mass · Volume · Crew · Actions (x ^ v)**, 1 each.
  - "Armor": Type combo (2), Density, Side thickness and Top/bottom thickness, each with +/− (1; Shift/Ctrl multiply), Mass. "Supports" combo (2, hover), support mass.
- **Statistics**: section tables for Mass (hover: wet mass and volume), Crew (crew/bunks, officer slots; hover), Propulsion (T/M, ΔV, fuel), Warp (max speed, bubble sustain), Jump, Power (output, draw, storage with long hover), Cargo (by type, transfer rate). Sections show only when relevant.
- **Details**:
  - Name InputText (type; unsaved marker).
  - "Is Obsolete?" checkbox and "Tanker" checkbox (1 each).
  - Invalid-design warning, no-cargo-handling note, save error.
  - **Save / Save as copy** (1, with hover).
- **Layout band** (ShipLayoutEditor):
  - Toolbar: **3D/2D** toggle (1), layout style combo (2), **Rules >/<** (1, opens LayoutStylePanel), **Auto-Layout** (1), **Reset Pins** (1, gated), (?) help hover, **Fit** (1), **−** / **+** zoom (1), zoom %, **Expand/Shrink** (1).
  - Canvas: click a slot to select it. Drag a slot to move and pin it. Middle-drag to pan. **Right-click a slot**: Pin here / Unpin / Rotate 0° / Rotate 90° (2). **K:Arrows** nudge (Ctrl for a coarse step).
  - Side panel: "Selected: <part>" snap buttons **< Fore**, **Aft >**, **In**, **Out** (1 each, with hover), engine cluster **Side-by-side/Radial** (1). CheckPanel shows layout validation messages.
  - 3D view (Model3DView): Front/Side/Top/Reset (1), hull alpha slider, Wire checkbox, orbit drag, double-click.
- **LayoutStylePanel** (Rules): **Inherit all** (1). Per rule: an inherit checkbox plus a slider, checkbox or combo (1 to 2). House style: name input, **Save as house style**, **Update <name>**, **Delete <name>** (1 each).
- Observations:
  - Five panels plus a toolbar plus a side panel; extremely dense.
  - The obsolete flag lives in both the right-click menu and the Details checkbox.
  - Delete has no confirmation.
  - Layout rules are buried: Rules > (1), then per-rule inherit (2), then the value (3).

#### 30b. ComponentDesignWindow: "Component Designer" (+ ComponentDesignDisplay)
- `H/ComponentDesignWindow.cs` (263 lines), `H/ComponentDesignDisplay.cs` (1,493 lines), `H/ComponentDetailPreview.cs` (437 lines). **Unique.** 1200x780.
- Columns: 15% "Select a Template" | 15% "Current Component Designs of this type" | 70% design area (`:104-128`).
- **Templates**: DesignFilterWidget (Widgets) for category, type and search, then a template list (hover shows description). Select (1).
- **Designs of type**: hide-obsolete checkbox, design list with "[+]" upgrade marker (hover lists stat deltas) and prototype tint (hover). Click loads the design as a starting point (1). Right-click toggles obsolete (2). **Create Template** is a permanently disabled button (`:241-246`).
- **Design area** (ComponentDesignDisplay `:167-240`):
  - Left half, "Specifications": one widget per property, by GuiHint (`:264-320`). Tech selection combo (2), max/min DotSlider or InputScalar, int input, checkbox, dual-handle min/max range slider (drag handles plus two inputs), enum combo, ordnance selection, formula text selection with option comparison table **cols: <property> · Mass · Cost · Build Points** (row select 1), fuel type, tech category. Shift/Ctrl step multipliers apply.
  - Right top: "Statistics" table **(Attribute · Value)**, costs table **(Type · Value)**, resource costs **(Resource · Quantity Needed)**.
  - Right middle: ComponentDetailPreview with 2D/3D radios and Plan/Side radios (1), canvas.
  - Right bottom: "Finalize the Design" with Name InputText and **Save** (1). After saving, the designer resets.
- Minimum path: template (1), name (type), Save (2). Tuning adds 1 click per property.

#### 30c. MissileDesignWindow: "Missile Designer" (dev-tool registered)
- `H/MissileDesignWindow.cs` (574 lines) plus `MissileDesignView.cs` (765) and `MissileStackCanvas.cs`. **Unique.** Opened from DevToolWindows (`DevToolWindows.cs:124`).
- Four children: designs list | controls | stack view | readouts (`:92-107`).
- Designs list: **New** (1), design Selectables (1).
- Controls:
  - Name input, **Open Component Designer** (1).
  - Payload combo (2), Count input, warhead stats table.
  - Fuze radios (1), Delay input, **Use <match>** (1).
  - Guidance combo (2).
  - Engine combo (2), **Use one** (1), Fuel input.
  - Armour combo (2), Thickness input.
  - **Create Design**, always disabled ("no command yet", hover).
- Readouts: Performance table (hover per row). Launcher Fit table **cols: Launcher · Launch velocity · Max calibre · Max length · Fit**, with a hide-obsolete checkbox.
- Observation: you can design a missile but cannot save it from the UI.

#### 30d. ComponentsWindow: "Component Library" (dev-tool registered)
- `H/ComponentsWindow.cs` (714 lines). **Unique.** Has a menu bar.
- Menu "View" (1): Show Templates / Show Designs toggles (2).
- Search box with **Clear** (1), hide-obsolete checkbox.
- Left, resizable list: DefaultOpen category headers with template and design Selectables (1).
- Right: details for a template (mounting and requirements, resources, configurable properties, description) or a design (design info, resources, parameters, attributes, description), with stat bars.
- Observations: read-only, and it duplicates the Component Designer's lists. Headers use emoji (🔧 🔩 🏭 ⚙️ 📝 ⚡), which may not render in the ImGui font.

#### 30e. Other Client.Host windows (not inventoried)
- **Hit Replay Viewer** (`DevTools/DamageReplayWindow*.cs`, about 3,000 lines). This one is player-reachable from GameLog "Hit replays..." and ship-log "Replay".
  - About 40 controls: camera mode combo, step slider, "Changed only", grid and gas colour combos, x-ray hull combo, bulkheads/callouts/wire checkboxes, alpha sliders, Front/Side/Top/Reset, cinematic Restart/scrub/follow, "Export MP4..." with FPS input and "Start MP4 export"/"Export PNG frames", "Play all", "Keep last", Clear, Open folder, Copy path, Dismiss, and an event-kind combo.
  - Recommend a separate pass.
- **Dev only**: Blueprints, Comms Preview, Component Shape Editor, Mod Data, Debug GUI, Debug Window, Entity Inspector, Industry Map, Orbit Lines, Performance, SM, Sensor Display, Tech Tree Visualiser, ModFileEditor ("Editor"), Designer3DAutotest.
- **Parked (not built)**: LogiShipWindow, OrdnanceDesignWindow.
- `Pulsar4X.Client/Feedback/FeedbackWindow.cs`: report text, contact, Screenshot and Attach savegame checkboxes, screenshot thumbnail (click to expand; click or Esc closes it), Send/Skip/Cancel, "Don't ask again".

---

### 31. Cross-window observations (for the 2-click goal)
1. **Order queues are shown in four places with three different column sets.** FleetWindow Orders (# · Order · Pause · Cancel). OrdersListWindow (Name · Details · Mov · IE · IS · Pause · Cancel). EntityCard "Actions" (# · Order · Details). EntityCard ship "Now" line. Goal cancel appears in two of them.
2. **Movement and plotting UIs overlap**:
   - Fleet Orders: Move to with Trip and porkchop, plus manual Warp/Circularise/Altitude/Match.
   - WarpOrderWindow (map-click state machine).
   - NavWindow (6 modes, its own porkchop).
   - ChangeCurrentOrbitWindow.
   - ManeuverNodePanel.
   - Three prograde/radial editors with different labels and step controls.
3. **Power is shown in five places**: Colony Summary ring, Colony Power tab, Fleet Summary ring, Ship Power tab, EntityCard ring, plus the legacy PowerGenWindow (raw numbers, unlabelled plot).
4. **Body physical data is shown in four places**: ColonyManagement Summary ("<Planet> Information", 9 rows), EntityCard, SystemWindow table and the map tooltip (`Displays.SystemBody`), each with a different subset.
5. **Cargo moves happen in two systems**: CreateTransferWindow (no range check), and Fleet Move goods / Load / Unload / Refuel (range-aware).
6. **People**:
   - CommanderWindow is a read-only roster.
   - PersonAssignmentWindow choosers show no skills.
   - HeadCard shows skills but cannot reseat.
   - Hiring sits on Colony Staffing and in the admin chooser footer.
   - The unused `PeopleChooser` (`C/DisplayHelpers.cs:298`) already has a list-plus-detail layout.
7. **Hidden interactions**:
   - Research: double-click a tech.
   - Fleet tree: drag-drop and right-click.
   - Fleet Standing Orders: right-click to reorder.
   - WarpOrder: map clicks, Shift-click, right-click to go back.
   - Ship layout: drag, right-click, arrow keys.
   - ColonyPower and ShipPower: drag to reorder.
   - Designers: Shift/Ctrl step multipliers.
8. **Headers that start closed hide content**: Fleet "Actions" (manual plot), GameLog "Pause on", Ledger "Assets valuation", EntityCard "Minerals", Warp "Orbit Data".
9. **Scope traps**:
   - ResearchWindow lists only labs in the viewed system.
   - Fleet "Create New Fleet" uses the viewed system.
   - The normal GalaxyWindow is just a list of name buttons.
10. **Dead or placeholder controls**:
    - Standing Orders condition Button.
    - OrdersList name Selectable.
    - Component Designer "Create Template".
    - Missile "Create Design".
    - Arrival Flyby/Stop radios ("not built").
    - SHIELD ring "N/A".
11. **Developer-grade text in player windows**: the NavWindow Thrust raw numbers, the "Availible" typo, the +Apsis bug, the Warp Orbit Data vectors, the Stockpile tooltip "This is confusing as hell :D", and the duplicate "Items to Transfer" header.
12. **Actions with no confirmation**: ShipDesign Delete, Fleet Disband, SystemWindow Colonize, Faction stance changes.

---

### Summary table
Counts are approximate distinct info items (fields, rows types, table columns) and distinct action controls in the window's own code. Embedded Displays are excluded. Max depth is in-window clicks from window open to the deepest action or info.

| Window | # info items | # actions | Max in-window click depth | Worst offenders |
|---|---|---|---|---|
| ColonyManagementWindow | ~45 (+13 tabs of embedded displays) | ~20 | 4 (select colony → Staffing → officer → Run course) | 13 tabs; 3-column Summary wall; planet data duplicated; hiring split across two places |
| FleetWindow | ~70 | ~110 | **10 to 12** (Fleet Bootstrap list edit; Standing Orders rule is 10) | 3-column Orders tab with ~18 order forms; bands repeat items; closed "Actions"; moons need tree expansion; tab set changes by selection; dead condition button |
| EntityCard | ~45 across types | 8 | 1 (Minerals header) | SHIELD placeholder; Minerals closed; no orders/actions shortcut |
| EntityUIWindows | n/a (registry) | 11 routed actions | n/a | PowerGen ignores the passed entity |
| CommanderWindow | 6 columns + ~12 card fields | 2 | 1 | Read-only; no assign or jump-to-post; no sort or filter |
| CreateTransferWindow | ~6 | 5 kinds | 4+type | No range check; duplicate header; overlaps Fleet Move goods |
| DistanceRuler | 3 | 1 | 1 | No cancel; commented-out code |
| FactionStanceWindow | 5 columns | 2 kinds (combo, 5 checkboxes) | 2 | Instant submit, no confirm |
| GalaxyWindow | normal 1; SM ~20 | normal 1; SM 9 | SM 3 | Normal mode is only name buttons |
| GameLogWindow | 5 columns + counts | ~30 (20 pause checkboxes) | 2 (Pause on → checkbox) | Pause settings hidden; raw event type ids; no click-through; "Number of events" counts all |
| HeadCardWindow | ~15 | 0 | 0 | Cannot reseat from the card |
| LedgerWindow | ~10 + 3-column entries | 3 kinds | **3** (year → month → category) | Deep tree; no search or filter; valuation collapsed |
| PersonAssignmentWindow | 2 + list rows | 4 | 2 | No skills or details shown; PeopleChooser with details exists unused |
| NavWindow | ~20 | ~30 | 6 (Transfer Windows → target → Compute → cell → Make it so) | Raw unlabelled numbers; typo; +Apsis bug; no Back; overlaps Fleet Trip |
| ChangeCurrentOrbitWindow | 4 | 3 | 1 + drag | Third prograde/radial editor |
| WarpOrderWindow | ~16 (debug) | 1 button + map clicks | 1 (Orbit Data) | Invisible map-click flow; debug vectors |
| OfficerCommsWindow | ~10 | 6 | 2 (Inbox → message) | Inbox hidden; no filter or acknowledge-all |
| OrdersListWindow | 7 columns | 5 | 1 | Cryptic Mov/IE/IS; no goal row; dead Selectable |
| ResearchWindow | ~15 + 3 queue columns | 8 | 2 (category combo) | Current-system-only labs; double-click-only queue; no search |
| ShipLogDisplay | 1 line format | 9 (filter bar + Replay) | 1 | Filter shared across all logs |
| ColonyPowerDisplay / ShipPowerDisplay | ~12 / ~14 | 2 (drag reorder, Reset) | 1 | Drag-only reorder |
| PowerGenWindow | 4 + plot | 0 | 0 | Redundant legacy; unlabelled plot; wrong-entity source |
| ShipFireControlDisplay | ~20 + 4 columns | ~12 kinds | 3 (target → Open Fire) | 2 clicks per weapon assignment; long tooltips carry key information |
| ManeuverNodePanel | ~8 + lists | 8 | 1 | Duplicate of NavWindow editor |
| PorkchopPanel | heatmap + hover 5 | 1 (cell click) | 1 | n/a |
| SmSystemPreviewMapWindow | 3 | 2 + canvas | 1 | SM only |
| SystemWindow | 10 columns | 4 kinds | 2 | Body names not clickable; Colonize without confirm; current system only |
| RenameWindow | 0 | 3 | 1 | Enter does not submit |
| PortraitBuilderWindow (dev) | ~8 | ~8 kinds | 2 | Dev only |
| ShipDesignWindow (+ LayoutEditor, StylePanel) | ~45 | ~55 | 3 to 4 (Rules → inherit → value; right-click slot menu) | 5 panels plus toolbar; Delete without confirm; obsolete flag in two places |
| ComponentDesignWindow (+ Display) | ~25 + per-property | ~15 kinds (varies by template) | 3 (template → property combo pick) | Disabled "Create Template"; 3 nested columns at 15% width |
| MissileDesignWindow (dev) | ~20 | ~18 | 2 | Cannot save ("Create Design" disabled) |
| ComponentsWindow (dev) | ~25 | 6 | 2 (View menu toggle) | Duplicates Component Designer lists; emoji headers |
| Hit Replay Viewer (not detailed) | n/a | ~40 | n/a | Needs its own pass |

---

## Part 3: Displays and widgets inside windows


Scope: `Interface/Displays/*`, the player-facing `Interface/Widgets/*`, `Interface/Portraits/PortraitPicker`, `Interface/TechTree`, `Interface/SmGalaxy`, `Feedback/FeedbackWindow`, `Demos/`.
Paths are relative to `Pulsar4X/Pulsar4X.Client/`. "CMW" = `Interface/Windows/ColonyManagementWindow.cs`.

**Click convention.** Depth counts from the moment the host window or tab showing the display is visible (depth 0). Each tab switch, header or tree toggle, combo open, combo pick, row select, popup open or button press counts as 1. Other marks: hover = 0 ("hover"), "type", "drag", "K:<key>", "R-click" (right-click, counted as 1).

**Host tab order in CMW** (`CMW:224-363`): Summary, Workforce, Production, Construction, Warehouse, Market, Shipping, Mining, Staffing, Power, Defences, Layout, Log. A colony is picked in the left "Colonies" list (`CMW:111`, collapsible "Your colonies" and "Other factions"). That pick is outside our depth count.

---

### A. Colony displays

#### A1. ColonyProductionDisplay
- **File:** `Interface/Displays/ColonyProductionDisplay.cs` (1109 lines). It draws IndustrySeatDisplay, RecycleDisplay, MissingInputsPanel/Pin, JobQueueRefusal, QueueConstructionOnCompletion, RefitJobDisplay, DesignFilterWidget, PowerBars, CrewBars and ReorderDrop.
- **Host:** CMW → **Production** tab (`CMW:240-245`).
- **Layout** (`:72-137`):
  1. Industry-head strip across the top (IndustrySeatDisplay.DrawProduction, `:87`).
  2. A "Recycle" collapsing header, only when there are candidates (`:89-90`).
  3. Left child, 50% width: "Production Lines" (`:148`). It holds one CollapsingHeader per line (DefaultOpen) and then a "Launch pads" header (`:242`).
  4. Right child, 50% width: "JobDescriptionPane" (`:110`). It shows **only after** a line button is pressed, in one of 3 modes: New Job, New Refit or Upgrade.
  5. A Missing Inputs footer (`:131`). This is **disabled**: `MissingInputsUi.Enabled = false` (`MissingInputsUi.cs`).

**Information**

| Info | Where | Depth |
|---|---|---|
| Line name, "(Idle)" suffix | line header `:154-156` | 0 |
| Progress per day (hover: "assuming all resources") | `:210-216` | 0 |
| Jobs table: **Job** (name), **Batch** (+repeat icon), **Status** (Processing x% / status / refit or recycle wait reason, red or green), refit ETA, `funds` / `crew` badges (hover gives the reason), **Actions** | `:287-433` | 0 |
| Job "what is missing" table: Industry Points left; each requirement as Have/Need; crew per ship | Status hover `:388-423` | hover |
| Refit / recycle job details (parts) | name/status hover `:372-387` | hover |
| Shipyard: Slip size, Refit pts/day, "In yard" hull list (design, name, mass, reason) | YardList `:996-1016` | 0 |
| Launch pads: Pad n + max tonnage, crew to board / required, bar, note (free / ready / reason); amber warnings below | `:240-283` | 0 (inside the lines child, below all lines, so it scrolls) |
| Launch pad detail: Fuel, Crew needed, Crew to board | PowerBars.Rows expand | hover or 1 |
| New Job: filter, design list (greyed obsolete or over-slip, hover reason) | `:493-553` | 1 (+New Job), list at 2 |
| Design template, description | `:558-561` | 3 (New Job, open combo, pick) |
| **Inputs Needed** table: Name, Cost Per Quantity, Total Cost, Available (red or dark red when short; hover Have/Need) | CostsDisplay `:1018-1084` | 3 |
| **Outputs** table: Name, Amount Per Quantity, Total | `:1086-1106` | 3 |
| Crew line (crew vs berths, officer slots, warning), or "automated" | `:575-591` | 3 |
| Upgrade: current design; target list with refusal hover; change table (stat old → new, coloured better or worse); kind + installation points; cost bullets (per unit, on hand) | UpgradeSection `:641-736` | 1, and 3 for the diff |
| Refit: ship list (name, mass); target design; "On the ship" parts; "In the warehouse" parts; "Not in the warehouse yet" list (part ×n, producing line, already queued); Cost | RefitSection `:747-994` | 1, and 3 to 5 |

**Actions**

| Control | Effect | Depth | Preconditions / notes |
|---|---|---|---|
| Industry-head portrait | opens HeadCardWindow | 1 | `IndustrySeatDisplay.cs:82` |
| Seat | opens PersonAssignmentWindow chooser; picking a person needs 1 or 2 more clicks | 1 (to seat: 2-3) | disabled when there are no candidates (tooltip) |
| Unseat | UnseatIndustryHeadCommand, **no confirmation** | 1 | disabled when the seat is empty |
| Recycle qty / Recycle | one-shot recycle | type + 1 | see A9 |
| + New Job | right pane → New Job mode | 1 | `:167` |
| + New Refit | right pane → Refit mode | 1 | shipyard lines only `:182` |
| Upgrade <LineName> | right pane → Upgrade mode | 1 | disabled with a reason tooltip `:192-205` |
| `^` / `v` (SmallButton) | job priority ±1; Shift moves it to top or bottom | 1 | `:448-475` |
| `x` | CancelIndustryJobCommand, **no confirmation** | 1 | `:482` |
| Drag the job name | reorder within its line (ReorderDrop) | drag | `:309-326` |
| Click a job name / batch / status | toggles the Missing Inputs pin. **No-op while the feature flag is off** | 1 | `:304-305, 330, 353` |
| Category combo / Type combo | design filter (DesignFilterWidget) | 2 each | `:517` |
| Search + `x` clear; Hide obsolete | filter | type / 1 | |
| Design combo → pick | choose the design | 2 (open + pick), so depth 3 | |
| Quantity | batch count | type | |
| Repeat checkbox | repeat until cancelled | 1 | `:595` |
| Queue construction on completion | auto-install | 1 | may be forced or disabled (tooltip) |
| **Queue the job to <Line>** | QueueIndustryJobCommand; the refusal shows inline | **4 minimum** (New Job, open combo, pick, Queue) | disabled when obsolete or over-slip |
| Upgrade target combo → pick; Hide obsolete; **Queue upgrade to X** | UpgradeFacilityCommand | 4 | refusal notice `:645` |
| Refit Ship combo; Refit to combo ("None" first); Hide obsolete; part checkboxes (remove / mount) | builds the refit | 3-5 | diff auto-ticks parts `:852-861` |
| Queue production of missing parts | queues jobs on the fastest non-yard line | 4-6 | disabled when none are buildable |
| **Queue refit** | QueueShipRefitCommand | 4+ (New Refit, ship combo ×2, target combo ×2, Queue) | blocked reason tooltip `:978-993` |
| Launch pad row | expand detail | 1 | PowerBars.Rows |
| Missing Inputs footer: Unpin, "Queue N jobs on <line>" | | (disabled) | `MissingInputsPanel.cs:61,90` |

**Popups:** the PersonAssignmentWindow chooser (drawn top-level from `CMW:140`). There is no confirm modal anywhere.

**Observations**
- The most important action, queuing a job, takes 4 clicks. Inputs and costs are only visible after picking a design (depth 3).
- What a job is short of is **hover-only**, on the Status cell (`:388`). There is no inline column for it.
- The right pane appears only after pressing a per-line button. The selected line is shown only by the header colour (`:160-164`). Every expanded line repeats the "+ New Job / + New Refit / Upgrade <Name>" button row.
- The job-row Selectable looks clickable but does nothing (pin feature disabled).
- Reorder controls are inconsistent with Construction: here SmallButton `^ v x`; there ArrowButtons plus a red `X` (A2).
- Column naming differs between the two tables: "Cost Per Quantity" vs "Amount Per Quantity". Both tables also pad cells with an empty `ImGui.Text("")` (`:1033, 1051, 1097`).
- Launch pads sit at the bottom of the lines child, so they are scrolled away once there are several lines.
- The Recycle section is pushed above the lines and shifts the whole layout when candidates appear.
- Refusal display is implemented four separate ways in this one tab: JobQueueRefusal, CommandRefusalNotice, RecycleDisplay pending, IndustrySeat pending.

#### A2. ColonyConstructionDisplay
- **File:** `Interface/Displays/ColonyConstructionDisplay.cs` (521 lines).
- **Hosts:**
  - CMW → **Construction** tab (`CMW:247-251`).
  - FleetWindow → **Construction** tab, for a ship carrying a construction office (`FleetWindow.cs:484-490`). This adds a target-colony combo.
- **Layout:** (ship only: Colony combo `:108`), then a header strip (`:128`), a left child "Build Queue" (`:77`) and a right child "Installations" (`:85`). The right child holds the Warehouse Crates table, the Site-only Designs table and a full-width "Add to Queue" button.

**Information**

| Info | Depth |
|---|---|
| Installation points per day (hover) `:133-142`; Items in Queue `:147-151` | 0 |
| Queue row: name, "Kind on Target" (descriptive), progress bar `acc / cost` (hover: %), **Est** cumulative days or years `:259-306` | 0 |
| Crates table: **Crate**, **Mount cost** (hover) `:383-407` | 0 |
| Site-only designs table: **Design**, **Cost**, **Missing** (red) (hover: cost, missing, obsolete) `:420-465` | 0 |

**Actions**

| Control | Effect | Depth |
|---|---|---|
| Colony combo (ship) | target colony in range | 2 |
| Up / Down ArrowButtons (Shift = top / bottom) | move job | 1 |
| Drag a row | reorder (ReorderDrop) | drag |
| Red `X` | remove job, **no confirmation** | 1 |
| Select crate row / site row | selection | 1 |
| Hide obsolete (site-only) | filter | 1 |
| **Add to Queue** | AddToConstructionQueueCommand; refusal notice below | 2 (select + Add) |

**Observations**
- Meets the 2-click target.
- Each queue item is its own 3-column `BeginTable` (`:180`), so the list is visually heavy.
- The crates table is fixed at 140 px tall (`:383`).
- The header strip duplicates the queue count.

#### A3. ColonyWorkforceDisplay
- **File:** `Interface/Displays/ColonyWorkforceDisplay.cs` (445 lines).
- **Host:** CMW → **Workforce** tab (`CMW:233-238`). The host also passes `ColonyNeedsView` and the date.
- **Layout:** one long scroll with no collapsing:
  1. Summary label/value table `:165`
  2. Wages line `:199`
  3. Consumption table + needs summary table `:324-384`
  4. "Tiers" table `:213`
  5. "Facilities" table (ScrollY, at most 220 px) `:239`
  6. "Contracts" table `:274`

**Information**

| Info | Depth |
|---|---|
| Required, Employed, Commuters, Civilians, Target ("(set)") (hover explanations) | 0 |
| Staff wages per month and per day each (hover: exact) | 0 |
| Consumption: **Good**, **Use**, **Stock**, **Days of stock**, **Status** (Food, Water, Consumer Goods, Medical, Luxury, Spice) | 0 |
| Shortage (since date), Deaths, Leavers, Satisfaction (hover: breakdown parts), Growth, Output, Medical, Goods growth, Luxury pull, Spice bonus, Worms | 0 / hover |
| Tiers: **Tier**, **Rank**, **Required**, **Staffed %** | 0 |
| Facilities: **Facility**, **Count**, **Tier**, **Required**, **Staffed %** | 0 |
| Contracts: **Bloc**, **Contracted**, **Labour pool** | 0 |

**Actions**

| Control | Effect | Depth |
|---|---|---|
| Target InputInt + **Apply** | SetStaffTargetCommand | type + 1 |
| **Reset** | target back to Required | 1 (disabled when not set) |
| Contract row: Count + **Contract** / **End** / **Relocate (100 cr each)** | ContractStaff / RelocateCommuters | type + 1 (each disabled with a reason tooltip) |

**Observations**
- Population welfare (food, water, satisfaction, deaths, growth, worms) lives under "Workforce", so it is misfiled and hard to find.
- Six stacked sections with plain-text titles and no headers make a long scroll.
- One shared Count input feeds three different action buttons per contract row.
- Funds are computed locally (`:269-272`), duplicated in ColonyCrewMarketDisplay.

#### A4. ColonyCrewMarketDisplay
- **File:** `Interface/Displays/ColonyCrewMarketDisplay.cs` (335 lines).
- **Host:** CMW → **Staffing** tab → "Crew market" collapsing header (DefaultOpen) (`CMW:688-691`). It is the last of six sections: Industry, Market, Crew pool, Recruitment, Naval Academy, Crew market.
- **Layout:** an opaque child (minimum height 280) containing an explanatory paragraph, a 4-column label/value listing grid (`:123-189`) and an "Offers" table (`:203-272`).

**Information**

| Info | Depth |
|---|---|
| Fee rule paragraph (seller share, reserve 50) | 0 (needs scrolling the Staffing tab) |
| Pool, Spare to sell, Fee, Default fee, Tuition, Seller share (+ payout per crew) (hover) | 0 |
| Offers: **Seller** (hover: faction), **Species**, **Available**, **Fee**, **Count**, **Buy**, **Reason** | 0 |

**Actions**

| Control | Effect | Depth |
|---|---|---|
| Listed checkbox, Reserve, Ask (±100 / ±1000 step buttons) | draft only | 1 / type |
| **Update listing** | ListCrewCommand (applies the draft) | 2 (edit + Update) |
| Offer Count + **Buy** | BuyCrewCommand | type + 1 (disabled with a reason) |

**Observations**
- Draft-then-apply ("Update listing") differs from the Market listing editor ("Set"), the Warehouse slider (commits on release) and Workforce ("Apply"). These are four commit metaphors for similar edits.
- The "Reason" column duplicates the disabled-button tooltip.
- It is buried at the bottom of Staffing.

#### A5. ColonyLayoutDisplay (+ ColonyLayoutMath)
- **Files:** `Interface/Displays/ColonyLayoutDisplay.cs` (377 lines) and `ColonyLayoutMath.cs` (256 lines).
- **Host:** CMW → **Layout** tab (`CMW:351-355`). The 3D view is provided by `_uiState.Lifecycle as IColonySite3DView`.
- **Layout:** Plan / Side / 3D radio buttons, a caption, Fit, a hint, and a full-size canvas.

| Info | Depth |
|---|---|
| "N installations of M designs on a strip L × W" / "in a street L long" `:75-83` | 0 |
| Lot labels drawn on the canvas when they fit; grid; scale bar; compass | 0 |
| Per-lot details | hover (`:139-144`, `:194-199`) |

| Control | Effect | Depth |
|---|---|---|
| Plan / Side / 3D radios | view mode | 1 |
| Fit (SmallButton) | refit the camera | 1 |
| Mouse wheel / left-drag | zoom / pan | drag |

**Observations:** a pure visualisation. All per-item data is hover-only, and nothing links back to the installations list or Construction.

#### A6. ColonyMiningDisplay (+ GeoSurveyDisplay.DrawLayerRows)
- **File:** `Interface/Displays/ColonyMiningDisplay.cs` (151 lines).
- **Host:** CMW → **Mining** tab (`CMW:317-325`).
- **Layout:** a "Number of Mines" strip, a "Survey" collapsing header (DefaultOpen) with layer rows, and the mineral table with layer group headings.

| Info | Depth |
|---|---|
| Number of Mines (hover: "build more in the Production tab") | 0 |
| Survey layers: name + state, coloured by tone | 0 |
| Table: **Mineral** (hover: description), **Stockpile**, **Available to Mine**, **Accessibility**, **Yours / Body** (annual production; hover explains), **Years to Depletion** | 0 / hover |
| Layer heading rows (Locked / None, hover note) | 0 |

**Actions:** only the Survey header toggle (1).

**Observations**
- The column "Yours / Body" is annual production, but the header does not say so.
- The pointer to the Production tab is text only, not a link.
- Stockpile duplicates the Summary Stockpile and the Warehouse.

#### A7. ColonyInfoDBDisplay
- **File:** `Interface/Displays/ColonyInfoDBDisplay.cs` (32 lines).
- **Host:** CMW → **Summary** → "Colony" header child (`CMW:392-416`) → nested "Population" CollapsingHeader.
- **Info:** species name and population, in 2 columns (0).
- **Action:** collapse (1).

#### A8. AtmosphereDBDisplay
- **File:** `Interface/Displays/AtmosphereDBDisplay.cs` (34 lines).
- **Hosts:**
  - CMW → **Summary** → after "<Planet> Information" (`CMW:498-501`).
  - EntityCard, for a geo-surveyed body that is not an owned colony (`EntityCard.cs:1091`).
- **Info:** "Atmosphere" header (DefaultOpen) with Surface Temp, Pressure, Hydrosphere %, then each gas as % or "trace amounts" (0).
- **Observation:** on the Summary, temperature appears twice: the body "Temperature" row (`CMW:489`) and the atmosphere "Surface Temp".

#### A9. RecycleDisplay (+ RecycleUi)
- **Files:** `Interface/Displays/RecycleDisplay.cs` (148 lines) and `RecycleUi.cs` (179 lines).
- **Host:** Production tab → "Recycle" header (DefaultOpen), only when there are candidates (`ColonyProductionDisplay.cs:89`).
- **Info** (0): a descriptive line with the return fraction; "Ships" rows (name, returns, point cost); "Warehouse items" rows (name, available, returns for the chosen quantity, point cost).
- **Actions:** item quantity InputInt (type); **Recycle** (1; disabled with a refusal tooltip).
- **Observations:**
  - Rows are SameLine text runs, not a table, so the columns do not align.
  - Recycling also exists as the Warehouse "Recycle" handle (rule-based), so there are two different places and models for recycling.

#### A10. IndustrySeatDisplay / MarketSeatDisplay (+ IndustrySeatUi, MarketSeatUi)
- **Files:** `IndustrySeatDisplay.cs` (164 lines), `IndustrySeatUi.cs` (82), `MarketSeatDisplay.cs` (170), `MarketSeatUi.cs` (90).
- **Hosts:**
  - Industry: Production tab top strip (`DrawProduction`); Staffing → "Industry" header (`CMW:654-658`).
  - Market: Market tab top strip (`DrawMarket`, `CMW:287`); Staffing → "Market" header (`CMW:661-665`).
  - Both choosers are drawn top-level from `CMW:140-141`.
- **Info:** portrait (click → HeadCardWindow), holder name, post label (0).
- **Actions:**
  - **Seat** (1, opens the PersonAssignmentWindow chooser; disabled tooltip "No unassigned civilians…").
  - **Unseat** (1, no confirmation).
  - Portrait click (1).
  - Refusal lines are shown in red.
- **Observations:**
  - The two files are near copy-paste duplicates, and each has its own pending-refusal plumbing.
  - The same Seat/Unseat controls appear on two tabs each.
  - The Administrator seat is handled separately in CMW (`:573`), which makes three seat UIs.

#### A11. MissingInputsPanel / MissingInputsPin / MissingInputsUi
- **Files:** `MissingInputsPanel.cs` (132 lines), `MissingInputsPin.cs` (133), `MissingInputsUi.cs` (13).
- **State:** feature-flagged off (`Enabled = false`).
- **Would show:** a Production footer listing each pinned job as a table of **Input**, **Short / required (in stock)**, **Line**, **Queue**, plus "Unpin" and "Queue N jobs on <line>" buttons.
- **Note:** it is dead UI today, but it is the only place that turns hover-only shortage info into inline, actionable rows.

#### A12. Small helpers
| Helper | File | Role |
|---|---|---|
| JobQueueRefusal | `JobQueueRefusal.cs` (58) | Submit plus a red refusal line under "Queue the job" |
| CommandRefusalNoticeDisplay | `CommandRefusalNoticeDisplay.cs` (22) | Red wrapped refusal line. Used by Construction (`:161, :504`), Production upgrade (`:645`), Cargo install (`CargoStorageDBDisplay.cs:18`) |
| QueueConstructionOnCompletion | `QueueConstructionOnCompletion.cs` (48) | Logic for the checkbox |
| RefitJobDisplay | `RefitJobDisplay.cs` (141) | Formatters for production rows and the EntityCard refit tooltip (`EntityCard.cs:975`) |
| TransferWindowUi | `TransferWindowUi.cs` (155) | Formatters for SystemWindow's "Window" column, Origin combo and Refresh (`SystemWindow.cs:84-170`). Other agents cover that host |

---

### B. Cargo / installations / minerals / survey / intel

#### B1. CargoStorageDBDisplay
- **File:** `Interface/Displays/CargoStorageDBDisplay.cs` (121 lines).
- **Hosts:**
  - CMW → **Summary** → "Stockpile" header (third child), `CMW:532-555`. Per-store headers are passed `ImGuiTreeNodeFlags.None`, so they start **collapsed**.
  - FleetWindow → ship Summary → "Cargo" header, read-only (`FleetWindow.cs:3826-3829`).

| Info | Depth (colony summary) |
|---|---|
| Per store header: "<Type> Storage (x% full)" | 0 |
| Total Volume, Available Volume | 1 (expand store) |
| Table: **Item** (hover: descriptive tooltip), **Quantity** (hover: in escrow, mass, mass each, free unit space), **Volume** (hover: volume each) | 1 / hover |

| Control | Effect | Depth |
|---|---|---|
| Expand a store header | | 1 |
| R-click an item → **Install** | InstallComponentCommand (picked colony for ships) | 3 (expand, R-click, Install). Disabled with tooltip when out of range |
| R-click → **Destroy** | **no-op**: empty body at `:110-113` | 3 |

**Observations**
- The context menu is the only path to Install, and it is undiscoverable. "Destroy" is a dead control.
- Typo "in escro" (`:56`).
- Host chrome around it in CMW Summary: an "Initiate Transfer" button and Total Mass / Transfer Rate / Transfer Range rows (tooltip literally "This is confusing as hell :D", `CMW:552`).
- The same goods are listed with three different presentations: this table (Quantity / Volume), Warehouse rows (Stock / Queued + slider), and Market lists (Bid / Ask).

#### B2. ComponentInstancesDBDisplay
- **File:** `Interface/Displays/ComponentInstancesDBDisplay.cs` (78 lines).
- **Host:** CMW → **Summary** → "Installations" header (second child, `CMW:515-519`).
- **Info** (0): table of **Type** (hover: descriptive), **#**, **Status** (Operational / Degraded / Disabled, coloured).
- **Actions:**
  - R-click → **Move to Storage** (2), only when the group can be stored.
  - R-click → **Destroy** (2), a **no-op** (`:67-70`).
- **Observations:** same hidden context-menu pattern as B1. There is no operational count (only a status word), and staffing % lives in Workforce.

#### B3. MineralsDBDisplay
- **File:** `Interface/Displays/MineralsDBDisplay.cs` (74 lines).
- **Host:** EntityCard → "Minerals" CollapsingHeader, **closed by default**, in three body variants (`EntityCard.cs:~1097, ~1130, ~1192`).
- **Info:** partial-survey note; per-layer TreeNode (DefaultOpen) with a table of **Name**, **Amount**, **Accessibility**; locked / none notes. Depth 1 (header).
- **Observation:** the owned-colony counterpart is the Mining tab (A6), which has different columns (no "Amount", adds Stockpile / production). These are two mineral tables for the same deposits.

#### B4. GeoSurveyDisplay
- **File:** `Interface/Displays/GeoSurveyDisplay.cs` (38 lines).
- **Contents:** `ToneColor` and `DrawLayerRows`.
- **Used by:** the Mining tab "Survey" header (A6); the system-body tooltip (`Interface/Displays.cs:96`).
- **Info:** layer name and state (tone-coloured).

#### B5. IntelDisplay
- **File:** `Interface/Displays/IntelDisplay.cs` (270 lines).
- **Hosts:**
  - CMW → **Market** tab → bottom "Intel · N listed" CollapsingHeader, **closed** (`MarketTabDisplay.cs:139,188,209`).
  - `OfferLine` with a **Buy** button in the EntityCard geo section (`EntityCard.cs:1073,1114`) and in the anomaly / body tooltips (`Interface/Displays.cs:39,176`).
  - `HaulButtons` in ShippingDisplay.
  - `ListedPin` on the map (`SystemMapRendering.cs:374`).

| Info | Depth |
|---|---|
| Count in the header | 0 |
| Table: **Item**, **Result**, **Ask**, action column | 1 |

| Control | Effect | Depth |
|---|---|---|
| Show combo: This system / All | filter | 2-3 |
| Own book: Ask input, For sale checkbox, **Set**, **Remove** | SetIntelListing / ClearIntelListing | 2 (header + Set) |
| Foreign book: **Buy** | BuyIntelCommand | 2 |
| Add intel: Secret combo, Ask, **Add** | new listing | 4 (header, combo ×2, Add) |
| OfferLine **Buy** (entity card / tooltip) | buy the cheapest offer | 1 |

**Observation:** the intel trading UI hangs off the bottom of the Market tab. Its haul rows (the same IntelBook) live on a different tab (Shipping).

#### B6. ShippingDisplay
- **File:** `Interface/Displays/ShippingDisplay.cs` (96 lines).
- **Host:** CMW → **Shipping** tab (`CMW:307-316`).
- **Info** (0):
  - Relocations: name, note, "Stock / Sell / Buy / Reserve" in one text line, and an explanation.
  - Hauls: name, "Fee / From / To", "Ship" (the claimant).
- **Actions:**
  - Relocation **Remove** (1).
  - **Claim with <PrimaryEntity>** (1). The precondition is invisible: a ship must already be the globally selected primary entity (`IntelDisplay.cs:177-181`).
  - **Cancel** haul (1, owner only).
- **Observations:**
  - Text runs, not a table.
  - Relocations are market listings that are excluded from the Market tab (`MarketTabDisplay.cs:147`), so they are split across tabs.

---

### C. Market

#### C1. MarketTabDisplay (+ MarketChart, MarketChartData)
- **Files:** `Interface/Displays/MarketTabDisplay.cs` (1349 lines), `MarketChart.cs` (458), `MarketChartData.cs` (502).
- **Host:** CMW → **Market** tab (`CMW:278-306`). The tab draws these in order:
  1. MarketSeatDisplay strip
  2. PriceIntelDisplay header (owned colonies only)
  3. **MarketTabDisplay**
  4. IntelDisplay header
  5. MarketBarsDisplay "Buy and ship" (foreign colonies only)
- **Layout:**
  - Toolbar: colony name, "Listings n / cap", "Trade is not mutual", and the **Compare** segment, plus the supply buttons **Run markets / Balance / Stockpile** (`:216-263`).
  - Auto-pricing banner and supply status: command span, a permanent explanatory sentence, current goal status and message (`:265-293`).
  - Body: a left resizable child (goods list, 300 px plus the compare column, `:194-204`) and a right detail child.
  - Narrow layout (< 600 px or `compact`): the list is stacked above the detail (`:178-188`).

**Information**

| Info | Depth |
|---|---|
| Listings used / capacity; trade-not-mutual note; auto-pricing hint; command span; Stockpile explanation; supply goal status | 0 |
| Goods list, **Listed** table: (compare checkbox), **Good**, **Bid**, **Ask**; new listings flash green 1.5 s | 0 |
| "Add a listing" table: **Good**, —, — | 0 |
| Detail title + range change (absolute and %, coloured) | 0 for the auto-selected good, 1 for another |
| Fact boxes: **Bid, Ask, Last trade, Spread, Stock, Reserve, Buy qty, Sell qty**; in Compare, "<good> · last" per checked good | 0 / 1 |
| Chart (candles or line; compare lines raw or indexed); legend swatches; "quote mid" note | 0 / 1 |
| Chart hover: date, traded volume @ close, O / H / L / C, Vol, "No trade", Bid / Ask, quote mid, per-series values (`MarketChart.cs:282-336`) | hover |
| Editor fields pre-filled: Sell, Ask, Buy, Bid, Reserve; "This office is full." | 1 |

**Actions**

| Control | Effect | Depth |
|---|---|---|
| Search goods | filter | type |
| Select a listed or addable good | detail | 1 |
| Compare (segment) | compare mode; tick goods (checkbox or row click) | 1 + 1 per good |
| **Run markets / Balance / Stockpile** | SupplyLocalCommand, a standing order with **no confirmation** | 1 |
| Candles / Line segments; Price / Index (compare only) | chart style | 1 |
| 1W / 1M / 3M / 1Y / All | range preset, shared across all offices (`:73`) | 1 |
| From Y / M / D, To Y / M / D (six InputInts) | custom range | type |
| **Appraise** | opens the Appraisal window (C2) | 2 (select + Appraise) |
| Editor Sell / Ask / Buy / Bid / Reserve + **Set** | SetMarketListingCommand | 1 + type + 1 = 2 clicks |
| **Remove** | ClearMarketListingCommand, **no confirmation** | 2 |
| Addable good → fields → **Add** | new listing | 2 |
| Drag the goods-list right edge | resize | drag |

**Observations**
- **The densest screen in scope.** One tab stacks the seat strip, price intel, a toolbar with three supply orders, two explanatory banners, the list, the detail (title, facts, controls with 6 date fields, chart, editor), the Intel header, and buy-and-ship.
- **Two editors for the same listing data.**
  - Market editor: numeric Sell / Buy / Reserve / Ask / Bid fields with "Set".
  - Warehouse slider: Buy and Sell handles plus "Market slots", committing on release (D1).
  - The concepts are named differently in each: Buy qty / Sell qty / Reserve here vs Buy / Sell-above / Make / Recycle there.
- The fact boxes repeat Bid and Ask from the list row.
- The supply orders (colony-level standing orders) are mixed into the market toolbar.
- Relocation listings are hidden here but shown on Shipping.

#### C2. MarketAppraisalDisplay
- **File:** `Interface/Displays/MarketAppraisalDisplay.cs` (340 lines).
- **Host:** a top-level "Appraisal" window drawn from `CMW:137`. It is opened by the **Appraise** button in the Market detail (`MarketTabDisplay.cs:486-491`).
- **Info** (depth 2 from the Market tab):
  - Title, red reason, "Missing prices", "Cycle".
  - Cost grid: rows **Unit cost, Inputs, Energy, Labour, Total, (Ask)**; columns **Per 1 / Per 100 / Per 1,000**.
  - Input lines: name (market / seed ask, recursed) and "qty · cost" for each scale.
- **Actions:** close × (1). Only one appraisal can be open; a new one replaces it.
- **Observation:** a useful "should I make or buy" view, but it is only reachable from the Market tab. Production's Inputs table (A1) does not offer it.

#### C3. MarketBarsDisplay ("Buy and ship")
- **File:** `Interface/Displays/MarketBarsDisplay.cs` (141 lines).
- **Host:** CMW → **Market** tab, bottom, only for a foreign (read-only) colony with an open exchange (`CMW:304`). The host reserves bottom space for it (`:283`).
- **Info:** heading "Buy and ship" or "Buy, delivered here" (0).
- **Actions:**

| Control | Effect | Depth |
|---|---|---|
| Good combo | pick the good | 2 |
| Deliver to combo | pick an owned colony | 2 |
| Units | quantity | type |
| Freight fee | fee (not same-body) | type |
| **Buy and ship** / **Buy, delivered here** | SealShipmentCommand | 1 |

  A full purchase takes 5 clicks.
- **Observation:** the Good combo is independent of the good selected in the goods list directly above it, so the player selects the same thing twice.

#### C4. PriceIntelDisplay
- **File:** `Interface/Displays/PriceIntelDisplay.cs` (111 lines).
- **Host:** CMW → **Market** tab → "Price intel" CollapsingHeader, **closed**, owned colonies only (`CMW:290-292`). Its cache is shared with the HeadCardWindow chatter (`HeadCardWindow.cs:89`).
- **Info:**
  - "Read <date>" (1).
  - Per good, a TreeNode (DefaultOpen) holding a "Higher bids elsewhere" table and a "Cheaper asks elsewhere" table. Both have **Colony, Faction, Price, Quantity, Spread**, in a fixed 230 px child (1).
  - Locked or empty: just a message (1).
- **Actions:** header (1), **Refresh** (2), tree toggles (2).

---

### D. Warehouse

#### D1. WarehouseTabDisplay (+ WarehouseStockUi, WarehouseRangeUi, WarehouseRangeDrag, WarehouseFillUi, WarehouseSectors, WarehouseStockFilter, WarehouseTagLayout, Widgets/WarehouseRangeSlider, Widgets/PeakedLabelUi/Draw)
- **Files:** `WarehouseTabDisplay.cs` 327, `WarehouseStockUi.cs` 298, `WarehouseRangeUi.cs` 865, `WarehouseRangeDrag.cs` 169, `WarehouseFillUi.cs` 159, `WarehouseSectors.cs` 87, `WarehouseStockFilter.cs` 81, `WarehouseTagLayout.cs` 197, `Widgets/WarehouseRangeSlider.cs` 486, `PeakedLabelUi.cs` 318, `PeakedLabelDraw.cs` 92. About 3,100 lines in total.
- **Host:** CMW → **Warehouse** tab, inside child "ColonyWarehouseTab" (`CMW:253-277`). The host gathers the IndustryView of every known entity so it can name sectors.
- **Layout, top to bottom:**
  1. Min / Max hidden hints (`:56-67`) and a permanent long explanatory paragraph (`:69-71`).
  2. "Market slots used / max" (`:81`).
  3. **Administrator manages warehouse** checkbox (`:83`).
  4. Fill projection per store: "<Type> cap X", "now", "after buy/make", "after sell/recycle" (red when over), plus a partial note (`:239-266`).
  5. Search (220 px) and Category combo (`:95-112`).
  6. A scrolling child with one block per item (`:122-128`).

**Information** (all depth 0)
- Per item:
  - name
  - "Stock N Queued M"
  - listing marker: Listed / No slot / No market head / Idle (coloured; hover explains)
  - "admin" badge (hover)
  - the 4-handle range track, with tags showing each handle value (Buy and Sell above; Make and Recycle below); a yellow current-stock mark
- Slider hover: handle tooltip plus its value; "Drag to shift buy and sell together"; "Release to extend the scale" (`WarehouseRangeSlider.cs:158-214, 476`).

**Actions**

| Control | Effect | Depth |
|---|---|---|
| Administrator manages warehouse | SetAdminManagesWarehouse | 1 |
| Search | filter | type |
| Category combo | filter by producing sector | 2 |
| Drag a handle (Buy / Make / Recycle / Sell); drag the band between a pair to shift both | SetStockRangeCommand on release | drag |
| Alt-drag | no snapping | drag |
| Ctrl-click or double-click a tag → type, Enter / Esc | exact value | 1-2 + type |
| Clear Buy / Clear Min / Clear Recycle / Clear Max / Clear rule (SmallButtons) | clear one bound or the rule | 1 |

**Observations**
- Every row is a full-width slider of about 3 text lines, so 30+ goods need a lot of scrolling.
- There is no compact table to compare stock across items, and no mass or volume per item (unlike B1).
- The Clear button labels ("Min", "Max") do not match the handle names (Make, Sell).
- The long instructions paragraph is always shown.
- Hidden gestures: ctrl or double-click to type, Alt to disable snapping.
- The same listing state is edited by the Market editor (C1).
- Recycle is also one-shot in Production (A9).

---

### E. Widgets (player-facing)

| Widget | File (lines) | Used by | Shows / controls | Click notes |
|---|---|---|---|---|
| PowerBars | `Widgets/PowerBars.cs` (543) | ColonyPowerDisplay, ShipPowerDisplay, Production launch pads, CMW Staffing crew pool (`CMW:742`), FleetWindow crew | `StackedBar` (segments, hover names the segment, demand marker); `Storage` two-way charge bar + gauge (hover: capacity, rates); `Rows` compact rows (chip, name, value, % share, thin bar, trailing note); `InlineBar` | Row click expands detail (1, `:406-409`); hover gives detail; optional drag reorder (`:463-471`) |
| CrewBars (+ CrewActions) | `Widgets/CrewBars.cs` (515) | Production, CMW Staffing, FleetWindow crew, EntityCard | `CompactRows`, `Badge` (coloured chip + hover reason), `Warning` (amber line), **`GatedButton` / `GatedSmallButton` / `GatedSelectable`** (disabled with a refusal tooltip); crew row builders | 1 per button |
| CrewRules | `Widgets/CrewRules.cs` (168) | DisplayHelpers, Production, EntityCard, FleetWindow | Logic and wording only (crew lines, refusals) | — |
| PowerRing (+ PowerEta, PowerHeadroom, PowerStorage, PowerRingStyle, PowerTotals, ColonyPowerTotals, ShipPowerTotals) | `Widgets/PowerRing.cs` (418) + ~600 | CMW Summary "Power", EntityCard, FleetWindow, Power tabs | Supply ring (green / amber / red), inner headroom ring OR charge-time half-rings, battery bar; hover gives words | **Click toggles the inner-ring style** (1, `:380-385`) |
| ColonyPowerPriority / ShipPowerPriority | (100 / 87) | ColonyPowerDisplay, ShipPowerDisplay | Logic for the drag-reorder priority list | drag |
| DeltaVRing | `Widgets/DeltaVRing.cs` (133) | EntityCard, FleetWindow summary | Δv ring + inner fuel ring; centre text; hover | — |
| RadialIndicator | `Widgets/RadialIndicator.cs` (56) | EntityCard, PowerRing, DeltaVRing | Generic ring gauge: centre text, label, tooltip | — |
| Finances (+ LifeSupportRows) | `Widgets/Finances.cs` (245) | `Finances.Draw` → LedgerWindow (`:58`); text helpers → HUD Selector, CMW Summary power | Red "Funds negative" banner (blocked spending); table: Last wage bill, Payroll, Staff wages, Tax income, Bid reserve, Running costs, Owed this month, Next payday, Days until broke (hover explanations) | read-only |
| DesignFilterWidget | `Widgets/DesignFilterWidget.cs` (344) | Production New Job only | Category combo (when more than 1), Type combo, Search + `x`, Hide obsolete | 2 per combo, 1 clear / checkbox. Reusable for the designer and Construction, but not used there |
| DotSlider (+ DotSliderMath) | (270 + 308) | HUD TimeControl, Helpers, NewGameMenu, SettingsWindow | Single-value slider (float / int / double / log), click-jump, drag, **ctrl-click to type**, disabled gap region with tooltip | drag / K:Ctrl |
| SurveyProgressTree | `Widgets/SurveyProgressTree.cs` (423) | EntityCard geo survey (`:712`) | Forking node graph Unsurveyed → Surface → Crust / Infra → Seabed / Mantle; node hover = status | hover |
| SurveyProgressBar | `Widgets/SurveyProgressBar.cs` (129) | **no callers** (dead) | Pip-and-bar stages | — |
| OrderRowProgress | `Widgets/OrderRowProgress.cs` (36) | FleetWindow (`:3714`), OrdersListWindow (`:150`) | Subtle progress fill behind an order label | — |
| ReorderDrop | `Widgets/ReorderDrop.cs` (64) | Construction queue, Production jobs, PowerBars.Rows | Insertion line for a drag-drop reorder | drag |
| ResultModal | `Widgets/ResultModal.cs` (98) | only DevTools (Client.Host DamageReplayWindow) | Modal with Ok / Cancel or custom buttons | 1 |
| TextModal | `Widgets/TextModal.cs` (71) | SystemViewPreferences "New View Preference" (`:323`) | Text input, Ok / Cancel | 1 |
| TutorialHighlight | `Widgets/TutorialHighlight.cs` (167) | Production (New Job, design combo, design rows, Queue), IndustrySeat, MarketSeat, Warehouse sliders, HUD Selector | Pulsing outline on the tutorial target path | — |
| FileDialog (+ FileDialogLogic, Selection, ConfirmState) | (490 + 525 + 134 + 95) | Menus/SaveGame, Menus/LoadGame | See the table below | double-click or Enter to open; 2 to save over |
| TabItem | `Widgets/TabItem.cs` (22) | SettingsWindow (`:85`) | `BeginTabItem` with flags and no close button (SetSelected). **Duplicated privately in CMW `:57-61`** | — |
| Window | `Widgets/Window.cs` (233) | everywhere | Begin / End / Scope wrapper with debug titles | — |
| ImageButton | `Widgets/ImageButton.cs` (98) | TimeControl, ToolBar, EntityCard, MainMenu, EntityUIWindowSelector | Texture button | 1 |
| PeakedLabelUi / Draw | (318 + 92) | WarehouseRangeSlider, designer min / max slider | Value-tag layout with pointer peaks | — |
| WarehouseRangeSlider | (486) | Warehouse (D1) | 4-handle range | drag / K:Ctrl / double-click |

**FileDialog contents:**
- A sidebar of location buttons (tooltips).
- **Up** and a path line.
- A sortable table: **Name / Modified / Size**.
- Click to select; Shift for a range, Ctrl to toggle; double-click to open; Enter.
- **Show all files** checkbox.
- **Delete** (confirm modal, which lists the files).
- File name input; **Save / Load**; **Cancel**.
- An **Overwrite?** modal.

---

### F. Other items in scope

| Item | File (lines) | Host / entry | Player UI? | Contents |
|---|---|---|---|---|
| FeedbackWindow (+ Logic, Commands, Capture, Service…) | `Feedback/FeedbackWindow.cs` (320) | K:F8 (`PulsarMainWindow.cs:213`), main menu "Send Feedback... (F8)" (`MainMenuItems.cs:145`), on quit (`TryHoldQuit`) | yes | Report text (multiline), Contact, **Screenshot** checkbox + thumbnail, **Attach savegame** checkbox (disabled when not possible), include note. Buttons **Send / Cancel**; exit mode **Send / Skip / Don't ask again**. Toast overlay after sending. Depth: 1 to open (F8), type, 1 to send |
| SizesDemo | `Demos/SizesDemo.cs` (217) | Settings → debug "Show Sizes Demo" checkbox (`SettingsWindow.cs:374-378`) | dev only | ImGui size and cursor measurement readouts |
| PortraitPicker | `Interface/Portraits/PortraitPicker.cs` (305) | PortraitBuilderWindow, PortraitRenderer | **no ImGui** (pure layer / palette pick logic, RNG) | — |
| TechTreeGraph | `Interface/TechTree/TechTreeGraph.cs` (759) | Client.Host DevTools TechTreeVisualizerWindow; tests | **no player UI** (graph model: nodes, levels, cost, unlocks, cycles, search) | Could back a player tech tree |
| SmGalaxyBrowserModel / SmPreviewMapModel | `Interface/SmGalaxy/*` (272 / 184) | GalaxyWindow (`:83-234`), SmSystemPreviewMapWindow, Rendering/SmPreviewMapView | **no ImGui** (SM galaxy and preview data models) | — |

---

### G. Cross-cutting observations

1. **Refusal or feedback display is implemented about 9 ways.** There is CommandRefusalNotice (Construction, Upgrade, Cargo install), JobQueueRefusal, and one static `_pendingRefusal/_pendingReady` copy in each of IndustrySeatDisplay, MarketSeatDisplay, RecycleDisplay, MissingInputsPanel and WarehouseTabDisplay. Commands like Cancel job, Market Set/Remove, Intel, Contract and Buy crew show nothing on refusal.
2. **Commit metaphors differ for similar edits:**
   - Workforce: field + Apply
   - Crew market: draft + Update listing
   - Market listing: fields + Set
   - Intel: field + checkbox + Set
   - Warehouse: drag, commits on release
   - Recycle: qty + button
3. **Destructive actions have no confirmation:** cancel a production job (`x`), remove a construction job (`X`), Unseat, Remove listing, Run markets / Balance / Stockpile orders. The only confirms are in FileDialog.
4. **Hidden interactions:**
   - Right-click context menus are the only way to Install, Move to Storage, or Destroy (and Destroy does nothing).
   - Shift-click on the reorder arrows.
   - Ctrl / double-click / Alt on sliders.
   - Clicking a power ring toggles its style.
   - The Claim-haul button depends on the globally selected ship.
5. **Hover-only key info:** a job's missing resources (Production Status cell), layout lot details, cargo mass and escrow, satisfaction breakdown, chart OHLC.
6. **The same data appears in several places, each with its own format:**
   - Stock appears in the Summary Stockpile (Quantity / Volume), Warehouse (Stock / Queued), Market (Stock fact), Mining (Stockpile) and Production (Available).
   - Minerals appear in Mining (A6) and EntityCard (B3), with different columns.
   - Seat controls appear on Production / Market and again on Staffing.
   - Temperature appears twice on the Summary.
7. **Misfiled content:** population needs and satisfaction under Workforce; supply standing orders in the Market toolbar; Intel trading at the bottom of Market while hauls are on Shipping; relocation listings on Shipping, not Market.
8. **Table versus text-run inconsistency.** Recycle, Shipping and RefitSection use SameLine text runs, while siblings use tables. Construction uses a table per queue row.
9. **Permanent explanatory paragraphs take space:** Warehouse (`:70`), Market supply (`:284`), Crew market (`:101`), Recycle (`:37`), Construction (`:348`). A "?" hover would be lighter.
10. **Long labels with entity names:** "Upgrade <LineName>", "Queue the job to <Line>", "Queue upgrade to <Design>", "Claim with <Ship>".

---

### H. Summary table

| Display | Host | # info items | # actions | Max click depth | Worst offenders |
|---|---|---|---|---|---|
| ColonyProductionDisplay | CMW → Production | ~30 | ~28 | 4-6 (queue job 4, refit 4-6) | Queue job = 4 clicks; costs at depth 3; missing-resources hover-only; dead pin click; per-line button rows; launch pads scrolled away |
| ColonyConstructionDisplay | CMW → Construction; FleetWindow → Construction | 9 | 8 | 2 | Table per row; no confirm on X |
| ColonyWorkforceDisplay | CMW → Workforce | ~35 | 6 | 1 | Welfare data misfiled; one long unsectioned scroll; shared count for 3 buttons |
| ColonyCrewMarketDisplay | CMW → Staffing → Crew market | ~13 | 6 | 2 | Buried at the bottom of Staffing; draft + Update metaphor; duplicate Reason column |
| ColonyLayoutDisplay | CMW → Layout | 4 + hover | 5 | 1 | All detail hover-only; no link to installations |
| ColonyMiningDisplay | CMW → Mining | 8 | 1 | 1 | Unlabelled "Yours / Body"; duplicate stockpile; text-only pointer to Production |
| ColonyInfoDBDisplay | CMW → Summary → Colony → Population | 2 | 1 | 1 | Nested header in a header |
| AtmosphereDBDisplay | CMW → Summary; EntityCard | 4+gases | 1 | 1 | Temperature duplicated on Summary |
| RecycleDisplay | CMW → Production → Recycle | 7 | 3 | 1 | Unaligned text runs; second recycle model vs Warehouse |
| IndustrySeat / MarketSeat | Production / Market strips; Staffing headers | 3 each | 3 each | 2-3 (seat via chooser) | Duplicated code and placement; no Unseat confirm |
| MissingInputsPanel | Production footer (disabled) | 4 cols | 2 | — | Feature off |
| CargoStorageDBDisplay | CMW → Summary → Stockpile; FleetWindow ship Summary → Cargo | 9 | 3 | 3 (Install) | Stores collapsed by default; right-click only; Destroy no-op; "escro" typo |
| ComponentInstancesDBDisplay | CMW → Summary → Installations | 3 | 2 | 2 | Right-click only; Destroy no-op |
| MineralsDBDisplay | EntityCard → Minerals (closed) | 3 cols + notes | 1 | 1 | Different columns from Mining |
| IntelDisplay | CMW → Market → Intel (closed); EntityCard / tooltips OfferLine | 4 cols | 7 | 4 (Add intel) | Hung under Market; split from hauls |
| ShippingDisplay | CMW → Shipping | 9 | 3 | 1 | Hidden PrimaryEntity precondition; text runs |
| MarketTabDisplay (+Chart) | CMW → Market | ~30 | ~22 | 2 (Appraise / Set) | Extreme density (5 displays stacked); duplicate listing editor vs Warehouse; supply orders in toolbar; 6 date fields |
| MarketAppraisalDisplay | Appraisal window from Market | 9 rows × 3 + inputs | 1 | 2 | Only reachable from Market |
| MarketBarsDisplay | CMW → Market (foreign) | 1 | 5 | 5 | Good combo duplicates list selection |
| PriceIntelDisplay | CMW → Market → Price intel (closed) | 5 cols × 2 tables | 3 | 2 | Closed header; fixed 230 px box |
| WarehouseTabDisplay (+slider stack) | CMW → Warehouse | ~10 per row + fill | ~10 | 2 (category); drag | One tall slider per item; hidden gestures; label mismatch; permanent paragraph |
| PowerBars / CrewBars | Power tabs, Production, Staffing, Fleet | n/a | expand, drag | 1 | — |
| PowerRing / DeltaVRing / RadialIndicator | Summary, EntityCard, Fleet | n/a | toggle | 1 | Click-to-toggle style undiscoverable |
| Finances | LedgerWindow | 10 | 0 | 0 | — |
| DesignFilterWidget | Production New Job | — | 5 | 2 | Used only once |
| FileDialog | Save / Load menus | 3 cols | ~10 | 2 | — |
| FeedbackWindow | F8 / main menu / quit | — | 6 | 1 + type | — |

---

### I. Reusable building blocks already in the codebase

- **`PowerBars.Rows` / `PowerRow`** (`Widgets/PowerBars.cs:372`): compact list rows with chip, name, value, % share, inline bar and trailing status. Detail shows on hover and as a click-expand, with optional drag reorder. A good generic "status row" for summaries such as staffing, launch pads and stock.
- **`PowerBars.StackedBar` / `Storage` / `InlineBar`**: proportional composition bars with hover.
- **`CrewBars.GatedButton` / `GatedSmallButton` / `GatedSelectable`** (`Widgets/CrewBars.cs:454-513`): a button disabled by a refusal string, with the reason on hover. This could replace the dozen hand-rolled `BeginDisabled` + `IsItemHovered(AllowWhenDisabled)` blocks.
- **`CrewBars.Badge` / `Warning`**: inline status chips and amber warning lines.
- **`CommandRefusalNotice` + `CommandRefusalNoticeDisplay.Draw`**: a per-owner refusal line from a command task. It is the candidate to replace the 5 static `_pendingRefusal` copies.
- **`ReorderDrop.Target`**: drag-drop reorder with an insertion line (already shared by 3 lists).
- **`DesignFilterWidget`**: category / type / search / hide-obsolete filter bar, generic over `DesignFilterEntry`.
- **`MarketTabDisplay.Segment`** (`:1057`): a segmented toggle button (Compare, Candles / Line, ranges). It is private but easy to lift.
- **Fact boxes** (`MarketTabDisplay.DrawFacts`, `:608`): wrapping KPI tiles with label, value and colour.
- **`MarketChart.Draw`**: candle and line chart with hover tooltip, compare series and index mode.
- **`RadialIndicator` / `PowerRing` / `DeltaVRing`**: compact radial gauges with centre text and tooltip, suitable for summary dashboards.
- **`SurveyProgressTree`** (and the unused **`SurveyProgressBar`**): staged-progress visuals.
- **`WarehouseRangeSlider` + `PeakedLabelUi`**: a multi-handle range slider with value tags and type-in. **`DotSlider`**: single-value slider with ctrl-click typing and gap regions.
- **`DisplayHelpers.Header` / `PrintRow` / `DescriptiveTooltip`**: section header, label/value row and rich tooltip (used across these displays).
- **`ResearchWindow.FitText` + name tooltip** (used by Market and Crew market): truncate with the full name on hover.
- **`Finances.Row` / `ColonyWorkforceDisplay.SummaryRow` / `ColonyCrewMarketDisplay.ValueCell`**: three near-identical label/value-with-tooltip table rows. Consolidate them into one.
- **`TabItem.Begin`** (flags-only tab with SetSelected): CMW has its own copy. Use the shared one for deep-linking to a tab, which the 2-click goal needs.
- **`TutorialHighlight.Item` path targeting**: already models "what opens what" (toolbar → tab → button), so it is useful for auditing click paths.
- **`HeadCardWindow.PortraitClick` + `PortraitRenderer`**: a clickable person portrait for any seat.
- **`PersonAssignmentWindow.Present`**: a shared person chooser for any seat.
- **`FileDialog`**: a full list / table + multi-select + confirm-modal pattern.
- **`Window.Scope`**: a disposable window wrapper.

---

