# Sol body surface maps: sources and credits

All files here are equirectangular, 2048 x 1024 PNG, longitude -180 deg at the left edge and 0 deg in the middle, north up.
Added 17 Dec 2026 by Ada. Every source below is public domain (NASA / USGS / Natural Earth).

| File | Body | Source | Licence |
|---|---|---|---|
| earth-2048.png | Earth | NASA Visible Earth 57752, "Blue Marble: Land Surface, Shallow Water, and Shaded Topography", land_shallow_topo_2048 (original 21600x10800 copy from Wikimedia Commons, https://upload.wikimedia.org/wikipedia/commons/9/91/Land_shallow_topo_2048.jpg; NASA page https://visibleearth.nasa.gov/images/57752), resized | Public domain (NASA) |
| earth-landmask-2048.png | Earth land mask | Natural Earth 1:50m "Land" polygons, https://naciscdn.org/naturalearth/50m/physical/ne_50m_land.zip , rasterised white on black | Public domain (Natural Earth) |
| mercury-2048.png | Mercury | USGS Astrogeology, "Mercury MESSENGER MDIS Basemap Enhanced Color Global Mosaic 665m" (enhanced colour, false colour), 1024x512 preview https://astrogeology.usgs.gov/search/map/mercury_messenger_mdis_basemap_enhanced_color_global_mosaic_665m , upscaled; black polar border rows filled from the nearest row | Public domain (USGS / NASA) |
| venus-2048.png | Venus | NASA/JPL "Cylindrical Map of Venus" (Magellan radar surface, not the cloud tops), Wikimedia Commons https://upload.wikimedia.org/wikipedia/commons/1/19/Cylindrical_Map_of_Venus.jpg | Public domain (NASA/JPL) |
| luna-2048.png | Luna | NASA SVS 4720 "CGI Moon Kit", lroc_color_poles_2k.tif, https://svs.gsfc.nasa.gov/4720 | Public domain (NASA) |
| mars-2048.png | Mars | USGS Astrogeology, "Mars Viking Colorized Global Mosaic 232m", 1 km JPEG, https://astrogeology.usgs.gov/search/map/mars_viking_colorized_global_mosaic_232m | Public domain (USGS / NASA) |
| jupiter-2048.png | Jupiter | NASA/JPL/Space Science Institute PIA07782, "Cassini's Best Maps of Jupiter", https://photojournal.jpl.nasa.gov/catalog/PIA07782 | Public domain (NASA/JPL) |
| sol-2048.png | Sol | NASA/SDO HMI continuum image of 17 Dec 2026 (https://sdo.gsfc.nasa.gov/assets/img/latest/latest_2048_HMIIC.jpg), green channel, the limb darkening divided out, the inner 75% of the disc reprojected to equirectangular (the far hemisphere mirrored), tinted. Credit: NASA/SDO and the AIA, EVE, and HMI science teams (map-zoom job, 17 Dec 2026) | Public domain (NASA) |

Not added yet: saturn-2048.png, uranus-2048.png, neptune-2048.png. No clearly public-domain cylindrical map was found for
them (the easy ones on Wikimedia Commons are Solar System Scope or other CC BY 4.0 works). Until they are added the map
draws their generated look.

## Rings (../rings)

| File | What | Source | Licence |
|---|---|---|---|
| ../rings/saturn-rings.png | Saturn's rings, a 1024 x 4 radial strip, 74,658 km (left edge) to 140,500 km (right edge); colour, and opacity in alpha | NASA/JPL/Space Science Institute PIA11142, Cassini sweep of the rings (https://photojournal.jpl.nasa.gov/catalog/PIA11142), rows 690-750 averaged; column to radius calibrated against the annotated copy on Wikimedia Commons (https://commons.wikimedia.org/wiki/File:Saturn_Rings_annotated.jpg; labels not used) at the C ring's inner edge, the B ring, the Cassini division, the Encke gap, the A ring's outer edge and the F ring; opacity from brightness (map-zoom job, 17 Dec 2026) | Public domain (NASA/JPL) |

Jupiter's, Uranus's and Neptune's rings are not pictures: their bands (radii from NASA fact sheets) are in the bodies' data
files, drawn in a flat colour with a seeded fine structure.
