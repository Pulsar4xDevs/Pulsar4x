# Performance pass, 30 Dec 2026: colonies, planets and the map

We sped up the zoomed-in colony view while the camera moves, the close planet view and the map's orbit lines. Nothing looks different: we checked the output against the old code byte for byte and pixel for pixel.

## Where the time went

In a 1920x1080 offscreen run of a late-game save, orbiting the camera around the largest colony (about 19,000 triangles) cost about 4 to 5 ms a frame to rebuild the colony's triangles and 1.5 to 2.5 ms for the planet under it. On the system map the orbit lines were the largest part of drawing. The UI itself stayed under about 1 ms while paused.

## What we changed

- Colony view: a triangle seen whole in perspective reuses its corners' places on screen, worked out once a frame.
- Colony view: textured pieces seen whole in perspective do the same with the shared corners of the colony's skin.
- Planet view: the detail tiles' and the clouds' vertices are kept while the view stands still.
- Planet view: close-up detail leaves out the layouts that show nowhere on screen.
- Map: an orbit's fading tail sets its colour only for segments on screen.
- Camera: the sine and cosine of the view's turn, tilt and roll are worked out once while they stay.
- Map: a tilted orbit puts each of its points on screen once.

## Results

CPU milliseconds a frame, the best of five rounds, two runs each.

| Case | Before | After |
| --- | --- | --- |
| Colony, camera orbiting at the default zoom | 3.8 to 4.4 | 1.6 to 1.7 |
| Colony, 3x closer with textures | 4.0 to 4.1 | 2.4 to 2.6 |
| Planet with close-up detail, moving | 1.7 to 1.9 | 1.4 |
| Planet with clouds, standing still | 1.3 to 1.4 | 0.2 |
| 500 tilted orbits | 20.6 | 11.2 to 11.5 |
| 500 flat orbits | 6.3 to 6.4 | 5.6 to 5.7 |

In the game itself, drawing the map while orbiting the colony went from about 5.7 to 6.0 ms to about 3.6 to 4.4 ms a frame.

## Left for later

- Drawing an orbit's fading tail in one call instead of one per fade step could change how it looks.
- Building the colony and planet vertices on several threads, or on the GPU, would be a larger rewrite.
- The colony's depth sort is still about 0.7 ms; a different sort could change the order of triangles at the same depth.
- The orthographic colony view was left as it was.
