using System;
using System.Collections.Generic;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>Where a new hull's launch from a colony yard and pad is (<see cref="HullLaunchFlight.Pose"/>, <see cref="HullLaunchFlight.SequencePose"/>).</summary>
    public enum HullLaunchStage
    {
        /// <summary>Rolling horizontally on a transporter from the shipyard slipway along the crawlerway to the launchpad.</summary>
        Rollout,
        /// <summary>On the launchpad, tilting from horizontal to vertical as the boosters lock in.</summary>
        Erect,
        /// <summary>On the pad, the boosters lighting.</summary>
        Ignition,
        /// <summary>Climbing straight up on all its boosters.</summary>
        Climb,
        /// <summary>The boosters gone, the hull climbing and pitching over on its own engines.</summary>
        Separated,
    }

    /// <summary>
    /// One strap-on booster of a hull launch, in the pad's frame (metres, +Z up from the pad, +X downrange): its middle, its nose
    /// (unit), whether it is still <paramref name="Attached"/>, its engines' <paramref name="Thrust"/> (0..1), the length of its plume
    /// (<paramref name="PlumeM"/>) and how solidly it is drawn.
    /// </summary>
    public readonly record struct LaunchBooster((double X, double Y, double Z) At, (double X, double Y, double Z) Heading, bool Attached,
        double Thrust, double PlumeM, double Alpha);

    /// <summary>
    /// A hull launch at one moment, in the pad's frame: the hull's middle and nose, the <see cref="Stage"/>, its own engines'
    /// <see cref="Thrust"/> (0..1) and its boosters.
    /// </summary>
    public readonly record struct HullLaunchPose((double X, double Y, double Z) At, (double X, double Y, double Z) Heading,
        HullLaunchStage Stage, double Thrust, IReadOnlyList<LaunchBooster> Boosters);

    /// <summary>
    /// One moment of the full yard-to-orbit launch sequence in colony coordinates (metres: East, North, Up): the hull's centre,
    /// unit nose heading, unit dorsal-up axis, current <see cref="Stage"/>, main engine <see cref="Thrust"/>, boosters (in the pad frame
    /// once on the pad), and the flight sub-phase (0 during rollout/erect, 0..1 from ignition to burnout).
    /// </summary>
    public readonly record struct HullSequencePose(
        (double EastM, double NorthM, double UpM) At,
        (double EastM, double NorthM, double UpM) Heading,
        (double EastM, double NorthM, double UpM) Up,
        HullLaunchStage Stage,
        double Thrust,
        IReadOnlyList<LaunchBooster> Boosters,
        double FlightPhase);

    /// <summary>
    /// A finished hull moved from its shipyard slipway to a spaceport launchpad and launched to orbit: horizontal rollout along a
    /// smoothed crawlerway path, vertical erection on the pad, booster ignition, straight climb, booster separation, and downrange
    /// pitchover over open country. Pure: phase 0..1 and the hull's size give the pose.
    /// </summary>
    public static class HullLaunchFlight
    {
        /// <summary>Share of the full sequence spent rolling from the shipyard slipway to the launchpad.</summary>
        public const double RolloutShare = 0.24;

        /// <summary>Share of the full sequence spent erecting the hull from horizontal to vertical on the pad.</summary>
        public const double ErectShare = 0.10;

        /// <summary>Combined share of the full sequence before booster ignition starts.</summary>
        public const double TransferShare = RolloutShare + ErectShare;

        /// <summary>Phase of the vertical flight (<see cref="Pose"/>) at which the boosters are lit and the hull leaves the pad.</summary>
        public const double IgnitionShare = 0.08;

        /// <summary>Phase of the vertical flight at which the boosters separate.</summary>
        public const double SeparationShare = 0.4;

        /// <summary>Share of the time after separation over which a booster's engines die.</summary>
        public const double BurnoutShare = 0.05;

        /// <summary>Share of the time after separation over which a booster fades from view.</summary>
        public const double FadeShare = 0.6;

        /// <summary>Height at the end of the flight, in hull lengths.</summary>
        public const double ClimbLengths = 40;

        /// <summary>A booster's length and radius, in hull lengths.</summary>
        public const double BoosterLengths = 0.7, BoosterRadiusLengths = 0.06;

        /// <summary>A plume's length at full thrust on the pad, in booster lengths; it grows to twice that as the air thins.</summary>
        public const double PlumeLengths = 1.2;

        /// <summary>How far downrange the hull has pitched over at the end, in radians from straight up.</summary>
        public const double PitchRad = 60 * Math.PI / 180;

        /// <summary>Boosters round a hull of <paramref name="lengthM"/>: four, six from 100 m, eight from 200 m.</summary>
        public static int BoosterCount(double lengthM) => lengthM >= 200 ? 8 : lengthM >= 100 ? 6 : 4;

        /// <summary>
        /// The pose at <paramref name="phase"/> (0..1) of the vertical-to-orbit flight of a hull <paramref name="lengthM"/> long and
        /// <paramref name="radiusM"/> round, standing nose up on the pad at the origin.
        /// </summary>
        public static HullLaunchPose Pose(double phase, double lengthM, double radiusM)
        {
            double p = Math.Clamp(phase, 0, 1);
            double top = ClimbLengths * lengthM;
            double climb = Math.Clamp((p - IgnitionShare) / (1 - IgnitionShare), 0, 1);
            double sep = (SeparationShare - IgnitionShare) / (1 - IgnitionShare);
            double after = Math.Clamp((p - SeparationShare) / (1 - SeparationShare), 0, 1);

            // Up as climb², pitched over downrange after separation.
            double height = top * climb * climb;
            double pitch = PitchRad * after * after;
            double downrange = top * 0.4 * after * after * after;
            var heading = (Math.Sin(pitch), 0.0, Math.Cos(pitch));
            var at = (downrange, 0.0, lengthM / 2 + height);
            var stage = p < IgnitionShare ? HullLaunchStage.Ignition : p < SeparationShare ? HullLaunchStage.Climb : HullLaunchStage.Separated;
            double lit = Math.Clamp(p / IgnitionShare, 0, 1);
            double thrust = stage == HullLaunchStage.Separated ? 1 : lit;

            int count = BoosterCount(lengthM);
            double boosterM = BoosterLengths * lengthM;
            double ring = radiusM + BoosterRadiusLengths * lengthM;
            double airThin = 1 + Math.Min(1, height / top * 4);
            double sepHeight = top * sep * sep;
            var boosters = new LaunchBooster[count];
            for (int i = 0; i < count; i++)
            {
                double angle = 2 * Math.PI * i / count;
                var outward = (Math.Cos(angle), Math.Sin(angle));
                if (stage != HullLaunchStage.Separated)
                {
                    var on = (outward.Item1 * ring, outward.Item2 * ring, boosterM / 2 + height);
                    boosters[i] = new LaunchBooster(on, (0, 0, 1), true, lit, lit * PlumeLengths * boosterM * airThin, 1);
                    continue;
                }
                // Pushed out, coasting up a little, then falling; tumbling outward as it goes.
                double push = ring + lengthM * (0.5 * after + 3 * after * after);
                double z = boosterM / 2 + sepHeight * (1 + 0.15 * after - 1.4 * after * after);
                double tilt = Math.Min(Math.PI / 2, 4 * after);
                var nose = (outward.Item1 * Math.Sin(tilt), outward.Item2 * Math.Sin(tilt), Math.Cos(tilt));
                double burn = Math.Max(0, 1 - after / BurnoutShare);
                boosters[i] = new LaunchBooster((outward.Item1 * push, outward.Item2 * push, Math.Max(boosterM / 2, z)), nose, false,
                    burn, burn * PlumeLengths * boosterM * airThin, Math.Max(0, 1 - after / FadeShare));
            }
            return new HullLaunchPose(at, heading, stage, thrust, boosters);
        }

        /// <summary>
        /// Smoothed ground crawlerway from the shipyard slipway (<paramref name="yard"/>, exiting along <paramref name="yardExitHeadingRad"/>
        /// for <paramref name="yardClearM"/> to clear the gantries) onto the complex's service road and across the spaceport apron onto
        /// <paramref name="pad"/>, aligned with <paramref name="downrangeRad"/> (outward over open country).
        /// </summary>
        public static IReadOnlyList<(double EastM, double NorthM)> TransferPath(
            (double EastM, double NorthM) yard,
            double yardExitHeadingRad,
            double yardClearM,
            (double EastM, double NorthM) pad,
            double downrangeRad)
        {
            double dx = pad.EastM - yard.EastM, dy = pad.NorthM - yard.NorthM;
            if (dx * dx + dy * dy < 1)
                return new[] { yard, pad };

            double ex = Math.Cos(yardExitHeadingRad), ey = Math.Sin(yardExitHeadingRad);
            double clear = Math.Max(20, yardClearM);
            // Item 74: a pad straight ahead of the slipway exit, close by (Pad 0), is reached by a straight rollout.
            double ahead = dx * ex + dy * ey;
            double sideways = Math.Abs(dx * ey - dy * ex);
            if (ahead > 0 && sideways < 25)
                return SmoothCorners(new List<(double EastM, double NorthM)> { yard, pad }, 24);
            // Item 74: Pad 0 stands just outside the slipway exit, so for any other pad the hull rolls out of the exit,
            // turns beside Pad 0 on the side the target pad lies, and goes on to that pad without crossing Pad 0.
            double mouth = Math.Max(20, clear * 0.375 / 0.52 + 8);
            var p1 = (yard.EastM + ex * mouth, yard.NorthM + ey * mouth);
            const double padRadius = 46;
            double pad0Ahead = mouth - 8 + 18 + padRadius;
            var pad0 = (yard.EastM + ex * pad0Ahead, yard.NorthM + ey * pad0Ahead);
            // Left normal of the exit direction.
            double nx = -ey, ny = ex;
            // The other pads stand on the outward side of Pad 0, so the hull turns that way whichever side of the exit line the target lies on.
            double ox = Math.Cos(downrangeRad), oy = Math.Sin(downrangeRad);
            double side = nx * ox + ny * oy;
            double off = (side >= 0 ? 1 : -1) * (padRadius + 34);
            var via = (pad0.Item1 + nx * off, pad0.Item2 + ny * off);
            // Turn aside as soon as the hull is out of the exit, so it does not run onto Pad 0 before turning.
            var side0 = (p1.Item1 + nx * off, p1.Item2 + ny * off);
            var corners = new List<(double EastM, double NorthM)> { yard, p1, side0, via };
            corners.Add(pad);
            return SmoothCorners(corners, 24);
        }

        /// <summary>
        /// The full end-to-end launch pose at <paramref name="phase"/> (0..1): horizontal rollout along <paramref name="path"/>,
        /// erection to vertical on the pad, then ignition, climb, booster separation and downrange pitchover along <paramref name="downrangeRad"/>.
        /// </summary>
        public static HullSequencePose SequencePose(
            double phase,
            double lengthM,
            double radiusM,
            double groundUpM,
            IReadOnlyList<(double EastM, double NorthM)> path,
            double downrangeRad)
        {
            double p = Math.Clamp(phase, 0, 1);
            (double EastM, double NorthM) pad = path.Count > 0 ? path[^1] : (0.0, 0.0);
            double dx = Math.Cos(downrangeRad), dy = Math.Sin(downrangeRad);
            // Side axis: right-handed with downrange and +Z up -> (-dy, dx, 0).
            var side = (-dy, dx, 0.0);

            if (p < RolloutShare && path.Count >= 2)
            {
                double u = SmoothStep(p / RolloutShare);
                var (at2, tan) = SamplePath(path, u);
                return new HullSequencePose(
                    (at2.EastM, at2.NorthM, groundUpM + radiusM),
                    (tan.X, tan.Y, 0),
                    (0, 0, 1),
                    HullLaunchStage.Rollout,
                    0,
                    Array.Empty<LaunchBooster>(),
                    0);
            }

            if (p < TransferShare)
            {
                double t = SmoothStep((p - RolloutShare) / ErectShare);
                var approach = path.Count >= 2 ? SamplePath(path, 1).Tangent : (X: dx, Y: dy);
                double pitch = t * (Math.PI / 2);
                double cp = Math.Cos(pitch), sp = Math.Sin(pitch);
                var heading = (approach.X * cp, approach.Y * cp, sp);
                // Dorsal up tilts back from +Z toward -approach as the nose pitches up to +Z.
                var up = (-approach.X * sp, -approach.Y * sp, cp);
                double centreZ = radiusM + (lengthM / 2 - radiusM) * sp;

                int count = BoosterCount(lengthM);
                double boosterM = BoosterLengths * lengthM;
                double ring = radiusM + BoosterRadiusLengths * lengthM;
                var boosters = new LaunchBooster[count];
                for (int i = 0; i < count; i++)
                {
                    double angle = 2 * Math.PI * i / count;
                    boosters[i] = new LaunchBooster((Math.Cos(angle) * ring, Math.Sin(angle) * ring, boosterM / 2), (0, 0, 1), true, 0, 0, t);
                }
                return new HullSequencePose(
                    (pad.EastM, pad.NorthM, groundUpM + centreZ),
                    heading,
                    up,
                    HullLaunchStage.Erect,
                    0,
                    boosters,
                    0);
            }

            double flightPhase = (p - TransferShare) / (1 - TransferShare);
            var flight = Pose(flightPhase, lengthM, radiusM);
            var worldAt = (pad.EastM + dx * flight.At.X + side.Item1 * flight.At.Y,
                pad.NorthM + dy * flight.At.X + side.Item2 * flight.At.Y,
                groundUpM + flight.At.Z);
            var worldHeading = (dx * flight.Heading.X + side.Item1 * flight.Heading.Y,
                dy * flight.Heading.X + side.Item2 * flight.Heading.Y,
                flight.Heading.Z);
            return new HullSequencePose(worldAt, worldHeading, side, flight.Stage, flight.Thrust, flight.Boosters, flightPhase);
        }

        static double SmoothStep(double x)
        {
            x = Math.Clamp(x, 0, 1);
            return x * x * (3 - 2 * x);
        }

        static double Dist((double EastM, double NorthM) a, (double EastM, double NorthM) b)
            => Math.Sqrt((b.EastM - a.EastM) * (b.EastM - a.EastM) + (b.NorthM - a.NorthM) * (b.NorthM - a.NorthM));

        static List<(double EastM, double NorthM)> SmoothCorners(List<(double EastM, double NorthM)> pts, double filletM)
        {
            if (pts.Count < 3)
                return pts;
            var outPts = new List<(double EastM, double NorthM)> { pts[0] };
            const int Steps = 5;
            for (int i = 1; i < pts.Count - 1; i++)
            {
                var prev = pts[i - 1];
                var cur = pts[i];
                var next = pts[i + 1];
                double d1 = Dist(prev, cur), d2 = Dist(cur, next);
                if (d1 < 1e-6 || d2 < 1e-6)
                    continue;
                double r = Math.Min(filletM, 0.4 * Math.Min(d1, d2));
                var a = (cur.EastM + (prev.EastM - cur.EastM) * (r / d1), cur.NorthM + (prev.NorthM - cur.NorthM) * (r / d1));
                var b = (cur.EastM + (next.EastM - cur.EastM) * (r / d2), cur.NorthM + (next.NorthM - cur.NorthM) * (r / d2));
                for (int k = 0; k <= Steps; k++)
                {
                    double t = k / (double)Steps, u = 1 - t;
                    outPts.Add((u * u * a.Item1 + 2 * u * t * cur.EastM + t * t * b.Item1,
                        u * u * a.Item2 + 2 * u * t * cur.NorthM + t * t * b.Item2));
                }
            }
            outPts.Add(pts[^1]);
            return outPts;
        }

        static ((double EastM, double NorthM) Point, (double X, double Y) Tangent) SamplePath(IReadOnlyList<(double EastM, double NorthM)> path, double u)
        {
            double total = 0;
            for (int i = 0; i + 1 < path.Count; i++)
                total += Dist(path[i], path[i + 1]);
            if (total < 1e-9)
                return (path[0], (1, 0));
            double target = Math.Clamp(u, 0, 1) * total;
            double acc = 0;
            for (int i = 0; i + 1 < path.Count; i++)
            {
                double len = Dist(path[i], path[i + 1]);
                if (len < 1e-9)
                    continue;
                if (acc + len >= target || i == path.Count - 2)
                {
                    double f = Math.Clamp((target - acc) / len, 0, 1);
                    var a = path[i];
                    var b = path[i + 1];
                    return ((a.EastM + (b.EastM - a.EastM) * f, a.NorthM + (b.NorthM - a.NorthM) * f),
                        ((b.EastM - a.EastM) / len, (b.NorthM - a.NorthM) / len));
                }
                acc += len;
            }
            var lastA = path[^2];
            var lastB = path[^1];
            double lastL = Math.Max(1e-9, Dist(lastA, lastB));
            return (lastB, ((lastB.EastM - lastA.EastM) / lastL, (lastB.NorthM - lastA.NorthM) / lastL));
        }
    }
}
