# Portrait style guide

Practical rules for adding or revising layers in `Pulsar4X.Client/Resources/Portraits`. The Client composites a bust from species packs; the engine only stores a seed, a role, and a species pack id.

## Canvas and alignment

- Every PNG is **256×256 RGBA**. The renderer scales to 48px (small) or 128px (large) and applies head-sidecar offsets in template pixels (`PortraitAnchors.TemplateSize = 256`).
- Transparent background. No keyed magenta/teal leftovers, no matte fringe, no baked-in backdrop.
- Front-facing bust. Human heads sit roughly in x 62–192, y 25–185 (chin ~y 170–180, hairline ~y 30–40, eyes ~y 90–110, mouth ~y 130). Necks occupy ~y 127–247; uniforms sit on the shoulders at the bottom of the canvas (human y ≈ 148–255, almost full width; Kzari uniforms are narrower, x ≈ 32–224, y ≈ 163–255).
- Align new parts to the pack's existing head/neck template. Do not recentre a part in its own frame.
- Heads may ship a sidecar `head/NN.json` with `anchors` in 256-px offsets (`eyes`, `nose`, `mouth`, `hairline`). Warped heads (human 07 long/narrow, 08 wide/round) need accurate sidecars. Default anchors (when `species.json` omits `anchor`) are in `PortraitAnchors.DefaultAnchor`.

## Line, fill, and consistency

- Flat vector illustration: soft anti-aliased silhouettes, a few large fill shapes, gentle self-shading. Not painterly, not inked comic outlines on skin or hair.
- Accessory strokes (glasses, frames) are dark and thin, about 2px (~radius 1–3 at 256). Typical frame colour `#292929`.
- Uniforms are painted role colours with soft fold shading, not a multiply-tint of grey (the `uniform` palette is near-white and should stay that way).
- What keeps the set consistent: one template pose per pack, shared grey shading on tintable parts, the same bust crop, and role uniforms that share a cut within a species and differ by colour and a little trim.

## Palettes (from the shipped packs)

Tintable layers are light grey (about 240–250, shaded down to ~197–227) so a **multiply** tint produces the palette colour. Sampled values:

Human (`species.json`):

- Skin: `#F6D3B8` `#EEBF98` `#E0A878` `#C98A5E` `#A56A42` `#8A5231` `#6B3B22` `#4A2A18`
- Hair: `#1C1A1A` `#3B2A20` `#5C3D2A` `#8B5A2B` `#B58A45` `#D9B866` `#A8472B` `#C9C9CC`
- Eye: `#4B3621` `#3B6B1F` `#2E5A88` `#6B7B8C` `#7A5B2E`
- Uniform tint (keep near-white): `#FFFFFF` `#F4F1EC` `#ECEFF4` `#F2F0E8`

Kzari:

- Chitin: `#7FA56B` `#5E9C8F` `#B8864B` `#A5573F` `#8E7FB0` `#5F7FA8` `#B45A6E` `#C9C2A4`
- Crest: `#E8A33D` `#D4476B` `#3FB6C9` `#9BCB3C` `#7B5BC9` `#E8E2C8`
- Eye: `#FFB300` `#8FE03A` `#B06CFF` `#3CE0F0` `#FF4A3D`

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

## Layer naming, order, and transparency

Folder names match `species.json` `folder` / `id`. Variant files are `01.png`, `02.png`, or `NN-slug.png` (extras, facial-hair). **Role uniforms must be `{role}.png`**, exactly the `PortraitRoles` string (`market-head.png`, not `market_head.png`).

Human draw order (back to front): `background` (shared), `back-hair`, `neck`, `uniform`, `head`, `eye-whites`, `eyes`, `brows`, `nose`, `mouth`, `facial-hair`, `hair`, `extras`, `insignia` (shared), `badge` (shared).

Kzari: `background`, `crest-back`, `neck`, `uniform`, `head`, `markings`, `crest`, `eyes`, `mandibles`, `extras`, `insignia`, `badge`.

Optional layers use `emptyChance` (human back-hair and facial-hair 0.6, hair 0.05, extras 0.5; Kzari crest-back 0.45, crest 0.15, markings 0.55, extras 0.55). A seed of 0 or a blank role/species is an empty post, not a face. The picker uses a fixed SplitMix32 PRNG: one colour per palette in `species.json` key order, then each layer (so hair, brows, and facial-hair stay the same hair colour). `byRole` layers pick `{role}.png` and fall back to `civilian.png`.

The `.csproj` already copies `Resources/Portraits/**/*` (PNG and sidecars). New files in those folders are included; do not add a second copy rule.

## How species, roles, and seeds pick a face

- `Portraits.PackFor` chooses the pack from the person's species, else the faction's primary species, else `"human"`.
- `Portraits.RoleOf` follows the current post: industry head, market head, navy/ground (captain), scientist, city-hall chair (administrator), otherwise civilian. Candidates and lab technicians carry those roles on their own objects, not via `RoleOf`. A ship's seated commander is forced to captain in the projector.
- `PortraitPicker.Pick(catalog, seed, role, factionColour, species)` is pure and must stay in lockstep with `portrait-art/compose_preview.py`.

## Checklist for a new layer

1. Draw or derive a 256×256 RGBA part, aligned to the pack template, with a clean alpha edge.
2. Tintable? Normalise to light grey (≈240–250 with darker grey shading). Fixed colour? Set the layer `tint` to `none` (or leave uniforms painted and the uniform palette near-white).
3. Name it `NN.png` / `NN-slug.png`, or `{role}.png` for a uniform. Put it in `species/<id>/<folder>/` or `shared/<folder>/`.
4. If it is a new layer id, append it to that pack's `species.json` in draw order, with `tint`, `emptyChance`, `byRole`, `shared`, and `anchor` as needed.
5. New heads need `head/NN.json` anchors.
6. Preview with `compose_preview.py` (or the contact-sheet script) at 256 and at 48px. Check multiply tints on at least two palette colours and that optional layers vanish cleanly when empty.
7. If you add a role, add `PortraitRoles`, hook `Portraits.RoleOf` (and any view fields the UI needs), ship `{role}.png` for every pack, and extend `PortraitRoles.All` tests.

## Counts (after the 25 November 2026 pass 2)

- Human: back-hair 4, brows / eye-whites / eyes / mouth / nose 9, extras 8, facial-hair 11, hair 14 (slot `11.png` is a fully transparent bald placeholder — do not overwrite it), heads 8, necks 5, uniforms 8.
- Kzari: crest 5, crest-back 6, extras 7, eyes / heads / mandibles 6, markings 3, necks 5, uniforms 8.
- Shared: backgrounds 6, insignia 6, badges 6.

Still thin, if a later pass wants more: human back-hair (a bun-from-behind, pixie, braid-crown), tight coils or shaved-side hair, extras such as earrings / eyepatch / mask, and a couple more Kzari crests (a single central ridge). Necks, shared plates, and Kzari frills are in better shape now.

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
