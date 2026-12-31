# Determinism and random numbers

Status: reference note, updated 5 Dec 2026 (lazy galaxy phase 2: in the game). The same game seed must give the same galaxy and the same starting game. A save must replay exactly: loading it and running on must give what the uninterrupted game would have given.

## Seed tree

All seeds come from one tree (`Engine/Random/SeedTree.cs`, SplitMix64):

```
SeedTree.Root(MasterSeed)
├── "global", 0                        → global manager node
│   └── "generation", 0 / "runtime", 0 → its streams
├── "system", <blueprint or generated seed> → system node
│   ├── "generation", 0                → generation stream (bodies, minerals)
│   ├── "runtime", 0                   → stream used by processors once the system is built
│   └── "mineral-layer-mass", <dry mass bits> → "sma", … → "ecc", … → "mineral-layer", <layer>
├── "system-ordinal", <n>              → system with seed -1 (Sol / hand-built), keyed by creation order
└── "star" / "link-target" / "tree-order" / "parent" / "link" / "anchor" / ... → GalaxyGraph and LazyGalaxy (see the galaxy design below)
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
- Transfers between systems (`ShipJumpAction`, `JumpOrder`, `FleetOrder`) go through `Game.Transfers` (`PendingTransfers`). From the start of `MasterTimePulse.AdvanceOneStep` until the queue is applied, every transfer is queued: one asked for while a system processes (`Current != null`, threaded or not), and one from another thread (a UI or API command while the clock runs). Anything that touches the destination side goes in the same callback (a jumping ship's warp removal, position and parent gate, and the jump order finishing), so no system thread writes into another system's manager. The queue is applied on the main thread after every system has run, before `ThrowIfDuplicateIds` and before the clock moves on, in ascending entity id. The sort is stable, so one entity's transfers keep the order they were asked in. A jumping ship therefore arrives at the end of the step in both modes (single-threaded it used to arrive mid-step, before or after the destination system ran depending on system order), and nothing stays queued into a save. A step that faults or is cancelled still applies its queue (in a `finally`): the orders that asked have already moved on (a jump marks itself running), so dropping the queue would strand them. Each queued transfer ends one of three ways: dropped, when its order no longer wants it (a jump cancelled or replaced while it waited: the action is no longer in the entity's queue); applied, callback run; or failed, when the entity was removed later in the step, the transfer threw, or the callback threw. A failure fails the order (`Status` Failed, which is saved), so it never stays Running; a throw still faults the step, after the rest of the queue has applied. After the step, each moved ship or fleet gets an action queue interrupt at its new system's current time (`ShipJumpAction.WakeActionQueue`), so the finished jump is settled and its agent woken at the arrival instant, first thing in the next step, not at the queue's next hotloop pass. It is an interrupt rather than a `ProcessEntity` call at the end of the step because a follow-on that moved the ship straight back would transfer it into a manager that still holds it tagged for removal (the next step removes those first). Jumps (`ShipJumpAction`) block the movement lane, so a later movement line waits for the transit, and the fleet `JumpOrder` finishes only when its own entity has followed the ships. Between steps (paused commands, setup, tests) a transfer applies at once, under the queue's lock. `InterSystemJumpProcessor` already runs on the main thread and calls `EntityManager.Transfer` directly. Tests: `CrossSystemTransferTests`.
- Manager ids come from the seeds (`EntityManager.DerivedManagerId`, salted on collision).
- `ReplayDeterminismTests.ThreadedRun_EqualsSingleThreadedRun` runs 45 days with every system woken (ten in the EarlyTech scenario) both ways and requires ids, streams, positions, populations and minerals to match. It also requires at least two systems to have created entities, each new id in that system's block.

## Known limits

- Faction funds under threading. Systems that run in parallel pay into and trade with the same factions and markets. `Ledger` writers and readers all take the lock and list methods return snapshots (before, a reader on the API thread could throw "Collection was modified", and a decimal funds read could tear). What one system can afford or buy still depends on what another system did earlier in the same step, so funds differ between threaded runs. The threaded test reports funds and does not assert them. A real fix is to queue cross-system effects per system during the step and apply them on the main thread in system order afterwards.
- Moving an entity back into a manager that still holds it tagged for removal throws a duplicate id (`EntityManager.Transfer` re-adds it before `RemoveTaggedEntitys` ran). A system removes tagged entities at the start of its next step, so this needs a round trip before that (two transfers between steps, or a return into a system in stasis). It pre-dates the transfer queue.
- Orders handed in from another thread while the clock runs. `OrderHandler.HandleOrder` runs an instant order (and the first pass of a queued one) on the caller's thread, so it can touch entities a system thread is processing. Cross-system transfers from it are queued (above), but the rest is not: for example `FleetOrder.AssignShip`'s `navyDB.AddChild(ship)` updates the fleet tree and the ship's `FleetDB` at once, and the ship can be in another system. This pre-dates the seed-tree work; a real fix is to hand commands to the simulation thread between steps.
- A load while another game is still held in the process can collide with that game's ids; the duplicate guard throws instead of corrupting silently.
- Cargoable ids handed out while mods load depend on how many mods were loaded earlier in the process. They are never used as a seed or a sort key.
- The quickstart and the new-game screen share one seed: quickstart uses the screen's current value (typed or rerolled). Reroll draws from the OS, which is the player's choice, not simulation randomness.

## What is not seeded on purpose

- Password salt (`Player.GenerateSalt`), identity GUIDs for designs, components, jobs, commands and sessions (`Guid.NewGuid`): they name things and nothing orders or decides by them.
- UI and cosmetics: portrait builder "Random", `SysBodyIcon` (seeded by entity id), command-refusal toast timing, feedback file names, profiling stopwatches.

## Lazy, save-scum-proof galaxy (built: phases 1 and 2)

Goal (Jon): the galaxy is generated lazily as it is explored, the same seed always gives the same galaxy, and reloading and scanning in a different order cannot change anything. Scanning A then B gives the same links as B then A.

Before this, `GameSetup` built every system up front, `JPFactory.GenerateJumpPoints` drew each system's jump-point count and positions from its generation stream, and `JPFactory.LinkAllJumpPoints` paired all unlinked points at once from one "jump-links" stream. That pairing depended on the whole set of systems, so it could not be lazy. All three are gone (see Phase 2 below).

Revised 5 Dec 2026 (Jon): links do not have to go to near neighbours, and systems may not need positions at all. The earlier sector / neighbour-radius proposal is dropped. The galaxy is now a positionless graph: `GameEngine/Galaxy/GalaxyGraph.cs` (tests `GalaxyGraphTests`). `GameEngine/Galaxy/LazyGalaxy.cs` puts it into the game (tests `LazyGalaxyTests`).

### The graph

Revised 5 Dec 2026 with Jon's answers: a star's link count is somewhat random between a min and a max, weighted to an average; the tree order is shuffled so low ids are not hubs; galaxy size is capped at 1000; shape and cosmetic positions stay; Sol is a (blueprinted) starting system; MinLinks defaults to 1 because Jon wants some dead ends.

```
SeedTree.Root(MasterSeed)
├── "star", i                → system seed of procedural star i (0..N-1)
│   ├── "jump-point", other  → seed of the jump point in star i leading to `other`
│   │   └── "anomaly", 0     → which grav anomaly's survey reveals that jump point
│   └── "position", 0        → cosmetic position (display only)
├── "star-name", i           → name stream of star i's system
├── "link-target", i         → star i's target link count k_i
├── "tree-order", 0          → shuffle of the stars for the spanning tree
├── "parent", i              → stream star i picks its tree parent from
├── "link", i                → stream star i picks its extra partners from
├── "anchor", name:attempt   → attach-star roll for an anchored system
│   └── "anchor-link", star  → rank of the attach star's neighbours for extra anchor links
├── "anchored-system", name  → jump-point node for an anchored system
└── "random-start", 0        → order stars are tried in for a "random" starting system
```

1. **Stars.** N procedural stars, ids 0..N-1. N is the galaxy size (`MaxSystems`, capped at `GalaxyGraphSettings.MaxStarCount` = 1000) minus the pre-made systems, at least 1. Star i's system seed is `Derive(root, "star", i)`. A star has no position in the rules.
2. **Whole graph up front, systems lazy.** The graph is only ints, so it is worked out in full when the game is made (and again on load), in O(N · average links): about 2 ms at 1000 stars, 20 ms at 10,000. It is a pure function of the seed and the settings, so it cannot depend on which star is asked about first. The star systems are what stays lazy. (Phase 1 hashed every pair per star; the per-star targets below need a sequential pass, and at 1000 stars a full pass is cheaper than the old per-star scan anyway.)
3. **Target link count.** Each star draws `k_i = MinLinks + Binomial(MaxLinks - MinLinks, (AverageLinks - MinLinks) / (MaxLinks - MinLinks))` from `"link-target", i`. Its mean is exactly `AverageLinks` and it peaks near it. AverageLinks is a third setting, not the midpoint, so "1 to 6, mostly 2-3" is possible.
4. **Reachability: a shuffled, capped spanning tree.** Stars join the tree in a seed-derived shuffled order, so no id is favoured and the tree root (`TreeRoot`) moves with the seed. Each joining star links to one star that joined earlier, picked from its `"parent"` stream: first among stars still under their own target (16 tries), then under MaxLinks (16 tries), and as a last resort the earlier star with the fewest links. Every star reaches the tree root, so the galaxy is connected whatever the settings. The tree links count towards a star's links.
5. **Topping up.** In id order, each star still under its target picks partners from its `"link"` stream: first among stars under their own target, then under MaxLinks, then anyone, then (tiny galaxies) by id. A link is two-way, so the partner counts it. Result: **every star has at least its own target, so at least MinLinks**. A star goes above its own target only when someone else picked it, or in the fallbacks, and above MaxLinks only in the last-resort fallbacks (never seen at the defaults). This is a sequential version of Jon's suggestion (each star picks k_i partners, and a link exists if either end picked it): picking only partners with room is what keeps the counts close to the target and under the max.
6. **Jump points equal links.** One jump point at each end of each link, positioned from `Derive(systemNode, "jump-point", other)`. Links are two-way and hidden until surveyed.
7. **Cosmetic position.** A position per star in the chosen `GalaxyShape` (Disc, Ring, Spiral, Elliptical), from `"position", 0`. Display only; nothing in the rules reads it, and no map draws it yet.
8. **Anchored systems** (Sol, blueprint systems, starting systems) get negative ids (-1, -2, ... in sorted-name order). Each one's attach star is `Derive(root, "anchor", name + ":" + attempt) mod N`. Extra links go to the attach star's neighbours, ranked by `"anchor-link"`. Anchored systems only add links. Those links come on top of MaxLinks (an attach star can go one over).
10. **Blueprint jump override.** A system blueprint may set `JumpsFrom` (another anchored system's UniqueID) and `Jumps`. It then skips the normal placement and the start band: `Jumps: 1` links the two anchored systems directly (each lists the other in `AnchorLinks`); `Jumps: n > 1` attaches with one link to a procedural star exactly n-1 jumps from the reference over the whole graph, picked by `Derive(root, "anchor", name+":0")` among those stars in id order. Overrides are placed after all normal anchors, in sorted name order, each once its reference is placed; a missing reference or a loop throws. Ids stay the sorted index. Override anchors are leaves, so they never shorten any other path. GameSetup only passes the override when the referenced system is enabled. Alpha Centauri is `JumpsFrom: system-sol, Jumps: 1`. The fields are saved in each `AnchorRecord` (null in older saves, meaning no override), so GeneratorVersion stays 2: the same seed, settings and anchor inputs still give the same galaxy.

9. **Starting-system band.** Starting systems must be `MinStartSeparationJumps`..`MaxStartSeparationJumps` jumps from every starting system already placed (defaults 2-6; starts may cluster on one side of the galaxy, which is fine). Sol is one: in a new game the player's starting system (the scenario's `System`, e.g. `system-sol`) is anchored as a starting system with `StartingSystemLinks` links; the other pre-made systems (Alpha Centauri) are plain anchored systems with one link and no band. A candidate outside the band rehashes with attempt 1, 2, ...; names are placed in sorted order. If no attempt fits within `MaxAnchorAttempts`, game creation fails with a message naming the system and the band. Note: all starting systems must be within the band of *each other*, and a sparse galaxy has a long diameter, so many starting systems with a small max can fail: 8 starting systems in 10,000 stars needed a max of 16, while 9 in 1000 fit in 3-8 after up to 17 rehashes.
10. **`GalaxyGraph.GeneratorVersion`** is 2 (the per-star targets changed every link). A save stores it; see Saves.

### Measured (box, 5 Dec 2026)

Defaults (links 1-6, average 2.5), 1000 stars:

| seed | degree histogram (links: stars) | mean | max | dead ends | above own target | above MaxLinks |
|---|---|---|---|---|---|---|
| 1 | 1:155 2:359 3:318 4:134 5:31 6:3 | 2.54 | 6 | 15.5% | 47 | 0 |
| 12345678 | 1:174 2:358 3:306 4:138 5:20 6:4 | 2.48 | 6 | 17.4% | 45 | 0 |

The dead-end share is close to the share of stars whose target is 1 (0.7^5 ≈ 17% at these settings). Raising AverageLinks or MinLinks lowers it. Whole graph plus 9 starting systems: about 2 ms at 1000 stars (after JIT), about 20 ms at 10,000.

### Decided

- Galaxy size: a game setting, capped at 1000 for now. Galaxy shape: a game setting, cosmetic only.
- Links per star: MinLinks, MaxLinks and AverageLinks game settings; somewhat random per star. MinLinks 1 (dead ends allowed) is the default.
- Every star must be reachable: guaranteed by the spanning tree. Its order is shuffled so low ids are not hubs.
- Links do not have to go to near neighbours; systems have no position in the rules.
- Links are hidden until surveyed, and two-way for now; one-way links may come later.
- There is one jump point at each end of each link.
- Sol is a starting system (a blueprinted one) and respects the start band against other starting systems.
- Anchored systems are tacked on with extra links; starting systems sit inside a min/max jump band, which is a game setting.

### Phase 2: in the game (built)

- **New game.** `GameSetup.Create` makes a `LazyGalaxy` from the game seed and `NewGameOptions.Galaxy` (null = defaults), anchors the enabled pre-made systems (the player's starting system as a starting system), builds those and nothing else, and attaches each one (`LazyGalaxy.Attach`). A `"random"` starting system builds procedural stars in a seed-derived order until one has a terrestrial planet. Quickstart, the new-game screen and `NewFromScenario` (EarlyTech, WarpTech) all go through this.
- **Jump points.** `JPFactory.CreateGraphJumpPoint` makes one jump point per graph link, positioned from its own seed. `JumpPointDB.TargetStarId` is the far end's graph id. A point whose far system is not built is a stub (`IsStub`: no `DestinationId`). `Attach` links every point whose far end is built, both ways; the rest are linked when their target is built. **Retired:** `JPFactory.GenerateJumpPoints`, `GetNumJPForSystem`, `CreateJumpPoint` (callers were `StarSystemFactory.CreateSystem`, `LoadFromBlueprint` and the two hand-built test Sols) and `JPFactory.LinkAllJumpPoints` (caller: `Game.PostNewGameInitialization`). A system built outside a galaxy (tests that call `CreateSystem` or `LoadFromBlueprint` directly) now has no jump points.
- **Surveys.** Each jump point belongs to one grav anomaly of its system, picked from `"anomaly"` under its seed (anomalies in name order). Completing an anomaly's survey reveals exactly its jump points (`JPSurveyProcessor.RevealAssignedJumpPoints`), so surveying A then B finds what B then A finds. This replaces the old chance roll (which drew from the system's runtime stream and always revealed the *first* undiscovered point) for lazy-galaxy systems; systems from older saves keep the roll. Once a faction has found every jump point in a system, its remaining anomalies are hidden from that faction, as before. Revealing a stub asks for its target to be built (so the galaxy still grows in survey order), but finding a point does not reveal the system beyond: the faction's first ship through does (`JumpPointReveal.Transited`, from the jump's arrival). After the build the waiting reveal shows the far side only to a faction that already knows that system. See [unexplored-star-label](../plans/unexplored-star-label.md).
- **Lazy builds.** A jump into a stub (`ShipJumpAction`) or a survey reveal of one calls `LazyGalaxy.RequestBuild` (thread-safe). `MasterTimePulse.AdvanceOneStep` runs `RunPendingBuilds` on the main thread at the start of every step, before id blocks are topped up and before any system runs: targets in ascending graph-id order, then the waiting reveals sorted by faction and jump point. Builds take ids from the game counter (never a system's block or stream). The jumping ship waits at the gate for that one step, then goes through. A procedural system's name is drawn from `"star-name", i` and its generation seed is `SeedTree.ToInt(SystemSeed(i))`, which feeds the usual `"system", <seed>` manager node.
- **Saves.** `Game.Galaxy` saves the generator version, the galaxy settings, the anchored systems (name, starting or not, links, accepted attempt), which graph ids are built (and their system ids), and pending builds and reveals. Each stub's target is saved on its `JumpPointDB`. The graph is recomputed from the seed on load. A different generator version, or anchored systems that would land differently, give an `UnsupportedSaveException` with a plain message (the load dialog shows it). A save from before the lazy galaxy has no `Galaxy`: every system is built and its jump points already paired, and it loads as before.
- **New-game screen.** A GALAXY section next to the seed: galaxy size (systems, defaults to the scenario's, up to 1000), shape, fewest/most/average jump points per system, starting systems at least/at most N jumps apart, and jump points from a starting system. Quickstart uses the screen's values, like the seed. The client mirrors the engine settings in `NewGameGalaxyOptions` (it does not reference the engine); a test checks the defaults and shape names match.
- **Pathfinding.** Both `PathfindingManager.GetPathfindingGraph` overloads skip stubs (`IsStub`): an unbuilt system is never a hop. A stub stays reachable as a destination (`JumpRoute` adds `JPNode(stub, stub)`), and jumping it is what builds the far side. True topology, if SM or non-faction code needs it, comes from `LazyGalaxy.Graph`. See [lazy-galaxy-pathfinding](../plans/lazy-galaxy-pathfinding.md). Test: `PathfindingStubTests`.
- **Tests** (`LazyGalaxyTests`): only anchored systems built at start and every jump point matches the graph; surveying A then B equals B then A from the same save; jumping through a stub builds and links the target and the ship arrives; save/load with stubs and pending builds continues exactly; another generator version gives a clean error; threaded equals single-threaded with a build requested from inside a step; a random start; the new-game galaxy settings reach the graph.

### Not wired yet

- The Galaxy Browser's Map tab (2026-12-31, **not played**) draws the faction's known systems at their cosmetic positions (`SystemSnapshot.GalaxyX/Y`, copied onto `SystemSummary`). An anchored system has no position of its own and sits at the mean of its procedural neighbours. The SM view is still a list.
- NPC factions only start in the scenario's systems. Additional starting systems (a second player, an NPC elsewhere) would be more starting anchors, and nothing creates them yet.

### Still open

- Defaults: AverageLinks 2.5 gives about 16% dead ends. Is that the amount Jon wants?
- Should the start band count from anchored attach stars only (as now), and should Alpha Centauri also keep a distance from Sol?
- What the grav-anomaly survey should reveal: one anomaly per jump point (now), or keep some chance element in a seeded form.
