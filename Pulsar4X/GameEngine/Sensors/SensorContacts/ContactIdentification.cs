using System;

namespace Pulsar4X.Sensors
{
    /// <summary>
    /// How much a contact gives away (docs/plans/sensor-rework.md, "What quality should do" and "Size and resolution"):
    /// strength says where, quality what, resolution how many and which parts.
    /// </summary>
    public enum ContactIdLevel
    {
        /// <summary>A point of light: bearing and brightness. "Unknown object".</summary>
        Blip = 0,
        /// <summary>Its size, from the elements it covers or its brightness: "Object, about 40 m".</summary>
        Size = 1,
        /// <summary>Its kind and hull class, a mass estimate: "Ship, frigate-class".</summary>
        Class = 2,
        /// <summary>Its design and components.</summary>
        Identified = 3,
    }

    /// <summary>
    /// The identification ladder for contacts, the ship counterpart of the body ladder. A level needs both the quality
    /// (triangle model: how well the band matches the signal's shape) and the resolution elements n across the target;
    /// a strong signal (SNR) makes up for one missing step of resolution (brightness and spectrum stand in for shape).
    /// Strength alone still decides detection, targeting and fire: this only decides what the player is told.
    /// </summary>
    public static class ContactIdentification
    {
        /// <summary>Quality for <see cref="ContactIdLevel.Size"/>, <see cref="ContactIdLevel.Class"/>, <see cref="ContactIdLevel.Identified"/>.</summary>
        public const float SizeQuality = 0.2f, ClassQuality = 0.5f, IdentifiedQuality = 0.8f;

        /// <summary>Resolution elements for <see cref="ContactIdLevel.Size"/>, <see cref="ContactIdLevel.Class"/>, <see cref="ContactIdLevel.Identified"/>.</summary>
        public const double SizeElements = 1, ClassElements = 3, IdentifiedElements = 30;

        /// <summary>A signal this many times its threshold lifts the resolution step by one.</summary>
        public const double StrongSignalToNoise = 100;

        /// <summary>The level a detection of <paramref name="quality"/>, <paramref name="elements"/> and <paramref name="snr"/> supports.</summary>
        public static ContactIdLevel LevelFor(double quality, double elements, double snr)
        {
            int byQuality = quality >= IdentifiedQuality ? 3 : quality >= ClassQuality ? 2 : quality >= SizeQuality ? 1 : 0;
            int byResolution = elements >= IdentifiedElements ? 3 : elements >= ClassElements ? 2 : elements >= SizeElements ? 1 : 0;
            if (snr >= StrongSignalToNoise)
                byResolution = Math.Min(3, byResolution + 1);
            return (ContactIdLevel)Math.Min(byQuality, byResolution);
        }

        /// <summary>
        /// Relative error, 0-1, of a mass, thrust or speed estimate: wide (±50 %) at low quality and SNR, tightening as both
        /// rise. ±(0.5 (1 - q) + 0.5 / √SNR), at least 1 %.
        /// </summary>
        public static double RelativeError(double quality, double snr)
        {
            double q = Math.Clamp(quality, 0, 1);
            double noise = snr > 1 ? 1 / Math.Sqrt(snr) : 1;
            return Math.Clamp(0.5 * (1 - q) + 0.5 * noise, 0.01, 1);
        }

        /// <summary>Range error, relative: an echo or triangulation knows it well; a single passive bearing barely.</summary>
        public static double RangeRelativeError(bool rangeKnown, double snr)
        {
            if (rangeKnown)
                return Math.Clamp(0.01 / Math.Sqrt(Math.Max(1, snr)), 1e-5, 0.01);
            return Math.Clamp(1 / Math.Sqrt(Math.Max(1, snr)), 0.1, 1);
        }

        /// <summary>A name for the contact at its level: "Unknown object", "Object, ~40 m", the class, or its own name.</summary>
        public static string Label(ContactIdLevel level, string kind, double size_m, string className, string name)
        {
            switch (level)
            {
                case ContactIdLevel.Blip:
                    return "Unknown object";
                case ContactIdLevel.Size:
                    return $"Object, ~{RoundSize(size_m)} m";
                case ContactIdLevel.Class:
                    return className.Length > 0 ? $"{kind}, {className} class" : $"{kind}, ~{RoundSize(size_m)} m";
                default:
                    return name;
            }
        }

        /// <summary>Two significant figures.</summary>
        static string RoundSize(double size_m)
        {
            if (!(size_m > 0))
                return "?";
            double magnitude = Math.Pow(10, Math.Floor(Math.Log10(size_m)) - 1);
            return (Math.Round(size_m / magnitude) * magnitude).ToString("N0");
        }
    }
}
