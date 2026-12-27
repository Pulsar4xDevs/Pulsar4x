using System;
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

/// <summary>
/// Medics and mechanics: whom they save stays out of the clash all the same, losses shake their side less, and between clashes and after
/// the battle more of the wounded and of the broken vehicles come back.
/// </summary>
[TestFixture]
public class MedicMechanicTests
{
    static readonly string[] _gear = { "medical-kit", "field-hospital", "field-toolkit", "recovery-rig" };

    /// <param name="care">False: the same units, whose gear does nothing.</param>
    static ClashTestField Field(bool care = true)
    {
        var field = new ClashTestField(coarse: true);
        if (!care)
            foreach (string id in _gear)
                (field.Data.GroundComponents[id].MedicalCare, field.Data.GroundComponents[id].RepairSkill) = (0, 0);
        field.Renew();
        return field;
    }

    static GroundBattleRulesBlueprint BattleRules(ClashTestField field) => field.Data.GroundCombatRules[CoreIds.GroundCombatRules].Battle!;
    static bool Person(ClashTestField field, string design) => field.Data.GroundDesigns[design].Species != "";
    static bool Falls(MemberHit h) => (h.After & ~h.Before & GroundCondition.Out) != 0;
    static bool Saved(MemberHit h) => (h.After & ~h.Before & GroundCondition.Stabilised) != 0;

    /// <summary>The test attack, with medics in the rifle sections and a recovery truck with the tanks.</summary>
    static ClashSetup Attack(ClashTestField field, int seed)
    {
        var setup = field.Attack(seed, ClashPlan.Frontal);
        string Instead(string group) => group switch { "rifle-section" => "rifle-section-medic", "tank-squad" => "tank-squad-recovery", _ => group };
        return setup with
        {
            Sides = setup.Sides.Select(s => s with
            {
                Groups = s.Groups.Select(g => GroupState.Fresh(g.Id, field.Data.GroundGroups[Instead(g.GroupDesignId)], 1, g.PositionM, g.FacingDeg, g.DugIn, field.Runner)).ToList(),
            }).ToList(),
        };
    }

    [Test]
    public void TheStockUnits_CanBeRaised_AndNeedNoWeapon()
    {
        var data = Field().Data;
        foreach (string id in new[] { "medic", "mechanic", "ambulance", "recovery-truck" })
        {
            var design = data.GroundDesigns[id];
            Assert.That(GroundDesigner.Problem(design, 1, data), Is.Null, id);
            Assert.That(design.Components.Any(c => data.GroundComponents[c].Kind == GroundComponentKind.Gun), Is.False, id);
            var bare = new GroundDesignBlueprint { UniqueID = "bare", Species = design.Species, Components = design.Components.Where(c => !_gear.Contains(c) && c != "supply-rack").ToList() };
            Assert.That(GroundDesigner.Problem(bare, 1, data), Does.Contain("the gear of a medic or a mechanic"), id);
        }
        var piece = Field().Runner.PieceOf("ambulance");
        Assert.That((piece.MedicalCare, piece.RepairSkill), Is.EqualTo((25.0, 0.0)));
        Assert.That(GroundDesigner.Describe(data.GroundComponents["medical-kit"], data), Does.StartWith("medic for 5 people"));
        Assert.That(GroundDesigner.Describe(data.GroundComponents["field-toolkit"], data), Does.StartWith("mechanic for 1 vehicle"));

        var armed = new GroundDesignBlueprint { UniqueID = "armed", Species = "species-human", Components = { "uniform", "rifle", "rifle-magazines", "medical-kit" } };
        Assert.That(GroundDesigner.Problem(armed, 1, data), Is.Null);
        armed.Components.Add("light-machine-gun");
        Assert.That(GroundDesigner.Problem(armed, 1, data), Is.EqualTo("A soldier carries one weapon."));
        Assert.That(GroundFormations.Expand(new Dictionary<string, int> { ["field-support"] = 1 }, data, out _)!.Keys, Is.EquivalentTo(new[] { "medical-team", "repair-team", "supply-column" }));
    }

    [Test]
    public void InAClash_SomeAreSaved_AndNobodyComesBackInIt()
    {
        var field = Field();
        // Without body armour, so that enough of them are hit to count.
        field.Data.GroundGroups["rifle-section-medic"].Members = new() { ["rifle-soldier"] = 9, ["medic"] = 1 };
        var hits = new List<MemberHit>();
        for (int seed = 1; seed <= 40; seed++)
        {
            var report = field.Runner.Run(Attack(field, seed));
            hits.AddRange(report.Events.OfType<MemberHit>());
            var frames = ClashPlayback.Frames(report, field.Rules.Beats);
            for (int n = 1; n < frames.Count; n++)
                for (int i = 0; i < frames[n].Count; i++)
                    foreach (var flag in new[] { GroundCondition.Out, GroundCondition.MobilityOut, GroundCondition.WeaponOut })
                        Assert.That(frames[n][i].State.CountWithAny(flag), Is.GreaterThanOrEqualTo(frames[n - 1][i].State.CountWithAny(flag)), $"seed {seed}, beat {n}: {flag}");
        }
        var people = hits.Where(h => Falls(h) && Person(field, h.DesignId)).ToList();
        var vehicles = hits.Where(h => Falls(h) && !Person(field, h.DesignId)).ToList();
        TestContext.Out.WriteLine($"{people.Count(Saved)} of {people.Count} people and {vehicles.Count(Saved)} of {vehicles.Count} vehicles saved");
        Assert.That(people.Count(Saved) / (double)people.Count, Is.InRange(0.1, field.Rules.Care.MostPeopleSaved));
        Assert.That(vehicles.Count(Saved), Is.GreaterThan(0));
        Assert.That(hits, Has.None.Matches<MemberHit>(h => (h.After & GroundCondition.Stabilised) != 0 && ((h.After & GroundCondition.Out) == 0 || (h.After & GroundCondition.Catastrophic) != 0)));
        Assert.That(hits.Where(h => Saved(h) && Person(field, h.DesignId)).Select(h => ClashLog.Words(h.After, true)), Is.All.EqualTo("out of action but alive"));
    }

    [Test]
    public void TheOrderOfTheGroups_DoesNotMatter_AndWithoutGearNothingIsSaved()
    {
        var field = Field();
        string Text(ClashRunner runner) => JsonConvert.SerializeObject(runner.Run(Attack(field, 3)).Events);
        Assert.That(Text(field.NewRunner(backwards: true)), Is.EqualTo(Text(field.Runner)));
        var without = Field(care: false);
        Assert.That(without.Runner.Run(Attack(without, 3)).Events.OfType<MemberHit>(), Is.Not.Empty.And.None.Matches<MemberHit>(h => (h.After & GroundCondition.Stabilised) != 0));
    }

    /// <summary>The morale that one group has left after a blast that hits it in the first beat, and how many it took out.</summary>
    static (double Morale, int Out, int Hurt) AfterABlast(bool care, string group, bool supportFromBehind, double lethalM)
    {
        var field = Field(care);
        var setup = field.Meeting(1);
        var hit = setup.Sides[0].Groups[2];
        var groups = setup.Sides[0].Groups.Where(g => g.Id != hit.Id).Append(GroupState.Fresh(hit.Id, field.Data.GroundGroups[group], 1, hit.PositionM, 0, 0, field.Runner)).ToList();
        if (supportFromBehind)
            groups.AddRange(Enumerable.Range(0, 3).Select(i => GroupState.Fresh(90 + i, field.Data.GroundGroups["medical-team"], 1, hit.PositionM + new Vec2d(-600, 100 * i), 0, 0, field.Runner)));
        var report = field.Runner.Run(setup with
        {
            Sides = new[] { setup.Sides[0] with { Groups = groups }, setup.Sides[1] },
            Strikes = (beat, _) => beat == 0 ? new[] { new StrikeLanding(1, hit.PositionM, "a test", lethalM, 60) } : Array.Empty<StrikeLanding>(),
        });
        var hits = report.Events.OfType<MemberHit>().Where(h => h.Beat == 0 && h.GroupId == hit.Id).ToList();
        return (report.Events.OfType<GroupPressed>().First(p => p.Beat == 0 && p.GroupId == hit.Id).Morale, hits.Count(Falls), hits.Count);
    }

    [TestCase("rifle-section-medic", false, 12)]
    [TestCase("tank-squad-recovery", false, 40)]
    [TestCase("rifle-section", true, 12)]
    public void TheSameLosses_CostLessMorale_ButOnlyUpToTheCap(string group, bool supportFromBehind, double lethalM)
    {
        var with = AfterABlast(true, group, supportFromBehind, lethalM);
        var without = AfterABlast(false, group, supportFromBehind, lethalM);
        double saved = (with.Morale - without.Morale) / (100 - without.Morale);
        TestContext.Out.WriteLine(FormattableString.Invariant($"{without.Hurt} hit, {without.Out} out: morale {without.Morale:0.0} without, {with.Morale:0.0} with; {saved:P0} saved"));
        Assert.That((with.Out, with.Hurt), Is.EqualTo((without.Out, without.Hurt)), "the same are out of the fight");
        Assert.That(without.Hurt, Is.GreaterThan(0));
        Assert.That(saved, Is.InRange(0.02, 0.37), "35 %, and what a beat gives back for other reasons");
    }

    [Test]
    public void InsideABuilding_MedicsSaveSome_AndLossesCostLessMorale()
    {
        int saved = 0, softer = 0;
        for (int seed = 1; seed <= 12; seed++)
        {
            var fights = new[] { true, false }.Select(care =>
            {
                var field = Field(care);
                var clash = new InteriorClash(field.Runner);
                var map = InteriorMaps.Of(field.Data.GroundStructures["hab-block"], new RoomAir(21, 80), field.Data.GroundCombatRules[CoreIds.GroundCombatRules].Interior!);
                InteriorGroup Group(int id, int side, int room, string design) => clash.Group(side, room, GroupState.Fresh(id, field.Data.GroundGroups[design], 1, default, 0, 0, field.Runner));
                var fight = clash.Start(SeedTree.Root(seed), map, new[]
                {
                    Group(1, 0, InteriorMap.Outside, "assault-section"), Group(2, 0, InteriorMap.Outside, "assault-section"),
                    Group(101, 1, map.Rooms.Single(r => r.Name == "hall").Id, "rifle-section-medic"), Group(102, 1, map.Rooms.Single(r => r.Name == "life support").Id, "rifle-section-medic"),
                });
                var frames = new List<InteriorFight> { fight };
                while (fight.Outcome == InteriorOutcome.Undecided)
                    frames.Add(fight = clash.Run(fight, 1));
                return frames;
            }).ToArray();
            var with = fights[0];
            saved += with[^1].Groups.Sum(g => g.State.CountWithAny(GroundCondition.Stabilised));
            Assert.That(fights[1][^1].Groups.Sum(g => g.State.CountWithAny(GroundCondition.Stabilised)), Is.Zero);
            for (int n = 1; n < with.Count; n++)
                foreach (var (before, after) in with[n - 1].Groups.Zip(with[n].Groups))
                    Assert.That(after.State.CountWithAny(GroundCondition.Out), Is.GreaterThanOrEqualTo(before.State.CountWithAny(GroundCondition.Out)), "nobody comes back");

            // Until the first defender is hit both are the same fight, and in that beat the same are hit.
            static int Hit(InteriorFight f, int group) => f.Groups.Single(g => g.State.Id == group).State.Members.Where(m => m.Condition != GroundCondition.NoEffect).Sum(m => m.Count);
            int first = Enumerable.Range(1, Math.Min(with.Count, fights[1].Count) - 1).FirstOrDefault(n => Hit(with[n], 101) + Hit(with[n], 102) > 0);
            if (first == 0)
                continue;
            foreach (int id in new[] { 101, 102 })
            {
                double Morale(List<InteriorFight> f) => f[first].Groups.Single(g => g.State.Id == id).State.Morale;
                Assert.That(Hit(with[first], id), Is.EqualTo(Hit(fights[1][first], id)));
                Assert.That(Morale(with), Is.GreaterThanOrEqualTo(Morale(fights[1])));
                if (Morale(with) > Morale(fights[1]))
                    softer++;
            }
        }
        TestContext.Out.WriteLine($"{saved} saved, {softer} groups less shaken by the first losses");
        Assert.That(saved, Is.GreaterThan(0));
        Assert.That(softer, Is.GreaterThan(6));
    }

    static GroupState With(ClashTestField field, int id, string group, params GroupMembers[] members)
        => GroupState.Fresh(id, field.Data.GroundGroups[group], 1, default, 0, 0, field.Runner) with { Members = members };

    /// <summary>
    /// The first morning of Red's army, when the clash before left it 20 wounded, 10 dead, 4 tanks without a track or gun and 4 knocked out
    /// but not lost, over many seeds.
    /// </summary>
    static (double Fit, double Broken, double KnockedOut, double Supplies, int ToTheRear, string Note) Morning(bool care)
    {
        var field = Field(care);
        const int seeds = 40;
        double fit = 0, broken = 0, knockedOut = 0, supplies = 0;
        int rear = 0;
        string note = "";
        for (int seed = 1; seed <= seeds; seed++)
        {
            var battle = field.Battle(seed);
            battle.OpenWindow(field.Runner);
            battle.CloseWindow(field.Runner);
            var red = battle.Armies[0];
            red.Wounded.Clear();
            red.Groups = Enumerable.Range(1, 5).Select(i => With(field, 1000 + i, "rifle-section", new GroupMembers("rifle-soldier", GroundCondition.NoEffect, 4),
                    new GroupMembers("rifle-soldier", GroundCondition.CrewHurt, 2), new GroupMembers("rifle-soldier", GroundCondition.Out | GroundCondition.Stabilised, 2), new GroupMembers("rifle-soldier", GroundCondition.Out, 2)))
                .Concat(Enumerable.Range(1, 4).Select(i => With(field, 1010 + i, "tank-squad", new GroupMembers("tank", GroundCondition.MobilityOut, 1), new GroupMembers("tank", i % 2 == 0 ? GroundCondition.WeaponOut : GroundCondition.MobilityOut, 1),
                    new GroupMembers("tank", GroundCondition.Out | GroundCondition.Stabilised, 1))))
                .Append(With(field, 1021, "supply-column", new GroupMembers("supply-truck", GroundCondition.NoEffect, 4)))
                .Append(With(field, 1022, "medical-team", new GroupMembers("medic", GroundCondition.NoEffect, 4), new GroupMembers("ambulance", GroundCondition.NoEffect, 1)))
                .Append(With(field, 1023, "repair-team", new GroupMembers("mechanic", GroundCondition.NoEffect, 4), new GroupMembers("recovery-truck", GroundCondition.NoEffect, 2))).ToList();
            battle.OpenWindow(field.Runner);
            var members = red.Groups.SelectMany(g => g.Members).ToList();
            int Count(string design, Func<GroundCondition, bool> which) => members.Where(m => m.DesignId == design && which(m.Condition)).Sum(m => m.Count);
            Assert.That(members.Where(m => Person(field, m.DesignId)), Has.All.Matches<GroupMembers>(m => m.Condition == GroundCondition.NoEffect || GroundConditions.IsLost(m.Condition)));
            fit += Count("rifle-soldier", c => c == GroundCondition.NoEffect);
            broken += Count("tank", c => (c & GroundCondition.Out) == 0 && c != GroundCondition.NoEffect);
            knockedOut += Count("tank", c => (c & GroundCondition.Out) != 0);
            supplies += red.Groups.Sum(g => g.Ammo.GetValueOrDefault(ClashRunner.Supplies));
            rear += red.Wounded.Values.Sum();
            Assert.That(red.Wounded.Values.Sum() + Count("rifle-soldier", c => c == GroundCondition.NoEffect), Is.EqualTo(40), "20 who were fit and 20 wounded, none of them counted twice");
            note = battle.Notes.Last(n => n.Text.StartsWith("Red army") && n.Text.Contains("wounded taken away")).Text;
        }
        TestContext.Out.WriteLine(note);
        return (fit / seeds, broken / seeds, knockedOut / seeds, supplies / seeds, rear, note);
    }

    [Test]
    public void ByTheMorning_MoreAreBack_AndMoreVehiclesRun()
    {
        var with = Morning(true);
        var without = Morning(false);
        TestContext.Out.WriteLine($"with {with}\nwithout {without}");
        Assert.That(without.Fit, Is.EqualTo(20), "nobody comes back while the battle goes on");
        Assert.That(with.Fit, Is.InRange(23, 26), "a quarter of the 20 wounded");
        Assert.That(with.Broken, Is.LessThan(without.Broken * 0.6));
        Assert.That(with.KnockedOut, Is.LessThan(without.KnockedOut * 0.6));
        Assert.That(with.Note, Does.Contain("more back in their groups thanks to the medics"));
        Assert.That(without.Note, Does.Contain("20 wounded taken away, ").And.Not.Contain("medics"));
    }

    [Test]
    public void AfterTheBattle_MoreOfTheWoundedReturn_MoreVehiclesRun_AndItTakesSupplies()
    {
        (int People, int Tanks, int Supplies) Home(bool care, int medics, int wounded, bool supplied)
        {
            var field = Field(care);
            var groups = new List<GroupState>
            {
                With(field, 1, "rifle-section", new GroupMembers("rifle-soldier", GroundCondition.NoEffect, 1), new GroupMembers("rifle-soldier", GroundCondition.Out | GroundCondition.CrewHurt | GroundCondition.CarriedOff, wounded - 4),
                    new GroupMembers("rifle-soldier", GroundCondition.Out | GroundCondition.Stabilised, 4), new GroupMembers("rifle-soldier", GroundCondition.Out, 5)),
                With(field, 2, "tank-squad", new GroupMembers("tank", GroundCondition.NoEffect, 1), new GroupMembers("tank", GroundCondition.MobilityOut, 1), new GroupMembers("tank", GroundCondition.WeaponOut, 1),
                    new GroupMembers("tank", GroundCondition.Out | GroundCondition.Stabilised, 1), new GroupMembers("tank", GroundCondition.Out, 1)),
                With(field, 3, "repair-team", new GroupMembers("mechanic", GroundCondition.NoEffect, 4)),
                With(field, 4, "supply-column", new GroupMembers("supply-truck", GroundCondition.NoEffect, 4)) with { Ammo = new Dictionary<string, int> { [ClashRunner.Supplies] = supplied ? 1000 : 0 } },
            };
            if (medics > 0)
                groups.Add(With(field, 5, "medical-team", new GroupMembers("medic", GroundCondition.NoEffect, medics)));
            groups[2] = groups[2] with { Ammo = new Dictionary<string, int>() };
            var home = GroundBattle.TakeHome(groups, new Dictionary<string, int> { ["rifle-soldier"] = wounded - 4 }, field.Runner);
            Assert.That(home.SelectMany(g => g.Members), Has.None.Matches<GroupMembers>(m => Person(field, m.DesignId) && (m.Condition & GroundCondition.Stabilised) != 0));
            int Fit(string design) => home.SelectMany(g => g.Members).Where(m => m.DesignId == design && m.Condition == GroundCondition.NoEffect).Sum(m => m.Count);
            return (Fit("rifle-soldier") - 1, Fit("tank") - 1, home.Sum(g => g.Ammo.GetValueOrDefault(ClashRunner.Supplies)));
        }

        Assert.That(Home(false, 4, 20, true), Is.EqualTo((10, 0, 1000)), "without care: half of the wounded, and no repairs");
        Assert.That(Home(true, 4, 20, true), Is.EqualTo((16, 2, 800)), "all the care there is: 80 %; 100 supplies for 20 wounded, and 50 for each of 2 repairs");
        int[] back = Enumerable.Range(0, 5).Select(medics => Home(true, medics, 40, true).People).ToArray();
        TestContext.Out.WriteLine("of 40 wounded, by medics: " + string.Join(", ", back));
        Assert.That(back, Is.Ordered);
        Assert.That(back[1] - back[0], Is.GreaterThanOrEqualTo(back[4] - back[3]), "the first medic does most");
        Assert.That(back[4], Is.LessThan(32), "never more than 80 %");
        Assert.That(Home(true, 4, 20, false), Is.EqualTo((13, 0, 0)), "without supplies the care counts for half, and nothing is repaired");
    }

    [Test]
    public void AfterAnAssault_ThoseKeptAlive_AreAmongTheWounded()
    {
        var field = Field();
        var wounded = new Dictionary<string, int>();
        var carried = ColonyAssaults.CarryOff(With(field, 1, "rifle-section-medic", new GroupMembers("medic", GroundCondition.NoEffect, 2),
            new GroupMembers("rifle-soldier-armoured", GroundCondition.CrewHurt, 4), new GroupMembers("rifle-soldier-armoured", GroundCondition.Out | GroundCondition.Stabilised, 4)), wounded);
        Assert.That(wounded["rifle-soldier-armoured"], Is.EqualTo(4));
        var home = GroundBattle.TakeHome(new[] { carried }, wounded, field.Runner).Single();
        Assert.That(home.Members.Where(m => m.DesignId == "rifle-soldier-armoured" && m.Condition == GroundCondition.NoEffect).Sum(m => m.Count), Is.InRange(5, 6), "of 8, with 2 medics who have no supplies");
        Assert.That(home.CountWithAny(GroundCondition.Stabilised), Is.Zero);
    }
}
