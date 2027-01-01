namespace Pulsar4X.Api;

/// <summary>A ship's two armour thicknesses as the windows show them.</summary>
public static class ArmorLabel
{
    /// <summary>"13 mm" when the sides are as thick as the top and bottom, "13 mm sides, 4 mm top and bottom" when not, "none" with neither.</summary>
    public static string Of(double sideMm, double topBottomMm)
        => !(sideMm > 0) && !(topBottomMm > 0) ? "none"
            : sideMm == topBottomMm ? $"{sideMm:0.#} mm"
            : $"{sideMm:0.#} mm sides, {topBottomMm:0.#} mm top and bottom";
}
