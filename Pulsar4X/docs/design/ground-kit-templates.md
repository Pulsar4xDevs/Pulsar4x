# Ground Kit: weapons designed from templates, and parts adjusted on the unit

Built 2026-12-27, tests pass, **not played**; those of aircraft, and [parts adjusted on the unit](#parts-adjusted-on-the-unit), engines among them, 2026-12-28. The player sets up a weapon for soldiers, vehicles or aircraft with sliders
under **Ground Parts** on the Design screen, and puts it in a unit under **Ground Units**. Engines, propellers and jet exhausts are set up on the unit itself. The units themselves are in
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
| `Kind`, `Pair` | `Weapon`, or `Engine` and `Fitting` for what is [adjusted on the unit](#parts-adjusted-on-the-unit). Only a `Fitting` can have a `Pair`. |

A text that begins with `=` is a formula, and `{CalibreMm:0.##}` in a text is a value with a number format. A formula that is wrong stops the
preview with the template's id and the formula in the message.

`GroundKitDesigner.Make` turns a template and values into the weapon, its rounds and their ammunition, or into the engine. All sizes 0 means that a
soldier carries it, as for the weapons of the game data.

## The picture of a weapon or engine

Under the sliders of a weapon is a 3D picture of it, and the unit designer shows the very same model where that part is on the unit.
`GroundPartShape.Of` decides from the template's properties, the values and the size of the part what it looks like, and `GroundModel3D.MakePart`
makes the model, in metres, with the middle of the part at 0. `GroundPartPicture` shows it in the kit designer, `GroundDesignViewer` on the unit.

- **What it is** goes by the names of the properties, not by the template's id. `CalibreMm` with `BarrelCalibres` is a gun, `ApertureMm` a laser,
  `BoreMm` with `RailM` a railgun, `DiameterMm` or `MissileKg` a missile, `BombKg` a bomb, and `CalibreMm` with `PerAttack` a rocket. An engine with
  `PowerKw` is for the ground (a turbine with `ExchangerPercent`, electric with `Source`, else with pistons), `BypassPercent` is a jet, `ShaftKw` a turboshaft
  and `ThrustKn` alone rocket pumps. A template of a mod with none of these has no picture, and stays a block on the unit.
- **Bare or not** goes by the size of the part (`SizeM`). A part without a size is carried by a soldier: it has a stock, a grip, and the bipod or tripod that is
  chosen. A part with a size goes into a vehicle or aircraft, and is bare: no wheels, trail, shield or stand. What holds it is the hull.
- **Sizes.** Barrels and rails have their real length, up to 2 m in the hand and 9 m in a vehicle. A barrel or tube too short to come out of the armour in front of it
  is drawn longer. A rack shows up to six missiles or bombs.

The figures in battles do not take the shape of the weapon they carry: `GroundGroupView` does not say which one that is.

Power armour from outside is `GroundModel3D.MakePowerArmour`: the soldier's stance with struts and servos along the limbs for an open frame, or in a plated shell with a visor for a closed one, the pack on the back, and the gun of the mount over the left shoulder. The cutaway draws the pack and the actuators where they are shot at, and behind the organs the far half of the pilot. `ArmyTests.PicturesOfPowerArmour` writes pictures of both.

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

**For aircraft and against them**

- **Aircraft and Anti-Aircraft Cannon**, 20 to 57 mm, 1 to 6 barrels: `Mount` says whether it shoots at the ground or at aircraft from an aircraft, or at both from a vehicle.
- **Guided Missile**, 60 to 200 mm: a soldier carries one whose launcher and missile weigh up to 28 kg together, and others go on a vehicle, with up to 6 tubes. It flies at the roof, the
  front or a dug-in position, as the stock one does.
- **Air-to-Ground Missile**, **Bombs** and **Rocket Pod** hang under an aircraft, and `GroundDesigner.Problem` refuses them for a vehicle. A guidance kit lands a bomb within 8 m instead of 60.
- **Anti-Aircraft Missile**, 10 to 400 kg: a launcher on a vehicle or a rack under an aircraft. Range is against warhead, and an advanced seeker costs precision parts.

A weapon makes its own rounds and their packs, as the others do. The stock packs are for the stock weapons.

### Small arms

**Rate of fire.** `RoundsPerMinute` is what fights use, not a limit: `RoundsPerBeat` is 5 times it, for a beat of 5 minutes (`Clash.BeatMinutes`). A group
that moves or is suppressed fires half of it, a pinned one a quarter. Inside, a weapon fires `Interior.FireRateFactor` (6) times as fast. The
line *Limit of the loading* only says how far the slider may go with that loading and those cartridges.

**Optics and support** are for a weapon that a soldier carries. A gun that is too heavy or kicks too hard for one, or a howitzer, does not show them, and what is set
for them does not count (the property's `When`): no weight, no goods, no effect. If only the scope or tripod makes it too heavy, they stay in view to be taken off, and do and weigh nothing.
A vehicle has a [gunner's sight](ground-combat-clash.md#aim-and-sights) instead. The defaults, iron sights and no support, change nothing.

| | Weight | Precision parts | Spread | Place error | On the move |
|---|---|---|---|---|---|
| Red dot | 0.25 kg | 0.5 kg | x 0.85 | x 0.9 | spread x 0.85 |
| Magnified scope | 0.7 kg | 2 kg | x 0.45 | x 0.6 | nothing |
| Ballistic optic | 1.1 kg | 5 kg | x 0.3 | x 0.45 | nothing |
| Bipod | 0.3 kg + 4 % of the gun | | aim x 0.7, rate of fire x 0.4 | | nothing |
| Tripod | 4 kg + 30 % of the gun | | aim x 0.5, rate of fire x 0.2 | | nothing |

**A suppressor** is for a weapon of up to 13 mm (`MostSuppressedMm`) that a soldier carries; others do not show it, and it does not count there. Its shooters are
[given away by their fire](ground-combat-clash.md#given-away-by-fire) two fifths as often (`FireSeenShare` 0.4). It weighs 0.5 kg x (calibre / 5.5 mm)^1.7, so 0.5 kg for a rifle and 2.2 kg at 13 mm, costs 0.5 kg of
precision parts, and each round suppresses 15 % less. Range, spread and rate of fire stay. Its weight does not count for whether a soldier can carry the weapon, so it never makes one a gun for vehicles.

Spread is (14 x aim + 0.7 x rate of fire a minute) x optics, times the barrel's share. The place error is `Clash.PersonPlaceErrorM`: how far off
shooters are about where a target lies: 5 m far off, and [less close by](ground-combat-clash.md#aim-and-sights). It counts more than the spread up to some 300 m, so a scope has to help with it as well (`PlaceErrorShare`).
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

Engines are not in the kit designer any more: a unit takes a stock engine, and its sliders are in the tab *Inspect* of the unit designer (`GroundFittings.TemplateOf` takes a template of the kind `Engine` for a fitting).
Untouched, it is the stock part to the last figure; once something is set it is what the template makes of the values. *Start from* has the presets. The lists are *Ground Engines* for a vehicle, and
*Air Engines*, *Propeller Engines* and *Propellers & Exhausts* for an aircraft.

- **Combustion Engine**, 30 to 1500 kW: compact and cheap.
- **Gas Turbine**, 60 to 3000 kW: much lighter and smaller, and thirstier, small ones most of all. A heat exchanger saves up to 30 % of the fuel
  for weight and room.
- **Electric Drive**, 30 to 1500 kW: only the motors, which need a power supply.

All have power and a casing that takes more hits for more weight. Fuel for a kilometre is that of the engine at 40 % of its power at 14 km/h.

### Fuel tanks and power supplies

They are parts of their own (kind `Fitting`), in the list *Fuel & Power* of the unit designer. An engine that burns fuel needs a tank, and an electric drive a power supply. Aircraft engines still have their fuel in them.

- **Fuel Tank**, set by length (0.2 to 2.4 m), width (0.2 to 1.8 m) and height (0.2 to 1.2 m). It holds `volume / 1.1 x 840` kg of fuel, from under 10 kg to 4 t; the usual 0.82 x 0.76 x 0.63 m is 300 kg. There is one fuel for all
  ground engines. With **oxygen in it** it holds `volume / 1.1 x 1000` kg of the two, an engine runs in a vacuum, and the same tank goes about a quarter as far; all tanks of the vehicle must have it. The weight counts the full tank. Several can be on one vehicle, and each is hit by itself (`GroundPartRole.Fuel`). One that is **for others** makes the vehicle a tanker: see [supplies in a clash](ground-combat-clash.md#supplies-in-a-clash).
- **Power Supply**, 30 to 1500 kW: a *fuel cell*, which needs a tank, goes about 1.8 times as far on the same fuel as a combustion engine, runs in thinner air and is easily damaged; or a *micro-reactor*, which needs neither fuel nor air, and
  weighs from 3.6 t. When it gives less than the motors need they are weaker by as much, and the stats say so.
- `FuelBurnShare` of a tank multiplies the `FuelKgPerKm` of the engine or fuel cell. `GroundPropulsion.BurnOf` adds it all up.
- **Older saves and profiles** have the tank and the power supply in the engine. `GroundTankSplit` makes them parts when a game is loaded or a profile is read: the engine gets lighter and smaller by what they weigh and measure, and each
  design gets them, so weight, fuel and range stay the same. For a time tanks were set by the kilogram and held diesel or petrol: `GroundTankShape` gives them the size that they had with as many kilograms, and the one fuel. The defaults are in the
  [notes](../agent-notes.md).

| 100 kW, with 150 kg of fuel in a tank | Weight | Burns | Range | Hit points |
|---|---|---|---|---|
| Stock truck engine | 600 kg | 0.5 kg/km | 300 km | 40 |
| Combustion engine | 518 kg | 0.66 kg/km | 228 km | 33 |
| Gas turbine | 398 kg | 1.2 kg/km | 125 km | 28 |
| Fuel cell | 538 kg | 0.37 kg/km | 404 km | 24 |

**For aircraft**

- **Jet Engine**, 5 to 200 kN: a wider fan burns up to 35 % less, and is heavier and larger. **Turboshaft Engine**, 150 to 8000 kW, for rotors. **Rocket Engine**, 15 to 600 kN,
  for thrusters, without air.
- `HaulsKg` is the weight it carries in the air at full speed, on Earth. With less than that for the aircraft, its fuel and its load, it is slower by the square root of the share, and with less than
  half it does not take off (`GroundFlight.Rate`). The stock engines of aircraft have it too now; those in an older save do not, and have no such limit.

### Propellers and jet exhausts

An aircraft with wings needs something that pushes it: `GroundPropulsion` says what its engines do with it (`Of`), and what is missing (`Problem`). Both parts are outside the hull, like tracks: they take no room, and nothing hits them.

| Aircraft | Parts |
|---|---|
| Propeller aircraft | wings, combustion engine, gas turbine or electric drive, Propeller |
| Turboprop | wings, jet or turboshaft engine, Propeller |
| Jet | wings, jet engine (or gas turbine), Jet exhaust |
| Helicopter | 1 to 6 main rotors, turboshaft engine |
| Ducted-fan VTOL | ducted-fan pods, gas turbine, jet engine, turboshaft engine or electric drive |
| Ornithopter | ornithopter wings, electric drive, combustion engine, gas turbine or turboshaft engine |

- **Propeller** (`fitting-propeller`), 1 to 4 of 1 to 5 m with 2 to 6 blades. With diameter `D` and `N` blades it suits `1080 (D/3)^3 sqrt(N/3)` kW, is good for `180 (D/3)^-0.25 (N/3)^-0.05` m/s, and weighs
  `120 (0.35 + 0.65 (D/3)^2.2 N/3)` kg. The engines carry `(suited / given power)^0.2` as much on it, from 0.4 to 1.15. The first is on the nose, two are on the wings, three are both, four are two on each wing; those on the wings must have room there.
- **Jet exhaust** (`fitting-jet-exhaust`), 1 to 4. With the nozzle `W` times as wide, thrust is `W^0.3`, speed `W^-0.2` and fuel `W^-0.4`, and a wider one weighs 200 kg for each 100 % more. A plain one weighs nothing,
  because the weight of a jet engine has it already. The **afterburner** gives 1.4 times the thrust, 1.15 times the speed and 1.8 times the fuel, weighs 150 kg, and the aircraft is spotted 1.1 times as easily.
- A kilowatt at the shaft carries 5 kg and a kilonewton 408 kg. A turboprop has 1.1 of the thrust for 0.65 of the fuel, a gas turbine on an exhaust 0.6 of what it does on a propeller. A ground engine burns 0.07 of its `FuelKgPerKm` for a kilometre
  of flight: that figure is for a vehicle at 14 km/h.
- **Fan pods and beating wings** hang on the engine themselves, and take neither a propeller nor an exhaust, nor any other lift beside them. The engine carries 0.72 of what it does on a propeller with fans and 1.3 with beating wings, for 1.5
  and 0.7 times the fuel.
- What is missing is asked of a design that is saved, not of one that is there. In an older save or profile a jet with wings and no exhaust gets a plain one for each engine (`GroundPropulsion.WithExhausts`), which changes nothing.

### What an engine does in a fight

Besides `FuelKgPerKm`, which the stock engines have, an engine of any `GroundComponent` can have two more fields. Both are 0 for the stock
engines, which drive anything anywhere as they did.

- `HaulsKg`: the weight of vehicle, itself included, that it drives at full speed. A heavier vehicle is slower by as much, but never slower than one
  that is pushed (`ClashRunner.SpeedOf`). More power than that does nothing for an advance, where vehicles go as fast as the fight allows
  (`Clash.VehicleSpeedMs`), not as fast as they could. It does make them faster [away from the enemy](ground-combat-clash.md#faster-away-from-the-enemy) and
  [on the map](ground-combat-battle.md#armies), each further kW by less. The templates give 100 kg for each kW (`KwPerTonne`, 10). Several engines in one vehicle add up.
- `NeedsOxygenKPa`: the partial pressure of oxygen it needs. A group with such an engine stands still in a fight where there is less, and its
  trucks fetch nothing in the night. Combustion engines and turbines need 8 kPa (Earth has 21, and 11 at 5000 m), a fuel cell 4. The air is that
  of the body (`GroundBattle.OxygenKPa`). A battle that was saved before it was kept has enough for all.

Fuel goes down between the clashes of a battle, by the way driven and a share of the tanks each day (`Battle.FuelShareADay`), and tankers bring it up. A
vehicle with a reactor takes none of it. A march burns it too: see [fuel, food and water](ground-combat-battle.md#fuel-food-and-water).

Not built:

- The march of an army takes no notice of the air or of power.
- Thin air does not weaken an engine; it runs or it does not.
- A kilogram of any engine costs the same goods, so a reactor takes no uranium and is only dear by its weight.
- Batteries: tankers bring kilograms of fuel, and nothing recharges.
- Ammunition needs no research of its own: see [What needs research](#what-needs-research) for the rest.
- Several engines and several propellers share the power evenly. Nothing says which engine turns which propeller.

## The stock weapons and engines

All 18 guns and 9 engines of `groundCombat.json` name a `Template` and `TemplateValues` as well. They open on the sliders, to compare with and to
make one's own from.

- Their own figures, rounds and ammunition count in the game, and are what they were. The values are those with which the template comes nearest, and
  `GroundKitStockTests` says how near. After a change to a template or to a stock figure, look at that test.
- `GroundComponentView.Facts` and `GroundKitStats.Facts` say what a weapon or engine is under the same names, so the designer shows the two side by side.
- A copy has the figures of the sliders. That of the coaxial machine gun is a soldier's, since the template has no light gun for vehicles. The stock
  engines of vehicles pull any weight and need no air, until something is set on them.
- `tank-engine`, `carrier-engine` and `truck-engine` are `Superseded` by `combustion-engine`, `gas-turbine` and `electric-drive`: the designer does not offer them for a new unit, but designs that have them keep them, with the sliders of their template.
  An engine that a player made in the kit designer stays in the lists of the unit designer, and has sliders there from its own values.

## Parts adjusted on the unit

Most other parts are adjusted in the unit designer, where they are used: the tab *Inspect*, under *On this unit*. A component names the template in `Fitting`; its `Component` has only the figures that
change. In formulas `BaseMassKg`, `BaseLengthM` and so on are those of the part as it comes, and `Count` is how many there are. The settings hold for all of one part on a unit, but for a property with `Each`, and are
kept in `GroundDesignBlueprint.Fittings`, by part and property, only where they are not the default. `GroundFittings.GearIn` gives the parts of a design as it has them, and is what everything asks:
the scene, the hull, duel tables, clashes, marches, costs and stats.

| Fitting | Parts | Settings |
|---|---|---|
| `fitting-track` | tracks | of each set: 2 to 12 road wheels, length, width, road wheel size, height, build |
| `fitting-wheel`, `fitting-axle` | gun wheel; truck axle | count, wheel size, tyre width |
| `fitting-wing`, `-rotor`, `-thruster` | both wings; main rotor; lift thruster | span and depth; 1 to 6 rotors, blade length and 2 to 6 blades; thrust |
| `fitting-legs` | walker legs | 1 to 4 pairs, leg height, joint strength |
| `fitting-fan-pods` | ducted-fan pods | 1 or 2 pairs, fan diameter, 3 to 9 blades |
| `fitting-ornithopter-wings` | ornithopter wings | 1 to 3 pairs, wing span |
| `fitting-marine-propeller`, `-marine-waterjet` | marine propeller; marine waterjet | diameter and pitch; pump size |
| `fitting-hover-skirt`, `-thrust-fans` | hover skirt and lift fan; thrust fans | size of the lift fan; fan diameter |
| `fitting-swim-drive` | swim drive | floats, size of the waterjets |
| `fitting-crew` | crew member | posture of each: reclining, sitting or standing |
| `fitting-bench` | troop bench | 2 to 10 seats |
| `fitting-vehicle-deck` | vehicle deck | 10 to 120 t of vehicles and guns; only a vessel or a hovercraft can have it, and it must float, go and lie as deep as with a full deck |
| `fitting-supplies` | supply pack, rack and crate | capacity |
| `fitting-ration-pack`, `-ration-box` | ration pack; ration box | kg of food and water: 2 to 24 in steps of 2; 10 to 600 in steps of 10. A box grows with it |
| `fitting-ammunition` | every magazine, belt, box and rack, those of one's own weapons too | rounds in each |
| `fitting-optics` | periscope, scout optics, observer kit, fire-direction suite, reconnaissance cameras, air search radar | aperture, thermal channel |
| `fitting-gun-sight` | gunner's sight, one on a vehicle or vessel with a gun | aperture: larger aims better and weighs more |
| the [engine templates](#the-engine-templates) | every engine, those that a player made before too | all that they have |
| `fitting-propeller`, `-jet-exhaust` | propeller; jet exhaust | diameter and 2 to 6 blades; nozzle width and afterburner |
| `fitting-dischargers`, `-recovery` | smoke dischargers; recovery rig | salvos; size |
| `fitting-harvester` | spice harvester rig, one on a vehicle of the ground | width of the head, size of the drum |
| `fitting-processor` | spice processor, one on a vehicle with a harvester head | capacity |
| `fitting-armour` | helmets, vests, plates and guards | thickness |

**Sets of tracks.** A track among the components is a set: one on the left and one on the right, always alike. A vehicle can have up to four of a kind (`Pair.Most`). The stock vehicles have one. In the scene and among the parts of the hull set 1 is `tank-track.1` and `.2`,
set 2 is `.3` and `.4`. Each set has settings of its own, kept under the number of the set (`Wheels.2`):

| Setting | Limits | Usual | What it does |
|---|---|---|---|
| Road wheels, each side | 2 to 12 | 6 | longer, heavier, more hit points, less ground pressure |
| Track length | 100 to 180 % | 100 | against the shortest that the wheels have room in. The gaps carry less than wheels do |
| Track width | 65 to 200 % | 100 (380 mm) | less ground pressure, heavier, wider |
| Road wheel size | 70 to 125 % | 100 | longer, higher, heavier, more hit points |
| Track height | 100 to 150 % | 100 | heavier; under the hull it lifts the vehicle |
| Build | 30 to 100 % | 100 | how solid links and wheels are: weight in proportion, hit points `0.46 + 0.54 b`; the same size and ground |

Return rollers and the sprocket are not set. They are only drawn, and the same on the desktop and in the browser:

- The sprocket is at the rear and the idler in front.
- There is a return roller on each side for every two road wheels, or for every 1.7 m of track when that is more, and never more of them than road wheels (`GroundDesignPreview.ReturnRollers`): 3 on the usual track.
  They show where there is room for them over the road wheels, as on the stock tank. A low track under the hull can be without.
- They add nothing to the weight. It is that of a track with 3 of them, which was the usual number when they could be set, so no stock vehicle changed in weight, ground pressure or research.
- They were settings until 2 Jan 2027 (`Rollers` and `Drive`). Saves and profiles that have these still load, and the values are dropped. A design that had another number of rollers changes by 1 % of the weight of its tracks for each.

Every faction can have tracks. Without Heavy Ordnance (level 1) a set is at most 380 mm wide (100 %) and weighs at most 2,000 kg, both sides together: enough for the stock troop carrier (1.8 t), not for the tank (5.6 t). The width is a gate of the property; the weight is one of the `Limits` of the fitting: a formula, the value
that it may have, and the tech for more. Tracks as they come are the heavy ones, so a faction without the tech has to set them lighter.

There were two parts before 2 Jan 2027, heavy tracks (`tank-track`) and light tracks (`light-track`). `GroundTrackMerge` puts the designs of saves and profiles on `tank-track`, with the settings that give the same wheels, width, weight and place; a short track gets up to 4 % longer. `light-track` stays in the data, superseded, for the designs
that keep it: those with `Fittings` null, and those with more than four sets in all.

Where they stand (`GroundHullLayout.Tracks`):

- One set is beside the hull, as ever, on the level of its floor.
- A further one goes inside the first, as on the Object 279. Then all tracks are under the floor and the hull sits on top of them, so the vehicle is higher. The first set is outermost.
- A set is moved as a whole: forward and back, and out from the middle. The other side is its mirror image. Its height follows from the rest: all tracks stand on the same ground.
- Sets that are in front of one another and clear of the hull stand beside it, as one set does. As soon as two are side by side, or one is moved in under the hull, all go under the floor.
- There are at least 0.3 m between the left and the right track of a set. Sets that arrange themselves keep 0.06 m from one another. Two that the player puts into one another are marked, and the design cannot be saved.
- Under the hull the tracks are in a frame of their own, which has the armour of the hull and its weight, as that of axles has. It is not drawn (`GroundBlockBlueprint.Open`). A stock tank weighs 35.0 t with one set, and 46.9 t with two: 5.6 t of it is the tracks.
- With axles too, as on a half-track, these are in front and the tracks behind them.

**Losing a track.** With one set a lost track is `MobilityOut`. With several each track has the role `GroundPartRole.Track`, and a lost one is `TrackOut`: the vehicle goes on, and its group at three quarters of its pace. With no track left on one side it is `MobilityOut` too. What
is kept of a member is flags and not which track it was, so the second hit that takes a track stops it as well. Mechanics put both right.

**The head of a harvester.** The spice harvester rig, which is the first part with `HarvestKgPerDay`, is a head that digs in front of the hull: a toothed drum under a hood, with a blade behind it and arms and a throat to the hull. It is never in the hull.

- The hull is arranged and wrapped round the other parts as if the head were not there (`GroundHullLayout.HeadOf`). Then the head is put 0.3 m in front of it, down on the ground (`GroundHullWrap.Head`). The player can move it further out, to a side, up, or behind the
  hull; put into the hull, it is pushed out at the nearer end.
- It is a block of its own, `harvester head`, with 1 mm of sheet steel and none of the armour. The thickness, slope and material of the hull do nothing for it, and the hull weighs nothing for it. The length of the hull that the designer names includes it.
- In the scene it has the role `GroundPartRole.Harvester`. With 30 % of its hit points lost it is `HarvesterOut`: the vehicle goes on and fights on, but harvests nothing until mechanics have put the head right. In armour of 300 mm a 30 mm armour-piercing shot wrecks it with 92 % of
  hits from ahead and 42 % from the side, and does nothing to the rest. The flat plan of the Simple engine has no armour beside the head either, but from straight ahead the front plate still counts, and it wrecks parts by weight: single shots do little to 6.5 t.
- There is one on a vehicle, on tracks, wheels or legs. Aircraft, vessels and hovercraft cannot have it.

| Setting | Limits | Usual | What it does |
|---|---|---|---|
| Width of the head | 50 to 150 % | 100 (5.2 m) | harvests in proportion; weight `0.25 + 0.75 w` |
| Size of the drum | 70 to 150 % | 100 (2.2 m high) | harvests in proportion; longer and higher; weight `d^1.5` |

As it comes it harvests 1,000 kg a day, times the accessibility of the deposit, and weighs 6.5 t. Without a working processor half of that is spice. The stock `spice-harvester` is 22.3 m long, 5.2 m wide and 5.0 m high and weighs 78 t, on four sets of tracks in line, with the crew in a cab and the processor in a housing on top.

**The processor of a harvester.** The spice processor, which is the first part with `ProcessKgPerDay`, makes spice of what the head digs up. `SpiceHarvesting.KgPerDay` has the yield of a vehicle: what the head digs up to the capacity of the processor is all spice, and half of the rest (`RawYieldShare`). Without a processor that is half of everything.

- It is in the hull, unlike the head, and has its armour. What is higher than the deck has a raised housing of its own, `refinery`, beside the cab, unless a gun mount sets the deck. Hopper and cyclones stand out of its roof and are looks only.
- In the scene it has the role `GroundPartRole.Processor`. Wrecked it is `ProcessorOut`: the harvester goes on with the raw yield until mechanics have put it right.
- It takes its power from the engine all the time, and the vehicle hauls so much less. An engine that is not stronger than it is a problem of the design, as is a processor without a head.

| Setting | Limits | Usual | What it does |
|---|---|---|---|
| Capacity | 25 to 250 % | 100 (1,000 kg a day) | power in proportion (200 kW); each side `c^(1/3)` (3.6 x 2.4 x 3.4 m); weight `c^0.9` (8 t) |

Tests: `GroundHarvesterTests`; `CanopusSpiceGroundUnitTests` has the harvest.

**Other pairs.** A gun wheel is a pair as well, and a second one a second pair. An axle goes across the vehicle and has two wheels.

**Ground pressure** (`GroundGoing.PressureOf`) is weight over what tracks (of all sets) and tyres stand on, against the usual for its kind (`Clash.Mobility.*.PressureKPa`: that of the stock tank and supply truck, which go as they did). On ground that
gives way (`Clash.SoftGround`, and `SoftWoods`) more of it is slower and less is faster, between `LeastPressureShare` and `MostPressureShare`, in clashes and on the march. A gun without an engine takes no notice of it.

**Designs from before.** Where `Fittings` is null, in an older save or profile, each component counts by itself, and the unit is and fights as it was. When such a design is opened in the designer, or comes from
the game data of a mod, its tracks are read as pairs (`GroundFittings.Renewed`): two are one set, an odd one gets its other side, and two gun wheels are one pair. Game data that mean two pairs of gun wheels say `"Fittings": {}`.
For a time a track was among the components once for each road wheel. Saves from then, and designs in a profile that do not say `CountsTrackSets`, get one set with as many road wheels (`GroundFittings.InSets`). Before that the shortest track had 5 road wheels and was there
once: a design in a profile that does not say `CountsRoadWheels` either gets 4 more.

**One of several.** Where a property says `Each`, one of a part can have a value of its own. `Fittings` keeps it under the property and its number (`GroundDesignSpec.OwnKey`: `Posture.2` for the second), beside the value of all the others (`Posture`), and only
where it differs from that. Of tracks it is the number of the set; other parts that come in pairs cannot have it. The crew has it for its posture, and fuel tanks for their length, width and height; what else is set on a tank goes for all of that kind.

**Posture.** Of each of the crew. It changes the room that one takes and nothing else, no weight, hit points or skill: 1.70 m long and 0.95 m high reclining, 0.85 and 1.20 sitting, 0.55 and 1.85 standing,
all 0.50 m wide. The hull follows, and with it what it weighs and how well it is seen. Sitting is what they come with (`CrewPosture`), and what a design without a posture has. A design from when all had one posture has just `Posture`, and keeps it for all. The stations and the benches were smaller before
people were drawn on them. A design in a save from then keeps the old sizes (`GroundDesignBlueprint.SizesBefore`) and fights as it did; opened in the designer it gets the new ones. One in a profile gets them in the next
game, and is arranged anew if its parts have become too near together.

**Blades.** Against the usual 4, a rotor with `n` of them lifts `(n/4)^0.4` as much, weighs `0.6 + 0.4 n/4`, has `0.8 + 0.2 n/4` of the hit points, and is `(n/4)^0.1` slower. The damage engine has one plate for all the blades.

**A slider for how many.** A template with a `CountName` has a slider for the number of the part among the components, up to `Most`, with `CountText` as its tip: rotors, pairs of pods and pairs of wings.

**Walker legs** are running gear like tracks, with the `GroundMobility.Legs` that the rules had already (`Clash.Mobility.Legs`): fast over rock, through woods and uphill, slowest on ice and sand. That table is unchanged, and there is no kind of ground
for towns. One part is the legs of both sides. What they add:

- `Legs` on each side and `LegM`, the height of the belly over the ground. A piece in a clash is so much taller (`PieceOf`), so it sees and fires over more; `SpottedShare` is `sqrt(1 + 0.08 LegM)`.
- `CarriesKg`, the most that the vehicle may weigh: 24 t for 4 legs of 1.5 m, more with more legs and stronger joints, less with longer ones.
- `PullShare`, what is left of the pull of the engine (0.6 for those), and `PaceShare`, what is left of the full speed of a vehicle (0.95). Other running gear has 1 for both. Below half of the pull that it needs the vehicle does not get up.
- They do not go with tracks or wheels, or on an aircraft, and need an engine of the ground.

**Rotors.** One is over the middle, with a boom and a small rotor at the tail, as before. Two are in front of one another, and three to six at the corners of a ring round the body, on beams over the roof; neighbours turn opposite ways and there is no
tail rotor. The hubs are 2.06 blade lengths apart, so that no blade meets another. Each lifts and weighs the same. A design keeps the hull that it was saved with, so this is for new ones.

**Fan pods** (`GroundLiftKind.FanPods`) stand on stubs beside the body: a pair lifts 8.4 t with fans of 1.8 m, at 125 m/s against the 70 of a rotor. **Ornithopter wings** (`FlappingWings`) are on its back: a pair lifts 5.4 t with a span of 5 m, at 90 m/s,
and longer ones fly in thinner air. In a battle both are drawn as rotorcraft.

**The picture.** `GroundDesignPreview.Parts` has the parts as they are adjusted, and `GroundDesignViewer` draws each with the figure that `GroundModel3D.Fittings.cs` makes from its measures: every road wheel, blade, seat
and shell, so that a slider shows at once. Tracks, wheels, what looks out of the roof and smoke dischargers are outside the hull and nothing hits them there: the damage engine has them where the layout puts them. Belts show fewer
rounds than there are, and crates one for each 100 supply points, 8 at the most. Worn armour is the plates of the damage engine: thicker is
another colour and a thicker section. A thermal channel is a second, red lens. A radar goes by its name (`IsRadar`).

**The people** (`GroundModel3D.Crew.cs`) are the soldier of the battles with joints, in its lengths and paint: one at each post of the crew in the posture that is set, looking ahead, and one on each seat of a bench, always
sitting and looking inwards. They are as tall as the body plan of the faction's species says (`GroundCombatService.CrewHeightM`). The room is made for humans, and does not grow with a taller species. Without *Part models* there are only the
blocks that are shot at.

**A soldier from outside** (`GroundModel3D.Infantry.cs`, `GroundDesignViewer.Exterior.LookOf`) stands with the weapon in both hands, in paint, with what the design wears: helmet or cap, vest, plates, guards on arms and legs, and pouches and a pack for
what is carried. What is worn where is read from the same layers that the damage engine gets (`GroundSceneBuilder.Covers`), and what it is made of from the density of its material. It is for the looks only: the cutaway and see-through views, and *Part models* off, show
the body, armour and gear that are shot at.

**Legs, tail rotor, pods and beating wings** (`GroundModel3D.Movers.cs`). The legs are outside the hull like tracks, and only their hips are hit. Ducts and beating wings are plain blocks for the damage engine, and the blocks give way to the figures while
*Part models* is on, as the blades of a rotor do.

**The outside** (`GroundModel3D.Exterior.cs` and `GroundDesignViewer.Exterior.cs`) is for the looks only, and drawn over plates that stay as they are. With *Part models* on, the blocks round wings, fin, tailplane, tail boom and pylons give way to
figures in every look, but the pointer still meets them and names their armour. A wing is seen as swept if its name says so (`IsSwept`). From outside, in its paint, an aircraft also has a round body with a canopy, jet intakes and housings, and a
vehicle has hatches, a mantlet, fenders or mudguards, lights, exhaust pipes and the like, where its blocks and parts leave room. Optics of an aircraft are in a ball under its chin.

**On the water** (`GroundModel3D.Vessels.cs` and `GroundDesignViewer.Vessels.cs`). From outside, in its paint, a vessel has a hull with a pointed, raked bow, sides that lean out, a flat stern and red below the water line, with a deckhouse,
mast, rails and bollards on it; a hovercraft has a round rubber skirt, a cab and two ducted fans. Both are blue-grey and have no camouflage. A swimming vehicle keeps its own paint and gets a trim vane and two jets. What is hit are the blocks round the parts,
as on any vehicle: the cutaway shows those, with the bow in steps. How they float and move is in [on water](ground-combat-clash.md#on-water).


### What needs research

A tech, at a level (1 when nothing is said), can be asked for by five things in the mod data. `GroundTech` checks them all, and says "Requires Heavy Ordnance (level 2)".

| Where | Field | For |
|---|---|---|
| component | `NeedsTech`, `NeedsTechLevel` | the part itself |
| kit template or fitting | `NeedsTech`, `NeedsTechLevel` | everything made from it |
| a property of either | `Gates`: `Over` or `Option`, `NeedsTech`, `NeedsTechLevel` | values above `Over`, or one option of a choice; a switch that is on is above 0 |
| a fitting | `Limits`: `Formula`, `Over`, `NeedsTech`, `NeedsTechLevel` | a figure of the part as it is set, such as its weight |
| `CustomHull` of the rules | `MaterialTechs` | a hull of that material |

A stock gun or engine is locked by its own `TemplateValues`, so it carries no mark of its own. What is set on a unit counts too, such as an afterburner.

| Tech | Opens |
|---|---|
| none | guns up to 20 mm, combustion engines, wheels and axles, hulls of steel and aluminium |
| Heavy Ordnance | 1: guns over 20 mm, rapid cannon, a set of tracks over 380 mm wide or 2,000 kg. 2: guns over 57 mm |
| Atmospheric Flight | 1: wings, rotors, propellers, turboshaft, jet engine and exhaust, bomb rack, rocket pod. 2: afterburner |
| Vectored Lift, Flapping-wing Flight (after Atmospheric Flight) | ducted-fan pods, and the hover skirt with lift fan and the thrust fans of a hovercraft; ornithopter wings |
| none, for now | marine propeller, marine waterjet, swim drive, vehicle deck (the Basic Landing Ship needs nothing but what every faction starts with) (the stock boats and the amphibious carrier still wait for the Heavy Ordnance of their guns) |
| Precision Manufacturing | gas turbine; leads to Legged Locomotion, which opens walker legs |
| Guidance Tech | 1: guided, air-to-ground and anti-air missiles, guided bombs. 2: homing guidance and the advanced seeker |
| High Explosives | bombs over 250 kg, rockets over 80 mm |
| Directed Energy, Rail Launchers | energy weapon (also the stock laser rifle); railgun |
| Coherent Processing | air search radar |
| InSb Detectors | thermal channel |
| Chemical Rocketry | rocket turbopump, lift thruster |
| Fuel Cells, Nuclear Power | electric drive and power supply; the micro-reactor |
| Armour Steel, Composite Armour, Ceramic Armour | hulls of armour steel and hard steel; carbon fibre; ceramic |

- **Who is stopped.** A faction cannot raise a group that has such a kit or unit, even when armies are free, and can design with it only once the tech is in sight ([below](#obsolete-deleted-hidden-and-waiting-for-research)). The Space Master can do all of it, and a faction that starts with every tech has each at the level that ground kit asks for (`GroundTech.LearnAll`).
- **Who knows what at the start.** The Early Tech player has riflemen and the steel supply truck. The Earth blocs of both starts and the Warp Tech player have Armour Steel, Heavy Ordnance 2, Atmospheric Flight 1 and Guidance Tech 1: tanks, carriers, howitzers and both jets, but not the anti-air vehicle, whose radar needs Coherent Processing.
- **A wrong tech** is an error when the mods load (`ModDataReferences`): an unknown id, a level that the tech does not have, or a material that hulls cannot be made of.
- **An old save** keeps the templates, stock parts and hull rules it was saved with, so nothing more is locked in it. It does get the prices of now.
- The plates of a hull are paid for in what they are made of ([what an army costs](ground-combat-battle.md#what-an-army-costs)).

## Technology for the rest

What nobody designs gets better with research: `Techs` of a component names a tech, a figure and how much of it each level adds (`GroundTech`). Never weight or strength, so hulls and duel tables stay.

| Tech | Parts | A level |
|---|---|---|
| Field Medicine | medical kit, field hospital | + 20 % people looked after |
| Field Repair | field toolkit, recovery rig | + 20 % vehicles looked after |
| Battlefield Optics | field glasses, and all of `fitting-optics` but the radar | + 10 % of what they add to plain eyes |
| Coherent Processing (there before) | air search radar | + 10 % of what it adds to plain eyes |
| Battlefield Smoke | smoke grenades and dischargers | + 15 % smoke |
| High Explosives (there before) | breaching kit | + 6 % charge |
| Crew Drill | crew member | + 4 % aimed fire |

A group takes what its faction knows into a fight (`GroupState.Techs`), so a fight that is going on does not change. The designer says what each level does, in *Stats* under *Technology* and on the part.
The uniform and the sealed suit have neither settings nor a tech.

## Saving

`PreviewGroundKit` asks what a weapon would be like, and `SaveGroundKitCommand` saves it. (Both still take an engine, but no window asks for one.) As a unit design, it goes into the game's own copy of
the mod data and is saved with the game. The ids are `kit-<faction>-<number>`,
`kit-<faction>-<number>-<round>` and `kit-<faction>-<number>-<round>-load`. `OwnerFactionId` keeps the weapon and its rounds, or the engine, from other
factions: they do not see them, and `GroundDesigner.Problem` refuses a unit with them. The values it was made with are kept (`TemplateValues`), so that
it can go back on the sliders.

### Overwriting

A unit design, weapon or engine that is saved under the name of one of the faction's own takes the place of that (`GroundDesigner.Save`,
`GroundKitDesigner.Save`). Stock ones are never overwritten: their names are refused.

- **While nothing in the game names the old one**, the new one goes in under its id. Rounds and ammunition that a weapon no longer has go, and
  the unit designs with it get the new one (`GroundDesigner.WithChangedPart`): lost ammunition is taken out, with the standard load in its place when none
  is left, and a hull of their own is wrapped anew. One that does not work any more says why in `Unfit`, and is not raised until it is saved again.
- **Else** (`GroundDesignUse`: armies, airfields, troops aboard ships, landings, battles, fights inside, and reports) the old one stays as it was with `Deleted` set,
  off the lists, and the new one gets an id of its own. Unit designs with an old weapon keep it, and have to swap it for the newer one before they are saved again.
- The group that was saved with a design goes over to the new one, as large as it was. Other groups with the design have the new one only when it kept its id.
- The faction profile has one entry for a name, so the new one replaces that too.

When a game is loaded it gets the templates of its mods that it does not have (`GroundKitDesigner.AfterLoad`), such as those of engines in a game
from when there were only weapons. Those it has stay as they were saved, but for a fitting that has more settings now or a shorter track. Its stock weapons and engines get the template and values that the mods have for them
now, and keep every figure they were saved with. It also gets the stock engines, propeller, exhaust, running gear and lifts that it lacks.

## Obsolete, deleted, hidden, and waiting for research

What a list of ground units, parts and groups leaves out. `GroundDesignUi` has the filter, the labels and the texts for the designers, the group builder and the tiles; `GroundDesignListTests` checks it.

- **Obsolete.** *Mark obsolete* under the list of a designer, in the group builder and on a tile. The design is off the lists while *Hide obsolete* is on, and no more of it is raised. `Obsolete` is on the
  blueprint, so it is saved with the game. The profile does not know of it: a new game has the design, and in use. A unit takes the group along that was saved with it. A mixed group or a formation that has an obsolete one is still
  raised, and a unit with an obsolete part too; the designer warns of the part. Saving over an obsolete design brings it back.
- **Deleted.** *Delete...* in the same places, with a question first. The design leaves the lists of this game (`Deleted`) and its entry leaves the profile on disk (`FactionProfileLibrary.ForgetGround...`), so new games do not have it. Units, groups
  and armies that have it keep it. A group that a formation holds has to be taken out of that first. Stock designs cannot be deleted.
  - The entry goes even when another saved design was made with it. That one stays in the profile, and waits in a new game until there is something of the deleted name again. The question names those designs. Ship parts still keep their entry while a saved design has them.
  - With the profile library switched off nothing on disk is touched, and the question says that the design comes back in new games.
- **Hide stock.** One switch for all lists of ground units, parts and groups, off at the start and not kept when the program is closed. The form that raises an army has it too, and still shows what is picked for the army. In the parts list of the unit designer it hides only stock weapons, since there are only stock ones of the rest.
- **Waiting for research** (`GroundTech.Lack`), for parts, templates, their settings and hull materials:

| The tech | Lists | Design | Raise |
|---|---|---|---|
| known, at the level | shown | yes | yes |
| in sight: the faction can research it now (`FactionDataStore.IsResearchable`), also when only a higher level is missing | shown, with the name of the tech | yes; `NeedsResearch` says what is missing | refused, with the part and its tech |
| further off | hidden; a setting is there and cannot be picked | refused | refused |

  A stock unit, group or formation with a part that is further off is hidden (`OutOfSight`). One's own is always shown. A saved design of the profile is made in a new game as soon as all it needs is in sight. This is for ground designs only, not for the parts of ships.

## Parts that a class needs

`GroundPartRules` knows, for the unit designer, what a class of units cannot do without and of what it has only one. Whether a design is right is still up to `GroundDesigner.Problem`.

- **The only option is added by itself**, when a new design is begun or its parts begin to need a kind, and exactly one part of that kind can be designed with. One that waits for research counts and is
  added too, and the design says what it waits for. What is out of sight, obsolete, deleted or superseded does not count. With two or more the player chooses.

| Class | Needs |
|---|---|
| Soldier | a weapon, or the gear of a medic or a mechanic |
| Power armour | the same, and a frame, a power pack and actuators; a weapon mount once it has a gun of a vehicle |
| Vehicle, also a gun on a carriage | crew; running gear once it has an engine; a fuel tank for an engine or a fuel cell; a power supply for an electric drive; an engine for legs, on water and for a hovercraft, which also needs thrust fans |
| Aircraft | crew; a lift; the engine that this takes; a propeller, exhaust or rotor for the engine of one with wings |

- What the player takes off stays off, until the need goes away and comes up again. A saved design is opened as it is, and nothing is added to it.
- What a vehicle is for (a gun, supplies, seats) is no single kind, so it is never added. Nor is ammunition, which comes with its gun as the standard load.
- **Of what there is only one, the others are hidden** from *Available Components* while one is on the unit: the weapon of a soldier or in the hands of power armour, the gun on its mount, its frame, power pack, actuators,
  life support and weapon mount, shells that cover the same area, and the main gun and the machine gun of a vehicle. Worn armour goes on in layers and an aircraft has several guns, so nothing of those is hidden.
- *Swap* beside the part that is on takes it off, and the others are listed again; so does taking it off anywhere else. A search for a hidden one says what is in its place.

Checked by `GroundDesignListTests`.

## The Design screen

`DesignTabs`: *All designs*, *Ships*, *Ship Kit* (the parts of ships, dev tool key `component-design`), *Facilities*, *Ground Units*,
*Ground Kit* and *Ground Groups* (the [builder](ground-combat-tables.md#groups-and-formations) of the Ground Forces panel). *All designs* has tiles of each kind, and of missiles.

- **Ground Units** (`GroundUnitDesignWindow`) holds the `GroundUnitDesigner`, laid out as the ship designer is. On top is a bar with the name, whether
  the design can be saved, the planet it is for, and *Save*. The sidebar has the tabs *Parts* (a click on *+ Add* puts one in) and *Inspect* (the part that is picked: its place,
  ammunition and figures), and under them *All Ground Units* with *Create New Design* (soldier, vehicle or aircraft) and *Copy Design*. The picture is in the middle. On the right are the tabs *Design*
  (arrangement, components and armour), *Stats* (short values, the rest in a popup on a click, and a chart of the speed over each ground: `GroundStatSheet`), *Test Fire* and *Check* (what is wrong, with links to parts that overlap, saving, and *Put it in a group*). Under 800 pixels the right side
  and the picture share tabs, under 640 all of it is in tabs. A click on a saved design puts a copy on the table. *Mark obsolete* and *Delete...* are under the list, and in the menu of a right click on one's own.
  One's own comes with its name, and *Save* says *Overwrite* while the name is that of one's own.
  *Open Ground Unit Designer* in the Ground Forces panel leads to it.
- **Ground Kit** (`GroundKitDesignWindow`) is laid out as the ship kit and facility designer is. Under the templates is all the ground kit there
  is. A click on a weapon of one's own, or on a stock one, puts it on the sliders; a click on anything else shows what it is. *Save* says *Overwrite* here too. *Compare With*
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

Tests: `GroundOverwriteTests` (saving over one's own, unused and in use), `GroundMoversTests` (legs, rotors, fan pods, beating wings and their tech) and `ArmyTests.Movers.cs` (their figures; `PicturesOfTheMovers` by name), `GroundPropulsionTests` (what flies with what, saves from before) and `ArmyTests.Exterior.cs` (the outside; `PicturesOfTheOutside` by name), `ArmyTests.Soldiers.cs` (soldiers from outside; `PicturesOfSoldiers` by name), `ArmyTests.Engines.cs` (propellers and exhausts in the picture; `PicturesOfTheEngines` by name), `GroundTrackSetTests` and `ArmyTests.TrackSets.cs` (sets of tracks: places, settings, losses, the designer), `GroundTrackMergeTests` (light and heavy tracks as one part: research, saves, profiles), `GroundFittingTests` (parts adjusted on the unit, pairs, technology, designs from before), `ArmyTests.Fittings.cs` (every slider changes the picture and the layout; `PicturesOfTheFittings` by name), `GroundKitAirTests` (weapons and engines of aircraft), `SmallArmsTests` (optics, bipods, ball and armour-piercing, buckshot, rate of fire), `GroundKitRoundDamageTests` (what a round does), `GroundKitDesignTests` (weapon templates, saving, clashes, saved games), `GroundKitEngineTests` (the same for engines, and driving), `GroundKitStockTests` (the stock ones),
`ArmyTests.DesignScreen.cs` (the windows, without a display) and `DesignTabsTests`.
