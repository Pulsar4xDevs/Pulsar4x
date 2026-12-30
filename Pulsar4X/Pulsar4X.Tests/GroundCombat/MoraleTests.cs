using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>What losses, fire and neighbours do to a group's morale, how groups shake, rout, rally and break, and when an army has had enough.</summary>
[TestFixture]
public class MoraleTests
{
    static bool Armed(GroupState g) => g.GroupDesignId != "supply-column";

    [Test]
    public void TheSameLosses_AllAtOnce_CostFarMoreMoraleThanOneByOne()
    {
        var rules = new ClashTestField(coarse: true).Rules;
        double atOnce = ClashState.MoraleOfLosses(0.4, rules), slowly = 4 * ClashState.MoraleOfLosses(0.1, rules);
        TestContext.Out.WriteLine(FormattableString.Invariant($"4 of 10 lost: {atOnce:0} at once, {slowly:0} one by one"));
        Assert.That(atOnce, Is.GreaterThan(1.5 * slowly));
        Assert.That(100 - atOnce, Is.LessThan(rules.RoutsBelow), "a fresh section that loses four men in one beat routs");
        Assert.That(100 - ClashState.MoraleOfLosses(0.1, rules), Is.GreaterThan(rules.ShakenBelow), "one man lost does not even shake it");
    }

    [Test]
    public void FireFromBehind_CostsMoreMoraleThanTheSameFireFromInFront()
    {
        // Without losses or suppression only the direction of the fire is left.
        var field = new ClashTestField(coarse: true);
        field.Rules.Beats = 1;
        // Everyone is seen, and shot at, at once.
        field.Rules.SpotRangeM = 1e6;
        field.Rules.MoralePerLoss = field.Rules.MoraleShock = 0;
        field.Rules.MoralePerPinnedBeat = field.Rules.MoralePerSuppressedBeat = 0;
        double Lost(bool fromBehind)
        {
            var side = field.Runner.Run(ClashTests.FiringLine(field, 1, 0, fromBehind)).Sides[1];
            return side.Start.Zip(side.End).Average(g => g.First.Morale - g.Second.Morale);
        }
        double front = Lost(false), behind = Lost(true);
        TestContext.Out.WriteLine(FormattableString.Invariant($"morale lost in a beat: {front:0.00} from in front, {behind:0.00} from behind"));
        Assert.That(behind, Is.GreaterThan(front + 1));
    }

    [Test]
    public void GroupsShake_Rout_AndSomeRally_WhoeverRunsDoesNotFire_AndTheBrokenNeverComeBack()
    {
        var field = new ClashTestField();
        int shaken = 0, routed = 0, rallied = 0, broken = 0;
        for (int seed = 1; seed <= 40; seed++)
        {
            var report = field.Runner.Run(field.Meeting(seed));
            var mood = report.Sides.SelectMany(s => s.Start).ToDictionary(g => g.Id, g => g.Mood);
            foreach (var e in report.Events)
                switch (e)
                {
                    case GroupFired x:
                        Assert.That(mood[x.GroupId], Is.LessThan(GroupMood.Routing), "who runs does not fire");
                        break;
                    case GroupPressed x when x.Mood != mood[x.GroupId]:
                        Assert.That(mood[x.GroupId], Is.Not.EqualTo(GroupMood.Broken), "broken for good");
                        if (mood[x.GroupId] == GroupMood.Routing && x.Mood == GroupMood.Shaken)
                        {
                            rallied++;
                            Assert.That(x.Morale, Is.GreaterThanOrEqualTo(field.Rules.RalliesAt));
                        }
                        else if (x.Mood == GroupMood.Shaken)
                            shaken++;
                        else if (x.Mood == GroupMood.Routing)
                            routed++;
                        else if (x.Mood == GroupMood.Broken)
                            broken++;
                        mood[x.GroupId] = x.Mood;
                        break;
                }
            foreach (var g in report.Sides.SelectMany(s => s.End))
                Assert.That(g.Mood, Is.EqualTo(mood[g.Id]), "the closing state keeps it for the next clash");
        }
        TestContext.Out.WriteLine($"in 40 even fights: {shaken} shaken, {routed} routed, {rallied} rallied, {broken} broken");
        Assert.That(new[] { shaken, routed, rallied, broken }, Is.All.GreaterThan(10));
    }

    [Test]
    public void ARoutNearby_SpreadsToItsNeighbours()
    {
        // One beat before anyone is in range. The section at one end of the line runs; its neighbours stand 160 m apart.
        var field = new ClashTestField(coarse: true);
        field.Rules.Beats = 1;
        var setup = field.Meeting(1);
        ClashSide Shaky(ClashSide side, GroupMood first) => side with
        {
            Groups = side.Groups.Select(g => g with { Morale = 31, Mood = g.Id == 1 ? first : GroupMood.Shaken }).ToList(),
        };
        Dictionary<int, GroupState> End(GroupMood first)
            => field.Runner.Run(setup with { Sides = new[] { Shaky(setup.Sides[0], first), setup.Sides[1] } }).Sides[0].End.ToDictionary(g => g.Id);
        var (calm, rout) = (End(GroupMood.Shaken), End(GroupMood.Routing));
        Assert.That(calm[2].Morale - rout[2].Morale, Is.EqualTo(field.Rules.MoralePerRoutingNeighbour).Within(1e-9));
        Assert.That(calm[2].Mood, Is.EqualTo(GroupMood.Shaken));
        Assert.That(rout[2].Mood, Is.EqualTo(GroupMood.Routing), "it runs too");
        Assert.That(rout[6].Morale, Is.EqualTo(calm[6].Morale), "too far away");
    }

    [Test]
    public void AnArmyWithdraws_WhenItsFightingMoraleIsGone_NotBefore()
    {
        // In steps an army can give up within a beat, and the report has the morale of all only at the end of one.
        var field = new ClashTestField().InWholeBeats();
        int withdrew = 0;
        for (int seed = 1; seed <= 40; seed++)
        {
            var report = field.Runner.Run(field.Meeting(seed));
            for (int side = 0; side < 2; side++)
            {
                var armed = report.Sides[side].Start.Where(Armed).ToDictionary(g => g.Id, g => (g.Morale, g.Mood));
                var gone = new HashSet<int>();
                double Average() => armed.Values.Average(g => g.Mood >= GroupMood.Routing ? 0 : g.Morale);
                foreach (var beat in report.Events.GroupBy(e => e.Beat).Where(b => report.Sides[side].WithdrewBeat is not { } w || b.Key <= w))
                {
                    foreach (var x in beat.OfType<GroupPressed>().Where(x => armed.ContainsKey(x.GroupId) && !gone.Contains(x.GroupId)))
                        armed[x.GroupId] = (x.Morale, x.Mood);
                    // One that has no weapon left goes too, whatever its morale.
                    foreach (var x in beat.OfType<GroupWithdrew>().Where(x => armed.ContainsKey(x.GroupId) && x.Reason != "the army withdraws"))
                    {
                        armed[x.GroupId] = (0, GroupMood.Broken);
                        gone.Add(x.GroupId);
                    }
                    // So does one that surrenders, even if it was only shaken when it was cut off.
                    foreach (var x in beat.OfType<GroupLaidDownArms>().Where(x => armed.ContainsKey(x.GroupId)))
                    {
                        armed[x.GroupId] = (0, GroupMood.Broken);
                        gone.Add(x.GroupId);
                    }
                    if (beat.Key == report.Sides[side].WithdrewBeat)
                    {
                        withdrew++;
                        Assert.That(Average(), Is.LessThan(field.Rules.ArmyWithdrawsBelowMorale));
                        Assert.That(armed.Values.Count(g => g.Mood >= GroupMood.Routing), Is.GreaterThanOrEqualTo(armed.Count / 3), "many of its groups no longer fight");
                    }
                    else
                    {
                        Assert.That(Average(), Is.GreaterThanOrEqualTo(field.Rules.ArmyWithdrawsBelowMorale).Within(1e-9));
                    }
                }
            }
        }
        Assert.That(withdrew, Is.GreaterThan(5));
    }

    [Test]
    public void MoraleComesAlongIntoAClash()
    {
        var field = new ClashTestField();
        field.Rules.Beats = 1;
        var setup = field.Meeting(1);
        setup = setup with
        {
            Sides = new[]
            {
                setup.Sides[0] with { Groups = setup.Sides[0].Groups.Select(g => g with { Morale = 40, Mood = GroupMood.Shaken }).ToList() },
                setup.Sides[1],
            },
        };
        var end = field.Runner.Run(setup).Sides;
        Assert.That(end[0].End.Select(g => g.Mood), Is.All.EqualTo(GroupMood.Shaken));
        Assert.That(end[0].End.Select(g => g.Morale), Is.All.InRange(40, 45), "a quiet beat");
        Assert.That(end[0].End.Where(Armed).Select(g => g.PositionM), Is.EqualTo(end[0].Start.Where(Armed).Select(g => g.PositionM)), "shaken groups do not go forward");
        Assert.That(end[1].End.Select(g => g.Mood), Is.All.EqualTo(GroupMood.Steady));
    }
}
