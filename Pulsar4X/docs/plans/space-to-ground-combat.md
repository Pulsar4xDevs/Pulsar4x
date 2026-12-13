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
- **Geometry.** A strike is resolved as if fired from directly overhead at the ship's altitude.
  - An orbit (about 90 min) is far shorter than a siege, so the ship is taken to fire as the colony passes under it.
  - Whether the line of fire passes through the planet is not checked.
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

Each struck installation gets a strike site (`ColonyStrikeSite`): a small ground cross-section in the doom-asteroid frame (X up, roof highest, hits coming down).

- **Layers.** 6 m of `rock`, 2 m of `regolith`, then the building.
- **Building.**
  - It is one solid block of the installation's mass, in `DamageMaterials.ForComponent`. Its slot is the installation's slot.
  - Its height is the cube root of the installation's volume, held to 3–10 m.
  - Its width is whatever holds that volume at that height, held to 3–16 m, with 4 m of open ground either side.
- **Scene size.** At most about 24 × 18 m.
- **Batches.** All hits on one installation in one landing go as one batch through `DamageService.ResolveBody`. The engine is the selected one, with fallback to simple. A Hit Replay is captured when the colony's owner is a player, or a player has a contact on it.
- **Health.** Only the installation's slot health is kept; the ground's is not.

**Hits in the site frame:**

| Weapon | How it arrives |
|---|---|
| Kinetic | Down at the muzzle speed plus the ship's sink, plus the fall from its altitude: √(v₀² + 2μ(1/R − 1/r)). Along the ground at the ship's orbital speed. A railgun at 637 km over Earth comes in at about 6 km/s down and 7.5 km/s along. |
| Beam | Straight down, energy × exp(−0.3 × surface pressure in atm), so Earth passes 74 %. The spot is spread over the altitude by `BeamOptics`. |
| Missile | Fuzes within 100 m of the colony. The body, penetrators and jets come straight down at the missile's speed. Each blast arrives at its burst height over the roof, 0 on contact. Half the fragments (merged, `MergeFragmentHits`) and the laser rods aimed at the colony also reach the ground. |

**Performance budget (measured, SandSim 0.5.0, Debug, this machine).** On the biggest site, a 16 × 10 m warehouse:

| Hit | Time | Warehouse health after |
|---|---|---|
| Railgun slug (0.15 kg) | 0.74 s | 0.996 |
| 2 GJ rod | 0.52 s | 0.952 |

Each strike sends at most `MaxEngineSitesPerStrike` = 2 sites to the selected engine; further sites, and any site batch over 1e10 J, go to the simple engine (SandSim hit its watchdog on megaton hits in doom-asteroid). A whole-colony salvo mostly lands on open ground, and open-ground hits need no scene at all.

### Consequences

- The colony's log gets one line per struck installation, linked to its Hit Replay: "Struck from orbit by Railgun from X (3 impacts) on Warehouse: health 100% to 96%." A further line covers open-ground impacts and the number killed.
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

Tests: `Pulsar4X.Tests/Weapons/GroundStrikeTests.cs`, 12 tests covering geometry, site, picking, a heavy strike (damage, casualties, log, replay, satisfaction), open ground, a colony outliving its installations, an autocannon salvo, a beam, a missile, fire control targeting with an aim, SandSim timing, and planetary defences.

### Try it in game

1. Start a game with a hostile faction's colony somewhere you can reach, or use the space master to give a colony to another faction.
2. Take an armed ship to the colony's body and put it in low orbit: within a quarter of the body's radius, 1,593 km for Earth. A ship launched from a colony already starts at 1.1 R.
3. In the ship window's Fire Control tab, open the target list and pick the colony under "Colonies below". Optionally choose an installation in "Aim at". Assign weapons, then press Open Fire.
4. Watch the colony window's Log tab, or the attacker's log, and the event log. Click a strike line's replay link to open its Hit Replay.
5. For defences, build a Laser Weapon Turret and a laser on a colony. It engages hostile ships in low orbit on its own; see the colony window's Defences tab.

## Open questions (for Jon)

1. **Numbers.** Ship weapons barely scratch installations.
   - A railgun slug takes 0.4 % off a warehouse in SandSim and kills about 0.1 people.
   - A railgun at 637 km has σ ≈ 60 m, so an aimed shot hits a 16 m building about 1 % of the time. Lasers, with a spot of a few metres, hit far more often.
   - Is that the intended feel (bombardment needs dedicated kinetic rods, nukes or lasers), or should installations be softer, e.g. only their machinery share counting as health?
2. **Population density.** It is a flat 2,000 per km². Should it depend on the colony (habitation installations, body area, infrastructure)? Should people inside a struck installation (its workers) be added?
3. **Line of sight.** The overhead simplification ignores where the ship is in its orbit. Should firing wait for the colony to be under the ship, needing a ground-track model, with planetary defences only seeing ships above their horizon?
4. **Atmosphere.**
   - Beams lose energy to the atmosphere; kinetic rounds are not slowed or ablated, and missiles are not affected.
   - The strike scene has no air.
   - A 0.15 kg slug would burn up in Earth's air; a 10 kg rod would not.
5. **Sensors and intel.** A colony below is visible and its installation list is shown to any ship that orbits the body. Should that need a sensor contact or a survey, and should the list hide health?
6. **Missiles always strike the whole colony.** The aim is not carried on the missile. Should it be (`MissileGuidanceDB` would need the slot)?
7. **Replay orientation.** The Hit Replay viewer draws X across, so a ground site shows with the surface on the right, as doom-asteroid's Earth slice does. Should the viewer turn non-ship scenes, or should the site use +Y up?
8. **Engine blob.** The site keeps no SandSim state blob, so craters and cracks do not carry from one strike to the next; only health does. Should it keep one per installation (`ShipDamageStateDB` on the colony keyed per slot)?
9. **Kinetic planetary defences** cannot reach orbit with the straight-line intercept. Should ground guns get a ballistic or ascent model, or is lasers-only for orbit intended?
10. **Saving.** A game with an open fire control cannot be saved (agent-notes, `GenericFiringWeaponsDB`). Planetary defences now open fire on their own, so this bug will be met more often.
11. **Unrest.** "Bombarded −20 for 30 days" is the only unrest. Faction-level war weariness, surrender, and ground forces and invasion are not designed here.
12. **Railguns on colonies** draw power through `ShipPower.DrawEnergy`, which may give a colony nothing, so railgun installations may never fire. Autocannons and lasers need no power draw.

## Not built (later)

- Ground forces, invasion and capture.
- Surrender or occupation.
- Orbital debris falling on the colony.
- Collateral damage to other colonies on the same body.
- Strategic AI for bombardment.
- Missile launchers and point defence as installations.
- Colony sensors gating the defences.
- A strike-site view of several installations side by side; each site holds one building, for speed.
