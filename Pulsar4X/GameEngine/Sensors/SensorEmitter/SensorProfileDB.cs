using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Components;
using Pulsar4X.Orbital;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;

namespace Pulsar4X.Sensors
{
    public class SensorProfileDB : BaseDataBlob
    {
        //Currently Unused.
        /*
        internal double GravSig
        {
            get
            {
                if (OwningEntity.HasDataBlob<MassVolumeDB>())
                    return OwningEntity.GetDataBlob<MassVolumeDB>().Mass;
                else
                    return 0;
            }
        }*/

        /// <summary>
        /// Cross section in square metres: π r² from the entity's <see cref="MassVolumeDB"/>, 0 without one (a colony, a crate).
        /// Read fresh each time, so a rock that loses mass or a refitted ship reflects at its new size.
        /// </summary>
        [JsonIgnore]
        public double TargetCrossSection_msq
        {
            get
            {
                if (OwningEntity != null && OwningEntity.TryGetDataBlob<MassVolumeDB>(out var massVolume))
                    return Math.PI * massVolume.RadiusInM * massVolume.RadiusInM;
                return 0;
            }
        }

        /// <summary>
        /// Albedo, 0-1: the share of starlight the entity reflects. Bodies take their <see cref="SystemBodyInfoDB.Albedo"/>
        /// (<see cref="SensorTools.PlanetEmmisionSig"/>), the doom asteroid <see cref="Pulsar4X.Galaxy.AsteroidFactory.DoomAlbedo"/>.
        /// The default, <see cref="DefaultReflectivity"/>, is for ships: painted hull, radiators and foil.
        /// </summary>
        //TODO make this a bit more complex so it reflects different amounts at different wavelengths
        //this will define how effective active sensors are, and will increase a ships detection when its closer to a star.
        [JsonProperty]
        public double Reflectivity = DefaultReflectivity;

        /// <summary>Albedo of an entity that sets none: a ship. See docs/plans/sensor-rework.md.</summary>
        public const double DefaultReflectivity = 0.5;

        /// <summary>
        /// Albedo × cross section, m². Multiplied by the starlight flux at the entity (W/m²) it gives the reflected power, W.
        /// </summary>
        public double ReflectionCoefficent {get {return Reflectivity * TargetCrossSection_msq;}}

        /// <summary>
        /// Starlight this entity reflects, one entry per star waveform: watts as seen from straight behind the star (full
        /// phase). The sensor applies the phase (<see cref="SensorTools.ReflectionPhase"/>) and distance. Set hourly by
        /// <see cref="SensorReflectionProcessor"/> (<see cref="SensorProfileTools.UpdateReflectionProfile"/>).
        /// </summary>
        //public Dictionary<EMWaveForm, double> ReflectedEMSpectra { get; } = new Dictionary<EMWaveForm, double>();
        public List<EMData> ReflectedEMSpectra { get; } = new();
        internal DateTime LastDatetimeOfReflectionSet = new DateTime();
        internal Vector3 LastPositionOfReflectionSet = new Vector3();


        /// <summary>
        /// Multiple Emissions make up the signature of the entity, in watts.
        /// the volume of each emission can increase and decrease, ie by running engines for movement, or active sensors.
        /// </summary>
        /// <key>defines the average and dropout wavelengths in nanometers</key>
        /// <value>the volume or magnatude of the spectra</value>
        //public Dictionary<EMWaveForm, double> EmittedEMSpectra { get; } = new Dictionary<EMWaveForm, double>();

        public List<EMData> EmittedEMSpectra = new();

        /// <summary>
        /// Torches of the entity's active sensors, fire controls and seekers while they are on, by source (a component
        /// instance id, or "seeker" on a missile): an isotropic emission of the torch's effective power
        /// (<see cref="ActiveSensorMath.EffectiveIsotropicPower_W"/>) at its band. Kept apart from
        /// <see cref="EmittedEMSpectra"/>, which <see cref="SensorProfileTools.SetProfileDB"/> rebuilds from the components.
        /// Every other faction's receivers hear these like any emission.
        /// </summary>
        [JsonProperty]
        public Dictionary<string, EMData> TorchEmissions = new();

        public SensorProfileDB() { }

        public SensorProfileDB(SensorProfileDB db)
        {
            //EmittedEMSpectra = new Dictionary<EMWaveForm, double>(db.EmittedEMSpectra);
            //ReflectedEMSpectra = new Dictionary<EMWaveForm, double>(db.ReflectedEMSpectra);
            EmittedEMSpectra = new List<EMData>( db.EmittedEMSpectra);
            ReflectedEMSpectra = new List<EMData>( db.ReflectedEMSpectra);
            TorchEmissions = new Dictionary<string, EMData>(db.TorchEmissions);
            Reflectivity = db.Reflectivity;
        }

        public override object Clone()
        {
            return new SensorProfileDB(this);
        }
    }

    public struct EMData
    {
        internal ComponentInstance Instance;
        internal Entity SourceEntity;
        public EMWaveForm WaveForm;
        public double Magnitude;
        public float StateLoad
        {
            get
            {
                if (Instance != null)
                    return Instance.ComponentLoadPercent;
                else return 1;
            }
        }

        public string GetName
        {
            get
            {
                if(Instance != null)
                    return Instance.Name;
                else if (SourceEntity != null)
                    return SourceEntity.GetOwnersName();
                else
                    return "Unknown EM Signature";
            }
        }

    }
}
