# Colony power priority order (item 21)

Status: built. Engine + API, and the Power tab UI: the "Priority order" section
lists all eight entries (the battery rows included) in the colony's order,
drag a row onto another to move it (sends `SetPowerPriorityCommand`), "Reset
order" when not the default. Logic in `ColonyPowerPriority` (client), tests in
`PowerPriorityUiTests`.

## Goal

Each colony has an editable, saved priority order for its grid. Battery
discharge and battery charge are entries in that order, so a player can put
research above industry, or charge the batteries before running the labs.
Today's behaviour is the default order, so existing games, saves and tests do
not change.

## Today (at 7d717c967)

- `PowerTier`: LifeSupport 1, Control 2, Storage 3, Industry 4, Mining 5,
  Charging 6 (reserved, never used: grid charging is not a consumer tier),
  Research 7. `ShareByTier` walks `Enum.GetValues` in that order.
- `ColonyPowerProcessor.RunDay`: plants run for demand plus the batteries'
  charge want if they have capacity to spare. Surplus charges only after all
  demand; a shortfall draws the batteries first, then `ShareByTier` shares
  `delivered - chargeIn + dischargeOut` by tier.
- `Recalc` estimates satisfaction between passes from
  `Delivered_kW + BatterySupply_kW`.

## The order

New engine enum `PowerPriority` (`Pulsar4X.Energy`), separate from
`PowerTier` so the new charge entry is never confused with the unused
`PowerTier.Charging`:

| entry            | value | meaning                                  |
|------------------|-------|------------------------------------------|
| LifeSupport      | 1     | PowerTier.LifeSupport demand             |
| Control          | 2     | PowerTier.Control demand                 |
| Storage          | 3     | PowerTier.Storage demand                 |
| Industry         | 4     | PowerTier.Industry demand                |
| Mining           | 5     | PowerTier.Mining demand                  |
| Research         | 7     | PowerTier.Research demand                |
| BatteryDischarge | 10    | batteries start covering a shortfall     |
| BatteryCharge    | 11    | batteries take their charge want         |

6 is skipped on purpose. A valid order holds each of the eight entries
exactly once.

Default: BatteryDischarge, LifeSupport, Control, Storage, Industry, Mining,
Research, BatteryCharge.

## Dispatch rule

Walk the order top to bottom with the day's delivered grid power `left` and
`battery` = what the batteries could give today
(min(MaxDischarge, Stored / seconds), as now), initially locked:

- **BatteryDischarge**: unlocks `battery`. Every consumer entry *below* it may
  draw from the batteries for whatever the grid cannot give it. Entries above
  it get grid power only.
- **Consumer entry**: takes min(left, demand) from the grid, then, if the
  batteries are unlocked, min(battery, the rest) from them (added to the
  day's discharge). Satisfaction = got / demand, with the same 1e-9 rounding
  to 1 and 1 for no demand.
- **BatteryCharge**: takes min(left, chargeWant) from the grid. Above a
  consumer, it takes power that consumer would otherwise have had.

Charge and discharge can both happen in one pass only if the player puts
BatteryCharge above BatteryDischarge and a consumer below goes short; the
store then gets `chargeIn × η − dischargeOut` as now (the round-trip loss is
the player's choice). The discharge cap uses the store at the start of the
pass, as today.

With the default order this is today's rule exactly: the batteries cover any
shortfall of any tier, grid first; charging gets only what is left after all
demand. The discharge is the sum of the per-tier battery draws, which equals
min(shortfall, cap).

Plants still run for demand + chargeWant (unchanged); the order only decides
who gets the delivered power.

`PowerTier.Charging` stays reserved: it is not an entry; it always reads
satisfaction 1. No data puts demand in it; if a mod ever did, that demand is
served from whatever grid power is left after the whole order.

`Recalc`'s between-pass estimate uses the same walk with the battery supply
and the charge want, so a moved entry shows in the estimate too.

## Saved state

`ColonyPowerDB.PriorityOrder` (`List<PowerPriority>`, `[JsonProperty]` with
`ObjectCreationHandling.Replace` so a load does not append to the default).
Initialised to the default; the copy constructor copies it. A save without
the field loads the default. A saved order that is null or not valid is
treated as the default when dispatching and reading (it is not rewritten).

## Engine surface

- `PowerPriorityOrder.Default`, `IsValid(order)`, `TierOf(entry)`.
- `ColonyPowerProcessor.PriorityOrder(colony)`: the effective order.
- `ColonyPowerProcessor.SetPriorityOrder(colony, order)`: returns a refusal
  string (null on success) for no grid, a wrong length, a missing or a
  duplicate entry, or an unknown value. On success it stores a copy and
  recalcs, so the between-pass estimate follows at once.

## API surface

- `Pulsar4X.Api.PowerPriorityEntry` enum, the same names and values.
- `SetPowerPriorityCommand(int TargetEntityId, IReadOnlyList<PowerPriorityEntry> Order)`,
  targets the colony; wired in `CommandTranslator`; rejected for an
  incomplete or duplicate list.
- `ColonyPowerView.PriorityOrder` (init-only, defaults to empty so existing
  constructor calls compile): the colony's effective order, top first.

## Tests (`PowerPriorityTests`)

- Research above Industry: short power serves research and cuts industry,
  the opposite of the default.
- BatteryCharge above a consumer: charging takes power that consumer had.
- BatteryDischarge below a consumer: that consumer gets no battery backup.
- Default order: existing ColonyPower / Battery tests unchanged; a default
  order dispatch matches the old `ShareByTier`.
- Old save: a ColonyPowerDB json without the field loads the default; a save
  round trip keeps a custom order without duplicating entries.
- API: the view reads the order; the command reorders it; an incomplete or
  duplicate list is rejected.

## Not in scope

UI (Uxie), per-facility priorities, AI use of the order.

Ships have their own order, built 2026-12-11:
[ship-power-priority-order.md](ship-power-priority-order.md).
