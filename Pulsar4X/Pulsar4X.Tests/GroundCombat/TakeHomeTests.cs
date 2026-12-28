using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Who comes back when a battle is over: half of those carried off hurt, and none of the dead, who have wounds too.</summary>
[TestFixture]
public class TakeHomeTests
{
    const string Rifleman = "rifle-soldier";
    const GroundCondition Dead = GroundCondition.CrewHurt | GroundCondition.Out;

    ClashTestField _field = null!;

    [OneTimeSetUp]
    public void Basemod() => _field = new ClashTestField(coarse: true);

    GroupState Group(int id, params (GroundCondition Condition, int Count)[] members)
        => GroupState.Fresh(id, _field.Data.GroundGroups["rifle-section"], 1, default, 0, 0, _field.Runner) with { Members = members.Select(m => new GroupMembers(Rifleman, m.Condition, m.Count)).ToList() };

    static int Fit(GroupState g) => g.Members.Where(m => m.Condition == GroundCondition.NoEffect).Sum(m => m.Count);
    static int People(GroupState g) => g.Members.Sum(m => m.Count);

    /// <summary>As an assault on a colony and the boarding of a ship end.</summary>
    [Test]
    public void TheDead_NeitherComeBack_NorTakeThePlaceOfTheWounded()
    {
        // The dead stand first, in a group of their own and in front of the wounded.
        var wounded = new Dictionary<string, int>();
        var groups = new[] { Group(1, (GroundCondition.NoEffect, 4), (Dead, 6)), Group(2, (GroundCondition.NoEffect, 1), (Dead | GroundCondition.WeaponOut, 3), (GroundCondition.CrewHurt, 5), (GroundCondition.CrewHurt | GroundCondition.MobilityOut, 1)) }
            .Select(g => ColonyAssaults.CarryOff(g, wounded)).ToList();
        Assert.That(wounded[Rifleman], Is.EqualTo(6));

        var home = GroundBattle.TakeHome(groups, wounded, _field.Runner);
        Assert.That(home.Select(Fit), Is.EqualTo(new[] { 4, 1 + 3 }), "half of the six, all in their own group");
        Assert.That(home.Select(g => g.CountWithAny(GroundCondition.Out)), Is.EqualTo(new[] { 6, 6 }));
        Assert.That(home.Select(People), Is.EqualTo(new[] { 10, 10 }));

        // Whoever was left behind then is not there to be brought back by the wounded of the next battle.
        var next = GroundBattle.TakeHome(home, new Dictionary<string, int> { [Rifleman] = 10 }, _field.Runner);
        Assert.That(next.Select(Fit), Is.EqualTo(new[] { 4, 4 }));
    }

    [Test]
    public void AGroupOfDeadOnly_IsGone_WhateverIsCounted()
        => Assert.That(GroundBattle.TakeHome(new[] { Group(1, (Dead, 10)) }, new Dictionary<string, int> { [Rifleman] = 10 }, _field.Runner), Is.Empty);

    /// <summary>Whole battles, over several nights.</summary>
    [Test]
    public void AfterABattle_HalfOfTheWoundedAreBack_AndNobodyElse()
    {
        double share = _field.Data.GroundCombatRules[CoreIds.GroundCombatRules].Battle!.WoundedReturnShare;
        int deadWithWounds = 0, wounded = 0;
        for (int seed = 1; seed <= 4; seed++)
        {
            var battle = _field.Fight(_field.Battle(seed));
            foreach (var army in battle.Armies)
            {
                int CarriedOff(GroupState g) => g.CountWithAny(GroundCondition.CarriedOff);
                Assert.That(army.Groups.Sum(CarriedOff), Is.EqualTo(army.Wounded.Values.Sum()), "each of the wounded is still known");
                deadWithWounds += army.Groups.Sum(g => g.Members.Where(m => (m.Condition & Dead) == Dead && (m.Condition & GroundCondition.CarriedOff) == 0).Sum(m => m.Count));
                wounded += army.Wounded.Values.Sum();

                var before = army.Groups.ToDictionary(g => g.Id);
                var home = battle.TakeHome(army, _field.Runner);
                int Back(GroupState g) => Fit(g) - Fit(before[g.Id]);
                Assert.That(home.Sum(Back), Is.EqualTo(army.Wounded.Values.Sum(w => (int)Math.Round(w * share))));
                Assert.That(home.All(g => Back(g) >= 0 && Back(g) <= CarriedOff(before[g.Id]) && People(g) == People(before[g.Id]) && CarriedOff(g) == 0), Is.True);
            }
        }
        TestContext.Out.WriteLine($"{wounded} carried off, {deadWithWounds} dead with wounds");
        Assert.That((wounded > 0, deadWithWounds > 0), Is.EqualTo((true, true)), "both kinds were there");
    }
}
