using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Engine;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>An army at a colony of its own (<see cref="Garrisons"/>): told to defend it is inside, told to attack it sallies out. And what the player is told of where it is.</summary>
public partial class ArmyTests
{
    /// <summary>North of Blue's home, so many km.</summary>
    static RoutePoint NearBlue(double km) => new(BlueSite.LatitudeDeg + km / 111.2, BlueSite.LongitudeDeg);

    static double KmToBlue(World world, Entity army)
        => LandRoutes.DistanceKm(army.Blob<ArmyDB>().PlaceAt(world.Now, GroundArmies.RulesOf(world.Game), GroundArmies.RadiusM(GroundArmies.BodyOf(army))), BlueSite, GroundArmies.RadiusM(GroundArmies.BodyOf(army)));

    static Entity RedAt(World world, double km, Dictionary<string, int> groups, ArmyPosture posture)
        => StandAt(GroundArmies.Raise(world.Colony("Red home"), "Red army", groups, ArmyPosture.Defend), NearBlue(km), posture);

    [TestCase(ArmyPosture.Defend)]
    [TestCase(ArmyPosture.Withdraw)]
    public void AGarrisonThatDefends_LetsAnEnemyStandBeforeItsColony(ArmyPosture posture)
    {
        var world = new World(_start);
        var blue = GroundArmies.Raise(world.Colony("Blue home"), "Blue army", Rifles(6), posture);
        var red = RedAt(world, 3, Rifles(6), ArmyPosture.Defend);
        world.Run(TimeSpan.FromDays(5), 5);
        Assert.That(world.Battles, Is.Empty, "no stand-off in the open, over and over");
        Assert.That((blue.Blob<ArmyDB>().Marching, red.Blob<ArmyDB>().Marching, People(blue), People(red)), Is.EqualTo((false, false, 60, 60)));
    }

    [Test]
    public void AGarrisonWithOrdersToWithdraw_IsAllInside_WhenTheEnemyComesToAttack()
    {
        var world = new World(_start);
        var colony = world.Colony("Blue home");
        var blue = GroundArmies.Raise(colony, "Blue army", Rifles(6), ArmyPosture.Withdraw);
        var red = RedAt(world, 40, Company, ArmyPosture.Attack);
        Assert.That(GroundArmies.March(red, BlueSite), Is.True);
        for (int i = 0; i < 1440 && blue.Blob<ArmyDB>().AssaultId < 0; i++)
            world.Run(TimeSpan.FromMinutes(1));
        Assert.That(world.Battles, Is.Empty);
        Assert.That(Fight(colony).Parties.Where(p => p.Side == 1).Select(p => p.Name), Does.Contain("Blue army"));
        var (server, session) = Client(world, "Blue home");
        using var _ = server;
        var seen = server.GetGroundForces(session).Armies.Single();
        Assert.That((seen.GarrisonId, seen.Station), Is.EqualTo((colony.Id, "Garrison of Blue home, fighting inside")));
    }

    /// <summary>They have nobody who can fight in a room.</summary>
    [TestCase(ArmyPosture.Attack, true)]
    [TestCase(ArmyPosture.Defend, false)]
    public void AGarrisonOfTanks_HoldsTheGroundBeforeTheColony_AgainstWhoeverAttacks(ArmyPosture red, bool fights)
    {
        var world = new World(_start);
        GroundArmies.Raise(world.Colony("Blue home"), "Blue army", new Dictionary<string, int> { ["tank-squad"] = 2 }, ArmyPosture.Defend);
        RedAt(world, 3, Rifles(6), red);
        world.Run(TimeSpan.FromSeconds(5));
        Assert.That(world.Battles.Count, Is.EqualTo(fights ? 1 : 0));
    }

    [Test]
    public void AGarrisonThatAttacks_SalliesOut_WinsInTheField_AndGoesBack()
    {
        var world = new World(_start);
        var colony = world.Colony("Blue home");
        var blue = GroundArmies.Raise(colony, "Blue army", TestForce, ArmyPosture.Attack);
        var db = blue.Blob<ArmyDB>();
        var (server, session) = Client(world, "Blue home");
        using var _ = server;
        GroundArmyView Seen() => server.GetGroundForces(session).Armies.Single();
        Assert.That((Seen().GarrisonId, Seen().Station), Is.EqualTo((colony.Id, "Garrisoned at Blue home")));

        var red = RedAt(world, 40, Rifles(1), ArmyPosture.Defend);
        world.Run(TimeSpan.FromHours(3));
        Assert.That(db.Marching, Is.False, "too far off");
        StandAt(red, NearBlue(20), ArmyPosture.Defend);
        world.Run(TimeSpan.FromSeconds(3));
        Assert.That((db.Marching, db.SallyFromId), Is.EqualTo((true, colony.Id)));
        Assert.That((Seen().GarrisonId, Seen().Station, Seen().Mission), Is.EqualTo((-1, "In the field, on the march", GroundMission.Attack)));
        Assert.That(Seen().Doing, Does.StartWith("sallies out from Blue home"));

        for (int i = 0; i < 48 && world.Battles.Count == 0; i++)
            world.Run(TimeSpan.FromMinutes(15));
        Assert.That(world.Battles, Has.Count.EqualTo(1));
        Assert.That(KmToBlue(world, blue), Is.InRange(10, 21), "out in the field");
        Assert.That((Seen().GarrisonId, Seen().Station), Is.EqualTo((-1, "In the field, in battle")));
        for (int i = 0; i < 40 && !(world.Battles.All(b => b.Over) && !db.Marching); i++)
            world.Run(TimeSpan.FromHours(6));
        Assert.That(world.Battles[0].Winner, Is.EqualTo(world.Battles[0].Armies.Single(a => a.Name == "Blue army").Side));
        Assert.That((db.SallyFromId, db.Posture, Seen().GarrisonId), Is.EqualTo((-1, ArmyPosture.Attack, colony.Id)), "back in its base, with the same orders");
        Assert.That(KmToBlue(world, blue), Is.LessThan(0.1));
    }

    [Test]
    public void ASally_IsCalledOffByOrdersToDefend_AndEndsWhenTheEnemyHasGone()
    {
        foreach (bool calledOff in new[] { true, false })
        {
            var world = new World(_start);
            var blue = GroundArmies.Raise(world.Colony("Blue home"), "Blue army", Rifles(6), ArmyPosture.Attack);
            var red = RedAt(world, 24, Rifles(6), ArmyPosture.Defend);
            world.Run(TimeSpan.FromMinutes(20));
            Assert.That(blue.Blob<ArmyDB>().Marching, Is.True);
            if (calledOff)
                GroundArmies.SetPosture(blue, ArmyPosture.Defend);
            else
                StandAt(red, NearBlue(200), ArmyPosture.Defend);
            world.Run(TimeSpan.FromHours(8), 4);
            Assert.That(world.Battles, Is.Empty);
            Assert.That((blue.Blob<ArmyDB>().Marching, blue.Blob<ArmyDB>().SallyFromId), Is.EqualTo((false, -1)));
            Assert.That(KmToBlue(world, blue), Is.LessThan(0.1));
        }
    }

    [Test]
    public void OrdersToAttack_TakeAGarrisonOut_AgainstAnEnemyThatStandsThere_AndASavedSallyEndsTheSame()
    {
        var world = new World(_start);
        var blue = GroundArmies.Raise(world.Colony("Blue home"), "Blue army", Rifles(6), ArmyPosture.Defend);
        RedAt(world, 15, Rifles(3), ArmyPosture.Defend);
        world.Run(TimeSpan.FromHours(2));
        Assert.That(blue.Blob<ArmyDB>().Marching, Is.False);
        GroundArmies.SetPosture(blue, ArmyPosture.Attack);
        world.Run(TimeSpan.FromMinutes(5));
        Assert.That(blue.Blob<ArmyDB>().SallyFromId, Is.GreaterThanOrEqualTo(0));
        var loaded = new World(Save(world.Game));
        foreach (var its in new[] { world, loaded })
            its.Run(TimeSpan.FromHours(12));
        Assert.That(world.Battles, Has.Count.EqualTo(1));
        Assert.That(loaded.Record, Is.EqualTo(world.Record));
        Assert.That(loaded.Army("Blue army").Blob<ArmyDB>().SallyFromId, Is.EqualTo(blue.Blob<ArmyDB>().SallyFromId));
    }

    [Test]
    public void RulesAndArmies_FromBeforeThereWereSallies_LoadWithTheDefaults()
    {
        var rules = new World(_start).Game.GroundCombat.Rules.Battle!;
        JObject old = JObject.FromObject(rules), army = JObject.FromObject(new ArmyDB());
        Assert.That((old.Remove("SallyKm"), army.Remove("SallyFromId")), Is.EqualTo((true, true)));
        Assert.That((old.Remove("OuterDefence"), army.Remove("OutsideOf"), army.Remove("HeldInside"), army.Remove("DrivenInAt")), Is.EqualTo((true, true, true, true)));
        var (read, its) = (old.ToObject<GroundBattleRulesBlueprint>()!, army.ToObject<ArmyDB>()!);
        Assert.That((read.SallyKm, its.SallyFromId), Is.EqualTo((rules.SallyKm, -1)));
        Assert.That(JObject.FromObject(read.OuterDefence).ToString(), Is.EqualTo(JObject.FromObject(rules.OuterDefence).ToString()));
        Assert.That((its.OutsideOf, its.HeldInside.Count, its.DrivenInAt), Is.EqualTo((-1, 0, -1)));
    }

    // ----- positions outside -----

    /// <summary>Red marches up from 40 km off to attack, until there is a battle or an assault.</summary>
    static Entity RedAttacks(World world, Dictionary<string, int> groups)
    {
        var red = RedAt(world, 40, groups, ArmyPosture.Attack);
        Assert.That(GroundArmies.March(red, BlueSite), Is.True);
        for (int i = 0; i < 1440 && red.Blob<ArmyDB>() is { BattleId: < 0, AssaultId: < 0 }; i++)
            world.Run(TimeSpan.FromMinutes(1));
        return red;
    }

    static void ToTheEndOfTheBattle(World world)
    {
        for (int i = 0; i < 60 && !world.Battles[0].Over; i++)
            world.Run(TimeSpan.FromHours(6));
        TestContext.Out.WriteLine(string.Join("\n", world.Battles[0].Notes.Select(n => $"{n.At:dd HH:mm} {n.Text}")));
        Assert.That(world.Battles[0].Over, Is.True);
    }

    static string WinnerOf(GroundBattle battle) => battle.Winner is { } side ? battle.Armies.First(a => a.Side == side).Name : "nobody";

    static string Listed(IEnumerable<GroupState> groups) => string.Join(", ", groups.GroupBy(g => g.GroupDesignId).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Count()} {g.Key}"));

    static int Of(IEnumerable<GroupState> groups, string design) => groups.Sum(g => g.Members.Where(m => m.DesignId == design).Sum(m => m.Count));

    [Test]
    public void AMixedGarrison_PostsVehiclesAndTheLongestReachOutside_AndMostRiflesInside()
    {
        var world = new World(_start);
        var (rules, runner) = (GroundArmies.RulesOf(world.Game).OuterDefence, world.Game.GroundCombat.Runner);
        (List<GroupState> Outside, List<GroupState> Inside) Share(Dictionary<string, int> groups) => Garrisons.Share(GroundArmies.Fresh(world.Game, groups), rules, runner);

        var mixed = Share(new() { ["rifle-section"] = 6, ["guided-missile-team"] = 2, ["anti-tank-gun-team"] = 2, ["field-howitzer-battery"] = 1, ["tank-squad"] = 1, ["supply-column"] = 1, ["troop-truck-group"] = 1 });
        Assert.That(Listed(mixed.Outside), Is.EqualTo("2 anti-tank-gun-team, 1 field-howitzer-battery, 2 guided-missile-team, 1 rifle-section, 1 supply-column, 1 tank-squad"));
        Assert.That(Listed(mixed.Inside), Is.EqualTo("5 rifle-section, 1 troop-truck-group"));

        var missiles = Share(new() { ["guided-missile-team"] = 10 });
        Assert.That((missiles.Outside.Count, missiles.Inside.Count), Is.EqualTo((6, 4)), "however far they reach, some stay inside");
        var rifles = Share(Rifles(12));
        Assert.That((rifles.Outside.Count, rifles.Inside.Count), Is.EqualTo((3, 9)), "a quarter of the riflemen, when there is nobody else");
        Assert.That(Share(new() { ["rifle-section"] = 1, ["supply-column"] = 1 }).Outside, Is.Empty, "one section is inside, and trucks do not go out alone");
    }

    [Test]
    public void SoldiersOfAMixedGroup_AreInsideWhileTheirCarriersAreOutside_AndTheyAreOneGroupAfterwards()
    {
        var world = new World(_start);
        var (made, session) = Client(world, "Blue home");
        using var server = made;
        var colony = world.Colony("Blue home");
        string group = server.SubmitCommand(session, new SaveGroundGroupCommand(colony.FactionOwnerID,
            new GroundGroupSpec("", "Mounted section", new Dictionary<string, int> { ["rifle-soldier"] = 10, ["troop-carrier"] = 2 }))).CommandId!;
        var blue = GroundArmies.Raise(colony, "Blue army", new Dictionary<string, int> { [group] = 4 }, ArmyPosture.Defend);
        var db = blue.Blob<ArmyDB>();
        var kinds = db.Groups[0].Ammo.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
        RedAttacks(world, Rifles(1));
        Assert.That(db.OutsideOf, Is.EqualTo(colony.Id));
        var outside = world.Battles.Single().Armies.Single(a => a.Name == "Blue army").Groups;
        Assert.That((Of(outside, "troop-carrier"), Of(outside, "rifle-soldier"), Of(db.HeldInside, "troop-carrier"), Of(db.HeldInside, "rifle-soldier")), Is.EqualTo((8, 10, 0, 30)));
        Assert.That(db.HeldInside.All(g => outside.Count(o => o.Id == g.Id) == 1), Is.True);
        Assert.That(ColonyOccupations.Garrison(colony, world.Now), Is.EqualTo(48), "each of them once");
        GroundArmies.SetPosture(world.Army("Red army"), ArmyPosture.Withdraw);
        ToTheEndOfTheBattle(world);
        Assert.That((db.HeldInside.Count, db.Groups.Count, Of(db.Groups, "troop-carrier"), Of(db.Groups, "rifle-soldier")), Is.EqualTo((0, 4, 8, 40)));
        Assert.That(db.Groups.Select(g => g.Id), Is.EqualTo(new[] { 1, 2, 3, 4 }));
        Assert.That(db.Groups.All(g => g.Ammo.Keys.OrderBy(k => k, StringComparer.Ordinal).SequenceEqual(kinds)), Is.True);
    }

    [Test]
    public void PositionsOutside_AreFoughtForFirst_AndThoseDrivenBackDefendTheInside()
    {
        var world = new World(_start);
        var colony = world.Colony("Blue home");
        var blue = GroundArmies.Raise(colony, "Blue army", new Dictionary<string, int> { ["rifle-section"] = 6, ["anti-tank-gun-team"] = 1 }, ArmyPosture.Defend);
        var db = blue.Blob<ArmyDB>();
        int all = People(blue);
        var (server, session) = Client(world, "Blue home");
        using var _ = server;
        GroundArmyView Seen() => server.GetGroundForces(session).Armies.Single();
        Assert.That(Seen().Defence, Does.StartWith("If attacked, positions outside: ").And.Contain("Inside: 4 x "));

        RedAttacks(world, new() { ["assault-section"] = 14, ["tank-squad"] = 6, ["supply-column"] = 1 });
        var battle = world.Battles.Single();
        var posted = battle.Armies.Single(a => a.Name == "Blue army");
        Assert.That(colony.HasDataBlob<InteriorFightDB>(), Is.False);
        Assert.That((posted.Groups.Count, db.HeldInside.Count, battle.HasObjective), Is.EqualTo((3, 4, true)));
        Assert.That((posted.Plan, posted.Groups.All(g => g.DugIn >= 1)), Is.EqualTo(((ClashPlan?)ClashPlan.Hold, true)), "dug in, and they go after nobody");
        Assert.That(ColonyOccupations.Garrison(colony, world.Now), Is.EqualTo(all), "the whole army is the garrison");
        Assert.That((Seen().GarrisonId, Seen().Station, Seen().Strength), Is.EqualTo((colony.Id, "Garrison of Blue home, defending it outside", all)));
        Assert.That(Seen().Defence, Does.StartWith("Holding positions outside: "));

        var loaded = new World(Save(world.Game));
        foreach (var w in new[] { world, loaded })
        {
            ToTheEndOfTheBattle(w);
            var its = w.Colony("Blue home");
            for (int i = 0; i < 20 && !its.HasDataBlob<InteriorFightDB>(); i++)
                w.Run(TimeSpan.FromHours(6));
            Assert.That((w.Battles.Count, WinnerOf(w.Battles[0])), Is.EqualTo((1, "Red army")));
            var party = Fight(its).Parties.Single(p => p.Side == 1 && p.Name == "Blue army");
            Assert.That(Fight(its).Frames[0].Groups.Count(g => g.State.Id / 1000 == party.Number), Is.GreaterThanOrEqualTo(4));
        }
        Assert.That(loaded.Record, Is.EqualTo(world.Record));
        Assert.That((db.OutsideOf, db.HeldInside.Count, db.DrivenInAt), Is.EqualTo((-1, 0, colony.Id)));
        ToTheEnd(world, colony);
    }

    /// <summary>One that is much too weak does not even try, and goes home.</summary>
    [TestCase(9, "Blue army")]
    [TestCase(3, "nobody")]
    public void PositionsOutsideThatHold_KeepTheEnemyOut_AndAreThereTheNextTime(int sections, string winner)
    {
        var world = new World(_start);
        var colony = world.Colony("Blue home");
        var blue = GroundArmies.Raise(colony, "Blue army", new Dictionary<string, int> { ["rifle-section"] = 6, ["tank-squad"] = 5, ["supply-column"] = 1 }, ArmyPosture.Defend);
        var red = RedAttacks(world, Rifles(sections));
        ToTheEndOfTheBattle(world);
        var db = blue.Blob<ArmyDB>();
        Assert.That(WinnerOf(world.Battles[0]), Is.EqualTo(winner));
        Assert.That(!red.IsValid || red.Blob<ArmyDB>() is { Marching: true, Posture: ArmyPosture.Withdraw }, Is.True, "gone, or on its way home");
        Assert.That((colony.HasDataBlob<InteriorFightDB>(), db.Marching, db.Posture, db.DrivenInAt, KmToBlue(world, blue) < 0.1), Is.EqualTo((false, false, ArmyPosture.Defend, -1, true)));
        Assert.That(Garrisons.Posted(blue, colony, world.Now).Outside, Is.Not.Empty);
    }

    /// <summary>Tanks cannot go in, and nobody comes out again while they are there.</summary>
    [Test]
    public void AnAttackerWhoCannotGoIn_FightsForThePositionsOnce()
    {
        var world = new World(_start);
        var colony = world.Colony("Blue home");
        var db = GroundArmies.Raise(colony, "Blue army", Rifles(6), ArmyPosture.Defend).Blob<ArmyDB>();
        var red = RedAttacks(world, new() { ["tank-squad"] = 8 });
        ToTheEndOfTheBattle(world);
        Assert.That(WinnerOf(world.Battles[0]), Is.EqualTo("Red army"));
        world.Run(TimeSpan.FromDays(10), 5);
        Assert.That((world.Battles.Count, colony.HasDataBlob<InteriorFightDB>(), db.DrivenInAt), Is.EqualTo((1, false, colony.Id)));
        StandAt(red, NearBlue(200), ArmyPosture.Defend);
        world.Run(TimeSpan.FromDays(2), 2);
        Assert.That(db.DrivenInAt, Is.EqualTo(-1), "with the enemy gone they take up their positions again");
    }

    /// <summary>As in a save from before anybody was outside: the enemy is there already, with nothing planned.</summary>
    [TestCase(true)]
    [TestCase(false)]
    public void AnEnemyWhoWaitsBeforeAGarrison_MeetsThoseOutside(bool load)
    {
        var world = new World(_start);
        world.Run(TimeSpan.FromHours(1));
        var blue = GroundArmies.Raise(world.Colony("Blue home"), "Blue army", Rifles(6), ArmyPosture.Defend);
        var red = RedAt(world, 0, new() { ["tank-squad"] = 2 }, ArmyPosture.Attack);
        (blue.Blob<ArmyDB>().NextEvent, red.Blob<ArmyDB>().NextEvent) = (null, null);
        if (load)
            world = new World(Save(world.Game));
        world.Run(load ? TimeSpan.FromSeconds(5) : TimeSpan.FromDays(1));
        Assert.That(world.Battles, Has.Count.EqualTo(1));
    }

    [Test]
    public void AnEnemyWhoMarchesPast_IsLeftAlone()
    {
        var world = new World(_start);
        GroundArmies.Raise(world.Colony("Blue home"), "Blue army", new Dictionary<string, int> { ["rifle-section"] = 6, ["tank-squad"] = 1 }, ArmyPosture.Defend);
        var red = RedAt(world, 20, Rifles(3), ArmyPosture.Attack);
        Assert.That(GroundArmies.March(red, NearBlue(-20)), Is.True);
        world.Run(TimeSpan.FromHours(12), 6);
        Assert.That((world.Battles.Count, red.Blob<ArmyDB>().Marching), Is.EqualTo((0, false)));
    }
}
