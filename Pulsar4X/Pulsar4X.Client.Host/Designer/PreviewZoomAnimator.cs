using System;

namespace Pulsar4X.Client
{
    /// <summary>
    /// Eases a preview's scale (the metres a canvas spans, or its pixels per metre) toward the value the preview wants, so a
    /// stepped or refitted scale zooms instead of popping. The easing is exponential in log space, so a doubling and a halving
    /// take the same time. It snaps straight to the target on its first frame, when the thing previewed changes (a different
    /// component designer or missile draft, compared by reference), or when the preview was not drawn on the previous frame
    /// (the window was closed or hidden), so opening something new never sweeps from the old scale. Pure; no ImGui.
    /// </summary>
    public sealed class PreviewZoomAnimator
    {
        /// <summary>Time constant of the easing, seconds: about 63% of the way in one tau, 99% in five.</summary>
        public const double TauS = 0.09;

        /// <summary>Within this fraction of the target the value snaps to it exactly.</summary>
        public const double SnapFraction = 0.002;

        /// <summary>The largest frame time one step uses, seconds, so a long stall (alt-tab) does not jump.</summary>
        public const double MaxStepS = 0.1;

        object? _key;
        int _lastFrame;
        bool _started;

        /// <summary>The value shown on the last update.</summary>
        public double Displayed { get; private set; }

        /// <summary>
        /// The value to show this frame for <paramref name="target"/>, eased from the last one by <paramref name="dtS"/>
        /// seconds, or snapped (see the class summary). <paramref name="frame"/> is the UI frame number. A target that is not a
        /// positive finite number is returned as it is and leaves the state alone.
        /// </summary>
        public double Update(object key, double target, double dtS, int frame)
        {
            if (!(target > 0) || !double.IsFinite(target))
                return target;
            bool fresh = !_started || !ReferenceEquals(key, _key) || (frame != _lastFrame && frame != _lastFrame + 1);
            bool sameFrame = _started && frame == _lastFrame;
            _key = key;
            _lastFrame = frame;
            _started = true;
            if (fresh)
                Displayed = target;
            else
                Displayed = Ease(Displayed, target, sameFrame ? 0 : dtS);
            return Displayed;
        }

        /// <summary>
        /// One step of the easing: moves <paramref name="displayed"/> toward <paramref name="target"/> by 1 - exp(-dt / tau) of
        /// the log-space distance, with dt clamped to [0, <see cref="MaxStepS"/>], and snaps to the target within
        /// <see cref="SnapFraction"/>. A displayed value that is not positive and finite snaps to the target.
        /// </summary>
        public static double Ease(double displayed, double target, double dtS)
        {
            if (!(displayed > 0) || !double.IsFinite(displayed))
                return target;
            double dt = double.IsFinite(dtS) ? Math.Clamp(dtS, 0, MaxStepS) : 0;
            double k = 1 - Math.Exp(-dt / TauS);
            double logD = Math.Log(displayed);
            double next = Math.Exp(logD + (Math.Log(target) - logD) * k);
            return Math.Abs(next / target - 1) <= SnapFraction ? target : next;
        }
    }
}
