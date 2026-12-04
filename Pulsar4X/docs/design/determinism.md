# Determinism and random numbers

Status: reference note, updated 5 Dec 2026 (phase 2 follow-up). The same game seed must give the same galaxy and the same starting game. A save must replay exactly: loading it and running on must give what the uninterrupted game would have given.

## Seed tree

All seeds come from one tree (`Engine/Random/SeedTree.cs`, SplitMix64):

```
SeedTree.Root(MasterSeed)
├── "global", 0                        → global manager node
│   └── "generation", 0 / "runtime", 0 → its streams
├── "system", <blueprint or generated seed> → system node
│   ├── "generation", 0                → generation stream (bodies, minerals, jump-point positions)
│   ├── "runtime", 0                   → stream used by processors once the system is built
│   └── "mineral-layer-mass", <dry mass bits> → "sma", … → "ecc", … → "mineral-layer", <layer>
├── "system-ordinal", <n>              → system with seed -1 (Sol / hand-built), keyed by creation order
├── "generated-system", <i>            → seed of generated system i
├── "generated-system-name", <i>       → name stream of generated system i
└── "jump-links", 0                    → JPFactory.LinkAllJumpPoints
```

- `SeedTree.Derive(parent, domain, key)` depends only on its inputs, never on call order. Keys must be stable identifiers (a seed, an index in a fixed list, a string name, physical values known before naming), never an entity id, a process counter or `string.GetHashCode`. String keys use FNV-1a (`SeedTree.Hash`).
- Every gameplay stream is a `Pcg32Random` (PCG32 XSH-RR, a `System.Random` subclass that overrides every draw method), so its full state is two `ulong`s.

## Rules

- Never `new Random()`, `Random.Shared`, `RandomNumberGenerator`, `Environment.TickCount`, `Guid.NewGuid` or `DateTime.Now/UtcNow` for a decision. `DeterministicGenerationTests.Engine_HasNoUnseededRandomnessOutsideTheKnownSites` scans `GameEngine/` for all of them; sites that are allowed are listed in the test by path with a reason.
- A new stream that must survive a save belongs on an `EntityManager` (see `StreamFor(domain, key)`) or is derived on demand from the seed tree. A short-lived local stream (`MarketHistory`, `AsteroidDamage`, `LayerRng`) is a `Pcg32Random` seeded from stable inputs.
- `game.RNG` is the stream of the system whose processors are running on this thread (`EntityManager.Current`, set in `ManagerSubPulse.ProcessSystem`), otherwise the global manager's stream. Code inside processors therefore never shares a stream across threads. `game.NextPortraitSeed()` routes the same way.
- Ship names default to the launching system's RNG (`ShipFactory.CreateShip` → `NameFactory.GetShipName(game, starsys.RNG)`); the default `NameDB` is that name, not the entity id (ids are process-wide, so two same-seed games in one process would otherwise differ only in that name). Recruitment and the naval academy draw from the colony's manager.
- `MineralDepositFactory.LayerRng` keys on the system node and the body's dry mass, semi-major axis and eccentricity, which exist before the body is named (layers are built while the body is still called "ProtoBody"). It falls back to the name only when the body has no mass yet.

## Saves

- Each manager saves `_seed` and `RngStateForSave` (the PCG state). A load restores the stream exactly where it was, so `ReplayDeterminismTests.SaveLoadThenContinue_EqualsContinuingWithoutTheSave` (20 days, save, 25 more days, against a reload that runs the same 25 days) matches line for line.
- A save made before this branch has `_rngSeed` and no `_seed` or PCG state (the team's lunaAttempt and RefitStuck repro saves are in that group). Those still load: `_seed` is derived as `SeedTree.Derive(root, "system", _rngSeed)` (or `"global", 0` for the global manager, or `"system-ordinal", n` when `_rngSeed` is -1 or missing), and the runtime stream starts fresh. The replay guarantee begins at the first save in the new format. A new-format save missing `RngStateForSave` is rejected (`UnsupportedSaveException`); the load dialog shows that message, not a stack trace.
- Activity state and observers are not saved, so a reloaded game has every system in Stasis until something observes it. The replay tests wake every system explicitly.

## Entity ids and threading

- Entity ids come from a process-wide counter that is never reset for a new game, so a game still held in the process cannot collide with a new one. A save stores the counter, so a load continues exactly. Consequence: ids within one process are offset between games; a fresh process starts at 0.
- Each manager holds an id block (8192 ids, refilled below 1024) for entity ids and cargoable ids. `MasterTimePulse.AdvanceOneStep` tops up every active system's blocks on the main thread, in system order, before the step, in both threaded and single-threaded modes. Inside a step a system only takes from its own block, so threaded and single-threaded runs give the same ids. Outside a step (`Current == null`) ids come from the locked game counter.
- `EntityManager.AddEntity` throws on a duplicate id anywhere in the game (checked on the main thread). The cross-manager scan is skipped on a system thread; `ThrowIfDuplicateIds` runs on the main thread after every step and catches a duplicate created during the step.
- Id counters throw `OverflowException` instead of wrapping to negative ids (only after about 2^31 entities).
- Manager ids come from the seeds (`EntityManager.DerivedManagerId`, salted on collision).
- `ReplayDeterminismTests.ThreadedRun_EqualsSingleThreadedRun` runs 45 days with every system woken (ten in the EarlyTech scenario) both ways and requires ids, streams, positions, populations and minerals to match. It also requires at least two systems to have created entities, each new id in that system's block.

## Known limits

- Faction funds under threading. Systems that run in parallel pay into and trade with the same factions and markets. `Ledger` writers and readers all take the lock and list methods return snapshots (before, a reader on the API thread could throw "Collection was modified", and a decimal funds read could tear). What one system can afford or buy still depends on what another system did earlier in the same step, so funds differ between threaded runs. The threaded test reports funds and does not assert them. A real fix is to queue cross-system effects per system during the step and apply them on the main thread in system order afterwards.
- Jumping or transferring an entity (`EntityManager.Transfer`, from `JumpOrder` and `FleetOrder`) writes into another system's manager, and can run on a system thread while that other system is processing. This data race pre-dates the seed-tree work. A real fix is to queue cross-system transfers for the main thread, like the proposed cross-system effects queue.
- A load while another game is still held in the process can collide with that game's ids; the duplicate guard throws instead of corrupting silently.
- Cargoable ids handed out while mods load depend on how many mods were loaded earlier in the process. They are never used as a seed or a sort key.
- The quickstart and the new-game screen share one seed: quickstart uses the screen's current value (typed or rerolled). Reroll draws from the OS, which is the player's choice, not simulation randomness.

## What is not seeded on purpose

- Password salt (`Player.GenerateSalt`), identity GUIDs for designs, components, jobs, commands and sessions (`Guid.NewGuid`): they name things and nothing orders or decides by them.
- UI and cosmetics: portrait builder "Random", `SysBodyIcon` (seeded by entity id), command-refusal toast timing, feedback file names, profiling stopwatches.

## Design: lazy, save-scum-proof galaxy (not implemented)

Goal (Jon): the galaxy is generated lazily as it is explored, the same seed always gives the same galaxy, and reloading and scanning in a different order cannot change anything. Scanning A then B gives the same links as B then A.

Today `GameSetup` builds every system up front, `JPFactory.GenerateJumpPoints` places each system's jump points from that system's generation stream, and `JPFactory.LinkAllJumpPoints` pairs all unlinked points at once from one "jump-links" stream. The pairing is deterministic for a given set of systems, but it depends on the whole set, so it cannot be lazy.

### Proposal

1. **Sectors.** Divide the galaxy plane into fixed square sectors with integer coordinates `(sx, sy)`. The stars of a sector come from `Derive(Root(seed), "sector", pack(sx, sy))`: a star count, positions within the sector and each star's system seed `Derive(sectorNode, "star", i)`. A star's stable id is `(sx, sy, i)`. Generating a sector reads nothing but its coordinates, so any order gives the same stars. A star's system is still built by `StarSystemFactory` from its system seed only when someone enters or scans it.
2. **Neighbour graph.** A star's candidate neighbours are the stars within a fixed radius R, found by generating the sectors that radius touches (at most a 3x3 block if R ≤ sector size). Candidates are a pure function of positions, so they are the same no matter which side asks. Pick the graph with a symmetric rule, for example a relative neighbourhood graph or the k nearest by distance, with a link kept when *either* or *both* ends list the other (pick one and keep it fixed). Ties break on the stable id, never on the order of discovery.
3. **Links.** Whether A–X is a jump link, and its other properties (transit cost, and later any hidden-until-surveyed details), come from `Derive(Root(seed), "link", pack(min(A,X), max(A,X)))`, ordered by stable id. Both ends compute the same value, so scanning A first or X first agrees. There is one jump point at each end of each link. Links are two-way, and hidden until surveyed. One-way links may come later.
4. **Jump-point count.** A system's jump-point count is its degree in the graph (one jump point per end of each link), not `GetNumJPForSystem`'s random draw, so a system can be fully linked before its neighbours are built. Jump-point positions inside the system can stay on the system's own generation stream, keyed per link (`Derive(systemNode, "jump-point", otherStarId)`), so building a system never needs its neighbours built. Because jump points equal links, the link-density setting is also the jump-point density.
5. **JPFactory.** `GenerateJumpPoints` becomes "create one jump point per graph edge"; `LinkAllJumpPoints` becomes `LinkIfBothBuilt(A, X)`, called when a system is built: for every edge whose other end is already built, link the two points; otherwise the point stays a stub that knows its target star id and is linked when the target is built. Surveying a stub reveals the target's star id and position without building it.
6. **Save size.** Unbuilt sectors and stars are never saved; they are recomputed from the seed. A save holds built systems (as today) plus, per stub jump point, the target star id (a few bytes), and a generator version (so an engine or mod change cannot silently alter the unexplored galaxy under an existing save and orphan stub targets). Survey and discovery state is per faction as today. The save grows with what has been explored, not with the galaxy.
7. **Save-scumming.** Nothing in the scheme reads a runtime stream, the clock, or exploration order, so reloading and doing things differently cannot change the map. Runtime streams (combat, events) stay saved per manager and replay exactly; they are not reseeded on load.
8. **Settings.** Galaxy shape and size, and link density (sparse with chokepoints vs nearest-few), are game settings options. Every star must be reachable: that is the one non-local piece, and needs a connectivity pass (or an equivalent) decided before building.
9. **Neighbour-graph locality.** A relative neighbourhood graph stays within the sectors a radius-R query touches (at most 3×3 if R ≤ sector size). A k-nearest rule that keeps a link when *either* end lists the other needs each candidate's own neighbourhood, which can reach a 5×5 block of sectors, not 3×3.

### Decided

- Galaxy shape and size: a game settings option.
- Link density (sparse, with chokepoints, vs nearest-few): a game settings option, and also the jump-point density.
- Every star must be reachable.
- Links are hidden until surveyed, and two-way for now; one-way links may come later.
- There is one jump point at each end of each link.

### Anchored systems (Jon's proposal, still to be confirmed in detail)

Sol, blueprint systems and starting systems are tacked on as extra "anchored" systems. They do not change how the lazy procedural galaxy is generated.

- Each anchored system has a stable id *outside* the procedural `(sx, sy, i)` space (for example `"anchor:Sol"` or `"anchor:" + blueprint UniqueID`), so it can never collide with a procedural star id.
- Its attach point is chosen from the seed: `Derive(root, "anchor", name)` picks a sector and a procedural star in that sector. The anchored system gets one link to that star (starting systems maybe 2–3 links, as a game setting) — to the attach star and, if more than one, to that star's neighbours. Those procedural stars each gain one extra jump point for the new link; nothing else in procedural space changes (their other links, positions and system seeds stay as the procedural rules produced them).
- Reachability of an anchored system is inherited from the connected procedural graph: once every procedural star is reachable, every anchored system that attached to one is reachable too.
- Starting systems (and Sol / known blueprints used at setup) are built up front, because they are anchored and known at game start. Everything else stays lazy.
- Starting-system placement uses a configurable min–max separation band: not too close, and not too far, as a game setting. Measure the band in *jumps* on the procedural graph (graph distance between attach stars), not map distance. Jump count is what the player actually travels; a short map distance can still be many transits in a sparse graph, and a long map distance can be only a few jumps in a dense one. "At least 3 jumps and at most 8" is a setting people can reason about. Implementation is a bounded BFS out to the max; if the other attach star is reached before the min, or is not reached by the max, the candidate fails. Map distance can be a cheap first reject (obviously nearer than any possible min-jump span) but should not be the setting itself. If a candidate falls outside the band, or would otherwise be unusable, rehash deterministically with a counter until it is valid: `Derive(root, "anchor", name + ":" + attempt)` for attempt = 0, 1, 2, …, trying attach points in that order. The first candidate that lands on a real procedural star and sits inside the band relative to every already-placed starting attach point wins. Place starting systems in a fixed name order (sorted names) so the same seed and the same set of names always pick the same attach points, regardless of the order they were requested. (If useful, the same band can apply between any two anchored attach points, not only starting systems.)

### Still open

- Confirm the details of the anchored-systems plan above (id format, default starting-system link count, default min/max jump band, and the rehash domain string).
- How to implement the non-local connectivity pass so every star is reachable without breaking locality of the rest of the generator.
- Threading: building a system during a parallel step must not take shared ids or streams. Proposal: queue builds and run them on the main thread between steps, in stable-id order.
