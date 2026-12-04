# Determinism and random numbers

Status: reference note, updated 5 Dec 2026 (lazy galaxy phase 1: positionless graph). The same game seed must give the same galaxy and the same starting game. A save must replay exactly: loading it and running on must give what the uninterrupted game would have given.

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
├── "jump-links", 0                    → JPFactory.LinkAllJumpPoints (until lazy galaxy phase 2)
└── "star" / "parent" / "link" / "anchor" → GalaxyGraph (lazy galaxy, see the design below)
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

## Design: lazy, save-scum-proof galaxy (phase 1 built: graph only)

Goal (Jon): the galaxy is generated lazily as it is explored, the same seed always gives the same galaxy, and reloading and scanning in a different order cannot change anything. Scanning A then B gives the same links as B then A.

Today `GameSetup` builds every system up front, `JPFactory.GenerateJumpPoints` places each system's jump points from that system's generation stream, and `JPFactory.LinkAllJumpPoints` pairs all unlinked points at once from one "jump-links" stream. The pairing is deterministic for a given set of systems, but it depends on the whole set, so it cannot be lazy.

Revised 5 Dec 2026 (Jon): links do not have to go to near neighbours, and systems may not need positions at all. The earlier sector / neighbour-radius proposal is dropped. The galaxy is now a positionless graph. Phase 1 (`GameEngine/Galaxy/GalaxyGraph.cs`, tests in `GalaxyGraphTests`) builds that graph on its own; nothing in game setup uses it yet.

### The graph (built in phase 1)

```
SeedTree.Root(MasterSeed)
├── "star", i                → system seed of procedural star i (0..N-1)
│   ├── "jump-point", other  → seed of the jump point in star i leading to `other`
│   └── "position", 0        → cosmetic position (display only)
├── "parent", i              → spanning-tree parent of star i (mod i)
├── "link", (lo << 32) | hi  → extra-link roll for the pair lo < hi
├── "anchor", name:attempt   → attach-star roll for an anchored system
│   └── "anchor-link", star  → rank of the attach star's neighbours for extra anchor links
└── "anchored-system", name  → jump-point node for an anchored system (provisional, see phase 2)
```

1. **Stars.** The galaxy is N procedural stars with ids 0..N-1. N is the galaxy-size setting (`GalaxyGraphSettings.StarCount`, largest supported 10,000). Star i's system seed is `Derive(root, "star", i)`. A star has no position in the rules. Nothing is built until asked for.
2. **Reachability: a spanning tree.** Each star i > 0 links to its parent `p(i) = Derive(root, "parent", i) mod i`. Every chain of parents strictly decreases and ends at star 0, so every star reaches star 0 and the whole galaxy is connected, whatever the density. The rule only reads star i's own key, so it stays local. (This is a random recursive tree: low ids collect more children, star 0 has about ln N, and tree depth is about ln N, so the galaxy is never a long chain. About half the stars are leaves of the tree, so a sparse setting has plenty of dead ends.) **This resolves the old "non-local connectivity pass" question: there is no pass.**
3. **Extra links: the link-density setting.** The pair (a, b) with a < b is also linked when `Derive(root, "link", (a << 32) | b)` is below a threshold. The setting is `ExtraLinksPerStar`, the average number of extra links per star on top of the tree (the tree alone gives just under 2), so the pair probability is `ExtraLinksPerStar / (N - 1)`. 0 gives a pure tree (every route a chokepoint); 2-3 gives a well-connected web. A tree link and an extra link on the same pair count once.
4. **A star's links** are found by checking every other star: O(N) hashes the first time, then cached. The parents are computed once, up front (N ints), so finding a star's tree children costs nothing extra. Both ends compute the same answer from the ordered pair, so querying in any order gives the same links.
5. **Jump points equal links.** One jump point at each end of each link, so the link-density setting is also the jump-point density. The jump point in star i leading to star j is seeded by `Derive(systemNode(i), "jump-point", j)`, so building one system never needs the other built. Links are two-way and hidden until surveyed (survey state is per faction and outside the graph).
6. **Cosmetic position.** An optional position per star in a disc, from `Derive(systemNode, "position", 0)`. Nothing in the rules uses it. It is there in case another kind of travel between systems is added later, and for a galaxy map.
7. **Anchored systems** (Sol, blueprint systems, starting systems) get negative ids (-1, -2, ... in sorted-name order), never a procedural id. Each anchored system's attach star is `Derive(root, "anchor", name + ":" + attempt) mod N`. If it asks for more than one link (`AnchorRequest.Links`), the others go to that star's procedural neighbours, ranked by `Derive(anchorNode, "anchor-link", neighbour)`. Anchored systems add links only; they never change a procedural link, seed or parent.
8. **Starting-system band.** Starting systems (`IsStartingSystem`) must be `MinStartSeparationJumps`..`MaxStartSeparationJumps` jumps from every starting system already placed (defaults 3 and 8). This counts the jump out to an attach star, the procedural jumps between the nearest attach stars (a bounded BFS out to max - 2), and the jump in. A path through another anchored system is never shorter, because all of an anchored system's attach stars are within one jump of each other. A candidate outside the band rehashes with attempt = 1, 2, .... Names are placed in sorted (ordinal) order, so the same seed and the same set of names always give the same placement, whatever order they were requested in. Other anchored systems use attempt 0 and no band. If a starting system cannot be placed within `MaxAnchorAttempts` (default 10,000), the constructor throws `InvalidOperationException` naming the system and the band, for example when the galaxy is too small for the band.
9. **Save-scumming.** Nothing in the graph reads a runtime stream, the clock or the order of queries, so reloading and exploring differently cannot change the map.
10. **`GalaxyGraph.GeneratorVersion`** (now 1) must be bumped when a rule here changes. See the save format in phase 2.

### Measured (box, 5 Dec 2026, N = 10,000, ExtraLinksPerStar 2, 8 starting systems with 3 links each plus Sol, band 3-8)

- Construction plus anchor placement: about 1.1 s. This includes JIT and the BFS, which computes the link lists of most stars within reach. All anchors landed on attempt 0.
- One star's links, uncached: about 0.05 ms.
- Every star's links (a BFS over the whole galaxy): about 0.5 s. All 10,009 nodes are reachable.

That is fast enough, so the pair hash stays. If a much larger galaxy is ever wanted, the cheaper rule is "each star picks k partners among lower ids" (like the parent rule), plus a reverse index built once in O(N·k). That would change the link distribution, so it would need a generator-version bump.

### Decided

- Galaxy size: a game settings option (`StarCount`). Galaxy *shape* has no meaning without positions; only the cosmetic layout could use it.
- Link density (sparse, with chokepoints, vs well connected): a game settings option (`ExtraLinksPerStar`), and also the jump-point density.
- Every star must be reachable: guaranteed by the spanning tree (resolved).
- Links do not have to go to near neighbours; systems have no position in the rules (Jon, 5 Dec 2026).
- Links are hidden until surveyed, and two-way for now; one-way links may come later.
- There is one jump point at each end of each link.
- Anchored systems are tacked on with extra links, and starting systems sit inside a min/max jump band, which is a game setting.

### Phase 2 plan (not built)

1. **Lazy building.** `GameSetup` creates a `GalaxyGraph` from the game seed and the galaxy settings (stored on the game), builds the anchored systems (Sol, blueprints and starting systems) up front as today, and builds no procedural system. A procedural system is built by `StarSystemFactory` from `SystemSeed(i)` when something needs it: a ship jumps in, or a survey or sensor reveals the inside of it. Keep a map from star id to built `StarSystem`.
2. **Stub jump points.** When a system is built, it gets one jump point per entry in `LinksOf`, positioned from `JumpPointSeed`. `JPFactory.GenerateJumpPoints` becomes "one jump point per link", and `GetNumJPForSystem` goes away. `LinkAllJumpPoints` becomes "link to the other end if it is built". Otherwise the point is a stub that stores only its target id, and is linked when the target is built. Surveying a stub reveals the target id (and its cosmetic position, for a map) without building it. A jump order to a stub builds the target first.
3. **Save format.** Save the galaxy settings, `GeneratorVersion`, the anchored systems' names and accepted attempts, the built systems as today, and each stub's target id. Unbuilt stars are never saved; they are recomputed. On load, refuse (`UnsupportedSaveException`) a save whose generator version differs and that still has stubs, unless a migration exists. An old save (all systems built, links already paired) loads as "every system built, no stubs".
4. **Building on the main thread.** Building a system takes ids and seeds, so it must not happen inside a parallel step. A build request during a step is queued. `MasterTimePulse` runs queued builds on the main thread between steps, in ascending star id order, before topping up the id blocks. So threaded and single-threaded runs build the same systems with the same ids. Something that needs the system immediately (the jump itself) waits for the next step boundary.
5. **System seed hookup.** Decide how `SystemSeed(i)` feeds the existing `"system", <seed>` manager node: either pass `SeedTree.ToInt(SystemSeed(i))` as the system's generation seed, or key the manager on the star id directly. Anchored systems keep their blueprint or `"system-ordinal"` seeds; their jump points move from the provisional `"anchored-system", name` node to their real system node.
6. **Settings UI.** Galaxy size, link density, the start band and starting-system link count on the new-game screen, saved with the game.

### Still open

- Defaults: the largest galaxy size (10,000 for now; `GameSettings.MaxSystems` is 1000 today), the default link density (1.0), the default start band (3-8), and the starting-system link count (2 in the tests).
- Should the band also apply between Sol or blueprint systems and starting systems? (Currently only starting systems are banded.)
- Threading details of on-demand builds (phase 2 item 4).
