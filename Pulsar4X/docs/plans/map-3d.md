# 3D ships and bodies on the system map

Status: plan 2026-12-17 (job plans-emaser-map). Jon answered 2026-12-17: every default in section 4 accepted, plus an automatic camera tilt when zoomed in (section 2.7). Being built on branch `map-3d` (job map-3d); see "Build log" at the end.

Goal: ships drawn as lit 3D models when the map is zoomed in close enough to see them, planets, moons and asteroids drawn as lit, turning spheres with a surface, and that surface generated from the body's own stats by one generator that the damage sim's planet hits use too. Earth and the other Sol bodies may use premade textures from mod data instead.

## 1. What is there today

### 1.1 The system map

- `Pulsar4X.Client/Rendering/SystemMapRendering.cs` (`SystemMapRendering.Draw`): draws UI widgets, orbit rings, move icons, entity icons, body icons, the missile intercept overlay, selection extras and labels, each `Icon.Draw(renderer, camera)`, in that order. (Since the close-up fixes: UI widgets, the bodies' orbit rings, stars, bodies, the other orbit and move lines, then ships, missiles and beams; see Status.)
- The renderer is SDL3's 2D `SDL_Renderer` (`IMGUISDL/SDL3Window.cs`, `SDL.CreateWindowAndRenderer`). ImGui is drawn through the same renderer (`ImGuiSDL3Renderer.cs`, `SDL.RenderGeometry`). There is no OpenGL, no shader and no depth buffer anywhere; `Rendering/RendererFactory.cs` is a commented-out stub.
- `Rendering/Camera.cs`: a top-down orthographic camera; `ZoomLevel` is pixels per AU (1e-2 to 2.992e12). World X, Y go to screen; Z is ignored.
- **Ships** (`Rendering/Icons/ShipIcon.cs`): below 16 px of hull length a texture icon (`RenderTextureRotated`). From 16 px (`TrueScaleOutline.ShipMinLengthPx`) the true-scale hull cross-fades in: `HullMesh` (2D triangles over the hull outline with a per-vertex brightness that fakes a lit cylinder seen from above, cached per outline array), the outline, the external parts (`ExternalPartShape`), and armour breaches (`ArmorBreachMesh`). All through `SDL.RenderGeometry` with no texture. The data comes from `ShipView` (`HullOutlineM`, `HullLengthM`, `HullWidthM`, `ExternalParts`, `ArmorBreaches`), built in `GameEngine/Api/GameProjector.cs` (`WithHull`, cached per design layout).
- **Bodies** (`Rendering/Icons/SysBodyIcon.cs`): a filled disc in one colour (terrestrial `(0,100,100)`, "TODO: use minerals"), row by row with `SDL.RenderFillRects`; moons dimmed; asteroids a jagged polygon (`AsteroidShape`) in brown, seeded by entity id. The only input is `EntitySnapshot.Kind` (`BodyKind`) and the radius. No lighting, no rotation.
- **Textures**: `IMGUISDL/Textures.cs` (`CreateTexture` from raw pixels, `CreateTextureFromSurface`), `Extensions/ImageLoadingExtensions.cs` (`.bmp`/`.png` by name), `Rendering/TextureFilter.cs`. Image assets live in `Pulsar4X.Client/Resources/`. No planet images.
- Layers: `Pulsar4X.Client` sees only `Pulsar4X.Api` (no engine, no `Pulsar4X.Damage.Abstractions`). `Pulsar4X.Client.Host` sees the engine.

### 1.2 The 3D ship designer (branch `designer-3d`, read with `git show`)

- `Pulsar4X.Client.Host/Designer/Model3DView.cs` (widget: toolbar, orbit camera, canvas) on top of `Pulsar4X.Client.Host/DevTools/XRayRenderer.cs` (`XRayCamera`, `XRayRenderer`, `XRayOptions`, already on HEAD for the Hit Replay, ported from DamageSim3D's viewer, LGPL notice kept).
- It is a **CPU software rasteriser**: `System.Numerics` look-at and perspective, every vertex projected in C#, triangles sorted far to near (`OrderByDescending(Depth)`, painter's algorithm, per frame), pushed into an ImGui draw list (`AddTriangleFilled`). Hand-made back-face culling for part solids; one fixed light, flat Lambert `0.6 + 0.4·|n·L|`; alpha for the X-ray hull. No textures.
- Mesh: `ShipSceneBuilder.BuildForDesign(design, ModDataStore)` (`GameEngine/Damage/ShipSceneBuilder.cs`, about 3.7 ms) gives the DamageSim3D `ShipScene`. `DesignModel3D.Loft` makes a 16-segment ellipse ring per hull station (`scene.Hull.Stations`) plus end fans; `XRayRenderer.Tessellate` turns each `ZoneSolid3D` into triangles (Column a box or elliptic prism, Cylinder 16 sides, Sphere 8 rings, Bell profile rings). Colours: `CategoryColour` per part role, `ContentsColour`, `DamageColour`, `XRayHullColour`.
- Tessellation is cached per model instance; projection, sort and draw run every frame and allocate (`ToList()`).
- Commits: 45909c087 (ship designer), 98cfe1241 (component designer), deebf85f4 (colony site), 34186d1cd (autotest).

### 1.3 How bodies are drawn in the impact views

- **Impact cinematic globe** (`Pulsar4X.Client.Host/DevTools/ImpactCinematicRenderer.cs`): a log-polar mesh round the impact point, shaded per vertex on the CPU into an ImGui draw list. Colours are fixed constants (`Ocean`, `Shallow`, `Lowland`, `Upland`, `Bare`, `CraterFloor`, `Rim`, `Ejecta`, `Char`, `VeilCol`). The surface is `ImpactCinematicRenderer.Noise` (line ~1036): 24 sine waves in random directions seeded by a hash of the body name, with sea level from `Quantile(WaterShare)` over 2000 Fibonacci points, plus sin×sin detail near the camera. The only body inputs are `ImpactCinematic.BodyName` and `WaterShare` (`ColonyImpact.WaterShareOf`, `GameEngine/Colonies/Impact/ColonyImpact.cs:174`, hydrosphere extent / 100). A dry body is plain grey. `docs/plans/colony-impact.md` notes "the client has no planet texture".
- **3D colony site** (`ColonyImpact.ReplayModel`, line ~647): a flat grid of `ReplayPlate3D` ground plates (material `regolith`), lowered for the crater and for curvature (`ColonySurfacePatch.CurvatureDropM`); drawn by `XRayRenderer`.
- **Cross-section picture** (`GameEngine/DoomAsteroid/PlanetImpact/PlanetImpactPicture.cs`): software raster to PNG, Earth-only shells from `PlanetModel`.
- **What the damage engines get**: `ColonySceneBuilder.Build` gives a `ShipScene` with ground blocks `ground.regolith` and `ground.rock` (constants `RegolithM` 4, `RockM` 12, `RockUnderDigM` 8) and a `SceneEnvironment` from `SystemBodyInfoDB.Gravity`, `BaseTemperature` and `AtmosphereDB`. `EarthImpactSlice` / `AsteroidSceneBuilder` build water / regolith / rock layers for the doom asteroid. DamageSim3D's colony impact gets only radius and gravity (`ColonyImpactContext.ClosedForm`). `ColonySite3D.Ground` (`SiteGroundLayer`, `ColonySite3DBuilder.Build`) and `ColonySurfacePatch` (lat/lon on the body) are the natural hook points.

### 1.4 Body data that can drive a look

- `SystemBodyInfoDB`: `BodyType` (Terrestrial, GasGiant, IceGiant, DwarfPlanet, Moon, Asteroid, Comet …), `Albedo`, `Tectonics`, `AxialTilt`, `LengthOfDay`, `BaseTemperature`, `AtmosphericDust`, `RadiationLevel`, `Ocean`, `MagneticField`.
- `MassVolumeDB` (radius, density); `AtmosphereDB` (`Pressure`, `Hydrosphere`, `HydrosphereExtent`, `GreenhouseFactor`, `SurfaceTemperature`, `Composition`); `MineralsDB` (crust, mantle and seabed deposits).
- The Api already has `BodyView` (type, temperature, day length, axial tilt, tectonics) and `AtmosphereView` (pressure, hydrosphere extent, composition). Albedo and a seed are missing.
- Sol: `GameData/systems/sol/*.json`, one file per planet with its moons (`UniqueID` `mars`, `moon-phobos` …; Earth is `CoreIds.EarthBody`). The runtime entity does not keep its blueprint `UniqueID`; only `Name` survives.

## 2. Design

### 2.1 Rendering: stay on the SDL renderer, CPU-projected meshes

The map keeps its top-down camera and its `SDL_Renderer`. A model is a small mesh projected on the CPU (orthographic, looking straight down, with the model's own rotation), back faces culled, sorted far to near with `Array.Sort` on a reused key array (no LINQ, no per-frame allocation), and drawn with one `SDL.RenderGeometry` call per model: per-vertex colour for ships, per-vertex colour × texture with UVs for bodies. This is how ImGui and `HullMesh` already draw, so it needs no new library, no shader and no GL context, and works on every SDL backend.

Lighting is per vertex on the CPU from the direction to the system's star (the map knows the star's position), Lambert plus a small ambient, so a planet has a day and a night side and a ship is lit from the sun's side.

A GPU path (SDL3's GPU API, shaders, a depth buffer) is not in this plan; it is listed as a later option if profiling demands it (phase 8).

### 2.2 Shared geometry

`DesignModel3D.Loft` and `XRayRenderer.Tessellate` live in Client.Host (and `DesignModel3D` only on `designer-3d`). The map, in `Pulsar4X.Client`, cannot reach them or the `ShipScene`. So:
- New Api record `Mesh3D` (`Pulsar4X.Api`): `float[] Positions` (x,y,z metres, ship frame +X nose, +Y port, +Z up), `int[] Indices`, `byte[] Colours` (RGBA per vertex), `float[]? Uvs`, plus `LodLevel`. Pure data, so it can go over the wire later.
- New `GameEngine/Ships/Model3D/ShipMapModel.cs`: from `ShipSceneBuilder.BuildForDesign`, the hull loft (opaque, armour-coloured) and the **external** parts only (`ExternalPartShape` and the scene's external `ZoneSolid3D`s); internals are hidden by the hull and are skipped. Two levels: coarse (8 ring segments, parts as boxes) and fine (16 segments, true solids). The loft and tessellation code moves here from Client.Host so the designer, the Hit Replay and the map share one copy (the designer and X-ray keep calling it).
- `IGameClient.GetShipModel(designId, lod)` returns the `Mesh3D`, cached in the projector per design and layout (a `ConditionalWeakTable` keyed on the layout, as `HullOutlineCache` is). It is fetched once per design, not pushed in every snapshot.

### 2.3 Level of detail

Ships, by hull length on screen (constants in a new `Rendering/MapLod.cs`, next to `TrueScaleOutline`):

| Hull on screen | Drawn as |
|---|---|
| under 16 px | the icon (today) |
| 16–64 px | the flat `HullMesh` (today), now lit from the star instead of a fixed highlight |
| 64–256 px | coarse 3D model (about 300–800 triangles) |
| 256 px and up | fine 3D model (about 1,500–4,000 triangles) |

Each step cross-fades over the band from the threshold to 1.25× (as `TrueScaleOutline.Blend` does), so nothing pops. A 100 m ship reaches 64 px at about 1e11 px/AU, well inside the camera's range, so only a zoomed-in fleet ever pays for 3D.

Bodies, by disc radius on screen:

| Radius on screen | Drawn as |
|---|---|
| under 3 px | a dot in the body's mean colour (from the surface, not the fixed teal) |
| 3–48 px | a disc in the mean colour, with a lit and a dark half (terminator by star direction) drawn as a fan; no texture |
| 48–400 px | a textured sphere: 32 × 16 segments (about 1,000 triangles), texture 512 × 256 |
| 400 px and up | 64 × 32 segments (about 4,000 triangles), texture 2048 × 1024 (premade, or generated in the background) |

Asteroids keep the jagged polygon below 48 px and become a lumpy mesh (a sphere pushed in and out by the surface noise, seeded by entity id) above it. Gas and ice giants get bands (latitude noise) instead of terrain, and an atmosphere rim (a ring of alpha triangles) when `PressureAtm` is over about 0.01 (verify the threshold by eye).

Rotation: a body spins by its `DayLength` about an axis tilted by `AxialTiltDegrees`, from game time, so a paused map is still. Tidally locked moons follow from their day length.

### 2.4 The surface generator, shared with the damage sim

New, pure code with no engine or SDL dependency, in `Pulsar4X.Api/Surfaces/` so both the engine and the client can run it (question 2):
- `SphereNoise`: 3D gradient (simplex-type) noise and fBm sampled on the unit sphere, so there is no seam and no pole pinch. Written here, about 150 lines; no package.
- `BodySurfaceParams` (record): seed, body kind, radius, albedo, surface temperature, pressure, hydrosphere extent, tectonics, dust, and the main crust minerals (for tint). Built by the projector into a new `BodySurfaceView`; the seed is a hash of the game seed and the body's id (question 3).
- `BodySurface` (class, built once per params): `Sample(lat, lon)` gives height (m above datum), `SurfaceKind` (ocean, ice, rock, regolith, sand, vegetation-coloured lowland on a habitable body, lava on a hot young body), water depth and regolith depth. Sea level is the hydrosphere extent's quantile of the height field (the trick `ImpactCinematicRenderer.Noise` uses today). Ice where the temperature at that latitude is below 0 °C. Tint from albedo and crust minerals (iron oxide reddens, as on Mars).
- `BodySurfaceTexture.Fill(BodySurface, width, height, Span<byte> rgba)`: an equirectangular colour map (and a mean colour for the small LODs).

Users:
- **Map** (`SysBodyIcon` through a new `BodySurfaceCache` in `Pulsar4X.Client/Rendering`): fills textures on a background task, keyed by body and size, least-recently-used, capped (default 64 MB). Until a texture is ready the disc LOD is drawn.
- **Impact cinematic**: `ImpactCinematicRenderer.Noise` is replaced by `BodySurface.Sample`, so the globe looks like the map's body and has land, sea, ice and colour from the body instead of name-seeded sine waves.
- **Strike scenes**: `ColonySceneBuilder` and `ColonySite3DBuilder` read water depth and regolith depth at the colony's `ColonySurfacePatch` lat/lon instead of the fixed `RegolithM` 4 (rock stays as today). `EarthImpactSlice` reads ocean or land at the impact point. This changes damage results and `SceneHash`, so it is its own phase and its own question (question 4).

### 2.5 Premade textures in mod data

- A body blueprint gets an optional `Surface` block:
  `"Surface": { "Texture": "surfaces/earth-2048.png", "Mask": "surfaces/earth-landmask-2048.png", "Clouds": null }`
  Paths are relative to the system's folder, so Sol's files sit in `GameData/systems/sol/surfaces/`. Equirectangular, longitude 0 at the centre, north up.
- `SystemBodyBlueprint` reads it; `SystemBodyFactory` copies the resolved paths onto `SystemBodyInfoDB` (a new `SurfaceTexture`, `SurfaceMask`), since the entity keeps no blueprint id; `BodySurfaceView` carries them to the client. A mod overrides a body's look by overriding the blueprint, as for any other field.
- The client loads the PNG with the existing image code (`Textures.CreateTextureFromSurface`) into the same cache. A setting "Photo textures for known bodies" (default on) switches back to the generated look.
- **Mask feeds the generator**: when a body has a `Mask`, `BodySurface.Sample` takes ocean or land from it instead of the noise, so Earth's continents in the impact cinematic and in a strike scene are where the picture shows them, and Ellie lands in the sea or on land where the map says. Height and regolith still come from noise.
- First set: Mercury, Venus (cloud tops), Earth (with mask), Luna, Mars, Jupiter, Saturn, Uranus, Neptune; 2048 × 1024 PNG, about 1–3 MB each, about 20 MB in all (verify once the files are chosen). Only public-domain or CC-BY sources, with a `LICENSES` line each (question 5). Saturn's rings are a separate, later item.

### 2.6 Cost

All figures are estimates to be measured in phase 1 (verify):
- **Ship model**: build once per design (scene 3.7 ms plus loft and tessellation, about 1 ms), off the frame. Per frame per visible 3D ship: transform and light about 2,000 vertices (about 20 µs), sort about 1,500 triangle keys (about 50 µs), one `RenderGeometry`. Twenty 3D ships on screen is well under 2 ms. Ships under 64 px cost what they cost today.
- **Body texture**: 512 × 256 is 131 k samples of 6-octave noise, about 30–60 ms on one core, so generated on a background task and cached; 2048 × 1024 is about 16× that (0.5–1 s), only for a body that fills the screen, also background. A texture is 0.5 MB (512) or 8 MB (2048) of GPU memory. Sphere mesh: 1,000–4,000 triangles, transformed per frame (rotation), about 30 µs.
- **GPU**: SDL batches `RenderGeometry`; the triangle counts above are small next to what ImGui already sends. No shaders, nothing for the GPU to compile.
- **Saves and the server**: nothing is stored. The generator is a pure function of the params, so no save change; the premade paths are mod data.

## 3. Phases

Each phase is shippable on its own and has a dev autotest screenshot (as `--dev-autotest-*` does today).

1. **Lit discs** (1 day). `BodyView` gains albedo; `SysBodyIcon` colours a body from type, albedo, temperature and hydrosphere (a small colour rule, no noise) and draws the lit and dark halves toward the star. Measure the map's frame time before and after (the profile markers in `SystemMapRendering` already exist). Tests: colour rule, terminator direction.
2. **Surface generator** (2 days). `SphereNoise`, `BodySurfaceParams`, `BodySurface`, `BodySurfaceTexture` in `Pulsar4X.Api/Surfaces/`; `BodySurfaceView` from the projector. Tests: deterministic for a seed, sea share matches hydrosphere extent within 2 %, no seam at longitude ±180°, ice where cold, a dry body has no sea.
3. **Textured spinning spheres on the map** (2–3 days). Sphere mesh with UVs, rotation from day length and tilt, `BodySurfaceCache` with background fill, LOD table, atmosphere rim, gas giant bands, lumpy asteroids. Tests: LOD picks, cache eviction, UV seam duplication; dev autotest shot of Earth, Mars, Jupiter and an asteroid.
4. **The impact cinematic uses the surface** (1 day). Replace `ImpactCinematicRenderer.Noise`. Visual only; no damage change. Re-run `--dev-autotest-doom-impact` and compare shots.
5. **Premade Sol textures** (1–2 days, plus finding the images). `Surface` block, `SystemBodyInfoDB` fields, view, loader, setting, mask into `BodySurface`. Tests: blueprint loads the paths, a missing file falls back to generated with a log line, Earth's mask puts (0°, 0°) at sea and (48.9° N, 2.3° E) on land (verify).
6. **Ships in 3D on the map** (2–3 days). `Mesh3D`, `ShipMapModel` (loft and tessellation moved out of Client.Host; needs `designer-3d` merged or its loft lifted), `IGameClient.GetShipModel`, `ShipModelRenderer` in `Pulsar4X.Client/Rendering`, cross-fade in `ShipIcon`. Tests: mesh per design is cached, coarse under fine in triangle count, a ship's projected bounds match `HullLengthM` and `HullWidthM` within a pixel; shot of the Sol Flashpoint fleet at Ceres.
7. **Strike scenes read the surface** (1–2 days). `ColonySceneBuilder`, `ColonySite3DBuilder` and `EarthImpactSlice` read water and regolith depth at the site. Damage results and scene hashes change; re-run the colony impact, ground strike and doom asteroid tests and record the new numbers.
8. **Later, only if needed**: damage shown on the 3D hull (breaches as darkened plates, lost externals) (1–2 days); an SDL3 GPU-API path with a depth buffer if many 3D models must be drawn at once (1–2 weeks); Saturn's rings; clouds that move.

## 4. Questions for Jon

1. **Camera.** Keep the map top-down, with models seen from straight above and lit from the star? Or tilt the models (or the whole map) so they read as 3D? Default: top-down, lit; a tilt is a later setting.
2. **Where the generator lives.** `Pulsar4X.Api/Surfaces/` (pure code both sides already reference), a new small project, or the engine with pixels sent through the Api? Default: `Pulsar4X.Api/Surfaces/`.
3. **Seed.** A hash of the game seed and the body id (each new game's Mars differs a little), or of the body's name only (Mars always looks the same, and Sol bodies match the premade textures' style better)? Default: name for Sol bodies (they have premade textures anyway), game seed and id for generated systems.
4. **Should strike scenes read the generated surface** (phase 7)? It changes damage results: a colony on a deep regolith plain or by the sea takes a strike differently. Default: yes, water and regolith depth only, after phases 1–6 are played.
5. **Premade textures.** Which source, what size, and is about 20 MB in the repo fine? Default: public-domain NASA/USGS maps (verify the licence of each), 2048 × 1024 PNG, nine bodies, in `GameData/systems/sol/surfaces/`, with the generated look as fallback and a setting to prefer it.
6. **Earth's land mask drives impacts** (Ellie lands where the picture shows sea or land)? Default: yes, once phase 5 is in.
7. **Ship colours on the map.** Neutral hull coloured by armour material and tinted by faction, external parts in muted category colours? Or the designer's full category colours? Default: the first.
8. **CPU path only.** Default: yes; the GPU API only if phase 6's frame time says so.
9. **`designer-3d` first?** Phase 6 needs its loft. Default: merge `designer-3d` before phase 6; phases 1–5 do not need it.

## 5. Defaults used in this plan

- No game code is changed by this plan; every phase above is unbuilt.
- The 64 MB texture cache, the LOD pixel thresholds, the 0.01 atm rim threshold and every timing are first guesses, to be tuned when built (verify).
- Texture sizes 512 and 2048, equirectangular, longitude 0 at the centre.
- Internal ship parts are never drawn on the map (the X-ray stays in Hit Replay and the designer).
- Body geometry stays a sphere (or a lumpy sphere for asteroids); no terrain relief on the map's planets, only colour.

## 2.7 Camera tilt (Jon, 2026-12-17)

When the map is zoomed in far enough to show 3D detail, the camera tilts lower, smoothly with zoom, and returns to straight top-down when zoomed out. Gameplay stays 2D: nothing new in game state, a view effect only. `Camera.TiltRad` comes from `ZoomLevel` (a smoothstep between two zooms tied to the 3D LOD thresholds); world points stay on z = 0; the world-to-screen transform tilts about the camera's focus and screen-to-world inverts onto z = 0, so picking and orders still land. The 3D models use the same view direction. A setting turns it off.

## Build log

- Phase 1 (lit discs): built on `map-3d`.
- Phase 2 (surface generator): built. `Pulsar4X.Api/Surfaces/` (`SphereNoise`, `BodySurfaceParams`, `BodySurface`, `BodySurfaceTexture`), `BodySurfaceView` from the projector, `GameEngine/Galaxy/BodySurfaces.cs` (params and a cached surface for engine readers). `SystemBodyInfoDB.FromBlueprint` marks blueprint bodies (seeded by name). The iron tint reads the crust deposits, which a "random" blueprint body rolls per game, so Mars's redness can differ a little between games.
- Phase 3 (textured spinning spheres): built. `MapLod` (dot under 3 px, lit disc to 48, 32-segment sphere with a 512 texture to 400, 64 segments and 2048 above), `SphereMesh` (seam column duplicated, lumpy radii for small bodies), `SphereDrawer` (CPU transform, per-vertex light from the star, back faces dropped, one `RenderGeometry`; lumpy bodies also sorted far to near; atmosphere rim), `BodySurfaceCache` (surfaces, mean colours, textures filled on a background task and kept least-recently-used under 64 MB). Discs and dots take the surface's mean colour. A body wider than 20,000 px is filled row by row in the lit colour of the ground under the window's middle. Bodies switch LOD without a cross-fade (the lit disc and the sphere match closely at 48 px).
- Camera tilt: built (own commit). `Camera.TiltRad`: 0 up to 1e6 px/AU (about where Earth becomes a sphere), a smoothstep in log zoom to 55° at 1e8 px/AU (first guesses). Orthographic: the tilt shortens the map's Y on screen by cos(tilt) about the window's middle, so orbit rings are ellipses, spheres stay circles, and `WorldCoordinate_m` inverts it exactly onto z = 0 (clicks, drags and orders unchanged). Zooming keeps the point under the mouse across the tilt ramp. Spheres and the lit disc use the same view direction; flat true-scale hulls and missile outlines are shortened in Y too. Setting "Tilt the Map When Zoomed In" (`GameSettings.MapAutoTilt`, default on). Not tilted: SOI circles of the orbit-order widget, the galactic map (its zooms stay below the ramp).
- Phase 4 (the impact cinematic reads the surface): built. `ImpactCinematic.Surface` and `.Patch` (from `ColonyImpact.SurfaceOf` and the colony's or impact point's `ColonySurfacePatch`); the globe samples `BodySurface` at each mesh point (the cinematic's east, north, up turned into the body's frame), keeping the close-in sine detail as a brightness ripple. Without a surface the old name-seeded globe is drawn. The patch's latitude and longitude are in the system frame (the game models no spin axis), so the cinematic's Earth does not line up with the map's turning globe. Until Earth's land mask is in (phase 5), the generated sea can lie under a colony (Earth HQ in the doom asteroid run).
- Phase 5 (premade Sol textures): pipeline built, pictures not in (no web access in the job; the list of files and sources is `GameData/systems/sol/surfaces/README.md`, all to verify). A body blueprint's `Surface` block (`Texture`, `Mask`, `Clouds` reserved) is resolved against the data file's folder by the mod loader and kept on `SystemBodyInfoDB` (`SurfaceTexture`, `SurfaceMask`), sent in `BodySurfaceView`. The map draws the picture on the fine sphere when "Photo Textures for Known Bodies" (`GameSettings.MapPhotoTextures`, default on) is set, and falls back to the generated look with one log line per missing file. Earth's land mask (`SurfaceMask`, a small grey PNG reader in the Api, sea where grey < 128) decides land and sea in `BodySurface` for the map, the cinematic and engine readers.
- Phase 6 (ships in 3D on the map): built. The designers' loft (`DesignModel3D`, now in `GameEngine/Damage`, with a side count) and the X-ray renderer's solid tessellation (`SolidMeshes.Tessellate`, lifted out of `XRayRenderer`, with a side count) are shared. `ShipMapModels` builds a `ShipMapModel` per design layout (cached): the hull, and the parts that show outside it (the same slots as `ShipExternalParts`), part triangles wholly inside the hull dropped; coarse = 8-sided hull and each part as one box (470 to 1,000 triangles for the Expanse designs), fine = 16-sided hull and the parts at 8 sides (2,900 to 9,200). `IGameServer`/`IGameClient.GetShipModel` hand it to the client; `ShipModelCache` asks once per hull outline array on a background task. `ShipModelRenderer` turns, tilts (the camera's tilt), lights (nearest star plus a little from the camera's side), drops back faces, sorts and draws in one `RenderGeometry`. `ShipIcon`: from 64 px of hull length the model fades in over the flat hull (fully in at 80 px, then the flat fill is no longer drawn; the outline and armour breaches stay), fine from 256 px, only for a ship on screen. Hull colour from the armour's new `MapColour` in basemod (`armor.json`), leaned 30 % toward the owner's tint; parts in the flat map's muted part colours.
- Phase 7a (colony ground reads the surface): built, its own commit. `ColonySceneBuilder.RegolithAt(colony)` is the regolith of the body's generated surface at the colony's place (clamped to 0.5 to 30 m, verify), used by the colony's side scene, the ground-strike site, the impact section and the 3D site (`ColonySite3DBuilder`) instead of the fixed 4 m; water is not read (a colony stands on land). The layout screen's side view keeps 4 m. Quickstart Earth HQ: regolith 4 to 2 m (it lies in the generated sea until Earth's mask is in, so it gets seabed sediment), scene hash 282050ea29d3dd53 to 9c93b2b5a9caefbe; colony impact runs (10 m dry: 26 destroyed, 6,243 killed; 50 m: 17, 2,150; 200 m: 32, 8,000) and the simple engine's strikes unchanged.
- Phase 7b (the doom asteroid's Earth slice reads the sea): built, its own commit. `EarthImpactSlice.OceanAt(surface, up)` is the generated surface's water depth at the impact point (the strike's `ImpactUp`; 0 on land, the old 4,000 m without a surface); `DoomAsteroidProcessor` builds and resolves the slice with it (no ocean layer on land; sediment 1 km and crust 25 km stay). The default sea keeps the hash `earth-impact-slice:v2`; another gets `:ocean<N>m`. Simple engine, same rock: 4,000 m sea, ocean.3 to 0.921; the 2,832 m under quickstart Earth HQ, ocean.3 to 0.888; on land, sediment.3 to 0.808.
- Close-up fixes (branch map-fixes, 17 Dec 2026): (1) no facets: a round body from 200 px radius on screen (`MapLod.PatchMinPx`) is a `SpherePatch`, a grid of 8 px cells over the part of the disc in the window, each point taken back onto the sphere for its texture coordinate and light (texture wrap in u across longitude 180); below that the mesh has 32, 64 or 128 segments by radius. (2) Draw order: bodies' orbit rings and stars, bodies, then ship and missile lines and ships on top (everything lies in one plane and the view is orthographic, so a ship over a disc is in front of it). (3) A body past `HugeRadiusPx` (20,000 px) is a patch too, so Earth at a ship's zoom shows its photo or generated surface; the flat fill is gone; where a texel is over 2 px on screen a fine value-noise grain in the body frame (about ±10 %) stands in for detail; the grid is rebuilt only when its inputs change. (4) Spheres light through `SphereDrawer.Shade`: night 0.30, a 0.15 twilight past the terminator, an ease-out rise to full sun; small discs keep plain Lambert. (5) The large grey round patch in the Warp Tech Start earthship shots was Greenland's ice sheet in the Blue Marble photo, dimmed by the old lighting near the terminator, not a rendering bug.
- Comets (branch comets-1218, 18 Dec 2026): a comet (`BodyKind.Comet`) gets a coma and two tails under its nucleus (`CometTail`, drawn by `SysBodyIcon`, additive `RenderGeometry`, three calls per comet): a pale green coma, a straight blue ion tail straight away from the nearest star (`MapLight.NearestStar`), and a wider, paler dust tail bending back against the motion (the side set by the orbit's inclination, so Halley's retrograde orbit bends the other way). `CometTail.Activity` is 1 inside 1.5 AU of the star, a smoothstep down to 0 at 5 AU; it scales the true lengths (ion 0.3 AU, dust 0.15 AU, coma 100,000 km) and the brightness. On screen the tails are never shorter than 70 and 45 px and the coma 14 px (times the activity), so they read at system zoom; they are capped at three window diagonals, the coma at 60 px or three nucleus radii. The coma goes over a nucleus drawn under 12 px (a dot, so the head glows) and under a bigger one. Up close the nucleus is the lumpy small-body sphere it already was. Visual only. Autotest `--dev-autotest-comets`; tests `CometTailTests`.
- Earth detail (branch earthdetail-1218, 18 Dec 2026): an Earth-like body (`CloudField.Has`: rocky, some water, 0.3 to 10 atm) gets clouds close up, and a body with a land/sea mask a fine coastline; both only where the map-zoom detail tile shows (`SysBodyIcon.DetailTileWeight` above 0, so a body whole on screen is unchanged). `CloudField`: seeded per body, a domain-warped fBm stretched east-west with latitude bands; a whole-sphere 2048 cloud texture (`BodySurfaceCache.Key.Clouds`) drawn by `SpherePatch` over the ground at the detail weight, and the same field with extra octaves baked into the detail tile, where each octave halves the edge width (sharp, wispy edges; thin and see-through at the edge, thicker inward). `CoastField`: the mask smoothed (1-4-6-4-1) and read between pixels, each pixel kept on its side at its centre, then seeded fractal noise from twelve mask pixels down to the tile's texels (each octave 0.7 of the last: gentle at a mask pixel, rougher closer in) moves the coast by up to about a pixel (`Amplitude` 0.42 of the 0-to-1 field, so ground two or three pixels from a coast never changes side). `EarthDetail`: 1024-texel tiles at most ±32° of latitude (`MaxHalfDeg`; a wider tile's longitude texels show as steps along a sharp coast) for the generated look (`BodySurface` built over `CoastField.Detailed` as its mask) and for Sol's photo Earth (each texel coloured from the picture's pixels on its own side of the mask, then clouds); the picture's pixels and the coast field load once in the background. `SpherePatch` leaves out the surface, cloud and old-tile passes when the new tile is opaque over the whole grid (the same picture, less work close up). Visual only. Autotest `--dev-autotest-earth-detail`; tests `EarthDetailTests`.
- Camera eye and near plane (branch fix/map-camera-planet-occlusion, 20 Dec 2026): tilted, a planet nearer the viewer than a zoomed-in ship was drawn over it even when, for a camera that close to the ship, the planet is behind the eye. `Camera.EyeDistance_m` puts the eye toward the viewer at the window's height in metres over 2·tan(30°) (a 60° view), so it comes in with the zoom; the near plane is 5 % of that in front of it. `Camera.SphereBehindEye` / `IsBehindCamera`: a sphere is behind the camera when its centre's view depth is at or past the near plane, or when it covers the camera's point on screen and its side facing the viewer there is at or past the near plane; never untilted, never a body the camera's point is inside. `SystemMapRendering.DrawByDepth` leaves such stars and bodies out (and does not split ship lines at them). The switch is a pop at the threshold (no fade). Draw only: clicks, orders and saves unchanged. Tests `MapCameraOcclusionTests`.
