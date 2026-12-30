# Engine optimisation pass, 30 Dec 2026

We measured the engine in Release on the Warp Tech start (seed 12345), with the home system focused and a client subscribed to the game server, so snapshots are counted. We let 10 days pass first and then timed 30.

## Where the time goes

About two thirds of a game day is `SensorScan` (`PlanetScan.ScanBodies`), and orbits and move planning take much of the rest. Those are Kepler's. On the hostile neighbour save, `GroundBattleProcessor` and `GroundArmyProcessor` (Tweaker's) lead. In our own code the largest costs were datablob lookups, entity snapshots (above all the industry view), colony sites turning with their bodies, and solar generation.

## What we changed

| Change | Before | After |
|---|---|---|
| `SafeDictionary.TryGetValue` looks the key up once | 73.5 µs | 67.9 µs |
| The cargo string indexer and `FactionDataStore.GetName` use the id index | 13.2 KB per name batch | 0 B |
| The industry snapshot works out each input once | about 980 KB | about 845 KB |
| Solar light is gathered once for all panels at a place | 146 µs, 74 KB | 92 µs, 4 KB |
| A body's turn is worked out once for all its colonies | 13.5 µs | 9.2 µs |
| A datablob type's store is found without a lock | 71 µs | 44 µs |
| Whole game day, mean of two runs each | 377 ms CPU, 36.8 MB | 285 ms CPU, 33.8 MB |

The first rows are microbenchmarks of the changed code on the same start. The machine was shared, so single timings are noisy.

## Behaviour

We saved the game after the run with the old and the new engine. Apart from random GUIDs, timing counters and the SpaceMaster password salt, the saves were the same, and so were the colony snapshots from the hostile neighbour save.

## Left for later

- Merging repeated entity and fleet pushes within one step. This would change the event stream.
- Storing datablobs without a lock per lookup, a larger rewrite of the entity store.
- Indexing minerals and materials, and remembering each tech's research points. We tried both and saw no clear time gain.
- `SensorTools.AttenuatedForDistanceList` allocates on every call (Kepler's).
