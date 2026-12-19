# Hit Replay Viewer: keyframe cell grid (ADA-135)

Status: Built 2026-12-12, focused tests pass, **not played**. Delete once played and SandSim's keyframes are confirmed to match the assumptions below.

## What it does

- A replay with `DamageReplay.Keyframes` plays the keyframes (sorted by `TimeS`) instead of `Frames`. A replay without keyframes works exactly as before (before / hit n / after, 0.6 s a step).
- Controls: step back, Play/Pause, step forward, Loop (on), speed 5–60 keyframes/s (20 by default), a scrubber showing keyframe n / N and `TimeS` in ms, "Show components" (on), "Changed only". The engine's `Moments` are buttons that jump to the last keyframe at or before their time (faded until reached); the latest reached moment is printed on the canvas.
- Slot health in the table and the component overlay runs linearly from "before" at the first keyframe to "after" at the last (keyframes carry no slot health).
- "Show components" draws the hull outline, the component boxes (fills at 30% of their usual alpha so the grid shows through) and the hit arrows on top of the grid. Off: grid only.

## Rendering

- One SDL3 texture (RGBA8888, blend on, nearest-neighbour scale mode), drawn with `drawList.AddImage` over `BoundsM` through the viewer's `toScreen` (nose right, port up).
- Each keyframe is rasterized once (`DamageReplayGridRaster.Rasterize`, cached by step, cache dropped past about 64 MB); the texture is re-uploaded only when the shown keyframe changes. The texture and cache are destroyed when the record changes or the window closes.

## Row orientation (assumption)

Cells are row-major. **Row 0 is the row at `BoundsM.Y`** (the minimum Y: starboard, the bottom of the plan view) and column 0 is at `BoundsM.X` (aft). The raster keeps that order (pixel row 0 = starboard row), and the viewer flips V (`uv0 = (0,1)`, `uv1 = (1,0)`) so port (+Y) is up. If SandSim writes row 0 at the top (MaxY), swap the two UVs in `DamageReplayWindow.DrawCanvas`.

The demo confirms the orientation: its round enters from port (+Y) and its entry hole is in the high rows, which appear at the top. A test checks the high rows lose cells first.

## Material index mapping

- `DamageReplayScene` has a new optional `Materials` list (`DamageReplayMaterial(Key, Contents?)`), filled by `SnapshotOf` in `ShipScene.Materials` order, so index i of `CellMaterial` names material i. Each material carries the contents of the first plan block made of it (null if no plan block uses it). In memory only, like the rest of the record; null or empty falls back to hashed colours.
- 255 is empty and fully transparent. No other reserved ids.
- Kind, in order: key contains "plasma" or "molten" → hot; key contains "debris" → debris; key starts with `armor:` → armour; otherwise by contents.

| Kind | Contents / key | Colour |
| --- | --- | --- |
| Armour | `armor:` key, Armor | blue-grey (150,165,190) |
| Structure | Structure, Solid, Empty | grey (105,105,115) |
| Machinery | Machinery, Electronics | blue (60,150,230) |
| Fuel | Fuel | yellow (225,190,40) |
| Coolant | Coolant | teal (60,215,200) |
| Explosive | Explosive | red (235,70,50) |
| Crew/cargo | Crew, Cargo | green (80,200,90) |
| Hot | "plasma"/"molten" key | orange (255,150,40) |
| Debris | "debris" key | brown (190,140,100) |
| Unknown | no contents, index past the list, no list | FNV-1a hash of the key (or "#index") to a hue, s 0.55, v 0.85 |

- Integrity (clamped 0..1, NaN = 1): brightness × (0.25 + 0.75 i), alpha × (0.5 + 0.5 i). A destroyed cell (0) is dark and half transparent; it is still drawn.

## Demo

"Load demo grid (dev)" (small button in the left list, needs a loaded game) builds `DamageReplayDemo.Build`: a 60 × 20 m ship (0.5 m cells, 120 × 40), 90 keyframes over 90 ms of a kinetic round coming straight down from port into the reactor: the hole grows, a plasma ring fades, 60 debris particles fly on and spall back out, integrity falls around the channel, four moments. It is held by the window only (never in the store) and listed first as "[DEMO] DEMO grid ship".

## Settings

The Damage Engine section of Settings (engine combo, unregistered-id preview, "Use Simple for out-of-view NPC combat") already existed and works. Added only a tooltip on each engine in the combo with its Version, Caps and Cost (`DamageEngineOption.Details`, filled by the host).

## Open questions for Jon

- Row orientation: confirm SandSim writes row 0 at `BoundsM.Y` (see above).
- Should SandSim reserve material ids for plasma/molten and debris (e.g. 253/254) instead of the viewer matching key text?
- Keyframe playback starts paused on the first keyframe; should it auto-play on selection?
- Slot health between keyframes is a linear blend; should SandSim add per-keyframe slot health (or moments with `SlotId`) instead?
