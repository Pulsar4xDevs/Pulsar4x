# Host-only games and new empires on joining

Built 2026-12-29 on `host-only-new-empire`. Tests pass and the server was tried live with a browser; **not played**.

Two things we wanted for a hosted game: a host who runs the game without playing in it, and players who can found an empire of their own
when they join instead of taking one of the scenario's. Both are rules of the game, saved with it like the time policy, so a restarted
server keeps them.

## What it does

### Host only

- The host plays no empire. We keep the scenario's human factions as they are, and every one of them becomes a seat for players. No
  faction is the host's: `Game.EffectiveHostFactionId` is -1, so no player's session starts, steps or speeds the clock, and under the
  "host" halt trigger nobody's event stops it. The host runs the clock and the rules from the Host Console (the admin channel), as before.
- We did not drop the scenario's first start. It carries the scenario's extra colonies and companies, and the multiplayer scenarios
  (Early Start for three) are written as that many joinable seats. A one-player scenario hosted host-only gives one open seat.
- The host watches the game through Space Master **Observe**: every faction and system, read-only, while the clock runs. In a host-only
  game Observe needs no vote (the host is no rival); it still goes in the SM log every player sees. Reveal and Edit still need the
  players' consent. The Host Console shows "Watch the game (whole map)" for this.
- On the desktop, "Host only (no empire for the host)" in the New Game host settings turns auto-join off, so the client opens the Host
  Console and the main menu instead of a faction.

### New empires

- When the game takes new empires, a joining player may "Start a new empire" (name, optional abbreviation, species, and a pre-made start
  when there are any) instead of taking an existing one. The server checks the request, founds the faction between two steps of the
  clock and gives back its token; the faction's slot then shows in the lobby like any other.
- **The start is the scenario's own:** the species asked for (a playable one), the scenario's start colony blueprint and starting funds,
  and the starting scientist (with the research bonus) and administrator. No catch-up bonus. The planet is made a homeworld as for a
  newcomer (`SystemBodyFactory.MakeHomeworld`). The empire knows only its own system.
- **Where it starts** (the spawn mode):
  - `fresh`: a free system far from the other players, found by the newcomer search (`NewcomerSpawner.FindSite`: further from each
    player the more advanced it is, passing over systems anybody holds or has found).
  - `premades`: when the game begins we set aside N free systems the same way and make their planets homeworlds. A player may pick one
    or take the first. When none is left, `fresh`.
  - `host`: the request waits while the Host Console offers the host six free systems; the host clicks "Place here" or "Let the game
    choose". With no console signed in, or no answer within the host's time, `fresh`.
- **Mid-game**: off by default. Then new empires may start only while the game is still at its start date (before the clock first runs);
  after that the request is refused with the reason, and the lobby says so.
- **Checks**: the game takes new empires; mid-game is allowed or the clock has not run; the name is not empty, at most 32 characters and
  not taken by any faction; the abbreviation is up to 6 letters or digits; the species exists and is playable; and the engine still has
  room (32 factions, `Game.MaxFactions`, is a hard limit). The space-master hold refuses too, as for newcomers.

The older newcomer tools are unchanged: `--newcomer`, the console's "Add newcomer faction", and `--web-newcomers` on a game that does not
take new empires still found a faction as before, with the `--max-players` cap.

## Server.Host flags

All saved with the game; a flag overrides what the save says, and a flag left out keeps it.

| Flag | Meaning |
|---|---|
| `--host-only` | The host plays no empire. Once saved on, a restarted server stays host-only. |
| `--new-empires on\|off` | Joining players may found new empires. |
| `--new-empire-spawn fresh\|premades\|host` | Where they start. |
| `--new-empire-premades N` | How many starts `premades` sets aside (0 to 16; 4 when `premades` is given without it). |
| `--allow-new-empires-midgame`, `--no-new-empires-midgame` | Also after the clock has run, or not. |
| `--new-empire-host-timeout seconds` | How long `host` waits for the host (10 to 3600, default 120). |

Example: `Pulsar4X.Server.Host --scenario Pulsar4x.Scenario.EarlyTechMultiplayer3 --host-only --new-empires on --new-empire-spawn premades --new-empire-premades 2 --web-port 8080`.

The pre-made starts are set aside once, at start-up, while the game is still at its start date (a new scenario game, or the save the
desktop client writes for a new hosted game). `Game.PremadesSetAside` keeps a restart from setting aside more.

## Where it lives

- `Pulsar4X.Api/NewEmpirePolicy.cs`: the saved rules (`NewEmpirePolicy`), the request and answer, and what the lobby offers.
- `GameEngine/Api/EngineGameServer.NewEmpires.cs`: the checks, the spawn modes, the host's placement and its timeout.
- `GameEngine/Factions/NewcomerSpawner.cs`: `FindSites`, `ReservePremades`, `PremadeStart`; set-aside systems count as claimed.
- `Game.NewEmpires`, `Game.PremadeStarts`, `Game.PremadesSetAside`: saved.
- Lobby: `LobbyInfo.NewEmpires` (TCP) and `WebLobby.NewEmpires` (browser) carry `NewEmpireOffer`: allowed now or why not, the spawn mode,
  the playable species, the pre-made starts left, host-only.
- TCP: the pre-session op `newEmpire` (`NewEmpireRequest` → `NewEmpireResult`); the desktop Join Server window uses it through
  `RemoteGameServer.StartNewEmpireAsync`. The connection's pre-auth deadline is put off while the host may be placing the empire.
- Browser: `POST /api/newcomer` takes `Name`, `Abbreviation`, `SpeciesId`, `PremadeSystemId`, `PlayerName` and answers `FactionId`,
  `Token`, `Refusal`, `SystemName`. It is open when the game takes new empires (or with `--web-newcomers`, the old way).
- Admin channel: `AdminStatus.NewEmpires` and `AdminStatus.PendingEmpires`; `admin.placeNewEmpire` places one.
- Desktop: the host settings panel (`HostSettingsPanel`, `HostSettingsDraft`, `HostSettings`, `ServerHostCommand`), the Host Console
  (`DrawNewEmpires`), the Join Server window.
- Tests: `NewEmpireTests`, `BrowserNewEmpireTests`, `HostOnlySettingsTests`.

## Defaults chosen

- Host-only keeps the scenario's human factions as open seats instead of removing the first one (see above).
- Spectating is Space Master Observe, approved without a vote in a host-only game and logged as usual.
- New empires are off unless turned on; mid-game is off unless turned on.
- `premades` sets aside 4 starts when no number is given; when they run out the empire starts `fresh`.
- `host` offers 6 free systems and waits 120 seconds; with no console signed in it does not wait at all. Either way it then starts `fresh`
  (the game's own first choice).
- A placed system someone has taken meanwhile falls back to `fresh`.
- No player cap beyond the engine's 32 factions. New empires are spaced 10 seconds apart on a server (as browser newcomers were), so one
  visitor cannot fill the game in a burst.
- New empires get no stances with the scenario's companies (those sit round Earth); they meet everyone as strangers.
- The desktop Host a Save panel keeps the save's new-empire rules unless "Change the save's new-empire rules" is ticked; New Game always
  writes them.

## Not there yet

- The set-aside starts are chosen one after another by the newcomer search, which keeps them from the players but not from each other:
  two can be neighbours.
- An empire founded from the desktop Join window (the TCP lobby) is not written to the server log; one founded from a browser is.
- A request the host is placing waits on an open HTTP request or TCP connection; a player who closes the page loses it, and the empire may
  still be founded (its token then only in the server's tokens file).
