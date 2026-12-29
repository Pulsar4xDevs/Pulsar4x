using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>What a group does on contact: it wins the firefight, assaults or breaks off, and reorganises.</summary>
[TestFixture]
public class ClashDrillTests
{
    static ClashTestField Field(Action<GroundClashRulesBlueprint>? change = null)
    {
        var field = new ClashTestField(coarse: true);
        change?.Invoke(field.Rules);
        field.Renew();
        return field;
    }

    static ClashReport[] Run(ClashTestField field, Func<int, ClashSetup> setup, int seeds)
        => Enumerable.Range(1, seeds).AsParallel().AsOrdered().WithDegreeOfParallelism(3).Select(s => field.Runner.Run(setup(s))).ToArray();

    /// <summary>One group of Red's on a plain, and others of Blue's that stay where they are and do not fire.</summary>
    static ClashSetup Alone(ClashTestField field, int seed, string group, ClashPlan plan, Vec2d[] enemies, string enemy = "rifle-section")
    {
        var terrain = field.Terrain(1);
        Array.Fill(terrain.Ground, SurfaceKind.Lowland);
        Array.Clear(terrain.Cover);
        Array.Clear(terrain.ObstacleM);
        Array.Clear(terrain.HeightM);
        GroupState Blue(int id, Vec2d at)
        {
            var g = GroupState.Fresh(id, field.Data.GroundGroups[enemy], 1, at, 180, 0, field.Runner);
            return g with { Ammo = g.Ammo.ToDictionary(a => a.Key, _ => 0), Members = g.Members.Select(m => m with { Condition = GroundCondition.MobilityOut }).ToList() };
        }
        return new ClashSetup((ulong)seed, 0, terrain, 1.2, new Vec2d(5000, 2000), new[]
        {
            new ClashSide("Red", plan, new Vec2d(0, 2000), new[] { GroupState.Fresh(1, field.Data.GroundGroups[group], 1, new Vec2d(1500, 2000), 0, 0, field.Runner) }),
            new ClashSide("Blue", ClashPlan.Hold, new Vec2d(terrain.LengthM, 2000), enemies.Select((at, i) => Blue(101 + i, at)).ToArray()),
        });
    }

    static List<GroupDrilled> Phases(ClashReport report, int group) => report.Events.OfType<GroupDrilled>().Where(d => d.GroupId == group).ToList();

    [Test]
    public void OnContact_AGroupHalts_FiresMore_AndThenAssaults()
    {
        // Every beat in steps, and a target that all of them see at once.
        void Seen(GroundClashRulesBlueprint r) => (r.SpotRangeM, r.Beats, r.Steps.HoldBeats) = (1e6, 6, 100_000);
        var field = Field(Seen);
        var without = Field(r => { Seen(r); r.Drill = null; });
        ClashReport[] Fights(ClashTestField of, ClashPlan plan) => Run(of, s => Alone(of, s, "rifle-section", plan, new[] { new Vec2d(2150, 2000) }), 60);

        // In the first beat 1 step until the first shots, 3 of the firefight and 1 after it, against 5.
        double Rounds(ClashReport[] reports) => reports.Average(r => (double)r.Events.OfType<GroupFired>().Where(f => f.GroupId == 1 && f.Beat == 0).Sum(f => f.Rounds));
        double drilled = Rounds(Fights(field, ClashPlan.Hold)), usual = Rounds(Fights(without, ClashPlan.Hold));
        TestContext.Out.WriteLine($"rounds in the first beat: {drilled:0.0} with the drill, {usual:0.0} without");
        Assert.That(drilled / usual, Is.EqualTo((2 + 3 * field.Rules.Drill!.FirefightFireShare) / 5).Within(0.06));

        foreach (var report in Fights(field, ClashPlan.Frontal))
        {
            var phases = Phases(report, 1);
            Assert.That(phases.Take(2).Select(p => p.Phase), Is.EqualTo(new[] { GroupDrill.Firefight, GroupDrill.Assault }));
            // It halts in between, and gets on afterwards.
            var events = report.Events.ToList();
            int from = events.IndexOf(phases[0]), to = events.IndexOf(phases[1]);
            Assert.That(events.Skip(from).Take(to - from).OfType<GroupMoved>().Where(m => m.GroupId == 1 && m.FromM != m.ToM), Is.Empty);
            Assert.That(events.Skip(to).OfType<GroupMoved>().Where(m => m.GroupId == 1 && m.FromM != m.ToM), Is.Not.Empty);
        }
    }

    [Test]
    public void AttackersThatLoseBadly_BreakOffOnce_ReorganiseAndGiveUpTheNextTime()
    {
        const string losing = "it is losing the firefight";
        var field = Field();
        int brokeOff = 0, gaveUp = 0;
        foreach (var report in Run(field, s => field.Attack(s, ClashPlan.Frontal), 40))
        {
            foreach (var group in report.Events.OfType<GroupDrilled>().GroupBy(d => d.GroupId))
            {
                var phases = group.ToList();
                int at = phases.FindIndex(p => p.Phase == GroupDrill.BreakOff);
                if (at < 0)
                    continue;
                brokeOff++;
                Assert.That(phases[at].Reason, Is.EqualTo(losing));
                Assert.That(phases.Count(p => p.Phase == GroupDrill.BreakOff), Is.LessThanOrEqualTo(field.Rules.Drill!.MostBreakOffs));
                if (at + 1 < phases.Count)
                    Assert.That(phases[at + 1].Phase, Is.AnyOf(GroupDrill.Reorganise, GroupDrill.None));
            }
            foreach (var w in report.Events.OfType<GroupWithdrew>().Where(w => w.Reason == losing))
            {
                gaveUp++;
                Assert.That(report.Events.OfType<GroupDrilled>().Any(d => d.GroupId == w.GroupId && d.Phase == GroupDrill.BreakOff && d.Beat <= w.Beat), "it broke off before that");
            }
        }
        TestContext.Out.WriteLine($"in 40 frontal attacks {brokeOff} groups break off and {gaveUp} of them give up the next time");
        // Of eleven that fight, some, and not all of them.
        Assert.That(brokeOff / 40.0, Is.InRange(1.0, 9.0));
        Assert.That(gaveUp, Is.GreaterThan(0));
    }

    [Test]
    public void InABattle_ThePhasesFollowEachOther_DefendersNeverAssault_AndTheRearHasNoPartInIt()
    {
        var field = Field();
        var follows = new Dictionary<GroupDrill, GroupDrill[]>
        {
            [GroupDrill.None] = new[] { GroupDrill.Firefight },
            [GroupDrill.Firefight] = new[] { GroupDrill.Assault, GroupDrill.BreakOff, GroupDrill.Reorganise, GroupDrill.None },
            [GroupDrill.Assault] = new[] { GroupDrill.Firefight, GroupDrill.BreakOff, GroupDrill.Reorganise, GroupDrill.None },
            [GroupDrill.BreakOff] = new[] { GroupDrill.Reorganise, GroupDrill.None },
            [GroupDrill.Reorganise] = new[] { GroupDrill.Firefight, GroupDrill.None },
        };
        ClashSetup WithRear(ClashSetup setup) => setup with
        {
            Sides = setup.Sides.Select((side, i) => side with
            {
                Groups = side.Groups.Concat(new[] { "self-propelled-battery", "anti-air-section" }.Select((g, n)
                    => GroupState.Fresh(60 + 100 * i + n, field.Data.GroundGroups[g], 1, side.Groups[0].PositionM + new Vec2d(i == 0 ? -100 : 100, 100 * n), i == 0 ? 0 : 180, 0, field.Runner))).ToList(),
            }).ToList(),
        };
        int assaults = 0, most = 0;
        foreach (var plan in new[] { ClashPlan.Frontal, ClashPlan.PinAndFlank })
            foreach (var report in Run(field, s => WithRear(field.Attack(s, plan)), 20))
                foreach (var group in report.Events.OfType<GroupDrilled>().GroupBy(d => d.GroupId))
                {
                    var last = GroupDrill.None;
                    foreach (var d in group)
                    {
                        Assert.That(follows[last], Does.Contain(d.Phase), $"group {group.Key}, beat {d.Beat}: after {last}");
                        last = d.Phase;
                    }
                    assaults += group.Count(d => d.Phase == GroupDrill.Assault);
                    most = Math.Max(most, group.Count(d => d.Phase != GroupDrill.None));
                    if (group.Key > 100)
                        Assert.That(group.Select(d => d.Phase), Has.None.EqualTo(GroupDrill.Assault).And.None.EqualTo(GroupDrill.BreakOff), "a defender");
                    Assert.That(group.Key % 100, Is.Not.EqualTo(12).And.LessThan(60), "trucks, artillery and anti-aircraft guns");
                }
        TestContext.Out.WriteLine($"{assaults} assaults in 40 clashes, no group with more than {most} phases in one");
        Assert.That(assaults, Is.GreaterThan(40));
        // Each contact has at most three, and takes a quarter of an hour.
        Assert.That(most, Is.LessThanOrEqualTo(24), "it does not go to and fro");
    }

    [Test]
    public void AnAdvance_IsFasterWhenNoContactIsLikely_AndWhenTheEnemyIsSuppressed_AndSlowerUnderFire()
    {
        var field = Field();
        double Way(ClashTestField of, string group) => of.Runner.Run(Alone(of, 1, group, ClashPlan.Frontal, new[] { new Vec2d(5900, 3900) }, "supply-column")).Events.OfType<GroupMoved>().Where(m => m.GroupId == 1 && m.Beat < 3).Sum(m => (m.ToM - m.FromM).Length);
        foreach (string group in new[] { "rifle-section", "tank-squad" })
            Assert.That(Way(field, group) / Way(Field(r => r.Drill = null), group), Is.EqualTo(field.Rules.Drill!.UnlikelyPace).Within(0.02), group);

        var (dash, drill) = (field.Rules.Dash!, field.Rules.Drill!);
        double Speed(GroundDashShareBlueprint how, double pace) => ClashRunner.AdvanceMs(dash.PersonMs, true, how.Share, how, field.Rules, pace);
        double suppressed = Speed(dash.Possible, drill.SuppressedEnemyPace), unlikely = Speed(dash.Unlikely, drill.UnlikelyPace), possible = Speed(dash.Possible, 1), underFire = Speed(dash.UnderFire, drill.UnderFirePace);
        TestContext.Out.WriteLine(FormattableString.Invariant($"soldiers: {suppressed:0.00} m/s on a suppressed enemy, {unlikely:0.00} with no contact likely, {possible:0.00} when it is possible, {underFire:0.00} under fire"));
        Assert.That(new[] { underFire, possible, unlikely, suppressed }, Is.Ordered.Ascending.And.Unique);
        Assert.That(Speed(dash.UnderFire, 100), Is.EqualTo(dash.PersonMs * dash.UnderFire.Share), "never faster than all the time of their turn");
    }

    [Test]
    public void TheLogAndThePlayback_TellThePhasesInWords_AndNotTooOften()
    {
        var field = Field();
        var report = field.Runner.Run(field.Attack(2, ClashPlan.Frontal));
        var lines = ClashLog.Lines(report, field.Data).Select(l => l.Text).ToList();
        string[] words = { " is in contact and halts to win the firefight.", " is in contact and fires as fast as it can.", " goes over to the assault", " reorganises: " };
        foreach (string part in words)
            Assert.That(lines, Has.Some.Contains(part));
        Assert.That(lines.Count(l => words.Any(l.Contains)), Is.LessThan(lines.Count / 5));
        var frames = ClashPlayback.Frames(report, field.Rules.Beats);
        Assert.That(frames.SelectMany(f => f).Select(g => g.Drill).Distinct(), Does.Contain(GroupDrill.Firefight).And.Contain(GroupDrill.Reorganise));

        // What a save keeps of it.
        var copy = GroundBattleJson.Copy(report);
        Assert.That(JsonConvert.SerializeObject(copy.Events), Is.EqualTo(JsonConvert.SerializeObject(report.Events)));
    }

    /// <summary>Data without the drill, as in the saves of older games. That their clashes come out to the last shot as before was checked with ClashMeasurements.</summary>
    [Test]
    public void OldData_HaveNoDrill()
    {
        Assert.That(JsonConvert.DeserializeObject<GroundClashRulesBlueprint>("{ \"PersonSpeedMs\": 0.8 }")!.Drill, Is.Null);
        var field = Field(r => r.Drill = null);
        Assert.That(field.Runner.Run(field.Meeting(1)).Events.OfType<GroupDrilled>(), Is.Empty);
    }
}
