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
    public void AGarrisonThatDefends_FightsInside_WhenTheEnemyComesToAttack()
    {
        var world = new World(_start);
        var colony = world.Colony("Blue home");
        var blue = GroundArmies.Raise(colony, "Blue army", Rifles(6), ArmyPosture.Defend);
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
        Assert.That((old.ToObject<GroundBattleRulesBlueprint>()!.SallyKm, army.ToObject<ArmyDB>()!.SallyFromId), Is.EqualTo((rules.SallyKm, -1)));
    }
}
