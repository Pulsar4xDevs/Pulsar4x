
using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Interfaces;
using Pulsar4X.Engine;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Sensors;

namespace Pulsar4X.Weapons
{
    /// <summary>
    /// The fire control: one component for beam weapons, guns and missile launchers. It holds a track on the faction's
    /// contact (<see cref="FireControlTracking"/>) and locks with its own torch, a small active sensor rated by
    /// <see cref="Range"/>: the torch power is what gives an echo from the reference target
    /// (<see cref="ActiveSensorMath.ReferenceTargetSigmaRho_m2"/>) at that range. Its name is kept from when it served
    /// beams only. A design from before the torch (no torch numbers) gets the template defaults for its range.
    /// </summary>
    public class BeamFireControlAtbDB : BaseDataBlob, IComponentDesignAttribute
    {
        /// <summary>Default torch wavelength, nm: a near-infrared laser, inside the silicon detectors' reach.</summary>
        public const double DefaultTorchWavelength_nm = 1064;
        /// <summary>The torch's aperture, m².</summary>
        public const double TorchAperture_m2 = 1;
        /// <summary>The torch's receiving band as a fraction of its wavelength (a laser line).</summary>
        public const double TorchBandFraction = 0.01;
        /// <summary>Torch receiver threshold of a design from before the torch, W/m²: the start antenna techs on the 1 m² aperture.</summary>
        public const double LegacyTorchSensitivity_Wm2 = 8e-12 / (TorchAperture_m2 * 0.75 * (1 / TorchBandFraction));
        /// <summary>Processing gain of a design from before the torch: Coherent Processing at level 0.</summary>
        public const double LegacyProcessingGain = 1e6;

        /// <summary>
        /// Lock range against the reference target, kkm (thousands of km). A bigger target is locked further, as
        /// (σρ / 150 m²)^¼; a missile much closer.
        /// </summary>
        public int Range { get; internal set; }

        /// <summary>
        /// Tracking Speed of this Beam Fire Control
        /// </summary>
        public int TrackingSpeed { get; internal set; }

        /// <summary>
        /// Determines if this Beam Fire Control is only capable of FinalDefensiveFire (Like CIWS)
        /// </summary>
        public bool FinalFireOnly { get; internal set; }

        /// <summary>Torch wavelength, nm; 0 for a design from before the torch.</summary>
        [JsonProperty] public double TorchWavelength_nm { get; internal set; }
        /// <summary>The torch receiver's threshold, W/m².</summary>
        [JsonProperty] public double TorchSensitivity_Wm2 { get; internal set; }
        /// <summary>Torch power, W.</summary>
        [JsonProperty] public double TorchPower_W { get; internal set; }
        /// <summary>Torch beam, sr.</summary>
        [JsonProperty] public double BeamSolidAngle_sr { get; internal set; }
        /// <summary>Coherent processing gain on the torch's echoes.</summary>
        [JsonProperty] public double ProcessingGain { get; internal set; }

        public BeamFireControlAtbDB(double range, double trackingSpeed) : this((int)range, (int)trackingSpeed) { }

        /// <summary>The template's fire control: range and tracking, and the torch the template derives for that range.</summary>
        public BeamFireControlAtbDB(double range, double trackingSpeed, double torchWavelength_nm, double torchSensitivity_Wm2, double torchPower_W,
            double beamSolidAngle_sr, double processingGain)
            : this((int)range, (int)trackingSpeed)
        {
            TorchWavelength_nm = torchWavelength_nm;
            TorchSensitivity_Wm2 = torchSensitivity_Wm2;
            TorchPower_W = torchPower_W;
            BeamSolidAngle_sr = beamSolidAngle_sr;
            ProcessingGain = processingGain;
        }

        [JsonConstructor]
        public BeamFireControlAtbDB(int range = 0, int trackingSpeed = 0, bool finalFireOnly = false)
        {
            Range = range;
            TrackingSpeed = trackingSpeed;
            FinalFireOnly = finalFireOnly;
        }

        /// <summary>
        /// The torch it locks with: band, receiver threshold, power, beam and gain. A design from before the torch gets the
        /// template's defaults (1064 nm, 1 m², start techs) with the power for its <see cref="Range"/>.
        /// </summary>
        [JsonIgnore]
        public FireControlTorch Torch
        {
            get
            {
                if (TorchPower_W > 0 && TorchWavelength_nm > 0 && TorchSensitivity_Wm2 > 0 && BeamSolidAngle_sr > 0)
                    return new FireControlTorch(Band(TorchWavelength_nm), TorchSensitivity_Wm2, TorchPower_W, BeamSolidAngle_sr, Math.Max(1, ProcessingGain));
                double beam = ActiveSensorMath.BeamSolidAngle_sr(DefaultTorchWavelength_nm, TorchAperture_m2);
                double power = ActiveSensorMath.TorchPowerForRange_W(Range * 1e6, beam, ActiveSensorMath.ReferenceTargetSigmaRho_m2,
                    LegacyProcessingGain, LegacyTorchSensitivity_Wm2);
                return new FireControlTorch(Band(DefaultTorchWavelength_nm), LegacyTorchSensitivity_Wm2, power, beam, LegacyProcessingGain);
            }
        }

        static EMWaveForm Band(double wavelength_nm)
        {
            double half = wavelength_nm * TorchBandFraction / 2;
            return new EMWaveForm(wavelength_nm - half, wavelength_nm, wavelength_nm + half);
        }

        public override object Clone()
        {
            return new BeamFireControlAtbDB(Range, TrackingSpeed, FinalFireOnly)
            {
                TorchWavelength_nm = TorchWavelength_nm,
                TorchSensitivity_Wm2 = TorchSensitivity_Wm2,
                TorchPower_W = TorchPower_W,
                BeamSolidAngle_sr = BeamSolidAngle_sr,
                ProcessingGain = ProcessingGain,
            };
        }


        public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance)
        {
            if (!parentEntity.HasDataBlob<FireControlAbilityDB>())
                parentEntity.SetDataBlob<FireControlAbilityDB>(new FireControlAbilityDB());
            if (!parentEntity.TryGetDataBlob<FireControlAbilityDB>(out var ability)) throw new KeyNotFoundException(nameof(FireControlAbilityDB));
            if (!componentInstance.HasAblity<FireControlAbilityState>())
                componentInstance.SetAbilityState<FireControlAbilityState>(new FireControlAbilityState(componentInstance));
            ability.FireControlInstances.Add(componentInstance);
        }

        public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance)
        {

        }

        public string AtbName()
        {
            return "Fire Control";
        }

        public string AtbDescription()
        {
            return "Holds a track on a target and locks it with its torch, for the weapons assigned to it";
        }
    }

    /// <summary>A fire control's torch: band, receiver threshold W/m², power W, beam sr and processing gain.</summary>
    public readonly record struct FireControlTorch(EMWaveForm Band, double Threshold_Wm2, double Power_W, double Beam_sr, double Gain)
    {
        /// <summary>Lock range, m, against a target of albedo × cross section <paramref name="sigmaRho_m2"/>.</summary>
        public double LockRange_m(double sigmaRho_m2) => ActiveSensorMath.EchoRange_m(Power_W, Beam_sr, sigmaRho_m2, Gain, Threshold_Wm2);

        /// <summary>Echo × gain over the threshold at <paramref name="range_m"/>: 1 at the lock range.</summary>
        public double SignalToNoise(double sigmaRho_m2, double range_m)
            => Threshold_Wm2 > 0 ? ActiveSensorMath.EchoFlux_Wm2(Power_W, Beam_sr, sigmaRho_m2, range_m) * Gain / Threshold_Wm2 : 0;

        /// <summary>Range, m, at which a listener of threshold <paramref name="listener_Wm2"/> hears the torch.</summary>
        public double HeardRange_m(double listener_Wm2) => ActiveSensorMath.HeardRange_m(Power_W, Beam_sr, listener_Wm2);
    }
}
