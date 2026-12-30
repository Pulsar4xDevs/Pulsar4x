# Ground combat performance, 30 Dec 2026

We measured a large ground battle and its playback in Release and sped up the parts that cost most. Battles come out exactly as before.

## How we measured

- A clash of 120 groups (60 a side, the most a side may have) over 48 beats, on the test field and on a generated battlefield of 120 x 80 cells.
- A battle of up to three such clashes, four generated battlefields, 20 ways round water, and the playback frames, motions and log of the large clash.
- 2D and 3D playback of a 120-group clash in a copy of `hostileNehborRedCaptured.sav`, drawn headless at 1000 x 700.
- We ran before and after in turn on a busy machine. Times are noisy, so we give wall time, CPU time and the memory each allocates.

## Hot spots

1. Finding ways round water (`GroundPaths`) was about a quarter of a large clash on generated ground.
2. Making a battlefield: noise, repeated sorting and LINQ over every cell.
3. Building the whole grid of open cells for each group placed in a battle.
4. Playback frames copied a group's state on every event.
5. The 3D view spends its time making and filling triangles. The 2D view's cost is mostly the software renderer of the headless test.
6. NPC ground AI (1 to 3 ms a pass) and land routes (about 1 ms for six) were small.

## What we changed

| Change | Measure | Before | After | Memory before | Memory after |
| --- | --- | --- | --- | --- | --- |
| Ways round water reuse buffers, use a plain heap and keep each unit's speed on each cell | Large clash on generated ground | 160 ms wall, 170 ms CPU | 140 ms wall, 191 ms CPU | 73 MB | 38 MB |
| The same | Battle of three clashes | 540 ms wall, 704 ms CPU | 400 ms wall, 589 ms CPU | 240 MB | 99 MB |
| Battlefields made with less repeated noise and sorting | Four battlefields | 192 ms wall, 191 ms CPU | 126 ms wall, 146 ms CPU | 52 MB | 14 MB |
| Nearest open cell without the whole grid | Battle of three clashes | 399 ms wall, 567 ms CPU | 383 ms wall, 557 ms CPU | 89 MB | 85 MB |
| Playback frames built once a beat | Playback frames, motions and log | 24 ms wall, 24 ms CPU | 15 ms wall, 15 ms CPU | 22 MB | 9 MB |
| 3D groups' faces worked out on several cores | 3D frame | 12–13 ms wall, 19–20 ms CPU | 9–12 ms wall, 21–22 ms CPU | 0.16 MB | 0.16 MB |
| The same | 3D frame while turning | 19 ms wall, 59–61 ms CPU | 14–16 ms wall, 56–57 ms CPU | 0.18 MB | 0.18 MB |
| The same | 3D battle window | 44–45 ms wall, 51–53 ms CPU | 40–42 ms wall, 52–53 ms CPU | 0.67 MB | 0.68 MB |

The nearest open cell saves a few MB a battle; its time is within the noise of these runs. The 3D change shortens frames by using more cores, not by doing less work.

## Overall

Two runs each in turn, with the Simple damage engine's tables:

| Measure | Before (wall) | After (wall) | Before (CPU) | After (CPU) | Memory before | Memory after |
| --- | --- | --- | --- | --- | --- | --- |
| Large clash, test field | 93–110 ms | 92–94 ms | 136–264 ms | 142–181 ms | 20–21 MB | 20–21 MB |
| Large clash, generated ground | 156–188 ms | 143–169 ms | 168–208 ms | 202–205 ms | 73 MB | 37 MB |
| Battle of three clashes | 478–481 ms | 379–434 ms | 651–694 ms | 527–592 ms | 240 MB | 85 MB |
| Four battlefields | 165–198 ms | 130–151 ms | 190–225 ms | 155–170 ms | 53 MB | 14 MB |
| 20 ways round water | 25 ms | 20 ms | 26–29 ms | 22–25 ms | 4.6 MB | 4.3 MB |
| Playback frames, motions and log | 24–25 ms | 15–16 ms | 24–26 ms | 15–16 ms | 22 MB | 9 MB |

One run each with DamageSim3D: the large clash on generated ground went from 137 to 126 ms wall (152 to 133 ms CPU, 72 to 36 MB), and its playback from 31 to 16 ms wall (38 to 17 ms CPU, 26 to 11 MB).

The clash view that the projector hands to the client allocates 32 MB instead of 77 MB.

## Same results

We hashed the full reports, every playback frame, the motions and the log of 32 seeded clashes (8 seeds, 4 kinds), three battles before each clash and at their end, 12 battlefields, 12 land routes, 20 ways round water, the armies and battles of the save after three days, and the 2D and 3D pictures. All 107 checksums were the same before and after, with both damage engines.

## Left out

- Sampling duel tables with DamageSim3D takes most of the first clash of a game. It is inside the damage engine.
- Drawing the 3D view on the GPU would be a larger rewrite.
- `ClashLog.Lines` works out the playback again after the projector has. Sharing it needs a change in `GroundCombatProjector`. Working out only who pursues saved 2 MB but no clear time.
- What is left of a clash is spread over firing, spotting, deciding and moving. Smoke between groups is worked out again every step because it changes.
- We tried trimming movement trails at once, remembering which groups are stuck, recounting members only when one is lost, plainer log text, a few more terrain savings and small 3D and map painting changes. We dropped them as they showed no clear gain.
