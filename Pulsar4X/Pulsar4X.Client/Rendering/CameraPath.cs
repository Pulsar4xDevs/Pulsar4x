using System;
using Pulsar4X.Orbital;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// The path of a smooth camera transition (<see cref="Camera.FlyTo(int, string, GlobalUIState, float, bool)"/>), planned once at its
    /// start. Pure: how far along everything is at an eased time e from 0 to 1 (<see cref="Ease"/>).
    /// <list type="bullet">
    /// <item>The zoom goes evenly in its logarithm (<see cref="ZoomAt"/>). When the two ends are farther apart than
    /// <see cref="PathShare"/> of the window at both zooms it dips on the way, a parabola in the logarithm whose lowest point has
    /// them that close, so the camera pulls back, goes across and comes in instead of racing over a blur.</item>
    /// <item>The way across (<see cref="MoveShareAt"/>) is divided by the zoom: going out, the start leaves the middle of the screen
    /// evenly in pixels; going in, the target comes to the middle evenly in pixels. An even way in metres would keep the target
    /// far off screen until the last frames of a zoom from a planet down to its ground.</item>
    /// <item>Between a perspective view and a colony's orthographic one, the change (<see cref="HandoffAt"/>) is made only where the
    /// eye stands well back from the body (<see cref="HandoffZoom"/>). There the two look nearly the same. Closer, the body's centre
    /// is many eye distances deep and the change would blow the planet up or put it behind the eye.</item>
    /// </list>
    /// </summary>
    public sealed class CameraPath
    {
        /// <summary>The least and most time a transition takes, seconds of real time.</summary>
        public const double MinSeconds = 0.45, MaxSeconds = 0.9;
        /// <summary>The change of zoom (natural logs, there and back) from which it takes <see cref="MaxSeconds"/>: ten thousand times.</summary>
        public static readonly double FullLogZoom = Math.Log(1e4);
        /// <summary>The share of the window's shorter side the way across is brought within before the camera crosses it.</summary>
        public const double PathShare = 0.4;

        // Log zoom at e: _from + (_change - _bend) e + _bend e².
        readonly double _from, _change, _bend;
        // Where the zoom is lowest (0 for a plain zoom in, 1 for a plain zoom out), and the log zoom there.
        readonly double _lowAt, _low;
        readonly double _handoffFrom, _handoffTo;

        /// <summary>How long it takes, seconds.</summary>
        public double Seconds { get; }

        /// <summary>The zoom (pixels per AU) up to which the view changes between perspective and orthographic.</summary>
        public double HandoffZoom { get; }

        /// <param name="fromZoom">Zoom at the start, pixels per AU.</param>
        /// <param name="toZoom">Zoom at the end, pixels per AU.</param>
        /// <param name="reachM">How far apart the things to keep in sight are, metres: the two ends and, when the view changes between
        /// perspective and orthographic, the body between them.</param>
        /// <param name="shortSidePx">The window's shorter side, pixels.</param>
        public CameraPath(double fromZoom, double toZoom, double reachM, double shortSidePx)
        {
            _from = Math.Log(fromZoom);
            _change = Math.Log(toZoom) - _from;
            double wide = reachM > 0
                ? Math.Max(Math.Log(PathShare * shortSidePx / Distance.MToAU(reachM)), Math.Log(Camera.MinZoomLevel))
                : double.PositiveInfinity;
            double over = _from - wide;
            if (over > 0 && over + _change > 0)
            {
                // The parabola through both ends that is lowest at wide.
                _bend = _change + 2 * over + 2 * Math.Sqrt(over * (over + _change));
                _lowAt = (_bend - _change) / (2 * _bend);
                _low = wide;
            }
            else
            {
                _lowAt = _change >= 0 ? 0 : 1;
                _low = Math.Min(_from, _from + _change);
            }

            double handoff = Math.Max(wide, _low + Math.Log(1.5));
            HandoffZoom = Math.Exp(handoff);
            (_handoffFrom, _handoffTo) = Below(handoff);

            double travel = _from - _low + (_from + _change - _low);
            Seconds = MinSeconds + (MaxSeconds - MinSeconds) * Math.Clamp(travel / FullLogZoom, 0, 1);
        }

        /// <summary>Smooth in and out: how far along at <paramref name="seconds"/> after the start, 0..1.</summary>
        public double Ease(double seconds) => Smooth(seconds / Seconds);

        double LogZoomAt(double e) => _from + (_change - _bend) * e + _bend * e * e;

        /// <summary>The zoom, pixels per AU.</summary>
        public double ZoomAt(double e) => Math.Exp(LogZoomAt(e));

        /// <summary>How much of the way from the start to the target the camera's point has gone, 0..1.</summary>
        public double MoveShareAt(double e)
        {
            double zoomedIn = Math.Exp(_low - LogZoomAt(e));
            return e < _lowAt ? e * zoomedIn : 1 - (1 - e) * zoomedIn;
        }

        /// <summary>How far the view has gone from the start's projection (perspective or orthographic) to the target's, 0..1.</summary>
        public double HandoffAt(double e) => Smooth((e - _handoffFrom) / (_handoffTo - _handoffFrom));

        // The part of the path at or below a log zoom that is above its lowest point.
        (double From, double To) Below(double logZoom)
        {
            if (_bend > 0)
            {
                double half = Math.Sqrt(Math.Max(0, logZoom - _low) / _bend);
                return (Math.Max(0, _lowAt - half), Math.Min(1, _lowAt + half));
            }
            if (logZoom >= Math.Max(_from, _from + _change))
                return (0, 1);
            double at = (logZoom - _from) / _change;
            return _change > 0 ? (0, at) : (at, 1);
        }

        static double Smooth(double x)
        {
            x = Math.Clamp(x, 0, 1);
            return x * x * (3 - 2 * x);
        }
    }
}
