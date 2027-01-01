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

/// <summary>The steps that a beat is fought in while the sides are in contact: the rules are per beat, so over the same time they come to about the same as whole beats.</summary>
[TestFixture]
public class ClashStepTests
{
    /// <param name="steps">In every beat, contact or not.</param>
    static ClashTestField Field(int steps, Action<GroundClashRulesBlueprint>? change = null)
    {
        var field = new ClashTestField(coarse: true);
        field.Rules.Steps = new() { PerBeat = steps, HoldBeats = 100_000 };
        // The contact drill goes by the minute and not by the beat.
        field.Rules.Drill = null;
        change?.Invoke(field.Rules);
        field.Renew();
        return field;
    }

    static ClashReport[] Run(ClashTestField field, Func<int, ClashSetup> setup, int seeds)
        => Enumerable.Range(1, seeds).AsParallel().AsOrdered().WithDegreeOfParallelism(3).Select(s => field.Runner.Run(setup(s))).ToArray();

    /// <summary>One group of Red's somewhere, and one of Blue's in a far corner of a plain.</summary>
    static ClashSetup Alone(ClashTestField field, string group, ClashPlan plan, Func<GroupState, GroupState>? as_ = null, Vec2d? enemyAt = null, string enemy = "rifle-section")
    {
        var terrain = field.Terrain(1);
        Array.Fill(terrain.Ground, SurfaceKind.Lowland);
        Array.Clear(terrain.Cover);
        Array.Clear(terrain.ObstacleM);
        Array.Clear(terrain.HeightM);
        GroupState Group(int id, string what, Vec2d at, bool east) => GroupState.Fresh(id, field.Data.GroundGroups[what], 1, at, east ? 0 : 180, 0, field.Runner);
        return new ClashSetup(1, 0, terrain, 1.2, new Vec2d(3000, 2000), new[]
        {
            new ClashSide("Red", plan, new Vec2d(terrain.LengthM, 2000), new[] { (as_ ?? (g => g))(Group(1, group, new Vec2d(500, 2000), true)) }),
            new ClashSide("Blue", ClashPlan.Hold, new Vec2d(terrain.LengthM, 3900), new[] { Group(101, enemy, enemyAt ?? new Vec2d(100, 100), enemyAt == null) }),
        });
    }

    [Test]
    public void OverTheSameTime_AGroupGoesAsFar()
    {
        foreach (string group in new[] { "rifle-section", "tank-squad", "supply-column" })
        {
            double[] Way(int steps)
            {
                var field = Field(steps, r => r.Beats = 3);
                return ClashPlayback.Frames(field.Runner.Run(Alone(field, group, ClashPlan.Withdraw)), 3).Select(f => f[0].State.PositionM.X).ToArray();
            }
            double[] whole = Way(1), stepped = Way(5);
            Assert.That(whole[^1] - whole[0], Is.GreaterThan(700), group);
            for (int beat = 1; beat <= 3; beat++)
                Assert.That(stepped[beat], Is.EqualTo(whole[beat]).Within(1e-6), $"{group}, after beat {beat}");
        }
    }

    [Test]
    public void ATankThatLostOneOfItsTracks_GoesOn_AtThreeQuartersOfThePace()
    {
        double Way(GroundCondition first)
        {
            var field = Field(1, r => r.Beats = 3);
            var setup = Alone(field, "tank-squad", ClashPlan.Withdraw, g => g with { Members = g.Members.Select((m, i) => i == 0 ? m with { Condition = first } : m).ToList() });
            var at = ClashPlayback.Frames(field.Runner.Run(setup), 3).Select(f => f[0].State.PositionM.X).ToList();
            return at[^1] - at[0];
        }
        double whole = Way(GroundCondition.NoEffect);
        Assert.That(whole, Is.GreaterThan(700));
        Assert.That(Way(GroundCondition.TrackOut), Is.EqualTo(0.75 * whole).Within(1).Percent);
        Assert.That(Way(GroundCondition.TrackOut | GroundCondition.MobilityOut), Is.EqualTo(Way(GroundCondition.MobilityOut)).Within(1e-6), "it is taken along like any other");
    }

    [Test]
    public void OverTheSameTime_AGroupThatNobodyFiresAt_ComesToTheSameMind()
    {
        // One that rallies, one that shakes off its suppression, one that has nothing but its nerves to mend.
        foreach (var (suppression, morale, mood) in new[] { (90.0, 35.0, GroupMood.Routing), (60, 50, GroupMood.Shaken), (0, 80, GroupMood.Steady) })
        {
            GroupState End(int steps)
            {
                var field = Field(steps, r => r.Beats = 12);
                return field.Runner.Run(Alone(field, "rifle-section", ClashPlan.Hold, g => g with { Suppression = suppression, Morale = morale, Mood = mood })).Sides[0].End[0];
            }
            GroupState whole = End(1), stepped = End(5);
            TestContext.Out.WriteLine(FormattableString.Invariant($"{mood}: suppression {whole.Suppression:0.0} and {stepped.Suppression:0.0}, morale {whole.Morale:0.0} and {stepped.Morale:0.0}, dug in {whole.DugIn:0.00} and {stepped.DugIn:0.00}, {whole.Mood} and {stepped.Mood}"));
            Assert.That(whole.Morale, Is.GreaterThan(morale));
            Assert.That(stepped.Suppression, Is.EqualTo(whole.Suppression).Within(1e-6));
            Assert.That(stepped.Morale, Is.EqualTo(whole.Morale).Within(4));
            Assert.That(stepped.DugIn, Is.EqualTo(whole.DugIn).Within(0.2));
            Assert.That(stepped.Mood, Is.EqualTo(whole.Mood));
        }
    }

    [Test]
    public void AGunWithOneRoundABeat_FiresOneInEach()
    {
        foreach (int steps in new[] { 1, 5 })
        {
            var field = Field(steps, r => (r.Beats, r.SpotRangeM) = (5, 1e6));
            var gun = field.Data.GroundDesigns["anti-tank-gun"].PartsIn(field.Data).Single(p => p.Kind == GroundComponentKind.Gun);
            gun.RoundsPerBeat = 1;
            field.Renew();
            // Trucks that cannot drive away.
            var setup = Alone(field, "anti-tank-gun-team", ClashPlan.Hold, enemyAt: new Vec2d(1200, 2000), enemy: "supply-column");
            var trucks = setup.Sides[1].Groups[0];
            trucks = trucks with { Members = trucks.Members.Select(m => m with { Condition = GroundCondition.MobilityOut }).ToList() };
            var report = field.Runner.Run(setup with { Sides = new[] { setup.Sides[0], setup.Sides[1] with { Groups = new[] { trucks } } } });
            var rounds = report.Events.OfType<GroupFired>().Where(f => f.GroupId == 1).GroupBy(f => f.Beat).Select(f => f.Sum(x => x.Rounds)).ToList();
            Assert.That(rounds, Has.Count.GreaterThanOrEqualTo(3).And.All.EqualTo(1), $"{steps} steps");
        }
    }

    /// <summary>Two lines that fire at each other for an hour: with the same numbers, but for the suppression, which is the same here too.</summary>
    [Test]
    public void OverTheSameTime_FireMoraleAndSmoke_AreAboutTheSame()
    {
        (double Rounds, double Suppression, double Morale, double Smoke, double Out) Hour(int steps)
        {
            var field = Field(steps, r => r.Beats = 12);
            var reports = Run(field, s => ClashTests.FiringLine(field, s, 2, fromBehind: false), 80);
            double Mean(Func<ClashReport, double> of) => reports.Average(of);
            return (Mean(r => r.Events.OfType<GroupFired>().Sum(f => f.Rounds)), Mean(r => r.Sides.SelectMany(s => s.End).Average(g => g.Suppression)), Mean(r => r.Sides.SelectMany(s => s.End).Average(g => g.Morale)),
                Mean(r => r.Events.OfType<SmokeOnField>().Sum(s => s.Levels.Sum())), Mean(r => r.Sides.Sum(ClashTestField.Out)));
        }
        var (whole, stepped) = (Hour(1), Hour(5));
        TestContext.Out.WriteLine(FormattableString.Invariant($"whole beats: {whole.Rounds:0} rounds, suppression {whole.Suppression:0.0}, morale {whole.Morale:0.0}, smoke {whole.Smoke:0}, out {whole.Out:0.0}"));
        TestContext.Out.WriteLine(FormattableString.Invariant($"in steps: {stepped.Rounds:0} rounds, suppression {stepped.Suppression:0.0}, morale {stepped.Morale:0.0}, smoke {stepped.Smoke:0}, out {stepped.Out:0.0}"));
        Assert.That(stepped.Rounds, Is.EqualTo(whole.Rounds).Within(15).Percent);
        Assert.That(stepped.Suppression, Is.EqualTo(whole.Suppression).Within(10));
        Assert.That(stepped.Morale, Is.EqualTo(whole.Morale).Within(10));
        Assert.That(stepped.Smoke, Is.EqualTo(whole.Smoke).Within(30).Percent);
        Assert.That(stepped.Out, Is.EqualTo(whole.Out).Within(30).Percent);
    }

    [Test]
    public void Smoke_ThinsOutAsMuchInABeat()
    {
        foreach (int steps in new[] { 1, 5 })
        {
            var field = Field(steps, r => r.Beats = 8);
            var setup = Alone(field, "rifle-section", ClashPlan.Hold) with { Strikes = (beat, _) => beat == 1 ? new[] { new StrikeLanding(0, new Vec2d(4000, 1000), "A shell") { LethalRadiusM = 30, SuppressionRadiusM = 50 } } : Array.Empty<StrikeLanding>() };
            var levels = field.Runner.Run(setup).Events.OfType<SmokeOnField>().ToDictionary(s => s.Beat, s => (double)s.Levels.Max());
            Assert.That(levels[4] / levels[2], Is.EqualTo(Math.Pow(field.Rules.Smoke.KeptPerBeat, 2)).Within(0.05), $"{steps} steps");
        }
    }

    [Test]
    public void OnlyInContact_ABeatIsFoughtInSteps_AndReportsStayByTheBeat()
    {
        var field = new ClashTestField(coarse: true);
        Assert.That(field.Rules.Steps.PerBeat, Is.EqualTo(5));
        Assert.That(field.Runner.Run(Alone(field, "rifle-section", ClashPlan.Hold, enemyAt: new Vec2d(5900, 3900))).SteppedBeats, Is.Zero, "nobody near");

        var report = field.Runner.Run(field.Meeting(1));
        Assert.That(report.SteppedBeats, Is.InRange(5, field.Rules.Beats - 1));
        Assert.That(report.Events.OfType<GroupMoved>().First(m => m.Beat == 0).GroupId, Is.Positive);
        Assert.That(report.Events.OfType<GroupMoved>().Where(m => m.Beat == 0).GroupBy(m => m.GroupId).Select(m => m.Count()), Is.All.EqualTo(1), "they start far apart, in a whole beat");
        Assert.That(report.Events.OfType<GroupMoved>().GroupBy(m => (m.Beat, m.GroupId)).Max(m => m.Count()), Is.InRange(2, 5));
        Assert.That(report.Events.Select(e => e.Beat), Is.Ordered.And.All.LessThan(field.Rules.Beats));
        Assert.That(report.Events.OfType<SmokeOnField>().GroupBy(s => s.Beat).Select(s => s.Count()), Is.All.EqualTo(1));
        Assert.That(ClashPlayback.Frames(report, field.Rules.Beats), Has.Count.EqualTo(field.Rules.Beats + 1));
        Assert.That(ClashLog.Write(report, field.Data), Does.Contain("beat 2"));
    }

    /// <summary>Data without the steps, as in the saves of older games.</summary>
    [Test]
    public void OldData_KeepWholeBeats()
    {
        var old = JsonConvert.DeserializeObject<GroundClashRulesBlueprint>("{ \"Beats\": 48 }")!;
        Assert.That((old.Steps.PerBeat, old.Steps.SuppressionShare), Is.EqualTo((1, 1.0)));
        var field = new ClashTestField(coarse: true);
        field.Rules.Steps = old.Steps;
        field.Renew();
        var report = field.Runner.Run(field.Meeting(1));
        Assert.That(report.SteppedBeats, Is.Zero);
        Assert.That(report.Events.OfType<GroupMoved>().GroupBy(m => (m.Beat, m.GroupId)).Select(m => m.Count()), Is.All.EqualTo(1));
        Assert.That(JsonConvert.SerializeObject(report), Does.Not.Contain("SteppedBeats"));
    }
}
