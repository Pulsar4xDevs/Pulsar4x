# Doom asteroid on officer comms

Built 2026-12-14 on branch `doom-asteroid`. Tests pass (`DoomAsteroidCommsTests`). **Not played.** Jon was away, so the choices below are defaults and are flagged for review.
This joins [doom-asteroid-sandsim.md](doom-asteroid-sandsim.md) (the rock) to [officer-comms.md](officer-comms.md) (the messages). Fold it into those two once played.

## What is built

`DoomAsteroid/DoomAsteroidComms` decides which faction hears what. `Comms/CommsBriefings` holds the words. Every message has a per-asteroid dedupe key. The keys live in each faction's `FactionCommsDB`, so each message is posted at most once per faction.

| When | Who speaks | Category | Key | Hook |
|---|---|---|---|---|
| The faction first sees the rock | home colony administrator | Alert | `asteroid-alert:<id>` | `DoomAsteroidProcessor` (hourly) → `CheckDetection` |
| Belt sighting: an NPC belt miner's passive sensor sees it on its confirming pass (from 4.75 years before impact) | each unaware faction's home administrator, naming the NPC and its ship | Alert | `asteroid-alert:<id>` | `DoomAsteroidProcessor` (hourly) → `CheckBeltSighting` |
| Late discovery, the fallback: nobody has made it public 4 years before impact (campaign starts) | each unaware faction's home administrator, naming the NPC that went public | Alert | `asteroid-alert:<id>` (the same key, so never a second alert) | `DoomAsteroidProcessor` (hourly) → `CheckLateDiscovery` |
| 10 years and 1 year to impact, still inbound | home administrator | Alert | `doom-countdown-<n>:<id>` | same, `CheckCountdown` |
| A geo survey finds the alien guidance core | captain of the surveying ship (a fleet's flagship captain when a fleet surveys) | Discovery | `doom-alien-tech:<id>` | `GeoSurveyProcessor` → `DoomAsteroidScan.Scan(…, surveyor)` → `AlienTechFound` |
| Deflected | home administrator | Event | `doom-deflected:<id>` | `DoomAsteroidDamage.Announce` → `Outcome` |
| Shattered | home administrator | Event | `doom-shattered:<id>` | same |
| Impact (sombre) | home administrator | Alert | `doom-impacted:<id>` | `DoomAsteroidProcessor.Impact` → `Outcome` |

- **Detection** is recorded in the new `DoomsdayAsteroidDB.DetectedBy` (faction → date). A faction sees an inbound rock when it has a sensor contact on it: a passive sensor picked up the sunlight it reflects (albedo 0.1, 500 m radius). Since 2026-12-14 there is no proximity rule. See [sensor-rework.md](sensor-rework.md).
- **The rock comes with the alert** (2026-12-18, job doom-alert-1218). `Detected` makes the faction track the rock (`DoomTracking.Track`): its contact is pushed to the faction's clients at once, so the alert's rock is on the map. Before, a sensor scan's contact was never pushed (agent-notes, "A sensor scan's new contact never reaches the client mid-game"), so the player got the alert with no rock to see: it looked like an alert before any detection. The rock is owned by the game master faction, so a contact is the only way a faction sees it. `KeepTracked` (hourly) keeps each finder's contact: a passive sensor drops the rock when its reflection fades as it swings away (about three months after the Warp Tech Start's first sighting).
- **When, measured 2026-12-18.** In the Warp Tech and Early Tech starts (Ellie 5.5 km of rock, impact 2100-01-01) Earth HQ's passive sensor first sees her on 2051-03-24, about 2.0 AU out, 15 months in. The contact holds about 89 days, then she swings out of reach. Luna Concord's sensor sees her the same day. The older figures below are for the 1 km default rock.
- **Belt sighting** (campaign slice 1, 2026-12-22). This is now the main way the rock goes public. See "Belt sighting" below.
- **Late discovery** (campaign starts, 2026-12-18; the fallback since 2026-12-22). The game setup sets `DoomsdayAsteroidDB.LateDiscoveryDate` for an end-of-life rock: `LateDiscoveryYears` (4 since 2026-12-22, was 5) before the impact, but never before `LateDiscoveryEarliestShare` (75 %) of the time from the start has passed (`DoomAsteroidComms.LateDiscoveryDate`). On that date, if the rock is still inbound, an NPC comes across it by chance (`LateDiscoverer`: an NPC with a colony on the target, else in the rock's system; a colony with a sensor first, then the lowest faction id; Americas Compact in the Warp Tech Start, Euro Consortium in Early Tech). The NPC records its own detection, then every faction that had not seen the rock gets the alert naming the NPC, the `DoomAsteroidDetected` event ("made public by …", which pauses the player's clock) and the rock on its map. A faction that already found it hears nothing more. It runs once (`LateDiscoveryBy` keeps the NPC). With no NPC in the system nothing happens. An NPC's own earlier sighting stays private: only the date makes the rock public. Rocks made outside the game setup (tests, dev tools) have no date.
- **When.** Earth's starting Passive Scanner sees the rock at about 0.41 AU when it is fully lit (0.46 AU before sensor-rework phase 2 counted only the in-band light). On the last approach it comes from the Sun's side and is only about 5 % lit. Measured in phase 1: a 50-year rock is first seen about 15 years in; a rock placed 10 years or less out is seen about 38 days before impact. Phase 2 makes these slightly later; they were not re-measured.
- **The alert** names the target and the impact date, with the years left, and focuses the rock. A rock without a `DoomsdayAsteroidDB` keeps the old wording.
- **A survey find** also counts as detection. The alert is posted first, then the captain's report.
- **Countdown.** A faction gets a reminder only for a mark it was already past when it found the rock. For example, a rock found 6 years out gets the 1-year reminder but not the 10-year one.
- **Who hears the outcome:**
  - every faction in `DetectedBy` or `AlienTechFoundBy`;
  - the faction whose weapon caused a deflection or shatter;
  - on impact, every faction with a colony on the target body, even one that never saw it coming.
- **Game master.** The game master faction never gets messages.
- **Dev tools.** The DebugWindow's doom asteroid panel has a **Detect now** button that posts the alert for the player. It sits next to **Scan for alien tech**, which now also posts the captain's report, and **Impact now**.

## Belt sighting (campaign slice 1, 2026-12-22)

Built on branch `ada-campaign-asteroid-1222b`. Tests pass (`DoomAsteroidBeltSightingTests`, `ProspectGoalTests`). **Not played.** These are defaults, open to review.

- **Who.** Luna Concord (Nimble Expansion) has a new AI goal, `Prospect` (`Factions/Ai/ProspectPlanner.cs`). Since 2026-12-22 (job early-tech-campaign-1222) it starts with its Prospector, "Concord Prospector" (`ship-design-lode-prospector`: the Passive Sensor S50, an asteroid miner, warp, 2,000 m³ of methalox), in its own fleet. The Prospect goal sends it prospecting the main belt (2.1-3.3 AU), moving to a new belt body every 180 days; hands-off, it leaves on the second brain pass (day 60 of the 2050 start, `LunaConcordStartTests`). If Luna has no belt miner, its Economy goal puts up a shipyard (before a second lab) and the Prospect goal then orders the catalog Prospector there (`AiShipRole.BeltMiner`: a passive sensor and an asteroid miner). That is only a fallback now: Luna's construction site makes 8 points a day against the yard's 20,000 (about seven years), the yard needs copper, Concrete and stainless steel that nobody sells to Luna, and Luna has no factory for the Prospector's parts. Luna's data in `scenarios/warp-tech-start/colonies.json` also has the shipyard and the Prospector's part designs.
- **Luna's food and water** (2026-12-22). Luna used to start with 60 days of food and two farms (4,000 kg a day against 6,000 eaten), so the brain's Survive guard (`FoodWaterDays`, 120 for Nimble Expansion) held all building and ship orders from day 0. Now it has four farms (8,000 kg a day: the food holds at about 166 days with no help), 180 days of food (1,080,000) and 720 days of water at the guard's count (8,640,000; the real draw, people plus farms, is about 18,000 a day, so the guard holds for about 400 days). Luna has no water deposit and its general storage is about 12,500 m³, so water is still a stock and a later trade, as in "Off-Earth water industry is a later step" (agent-notes). Wages still cost Luna more than its tax brings in, so after a month or two its money runway (under 9 months) stops new building; Prospect moves do not wait on it.
- **The close look.** Luna's own passive sensor sees the rock about 15 months in, privately (`CheckDetection`). It stays private until the rock comes back up into the belt on its confirming pass (`DoomAsteroidComms.PublicSightingFrom`, 4.75 years before impact). Then an idle miner goes to look at it (`MoveToBodyCommand` to the rock).
- **The sighting.** `CheckBeltSighting` runs hourly from `PublicSightingFrom` on. It asks whether each NPC ship that is a belt miner sees the rock with its own working passive sensor, from where it is now (`SightedBy` → `SensorTools.GetDetectedEntites`, the scan's own sums). The first that does makes the rock public (`MakePublic`): every faction that had not seen it gets the alert naming the NPC and the ship. This happens once, and it clears the fallback date. A player ship never counts.
- **Why a close look.** The S50 sees the Sol start's 5.5 km rock only about 0.02-0.03 AU away (measured 2026-12-22), so a miner parked at a belt body would almost never see it by chance.
- **Timing.** Impact stays 2100-01-01, 50 years after a 2050-01-01 start. The rock's orbit: a ≈ 2.0 AU, e ≈ 0.57, period 2.86 years, aphelion about 3.16 AU. Its last aphelia are about 1.5, 4.4 and 7.2 years before impact. The window opens at 4.75 years (the rock is at about 3.0 AU, climbing to its second-to-last aphelion). A miner that is idle then is sent at once, so the public alert comes about 4.5-4.7 years before impact. The fallback moved from 5 to 4 years: at 5 it would always cut in first.
- **Early Tech** (2026-12-22). Early Tech inherits the Warp Tech Start's rock and date (its `DefaultStart` sets neither, so `ScenarioStart.Merge` keeps Warp Tech's) and removes Warp Tech's Luna colony, so it brings Luna Concord back as `colony-early-luna-concord` in `scenarios/early-tech/colonies.json`: the same farms, food, water and money, Early Tech parts, and its "Concord Prospector", a "Lunar Prospector" (`early-ship-design-lunar-prospector` in `scenarios/early-tech/ships.json`: the S50, an asteroid miner, a Raptor, a 3,000 m³ tank, about 15.6 km/s full; no warp). A reaction-drive miner does no belt stints. Once Luna tracks the rock (about 15 months in) it climbs to Earth orbit (about 3.6 km/s), since a reaction-drive transfer from a moon to the Sun's bodies is not planned. It waits there until a transfer sent now would arrive on the confirming pass, between `PublicSightingFrom` and the fallback (`ProspectPlanner.ArrivesOnTheConfirmingPass`). A sweep from Earth orbit (measured 2026-12-22) found the first such launch about 2.9 years before the window opens, at 6-9.4 km/s, with more windows after. The rock is too small to have a gravity well, so the trip is a flyby (the move goal then fails with "not in the destination gravity well", which is harmless), and the S50 sighting on the way past makes the rock public. Hands-off with a rock seven years out it went public 4.71 years before the impact (`EarlyTechCampaignTests`). In the 50-year start the Prospector waits in Earth orbit for about 42 years; nothing services it. Luna's water lasts about 16 months in Early Tech, as nobody sells it to Luna there (see agent-notes).
- **The player's own sensors** still find the rock about 15 months in (Earth HQ's passive scanner, see above). In the Warp Tech and Early Tech starts the player usually knows long before any NPC goes public, and then hears nothing more from it.

## Guidance core salvage (campaign slice 1, 2026-12-22)

A survey that finds the alien guidance core (`DoomAsteroidScan.Scan`) also makes it a dig site on the rock (`DoomAsteroidScan.RevealCore`: an `ArtefactDB`, made once). Nothing marks it before the survey. Its parts, by default, are an alien warp drive, an alien jump drive and an alien power plant (`CoreTemplates`: `alcubierre-warp-drive`, `jump-drive`, `steam-turbine-reactor`). Each is a Game Master design named "Alien ..." at the template's default sizes, except the power plant, which is 4,000 kg (`CorePowerPlantMassKg`, about 37 kW, its fuel sealed inside). We added the power plant on 2026-12-22 so the salvage is a real skip in Early Tech. The alien warp drive needs about 19 kW to hold its bubble and a 1.7 GJ charge to make one. An Early Tech Starship makes about 11 kW from solar panels, which fade in the belt, so with the drive alone it could not warp. With the drive, the power plant and one more 2 t battery it warps from Earth orbit and from the belt with no warp research (`DoomCoreSalvageTests.OnEarlyTech_TheCoresWarpDriveAndPowerPlant_LetAStarshipWarp_WithNoWarpResearch`). In Early Tech warp sits behind Gravitic Theory, Spacetime Metric Theory and Early Warp Drive (5,000 RP), and the salvage module behind Salvage Operations (500 RP). A ship with a salvage module cuts them out (`SalvageOrder.Kinds.RecoverArtefact`, `Artefacts.Work`). It can be in orbit round the body or, for a small rock, alongside it within its salvage range (`Artefacts.RecoverRefusal`). Studying a part teaches the faction to build that drive (`ReverseEngineering.Study`), ahead of its own research. A core destroyed by weapons leaves nothing (`Artefacts.CoreDestroyed`). When there are parts, the captain's report says they can be cut out. Tests: `Salvage/DoomCoreSalvageTests`. The Gravitational Surveyor needs only Gravitic Theory, a starting tech in both Sol starts, so an anomaly flyby needs no warp; the tech tree is unchanged.

## The clock pauses on detection and impact

Decided by Jon, 2026-12-14: the **detection alert** and the **impact** pause the game clock for the player. The countdown reminders and the deflected / shattered briefings do not.

- It uses the event-log halts, like a finished survey or a warp exit. `DoomAsteroidComms.Detected` publishes `EventType.DoomAsteroidDetected` to the faction. `DoomAsteroidProcessor.Impact` publishes `EventType.DoomAsteroidImpact` to every faction it briefed. A faction's log that halts on the type stops the clock, and the pause reason shows the event's message.
- **Only the player.** The client turns both halts on for the player's faction when it starts a new game (`GameLifecycle.Activate`). They are not in `GameSettings.DefaultHaltOnEvents`, so headless games, the Playthrough harness and tests keep running unless they turn them on. `Game.FactionCanHaltClock` already stops NPC factions from pausing. The player can turn either off in the event log's halt settings. A save from before this change does not have them on.
- **Once per event.** Detection and the impact briefing are each posted once per faction (the comms dedupe), so each pauses once.
- **When it lands.** For the impact, `Game.RefreshHaltingInterupts` ends the step one hour after the predicted impact (the processor runs hourly in a viewed system), so the clock stops right after the hit, not at the end of a long tick. Detection has no date to aim at, so that pause lands at the end of the tick it happened in. In a Background system (not viewed) the processor runs every ten hours, so the impact can come up to ten hours late.
- Officer Comms opens on both, because both briefings are `Alert`, and it reads the comms while paused.

## Test start: Doom Asteroid Impact (Test)

The scenario `Pulsar4x.Scenario.DoomAsteroidImpact` (`GameData/scenarios/doom-asteroid-impact`) is the Warp Tech Start with end-of-life on, plus `"DoomAsteroidDays": 3` in its DefaultStart. `GameSetup.Create` then makes Ellie hit the starting body 3 days after the start, and marks it detected by the player (the alert is already in Officer Comms). The player's Warp Tech ships are at Earth. Pick it on the new-game screen, then advance time: about 3 days in, the clock pauses, the impact briefing opens and the impact replay is saved.

Its alert at the start comes with the rock already on the player's map (the detection tracks it). This forced detection is kept: the rock is about 0.03 AU out and the home sensors see its reflection within the first hours anyway (`DoomAsteroidImpactScenarioTests`).

`DoomAsteroidDays` is a new DefaultStart field (`ScenarioManifest.ScenarioStart`). Any scenario can set it. It does nothing when end-of-life is off.

## How to try it in game

1. Start a Sol game with **End-of-life start** ticked. The rock is created then.
2. Advance the clock an hour. If the rock is within 0.5 AU of Earth (usually it is at the start), the Officer Comms window opens with the administrator's alert. Press **Focus** to jump to the rock.
3. If it does not open, the rock is further out. Select the rock (or its contact) in the DebugWindow and press **Detect now**.
4. **Scan for alien tech** gives a captain's Discovery message. **Impact now** gives the sombre impact briefing.
5. Deflect or shatter the rock by firing on it, as described in the sandsim plan.

## Open questions for Jon

1. ~~**Detection range.**~~ Replaced 2026-12-14 by sensor detection of reflected sunlight ([sensor-rework.md](sensor-rework.md), whose open questions 1-2 cover the ranges).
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

`Pulsar4X.Tests/DoomAsteroidDetectionGateTests.cs` (2026-12-18) covers: no alert, event or map contact in the first 180 days of the Warp Tech and Early Tech starts; the alert within the hour of the home sensors' first contact, once, with the rock kept on the map for 200 days after; the late discovery's alert to the player naming the Earth NPC, once, with the rock on the map; no second alert when the player found it first; the late discovery date; the impact test start's rock on the map from the start.

`Pulsar4X.Tests/DoomAsteroidImpactScenarioTests.cs` builds the test start and runs it: the rock starts detected, hits about 3 days in, and the clock stops within two hours of the hit with the impact as the pause reason.
