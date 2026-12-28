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
        RetiredRoster.AddTo(_data);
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
            Assert.That(one.Rows.Count, Is.EqualTo(15), "front, hull-down, side, rear and roof at three speeds");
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
                    var row = table.Row((GroundAspect)random.Next(4), (GroundExposure)random.Next(2), random.NextDouble(), rules);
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

    [Test]
    public void ShotsComeFromASpreadOfAngles_RoundEachAspect_SoSomeFromAheadMeetTheSide()
    {
        var rules = _data.GroundCombatRules[CoreIds.GroundCombatRules];
        foreach (string id in new[] { "tank", "rifle-soldier" })
        {
            var target = GroundSceneBuilder.Build(_data.GroundDesigns[id], _data);
            var (ahead, up) = target.IsPerson ? (new Vec3d(0, 0, 1), new Vec3d(1, 0, 0)) : (new Vec3d(1, 0, 0), new Vec3d(0, 0, 1));
            foreach (var (aspect, middle) in new[] { (GroundAspect.Front, 0.0), (GroundAspect.Side, 90), (GroundAspect.Rear, 180) })
            {
                var from = GroundAim.Lines(target, aspect, GroundExposure.Open, rules, 200, level: false).Select(l => l.From).ToList();
                double Deg(double cos) => Math.Acos(Math.Clamp(cos, -1, 1)) * 180 / Math.PI;
                var elevations = from.Select(f => 90 - Deg(f.Dot(up))).ToList();
                var bearings = from.Select(f => Deg((f - up * f.Dot(up)).Normalized().Dot(ahead))).ToList(); // 0..180, left and right alike
                Assert.That(elevations, Is.All.InRange(-rules.ShotElevationSpreadDeg - 1e-6, rules.ShotElevationSpreadDeg + 1e-6));
                Assert.That(elevations.Average(), Is.EqualTo(0).Within(0.5));
                Assert.That(bearings.Select(b => Math.Abs(b - middle)), Is.All.LessThanOrEqualTo(rules.ShotBearingSpreadDeg + 1e-6));
                Assert.That(bearings.Average(b => Math.Abs(b - middle)), Is.EqualTo(rules.ShotBearingSpreadDeg / 2).Within(2), "evenly spread");
            }
        }

        NeedsGroundTargets(DamageSim3D);
        double Disables() => Table("anti-tank-gun", "tank", DamageSim3D).Row(GroundAspect.Front, GroundExposure.Open, 1, rules).ShareWithAny(Disabled);
        double spread = Disables();
        rules.ShotBearingSpreadDeg = rules.ShotElevationSpreadDeg = 0;
        double square = Disables();
        TestContext.Out.WriteLine($"75 mm against a tank from ahead: {square:P1} disabled by square shots, {spread:P1} by spread ones");
        Assert.That(square, Is.Zero, "the thick front stops them all");
        Assert.That(spread, Is.InRange(0.02, 0.2), "a few come slantwise through the side");
    }

    /// <summary>Shots at the roof come steeply down from all round, over the whole outline seen from above.</summary>
    [Test]
    public void ShotsAtTheRoof_ComeDownFromAllRound()
    {
        var rules = _data.GroundCombatRules[CoreIds.GroundCombatRules];
        foreach (string id in new[] { "tank", "rifle-soldier" })
        {
            var target = GroundSceneBuilder.Build(_data.GroundDesigns[id], _data);
            var up = target.IsPerson ? new Vec3d(1, 0, 0) : new Vec3d(0, 0, 1);
            var from = GroundAim.Lines(target, GroundAspect.Roof, GroundExposure.Open, rules, 200, level: false).Select(l => l.From).ToList();
            Assert.That(from.Select(f => Math.Acos(Math.Clamp(f.Dot(up), -1, 1)) * 180 / Math.PI), Is.All.InRange(0, rules.ShotBearingSpreadDeg + 1e-6));
            var middle = from.Aggregate(Vec3d.Zero, (sum, f) => sum + f) * (1.0 / from.Count);
            Assert.That((middle - up * middle.Dot(up)).Length, Is.LessThan(0.05), "from no side more than from another");
        }
    }

    /// <summary>The flat Simple engine has no roof to hit, so the rules' multiplier stands for it.</summary>
    [Test]
    public void OnSimple_ARoofHitIsASideHit_WithTheRulesMultiplier_AndAnOldTableGivesItsSide()
    {
        var rules = _data.GroundCombatRules[CoreIds.GroundCombatRules];
        double Loss(DuelTable t, GroundAspect aspect) => t.Row(aspect, GroundExposure.Open, 1, rules).ShareWithAny(Disabled);
        var doubled = Table("anti-tank-gun", "troop-carrier", SimpleDamageEngine.EngineId);
        rules.SimpleRoofMultiplier = 0.01;
        var hardly = Table("anti-tank-gun", "troop-carrier", SimpleDamageEngine.EngineId);
        Print(doubled);
        Assert.That(hardly.Key, Is.Not.EqualTo(doubled.Key));
        Assert.That(Loss(doubled, GroundAspect.Roof), Is.GreaterThanOrEqualTo(Loss(doubled, GroundAspect.Side)).And.GreaterThan(0));
        Assert.That(Loss(hardly, GroundAspect.Roof), Is.LessThan(Loss(doubled, GroundAspect.Roof)));
        Assert.That(Loss(hardly, GroundAspect.Side), Is.EqualTo(Loss(doubled, GroundAspect.Side)).Within(0.15), "the side does not change");

        var old = doubled with { Rows = doubled.Rows.Where(r => r.Aspect != GroundAspect.Roof).ToList() };
        Assert.That(old.Row(GroundAspect.Roof, GroundExposure.HullDown, 1, rules), Is.SameAs(old.Row(GroundAspect.Side, GroundExposure.Open, 1, rules)));
    }

    /// <summary>A tank's roof is thin: the gun that its front stops goes through from above.</summary>
    [Test]
    public void OnDamageSim3D_ATanksRoofIsWeakerThanItsFront()
    {
        NeedsGroundTargets(DamageSim3D);
        var rules = _data.GroundCombatRules[CoreIds.GroundCombatRules];
        var table = Table("anti-tank-gun", "tank", DamageSim3D);
        Print(table);
        Assert.That(table.Coarse, Is.False);
        double Loss(GroundAspect aspect) => table.Row(aspect, GroundExposure.Open, 1, rules).ShareWithAny(Disabled);
        Assert.That(Loss(GroundAspect.Roof), Is.GreaterThan(2 * Loss(GroundAspect.Front)));
    }

    /// <summary>
    /// Behind canvas or a truck's sheet a rifle bullet does its own 2.8 hit points and a little, not one more for each splinter
    /// (plugin 0.10.0 did up to 15). Ground units only: a ship's splinters still do at least 1 each.
    /// </summary>
    [Test]
    public void ARifleBulletThroughThinSheet_DoesNotDoADozenSplintersWorthOfDamage()
    {
        NeedsGroundTargets(DamageSim3D);
        if (new Version(_registry.Engines.Single(i => i.Id == DamageSim3D).Version) < new Version(0, 10, 1))
            Assert.Ignore("Plugin 0.10.0 gives every splinter at least 1 hit point.");
        var round = _data.GroundRounds["round-rifle"];
        foreach (var (design, part) in new[] { ("anti-tank-gun", "gun-wheel"), ("supply-truck", "truck-axle") })
        {
            var scene = GroundSceneBuilder.Build(_data.GroundDesigns[design], _data).Scene;
            scene = scene with { Materials = scene.Materials.Append(DamageMaterials.FromShape(new Ships.Shapes.MaterialTable(_data).PartMatProfile(round.Material))).ToList() };
            var at = scene.Geometry3D!.Modules.First(m => m.SlotId == part + ".1").CenterM;
            var shots = Enumerable.Range(0, 50).Select(i => (DamageEvent)new KineticHit(
                new ImpactGeometry(null, new Vec3d(at.X - 0.2 + 0.008 * i, 20, at.Z), new Vec3d(0, -1, 0)), round.MassKg, new Vec3d(0, -round.MuzzleSpeedMs, 0),
                round.Material, round.CalibreMm / 2000, round.UniqueID)).ToList();
            var sampler = (IDamageSampler)_registry.Create(DamageSim3D, DamageEngineContext.Default);
            var lost = sampler.Sample(scene, shots, 1, default).Shots.SelectMany(s => s.Components).Where(c => c.SlotId.StartsWith(part))
                .Select(c => (1 - c.NewHealth) * _data.GroundComponents[part].HitPoints).ToList();
            TestContext.Out.WriteLine($"{part}: mean {lost.Average():0.00}, most {lost.Max():0.00} hit points");
            Assert.That(lost.Count, Is.GreaterThanOrEqualTo(50), "every bullet reached it");
            Assert.That(lost.Max(), Is.LessThan(6));
        }
    }

    /// <summary>
    /// Armour on one area helps there: limb plates save arms and legs, chest plates lives. An engine that cannot keep it there is not
    /// given it, and the table says so.
    /// </summary>
    [Test]
    public void ArmourOnAnArea_SavesWhatIsBehindIt()
    {
        DuelTable Fired(string id, string engineId, params string[] worn)
        {
            _data.GroundDesigns[id] = new GroundDesignBlueprint { UniqueID = id, Species = "species-human", Components = worn.Concat(new[] { "uniform", "rifle", "rifle-magazines" }).ToList() };
            return Table("rifle-soldier", id, engineId);
        }
        _registry.Register(new StubEngine(DamageCaps.Kinetic | DamageCaps.GroundTargets));
        var coarse = Fired("in-chest-plates", "stub", "chest-plates");
        Assert.That(coarse.Coarse, Is.True);
        Assert.That(coarse.Note, Does.Contain("one area of the body"));
        Assert.That(Table("rifle-soldier", "rifle-soldier", "stub").Note, Does.Contain("no good"), "a uniform is on all of the body, and is sent to it");

        NeedsGroundTargets(DamageSim3D);
        if (!_registry.Engines.Single(i => i.Id == DamageSim3D).Has(DamageCaps.ArmorStretches))
            Assert.Ignore("The DamageSim3D package here is older than 0.11.0 and has no ArmorStretches.");
        var bare = Fired("in-uniform", DamageSim3D);
        var chest = Fired("in-chest-plates", DamageSim3D, "chest-plates");
        var limbs = Fired("in-limb-plates", DamageSim3D, "limb-plates");
        var rifle = Fired("in-rifle-plates", DamageSim3D, "rifle-plates");
        double Front(DuelTable t, GroundCondition any) => t.Rows.First(r => r.Aspect == GroundAspect.Front && r.Exposure == GroundExposure.Open).ShareWithAny(any);
        foreach (var t in new[] { bare, chest, limbs, rifle })
        {
            Assert.That(t.Note, Is.Null);
            TestContext.Out.WriteLine($"{t.DefenderId}: from ahead out {Front(t, GroundCondition.Out):P0}, cannot walk {Front(t, GroundCondition.MobilityOut):P0}, hurt {Front(t, GroundCondition.CrewHurt):P0}");
        }
        Assert.That(Front(chest, GroundCondition.Out), Is.LessThan(Front(bare, GroundCondition.Out) / 2));
        Assert.That(Front(chest, GroundCondition.MobilityOut), Is.EqualTo(Front(bare, GroundCondition.MobilityOut)).Within(0.05), "nothing on the legs");
        Assert.That(Front(bare, GroundCondition.MobilityOut), Is.GreaterThan(0.1));
        Assert.That(Front(limbs, GroundCondition.MobilityOut), Is.LessThan(Front(bare, GroundCondition.MobilityOut)));
        Assert.That(Front(rifle, GroundCondition.MobilityOut), Is.EqualTo(Front(chest, GroundCondition.MobilityOut)).Within(0.05), "these plates end at the ribs too");
        Assert.That(Front(rifle, GroundCondition.Out), Is.LessThan(Front(bare, GroundCondition.Out) / 2));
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
