# Portrait refinement: chin and neck blend

Status: Built, tests pass, **not played** (30 Dec 2026). The chin/neck shading is approved. Delete once played.

## What we were asked

sj's playtest (30 Nov 2026) flagged the chin/neck join on portraits with no beard. We checked DevBranch at `2639226ff`. The 2 Dec fit audit (`dee75ba6a`) only reworked hair, beards and the width of human heads 07 and 08, so this was still open.

## What was wrong

- The neck's under-chin shading sat too high and was hidden behind the head. Just below the chin the neck was as bright as the chin, so the jaw melted into the neck.
- Human neck `04` was wider than the jaw itself, so on narrow heads the face ran straight down into a column.
- Most heads had a small tooth of a few pixels hanging off each side of the jaw, right where the neck starts.
- The spacer heads had a bright one-pixel fringe along the chin.

## What we changed

We repainted the existing art in the `human` and `human-spacer` packs. We added no layer and left the renderer and picker alone.

- Every neck now carries a soft shadow under the jaw. It follows the pack's shared jawline, sits a little to the right (the light comes from the upper left) and fades out toward the collar. The greys stay above the style guide's floor of about 150.
- Human neck `04` now narrows toward the top, so it tucks under the jaw. It stays the widest neck lower down.
- We smoothed away the jaw teeth on human heads 01-06 and spacer heads 01, 02, 03, 05 and 06.
- We toned down the bright chin fringe on the spacer heads.

File names, counts, `species.json` and palettes are unchanged, so a seed still gives the same parts and tints. Beards sit on top of the new shadow as before. Kzari, Thalox and Thrumbrood are untouched. `PortraitChinNeckTests` checks the shadow and the chin edge.

We chose to paint the shadow into the neck rather than draw one per head in the renderer. That keeps one code path and no new layer. The cost is that one shadow serves every head in a pack, and chin heights differ by about 14 px.

## Approved shading and follow-up tweaks

We approved the under-jaw shading as it stands: the same strength, painted into the neck art. We then made two follow-up tweaks.

- We widened the two narrowest necks so they fill the civilian and candidate collars. Human neck `03` went from 50 px to 63 px across at y=160, and spacer neck `02` from 36 px to 52 px. Both flare a little toward the collar. The shadow was stretched with the neck, so its strength is unchanged.
- We rounded off the flat chins on human head `06` and spacer head `02`. The chin keeps its height at the centre and the square corners curve up into the jaw.

## New art: options only

We have not added any new art. These are options to pick from. Adding a variant to a folder changes which part a seed picks for that layer.

1. **More human hair.** A bun, a pixie cut, a braided crown and tight coils, which the style guide lists as thin.
2. **More human extras.** Earrings, an eyepatch, a mask or a breathing tube.
3. **Fill out the spacer pack.** More spacer heads and hair, and a few more cybernetic extras.
4. **Fill out Kzari and Thalox.** A single-ridge Kzari crest, and more Thalox heads and tentacles.
5. **A new alien species pack.** One more original silhouette beside Kzari and Thalox.
6. **Age.** An optional age layer (lines, greying) tied to the person's years. This would need a small renderer change.

## Open questions

- Spacer necks `01` and `04` still leave some background beside the neck inside the civilian and candidate collars. Should we widen those too?
- Human heads `02` and `05` and spacer heads `03` and `06` also have fairly broad chins. Should we round any of those?
- Which of the new-art options, if any, should we do next?
