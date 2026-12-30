using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>The after-action report of battles without a game round them. <see cref="ArmyTests"/> and <see cref="ShipBoardingTests"/> have those of assaults and boardings.</summary>
[TestFixture]
public class AfterActionTests
{
    const string Rifle = "rifle-soldier", Truck = "troop-truck";
    static readonly GroundCondition Fit = GroundCondition.NoEffect, Out = GroundCondition.Out, Hurt = GroundCondition.CrewHurt;

    static readonly ClashTestField Field = new(coarse: true);
    static readonly Dictionary<int, string> Armies = new() { [1] = "Red army", [2] = "Blue army" };

    static GroupState Group(int id, params GroupMembers[] members)
        => new(id, "rifle-section", 1, default, 0, members, 0, 100, 0, new Dictionary<string, int>(), GroupAction.Hold);

    static IReadOnlyList<GroundSideReport> Report(params ClashReport[] clashes) => AfterActionReport.OfBattle(clashes, new[] { "Red", "Blue" }, Armies, Field.Data);

    static ClashReport Clash(IReadOnlyList<GroupState> red, IReadOnlyList<GroupState> blue, IReadOnlyList<GroupState> redEnd, IReadOnlyList<GroupState> blueEnd, params ClashEvent[] events)
        => new(1, 0, 5, new[] { new ClashSideResult("Red", red, redEnd, null, null), new ClashSideResult("Blue", blue, blueEnd, null, null) }, events, false);

    /// <summary>Nothing is told twice and nothing is missing: who went out did so by somebody's hit or by something else that is named.</summary>
    internal static void AssertAddsUp(IReadOnlyList<GroundSideReport> report)
    {
        Assert.That(report, Has.Count.EqualTo(2));
        for (int side = 0; side < 2; side++)
        {
            foreach (var row in report[side].Groups)
            {
                Assert.That(row.Started, Is.EqualTo(row.Left + row.Out + row.CarriedOff + row.Captured), row.ToString());
                Assert.That(row.LostTo.Sum(l => l.Count), Is.EqualTo(row.Out), row.ToString());
                Assert.That(row.Weapons.Sum(w => w.Rounds), Is.EqualTo(row.Id < 0 ? 0 : row.Fired), row.ToString());
                Assert.That(new[] { row.Left, row.Out, row.CarriedOff, row.Captured, row.Hurt }, Is.All.Not.Negative);
            }
            Assert.That(report[1 - side].Groups.Sum(g => g.PeopleOut + g.VehiclesOut),
                Is.EqualTo(report[side].Groups.Sum(g => g.LostTo.Where(l => l.Name is "enemy fire" or "strikes from orbit").Sum(l => l.Count))), "what one side did is what the other suffered");
        }
    }

    [Test]
    public void EachHit_CountsForWhoFiredIt_AndNobodyElse()
    {
        string round = Field.Data.GroundRounds.Values.First(r => r.Smoke <= 0).UniqueID, smoke = Field.Data.GroundRounds.Values.First(r => r.Smoke > 0).UniqueID;
        GroupFired Fires(int from, int to, int rounds, int hits) => new(0, from, to, round, rounds, hits, 300, GroundAspect.Front, GroundExposure.Open, 800, 0);
        MemberHit Hit(int on, int by, GroundCondition before, GroundCondition after, string design = Rifle, string? with = null) => new(0, on, by, with ?? round, design, before, after);
        var red = new[] { Group(1001, new GroupMembers(Rifle, Fit, 10)), Group(1002, new GroupMembers(Rifle, Fit, 10)), Group(1003, new GroupMembers(Truck, Fit, 2)) };
        var blue = new[] { Group(2001, new GroupMembers(Rifle, Fit, 10), new GroupMembers(Truck, Fit, 1)), Group(2002, new GroupMembers(Rifle, Fit, 10)) };
        var report = Report(Clash(red, blue,
            new[] { Group(1001, new GroupMembers(Rifle, Fit, 9), new GroupMembers(Rifle, Out, 1)), Group(1002, new GroupMembers(Rifle, Fit, 8), new GroupMembers(Rifle, Out, 2)) with { Mood = GroupMood.Broken, Withdrawn = true }, red[2] },
            new[] { Group(2001, new GroupMembers(Rifle, Fit, 8), new GroupMembers(Rifle, Hurt | Out, 1), new GroupMembers(Rifle, Out, 1), new GroupMembers(Truck, Out, 1)), Group(2002, new GroupMembers(Rifle, Fit, 9), new GroupMembers(Rifle, Out, 1)) with { Withdrawn = true } },
            new GroupSpotted(0, 2001, true),
            // The first wounds a man, and the second puts the same one out.
            Fires(1001, 2001, 50, 3), Hit(2001, 1001, Fit, Fit), Hit(2001, 1001, Fit, Hurt), Hit(2001, 1001, Fit, Out, Truck),
            Fires(1002, 2001, 20, 1), Hit(2001, 1002, Hurt, Hurt | Out),
            // A shell that falls short, smoke, a strike, and a man in a wrecked truck.
            new GroupShelled(0, 1002, 2001, round, 4, 2, 900, 1001, Array.Empty<Vec2d>(), 10, 50), Hit(2001, 1002, Fit, Out), Hit(1001, 1002, Fit, Out),
            new GroupShelled(0, 1002, 2001, smoke, 7, 0, 900, null, Array.Empty<Vec2d>(), 0, 0),
            new StrikeLanded(0, new StrikeLanding(0, default, "railgun", 10, 50)), Hit(2002, -1, Fit, Out, with: ""),
            new GroupBailedOut(0, 1002, 1003, 1, default), Hit(1002, 1003, Fit, Out, with: ""),
            Fires(2001, 1002, 30, 1), Hit(1002, 2001, Fit, Out), new GroupWithdrew(0, 2002, "it has had enough")));
        AssertAddsUp(report);

        GroundGroupReport Row(int id) => report.SelectMany(s => s.Groups).Single(g => g.Id == id);
        (int, int, int, int, int) Did(GroundGroupReport g) => (g.Fired, g.Hits, g.PeopleOut, g.VehiclesOut, g.EnemyHurt);
        Assert.That(Did(Row(1001)), Is.EqualTo((50, 3, 0, 1, 1)));
        Assert.That(Did(Row(1002)), Is.EqualTo((24, 2, 2, 0, 0)), "neither its smoke nor its own side counts");
        Assert.That(Did(Row(1003)), Is.EqualTo((0, 0, 0, 0, 0)), "a truck that burns has hit nobody");
        Assert.That(Did(Row(2001)), Is.EqualTo((30, 1, 1, 0, 0)));
        Assert.That(Did(report[0].Groups[^1]), Is.EqualTo((1, 1, 1, 0, 0)));
        Assert.That(report[0].Groups.Select(g => g.Id), Is.EqualTo(new[] { 1002, 1001, 1003, -1 }), "the most effective first, and what no group did at the end");
        Assert.That((Row(2001).Started, Row(2001).Left, Row(2001).Out), Is.EqualTo((11, 8, 3)));
        Assert.That(Row(1001).Note, Is.EqualTo("Directed fire, 1 lost to its own side's fire"));
        Assert.That(Row(1002).Note, Is.EqualTo("Broke, bailed out, 1 lost to a knocked-out transport, put 1 of its own side out"));
        Assert.That(Row(1003).Note, Is.EqualTo("Fired nothing"));
        Assert.That(Row(2002).Note, Is.EqualTo("Withdrew (it has had enough), 1 lost to strikes from orbit"));
        Assert.That((Row(1001).Force, Row(2001).Seen, Row(2002).Seen), Is.EqualTo(("Red army", true, false)));

        // As the window shows it.
        Assert.That(GroundAfterAction.Cells(Row(1001)), Is.EqualTo(new[] { Row(1001).Name, "10 -> 9", "1 out", "50", Field.Data.GroundRounds[round].Name, "3", "1 veh.", "1", Row(1001).Note }));
        Assert.That(GroundAfterAction.Shown(report[1], 1, seenBy: 0).Select(g => g.Id), Is.EqualTo(new[] { 2001 }), "a group that one's side never saw is not given away");
        Assert.That(GroundAfterAction.Shown(report[1], 1, seenBy: null), Has.Count.EqualTo(2));
        var total = GroundAfterAction.Total(report[0].Groups);
        Assert.That(Did(total), Is.EqualTo((74, 6, 3, 1, 1)));
        Assert.That((total.Started, total.Left, total.Out), Is.EqualTo((22, 19, 3)));
    }

    [TestCase(null)]
    [TestCase(0)]
    [TestCase(1)]
    public void WhoSurrendered_IsCaptured_UnlessItsSideHasWon(int? winner)
    {
        var red = new[] { Group(1001, new GroupMembers(Rifle, Fit, 10)) };
        var blue = new[] { Group(2001, new GroupMembers(Rifle, Fit, 10)), Group(2002, new GroupMembers(Truck, Fit, 2)) };
        var report = AfterActionReport.OfBattle(new[]
        {
            Clash(red, blue, red, new[]
            {
                Group(2001, new GroupMembers(Rifle, Fit, 9), new GroupMembers(Rifle, Out, 1)) with { Mood = GroupMood.Broken, Withdrawn = true, Surrendered = true }, blue[1] with { Withdrawn = true, Surrendered = true },
            }, new MemberHit(0, 2001, 1001, Field.Data.GroundRounds.Values.First(r => r.Smoke <= 0).UniqueID, Rifle, Fit, Out), new GroupLaidDownArms(0, 2001, 1001, "it is starving"), new GroupLaidDownArms(0, 2002, 1001, "it is starving")),
        }, new[] { "Red", "Blue" }, Armies, Field.Data, winner);
        AssertAddsUp(report);
        GroundGroupReport men = report[1].Groups.Single(g => g.Id == 2001), trucks = report[1].Groups.Single(g => g.Id == 2002);
        int crews = GroundArmyUpkeep.SoldiersIn(blue.Skip(1), Field.Data);
        Assert.That((men.Left, men.Out, men.Captured), Is.EqualTo(winner == 1 ? (9, 1, 0) : (0, 1, 9)));
        Assert.That((trucks.Left, trucks.Captured), Is.EqualTo(winner == 1 ? (2, 0) : (0, 2)));
        string what = winner == 1 ? "urrendered, then freed" : "urrendered";
        Assert.That(men.Note, Does.Contain(what).And.Not.Contain("people)"));
        Assert.That(trucks.Note, crews == 2 ? Does.Contain(what) : Does.Contain($"{what} ({crews} people)"));
    }

    [Test]
    public void ABattleOfDays_AddsUp_ByClashAndAltogether_AlsoFromALogWithoutItsShots()
    {
        var battle = Field.Fight(Field.Battle(2), b => b.StrikeLedger.Add(new StrikeEntry(b.WindowOpens.AddMinutes(40), 0, "100 mm railgun", 1e9, 5000, 80, 0, default, 40)), most: 4);
        Assert.That(battle.Reports, Has.Count.GreaterThan(1));
        foreach (var clash in battle.Reports)
            AssertAddsUp(Report(clash));
        var all = Report(battle.Reports.ToArray());
        AssertAddsUp(all);
        foreach (var side in all)
            TestContext.Out.WriteLine(side.Name + "\n" + string.Join("\n", side.Groups.Append(GroundAfterAction.Total(side.Groups)).Select(g => string.Join(" | ", GroundAfterAction.Cells(g)))));

        var events = battle.Reports.SelectMany(r => r.Events).ToList();
        foreach (var row in all.SelectMany(s => s.Groups).Where(g => g.Id >= 0))
        {
            Assert.That(row.Fired, Is.EqualTo(events.OfType<GroupFired>().Where(f => f.GroupId == row.Id).Sum(f => f.Rounds) + events.OfType<GroupShelled>().Where(f => f.GroupId == row.Id).Sum(f => f.Rounds)));
            Assert.That(row.Hits, Is.GreaterThanOrEqualTo(events.OfType<GroupFired>().Where(f => f.GroupId == row.Id).Sum(f => f.Hits)));
        }
        Assert.That(all[0].Groups[^1].Name, Is.EqualTo("Strikes from orbit"));
        Assert.That(all.Sum(s => s.Groups.Sum(g => g.CarriedOff)), Is.GreaterThan(0), "the nights take the wounded away");
        Assert.That(all.Sum(s => s.Groups.Sum(g => g.PeopleOut)), Is.GreaterThan(0));

        // As the first battles were saved, before a hit kept its shot.
        var old = battle.Reports.Select(r => GroundBattleJson.Copy(r with { Events = r.Events.Select(e => e is MemberHit hit ? hit with { Shot = null } : e).ToList() })).ToArray();
        Assert.That(JsonConvert.SerializeObject(Report(old)), Is.EqualTo(JsonConvert.SerializeObject(all)));
    }
}
