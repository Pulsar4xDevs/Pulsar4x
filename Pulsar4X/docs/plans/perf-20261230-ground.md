# Ground combat performance, 30 Dec 2026

We measured a large ground battle and its playback in Release and sped up the parts that cost most. Battles come out exactly as before.

## How we measured

- A clash of 120 groups (60 a side, the most a side may have) over 48 beats, on the test field and on a generated battlefield of 120 x 80 cells.
- A battle of up to three such clashes, four generated battlefields, and the playback frames, motions and log of the large clash.
- 2D and 3D playback of a 120-group clash in a copy of `hostileNehborRedCaptured.sav`, drawn headless.
- We ran before and after in turn on a busy machine. Times are noisy, so we also give the memory each allocates.

## Hot spots

1. Finding ways round water (`GroundPaths`) was about a quarter of a large clash on generated ground.
2. Making a battlefield: noise, repeated sorting and LINQ over every cell.
3. Building the whole grid of open cells for each group placed in a battle.
4. Playback frames copied a group's state on every event.
5. The 3D view spends its time making and filling triangles. The 2D view's cost is mostly the software renderer of the headless test.
6. NPC ground AI (about 1 ms a pass) and land routes (about 1 ms for six) were small.

## What we changed

| Change | Measure | Before | After | Memory before | Memory after |
| --- | --- | --- | --- | --- | --- |
| Ways round water reuse buffers, use a plain heap and keep each unit's speed on each cell | Large clash on generated ground | 169–199 ms CPU | 191 ms CPU (noisy) | 73 MB | 38 MB |
| Battlefields made with less repeated noise and sorting | Four battlefields | 191 ms CPU | 146 ms CPU | 52 MB | 14 MB |
| Nearest open cell without the whole grid | Battle | 567 ms CPU | 557 ms CPU | 89 MB | 85 MB |
| Playback frames built once a beat | Playback frames, motions and log | 24 ms CPU | 15–21 ms CPU | 22 MB | 9 MB |

Overall, with the Simple damage engine's tables:

| Measure | Before (CPU) | After (CPU) | Memory before | Memory after |
| --- | --- | --- | --- | --- |
| Large clash, test field | 139–183 ms | 128–245 ms | 20 MB | 21 MB |
| Large clash, generated ground | 170–199 ms | 169–211 ms | 73 MB | 38 MB |
| Battle of three clashes | 683–704 ms | 510–600 ms | 240 MB | 85 MB |
| Four battlefields | 195–211 ms | 147–165 ms | 53 MB | 14 MB |
| Playback frames, motions and log | 24–45 ms | 15–21 ms | 22 MB | 9 MB |

## Same results

We hashed the full reports, every playback frame, the motions and the log of 32 seeded clashes (8 seeds, 4 kinds), three battles before each clash and at their end, 12 battlefields, 12 land routes, 20 ways round water, the armies and battles of the save after three days, and the 2D and 3D pictures. All 107 checksums were the same before and after, with both damage engines.

## Left out

- Sampling duel tables with DamageSim3D takes most of the first clash of a game. It is inside the damage engine.
- The 3D view is already tuned. Building groups' triangles on several cores, or drawing on the GPU, would be a larger rewrite.
- `ClashLog.Lines` builds the playback frames again after the projector has. Sharing them needs a change in `GroundCombatProjector`.
- We tried trimming movement trails at once and small 3D and map painting changes, and dropped them as they showed no clear gain.
