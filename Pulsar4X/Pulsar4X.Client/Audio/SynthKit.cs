using System;

namespace Pulsar4X.Client.Audio
{
    /// <summary>Seeded white noise, uniform in −1..1 (xorshift32): the same seed gives the same samples.</summary>
    internal struct WhiteNoise
    {
        uint _state;

        public WhiteNoise(uint seed) => _state = seed == 0 ? 0x9E3779B9 : seed;

        public double Next()
        {
            _state ^= _state << 13;
            _state ^= _state >> 17;
            _state ^= _state << 5;
            return (int)_state / 2147483648.0;
        }
    }

    /// <summary>A one-pole low-pass. <see cref="High"/> gives the matching high-pass (input minus the low-pass).</summary>
    internal struct OnePole
    {
        public double Value;

        /// <summary>The smoothing step for a cutoff of <paramref name="hz"/> at <paramref name="sampleRate"/>.</summary>
        public static double Coefficient(double hz, int sampleRate)
            => 1 - Math.Exp(-2 * Math.PI * Math.Clamp(hz, 1, 0.45 * sampleRate) / sampleRate);

        public double Low(double input, double coefficient) => Value += coefficient * (input - Value);

        public double High(double input, double coefficient) => input - Low(input, coefficient);
    }

    /// <summary>A Chamberlin state-variable filter: low-pass and band-pass of one input, with damping <c>q</c> (2 is very soft).</summary>
    internal struct StateVariable
    {
        public double Low, Band;

        /// <summary>The frequency step for <paramref name="hz"/>, kept below a quarter of the rate so the filter stays stable.</summary>
        public static double Frequency(double hz, int sampleRate)
            => 2 * Math.Sin(Math.PI * Math.Clamp(hz, 1, 0.22 * sampleRate) / sampleRate);

        public void Tick(double input, double f, double q)
        {
            Low += f * Band;
            double high = input - Low - q * Band;
            Band += f * high;
        }
    }

    /// <summary>Small shared sums for the synths.</summary>
    internal static class SynthMath
    {
        /// <summary>Per-sample step of a glide with time constant <paramref name="seconds"/>.</summary>
        public static double GlideStep(double seconds, int sampleRate) => 1 - Math.Exp(-1.0 / (Math.Max(1e-4, seconds) * sampleRate));

        /// <summary>
        /// Uniform white noise has variance 1/3; low-passed at <paramref name="cutoffHz"/> about 2·cutoff/rate of it is left. This
        /// scales that back to unit RMS (as <see cref="ThrusterSynth"/> does).
        /// </summary>
        public static double WhiteToUnit(double cutoffHz, int sampleRate) => 1 / Math.Sqrt(Math.Max(1e-6, 2 * cutoffHz / sampleRate / 3));

        /// <summary>A soft knee: straight up to <paramref name="knee"/>, then bending smoothly toward ±1, never past it.</summary>
        public static double SoftLimit(double x, double knee = 0.6)
        {
            if (!double.IsFinite(x))
                return 0;
            double a = Math.Abs(x);
            if (a <= knee)
                return x;
            double over = (a - knee) / (1 - knee);
            return Math.Sign(x) * (knee + (1 - knee) * Math.Tanh(over));
        }

        public static double Clean(double v) => double.IsFinite(v) ? Math.Clamp(v, 0, 1) : 0;
    }

    /// <summary>
    /// The common part of the map-animation voices (<see cref="DropPodSynth"/>, <see cref="LaunchSynth"/>,
    /// <see cref="CargoPlaneSynth"/>, <see cref="ShuttleSynth"/>): a loudness that glides to its target (so a voice fades in and out
    /// over about half a second and never clicks), a one-shot (touchdown thump, ignition boom) that plays to its end, and the rule
    /// that the voice is quiet, and stops rendering, once both are below −60 dB. The main thread sets targets under the lock; the
    /// audio thread renders. No SDL.
    /// </summary>
    public abstract class AnimationSynth : IAudioVoice
    {
        /// <summary>Time constant of the loudness glide, seconds: fades in and out over about seven of these (~0.55 s).</summary>
        public const double GainGlideSeconds = 0.08;

        /// <summary>−60 dB: below this the voice is silent.</summary>
        public const double SilentGain = 1e-3;

        protected readonly object Sync = new();
        double _targetGain;
        double _gain;
        // One-shot: asked for by the main thread (_shotPending, its loudness), played by the audio thread (_shotTime, _shotGain).
        bool _shotPending, _shotPlaying;
        double _shotRequestGain, _shotGain, _shotTime;

        public AudioBus Bus => AudioBus.Effects;

        /// <summary>How long a one-shot rings, seconds.</summary>
        protected abstract double ShotSeconds { get; }

        public bool IsActive
        {
            get
            {
                lock (Sync)
                    return _targetGain > 0 || _gain > SilentGain || _shotPending || _shotPlaying;
            }
        }

        /// <summary>The loudness glided to so far (0..1), for tests.</summary>
        public double CurrentGain
        {
            get
            {
                lock (Sync)
                    return _gain;
            }
        }

        /// <summary>The loudness to glide to (0..1; 0 fades out). NaN is 0.</summary>
        public void SetGain(double gain)
        {
            gain = SynthMath.Clean(gain);
            lock (Sync)
                _targetGain = gain;
        }

        /// <summary>Plays the one-shot from its start at <paramref name="gain"/> (0..1), over whatever is playing.</summary>
        public void Trigger(double gain)
        {
            gain = SynthMath.Clean(gain);
            if (gain <= 0)
                return;
            lock (Sync)
            {
                _shotPending = true;
                _shotRequestGain = Math.Max(_shotRequestGain, gain);
            }
        }

        public void MixInto(Span<float> buffer, int sampleRate)
        {
            double targetGain;
            bool startShot;
            double shotGain;
            lock (Sync)
            {
                targetGain = _targetGain;
                startShot = _shotPending;
                shotGain = _shotRequestGain;
                _shotPending = false;
                _shotRequestGain = 0;
                TakeTargets();
                if (startShot)
                    _shotPlaying = true;
            }
            if (startShot)
            {
                _shotTime = 0;
                _shotGain = shotGain;
                StartShot();
            }
            bool continuous = targetGain > 0 || _gain > SilentGain;
            if (!continuous && !_shotPlaying)
            {
                lock (Sync)
                    _gain = 0;
                return;
            }

            double step = SynthMath.GlideStep(GainGlideSeconds, sampleRate);
            double dt = 1.0 / sampleRate;
            double gain = _gain;
            bool shot = _shotPlaying;
            double shotEnd = ShotSeconds;
            BeginBuffer(sampleRate);
            for (int i = 0; i < buffer.Length; i++)
            {
                gain += (targetGain - gain) * step;
                double sample = 0;
                if (continuous)
                    sample = Math.Tanh(Render(sampleRate)) * gain;
                if (shot)
                {
                    sample += Math.Tanh(RenderShot(_shotTime, sampleRate)) * _shotGain;
                    _shotTime += dt;
                    if (_shotTime >= shotEnd)
                        shot = false;
                }
                // The sound and a one-shot over it never pass full scale together.
                buffer[i] += (float)SynthMath.SoftLimit(sample, 0.8);
            }
            lock (Sync)
            {
                _gain = continuous ? gain : 0;
                _shotPlaying = shot;
            }
        }

        /// <summary>Copies the main thread's targets for this buffer (called under <see cref="Sync"/>).</summary>
        protected abstract void TakeTargets();

        /// <summary>Works out this buffer's per-sample steps.</summary>
        protected virtual void BeginBuffer(int sampleRate) { }

        /// <summary>One sample of the continuous sound, about −1..1 before a tanh.</summary>
        protected abstract double Render(int sampleRate);

        /// <summary>Resets the one-shot's own state.</summary>
        protected virtual void StartShot() { }

        /// <summary>One sample of the one-shot <paramref name="t"/> seconds in, about −1..1 before a tanh.</summary>
        protected abstract double RenderShot(double t, int sampleRate);
    }
}
