using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.GroundCombat;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>
/// The duel tables' acceptance tests, B1 to B4 of the ground combat plan. The DamageSim3D ones need a plugin with
/// <see cref="DamageCaps.GroundTargets"/> (0.10.0 or later); with an older package in lib/DamageSim3D they are ignored and say so.
/// </summary>
[TestFixture]
public class DuelTableTests
{
    const string DamageSim3D = DamageEngineRegistry.DamageSim3DEngineId;
    const GroundCondition Disabled = GroundCondition.WeaponOut | GroundCondition.MobilityOut | GroundCondition.Out | GroundCondition.Catastrophic;

    ModDataStore _data = null!;
    DamageEngineRegistry _registry = null!;

    [SetUp]
    public void Basemod()
    {
        _data = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", _data);
        _registry = new DamageEngineRegistry();
        DamageEnginePluginLoader.Shared.RegisterInto(_registry);
    }

    void NeedsGroundTargets(string engineId)
    {
        if (engineId == DamageSim3D && !(_registry.TryGet(engineId, out var factory) && factory.Info.Has(DamageCaps.GroundTargets)))
            Assert.Ignore("The DamageSim3D package here has no GroundTargets. Build with -p:DamageSim3DPath=<plugin 0.10.0 or later>, or update lib/DamageSim3D.");
    }

    DuelTableSampler Sampler(string engineId, int threads = 1) => new(_data, _registry, engineId, DamageEngineContext.Default with { ThreadCount = threads });

    DuelTable Table(string attacker, string defender, string engineId, int threads = 1)
        => new DuelTables().Get(_data.GroundDesigns[attacker], _data.GroundDesigns[defender], _data, Sampler(engineId, threads))!;

    static void Print(DuelTable t)
    {
        TestContext.Out.WriteLine($"{t.RoundId} against {t.DefenderId}, {t.EngineId}{(t.Coarse ? " (coarse)" : "")} {t.Note}");
        foreach (var r in t.Rows)
            TestContext.Out.WriteLine(FormattableString.Invariant($"  {r.Aspect,-5} {r.Exposure,-8} {r.ImpactSpeedMs,4:0} m/s {r.Shots,3} shots: ")
                + string.Join(", ", r.Counts.Select((n, value) => (n, value)).Where(x => x.n > 0).Select(x => $"{x.n} {(GroundCondition)x.value}")));
    }

    [Test]
    public void B1_TheSameKey_GivesTheSameTable_ByteForByte_OnAnyThreadCount([Values(DamageSim3D, SimpleDamageEngine.EngineId)] string engineId)
    {
        NeedsGroundTargets(engineId);
        foreach (string defender in new[] { "tank", "rifle-soldier-armoured" })
        {
            var one = Table("anti-tank-gun", defender, engineId);
            Assert.That(one.Rows.Count, Is.EqualTo(12), "front, hull-down, side and rear at three speeds");
            foreach (int threads in new[] { 1, 2, 4 })
                Assert.That(Table("anti-tank-gun", defender, engineId, threads).ToBytes(), Is.EqualTo(one.ToBytes()), $"{defender}, {threads} threads");
        }
    }

    [Test]
    public void B2_AnAntiTankGun_IsTwiceAsGoodFromTheSide_AndARifleNeverDisablesATankFromTheFront()
    {
        NeedsGroundTargets(DamageSim3D);
        var gun = Table("anti-tank-gun", "tank", DamageSim3D);
        var rifle = Table("rifle-soldier", "tank", DamageSim3D);
        Print(gun);
        Print(rifle);
        var rules = _data.GroundCombatRules[CoreIds.GroundCombatRules];
        double front = gun.Row(GroundAspect.Front, GroundExposure.Open, 1, rules).ShareWithAny(Disabled);
        double side = gun.Row(GroundAspect.Side, GroundExposure.Open, 1, rules).ShareWithAny(Disabled);
        Assert.That(side, Is.GreaterThan(0));
        Assert.That(side, Is.GreaterThanOrEqualTo(2 * front));
        Assert.That(rifle.Rows.Where(r => r.Aspect == GroundAspect.Front).Select(r => r.ShareWithAny(Disabled)), Is.All.Zero);
    }

    [Test]
    public void B3_ChangingAnArmourMaterialsData_ChangesTheTable([Values(DamageSim3D, SimpleDamageEngine.EngineId)] string engineId)
    {
        NeedsGroundTargets(engineId);
        var tables = new DuelTables();
        DuelTable Get() => tables.Get(_data.GroundDesigns["anti-tank-gun"], _data.GroundDesigns["tank"], _data, Sampler(engineId))!;
        var before = Get();
        Assert.That(Get(), Is.SameAs(before), "made once");

        var steel = _data.ParticleMaterials["armour-steel"];
        var (tensile, yield, hardness) = (steel.TensileStrength, steel.YieldStrength, steel.HardnessBrinell);
        (steel.TensileStrength, steel.YieldStrength, steel.HardnessBrinell) = (tensile / 4, yield / 4, hardness / 4);
        var weaker = Get();
        Assert.That(tables.Count, Is.EqualTo(2));
        Assert.That(weaker.Key, Is.Not.EqualTo(before.Key));
        double Disables(DuelTable t) => t.Rows.Average(r => r.ShareWithAny(Disabled));
        Assert.That(Disables(weaker), Is.GreaterThan(Disables(before)), "weaker armour, more tanks lost");

        (steel.TensileStrength, steel.YieldStrength, steel.HardnessBrinell) = (tensile, yield, hardness);
        Assert.That(Get(), Is.SameAs(before), "the old data finds the old table");
    }

    [Test]
    public void B4_WithSimpleSelected_TablesAreMarkedCoarse_AndABattleFinishes()
    {
        var tables = new DuelTables();
        var sampler = Sampler(SimpleDamageEngine.EngineId);
        var forces = new (string Design, int Count)[] { ("rifle-soldier", 10), ("rifle-soldier-armoured", 10), ("tank", 3), ("anti-tank-gun", 2), ("supply-truck", 2) };
        var sides = new[] { 0, 1 }.Select(_ => forces.SelectMany(f => Enumerable.Repeat(f.Design, f.Count)).Select(d => (Design: d, Condition: GroundCondition.NoEffect)).ToArray()).ToArray();
        var rules = _data.GroundCombatRules[CoreIds.GroundCombatRules];
        var random = new Pcg32Random(1);

        int Left(int side) => sides[side].Count(m => (m.Condition & GroundCondition.Out) == 0);
        int start = Left(0), beats = 0;
        while (Left(0) > start * 0.6 && Left(1) > start * 0.6 && ++beats < 2000)
            for (int side = 0; side < 2; side++)
                foreach (var shooter in sides[side].ToList())
                {
                    if ((shooter.Condition & (GroundCondition.Out | GroundCondition.WeaponOut)) != 0 || random.NextDouble() > 0.1)
                        continue;
                    int target = random.Next(start);
                    var (design, condition) = sides[1 - side][target];
                    var table = tables.Get(_data.GroundDesigns[shooter.Design], _data.GroundDesigns[design], _data, sampler);
                    if (table == null || (condition & GroundCondition.Out) != 0)
                        continue; // a truck has no gun
                    Assert.That(table.Coarse, Is.True);
                    var row = table.Row((GroundAspect)random.Next(3), (GroundExposure)random.Next(2), random.NextDouble(), rules);
                    sides[1 - side][target].Condition = GroundConditions.Add(condition, row.Draw(random.NextDouble()));
                }
        TestContext.Out.WriteLine($"{beats} beats, {Left(0)} and {Left(1)} of {start} left, {tables.Count} tables");
        Assert.That(beats, Is.InRange(1, 1999), "one side broke");
    }

    /// <summary>Every round against every piece: the selected engine takes them all, and armour does its job.</summary>
    [Test]
    public void DamageSim3D_TakesAllFivePieces()
    {
        NeedsGroundTargets(DamageSim3D);
        var tables = (from attacker in new[] { "rifle-soldier", "anti-tank-gun" }
                      from defender in _data.GroundDesigns.Keys
                      select (attacker, defender)).ToDictionary(x => x, x => Table(x.attacker, x.defender, DamageSim3D));
        foreach (var table in tables.Values)
        {
            Print(table);
            Assert.That(table.Coarse, Is.False);
            Assert.That(table.Note, Is.Null);
        }
        double Out(string defender) => tables[("rifle-soldier", defender)].Rows.First(r => r.Aspect == GroundAspect.Front).ShareWithAny(GroundCondition.Out);
        Assert.That(Out("rifle-soldier"), Is.GreaterThan(0.1));
        Assert.That(Out("rifle-soldier-armoured"), Is.LessThan(Out("rifle-soldier") / 2), "the plates");
        foreach (string vehicle in new[] { "tank", "anti-tank-gun", "supply-truck" })
            Assert.That(tables[("rifle-soldier", vehicle)].Rows.Select(r => r.ShareWithAny(GroundCondition.WeaponOut | GroundCondition.MobilityOut | GroundCondition.Catastrophic)),
                Is.All.Zero, $"one rifle bullet breaks nothing big on a {vehicle}");
        Assert.That(tables[("anti-tank-gun", "supply-truck")].Rows.Any(r => r.ShareWithAny(GroundCondition.Catastrophic) > 0), Is.True, "its load goes off");
    }

    /// <summary>An engine from before contract 1.9.0 is never sent a person; one that fails on the scene gives way to Simple. Both say so.</summary>
    [Test]
    public void AnEngineWithoutGroundTargets_OrOneThatFails_GivesWayToSimple_AndTheTableSaysWhy()
    {
        foreach (var (caps, why) in new[] { (DamageCaps.Kinetic, "does not take ground targets"), (DamageCaps.Kinetic | DamageCaps.GroundTargets, "no good") })
        {
            _registry.Register(new StubEngine(caps));
            var table = Table("rifle-soldier", "rifle-soldier", "stub");
            Assert.That(table.Coarse, Is.True);
            Assert.That(table.EngineId, Is.EqualTo(SimpleDamageEngine.EngineId));
            Assert.That(table.Note, Does.Contain(why));
        }
    }

    /// <summary>Fails every hit; without <see cref="DamageCaps.GroundTargets"/> it must not be given any.</summary>
    sealed class StubEngine(DamageCaps caps) : IDamageEngine, IDamageEngineFactory
    {
        public DamageEngineInfo Info { get; } = new("stub", "1", "Stub", caps, DamageCost.Instant);
        public IDamageEngine Create(DamageEngineContext context) => this;
        public IDamageScene PrepareScene(ShipScene scene, ShipDamageState? prior)
            => Info.Has(DamageCaps.GroundTargets) ? new Prepared() : throw new InvalidOperationException("sent a ground target");
        public DamageResult Resolve(IDamageScene scene, DamageBatch batch, DamageBudget budget) => DamageResult.Empty("stub", DamageStatus.Failed, "no good");
        public ShipDamageState? CaptureState(IDamageScene scene) => null;

        sealed class Prepared : IDamageScene
        {
            public string SceneHash => "";
            public void Dispose() { }
        }
    }

    [Test]
    public void ACellWhereTheFirstShotsDoNothing_StopsEarly_AndTheOthersFireAll()
    {
        var rules = _data.GroundCombatRules[CoreIds.GroundCombatRules];
        foreach (var table in new[] { Table("rifle-soldier", "tank", SimpleDamageEngine.EngineId), Table("anti-tank-gun", "rifle-soldier", SimpleDamageEngine.EngineId) })
            foreach (var row in table.Rows)
            {
                Assert.That(row.Counts.Sum(), Is.EqualTo(row.Shots));
                Assert.That(row.Shots, Is.EqualTo(row.Counts[0] == row.Shots ? rules.EarlyStopShots : rules.ShotsPerCell).Or.EqualTo(rules.ShotsPerCell));
            }
        Assert.That(Table("rifle-soldier", "tank", SimpleDamageEngine.EngineId).Rows.All(r => r.Shots == rules.EarlyStopShots), Is.True, "a rifle does nothing to a tank");
    }
}
