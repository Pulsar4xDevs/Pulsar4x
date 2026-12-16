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
| Officer comms | `DoomAsteroid/DoomAsteroidComms` | Detection (`DetectedBy`: a sensor contact on its reflected sunlight, [sensor-rework.md](sensor-rework.md)), the 10- and 1-year countdown, the alien-core find, and the deflected, shattered and impact outcomes are each posted once per faction. See [doom-asteroid-comms.md](doom-asteroid-comms.md). |
| Weapon hits | `DamageQueue.Add` → `DoomAsteroidDamage.Apply` | A hit on an entity with `DoomsdayAsteroidDB` (kinetic salvo, beam, missile sink, anything using `DamageQueue` / `ResolveAndApply`) goes to the asteroid path. It is resolved through `DamageService.ResolveBody` after the ships in the queue. |
| Site scene | `DoomAsteroid/AsteroidSceneBuilder` | 32 × 32 m cut through the face, 4 m deep. 8 × 8 tiles, one slot each: a regolith skin, rock, 3 iron and 4 ice pockets, and the alien core (2 × 2 tiles, 12–20 m down). Keys are `regolith`, `rock`, `iron`, `water`, and `composite:titanium=0.600\|tungsten=0.400`. SandSim already maps all of them, so `lib/SandSim` is unchanged. |
| Body resolve | `Damage/DamageService.ResolveBody`, `Damage/BodyDamage.cs` | Resolves a non-ship scene. Engine choice, simple fallback (missing caps, throw, timeout, Failed) and watchdog work as for ships, and the replay goes in `Replays` with named slots. Nothing is applied to an entity: the caller keeps the health. |
| Earth impact | `DoomAsteroid/EarthImpactSlice`, `DoomAsteroidProcessor` | Hourly check. When an inbound rock reaches its date, or comes within the target's radius, it impacts. The slice (DamageSim3D's ground impact and cross-section) is kept as a Hit Replay and `DoomAsteroidImpact` is published with the megatons. `DoomAsteroidProcessor.Impact(entity)` is the dev trigger. The DebugWindow shows the state with **Scan for alien tech** and **Impact now** buttons. |

New event types (appended): `AlienTechDiscovered`, `DoomAsteroidAverted`, `DoomAsteroidImpact`. None of them pauses the game by default.

## How a hit changes the whole rock

The engine only sees the 32 m site: it gives the crater picture, the Hit Replay and the alien core's slot; its result does not
change the rock. Since 17 Dec 2026 the
whole 1 km rock is DamageSim3D's body scene, `AsteroidHit.Resolve` (`DoomAsteroidDamage.ApplyToRock`, docs/body-scenes.md in
DamageSim3D). Each hit as fired is resolved on the rock as it now is:

- **The rock** (`DoomAsteroidDamage.BodyOf`): a sphere of the mass it has left, at the bulk density of its first mass and radius
  (2,865 kg/m³ by default), a rubble pile of porosity 0.3 and cohesion 100 Pa (Pulsar's choices, verify), with the rock's own
  Q*D (`DisruptionEnergyJPerKg`, 1e3 J/kg; DamageSim3D's Benz & Asphaug basalt law would give about 270 J/kg).
- **The hit** (`DoomAsteroidDamage.HitOf`), head-on: a round is a kinetic impactor (with a filler, a missile bursting at contact);
  a blast of 1 kt or more is nuclear, a smaller one chemical, at its stand-off; a beam is a contact charge of its energy
  (rock reflects little). The whole-rock line goes into the site's Hit Replay summary.
- **Mass** lost for good: DamageSim3D's escaping ejecta, blow-off or disruption share.
- **Integrity** = 1 − E_coupled / (Q*D × mass), E_coupled summed over the hits. The rock is **Shattered** at 0 (one hit at or above
  Q*D does that).
- **Deflection.** Δv is DamageSim3D's (β and the ejecta recoil of a crater, the blow-off of a stand-off burst), summed along the
  track. Predicted miss = 3 × Δv × time left (along-track drift). The rock is **Deflected** once the miss passes 1.5 target radii.

Scale check with the defaults:
- A 50 kg railgun slug at 15 km/s: a 11 m crater, 390 t lost. On the whole rock that is nothing.
- 1 Mt (4.2e15 J) at contact: Q = 1.4 Q*D, Disrupted, so one strategic nuke shatters it. 1 Mt 100 m off the surface: Intact,
  15 mm/s, a miss of about 70,000 km from 50 years out.
- A 50 t kinetic impactor at 20 km/s: β 2.3, Δv 1.5 mm/s, a miss of about 7,200 km from 50 years out: short of 1.5 Earth radii
  (it was β 3.6 and about 11,000 km before DamageSim3D). 100 t: 3.1 mm/s, about 14,500 km, deflected.

## Optimisation and scaling (the knobs)

**Asteroid site.**
- `AsteroidSceneBuilder.SiteEnergyCapJ` = 1e10 J. A bigger hit is scaled down to this for the site only: slug mass, burst yield or beam energy. The whole-rock numbers above use the uncapped energy. Without the cap, a 1 Mt blast ran SandSim into the 30 s watchdog and fell back to simple.
- Measured times: ~0.7–0.9 s for a 50 kg slug, ~0.7 s for a capped megaton.
- Every hit is turned to arrive head-on on the face (`ToSiteFrame`). Its offset across its line of travel becomes its place along the face.
- The site layout is fixed, so every doom asteroid has the same scene hash. Bump `LayoutVersion` when you change it.

**Earth slice.** Since 17 Dec 2026 it is DamageSim3D's body scenes 2 and 3, not a damage engine run (`EarthImpactSlice.Section`):
- `GroundImpact.Resolve` (Collins et al. 2005, closed form, microseconds) for the rock the strike says reaches the ground (after the
  air), at its angle and from its side, on 2,500 kg/m³ rock (the colony model's) under the target's gravity and radius. The sea over
  the impact point is the generated surface's (`OceanAt`; 4 km without a surface; none on land); it slows the rock (Collins' drag,
  C_D 2) and the crater is drawn refilled. The bedrock's top is the regolith of the same point.
- `ImpactCrossSection.Build` draws it as a `CraterSection` (256 × 128 cells: air, fireball, blast dome, water, ejecta, fallback,
  melt, fractured rock, bedrock, regolith), carried on the strike's cinematic (`ImpactCinematic.Section`) and shown in the doom
  replay's Section tab.
- Numbers: the default 1 km rock (1.5e12 kg) at 17.15 km/s and 45° on land: final crater 14.2 km across and 887 m deep, rim 287 m.
  Under 4 km of sea it reaches the floor at 46 m/s and the floor's crater is 0.96 km across (DamageSim3D has no water crater or wave).
  The colony model (the strike's casualties) does not see the sea.
- The old slice (1:500, 60 km × 30 km of ocean, sediment and crust, about 3 s in SandSim, the strength-regime crater × 500 as a guess
  at the real one) is gone. `OceanRealM`, `SedimentRealM` and `CrustRealM` stay for the whole-planet model.

## Open for Jon

1. **What the impact does.** Today it is only an event and a replay. Colony population, infrastructure and the end of the game are not touched. How bad should Earth's state be after an impact, and does the game end?
2. **Detection.** Since 2026-12-14 the rock reflects sunlight (albedo 0.1) and becomes a normal sensor contact. Earth's scanner first sees a 50-year rock about 15 years in ([sensor-rework.md](sensor-rework.md)). Should Earth start with a warning, or must the player find it?
3. **Targeting.** Weapon hits on it are routed and tested. `SetTargetFireControlOrder` takes any sensor contact, so the engine should let a ship target it. It is now a sensor contact once seen (see 2). Not checked in game: whether the fire control UI lists it.
4. **The alien tech lead.** It is recorded per faction (`AlienTechFoundBy`), and the surveying captain reports it on comms. No tech is unlocked, because there is no basemod alien tech to point at. Should finding it unlock a tech (data edit in basemod), give research points, or start a follow-up thread?
5. **Is the alien core still steering?** Destroying its slot sets `AlienCoreDestroyed` and logs it, with no other effect. One idea: while the core is intact it corrects small deflections, so a deflection only holds once the core is dead.
6. **Halt on events.** Should `AlienTechDiscovered` and `DoomAsteroidImpact` pause the game by default?
7. **Shattered pieces.** A shattered rock keeps its entity and orbit and just stops being a threat. The damage-system plan's "spawn sub-bodies" idea is not built.
8. **Numbers.** Q*D, the rock's porosity and cohesion, the 1.5-radius miss and the site cap are all placeholders for tuning (β is now DamageSim3D's).

## Tests

`Pulsar4X.Tests/DoomAsteroidTests.cs`: the 50-year intercept, the survey finding the core once, the site's materials, a SandSim slug with a replay, a SandSim megaton that shatters the rock inside the time limit, an early impactor deflecting it, a megaton stand-off burst pushing it aside, the impact trigger with a replay, and the impact replay's cut through the crater. `StrikeSurfaceTests.EarthSlice_HasTheSeaOfTheImpactPoint_NoneOnLand`: the sea slows the rock.
