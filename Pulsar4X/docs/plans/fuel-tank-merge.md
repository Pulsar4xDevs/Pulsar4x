# Fuel tank merge (backlog item 25, engine and data part)

Status: engine and data built 2026-12-07, tests in `FuelTankMergeTests`. Open: the designer widget (Uxie, Client)
and the Tweaker items below. Runner: Progex (engine and data).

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
* Per-material values, each an `if()` chain on `Shell Material` (the dedicated-mine `Mineral Type` pattern):
  `Shell Thickness` (m), `Shell Density` (kg/m^3), `Shell Areal Mass` (kg/m^2), `Build Points per kg`,
  `Credits per kg` (all `GuiTextDisplay`, so the designer shows them), and the resource shares
  `Stainless Steel Share`, `Aluminium Share`, `Carbon Fibre Share` (`GuiHint None`).
* `Dry Weight = 1.333 * Pi * (Pow(r,3) - Pow(r - t, 3)) * density + (4 * Pi * r * r) * arealMass`.
  The first term is the stainless tank's exact text with t and density as properties; the second is the fuel hold's
  exact text with 23.5 as a property. A material uses one term and zeroes the other, and adding 0.0 is exact.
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

| label | id | thickness | density | areal mass | BP/kg | credits/kg | resources |
|---|---|---|---|---|---|---|---|
| Stainless steel | `stainless-steel` | 4 mm | 8000 | 0 | 0.1 | 1 | stainless 1.0 |
| Aluminium | `aluminium` | 10 mm | 2700 | 0 | 0.15 | 1.1 | aluminium 1.0 |
| Carbon fibre | `carbon-fibre` | 11 mm | 1600 | 0 | 0.5 | 4 | carbon-fibre 1.0 |
| Mixed steel and aluminium (legacy fuel hold) | `legacy-fuel-hold` | 0 | 0 | 23.5 | 1 | 1 | stainless 0.75, aluminium 0.25 |

Default: stainless steel. An id that is not in the table (a typo, a label typed instead of an id) falls back to the
stainless steel numbers in every chain, so the design still builds as the old default tank.

The legacy option exists only so old fuel-hold designs keep their numbers exactly. It is flagged: Jon may prefer to
drop it from the dropdown later (it would still have to compute for old designs).

Carbon fibre is new: a refined material in `materials.json`, made at the refinery from hydrocarbons like stainless
steel is made from iron. It is not unlocked by any tech or start list yet, so a carbon fibre tank can be designed but
not built until something unlocks the material. That choice is left to Jon.

## Old ids, old property names, saves

Template ids: there is no former-id mechanism for templates (only `FormerNames` on properties, added for the thermal
plant's Size to Output rename, and `TechIdMigration` for tech ids). Chosen: a `FormerIds` map on
`ComponentTemplateBlueprint`, old id to the design inputs that reproduce a design of the old template:

    "FormerIds": {
      "fuel-cargo-hold": [ { "Key": "Shell Material", "Value": "legacy-fuel-hold" }, { "Key": "Tank Radius", "Value": 8 } ],
      "stainless-steel-fuel-tank": [ { "Key": "Shell Material", "Value": "stainless-steel" }, { "Key": "Tank Volume", "Value": 2500 } ]
    }

The presets are the old template's defaults, applied before the design's own properties. So an old hold design keyed
`Tank Radius` becomes a legacy-material tank with radius as its input, and an old stainless design keyed
`Tank Volume` is a stainless tank with volume as its input.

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

* Old stainless design (volume input): material `stainless-steel` gives t 0.004, density 8000, areal mass 0, BP/kg
  0.1, credits/kg 1, stainless share 1. The shell term is the old text, the area term is 0.0, `[Mass] * 0.1` and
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
  * Read-only stats (`GuiTextDisplay`): `Shell Thickness` (m), `Shell Density` (kg/m^3), `Shell Areal Mass`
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

* Done 2026-12-07 (Tweaker). Stainless stays 4 mm at 8000 (32 kg/m^2) for the old-design rule. Aluminium 10 mm at
  2700 (27 kg/m^2, 0.84 of stainless; was 6 mm, 16.2), 0.15 BP/kg, 1.1 credits/kg (was 1.5, so the aluminium tank still
  costs fewer credits than stainless). Carbon fibre 11 mm at 1600 (17.6 kg/m^2, 0.55 of stainless and 0.65 of
  aluminium; was 5 mm, 8), 0.5 BP/kg, 4 credits/kg. Real aluminium-lithium and composite tanks save about 15 to 20 % and
  35 to 40 % against steel, not 50 % and 75 %. The carbon fibre material (2 kg hydrocarbons per kg, 0.6 refinery BP/kg,
  ten times stainless energy, 1600 kg/m^3) is unchanged.
* Open, for Jon: a fixed wall thickness gives a dry mass fraction that falls with radius (3 t rho_shell / (r rho_fuel)).
  Against methalox (1197 kg/m^3), dry / (dry + fuel) for stainless is 5.6 % at 10 m^3, 2.7 % at 100, 0.9 % at 2500
  and 0.3 % at 100,000; no thickness puts every size in a 5 to 10 % band. A thickness proportional to radius (a pressure
  vessel, t = k r) would give one fraction at every size, but changes stainless and so the old-design rule.
* Carbon fibre unlock: not chosen yet.
* The zero-resource-line change, the legacy material in the dropdown, the radius slider range.
