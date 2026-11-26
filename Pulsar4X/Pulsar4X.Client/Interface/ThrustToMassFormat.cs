using System;
using System.Globalization;

namespace Pulsar4X.Client;

/// <summary>
/// Formats small numeric values so they stay readable instead of rounding to 0.
/// Values below 0.01 use 3-significant-figure scientific notation; larger values
/// keep <see cref="Styles.DecimalFormat"/>. Used for thrust-to-mass (m/s²) and
/// for component-designer stats that have no Stringify unit helper.
/// </summary>
public static class ThrustToMassFormat
{
    /// <summary>Below this, <see cref="Styles.DecimalFormat"/> rounds to 0 or 0.01. 0.01 itself stays in decimal form.</summary>
    public const double ScientificBelow = 0.01;

    public static string Format(double value)
    {
        if (!double.IsFinite(value))
            return value.ToString(Styles.DecimalFormat);
        if (value == 0)
            return 0d.ToString(Styles.DecimalFormat);
        if (Math.Abs(value) >= ScientificBelow)
            return value.ToString(Styles.DecimalFormat);
        return value.ToString("0.00e-0", CultureInfo.InvariantCulture);
    }
}
