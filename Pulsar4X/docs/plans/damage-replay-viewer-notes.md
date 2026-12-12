# Damage: hit replay viewer — notes

2026-12-12. Branch `damage/replay-viewer`, from DamageBranch `db66e0009`. Done unattended; the decisions below were made without asking and are open to change. Parents: [damage-core-contract-notes.md](damage-core-contract-notes.md), [damage-wire-layout-scene-notes.md](damage-wire-layout-scene-notes.md).

## As built

- **Scene hash leaves out stored goods** (`ShipSceneBuilder`). The contents block of a tank or hold (its mass and its blended material) is still in the scene, so the engine sees the live fuel and cargo, but it is not hashed. The hash covers design id and version, layout style and version, slice size, outline, every structural and armour block, and only the materials those blocks use. The slice size now comes from the outline, the structural blocks and each placed component's layout rectangle, so a zone that exists only while full cannot change it. Burning, refuelling, or changing the fuel mix keeps the hash, so a saved engine blob (`ShipDamageStateDB`) stays valid. Losing a part still changes it. Hash values differ from the ones the previous branch produced, so a blob saved by the previous build is dropped once. No engine in the repo saves a blob yet. The `ShipScene.SceneHash` doc says this now.
- **`SimpleDamageEngine` has `DamageCaps.Replay`.** It records only when `DamageBudget.Replay` asks; with `DamageBudget.Unlimited` the result and `Replay` (null) are unchanged. It writes one `ReplayFrame` per hit at `i × ReplayStepS` (1 ms, a nominal step; the engine has no clock). A frame holds the slots that hit changed and its rays (Z = 0):
  - kinetic and beam: one ray across the armour plate crossed (energy arriving there; for a beam, after reflection), then one across each slot reached while energy remained (entry to exit of the slot's blocks, energy arriving at that slot). A line that missed every part and was given a part by mass draws from the plate exit (or the line origin) to that part's centre;
  - blast: one ray per slot from the burst point (standoff out from where the line meets the hull: armour plate, else the first block) to the slot's centre, carrying its share.
  - A slot reaching 0 is a `ReplayMoment(time, "destroyed", slot)`. `ReplayDetail.Moments` gives moments only. `MaxFrames` caps frames. There are no keyframes or tracks.
- **`DamageService.Replays`** (`DamageReplayStore`): a locked ring buffer, default 50 (`Capacity`, at least 1), with `CaptureAll` (dev), `Snapshot()` oldest first, `Clear()`, and `Version` for the UI. It lives on `game.Damage`, which is not serialised, so nothing goes into the save (tested). `ResolveAndApply` captures when `ShouldCaptureReplay(target)` is true: `CaptureAll`, or a player faction owns the target, or a player faction has `HasSensorContact` on it. Player factions are the same set as for out-of-view. Only the target is checked; the attacker is not. A captured hit asks the engine for `ReplayDetail.Full`. An uncaptured hit runs exactly as before.
- **`DamageReplayRecord`**: sequence, game time, target id/name/faction, the engine whose result was applied (after fallback), status and message, a `DamageReplayScene` (scene hash, slice size, outline, every block as a `DamageReplayZone`: slot, bounds, shape, contents, thickness, radius; no materials), the hits as `DamageReplayImpact` (kind, entry, direction, energy, source id), the engine's `DamageReplay` as returned, every component slot with name and health before and after (a slot gone after the hit is `Destroyed`, health 0), and the applier's damaged and destroyed counts and ship-lost flag.
- **Hit Replay Viewer** (`Pulsar4X.Client.Host/DevTools/DamageReplayWindow.cs`). It reads `GameLifecycle.Instance.Game.Damage.Replays` directly, like the other host dev windows; there is no Api view.
  - Open it from Settings → dev tools list → "Show Hit Replay Viewer" (registered in `DevToolWindows`, key `damage-replay`), or from the "Hit replays..." button at the top of the Game Log. The log only shows the button when the host has registered the tool.
  - Left: dev "Capture every hit" toggle, capacity, Clear, and the hits newest first (time, ship, engine, hit count, damaged/destroyed, ship lost).
  - Right: a top-down canvas (nose right, port up): hull outline, armour plates, component zones coloured green→red by health at the current step (grey when gone, contents zones fainter), hover tooltips, one arrow per incoming hit drawn to where its line meets the ship box (current hit bright, earlier faint), and the engine's rays in magenta, thickness by log energy. Below it: Play/Pause, a step slider (0 = before, then one step per engine frame, or a single "after" when the engine gave no frames), and a per-slot table (before, at step, after, result) with a "changed only" filter.

## Defaults chosen

- Cap 50, not saved, dev capture off. `CaptureAll` and `Capacity` are runtime only, not game settings: `SettingsWindow.cs` and `GameSettings` were out of bounds for this branch.
- Frame step 1 ms. Play advances one step every 0.6 s of real time.
- Replay is captured on the target side only. A player's ship firing on an unseen NPC is not captured unless the player also has a contact on the target, which it normally does when it fires.

## Open questions

1. Should `CaptureAll` and `Capacity` be game settings (a SettingsWindow row) instead of runtime toggles in the viewer?
2. Should a hit be captured when only the attacker is a player's (mirroring `IsOutOfPlayerView`)?
3. Should the record keep the scene's materials, so the viewer can colour zones by material and the sand-sim keyframes (`CellMaterial` indexes `ShipScene.Materials`) can be drawn?
4. The viewer does not draw `ReplayKeyframe`s or `ReplayTrack`s yet; no engine makes them. Draw them when the sand-sim lands.
5. Is a nominal 1 ms per hit right for the simple engine, or should frames carry the batch's real hit times once batches have them?
6. The Game Log button opens the viewer on its own. Should log rows link to the matching record (needs a record id on the hit's log event)? Ship logs now do (see [damage-ship-combat-logs-notes.md](damage-ship-combat-logs-notes.md)); the Game Log still does not.
7. Contents are out of the hash. An engine that bakes contents into its blob must now rebuild them from the scene each resolve. Is that the contract we want, or should engines get a separate contents hash?
8. A player-facing (non-dev) version of the viewer would need an Api view (`IGameClient`) instead of reading the engine through the host.
