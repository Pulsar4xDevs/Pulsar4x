# Pulsar4X multiplayer plan (25 Nov 2026, NZDT; approved by Jon 3 Dec 2026, NZDT)

## Core principles

These two rules decide every design question below. Where a section conflicts with them, the rules win.

1. **Never trust the client (absolute).** The server is authoritative. It issues and tracks sessions itself, validates *every* client request (commands, queries, time control, focus) against the session's faction, and sends each client **only what that player's faction should know**. No full-state dumps with client-side filtering, no live DataBlobs, no `Game.Save` payloads on the wire. If the server hasn't been told a client may see it, the client doesn't get it. The projector (`GameEngine/Api/GameProjector.cs` plus `EntityManager.GetFilteredEntities`) is the visibility boundary; a session the server did not issue is refused.
2. **Don't send what the client can compute (default, may bend).** Prefer sending *inputs and parameters* (orbit elements, orders, start state plus thrust, a seed) over derived per-tick state (positions along an orbit, per-tick resource levels). The client already propagates orbits locally. Bending is fine for: desync correction (periodic resync of a drifting value), results that are expensive for the client to compute, results that depend on hidden or RNG state the client must not have, and anything where the inputs themselves are secret (rule 1 wins: send the result instead). Note the reason in code when bending.

Both rules apply to the in-process client too, so single-player and network play share one contract.

Survey of commit `ddfdf94e` (25 Nov 2026). Existing design: `Pulsar4X/docs/design/api-layer.md` (phases 1–6 done; phase 7 is a stub). No live networking in the tree.

## Current state

### Time stepping

`MasterTimePulse` (`GameEngine/Engine/MasterTimePulse.cs`) is the shared clock: `StartTime` / `PauseTime` / `TimeStep`, `Ticklength` (sim dt, default 1 h), `TickFrequency` (wall delay between ticks). `SimulateTimeUntil` loops `AdvanceOneStep`: compute the next interrupt, run every non-stasis system to that date, then set `GameGlobalDateTime`. If `GameSettings.EnableMultiThreading` is true (default **false**), systems are `Parallel.ForEach`'d; otherwise they run sequentially.

Each system has a `ManagerSubPulse` (`ManagerSubPulse.cs`): hotloop processors fire at their own frequencies, plus a dated instance-processor queue. Cross-system jumps are synchronized with master-pulse interrupts. Halt-on-event and `PauseOnAction` can cap the pulse via `AddHaltingInterupt`. `Game.FactionCanHaltClock` (`Game.cs`) currently allows only `LocalHumanFactionId` (or anyone, if no human is recorded — headless/tests). `IGameServer.SetTimeControl` does **not** apply that check: any session can pause, start, or change speed.

### Determinism

The engine is not built for lockstep. Each `EntityManager` holds a `System.Random` seeded from `GameSettings.MasterSeed` (default 12345678). On a **new** game, child managers store a derived `_rngSeed` but construct `new Random(seed)` with the incoming parameter (often `-1`), so live streams may not match the saved seed until a load (which correctly uses `_rngSeed`). Processors are discovered with `Assembly.GetTypes()` (`ProcessorManager.cs`) — registration order is not a guaranteed contract. Entity iteration uses `Dictionary.Values`, not an id sort. Orbital math is `double` throughout `Pulsar4X.Orbital`. Parallel system ticks are optional and each system has its own RNG, but shared global state still needs care.

### Client / engine seam

`Pulsar4X.Api` is the contract: `IGameServer`, `IGameClient`, `Commands`, `Snapshots`, `Events`, `Time`, `Session`. `EngineGameServer` (`GameEngine/Api/EngineGameServer.cs`) implements `IGameServer` and is already described as headless-capable. `InProcessAdapter` (`Pulsar4X.Api/Clients/InProcessAdapter.cs`) is the current `IGameClient`: it queues server events and applies them to `IClientGalaxy` on `Update()`. `Pulsar4X.Client.Host/GameLifecycle.cs` owns the engine `Game`, one `EngineGameServer`, and one `InProcessAdapter`. `Pulsar4X.Client` references only Api + Orbital.

`Connect` issues a `PlayerSession` (Guid + `FactionId`). Binding to the GameMaster faction requires `ConnectRequest.SpaceMasterCredential` (`"sm:in-process-host"`). `ModManifestHash` is on the request but not checked. `Subscribe` is push-based: immediate `TimeChanged`, faction snapshot, a `SystemRevealed` (`SystemSnapshot`) for every `FactionInfoDB.KnownSystems` entry, then fleets, research, designs, commanders, stances, and the event-log backlog. Deltas follow from `MessagePublisher` (faction-filtered) and clock events. `SubmitCommand` ownership-checks (`FactionOwnerID` or the faction itself, plus a few trade/haul exceptions) then `CommandTranslator`. Two query exceptions exist: `PreviewMove` and `AppraiseGood`. `SetSystemFocus` is currently one focus per server; the comment says per-session focus waits on networking. `IDesignDataProvider` is an in-process downcast to `EngineGameServer` (documented gap).

### Faction ownership and visibility

`EntityManager.GetFilteredEntities` is the FoW rule: the GameMaster sees everything; a normal faction sees (1) entities it owns, (2) neutrals on its `VisibleByDefaultDB` list (stars, planets, …), (3) other factions' ships/colonies only if a `SystemSensorContacts` entry exists or the owner granted `Positions` / `Trade`. `GameProjector.ProjectSystem` (`GameEngine/Api/GameProjector.cs`) projects only those entities and strips owner-only views (industry, cargo, labs, …). The event bridge drops add/change/rename/reveal for entities the subscriber cannot see (a mineral-deposit leak was fixed in `3b94fbfc`, 14 Jun 2026). Knowledge lives on `FactionInfoDB`: `KnownSystems`, `SensorContacts`, `KnownJumpPoints`.

### Save / load

`Game.Save` / `Game.Load` (`Game.cs`): Newtonsoft JSON, `TypeNameHandling.Objects`, `PreserveReferencesHandling.Objects`, `NonPublicResolver`, then `Rehydrate` (processors, event logs, `AfterLoad` migrations). This is a full-world host save, not a client payload.

### Previous networking

A Lidgren Server/Client lived in a `Networking` project (from ~10 Oct 2017). The project was removed 24 Apr 2018 (`81634ccd`). Lidgren was re-added as a .NET 6 dependency in 2021 and is gone again. `Pulsar4X.Tests/NetworkTests.cs` is fully commented out. `GameEngine/Engine/Auth` (`AuthenticationToken`, `AccessControl`, `Player`) is leftover; `IsOwnedEntityAuthorized` returns `true`. Do not revive Lidgren or treat Auth as the FoW boundary — `GetFilteredEntities` + `GameProjector` are that boundary.

## Recommended architecture

**Authoritative headless server** running one `Game` + `EngineGameServer`. Clients send `GameCommand`, `TimeControlRequest`, and `SetSystemFocus`; they receive per-faction `GameEventEnvelope` streams. A new `MultiplayerAdapter : IGameClient` feeds the same inbound queue `InProcessAdapter` already applies. A new `Pulsar4X.Server.Host` exe (engine, no UI) loads/saves with `Game.Save`/`Load` and hosts the socket. Transport: WebSockets or SignalR (or raw TCP + MessagePack) serializing the existing records. Single-player stays zero-copy `InProcessAdapter`.

**Why not lockstep.** The sim is interrupt-driven and pause-heavy; it uses doubles, unordered dictionary/processor iteration, and an optional parallel system tick. Cross-platform bit-identical floats are unreliable. The API is already CQRS + push snapshots. Clients need not be deterministic; the server is the truth.

### Time control (real-time with pause)

One shared clock on the server. Suggested host policy:

- Host (or dedicated server) alone changes `Ticklength` / `TickFrequency`.
- Any connected human may pause. Unpause is host-only, or all-ready after a halt event.
- Extend `FactionCanHaltClock` to every connected human faction, not just `LocalHumanFactionId`.
- Accept commands while paused or running; apply immediately and push deltas.
- Do not barrier every pulse on client ACKs. A late or reconnecting client gets `PushInitialState` again.
- Make `SetSystemFocus` per-session so each client gets sub-step mover updates only for the system they are watching, and only for systems its faction knows (rule 1). Clients interpolate orbits locally between pushes (rule 2).

## Phased roadmap (rough sizes)

1. **Session hardening** (S, ~1 week): **implemented on branch `multiplayer` (3 Dec 2026)** — server-side session registry (forged, swapped-faction and disconnected sessions refused on every entry point), `ModManifestHash` check, a faction-binding authorizer hook (the seam for persistent faction tokens), SM credential switch for network hosts, host-only start/step/speed with validated values (any session may pause), focus limited to known systems. Still open from this phase: real token storage, and per-session focus (focus is still one per server).
2. **Transport + `Pulsar4X.Server.Host` + `MultiplayerAdapter`** (M–L, ~3–5 weeks): **implemented on branch `multiplayer` (4 Dec 2026)**, except the in-game client UI.
   - *Wire:* length-prefixed JSON frames over TCP carrying the existing `Pulsar4X.Api` records unchanged (`Api/Net/WireJson`, `WireProtocol`); no second schema. Polymorphic `GameCommand` / `IComponentView` resolve from a whitelist of Api-assembly types only. Frames never carry a session: a connection is bound to the session the server issued at connect. Inbound frames are capped at 64 KB before connect and 1 MB after, with a 15 s handshake deadline, 32 connections, and a slow-client drop at 20k queued frames.
   - *Server:* `Pulsar4X.Server.Host` (exe; `--scenario` or `--save`, `--port`, `--bind` (default 127.0.0.1), `--tokens`, `--slots`, `--require-mod-hash`) runs one `Game` behind `EngineGameServer` and `NetworkGameHost`. The host's own faction is set as `LocalHumanFactionId`, so only it may start, step or change speed; everyone else may pause.
   - *Client:* `RemoteGameServer : IGameServer` (TCP proxy) and `MultiplayerAdapter : IGameClient` (same replicated galaxy and per-frame `Update` as `InProcessAdapter`); `ClientFactory.CreateNetworkClient(host, port)`.
   - *Lobby:* an unauthenticated visitor can list claimable slots (faction id, name, claimed) and nothing else. Binding needs the faction's token (`FactionTokenStore`, a JSON file beside the host, outside the save, owner-only permissions on Unix, constant-time compare) through `FactionBindingAuthorizer`; the SM credential is disabled; a network client must name a faction (the server never picks one). Reconnecting with the token replaces the old connection; a dropped connection frees the slot.
   - *Per-session focus:* each session watches at most one known system; a system's sub-step clock and movers go only to its watchers; the final clock on stop is each session's own focused-system date.
   - *Mod check:* `ModManifestHasher` hashes mod folders (relative path + content); the host's `--require-mod-hash` makes `ExpectedModManifestHash` mandatory. The client still has to compute and send its hash, which waits for the join UI.
   - *Not done:* the in-game "join server" screen (client UI), TLS (run behind a VPN or tunnel, and bind to loopback unless you mean otherwise), request rate limiting, and a way for the host to mint tokens at runtime (today: `--slots` at start-up, tokens are printed and stored).
3. **Time-control policy** (S–M, ~1 week): **implemented on branch `multiplayer` (4 Dec 2026)**, except the client join screen (moved to phase 4).
   - *Several human factions:* `Game.AdditionalHumanFactionIds` (saved; empty in every single-player game and old save) plus `Game.IsHumanFaction(id)`. `LocalHumanFactionId` stays as the first human. A faction that becomes human has its NPC brain and its own hiring switched off for as long as a human plays it (`FactionAi.HasBrain`, `Recruitment.HiresForItself`). The client shows none of this unless "Multiplayer" is on under Settings, Display & Interface, Experimental (`GameSettings.ShowMultiplayer`, off by default). Every rule that meant "the player" now asks `IsHumanFaction`: who may halt the clock, who pays wages, who can be blocked by a negative balance, which colonies the market and crew rules treat as player colonies, and which factions the NPC catalog and NPC geo-plan skip. With one human they give exactly the old answers (checked by `SingleHumanGame_BehavesAsBefore` and the Playthrough/Market suites).
   - *Hosting:* `GameSetup.AddHumanFaction` founds another human faction (own species, one starting colony on a chosen body, a scientist and an administrator). `Pulsar4X.Server.Host --player "Mars Corp:mars"` (repeatable; `--player-species/-colony/-system/-funds`) adds them and issues each a lobby slot and token.
   - *Multiplayer scenarios (5 Dec 2026):* a scenario's `DefaultStart.AdditionalPlayers` (a list of `FactionName` / `FactionAbbreviation`) founds more human factions in `GameSetup.Create`, so the New Game wizard (and New Game/Host) and `Server.Host --scenario` both get them, and every one is a slot by the "every human faction" default. Each gets the first player's whole start: species, the start colony blueprint on the same body (installations, cargo, designs, techs, fleets), `PlacePlayerColonies`, funds, scientist and administrator, and the placed (`OwnerFaction`) colonies' stances. The human starts are Friendly with each other (Trade and Positions both ways), and each start colony is named `<Planet> HQ (<abbreviation>)` so they read apart. `Early Start (Multiplayer, 3 players)` (`scenarios/early-tech-mp3`, `Pulsar4x.Scenario.EarlyTechMultiplayer3`) is an overlay on the Early Tech Start with two additional players. Not covered: stances from `factions.json` placed factions (`FactionFactory.PlaceFaction` sets them only toward factions already in the system; the Early Tech Start removes those factions).
   - *Host faction is separate:* `EngineGameServer.HostFactionId` (defaults to `LocalHumanFactionId`) controls start, step and speed. Server.Host sets it explicitly. `GuestsMayPause` (default on, `--no-guest-pause` to turn off) lets other players pause.
   - *Halt-on-event for every human:* each human faction has its own halt settings and event log; its event halts stop the shared clock and keep the reason on that faction.
   - *Visible pause reasons:* `PauseStatus` (new `PauseStatusChanged` event, `IClientGalaxy.PauseStatus`) says who stopped the clock (faction names, as that viewer knows them), whether it was an event halt, who is ready and who is being waited on. It never says what the event was or where; the detailed reason still goes only to the faction it happened to, in its own `FactionSnapshot.PauseReason`.
   - *Ready-to-resume:* after an event halt, `TimeControlAction.ReadyToResume` marks a connected human ready; when every connected human is ready the server resumes the clock. The host's Start always works at once. Ready is ignored when the clock stopped without an event halt, so a guest can't start the clock that way. If the last player being waited on disconnects, the clock resumes.
   - *Judgement calls (Jon, please review):*
     1. Resume policy: host Start overrides; otherwise it needs all *connected* human factions ready, and only after an event halt. A manual pause by a guest waits for nobody; the host (or anyone, via host Start) resumes.
     2. Human factions with no connected player still halt the clock but are not waited on, so an absent player can pause others once but can't hold them up.
     3. Guests may pause by default; the host can switch this off.
     4. Ready resets whenever the clock stops again.
     5. Extra human factions get the same species and colony blueprint as the scenario start (defaults are the early-tech ids), on a body the host names; no extra scenario colonies or NPC companies are placed for them. Balance on a non-Earth start is not judged.
     6. `LocalHumanFactionId` is kept (not removed) so saves, the client and single-player code are untouched; "first human" and "host" both default to it.
     7. `IClientGalaxy.PauseStatus` is a default interface member returning null, so existing implementers and other branches still compile.
     8. Names in `PauseStatus` are the faction's name as the viewer sees it, the same source as the stance list.
   - *Not done:* the client join screen and the ready/paused UI (phase 4), per-faction event-halt settings editing for guests beyond what `SetEventHaltCommand` already does, and a host command to kick or mute a player.

4. **Designer replicas + join screen + ready HUD** (M, ~1–2 weeks): **implemented on branch `multiplayer` (4 Dec 2026)**. *Revised 3 Dec 2026:* the earlier draft said to sync `FactionInfoDB` / `FactionTechDB` directly; that would ship contacts, grants and stances and break rule 1, so a projection is used.
   - *Design-data DTO:* `DesignDataSnapshot(Version, Json)` (`Pulsar4X.Api`), built by `DesignDataProjection.Project` from the caller's own faction only: unlocked tech/templates/armor/cargo data (`FactionDataStore.UnlockedOnly` empties every Locked* list), component designs, ship designs and missile designs. Species, known systems, stances, colonies, contacts, grants and other factions are not in it. New wire op `designData`; `EngineGameServer.GetDesignDataSnapshot(session)` (null for a bad session or the game master); `RemoteGameServer.GetDesignDataSnapshot`.
   - *Replica:* `DesignDataProjection.Materialize` rebuilds a `FactionInfoDB` / `FactionTechDB` the designer windows use unchanged, with empty extras. The host's `GameLifecycle.TryGetDesignData` uses it when joined to a server and caches it until a `ResearchChanged` or `ComponentDesignsChanged` event arrives. The designer then computes locally from those inputs (rule 2).
   - *Join screen:* main menu "Join Server...". Address (`host:port`), "Check server" lists the lobby slots, pick a slot, enter the token, Join. `GameLifecycle.JoinServer` computes `ModManifestHasher.ComputeForModsDirectory(<mods dir>)` and sends it in the connect request, waits up to 10 s for the initial state, leaves any local game, and binds the UI to the remote client. The token is cleared once used.
   - *HUD:* beside the existing pause text, a line shows who stopped the clock and who is being waited on, plus a **Ready** button after an event halt when you are among those waited on. Nothing shows in single-player (the line needs another human involved).
   - *Judgement calls (Jon, please review):*
     1. The DTO is a JSON blob made with the engine's save serializer (type-tagged), rather than a new set of Api records for every template/design type. That keeps the existing designer code unchanged. Cost: the client assembly must match the server's engine version (Version field plus mod hash guard it); a record-by-record DTO can replace it later.
     2. The client reads it through a whitelist binder (game and core collection assemblies only), because type-tagged JSON from a server is otherwise a code-execution risk. The hostile-type test covers it.
     3. The client's mod hash covers every top-level folder in its mods directory, whole folder, ignoring CR bytes (so Windows and Linux checkouts match). A client with extra or edited mods is refused.
     4. The shared-pause line appears only when more than one human is involved or someone else paused, so single-player is unchanged. The line names factions and the kind only (phase 3 privacy).
     5. Joining blocks the UI thread for up to 10 s (connect) plus up to 10 s (initial state), and "Check server" up to 10 s; a one-off click, kept simple. A background join with a spinner is a later polish.
     6. `IGameLifecycle.GetLobbyAsync`, `JoinServer` and `IsRemote` are default interface members, so other implementers still compile.
     7. The game master / SM mode is unavailable in a remote game (the SM credential is disabled on network hosts).
     8. Leaving a remote game is by loading or creating a local game, or exiting; no explicit "Disconnect" button.
   - *Not done:* a visual check. No display on the build box, so the ImGui screens were compiled and unit-tested for their logic (address parsing, status text, ready rule) but never rendered.

5. **FoW and snapshot audit** (M, ~1–2 weeks): interest management (no sub-step pushes for unfocused systems); compress `SystemRevealed`; two-faction tests for contacts, grants, and markets.
6. **Later:** mid-game join, observers, dedicated-server UX, host migration.

## Time modes (design, 4 Dec 2026; no code yet)

Jon's ask: a few time setups, chosen at game setup, saved with the game, changeable by the host.

### Where the policy lives
- `Game.TimePolicy` (a record, below), serialized in the save. **The save is authoritative.** It defaults to today's behaviour when absent, so old saves and single-player load unchanged.
- Chosen in the new-game setup (and `Server.Host --time-mode ...`). Only the host faction can change it at runtime, through a new `SetTimePolicyCommand` (validated server-side, like host-only time control today). Changes are logged and apply at the next pulse boundary.
- Clients receive the policy in the connect result and on change (a `TimePolicyChanged` event). It reveals nothing hidden (rule 1).
- Votes are per-faction and live in the same save beside the policy (`Game.TimeVotes`), so a restart keeps them.

### Modes
**(a) Halt-and-ready (default, built in phase 3).** Event halts stop the shared clock; each connected human marks Ready; all ready (or host Start) resumes. Edge cases already handled: absent players aren't waited on; Ready resets on each new stop.

**(b) Event-pause voting.** Each human faction has a per-event-type setting (halt / don't halt), which is the existing `EventHaltSettings` per faction. The policy adds a *combine rule* deciding whether a faction's halt stops the shared clock:
- `Any`: any one human's halt stops it (today).
- `Majority`: more than half of connected humans have that event type set to halt for an event that concerns *them*; the rest are told only "a vote to pause" (see rule 1).
- `Host`: only the host's settings stop the shared clock; others' halts are recorded as a notice.
- Casting: the existing `SetEventHaltCommand`, per faction, stored in the faction's halt settings (already saved). A vote therefore costs no new storage; only the combine rule is new.
- Edge cases: an event that concerns one faction only is evaluated against that faction plus the rule. With `Majority` a lone victim can't stop time, so it gets the event in its log but no pause; offer an `Owner` variant: the affected faction can always pause for its own events. A disconnected player's settings count or not (open question).

**(c) Max pause time.** `MaxPauseRealMinutes` (null = unlimited). A server timer starts when the clock stops on an event or a guest pause (a host manual pause is exempt, decided 4 Dec); at expiry the server resumes (as if all were ready). Interacts with ready: Ready can still resume sooner; the timer resets on each new stop; a host manual pause is exempt. The remaining time is derived from the stop time and the policy, so clients compute the countdown locally (rule 2).

**(d) Slowdown instead of pause.** On a halt the clock does not stop; it drops to `SlowdownFactor` (e.g. 0.05x of the current tick rate, or tick length) for `SlowdownRealSeconds` or until all are Ready, then returns to the previous speed. Orders issued during slowdown work as normal. Edge cases: a second event during slowdown extends it (cap with `MaxPause`-style limit); a hard stop is still available to the host; faulted simulation always stops. Fits phase 3 by reusing `PauseStatus` with a `Slowed` flag and the previous speed stored on the server.

**(e) Scheduled chunks.** The clock is stopped by default and runs in windows: `ChunkGameTime` (e.g. 30 days) starting at a real-time schedule (`ChunkSchedule`, e.g. daily 00:00 in a named time zone, host's by default). The server stores `NextChunkStartUtc`, `ChunkRemainingGameTime` and the last completed chunk.
- Between chunks players queue orders (they apply at their normal game time when the chunk runs). Study/design/research and other offline actions work as now.
- Event halts mid-chunk: configurable `ChunkEventBehaviour`: `Ignore` (log only, chunk keeps going; the default for unattended runs), `PauseUntilReadyOrTimeout` (stop, resume when ready or after the max pause time), or `Slow`. Players who are offline can't be waited on, so the default is Ignore plus the per-faction halt settings only mark the log.
- Catch-up if the host was down: on start, if `now > NextChunkStartUtc`, run missed chunks per `CatchUp`: `RunAll` (fast, capped by `MaxCatchUpChunks`), `RunOne`, or `Skip` (reschedule). Never run faster than the engine can; show progress.
- Clients get the schedule and compute "next chunk in 5h 12m" locally (rule 2). Chunk start time is public; what happens in it is projected as usual.

### Composition
- Compose freely: the **trigger** (which events stop the clock: Any/Majority/Host/Owner) with the **response** (Pause or Slowdown) and the **limits** (max pause, ready on/off).
- (e) is a **schedule** wrapper on top: it decides when the clock may run; inside a chunk the trigger/response/limits apply as above.
- Combinations to reject at validation: Slowdown with a max time of zero; chunk length of zero; voting with no human factions.

### Proposed settings shape
```csharp
public sealed record TimePolicy
{
    public int Version { get; init; } = 1;
    public HaltTrigger Trigger { get; init; } = HaltTrigger.Any;        // Any | Majority | Host | Owner
    public HaltResponse Response { get; init; } = HaltResponse.Pause;   // Pause | Slowdown
    public bool RequireReady { get; init; } = true;                     // Ready resumes (phase 3)
    public int? MaxPauseRealMinutes { get; init; }                      // null = unlimited
    public double SlowdownFactor { get; init; } = 0.05;
    public int SlowdownRealSeconds { get; init; } = 120;
    public bool GuestsMayPause { get; init; } = true;                   // moves here from the server option
    public ChunkSchedule? Chunks { get; init; }                         // null = free running
}
public sealed record ChunkSchedule(
    TimeSpan GameTime,                // e.g. 30 days
    string Cron,                      // or a simple daily time + days
    string TimeZoneId,                // IANA, default host
    ChunkEventBehaviour OnEvent,      // Ignore | PauseUntilReadyOrTimeout | Slow
    CatchUp CatchUp,                  // RunAll | RunOne | Skip
    int MaxCatchUpChunks = 5);
```
Runtime state (stop time, next chunk, remaining chunk time) lives beside it in the save, not in the policy.

### Rules
- **Rule 1:** a vote or a pause notice carries only the faction names and the kind (vote / event / manual / slowdown), never the event type, message, entity or system, which stay on the owning faction (as `PauseStatus` does today). Under `Majority`, other players learn "N of M voted to pause", not for what.
- **Rule 2:** the clients receive the policy and the stop/next-chunk timestamps; countdowns (max pause, slowdown end, next chunk) are computed locally, not pushed per tick.

### Decisions (Jon, 4 Dec 2026)
1. **Voting:** a disconnected player's halt settings still count in a vote.
2. **No owner override under `Majority`:** the affected faction cannot force a pause. The `Owner` trigger stays a separate, explicit mode; it is not offered or applied alongside `Majority`.
3. **Max pause:** a host's manual pause does not count toward it (`host-exempt` is fixed on, not a setting). The limit is real time.
4. **Slowdown factor is fixed** by the policy (no scaling with who is ready).
5. **Chunks** use the host's time zone, and **a chunk runs even if nobody is online**.
6. **Policy changes apply immediately** (not at a pulse or chunk boundary).
7. **Orders queued between chunks need a lock-in step.**

Chunks are therefore **simultaneous turns**: between chunks everyone queues orders and then *locks in*; at the scheduled time the chunk runs regardless, using whatever is queued (a player who has not locked in simply runs with what they have). A lock-in is a per-faction flag that resets when the chunk starts. It may let the chunk start early if every connected human has locked in (a `StartEarlyWhenAllLocked` option, off by default, still to confirm). Lock-in is shown like Ready (names only, rule 1).

### Status (4 Dec 2026)
- **Step 1 built:** `TimePolicy` (`Pulsar4X.Api/TimePolicy.cs`) with `Version`, `GuestsMayPause`, `MaxPauseRealMinutes` only; the other fields in the shape above are added with their modes (each additive with defaults). Saved as `Game.TimePolicy` (missing in an old save means the defaults). `SetTimePolicyCommand` goes through `SubmitCommand`, host only, validated, applied at once, then `TimePolicyChanged` goes to every client (and is in each client's initial state). `EngineGameServer.GuestsMayPause` now reads and writes the saved policy. `Server.Host`: `--guest-pause` / `--no-guest-pause` (unset keeps the save's value). Client: a minimal "Time policy (host)" block in the expanded time control, shown only when joined to a server.
- Not in step 1: a setup-wizard choice for single-player (no effect there); the host sets it by Server.Host flag or the in-game block.
- **Step 2 built (max pause):** `EngineGameServer` arms a real-time timer (`Clock`, a `TimeProvider`, replaceable in tests) when the clock stops on a human faction's event halt or a guest's manual pause, for `MaxPauseRealMinutes`. The host's manual pause and a stop by nobody (SM, fault) never arm it. At expiry the server resumes as if everyone were ready. Ready, host Start, a step and a new stop all cancel or restart it. `PauseStatus` carries `AutoResumeAtUtc` and `ServerNowUtc`; the HUD works the countdown out locally from those (corrected for the player's own clock), so nothing is pushed per second. `Server.Host --max-pause-minutes N`; the host block in the time control has a max-pause field.
- *Step 2 judgement calls:* (1) a policy change while paused restarts the countdown from the change, rather than counting from the original stop (so setting 5 minutes never resumes the game instantly); (2) the auto-resume happens even when nobody is connected, so a server doesn't stall; (3) the limit is whole minutes, 1 to 7 days; (4) a lone player with a limit set sees the countdown, without a limit the HUD is unchanged; (5) step-once by the host does not arm it.

- **Step 3 built (voting triggers):** `TimePolicy.Trigger` = `Any` (default, today), `Majority`, `Host`. The vote is each human faction's existing per-event-type halt setting (`SetEventHaltCommand`); nothing new is stored. The gate is `Game.PolicyAllowsHalt`, called from `MasterTimePulse.PauseTime(faction, event)` and read live, so a policy change applies to the very next halt. `Majority`: stop only if more than half of all human factions (connected or not) have halt on for that event type; no override for the affected faction; one human behaves as before. `Host`: only the host faction's halts stop the clock (`Game.HostFactionId`, set by the server, else the first human); others' events are only logged. Under `Majority`, `PauseStatus` carries `VotesFor` / `VotesOf` (counts only) and the HUD shows "2 of 3 voted". `Server.Host --halt-trigger any|majority|host`; a combo in the host block of the time control.
- *Step 3 judgement calls:* (1) `Owner` is not a separate trigger: a faction can only halt on events that concern it, so `Any` already is "owner pauses for its own events"; Jon's rule that there is no override under `Majority` holds. (2) The count shown is for the first paused faction's event type, a coarse number that says nothing of which event or who voted. (3) A trigger change does not un-pause a clock already stopped; it applies to later halts. (4) Order-halts (`OrdersHalt`, the one-shot "pause on this order") use the same vote on that event type. (5) The warp-exit look-ahead interrupts still schedule for any human, since they only mark a step boundary; the halt itself is gated. (6) A halt refused by the policy leaves the faction's own log entry and nothing else (no pause reason on its snapshot).
- **Step 4 built (slowdown):** `TimePolicy.Response` = `Pause` (default) or `Slowdown`, with `SlowdownFactor` (default 0.05, 0.01 to 0.9, fixed per Jon) and `SlowdownRealSeconds` (default 120, 5 s to 24 h). When a halt passes the trigger, the pulse asks the server (`MasterTimePulse.HaltHandler`); under Slowdown the server sets `MasterTimePulse.SpeedScale` (not saved, so a loaded game is at full speed, and the player's tick length is never touched) and keeps the clock running. It ends when the window runs out (real-time timer, `Clock`), when every connected human is Ready, when the host presses Start, when the policy is switched back to Pause, or when anyone really stops the clock. `PauseStatus` has `Slowed` and `SlowedUntilUtc` (plus the names, the Ready lists and the vote count; never the event); clients count down locally and the HUD shows "slowed — … — back to full speed in m:ss" with the Ready button. `Server.Host --halt-response pause|slowdown --slowdown-factor F --slowdown-seconds N`; host block has the response combo and the two numbers.
- *Step 4 judgement calls:* (1) a manual pause, host's or a guest's, is always a real pause: the response governs event halts only. (2) A real stop during a slowdown ends it and forgets its halt reasons, so the pause that replaced it is plain (a host pause stays exempt from max pause, and nobody is "waited on"). (3) A further halt during a slowdown extends the window only within `MaxPauseRealMinutes` from its start; with no max pause set, it does not extend (so repeated halts cannot hold the game slow). (4) Each further halt resets Ready. (5) Max pause does not apply to a slowdown itself (it is not a stop); it only caps extensions. (6) Slowing scales the game time per tick, not the real tick rate, so the clock stays smooth. (7) A lone player under Slowdown sees the "slowed" line, since the policy is opt-in and otherwise the slow clock would be unexplained. (8) The slowdown status is shown while the clock runs, so `IsPaused` is false and clients must read `Slowed`.
- **Step 5 built (scheduled chunks, simultaneous turns), the smallest solid version:** `TimePolicy.Chunks` (null = free running) is a `ChunkSchedule`: `GameTime` (1 h to 3650 d), `DailyAt` "HH:mm" in `TimeZoneId` (host's zone; DST gaps handled), `OnEvent` = `Ignore` | `PauseUntilReadyOrTimeout` | `Slow`, `CatchUp` = `RunAll` | `RunOne` | `Skip`, `MaxCatchUpChunks`, `StartEarlyWhenAllLocked` (off by default). `Game.NextChunkUtc` is saved. With chunks on, the clock is held; free Pause, Start and Step are refused (a chunk left halted by an event still resumes with Ready, the timeout, or the host's Start). A real-time timer (`Clock`) starts the chunk at its time whether or not anyone is online or locked in; the pulse stops itself exactly at the chunk's end (`MasterTimePulse.RunUntil`). `TimeControlAction.LockIn` / `Unlock` (per human faction, cleared when a chunk starts); `RunChunkNow` (host only). An early run (everyone locked in, if enabled, or Run now) uses up the next slot. Catch-up: at `StartScheduler()` (Server.Host calls it) or when a chunk is late, `RunAll` runs the missed chunks back to back up to the cap, `RunOne` runs one, `Skip` runs none unless the chunk is within 2 minutes of its time. `PauseStatus.Chunk` (`ChunkStatus`) carries running, next start, who has locked in and who has not (names only), and the HUD counts down locally from `NextChunkUtc` and `ServerNowUtc`, with a Lock in / Unlock button; the play and pause buttons are disabled in chunk mode. Host block: schedule form, Apply, Run chunk now. `Server.Host --chunk-days N --chunk-at HH:mm --chunk-zone ID --chunk-on-event --chunk-catch-up --chunk-max-catch-up N --chunk-early-when-locked`.
- *Step 5 judgement calls:* (1) schedule is daily at a time; cron strings are not supported. (2) `PauseUntilReadyOrTimeout` requires a max pause in the policy (validated), so an absent player can never hold a chunk forever. (3) During a chunk, `OnEvent` replaces the `Response` setting; outside chunk mode `Response` applies as before. (4) Lock-in is not saved: after a server restart players lock in again (orders themselves are the game's and are kept). (5) A chunk that is due while another runs starts when it finishes, under the catch-up rule. (6) Changing the schedule recomputes the next start from now and does not run anything. (7) `RunChunkNow` is an addition beyond the brief (the host needs a way to test and to push a turn). (8) Event halts under `Ignore` leave no pause reason on the faction. (9) Locked-in lists refresh on lock changes, chunk start/end and disconnects, not on a new connection.
- *Step 5 deferred:* cron or weekday schedules and every-N-days; persisting lock-in; a per-faction "orders pending" hint; a visible per-chunk summary/report of what happened while players were away; instant (non-queued) orders mutating the world between chunks (they act at once as in paused play; a stricter turn model would queue them); live refresh of the locked list when a player connects; a client-side schedule editor with a time-zone picker; multi-chunk catch-up progress display beyond the "N more" count; the new-game setup choice.
- **Review fixes after steps 1-5:** catch-up counts missed slots only up to `MaxCatchUpChunks` and sets `NextChunkUtc` straight to the first slot after now (no walk, so the cap applies once per downtime); a save with `"TimePolicy": null` (or a policy this build cannot run) loads with the default policy; an ambiguous fall-back local time uses its first occurrence; a further event halt while the clock is already stopped restarts the max-pause countdown ("resets on each new stop"); changing `SlowdownRealSeconds` mid-slowdown restarts the window from the change (still capped by max pause); event halts between chunks are only logged (they cannot start a max-pause timer). Majority with no human factions is treated as Any (decided, tested).

### Build order and rough effort
1. **`TimePolicy` record + save + `SetTimePolicyCommand` + `TimePolicyChanged`, with `Pause`/`Any`/ready as defaults, and the host UI** (S, ~3 days). Moves `GuestsMayPause` into it.
2. **Max pause time** (S, ~2 days): server timer plus the countdown in the HUD.
3. **Voting triggers** (`Host`, `Owner`, `Majority`; M, ~1 week): the combine rule in the halt path, vote status in `PauseStatus`.
4. **Slowdown response** (M, ~1 week): previous-speed memory, window/ready end, interplay with ticks.
5. **Scheduled chunks** (L, ~2-3 weeks): scheduler, persistence of next chunk, catch-up, order queueing UX, unattended-event behaviours, tests with a fake clock.
Total about 5-6 weeks; items 1-2 deliver a useful option fast.

## The persistent galaxy (29 Dec 2026)

Built on `browser-multiplayer-ui`: tests pass, tried in a headless browser, not played. The aim is a galaxy that is always running, which new
players join a fair distance from those already there.

### The persistent clock

- `TimePolicy.RealtimeRate` (null = off) is game seconds per real second, 1 to 604,800. `Server.Host --realtime-rate N` sets it, 0 turns it
  off, and it is saved with the game. It cannot be combined with chunks.
- While it runs, no player can pause, step, or change its speed or its rate, the host's faction included, and no event halts the
  clock. Only the operator (the server's flags and the space master's admin channel) can.
- The rate holds on average (`MasterTimePulse.NextRealtimeTarget`): a step covers the real time since the last one, at most 10 real seconds
  of it, so a slow step or a sleeping computer is not followed by one enormous step.
- Game time stands still while the server is down. A persistent save opened anywhere else is an ordinary game.
- **Coming back:** `Game.LastPlayed` (saved) holds when each faction was last played. A player who has missed more than one real minute
  gets a `CaughtUp` event with the span and the number of their own events of each kind. The span begins one real minute early, because a
  connection that died silently still counted as playing.

### Newcomers

`NewcomerSpawner` founds a faction in a running game, between two steps of the clock (`MasterTimePulse.BetweenSteps`). It is reached by
`Server.Host --newcomer "Name"`, `admin.addNewcomer` on the admin channel, and the join page with `--web-newcomers`.

- **Distance:** each human faction keeps newcomers off by `min + score / points per jump` jumps, up to a maximum: 3, 25 and 10 by default
  (`--newcomer-jumps 3-10`, `--newcomer-points-per-jump 25`).
- **Score:** one for each tech level and each ship, five for each colony, and one for each digit of a colony's population above ten
  thousand. A fresh Early Start scores 6.
- **Which system:** one that keeps every player's distance and as little more as possible; where the galaxy is too small, the one that comes
  closest. Systems with anything of any faction in them, or that a player has already found, are passed over. Equals go by the game's seed.
- **Which planet:** the rocky planet with the gravity nearest to what the species likes. It is made a homeworld with Earth's air, water, ores
  and surface gravity (`SystemBodyFactory.MakeHomeworld`). Without that the start colony starved within 60 days: its infrastructure
  works only near Earth's gravity, and without it the water works stand still.
- Nobody is told of a newcomer, and the newcomer knows only its own system. At most 16 human factions (`--max-players`).
- A game can also let joining players found their own empire, with a species and the scenario's start, and run with a host who plays
  none: see [host-only-new-empires.md](host-only-new-empires.md).

### Not there yet

Abandoned factions are never removed, so they hold their place and their distance. Nothing protects a newcomer once it is found. The desktop
client's host console has no newcomer button. The summary counts events and does not list them.

## Risks

- **Determinism.** Not required for this architecture. If replay or lockstep is ever wanted: fix the child-manager RNG seed bug, sort entity/processor loops by a stable id, freeze processor registration order, and keep `EnableMultiThreading` off until systems are proven isolated.
- **Snapshot size.** Connect sends a full `SystemSnapshot` per known system; fleet trees and faction snapshots refresh on every global pulse; focused-system movers refresh on every sub-step. Need per-session focus, delta encoding, and a “systems of interest” cap.
- **Fog-of-war leaks.** The projector is the security boundary — never send `Game.Save` or live DataBlobs to a client. Re-audit views, log events, market/crew offers, and the designer bridge before network play. Old `AccessControl` is not that boundary.
- **Save compatibility.** Keep `Game.Save`/`Load` as the only world format. Store lobby tokens outside the save, or in a backward-compatible sidecar. `TypeNameHandling.Objects` makes casual reuse of the save as a network payload unsafe.

## Key files

`Engine/MasterTimePulse.cs`, `ManagerSubPulse.cs`, `ProcessorManager.cs`, `Game.cs`, `GameSettings.cs`, `Entities/EntityManager.cs`, `Api/EngineGameServer.cs`, `GameProjector.cs`, `CommandTranslator.cs`, `Pulsar4X.Api/{IGameServer,IGameClient,Session,Time,Commands,Snapshots}`, `Clients/InProcessAdapter.cs`, `Client.Host/GameLifecycle.cs`, `docs/design/api-layer.md`. The browser client and its WebSocket bridge (`Pulsar4X.Server.Web`): [browser-ui.md](browser-ui.md).

## Rule check (3 Dec 2026): items that conflict with, or bend, the principles

- **Designer replica via raw `FactionInfoDB` / `FactionTechDB`** — conflicted with rule 1 (see phase 4). Fixed above.
- **Focused-system movers pushed every sub-step** (`RefreshSystemMovers`: warp, newtonian, low-thrust spiral, beams) — rule 2 bend. Warp and newtonian paths could be sent once as parameters (start state, thrust/burn plan) and propagated by the client; the low-thrust spiral re-sets its orbit every tick, so it is the worst offender. Allowed for now because the client cannot propagate these itself; revisit in phase 5. Movers are owner-only, so rule 1 holds.
- **Faction, fleet and research snapshots re-sent on every global pulse** — rule 2 bend. Move to change-driven deltas in phase 5.
- **`PreviewMove`, `AppraiseGood`, `GetPriceIntel`, `PreviewTransferWindows` run on the server** — acceptable bends: they use market, hidden-RNG or whole-system data. `PreviewMove` and transfer windows are candidates for client computation from already-known orbits.
- **`PreviewMarch` runs on the server** — the same acceptable bend as `PreviewMove`: it needs the roads, colonies and stores along the way. Over TCP and the browser socket it is the `previewMarch` op, with the army and the colony; the server answers only for armies that the session's faction holds.
- **The ground of a colony is sent once** — `ColonyGroundView.Map` is some hundred kilobytes and never changes, while its colony is pushed on every clock advance. Each TCP connection gets each ground (`ColonyGroundView.Key`) once and its key after that; `RemoteGameServer` puts it back, so clients see no difference. The browser does not get it at all (`BrowserView`).
- **Initial `SystemRevealed` per known system** — rule 1 safe (projector-filtered); rule 2 only in size. Compress in phase 5.
- **Review fixes after phases 1-3 (4 Dec 2026, TessaBot):**
  - `Connect` with a binding authorizer set refuses a request with no `FactionId`; the server never picks a faction.
  - `EntityRemoved` / `EntityHidden` carried no faction and were broadcast. Each subscription now records the entities it sent its client (initial state and deltas) and forwards a removal or hide only for one of those (the entity is already gone at removal time, so visibility can't be asked). Test `EntityRemoved_ReachesOnlyTheFactionThatWasToldAboutIt`.
  - `PreviewMove` answers "target not found" for a destination the faction can't see, identical to a missing one.
  - Pre-auth: one 15 s deadline from accept; lobby polls no longer reset it.
  - `SubmitCommand`: unknown and foreign target entities give the same rejection (no existence oracle).
  - Still open, noted: token expiry/rotation, and tokens printed to the host console at start-up.
- **Phase 4 rule check:** the replica holds only the caller's unlocked data and designs (tests `Replica_HasNothingLockedOrAboutOtherFactions`, `DesignData_OverTheWire_IsTheCallersOwnProjection`); the two factions' payloads differ; locked ids, known systems and other faction names are absent from the wire text. Rule 2: the client sends no design results; it computes them from the inputs. The snapshot is re-sent whole on research or design change, a size bend, acceptable at design-data scale. The pause status line adds nothing about the event.
- **Phase 3 rule check:** pause notices to other players name only the faction and the kind (event or manual); the event, its message, entity and system stay on the owning faction's snapshot (test `EventHalt_ForGrey_StopsClock_AndStatusNamesWhoButNotWhy`). `PauseStatus` is a few ids and names, not derived state, so rule 2 holds. `LocalHumanFactionId` no longer gates player rules (that item from the phase 2 check is resolved).
- **Phase 2 rule check:**
  - Rule 1: the two-faction tests (`MultiplayerVisibilityTests`) show a second faction's initial state and deltas contain none of the first faction's entities, names or rename deltas, and that it cannot command or query them. One path remains by design: `GetFactionDesignData` still returns live DataBlobs in-process only; the network host does not expose it, so a remote client has no designer data until phase 4's DTO.
  - Rule 2: the wire sends the existing records, not a second per-tick format. The focused-mover push and per-pulse snapshots listed above still ride it unchanged, so they still bend rule 2, with unchanged justification.
  - `LocalHumanFactionId` doubles as "host faction" and still gates other single-human logic (market, spending, NPC catalog). With several human factions those checks need a per-faction notion (phase 3).
- **Before phase 1** `Disconnect`, `SetSystemFocus`, `GetFactionDesignData` and `Subscribe` accepted any `PlayerSession` without checking the server issued it, and `SetTimeControl` had no authorisation at all. Fixed in phase 1. Everything else here is consistent with the rules.
