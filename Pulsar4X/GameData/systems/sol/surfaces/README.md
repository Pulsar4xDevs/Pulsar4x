# Sol body surface maps

Premade looks for the system map (docs/plans/map-3d.md §2.5), named by the `Surface` blocks in `../*.json`. Earth, its land mask, Mercury, Venus, Luna, Mars and Jupiter are in; Saturn, Uranus and Neptune are not yet, so the map
draws their generated surface and logs one line saying so. Sources and credits are in LICENSES.md.

Every file: equirectangular, 2048 × 1024 PNG, longitude -180° at the left edge and 0° in the middle, north up. Many source maps
put longitude 0 at the left edge (0–360° east); roll those by half the width. The land mask is white for land and black for
sea (grey 128 and up counts as land), any PNG colour type, not interlaced.

Sources below are suggestions written without web access: **verify** each page, its licence and its longitude convention
before adding the file, and add one line per file to `LICENSES.md` here.

| File | Body | Suggested source (verify) | Licence (verify) |
|---|---|---|---|
| earth-2048.png | Earth | NASA Visible Earth, "Blue Marble: Land Surface, Shallow Water, and Shaded Topography" (`land_shallow_topo_2048.jpg`), https://visibleearth.nasa.gov/images/57752 | NASA, public domain |
| earth-landmask-2048.png | Earth | Natural Earth "Land" polygons (1:10m or 1:50m physical vectors) rasterised white on black, https://www.naturalearthdata.com/downloads/ ; or a threshold of the Blue Marble ocean colour | Natural Earth, public domain |
| mercury-2048.png | Mercury | USGS Astrogeology, "Mercury MESSENGER MDIS Basemap Enhanced Color Global Mosaic 665m", https://astrogeology.usgs.gov/search | USGS / NASA, public domain |
| venus-2048.png | Venus (cloud tops) | Solar System Scope, `2k_venus_atmosphere.jpg`, https://www.solarsystemscope.com/textures/ | CC BY 4.0 (credit Solar System Scope) |
| luna-2048.png | Luna | NASA SVS "CGI Moon Kit" (LRO LROC colour, `lroc_color_poles_2k`), https://svs.gsfc.nasa.gov/4720 | NASA, public domain |
| mars-2048.png | Mars | USGS Astrogeology, "Mars Viking Colorized Global Mosaic 232m", https://astrogeology.usgs.gov/search | USGS / NASA, public domain |
| jupiter-2048.png | Jupiter | NASA/JPL/SSI, Cassini "PIA07782: Cassini's Best Maps of Jupiter", https://photojournal.jpl.nasa.gov/catalog/PIA07782 | NASA/JPL, public domain |
| saturn-2048.png | Saturn | Solar System Scope, `2k_saturn.jpg`, https://www.solarsystemscope.com/textures/ | CC BY 4.0 |
| uranus-2048.png | Uranus | Solar System Scope, `2k_uranus.jpg` | CC BY 4.0 |
| neptune-2048.png | Neptune | Solar System Scope, `2k_neptune.jpg` | CC BY 4.0 |

About 1–3 MB each as PNG, about 20 MB in all (verify once chosen). A JPG source can be converted with
`convert in.jpg -resize 2048x1024! out.png` (ImageMagick).
