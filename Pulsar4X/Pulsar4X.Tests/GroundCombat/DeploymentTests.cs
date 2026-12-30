using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Extensions;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Where armies stand when they come to a battle: never on top of the enemy, whichever ways they came. Landings are in <see cref="SeaTransportTests"/>.</summary>
[TestFixture]
[NonParallelizable]
public class DeploymentTests
{
    static readonly Dictionary<string, int> Company = new() { ["rifle-section"] = 6, ["tank-squad"] = 3, ["supply-column"] = 1 };

    byte[] _start = Array.Empty<byte>(), _realPace = Array.Empty<byte>();

    [OneTimeSetUp]
    public void ThreeColonies() => (_start, _realPace) = (ArmyTests.NewWorld(), ArmyTests.NewWorld(marchKmPerDay: null));

    static double Between(double a, double b) => Math.Abs(Math.IEEERemainder(a - b, 360));
    static GroundBattleRulesBlueprint RulesOf(ClashTestField field) => field.Data.GroundCombatRules[CoreIds.GroundCombatRules].Battle!;

    // ----- two armies that begin a battle -----

    static Entity Put(ArmyTests.World world, string of, string name, RoutePoint at, ArmyPosture posture, Dictionary<string, int>? groups = null)
        => GroundArmies.Place(world.Colony(of).FactionOwnerID, world.Colony(of).Need<ColonyInfoDB>().PlanetEntity, at, name, groups ?? Company, posture, world.Colony(of).Id);

    static (GroundBattle Battle, BattleArmy Red, BattleArmy Blue) Meet(ArmyTests.World world)
    {
        for (int i = 0; i < 24 * 20 && world.Battles.Count == 0; i++)
            world.Run(TimeSpan.FromHours(1));
        var battle = world.Battles.Single();
        BattleArmy red = battle.Armies.Single(a => a.Name == "Red army"), blue = battle.Armies.Single(a => a.Name == "Blue army");
        TestContext.Out.WriteLine(FormattableString.Invariant($"Red from {red.FromDeg:0}, Blue from {blue.FromDeg:0}, {battle.GapM(red):0} m apart"));
        Assert.That(battle.GapM(red), Is.GreaterThanOrEqualTo(GroundArmies.RulesOf(world.Game).LeastDeploymentGapM));
        foreach (var (army, enemy) in new[] { (red, blue), (blue, red) })
        {
            Vec2d own = Middle(army), other = Middle(enemy);
            Assert.That(Between(army.Groups[0].FacingDeg, Math.Atan2(other.Y - own.Y, other.X - own.X) * 180 / Math.PI), Is.LessThan(60), $"{army.Name} faces the enemy");
        }
        return (battle, red, blue);
    }

    static Vec2d Middle(BattleArmy army) => army.Groups.Aggregate(Vec2d.Zero, (sum, g) => sum + g.PositionM) * (1.0 / army.Groups.Count);

    /// <summary>
    /// Battle 657 of the save groundTest1: both marched north, and the fast one caught the slow one. They stood on the south edge, 75 m from each other. Now it is a pursuit: the one that was
    /// caught begins in the middle.
    /// </summary>
    [TestCase(true)]
    [TestCase(false)]
    public void OneCaughtFromBehind_StartsInTheMiddle_WithThePursuerAtItsEdge(bool redCatches)
    {
        var world = new ArmyTests.World(_realPace);
        Dictionary<string, int> tanks = new() { ["tank-squad"] = 6 }, foot = new() { ["rifle-section"] = 20 };
        RoutePoint south = new(2.8, 21), ahead = new(4, 21), goal = new(8, 21);
        var red = Put(world, "Red home", "Red army", redCatches ? south : ahead, ArmyPosture.Attack, redCatches ? tanks : foot);
        var blue = Put(world, "Blue home", "Blue army", redCatches ? ahead : south, ArmyPosture.Defend, redCatches ? foot : tanks);
        Assert.That(GroundArmies.March(red, goal) && GroundArmies.March(blue, goal), Is.True);
        var (battle, redArmy, blueArmy) = Meet(world);
        var (behind, caught) = redCatches ? (redArmy, blueArmy) : (blueArmy, redArmy);
        Assert.That(Between(behind.FromDeg, -90), Is.LessThan(5), "from the south, as it marched");
        Assert.That(Between(caught.FromDeg, 90), Is.LessThan(5), "and it leaves in the north");
        Assert.That((battle.Type, caught.Caught, behind.Caught), Is.EqualTo((GroundBattleType.Pursuit, true, false)));
        Assert.That(battle.Armies.SelectMany(a => a.Groups).Select(g => g.DugIn), Is.All.Zero, "both were on the march");
        Assert.That(behind.Groups.Max(g => g.PositionM.Y), Is.LessThan(500), "at the edge");
        Assert.That(caught.Groups.Select(g => g.PositionM.Y - battle.ObjectiveM.Y), Has.All.InRange(-300, 1000), "in the middle and behind it");
        Assert.That(battle.GapM(redArmy), Is.GreaterThan(2000));
    }

    /// <summary>The same with a beaten army on foot: those whom the tanks overrun leave it, and are the pursuer's prisoners.</summary>
    [Test]
    public void OneOverrunInAPursuit_LeavesItsPrisonersWithTheOther()
    {
        var world = new ArmyTests.World(_realPace);
        RoutePoint goal = new(8, 21);
        var red = Put(world, "Red home", "Red army", new RoutePoint(2.8, 21), ArmyPosture.Attack, new() { ["tank-squad"] = 6 });
        var blue = Put(world, "Blue home", "Blue army", new RoutePoint(4, 21), ArmyPosture.Withdraw, new() { ["rifle-section"] = 12 });
        Assert.That(GroundArmies.March(red, goal) && GroundArmies.March(blue, goal), Is.True);
        var (battle, redArmy, blueArmy) = Meet(world);
        blueArmy.Groups = blueArmy.Groups.Select(g => g with { Morale = 20, Mood = GroupMood.Routing }).ToList();
        for (int i = 0; i < 10 && !battle.Over; i++)
            world.Run(TimeSpan.FromDays(1));
        Assert.That((battle.Over, battle.Winner), Is.EqualTo((true, (int?)redArmy.Side)));
        int caught = battle.Prisoners(blueArmy.Side, world.Game.GroundCombat.Runner);
        TestContext.Out.WriteLine(battle.Notes[^1].Text);
        Assert.That(caught, Is.GreaterThan(0));
        var held = Pulsar4X.Salvage.SalvageFactionDB.Of(world.Faction("Red home")).Prisoners;
        Assert.That(held[blue.FactionOwnerID], Is.EqualTo(caught));
        Assert.That(battle.Notes[^1].Text, Does.Contain($"{caught} of ").And.Contain("were taken prisoner."));
        int home = blue.IsValid ? blue.Need<ArmyDB>().Groups.Sum(g => g.Members.Sum(m => m.Count)) : 0;
        Assert.That(home, Is.LessThanOrEqualTo(120 - caught));
        // They are still there after a save, once.
        var loaded = new ArmyTests.World(ArmyTests.Save(world.Game));
        Assert.That(Pulsar4X.Salvage.SalvageFactionDB.Of(loaded.Faction("Red home")).Prisoners[blue.FactionOwnerID], Is.EqualTo(caught));
    }

    /// <summary>Two that march to the same place, on ways that meet there at an angle.</summary>
    [TestCase(30, 180)]
    [TestCase(-30, 180)]
    [TestCase(60, 90)]
    [TestCase(-60, 90)]
    [TestCase(110, 110)]
    [TestCase(180, 180)]
    public void TwoThatMarched_AreAtLeastSquareToEachOther(double angleDeg, double apartDeg)
    {
        var world = new ArmyTests.World(_start);
        var goal = new RoutePoint(5, 21);
        RoutePoint From(double deg) => new(goal.LatitudeDeg + 0.5 * Math.Sin(deg * Math.PI / 180), goal.LongitudeDeg + 0.5 * Math.Cos(deg * Math.PI / 180));
        var red = Put(world, "Red home", "Red army", From(180), ArmyPosture.Attack);
        var blue = Put(world, "Blue home", "Blue army", From(180 + angleDeg), ArmyPosture.Attack);
        Assert.That(GroundArmies.March(red, goal) && GroundArmies.March(blue, goal), Is.True);
        var (battle, redArmy, blueArmy) = Meet(world);
        Assert.That(battle.Type, Is.EqualTo(Math.Abs(angleDeg) <= 45 ? GroundBattleType.Pursuit : GroundBattleType.SearchAndDestroy));
        Assert.That(Between(redArmy.FromDeg, blueArmy.FromDeg), Is.EqualTo(apartDeg).Within(12));
        Assert.That(new[] { Between(redArmy.FromDeg, 180), Between(blueArmy.FromDeg, 180 + angleDeg) }.Min(), Is.LessThan(12), "one of them comes the way that it marched");
    }

    /// <summary>A garrison of vehicles, which hold the ground before their colony.</summary>
    [Test]
    public void OneThatStoodAtItsColony_HasTheAttackerInFrontOfIt()
    {
        var world = new ArmyTests.World(_start);
        Put(world, "Blue home", "Blue army", ArmyTests.BlueSite, ArmyPosture.Defend, new() { ["tank-squad"] = 6 });
        var red = Put(world, "Red home", "Red army", new RoutePoint(2, 23), ArmyPosture.Attack);
        world.Run(TimeSpan.FromHours(13));
        Assert.That(GroundArmies.March(red, ArmyTests.BlueSite), Is.True);
        var (battle, redArmy, blueArmy) = Meet(world);
        Assert.That(Between(redArmy.FromDeg, 180), Is.LessThan(5));
        Assert.That(Between(blueArmy.FromDeg, 0), Is.LessThan(5));
        Assert.That((battle.Type, battle.HasObjective), Is.EqualTo((GroundBattleType.Objective, true)), "it is about the colony");
    }

    [Test]
    public void OneThatSalliesFromItsColony_HasTheAttackerInFrontOfIt()
    {
        var world = new ArmyTests.World(_start);
        Put(world, "Blue home", "Blue army", ArmyTests.BlueSite, ArmyPosture.Attack);
        var red = Put(world, "Red home", "Red army", new RoutePoint(2, 23), ArmyPosture.Attack);
        Assert.That(GroundArmies.March(red, ArmyTests.BlueSite), Is.True);
        var (battle, redArmy, blueArmy) = Meet(world);
        Assert.That(Between(redArmy.FromDeg, 180), Is.LessThan(5));
        Assert.That(Between(blueArmy.FromDeg, 0), Is.LessThan(5));
        Assert.That((battle.Type, battle.HasObjective), Is.EqualTo((GroundBattleType.SearchAndDestroy, false)), "it is away from the colony");
    }

    /// <summary>Far from any colony one army stands, for so many hours or on its way out, and the other comes upon it.</summary>
    [TestCase(ArmyPosture.Defend, 1, false, GroundBattleType.SearchAndDestroy)]
    [TestCase(ArmyPosture.Attack, 13, false, GroundBattleType.SearchAndDestroy)]
    [TestCase(ArmyPosture.Defend, 13, false, GroundBattleType.Objective)]
    [TestCase(ArmyPosture.Withdraw, 1, true, GroundBattleType.Pursuit)]
    [TestCase(ArmyPosture.Defend, 1, true, GroundBattleType.SearchAndDestroy)]
    public void InTheOpen_TheTypeGoesByHowTheOneWhoIsFoundIs(ArmyPosture posture, double hours, bool marches, GroundBattleType type)
    {
        var world = new ArmyTests.World(_start);
        var place = new RoutePoint(5, 21);
        var blue = Put(world, "Blue home", "Blue army", place, posture);
        var red = Put(world, "Red home", "Red army", new RoutePoint(5, 20.8), ArmyPosture.Attack);
        world.Run(TimeSpan.FromHours(hours));
        Assert.That(GroundArmies.March(red, place), Is.True);
        // Across the way of the one that comes, so that neither is behind the other.
        if (marches)
            Assert.That(GroundArmies.March(blue, new RoutePoint(5, 19)), Is.True);
        var (battle, redArmy, blueArmy) = Meet(world);
        Assert.That(battle.Type, Is.EqualTo(type));
        if (type == GroundBattleType.Pursuit)
        {
            Assert.That((blueArmy.Caught, blueArmy.Posture), Is.EqualTo((true, ArmyPosture.Withdraw)), "it keeps its orders");
            Assert.That(Between(blueArmy.FromDeg, redArmy.FromDeg), Is.EqualTo(180).Within(1e-6));
        }

        // What the player is told of it.
        var kind = BattleTypes.Of(type);
        Assert.That(battle.Notes[0].Text, Does.StartWith(kind.Name).And.Contain(kind.Goal));
        var view = new GroundCombatProjector(world.Game, new GroundInteriorProjector(world.Game)).Forces(world.Colony("Red home").FactionOwnerID).Battles.Single();
        Assert.That((view.Type.Type, view.Type.Name, view.Type.Goal, view.Type.HasObjective), Is.EqualTo((type, kind.Name, kind.Goal, type == GroundBattleType.Objective)));
        world.Run(TimeSpan.FromHours(5));
        Assert.That(new GroundCombatProjector(world.Game, new GroundInteriorProjector(world.Game)).Clash(world.Colony("Red home").FactionOwnerID, view.Id, 0).Type, Is.EqualTo(view.Type));
    }

    // ----- those who come later -----

    /// <summary>From every side, before the first clash and before the second, by night and in the middle of one.</summary>
    [Test]
    public void ALaterArmy_KeepsClearOfTheEnemy_WhereverItComesFrom([Values(0, 1)] int clashes, [Values] ArmyPosture posture, [Values(0.0, 2.0)] double dugIn)
    {
        var field = new ClashTestField();
        double least = RulesOf(field).LeastDeploymentGapM;
        int turned = 0;
        for (int deg = 0; deg < 360; deg += 30)
            foreach (int side in new[] { 0, 1 })
            {
                var battle = field.Battle(1 + deg / 30);
                for (int i = 0; i < clashes; i++)
                {
                    battle.OpenWindow(field.Runner);
                    battle.CloseWindow(field.Runner);
                }
                if (battle.Over)
                    continue;
                var relief = battle.Join(field.Runner, side, "Relief", field.Force(1, battle.ObjectiveM, true, 0), posture, deg, battle.WindowOpens.AddHours(clashes == 0 ? 0 : -2), 300, dugIn);
                Assert.That(battle.GapM(relief), Is.GreaterThanOrEqualTo(least), $"side {side} from {deg}");
                battle.OpenWindow(field.Runner);
                if (!battle.Over && !relief.Gone)
                    Assert.That(battle.GapM(relief), Is.GreaterThanOrEqualTo(least), $"side {side} from {deg}, in the morning");
                turned += Between(relief.FromDeg, deg) > 1 ? 1 : 0;
            }
        TestContext.Out.WriteLine($"{turned} of 24 came another way");
        Assert.That(turned, Is.InRange(clashes == 0 && dugIn == 0 ? 1 : 0, 12), "most come the way that they marched");
    }

    [Test]
    public void AnArmyThatComesDuringAClash_EntersClearOfTheEnemy()
    {
        var field = new ClashTestField();
        double least = RulesOf(field).LeastDeploymentGapM;
        int entered = 0;
        for (int deg = 0; deg < 360; deg += 30)
            foreach (int clashes in new[] { 0, 1 })
            {
                var battle = field.Battle(1 + deg / 30);
                if (clashes > 0)
                {
                    battle.OpenWindow(field.Runner);
                    battle.CloseWindow(field.Runner);
                }
                battle.OpenWindow(field.Runner);
                if (battle.Over)
                    continue;
                battle.Join(field.Runner, 1, "Relief", field.Force(1, battle.ObjectiveM, true, 0), ArmyPosture.Attack, deg, battle.WindowOpens.AddMinutes(121), 300);
                var report = battle.CloseWindow(field.Runner);
                // Where Red's groups are, as the clash goes on, but for those with nobody left.
                var red = report.Sides[0].Start.Where(g => g.CountWithAny(GroundCondition.Out) < g.Members.Sum(m => m.Count)).ToDictionary(g => g.Id, g => g.PositionM);
                var left = report.Sides[0].Start.ToDictionary(g => g.Id, g => g.Members.Sum(m => m.Count) - g.CountWithAny(GroundCondition.Out));
                foreach (var e in report.Events)
                    switch (e)
                    {
                        case GroupMoved x when red.ContainsKey(x.GroupId): red[x.GroupId] = x.ToM; break;
                        case GroupWithdrew x: red.Remove(x.GroupId); break;
                        case MemberHit x when left.ContainsKey(x.GroupId) && (x.After & ~x.Before & GroundCondition.Out) != 0:
                            if (--left[x.GroupId] == 0)
                                red.Remove(x.GroupId);
                            break;
                        case GroupEntered x when x.GroupId / 1000 == 3:
                            entered++;
                            Assert.That(red.Values.Select(r => (r - x.AtM).Length).DefaultIfEmpty(least).Min(), Is.GreaterThanOrEqualTo(least - 1e-6), $"from {deg} in clash {clashes + 1}");
                            break;
                    }
            }
        Assert.That(entered, Is.GreaterThan(12 * 12));
    }

    [Test]
    public void OverTheEnemysOwnEdge_ItComesFromTheSide_AndFacesHim()
    {
        var field = new ClashTestField();
        var battle = field.Battle(1);
        var relief = battle.Join(field.Runner, 1, "Relief", field.Force(1, battle.ObjectiveM, true, 0), ArmyPosture.Attack, 180, battle.WindowOpens, 300);
        Assert.That(Between(relief.FromDeg, 180), Is.EqualTo(90).Within(1e-6));
        Vec2d own = Middle(relief), enemy = Middle(battle.Armies[0]);
        Assert.That(Between(relief.Groups[0].FacingDeg, Math.Atan2(enemy.Y - own.Y, enemy.X - own.X) * 180 / Math.PI), Is.LessThan(30));
        Assert.That(battle.Notes[^1].Text, Does.Contain(GroundCompass.Name(relief.FromDeg)));
    }

    [Test]
    public void OnlyOneOfTwoDefendersHoldsTheObjective()
    {
        var field = new ClashTestField();
        var terrain = field.Terrain(1);
        var battle = new GroundBattle { Seed = 1, Terrain = terrain, ObjectiveM = terrain.CrestM, SideNames = new[] { "Red", "Blue" }, WindowOpens = ClashTestField.Contact };
        foreach (int side in new[] { 0, 1 })
            battle.Join(field.Runner, side, battle.SideNames[side], field.Force(1, terrain.CrestM, true, 0), ArmyPosture.Defend, 180 * (1 - side), ClashTestField.Contact, 100, dugIn: 2);
        Assert.That(battle.GapM(battle.Armies[0]), Is.GreaterThanOrEqualTo(RulesOf(field).LeastDeploymentGapM));
        Assert.That(battle.Armies.Select(a => a.FromDeg), Is.EqualTo(new[] { 180.0, 0.0 }));
    }

    // ----- the rule -----

    [Test]
    public void HowFarApart_IsInTheGameData()
    {
        var field = new ClashTestField();
        BattleArmy FromTheNorth(double least)
        {
            RulesOf(field).LeastDeploymentGapM = least;
            var battle = field.Battle(1);
            var relief = battle.Join(field.Runner, 1, "Relief", field.Force(1, battle.ObjectiveM, true, 0), ArmyPosture.Attack, 90, battle.WindowOpens, 300);
            Assert.That(battle.GapM(relief), Is.GreaterThanOrEqualTo(least));
            return relief;
        }
        Assert.That(RulesOf(field).LeastDeploymentGapM, Is.EqualTo(1000));
        Assert.That(FromTheNorth(1000).FromDeg, Is.EqualTo(90));
        Assert.That(FromTheNorth(2800).FromDeg, Is.Not.EqualTo(90));
    }

    [Test]
    public void RulesFromBeforeThereWasThis_GetTheNumber()
    {
        var old = JObject.FromObject(new GroundBattleRulesBlueprint());
        Assert.That(old.Remove(nameof(GroundBattleRulesBlueprint.LeastDeploymentGapM)), Is.True);
        Assert.That(old.ToObject<GroundBattleRulesBlueprint>()!.LeastDeploymentGapM, Is.EqualTo(1000));
    }

    [Test]
    public void Apart_FindsTheNearestPlaceThatIsFarEnough()
    {
        var map = new ClashTestField().Terrain(1);
        var open = Enumerable.Repeat(true, map.Ground.Length).ToArray();
        var enemy = new[] { new Vec2d(3000, 3900) };
        Assert.That(map.Apart(new Vec2d(1000, 1000), open, enemy, 1000), Is.EqualTo(new Vec2d(1000, 1000)), "it is already");
        var edge = map.Apart(new Vec2d(3100, 4000), open, enemy, 1000, onEdge: true);
        Assert.That(edge.Y, Is.EqualTo(4000));
        Assert.That((edge - enemy[0]).Length, Is.InRange(1000, 1060), "no further than it has to");
        var all = map.Apart(new Vec2d(3000, 3900), open, enemy, 1e6);
        Assert.That((all - enemy[0]).Length, Is.GreaterThan(4500), "nowhere is far enough: the furthest corner");
    }
}
