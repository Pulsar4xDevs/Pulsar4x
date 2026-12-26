# Bridge and command levels: Ship Bridge and Flag Bridge

Status: **finalized rules, 18 Dec 2026; built on `bridge-levels-1219`.** The first draft (2026-12-18, branch `ai-goals-review-1218`) proposed one five-level ladder (Automated, Helm, Ship, Well, System) read from one bridge part's Command Span. Jon replaced it with the Ship Bridge / Flag Bridge split below. Where this doc and the draft differ, this doc wins. Build status is in section 7.

Update, 25 Dec 2026: a Ship Bridge is now a room with a Captain seat, and a room with none is an operations room, which keeps the ship at Helm but takes no captain. See [officer seats](../design/officer-seats.md).

Update, 25 Dec 2026 (2): the `ship-command` template is now named "Command Room" and has no Console Space, and the separate `flag-bridge` template ("Flag Bridge / CIC") is gone. A Flag Bridge is a Command Room with a rated Flag Deck, with or without a Captain seat. It counts as a room for the wreck rule: a ship that loses its captain's bridge but keeps a Flag Bridge drops to Helm and is not wrecked, which replaces the last paragraph of 3.6. Sections 3, 4 and 7 are left as they were built.

Jon's ask: "not quite happy with the levels of bridge thing too we need to go over the rules and make it more.. solid, less arbitrary and confusing." The aim is **micro to macro**: the player earns delegation as the empire grows. Early on the player plots each ship by hand; later captains, and then flag officers, take goals and coordination.

Paths are relative to `Pulsar4X/`. Section 1 line numbers are for commit `03d3f09b5` (DamageBranch, before this build). Related docs: `docs/design/agents-and-goals.md` ("Command span (the gate)", decisions 2–4), `docs/plans/damage-crew-requirements-notes.md`, `docs/plans/officer-comms.md`, `docs/plans/thrumbrood.md`, `docs/plans/wrecks-salvage-spec.md`.

---

## 1. Rules before this build (for reference)

Three things together acted as the "level". None was called a level in the code.

### 1.1 The bridge part (hardware span)
- Template `ship-command`, "Ship Bridge" (`GameData/basemod/TemplateFiles/storage.json:1069`). Its controls were **Command Span** (an enum pick from `GameEngine.People.ShipCommandSpan`, `MaxFormula "3"`) and **Console Space** (1–20, default 5). Officer Slots = `Max(2, Floor(Console/2))`.
- The span was stored as an `AdminLevel` through a quadratic, `8x − 2x²`: Body 0 → 0 (`Ship`), Well 1 → 6 (`Planet`), System 2 → 8 (`System`). `CommandSpan.FromAdminLevel` folded the 11 values back to 3 (`GameEngine/Engine/Orders/CommandSpan.cs:29-34`).
- Stock bridges (`GameData/scenarios/warp-tech-start/designs/componentDesigns.json:813-850`): `default-design-Cockpit` "Shuttle Bridge" (Body), `default-design-bridge-well` "Ship Command Bridge" (Well), `default-design-bridge-system` "Fleet Command Bridge" (System).
- A ship's hardware span was the widest seat on its bridges (`CommandSpan.Of`, `:39-52`). A fleet read its flagship's bridge.

### 1.2 The captain (chair and rank)
- **Empty chair** (`ShipInfoDB.CommanderID < 0`): no goals; the player plots actions. Refusal: "This ship has no captain. Plot an action instead." (`GameEngine/Api/CommandTranslator.cs:1439-1449`).
- **Rank clipped the span**: ranks 1–3 Body, 4–5 Well, 6+ System (`CommandSpan.RankSpan`, `:55-62`). **Fleet ceiling**: every fleet above with a flagship capped the unit (`ParentCeiling`, `:97-111`).
- `AssignCaptain` did not check rank (`CommandTranslator.cs:2128`).

### 1.3 No bridge (automated)
- `ShipCrew.Automated`: a ship with at least one part and no `AdminSpaceAtb` part (`GameEngine/Ships/ShipCrew.cs:223-226`). No crew, no captain, no life support.

### 1.4 Reach
| Span | Survey fan-out (fleet goals) | Trade and haul reach (`GameEngine/Logistics/LogisticsSpan.cs:18-26`) |
|---|---|---|
| Body | the target only | the well |
| Well | target plus direct children (`CommandSpan.Expand`) | the system |
| System | target plus all descendants | the system plus one known jump (`Neighbor`) |

### 1.5 Where each rule was checked
- Automated refused moves through a `ShipActionCommands` set (`CommandTranslator.cs:1480-1485`, checked in `Translate`, `:202-204`), and goals through `RejectGoalWithoutCaptain` (13 commands). Plotted survey, plotted jump, load, unload, wait and queued move goods were **not** checked for automated ships.
- Fleet logistics planners skipped captainless ships (`MoveGoodsPlan.cs:358`, `DeliverShipmentPlan.cs:342`, `FleetBootstrapPlan.cs:153`, `MigrationPlanner.cs:437`); `FleetParcel` did not.
- The client kept its own copy of the rules (`Pulsar4X.Client/Interface/Widgets/CrewRules.cs`), and most Fleet-window submits discarded the result (`SubmitFleetCommand`).

### 1.6 Damage and wrecks (Salvage & Wrecks, already on DamageBranch)
- `Wrecks.StateOf` counts any mounted part where `ShipCrew.IsBridge(design)` (an `AdminSpaceAtb` part) is true (`GameEngine/Salvage/Wrecks.cs:81-88`). `Wrecks.WreckReason` (`:95-109`) wrecks a ship whose last bridge is destroyed, whose power supply is all destroyed, whose crew are all dead, or whose last part is gone. `DamageResultApplier` calls it after every hit (`GameEngine/Damage/DamageResultApplier.cs:49`, `:110`).
- A disabled bridge (`ComponentInstance.IsWorking` false) kept its full span.

### 1.7 AI and creatures
- NPC standing fleet goals skipped the translator (`GameEngine/Factions/FactionFactory.cs`, Strata Survey and Lode Mining).
- Thrumbrood creatures are ships with organs and no bridge, so they counted as automated.

## 2. What was arbitrary, inconsistent or confusing (from the draft, still true before this build)

1. Three ladders (bridge, rank, parent fleet) and two more states (empty chair, no bridge), with no single name.
2. The span changed little a player could see: a single ship's survey covered one body whatever its bridge.
3. Trade reached one step further than survey, with nothing saying so.
4. The API was looser than the UI for automated ships (plotted survey, jump, load, unload, wait, move goods).
5. No single gate: `ShipActionCommands`, `RejectGoalWithoutCaptain` and one-off checks.
6. Silent refusals: most Fleet-window orders discarded the `CommandResult`.
7. Automated ships in fleets were treated four ways (survey/mine/move/parcel follow; MoveGoods/Deliver/Bootstrap/migration skip).
8. A fleet ignored its flagship's empty chair.
9. "Automated" had three definitions (engine, two projector copies).
10. Damage hardly mattered: a disabled bridge kept its span.
11. Names did not match (Body/Well/System vs Shuttle/Ship Command/Fleet Command).
12. The designer hid the level.
13. Storage was indirect (a quadratic into an 11-value enum).
14. Translator Well reach and planner Well reach differed.
15. The AI went around the rules.

## 3. Jon's finalized rules (18 Dec 2026)

### 3.1 Two bridges, two officers
| Part | Officer | What it gives |
|---|---|---|
| **Ship Bridge** (template `ship-command`, an `AdminSpaceAtb` part) | **Captain** (`ShipInfoDB.CommanderID`) | runs that one ship |
| **Flag Bridge / CIC** (`FlagBridgeAtb`, optional) | **Flag Officer** (`FlagBridgeDB.FlagOfficerID`) | macro fleet / taskforce goals with reach **Well → System → Sector**, and **hub-and-spoke logistics networks** |

A Flag Bridge is fitted on a **flagship**, or on an orbital **station or depot** that acts as the fleet's **HQ**. A flagship has **two seats**: its Ship Captain and its Flag Officer.

### 3.2 The command level
Every ship and fleet has one **command level**, computed in one place (`CommandGate.StateOf`), with the reason that limits it and the fix:

| Level | Who | It can be told to |
|---|---|---|
| **Automated** | a ship with no Ship Bridge | nothing of its own. It follows **fleet hand-downs from a Flag Bridge** and uses **fire control**. Housekeeping always works (cargo transfer where it is, refit, scrap, rename, crew). Outside a fleet run by a Flag Bridge it takes nothing of its own. |
| **Helm** | a working Ship Bridge, **empty chair** (or every Ship Bridge disabled) | plotted micro actions only: move, warp, circularise, plotted survey of the body it is at, plotted jump, load, unload, wait. The queue runs as plotted and never replans. |
| **Ship** | Ship Bridge + **Captain** | self-contained ship goals: single-body survey, point-to-point / local-well trade, mine, refuel, move-to and similar single-ship goals |
| **Well** | working **Flag Bridge** + **Flag Officer** | fleet goals over a body and its moons; logistics across the system; hub-and-spoke |
| **System** | System-rated Flag Bridge + Flag Officer of rank 6+ | fleet goals over the whole system; logistics one known jump beyond |
| **Sector** | Sector-rated Flag Bridge + Flag Officer of rank 8+ | fleet goals over the system and its neighbours one known jump away; logistics two known jumps |

- A **ship's** own level is Automated, Helm or Ship; a ship that carries its own working Flag Bridge and Flag Officer takes its flag level for its own goals too (a fleet of one).
- A **fleet's** level is its Flag Bridge's level when the flagship (or the fleet's HQ) has a working Flag Bridge with a Flag Officer seated. Without one the fleet **drops to its individual Ship Bridges**: its level is its flagship's own level (Ship with a captain, Helm without), or Ship when it has no flagship. Each ship then runs on its own captain, and the fleet takes only Ship-reach goals.
- Every fleet above a unit with a flagship still caps it (the parent ceiling, unchanged).

### 3.3 Reach: survey and trade side by side
Trade and haul reach is **one step wider** than survey reach at the same level, because trade connects two endpoints:

| Level | Survey and patrol reach | Trade and haul reach |
|---|---|---|
| Ship | this body | this well |
| Well | this well | this system |
| System | this system | this system + one known jump |
| Sector | this system + one known jump | this system + two known jumps |

The Fleet window and the ship panel show both columns.

### 3.4 Flag Officer rank
A Flag Bridge is rated Well, System or Sector. Ranks: **Well: any rank; System: rank 6+; Sector: rank 8+.** An under-ranked officer **may be seated**; the fleet's reach is then capped at the officer's rank, and the UI says why: "Fleet reach: Well, limited by Flag Officer rank 3; needs rank 6 for System."

### 3.5 Flag Officer autofill
A checkbox on the flag (Fleet window, "Flag Officer fills captains") lets the Flag Officer **autofill the officer seats under them**: the flagship's own captain seat and the captains of the fleet's member ships. Default choice: fill only empty chairs, from the faction's unassigned Navy officers, highest rank first (ties by id); never unseat an officer the player seated, and never move an officer between ships. Built: it runs when ticked, and again whenever the chairs under the Flag Officer change by command (a Flag Officer seated, the flagship set, a ship moved into the fleet, an HQ named). It does not run every engine tick: a chair emptied by damage or death is filled at the next such command or by unticking and ticking the box.

### 3.6 Bridge damage: disabled vs destroyed
| Event | Ship Bridge | Flag Bridge |
|---|---|---|
| **Disabled** (`IsWorking` false, fixable by repair) | that ship drops to **Helm** until repaired | the fleet drops to its **individual Ship Bridges** (no fleet goals until it works again) |
| **Destroyed** (part removed) | the **last** Ship Bridge destroyed makes the ship a **wreck** (Salvage & Wrecks, unchanged) | the fleet drops to its individual Ship Bridges; the ship is **not** wrecked if it still has a working Ship Bridge; the Flag Officer is unseated when the last Flag Bridge goes |

A Flag Bridge is never counted as a Ship Bridge for the wreck trigger: a pure Flag Bridge module carries no `AdminSpaceAtb`, so `Wrecks.StateOf` never sees it. A ship whose Ship Bridge is gone is wrecked even if a Flag Bridge remains. The other wreck triggers (all power supply, all crew, last part) are unchanged.

### 3.7 Thrumbrood
Creatures have their own **mind level** instead of bridges and captains: **larva = Ship, stage 8 and up = Well, queen = System**. They need no captain and are never treated as automated bridgeless ships by the gate. Their own AI (eating wrecks, combat, queen rivalry) is unchanged.

### 3.8 One gate: `CommandGate`
- `CommandGate.Check(unit, OrderKind) → GateResult (Allowed, Cause, Fix)` in the engine (`GameEngine/Engine/Orders/CommandGate.cs`). Order kinds: **Plotted** (needs Helm), **ShipGoal** (needs Ship), **FleetGoal** (needs Well: a Flag Bridge), **FireControl** and **Housekeeping** (always). `CommandGate.KindOf(command)` maps every translator command type to its kind.
- The **translator** calls the gate first for every ship and fleet command (closes the API holes). `ShipActionCommands` is gone; `RejectGoalWithoutCaptain` asks the gate.
- The **projector** puts the gate's answer for each kind on every ship and fleet snapshot (`Command`), so the **UI** greys from it, and the **AI** (NPC standing goals) asks the same gate.
- **Every refusal names its cause and a fix**, and the Fleet window shows the result of every submit.

### 3.9 Hub-and-spoke logistics
A fleet with a working Flag Bridge can be given a **hub** colony: `FleetHubAndSpokeCommand(fleet, hub)` sets a `FleetHub` goal whose planner runs the fleet's freighters between the hub and every own colony (the spokes) inside the fleet's trade reach, using the existing freighter contracts (`FleetFreighter` haul lines), hub first. It is a FleetGoal, so a fleet without a working Flag Bridge is refused with the fix.

### 3.10 Stations and depots as HQ
`SetFleetHeadquartersCommand(fleet, hq)` names an own ship (a station or depot hull; anything with a Flag Bridge) as the fleet's HQ. When the fleet's flagship has no working Flag Bridge, the HQ's Flag Bridge and Flag Officer give the fleet its level, as long as the HQ is in the fleet's system.

## 4. Data and stock parts
- `ship-command` ("Ship Bridge") no longer has a Command Span; it has **Flag Deck** (None / Well / System / Sector). With None it is a plain Ship Bridge; with a rating it is a combined bridge: a Ship Bridge **and** a Flag Bridge in one part (destroying it destroys both).
- New template **`flag-bridge`**, "Flag Bridge / CIC": a pure flag module (`FlagBridgeAtb`, no `AdminSpaceAtb`), **Flag Reach** Well / System / Sector and Console Space.
- Stock designs: `default-design-Cockpit` "Ship Bridge" and `default-design-bridge-well` "Ship Command Bridge" are plain Ship Bridges; `default-design-bridge-system` "Fleet Command Bridge" is a combined Ship Bridge + System Flag Bridge (so existing flagship designs keep a flag). New stock modules: `default-design-flag-bridge-well` "Flag Bridge", `default-design-cic-system` "Fleet CIC", `default-design-cic-sector` "Sector CIC".
- `AdminSpaceAtb` is always `AdminLevel.Ship` on ships now; `ShipCommandSpan` is kept only so old designs load.

## 5. Migration notes (as built)
1. `CommandGate` + `CommandLevel` + `FlagBridgeAtb`/`FlagBridgeDB`; `CommandSpan.Effective` and `LogisticsSpan.Of` read the gate's level (survey and trade reach).
2. Translator gate first; `ShipActionCommands` removed; fleet logistics commands are FleetGoals.
3. Planners: `CommandGate.FollowsFleet` decides who takes a hand-down: automated members only from a working Flag Bridge; logistics planners take captained ships, and any member when the fleet has a working Flag Bridge.
4. Damage: disabled Ship Bridge → Helm; disabled/destroyed Flag Bridge → individual Ship Bridges; wreck triggers unchanged and Flag Bridges excluded.
5. Commands: `AssignFlagOfficerCommand`, `SetFlagAutofillCommand`, `SetFleetHeadquartersCommand`, `FleetHubAndSpokeCommand`.
6. Projector and Fleet window: command badge, survey vs trade reach, flag line with the rank limit, autofill checkbox, every submit's result shown.
7. Tests: `BridgeLevelsTests`, `CommandGateTests`; tests that read reach from `AdminSpaceDB` seats now fit a Flag Bridge.

## 6. Open questions with answers
1. **One ladder with five levels?** Replaced by Jon: Ship Bridge / Flag Bridge split, levels Automated, Helm, Ship, Well, System, Sector (3.2).
2. **Automated ships in a fleet: every hand-down?** Jon: they follow hand-downs from a **Flag Bridge** only, cargo included; in a fleet without one they take nothing.
3. **Single captained ship fans out at Well/System?** Answered by the split: a lone captained ship is Ship level (one body). Only a ship with its own Flag Bridge + Flag Officer fans out.
4. **Keep trade one step wider?** Jon: yes, shown side by side (3.3).
5. **Refuse an under-ranked officer?** Jon: no; seat them, cap the reach at the rank and say why (3.4).
6. **Disabled bridge → Helm?** Jon: yes for a Ship Bridge; a disabled Flag Bridge drops the fleet to its Ship Bridges.
7. **Last bridge destroyed: what happens?** Jon: the ship is a wreck (Salvage & Wrecks); the captain goes with the wreck as Salvage already decides.
8. **Fire control on automated ships?** Jon: yes.
9. **Thrumbrood levels?** Jon: larva Ship, stage 8+ Well, queen System; no captain.
10. **Stock bridge names?** Default: ids kept; see section 4.
11. **Refuse a bridgeless design with engines?** Default: no; the designer only notes it.
12. **Colony admin levels in this ladder?** Default: no.
13. **Bigger bridges for capital ships?** Default: no; Console Space sets officer slots.
14. **Fleet ceiling on plotted actions?** Default: no; the ceiling caps goal reach only.
15. **(new) Sector:** the game has no sector object. Default: Sector survey reach = this system + systems one known jump away; Sector trade reach = two known jumps. Survey fan-out itself stays inside the target's system (the reach check admits a target in a neighbouring system).
16. **(new) Flag Officer's berth and life support:** default: the Flag Officer is not counted in crew, berths or life support (only the captain is).

## 7. Build status (bridge-levels-1219)

Built 2026-12-19; the job report is `/home/se5a/grokbot-jobs/bridge-levels-1219/REPORT.md`.

Built:
- `CommandGate` (`GameEngine/Engine/Orders/CommandGate.cs`): levels, order kinds, the command map, every refusal with a cause and a fix, the UI state (`StateOf`: line and limit), autofill.
- `FlagBridgeAtb` / `FlagBridgeDB`; the `flag-bridge` template ("Flag Bridge / CIC"); the `ship-command` template's "Flag Deck" property (a combined Ship + Flag bridge); stock Ship Bridge, Flag Bridge (Well), Fleet CIC (System), Sector CIC; the warp-tech `bridge-system` design carries a System Flag Deck.
- Reach from the gate: survey and trade reach side by side; Sector trade reach is two known jumps (`CommandSpanKind.Sector`).
- The translator asks the gate first for every ship and fleet command; new commands `AssignFlagOfficer`, `SetFlagAutofill`, `SetFleetHeadquarters`, `FleetHubAndSpoke`.
- Planner hand-down rules (`FollowsFleet`, `TakesLogisticsHandDown`); NPC standing goals ask the gate.
- Damage: a disabled Ship Bridge drops a ship to Helm; a disabled or destroyed Flag Bridge drops the fleet to its ships' own bridges; the wreck rule counts Ship Bridges only.
- Thrumbrood mind levels; a creature is never automated and takes no player orders.
- `CommandView` on ship and fleet snapshots; the Fleet window's command rows (level, survey / trade reach, limited by, Flag Bridge, Flag Officer chooser, "Flag Officer fills captains") and a notice for every submit's refusal.
- HQ: a fleet may name an own ship or station with a Flag Bridge in the same system; it runs the fleet when the flagship has no working flag.
- Hub-and-spoke: `FleetHubAndSpoke` freights between the hub colony and every own colony in trade reach, the hub at one end of every run (the fleet freighter parcel limited to the hub's pairs).
- Tests: `BridgeLevelsTests`, `CommandGateTests`; older tests moved to the new rules (`BridgeTestKit`).

Left for later:
- Survey fan-out across systems at Sector reach (the reach check admits a neighbouring system; fan-out stays in the target's system).
- Hub-and-spoke routing smarter than the parcel's pairing; no spoke-to-spoke trips, no schedules.
- A station hull type: an HQ today is any own ship or station entity with a Flag Bridge part.
- The ship designer's Command row (level and reach of the design).
- The Flag Officer's berth and life support (decision 16).
- Autofill on every tick (see 3.5).
