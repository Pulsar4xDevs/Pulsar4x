using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Trucks stay behind the line and out of the enemy's reach, and those who are short of ammunition come back to them and return.</summary>
[TestFixture]
public class SupplyTests
{
    const int Truck = 50;
    static readonly Vec2d Middle = new(3000, 2000);

    static GroupState Group(ClashTestField field, int id, string design, double x, double y = 2000, double dugIn = 0, double ammo = 1)
    {
        var fresh = GroupState.Fresh(id, field.Data.GroundGroups[design], 1, new Vec2d(x, y), id < 100 ? 0 : 180, dugIn, field.Runner);
        return fresh with { Ammo = fresh.Ammo.ToDictionary(a => a.Key, a => a.Key is ClashRunner.Supplies or ClashRunner.Fuel ? a.Value : (int)(a.Value * ammo)) };
    }

    /// <summary>Red from the west and Blue from the east on flat open ground, with the objective in the middle.</summary>
    static ClashSetup Setup(ClashTestField field, int seed, ClashPlan red, ClashPlan blue, IReadOnlyList<GroupState> reds, IReadOnlyList<GroupState> blues)
    {
        var terrain = field.Terrain(seed);
        Array.Clear(terrain.HeightM);
        Array.Clear(terrain.Cover);
        Array.Clear(terrain.ObstacleM);
        return new ClashSetup(SeedTree.Root(seed), 0, terrain, 1.225, Middle, new[] { new ClashSide("Red", red, new Vec2d(0, 2000), reds), new ClashSide("Blue", blue, new Vec2d(6000, 2000), blues) });
    }

    static PlaybackGroup Of(IReadOnlyList<PlaybackGroup> frame, int id) => frame.Single(g => g.State.Id == id);
    static List<GroupAction> Did(ClashReport report, int id) => report.Events.OfType<GroupActed>().Where(e => e.GroupId == id).Select(e => e.Action).ToList();

    /// <summary>Red attacks a rifle line. All its sections come short of ammunition near the enemy.</summary>
    static ClashSetup ShortOfAmmunition(ClashTestField field, int seed) => Setup(field, seed, ClashPlan.Frontal, ClashPlan.Hold,
        Enumerable.Range(0, 6).Select(i => Group(field, 1 + i, "rifle-section", 1000, 1600 + 160 * i, ammo: 0.5)).Append(Group(field, Truck, "supply-column", 400)).ToList(),
        Enumerable.Range(0, 5).Select(i => Group(field, 101 + i, "rifle-section", 3100, 1680 + 160 * i, 2)).ToList());

    [Test]
    public void Trucks_StayBehindTheLine_AndNeverGoToAGroupNearTheEnemy()
    {
        var field = new ClashTestField();
        var rules = field.Rules;
        int trips = 0, movedUp = 0;
        for (int seed = 1; seed <= 20; seed++)
        {
            var report = field.Runner.Run(ShortOfAmmunition(field, seed));
            Assert.That(report.Events.OfType<GroupFired>().Where(f => f.TargetId == Truck), Is.Empty, "nobody can fire at them");
            Assert.That(ClashTestField.Out(report.Sides[0] with { End = report.Sides[0].End.Where(g => g.Id == Truck).ToList() }), Is.Zero);
            foreach (var frame in ClashPlayback.Frames(report, rules.Beats))
            {
                var truck = Of(frame, Truck);
                if (report.Sides[0].ObjectiveBeat == null)
                    Assert.That(Middle.X - truck.State.PositionM.X, Is.GreaterThanOrEqualTo(rules.ContactM + rules.Supply.ReachMarginM - 1e-6), "never on to the objective");
                Assert.That(frame.Where(g => g.Side == 1 && g.OnMap && !g.State.Withdrawn && g.State.Mood < GroupMood.Routing).Select(g => (g.State.PositionM - truck.State.PositionM).Length), Is.All.GreaterThan(800), "out of the range of rifles");
            }
            trips += Did(report, 1).Concat(Did(report, 2)).Concat(Did(report, 3)).Count(a => a == GroupAction.FetchSupplies);
            movedUp += Did(report, Truck).Contains(GroupAction.MoveUp) ? 1 : 0;
        }
        TestContext.Out.WriteLine($"{trips} trips of three sections, trucks moved up in {movedUp} of 20 clashes");
        Assert.That(trips, Is.Positive);
        Assert.That(movedUp, Is.Positive, "they follow the line");
    }

    [Test]
    public void Trucks_FallBack_WhenTheEnemyComesOn()
    {
        var field = new ClashTestField();
        var report = field.Runner.Run(Setup(field, 1, ClashPlan.Hold, ClashPlan.Frontal, new[] { Group(field, 1, "rifle-section", 2700, dugIn: 2), Group(field, Truck, "supply-column", 2100) },
            Enumerable.Range(0, 4).Select(i => Group(field, 101 + i, "tank-squad", 5400, 1700 + 200 * i)).ToList()));
        var frames = ClashPlayback.Frames(report, field.Rules.Beats);
        int back = report.Events.OfType<GroupActed>().First(e => e.GroupId == Truck && e.Action == GroupAction.FallBack).Beat;
        double Nearest(int frame) => frames[frame].Where(g => g.Side == 1 && g.OnMap).Min(g => (g.State.PositionM - Of(frames[frame], Truck).State.PositionM).Length);
        TestContext.Out.WriteLine($"beat {back}: tanks at {Nearest(back):0} m; trucks end at {Of(frames[^1], Truck).State.PositionM.X:0}");
        Assert.That(Of(frames[back + 1], Truck).State.PositionM.X, Is.LessThan(Of(frames[back], Truck).State.PositionM.X - 100));
        for (int n = 1; n < frames.Count; n++)
            if (Of(frames[n], Truck).OnMap)
                Assert.That(Of(frames[n], Truck).State.PositionM.X, Is.LessThanOrEqualTo(2100), "never towards them");
        Assert.That(ClashLog.Lines(report, field.Data).Where(l => l.GroupId == Truck).Select(l => l.Text), Has.Some.Matches("Red supply column 50 falls back to the (north-|south-)?west, out of the enemy's reach."));
    }

    [Test]
    public void Trucks_FallBack_WhenTheyAreFiredOn()
    {
        var field = new ClashTestField();
        var setup = Setup(field, 1, ClashPlan.Hold, ClashPlan.Hold, new[] { Group(field, 1, "rifle-section", 2700), Group(field, Truck, "supply-column", 2100) }, new[] { Group(field, 101, "rifle-section", 5000) });
        // Too far off to hurt them.
        var report = field.Runner.Run(setup with { Strikes = (beat, _) => beat == 5 ? new[] { new StrikeLanding(1, new Vec2d(2100, 2060), "A shell", 5, 120) } : Array.Empty<StrikeLanding>() });
        var frames = ClashPlayback.Frames(report, field.Rules.Beats);
        Assert.That(Of(frames[5], Truck).State.PositionM.X, Is.EqualTo(2100));
        Assert.That(Did(report, Truck), Is.EqualTo(new[] { GroupAction.HoldBack, GroupAction.FallBack, GroupAction.HoldBack }.Append(GroupAction.MoveUp).Append(GroupAction.HoldBack)), "and up again when it has long been quiet");
        Assert.That(frames.Min(f => Of(f, Truck).State.PositionM.X), Is.LessThanOrEqualTo(2100 - 400));
        Assert.That(Of(frames[^1], Truck).State.PositionM.X, Is.LessThanOrEqualTo(2700 - field.Rules.Supply.BehindLineM + 1e-6), "never past their place behind the line");
    }

    [TestCase(ClashPlan.Hold)]
    [TestCase(ClashPlan.Frontal)]
    public void AGroupShortOfAmmunition_GoesPartOfTheWayBack_IsResupplied_AndReturns(ClashPlan plan)
    {
        var field = new ClashTestField();
        const double post = 2700, trucks = 1900;
        var report = field.Runner.Run(Setup(field, 1, plan, ClashPlan.Hold, new[] { Group(field, 1, "rifle-section", post, ammo: 0.3), Group(field, 2, "rifle-section", post, 2200), Group(field, 3, "rifle-section", post, 1800), Group(field, Truck, "supply-column", trucks) },
            new[] { Group(field, 101, "rifle-section", 3450) }));
        var frames = ClashPlayback.Frames(report, field.Rules.Beats);
        var given = report.Events.OfType<GroupResupplied>().First(e => e.GroupId == 1);
        Assert.That(given.FromGroupId, Is.EqualTo(Truck));
        var at = Of(frames[given.Beat + 1], 1).State;
        Assert.That(at.PositionM.X, Is.InRange(trucks - 600, post - 400), "back to the trucks, not off the field");
        Assert.That(at.Ammo["round-rifle"], Is.EqualTo(field.Runner.FullAmmo(field.Data.GroundGroups["rifle-section"].Members)["round-rifle"]));
        Assert.That(report.Events.OfType<GroupActed>().Where(e => e.GroupId == 1 && e.Beat <= given.Beat).Select(e => e.Action), Is.EqualTo(new[] { GroupAction.FetchSupplies }), "without turning round on the way");
        Assert.That(frames.Skip(given.Beat + 1).Max(f => Of(f, 1).State.PositionM.X), Is.GreaterThanOrEqualTo(post - 50), "it returns");
        Assert.That(report.Events.OfType<GroupFired>().Any(f => f.GroupId == 1 && f.Beat > given.Beat + 2), Is.True, "and fights on");
        string log = ClashLog.Write(report, field.Data);
        Assert.That(log, Does.Contain("Red rifle section 1 is short of ammunition and falls back to the west to resupply."));
        Assert.That(log, Does.Contain("Red rifle section 1 goes back to the fight to the east."));
        Assert.That(log, Does.Contain("Red supply column 50 holds back behind the line."));
        var rows = AfterActionReport.OfBattle(new[] { report }, new[] { "Red", "Blue" }, new Dictionary<int, string>(), field.Data)[0].Groups;
        Assert.That(rows.Single(r => r.Id == 1).Note, Does.Contain("ell back to resupply"));
        Assert.That(rows.Single(r => r.Id == Truck).Note, Does.StartWith("Handed out supplies"));
    }

    [Test]
    public void ArtilleryBehindTheTrucks_GoesToThem_AndIsNotSaidToFallBack()
    {
        var field = new ClashTestField();
        var guns = Group(field, 1, "field-howitzer-battery", 1200, ammo: 0.1);
        guns = guns with { Ammo = guns.Ammo.ToDictionary(a => a.Key, a => a.Key == ClashRunner.Supplies ? 0 : a.Value) };
        var report = field.Runner.Run(Setup(field, 1, ClashPlan.Hold, ClashPlan.Hold, new[] { guns, Group(field, 2, "rifle-section", 2700), Group(field, Truck, "supply-column", 1900) },
            new[] { Group(field, 101, "rifle-section", 5000) }));
        Assert.That(report.Events.OfType<GroupResupplied>().First(e => e.GroupId == 1).FromGroupId, Is.EqualTo(Truck));
        Assert.That(Did(report, 1), Has.Some.EqualTo(GroupAction.GoToSupplies).And.None.EqualTo(GroupAction.FetchSupplies));
        Assert.That(ClashLog.Write(report, field.Data), Does.Contain("Red field howitzer battery 1 is short of ammunition and goes to the east to a truck for more."));
    }

    [Test]
    public void NoMoreThanAThirdAreAway_AndNobodyGoesWhoIsPinned_BrokenOrWithoutATruck()
    {
        var field = new ClashTestField();
        var blues = new[] { Group(field, 101, "rifle-section", 5000) };
        ClashReport Run(Func<int, GroupState> red, params GroupState[] trucks) => field.Runner.Run(Setup(field, 1, ClashPlan.Hold, ClashPlan.Hold, Enumerable.Range(1, 6).Select(red).Concat(trucks).ToList(), blues));
        GroupState Section(int i) => Group(field, i, "rifle-section", 2700, 1400 + 160 * i, ammo: 0.1);
        var truck = Group(field, Truck, "supply-column", 1900);

        var all = Run(Section, truck);
        var away = ClashPlayback.Frames(all, field.Rules.Beats).Select(f => f.Count(g => g.State.Action == GroupAction.FetchSupplies)).ToList();
        Assert.That(away.Max(), Is.EqualTo(1), "of six, with a share of 0.33");
        Assert.That(all.Events.OfType<GroupResupplied>().Select(e => e.GroupId).Distinct().Count(), Is.EqualTo(6), "one after the other");
        Assert.That(all.Sides[0].End.Where(g => g.Id < Truck).Select(g => g.PositionM.X), Is.All.EqualTo(2700).Within(1), "and all are back at their posts");

        Assert.That(Run(Section).Events.OfType<GroupActed>().Select(e => e.Action), Has.None.EqualTo(GroupAction.FetchSupplies), "no truck");
        Assert.That(Run(Section, truck with { Ammo = new Dictionary<string, int> { [ClashRunner.Supplies] = 0, [ClashRunner.Fuel] = 600 } }).Events.OfType<GroupActed>().Select(e => e.Action), Has.None.EqualTo(GroupAction.FetchSupplies), "an empty truck");
        var pinned = Run(i => Section(i) with { Suppression = 100 }, truck);
        Assert.That(pinned.Events.OfType<GroupActed>().First(e => e.Action == GroupAction.FetchSupplies).Beat, Is.GreaterThanOrEqualTo(3), "not before it can move");
        var broken = Run(i => Section(i) with { Morale = 0, Mood = GroupMood.Broken }, truck);
        Assert.That(broken.Events.OfType<GroupActed>().Select(e => e.Action), Has.None.EqualTo(GroupAction.FetchSupplies));
    }

    [Test]
    public void AClashWithTrips_IsTheSameBackwards_AndIsPlayedBackToItsEnd()
    {
        var field = new ClashTestField();
        var backwards = field.NewRunner(backwards: true);
        for (int seed = 1; seed <= 5; seed++)
        {
            var report = field.Runner.Run(ShortOfAmmunition(field, seed));
            Assert.That(report.Events.OfType<GroupActed>().Select(e => e.Action), Has.Some.EqualTo(GroupAction.FetchSupplies));
            Assert.That(JsonConvert.SerializeObject(backwards.Run(ShortOfAmmunition(field, seed)).Events), Is.EqualTo(JsonConvert.SerializeObject(report.Events)));
            var last = ClashPlayback.Frames(GroundBattleJson.Copy(report), field.Rules.Beats)[^1];
            for (int side = 0; side < 2; side++)
                Assert.That(JsonConvert.SerializeObject(last.Where(g => g.Side == side).Select(g => g.State)), Is.EqualTo(JsonConvert.SerializeObject(report.Sides[side].End)));
        }
    }

    static GroupState In(string? formation, GroupState g) => g with { Formation = formation };
    static GroupState With(GroupState g, string what, int kg) => g with { Ammo = g.Ammo.ToDictionary(a => a.Key, a => a.Key == what ? kg : a.Value) };

    /// <summary>A new design of a truck with some parts, and a group of one of it.</summary>
    internal static void AddTruck(ClashTestField field, string id, double plateMm, params string[] load)
    {
        field.Data.GroundDesigns[id] = new GroundDesignBlueprint
        {
            UniqueID = id, Name = id, Components = new[] { "truck-engine", "small-fuel-tank", "truck-axle", "truck-axle", "crewman", "crewman" }.Concat(load).ToList(),
            CustomHull = new() { Spec = new() { FrontMm = plateMm, SidesMm = plateMm, RearMm = plateMm, RoofMm = plateMm, BellyMm = plateMm } },
        };
        field.Data.GroundGroups[id] = new GroundGroupBlueprint { UniqueID = id, Name = id, Members = { [id] = 1 } };
        GroundCustomHull.MakeStock(field.Data);
    }

    [Test]
    public void SupportVehicles_AreThoseWithALoadForOthers_AlsoArmoured_AndWithAGunToDefendThemselves()
    {
        var field = new ClashTestField();
        AddTruck(field, "armoured-tanker", 10, "tanker-tank");
        AddTruck(field, "armed-tanker", 10, "tanker-tank", "coaxial-machine-gun", "machine-gun-belts");
        AddTruck(field, "gun-truck", 4, "autocannon-30mm", "shell-box-30mm-ap", "ammunition-crate");
        AddTruck(field, "bus", 4, "troop-bench", "ammunition-crate", "ammunition-crate");
        (bool, bool) Of(string design) => (field.Runner.PieceOf(design).Supports, field.Runner.PieceOf(design).Armoured);
        Assert.That(new[] { "supply-truck", "fuel-truck" }.Select(Of), Is.All.EqualTo((true, false)));
        Assert.That(new[] { "armoured-tanker", "armed-tanker" }.Select(Of), Is.All.EqualTo((true, true)));
        Assert.That(new[] { "tank", "troop-carrier" }.Select(Of), Is.All.EqualTo((false, true)));
        Assert.That(new[] { "gun-truck", "bus", "rifle-soldier" }.Select(d => Of(d).Item1), Is.All.False, "a gun with a crate, seats, and a man");
    }

    [Test]
    public void TheFurtherUpInTheFormations_TheFurtherBack_AndLevelsWithoutTheSameDoNotCount()
    {
        var field = new ClashTestField();
        var groups = new[]
        {
            In("1.1.1.1", Group(field, 1, "rifle-section", 2700)), In("2", Group(field, 2, "rifle-section", 2700)),
            In("1.1.1", Group(field, 11, "fuel-column", 0)), In("1.1", Group(field, 12, "supply-column", 0)), In("1", Group(field, 13, "fuel-column", 0)), In("1", Group(field, 14, "supply-column", 0)),
            Group(field, 15, "fuel-column", 0), In("3", Group(field, 16, "fuel-column", 0)), In("2", Group(field, 17, "supply-column", 0)), In("3.1", Group(field, 18, "supply-column", 0)),
        };
        var levels = SupportTrucks.Levels(groups, field.Runner);
        Assert.That(new[] { 11, 12, 13, 14, 15, 17 }.Select(i => levels[i]), Is.EqualTo(new[] { ("1.1.1", 1), ("1.1", 1), ("1", 2), ("1", 2), ("", 3), ("2", 1) }));
        Assert.That(new[] { levels[16], levels[18] }, Is.All.EqualTo(("", 3)), "one of only trucks is there for the army that holds it");
        // As in saves from before there was a record of formations.
        Assert.That(SupportTrucks.Levels(groups.Select(g => In(null, g)).ToList(), field.Runner).Values, Is.All.EqualTo(("", 1)));

        var red = new[]
        {
            In("1.1", Group(field, 1, "rifle-section", 2700)), In("1.1", Group(field, 11, "fuel-column", 2500)), In("1", Group(field, 12, "fuel-column", 2500, 2300)), Group(field, 13, "fuel-column", 2500, 1700),
        };
        var report = field.Runner.Run(Setup(field, 1, ClashPlan.Hold, ClashPlan.Hold, red, new[] { Group(field, 101, "rifle-section", 5900) }));
        double[] behind = new[] { 11, 12, 13 }.Select(id => 2700 - report.Sides[0].End.Single(g => g.Id == id).PositionM.X).ToArray();
        TestContext.Out.WriteLine(string.Join(", ", behind));
        for (int i = 0; i < behind.Length; i++)
            Assert.That(behind[i], Is.EqualTo(SupportTrucks.BehindM(i + 1, field.Rules.Supply)).Within(2 * field.Rules.Terrain.CellM));
    }

    /// <summary>A platoon has two empty tankers. Its company has only supplies, so they go to the battalion's, not to the army's, which is further up.</summary>
    static ClashSetup EmptyTankers(ClashTestField field, int battalionKg = -1)
    {
        var battalion = In("1", Group(field, 13, "fuel-column", 1700));
        return Setup(field, 1, ClashPlan.Hold, ClashPlan.Hold, new[]
        {
            In("1.1.1", Group(field, 1, "rifle-section", 2700)), In("1.1.1", With(Group(field, 11, "fuel-column", 2100), ClashRunner.CargoFuel, 100)), In("1.1", Group(field, 12, "supply-column", 2100, 2200)),
            battalionKg < 0 ? battalion : With(battalion, ClashRunner.CargoFuel, battalionKg), Group(field, 14, "fuel-column", 1300),
        }, new[] { Group(field, 101, "rifle-section", 5900) });
    }

    [Test]
    public void SupportVehiclesThatRunLow_AreRefilledByTheNextLevelUp_AndReturn()
    {
        var field = new ClashTestField();
        var setup = EmptyTankers(field);
        int full = setup.Sides[0].Groups.Single(g => g.Id == 14).Ammo[ClashRunner.CargoFuel];
        var report = field.Runner.Run(setup);
        TestContext.Out.WriteLine(ClashLog.Write(report, field.Data));
        var refilled = report.Events.OfType<GroupRefilled>().Where(e => e.GroupId == 11).ToList();
        Assert.That(refilled.Select(e => (e.FromGroupId, e.What, e.Kg)), Is.EqualTo(new[] { (13, ClashRunner.CargoFuel, full - 100) }));
        var frames = ClashPlayback.Frames(report, field.Rules.Beats);
        Assert.That(Of(frames[refilled[0].Beat + 1], 11).State.PositionM.X, Is.LessThan(1900));
        Assert.That(report.Sides[0].End.Single(g => g.Id == 11).PositionM.X, Is.EqualTo(2100).Within(100), "it is back in its place");
        // What the battalion gave away it gets from the army.
        Assert.That(report.Events.OfType<GroupRefilled>().Where(e => e.GroupId == 13).Select(e => e.FromGroupId), Is.EqualTo(new[] { 14 }));
        double Fuel(IEnumerable<GroupState> of) => of.Sum(g => g.Ammo.GetValueOrDefault(ClashRunner.CargoFuel) + g.Ammo.GetValueOrDefault(ClashRunner.Fuel));
        Assert.That(Fuel(report.Sides[0].End), Is.LessThanOrEqualTo(Fuel(report.Sides[0].Start)), "none comes from nowhere");
        Assert.That(ClashLog.Lines(report, field.Data).Where(l => l.GroupId == 11).Select(l => l.Text), Has.Some.Contain("refill"));

        var past = field.Runner.Run(EmptyTankers(field, battalionKg: 0));
        Assert.That(past.Events.OfType<GroupRefilled>().First(e => e.GroupId == 11).FromGroupId, Is.EqualTo(14), "the battalion has none");
        var none = setup with { Sides = new[] { setup.Sides[0] with { Groups = setup.Sides[0].Groups.Where(g => g.Id is 1 or 11 or 12).ToList() }, setup.Sides[1] } };
        Assert.That(Did(field.Runner.Run(none), 11), Has.None.EqualTo(GroupAction.Refill), "supplies are no fuel");
    }

    [Test]
    public void TheTrucksOfAGroup_FetchSuppliesForIt_FromThoseOfItsFormation()
    {
        var field = new ClashTestField();
        field.Data.GroundGroups["own"] = new GroundGroupBlueprint { UniqueID = "own", Name = "own", Members = { ["rifle-soldier"] = 8, ["supply-truck"] = 1 } };
        var (men, truck) = SupportTrucks.Split(In("1", Group(field, 1, "own", 2700)), field.Runner)!.Value;
        Assert.That((men.Members.Single().DesignId, truck.Members.Single().DesignId, truck.TrucksOf), Is.EqualTo(("rifle-soldier", "supply-truck", (int?)1)));
        var red = new[] { men, With(truck, ClashRunner.Supplies, 10) with { PositionM = new Vec2d(2400, 2000) }, In("1", Group(field, Truck, "supply-column", 2100)) };
        var report = field.Runner.Run(Setup(field, 1, ClashPlan.Hold, ClashPlan.Hold, red, new[] { Group(field, 101, "rifle-section", 5900) }));
        Assert.That(report.Events.OfType<GroupRefilled>().Select(e => (e.GroupId, e.FromGroupId, e.What)), Is.EqualTo(new[] { (truck.Id, Truck, ClashRunner.Supplies) }));
        Assert.That(report.Sides[0].End.Single(g => g.Id == truck.Id).PositionM.X, Is.EqualTo(2700 - field.Rules.Supply.BehindGroupM).Within(100));
    }

    [Test]
    public void ArmouredTankers_StayCloserToAKnownEnemy()
    {
        var field = new ClashTestField();
        AddTruck(field, "soft-tanker", 4, "tanker-tank");
        AddTruck(field, "hard-tanker", 10, "tanker-tank");
        // The enemy has nothing to fire: whoever is fired on goes back, armoured or not.
        double Ends(string design)
        {
            var report = field.Runner.Run(Setup(field, 1, ClashPlan.Hold, ClashPlan.Hold, new[] { Group(field, 1, "tank-squad", 2700, dugIn: 2), Group(field, Truck, design, 2100) }, new[] { Group(field, 101, "tank-squad", 4000, dugIn: 2, ammo: 0) }));
            return ClashPlayback.Frames(report, field.Rules.Beats).Min(f => Of(f, Truck).State.PositionM.X);
        }
        var (soft, hard) = (Ends("soft-tanker"), Ends("hard-tanker"));
        TestContext.Out.WriteLine($"soft back to {soft:0}, hard to {hard:0}");
        Assert.That(hard, Is.GreaterThan(soft + 200));
    }

    [Test]
    public void AClashWithRefills_IsTheSameBackwards_AndIsPlayedBackToItsEnd()
    {
        var field = new ClashTestField();
        var report = field.Runner.Run(EmptyTankers(field));
        Assert.That(report.Events.OfType<GroupRefilled>(), Is.Not.Empty);
        Assert.That(JsonConvert.SerializeObject(field.NewRunner(backwards: true).Run(EmptyTankers(field)).Events), Is.EqualTo(JsonConvert.SerializeObject(report.Events)));
        var last = ClashPlayback.Frames(GroundBattleJson.Copy(report), field.Rules.Beats)[^1];
        for (int side = 0; side < 2; side++)
            Assert.That(JsonConvert.SerializeObject(last.Where(g => g.Side == side).Select(g => g.State)), Is.EqualTo(JsonConvert.SerializeObject(report.Sides[side].End)));
    }
}
