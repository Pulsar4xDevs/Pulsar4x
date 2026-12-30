# Optimisation pass: ships up close (30 Dec 2026)

We measured the map's ship models and renderer, the X-ray renderer, the ship designer's 3D view and Hit Replay on heavy ships such as the Donnager-class Battleship. The look is unchanged: the meshes, skins and drawn vertices of every stock ship in Early Tech, Warp Tech Start and Expanse Flashpoint match the base commit bit for bit.

## What we changed

- **Map model building** (`ShipMapModels`). Checking whether each corner of an outside part is inside a moulded hull used to rebuild the hull's section for every corner. We now work out each station's section once and remember each corner's answer. For ships with no armour, stations and hull-built ships, each hiding solid keeps its frame, and points far from it are passed over at once.
- **Ship skins** (`ShipSkin`). Livery and damage marks that lie clear of a skin piece are passed over before any cutting room is made.
- **Skin prewarming** (`ShipModelCache`). The background worker now skins the mesh the map actually draws, the one with its refuelling nodes, so that work no longer lands on the UI thread the first time a ship is drawn.
- **Map ship renderer** (`ShipModelRenderer`). Each tile of a triangle is lit once, self-lit parts are looked up in a table, and vertices are written in place. A skinned ship whose view has not changed keeps last frame's triangles.

## Results

CPU time in Release, best of two runs, with tiered compilation off.

| Measure | Before | After |
| --- | --- | --- |
| Donnager model build | 1164 ms, 173 MB | 65 ms, 40 MB |
| Model builds, seven ships | 3038 ms, 562 MB | 254 ms, 173 MB |
| Skin and livery, seven ships | 275 ms | 111 ms |
| Donnager draw, moving | 5.0 ms | 4.0 ms |
| Nine Expanse ships drawn, moving | 36.2 ms | 31.1 ms |
| A ship standing still on screen | full draw | about 0 ms |

## Left for later

- The X-ray renderer and its CPU raster were already parallel and cached. Small changes to the sort and the raster gave no clear gain.
- A GPU renderer with a depth buffer for the map ships and the X-ray view would be the larger step.
- Building the middle and far models only when they are needed.
