# Crew requirements sanity pass: notes

Status: built on `damage/crew-requirements`, tests pass, **not played**.

## Why

Jon, playtesting the Expanse scenario: "the mcrn ships all had not enough crew as well. and the crew sizes looked pretty big". Every Expanse warship needed 4 to 8 times the crew its quarters could house. The Skiff needed 80 crew and had 10 bunks. The Donnager needed 489 and had 100. Most of that came from point defence, ordnance magazines, fire control and reactors.

## What changed

Crew formulas in `GameData/basemod/TemplateFiles` (ship-mountable parts). `CrewReq` is truncated to an int.

| Template | Before | Now | Example (before → now) |
|---|---|---|---|
| `ciws-turret`, `point-defence-mount` (`pointdefence.json`) | `Max(1, 0.16 * Pow([Mass], 0.65))` | `Max(1, 0.02 * Pow([Mass], 0.55))` | CIWS 5.2 t 41 → 2; PD mount 6.9 t 50 → 2; improvised PD 5 t 40 → 2 |
| `ordnance-cargo-hold` (`ordnance.json`) | `Rack Size * 0.001` | `Max(1, 0.01 * Pow(Rack Size, 0.5))` | 20 t magazine 20 → 1; 1,000 t → 10 |
| `missile-electronics-suite` (`ordnance.json`, a missile part) | `[Mass]` | `0` | like the other missile parts; it never reached a ship's crew |
| `missile-launcher` (`weapons.json`) | `1` | `Max(1, 0.02 * Pow([Mass], 0.55))` | 3 t tube 1 → 1; 30 t → 5 |
| `beam-fire-control` (`electronics.json`) | `Max(1, 0.16 * Pow([Mass], 0.65))` | `Max(1, 0.05 * Pow([Mass], 0.6))` | stock 150 kg director 4 → 1 |
| `passive-sensor` (`electronics.json`) | `Max(1, 0.05 * Pow([Mass], 0.75))` | `Max(1, 0.02 * Pow([Mass], 0.6))` | 10 t array 50 → 5 |
| `reactor` (`energy.json`) | `Max(1, 0.0275 * Pow([Mass], 0.75))` | `Max(1, 0.01 * Pow([Mass], 0.7))` | 2 t 8 → 2; 25 t 54 → 11 |
| `alcubierre-warp-drive` (`engines.json`) | `Max(1, 0.0275 * Pow([Mass], 0.75))` | `Max(1, 0.01 * Pow([Mass], 0.7))` | 2 t 8 → 2; 8 t 23 → 5; 32 t 65 → 14 |

Unchanged: railgun, autocannon and laser (already `0.02 * mass^0.6`, 1 to 3 crew on these ships); bridges; surveyors; cargo, passenger, shuttlebay and construction bay; the steam turbine (flat 3); reaction engines (0); planetary installations.

Expanse `designs/shipDesigns.json`: the Skiff gets a second 10-bunk crew quarters (10 → 20 bunks), and the Tachi a third (20 → 30), because 19 crew in 20 bunks left no margin. Both layouts stay clean (no errors, no warnings).

## Expanse warships (same on UNN, MCRN and OPA)

| Ship | Mass | Crew before | Bunks before | Crew now | Bunks now |
|---|---|---|---|---|---|
| Donnager-class Battleship | 227 t | 489 | 100 | 46 | 100 |
| Truman-class Dreadnought | 258 t | 389 | 100 | 40 | 100 |
| Tynan-class Heavy Gunship | 167 t | 151 | 75 | 25 | 75 |
| Leonidas-class Cruiser | 99 t | 181 | 50 | 21 | 50 |
| Tachi-class Corvette | 77 → 79 t | 128 | 20 | 19 | 30 |
| Morrigan-class Patrol Destroyer | 71 t | 125 | 20 | 16 | 20 |
| Xerxes-class Destroyer | 70 t | 121 | 20 | 15 | 20 |
| Pella-class Raider | 68 t | 79 | 20 | 13 | 20 |
| Skiff-class Gunboat | 55 → 57 t | 80 | 10 | 13 | 20 |

Stock warp-tech designs also drop: Sanctum Adroit Gunship 28 → 21, Ob'enn Dropship 51 → 44, Surveyor 36 → 32, Colony Ship 43 → 37 (`CrewFormulaTests`).

## Tests

- New: `Pulsar4X.Tests/ComponentCrewRequirementsTests.cs`. It checks that no ship-part template takes crew linearly from mass; that CIWS, PD, reactor, warp drive, launcher and rack need 1 or 2 crew when small and a bounded few when large, with less crew per kg; and that every Expanse warship on all three sides has bunks for its crew, no designer crew warning, a total in range (5 to 40 for small ships, 150 for cruisers, 500 for capital ships), no part above 8 crew, and every ship at sea fully crewed. It fails on the old data.
- Updated: `CrewFormulaTests` (warp drive sizes, stock fire control, stock design totals) and `EnergyPhase6Tests.Crew_CountsEveryComponent` (2 t warp drive 8 → 2).

## Open questions

1. Totals are below the lore bands (Donnager about 46, not 150 to 400). These hulls are 57 to 258 t and crew is summed from parts. Marines, damage control and hotel staff are not modelled. Should there be a hull-size crew term, or bigger bridges on capital ships?
2. The big ships now have many spare bunks (Donnager and Truman 100 for 40 to 46, Tynan 75 for 25, Leonidas 50 for 21). The quarters were left alone to avoid layout churn. Trim them, or keep them as room for marines?
3. The brief named `ordnance.json:460` (`[Mass]`) as the cause. That is the missile electronics suite, a part on a missile, so it never counted toward a ship's crew. The ship launcher in `weapons.json` was a flat 1. The real causes were PD/CIWS (41 to 50 each), magazines (20 each), fire control and reactors.
4. `passive-sensor`, `railgun`, `autocannon` and `laser-weapon` can also be planet installations, so a planetary sensor now needs fewer workers too.
