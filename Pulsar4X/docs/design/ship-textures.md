# Ship textures, liveries and damage marks

How the 3D ships on the system map get their surface (job ship-textures-claude-1224, 24 Dec 2026). The look we aimed for is crisp hard sci-fi: thin seams, precise detail, little wear, markings that read. All of it is painted in code; there are no image files.

## One draw call

`ShipModelRenderer` still draws a ship, its plumes, paint and damage in one `SDL.RenderGeometry`, sorted far to near by the model's own triangles. Each triangle that faces us is drawn as its textured pieces, then the paint on it, then the damage on it, all in that triangle's place in the order and in its plane, so nothing can fight over depth. Plumes and other glows point at the middle of a white tile.

## The atlas

`ShipTextureAtlas` (layout, sizes, SDL textures) and `ShipTexturePainter` (the pixels). 2048 texels across and 3072 down, 60 texels to the metre on the repeating tiles:

| Tile | Metres | Used for |
| --- | --- | --- |
| Hull | 16 | Hull skin: panels 2 to 4 m a side, heavier frames every 8 m |
| Radiator, Solar, Engine, Tank, Door, Plate, Machined | 8 | The parts of that kind. Tank is any rounded part of kind Other, Plate any boxy one; Machined is weapons, sensors and warp rings |
| Lattice, Craft | 4 | Antennas; the small moving craft (shuttles, pods, hoses, missiles), nearly plain on purpose |
| Shell, Cargo, Habitat, Frame | 8 | The bare tanks, cargo bays, crew parts and frame of a ship with no armour (below) |
| White | | Everything self-lit |
| ScorchA, ScorchB, Pits, Streak, Scar | | Damage marks, see-through round the mark |
| Thermal, Skin | 8 | A Spaceport shuttle's heat shield and its hull |

Every tile has a gutter that carries its pattern on (clear for a mark). SDL has no mipmaps, so we keep five sizes (2048 to 128 across) and take the one whose texels are nearest a pixel. Far off the lines average away instead of shimmering. Each tile has a `Gain` that makes up for its average darkness, so a textured ship is as light as a plain one; a test holds it within 10 %.

The painting runs on a background task the first time a ship is near enough to be a model. Until then, and if a texture cannot be made, ships have the old plain look.

## Texture coordinates

`ShipSkin` works them out from the model in metres, once per mesh. The hull is wrapped by `ShipHullFrame`: X along the ship, S round it from the middle of its back. Rows of plates are a whole number round the average section and run together toward narrow ends. Nose and tail caps are laid flat. A part takes a box projection from its own corner; an engine is wrapped round its axis from the lip in, so the heat bands sit at the lip. A triangle is cut where its tile repeats. A hull under 14 m or over 280 m has its plates scaled by a power of two.

## Colonies and Spaceport shuttles

A colony has an atlas of its own, `ColonyTextureAtlas` (pixels: `ColonyTexturePainter`), and `ColonyPatchRenderer` draws the lot in one call (plain below half a pixel a metre, and until the atlas is painted). A ship's tiles repeat every 8 or 16 m, which on a roof 100 m across is wallpaper. So `ColonyPatchSkin` does not lay tiles out in metres. It gives each solid a look by what its zone is called (`LookOf`: hall, office, tank, dome, greenhouse, field, concrete and so on) and fits that to every face:

- A tile holds a whole number of modules (2 by 2 roof bays, 8 bays of cladding, 8 by 4 office windows, 8 by 8 slabs), and a face gets a whole number of them, sized to suit it. Nothing is cut off at an edge.
- Trims (parapet, cornice, plinth, a field's margin) run along the face's own edges, mitred at the corners. Roof units, fans and glazed ridges lie over a hall's bays. They are see-through pictures in the same triangle's place in the draw order, and are left out when under a pixel.
- A round top is one picture. Tanks, domes and basins keep a quarter of it and mirror the rest. A dome's lower rings are spread outward (`OnDome`), so its steep foot is not squeezed.
- Where the bays start, how they are turned, the shade and the roof units come from a seed: the design's id, the copy's number and the zone. A building keeps its look as the colony grows.

Slabs of 2 m and roofs of 300 m are in one draw call, so no one size of the atlas suits them all. The six sizes lie side by side in the one texture (3072 by 4096), and each piece takes its own by its texels a metre (`ColonyPiece.Detail`). The pixels are let go once the texture is made.

A building's paint is pale with a hint of its kind's colour on the layout plan. `SpaceportShuttle`'s models are built anew into a ship's mesh each frame, so they carry their coordinates with them (`Mesh3D.Uvs`).

A colony's `SpaceportStyle` (Production tab, looks only) picks the winged ferry with a runway, or the steel one with a launch and catch tower: the models, the patch and the way home (`SpaceportFerryFlight`) all go by it. A save without one has the runway.

## Liveries

`ShipLivery.Of(factionId)`: accent, second colour, one of six patterns, one of eight emblems, and a three-character code. It is a pure function of the id, and 1,728 ids in a row all differ. The paint is cut from the hull's pieces as shapes, not drawn as a picture: the plates show through it and its edges are sharp at any zoom. The emblem and code go on the roomiest even stretch of the hull (`Billboard`). The hull's lean toward the relation colour (own, friendly, hostile) is unchanged. A foreign contact has no livery until it is identified.

A player can choose any part of it (`ShipLiverySpec`): hull colour, accent, secondary, pattern, emblem, and what the code starts with. `FactionInfoDB.ShipLivery` holds the faction's choice (`SetFactionLiveryCommand`), `ShipDesign.Livery` a class's (sent with `SaveShipDesignCommand`). A part left null comes from the next one down: class, faction, id. Null everywhere, as in older saves, is `ShipLivery.Of(factionId)`. `ShipView.Livery` carries the two put together to the map. A chosen hull colour does not lean toward the relation colour. The editor is under the Ship Designer's 3D Preview (`ShipLiveryPreview`, `ShipLiveryPanel`).

## Damage

`ShipDamage` takes the ship's id (the seed), its damaged armour plates and its average component health. General wear is the first so many of one fixed list of marks, so worse damage adds to what is there and darkens it. Each damaged plate gets scorches, pits and, when bad, soot blown aft, on the ship's side where the plate is; the notch itself is still drawn over that by `ArmorBreachMesh`. Another faction's component health is not known to us, so its ships are marked by their visible armour damage only.

## Ships with no armour

A design with its armour thickness at 0 (`ShipDesign.IsUnarmoured`) is drawn with no hull (ADA-410). There is no setting for it, and nothing but the look changes: no added mass, the same damage model. Every part keeps the place the layout gave it.

- `DesignModel3D.From` leaves out the hull and adds `SpineTruss`: a square lattice down the axis through the internal parts, arms to those beside it, and a mast to any beyond its ends. The truss is only drawn. It has no mass and stops nothing; the supports still do that. The designer's 3D view shows the supports too, and its hull slider is greyed out.
- `ShipMapModels` keeps these models apart from the armoured ones, since both can have the same layout. They hold every part, with the kinds `Tank`, `Cargo` (shuttlebays too), `Habitat`, `Reactor` and `Truss` that an armoured ship never has. There is no depth buffer on the map, so the model is cut into slices along the ship to sort well, and what lies inside another part is left out. They have up to about twice the triangles of the armoured ship.
- `ShipSkin` paints the livery on each tank and cargo bay as if it were a hull of its own, except those under a tenth of the biggest one's skin. The biggest tank and the biggest bay carry the emblem and code. The hull colour (the owner's, or off-white) goes on tanks and bays only.
- Damage marks need a hull, so a hurt bare ship is only sooted.
- Below 64 pixels long the map draws the flat outline of the plan, the same with and without armour.

## If we want more

- Lost outside parts are still drawn, only sooted.
- The breach notch lies in the plan, so under a steep tilt it sits a little off the hull's side. Moving it onto the skin would be a new kind of `DamageDecal`.

Tests: `ShipTextureTests`, `ShipLiveryTests`, `ShipDamageDecalTests`, `ColonyTextureTests`, `ColonyGroundPatchTests`, `SpaceportShuttleTests`, `UnarmouredShipTests`. `ShipTexturePreviews` (explicit; `SHIP_PREVIEW_OUT` names the folder) writes picture sheets with no window.
