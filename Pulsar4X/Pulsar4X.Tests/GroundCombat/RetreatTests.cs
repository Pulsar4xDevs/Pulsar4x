using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Whoever gives up the fight or runs goes back towards the edge its own side came over, and so the two sides go opposite ways.</summary>
[TestFixture]
public class RetreatTests
{
    /// <summary>
    /// Every step back in a clash, as metres nearer to the edge its army came over: along the way from there to the objective, so that a way
    /// round an enemy counts as well. One that is as far back as its edge already, as supply columns often are, goes along it to the place where
    /// its army leaves: for that, as metres nearer to that place.
    /// </summary>
    static List<(int Side, int Group, int Beat, bool Runs, double HomewardsM, Vec2d Step, Vec2d FromM)> StepsBack(ClashReport report, Func<int, Vec2d> homeOf)
    {
        var sideOf = report.Sides.SelectMany((s, i) => s.Start.Select(g => (g.Id, Side: i))).ToDictionary(g => g.Id, g => g.Side);
        var doing = new Dictionary<int, GroupAction>();
        var steps = new List<(int, int, int, bool, double, Vec2d, Vec2d)>();
        foreach (var e in report.Events)
            if (e is GroupActed acted)
                doing[acted.GroupId] = acted.Action;
            else if (e is GroupMoved moved && moved.FromM != moved.ToM && doing.GetValueOrDefault(moved.GroupId) is GroupAction.Withdraw or GroupAction.Rout)
            {
                Vec2d home = homeOf(moved.GroupId), back = home - report.ObjectiveM, step = moved.ToM - moved.FromM, from = moved.FromM - report.ObjectiveM;
                bool atTheEdge = (from.X * back.X + from.Y * back.Y) / back.Length >= back.Length - 1;
                double homewards = atTheEdge ? (home - moved.FromM).Length - (home - moved.ToM).Length : (step.X * back.X + step.Y * back.Y) / back.Length;
                steps.Add((sideOf[moved.GroupId], moved.GroupId, e.Beat, doing[moved.GroupId] == GroupAction.Rout, homewards, step, moved.FromM));
            }
        return steps;
    }

    [Test]
    public void WhoWithdrawsOrRuns_GoesTowardsTheEdgeOfItsOwnSide_AlsoFromBehindTheEnemy()
    {
        var field = new ClashTestField();
        int[] withdrew = new int[2], ran = new int[2];
        int fromBehind = 0;
        for (int seed = 1; seed <= 60; seed++)
            foreach (var setup in new[] { field.Attack(seed, ClashPlan.Frontal), field.Attack(seed, ClashPlan.PinAndFlank), field.Meeting(seed) })
            {
                var report = field.Runner.Run(setup);
                foreach (var step in StepsBack(report, id => setup.Sides[id > 100 ? 1 : 0].HomeM))
                {
                    // Where the ridge is far to the west, Red's trucks start behind the edge of the map, and go home by coming onto it.
                    if (step.FromM.X < 0)
                        continue;
                    Assert.That(step.HomewardsM, Is.GreaterThan(-1), $"seed {seed}, {setup.Sides[0].Plan}: {step}");
                    // Red came from the west and Blue from the east.
                    Assert.That(step.Side == 0 ? step.Step.X : -step.Step.X, Is.LessThan(1), $"seed {seed}, {setup.Sides[0].Plan}: {step}");
                    (step.Runs ? ran : withdrew)[step.Side]++;
                    if (step.Side == 0 && !step.Runs && step.FromM.X > setup.ObjectiveM.X + 200)
                        fromBehind++;
                }
            }
        TestContext.Out.WriteLine($"beats in which a group fell back: Red {withdrew[0]}, Blue {withdrew[1]}; ran: Red {ran[0]}, Blue {ran[1]}; {fromBehind} of Red's from beyond the objective");
        Assert.That(withdrew.Concat(ran).Append(fromBehind), Has.All.GreaterThan(0), "both sides do both, and some who had gone round the enemy give up");
    }

    /// <summary>A battle of days on a slant, with an army that comes later over a third edge: each goes back the way it came.</summary>
    [Test]
    public void EachArmyOfABattle_GoesBackOverTheEdgeItCameBy()
    {
        var field = new ClashTestField();
        var back = new HashSet<int>();
        for (int seed = 1; seed <= 12; seed++)
        {
            var battle = field.Battle(seed);
            battle.Armies.Clear();
            battle.Join(field.Runner, 0, "Red army", field.Force(1, battle.ObjectiveM, true, 0), ArmyPosture.Attack, 135, ClashTestField.Contact, 250);
            battle.Join(field.Runner, 1, "Blue army", field.Force(1, battle.ObjectiveM, false, 0), ArmyPosture.Attack, -45, ClashTestField.Contact, 250);
            battle.Join(field.Runner, 0, "Red relief", field.Force(1, battle.ObjectiveM, true, 0), ArmyPosture.Attack, 200, ClashTestField.Contact.AddDays(1).AddMinutes(61), 250);
            field.Fight(battle, most: 4);
            foreach (var report in battle.Reports)
                foreach (var step in StepsBack(report, id => battle.HomeOf(battle.Armies.Single(a => a.Number == id / 1000), field.Rules)))
                {
                    Assert.That(step.HomewardsM, Is.GreaterThan(-1), $"seed {seed}, clash {report.ClashIndex + 1}: {step}");
                    back.Add(step.Group / 1000);
                }
        }
        Assert.That(back, Is.EquivalentTo(new[] { 1, 2, 3 }), "all three have groups that fall back");
    }
}
