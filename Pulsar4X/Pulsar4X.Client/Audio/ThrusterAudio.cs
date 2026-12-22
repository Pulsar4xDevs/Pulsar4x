using System;
using Pulsar4X.Api;
using Pulsar4X.Orbital;

namespace Pulsar4X.Client.Audio
{
    /// <summary>
    /// The main-thruster sound of the focused ship: each frame reads the settings, the clock, the focused ship and the
    /// camera into <see cref="ThrusterAudioInputs"/>, lets <see cref="ThrusterAudioGate"/> decide, and sets the
    /// <see cref="ThrusterSynth"/>'s target. The focused ship is the one the camera is pinned to, or, with the camera free,
    /// the selected entity (<see cref="GlobalUIState.PrimaryEntity"/>) when it is a ship on screen.
    /// </summary>
    internal sealed class ThrusterAudio
    {
        readonly AudioManager _audio;
        readonly ThrusterSynth _synth = new(ThrusterSoundProfile.Default);
        ThrusterSoundProfile _profile = ThrusterSoundProfile.Default;
        double _lastThrottle;
        SnapshotPosition? _position;
        int _positionId = -1;
        string? _positionSystem;

        internal ThrusterAudio(AudioManager audio)
        {
            _audio = audio;
            audio.Mixer.Add(_synth);
        }

        /// <summary>Call once a frame.</summary>
        internal void Update(GlobalUIState state)
        {
            var settings = state.GameSettings;
            _audio.Mixer.SetVolumes(settings.AudioEnabled, settings.MasterVolume, settings.SoundEffectsVolume, settings.MusicVolume);
            var decision = _audio.IsOpen ? ThrusterAudioGate.Decide(Inputs(state)) : ThrusterAudioDecision.Silent;
            // Fading out keeps the last throttle, so the pitch does not sag as the sound goes.
            if (decision.Synthesize)
                _lastThrottle = decision.Throttle;
            _synth.SetTarget(_lastThrottle, decision.Gain);
            _audio.Update();
        }

        ThrusterAudioInputs Inputs(GlobalUIState state)
        {
            var settings = state.GameSettings;
            var time = state.GameClient?.Galaxy.Time;
            double rate = time != null && time.TickFrequency > TimeSpan.Zero
                ? time.TickLength.TotalSeconds / time.TickFrequency.TotalSeconds
                : double.PositiveInfinity;
            var inputs = new ThrusterAudioInputs(settings.AudioEnabled, settings.MasterVolume, settings.SoundEffectsVolume,
                time?.IsRunning ?? false, rate, false, false, 0, 0);
            // Nothing below matters when the gate is already shut.
            if (!ThrusterAudioGate.Decide(inputs with { HasFocusedShip = true, Burning = true, Throttle = 1, ShipSizePx = double.MaxValue }).Synthesize)
                return inputs;

            var ship = FocusedShip(state);
            if (ship == null)
                return inputs;
            double throttle = ship.GetView<NewtonMoveView>() is { Burning: true } burn ? burn.ThrottleFraction
                : ship.GetView<NewtonSimpleMoveView>() is { Burning: true } simpleBurn ? simpleBurn.ThrottleFraction : 0;
            var sound = ship.GetView<ThrustView>()?.Sound ?? ThrusterSoundProfile.Default;
            if (!ReferenceEquals(sound, _profile))
            {
                _profile = sound;
                _synth.SetProfile(sound);
            }
            double lengthM = ship.GetView<ShipView>()?.HullLengthM ?? 0;
            if (!(lengthM > 0))
                lengthM = 2 * (ship.GetView<MassVolumeView>()?.RadiusMetres ?? 0);
            double sizePx = Distance.MToAU(lengthM) * state.Camera.ZoomLevel;
            return inputs with { HasFocusedShip = true, Burning = throttle > 0, Throttle = throttle, ShipSizePx = sizePx };
        }

        EntitySnapshot? FocusedShip(GlobalUIState state)
        {
            string systemId = state.SelectedStarSystemId;
            var system = state.GameClient?.Galaxy.GetSystem(systemId);
            if (system == null)
                return null;
            var camera = state.Camera;
            bool pinned = camera.IsPinnedToEntity;
            int id = pinned ? camera.PinnedEntityGuid
                : state.PrimaryEntity is { } primary && primary.StarSystemId == systemId ? primary.Id : -1;
            var entity = id < 0 ? null : system.GetEntity(id);
            if (entity == null || !entity.HasView<ShipView>())
                return null;
            if (pinned)
                return entity;

            // A free camera: the selected ship counts only while it is on screen.
            if (_position == null || _positionId != id || _positionSystem != systemId)
            {
                _position = new SnapshotPosition(state, systemId, id);
                _positionId = id;
                _positionSystem = systemId;
            }
            var screen = camera.ViewCoordinateV2_m(_position.AbsolutePosition);
            var view = camera.ViewPortSize;
            return screen.X >= 0 && screen.X <= view.X && screen.Y >= 0 && screen.Y <= view.Y ? entity : null;
        }
    }
}
