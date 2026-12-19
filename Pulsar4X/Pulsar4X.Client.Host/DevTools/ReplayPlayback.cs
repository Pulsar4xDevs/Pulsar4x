using System;
using System.Collections.Generic;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Client
{
    /// <summary>
    /// The Hit Replay viewer's playback clock as a function of real seconds since Play, so the on-screen playback, the combined
    /// replay's timeline and the video export agree. A frame replay shows "before", then each engine frame, then holds the last
    /// step, one step time each (<see cref="StepSecondsFor"/>: each hit plays in the chosen seconds). A keyframe replay plays its sim
    /// time evenly over the chosen seconds.
    /// </summary>
    public static class ReplayPlayback
    {
        /// <summary>Real seconds one step of a frame replay stays on screen when no seconds per hit are chosen.</summary>
        public const double StepSeconds = 0.6;

        /// <summary>The default real seconds one hit plays in.</summary>
        public const double DefaultHitSeconds = 4;

        /// <summary>
        /// Real seconds one step of a frame replay of <paramref name="steps"/> steps after "before" stays on screen, when it holds
        /// <paramref name="hits"/> hits (a combined replay's joined hits; 1 for a single record) and each plays in
        /// <paramref name="hitSeconds"/>: the whole replay, its hold at the end included, takes hits x hitSeconds. With
        /// <paramref name="hitSeconds"/> 0 (or not a number) it is <see cref="StepSeconds"/>, whatever the length.
        /// </summary>
        public static double StepSecondsFor(int steps, int hits, double hitSeconds)
            => hitSeconds > 0 && double.IsFinite(hitSeconds) ? hitSeconds * Math.Max(hits, 1) / (Math.Max(steps, 0) + 1) : StepSeconds;

        /// <summary>Real seconds a frame replay of <paramref name="steps"/> steps after "before" plays: every step and the last one held.</summary>
        public static double FramesDuration(int steps, double stepS = StepSeconds) => (Math.Max(steps, 0) + 1) * stepS;

        /// <summary>The step shown <paramref name="seconds"/> after Play, and the seconds it has been shown (for the X-ray's glide).</summary>
        public static (int Step, double Clock) FramesAt(int steps, double seconds, double stepS = StepSeconds)
        {
            if (!(seconds > 0))
                return (0, 0);
            int step = (int)Math.Floor(seconds / stepS + 1e-9);
            if (step >= steps)
                return (Math.Max(steps, 0), Math.Min(seconds - steps * stepS, stepS));
            return (step, seconds - step * stepS);
        }

        /// <summary>
        /// The replay time a frame replay's playhead stands at: before the first frame (-1) at step 0, a frame's time at its step
        /// (moving on towards the next frame by <paramref name="clock"/> of <paramref name="stepS"/> while playing), and the
        /// replay's end at the last step.
        /// </summary>
        public static double FrameTimeS(DamageReplay replay, int steps, int step, bool playing, double clock, double stepS = StepSeconds)
        {
            var frames = replay.Frames;
            if (step <= 0)
                return -1;
            if (step >= steps || frames.Count == 0)
                return XRayRenderer.EndTime(replay);
            double t = frames[step - 1].TimeS;
            if (playing && step < frames.Count)
                t += (frames[step].TimeS - t) * Math.Clamp(clock / stepS, 0, 1);
            return t;
        }

        /// <summary>
        /// The fractional keyframe index <paramref name="seconds"/> after Play, when the whole of <paramref name="ordered"/> plays in
        /// <paramref name="playSeconds"/>: even in sim time, or even in keyframes when they all share one time. Clamped to the last.
        /// </summary>
        public static double KeyframesAt(IReadOnlyList<ReplayKeyframe> ordered, double playSeconds, double seconds)
        {
            if (ordered.Count < 2 || !(seconds > 0))
                return 0;
            int last = ordered.Count - 1;
            double p = Math.Max(playSeconds, 0.1);
            double spanS = ordered[last].TimeS - ordered[0].TimeS;
            double step = spanS > 0
                ? DamageReplayGridRaster.StepAt(ordered, ordered[0].TimeS + Math.Min(seconds, p) * spanS / p)
                : Math.Min(seconds, p) * last / p;
            return Math.Min(step, last);
        }

        /// <summary>The real seconds after Play at which fractional keyframe <paramref name="playStep"/> shows; the inverse of <see cref="KeyframesAt"/>.</summary>
        public static double KeyframeSeconds(IReadOnlyList<ReplayKeyframe> ordered, double playSeconds, double playStep)
        {
            if (ordered.Count < 2)
                return 0;
            int last = ordered.Count - 1;
            double p = Math.Max(playSeconds, 0.1);
            double spanS = ordered[last].TimeS - ordered[0].TimeS;
            return spanS > 0
                ? (DamageReplayGridRaster.TimeAt(ordered, playStep) - ordered[0].TimeS) / spanS * p
                : Math.Clamp(playStep, 0, last) / last * p;
        }
    }
}
