# Ground Kit: weapons designed from templates

Built 2026-12-27, tests pass, **not played**. The player sets up a weapon for soldiers or vehicles with sliders, under **Ground Kit** on the
Design screen, and puts it in a unit under **Ground Units**. The units themselves are in
[ground combat: tables](ground-combat-tables.md#designing-a-unit).

## What a template is

`GameData/basemod/groundKitTemplates.json`, type `GroundKitTemplate` (`GroundKitTemplateBlueprint`). A mod can add its own or change these,
without code. A template has:

| Field | What it is |
|---|---|
| `Properties` | What the player sets: a slider (`Min`, `Max`, `Step`, `Log`), a choice (`Options`, the value is the place in the list) or a switch (`Toggle`, 0 or 1). |
| `Formulas` | Named NCalc formulas, in any order. Each may use the properties and the other formulas. |
| `Checks` | `When` is true: the weapon cannot be saved, and `Text` says why. The first that holds is shown. |
| `Stats` | Lines of the *Statistics* table. |
| `Component` | The weapon, as any `GroundComponent` of `groundCombat.json`. |
| `Rounds` | Each kind of round it may fire: when it does, the `GroundRound`, the `GroundComponent` that holds the ammunition, and how many of those a unit takes. |
| `Presets` | Values to start from. |

A text that begins with `=` is a formula, and `{CalibreMm:0.##}` in a text is a value with a number format. A formula that is wrong stops the
preview with the template's id and the formula in the message.

`GroundKitDesigner.Make` turns a template and values into the weapon, its rounds and their ammunition. All sizes 0 means that a soldier
carries it, as for the weapons of the game data.

## The three templates

- **Chemical Slugthrower**, 4.5 to 155 mm: calibre, barrel length, propellant charge, loading, rate of fire, indirect fire, and ball,
  armour-piercing, sabot, high-explosive, fragmentation and smoke rounds. Muzzle speed comes from the energy of the propellant (4 MJ/kg), of
  which a longer barrel uses more; recoil from the momentum of shot and gas; the mount from the recoil. A direct shot reaches as far as air
  drag leaves it fast enough. A howitzer lobs to about a third of the range it would have without air.
- **Energy Weapon**: pulse energy and length, wavelength, aperture, focus distance, firing rate, capacitor reserve. The spot is that of a
  diffraction-limited beam with some loss (1.2 times). Air takes its share by wavelength, and smoke as for any laser.
- **Railgun**: bore, dart length, rail length, muzzle velocity, firing rate, capacitor reserve, tungsten or steel dart. The rails bear 700 MPa,
  which bounds muzzle velocity for a rail length. Capacitors and cooling come from the energy of a shot and the rate.

A soldier can carry a weapon of at most 20 kg that kicks with at most 75 N s, or a laser of at most 20 kg with a lens of at most 150 mm. Rails
are at most 1.2 m for that. Heavier ones go in a vehicle or on a carriage, and have the size of a gun there: whether one fits is up to the bay of
the chassis.

## Saving

`PreviewGroundKit` asks what a weapon would be like, and `SaveGroundKitCommand` saves it. As a unit design, it goes into the game's own copy of
the mod data, is saved with the game and is never changed again; a better one is a new one. The ids are `kit-<faction>-<number>`,
`kit-<faction>-<number>-<round>` and `kit-<faction>-<number>-<round>-load`. `OwnerFactionId` keeps the weapon and its rounds from other factions: they
do not see them, and `GroundDesigner.Problem` refuses a unit with them. The values it was made with are kept (`TemplateValues`), so that it can
go back on the sliders.

A game that was saved before there were templates gets those of its mods when it is loaded (`GroundKitDesigner.AfterLoad`).

## The Design screen

`DesignTabs`: *All designs*, *Ships*, *Ship Kit* (the parts of ships, dev tool key `component-design`), *Facilities*, *Ground Units* and
*Ground Kit*. *All designs* has tiles of each kind, and of missiles.

- **Ground Units** (`GroundUnitDesignWindow`) holds the `GroundUnitDesigner`. *Open Ground Unit Designer* in the Ground Forces panel leads to it, and
  *Put it in a group* leads back.
- **Ground Kit** (`GroundKitDesignWindow`) is laid out as the ship kit and facility designer is. Under the templates is all the ground kit there
  is. A click on something of the game data shows what it is; a click on a weapon of one's own puts it on the sliders.

Tests: `GroundKitDesignTests` (templates, saving, clashes, saved games), `ArmyTests.DesignScreen.cs` (the windows, without a display) and
`DesignTabsTests`.
