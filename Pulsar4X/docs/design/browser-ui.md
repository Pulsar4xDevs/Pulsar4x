# Browser UI and its server bridge

The headless server can serve a browser UI beside its TCP port. A browser is one more client of the same `NetworkGameHost`: same
sessions, same tokens, same faction projection, same commands. The two core principles of [multiplayer.md](multiplayer.md) hold
unchanged.

## Running it

Build `Pulsar4X.Server.Host` in Release, then from its output folder:

- **Try it on this machine:** `./Pulsar4X.Server.Host --web-demo`, and open http://localhost:8080. This starts the three-player Early
  Start; each faction has a Play button and nobody types a token. Everything binds to 127.0.0.1 and the tokens are kept in memory only.
  Open a second tab to play another faction, or found one of our own there. The first faction is the host's and controls the clock.
- **The persistent galaxy, on this machine:** `./Pulsar4X.Server.Host --web-demo --realtime-rate 600`. Ten game minutes pass each second and
  nobody can stop them. See [the persistent galaxy](multiplayer.md#the-persistent-galaxy-29-dec-2026).
- **A real game:** `./Pulsar4X.Server.Host --save game.json --web-port 8080 --web-bind 0.0.0.0`. Players open
  `http://<server>:8080`, and join with the faction ID and token we send them from `server-tokens.json`.

| Flag | Meaning |
| --- | --- |
| `--web-port N` | Serve the browser UI (0 lets the system pick a port). Without it there is no HTTP at all. |
| `--web-bind <ip>` | Default 127.0.0.1. Another address opens it to that network. |
| `--web-local-join` | A browser on the server's own machine joins without a token. Refused with any bind but loopback. |
| `--web-newcomers` | A visitor may found a new faction from the join page. Off by default: anyone who can open the page can use it. |
| `--web-demo` | The scenario above, with `--web-port 8080 --web-local-join --web-newcomers`; `--scenario`, `--save` and `--web-port` still override. |

**From the game's own launch (29 Dec 2026).** New Game and Host a Save have "Serve the browser UI" (web port, default 8080; bind:
this computer, every network, or an address typed in; newcomers) and "Choose the time rules" (clock mode: host-controlled, chunks or
the persistent clock with its rate; whose halts count, pause or slow down, whether others may pause, max pause). Off, neither passes
any flag, so the save keeps its own. The time rules become `--realtime-rate`, `--no-chunks` or `--chunk-*`, `--halt-*`,
`--slowdown-*`, `--guest-pause`/`--no-guest-pause` and `--max-pause-minutes` (`HostTimeRules.ToArguments`).

**From the Host Console**, over the admin channel: `admin.webStatus` (state, settings, the browsers connected and the faction each
asked for, and the server's last 200 output lines), `admin.webControl` (start, stop, restart with new settings; the game and the faction
port run on, browsers are dropped and come back by themselves), `admin.joinTicket` (a one-time code for a faction, 15 minutes, typed
in the token field; the token itself is never shown) and `admin.setTimePolicy` (the time rules, live). With `--admin-file` the server
can start its browser UI later even without `--web-port`. The console marks a claimed slot "(browser)" when a browser asked for that
faction, "(desktop)" otherwise. There is no "pause when a player disconnects" rule; the console offers only the rules the server has.

The server speaks plain HTTP. Beyond a trusted network it belongs behind a VPN or a TLS proxy, because the token travels in the join
request. The proxy has to pass the original `Host` header on, or the origin check below refuses the socket.

The program needs the ASP.NET Core runtime, which the .NET SDK includes.

## Parts

- **`Pulsar4X.Api/Net/IWireChannel`**: what `NetworkGameHost` needs of a transport. TCP is one; `ServeAsync` takes any other.
- **`Pulsar4X.Server.Web`**: a library of its own, so the desktop client does not load ASP.NET.
  - `WebGameHost`: Kestrel, the page's files (embedded in the assembly), `GET /api/lobby`, `POST /api/local-join`, `POST /api/newcomer`, `/ws`.
  - `WebSocketWireChannel`: one JSON `WireFrame` per text message.
  - `BrowserView`: a whitelist that leaves out of the events what the page does not read. It comes after the faction projection and is
    not the visibility boundary. Joining the Early Start costs about 0.95 MB, most of it Sol's 500 asteroids.
  - `JoinTickets`: the one-time tickets of the local join.
  - `wwwroot`: plain HTML, CSS and JavaScript modules. There is no build step and no package.

| Script | Holds |
| --- | --- |
| `app.js` | Joining, reconnecting, the clock bar, what goes where |
| `wire.js` | The socket: requests with answers, and pushed events |
| `galaxy.js` | What our faction knows, kept current by the events |
| `orbits.js` | Positions from orbits, the same sums as `SnapshotOrbits.cs` (rule 2: positions are not streamed) |
| `map.js` | The canvas |
| `orders.js`, `panels.js` | The order form; fleets, colonies, inspector, event log |
| `modules/ships-detail.js` | The Ships tab: every ship's power, short ones first, why it is short, the power order; the ship inspector (drive, crew and officer seats, parts, cargo and fluid tanks, sensors and weapons, towing, refit, log) |
| `modules/commanders.js` | The People tab: the roster, open seats with a picker, free agents, academies, officers' messages |
| `modules/fleets-manage.js` | Under the chosen fleet or ship: rename, flagship, commander, flag officer, moving ships and fleets, new fleet, disband; the order queue; more orders (warp, orbit changes, a burn, waits, towing, mining, standing refuel) |
| `dom.js`, `format.js` | Page elements; reading and writing values |
| `modules/colonies-detail.js` | Under a colony: power grid, workforce and needs, atmosphere, mining (and across colonies), installations, stock rules |
| `modules/production.js` | Production tab: every line's jobs (reorder, repeat, cancel), new jobs from the line's catalog, the construction queue; the true rate of a line and what lowers it; launch pads (hulls waiting, the next launch or why it is held, launch fuel for the spaceport and for each pad) |
| `modules/research.js` | Research tab: labs (scientist, funding, queue) and the tech tree with what opens what |
| `modules/markets.js` | Markets tab (books, listings, price chart, price intel, profit hints) and Finance tab (ledger, categories, assets valuation) |
| `modules/designers.js` | The Design window (header button): the library of designs by kind, obsolete, delete, copy into a designer |
| `modules/component-designer.js` | Component and ordnance designers: the server works the design out (`previewComponentDesign`) |
| `modules/ship-designer.js` | Ship classes: stacks, armour, sums from the parts, power balance, side view; `SaveShipDesignCommand` |
| `modules/ordnance-ground-designer.js` | Which templates are ordnance; the ground unit and kit designers (`previewGroundDesign`, `previewGroundKit`): soldiers, power armour, vehicles and aircraft, the settings of adjustable parts, picked ammunition, hull armour, and the saved designs (change, copy, obsolete, delete) |
| `modules/webgl-engine.js` | The 3D views' engine, plain WebGL2 with no library: a mesh maker, an orbit camera, lighting, the cutaway, wires, picking; and the panel (`Viewer3d`) that asks the server and falls back to the 2D picture |
| `modules/ship-3d.js`, `modules/ground-3d.js` | The ship class and the ground unit in 3D, mounted by their designers. `modules/ground-movers-3d.js` has the figures of what moves a ground unit |
| `modules/combat.js` | Defence (fire controls, weapons, ordnance), sensor contacts, the combat and ship's log; the floating window the others use |
| `modules/ground.js` | Ground forces from `groundForces`: armies with their march forecast (`previewMarch`), troop ships and flotillas, raising and reinforcing armies, formations and groups, battles, after-action and flat map with water and roads (`groundClash`) |
| `modules/diplomacy.js` | Stances and grants toward each known faction, a faction's profile, the foreign entities we see |
| `modules/galaxy-map.js` | The galaxy map (systems laid out in rings by jumps from home), the navigator with survey progress, the log filters, view and event-halt settings |
| `modules/ships-extra.js` | In the ship inspector: heat and emissions (aerobraking heat, plant output used and idle, lit sensors; the engine keeps no hull temperature or radiators), the powered parts by power order, wrecks, crates and lifeboats nearby (tow, salvage, claim, collect, rescue). Under a ship or fleet: cargo trips (load, unload, carry between colonies) |
| `modules/astrogation.js` | The Δv planner window (tool row): Hohmann burns, transit time, phase angle and the next window, and a porkchop of Lambert transfers, from the orbits the page has. Plans only; it gives no order |

The page cannot run a template's formulas, so `previewComponentDesign` (an `IComponentDesignPreviewer` the engine server has; not on
`IGameServer`, so its test doubles need not grow) builds the design on a fresh designer exactly as `CreateComponentDesignCommand` does,
and is not saved. The ship designer's sums are worked out on the page from the parts' own numbers; the server works the class out
again on save, and the library then says whether it is valid. Its delta-v is not shown (it needs the fuel load the server works out).

### The 3D views

The page asks `preview3d` with the design as it stands in the form, and `Web3dPreview.cs` answers with the shapes of the desktop's own
models: for a ship the armour skin and the solids of its damage scene (or its hull sections), for a ground unit the skin and the box and
kind of each part. Nothing is saved. The op is the bridge's own: `Web3dPreviewChannel` answers it for the faction the server has bound to
the connection, and passes everything else on, so TCP clients and `IGameServer` do not have it.

- X is ahead, Y to the left and Z up, in metres. A soldier lies on the back in the damage model; `ground-3d.js` stands them up.
- The figures in `ground-3d.js` (guns by their template, engines, tracks, wheels, wings, rotors, crew, stores) are ports of
  `GroundModel3D` and `GroundPartShape`; the solids in `webgl-engine.js` are those of `SolidMeshes`. Change one, change the other.
- What moves a ground unit (legs, screws, waterjets, skirts, fans, beating wings, tail rotors), and the head and processor of a harvester, is in `ground-movers-3d.js`, from the same
  desktop classes. `BrowserGroundFigures.mjs` builds them in Node, and `Browser3dPreviewTests` checks them against the server's boxes.
- The parts of a ship have the engine's own figures (`ShipPartFigures`, the plainer ones without small detail), so there is no port of them:
  the answer has each shape once (`Figures`) and each part says where its figure stands. The page only has the colours, `PAINTS` in
  `ship-3d.js`, in the order of `ShipPartPaint`. A stock ship is about 200 kB, sent when it is asked for.
- The cutaway cuts what an item marks as `shell`: the skin, hull sections, and what is on the outside of a vehicle.
- The view is drawn only when something moves. Without WebGL2 the 3D button is off and the 2D picture shows.

### The march forecast

We ask `previewMarch` (army, colony) when the player picks where an army should go, once for each pair, and again when the answer is older
than the armies we have. The server works it out; the page only has the words, `marchText` in `ground.js`, which say the same as the
desktop's `MarchForecasts`. `BrowserCombatGalaxyTests` compares the two, so change them together. A refused march cannot be ordered.

### What we leave to the desktop for now

These came with the merge of DevBranch (Dec 2026) and are large enough to be jobs of their own:

- In the ground unit designer: placing parts (also sets of tracks, whose settings the page has), mounts and hull plates by hand, a posture for each of the crew, "Keep parts in place", and
  test fire. A design made on the desktop keeps its hull when the page changes it.
- Painted exteriors, posed infantry and power-armour figures in the ground 3D view.
- The 3D battle map and its playback; the page has the flat map.
- The ground around a colony as the desktop draws it.
- The desktop's Launch window as a whole; the page has the pads in the Production tab.
- The desktop's reworked navigator.

A new view or event type reaches the page only after it is added to `BrowserView`.

## Security

- The token, or a ticket that the bridge swaps for it inside the server, is checked by the same `Connect` as TCP. Tokens are never
  printed, and sent only once: to the visitor who has just founded a faction, whose token it is. The browser tab keeps the token the player typed in its `sessionStorage` until they leave or close the tab.
- A ticket is good for one faction, once, for 30 seconds. It is given only to a loopback visitor that asked for this machine by name,
  from our own page, with no proxy in between.
- `/ws`, `/api/local-join` and `/api/newcomer` refuse a page from another origin.
- `/api/newcomer` does not exist (404) without `--web-newcomers`. With it, one faction may be founded every 10 seconds, up to
  `--max-players`.
- The content policy allows no inline script or style. The page puts everything from the server in as text.

## Behaviour we chose

- Only the host's faction starts, steps and changes the speed of the clock, as everywhere. `ConnectResult.ControlsClock` tells the page
  which controls to enable; the server checks each request again.
- A fleet takes a goal only with somebody in command. Without one, the page gives the order to each of its ships.
- A second join of a faction replaces the first, as with TCP. The replaced tab says so and does not fight for the seat.
- On the persistent clock the bar shows the rate in place of the controls, for the host too.
- A player who comes back on the persistent clock gets a "While you were away" window: how long, and how many events of each kind. The
  events themselves are in the log.
- The map glides between clock steps, so it can be up to one step behind the date the server last sent.

## Not there yet

Remaining desktop-only items (29 Dec 2026): switching one ship part on or off (no command for it; power priority decides who goes short),
a ship heat balance (the server reports none), reordering queued fleet orders (no command; cancel and order again), a porkchop or Δv map,
wrecks as tow or salvage targets (`WreckView` is not sent), load/unload trip orders (cargo moves between a ship and what is in range),
point defence settings, contact tracking and range alerts, and real star coordinates on the galaxy map (the API sends none, so systems are
laid out in rings by jumps from home).
