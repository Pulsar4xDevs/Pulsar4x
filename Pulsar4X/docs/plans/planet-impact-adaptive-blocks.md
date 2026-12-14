# Whole-planet impact on subdividable blocks

Branch `planet-impact` (from DamageBranch), built 2026-12-15. An experiment, not wired into the game.

Jon's question: when the doom asteroid of [doom-asteroid-sandsim.md](doom-asteroid-sandsim.md) (1.5e12 kg, 500 m radius,
17 km/s) hits the whole Earth, not a 1:500 slice of the site, how long does the collision take to resolve? The test is
"subdividable blocks": very big blocks for the planet that split into finer ones only where things happen, and merge back once
calm.

## Approach

Code: `GameEngine/DoomAsteroid/PlanetImpact/`.

| File | What it holds |
|---|---|
| `PlanetModel.cs` | Earth as layers: iron core, mantle, crust, sediment, 4 km ocean (the layers of `EarthImpactSlice`), plus the impactor's rock. Gravity and hydrostatic pressure tables. Exact ring-in-sphere volumes. |
| `AdaptiveBlocks.cs` | `Block`, `BlockGrid`: a quadtree of ring blocks. Split, merge, faces, whole-unit sharing (`ShareOut`). |
| `PlanetImpactSim.cs` | The solver, ejecta, settling, regrid, crater measure, ledger, `StateHash`. |
| `PlanetImpactPicture.cs` | Cross-section PNGs: blocks coloured by material, melt (orange) and vapour (white), with block outlines. |

**Axisymmetric.** The impact is vertical, so the planet is symmetric about the impact line. A 2D (r, z) grid of rings holds
the whole 3D planet; every block is a ring around the axis, and its volume and mass are those of the ring.

**Blocks.** Root (coarse) blocks are 400 km squares: 17 across r and 34 along z, 578 in all, holding the planet and about
430 km of space around it. A block splits into four, down to level 11 (400 km / 2^11 = 195 m). Neighbouring leaves stay
within one level of each other (a coarser neighbour splits first).

**Physics** (per step, explicit):

- HLLC finite-volume fluxes of mass, momentum and energy across every face between two leaves. A free-surface flux into empty
  blocks.
- Equation of state: linear elastic about the undisturbed pressure, no tension (a stretched block keeps only its thermal
  pressure), plus a Gruneisen-like thermal term.
- Gravity from the layered planet. The solver works relative to the undisturbed (reference) state: pressure less the
  reference pressure, gravity on the excess mass. So the undisturbed planet stays exactly still, which coarse blocks need.
- Rock strength: a Coulomb shear limit at each face (cohesion + friction × pressure). Rock shocked past 100 MPa is damaged
  (weak), melted rock and water have none.
- Tags: shocked, melted and vaporised mass of each species, moved with the mass.
- Speed cap 40 km/s; heat above 5e7 J/kg is radiated away (it leaves the ledger as `RadiatedEnergy`).

**Split.** Every 2 steps a block wants a level from its activity, the larger of rho·v² and |p − p_ref|: level 1 at 1e4 Pa,
one more level for each factor of 4. A block also takes the level its neighbours want, so the fine zone runs ahead of a wave.
Children get the parent's mass of each species shared by the exact layer volumes (so an undisturbed block splits into
undisturbed children), the same velocity and the same energy per kilogram. The remainder of every integer goes to one child.

**Settle.** A block whose speed, and every neighbour's speed, stays under 0.5 m/s for 5 s (and at least three sound crossings)
settles. Its present mass becomes its reference, its velocity goes to zero, and its energy moves to `Settled`. Rock strength
holds what is left.

**Merge.** Four siblings merge back into their parent when none of them wants its level, all four are at their reference
state (settled, or never disturbed) and no finer leaf touches them. Every unit is summed.

**Re-reference.** A block that has lost three quarters of its reference mass takes its present mass as its reference, keeping
its motion and energy (see "Bugs found" below).

**Ejecta.** Material in a block that was empty space in the undisturbed planet, lying wholly over 10 km above the surface,
leaves the grid as a ballistic parcel. It starts from the block's lowest point and follows its Kepler path (velocity Verlet)
back to the original surface. Parcels landing in the same 0.001 rad of polar angle in the same 5 s share one parcel, which
lands with the summed mass, energy and momentum, spread over the blocks under its arc. Outward-moving vapour with more energy
per kilogram than escape needs leaves at once (escaped). Paths that never come down are filed as orbiting or escaped.

## The ledger

Mass is counted in whole units of 1e6 kg and energy in whole units of 1e7 J, in `long`s. Every flux, split, merge, launch,
landing and settle moves whole units from one place to another, so

    mass in   = blocks + parcels in flight + escaped + orbiting
    energy in = blocks + settled + in flight + escaped + orbiting + radiated + vacuum − gravity work

holds to the unit at every step. "Gravity work" is the energy gravity has given (to blocks, and to ejecta falling back). "Vacuum"
is energy left in a block whose mass all flowed out in one step. Momentum is a `double` (it is not part of the ledger).

**Determinism.** Each face and each block writes only its own outputs, parallel loops have no shared sums, and parcels are
ordered by (landing time, sequence). The result does not depend on the thread count. `StateHash` is a SHA-256 of every
block's integers and momentum bits, the parcels and the ledger.

## Crater measure

The first measure looked down radial lines for the first block more than half full of solid. On blocks kilometres across, a
block's fill crossing one half made the reading jump between 0 and a real value. The crater is now read from missing mass:

- For each block of the near-surface band (from 200 km down up to the ballistic height), the solid volume it has lost
  against the undisturbed planet (exact ring masses from `PlanetModel`, everything but water), less what it has gained.
- That volume is spread over the surface distance the block covers (bins of one fine block, 195 m) and divided by the bin's
  ring area: the **missing column**, in metres. Positive is a hole, negative a pile.
- **Depth**: the deepest missing column near the centre. **Radius**: where the column first stops being a hole. **Rim**: the
  highest pile within twice the radius. **Volume**: the missing solid volume inside the radius.
- The largest value of each so far is kept as the transient crater (`MaxCrater`).

It counts mass, not a surface, so rock moved up or down within a column does not change it and nothing flickers. It does not
see a crater's shape inside one coarse block: a hole that merges into a big block is spread over that block's whole arc.

## Why standalone, not SandSim

SandSim (the damage-engine plugin in `lib/SandSim`) resolves a fixed grid of tiles on a small site scene, like the 1:500 Earth
slice. A whole planet needs blocks of very different sizes, split and merged while it runs, ring (axisymmetric) volumes,
self-gravity with a hydrostatic reference state, and ballistic ejecta around a sphere. None of that is in its interface, and
SandSim is changed only in its own repository. So this is a separate Pulsar4X-side model: SandSim is not called and not
changed. The materials take SandSim's keys (`rock`, `regolith`, `iron`, `water`) so a later version could hand the finest
blocks, or the site, to SandSim.

## Bugs found on the way (fixed)

1. **The impactor escaped on step 1.** "Vapour with more energy than escape needs leaves at once" also caught the incoming
   impactor (17 km/s is more than escape). Fixed: the material must be moving outward.
2. **Energy from nothing in emptied blocks.** The reference-state formulation gives a block buoyancy for its missing mass,
   balanced by the missing reference pressure on its faces. A block nearly emptied (the vaporised ocean over the impact point:
   265 units left of a 1.34 million reference) keeps the buoyancy of all its missing mass, but the face balance is not exact
   once a full neighbour sits next to it, so the few units left were flung up at thousands of g. Gravity work reached 25 times
   the impact energy and ~22 000 impactor masses went round a launch-and-land loop. Fixed twice over: the reference pressure
   at a face is the lower of its two sides (a full block next to an emptied one is a free surface), and a block under a
   quarter of its reference mass is re-referenced.
3. **Ejecta launched from the middle of a 400 km block.** A few units seeping into an empty root block over the ocean were
   launched from its centre, up to 200 km high, and gained that whole fall when they landed. Fixed: launched from the block's
   lowest point, and only once the whole block is over the ballistic height.
4. **Splitting followed only speed.** A shock passes through rock that hardly moves, and a 400 km block's mean speed is tiny.
   The activity is now the larger of rho·v² and |p − p_ref|.

## Limits and hacks

- Vertical impact only (axisymmetric). Real impacts are oblique.
- Simple equations of state (linear elastic plus thermal), no ANEOS, no porosity, no tensile fracture, no acoustic
  fluidisation. Crater collapse is controlled only by the Coulomb limit.
- No atmosphere. Ejecta fly on Kepler paths in vacuum and land on the original surface radius.
- The vapour plume rule (escape at once) and the radiated-heat cap are bookkeeping hacks, both tracked in the ledger.
- Settling freezes calm blocks. A block once settled every step re-settles while it stays calm, which rebuilds the faces.
- Merging spreads any structure inside four blocks into one: a crater that merges into big blocks loses its shape (not its
  volume).
- The fine zone is small: the shock weakens fast in the ocean and crust, so most of the planet never leaves its 400 km
  blocks. That is the point of the test, but it also means the far field (seismic waves through the mantle) is resolved only
  at 400 km.

## How to run

Fast tests (seconds): `PlanetImpactTests`.

The full run is `PlanetImpactRun.WholeEarthImpact`, `[Explicit]` and `[Category("Slow")]`. Settings come from environment
variables (see the class comment): `PI_OUT` output folder, `PI_LEVEL` (11), `PI_WALL` wall-clock cap in s (1800), `PI_TMAX`
simulated cap in s (21600), `PI_STEPS`, `PI_EVERY` steps per progress line, `PI_THREADS`, `PI_SNAPS` picture times.

    cd /home/se5a && TMPDIR=/home/se5a/.cache/build-tmp PI_OUT=/home/se5a/planet-impact-run PI_WALL=1800 \
      /usr/bin/dotnet test <repo>/Pulsar4X/Pulsar4X.Tests/Pulsar4X.Tests.csproj --filter "FullyQualifiedName~PlanetImpactRun"

It writes `run.log` (a progress line every `PI_EVERY` steps, a state hash every 200 000 steps), `summary.txt`, and
`planet.png`, `snaps.png`, `final.png`.

## Results

Run 2026-12-15, defaults (level 11, 195 m fine blocks), 30 min wall-clock cap, twice: 16 threads and 1 thread, side by side.

**It did not resolve.** Both runs hit the 30 min wall-clock cap: 9355 s simulated in 687 517 steps (16 threads) and 9253 s in
671 788 steps (1 thread). Nothing ever settled the whole way: ~270–290 fine blocks stayed active the whole run.

**What can be trusted: the first ~3000 s.** Progress lines from the 16-thread run (crater by missing mass):

| Simulated | Steps | Wall | Blocks (fine) | Active fine | Parcels in flight | Crater depth | Radius | Rim | Volume |
|---|---|---|---|---|---|---|---|---|---|
| 0 | 0 | 0 | 722 (148) | – | 0 | 0 | 0 | 0 | 0 |
| 12 s | 1 000 | 1.3 s | 971 (397) | 361 | 1 269 | 1.8 km | 3.9 km | 61 m | 29 km³ |
| 724 s | 50 000 | 64 s | 926 (352) | 278 | 315 | 2.0 km | 3.1 km | 363 m | 27 km³ |
| 1 409 s | 100 000 | 123 s | 926 (352) | 270 | 117 | 2.1 km | 3.1 km | 479 m | 26 km³ |
| 2 158 s | 150 000 | 182 s | 926 (352) | 271 | 53 | 2.1 km | 3.1 km | 719 m | 24 km³ |
| 3 903 s | 250 000 | 300 s | 929 (355) | 288 | 30 | 2.4 km | 3.3 km | 289 m | 42 km³ |
| 4 824 s | 300 000 | 364 s | 1 007 (433) | 356 | 60 | 3.1 km | 7.0 km | 505 m | 233 km³ |
| 7 199 s | 500 000 | 724 s | 1 202 (629) | 516 | 205 | 4.2 km | 8.0 km | 684 m | 545 km³ |
| 9 355 s | 687 517 | 1 800 s | 13 391 (12 818) | 12 423 | 3 722 | 23 km | 57 km | 3.1 km | 63 518 km³ |

Over the first half hour of impact time the picture is steady: a crater about 2 km deep (missing solid column), 3 km in radius
(so ~6 km across in rock under 4 km of ocean), ~25 km³ of missing rock, a ~0.5 km rim, and ejecta coming down (peak ~1 400
parcels, falling to 30 by 3900 s). Through that time the blocks were 578 coarse plus ~350 fine; the fine zone peaked near
400 blocks in the first minute.

**After ~3000 s it runs away.** The ocean round the crater empties, ejecta go round a launch-and-land loop again (1.6e18 kg
ejected by the end, a million impactor masses) and gravity work reaches 7.7e23 J, 3500 times the impact energy (2.17e20 J).
So one more energy leak is left, slower than the four fixed above: it takes ~3000 s to show. The end-of-run numbers (13 400
blocks, the 23 km "crater") are that leak, not the impact. See the open item in agent-notes.

**Ledger: exact.** Mass drift 0 units and energy drift 0 units at the end of both runs, through ~690 000 steps, 5 353 splits,
1 171 merges and ~22 million settles (16 threads).

**Determinism: holds.** The 16-thread and 1-thread runs have the same state hash at steps 200 000, 400 000 and 600 000; they
differ at the end only because the wall-clock cap stopped them at different steps.

Pictures (16-thread run). [planet-impact-snaps.png](../planet-impact-snaps.png): the near field (60 km wide, 25 km down to
5 km up) at 0, 10, 60, 300, 1800 and 7200 s and at the end, with block outlines. The 1800 s frame is the believable crater;
7200 s shows the ocean emptying; the last frame is the runaway. [planet-impact-final.png](../planet-impact-final.png): before
and at the end. [planet-impact-planet.png](../planet-impact-planet.png): the whole planet's 400 km blocks, before and at the
end.

## Next

- Find the slow leak (the gravity-work-per-block probe that found bug 2, run over 3000–5000 s). Suspects: blocks between a
  quarter and all of their reference mass still feel part of the missing buoyancy, and settled blocks re-settling every step.
- Then rerun to see the real settle time. Expect hours: the ocean refilling the crater and the far ejecta.
