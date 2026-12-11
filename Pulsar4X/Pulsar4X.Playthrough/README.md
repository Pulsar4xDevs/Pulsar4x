# Pulsar4X.Playthrough

A headless runner. It starts a scenario or loads a save, then either steps N days or runs a JSON script. It writes a JSON report. It references only GameEngine; commands go through the engine's `CommandTranslator`, as the client's server does.

## CLI

```
Pulsar4X.Playthrough [--script s.json] [--scenario <id> | --save <path>] [--days N=30]
                     [--out report.json] [--seed N=12345] [--mods <dir>=<exe>/Data]
                     [--ignore-events A,B] [--halt-on-all]
```

- `--script` runs the script's steps. `--scenario`, `--save` and `--seed` override the script's `start`, and `--days` is ignored.
- Without a script, the game steps `--days` days.
- `--ignore-events` replaces the list of event types left out of the report's `Events`. Ignored types still appear in `EventCounts`.
- `--halt-on-all` sets every event type to halt the clock. The runner steps past every halt and records each one.
- Exit codes:
  - 0: completed with no command refused.
  - 1: stopped early (a failed lookup, a fault, or a stalled clock), or a command was refused.
  - 2: bad arguments, a bad script, or the game failed to start.

Example: `dotnet Pulsar4X.Playthrough.dll --script scripts/earlytech-smoke.json --out out/report.json`

## Script

```json
{ "start": { "scenario": "Pulsar4x.Scenario.EarlyTech", "seed": 12345678 },
  "ignoreEvents": ["MarketTradeSettled", "BudgetDay", "GlobalDateChange"],
  "stuckDays": 30,
  "steps": [ { "research": "Electromagnetic Sensors" }, { "days": 30 } ] }
```

`start` is either `{ "scenario": id, "seed"? }` or `{ "save": path }`. A save path is relative to the script. Each step has exactly one verb. A `"comment"` key is allowed anywhere.

| Step | Api command |
|---|---|
| `{"research": tech}` or `{"research": {"tech", "lab"?}}` | `AddTechToQueueCommand`, sent to the named lab or colony, otherwise to the lab with the shortest queue. The tech must be researchable now; a locked tech stops the run. |
| `{"build": {"colony", "design", "qty"=1, "repeat"=false, "autoInstall"=true, "line"?, "stockBelow"?}}` | `QueueIndustryJobCommand`. The default line is the fastest one that accepts the design. |
| `{"refit": {"ship", "colony", "toDesign", "line"?}}` | `QueueShipRefitCommand`, with the part changes worked out the way the client does (`RefitDesignDiff`). |
| `{"move": {"ship", "to"}}` | `MoveToBodyCommand` for a ship with a captain, `GoToBodyCommand` for one without. |
| `{"survey": {"ship", "body"}}` | `GeoSurveyCommand`. The survey order travels to the body itself; don't put a `move` step before it. |
| `{"seatHead": {"colony", "commander": name/id/"first-available"}}` | `SeatIndustryHeadCommand` |
| `{"marketHead": {"colony", "commander": name/id/"first-available"}}` | `SeatMarketHeadCommand` |
| `{"stockRule": {"colony", "item", "min"?, "max"?}}` | `SetStockRuleCommand`. The item is a cargo good or a design, by id or name. |
| `{"marketMin": {"colony", "item", "units"}}` | `SetStockRangeCommand` with the item's Market Min (Buy) set to `units`, as the warehouse range slider sends it; the rule's Make, Recycle and Sell bounds are kept. With the colony's market managed (a market head seated) the market bids up to it, so the colony buys. `units` is a whole number, 0 or more. |
| `{"hire": {"colony", "candidate": "first"/id/name, "role": "Administrator"/"LabTechnician", "post"?: colony}}` | `HireCandidateCommand`, from the colony's recruitment pool. |
| `{"colonise": body}` or `{"colonise": {"body"}}` | `CreateColonyCommand` |
| `{"raw": "TypeName", "args": {...}}` | Any Api command by type name. `args` is read into the command record. `TargetEntityId` defaults to the faction. |
| `{"days": N, "until"?: "jobs-idle" or "event:<EventType>"}` | Steps day by day, stopping early when the condition is met. |
| `{"snapshot": name}` | Records funds, colonies (jobs, missing inputs, stock of stock-rule items, next industry pass, market listings), ships (orders) and lab queues. |
| `{"save": path}` | Writes a save (about 100 MB). A relative path is relative to the report's folder. Keep saves out of the repo. |

**Name lookup.** A number is an entity id. A string matches the exact name, then the name ignoring case, then a unique prefix. A colony also matches by its planet's name. Designs and techs match their id first, then their name. If nothing matches, or more than one thing does, the run stops and the report lists the candidates. A refused command is recorded with its reason and the run continues. With `"continueOnLookupError": true` at the top level, a failed lookup is also recorded as a refusal (with the reason prefixed `lookup:`) instead of stopping the run. Long play scripts use this.

**Report.** Besides the timings and halts, the report has:
- `Steps`: each step with its command, accepted or refused, and the reason.
- `EventCounts`, `Events` and `IgnoredEventTypes`.
- `Snapshots` and `Saves`.
- `StuckJobs`: jobs with no progress for `stuckDays` that are first on their line, missing resources, or waiting. Each lists `Missing`, the inputs it is short of.

Example scripts: `scripts/warptech-smoke.json` (every verb once), `scripts/earlytech-smoke.json` (survey Luna, then found a colony there), `scripts/earlytech-4y.json` (about four years of EarlyTech play; Earth buys water with a `marketMin`) and `scripts/earlytech-market-buy.json` (a short run of one Market Min buy).
