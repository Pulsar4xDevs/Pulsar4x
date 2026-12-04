# Determinism and random numbers

Status: reference note, updated 5 Dec 2026 (phase 2). The same game seed must give the same galaxy and the same starting game. A save must replay exactly: loading it and running on must give what the uninterrupted game would have given.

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

- Never `new Random()`, `Random.Shared`, `RandomNumberGenerator`, `Environment.TickCount`, `Guid.NewGuid` or `DateTime.Now/UtcNow` for a decision. `DeterministicGenerationTests.Engine_HasNoUnseededRandomnessOutsideTheKnownCosmeticSites` scans `GameEngine/` for all of them; sites that are allowed are listed in the test by path with a reason.
- A new stream that must survive a save belongs on an `EntityManager` (see `StreamFor(domain, key)`) or is derived on demand from the seed tree. A short-lived local stream (`MarketHistory`, `AsteroidDamage`, `LayerRng`) is a `Pcg32Random` seeded from stable inputs.
- `game.RNG` is the stream of the system whose processors are running on this thread (`EntityManager.Current`, set in `ManagerSubPulse.ProcessSystem`), otherwise the global manager's stream. Code inside processors therefore never shares a stream across threads. `game.NextPortraitSeed()` routes the same way.
- Ship names default to the launching system's RNG (`ShipFactory.CreateShip` → `NameFactory.GetShipName(game, starsys.RNG)`); recruitment and the naval academy draw from the colony's manager.
- `MineralDepositFactory.LayerRng` keys on the system node and the body's dry mass, semi-major axis and eccentricity, which exist before the body is named (layers are built while the body is still called "ProtoBody"). It falls back to the name only when the body has no mass yet.

## Saves

- Each manager saves `_seed` and `RngStateForSave` (the PCG state). A load restores the stream exactly where it was, so `ReplayDeterminismTests.SaveLoadThenContinue_EqualsUninterruptedRun` (20 days, save, 25 more days, against a reload that runs the same 25 days) matches line for line.
- Saves without a seed are rejected (`InvalidOperationException`: old saves are not supported). Old-save compatibility was dropped on purpose.
- Activity state and observers are not saved, so a reloaded game has every system in Stasis until something observes it. The replay tests wake every system explicitly.

## Entity ids and threading

- Entity ids come from a process-wide counter that is never reset for a new game, so a game still held in the process cannot collide with a new one. A save stores the counter, so a load continues exactly. Consequence: ids within one process are offset between games; a fresh process starts at 0.
- Each manager holds an id block (8192 ids, refilled below 1024) for entity ids and cargoable ids. `MasterTimePulse.AdvanceOneStep` tops up every active system's blocks on the main thread, in system order, before the step, in both threaded and single-threaded modes. Inside a step a system only takes from its own block, so threaded and single-threaded runs give the same ids. Outside a step (`Current == null`) ids come from the locked game counter.
- `EntityManager.AddEntity` throws on a duplicate id anywhere in the game (checked on the main thread).
- Manager ids come from the seeds (`EntityManager.DerivedManagerId`, salted on collision).
- `ReplayDeterminismTests.ThreadedRun_EqualsSingleThreadedRun` runs 45 days with ten active systems both ways and requires ids, streams, positions, populations and minerals to match.

## Known limits

- Faction funds under threading. Systems that run in parallel pay into and trade with the same factions and markets. `Ledger` is now locked (before, payments from two threads could be lost), but what one system can afford or buy still depends on what another system did earlier in the same step, so funds differ between threaded runs. The threaded test reports funds and does not assert them. A real fix is to queue cross-system effects per system during the step and apply them on the main thread in system order afterwards.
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
3. **Links.** Whether A–X is a jump link, and its properties (which jump point on each side, transit cost, hidden or not), come from `Derive(Root(seed), "link", pack(min(A,X), max(A,X)))`, ordered by stable id. Both ends compute the same value, so scanning A first or X first agrees.
4. **Jump-point count.** A system's jump-point count is its degree in the graph, not `GetNumJPForSystem`'s random draw, so a system can be fully linked before its neighbours are built. Jump-point positions inside the system can stay on the system's own generation stream, keyed per link (`Derive(systemNode, "jump-point", otherStarId)`), so building a system never needs its neighbours built.
5. **JPFactory.** `GenerateJumpPoints` becomes "create one jump point per graph edge"; `LinkAllJumpPoints` becomes `LinkIfBothBuilt(A, X)`, called when a system is built: for every edge whose other end is already built, link the two points; otherwise the point stays a stub that knows its target star id and is linked when the target is built. Surveying a stub reveals the target's star id and position without building it.
6. **Save size.** Unbuilt sectors and stars are never saved; they are recomputed from the seed. A save holds built systems (as today) plus, per stub jump point, the target star id (a few bytes). Survey and discovery state is per faction as today. The save grows with what has been explored, not with the galaxy.
7. **Save-scumming.** Nothing in the scheme reads a runtime stream, the clock, or exploration order, so reloading and doing things differently cannot change the map. Runtime streams (combat, events) stay saved per manager and replay exactly; they are not reseeded on load.

### Open questions for Jon

- Galaxy shape and size: unbounded plane, a disc with a density falloff, or a fixed number of sectors? Fixed size makes "all systems" listings possible.
- Neighbour rule: relative neighbourhood graph (sparse, natural chokepoints) or k-nearest (denser)? Must every star be reachable (needs a connectivity pass, which is not local), or can isolated pockets exist?
- Where does Sol sit, and are the hand-built systems (Sol and blueprints) placed at fixed sector coordinates with fixed links, or linked by the same rule as generated stars?
- Should a scenario's starting systems keep today's eager generation (built at game start), with laziness only beyond them?
- Can jump links be one-way or hidden until surveyed from both sides?
- Should an existing ordering-sensitive rule (`GetNumJPForSystem`) be kept for flavour, or is "degree = number of jump points" acceptable?
- Threading: building a system during a parallel step must not take shared ids or streams. Proposal: queue builds and run them on the main thread between steps, in stable-id order.
