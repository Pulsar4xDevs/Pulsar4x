using System;

namespace Pulsar4X.Api;

/// <summary>
/// Pure 0..1 progress math for ship-order bars. Returns null when progress
/// cannot be measured. Never invents a number for a zero or invalid total.
/// </summary>
public static class OrderProgress
{
    public static double Clamp01(double value)
    {
        if (!double.IsFinite(value))
            return 0;
        if (value < 0)
            return 0;
        if (value > 1)
            return 1;
        return value;
    }

    /// <summary>
    /// <paramref name="completed"/> / <paramref name="total"/>, clamped to 0..1,
    /// or null when <paramref name="total"/> is not a positive finite number.
    /// </summary>
    public static double? Fraction(double completed, double total)
    {
        if (!double.IsFinite(completed) || !double.IsFinite(total) || total <= 0)
            return null;
        return Clamp01(completed / total);
    }

    public static double? Fraction(long completed, long total)
        => Fraction((double)completed, (double)total);

    /// <summary>
    /// Elapsed time from <paramref name="start"/> to <paramref name="now"/> over
    /// the start..end window, or null when that window is not a positive duration.
    /// </summary>
    public static double? Elapsed(DateTime start, DateTime now, DateTime end)
    {
        double total = (end - start).TotalSeconds;
        if (!double.IsFinite(total) || total <= 0)
            return null;
        return Clamp01((now - start).TotalSeconds / total);
    }
}
