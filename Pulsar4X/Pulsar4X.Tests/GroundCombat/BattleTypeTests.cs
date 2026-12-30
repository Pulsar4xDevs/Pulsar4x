using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Which type a battle is, and how those without an objective go: search and destroy, and pursuit. How the armies of a game come to them is in <see cref="DeploymentTests"/>.</summary>
[TestFixture]
public class BattleTypeTests
{
    static readonly BattleStart Open = new(false, false, false, false, null);

    // ----- which type -----

    [Test]
    public void AMeetingInTheOpen_IsSearchAndDestroy_AndTheSpecialCasesComeBeforePursuit()
    {
        Assert.That(BattleTypes.Of(Open).Type, Is.EqualTo(GroundBattleType.SearchAndDestroy));
        Assert.That(BattleTypes.Of(Open with { Caught = 1 }).Type, Is.EqualTo(GroundBattleType.Pursuit));
        foreach (var special in new[] { Open with { Landing = true }, Open with { NearColony = true }, Open with { BySea = true }, Open with { DugIn = true } })
        {
            Assert.That(BattleTypes.Of(special).Type, Is.EqualTo(GroundBattleType.Objective), special.ToString());
            Assert.That(BattleTypes.Of(special with { Caught = 0 }).Type, Is.EqualTo(GroundBattleType.Objective), special + " and caught");
        }
        Assert.That(BattleTypes.All.Select(k => k.Type), Is.EquivalentTo(Enum.GetValues<GroundBattleType>()));
        Assert.That(BattleTypes.All.Select(k => k.Goal), Has.All.Not.Empty);
    }

    // ----- fields -----

    static GroundBattle Battle(ClashTestField field, GroundBattleType type, ArmyPosture red, ArmyPosture blue, IReadOnlyList<GroupState>? reds = null, IReadOnlyList<GroupState>? blues = null, int seed = 1)
    {
        var terrain = field.Terrain(seed);
        if (type == GroundBattleType.Pursuit)
        {
            var (length, width) = (field.Rules.Terrain.LengthM, field.Rules.Terrain.WidthM);
            field.Rules.Terrain.LengthM = field.Rules.Terrain.WidthM = Types(field).PursuitFieldM;
            terrain = field.Terrain(seed);
            (field.Rules.Terrain.LengthM, field.Rules.Terrain.WidthM) = (length, width);
        }
        var battle = new GroundBattle
        {
            Type = type, CaughtSide = type == GroundBattleType.Pursuit ? 1 : null, Seed = Pulsar4X.Engine.SeedTree.Root(seed), AirDensityKgM3 = 1.225, Terrain = terrain, ObjectiveM = terrain.CrestM,
            SideNames = new[] { "Red", "Blue" }, WindowOpens = ClashTestField.Contact,
        };
        battle.Join(field.Runner, 0, "Red army", reds ?? field.Force(1, terrain.CrestM, true, 0), red, 180, ClashTestField.Contact);
        battle.Join(field.Runner, 1, "Blue army", blues ?? field.Force(1, terrain.CrestM, false, 0), blue, 0, ClashTestField.Contact);
        return battle;
    }

    static GroundBattleTypeRulesBlueprint Types(ClashTestField field) => field.Data.GroundCombatRules[CoreIds.GroundCombatRules].Battle!.Types;

    static List<GroupState> Groups(ClashTestField field, string group, int count, double morale = 100)
        => Enumerable.Range(1, count).Select(i => GroupState.Fresh(i, field.Data.GroundGroups[group], 1, default, 0, 0, field.Runner) with { Morale = morale }).ToList();

    static ClashReport Clash(ClashTestField field, GroundBattle battle)
    {
        battle.OpenWindow(field.Runner);
        return battle.CloseWindow(field.Runner);
    }

    // ----- search and destroy -----

    [Test]
    public void TheOneWithOrdersToAttack_FindsAnEnemyWhoWaits_AndNobodyTakesAnObjective()
    {
        var field = new ClashTestField();
        var battle = Battle(field, GroundBattleType.SearchAndDestroy, ArmyPosture.Attack, ArmyPosture.Defend);
        battle.OpenWindow(field.Runner);
        Assert.That(battle.Armies.Select(a => a.Plan), Is.EqualTo(new[] { ClashPlan.Sweep, ClashPlan.Hold }));
        Assert.That(battle.GapM(battle.Armies[0]), Is.GreaterThanOrEqualTo(1000));
        var report = battle.CloseWindow(field.Runner);
        Assert.That(report.Events.OfType<GroupFired>(), Is.Not.Empty, "they fight");
        field.Fight(battle);
        Assert.That(battle.Over && battle.Winner != null, Is.True);
        Assert.That(battle.Reports.SelectMany(r => r.Events).OfType<ObjectiveTaken>(), Is.Empty);
        Assert.That((battle.Holder, battle.HasObjective), Is.EqualTo(((int?)null, false)));
        TestContext.Out.WriteLine(BattleLog.Write(battle, field.Data));
    }

    /// <summary>The enemy goes somewhere else on the map, and until somebody has seen him the sweep goes the same way as before.</summary>
    [Test]
    public void TheSweep_DoesNotKnowWhereAnUnseenEnemyIs()
    {
        var field = new ClashTestField();
        List<ClashEvent> Until(double blueY)
        {
            var terrain = field.Terrain(1);
            var crest = terrain.CrestM;
            var report = field.Runner.Run(new ClashSetup(1, 0, terrain, 1.225, crest, new[]
            {
                new ClashSide("Red", ClashPlan.Sweep, new Vec2d(0, crest.Y), field.Force(1, crest + new Vec2d(-2300, 0), true, 0)),
                new ClashSide("Blue", ClashPlan.Hold, new Vec2d(terrain.LengthM, crest.Y), new[] { GroupState.Fresh(101, field.Data.GroundGroups["rifle-section"], 1, new Vec2d(terrain.LengthM - 300, blueY), 180, 0, field.Runner) }),
            }) { HasObjective = false });
            return report.Events.TakeWhile(e => e is not GroupSpotted).Where(e => e is GroupMoved { GroupId: < 100 }).ToList();
        }
        List<ClashEvent> north = Until(3700), south = Until(300);
        int same = Math.Min(north.Count, south.Count);
        Assert.That(same, Is.GreaterThan(60), "they go a long way before they see anybody");
        Assert.That(north.Take(same), Is.EqualTo(south.Take(same)));
    }

    [Test]
    public void TheSweep_GoesOverTheWholeField()
    {
        var field = new ClashTestField();
        var terrain = field.Terrain(1);
        var crest = terrain.CrestM;
        var report = field.Runner.Run(new ClashSetup(1, 0, terrain, 1.225, crest, new[]
        {
            new ClashSide("Red", ClashPlan.Sweep, new Vec2d(0, crest.Y), field.Force(1, crest + new Vec2d(-2300, 0), true, 0)),
            new ClashSide("Blue", ClashPlan.Hold, new Vec2d(terrain.LengthM, crest.Y), Array.Empty<GroupState>()),
        }) { HasObjective = false });
        var trail = report.Events.OfType<GroupMoved>().Select(m => m.ToM).ToList();
        // But for the ground behind its start line.
        for (double x = 1500; x < terrain.LengthM; x += 500)
            for (double y = 250; y < terrain.WidthM; y += 500)
                Assert.That(trail.Min(p => (p - new Vec2d(x, y)).Length), Is.LessThan(500), $"somebody has been near {x}, {y}");
    }

    [Test]
    public void WhenNobodyIsFound_ItEnds_AndWhoLookedHoldsTheField()
    {
        // Red looks for an enemy with next to nobody, whom it is made not to see.
        var field = new ClashTestField();
        field.Rules.SpotRangeM = 1e-3;
        var battle = Battle(field, GroundBattleType.SearchAndDestroy, ArmyPosture.Attack, ArmyPosture.Defend);
        field.Fight(battle);
        Assert.That((battle.Winner, battle.ClashIndex), Is.EqualTo(((int?)0, 2)));

        // And when nobody goes the first day is the last, and the stronger one has the field.
        battle = Battle(field, GroundBattleType.SearchAndDestroy, ArmyPosture.Defend, ArmyPosture.Defend, reds: Groups(field, "rifle-section", 3));
        field.Fight(battle);
        Assert.That((battle.Winner, battle.ClashIndex), Is.EqualTo(((int?)1, 1)));
    }

    [Test]
    public void ItNeverGoesOnForLongerThanTheRulesAllow()
    {
        var field = new ClashTestField();
        Types(field).MostClashes = 1;
        var battle = Battle(field, GroundBattleType.SearchAndDestroy, ArmyPosture.Attack, ArmyPosture.Attack);
        Clash(field, battle);
        Assert.That(battle.Over && battle.Winner != null, Is.True);
    }

    [Test]
    public void TheWeakerSideWaits_WhenTheOtherComes_AndOrdersToDefendAreKept()
    {
        var field = new ClashTestField();
        ClashPlan?[] Plans(ArmyPosture red, ArmyPosture blue)
        {
            var battle = Battle(field, GroundBattleType.SearchAndDestroy, red, blue, reds: Groups(field, "rifle-section", 3));
            battle.OpenWindow(field.Runner);
            Assert.That(battle.GapM(battle.Armies[0]), Is.GreaterThanOrEqualTo(1000));
            return battle.Armies.Select(a => a.Plan).ToArray();
        }
        Assert.That(Plans(ArmyPosture.Attack, ArmyPosture.Attack), Is.EqualTo(new ClashPlan?[] { ClashPlan.Hold, ClashPlan.Sweep }));
        Assert.That(Plans(ArmyPosture.Attack, ArmyPosture.Defend), Is.EqualTo(new ClashPlan?[] { ClashPlan.Sweep, ClashPlan.Hold }), "nobody else would go");
        Assert.That(Plans(ArmyPosture.Withdraw, ArmyPosture.Attack), Is.EqualTo(new ClashPlan?[] { ClashPlan.Withdraw, ClashPlan.Pursue }));
        Assert.That(Plans(ArmyPosture.Withdraw, ArmyPosture.Defend), Is.EqualTo(new ClashPlan?[] { ClashPlan.Withdraw, ClashPlan.Hold }));
    }

    // ----- pursuit -----

    [Test]
    public void TheOneThatWasCaught_StartsInTheMiddle_AndThePursuerAtItsEdge()
    {
        var field = new ClashTestField();
        var battle = Battle(field, GroundBattleType.Pursuit, ArmyPosture.Attack, ArmyPosture.Withdraw);
        BattleArmy red = battle.Armies[0], blue = battle.Armies[1];
        Assert.That((red.Caught, blue.Caught), Is.EqualTo((false, true)));
        Assert.That(battle.Terrain.WidthM, Is.EqualTo(6000));
        Assert.That(blue.Groups.Where(g => g.GroupDesignId == "rifle-section").Select(g => Math.Abs(g.PositionM.X - battle.ObjectiveM.X)), Has.All.LessThan(150));
        Assert.That(red.Groups.Max(g => g.PositionM.X), Is.LessThan(400));
        Assert.That(battle.GapM(red), Is.GreaterThan(2000));
        Assert.That(battle.HomeOf(blue, field.Rules).X, Is.EqualTo(6000).Within(60), "it leaves away from the pursuer");
        Assert.That(battle.Notes[^1].Text, Does.Contain("caught").And.Contain(GroundCompass.Name(0)));

        // Those who come later keep their distance as anywhere.
        for (int deg = 0; deg < 360; deg += 45)
            foreach (int side in new[] { 0, 1 })
            {
                battle = Battle(field, GroundBattleType.Pursuit, ArmyPosture.Attack, ArmyPosture.Withdraw);
                var relief = battle.Join(field.Runner, side, "Relief", field.Force(1, battle.ObjectiveM, true, 0), ArmyPosture.Attack, deg, battle.WindowOpens);
                Assert.That(relief.Caught, Is.False);
                Assert.That(battle.GapM(relief), Is.GreaterThanOrEqualTo(1000), $"side {side} from {deg}");
            }
    }

    [Test]
    public void FastPursuersCatchWhoRuns_AndSlowOnesDoNot()
    {
        var field = new ClashTestField();
        (int Caught, GroundBattle Battle) Chase(string group, int count)
        {
            var battle = Battle(field, GroundBattleType.Pursuit, ArmyPosture.Attack, ArmyPosture.Withdraw, Groups(field, group, count), Groups(field, "rifle-section", 8));
            var report = Clash(field, battle);
            TestContext.Out.WriteLine(BattleLog.Write(battle, field.Data));
            return (ClashTestField.Out(report.Sides[1]) + battle.Prisoners(1, field.Runner), battle);
        }
        var (toTanks, fast) = Chase("tank-squad", 6);
        var (toFoot, slow) = Chase("rifle-section", 16);
        Assert.That(toFoot, Is.Zero, "on foot nobody catches up");
        Assert.That(toTanks, Is.GreaterThan(20), "of 80, out or taken prisoner");
        foreach (var battle in new[] { fast, slow })
            Assert.That((battle.Over, battle.Winner), Is.EqualTo((true, (int?)0)), "the pursuer has the field in any case");
    }

    [Test]
    public void FasterPursuersGoAhead_OfTheSlowOnes()
    {
        var field = new ClashTestField();
        var both = Groups(field, "tank-squad", 3).Concat(Groups(field, "rifle-section", 6)).ToList();
        var battle = Battle(field, GroundBattleType.Pursuit, ArmyPosture.Attack, ArmyPosture.Withdraw, both, Groups(field, "rifle-section", 6));
        var report = Clash(field, battle);
        double Furthest(int beat, Func<int, bool> of) => report.Events.OfType<GroupMoved>().Where(m => m.Beat <= beat && m.GroupId < 2000 && of(m.GroupId % 1000)).Max(m => m.ToM.X);
        Assert.That(Furthest(5, id => id <= 3), Is.GreaterThan(Furthest(5, id => id > 3) + 1000));
    }

    [Test]
    public void OrdersOfAPlayerAreKept_AlsoByOneThatWasCaught()
    {
        var field = new ClashTestField();
        foreach (var (posture, plan) in new[] { (ArmyPosture.Withdraw, ClashPlan.Withdraw), (ArmyPosture.Defend, ClashPlan.Hold), (ArmyPosture.Attack, ClashPlan.Sweep) })
        {
            var battle = Battle(field, GroundBattleType.Pursuit, ArmyPosture.Attack, posture);
            battle.OpenWindow(field.Runner);
            Assert.That(battle.Armies[1].Plan, Is.EqualTo(plan));
        }
    }

    [TestCase(1.0, 1.0, 90, 1.0, false, true)]
    [TestCase(0.6, 1.0, 90, 1.0, false, false, TestName = "Fight or run: too weak")]
    [TestCase(0.6, 3.0, 90, 1.0, false, true, TestName = "Fight or run: cannot get away")]
    [TestCase(0.8, 1.0, 40, 1.0, false, false, TestName = "Fight or run: low morale")]
    [TestCase(0.8, 1.0, 90, 1.0, true, false, TestName = "Fight or run: hungry")]
    [TestCase(0.8, 1.0, 90, 0.2, false, false, TestName = "Fight or run: short of ammunition")]
    [TestCase(5.0, 3.0, 90, 0.05, false, false, TestName = "Fight or run: nothing to fire")]
    public void TheAiDecides_ByStrengthSpeedMoraleAndSupply(double odds, double speed, double morale, double ammo, bool hungry, bool fights)
        => Assert.That(BattleTypes.FightOrRun(odds, speed, morale, ammo, hungry, new GroundBattleTypeRulesBlueprint()).Fights, Is.EqualTo(fights));

    [Test]
    public void AnArmyOfTheAi_GetsItsOrdersForTheDay()
    {
        var field = new ClashTestField();
        ArmyPosture Orders(GroundBattleType type, ArmyPosture posture, int groups, int number)
        {
            var battle = Battle(field, type, ArmyPosture.Attack, posture, Groups(field, "rifle-section", 10), Groups(field, "rifle-section", groups));
            NpcGroundCombatAi.OrdersInTheOpen(battle, battle.Armies[number], field.Runner, battle.WindowOpens);
            return battle.Armies[number].Posture;
        }
        Assert.That(Orders(GroundBattleType.Pursuit, ArmyPosture.Withdraw, 4, 1), Is.EqualTo(ArmyPosture.Withdraw), "it runs");
        Assert.That(Orders(GroundBattleType.Pursuit, ArmyPosture.Withdraw, 9, 1), Is.EqualTo(ArmyPosture.Defend), "it turns");
        Assert.That(Orders(GroundBattleType.Pursuit, ArmyPosture.Withdraw, 15, 1), Is.EqualTo(ArmyPosture.Attack), "and goes for them");
        Assert.That(Orders(GroundBattleType.SearchAndDestroy, ArmyPosture.Defend, 15, 1), Is.EqualTo(ArmyPosture.Attack), "the stronger goes to look");
        Assert.That(Orders(GroundBattleType.SearchAndDestroy, ArmyPosture.Attack, 5, 1), Is.EqualTo(ArmyPosture.Defend), "the weaker waits");
        Assert.That(Orders(GroundBattleType.SearchAndDestroy, ArmyPosture.Withdraw, 15, 1), Is.EqualTo(ArmyPosture.Withdraw), "one that was told to go goes");
    }

    // ----- surrender -----

    static List<GroupState> Runners(ClashTestField field, double morale, double hungryDays = 0)
        => Groups(field, "rifle-section", 12, morale).Select(g => g with { HungryDays = hungryDays, Mood = morale < 30 ? GroupMood.Routing : morale < 60 ? GroupMood.Shaken : GroupMood.Steady }).ToList();

    static GroupState WithoutRounds(GroupState g) => g with { Ammo = g.Ammo.ToDictionary(a => a.Key, _ => 0) };

    /// <summary>The staged pursuit: 12 rifle sections, 120 people, that run from 6 tank squads, or from 16 rifle sections as fast as they are.</summary>
    [Test]
    public void WhoIsOverrunInAPursuit_Surrenders_AndWhoCanGetAwayDoes()
    {
        var field = new ClashTestField();
        (int Out, int Prisoners) Chase(string what, string group, int count, int seed, List<GroupState> runners)
        {
            var battle = Battle(field, GroundBattleType.Pursuit, ArmyPosture.Attack, ArmyPosture.Withdraw, Groups(field, group, count), runners, seed);
            var report = Clash(field, battle);
            Assert.That((battle.Over, battle.Winner), Is.EqualTo((true, (int?)0)));
            var (lost, caught) = (ClashTestField.Out(report.Sides[1]), battle.Prisoners(1, field.Runner));
            TestContext.Out.WriteLine($"{what}, from {count} {group}, seed {seed}: {lost} out, {caught} prisoners in {report.Sides[1].End.Count(g => g.Surrendered)} groups, {120 - lost - caught} got away");
            Assert.That(caught, Is.EqualTo(report.Sides[1].End.Where(g => g.Surrendered).Sum(g => 10 - g.CountWithAny(GroundCondition.Out))));
            Assert.That(battle.Notes[^1].Text.Contains($"{caught} of Blue were taken prisoner."), Is.EqualTo(caught > 0));
            Assert.That(battle.TakeHome(battle.Armies[1], field.Runner).Sum(g => g.Members.Where(m => (m.Condition & GroundCondition.Out) == 0).Sum(m => m.Count)), Is.InRange(120 - lost - caught, 120 - caught), "the rest go home, with some of the wounded");
            return (lost, caught);
        }
        for (int seed = 1; seed <= 3; seed++)
        {
            int healthy = Chase("healthy", "tank-squad", 6, seed, Runners(field, 100)).Prisoners;
            Assert.That(healthy, Is.InRange(1, 119), "some of them get away");
            // Shaken runners with rounds and food give up only once they are cut off, so how many are caught depends on where the tanks get to: at least half.
            Assert.That(Chase("shaken", "tank-squad", 6, seed, Runners(field, 45)).Prisoners, Is.GreaterThan(60).And.GreaterThan(healthy));
            foreach (int caught in new[]
                     {
                         Chase("shaken and out of ammunition", "tank-squad", 6, seed, Runners(field, 45).Select(WithoutRounds).ToList()).Prisoners,
                         Chase("starving", "tank-squad", 6, seed, Runners(field, 45, 6)).Prisoners, Chase("routing", "tank-squad", 6, seed, Runners(field, 20)).Prisoners,
                     })
                Assert.That(caught, Is.GreaterThan(100).And.GreaterThan(healthy));
            foreach (double morale in new[] { 100.0, 20 })
                Assert.That(Chase("morale " + morale, "rifle-section", 16, seed, Runners(field, morale)), Is.EqualTo((0, 0)), "nobody is upon them");
        }
        field.Rules.Surrender.WithinM = 0;
        Assert.That(Chase("without the rule", "tank-squad", 6, 1, Runners(field, 20)).Prisoners, Is.Zero);
    }

    /// <summary>One section, pinned down 60 m from an enemy: why it gives up in the first beat, or null.</summary>
    [Test]
    public void OnlyWhoHasLostHeart_AndHasNeitherHelpNorAWayOut_Surrenders()
    {
        var field = new ClashTestField().InWholeBeats();
        SupplyTests.AddTruck(field, "armed-tanker", 10, "tanker-tank", "coaxial-machine-gun", "machine-gun-belts");
        string? Why(double morale, string enemy = "tank-squad", double hungryDays = 0, bool outOfAmmo = false, double enemyAtM = -60, string? help = null, bool redRuns = false)
        {
            var terrain = field.Terrain(1);
            var at = terrain.CrestM;
            var weak = Runners(field, morale, hungryDays)[0] with { Id = 101, PositionM = at, FacingDeg = 180, Suppression = 100 };
            if (outOfAmmo)
                weak = WithoutRounds(weak);
            var weaks = new List<GroupState> { weak };
            if (help != null)
                weaks.Add(GroupState.Fresh(102, field.Data.GroundGroups[help], 1, at + new Vec2d(0, 40), 180, 0, field.Runner) with { Ammo = new Dictionary<string, int> { [ClashRunner.Fuel] = 0 } });
            var strong = new[] { GroupState.Fresh(1, field.Data.GroundGroups[enemy], 1, at + new Vec2d(enemyAtM, 0), 0, 0, field.Runner) };
            var one = new ClashSide("Strong", ClashPlan.Hold, new Vec2d(0, at.Y), strong);
            var home = new Vec2d(terrain.LengthM, at.Y);
            var other = new ClashSide("Weak", ClashPlan.Withdraw, home, weaks);
            var report = field.Runner.Run(new ClashSetup(1, 0, terrain, 1.225, at, redRuns ? new[] { other, one } : new[] { one, other }) { HasObjective = false });
            return report.Events.OfType<GroupLaidDownArms>().FirstOrDefault(e => e.Beat == 0 && e.GroupId == 101)?.Reason;
        }
        const string Heart = "its will to fight is gone", Starving = "it is starving", CutOff = "it is cut off", OutOfAmmo = "it is out of ammunition";
        Assert.That(Why(20), Is.EqualTo(Heart));
        Assert.That(Why(20, redRuns: true), Is.EqualTo(Heart), "either side");
        Assert.That(Why(20, enemy: "rifle-section"), Is.EqualTo(Heart), "to people on foot as well");
        Assert.That(Why(20, enemy: "rifle-section", help: "tank-squad"), Is.Null, "steady tanks are with it");
        Assert.That(Why(20, enemy: "rifle-section", help: "armed-tanker"), Is.EqualTo(Heart), "a support vehicle is no help, also with a gun");
        Assert.That(Why(20, enemy: "armed-tanker"), Is.Null, "and takes nobody prisoner");
        Assert.That(Why(20, enemy: "supply-column"), Is.Null, "nobody surrenders to a truck");
        Assert.That(Why(20, enemyAtM: -400), Is.Null, "too far");
        Assert.That(Why(55, hungryDays: 3), Is.EqualTo(Starving));
        Assert.That(Why(55, outOfAmmo: true), Is.EqualTo(OutOfAmmo));
        Assert.That(Why(55, enemyAtM: 60), Is.EqualTo(CutOff), "the enemy is on its way home");
        Assert.That(Why(55), Is.Null, "the way home is open");
        Assert.That(Why(100, hungryDays: 6, outOfAmmo: true), Is.Null, "it has not lost heart");
    }

    [Test]
    public void WhoHasSurrendered_IsLeftAlone_AndDoesNothingMore()
    {
        var field = new ClashTestField();
        var sides = new HashSet<int>();
        for (int seed = 1; seed <= 8; seed++)
            foreach (var setup in new[] { field.Attack(seed, ClashPlan.Frontal), field.Meeting(seed) })
            {
                var report = field.Runner.Run(setup);
                foreach (var (gave, index) in report.Events.Select((e, i) => (e as GroupLaidDownArms, i)).Where(e => e.Item1 != null))
                {
                    int id = gave!.GroupId, side = report.Sides[0].End.Any(g => g.Id == id) ? 0 : 1;
                    sides.Add(side);
                    Assert.That(report.Sides[1 - side].End.Select(g => g.Id), Does.Contain(gave.ToGroupId));
                    var end = report.Sides[side].End.Single(g => g.Id == id);
                    Assert.That((end.Surrendered, end.Withdrawn), Is.EqualTo((true, true)));
                    Assert.That(report.Events.Skip(index + 1).Where(e => e is MemberHit h && (h.GroupId == id || h.ByGroupId == id) || e is GroupMoved m && m.GroupId == id
                        || e is GroupFired f && (f.GroupId == id || f.TargetId == id) || e is GroupLaidDownArms l && l.GroupId == id || e is GroupLeft w && w.GroupId == id), Is.Empty, $"seed {seed}, group {id}");
                }
                Assert.That(report.Sides.Sum(s => s.End.Count(g => g.Surrendered)), Is.EqualTo(report.Events.OfType<GroupLaidDownArms>().Count()));
            }
        Assert.That(sides, Is.EquivalentTo(new[] { 0, 1 }), "it happens to both sides");
    }

    [Test]
    public void WhenTheBattleIsOver_TheWinnersAreFreed_AndTheOthersStayPrisoners_WithTheirCrews()
    {
        var field = new ClashTestField();
        static GroupState Gave(GroupState g) => g with { Surrendered = true, Withdrawn = true };
        // Red wins. Of Red a section had surrendered, and one of an army that has left; of Blue a section and a tank squad.
        var battle = Battle(field, GroundBattleType.SearchAndDestroy, ArmyPosture.Attack, ArmyPosture.Defend, Groups(field, "rifle-section", 6), Groups(field, "rifle-section", 1).Concat(Groups(field, "tank-squad", 1).Select(g => g with { Id = 2 })).ToList());
        battle.Join(field.Runner, 0, "Red scouts", Groups(field, "rifle-section", 2), ArmyPosture.Attack, 180, battle.WindowOpens);
        BattleArmy red = battle.Armies[0], blue = battle.Armies[1], scouts = battle.Armies[2];
        red.Groups[0] = Gave(red.Groups[0]);
        scouts.Groups = scouts.Groups.Select((g, i) => i == 0 ? Gave(g) with { Members = new[] { new GroupMembers(g.Members[0].DesignId, GroundCondition.NoEffect, 9), new GroupMembers(g.Members[0].DesignId, GroundCondition.Out | GroundCondition.CarriedOff, 1) } } : g).ToList();
        scouts.Gone = true;
        blue.Groups = blue.Groups.Select(Gave).ToList();
        Assert.That(battle.Prisoners(1, field.Runner), Is.Zero, "not before it is decided");
        int crews = GroundArmyUpkeep.SoldiersIn(blue.Groups.Skip(1), field.Data);
        Assert.That(crews, Is.GreaterThan(blue.Groups[1].Members.Sum(m => m.Count)), "more than one in a tank");

        // It keeps through a save.
        battle = JsonConvert.DeserializeObject<GroundBattle>(JsonConvert.SerializeObject(battle))!;
        (red, blue, scouts) = (battle.Armies[0], battle.Armies[1], battle.Armies[2]);
        field.Fight(battle);
        Assert.That((battle.Over, battle.Winner), Is.EqualTo((true, (int?)0)));
        Assert.That((battle.Prisoners(0, field.Runner), battle.Prisoners(1, field.Runner)), Is.EqualTo((0, 10 + crews)));
        Assert.That(battle.Notes[^1].Text, Does.Contain($"{10 + crews} of Blue were taken prisoner.").And.Contain("19 of Red who had surrendered are free again."));
        Assert.That(battle.TakeHome(blue, field.Runner), Is.Empty, "neither the people nor their tanks");
        Assert.That(red.Groups.Any(g => g.Surrendered), Is.False);
        Assert.That(red.Groups, Has.Count.EqualTo(7), "with those whose own army has gone");
        Assert.That(battle.TakeHome(red, field.Runner).Sum(g => g.Members.Sum(m => m.Count)), Is.EqualTo(69), "the wounded man went home before");
        Assert.That(battle.TakeHome(scouts, field.Runner).Sum(g => g.Members.Where(m => (m.Condition & GroundCondition.CarriedOff) == 0).Sum(m => m.Count)), Is.InRange(10, 11));
    }

    /// <summary>Two armies that wait for each other: a quiet day gives everybody heart, but those who starve no more than the floor of hunger.</summary>
    [Test]
    public void AQuietDayInABattle_LiftsNobodyWhoStarves_AboveTheFloorOfHunger()
    {
        var field = new ClashTestField();
        double floor = field.Data.GroundCombatRules[CoreIds.GroundCombatRules].Battle!.HungerMoraleFloor;
        (double Clash, double Night) Rests(double morale, double hungryDays)
        {
            var battle = Battle(field, GroundBattleType.Objective, ArmyPosture.Defend, ArmyPosture.Defend, Groups(field, "rifle-section", 4), Runners(field, morale, hungryDays).Take(4).ToList());
            var report = Clash(field, battle);
            Assert.That(report.Events.OfType<GroupFired>(), Is.Empty);
            battle.OpenWindow(field.Runner);
            return (report.Sides[1].End.Max(g => g.Morale), battle.Armies[1].Groups.Max(g => g.Morale));
        }
        Assert.That(Rests(38, 0).Clash, Is.GreaterThan(floor + 20), "who has eaten gets well");
        Assert.That(Rests(38, 9), Is.EqualTo((floor, floor)), "neither by day nor by night");
        Assert.That(Rests(70, 9), Is.EqualTo((70.0, 70.0)), "what it has it keeps");
    }

    static void AddMixed(ClashTestField field) => field.Data.GroundGroups["mixed"] = new() { UniqueID = "mixed", Name = "mixed", Members = { ["rifle-soldier"] = 8, ["fuel-truck"] = 1 } };

    /// <summary>Twelve groups with a tanker each run from tanks. Whether the men, their truck or both are caught, each is where it should be afterwards.</summary>
    [Test]
    public void AGroupAndItsTrucks_SurrenderEachOnTheirOwn_AndOnlyThoseWhoDidAreTaken()
    {
        var field = new ClashTestField();
        AddMixed(field);
        var seen = new HashSet<(bool Men, bool Trucks)>();
        foreach (double morale in new[] { 100.0, 45 })
            for (int seed = 1; seed <= 4; seed++)
            {
                var runners = Groups(field, "mixed", 12, morale).Select(g => g with { Mood = morale < 60 ? GroupMood.Shaken : GroupMood.Steady }).ToList();
                var battle = Battle(field, GroundBattleType.Pursuit, ArmyPosture.Attack, ArmyPosture.Withdraw, Groups(field, "tank-squad", 6), runners, seed);
                var report = Clash(field, battle);
                var after = battle.Armies[1].Groups;
                Assert.That(after.Select(g => g.TrucksOf), Is.All.Null);
                Assert.That(after.Sum(g => g.Members.Sum(m => m.Count)), Is.EqualTo(12 * 9), "nobody is lost or doubled");
                Assert.That(battle.Prisoners(1, field.Runner), Is.EqualTo(GroundArmyUpkeep.SoldiersIn(report.Sides[1].End.Where(g => g.Surrendered), field.Data)));
                static bool Lives(GroupState g) => g.Members.Any(m => (m.Condition & GroundCondition.Out) == 0);
                foreach (var trucks in report.Sides[1].End.Where(g => g.TrucksOf != null))
                {
                    var men = report.Sides[1].End.Single(g => g.Id == trucks.TrucksOf);
                    if (!Lives(men) || !Lives(trucks))
                        continue;
                    seen.Add((men.Surrendered, trucks.Surrendered));
                    Assert.That(after.Single(g => g.Id == men.Id).Surrendered, Is.EqualTo(men.Surrendered));
                    Assert.That(after.SingleOrDefault(g => g.Id == trucks.Id)?.Surrendered, Is.EqualTo(men.Surrendered == trucks.Surrendered ? null : trucks.Surrendered));
                }
            }
        TestContext.Out.WriteLine(string.Join(", ", seen));
        Assert.That(seen.Any(s => s.Men != s.Trucks), Is.True, "one without the other happens");
    }

    /// <summary>Red's men, or their truck, were taken on an earlier day. The rest fights on, and they are one group again when Red has won.</summary>
    [TestCase(true)]
    [TestCase(false)]
    public void AGroupAndItsTrucks_WhereOneSurrendered_GoOnApart_AndAreOneAgainWhenFreed(bool men)
    {
        var field = new ClashTestField();
        AddMixed(field);
        var battle = Battle(field, GroundBattleType.SearchAndDestroy, ArmyPosture.Attack, ArmyPosture.Defend, Groups(field, "tank-squad", 6).Concat(Groups(field, "mixed", 1).Select(g => g with { Id = 7 })).ToList(), Groups(field, "rifle-section", 2));
        var red = battle.Armies[0];
        var (fighters, trucks) = SupportTrucks.Split(red.Groups[6], field.Runner)!.Value;
        static GroupState Gave(GroupState g) => g with { Surrendered = true, Withdrawn = true };
        Assert.That(SupportTrucks.Parted(men ? Gave(fighters) : fighters, men ? trucks : Gave(trucks)), Is.True);
        Assert.That(SupportTrucks.Parted(Gave(fighters), Gave(trucks)), Is.False);
        Assert.That(SupportTrucks.Rejoin(Gave(fighters), Gave(trucks)).Surrendered, Is.True);
        red.Groups[6] = men ? Gave(fighters) : fighters;
        red.Groups.Add((men ? trucks : Gave(trucks)) with { TrucksOf = null });
        // It keeps through a save.
        battle = JsonConvert.DeserializeObject<GroundBattle>(JsonConvert.SerializeObject(battle))!;
        field.Fight(battle);
        Assert.That((battle.Over, battle.Winner), Is.EqualTo((true, (int?)0)));
        int free = men ? trucks.Id : fighters.Id, taken = men ? fighters.Id : trucks.Id;
        Assert.That(battle.Reports[0].Sides[0].Start.Select(g => g.Id), Does.Contain(free).And.Not.Contain(taken));
        Assert.That(battle.Notes[^1].Text, Does.Contain("of Red who had surrendered are free again."));
        var whole = battle.Armies[0].Groups.Single(g => g.GroupDesignId == "mixed");
        Assert.That((whole.Id, whole.Surrendered, whole.Members.Sum(m => m.Count)), Is.EqualTo((fighters.Id, false, 9)));
    }

    // ----- older data and saves -----

    [Test]
    public void ABattleOfASaveFromBefore_IsForAnObjective_AndGoesOnAsItBegan()
    {
        var field = new ClashTestField();
        var battle = field.Battle(1);
        var old = JObject.Parse(JsonConvert.SerializeObject(battle));
        Assert.That(old.Remove(nameof(GroundBattle.Type)) && old.Remove(nameof(GroundBattle.CaughtSide)), Is.True);
        foreach (var army in old[nameof(GroundBattle.Armies)]!)
            Assert.That(((JObject)army).Remove(nameof(BattleArmy.Caught)), Is.True);
        var loaded = old.ToObject<GroundBattle>()!;
        Assert.That((loaded.Type, loaded.HasObjective), Is.EqualTo((GroundBattleType.Objective, true)));
        loaded.OpenWindow(field.Runner);
        Assert.That(loaded.Armies.Select(a => a.Plan), Has.All.EqualTo(ClashPlan.Frontal));

        // And one of the new types stays what it is.
        battle = Battle(field, GroundBattleType.Pursuit, ArmyPosture.Attack, ArmyPosture.Withdraw);
        loaded = JsonConvert.DeserializeObject<GroundBattle>(JsonConvert.SerializeObject(battle))!;
        Assert.That((loaded.Type, loaded.CaughtSide, loaded.Armies[1].Caught), Is.EqualTo((GroundBattleType.Pursuit, (int?)1, true)));
    }

    [Test]
    public void RulesFromBeforeThereWereTypes_GetTheNumbersOfTheGameData()
    {
        var field = new ClashTestField();
        var battle = JObject.FromObject(new GroundBattleRulesBlueprint());
        Assert.That(battle.Remove(nameof(GroundBattleRulesBlueprint.Types)), Is.True);
        Assert.That(JsonConvert.SerializeObject(battle.ToObject<GroundBattleRulesBlueprint>()!.Types), Is.EqualTo(JsonConvert.SerializeObject(Types(field))));
        Assert.That(JsonConvert.SerializeObject(new GroundClashRulesBlueprint().Search), Is.EqualTo(JsonConvert.SerializeObject(field.Rules.Search)));
        Assert.That(JsonConvert.SerializeObject(new GroundClashRulesBlueprint().Surrender), Is.EqualTo(JsonConvert.SerializeObject(field.Rules.Surrender)));
        // A group of a save from before has no word of it, and neither has one that never surrendered.
        Assert.That(JsonConvert.SerializeObject(Groups(field, "rifle-section", 1)), Does.Not.Contain(nameof(GroupState.Surrendered)));
    }
}
