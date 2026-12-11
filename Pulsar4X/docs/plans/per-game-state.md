# Per-game engine state (backlog 36)

Approved by Jon on 9 Dec 2026. Built on `progex/per-game-state-20261211`. Each `Game` now owns four things that used to be process-wide statics:

- the event bus (`EventManager`), as `Game.Events`;
- the message bus (`MessagePublisher`), as `Game.Messages`;
- the entity id counter and the cargoable id counter, together in `Game.Ids` (`IdCounters`, one lock).

Building or loading a game no longer clears anything another game uses. Proof: `PerGameStateTests`, plus `SmGalaxyPreviewTests.GeneratingInThisLoadContext_NoLongerShiftsTheLiveGamesIds`.

## Decisions

1. **Where each piece lives.** `Game.Events` and `Game.Messages` are created with the game and marked `[JsonIgnore]`. The buses have internal constructors. `MessagePublisher.Instance` is gone. `Game.Ids` holds both counters. The save keeps its fields (`NextEntityID`, `EntityIDCounterValue`), which now read and write `Game.Ids`, so the save format is unchanged. A load restores both counters into the loaded game only. A load that fails or is rejected leaves every other game's counters as they were. There is no shared counter left to put back.
2. **How static code finds its game.** `Game.Current` is checked in this order:
   1. the system being processed on this thread (`EntityManager.Current`);
   2. a scope opened with `game.EnterScope()`;
   3. the last game made or loaded on this thread (a weak reference);
   4. otherwise none.

   A path that must take an id calls `Game.RequireCurrent`, which throws when no game is current. It never falls back to a shared counter. Code that opens a scope:
   - `MasterTimePulse.AdvanceOneStep` (every step);
   - the `Game` constructor;
   - `Game.Load` (from `[OnDeserializing]` until rehydration ends);
   - `GameSetup.Create`;
   - `EngineGameServer.SubmitCommand`.
3. **Entities reach their game when they are added.** `Entity.Create()` inside a scope takes its id at once, as before. Outside any scope, the id is left open, and `EntityManager.AddEntity` takes it from the manager's game. Reading `Id` before the add takes it from `Game.Current`. So an entity made on a thread that has seen several games still gets an id from the game it joins.
4. **Mod data has its own counter.** Minerals and processed materials read by `ModLoader` take cargo ids from `ModDataStore.Ids` (a thread-static scope around `ApplyDataFiles`). A new game starts its cargo counter at the store's next value, so cargo ids keep counting up from the mod data, as they did with the single counter.
5. **Per-system id blocks are unchanged.** Blocks are reserved from the system's own game (`Game.Ids.ReserveEntityBlock` / `ReserveCargoBlock`). Threaded runs replay the same ids (`ReplayDeterminismTests`).
6. **Subscribers.** Each subscriber registers on its own game's bus:
   - the faction and SM logs: `IEventLog.Subscribe(EventManager)` remembers the bus, so `Unsubscribe()` leaves the right one;
   - research and mining processors: `game.Events` in `Init`;
   - sensor contacts: the faction's game bus, which they remember for `Unsubscribe`;
   - EngineGameServer.

   Publishers use `entity.Manager.Game` or the `Game` they already hold. `Rehydrate` clears only the loaded game's own buses.
7. **What is still static, and why.**
   - `EventManager.Instance` remains, marked `[Obsolete]`. It resolves to `Game.Current?.Events`; with no game current the event is dropped. It is kept only for Kepler's movement and orbit files, which this task did not edit. Their call sites are listed under question 1.
   - `AgentProcessor._agentReentry` is now `[ThreadStatic]`, because it guards one call stack and ids now repeat across games.
   - `GameSetup.ModsPath` and other settings-like statics are unchanged. They hold no game state.
8. **What this allows in the client (not done here).**
   - The start score can run while a game is loaded: building a game on a worker thread uses its own buses and counters.
   - The SM preview can load a copy of the save in the default load context instead of the isolated one.

   The client and host edits belong to Uxie (see the final report for this branch).

## Open questions

1. **Kepler's call sites.** These still publish through `EventManager.Instance`:
   - `Engine/OrbitMath.cs` (two);
   - `Movement/WarpMove/WarpMoveProcessor.cs` (`PublishWarpExited`);
   - `Orbits/OrbitDB.cs` (one);
   - `Orbits/OrbitProcessor.cs` (two).

   They work because they run inside a step or a system's processing. Switching them to `entity.Manager.Game.Events` would let `Instance` be deleted.
2. **Unscoped cargo ids.** The `ID` field initializers on `ComponentDesign`, `ShipDesign`, `ComponentInstance`, `OrdnanceDesign`, `SpeciesCargo`, `CargoableTypeDB`, `TeamObject` and others take their id when the object is constructed. Outside a scope that is the last game made or loaded on this thread. In the client this is the live game (it is made on the UI thread), which is correct. A thread that holds two games has to open `EnterScope()` before it builds a design. Should these draw lazily, like `Entity.Id`?
3. **Two games on one thread without scopes.** Test fixtures that build game A, then game B, then go back to A's setup code outside a step take cargo ids from B. Entity ids still go to A (decision 3). No current test does this. `PerGameStateTests` builds each game fully before the next.
