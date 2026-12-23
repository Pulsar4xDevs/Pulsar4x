using Newtonsoft.Json;
using System;
using Pulsar4X.Orbital;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using System.Collections.Generic;
using Pulsar4X.Names;
using Pulsar4X.Sensors;
using Pulsar4X.Datablobs;

namespace Pulsar4X.Galaxy
{
    public class StarInfoDB : BaseDataBlob, ISensorCloneMethod
    {
        public new static List<Type> GetDependencies() => new List<Type>() { typeof(NameDB), typeof(MassVolumeDB) };

        /// <summary>
        /// Age of this star. Fluff.
        /// </summary>
        [PublicAPI]
        public double Age { get; internal set; }

        /// <summary>
        /// Effective ("Photosphere") temperature in Degrees C.
        /// Affects habitable zone.
        /// </summary>
        [PublicAPI]
        public double Temperature { get; internal set; }

        /// <summary>
        /// Luminosity of this star. Fluff.
        /// </summary>
        [PublicAPI]
        public double Luminosity { get; internal set; }

        /// <summary>
        /// Star class. Mostly fluff (affects SystemGeneration).
        /// </summary>
        [PublicAPI]
        public string Class { get; internal set; }

        /// <summary>
        /// Main Type. Mostly fluff (affects SystemGeneration).
        /// </summary>
        [PublicAPI]
        public SpectralType SpectralType { get; internal set; }

        /// <summary>
        /// Subtype.  Mostly fluff (affects SystemGeneration).
        /// number from  0 (hottest) to 9 (coolest)
        /// </summary>
        [PublicAPI]
        public ushort SpectralSubDivision { get; internal set; }

        /// <summary>
        /// LuminosityClass. Fluff.
        /// </summary>
        [PublicAPI]
        public LuminosityClass LuminosityClass { get; internal set; }

        /// <summary>True for a neutron star whose beams sweep the system.</summary>
        [PublicAPI]
        public bool IsPulsar { get; internal set; }

        /// <summary>Time of one turn, s. Only neutron stars have one; 0 for the rest.</summary>
        [PublicAPI]
        public double SpinPeriod_s { get; internal set; }

        /// <summary>Surface magnetic field, tesla. Only neutron stars have one; 0 for the rest.</summary>
        [PublicAPI]
        public double MagneticField_T { get; internal set; }

        /// <summary>Half the opening angle of each of a pulsar's two beams, degrees. 0 for the rest.</summary>
        [PublicAPI]
        public double BeamHalfAngle_deg { get; internal set; }

        /// <summary>True for a black hole with hot gas falling into it: it has no light of its own, but the gas shines in X-rays.</summary>
        [PublicAPI]
        public bool HasAccretionDisk { get; internal set; }

        /// <summary>
        /// What a pulsar's beams or an accretion disk radiate, Sun = 1: X-rays, and radio from a pulsar. Not part of
        /// <see cref="Luminosity"/>, the star's own light.
        /// </summary>
        [PublicAPI]
        public double HighEnergyLuminosity { get; internal set; }

        /// <summary>
        /// False for a black hole, which gives no light, and a neutron star, whose light is X-rays: no distance from them is
        /// mild. The habitable radii of these mean nothing.
        /// </summary>
        [JsonIgnore]
        public bool HasHabitableZone => Luminosity > 0 && !StarTypes.IsNeutronStarOrBlackHole(SpectralType);

        /// <summary>
        /// Calculates and sets the Habitable Zone of this star based on it Luminosity.
        /// calculated according to this site: http://www.planetarybiology.com/calculating_habitable_zone.html
        /// </summary>
        [PublicAPI]
        [JsonIgnore]
        public double EcoSphereRadius_AU => (MinHabitableRadius_AU + MaxHabitableRadius_AU) / 2;

        [JsonIgnore]
        public double EcoSphereRadius_m => (MinHabitableRadius_m + MaxHabitableRadius_m) / 2;
        /// <summary>
        /// Minimum edge of the Habitable Zone (in AU)
        /// </summary>
        [PublicAPI]
        [JsonIgnore]
        public double MinHabitableRadius_AU => Math.Sqrt(Luminosity / 1.1);

        [JsonIgnore]
        public double MinHabitableRadius_m => Distance.AuToMt(MinHabitableRadius_AU);
        /// <summary>
        /// Maximum edge of the Habitable Zone (in AU)
        /// </summary>
        [PublicAPI]
        [JsonIgnore]
        public double MaxHabitableRadius_AU => Math.Sqrt(Luminosity / 0.53);

        [JsonIgnore]
        public double MaxHabitableRadius_m => Distance.AuToMt(MaxHabitableRadius_AU);

        /// <summary>The blueprint's premade surface picture for the map (absolute path; null: the map generates one from the
        /// star's type). See <c>StarBlueprint.Surface</c>.</summary>
        [JsonProperty]
        public string? SurfaceTexture { get; internal set; }

        public StarInfoDB() { }

        public StarInfoDB(StarInfoDB starInfoDB)
        {
            Age = starInfoDB.Age;
            Temperature = starInfoDB.Temperature;
            Luminosity = starInfoDB.Luminosity;
            Class = starInfoDB.Class;

            SpectralType = starInfoDB.SpectralType;
            SpectralSubDivision = starInfoDB.SpectralSubDivision;
            LuminosityClass = starInfoDB.LuminosityClass;
            SurfaceTexture = starInfoDB.SurfaceTexture;
            CopyRemnantFields(starInfoDB);
        }

        void CopyRemnantFields(StarInfoDB from)
        {
            IsPulsar = from.IsPulsar;
            SpinPeriod_s = from.SpinPeriod_s;
            MagneticField_T = from.MagneticField_T;
            BeamHalfAngle_deg = from.BeamHalfAngle_deg;
            HasAccretionDisk = from.HasAccretionDisk;
            HighEnergyLuminosity = from.HighEnergyLuminosity;
        }

        public override object Clone()
        {
            return new StarInfoDB(this);
        }

        public BaseDataBlob SensorClone(SensorInfoDB sensorInfo)
        {
            return new StarInfoDB(this, sensorInfo);
        }

        StarInfoDB(StarInfoDB db, SensorInfoDB sensorInfo)
        {
            Update(db, sensorInfo);

        }

        public void SensorUpdate(SensorInfoDB sensorInfo)
        {
            if (!sensorInfo.DetectedEntity.TryGetDataBlob<StarInfoDB>(out var detectedEntityStarInfoDB)) throw new KeyNotFoundException(nameof(StarInfoDB));
            Update(detectedEntityStarInfoDB, sensorInfo);
        }

        void Update(StarInfoDB db, SensorInfoDB sensorInfo)
        {
            Random rng = db.OwningEntity.Manager.RNG;
            float accuracy = sensorInfo.HighestDetectionQuality.SignalQuality;

            Age = SensorTools.RndSigmoid(db.Age, accuracy, rng);
            Temperature = SensorTools.RndSigmoid(db.Temperature, accuracy, rng);
            Luminosity = SensorTools.RndSigmoid(db.Luminosity, accuracy, rng);
            Class = db.Class;

            SpectralType = db.SpectralType;
            SpectralSubDivision = db.SpectralSubDivision;
            LuminosityClass = db.LuminosityClass;
            CopyRemnantFields(db);
        }
    }
}
