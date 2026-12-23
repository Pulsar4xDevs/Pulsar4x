using System;
using System.Linq;
using System.Collections.Generic;
using Pulsar4X.Orbital;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.JumpPoints;
using Pulsar4X.Names;
using Pulsar4X.Orbits;
using Pulsar4X.Sensors;
using Pulsar4X.Engine;
using Pulsar4X.Movement;
using Pulsar4X.Blueprints;
using Pulsar4X.Modding;
using Pulsar4X.Api;

namespace Pulsar4X.Galaxy
{
    public class StarSystemFactory
    {
        internal GalaxyFactory GalaxyGen;
        private SystemBodyFactory _systemBodyFactory;
        private StarFactory _starFactory;

        public StarSystemFactory(GalaxyFactory galaxyGen)
        {
            GalaxyGen = galaxyGen;
            _systemBodyFactory = new SystemBodyFactory(GalaxyGen);
            _starFactory = new StarFactory(GalaxyGen);
        }

        public StarSystemFactory(Game game)
        {
            GalaxyGen = game.GalaxyGen;
            _systemBodyFactory = new SystemBodyFactory(GalaxyGen);
            _starFactory = new StarFactory(GalaxyGen);
        }

        public StarSystem CreateSystem(Game game, string name, int seed, bool initialiseAllMinerals = false)
        {
            StarSystem newSystem = new StarSystem();
            newSystem.Initialize(game, name, seed);

            var rngValue = newSystem.RNGNextDouble();
            int numStars = game.Settings.StarChances.Select(rngValue);
            List<Entity> stars = _starFactory.CreateStarsForSystem(newSystem, numStars, game.TimePulse.GameGlobalDateTime);

            foreach (Entity star in stars)
            {
                _systemBodyFactory.GenerateSystemBodiesForStar(game.StartingGameData, newSystem, star, game.TimePulse.GameGlobalDateTime);
            }

            // Jump points come from the galaxy graph when the system is attached (LazyGalaxy.Attach).
            JPSurveyFactory.GenerateJPSurveyPoints(newSystem);

            // Go through all the created entities and set them to be neutral
            foreach(var entity in newSystem.GetAllEntites())
            {
                entity.FactionOwnerID = Game.NeutralFactionId;
            }

            //add this system to the GameMaster's Known Systems list.
            if (!game.GameMasterFaction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            factionInfoDB.KnownSystems.Add(newSystem.ID);
            OrbitProcessor.UpdateSystemOrbits(newSystem, game.TimePulse.GameGlobalDateTime); //sets the positions of all the entites.

            // Generate Minerals if requested
            if (initialiseAllMinerals)
            {
                foreach (BodyType bodyType in Enum.GetValues(typeof(BodyType)))
                {
                    foreach (Entity entity in newSystem.GetEntitiesOfAllBodiesOfType(bodyType))
                    {
                        _systemBodyFactory.MineralGeneration(game.StartingGameData.Minerals.Values.ToList(), newSystem, entity);
                    }
                }
            }

            newSystem.BeginRuntimeStream();
            return newSystem;
        }


        public StarSystem CreateTestSystem(Game game, int x = 0, int y = 0)
        {

            StarSystem sol = new StarSystem();
            sol.Initialize(game, "something", -1);

            Entity sun = _starFactory.CreateStar(sol, UniversalConstants.Units.SolarMassInKG, UniversalConstants.Units.SolarRadiusInAu, 4.6E9, "G", 5778, 1, SpectralType.G, "something");
            if (!sun.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            positionDB.AbsolutePosition += new Vector3(x, y, 0);

            if (!sun.TryGetDataBlob<MassVolumeDB>(out var sunMVDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));

            SystemBodyInfoDB mercuryBodyDB = new SystemBodyInfoDB { BodyType = BodyType.Terrestrial, SupportsPopulations = true, Albedo = 0.068f }; //Albedo = 0.068f
            MassVolumeDB mercuryMVDB = MassVolumeDB.NewFromMassAndRadius_AU(3.3022E23, Distance.KmToAU(2439.7));
            NameDB mercuryNameDB = new NameDB("LOLXDWTF");
            double mercurySemiMajAxis = 0.387098;
            double mercuryEccentricity = 0.205630;
            double mercuryInclination = 0;
            double mercuryLoAN = 48.33167;
            double mercuryLoP = 77.45645;
            double mercuryMeanLongd = 252.25084;
            OrbitDB mercuryOrbitDB = OrbitDB.FromMajorPlanetFormat(sun, sunMVDB.MassDry, mercuryMVDB.MassDry, mercurySemiMajAxis, mercuryEccentricity, mercuryInclination, mercuryLoAN, mercuryLoP, mercuryMeanLongd, GalaxyGen.Settings.J2000);
            PositionDB mercuryPositionDB = new PositionDB(mercuryOrbitDB.GetPosition(game.TimePulse.GameGlobalDateTime), sun);
            //AtmosphereDB mercuryAtmo = new AtmosphereDB();
            SensorProfileDB sensorProfile = new SensorProfileDB();
            mercuryPositionDB.AbsolutePosition += new Vector3(x, y, 0);
            Entity mercury = Entity.Create();
            sol.AddEntity(mercury, new List<BaseDataBlob>{sensorProfile, mercuryPositionDB, mercuryBodyDB, mercuryMVDB, mercuryNameDB, mercuryOrbitDB});
            _systemBodyFactory.MineralGeneration(game.StartingGameData.Minerals.Values.ToList(), sol, mercury);
            SensorTools.PlanetEmmisionSig(sensorProfile, mercuryBodyDB, mercuryMVDB);

            SystemBodyInfoDB venusBodyDB = new SystemBodyInfoDB { BodyType = BodyType.Terrestrial, SupportsPopulations = true, Albedo = 0.77f };
            MassVolumeDB venusMVDB = MassVolumeDB.NewFromMassAndRadius_AU(4.8676E24, Distance.KmToAU(6051.8));
            NameDB venusNameDB = new NameDB("AYLMAOROFL");
            double venusSemiMajAxis = 0.72333199;
            double venusEccentricity = 0.00677323;
            double venusInclination = 0;
            double venusLoAN = 76.68069;
            double venusLoP = 131.53298;
            double venusMeanLongd = 181.97973;
            OrbitDB venusOrbitDB = OrbitDB.FromMajorPlanetFormat(sun, sunMVDB.MassDry, venusMVDB.MassDry, venusSemiMajAxis, venusEccentricity, venusInclination, venusLoAN, venusLoP, venusMeanLongd, GalaxyGen.Settings.J2000);
            PositionDB venusPositionDB = new PositionDB(venusOrbitDB.GetPosition(game.TimePulse.GameGlobalDateTime), sun);
            sensorProfile = new SensorProfileDB();
            Entity venus = Entity.Create();
            sol.AddEntity(venus, new List<BaseDataBlob> { sensorProfile, venusPositionDB, venusBodyDB, venusMVDB, venusNameDB, venusOrbitDB });
            _systemBodyFactory.MineralGeneration(game.StartingGameData.Minerals.Values.ToList(), sol, venus);
            SensorTools.PlanetEmmisionSig(sensorProfile, venusBodyDB, venusMVDB);

            SystemBodyInfoDB planetBodyDB = new SystemBodyInfoDB { BodyType = BodyType.Terrestrial, SupportsPopulations = true, Albedo = 0.306f };
            MassVolumeDB planetMVDB = MassVolumeDB.NewFromMassAndRadius_AU(5.9726E24, Distance.KmToAU(6378.1));
            NameDB planetNameDB = new NameDB("OMG");
            double planetSemiMajorAxisAU = 1.00000011;
            double planetEccentricity = 0.01671022;
            double planetEclipticInclination = 0;
            double planetLoAN = -11.26064;
            double planetAoP = 102.94719;
            double planetMeanAnomaly = 100.46435;
            OrbitDB planetOrbitDB = OrbitDB.FromMajorPlanetFormat(sun, sunMVDB.MassDry, planetMVDB.MassDry, planetSemiMajorAxisAU, planetEccentricity, planetEclipticInclination, planetLoAN, planetAoP, planetMeanAnomaly, GalaxyGen.Settings.J2000);
            planetBodyDB.Tectonics = TectonicActivity.EarthLike;
            PositionDB planetPositionDB = new PositionDB(planetOrbitDB.GetPosition(game.TimePulse.GameGlobalDateTime), sun);
            var atmoGasses = new Dictionary<string, float>();
            atmoGasses.Add(game.StartingGameData.AtmosphericGas[CoreIds.Nitrogen].UniqueID, 0.78f);
            atmoGasses.Add(game.StartingGameData.AtmosphericGas[CoreIds.Oxygen].UniqueID, 0.12f);
            atmoGasses.Add(game.StartingGameData.AtmosphericGas[CoreIds.WaterVapour].UniqueID, 0.01f);
            AtmosphereDB planetAtmosphereDB = new AtmosphereDB(1f, true, 71, 1f, 1f, 57.2f, atmoGasses);
            sensorProfile = new SensorProfileDB();
            Entity planet = Entity.Create();
            sol.AddEntity(planet, new List<BaseDataBlob> {sensorProfile, planetPositionDB, planetBodyDB, planetMVDB, planetNameDB, planetOrbitDB, planetAtmosphereDB });
            _systemBodyFactory.HomeworldMineralGeneration(game.StartingGameData.Minerals.Values.ToList(), sol, planet);
            SensorTools.PlanetEmmisionSig(sensorProfile, planetBodyDB, planetMVDB);


            SystemBodyInfoDB lunaBodyDB = new SystemBodyInfoDB { BodyType = BodyType.Moon, SupportsPopulations = true };
            MassVolumeDB lunaMVDB = MassVolumeDB.NewFromMassAndRadius_AU(0.073E24, Distance.KmToAU(1738.14));
            NameDB lunaNameDB = new NameDB("NOWAY");
            double lunaSemiMajAxis = Distance.KmToAU(0.3844E6);
            double lunaEccentricity = 0.0549;
            double lunaInclination = 0;//5.1;
            // Next three values are unimportant. Luna's LoAN and AoP regress/progress by one revolution every 18.6/8.85 years respectively.
            // Our orbit code it not advanced enough to deal with LoAN/AoP regression/progression.
            double lunaLoAN = 125.08;
            double lunaAoP = 318.0634;
            double lunaMeanAnomaly = 115.3654;
            OrbitDB lunaOrbitDB = OrbitDB.FromAsteroidFormat(planet, planetMVDB.MassDry, lunaMVDB.MassDry, lunaSemiMajAxis, lunaEccentricity, lunaInclination, lunaLoAN, lunaAoP, lunaMeanAnomaly, GalaxyGen.Settings.J2000);
            PositionDB lunaPositionDB = new PositionDB(lunaOrbitDB.GetPosition(game.TimePulse.GameGlobalDateTime) + planetPositionDB.AbsolutePosition, planet);
            sensorProfile = new SensorProfileDB();
            Entity luna = Entity.Create();
            sol.AddEntity(luna, new List<BaseDataBlob> {sensorProfile, lunaPositionDB, lunaBodyDB, lunaMVDB, lunaNameDB, lunaOrbitDB });
            _systemBodyFactory.MineralGeneration(game.StartingGameData.Minerals.Values.ToList(), sol, luna);
            SensorTools.PlanetEmmisionSig(sensorProfile, lunaBodyDB, lunaMVDB);


            SystemBodyInfoDB halleysBodyDB = new SystemBodyInfoDB { BodyType = BodyType.Comet, SupportsPopulations = false, Albedo = 0.04f  }; //Albedo = 0.04f
            MassVolumeDB halleysMVDB = MassVolumeDB.NewFromMassAndRadius_AU(2.2e14, Distance.KmToAU(11));
            NameDB halleysNameDB = new NameDB("ASSHOLE");
            double halleysSemiMajAxis = 17.834; //AU
            double halleysEccentricity = 0.96714;
            double halleysInclination = 180; //162.26° note retrograde orbit.
            double halleysLoAN = 58.42; //°
            double halleysAoP = 111.33;//°
            double halleysMeanAnomaly = 38.38;//°
            OrbitDB halleysOrbitDB = OrbitDB.FromAsteroidFormat(sun, sunMVDB.MassDry, halleysMVDB.MassDry, halleysSemiMajAxis, halleysEccentricity, halleysInclination, halleysLoAN, halleysAoP, halleysMeanAnomaly, new System.DateTime(1994, 2, 17));
            PositionDB halleysPositionDB = new PositionDB(halleysOrbitDB.GetPosition(game.TimePulse.GameGlobalDateTime), sun); // + planetPositionDB.AbsolutePosition_AU, sol.ID);
            sensorProfile = new SensorProfileDB();
            Entity halleysComet = Entity.Create();
            sol.AddEntity(halleysComet, new List<BaseDataBlob> { sensorProfile, halleysPositionDB, halleysBodyDB, halleysMVDB, halleysNameDB, halleysOrbitDB });
            _systemBodyFactory.MineralGeneration(game.StartingGameData.Minerals.Values.ToList(), sol, halleysComet);
            SensorTools.PlanetEmmisionSig(sensorProfile, halleysBodyDB, halleysMVDB);

            JPSurveyFactory.GenerateJPSurveyPoints(sol);

            if (!game.GameMasterFaction.TryGetDataBlob<FactionInfoDB>(out var gameMasterFactionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            gameMasterFactionFactionInfoDB.KnownSystems.Add(sol.ID);
            return sol;
        }

        /// <summary>
        /// Creates our own solar system.
        /// This probibly needs to be Json! (since we're getting atmo stuff)
        /// Adds sol to game.StarSystems.
        /// </summary>
        public StarSystem CreateSol(Game game)
        {
            // WIP Function...
            StarSystem sol = new StarSystem();
            sol.Initialize(game, "Sol", -1);
            var sun = StarFactory.Create(sol, GalaxyGen.Settings, "Data/basemod/bodies/sol.json");

            // Planets and their moons
            var mercury = SystemBodyFactory.Create(game, sol, sun, GalaxyGen.Settings.J2000, new SensorProfileDB(), "Data/basemod/bodies/mercury.json");
            _systemBodyFactory.MineralGeneration(game.StartingGameData.Minerals.Values.ToList(), sol, mercury);

            var venus = SystemBodyFactory.Create(game, sol, sun, GalaxyGen.Settings.J2000, new SensorProfileDB(), "Data/basemod/bodies/venus.json");
            _systemBodyFactory.MineralGeneration(game.StartingGameData.Minerals.Values.ToList(), sol, venus);

            var earth = SystemBodyFactory.Create(game, sol, sun, GalaxyGen.Settings.J2000, new SensorProfileDB(), "Data/basemod/bodies/earth.json");
            _systemBodyFactory.HomeworldMineralGeneration(game.StartingGameData.Minerals.Values.ToList(), sol, earth);

            var luna = SystemBodyFactory.Create(game, sol, sun, GalaxyGen.Settings.J2000, new SensorProfileDB(), "Data/basemod/bodies/luna.json");
            _systemBodyFactory.MineralGeneration(game.StartingGameData.Minerals.Values.ToList(), sol, luna);

            var mars = SystemBodyFactory.Create(game, sol, sun, GalaxyGen.Settings.J2000, new SensorProfileDB(), "Data/basemod/bodies/mars.json");
            _systemBodyFactory.MineralGeneration(game.StartingGameData.Minerals.Values.ToList(), sol, mars);

            var jupiter = SystemBodyFactory.Create(game, sol, sun, GalaxyGen.Settings.J2000, new SensorProfileDB(), "Data/basemod/bodies/jupiter/jupiter.json");
            _systemBodyFactory.MineralGeneration(game.StartingGameData.Minerals.Values.ToList(), sol, jupiter);

            var io = SystemBodyFactory.Create(game, sol, sun, GalaxyGen.Settings.J2000, new SensorProfileDB(), "Data/basemod/bodies/jupiter/01-io.json");
            _systemBodyFactory.MineralGeneration(game.StartingGameData.Minerals.Values.ToList(), sol, io);

            var europa = SystemBodyFactory.Create(game, sol, sun, GalaxyGen.Settings.J2000, new SensorProfileDB(), "Data/basemod/bodies/jupiter/02-europa.json");
            _systemBodyFactory.MineralGeneration(game.StartingGameData.Minerals.Values.ToList(), sol, europa);

            var ganymede = SystemBodyFactory.Create(game, sol, sun, GalaxyGen.Settings.J2000, new SensorProfileDB(), "Data/basemod/bodies/jupiter/03-ganymede.json");
            _systemBodyFactory.MineralGeneration(game.StartingGameData.Minerals.Values.ToList(), sol, ganymede);

            var callisto = SystemBodyFactory.Create(game, sol, sun, GalaxyGen.Settings.J2000, new SensorProfileDB(), "Data/basemod/bodies/jupiter/04-callisto.json");
            _systemBodyFactory.MineralGeneration(game.StartingGameData.Minerals.Values.ToList(), sol, callisto);

            var amalthea = SystemBodyFactory.Create(game, sol, sun, GalaxyGen.Settings.J2000, new SensorProfileDB(), "Data/basemod/bodies/jupiter/amalthea.json");
            _systemBodyFactory.MineralGeneration(game.StartingGameData.Minerals.Values.ToList(), sol, amalthea);

            var himalia = SystemBodyFactory.Create(game, sol, sun, GalaxyGen.Settings.J2000, new SensorProfileDB(), "Data/basemod/bodies/jupiter/himalia.json");
            _systemBodyFactory.MineralGeneration(game.StartingGameData.Minerals.Values.ToList(), sol, himalia);

            var elara = SystemBodyFactory.Create(game, sol, sun, GalaxyGen.Settings.J2000, new SensorProfileDB(), "Data/basemod/bodies/jupiter/elara.json");
            _systemBodyFactory.MineralGeneration(game.StartingGameData.Minerals.Values.ToList(), sol, elara);

            var pasiphae = SystemBodyFactory.Create(game, sol, sun, GalaxyGen.Settings.J2000, new SensorProfileDB(), "Data/basemod/bodies/jupiter/pasiphae.json");
            _systemBodyFactory.MineralGeneration(game.StartingGameData.Minerals.Values.ToList(), sol, pasiphae);

            var sinope = SystemBodyFactory.Create(game, sol, sun, GalaxyGen.Settings.J2000, new SensorProfileDB(), "Data/basemod/bodies/jupiter/sinope.json");
            _systemBodyFactory.MineralGeneration(game.StartingGameData.Minerals.Values.ToList(), sol, sinope);

            var lysithea = SystemBodyFactory.Create(game, sol, sun, GalaxyGen.Settings.J2000, new SensorProfileDB(), "Data/basemod/bodies/jupiter/lysithea.json");
            _systemBodyFactory.MineralGeneration(game.StartingGameData.Minerals.Values.ToList(), sol, lysithea);

            var saturn = SystemBodyFactory.Create(game, sol, sun, GalaxyGen.Settings.J2000, new SensorProfileDB(), "Data/basemod/bodies/saturn/saturn.json");
            _systemBodyFactory.MineralGeneration(game.StartingGameData.Minerals.Values.ToList(), sol, saturn);

            var mimas = SystemBodyFactory.Create(game, sol, sun, GalaxyGen.Settings.J2000, new SensorProfileDB(), "Data/basemod/bodies/saturn/mimas.json");
            _systemBodyFactory.MineralGeneration(game.StartingGameData.Minerals.Values.ToList(), sol, mimas);

            var enceladus = SystemBodyFactory.Create(game, sol, sun, GalaxyGen.Settings.J2000, new SensorProfileDB(), "Data/basemod/bodies/saturn/enceladus.json");
            _systemBodyFactory.MineralGeneration(game.StartingGameData.Minerals.Values.ToList(), sol, enceladus);

            var tethys = SystemBodyFactory.Create(game, sol, sun, GalaxyGen.Settings.J2000, new SensorProfileDB(), "Data/basemod/bodies/saturn/tethys.json");
            _systemBodyFactory.MineralGeneration(game.StartingGameData.Minerals.Values.ToList(), sol, tethys);

            var dione = SystemBodyFactory.Create(game, sol, sun, GalaxyGen.Settings.J2000, new SensorProfileDB(), "Data/basemod/bodies/saturn/dione.json");
            _systemBodyFactory.MineralGeneration(game.StartingGameData.Minerals.Values.ToList(), sol, dione);

            var rhea = SystemBodyFactory.Create(game, sol, sun, GalaxyGen.Settings.J2000, new SensorProfileDB(), "Data/basemod/bodies/saturn/rhea.json");
            _systemBodyFactory.MineralGeneration(game.StartingGameData.Minerals.Values.ToList(), sol, rhea);

            var titan = SystemBodyFactory.Create(game, sol, sun, GalaxyGen.Settings.J2000, new SensorProfileDB(), "Data/basemod/bodies/saturn/titan.json");
            _systemBodyFactory.MineralGeneration(game.StartingGameData.Minerals.Values.ToList(), sol, titan);

            var uranus = SystemBodyFactory.Create(game, sol, sun, GalaxyGen.Settings.J2000, new SensorProfileDB(), "Data/basemod/bodies/uranus.json");
            _systemBodyFactory.MineralGeneration(game.StartingGameData.Minerals.Values.ToList(), sol, uranus);

            var neptune = SystemBodyFactory.Create(game, sol, sun, GalaxyGen.Settings.J2000, new SensorProfileDB(), "Data/basemod/bodies/neptune.json");
            _systemBodyFactory.MineralGeneration(game.StartingGameData.Minerals.Values.ToList(), sol, neptune);

            var pluto = SystemBodyFactory.Create(game, sol, sun, GalaxyGen.Settings.J2000, new SensorProfileDB(), "Data/basemod/bodies/pluto.json");
            _systemBodyFactory.MineralGeneration(game.StartingGameData.Minerals.Values.ToList(), sol, pluto);

            var haumea = SystemBodyFactory.Create(game, sol, sun, GalaxyGen.Settings.J2000, new SensorProfileDB(), "Data/basemod/bodies/haumea.json");
            _systemBodyFactory.MineralGeneration(game.StartingGameData.Minerals.Values.ToList(), sol, haumea);

            var makemake = SystemBodyFactory.Create(game, sol, sun, GalaxyGen.Settings.J2000, new SensorProfileDB(), "Data/basemod/bodies/makemake.json");
            _systemBodyFactory.MineralGeneration(game.StartingGameData.Minerals.Values.ToList(), sol, makemake);

            var eris = SystemBodyFactory.Create(game, sol, sun, GalaxyGen.Settings.J2000, new SensorProfileDB(), "Data/basemod/bodies/eris.json");
            _systemBodyFactory.MineralGeneration(game.StartingGameData.Minerals.Values.ToList(), sol, eris);

            var ceres = SystemBodyFactory.Create(game, sol, sun, GalaxyGen.Settings.J2000, new SensorProfileDB(), "Data/basemod/bodies/ceres.json");
            _systemBodyFactory.MineralGeneration(game.StartingGameData.Minerals.Values.ToList(), sol, ceres);

            // Comets
            var halleysComet = SystemBodyFactory.Create(game, sol, sun, new System.DateTime(1994, 2, 17), new SensorProfileDB(), "Data/basemod/bodies/halleyscomet.json");
            _systemBodyFactory.MineralGeneration(game.StartingGameData.Minerals.Values.ToList(), sol, halleysComet);

            JPSurveyFactory.GenerateJPSurveyPoints(sol);

            // Go through all the created entities and set them to be neutral
            foreach(var entity in sol.GetAllEntites())
            {
                entity.FactionOwnerID = Game.NeutralFactionId;
            }

            if (!game.GameMasterFaction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            factionInfoDB.KnownSystems.Add(sol.ID);
            return sol;
        }

        public static StarSystem LoadFromBlueprint(Game game, SystemBlueprint systemBlueprint)
        {
            // A pack system without a seed is keyed by its blueprint id, so it gets the same node in every game.
            int seed = systemBlueprint?.Seed ?? SeedTree.ToInt(SeedTree.Hash("system-blueprint:" + systemBlueprint?.UniqueID));
            StarSystem system = new StarSystem();
            system.Initialize(game, systemBlueprint.Name, seed, false, systemBlueprint.UniqueID);
            Entity? rootStar = null;

            // Load stars
            foreach(var id in systemBlueprint.Stars)
            {
                if (!game.StartingGameData.Stars.TryGetValue(id, out var starBlueprint))
                {
                    throw new ModLoadException(new ModLoadError(
                        systemBlueprint.ModNamespace,
                        systemBlueprint.JsonFileName,
                        nameof(SystemBlueprint),
                        systemBlueprint.UniqueID,
                        nameof(SystemBlueprint.Stars),
                        id));
                }

                var starEntity = StarFactory.CreateFromBlueprint(system, game.SystemGenSettings, starBlueprint);
                if(rootStar == null)
                {
                    rootStar = starEntity;
                }
                else if (starBlueprint.Orbit is { } orbit)
                {
                    // A companion star orbits the first, read as a body's orbit is (SystemBodyFactory.CreateFromBlueprint): the
                    // semi-major axis in km without a suffix, angles in degrees without one, the inclination flattened to pro- or retrograde.
                    double semiMajorAxis_m = orbit.SemiMajorAxis * 1000.0 ?? orbit.SemiMajorAxis_m ?? orbit.SemiMajorAxis_km * 1000.0
                                             ?? orbit.SemiMajorAxis_au * UniversalConstants.Units.MetersPerAu ?? 0;
                    double inclination = Angle.NormaliseRadiansPositive(orbit.EclipticInclination_r ?? orbit.EclipticInclination_d * Math.PI / 180
                                                                        ?? orbit.EclipticInclination * Math.PI / 180 ?? 0);
                    inclination = inclination > 0.5 * Math.PI && inclination < 1.5 * Math.PI ? Math.PI : 0;
                    double loAN = orbit.LoAN_r ?? orbit.LoAN_d * Math.PI / 180 ?? orbit.LoAN * Math.PI / 180 ?? 0;
                    double aoP = orbit.AoP_r ?? orbit.AoP_d * Math.PI / 180 ?? orbit.AoP * Math.PI / 180 ?? 0;
                    double meanAnomaly = orbit.MeanAnomaly_r ?? orbit.MeanAnomaly_d * Math.PI / 180 ?? orbit.MeanAnomaly * Math.PI / 180 ?? 0;
                    if (!rootStar.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
                    if (!starEntity.TryGetDataBlob<MassVolumeDB>(out var starEntityMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
                    var orbitDB = OrbitDB.FromAsteroidFormat_r(rootStar, massVolumeDB.MassDry,
                        starEntityMassVolumeDB.MassDry, semiMajorAxis_m, orbit.Eccentricity ?? 0, inclination, loAN, aoP,
                        meanAnomaly, orbit.Epoch ?? game.GalaxyGen.Settings.J2000);
                    starEntity.SetDataBlob(orbitDB);
                    if (!starEntity.TryGetDataBlob<PositionDB>(out var position)) throw new KeyNotFoundException(nameof(PositionDB));
                    position.SetParent(rootStar);
                    position.MoveType = PositionDB.MoveTypes.Orbit;
                    position.RelativePosition = orbitDB.GetPosition(game.TimePulse.GameGlobalDateTime);
                }
            }

            // Load bodies
            foreach(var id in systemBlueprint.Bodies)
            {
                if (!game.StartingGameData.SystemBodies.TryGetValue(id, out var bodyBlueprint))
                {
                    throw new ModLoadException(new ModLoadError(
                        systemBlueprint.ModNamespace,
                        systemBlueprint.JsonFileName,
                        nameof(SystemBlueprint),
                        systemBlueprint.UniqueID,
                        nameof(SystemBlueprint.Bodies),
                        id));
                }

                var bodyEntity = SystemBodyFactory.CreateFromBlueprint(game, system, rootStar!, new SensorProfileDB(), bodyBlueprint);
            }

            if(systemBlueprint.SurveyRings != null)
            {
                var ringSettings = new Dictionary<double, int>();
                foreach(var ring in systemBlueprint.SurveyRings)
                {
                    ringSettings.Add(Distance.AuToMt(ring.RingRadiusInAU), (int)ring.Count);
                }
                JPSurveyFactory.GenerateJPSurveyPoints(system, ringSettings);
            }
            else
            {
                JPSurveyFactory.GenerateJPSurveyPoints(system);
            }


            // Go through all the created entities and set them to be neutral
            foreach(var entity in system.GetAllEntites())
            {
                entity.FactionOwnerID = Game.NeutralFactionId;
            }

            if (!game.GameMasterFaction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            factionInfoDB.KnownSystems.Add(system.ID);
            system.BeginRuntimeStream();
            return system;
        }


        #region TestSystems

        /// <summary>
        /// Creates an test system with planets of varying eccentricity.
        /// Adds to game.StarSystems
        /// </summary>
        public StarSystem CreateEccTest(Game game)
        {
            StarSystem system = new StarSystem();
            system.Initialize(game, "Eccentricity test", -1);

            Entity sun = _starFactory.CreateStar(system, UniversalConstants.Units.SolarMassInKG, UniversalConstants.Units.SolarRadiusInAu, 4.6E9, "G", 5778, 1, SpectralType.G, "_ecc");

            if (!sun.TryGetDataBlob<MassVolumeDB>(out var sunMVDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));


            double planetSemiMajorAxisAU = 0.387098;
            double planetEccentricity = 0.205630;
            double planetEclipticInclination = 0;
            double planetLoAN = 48.33167;
            double planetAoP = 77.45645;
            double planetMeanAnomaly = 252.25084;


            for (int i = 0; i < 16; i++)
            {
                NameDB planetNameDB = new NameDB("planet"+i);

                SystemBodyInfoDB planetBodyDB = new SystemBodyInfoDB { BodyType = BodyType.Terrestrial, SupportsPopulations = true };
                MassVolumeDB planetMVDB = MassVolumeDB.NewFromMassAndRadius_AU(3.3022E23, Distance.KmToAU(2439.7));
                PositionDB planetPositionDB = new PositionDB();
                planetEccentricity = i / 16.0;
                OrbitDB planetOrbitDB = OrbitDB.FromMajorPlanetFormat(sun, sunMVDB.MassDry, planetMVDB.MassDry, planetSemiMajorAxisAU, planetEccentricity, planetEclipticInclination, planetLoAN, planetAoP, planetMeanAnomaly, GalaxyGen.Settings.J2000);
                planetPositionDB.AbsolutePosition = planetOrbitDB.GetPosition(game.TimePulse.GameGlobalDateTime);
                Entity planet = Entity.Create();
                system.AddEntity(planet, new List<BaseDataBlob> { planetPositionDB, planetBodyDB, planetMVDB, planetNameDB, planetOrbitDB });
            }
            if (!game.GameMasterFaction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            factionInfoDB.KnownSystems.Add(system.ID);
            return system;
        }

        /// <summary>
        /// Creates an test system with planets of varying longitude of periapsis.
        /// Adds to game.StarSystem.
        /// </summary>
        public StarSystem CreateLongitudeTest(Game game) {
            StarSystem system = new StarSystem();
            system.Initialize(game, "Longitude test", -1);

            Entity sun = _starFactory.CreateStar(system, UniversalConstants.Units.SolarMassInKG, UniversalConstants.Units.SolarRadiusInAu, 4.6E9, "G", 5778, 1, SpectralType.G, "_lop");

            if (!sun.TryGetDataBlob<MassVolumeDB>(out var sunMVDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));

            double planetSemiMajorAxisAU = 0.387098;
            double planetEccentricity = 0.9;// 0.205630;
            double planetEclipticInclination = 0;
            double planetLoAN = 48.33167;
            double planetAoP = 77.45645;
            double planetMeanAnomaly = 252.25084;


            for (int i = 0; i < 13; i++)
            {
                NameDB planetNameDB = new NameDB("planet"+i);
                SystemBodyInfoDB planetBodyDB = new SystemBodyInfoDB { BodyType = BodyType.Terrestrial, SupportsPopulations = true };
                MassVolumeDB planetMVDB = MassVolumeDB.NewFromMassAndRadius_AU(3.3022E23, Distance.KmToAU(2439.7));
                PositionDB planetPositionDB = new PositionDB();
                planetAoP = i * 15;
                OrbitDB planetOrbitDB = OrbitDB.FromMajorPlanetFormat(sun, sunMVDB.MassDry, planetMVDB.MassDry, planetSemiMajorAxisAU, planetEccentricity, planetEclipticInclination, planetLoAN, planetAoP, planetMeanAnomaly, GalaxyGen.Settings.J2000);
                planetPositionDB.AbsolutePosition = planetOrbitDB.GetPosition(game.TimePulse.GameGlobalDateTime);
                Entity planet = Entity.Create();
                system.AddEntity(planet, new List<BaseDataBlob> { planetPositionDB, planetBodyDB, planetMVDB, planetNameDB, planetOrbitDB });
            }
            if (!game.GameMasterFaction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            factionInfoDB.KnownSystems.Add(system.ID);
            return system;
        }

        #endregion

    }
}
