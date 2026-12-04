# Determinism and random numbers

Status: reference note (5 Dec 2026). The same game seed must give the same galaxy and the same starting game.

## Rules

- Gameplay and generation randomness comes from a seeded `Random`: `game.RNG` (the global manager's stream, seeded from `MasterSeed`) or a system's `StarSystem.RNG` (seeded from a draw on the global stream). Never `new Random()`, `Random.Shared`, `RandomNumberGenerator`, `Guid.NewGuid` or the clock for a decision. `DeterministicGenerationTests.Engine_HasNoUnseededRandomnessOutsideTheKnownCosmeticSites` scans `GameEngine/` for the first four and fails on a new use.
- Code that runs inside a system's processors (which can run on several threads when `EnableMultiThreading` is on) draws from that system's own RNG, not `game.RNG`, so threads never share a stream.
- A sub-stream keyed off something stable (a seed and a name, never an entity id or a session-dependent counter) is fine: see `MineralDepositFactory.LayerRng`. Use `MineralDepositFactory.StableHash` for strings, never `string.GetHashCode`.
- A new game starts entity ids at 0 (`GameSetup.Create`), and manager (system) ids come from the seeds (`EntityManager.DerivedManagerId`), so the same seed gives the same ids and the same system order.
- The new-game screen and quickstart start on `NewGameRequests.DefaultMasterSeed` (12345678, equal to `GameSettings.DefaultMasterSeed`). Reroll picks a random seed from the OS, which is the player's choice and not simulation randomness.

## What is not seeded on purpose

- Password salt (`Player.GenerateSalt`), identity GUIDs for designs, components, jobs, commands and sessions (`Guid.NewGuid`): they name things and nothing orders or decides by them.
- UI and cosmetics: portrait builder "Random", `SysBodyIcon` (seeded by entity id), command-refusal toast timing, feedback file names, profiling stopwatches.

## Known limits

- A save stores each manager's seed but not how far its stream had advanced. After a load the stream restarts from its seed, so rolls made after a load are not the rolls the uninterrupted game would have made. Deterministic from the load onwards.
- With `EnableMultiThreading` on, the game-wide counters (`Game.GetEntityID`, `EntityIDGenerator`) are drawn from several threads in a different order each run, so ids are not reproducible. Single-threaded runs are.
- Cargoable ids (`Game.EntityIDCounter`: minerals, components, designs) are handed out as mods load, so they depend on how many mods were loaded earlier in the process. They are never used as a seed or a sort key in generation.
