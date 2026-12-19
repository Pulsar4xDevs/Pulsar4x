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
                                          | DamageCaps.Deterministic | DamageCaps.ThreadSafe | DamageCaps.Replay));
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
        // 30% of the nose's wreck energy (500 kg × the kinetic wreck energy) with no armour: the nose loses 0.3 and nothing behind it is touched.
        var result = Run(Engine(), new[] { Slug(0.3 * 500 * SimpleDamageEngine.DefaultKineticWreckEnergyJPerKg) }, scene: WithArmor(0));
        Assert.That(Health(result, "nose"), Is.EqualTo(0.7f).Within(1e-4));
        Assert.That(Health(result, "middle"), Is.EqualTo(1f));

        // 1.5 noses' worth: the nose goes and the rest reaches the middle (1000 kg, both its blocks, one slot).
        result = Run(Engine(), new[] { Slug(1.5 * 500 * SimpleDamageEngine.DefaultKineticWreckEnergyJPerKg) }, scene: WithArmor(0));
        Assert.That(result.Components.Single(c => c.SlotId == "nose").Destroyed, Is.True);
        Assert.That(Health(result, "middle"), Is.EqualTo(0.75f).Within(1e-4));
    }

    [Test]
    public void PriorHealth_TheSameHitTakesTheSameShareFromWhereTheSlotStood()
    {
        var engine = Engine();
        var hit = new[] { Slug(0.3 * 500 * SimpleDamageEngine.DefaultKineticWreckEnergyJPerKg) };
        var prior = HealthState(engine, new Dictionary<string, float> { ["nose"] = 0.5f, ["middle"] = 1f, ["tail"] = 1f });
        var result = Run(engine, hit, prior: prior, scene: WithArmor(0));
        var nose = result.Components.Single(c => c.SlotId == "nose");
        Assert.That(nose.PriorHealth, Is.EqualTo(0.5f));
        Assert.That(nose.NewHealth, Is.EqualTo(0.2f).Within(1e-4));
    }

    [Test]
    public void WreckEnergyOption_ChangesHowMuchAHitDoes()
    {
        var hit = new[] { Slug(0.1 * 500 * SimpleDamageEngine.DefaultKineticWreckEnergyJPerKg) };
        float normal = Health(Run(Engine(), hit, scene: WithArmor(0)), "nose");
        float fragile = Health(Run(Engine(options: new() { [SimpleDamageEngine.WreckEnergyOption] = "5.5e6" }), hit, scene: WithArmor(0)), "nose"); // half the kinetic default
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

    static DamageResult RunReplay(IReadOnlyList<DamageEvent> events, ShipScene scene, ReplayDetail detail = ReplayDetail.Full, int maxFrames = 0)
    {
        var engine = Engine();
        using var prepared = engine.PrepareScene(scene, null);
        return engine.Resolve(prepared, new DamageBatch("ship-1", 42, events, new DateTime(2050, 1, 1)),
            new DamageBudget(Replay: new ReplayBudget(detail, maxFrames)));
    }

    [Test]
    public void Replay_APathHit_DrawsTheArmourThenEachPartItReached_AlongItsLine()
    {
        var hit = new[] { Slug(1.5 * 500 * SimpleDamageEngine.DefaultKineticWreckEnergyJPerKg) };
        var scene = WithArmor(0.01);
        var result = RunReplay(hit, scene);
        Assert.That(result.Components, Is.EqualTo(Run(Engine(), hit, scene: scene).Components), "recording does not change the outcome");
        Assert.That(Run(Engine(), hit, scene: scene).Replay, Is.Null, "no replay unless the budget asks");

        var frame = result.Replay!.Frames.Single();
        Assert.That(frame.TimeS, Is.EqualTo(0));
        var rays = frame.Rays!;
        Assert.That(rays, Has.Count.EqualTo(3), "fore plate, nose, middle");
        // The slug comes in along y = 0.1 from the bow: fore plate at x 4.99..5, nose at 2..4, middle at -1..1.
        Assert.That(rays[0].OriginM.X, Is.EqualTo(5).Within(1e-9));
        Assert.That(rays[0].EndM.X, Is.EqualTo(4.99).Within(1e-9));
        Assert.That(rays[1].OriginM.X, Is.EqualTo(4).Within(1e-9));
        Assert.That(rays[1].EndM.X, Is.EqualTo(2).Within(1e-9));
        Assert.That(rays[2].OriginM.X, Is.EqualTo(1).Within(1e-9));
        Assert.That(rays[2].EndM.X, Is.EqualTo(-1).Within(1e-9));
        Assert.That(rays.All(r => Math.Abs(r.OriginM.Y - 0.1) < 1e-9 && Math.Abs(r.EndM.Y - 0.1) < 1e-9 && r.OriginM.Z == 0), Is.True);
        Assert.That(rays[0].EnergyJ, Is.EqualTo(hit[0].IncomingEnergyJ).Within(1e-6));
        Assert.That(rays[1].EnergyJ, Is.LessThan(rays[0].EnergyJ), "the plate soaked some");
        Assert.That(rays[2].EnergyJ, Is.EqualTo(rays[1].EnergyJ - 500 * SimpleDamageEngine.DefaultKineticWreckEnergyJPerKg).Within(1e-3), "the nose took its whole wreck energy");

        Assert.That(frame.HealthBySlot.Keys, Is.EquivalentTo(new[] { "nose", "middle" }));
        Assert.That(frame.HealthBySlot["nose"], Is.EqualTo(0f));
        Assert.That(result.Replay.Moments, Is.EqualTo(new[] { new ReplayMoment(0, "destroyed", "nose") }));
    }

    [Test]
    public void Replay_HasAFramePerHit_ABlastRaysToEveryPart_AndHonoursTheBudget()
    {
        var events = new DamageEvent[]
        {
            Slug(0.1 * 500 * SimpleDamageEngine.DefaultKineticWreckEnergyJPerKg),
            new BlastHit(FromPort, 1e10, 5),
            new BeamHit(FromPort, 5e8, 1, 700, 0.05),
        };
        var scene = WithArmor(0);
        var full = RunReplay(events, scene).Replay!;
        Assert.That(full.Frames.Select(f => f.TimeS), Is.EqualTo(new[] { 0, SimpleDamageEngine.ReplayStepS, 2 * SimpleDamageEngine.ReplayStepS }));
        var blast = full.Frames[1].Rays!;
        Assert.That(blast, Has.Count.EqualTo(3), "one ray to each part");
        Assert.That(blast.Select(r => r.OriginM).Distinct().Count(), Is.EqualTo(1), "all from the burst");
        Assert.That(blast[0].OriginM.Y, Is.EqualTo(1 + 5).Within(1e-9), "5 m out from where the line meets the middle part (no armour)");
        Assert.That(full.Keyframes, Is.Empty);
        Assert.That(full.Tracks, Is.Empty);

        Assert.That(RunReplay(events, scene, maxFrames: 2).Replay!.Frames, Has.Count.EqualTo(2));
        var moments = RunReplay(events, scene, ReplayDetail.Moments).Replay!;
        Assert.That(moments.Frames, Is.Empty);
        Assert.That(moments.Moments, Is.EqualTo(full.Moments));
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

    // ---- armour plate health (persistent breaches) ----

    /// <summary>The prior state with the given plate health and every component whole.</summary>
    static ShipDamageState PriorWithPlates(IDamageEngine engine, Dictionary<string, float> plates)
    {
        var health = new Dictionary<string, float> { ["nose"] = 1f, ["middle"] = 1f, ["tail"] = 1f };
        foreach (var (id, h) in plates)
            health[id] = h;
        return HealthState(engine, health);
    }

    static readonly Dictionary<string, float> WholePlates = new()
        { ["plate.fore"] = 1f, ["plate.aft"] = 1f, ["plate.port"] = 1f, ["plate.starboard"] = 1f };

    /// <summary>A 100 kg slug carrying 1e7 J: spends 3 MJ on the bow plate (a through hole in 7% of it) and 7 MJ past it.</summary>
    static KineticHit BigSlug() => new(FromFore, 100, new Vec3d(-Math.Sqrt(2 * 1e7 / 100.0), 0, 0));

    [Test]
    public void ArmorHit_ReportsTheDamagedPlate_WhenThePriorStateNamesIt()
    {
        var engine = Engine();
        var result = Run(engine, new[] { BigSlug() }, prior: PriorWithPlates(engine, WholePlates));
        var plate = result.Components.Single(c => c.SlotId == "plate.fore");
        Assert.That(plate.PriorHealth, Is.EqualTo(1f));
        Assert.That(plate.NewHealth, Is.InRange(0.9f, 0.95f), "the hit takes the plate's share of the area it punched");
        Assert.That(result.Components.Where(c => c.SlotId.StartsWith("plate.") && c.SlotId != "plate.fore"), Is.Empty);
    }

    [Test]
    public void ArmorHit_IsNotReported_WhenThePriorStateLeavesThePlatesOut()
    {
        var engine = Engine();
        var result = Run(engine, new[] { BigSlug() }, prior: PriorWithPlates(engine, new()));
        Assert.That(result.Components.Select(c => c.SlotId), Has.None.StartsWith("plate."));
    }

    [Test]
    public void BreachedPlate_StopsNothing_AndAHalfPlateStopsHalf()
    {
        var engine = Engine();
        float Nose(float plate) => Health(Run(engine, new[] { BigSlug() }, prior: PriorWithPlates(engine, new(WholePlates) { ["plate.fore"] = plate })), "nose");
        float whole = Nose(1f), half = Nose(0.5f), hole = Nose(0f);
        Assert.That(hole, Is.LessThan(half));
        Assert.That(half, Is.LessThan(whole), "a damaged plate lets more through");
        float bare = Health(Run(engine, new[] { BigSlug() }, scene: WithArmor(0)), "nose");
        Assert.That(hole, Is.EqualTo(bare).Within(1e-5f), "an open hole is as good as no armour");
    }

    [Test]
    public void SecondHit_StartingFromTheFirstsPlateHealth_WidensTheBreach()
    {
        var engine = Engine();
        var first = Run(engine, new[] { BigSlug() }, prior: PriorWithPlates(engine, WholePlates));
        float afterFirst = first.Components.Single(c => c.SlotId == "plate.fore").NewHealth;
        var second = Run(engine, new[] { BigSlug() }, prior: PriorWithPlates(engine, new(WholePlates) { ["plate.fore"] = afterFirst }));
        var plate = second.Components.Single(c => c.SlotId == "plate.fore");
        Assert.That(plate.PriorHealth, Is.EqualTo(afterFirst));
        Assert.That(plate.NewHealth, Is.LessThan(afterFirst));
    }

    [Test]
    public void WholePlates_AbsorbingLittle_StayWholeWhenTheHitIsTiny()
    {
        var engine = Engine();
        var result = Run(engine, new[] { Slug(1) }, prior: PriorWithPlates(engine, WholePlates));
        Assert.That(result.Components.Where(c => c.SlotId == "plate.fore").All(c => c.NewHealth > 0.999f));
    }

    // ---- APHE (KineticHit.InternalBurst) and HESH (contact BlastHit) ----

    /// <summary><see cref="Slug"/> carrying a 50 MJ filler on a 0.5 ms fuze that breaks into a hundred 10 g fragments.</summary>
    static KineticHit Penetrator(double energyJ) => Slug(energyJ) with { InternalBurst = new InternalBurstSpec(5e7, 0.0005, 100, 0.01, 1500) };

    [Test]
    public void InternalBurst_APenetratorThatGetsIn_BurstsInside_AndReachesPartsOffItsLine()
    {
        double tenthOfTheNose = 0.1 * 500 * SimpleDamageEngine.DefaultKineticWreckEnergyJPerKg;
        var scene = WithArmor(0.01);
        var plain = Run(Engine(), new[] { Slug(tenthOfTheNose) }, scene: scene);
        var aphe = Run(Engine(), new[] { Penetrator(tenthOfTheNose) }, scene: scene);

        Assert.That(Health(plain, "middle"), Is.EqualTo(1f), "the penetrator alone stops in the nose");
        Assert.That(Health(aphe, "middle"), Is.LessThan(1f), "the burst spreads inside");
        Assert.That(Health(aphe, "tail"), Is.LessThan(1f));
        Assert.That(Health(aphe, "nose"), Is.LessThan(Health(plain, "nose")));
        Assert.That(Run(Engine(threads: 4), new[] { Penetrator(tenthOfTheNose) }, scene: scene).Components, Is.EqualTo(aphe.Components), "deterministic");
    }

    [Test]
    public void InternalBurst_StoppedByTheArmour_GoesOffOnTheHull_AndSparesTheInside()
    {
        var hit = new[] { Penetrator(1e6) }; // a metre of steel soaks ~6 MJ of it, a centimetre ~60 kJ
        var engine = Engine();
        var stopped = Run(engine, hit, scene: WithArmor(1), prior: PriorWithPlates(engine, WholePlates));
        var inside = Run(engine, hit, scene: WithArmor(0.01));

        foreach (var slot in new[] { "nose", "middle", "tail" })
            Assert.That(Health(stopped, slot), Is.EqualTo(1f), slot);
        Assert.That(Health(inside, "middle"), Is.LessThan(1f));

        var plainOnThePlate = Run(engine, new[] { Slug(1e6) }, scene: WithArmor(1), prior: PriorWithPlates(engine, WholePlates));
        Assert.That(Health(stopped, "plate.fore"), Is.LessThan(Health(plainOnThePlate, "plate.fore")), "the filler goes off on the plate");
    }

    [Test]
    public void ContactBlast_ThrowsSpallPastArmourThatStopsItsGas()
    {
        var scene = WithArmor(2);
        var gas = Run(Engine(), new[] { new BlastHit(FromPort, 1e9, 0) }, scene: scene);
        var squash = Run(Engine(), new[] { new BlastHit(FromPort, 1e9, 0) { IsContact = true, PadRadiusM = 0.2 } }, scene: scene);

        Assert.That(Health(gas, "middle"), Is.EqualTo(1f), "two metres of steel stop the gas");
        Assert.That(Health(squash, "middle"), Is.LessThan(1f), "the spall comes off the inside of the plate");
        Assert.That(new BlastHit(FromPort, 1e9, 0) { IsContact = true }.RequiredCap, Is.EqualTo(DamageCaps.Blast));
    }
}
