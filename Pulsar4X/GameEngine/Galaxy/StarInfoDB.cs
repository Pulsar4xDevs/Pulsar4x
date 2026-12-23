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
        }
    }
}
