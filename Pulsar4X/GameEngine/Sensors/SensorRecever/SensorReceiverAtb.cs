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