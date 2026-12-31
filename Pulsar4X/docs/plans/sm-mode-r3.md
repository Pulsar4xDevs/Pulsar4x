# SM mode R3: spawn and edit ships anywhere (item 61 round 3)

Status: built (1 Jan 2027). Builds on `SpaceMasterShips` (engine) and the Spawn Ship / Edit Ship tabs of `SMWindow`. Tests: `SpaceMasterShipsTests` (engine), `SmWindowTests` (both tabs drawn headless, with screenshots), `SmOrbitPreviewTests` (orbit preview widget and click-to-place).

## What already existed

- `SpaceMasterShips.Spawn` / `Edit` through `Game.OrderHandler`, SM token only (`AccessControl.IsSpaceMaster`), each writing an `EventType.SpaceMasterAction` event.
- `DesignAtTech`: an SM-only copy of a design rebuilt at the owner's tech, every tech at maximum, or per-tech overrides; the owner's techs and lists are left alone.
- The Spawn tab listed only designs some faction already held (a plain combo), so stock designs no faction held and saved profile designs still waiting on research were missing.

## Where designs come from (item 1)

`SpaceMasterDesigns.Catalog(game)` lists one row per design:

1. **Stock** (`Game.StartingGameData.ShipDesigns`, basemod or a scenario mod): one row per blueprint id. A faction design with the same id (built from that blueprint at game start, by the AI catalog source, or by a scenario) is the same design and joins the row as a holder. Rows listed by a scenario faction or colony blueprint are marked "scenario start".
2. **Faction designs** (every faction's `FactionInfoDB.ShipDesigns`: player, NPCs, pirates, the SpaceMaster faction): one row per design id, listing every holder.
3. **Saved** (each faction's profile `ProfileState.PendingShips`: saved designs waiting on research): one row per name; a saved design whose name a faction already holds is left out (the profile library drops those too).

The row's `Source` text says where it came from and who holds it.

## No research rule for the SM (item 2)

The SM spawn command takes a catalog key (`SpaceMasterShips.Spawn(game, token, key, …)`) and builds the design itself (`SpaceMasterDesigns.Build`): the owner's own copy when it holds the design and the tech preset is "same as owner" with no overrides; otherwise an SM-only copy at the chosen tech, with every component template and armour open in a copy of the owner's data. Nothing of the owner's research, designs or lists changes. Ordinary players keep their rules: nothing in their design, research or build path changed, and the SM command refuses any token but the SM's.

## UI (item 3)

Spawn tab: a searchable list (name, source, owner filters) on the left, a preview on the right using the designer's 3D path (`ShipSceneBuilder.BuildForDesign` → `DesignModel3D` → `Model3DView`), with source, holders, role, mass, crew and main components.

## Edit leftovers (items 4–7)

4. Captain: `ShipEdit.CaptainId` (assign an officer, or -1 to remove) goes through `CommandTranslator`'s `AssignCaptainCommand` as the owner, so the usual captain rules apply (navy officer of the owner, a bridge seat, not on a course, no other post). `ShipEdit.NewCaptain` first commissions a captain for the owner the way scenario ships get theirs (`CommanderFactory.CreateShipCaptain`).
5. Orbit preview: while the Spawn or Edit tab shows the Orbit, Lagrange or Position/Velocity placement, an `OrbitOrderIcon` on the system map shows the orbit the placement gives (`SpaceMasterShips.PreviewOrbit`); it is removed when the tab, the window or SM mode closes.
6. Click to place: "Pick on map" arms one left click on the map (not on a window); the click sets the Position/Velocity placement round the chosen body, with the circular prograde speed there. Outside that one armed click map clicks are untouched; a ship icon clicked while picking does not change the ship being edited.
7. Armour: `ShipEdit.ArmorHealth` sets every hull armour plate (1 closes every hole, as a shipyard refit does). "Repair all" now repairs components and armour.

## Overlapping systems found

- Armour state: only `ShipArmorDamageDB` (plates and structural supports) is live. `EntityDamageProfileDB` still carries an armour outline for the designer, but "damage no longer uses it". Repairs: a shipyard refit (`LocalConstructionProcessor` restores plates), Thrumbrood healing (its own organism rules), and the SM edit. Component health and armour plates are separate; a component destroyed in combat is removed from the ship, so the SM repair cannot bring it back.
- Saved designs wait in two places: the profile on disk and `ProfileState.PendingShips` per faction; the catalog reads only the in-game pending list.
- AI design choice (`CatalogShipDesignSource`) also grants stock designs, which is why a faction's design id can equal a stock id; the catalog merges those.

## Questions for us (default taken)

1. Should a stock design some faction holds be one row or one row per holder? Default: one row, holders listed; spawning for a holder at "same as owner" uses that faction's own copy.
2. Should a design built from a stock blueprint or saved design keep the blueprint's layout pins and spine mounts? Default: no, the SM copy is laid out fresh (as `DesignAtTech` already did).
3. Saved designs on disk in profiles no faction has attached: list them too? Default: no, only pending saved designs of factions in the game.
4. Role in the preview: Default: the first that fits of Station, Warship, Belt miner, Surveyor, Freighter, else Other (the AI's role tests).
5. Click-to-place sets a circular prograde orbit through the clicked point. Default: yes; the typed velocity field can still be changed after.
6. Should "Repair all" also restore destroyed (removed) components? Default: no; that needs a refit.
7. New captain: rank 6 navy officer like scenario ships. Default: yes.
8. A map click outside the chosen body's sphere of influence: should the pick switch to the body whose sphere holds the spot? Default: no; the placement stays round the chosen body, the preview shows nothing and the engine refuses the spawn ("Entity not in target SOI"), with a note in the tab.
9. Spawn list filters: by source (Stock, Faction, Saved) and "held by owner". A role filter would need every design built first (stock and saved rows are built only when picked). Default: role shown in the preview only.
10. Changing a ship's owner keeps its captain, who belongs to the old faction (this was so before R3). Default: left as it is; the Edit tab can remove or replace the captain.
11. Preview builds an SM copy when the row is picked (as the spawn would), so each pick of a stock or saved design adds component designs to the space master's faction. Default: accepted, as `DesignAtTech` already did.
