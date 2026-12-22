using System;

namespace Pulsar4X.Client.Audio
{
    /// <summary>
    /// Map animation sounds 1222: every map-animation voice as one <see cref="IAudioVoice"/> on the Effects bus: the drop pod slots,
    /// the launch slots, the cargo planes and the shuttles (<see cref="AnimationAudioPlan"/> says what each plays). Sums the ones
    /// playing, leaves <see cref="Headroom"/> for the thruster beside them, and soft-limits the sum (<see cref="SynthMath.SoftLimit"/>),
    /// so a busy planet with every slot roaring never clips. Active while any of them is; silent ones are not rendered. No SDL.
    /// </summary>
    public sealed class AnimationVoiceBus : IAudioVoice
    {
        /// <summary>The sum is turned down by this before the limiter.</summary>
        public const double Headroom = 0.7;

        /// <summary>Where the limiter starts to bend.</summary>
        public const double Knee = 0.6;

        public readonly DropPodSynth[] Pods = new DropPodSynth[AnimationAudioPlan.MaxPods];
        public readonly LaunchSynth[] Launches = new LaunchSynth[AnimationAudioPlan.MaxLaunches];
        public readonly CargoPlaneSynth Planes = new();
        public readonly ShuttleSynth Shuttles = new();
        readonly AnimationSynth[] _all;
        float[] _scratch = new float[2048];

        public AnimationVoiceBus()
        {
            for (int i = 0; i < Pods.Length; i++)
                Pods[i] = new DropPodSynth(0x5EED0D0Du + (uint)i * 0x9E3779B1u);
            for (int i = 0; i < Launches.Length; i++)
                Launches[i] = new LaunchSynth(0x1A0C4EDu + (uint)i * 0x85EBCA6Bu);
            _all = new AnimationSynth[Pods.Length + Launches.Length + 2];
            int k = 0;
            foreach (var p in Pods)
                _all[k++] = p;
            foreach (var l in Launches)
                _all[k++] = l;
            _all[k++] = Planes;
            _all[k] = Shuttles;
        }

        public AudioBus Bus => AudioBus.Effects;

        public bool IsActive
        {
            get
            {
                foreach (var v in _all)
                    if (v.IsActive)
                        return true;
                return false;
            }
        }

        /// <summary>Sets every voice's target from <paramref name="plan"/> (main thread).</summary>
        public void Apply(AnimationAudioPlan plan)
        {
            double podThicken = 1 + 0.25 * plan.PodCrowd;
            for (int i = 0; i < Pods.Length; i++)
            {
                var t = plan.Pods[i];
                Pods[i].SetState(t.Heat * podThicken, t.Chute, t.Retro);
                Pods[i].SetGain(t.Gain);
            }
            for (int i = 0; i < Launches.Length; i++)
            {
                var t = plan.Launches[i];
                Launches[i].SetState(t.Thrust, t.Air);
                Launches[i].SetGain(t.Gain);
            }
            Planes.SetPlanes(plan.Planes);
            Planes.SetGain(plan.PlanesGain);
            Shuttles.SetShuttles(plan.Shuttles);
            Shuttles.SetGain(plan.ShuttlesGain);
        }

        public void MixInto(Span<float> buffer, int sampleRate)
        {
            if (_scratch.Length < buffer.Length)
                _scratch = new float[buffer.Length];
            var sum = _scratch.AsSpan(0, buffer.Length);
            sum.Clear();
            bool any = false;
            foreach (var v in _all)
                if (v.IsActive)
                {
                    v.MixInto(sum, sampleRate);
                    any = true;
                }
            if (!any)
                return;
            for (int i = 0; i < buffer.Length; i++)
                buffer[i] += (float)SynthMath.SoftLimit(sum[i] * Headroom, Knee);
        }
    }
}
