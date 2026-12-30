using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.GroundCombat;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>How fast vehicles go when they do not advance on the enemy, and what the power of their engines does for that and for the march on the map.</summary>
[TestFixture]
public class GroundHasteTests
{
    static readonly ClashTestField Field = new(coarse: true);

    static double BeatS => Field.Rules.BeatMinutes * 60;

    static List<GroundComponentBlueprint> Parts(string design) => Field.Data.GroundDesigns[design].PartsIn(Field.Data).ToList();

    /// <summary>A unit's pace on the map with everybody in it riding.</summary>
    internal static double KmPerDay(ModDataStore data, string design)
    {
        var rules = data.GroundCombatRules[CoreIds.GroundCombatRules].Battle!;
        return rules.MountedMarchKmPerDay * GroundTransports.DriveShareOf(data.GroundDesigns[design].PartsIn(data).ToList(), rules);
    }

    /// <summary>A plain where nothing hides anybody.</summary>
    static BattleTerrain Plain()
    {
        var terrain = Field.Terrain(1);
        Array.Fill(terrain.Ground, SurfaceKind.Lowland);
        Array.Clear(terrain.Cover);
        Array.Clear(terrain.ObstacleM);
        Array.Clear(terrain.HeightM);
        return terrain;
    }

    static GroupState Group(int id, string design, Vec2d at, bool east = true) => GroupState.Fresh(id, Field.Data.GroundGroups[design], 1, at, east ? 0 : 180, 0, Field.Runner);

    /// <summary>How far a group goes in its first beats when it leaves to the east, with an enemy somewhere.</summary>
    static double[] Leaves(ClashTestField field, string group, Vec2d enemy, string enemies = "rifle-section")
    {
        var terrain = Plain();
        return field.Runner.Run(new ClashSetup(1, 0, terrain, 1.2, new Vec2d(3000, 2000), new[]
        {
            new ClashSide("Red", ClashPlan.Withdraw, new Vec2d(terrain.LengthM, 2000), new[] { Group(1, group, new Vec2d(500, 2000)) }),
            new ClashSide("Blue", ClashPlan.Hold, new Vec2d(terrain.LengthM, 3900), new[] { Group(101, enemies, enemy, false) }),
        })).Events.OfType<GroupMoved>().Where(m => m.GroupId == 1).Select(m => (m.ToM - m.FromM).Length).ToArray();
    }

    static readonly Vec2d FarOff = new(100, 100);

    [Test]
    public void Power_CountsInFullUpToTheUsual_ThenForLessAndLess_AndHasACeiling()
    {
        var rules = Field.Rules.Haste.Power;
        // The tank with an engine that drives so many times its weight.
        double Share(double power)
        {
            var parts = Parts("tank").Select(p => p.Copy()).ToList();
            foreach (var p in parts)
                p.HaulsKg = p.Kind == GroundComponentKind.Engine ? power * parts.Sum(o => o.MassKg) / parts.Count(o => o.Kind == GroundComponentKind.Engine) : 0;
            return GroundGoing.PowerShare(parts, rules);
        }
        Assert.That(Share(0.5), Is.EqualTo(0.5).Within(1e-9));
        Assert.That(Share(1), Is.EqualTo(1).Within(1e-9));
        Assert.That(Share(1.5), Is.GreaterThan(1.1).And.LessThan(1.5));
        Assert.That(Share(2) - Share(1.5), Is.LessThan(Share(1.5) - Share(1)).And.GreaterThan(0));
        Assert.That((Share(10), Share(100)), Is.EqualTo((rules.Most, rules.Most)));
        Assert.That(Share(0), Is.EqualTo(1), "an engine without a limit, as in old data");
    }

    [Test]
    public void VehiclesThatLeave_AreAboutThreeTimesAsFast_AndSoldiersAreNot()
    {
        double slow = Field.Rules.VehicleSpeedMs * BeatS;
        foreach (string group in new[] { "supply-column", "tank-squad" })
        {
            double went = Leaves(Field, group, FarOff)[0];
            string design = Field.Data.GroundGroups[group].Members.Keys.Single();
            double expected = ClashRunner.HasteMs(Parts(design), false, Field.Rules.Haste.WithdrawPace, Field.Rules) * BeatS;
            Assert.That(went, Is.EqualTo(expected).Within(1e-6), group);
            Assert.That(went / slow, Is.InRange(3, 4.5), group);
        }
        Assert.That(Leaves(Field, "rifle-section", FarOff)[0], Is.EqualTo(Field.Rules.PersonSpeedMs * BeatS).Within(1).Percent);
        Assert.That(ClashRunner.HasteMs(Parts("gunboat"), false, 4, Field.Rules), Is.EqualTo(ClashRunner.SpeedOf(Parts("gunboat"), false, Field.Rules)), "vessels");
        Assert.That(ClashRunner.HasteMs(Parts("anti-tank-gun"), false, 4, Field.Rules), Is.EqualTo(Field.Rules.PushedSpeedMs), "guns are pushed");
    }

    [Test]
    public void AGroupInAHurry_DoesNotDashPastAnEnemyWithinABeat()
    {
        double slow = Field.Rules.VehicleSpeedMs * BeatS;
        // He stands 1200 m ahead, beside the way: it is quick up to where he is near, and slow from there on.
        var enemy = new Vec2d(1700, 2100);
        var steps = Leaves(Field, "supply-column", enemy);
        double at = 500 + steps[0], free = Leaves(Field, "supply-column", FarOff)[0];
        Assert.That(steps[0], Is.LessThan(free));
        Assert.That(at, Is.LessThan(enemy.X), "not past him");
        Assert.That((new Vec2d(at, 2000) - enemy).Length, Is.GreaterThan(Field.Rules.Haste.WaryWithinM - slow - 100));
        foreach (double step in steps.Skip(1).TakeWhile(_ => at < enemy.X))
        {
            Assert.That(step, Is.LessThanOrEqualTo(slow + 1e-6), "slow as long as he is ahead");
            at += step;
        }
        // One behind it does not hold it back.
        Assert.That(Leaves(Field, "supply-column", new Vec2d(100, 2000))[0], Is.EqualTo(free).Within(1e-6));
    }

    static ClashReport[] Battles(ClashTestField field, ClashPlan plan, int seeds) => Enumerable.Range(1, seeds).AsParallel().AsOrdered().WithDegreeOfParallelism(3).Select(seed =>
    {
        var terrain = field.Terrain(seed);
        var crest = terrain.CrestM;
        return field.Runner.Run(new ClashSetup(SeedTree.Root(seed), 0, terrain, 1.225, crest, new[]
        {
            new ClashSide("Red", plan, new Vec2d(0, crest.Y), field.Force(1, crest + new Vec2d(-2000, 0), true, 0)),
            new ClashSide("Blue", ClashPlan.Hold, new Vec2d(terrain.LengthM, crest.Y), field.Force(101, crest + new Vec2d(150, 0), false, 1)),
        }));
    }).ToArray();

    [Test]
    public void OnTheFlankMarch_TanksAreFast_AndInAnAdvanceTheyAreAsSlowAsEver()
    {
        double slow = Field.Rules.VehicleSpeedMs * BeatS, fastest = 0;
        // In dashes about that, by their power, and faster on a suppressed enemy.
        double advance = 1.03 * slow * Field.Rules.Drill!.SuppressedEnemyPace;
        int advances = 0;
        foreach (var report in Battles(Field, ClashPlan.PinAndFlank, 6))
        {
            var tanks = report.Sides.SelectMany(s => s.Start).Where(g => g.GroupDesignId == "tank-squad").Select(g => g.Id).ToHashSet();
            var doing = new Dictionary<int, GroupAction>();
            var away = new HashSet<int>();
            foreach (var e in report.Events)
            {
                if (e is GroupActed acted)
                {
                    doing[acted.GroupId] = acted.Action;
                    if (acted.Action is GroupAction.FetchSupplies or GroupAction.GoToSupplies)
                        away.Add(acted.GroupId);
                }
                if (e is not GroupMoved moved || !tanks.Contains(moved.GroupId))
                    continue;
                double went = (moved.ToM - moved.FromM).Length;
                if (doing.GetValueOrDefault(moved.GroupId) == GroupAction.Flank)
                    fastest = Math.Max(fastest, went);
                else if (doing.GetValueOrDefault(moved.GroupId) == GroupAction.Advance && !away.Contains(moved.GroupId))
                {
                    advances++;
                    Assert.That(went, Is.LessThanOrEqualTo(advance), "an advance");
                }
            }
        }
        TestContext.Out.WriteLine($"up to {fastest:0} m a beat on the flank march, {advances} moves in an advance");
        Assert.That(fastest, Is.GreaterThan(2 * slow));
        Assert.That(advances, Is.Positive);
    }

    /// <summary>The faster moves do not hand the battle to one side.</summary>
    [TestCase(ClashPlan.Frontal), TestCase(ClashPlan.PinAndFlank)]
    public void AnEvenBattle_ComesOutAboutAsItDidBefore(ClashPlan plan)
    {
        var before = new ClashTestField(coarse: true);
        before.Rules.Haste = new();
        before.Renew();
        static double Out(ClashReport[] reports, int side) => reports.Average(r => (double)r.Sides[side].End.Sum(g => g.CountWithAny(GroundCondition.Out)));
        static double Taken(ClashReport[] reports) => reports.Average(r => r.Sides[0].ObjectiveBeat != null ? 1.0 : 0);
        ClashReport[] now = Battles(Field, plan, 40), then = Battles(before, plan, 40);
        TestContext.Out.WriteLine($"{plan}: attacker loses {Out(then, 0):0.0} -> {Out(now, 0):0.0}, defender {Out(then, 1):0.0} -> {Out(now, 1):0.0} of {ClashTestField.MembersPerForce}; objective taken {Taken(then):P0} -> {Taken(now):P0}");
        Assert.That(Out(now, 0), Is.EqualTo(Out(then, 0)).Within(12));
        Assert.That(Out(now, 1), Is.EqualTo(Out(then, 1)).Within(12));
    }

    [Test]
    public void OnTheMap_TheUsualTruckAndTankKeep600Km_AndTheSlowestSetsThePace()
    {
        var data = Field.Data;
        var rules = data.GroundCombatRules[CoreIds.GroundCombatRules].Battle!;
        double Pace(params string[] groups) => GroundTransports.KmPerDay(groups.Select((g, i) => Group(i + 1, g, default)).ToList(), data, rules);
        double truck = KmPerDay(data, "supply-truck"), tank = KmPerDay(data, "tank"), heavy = KmPerDay(data, "heavy-tank"), scout = KmPerDay(data, "light-scout-tank");
        TestContext.Out.WriteLine($"truck {truck:0}, tank {tank:0}, heavy tank {heavy:0}, scout tank {scout:0} km a day");
        Assert.That(truck, Is.InRange(590, 610));
        // The tank has a gunner's sight and a commander's periscope since 30 December 2026, and is a little slower for their weight.
        Assert.That(tank, Is.InRange(585, 610));
        Assert.That(heavy, Is.LessThan(truck));
        Assert.That(scout, Is.GreaterThan(tank).And.LessThanOrEqualTo(810));
        Assert.That((Pace("tank-squad"), Pace("tank-squad", "supply-column")), Is.EqualTo((tank, Math.Min(tank, truck))));
        Assert.That(Pace("anti-tank-gun-team", "tank-squad"), Is.EqualTo(tank), "a gun goes as fast as what tows it");
        Assert.That(Pace("rifle-section", "tank-squad"), Is.EqualTo(rules.MarchKmPerDay));
        Assert.That(GroundTransports.DriveShareOf(Parts("gunboat"), rules), Is.Zero, "vessels do not count");
        Assert.That(GroundTransports.DriveShareOf(Parts("hovercraft"), rules), Is.EqualTo(1));
        // One that swims is no faster on the water for its power.
        var swims = GroundTransports.MoversOf(new[] { Group(1, "tank-squad", default) with { Members = new[] { new GroupMembers("amphibious-carrier", GroundCondition.NoEffect, 1) } } }, data, rules).Single();
        double water = GroundFloating.SpeedOf(Parts("amphibious-carrier"), Field.Rules) / Field.Rules.VehicleSpeedMs;
        Assert.That(swims.KmPerDay * swims.OnWater, Is.EqualTo(rules.MountedMarchKmPerDay * water).Within(5));
    }

    /// <summary>Data without the factors, as in the saves of older games.</summary>
    [Test]
    public void OldData_KeepOneSpeedInAFight_AndOneOnTheMap()
    {
        var clash = JsonConvert.DeserializeObject<GroundClashRulesBlueprint>("""{ "VehicleSpeedMs": 1.6 }""")!;
        var battle = JsonConvert.DeserializeObject<GroundBattleRulesBlueprint>("""{ "MarchKmPerDay": 35, "MountedMarchKmPerDay": 600 }""")!;
        Assert.That((clash.Haste.WithdrawPace, clash.Haste.FlankPace, clash.Haste.SupplyPace, battle.MarchPower), Is.EqualTo((1.0, 1.0, 1.0, (GroundPowerPaceBlueprint?)null)));
        foreach (string design in new[] { "tank", "heavy-tank", "light-scout-tank", "supply-truck" })
            Assert.That(GroundTransports.DriveShareOf(Parts(design), battle), Is.EqualTo(1), design);

        var old = new ClashTestField(coarse: true);
        (old.Rules.Haste, old.Rules.Dash) = (clash.Haste, clash.Dash);
        old.Renew();
        Assert.That(Leaves(old, "tank-squad", FarOff)[0], Is.EqualTo(old.Rules.VehicleSpeedMs * BeatS).Within(1e-6));
    }
}
