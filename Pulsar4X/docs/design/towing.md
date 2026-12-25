# Ship towing

Built 2026-12-25 (job ship-towing-1225). The towing tests pass; the UI has **not been played**.

A ship with a **towing rig** takes a hull in tow and carries it wherever it goes. We use it for a ship out of fuel or without engines, a bare hull fresh from the yard, a station, or a wreck.

Code: `GameEngine/Towing/` (`Tow` is all the rules, `TowShipAction` and `ReleaseTowAction` are the orders). Tests: `Pulsar4X.Tests/Towing/TowTests.cs`.

## The rig

- Template `towing-rig` (basemod `storage.json`), attribute `TowAtb(max mass)`. "Tow Rating" is 100 to 100,000 t. The rig masses 200 kg plus 0.5 kg per tonne of rating, and needs no crew.
- Several rigs on one ship add up. A damaged rig holds its share by health; a broken or switched-off one holds nothing.
- Early Tech and Warp Tech Start have the template and a "Towing Rig 5000 t" design from the start, with no research. The Early Tech Newton Tug carries one.

## What can be towed

- Our own ships and stations, and any wreck, in the same system, up to the rig's rating with everything aboard.
- One tow at a time. No chains: a hull that tows, or is in tow, is refused.
- Neither hull may be burning or in warp when the tow starts.

## How it works

- **Coming alongside.** `TowShipAction` plots the trip with the move planner, flies it, plots again if it ends short (up to eight trips), then attaches. The tug settles onto the target's own orbit, so a towed station does not shift when the line goes on.
- **Position.** The towed hull's `PositionDB` parent is the tug, 100 m behind it plus both radii. It has no orbit or move blob of its own. It cannot drift, and needs no per-tick work. The client places it the same way between snapshots.
- **Mass.** `MassVolumeDB.TowedMass` on the tug is part of `MassTotal`. Δv, acceleration, fuel burned and the planner's figures read that total, so all of them are for both hulls. The Δv is `ve · ln((m + tow) / (m + tow − fuel))`. `TowProcessor` updates the mass when the towed hull loads or loses something: every 5 minutes, or every 50 in a background system.
- **Warp.** Allowed. Warp speed uses the dry mass plus the whole tow, so the tug is slower. A tow that takes it below the least speed the drive needs is refused by the warp checks we already had.
- **Orders.** The towed hull takes no move orders; its queued ones are dropped when the tow starts. It can still load, refuel (also from its tug), repair and fight.
- **Jumps.** Refused with a hull in tow.

## Letting go

The towed hull gets the tug's path at that moment: the same orbit, or the orbit through its position and velocity in the middle of a burn. The owner cannot let go in warp.

The tow also parts by itself:

- the tug is wrecked, destroyed or leaves the system. In warp the towed hull drops out of the bubble where it is, with the velocity the tug had before the warp;
- the towed hull is wrecked, claimed or removed, and the tug's mass goes back to its own;
- the working rigs no longer hold the hull's mass. `TowProcessor` looks for this, so it can take up to the time above.

A forced release says why in the game log.

## API and UI

- `TowShipCommand(tug, hull)`, `ReleaseTowCommand(either end) { AfterOrders }`.
- `TowView` on the tug, the towed hull and any ship with a rig: `TowingEntityId`, `TowedByEntityId`, the towed mass and the rating. Only the tug's owner gets it. `MassVolumeView.MassKg` includes the tow and `TowedMassKg` is its share.
- Entity card: the tow state, "Take in tow" with a choice of tug, "Let go now" and "Let go after orders". Fleets & Orders: a pill on the ship, and "Tow ..." or "Release tow ..." under Plotted moves. The map draws the tow line while either end is selected, at its true length, so it shows only when zoomed in to the ships.

## Left out

- Towing other factions' ships, several hulls at once, and jumping with a tow.
- Captains and fleets do not choose to tow by themselves.
- A station's surface link is idle while the station is in tow.
