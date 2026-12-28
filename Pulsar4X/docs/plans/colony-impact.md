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
  in the system frame (no spin axis in the game). East and north are a local tangent frame. Since 2026-12-16 every colony has a
  place of its own (§2.1).
- `ToBody` maps a site point onto the sphere (the ground follows the curve: 0.49 m drop 2.5 km out on Earth); `SurfaceDistanceM`;
  `OnImpactAxis` gives a site point's ring coordinates in the planet impact model's axisymmetric frame.

### 2.1 Each colony's own site (`ColonySites`, since 2026-12-16)

Before, `ColonyFactory` put every colony at `PositionDB(new Vector3(bodyRadius, 0, 0), planet)`, so all colonies on a body shared one
point. Now:

- **Stored:** `ColonyInfoDB.SiteLatitudeDeg` / `SiteLongitudeDeg` (nullable, saved with the blob). Frame: latitude from the system's XY
  plane, longitude from its +X axis, as `ColonySurfacePatch` reads it. The colony's `PositionDB` is the body's radius along that
  direction, relative to the body, so every reader of a colony's position sees its own site.
- **Chosen:** `ColonySites.Place`, called by `ColonyFactory.CreateFromBlueprint` and `CreateColony` once the colony has its id.
  - The colony blueprint's `LatitudeDeg` and `LongitudeDeg` (both needed) set it explicitly.
  - Otherwise `ColonySites.Pick`: up to 64 points spread evenly over the sphere from `new Random(MasterSeed * 1000003 + colony id)`,
    the first at least `MinSpacingM` (500 km) along the surface from every other colony on the body; on a small or crowded body,
    the try furthest from its nearest neighbour.
  - On a body with an ocean (since 2026-12-29) `Pick` first takes a shore site (`OceanShores`): dry ground in the latitude band with
    open sea at most 5 km away, at least `MinSpacingM` from every other colony. An ocean is open water that hangs together over at
    least 1 % of the body's surface (`MinOceanShare`), so lakes, inland seas and frozen seas do not count. With no ocean, or no such
    shore left, the rule above holds. Sites given in the data (Earth HQ in the Sahara) are not moved.
- **Data:** the Warp Tech Start's Earth colonies have sites (so the normal start and every start built on it use them): Earth HQ
  43.6 N 1.4 E, Americas Compact 39.0 N 77.0 W, Sino-Pacific Coalition 31.2 N 121.5 E, Euro Consortium 50.1 N 8.7 E. The names
  echo real places, but the game has no spin axis or map of Earth, so they only set the distances between the colonies. Luna, Mars,
  Ceres and the other scenarios' colonies are picked.
- **Old saves:** a colony saved before this has no site and keeps its saved `PositionDB` (the old shared point, read as 0 N 0 E).
  Nothing moves it.
- **Latitude band** (since 2026-12-16, job strike-followups): every site lies within `ColonySites.MaxLatitudeDeg` = 20° of the
  equator (a default; an equatorial ship 400 km up sees 20.3°, from 637 km 24.6°), so a ship in a low-inclination orbit can see and
  strike every colony. Picked sites are spread evenly over the band (`asin` of a uniform draw in ±sin 20°); given sites are clamped
  into it (`ColonySites.InBand`), so the Warp Tech Start's Earth colonies now sit at 20° (their longitudes unchanged), and the doom
  asteroid's impact point is clamped too (Ellie now 20 N 5 W, 669 km from Earth HQ). On load (`Game.Rehydrate`,
  `ColonySites.ClampToBand`) a saved site outside the band is moved into it, with its position.
  Checked in strike follow-ups 2 (item 6, `InclinedOrbitStrikeTests`): the engine flies ships in inclined orbits (`OrbitDB` keeps
  the inclination, Newtonian motion is 3D), and no strike rule looks at latitude or inclination (the horizon test is
  (observer − site) · up > 0, plus the altitude ceiling). A ship on a 45° orbit over a colony at 45° N sees it, may strike it and has
  a ground attack plan; from the equator it is below the horizon. The horizon's reach from an equatorial orbit (Earth, R 6,378 km):
  19.8° at 400 km, 30.2° at 1,000 km, 40.4° at 2,000 km (above the 1,595 km strike ceiling). But a player cannot put a ship in an
  inclined orbit: warp arrivals park in the system plane, the Newtonian order window has prograde and radial only, and the map draws
  orbits flattened. The band stays, as the default.
- **Readers:** most use the planet (moves resolve a colony to its planet; cargo-transfer range compares only orbit radii) and are
  unchanged. Those that read the colony's own position now see real surface distances: the ground strike's up and the kinetic
  salvo's up (now the colony's own; before always +X); fire-control range and sensor signal to a colony (a ship over the far side is
  up to a planet's diameter further away; no planet occlusion, as before with the shared point); planetary defence reach (it also
  accepts any ship in strike altitude, so in practice unchanged); solar flux (changes by one Earth radius in 1 AU); logistics
  distances between two colonies on one body (were 0, now up to 2R; only tie-breaks). `MoveMath.GetRelativeState`'s colony spin
  speed now uses the distance from the spin axis (it used the full radius, wrong at a latitude). The client's system map draws no
  colony icons (only the planet's), so nothing moves on the map; "zoom to colony" centres a few pixels off the planet's centre.

The first version fed the colony to our planet model copy through two optional `PlanetImpactConfig` fields, `SurfaceLoads` and
`RefineRadiusM`. Since the damage moved to DamageSim3D's colony model nothing used them, and they and their test were removed
(2026-12-16, job ellie-colonies).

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
is no longer used by the colony impact (kept); its `SurfaceLoads` / `RefineRadiusM` additions were removed.

Results on the test quickstart colony (32 installations, 8,000 people), 17 km/s, straight down, 2865 kg/m³:

| Rock | Old: destroyed / killed | New: destroyed / killed |
|---|---|---|
| 10 m on the centre | 8 / 7,858 | 26 / 6,243 |
| 50 m on the centre | 32 / 8,000 | 32 / 8,000 |
| 200 m on the centre | 32 / 8,000 | 32 / 8,000 |
| 50 m near miss, 1.5 km east of the edge | 2 / 8,000 | 31 / 5,562 |

Collins' surface-burst blast is much stronger at a few km than our old rule (a 6.5 Mt rock gives 150–900 kPa across the colony in the
near miss). These are without the air (`ColonyImpactOptions.AtmosphericEntry` off); since 2026-12-16 the rock comes through the body's
air first (§4.2), and a 10 m or 50 m stony rock bursts in the air.

**DamageSim3D's floors (since 2026-12-17, job strike-3).** DamageSim3D's closed form holds above floors: 1 km/s for crater
scaling, 5 km/s for a fireball and 1 t TNT for blast. Its newer builds flag a result below a floor as not valid (`ModelValid` /
`Validity`). Since DamageSim3D 78123cd (job ds3d-bodies) the crater check is DamageSim3D's own (`ColonyImpact.CraterOf` reads
`ColonyImpactContext.Validity.CraterScalingValid`; the context is always the landed body's, so it is the same test), and
`ColonyImpact.CraterScalingMinSpeedMs`, `FireballMinSpeedMs` and `BlastMinEnergyJ` are read from DamageSim3D's
`ImpactEffectOptions.Default` (same 1 km/s, 5 km/s, 1 t TNT, verify). The cinematic keeps its own fireball and blast comparisons:
a missile's cinematic draws its fronts from a context that is not the landed body's (the warhead's energy), and a beam has no
floor. Below a floor Pulsar uses its simple model:
- **Crater.** Slower than 1 km/s: `ColonyImpact.SimpleCrater`, the simple engine's punched-out disc
  (`SimpleDamageEngine.KineticCraterRadii`, 3 body radii) and as deep as the body is wide. This is for the crater drawn, logged and
  shown in the replay. The damage is still DamageSim3D's.
- **Fireball.** Slower than 5 km/s, the cinematic draws no fireball and no heat.
- **Blast.** Under 1 t TNT, the cinematic's blast reaches as far as Pulsar's strike blast kills (`GroundStrike.LethalAreaM2`).

The 6 m crater of a 25 kg body at 85 m/s did not come from DamageSim3D (1.7–2.2 m there). A missile's strike cinematic sized its crater
from a body of the missile's size carrying the whole hit's energy, which is the frag warhead's, about 10 MJ: a 28 kg "rock" at
about 850 m/s, 6–7 m across. The crater is now the body's as the air left it (`ColonyImpact.StrikeCinematic`), and at that speed
Pulsar's simple one: 0.56 m across (`ImpactCinematicTests.ASlowImpact_DigsThePulsarSimpleCrater_AndAMissilesWarheadDoesNotSizeIt`).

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

**Cross-section (since 2026-12-17, job ds3d-bodies).** A cinematic carries `Section` (`CraterSection`): DamageSim3D's body scene 3,
`ImpactCrossSection`, of its ground impact `GroundImpact.FromEffects(ctx.Effects, target)`, so the crater is the colony model's own
(target 2,500 kg/m³ under the body's gravity and radius), drawn downrange, 256 × 128 cells (air, fireball, blast dome to 24 kPa,
water, ejecta, fallback breccia, melt, fractured rock, bedrock), with the colony's regolith (`ColonySceneBuilder.RegolithAt`) over the
bedrock outside the crater. None for an air burst, a beam or below the crater-scaling floor. The viewer shows it in a Cross-section
tab (a doom record: its Section tab), at true scale, with the crater's numbers and the cell under the mouse. A 200 m rock at
17 km/s on the quickstart colony: 3.70 km across, 592 m deep, rim 139 m, fallback 59 m. It is a picture; the damage is the colony
model's. `ColonyImpactSection` (the opt-in SandSim run on a scaled section, Plan tab) is unchanged.

### 4.1 The impact cinematic (`ImpactCinematic`, since 2026-12-16)

A record may carry `Cinematic` (`DamageReplayRecord.Cinematic`, an `ImpactCinematic`). The colony impact builds a Regional one, the doom
strike a Planet one (handed to the Earth slice's record). It reads only the impact's results; it changes no damage number.

**Sequence.** Approach (camera follows the rock at its angle, from 1.5 R out for a planet or 120 km of path for a regional hit) → flash
→ crater grows to its transient size and collapses to its final size → ejecta curtain → air blast, heat and shaking rings sweep out,
each colony going intact → damaged → destroyed as its front arrives → pull-back to the planet, with the dust and soot veil for Ellie.

**Physical timings** (all closed form, from DamageSim3D's `ImpactEffects`):
- Air blast: shock speed from the overpressure by Rankine–Hugoniot (γ 1.4, sound speed 330 m/s) integrated along a log grid.
- Ejecta: 45-degree ballistic flight on the sphere (Kepler, launch speed by Collins); short hops √(2d/g). Verify for very long ranges
  (no air drag, no planet spin).
- Crater: transient forms in √(D_tc/g), radius ∝ t^0.4 (verify), collapse to the final size over the same time again for complex
  craters, half of it for simple ones (verify).
- Heat: the fireball grows to its radius by the thermal pulse time; it lights the ground to its horizon, at most the second-degree
  burn radius (verify).
- Seismic: 5 km/s (DamageSim3D's constant).
- Veil: reaches the whole planet at the ejecta flight time to 0.9 πR (a stand-in, verify), its opacity from `ImpactAftermath`'s
  optical depth.

**Colony sync.** A site turns damaged at the earliest arrival among the mechanisms that reach it at damaging strength, and destroyed at the
arrival of its cell's cause (`InstallationFate`). Each cell has its own bearing and distance from the impact point.

**Time warp.** Playback is linear in ln(1 + t/ε) inside each phase. Planet budgets 12/2/7/17/12/3 s (53 s; the flash was 3 s and the
crater 6 s before the isometric camera), regional 3.5/1.5/2.5/6/0/2 s (15.5 s); never over 60 s. The HUD shows the real time (T−… to T+… h), playback time, and how much real time one playback second is.

**Camera styles** (`CinematicCameraStyle`, since 2026-12-16). `CameraAt(playS, style)`; the style changes only the tilt, never where the
camera looks or how far away it is.
- **Isometric** (the default): the approach eases from the start tilt (65° planet, 60° regional) down to 40° (`IsometricPitchDeg`) as it
  closes on the rock, and keeps 40° from the flash through the fronts and the pull-back. Close in it flattens further, Google Earth
  style (since 2026-12-16): from 40° at ten times `CloseM` (`FlattenSpan`) to 22° (`IsometricLowPitchDeg`) at `CloseM`, smoothly in the
  log of the distance (`FlattenAt`), so it is lowest at the impact and rises again as it pulls back. The eye never goes below 5 % of the
  distance above the drawn ground (the crater relief at 2.5 times and 60 m of buildings, `EyeClearanceM`); the tilt is raised a degree
  at a time until it is. During the approach the camera stays at least three times the rock's distance from the target back, so a rock
  the air slows stays in view. Past 1.2 body radii out (planet scale only) it
  eases to 65° (`IsometricPlanetPitchDeg`): at 40° the whole planet is still framed, but the impact site and the veil sit on the upper limb.
- **TopDown**: the first version's camera, swinging up to look straight down (89.5° planet, 65° regional) as it pulls back.
- The camera stands back from the fireball while it shines: `CameraFrontM` counts 1.5 × its radius × its drawn glow (`FireballGlowAt`,
  full to the thermal pulse, then e-folding in half a pulse), and comes back in to the crater once it fades.

**Height for the tilted view** (drawing only):
- Crater shape: `GroundHeightAt(t, d)`: a parabolic bowl rising to the rim, the rim falling off as (r/d)³ outside. Transient depth
  D_tc/2√2 and rim D_tc/14.1; final depth 0.2 D_fr (simple) or 0.4 D_fr^0.3 km (complex), rim 0.07 D_tc⁴/D_fr³ (Collins et al. 2005,
  verify); depth and rim ease from transient to final through the collapse. The renderer lifts the globe mesh by it (drawn ×2,
  `ImpactCinematicRenderer.Relief`), shades it by its slope, culls by each triangle's own normal (so the far wall shows and the near one
  hides behind the rim, the rings drawn from the impact point out), and stands buildings on it.
- Ejecta curtain: an inverted cone standing on the landing ring, leaning out at the 45° launch angle to a quarter of that ring's radius,
  fading upwards.
- Plume: a funnel over the crater widening as it rises to `PlumeHeightAt` (1.5 fireball radii or 3 transient radii, cosmetic), glowing
  at its foot while hot, thinning out through the crater phase.
- Air blast: a translucent hemisphere, then a wall on its ring, as high as 2 fireball radii or 4% of its radius (at most 10 km + 6%).
- Fireball: dimmer (body alpha 0.5 × glow², was 0.75 × glow), shrinking and rising into the plume as it fades; the white screen flash
  0.55 and a third as long; the heat tint on the ground about half as strong.

**Viewer.** Hit Replay shows an "Impact" tab (first): play/pause, restart, scrubber, follow camera on by default (drag or wheel frees it,
double-click restores it), and a **Camera** combo (Isometric / Top-down) beside it; the export popup shows the same combo when it exports
the cinematic, and the export keeps the choice. The HUD names the camera. The globe is a log-polar mesh around the impact point, Gouraud-shaded on the CPU through ImGui; land and sea are
procedural (the client has no planet texture). Video export renders the cinematic at the follow camera.

**Autotest.** `--dev-autotest <folder> --dev-autotest-doom-impact` runs the Doom Asteroid Impact start to the strike, shoots the cinematic's
key frames and exports `ellie-cinematic.mp4`; the colony autotest does the same for the 50 m rock.

**Tests.** `ImpactCinematicTests` (timing, sync, length, follow camera, determinism and unchanged damage, clock text; camera style default
and tilt 35–45° from the flash on below planet scale; crater bowl and rim; the fireball fading within the flash and never over half the
view). The autotests also shoot five top-down frames per cinematic (`*-topdown-*`) to compare.

### 4.2 Atmospheric entry (`AtmosphericEntry`, since 2026-12-16)

Before this, nothing modelled the air on the rock: DamageSim3D's colony API (`ImpactorSpec`: mass, radius, speed, angle) takes the
speed as the impact speed and its energy is ½mv² of it (checked against the vendored dll); its `DragCoefficient` 2, `ScaleHeightM`
8000 and `SurfaceAirDensity` 1 constants are not used by the colony closed form; the doom strike and the colony impact passed the
rock's top-of-air speed and mass straight in; `GlobalImpactInputs` too.

**Model** (`GameEngine/Colonies/Impact/AtmosphericEntry.cs`), stepped along its path from the top of the air (about 120 steps per
scale height of altitude). Since job strike-followups-2 (item 5) the path is flown in its vertical plane: gravity bends it down, so a
body the air slows turns towards the vertical (`EndAngleDeg`) and comes down short of its straight entry line (`DownrangeM`); with
the body's radius (`EntryAir.BodyRadiusM`, from `EntryAir.Of(body)`) gravity weakens with height and a fast path's curvature (v²/r)
holds it up. No lift. What reaches the ground gives DamageSim3D the angle it comes down at. The cinematic draws the curve
(`ImpactCinematic.RockAt`). Cost about 0.3 ms a fall (0.2 ms straight). Before and after (Earth, curved round its radius):

| Body | In | Before: ground speed, path | After: ground speed, angle, downrange |
|---|---|---|---|
| Ellie 5.5 km | 17 km/s, 45° | 17.04 km/s, 167 km | 17.04 km/s, 44.2°, 119 km |
| Tungsten rod 10 t, 0.3 m, C_D 0.3 | 10.35 km/s, 23.9° | 10.18 km/s, 80.6 % of its energy | 10.16 km/s, 22.9°, 79.8 %, 271 km |
| Railgun slug 0.15 kg, C_D 0.3 | 10 km/s, 34° | 101 m/s | 136 m/s, 84.7°, 168 km |
| Railgun slug | 10 km/s, 6° | 48 m/s, 2,601 s in the air | 137 m/s, 88.6°, 275 s |
| QA ground attack missile (dry, 28 kg) | 4.1 km/s, 20° | 101 m/s, 306 s | 179 m/s, 78.4°, 258 km (straight line 325 km) |

The ground attack guidance comes down on the curved fall too (`GroundAttackGuidance.AirPath`: falls flown on a grid of speed and
angle per design and body, read between its nodes, within 1 % of a flown fall). Since 2026-12-16 (job impact-trajectory) gravity
pulls along the path (it adds under 1 % to a fast
rock, but holds a slowed missile or round at its terminal speed), the drag is taken exactly over each step (v / (1 + k v dt)), a body may
have its own drag coefficient (a missile's), a motor may burn along the path (`EntryThrust`, not after breakup), and the mass ablated is
kept apart from the fuel burned (`AblatedMassKg`):
- Air: isothermal, ρ0 = P M / (R T), H = R T / (M g) from the body's `AtmosphereDB` pressure and temperature and its gravity, M Earth
  air's 0.029 kg/mol (the gas data has no molar masses; verify). Earth: 1.225 kg/m³, 8.4 km. Top where ρ = 10⁻⁶ kg/m³ (118 km).
  No `AtmosphereDB` or no pressure: no entry.
- Drag dv/dt = −C_D ρ A v² / 2m, C_D 2 (Collins et al. 2005; verify).
- Ablation dm/dt = −Λ ρ A v³ / 2Q, Λ 0.1 (verify); Q from the PartMat: c_p (T_boil − 300 K) + L_fusion + L_vaporisation (rock 14.5
  MJ/kg, iron 7.6, tungsten …). The whole rock shrinks with its mass.
- Breakup when ρ v² passes the strength: the PartMat's tensile strength (MPa in the data) × (0.1 m / diameter)^0.5 (a Weibull-style
  size law, 1/6 in mass; verify). Rock: 1 MPa at 10 m, 0.45 MPa at 50 m, 43 kPa at 5.5 km. Then the pancake: d²L/dt² = C_D ρ v² / (ρ_rock L)
  (Chyba 1993, Collins 2005; verify), drag and ablation on L².
- Air burst when L reaches 7 × the diameter (Collins' f_p; verify) before the ground.

**Results, Earth, 17 km/s:**

| Rock | Angle | Breaks up | Ends | Speed, mass left at the end | DamageSim3D is given |
|---|---|---|---|---|---|
| Ellie 5.5 km, 2700 kg/m³ | 45° | 76 km (the pieces cannot spread: 5523 m at the ground) | ground | 16.97 km/s, 99.85 % | 16.97 km/s, 99.85 % (−0.44 % energy) |
| 200 m | 90° | 62 km | ground | 15.7 km/s, 93 % | 195 m at 15.7 km/s: 330 Mt (was 414) |
| 50 m | 90° | 56 km | burst 7.3 km | 5.4 km/s, 64 % | burst of 6.47 Mt |
| 50 m | 45° | 56 km | burst 12.5 km | 7.0 km/s, 66 % | burst |
| 10 m | 45° / 90° | 49 km | burst 34 / 30 km | 13.6 km/s, 84 % | burst of 0.052 Mt |
| 10 m iron | 45° | 19 km | burst 14 km | 10.1 km/s, 54 % | burst |

**What DamageSim3D gets** (`ColonyImpact.AfterEntry`; it has no air-burst input, Pulsar's choice):
- Reaches the ground: the rock as it lands (slowed; same density, so the diameter from the mass left).
- Air burst: the rock as it broke up (all the energy the burst releases), with every colony cell placed at its slant distance
  √(d² + h²) from the burst point, so blast, heat and shaking are a surface burst's at that range; no crater, no ejecta pile in the
  X-ray (note "AIR BURST … km up"), the fates keep the ground distance. A burst below that rock's crater rim zone counts as reaching
  the ground.
- The doom strike does the same (each colony's `ColonyImpact.Run`, the cinematic and `GlobalImpactInputs`).

**Changes in results.** Ellie (Doom Asteroid Impact start): Earth HQ 4,903 killed directly (was 4,906), 22 destroyed (same); Euro
Consortium 24,722 (was 24,985); the famine a little lighter (62,993 left per far colony, was 62,692). Colony autotest (Americas Compact,
272 installations, a million people): the 10 m rock now bursts 30 km up and does nothing (was 168 destroyed, 319,145 killed); the 50 m
rock bursts 7.3 km up: 123 of 272 destroyed, 252,021 killed (it hit the 104 the 10 m rock had left, all destroyed). Quickstart test
colony (32 installations): 50 m on the centre 17 destroyed, 2,151 killed (was 32 / 8,000).

**Cinematic.** `ImpactCinematic.Entry` and `BurstAltitudeM`: the rock follows the slowed fall (`PathAt`, `RealAtPath`, `EntryAt`), a
regional cinematic starts above the air (at least 1.15 × its top) and its approach is 4.5 s (was 3.5). An air burst's time 0 is the
burst; phases "Air burst" and "Blast and heat spreading"; no crater or ejecta; blast arrival and overpressure from the slant distance;
heat grows as √t to the burn radius; the camera stands at least 2.5 burst heights off and looks halfway up to it. Drawn: a plasma sheath,
bow shock, ablation sparks, a hot wake cooling to a smoke train (all scaled by `GlowOf` the heat flux ½Λρv³, 10⁵ to 10¹⁰ W/m² on a log
scale), the pieces spreading as the pancake once they have spread 15 %, a ring where it broke; the burst's fireball and a sky glow at its
height, its shock as a sphere fading by three burst heights. The HUD's entry line gives height, speed, ram pressure against the strength,
heating and mass left.

**Tests.** `AtmosphericEntryTests` (Earth air; strength from the PartMat and falling with size; Ellie barely slowed; 10 and 50 m break
up and burst, the smaller higher; samples and glow), `ColonyImpactTests.TheAir_BreaksUpSmallRocks_…`, `ImpactCinematicTests` (the burst's
blast comes down first; the rock slowed and glowing; the camera 22° close in, clear of the ground). `ASmallRockFarAway_…` runs without
the air (it tests DamageSim3D's fall-off).

### 4.3 Bombardment (since 2026-12-16)

Weapon hits on colonies (`GroundStrike`, docs/plans/space-to-ground-combat.md) do not go through `ColonyImpact`: kinetic rounds, beams
and missiles call `GroundStrike.Land` → `Strike`, which resolves the colony's side cut with the damage engines and keeps a Hit Replay when
the capture rule passes. Now that replay gets an impact cinematic for the heaviest **kinetic round** on an installation
(`ColonyImpact.StrikeCinematic`, through `BodyDamageRequest.DecorateReplay`):
- `CinematicScale.Local`: 3.5 / 1 / 1.5 / 3 / 0 / 1.5 s (10.5 s), the camera from 150 m (or 8 crater radii) in.
- The struck installation's cell changes when the crater opens, any other cell the strike hurt when the air blast gets there; what
  happened is the engine's result (`record.Slots`), unchanged. Fronts are timed from DamageSim3D's closed form for the round as fired.
- **The strike's damage takes the air** (since 2026-12-16, job impact-trajectory). `GroundStrike.Strike` runs every kinetic round
  through `ThroughTheAir`: `ColonyImpact.AfterEntry` with the round's PartMat (`ColonyImpact.RoundSpec`). A round that reaches the
  ground strikes with the mass, speed and size it lands with. One that bursts becomes a `BlastHit` of its breakup energy at the burst's
  height; its casualties then count only the ground inside the lethal radius at that height (`LethalAreaM2(energy, height)`). Airless
  bodies are unchanged. The cinematic is built from the round as fired (`GroundImpact.Fired`) and its fall (`GroundImpact.Entry`).
- Missiles and beams have cinematics too (§4.5). The layout is built once per captured strike (about 50 ms for the 272-installation
  colony).
- **Shape drag** (since 2026-12-16, job strike-followups): a round's drag coefficient is in its component data (kinetics.json
  `Drag Coefficient`, 0.3 nose first for the railgun and autocannon; verify) and goes through `KineticWeaponAtb`, the salvo and
  `KineticHit.DragCoefficient` into `ColonyImpactSpec` and the fall (`EntryRock.DragCoefficient`; a rock keeps 2). Its front is its
  calibre. A 10 t tungsten rod 0.3 m across (7.3 m long) at 10.35 km/s and 23.9° now lands at 10.18 km/s with 83.4 % of its mass,
  80.6 % of its energy (431.7 GJ, 103 t TNT); as a C_D 2 sphere it kept 0.7 %. A stock 15 mm railgun slug still stops in the air
  (lands at 48 to 101 m/s, 4 % of its mass): against Earth's ground it is harmless, by design of its size.
- Dev autotest `--dev-autotest-bombard`: a 10 t tungsten rod 0.3 m across, C_D from kinetics.json, fired at 5 km/s from a ship 637 km
  up, 12° of longitude west of the quickstart colony, on the arc to its City Hall: it reaches the top of the air at 10.8 km/s, 19°
  from the west, and lands at 10.53 km/s with 78.3 % of its mass (crater 86 m, City Hall destroyed, 124 killed); its cinematic shot
  and exported. (Before shape drag, as a sphere: 1.13 km/s with 60.5 % of its mass, 5 killed.)
- Test: `ImpactCinematicTests.AKineticRoundFromOrbit_GetsAShortCinematic_OfTheStrikesOwnDamage`; `GroundStrikeTests.OpenGroundImpact_…`
  (a tonne of tungsten kills by what reaches the ground).

### 4.4 Real trajectories (since 2026-12-16, job impact-trajectory)

**Why the cinematics looked straight down.** Three causes:
- The follow camera's yaw was the side the rock came from, so the eye rode behind the rock along its path, and any slant showed as
  a streak straight down the screen. It now rides `ImpactCinematic.SideOnDeg` = 60° round from behind.
- The doom asteroid's orbit was aimed at Earth's centre, so its own path always came in at 90°. The 45° and the heading came only
  from the scenario's numbers, not from the orbit.
- A bombardment round was built "fired straight down" (`GroundStrike.ImpactSpeeds`); only its horizontal speed was kept, and the
  cinematic's heading was a fixed `ReplayFromBearingDeg`.

**Now:**
- **Doom asteroid.** `AsteroidFactory.CreateDoomAsteroid` aims the orbit at the scenario's site (`impactUp`), tilting the approach the
  least needed for it to meet the site at the scenario's angle. `DoomAsteroidStrike.Approach` takes the angle and the side it
  comes from from the rock's path relative to the turning ground (`ColonySurfacePatch.GroundVelocity`: prograde spin about +Z from
  the length of day). Ellie: 45.6°, from the north-west (325°), on the site to under 0.001°. A path under `MinPathAngleDeg` 5° (an
  old save) falls back to the stored angle. The angle goes to `AtmosphericEntry`, DamageSim3D's `ImpactorSpec` and the cinematic;
  the heading only to the cinematic (DamageSim3D takes none; asked of Marie in the impact-trajectory job report).
- **Kinetic rounds.** `GroundStrike.Ballistic` flies the round from the ship's position at its velocity plus the muzzle speed (RK4,
  point-mass gravity) to the top of the air; the aim is solved by Newton steps on the aim point. The arrival speed, angle and side
  go to the salvo (`KineticSalvoDB.ImpactVelocity`), the air (`ThroughTheAir`) and the cinematic (`GroundApproach`). A gun holds
  fire when no arc comes down within `AimToleranceM` 1 km. From 637 km a railgun (5 km/s) reaches the site from about 30° to 6°
  of longitude before it is overhead, arriving at 6° to 34°; an autocannon (1.1 km/s) cannot reach it at all (best miss 87 km).
- **Missiles** with ground attack guidance fly a planned, guided path in the body's gravity (§4.5); their velocity against the
  turning ground at the top of the air gives the angle and side. (`MissileProcessor.GroundArc` is gone.)
- **Beams** come from the ship: the elevation and bearing of the slant line.
- **Line of sight** (plans/space-to-ground-combat.md, Geometry).

### 4.5 Missiles and beams on the ground (since 2026-12-16, job impact-trajectory)

**Missiles** (`MissileEntry`, `DamageMissileImpactSink.ApproachOf`). Everything about the missile comes from the mod data: the
casing is its components' shell zones (`ZoneOp.Shell`): the resource with most mass there, its PartMat, the thickest shell's
thickness over its size; the payload mass from `OrdnancePayloadAtb`. The fall is `AtmosphericEntry` with:
- the missile's diameter and real mass (density so a sphere of that diameter has it), C_D 0.5 nose first (verify);
- breakup when ρv² passes the casing's end-on strength 4σt/d (thin-walled tube; verify);
- ablation with the casing PartMat's heat; burn-through when the mass ablated reaches the casing's mass;
- the motor burning the fuel left along the path: against it for a missile at the ground (`EntryThrust.Retro`, a brake; strike
  follow-ups item 4), with it otherwise (a terminal burn; Pulsar's choice).

If the casing fails, the warhead goes off at that height (its blasts as air bursts, nothing else reaches the ground); if it
holds, the body and penetrators land slowed. `MissileEntryTests` prints the table for the stock missiles. At Earth, with the
booster spent: up to 5 km/s the Dart, Torpedo and Interceptor survive and land at their terminal speed (100 to 125 m/s, warhead
whole); at 8 km/s their stainless casings burn through 19 to 24 km up. With fuel still burning they go faster and burn through
earlier. The 222 kg Lance lands at 0.4 (shallow) to 1.1 km/s (steep) from 3 km/s and burns through from 5 km/s.

The cinematic (`ColonyImpact.StrikeCinematic`) draws the missile as the round with the equivalent speed √(2E/m) and an air burst
where the casing failed.

**Beams.** `BeamTransmission(body, elevation)`: exp(−0.3 · P_atm · air mass), air mass 1/sin(elevation) capped at 38, no
wavelength (Pulsar's choice; verify). The cinematic draws a light column from the ship's elevation and bearing, the pulse running
down it, and the spot. The damage still comes in straight down.

**Ground attack guidance** (`GroundAttackGuidance`, since 2026-12-16, job strike-followups). The job before said missiles fly
without the planet's gravity; that was wrong. `NewtonionMovementProcessor` integrates them in their SOI parent's gravity
(`OrbitalMath.IntegrateOneStep`). They missed because the arc aimed at the top of the air above the site, they could not
steer onto the ground, and the QA missile's solid booster was empty after 15 s. Now:
- **Data.** The missile electronics suite has a `Ground Attack` checkbox (ordnance.json; +2 kg, verify), carried as
  `ElectronicsSuite.GroundAttack`; the component designer shows it with no client change. Only a missile with it and an engine it
  can relight (`CanThrottle`) gets a ground plan; any other missile is not launched at a colony.
- **Launch** (`Plan`, also the launch range rule and the over-the-horizon rule). A retro burn along the path brings it down; more
  burn comes down shorter, and what the engine does not burn is the brake. The largest burn allowed (all but `ReserveShare` 10 %)
  and the smallest that comes into the air at `MinEntryAngleDeg` 15° (bisected) must come down either side of the site. Between them
  the burn is bisected on where it comes down along the path, then refined by Newton steps along and across the path, to within
  250 m. The launch kick goes along the burn, and the engine burns the rest. The QA frigate starts too close for this (the window
  opens from about 1,800 to 10,000 km ahead of it), so it launches on a coast plan (below).
- **Launch now, burn later** (strike follow-ups 2, item 2). When no burn now brings it down on the site, the fire control no longer
  waits for the window: `PlanLater` launches it at once with its kick against its path and coasts it round its orbit, trying the
  burn every 1/72 of an orbit (up to 1.5 orbits; RK4 coast) with the same plan and reserve rules, and of the first run of burn times
  that hold takes the smallest burn (the earliest of them). The missile coasts (`MissileGuidanceDB.BurnAt`), then plans its burn again
  from where it is and burns it (the QA salvo: planned 1,309 to 1,690 m/s at launch, burned 1,312 to 1,675). A burn now onto a path
  that comes down later in the orbit is the same family: the coast is free, so the coast-then-burn plan is the cheapest. A
  launcher with no plan at all asks again after 60 s (a coast search costs about 0.3 s). The QA frigate now fires 1 s in, not 1.5 h
  in; its missiles strike about 100 min later.
- **Strike time** (item 2b). The fire control holds a strike time for a colony target (`FireControlAbilityState.GroundStrikeAt`,
  `SetFireControlTargetCommand.StrikeInS`; the Fire Control tab's "Missiles strike" combo: Earliest, or in 15 min to 4 h). Its missiles
  still launch at once and take the coast that brings them into the air at that time or at the first chance after (the colony comes
  into reach once an orbit): asked for 185 min, the QA missiles struck at 196 min. The ship can launch from behind the planet and
  leave before the colony can answer.
- **Prediction** (`Predict`): RK4 in point-mass gravity, with the brake by its own rule, down to the top of the air; then down on
  its curved fall through the air (`AirPath`, §4.2).
- **Course.** Every 5 s it predicts where it comes down and corrects when that is over 150 m from the site.
- **Brake** (item 4). It brakes once the time to the top of the air is no more than the burn time of its Δv left (Tsiolkovsky) plus
  5 s. It burns against its path, tilted each second by the correction the prediction asks for, and keeps
  `TerminalReserveMs` 150 m/s back. The reserve then corrects to `TerminalAimM` 3 m, each second, down to the top of the air. What is
  left there brakes in the air (`EntryThrust.Retro`).
- **How much it brakes** (strike follow-ups 2, item 1). One design choice on the electronics suite, `Ground Attack Brake`
  (`ElectronicsSuite.Brake`, a dropdown in the component designer): `CasingSafe` (the default) brakes only until it would come into
  the air at 90 % (`CasingSafeMargin`) of the fastest its casing survives at (`SafeEntrySpeedMs`: `MissileEntry` bisected, the
  slowest of 15°, 30° and 45°, kept per design and body); `None` does not brake, so a kinetic or penetrator missile keeps its speed,
  and starts its terminal corrections 30 s before the air. Never more than all but the terminal reserve. The brake stops on the
  coasting speed it would reach the air at (energy: v² + 2μ(1/r_top − 1/r)). Fuel left burns on in the air only while it is
  faster than its design brakes to. The QA missile's casing survives 4.3 km/s, so casing-safe aims at 3.9 km/s. With `None` it
  comes in at 6.6 km/s and its casing burns through (the frag warhead goes off in the air).
- **Through the air** (strike-3, item 2). A guided casing-safe missile no longer falls through the thick air at its terminal speed
  (about 180 m/s, which did no harm). With the fuel it has left, it holds a speed along its path (`EntryThrust.HoldMs`): it pushes
  only while the air has it slower than the hold, throttled to the difference. `GroundAttackGuidance.AirFall` tries 16 holds up to
  its speed at the top of the air and takes the one that lands it fastest with its casing whole, also at the hold / 0.9. Too high a
  hold spends the fuel high up; the best one makes it last to the ground.
  - At the casing-safe entry speed the casing is nearly used up by the time the missile is low, so once it is on its way down
    (`MissileGuidanceDB.AirBrakeToMs`, chosen once) it also picks how hard to brake. `GroundAttackGuidance.AirBrakeToMs` flies
    each speed from the casing-safe one down to 1 km/s, 250 m/s apart, with the fuel left after that brake and the reserve, and
    takes the fastest landing. The braking log line gives it: "… to come into the air at 3375 m/s".
  - The motion stays 2D (its vertical plane): no lift and no steering. A dumbfire missile, or one with brake `None`, coasts as
    before. The strike report gives the landing speed ("struck X (Contact) at 759 m/s: …").
  - The QA missile now lands at 590–860 m/s, against about 180 before. Its motor (4.8 kN) holds about 730 m/s against sea-level
    drag. A full search costs about 50–80 ms, once per missile.
- **Strike.** When the prediction reaches the top of the air within the next second, the strike is resolved there (not at the tick
  after, which on a 15° path moves the ground point by kilometres). Within 1 km of the site it strikes on contact, with its velocity
  against the turning ground; otherwise it reports where it came down. The fire control's aim slot is carried
  (`MissileGuidanceDB.AimSlotId`), and the landing spread is the final miss together with the suite's accuracy.
- **Accuracy** (strike follow-ups 2, item 4). The guidance is not perfect: the suite's `Ground Attack Accuracy` (ordnance.json,
  `ElectronicsSuite.GroundAttackAccuracy_m`; verify) is 30 m of inertial and altimeter drift × 0.7 per Guidance Tech level, × 0.3
  with a passive seeker and × 0.15 with an active one (homing on the colony at the end). `GroundAttackGuidance.AccuracyM` multiplies
  it by `CrewAccuracyFactor(launcher)`, the hook for an officer's skill later (1 now), and stores it on the missile at launch
  (`MissileGuidanceDB.GroundAccuracyM`). The landing spread is √(final miss² + accuracy²) (`SpreadM`). On the QA colony's warehouse
  (400 rolls): 398 hits at the old 3 m, 307 with an active seeker (4.5 m), 15 with inertial guidance alone (30 m).
- **QA start.** A "QA Ground Attack Missile" (liquid engine, the frag warhead, the suite with Ground Attack) is stowed four times
  aboard. It has 80 kg of fuel (108 kg, 6.48 km/s, 3.43 m long), and the tube is 3.6 m long to take it. Until strike-3 it had
  40 kg (4.26 km/s); that ran dry above the casing-safe speed. Now the fuel covers the de-orbit burn (up to about 1.7 km/s), the
  whole casing-safe brake (about 3 km/s) and the 150 m/s reserve, and leaves fuel for the air. With it the frigate can also burn
  onto the colony at once from its starting place instead of coasting round (`GroundAttackMissileTests`: braked to 3,375 m/s,
  landed at 759 m/s).
- **Result** (`GroundAttackMissileTests`, `--dev-autotest-missile-strike`). Launched 4,225 km from the colony with a 1.27 km/s burn,
  it coasts down and brakes from 6,875 to 4,116 m/s (2.7 km/s of brake). It comes into the air 2 m from the aim, and all 12 impacts
  land on the aimed warehouse. The 28 kg missile then falls through the air at its terminal speed: 80 m/s at the ground on its
  11° straight path (the curved path since strike-followups-2: about 180 m/s, nearly straight down). With 2 mm of titanium (81 kg, 3.26 km/s) it brakes
  1.55 km/s and strikes the same way.

### 4.6 Missile armour, and missiles as damage bodies (since 2026-12-16, job missile-damage)

**Armour.** `OrdnanceDesign.Armor` (an armor.json type and a thickness in mm; none or 0 mm is no armour, as before) is a skin over
the body's sides and nose; the tail is open for the nozzle. `MissileArmor.Mass_kg` = ρ·t·(π(D+t)L + π(D/2+t)²), with ρ the armour
resource's density, as for ships. The skin's mass goes into dry and wet mass, delta-v, cost (the resource's mass in
`MaterialCosts`) and industry points, and 2t goes onto the calibre a launcher sees (`BodyDiameter_m`). The Missile Designer has an
Armour section (preview only, as the designer is). For the fall, `MissileEntry.CasingOf` gives the casing the armour's PartMat, its
wall added to the shell's, and its mass. At Earth, 45°: 2 mm of titanium or aluminium carries a Dart's warhead to the ground at
9.1 km/s (the bare Dart burns through 26 km up); steel needs 5 mm; plastic is worse than none. The QA missile with 2 mm of
titanium survives its real 9.1 km/s, 19° fall and lands at 79 m/s with 11.9 of its 12.6 kg skin ablated
(`--dev-autotest-missile-strike --dev-autotest-armoured`).

**Missiles as damage bodies.** `MissileSceneBuilder` builds a ship-shaped plan scene from the design: each part in its 3D form along
the body, nose first in component order; the fuel tank at full size, filled from the aft end (a bipropellant's oxidiser fore); the
armour as three plates (both sides, nose). `MissileDamage.Resolve` sends a hit on one missile through the engine the fight uses
(`EngineIdFor`, `UseSimpleForOutOfViewNpcCombat` and `GasAndFireInNpcOnlyCombat` honoured) and reads the outcome: destroyed (every
warhead gone, the tank burst with fuel in it, or the parts' mass-weighted health under 0.5), mission kill (guidance or engine
lost: ballistic), warhead damaged (yield scaled by the warheads' health), fuel leak (fuel lost), or no effect. Point defence
strikes (the round from the PD template: material, calibre, mass, muzzle velocity), interceptor bursts and beam or gun hits on
missiles use it. Only DamageSim3D is used in detail (about 4 to 20 ms a hit, as a ship's); SandSim takes 0.8 to 1.3 s on a missile,
so it gives the simple rule (a strike is a kill). At most 6 detailed strikes per point defence pass
(`MissileDamage.DetailedHitsPerPass`); the rest by the simple rule. The Hit Replay keeps each detailed hit, X-ray included
(`--dev-autotest-missile-pd`).

What armour does in a fight: it stops slow light fragments (10 g at 1 km/s: 5 mm of steel on the nose, 20 mm on the side), but a
point defence round at combat closing speeds (0.13 to 0.8 kg at 3 km/s and more) goes through any skin a missile can carry. Its
real use is getting through a planet's air.

## 5. Requests to the DamageSim3D team (Marie) — superseded

The old request (an open ground site for the ship engine) is superseded by her colony model (DamageSim3D main 204923a and later, used
here from 07025ed). Still open, nice to have: a per-time picture or section for the replay, the body's own gravity and air in the
formulas (they use the Earth's), atmospheric break-up of small rocks (Pulsar now does it before the call, §4.2; an air-burst input would
be better than the slant-distance stand-in), and global effects (see section 7).

For missiles (§4.6, job missile-damage): DamageSim3D takes the missile scene but builds its own hull of at least 6 × 2.5 × 2.5 m,
packs its own module boxes by category (the design's order is not used), clamps HP by the cube root of the volume (0.6 to 2.2),
gives an unarmoured scene a 3 mm skin and does not use zone solids. A small-body hull, the caller's placement and zone solids,
and no lower HP clamp would let a 20 cm missile be hit as one.

## 6. Limits and open questions

- DamageSim3D's colony model spreads each site's structures evenly over its footprint and uses the Earth's air and gravity for the
  formulas (Pulsar passes the body's radius and gravity for the crater; the air blast is off on an airless body).
- Hardness classes in the base mod are first guesses (prefabs Light; halls and offices Medium; mines, factories, refineries,
  spaceport, City Hall Heavy; the fission plant Hardened). They are data, easy to change.
- The rock speed 17 km/s and density 2865 kg/m³ are Marie's defaults (verify).
- The Hit Replay Plan tab draws a colony's side cut upright, east on the right and up at the top (since 2026-12-16; a scene with
  ground slots gets an upright `ReplayCanvas`). Ship scenes keep the half turn. This also turns the colony strike replays upright.

## 7. The doom asteroid (Ellie)

The Warp Tech Start's `DefaultStart` sets Ellie (since 2026-12-16; before, only the test scenario did): `DoomAsteroidDiameterM` 5500,
`DoomAsteroidMaterial` "rock" (the PartMat's 2700 kg/m³ sets the mass, 2.4e14 kg), `DoomAsteroidSpeedMs` 17000 (the approach direction
is kept and scaled), `DoomAsteroidAngleDeg` 45 (stored in `DoomsdayAsteroidDB.ImpactAngleDeg`). So the normal 50-year end-of-life start
and every start built on the Warp Tech Start (Early Tech, user scenarios, the Doom Asteroid Impact test start, which now only sets
`DoomAsteroidDays`) use her. A start that sets none of them keeps the built-in 1 km, 1.5e12 kg rock (`AsteroidFactory`). A 5.5 km rock
reflects about 30 times the light of the 1 km one, so the home sensors see it about 5.5 times further out than sensor-rework.md's half AU.

Chosen from the explicit `DoomAsteroidTuning` sweep: DamageSim3D's direct effects over a world with people and installations spread
evenly over the sphere kill well under 1 % at any size up to 6 km (installations untouched beyond about 1,300 km for 5.5 km); the
global effects (dust, cold, famine, fires) are not in DamageSim3D, so the sweep adds a Pulsar estimate: a logistic curve in log energy
through about 25 % dead at 3e5 Mt and 95 % at 1e7 Mt (from memory: Chapman and Morrison 1994, Toon et al. 1997; verify). 5.5 km at
17 km/s is 8.2e6 Mt, 0.08 × Chicxulub, and leaves about 6 % alive. The angle changes only the crater in this model.

### 7.1 The impact on every colony, and the global effects (since 2026-12-16)

`DoomAsteroidProcessor.Impact` now calls `DoomAsteroidStrike.Run` after the SandSim slice:

- **Impact point:** the target's surface point facing the way the rock comes from (against its velocity relative to the target at the
  predicted impact date, from the two orbits), unless the scenario sets it: `DoomAsteroidImpactLatitudeDeg` and
  `DoomAsteroidImpactLongitudeDeg` in `DefaultStart` (stored as `DoomsdayAsteroidDB.ImpactLatitudeDeg` / `ImpactLongitudeDeg`, a colony
  site's frame). Each colony's distance is the great circle from there to its own site (§2.1).
- **Direct effects:** `ColonyImpact.Run` on every colony on the target (`ColonyInfoDB.PlanetEntity`), each at its own distance and bearing
  from the impact point, written back as a single colony impact (installations, casualties, `ColonyStrikeDB`, log line). No Hit Replay
  per colony (the colony may be thousands of km away; the X-ray would be a continent of empty ground). Colonies on other bodies are
  not touched.
- **Global effects** go through a record so DamageSim3D can fill it later (`DoomAsteroid/GlobalImpactEffects.cs`):
  - `GlobalImpactInputs`: the rock's mass, radius, speed and angle, the body's radius and gravity (DamageSim3D's `ImpactorSpec` plus
    the body).
  - `GlobalImpactOutputs`: `EnergyJ`, `DustMassKg`, `SootMassKg`, and optionally `SunlightLossFraction` and `CoolingK`.
  - `IGlobalImpactEffects.Estimate(inputs) → outputs`. Pulsar's `PulsarGlobalImpactEstimate` fills dust (1e6 kg per Mt) and soot
    (1e5 kg per Mt) and leaves the optional two empty (all verify). A DamageSim3D estimator would implement the same interface;
    `DoomAsteroidStrike.Run(asteroid, estimator)` takes it.
- **Game side** (`ImpactAftermath.From(outputs, bodyRadius)`, reads only the record):
  - famine death share: the old logistic curve, now in log lofted mass (dust + soot) through 25 % at 3.3e11 kg and 95 % at 1.1e13 kg,
    which with Pulsar's estimate is exactly the old curve in log energy (25 % at 3e5 Mt, 95 % at 1e7 Mt; verify);
  - optical depth (3 and 9 m²/g for dust and soot, verify) or the given sunlight loss; crop-yield loss = sunlight loss; cooling (given,
    or 20 K × loss, verify); recovery years (half-life 0.5 yr down to optical depth 0.05, verify); industry factor (1 − loss / 2) and
    growth factor (1 − loss), Pulsar's choices.
  - Applied now: the famine toll only, once, at the impact, to each target colony's people **after** the direct deaths (nobody dies
    twice; the strike record holds only the direct deaths). Crop loss, cooling, recovery, industry and growth are worked out but not yet
    used by any processor.
- The impact event says how many died outright and in the impact winter and the share of the target's people alive.

**With the colony sites (since 2026-12-16).** The Doom Asteroid Impact start sets Ellie's impact point at 45 N 5 W (Bay of Biscay in
name), 533 km from Earth HQ and 1,173 km from the Euro Consortium. Seed 12345, the same through the game clock with DamageSim3D:

| Colony | Distance | Installations destroyed | People | Killed directly | Famine | Left |
|---|---|---|---|---|---|---|
| Earth HQ | 533 km | 22 of 32 (all 32 damaged) | 8,000 | 4,906 | 2,900 | 194 |
| Euro Consortium | 1,173 km | 0 of 264 (all damaged) | 1,000,000 | 24,985 | 913,889 | 61,126 |
| Americas Compact | 5,795 km | 0 of 272 | 1,000,000 | 1 | 937,307 | 62,692 |
| Sino-Pacific Coalition | 9,977 km | 0 of 265 | 1,000,000 | 0 | 937,308 | 62,692 |
| Earth | | 22 of 833 | 3,008,000 | 29,892 | 2,791,404 | 186,704 (6.21 %) |

The normal 50-year start keeps the physical point: 0 N 160 W (seed 12345), 8,941 to 14,838 km from the colonies, so no direct
damage and 6.27 % left. No retune.

Before the sites (all colonies at one point), Ellie in the Doom Asteroid Impact scenario (seed 12345; the 50-year start lands at the
same place, 17,793 km away): the impact point is 17,502 km from Earth's colonies (near the far side), so they take no direct damage;
the famine share is 93.7 %:

| Colony | Distance | Installations destroyed | People | Killed directly | Famine | Left |
|---|---|---|---|---|---|---|
| Earth HQ | 17,502 km | 0 of 32 | 8,000 | 0 | 7,498 | 502 |
| Americas Compact | 17,502 km | 0 of 272 | 1,000,000 | 0 | 937,308 | 62,692 |
| Sino-Pacific Coalition | 17,502 km | 0 of 265 | 1,000,000 | 0 | 937,308 | 62,692 |
| Euro Consortium | 17,502 km | 0 of 264 | 1,000,000 | 0 | 937,308 | 62,692 |
| Earth | | 0 of 833 | 3,008,000 | 0 | 2,819,422 | 188,578 (6.27 %) |

Had the impact point been near the colonies (all four at the same distance): 300 km, 829 of 833 destroyed and 1.1 % left; 600 km, 803
and 2.8 %; 1,000 km, 120 and 5.8 %; 2,000 km and beyond, none and 6.3 %. Only a hit within about 250 km drops below 1 %. No retune.

Tests: `ColonySiteTests` (Earth's colonies stand at their data sites; a picked site comes from the seed and id, 500 km from the
others; the site and Ellie's impact point survive a save, and a colony without a site loads where it was; Ellie strikes each
colony at its own great-circle distance, near ones take direct losses, the far side none). `DoomAsteroidStrikeTests` (the 50-year start sets Ellie from the Warp Tech data; every Earth colony struck once, the famine takes
a share of who is left, 1–10 % survive; the impact event; another estimator replaces Pulsar's; Pulsar's estimate gives the old curve).

Not done: air bursts. DamageSim3D's colony API has no break-up or burst height (its `ImpactorSpec` has mass, radius, speed and angle
only), so a small stony rock still craters; not built on the Pulsar side. Industry and growth hits over the recovery years, and
famine deaths spread over time, wait for Jon.
