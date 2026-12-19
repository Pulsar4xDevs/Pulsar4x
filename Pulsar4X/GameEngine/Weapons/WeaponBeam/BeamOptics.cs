using System;

namespace Pulsar4X.Weapons;

/// <summary>
/// Diffraction-limited spot size of a laser over range. Pure, deterministic maths; SI units except wavelengths, which
/// are nanometres as everywhere else in Pulsar.
/// <para><b>Conventions.</b> Every size here is a <b>radius</b> and every angle a <b>half-angle</b>. The aperture is the
/// <b>diameter</b> D of the output lens or mirror, as players and the laser template quote it.</para>
/// <para><b>Divergence.</b> θ = 1.22 · M² · λ / D: the Airy first-null half-angle of a uniformly lit circular aperture
/// (1.22 λ / D), times the beam quality factor M² (1 for a perfect beam, larger for a worse one).</para>
/// <para><b>Waist.</b> w₀ = 1.22 · M² · λ · <see cref="FastestFocalRatio"/>: the smallest spot any focusing optic can make,
/// the Airy radius 1.22 λ N at the fastest focal ratio N = f / D. Nothing focuses tighter than this.</para>
/// <para><b>Spot at range R.</b> r(R) = √(w₀² + (θ R)²), the Gaussian-beam propagation law w(z) = w₀ √(1 + (z / z_R)²)
/// with Rayleigh range z_R = w₀ / θ. The weapon focuses on its target, so at long range this is the far-field spot
/// θ R (the focused spot of an aperture D at focal distance R), and at point blank it tends smoothly to the waist
/// w₀: it never reaches zero, never divides by zero and grows monotonically with range, wavelength and M², and
/// shrinks as the aperture grows.</para>
/// <para><b>Bad inputs</b> fall back to safe values: a missing (≤ 0, NaN or infinite) aperture or wavelength uses
/// <see cref="DefaultApertureM"/> / <see cref="DefaultWavelengthNm"/>; M² below 1 uses 1, NaN or infinite M² uses
/// <see cref="DefaultBeamQualityM2"/>; a range that is negative or not finite counts as point blank.</para>
/// </summary>
public static class BeamOptics
{
    /// <summary>Airy first-null factor of a circular aperture.</summary>
    public const double AiryFactor = 1.22;

    /// <summary>Fastest focal ratio (f / D) a weapon optic reaches; sets the waist <see cref="WaistRadiusM"/>.</summary>
    public const double FastestFocalRatio = 1.0;

    /// <summary>Aperture of a laser with no aperture data (old designs and saves), metres.</summary>
    public const double DefaultApertureM = 0.5;

    /// <summary>Beam quality of a laser with no beam quality data (old designs and saves).</summary>
    public const double DefaultBeamQualityM2 = 1.5;

    /// <summary>Wavelength used when a beam has none, nm (the laser attribute's default).</summary>
    public const double DefaultWavelengthNm = 700;

    /// <summary>Half-angle divergence θ = 1.22 M² λ / D, radians.</summary>
    public static double DivergenceHalfAngleRad(double apertureDiameterM, double wavelengthNm, double beamQualityM2)
        => AiryFactor * Quality(beamQualityM2) * Wavelength(wavelengthNm) * 1e-9 / Aperture(apertureDiameterM);

    /// <summary>The smallest spot radius the optic can make, w₀ = 1.22 M² λ N (N = <see cref="FastestFocalRatio"/>), metres.</summary>
    public static double WaistRadiusM(double wavelengthNm, double beamQualityM2)
        => AiryFactor * Quality(beamQualityM2) * Wavelength(wavelengthNm) * 1e-9 * FastestFocalRatio;

    /// <summary>Spot radius at <paramref name="rangeM"/>: √(w₀² + (θ R)²), metres. Always finite and positive.</summary>
    public static double SpotRadiusM(double apertureDiameterM, double wavelengthNm, double beamQualityM2, double rangeM)
    {
        double waist = WaistRadiusM(wavelengthNm, beamQualityM2);
        double spread = DivergenceHalfAngleRad(apertureDiameterM, wavelengthNm, beamQualityM2) * Range(rangeM);
        return Math.Sqrt(waist * waist + spread * spread);
    }

    /// <summary>Energy per unit area of a pulse spread evenly over a disc of <paramref name="spotRadiusM"/>, J/m². 0 for no energy or no spot.</summary>
    public static double FluenceJm2(double energyJ, double spotRadiusM)
    {
        if (!(energyJ > 0) || !(spotRadiusM > 0) || double.IsInfinity(spotRadiusM))
            return 0;
        return energyJ / (Math.PI * spotRadiusM * spotRadiusM);
    }

    static double Aperture(double d) => d > 0 && double.IsFinite(d) ? d : DefaultApertureM;

    static double Wavelength(double nm) => nm > 0 && double.IsFinite(nm) ? nm : DefaultWavelengthNm;

    static double Quality(double m2)
    {
        if (m2 >= 1 && double.IsFinite(m2))
            return m2;
        return m2 < 1 ? 1 : DefaultBeamQualityM2; // NaN and +∞ fail both tests
    }

    static double Range(double r) => r > 0 && double.IsFinite(r) ? r : 0;
}
