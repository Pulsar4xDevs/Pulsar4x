using System;

namespace Pulsar4X.Client.Audio
{
    /// <summary>
    /// Map animation sounds 1222: the cargo shuttles a ship has out (its own from its bays, or a Spaceport's visiting it;
    /// <see cref="Rendering.CargoShuttle"/>), all of them in one voice. No SDL; tested headless.
    /// <para>
    /// A crisp RCS purr: short bursts of bright noise (a band-pass round 2.8 kHz, 30 to 110 ms each, a sharp attack and a quick
    /// decay) fired at random, more often the more shuttles are out (<see cref="SetShuttles"/>: about 2 + 2.5 a second per shuttle,
    /// at most 20); under them a soft transfer hum (low-passed noise and a quiet 140 Hz pump whine).
    /// </para>
    /// </summary>
    public sealed class ShuttleSynth : AnimationSynth
    {
        /// <summary>Most RCS bursts a second.</summary>
        public const double MaxBurstsPerSecond = 20;

        double _nextShuttles, _targetShuttles, _shuttles;
        WhiteNoise _noise;
        StateVariable _jet;
        OnePole _hum;
        double _burst, _burstDecay, _burstLevel, _pumpPhase;
        double _glide, _jetF, _humCut;

        public ShuttleSynth(uint seed = 0x5407713) => _noise = new WhiteNoise(seed);

        protected override double ShotSeconds => 0.01;

        /// <summary>How many shuttles are heard (a weighted count; 0 and NaN are none).</summary>
        public void SetShuttles(double shuttles)
        {
            shuttles = double.IsFinite(shuttles) ? Math.Clamp(shuttles, 0, 64) : 0;
            lock (Sync)
                _nextShuttles = shuttles;
        }

        /// <summary>RCS bursts a second for <paramref name="shuttles"/> out.</summary>
        public static double BurstsPerSecond(double shuttles) => shuttles > 0 ? Math.Min(MaxBurstsPerSecond, 2 + 2.5 * shuttles) : 0;

        protected override void TakeTargets() => _targetShuttles = _nextShuttles;

        protected override void BeginBuffer(int sampleRate)
        {
            _glide = SynthMath.GlideStep(0.3, sampleRate);
            _jetF = StateVariable.Frequency(2800, sampleRate);
            _humCut = OnePole.Coefficient(110, sampleRate);
        }

        protected override double Render(int sampleRate)
        {
            _shuttles += (_targetShuttles - _shuttles) * _glide;
            double shuttles = _shuttles;
            double level = CargoPlaneSynth.CountLevel(shuttles);
            if (level < 1e-4)
                return 0;

            // A new burst: a random length, a random strength.
            if (Math.Abs(_noise.Next()) < BurstsPerSecond(shuttles) / sampleRate)
            {
                double seconds = 0.03 + 0.08 * Math.Abs(_noise.Next());
                _burstDecay = Math.Exp(-3.0 / (seconds * sampleRate));
                _burst = 1;
                _burstLevel = 0.6 + 0.4 * Math.Abs(_noise.Next());
            }
            _burst *= _burstDecay;
            _jet.Tick(_noise.Next(), _jetF, 0.9);
            double rcs = _jet.Band * SynthMath.WhiteToUnit(2800, sampleRate) * _burst * _burstLevel;

            double hum = _hum.Low(_noise.Next(), _humCut) * SynthMath.WhiteToUnit(110, sampleRate);
            _pumpPhase += 140.0 / sampleRate;
            if (_pumpPhase >= 1)
                _pumpPhase -= 1;
            double pump = Math.Sin(2 * Math.PI * _pumpPhase);

            return level * (0.3 * rcs + 0.14 * hum + 0.03 * pump);
        }

        protected override double RenderShot(double t, int sampleRate) => 0;
    }
}
