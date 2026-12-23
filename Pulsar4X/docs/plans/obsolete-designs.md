# Obsolete designs (backlog item 32)

Status: slice 1 (engine) built 2026-12-06. Slice 2 (UI) built 2026-12-07. Slice 3 (follow-up: more pickers, refit and upgrade refusal, designer warning) built 2026-12-07. Automatic removal (engine) built 2026-12-07 after Jon's decision of that day.

Jon, 6 Dec 2026: "We need a way to obsolete components, and a way to filter them out. obsolete components that have no physical components existing should be removed compleatly. Ship designs too."

## What already existed

- `ShipDesign.IsObsolete` (saved, copied by `Clone`) and `SetShipDesignObsoleteCommand`. The command could only set the flag, never clear it.
- `SaveShipDesignCommand.IsObsolete`, with "Is Obsolete?" in the ship designer and an "Obsolete" item in the design list's right-click menu. Saving a design as obsolete also cleared `IsValid`, which hid it from the build list.
- The ship designer list already hides obsolete designs (`ShipDesignWindow`). There is no "show obsolete" toggle.
- Component designs had no flag. `OrdnanceDesign.IsObsolete` exists but nothing uses it. Missiles are not covered here.

## Slice 1: engine (built)

- `ComponentDesign.IsObsolete`, saved with the faction's designs. Designs belong to one faction, so the flag does too.
- `SetShipDesignObsoleteCommand(target, designId, Obsolete = true)`: `Obsolete: false` clears the flag. The new `SetComponentDesignObsoleteCommand(target, designId, Obsolete = true)` works the same way and must command the faction itself. An unknown id is rejected with "Component design X not found." or "Ship design X not found.".
- `IsValid` on a ship design is the build rule only. Saving a design as obsolete no longer clears it, and the set command recomputes it so an old save's design shows again once it is current.
- `ObsoleteDesigns.IsObsolete(design)` and `ObsoleteDesigns.Refusal` ("That design is obsolete.") in `GameEngine/Industry/ObsoleteDesigns.cs`.
- New production is refused: `QueueIndustryJobCommand`, site-only assembly in `AddToConstructionQueueCommand`, and the engine `IndustryOrder2` NewJob (which also covers plans and NPCs that skip the translator).
- Not refused: jobs already queued (they run, can be edited, and repeat jobs keep repeating), feeder sub-jobs for a part of a non-obsolete ship design, mounting a crate that is already built, refits, upgrades, recycling, and ships already built. (Slice 3 later refuses a new refit or facility upgrade toward an obsolete design.)
- Snapshot fields: `ComponentDesignSummary.IsObsolete`, `ConstructibleItemView.IsObsolete`, `ConstructionSiteView.IsObsolete`. Obsolete designs stay in the build lists, flagged, so the client can hide or grey them. Ship designs reach the client in the faction design data (`ShipDesign.IsObsolete`).
- The server pushes producer and component-design refreshes after either set command.
- Tests: `Pulsar4X.Tests/API/ObsoleteDesignTests.cs`.

## Slice 2: UI (built)

Client files only; no engine, Server.Host or Api change.

- `Pulsar4X.Client/Interface/ObsoleteDesignUi.cs` (no ImGui): `Visible` (the hide filter), `AnyObsolete`, `Label` (adds " (obsolete)"), `ToggleLabel` ("Mark obsolete" / "Mark current"), and `ToggleComponent` / `ToggleShip`, which build the slice-1 commands with the flag flipped. The commanded entity is the session's faction.
- A "Hide obsolete" checkbox appears only when the list has an obsolete design, so a list without one looks as before. It is on by default everywhere. Shown obsolete rows are dimmed and tagged " (obsolete)".
- Component designer, design list for the selected template: right-click a design for Mark obsolete / Mark current, plus the checkbox.
- Ship designer, Existing Designs: the right-click "Obsolete" item is now Mark obsolete / Mark current (it uses `Obsolete: false` to clear), plus the checkbox. The list used to always hide obsolete designs. Toggling a design that is not selected no longer clears the editor's selection. Toggling the selected design while it stays shown updates the editor's "Is Obsolete?" box, so the next save does not undo the toggle.
- Ship designer, Available Components: the checkbox, and obsolete parts dimmed when shown. A shown obsolete part can still be added (see Open).
- Production picker (factory, refinery and shipyard lines, `ColonyProductionDisplay`): `DesignFilterWidget.HideObsolete` (default on, not cleared by `Reset`) and `DesignFilterEntry.IsObsolete`, set by `DescribeConstructible`. A shown obsolete row is greyed and cannot be picked. A design picked before it went obsolete stays selected, but its Queue button is disabled with "That design is obsolete.".
- Site-only designs (`ColonyConstructionDisplay`): the checkbox. A shown obsolete row is greyed and cannot be selected.
- Tests: `Pulsar4X.Tests/ObsoleteDesignUiTests.cs`, and one end-to-end test in `ObsoleteDesignTests` (toggle commands through the server, then the default picker filter leaves the part out of the shop line).

## Slice 3: follow-up (built)

Engine, Api and client. The engine part is two one-line refusals and two snapshot flags.

- Refit: `TranslateQueueShipRefit` (`GameEngine/Api/CommandTranslator.cs`) refuses a new refit whose `TargetDesignId` is an obsolete ship design with "That design is obsolete.". A manual refit (no target) is not refused. A refit already queued keeps running and still adopts its target when the parts match: nothing re-checks the flag after the order is queued.
- Facility upgrade: `FacilityUpgrade.Rejection` (`GameEngine/Industry/FacilityUpgrade.cs`) refuses an obsolete target, for both mount and assemble. It is the same check the translator, the queue order and the projector's `FacilityUpgradeView.Reason` use, so the upgrade picker shows the reason and its Queue button is disabled. An upgrade already in the installation queue still finishes.
- Snapshot fields: `RefitTargetView.IsObsolete` and `FacilityUpgradeView.IsObsolete` (`Pulsar4X.Api/Snapshots.cs`, set in `GameProjector`). Obsolete targets stay listed, flagged.
- Refit target picker and facility-upgrade picker (`ColonyProductionDisplay`): a "Hide obsolete" checkbox when the list has an obsolete target, on by default. Shown obsolete rows are tagged " (obsolete)", greyed, and cannot be picked. A refit target picked before it went obsolete stays selected, but Queue refit is disabled with "That design is obsolete.".
- Components reference window (`ComponentsWindow`): the checkbox (only when the faction has an obsolete component design), on by default. Shown obsolete designs are dimmed and tagged, and can still be selected: the window is read-only, so selecting only shows the details.
- Fleet bootstrap (`FleetWindow`, `BootstrapOrderList`): `FromDefaults` drops obsolete designs, so the default and "Reset to default list" offer current crates only. The crate and site-build pickers share one checkbox, on by default. Shown obsolete rows are tagged, greyed and cannot be picked (`ObsoleteDesignUi.Pick`). A crate already on the list that is later marked obsolete stays on the list, tagged (amber); it is not removed. Exception (Jon, 7 Dec 2026, "built obsolete items may ship, with a warning"; built 2026-12-07): an obsolete crate design with crates in stock at the picked source is listed even with "Hide obsolete" on, pickable, and tagged " (obsolete)" in amber with the tooltip "Obsolete: only crates already built at the source can ship; no new ones are built." (`ObsoleteDesignUi.CratesAtSource`, `ObsoleteDesignUi.BlockedCrate`). The order seals crates from source stock, so nothing new is built. Site-only designs are never in stock, so obsolete ones stay hidden. Test: `ObsoleteDesignUiTests.BootstrapPicker_ObsoleteCratesInStockAtTheSource_ArePickable_OthersStayHidden`.
- Ship designer: under the invalid-design reasons, an amber "Uses an obsolete part: X." / "Uses obsolete parts: X, Y." when the design's parts include an obsolete component design. Checked every frame, so marking a part obsolete shows it at once. Advisory: the design still saves and builds. Text from `ObsoleteDesignUi.PartsWarning` (no ImGui).
- Missiles: not covered. The only missile design picker in the build is the launcher's ordnance combo in the component designer (`ComponentDesignDisplay.GuiHintOrdnanceSelection`); the missile designer window is parked (not compiled). Nothing ever sets `OrdnanceDesign.IsObsolete`: there is no command, no UI and no snapshot field for it, so a filter on it would never hide anything. Covering missiles needs a set-obsolete command for ordnance first, which this follow-up was told not to invent. That combo also has an unrelated index bug, logged in agent-notes.
- Tests: `ShipRefitTests.TargetDesign_Obsolete_IsRefused_AndAllowedAfterMarkedCurrent`, `ShipRefitTests.TargetDesign_MarkedObsoleteAfterQueueing_TheRefitStillFinishes`, `FacilityUpgradeTests.ObsoleteTarget_IsFlaggedAndRefused_AQueuedUpgradeStillFinishes`, and the slice-3 cases in `ObsoleteDesignUiTests` (refit and upgrade filters, `Pick`, bootstrap defaults and picker, designer warning).

## Unresearched designs (built 2026-12-24)

- A design marked obsolete before its research is finished leaves the research list and the tech tree, a new research order for it is refused ("That design is obsolete."), and it comes off every lab queue. One check covers all of it: `ObsoleteDesigns.ClosesResearch(tech)`.
- Off the queue works as it does for any project: nothing is refunded and the progress stays on the project.
- Marking it current lists it again with that progress. It is not queued again by itself.
- A finished project is not affected, and the automatic removal below still deletes an obsolete unresearched design that nothing uses.
- Tests: `Pulsar4X.Tests/API/ObsoleteDesignResearchTests.cs`.

## Automatic removal (built)

Jon, 7 Dec 2026: "an obsolete component design stays until no non-obsolete ship design uses it and no physical copies exist."

- `ObsoleteDesigns.RemoveUnused(game, faction, at)` (`GameEngine/Industry/ObsoleteDesigns.cs`) deletes the faction's obsolete designs that nothing uses and returns their ids. Ship designs go first, so one removed in the same pass frees its parts.
- An obsolete ship design is kept while a ship of it exists, or a production line job, finished yard hull, launch pad or launch queue entry names it (a build, a refit's target, a scrap).
- An obsolete component design is kept while any ship design the faction still lists uses it (current, or obsolete and still kept: stricter than Jon's "non-obsolete", so a kept design never points at a deleted part), or a copy exists: installed on a ship or colony, stored or crated (loose instance) in any store or ship hold, held in a cargo transfer's escrow, named by a job (its build, an input, a refit's part, a recycle), in the installation queue, on a bootstrap order's crate or site-build list. Being queued for research does not keep it: marking it obsolete takes it off the queues (next section).
- Another faction's holding counts when it is this faction's design object; a use by id counts when the holder belongs to this faction (default design ids are shared between factions, so an NPC's courier does not keep the player's obsolete courier). Destroyed entities waiting for the next pulse do not count.
- Removal goes through every list the design was registered in: `ShipDesigns` and `IndustryDesigns` for a ship design; `InternalComponentDesigns`, `IndustryDesigns`, `CargoGoods` / `LockedCargoGoods` and its own `tech-<id>` research project (`Techs` / `LockedTechs`) for a component design. Stock rules and market rows naming a removed part are left; their readers already treat an unknown id as no item.
- When: once a game day, at 12:00 after the day's industry, launches and installation work, by `ObsoleteDesignProcessor` (a hotloop processor keyed on `ComponentInstancesDB`). The day of the last sweep is saved per faction (`FactionInfoDB.LastObsoleteSweep`), so each faction is swept once a day whichever system runs first. Not on the toggle itself: a part marked obsolete by mistake can be marked current again the same day. A ship destroyed or scrapped frees its design at the next daily sweep.
- Each removal logs `EventType.ObsoleteDesignRemoved` ("Obsolete design X removed: nothing uses it any more."). The server refreshes the faction's component designs, research and producers on it, as on research completion.
- Saved: the faction lists are the save, so a removed design stays gone after load and a kept one loads intact with its flag.
- Tests: the removal cases in `Pulsar4X.Tests/API/ObsoleteDesignTests.cs`.

## Open

- Market, stock-rule and colony-needs code was not touched. A stock rule or market plan that picks an obsolete design now has its new job order fail. Whether those should skip obsolete designs, and whether existing repeat jobs should stop, is open. Their pickers are not filtered.
- Bootstrap site builds: the client no longer offers an obsolete site-only design. Whether `FleetBootstrapCommand` or the plan's on-site assembly refuses one was not checked; slice 1 put the site-only refusal in the `AddToConstructionQueueCommand` translator, not in the engine order. Whether the server should refuse it is open.
- ~~Bootstrap crates: an obsolete crate already in stock can no longer be added from the picker.~~ Done 2026-12-07 (Jon: built obsolete items may ship, with a warning); see Fleet bootstrap above. The default list (`FromDefaults`) still drops obsolete designs, even with stock.
- Missile designs: see slice 3. Needs an ordnance set-obsolete command before any filter is useful.
- A ship design that uses an obsolete part still saves and builds; slice 3 only warns. Whether to refuse is open.
