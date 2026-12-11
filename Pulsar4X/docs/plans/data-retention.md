# Long-game data retention

Status: plan and audit, 2026-12-07. Backlog item 10. The first step (shared tiered history buffer, event-log retention) is built and tested (`DataRetentionTests`), 2026-12-07. Market price history is on the tiers (`MarketHistoryRetentionTests`), 2026-12-07. Everything else here waits for Jon.

Jon (13 Nov 2026): tiered downsampling for time series (daily for about 90 days, then weekly, then monthly or yearly), and per-category retention for event logs and old orders. The first step is a shared history buffer with rollup, an event-log retention option, and an audit of what grows.

The backlog links `plans/future-todo.md`. That file is not in this repo, and no doc mentions retention or downsampling, so this plan starts from the code.

## How a save is written

`Game.Save` (`GameEngine/Engine/Game.cs`, `SaveSettings`) writes Newtonsoft JSON with `TypeNameHandling.Objects` and `PreserveReferencesHandling.Objects`, then gzips it at `Fastest`. `NonPublicResolver` (`Engine/SaveLoad/JsonUtils.cs`) also writes properties with non-public setters. So every public or `[JsonProperty]` member of a datablob is saved, and every object carries `$id` and `$type`. That adds about 60–100 bytes of raw JSON to each small record (an `Event`, a ledger `Transaction`, a `ShipLogEntry`, a `SensorContact`). An object held in two places is written once and then as a `$ref`.

## Findings, top growers first

Growth is for a mid-game with about 20 trading colonies, 3–5 factions and a few dozen ships. "Time" means the item grows with game days. "Entities" means it grows with how many things have existed.

| # | What | Where | Grows with | Rate (estimate, reasoning) | Saved | Capped today |
|---|------|-------|-----------|------|-------|--------------|
| 1 | Space master event log | `SpaceMasterEventLog._events` (`Engine/Events/SpaceMasterEventLog.cs`) | time | Every faction's events, unfiltered. `MarketTradesSummary` alone is 1 per trading colony per day (`Logistics/MarketTradeDigest.cs`), plus `PopulationChanged` (1 per colony and species every 30 days), `MarketTradeSettled`, production, research and survey. About 25–40 a day, 9–15k a year, about 3–4 MB of raw JSON a year. **Doubled after any load** (bug, see below). | yes | no (now yes, step 1) |
| 2 | Faction event logs | `FactionEventLog._events` (`Factions/FactionEventLog.cs`) | time | The faction's share of #1: about 5–30 a day per faction, 2–10k a year. Events shared with #1 are `$ref`s. The whole log is also sent to the client on every connect (`Api/EngineGameServer.cs`, backlog). | yes | no (now yes, step 1) |
| 3 | Ledger rows (Uxie's) | `Ledger._transactions` (`Factions/Ledger.cs`, `FactionInfoDB.Money`) | time | Monthly billing adds 3–6 rows per faction a month. Same-day Trade rows merge only when the description matches exactly, and most trade descriptions carry a shipment id or a quantity (`ShipmentBook.cs`, `MarketExchangeAction.cs`, `LotOfferAction.cs`), so they rarely merge. An NPC market with about 10 goods and 3 partners makes 20–60 rows a day, 7–20k a year per faction. `GameProjector` projects every row on each request. | yes | no |
| 4 | Ship, fleet and colony logs (now 500 lines / 2 years, routine 200 / 1 year) | `ShipLogDB.Entries` (`Engine/Orders/ShipLogDB.cs`) | time | One line per changed decision. The industry and market lines pass `allowRepeat: true`, so a busy colony writes every queued feeder job and every market book change: about 5–20 lines a day per producing colony. A ship writes about 2–6 lines per order (ordered, route, actions, outcome, plus a `From` line on its fleet). "Kept for the life of the game." | yes | no |
| 5 | Market price history | `LogiBaseDB.History` (`Logistics/LogiBaseDB.cs`, `MarketHistory.cs`) | time, then flat | 1 `PriceBucket` per office per traded or quoted good per day, plus 30 seeded days at start. Capped at 730 per good, so a mature game holds up to 730 × goods × offices (for example 730 × 20 × 20 = 292k buckets, about 40–60 MB of raw JSON). This is the largest single time series in a long save. Cargo keys stay after a listing is removed. | yes | 730 days (now tiered, next step 1) |
| 6 | Sensor contacts (destroyed ones now forgotten after a year) | `FactionInfoDB.SensorContacts` (`Factions/FactionInfoDB.cs`), created in `Sensors/SensorContacts/SensorContact.cs` | entities | 1 per distinct entity a faction has ever detected, never removed. Losing a contact and destroying the entity only clear the per-system index. Each holds sensor and position blobs and an `Entity` reference, so destroyed entities stay in the save. Tens to hundreds a year per faction. | yes | no |
| 7 | Sensor old contacts | `SensorReceiverAbility.OldContacts` (`Sensors/SensorRecever/SensorReceiverAbility.cs`) | entities | 1 per distinct entity that has left a sensor's detection, per sensor. Keyed by entity id, so it is bounded by entities seen. | yes | no |
| 8 | Entity-removed subscriptions | `MessagePublisher.subscribers` (`Engine/Messaging/MessagePublisher.cs`), added by `new SensorContact` | time | Each re-acquisition of a lost contact adds a subscription that is never removed, and keeps the old contact alive. Can be many a day for moving fleets. `Publish` filters the whole list on every `EntityRemoved`. | no (memory, cleared on load) | no |
| 9 | Damage events | `EntityDamageProfileDB.DamageEvents` (`Damage/DamageComplex/EntityDamageProfileDB.cs`) | combat | 1 per hit on a ship, dropped with the ship. | yes | no |
| 10 | Low-thrust transfer tables | `TransferWindowQuery._lowThrustCaches` (`Movement/TransferWindowQuery.cs`, Kepler's) | plans | The key holds acceleration quantized to 1e-6 m/s², which changes with fuel and cargo, so nearly every low-thrust plan adds a table. Only invalidated from `OrbitDB`. | no (memory) | no |
| 11 | Faction scientist list | `FactionTechDB.AllScientists` (`Factions/FactionTechDB.cs`) | hires | 1 per scientist ever created, not removed when the commander dies. A handful a year. | yes | no |
| 12 | Client event mirror | `ClientGalaxy._eventLog` (`Pulsar4X.Api/Clients/ClientGalaxy.cs`) | time | Mirror of #2 plus the live feed. Cleared only on reset. | no (client memory) | no |
| 13 | Colony power history | `ColonyPowerDB.History` (`Energy/ColonyPowerDB.cs`) | time, then flat | 1 sample per colony per day. | yes | 90 days (now tiered, step 1) |

Checked and bounded (no action): market listings (keyed by cargo, removed, `Capacity`), intel listings (haul rows removed, the rest bounded by bodies and jump points), shipments (removed on delivery), action queues (finished actions removed in `ActionQueueProcessor`), `GoalsDB` (active, given and effective goals only; no goal history), agent re-entry maps (cleared in `finally`), `ManagerSubPulse` instance queue (purged on entity removal), `PerformanceStopwatch` history (1000, not saved), `EnergyGenAbilityDB.Histogram` (fixed size), embodied energy and price intel (computed or weak-keyed), `NpcCompanyBook` maps, `KnownSystems`, `OwnedEntities`, recruitment candidates, `NameDB`. There is no name-generator used-name set, no commander career log and no dead-entity list.

What dominates a save today: per-ship `EntityDamageProfileDB` bitmaps and component tables (scales with ship count, not time), then the `$type`/`$id` overhead on every record, multiplied by the time-growing lists above (#1–#5). Over a long game #5, #3, #1, #2 and #4 are the ones that grow with time itself.

Bug found during the audit: the space master faction is in `game.Factions` (`FactionFactory.CreateSpaceMasterFaction` goes through `CreatePlayerFaction`), so `Game.Rehydrate` subscribed its log twice after a load and every later event was added twice. Fixed in step 1.

## Rules

Time series (tiered downsampling, Jon's shape). One shared buffer, `TieredHistory<T>`: daily for N days, then weekly for M weeks, then monthly for K months, then yearly for Y years, then dropped. Each sample type says how two spans combine (`IRollupSample<T>.Rollup`): a day-weighted mean for a rate, the later value for a level (stock, stored energy), the sum for a total (volume, units), min and max for a range, first and last for open and close.

| Series | Daily | Weekly | Monthly | Yearly | Aggregates |
|--------|-------|--------|---------|--------|-----------|
| Colony power (#13, built) | 90 days | 104 weeks | 120 months | 200 years | kW: mean; stored kJ: last |
| Market price history (#5, built) | 90 days | 104 weeks | 120 months | 200 years | Open: first traded; Close: last traded; High: max; Low: min; Volume: sum; Bid, Ask: last non-zero quote; Stock: last |

Event logs (per category). Per `EventType`: a max count (the oldest of that type goes when one more is added) and a max age in days (checked on the first append of each day). A type without its own row uses the default. The same limits apply to faction logs and the space master log.

Ship, fleet and colony logs (#4). Per `ShipLogKind`: keep the last N lines per book and lines younger than D days; a colony's `allowRepeat` industry and market lines get a shorter limit than orders and outcomes.

Ledger (#3). See "Uxie-area proposals". No change here.

Sensor contacts (#6, #7). Drop a faction's contact for an entity that no longer exists after D days (keep the last-known record for intel if wanted). Remove the per-contact `EntityRemoved` subscription with the contact (#8), or move it to one subscription per faction. This touches sensors, not movement, but it changes what a faction remembers, so it needs Jon.

Damage events (#9). Keep the last N hits per ship (they matter for the damage report, not for the save).

Caches (#8, #10). Not saved, but they grow for a session. #10 is Kepler's: propose evicting a table whose key has not been used for a day, or quantizing acceleration more coarsely. #8 is above.

`AllScientists` (#11). Remove a scientist when the commander is destroyed, like `Commanders`.

## First step (built 2026-12-07)

1. `DataRetentionSettings` on `GameSettings.Retention` (`Engine/DataRetentionSettings.cs`). Saved with the settings; an old save loads the defaults. Every limit below is a property.
2. `TieredHistory<T>` (`Engine/DataStructures/TieredHistory.cs`). Lists `Daily`, `Weekly`, `Monthly`, `Yearly`, oldest first, not overlapping. The owner appends to `Daily` and calls `Trim(HistoryRetention)`, which rolls everything past a tier's limit into the next tier (weeks start on Monday; a week goes into the month and a month into the year it starts in) and drops yearly samples past the yearly limit. A rolled sample is a `RolledSample<T>(Value, Days)`, so later rollups can weight by days.
3. Adopted for `ColonyPowerDB`. `PowerHistory` is the buffer; `History` is its daily tier, so every current reader (the projector's `ColonyPowerView.History`, the client chart, tests) sees exactly what it saw before within the 90 days. Days past 90 used to be dropped; now they become weekly, monthly and yearly means. An old save's `"History"` list loads into the daily tier. `ColonyPowerSample.Rollup`: day-weighted mean of every kW field, the newer `Stored_kJ`.
4. Event-log retention (`Engine/Events/EventLogTrim.cs`) on `FactionEventLog` and `SpaceMasterEventLog`. Count trim on every append, age trim on the first append of each day. The limits are attached on creation and after load (not saved on the log). Each log counts what it removed (`IEventLog.Trimmed`, saved), so a reader with a running position (`ScriptRunner.EventCollector`, the playthrough event counts) uses `Trimmed + Count`.
5. The space master double subscription on load is fixed.

Defaults (all settings):

| Setting | Default |
|---------|---------|
| `Retention.ColonyPowerHistory.DailyDays` | 90 |
| `…WeeklyWeeks` | 104 (2 years) |
| `…MonthlyMonths` | 120 (10 years) |
| `…YearlyYears` | 200 |
| `Retention.MarketPriceHistory` (daily, weekly, monthly, yearly) | 90, 104, 120, 200 (added with the market step) |
| `Retention.EventLog.DefaultMaxCount` (per type) | 1000 |
| `Retention.EventLog.DefaultMaxAgeDays` | 3650 (10 years) |
| `PerType[MarketTradeSettled]` | 200, 90 days |
| `PerType[MarketTradesSummary]` | 365, 365 days |
| `PerType[TargetHit]`, `[TargetMissed]`, `[SOIChanged]`, `[OrdersCompleted]` | 500, 365 days |

A count or age of 0 means no limit for that type. A tier size of 0 keeps nothing in that tier.

Not in step 1: no UI for the settings, the API views are unchanged (the client does not see the older power tiers yet), and the market history keeps its 730-day list (since moved to tiers, below).

## Market price history (built 2026-12-07, Jon asked)

1. `LogiBaseDB.PriceHistory` is a `Dictionary<string, TieredHistory<PriceBucket>>`, saved as `"PriceHistory"`; limits in `GameSettings.Retention.MarketPriceHistory` (defaults 90 / 104 / 120 / 200). `LogiBaseDB.History` (the plain daily lists) is gone; every reader goes through the daily tier.
2. `PriceBucket` is an `IRollupSample`. `Rollup` (`Logistics/MarketHistory.cs`): Open from the first traded day, Close from the last traded day, High max and Low min over traded days, Volume summed, Bid/Ask the last non-zero quote (a 0/0 day does not wipe it, as within a day), Stock the last. A span with no trades keeps OHLC 0, as a quote-only day does. It returns a new bucket; the inputs are not changed.
3. `MarketHistory.BucketForToday` appends today's bucket and calls `Trim`, in place of the old 730-day `RemoveAt(0)`. `SeedPriorDays` inserts the 30 seeded days into the daily tier and trims.
4. The daily tier counts buckets (days with a trade or quote), not calendar days, so it always covers at least 90 calendar days. Readers: `MarketRotation.RecentFills` (30-day window, NPC listing rotation) reads the daily tier and sees what it saw before. The projector (`ToMarketHistoryView`) sends the yearly, monthly and weekly buckets first (oldest first, each dated its first day), then the daily tier unchanged. The client's `MarketChartData.Aggregate` already puts points into day/week/month buckets by date and carries values across gaps, so no client change was needed: the last 90 days chart exactly as before, older ranges show one candle per week or month (before: daily candles up to 730 days, nothing older).
5. Old saves: the `"History"` lists load into the daily tier (`LogiBaseDB.LegacyHistory`), then `MarketHistory.AfterLoad` (from `Game.Rehydrate`) trims every office's history, so a 730-day list becomes 90 days plus about 92 weekly buckets. A save without `MarketPriceHistory` loads the defaults.
6. Tests: `MarketHistoryRetentionTests` (13-year run: tier counts bounded, the daily tier equals the last 90 days of the old 730-day list, `RecentFills` unchanged, days, volume and extremes add up; the rollup rules; save/load of every tier and a saved lower limit; an old save's `"History"` lists and missing settings). `MarketHistoryApiTests.ProjectEntity_RolledWeeksComeBeforeTheUnchangedDailyTier`. `MarketHistoryTests.DaysPastTheDailyTier_RollUpIntoWeeks` replaces the 730-day cap test.

Saving: per good about 90 + 104 + 120 + years buckets at most, instead of 730; history older than 2 years is kept (coarser) instead of lost. A mature game holds about 314 instead of 730 buckets per good, under half.

## Sensor contacts (built 2026-12-07, Jon asked)

1. `FactionInfoDB.SensorContacts` (#6): a contact on an entity that no longer exists (`Entity.IsValid` false: destroyed, not moved to another system, since `Transfer` re-adds) is forgotten `Retention.ForgetDestroyedContactDays` (default 365, 0 never) after its last detection (`SensorInfo.LastDetection`). A contact on a live entity is kept, seen or not. `SensorContactRetention.ForgetDestroyed` runs at most once per game day per faction, when the faction makes a new contact, and once after load (`SensorContactRetention.AfterLoad`), which shrinks an old save.
2. Re-acquisition (#8): a new contact for an entity the faction already has replaces the old one in `SensorContacts` (before, the first contact stayed and the new one only went into the system index), and the old one unsubscribes its `EntityRemoved` handler. So there is one contact and one subscription per entity per faction, and `LastDetection` on the kept contact is the live one. A forgotten contact also unsubscribes.
3. Nothing reads `FactionInfoDB.SensorContacts` today (the system index `SystemSensorContacts` is what scans and views use, and it already drops a removed entity), so neither change alters what a player sees; they shrink the save and the publisher's subscriber list.
4. Not done: `SensorReceiverAbility.OldContacts` (#7, keyed by entity id, bounded by entities seen). Tests: `SensorContactRetentionTests`.

## Ship, fleet and colony logs (built 2026-12-07, Jon asked)

1. `ShipLogEntry.Routine` marks a line written with `allowRepeat: true` (a colony's industry and market lines); written to the save only when true. A line from an older save is not routine.
2. `ShipLogBook.Trim` runs on every `Append`: the oldest routine lines past `Retention.ShipLog.RoutineMaxLines` (200) and the oldest other lines past `MaxLines` (500) go; on the first line of each day, routine lines older than `RoutineMaxAgeDays` (365) and others older than `MaxAgeDays` (730) go. 0 is no limit. `ShipLogBook.AfterLoad` (from `Game.Rehydrate`) trims every book, so an old save's books shrink to the limits on load.
3. Readers: the projector's `ShipLogView` sends the whole book, which now ends with the same newest lines as before; `MoveRefuelStop` reads only the last line. The repeat check in `Append` reads the last line. None changed.
4. This is per routine/other, not per `ShipLogKind` as first sketched: the kinds (`Own`, `Action`, `From`) do not separate the busy colony lines from orders, `allowRepeat` does. Tests: `ShipLogRetentionTests`.

## Next steps (in order, each waits for Jon)

1. ~~Market price history (#5) onto `TieredHistory<PriceBucket>`~~ Done, see above.
2. ~~`ShipLogDB` retention per `ShipLogKind`.~~ Done (routine/other), see above.
3. An API view of the older tiers (power and market) so the client can plot years.
4. ~~Sensor contact cleanup and the `EntityRemoved` subscription (#6–#8).~~ #6 and #8 done, see above; #7 open.
5. Small items: `AllScientists`, damage events.
6. A settings panel for `GameSettings.Retention` (client, the UI owner's).

## Open questions for Jon

1. Event-log defaults: 1000 per type and 10 years, with routine types (trade settled and summary, combat hits and misses, SOI changes, orders completed) kept shorter? Default if no answer: as built.
2. Should the space master log use the same limits as a faction log, or keep more (it holds every faction's events)? Default: the same limits.
3. Power history tiers: 90 days, 104 weeks, 120 months, 200 years? Default: as built.
4. Market history: move to tiers with a 90-day daily tier (charts older than 90 days become weekly and monthly candles), or keep 730 daily days and add tiers after that (no visible change, but no save saving)? Built 2026-12-07 with 90 daily days, as Jon's shape says. Setting `DailyDays` back to 730 gives the old charts back at the old save size.
9. Market history, daily tier below 30: `MarketRotation.RecentFills` reads only the daily tier, so a `MarketPriceHistory.DailyDays` under `FillWindowDays` (30) would undercount an NPC's recent fills. Nothing clamps it (the setting's doc says so). Clamp it, or leave it to whoever edits settings? Default: leave it, no UI sets it.
10. Market chart, day view of an old range: the projector sends a rolled week as one point on its Monday, so the client's day view of a range older than 90 days shows one wide candle per week, with the days between carried forward. The client's week and month views (spans over 92 days) are exact. Should the API mark rolled points (a `Days` field on `PricePointView`) so the client can draw them wider? Default: no API change now; this is next step 3.
5. Ship and colony logs: how many lines, and for how long? Built 2026-12-07 with the proposal: last 500 lines per book and 2 years, colony industry and market lines (routine) 200 and 1 year. An old save's industry and market lines carry no routine mark, so they count under the 500/2-year limit until they age out; mark them by their "Industry"/"Market:" text on load?
6. Should a faction forget a destroyed entity's sensor contact, and after how long? Built 2026-12-07 with the proposal: 1 year after it was last detected, keep nothing (`Retention.ForgetDestroyedContactDays`). Keep a last-known intel record instead?
7. Should a trimmed event leave a mark (one "older events removed" line), or vanish quietly? Default: vanish quietly; `Trimmed` counts them.
8. Week boundary: weeks start on Monday, and a week that straddles a month is counted in the month it starts in. Default: as built.

## Uxie-area proposals (ledger and valuation, read-only here)

Nothing in `Ledger.cs`, `FactionAppraisal.cs`, `GoodAppraisal.cs`, `AssetsValuation*` or the ledger fields of `FactionInfoDB` was changed.

1. Make Trade rows merge as intended: merge on (date, category, counterparty, cargo id) instead of the full description, and keep the quantity and value as sums. Shipment ids and quantities move out of the description into fields (or a short "n shipments" suffix). This alone should cut the ledger by most of its trade rows.
2. Tiered ledger: keep individual rows for 90 days, then one row per (week, category, counterparty) summed, then per month, then per year, using the same `TieredHistory` shape (sum for amounts, count of rows merged). The balance is unaffected because it is a running sum; check that `Money` reads a stored balance and does not re-sum the rows.
3. Monthly billing rows are already few (3–6 a month); leave them unrolled for 10 years.
4. The projector sends every row: page it, or send the rolled tiers past 90 days.
5. Valuation and appraisal store nothing over time today (computed on demand), so they need no retention rule.
