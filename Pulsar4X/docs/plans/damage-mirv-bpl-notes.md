# Damage: MIRV carriers and bomb-pumped lasers

Status: built on `damage/mirv-bpl` (base DamageBranch 416fd548e), tests pass, **not played**. No UI changes: the component designer already shows the new template properties, and the Client was not touched.

Jon's idea: missile payloads can carry other missiles. Two features came out of it: a submunition bay (MIRV bus) and a bomb-pumped X-ray laser warhead.

## As built

### Submunition bay (MIRV bus)

- `OrdnanceSubmunitionsPayload` (`GameEngine/Weapons/OrdnancePayloadAtb.cs`) holds the carried design id, count, `BayCapacity_kg`, `ReleaseRange_m`, `EjectionSpeed_ms`, `EjectionCone_deg` and `RetargetRadius_m`. Its `Mass` is the bay structure only. The old 4-argument constructor stays, so old saves still load; it has no capacity limit.
- `OrdnanceSubmunitionRules` (`GameEngine/Weapons/OrdnanceSubmunitionRules.cs`) checks a design and every design it carries:
  - the carried design exists;
  - no design carries itself at any depth (error text: "circular design, A carries B carries A");
  - carriers nest no deeper than `DefaultMaxNestingDepth` = 3;
  - count × carried wet mass ≤ bay capacity;
  - count × carried body volume ≤ the bay component's volume.
  - `NestingDepth` counts the carrier levels.
- `OrdnanceDesign` runs these checks when it is made:
  - `ValidationErrors` holds what failed, and `IsValid` is false when anything did.
  - `SubmunitionMass` (the carried wet mass) is added to both `WetMass` and `DryMass`, and `DeltaV_ms = ve · ln(wet/dry)`.
  - The carried missiles go into `ComponentCosts`, so the bus is built from missiles already in stock.
  - `MissileProcessor.LaunchMissile` refuses to launch an invalid design.
- **Release.**
  - **Fuze.** `MissileProcessor.ArmFuzes` arms the bus's proximity fuze at its release range, whatever its trigger. A Timer trigger also sets a timer at the release range before the expected intercept.
  - **Spawning.** When the fuze fires, `MissileGuidanceProcessor.TryDetonate` calls `MissileProcessor.DeploySubmunitions`. Each bay slot becomes one live missile entity (`CreateMissile`, the same builder the launcher uses). It is placed at the bus, moves at the bus velocity plus a push of `EjectionSpeed_ms`, and points into a cone round the bus's facing.
  - **Push directions.** Each is between half the cone angle and the full cone angle off the axis. They are spaced evenly round the axis, with jitter from `Pcg32Random` seeded from the bus id and the release tick, so the same game gives the same pushes.
  - **Targets.** The bus's target comes first, then hostile ships within `RetargetRadius_m` of it (nearest first). The released missiles are dealt out over that list in turn.
  - **Hostile ships.** `MissileTargeting.IsHostileShip` counts a ship of another faction as hostile when the stance toward that faction is Hostile; a missing stance counts as Hostile.
  - **State of a released missile.** It starts in Terminal with a ThrustToTarget order and its own fuzes. Its nesting level is the bus's plus one. Its first position sample is at the release point and time, so the fuze check covers the stretch between the release and the end of the tick.
  - **Nested buses.** A released bus releases its own missiles later. A missile at level 3 releases nothing.
  - **The bus.** It is removed, and a bus with no damaging warhead does not call the impact sink.
- Salvo: a bus entity standing for k buses releases one entity per bay slot, each standing for k missiles (`ProjectileInfoDB.Count`).

### Bomb-pumped laser

- `OrdnanceBombPumpedLaserPayload` holds:
  - `Yield_kt`, `RodCount` and `LasingEfficiency`; the energy per rod is yield × efficiency / rods;
  - `Wavelength_nm`, `Divergence_urad` and `RodRadius_mm`;
  - `DetonationStandoff_m` (where the proximity fuze fires) and `MaxStandoff_m`.
- **Fuzes.** With a Proximity trigger the fuze fires at the standoff. With a Timer trigger it fires at the standoff before the expected intercept. Contact still works.
- **Choosing targets.** When the device fires, `MissileGuidanceProcessor` lists the ships a rod could reach: the target first, then hostile ships near the burst, nearest first. `MissileImpactBuilder.BuildLaserRods` drops ships whose hull is beyond `MaxStandoff_m` and deals the rods out in turn over the rest.
- **What lands.** Spot radius = rod radius + divergence × standoff. When the spot is wider than the ship, only (ship radius / spot radius)² of the energy lands.
- **Damage.** `DamageMissileImpactSink` turns each rod into a `BeamHit`:
  - its direction is the line from the burst to the ship, in the ship frame;
  - it carries the energy that lands, the wavelength, a pulse of 10 ns, and the spot radius cut to the ship's radius.
  - The hits go through `game.Damage.ResolveAndApply`, as `BeamWeaponProcessor` does.
  - Other ships hit by rods get their own resolve and a hit or destroyed event; a bystander that takes nothing gets no event. The missile is removed.

### Data (`GameData/basemod/TemplateFiles/ordnance.json`, `missile-payload`)

- **Index fix.** The Payload Type indices now match `PayloadTypes`: 0 explosive, 1 shaped, 2 bomb-pumped laser, 3 submunitions. Before, the template used 2 for submunitions, which the enum names BombPumpedLaser.
- **Laser properties.** Device Yield, Rod Count, Lasing Efficiency (display, 0.001), Energy Per Rod (display), Laser Wavelength, Rod Divergence, Rod Radius (display, 5 mm), Detonation Standoff, Max Effective Standoff.
  - Mass = 100 kg × yield^(1/3) + 5 kg per rod.
- **Bay properties.** Submunition Type, Submunition Count (1–64, default 4; it was min 25, max 180, default 10), Bay Capacity, Release Range, Ejection Speed, Ejection Cone, Retarget Radius.
  - Mass = a tenth of the capacity; the component's volume is the capacity packed at 500 kg/m³ (`Bay Capacity / 500`).
  - The `SubMunitionWeight` placeholder is gone.
- Basemod has no ordnance-design blueprints (designs are made in game), so the real designs are these template payloads. The tests build them through `ComponentDesigner` and check that they are valid.

### Tests

The new tests are `MirvCarrierTests` (10), `BplWarheadTests` (8) and the shared `OrdnanceTestKit`. The only change to an existing test is in `MissileDamageWiringTests.SubmunitionTemplate_BuildsWithAStringDesignId`: it now uses index 3, count 4, kind Submunitions.

## Defaults

| What | Default |
|---|---|
| Max carrier nesting depth | 3 (a bus of buses of buses of plain missiles) |
| Bay structure mass | 10 % of capacity |
| Bay volume | capacity / 500 m³ (2026-12-12 volume normalization; it was equal to capacity while templates used volume = mass) |
| Release range | 5 km |
| Ejection speed / cone | 20 m/s, 15° half-angle (pushes 7.5–15° off axis) |
| Retarget radius | 50 km round the bus's target |
| Laser yield / rods / efficiency | 1 kt, 8 rods, 0.1 % → 5.2e8 J per rod |
| Laser wavelength / divergence / rod radius | 1.4 nm, 20 µrad, 5 mm |
| Laser standoff / max standoff | 5 km / 50 km |
| Laser pulse | 10 ns (the simple engine does not read it) |
| Reach margin for other ships | the laser's max standoff + 10 km, measured to the ship's centre, then cut to max standoff at the hull |

## Open questions for Jon

1. Is a nesting depth of 3 right, or should it be 2? Or should it come from tech?
2. Should a bus be built from missiles already in stock (as built: the carried missiles are build inputs), or have the carried missiles' cost and build points rolled into the bus?
3. Should a bus always fuze at its release range (as built), or should its Contact and Timer triggers mean something else?
4. Released missiles go straight to Terminal (ThrustToTarget). Should they coast or boost first when the target they were given is far away?
5. Missiles are dealt out over targets in turn, the bus's target first. Should more go to the bus's target, or should the split be weighted by size or threat?
6. Hostile means "a ship of another faction whose stance is Hostile, or missing". Should Neutral ships, colonies or stations also be targets?
7. Laser rods are dealt out in turn over every ship in reach. Should all rods go to the target unless a design option says otherwise?
8. Lasing efficiency is a fixed 0.001 and the rod radius a fixed 5 mm. Should a tech raise them? Should the divergence come from rod length?
9. The laser device's blast and prompt radiation are not modelled (no `BlastHit`). Add a blast for the nuclear yield?
10. The laser device mass formula (100 kg × kt^(1/3) + 5 kg per rod) is a placeholder. Please confirm or give numbers.
11. Old saved component designs with Payload Type 2 were submunitions but now load as bomb-pumped lasers (the old index was wrong, and those designs never did anything). Is that acceptable, or should they be converted on load?
12. `OrdnanceLaserPayload` (a ship laser design in a missile) is still undelivered and was kept because the parked Client window refers to it. Remove it later?
13. Other ships hit by rods are taken at their current position, not where they were at the burst (up to one 5 s tick earlier). Good enough?
14. One released entity per bay slot stands for the whole bus salvo. Should each bus in a salvo get its own entities and spread?
