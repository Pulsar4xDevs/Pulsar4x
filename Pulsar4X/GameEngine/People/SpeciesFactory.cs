using System;
using System.Collections.Generic;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Names;

namespace Pulsar4X.People
{
    public static class SpeciesFactory
    {
        public static Entity CreateFromBlueprint(StarSystem system, SpeciesBlueprint speciesBlueprint)
        {
            var species = Entity.Create();

            system.AddEntity(species, new List<BaseDataBlob>() {
                new NameDB(speciesBlueprint.Name),
                CreateDB(speciesBlueprint),
            });

            return species;
        }

        public static SpeciesDB CreateDB(SpeciesBlueprint speciesBlueprint) => new SpeciesDB()
        {
            BaseGravity = speciesBlueprint.Gravity.Ideal ?? 0,
            MinimumGravityConstraint = speciesBlueprint.Gravity.Minimum ?? 0,
            MaximumGravityConstraint = speciesBlueprint.Gravity.Maximum ?? 0,
            BasePressure = speciesBlueprint.Pressure.Ideal ?? 0,
            MinimumPressureConstraint = speciesBlueprint.Pressure.Minimum ?? 0,
            MaximumPressureConstraint = speciesBlueprint.Pressure.Maximum ?? 0,
            BaseTemperature = speciesBlueprint.Temperature.Ideal ?? 0,
            MinimumTemperatureConstraint = speciesBlueprint.Temperature.Minimum ?? 0,
            MaximumTemperatureConstraint = speciesBlueprint.Temperature.Maximum ?? 0,
            BreathableGasSymbol = speciesBlueprint.BreathableGasSymbol ?? "O2",
            PortraitPack = string.IsNullOrWhiteSpace(speciesBlueprint.PortraitPack) ? "human" : speciesBlueprint.PortraitPack,
        };

        public static Entity CreateSpeciesHuman(Entity faction, EntityManager systemEntityManager)
        {
            NameDB name = new NameDB("Human");
            SpeciesDB speciesDB = CreateSpeciesDB_Human();
            var blobs = new List<BaseDataBlob> {name, speciesDB};
            Entity species = Entity.Create();
            species.FactionOwnerID = faction.Id;
            systemEntityManager.AddEntity(species, blobs);
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            factionInfoDB.Species.Add(species);
            SpeciesCargo.RegisterOwned(faction);
            return species;
        }

        private static SpeciesDB CreateSpeciesDB_Human()
        {
            double baseGravity = 1.0;
            double minimumGravityConstraint = 0.1;
            double maximumGravityConstraint = 1.9;
            double basePressure = 1.0;
            double minimumPressureConstraint = 0.4;
            double maximumPressureConstraint = 4.0;
            double baseTemperature = 14.0;
            double minimumTemperatureConstraint = -15.0;
            double maximumTemperatureConstraint = 45.0;
            SpeciesDB species = new SpeciesDB(baseGravity,
                minimumGravityConstraint, maximumGravityConstraint,
                basePressure, minimumPressureConstraint,
                maximumPressureConstraint, baseTemperature,
                minimumTemperatureConstraint, maximumTemperatureConstraint);

            return species;
        }

        public static Entity CreateSpeciesFromBlobs(Entity faction, EntityManager globalManager, NameDB nameDB, SpeciesDB speciesDB)
        {
            var blobs = new List<BaseDataBlob> { nameDB, speciesDB };
            Entity species = Entity.Create();
            species.FactionOwnerID = faction.Id;
            globalManager.AddEntity(species, blobs);
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            factionFactionInfoDB.Species.Add(species);
            SpeciesCargo.RegisterOwned(faction);
            return species;
        }

        /// <summary>
        ///
        /// </summary>
        /// <param name="faction"></param>
        /// <param name="systemEntityManager"></param>
        /// <param name="planetEntity"></param>
        /// <returns></returns>
        public static Entity CreateSpeciesForPlanet(Entity faction, EntityManager systemEntityManager, Entity planetEntity)
        {
            NameDB name = new NameDB("somename"); //where should we get the name from? maybe we should pass a string here.
            SpeciesDB speciesDB = CreateSpeciesDB_FromPlanet(planetEntity, systemEntityManager.RNG);
            var blobs = new List<BaseDataBlob> {name, speciesDB};
            Entity species = Entity.Create();
            species.FactionOwnerID = faction.Id;
            systemEntityManager.AddEntity(species, blobs);
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            factionInfoDB.Species.Add(species);
            SpeciesCargo.RegisterOwned(faction);
            return species;
        }

        private static SpeciesDB CreateSpeciesDB_FromPlanet(Entity planetEntity, Random rng)
        {

            if (!planetEntity.TryGetDataBlob<MassVolumeDB>(out var masvolinfo)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            if (!planetEntity.TryGetDataBlob<SystemBodyInfoDB>(out var sysbodyinfo)) throw new KeyNotFoundException(nameof(SystemBodyInfoDB));
            if (!planetEntity.TryGetDataBlob<AtmosphereDB>(out var atmoinfo)) throw new KeyNotFoundException(nameof(AtmosphereDB));


            //throw new NotImplementedException();
            double baseGravity = masvolinfo.SurfaceGravity;
            double minimumGravityConstraint = 0.1;//rnd.Next(planetInfo.SurfaceGravity, 0.1);
            double maximumGravityConstraint = 1.9;
            double basePressure = atmoinfo.Pressure;
            double minimumPressureConstraint = 0.4;
            double maximumPressureConstraint = 4.0;
            double baseTemperature = sysbodyinfo.BaseTemperature;
            double minimumTemperatureConstraint = -15.0;
            double maximumTemperatureConstraint = 45.0;
            SpeciesDB species = new SpeciesDB(baseGravity,
                minimumGravityConstraint, maximumGravityConstraint,
                basePressure, minimumPressureConstraint,
                maximumPressureConstraint, baseTemperature,
                minimumTemperatureConstraint, maximumTemperatureConstraint);

            return species;
        }
    }
}
