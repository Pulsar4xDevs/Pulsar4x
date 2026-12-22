using System;

namespace Pulsar4X.Client.Audio
{
    /// <summary>
    /// Map animation sounds 1222: one drop pod coming down (<see cref="Rendering.DropPodDescent"/>), made from noise. No SDL; tested
    /// headless. Each part follows one of the pod's effects (<see cref="SetState"/>), gliding so a phase change never clicks:
    /// <list type="bullet">
    /// <item><b>Heat</b> (reentry): a plasma rush (noise through a band-pass that rises from 300 Hz to 1.8 kHz with the heat), a wind
    /// roar under it (low-passed noise), and sparse ionized crackle (sharp pops, up to about 90 a second at peak heating).</item>
    /// <item><b>Chute</b>: a bright canopy hiss (high-passed noise) fluttering at about 9 Hz, the roar dying to a breeze.</item>
    /// <item><b>Retro</b> (airless braking): a sharp rocket burst, a deep rumble and a mid hiss with a fast flicker.</item>
    /// <item>The one-shot (<see cref="AnimationSynth.Trigger"/>) is the touchdown: a muted thump, a sine falling from 95 to 40 Hz with
    /// a short low thud of noise.</item>
    /// </list>
    /// </summary>
    public sealed class DropPodSynth : AnimationSynth
    {
        /// <summary>Time constant of the effect glides, seconds.</summary>
        public const double StateGlideSeconds = 0.06;

        double _nextHeat, _nextChute, _nextRetro;
        double _heat, _chute, _retro;
        WhiteNoise _noise;
        StateVariable _plasma, _roar, _rocket;
        OnePole _hissLow, _crackleLow, _retroHiss, _thudLow;
        double _crackle, _flutterPhase, _flutterWobble, _flickerHeld, _flicker, _flickerClock, _thumpPhase;
        double _glide, _crackleDecay, _crackleCut, _hissCut, _retroCut, _rocketF, _flickerStep, _thudCut;

        public DropPodSynth(uint seed = 0x5EED0D0D) => _noise = new WhiteNoise(seed);

        protected override double ShotSeconds => 1.0;

        /// <summary>The pod's effects now (0..1 each, NaN read as 0): <paramref name="heat"/> the reentry plasma,
        /// <paramref name="chute"/> the parachute, <paramref name="retro"/> the braking burn.</summary>
        public void SetState(double heat, double chute, double retro)
        {
            heat = SynthMath.Clean(heat);
            chute = SynthMath.Clean(chute);
            retro = SynthMath.Clean(retro);
            lock (Sync)
            {
                _nextHeat = heat;
                _nextChute = chute;
                _nextRetro = retro;
            }
        }

        protected override void TakeTargets()
        {
            _targetHeat = _nextHeat;
            _targetChute = _nextChute;
            _targetRetro = _nextRetro;
        }

        double _targetHeat, _targetChute, _targetRetro;

        protected override void BeginBuffer(int sampleRate)
        {
            _glide = SynthMath.GlideStep(StateGlideSeconds, sampleRate);
            _crackleDecay = Math.Exp(-1.0 / (0.0015 * sampleRate));
            _crackleCut = OnePole.Coefficient(1200, sampleRate);
            _hissCut = OnePole.Coefficient(2500, sampleRate);
            _retroCut = OnePole.Coefficient(1800, sampleRate);
            _rocketF = StateVariable.Frequency(70, sampleRate);
            _flickerStep = SynthMath.GlideStep(0.02, sampleRate);
            _thudCut = OnePole.Coefficient(300, sampleRate);
        }

        protected override double Render(int sampleRate)
        {
            _heat += (_targetHeat - _heat) * _glide;
            _chute += (_targetChute - _chute) * _glide;
            _retro += (_targetRetro - _retro) * _glide;
            double heat = _heat, chute = _chute, retro = _retro;
            double white = _noise.Next();
            double sum = 0;

            // Plasma rush and wind roar.
            double air = Math.Max(heat, 0.45 * chute);
            if (air > 1e-4)
            {
                double fc = 300 + 1500 * heat;
                _plasma.Tick(white, StateVariable.Frequency(fc, sampleRate), 0.8);
                double rush = _plasma.Band * SynthMath.WhiteToUnit(fc, sampleRate) * 0.8;
                double roarHz = 90 + 260 * air;
                _roar.Tick(_noise.Next(), StateVariable.Frequency(roarHz, sampleRate), 1.3);
                double roar = _roar.Low * SynthMath.WhiteToUnit(roarHz, sampleRate);
                sum += 0.24 * Math.Pow(heat, 1.2) * rush + (0.3 * heat + 0.12 * chute) * roar;
            }

            // Ionized crackle: sparse sharp pops through a high-pass.
            if (heat > 1e-3)
            {
                _crackle *= _crackleDecay;
                if (Math.Abs(_noise.Next()) < heat * 90.0 / sampleRate)
                    _crackle = (_noise.Next() >= 0 ? 1 : -1) * (0.7 + 0.8 * Math.Abs(_noise.Next()));
                sum += 1.1 * heat * _crackleLow.High(_crackle, _crackleCut);
            }

            // Canopy hiss, fluttering.
            if (chute > 1e-4)
            {
                _flutterWobble += 2.3 / sampleRate;
                if (_flutterWobble >= 1)
                    _flutterWobble -= 1;
                _flutterPhase += (9 + 1.3 * Math.Sin(2 * Math.PI * _flutterWobble)) / sampleRate;
                if (_flutterPhase >= 1)
                    _flutterPhase -= 1;
                double flutter = 0.6 + 0.4 * Math.Sin(2 * Math.PI * _flutterPhase);
                double hiss = _hissLow.High(_noise.Next(), _hissCut) * 1.6;
                sum += 0.2 * chute * flutter * hiss;
            }

            // The braking burn.
            if (retro > 1e-4)
            {
                _flickerClock += 18.0 / sampleRate;
                if (_flickerClock >= 1)
                {
                    _flickerClock -= 1;
                    _flickerHeld = _noise.Next();
                }
                _flicker += (_flickerHeld - _flicker) * _flickerStep;
                _rocket.Tick(white, _rocketF, 1.25);
                double rumble = _rocket.Low * SynthMath.WhiteToUnit(70, sampleRate);
                double burnHiss = _retroHiss.Low(_noise.Next(), _retroCut) * SynthMath.WhiteToUnit(1800, sampleRate);
                sum += retro * (1 - 0.25 * (0.5 + 0.5 * _flicker)) * (0.42 * rumble + 0.22 * burnHiss);
            }
            return sum;
        }

        protected override void StartShot() => _thumpPhase = 0;

        protected override double RenderShot(double t, int sampleRate)
        {
            double f = 40 + 55 * Math.Exp(-t / 0.05);
            _thumpPhase += f / sampleRate;
            if (_thumpPhase >= 1)
                _thumpPhase -= 1;
            double body = Math.Sin(2 * Math.PI * _thumpPhase) * Math.Exp(-t / 0.18);
            double thud = _thudLow.Low(_noise.Next(), _thudCut) * SynthMath.WhiteToUnit(300, sampleRate) * Math.Exp(-t / 0.04);
            return 0.9 * body + 0.35 * thud;
        }
    }
}
