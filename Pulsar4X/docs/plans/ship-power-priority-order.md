# Ship power priority order

Status: built 2026-12-11, tests pass, **not played**. Engine, Api and the ship
Power tab. The ship twin of the colony order
([power-priority-order.md](power-priority-order.md)). Jon, 11 Dec 2026: "the
reorganisation of the power only got done for colonies, not for ships"; he
chose to build the ship order to match colonies where it fits.

## The ship's real loads (at 2203ab34d)

The ship plant (`EnergyGenProcessor`, integrated in steps of any length,
usually per second or at interrupts; not daily) has three pools and one side
draw:

- **Must-run** `EnergyGenAbilityDB.Demand`: crew life support
  (`ShipCrew.RefreshLifeSupport`), the warp bubble's creation pulse and sustain
  (`WarpMoveProcessor`), electric drives on a low-thrust spiral
  (`LowThrustSpiralProcessor.BookDrive`). One number; the engine cannot tell
  them apart. Served first; the batteries cover its shortfall up to their
  discharge limit.
- **Charging**: what is spare after must-run, up to the charge limit.
- **Aux** `AuxDemand`: sensors and every other `PowerConsumerAtb` (the Api
  splits it into "Sensors" and "Other loads" by component, the engine does
  not). Spare output after charging only; never the batteries.
- **Side draw** `ShipPower.DrawEnergy`: the asteroid miner per dig (the only
  caller in the engine). Spare after must-run and the aux loads served, then the
  batteries. A lump of kJ over the span since the last dig, not a kW load.

## Entries

New engine enum `ShipPowerPriority` (`Pulsar4X.Energy`), a separate set from
the colony's `PowerPriority`, because the loads are not the colony tiers and
the colony validation demands its own eight entries.

| entry            | value | meaning |
|------------------|-------|---------|
| MustRun          | 1     | `Demand`: life support, warp, electric drives. **Pinned first**, always backed by the batteries. Shown as "Life support and engines". |
| Loads            | 2     | `AuxDemand`: sensors and other loads. Shown as "Sensors and other loads". |
| BatteryDischarge | 10    | the batteries cover the shortfall of entries below it **and above Battery charge** |
| BatteryCharge    | 11    | the batteries charge from what is left at its place |

Same values for the two battery entries as the colony's. A valid order holds
each entry once with MustRun first.

Default: **MustRun, BatteryDischarge, BatteryCharge, Loads** (today's rule).

Miners are not an entry: they draw per dig after the whole order (spare output
first, then the batteries), exactly as before.

## Dispatch rule (`EnergyGenProcessor.Dispatch`)

Walk the order with `left` = the plant's output now and `battery` = the
discharge limit if the store has charge:

- **MustRun**: takes min(left, demand); the batteries cover the rest. Always,
  wherever Battery discharge stands.
- **Loads**: takes min(left, aux); if Battery discharge is above and Battery
  charge is below, the batteries cover the rest.
- **BatteryDischarge**: switches battery backup on for what follows.
- **BatteryCharge**: takes min(left, charge limit) when the store has room.
  Everything below it is spare-output-only.

The "above Battery charge" limit is the one rule colonies do not have. It keeps
a ship's batteries from charging and discharging at the same instant: a load
short above Battery charge means nothing is left for charging, and nothing
below it draws on the store. The colony allows both in one day (the round-trip
loss is the player's choice); a per-second integrator would instead chatter at
the full mark. With the default order the rule changes nothing (the loads are
below Battery charge and never had battery backup).

The step model is unchanged: `Phases` and `StoreRates` now read the walk.
Phase A runs until the store fills or empties; phase B is the walk with a full
store (charging takes nothing; entries below it get its share) or, after
draining, the same output (draining needs the output all used).
`EnergyGenAbilityDB.AuxServed` reads the walk too, so `ShipPower.DrawEnergy`
(miners) and the Api follow the order with no change to their callers. The
life-support check (`ShipCrew.CheckLifeSupport`) is unchanged: must-run is
always first and always battery-backed, so the order cannot starve it. Nothing
in GameEngine/Movement or Orbits was changed. Tick rates are unchanged.

What the order changes in play:

1. Loads above Battery charge: sensors run first, charging takes what is left
   (no more "charging batteries, loads wait").
2. Loads between Battery discharge and Battery charge: as 1, and the batteries
   keep the sensors running when the plant is short (a solar ship in shadow).
3. Default: as before.

## Default equals the old rule

The default walk adds the same terms in the same order as the old formulas, so
the numbers are bit-identical, not just close. Proof in
`ShipPowerPriorityTests`:

- `Default_MatchesTheOldRule_Exactly_OnRepresentativeShips`: a frozen copy of
  the old `StoreRates`, `Phases`, `AuxServed` and `StepWithCells` (as at
  2203ab34d) against the new ones with exact equality over 720 states: solar,
  RTG, reactor and mixed plants; no demand, part, equal, over the plant, and a
  tiny negative residue; aux 0 to over the plant; store empty, part, full;
  rated, unrated and low-rate batteries.
- `Default_IntegratedOverTime_...`: charging with sensors waiting, a warp booked
  over the plant draining the store, then recharging, step by step.
- The existing ship power and battery tests pass unchanged.

Fuel cells only enter the walk through `TotalOutputMax`, the same as the other
sources; their burn (`BurnRates`) is unchanged.

## Saved state

`EnergyGenAbilityDB.PriorityOrder` (`List<ShipPowerPriority>`, `[JsonProperty]`
with `ObjectCreationHandling.Replace`), default on construction, copied by the
copy constructor. A save without it loads the default. Unlike the colony, a
saved list that is null or not valid is **set back** to the default on load
(`[OnDeserialized]`), so the per-step walk need not validate it.

## Engine and Api surface

- `ShipPowerPriorityOrder.Default`, `Refusal(order)`, `IsValid(order)`.
- `EnergyGenProcessor.SetPriorityOrder(ship, order)`: refuses a colony, an
  entity without a plant, and any bad order (null, unknown value, duplicate,
  missing, MustRun not first). Runs the plant up to now on the old order, sets
  a copy, then a zero step books the next fill or empty interrupt.
- `Pulsar4X.Api.ShipPowerPriorityEntry` (same names and values),
  `ShipPowerView.PriorityOrder` (init-only, empty by default).
- `SetShipPowerPriorityCommand(int TargetEntityId, IReadOnlyList<ShipPowerPriorityEntry> Order)`,
  a new command rather than a widened `SetPowerPriorityCommand`, since its
  entries are a different enum. `CommandTranslator` writes it directly and
  publishes the entity change, like the colony one. Ownership is the server's
  generic check (`EngineGameServer`), the same as the colony command, so it
  works the same in multiplayer. A ship in a refit or queued for scrapping
  refuses it, like every ship command. Reset = send the default.
- `ShipPowerView.Charging_kW` now reads the walk; the "other loads" note says
  "Short" rather than "waits for the batteries" when the loads are above Battery
  charge.

## UI (ship Power tab)

Summary, Sources and Storage as before, then a new **"Priority order (served
top first)"** section, then Loads as before. Logic in the ImGui-free widget
`Pulsar4X.Client/Interface/Widgets/ShipPowerPriority.cs`, rows drawn with
`PowerBars.Rows` and its drag, the same as the colony tab:

- One row per entry. "Life support and engines (pinned)": demand, served bar,
  life support and engines and warp in its detail. "Sensors and other loads":
  the same for sensors and other loads; amber "waiting for the batteries" while
  they wait. Battery rows as the colony's, with ship wording.
- Drag a row onto another to move it; a drag of the pinned row or onto it
  sends nothing. "Reset order" when not the default.
- The `[?]` help text describes the order instead of the fixed rule.

**Loads is not merged** into the list (the colony's was). A ship entry covers
two load groups each (must-run is life support plus engines; loads is sensors
plus other loads), and miners are in none, so a row per group would make one
drag move rows the player did not touch, and a row per entry would lose the
per-group bars and the life support row. The list is the order; Loads stays
the per-group detail.

The widget is a sibling of `ColonyPowerPriority`, not a generalisation of it:
the shared part is three one-liners over `ShipDesignUi.MoveItem`, and the
entries, view, command and the pinned row differ.

Tests: `ShipPowerPriorityUiTests` (default matches the engine, order or default,
moves, pinned row, command, groups per entry).

## Where ships do not match colonies

1. Life support is not its own movable entry: it shares the engine's single
   must-run number with warp and electric drives, and that entry is pinned first
   and always battery-backed. Colonies pin nothing.
2. Battery discharge backs only entries above Battery charge (see the rule).
3. Sensors and other loads are one entry (one `AuxDemand` pool), not two.
4. Miners are outside the order (per-dig lump draws).
5. A bad saved order is rewritten to the default on load; the colony keeps it
   and reads it as the default.
6. A new command, not the colony command with a target kind.
7. The Loads section is kept beside the list, not merged into it.

## Open questions for Jon

1. Split "Life support and engines" so warp and electric drives can move (e.g.
   sensors above the ion drive, or no battery backup for warp so the store is
   kept for life support)? The low-thrust booking
   (`LowThrustSpiralProcessor.BookDrive`, Kepler's area) books the drive up to
   the plant's output beyond the other must-run loads and does not read the
   order; with the drive movable it would need to. Warp's bubble checks would
   too.
2. Split sensors from other loads? Needs a second pool on the plant
   (`PowerConsumerAtb` would book sensors apart) and an on-load rebuild.
3. Keep the "batteries never back loads below Battery charge" rule, or allow
   the colony's charge-and-discharge-at-once (would need a chatter-free model at
   the full mark)?
4. Should miners become an entry (they would then lose battery backup below
   Battery charge, or need an exception)?
5. Is a refit or scrapping refusal right for a power setting? (It follows every
   ship command today.)
6. The life support failure event still fires on the whole must-run demand
   (life support plus warp) against the plant when the store is empty, as before.
   Separate it if (1) is done.
7. Should NPC factions or fleets set an order (e.g. survey ships sensors first)?
   Not done; everything starts at the default.
