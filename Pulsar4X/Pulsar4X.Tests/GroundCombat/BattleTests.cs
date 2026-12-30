using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>
/// Battles over several days without a game round them: acceptance tests D1 to D3 of the ground combat plan on seeds 1 to 200, and what is
/// carried from one clash to the next. D4 to D6 are in <see cref="ArmyTests"/>.
/// </summary>
[TestFixture]
public class BattleTests
{
    const int Seeds = 200;

    internal static ClashTestField FullField()
    {
        var field = new ClashTestField();
        if (field.EngineId != DamageEngineRegistry.DamageSim3DEngineId)
            Assert.Ignore("The DamageSim3D package here has no GroundTargets. Build with -p:DamageSim3DPath=<plugin 0.10.0 or later>, or update lib/DamageSim3D.");
        return field;
    }

    internal static GroundBattle[] Each(Func<int, GroundBattle> battle)
    {
        var results = new GroundBattle[Seeds];
        Parallel.For(0, Seeds, new ParallelOptions { MaxDegreeOfParallelism = 3 }, i => results[i] = battle(i + 1));
        return results;
    }

    /// <summary>Percent of the battles that Red won.</summary>
    internal static double Won(GroundBattle[] battles) => 100.0 * battles.Count(b => b.Winner == 0) / battles.Length;

    static int Stock(GroundBattle battle, ClashTestField field, int day)
    {
        // The log's own words: "..., 7863 supply points on the trucks, ...".
        string note = battle.Notes.Where(n => n.Text.StartsWith("Red army") && n.Text.Contains(" supply points on the trucks")).ElementAt(day).Text;
        string before = note[..note.IndexOf(" supply points on the trucks", StringComparison.Ordinal)];
        return int.Parse(before[(before.LastIndexOf(' ') + 1)..]);
    }

    [Test]
    public void D1_AnEvenBattleLasts3To6Clashes_AndD2_AnArmyShortOfSuppliesLosesBattles()
    {
        var field = FullField();
        var even = Each(seed => field.Fight(field.Battle(seed)));
        var clashes = even.Select(b => b.ClashIndex).OrderBy(n => n).ToArray();
        var withFire = even.Select(b => b.Reports.Count(r => r.Events.Any(e => e is GroupFired))).OrderBy(n => n).ToArray();
        // Half the rounds, and nothing on the trucks to fill up from.
        var shortOf = Each(seed =>
        {
            var battle = field.Battle(seed);
            battle.Armies[0].Groups = battle.Armies[0].Groups.Select(g => g with
            {
                Ammo = g.Ammo.ToDictionary(a => a.Key, a => a.Key == ClashRunner.Supplies ? 0 : ClashRunner.IsStock(a.Key) ? a.Value : a.Value / 2),
            }).ToList();
            return field.Fight(battle);
        });
        TestContext.Out.WriteLine(FormattableString.Invariant($"even: clashes {clashes[20]} / {clashes[100]} / {clashes[180]} (tenth, median, nine tenths), with fire {withFire[20]} / {withFire[100]} / {withFire[180]}; Red won {Won(even):0.0} %, Blue {100.0 * even.Count(b => b.Winner == 1) / Seeds:0.0} %"));
        TestContext.Out.WriteLine(FormattableString.Invariant($"Red short of supplies from day 1: won {Won(shortOf):0.0} %"));

        Assert.That(even, Has.All.Property(nameof(GroundBattle.Over)).True);
        Assert.That(clashes[Seeds / 2], Is.InRange(3, 6), "D1");
        Assert.That(Won(even), Is.InRange(40, 60), "neither side has an edge");
        Assert.That(Won(shortOf), Is.LessThanOrEqualTo(Won(even) - 15), "D2");

        // Of those whose trucks came through the first day: a column that was lost in it has nothing to run down.
        var longest = even.Where(b => b.ClashIndex > 3 && Stock(b, field, 0) > 0).MaxBy(b => b.ClashIndex)!;
        TestContext.Out.WriteLine(BattleLog.Write(longest, field.Data));
        Assert.That(BattleLog.Write(longest, field.Data), Does.Contain("on its own supplies"));
        Assert.That(Stock(longest, field, 0), Is.LessThan(9600), "a full column of 4 trucks");
        Assert.That(Stock(longest, field, 2), Is.LessThan(Stock(longest, field, 0)), "nothing comes from afar, and the log shows it running down");
        Assert.That(shortOf.Where(b => b.ClashIndex > 1).Select(b => Stock(b, field, 0)), Has.All.Zero);
    }

    [Test]
    public void D3_AReinforcementEntersFromItsRoad_OnItsBeat_AndWinsBattles()
    {
        var field = FullField();
        var even = Each(seed => field.Fight(field.Battle(seed)));
        // An hour into the second window, from the north: beat 12.
        var relieved = Each(seed => field.Fight(field.Battle(seed), b =>
        {
            if (b.ClashIndex == 1)
                b.Join(field.Runner, 0, "Red relief", field.Force(1, b.ObjectiveM, true, 0), ArmyPosture.Attack, 90, b.WindowOpens.AddMinutes(61));
        }));
        TestContext.Out.WriteLine(FormattableString.Invariant($"Red won {Won(even):0.0} % alone, {Won(relieved):0.0} % with a second army on the second day"));
        Assert.That(Won(relieved), Is.GreaterThanOrEqualTo(Won(even) + 10));

        var entered = relieved.Where(b => b.Reports.Count > 1).SelectMany(b => b.Reports[1].Events.OfType<GroupEntered>()).ToList();
        Assert.That(entered, Has.Count.GreaterThan(12 * Seeds / 2));
        Assert.That(entered.Select(e => e.Beat).Distinct(), Is.EqualTo(new[] { 12 }));
        Assert.That(entered.Select(e => e.AtM.Y).Distinct(), Is.EqualTo(new[] { 4000.0 }), "the north edge of the map");
    }

    [Test]
    public void AnArmyThatArrivesBeforeTheWindow_IsOnTheMapFromTheStart()
    {
        var field = new ClashTestField();
        var battle = field.Battle(1);
        battle.OpenWindow(field.Runner);
        battle.CloseWindow(field.Runner);
        battle.Join(field.Runner, 0, "Red relief", field.Force(1, battle.ObjectiveM, true, 0), ArmyPosture.Attack, 90, battle.WindowOpens.AddHours(-2));
        battle.OpenWindow(field.Runner);
        var report = battle.CloseWindow(field.Runner);
        Assert.That(report.Events.OfType<GroupEntered>(), Is.Empty);
        var relief = report.Sides[0].Start.Where(g => g.Id / 1000 == 3).ToList();
        Assert.That(relief, Has.Count.EqualTo(12));
        Assert.That(relief, Has.All.Matches<GroupState>(g => g.PositionM.Y > battle.ObjectiveM.Y + 1000), "from the north");
    }

    [Test]
    public void NoMoreThan60GroupsOfASideAreOnTheMap_AndTheRestComeWhenThereIsRoom()
    {
        var field = new ClashTestField();
        var battle = field.Battle(2);
        for (int i = 0; i < 10; i++)
            battle.Join(field.Runner, i % 2, $"Army {i + 3}", field.Force(1, battle.ObjectiveM, true, 0), ArmyPosture.Attack, 180 * (1 - i % 2), battle.WindowOpens);
        battle.OpenWindow(field.Runner);
        var report = battle.CloseWindow(field.Runner);
        Assert.That(report.Sides[0].Start, Has.Count.EqualTo(72));

        var red = report.Sides[0].Start.Select(g => g.Id).ToHashSet();
        int here = 60, most = 60;
        var late = new HashSet<int>();
        foreach (var beat in report.Events.GroupBy(e => e.Beat))
        {
            foreach (var x in beat.OfType<GroupEntered>().Where(x => red.Contains(x.GroupId)))
            {
                here++;
                late.Add(x.GroupId);
            }
            most = Math.Max(most, here);
            here -= beat.OfType<GroupWithdrew>().Count(x => red.Contains(x.GroupId));
        }
        Assert.That(most, Is.EqualTo(60));
        Assert.That(late, Is.Not.Empty, "somebody fell out, and a reserve took their place");
    }

    [Test]
    public void TheNight_CarriesOver_WhatItShould()
    {
        var field = new ClashTestField();
        var rules = field.Data.GroundCombatRules[Pulsar4X.Api.CoreIds.GroundCombatRules].Battle!;
        foreach (int seed in new[] { 3, 4, 5 })
        {
            var battle = field.Battle(seed);
            battle.OpenWindow(field.Runner);
            var evening = battle.CloseWindow(field.Runner).Sides.SelectMany(s => s.End).ToDictionary(g => g.Id);
            Assert.That(evening.Values, Has.Some.Matches<GroupState>(g => g.Suppression > 0));
            int dead = battle.Terrain.Wrecks.Sum();
            Assert.That(dead, Is.EqualTo(evening.Values.Sum(g => g.Members.Where(m => field.Data.GroundDesigns[m.DesignId].Species == "" && (m.Condition & GroundCondition.Out) != 0).Sum(m => m.Count))));
            battle.OpenWindow(field.Runner);
            Assert.That(battle.Terrain.Trench.Max(), Is.GreaterThanOrEqualTo(1));

            foreach (var morning in battle.Armies.SelectMany(a => a.Groups))
            {
                var before = evening[morning.Id];
                if (before.Surrendered)
                {
                    Assert.That(morning, Is.EqualTo(before), "those in the enemy's hands stay as they are");
                    continue;
                }
                Assert.That(morning.Suppression, Is.EqualTo(before.Suppression * rules.SuppressionKept));
                Assert.That(morning.Morale, Is.InRange(before.Morale, before.Morale + rules.MoralePerNight));
                Assert.That(morning.CountWithAny(GroundCondition.Out), Is.GreaterThanOrEqualTo(before.CountWithAny(GroundCondition.Out)), "nobody rises from the dead");
                Assert.That(morning.Members.Sum(m => m.Count), Is.EqualTo(before.Members.Sum(m => m.Count)));
                Assert.That(morning.Members.Where(m => field.Data.GroundDesigns[m.DesignId].Species != ""), Has.All.Matches<GroupMembers>(m =>
                    m.Condition == GroundCondition.NoEffect || (m.Condition & GroundCondition.Out) != 0), "the wounded are taken away");
                if (!before.Withdrawn && before.Mood < GroupMood.Routing)
                    Assert.That((morning.PositionM - before.PositionM).Length, Is.LessThanOrEqualTo(rules.PullBackM + 1e-6));
                Assert.That(morning.Withdrawn, Is.False);
            }
        }
    }

    [Test]
    public void VehiclesWithoutFuel_StandStill()
    {
        var field = new ClashTestField();
        var setup = field.Meeting(1);
        var dry = setup with
        {
            Sides = setup.Sides.Select(s => s with { Groups = s.Groups.Select(g => g.Ammo.ContainsKey(ClashRunner.Fuel) ? g with { Ammo = g.Ammo.ToDictionary(a => a.Key, a => a.Key == ClashRunner.Fuel ? 0 : a.Value) } : g).ToList() }).ToList(),
        };
        var tanks = setup.Sides.SelectMany(s => s.Groups).Where(g => g.GroupDesignId == "tank-squad").Select(g => g.Id).ToHashSet();
        bool TanksMove(ClashSetup s) => field.Runner.Run(s).Events.OfType<GroupMoved>().Any(m => tanks.Contains(m.GroupId) && m.FromM != m.ToM);
        Assert.That(TanksMove(setup), Is.True);
        Assert.That(TanksMove(dry), Is.False);
    }

    /// <summary>An army told to go is gone after one more clash, in which the enemy can go after it.</summary>
    [Test]
    public void AnArmyWithOrdersToGo_CanBePursuedForOneClash()
    {
        var field = new ClashTestField();
        var battle = field.Battle(1);
        battle.OpenWindow(field.Runner);
        battle.CloseWindow(field.Runner);
        battle.Armies[1].Posture = ArmyPosture.Withdraw;
        battle.OpenWindow(field.Runner);
        Assert.That(battle.Over, Is.False);
        var pursuit = battle.CloseWindow(field.Runner);
        Assert.That(pursuit.Sides[1].End, Has.All.Property(nameof(GroupState.Withdrawn)).True);
        Assert.That(battle.Over, Is.True);
        Assert.That(battle.Winner, Is.EqualTo(0));
    }

    /// <summary>Two tanks and their tanker, as one group. The tanker is behind them in every clash, and in the group again after it.</summary>
    [Test]
    public void TheTankerOfAMixedGroup_StaysBehindIt_AndIsInItAgainAfterTheClash()
    {
        var field = new ClashTestField();
        field.Data.GroundGroups["mixed"] = new() { UniqueID = "mixed", Name = "mixed", Members = { ["tank"] = 2, ["fuel-truck"] = 1 } };
        int clashes = 0;
        for (int seed = 1; seed <= 5; seed++)
        {
            var battle = field.Battle(seed);
            var groups = battle.Armies[0].Groups;
            int at = groups.FindIndex(g => g.GroupDesignId == "tank-squad"), mixed = groups[at].Id;
            groups[at] = GroupState.Fresh(mixed, field.Data.GroundGroups["mixed"], 1, groups[at].PositionM, groups[at].FacingDeg, groups[at].DugIn, field.Runner);
            field.Fight(battle, most: 2);
            var after = battle.Armies[0].Groups.Single(g => g.Id == mixed);
            Assert.That((battle.Armies[0].Groups.Count, after.TrucksOf, after.Members.Sum(m => m.Count)), Is.EqualTo((ClashTestField.GroupsPerForce, (int?)null, 3)));
            foreach (var report in battle.Reports)
            {
                if (report.Sides[0].Start.SingleOrDefault(g => g.TrucksOf == mixed) is not { } tanker)
                    continue;
                clashes++;
                Assert.That(tanker.Members.Select(m => m.DesignId).Distinct(), Is.EqualTo(new[] { "fuel-truck" }));
                if (report.Sides[0].ObjectiveBeat != null)
                    continue;
                foreach (var truck in ClashPlayback.Frames(report, field.Rules.Beats).Select(f => f.Single(g => g.State.Id == tanker.Id)).Where(t => t.OnMap && t.State.Mood == GroupMood.Steady))
                    Assert.That((truck.State.PositionM - battle.ObjectiveM).Length, Is.GreaterThan(field.Rules.ContactM), "not on to the objective with the tanks");
            }
        }
        Assert.That(clashes, Is.GreaterThanOrEqualTo(5));
    }

    [Test]
    public void TwoClashesWithoutAShot_EndTheBattle()
    {
        var field = new ClashTestField();
        var battle = field.Battle(1);
        foreach (var army in battle.Armies)
            army.Posture = ArmyPosture.Defend;
        field.Fight(battle);
        Assert.That(battle.ClashIndex, Is.EqualTo(2));
        Assert.That(battle.Winner, Is.Null);
    }

    static StrikeEntry Slug(GroundBattle battle, double minutes, double blastKg, Vec2d scatter = default)
        => new(battle.WindowOpens.AddMinutes(minutes), 0, "100 mm slug", 3.35e8, 3860, 80, 45, scatter, blastKg);

    [Test]
    public void AStrike_LandsInItsBeat_WhereTheSpottersCalledForIt()
    {
        var field = new ClashTestField();
        // Red sees Blue from the start, and calls however near its own are: else there may be no mark by then.
        field.Rules.SpotRangeM = 1e6;
        field.Rules.Strike.DangerCloseM = 0;
        var battle = field.Battle(6);
        battle.StrikeLedger.AddRange(new[] { Slug(battle, 121, 8, new Vec2d(20, -10)), Slug(battle, 300, 8) });
        battle.OpenWindow(field.Runner);
        var report = battle.CloseWindow(field.Runner);
        var landed = report.Events.OfType<StrikeLanded>().Single();
        Assert.That(landed.Beat, Is.EqualTo(24));
        Assert.That(landed.Landing.LethalRadiusM, Is.EqualTo(6).Within(1e-9), "the plan's worked example");
        Assert.That(landed.Landing.SuppressionRadiusM, Is.EqualTo(30).Within(1e-9));
        // It was called down on a group of Blue that stood there when the beat before ended.
        var at = report.Sides[1].Start.ToDictionary(g => g.Id, g => new List<Vec2d> { g.PositionM });
        foreach (var moved in report.Events.OfType<GroupMoved>().Where(m => m.Beat < 24 && at.ContainsKey(m.GroupId)))
            at[moved.GroupId].Add(moved.ToM);
        var mark = landed.Landing.AtM - new Vec2d(20, -10);
        Assert.That(at.Values.SelectMany(p => p).Min(p => (p - mark).Length), Is.LessThan(1e-6));
        Assert.That(battle.StrikeLedger, Has.Count.EqualTo(1), "the other waits for the next clash");
        Assert.That(battle.Terrain.Craters.Sum(), Is.EqualTo(1));
    }

    /// <summary>One that lands among them, by what they are and how they lie.</summary>
    [Test]
    public void AStrike_KillsPeopleInTheOpen_FewerDugIn_StopsTanks_AndMakesThemSpreadOut()
    {
        var field = new ClashTestField();
        double[] Hurt(string group, double dugIn, double blastKg, GroundCondition what, int slugs = 1)
        {
            var results = new double[2];
            Parallel.For(1, 401, new ParallelOptions { MaxDegreeOfParallelism = 3 }, seed =>
            {
                var terrain = field.Meeting(1).Terrain;
                var target = GroupState.Fresh(1, field.Data.GroundGroups[group], 1, new Vec2d(1000, 1000), 0, dugIn, field.Runner);
                var far = GroupState.Fresh(101, field.Data.GroundGroups["rifle-section"], 1, new Vec2d(5900, 3900), 0, 0, field.Runner);
                double size = Math.Cbrt(blastKg);
                var report = field.Runner.Run(new ClashSetup((ulong)seed, 0, terrain, 0, new Vec2d(3000, 2000), new[]
                {
                    new ClashSide("Red", ClashPlan.Hold, new Vec2d(0, 0), new[] { far }), new ClashSide("Blue", ClashPlan.Hold, new Vec2d(0, 0), new[] { target }),
                }) { Strikes = (beat, _) => beat < slugs ? new[] { new StrikeLanding(0, new Vec2d(1010, 1000), "slug", 3 * size, 15 * size) } : Array.Empty<StrikeLanding>() });
                lock (results)
                {
                    results[0] += report.Events.OfType<MemberHit>().Count(h => (h.After & ~h.Before & what) != 0) / 400.0;
                    results[1] += report.Events.OfType<GroupPressed>().First(p => p.GroupId == 1).Suppression / 400;
                }
            });
            return results;
        }
        var open = Hurt("rifle-section", 0, 8, GroundCondition.Out);
        var dug = Hurt("rifle-section", 2, 8, GroundCondition.Out);
        var tanks = Hurt("tank-squad", 0, 8 * 64, GroundCondition.MobilityOut);
        var tanksOut = Hurt("tank-squad", 0, 8 * 64, GroundCondition.Out);
        var two = Hurt("rifle-section", 0, 8, GroundCondition.Out, 2);
        TestContext.Out.WriteLine(FormattableString.Invariant($"of 10 people {open[0]:0.00} out in the open (suppression {open[1]:0}), {dug[0]:0.00} dug in at level 2 ({dug[1]:0}); two in a row {two[0]:0.00}; of 3 tanks near half a ton of TNT {tanks[0]:0.00} stopped, {tanksOut[0]:0.00} out"));
        Assert.That(open[0], Is.EqualTo(10 * 0.04).Within(0.1), "4 % of a 30 m circle, the plan's worked example");
        Assert.That(open[1], Is.GreaterThan(35), "it pins more than it kills");
        Assert.That(dug[0], Is.LessThan(open[0] * 0.6));
        Assert.That(two[0] - open[0], Is.LessThan(open[0] * 0.6), "after the first they have spread out");
        Assert.That(tanks[0], Is.GreaterThan(4 * tanksOut[0]).And.GreaterThan(0.1));
    }

    [Test]
    public void Covered_IsTheShareOfOneCircleUnderAnother()
    {
        Assert.That(ClashState.Covered(0, 6, 30), Is.EqualTo(0.04).Within(1e-12));
        Assert.That(ClashState.Covered(5, 40, 30), Is.EqualTo(1).Within(1e-12));
        Assert.That(ClashState.Covered(37, 6, 30), Is.Zero);
        Assert.That(ClashState.Covered(30, 30, 30), Is.EqualTo(0.391).Within(0.001), "two equal circles through each other's middles");
    }

    [Test]
    public void ABattle_SavedBetweenClashes_GoesOnTheSame()
    {
        var field = new ClashTestField();
        GroundBattle Fight(bool save)
        {
            var battle = field.Battle(9);
            battle.StrikeLedger.AddRange(new[] { Slug(battle, 60, 8), Slug(battle, 24 * 60 + 30, 8, new Vec2d(5, 5)), Slug(battle, 20 * 60, 8) });
            while (!battle.Over)
            {
                battle.OpenWindow(field.Runner);
                if (save)
                    battle = GroundBattleJson.Copy(battle);
                if (!battle.Over)
                    battle.CloseWindow(field.Runner);
                if (save)
                    battle = GroundBattleJson.Copy(battle);
            }
            return battle;
        }
        var (whole, saved) = (Fight(false), Fight(true));
        Assert.That(saved.Reports, Has.Count.EqualTo(whole.Reports.Count));
        for (int i = 0; i < whole.Reports.Count; i++)
            Assert.That(JsonConvert.SerializeObject(saved.Reports[i].Events), Is.EqualTo(JsonConvert.SerializeObject(whole.Reports[i].Events)), $"clash {i + 1}");
        Assert.That(BattleLog.Write(saved, field.Data), Is.EqualTo(BattleLog.Write(whole, field.Data)));
        Assert.That(saved.Terrain.Cover, Is.EqualTo(whole.Terrain.Cover));
        Assert.That(saved.Seed, Is.EqualTo(whole.Seed));
        Assert.That(saved.Tables, Is.Not.Empty);
        Assert.That(saved.Tables.Select(t => Convert.ToBase64String(t.ToBytes())), Is.EqualTo(whole.Tables.Select(t => Convert.ToBase64String(t.ToBytes()))));
    }
}
