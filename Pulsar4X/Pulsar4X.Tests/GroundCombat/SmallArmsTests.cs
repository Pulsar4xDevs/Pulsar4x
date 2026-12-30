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

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>
/// What soldiers carry: sights and bipods, ball against armour-piercing, small bores with large rounds, and buckshot. On the tables of both
/// engines; the DamageSim3D ones are ignored when the package in lib/DamageSim3D takes no ground targets.
/// </summary>
[TestFixture(SimpleDamageEngine.EngineId)]
[TestFixture(DamageEngineRegistry.DamageSim3DEngineId)]
public class SmallArmsTests(string engineId)
{
    const string Slugthrower = "chemical-slugthrower";
    const int IronSights = 0, RedDot = 1, Scope = 2, Ballistic = 3, NoSupport = 0, Bipod = 1, Tripod = 2;

    ClashTestField _field = null!;
    DuelTableSampler _sampler = null!;

    /// <summary>
    /// A clear difference between the shares of hits that put a soldier out. Simple shoots at a cut through the torso, where most hits find
    /// something vital. DamageSim3D shoots at the whole body, and there even a 20 mm shot puts out only a quarter.
    /// </summary>
    double ClearlyMore => engineId == SimpleDamageEngine.EngineId ? 0.3 : 0.1;

    [SetUp]
    public void Basemod()
    {
        _field = new ClashTestField(coarse: engineId == SimpleDamageEngine.EngineId);
        if (_field.EngineId != engineId)
            Assert.Ignore("The DamageSim3D package here has no GroundTargets. Build with -p:DamageSim3DPath=<plugin 0.10.0 or later>, or update lib/DamageSim3D.");
        _sampler = _field.Runner.Sampler;
        WearArmourAllOver();
    }

    /// <summary>
    /// These tests ask what a round does to a plate, and most hits on a body from ahead are not on its chest. So here a helmet is on all of
    /// the head and neck, and plates and vest are on all of the front, the back and the sides, down to the feet.
    /// </summary>
    void WearArmourAllOver()
    {
        var zones = new Dictionary<string, HullZone[]>
        {
            ["head"] = new[] { HullZone.Bow }, ["chest"] = new[] { HullZone.Dorsal, HullZone.Ventral }, ["arms"] = new[] { HullZone.Broadside },
        };
        foreach (string id in new[] { "helmet", "rifle-plates", "heavy-plates", "fragment-vest" })
        {
            var layers = _field.Data.GroundComponents[id].Layers;
            layers.RemoveAll(l => l.Area == "belly");
            foreach (var layer in layers)
                (layer.Zones, layer.Area) = (zones[layer.Area].ToList(), "");
        }
    }

    GroundKitDesigner.Kit Make(string preset, params (string Id, double Value)[] changes)
    {
        var template = _field.Data.GroundKitTemplates[Slugthrower];
        var values = new Dictionary<string, double>(template.Presets.Single(p => p.Name == preset).Values);
        foreach (var (id, value) in changes)
            values[id] = value;
        return GroundKitDesigner.Make(template, new GroundKitSpec(preset, Slugthrower, values), "test", 1);
    }

    static GroundRoundBlueprint Round(GroundKitDesigner.Kit kit, string id) => kit.Rounds.Single(r => r.UniqueID == "test-" + id);

    double HitChance(GroundKitDesigner.Kit kit, double range, bool moved = false)
        => ClashState.HitChance(_field.Rules.SpotAreaM2 * _field.Rules.StillPersonExposure, kit.Part, kit.Rounds[0], range, true, moved, _field.Rules);

    /// <summary>Of the hits on a stock design: those that put it out, and those that do any harm.</summary>
    /// <param name="speed">Share of its muzzle speed that the round has left.</param>
    (double Out, double Any) Hits(GroundRoundBlueprint round, string design, double speed = 1, GroundAspect aspect = GroundAspect.Front)
    {
        var row = _sampler.Build(round, GroundSceneBuilder.Build(_field.Data.GroundDesigns[design], _field.Data)).Row(aspect, GroundExposure.Open, speed, _field.Data.GroundCombatRules[CoreIds.GroundCombatRules]);
        var hits = (row.ShareWithAny(GroundCondition.Out), 1 - (double)row.Counts[0] / row.Shots);
        TestContext.Out.WriteLine($"{round.Name}, {round.MassKg * 1000:0.0} g at {round.MuzzleSpeedMs:0} m/s, on {design} ({aspect}): {hits.Item1:P0} out, {hits.Item2:P0} harmed");
        return hits;
    }

    /// <summary>Ten soldiers with a weapon, as a group of the game data.</summary>
    void Arm(string group, GroundKitDesigner.Kit kit)
    {
        var data = _field.Data;
        foreach (var round in kit.Rounds)
            data.GroundRounds[round.UniqueID] = round;
        foreach (var part in kit.Ammunition.Prepend(kit.Part))
            data.GroundComponents[part.UniqueID] = part;
        data.GroundDesigns[group] = GroundDesigner.Draft(new GroundDesignSpec(group, "species-human", new[] { "uniform", kit.Part.UniqueID }, 10), data, group, 1);
        Assert.That(GroundDesigner.Problem(data.GroundDesigns[group], 10, data), Is.Null);
        data.GroundGroups[group] = new GroundGroupBlueprint { UniqueID = group, Name = group, Members = { [group] = 10 } };
        _field.Renew();
    }

    /// <summary>What the ten fire at a rifle section without rounds in the open, over many clashes.</summary>
    (int Rounds, int Hits, int Out) Shoot(string group, double range)
    {
        var data = _field.Data;
        var terrain = _field.Terrain(1);
        Array.Clear(terrain.Cover);
        Array.Clear(terrain.ObstacleM);
        Array.Clear(terrain.HeightM);
        var shooters = GroupState.Fresh(1, data.GroundGroups[group], 1, new Vec2d(2500, 2000), 0, 0, _field.Runner);
        var targets = GroupState.Fresh(101, data.GroundGroups["rifle-section"], 1, new Vec2d(2500 + range, 2000), 180, 0, _field.Runner);
        targets = targets with { Ammo = targets.Ammo.ToDictionary(a => a.Key, _ => 0) };
        var reports = Enumerable.Range(1, 30).Select(seed => _field.Runner.Run(new ClashSetup((ulong)seed, 0, terrain, 1.225, new Vec2d(2500, 2000), new[]
        {
            new ClashSide("Red", ClashPlan.Hold, new Vec2d(0, 2000), new[] { shooters }),
            new ClashSide("Blue", ClashPlan.Hold, new Vec2d(6000, 2000), new[] { targets }),
        }))).ToList();
        foreach (var report in reports)
            Assert.That(report.Events.OfType<GroupFired>().Sum(f => f.Hits), Is.EqualTo(report.Events.OfType<MemberHit>().Count()), "each hit is in the log");
        var fired = reports.SelectMany(r => r.Events).OfType<GroupFired>().ToList();
        var sum = (fired.Sum(f => f.Rounds), fired.Sum(f => f.Hits), reports.Sum(r => ClashTestField.Out(r.Sides[1])));
        TestContext.Out.WriteLine($"{group} at {range:0} m: {sum}");
        return sum;
    }

    [Test]
    public void WithoutOpticsOrSupport_AWeaponIsAsItWas()
    {
        var rifle = Make("Infantry rifle");
        Assert.That((rifle.Part.TemplateValues["Optics"], rifle.Part.TemplateValues["Support"]), Is.EqualTo(((double)IronSights, (double)NoSupport)));
        Assert.That(rifle.Part.SpreadMrad, Is.EqualTo((14 + 0.7 * 3) * Math.Max(0.85, Math.Pow(50 / 85.0, 0.3))).Within(1e-9));
        Assert.That((rifle.Part.MovingSpreadMrad, rifle.Part.PlaceErrorShare, rifle.Part.ExtraGoods.Values.Sum()), Is.EqualTo((0.0, 1.0, 0.0)));
        Assert.That(HitChance(rifle, 400, moved: true), Is.EqualTo(HitChance(rifle, 400)));
        double spread = rifle.Part.SpreadMrad / 1000 * 400, area = _field.Rules.SpotAreaM2 * _field.Rules.StillPersonExposure;
        Assert.That(HitChance(rifle, 400), Is.EqualTo(1 - Math.Exp(-area / (2 * Math.PI * (spread * spread + Math.Pow(_field.Rules.PersonPlaceErrorLeastM, 2))))).Within(1e-12), "plain sights");
        // As a stock gun, and one of a save from before.
        Assert.That(_field.Data.GroundComponents["rifle"], Has.Property("MovingSpreadMrad").Zero.And.Property("PlaceErrorShare").EqualTo(1).And.Property("ExtraGoods").Empty);
    }

    [Test]
    public void Optics_TightenTheSpread_AndHitMoreFarOff_ForWeightAndPrecisionParts()
    {
        var kits = new[] { IronSights, RedDot, Scope, Ballistic }.Select(optics => Make("Sniper rifle", ("Optics", optics), ("Support", NoSupport))).ToList();
        foreach (var kit in kits)
            TestContext.Out.WriteLine($"{kit.Part.MassKg} kg, {kit.Part.SpreadMrad:0.0} mrad ({kit.Part.MovingSpreadMrad:0.0} on the move), hits a still soldier: {string.Join(", ", new[] { 100, 300, 600, 1000 }.Select(m => $"{HitChance(kit, m):P2} at {m} m"))}");
        Assert.That(kits.Select(k => k.Part.SpreadMrad), Is.Ordered.Descending);
        Assert.That(kits.Select(k => k.Part.MassKg), Is.Ordered.Ascending);
        foreach (double range in new[] { 100, 300, 600, 1000 })
            Assert.That(kits.Select(k => HitChance(k, range)), Is.Ordered.Ascending);
        Assert.That(HitChance(kits[Ballistic], 1000), Is.GreaterThan(5 * HitChance(kits[IronSights], 1000)));
        Assert.That(HitChance(kits[RedDot], 300), Is.LessThan(1.5 * HitChance(kits[IronSights], 300)));

        // On the move only the red dot is of use.
        double still = HitChance(kits[IronSights], 300);
        Assert.That(kits.Select(k => HitChance(k, 300, moved: true)), Is.EqualTo(new[] { still, HitChance(kits[RedDot], 300, moved: true), still, still }).Within(1e-12));
        Assert.That(HitChance(kits[RedDot], 300, moved: true), Is.GreaterThan(still));

        var raising = _field.Data.GroundCombatRules[CoreIds.GroundCombatRules].Raising!;
        var goods = kits.Select(k => ArmyRaising.GoodsOf(k.Part, raising)["precision-assembly"]).ToList();
        Assert.That(goods, Is.Ordered.Ascending);
        Assert.That(goods[Ballistic], Is.GreaterThan(goods[IronSights] + 5));
    }

    [Test]
    public void ABipodSteadiesTheAim_AndTamesFastFire_ButOnlyFromAHalt()
    {
        GroundComponentBlueprint Gun(double support, double rate) => Make("Machine gun", ("Support", support), ("RoundsPerMinute", rate)).Part;
        foreach (double rate in new[] { 1, 8 })
        {
            var guns = new[] { NoSupport, Bipod, Tripod }.Select(s => Gun(s, rate)).ToList();
            TestContext.Out.WriteLine($"{rate} a minute: {string.Join("; ", guns.Select(g => $"{g.MassKg} kg, {g.SpreadMrad:0.0} mrad, {g.MovingSpreadMrad:0.0} on the move"))}");
            Assert.That(guns.Select(g => g.SpreadMrad), Is.Ordered.Descending);
            Assert.That(guns.Select(g => g.MassKg), Is.Ordered.Ascending);
            Assert.That(guns.Skip(1).Select(g => g.MovingSpreadMrad), Has.All.EqualTo(guns[NoSupport].SpreadMrad).Within(1e-9));
        }
        double Rise(double support) => Gun(support, 8).SpreadMrad - Gun(support, 1).SpreadMrad;
        Assert.That(Rise(Bipod), Is.EqualTo(0.4 * Rise(NoSupport)).Within(1e-9), "what fast fire costs");
    }

    [Test]
    public void AVehicle_HasItsOwnSightsAndMount()
    {
        var (plain, with) = (Make("Autocannon"), Make("Autocannon", ("Optics", Ballistic), ("Support", Tripod)));
        Assert.That((with.Part.MassKg, with.Part.SpreadMrad, with.Part.MovingSpreadMrad, with.Part.PlaceErrorShare, with.Part.ExtraGoods.Values.Sum()),
            Is.EqualTo((plain.Part.MassKg, plain.Part.SpreadMrad, 0.0, 1.0, 0.0)));
        Assert.That(with.Part.TemplateValues, Is.EqualTo(plain.Part.TemplateValues), "what is set for them does not count");
    }

    /// <summary>In a clash, and not only by the formula.</summary>
    [Test]
    public void ASniperWithAScope_HitsMoreInAClash()
    {
        // Nobody spots men who lie still much further off.
        Arm("with-scope", Make("Sniper rifle"));
        var scoped = Shoot("with-scope", 400);
        Arm("with-iron", Make("Sniper rifle", ("Optics", IronSights), ("Support", NoSupport)));
        var iron = Shoot("with-iron", 400);
        Assert.That((scoped.Rounds, iron.Rounds), Is.GreaterThan((0, 0)));
        Assert.That(scoped.Hits / (double)scoped.Rounds, Is.GreaterThan(3 * iron.Hits / (double)iron.Rounds));
    }

    [TestCase(5.5)]
    [TestCase(7.5)]
    [TestCase(9)]
    public void Ball_StopsOnPlates_AndArmourPiercingGoesThrough_WithTheSmallerWound(double calibre)
    {
        var kit = Make("Infantry rifle", ("CalibreMm", calibre), ("Ap", 1));
        var (ball, ap) = (Round(kit, "ball"), Round(kit, "ap"));
        Assert.That((ball.Material, ap.Material), Is.EqualTo(("round-lead", "hard-steel")));
        Assert.That(ball.MassKg, Is.GreaterThan(ap.MassKg));
        var (soft, plates) = ("rifle-soldier", "rifle-soldier-armoured");
        Assert.That(Hits(ball, soft).Out, Is.GreaterThan(Hits(ap, soft).Out + ClearlyMore), "nothing worn");
        Assert.That(Hits(ball, plates).Any, Is.LessThan(0.1), "stopped");
        Assert.That(Hits(ap, plates).Any, Is.GreaterThan(0.3), "through");
    }

    /// <summary>The armour of the game data, on the chest: it saves the life, and not the legs.</summary>
    [Test]
    public void PlatesAsTheyAreWorn_SaveTheLife_AndNotTheLegs()
    {
        _field = new ClashTestField(coarse: engineId == SimpleDamageEngine.EngineId);
        _sampler = _field.Runner.Sampler;
        foreach (string id in new[] { "round-rifle", "round-machine-gun" })
        {
            var round = _field.Data.GroundRounds[id];
            var (bare, worn) = (Hits(round, "rifle-soldier"), Hits(round, "rifle-soldier-armoured"));
            Assert.That(worn.Out, Is.LessThan(bare.Out / 2), id);
            Assert.That(worn.Any, Is.LessThan(bare.Any), id);
            // Simple shoots at a cut through the chest, where the plates are.
            if (engineId != SimpleDamageEngine.EngineId)
                Assert.That(worn.Any, Is.GreaterThan(0.2), "no plates on arms, legs and face");
        }
    }

    [Test]
    public void TheBallOfTheStockRifles_IsLead_AndStopsOnPlatesOfARealThickness()
    {
        var data = _field.Data;
        Assert.That(new[] { "rifle-plates", "chest-plates", "heavy-plates", "heavy-chest-plates" }.Select(p => data.GroundComponents[p].Layers[0].ThicknessMm), Is.EqualTo(new[] { 6, 6, 9.5, 9.5 }));
        foreach (string round in new[] { "round-rifle", "round-machine-gun" })
        {
            Assert.That(data.GroundRounds[round].Material, Is.EqualTo("round-lead"));
            Assert.That(Hits(data.GroundRounds[round], "rifle-soldier").Out, Is.GreaterThan(0));
            Assert.That(Hits(data.GroundRounds[round], "rifle-soldier-armoured").Any, Is.LessThan(0.1));
        }
    }

    /// <summary>Rounds that say nothing of it do as they did, and vehicles take no notice of what a round does to flesh.</summary>
    [Test]
    public void TheSharesOfARound_CountOnlyWhereTheyShould()
    {
        var data = _field.Data;
        GroundRoundBlueprint Copy(double armour, double wound) => new() { UniqueID = "copy", Name = $"armour {armour}, wound {wound}", CalibreMm = 30, MassKg = 0.4, CartridgeKg = 0.8, MuzzleSpeedMs = 1050, Material = "hard-steel", ArmourShare = armour, WoundShare = wound };
        var tank = GroundSceneBuilder.Build(data.GroundDesigns["light-scout-tank"], data);
        double[] Results(GroundRoundBlueprint round) => _sampler.Build(round, tank).Rows.Select(r => (double)r.Counts[0] / r.Shots).ToArray();
        Assert.That(_sampler.KeyOf(Copy(0.5, 1), tank), Is.Not.EqualTo(_sampler.KeyOf(Copy(1, 1), tank)));
        var (less, whole) = (Hits(Copy(0.3, 1), "light-scout-tank").Any, Hits(Copy(1, 1), "light-scout-tank").Any);
        // Another round is another draw of what is left to chance: the same but for that.
        Assert.That(Results(Copy(1, 3)), Is.EqualTo(Results(Copy(1, 1))).Within(0.1));
        if (engineId == SimpleDamageEngine.EngineId)
            Assert.That(less, Is.GreaterThan(whole));
        else
            Assert.That(less, Is.EqualTo(whole).Within(0.1), "it works out by itself what armour stops");
        // Large bores have plain shot.
        foreach (string preset in new[] { "Autocannon", "Anti-tank gun", "Tank cannon", "Howitzer" })
            Assert.That(Make(preset).Rounds, Has.All.Property("ArmourShare").EqualTo(1).And.All.Property("WoundShare").EqualTo(1), preset);
    }

    [Test]
    public void SabotAndHighExplosive_BeginAtTwelveMillimetres_AndFragmentationAtTwenty()
    {
        foreach (string round in new[] { "Sabot", "He" })
        {
            Assert.That(Make("Anti-materiel rifle", ("Sabot", 0), ("He", 0), (round, 1), ("CalibreMm", 12)).Problem, Is.Empty, round);
            Assert.That(Make("Anti-materiel rifle", ("Sabot", 0), ("He", 0), (round, 1), ("CalibreMm", 11.5)).Problem, Does.Contain("12 mm"), round);
        }
        Assert.That(Make("Autocannon", ("Frag", 1), ("CalibreMm", 19.5)).Problem, Does.Contain("Fragmentation").And.Contain("20 mm"));
        Assert.That(Make("Autocannon", ("Frag", 1), ("CalibreMm", 20)).Problem, Is.Empty);
    }

    [Test]
    public void AnAntiMaterielRifle_IsCarried_KillsThroughPlates_AndEachRoundHasItsUse()
    {
        var kit = Make("Anti-materiel rifle");
        TestContext.Out.WriteLine($"{kit.Part.MassKg} kg, {kit.Part.SpreadMrad:0.0} mrad, to {kit.Part.RangeM} m; {string.Join(", ", kit.Ammunition.Select(a => $"{a.Rounds} rounds of {a.MassKg:0.0} kg"))}");
        Assert.That(GroundDesigner.ForSoldiers(kit.Part), Is.True);
        Assert.That(kit.Part.RangeM, Is.GreaterThan(1000));
        Assert.That(kit.Rounds.Select(r => r.UniqueID), Is.EqualTo(new[] { "test-ap", "test-sabot", "test-he" }));
        var (ap, sabot, he) = (Round(kit, "ap"), Round(kit, "sabot"), Round(kit, "he"));
        Assert.That(Hits(ap, "rifle-soldier-armoured").Out, Is.GreaterThan(0.2));
        Assert.That(Hits(sabot, "rifle-soldier-armoured").Any, Is.GreaterThan(0.2));
        // On DamageSim3D a dart that finds something vital still kills at this speed, so there the shell has only its burst for it.
        var (shell, dart) = (Hits(he, "rifle-soldier", 0.3).Out, Hits(sabot, "rifle-soldier", 0.3).Out);
        if (engineId == SimpleDamageEngine.EngineId)
            Assert.That(shell, Is.GreaterThan(dart + 0.3), "far off, where only the shell still kills");
        else
            Assert.That(shell, Is.GreaterThan(dart - 0.05), "far off, no worse");
        Assert.That(he.Burst!.BlastKg, Is.GreaterThan(0));
        Assert.That(sabot.MuzzleSpeedMs, Is.GreaterThan(1.2 * ap.MuzzleSpeedMs));
        // The heaviest plates that a soldier wears stop ball of the same bore, and neither of these.
        var designs = _field.Data.GroundDesigns;
        designs["heavy"] = new GroundDesignBlueprint { UniqueID = "heavy", Name = "heavy", Species = "species-human", Components = designs["rifle-soldier-armoured"].Components.Select(c => c == "rifle-plates" ? "heavy-plates" : c).ToList() };
        Assert.That(Hits(Round(Make("Anti-materiel rifle", ("Ball", 1)), "ball"), "heavy").Any, Is.LessThan(0.1));
        Assert.That(new[] { Hits(ap, "heavy").Out, Hits(sabot, "heavy").Out }, Has.All.GreaterThan(ClearlyMore));
    }

    /// <summary>What gets through a troop carrier's side finds its crew now and then, and what does not get through does nothing in there.</summary>
    [Test]
    public void AnAntiMaterielRifle_HarmsATroopCarrierThroughItsSide_AndRiflesDoNot()
    {
        var data = _field.Data;
        var kit = Make("Anti-materiel rifle", ("Ball", 1));
        var ap = Round(kit, "ap");
        var side = Hits(ap, "troop-carrier", 1, GroundAspect.Side);
        // On DamageSim3D the people in it fill more of its side since they sit there as whole bodies (3c2c3d10f): 41 %, before that 28 %.
        Assert.That(side.Any, Is.InRange(0.05, engineId == SimpleDamageEngine.EngineId ? 0.35 : 0.5));
        Assert.That(side.Out, Is.LessThan(0.05), "it wounds, and seldom stops the vehicle");
        Assert.That(Hits(ap, "troop-carrier").Any, Is.LessThan(side.Any / 2), "the front is thicker, and from ahead few come slantwise through the side");

        var rifle = Make("Infantry rifle", ("CalibreMm", 7.5), ("Ap", 1));
        foreach (var round in new[] { Round(kit, "ball"), Round(rifle, "ball"), Round(rifle, "ap"), data.GroundRounds["round-rifle"], data.GroundRounds["round-machine-gun"] })
            Assert.That(Hits(round, "troop-carrier", 1, GroundAspect.Side).Any, Is.Zero, round.Name);
    }

    /// <summary>A person's wounds in a vehicle leave the vehicles' own balance: tanks shrug small arms off, and a larger gun does more.</summary>
    [Test]
    public void SmallArmsDoNothingToATank_AndLargerGunsDoMoreToVehicles()
    {
        var rounds = _field.Data.GroundRounds;
        var level = new[] { GroundAspect.Front, GroundAspect.Side, GroundAspect.Rear };
        foreach (var round in new[] { Round(Make("Anti-materiel rifle"), "ap"), rounds["round-rifle"], rounds["round-machine-gun"] })
            Assert.That(level.Select(a => Hits(round, "tank", 1, a).Any), Has.All.Zero, round.Name);
        foreach (string design in new[] { "troop-carrier", "tank" })
        {
            double Harm(string round) => level.Average(a => Hits(rounds[round], design, 1, a).Any);
            var harm = new[] { "round-machine-gun", "round-30mm-ap", "round-75mm-ap", "round-105mm-sabot" }.Select(Harm).ToList();
            Assert.That(harm.Take(3), Is.Ordered.Ascending, design);
            // Both go through a troop carrier from end to end, and then the draw decides.
            Assert.That(harm[3], Is.GreaterThan(harm[2] - 0.03), design);
        }
    }

    [Test]
    public void AShotgun_ThrowsPellets_AndNeedsAShortWideBarrel()
    {
        var kit = Make("Shotgun");
        var buck = kit.Rounds.Single();
        foreach (var s in kit.Stats)
            TestContext.Out.WriteLine($"{s.Name}: {s.Value}");
        Assert.That(GroundDesigner.ForSoldiers(kit.Part), Is.True);
        Assert.That((buck.Pellets, buck.CalibreMm, buck.Material), Is.EqualTo((9, 8.4, "round-lead")));
        Assert.That(buck.MuzzleSpeedMs, Is.InRange(350, 500));
        Assert.That(kit.Part.MassKg, Is.InRange(3, 7));
        Assert.That(kit.Part.RangeM, Is.InRange(50, 150));
        Assert.That(kit.Stats.Single(s => s.Section == "Rounds").Value, Does.StartWith("9 pellets of 3.4 g"));
        Assert.That(Make("Shotgun", ("CalibreMm", 10)).Problem, Does.Contain("Buckshot"));
        Assert.That(Make("Shotgun", ("CalibreMm", 25)).Problem, Does.Contain("Buckshot"));
        Assert.That(Make("Shotgun", ("BarrelCalibres", 60)).Problem, Does.Contain("Buckshot"));

        // All of them close by, and one at the most far off.
        double area = _field.Rules.SpotAreaM2;
        Assert.That(new[] { 5, 25, 50, 100 }.Select(m => ClashState.PelletsOn(buck, area, m)), Is.Ordered.Descending.And.All.GreaterThanOrEqualTo(1));
        Assert.That(ClashState.PelletsOn(buck, area, 5), Is.EqualTo(9).Within(0.01));
        Assert.That(Hits(buck, "rifle-soldier").Any, Is.GreaterThan(0.2), "of each pellet");
        Assert.That(Hits(buck, "rifle-soldier-armoured").Any, Is.LessThan(0.1), "armour stops it");
    }

    [Test]
    public void AShotgun_InTheOpen_IsDeadlyCloseBy_AndSpentAtAHundredMetres()
    {
        Arm("shotguns", Make("Shotgun"));
        var (near, far, beyond) = (Shoot("shotguns", 30), Shoot("shotguns", 95), Shoot("shotguns", 400));
        Assert.That(near.Hits, Is.GreaterThan(0));
        // Far off the pellets have lost their speed, and on Simple they may do so little that nobody fires. On DamageSim3D one that finds
        // something vital still kills, so there it is less of a difference.
        Assert.That(near.Out / (double)near.Rounds, Is.GreaterThan((engineId == SimpleDamageEngine.EngineId ? 1.5 : 1.2) * far.Out / Math.Max(1, far.Rounds)));
        Assert.That(beyond.Rounds, Is.Zero);
    }

    [Test]
    public void InARoom_AShotgunBeatsARifle_ButNotAgainstPlates()
    {
        Arm("shotguns", Make("Shotgun"));
        var rules = _field.Data.GroundCombatRules[CoreIds.GroundCombatRules].Interior!;
        var clash = new InteriorClash(_field.Runner);
        var map = InteriorMaps.Of(_field.Data.GroundStructures["hab-block"], new RoomAir(21, 80), rules);
        int hall = map.Rooms.Single(r => r.Name == "hall").Id;
        double OutPerFight(string design, string against)
        {
            int down = 0;
            for (int seed = 1; seed <= 40; seed++)
            {
                InteriorGroup Group(int id, int side, string of) => clash.Group(side, hall, GroupState.Fresh(id, _field.Data.GroundGroups[of], 1, default, 0, 0, _field.Runner));
                var targets = Group(101, 1, against);
                targets = targets with { State = targets.State with { Ammo = new Dictionary<string, int>() } };
                var fight = clash.Run(clash.Start(SeedTree.Root(seed), map, new[] { Group(1, 0, design), targets }), 1);
                Assert.That(fight.Events.OfType<GroupFired>().Sum(f => f.Hits), Is.EqualTo(fight.Events.OfType<MemberHit>().Count()), "each hit is in the log");
                down += fight.Groups.Single(g => g.Side == 1).State.CountWithAny(GroundCondition.Out);
            }
            TestContext.Out.WriteLine($"{design} on {against}, first half minute in a hall: {down / 40.0:0.0} of 10 out");
            return down / 40.0;
        }
        Assert.That(OutPerFight("shotguns", "rifle-section"), Is.GreaterThan(1.3 * OutPerFight("rifle-section", "rifle-section")));
        Assert.That(OutPerFight("shotguns", "rifle-section-armoured"), Is.LessThan(0.5 * OutPerFight("shotguns", "rifle-section")));
    }

    /// <summary>The slider is what fights use; what the loading allows is only its limit.</summary>
    [Test]
    public void TheRateOfFire_IsThatOfAFight_WhateverTheLoadingWouldAllow()
    {
        var rules = _field.Data.GroundCombatRules[CoreIds.GroundCombatRules];
        foreach (double rate in new[] { 0.5, 3, 4.5 })
        {
            var kit = Make("Infantry rifle", ("RoundsPerMinute", rate));
            Assert.That(kit.Part.RoundsPerBeat, Is.EqualTo(rate * rules.Clash!.BeatMinutes).Within(1e-9));
            // Inside, by the rule of InteriorClash.
            Assert.That(kit.Part.RoundsPerBeat * rules.Interior!.FireRateFactor / rules.Clash.BeatMinutes, Is.EqualTo(6 * rate).Within(1e-9), "as the slider's description says");
            Assert.That(kit.Stats.Single(s => s.Name == "Fires in a fight").Value, Does.StartWith(FormattableString.Invariant($"{rate:0.0#} aimed rounds a minute")));
            Assert.That(kit.Stats.Single(s => s.Name == "Limit of the loading").Value, Does.Contain("5.0").And.Contain("does not change"));
        }
        Assert.That(Make("Infantry rifle", ("RoundsPerMinute", 6)).Problem, Does.Contain("at most 5.0"));
    }
}
