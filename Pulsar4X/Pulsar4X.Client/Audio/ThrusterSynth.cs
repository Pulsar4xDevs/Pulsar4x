using System;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Audio
{
    /// <summary>
    /// The main-thruster roar, made from noise: a deep rumble (white noise through a low, gentle state-variable low-pass at
    /// <see cref="ThrusterSoundProfile.RumbleHz"/>), a broadband hiss (white noise through a one-pole low-pass at
    /// <see cref="ThrusterSoundProfile.HissCutoffHz"/>), an optional steady tone (an electric drive's hum), a slow random
    /// loudness flicker, and optional sparse crackle; all shaped by the <see cref="ThrusterSoundProfile"/> and the throttle,
    /// then soft-clipped so a sample never leaves −1..1. No SDL here: it is tested headless.
    /// <para>The main thread sets what it should sound like (<see cref="SetProfile"/>, <see cref="SetTarget"/>); the audio
    /// thread renders (<see cref="MixInto"/>). Loudness and throttle glide to their targets, so a burn starting or stopping,
    /// or a zoom, never clicks. The noise is seeded, so the same seed and inputs give the same samples.</para>
    /// </summary>
    public sealed class ThrusterSynth : IAudioVoice
    {
        /// <summary>Time constant of the loudness glide, seconds: a burn fades in and out over about three of these.</summary>
        public const double GainGlideSeconds = 0.08;

        /// <summary>Time constant of the throttle glide, seconds.</summary>
        public const double ThrottleGlideSeconds = 0.25;

        // Below this (−60 dB) the voice is silent: it stops rendering and reports itself inactive. A fade-out gets here in
        // about 7 × GainGlideSeconds.
        const double SilentGain = 1e-3;

        readonly object _sync = new();

        // Set by the main thread, read by the audio thread under _sync.
        Profile _nextProfile;
        double _targetGain, _targetThrottle;

        // Audio-thread state.
        Profile _profile;
        double _gain, _throttle;
        uint _noise;
        double _rumbleLow, _rumbleBand, _hiss, _tonePhase;
        double _flickerHeld, _flickerSmooth, _flickerClock;
        double _crackle;

        public ThrusterSynth(ThrusterSoundProfile profile, uint seed = 0x9E3779B9)
        {
            _profile = _nextProfile = Profile.From(profile);
            _noise = seed == 0 ? 0x9E3779B9 : seed;
        }

        public AudioBus Bus => AudioBus.Effects;

        public bool IsActive
        {
            get
            {
                lock (_sync)
                    return _targetGain > 0 || _gain > SilentGain;
            }
        }

        /// <summary>The loudness the voice has glided to so far (0 to 1), for tests.</summary>
        public double CurrentGain
        {
            get
            {
                lock (_sync)
                    return _gain;
            }
        }

        /// <summary>Use this engine's sound from the next buffer on. Out-of-range or NaN fields are clamped or defaulted.</summary>
        public void SetProfile(ThrusterSoundProfile profile)
        {
            var p = Profile.From(profile);
            lock (_sync)
                _nextProfile = p;
        }

        /// <summary>
        /// What to glide to: <paramref name="throttle"/> the share of full thrust (0 to 1), <paramref name="gain"/> the voice's
        /// loudness (0 to 1; 0 fades out and then goes quiet). NaN is read as 0.
        /// </summary>
        public void SetTarget(double throttle, double gain)
        {
            throttle = double.IsFinite(throttle) ? Math.Clamp(throttle, 0, 1) : 0;
            gain = double.IsFinite(gain) ? Math.Clamp(gain, 0, 1) : 0;
            lock (_sync)
            {
                _targetThrottle = throttle;
                _targetGain = gain;
            }
        }

        public void MixInto(Span<float> buffer, int sampleRate)
        {
            double targetGain, targetThrottle;
            lock (_sync)
            {
                _profile = _nextProfile;
                targetGain = _targetGain;
                targetThrottle = _targetThrottle;
            }
            if (targetGain <= 0 && _gain <= SilentGain)
            {
                lock (_sync)
                    _gain = 0;
                return;
            }

            var p = _profile;
            double gainStep = 1 - Math.Exp(-1.0 / (GainGlideSeconds * sampleRate));
            double throttleStep = 1 - Math.Exp(-1.0 / (ThrottleGlideSeconds * sampleRate));
            double flickerSmoothStep = 1 - Math.Exp(-2 * Math.PI * p.FlickerHz / sampleRate);
            double crackleChance = p.Crackle * 30.0 / sampleRate; // up to about 30 pops a second
            double crackleDecay = Math.Exp(-1.0 / (0.003 * sampleRate));
            double nyquistCap = 0.45 * sampleRate;
            double gain = _gain, throttle = _throttle;

            for (int i = 0; i < buffer.Length; i++)
            {
                gain += (targetGain - gain) * gainStep;
                throttle += (targetThrottle - throttle) * throttleStep;
                double pitch = 1 - p.PitchByThrottle * (1 - throttle);
                double level = 1 - p.GainByThrottle * (1 - throttle);

                // Rumble: white noise through a gentle (Q about 0.8) state-variable low-pass, scaled to about unit RMS.
                double rumbleHz = Math.Min(p.RumbleHz * pitch, nyquistCap);
                double f = 2 * Math.Sin(Math.PI * rumbleHz / sampleRate);
                double white = Noise();
                _rumbleLow += f * _rumbleBand;
                double high = white - _rumbleLow - 1.25 * _rumbleBand;
                _rumbleBand += f * high;
                double rumble = _rumbleLow * WhiteToUnit(rumbleHz, sampleRate);

                // Hiss: white noise through a one-pole low-pass, scaled to about unit RMS.
                double hissHz = Math.Min(p.HissCutoffHz * pitch, nyquistCap);
                double a = 1 - Math.Exp(-2 * Math.PI * hissHz / sampleRate);
                _hiss += a * (Noise() - _hiss);
                double hiss = _hiss * WhiteToUnit(hissHz, sampleRate);

                double tone = 0;
                if (p.ToneLevel > 0 && p.ToneHz > 0)
                {
                    _tonePhase += Math.Min(p.ToneHz * pitch, nyquistCap) / sampleRate;
                    if (_tonePhase >= 1)
                        _tonePhase -= 1;
                    tone = Math.Sin(2 * Math.PI * _tonePhase);
                }

                // Flicker: a random level held for 1/FlickerHz and smoothed, so the loudness drifts, never steps.
                _flickerClock += p.FlickerHz / sampleRate;
                if (_flickerClock >= 1)
                {
                    _flickerClock -= 1;
                    _flickerHeld = Noise();
                }
                _flickerSmooth += (_flickerHeld - _flickerSmooth) * flickerSmoothStep;
                double flicker = 1 - p.Flicker * 0.5 * (1 + _flickerSmooth);

                double crackle = 0;
                if (crackleChance > 0)
                {
                    _crackle *= crackleDecay;
                    if (Math.Abs(Noise()) < crackleChance)
                        _crackle = Noise() >= 0 ? 1 : -1;
                    crackle = _crackle * p.Crackle;
                }

                double mix = 0.3 * (p.RumbleLevel * rumble + p.HissLevel * hiss) + 0.25 * p.ToneLevel * tone + 0.5 * crackle;
                double sample = Math.Tanh(mix * flicker * level * p.Gain) * gain;
                buffer[i] += (float)sample;
            }

            _throttle = throttle;
            lock (_sync)
                _gain = gain;
        }

        // Uniform white noise in −1..1 (xorshift32).
        double Noise()
        {
            _noise ^= _noise << 13;
            _noise ^= _noise >> 17;
            _noise ^= _noise << 5;
            return (int)_noise / 2147483648.0;
        }

        // Uniform white noise has variance 1/3; low-passed at cutoffHz about 2·cutoffHz/sampleRate of it is left.
        // This scales that back to unit RMS.
        static double WhiteToUnit(double cutoffHz, int sampleRate)
            => 1 / Math.Sqrt(Math.Max(1e-6, 2 * cutoffHz / sampleRate / 3));

        /// <summary>A profile with every field clamped to a safe range (NaN and infinities take the default).</summary>
        readonly record struct Profile(double RumbleHz, double RumbleLevel, double HissLevel, double HissCutoffHz,
            double ToneHz, double ToneLevel, double PitchByThrottle, double GainByThrottle, double Flicker, double FlickerHz,
            double Crackle, double Gain)
        {
            public static Profile From(ThrusterSoundProfile? s)
            {
                var d = ThrusterSoundProfile.Default;
                s ??= d;
                return new Profile(
                    Clamp(s.RumbleHz, 10, 200, d.RumbleHz),
                    Clamp(s.RumbleLevel, 0, 1, d.RumbleLevel),
                    Clamp(s.HissLevel, 0, 1, d.HissLevel),
                    Clamp(s.HissCutoffHz, 100, 12000, d.HissCutoffHz),
                    Clamp(s.ToneHz, 0, 2000, d.ToneHz),
                    Clamp(s.ToneLevel, 0, 1, d.ToneLevel),
                    Clamp(s.PitchByThrottle, 0, 1, d.PitchByThrottle),
                    Clamp(s.GainByThrottle, 0, 1, d.GainByThrottle),
                    Clamp(s.Flicker, 0, 1, d.Flicker),
                    Clamp(s.FlickerHz, 0.1, 30, d.FlickerHz),
                    Clamp(s.Crackle, 0, 1, d.Crackle),
                    Clamp(s.Gain, 0, 2, d.Gain));
            }

            static double Clamp(double v, double min, double max, double fallback)
                => double.IsFinite(v) ? Math.Clamp(v, min, max) : fallback;
        }
    }
}
