# Officer comms and the first-steps tutorial

Built 2026-12-14 on branch `advisor-comms`, tests pass (`OfficerCommsTests`), **not played**. Delete once played.

## What is built

- **Engine** (`GameEngine/Comms/`). `FactionCommsDB` on the faction entity (added on first use) holds `CommsMessage`s and the tutorial state; it is saved with the faction. Kept: 100 messages, oldest acknowledged go first.
- **Speakers.** `CommsSpeakerResolver` picks a real person: Administrator = the city-hall chair holder of the named colony, else of the faction's colonies in order (home first); Captain = the named ship's captain, else a fleet flagship's, else any captained ship; ChiefScientist = the first scientist commander. An empty post falls back to an office ("Colonial Administration", "Fleet Operations", "Science Directorate") with no portrait. Name, title ("Administrator of Earth", "Captain, <ship>") and portrait seed are copied into the message when posted.
- **Posting.** `FactionComms.Post` / `PostFromAdministrator` / `PostFromCaptain`, one call, optional focus entity and dedupe key.
- **Event hooks.** `CommsBriefings.AsteroidAlert` (administrator, Alert, focus the rock, once per asteroid; names the target and impact date for a doom asteroid), `SurveyDiscovery` (captain, Discovery), `DoomAsteroidCountdown` and `DoomAsteroidOutcome` (administrator). The doom asteroid calls them on detection, the alien-core survey find, 10 and 1 years out, deflection, shattering and impact: see [doom-asteroid-comms.md](doom-asteroid-comms.md).
- **Tutorial.** `TutorialDirector.Steps`, read from `GameData/basemod/tutorial.json` (see Tutorial steps file below): welcome and the colony steps (administrator), then the ship. Early Tech 1219: Starship I starts with her captain ashore (`CaptainAshore` on the start fleet) and with no cargo hold or shuttle bay, so the administrator ("Colony Head") brings in the ship, has the player plot a geo survey of Luna (an empty-chair `GeoSurveyCommand` plots the trip and the survey), waits for the survey, and asks for the captain to be seated. The captain then speaks: design a ship with a hold or shuttle bay, build one or refit Starship I (a refit needs her home from Luna first), Colonize on Luna's card, design a Prefab Warehouse of their own in the Component Designer (no research needed), queue it, and last, refuel at Earth; then the drop-pod note, and the administrator closes. A step whose engine trigger is already met when its turn comes (a captained cargo ship in Warp Tech) is passed over with no message. Each step has a Next button; order triggers finish in the engine (`Check`, after each command and from `EngineGameServer.OnGlobalDateChanged`), the focus, pin, window and click steps are reported by the client. Skip ends it for good.
- **One-off lessons** (30 Dec 2026). `TutorialLessons`: short lessons that an event starts, once per game, apart from the steps above. Each one waits while the first steps run. The first is the fluid tanks lesson, on the first fluid tanks storage warning; see `plans/stock-rules-qol.md`, "First fluid tanks warning: a one-off lesson".
- **Api.** `CommsSnapshot` on `GameEventType.CommsChanged` (initial state, every clock advance, after each comms command), `IClientGalaxy.Comms`. Commands on the faction: `MarkCommsRead`, `DismissComms`, `StartTutorial`, `AdvanceTutorial(stepId)`, `SkipTutorial`, `PostCommsPreview` (dev tools).
- **Client.** `OfficerCommsWindow` (toolbar button next to Factions): portrait, name, title, body, action hint, Next / Acknowledge / Skip Tutorial / Focus, and an inbox. It opens itself, without taking focus, when a new tutorial or alert message arrives. Settings: "Show Tutorial Briefings" (on by default; off ends a running tutorial). The tutorial starts on its own only in the first 30 game days. Dev tools: "Show Comms Preview"; Debug window, "Tutorial Steps / Editor".

## Tutorial steps file

- `TutorialStepFile` reads, checks and writes `basemod/tutorial.json`. It is not a blueprint file, so `modInfo.json` does not list it; the builds copy it with the rest of GameData. The same file is embedded in GameEngine and stands in when no file is found or it is broken.
- Which file a run loads and saves (`FindPath`): a copy with its own `<app>/Data` (published, tests) uses its mods folder; a build run from a checkout uses that checkout's `GameData/basemod`, not the shared `~/.local/share/Pulsar4X/Pulsar4X/Mods` copy; anything else uses the mods folder.
- `TutorialEditorWindow` (Host/DevTools) shows each step's state, trigger and pass-over rule, and edits the list. A valid edit runs at once (`TutorialDirector.ApplySteps`): a faction in the middle of the tutorial stays on its step by id. Save JSON writes the file.
- No behaviour hangs on a step id. The special rules hang on triggers: `CargoDesignSaved` is passed over only when a cargo ship exists, `TimeAdvanced` is never passed over.
- A save game keeps the step's index, not its id: if we reorder or remove steps, a save made in the middle of the tutorial can load on another step.

## Open questions for Jon

1. Steps in basemod JSON? Done 2026-12-26: `GameData/basemod/tutorial.json`.
2. The toolbar button reuses the Commanders icon. A comms icon?
3. ~~Should the asteroid alert pause the clock?~~ Decided 2026-12-14: detection and impact pause for the player, through event-log halts ([doom-asteroid-comms.md](doom-asteroid-comms.md)).
4. Who speaks when there are many colonies: the home colony's administrator always, or the colony the message is about (already supported by `about`)?
