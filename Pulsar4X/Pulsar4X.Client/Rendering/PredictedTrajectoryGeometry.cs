using System;
using System.Collections.Generic;
using Pulsar4X.Api;
using Pulsar4X.Orbital;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// Pure geometry for the selected ship's predicted trajectory (<see cref="PredictedTrajectoryView"/>): points along each
    /// leg's conic in world metres, the crossing markers' points, and the dashes of a later leg in screen space.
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

        /// <summary>The crossing's point in world metres: <paramref name="anchorAbsoluteM"/> plus its offset.</summary>
        internal static Vector3 CrossingWorldPoint(SoiCrossingView crossing, Vector3 anchorAbsoluteM)
            => anchorAbsoluteM + ToVector3(crossing.AnchorOffsetM);

        internal static Vector3 ToVector3(Vec3 v) => new(v.X, v.Y, v.Z);

        /// <summary>
        /// Cuts screen segments into dashes of <paramref name="dash"/> pixels with <paramref name="gap"/> pixels between,
        /// the pattern carried on from one segment to the next so it does not restart at every point.
        /// </summary>
        internal static List<(Vector2 a, Vector2 b)> Dashes(IReadOnlyList<(Vector2 a, Vector2 b)> segments, double dash, double gap)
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
                while (s < length)
                {
                    if (phase < dash)
                    {
                        double end = Math.Min(length, s + (dash - phase));
                        result.Add((a + d * (s / length), a + d * (end / length)));
                        phase += end - s;
                        s = end;
                    }
                    else
                    {
                        double end = Math.Min(length, s + (period - phase));
                        phase += end - s;
                        s = end;
                    }
                    if (phase >= period)
                        phase -= period;
                }
            }
            return result;
        }
    }
}
