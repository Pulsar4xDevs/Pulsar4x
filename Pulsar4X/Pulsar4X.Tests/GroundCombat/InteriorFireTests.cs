using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Who shoots at whom in one beat inside, and who gets the kills: several groups of both sides in one room.</summary>
[TestFixture]
public class InteriorFireTests
{
    ClashTestField _field = null!;
    GroundInteriorRulesBlueprint _rules = null!;

    [SetUp]
    public void Basemod()
    {
        _field = new ClashTestField(coarse: true);
        _rules = _field.Data.GroundCombatRules[CoreIds.GroundCombatRules].Interior!;
    }

    /// <summary>Rifle sections, all in one room. The attackers are 1, 2, ..., the defenders 101, 102, ...</summary>
    InteriorFight InOneRoom(int seed, int attackers, int defenders)
    {
        var clash = new InteriorClash(_field.Runner);
        var plan = new GroundStructureBlueprint
        {
            UniqueID = "room", Name = "room", Rooms = { new() { Id = "a", Name = "a", VolumeM3 = 1000, Cover = 0.4, Objective = true } },
            Passages = { new() { From = "outside", To = "a", Kind = PassageKind.Door, State = PassageState.Locked, AreaM2 = 2, HitPoints = 1000 } },
        };
        InteriorGroup Of(int id, int side) => clash.Group(side, 0, GroupState.Fresh(id, _field.Data.GroundGroups["rifle-section"], 1, default, 0, 0, _field.Runner));
        return clash.Start(SeedTree.Root(seed), InteriorMaps.Of(plan, new RoomAir(21, 80), _rules),
            Enumerable.Range(1, attackers).Select(i => Of(i, 0)).Concat(Enumerable.Range(101, defenders).Select(i => Of(i, 1))));
    }

    InteriorFight OneBeat(InteriorFight start, double hitChance)
    {
        _rules.HitChance = hitChance;
        return new InteriorClash(_field.Runner).Run(start, 1);
    }

    static int Rounds(InteriorFight fight, int group) => fight.Events.OfType<GroupFired>().Where(f => f.GroupId == group).Sum(f => f.Rounds);
    static int Ammo(InteriorFight fight, int group) => fight.Groups.Single(g => g.State.Id == group).State.Ammo.Values.Sum();
    static int Standing(InteriorFight fight, int side) => fight.Groups.Where(g => g.Side == side).Sum(g => g.State.Members.Sum(m => m.Count) - g.State.CountWithAny(GroundCondition.Out));
    static bool Falls(MemberHit hit) => (hit.Before & GroundCondition.Out) == 0 && (hit.After & GroundCondition.Out) != 0;

    [Test]
    public void GroupsSpreadTheirFire_OverTheEnemiesInTheRoom()
    {
        for (int seed = 1; seed <= 20; seed++)
        {
            var shots = OneBeat(InOneRoom(seed, 3, 3), 0).Events.OfType<GroupFired>().ToList();
            Assert.That(shots.Where(s => s.GroupId < 100).Select(s => s.TargetId).Distinct(), Is.EquivalentTo(new[] { 101, 102, 103 }), $"seed {seed}");
            Assert.That(shots.Where(s => s.GroupId > 100).Select(s => s.TargetId).Distinct(), Is.EquivalentTo(new[] { 1, 2, 3 }), $"seed {seed}");
        }
    }

    [Test]
    public void NobodyShootsAtTheFallen_ButAtTheNextGroup()
    {
        int wentOn = 0;
        for (int seed = 1; seed <= 20; seed++)
        {
            var start = InOneRoom(seed, 4, 2);
            var fight = OneBeat(start, 1);
            var hits = fight.Events.OfType<MemberHit>().ToList();
            Assert.That(hits.Count(Falls), Is.GreaterThan(10));
            Assert.That(hits.Where(h => (h.Before & GroundCondition.Out) != 0), Is.Empty, $"seed {seed}");
            Assert.That(fight.Events.OfType<GroupFired>().Sum(f => f.Hits), Is.EqualTo(hits.Count));
            wentOn += fight.Events.OfType<GroupFired>().GroupBy(f => f.GroupId).Count(g => g.Select(f => f.TargetId).Distinct().Count() > 1);
            foreach (var group in start.Groups.Select(g => g.State.Id))
                Assert.That(Ammo(start, group) - Ammo(fight, group), Is.EqualTo(Rounds(fight, group)), "they spend what they fire");
        }
        Assert.That(wentOn, Is.GreaterThan(0), "a group whose target is down fires at another");
    }

    [Test]
    public void WhenNobodyStandsAnyMore_TheRestIsNotFired()
    {
        var start = InOneRoom(1, 5, 1);
        int Spent(double hitChance, out InteriorFight fight)
        {
            var after = fight = OneBeat(start, hitChance);
            return Enumerable.Range(1, 5).Sum(g => Ammo(start, g) - Ammo(after, g));
        }
        int all = Spent(0, out _), some = Spent(1, out var fight);
        TestContext.Out.WriteLine($"{some} rounds of {all}");
        Assert.That(Standing(fight, 1), Is.Zero);
        Assert.That(some, Is.InRange(1, all / 2));
    }

    [Test]
    public void TheKills_DoNotGoToTheLowestIds()
    {
        var kills = new int[5];
        for (int seed = 1; seed <= 200; seed++)
            foreach (var hit in OneBeat(InOneRoom(seed, 4, 1), 1).Events.OfType<MemberHit>().Where(h => h.ByGroupId < 100 && Falls(h)))
                kills[hit.ByGroupId]++;
        TestContext.Out.WriteLine(string.Join(", ", kills.Skip(1)));
        foreach (int of in kills.Skip(1))
            Assert.That(of, Is.EqualTo(kills.Sum() / 4.0).Within(20).Percent);
    }

    /// <summary>The defenders fire as many rounds when all of them fall in the beat as when nobody does.</summary>
    [Test]
    public void WhoeverWasAliveAtTheStartOfTheBeat_ShootsBack()
    {
        for (int seed = 1; seed <= 20; seed++)
        {
            var start = InOneRoom(seed, 8, 1);
            var (unhurt, wiped) = (OneBeat(start, 0), OneBeat(start, 1));
            Assert.That((Standing(unhurt, 1) > 0, Standing(wiped, 1)), Is.EqualTo((true, 0)));
            Assert.That(Standing(wiped, 0), Is.GreaterThan(0), "somebody is left to shoot at");
            Assert.That(Rounds(wiped, 101), Is.EqualTo(Rounds(unhurt, 101)).And.GreaterThan(0));
            Assert.That(wiped.Events.OfType<MemberHit>().Count(h => h.ByGroupId == 101), Is.GreaterThan(0));
        }
    }

    [Test]
    public void TheSameSeed_GivesTheSameBeat_InAnyOrderOfTheGroups()
    {
        for (int seed = 1; seed <= 20; seed++)
        {
            var start = InOneRoom(seed, 4, 3);
            string once = JsonConvert.SerializeObject(OneBeat(start, 0.5));
            Assert.That(JsonConvert.SerializeObject(OneBeat(start, 0.5)), Is.EqualTo(once));
            Assert.That(JsonConvert.SerializeObject(new InteriorClash(_field.NewRunner(backwards: true)).Run(start, 1)), Is.EqualTo(once));
        }
    }
}
