using System;

namespace Pulsar4X.Components
{
    /// <summary>
    /// The rules for an uncovered stretch (gapMin to gapMax) inside a GuiSelectionMinMaxRange track, such as the
    /// wavelengths between the infrared detectors and radio before Bolometers. A handle may not sit inside it, and
    /// the band may not span it: the band lies wholly below gapMin or wholly above gapMax. There is no gap when
    /// gapMax is not above gapMin. The designer slider and the server's design check both use these.
    /// </summary>
    public static class RangeGap
    {
        public static bool IsOpen(double gapMin, double gapMax)
        {
            return gapMax > gapMin;
        }

        /// <summary>
        /// A value strictly inside the gap moves to the nearer edge (nearer by ratio on a log track, by difference
        /// otherwise). Any other value is returned as it is.
        /// </summary>
        public static double SnapOutOfGap(double value, double gapMin, double gapMax, bool logScale)
        {
            if (!IsOpen(gapMin, gapMax) || value <= gapMin || value >= gapMax)
                return value;
            bool nearerLow = logScale && gapMin > 0
                ? value / gapMin < gapMax / value
                : value - gapMin < gapMax - value;
            return nearerLow ? gapMin : gapMax;
        }

        /// <summary>
        /// A new lower edge for a band whose upper edge stays at high: out of the gap, and not below the gap when
        /// the upper edge is above it.
        /// </summary>
        public static double ClampLow(double newLow, double high, double gapMin, double gapMax, bool logScale)
        {
            if (!IsOpen(gapMin, gapMax))
                return newLow;
            newLow = SnapOutOfGap(newLow, gapMin, gapMax, logScale);
            if (high > gapMin && newLow < gapMax)
                newLow = gapMax;
            return newLow;
        }

        /// <summary>
        /// A new upper edge for a band whose lower edge stays at low: out of the gap, and not above the gap when
        /// the lower edge is below it.
        /// </summary>
        public static double ClampHigh(double newHigh, double low, double gapMin, double gapMax, bool logScale)
        {
            if (!IsOpen(gapMin, gapMax))
                return newHigh;
            newHigh = SnapOutOfGap(newHigh, gapMin, gapMax, logScale);
            if (low < gapMax && newHigh > gapMin)
                newHigh = gapMin;
            return newHigh;
        }

        /// <summary>
        /// The shift to apply to a whole band (low to high) asked to move by delta. A band that would touch the gap
        /// jumps to sit against the edge on the side its middle has reached (the gap's middle by ratio on a log
        /// track), keeping its width.
        /// </summary>
        public static double ShiftDelta(double low, double high, double delta, double gapMin, double gapMax, bool logScale)
        {
            if (!IsOpen(gapMin, gapMax))
                return delta;
            double newLow = low + delta;
            double newHigh = high + delta;
            if (newHigh <= gapMin || newLow >= gapMax)
                return delta;
            double width = high - low;
            double bandMiddle = (newLow + newHigh) / 2;
            double gapMiddle = logScale && gapMin > 0 ? Math.Sqrt(gapMin * gapMax) : (gapMin + gapMax) / 2;
            return bandMiddle >= gapMiddle ? gapMax - low : gapMin - width - low;
        }

        /// <summary>Why a band breaks the rules, or null when it keeps them.</summary>
        public static string? Problem(double low, double high, double gapMin, double gapMax)
        {
            if (!IsOpen(gapMin, gapMax))
                return null;
            if (low > gapMin && low < gapMax)
                return "its lower edge lies in the uncovered stretch";
            if (high > gapMin && high < gapMax)
                return "its upper edge lies in the uncovered stretch";
            if (low <= gapMin && high >= gapMax)
                return "it spans the uncovered stretch";
            return null;
        }
    }
}
