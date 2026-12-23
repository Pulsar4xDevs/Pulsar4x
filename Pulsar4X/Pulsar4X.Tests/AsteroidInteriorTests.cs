using System;
using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.DoomAsteroid;
using Pulsar4X.DoomAsteroid.Fracture;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Industry;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;

namespace Pulsar4X.Tests;

/// <summary>
/// The splitting doom asteroid, phases 2 and 3: Pulsar's interior generator (asteroidInterior.json, rolled at game start) and the
/// survey reading that interior as minerals by the existing survey rules.
/// </summary>
[TestFixture]
[NonParallelizable]
public class AsteroidInteriorTests
{
    Game _game = null!;
    StarSystem _sys = null!;
    Entity _earth = null!;

    [SetUp]
    public void SetUp()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        _game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        _game.Settings.EnforceSingleThread = true;
        _game.Settings.DamageEngineId = SimpleDamageEngine.EngineId;
        _sys = new StarSystem();
        _sys.Initialize(_game, "Doom", -1);
        var sun = Entity.Create();
        double sunMass = 1.989e30;
        _sys.AddEntity(sun, new BaseDataBlob[]
        {
            new NameDB("Sun"), new PositionDB(Vector3.Zero), MassVolumeDB.NewFromMassAndRadius_m(sunMass, 6.96342e8), new OrbitDB(),
        });
        double earthMass = 5.97237e24;
        var orbit = OrbitDB.FromMajorPlanetFormat(sun, sunMass, earthMass, 1.0, 0.0167, 0, 0, 102.9, 100.5, _sys.StarSysDateTime);
        _earth = Entity.Create();
        _sys.AddEntity(_earth, new BaseDataBlob[]
        {
            new NameDB("Earth"), new PositionDB(OrbitMath.GetPosition(orbit, _sys.StarSysDateTime), sun),
            MassVolumeDB.NewFromMassAndRadius_m(earthMass, 6.371e6), orbit,
        });
    }

    AsteroidInteriorBlueprint Settings => AsteroidInteriorGenerator.Settings(_game);

    [Test]
    public void TheDataFile_IsLoaded()
    {
        var s = Settings;
        Assert.That(s.UniqueID, Is.EqualTo("asteroid-interior"));
        Assert.That(s.QStarDIcyJKg, Is.EqualTo(115));
        Assert.That((s.CutoffStonyM, s.CutoffIcyM, s.CutoffIronM), Is.EqualTo((10.0, 20.0, 5.0)));
        Assert.That((s.MaxFragmentsPerSplit, s.MaxTrackedPieces), Is.EqualTo((20, 40)));
        Assert.That(s.Classes.Select(c => c.Class), Is.EquivalentTo(new[] { "Stony", "Ice", "Iron" }));
        Assert.That(s.Materials.Single(m => m.Material == "Iron").MineralId, Is.EqualTo("iron"));
    }

    [Test]
    public void TheSameSeed_GivesTheSameInterior_AndAnotherSeedAnother()
    {
        var a = AsteroidInteriorGenerator.Generate(Settings, 1234, 500);
        var b = AsteroidInteriorGenerator.Generate(Settings, 1234, 500);
        Assert.That(Newtonsoft.Json.JsonConvert.SerializeObject(a), Is.EqualTo(Newtonsoft.Json.JsonConvert.SerializeObject(b)));
        var differs = Enumerable.Range(1, 20).Select(seed => AsteroidInteriorGenerator.Generate(Settings, seed, 500))
            .Select(i => Newtonsoft.Json.JsonConvert.SerializeObject(i.Fractions)).Distinct().Count();
        Assert.That(differs, Is.GreaterThan(15));
    }

    [Test]
    public void Fractions_SumToOne_AndFeatures_LieInsideTheBody()
    {
        var classes = new System.Collections.Generic.HashSet<InteriorMaterial>();
        for (int seed = 0; seed < 200; seed++)
        {
            var interior = AsteroidInteriorGenerator.Generate(Settings, seed, 500);
            classes.Add(interior.DominantClass);
            Assert.That(interior.Fractions.Sum(f => f.Fraction), Is.EqualTo(1).Within(1e-9));
            Assert.That(interior.Fractions.All(f => f.Fraction > 0), Is.True);
            foreach (var f in interior.Features)
            {
                double r = Math.Sqrt(f.X * f.X + f.Y * f.Y + f.Z * f.Z);
                Assert.That(r + (f.Kind == FeatureKind.Seam ? 0 : f.SizeM), Is.LessThanOrEqualTo(500 + 1e-6), $"seed {seed}: {f.Kind}");
                Assert.That(f.Strength, Is.InRange(0, 2));
            }
        }
        Assert.That(classes, Is.EquivalentTo(new[] { InteriorMaterial.Stony, InteriorMaterial.Ice, InteriorMaterial.Iron }), "every class turns up");
    }

    [Test]
    public void TheDoomAsteroid_GetsItsInteriorAtStart_AndItsQStarDFromIt()
    {
        var rock = AsteroidFactory.CreateDoomAsteroid(_sys, _earth, 50);
        if (!rock.TryGetDataBlob<AsteroidInteriorDB>(out var interior)) throw new KeyNotFoundException(nameof(AsteroidInteriorDB));
        Assert.That(interior.Seed, Is.EqualTo(AsteroidInteriorGenerator.SeedFor(_game, rock.Id)));
        if (!rock.TryGetDataBlob<DoomsdayAsteroidDB>(out var doom)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
        var expected = AsteroidInteriorGenerator.EffectiveQStarD(AsteroidInteriorGenerator.Options(Settings), interior.ToSplitInterior());
        Assert.That(doom.DisruptionEnergyJPerKg, Is.EqualTo(expected));
        Assert.That(doom.DisruptionEnergyJPerKg, Is.InRange(115 * 0.7, 250 * 1.5));
        // The DS3D input shape carries it unchanged.
        var split = interior.ToSplitInterior();
        Assert.That(split.Fractions.Length, Is.EqualTo(interior.Fractions.Count));
        Assert.That(split.Features.Length, Is.EqualTo(interior.Features.Count));
    }

    Entity Faction(out FactionInfoDB info)
    {
        var faction = FactionFactory.CreateBasicFaction(_game, "Terra", "T", 0);
        faction.FactionOwnerID = faction.Id;
        _game.Factions[faction.Id] = faction;
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        info = factionInfoDB;
        return faction;
    }

    [Test]
    public void ASurfaceSurvey_ReadsTheRockRoughly_TheCrustSurveyExactly_AndStillFindsTheCore()
    {
        var rock = AsteroidFactory.CreateDoomAsteroid(_sys, _earth, 50);
        if (!rock.TryGetDataBlob<MineralsDB>(out var minerals)) throw new KeyNotFoundException(nameof(MineralsDB));
        if (!rock.TryGetDataBlob<AsteroidInteriorDB>(out var interior)) throw new KeyNotFoundException(nameof(AsteroidInteriorDB));
        if (!rock.TryGetDataBlob<DoomsdayAsteroidDB>(out var doom)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
        Assert.That(minerals.Minerals.Values.Sum(d => (double)d.Amount.Actual), Is.EqualTo(doom.MassKg * (1 - interior.ShareOf(InteriorMaterial.Void))).Within(doom.MassKg * 1e-6),
            "the deposits are the interior's materials, a unit a kilogram");
        var regolith = _game.StartingGameData.Minerals["regolith"].ID;
        Assert.That(minerals.Minerals.ContainsKey(regolith), Is.True, "every rock has some stone");

        var faction = Faction(out var info);
        var ship = Entity.Create();
        _sys.AddEntity(ship, new BaseDataBlob[] { new NameDB("Surveyor") });
        ship.FactionOwnerID = faction.Id;
        new GeoSurveyAtb(10_000, 1).OnComponentInstallation(ship, null!);
        new GeoSurveyProcessor(ship, rock).ProcessEntity(ship, _sys.StarSysDateTime);

        if (!rock.TryGetDataBlob<GeoSurveyableDB>(out var geo)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
        Assert.That(GeoSurveyLevels.GetLevel(geo, faction.Id), Is.EqualTo(GeoSurveyLevels.SurfaceLevel));
        Assert.That(minerals.Minerals[regolith].Amount.GetAccess(info.FactionMask), Is.EqualTo(AccessLevel.Partial), "stone is read roughly");
        Assert.That(minerals.Minerals.Values.Where(d => d.Accessibility < 0.7).All(d => d.Amount.GetAccess(info.FactionMask) == AccessLevel.None),
            Is.True, "buried ice and iron are not read from the surface");
        Assert.That(DoomAsteroidScan.HasAlienTechLead(doom, faction.Id), Is.True, "the survey still finds the alien core");

        GeoSurveyLevels.MarkComplete(geo, faction.Id, GeoSurveyLevels.CrustLevel);
        GeoSurveyLevels.GrantCrustAccess(minerals, rock, info, _game, GeoSurveyLevels.CrustLevel);
        Assert.That(minerals.Minerals.Values.All(d => d.Amount.GetAccess(info.FactionMask) == AccessLevel.Full), Is.True);
        Assert.That(DoomAsteroidScan.FeaturesKnownTo(rock, faction.Id), Is.True, "seams and voids show once the crust survey is done");
    }
}
