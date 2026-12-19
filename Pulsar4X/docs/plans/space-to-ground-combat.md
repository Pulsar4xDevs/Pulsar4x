# Space-to-ground combat

Branch `space-ground` (off DamageBranch), December 2026. Ships in orbit strike a colony's installations and people, and a colony with weapon installations fires back. A first playable slice is built (see "As built"). The rest of this file is the design it follows and what is left.

## What was there before

- **Weapons and fire control.**
  - A fire control's target is any `Entity` (`FireControlAbilityState.Target`).
  - `GenericFiringWeaponsProcessor` fires each assigned weapon through its `IFireWeaponInstr`:
    - Kinetic guns fire a `KineticSalvoDB` that lands as `KineticHit`s.
    - Beams fire a `BeamInfoDB` that lands as one `BeamHit`.
    - Missiles fly `MissileGuidanceDB` and detonate into `DamageMissileImpactSink`.
  - Every hit goes through `game.Damage` (`DamageService`) onto a ship's `ShipScene`, built by `ShipSceneBuilder`.
- **Colonies.**
  - A colony is its own entity. Its `PositionDB` is a child of the body at (radius, 0, 0), fixed on the surface.
  - Installations are ordinary `ComponentInstance`s with slot ids in the colony's `ComponentInstancesDB`.
  - Population is `ColonyInfoDB.Population`. Satisfaction is a 0–100 value built from `ColonyNeeds.Breakdown`.
  - A colony has no `MassVolumeDB` radius and no `SensorProfileDB`, so other factions never sense it.
  - Before this branch, a salvo at a colony always missed (target radius 0), and nothing could target a colony anyway.
- **Ground forces, bombardment, PDCs.** None exist. `ComponentMountType.PDC` exists only as an enum flag.
- **Weapons a colony can mount.** The laser, railgun and autocannon are already `PlanetInstallation`. No fire control was, so a colony could not aim them.
- **doom-asteroid's `EarthImpactSlice`.** It showed that the damage contract's `ShipScene` can describe a ground cross-section:
  - Rectangular layers of `water`, `regolith` and `rock` blocks.
  - The surface is the +X edge and the hit comes in along -X.
  - It is resolved through `DamageService.ResolveBody`.
  - SandSim times: about 3 s for a 120 × 60 m slice, and 0.7–0.9 s for a 32 × 32 m site.

## Design

### Targeting a colony from orbit

- **Who can target.** A ship that orbits the colony's body (a position child of it) can target any other faction's colony on that body. No sensor contact is needed: a city under you is in plain view. `CommandTranslator` accepts such a target, and `FireControlView.GroundTargets` lists those colonies with their installations.
- **Who can strike.** A ship can strike only from low enough: altitude at most `MaxStrikeAltitudeRadii` = 0.25 body radii, and never less than 500 km on small moons.
  - For Earth that is 1,593 km. Low orbit (1.1 R, 637 km) qualifies; a new ship's 2 R orbit does not.
  - Above that, the weapons hold fire at the colony.
- **Geometry** (since 2026-12-16, plans/colony-impact.md §4.4).
  - **Line of sight.** The colony's site must be above the ship's horizon: (ship − site) · up > 0 (`GroundStrike.InSightOf`). Below it, beams and guns hold fire, the fire control reports "Blocked: below the horizon (no line of sight)" (`FireControlTrack.BelowHorizon`, `FireControlSnapshot.BelowHorizon`) and "Colonies below" marks the colony "(below the horizon)" (`GroundTargetSnapshot.BelowHorizon`).
  - The same rule holds both ways for sensors (`SensorTools.GetDetectedEntites` with the scanner) and the fire controls of ships and colonies, but only for a ship orbiting the colony's body. Anything further out is not checked, because Pulsar's colonies do not turn with their body: a fixed horizon would hide half the sky from them for good.
  - **Kinetic rounds** fly the real arc from the ship's position and velocity (`GroundStrike.Ballistic`: RK4 in the body's point-mass gravity to the top of the air, the aim solved by Newton steps on the aim point). A gun holds fire when no arc comes down within 1 km of the site (`AimToleranceM`). So a slow gun cannot bombard from low orbit: an autocannon's 1.1 km/s cannot take off 7.5 km/s. A railgun (5 km/s) can, while the site is ahead of the ship (at 637 km, from about 30° to 6° of longitude before it is overhead).
  - **Missiles** at a colony go, in sight or below the horizon, only with ground attack guidance (the electronics suite's option) and a launch plan onto it (`GroundAttackGuidance.PlanFor`, also the launch range rule for a colony): a retro burn that brings it into the air at 15° or steeper within 250 m of the site, keeping the rest of its Δv to brake and correct on the way down (colony-impact.md §4.5). The straight-line lead used for ships cannot catch a colony from orbit.
  - **Lock** (since 2026-12-16, job strike-followups). A colony is locked by its echo, through the fire control's normal torch and SNR path, as a ship is: `FireControlTracking.EchoSigmaRho` gives a ground target `ColonyEcho.SigmaRho`, the line-of-sight check stays, and the plain-view stopgap is gone.
    - **The colony's σρ** is its roofs plus the bare ground between them. Roofs: each installation's site area (`FacilityFootprints`) times its `Site Albedo` (installations.json, energy.json and storage.json; solar farm 0.1, mine 0.25, farm 0.5, otherwise by hardness: Light 0.6, Medium 0.4, Heavy 0.35, Hardened 0.3; verify). Ground: the body's albedo times the built area (`OpenGroundPerBuilt` 1).
    - **Spot limit.** When the site is wider than the torch's spot (beam solid angle × R²), only the share inside the spot counts.
    - **Ground clutter** (since 2026-12-17, job strike-3). The torch's spot also lights the bare ground round the colony, and that ground echoes back with it. The ground clutter in the spot is the spot's area less the colony's site (built and open ground), × the body's albedo (`ColonyEcho.Site.ClutterIn`). The lock is signal to clutter and noise, S / (C + N) = (S/N) / (1 + C/N) ≥ 1 (`ColonyEcho.SignalToClutterAndNoise`). The spot widens as range², so a colony smaller than its spot needs roofs that outshine the ground round them, and a small outpost is lost in its own ground until the spot narrows (a closer ship, a narrower beam). The lock range is where S/(C+N) falls to 1, bisected (`ColonyEcho.LockRange_m`). The track keeps C/N (`FireControlTrack.ClutterToNoise`, `FireControlSnapshot.ClutterToNoise`). The Fire Control tab reads "Locked, echo SNR … over ground clutter" or "Tracking, lost in ground clutter (locks inside … km)" when C/N > 1.
    - **Numbers.** The QA colony (25 installations): site 6.2 km², σρ 1.74 million m², 660,000 m² inside the 2.35 km² spot from 1,533 km. Its site fills the spot, so there is no clutter. SNR is 8 million from the frigate, and the lock range is 3,450 km (81,000 km on noise alone). A one-warehouse outpost: site 0.17 km², σρ 59,000 m². From 1,639 km its spot holds 770,000 m² of ground clutter, so S/(C+N) is 0.08 (S/N 549,000) and it is not locked. Its lock range is 602 km (44,600 km on noise alone), just under the QA frigate's 637 km orbit. The reference hull (σρ 150 m², a ship target, no clutter) locks at 10,000 km.
  - **Beams** need the line of sight. They lose energy along the slant through the air (air mass 1/sin elevation, capped at 38).
- **Range.** A gun's `MaxRangeM` (set for hitting ships) does not apply to the ground. A colony is too big to miss; where a round lands on it comes from the weapon's spread.
- **Aim.** A fire control aims at the whole colony or at one installation (`AimSlotId`), and the aim travels with each salvo and beam.
  - **Aimed shots.** A hit lands on the aimed installation with the chance that a round spread σ lands inside its footprint (`KineticBallistics.HitChance`). Otherwise it lands as a whole-colony hit.
  - **Whole-colony shots.** A hit lands anywhere on the colony's ground. Each installation's chance is its footprint over the settlement area, which is the installations' footprints plus the people's open ground at 2,000 per km².
  - So a populated colony hit at random is hit mostly among its people. Aiming at a factory is how you hit the factory.

### What can be hit

| Target | Effect |
|---|---|
| Installations | Health is set by the damage engine. At 0 the installation is removed, and the colony's abilities are recalculated (infrastructure, power, storage, population support). |
| Population | Every impact kills over its lethal area. The radius is 3 m × (TNT-equivalent kg)^⅓, a 35 kPa-class overpressure, at 2,000 people per km², rounded stochastically and capped at the population. |
| Storage | Destroying a warehouse shrinks the store, and what no longer fits is dumped (existing `ShrinkAfterHoldLost`). |
| Defences | Fire control and weapon installations are installations like any other, so they can be aimed at. |

### How damage resolves

A strike is resolved on the colony's whole side cut (`ColonyStrikeSite`, built by `ColonySceneBuilder` from `ColonySideCut`; see [colony-facility-components.md](colony-facility-components.md), side view). Since 2026-12-14 (branch `colony-side-view`); before that each struck installation had its own small site.

- **Frame.** X east along the colony's street, Y up, the ground's surface at Y = 0. Hits come down (−Y) and drift east (+X) at the ship's orbital speed.
- **Ground.** 4 m of `regolith` on `rock`, at least 12 m of rock and 8 m below the deepest dig. Mine pits, the launch complex's flame trench and buried pieces are dug out of it.
- **Buildings.** Every lot's front row of columns, side-on, each its facility's side elevation (`FacilityElevation`). A column stands for the installations of its whole column of the plan; its blocks carry its first installation's slot, except that a struck column carries the slot of the installation it was struck on.
- **Scene size.** The quickstart colony is a 5,485 × 113 m cut of 291 blocks. The cell hint is the longer side / 1024 (at least 0.5 m); SandSim caps it at 0.15 m and coarsens to its 250,000-cell budget (about 1.6 m cells here), then refines up to 4 rungs (16×) round each hit. Big blocks, coarse cells: the cost is the hit, not the colony.
- **Batches.** All hits of one landing on installations go as one batch through `DamageService.ResolveBody`, aimed at their columns (`ColonyStrikeSite.Aim`, 20 m up the line above the facility's top). The engine is the selected one, with fallback to simple; a batch over 1e10 J goes to simple. A Hit Replay is captured when the colony's owner is a player, or a player has a contact on it.
- **Health.** Every installation slot in the scene goes in with its health; the result is applied to installations only (neighbours a hit reaches included). The ground's health is not kept.
- **Gravity and air.** The scene carries the body's surface gravity, air (pressure, temperature, gases) and a settling time in `ShipScene.Environment` (`ColonySceneBuilder.Environment`); ships carry none. The SandSim plugin 0.5.0 does not read it yet, so in game colony hits still resolve weightless and airless; see open question 4 and the gravity-and-air paragraph in [colony-facility-components.md](colony-facility-components.md).

**Hits in the site frame:**

| Weapon | How it arrives |
|---|---|
| Kinetic | Down at the muzzle speed plus the ship's sink, plus the fall from its altitude: √(v₀² + 2μ(1/R − 1/r)). Along the ground at the ship's orbital speed. A railgun at 637 km over Earth comes in at about 6 km/s down and 7.5 km/s along. |
| Beam | Straight down, energy × exp(−0.3 × surface pressure in atm), so Earth passes 74 %. The spot is spread over the altitude by `BeamOptics`. |
| Missile | Fuzes within 100 m of the colony. The body, penetrators and jets come straight down at the missile's speed. Each blast arrives at its burst height over the roof, 0 on contact. Half the fragments (merged, `MergeFragmentHits`) and the laser rods aimed at the colony also reach the ground. |

**Performance budget (measured, SandSim 0.5.0, Debug, this machine, one thread).**

| Hit | Old site: 16 × 10 m block | Layout site: 458.7 × 12 m warehouse | Side cut: whole quickstart colony, 5,485 × 113 m |
|---|---|---|---|
| Railgun slug (0.15 kg) on the warehouse | 0.74 s, health 0.996 | 1.35 s, health 1.000 | 1.32–1.41 s, health 1.000 |
| 2 GJ rod on the warehouse | 0.52 s, health 0.952 | 1.02 s, health 0.999 | 0.74–0.76 s, health 0.999 |
| Quickstart strike: 2 GJ rods on the Warehouse and City Hall (`GroundStrike.Strike`, 3 runs) | | 2.07 / 1.15 / 0.92 s (two sites) | 1.63 / 1.05 / 0.79 s (one cut) |

**With gravity and air (2026-12-14, second pass; measured the same session, Release probe build of the plugin that reads `Environment`, Debug game, one thread).** Without a settle phase (gravity and air only during each hit's own 12–20 ms):

| | Without (packaged plugin) | Gravity only | Gravity and air |
|---|---|---|---|
| Railgun slug on the warehouse (2 runs) | 1.02 / 0.48 s | 0.40 / 0.36 s | 0.93 / 0.94 s |
| 2 GJ rod on the warehouse (2 runs) | 0.34 / 0.30 s | 0.19 / 0.16 s | 0.77 / 0.80 s |
| Quickstart strike, 2 rods on Warehouse and City Hall (3 runs) | 1.72 / 1.01 / 0.85 s | | 3.07 / 2.02 / 1.82 s |

Same damage in all three. Letting the rubble actually fall is what costs: SandSim stepped only 0.21–0.34 s of settling in a 20 s wall budget (4–8 bodies still awake), about 80 s of wall time per simulated second, so the 3.5 s the quickstart colony asks for would take minutes. Gravity is free, air about 2–2.5× a hit, settling is not affordable as SandSim is today.

A whole-colony salvo mostly lands on open ground, and open-ground hits need no scene at all.

### Consequences

- The colony's log gets one line per struck installation, linked to the strike's Hit Replay: "Struck from orbit by Railgun from X (3 impacts) on Warehouse: health 100% to 96%." A neighbour the strike reached gets "(caught nearby)". A further line covers open-ground impacts and the number killed.
- A `TargetHit` event goes to both factions with impacts, installations damaged and destroyed, and the number killed.
- The firing ship's log has the usual "Fired …" lines. A missile reports "struck X (Contact): … killed."
- `ColonyStrikeDB` on the colony counts impacts, casualties and installations destroyed, and records the last strike. For 30 days after a strike, `ColonyNeeds.Breakdown` adds "Bombarded from orbit −20", which over time can push people to leave (the existing below-30 rule).
- A colony outlives its last installation: `DamageResultApplier` destroys only non-colony entities.

### Planetary defences

- **Building them.** The Laser Weapon Turret (`beam-fire-control`) is now `PlanetInstallation` in basemod, so a colony can build a fire control. The existing laser, railgun and autocannon were already colony-mountable.
- **`PlanetaryDefenceProcessor`.** Runs every 5 s. Ships are left alone.
  - Each colony fire control takes the colony's unassigned weapons.
  - It keeps a target that is still a hostile ship in reach; otherwise it takes the nearest one, opens fire, and ceases fire when nothing is left.
  - "In reach" means within the weapons' range, or low enough to strike the colony. A colony's guns ignore their range against such a ship, as a ship's guns do against the ground.
- **Firing.** The weapons fire through the usual `GenericFiringWeaponsDB` pass.
- **Which weapons work.** Lasers reach orbit. A gun's slug is slower than a ship in orbit, so the straight-line intercept fails and kinetic defences only hit slow or low targets. Missile launchers are not colony-mountable.
- **UI.** The colony window gets a "Defences" tab, the Fire Control tab reused, owner only.

### UI

- **Ship Fire Control tab.**
  - The target list gains "Colonies below", with "(too high to strike)" when the ship is above the strike altitude.
  - With a colony targeted, an "Aim at" list offers "Whole colony" or each installation with its health.
- **Colony window.** The Log tab shows the strike lines with their Hit Replay links (the existing `ShipLogDisplay`). The Defences tab is described above.

## As built (2026-12-14)

| Commit | What |
|---|---|
| `Damage: ResolveBody …` | `BodyDamage.cs` and `DamageService.ResolveBody`, copied unchanged from doom-asteroid so the branches merge cleanly |
| `Space-to-ground: …` | `Weapons/GroundStrike/GroundStrike.cs` (rules, geometry, picking, casualties, `Strike`/`Land`, `ColonyStrikeDB`) and `ColonyStrikeSite.cs`. Hooks in `KineticWeaponAtb.TryFire`/`ToHitChance`, `KineticSalvoProcessor.Land`, `BeamWeaponProcessor.OnHit`, `GenericBeamWeaponAtb.FireWeapon`, `MissileGuidanceProcessor.TryDetonate`, `DamageMissileImpactSink`, `DamageResultApplier`, `ColonyNeeds`, `SetTargetFireControlOrder` and `CommandTranslator`. Api: `GroundTargetSnapshot`, `InstallationTargetSnapshot`, `FireControlSnapshot.AimSlotId`, `SetFireControlTargetCommand.InstallationSlotId` |
| `Fire Control tab: …` | Colonies below, and Aim at |
| `Planetary defences: …` | basemod fire control as an installation, and `PlanetaryDefenceProcessor` |
| `Ground strike: a colony is on the ground …` | A colony never strikes "from orbit" at a colony on its own body |
| `Colony window: Defences tab …` | |
| `Ground strike: a struck installation's site is its layout footprint and Shape` | `ColonyStrikeSite.Build(colony, installation)` from the colony's layout lot. Aimed hit chance unchanged; the lateral spread covers the footprint's length |
| `Orbital Strike QA start: …` | `GameData/scenarios/orbital-strike-qa` and `Factions/OrbitalStrikeQaStart.cs`, hooked in `GameSetup.Create` |

Tests: `Pulsar4X.Tests/Weapons/OrbitalStrikeQaStartTests.cs` (the QA start builds, lists the colony below, the turret engages, a railgun strike resolves) and `Pulsar4X.Tests/Weapons/GroundStrikeTests.cs`, 12 tests covering geometry, site, picking, a heavy strike (damage, casualties, log, replay, satisfaction), open ground, a colony outliving its installations, an autocannon salvo, a beam, a missile, fire control targeting with an aim, SandSim timing, and planetary defences.

### Try it in game

**Quickest: the Orbital Strike QA start.**

1. New Game: pick the scenario "Orbital Strike (QA Test)".
2. You start with the Warp Tech Sol start, plus two things:
   - **Orbital Strike Target:** a Hostile colony on Earth with warehouses, factories, mines, a Laser Weapon Turret with two lasers, and a fission plant.
   - **QA Strike Frigate:** in a 637 km orbit over that colony. It has a railgun, two lasers and a missile tube. The railgun, one laser and the tube each have their own fire control; the second laser is unassigned. It carries slugs and 8 missiles.
3. In the frigate's Fire Control tab, pick the colony under "Colonies below", optionally an installation under "Aim at", then Open Fire and unpause.
4. The colony's turret fires back at the frigate on its own.

**By hand:**

1. Start a game with a hostile faction's colony somewhere you can reach, or use the space master to give a colony to another faction.
2. Take an armed ship to the colony's body and put it in low orbit: within a quarter of the body's radius, 1,593 km for Earth. A ship launched from a colony already starts at 1.1 R.
3. In the ship window's Fire Control tab, open the target list and pick the colony under "Colonies below". Optionally choose an installation in "Aim at". Assign weapons, then press Open Fire.
4. Watch the colony window's Log tab, or the attacker's log, and the event log. Click a strike line's replay link to open its Hit Replay.
5. For defences, build a Laser Weapon Turret and a laser on a colony. It engages hostile ships in low orbit on its own; see the colony window's Defences tab.

### Aimed hit chance from orbit (why a railgun hits about 1 %)

- **Spread.** `KineticWeaponAtb.TryFire` (ground branch) uses `KineticBallistics.SpreadSigmaM`: σ = dispersion × muzzle velocity × time of flight. This is the ship-against-ship formula; the ground adds nothing to it.
- **Default railgun** (basemod `kinetics.json`): 5,000 m/s and 0.1 mrad.
- **From 637 km over Earth** (`GroundStrike.TimeOfFlightS`):
  - The slug comes down at √(5000² + 2μ(1/R − 1/r)) = 6,031 m/s.
  - It takes 2 × 637,000 / (5,000 + 6,031) = 115.5 s to fall.
  - So σ = 1e-4 × 5,000 × 115.5 = **57.7 m**.
- **Target.** `GroundStrike.PickTarget` uses `FootprintM2`, the square of `ColonyStrikeSite.BuildingSize`, at most 16 × 16 m. That is a circle of R = 16/√π = 9.03 m.
- **Chance.** `KineticBallistics.HitChance` gives 1 − exp(−R²/2σ²) = 1 − exp(−81.5/6,660) = **1.2 %**. A miss lands as a whole-colony hit, mostly on open ground.

**Tuning options (not applied):**

| Option | Change | Effect on an aimed railgun shot from 637 km |
|---|---|---|
| A. The layout footprint (Ground Area) is the target | `FootprintM2` from `FacilityFootprints.Of(design, data).AreaM2` | 2,000 m² factory 9.1 %. 200 m² automine 1.0 %. The 458 m warehouse almost always. 50 % needs about 14,500 m². Whole-colony hits also shift from people onto big facilities. |
| B. Less spread at a stationary ground target | A factor on σ in the ground branch of `TryFire` | σ/2 (28.9 m) 4.8 %. σ/4 (14.4 m) 17.8 %. σ/10 (5.8 m) 70.5 %. All on the same 16 m target. |
| C. Softer installations | Only the machinery share counts as health, or a lighter or weaker building material | Hit chance is unchanged, but each hit does more. Today a slug takes 0.4 % off the old 16 m block, and about nothing off the layout-sized warehouse. |

A and B combine: A with σ/2 gives a 2,000 m² factory about 31 % per round.

## Open questions (for Jon)

1. **Numbers.** Ship weapons barely scratch installations.
   - A railgun slug takes 0.4 % off a warehouse in SandSim and kills about 0.1 people.
   - A railgun at 637 km has σ ≈ 60 m, so an aimed shot hits a 16 m building about 1 % of the time. Lasers, with a spot of a few metres, hit far more often.
   - Is that the intended feel (bombardment needs dedicated kinetic rods, nukes or lasers), or should installations be softer, e.g. only their machinery share counting as health?
2. **Population density.** It is a flat 2,000 per km². Should it depend on the colony (habitation installations, body area, infrastructure)? Should people inside a struck installation (its workers) be added?
3. **Line of sight.** Done 2026-12-16 (Geometry above). A slow gun now cannot hit the ground from low orbit at all; see plans/colony-impact.md §4.4.
4. **Atmosphere.**
   - Beams lose energy to the atmosphere along their slant. Since 2026-12-16 kinetic rounds and missiles come down through it (`AtmosphericEntry`, plans/colony-impact.md §4.3 and §4.5).
   - The strike scene carries the air (`ShipScene.Environment`), but the SandSim plugin does not read it yet, nor gravity, and has no settle phase cheap enough for rubble to fall (see the measurements above). Needed on the SandSim side: read the environment (uniform gravity, hydrostatic `gas` rows, `boundary: ambient`) and a cheap settle.
   - A 0.15 kg slug would burn up in Earth's air; a 10 kg rod would not.
5. **Sensors and intel.** A colony below is visible and its installation list is shown to any ship that orbits the body. Should that need a sensor contact or a survey, and should the list hide health?
6. **Missiles always strike the whole colony.** The aim is not carried on the missile. Should it be (`MissileGuidanceDB` would need the slot)?
7. **Replay orientation.** The Hit Replay viewer draws X across, so a ground site shows with the surface on the right, as doom-asteroid's Earth slice does. Should the viewer turn non-ship scenes, or should the site use +Y up?
8. **Engine blob.** The site keeps no SandSim state blob, so craters and cracks do not carry from one strike to the next; only health does. Should it keep one per installation (`ShipDamageStateDB` on the colony keyed per slot)?
9. **Kinetic planetary defences** cannot reach orbit with the straight-line intercept. Should ground guns get a ballistic or ascent model, or is lasers-only for orbit intended?
10. **Saving.** A game with an open fire control cannot be saved (agent-notes, `GenericFiringWeaponsDB`). Planetary defences now open fire on their own, so this bug will be met more often.
11. **Unrest.** "Bombarded −20 for 30 days" is the only unrest. Faction-level war weariness, surrender, and ground forces and invasion are not designed here.
12. **Railguns on colonies** draw power through `ShipPower.DrawEnergy`, which may give a colony nothing, so railgun installations may never fire. Autocannons and lasers need no power draw.
13. **Hit chance vs the layout footprint.** The strike site is now the installation's real footprint, but the aim still has to land in the old 16 m box. Should the target be the footprint (option A above)?
14. **Damage on big sites.** A 458 m warehouse with its mass spread through it barely notices a slug or a 2 GJ rod, and SandSim resolves it on ~5 m cells. Should a big facility be struck as a local section, about 24 m round the impact, instead of the whole building?
15. **Shapes seen from the side.** A facility Shape is a top-down plan. In the site, every zone stands on the ground and its plan width becomes its height. Is that a fair stand-in, or should Shapes get an elevation?
16. **QA start.** Two choices to confirm:
    - The colony's turret engages the QA frigate on its own (the stance is Hostile), so the frigate can be damaged while testing. Should the turret start disabled?
    - The frigate carries no engine fuel, and its second laser is on no fire control.

## Not built (later)

- Ground forces, invasion and capture.
- Surrender or occupation.
- Orbital debris falling on the colony.
- Collateral damage to other colonies on the same body.
- Strategic AI for bombardment.
- Missile launchers and point defence as installations.
- Colony sensors gating the defences.
- A strike-site view of several installations side by side; each site holds one building, for speed.
- ~~Ground clutter in the colony lock~~: built 2026-12-17 (job strike-3); see Geometry, Lock, "Ground clutter".
