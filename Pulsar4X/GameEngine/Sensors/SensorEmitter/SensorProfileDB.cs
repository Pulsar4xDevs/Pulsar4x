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
        [JsonIgnore]
        public double ReflectionCoefficent {get {return Reflectivity * TargetCrossSection_msq;}}

        /// <summary>
        /// Albedo as a function of wavelength (docs/plans/sensor-rework.md, "Wavelength-dependent albedo"): points of
        /// (wavelength nm, albedo), sorted by wavelength, interpolated linearly in log wavelength and held flat past the
        /// ends. Null or empty: <see cref="Reflectivity"/> at every wavelength. Ships get one from their armour
        /// (<see cref="SensorProfileTools.ShipAlbedoCurve"/>): a metal hull reflects radar far better than light.
        /// </summary>
        [JsonProperty]
        public List<AlbedoPoint>? AlbedoCurve;

        /// <summary>The albedo at <paramref name="wavelength_nm"/>: <see cref="AlbedoCurve"/>, or <see cref="Reflectivity"/> without one.</summary>
        public double GetAlbedoAt(double wavelength_nm)
        {
            var curve = AlbedoCurve;
            if (curve == null || curve.Count == 0 || !(wavelength_nm > 0))
                return Reflectivity;
            if (wavelength_nm <= curve[0].Wavelength_nm)
                return curve[0].Albedo;
            for (int i = 1; i < curve.Count; i++)
            {
                var hi = curve[i];
                if (wavelength_nm > hi.Wavelength_nm)
                    continue;
                var lo = curve[i - 1];
                double span = Math.Log(hi.Wavelength_nm) - Math.Log(lo.Wavelength_nm);
                if (span <= 0)
                    return hi.Albedo;
                double t = (Math.Log(wavelength_nm) - Math.Log(lo.Wavelength_nm)) / span;
                return lo.Albedo + (hi.Albedo - lo.Albedo) * t;
            }
            return curve[curve.Count - 1].Albedo;
        }

        /// <summary>Albedo at <paramref name="wavelength_nm"/> × cross section, m²: what a torch or a star at that wavelength sees.</summary>
        public double ReflectionCoefficentAt(double wavelength_nm) => GetAlbedoAt(wavelength_nm) * TargetCrossSection_msq;

        /// <summary>
        /// Sum of <see cref="ReflectedEMSpectra"/>, W, full phase: set with them by
        /// <see cref="SensorProfileTools.UpdateReflectionProfile"/>. With the emissions' sum it bounds what any sensor can
        /// receive from this entity (<see cref="SensorTools.PeakTotal_W"/>), for the scan's early-out.
        /// </summary>
        [JsonIgnore]
        public double PeakReflected_W { get; internal set; } = -1;

        // What the last reflection pass saw, to skip a pass that would give the same numbers (moved under
        // SensorProfileTools.ReflectionRefreshFraction). Not saved: the first pass after a load recomputes.
        [JsonIgnore] internal double[]? LastStarDistances;
        [JsonIgnore] internal int[]? LastStarIds;
        [JsonIgnore] internal double LastReflectionInputs = -1;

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
            AlbedoCurve = db.AlbedoCurve == null ? null : new List<AlbedoPoint>(db.AlbedoCurve);
        }

        public override object Clone()
        {
            return new SensorProfileDB(this);
        }
    }

    /// <summary>One point of a wavelength-dependent albedo (<see cref="SensorProfileDB.AlbedoCurve"/>).</summary>
    public struct AlbedoPoint
    {
        public double Wavelength_nm;
        public double Albedo;

        public AlbedoPoint(double wavelength_nm, double albedo)
        {
            Wavelength_nm = wavelength_nm;
            Albedo = albedo;
        }
    }

    /// <summary>
    /// What an emission is, for the parts that follow the entity's state (docs/plans/sensor-rework.md, phase 2b): a drive
    /// plume scales with the current throttle, a reactor with its current output. Fixed is everything else (hull heat,
    /// colonies, stars, torches).
    /// </summary>
    public enum EmissionKind
    {
        Fixed = 0,
        Drive = 1,
        Reactor = 2,
        Hull = 3,
    }

    public struct EMData
    {
        internal ComponentInstance Instance;
        internal Entity SourceEntity;
        public EMWaveForm WaveForm;
        public double Magnitude;
        /// <summary>What this emission is: <see cref="EmissionKind.Drive"/> and <see cref="EmissionKind.Reactor"/> scale with the entity's state when received.</summary>
        public EmissionKind Kind;
        /// <summary>
        /// A torch pointed somewhere (<see cref="SensorReceiverAbility.Pointing"/>): the beam's axis, absolute unit vector,
        /// and its half-angle. A listener inside the cone hears the main beam; one outside hears
        /// <see cref="SidelobeShare"/> of it. Null axis: everyone hears the main beam (an omnidirectional sweep).
        /// </summary>
        public Vector3? BeamAxis;
        public double BeamHalfAngle_rad;
        public double SidelobeShare;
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
