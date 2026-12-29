using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Infantry in transports: who finds a seat, and how they ride, get out and bail out in a clash.</summary>
[TestFixture]
public class TransportTests
{
    const int Seeds = 24;

    static readonly ClashTestField Field = new();

    static string Json(object value) => JsonConvert.SerializeObject(value);

    static GroupState Group(int id, string design, Vec2d at = default, bool east = true, double dugIn = 0) => GroupState.Fresh(id, Field.Data.GroundGroups[design], 1, at, east ? 0 : 180, dugIn, Field.Runner);

    /// <summary>Two sections and what carries them, from 2300 m away against a position on the ridge.</summary>
    static ClashSetup Attack(int seed, string transport, string enemy = "rifle-section", int enemies = 2, ClashPlan plan = ClashPlan.Frontal)
    {
        var terrain = Field.Terrain(seed);
        var crest = terrain.CrestM;
        var start = crest + new Vec2d(-2300, 0);
        return new ClashSetup(SeedTree.Root(seed), 0, terrain, 1.225, crest, new[]
        {
            new ClashSide("Red", plan, new Vec2d(0, crest.Y), new[] { Group(1, "rifle-section", start), Group(2, "rifle-section", start + new Vec2d(0, 150)), Group(3, transport, start + new Vec2d(-100, 75)) }),
            new ClashSide("Blue", ClashPlan.Hold, new Vec2d(terrain.LengthM, crest.Y), Enumerable.Range(0, enemies).Select(i => Group(101 + i, enemy, crest + new Vec2d(-150, 150 * i), false, 2)).ToList()),
        });
    }

    static ClashReport[] Run(Func<int, ClashSetup> setup, ClashRunner? runner = null)
    {
        var reports = new ClashReport[Seeds];
        Parallel.For(0, Seeds, new ParallelOptions { MaxDegreeOfParallelism = 3 }, i => reports[i] = (runner ?? Field.Runner).Run(setup(i + 1)));
        return reports;
    }

    [Test]
    public void EachSectionRidesWhole_InTheFirstTransportWithSeatsLeft()
    {
        var data = Field.Data;
        GroupState squad = Group(5, "troop-carrier-squad"), trucks = Group(6, "troop-truck-group");
        Assert.That((GroundTransports.SeatsOf(squad, data), GroundTransports.OnFoot(squad, data), GroundTransports.OnFoot(Group(1, "rifle-section"), data)), Is.EqualTo((20, 0, 10)));
        var three = new[] { Group(3, "rifle-section"), squad, Group(1, "rifle-section"), Group(2, "rifle-section") };
        Assert.That(GroundTransports.Pairs(three, data), Is.EquivalentTo(new Dictionary<int, int> { [1] = 5, [2] = 5 }), "no seat for the third");
        Assert.That(GroundTransports.Pairs(new[] { Group(1, "forward-observer-team"), Group(2, "rifle-section"), Group(3, "rifle-section"), squad }, data).Keys, Is.EquivalentTo(new[] { 2, 3 }), "the largest first");
        Assert.That(GroundTransports.AllRide(three, data), Is.False);
        Assert.That(GroundTransports.AllRide(three.Append(trucks).ToList(), data), Is.True);

        // A gun without an engine needs something to tow it.
        var gun = Group(7, "anti-tank-gun-team");
        Assert.That(GroundTransports.AllRide(new[] { gun }, data), Is.False);
        Assert.That(GroundTransports.AllRide(new[] { gun, trucks }, data), Is.True);

        // Nobody rides in a wreck, or in what stands still.
        foreach (var broken in new[] { GroundCondition.Out, GroundCondition.MobilityOut })
        {
            var hit = squad with { Members = new[] { new GroupMembers("troop-carrier", GroundCondition.NoEffect, 1), new GroupMembers("troop-carrier", broken, 1) } };
            Assert.That(GroundTransports.SeatsOf(hit, data), Is.EqualTo(10));
            Assert.That(GroundTransports.Pairs(three.Select(g => g == squad ? hit : g).ToList(), data), Has.Count.EqualTo(1));
        }
        var rules = data.GroundCombatRules[CoreIds.GroundCombatRules].Battle!;
        Assert.That((GroundTransports.KmPerDay(three, data, rules), GroundTransports.KmPerDay(three.Append(trucks).ToList(), data, rules)), Is.EqualTo((rules.MarchKmPerDay, GroundHasteTests.KmPerDay(data, "troop-carrier"))), "the trucks are faster and wait for the carriers");
    }

    /// <summary>A group with soldiers and vehicles goes by its own seats, at the paces of the game data.</summary>
    [Test]
    public void AMixedGroup_RidesWhenItsOwnVehiclesSeatAllItsSoldiers()
    {
        var data = Field.Data;
        var rules = data.GroundCombatRules[CoreIds.GroundCombatRules].Battle!;
        Assert.That((rules.MarchKmPerDay, rules.MountedMarchKmPerDay), Is.EqualTo((35.0, 600.0)));
        GroupState Mixed(int id, params (string Design, int Count)[] members)
            => Group(id, "troop-carrier-squad") with { Members = members.Select(m => new GroupMembers(m.Design, GroundCondition.NoEffect, m.Count)).ToArray() };
        double Pace(params GroupState[] groups) => GroundTransports.KmPerDay(groups, data, rules);
        // Who sets the pace on the map goes by the same.
        bool Walks(params GroupState[] groups) => GroundTransports.MoversOf(groups, data, rules).Any(m => m.Mobility == GroundMobility.Feet);

        double drives = GroundHasteTests.KmPerDay(data, "troop-truck");
        GroupState seated = Mixed(1, ("rifle-soldier", 10), ("troop-truck", 1)), crowded = Mixed(1, ("rifle-soldier", 11), ("troop-truck", 1)), section = Group(2, "rifle-section");
        Assert.That((Pace(seated), Walks(seated)), Is.EqualTo((drives, false)));
        Assert.That((Pace(crowded), Walks(crowded)), Is.EqualTo((35.0, true)));
        Assert.That((Pace(section), Walks(section)), Is.EqualTo((35.0, true)));

        // Its own soldiers have the seats first; what is left takes another group, when all of that fits.
        Assert.That((Pace(seated, section), Walks(seated, section)), Is.EqualTo((35.0, true)), "no seat is taken twice");
        var roomy = Mixed(1, ("rifle-soldier", 10), ("troop-truck", 2));
        Assert.That((Pace(roomy, section), Walks(roomy, section)), Is.EqualTo((drives, false)));
        Assert.That(GroundTransports.Pairs(new[] { roomy, section }, data), Is.EquivalentTo(new Dictionary<int, int> { [2] = 1 }));

        // Each gun needs a vehicle of the group with an engine, and power armour more than one seat.
        Assert.That(Pace(Mixed(1, ("rifle-soldier", 10), ("troop-truck", 1), ("anti-tank-gun", 1))), Is.EqualTo(drives));
        Assert.That(Pace(Mixed(1, ("rifle-soldier", 10), ("troop-truck", 1), ("anti-tank-gun", 2))), Is.EqualTo(35));
        int suit = GroundPowerArmour.SeatsFor(data.GroundDesigns["sealed-power-armour"], data);
        Assert.That(suit, Is.GreaterThan(1));
        Assert.That(GroundTransports.AllRide(new[] { Mixed(1, ("sealed-power-armour", 10 / suit), ("troop-truck", 1)) }, data), Is.True);
        Assert.That(GroundTransports.AllRide(new[] { Mixed(1, ("sealed-power-armour", 10 / suit + 1), ("troop-truck", 1)) }, data), Is.False);

        // A wreck, or one that stands still, seats nobody.
        foreach (var broken in new[] { GroundCondition.Out, GroundCondition.MobilityOut })
            Assert.That(Pace(roomy with { Members = new[] { new GroupMembers("rifle-soldier", GroundCondition.NoEffect, 11), new GroupMembers("troop-truck", GroundCondition.NoEffect, 1), new GroupMembers("troop-truck", broken, 1) } }), Is.EqualTo(35));
    }

    [TestCase("mechanised-company")]
    public void EverySectionOfTheCompaniesInTheGameData_HasASeat(string formation)
    {
        var groups = Field.Data.GroundFormations[formation].Groups.SelectMany(g => Enumerable.Repeat(g.Key, g.Value)).Select((g, i) => Group(i + 1, g)).ToList();
        Assert.That(GroundTransports.AllRide(groups, Field.Data), Is.True);
    }

    [TestCase("troop-carrier")]
    [TestCase("troop-truck")]
    public void ATransport_IsADesignThatCanBeRaised(string id)
    {
        var data = Field.Data;
        Assert.That(GroundDesigner.Problem(data.GroundDesigns[id], 2, data), Is.Null);
        Assert.That(GroundDesigner.Describe(data.GroundComponents["troop-bench"], data), Is.EqualTo("seats for 5 soldiers"));
        // Without the benches a truck would carry nothing.
        var empty = new GroundDesignBlueprint { UniqueID = "empty", Components = data.GroundDesigns["troop-truck"].Components.Where(c => c != "troop-bench").ToList(), CustomHull = data.GroundDesigns["troop-truck"].CustomHull };
        Assert.That(GroundDesigner.Problem(empty, 2, data), Does.Contain("soldiers to carry"));
    }

    [TestCase("troop-carrier-squad")]
    [TestCase("troop-truck-group")]
    public void SectionsRideAtTheTransportsSpeed_GetOut_AndFight(string transport)
    {
        var reports = Run(seed => Attack(seed, transport));
        var reasons = new Dictionary<string, int>();
        double onFoot = Field.Rules.PersonSpeedMs * Field.Rules.BeatMinutes * 60, fastest = 0;
        int fought = 0, supported = 0;
        foreach (var report in reports)
        {
            Assert.That(report.Events.TakeWhile(e => e.Beat == 0).OfType<GroupMounted>().Select(m => (m.GroupId, m.TransportId)), Is.EqualTo(new[] { (1, 3), (2, 3) }));
            var frames = ClashPlayback.Frames(report, Field.Rules.Beats);
            foreach (int id in new[] { 1, 2 })
            {
                var end = report.Events.FirstOrDefault(e => e is GroupDismounted d && d.GroupId == id || e is GroupBailedOut b && b.GroupId == id);
                Assert.That(end, Is.Not.Null, "they do not sit in it for ever");
                if (end is GroupDismounted got)
                    reasons[got.Reason] = reasons.GetValueOrDefault(got.Reason) + 1;
                Assert.That(report.Events.OfType<GroupFired>().Where(f => (f.GroupId == id || f.TargetId == id) && f.Beat < end!.Beat), Is.Empty, "nobody shoots out of it or at those inside");
                for (int beat = 0; beat <= end!.Beat; beat++)
                {
                    PlaybackGroup rider = frames[beat].Single(g => g.State.Id == id), by = frames[beat].Single(g => g.State.Id == 3);
                    Assert.That((rider.RidesIn, rider.OnMap), Is.EqualTo((3, false)));
                    if (beat == 0)
                        continue;
                    Assert.That(rider.State.PositionM, Is.EqualTo(by.State.PositionM), "it is where its transport is");
                    if (beat > 1)
                        fastest = Math.Max(fastest, (rider.State.PositionM - frames[beat - 1].Single(g => g.State.Id == id).State.PositionM).Length);
                }
                var after = frames[end.Beat + 1].Single(g => g.State.Id == id);
                Assert.That(after.RidesIn, Is.EqualTo(-1));
                // Where the vehicles were then, before or after their move: later in the same beat each goes its own way.
                var at = (end as GroupDismounted)?.AtM ?? ((GroupBailedOut)end).AtM;
                int told = report.Events.ToList().IndexOf(end);
                bool Moves(ClashEvent e) => e is GroupMoved { GroupId: 3 };
                var places = report.Events.Take(told).Where(Moves).TakeLast(1).Concat(report.Events.Skip(told).Where(Moves).Take(1)).Cast<GroupMoved>();
                Assert.That(places.Min(m => (m.ToM - at).Length), Is.LessThan(100), "beside the vehicles");
                fought += report.Events.OfType<GroupFired>().Any(f => f.GroupId == id) ? 1 : 0;
            }
            supported += report.Events.OfType<GroupFired>().Any(f => f.GroupId == 3) ? 1 : 0;
        }
        TestContext.Out.WriteLine($"up to {fastest:0} m a beat; {fought} of {2 * Seeds} sections fought, {supported} of {Seeds} transports fired; {string.Join(", ", reasons.Select(r => $"{r.Value} x {r.Key}"))}");
        Assert.That(fastest, Is.GreaterThan(1.3 * onFoot));
        Assert.That(fought, Is.GreaterThan(Seeds));
        Assert.That(supported, transport == "troop-truck-group" ? Is.Zero : Is.GreaterThan(Seeds / 2));
    }

    [Test]
    public void TheyGetOutWhereTheRulesSay()
    {
        var field = new ClashTestField(coarse: true);
        var rules = field.Rules.Transport;
        // Never in cover or under fire, so that only the distances are left. Nobody is there to be near.
        (rules.DismountInCover, rules.DismountFromObjectiveM) = (2, 400);
        field.Renew();
        var setup = Attack(1, "troop-truck-group");
        setup = setup with { Sides = new[] { setup.Sides[0], setup.Sides[1] with { Groups = new[] { Group(101, "rifle-section", setup.ObjectiveM + new Vec2d(2600, 0), false) } } } };
        var got = field.Runner.Run(setup).Events.OfType<GroupDismounted>().ToList();
        Assert.That(got.Select(g => g.Reason), Is.EqualTo(new[] { "the objective is near", "the objective is near" }));
        double step = field.Rules.VehicleSpeedMs * field.Rules.BeatMinutes * 60;
        Assert.That(got.Select(g => (g.AtM - setup.ObjectiveM).Length), Is.All.LessThan(400 + 2 * rules.DismountGapM).And.All.GreaterThan(400 - step - 2 * rules.DismountGapM));

        // Everybody is seen at once on flat ground, and riflemen cannot do anything to the armour.
        (rules.DismountFromObjectiveM, field.Rules.SpotRangeM) = (0, 1e6);
        setup = Attack(1, "troop-carrier-squad");
        Array.Clear(setup.Terrain.HeightM);
        Array.Clear(setup.Terrain.ObstacleM);
        setup = setup with { Sides = new[] { setup.Sides[0], setup.Sides[1] with { Plan = ClashPlan.Frontal, Groups = new[] { Group(101, "rifle-section", setup.ObjectiveM + new Vec2d(500, 0), false) } } } };
        GroupDismounted First(double enemyM, double inCover, double coverM)
        {
            (rules.DismountFromEnemyM, rules.DismountInCover, rules.CoverFromEnemyM) = (enemyM, inCover, coverM);
            field.Renew();
            var report = field.Runner.Run(setup);
            var first = report.Events.OfType<GroupDismounted>().First();
            TestContext.Out.WriteLine($"{first.Reason}, beat {first.Beat}, {(ClashPlayback.Frames(report, 0)[first.Beat].Single(g => g.State.Id == 101).State.PositionM - first.AtM).Length:0} m from the enemy");
            return first;
        }
        Assert.That(First(900, 2, 0).Reason, Is.EqualTo("the enemy is near"));
        // Any ground is cover enough now, so they get out as soon as they know of him.
        Assert.That(First(0, 0, 6000).Reason, Is.EqualTo("there is cover here"));
    }

    [Test]
    public void TrucksGoBackOutOfTheFight_AndCarriersStayBehindTheirSections()
    {
        var rules = Field.Rules.Transport;
        var trucks = Run(seed => Attack(seed, "troop-truck-group")).Where(r => r.Sides[0].End[2].CountWithAny(GroundCondition.Out | GroundCondition.MobilityOut) == 0).ToList();
        Assert.That(trucks, Is.Not.Empty);
        foreach (var report in trucks)
        {
            var out_ = report.Events.OfType<GroupDismounted>().Last();
            var end = report.Sides[0].End[2];
            Assert.That(end.PositionM.X, Is.LessThan(out_.AtM.X), "back the way it came");
            Assert.That((end.PositionM - report.ObjectiveM).Length, Is.GreaterThan(rules.PullBackM - Field.Terrain(1).CellM));
        }
        // Where the sections have gone on, their carriers have followed.
        int followed = 0;
        foreach (var report in Run(seed => Attack(seed, "troop-carrier-squad", enemies: 1)))
        {
            var end = report.Sides[0].End;
            if (end.Any(g => g.Withdrawn || g.CountWithAny(GroundCondition.MobilityOut | GroundCondition.Out) > 1) || report.Events.OfType<GroupDismounted>().FirstOrDefault() is not { } got || (end[0].PositionM - got.AtM).Length < 300)
                continue;
            followed++;
            Assert.That((end[2].PositionM - end[0].PositionM).Length, Is.LessThan(rules.SupportBehindM + 350));
        }
        TestContext.Out.WriteLine($"{trucks.Count} truck groups unhurt, {followed} carrier squads followed their sections");
        Assert.That(followed, Is.GreaterThan(3));
    }

    [Test]
    public void AKnockedOutTransport_CostsPassengers_ShakesThem_AndLeavesTheRestBesideIt()
    {
        var reports = Run(seed => Attack(seed, "troop-carrier-squad", "anti-tank-gun-team", 5));
        int bailed = 0, inside = 0, dead = 0, hurt = 0;
        foreach (var report in reports)
        {
            var frames = ClashPlayback.Frames(report, Field.Rules.Beats);
            for (int i = 0; i < report.Events.Count; i++)
            {
                if (report.Events[i] is not GroupBailedOut bail)
                    continue;
                bailed++;
                var hits = report.Events.Skip(i + 1).Take(bail.Hits).Cast<MemberHit>().ToList();
                Assert.That(hits, Is.All.Matches<MemberHit>(h => h.GroupId == bail.GroupId && h.ByGroupId == bail.TransportId && h.RoundId == "" && h.Shot == null));
                Assert.That(report.Events.Skip(i + 1 + bail.Hits).TakeWhile(e => e.Beat == bail.Beat).OfType<MemberHit>().Where(h => h.ByGroupId == bail.TransportId && h.GroupId == bail.GroupId), Is.Empty);
                Assert.That(report.Events.Take(i).OfType<MemberHit>().Any(h => h.GroupId == bail.TransportId && h.Beat == bail.Beat && (h.After & GroundCondition.Out) != 0), Is.True, "a vehicle was knocked out just before");
                PlaybackGroup before = frames[bail.Beat].Single(g => g.State.Id == bail.GroupId), after = frames[bail.Beat + 1].Single(g => g.State.Id == bail.GroupId);
                inside += before.State.Members.Sum(m => m.Count);
                dead += hits.Count(h => (h.After & GroundCondition.Out) != 0);
                hurt += hits.Count(h => (h.After & GroundCondition.Out) == 0);
                Assert.That(before.RidesIn, Is.EqualTo(bail.TransportId));
                Assert.That(after.State.Morale, Is.LessThanOrEqualTo(before.State.Morale - Field.Rules.Transport.BailOutMorale + 1));
                Assert.That(after.State.Suppression, Is.GreaterThanOrEqualTo(Math.Min(100, Field.Rules.Transport.BailOutSuppression)));
                if (after.State.CountWithAny(GroundCondition.Out) < 10)
                    Assert.That((after.OnMap, after.State.PositionM), Is.EqualTo((true, bail.AtM)));
            }
            string log = ClashLog.Write(report, Field.Data);
            Assert.That(log.Contains("BAILS OUT"), Is.EqualTo(report.Events.OfType<GroupBailedOut>().Any()));
            Assert.That(log, Does.Contain("rides in Red troop carrier squad 3"));
            Assert.That(ClashLog.Lines(report, Field.Data).SelectMany(l => l.Hits).Order(), Is.EqualTo(report.Events.Select((e, i) => (e, i)).Where(e => e.e is MemberHit).Select(e => e.i)), "every hit once");
            Assert.That(BattleLog.Summary(report, Field.Data), Does.Contain("2 groups rode in transports"));
        }
        Assert.That(reports.SelectMany(r => r.Events).OfType<GroupDismounted>().Select(d => d.Reason), Has.Some.EqualTo("the transport is under fire"));
        TestContext.Out.WriteLine($"{bailed} sections bailed out: of {inside} men {dead} were lost and {hurt} hurt");
        Assert.That(bailed, Is.GreaterThan(5));
        Assert.That((double)dead / inside, Is.InRange(0.15, 0.85));
        Assert.That(hurt, Is.Positive);
        var lost = reports.SelectMany(r => r.Events).OfType<MemberHit>().First(h => h.ByGroupId == 3 && h.RoundId == "");
        Assert.That(Field.Runner.Replay(lost, Field.Runner.TablesAgainst(Field.Data.GroundDesigns.Keys.ToHashSet()), out string problem), Is.Null);
        Assert.That(problem, Does.Contain("inside a transport"));
    }

    [Test]
    public void ThoseWithOrdersToLeave_RideHome()
    {
        var foot = Run(seed => Attack(seed, "supply-column", plan: ClashPlan.Withdraw));
        var ride = Run(seed => Attack(seed, "troop-truck-group", plan: ClashPlan.Withdraw));
        double Gone(ClashReport[] reports) => reports.Average(r => r.Events.OfType<GroupLeft>().Where(l => l.GroupId < 3).Select(l => (double)l.Beat).DefaultIfEmpty(Field.Rules.Beats).Average());
        TestContext.Out.WriteLine($"gone after {Gone(foot):0.0} beats on foot, {Gone(ride):0.0} in trucks");
        Assert.That(ride.SelectMany(r => r.Events).OfType<GroupDismounted>(), Is.Empty);
        Assert.That(Gone(ride), Is.LessThan(0.7 * Gone(foot)));
        Assert.That(ride.SelectMany(r => r.Sides[0].End).All(g => g.Withdrawn), Is.True);
    }

    [Test]
    public void TheClashIsTheSame_BackwardsAndSaved_AndIsPlayedBackToItsEnd()
    {
        var backwards = Field.NewRunner(backwards: true);
        foreach (var (transport, enemy, plan) in new[] { ("troop-carrier-squad", "anti-tank-gun-team", ClashPlan.Frontal), ("troop-truck-group", "tank-squad", ClashPlan.PinAndFlank), ("troop-carrier-squad", "rifle-section", ClashPlan.Withdraw) })
        {
            ClashSetup Setup(int seed) => Attack(seed, transport, enemy, 4, plan);
            foreach (var (report, other) in Run(Setup).Zip(Run(Setup, backwards)))
            {
                Assert.That(Json(other.Events), Is.EqualTo(Json(report.Events)), "last group first");
                var copy = GroundBattleJson.Copy(report);
                Assert.That(Json(copy.Events), Is.EqualTo(Json(report.Events)), "saved and loaded");
                var last = ClashPlayback.Frames(copy, Field.Rules.Beats)[^1];
                for (int side = 0; side < 2; side++)
                    Assert.That(Json(last.Where(g => g.Side == side).Select(g => g.State)), Is.EqualTo(Json(report.Sides[side].End)), $"{transport} {plan}, side {side}");
            }
        }
    }

    [Test]
    public void ABattleOfDaysWithTransports_IsTheSame_WhenItIsSavedEveryDay()
    {
        GroundBattle Fight(bool saved)
        {
            var battle = Field.Battle(4, 0);
            var groups = Field.Data.GroundFormations["mechanised-company"].Groups.SelectMany(g => Enumerable.Repeat(g.Key, g.Value)).Append("tank-squad").Append("tank-squad").Select((g, i) => Group(i + 1, g)).ToList();
            battle.Join(Field.Runner, 0, "Mechanised", groups, ArmyPosture.Attack, 180, ClashTestField.Contact, 250);
            while (!battle.Over && battle.ClashIndex < 4)
            {
                battle.OpenWindow(Field.Runner);
                if (saved)
                    battle = GroundBattleJson.Copy(battle);
                if (!battle.Over)
                    battle.CloseWindow(Field.Runner);
                if (saved)
                    battle = GroundBattleJson.Copy(battle);
            }
            return battle;
        }
        var whole = Fight(false);
        Assert.That(whole.Reports[0].Events.OfType<GroupMounted>(), Is.Not.Empty);
        Assert.That(Json(Fight(true).Reports), Is.EqualTo(Json(whole.Reports)));
    }
}
