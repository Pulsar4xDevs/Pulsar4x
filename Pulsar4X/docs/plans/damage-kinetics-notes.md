# Damage: kinetic weapons (railguns, autocannons) — notes

Status: built 2026-12-12 on `damage/kinetics`, from DamageBranch `416fd548e`. Tests pass, **not played**. Done unattended: the decisions below were made without asking and are open to change. Parents: [damage-core-contract-notes.md](damage-core-contract-notes.md), [damage-system.md](damage-system.md) (its item 10, "kinetic weapons", is this).

## As built

There was no kinetic gun code before this branch; nothing legacy was removed.

- **`KineticWeaponAtb`** (`GameEngine/Weapons/WeaponKinetic/`). Component attribute and `IFireWeaponInstr` for both guns. It holds the kind ("Railgun" or "Autocannon"), slug material (a resource id), slug mass, muzzle velocity, calibre, rounds per burst, cycle time, magazine size, reload time, one-sigma dispersion (radians), charge efficiency and max range. Charge efficiency 0 means a chemical gun that draws no power. Derived values: projectile radius (calibre / 2), muzzle energy ½mv², and energy per shot (muzzle energy / efficiency). A design also carries a `GenericWeaponAtb(1, 1, 1, 1)` so fire control can hold it, as every weapon does.
- **`KineticWeaponState`**: per-gun state, saved with the component. It has rounds loaded, reload end time, next fire time, capacitor charge (J), total recoil impulse (N·s) and rounds fired. A new gun starts with a full magazine.
- **Firing** (`KineticWeaponAtb.TryFire`, called once a second by `GenericFiringWeaponsProcessor`). In order:
  1. A broken gun (`!IsWorking`) or an invalid target does nothing.
  2. A finished reload loads the missing rounds from cargo (below).
  3. An empty magazine starts a reload (`ReloadTimeS`).
  4. The gun waits out `CycleTimeS` since its last burst.
  5. A target beyond `MaxRangeM`, or one the slug cannot catch, is not shot at.
  6. A railgun charges its capacitor for the whole burst through `ShipPower.DrawEnergy` over 1 s: spare plant output first, then batteries. It fires once it holds the full charge and keeps a partial charge across ticks.
  7. It then spends the rounds and charge, adds the recoil, sets the next fire time, and starts a reload if the magazine is now empty.
- **Per-gun call.** `IFireWeaponInstr` gained `FireWeapon(launcher, target, count, WeaponState)` as a default interface method that forwards to the old 3-argument call, so beam and missile launchers are untouched. `GenericFiringWeaponsProcessor` now calls the 4-argument form. The design attribute is shared by every gun of that design, so this is how a gun's own magazine and capacitor are reached. The `count` the processor passes is ignored by kinetic guns.
- **Ammo.** A reload takes the slug material from the ship's cargo, in whole units rounded up: `ceil(rounds × slug mass / MassPerUnit)`. It loads as many whole rounds as that cargo makes, at most the missing rounds. No cargo, or none of that material, loads nothing, and the gun retries every reload period. The first magazine is free (it comes with the gun).
- **`KineticBallistics`** (pure maths, no game state):
  - Slug and charge energy; slug mass of a cylinder (calibre × calibres long × density).
  - Recoil impulse n·m·v and Δv = impulse / ship mass.
  - Straight-line intercept: the first t > 0 of |r + u t| = s t on relative position and velocity at the moment of firing.
  - Impact velocity = shooter v + muzzle v · aim − target v.
  - Spread σ = √((θ · s · t)² + (½ a t²)²): gun dispersion over the distance flown in the gun's frame, plus the drift of a target burning unseen at `a` (its thrust / mass while `NewtonMoveDB` has a manoeuvre).
  - Hit chance 1 − exp(−R² / 2σ²); seeded per-round Box–Muller offsets; a round hits if it lands within R.
- **Salvo** (`KineticSalvoDB` and `KineticSalvoProcessor`, a hotloop processor at 1 s). Each burst is an entity, like a beam. It holds rounds, slug mass, radius and material, the relative impact velocity (world frame), the world velocity (for drawing), launch position, fire and arrival times, σ and the gun's design name. It moves each tick. When it arrives within the tick:
  - It draws one seed from the target system's stream (`Manager.RNG.NextInt64`, as `DamageService` does) and rolls every round with a local `Pcg32Random`. The stream use is one draw per salvo, whatever its size.
  - The target is a sphere of `MassVolumeDB.RadiusInM`, or of its volume when the radius is 0.
  - Landed rounds become `KineticHit`s and go to `game.Damage.ResolveAndApply` in one batch, with the shooter as attacker. One `TargetMissed`, `TargetHit` or `TargetDestroyed` event is published. An invalid target removes the salvo.
- **`KineticHit` contents** (`KineticSalvoProcessor.ToDamageEvents`):
  - mass = slug mass; material key = the slug's resource id (`tungsten`, `stainless-steel`); radius = calibre / 2; source = shooter id;
  - velocity = relative impact velocity in the target's ship frame (`ShipFacing`), keeping its Z;
  - impact = `ShipFacing.ImpactFrom(velocity)`, with each round's entry point moved sideways by its in-plane miss distance, so a burst spreads across the hull.
- **SceneHash and replay.** Nothing about the target's scene changes, so the hash and saved engine blobs are unaffected. Kinetic hits show in `game.Damage.Replays` as "Kinetic" impacts (tested).
- **Basemod** (`GameData/basemod/TemplateFiles/kinetics.json`, a new file added to `modInfo.json`; `weapons.json` is untouched):
  - `railgun`: tungsten or stainless-steel slug, 15 mm, 3 calibres long (0.153 kg); 5 km/s; efficiency 0.4 (≈4.8 MJ per shot); 1 round per shot, 5 s cycle; 50-round magazine, 60 s reload; 0.1 mrad; max range = 60 s of flight (300 km). Mass is 200 kg + 1 kg per 10 kJ of shot energy + the magazine's slugs. Zones: capacitors, magazine, rails.
  - `autocannon`: stainless-steel or tungsten slug, 30 mm, 4 calibres long (0.68 kg steel); 1.1 km/s; no power; 5-round bursts every 1 s; 200-round magazine, 30 s reload; 1 mrad; max range = 20 s of flight (22 km). Mass is 100 kg + calibre² × 0.5 × muzzle km/s + the magazine's slugs. Zones: magazine, breech, barrel.
  - Both: `ComponentType` Weapon, ship, cargo or installation mount, external, facing fore. Slug material is a `GuiTextSelectionFormula` dropdown; density is 19300 (tungsten) or 8000 (stainless steel), matching `particleMaterials.json`.
- **Tests**: `Pulsar4X.Tests/Weapons/KineticWeaponTests.cs`, 18 tests:
  - ballistics: energy, charge, mass, recoil, intercept (still, crossing, out of reach), impact velocity, spread against range, hit chance, roll determinism and rate;
  - `KineticHit` contents;
  - the basemod templates load with no missing references, and the default designs have the values above;
  - an autocannon burst and its cycle; a railgun with no power, then charged; out of range; reload from cargo after the reload time;
  - a salvo landing through `game.Damage` (replay recorded, health lost); save/load keeping gun state and a salvo in flight, which the processor then lands.

## Defaults chosen

- Gravity is common to gun, slug and target: no slug gravity, so the intercept is exact on the relative state at firing. A target that changes course is covered only by the spread's ½ a t² term, not by flying the slug.
- The hit is rolled at arrival, like a beam. The salvo flies a precomputed course; the target's state at arrival only sets its facing.
- Recoil is recorded on `KineticWeaponState.RecoilImpulseNs`, and `KineticBallistics.RecoilDeltaVMs` converts it. It is **not** applied to the ship's motion. For a 0.15 kg slug at 5 km/s on a 1000 t ship, Δv is 0.00075 m/s a shot.
- A railgun charges over 1 s per call (the processor rate) and keeps partial charge. A gun with no target does not charge.
- The first magazine is free; later ones come from cargo.
- Railgun dispersion 0.1 mrad, autocannon 1 mrad, as fixed displays (no tech yet).
- The material key passed to the engine is the resource id. The simple engine uses the radius it is given, so the material's density only matters when the radius is 0.

## Open questions

1. **Tech and starting designs.** No tech unlocks `railgun` or `autocannon` yet, and no scenario has a default design (scenarios were out of bounds for this branch). Which tech should unlock them (a new "Mass Drivers" under Missiles & Kinetic Weapons, or Directed Energy / Nuclear Power), and should warp-tech-start get `default-design-railgun` / `default-design-autocannon`?
2. **Depleted uranium.** It is not offered: there is no DU resource or particle material, and adding one is economy data. Add a `depleted-uranium` processed material (a by-product of enrichment?) and a PartMat?
3. **Recoil.** Apply recoil to the ship's velocity (Newtonian ships only; an orbiting ship would need its orbit refit), or keep it as a recorded number? A turret facing changes the direction once ships have attitude.
4. **Ammo as its own cargo item.** Slugs are drawn as raw material by mass. Should slugs be a manufactured good (a slug or shell `ProcessedMaterial` made in industry), with autocannon propellant included?
5. **Projectile material in the scene.** `KineticHit.ProjectileMaterialKey` is documented as "a key in the scene". The slug's material is usually not in the target's scene, so engines fall back. Should `ShipSceneBuilder` (or `DamageService`) add the projectile's profile to the scene, outside the hash, or should the hit carry its own `MaterialProfile`?
6. **Balance.** Masses, energy per shot (railgun ≈4.8 MJ, about 1 MW at a 5 s cycle), cycle times, dispersion and max ranges are placeholders. They also bear on the simple engine's wreck energy (core contract question 1).
7. **Dispersion and range from tech.** Should they come from techs (barrel or rail quality, fire control accuracy) rather than fixed displays? Should the fire control's tracking add its own error?
8. **The generic magazine.** `GenericFiringWeaponsProcessor` reloads with `Math.Max(qty + reload, size)`, so its magazine never empties and grows while there is no target. Kinetic guns do not use it (they keep their own), so nothing here depends on it. Making it `Math.Min` would change beam and missile fire rates (the laser's `(2, 1, 2, 2)` would never fire), so it was left alone. Fix it in a beam or missile pass?
9. **Point defence.** Autocannons cannot target missiles yet (fire control targets ships). Should an autocannon on a PD fire control engage salvos and missiles?
10. **Overkill and salvo spread.** A burst lands as one damage batch. Should rounds spread over the burst's duration (one batch per round), so the engine sees the hull change between rounds?
11. **Log scale.** The designer's log-scale slider list is pinned by `DesignerSliderTemplateTests`, so these sliders are linear. Add calibre, muzzle velocity, magazine and reload to that list?
12. **Max range.** It is a fixed number of seconds of flight (60 s railgun, 20 s autocannon). Should it come from the fire control's range instead, or should there be no cap other than hit chance?
