using System;
using System.Collections.Generic;

namespace Pulsar4X.Client.Audio
{
    /// <summary>What the map animation sounds are decided from besides the animations themselves, read each frame
    /// (<see cref="AnimationAudio"/>).</summary>
    /// <param name="AudioEnabled">The "Enable Audio" setting (off is mute).</param>
    /// <param name="MasterVolume">Master Volume, 0 to 1.</param>
    /// <param name="EffectsVolume">Sound Effects Volume, 0 to 1.</param>
    /// <param name="ClockRunning">The game clock is running (not paused).</param>
    /// <param name="GameSecondsPerRealSecond">Time-warp: tick length ÷ tick frequency.</param>
    /// <param name="ViewWidthPx">The map's width on screen, pixels.</param>
    /// <param name="ViewHeightPx">The map's height on screen, pixels.</param>
    public readonly record struct AnimationAudioInputs(
        bool AudioEnabled,
        float MasterVolume,
        float EffectsVolume,
        bool ClockRunning,
        double GameSecondsPerRealSecond,
        double ViewWidthPx,
        double ViewHeightPx);

    /// <summary>One voice slot's target: which emitter it follows (<see cref="Id"/>, 0 for none), its loudness (0..1, before the
    /// volume sliders) and the emitter's state.</summary>
    public readonly record struct AnimationVoiceTarget(long Id, double Gain, double Heat, double Chute, double Retro, double Thrust, double Air)
    {
        public static readonly AnimationVoiceTarget Silent = default;
    }

    /// <summary>
    /// The map animation sounds for one frame (<see cref="AnimationAudioGate.Plan"/>): the loudest drop pods and launches each on a
    /// voice slot of their own (<see cref="Pods"/>, <see cref="Launches"/>; an emitter keeps its slot from frame to frame), the cargo
    /// planes and shuttles each summed into one voice (a loudness and a weighted count), and how many more pods and launches there
    /// are beyond the slots (<see cref="PodCrowd"/>, <see cref="LaunchCrowd"/>, 0..1, which thicken the slots).
    /// </summary>
    public sealed class AnimationAudioPlan
    {
        /// <summary>Drop pods heard at once, each its own voice.</summary>
        public const int MaxPods = 3;

        /// <summary>Launches heard at once, each its own voice.</summary>
        public const int MaxLaunches = 2;

        public readonly AnimationVoiceTarget[] Pods = new AnimationVoiceTarget[MaxPods];
        public readonly AnimationVoiceTarget[] Launches = new AnimationVoiceTarget[MaxLaunches];
        public double PlanesGain, Planes, ShuttlesGain, Shuttles, PodCrowd, LaunchCrowd;

        /// <summary>True when any voice has a loudness above 0.</summary>
        public bool Any
        {
            get
            {
                if (PlanesGain > 0 || ShuttlesGain > 0)
                    return true;
                foreach (var p in Pods)
                    if (p.Gain > 0)
                        return true;
                foreach (var l in Launches)
                    if (l.Gain > 0)
                        return true;
                return false;
            }
        }

        /// <summary>Every slot silent, the slots' emitters kept (so a fade-in after a pause takes the same slots).</summary>
        public void Silence()
        {
            for (int i = 0; i < Pods.Length; i++)
                Pods[i] = Pods[i] with { Gain = 0 };
            for (int i = 0; i < Launches.Length; i++)
                Launches[i] = Launches[i] with { Gain = 0 };
            PlanesGain = ShuttlesGain = PodCrowd = LaunchCrowd = 0;
        }
    }

    /// <summary>
    /// Map animation sounds 1222: whether the map's animations are heard, and how. Pure, so it is tested headless.
    /// <para>
    /// Nothing is heard unless audio is on and audible, the clock runs, and time-warp is at most
    /// <see cref="MaxGameSecondsPerRealSecond"/> (the thruster's limit). Then each emitter's loudness (<see cref="Loudness"/>) is its
    /// zoom fade (<see cref="ZoomFade"/>: the planet or the ship big enough on screen) × its place on screen
    /// (<see cref="ScreenWeight"/>: off screen is silent, the middle loudest) × how strongly it is drawn; behind a planet it is
    /// silent. The loudest <see cref="AnimationAudioPlan.MaxPods"/> pods and <see cref="AnimationAudioPlan.MaxLaunches"/> launches get
    /// a voice each, a little quieter the more share the stage (headroom); the rest thicken them. Planes and shuttles are summed.
    /// </para>
    /// </summary>
    public static class AnimationAudioGate
    {
        /// <summary>Fastest time-warp with sound (as <see cref="ThrusterAudioGate.MaxGameSecondsPerRealSecond"/>).</summary>
        public const double MaxGameSecondsPerRealSecond = ThrusterAudioGate.MaxGameSecondsPerRealSecond;

        /// <summary>Planetary traffic and planes: silent with the planet at or under this radius on screen, pixels.</summary>
        public const double PlanetSilentAtPx = 40;

        /// <summary>Planetary traffic and planes: full loudness with the planet at or over this radius on screen, pixels.</summary>
        public const double PlanetFullAtPx = 400;

        /// <summary>Shuttles: silent with the ship at or under this length on screen, pixels (the shuttles show from
        /// <see cref="Rendering.MapLod.ShipModelMinPx"/>).</summary>
        public const double ShipSilentAtPx = 48;

        /// <summary>Shuttles: full loudness with the ship at or over this length on screen, pixels.</summary>
        public const double ShipFullAtPx = 160;

        /// <summary>Each kind's loudness at full zoom, so they sit together: pods, launches, planes, shuttles.</summary>
        public const double PodLevel = 0.8, LaunchLevel = 1.0, PlanesLevel = 0.55, ShuttlesLevel = 0.5;

        /// <summary>True when anything may be heard: audio on and audible, the clock running, time-warp slow enough.</summary>
        public static bool Open(in AnimationAudioInputs inputs)
            => inputs.AudioEnabled && inputs.MasterVolume * inputs.EffectsVolume > 0
                && inputs.ClockRunning && inputs.GameSecondsPerRealSecond <= MaxGameSecondsPerRealSecond;

        /// <summary>Loudness by zoom for <paramref name="kind"/>: a smoothstep on the log of <paramref name="sizePx"/> between its
        /// silent and full sizes. NaN is 0.</summary>
        public static double ZoomFade(MapSoundKind kind, double sizePx)
        {
            var (silent, full) = kind == MapSoundKind.Shuttles ? (ShipSilentAtPx, ShipFullAtPx) : (PlanetSilentAtPx, PlanetFullAtPx);
            if (!(sizePx > silent))
                return 0;
            if (sizePx >= full)
                return 1;
            double t = Math.Log(sizePx / silent) / Math.Log(full / silent);
            return t * t * (3 - 2 * t);
        }

        /// <summary>
        /// Loudness by place on screen: 0 off the map (more than a tenth of its size past an edge), fading in over that margin, 1 in
        /// the middle easing to 0.55 at the corners, so what the camera looks at leads.
        /// </summary>
        public static double ScreenWeight(double x, double y, double width, double height)
        {
            if (!double.IsFinite(x) || !double.IsFinite(y) || !(width > 0) || !(height > 0))
                return 0;
            double mx = 0.1 * width, my = 0.1 * height;
            double outside = Math.Max(Math.Max(-x / mx, (x - width) / mx), Math.Max(-y / my, (y - height) / my));
            if (outside >= 1)
                return 0;
            double edge = outside > 0 ? 1 - Smooth(outside) : 1;
            double dx = (x - width / 2) / (width / 2), dy = (y - height / 2) / (height / 2);
            double d = Math.Min(1, Math.Sqrt(dx * dx + dy * dy) / Math.Sqrt(2));
            return edge * (1 - 0.45 * Smooth(d));
        }

        /// <summary>An emitter's loudness, 0..1 (before its kind's level and the volume sliders).</summary>
        public static double Loudness(in MapSoundEmitter emitter, in AnimationAudioInputs inputs)
        {
            if (emitter.Hidden || !(emitter.Visibility > 0))
                return 0;
            double v = ZoomFade(emitter.Kind, emitter.SizePx) * ScreenWeight(emitter.ScreenX, emitter.ScreenY, inputs.ViewWidthPx, inputs.ViewHeightPx)
                * Math.Min(1, emitter.Visibility);
            return double.IsFinite(v) ? Math.Clamp(v, 0, 1) : 0;
        }

        /// <summary>
        /// How much a pod or launch is making its continuous sound, 0..1: a pod coasting in vacuum or standing on the ground, or a
        /// launch coasting after cutoff, is silent and takes no voice (its one-shot still plays). Planes and shuttles are always 1.
        /// </summary>
        public static double Activity(in MapSoundEmitter e) => e.Kind switch
        {
            MapSoundKind.DropPod => Math.Min(1, 4 * Math.Max(e.Heat, Math.Max(e.Chute, e.Retro))),
            MapSoundKind.Launch => Math.Min(1, 4 * e.Thrust),
            _ => 1,
        };

        /// <summary>Headroom for <paramref name="voices"/> sounding together: each one 1 / (1 + 0.3·(n − 1)).</summary>
        public static double Headroom(int voices) => voices <= 1 ? 1 : 1 / (1 + 0.3 * (voices - 1));

        /// <summary>Fills <paramref name="plan"/> for this frame from <paramref name="emitters"/>; all silent when the gate is shut.
        /// Slots keep the emitter they had last frame when it is still among the loudest.</summary>
        public static void Plan(in AnimationAudioInputs inputs, IReadOnlyList<MapSoundEmitter> emitters, AnimationAudioPlan plan)
        {
            plan.Silence();
            if (!Open(inputs) || emitters.Count == 0)
                return;
            var pods = new List<(double Loud, MapSoundEmitter E)>();
            var launches = new List<(double Loud, MapSoundEmitter E)>();
            double planesMax = 0, planesSum = 0, shuttlesMax = 0, shuttlesSum = 0;
            foreach (var e in emitters)
            {
                double loud = Loudness(e, inputs);
                if (loud <= 0)
                    continue;
                switch (e.Kind)
                {
                    case MapSoundKind.DropPod:
                        if (Activity(e) is var podActivity and > 0)
                            pods.Add((loud * podActivity, e));
                        break;
                    case MapSoundKind.Launch:
                        if (Activity(e) is var launchActivity and > 0)
                            launches.Add((loud * launchActivity, e));
                        break;
                    case MapSoundKind.CargoPlanes:
                        planesMax = Math.Max(planesMax, loud);
                        planesSum += loud * Math.Max(0, e.Count);
                        break;
                    case MapSoundKind.Shuttles:
                        shuttlesMax = Math.Max(shuttlesMax, loud);
                        shuttlesSum += loud * Math.Max(0, e.Count);
                        break;
                }
            }
            plan.PodCrowd = Fill(plan.Pods, pods, PodLevel);
            plan.LaunchCrowd = Fill(plan.Launches, launches, LaunchLevel);
            if (planesMax > 0)
            {
                plan.PlanesGain = PlanesLevel * planesMax;
                plan.Planes = planesSum / planesMax;
            }
            if (shuttlesMax > 0)
            {
                plan.ShuttlesGain = ShuttlesLevel * shuttlesMax;
                plan.Shuttles = shuttlesSum / shuttlesMax;
            }
        }

        // The loudest into the slots (an emitter stays on its old slot), each quietened for the headroom of all heard and
        // thickened by the crowd left over; returns that crowd, 0..1.
        static double Fill(AnimationVoiceTarget[] slots, List<(double Loud, MapSoundEmitter E)> candidates, double level)
        {
            candidates.Sort((a, b) => b.Loud.CompareTo(a.Loud));
            int heard = Math.Min(slots.Length, candidates.Count);
            double rest = 0;
            for (int i = heard; i < candidates.Count; i++)
                rest += candidates[i].Loud;
            double crowd = 1 - Math.Exp(-rest);
            double scale = level * Headroom(heard) * (1 + 0.35 * crowd);
            Span<bool> placed = stackalloc bool[heard];
            Span<bool> taken = stackalloc bool[slots.Length];
            // First, the emitters already on a slot keep it.
            for (int c = 0; c < heard; c++)
                for (int s = 0; s < slots.Length; s++)
                    if (!taken[s] && slots[s].Id == candidates[c].E.Id && slots[s].Id != 0)
                    {
                        slots[s] = Target(candidates[c], scale);
                        taken[s] = placed[c] = true;
                        break;
                    }
            // Then the rest into free slots.
            for (int c = 0; c < heard; c++)
            {
                if (placed[c])
                    continue;
                for (int s = 0; s < slots.Length; s++)
                    if (!taken[s])
                    {
                        slots[s] = Target(candidates[c], scale);
                        taken[s] = true;
                        break;
                    }
            }
            return crowd;
        }

        static AnimationVoiceTarget Target((double Loud, MapSoundEmitter E) c, double scale)
            => new(c.E.Id, Math.Min(1, c.Loud * scale), c.E.Heat, c.E.Chute, c.E.Retro, c.E.Thrust, c.E.Air);

        static double Smooth(double t)
        {
            t = Math.Clamp(t, 0, 1);
            return t * t * (3 - 2 * t);
        }
    }
}

namespace Pulsar4X.Client.Audio
{
    /// <summary>
    /// Map animation sounds 1222: which one-shots to fire this frame, from each emitter's state last frame (by
    /// <see cref="MapSoundEmitter.Id"/>): a drop pod's touchdown thump as it lands (seen in the air the frame before, so zooming in on
    /// a landed pod is quiet), a launch's ignition boom as it first shows lit on the pad. Pure; emitters not seen this frame are
    /// forgotten.
    /// </summary>
    public sealed class OneShotTracker
    {
        Dictionary<long, (bool Landed, bool Igniting)> _last = new(), _now = new();

        /// <summary>Adds to <paramref name="fired"/> the emitters whose one-shot starts now, and remembers this frame's states.</summary>
        public void Update(IReadOnlyList<MapSoundEmitter> emitters, List<MapSoundEmitter> fired)
        {
            _now.Clear();
            foreach (var e in emitters)
            {
                bool seen = _last.TryGetValue(e.Id, out var before);
                if (e.Kind == MapSoundKind.DropPod && e.Landed && seen && !before.Landed)
                    fired.Add(e);
                else if (e.Kind == MapSoundKind.Launch && e.Igniting && !(seen && before.Igniting))
                    fired.Add(e);
                _now[e.Id] = (e.Landed, e.Igniting);
            }
            (_last, _now) = (_now, _last);
        }

        /// <summary>How many emitters are remembered (for tests).</summary>
        public int Remembered => _last.Count;
    }
}
