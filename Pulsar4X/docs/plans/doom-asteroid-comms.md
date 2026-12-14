# Doom asteroid on officer comms

Built 2026-12-14 on branch `doom-asteroid`. Tests pass (`DoomAsteroidCommsTests`). **Not played.** Jon was away, so the choices below are defaults and are flagged for review.
This joins [doom-asteroid-sandsim.md](doom-asteroid-sandsim.md) (the rock) to [officer-comms.md](officer-comms.md) (the messages). Fold it into those two once played.

## What is built

`DoomAsteroid/DoomAsteroidComms` decides which faction hears what. `Comms/CommsBriefings` holds the words. Every message has a per-asteroid dedupe key. The keys live in each faction's `FactionCommsDB`, so each message is posted at most once per faction.

| When | Who speaks | Category | Key | Hook |
|---|---|---|---|---|
| The faction first sees the rock | home colony administrator | Alert | `asteroid-alert:<id>` | `DoomAsteroidProcessor` (hourly) → `CheckDetection` |
| 10 years and 1 year to impact, still inbound | home administrator | Alert | `doom-countdown-<n>:<id>` | same, `CheckCountdown` |
| A geo survey finds the alien guidance core | captain of the surveying ship (a fleet's flagship captain when a fleet surveys) | Discovery | `doom-alien-tech:<id>` | `GeoSurveyProcessor` → `DoomAsteroidScan.Scan(…, surveyor)` → `AlienTechFound` |
| Deflected | home administrator | Event | `doom-deflected:<id>` | `DoomAsteroidDamage.Announce` → `Outcome` |
| Shattered | home administrator | Event | `doom-shattered:<id>` | same |
| Impact (sombre) | home administrator | Alert | `doom-impacted:<id>` | `DoomAsteroidProcessor.Impact` → `Outcome` |

- **Detection** is recorded in the new `DoomsdayAsteroidDB.DetectedBy` (faction → date). A faction sees an inbound rock when any of these hold:
  - it has a sensor contact on the rock;
  - the rock is within `DetectionRangeM` (0.5 AU) of a body one of its colonies is on (ground observatories);
  - the rock is within that range of any of its entities with a `SensorAbilityDB` in the system.
- **Why 0.5 AU.** A 1 km rock is about magnitude 20 at that distance. For a 50-year Earth rock, the closest passes per year (with the doom tests' Earth) are 0.38 AU in year 0, then nothing under 0.5 AU until year 21, then several from year 21 on. So a rock is normally found at the start, and sometimes not until about 30 years out.
- **The alert** names the target and the impact date, with the years left, and focuses the rock. A rock without a `DoomsdayAsteroidDB` keeps the old wording.
- **A survey find** also counts as detection. The alert is posted first, then the captain's report.
- **Countdown.** A faction gets a reminder only for a mark it was already past when it found the rock. For example, a rock found 6 years out gets the 1-year reminder but not the 10-year one.
- **Who hears the outcome:**
  - every faction in `DetectedBy` or `AlienTechFoundBy`;
  - the faction whose weapon caused a deflection or shatter;
  - on impact, every faction with a colony on the target body, even one that never saw it coming.
- **Game master.** The game master faction never gets messages.
- **Dev tools.** The DebugWindow's doom asteroid panel has a **Detect now** button that posts the alert for the player. It sits next to **Scan for alien tech**, which now also posts the captain's report, and **Impact now**.

## The clock pauses on detection and impact

Decided by Jon, 2026-12-14: the **detection alert** and the **impact** pause the game clock for the player. The countdown reminders and the deflected / shattered briefings do not.

- It uses the event-log halts, like a finished survey or a warp exit. `DoomAsteroidComms.Detected` publishes `EventType.DoomAsteroidDetected` to the faction. `DoomAsteroidProcessor.Impact` publishes `EventType.DoomAsteroidImpact` to every faction it briefed. A faction's log that halts on the type stops the clock, and the pause reason shows the event's message.
- **Only the player.** The client turns both halts on for the player's faction when it starts a new game (`GameLifecycle.Activate`). They are not in `GameSettings.DefaultHaltOnEvents`, so headless games, the Playthrough harness and tests keep running unless they turn them on. `Game.FactionCanHaltClock` already stops NPC factions from pausing. The player can turn either off in the event log's halt settings. A save from before this change does not have them on.
- **Once per event.** Detection and the impact briefing are each posted once per faction (the comms dedupe), so each pauses once.
- **When it lands.** For the impact, `Game.RefreshHaltingInterupts` ends the step one hour after the predicted impact (the processor runs hourly in a viewed system), so the clock stops right after the hit, not at the end of a long tick. Detection has no date to aim at, so that pause lands at the end of the tick it happened in. In a Background system (not viewed) the processor runs every ten hours, so the impact can come up to ten hours late.
- Officer Comms opens on both, because both briefings are `Alert`, and it reads the comms while paused.

## Test start: Doom Asteroid Impact (Test)

The scenario `Pulsar4x.Scenario.DoomAsteroidImpact` (`GameData/scenarios/doom-asteroid-impact`) is the Warp Tech Start with end-of-life on, plus `"DoomAsteroidDays": 3` in its DefaultStart. `GameSetup.Create` then makes Ellie hit the starting body 3 days after the start, and marks it detected by the player (the alert is already in Officer Comms). The player's Warp Tech ships are at Earth. Pick it on the new-game screen, then advance time: about 3 days in, the clock pauses, the impact briefing opens and the impact replay is saved.

`DoomAsteroidDays` is a new DefaultStart field (`ScenarioManifest.ScenarioStart`). Any scenario can set it. It does nothing when end-of-life is off.

## How to try it in game

1. Start a Sol game with **End-of-life start** ticked. The rock is created then.
2. Advance the clock an hour. If the rock is within 0.5 AU of Earth (usually it is at the start), the Officer Comms window opens with the administrator's alert. Press **Focus** to jump to the rock.
3. If it does not open, the rock is further out. Select the rock (or its contact) in the DebugWindow and press **Detect now**.
4. **Scan for alien tech** gives a captain's Discovery message. **Impact now** gives the sombre impact briefing.
5. Deflect or shatter the rock by firing on it, as described in the sandsim plan.

## Open questions for Jon

1. **Detection range.** Is 0.5 AU from a colony or any sensor right? The sensor contact path probably never fires, because the rock's `SensorProfileDB` is empty (sandsim plan, open item 2). Should it be range-based per sensor instead?
2. ~~**Should the alert, the 1-year warning and the impact pause the clock?**~~ Decided 2026-12-14: detection and impact pause, the countdown does not. See above.
3. **Categories.** Deflected and shattered are `Event`, so the window does not pop open for them. Only Tutorial and Alert do that. Should good news pop too?
4. **Speaker.** The home colony's administrator always speaks, even when the target is another colony's body. Should it be the target colony's administrator?
5. **More countdown marks.** Add a 25-year mark, and one at 30 days? The marks are `DoomAsteroidComms.CountdownYears`.
6. **Other factions.** NPC factions get messages too (`FactionCommsDB` is per faction). Is that harmless, or should only player factions get them?
7. **Follow-up thread.** Should the captain's Discovery report start a research lead, or a Chief Scientist follow-up? This is sandsim plan open item 4.

## Tests

`Pulsar4X.Tests/DoomAsteroidCommsTests.cs` runs on one Warp Tech quickstart and covers:
- the alert on detection, from the real administrator, with the impact date and focus, posted once over two processor runs;
- a faction with nothing in range does not see the rock;
- the alien core reported by the surveying ship's captain, once;
- the countdown at 10 and 1 years, with the 10-year reminder skipped for a late find;
- the shattered briefing, once over two blasts;
- the deflected briefing to a shooter that never detected the rock;
- the sombre impact briefing to a faction with a colony on the target, once;
- detection pausing the player's clock once, when its log halts on it.

`Pulsar4X.Tests/DoomAsteroidImpactScenarioTests.cs` builds the test start and runs it: the rock starts detected, hits about 3 days in, and the clock stops within two hours of the hit with the impact as the pause reason.
