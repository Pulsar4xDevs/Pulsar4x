# Audio

Status: v1 built 2026-12-22 (main-thruster sound only). Not yet heard by a person on real speakers; tuning is open.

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
- Music Volume has a bus but no voice yet.
- Several ships burning at once are not mixed. Only the focused ship is heard.
