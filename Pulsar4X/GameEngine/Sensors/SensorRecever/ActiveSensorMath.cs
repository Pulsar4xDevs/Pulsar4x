using System;

namespace Pulsar4X.Sensors
{
    /// <summary>
    /// The torch of an active sensor (docs/plans/sensor-rework.md, "The torch and the radar equation" and "Active sensors:
    /// processing gain"). A torch of power P (W) at the receiver's band goes into a beam of solid angle Ω (sr):
    /// <list type="bullet">
    /// <item>flux on a target at range R: P / (Ω R²);</item>
    /// <item>echo flux back at the sensor from a target of albedo × cross section σρ (m²): P σρ / (4π Ω R⁴), two-way;</item>
    /// <item>the sender knows its own waveform, so it compares echo × G (the coherent processing gain) with its threshold T;</item>
    /// <item>anyone else hears the torch one-way, P / (Ω R²), with no gain. On the profile the torch is an isotropic emission
    /// of P 4π / Ω (its effective isotropic power), so the unchanged passive scan hears it.</item>
    /// </list>
    /// The beam is the aperture's diffraction limit, θ = 1.22 λ / D with D = √(4A/π), but no narrower than
    /// <see cref="PointingFloor_sr"/>: a ship cannot hold a beam steadier than that, and the floor is what makes torch
    /// power cost something. A sweeping torch (the default) passes over everyone once a scan and is heard at main-beam
    /// strength; one held on a sector or a target (<see cref="SensorPointing"/>) is heard at main-beam strength inside it
    /// and at <see cref="SidelobeShare"/> outside, and its dwell gives its echoes <see cref="PointedGain"/>.
    /// </summary>
    public static class ActiveSensorMath
    {
        /// <summary>
        /// Share of the main-beam flux a pointed torch leaks outside its beam (sidelobes), heard by anyone off its axis. 2 %
        /// (-17 dB), a plain unshaped dish.
        /// </summary>
        public const double SidelobeShare = 0.02;

        /// <summary>Most extra echo gain a torch held on a sector or a target gets from its longer dwell.</summary>
        public const double MaxPointedGain = 1000;

        /// <summary>Half-angle, rad, of a beam of solid angle <paramref name="beam_sr"/>: √Ω / 2.</summary>
        public static double BeamHalfAngle_rad(double beam_sr) => beam_sr > 0 ? Math.Sqrt(beam_sr) / 2 : Math.PI;

        /// <summary>Solid angle, sr, of a cone of half-angle <paramref name="halfAngle_rad"/>: 2π (1 - cos θ).</summary>
        public static double ConeSolidAngle_sr(double halfAngle_rad)
            => 2 * Math.PI * (1 - Math.Cos(Math.Clamp(halfAngle_rad, 0, Math.PI)));

        /// <summary>Beam pointings a sweep of the whole sky takes: 4π / Ω.</summary>
        public static double SweepPointings(double beam_sr) => beam_sr > 0 ? Math.Max(1, 4 * Math.PI / beam_sr) : 1;

        /// <summary>Time, s, a full-sky sweep spends on any one target in a scan of <paramref name="scanTime_s"/>: T Ω / 4π.</summary>
        public static double SweepDwell_s(double scanTime_s, double beam_sr) => scanTime_s / SweepPointings(beam_sr);

        /// <summary>
        /// Extra echo gain for a torch that covers only <paramref name="covered_sr"/> instead of the whole sky in the same
        /// scan time: its dwell on each target grows by 4π / covered, capped at <see cref="MaxPointedGain"/>.
        /// </summary>
        public static double PointedGain(double covered_sr)
            => covered_sr > 0 ? Math.Clamp(4 * Math.PI / covered_sr, 1, MaxPointedGain) : 1;

        /// <summary>Narrowest beam, sr: about 1 mrad across (0.06°).</summary>
        public const double PointingFloor_sr = 1e-6;

        /// <summary>
        /// The reference target fire controls and seekers are rated against: a 300 m² cross section of albedo 0.5
        /// (σρ = 150 m²), the size of a mid-sized hull. A target with more σρ is locked further, as (σρ / 150)^¼.
        /// </summary>
        public const double ReferenceTargetSigmaRho_m2 = 150;

        /// <summary>
        /// The reference listener for "heard at": an S50-class ship sensor's threshold, W/m² (docs/plans/sensor-rework.md).
        /// </summary>
        public const double ReferenceListenerThreshold_Wm2 = 8.1e-13;

        /// <summary>Beam solid angle, sr, of an aperture of <paramref name="aperture_m2"/> at <paramref name="wavelength_nm"/>; never below <see cref="PointingFloor_sr"/> nor above 4π.</summary>
        public static double BeamSolidAngle_sr(double wavelength_nm, double aperture_m2)
        {
            if (aperture_m2 <= 0)
                return 4 * Math.PI;
            double diameter = Math.Sqrt(4 * aperture_m2 / Math.PI);
            double theta = 1.22 * wavelength_nm * 1e-9 / diameter;
            return Math.Clamp(theta * theta, PointingFloor_sr, 4 * Math.PI);
        }

        /// <summary>Isotropic power, W, that gives the torch's main-beam flux: P 4π / Ω.</summary>
        public static double EffectiveIsotropicPower_W(double torch_W, double beam_sr)
            => beam_sr > 0 ? torch_W * 4 * Math.PI / beam_sr : 0;

        /// <summary>Echo flux at the sensor, W/m²: P σρ / (4π Ω R⁴). Range below 1 m counts as 1 m.</summary>
        public static double EchoFlux_Wm2(double torch_W, double beam_sr, double sigmaRho_m2, double range_m)
        {
            if (torch_W <= 0 || beam_sr <= 0 || sigmaRho_m2 <= 0)
                return 0;
            double r = Math.Max(1, range_m);
            double r2 = r * r;
            return torch_W * sigmaRho_m2 / (4 * Math.PI * beam_sr * r2 * r2);
        }

        /// <summary>Range, m, at which the echo × gain equals the threshold: (P σρ G / (4π Ω T))^¼.</summary>
        public static double EchoRange_m(double torch_W, double beam_sr, double sigmaRho_m2, double gain, double threshold_Wm2)
        {
            if (torch_W <= 0 || beam_sr <= 0 || sigmaRho_m2 <= 0 || gain <= 0 || threshold_Wm2 <= 0)
                return 0;
            return Math.Pow(torch_W * sigmaRho_m2 * gain / (4 * Math.PI * beam_sr * threshold_Wm2), 0.25);
        }

        /// <summary>Torch power, W, that gives an echo range of <paramref name="range_m"/> (the inverse of <see cref="EchoRange_m"/>).</summary>
        public static double TorchPowerForRange_W(double range_m, double beam_sr, double sigmaRho_m2, double gain, double threshold_Wm2)
        {
            if (sigmaRho_m2 <= 0 || gain <= 0)
                return 0;
            double r2 = range_m * range_m;
            return r2 * r2 * 4 * Math.PI * beam_sr * threshold_Wm2 / (sigmaRho_m2 * gain);
        }

        /// <summary>Range, m, at which a listener of threshold <paramref name="listenerThreshold_Wm2"/> hears the torch: √(P / (Ω T)).</summary>
        public static double HeardRange_m(double torch_W, double beam_sr, double listenerThreshold_Wm2)
        {
            if (torch_W <= 0 || beam_sr <= 0 || listenerThreshold_Wm2 <= 0)
                return 0;
            return Math.Sqrt(torch_W / (beam_sr * listenerThreshold_Wm2));
        }
    }
}
