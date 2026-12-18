# Dense information and shallow navigation: research for the Pulsar4X UI redesign

Scope: methods for showing a lot of information clearly and reaching any action or fact in two clicks or fewer, applied to a Dear ImGui 4X game. The game has one desktop window, a zoomable system map behind everything, and floating windows on top.

Source marks: **[V]** means I fetched the page on 2026-12-17 and confirmed the content cited. **[S]** means search results confirmed the page and its gist, but the page itself would not load (Paradox forums, the Bloomberg site and the EU4 wiki block automated fetches). Unmarked items are standard references cited from knowledge.

---

## 1. Theory of dense information displays

### 1.1 Tufte: data-ink, small multiples, micro/macro readings
- **Statement:** Spend most of the ink on data. Remove frames, heavy borders, backgrounds and decoration that carry no information. Repeat one small chart many times (small multiples) so the eye compares like with like. A good dense display works both at a glance (macro) and up close (micro).
- **Why it matters:** Density is not the enemy. Clutter is. Tufte argues that more data per square inch is easier to read when non-data ink is removed and the layout makes comparison easy.
- **Source:** Tufte, *The Visual Display of Quantitative Information* (data-ink ratio, small multiples, high-resolution displays). https://www.edwardtufte.com/book/the-visual-display-of-quantitative-information/ [V]. Micro/macro readings come from *Envisioning Information* (1990), chapter 2.
- **Pulsar4X:** Turn off ImGui's default window borders, child-window frames and nested `CollapsingHeader` boxes inside data panels. Use spacing and one thin rule instead. Replace the colony list's per-colony tabs with a small-multiples grid: one row per colony, the same columns every time (population, growth, power balance, top shortage, build queue ETA). The macro reading is the colour pattern down the column. The micro reading is the number in the cell.

### 1.2 Sparklines
- **Statement:** "A sparkline is a small intense, simple, word-sized graphic with typographic resolution" that sits inline in text or table cells.
- **Why it matters:** A trend fits in the space of a number. Whether a stockpile is rising or falling matters more than the current value, and a sparkline shows it with no extra click.
- **Source:** Tufte, "Sparkline theory and practice" (2004). https://www.edwardtufte.com/notebook/sparkline-theory-and-practice-edward-tufte/ [V]
- **Pulsar4X:** Put a 60x14 px sparkline beside every stock in the warehouse, every price on the market tab, every ledger balance, and every colony's population. ImPlot ships a ready `Sparkline()` helper drawn inside table cells in its demo (implot_demo.cpp, "Tables" demo) [V]. The engine needs a small ring buffer of history per tracked value. That is a data change, so ask first.

### 1.3 Stephen Few: dashboards for at-a-glance monitoring, bullet graphs
- **Statement:** A dashboard is "the most important information needed to achieve one or more objectives, consolidated on a single screen so it can be monitored at a glance". Fitting it onto one screen without clutter is the hard part. Gauges and traffic lights waste space. The bullet graph shows a value against a target and qualitative bands in a small strip.
- **Why it matters:** Few's first pitfall is "exceeding the boundaries of a single screen". Scrolling or tabbing to see status defeats monitoring, which is exactly the nested-tab problem.
- **Sources:** Few, "Common Pitfalls in Dashboard Design" (2006; copies via search) [S]. "Why Most Dashboards Fail" (2007), https://blogs.ischool.berkeley.edu/i247s13/files/2013/02/WhyMostDashboardsFail.pdf [S]. "Bullet Graph Design Specification", https://www.perceptualedge.com/articles/misc/Bullet_Graph_Design_Spec.pdf [V: PDF exists]. Book: *Information Dashboard Design* (2nd ed., 2013).
- **Pulsar4X:** Each colony needs a one-screen summary: the colony header in the detail panel. Use bullet graphs for power (generation against demand, with a band for reserve), workforce (employed against available), and storage (used against capacity, with warning bands). Use one bar per metric, not a pie or gauge. The faction-wide equivalent is a status strip (section 4.5).

### 1.4 Shneiderman: "overview first, zoom and filter, then details on demand"
- **Statement:** The Visual Information-Seeking Mantra has seven tasks: overview, zoom, filter, details-on-demand, relate, history, extract.
- **Why it matters:** It gives an order for every screen. Show the whole set first. Let the user narrow it. Open detail only for the item they pick. Pulsar4X windows often open on detail (a tab of one sub-system) with no overview.
- **Source:** Shneiderman, "The Eyes Have It: A Task by Data Type Taxonomy for Information Visualizations", IEEE Symposium on Visual Languages 1996. https://www.cs.umd.edu/~ben/papers/Shneiderman1996eyes.pdf (PDF exists; text not machine-extracted).
- **Pulsar4X:** The system map is the spatial overview. Each list (colonies, fleets, ships, research) needs a table-shaped overview with a filter box, and a detail pane that fills when a row is clicked. "Relate" means hyperlinks between entities (section 4.8). "History" means back/forward on the detail pane.

### 1.5 Progressive disclosure, and its two-level limit
- **Statement:** Show the few most important options first and put specialised ones on a secondary level, with a clearly labelled trigger.
- **Why it matters:** NN/g states plainly that "designs that go beyond 2 disclosure levels typically have low usability because users often get lost when moving between the levels". If more is needed, add several secondary displays, each reached directly from the primary, instead of a third level.
- **Source:** Jakob Nielsen, "Progressive Disclosure", NN/g. https://www.nngroup.com/articles/progressive-disclosure/ [V]
- **Pulsar4X:** This is the research basis for the two-click goal. Window → tab → sub-tab → tree → popup is four or five levels. Rule: primary = the panel header and summary. Secondary = one set of sibling sections or tabs, each reachable from the primary. Use no tab inside a tab. Rarely-used configuration goes in a popup or a tooltip on the field, never a third tab level.

### 1.6 Information scent and foraging
- **Statement:** Users choose where to click by an imperfect estimate of what they will find ("scent"). Labels carry most of it. Vague labels ("Info", "Misc", "Details", "Learn more") have none.
- **Why it matters:** Two clicks only helps if the first click is the right one. Poor scent produces exploration clicks, which is what deep nesting feels like.
- **Source:** Raluca Budiu, "Information Scent: How Users Decide Where to Go Next", NN/g. https://www.nngroup.com/articles/information-scent/ [V]. Background: Pirolli and Card, "Information Foraging" (Psychological Review, 1999).
- **Pulsar4X:** Audit every tab and button label. Rename generic tabs ("General", "Info", "Other") to their contents ("Power & workforce"). Show a preview number on the trigger itself: a tab titled "Construction (3)" or "Mining ▲2 short" carries scent. A collapsed section header should show its key value ("Warehouse — 82% full").

### 1.7 Gestalt grouping and visual hierarchy
- **Statement:** Proximity is the strongest grouping cue and outweighs colour or shape. Hierarchy comes from contrast, scale and grouping. NN/g suggests about three type sizes, at most a few contrast treatments, sparing containers, and a squint test.
- **Why it matters:** ImGui's default look gives every widget the same weight: same font, same frame, same spacing. Without deliberate hierarchy, a dense window reads as a wall.
- **Sources:** Aurora Harley, "Proximity Principle in Visual Design", NN/g. https://www.nngroup.com/articles/gestalt-proximity/ [V]. Kelley Gordon, "Visual Hierarchy in UX: Definition", NN/g. https://www.nngroup.com/articles/visual-hierarchy-ux-definition/ [V]
- **Pulsar4X:** Load two or three font sizes (title, body, small or dim) and use them consistently. Separate groups with vertical space (`ImGui::Dummy` or `Spacing`) and one `SeparatorText` header rather than boxes inside boxes. Show labels in a dim colour and values in full brightness, so the eye lands on the values. Run the squint test on each redesigned window using screenshots from the existing autotest harness.

### 1.8 Pre-attentive attributes
- **Statement:** Colour (hue and intensity), form (size, length, shape, orientation, added marks), motion (flicker) and 2D position are noticed in under about 250 ms, before conscious search. Ware calls choosing which attribute encodes which data "the most significant step".
- **Why it matters:** In a dense table, the cells that need action should pop out without reading. Every other use of the same attributes adds noise and weakens that signal.
- **Source:** "Preattentive Visual Properties and How to Use Them in Information Visualization", IxDF. https://ixdf.org/literature/article/preattentive-visual-properties-and-how-to-use-them-in-information-visualization [V]. Primary: Colin Ware, *Information Visualization: Perception for Design*.
- **Pulsar4X:** Reserve saturated hue for state that needs action. Use length (inline bars) for quantities and position (column order) for priority. Reserve motion (a slow pulse) for new, unacknowledged critical alerts only. Never animate decoration.

---

## 2. Professional high-density interfaces

### 2.1 ISA-101 / high-performance HMI (process control, SCADA)
- **Statement:** Show *information* (a value in context of its limits), not raw data. Keep normal states muted and grey, and use saturated colour only for abnormal conditions ("alarm colors are not used for non-alarm purposes"). Show values as analog indicators with normal and alarm bands. Embed trends. Organise displays into four levels: L1 plant overview (no controls), L2 unit (most controls), L3 equipment detail, L4 diagnostics.
- **Why it matters:** Operators monitor hundreds of values and must spot the one going wrong. This is the same job as a player monitoring 30 colonies. A 2009 EPRI simulator study found HPHMI graphics significantly improved operator performance.
- **Sources:** Bill Hollifield et al., "The High Performance HMI", ISA. https://www.isa.org/web/acom/article/the-high-performance-hmi [V]. "Going Gray: A New HMI Standard", Control.com. https://control.com/technical-articles/going-gray/ [S]. Standard: ANSI/ISA-101.01-2015. Book: Hollifield, Oliver, Nimmo and Habibi, *The High Performance HMI Handbook*.
- **Pulsar4X:** Adopt the colour philosophy outright. Text and bars are grey or neutral when normal, amber means needs attention soon, and red means failing now. Remove decorative colour in data panels, for example coloured column headers or rainbow resource names. The four levels map well: L1 = status strip + map, L2 = colony or fleet summary, L3 = a sub-system section (mining, industry), L4 = per-item breakdown tooltip. Controls live at L2/L3, as in ISA-101. The analog-indicator idea is the bullet graph (1.3).

### 2.2 Bloomberg Terminal
- **Statement:** Thousands of functions are reached by typing a short mnemonic or name into one command line with autocomplete (security + function + GO). Panels are tiled. The keyboard comes first. Layout changes are kept conservative because users rely on muscle memory.
- **Why it matters:** This is proof that a vast, deep feature set can be shallow if the entry point is search rather than menus. Bloomberg's CTO describes the approach as "hiding complexity". Its UX team treats consistency and low disruption as core values.
- **Sources:** "How Bloomberg Terminal UX designers conceal complexity", Tech at Bloomberg. https://www.bloomberg.com/company/stories/how-bloomberg-terminal-ux-designers-conceal-complexity [S]. "Consistency: More than just a buzzword", https://www.bloomberg.com/ux/2020/08/11/consistency-more-than-just-a-buzzword/ [S]. Critique: "The Impossible Bloomberg Makeover", UX Magazine. https://uxmag.com/articles/the-impossible-bloomberg-makeover [S]
- **Pulsar4X:** A command bar with entity + action grammar ("Earth build", "Fleet 3 orders", "research lasers") turns any depth into one keystroke and one Enter. Give each window a stable short code so expert players can type it.

### 2.3 Trading platforms
- **Statement:** Configurable, linked, tiled panes. Selecting a symbol in one pane drives the others (colour-linked groups). Dense tables with right-aligned monospace numbers and red/green change cells. Hotkeys for every order action.
- **Why it matters:** Linked selection gives master-detail across windows with zero clicks: pick a row and every linked pane updates.
- **Source:** Common practice in platforms such as Thinkorswim, TWS and TradingView's linked "symbol sync" (not fetched).
- **Pulsar4X:** The "selected entity" already exists in client state. Every open panel that shows a colony, fleet or ship can follow it unless pinned. That is how a linked group works.

### 2.4 Air traffic control and cockpit displays
- **Statement:** Data blocks are attached to the object on the radar or map. Alerts are tiered (warning, caution, advisory) with colour and sound reserved by tier. Cockpits use a "dark and quiet" philosophy, where nothing lit means nothing wrong. Master caution lights show the problem and its location.
- **Why it matters:** Information lives where the object is, so it needs no window. Silence when normal makes exceptions visible.
- **Source:** FAA Human Factors Design Standard (HF-STD-001) on alerting and colour coding. https://hf.tc.faa.gov/hfds/ (not fetched). The "dark cockpit" convention is standard Airbus practice.
- **Pulsar4X:** Map labels on ships and colonies can carry a compact data block at mid zoom (fuel %, ETA, order icon) and stay hidden at far zoom. Use three alert tiers with a fixed colour each. A colony with no problems shows no badge at all.

### 2.5 EVE Online
- **Statement:** The Overview is a configurable, filterable, sortable table of everything in space, with tabbed filter presets, user-chosen columns and right-click actions on each row. Photon UI (2022–23) made column visibility, order and width persist per tab and renamed presets as "Filters".
- **Why it matters:** It shows that a single dense table with saved filters can replace many specialised windows. It also warns that Photon's larger spacing fitted fewer columns, and players complained. Do not trade density for looks.
- **Sources:** "Improving Photon UI", EVE Online news. https://www.eveonline.com/news/view/improving-photon-ui [S]. "February Update – Photon UI Full Rollout", https://www.eveonline.com/news/view/february-update-photon-ui-full-rollout [S]. Player critique: https://forums.eveonline.com/t/photon-ui-is-a-massive-downgrade-some-tips-to-improve-it/395995 [S]
- **Pulsar4X:** One "Entities" table (ships, colonies, bodies, contacts) with saved filter tabs ("My warships", "Freighters idle", "Hostile contacts") and per-tab column sets, using ImGui table settings persistence. Keep a compact density option.

### 2.6 IDEs (VS Code)
- **Statement:** One command palette holds every command, grouped by a category prefix ("Git: Commit"), with the shortcut shown beside each entry. Quick Open does fuzzy search over files. Panels dock to left, bottom and right, around a central editor that is always present. An activity bar switches the left panel's content.
- **Why it matters:** The palette doubles as a teaching tool: users see the shortcut each time they use it. The activity bar + side panel + central work area is a proven layout for heavy tools.
- **Sources:** "Command Palette", VS Code UX Guidelines. https://code.visualstudio.com/api/ux-guidelines/command-palette [V]. Rahul Vohra, "How to build a remarkable command palette", Superhuman. https://blog.superhuman.com/how-to-build-a-remarkable-command-palette/ [V]: one shortcut everywhere, every action is a command, fuzzy matching with synonyms, shortcut hints, context-boosted ranking.
- **Pulsar4X:** The map is the "editor". An activity-bar strip of icons on the left switches the outliner's content (Colonies, Fleets, Research, Economy, Logs). Ctrl+K or `/` opens a palette of commands named "Category: Verb noun" ("Colony: Open Earth industry", "Fleet: Set orders…"), each showing its hotkey.

### 2.7 Spreadsheets
- **Statement:** Frozen header rows and columns, sort and filter per column, conditional formatting, right-aligned numbers, and users who build their own views.
- **Why it matters:** 4X players already build spreadsheets for these games. Aurora is often described as having an "Excel-like" UI. The trouble is not the grid itself but grids hidden behind tabs, with no sorting, linking or formatting.
- **Source:** Reddit r/4Xgaming thread "Is Aurora 4X good?" (2025), via redlib mirror. https://redlib.ssps.io/r/4Xgaming/comments/1ic7ksq/is_aurora_4x_good [S]
- **Pulsar4X:** Every list becomes a real `ImGui::BeginTable` with sort, freeze, hide and reorder (section 6). Don't apologise for grids. Make them good grids.

---

## 3. Strategy and 4X precedent

### 3.1 Aurora 4X: the anti-example
- **Praise and criticism:** Players love the depth, but the interface is the most cited complaint: "unhelpful to user-hostile", "Excel-like", "designed by a sadist". The criticism is about many windows each with many tabs, facts about one entity spread across several windows, and little linking between them. The C# rewrite moved from VB6 tabbed forms to separate windows but kept the per-window tab sprawl.
- **Sources:** Aurora forum, "Just a game review". https://aurora4x.com/t/just-a-game-review/552 [S]. Reddit thread above [S]. Community manual, "What is Aurora". https://erikevenson.github.io/aurora-manual/1-introduction/1.1-what-is-aurora.html [S]
- **Pulsar4X:** Pulsar4X's structure descends from Aurora. The lesson is to keep the simulation depth and break the window → tab → sub-tab chain. One entity gets one detail view, and the views link to each other.

### 3.2 Stellaris: the outliner
- **Praise and criticism:** Its tooltips, icons and galaxy map are widely praised (PC Gamer). The outliner, a permanent right-side list of planets, fleets and starbases, is the main way around the game. Paradox's UX designer noted it was the part of the UI players most wanted improved: it grew long and scroll-heavy as features were added. The fix (patch 3.10.2, and the console edition's tabs) was customisable outliner tabs. Players also made "Tiny Outliner" mods for compactness.
- **Sources:** Tom Senior, "Why I love Stellaris' slick interface", PC Gamer, 2017. https://www.pcgamer.com/why-i-love-stellaris-slick-interface [V]. "Stellaris Dev Diary #154 – UX Design in Stellaris". https://forum.paradoxplaza.com/forum/threads/stellaris-dev-diary-154-ux-design-in-stellaris.1244013/ [S]. "Stellaris Console Edition Dev Diary #78 – Outliner Improvements". https://admin-forum.paradoxplaza.com/forum/developer-diary/stellaris-console-edition-development-diary-78-outliner-improvements.1803094 [S]
- **Pulsar4X:** Make a persistent outliner from the start, but plan for scale: collapsible groups with count and alert badges, user-pinnable items, filter tabs, and a compact row height. Each row shows one key status glyph so the outliner works as a monitor, not only as navigation.

### 3.3 Europa Universalis IV and Victoria 3: alerts, nested tooltips, ledger
- **Praise and criticism:** EU4's row of alert icons at the top of the screen shows only actionable problems (idle colonist, overlimit, rebels). Clicking one jumps to the fix. Its Ledger is a big set of sortable tables, valuable but disliked for being disconnected from the main UI. Victoria 3 built its UX on nested tooltips for game concepts and "detailed breakdowns of numbers", with selectable lock modes (timer lock or action lock). Its 1.2 UX patch tuned notifications, which the team estimates cut notifications by about 50% for most countries. It also added a Message Settings window (per-type display and auto-pause), outliner pinning of goods and characters, direct links from map panels to building detail, sortable and groupable trade routes, and rebindable hotkeys.
- **Sources:** "Victoria 3 Dev Diary #74 – UX Improvements". https://www.paradoxinteractive.com/games/victoria-3/news/dev-diary-74-ux-improvements [V]. "Victoria 3 Dev Diary #29 – User Experience". https://forum.paradoxplaza.com/forum/developer-diary/victoria-3-dev-diary-29-user-experience.1506484/ [S]. EU4 wiki "User interface". https://eu4.paradoxwikis.com/User_interface [S: blocked]
- **Pulsar4X:** (a) An alert bar of actionable problems only, each one a link to the panel and section that fixes it. (b) Per-type alert settings: show, show and pause, or hide. (c) Every computed number (output, price, growth) gets a breakdown tooltip listing its modifiers. This is the L4 detail. (d) The ledger should not be a separate island. Each row links to the colony or ship that caused it.

### 3.4 Crusader Kings III: nested hyperlink tooltips
- **Praise and criticism:** In CK3, terms inside tooltips are themselves hoverable, so tooltips open further tooltips. A middle-click "action lock" pins a tooltip for players who know the game. It is widely credited with making a very opaque game learnable. Critics point to fragility (move one pixel and the chain closes) and depth, and suggest a limit of two or three levels.
- **Sources:** "The Crusader Kings 3 team is working hard to make the game easier to learn", PC Gamer. https://www.pcgamer.com/the-crusader-kings-3-team-is-working-hard-to-make-the-game-easier-to-learn [S]. Philip Ardeljan, "Tooltips in tooltips" (2020). https://philip.design/blog/tooltips-in-tooltips [V]
- **Pulsar4X:** ImGui can do this. A tooltip is a window, and `BeginItemTooltip` inside it works. Pin on a key (hold Alt or middle-click) by turning the tooltip into a small movable popup. Allow two levels. Use it for glossary terms (Δv, "jump point", "mass driver") and number breakdowns. This removes many "help" tabs.

### 3.5 Distant Worlds 2
- **Praise and criticism:** Praised for streamlined at-a-glance info and very deep per-system automation toggles, which reduce how much UI the player must visit. Criticised for over-automation hiding cause and effect, and for "lack of navigable and informative tooltips".
- **Sources:** Wargamer review. https://www.wargamer.com/distant-worlds-2/review [S]. Backloggd entry. https://backloggd.com/games/distant-worlds-2/ [S]
- **Pulsar4X:** Pair automation toggles with transparency. An automated system shows a one-line "what it did and why" in its section, linked to the log.

### 3.6 Terra Invicta
- **Praise and criticism:** Reviewers call the UI "obtuse and disorganized" and "a constant friction point", citing spreadsheets that cannot sort important columns and key mechanics hidden behind a small tooltip.
- **Source:** PC Gamer review. https://www.pcgamer.com/games/strategy/terra-invicta-review [S]
- **Pulsar4X:** Make every table column sortable by default. Never hide a decision-critical value only in a tooltip. Tooltips are for *why*, not *what*.

### 3.7 Factorio (alt-mode), Oxygen Not Included (overlays)
- **Praise and criticism:** Factorio's Alt mode overlays each machine's recipe or contents on the world with one toggle key. There is no window: information appears in place. ONI offers about a dozen overlays (oxygen, power, temperature, pipes…) on F-keys and corner icons, each recolouring the world for one question. Players asked for less clutter in the overlay chooser.
- **Sources:** GameSpot user review describing Alt mode. https://gamespot.com/factorio/user-reviews/2200-12832145/ [S]. Factorio FFF #397. https://factorio.com/blog/post/fff-397 (not fetched). ONI wiki, "Overlays". https://oxygennotincluded.wiki.gg/wiki/Overlays [S]
- **Pulsar4X:** Map overlays ("map modes") on F-keys answer questions without opening windows: supply/shortage per colony, fuel range of selected fleet, sensor coverage, trade routes, ownership. One hotkey toggles an "info" detail layer on map labels, like Alt mode.

### 3.8 Dwarf Fortress (Steam edition)
- **Praise and criticism:** The 2022 rework added mouse support, icons, tooltips and a tutorial, and was widely praised as making the game playable. PC Gamer's review also notes "the new UI struggles to accommodate every aspect of this bottomless game".
- **Sources:** PC Gamer, "Dwarf Fortress review". https://www.pcgamer.com/dwarf-fortress-review/ [S]. "How Tarn Adams upgraded and optimized Dwarf Fortress for its official Steam release", Game Developer. https://www.gamedeveloper.com/programming/how-tarn-adams-upgraded-and-optimized-dwarf-fortress-for-its-official-steam-release [S]
- **Pulsar4X:** Even a celebrated rework leaves long-tail features awkward. Design the shell (outliner, palette, alerts, detail pane) so that any feature can be reached through search and links even before its own panel is polished.

### 3.9 Kerbal Space Program: maneuver nodes
- **Praise and criticism:** The maneuver node is a direct-manipulation gizmo on the orbit line (prograde, normal and radial handles). The predicted orbit updates live, and Δv, burn time and time-to-node show beside the navball. The wiki admits dragging is hard to control precisely. Popular mods (Precise Maneuver, Maneuver Node Evolved) add numeric fields and adjustable sensitivity.
- **Source:** KSP Wiki, "Maneuver node". https://wiki.kerbalspaceprogram.com/wiki/Maneuver_node [S]
- **Pulsar4X:** For the orbital planner, combine a map gizmo for rough placement with a compact numeric panel (Δv per axis with drag-sliders and step buttons, burn time, ETA, resulting Ap/Pe) for precision. Show the result on the map, not in a separate window.

### 3.10 RimWorld
- **Praise and criticism:** The Work tab is a single pawn-by-job grid of priorities, and the Schedule and Assign tabs are similar grids. One matrix replaces per-character windows. The bottom tab bar is one click from the main screen.
- **Source:** RimWorld Wiki, "Work". https://rimworldwiki.com/wiki/Work (not fetched)
- **Pulsar4X:** Use matrix editors for many-to-many settings: colony × mineral mining priority, ship class × auto-refuel rules, colony × good market policy. One grid replaces N windows.

### 3.11 General strategy-UI guidance
- **Statement:** Keep commands, resources and orders together in one information pane. Expose hotkeys for nearly everything and show them in the UI. Alert on off-screen events. Layer detail rather than overload.
- **Source:** Josh Bycer, "UI Strategy Game Design Dos and Don'ts", Game Developer, 2015. https://www.gamedeveloper.com/design/ui-strategy-game-design-dos-and-don-ts [V]. Also "The three layers of control in strategy games". https://www.gamedeveloper.com/design/the-three-layers-of-control-in-strategy-games- [S]. I found no GDC talk dedicated to 4X UI. The GDC 2011 "Strategy Games: The Next Move" panel is general.

---

## 4. Navigation patterns that reach anything in two clicks or fewer

Click budget: "from the main screen" = map visible, no windows open. Hotkeys and typing count as zero clicks.

### 4.1 Persistent outliner or sidebar
- **What:** An always-visible list of the player's things (colonies, fleets, research slots), grouped, with status badges.
- **Clicks:** 1 to open an entity's detail, 2 to reach a section within it.
- **Source:** Stellaris (3.2) and Vic3 pinning (3.3).
- **Pulsar4X:** Left edge, collapsible to an icon strip. Groups: Colonies, Fleets, Ships (unassigned), Research, Pinned. Each row: name, one status glyph, one key number.

### 4.2 Command palette and omnibox
- **What:** One hotkey opens a fuzzy-search box over entities *and* commands.
- **Clicks:** 0 (type + Enter).
- **Sources:** VS Code and Superhuman (2.6). Bloomberg (2.2).
- **Pulsar4X:** Results come in three kinds. Entities ("Mars", "Fleet Alpha") open detail. Panel sections ("Earth › Mining") open that section directly. Commands ("Pause", "Toggle supply overlay") execute. Each row shows its hotkey. History and recency ranking go first.

### 4.3 Hotkeys with discoverable hints
- **What:** A key for each top-level panel and frequent action, printed in tooltips, menu items and the palette.
- **Source:** Bycer (3.11). Vic3 rebindable keys (3.3).
- **Pulsar4X:** F1–F8 for top-level views (Colonies, Fleets, Research, Economy, Designs, Log…), number keys for overlays, and a held-key overlay that shows all bindings. ImGui 1.90+ has `ImGui::Shortcut()` with routing and `SetNextItemShortcut()`, so shortcuts and their hint text can come from one table.

### 4.4 Contextual right-click and inline actions
- **What:** Right-click on a map object, outliner row or table row gives the actions for that entity. Frequent actions appear as small buttons on hover in the row.
- **Clicks:** 2 (right-click, choose).
- **Source:** EVE Overview right-click menus (2.5).
- **Pulsar4X:** Every entity reference anywhere (map, table, log line) opens the same context menu, built by one function per entity type. That single function is one call site per type, not a framework.

### 4.5 Status strip and alert bar that link to the fix
- **What:** A top strip with faction totals (credits, research rate, date and speed) and a row of alert icons with counts. Clicking an alert opens the panel and section that resolves it, with the item highlighted.
- **Clicks:** 1.
- **Sources:** EU4 alerts. Vic3 message settings (3.3). ISA-101 L1 overview (2.1).
- **Pulsar4X:** Possible alerts include "3 colonies short of minerals", "2 fleets idle", "research slot empty", "construction queue empty", "ship low fuel". If an alert covers several targets, the first click opens a filtered table and the second goes to the item. Track acknowledgement state so handled alerts go quiet.

### 4.6 Master-detail
- **What:** List on one side, detail of the selected item beside it, in the same frame.
- **Clicks:** 1 to switch item without losing place.
- **Source:** Standard pattern. Trading-platform linked panes (2.3).
- **Pulsar4X:** The detail pane keeps the *same section* when switching between entities of the same type. With Mining open on Earth, clicking Mars shows Mars mining. That makes comparison 1 click and avoids re-navigating.

### 4.7 Docked and tiled layout versus floating windows
- **What:** Docking gives predictable positions and no hunting for overlapped windows. Floating windows are flexible but drift, overlap and hide the map.
- **Source:** Dear ImGui Docking wiki. https://github.com/ocornut/imgui/wiki/Docking [V]
- **Pulsar4X:** Use a dockspace over the main viewport with `ImGuiDockNodeFlags_PassthruCentralNode`, so the map stays visible and interactive in the centre. Build the default layout (left outliner, right detail, bottom log) once with DockBuilder. Players can still undock any window. Save layouts via `SaveIniSettingsToMemory`/`LoadIniSettingsFromMemory`, as there is no public layout API, as the wiki notes.

### 4.8 Hyperlinked entities, breadcrumbs, history
- **What:** Every entity name is a link to its detail. The detail pane shows a breadcrumb ("Sol › Earth › Industry") and has back and forward.
- **Source:** CK3 hyperlinks (3.4). Shneiderman's "relate" and "history" (1.4).
- **Pulsar4X:** One `EntityLink(entity)` widget: coloured text, hover shows a summary tooltip, click selects and opens, right-click opens the context menu. Use it in logs, ledger rows, order lists and cargo manifests. Use Alt+Left/Right or the mouse back button for history.

### 4.9 Pinning and favourites
- **What:** Pin any entity or section to the outliner or the status strip, and pin a detail pane so it stops following selection.
- **Source:** Vic3 outliner pinning (3.3). Stellaris custom outliner tabs (3.2).
- **Pulsar4X:** A pin icon in every detail-pane header and on every section header. Pinned sections appear as watch tiles in a "Pinned" outliner group, for example "Earth › Power" showing its bullet graph.

### 4.10 Map overlays (lenses) and in-place data
- **What:** Answer spatial questions on the map rather than in windows.
- **Source:** ONI, Factorio, Vic3 map modes (3.3, 3.7).
- **Pulsar4X:** See 3.7. Overlays cost zero clicks with a hotkey and one click with the overlay buttons.

---

## 5. Designing dense tables and lists

| Practice | Rule | Source / note | Pulsar4X application |
|---|---|---|---|
| Alignment | Text left, numbers right, decimals aligned. Header aligns like its column. | Standard typographic practice. Few, *Show Me the Numbers*. | Right-align with `ImGui::SetCursorPosX(cellRight - CalcTextSize(text).x)`. Use a monospace or tabular-figure font for numeric columns. |
| Number format | Fixed precision per column. Thousands separators or SI suffixes (k, M, G). Unit in the header, not in each cell. | Tufte data-ink | "Mass (kt)" header, cells "12.4". One formatting function per unit type. Never mix "1200000 kg" and "1.2 kt" in one column. |
| Zebra vs rules | Light zebra or row hover for wide tables. Avoid full grids. Use vertical rules only between column groups. | NN/g, "Data Tables: Four Major User Tasks". https://www.nngroup.com/articles/data-tables/ [V] | `ImGuiTableFlags_RowBg` + `BordersInnerV` off + hover highlight. Use `BordersOuterH` only. |
| Sticky headers | Freeze header row and identity column when scrolling. | NN/g Data Tables [V] | `TableSetupScrollFreeze(1, 1)`. |
| Sorting | Every column sortable. Sensible default sort, for example "most urgent first". Show the sort indicator. | NN/g Data Tables. Terra Invicta critique (3.6). | `ImGuiTableFlags_Sortable | SortMulti`, read `TableGetSortSpecs()`, sort a cached index list only when `SpecsDirty` is set. |
| Filtering | Visible filter box above the table. Active filters clearly shown and clearable. | NN/g Data Tables [V] | `ImGuiTextFilter` plus toggle chips ("Only shortages", "Only mine"). |
| Column choice | Order by importance. Keep related columns together. Let users hide columns. | NN/g Data Tables [V]. EVE per-tab columns (2.5). | `ImGuiTableFlags_Hideable | Reorderable`. Use `ImGuiTableColumnFlags_DefaultHide` for secondary columns. ImGui persists the choice in the ini. |
| Inline graphics | A sparkline for trend. A bar in the cell for magnitude or fill fraction. | Tufte (1.2). Few bullet graphs (1.3). | ImPlot sparkline or `ImDrawList::AddRectFilled` bar behind the number. |
| Conditional format | Colour only abnormal cells, ISA-style. Use the same three tiers everywhere. Add a glyph as well as colour for colour-blind players. | ISA-101 (2.1). NN/g hierarchy (1.7). | Shortage cell = amber text + "▼". Normal = default text. |
| Grouping | Group rows (by system, by fleet) with collapsible group headers carrying subtotals. | Vic3 trade-route grouping (3.3) | Tree node rows inside the table (`ImGuiTreeNodeFlags_SpanAllColumns`). Group header row shows sums. |
| Row density | Compact by default (about 1.2× font height). Offer a comfortable option. Do not inflate spacing for looks. | EVE Photon backlash (2.5) | Lower `CellPadding.y` and `ItemSpacing.y` per table via `PushStyleVar`. |
| Large lists | Virtualise rows. | ImGui tables issue (6) | `ImGuiListClipper` inside the table. |
| Row actions | Hover-revealed inline buttons and right-click menu. Double-click opens detail. | 4.4 | Use `Selectable` with `SpanAllColumns` as the row hit target. |

---

## 6. Dear ImGui practice

- **Docking branch.** `DockSpaceOverViewport` with a passthru central node keeps the map visible. DockBuilder (in `imgui_internal.h`, described by its author as unfinished and due for redesign) builds the default layout. Layout save and load go through the ini-settings functions. Source: Docking wiki. https://github.com/ocornut/imgui/wiki/Docking [V]
- **Tables API (1.80+).** Sorting (your code sorts, the API supplies specs), frozen rows and columns, resize, hide (context menu on the header), reorder, saved settings, the clipper, and any widget in a cell. Source: "Tables API" announcement, ocornut/imgui #3740. https://github.com/ocornut/imgui/issues/3740 [V]
- **Multi-viewport.** Windows can be dragged out to OS windows or other monitors. This suits second-monitor dashboards (colony table on monitor 2). Caveats: coordinates switch to desktop space, behaviour on Linux/X11 varies with the window manager, and it does not work on Wayland. With an SDL3 backend this is supported, but treat it as optional and off by default. Source: https://github.com/ocornut/imgui/wiki/Multi-Viewports [V]
- **Dense ImGui tools to study.** Tracy profiler (timeline + many sortable tables + find zone), RemedyBG (debugger watch panes), and engine editors such as Lumix. Source: "Software using Dear ImGui" wiki. https://github.com/ocornut/imgui/wiki/Software-using-dear-imgui [V]. Tracy repo: https://github.com/wolfpld/tracy [V]. ImPlot (GPU-accelerated plots, sparkline-in-table demo): https://github.com/epezent/implot [V]
- **What immediate mode makes easy.** Context menus anywhere (`BeginPopupContextItem`), tooltips on any item, nested tooltips, conditional formatting per cell, and redrawing live data every frame. That matches the project rule to resolve data fresh each frame.
- **What it makes hard, and how to handle it.**
  - *Sorting cost.* Sorting thousands of rows each frame is wasteful. Keep the sorted index list as UI state and re-sort only when `SortSpecs.SpecsDirty` is set or the row set changes. That is UI state, not cached game data, so it fits the immediate-mode rule.
  - *Navigation state.* Selected entity, active section, history stack and pins are explicit UI state in one client-side place, so links, palette, alerts and outliner all drive the same "navigate to (entity, section)" call.
  - *Stable IDs.* Use `PushID(entityId)` for rows so selection and open-state survive re-sorting.
  - *Pinned tooltips.* ImGui tooltips cannot take focus. To pin, open a regular popup or a small window at the tooltip position on a key press.
  - *Fonts.* Hierarchy needs two or three sizes. Load them at start-up, and with the 1.92 dynamic-font changes check that the version in use supports `PushFont(font, size)`.

---

## 7. Design principles for the Pulsar4X UI redesign

1. **No nested tabs. Two levels in any panel.** Level 1 is the panel's summary header. Level 2 is one row of sibling sections or tabs. Anything deeper becomes a tooltip, a popup editor, or its own linked entity view. (NN/g progressive disclosure)
2. **One navigation call.** Every entry point (outliner, palette, alert, hyperlink, map click, hotkey) resolves to the same `(entity, section)` target, so any new feature is reachable from all of them at once.
3. **Every entity name is a link.** It works the same everywhere: hover shows a summary, click opens, right-click lists actions. Logs, ledger, orders and cargo lists stop being dead text.
4. **Overview first, as a table.** Each domain (colonies, fleets, ships, designs, research, markets) opens to a sortable and filterable table of all items, never to one item's sub-tab. Detail sits beside it (master-detail) and keeps its section when the selection changes.
5. **Grey when normal, colour when abnormal.** Use three fixed alert tiers (info, warning, critical), each with a colour plus a glyph, and use those colours for nothing else. Data panels carry no decorative colour. (ISA-101)
6. **Show values against their limits.** Stocks against capacity, power against demand, workforce against need, fuel against the range to home. Use bullet bars and fill bars, not bare numbers. (HPHMI analog indicators, Few)
7. **Show trend next to level.** Any stock, price, balance or population that changes over time gets a sparkline or a ▲▼ rate in the same cell. (Tufte)
8. **Alerts are actionable and link to the fix.** Only conditions the player can act on raise an alert. One click on it navigates to the panel and section with the item highlighted. Each type can be set to show, show and pause, or hide. Handled alerts go quiet. (EU4, Vic3)
9. **The map is the canvas. Keep it visible.** Use a docked frame around a passthru centre. Spatial questions get map overlays on hotkeys, not windows. Map labels gain a data block at mid zoom. (ATC, ONI, Factorio)
10. **Keyboard reaches everything in zero clicks.** A command palette over entities, sections and commands, with fuzzy match and synonyms. F-keys for top-level views. Every hotkey shown in tooltips and palette rows. (VS Code, Superhuman, Bloomberg)
11. **Labels carry scent.** No "General", "Info" or "Misc" tabs. Section headers and tab titles show a count or key value ("Construction (3)", "Warehouse 82%"). (Information scent)
12. **Explain numbers on hover. Never hide a number only on hover.** Decision-critical values are always visible. Tooltips give the breakdown (modifiers, sources) and glossary terms, nested to two levels at most and pinnable with a key. (CK3, Vic3, Terra Invicta critique)
13. **Every list is a proper table.** Right-aligned numbers with units in the header. Sticky header. Sortable, hideable and reorderable columns with saved settings. Filter box. Compact rows. Row hover and context menu. (NN/g, ImGui tables)
14. **Use matrices for many-to-many settings.** Colony × mineral, colony × good policy, and ship class × rule are edited in one grid, not N windows. (RimWorld)
15. **Group with space, not boxes.** Three font sizes, dim labels and bright values, `SeparatorText` headers, no frames inside frames. Pass the squint test. (Gestalt, NN/g hierarchy)
16. **Pinning instead of more windows.** Any section can be pinned as a watch tile in the outliner. Any detail pane can be pinned so it stops following selection. Players build their own dashboard. (Vic3, Stellaris)
17. **Automation must be visible.** Any automated subsystem shows what it last did and why, in one line linked to the log. (Distant Worlds 2 critique)
18. **Direct manipulation plus numbers for spatial planning.** Orbital manoeuvres use a map gizmo for rough placement and a numeric panel for precision, with the predicted result drawn live on the map. (KSP and its mods)
19. **Keep density and stable positions.** Don't add spacing for looks. Keep a compact default. Once the layout is set, change positions rarely, because players build muscle memory. (EVE Photon backlash, Bloomberg consistency)

---

## 8. Candidate navigation architectures

### A. "IDE frame": left outliner + right detail + bottom log + top status/alert strip + command palette
Left: activity-bar icons switch the outliner (Colonies, Fleets, Research, Economy, Designs, Pinned). Right: a docked detail pane for the selected entity, with a header summary and one row of section tabs. Bottom: a collapsible event log with hyperlinks. Top: a status strip (date, speed, credits, research) and alert icons. Map in the passthru centre. Ctrl+K palette.
- **Pros:** Every target is reachable in two clicks (outliner row → section tab) or zero (palette). Predictable positions. The map stays visible. It maps directly onto ImGui docking. It is a familiar pattern for players of Paradox games and IDE users.
- **Cons:** It permanently uses horizontal space, so it needs collapse-to-icons. Wide tables (colony overview, ledger) do not fit the right pane and need a "wide mode" (below). Building the docking layout is a one-off cost.

### B. "Map-centric with drawers": map full-screen, edge drawers that slide over it, palette and alert bar
Nothing docked by default. Hotkeys or edge buttons open a left drawer (outliner) or a right drawer (detail) over the map. Drawers auto-close on map click unless pinned.
- **Pros:** Most map space. Clean first impression. Good for the manoeuvre and combat views.
- **Cons:** One more click (open the drawer) on many paths, which breaks the budget without hotkeys. Monitoring is weaker because the outliner is hidden by default. Drawer state is more custom code than docking.

### C. "Overview screens + map" (Aurora/Ledger style, done well)
Full-screen tabular "screens" (Colonies, Fleets, Economy, Research) on F-keys, each a master-detail table, with Esc back to the map. Plus the alert bar and palette.
- **Pros:** Ideal for dense cross-entity comparison and spreadsheet-style management. Simple to build: each screen is one big table + detail. Wide tables fit.
- **Cons:** It hides the map, so it loses spatial context. Switching modes is jarring. It risks recreating the "Aurora window" feel if screens grow tabs.

### D. Hybrid (recommended for evaluation): A as the default, with C's screens as a "wide mode" of the same panels
The outliner and detail pane are as in A. Any domain's overview table can expand to fill the centre over the map (F-key or a button on the outliner group header) and collapses back with Esc. Both modes use the same navigation call and the same section names, so links and alerts work identically. Floating and undocked windows stay allowed, and multi-viewport is an optional extra for second monitors.
- **Pros:** It covers both monitoring (A) and bulk management (C). Two clicks hold everywhere. One navigation model.
- **Cons:** More states to design and test. It needs care so that "wide" and "pane" versions of a table don't diverge (render the same table function at two widths).

Choosing among these changes the written design and game behaviour. It is a decision for the project owner. The research supports D or A, not B, given the two-click goal and the amount of monitoring a 4X game needs.
