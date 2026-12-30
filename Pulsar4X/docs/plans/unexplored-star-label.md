# Jump points lead to an unexplored star until we go through

Status: built 2026-12-31 (backlog item 5), focused tests pass, **not played**.

Jon (30 Dec 2026): "Finding a jump shouldn't reveal the other system until the player sends a ship through." This replaces the older display-only plan that used to live here (a label keyed on `IsStub`, which only lasted one step).

## What we built

- **Finding a point** (a grav survey through `JPSurveyProcessor`, or bought intel) calls `JumpPointReveal.Grant`. It marks the near point found, as before, and nothing else, unless the faction already knows the system on the other side. Then it shows the far side and names both ends at once, as before.
- **The lazy galaxy still builds the far system in the background.** A found stub still calls `LazyGalaxy.RequestReveal`, so systems are built in the same order and at the same step boundary as before (determinism is unchanged). After the build, the waiting reveal (`JumpPointReveal.RevealFarSide`) shows the far side only if the faction knows that system by then. Building a system never adds it to a faction's `KnownSystems` (only the game master's).
- **The first ship through** reveals it. `ShipJumpAction`'s arrival (main thread, end of step) calls `JumpPointReveal.Transited`. It adds the system to `KnownSystems`, publishes "New system discovered" and `StarSystemRevealed`, marks the far point found, and names both ends ("Sol Jump Point" and so on). It also marks the near point found if the faction had not found it (a captured ship's old order). A later transit tells nothing new.
- **NPCs** follow the same rule. The Thrumbrood migrate through any point they have found (`ThrumbroodAI.CanMigrate` looks only at `IsDiscovered`), so they still go through unknown points and learn the system by arriving. No other NPC AI explores through jump points yet. Route planners (`PathfindingManager`) only path into known systems, as before.
- **Intel.** A bought jump reveals only the point. There is no system intel to sell yet, so "unless the far system is sold too" means: a buyer that already knows the far system sees it normally. The intel row says "Jump Point to X" only to a viewer that knows X, by that viewer's name for it (`IntelBook.Describe`).

## Where the player sees it

`JumpPointView.DestinationSystemId` was already set only for a known system. The client says where a point leads through `JumpPointUi.LeadsTo` (`Pulsar4X.Client/Interface/JumpPointUi.cs`):

- map hover tooltip for a jump point (`EntityLabelExtCombo.TooltipCallback` → `Displays.JumpPoint`);
- entity card: the disabled verb button reads "Leads to an unexplored star" (was "Destination unknown");
- Fleet window Jump target list and the quick Jump list: the row tag says "Leads to an unexplored star" or "Leads to <system>".

The player can still order a ship through an unexplored point, as before.

## Leak checks

The far system's name and id stay out of: the near jump point's name (stays "Jump Point"), `JumpPointView`, the system list (`KnownSystems` / `SystemSummary`), the galaxy map (draws only known systems), the event log and comms, and intel rows. `JumpRevealOnTransitTests` checks these through a connected local client.

## Defaults we chose

- Keep the background build at survey time, so galaxy growth and determinism do not change.
- A later transit publishes no event; only the first one reveals.
- Another faction's transit reveals nothing to us.

## If we want more later

- A faction that learns a system another way (a captured colony or ship) sees "Leads to X" at once through the view, but the jump point's own name stays "Jump Point" until a transit or a new find.
- System intel for sale (a chart of the far system) would be a new `IntelKind`.
- The near-system name in an unknown intel row (`IntelBook.SystemName`) still uses the system's default name, also for a buyer that does not know that system. That was already so.
