using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>
/// Acceptance tests E1 and E2 of the ground combat plan without a game round them: a clash played back from its report ends as it did, and a
/// hit of its log can be fired again. <see cref="ArmyTests"/> has E2 in a saved and loaded game.
/// </summary>
[TestFixture]
public class PlaybackTests
{
    static string Json(object value) => JsonConvert.SerializeObject(value);

    static IReadOnlyList<IReadOnlyList<PlaybackGroup>> EndsAsItDid(ClashReport report, ClashTestField field)
    {
        var frames = ClashPlayback.Frames(report, field.Rules.Beats);
        Assert.That(frames, Has.Count.EqualTo(field.Rules.Beats + 1));
        for (int side = 0; side < 2; side++)
        {
            Assert.That(frames[0].Where(g => g.Side == side).Select(g => (g.State.Id, g.State.PositionM, g.State.Members.Sum(m => m.Count))),
                Is.EqualTo(report.Sides[side].Start.Select(g => (g.Id, g.PositionM, g.Members.Sum(m => m.Count)))));
            // Positions, facings, member counts by condition, morale, suppression, digging, ammunition: all of it.
            Assert.That(Json(frames[^1].Where(g => g.Side == side).Select(g => g.State)), Is.EqualTo(Json(report.Sides[side].End)), "E1");
        }
        return frames;
    }

    [Test]
    public void E1_PlaybackEndsInTheSavedState_ForAttacksAndMeetings()
    {
        var field = new ClashTestField();
        var seen = new HashSet<Type>();
        for (int seed = 1; seed <= 20; seed++)
            foreach (var setup in new[] { field.Attack(seed, ClashPlan.Frontal), field.Attack(seed, ClashPlan.PinAndFlank), field.Meeting(seed) })
            {
                var report = field.Runner.Run(setup);
                EndsAsItDid(report, field);
                EndsAsItDid(GroundBattleJson.Copy(report), field);
                seen.UnionWith(report.Events.Select(e => e.GetType()));
            }
        Assert.That(seen, Is.SupersetOf(new[] { typeof(GroupMoved), typeof(GroupFired), typeof(MemberHit), typeof(GroupPressed), typeof(GroupResupplied), typeof(GroupWithdrew), typeof(GroupLeft), typeof(GroupLaidDownArms) }));
    }

    [Test]
    public void E1_PlaybackEndsInTheSavedState_ForABattleOfDays_WithReinforcementsReservesAndStrikes()
    {
        var field = new ClashTestField();
        var battle = field.Battle(2);
        for (int i = 0; i < 10; i++)
            battle.Join(field.Runner, i % 2, $"Army {i + 3}", field.Force(1, battle.ObjectiveM, true, 0), ArmyPosture.Attack, 180 * (1 - i % 2), battle.WindowOpens, 300);
        battle.Join(field.Runner, 0, "Red relief", field.Force(1, battle.ObjectiveM, true, 0), ArmyPosture.Attack, 90, battle.WindowOpens.AddMinutes(61), 300);
        field.Fight(battle, b =>
        {
            for (int i = 0; i < 6; i++)
                b.StrikeLedger.Add(new StrikeEntry(b.WindowOpens.AddMinutes(20 * i), 0, "100 mm railgun", 1e9, 5000, 80, 0, default, 40));
        }, most: 3);
        var frames = battle.Reports.Select(r => EndsAsItDid(r, field)).ToList();

        var events = battle.Reports.SelectMany(r => r.Events).ToList();
        Assert.That(events.OfType<StrikeLanded>(), Is.Not.Empty);
        Assert.That(battle.Reports[0].OffMapAtStart, Has.Count.GreaterThan(12), "reserves, and the relief");
        Assert.That(frames[0][0].Count(g => !g.OnMap), Is.EqualTo(battle.Reports[0].OffMapAtStart.Count));
        foreach (var entered in battle.Reports[0].Events.OfType<GroupEntered>())
        {
            PlaybackGroup At(int frame) => frames[0][frame].Single(g => g.State.Id == entered.GroupId);
            Assert.That(At(entered.Beat).OnMap, Is.False);
            Assert.That(Enumerable.Range(entered.Beat + 1, 48 - entered.Beat).Select(f => At(f).State.PositionM), Has.Some.EqualTo(entered.AtM).Or.Some.Not.EqualTo(At(0).State.PositionM));
        }
    }

    [Test]
    public void ARowKnowsWhichShotADrawIs()
    {
        var field = new ClashTestField();
        field.Runner.Run(field.Attack(1, ClashPlan.Frontal));
        foreach (var row in field.Runner.TablesAgainst(field.Data.GroundDesigns.Keys.ToHashSet()).SelectMany(t => t.Rows))
        {
            Assert.That(row.Results, Has.Length.EqualTo(row.Shots));
            // Rolls through the middle of each share meet every shot once, each with its own result.
            var drawn = Enumerable.Range(0, row.Shots).Select(i => row.DrawShot((i + 0.5) / row.Shots)).ToList();
            Assert.That(drawn.Select(d => d.Shot).Order(), Is.EqualTo(Enumerable.Range(0, row.Shots)));
            Assert.That(drawn, Has.All.Matches<(GroundCondition Effect, int Shot)>(d => row.Results[d.Shot] == DuelRow.ResultOf(d.Effect)));
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void E2_EveryShotOfAClashFiredAgain_DoesWhatTheLogSays(bool coarse)
    {
        var field = coarse ? new ClashTestField(coarse: true) : BattleTests.FullField();
        var report = GroundBattleJson.Copy(field.Runner.Run(field.Attack(3, ClashPlan.PinAndFlank)));
        var tables = GroundBattleJson.Copy(field.Runner.TablesAgainst(field.Data.GroundDesigns.Keys.ToHashSet()));
        // As after a load: nothing but the report and the tables is left of the runner that fought it.
        var later = field.NewRunner();
        var shots = report.Events.OfType<MemberHit>().DistinctBy(h => (h.DesignId, h.Shot)).ToList();
        var effects = new Dictionary<GroundCondition, int>();
        foreach (var hit in shots)
        {
            var again = later.Replay(hit, tables, out string problem);
            Assert.That(again, Is.Not.Null, problem);
            Assert.That(again!.Effect, Is.EqualTo(hit.Shot!.Effect), $"E2: {hit}");
            Assert.That(GroundConditions.Add(hit.Before, again.Effect), Is.EqualTo(hit.After), "E2");
            effects[again.Effect] = effects.GetValueOrDefault(again.Effect) + 1;
        }
        TestContext.Out.WriteLine($"{shots.Count} different shots: {string.Join(", ", effects.Select(e => $"{e.Value} x {e.Key}"))}");
        Assert.That(effects, Has.Count.GreaterThan(3));
        Assert.That(shots.Select(h => h.Shot!.Shot), Has.Some.GreaterThanOrEqualTo(field.Data.GroundCombatRules[Pulsar4X.Api.CoreIds.GroundCombatRules].EarlyStopShots), "also of those fired second");
    }

    [Test]
    public void AHitCannotBeFiredAgain_WhenItWasAStrike_OrTheDataHaveChanged()
    {
        var field = new ClashTestField(coarse: true);
        var report = field.Runner.Run(field.Attack(1, ClashPlan.Frontal));
        var tables = field.Runner.TablesAgainst(field.Data.GroundDesigns.Keys.ToHashSet());
        var hit = report.Events.OfType<MemberHit>().First();
        Assert.That(field.Runner.Replay(hit with { ByGroupId = -1, Shot = null }, tables, out string strike), Is.Null);
        Assert.That(strike, Does.Contain("strike"));
        Assert.That(field.Runner.Replay(hit with { Shot = hit.Shot! with { Shot = -1 } }, tables, out string old), Is.Null);
        Assert.That(old, Does.Contain("before"));
        field.Data.GroundRounds[hit.Shot!.RoundId].MassKg *= 2;
        Assert.That(field.NewRunner().Replay(hit, tables, out string changed), Is.Null);
        Assert.That(changed, Does.Contain("changed"));
    }

    [Test]
    public void TheLogGivesEachHitToTheFireItCameFrom()
    {
        var field = new ClashTestField(coarse: true);
        var report = field.Runner.Run(field.Attack(2, ClashPlan.Frontal));
        var lines = ClashLog.Lines(report, field.Data);
        Assert.That(lines.SelectMany(l => l.Hits).Order(), Is.EqualTo(report.Events.Select((e, i) => (e, i)).Where(e => e.e is MemberHit).Select(e => e.i)), "every hit once");
        foreach (var line in lines.Where(l => report.Events[l.Event] is GroupFired))
            Assert.That(line.Hits, Has.Count.EqualTo(((GroupFired)report.Events[line.Event]).Hits), line.Text);
    }
}
