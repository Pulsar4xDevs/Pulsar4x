using System;
using System.Collections.Generic;

namespace Pulsar4X.Ships.Shapes
{
    /// <summary>
    /// The outline of a <see cref="ZoneOp.Bell"/> zone: a rocket nozzle seen from above, in the zone's own box. The exhaust lip
    /// fills the box's width at its aft edge (zone X). From there the bell narrows along a parabola to a throat near the fore
    /// edge, then a short converging section widens again to the inlet that meets the chamber. Both sides of the throat run in
    /// smoothly (no corner), and the bell flattens out to a near-parallel lip.
    /// </summary>
    public static class BellProfile
    {
        /// <summary>Where the throat is, as a fraction of the zone's length from its aft edge.</summary>
        public const double ThroatAt = 0.85;

        /// <summary>Width of the throat, as a fraction of the zone's width.</summary>
        public const double ThroatWidth = 0.3;

        /// <summary>Width of the inlet at the fore edge, as a fraction of the zone's width.</summary>
        public const double InletWidth = 0.55;

        /// <summary>Stations on the bell, lip to throat inclusive.</summary>
        public const int BellStations = 11;

        /// <summary>Stations on the converging section after the throat, up to the fore edge.</summary>
        public const int InletStations = 4;

        /// <summary>Length of the rounded start of the bell just past the throat, as a fraction of the bell's length.</summary>
        const double Rounding = 0.15;

        /// <summary>Share of the bell's widening that is a straight cone; the rest is the parabola. Keeps the lip from going quite parallel.</summary>
        const double Cone = 0.15;

        /// <summary>
        /// Width of the bell (fraction of the zone's width) at <paramref name="s"/>, 0 at the throat to 1 at the lip. A parabola that
        /// widens fastest just past the throat and flattens towards the lip, with its start rounded so it leaves the throat level.
        /// </summary>
        public static double BellWidth(double s)
        {
            s = Math.Clamp(s, 0, 1);
            double Ramp(double x) => x < Rounding ? x * x / (2 * Rounding) : x - Rounding / 2;
            double f = Ramp(s) / Ramp(1);
            double widen = (1 - Cone) * (1 - (1 - f) * (1 - f)) + Cone * f;
            return ThroatWidth + (1 - ThroatWidth) * widen;
        }

        /// <summary>Width of the converging section at <paramref name="q"/>, 0 at the throat to 1 at the inlet: half a cosine wave, level at both ends.</summary>
        public static double InletWidthAt(double q)
        {
            q = Math.Clamp(q, 0, 1);
            return ThroatWidth + (InletWidth - ThroatWidth) * (1 - Math.Cos(Math.PI * q)) / 2;
        }

        /// <summary>The stations from the lip (Along 0, the aft edge) to the inlet (Along 1, the fore edge), each with the width there.</summary>
        public static IReadOnlyList<(double Along, double Width)> Stations { get; } = BuildStations();

        static List<(double, double)> BuildStations()
        {
            var stations = new List<(double, double)>(BellStations + InletStations);
            for (int i = 0; i < BellStations; i++)
            {
                double along = ThroatAt * i / (BellStations - 1);
                stations.Add((along, BellWidth(1 - along / ThroatAt)));
            }
            for (int i = 1; i <= InletStations; i++)
            {
                double q = (double)i / InletStations;
                stations.Add((ThroatAt + (1 - ThroatAt) * q, InletWidthAt(q)));
            }
            return stations;
        }

        /// <summary>
        /// The outline as points of the zone's box (Along 0 aft edge .. 1 fore edge, Across 0 starboard edge .. 1 port edge),
        /// counter-clockwise with fore to the right and port up: along the starboard side from the lip to the inlet, then back
        /// along the port side. A simple polygon, mirrored about the box's centreline.
        /// </summary>
        public static (double Along, double Across)[] Outline()
        {
            var stations = Stations;
            int n = stations.Count;
            var points = new (double, double)[2 * n];
            for (int i = 0; i < n; i++)
            {
                var (along, width) = stations[i];
                points[i] = (along, 0.5 - width / 2);
                points[2 * n - 1 - i] = (along, 0.5 + width / 2);
            }
            return points;
        }
    }
}
