using System;
using Pulsar4X.Orbital;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// How the kinds of star differ on the map: their colour, a pulsar's turning beams, and a black hole's dark core and ring.
    /// Sizes and angles only, no SDL, so it is tested.
    /// </summary>
    public static class StarLook
    {
        // StarView.SpectralTypeIndex, the engine's SpectralType.
        public const int M = 6, WhiteDwarf = 7, Carbon = 8, BrownDwarfL = 9, BrownDwarfT = 10, BrownDwarfY = 11, WolfRayet = 12, NeutronStar = 13, BlackHole = 14;

        /// <summary>
        /// A star's colour: a black body's at its temperature (1,000 to 40,000 K), darkened for brown dwarfs, which barely
        /// glow, and reddened for a carbon star, whose soot takes the blue out of its light.
        /// </summary>
        public static (byte r, byte g, byte b) Colour(double temperature_K, int spectralTypeIndex)
        {
            double t = Math.Clamp(temperature_K, 1000, 40000) / 100;
            double r = t <= 66 ? 255 : 329.698727446 * Math.Pow(t - 60, -0.1332047592);
            double g = t <= 66 ? 99.4708025861 * Math.Log(t) - 161.1195681661 : 288.1221695283 * Math.Pow(t - 60, -0.0755148492);
            double b = t >= 66 ? 255 : t <= 19 ? 0 : 138.5177312231 * Math.Log(t - 10) - 305.0447927307;
            var (kr, kg, kb) = spectralTypeIndex switch
            {
                Carbon => (0.95, 0.45, 0.3),
                BrownDwarfL => (0.8, 0.65, 0.65),
                BrownDwarfT => (0.65, 0.5, 0.65),
                BrownDwarfY => (0.5, 0.4, 0.5),
                _ => (1.0, 1.0, 1.0),
            };
            // A little blue keeps the coolest dwarfs a dull magenta, not the orange of a small red star.
            if (spectralTypeIndex is BrownDwarfT or BrownDwarfY)
                b = Math.Max(b, 90);
            return (Channel(r * kr), Channel(g * kg), Channel(b * kb));

            static byte Channel(double value) => (byte)Math.Clamp(value, 0, 255);
        }

        // ---- Pulsar ----

        /// <summary>
        /// The time a pulsar's beams take to go round on the map, seconds of real time: 1.5 for the fastest to 6 for the slowest.
        /// The true spin is too fast to see, and game time runs at any speed.
        /// </summary>
        public static double ShownPeriod_s(double spinPeriod_s)
        {
            double slow = Math.Clamp((Math.Log10(Math.Max(1e-3, spinPeriod_s)) + 3) / 3.5, 0, 1); // 1 ms: 0, 3 s: 1
            return 1.5 + 4.5 * slow;
        }

        /// <summary>The screen angle of one beam, radians, at a moment of real time; the other is opposite.</summary>
        public static double BeamAngle(double realTime_s, double spinPeriod_s)
        {
            double turns = realTime_s / ShownPeriod_s(spinPeriod_s);
            return 2 * Math.PI * (turns - Math.Floor(turns));
        }

        /// <summary>Half the opening angle a beam is drawn with, radians: its own, but wide enough to see.</summary>
        public static double ShownBeamHalfAngle(double halfAngle_deg) => Math.Clamp(halfAngle_deg, 5, 20) * Math.PI / 180;

        /// <summary>How far a beam reaches from the star's centre, px: past the icon at any zoom, never across the whole map.</summary>
        public static double BeamLength(double drawnRadiusPx) => Math.Min(4 * drawnRadiusPx, drawnRadiusPx + 400);

        // ---- Black hole ----

        /// <summary>
        /// The dark core's radius, px, for an icon drawn at <paramref name="drawnRadiusPx"/>: under half the icon, so that the ring
        /// round it fits in the icon, until the horizon itself is larger on screen.
        /// </summary>
        public static double CoreRadius(double trueRadiusPx, double drawnRadiusPx) => Math.Max(trueRadiusPx, 0.45 * drawnRadiusPx);

        /// <summary>The ring round the core, in core radii: a broad glowing disk, or a thin ring of bent starlight without one.</summary>
        public static (double inner, double outer) Ring(bool hasAccretionDisk) => hasAccretionDisk ? (1.15, 2.2) : (1.0, 1.25);
    }
}
