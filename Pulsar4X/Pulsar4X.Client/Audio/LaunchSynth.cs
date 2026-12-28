using System;

namespace Pulsar4X.Client.Audio
{
    /// <summary>
    /// Map animation sounds 1222: one Spaceport cargo launch climbing to orbit (<see cref="Rendering.SpaceportFerryFlight"/>), made from noise
    /// and one low sine. No SDL; tested headless. Follows the launch's <b>thrust</b> and the <b>air</b> round it
    /// (<see cref="SetState"/>):
    /// <list type="bullet">
    /// <item>A deep rumble (low-passed noise at 40 to 65 Hz) with a 27 Hz sub-thrum under it while the air carries it.</item>
    /// <item>A roar whose low-pass falls from about 3 kHz on the pad to 500 Hz in vacuum, so the sound thins and dulls as it climbs.</item>
    /// <item>Crackle: the ragged pops of a big rocket's exhaust in air, up to about 120 a second, gone in vacuum.</item>
    /// <item>In vacuum (or on an airless world) only a thin high hiss and the rumble are left.</item>
    /// <item>The one-shot (<see cref="AnimationSynth.Trigger"/>) is the ignition: a punchy boom (a sine falling from 70 to 28 Hz) and
    /// a burst of low noise.</item>
    /// </list>
    /// </summary>
    public sealed class LaunchSynth : AnimationSynth
    {
        /// <summary>Time constant of the thrust and air glides, seconds.</summary>
        public const double StateGlideSeconds = 0.15;

        double _nextThrust, _nextAir, _targetThrust, _targetAir;
        double _thrust, _air;
        WhiteNoise _noise;
        StateVariable _rumble;
        OnePole _roar, _crackleHigh, _vacuumHigh, _thrumWander, _boomNoise;
        double _crackle, _thrumPhase, _boomPhase;
        double _glide, _crackleDecay, _crackleCut, _vacuumCut, _wanderCut, _boomCut;

        public LaunchSynth(uint seed = 0x1A0C4ED) => _noise = new WhiteNoise(seed);

        protected override double ShotSeconds => 1.6;

        /// <summary>The launch now (0..1 each, NaN read as 0): <paramref name="thrust"/> its engines, <paramref name="air"/> how thick
        /// the air round it is (0 in vacuum).</summary>
        public void SetState(double thrust, double air)
        {
            thrust = SynthMath.Clean(thrust);
            air = SynthMath.Clean(air);
            lock (Sync)
            {
                _nextThrust = thrust;
                _nextAir = air;
            }
        }

        protected override void TakeTargets()
        {
            _targetThrust = _nextThrust;
            _targetAir = _nextAir;
        }

        protected override void BeginBuffer(int sampleRate)
        {
            _glide = SynthMath.GlideStep(StateGlideSeconds, sampleRate);
            _crackleDecay = Math.Exp(-1.0 / (0.001 * sampleRate));
            _crackleCut = OnePole.Coefficient(1200, sampleRate);
            _vacuumCut = OnePole.Coefficient(3000, sampleRate);
            _wanderCut = OnePole.Coefficient(3, sampleRate);
            _boomCut = OnePole.Coefficient(500, sampleRate);
        }

        protected override double Render(int sampleRate)
        {
            _thrust += (_targetThrust - _thrust) * _glide;
            _air += (_targetAir - _air) * _glide;
            double thrust = _thrust, air = _air;
            if (thrust < 1e-4)
                return 0;
            double white = _noise.Next();

            double rumbleHz = 40 + 25 * air;
            _rumble.Tick(white, StateVariable.Frequency(rumbleHz, sampleRate), 1.2);
            double rumble = _rumble.Low * SynthMath.WhiteToUnit(rumbleHz, sampleRate);

            _thrumPhase += 27.0 / sampleRate;
            if (_thrumPhase >= 1)
                _thrumPhase -= 1;
            double wander = _thrumWander.Low(_noise.Next(), _wanderCut) * SynthMath.WhiteToUnit(3, sampleRate);
            double thrum = Math.Sin(2 * Math.PI * _thrumPhase) * (0.6 + 0.4 * Math.Tanh(wander));

            double roarHz = 500 + 2500 * air;
            double roar = _roar.Low(_noise.Next(), OnePole.Coefficient(roarHz, sampleRate)) * SynthMath.WhiteToUnit(roarHz, sampleRate);

            double crackle = 0;
            if (air > 1e-3)
            {
                _crackle *= _crackleDecay;
                if (Math.Abs(_noise.Next()) < thrust * air * 120.0 / sampleRate)
                    _crackle = (_noise.Next() >= 0 ? 1 : -1) * (0.7 + 0.8 * Math.Abs(_noise.Next()));
                crackle = _crackleHigh.High(_crackle, _crackleCut);
            }

            double vacuum = _vacuumHigh.High(_noise.Next(), _vacuumCut) * 1.6;

            return thrust * (0.38 * (0.4 + 0.6 * air) * rumble
                + 0.3 * air * thrum
                + 0.22 * (0.25 + 0.75 * air) * roar
                + 1.0 * Math.Pow(air, 0.7) * crackle
                + 0.07 * (1 - air) * vacuum);
        }

        protected override void StartShot() => _boomPhase = 0;

        protected override double RenderShot(double t, int sampleRate)
        {
            double f = 28 + 42 * Math.Exp(-t / 0.12);
            _boomPhase += f / sampleRate;
            if (_boomPhase >= 1)
                _boomPhase -= 1;
            double boom = Math.Sin(2 * Math.PI * _boomPhase) * Math.Exp(-t / 0.45) * Math.Min(1, t / 0.004);
            double burst = _boomNoise.Low(_noise.Next(), _boomCut) * SynthMath.WhiteToUnit(500, sampleRate) * Math.Exp(-t / 0.12);
            return 1.1 * boom + 0.4 * burst;
        }
    }
}
