# Solar panels

Status: built 2027-01-01 on branch `solar-redesign` as a trial, updated 2027-01-02, tests pass, **not played**.

A panel is a stack of up to four layers of solar cells. Each layer has a **cutoff**, the reddest light it can take, and each photon it takes gives the same energy, set by that cutoff. Nothing is clamped: a panel stays under 100 % because that is how the sums come out.

## The sums

`SolarCellStack` (GameEngine/Energy) holds them, and everything uses it: ships, colonies, prefabs, NPCs, the Thrumbrood and the designer.

1. The layers sort themselves, the bluest on top. A layer gets the light between the cutoff of the one above it and its own.
2. **One layer is a lopsided triangle.** Light at wavelength λ gives a layer of cutoff c the share λ / c of its energy: all of it at the cutoff, less the bluer it is, and none past it.
3. A layer's **current** is the photons it takes × its quality × Solar Panel Efficiency. Its voltage goes as 1 / cutoff.
4. Every layer gives its own current times its voltage, and the panel's power is the **sum over its layers**. This holds for every panel, prefabs included; there is no wiring choice and no extra cost for the wires between layers.
5. The **down-shift converter** is a coat on the top. It makes two photons at the top cutoff of one with at least twice the energy, with 85 % of them coming out, and loses 3 % of all other light. It pays under a blue star and costs a little under a red one. It adds 10 % to the uncoated panel's credits and 5 % to its mass, Rare earths make up 20 % of the mass the coat adds (1 % of the uncoated panel's mass), for both arrays and farms; the rest of the coat is the transparent film that holds them. Resource costs are whole units, as for every other part, so fractions are cut. Build points rise by 10 %, as they follow the same base as credits. These costs are a trial default that we may still change.

Choices we made on the way:

- **The star's light is Planck's**, at the star's temperature and with the same total power as before (`EMWaveForm.Blackbody_K`). Sensors still see the triangle of `SensorTools.StarWaveform`. On that triangle Sol gives nothing past 1,100 nm, so any layer there would give nothing. Emissions that are not a blackbody's (torches, pulsar beams, disks) keep their shapes and all their power. X-rays carry so much energy per photon that hardly any of it comes out, but a strong pulsar 1 AU away does give a panel a few percent of what the Sun does, where the old band gave nothing.
- **All the light at a panel is added up**, and each light adds its own share to every layer it reaches.
- Quality and Solar Panel Efficiency scale each layer's current, so they apply once whether there is one layer or four.
- Light under 100 W/m² still gives nothing, as before.

Ideal layers (quality 1), which `SolarSpectrumTests` holds the code to:

| Cutoffs, nm | Red dwarf 3,200 K | Sun-like 5,800 K | Blue 10,000 K |
|---|---|---|---|
| 1,150 | 31 % | 44 % | 37 % |
| 1,275 | 35 % | 44 % | 34 % |
| 700 / 1,100 / 2,000 | 60 % | 69 % | 57 % |
| 1,200 / 1,800 / 2,850 | 68 % | 57 % | 40 % |
| 825 / 1,625 | 49 % | 60 % | 50 % |

## Materials and tech

Materials are mod data (`solarCells.json`, type `SolarCell`): a cutoff or a range of them, a quality, what a square metre takes, and whether it is a cheap thin film for prefabs (`ThinFilm`). Technologies unlock them by id, like component templates.

| Material | Cutoff, nm | Quality | Prefab film | From |
|---|---|---|---|---|
| Amorphous silicon | 730 | 50 % | yes | the start |
| Crystalline silicon | 1,110 | 86 % | | the start |
| Germanium | 1,850 | 75 % | | Solar Cell Materials 1 |
| Cadmium telluride | 855 | 70 % | yes | 2 |
| Gallium arsenide | 870 | 97 % | | 3 |
| Indium gallium phosphide | 670 | 93 % | | 4 |
| Perovskite | 540 to 830 | 85 % | | 5 |
| Indium gallium arsenide | 890 to 1,650 | 90 % | | 6 |
| Indium gallium arsenide antimonide | 1,700 to 3,000 | 80 % | | 7 |

- **Solar Cell Materials** replaces Solar Panel Bandwidth.
- **Solar Cell Junctions**, opened by materials 1, allows a second, third and fourth layer. Two materials are known from the start, so the second layer waits for this and not for a material.
- **Down-Shift Converter**, opened by materials 3.
- **Solar Panel Efficiency** is `0.95 - 2.176 / (2.957 + Level)`: 21 % at level 0, 40 % at 1, 68 % at 5, 78 % at 10, nearing 95 %. Set so that the stock panels make what they did in Sol.
- **Solar Panel Density** makes the sheet that carries the cells lighter, not the cells.
- The antimonide is there for red dwarfs, whose best stack reaches 2,850 nm. Germanium stops at 1,850.

**Tuning.** An alloy's cutoff is found by `SolarCellTuning` when the design is made, for the star it is **tuned for**: this star, a red dwarf (3,050 K), a Sun-like (5,772 K), a blue star (9,600 K) or an all-rounder, the best average of those three. The design keeps the cutoffs, and for "this star" its temperature, so a ship that leaves keeps the panel it was built with.

**Farms and prefabs** lost the factor that halved them, since night and air already take their share. They start with amorphous silicon instead, which makes about the same. A farm takes any material, as an array does. A prefab picks for itself: the best all-round combination of amorphous silicon and cadmium telluride that we have researched, within the layers we can make. Once we know cadmium telluride it takes that alone, as amorphous silicon on top would take the bluer light at a lower quality. Prefabs therefore stop gaining from further Solar Cell Materials and Solar Cell Junctions, though Solar Panel Efficiency still raises them. This is intended: prefabs are the simple, cheap option, and custom panels are where the later materials and extra layers pay off. `SunlitShare`, `ColonySunlight` and `SolarAtmosphereFactor` are as they were.

The rules (researched, not used twice, enough layers allowed) are in `SolarPanelInputs.Problem`. The player's designer, the API and every catalog design go through it, so NPCs are held to them too.

## The designer

The Solar Array and Solar Farm draw their cell choices together (`SolarCellsView`) in place of the template's own rows.

- A dropdown per layer. The second shows from the start and is grey until two layers can be made; the next ones appear when they can be used. Materials already in another layer are left out.
- "Tuned for" is grey when no layer is an alloy.
- The converter says what it would do to the power under the chosen star, the mass and the cost.
- The chart (`SolarSpectrum`, `SolarSpectrumView`) draws the star's light, each layer's triangle, and the power taken, in the colour of its layer. The coloured areas add up to the panel's power. Under it is a bar for each layer's current, and the efficiency under a red dwarf, a Sun-like and a blue star. The graph stays below the specifications, which scroll above it. Its height follows the room available; in a small or narrow designer the legend takes one row per layer, with the full figures on hover, and if the designer is smaller still the graph's area scrolls.

## Left for later

- Heat: a real cell loses voltage as it warms, which would punish panels close to a star.
- An up-converter on the back, which joins two photons too red for the cell into one it can use. A later tech, for red dwarfs.
