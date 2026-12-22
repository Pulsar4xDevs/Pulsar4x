using System;
using System.Collections.Generic;
using Pulsar4X.Api;
using Pulsar4X.Orbital;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// Pure geometry for the selected ship's predicted trajectory (<see cref="PredictedTrajectoryView"/>): points along each
    /// leg's conic in world metres, the crossing markers' points, the burns' arcs and arrowheads, and the dashes of a later
    /// leg in screen space.
    /// No ImGui or SDL, so tests call it directly. <see cref="PredictedTrajectoryOverlay"/> draws the result.
    /// </summary>
    internal static class PredictedTrajectoryGeometry
    {
        /// <summary>Even time steps a leg starts with before the turns are filled in.</summary>
        internal const int BaseSamples = 48;

        /// <summary>Largest turn about the parent between two points before the step is halved, radians (2°).</summary>
        internal const double MaxTurnRadians = 2 * Math.PI / 180;

        /// <summary>Most halvings of one base step.</summary>
        internal const int MaxDepth = 8;

        /// <summary>Most points in one leg.</summary>
        internal const int MaxPoints = 4000;

        /// <summary>Dash and gap of a later leg on screen, pixels.</summary>
        internal const double DashPx = 10;
        internal const double GapPx = 7;

        /// <summary>
        /// Parent-relative points along <paramref name="ke"/> from <paramref name="from"/> to <paramref name="until"/>,
        /// in time order. Even time steps, each halved while it turns more than <see cref="MaxTurnRadians"/> about the
        /// parent, so the fast pass at periapsis stays smooth. Non-finite points are left out.
        /// </summary>
        internal static List<Vector3> ArcPoints(KeplerElements ke, DateTime from, DateTime until)
        {
            var points = new List<Vector3>();
            double span = (until - from).TotalSeconds;
            if (!(span > 0) || !double.IsFinite(span) || !(ke.StandardGravParameter > 0))
                return points;

            double step = span / BaseSamples;
            var previous = At(ke, from, 0);
            if (Finite(previous))
                points.Add(previous);
            for (int i = 1; i <= BaseSamples; i++)
            {
                double t0 = step * (i - 1);
                double t1 = step * i;
                var next = At(ke, from, t1);
                Fill(ke, from, t0, previous, t1, next, 0, points);
                if (Finite(next))
                    points.Add(next);
                previous = next;
                if (points.Count >= MaxPoints)
                    break;
            }
            return points;
        }

        static void Fill(KeplerElements ke, DateTime from, double t0, Vector3 p0, double t1, Vector3 p1, int depth, List<Vector3> points)
        {
            if (depth >= MaxDepth || points.Count >= MaxPoints || !Finite(p0) || !Finite(p1))
                return;
            if (Turn(p0, p1) <= MaxTurnRadians)
                return;
            double tm = (t0 + t1) / 2;
            var pm = At(ke, from, tm);
            Fill(ke, from, t0, p0, tm, pm, depth + 1, points);
            if (Finite(pm))
                points.Add(pm);
            Fill(ke, from, tm, pm, t1, p1, depth + 1, points);
        }

        /// <summary>Angle between two parent-relative points, radians.</summary>
        internal static double Turn(Vector3 a, Vector3 b)
        {
            double la = a.Length(), lb = b.Length();
            if (!(la > 0) || !(lb > 0))
                return 0;
            double c = Math.Clamp(Vector3.Dot(a, b) / (la * lb), -1, 1);
            return Math.Acos(c);
        }

        static Vector3 At(KeplerElements ke, DateTime from, double seconds)
            => OrbitalMath.GetPosition(ke, from.AddSeconds(seconds));

        static bool Finite(Vector3 v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

        /// <summary>
        /// World points of a leg: <paramref name="anchorAbsoluteM"/> (the anchor body's position now) plus the leg's offset
        /// plus each point of its conic. The leg starts no earlier than <paramref name="notBefore"/>, so the first leg starts
        /// at the ship as the clock runs on between pushes. Empty when nothing of the leg is left.
        /// </summary>
        internal static List<Vector3> LegWorldPoints(PredictedLegView leg, Vector3 anchorAbsoluteM, DateTime notBefore)
        {
            var from = leg.From > notBefore ? leg.From : notBefore;
            var points = ArcPoints(leg.Conic.ToKeplerElements(), from, leg.Until);
            var origin = anchorAbsoluteM + ToVector3(leg.AnchorOffsetM);
            for (int i = 0; i < points.Count; i++)
                points[i] = origin + points[i];
            return points;
        }

        /// <summary>
        /// The stretch of <paramref name="leg"/>'s conic a burn covers, from when it lights (or now, once lit) to when it is
        /// expected out, relative to the anchor's position now (the leg's offset included). Empty for a burn of unknown
        /// length or one already over.
        /// </summary>
        internal static List<Vector3> BurnArcPoints(PredictedLegView leg, PredictedBurnView burn, DateTime now)
        {
            var from = burn.At > now ? burn.At : now;
            var points = ArcPoints(leg.Conic.ToKeplerElements(), from, burn.Until);
            var offset = ToVector3(leg.AnchorOffsetM);
            for (int i = 0; i < points.Count; i++)
                points[i] = offset + points[i];
            return points;
        }

        /// <summary>Where a burn's marker sits: on its leg at the burn's start, or where the ship is now once it has lit;
        /// relative to the anchor's position now.</summary>
        internal static Vector3 BurnPoint(PredictedLegView leg, PredictedBurnView burn, DateTime now)
            => ToVector3(leg.AnchorOffsetM) + OrbitalMath.GetPosition(leg.Conic.ToKeplerElements(), burn.At > now ? burn.At : now);

        /// <summary>
        /// A burn marker's arrowhead on screen at <paramref name="centre"/>, pointing along <paramref name="direction"/> (screen
        /// pixels, any length): the tip <paramref name="length"/> ahead and the two back corners <paramref name="halfWidth"/>
        /// either side, half the length behind. Null when the direction has no length.
        /// </summary>
        internal static (Vector2 tip, Vector2 left, Vector2 right)? Arrowhead(Vector2 centre, Vector2 direction, double length, double halfWidth)
        {
            double d = Math.Sqrt(direction.X * direction.X + direction.Y * direction.Y);
            if (!(d > 1e-9))
                return null;
            double ux = direction.X / d, uy = direction.Y / d;
            var tip = new Vector2(centre.X + ux * length, centre.Y + uy * length);
            double bx = centre.X - ux * length / 2, by = centre.Y - uy * length / 2;
            return (tip, new Vector2(bx - uy * halfWidth, by + ux * halfWidth), new Vector2(bx + uy * halfWidth, by - ux * halfWidth));
        }

        /// <summary>The crossing's point in world metres: <paramref name="anchorAbsoluteM"/> plus its offset.</summary>
        internal static Vector3 CrossingWorldPoint(SoiCrossingView crossing, Vector3 anchorAbsoluteM)
            => anchorAbsoluteM + ToVector3(crossing.AnchorOffsetM);

        internal static Vector3 ToVector3(Vec3 v) => new(v.X, v.Y, v.Z);

        /// <summary>
        /// Cuts screen segments into dashes of <paramref name="dash"/> pixels with <paramref name="gap"/> pixels between,
        /// the pattern carried on from one segment to the next so it does not restart at every point.
        /// </summary>
        internal static List<(Vector2 a, Vector2 b)> Dashes(IReadOnlyList<(Vector2 a, Vector2 b)> segments, double dash, double gap)
            => DashesCore(segments, dash, gap, false, 0, 0, 0, 0);

        /// <summary>Extra pixels around the viewport still dashed, so dashes at the edge are not cut short.</summary>
        internal const double ClipMarginPx = 32;

        /// <summary>
        /// <see cref="Dashes(IReadOnlyList{(Vector2, Vector2)}, double, double)"/> limited to the viewport
        /// [0, <paramref name="viewWidth"/>] x [0, <paramref name="viewHeight"/>] plus <see cref="ClipMarginPx"/>, so the
        /// work and memory stay bounded however far off screen the segments reach (zoomed in close on a ship).
        /// </summary>
        internal static List<(Vector2 a, Vector2 b)> Dashes(IReadOnlyList<(Vector2 a, Vector2 b)> segments, double dash, double gap, double viewWidth, double viewHeight)
        {
            if (!(viewWidth > 0) || !(viewHeight > 0) || !double.IsFinite(viewWidth) || !double.IsFinite(viewHeight))
                return new List<(Vector2 a, Vector2 b)>();
            return DashesCore(segments, dash, gap, true, -ClipMarginPx, -ClipMarginPx, viewWidth + ClipMarginPx, viewHeight + ClipMarginPx);
        }

        static List<(Vector2 a, Vector2 b)> DashesCore(IReadOnlyList<(Vector2 a, Vector2 b)> segments, double dash, double gap,
            bool clip, double clipLeft, double clipTop, double clipRight, double clipBottom)
        {
            var result = new List<(Vector2 a, Vector2 b)>();
            if (!(dash > 0) || !(gap >= 0))
                return result;
            double period = dash + gap;
            double phase = 0; // distance into the current dash+gap period
            foreach (var (a, b) in segments)
            {
                var d = b - a;
                double length = d.Length();
                if (!(length > 0) || !double.IsFinite(length))
                    continue;
                double s = 0;
                double endS = length;
                if (clip)
                {
                    // Only the part inside the viewport (plus a margin) is dashed. Zoomed in on a ship, a projected
                    // segment can be billions of pixels long; dashing all of it allocated gigabytes and the game was
                    // killed for running out of memory. The dash phase still follows the whole segment, so the pattern
                    // is the same as if the off-screen part had been dashed too.
                    if (!ClipRange(a, d, clipLeft, clipTop, clipRight, clipBottom, out double t0, out double t1))
                    {
                        phase = Wrap(phase + length, period);
                        continue;
                    }
                    if (t0 > 0)
                    {
                        s = t0 * length;
                        phase = Wrap(phase + s, period);
                    }
                    endS = t1 * length;
                }
                while (s < endS)
                {
                    if (phase < dash)
                    {
                        double end = Math.Min(endS, s + (dash - phase));
                        result.Add((a + d * (s / length), a + d * (end / length)));
                        phase += Math.Max(0, end - s);
                        if (!(end > s))
                        {
                            // Floating-point stall: the rest of this dash is shorter than the spacing of doubles at s (phase
                            // landed a hair under its end). Stepping s alone left phase unchanged, so every later step stalled
                            // too and piled up dashes until the game ran out of memory. End this dash instead.
                            end = Math.BitIncrement(s);
                            phase = dash;
                        }
                        s = end;
                    }
                    else
                    {
                        double end = Math.Min(endS, s + (period - phase));
                        phase += Math.Max(0, end - s);
                        if (!(end > s))
                        {
                            // Floating-point stall: the rest of this gap is shorter than the spacing of doubles at s (phase
                            // landed a hair under its end). Stepping s alone left phase unchanged, so every later step stalled
                            // too and piled up dashes until the game ran out of memory. End this gap instead.
                            end = Math.BitIncrement(s);
                            phase = period;
                        }
                        s = end;
                    }
                    if (phase >= period)
                        phase -= period;
                }
                if (clip && endS < length)
                    phase = Wrap(phase + (length - endS), period);
            }
            return result;
        }

        static double Wrap(double phase, double period)
        {
            double w = phase % period;
            return w < 0 ? w + period : w;
        }

        /// <summary>
        /// Liang-Barsky: the part of the segment <paramref name="a"/> + t * <paramref name="d"/>, t in [0, 1], inside the
        /// rectangle, as a parameter range. False when none of it is inside or the input is not finite.
        /// </summary>
        static bool ClipRange(Vector2 a, Vector2 d, double left, double top, double right, double bottom, out double t0, out double t1)
        {
            t0 = 0;
            t1 = 1;
            if (!double.IsFinite(a.X) || !double.IsFinite(a.Y) || !double.IsFinite(d.X) || !double.IsFinite(d.Y))
                return false;
            return Edge(-d.X, a.X - left, ref t0, ref t1)
                && Edge(d.X, right - a.X, ref t0, ref t1)
                && Edge(-d.Y, a.Y - top, ref t0, ref t1)
                && Edge(d.Y, bottom - a.Y, ref t0, ref t1)
                && t0 <= t1;
        }

        static bool Edge(double p, double q, ref double t0, ref double t1)
        {
            if (p == 0)
                return q >= 0;
            double r = q / p;
            if (p < 0)
            {
                if (r > t1) return false;
                if (r > t0) t0 = r;
            }
            else
            {
                if (r < t0) return false;
                if (r < t1) t1 = r;
            }
            return true;
        }
    }
}
