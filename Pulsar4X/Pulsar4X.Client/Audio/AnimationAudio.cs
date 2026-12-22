using System;
using System.Collections.Generic;

namespace Pulsar4X.Client.Audio
{
    /// <summary>
    /// Map animation sounds 1222: each frame reads the settings, the clock and the map's size into <see cref="AnimationAudioInputs"/>,
    /// takes what the map drew that can be heard (<see cref="MapSoundScene"/>), lets <see cref="AnimationAudioGate"/> plan the voices
    /// and <see cref="OneShotTracker"/> pick the one-shots, and sets the <see cref="AnimationVoiceBus"/>'s targets. While the gate is
    /// shut the map is told not to report (<see cref="MapSoundScene.Listening"/>), every voice fades out, and once all are quiet
    /// <see cref="AudioManager.Update"/> pauses the device. Created by <c>PulsarMainWindow</c> after <see cref="ThrusterAudio"/>.
    /// </summary>
    internal sealed class AnimationAudio
    {
        readonly AudioManager _audio;
        readonly AnimationVoiceBus _bus = new();
        readonly AnimationAudioPlan _plan = new();
        readonly OneShotTracker _shots = new();
        readonly List<MapSoundEmitter> _fired = new();

        internal AnimationAudio(AudioManager audio)
        {
            _audio = audio;
            audio.Mixer.Add(_bus);
        }

        /// <summary>Call once a frame, after <see cref="ThrusterAudio.Update"/> (which sets the volumes).</summary>
        internal void Update(GlobalUIState state)
        {
            var inputs = Inputs(state);
            var scene = MapSoundScene.Shared;
            bool open = _audio.IsOpen && AnimationAudioGate.Open(inputs);
            // What the map reported last frame (nothing while it was told not to).
            var emitters = scene.Take();
            scene.Listening = open;
            if (open)
                AnimationAudioGate.Plan(inputs, emitters, _plan);
            else
                _plan.Silence();
            _bus.Apply(_plan);

            _fired.Clear();
            _shots.Update(open ? emitters : Array.Empty<MapSoundEmitter>(), _fired);
            foreach (var e in _fired)
            {
                double loud = AnimationAudioGate.Loudness(e, inputs);
                if (loud <= 0)
                    continue;
                if (e.Kind == MapSoundKind.DropPod)
                    PodFor(e.Id).Trigger(loud * AnimationAudioGate.PodLevel);
                else
                    LaunchFor(e.Id).Trigger(loud * AnimationAudioGate.LaunchLevel);
            }
            _audio.Update();
        }

        // The slot voice following an emitter, else the first: a one-shot plays over whatever that voice is doing.
        DropPodSynth PodFor(long id)
        {
            for (int i = 0; i < _plan.Pods.Length; i++)
                if (_plan.Pods[i].Id == id)
                    return _bus.Pods[i];
            return _bus.Pods[0];
        }

        LaunchSynth LaunchFor(long id)
        {
            for (int i = 0; i < _plan.Launches.Length; i++)
                if (_plan.Launches[i].Id == id)
                    return _bus.Launches[i];
            return _bus.Launches[0];
        }

        static AnimationAudioInputs Inputs(GlobalUIState state)
        {
            var settings = state.GameSettings;
            var time = state.GameClient?.Galaxy.Time;
            double rate = time != null && time.TickFrequency > TimeSpan.Zero
                ? time.TickLength.TotalSeconds / time.TickFrequency.TotalSeconds
                : double.PositiveInfinity;
            var view = state.Camera.ViewPortSize;
            return new AnimationAudioInputs(settings.AudioEnabled, settings.MasterVolume, settings.SoundEffectsVolume,
                time?.IsRunning ?? false, rate, view.X, view.Y);
        }
    }
}
