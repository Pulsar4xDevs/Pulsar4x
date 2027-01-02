using System;

namespace Pulsar4X.Sensors;

/// <summary>
/// Planck's law for a blackbody, the one spectrum shared by the solar panels (<see cref="Pulsar4X.Energy.SolarCellStack"/>)
/// and the sensors. Wavelengths are in nm, temperatures in K.
/// </summary>
public static class BlackbodySpectrum
{
    /// <summary>Planck's second radiation constant, hc / k, in nm K.</summary>
    public const double C2 = 1.438776877e7;

    const double Pi4Over15 = Math.PI * Math.PI * Math.PI * Math.PI / 15;

    /// <summary>The share, per nm, of a blackbody's power at <paramref name="kelvin"/> that is at <paramref name="wavelength_nm"/>.</summary>
    public static double PowerAt(double kelvin, double wavelength_nm)
    {
        if (wavelength_nm <= 0 || kelvin <= 0)
            return 0;
        double x = C2 / (wavelength_nm * kelvin);
        if (x > 700)
            return 0;
        return 15 / (Math.PI * Math.PI * Math.PI * Math.PI) * x * x * x * x / (Math.Exp(x) - 1) / wavelength_nm;
    }

    /// <summary>
    /// The share, 0-1, of a blackbody's power at <paramref name="kelvin"/> at wavelengths shorter than
    /// <paramref name="wavelength_nm"/>. With x = C2 / λT it is 15 / π⁴ × ∫ x³ / (eˣ - 1) dx from x up.
    /// </summary>
    public static double PowerBelow(double kelvin, double wavelength_nm)
    {
        if (wavelength_nm <= 0 || kelvin <= 0)
            return 0;
        double x = C2 / (wavelength_nm * kelvin);
        double integral;
        if (x < 1)
        {
            // The whole integral, π⁴ / 15, less the start of it from the power series of x³ / (eˣ - 1).
            double x2 = x * x, x3 = x2 * x;
            integral = Math.PI * Math.PI * Math.PI * Math.PI / 15
                - (x3 / 3 - x2 * x2 / 8 + x3 * x2 / 60 - x3 * x2 * x2 / 5040 + x3 * x3 * x3 / 272160 - x3 * x3 * x3 * x2 * x / 13305600);
        }
        else
        {
            integral = 0;
            double e = Math.Exp(-x), power = e;
            for (int n = 1; power > 1e-17 && n < 60; n++, power *= e)
            {
                double n2 = (double)n * n;
                integral += power * (x * x * x / n + 3 * x * x / n2 + 6 * x / (n2 * n) + 6 / (n2 * n2));
            }
        }
        return Math.Clamp(integral / Pi4Over15, 0, 1);
    }

    /// <summary>The share, 0-1, of a blackbody's power at <paramref name="kelvin"/> between two wavelengths.</summary>
    public static double PowerBetween(double kelvin, double min_nm, double max_nm)
        => max_nm <= min_nm ? 0 : Math.Max(0, PowerBelow(kelvin, max_nm) - PowerBelow(kelvin, min_nm));

    /// <summary>
    /// The share of a blackbody's photons at <paramref name="kelvin"/>, counted as ∫ spectrum × λ dλ, at wavelengths shorter
    /// than <paramref name="wavelength_nm"/>, for 1 W of its light (nm). With x = C2 / λT it is C2 / T × 15 / π⁴ × ∫ x² / (eˣ - 1) dx from x up.
    /// </summary>
    public static double PhotonsBelow(double kelvin, double wavelength_nm)
    {
        if (wavelength_nm <= 0)
            return 0;
        double x = C2 / (wavelength_nm * kelvin);
        double integral;
        if (x < 1)
        {
            // The whole integral, 2 ζ(3), less the start of it from the power series.
            double x2 = x * x;
            integral = 2.404113806319189 - x2 * (0.5 - x / 6 + x2 * (1 / 48.0 - x2 * (1 / 4320.0 - x2 / 241920)));
        }
        else
        {
            integral = 0;
            double e = Math.Exp(-x), power = e;
            for (int n = 1; power > 1e-15 && n < 40; n++, power *= e)
                integral += power * (x * x / n + 2 * x / (n * n) + 2.0 / (n * n * n));
        }
        return C2 / kelvin * (15 / (Math.PI * Math.PI * Math.PI * Math.PI)) * integral;
    }
}
