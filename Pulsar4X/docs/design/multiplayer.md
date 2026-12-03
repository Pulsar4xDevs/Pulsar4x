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
   - *Several human factions:* `Game.AdditionalHumanFactionIds` (saved; empty in every single-player game and old save) plus `Game.IsHumanFaction(id)`. `LocalHumanFactionId` stays as the first human. Every rule that meant "the player" now asks `IsHumanFaction`: who may halt the clock, who pays wages, who can be blocked by a negative balance, which colonies the market and crew rules treat as player colonies, and which factions the NPC catalog and NPC geo-plan skip. With one human they give exactly the old answers (checked by `SingleHumanGame_BehavesAsBefore` and the Playthrough/Market suites).
   - *Hosting:* `GameSetup.AddHumanFaction` founds another human faction (own species, one starting colony on a chosen body, a scientist and an administrator). `Pulsar4X.Server.Host --player "Mars Corp:mars"` (repeatable; `--player-species/-colony/-system/-funds`) adds them and issues each a lobby slot and token.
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

4. **Designer replicas** (M, ~1–2 weeks): implement `IDesignDataProvider` from a **projected design-data DTO** (unlocked templates, tech levels, own designs), refreshed on `ResearchChanged` / `ComponentDesignsChanged`. *Revised 3 Dec 2026:* the earlier draft said to sync the save-serializable `FactionInfoDB` / `FactionTechDB` directly; that would ship contacts, grants, stances and other faction knowledge to the client and breaks rule 1. The client computes designs from the DTO (rule 2).
5. **FoW and snapshot audit** (M, ~1–2 weeks): interest management (no sub-step pushes for unfocused systems); compress `SystemRevealed`; two-faction tests for contacts, grants, and markets.
6. **Later:** mid-game join, observers, dedicated-server UX, host migration.

## Risks

- **Determinism.** Not required for this architecture. If replay or lockstep is ever wanted: fix the child-manager RNG seed bug, sort entity/processor loops by a stable id, freeze processor registration order, and keep `EnableMultiThreading` off until systems are proven isolated.
- **Snapshot size.** Connect sends a full `SystemSnapshot` per known system; fleet trees and faction snapshots refresh on every global pulse; focused-system movers refresh on every sub-step. Need per-session focus, delta encoding, and a “systems of interest” cap.
- **Fog-of-war leaks.** The projector is the security boundary — never send `Game.Save` or live DataBlobs to a client. Re-audit views, log events, market/crew offers, and the designer bridge before network play. Old `AccessControl` is not that boundary.
- **Save compatibility.** Keep `Game.Save`/`Load` as the only world format. Store lobby tokens outside the save, or in a backward-compatible sidecar. `TypeNameHandling.Objects` makes casual reuse of the save as a network payload unsafe.

## Key files

`Engine/MasterTimePulse.cs`, `ManagerSubPulse.cs`, `ProcessorManager.cs`, `Game.cs`, `GameSettings.cs`, `Entities/EntityManager.cs`, `Api/EngineGameServer.cs`, `GameProjector.cs`, `CommandTranslator.cs`, `Pulsar4X.Api/{IGameServer,IGameClient,Session,Time,Commands,Snapshots}`, `Clients/InProcessAdapter.cs`, `Client.Host/GameLifecycle.cs`, `docs/design/api-layer.md`.

## Rule check (3 Dec 2026): items that conflict with, or bend, the principles

- **Designer replica via raw `FactionInfoDB` / `FactionTechDB`** — conflicted with rule 1 (see phase 4). Fixed above.
- **Focused-system movers pushed every sub-step** (`RefreshSystemMovers`: warp, newtonian, low-thrust spiral, beams) — rule 2 bend. Warp and newtonian paths could be sent once as parameters (start state, thrust/burn plan) and propagated by the client; the low-thrust spiral re-sets its orbit every tick, so it is the worst offender. Allowed for now because the client cannot propagate these itself; revisit in phase 5. Movers are owner-only, so rule 1 holds.
- **Faction, fleet and research snapshots re-sent on every global pulse** — rule 2 bend. Move to change-driven deltas in phase 5.
- **`PreviewMove`, `AppraiseGood`, `GetPriceIntel`, `PreviewTransferWindows` run on the server** — acceptable bends: they use market, hidden-RNG or whole-system data. `PreviewMove` and transfer windows are candidates for client computation from already-known orbits.
- **Initial `SystemRevealed` per known system** — rule 1 safe (projector-filtered); rule 2 only in size. Compress in phase 5.
- **Phase 3 rule check:** pause notices to other players name only the faction and the kind (event or manual); the event, its message, entity and system stay on the owning faction's snapshot (test `EventHalt_ForGrey_StopsClock_AndStatusNamesWhoButNotWhy`). `PauseStatus` is a few ids and names, not derived state, so rule 2 holds. `LocalHumanFactionId` no longer gates player rules (that item from the phase 2 check is resolved).
- **Phase 2 rule check:**
  - Rule 1: the two-faction tests (`MultiplayerVisibilityTests`) show a second faction's initial state and deltas contain none of the first faction's entities, names or rename deltas, and that it cannot command or query them. One path remains by design: `GetFactionDesignData` still returns live DataBlobs in-process only; the network host does not expose it, so a remote client has no designer data until phase 4's DTO.
  - Rule 2: the wire sends the existing records, not a second per-tick format. The focused-mover push and per-pulse snapshots listed above still ride it unchanged, so they still bend rule 2, with unchanged justification.
  - `LocalHumanFactionId` doubles as "host faction" and still gates other single-human logic (market, spending, NPC catalog). With several human factions those checks need a per-faction notion (phase 3).
- **Before phase 1** `Disconnect`, `SetSystemFocus`, `GetFactionDesignData` and `Subscribe` accepted any `PlayerSession` without checking the server issued it, and `SetTimeControl` had no authorisation at all. Fixed in phase 1. Everything else here is consistent with the rules.
