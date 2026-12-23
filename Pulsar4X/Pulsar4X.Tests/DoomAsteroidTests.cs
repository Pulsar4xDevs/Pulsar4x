using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Colonies.Impact;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.DoomAsteroid;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;

namespace Pulsar4X.Tests;

/// <summary>
/// The Earth-bound doom asteroid: its 50-year intercept orbit, the alien device a survey finds, weapon hits resolved on its
/// SandSim impact site, and the scaled Earth impact slice. See docs/plans/doom-asteroid-sandsim.md.
/// </summary>
[TestFixture]
[NonParallelizable]
public class DoomAsteroidTests
{
    const double EarthRadiusM = 6.371e6;

    Game _game = null!;
    StarSystem _sys = null!;
    Entity _earth = null!;

    [SetUp]
    public void SetUp()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        _game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        _game.Settings.EnforceSingleThread = true;
        // DamageSim3D is the default when its package is found; the tests that want it say so.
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
            MassVolumeDB.NewFromMassAndRadius_m(earthMass, EarthRadiusM), orbit,
        });
    }

    [TearDown]
    public void BackToSimple()
    {
        _game.Settings.DamageEngineId = SimpleDamageEngine.EngineId;
        _game.Damage.ResetEngines();
        _game.Damage.Replays.Clear();
    }

    Entity Doom(double years = AsteroidFactory.DefaultDoomYears) => AsteroidFactory.CreateDoomAsteroid(_sys, _earth, years);

    readonly System.Collections.Generic.List<string> _log = new();

    /// <summary>
    /// The settings a game saved while SandSim was offered still carry "sandsim"; body hits read it as DamageSim3D. The DamageSim3D
    /// wrapper resolves ships only, so it declines a body's scene and the simple engine answers (asserted by <see cref="AskedDamageSim3D"/>).
    /// </summary>
    void UseRetiredSandSimSetting()
    {
        Assume.That(RuntimeInformation.ProcessArchitecture, Is.EqualTo(Architecture.X64), "the DamageSim3D package carries x64 native cores");
        _game.Settings.DamageEngineId = DamageEngineRegistry.RetiredEngineId;
        _game.Settings.UseSimpleForOutOfViewNpcCombat = false;
        _game.Damage.ResetEngines();
        _game.Damage.Replays.CaptureAll = true;
        _log.Clear();
        _game.Damage.Log += _log.Add;
    }

    void AskedDamageSim3D() =>
        Assert.That(_log, Has.Some.StartsWith($"Damage engine '{DamageEngineRegistry.DamageSim3DEngineId}'"), string.Join("; ", _log));

    [Test]
    public void Factory_PutsTheRockOnEarth_FiftyYearsOut()
    {
        var now = _sys.StarSysDateTime;
        var rock = Doom();
        if (!rock.TryGetDataBlob<DoomsdayAsteroidDB>(out var doom)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
        if (!rock.TryGetDataBlob<OrbitDB>(out var orbit)) throw new KeyNotFoundException(nameof(OrbitDB));

        Assert.That((doom.PredictedImpactDate - now).TotalDays / 365.25, Is.EqualTo(50).Within(0.01));
        Assert.That(doom.TargetBodyId, Is.EqualTo(_earth.Id));
        Assert.That(doom.State, Is.EqualTo(DoomAsteroidState.Inbound));
        Assert.That(orbit.Eccentricity, Is.InRange(0.3, 0.9), "a bound Apollo-type orbit");

        if (!_earth.TryGetDataBlob<OrbitDB>(out var earthOrbit)) throw new KeyNotFoundException(nameof(OrbitDB));
        var miss = (OrbitMath.GetPosition(orbit, doom.PredictedImpactDate) - OrbitMath.GetPosition(earthOrbit, doom.PredictedImpactDate)).Length();
        Assert.That(miss, Is.LessThan(EarthRadiusM), "at the impact date it is inside Earth");
        var today = (OrbitMath.GetPosition(orbit, now) - OrbitMath.GetPosition(earthOrbit, now)).Length();
        Assert.That(today, Is.GreaterThan(1e9), "today it is far away");
        Assert.That(doom.ImpactSpeedMs, Is.InRange(15000, 20000));
        Assert.That(rock.HasDataBlob<GeoSurveyableDB>(), Is.True);
    }

    [Test]
    public void Surveying_FindsTheAlienCore_Once()
    {
        var rock = Doom();
        var faction = FactionFactory.CreateBasicFaction(_game, "Terra", "T", 0);
        faction.FactionOwnerID = faction.Id;
        _game.Factions[faction.Id] = faction;
        var ship = Entity.Create();
        _sys.AddEntity(ship, new BaseDataBlob[] { new NameDB("Surveyor") });
        ship.FactionOwnerID = faction.Id;
        new GeoSurveyAtb(10_000, 1).OnComponentInstallation(ship, null!);

        new GeoSurveyProcessor(ship, rock).ProcessEntity(ship, _sys.StarSysDateTime);

        if (!rock.TryGetDataBlob<DoomsdayAsteroidDB>(out var doom)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
        Assert.That(DoomAsteroidScan.HasAlienTechLead(doom, faction.Id), Is.True);
        Assert.That(DoomAsteroidScan.Scan(rock, faction.Id, _sys.StarSysDateTime), Is.False, "found only once");
        Assert.That(DoomAsteroidScan.DiscoveryText(rock, doom), Does.Contain("Earth").And.Contain("on purpose"));
    }

    [Test]
    public void SiteScene_HoldsTheAlienCore_InPartMatMaterials()
    {
        var scene = AsteroidSceneBuilder.Build(_game.StartingGameData);
        var blocks = scene.Slices[0].Blocks;
        Assert.That(blocks.Count(b => b.SlotId == AsteroidSceneBuilder.AlienCoreSlot), Is.EqualTo(4));
        Assert.That(blocks.Select(b => b.MaterialKey).Distinct(), Is.SubsetOf(scene.Materials.Select(m => m.Key)));
        Assert.That(scene.MaterialLibrary, Is.Not.Null, "the asteroid brings Pulsar's library");
        var alloy = scene.Materials.Single(m => m.Key == AsteroidSceneBuilder.AlienAlloy);
        Assert.That(alloy.DensityKgM3, Is.EqualTo(6400), "the alien-alloy PartMat");
        Assert.That(alloy.LatentHeatFusionJKg, Is.GreaterThan(0), "with phase data");
        foreach (var m in scene.Materials)
            Assert.That(m.BoilingPointK, Is.GreaterThan(0), m.Key + ": every site material has phase data");
    }

    [Test]
    public void ASavedSandSimSetting_AsksDamageSim3D_AndTheHitCarvesTheRock_WithAReplay()
    {
        UseRetiredSandSimSetting();
        var rock = Doom();
        if (!rock.TryGetDataBlob<DoomsdayAsteroidDB>(out var doom)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
        var impact = ShipFacing.GetFacing(rock, rock.StarSysDateTime).ImpactFrom(new Vector3(1, 0, 0));
        var slug = new KineticHit(impact, 50, new Vec3d(-15000, 0, 0), SourceId: "railgun");

        var watch = Stopwatch.StartNew();
        var applied = _game.Damage.ResolveAndApply(rock, new DamageEvent[] { slug }, null, "Railgun");
        TestContext.Out.WriteLine($"asteroid site hit: {watch.ElapsedMilliseconds} ms, {applied.ComponentsDamaged} slots damaged, mass lost {doom.InitialMassKg - doom.MassKg:N0} kg");

        AskedDamageSim3D();
        Assert.That(applied.Result.Status, Is.EqualTo(DamageStatus.Completed), applied.Result.Message);
        Assert.That(applied.ComponentsDamaged, Is.GreaterThan(0));
        Assert.That(doom.MassKg, Is.LessThan(doom.InitialMassKg));
        Assert.That(doom.Integrity, Is.LessThan(1));
        Assert.That(doom.HitCount, Is.EqualTo(1));
        Assert.That(doom.SceneHealth.Keys.Any(k => k.StartsWith("regolith")), Is.True, "the face takes the crater");

        var record = _game.Damage.Replays.Snapshot().Single();
        Assert.That(record.TargetId, Is.EqualTo(rock.Id));
        Assert.That(record.Replay, Is.Not.Null);
        Assert.That(record.Slots.Any(s => s.HealthAfter < s.HealthBefore), Is.True);
        Assert.That(record.Summary, Does.Contain("Whole rock (StubAsteroidFracture, DamageSim3D AsteroidHit coupling): Cratered"));
    }

    // Was AMegatonBlast_ShattersIt_WithoutTheWatchdog: since the splitting doom asteroid (2026-12-18) a split leaves tracked pieces,
    // not a safe "shattered" rock.
    [Test]
    public void AMegatonContactBlast_SplitsIt_WithoutTheWatchdog()
    {
        UseRetiredSandSimSetting();
        var rock = Doom();
        var impact = ShipFacing.GetFacing(rock, rock.StarSysDateTime).ImpactFrom(new Vector3(1, 0, 0));
        var nuke = new BlastHit(impact, 4.184e15, 0, "nuke");

        var watch = Stopwatch.StartNew();
        var applied = _game.Damage.ResolveAndApply(rock, new DamageEvent[] { nuke });
        TestContext.Out.WriteLine($"megaton on the site: {watch.ElapsedMilliseconds} ms, engine {applied.Result.EngineId}");

        AskedDamageSim3D();
        Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(10)));
        Assert.That(applied.ShipDestroyed, Is.True);
        Assert.That(rock.IsValid, Is.False, "the split rock is gone");
        var pieces = _sys.GetAllEntitiesWithDataBlob<DoomFragmentDB>();
        Assert.That(pieces, Is.Not.Empty, "its pieces are bodies of their own");
        Assert.That(pieces.All(p => (p.TryGetDataBlob<DoomFragmentDB>(out var doomFragmentDB) ? doomFragmentDB : throw new KeyNotFoundException(nameof(DoomFragmentDB))).RootId == rock.Id), Is.True);
    }

    [Test]
    public void EnoughMomentumEarly_DeflectsIt()
    {
        var rock = Doom();
        var impact = ShipFacing.GetFacing(rock, rock.StarSysDateTime).ImpactFrom(new Vector3(1, 0, 0));
        // A 100 t kinetic impactor at 20 km/s, DamageSim3D's β about 2.3: about 3 mm/s, which 50 years turn into a miss of over two
        // Earth radii. (50 t gives about 1.5 mm/s and a miss of about 7,200 km: short.)
        var impactor = new KineticHit(impact, 100_000, new Vec3d(-20000, 0, 0), SourceId: "impactor");

        _game.Damage.ResolveAndApply(rock, new DamageEvent[] { impactor });

        if (!rock.TryGetDataBlob<DoomsdayAsteroidDB>(out var doom)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
        Assert.That(doom.LastHitOutcome, Is.EqualTo("Cratered"));
        Assert.That(doom.State, Is.EqualTo(DoomAsteroidState.Deflected));
        Assert.That(DoomAsteroidDamage.PredictedMissDistanceM(doom, rock.StarSysDateTime), Is.GreaterThan(1.5 * EarthRadiusM));
    }

    [Test]
    public void AMegatonStandOffBurst_PushesItAside_WithoutShatteringIt()
    {
        var rock = Doom();
        var impact = ShipFacing.GetFacing(rock, rock.StarSysDateTime).ImpactFrom(new Vector3(1, 0, 0));

        // 1 Mt 100 m off the surface: DamageSim3D's X-ray and neutron blow-off push the rock (about 15 mm/s) and leave it whole.
        // Since the splitting doom asteroid the outcome is the fracture's (Cratered, below Q*D,eff), not DamageSim3D's "Intact".
        _game.Damage.ResolveAndApply(rock, new DamageEvent[] { new BlastHit(impact, 4.184e15, 100, "nuke") });

        if (!rock.TryGetDataBlob<DoomsdayAsteroidDB>(out var doom)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
        Assert.That(doom.LastHitOutcome, Is.EqualTo("Cratered"));
        Assert.That(doom.Integrity, Is.GreaterThan(0.9));
        Assert.That(doom.DeflectionDeltaVMs, Is.GreaterThan(5e-3));
        Assert.That(doom.State, Is.EqualTo(DoomAsteroidState.Deflected));
    }

    [Test]
    public void ImpactTrigger_HitsEarth_WithAReplay()
    {
        _game.Damage.Replays.CaptureAll = true;
        var rock = Doom();

        Assert.That(DoomAsteroidProcessor.Impact(rock), Is.True);

        if (!rock.TryGetDataBlob<DoomsdayAsteroidDB>(out var doomsdayAsteroidDB)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
        Assert.That(doomsdayAsteroidDB.State, Is.EqualTo(DoomAsteroidState.Impacted));
        Assert.That(_game.Damage.Replays.Snapshot().Single().TargetName, Is.EqualTo("Earth"));
        Assert.That(DoomAsteroidProcessor.Impact(rock), Is.False, "it hits once");
    }

    [Test]
    public void TheImpactReplay_CarriesTheCutThroughTheCrater()
    {
        _game.Damage.Replays.CaptureAll = true;
        var rock = Doom();

        Assert.That(DoomAsteroidProcessor.Impact(rock), Is.True);

        var record = _game.Damage.Replays.Snapshot().Single();
        Assert.That(record.EngineId, Is.EqualTo(EarthImpactSlice.EngineId));
        var section = record.Cinematic?.Section;
        Assert.That(section, Is.Not.Null, "DamageSim3D's cross-section of the ground impact");
        TestContext.Out.WriteLine(FormattableString.Invariant(
            $"{record.Summary}; {section!.EnergyMt:N0} Mt, rock at {section.RockImpactSpeedMs:0} m/s at the sea floor, transient {section.TransientDiameterM:0} m"));
        // The test Earth has no generated surface: the default 4 km of sea. Since DamageSim3D 82d59f8 the water drag uses the water
        // drag coefficient 0.877 (not the atmospheric 2), so the rock keeps much more of its speed: here 1,277 m/s at the sea floor,
        // and the sea floor's crater is 3.9 km across (before: under 100 m/s and about 1 km).
        Assert.That(section.WaterDepthM, Is.EqualTo(EarthImpactSlice.OceanRealM));
        Assert.That(section.RockImpactSpeedMs, Is.InRange(1_000, 1_600));
        Assert.That(section.FinalDiameterM, Is.InRange(3_000, 5_000));
        // The transient water cavity and its rim wave, carried for the Section tab and the summary.
        Assert.That(section.WaterTransientDiameterM, Is.GreaterThan(section.WaterDepthM));
        Assert.That(section.RimWaveAmplitudeM, Is.GreaterThan(0));
        Assert.That(record.Summary, Does.Contain("water cavity").And.Contain("rim wave"));
        Assert.That(section.Cells.Contains(CraterSectionCell.Water), Is.True);
        Assert.That(section.Cells.Contains(CraterSectionCell.Fireball), Is.True);
        Assert.That(record.Summary, Does.Contain("crater"));
    }
}
