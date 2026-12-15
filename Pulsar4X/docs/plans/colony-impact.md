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

**Since 2026-12-16 (job colony-ds3d) the damage is DamageSim3D's colony model.** `ColonyImpact.Run` calls
`DamageSim3D.Core.Planet.ColonyDamageModel.Evaluate` with `ColonyImpactContext.ClosedForm` (Collins et al. 2005: crater and collapsed
rim, ejecta, air blast, thermal radiation, seismic shaking, each through a fragility curve per structure class). It replaced our
planet-model crater, the Pulsar air blast rule (0.8 × (r5/d)³) and the strike lethal-area casualty rule, all removed from the colony
impact. A run takes milliseconds instead of 36–97 s (Debug, this machine; `ColonyImpactTiming`).

How Pulsar calls it (default, reversible): GameEngine has a compile-time reference to the packaged `lib/DamageSim3D/DamageSim3D.Core.dll`
(`build/DamageSim3DCore.props`, also imported by the tests and the client). The plugin stays a run-time ship engine; its load context
reuses the host's copy of the Core dll when loaded. No plugin entry point was added.

Mapping, one DamageSim3D `ColonySite` per layout cell (at the cell's own surface distance and bearing from the impact point, footprint
radius from the cell's area), with one `ColonyStructure`:

| DamageSim3D | From |
|---|---|
| `Kind` | the lot's kind (`ShapeSite.Kind`) |
| `Count` | the installations the cell stands for |
| `Hardness` | **new data field** `Site.Hardness` in the facility shapes (`installations.json`, `energy.json`, `storage.json`): Light, Medium, Heavy or Hardened. Empty (sensor mounts with no Site): Medium |
| `BurialDepthM` | from the cell's 3D pieces: if at least half its mass is under ground (open pits do not count), the mass-weighted cover (a shaft's middle depth; otherwise the ground over the piece's top) |
| `Occupancy`, people | the colony's people go to the cells by population support (`PopulationSupportAtbDB`), else by installation count; 5 % outdoors on a body with air, none without |
| `BlastStrengthPa` | infinite on a body with no air (no blast); else the class's |

Back onto the colony: in each cell, round(destroyed share × count) installations are destroyed and the rest keep their health less the
remaining expected loss (destroyed share + 0.25 × damaged-only share; `DamagedHealthLoss`, Pulsar's choice: DamageSim3D's "damaged"
starts at broken windows). Losses under 1 % are dropped. Casualties: the sum of each cell's casualty share × its people. Then
`DamageResultApplier.Apply`, `ColonyNeeds.Remove`, `ColonyStrikeDB` and the log line, as before.

SandSim: kept only as an option (`ColonyImpactOptions.Section`, off by default). DamageSim3D's colony model gives no time history or
section picture, so with the option on SandSim's scaled section (`ColonyImpactSection`) still feeds the Hit Replay Plan tab with its
keyframes; its damage is not used. The dev autotest turns it on for the 10 m rock. Our planet model copy (`DoomAsteroid/PlanetImpact/`)
and its `SurfaceLoads` / `RefineRadiusM` additions are no longer used by the colony impact (kept; their tests stay).

Results on the test quickstart colony (32 installations, 8,000 people), 17 km/s, straight down, 2865 kg/m³:

| Rock | Old: destroyed / killed | New: destroyed / killed |
|---|---|---|
| 10 m on the centre | 8 / 7,858 | 26 / 6,243 |
| 50 m on the centre | 32 / 8,000 | 32 / 8,000 |
| 200 m on the centre | 32 / 8,000 | 32 / 8,000 |
| 50 m near miss, 1.5 km east of the edge | 2 / 8,000 | 31 / 5,562 |

Collins' surface-burst blast is much stronger at a few km than our old rule (a 6.5 Mt rock gives 150–900 kPa across the colony in the
near miss). No atmospheric break-up is modelled: a 10 m or 50 m stony rock would mostly burst in the air (verify).

## 4. In the Hit Replay viewer

`ColonyImpact.ReplayModel` builds the replay record directly (engine id `damagesim3d-colony`), or decorates SandSim's when the section
is on (through `BodyDamageRequest.DecorateReplay`):
- `Model`: the ground as a 40 x 40 grid of plates lowered into a bowl as deep as the Collins transient crater and raised by the Collins
  ejecta law outside it (the crater bowl, plates inside the crater
  marked hit, so they draw red), the curve of the body, and each site piece as a module box, its category the facility kind.
- A frame "before" with the rock's path as a ray, SandSim's frames, and a last frame with every cell's health after.
- One shot with an `Impact` event ("CRATER 1709 m x 590 m"), and a module status row per cell.
- Viewer: such a record shows the tabs (Plan is SandSim's keyframes, run on their own playhead; 3D X-ray is the site); the X-ray's far
  plane follows the camera and it zooms out to 50 km; facility kinds have colours; a caption says what it is.

Dev autotest: `--dev-autotest <folder> --dev-autotest-colony-impact` (see the report for the command).

## 5. Requests to the DamageSim3D team (Marie) — superseded

The old request (an open ground site for the ship engine) is superseded by her colony model (DamageSim3D main 204923a and later, used
here from 07025ed). Still open, nice to have: a per-time picture or section for the replay, the body's own gravity and air in the
formulas (they use the Earth's), atmospheric break-up of small rocks, and global effects (see section 7).

## 6. Limits and open questions

- DamageSim3D's colony model spreads each site's structures evenly over its footprint and uses the Earth's air and gravity for the
  formulas (Pulsar passes the body's radius and gravity for the crater; the air blast is off on an airless body).
- Hardness classes in the base mod are first guesses (prefabs Light; halls and offices Medium; mines, factories, refineries,
  spaceport, City Hall Heavy; the fission plant Hardened). They are data, easy to change.
- The rock speed 17 km/s and density 2865 kg/m³ are Marie's defaults (verify).
- The Hit Replay Plan tab draws the section with the viewer's ship half-turn: the ground is at the top and east on the left (as for the
  existing colony strike replays).

## 7. The doom asteroid (Ellie)

The Doom Asteroid Impact scenario's `DefaultStart` now sets Ellie: `DoomAsteroidDiameterM` 5500, `DoomAsteroidMaterial` "rock" (the
PartMat's 2700 kg/m³ sets the mass, 2.4e14 kg), `DoomAsteroidSpeedMs` 17000 (the approach direction is kept and scaled),
`DoomAsteroidAngleDeg` 45 (stored in `DoomsdayAsteroidDB.ImpactAngleDeg`). Without them the built-in 1 km, 1.5e12 kg rock stays (the
normal end-of-life start is unchanged). The doom impact still does not call `ColonyImpact` on Earth's colonies.

Chosen from the explicit `DoomAsteroidTuning` sweep: DamageSim3D's direct effects over a world with people and installations spread
evenly over the sphere kill well under 1 % at any size up to 6 km (installations untouched beyond about 1,300 km for 5.5 km); the
global effects (dust, cold, famine, fires) are not in DamageSim3D, so the sweep adds a Pulsar estimate: a logistic curve in log energy
through about 25 % dead at 3e5 Mt and 95 % at 1e7 Mt (from memory: Chapman and Morrison 1994, Toon et al. 1997; verify). 5.5 km at
17 km/s is 8.2e6 Mt, 0.08 × Chicxulub, and leaves about 6 % alive. The angle changes only the crater in this model.

