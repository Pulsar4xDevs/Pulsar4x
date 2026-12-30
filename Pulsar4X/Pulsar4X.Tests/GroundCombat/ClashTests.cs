using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>
/// The clash's acceptance tests, C1 to C5 of the ground combat plan, on seeds 1 to 200, and what a clash promises to those who use it.
/// C1 to C4 need duel tables from DamageSim3D and are ignored without a plugin that takes ground targets, like B2.
/// </summary>
[TestFixture]
public class ClashTests
{
    const int Seeds = 200;

    static ClashTestField FullField()
    {
        var field = new ClashTestField();
        if (field.EngineId != DamageEngineRegistry.DamageSim3DEngineId)
            Assert.Ignore("The DamageSim3D package here has no GroundTargets. Build with -p:DamageSim3DPath=<plugin 0.10.0 or later>, or update lib/DamageSim3D.");
        return field;
    }

    /// <summary>One number from the clash of each seed.</summary>
    static double[] Each(ClashTestField field, Func<int, ClashSetup> setup, Func<ClashReport, double> result, int seeds = Seeds)
    {
        var results = new double[seeds];
        Parallel.For(0, seeds, new ParallelOptions { MaxDegreeOfParallelism = 3 }, i => results[i] = result(field.Runner.Run(setup(i + 1))));
        return results;
    }

    /// <summary>Of 1000: with 200 the share that C2 looks at is give or take 10 points.</summary>
    static double Taken(ClashTestField field, ClashPlan plan)
        => Each(field, seed => field.Attack(seed, plan), r => r.Sides[0].ObjectiveBeat != null ? 1 : 0, 1000).Average();

    /// <summary>
    /// C2 goes by clashes in which nobody surrenders: groups that are overrun give up without having been pinned, so with surrender flanking gains more by itself.
    /// On 10000 seeds suppression then makes 48.8 % of what flanking gains, give or take 4.3 points for 1000 of them, so a third leaves room for the luck of the draw.
    /// </summary>
    [Test]
    public void C1_PinningAndFlanking_TakesTheObjectiveMoreOftenThanAFrontalAttack_AndC2_AtLeastAThirdOfThatIsSuppression()
    {
        var field = FullField();
        double frontal = Taken(field, ClashPlan.Frontal), flank = Taken(field, ClashPlan.PinAndFlank);
        double twoToOne = Each(field, seed =>
        {
            var even = field.Attack(seed, ClashPlan.Frontal);
            var from = even.Terrain.CrestM + new Vec2d(-2300, 0);
            var attackers = field.Force(1, from + new Vec2d(0, -450), true, 0).Concat(field.Force(51, from + new Vec2d(0, 450), true, 0)).ToList();
            return even with { Sides = new[] { even.Sides[0] with { Groups = attackers }, even.Sides[1] } };
        }, r => r.Sides[0].ObjectiveBeat != null ? 1 : 0).Average();
        field.Rules.Surrender.WithinM = 0;
        field.Renew();
        double frontalFought = Taken(field, ClashPlan.Frontal), flankFought = Taken(field, ClashPlan.PinAndFlank);
        field.Rules.SuppressionScale = 0;
        field.Renew();
        double frontalWithout = Taken(field, ClashPlan.Frontal), flankWithout = Taken(field, ClashPlan.PinAndFlank);
        TestContext.Out.WriteLine(FormattableString.Invariant($"objective taken: frontal {frontal:P1}, pin and flank {flank:P1}, {flank / frontal:0.00} times as often; frontal at two to one {twoToOne:P1}"));
        TestContext.Out.WriteLine(FormattableString.Invariant($"without surrender: frontal {frontalFought:P1}, pin and flank {flankFought:P1}"));
        TestContext.Out.WriteLine(FormattableString.Invariant($"without surrender and suppression: frontal {frontalWithout:P1}, pin and flank {flankWithout:P1}; suppression makes {1 - (flankWithout - frontalWithout) / (flankFought - frontalFought):P1} of the gain"));

        Assert.That(twoToOne, Is.GreaterThan(0.5), "a frontal attack is not hopeless: it needs numbers");
        // 30 % of 1000, give or take 1.5: 30.3 without surrenders and 29.9 with them.
        Assert.That(flank, Is.GreaterThan(0.25), "nor is flanking a matter of luck");
        Assert.That(flank, Is.GreaterThanOrEqualTo(1.5 * frontal), "C1");
        Assert.That(flankWithout - frontalWithout, Is.LessThanOrEqualTo((flankFought - frontalFought) * 2 / 3), "C2, attacks more that succeed");
        // How many times as often says nothing when a handful succeed.
        if (frontalWithout >= 0.05)
            Assert.That(flankWithout / frontalWithout - 1, Is.LessThanOrEqualTo((flankFought / frontalFought - 1) * 2 / 3), "C2, how many times as often");
    }

    [Test]
    public void C3_InAnEvenFight_FewerThan15PercentAreOut_InTheMedianClash()
    {
        var field = FullField();
        var shares = Each(field, field.Meeting, r => r.Sides.Sum(ClashTestField.Out) / (2.0 * ClashTestField.MembersPerForce)).OrderBy(s => s).ToArray();
        TestContext.Out.WriteLine(FormattableString.Invariant($"out: median {shares[Seeds / 2]:P1}, tenth {shares[Seeds / 10]:P1}, nine tenths {shares[Seeds * 9 / 10]:P1}"));
        Assert.That(shares[Seeds / 2], Is.LessThan(0.15));
        Assert.That(shares[Seeds / 2], Is.GreaterThan(0.02), "but it is a fight");
    }

    /// <summary>
    /// Two firing lines that stay where they are on flat ground, 500 m apart: the test forces without the sections at the two ends, so that
    /// everyone is in everyone's front arc (with them, much of the fire is aslant and comes in past the edge of what was dug), and without
    /// the trucks, which leave what they dug to bring ammunition and here have no hill to do it behind.
    /// </summary>
    internal static ClashSetup FiringLine(ClashTestField field, int seed, double dugIn, bool fromBehind)
    {
        List<GroupState> Middle(List<GroupState> force) => force.Where(g => Math.Abs(g.PositionM.Y - 2000) < 400 && g.GroupDesignId != "supply-column").ToList();
        var terrain = field.Terrain(seed);
        Array.Clear(terrain.HeightM);
        Array.Clear(terrain.Cover);
        Array.Clear(terrain.ObstacleM);
        var middle = new Vec2d(3000, 2000);
        return field.Attack(seed, ClashPlan.Hold) with
        {
            Terrain = terrain,
            Sides = new[]
            {
                new ClashSide("Red", ClashPlan.Hold, new Vec2d(0, 2000), Middle(field.Force(1, middle + new Vec2d(-250, 0), true, 0))),
                new ClashSide("Blue", ClashPlan.Hold, new Vec2d(6000, 2000), Middle(field.Force(101, middle + new Vec2d(250, 0), fromBehind, dugIn))),
            },
        };
    }

    /// <summary>
    /// The first hour from in front. From behind only the first beat: in the second the defenders have turned round, and left what they dug.
    /// And only the rifle sections: tanks and anti-tank guns have mounts that turn all round and fire back at once, better or worse with their morale, which being dug in lifts.
    /// </summary>
    [Test]
    public void C4_DugInAtLevel2_LosesAThirdLessToFireFromInFront_AndNoLessToFireFromBehind()
    {
        var field = FullField();
        double Lost(int beats, double dugIn, bool fromBehind)
        {
            field.Rules.Beats = beats;
            return Each(field, seed =>
            {
                var line = FiringLine(field, seed, dugIn, fromBehind);
                return fromBehind ? line with { Sides = new[] { line.Sides[0], line.Sides[1] with { Groups = line.Sides[1].Groups.Where(g => g.GroupDesignId == "rifle-section").ToList() } } } : line;
            }, r => ClashTestField.Out(r.Sides[1])).Average();
        }
        double open = Lost(12, 0, false), dugIn = Lost(12, 2, false), openFirst = Lost(1, 0, false), dugInFirst = Lost(1, 2, false);
        double openBehind = Lost(1, 0, true), dugInBehind = Lost(1, 2, true);
        TestContext.Out.WriteLine(FormattableString.Invariant($"out from in front in an hour: {open:0.00} in the open, {dugIn:0.00} dug in at level 2"));
        TestContext.Out.WriteLine(FormattableString.Invariant($"in the first beat: in front {openFirst:0.000} and {dugInFirst:0.000}, behind {openBehind:0.000} and {dugInBehind:0.000}"));

        Assert.That(openFirst, Is.GreaterThan(0.05), "enough losses to compare");
        Assert.That(dugIn, Is.LessThanOrEqualTo(open * 2 / 3));
        Assert.That(dugIn, Is.GreaterThan(0), "not a wall");
        Assert.That(dugInFirst, Is.LessThanOrEqualTo(openFirst * 2 / 3));
        Assert.That(openBehind, Is.GreaterThan(0.05), "enough losses to compare from behind");
        Assert.That(dugInBehind, Is.EqualTo(openBehind), "from behind the same draws hit the same people");
    }

    [Test]
    public void C5_AClashOf120Groups_TakesLessThan120Milliseconds()
    {
        var field = new ClashTestField();
        var one = field.Meeting(1);
        var sides = one.Sides.Select((side, s) => side with
        {
            Groups = Enumerable.Range(0, 5).SelectMany(i => field.Force(1 + 100 * s + i * ClashTestField.GroupsPerForce,
                new Vec2d(one.ObjectiveM.X + (s == 0 ? -2000 : 2000), 400 + 800 * i), s == 0, 0)).ToList(),
        }).ToList();
        var setup = one with { Sides = sides };
        Assert.That(sides.Sum(s => s.Groups.Count), Is.EqualTo(120));

        for (int i = 0; i < 40; i++)
            field.Runner.Run(setup);
        var times = Enumerable.Range(0, 21).Select(_ =>
        {
            var watch = Stopwatch.StartNew();
            field.Runner.Run(setup);
            return watch.Elapsed.TotalMilliseconds;
        }).OrderBy(t => t).ToList();
        var report = field.Runner.Run(setup);
        TestContext.Out.WriteLine(FormattableString.Invariant($"120 groups: median {times[10]:0.0} ms, least {times[0]:0.0}, most {times[^1]:0.0}; {report.Events.Count} events, {report.Events.OfType<GroupFired>().Count()} of them fire"));
        Assert.That(times[10], Is.LessThan(120));
    }

    static void AssertSame(ClashReport a, ClashReport b, string why)
    {
        Assert.That(JsonConvert.SerializeObject(b.Events), Is.EqualTo(JsonConvert.SerializeObject(a.Events)), why);
        for (int side = 0; side < 2; side++)
            for (int g = 0; g < a.Sides[side].End.Count; g++)
                AssertSame(a.Sides[side].End[g], b.Sides[side].End[g], why);
    }

    static void AssertSame(GroupState a, GroupState b, string why)
    {
        Assert.That(b with { Members = a.Members, Ammo = a.Ammo }, Is.EqualTo(a), why);
        Assert.That(b.Members, Is.EqualTo(a.Members), why);
        Assert.That(b.Ammo, Is.EqualTo(a.Ammo), why);
    }

    [Test]
    public void TheSameSeed_GivesTheSameClash_InWhateverOrderTheGroupsAreGivenOrGoneThrough()
    {
        var field = new ClashTestField();
        var backwards = field.NewRunner(backwards: true);
        foreach (int seed in new[] { 1, 2, 3 })
            foreach (var setup in new[] { field.Attack(seed, ClashPlan.Frontal), field.Attack(seed, ClashPlan.PinAndFlank), field.Meeting(seed) })
            {
                var report = field.Runner.Run(setup);
                AssertSame(report, field.NewRunner().Run(setup), "again");
                AssertSame(report, backwards.Run(setup), "last group first");
                AssertSame(report, field.Runner.Run(setup with { Sides = setup.Sides.Select(s => s with { Groups = s.Groups.Reverse().ToList() }).ToList() }), "given in another order");
            }
        var other = field.Attack(1, ClashPlan.Frontal);
        Assert.That(JsonConvert.SerializeObject(field.Runner.Run(other with { ClashIndex = 1 }).Events), Is.Not.EqualTo(JsonConvert.SerializeObject(field.Runner.Run(other).Events)), "the next clash of a battle has its own chances");
    }

    /// <summary>What slice 4 plays back: the starting groups and the events are enough for every state in between.</summary>
    [Test]
    public void TheEvents_AppliedToTheStartingGroups_GiveTheClosingOnes()
    {
        var field = new ClashTestField();
        foreach (var setup in new[] { field.Attack(4, ClashPlan.PinAndFlank), field.Meeting(5) })
        {
            var report = field.Runner.Run(setup);
            var groups = report.Sides.SelectMany(s => s.Start).ToDictionary(g => g.Id);
            var members = groups.Values.ToDictionary(g => g.Id, g => g.Members.SelectMany(m => Enumerable.Repeat((m.DesignId, m.Condition), m.Count)).ToList());
            var ammo = groups.Values.ToDictionary(g => g.Id, g => g.Ammo.Where(a => a.Key != ClashRunner.Supplies).ToDictionary(a => a.Key, a => a.Value));
            foreach (var e in report.Events)
                switch (e)
                {
                    case GroupMoved x:
                        Assert.That(x.FromM, Is.EqualTo(groups[x.GroupId].PositionM));
                        groups[x.GroupId] = groups[x.GroupId] with { PositionM = x.ToM, FacingDeg = x.FacingDeg };
                        break;
                    case GroupActed x: groups[x.GroupId] = groups[x.GroupId] with { Action = x.Action }; break;
                    case GroupPressed x: groups[x.GroupId] = groups[x.GroupId] with { Suppression = x.Suppression, Morale = x.Morale, DugIn = x.DugIn, Mood = x.Mood }; break;
                    case GroupWithdrew x: groups[x.GroupId] = groups[x.GroupId] with { Withdrawn = true }; break;
                    case GroupLaidDownArms x: groups[x.GroupId] = groups[x.GroupId] with { Withdrawn = true, Surrendered = true }; break;
                    case GroupFired x: ammo[x.GroupId][x.RoundId] -= x.Rounds; break;
                    case GroupSmoked x: ammo[x.GroupId][x.RoundId] -= x.Rounds; break;
                    case GroupResupplied x: ammo[x.GroupId][x.RoundId] += x.Rounds; break;
                    case MemberHit x:
                        Assert.That(members[x.GroupId].Remove((x.DesignId, x.Before)), Is.True, "someone was in the condition it says");
                        members[x.GroupId].Add((x.DesignId, x.After));
                        if (x.FuelLostKg > 0)
                            ammo[x.GroupId][ClashRunner.Fuel] -= x.FuelLostKg;
                        break;
                }
            foreach (var end in report.Sides.SelectMany(s => s.End))
            {
                var played = groups[end.Id];
                Assert.That(played with { Members = end.Members, Ammo = end.Ammo, FacingDeg = end.FacingDeg }, Is.EqualTo(end));
                Assert.That(played.FacingDeg, Is.EqualTo(end.FacingDeg).Within(1e-9));
                Assert.That(members[end.Id], Is.EquivalentTo(end.Members.SelectMany(m => Enumerable.Repeat((m.DesignId, m.Condition), m.Count))));
                foreach (var (round, left) in ammo[end.Id])
                {
                    Assert.That(left, Is.EqualTo(end.Ammo[round]));
                    Assert.That(left, Is.GreaterThanOrEqualTo(0));
                }
            }
        }
    }

    [Test]
    public void GroupsEnterInTheirBeat_AndStrikesAreAskedForAndReported()
    {
        var field = new ClashTestField();
        var setup = field.Attack(6, ClashPlan.Frontal);
        var called = new List<Vec2d?>();
        setup = setup with
        {
            Sides = new[] { setup.Sides[0] with { EntersAtBeat = new Dictionary<int, int> { [3] = 5 } }, setup.Sides[1] },
            Strikes = (beat, calledFor) =>
            {
                called.Add(calledFor[0]?.AtM);
                return beat == 7 ? new[] { new StrikeLanding(0, new Vec2d(3000, 2000), "A shell") } : Array.Empty<StrikeLanding>();
            },
        };
        var report = field.Runner.Run(setup);
        Assert.That(report.Events.OfType<GroupEntered>().Select(e => (e.Beat, e.GroupId)), Is.EqualTo(new[] { (5, 3) }));
        Assert.That(report.Events.OfType<GroupEvent>().Where(e => e.GroupId == 3 && e.Beat < 5), Is.Empty);
        Assert.That(called, Has.Count.EqualTo(field.Rules.Beats));
        Assert.That(called, Has.Some.Not.Null, "Red calls for one on what it sees");
        Assert.That(report.Events.OfType<StrikeLanded>().Single().Beat, Is.EqualTo(7));
        Assert.That(ClashLog.Write(report, field.Data), Does.Contain("A shell from Red lands at 3000, 2000."));
    }

    [Test]
    public void TheLog_TellsTheClashInWords()
    {
        var field = new ClashTestField();
        var report = field.Runner.Run(field.Attack(3, ClashPlan.PinAndFlank));
        string log = ClashLog.Write(report, field.Data);
        TestContext.Out.WriteLine(log);
        foreach (string part in new[] { "Clash 1: Red against Blue", "0:00 (beat 1)", "marches round the flank.", " fires ", "from the side", "out of action", "At the end" })
            Assert.That(log, Does.Contain(part));
    }

    [Test]
    public void WithTheSimpleEngine_TheReportIsMarkedCoarse()
    {
        var field = new ClashTestField(coarse: true);
        var report = field.Runner.Run(field.Meeting(1));
        Assert.That(report.Coarse, Is.True);
        Assert.That(report.Sides.Sum(ClashTestField.Out), Is.GreaterThan(0));
        Assert.That(ClashLog.Write(report, field.Data), Does.Contain("Coarse results"));
    }

    [Test]
    public void TheBattlefield_IsTheSameForASeed_AndHasARidge_Cover_AndOpenGround()
    {
        var field = new ClashTestField();
        var (terrain, again, other) = (field.Terrain(1), field.Terrain(1), field.Terrain(2));
        Assert.That((terrain.LengthM, terrain.WidthM, terrain.HeightM.Length), Is.EqualTo((6000.0, 4000.0, 9600)));
        Assert.That(again.HeightM, Is.EqualTo(terrain.HeightM));
        Assert.That(again.Cover, Is.EqualTo(terrain.Cover));
        Assert.That(other.HeightM, Is.Not.EqualTo(terrain.HeightM));

        double Height(double fromCrest) => terrain.HeightM[terrain.CellAt(terrain.CrestM + new Vec2d(fromCrest, 0))];
        Assert.That(Height(0), Is.GreaterThan(Math.Max(Height(-1000), Height(1000)) + 10));
        Assert.That(terrain.Shown(terrain.CrestM + new Vec2d(-1000, 0), 1.75, terrain.CrestM + new Vec2d(1000, 0), 1.75), Is.EqualTo((0.0, 0.0)), "nobody sees through it");
        Assert.That(terrain.Cover.Count(c => c > 0) / 9600.0, Is.InRange(0.02, 0.5));
        Assert.That(terrain.Cover[terrain.CellAt(terrain.CrestM + new Vec2d(-300, 0))], Is.Zero, "open ground before the ridge");
    }

    [Test]
    public void ChangingTheClashNumbers_MakesNoNewDuelTables()
    {
        var field = new ClashTestField(coarse: true);
        var registry = new DamageEngineRegistry();
        DuelTable Table() => new DuelTables().Get(field.Data.GroundDesigns["anti-tank-gun"], field.Data.GroundDesigns["tank"], field.Data,
            new DuelTableSampler(field.Data, registry, SimpleDamageEngine.EngineId, DamageEngineContext.Default))!;
        string before = Table().Key;
        field.Rules.StandOffM *= 2;
        Assert.That(Table().Key, Is.EqualTo(before));
        field.Data.GroundCombatRules[Pulsar4X.Api.CoreIds.GroundCombatRules].ShotsPerCell /= 2;
        Assert.That(Table().Key, Is.Not.EqualTo(before));
    }
}
