using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Factions;
using Pulsar4X.GroundCombat;
using Pulsar4X.Names;
using Pulsar4X.Salvage;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Armies whose home colony is lost (<see cref="ArmyHomes"/>): they get another one, or are homeless, surrender when beaten and desert when they starve.</summary>
public partial class ArmyTests
{
    static readonly RoutePoint InTheField = new(4, 21);

    static Dictionary<string, int> Rifles(int sections) => new() { ["rifle-section"] = sections };

    static int PrisonersOf(World world, int captor, int of) => SalvageFactionDB.Of(world.Game.Factions[captor]).Prisoners.GetValueOrDefault(of);

    /// <summary>Red has both colonies of Blue, without a fight.</summary>
    static (int Red, int Blue) RedTakesAll(World world)
    {
        Entity home = world.Colony("Blue home"), north = world.Colony("Blue north");
        int red = world.Colony("Red home").FactionOwnerID, blue = home.FactionOwnerID;
        ColonyCapture.Take(home, red, world.Now);
        ColonyCapture.Take(north, red, world.Now);
        return (red, blue);
    }

    [Test]
    public void AnArmyWhoseHomeIsTaken_GetsTheNearestOneLeft_AndTurnsBackFromTheOld()
    {
        var world = new World(_start);
        Entity home = world.Colony("Blue home"), north = world.Colony("Blue north");
        var army = StandAt(GroundArmies.Raise(home, "Blue army", Rifles(3), ArmyPosture.Defend), InTheField, ArmyPosture.Withdraw);
        Assert.That(GroundArmies.March(army, BlueSite), Is.True);
        var db = army.Blob<ArmyDB>();
        int red = world.Colony("Red home").FactionOwnerID;
        ColonyCapture.Take(home, red, world.Now);
        Assert.That((db.HomeColonyId, db.Homeless, db.Route[^1], db.Posture), Is.EqualTo((north.Id, false, NorthSite, ArmyPosture.Withdraw)));

        ColonyCapture.Take(north, red, world.Now);
        Assert.That((db.HomeColonyId, db.Homeless, db.Marching, db.Posture), Is.EqualTo((-1, true, false, ArmyPosture.Defend)), "nobody goes home to the enemy");
    }

    /// <summary>Until 30 December 2026 an army kept a home that was the enemy's.</summary>
    [TestCase(true)]
    [TestCase(false)]
    public void ASaveWithALostHome_IsPutRight_AndTellsItsOwnerOnce(bool another)
    {
        var world = new World(_start);
        int blue = world.Colony("Blue home").FactionOwnerID;
        var army = StandAt(GroundArmies.Raise(world.Colony("Blue home"), "Blue army", Rifles(3), ArmyPosture.Defend), InTheField, ArmyPosture.Defend);
        if (!another)
            RedTakesAll(world);
        (army.Blob<ArmyDB>().HomeColonyId, army.Blob<ArmyDB>().Homeless) = (world.Colony("Red home").Id, false);
        int before = world.Game.Factions[blue].Blob<FactionInfoDB>().EventLog.GetEvents().Count(e => e.EventType == EventType.ArmyHomeless);

        var loaded = new World(Save(new World(Save(world.Game)).Game));
        var db = loaded.Army("Blue army").Blob<ArmyDB>();
        Assert.That((db.HomeColonyId, db.Homeless), Is.EqualTo((another ? world.Colony("Blue home").Id : -1, !another)));
        var told = loaded.Game.Factions[blue].Blob<FactionInfoDB>().EventLog.GetEvents().Count(e => e.EventType == EventType.ArmyHomeless);
        Assert.That(told - before, Is.EqualTo(another ? 0 : 1), "once, also when it is loaded twice");
    }

    [TestCase(ArmyPosture.Attack)]
    [TestCase(ArmyPosture.Defend)]
    public void AHomelessArmyThatIsBeaten_Surrenders_AndOneWithAHomeGetsAway(ArmyPosture victor)
    {
        foreach (bool homeless in new[] { true, false })
        {
            var world = new World(_start);
            var blueArmy = StandAt(GroundArmies.Raise(world.Colony("Blue home"), "Blue army", Rifles(3), ArmyPosture.Defend), InTheField, ArmyPosture.Defend);
            int red = world.Colony("Red home").FactionOwnerID, blue = blueArmy.FactionOwnerID;
            if (homeless)
                RedTakesAll(world);
            StandAt(GroundArmies.Raise(world.Colony("Red home"), "Red army", TestForce, ArmyPosture.Defend), InTheField, victor);
            world.Run(TimeSpan.FromSeconds(3));
            var battle = world.Battles.Single();
            GroundArmies.SetPosture(blueArmy, ArmyPosture.Withdraw);
            for (int day = 0; day < 8 && !battle.Over; day++)
                world.Run(TimeSpan.FromHours(12));
            TestContext.Out.WriteLine(string.Join("\n", battle.Notes.Select(n => n.Text)));
            int side = battle.Armies.Single(a => a.Name == "Red army").Side;
            Assert.That((battle.Over, battle.Winner), Is.EqualTo((true, (int?)side)));
            int prisoners = battle.Prisoners(1 - side, world.Game.GroundCombat.Runner);
            Assert.That(PrisonersOf(world, red, blue), Is.EqualTo(prisoners));
            if (homeless)
            {
                Assert.That(blueArmy.IsValid, Is.False, "nothing is left of it, to come back a day later");
                Assert.That(prisoners, Is.GreaterThan(0));
                Assert.That(battle.Notes[^1].Text, Does.Contain($"{prisoners} of Blue were taken prisoner."));
            }
            else if (victor == ArmyPosture.Attack)
                Assert.That(battle.Notes.Select(n => n.Text), Has.None.Contains("lays down its arms"), "whoever is caught, is caught in the field");
            else
                Assert.That((blueArmy.IsValid, blueArmy.Blob<ArmyDB>().NoContactBefore > world.Now.AddHours(-24)), Is.EqualTo((true, true)));
        }
    }

    [Test]
    public void AHomelessArmyWithoutFood_LosesATenthADay_AndDisbandsBelowTen()
    {
        var world = new World(_start);
        // Hunger is switched off in this world.
        GroundArmies.RulesOf(world.Game).HungerMoralePerDay = 10;
        // Without a garrison the people of a taken colony would soon be back with Blue, who then has a home again.
        world.Game.GroundCombat.Rules.Occupation!.LossPerDay = 0;
        var army = StandAt(GroundArmies.Raise(world.Colony("Blue home"), "Blue army", Rifles(3), ArmyPosture.Defend), InTheField, ArmyPosture.Defend);
        var housed = StandAt(GroundArmies.Raise(world.Colony("Red home"), "Red army", Rifles(3), ArmyPosture.Defend), new RoutePoint(-3, 18), ArmyPosture.Defend);
        int blue = army.FactionOwnerID;
        RedTakesAll(world);
        List<string> Told() => world.Game.Factions[blue].Blob<FactionInfoDB>().EventLog.GetEvents().Where(e => e.EventType == EventType.ArmyHomeless).Select(e => e.Message).ToList();
        Assert.That(Told(), Has.Count.EqualTo(1), "it is homeless");
        world.Run(TimeSpan.FromDays(2), 2);
        Assert.That(People(army), Is.EqualTo(30), "they have their rations yet");

        foreach (var starving in new[] { army, housed })
            starving.Blob<ArmyDB>().Groups = starving.Blob<ArmyDB>().Groups.Select(g => g with { HungryDays = 9, Morale = 40 }).ToList();
        var left = new List<int>();
        for (int day = 0; day < 15 && army.IsValid; day++)
        {
            world.Run(TimeSpan.FromDays(1));
            left.Add(army.IsValid ? People(army) : 0);
        }
        TestContext.Out.WriteLine(string.Join(", ", left) + "\n" + string.Join("\n", Told()));
        Assert.That(left.Take(3), Is.EqualTo(new[] { 27, 25, 22 }), "30 people less a tenth each day, and never a part of one");
        Assert.That((left[^2], left[^1]), Is.EqualTo((10, 0)));
        Assert.That(Told(), Has.Count.EqualTo(3), "homeless, desertion, and the end");
        Assert.That(People(housed), Is.EqualTo(30), "one that has a home only loses heart");
    }

    [Test]
    public void AnArmyInABattleAtItsColony_IsItsGarrison()
    {
        var world = new World(_start);
        var colony = world.Colony("Blue home");
        ColonyCapture.Take(colony, world.Colony("Red home").FactionOwnerID, world.Now);
        var red = StandAt(GroundArmies.Raise(world.Colony("Red home"), "Red army", Rifles(6), ArmyPosture.Defend), BlueSite, ArmyPosture.Attack);
        Assert.That(ColonyOccupations.Garrison(colony, world.Now), Is.EqualTo(60));
        double control = colony.Blob<ColonyOccupationDB>().Control;
        StandAt(GroundArmies.Raise(world.Colony("Blue north"), "Blue army", Rifles(6), ArmyPosture.Defend), new RoutePoint(BlueSite.LatitudeDeg + 0.03, BlueSite.LongitudeDeg), ArmyPosture.Defend);
        world.Run(TimeSpan.FromSeconds(3));
        Assert.That(red.Blob<ArmyDB>().BattleId, Is.GreaterThanOrEqualTo(0));
        Assert.That(ColonyOccupations.Garrison(colony, world.Now), Is.EqualTo(60), "in the battle as before it, and without the enemy's");
        world.Run(TimeSpan.FromDays(1));
        Assert.That(colony.Blob<ColonyOccupationDB>().Control, Is.GreaterThan(control));
    }
}
