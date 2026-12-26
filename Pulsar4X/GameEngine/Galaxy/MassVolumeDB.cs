using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using Pulsar4X.Orbital;
using Pulsar4X.Sensors;
using Pulsar4X.Storage;
using Pulsar4X.Datablobs;

namespace Pulsar4X.Galaxy
{
    public class MassVolumeDB : BaseDataBlob, ISensorCloneMethod
    {

        /// <summary>
        /// Mass in KG of this entity discounting cargo and fuel
        /// </summary>
        public double MassDry { get; internal set; }

        /// <summary>
        /// Mass in Kg of this entity including all cargo and fuel, and the hull it has in tow (<see cref="TowedMass"/>)
        /// </summary>
        public double MassTotal {get; private set;}

        /// <summary>
        /// Mass in Kg of the hull this ship has in tow, cargo and fuel included; 0 with none (<see cref="Pulsar4X.Towing.Tow"/>).
        /// In <see cref="MassTotal"/>, never in <see cref="MassDry"/>: whatever pushes the ship pushes both.
        /// </summary>
        [JsonProperty]
        public double TowedMass { get; private set; }

        /// <summary>
        /// Volume_km3 of this entity in Km^3.
        /// </summary>
        public double Volume_km3 { get; internal set; }

        /// <summary>
        /// Gets the volume in m^3.
        /// </summary>
        /// <value>The volume m^3.</value>
        [JsonIgnore]
        public double Volume_m3 {
            get { return Volume_km3 * 1e9; }
            set { Volume_km3 = value / 1e9; }
        }

        /// <summary>
        /// The density of the body in g/cm^3
        /// </summary>
        public double DensityDry_gcm
        {
            get { return DensityDry_kgm * 1000;}
            internal set { DensityDry_kgm = value * 0.001; }
        }

        public double DensityDry_kgm { get; set; }

        /// <summary>
        /// The Average Radius in AU.
        /// </summary>
        public double RadiusInAU
        {
            get { return Distance.MToAU(RadiusInM); }
            set { RadiusInM = Distance.AuToMt(value); }
        }

        /// <summary>
        /// The Average Radius in Km.
        /// </summary>
        public double RadiusInKM
        {
            get { return RadiusInM / 1000; }
            internal set { RadiusInM = value * 1000; }
        }

        public double RadiusInM { get; internal set; }

        /// <summary>
        /// Measure on the gravity of a planet at its surface.
        /// In Earth Gravities (Gs).
        /// </summary>
        [JsonIgnore]
        public double SurfaceGravity => GeneralMath.GetStandardGravitationAttraction(MassDry, RadiusInKM * 1000);

        public MassVolumeDB()
        {
        }

        /// <summary>
        /// Generates a new MassVolumeDB from mass and radius_au, calculating density and volume.
        /// </summary>
        /// <param name="mass">DryMass in Kg.</param>
        /// <param name="radius_au">Radius in AU</param>
        /// <returns></returns>
        public static MassVolumeDB NewFromMassAndRadius_AU(double mass, double radius_au)
        {
            var mvDB = new MassVolumeDB {MassDry = mass, RadiusInAU = radius_au, Volume_km3 = CalculateVolume_Km3(radius_au)};
            mvDB.DensityDry_gcm = CalculateDensity(mass, mvDB.Volume_m3);
            mvDB.MassTotal = mass;
            return mvDB;
        }

        /// <summary>
        ///
        /// </summary>
        /// <param name="mass">DryMass</param>
        /// <param name="radius_m"></param>
        /// <returns></returns>
        public static MassVolumeDB NewFromMassAndRadius_m(double mass, double radius_m)
        {
            var mvDB = new MassVolumeDB {MassDry = mass, RadiusInM = radius_m, Volume_m3 = CalculateVolume_m3(radius_m)};
            mvDB.DensityDry_gcm = CalculateDensity(mass, mvDB.Volume_m3);
            mvDB.MassTotal = mass;
            return mvDB;
        }

        /// <summary>
        /// Generates a n ew MassVolumeDB from mass and density, calculating radius_au and volume.
        /// </summary>
        /// <param name="mass">DryMass in Kg</param>
        /// <param name="density">Density in Kg/cm^3</param>
        /// <returns></returns>
        public static MassVolumeDB NewFromMassAndDensity(double mass, double density)
        {
            var mvDB = new MassVolumeDB {MassDry = mass, DensityDry_gcm = density, Volume_km3 = MassVolumeProcessor.CalculateVolume_Km3_FromMassAndDesity(mass, density), RadiusInAU = CalculateRadius_Au(mass, density)};
            mvDB.MassTotal = mass;
            return mvDB;
        }

        /// <summary>
        /// Generates a new MassVolumeDB from mass and volume, calculating deinsity and radius_au.
        /// </summary>
        /// <param name="mass">DryMass in Kg</param>
        /// <param name="volume">Density in m^3</param>
        /// <returns></returns>
        public static MassVolumeDB NewFromMassAndVolume(double mass, double volume_m3)
        {
            var density = CalculateDensity(mass, volume_m3);
            var rad = CalculateRadius_m(mass, density);
            var mvDB = new MassVolumeDB { MassDry = mass, Volume_m3 = volume_m3, DensityDry_gcm = density, RadiusInM = rad };
            mvDB.MassTotal = mass;
            return mvDB;
        }

        public MassVolumeDB(MassVolumeDB massVolumeDB)
        {
            MassDry = massVolumeDB.MassDry;
            MassTotal = massVolumeDB.MassTotal;
            TowedMass = massVolumeDB.TowedMass;
            DensityDry_gcm = massVolumeDB.DensityDry_gcm;
            RadiusInAU = massVolumeDB.RadiusInAU;
            Volume_km3 = massVolumeDB.Volume_km3;
        }

        public override object Clone()
        {
            return new MassVolumeDB(this);
        }

        /// <summary>
        /// Note that this does not update the density. density is dry.
        /// This function is here so we can keep MassTotal private setter.
        /// </summary>
        /// <param name="cargo">optional CargoStorageDB, saves time looking it up</param>
        public void UpdateMassTotal(CargoStorageDB cargo)
        {
            MassTotal = MassDry + cargo.TotalStoredMass + TowedMass;
        }

        /// <summary>
        /// Note that this does not update the density. density is dry.
        /// This function is here so we can keep MassTotal private setter.
        /// </summary>
        public void UpdateMassTotal()
        {
            if (!OwningEntity.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            UpdateMassTotal(cargoStorageDB);
        }

        /// <summary>The hull in tow now masses this much, kg (0: nothing in tow).</summary>
        internal void SetTowed(double towedMass_kg)
        {
            MassTotal += towedMass_kg - TowedMass;
            TowedMass = towedMass_kg;
        }

        /// <summary>A new dry mass and volume, as <see cref="NewFromMassAndVolume"/> makes them, with the cargo aboard on top.</summary>
        internal void SetDry(double mass, double volume_m3)
        {
            var dry = NewFromMassAndVolume(mass, volume_m3);
            MassDry = dry.MassDry;
            Volume_m3 = dry.Volume_m3;
            DensityDry_gcm = dry.DensityDry_gcm;
            RadiusInM = dry.RadiusInM;
            UpdateMassTotal();
        }

        /// <summary>
        /// Total mass of an entity with no cargo store, whose propellant is held on its thrust ability (a launched
        /// missile), as the propellant burns. Density is dry and is not changed.
        /// </summary>
        internal void SetMassTotal(double massTotal_kg)
        {
            MassTotal = massTotal_kg;
        }


        /// <summary>
        /// Calculates volume in Km^3 from a radius in Au.
        /// </summary>
        /// <param name="radius">Radius in AU</param>
        /// <returns>Volume_km3 in Km^3</returns>
        public static double CalculateVolume_Km3(double radius_au)
        {
            return (4.0 / 3.0) * Math.PI * Math.Pow(Distance.AuToKm(radius_au), 3);
        }

        /// <summary>
        /// Calculates volume in m^3 from a radius of meters
        /// </summary>
        /// <param name="radius_m"></param>
        /// <returns></returns>
        public static double CalculateVolume_m3(double radius_m)
        {
            return (4.0 / 3.0) * Math.PI * Math.Pow(radius_m, 3);
        }

        /// <summary>
        /// Calculate density from mass(kg) and volume(m^3)
        /// </summary>
        /// <param name="mass">Mass in Kg</param>
        /// <param name="volume">Volume in m^3</param>
        /// <returns>Density in g/cm^3</returns>
        public static double CalculateDensity(double mass, double volume_m3)
        {
            double densityinkg_m3 = mass / volume_m3; // convert volume to meters cube now to make later conversions eaiser.

            // now convert to g/cm^3
            return densityinkg_m3 * 0.001;
        }

        /// <summary>
        /// Calculates the radius_au of a body from mass and densitiy using the formular:
        /// <c>r = ((3M)/(4pD))^(1/3)</c>
        /// Where p = PI, D = Density, and M = Mass.
        /// </summary>
        /// <param name="mass">The mass of the body in Kg</param>
        /// <param name="density">The density in g/cm^2</param>
        /// <returns>The radius_au in AU</returns>
        public static double CalculateRadius_Au(double mass, double density)
        {
            double radius = Math.Pow((3 * mass) / (4 * Math.PI * (density / 1000)), 0.3333333333); // density / 1000 changes it from g/cm2 to Kg/cm3, needed because mass in is KG.
            // 0.3333333333 should be 1/3 but 1/3 gives radius_au of 0.999999 for any mass/density pair, so i used 0.3333333333
            return Distance.KmToAU(radius / 1000 / 100);     // convert from cm to AU.
        }

        public static double CalculateRadius_m(double mass, double density)
        {
            double radius = Math.Pow((3 * mass) / (4 * Math.PI * (density / 1000)), 0.3333333333); // density / 1000 changes it from g/cm2 to Kg/cm3, needed because mass in is KG.
            // 0.3333333333 should be 1/3 but 1/3 gives radius_au of 0.999999 for any mass/density pair, so i used 0.3333333333
            return Distance.KmToM(radius / 1000 / 100);     // convert from cm to AU.
        }

        public BaseDataBlob SensorClone(SensorInfoDB sensorInfo)
        {
            return new MassVolumeDB(this, sensorInfo);
        }

        MassVolumeDB(MassVolumeDB massVolumeDB, SensorInfoDB sensorInfo)
        {
            Update(massVolumeDB, sensorInfo);
        }

        public void SensorUpdate(SensorInfoDB sensorInfo)
        {
            if (!sensorInfo.DetectedEntity.TryGetDataBlob<MassVolumeDB>(out var detectedEntityMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            Update(detectedEntityMassVolumeDB, sensorInfo);
        }

        void Update(MassVolumeDB originalDB, SensorInfoDB sensorInfo)
        {
            //TODO: add rand from sensorInfo.
            MassDry = originalDB.MassDry;
            DensityDry_gcm = originalDB.DensityDry_gcm;
            RadiusInAU = originalDB.RadiusInAU;
            Volume_km3 = originalDB.Volume_km3;
        }
    }
}
