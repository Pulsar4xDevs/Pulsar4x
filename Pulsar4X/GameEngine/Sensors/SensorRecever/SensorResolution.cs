using System;

namespace Pulsar4X.Sensors
{
    /// <summary>
    /// Angular resolution of a receiver (docs/plans/sensor-rework.md, "Size and resolution, as in Aurora" and "Resolution
    /// from aperture"). The aperture width D = √(4A/π) against the band's middle wavelength λ gives θ = 1.22 λ / D, never
    /// finer than <see cref="PointingFloor_rad"/>. At range R the sensor resolves R θ, so a target of size s covers
    /// n = s / (R θ) resolution elements.
    /// </summary>
    public static class SensorResolution
    {
        /// <summary>
        /// Finest angle any sensor resolves, rad: about a Hubble-class telescope (0.05 arcsec), set by pointing jitter and
        /// detector pixels rather than by diffraction. With it a big aperture stops buying detail: Earth's 5,000 m²
        /// scanner and a ship's S50 both resolve 2.5e-7 rad at 500 nm. That is the plan's generous default: at n = 100
        /// (<see cref="PlanetScan"/>) Luna passes out to about 0.93 AU and Mars to 1.8 AU, so the home scanner reads the
        /// inner system and a ship reads a new system's planets from well inside it. Raise this (1e-6 rad makes it 4 ×
        /// closer) if the first scan should need a ship nearby. Diffraction still limits
        /// long wavelengths: the S50 at 10 µm is 4.7e-6 rad, a radio dish far coarser.
        /// </summary>
        public const double PointingFloor_rad = 2.5e-7;

        /// <summary>
        /// Flux × area, W, that a receiver's best sensitivity stands for at the starting antenna tech and a full band
        /// (tech-antenna-sensitivity at level 0): a receiver with no stored aperture gets area = this / best sensitivity.
        /// </summary>
        public const double FallbackSensitivityArea_Wm2 = 8e-12;

        /// <summary>The middle of the receiver's band, nm.</summary>
        public static double BandMiddle_nm(SensorReceiverAtb receiver)
            => receiver.RecevingWaveformCapabilty?.WavelengthAverage_nm ?? 0;

        /// <summary>Δλ/λ of the receiver's band.</summary>
        public static double FractionalBandwidth(SensorReceiverAtb receiver)
        {
            var band = receiver.RecevingWaveformCapabilty;
            if (band == null || !(band.WavelengthAverage_nm > 0))
                return 0;
            return (band.WavelengthMax_nm - band.WavelengthMin_nm) / band.WavelengthAverage_nm;
        }

        /// <summary>Aperture diameter, m, from an area: √(4A/π).</summary>
        public static double ApertureDiameter_m(double area_m2) => area_m2 > 0 ? Math.Sqrt(4 * area_m2 / Math.PI) : 0;

        /// <summary>Angular resolution, rad: max(floor, 1.22 λ / D). A zero aperture resolves nothing (π).</summary>
        public static double AngularResolution_rad(double wavelength_nm, double apertureArea_m2, double floor_rad = PointingFloor_rad)
        {
            double d = ApertureDiameter_m(apertureArea_m2);
            if (d <= 0 || !(wavelength_nm > 0))
                return Math.PI;
            return Math.Max(floor_rad, 1.22 * wavelength_nm * 1e-9 / d);
        }

        /// <summary>Angular resolution of <paramref name="receiver"/> at its band's middle, rad.</summary>
        public static double AngularResolution_rad(SensorReceiverAtb receiver)
            => AngularResolution_rad(BandMiddle_nm(receiver), receiver.EffectiveApertureArea_m2);

        /// <summary>The smallest size, m, <paramref name="receiver"/> resolves at <paramref name="range_m"/>: R θ.</summary>
        public static double ResolvableSize_m(SensorReceiverAtb receiver, double range_m)
            => Math.Max(1, range_m) * AngularResolution_rad(receiver);

        /// <summary>Resolution elements across a target of <paramref name="targetSize_m"/> at <paramref name="range_m"/>: n = s / (R θ).</summary>
        public static double ResolutionElements(SensorReceiverAtb receiver, double targetSize_m, double range_m)
        {
            if (!(targetSize_m > 0))
                return 0;
            return targetSize_m / ResolvableSize_m(receiver, range_m);
        }

        /// <summary>The range, m, inside which a target of <paramref name="targetSize_m"/> covers at least <paramref name="elements"/>: s / (n θ).</summary>
        public static double RangeForElements_m(SensorReceiverAtb receiver, double targetSize_m, double elements)
        {
            if (!(elements > 0) || !(targetSize_m > 0))
                return 0;
            return targetSize_m / (elements * AngularResolution_rad(receiver));
        }
    }
}
