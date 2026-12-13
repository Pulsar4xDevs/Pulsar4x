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

## How to try it in game

1. Start a Sol game with **End-of-life start** ticked. The rock is created then.
2. Advance the clock an hour. If the rock is within 0.5 AU of Earth (usually it is at the start), the Officer Comms window opens with the administrator's alert. Press **Focus** to jump to the rock.
3. If it does not open, the rock is further out. Select the rock (or its contact) in the DebugWindow and press **Detect now**.
4. **Scan for alien tech** gives a captain's Discovery message. **Impact now** gives the sombre impact briefing.
5. Deflect or shatter the rock by firing on it, as described in the sandsim plan.

## Open questions for Jon

1. **Detection range.** Is 0.5 AU from a colony or any sensor right? The sensor contact path probably never fires, because the rock's `SensorProfileDB` is empty (sandsim plan, open item 2). Should it be range-based per sensor instead?
2. **Should the alert, the 1-year warning and the impact pause the clock?** This is officer-comms open question 3, and nothing pauses today.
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
- the sombre impact briefing to a faction with a colony on the target, once.
