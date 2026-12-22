using System;
using System.Collections.Generic;

namespace Pulsar4X.Client.Audio
{
    /// <summary>
    /// Sums the active voices into one mono buffer, each bus turned by its volume (master × bus, 0 when audio is off), and
    /// clamps the result. A volume change ramps across one buffer, so a slider never clicks. No SDL here: the
    /// <see cref="AudioManager"/> feeds this to the device, and tests call <see cref="Mix"/> directly.
    /// Thread-safe: the main thread adds voices and sets volumes, the audio thread mixes.
    /// </summary>
    public sealed class AudioMixer
    {
        /// <summary>Samples per second of the mix (mono, 32-bit float).</summary>
        public const int SampleRate = 48000;

        static readonly int BusCount = Enum.GetValues<AudioBus>().Length;

        readonly object _sync = new();
        readonly List<IAudioVoice> _voices = new();
        readonly float[] _busTarget = new float[BusCount];
        readonly float[] _busGain = new float[BusCount];
        float[] _busBuffer = Array.Empty<float>();

        public void Add(IAudioVoice voice)
        {
            lock (_sync)
                _voices.Add(voice);
        }

        /// <summary>Sets the bus volumes from the settings: Effects = master × effects, Music = master × music, both 0 when
        /// <paramref name="enabled"/> is false. Values are clamped to 0..1.</summary>
        public void SetVolumes(bool enabled, float master, float effects, float music)
        {
            float m = enabled ? Clamp01(master) : 0;
            lock (_sync)
            {
                _busTarget[(int)AudioBus.Effects] = m * Clamp01(effects);
                _busTarget[(int)AudioBus.Music] = m * Clamp01(music);
            }
        }

        /// <summary>The volume a bus is heading to (master × bus, 0 when audio is off).</summary>
        public float BusVolume(AudioBus bus)
        {
            lock (_sync)
                return _busTarget[(int)bus];
        }

        /// <summary>True when any voice has something to play on a bus that can be heard: the device should run. A voice on
        /// a silent bus is not mixed, so it does not count.</summary>
        public bool AnyActive
        {
            get
            {
                lock (_sync)
                {
                    foreach (var voice in _voices)
                    {
                        int b = (int)voice.Bus;
                        if ((_busTarget[b] > 0 || _busGain[b] > 0) && voice.IsActive)
                            return true;
                    }
                    return false;
                }
            }
        }

        /// <summary>Fills <paramref name="output"/> with the next mono samples, each in −1..1.</summary>
        public void Mix(Span<float> output)
        {
            output.Clear();
            lock (_sync)
            {
                if (_busBuffer.Length < output.Length)
                    _busBuffer = new float[output.Length];
                var bus = _busBuffer.AsSpan(0, output.Length);
                for (int b = 0; b < BusCount; b++)
                {
                    float from = _busGain[b], to = _busTarget[b];
                    _busGain[b] = to;
                    if (from <= 0 && to <= 0)
                        continue;
                    bus.Clear();
                    bool any = false;
                    foreach (var voice in _voices)
                        if ((int)voice.Bus == b && voice.IsActive)
                        {
                            voice.MixInto(bus, SampleRate);
                            any = true;
                        }
                    if (!any)
                        continue;
                    float step = (to - from) / output.Length;
                    for (int i = 0; i < output.Length; i++)
                        output[i] += bus[i] * (from + step * (i + 1));
                }
            }
            for (int i = 0; i < output.Length; i++)
                output[i] = Math.Clamp(output[i], -1f, 1f);
        }

        static float Clamp01(float v) => float.IsFinite(v) ? Math.Clamp(v, 0f, 1f) : 0f;
    }
}
