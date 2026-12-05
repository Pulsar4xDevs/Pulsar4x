# "Leads to an unexplored star" label

Status: plan only. Stopped for design questions (end of file). No game or UI code changed.

From [determinism](../design/determinism.md), "Not wired yet": the UI does not show "leads to an unexplored star" for a stub jump point. Scope is display-only: a surveyed stub shows the label in the client, and no game state changes.

## Where a jump-point destination is shown today

Nowhere, for a lazy-galaxy jump point.

- `JumpPointView` (`Pulsar4X.Api/Snapshots.cs`) is an empty marker record. `GameProjector` (`GameEngine/Api/GameProjector.cs`, the `JumpPointDB` projector line) emits it only when `jp.IsDiscovered.Contains(f)`. It carries no destination, no stub flag.
- `GravSurveyView.JumpPointToSystemId` is the only destination field in the API. It is filled from `JPSurveyableDB.JumpPointTo` / `SystemToGuid` (`ToGravSurveyView`). Those two fields are never set any more: `JPSurveyFactory` builds `JPSurveyableDB` without them, and the lazy galaxy ties points to anomalies by `JumpPointDB.SurveyAnomalyId` instead. So `JumpPointToSystemId` is always null.
- Client uses of it: `EntityUIWindows.CheckIfCanOpenWindow` / `OpenUIWindow` for `GotoSystemBlankMenuHelper` ("Go to system", from `GlobalUIState`), offered in `EntityContextMenu` and `EntityUIWindowSelector`. With the field always null, "Go to system" never appears.
- Map hover tooltip: `EntityLabelExtCombo.TooltipCallback` has cases for grav anomalies (`Displays.GravitationalAnomlay`), ships, bodies, stars. A jump point (has `JumpPointView`, no `GravSurveyView`) returns null: no tooltip.
- Entity card: `EntityCard.DisplaySurveyInfo` shows only `GravSurveyView` (the anomaly), not the jump point.
- Fleet window Jump order: `FleetWindow` `IssueOrderType.Jump` lists entities with `JumpPointView` in `DisplayTargetTree`, by name. Every lazy-galaxy point is named "Jump Point" (`JPFactory.CreateGraphJumpPoint`).

## What the UI says now

| Point | Map label | Tooltip / card | Fleet Jump list |
|---|---|---|---|
| Unsurveyed (not discovered by this faction) | Not shown (no snapshot views; the server does not project it) | — | Not listed |
| Surveyed stub | "Jump Point" | None | "Jump Point" |
| Surveyed, linked | "Jump Point" | None | "Jump Point" |

The anomaly itself shows "Gravity Survey: Complete" once surveyed, and nothing about what it found.

## How long a surveyed stub stays a stub

Very briefly. `JumpPointReveal.RevealOtherSide` calls `LazyGalaxy.RequestReveal` for a stub, which queues the target's build. `MasterTimePulse.AdvanceOneStep` calls `RunPendingBuilds` at the start of the next step, before any system runs. That builds the system, links the point (`DestinationId` set, `IsStub` false), and `RevealFarSide` adds the far system to the faction's `KnownSystems` and reveals the far-side point.

So a player sees a surveyed stub only between the step whose survey finished and the next step: in practice only while paused right after the survey. A label keyed on `IsStub` would flash for one step and then go away.

Separately, `IsStub` is galaxy state, not faction knowledge. A stub can also be linked because another faction jumped or surveyed from the far side. A label on raw `IsStub` would then disappear for this faction because of something it did not see.

## Proposed wording and placement (pending answers)

- Wording: "Leads to an unexplored star".
- Where: (a) a hover tooltip for jump points in `EntityLabelExtCombo.TooltipCallback`, through a new `Displays.JumpPoint(...)` in `Interface/Displays.cs`, matching the anomaly tooltip's two-column style ("Leads to" | "An unexplored star" / system name); (b) the same text after the name in the Fleet window Jump target list. Map label text stays "Jump Point".
- When: only for a point this faction has discovered (it already only gets `JumpPointView` then).

## How the client would know

There is no existing field that says stub or destination. The smallest display-only change is to add data to `JumpPointView`, set in the existing `GameProjector` line, with no game-state change:

- Option A (literal): `bool LeadsToUnexplored` = `jp.IsStub`. Smallest; has the one-step and leak problems above.
- Option B (faction knowledge): `string? DestinationSystemId`, set only when the point is linked and the destination system is in this faction's `FactionInfoDB.KnownSystems`; the client says "Leads to <system name>" when it is set and "Leads to an unexplored star" when not. No leak (it only uses what the faction knows), and it also gives "Go to system" a working source. But with today's reveal flow the far system becomes known one step after the survey, so "unexplored" would still be rare.

Either is a projection-only change (`Snapshots.cs` + one `GameProjector` line + client display); neither writes game state. Both are an API change, which AGENTS.md and the task say to ask about.

## Test

Without the GUI: a `Pulsar4X.Tests` test that sets up a lazy-galaxy game, surveys the anomaly owning a stub (as the existing lazy galaxy survey tests do), projects a snapshot for the faction before `RunPendingBuilds`, and checks the `JumpPointView` field (stub/unknown), then after `RunPendingBuilds` checks the linked state. The client display call itself is ImGui and is not unit-tested; if the wording is put in a small static string function (as `GeoSurveyUi.Summary` is), that can be tested too.

## Design questions

1. "A surveyed stub is a stub for only one step (its target is built at the next step boundary). Should the label key on `IsStub` anyway (visible only while paused right after the survey), or on faction knowledge (the destination system is not in the faction's known systems)?"
2. "Should a linked, known point show its destination ('Leads to <system name>'), or is this item only the 'unexplored' label? Showing the name also revives 'Go to system', which reads the dead `GravSurveyView.JumpPointToSystemId`."
3. "Is adding a field to `JumpPointView` (API change, projection only) acceptable, and which: `bool LeadsToUnexplored` or `string? DestinationSystemId`?"
4. "Spoiler/leak: is it acceptable that a raw `IsStub` label changes when another faction builds the far side?"
5. "Where should it appear: map hover tooltip, Fleet window Jump target list, entity card, or several? Exact wording 'Leads to an unexplored star'?"
6. "Same for SM mode, or should SM see the true graph state (stub / target graph id)?"
7. "Should the lazy galaxy keep building the target at the next step after a survey? If the intent is that the player sees 'unexplored' until a ship goes through, the build or the far-side reveal would have to wait for a jump, which is a game-flow change, not display-only."
