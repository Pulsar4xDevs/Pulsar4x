using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;
using Pulsar4X.Sensors;

namespace Pulsar4X.Client
{
    /// <summary>A light source a sensor design is previewed under: the previewed body's star, or a preset.</summary>
    public sealed record PreviewStar(string Name, double Temperature_K, double Luminosity_W, EMWaveForm Waveform, double Distance_m)
    {
        /// <summary>Starlight flux at <see cref="Distance_m"/>, W/m².</summary>
        public double Flux_Wm2 => SensorTools.AttenuationCalc(Luminosity_W, Distance_m);

        /// <summary>Wien peak, nm.</summary>
        public double Peak_nm => Waveform.WavelengthAverage_nm;
    }

    /// <summary>One reference target a sensor design's range is shown for.</summary>
    public sealed record ReferenceTarget(string Name, IReadOnlyDictionary<EMWaveForm, double> Power_W, string Tooltip);

    /// <summary>
    /// The sensor designer's read-out under a star (docs/plans/sensor-rework.md, "Star dependence and the sensor designer"),
    /// tied to the "Preview at" dropdown (<see cref="TargetBodyPreview"/>): the previewed body's star lights the reference
    /// targets at that body's distance. Every range is found by bisection with the scan's own
    /// <see cref="SensorTools.DetectonQuality"/>, so it cannot drift from the game. The design itself stays star-free; only
    /// this read-out and the tune presets use the star. No ImGui, so it is tested.
    /// </summary>
    public static class SensorDesignPreview
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>One astronomical unit, m.</summary>
        public const double Au_m = 1.495978707e11;

        /// <summary>Spectral-class presets, each at a 1 AU-equivalent flux (1,361 W/m², the Sun's at 1 AU): G2 (the Sun), M5 red dwarf, A0.</summary>
        public static IReadOnlyList<PreviewStar> Presets { get; } = new[]
        {
            Preset("Sun-like G2", Pulsar4X.Energy.SolarCellTuning.SunLike_K),
            Preset("Red dwarf M5", Pulsar4X.Energy.SolarCellTuning.RedDwarf_K),
            Preset("Hot A0", Pulsar4X.Energy.SolarCellTuning.BlueStar_K),
        };

        /// <summary>A preset star of <paramref name="kelvin"/> whose light at 1 AU is the Sun's (only its colour differs).</summary>
        static PreviewStar Preset(string name, double kelvin)
        {
            // The type only matters for brown dwarfs and neutron stars; G stands for any other.
            return new PreviewStar(name, kelvin, SensorTools.SolarLuminosity_W, SensorTools.StarWaveform(SpectralType.G, kelvin - 273.15), Au_m);
        }

        /// <summary>The previewed body's star, at the body's distance from it now; null without one, or when it gives no light (a
        /// black hole with no disk).</summary>
        public static PreviewStar? StarFor(Entity body, int factionId)
        {
            var star = TargetBodyPreview.StarOf(body);
            double distance = TargetBodyPreview.StarDistance_m(body);
            if (star == null || !double.IsFinite(distance) || !star.TryGetDataBlob<StarInfoDB>(out var info))
                return null;
            EMWaveForm waveform;
            double luminosity;
            if (star.TryGetDataBlob<SensorProfileDB>(out var profile) && profile.EmittedEMSpectra.Count > 0)
            {
                // The star's own light, which comes first; a pulsar's beams are other bands.
                waveform = profile.EmittedEMSpectra[0].WaveForm;
                luminosity = profile.EmittedEMSpectra[0].Magnitude;
            }
            else if (info.Luminosity > 0)
            {
                waveform = SensorTools.StarWaveform(info.SpectralType, info.Temperature);
                luminosity = info.Luminosity * SensorTools.SolarLuminosity_W;
            }
            else
            {
                return null;
            }
            return new PreviewStar(star.GetName(factionId), info.Temperature + 273.15, luminosity, waveform, distance);
        }

        /// <summary>
        /// The reference targets under <paramref name="star"/>: a 1 km rock (albedo 0.1) and a 300 m² hull (albedo 0.5) by
        /// its reflected light at full phase, a 1,000-person colony's lights (1 % of its 10 MW), a 1 MW drive plume at
        /// 3,500 K, and a 300 K hull's own heat (the fire-control reference hull, a sphere of 1,200 m², ε 0.9).
        /// </summary>
        public static List<ReferenceTarget> Targets(PreviewStar star)
        {
            double rockSigmaRho = Math.PI * 500 * 500 * 0.1;
            double hullSigmaRho = 300 * 0.5;
            double colony_W = 1000 * SensorProfileTools.ColonyPowerPerPerson_W;
            var plume = new SensorSignatureAtb(3500.0, 1e6);
            double hullRadius = Math.Sqrt(300 / Math.PI);
            return new List<ReferenceTarget>
            {
                new("1 km rock (albedo 0.1)", Single(star.Waveform, star.Flux_Wm2 * rockSigmaRho),
                    $"A 1 km rock lit by {star.Name} at {star.Distance_m / Au_m:0.00} AU, full phase."),
                new("300 m² hull (albedo 0.5)", Single(star.Waveform, star.Flux_Wm2 * hullSigmaRho),
                    $"A mid-sized hull (300 m² cross section, albedo 0.5) lit by {star.Name} at {star.Distance_m / Au_m:0.00} AU, full phase."),
                new("1,000-person colony lights", Single(new EMWaveForm(400, 555, 700), colony_W * SensorProfileTools.ColonyVisibleShare),
                    "City lights: 1 % of a 1,000-person colony's 10 MW, 400-700 nm."),
                new("1 MW drive plume", Single(plume.PartWaveForm, plume.PartWaveFormMag),
                    "A burning drive of 1 MW at 3,500 K (a coasting ship shows none)."),
                new("300 K hull heat", Single(SensorTools.BlackbodyWaveform(SensorProfileTools.HullTemperature_K), SensorProfileTools.HullHeat_W(hullRadius)),
                    "The same hull's skin glowing at 300 K: what an IR sensor sees of a coasting ship."),
            };
        }

        static IReadOnlyDictionary<EMWaveForm, double> Single(EMWaveForm waveform, double watts) => new Dictionary<EMWaveForm, double> { { waveform, watts } };

        /// <summary>True when <paramref name="receiver"/> picks up <paramref name="power_W"/> (W per waveform, isotropic) from <paramref name="range_m"/>.</summary>
        public static bool Detects(SensorReceiverAtb receiver, IReadOnlyDictionary<EMWaveForm, double> power_W, double range_m)
        {
            double factor = SensorTools.AttenuationFactor(range_m);
            var flux = new Dictionary<EMWaveForm, double>();
            foreach (var (waveform, watts) in power_W)
                flux[waveform] = watts * factor;
            return SensorTools.DetectonQuality(receiver, flux).SignalStrength_W > 0;
        }

        /// <summary>Farthest range, m, <paramref name="receiver"/> picks up <paramref name="power_W"/> from, by bisection on <see cref="Detects"/>; 0 when not even at 1 m.</summary>
        public static double DetectionRange_m(SensorReceiverAtb receiver, IReadOnlyDictionary<EMWaveForm, double> power_W)
            => Bisect(r => Detects(receiver, power_W, r));

        /// <summary>Farthest range, m, an active sensor sees its own echo off <paramref name="sigmaRho_m2"/> (the scan's echo path, gain included).</summary>
        public static double EchoRange_m(SensorReceiverAtb receiver, double sigmaRho_m2)
        {
            if (!receiver.IsActive)
                return 0;
            return Bisect(r =>
            {
                var signal = new Dictionary<EMWaveForm, double>();
                SensorTools.AddEcho(signal, receiver, sigmaRho_m2, r);
                return SensorTools.DetectonQuality(receiver, signal).SignalStrength_W > 0;
            });
        }

        static double Bisect(Func<double, bool> seen)
        {
            double lo = 1, hi = 1e16;
            if (!seen(lo))
                return 0;
            if (seen(hi))
                return hi;
            for (int i = 0; i < 200 && hi / lo > 1.0001; i++)
            {
                double mid = Math.Sqrt(lo * hi);
                if (seen(mid)) lo = mid; else hi = mid;
            }
            return lo;
        }

        /// <summary>A range in km, or in AU past a hundredth of one.</summary>
        public static string Range(double m)
        {
            if (m <= 0)
                return "not seen";
            if (m >= 0.01 * Au_m)
                return (m / Au_m).ToString("0.00", Inv) + " AU";
            return (m / 1000).ToString("N0", Inv) + " km";
        }

        /// <summary>The designer rows for a sensor under the previewed body's star, the body's first-scan gate, and (active) the echo range.</summary>
        /// <param name="starOverride">A preset (<see cref="Presets"/>) to light the targets instead of the body's own star.</param>
        public static List<PreviewRow> Rows(Entity body, int factionId, SensorReceiverAtb receiver, PreviewStar? starOverride = null)
        {
            var rows = new List<PreviewRow>();
            var star = starOverride ?? StarFor(body, factionId);
            string bodyName = body.GetName(factionId);
            if (star == null)
            {
                rows.Add(new PreviewRow("Sensor ranges", "unknown", bodyName + " goes round no star to light the reference targets."));
            }
            else
            {
                rows.Add(new PreviewRow("Lit by", $"{star.Name}, peak {star.Peak_nm:0} nm, {star.Flux_Wm2:0} W/m²",
                    $"Reflected-light ranges below are for targets near {bodyName}, {star.Distance_m / Au_m:0.00} AU from {star.Name} (peak {star.Peak_nm:0} nm). "
                    + "The design does not change with the star; a sensor tuned to one star's light sees less under another's."));
                foreach (var target in Targets(star))
                    rows.Add(new PreviewRow(target.Name, Range(DetectionRange_m(receiver, target.Power_W)), target.Tooltip + " Same detection test as the scan."));
            }
            if (receiver.IsActive)
                rows.Add(new PreviewRow("Echo, 300 m² hull", Range(EchoRange_m(receiver, 150)),
                    "The torch's own echo off a 300 m² hull of albedo 0.5 (σρ 150 m²), with the processing gain; no starlight needed."));

            double gate = PlanetScan.GateRange_m(receiver, body);
            double theta = SensorResolution.AngularResolution_rad(receiver);
            rows.Add(new PreviewRow("First scan of " + bodyName, gate > 0 ? "within " + Range(gate) : "cannot resolve",
                $"A body is sensor-scanned (a colony may be founded) once a passive sensor sees it with {PlanetScan.GateElements:0} resolution elements across its disc. "
                + $"This sensor resolves {theta:0.##E+0} rad ({SensorResolution.ApertureDiameter_m(receiver.EffectiveApertureArea_m2):0.#} m aperture at {SensorResolution.BandMiddle_nm(receiver):0} nm, "
                + $"never finer than {SensorResolution.PointingFloor_rad:0.##E+0} rad), so it must come within this range of {bodyName}."));
            return rows;
        }

        /// <summary>
        /// "Tune to" a peak: a band centred on <paramref name="peak_nm"/> as wide as the designer allows there
        /// (<paramref name="maxFraction"/> × the centre, the Antenna Bandwidth tech's Δλ/λ), kept on the track
        /// <paramref name="trackMin_nm"/>-<paramref name="trackMax_nm"/> (shifted, not shrunk, where it can be).
        /// </summary>
        public static (double min_nm, double max_nm) TuneBand(double peak_nm, double maxFraction, double trackMin_nm, double trackMax_nm)
        {
            double width = Math.Max(1, maxFraction * peak_nm);
            double min = peak_nm - width / 2;
            double max = peak_nm + width / 2;
            if (min < trackMin_nm)
            {
                max = Math.Min(trackMax_nm, max + (trackMin_nm - min));
                min = trackMin_nm;
            }
            if (max > trackMax_nm)
            {
                min = Math.Max(trackMin_nm, min - (max - trackMax_nm));
                max = trackMax_nm;
            }
            return (min, max);
        }

        /// <summary>The thermal peak "Tune to thermal" centres on: the previewed body's temperature, else a 1,000 K plume's.</summary>
        public static double ThermalPeak_nm(Entity? body)
        {
            double kelvin = 1000;
            if (body != null && body.TryGetDataBlob<SystemBodyInfoDB>(out var info) && info.BaseTemperature + 273.15 > 0)
                kelvin = info.BaseTemperature + 273.15;
            return 2898000.0 / kelvin;
        }

        /// <summary>The triangle view's signals in the designer: the reference targets at <paramref name="range_m"/>, as fluxes. Starlight is marked to be drawn as Planck's curve.</summary>
        public static (List<SpectrumTriangle> signals, List<string> names) TrianglesAt(PreviewStar star, double range_m)
        {
            double factor = SensorTools.AttenuationFactor(range_m);
            var signals = new List<SpectrumTriangle>();
            var names = new List<string>();
            foreach (var target in Targets(star))
                foreach (var (waveform, watts) in target.Power_W)
                {
                    signals.Add(new SpectrumTriangle(waveform.WavelengthMin_nm, waveform.WavelengthAverage_nm, waveform.WavelengthMax_nm, watts * factor)
                    {
                        StarCurve_K = waveform.Starlight ? waveform.Blackbody_K : 0,
                    });
                    names.Add(target.Name);
                }
            return (signals, names);
        }

        /// <summary>A receiver as the triangle view's V.</summary>
        public static SensorV VOf(SensorReceiverAtb receiver, string name = "")
        {
            var band = receiver.RecevingWaveformCapabilty;
            return new SensorV(band.WavelengthMin_nm, band.WavelengthAverage_nm, band.WavelengthMax_nm, receiver.BestSensitivity_W, receiver.WorstSensitivity_W, name);
        }
    }
}
