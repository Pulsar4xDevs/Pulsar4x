using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Sensors;

namespace Pulsar4X.Tests;

/// <summary>
/// Every kind of star the settings can make: its numbers, the system round it, the light it gives panels and sensors, and its
/// trip through a save.
/// </summary>
[TestFixture]
[NonParallelizable]
public class StarTypeTests
{
    const string Scenario = "Pulsar4x.Scenario.EarlyTech";
    const double Au = UniversalConstants.Units.MetersPerAu;

    static readonly SpectralType[] AllTypes = Enum.GetValues<SpectralType>();

    /// <summary>Each type in its usual luminosity class, then the settings' evolved stars.</summary>
    static readonly (SpectralType type, LuminosityClass lum)[] Kinds = AllTypes
        .Select(t => (t, StarTypes.DefaultLuminosityClass(t)))
        .Concat(new[]
        {
            (SpectralType.B, LuminosityClass.Ia), (SpectralType.A, LuminosityClass.Ia), (SpectralType.F, LuminosityClass.IV),
            (SpectralType.G, LuminosityClass.III), (SpectralType.G, LuminosityClass.IV), (SpectralType.K, LuminosityClass.Ib),
            (SpectralType.K, LuminosityClass.III), (SpectralType.K, LuminosityClass.IV), (SpectralType.M, LuminosityClass.Ia),
            (SpectralType.M, LuminosityClass.III),
        }).ToArray();

    Game _game = null!;
    SystemGenSettingsBlueprint Settings => _game.GalaxyGen.Settings;

    WeightedList<SpectralType> _fakeStars = null!;
    List<(double real, double fake)> _evolvedChances = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        _game = GameSetup.NewFromScenario("Data", Scenario, 1224).Game;
        _fakeStars = Settings.StarTypeDistributionForFakeStars;
        _evolvedChances = Settings.EvolvedStars.Select(e => (e.RealChance, e.FakeChance)).ToList();
    }

    [TearDown]
    public void RestoreSettings()
    {
        Settings.StarTypeDistributionForFakeStars = _fakeStars;
        for (int i = 0; i < _evolvedChances.Count; i++)
            (Settings.EvolvedStars[i].RealChance, Settings.EvolvedStars[i].FakeChance) = _evolvedChances[i];
    }

    /// <summary>From here to the end of the test, every generated star is of this kind.</summary>
    void OnlyMake(SpectralType type, LuminosityClass lum)
    {
        Settings.StarTypeDistributionForFakeStars = new WeightedList<SpectralType> { { 1, type } };
        foreach (var entry in Settings.EvolvedStars)
            entry.RealChance = entry.FakeChance = entry.SpectralType == type && entry.LuminosityClass == lum ? 1 : 0;
    }

    StarSystem Generate(int seed) => _game.GalaxyGen.StarSystemFactory.CreateSystem(_game, "Star test " + seed, seed);

    static List<Entity> StarsOf(StarSystem system) => system.GetAllEntitiesWithDataBlob<StarInfoDB>();

    List<(StarInfoDB info, MassVolumeDB mv)> Stars(SpectralType type, LuminosityClass lum, int count = 40)
    {
        var system = new StarSystem();
        system.Initialize(_game, "Stars " + type + lum, 5);
        var factory = new StarFactory(_game.GalaxyGen);
        return Enumerable.Range(0, count).Select(_ => factory.GenerateStar(system, type, lum)).ToList();
    }

    static void AssertFinite(double value, string what) => Assert.That(double.IsFinite(value), Is.True, what + " is " + value);

    static void AssertGoodSignature(SensorProfileDB profile, string what)
    {
        foreach (var emission in profile.EmittedEMSpectra)
        {
            AssertFinite(emission.Magnitude, what + " magnitude");
            Assert.That(emission.Magnitude, Is.GreaterThan(0), what);
            var wave = emission.WaveForm;
            Assert.That(wave.WavelengthMin_nm, Is.GreaterThan(0), what);
            Assert.That(wave.WavelengthAverage_nm, Is.GreaterThan(wave.WavelengthMin_nm), what);
            Assert.That(wave.WavelengthMax_nm, Is.GreaterThan(wave.WavelengthAverage_nm).And.LessThan(double.PositiveInfinity), what);
        }
    }

    // ---- settings ------------------------------------------------------------------------

    [Test]
    public void EveryTypeIsRolledOnce_AndHasItsTables()
    {
        foreach (var list in new[] { Settings.StarTypeDistributionForRealStars, Settings.StarTypeDistributionForFakeStars })
        {
            Assert.That(list.Select(w => w.Value), Is.Unique, "no type is listed twice");
            Assert.That(list.Select(w => w.Value), Is.EquivalentTo(AllTypes));
            Assert.That(list.Sum(w => w.Weight), Is.EqualTo(100).Within(0.01));
        }
        Assert.That(Settings.EvolvedStars.Select(e => (e.SpectralType, e.LuminosityClass)), Is.EquivalentTo(Kinds.Skip(AllTypes.Length)));
        foreach (var (type, lum) in Kinds)
        {
            var ranges = Settings.RangesFor(type, lum);
            foreach (var range in new[] { ranges.Mass_kg, ranges.Radius_AU, ranges.OrbitalDistance_AU })
                Assert.That(range.Min, Is.GreaterThan(0).And.LessThan(range.Max), type + " " + lum);
        }
    }

    [Test]
    public void TheEvolvedStarsAreRolledFromTheSettingsChances()
    {
        Settings.StarTypeDistributionForFakeStars = new WeightedList<SpectralType> { { 1, SpectralType.K } };
        var classes = Enumerable.Range(1, 80).SelectMany(seed => StarsOf(Generate(seed))).Select(s => s.GetDataBlob<StarInfoDB>().LuminosityClass).ToList();
        Assert.That(classes.Count(c => c == LuminosityClass.V), Is.GreaterThan(classes.Count / 2), "most stay on the main sequence");
        Assert.That(classes, Does.Contain(LuminosityClass.III));
    }

    // ---- the stars -----------------------------------------------------------------------

    [Test]
    public void EveryKindOfStar_HasSoundNumbers([ValueSource(nameof(Kinds))] (SpectralType type, LuminosityClass lum) kind)
    {
        var ranges = Settings.RangesFor(kind.type, kind.lum);
        foreach (var (info, mv) in Stars(kind.type, kind.lum))
        {
            string what = info.Class;
            Assert.That((info.SpectralType, info.LuminosityClass), Is.EqualTo(kind));
            Assert.That(info.SpectralSubDivision, Is.InRange(0, 9), what);
            Assert.That(mv.MassDry, Is.InRange(ranges.Mass_kg.Min * 0.999, ranges.Mass_kg.Max * 1.001), what);
            Assert.That(mv.RadiusInM, Is.InRange(ranges.Radius_AU.Min * Au * 0.99, ranges.Radius_AU.Max * Au * 1.01), what);
            Assert.That(mv.RadiusInM, Is.GreaterThanOrEqualTo(StarTypes.SchwarzschildRadius_m(mv.MassDry) * 0.999), what);
            AssertFinite(mv.DensityDry_gcm, what + " density");
            Assert.That(info.Temperature, Is.InRange(-273.15, 2_000_000), what);
            Assert.That(info.Age, Is.InRange(0, 1.4e10), what);
            AssertFinite(info.Luminosity, what + " luminosity");
            Assert.That(info.Luminosity, kind.type == SpectralType.BH ? Is.Zero : Is.GreaterThan(0), what);
            Assert.That(info.HasHabitableZone, Is.EqualTo(kind.type is not (SpectralType.NS or SpectralType.BH)), what);
            AssertFinite(info.MinHabitableRadius_AU, what);
            AssertFinite(info.MaxHabitableRadius_AU, what);

            var profile = SensorTools.SetStarEmmisionSig(info, mv);
            AssertGoodSignature(profile, what);
            Assert.That(profile.EmittedEMSpectra.Count, Is.EqualTo(info.IsPulsar ? 3 : kind.type == SpectralType.BH ? 0 : 1), what);
        }
    }

    [Test]
    public void TheKindsAreOrderedAsTheyShouldBe()
    {
        double Mean(SpectralType type, LuminosityClass lum, Func<(StarInfoDB info, MassVolumeDB mv), double> of) => Stars(type, lum).Average(of);
        double sunLike = Mean(SpectralType.G, LuminosityClass.V, s => s.info.Luminosity);
        Assert.That(Mean(SpectralType.D, LuminosityClass.D, s => s.info.Luminosity), Is.LessThan(0.2 * sunLike), "a white dwarf is faint");
        Assert.That(Mean(SpectralType.Y, LuminosityClass.Substellar, s => s.info.Luminosity), Is.LessThan(1e-5 * sunLike));
        Assert.That(Mean(SpectralType.M, LuminosityClass.III, s => s.info.Luminosity), Is.GreaterThan(100 * sunLike), "a red giant is bright");
        Assert.That(Mean(SpectralType.W, LuminosityClass.Ia, s => s.info.Luminosity), Is.GreaterThan(1e4 * sunLike));
        Assert.That(Mean(SpectralType.NS, LuminosityClass.Remnant, s => s.mv.RadiusInM), Is.InRange(10_000, 15_000));

        var dwarfs = Stars(SpectralType.D, LuminosityClass.D).OrderBy(s => s.mv.MassDry).ToList();
        Assert.That(dwarfs[^1].mv.RadiusInM, Is.LessThan(dwarfs[0].mv.RadiusInM), "the heavier the white dwarf, the smaller");
    }

    [Test]
    public void NeutronStars_SpinAndSomeArePulsars()
    {
        var stars = Stars(SpectralType.NS, LuminosityClass.Remnant, 200).Select(s => s.info).ToList();
        Assert.That(stars.Count(s => s.IsPulsar), Is.InRange(80, 160), "about 60 in 100");
        Assert.That(stars.All(s => s.SpinPeriod_s > 0.001 && s.MagneticField_T > 0), Is.True);
        Assert.That(stars.Where(s => !s.IsPulsar).All(s => s.HighEnergyLuminosity == 0 && s.BeamHalfAngle_deg == 0), Is.True);
        Assert.That(stars.Where(s => s.IsPulsar).All(s => s.HighEnergyLuminosity > 0 && s.BeamHalfAngle_deg > 0), Is.True);
        Assert.That(stars.Select(StarTypes.Describe).Distinct(), Is.EquivalentTo(new[] { "Neutron star", "Pulsar", "Millisecond pulsar" }));
    }

    // ---- light and signature ---------------------------------------------------------------

    [Test]
    public void APulsar_IsTheOnlyStarARadioReceiverHears()
    {
        bool Radio(StarInfoDB info, MassVolumeDB mv) => SensorTools.SetStarEmmisionSig(info, mv).EmittedEMSpectra.Any(e => e.WaveForm.WavelengthMax_nm > 1e9);
        foreach (var (type, lum) in Kinds)
            foreach (var (info, mv) in Stars(type, lum, 10))
                Assert.That(Radio(info, mv), Is.EqualTo(info.IsPulsar), info.Class);
    }

    [Test]
    public void ABrownDwarf_ShinesInInfrared_AndABlackHoleOnlyByItsDisk()
    {
        foreach (var type in new[] { SpectralType.L, SpectralType.T, SpectralType.Y })
            foreach (var (info, mv) in Stars(type, LuminosityClass.Substellar))
                Assert.That(SensorTools.SetStarEmmisionSig(info, mv).EmittedEMSpectra.Single().WaveForm.WavelengthAverage_nm, Is.GreaterThan(1000), info.Class);

        var (hole, holeMass) = Stars(SpectralType.BH, LuminosityClass.Remnant, 1)[0];
        Assert.That(SensorTools.SetStarEmmisionSig(hole, holeMass).EmittedEMSpectra, Is.Empty);
        hole.HasAccretionDisk = true;
        hole.HighEnergyLuminosity = 100;
        var disk = SensorTools.SetStarEmmisionSig(hole, holeMass);
        AssertGoodSignature(disk, "disk");
        Assert.That(disk.EmittedEMSpectra.Single().WaveForm.WavelengthMax_nm, Is.LessThan(20), "X-rays");
    }

    [Test]
    public void ASolarPanelsOutput_FollowsTheStar([ValueSource(nameof(Kinds))] (SpectralType type, LuminosityClass lum) kind)
    {
        OnlyMake(kind.type, kind.lum);
        var system = Generate(3);
        var star = StarsOf(system)[0];
        var info = star.GetDataBlob<StarInfoDB>();
        var panel = new EnergySolarGenerationAtb(550, 300, 20, 10, 100);
        double at = Math.Max(Au, 3 * star.GetDataBlob<MassVolumeDB>().RadiusInM);
        double output = EnergyGenHotloopProcessor.SolarAt(system, star.GetDataBlob<Movement.PositionDB>().AbsolutePosition + new Vector3(at, 0, 0), new[] { panel });
        AssertFinite(output, info.Class + " solar output");
        if (StarTypes.IsNeutronStarOrBlackHole(kind.type) || StarTypes.IsBrownDwarf(kind.type))
            Assert.That(output, Is.Zero, info.Class + " gives a panel nothing");
        else if (StarTypes.IsClassicType(kind.type) && kind.type != SpectralType.M || kind.type == SpectralType.W)
            Assert.That(output, Is.GreaterThan(0), info.Class);
    }

    // ---- systems ---------------------------------------------------------------------------

    [Test]
    public void ASystemRoundEveryKind_HasNothingInsideAStar([ValueSource(nameof(Kinds))] (SpectralType type, LuminosityClass lum) kind)
    {
        OnlyMake(kind.type, kind.lum);
        for (int seed = 1; seed <= 25; seed++)
        {
            var system = Generate(seed);
            var stars = StarsOf(system);
            Assert.That(stars, Is.Not.Empty);
            foreach (var star in stars)
            {
                var info = star.GetDataBlob<StarInfoDB>();
                Assert.That((info.SpectralType, info.LuminosityClass), Is.EqualTo(kind));
                AssertGoodSignature(star.GetDataBlob<SensorProfileDB>(), info.Class);
            }
            foreach (var entity in system.GetAllEntitiesWithDataBlob<OrbitDB>())
            {
                string what = $"seed {seed}: {entity.GetDataBlob<NameDB>().DefaultName}";
                var orbit = entity.GetDataBlob<OrbitDB>();
                var position = entity.GetDataBlob<Movement.PositionDB>().AbsolutePosition;
                AssertFinite(position.X + position.Y + position.Z, what + " position");
                if (orbit.Parent is not { } parent)
                    continue;
                AssertFinite(orbit.OrbitalPeriod.TotalSeconds, what + " period");
                Assert.That(orbit.OrbitalPeriod, Is.GreaterThan(TimeSpan.Zero), what);
                Assert.That(orbit.Eccentricity, Is.InRange(0, 0.9999), what);
                double radii = parent.GetDataBlob<MassVolumeDB>().RadiusInM + entity.GetDataBlob<MassVolumeDB>().RadiusInM;
                Assert.That(orbit.Periapsis, Is.GreaterThan(radii), what + " clears what it orbits");
                if (entity.TryGetDataBlob<SystemBodyInfoDB>(out var body))
                {
                    AssertFinite(body.BaseTemperature, what + " temperature");
                    Assert.That(body.BaseTemperature, Is.GreaterThanOrEqualTo(-273.15f), what);
                    AssertFinite(body.Gravity, what + " gravity");
                    Assert.That(entity.GetDataBlob<MassVolumeDB>().MassDry, Is.GreaterThan(0), what + " mass");
                }
                if (entity.TryGetDataBlob<AtmosphereDB>(out var atmosphere))
                {
                    AssertFinite(atmosphere.Pressure, what + " pressure");
                    AssertFinite(atmosphere.SurfaceTemperature, what + " surface temperature");
                }
            }
        }
    }

    [Test]
    public void SomePulsarsHavePlanets()
    {
        OnlyMake(SpectralType.NS, LuminosityClass.Remnant);
        Assert.That(Enumerable.Range(1, 60).Any(seed => Generate(seed).GetAllEntitiesWithDataBlob<SystemBodyInfoDB>()
            .Any(b => b.GetDataBlob<SystemBodyInfoDB>().BodyType is BodyType.Terrestrial or BodyType.GasGiant or BodyType.IceGiant or BodyType.GasDwarf)), Is.True);
    }

    [Test]
    public void TheHeaviestStarIsTheRoot_AndTheStarsAreLetteredInOrder()
    {
        int multiples = 0;
        for (int seed = 1; seed <= 60; seed++)
        {
            var stars = StarsOf(Generate(seed));
            if (stars.Count < 2)
                continue;
            multiples++;
            var root = stars.Single(s => s.GetDataBlob<OrbitDB>().Parent == null);
            Assert.That(root.GetDataBlob<MassVolumeDB>().MassDry, Is.EqualTo(stars.Max(s => s.GetDataBlob<MassVolumeDB>().MassDry)), $"seed {seed}");
            string system = "Star test " + seed + " ";
            Assert.That(stars.Select(s => s.GetDataBlob<NameDB>().DefaultName[system.Length]), Is.EquivalentTo("ABCDEFGH".Take(stars.Count)), $"seed {seed}");
            Assert.That(root.GetDataBlob<NameDB>().DefaultName[system.Length], Is.EqualTo('A'));
        }
        Assert.That(multiples, Is.GreaterThan(0));
    }

    [Test]
    public void ABlackHoleCloseToAStar_IsFed()
    {
        // Half black holes, half giants: some pair comes close.
        Settings.StarTypeDistributionForFakeStars = new WeightedList<SpectralType> { { 1, SpectralType.BH }, { 1, SpectralType.G } };
        Settings.BlackHoleAccretionChance = 0;
        try
        {
            int fed = 0;
            for (int seed = 1; seed <= 200; seed++)
                foreach (var star in StarsOf(Generate(seed)))
                {
                    var info = star.GetDataBlob<StarInfoDB>();
                    if (info.SpectralType != SpectralType.BH)
                        continue;
                    Assert.That(star.GetDataBlob<SensorProfileDB>().EmittedEMSpectra.Count, Is.EqualTo(info.HasAccretionDisk ? 1 : 0));
                    if (info.HasAccretionDisk)
                        fed++;
                }
            Assert.That(fed, Is.GreaterThan(0));
        }
        finally
        {
            Settings.BlackHoleAccretionChance = 0.1;
        }
    }

    [Test]
    public void ALowOrbitRoundAnEarth_IsWhatItWas_AndRoundANeutronStarIsSafe()
    {
        Assert.That(OrbitMath.LowOrbitRadius(6.4e6, 6e24), Is.EqualTo(OrbitMath.LowOrbitRadius(6.4e6)));
        Assert.That(OrbitMath.LowOrbitRadius(7e8, 2e30), Is.EqualTo(OrbitMath.LowOrbitRadius(7e8)));
        double low = OrbitMath.LowOrbitRadius(12_000, 3e30);
        double speed = Math.Sqrt(GeneralMath.StandardGravitationalParameter(3e30) / low);
        Assert.That(speed, Is.EqualTo(0.01 * UniversalConstants.Units.SpeedOfLightInMetresPerSecond).Within(1));
    }

    // ---- saves and hand-made systems ---------------------------------------------------------

    [Test]
    public void TheNewFields_ComeBackFromASave()
    {
        var game = GameSetup.NewFromScenario("Data", Scenario, 77).Game;
        var star = StarsOf(game.Systems.First(s => StarsOf(s).Count > 0))[0];
        var info = star.GetDataBlob<StarInfoDB>();
        info.SpectralType = SpectralType.NS;
        info.LuminosityClass = LuminosityClass.Remnant;
        info.IsPulsar = true;
        info.SpinPeriod_s = 0.033;
        info.MagneticField_T = 3.8e8;
        info.BeamHalfAngle_deg = 7;
        info.HighEnergyLuminosity = 1234;
        info.HasAccretionDisk = true; // no star has both; this is about the fields

        var back = Game.Load(Game.Save(game)).Systems.SelectMany(StarsOf).Single(s => s.Id == star.Id).GetDataBlob<StarInfoDB>();
        Assert.That((back.SpectralType, back.LuminosityClass, back.IsPulsar, back.HasAccretionDisk),
            Is.EqualTo((SpectralType.NS, LuminosityClass.Remnant, true, true)));
        Assert.That((back.SpinPeriod_s, back.MagneticField_T, back.BeamHalfAngle_deg, back.HighEnergyLuminosity),
            Is.EqualTo((0.033, 3.8e8, 7.0, 1234.0)));
        Assert.That(back.HasHabitableZone, Is.False);

        var copy = (StarInfoDB)info.Clone();
        Assert.That((copy.IsPulsar, copy.SpinPeriod_s, copy.HighEnergyLuminosity), Is.EqualTo((true, 0.033, 1234.0)));
    }

    [Test]
    public void TheSun_IsAsItWas()
    {
        var sun = _game.Systems.Single(s => s.ID == "system-sol").GetAllEntitiesWithDataBlob<StarInfoDB>().Single();
        var info = sun.GetDataBlob<StarInfoDB>();
        Assert.That((info.SpectralType, info.LuminosityClass, StarTypes.Describe(info)), Is.EqualTo((SpectralType.G, LuminosityClass.V, "")));
        var light = sun.GetDataBlob<SensorProfileDB>().EmittedEMSpectra.Single();
        double peak = SensorTools.StarPeakWavelengthNm(info.Temperature);
        Assert.That((light.WaveForm.WavelengthMin_nm, light.WaveForm.WavelengthAverage_nm, light.WaveForm.WavelengthMax_nm), Is.EqualTo((peak - 300, peak, peak + 600)));
        Assert.That(light.Magnitude, Is.EqualTo(info.Luminosity * SensorTools.SolarLuminosity_W));
    }

    [Test]
    public void AModCanPlaceAPulsarOrABlackHole()
    {
        var system = new StarSystem();
        system.Initialize(_game, "Hand made", 9);
        var pulsar = StarFactory.CreateFromBlueprint(system, Settings, new StarBlueprint
        {
            Name = "Lighthouse",
            Info = new StarBlueprint.StarInfoBlueprint { SpectralType = "NS", Mass = 2.8e30, Radius = 12, Temperature = 1e6, Luminosity = 1e-4, PulsarPeriod_s = 0.1 },
        });
        Assert.That(pulsar.GetDataBlob<NameDB>().DefaultName, Is.EqualTo("Lighthouse A PSR"));
        Assert.That(pulsar.GetDataBlob<SensorProfileDB>().EmittedEMSpectra.Count, Is.EqualTo(3));

        var hole = StarFactory.CreateFromBlueprint(system, Settings, new StarBlueprint
        {
            Name = "Pit",
            Info = new StarBlueprint.StarInfoBlueprint { SpectralType = "BH", Mass = 2e31, AccretionLuminosity = 500 },
        });
        Assert.That(hole.GetDataBlob<MassVolumeDB>().RadiusInM, Is.EqualTo(StarTypes.SchwarzschildRadius_m(2e31)).Within(1));
        Assert.That(StarTypes.Describe(hole.GetDataBlob<StarInfoDB>()), Is.EqualTo("Accreting black hole"));
    }
}
