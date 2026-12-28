using System.Globalization;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>How a star's facts read, shared by its map tooltip and its card. No ImGui, so it is tested.</summary>
public static class StarText
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>"G2 V" for a main-sequence star, "K1-III, Orange giant" or "PSR, Pulsar" for one with a kind of its own.</summary>
    public static string Kind(StarView star)
        => star.TypeDescription.Length > 0
            ? star.SpectralClass + ", " + star.TypeDescription
            : star.SpectralType + star.SpectralSubDivision.ToString(Inv) + " " + star.LuminosityClass;

    /// <summary>A luminosity, Sun = 1: three decimals, or two figures in powers of ten for a very faint star, not "0".</summary>
    public static string Luminosity(double luminosity)
    {
        if (!(luminosity > 0))
            return "none";
        if (luminosity < 0.001)
            return luminosity.ToString("0.#E+0", Inv);
        return luminosity.ToString(luminosity < 1000 ? "0.###" : "#,##0", Inv);
    }

    /// <summary>"0.03 to 0.05 AU", three decimals for the close zones of faint stars; "none" for a neutron star or black hole.</summary>
    public static string HabitableZone(StarView star)
    {
        if (!star.HasHabitableZone)
            return "none";
        string format = star.MaxHabitableRadiusAu < 0.1 ? "0.####" : "0.##";
        return star.MinHabitableRadiusAu.ToString(format, Inv) + " to " + star.MaxHabitableRadiusAu.ToString(format, Inv) + " AU";
    }

    /// <summary>"5.4 ms" or "1.3 s" a turn.</summary>
    public static string Spin(double period_s)
        => (period_s < 1 ? (period_s * 1000).ToString("0.#", Inv) + " ms" : period_s.ToString("0.#", Inv) + " s") + " a turn";
}
