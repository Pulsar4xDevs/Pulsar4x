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
- **Data:** the Warp Tech Start's Earth colonies have sites (so the normal start and every start built on it use them): Earth HQ
  43.6 N 1.4 E, Americas Compact 39.0 N 77.0 W, Sino-Pacific Coalition 31.2 N 121.5 E, Euro Consortium 50.1 N 8.7 E. The names
  echo real places, but the game has no spin axis or map of Earth, so they only set the distances between the colonies. Luna, Mars,
  Ceres and the other scenarios' colonies are picked.
- **Old saves:** a colony saved before this has no site and keeps its saved `PositionDB` (the old shared point, read as 0 N 0 E).
  Nothing moves it.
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

**Model** (`GameEngine/Colonies/Impact/AtmosphericEntry.cs`), stepped along the straight path from the top of the air (120 steps per
scale height of altitude), no gravity (as Collins):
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
- The round's fall through the air is drawn from `AtmosphericEntry` with its own PartMat (a burst is not drawn), **but the strike's
  damage does not include the air** (`GroundStrike.ImpactSpeeds` has none): the title and HUD say so. By the model a 10 t tungsten
  sphere at 10.2 km/s lands at 4.2 km/s; a small slug would be stopped. Whether the strike should take the air is open.
- Not hooked up: beams (no projectile) and missiles (a blast, no round). The layout is built once per captured strike (about 50 ms for
  the 272-installation colony).
- Dev autotest `--dev-autotest-bombard`: a 10 t tungsten rod at 10 km/s from orbit on the quickstart colony's City Hall (the simple
  engine: 1 damaged, 140 killed), its cinematic shot and exported.
- Test: `ImpactCinematicTests.AKineticRoundFromOrbit_GetsAShortCinematic_OfTheStrikesOwnDamage`.

## 5. Requests to the DamageSim3D team (Marie) — superseded

The old request (an open ground site for the ship engine) is superseded by her colony model (DamageSim3D main 204923a and later, used
here from 07025ed). Still open, nice to have: a per-time picture or section for the replay, the body's own gravity and air in the
formulas (they use the Earth's), atmospheric break-up of small rocks (Pulsar now does it before the call, §4.2; an air-burst input would
be better than the slant-distance stand-in), and global effects (see section 7).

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
