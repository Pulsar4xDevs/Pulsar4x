using System;

namespace Pulsar4X.Client.Audio
{
    /// <summary>
    /// Map animation sounds 1222: the cargo planes flying between colonies on a body (<see cref="Rendering.CargoPlane"/>), all of them
    /// in one voice. No SDL; tested headless.
    /// <para>
    /// A warm turbofan drone: the fan's blade tone (about 190 Hz, with its second and third harmonics) from up to three slightly
    /// detuned engines, one more for each plane in the air (<see cref="SetPlanes"/>), so a busy sky beats and thickens; a soft jet
    /// roar (noise low-passed at 800 Hz), an airframe hum an octave down, and a low rumble. A slow drift of the pitch (about
    /// ±1.5 %) is the planes' Doppler as they come and go. More planes are louder, levelling off.
    /// </para>
    /// </summary>
    public sealed class CargoPlaneSynth : AnimationSynth
    {
        /// <summary>The fan's blade tone, Hz.</summary>
        public const double FanHz = 190;

        /// <summary>Time constant of the plane count glide, seconds.</summary>
        public const double CountGlideSeconds = 0.5;

        double _nextPlanes, _targetPlanes, _planes;
        WhiteNoise _noise;
        OnePole _jet;
        StateVariable _rumble;
        readonly double[] _fanPhase = new double[3];
        double _humPhase, _driftA, _driftB;
        double _glide, _jetCut, _rumbleF;

        public CargoPlaneSynth(uint seed = 0xA1E7A1E) => _noise = new WhiteNoise(seed);

        protected override double ShotSeconds => 0.01;

        /// <summary>How many planes are heard (a weighted count; 0 and NaN are none).</summary>
        public void SetPlanes(double planes)
        {
            planes = double.IsFinite(planes) ? Math.Clamp(planes, 0, 64) : 0;
            lock (Sync)
                _nextPlanes = planes;
        }

        /// <summary>Loudness by how many planes are up: 1 − e^(−n/1.5), 0.49 for one, 0.86 for three.</summary>
        public static double CountLevel(double planes) => planes > 0 ? 1 - Math.Exp(-planes / 1.5) : 0;

        protected override void TakeTargets() => _targetPlanes = _nextPlanes;

        protected override void BeginBuffer(int sampleRate)
        {
            _glide = SynthMath.GlideStep(CountGlideSeconds, sampleRate);
            _jetCut = OnePole.Coefficient(800, sampleRate);
            _rumbleF = StateVariable.Frequency(75, sampleRate);
        }

        protected override double Render(int sampleRate)
        {
            _planes += (_targetPlanes - _planes) * _glide;
            double planes = _planes;
            double level = CountLevel(planes);
            if (level < 1e-4)
                return 0;

            _driftA += 0.06 / sampleRate;
            _driftB += 0.17 / sampleRate;
            if (_driftA >= 1)
                _driftA -= 1;
            if (_driftB >= 1)
                _driftB -= 1;
            double doppler = 1 + 0.012 * Math.Sin(2 * Math.PI * _driftA) + 0.006 * Math.Sin(2 * Math.PI * _driftB + 1);

            double fan = 0;
            for (int k = 0; k < _fanPhase.Length; k++)
            {
                double share = Math.Clamp(planes - k, 0, 1);
                double hz = FanHz * doppler * (1 + 0.004 * (k - 1));
                _fanPhase[k] += hz / sampleRate;
                if (_fanPhase[k] >= 1)
                    _fanPhase[k] -= 1;
                double p = 2 * Math.PI * _fanPhase[k];
                if (share > 0)
                    fan += share * (Math.Sin(p) + 0.3 * Math.Sin(2 * p) + 0.15 * Math.Sin(3 * p));
            }
            fan /= Math.Max(1, Math.Min(planes, _fanPhase.Length));

            _humPhase += 0.5 * FanHz * doppler / sampleRate;
            if (_humPhase >= 1)
                _humPhase -= 1;
            double hum = Math.Sin(2 * Math.PI * _humPhase);

            double jet = _jet.Low(_noise.Next(), _jetCut) * SynthMath.WhiteToUnit(800, sampleRate);
            _rumble.Tick(_noise.Next(), _rumbleF, 1.3);
            double rumble = _rumble.Low * SynthMath.WhiteToUnit(75, sampleRate);

            return level * (0.16 * fan + 0.08 * hum + 0.2 * jet + 0.22 * rumble);
        }

        protected override double RenderShot(double t, int sampleRate) => 0;
    }
}
