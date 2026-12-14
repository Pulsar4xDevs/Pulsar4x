# Doom asteroid and SandSim

Branch `doom-asteroid`, built 2026-12-14 (Jon away; choices below are defaults, flagged for review).

Jon's idea: in single-player games a rock is on course for Earth decades out. The player detects it and destroys it.
SandSim models both the weapons on the rock and the rock hitting Earth. A survey of it finds alien tech, which shows it was put on that course on purpose.

## What is built

| Piece | Where | What it does |
|---|---|---|
| Spawn | `Galaxy/AsteroidFactory.CreateDoomAsteroid` | The old `CreateAsteroid` (a 1-year "Ellie", velocity +X 40 km/s) and the unused `CreateAsteroid4` are replaced. The orbit is built backward from the impact. On the impact date the rock is at the target's centre, moving at the target's velocity plus 12 km/s outward and 5 km/s ahead. For Earth that gives a bound Apollo-type orbit (a ≈ 2.1 AU, e ≈ 0.5) and ~17 km/s at entry once Earth's escape speed is added. 1.5e12 kg, 500 m radius. |
| Toggle | `GameSetup.Create` | It is the existing **End-of-life start** checkbox (`EleStart`). It is skipped on random starts, as before. Years to impact: `NewGameOptions.DoomAsteroidYears`, default 50 (`AsteroidFactory.DefaultDoomYears`). The UI has no field for it yet. |
| State | `DoomAsteroid/DoomsdayAsteroidDB` | Target, predicted impact, mass/radius, Q*D, energy delivered, Δv, state (Inbound / Deflected / Shattered / Impacted), impact-site health and engine blob, alien device, factions that found it. |
| Scan | `DoomAsteroid/DoomAsteroidScan`, hooked in `GeoSurveyProcessor` | Finishing any geo-survey level of the rock (it has a `GeoSurveyableDB`, 500 points) records the find for that faction. It publishes `EventType.AlienTechDiscovered` with the story text, and the surveying ship's captain reports it on officer comms. `HasAlienTechLead(doom, faction)` is the hook for a research lead. |
| Officer comms | `DoomAsteroid/DoomAsteroidComms` | Detection (`DetectedBy`: a sensor contact, or within 0.5 AU of a faction colony or sensor), the 10- and 1-year countdown, the alien-core find, and the deflected, shattered and impact outcomes are each posted once per faction. See [doom-asteroid-comms.md](doom-asteroid-comms.md). |
| Weapon hits | `DamageQueue.Add` → `DoomAsteroidDamage.Apply` | A hit on an entity with `DoomsdayAsteroidDB` (kinetic salvo, beam, missile sink, anything using `DamageQueue` / `ResolveAndApply`) goes to the asteroid path. It is resolved through `DamageService.ResolveBody` after the ships in the queue. |
| Site scene | `DoomAsteroid/AsteroidSceneBuilder` | 32 × 32 m cut through the face, 4 m deep. 8 × 8 tiles, one slot each: a regolith skin, rock, 3 iron and 4 ice pockets, and the alien core (2 × 2 tiles, 12–20 m down). Keys are `regolith`, `rock`, `iron`, `water`, and `composite:titanium=0.600\|tungsten=0.400`. SandSim already maps all of them, so `lib/SandSim` is unchanged. |
| Body resolve | `Damage/DamageService.ResolveBody`, `Damage/BodyDamage.cs` | Resolves a non-ship scene. Engine choice, simple fallback (missing caps, throw, timeout, Failed) and watchdog work as for ships, and the replay goes in `Replays` with named slots. Nothing is applied to an entity: the caller keeps the health. |
| Earth impact | `DoomAsteroid/EarthImpactSlice`, `DoomAsteroidProcessor` | Hourly check. When an inbound rock reaches its date, or comes within the target's radius, it impacts. The slice is resolved with a Hit Replay and `DoomAsteroidImpact` is published with the megatons. `DoomAsteroidProcessor.Impact(entity)` is the dev trigger. The DebugWindow shows the state with **Scan for alien tech** and **Impact now** buttons. |

New event types (appended): `AlienTechDiscovered`, `DoomAsteroidAverted`, `DoomAsteroidImpact`. None of them pauses the game by default.

## How a hit changes the whole rock

SandSim only sees the 32 m site. The 1 km rock takes three numbers from each batch (`DoomAsteroidDamage.ApplyResult`):

1. **Mass.** Each slot loses slot mass × health lost. That mass leaves the rock.
2. **Integrity** = 1 − E_absorbed / (Q*D × mass). Q*D is 1e3 J/kg (Benz & Asphaug; Jutzi et al. for a ~1 km rubble pile). The rock is **Shattered** at 0. E_absorbed is the hit's full energy times the share the engine says was kept (delivered − reflected − escaped, when the engine reports energy).
3. **Deflection.** Δp = Σ slug m·v × β (β = 3.6, DART) + √(2 × 0.1 × E_absorbed × m_excavated) (ejecta push). Δv = Δp / mass. Predicted miss = 3 × Δv × time left (along-track drift). The rock is **Deflected** once the miss passes 1.5 target radii.

Scale check with the defaults:
- A 50 kg railgun slug at 15 km/s carves ~390 t from the site. On the whole rock that is nothing.
- 1 Mt (4.2e15 J) is about 3 × Q*D × M, so one strategic nuke shatters it.
- A 50 t kinetic impactor at 20 km/s gives Δv ≈ 2.4 mm/s. Fifty years out, that is a miss of ~11,000 km, so the rock is deflected. Twenty years out it is about 4,500 km, which is still short of 1.5 Earth radii.

## Optimisation and scaling (the knobs)

**Asteroid site.**
- `AsteroidSceneBuilder.SiteEnergyCapJ` = 1e10 J. A bigger hit is scaled down to this for the site only: slug mass, burst yield or beam energy. The whole-rock numbers above use the uncapped energy. Without the cap, a 1 Mt blast ran SandSim into the 30 s watchdog and fell back to simple.
- Measured times: ~0.7–0.9 s for a 50 kg slug, ~0.7 s for a capped megaton.
- Every hit is turned to arrive head-on on the face (`ToSiteFrame`). Its offset across its line of travel becomes its place along the face.
- The site layout is fixed, so every doom asteroid has the same scene hash. Bump `LayoutVersion` when you change it.

**Earth slice.**
- `LengthScale` = 1/500: 60 km wide × 30 km deep becomes 120 m × 60 m. The layers are 4 km of ocean (`water`), 1 km of sediment (`regolith`) and 25 km of crust (`rock`), 8 strips across.
- The impactor keeps its density and impact speed. Its radius becomes 1 m and its mass 12 t (M × scale³). That is 1.75e12 J against the real ~2e20 J (~50,000 Mt).
- In the strength regime, crater size scales with length, so the model crater × 500 is a first guess at the real one. Gravity-regime scaling (π-groups, Holsapple) is the better rule for a 1 km impactor and is not done.
- Measured time is ~3.0–3.6 s, on a 177 × 347 keyframe grid. That is above the 1–2 s target.
- SandSim sizes its grid from the projectile, so `CellHintM` changed nothing: 0.3 and 0.4 gave the same grid. A 1/1000 scale was no faster (3.2 s, 214 × 414).
- Ways to get under 2 s:
  - pass SandSim speed options through `DamageEngineOptions` (engine-specific; see the plugin's NOTES.md);
  - shrink `WidthRealM`;
  - reduce `particlesAcrossProjectile` in the plugin (its repo, not here).
- **Not modelled:** the atmosphere (SandSim's `air` is a gas mixture and was not tried, for cost), gravity, and starting the ocean as liquid. The slice's `water` profile sits at 273 K, and SandSim may treat it as ice.

## Open for Jon

1. **What the impact does.** Today it is only an event and a replay. Colony population, infrastructure and the end of the game are not touched. How bad should Earth's state be after an impact, and does the game end?
2. **Detection.** The rock has an empty `SensorProfileDB`, so it is as hard to see as any small body. For officer comms a simple range check stands in: within 0.5 AU of a colony or sensor ([doom-asteroid-comms.md](doom-asteroid-comms.md)). Should Earth start with a warning, or must the player find it?
3. **Targeting.** Weapon hits on it are routed and tested. `SetTargetFireControlOrder` takes any sensor contact, so the engine should let a ship target it. Not checked in game: whether the fire control UI lists it, and whether the rock is ever a sensor contact (see 2).
4. **The alien tech lead.** It is recorded per faction (`AlienTechFoundBy`), and the surveying captain reports it on comms. No tech is unlocked, because there is no basemod alien tech to point at. Should finding it unlock a tech (data edit in basemod), give research points, or start a follow-up thread?
5. **Is the alien core still steering?** Destroying its slot sets `AlienCoreDestroyed` and logs it, with no other effect. One idea: while the core is intact it corrects small deflections, so a deflection only holds once the core is dead.
6. **Halt on events.** Should `AlienTechDiscovered` and `DoomAsteroidImpact` pause the game by default?
7. **Shattered pieces.** A shattered rock keeps its entity and orbit and just stops being a threat. The damage-system plan's "spawn sub-bodies" idea is not built.
8. **Numbers.** Q*D, β, the 1.5-radius miss and the site cap are all placeholders for tuning.

## Tests

`Pulsar4X.Tests/DoomAsteroidTests.cs`: the 50-year intercept, the survey finding the core once, the site's materials, a SandSim slug with a replay, a SandSim megaton that shatters the rock inside the time limit, an early impactor deflecting it, the impact trigger with a replay, and the SandSim Earth slice with a replay.
