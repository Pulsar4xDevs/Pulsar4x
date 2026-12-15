# Fuel tank merge (backlog item 25, engine and data part)

Status: engine and data built 2026-12-07, tests in `FuelTankMergeTests`. Open: the designer widget (Uxie, Client)
and the Tweaker items below. Runner: Progex (engine and data).

2026-12-11: the two legacy shells (`legacy-fuel-hold`, `legacy-stainless-tank`) were removed; old ids and legacy values now load as stainless steel, see [legacy fuel tank removal](legacy-fuel-tank-removal.md).

## Today

`basemod/TemplateFiles/installations.json` has two templates that both store `fuel-storage`:

| | `fuel-cargo-hold` ("Fuel Storage") | `stainless-steel-fuel-tank` |
|---|---|---|
| input | `Tank Radius` (slider, default 8 m) | `Tank Volume` (slider, default 2500 m^3) |
| derived | `Tank Volume = (4 / 3) * Pi * Pow(r, 3)` | `Tank Radius = Pow(3 * (V / (4 * Pi)), 1/3)` |
| `Dry Weight` | `(4 * Pi * r * r) * 23.5` (areal rule) | `1.333 * Pi * (Pow(r,3) - Pow(r - 0.004, 3)) * 8000` (4 mm shell) |
| ResourceCost | stainless 0.75, aluminium 0.25 of mass | stainless 1.0 of mass |
| CreditCost | `[Mass]` | `[Mass]` |
| BuildPointCost | `[Mass]` | `[Mass] * 0.1` |

Everything else is the same (HTK 0.5, crew 0, research 0, mounts, cargo and industry type).

The two dry-weight rules have different shapes (an area rule against a true shell-volume rule with 1.333 for 4/3),
so one physical formula with one set of numbers cannot give both exactly.

## The merged template

One template, `fuel-tank`, name "Fuel Tank". The two old entries are removed from installations.json.

Properties (names kept from the old templates so the Client's upgrade helper and saved inputs still match):

* `Tank Volume` (m^3, slider) and `Tank Radius` (m, slider): a linked pair, below.
* `Shell Material` (dropdown), below.
* Constants (`GuiTextDisplay`): `Tank Pressure` 0.3 MPa, `Safety Factor` 2.
* Per-material values, each an `if()` chain on `Shell Material` (the dedicated-mine `Mineral Type` pattern):
  `Shell Strength` (MPa), `Minimum Gauge` (m), `Shell Density` (kg/m^3), `Shell Areal Mass` (kg/m^2),
  `Fittings Mass` (kg), `Build Points per kg`, `Credits per kg` (all `GuiTextDisplay`, so the designer shows them), and
  the resource shares `Stainless Steel Share`, `Aluminium Share`, `Carbon Fibre Share` (`GuiHint None`).
* `Shell Thickness` (m, `GuiTextDisplay`) is derived from the radius, see "Shell model" below.
* `Dry Weight = 1.333 * Pi * (Pow(r,3) - Pow(r - t, 3)) * density + (4 * Pi * r * r) * arealMass + fittings`.
  The first term is the old stainless tank's exact text with t and density as properties; the second is the fuel
  hold's exact text with 23.5 as a property. A material uses one term and zeroes the other, and the legacy options
  have 0 fittings; adding 0.0 is exact.
* `Mass = Dry Weight`, `Volume = Tank Volume`, `CreditCost = [Mass] * Credits per kg`,
  `BuildPointCost = [Mass] * Build Points per kg`, `ResourceCost` = `[Mass] * share` for each of stainless-steel,
  aluminium and carbon-fibre. `ResearchCost` stays `0`: sizes and materials stay free of research.
* `DBargs` unchanged: `AtbConstrArgs('fuel-storage', PropertyValue('Tank Volume'))`.

A resource cost that comes to 0 (the shares of materials not chosen) is left out of the design's ResourceCosts, so a
stainless tank does not carry `aluminium: 0` and `carbon-fibre: 0` lines into jobs, plans and the cost list. This is
a small engine change in `ComponentDesigner.SetResourceCosts` and applies to every template; a zero line never meant
anything to a job. Flagged for review.

## Linked volume and radius

What exists: a property is either a slider input (`GuiSelectionMaxMin`) whose formula the designer replaces with a
constant, or a derived value (`GuiTextDisplay`) whose formula reads others. `GuiSelectionMinMaxRange` with
`PairedPropertyName` pairs two sliders as a low/high range; it does not derive one from the other. Nothing today lets
either of two properties be the input.

Chosen: two new optional fields on `ComponentTemplatePropertyBlueprint`, used by both sliders of the pair:

* `LinkedPropertyName`: the partner.
* `LinkedFormula`: this property's formula while the partner is the input.

The property whose `PropertyFormula` equals its `LinkedFormula` starts derived (the radius: volume 2500 is the
default input, as on the stainless tank). `ComponentDesignProperty.SetValueFromInput` on a linked property makes it
the input (constant) and puts the partner back on its `LinkedFormula`, dropping the stale dependency edge first so the
two formulas never depend on each other at once. `IsLinkDerived` tells which one is derived.

Only the input of the pair is persisted (`ComponentDesigner.CreateDesign` and `DesignerInputs.Extract` skip the
derived one), so a reload replays the same input and gets bit-identical numbers. The derived side keeps the old
formula text exactly: volume from radius is the fuel hold's text, radius from volume is the stainless tank's text.

Slider bounds: volume 1 to 1,000,000 m^3, step 1 (the stainless tank's); radius 0.5 to 62 m, step 0.1 (covers that
volume range). The old hold allowed radius up to 1,000,000 m. Saved and JSON designs are not clamped, so a bigger old
hold still loads. Only the designer slider clamps.

## Shell material

`Shell Material` uses `GuiTextSelectionFormula` with a `DataDict` (label to material id), as the dedicated mine's
`Mineral Type` does. The value is the material id string. Options:

| label | id | strength | min gauge | density | areal mass | fittings | BP/kg | credits/kg | resources |
|---|---|---|---|---|---|---|---|---|---|
| Stainless steel | `stainless-steel` | 300 MPa | 3 mm | 8000 | 0 | 50 kg | 0.1 | 1 | stainless 1.0 |
| Aluminium | `aluminium` | 250 MPa | 4 mm | 2700 | 0 | 50 kg | 0.15 | 1.1 | aluminium 1.0 |
| Carbon fibre | `carbon-fibre` | 600 MPa | 2 mm | 1600 | 0 | 50 kg | 1.5 | 12 | carbon-fibre 1.0 |
| Mixed steel and aluminium (legacy fuel hold) | `legacy-fuel-hold` | 0 | 0 (t = 0) | 0 | 23.5 | 0 | 1 | 1 | stainless 0.75, aluminium 0.25 |
| Stainless steel, flat 4 mm (legacy tank) | `legacy-stainless-tank` | 0 | 0 (t = 4 mm flat) | 8000 | 0 | 0 | 0.1 | 1 | stainless 1.0 |

Default: stainless steel. An id that is not in the table (a typo, a label typed instead of an id) falls back to the
stainless steel numbers in every chain, so the design still builds as a (new model) stainless tank.

The two legacy options exist only so old designs keep their numbers exactly: `legacy-fuel-hold` for the old Fuel
Storage hold, `legacy-stainless-tank` for the old `stainless-steel-fuel-tank` (a flat 4 mm wall at 8000 kg/m^3, no
fittings, the old text exactly). They are flagged: Jon may prefer to drop them from the dropdown later (they would
still have to compute for old designs).

### Shell model (Tweaker, 2026-12-07)

The tank is a thin-walled sphere holding its propellant at a small pressure:

    t = Max(Minimum Gauge, Tank Pressure * r / (2 * Shell Strength / Safety Factor))
    Dry Weight = 1.333 * Pi * (r^3 - (r - t)^3) * Shell Density + Fittings Mass

The shell-volume form (the template's existing text) is kept rather than 4 Pi r^2 t rho: the two agree to well under
1 % for these walls (t/r is under 1 %, the most being a 4 mm aluminium wall at the 0.5 m minimum radius), and keeping it means the legacy stainless option is
the old text exactly.

* `Tank Pressure` 0.3 MPa: a 3 bar propellant tank (pump-fed, ullage pressure only).
* `Safety Factor` 2, applied to the strength (design stress = strength / 2).
* `Shell Strength`: design allowables, stainless 300 MPa, aluminium alloy 250 MPa, carbon fibre 600 MPa (a
  conservative laminate allowable, not fibre strength).
* `Minimum Gauge`: the thinnest wall that can be made, welded and handled: stainless 3 mm, aluminium 4 mm, carbon
  fibre 2 mm. Small tanks sit on the gauge and are heavy for what they hold.
* `Fittings Mass` 50 kg: valves, feed lines and sensors, the same for every material and size. It matters only for
  small tanks (about 8 % of a 10 m^3 stainless tank's dry weight).

The gauge holds until the pressure wall is thicker: stainless to r = 3 m (about 113 m^3), aluminium to r = 3.3 m
(about 155 m^3), carbon fibre to r = 4 m (about 270 m^3). Above that the wall grows with r, so the dry fraction
levels out at about 1.5 * P * SF * rho_shell / (strength * rho_fuel): bigger tanks are more efficient up to the
crossover and then all equally efficient.

Dry fraction, dry / (dry + methalox at 819.5 kg/m^3; recomputed 2026-12-15 from the old 1197, which was too dense, see
[material data tidy](material-data-tidy.md)):

| volume | stainless old / new | aluminium old / new | carbon fibre old / new |
|---|---|---|---|
| 10 m^3 | 8.03 % / 6.69 % | 6.83 % / 3.44 % | 4.56 % / 1.47 % |
| 1,000 m^3 | 1.86 % / 2.85 % | 1.57 % / 1.18 % | 1.02 % / 0.29 % |
| 100,000 m^3 | 0.41 % / 2.84 % | 0.34 % / 1.16 % | 0.22 % / 0.29 % |

(old: flat 4 mm, 10 mm and 11 mm walls, no fittings.)

Carbon fibre is about a tenth of the stainless mass at large sizes (density/strength 2.7 against 26.7), so with the
old 0.5 BP/kg and 4 credits/kg it would have been the lightest, cheapest and quickest to build. Its BP/kg went to 1.5
and its credits/kg to 12 so a carbon tank still costs more build points and credits than a stainless one of the same
volume (at 2500 m^3: 9,067 BP and 72,540 credits against 5,997 and 59,975). Aluminium stays cheaper than stainless in
credits and build points at every size.

Carbon fibre is new: a refined material in `materials.json`, made at the refinery from hydrocarbons like stainless
steel is made from iron. It is not unlocked by any tech or start list yet, so a carbon fibre tank can be designed but
not built until something unlocks the material. That choice is left to Jon.

## Old ids, old property names, saves

Template ids: there is no former-id mechanism for templates (only `FormerNames` on properties, added for the thermal
plant's Size to Output rename, and `TechIdMigration` for tech ids). Chosen: a `FormerIds` map on
`ComponentTemplateBlueprint`, old id to the design inputs that reproduce a design of the old template:

    "FormerIds": {
      "fuel-cargo-hold": [ { "Key": "Shell Material", "Value": "legacy-fuel-hold" }, { "Key": "Tank Radius", "Value": 8 } ],
      "stainless-steel-fuel-tank": [ { "Key": "Shell Material", "Value": "legacy-stainless-tank" }, { "Key": "Tank Volume", "Value": 2500 } ]
    }

The presets are the old template's defaults, applied before the design's own properties. So an old hold design keyed
`Tank Radius` becomes a legacy-material tank with radius as its input, and an old stainless design keyed
`Tank Volume` is a legacy flat 4 mm stainless tank with volume as its input.

Where an old id is resolved:

* `ComponentDesignFromJson` (scenario and mod design JSON): finds the template by id or former id, applies the presets.
  The design's TemplateID becomes `fuel-tank`.
* `FactionDataStore.Unlock`: an old id in a start list (`colonies.json` StartingItems in early-tech and
  warp-tech-start) unlocks `fuel-tank`.
* `ModDataReferences`: a start design keyed by an old id is not reported missing.

Property names: both old templates already use `Tank Volume`, `Tank Radius` and `Dry Weight`, so no `FormerNames`
are needed. `TryGetProperty` still applies if a later rename happens.

Scenario data: the design JSON in `scenarios/testing/componentDesigns.json` and
`scenarios/warp-tech-start/designs/componentDesigns.json` keeps `stainless-steel-fuel-tank`, and the start lists keep
both old ids. They resolve through `FormerIds`, and the tests load them as they are. No scenario data changes.
(basemod and early-tech have no fuel tank design JSON; early-tech only lists the ids in StartingItems.)

Saved games: a save stores each faction's whole template library and every design with its computed numbers, so an
old save keeps its own copies of `fuel-cargo-hold` and `stainless-steel-fuel-tank` and its designs keep their stats
without being re-evaluated. An old save does not get `fuel-tank` (no tech unlocks it, and adding it would also need
carbon fibre in the save's data). Follow-up if wanted: a load step that adds `fuel-tank` to factions that hold an
old id. A new game saves and loads `fuel-tank` designs like any other.

## Reproducing both old tanks exactly

* Old stainless design (volume input): material `legacy-stainless-tank` gives t 0.004, density 8000, areal mass 0,
  fittings 0, BP/kg 0.1, credits/kg 1, stainless share 1. The shell term is the old text, the area term is 0.0, `[Mass] * 0.1` and
  `[Mass] * 1` match `[Mass] * 0.1` and `[Mass]`, and ResourceCost `[Mass] * 1` matches `[Mass]`.
* Old fuel hold design (radius input): material `legacy-fuel-hold` gives t 0 and density 0 (the shell term is
  exactly 0), areal mass 23.5, BP/kg 1, credits/kg 1, shares 0.75 and 0.25. The area term is the old text.

Tests capture the old numbers (mass, volume, capacity, credits, build points, resources, research) from the old
templates before the data change, and check the merged template gives the same numbers for the real scenario design
JSON (old ids as stored) and for fuel-hold designs (none exist in the repo data, so the test builds them with the
old id).

## API for the designer UI

Status: engine and data built 2026-12-07 (`FuelTankMergeTests`). The widget is Uxie's; nothing in the Client changed.

The designer stays the live `ComponentDesigner` on template `fuel-tank`. What the widget uses:

* Properties: `designer.ComponentDesignProperties` (or `TryGetProperty(name, out p)`), each with `GuiHint`, `Unit`,
  `Description`, `MinValue`/`MaxValue`/`StepValue` (after `SetMin()`/`SetMax()`/`SetStep()`), `Value`.
  * `Tank Volume` (m^3) and `Tank Radius` (m): both `GuiSelectionMaxMin`.
  * `Shell Material`: `GuiTextSelectionFormula`. Options are `p.GuidDictionary.Keys` (labels, in table order); the
    chosen one is `p.SelectedDictionaryKey` (label) or `p.ResultAsString` (id). Pick with
    `p.SetValueFromDictionaryExpression(label)`. `p.SyncListSelectionFromFormula()` points `ListSelection` at it.
  * Read-only stats (`GuiTextDisplay`): `Tank Pressure` (MPa), `Safety Factor`, `Shell Strength` (MPa),
    `Minimum Gauge` (m), `Shell Thickness` (m, follows the radius), `Fittings Mass` (kg), `Shell Density` (kg/m^3), `Shell Areal Mass`
    (kg/m^2), `Build Points per kg`, `Credits per kg`, `Dry Weight` (kg).
* The linked rule: `p.LinkedPropertyName` names the partner. Set either one with `p.SetValueFromInput(value)` (it
  clamps to its own slider range); it becomes the input and the partner follows. `p.IsLinkDerived` is true on the one
  that follows: show it as the computed one, and both sliders track. Only the input is saved
  (`DesignerInputs.Extract` and the design's `TemplatePropertyValues` skip the derived one).
* Computed stats of the current design: `designer.MassValue` (kg), `VolumeM3Value` (m^3, also the fuel capacity),
  `CreditCostValue`, `IndustryPointCostsValue` (build points), `ResourceCostValues` (only materials used),
  `EnergyCostValue`. Fuel capacity as the part will have it: after `designer.SetAttributes()`,
  `designer.GetAttribute<CargoStorageAtb>().MaxVolume` (store type `fuel-storage`).
* Per-material comparison for the dropdown:
  `DesignerInputs.OptionStats(FactionDataStore data, FactionTechDB techs, ComponentTemplateBlueprint template,
  IReadOnlyList<DesignerInput> inputs, string propertyName)` returns one `DesignerOptionStats(Label, Value, Mass,
  Volume, CreditCost, BuildPoints, ResourceCosts, DisplayStats)` per option, built with the other inputs as given
  (pass `DesignerInputs.Extract(designer)`). Nothing passed in changes. It works for any dropdown property.
* Legacy mapping: `ComponentTemplateBlueprint.FormerIds` (old id to the inputs that reproduce it). An old design
  shown in the designer comes in through `ComponentDesignFromJson`, or through its saved `TemplatePropertyValues`
  if it was saved after the merge. Its TemplateID is `fuel-tank`. A save from before the merge has its own old
  templates, and its old designs open on those.

## Needs Tweaker

* Superseded by "Shell model" above (2026-12-07, Tweaker). Was: stainless stays 4 mm at 8000 (32 kg/m^2) for the old-design rule. Aluminium 10 mm at
  2700 (27 kg/m^2, 0.84 of stainless; was 6 mm, 16.2), 0.15 BP/kg, 1.1 credits/kg (was 1.5, so the aluminium tank still
  costs fewer credits than stainless). Carbon fibre 11 mm at 1600 (17.6 kg/m^2, 0.55 of stainless and 0.65 of
  aluminium; was 5 mm, 8), 0.5 BP/kg, 4 credits/kg. Real aluminium-lithium and composite tanks save about 15 to 20 % and
  35 to 40 % against steel, not 50 % and 75 %. The carbon fibre material (2 kg hydrocarbons per kg, 0.6 refinery BP/kg,
  ten times stainless energy, 1600 kg/m^3) is unchanged.
* Answered by "Shell model" above: a fixed wall thickness gave a dry mass fraction that falls with radius (3 t rho_shell / (r rho_fuel)).
  Against methalox (819.5 kg/m^3; 1197 when this was written), dry / (dry + fuel) for stainless is 8.0 % at 10 m^3, 3.9 % at
  100, 1.3 % at 2500 and 0.4 % at 100,000; no thickness puts every size in a 5 to 10 % band. A thickness proportional to radius (a pressure
  vessel, t = k r) would give one fraction at every size, but changes stainless and so the old-design rule.
* Carbon fibre unlock: not chosen yet.
* The zero-resource-line change, the legacy material in the dropdown, the radius slider range.
