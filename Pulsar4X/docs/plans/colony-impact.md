# Colony impact: a 3D colony on its planet, and a rock thrown at it

Branch `colony-impact` (from `overnight-test`, with `planet-impact` merged), built 2026-12-16 overnight. Exploratory; focused tests
pass, played only by the dev autotest. Jon's ask: "a more 3D colony layout, put it on a planet, and throw a rock at it".

Code: `GameEngine/Colonies/Impact/`. Tests: `Pulsar4X.Tests/Colonies/ColonyImpactTests.cs` (fast) and `ColonyImpactRun` (Explicit, Slow:
the 10/50/200 m and near-miss table).

## 1. The 3D colony site (`ColonySite3D`, `ColonySite3DBuilder`)

Pulsar-side data and a builder, from the same `ColonyLayout` the Layout tab and the side cut use. Frame: +X east, +Y north, +Z up, Z 0 the
ground, the layout's centre at the origin.

- Every layout cell stands at its plan place and real footprint (the template's Site area and aspect).
- Each Shape zone keeps its plan rectangle (`ColonySceneBuilder.ZoneRect`) and stands up by its `ZoneRise`, Base and Top times the Site
  height: Block a box (a cylinder for a disc zone or a Cylinder form, an ellipsoid for a Sphere form); Hall and Sawtooth a hollow box or
  a hollow upright cylinder (a vertical tank); Dome a hollow half ellipsoid; Tower an open-topped waisted shell; Mast a lattice frame
  (12 % solid); Heap a cone; Wall a fence round the zone; Pit a benched hole (`SiteDig`, floor 40 % of the top each way) with the zone's
  mass as a layer on its floor; Shaft a straight lined hole. A Rise `WidthM` narrows the piece both ways.
- A piece with a negative Base is partly buried and gets a dig of its own (the launch complex's bunker, the mine shafts and pits).
- Mass: the zone's share of the design's mass (`ZoneMassNormalizer`), times the installations the cell stands for; material the zone's
  blended PartMats (`ShipSceneBuilder.StructureMaterial`). A store's goods fill its first contents zone (fuel below oxidiser).
- Ground: `RegolithM` of the PartMat `regolith` on the PartMat `rock`, down to `RockUnderDigM` below the deepest dig.
- `VolumeOf` gives each piece's solid volume (hollows taken out).

Not done: zone forms on ship-style parts installed on a colony (sensors) are boxes; overlapping plan zones (two cooling towers) stand in
the same place, as in the side view; a cell standing for several installations is one copy (as in the plan).

## 2. On the planet (`ColonySurfacePatch`)

- The colony's place on its body from its position against the body's (the game puts colonies on the surface); latitude and longitude
  in the system frame (no spin axis in the game). East and north are a local tangent frame.
- `ToBody` maps a site point onto the sphere (the ground follows the curve: 0.49 m drop 2.5 km out on Earth); `SurfaceDistanceM`;
  `OnImpactAxis` gives a site point's ring coordinates in the planet impact model's axisymmetric frame.

**The planet model sees the colony.** `PlanetImpactConfig` has two new optional fields (null keeps Marie's runs unchanged):
- `SurfaceLoads`: mass on the surface at a distance from the impact point. Each is added to the ground block under it as part of the
  undisturbed planet (mass and reference), so it starts at rest and moves with the ground. `ColonyImpact` adds each cell's above-ground
  mass this way.
- `RefineRadiusM`: blocks within it start and stay at the finest level (the regrid's wanted level), so the colony's ground is fine
  even where the shock alone would leave it coarse. Without the "stay" part the zone merged straight back while calm.

The colony's real body is used for the radius. Its layers are a land planet in Earth's proportions (`ColonyImpact.LandPlanet`: core
54.6 %, crust 30 km, 200 m regolith; verify), on Marie's `PlanetModel.Materials`, since the quickstart colony is on land and her Earth
has a 4 km ocean.

## 3. The rock (`ColonyImpact.Run`)

| Part | Engine | What it gives |
|---|---|---|
| Crater | Marie's planet impact model (`PlanetImpactSim`), level about the rock's radius (11–15), for `PlanetSimS` (20 s in the table) | Transient crater (missing-mass measure), the missing column at each distance (holes and ejecta piles) |
| Air blast | Pulsar rule (no engine models air at this scale) | loss = 0.8 × (r5 / d)³, r5 = 1.1 km × Mt^(1/3) (5 psi, surface burst; verify) |
| Close look | SandSim, on `ColonyImpactSection`: a west-east section through the impact point (only the zones the line crosses), scaled so the rock is 2 m | The installations it cuts, its own crater, the Hit Replay keyframes |

Each cell's health is the lowest of: crater (0 if its middle or near edge is inside the crater radius), ejecta (pile / height),
blast, and SandSim's own health for it. Losses under 1 % are dropped. Every installation the cell stands for takes it (the open question
of `colony-facility-components.md` answered "a hit cell damages all", as a default). Applied through `DamageResultApplier.Apply`
(installations at 0 are removed; a colony outlives them); casualties by `GroundStrike.LethalAreaM2`; `ColonyStrikeDB`, and a line in
the colony's log with the replay.

Why the section is scaled: SandSim resolves about 20 ms of a hit. At full size a 10 m rock's crater has hardly begun in 20 ms (a probe on
the unscaled colony cut: 2.3e14 J, 1.3 s wall, the iron mine at 91 %, the ground hardly touched). At 1:5 (10 m), 1:25 (50 m) or 1:100
(200 m) the crater opens in the window, as the doom asteroid's 1:500 Earth slice does. SandSim is in the strength regime, so a big rock's
scaled crater is smaller than a real one; the planet model gives the crater used for the damage.

## 4. In the Hit Replay viewer

`ColonyImpact.ReplayModel` adds Pulsar's own 3D picture to SandSim's replay (through the new `BodyDamageRequest.DecorateReplay`):
- `Model`: the ground as a 40 x 40 grid of plates lowered by the planet model's missing column (the crater bowl, plates inside the crater
  marked hit, so they draw red), the curve of the body, and each site piece as a module box, its category the facility kind.
- A frame "before" with the rock's path as a ray, SandSim's frames, and a last frame with every cell's health after.
- One shot with an `Impact` event ("CRATER 1709 m x 590 m"), and a module status row per cell.
- Viewer: such a record shows the tabs (Plan is SandSim's keyframes, run on their own playhead; 3D X-ray is the site); the X-ray's far
  plane follows the camera and it zooms out to 50 km; facility kinds have colours; a caption says what it is.

Dev autotest: `--dev-autotest <folder> --dev-autotest-colony-impact` (see the report for the command).

## 5. Requests to the DamageSim3D team (Marie)

DamageSim3D was not used: it resolves projectiles, fragments, blast and fire against a ship (`ShipSpec`: a hull, packed modules). A colony
has no hull, and a rock's crater is not a penetration problem. Nothing here needs the engine to change, but this is the minimal addition
that would let DamageSim3D do the "close look" (blast, fragments, fire in the buildings round a crater) instead of SandSim's 2D section.
It builds on §9.5 of [damagesim3d-full-integration.md](damagesim3d-full-integration.md).

1. **An open site instead of a hull.** On `ShipSpec`:

   ```csharp
   public sealed record GroundLayerSpec(string MaterialKey, float TopZ, float BottomZ);   // Z up, metres, 0 = the surface
   public IReadOnlyList<GroundLayerSpec>? Ground { get; init; }   // non-null: no hull, no bulkheads, no hull armour
   public Vector3? GravityMs2 { get; init; }                      // e.g. (0, 0, -9.81); null: none (as now)
   ```

   With `Ground` set, every component must carry §9.5's `Solids` (placed, not packed), the frame is +X east, +Y north, +Z up, and
   compartments are the components themselves (each its own gas space, open to the air when the solid is not hollow). The ground layers
   are solid half-space slabs a ray can enter (crater floor and shrapnel stop there).

2. **Hollow solids as buildings.** §9.5's `SolidSpec.HollowLength/HollowWidth` already exists; it needs a hollow height too
   (`HollowHeight`, a roof) and the `Shape` values `Dome` (half ellipsoid on the floor), `Cone` and `Frame` (a box `Solidity` share
   solid, for headframes and gantries), or the wrapper sends those as boxes with the right volume.

3. **A ground burst.** The impact itself stays Pulsar's (the crater from the planet model). What DamageSim3D should get is the event
   after it: a `BlastHit` with `IsContact = true` at the crater centre, its yield the share of the impact energy that goes into the air
   (Pulsar's number), plus an optional `CraterSpec(Vector3 Centre, float RadiusM, float DepthM)` on the batch: every solid inside the
   crater is destroyed before the blast, and the ground layers are cut by the bowl. Output as now (module status, events, rays).

4. **Scale.** A colony site is kilometres across with pieces from 0.3 m walls to 500 m mines. The engine's spatial grid and its
   bounding sizes must allow a 5 km x 5 km site (today's ships are under 400 m).

Until then the wrapper should refuse a scene with `ShipScene.Environment` set (a colony), so a colony never reaches DamageSim3D's ship
packer by accident.

## 6. Limits and open questions

- The planet model is vertical only, has no air, and Marie's open note (energy runaway after ~3000 s) is far beyond the 20 s used here.
- The 10 m rock is under-resolved in the planet model (12 m blocks): a 34 m deep, 24 m wide "crater". A real 10 m stony rock at 17 km/s
  would make a crater of order 150–200 m on land if it reached the ground intact (verify; most stony 10 m rocks break up in the air).
- Transient crater, not final: 20 s of a crater still growing slowly; the missing-mass measure counts rock moved out of the column.
- Ejecta in flight at 20 s land nowhere yet; the pile is what has landed.
- Planet materials are Marie's hard-coded `PlanetModel.Materials` (not Pulsar's PartMats): against the design rule, left as hers.
- The rock speed 17 km/s and density 2865 kg/m³ are Marie's defaults (verify).
- The Hit Replay Plan tab draws the section with the viewer's ship half-turn: the ground is at the top and east on the left (as for the
  existing colony strike replays).
