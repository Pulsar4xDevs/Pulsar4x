using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Tests.Damage;

/// <summary>
/// Checks every damage engine must pass, written against the abstractions only. An engine's test fixture derives
/// from this and supplies its factory.
/// </summary>
public abstract class DamageEngineConformanceTestsBase
{
    protected abstract IDamageEngineFactory CreateFactory();

    protected virtual DamageEngineContext CreateContext() => DamageEngineContext.Default;

    protected IDamageEngine CreateEngine() => CreateFactory().Create(CreateContext());

    /// <summary>A 10 m × 4 m ship: steel plates around a nose part, a middle part split into two blocks, and a tail part.</summary>
    protected static ShipScene TestScene()
    {
        var steel = new MaterialProfile("steel", 7900, 500, 16.3, 1673, 215e6, 505e6, 201, 0.6);
        var parts = new MaterialProfile("parts", 2000, 700, 50, 1200, 200e6, 300e6, 100, 0.3);
        const double t = 0.01;
        var blocks = new List<SceneBlock>
        {
            new("nose", BlockShape.Rectangle, new Rect2d(2, -1, 2, 2), "parts", BondKind.Bolted, BlockContents.Electronics, 500),
            new("middle", BlockShape.Rectangle, new Rect2d(-1, 0, 2, 1), "parts", BondKind.Bolted, BlockContents.Machinery, 300),
            new("middle", BlockShape.Rectangle, new Rect2d(-1, -1, 2, 1), "parts", BondKind.Bolted, BlockContents.Machinery, 700),
            new("tail", BlockShape.CircleShell, new Rect2d(-4, -1, 2, 2), "parts", BondKind.Welded, BlockContents.Fuel, 400, 0.05, 1),
            new("plate.fore", BlockShape.Rectangle, new Rect2d(5 - t, -2, t, 4), "steel", BondKind.Welded, BlockContents.Armor, 50, t),
            new("plate.aft", BlockShape.Rectangle, new Rect2d(-5, -2, t, 4), "steel", BondKind.Welded, BlockContents.Armor, 50, t),
            new("plate.port", BlockShape.Rectangle, new Rect2d(-5, 2 - t, 10, t), "steel", BondKind.Welded, BlockContents.Armor, 120, t),
            new("plate.starboard", BlockShape.Rectangle, new Rect2d(-5, -2, 10, t), "steel", BondKind.Welded, BlockContents.Armor, 120, t),
        };
        var outline = new[] { new Vec2d(5, 2), new Vec2d(-5, 2), new Vec2d(-5, -2), new Vec2d(5, -2) };
        var slice = new SceneSlice("plan", 10, 4, 2, outline, blocks);
        return new ShipScene("test-design", 1, "test-hash-1", new[] { steel, parts }, new[] { slice }, 0.25)
        {
            MaterialLibrary = Library,
        };
    }

    /// <summary>
    /// What Pulsar sends as <see cref="ShipScene.MaterialLibrary"/>, cut down to Pulsar's default material (stainless steel) and
    /// nitrogen (blast products), with the numbers of basemod's particleMaterials.json.
    /// </summary>
    protected static IReadOnlyList<MaterialProfile> Library { get; } = new[]
    {
        new MaterialProfile("stainless-steel", 8000, 500, 16.3, 1673, 2.15e8, 5.05e8, 201, 0.85)
        {
            YoungsModulusPa = 1.93e11, FractureStrain = 0.4, CompressiveStrengthPa = 2.15e8, BoilingPointK = 3134,
            LatentHeatFusionJKg = 270000, LatentHeatVaporisationJKg = 6.09e6, SoundSpeedMs = 5790, HugoniotC0Ms = 4570,
            HugoniotS = 1.49, Emissivity = 0.35, MolarMassKgMol = 0.0557, LiquidDensityKgM3 = 6900,
            LiquidHeatCapacityJKgK = 800, LiquidConductivityWmK = 30, LiquidSoundSpeedMs = 3800,
            VapourHeatCapacityJKgK = 224,
        },
        new MaterialProfile("nitrogen", 808, 2040, 0.14, 63.15, 0, 0, 0, 5e-5)
        {
            BoilingPointK = 77.36, LatentHeatFusionJKg = 25700, LatentHeatVaporisationJKg = 199000, SoundSpeedMs = 850,
            Emissivity = 0.1, MolarMassKgMol = 0.028014, LiquidDensityKgM3 = 808, LiquidHeatCapacityJKgK = 2040,
            LiquidConductivityWmK = 0.14, LiquidSoundSpeedMs = 850, VapourHeatCapacityJKgK = 743,
        },
    };

    /// <summary>A hit on the bow, travelling aft (-X).</summary>
    protected static ImpactGeometry FromFore => new("plan", new Vec3d(100, 0.1, 0), new Vec3d(-1, 0, 0));

    /// <summary>A hit on the port side, travelling to starboard (-Y), through the middle part.</summary>
    protected static ImpactGeometry FromPort => new("plan", new Vec3d(-0.5, 100, 0), new Vec3d(0, -1, 0));

    /// <summary>One hit of each kind the engine supports, all heavy enough to do damage.</summary>
    protected List<DamageEvent> SupportedHits(IDamageEngine engine, double scale = 1)
    {
        var hits = new List<DamageEvent>();
        if (engine.Info.Has(DamageCaps.Kinetic))
            hits.Add(new KineticHit(FromFore, 1.0 * scale, new Vec3d(-20000, 0, 0)));
        if (engine.Info.Has(DamageCaps.Beam))
            hits.Add(new BeamHit(FromPort, 5e8 * scale, 1, 700, 0.05));
        if (engine.Info.Has(DamageCaps.Blast))
            hits.Add(new BlastHit(FromPort, 1e10 * scale, 2));
        return hits;
    }

    protected DamageResult Run(IDamageEngine engine, IReadOnlyList<DamageEvent> events, ulong seed = 42, ShipDamageState? prior = null, ShipScene? scene = null)
    {
        using var prepared = engine.PrepareScene(scene ?? TestScene(), prior);
        return engine.Resolve(prepared, new DamageBatch("ship-1", seed, events, new DateTime(2050, 1, 1)), DamageBudget.Unlimited);
    }

    protected static ShipDamageState HealthState(IDamageEngine engine, Dictionary<string, float> health)
        => new(engine.Info.Id, engine.Info.Version, "test-hash-1", engine.Info.Id, health, null, 0);

    [Test]
    public void Info_IsConsistentBetweenFactoryAndEngine()
    {
        var factory = CreateFactory();
        var engine = factory.Create(CreateContext());
        Assert.That(engine.Info, Is.EqualTo(factory.Info));
        Assert.That(engine.Info.Id, Is.Not.Empty);
        Assert.That(engine.Info.Version, Is.Not.Empty);
        Assert.That(engine.Info.Caps & (DamageCaps.Kinetic | DamageCaps.Beam | DamageCaps.Blast), Is.Not.EqualTo(DamageCaps.None),
            "an engine resolves at least one kind of hit");
    }

    [Test]
    public void EmptyBatch_ChangesNothing()
    {
        var engine = CreateEngine();
        var result = Run(engine, Array.Empty<DamageEvent>());
        Assert.That(result.Status, Is.EqualTo(DamageStatus.Completed));
        Assert.That(result.Components.Where(c => c.NewHealth != c.PriorHealth || c.Destroyed), Is.Empty);
    }

    [Test]
    public void SupportedHits_DoDamage_AndHealthStaysInZeroToOne()
    {
        var engine = CreateEngine();
        var result = Run(engine, SupportedHits(engine, scale: 1000));
        Assert.That(result.Status, Is.EqualTo(DamageStatus.Completed).Or.EqualTo(DamageStatus.Partial));
        Assert.That(result.Components, Is.Not.Empty, "heavy hits damage something");
        foreach (var c in result.Components)
        {
            Assert.That(c.NewHealth, Is.InRange(0f, 1f), c.SlotId);
            Assert.That(c.PriorHealth, Is.InRange(0f, 1f), c.SlotId);
            Assert.That(c.NewHealth, Is.LessThanOrEqualTo(c.PriorHealth), $"{c.SlotId} does not heal");
            if (c.Destroyed)
                Assert.That(c.NewHealth, Is.EqualTo(0f), $"{c.SlotId} destroyed means health 0");
        }
    }

    [Test]
    public void ResultsName_OnlySlotsInTheScene()
    {
        var engine = CreateEngine();
        var known = TestScene().Slices.SelectMany(s => s.Blocks).Select(b => b.SlotId).ToHashSet();
        var result = Run(engine, SupportedHits(engine, scale: 1000));
        Assert.That(result.Components.Select(c => c.SlotId), Is.SubsetOf(known));
        Assert.That(result.Components.Select(c => c.SlotId), Is.Unique, "one entry per slot, blocks sharing a slot combine");
    }

    [Test]
    public void SameSeed_SameResult_WhenDeterministic()
    {
        var engine = CreateEngine();
        if (!engine.Info.Has(DamageCaps.Deterministic))
            Assert.Ignore("engine is not deterministic");
        var a = Run(engine, SupportedHits(engine), seed: 7);
        var b = Run(CreateEngine(), SupportedHits(engine), seed: 7);
        Assert.That(b.Components, Is.EqualTo(a.Components));
    }

    [Test]
    public void PriorHealth_IsTheStartingPoint_WhenSupported()
    {
        var engine = CreateEngine();
        if (!engine.Info.Has(DamageCaps.PriorHealth))
            Assert.Ignore("engine does not take prior health");
        var prior = HealthState(engine, new Dictionary<string, float> { ["nose"] = 0.3f, ["middle"] = 0.6f, ["tail"] = 1f });
        var result = Run(engine, SupportedHits(engine), prior: prior);
        foreach (var c in result.Components)
        {
            Assert.That(c.PriorHealth, Is.EqualTo(prior.HealthBySlot[c.SlotId]), c.SlotId);
            Assert.That(c.NewHealth, Is.LessThanOrEqualTo(c.PriorHealth), c.SlotId);
        }
    }

    [Test]
    public void DestroyedSlotsInPrior_StayDestroyed()
    {
        var engine = CreateEngine();
        if (!engine.Info.Has(DamageCaps.PriorHealth))
            Assert.Ignore("engine does not take prior health");
        var prior = HealthState(engine, new Dictionary<string, float> { ["nose"] = 0f });
        var result = Run(engine, SupportedHits(engine), prior: prior);
        Assert.That(result.Components.Where(c => c.SlotId == "nose" && c.NewHealth > 0), Is.Empty);
    }

    [Test]
    public void UnknownSlotIds_InPriorState_AreIgnored()
    {
        var engine = CreateEngine();
        var prior = HealthState(engine, new Dictionary<string, float> { ["no-such-slot"] = 0.5f, ["nose"] = 1f });
        DamageResult result = null!;
        Assert.DoesNotThrow(() => result = Run(engine, SupportedHits(engine), prior: prior));
        Assert.That(result.Components.Select(c => c.SlotId), Has.No.Member("no-such-slot"));
    }

    [Test]
    public void OptionalOutputs_AreEmpty_WithoutTheirCaps()
    {
        var engine = CreateEngine();
        var result = Run(engine, SupportedHits(engine, scale: 1000));
        if (!engine.Info.Has(DamageCaps.Breaches))
            Assert.That(result.Breaches, Is.Empty);
        if (!engine.Info.Has(DamageCaps.Debris))
            Assert.That(result.Debris, Is.Empty);
        if (!engine.Info.Has(DamageCaps.Impulse))
            Assert.That(result.Impulse, Is.Null);
        if (!engine.Info.Has(DamageCaps.EnergyAudit))
            Assert.That(result.Energy, Is.Null);
        if (!engine.Info.Has(DamageCaps.Replay))
            Assert.That(result.Replay, Is.Null);
        if (!engine.Info.Has(DamageCaps.Overlays))
            Assert.That(result.Overlays, Is.Null.Or.Empty);
        if (!engine.Info.Has(DamageCaps.StateBlob))
        {
            using var prepared = engine.PrepareScene(TestScene(), null);
            Assert.That(engine.CaptureState(prepared)?.EngineBlob, Is.Null);
        }
    }

    [Test]
    public void ResolveAsync_GivesTheSameAsResolve_WhenDeterministic()
    {
        var engine = CreateEngine();
        if (!engine.Info.Has(DamageCaps.Deterministic))
            Assert.Ignore("engine is not deterministic");
        var sync = Run(engine, SupportedHits(engine), seed: 3);
        using var prepared = engine.PrepareScene(TestScene(), null);
        var batch = new DamageBatch("ship-1", 3, SupportedHits(engine), new DateTime(2050, 1, 1));
        var async = engine.ResolveAsync(prepared, batch, DamageBudget.Unlimited).GetAwaiter().GetResult();
        Assert.That(async.Components, Is.EqualTo(sync.Components));
    }

    [Test]
    public void SceneHash_IsCarriedIntoThePreparedScene()
    {
        var engine = CreateEngine();
        using var prepared = engine.PrepareScene(TestScene(), null);
        Assert.That(prepared.SceneHash, Is.EqualTo("test-hash-1"));
    }

    [Test]
    public void ArmorPlatesInPrior_AreTheirOwnStartingPoint()
    {
        var engine = CreateEngine();
        if (!engine.Info.Has(DamageCaps.PriorHealth))
            Assert.Ignore("engine does not take prior health");
        var plates = new Dictionary<string, float> { ["plate.fore"] = 0.5f, ["plate.aft"] = 0.5f, ["plate.port"] = 0.5f, ["plate.starboard"] = 0.5f };
        var prior = HealthState(engine, new Dictionary<string, float>(plates) { ["nose"] = 1f, ["middle"] = 1f, ["tail"] = 1f });
        var result = Run(engine, SupportedHits(engine, scale: 10), prior: prior);
        foreach (var c in result.Components)
        {
            Assert.That(prior.HealthBySlot.ContainsKey(c.SlotId), Is.True, c.SlotId + " is in the prior state");
            Assert.That(c.PriorHealth, Is.EqualTo(prior.HealthBySlot[c.SlotId]), c.SlotId);
            Assert.That(c.NewHealth, Is.LessThanOrEqualTo(c.PriorHealth), c.SlotId);
        }
    }

    [Test]
    public void ArmorPlates_AreNotReported_WhenThePriorStateDoesNotNameThem()
    {
        var engine = CreateEngine();
        if (!engine.Info.Has(DamageCaps.PriorHealth))
            Assert.Ignore("engine does not take prior health");
        var prior = HealthState(engine, new Dictionary<string, float> { ["nose"] = 1f, ["middle"] = 1f, ["tail"] = 1f });
        var result = Run(engine, SupportedHits(engine, scale: 10), prior: prior);
        Assert.That(result.Components.Select(c => c.SlotId), Has.None.StartsWith("plate."));
    }
}
