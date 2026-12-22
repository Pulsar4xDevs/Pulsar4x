# Audio

Status: v1 built 2026-12-22 (main-thruster sound). Map animation sounds added 2026-12-22 (drop pods, cargo launches, cargo planes, shuttles). Not yet heard by a person on real speakers; tuning is open.

All sound is made in C# at run time. There are no audio files. Code is in `Pulsar4X.Client/Audio/`.

## Pieces

| Type | Job | SDL? |
|---|---|---|
| `AudioManager` | Owns the one SDL3 audio stream (default playback device, mono, 32-bit float, 48 kHz). SDL's audio thread asks it for samples and it hands them to the mixer. `Update()` once a frame pauses the device when no voice is playing and resumes it when one starts. | yes |
| `AudioMixer` | Sums the active voices per bus, turns each bus by its volume, ramps volume changes over one buffer, clamps to −1..1. Thread-safe. | no |
| `IAudioVoice` | One sound source: `Bus`, `IsActive`, `MixInto(buffer, sampleRate)`. | no |
| `ThrusterSynth` | The main-thruster voice (below). | no |
| `ThrusterAudioGate` | Pure decision: play or not, and how loud, from `ThrusterAudioInputs`. | no |
| `ThrusterAudio` | Glue: reads settings, clock, focused ship and camera each frame, asks the gate, sets the synth target, calls `AudioManager.Update()`. Created by `PulsarMainWindow`. | no |
| `AnimationSynth` | Base of the map-animation voices: a loudness glide, one one-shot, idle below −60 dB. In `SynthKit.cs` with the shared noise and filters. | no |
| `DropPodSynth`, `LaunchSynth`, `CargoPlaneSynth`, `ShuttleSynth` | The map-animation voices (below). | no |
| `MapSoundScene` | Where the map's drawing code reports what it drew that can be heard (`MapSoundEmitter`), once a frame. | no |
| `AnimationAudioGate` | Pure decision: heard or not, how loud, which emitters get a voice (`AnimationAudioPlan`). `OneShotTracker` picks the one-shots. | no |
| `AnimationVoiceBus` | All the animation voices as one `IAudioVoice`, summed with headroom and a soft limiter. | no |
| `AnimationAudio` | Glue: takes the scene, asks the gate, sets the bus, fires one-shots, calls `AudioManager.Update()`. Created by `PulsarMainWindow` after `ThrusterAudio`. | no |

### Adding a sound later

1. Write a class that implements `IAudioVoice`. Keep SDL out of it so it can be tested headless. If the main thread changes its parameters while the audio thread renders, guard them with a lock, as `ThrusterSynth` does.
2. Pick its bus. `AudioBus.Effects` follows Sound Effects Volume. `AudioBus.Music` follows Music Volume. Both follow Master Volume and Enable Audio. A new kind of slider means a new `AudioBus` value and one line in `AudioMixer.SetVolumes`.
3. `audioManager.Mixer.Add(voice)` once, then drive it from the main thread.
4. `IsActive` must go false once the voice is quiet. That is what lets the device pause. A one-shot (a click, an alert) is active until its last sample.

## When the thruster sound plays

`ThrusterAudioGate.Decide` returns silent unless every one of these holds:

- **Audio on and audible.** Enable Audio is ticked (unticked is mute) and Master × Sound Effects volume > 0.
- **Clock running.** `TimeState.IsRunning`.
- **Slow enough.** `TickLength / TickFrequency` is at most 60 game seconds per real second (`MaxGameSecondsPerRealSecond`). These are the time-control values the client shows, not a measured rate.
- **A focused ship.** If the camera is pinned to an entity, that entity must be a ship (`ShipView`). If the camera is free, the selected entity (`GlobalUIState.PrimaryEntity`) must be a ship in the shown system, with its centre on screen.
- **Burning.** `NewtonMoveView.Burning` or `NewtonSimpleMoveView.Burning`, with `ThrottleFraction` > 0. The map's plumes use the same test.
- **Close enough.** The hull length on screen (`ShipView.HullLengthM`, else twice `MassVolumeView.RadiusMetres`, times pixels per metre) is above 8 px. Loudness is a smoothstep on log(size) from 0 at 8 px to 1 at 64 px (`MapLod.ShipModelMinPx`, where the 3D model and its plumes appear).

When the gate shuts, the synth fades out over about 0.5 s and keeps its last throttle, so the pitch does not sag. Then it reports inactive and `AudioManager.Update` pauses the SDL device. A paused device never calls back, so nothing is synthesized and no CPU is used. With no audio device, `AudioManager.TryOpen` writes one console line, and every call after that does nothing.

## Map animation sounds

The map's animations make sounds when we are zoomed in on them. The drawing code reports each sounding thing it drew to `MapSoundScene.Shared` (a `MapSoundEmitter`: kind, a stable id, where on screen, how big its scene is on screen, whether it is behind a planet, and its state). `AnimationAudio` takes those once a frame.

| Animation | Drawn by | Voice | What we hear |
|---|---|---|---|
| Drop pod coming down to a colony | `PlanetaryTrafficLayer` (`DropPodDescent`) | `DropPodSynth`, one per pod | With air: a plasma rush that rises in pitch and level with the heat, a wind roar, sparse ionized crackle; then a canopy hiss fluttering at about 9 Hz under the chute. Airless: a sharp retro-burn rumble and hiss. On touchdown a muted thump (95 to 40 Hz). |
| Spaceport cargo launch to a ship | `PlanetaryTrafficLayer` (`SpaceportFerryFlight`) | `LaunchSynth`, one per launch | An ignition boom on the pad, then a deep rumble with a 27 Hz thrum, a roar and exhaust crackle. As the air thins the roar dulls (its low-pass falls from 3 kHz to 500 Hz), the crackle goes, and a thin hiss is left; silent after engine cutoff. |
| Cargo planes between colonies on one body | `CargoPlaneIcon` | `CargoPlaneSynth`, all flights in one | A warm turbofan drone: the fan's blade tone (190 Hz) from up to three slightly detuned engines, a jet roar, an airframe hum and a slow Doppler drift. More planes are louder, levelling off. |
| Cargo shuttles at a ship (its own, or a Spaceport's visiting) | `ShipIcon` (`CargoShuttle`), with the 3D model | `ShuttleSynth`, all ships in one | Random bright RCS bursts, more often with more shuttles, over a soft transfer hum. |

### When they play

`AnimationAudioGate` shuts every one of them unless:

- **Audio on and audible**, **clock running**, and **time-warp at most 60 s/s**: the same rules as the thruster. While shut, `MapSoundScene.Listening` is false and the map does not even report.
- **Close enough.** Drop pods, launches and planes fade in on the log of the planet's radius on screen, from silent at 40 px to full at 400 px. Shuttles fade in on the ship's length on screen, 48 px to 160 px (they are drawn from 64 px).
- **On screen.** Off the map (past a tenth of its size beyond an edge) is silent. The middle of the screen is loudest, easing to 0.55 in the corners, so what we look at leads.
- **In view.** A pod or launch behind the planet's disc is silent, as it is not drawn. A pod coasting in vacuum, a pod on the ground, or a launch after cutoff makes no continuous sound and takes no voice.

The camera follow (`TrafficFollowController`, the map's "Follow Drop Pod / Launch / Shuttle" pill) needs nothing of its own here: it watches pods and launches with the planet 1600 px in radius (full loudness) and holds the followed one in the middle of the screen (weight 1), so it is the loudest and takes a slot. If the player zooms in past the planetary hand-over (150,000 px) the sound fades with the drawing, as before. A followed shuttle is heard through its ship's summed shuttle voice, placed at the ship, which stays on screen while its shuttles are drawn.

### Many at once

- The loudest **3 drop pods** and **2 launches** each get a voice slot (`AnimationAudioPlan.MaxPods`, `MaxLaunches`). An emitter keeps its slot from frame to frame, so a louder newcomer does not make it jump. Each slot is turned down by `1 / (1 + 0.3·(n − 1))` for the n heard, and the ones left over thicken the slots (up to 35 % louder, pods a little hotter).
- **Planes** and **shuttles** are summed: one voice each, as loud as the loudest flight or ship, its count weighted by loudness.
- `AnimationVoiceBus` sums the slots, turns the sum down by 0.7 for the thruster beside it, and soft-limits it (straight to 0.6, bending toward 1, never past it). The mixer's hard clamp is never reached by the animation sounds alone.

### One-shots

`OneShotTracker` remembers each emitter's state from the last frame by id. A pod's thump fires when it was seen in the air and is now on the ground (zooming in on pods already down is quiet). A launch's boom fires when it first shows lit on the pad. The one-shot plays on the slot following that emitter, or the first slot, over whatever it is doing, and rings to its end even if the gate shuts.

### Idle

When the gate shuts, every slot glides to 0 over about half a second (`AnimationSynth.GainGlideSeconds` 0.08 s, idle below −60 dB). Once no voice, thruster included, is active, `AudioManager.Update` pauses the SDL device and nothing is synthesized.

### Adding an animation sound

1. In the drawing code, report it: `MapSoundScene.Shared.Report(new MapSoundEmitter(kind, id, x, y, sizePx) { ... })`. Keep the id stable for the same thing across frames. Reporting is free while nobody listens.
2. Add a `MapSoundKind`, and its rules in `AnimationAudioGate`: its zoom fade, its level, and whether it gets slots or is summed.
3. Write a voice from `AnimationSynth`: set its state under `Sync` in a setter, copy it in `TakeTargets`, render it in `Render` (and `RenderShot` for a one-shot). No SDL.
4. Put it on `AnimationVoiceBus` (`Apply` and the voice list).
5. Test it headless as `Pulsar4X.Tests/Audio/AnimationSynthTests.cs` does: quiet until asked, bounded and finite, idle after a fade, different in each phase.

## Sound profiles (for modders)

An engine `ComponentTemplate` may carry a `ThrusterSound` block next to `Name` (see `GameData/basemod/TemplateFiles/engines.json`). Every field is optional. A field left out keeps its default. A template with no block uses all the defaults. A ship sounds like its strongest engine template (exhaust velocity × fuel rate × count). The profile reaches the client as `ThrustView.Sound`.

```json
"ThrusterSound": { "RumbleHz": 30, "RumbleLevel": 0.8, "HissLevel": 0.45, "HissCutoffHz": 3200, "Flicker": 0.04 }
```

| Field | Default | Range | What it does |
|---|---|---|---|
| `RumbleHz` | 38 | 10–200 | Centre of the low rumble at full throttle (noise through a gentle low-pass). |
| `RumbleLevel` | 0.7 | 0–1 | Rumble loudness. |
| `HissLevel` | 0.3 | 0–1 | Broadband exhaust hiss loudness. |
| `HissCutoffHz` | 2200 | 100–12000 | Hiss low-pass at full throttle. Lower is duller, higher is brighter. |
| `ToneHz` | 0 | 0–2000 | A steady tone, such as an electric drive's hum. 0 means none. |
| `ToneLevel` | 0 | 0–1 | Tone loudness. |
| `PitchByThrottle` | 0.3 | 0–1 | Pitch (rumble, cutoff, tone) at throttle t is `1 − PitchByThrottle·(1 − t)` of full. |
| `GainByThrottle` | 0.5 | 0–1 | Loudness at throttle t is `1 − GainByThrottle·(1 − t)`. |
| `Flicker` | 0.08 | 0–1 | Depth of a slow random loudness drift. |
| `FlickerHz` | 5 | 0.1–30 | Rate of that drift. |
| `Crackle` | 0 | 0–1 | Sparse pops. Leave 0 for the smooth vacuum plume look. |
| `Gain` | 1 | 0–2 | Overall loudness of this engine. |

Values out of range are clamped. NaN takes the default. The output is soft-clipped (`tanh`), so no profile can go past full scale.

Basemod profiles: the conventional engine is the default roar. The solid-core NTR is deeper and steadier, with more hiss. The ion drive is a quiet hiss with a 180 Hz hum. The plasma drive sits in between, with a 120 Hz tone.

## Open

- Tune by ear: levels, the 8–64 px fade, the 60 s/s limit, the basemod profiles.
- Tune the animation sounds by ear: each kind's level against the thruster, the 40–400 px planet fade, the slot counts.
- Music Volume has a bus but no voice yet.
- Several ships burning at once are not mixed. Only the focused ship is heard.
- Not yet heard: weapons on the map (beams, kinetic salvos, missiles), debris clouds, a ship's own shuttles landing on a colony at the planet zoom (only the Spaceport's launches are drawn there), and the colony window's drop-pod landing animation (`DropPodLandingAnimation`). Each is one emitter and one voice by the steps above.
- No stereo: the device is mono, so a sound's place on screen sets only its loudness, not its pan.
