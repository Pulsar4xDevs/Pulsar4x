# Officer comms and the first-steps tutorial

Built 2026-12-14 on branch `advisor-comms`, tests pass (`OfficerCommsTests`), **not played**. Delete once played.

## What is built

- **Engine** (`GameEngine/Comms/`). `FactionCommsDB` on the faction entity (added on first use) holds `CommsMessage`s and the tutorial state; it is saved with the faction. Kept: 100 messages, oldest acknowledged go first.
- **Speakers.** `CommsSpeakerResolver` picks a real person: Administrator = the city-hall chair holder of the named colony, else of the faction's colonies in order (home first); Captain = the named ship's captain, else a fleet flagship's, else any captained ship; ChiefScientist = the first scientist commander. An empty post falls back to an office ("Colonial Administration", "Fleet Operations", "Science Directorate") with no portrait. Name, title ("Administrator of Earth", "Captain, <ship>") and portrait seed are copied into the message when posted.
- **Posting.** `FactionComms.Post` / `PostFromAdministrator` / `PostFromCaptain`, one call, optional focus entity and dedupe key.
- **Event hooks.** `CommsBriefings.AsteroidAlert` (administrator, Alert, focus the rock, once per asteroid; names the target and impact date for a doom asteroid), `SurveyDiscovery` (captain, Discovery), `DoomAsteroidCountdown` and `DoomAsteroidOutcome` (administrator). The doom asteroid calls them on detection, the alien-core survey find, 10 and 1 years out, deflection, shattering and impact: see [doom-asteroid-comms.md](doom-asteroid-comms.md).
- **Tutorial.** `TutorialDirector.Steps`: welcome and the colony steps (administrator), then the ship. Early Tech 1219: Starship I starts with her captain ashore (`CaptainAshore` on the start fleet) and with no cargo hold or shuttle bay, so the administrator ("Colony Head") brings in the ship, has the player plot a geo survey of Luna (an empty-chair `GeoSurveyCommand` plots the trip and the survey), waits for the survey, and asks for the captain to be seated. The captain then speaks: design a ship with a hold or shuttle bay, build one or refit Starship I (a refit needs her home from Luna first), Colonize on Luna's card, design a Prefab Warehouse of their own in the Component Designer (no research needed), queue it, and last, refuel at Earth; then the drop-pod note, and the administrator closes. A step whose engine trigger is already met when its turn comes (a captained cargo ship in Warp Tech) is passed over with no message. Each step has a Next button; order triggers finish in the engine (`Check`, after each command and from `EngineGameServer.OnGlobalDateChanged`), the focus, pin, window and click steps are reported by the client. Skip ends it for good.
- **Api.** `CommsSnapshot` on `GameEventType.CommsChanged` (initial state, every clock advance, after each comms command), `IClientGalaxy.Comms`. Commands on the faction: `MarkCommsRead`, `DismissComms`, `StartTutorial`, `AdvanceTutorial(stepId)`, `SkipTutorial`, `PostCommsPreview` (dev tools).
- **Client.** `OfficerCommsWindow` (toolbar button next to Factions): portrait, name, title, body, action hint, Next / Acknowledge / Skip Tutorial / Focus, and an inbox. It opens itself, without taking focus, when a new tutorial or alert message arrives. Settings: "Show Tutorial Briefings" (on by default; off ends a running tutorial). The tutorial starts on its own only in the first 30 game days. Dev tools: "Show Comms Preview".

## Open questions for Jon

1. Steps are C# data in `TutorialDirector.Steps`. Move them to basemod JSON?
2. The toolbar button reuses the Commanders icon. A comms icon?
3. ~~Should the asteroid alert pause the clock?~~ Decided 2026-12-14: detection and impact pause for the player, through event-log halts ([doom-asteroid-comms.md](doom-asteroid-comms.md)).
4. Who speaks when there are many colonies: the home colony's administrator always, or the colony the message is about (already supported by `about`)?
