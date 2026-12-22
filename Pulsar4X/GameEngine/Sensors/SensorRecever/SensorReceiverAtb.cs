using System;
using Newtonsoft.Json;
using Pulsar4X.Interfaces;
using Pulsar4X.Engine;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;


namespace Pulsar4X.Sensors
{
    public class SensorReceiverAtb : IComponentDesignAttribute
    {
        [JsonProperty]
        public EMWaveForm RecevingWaveformCapabilty { get; internal set; }

        /// <summary>
        /// Sensitivity at the ideal wavelength: the faintest flux, W/m², it picks up. Lower is better, 0 is (imposible) best.
        /// should not be negitive. The antenna's collecting area is already in the number (the passive-sensor template).
        /// </summary>
        [JsonProperty]
        public double BestSensitivity_W { get; internal set; }//sensitivity at ideal wavelength

        /// <summary>
        /// The sensitivity at worst detectable wavelengths, W/m², lower is better, should be higher than BestSensitivity_W
        /// </summary>
        [JsonProperty]
        public double WorstSensitivity_W { get; internal set; } // sensitivity at worst detectable wavelengths
        /// <summary>
        /// In MegaPixels
        /// </summary>
        [JsonProperty]
        public float Resolution { get; internal set; } //will give more details on the target. low res will detect *something* but not *what*
        /// <summary>
        /// In Seconds
        /// </summary>
        [JsonProperty]
        public int ScanTime { get; internal set; } //the time it takes to complete a full 360 degree sweep.
        //internal int Size; //basicly increases sensitivity at the cost of mass

        /// <summary>
        /// Solar arrays use the same code as sensor detection.
        /// </summary>
        [JsonProperty] public bool IsEnergyGen { get; internal set; } = false;

        /// <summary>
        /// Power of the active sensor's torch, W, emitted at this receiver's band (<see cref="ActiveSensorMath"/>). 0: a
        /// passive sensor. While the component is on, the torch is an emission on the owner's profile, heard by everyone.
        /// </summary>
        [JsonProperty] public double TorchPower_W { get; internal set; }

        /// <summary>Beam solid angle of the torch, sr.</summary>
        [JsonProperty] public double BeamSolidAngle_sr { get; internal set; }

        /// <summary>Coherent processing gain on the torch's own echoes (tech-coherent-processing). Not applied to anything else.</summary>
        [JsonProperty] public double ProcessingGain { get; internal set; } = 1;

        /// <summary>
        /// Collecting area of the antenna, m² (the template's Antenna Size). Sets the aperture's diameter, D = √(4A/π), and
        /// so its angular resolution (<see cref="SensorResolution"/>). 0 on attributes made before it was stored: read
        /// <see cref="EffectiveApertureArea_m2"/>, which falls back on the sensitivity.
        /// </summary>
        [JsonProperty] public double ApertureArea_m2 { get; internal set; }

        /// <summary>
        /// <see cref="ApertureArea_m2"/>, or for an attribute without one the area its sensitivity implies at the starting
        /// antenna tech (<see cref="SensorResolution.FallbackSensitivityArea_Wm2"/> / best sensitivity), so old designs,
        /// seekers and Thrumbrood organs still have a resolution.
        /// </summary>
        [JsonIgnore]
        public double EffectiveApertureArea_m2 => ApertureArea_m2 > 0
            ? ApertureArea_m2
            : (BestSensitivity_W > 0 ? Math.Clamp(SensorResolution.FallbackSensitivityArea_Wm2 / BestSensitivity_W, 0.01, 1e6) : 1);

        /// <summary>True for an active sensor: it has a torch.</summary>
        [JsonIgnore] public bool IsActive => TorchPower_W > 0 && BeamSolidAngle_sr > 0;
    


        [JsonConstructor]
        public SensorReceiverAtb() { }

        //ParserConstrutor
        /// <summary>
        ///
        /// </summary>
        /// <param name="peakWaveLength">nm</param>
        /// <param name="bandwidth">nm</param>
        /// <param name="bestSensitivity">watts</param>
        /// <param name="worstSensitivity">watts</param>
        /// <param name="resolution">mp</param>
        /// <param name="scanTime">sec</param>
        public SensorReceiverAtb(double peakWaveLength, double bandwidth, double bestSensitivity, double worstSensitivity, double resolution, double scanTime)
        {
            //TODO:  should make this component invalid.
            if (bestSensitivity < 0)
            {
                // var ev = new Event("Sensitivity is" + bestSensitivity + " *Must* be a positiveNumber Sensitivity is the kilowatt threshhold");
                // StaticRefLib.EventLog.AddEvent(ev);
                bestSensitivity = 0;

            }
            if (bestSensitivity > worstSensitivity)
            {
                // var ev = new Event("bestSensitivity " + bestSensitivity + " *Must* be < than worstSensitivity" + worstSensitivity +
                //                    "(lower is better) Sensitivity is the kilowatt threshhold");
                // StaticRefLib.EventLog.AddEvent(ev);
                worstSensitivity = bestSensitivity;
            }
            RecevingWaveformCapabilty = new EMWaveForm(peakWaveLength - bandwidth * 0.5,peakWaveLength, peakWaveLength + bandwidth * 0.5);
            BestSensitivity_W = bestSensitivity;
            WorstSensitivity_W = worstSensitivity;
            Resolution = (float)resolution;
            ScanTime = (int)scanTime;
        }
        
        /// <summary>A passive sensor with its antenna area, m² (<see cref="ApertureArea_m2"/>).</summary>
        public SensorReceiverAtb(double peakWaveLength, double bandwidth, double bestSensitivity, double worstSensitivity, double resolution, double scanTime,
            double apertureArea_m2)
            : this(peakWaveLength, bandwidth, bestSensitivity, worstSensitivity, resolution, scanTime)
        {
            ApertureArea_m2 = Math.Max(0, apertureArea_m2);
        }

        /// <summary>An active sensor with its antenna area, m².</summary>
        public SensorReceiverAtb(double peakWaveLength, double bandwidth, double bestSensitivity, double worstSensitivity, double resolution, double scanTime,
            double torchPower_W, double beamSolidAngle_sr, double processingGain, double apertureArea_m2)
            : this(peakWaveLength, bandwidth, bestSensitivity, worstSensitivity, resolution, scanTime, torchPower_W, beamSolidAngle_sr, processingGain)
        {
            ApertureArea_m2 = Math.Max(0, apertureArea_m2);
        }

        /// <summary>An active sensor: the passive receiver plus a torch of <paramref name="torchPower_W"/> into <paramref name="beamSolidAngle_sr"/>, with <paramref name="processingGain"/> on its own echoes.</summary>
        public SensorReceiverAtb(double peakWaveLength, double bandwidth, double bestSensitivity, double worstSensitivity, double resolution, double scanTime,
            double torchPower_W, double beamSolidAngle_sr, double processingGain)
            : this(peakWaveLength, bandwidth, bestSensitivity, worstSensitivity, resolution, scanTime)
        {
            TorchPower_W = Math.Max(0, torchPower_W);
            BeamSolidAngle_sr = beamSolidAngle_sr;
            ProcessingGain = Math.Max(1, processingGain);
        }

        public SensorReceiverAtb(double peakWaveLength, double bandwidth, double bestSensitivity, double worstSensitivity, double efficency)
        {
            //TODO:  should make this component invalid.
            if (bestSensitivity < 0)
            {
                // var ev = new Event("Sensitivity is" + bestSensitivity + " *Must* be a positiveNumber Sensitivity is the kilowatt threshhold");
                // StaticRefLib.EventLog.AddEvent(ev);
                bestSensitivity = 0;

            }
            if (bestSensitivity > worstSensitivity)
            {
                // var ev = new Event("bestSensitivity " + bestSensitivity + " *Must* be < than worstSensitivity" + worstSensitivity +
                //                    "(lower is better) Sensitivity is the kilowatt threshhold");
                // StaticRefLib.EventLog.AddEvent(ev);
                worstSensitivity = bestSensitivity;
            }
            RecevingWaveformCapabilty = new EMWaveForm(peakWaveLength - bandwidth * 0.5,peakWaveLength, peakWaveLength + bandwidth * 0.5);
            BestSensitivity_W = bestSensitivity;
            WorstSensitivity_W = worstSensitivity;
            Resolution = (float)efficency;
            ScanTime = (int)3600;
            IsEnergyGen = true;
        }

        public SensorReceiverAtb(SensorReceiverAtb db)
        {
            RecevingWaveformCapabilty = db.RecevingWaveformCapabilty;
            BestSensitivity_W = db.BestSensitivity_W;
            WorstSensitivity_W = db.WorstSensitivity_W;
            Resolution = db.Resolution;
            ScanTime = db.ScanTime;
            TorchPower_W = db.TorchPower_W;
            BeamSolidAngle_sr = db.BeamSolidAngle_sr;
            ProcessingGain = db.ProcessingGain;
            ApertureArea_m2 = db.ApertureArea_m2;
        }
        

        public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance)
        {
            //add the instance atb to the ship SensorAbilityDB.
            SensorTools.SetInstances(parentEntity);
        }

        public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance)
        {

        }

        public string AtbName()
        {
            return "Sensor Recever";
        }

        public string AtbDescription()
        {

            return " ";
        }
    }
}