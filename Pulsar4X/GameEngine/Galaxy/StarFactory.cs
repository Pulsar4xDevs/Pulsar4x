using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Orbital;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Names;
using Pulsar4X.Orbits;
using Pulsar4X.Sensors;
using Pulsar4X.Engine;
using Pulsar4X.Movement;
using Pulsar4X.Blueprints;
using Newtonsoft.Json.Linq;
using System.IO;

namespace Pulsar4X.Galaxy
{
    public class StarFactory
    {
        private GalaxyFactory _galaxyGen;

        public StarFactory(GalaxyFactory galaxyGen)
        {
            _galaxyGen = galaxyGen;
        }

        public static Entity CreateFromBlueprint(StarSystem system, SystemGenSettingsBlueprint genSettings, StarBlueprint starBlueprint)
        {
            var blobsToAdd = new List<BaseDataBlob>();

            var spectralType = starBlueprint.Info.SpectralType != null ? (SpectralType)Enum.Parse(typeof(SpectralType), starBlueprint.Info.SpectralType, true) : SpectralType.G;
            var luminosityClass = starBlueprint.Info.LuminosityClass != null ? (LuminosityClass)Enum.Parse(typeof(LuminosityClass), starBlueprint.Info.LuminosityClass, true)
                : StarTypes.IsClassicType(spectralType) ? LuminosityClass.O : StarTypes.DefaultLuminosityClass(spectralType);
            var luminosity = starBlueprint.Info.Luminosity ?? 0;
            var temperature = starBlueprint.Info.Temperature ?? (spectralType == SpectralType.BH ? -273.15 : 0);
            var mass = starBlueprint.Info.Mass ?? 0;
            var radius = starBlueprint.Info.Radius ?? (spectralType == SpectralType.BH && mass > 0 ? StarTypes.SchwarzschildRadius_m(mass) / 1000 : 1);
            var age = starBlueprint.Info.Age ?? 0;
            var starClass = starBlueprint.Info.Class ?? "";

            ushort subDivision = StarTypes.SubDivision(spectralType, temperature, genSettings.StarTemperatureBySpectralType[spectralType].Max);
            int starIndex = system.GetAllEntitiesWithDataBlob<StarInfoDB>().Count;

            var massVolumeDb = MassVolumeDB.NewFromMassAndRadius_m(mass, radius * 1000);
            var starInfoDb = new StarInfoDB()
            {
                Age = age,
                Class = starClass,
                Luminosity = luminosity,
                LuminosityClass = luminosityClass,
                SpectralType = spectralType,
                SpectralSubDivision = subDivision,
                Temperature = temperature,
                SurfaceTexture = starBlueprint.Surface?.Texture,
            };
            if (starBlueprint.Info.PulsarPeriod_s is > 0 and var period && spectralType == SpectralType.NS)
                SetPulsar(starInfoDb, period, starBlueprint.Info.MagneticField_T ?? 1e8, DefaultBeamHalfAngle_deg);
            if (starBlueprint.Info.AccretionLuminosity is > 0 and var accretion && spectralType == SpectralType.BH)
                SetAccretionDisk(starInfoDb, accretion);
            // Setup the name
            var starName = starBlueprint.Name + " " + (char)('A' + starIndex) + " " + StarTypes.Designation(starInfoDb);

            blobsToAdd.Add(new NameDB(starName));
            blobsToAdd.Add(massVolumeDb);
            blobsToAdd.Add(starInfoDb);
            blobsToAdd.Add(new PositionDB(Orbital.Vector3.Zero));
            blobsToAdd.Add(new OrbitDB());
            blobsToAdd.Add(SensorTools.SetStarEmmisionSig(starInfoDb, massVolumeDb));
            blobsToAdd.Add(new VisibleByDefaultDB());


            var star = Entity.Create();
            system.AddEntity(star, blobsToAdd);
            return star;
        }

        public static Entity Create(StarSystem system, SystemGenSettingsBlueprint genSettings, string filePath)
        {
            string fileContents = File.ReadAllText(filePath);
            var rootJson = JObject.Parse(fileContents);
            var info = rootJson["info"];

            var blobsToAdd = new List<BaseDataBlob>();

            var starName = rootJson["name"].ToString();
            var spectralType = (SpectralType)Enum.Parse(typeof(SpectralType), info["spectralType"].ToString(), true);
            var luminosityClass = (LuminosityClass)Enum.Parse(typeof(LuminosityClass), info["luminosityClass"].ToString(), true);
            var luminosity = (double?)info["luminosity"] ?? 0;
            var temperature = (double?)info["temperature"] ?? 0;
            var mass = (double?)info["mass"] ?? 0;
            var radius = (double?)info["radius"] ?? 1;
            var age = (double?)info["age"] ?? 0;
            var starClass = (string?)info["class"] ?? "";

            var tempRange = temperature / genSettings.StarTemperatureBySpectralType[spectralType].Max;
            ushort subDivision = (ushort)Math.Round((1 - tempRange) * 10);
            int starIndex = system.GetAllEntitiesWithDataBlob<StarInfoDB>().Count;

            // Setup the name
            starName += " " + (char)('A' + starIndex) + " " + spectralType + subDivision + luminosityClass;

            var massVolumeDb = MassVolumeDB.NewFromMassAndRadius_m(mass, radius * 1000);
            var starInfoDb = new StarInfoDB()
            {
                Age = age,
                Class = starClass,
                Luminosity = luminosity,
                LuminosityClass = luminosityClass,
                SpectralType = spectralType,
                SpectralSubDivision = subDivision,
                Temperature = temperature
            };

            blobsToAdd.Add(new NameDB(starName));
            blobsToAdd.Add(massVolumeDb);
            blobsToAdd.Add(starInfoDb);
            blobsToAdd.Add(new PositionDB(Orbital.Vector3.Zero));
            blobsToAdd.Add(new OrbitDB());
            blobsToAdd.Add(SensorTools.SetStarEmmisionSig(starInfoDb, massVolumeDb));
            blobsToAdd.Add(new VisibleByDefaultDB());


            var star = Entity.Create();
            system.AddEntity(star, blobsToAdd);
            return star;
        }

        /// <summary>
        /// Creates a star entity in the system.
        /// Does not initialize an orbit.
        /// </summary>
        public Entity CreateStar(StarSystem system, double mass, double radius, double age, string starClass, double temperature, float luminosity, SpectralType spectralType, string? starName = null)
        {
            ushort subDivision = StarTypes.SubDivision(spectralType, temperature, _galaxyGen.Settings.StarTemperatureBySpectralType[spectralType].Max);
            LuminosityClass luminosityClass = StarTypes.DefaultLuminosityClass(spectralType);

            if (string.IsNullOrEmpty(starName))
            {
                starName = system.NameDB.DefaultName;
            }

            int starIndex = system.GetAllEntitiesWithDataBlob<StarInfoDB>().Count;

            MassVolumeDB starMassVolumeDB = MassVolumeDB.NewFromMassAndRadius_AU(mass, radius);
            StarInfoDB starInfoDB = new StarInfoDB {Age = age, Class = starClass, Luminosity = luminosity, SpectralType = spectralType, Temperature = temperature, LuminosityClass = luminosityClass, SpectralSubDivision = subDivision};
            starName += " " + (char)('A' + starIndex) + " " + StarTypes.Designation(starInfoDB);
            PositionDB starPositionDB = new PositionDB(Vector3.Zero);
            NameDB starNameDB = new NameDB(starName);
            OrbitDB starOrbitDB = new OrbitDB();

            SensorProfileDB emmisionSignature = SensorTools.SetStarEmmisionSig(starInfoDB, starMassVolumeDB);

            Entity entity = Entity.Create();
            system.AddEntity(entity, new List<BaseDataBlob> {starNameDB, starPositionDB, starOrbitDB, starMassVolumeDB, starInfoDB, emmisionSignature});

            return entity;
        }

        /// <summary>
        /// Generates an entire group of stars for a starSystem.
        /// </summary>
        /// <remarks>
        /// Stars created with this method are sorted by mass.
        /// Stars created with this method are added to the newSystem's EntityManager.
        /// </remarks>
        /// <param name="system">The Star System the new stars belongs to.</param>
        /// <param name="numStars">The number of stars to create.</param>
        /// <returns>A mass-sorted list of entity ID's for the generated stars.</returns>
        public List<Entity> CreateStarsForSystem(StarSystem system, int numStars, DateTime currentDateTime)
        {
            // Argument Validation.
            if (system == null)
            {
                throw new ArgumentNullException("system");
            }

            if (numStars <= 0)
            {
                throw new ArgumentOutOfRangeException("numStars", "numStars must be greater than 0.");
            }

            // List of stars we'll be creating.
            var stars = new List<Entity>();

            while (stars.Count < numStars)
            {
                // Generate a SpectralType for the star.
                SpectralType starType;
                if (_galaxyGen.Settings.RealStarSystems)
                {
                    starType = _galaxyGen.Settings.StarTypeDistributionForRealStars.Select(system.RNGNextDouble());
                }
                else
                {
                    starType = _galaxyGen.Settings.StarTypeDistributionForFakeStars.Select(system.RNGNextDouble());
                }
                LuminosityClass luminosityClass = SelectLuminosityClass(system, starType);

                // Generate the star's datablobs.
                var (starData, starMVDB) = GenerateStar(system, starType, luminosityClass);

                // Initialize RelativePosition as 0,0,0. It will be updated when the star's orbit is calculated.
                PositionDB positionData = new PositionDB(Vector3.Zero);
                var nameDB = new NameDB($"{system.ManagerID} {stars.Count + 1}");
                var orbitDB = new OrbitDB();

                var emmisionSignature = SensorTools.SetStarEmmisionSig(starData, starMVDB);
                var baseDataBlobs = new List<BaseDataBlob> { nameDB, starMVDB, starData, positionData, orbitDB, emmisionSignature, new VisibleByDefaultDB() };

                var entity = Entity.Create();
                system.AddEntity(entity, baseDataBlobs);

                stars.Add(entity);
            }

            // The root star must be the most massive. Find it.
            stars = stars.OrderByDescending(x => (x.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB) ? massVolumeDB : throw new KeyNotFoundException(nameof(MassVolumeDB))).MassDry).ToList();

            // Generate orbits.
            Entity anchorStar = stars[0];
            if (!anchorStar.TryGetDataBlob<MassVolumeDB>(out var anchorMVDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            Entity previousStar = stars[0];

            int starIndex = 0;
            foreach (Entity currentStar in stars)
            {
                if (!currentStar.TryGetDataBlob<StarInfoDB>(out var currentStarInfo)) throw new KeyNotFoundException(nameof(StarInfoDB));
                if (!currentStar.TryGetDataBlob<NameDB>(out var currentStarNameDB)) throw new KeyNotFoundException(nameof(NameDB));
                currentStarNameDB.SetDefaultName(system.NameDB.DefaultName + " " + (char)('A' + starIndex) + " " + StarTypes.Designation(currentStarInfo));
                starIndex++;

                if (previousStar == currentStar)
                {
                    // This is the "Anchor Star"
                    continue;
                }

                if (!previousStar.TryGetDataBlob<OrbitDB>(out var previousOrbit)) throw new KeyNotFoundException(nameof(OrbitDB));
                if (!previousStar.TryGetDataBlob<StarInfoDB>(out var previousStarInfo)) throw new KeyNotFoundException(nameof(StarInfoDB));

                double minDistance = Distance.AuToMt(_galaxyGen.Settings.RangesFor(previousStarInfo.SpectralType, previousStarInfo.LuminosityClass).OrbitalDistance_AU.Max)
                                     + Distance.AuToMt(_galaxyGen.Settings.RangesFor(currentStarInfo.SpectralType, currentStarInfo.LuminosityClass).OrbitalDistance_AU.Max)
                                     + previousOrbit.SemiMajorAxis;

                double sma = minDistance * Math.Pow(system.RNGNextDouble(), 3);
                double eccentricity = Math.Pow(system.RNGNextDouble() * 0.8, 3);

                // The cube can bring the two stars close: keep them clear of each other at their nearest.
                if (!currentStar.TryGetDataBlob<MassVolumeDB>(out var currentStarMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
                double nearest = ClearOfStar * (anchorMVDB.RadiusInM + currentStarMassVolumeDB.RadiusInM);
                sma = Math.Max(sma, nearest / (1 - eccentricity));

                OrbitDB currentOrbit = OrbitDB.FromAsteroidFormat(anchorStar, anchorMVDB.MassDry, currentStarMassVolumeDB.MassDry, Distance.MToAU(sma), eccentricity, _galaxyGen.Settings.MaxBodyInclination * system.RNGNextDouble(), system.RNGNextDouble() * 360, system.RNGNextDouble() * 360, system.RNGNextDouble() * 360, currentDateTime);
                currentStar.SetDataBlob(currentOrbit);
                if (!currentStar.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                positionDB.SetParent(currentOrbit.Parent);
                previousStar = currentStar;
            }

            foreach (Entity star in stars)
                FeedBlackHole(system, star, anchorStar, stars);
            return stars;
        }

        /// <summary>The nearest anything generated comes to a star's centre, in star radii.</summary>
        public const double ClearOfStar = 2;

        /// <summary>A companion star that comes this near a black hole, AU, feeds it.</summary>
        const double FeedingDistance_AU = 5;

        const double DefaultBeamHalfAngle_deg = 10;

        /// <summary>
        /// Rolls whether a star of <paramref name="type"/> has left the main sequence, by the settings' chances for it. One draw,
        /// for the types that have such an entry.
        /// </summary>
        private LuminosityClass SelectLuminosityClass(StarSystem system, SpectralType type)
        {
            var settings = _galaxyGen.Settings;
            var evolved = settings.EvolvedStars?.Where(e => e.SpectralType == type).ToList();
            if (evolved != null && evolved.Count > 0)
            {
                double roll = system.RNGNextDouble();
                foreach (var entry in evolved)
                {
                    roll -= settings.RealStarSystems ? entry.RealChance : entry.FakeChance;
                    if (roll < 0)
                        return entry.LuminosityClass;
                }
            }
            return StarTypes.DefaultLuminosityClass(type);
        }

        /// <summary>
        /// Generates a star of the given kind: its mass, radius, temperature, luminosity and age, a neutron star's spin and field.
        /// A black hole's accretion disk is settled once its companions have orbits (<see cref="FeedBlackHole"/>).
        /// </summary>
        /// <remarks>
        /// A main-sequence star takes all of them from one random number, as its mass sets the rest. Any other star's
        /// temperature is rolled apart from its mass, and its luminosity follows from radius and temperature.
        /// </remarks>
        internal (StarInfoDB info, MassVolumeDB massVolume) GenerateStar(StarSystem system, SpectralType type, LuminosityClass luminosityClass)
        {
            // We will use the one random number to select from all the spectral type ranges. Should give us saner numbers for stars.
            double randomSelection = system.RNGNextDouble();
            var ranges = _galaxyGen.Settings.RangesFor(type, luminosityClass);
            double mass = GeneralMath.Lerp(ranges.Mass_kg, randomSelection);

            if (StarTypes.IsClassicType(type) && luminosityClass == LuminosityClass.V)
            {
                var massVolume = MassVolumeDB.NewFromMassAndRadius_m(mass, Distance.AuToMt(GeneralMath.Lerp(ranges.Radius_AU, randomSelection)));
                return (GenerateStarInfo(massVolume, type, randomSelection), massVolume);
            }

            double temperature = GeneralMath.Lerp(ranges.Temperature_C, system.RNGNextDouble());
            double radius_m;
            double luminosity;
            if (type == SpectralType.BH)
            {
                radius_m = StarTypes.SchwarzschildRadius_m(mass);
                luminosity = 0;
            }
            else
            {
                // Degenerate matter: the heavier a white dwarf or neutron star, the smaller.
                bool degenerate = type is SpectralType.D or SpectralType.NS;
                double radius_AU = GeneralMath.Lerp(ranges.Radius_AU, degenerate ? 1 - randomSelection : randomSelection);
                radius_m = Distance.AuToMt(radius_AU);
                luminosity = StarTypes.BlackbodyLuminosity(radius_AU, temperature);
            }

            var info = new StarInfoDB
            {
                // The heavier, the shorter its life.
                Age = GeneralMath.Lerp(ranges.Age_yr, 1 - randomSelection),
                SpectralType = type,
                LuminosityClass = luminosityClass,
                Temperature = temperature,
                Luminosity = luminosity,
                SpectralSubDivision = StarTypes.SubDivision(type, temperature, ranges.Temperature_C.Max),
            };
            if (type == SpectralType.NS)
                SpinUp(system, info);
            info.Class = StarTypes.Designation(info, "-");
            return (info, MassVolumeDB.NewFromMassAndRadius_m(mass, radius_m));
        }

        /// <summary>
        /// A neutron star's spin and field. Most pulsars turn in 0.03 to 3 s with a field of 1e7 to 1e9 T; one in seven is an
        /// old one spun up by a lost companion to a few milliseconds, with a weak field. One that is no pulsar has slowed down.
        /// </summary>
        private void SpinUp(StarSystem system, StarInfoDB info)
        {
            if (system.RNGNextDouble() >= _galaxyGen.Settings.PulsarChance)
            {
                info.SpinPeriod_s = GeneralMath.Lerp(3, 12, system.RNGNextDouble());
                info.MagneticField_T = LogLerp(1e6, 1e7, system.RNGNextDouble());
                return;
            }
            bool millisecond = system.RNGNextDouble() < 0.15;
            double period = millisecond ? LogLerp(0.0015, 0.01, system.RNGNextDouble()) : LogLerp(0.03, 3, system.RNGNextDouble());
            double field = millisecond ? LogLerp(1e4, 1e5, system.RNGNextDouble()) : LogLerp(1e7, 1e9, system.RNGNextDouble());
            SetPulsar(info, period, field, GeneralMath.Lerp(4, 15, system.RNGNextDouble()));
        }

        private static void SetPulsar(StarInfoDB info, double period_s, double field_T, double beamHalfAngle_deg)
        {
            info.IsPulsar = true;
            info.SpinPeriod_s = period_s;
            info.MagneticField_T = field_T;
            info.BeamHalfAngle_deg = beamHalfAngle_deg;
            info.HighEnergyLuminosity = StarTypes.PulsarBeamLuminosity(period_s, field_T);
        }

        private static void SetAccretionDisk(StarInfoDB info, double luminosity)
        {
            info.HasAccretionDisk = true;
            info.HighEnergyLuminosity = luminosity;
        }

        /// <summary>
        /// Gives a black hole its accretion disk: always when a star that still has an envelope to lose comes near it, brightly,
        /// else by <see cref="SystemGenSettingsBlueprint.BlackHoleAccretionChance"/>, from what drifts in.
        /// </summary>
        private void FeedBlackHole(StarSystem system, Entity star, Entity anchorStar, List<Entity> stars)
        {
            if (!star.TryGetDataBlob<StarInfoDB>(out var info)) throw new KeyNotFoundException(nameof(StarInfoDB));
            if (info.SpectralType != SpectralType.BH)
                return;

            // The companions all orbit the anchor, so only a pair with the anchor in it has a nearest approach of its own.
            bool fed = stars.Any(other => other != star && (star == anchorStar || other == anchorStar)
                && !StarTypes.IsNeutronStarOrBlackHole((other.TryGetDataBlob<StarInfoDB>(out var otherInfo) ? otherInfo : throw new KeyNotFoundException(nameof(StarInfoDB))).SpectralType)
                && ((star == anchorStar ? other : star).TryGetDataBlob<OrbitDB>(out var orbit) ? orbit : throw new KeyNotFoundException(nameof(OrbitDB))).Periapsis < Distance.AuToMt(FeedingDistance_AU));
            if (fed)
                SetAccretionDisk(info, LogLerp(100, 1e4, system.RNGNextDouble()));
            else if (system.RNGNextDouble() < _galaxyGen.Settings.BlackHoleAccretionChance)
                SetAccretionDisk(info, LogLerp(1, 100, system.RNGNextDouble()));
            else
                return;
            if (!star.TryGetDataBlob<MassVolumeDB>(out var starMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            star.SetDataBlob(SensorTools.SetStarEmmisionSig(info, starMassVolumeDB));
        }

        /// <summary>From <paramref name="min"/> to <paramref name="max"/> with every factor of ten as likely.</summary>
        private static double LogLerp(double min, double max, double t) => min * Math.Pow(max / min, t);

        /// <summary>
        /// Generates Data for a main-sequence star based on it's spectral type and populates it with the data.
        /// </summary>
        /// <remarks>
        /// This function randomly generates the Radius, Temperature, Luminosity, Mass and Age of a star and then returns a star populated with those generated values.
        /// What follows is a brief description of how that is done for each data point:
        /// <list type="Bullet">
        /// <item>
        /// <b>Temperature:</b> The Temp. of the star is obtained by using the Randon.Next(min, max) function to get a random Temp. in the range a star of the given
        /// spectral type.
        /// </item>
        /// <item>
        /// <b>Luminosity:</b> The Luminosity of a star is calculated by using the RNG_NextDoubleRange() function to get a random Luminosity in the range a star of the
        /// given spectral type.
        /// </item>
        /// <item>
        /// <b>Age:</b> The possible ages for a star depend largely on its mass. The bigger and heaver the star the more pressure is put on its core where fusion occur
        /// which increases the rate that it burns Hydrogen which reduces the life of the star. The Big O class stars only last a few million years before either
        /// going Hyper Nova or devolving into a class B star. on the other hand a class G star (like Sol) has a life expectancy of about 10 billion years while a
        /// little class M star could last 100 billion years or more (hard to tell given that the Milky way is 13.2 billion years old and the universe is only
        /// about a billion years older then that). Given this we first use the mass of the star to produce a number between 0 and 1 that we can use to pick a
        /// possible age from the range (just like all the above). To get the number between 0 and 1 we use the following formula:
        /// <c>1 - Mass / MaxMassOfStarOfThisType</c>
        /// </item>
        /// </list>
        /// </remarks>
        /// <param name="starMVDB">The SystemBodyDB of the star.</param>
        /// <param name="spectralType">The Spectral Type of the star.</param>
        /// <param name="randomSelection">Random selection to generate consistent values.</param>
        /// <returns>A StarInfoDB Populated with data generated based on Spectral Type and SystemBodyDB information provided.</returns>
        private StarInfoDB GenerateStarInfo(MassVolumeDB starMVDB, SpectralType spectralType, double randomSelection)
        {
            double maxStarAge = _galaxyGen.Settings.StarAgeBySpectralType[spectralType].Max;

            StarInfoDB starData = new StarInfoDB {// for star age we will make it proportional to the inverse of the stars mass ratio (for that type of star).
                // while this will produce the same age for the same mass/type of star the chances of getting the same
                // mass/type are tiny. Tho there will still be the obvious inverse relationship here.
                Age = (1 - starMVDB.MassDry / _galaxyGen.Settings.StarMassBySpectralType[spectralType].Max) * maxStarAge,
                SpectralType = spectralType,
                Temperature = (uint)Math.Round(GeneralMath.Lerp(_galaxyGen.Settings.StarTemperatureBySpectralType[spectralType], randomSelection)),
                Luminosity = (float)GeneralMath.Lerp(_galaxyGen.Settings.StarLuminosityBySpectralType[spectralType], randomSelection)
            };

            // Generate a string specifying the full spectral class form a star.
            // start by getting the sub-division, which is based on temp.
            double sub = starData.Temperature / _galaxyGen.Settings.StarTemperatureBySpectralType[starData.SpectralType].Max; // temp range from 0 to 1.
            starData.SpectralSubDivision = (ushort)Math.Round((1 - sub) * 10); // invert temp range as 0 is hottest, 9 is coolest.

            // This makes main-sequence stars only; GenerateStar makes the giants and the rest.
            starData.LuminosityClass = LuminosityClass.V;

            // finally add them all up to get the class string:
            starData.Class = starData.SpectralType + starData.SpectralSubDivision.ToString() + "-" + starData.LuminosityClass;

            return starData;
        }
    }
}