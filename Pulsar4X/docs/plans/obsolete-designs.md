# Obsolete designs (backlog item 32)

Status: slice 1 (engine) built 2026-12-06. Slice 2 (UI) not started. Automatic removal: not decided, do not build.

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
- Not refused: jobs already queued (they run, can be edited, and repeat jobs keep repeating), feeder sub-jobs for a part of a non-obsolete ship design, mounting a crate that is already built, refits, upgrades, recycling, and ships already built.
- Snapshot fields: `ComponentDesignSummary.IsObsolete`, `ConstructibleItemView.IsObsolete`, `ConstructionSiteView.IsObsolete`. Obsolete designs stay in the build lists, flagged, so the client can hide or grey them. Ship designs reach the client in the faction design data (`ShipDesign.IsObsolete`).
- The server pushes producer and component-design refreshes after either set command.
- Tests: `Pulsar4X.Tests/API/ObsoleteDesignTests.cs`.

## Slice 2: UI (next)

- Component design list and ship design list: a toggle to mark obsolete or current, sent as the commands above, plus a "hide obsolete" filter. The ship list currently always hides them.
- Build/production pickers and the site-only list: a "hide obsolete" filter. Shown obsolete rows are greyed and cannot be queued.
- Until then, a ship design saved as obsolete shows in the build list (it was hidden through `IsValid` before), and queueing it is refused with "That design is obsolete.".
- Keep filter logic in ImGui-free classes (as `DesignFilterWidget` does) so tests need no GUI.

## Open

- Automatic removal of an obsolete design with no physical copies left. Jon has not decided the blocking rule (ships, stock, mounted parts, queued jobs, designs that use the part?). Do not build until decided.
- Market, stock-rule and colony-needs code was not touched. A stock rule or market plan that picks an obsolete design now has its new job order fail. Whether those should skip obsolete designs, and whether existing stock orders and repeat jobs should stop, is open.
- Refit to an obsolete target design, and facility upgrade to an obsolete design, are still allowed.
- A ship design that uses an obsolete part can still be saved and built. Whether to warn is open.
