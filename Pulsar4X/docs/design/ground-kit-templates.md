# Ground Kit: weapons and engines designed from templates

Built 2026-12-27, tests pass, **not played**. The player sets up a weapon for soldiers or vehicles, or an engine for vehicles, with sliders,
under **Ground Kit** on the Design screen, and puts it in a unit under **Ground Units**. The units themselves are in
[ground combat: tables](ground-combat-tables.md#designing-a-unit).

## What a template is

`GameData/basemod/groundKitTemplates.json`, type `GroundKitTemplate` (`GroundKitTemplateBlueprint`). A mod can add its own or change these,
without code. A template has:

| Field | What it is |
|---|---|
| `Properties` | What the player sets: a slider (`Min`, `Max`, `Step`, `Log`), a choice (`Options`, the value is the place in the list) or a switch (`Toggle`, 0 or 1). |
| `Formulas` | Named NCalc formulas, in any order. Each may use the properties and the other formulas. |
| `Checks` | `When` is true: it cannot be saved, and `Text` says why. The first that holds is shown. |
| `Stats` | Lines of the *Statistics* table. |
| `Component` | What it makes, as any `GroundComponent` of `groundCombat.json`. Without a `Kind` it is a gun; the engines have `"Kind": "Engine"`. |
| `Rounds` | For a gun, each kind of round it may fire: when it does, the `GroundRound`, the `GroundComponent` that holds the ammunition, and how many of those a unit takes. |
| `Presets` | Values to start from. |

A text that begins with `=` is a formula, and `{CalibreMm:0.##}` in a text is a value with a number format. A formula that is wrong stops the
preview with the template's id and the formula in the message.

`GroundKitDesigner.Make` turns a template and values into the weapon, its rounds and their ammunition, or into the engine. All sizes 0 means that a
soldier carries it, as for the weapons of the game data.

## The picture of a weapon

Under the sliders of a weapon is a 3D picture of it, of the same boxes and poles as the figures in the 3D battle. `GroundWeaponShape.Of` decides
from the template's properties, the values and `ForSoldiers` what it looks like, `GroundModel3D.MakeWeapon` makes the model, and
`GroundWeaponPicture` shows it. It goes by the names of the properties, not by the template's id: `CalibreMm` with `BarrelCalibres` is a gun,
`ApertureMm` a laser, and `BoreMm` with `RailM` a railgun. A weapon template of a mod with none of these has no picture, and nor has an engine.
Barrels and rails have their real length, up to 2 m in the hand and 9 m on a carriage. The figures in battles do not take the shape of the
weapon they carry: `GroundGroupView` does not say which one that is.

## The weapon templates

- **Chemical Slugthrower**, 4.5 to 155 mm: calibre, barrel length, propellant charge, loading, rate of fire, [optics and support](#small-arms),
  indirect fire, and ball, buckshot, armour-piercing, sabot, high-explosive, fragmentation and smoke rounds. Muzzle speed comes from the energy of the propellant (4 MJ/kg), of
  which a longer barrel uses more; recoil from the momentum of shot and gas; the mount from the recoil. A direct shot reaches as far as air
  drag leaves it fast enough. A howitzer lobs to about a third of the range it would have without air.
- **Energy Weapon**: pulse energy and length, wavelength, aperture, focus distance, firing rate, capacitor reserve. The spot is that of a
  diffraction-limited beam with some loss (1.2 times). Air takes its share by wavelength, and smoke as for any laser.
- **Railgun**: bore, dart length, rail length, muzzle velocity, firing rate, capacitor reserve, tungsten or steel dart. The rails bear 700 MPa,
  which bounds muzzle velocity for a rail length. Capacitors and cooling come from the energy of a shot and the rate.

A soldier can carry a weapon of at most 20 kg that kicks with at most 75 N s, or a laser of at most 20 kg with a lens of at most 150 mm. Rails
are at most 1.2 m for that. Heavier ones go in a vehicle, and have the size of a gun there. Its hull is wrapped round it.

### Small arms

**Rate of fire.** `RoundsPerMinute` is what fights use, not a limit: `RoundsPerBeat` is 5 times it, for a beat of 5 minutes (`Clash.BeatMinutes`). A group
that moves or is suppressed fires half of it, a pinned one a quarter. Inside, a weapon fires `Interior.FireRateFactor` (6) times as fast. The
line *Limit of the loading* only says how far the slider may go with that loading and those cartridges.

**Optics and support** are for a weapon that a soldier carries. A vehicle or carriage aims and steadies its gun already, so there they do and weigh
nothing. The defaults, iron sights and no support, change nothing.

| | Weight | Precision parts | Spread | Place error | On the move |
|---|---|---|---|---|---|
| Red dot | 0.25 kg | 0.5 kg | x 0.85 | x 0.9 | spread x 0.85 |
| Magnified scope | 0.7 kg | 2 kg | x 0.45 | x 0.6 | nothing |
| Ballistic optic | 1.1 kg | 5 kg | x 0.3 | x 0.45 | nothing |
| Bipod | 0.3 kg + 4 % of the gun | | aim x 0.7, rate of fire x 0.4 | | nothing |
| Tripod | 4 kg + 30 % of the gun | | aim x 0.5, rate of fire x 0.2 | | nothing |

Spread is (14 x aim + 0.7 x rate of fire a minute) x optics, times the barrel's share. The place error is `Clash.PersonPlaceErrorM`: how far off
shooters are about where a target lies (5 m). It counts more than the spread up to some 300 m, so a scope has to help with it as well (`PlaceErrorShare`).
Precision parts are cargo goods on top of those by weight (`ExtraGoods`). Fights inside have one chance to hit for all weapons, and take no
notice of either.

**Ball and armour-piercing.** Ball is soft lead (`round-lead`, 5 HB). DamageSim3D takes how deep a round goes from that hardness: at the 15 HB of
hardened lead, 9 mm ball went through 6 mm plates with 68 % of its hits, now 6 %. Below 30 mm armour-piercing shot is a hard core in a jacket, more so the smaller the
bore, fully from 15 mm down. Two shares of a round say what the material alone does not:

- `ArmourShare`: what armour takes out of it, against full-calibre steel shot. 0.2 for armour-piercing at 5.5 mm, 0.44 at 13 mm, 1 from 30 mm.
  Only the Simple engine reads it, which knows neither the hardness nor the core of a round.
- `WoundShare`: what it does to the parts of a person, on every engine. Ball 1.15, a pellet 2, a small high-explosive shell 1.5.
  Armour-piercing up to 9 mm 0.45, which is under the half of a vital part that puts a person out (`LostAtDamage`): one hit wounds, and a second one
  puts out. It grows to 0.65 at 13 mm and 1 from 20 mm; a sabot dart has 0.05 less. A vehicle takes no notice of it.

**Small bores with large rounds.** Sabot and high explosive begin at 12 mm, fragmentation at 20 mm: a smaller shell has too little case to break up.

**Buckshot**, for 12 to 20 mm and at most 45 calibres of barrel: half as many 8.4 mm pellets as the bore has millimetres. A round with `Pellets` has the
calibre, weight and duel tables of one pellet. They fly apart by `PatternMrad`, and those that hit all hit the same man (`ClashState.PelletsOn`),
in the open and inside. Each counts as a hit in the reports, so there can be more hits than rounds. A weapon for buckshot alone has a lighter
barrel and mount.

A game that was saved before these keeps the template it was saved with, and its plates and rounds: they are there in new games only.

## The engine templates

- **Combustion Engine**, 30 to 1500 kW, diesel or petrol: compact and cheap. Petrol is lighter and burns 30 % more.
- **Gas Turbine**, 60 to 3000 kW: much lighter and smaller, and thirstier, small ones most of all. A heat exchanger saves up to 30 % of the fuel
  for weight and room.
- **Electric Drive**, 30 to 1500 kW: motors with a *fuel cell*, which goes about 1.8 times as far on the same fuel as a diesel, runs in thinner air
  and is easily damaged; or with a *micro-reactor*, which needs neither fuel nor air, and weighs from 3.6 t.

All have power, fuel tanks (a reactor has none), a casing that takes more hits for more weight, and a switch for **oxygen of its own**, with which
an engine runs in a vacuum and goes less than a quarter as far. The weight counts the full tanks, as that of the stock engines seems to.
Fuel for a kilometre is that of the engine at 40 % of its power at 14 km/h.

| 100 kW, 150 kg of fuel | Weight | Burns | Range | Hit points |
|---|---|---|---|---|
| Stock truck engine | 600 kg | 0.5 kg/km | 300 km | 40 |
| Diesel | 518 kg | 0.66 kg/km | 228 km | 33 |
| Gas turbine | 398 kg | 1.2 kg/km | 125 km | 28 |
| Fuel cell | 538 kg | 0.37 kg/km | 404 km | 24 |

### What an engine does in a fight

Besides `FuelKg` and `FuelKgPerKm`, which the stock engines have, an engine of any `GroundComponent` can have two more fields. Both are 0 for the stock
engines, which drive anything anywhere as they did.

- `HaulsKg`: the weight of vehicle, itself included, that it drives at full speed. A heavier vehicle is slower by as much, but never slower than one
  that is pushed (`ClashRunner.SpeedOf`). More power than that does nothing: in contact vehicles go as fast as the fight allows
  (`Clash.VehicleSpeedMs`), not as fast as they could. The templates give 100 kg for each kW (`KwPerTonne`, 10). Several engines in one vehicle add up.
- `NeedsOxygenKPa`: the partial pressure of oxygen it needs. A group with such an engine stands still in a fight where there is less, and its
  trucks fetch nothing in the night. Combustion engines and turbines need 8 kPa (Earth has 21, and 11 at 5000 m), a fuel cell 4. The air is that
  of the body (`GroundBattle.OxygenKPa`). A battle that was saved before it was kept has enough for all.

Fuel goes down between the clashes of a battle, by the way driven and a share of the tanks each day (`Battle.FuelShareADay`), and trucks bring it up. A
vehicle with a reactor takes none of it.

Not built:

- The march of an army takes no notice of the air, of power or of fuel. It did not of fuel before.
- Thin air does not weaken an engine; it runs or it does not.
- A kilogram of any engine costs the same goods, so a reactor takes no uranium and is only dear by its weight.
- Batteries: the trucks bring kilograms of fuel, and nothing recharges.
- As with the weapons, no template needs research.

## The stock weapons and engines

Nine guns and three engines of `groundCombat.json` name a `Template` and `TemplateValues` as well: rifle, light and coaxial machine gun, 30 mm autocannon, 75 mm
gun, 75 mm and 105 mm tank guns, 105 mm howitzer, laser rifle, and the truck, troop carrier and tank engines. They open on the sliders, to compare with and to
make one's own from.

- Their own figures, rounds and ammunition count in the game, and are what they were. The values are those with which the template comes nearest, and
  `GroundKitStockTests` says how near. After a change to a template or to a stock figure, look at that test.
- `GroundComponentView.Facts` and `GroundKitStats.Facts` say what a weapon or engine is under the same names, so the designer shows the two side by side.
- A copy has the figures of the sliders. That of the coaxial machine gun is a soldier's, since the template has no light gun for vehicles. The stock
  engines pull any weight and need no air; a copy does not.
- The guided missile launcher has no template: none has guided missiles or ways to fly them.

## Saving

`PreviewGroundKit` asks what a weapon or engine would be like, and `SaveGroundKitCommand` saves it. As a unit design, it goes into the game's own copy of
the mod data, is saved with the game and is never changed again; a better one is a new one. The ids are `kit-<faction>-<number>`,
`kit-<faction>-<number>-<round>` and `kit-<faction>-<number>-<round>-load`. `OwnerFactionId` keeps the weapon and its rounds, or the engine, from other
factions: they do not see them, and `GroundDesigner.Problem` refuses a unit with them. The values it was made with are kept (`TemplateValues`), so that
it can go back on the sliders.

When a game is loaded it gets the templates of its mods that it does not have (`GroundKitDesigner.AfterLoad`), such as those of engines in a game
from when there were only weapons. Those it has stay as they were saved. Its stock weapons and engines get the template and values that the mods have for them
now, and keep every figure they were saved with.

## The Design screen

`DesignTabs`: *All designs*, *Ships*, *Ship Kit* (the parts of ships, dev tool key `component-design`), *Facilities*, *Ground Units*,
*Ground Kit* and *Ground Groups* (the [builder](ground-combat-tables.md#groups-and-formations) of the Ground Forces panel). *All designs* has tiles of each kind, and of missiles.

- **Ground Units** (`GroundUnitDesignWindow`) holds the `GroundUnitDesigner`, laid out as the ship designer is. On top is a bar with the name, whether
  the design can be saved, the planet it is for, and *Save*. The sidebar has the tabs *Parts* (a click on *+ Add* puts one in) and *Inspect* (the part that is picked: its place,
  ammunition and figures), and under them *All Ground Units* with *Create New Design* (soldier, vehicle or aircraft) and *Copy Design*. The picture is in the middle. On the right are the tabs *Design*
  (arrangement, components and armour), *Stats*, *Test Fire* and *Check* (what is wrong, with links to parts that overlap, saving, and *Put it in a group*). Under 800 pixels the right side
  and the picture share tabs, under 640 all of it is in tabs. A click on a saved design puts a copy on the table, and a right click deletes one's own.
  *Open Ground Unit Designer* in the Ground Forces panel leads to it.
- **Ground Kit** (`GroundKitDesignWindow`) is laid out as the ship kit and facility designer is. Under the templates is all the ground kit there
  is. A click on a design of one's own, or on a stock weapon or engine, puts it on the sliders; a click on anything else shows what it is. *Compare With*
  sets any stock design or one's own beside the sliders. *All designs* has the stock ones after one's own, marked *Stock*. An engine fits any vehicle,
  because the [hull](ground-combat-tables.md#hulls) is wrapped round it.

### What a round does

The *Rounds* box has a table for each round (`GroundKitStats.Damage`): the share of hits that put a target out of the fight, and after a + the share
that only wound somebody or break something. The targets are four designs of the game data, the soldier, truck, carrier and tank, hit from ahead and in the open. The numbers are
those of the [duel tables](ground-combat-tables.md#tables), and there is no other measure of damage.

- **Distance.** A column for each speed band that the round is in on its way, to its range, in air as dense as Earth's. A laser weakens evenly, so
  it has one at 0 m and one at its range, mixed from the two nearest bands as a clash draws them.
- **How far shells reach** stands in a table of its own above the rounds, in metres: the effective radius in the open and on people dug in, and those of the
  blast and the fragments alone (`GroundBurstView`, from `RoundDamage.BurstOf`, by the [numbers of battles](ground-combat-clash.md#shells-and-machine-guns)). *Compare With* has it as *Radius in the open*.
- **Shells** also have a column for one fragment, and the radii in words, with what a howitzer's does when it is lobbed. Smoke does no damage.
- **Speed.** `RoundDamage` makes new tables on another thread once the sliders have rested for 150 ms. A preview never waits: it says that a round is
  not ready, the window asks again every 100 ms, and shows the numbers of before in grey.
- A draft's rounds have other ids than those it is saved with, so the saved weapon has tables of its own, whose shares may differ by the luck of 200 shots.
- What it can pierce is not shown: only a DamageSim3D that takes ground targets could say, and the one in `lib/DamageSim3D` (0.9.0) does not.

Tests: `SmallArmsTests` (optics, bipods, ball and armour-piercing, buckshot, rate of fire), `GroundKitRoundDamageTests` (what a round does), `GroundKitDesignTests` (weapon templates, saving, clashes, saved games), `GroundKitEngineTests` (the same for engines, and driving), `GroundKitStockTests` (the stock ones),
`ArmyTests.DesignScreen.cs` (the windows, without a display) and `DesignTabsTests`.
