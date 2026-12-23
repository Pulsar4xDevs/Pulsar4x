using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Colonies.Impact;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.DoomAsteroid;
using Pulsar4X.DoomAsteroid.Fracture;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;

namespace Pulsar4X.Tests;

/// <summary>
/// The splitting doom asteroid, phases 4-6 and 8: a hit at or above Q*D,eff splits the rock through the fracture interface (the stub)
/// into pieces on their own orbits and a debris cloud; each piece's closest approach and chance of hitting; the cloud's spread, Earth
/// share and capped shower; re-splits under the global cap and the clean-up of pieces that missed.
/// </summary>
[TestFixture]
[NonParallelizable]
public class DoomAsteroidSplitTests
{
    const double EarthRadiusM = 6.371e6;
    const double Megaton = 4.184e15;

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
            MassVolumeDB.NewFromMassAndRadius_m(earthMass, EarthRadiusM), orbit,
        });
    }

    Entity Doom(double days) => AsteroidFactory.CreateDoomAsteroid(_sys, _earth, _sys.StarSysDateTime + TimeSpan.FromDays(days));

    static DamageEvent ContactNuke(Entity rock, double yieldJ = 10 * Megaton)
        => new BlastHit(ShipFacing.GetFacing(rock, rock.StarSysDateTime).ImpactFrom(new Vector3(1, 0, 0)), yieldJ, 0, "nuke");

    List<Entity> Pieces() => _sys.GetAllEntitiesWithDataBlob<DoomFragmentDB>().Where(e => e.IsValid).ToList();

    List<Entity> Clouds() => _sys.GetAllEntitiesWithDataBlob<DebrisCloudDB>().Where(e => e.IsValid).ToList();

    AsteroidSplitInput StubInput(int seed, bool seam = false, double yieldJ = 10 * Megaton)
    {
        var interior = new AsteroidInterior
        {
            Structure = BodyStructure.RubblePile,
            DominantClass = InteriorMaterial.Stony,
            Fractions = new[] { new MaterialFraction(InteriorMaterial.Rubble, 0.8), new MaterialFraction(InteriorMaterial.Iron, 0.1),
                new MaterialFraction(InteriorMaterial.Ice, 0.05), new MaterialFraction(InteriorMaterial.Void, 0.05) },
            Features = seam ? new[] { new InteriorFeature { Kind = FeatureKind.Seam, Material = InteriorMaterial.Rubble, SizeM = 400, DirZ = 1, Strength = 0.3 } }
                : Array.Empty<InteriorFeature>(),
        };
        return new AsteroidSplitInput
        {
            Body = new Pulsar4X.DoomAsteroid.Fracture.BodySpec { MassKg = 1.5e12, RadiusM = 500, BulkDensityKgM3 = 1.5e12 / (4.0 / 3.0 * Math.PI * 500 * 500 * 500) },
            Interior = interior,
            Impulse = new ImpulseSpec { Kind = ImpulseKind.NuclearContact, YieldJ = yieldJ, HitX = 500, DirX = -1 },
            Options = AsteroidInteriorGenerator.Options(AsteroidInteriorGenerator.Settings(_game)),
            Seed = seed,
        };
    }

    // Phase 4 ------------------------------------------------------------------------------------------------------------------

    [Test]
    public void TheStub_IsDeterministic_ConservesMass_KeepsTheCutOffs_AndTheCap()
    {
        var input = StubInput(42);
        var a = new StubAsteroidFracture().Split(input);
        var b = new StubAsteroidFracture().Split(StubInput(42));
        Assert.That(a.Outcome, Is.EqualTo(SplitOutcome.Split));
        Assert.That(Newtonsoft.Json.JsonConvert.SerializeObject(a), Is.EqualTo(Newtonsoft.Json.JsonConvert.SerializeObject(b)), "same seed, same pieces");
        Assert.That(a.Fragments.Sum(f => f.MassKg) + a.Debris.TotalMassKg, Is.EqualTo(1.5e12).Within(1.5e12 * 1e-9), "fragment + debris mass = input mass");
        Assert.That(a.Fragments.Length, Is.InRange(2, 20));
        foreach (var f in a.Fragments)
            Assert.That(2 * f.RadiusM, Is.GreaterThanOrEqualTo(AsteroidInteriorGenerator.CutoffDiameterM(input.Options, f.Material) - 1e-6), $"{f.Material} piece of {2 * f.RadiusM:0.#} m");
        Assert.That(a.Debris.TotalMassKg, Is.GreaterThan(0), "the small stuff goes to the cloud");
        Assert.That(a.Debris.Fractions.Sum(f => f.Fraction), Is.EqualTo(1).Within(1e-9));

        var capped = StubInput(42);
        capped.Options.MaxFragments = 5;
        var c = new StubAsteroidFracture().Split(capped);
        Assert.That(c.Fragments.Length, Is.LessThanOrEqualTo(5));
        Assert.That(c.Fragments.Sum(f => f.MassKg) + c.Debris.TotalMassKg, Is.EqualTo(1.5e12).Within(1.5e12 * 1e-9));
    }

    [Test]
    public void AWeakSeam_LowersQStarD()
    {
        var plain = new StubAsteroidFracture().Split(StubInput(7));
        var seamed = new StubAsteroidFracture().Split(StubInput(7, seam: true));
        Assert.That(seamed.QStarEffJKg, Is.EqualTo(0.7 * plain.QStarEffJKg).Within(1e-9));
        Assert.That(plain.QStarEffJKg, Is.EqualTo(250 * 1.5).Within(1e-9), "stony rubble pile");
    }

    [Test]
    public void AStandOffBurst_OnlyCraters_ThroughTheStub()
    {
        var input = StubInput(3);
        input.Impulse = new ImpulseSpec { Kind = ImpulseKind.NuclearStandOff, YieldJ = Megaton, BurstDistanceM = 100, HitX = 600, DirX = -1 };
        var r = new StubAsteroidFracture().Split(input);
        Assert.That(r.Outcome, Is.EqualTo(SplitOutcome.Cratered), "a stand-off burst couples about 1%");
        Assert.That(r.Fragments, Is.Empty);
        Assert.That(r.CoupledEnergyJ / Megaton, Is.LessThan(0.05));
        Assert.That(Math.Abs(r.DeltaVX), Is.GreaterThan(0));
    }

    [Test]
    public void ASplit_SpawnsPiecesOnTheirOwnOrbits_AndACloud_AndConservesMass()
    {
        var rock = Doom(365 * 5);
        if (!rock.TryGetDataBlob<DoomsdayAsteroidDB>(out var doomsdayAsteroidDB)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
        double mass = doomsdayAsteroidDB.MassKg;
        int rootId = rock.Id;

        var applied = DoomAsteroidDamage.Apply(rock, new[] { ContactNuke(rock) });

        Assert.That(applied.ShipDestroyed, Is.True);
        Assert.That(rock.IsValid, Is.False);
        var pieces = Pieces();
        var clouds = Clouds();
        Assert.That(pieces.Count, Is.InRange(2, 20));
        Assert.That(clouds.Count, Is.EqualTo(1));
        double total = pieces.Sum(p => (p.TryGetDataBlob<DoomsdayAsteroidDB>(out var pDoomsdayAsteroidDB) ? pDoomsdayAsteroidDB : throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB))).MassKg) + (clouds[0].TryGetDataBlob<DebrisCloudDB>(out var debrisCloudDB) ? debrisCloudDB : throw new KeyNotFoundException(nameof(DebrisCloudDB))).TotalMassKg;
        Assert.That(total, Is.EqualTo(mass).Within(mass * 1e-6));
        var smas = pieces.Select(p => (p.TryGetDataBlob<OrbitDB>(out var orbitDB) ? orbitDB : throw new KeyNotFoundException(nameof(OrbitDB))).SemiMajorAxis).ToList();
        Assert.That(smas.Distinct().Count(), Is.EqualTo(pieces.Count), "each piece on its own orbit");
        foreach (var p in pieces)
        {
            if (!p.TryGetDataBlob<DoomFragmentDB>(out var piece)) throw new KeyNotFoundException(nameof(DoomFragmentDB));
            Assert.That((piece.RootId, piece.ParentId, piece.Generation), Is.EqualTo((rootId, rootId, 1)));
            Assert.That(p.HasDataBlob<AsteroidInteriorDB>(), Is.True);
            if (!p.TryGetDataBlob<NameDB>(out var nameDB)) throw new KeyNotFoundException(nameof(NameDB));
            Assert.That(nameDB.DefaultName, Does.StartWith("Ellie-"));
        }
    }

    [Test]
    public void ThePiecesAndTheCloud_ReachTheClient_WithTheirChance()
    {
        var rock = Doom(365 * 5);
        var projector = new Pulsar4X.Engine.Api.GameProjector(_game);
        var before = projector.ProjectEntity(rock, -1).GetView<Pulsar4X.Api.DoomBodyView>();
        Assert.That(before, Is.Not.Null);
        Assert.That(before!.IsPiece, Is.False);

        DoomAsteroidDamage.Apply(rock, new[] { ContactNuke(rock) });

        foreach (var p in Pieces())
        {
            var view = projector.ProjectEntity(p, -1).GetView<Pulsar4X.Api.DoomBodyView>();
            Assert.That(view, Is.Not.Null);
            Assert.That(view!.IsPiece, Is.True);
            Assert.That(view.RootId, Is.EqualTo(rock.Id));
            Assert.That(view.Chance, Is.InRange(0.0, 1.0));
            Assert.That(view.ChanceText, Does.Contain("%"));
        }
        var cloud = projector.ProjectEntity(Clouds()[0], -1).GetView<Pulsar4X.Api.DebrisCloudView>();
        Assert.That(cloud, Is.Not.Null);
        Assert.That(cloud!.RadiusAt(cloud.SplitDate + TimeSpan.FromDays(10)), Is.GreaterThan(cloud.RadiusAt(cloud.SplitDate)));
    }

    [Test]
    public void AKineticSlug_BelowQStarD_OnlyDeflects()
    {
        var rock = Doom(365 * 10);
        // 1,000 t at 10 km/s: about 12 kt, far under Q*D,eff × mass (about 90 kt of coupled energy for stony rubble).
        var slug = new KineticHit(ShipFacing.GetFacing(rock, rock.StarSysDateTime).ImpactFrom(new Vector3(1, 0, 0)), 1e6, new Vec3d(-10000, 0, 0), SourceId: "slug");
        DoomAsteroidDamage.Apply(rock, new DamageEvent[] { slug });
        if (!rock.TryGetDataBlob<DoomsdayAsteroidDB>(out var doom)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
        Assert.That(rock.IsValid, Is.True);
        Assert.That(doom.LastHitOutcome, Is.EqualTo("Cratered"));
        Assert.That(doom.State, Is.AnyOf(DoomAsteroidState.Inbound, DoomAsteroidState.Deflected));
        Assert.That(doom.DeflectionDeltaVMs, Is.GreaterThan(0));
        Assert.That(Pieces(), Is.Empty);
    }

    // Phase 5 ------------------------------------------------------------------------------------------------------------------

    [Test]
    public void APieceWithNoKick_FollowsTheRockToEarth()
    {
        // The orbit-from-state-vector round trip, checked against the rock's own two-body orbit: a piece with no kick must still hit.
        var rock = Doom(365 * 10);
        if (!rock.TryGetDataBlob<OrbitDB>(out var orbit)) throw new KeyNotFoundException(nameof(OrbitDB));
        if (!rock.TryGetDataBlob<DoomsdayAsteroidDB>(out var doom)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
        var now = _sys.StarSysDateTime;
        if (!orbit.Parent!.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        var copy = OrbitDB.FromVector(orbit.Parent!, doom.MassKg, massVolumeDB.MassDry,
            OrbitMath.GetPosition(orbit, now), OrbitMath.InstantaneousOrbitalVelocityVector_m(orbit, now), now);
        if (!_earth.TryGetDataBlob<OrbitDB>(out var earthOrbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        var e = DoomTracking.Encounter(copy, earthOrbitDB, now, doom.PredictedImpactDate)!.Value;
        TestContext.Out.WriteLine($"closest approach {e.DistanceM / 1000:N0} km at {e.At:u} (impact {doom.PredictedImpactDate:u}), {e.RelativeSpeedMs:N0} m/s");
        Assert.That(e.DistanceM, Is.LessThan(EarthRadiusM));
        Assert.That(Math.Abs((e.At - doom.PredictedImpactDate).TotalHours), Is.LessThan(1));
    }

    [Test]
    public void AnEarlySplit_SendsMostPiecesWide_ALateSplit_LeavesMostMassHitting()
    {
        var early = Doom(365 * 10);
        DoomAsteroidDamage.Apply(early, new[] { ContactNuke(early) });
        var earlyPieces = Pieces().Select(p => p.TryGetDataBlob<DoomsdayAsteroidDB>(out var doomsdayAsteroidDB) ? doomsdayAsteroidDB : throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB))).ToList();
        double earlyHit = earlyPieces.Where(d => d.State == DoomAsteroidState.Inbound).Sum(d => d.MassKg) / earlyPieces.Sum(d => d.MassKg);
        int earlyMisses = earlyPieces.Count(d => d.State == DoomAsteroidState.Deflected);
        foreach (var p in Pieces())
            p.Destroy();

        var late = Doom(3);
        DoomAsteroidDamage.Apply(late, new[] { ContactNuke(late) });
        var latePieces = Pieces().Select(p => p.TryGetDataBlob<DoomsdayAsteroidDB>(out var doomsdayAsteroidDB2) ? doomsdayAsteroidDB2 : throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB))).ToList();
        double lateHit = latePieces.Where(d => d.State == DoomAsteroidState.Inbound).Sum(d => d.MassKg) / latePieces.Sum(d => d.MassKg);
        TestContext.Out.WriteLine($"early: {earlyMisses} of {earlyPieces.Count} miss, {earlyHit:P0} of the mass hits; late: {lateHit:P0} of the mass hits "
            + $"(misses {string.Join(", ", latePieces.Select(d => (d.BaseMissM / 1000).ToString("N0")))} km)");
        Assert.That(earlyMisses, Is.GreaterThan(earlyPieces.Count / 2), "ten years out, most pieces miss");
        Assert.That(lateHit, Is.GreaterThan(0.8), "three days out, most of the mass still hits");
        Assert.That(latePieces.All(d => Math.Abs((d.PredictedImpactDate - late.StarSysDateTime.AddDays(3)).TotalHours) < 6), Is.True,
            "each piece's own impact date, near the rock's");
    }

    [Test]
    public void TheChanceOfHitting_StartsRough_AndFirmsUpWithTracking()
    {
        var rock = Doom(365 * 2);
        if (!rock.TryGetDataBlob<DoomsdayAsteroidDB>(out var doom)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
        doom.TrackedSince = _sys.StarSysDateTime;
        var first = DoomTracking.ChanceOf(rock, _sys.StarSysDateTime);
        var later = DoomTracking.ChanceOf(rock, _sys.StarSysDateTime.AddDays(200));
        TestContext.Out.WriteLine($"rock: {first.Chance:P2} ({first.Firmness}, σ {first.SigmaM / 1000:N0} km) -> {later.Chance:P2} ({later.Firmness}, σ {later.SigmaM / 1000:N0} km)");
        Assert.That(first.Firmness, Is.EqualTo("rough"));
        Assert.That(first.Chance, Is.LessThan(0.05));
        Assert.That(later.Firmness, Is.EqualTo("firm"));
        Assert.That(later.Chance, Is.GreaterThan(0.95), "it is aimed at Earth: tracking shows it");
        Assert.That(later.SigmaM, Is.LessThan(first.SigmaM));

        // A split resets the tracking: each piece's chance is rough again, then settles on its own orbit's answer.
        DoomAsteroidDamage.Apply(rock, new[] { ContactNuke(rock) });
        foreach (var p in Pieces())
        {
            if (!p.TryGetDataBlob<DoomsdayAsteroidDB>(out var d)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
            var at = DoomTracking.ChanceOf(p, _sys.StarSysDateTime);
            var firm = DoomTracking.ChanceOf(p, _sys.StarSysDateTime.AddDays(365));
            Assert.That(at.SigmaM, Is.GreaterThan(firm.SigmaM));
            Assert.That(firm.Firmness, Is.EqualTo("firm"));
            Assert.That(firm.Chance, d.State == DoomAsteroidState.Inbound ? Is.GreaterThan(0.9) : Is.LessThan(0.1), $"{p.GetDefaultName()} misses by {d.BaseMissM / 1000:N0} km");
        }
    }

    [Test]
    public void AnIronPiece_ReachesTheGround_AtASizeAStonyOneBurstsAt()
    {
        var air = EntryAir.Of(101325, 288, 9.81)!;
        // Pulsar's entry model with the PartMats' strengths: an 80 m iron piece reaches the ground, an 80 m stony one bursts about 5 km up.
        var iron = AtmosphericEntry.Run(air, EntryRock.Of(_game.StartingGameData, "iron", 80, StubAsteroidFracture.IronKgM3), 17000, 45);
        var stone = AtmosphericEntry.Run(air, EntryRock.Of(_game.StartingGameData, "rock", 80, 2865), 17000, 45);
        Assert.That(iron.AirBurst, Is.False, "an 80 m iron piece reaches the ground");
        Assert.That(stone.AirBurst, Is.True, "an 80 m stony piece bursts in the air");
    }

    [Test]
    public void ALateSplit_HitsEarth_PieceByPiece_AndTheCloudPasses()
    {
        var rock = Doom(2);
        DoomAsteroidDamage.Apply(rock, new[] { ContactNuke(rock) });
        var pieces = Pieces();
        int onCourse = pieces.Count(p => (p.TryGetDataBlob<DoomsdayAsteroidDB>(out var doomsdayAsteroidDB) ? doomsdayAsteroidDB : throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB))).State == DoomAsteroidState.Inbound);
        Assume.That(onCourse, Is.GreaterThan(0));
        var impacts = new List<string>();
        var showers = new List<string>();
        _game.Events.Subscribe(Events.EventType.DoomAsteroidImpact, e => impacts.Add(e.Message));
        _game.Events.Subscribe(Events.EventType.DoomMeteorShower, e => showers.Add(e.Message));

        _sys.ManagerSubpulses.ProcessSystem(_sys.StarSysDateTime + TimeSpan.FromDays(3));

        TestContext.Out.WriteLine(string.Join("\n", impacts.Concat(showers)));
        Assert.That(impacts.Count, Is.EqualTo(onCourse), "each piece on course hits on its own date");
        Assert.That(showers.Count, Is.EqualTo(1));
        Assert.That(Clouds(), Is.Empty, "the cloud is gone once it has passed");
        Assert.That(Pieces().Count(p => (p.TryGetDataBlob<DoomsdayAsteroidDB>(out var doomsdayAsteroidDB2) ? doomsdayAsteroidDB2 : throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB))).State == DoomAsteroidState.Impacted), Is.EqualTo(0),
            "a piece that hit is removed an hour later");
    }

    // Phase 6 ------------------------------------------------------------------------------------------------------------------

    [Test]
    public void TheCloud_SpreadsAtItsDispersalSpeed_AndItsShareAndShowerAreCapped()
    {
        var split = _sys.StarSysDateTime;
        var cloud = new DebrisCloudDB { SplitDate = split, DispersalMs = 1, TotalMassKg = 1e11, CaptureRadiusM = 1.1 * EarthRadiusM };
        Assert.That(cloud.RadiusAt(split.AddDays(10)), Is.EqualTo(864_000).Within(1e-6), "radius = v_disp × t");
        // At 1 m/s the cloud's radius passes the capture radius after about 81 days.
        Assert.That(DoomTracking.CloudShare(cloud.RadiusAt(split.AddDays(30)), 0, cloud.CaptureRadiusM), Is.EqualTo(1));
        double r = cloud.RadiusAt(split.AddDays(365));
        Assert.That(DoomTracking.CloudShare(r, 0, cloud.CaptureRadiusM), Is.EqualTo(Math.Pow(cloud.CaptureRadiusM / r, 2)).Within(1e-12));
        Assert.That(DoomTracking.CloudShare(r, r + cloud.CaptureRadiusM + 1, cloud.CaptureRadiusM), Is.EqualTo(0), "the centre passes wide");

        double cap = 0.5 * (Math.PI / 6 * 1000 * 3000) * 17000.0 * 17000.0;
        Assert.That(DebrisCloudProcessor.Shower(1e11, 17000, 10, 3000), Is.EqualTo(cap).Within(cap * 1e-12), "never above one 10 m stony airburst");
        Assert.That(DebrisCloudProcessor.Shower(100, 17000, 10, 3000), Is.EqualTo(0.5 * 100 * 17000.0 * 17000.0).Within(1));
    }

    [Test]
    public void TheCloudsChance_IsItsEarthShare_AndItsShowerNeverPassesTheCap()
    {
        var rock = Doom(30);
        DoomAsteroidDamage.Apply(rock, new[] { ContactNuke(rock) });
        var entity = Clouds().Single();
        if (!entity.TryGetDataBlob<DebrisCloudDB>(out var cloud)) throw new KeyNotFoundException(nameof(DebrisCloudDB));
        var s = AsteroidInteriorGenerator.Settings(_game);
        Assert.That(cloud.EarthShare, Is.EqualTo(DoomTracking.CloudShare(cloud.RadiusAt(cloud.PassageDate), cloud.CentreMissM, cloud.CaptureRadiusM)));
        DebrisCloudProcessor.Pass(entity);
        double cap = 0.5 * (Math.PI / 6 * Math.Pow(s.ShowerCapDiameterM, 3) * s.ShowerCapDensityKgM3) * cloud.ImpactSpeedMs * cloud.ImpactSpeedMs;
        TestContext.Out.WriteLine($"cloud {cloud.TotalMassKg / 1000:N0} t at {cloud.DispersalMs:0.##} m/s, share {cloud.EarthShare:P3}, fell {cloud.FallenMassKg / 1000:N0} t, shower {cloud.ShowerEnergyJ / 4.184e12:N3} kt");
        Assert.That(cloud.ShowerEnergyJ, Is.LessThanOrEqualTo(cap * (1 + 1e-12)));
        Assert.That(cloud.State, Is.EqualTo(DebrisCloudState.Passed));
    }

    // Phase 8 ------------------------------------------------------------------------------------------------------------------

    [Test]
    public void APieceCanSplitAgain_WithinTheGlobalCap()
    {
        var s = AsteroidInteriorGenerator.Settings(_game);
        s.MaxTrackedPieces = 8;
        var rock = Doom(365);
        DoomAsteroidDamage.Apply(rock, new[] { ContactNuke(rock) });
        Assert.That(Pieces().Count, Is.LessThanOrEqualTo(8));
        var largest = Pieces().OrderByDescending(p => (p.TryGetDataBlob<DoomsdayAsteroidDB>(out var doomsdayAsteroidDB) ? doomsdayAsteroidDB : throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB))).MassKg).First();
        int largestId = largest.Id;

        var applied = DoomAsteroidDamage.Apply(largest, new[] { ContactNuke(largest) });

        Assert.That(applied.ShipDestroyed, Is.True, "the piece split too");
        var pieces = Pieces();
        Assert.That(pieces.Count, Is.LessThanOrEqualTo(8), "the global cap holds across re-splits");
        Assert.That(pieces.Any(p => (p.TryGetDataBlob<DoomFragmentDB>(out var doomFragmentDB) ? doomFragmentDB : throw new KeyNotFoundException(nameof(DoomFragmentDB))).Generation == 2 && (p.TryGetDataBlob<DoomFragmentDB>(out var pDoomFragmentDB) ? pDoomFragmentDB : throw new KeyNotFoundException(nameof(DoomFragmentDB))).ParentId == largestId), Is.True);
        Assert.That(pieces.All(p => (p.TryGetDataBlob<DoomFragmentDB>(out var doomFragmentDB2) ? doomFragmentDB2 : throw new KeyNotFoundException(nameof(DoomFragmentDB))).RootId == rock.Id), Is.True);
        Assert.That(Clouds().Count, Is.EqualTo(2), "a cloud per split");
    }

    [Test]
    public void APieceThatMissed_IsRemovedAfterItsTime()
    {
        var s = AsteroidInteriorGenerator.Settings(_game);
        s.MissedPieceRemovalYears = 1 / 365.25;
        var rock = Doom(60);
        DoomAsteroidDamage.Apply(rock, new[] { ContactNuke(rock) });
        var missing = Pieces().Where(p => (p.TryGetDataBlob<DoomsdayAsteroidDB>(out var doomsdayAsteroidDB) ? doomsdayAsteroidDB : throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB))).State == DoomAsteroidState.Deflected).ToList();
        Assume.That(missing, Is.Not.Empty, "two months out some pieces miss");
        var last = missing.Max(p => (p.TryGetDataBlob<DoomFragmentDB>(out var doomFragmentDB) ? doomFragmentDB : throw new KeyNotFoundException(nameof(DoomFragmentDB))).RemoveAfter);
        Assert.That(missing.All(p => (p.TryGetDataBlob<DoomFragmentDB>(out var doomFragmentDB2) ? doomFragmentDB2 : throw new KeyNotFoundException(nameof(DoomFragmentDB))).RemoveAfter
            == (p.TryGetDataBlob<DoomsdayAsteroidDB>(out var doomsdayAsteroidDB2) ? doomsdayAsteroidDB2 : throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB))).PredictedImpactDate.AddDays(1)), Is.True, "removed the set time after the closest approach");

        _sys.ManagerSubpulses.ProcessSystem(last + TimeSpan.FromHours(2));

        Assert.That(missing.All(p => !p.IsValid), Is.True);
    }
}
