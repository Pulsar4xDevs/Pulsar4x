using System;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// A ship's drawn nose heading on the map, turned toward the heading it is commanded to (MapHeading.CommandedOf: the burn or the warp)
    /// the short way round, like a ship on its reaction wheels and RCS: it speeds up at <see cref="MaxAccelRadS2"/> to at most
    /// <see cref="MaxRateRadS"/> faster than the target turns and slows down to meet it (half a turn takes about two and a half
    /// seconds; a turning target is followed at its own rate, so the nose ends on it, not a steady angle behind). Coasting, it is commanded
    /// nowhere and holds its nose fixed in inertial space, the jets quiet. Run on
    /// wall-clock time, so the turn looks the same at any game speed and while paused. One per ship, kept across the icon's
    /// rebuilds (SystemMapRendering). Visual only; no SDL here.
    /// </summary>
    public sealed class ShipAttitude
    {
        /// <summary>Top turn rate, radians per (real) second.</summary>
        internal const double MaxRateRadS = 1.6;

        /// <summary>Turn acceleration, radians per second squared.</summary>
        internal const double MaxAccelRadS2 = 2.5;

        /// <summary>After this long without an update (the ship was off the map, too small to draw or not there) the nose snaps
        /// to its target instead of turning from an old heading.</summary>
        internal const double StaleSeconds = 1.0;

        /// <summary>How fast the RCS puffs die away once the jets stop, seconds (e-folding).</summary>
        internal const double PuffFadeSeconds = 0.15;

        /// <summary>A target that moves more than this between two calls jumped (a burn lit, a new order): turn to it from
        /// rest instead of matching its rate.</summary>
        internal const double JumpRad = 0.5;

        const double StepSeconds = 1.0 / 60;

        double? _lastTime;
        double? _lastGoal;
        double _lastGoalRate;
        bool _coasting;

        /// <summary>The drawn nose heading, radians from +X (world frame); null until the first target.</summary>
        internal double? Heading { get; private set; }

        /// <summary>The turn rate now, radians per second (positive anticlockwise).</summary>
        internal double RateRadS { get; private set; }

        /// <summary>The way the RCS jets last pushed: +1 to turn the ship anticlockwise, -1 clockwise, 0 not yet.</summary>
        internal int TorqueSign { get; private set; }

        /// <summary>How strongly the RCS jets fire now, 0..1, fading after they stop.</summary>
        internal double Puff { get; private set; }

        /// <summary>
        /// Moves the drawn heading toward <paramref name="target"/> for the real time since the last call
        /// (<paramref name="nowSeconds"/>, any wall clock in seconds). Snaps to the target on the first call and after
        /// <see cref="StaleSeconds"/> without one. A null target (coasting) finishes the turn to the last one, then holds there.
        /// </summary>
        internal double? Update(double? target, double nowSeconds)
        {
            double elapsed = _lastTime is { } last ? nowSeconds - last : double.PositiveInfinity;
            _lastTime = nowSeconds;
            double? previous = _lastGoal;
            if (target is { } t && double.IsFinite(t))
            {
                _lastGoal = t;
                _coasting = false;
            }
            else if (!_coasting)
            {
                _coasting = true;
                Release();
                previous = _lastGoal;
            }
            if (_lastGoal is not { } goal)
                return Heading;
            if (Heading == null || !(elapsed >= 0) || elapsed > StaleSeconds)
            {
                Heading = Wrap(goal);
                RateRadS = 0;
                _lastGoalRate = 0;
                Puff = 0;
                return Heading;
            }
            // A target that turns (the velocity round an orbit, a burn held along the track) is followed at its own rate, met
            // along the way: chasing it as if it stood still left the nose a steady angle behind and never on the burn.
            double sweep = previous is { } from ? AngleDiff(from, goal) : 0;
            if (Math.Abs(sweep) > JumpRad || !(elapsed > 0))
                sweep = 0;
            double goalRate = elapsed > 0 ? sweep / elapsed : 0;
            _lastGoalRate = goalRate;
            double left = elapsed;
            while (left > 1e-9)
            {
                double dt = Math.Min(StepSeconds, left);
                left -= dt;
                Step(goal - goalRate * left, goalRate, dt);
            }
            return Heading;
        }

        // The command ended. A nose turning with a turning target stops where its jets can stop it, instead of swinging past the
        // target's last place and back; one still on its way to a fixed target goes on to it.
        void Release()
        {
            if (_lastGoalRate == 0 || Heading is not { } heading || _lastGoal is not { } goal)
                return;
            RateRadS = Math.Clamp(RateRadS, -MaxRateRadS, MaxRateRadS);
            double stop = Wrap(heading + RateRadS * Math.Abs(RateRadS) / (2 * MaxAccelRadS2));
            if (Math.Abs(AngleDiff(goal, stop)) <= JumpRad)
                _lastGoal = stop;
        }

        void Step(double goal, double goalRate, double dt)
        {
            double heading = Heading!.Value;
            // Measured against where the target was at the start of this step; its own turn is in the rate.
            double off = AngleDiff(heading, goal - goalRate * dt);
            double rate = RateRadS;
            double maxDelta = MaxAccelRadS2 * dt;
            double jet = 0;
            if (Math.Abs(off) <= Math.Max(1e-4, Math.Abs(rate - goalRate) * dt) && Math.Abs(rate - goalRate) <= 2 * maxDelta)
            {
                // There: on the target and turning with it (the last little nudge needs no puff).
                heading = goal;
                rate = goalRate;
            }
            else
            {
                // The target's own turn plus the fastest rate that can still stop on it, the short way round.
                double wanted = goalRate + Math.Sign(off) * Math.Min(MaxRateRadS, Math.Sqrt(2 * MaxAccelRadS2 * Math.Abs(off)));
                double change = Math.Clamp(wanted - rate, -maxDelta, maxDelta);
                rate += change;
                heading += rate * dt;
                jet = change / maxDelta;
            }
            Heading = Wrap(heading);
            RateRadS = rate;
            double fade = Math.Exp(-dt / PuffFadeSeconds);
            if (Math.Abs(jet) > 0.25)
            {
                TorqueSign = Math.Sign(jet);
                Puff = Math.Max(Puff * fade, Math.Abs(jet));
            }
            else
                Puff *= fade;
        }

        /// <summary>The signed shortest turn from <paramref name="from"/> to <paramref name="to"/>, radians in (-π, π].</summary>
        internal static double AngleDiff(double from, double to)
        {
            double d = Math.IEEERemainder(to - from, 2 * Math.PI);
            return d <= -Math.PI ? d + 2 * Math.PI : d;
        }

        /// <summary>An angle in (-π, π].</summary>
        internal static double Wrap(double angle) => AngleDiff(0, angle);
    }

    /// <summary>One RCS jet's puff in the ship's frame (metres, +X nose, +Y port): where the jet sits on the hull and the unit
    /// direction its exhaust leaves in.</summary>
    internal readonly record struct RcsPuff(double X, double Y, double DirX, double DirY);

    /// <summary>Where a turning ship's RCS jets fire (visual only; no SDL).</summary>
    internal static class RcsPuffs
    {
        /// <summary>The share of the hull's length in from the nose and from the tail where the jets sit.</summary>
        internal const double InsetFraction = 0.12;

        /// <summary>
        /// The two jets that turn a ship of plan outline <paramref name="hullOutlineM"/> (flat x,y metres, +X nose, +Y port) the way
        /// <paramref name="torqueSign"/> says (+1 anticlockwise, -1 clockwise): one near the nose and one near the tail on the
        /// opposite sides, each blowing sideways, so their reactions push the nose and the tail apart the way of the turn. To turn
        /// anticlockwise the nose is pushed to port by a jet on its starboard side blowing to starboard, and the tail to starboard by
        /// a jet on its port side blowing to port. None for a zero sign or a degenerate outline.
        /// </summary>
        internal static RcsPuff[] For(double[] hullOutlineM, int torqueSign)
        {
            if (torqueSign == 0 || hullOutlineM == null || hullOutlineM.Length < 6)
                return Array.Empty<RcsPuff>();
            double minX = double.MaxValue, maxX = double.MinValue;
            for (int i = 0; i < hullOutlineM.Length; i += 2)
            {
                minX = Math.Min(minX, hullOutlineM[i]);
                maxX = Math.Max(maxX, hullOutlineM[i]);
            }
            double length = maxX - minX;
            if (!(length > 0))
                return Array.Empty<RcsPuff>();
            double noseX = maxX - InsetFraction * length, tailX = minX + InsetFraction * length;
            double s = Math.Sign(torqueSign);
            return new[]
            {
                new RcsPuff(noseX, -s * HalfWidthAt(hullOutlineM, noseX, -s), 0, -s),
                new RcsPuff(tailX, s * HalfWidthAt(hullOutlineM, tailX, s), 0, s),
            };
        }

        /// <summary>How far the outline reaches from the centreline at <paramref name="x"/> on the side <paramref name="side"/>
        /// (+1 port, -1 starboard), metres; 0 when it does not cross there.</summary>
        internal static double HalfWidthAt(double[] outline, double x, double side)
        {
            double best = 0;
            int n = outline.Length / 2;
            for (int i = 0; i < n; i++)
            {
                double x0 = outline[2 * i], y0 = outline[2 * i + 1];
                double x1 = outline[2 * ((i + 1) % n)], y1 = outline[2 * ((i + 1) % n) + 1];
                if ((x0 - x) * (x1 - x) > 0 || x0 == x1)
                    continue;
                double y = y0 + (y1 - y0) * (x - x0) / (x1 - x0);
                if (y * side > best)
                    best = y * side;
            }
            return best;
        }
    }
}
