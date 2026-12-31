using System;
using System.Collections.Generic;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>Where a new hull's launch from a colony pad is (<see cref="HullLaunchFlight.Pose"/>).</summary>
    public enum HullLaunchStage
    {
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
    /// A finished hull launched from a colony pad, as the Spaceport's ferry is (<see cref="SpaceportFerryFlight"/>) but with a ring
    /// of strap-on boosters: lit on the pad, a straight climb on all of them, separation (they push out, burn out and fall away), and
    /// the hull climbing on and pitching over downrange. Pure: phase 0..1 and the hull's size give the pose.
    /// </summary>
    public static class HullLaunchFlight
    {
        /// <summary>Phase at which the boosters are lit and the hull leaves the pad.</summary>
        public const double IgnitionShare = 0.08;

        /// <summary>Phase at which the boosters separate.</summary>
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
        /// The pose at <paramref name="phase"/> (0..1) of a hull <paramref name="lengthM"/> long and <paramref name="radiusM"/>
        /// round, standing nose up on the pad at the origin.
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
    }
}
