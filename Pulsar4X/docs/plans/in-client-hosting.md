# In-client hosting for multiplayer (UXI-28)

Status: plan only, 5 Dec 2026. Do not build it until asked. Survey of `ada/multiplayer` at `97da2b2ca`.

Today a game is hosted only by the headless `Pulsar4X.Server.Host` exe (`--scenario` or `--save`, plus port, bind, tokens file, slots and time-policy flags). The client can only Join Server. Jon wants Host multiplayer from New Game, Host this save next to Load, a blank spoiler-free server console, and the host playing by joining their own server as a normal player.

## 1. In-process vs child process — recommend a child of `Server.Host`

A single client process cannot hold a hosted `Game` and a joined player session at once. `EntityIDGenerator` is a process-wide static counter; `new Game` and `Game.Load` call `ClearGlobalState()`, which wipes the static `EventManager.Instance` and `MessagePublisher.Instance` the other side is subscribed to. `GameLifecycle.JoinServer` already drops any local `_game` before binding the remote client. The SM preview work found the same wall, and a collectible `AssemblyLoadContext` still leaks a copy of the assemblies.

Run the existing `Pulsar4X.Server.Host` as a child process instead. The child's engine has its own statics; the parent never loads the hosted `Game`. The host joins over loopback on the same path as any other player (`JoinServer` / `MultiplayerAdapter`). Stopping the console stops the child. The same out-of-process pattern can later replace the SM preview's leaking load context; hosting itself does not fix that leak in the client.

The client must be able to find the `Server.Host` exe and the mods directory (ship them together, or resolve a sibling of `AppContext.BaseDirectory`). Tokens stay in a file the parent chooses, outside the save, as today.

## 2. Window layout: console vs player view

Once hosting starts, the main menu goes away and a **Host console** window is the only UI (blank background: no map, no systems, no faction windows, no player TimeControl). After the host joins as a player, the normal player UI opens on top (map, toolbar, that faction's clock HUD) and the console stays as its own window, always available, never writing into the player view. Closing or hiding the player view returns to the console alone and does not stop the server. Leaving the server (or exiting) stops the child.

## 3. SM gating: consent first, then a local confirm, then reveal

On a hosted game, SM is not a local toggle. Today's `ToggleGameMaster` / `SetGameMasterMode` bind the in-process client to `GameMasterFaction` with `ConnectRequest.SpaceMasterCredential`. That credential is disabled on `NetworkGameHost`, and after a join `_game` is null, so the current SM tools cannot open a hosted game at all.

Proposed order, once a network SM path exists:

1. The host clicks Reveal / enter SM on the console.
2. **Consent** runs first (section 3a). If the threshold is "none", this step is skipped.
3. A second, local confirm on the console: the host is about to see every faction's information.
4. Only then does the console enter SM (and only the console; the host's player view stays that faction's knowledge).

Leaving SM returns the console to the blank view. SM tools never appear on the player view.

### 3a. Player consent for SM

The host sets a threshold at setup, saved with the game like the time policy (same idea as `Game.TimePolicy` / `SetTimePolicyCommand`: the save is authoritative; the host may change it later). Values: **none** (no vote), **N%** of connected players, or **all** connected players. "Connected" means a human faction with a live session, matching `EngineGameServer.ConnectedHumanFactions()` (Space Master sessions are excluded). Empty or disconnected slots do not vote.

A request shows an approve/decline prompt on each connected player's client, with a timeout (set at setup, with a sensible default such as 60 seconds). Recommend: a timeout or disconnect mid-vote counts as **decline**, so SM cannot open because someone walked away. The host's own session, if they have already joined, counts as approve. "None" still uses the local confirm in step 3, just no player vote.

An **SM action log** is visible to every player (and on the console): requested, each vote, timeout, entered, left, and later a summary of edits. It is a spoiler-light event stream, not a dump of what the host saw.

Optionally, later: a looser threshold for read-only viewing than for edits. Ship one threshold first.

**Reuse of halt-trigger voting.** Do not invent a third vote system where an existing one fits, but the two current mechanisms are not a drop-in.

- `TimePolicy.Trigger` (`HaltTrigger.Any` / `Majority` / `Host`) decides whose *standing* per-event halt settings can stop the clock. `Majority` is more than half of *all* human factions, including ones with no player connected (`Game.HaltVotes`). There is no live prompt and no N%. Map `Host` loosely onto SM threshold **none** (the host decides, others are not asked). Do not reuse `Any` or `Majority` as-is: SM consent is a live vote of *connected* players, and N% is not only "more than half of everyone".
- After a halt, `TimeControlAction.ReadyToResume` plus `ResumeIfAllReady` is the live vote: every connected human must be ready, status is pushed as `PauseStatusChanged`, and `MaxPauseRealMinutes` is a server-side timeout that auto-resumes. Map **all** onto this "every connected human" rule, and reuse the pattern: a command for approve/decline, a broadcast status record (who has voted, who has not, deadline), and a server timer. Flip the timeout default: halt timeout *resumes*; SM timeout should *refuse*. Host Start, which skips waiting, is the opposite of SM "none" only in spirit (host override); for SM, "none" means do not start a vote, not "host overrides a no".

Protocol and engine gaps for consent (report only; do not edit the engine in this work): there is no `SmConsentPolicy` (or field on `TimePolicy`) persisted on the save; no request/vote/timeout ops on the wire (`WireOp` has no admin or vote messages); no event type to push a prompt or an SM action log to every session; and no network SM bind at all (`AllowSpaceMasterCredential` is false, and there is no loopback admin credential). Until those exist, the console can show the Reveal button as disabled, or run only the local confirm in single-seat tests, but it must not load the hosted `Game` into the client process to unlock today's in-process SM.

## 4. What the console shows by default (spoiler-free)

Listening address and port, process state (starting, listening, stopped, error), the time policy already on the game (and later, the SM threshold), slot list (faction name, claimed or free, player name once claimed), each slot's token with a copy control, time/pause controls, Join as player, and Reveal / enter SM (disabled until consent and the protocol exist). Allowed numbers: game date, paused or running, who is connected. Not allowed unless SM has been granted: maps, systems, bodies, fleets, intel, other factions' money or research, entity lists. `LobbyInfo` is already this shape (game name, slots, claimed). Do not subscribe the console to a faction session just to drive it; that subscription would push `SystemRevealed` and the rest into the process.

## 5. How the host joins as a player

Recommend a checkbox, on by default: "Join as [starting faction] when the server is up". The parent waits until the child is listening (lobby probe on loopback), then calls the existing `JoinServer` path with `127.0.0.1`, the chosen slot and that slot's token. The player UI is that faction's knowledge only. The host can cancel and join a different slot later through the same Join Server dialog, or a "Join this slot" button on the console that fills it. Warn that joining the host-clock faction with the same token replaces any other connection for that slot (`NetworkGameHost` reconnect rule).

## 6. Menu flows and settings

**Host multiplayer** (New Game footer, beside Create): the usual scenario, mods, corporation and galaxy options, then a Host box: port (default 4200), bind (default `127.0.0.1`, with `0.0.0.0` for LAN/public), which human factions are slots (default: every human faction, as `--slots` does today), tokens file path (default under app data, not next to a shareable save), optional "join when up", and the SM consent threshold (none / N% / all) plus vote timeout. Time policy can stay at the game's defaults here, or a later pass can expose the flags `Server.Host` already accepts. Create writes a save, starts the child with `--save`, and opens the console. Extra human factions (`--player Name:body-id`) can wait for a follow-up; first version uses the factions the new game already made.

**Host this save** (Load dialog, next to the load confirmation): loading is enough to continue; the time policy (and, once saved, the SM threshold) come from the file. The same port/bind/slots/tokens/join settings, with the threshold pre-filled from the save. Then start the child with `--save` and open the console. Do not `LoadGame` into the client process.

## 7. Where tokens are shown and copied

Mint and persist them with the existing `FactionTokenStore` (JSON map of faction id to token, Unix owner-only mode, constant-time compare). The console lists each slot's token and a Copy button (`ImGui.SetClipboardText`, already wired). A "copy all" line for pasting to players is useful. Tokens are not shown on the player view. They never go in the save.

## 8. Engine and server gaps (do not edit the engine here)

There is no admin or control protocol. `WireOp` is only lobby, connect, subscribe, commands, time control, focus, and the query ops. Time start/step/speed and `SetTimePolicyCommand` require a session whose faction is `HostFactionId` (or the Space Master). If the host plays a different slot, the console cannot drive the clock without either a reserved host-operator session (a second connection on the host faction would be kicked when the host later joined that slot) or a new loopback-only admin channel: status (paused, date, policy, connected slots), time control, policy changes, and later SM bind. Recommend that channel bind `127.0.0.1` only, with a host token that is not a faction token.

Other gaps: no live connect/disconnect feed (the console can poll `ListLobby` until one exists); `StartScheduler` is only called if the parent passes chunk flags — a save that already has chunks needs the child to start the scheduler from the saved policy; no network SM; the consent gaps in §3a. `LocalHumanFactionId` still doubles as "the human" for some single-player checks (noted in `docs/design/multiplayer.md`).

## 9. Step order and tests

1. Pure helpers: host settings (port, bind, slots, threshold, timeout), `Server.Host` argument builder, tokens-path policy. Tests for validation and argv.
2. Child lifecycle: start, wait until listening, stop, crash. Tests with the real exe on loopback, or a recorded stub if packaging is not in place yet.
3. Console window, spoiler-free view model from lobby + tokens file + process state. Test that the model has no systems, entities or faction intel. Copy-token helper.
4. Menu entries and settings; "join when up" through the existing `JoinServer` path. Reuse `MultiplayerNetworkTests`. Test that the parent process's entity-id counter and save are untouched by hosting (same idea as the SM preview no-change test).
5. Console time controls, once the admin channel exists (or, as a temporary fallback only, through the host-faction player session when the host has already joined that slot).
6. SM consent policy on the save, vote prompt, timeout-as-decline, action log, then reveal. Tests: none / N% / all, timeout, disconnect mid-vote, log visible to a second client. Read-only vs edit thresholds later.
7. Packaging: client finds `Server.Host` and mods in a published layout.

Keep existing multiplayer, time-policy and halt-vote tests as they are. Do not weaken them.

## Client implementation status (UXI-28)

Done on the client (Pulsar4X.Client/Hosting, Interface/Menus/Host*.cs):

- New Game: "Host as a multiplayer server" + settings → "Create and Host" writes the new game to
  `Saves/<corp> - hosted - <time>.sav` (never run in the client) and starts the server on it.
- Main menu: "Host a Save..." (save picked, human factions read from the file's header fields, not loaded) and
  "Host Console..." whenever a server this install started is still running (reattach after a client restart/crash).
- Server child: `Pulsar4X.Server.Host --save --mods --port --bind (always passed explicitly) --tokens [--slots] [--require-mod-hash] [--autosave|--no-autosave] [--autosave-interval-days N] [--autosave-count N] [--autosave-dir folder]`,
  located beside the client, in a sibling build output, or via `PULSAR4X_SERVER_HOST`. Not tied to the client: no job
  object or kill-on-exit; on Unix its output goes to `Hosting/server.log` (0600) through `sh -c 'exec ...'` (same pid).
  `Hosting/running-server.json` (pid + start time, port, bind, paths; never tokens) is the reattach record.
- Host console: status, listening address + this computer + detected LAN IPv4 + internet note (copyable), slots with
  claimed flag, tokens masked with show/copy and a copyable invite line, Join/Rejoin, Stop server (exact pid, after
  checking its start time). Auto-join the starting faction over the loopback address with its token.
- Disabled with "Needs server support": console clock controls, Reveal (SM view), SM consent threshold, save-on-stop.

Client seams waiting for the server (Hosting/HostAdminSeams.cs): `IHostAdminChannel` (clock status/control, save,
shutdown, SM consent threshold, SM access request, SM log) and `ISmConsentClient` (prompts, respond, log events), wired
through `HostingSeams.AdminChannelFactory` / `SmConsentFactory`.

## Client wiring to the server's admin channel and SM consent (UXI-29)

Contract: `/workspace/pulsar4x-team/notes/mp-hosting-contract-20261205.md` (server commit `fb7ff3b9c`).

- `Server.Host` is started with `--admin-file <tokens file>.admin.json`, `--sm-consent none|all|N%` (omitted when Host a Save keeps
  the save's own), and `--sm-timeout 60`. Autosave flags (`--autosave` / `--no-autosave`, `--autosave-interval-days`,
  `--autosave-count`, `--autosave-dir`) are passed when the host sets them; omitting them keeps the save's settings.
  The record stores `AdminFilePath` (old records derive it from the tokens path).
- `AdminChannelHostChannel` (over `AdminChannelClient`) reads the handoff, checks its pid, connects to loopback and reconnects;
  the console polls `getClock` once a second and the SM threshold and log every other second.
- Stop server = admin Shutdown (save, then the server exits). The process fallback is only when the admin channel does not
  answer, or the server saved but did not exit. On Unix that fallback is SIGTERM first (Server.Host saves on SIGTERM), then a
  wait, then SIGKILL only if that process is still running; on Windows it is an immediate kill (no SIGTERM-save path). If the
  server says the save failed it is left running; "Stop without saving" kills it. "Play is lost" is only shown for Force or Windows.
- Console clock controls (Pause, Resume, Step once, Set step) and the SM threshold (None / N% / All) are live. The SM log shows
  who (a role) plus action kind. Players get the Approve/Decline prompt with a countdown (`SmConsentWindow`, from
  `IClientGalaxy.SmVote`) and an "SM log..." button in the time controls.
- Reveal runs consent → local confirm → open, but stays disabled: the server has no network SM bind (contract section 7), so
  there is nothing to open. Needs a GameMaster session on the admin channel, or SM snapshots, from the engine side.

## Follow-up wiring (UXI-29, engine `8bfbefab`)

Contract update: empty-server SM wait, long SM wait via pending + subscribe, result-method timeouts (not null).

- New Game defaults: 75% consent, 60 s vote timeout, empty-server SM wait 1 hour. Host a Save leaves all three flags out
  ("keep the save's setting") so the server uses None on a legacy save or the stored policy otherwise. `--sm-empty-wait`
  accepts `0`, `5s`, `30m`, `1h`, `1h30m`, `1d` (0 to 7 days). The console can change the wait through `SetSmPolicy`.
- Reveal still stays disabled: there is still no network SM bind. When it is requested, the client uses
  `RequestSmPendingAsync` plus `SubscribeAsync` and matches pushed `SmConsentVote` events by RequestId (not the blocking
  `RequestSmAsync`). `WaitingForPlayers` shows "waiting for players until &lt;ExpiresUtc&gt;" on the server clock, then
  Open, then a final state. `Approved` and `ApprovedEmptyServer` both mean granted. `Success=false` is `Failed` plus a
  Reason — never mapped to Declined. Prompt and result text: a yes stays yes if that player then leaves; a timeout or
  leaving before voting counts as no. Who is Host, A player, Vote, or Server. Still no names or places.
- `SaveAsync` / `ShutdownAsync` use the 5 min SaveTimeout, show "Saving..." from `admin.progress`, and treat TimedOut as
  not dead. Kill only if there was never an admin channel and the process is still alive, or if a successful save was
  followed by a 15 s exit wait and the process is still hung. ConnectionLost or TimedOut while the process is alive
  leaves it running (canForce). A failed save still offers "Stop without saving" (that decision is still open with Jon).

## Wiring 3: the SM view on snapshots (engine `6e8358462`)

This replaces the "Reveal stays disabled" notes above. Contract sections 8 and 9.

- Three kinds, picked in the console: Reveal and Edit pause the game and hold the clock; Observe is read-only and the game keeps
  running. The player prompt names the kind (`SmVoteStatus.AccessKind`). Order is: request, vote, then `EnterSmAsync`, then the
  first `GetSmSnapshotAsync`, and only then does the SM window open. If the window cannot open the console leaves SM at once, so the
  server is never left holding the clock. A refused entry opens nothing.
- The SM view is its own window (`HostSmWindow`), so the console shows nothing hidden while SM is closed. Each snapshot becomes a
  fresh `IClientGalaxy` (`AdminSmSnapshot.ToGalaxy()`), and every table is rebuilt from it. The Systems tab opens the existing SM preview
  map for a system (a still picture of that snapshot, not live). Closing the window, Stop server, Dismiss, and a session the server ended
  all leave SM (`LeaveSmAsync`, 3 s at most before a stop). The server also leaves if the console drops.
- Clock: while Reveal or Edit is on, the console shows "Game paused for SM" and disables Resume and Step (Pause and Set step still
  work, as the server allows). If the server refuses a Resume anyway, its "held" Reason is shown unchanged. Observe leaves every clock
  control on.
- Refresh: Reveal and Edit pull on demand (Refresh button) and after each edit; there is no timer, because nothing moves. Observe
  pulls on a timer (default 2 s, never less, one request at a time) and honours `RetryAfterMs` exactly, also on the first pull.
  `SmSnapshotPacing` holds the rules.
- Edit (Edit sessions only): adjust a faction's funds or add colony cargo (whole units, negative to remove). The draft is checked first
  (`SmEditDraft`: non-zero, numeric, sensible size, ids present). The result shows the server's Reason or "Applied: ...", and a fresh
  snapshot follows on success.
- Per-faction data comes from `IClientGalaxy.FactionOverviews`, because `Faction`, `Research` and `ComponentDesigns` on the galaxy are
  still the GameMaster's own. A faction picker (humans first, NPCs marked, Observe starts on an NPC) drives the "Faction overview" tab:
  Funds (the own-faction `Finances` widget fed the overview's `FactionSnapshot`, plus the ledger with "Newest 50 of <LedgerRows>"),
  Research (labs with their queue by tech name, points and cost per day from `ModifiedValue.Value`, and the techs with level and
  progress) and Designs (component designs and ship designs with parts). The choice survives a new snapshot; a faction that disappears
  falls back to the first one. Helpers are pure (`SmFactionOverviewModel`) and tested.
- Log kinds `ObserveEntered`, `ObserveLeft` and `Edited` show as the role plus "ObserveEntered" / "Edited AdjustFunds". No names,
  amounts or places.
- Tokens: the server masks them in `server.log`. The console reads them only from the tokens file; nothing parses a token from the log
  (`TryParseSlot` still gives the slot id).
- Not done: the map preview is not live-refreshed within Observe (it shows the snapshot it was opened from); no NPC AI detail beyond
  funds, research and designs; Observe never edits.
- Tests: `InClientHostingSmSessionTests` (rules, pacing, edit drafts, `SmViewSession` over the fake admin, flow, overview helpers,
  prompt and log text). Smoke (`PULSAR4X_HOST_SMOKE=1`, `PULSAR4X_SERVER_HOST` at a fresh Server.Host built from this branch, and
  `DOTNET_ROOT` for the apphost): Reveal on an empty server, a held clock, one AdjustFunds seen in the next snapshot, Observe with
  two snapshots at least 2 s apart. No GUI run.


## Review fixes (TES-38, client)

- No-admin Stop on Unix sends SIGTERM to the recorded pid (after the IsSameProcess check) and waits 15 s; Server.Host saves on SIGTERM. SIGKILL is only after that grace, or on an explicit "Stop without saving". Windows still kills immediately, and the "play is lost" warning is only for Force or Windows.
- Lobby faction and player names have control characters stripped on display (and in the console view).
- `IsSameProcess` treats an unknown start time as not ours unless `/proc/<pid>/cmdline` (or the Windows image name) is Pulsar4X.Server.Host.


## TES-38 client follow-up (engine `6a8141550`)

Contract sections 4, 6 and 10.

- While a vote is pending, Approvals and Declines are 0 and `TalliesHidden` is true. The player prompt and the console show "N of M have answered" (Eligible minus Pending). Each voter still sees their own vote. Real tallies appear only on the decided result.
- A request refused during the re-request cooldown shows the server's Reason ("The players were just asked…") and `RetryAfterSeconds`, with a live countdown, and the request buttons stay off until it elapses. The same 2 min cooldown starts locally after a prompted vote ends Refused, TimedOut or Cancelled. An empty-server-wait cancel and any approval do not start it.
- Player-visible vote log lines are "A player" / "Voted", with no choice, even when a legacy `ActionKind` still carries one. The SM log is shown to all players (pushed on the game connection as well as served on the admin channel).
- If Enter refuses with "The game did not stop in time to enter SM; try again.", the console keeps the approval and offers Retry (a second Enter, no new vote). Other Enter refusals return to Idle and show that Reason.
- `HostDisplayText.Safe` also strips bidi and other format characters. The server cleans lobby names too.

## Hosting when a server is already running, the port is taken, or the start fails

Found by Jon: a hosted server from an earlier client run was still up (its `running-server.json` was live). Create and Host
wrote a new save each time, then `HostingSession.Start` refused ("A server is already running") and the client went back to
the New Game screen with no message. Two client bugs: the save was written before any check, and the refusal was put on a
New Game screen that the game-creation reset had just rebuilt, whose first frame cleared it (the catalog check resets the one
error field when the mods load fine). The error was also drawn at the top of the scrolled page, away from the Create and Host
button.

- `HostingSession.Preflight(settings, newGame)` checks, before anything is written: an existing server (this run's, or one
  found through the record file with the pid + start-time check), the bind address, the port, and Server.Host. `Start` runs the same
  check again.
- A record whose server is gone is stale: `FindRunning` clears it, and the admin handoff file only if it names that dead pid.
- `HostNewGameFlow` is the order of work for Create and Host: preflight, create the save, start. Nothing is created when the
  preflight says no.
- When the save was written and the start then fails (rare after the preflight: the spawn itself fails), the save is **kept**.
  It is a complete, valid game; deleting a player's file automatically is worse than one extra file. The error names it
  and says to use Host a Save.
- Existing server: `ExistingServerWindow` says so and offers Open Host Console (reattach), Stop Server (the console's admin
  Shutdown, else the signal path for that exact pid), or Cancel. It opens at startup (once per run) and when the player
  tries to host or host a save.
- Host errors live in `NewGameErrorState.Host`, separate from the catalog error, and are drawn in the footer by the button.
- The console says "The server stopped before it finished starting" (with the log path) when the process exited before it
  ever answered and the log had nothing it recognised.
