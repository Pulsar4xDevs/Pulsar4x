# Lazy-galaxy stub jump points in the pathfinding graphs

Status: slice 1 done (option (a), approved by Kepler for this branch): both overloads skip stubs, test `PathfindingStubTests`. Slices 2 and 3 not started. Backlog item 4.

From [determinism](../design/determinism.md), "Not wired yet": the whole-universe `PathfindingManager.GetPathfindingGraph()` treats a stub like an unlinked point, and the faction route finder only uses known links. Scope: decide how a stub should appear in the graphs **without building a system or changing game state**.

## Today

Types (`GameEngine/Movement/Pathfinding/`): `Graph` holds a `NodeList` (a `Hashtable` keyed by `Node.Key`). `JPNode(jp1, jp2)` pairs a point with its far side, key `"<lowId> - <highId>"`. `Graph.AddNode` calls `IsNeighbor` against every node already in the graph (O(n) per add, O(n²) per graph); `JPNode.IsNeighbor` links two nodes that have an entity in the same system, cost = `PositionDB.GetDistanceTo_m` (metres). A jump itself costs 0. It calls `GetDataBlob<PositionDB>()` on all four entities *before* its null check, and `GetDataBlob` throws `KeyNotFoundException` when the blob is missing (null `Manager` gives a `NullReferenceException`), so the null check never runs.

A stub is a `JumpPointDB` with `TargetStarId` set and `DestinationId == 0` (`IsStub => DestinationId <= 0 && TargetStarId != null`). `JPFactory.CreateGraphJumpPoint` makes it with a `PositionDB` and no destination.

**Whole-universe `GetPathfindingGraph()`.** For every point in every built system: `starSystem.GetGlobalEntityById(DestinationId)`. For a stub that is `GetGlobalEntityById(0)`. It does not throw and does not skip. It returns entity id 0 if one exists anywhere (the id counter starts at 0, so in a fresh process it usually does), otherwise `Entity.InvalidEntity` (id -1, `Manager` null). Either way a `JPNode(stub, thatEntity)` is added. The next `AddNode` then calls `IsNeighbor`, which reads `PositionDB` from that entity and throws (NRE for `InvalidEntity`, `KeyNotFoundException` for an entity 0 with no position). If entity 0 has a `PositionDB`, it makes a false edge instead. So any lazy galaxy game with a stub (all of them) makes this overload throw. Confirmed with a throwaway probe (not committed): the EarlyTech scenario, seed 503, has 2 stubs and no entity 0, and `GetPathfindingGraph()` throws `NullReferenceException`; the faction overload for the player faction does not throw.
Callers: only `GetPath(Entity source, Entity destination, out cost)`, when `source.FactionOwnerID < 0`. That `GetPath` overload has **no callers** in the engine, the client, the API or the tests (Grep). `PathfindingTests` uses only `GetPath(Node, Node, Graph, ...)`, with `new PathfindingManager(null)`. So today the whole-universe graph is dead code.

**Faction `GetPathfindingGraph(faction, alsoSystemId)`.** It uses `FactionInfoDB.KnownSystems` (plus the ship's own system) and `KnownJumpPoints`. A surveyed stub is in `KnownJumpPoints` (`JumpPointReveal.Grant` → `RememberJumpPoint`). It then goes to `faction.Manager.TryGetGlobalEntityById(0, ...)`: when there is no entity 0 the stub is skipped; when entity 0 exists without a `PositionDB` it is also skipped. When entity 0 has a `PositionDB` it is **not** skipped: you get a false node. That is unlikely but not ruled out. The safe behaviour today is luck, not a check.
Callers, all through `GameEngine/Logistics/JumpRoute.cs` (`TryConnect`, which builds a new `PathfindingManager` per call):
- `TryTravelHours`, used by `TravelTime` and `TradePlan`.
- `CanReach`, used by `FleetBootstrapPlan`, `MoveGoodsPlan`, `DeliverShipmentPlan`, `TradePlan` and `FreighterPlan` as a candidate filter.
- `TryConnect`, used directly by `FreighterPlan`.
- `LegToward`, used by `MoveGoodsPlan` and `MarketRun`: it pops the source, takes the next `JPNode`, flies to that gate and issues `ShipJumpAction`.

These run inside `AgentProcessor` (an `IInstanceProcessor`), so with `EnableMultiThreading` they run on system threads (`MasterTimePulse`, `Parallel.ForEach` over `ProcessSystem`).

What already works: routing **to a stub point itself**. `TryConnect(ship, ship, stubEntity)` adds `JPNode(stub, stub)`, which `IsNeighbor` links in its own system. A ship can already be sent to a known stub by entity. Jumping into it is what calls `LazyGalaxy.RequestBuild` (`ShipJumpAction.Execute` in `JumpPoints/JumpOrder.cs`). That is the correct place for a build (a real jump), and it is not part of pathfinding.

## Representation options

(a) **Leave stubs out** (an explicit `IsStub` skip in both overloads). Cost nil. Deterministic. No leak. A stub is still reachable as a destination entity, as above. Loses only "routes through unexplored space", which no caller wants.

(b) **Virtual "unbuilt star" node** keyed `"star:<TargetStarId>"` (a plain `Node`). Add the stub as `JPNode(stub, stub)` so it links in its system, plus an explicit edge stub → star node. `JPNode.IsNeighbor` returns false for a non-`JPNode`, so `AddNode` never wires it; the edge must be added with `AddDirectedEdge`/`AddUndirectedEdge`. Cost of crossing the unknown system: there is no data without building. The far point's position needs the system's star (`CreateGraphJumpPoint` reads the spectral type). Choices: 0 (makes ties, see Determinism), a constant (e.g. a typical jump-point radius), or cosmetic distance. **Cosmetic distance is ruled out**: `GalaxyGraph.CosmeticPosition` is "display only: nothing in the rules may use it". Reads only `JumpPointDB` and the stub's own position. Deterministic if ties are broken by key. Leaks nothing beyond "this known point leads somewhere unexplored" (no star identity, if the key is not shown to players). `LegToward` would need to stop at a non-`JPNode` (it already fails "no path" there, which is safe).

(c) **Virtual node per unbuilt star with its graph links** (`GalaxyGraph.LinksOf`), giving multi-hop paths through unbuilt space from `LazyGalaxy.Graph` only, with `IsBuilt` to choose real or virtual. Never builds. Deterministic (the graph is a pure function of seed and settings). Up to 1000 extra nodes plus edges, with unknown costs on every hop. It **leaks the whole hidden topology** to whoever uses it, so it is not usable for any faction. For galaxy-wide topology, `GalaxyGraph.JumpsBetween` (a bounded BFS on ints) already answers hop counts more cheaply, without entities.

## Faction route finder

- A faction may see only stub points in its own `KnownJumpPoints` (discovered, i.e. surveyed or sold as intel). It never sees a star it has not revealed, and never the stub's `TargetStarId`.
- An unexplored star is **never an intermediate hop**: a freighter or market run must not plan a leg into unknown space. It may be a **destination only for an explore intent**, and that already works by targeting the stub entity.
- `JumpRoute.TryConnect` / `CanReach` / `TryTravelHours` / `LegToward`: no change in behaviour. Stubs stay out of the faction graph, now by an explicit `IsStub` skip instead of the entity-0 lookup. `CanReach` for a place in an unbuilt system cannot come up, because nothing there has an entity.
- In practice a surveyed stub lives for one step: the reveal queues the build, and `RunPendingBuilds` links it at the next step start (see [unexplored-star-label](unexplored-star-label.md), "How long a surveyed stub stays a stub"). So a faction meets a real stub mainly when an intel sale or a pre-lazy path leaves one known but unlinked. That is one more reason not to build machinery for it.

## Open question: should the whole-universe graph see unrevealed links?

- Who uses it: nobody today (only the uncalled `GetPath(Entity, Entity)` branch for neutral sources). Not SM, not tests, not the API.
- For: an SM or debug view, or a future non-faction planner (monsters, neutral traders), could want true topology. Save-scum-proof: `LazyGalaxy.Graph` is from the seed and does not change with build order, so (c) would give the same answer whatever was built.
- Against: it leaks hidden links if a faction planner (NPC AI) ever calls it, which is a cheat in single player and a spoiler in multiplayer. It needs virtual nodes, unknown costs and tie-breaking. And `GalaxyGraph` already serves topology questions (`LinksOf`, `JumpsBetween`) without touching entities.
- **Recommendation: no.** The whole-universe entity graph should contain only built, linked points (stubs skipped, option a). Anything that needs the true galaxy topology asks `LazyGalaxy.Graph` directly, and only from SM or non-faction code.

## Guarantees and tests

- **No builds from pathfinding.** Pathfinding reads only `JumpPointDB`, `PositionDB`, `FactionInfoDB` and, if (b) or (c) ever lands, `LazyGalaxy.Graph` / `IsBuilt`. Never `SystemFor` (harmless, but no reason), never `RequestBuild`, `RequestReveal` or `Build`. Test (`Pulsar4X.Tests`, lazy galaxy setup as in `LazyGalaxyTests`): survey a stub's anomaly, then before `RunPendingBuilds` record `BuiltIds`, `PendingBuildIds`, `EntityIDGenerator.NextId` and `LazyGalaxyTests.Fingerprint`. Call both `GetPathfindingGraph` overloads and `JumpRoute.CanReach` / `TryConnect` from a ship to the stub and to a far colony, then assert all four are unchanged and nothing threw.
- **Whole-universe overload does not throw** with stubs present (today it throws, see above; the test fails before the fix and passes after).
- **Determinism.** `GetMin` picks with `<=` over `Hashtable` order, which follows `string.GetHashCode`, randomised per process in .NET. Equal-cost ties can therefore choose different paths in different runs. That is rare with metre costs, but common with the zero-cost edges of (b). Any virtual-node option needs a tie-break by `Key` (ordinal) in `GetMin`. Not needed for (a).
- **Threads.** The faction graph is built on system threads. `LazyGalaxy.IsBuilt` locks, and `GalaxyGraph` is read-only after construction (as far as I saw: `LinksOf` returns stored lists or fresh ones). Builds only happen on the main thread between steps, so the built set does not change mid-step. No new cross-thread writes.
- **Performance.** The existing cost is O(n²) per `AddNode` loop plus O(n²) Dijkstra, rebuilt on every `TryConnect` call, and every plan's `CanReach` calls it. At 1000 stars (about 2500 points when all built) that is heavy, but it is outside this item. (a) removes nodes; (c) would add up to 1000.

## Files a later implementation would touch

- `GameEngine/Movement/Pathfinding/PathfindingManager.cs`: an `IsStub` skip in both overloads; for (b), a `GetMin` tie-break. **Movement/ is Kepler's area: needs Kepler's agreement before any edit.**
- `Graph.cs` / `Node.cs` (also Movement/, Kepler): only for (b)/(c). Possibly the dead null check in `JPNode.IsNeighbor` (use `TryGetDataBlob`), and only if Kepler agrees.
- `GameEngine/Logistics/JumpRoute.cs`: no change for (a).
- A new test file in `Pulsar4X.Tests` (`git add`).
- `docs/design/determinism.md` "Not wired yet": update the pathfinding line.

## Slices

1. A test that both overloads build without throwing and without stub nodes in a lazy galaxy (fails today for the whole-universe one). Then the `IsStub` skip in both overloads, and the kept no-build/no-throw test above. Small, and needs Kepler's OK.
2. Only if an explore planner (NPC survey/explore AI) needs it: an explore query, "nearest known stub reachable by known links", returning the stub entity. That is built on the existing faction graph plus `JPNode(stub, stub)` destinations. No virtual nodes.
3. Only if SM wants it: an SM/debug view of true topology straight from `LazyGalaxy.Graph`, not from the entity graph.

## Decisions made

- No pathfinding path may build, reveal or request anything. The jump order stays the only build trigger from movement.
- Cosmetic positions never feed costs.
- Faction graphs never include unrevealed stars. Stubs are destinations (by entity), never intermediate hops.

## Open questions for Jon

1. "Agree that the whole-universe entity graph should never see unrevealed links (stubs skipped), and that true topology, when needed, comes from `LazyGalaxy.Graph` for SM/non-faction code only?"
2. "Is an 'explore the nearest known unexplored jump point' query wanted for NPC planners now (slice 2), or later?"
3. "The whole-universe `GetPath(Entity, Entity)` has no callers. Keep it (fixed), or let Kepler remove it?"

## Recommendation

Option (a): skip stubs explicitly in both `GetPathfindingGraph` overloads (this fixes a confirmed crash in the whole-universe one and a latent false node in the faction one). Keep stubs reachable only as explicit destinations. Answer the open question "no". Do slice 1 after Kepler agrees to the `PathfindingManager.cs` edit, and leave (b)/(c) unbuilt until a planner actually needs routes into unexplored space.
