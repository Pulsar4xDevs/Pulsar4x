using Newtonsoft.Json;

namespace Pulsar4X.Sensors
{
    /// <summary>
    /// EM waveform, think of this of this as a triange wave, the average is the peak, with min and max defining the minimuam and maximium wavelengths
    ///     . ---Height (volume) is changable and defined in the SensorSigDB.EMSig value. increasing the hight doesn't make it more detecable by sensors outside the min and max range in KiloWatts
    ///    ....
    ///   .......
    ///  ..........
    ///..................
    /// |   |       |
    /// |   |       Max
    /// |   Average
    /// Min
    ///
    ///
    /// because we're using this as a dictionary key in some places, it needs to be a class instead of a struct,
    /// or TODO: we should use and override IEquality and GetHashCode, and maybe use a struct as well.
    /// </summary>
    public class EMWaveForm
    {
        /// <summary>
        /// The wavelength average of this emmission in nm
        /// </summary>
        [JsonProperty]
        public readonly double WavelengthAverage_nm;
        /// <summary>
        /// The min wavelength this will no longer emit at in nm
        /// </summary>
        [JsonProperty]
        public readonly double WavelengthMin_nm;
        /// <summary>
        /// The max wavelength this will no longer emit at in nm
        /// </summary>
        [JsonProperty]
        public readonly double WavelengthMax_nm;

        /// <summary>
        /// The temperature of a blackbody's light, K; 0 for any other emission. Solar panels then work with Planck's spectrum
        /// (<see cref="Pulsar4X.Energy.SolarCellStack.SpectrumAt"/>); sensors take a star's light (<see cref="Starlight"/>) by Planck's curve too (<see cref="BlackbodySpectrum"/>), and any other emission as the triangle above.
        /// </summary>
        [JsonProperty]
        public readonly double Blackbody_K;

        /// <summary>
        /// True for a star's own light (<see cref="SensorTools.StarWaveform"/>), which sensors take by Planck's curve.
        /// Other blackbodies (hulls, reactors, planets) keep the triangle for sensors.
        /// </summary>
        [JsonProperty]
        public readonly bool Starlight;


        public EMWaveForm(double min, double avg, double max, double blackbody_K = 0, bool starlight = false)
        {
            Starlight = starlight;
            Blackbody_K = blackbody_K;
            WavelengthMin_nm = min;
            WavelengthAverage_nm = avg;
            WavelengthMax_nm = max;
        }
    }

    /*
    public class EntityWaveforms
    {
        List<EMWaveForm> waveforms;
        double Magnatude;
        string EntityName;
    }*/


}
