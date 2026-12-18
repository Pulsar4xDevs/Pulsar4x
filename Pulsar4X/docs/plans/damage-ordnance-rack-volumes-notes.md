# Ordnance rack volumes: notes

Status: built on `damage/ordnance-rack-volumes`. Open question 1 is settled: Jon chose to let autocannons mount on Port and Starboard, and the Tachi layout now passes (see question 1). **Not played.**

## Why

The basemod volume normalization made component `Volume` real m^3, so missiles shrank to tens of litres. The ordnance rack (`ordnance-cargo-hold`) still had `Volume = [Mass]` and stowed `Rack Size - 1 % - Cargo Transfer Rate` of ordnance. Both are in m^3, so a 2.6 t rack held about 2,500 m^3 of missiles and took 2,600 m^3 of hull. That was roughly 1,500 times too many missiles.

## Units, checked in code

- `CargoStorageAtb(storeTypeID, maxVolume)` adds `MaxVolume` m^3 to the ship's `ordnance-storage` store.
- `CargoMath.AddCargoByUnit` fills that store by `VolumePerUnit`.
- `OrdnanceDesign.VolumePerUnit` is the sum of its parts' m^3. Fuel is not counted.
- `AddStartingCount` drops anything that does not fit, and says nothing.

## What changed

`GameData/basemod/TemplateFiles/ordnance.json`, `ordnance-cargo-hold`:

| | Before | Now |
|---|---|---|
| Rack Size | kg, default 50,000 | kg of rack (racking, hoists, rammers, blast doors), default **2,500**; min 100, max 1,000,000, step 100, log scale (unchanged) |
| Mass | Rack Size | Rack Size (unchanged) |
| Total Cargo Stored (m^3 of missiles) | Rack Size − 1 % − Cargo Transfer Rate | **Rack Size / 1000**: 1 m^3 of missiles per tonne of rack |
| Packing Efficiency (new, display) | — | **0.5**: missiles fill half the rack, and cradles, aisles and handling gear take the rest |
| Volume | [Mass] (m^3 = kg) | **Total Cargo Stored / Packing Efficiency**: 2 m^3 per tonne, 500 kg/m^3 empty |
| Size Efficiency | Rack Size × 1 % (display) | removed |
| CrewReq | Size Efficiency × 0.1 | Rack Size × 0.001 (the same number) |

The transfer rate is no longer taken off the capacity. That subtraction mixed kg/h with m^3.

What this gives:
- Warp Tech's `Ordnance Rack 2.5t` (Rack Size 2627) stows 2.63 m^3 in 5.25 m^3 of hull.
- That is 98 of the 25 kg stock missiles (SRB + 5 kg prox-frag + seeker, 0.027 m^3 each), 390 Expanse Darts or 1 Hydra MIRV.

`GameData/scenarios/expanse-flashpoint/designs/shipDesigns.json`: the Truman carries **4** magazines instead of 2.
- Each Hydra MIRV is 2.0 m^3, because its 1,000 kg submunition bay is packed at 500 kg/m^3.
- 4 launchers × 8 MIRVs is 64.2 m^3. Two 20 t magazines now hold only 40 m^3.
- With 4 magazines it is 64.2 of 80 m^3, and the Truman goes from about 215 t to 257 t.

The `flashpoint-design-magazine` itself is unchanged: 20 t, 20 m^3 stowage, 40 m^3 of hull.

Starting fill after the change:

| Ship | Fill |
|---|---|
| Truman | 64.2 / 80 m^3 |
| Donnager | 33.7 / 40 m^3 |
| Tynan | 32.3 / 40 m^3 |
| Morrigan (BPL) | 1.6 / 20 m^3 |
| Torpedo and swarm-rack ships | about 0.2 / 20 m^3 |

Missile volumes are not changed.

## Tests

`Pulsar4X.Tests/Weapons/OrdnanceRackCapacityTests.cs`:
- `StockRack_2_5t_HoldsDozensOfStockMissiles_AndIsTwiceItsCapacityInVolume`
- `ExpanseWarships_StartWithEveryMissile_AndRoomToSpare`. Every armed flashpoint ship, task force and reserve, holds 8 per launcher with at least 15 % of its ordnance store free.

Focused run (`OrdnanceRack`, `ComponentVolumeNormalizationTests`, `MirvCarrierTests`, `ExpanseCombatScenarioTests`, `Pulsar4X.Tests.Layout`): 81 pass, 1 fails.
- The failure is `ExpanseCombatScenarioTests.EveryWarshipDesign_HasACleanLayout...`, on the Tachi. See open question 1.

## Open questions for Jon

1. **The Tachi layout failed before; fixed.** The error was "Light Autocannon #1/#2: Fore clear arc is blocked by Keel Railgun".
   - The keel railgun and both light autocannons were fore-only, with a 180° clear arc (`kinetics.json` Shape).
   - The Tachi used to pass only because its 20,000 m^3 magazine made a huge hull.
   - Jon's choice: allow autocannons on Port and Starboard as well. `autocannon` in `kinetics.json` now has `Placement.Faces` = `Fore, Port, Starboard`; the railgun stays Fore only.
   - The solver needs no change: with a symmetric style it pairs exposed slots that may use both sides, so an even number of autocannons goes to Port/Starboard as mirrored pairs. The Tachi's two light autocannons now sit on the port and starboard shoulders near the bow, and the keel railgun keeps the fore face.
   - Side effect: every ship with an even number of autocannons now carries them on the sides (Xerxes, Tynan, Skiff too), not only when Fore is full.

2. Is 1 t of rack per m^3 of missiles, at 50 % packing, the right density?
   - It gives "dozens to about a hundred" 25 kg missiles per 2.5 t rack.
   - 2 t/m^3 would give about 50, but the Expanse magazines would have to double in mass.
3. The Hydra MIRV's bay (`Bay Capacity` 1,000 kg, set in `ExpanseFlashpointStart.CreateOrdnance`) is about 7× what its 4 Darts need, so a MIRV is 2 m^3.
   - Shrinking it to about 200 kg would make a MIRV about 0.4 m^3, and the Truman could go back to 2 magazines.
   - Not done, because missile volumes were out of scope.
4. Missile fuel adds mass but no volume (`OrdnanceDesign` sums part volumes only). Should fuel count toward stowage volume?
5. `AddStartingCount` drops any part of a starting load that does not fit, and says nothing. Should a short starting load log or throw?
6. Truman instead gets 4 magazines rather than a new 40 t "heavy magazine" design. Do you prefer a separate design?
7. The Cargo Transfer Rate (default 50,000 kg/h) and Transfer Range defaults are unchanged. Do they need sizing to the new, smaller racks? (19 Dec 2026, ordnance-rack-rate-1219: the rate is kg/h and the rack's transfer part now gets it / 3600 as kg/s; before, the kg/h number went in as kg/s. The defaults are still unsized.)
