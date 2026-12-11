# Portrait style guide

Practical rules for adding or revising layers in `Pulsar4X.Client/Resources/Portraits`. The Client composites a bust from species packs; the engine only stores a seed, a role, and a species pack id.

## Canvas and alignment

- Every PNG is **256×256 RGBA**. The renderer scales to 48px (small) or 128px (large) and applies head-sidecar offsets in template pixels (`PortraitAnchors.TemplateSize = 256`).
- Transparent background. No keyed magenta/teal leftovers, no matte fringe, no baked-in backdrop.
- Front-facing bust. Human heads sit roughly in x 62–192, y 25–185 (chin ~y 170–180, hairline ~y 30–40, eyes ~y 90–110, mouth ~y 130). Necks occupy ~y 127–247; uniforms sit on the shoulders at the bottom of the canvas (human y ≈ 148–255, almost full width; Kzari uniforms are narrower, x ≈ 32–224, y ≈ 163–255).
- Align new parts to the pack's existing head/neck template. Do not recentre a part in its own frame.
- Heads may ship a sidecar `head/NN.json` with `anchors` in 256-px offsets (`eyes`, `nose`, `mouth`, `hairline`). Warped heads (human 07 long/narrow, 08 wide/round) need accurate sidecars. Default anchors (when `species.json` omits `anchor`) are in `PortraitAnchors.DefaultAnchor`.

## Line, fill, and consistency

- Flat vector illustration with a **soft form-shading pass** (v3a): soft anti-aliased silhouettes, a few large fill shapes, then wide-radius lighting so heads, hair-like parts and uniforms read with more volume. Not painterly, not inked comic outlines, no visible pore noise or hard shade blobs.
- Accessory strokes (glasses, frames) are dark and thin, about 2px (~radius 1–3 at 256). Typical frame colour `#292929`.
- Uniforms are painted role colours with soft fold shading, not a multiply-tint of grey (the `uniform` palette is near-white and should stay that way). The shading pass deepens existing folds and adds a little collar AO; it must not shift hue (especially gold trim).
- What keeps the set consistent: one template pose per pack, shared grey shading on tintable parts, a shared light direction, the same bust crop, and role uniforms that share a cut within a species and differ by colour and a little trim.

## Palettes (from the shipped packs)

Tintable layers are light grey so a **multiply** tint produces the palette colour. After the v3a shading pass, values stay in about **150–252** (highlights near 250, the deepest sockets/jaw around 150) so dark skin tints do not go muddy. Base fills were about 240–250 with self-shade around 197–227. Sampled palette colours:

Human (`species.json`):

- Skin: `#F6D3B8` `#EEBF98` `#E0A878` `#C98A5E` `#A56A42` `#8A5231` `#6B3B22` `#4A2A18`
- Hair: `#1C1A1A` `#3B2A20` `#5C3D2A` `#8B5A2B` `#B58A45` `#D9B866` `#A8472B` `#C9C9CC`
- Eye: `#4B3621` `#3B6B1F` `#2E5A88` `#6B7B8C` `#7A5B2E`
- Uniform tint (keep near-white): `#FFFFFF` `#F4F1EC` `#ECEFF4` `#F2F0E8`

Kzari:

- Chitin: `#7FA56B` `#5E9C8F` `#B8864B` `#A5573F` `#8E7FB0` `#5F7FA8` `#B45A6E` `#C9C2A4`
- Crest: `#E8A33D` `#D4476B` `#3FB6C9` `#9BCB3C` `#7B5BC9` `#E8E2C8`
- Eye: `#FFB300` `#8FE03A` `#B06CFF` `#3CE0F0` `#FF4A3D`

Human (spacer) (`species/human-spacer`, display name "Human (spacer)"):

- Skin (paler / cooler than stock human): `#F3E6DC` `#E8D6C8` `#E2D0C6` `#D4C8BC` `#C4B8B0` `#A89690` `#8E7A78` `#6A5A58`
- Hair (ash, silver, cropped dark): `#1A1A1C` `#2C2A2A` `#4A423C` `#6B6560` `#9A9AA0` `#C8C8CC` `#8A7A6A` `#5A6570`
- Eye: `#6B7280` `#5A7A8C` `#4A6B4A` `#8A7A4A` `#3A3028`
- Uniform tint: same near-white set as human

Thalox (`species/thalox`):

- Mantle (sea-greens, teals, violets, pale sand): `#7BAF9E` `#5E9C8F` `#4A7A8A` `#8F7A9E` `#C4B89A` `#3D6B5C` `#A8C4B8` `#6A8B9A`
- Tentacle: `#3FB6A8` `#D4476B` `#7B5BC9` `#E8C07A` `#2A8B7A` `#C97A5A`
- Eye: `#FFB300` `#3CE0F0` `#E8F0A0` `#1A3040` `#7EC8FF`
- Uniform tint: same near-white set as human

Fixed-colour parts (`tint: "none"`): human mouths are mauve around `#A86058` / `#A06058`; eye-whites are near `#F8F8F8`; shared badges are muted gold `#D6C478`; insignia are light grey and take the faction tint.

Painted uniform body colours (approximate, from the assets):

| Role | Human | Kzari |
| --- | --- | --- |
| captain | navy `#0C244C`, gold trim | navy `#0C2C50`, gold trim |
| administrator | mid grey `#74747C` | mid grey `#808088` |
| industry-head | orange `#E45C0C`, yellow stripe | orange `#FC7010`, yellow stripe |
| market-head | forest green `#1C8454`, gold stripe `#E0B024` | forest green `#209060` |
| lab-technician | teal `#1C5060` | teal `#185454` |
| scientist | white coat `#E8E8EC` over navy | white `#ECECEC` over navy |
| civilian | charcoal `#242C38` | charcoal `#2C3038` |
| candidate | light grey `#949498`, shorter hem | light grey `#A8A8AC`, shorter hem |

`human-spacer` uniforms are the human cuts scaled narrower (shoulders ~0.88) and use the same painted role colours. `thalox` uniforms are the human cuts with a deep scoop neckline so the gilled neck shows; same role colours.

## Layer naming, order, and transparency

Folder names match `species.json` `folder` / `id`. Variant files are `01.png`, `02.png`, or `NN-slug.png` (extras, facial-hair). **Role uniforms must be `{role}.png`**, exactly the `PortraitRoles` string (`market-head.png`, not `market_head.png`).

Human draw order (back to front): `background` (shared), `back-hair`, `neck`, `uniform`, `head`, `eye-whites`, `eyes`, `brows`, `nose`, `mouth`, `facial-hair`, `hair`, `extras`, `insignia` (shared), `badge` (shared).

Kzari: `background`, `crest-back`, `neck`, `uniform`, `head`, `markings`, `crest`, `eyes`, `mandibles`, `extras`, `insignia`, `badge`.

Human (spacer): same as human, but there is no `back-hair` layer (cropped / shaved styles only). Close-cropped hair, high `emptyChance` on facial-hair (0.7), slightly lower on extras (0.35) so cybernetics show more often, and hair at 0.12.

Thalox: `background` (shared), `tentacle-back`, `neck`, `uniform`, `head`, `eyes`, `tentacles`, `extras`, `insignia` (shared), `badge` (shared). No hair, nose, mouth, or mandibles. Oral tentacles are required (`emptyChance` 0); tentacle-back is optional (0.35); extras 0.5.

Optional layers use `emptyChance` (human back-hair and facial-hair 0.6, hair 0.05, extras 0.5; Kzari crest-back 0.45, crest 0.15, markings 0.55, extras 0.55). A seed of 0 or a blank role/species is an empty post, not a face. The picker uses a fixed SplitMix32 PRNG: one colour per palette in `species.json` key order, then each layer (so hair, brows, and facial-hair stay the same hair colour). `byRole` layers pick `{role}.png` and fall back to `civilian.png`.

The `.csproj` already copies `Resources/Portraits/**/*` (PNG and sidecars). New files in those folders are included; do not add a second copy rule.

## Soft shading (v3a)

A scripted pass is applied on top of the flat fills so the layered packs still composite and multiply-tint, but read with more volume. Approved look: v3a form light (1.6× the v2 amount) on faces, necks and hair-like layers; v2 fold treatment on uniforms.

- **Light direction:** upper-left, slightly in front (vector about `(-0.32, -0.72, 0.62)` in image space, +y down). The same direction is used on every pack and layer so features sit naturally on the shaded head.
- **Value range:** tintable greys stay in about 150–252. Do not add high-frequency skin noise (it reads as dirt, especially on dark skin and blonde hair).
- **Method:** form is driven by each layer's own alpha (distance field + a wide Gaussian "plumpness"), plus head-sidecar anchors for sockets, hairline and jaw. All shade maps are blurred with a wide Gaussian — no hard blobs. Socket darkening lives on the **head**, slightly below the eye anchor, so eye layers sit on top. Hair-like parts get a soft volume gradient and a **single** highlight band placed in that layer's own upper third (not a fixed human crown point).
- **What the script does automatically:** heads, necks, noses and brows (human / human-spacer); Kzari mandibles get shared-light form only (no human jaw priors); hair, back-hair, facial-hair, Kzari crest / crest-back / markings, and Thalox tentacles / tentacle-back (volume + one highlight); all role uniforms (fold/light pass + a little extra fold contrast, hue preserved); a mild vignette on shared backgrounds. Fully transparent slots (human `hair/11.png`) are skipped. Alpha channels are copied through unchanged.
- **What it does not touch:** mouths, eye-whites, eyes, extras, badges, insignia (fixed colour, or already a small tinted iris). Leave those alone unless you are drawing a new part.
- **Applying or revising:** run `/workspace/pulsar4x-team/portrait-art/work/apply_shaded_v3a_20261125.py` against a tree of *flat* originals (the script writes in place; snapshot first). It is not in the game repo. After a run, spot-check warped heads (human 07 / 08, spacer heads), a dark-skin tint, a blonde, a Kzari crest and a Thalox tentacle cluster. Unusual silhouettes may still want a short hand pass on the highlight band.

## How species, roles, and seeds pick a face

- `Portraits.PackFor` chooses the pack from the person's species, else the faction's primary species, else `"human"`.
- `Portraits.RoleOf` follows the current post: industry head, market head, navy/ground (captain), scientist, city-hall chair (administrator), otherwise civilian. Candidates and lab technicians carry those roles on their own objects, not via `RoleOf`. A ship's seated commander is forced to captain in the projector.
- `PortraitPicker.Pick(catalog, seed, role, factionColour, species)` is pure and must stay in lockstep with `portrait-art/compose_preview.py`.

## Thrumbrood creature pack (9 Dec 2026)

`species/thrumbrood/` is a creature pack, not a leader pack. Its species.json has `"roles"`: `stage-1` … `stage-12` and `queen`. Every layer except the background is `byRole`, with one file per role:

- `background/01-03.png`: starfields, not tinted, with the shared vignette.
- `fins/<role>.png` (glow tint): the solar-fin membranes, behind the body.
- `body/<role>.png` (hide tint): the segmented grub body, the gut bulge and the brood sac.
- `plates/<role>.png` (plate tint): mandibles, carapace, spines, vents, crown and drive nozzle.
- `glow/<role>.png` (glow tint): eyes, solar skin, drive plume, energy store, sensor pits, and the vent, crown and brood glow.

The creature grows from about a quarter of the frame at stage 1 to bleeding off the edges at stage 12. Organs are added in the plan's order: solar-skin, ion-drive, energy-store, mandibles, carapace, sensor-pits, gut, spine-launcher, solar-fins, heat-vents, brood-sac, resonance-crown. The queen has a bloated pale abdomen, a seven-horn crown, a glowing brood sac and two larvae beside her. She has no spines or vents. Body and plates get the v3a form light and highlight. Glow layers are flat, with a soft halo. The generator is `portrait-art/work/thrumbrood20261209/make_thrumbrood.py`, and it rebuilds every file.

## Checklist for a new layer

1. Draw or derive a 256×256 RGBA part, aligned to the pack template, with a clean alpha edge.
2. Tintable? Normalise to light grey (≈240–250 with darker grey shading). Fixed colour? Set the layer `tint` to `none` (or leave uniforms painted and the uniform palette near-white).
3. Name it `NN.png` / `NN-slug.png`, or `{role}.png` for a uniform. Put it in `species/<id>/<folder>/` or `shared/<folder>/`.
4. If it is a new layer id, append it to that pack's `species.json` in draw order, with `tint`, `emptyChance`, `byRole`, `shared`, and `anchor` as needed.
5. New heads need `head/NN.json` anchors.
6. Preview with `compose_preview.py` (or the contact-sheet script) at 256 and at 48px. Check multiply tints on at least two palette colours and that optional layers vanish cleanly when empty.
7. If you add a role, add `PortraitRoles`, hook `Portraits.RoleOf` (and any view fields the UI needs), ship `{role}.png` for every pack, and extend `PortraitRoles.All` tests.

## Counts (after the 25 November 2026 pass 3)

- Human: back-hair 4, brows / eye-whites / eyes / mouth / nose 9, extras 8, facial-hair 11, hair 14 (slot `11.png` is a fully transparent bald placeholder — do not overwrite it), heads 8, necks 5, uniforms 8.
- Human (spacer): brows / eye-whites / eyes / mouth / nose 6 (reused human parts), extras 6 (ocular implant, cranial port, comm earpiece, visor strip, cheek jack, temple implant), facial-hair 4 (close-cropped only), hair 6 (short caps, mohawk, buzz), heads 6 (taller / narrower warps with sidecars), necks 4, uniforms 8. No back-hair folder.
- Kzari: crest 5, crest-back 6, extras 7, eyes / heads / mandibles 6, markings 3, necks 5, uniforms 8.
- Thalox: extras 5 (biolume, moisture visor, circlet, temple filter, slash), eyes 6, heads 6 (bulb / teardrop / wide / lobed, with sidecars), necks 5 (wide, gilled), tentacle-back 4, tentacles 6, uniforms 8.
- Shared: backgrounds 6, insignia 6, badges 6.

Still thin, if a later pass wants more: human back-hair (a bun-from-behind, pixie, braid-crown), tight coils on the stock human pack, extras such as earrings / eyepatch / mask, and a couple more Kzari crests (a single central ridge). The spacer and Thalox packs are new in pass 3 and can take more variants later.

Adding a PNG to a folder changes which variant a given seed picks for that layer (`rng.Next(fileCount)`). Adding a layer in the middle of `species.json` (as `markings` was, after `head`) also shifts later layer picks for existing seeds. New palette colours would similarly retint existing faces; none were added in pass 2. Palettes were left alone on purpose.

### Market-head role

There was no `market-head` portrait role, even though the colony market seat and `MarketSeatUi` already draw a roster portrait. This change adds it:

- `PortraitRoles.MarketHead = "market-head"`, included in `PortraitRoles.All` after `industry-head`.
- `Portraits.RoleOf` returns it when `MarketSeat.HoldsMarketSeat` is true (same pattern as the industry head). The Market tab already uses `MarketSeatUi.Portrait` → `PortraitIdentity.Of` on the roster, so the green uniform appears without a new UI path.
- Distinguishing art: `species/human/uniform/market-head.png` and `species/kzari/uniform/market-head.png` (industry-head cut, forest green body, gold stripe).

Still open, on purpose: `ColonyView` has `MarketHeadId` / `MarketHeadName` but no `MarketHeadPortraitSeed/Role/Species` fields (unlike the industry head and the chair). `MarketSeatUi` documents that it looks the person up on the roster for that reason. Adding those three fields on `ColonyView`, filling them in `GameProjector` beside the industry-head block, and a `PortraitIdentity.MarketHead(ColonyView)` helper would match the other posts; it was left out of this change to keep the hook inside portrait role + uniform + `RoleOf`.

## 2026-11-25 sample layers

Pass 1, derived with PIL from existing parts (no new generator plates): market-head uniforms (both packs); human `back-hair/04.png` (ponytail from `02`); human `hair/12.png` (horizontal flip of the `10` braid); human `extras/07-glasses-oval.png` (oval warp of the round glasses); Kzari `crest/05.png` (shorter horns from `03`); Kzari `crest-back/03.png` (narrower spikes from `02`). Regeneration: `/workspace/pulsar4x-team/portrait-art/work/make_portraits_20261125_samples.py`.

Pass 2: the ponytail nape on `back-hair/04.png` was rebuilt as a pulled-back side ponytail that hangs over the right shoulder (a centred tail sits behind the neck layer and disappears in composites). Also added human necks `03`–`05` (narrower, wider, tapered) and the same for Kzari; Kzari crest-backs `04`–`06` (smaller scallop, longer ruff, central spikes); shared backgrounds / insignia / badges `04`–`06`; human `hair/13.png` (topknot) and `hair/14.png` (flip of the `06` side-puff); facial-hair `10-stubble` and `11-pencil-moustache`; and a new Kzari `markings` layer (spots, stripes, chevron) with `tint: "crest"` and `emptyChance` 0.55, drawn after `head`. Regeneration: `/workspace/pulsar4x-team/portrait-art/work/make_portraits_20261125_pass2.py`.

Pass 3: two new loadable packs, discovered the same way as Kzari (`PortraitCatalog.Load` scans `species/*/species.json`). They are not wired into `GameData` species (warp-tech-start still maps Human → `human` and Xenos → `kzari`). To use them in a game, set a species blueprint / `SpeciesDB.PortraitPack` to `human-spacer` or `thalox`. That was left out of this change so portrait scope does not include a third playable species or any balance data.

- `human-spacer` ("Human (spacer)"): long-term low-g look — taller / narrower heads warped from the human set, paler or cool-tinted skin, close-cropped or shaved hair, and cybernetic extras. Face parts are copied into the pack (packs do not inherit folders from each other). Uniforms are a narrower recut of the human set. Hanging back-hair was omitted on purpose.
- `thalox` ("Thalox"): an original amphibian-cephalopod. Bulbous mantle, large frontal (not compound) eyes, oral tentacles, gilled neck, scoop-neck uniforms recut from the human set. Silhouette is distinct from both the human oval and the Kzari wedge / mandibles / crest. Drawn in PIL at 4× and downsampled so line weight and flat two-tone fills match the existing packs.

Regeneration: `/workspace/pulsar4x-team/portrait-art/work/make_portraits_20261125_pass3.py` (calls `make_portraits_20261125_pass3_fix.py` for the outlined Thalox parts and spacer hair cleanup).

Pass 4 (shading): the approved v3a soft-lighting pass was applied to the shipped `human`, `human-spacer`, `kzari` and `thalox` packs and to shared backgrounds. Layer counts and file names are unchanged (picker seeds stay stable). Regeneration (from a flat snapshot, in place): `/workspace/pulsar4x-team/portrait-art/work/apply_shaded_v3a_20261125.py`.


Pass 5 (fit audit, 2 Dec 2026): hair and facial-hair layers are shared by every head in a pack and only translate with the head sidecar anchors, so they must fit the pack's *common* skull, not one head. Rules used: (1) the hair top must reach the skull top on every head (no bare skull above the hairline); (2) hair outer edge sits within about -3 to +6 px of the skull edge at the hair rows (human heads 7 and 8 were pulled about halfway toward the width of heads 1-6 so one hair layer can fit all eight); (3) beards must be one connected mass that meets the jaw (no detached fringe, no enclosed skin bubbles; the open skin patch around the lips is intended). Preview and check with `portrait-art/work/fit20261202/` (`num2.py` hair overhang, `num3.py` beard/chin numbers, `grid2.py` every part over every head). Layer counts and file names unchanged; seeds are stable.
