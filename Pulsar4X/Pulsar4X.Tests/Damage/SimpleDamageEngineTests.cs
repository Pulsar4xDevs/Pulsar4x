using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Tests.Damage;

/// <summary>The simple engine: the shared conformance checks (inherited) and its own formula.</summary>
[TestFixture]
public class SimpleDamageEngineTests : DamageEngineConformanceTestsBase
{
    protected override IDamageEngineFactory CreateFactory() => new SimpleDamageEngineFactory();

    static IDamageEngine Engine(int threads = 1, Dictionary<string, string>? options = null)
        => new SimpleDamageEngineFactory().Create(new DamageEngineContext(options ?? new Dictionary<string, string>(), threads));

    /// <summary>The test scene with its armour plates at <paramref name="thicknessM"/> (0 removes them).</summary>
    static ShipScene WithArmor(double thicknessM)
    {
        var scene = TestScene();
        var slice = scene.Slices[0];
        var blocks = slice.Blocks.Where(b => b.Contents != BlockContents.Armor || thicknessM > 0)
            .Select(b => b.Contents == BlockContents.Armor ? b with { ThicknessM = thicknessM } : b).ToList();
        return scene with { Slices = new[] { slice with { Blocks = blocks } } };
    }

    /// <summary>A 1 kg slug carrying <paramref name="energyJ"/> into the bow.</summary>
    static KineticHit Slug(double energyJ) => new(FromFore, 1, new Vec3d(-Math.Sqrt(2 * energyJ), 0, 0));

    static float Health(DamageResult result, string slot, float unchanged = 1f)
        => result.Components.FirstOrDefault(c => c.SlotId == slot)?.NewHealth ?? unchanged;

    [Test]
    public void Info_IsTheAgreedSimpleEngine()
    {
        var info = Engine().Info;
        Assert.That(info.Id, Is.EqualTo("simple"));
        Assert.That(info.Caps, Is.EqualTo(DamageCaps.Kinetic | DamageCaps.Beam | DamageCaps.Blast | DamageCaps.PriorHealth
                                          | DamageCaps.Deterministic | DamageCaps.ThreadSafe));
        Assert.That(info.Cost, Is.EqualTo(DamageCost.Instant));
    }

    [Test]
    public void OneThreadAndManyThreads_GiveTheSameResult()
    {
        var events = new List<DamageEvent>();
        for (int i = 0; i < 24; i++)
        {
            events.Add(new KineticHit(new ImpactGeometry(null, new Vec3d(100, -1.5 + i * 0.125, 0), new Vec3d(-1, 0, 0)), 0.05, new Vec3d(-8000, 0, 0)));
            events.Add(new BeamHit(new ImpactGeometry(null, new Vec3d(-4 + i * 0.3, 100, 0), new Vec3d(0, -1, 0)), 2e6, 1, 700, 0.02));
            events.Add(new BlastHit(FromPort, 5e8, 5 + i));
        }
        var one = Run(Engine(threads: 1), events, seed: 99);
        var many = Run(Engine(threads: 8), events, seed: 99);
        Assert.That(one.Components, Is.Not.Empty);
        Assert.That(many.Components, Is.EqualTo(one.Components));
    }

    [Test]
    public void Armor_SoaksPartOfAHit_AndEnoughArmorSoaksAll()
    {
        var hit = new[] { new KineticHit(FromFore, 0.01, new Vec3d(-3000, 0, 0)) }; // 45 kJ
        float bare = Health(Run(Engine(), hit, scene: WithArmor(0)), "nose");
        float plated = Health(Run(Engine(), hit, scene: WithArmor(0.05)), "nose");
        float thick = Health(Run(Engine(), hit, scene: WithArmor(1)), "nose");

        Assert.That(bare, Is.LessThan(1f), "an unarmoured nose is damaged");
        Assert.That(plated, Is.GreaterThan(bare), "armour takes part of the hit");
        Assert.That(plated, Is.LessThan(1f), "5 cm does not stop all of it");
        Assert.That(thick, Is.EqualTo(1f), "a metre of steel stops it");
    }

    [Test]
    public void ReflectiveArmor_TurnsAwayPartOfABeam()
    {
        var beam = new[] { new BeamHit(FromPort, 2e7, 1, 700, 0.02) };
        var scene = WithArmor(0.001);
        var dull = scene with { Materials = scene.Materials.Select(m => m.Key == "steel" ? m with { Reflectivity = 0 } : m).ToList() };
        float shiny = Health(Run(Engine(), beam, scene: scene), "middle");
        float matte = Health(Run(Engine(), beam, scene: dull), "middle");
        Assert.That(matte, Is.LessThan(shiny));
    }

    [Test]
    public void KineticEnergy_IsHalfMVSquared_SpentOnThePartsAlongTheLine()
    {
        // 30% of the nose's wreck energy (500 kg × 1e5 J/kg) with no armour: the nose loses 0.3 and nothing behind it is touched.
        var result = Run(Engine(), new[] { Slug(0.3 * 500 * SimpleDamageEngine.DefaultWreckEnergyJPerKg) }, scene: WithArmor(0));
        Assert.That(Health(result, "nose"), Is.EqualTo(0.7f).Within(1e-4));
        Assert.That(Health(result, "middle"), Is.EqualTo(1f));

        // 1.5 noses' worth: the nose goes and the rest reaches the middle (1000 kg, both its blocks, one slot).
        result = Run(Engine(), new[] { Slug(1.5 * 500 * SimpleDamageEngine.DefaultWreckEnergyJPerKg) }, scene: WithArmor(0));
        Assert.That(result.Components.Single(c => c.SlotId == "nose").Destroyed, Is.True);
        Assert.That(Health(result, "middle"), Is.EqualTo(0.75f).Within(1e-4));
    }

    [Test]
    public void PriorHealth_TheSameHitTakesTheSameShareFromWhereTheSlotStood()
    {
        var engine = Engine();
        var hit = new[] { Slug(0.3 * 500 * SimpleDamageEngine.DefaultWreckEnergyJPerKg) };
        var prior = HealthState(engine, new Dictionary<string, float> { ["nose"] = 0.5f, ["middle"] = 1f, ["tail"] = 1f });
        var result = Run(engine, hit, prior: prior, scene: WithArmor(0));
        var nose = result.Components.Single(c => c.SlotId == "nose");
        Assert.That(nose.PriorHealth, Is.EqualTo(0.5f));
        Assert.That(nose.NewHealth, Is.EqualTo(0.2f).Within(1e-4));
    }

    [Test]
    public void WreckEnergyOption_ChangesHowMuchAHitDoes()
    {
        var hit = new[] { Slug(0.1 * 500 * SimpleDamageEngine.DefaultWreckEnergyJPerKg) };
        float normal = Health(Run(Engine(), hit, scene: WithArmor(0)), "nose");
        float fragile = Health(Run(Engine(options: new() { [SimpleDamageEngine.WreckEnergyOption] = "5e4" }), hit, scene: WithArmor(0)), "nose");
        Assert.That(normal, Is.EqualTo(0.9f).Within(1e-4));
        Assert.That(fragile, Is.EqualTo(0.8f).Within(1e-4));
    }

    [Test]
    public void Blast_ReachesEveryPart_AndFadesWithStandoff()
    {
        var near = Run(Engine(), new[] { new BlastHit(FromPort, 1e10, 5) }, scene: WithArmor(0));
        var far = Run(Engine(), new[] { new BlastHit(FromPort, 1e10, 50) }, scene: WithArmor(0));
        Assert.That(near.Components.Select(c => c.SlotId), Is.EquivalentTo(new[] { "nose", "middle", "tail" }));
        foreach (var slot in new[] { "nose", "middle", "tail" })
            Assert.That(Health(far, slot), Is.GreaterThan(Health(near, slot)), slot);
    }

    [Test]
    public void ALineThatMissesTheHull_IsAimedAtTheCentre()
    {
        var wide = new KineticHit(new ImpactGeometry(null, new Vec3d(100, 50, 0), new Vec3d(-1, 0, 0)), 1, new Vec3d(-20000, 0, 0));
        var result = Run(Engine(), new[] { wide });
        Assert.That(result.Components, Is.Not.Empty);
    }

    [Test]
    public void AForeignScene_IsRejected()
    {
        Assert.Throws<ArgumentException>(() => Engine().Resolve(new ForeignScene(), new DamageBatch("s", 1, Array.Empty<DamageEvent>(), DateTime.MinValue), DamageBudget.Unlimited));
    }

    sealed class ForeignScene : IDamageScene
    {
        public string SceneHash => "x";
        public void Dispose() { }
    }
}
