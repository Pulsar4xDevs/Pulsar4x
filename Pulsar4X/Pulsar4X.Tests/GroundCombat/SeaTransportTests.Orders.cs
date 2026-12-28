using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>What fits aboard, orders that cannot be carried out or are changed, armies put aboard by hand, and battles on the way.</summary>
public partial class SeaTransportTests
{
    static List<GroupState> Groups(ArmyTests.World world, params (string Design, int Count)[] groups)
        => groups.SelectMany(g => Enumerable.Repeat(g.Design, g.Count)).Select((design, i) => GroupState.Fresh(i + 1, world.Game.StartingGameData.GroundGroups[design], 1, default, 0, 0, world.Game.GroundCombat.Runner)).ToList();

    static double Kg(ArmyTests.World world, string design) => world.Game.StartingGameData.GroundDesigns[design].PartsIn(world.Game.StartingGameData).Sum(p => p.MassKg);

    static GroupState With(GroupState g, GroundCondition condition, int count)
        => g with { Members = new[] { g.Members[0] with { Count = g.Members[0].Count - count }, g.Members[0] with { Count = count, Condition = condition } } };

    [Test]
    public void WhatAnArmyNeeds_AndWhatAFlotillaHolds()
    {
        var world = Load();
        var data = world.Game.StartingGameData;
        SeaLift Needs(params (string, int)[] groups) => SeaTransports.NeedsOf(Groups(world, groups), data);
        Assert.Multiple(() =>
        {
            Assert.That(Needs(("rifle-section", 2)), Is.EqualTo(new SeaLift(20, 0)));
            int tanks = data.GroundGroups["tank-squad"].Members["tank"];
            var both = Needs(("rifle-section", 1), ("tank-squad", 1));
            Assert.That(both.Seats, Is.EqualTo(10));
            Assert.That(both.DeckKg, Is.EqualTo(tanks * Kg(world, "tank")).Within(1));
            // Those that swim go by themselves, and take soldiers in their own seats.
            Assert.That(Needs(("amphibious-squad", 1)), Is.EqualTo(new SeaLift(0, 0)));
            int inside = data.GroundGroups["amphibious-squad"].Members["amphibious-carrier"] * 10;
            Assert.That(Needs(("amphibious-squad", 1), ("rifle-section", 5)).Seats, Is.EqualTo(Math.Max(0, 50 - inside)));

            var ships = Groups(world, ("landing-ship-squad", 2));
            Assert.That(SeaTransports.RoomOf(ships, data), Is.EqualTo(new SeaLift(120, 160000)));
            Assert.That(SeaTransports.RoomOf(new[] { With(ships[0], GroundCondition.MobilityOut, 1), With(ships[1], GroundCondition.Out, 1) }, data), Is.EqualTo(new SeaLift(60, 80000)), "one cannot move and one is sunk");
            Assert.That(SeaTransports.RoomOf(Groups(world, ("landing-ship-squad", 1), ("rifle-section", 1)), data).Seats, Is.EqualTo(50), "its own soldiers keep their seats");
            // A swimming carrier whose drive is gone has to be carried like any other vehicle.
            var stuck = With(Groups(world, ("amphibious-squad", 1))[0], GroundCondition.MobilityOut, 1);
            Assert.That(SeaTransports.NeedsOf(new[] { stuck }, data).DeckKg, Is.EqualTo(Kg(world, "amphibious-carrier")).Within(1));

            Assert.That(SeaTransports.IsFlotilla(ships, data), Is.True);
            Assert.That(SeaTransports.IsFlotilla(Groups(world, ("landing-ship-squad", 1), ("hovercraft-squad", 1), ("patrol-boat-squad", 1)), data), Is.True);
            Assert.That(SeaTransports.IsFlotilla(Groups(world, ("landing-ship-squad", 1), ("tank-squad", 1)), data), Is.False);
            Assert.That(SeaTransports.IsFlotilla(Groups(world, ("rifle-section", 1)), data), Is.False);
            Assert.That(new SeaLift(10, 5000).Holds(new SeaLift(10, 5000)), Is.True);
            Assert.That(new SeaLift(9, 5000).Holds(new SeaLift(10, 0)), Is.False);
            Assert.That(new SeaLift(10, 5000).Holds(new SeaLift(0, 5001)), Is.False);
        });
    }

    [Test]
    public void WithoutAFlotilla_OrWithoutRoom_OrWithoutAWay_TheOrderSaysWhy()
    {
        var world = Load();
        var army = Put(world, Inland, "Expedition", Company);
        string none = GroundArmies.Order(army, Island)!;
        Assert.That(none, Does.Contain("no sea transports").And.Contain("seats for 60 soldiers").And.Contain("Transport flotilla"));

        var small = Put(world, Port, "Small flotilla", new() { ["landing-ship-squad"] = 1, ["patrol-boat-squad"] = 1 });
        var large = Put(world, Inland, "Expeditionary corps", new() { ["rifle-section"] = 7 });
        string little = GroundArmies.Order(large, Island)!;
        Assert.That(little, Does.Contain("seats for 70 soldiers").And.Contain("Small flotilla has seats for 60 soldiers and 80.0 t of vehicle deck"));
        Assert.That((Db(large).Crossing, Db(large).Marching, Db(small).ServesId), Is.EqualTo(((SeaCrossing?)null, false, -1)), "a refused order changes nothing");

        // What cannot get to the sea cannot fetch anybody.
        GroundArmies.Disband(small);
        Put(world, new RoutePoint(2, 18), "Flotilla in the desert", Ships);
        Assert.That(GroundArmies.Order(army, Island), Does.Contain("at the coast"));
        // Blue's ships do not count.
        Put(world, Port, "Blue flotilla", Ships, "Blue home");
        Assert.That(GroundArmies.Order(army, Island), Does.Contain("at the coast"));
        foreach (string text in new[] { none, little })
            TestContext.Out.WriteLine(text);
    }

    [Test]
    public void AnotherOrder_FreesTheFlotilla_AndTheNextArmyGetsIt()
    {
        var world = Load();
        var (army, flotilla) = Pair(world);
        var second = Put(world, new RoutePoint(-14, 38), "Second", new() { ["rifle-section"] = 3 });
        Assert.That(GroundArmies.Order(army, Island), Is.Null);
        world.Run(TimeSpan.FromHours(12));
        Assert.That(GroundArmies.Order(second, Island), Does.Contain("busy"));
        var way = Db(army).Crossing;
        Assert.That(GroundArmies.Order(army, new RoutePoint(0, -160)), Is.Not.Null, "nobody lives in the middle of the ocean");
        Assert.That(Db(army).Crossing, Is.SameAs(way), "an order that cannot be carried out leaves the one before");

        Assert.That(GroundArmies.Order(army, Inland), Is.Null);
        Assert.That((Db(army).Crossing, Db(flotilla).ServesId, Db(flotilla).Marching), Is.EqualTo(((SeaCrossing?)null, -1, false)));
        Assert.That(GroundArmies.Order(second, Island), Is.Null);
        Assert.That(Db(flotilla).ServesId, Is.EqualTo(second.Id));

        // The flotilla has another order: the army does without, and stops when there is no other.
        Assert.That(GroundArmies.Order(flotilla, AtSea), Is.Null);
        Assert.That((Db(second).Crossing, Db(second).Marching, Db(flotilla).ServesId, Db(flotilla).Marching), Is.EqualTo(((SeaCrossing?)null, false, -1, true)));
        world.Run(TimeSpan.FromDays(10));
        Assert.That(GroundArmies.Order(second, Island), Is.Null);
        var other = Put(world, Port, "Other flotilla", Ships);
        Assert.That(GroundArmies.Disband(flotilla), Is.True);
        Assert.That((Db(second).Crossing?.FlotillaId, Db(other).ServesId), Is.EqualTo(((int?)other.Id, second.Id)), "another one takes its place");
        Assert.That(GroundArmies.Disband(second), Is.True);
        Assert.That((Db(other).ServesId, Db(other).Marching), Is.EqualTo((-1, false)));
    }

    [Test]
    public void AtSea_ItCanBeSentElsewhere_ButNotDisbanded()
    {
        var world = Load();
        var (army, flotilla) = Pair(world);
        Assert.That(GroundArmies.Order(army, Island), Is.Null);
        RunUntil(world, () => Db(army).Aboard);
        world.Run(TimeSpan.FromHours(12));
        Assert.That(GroundArmies.Disband(army) || GroundArmies.Disband(flotilla), Is.False);
        Assert.That(GroundArmies.FreeArmies(GroundArmies.BodyOf(army)).Select(a => a.Entity), Does.Not.Contain(army).And.Contain(flotilla));
        Assert.That(SeaTransports.Disembark(army), Does.Contain("at sea"));
        // Back to where it came from.
        Assert.That(GroundArmies.Order(army, Inland), Is.Null);
        Assert.That(Db(army).Aboard, Is.True);
        RunUntil(world, () => !Db(army).Aboard && !Db(army).Marching);
        Assert.That(Km(army, At(world, army), Inland), Is.LessThan(1));
        Assert.That(SeaTransports.CargoOf(flotilla), Is.Null);
    }

    [Test]
    public void AMusteringArmy_IsFetchedWhenItIsReady()
    {
        var world = Load();
        var flotilla = Put(world, Port, "Flotilla", Ships);
        var army = GroundArmies.Raise(world.Colony("Red home"), "Expedition", Company, ArmyPosture.Defend, TimeSpan.FromDays(3));
        Assert.That(GroundArmies.Order(army, Island), Is.Null);
        Assert.That((Db(army).GoesOnTo, Db(flotilla).ServesId), Is.EqualTo(((RoutePoint?)Island, -1)));
        RunUntil(world, () => Db(army).Aboard);
        RunUntil(world, () => Db(army) is { Aboard: false, Marching: false });
        Assert.That(Km(army, At(world, army), Island), Is.LessThan(1));
    }

    /// <summary>The player's colony on Earth is in the middle of the Sahara.</summary>
    [Test]
    public void AFlotillaOfAnInlandColony_IsLaunchedAtTheCoast_AndFetchesItsArmies()
    {
        var world = Load();
        var desert = new RoutePoint(20, 1.4);
        ColonySites.Place(world.Colony("Red home"), desert.LatitudeDeg, desert.LongitudeDeg);
        var army = GroundArmies.Raise(world.Colony("Red home"), "Expedition", Company, ArmyPosture.Defend);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var flotilla = GroundArmies.Raise(world.Colony("Red home"), "Flotilla", Ships, ArmyPosture.Defend);
        TestContext.Out.WriteLine(FormattableString.Invariant($"launched in {watch.ElapsedMilliseconds} ms at {At(world, flotilla)}, {Km(army, desert, At(world, flotilla)):0} km away"));
        Assert.That(At(world, army), Is.EqualTo(desert), "an army stands at its colony");
        Assert.That(Grid(world).IsLand(At(world, flotilla)), Is.True);
        Assert.That(Km(army, desert, At(world, flotilla)), Is.InRange(300, 2500));
        Assert.That(GroundArmies.Order(army, new RoutePoint(20, -77)), Is.Null, "to the Americas Compact in Cuba");
        RunUntil(world, () => Db(army) is { Crossing: null, Marching: false }, 90);
        Assert.That(Km(army, At(world, army), new RoutePoint(20, -77)), Is.LessThan(1));

        ColonySites.Place(world.Colony("Red home"), Port.LatitudeDeg, Port.LongitudeDeg);
        Assert.That(At(world, GroundArmies.Raise(world.Colony("Red home"), "Port flotilla", Ships, ArmyPosture.Defend)), Is.EqualTo(Port), "a port launches its own");
    }

    [Test]
    public void ByHand_AnArmyGoesAboard_IsSentAcross_AndGoesAshore()
    {
        var world = Load();
        var (army, flotilla) = Pair(world);
        var escort = Put(world, Port, "Escort", new() { ["patrol-boat-squad"] = 1 });
        Assert.That(SeaTransports.Embark(army, escort), Does.Contain("no room"));
        Assert.That(SeaTransports.Embark(flotilla, army), Is.Not.Null);
        Assert.That(SeaTransports.Embark(army, flotilla), Is.Null);
        Assert.That(SeaTransports.Refusal(army, flotilla), Does.Contain("on its way"));
        // It changes its mind, and then again.
        Assert.That(SeaTransports.Disembark(army), Is.Null);
        Assert.That((Db(army).Crossing, Db(army).Marching, Db(flotilla).ServesId, Db(flotilla).Marching), Is.EqualTo(((SeaCrossing?)null, false, -1, false)));
        Assert.That(SeaTransports.Embark(army, flotilla), Is.Null);
        RunUntil(world, () => Db(army).Aboard);
        world.Run(TimeSpan.FromDays(2));
        Assert.That((Db(army).Aboard, Db(flotilla).Marching), Is.EqualTo((true, false)), "it waits aboard for orders");
        Assert.That(SeaTransports.Disembark(army), Is.Null);
        Assert.That(Lands(army), Is.True);
        RunUntil(world, () => Db(army).Crossing == null);
        Assert.That((Db(army).Aboard, Db(flotilla).ServesId, Grid(world).IsLand(At(world, army))), Is.EqualTo((false, -1, true)));

        // They are together now, so it begins at once.
        Assert.That(SeaTransports.Embark(army, flotilla), Is.Null);
        Assert.That(Boards(army), Is.True);
        RunUntil(world, () => Db(army).Aboard);
        Assert.That(GroundArmies.Order(army, Island), Is.Null);
        RunUntil(world, () => Db(army) is { Aboard: false, Marching: false });
        Assert.That(Km(army, At(world, army), Island), Is.LessThan(1));
    }

    [Test]
    public void VesselsThatGoDown_TakeTheirShareOfTheArmyWithThem()
    {
        var world = Load();
        var (army, flotilla) = Pair(world);
        Assert.That(GroundArmies.Order(army, Island), Is.Null);
        RunUntil(world, () => Db(army).Aboard);
        var data = world.Game.StartingGameData;
        SeaLift before = SeaTransports.NeedsOf(Db(army).Groups, data);
        int tanks = data.GroundGroups["tank-squad"].Members["tank"];
        SeaTransports.CargoAfterBattle(flotilla, world.Now);
        Assert.That(SeaTransports.NeedsOf(Db(army).Groups, data), Is.EqualTo(before), "nothing went down");

        Db(flotilla).Groups = new() { Db(flotilla).Groups[0], With(Db(flotilla).Groups[1], GroundCondition.Out, 1) };
        SeaTransports.CargoAfterBattle(flotilla, world.Now);
        var left = SeaTransports.NeedsOf(Db(army).Groups, data);
        Assert.That(left.Seats, Is.EqualTo(before.Seats * 3 / 4).Within(1), "a quarter of the seats went down");
        Assert.That(left.DeckKg / Kg(world, "tank"), Is.EqualTo(Math.Round(tanks * 0.75)).Within(0.51));
        SeaTransports.CargoAfterBattle(flotilla, world.Now);
        Assert.That(SeaTransports.NeedsOf(Db(army).Groups, data), Is.EqualTo(left), "and nobody twice");

        Db(flotilla).Groups = new();
        SeaTransports.CargoAfterBattle(flotilla, world.Now);
        Assert.That(army.IsValid, Is.False, "with the last vessel all of it is lost");
        Assert.That(Db(flotilla).ServesId, Is.EqualTo(-1));
    }

    [Test]
    public void AtSea_WarshipsStopTheFlotilla_AndTheArmyAboardSharesItsFate()
    {
        var world = Load();
        var (army, flotilla) = Pair(world);
        Assert.That(GroundArmies.Order(army, Island), Is.Null);
        RunUntil(world, () => Db(army).Aboard);
        int people = Living(army);
        var ahead = LandRoutes.At(Db(flotilla).Route, LandRoutes.LengthKm(Db(flotilla).Route, GroundArmies.RadiusM(GroundArmies.BodyOf(army))) / 2, GroundArmies.RadiusM(GroundArmies.BodyOf(army)));
        var hunters = Put(world, ahead, "Hunters", new() { ["gunboat-squad"] = 2 }, "Blue home", ArmyPosture.Attack);
        RunUntil(world, () => Db(flotilla).BattleId >= 0);
        Assert.That((Db(army).BattleId, Db(army).Aboard), Is.EqualTo((-1, true)), "it does not fight itself");
        Assert.That(GroundArmies.Order(army, Island), Does.Contain("fighting"));
        // Saved in the middle of the battle it comes out the same.
        var loaded = new ArmyTests.World(ArmyTests.Save(world.Game));
        foreach (var its in new[] { world, loaded })
            for (int i = 0; i < 40 && its.Battles.Any(b => !b.Over); i++)
                its.Run(TimeSpan.FromHours(12));
        Assert.That(loaded.Record, Is.EqualTo(world.Record));
        TestContext.Out.WriteLine($"{people} set out; {(army.IsValid ? Living(army) : 0)} are left, the flotilla {(flotilla.IsValid ? "has " + Living(flotilla) + " vessels" : "is lost")}, the hunters {(hunters.IsValid ? Living(hunters) : 0)}");
        Assert.That(army.IsValid, Is.EqualTo(flotilla.IsValid), "it is lost only with the flotilla");
        if (army.IsValid)
        {
            Assert.That(SeaTransports.CargoOf(flotilla), Is.EqualTo(army));
            Assert.That(Km(army, At(world, army), At(world, flotilla)), Is.LessThan(0.001));
            Assert.That(Living(army) == people, Is.EqualTo(Living(flotilla) == 4));
        }
        world.Run(TimeSpan.FromDays(20), 4);
    }

    [Test]
    public void OntoAHeldCoast_TheArmyLandsFighting_AndTheFlotillaDrawsOff()
    {
        var world = Load();
        var (army, flotilla) = Pair(world, ArmyPosture.Attack);
        Assert.That(GroundArmies.Order(army, Island), Is.Null);
        var landing = Db(army).Crossing!.Sea[^1];
        Put(world, landing, "Coast guard", new() { ["rifle-section"] = 1 }, "Blue home");
        RunUntil(world, () => Db(army).BattleId >= 0);
        Assert.That((Db(army).Aboard, Db(flotilla).BattleId, Db(flotilla).ServesId), Is.EqualTo((false, -1, -1)));
        Assert.That(world.Battles.Single().SideNames, Is.EquivalentTo(new[] { "Blue", world.Battles.Single().SideNames.Single(n => n != "Blue") }));
        for (int i = 0; i < 40 && world.Battles.Any(b => !b.Over); i++)
            world.Run(TimeSpan.FromHours(12));
        Assert.That(world.Battles.All(b => b.Over), Is.True);
        Assert.That(army.IsValid, Is.True, "seventy against ten");
        // The road on is by land, to the colony that it assaults there.
        RunUntil(world, () => !army.IsValid || !Db(army).Marching && Db(army).BattleId < 0 && Db(army).AssaultId < 0);
        Assert.That(army.IsValid && Km(army, At(world, army), Island) < 11, Is.True);
    }

    [Test]
    public void AFlotillaThatComesWithTooFewVessels_LeavesTheArmyOnItsShore()
    {
        var world = Load();
        var (army, flotilla) = Pair(world);
        Assert.That(GroundArmies.Order(army, Island), Is.Null);
        var meet = Db(army).Crossing!.Meet;
        // With a squad of two gone its decks hold 80 t, and the tanks weigh 99.
        Db(flotilla).Groups = new() { Db(flotilla).Groups[0] };
        world.Run(TimeSpan.FromDays(30), 10);
        Assert.That((Db(army).Crossing, Db(army).Marching, Db(flotilla).ServesId), Is.EqualTo(((SeaCrossing?)null, false, -1)));
        Assert.That(Km(army, At(world, army), meet), Is.LessThan(1));
    }

    [Test]
    public void AComputerFaction_LeavesAnArmyOnItsWayAcrossAlone()
    {
        var world = Load();
        var blue = world.Faction("Blue home");
        blue.Need<Pulsar4X.Factions.FactionInfoDB>().Stances[world.Colony("Red home").FactionOwnerID] = Pulsar4X.Api.FactionStance.Hostile;
        var flotilla = Put(world, Port with { LatitudeDeg = -12.9, LongitudeDeg = 40.5 }, "Blue flotilla", Ships, "Blue home");
        var army = Put(world, new RoutePoint(-12.5, 37), "Blue army", new() { ["rifle-section"] = 5 }, "Blue home", ArmyPosture.Attack);
        Assert.That(GroundArmies.Order(army, Island), Is.Null);
        for (int i = 0; i < 80 && !(Db(army) is { Crossing: null }); i++)
        {
            NpcGroundCombatAi.RunFaction(world.Game, blue, world.Now);
            world.Run(TimeSpan.FromHours(12));
        }
        Assert.That(Db(army).Crossing, Is.Null, "it got across");
        Assert.That(Km(army, At(world, army), Island), Is.LessThan(1000));
        Assert.That(Db(flotilla).ServesId, Is.EqualTo(-1));
    }

    [Test]
    public void AnArmyAboard_IsPaidAndFedOnce()
    {
        var world = Load();
        var (army, flotilla) = Pair(world);
        int apart = GroundArmyUpkeep.SoldiersIn(Db(army).Groups, world.Game.StartingGameData) + GroundArmyUpkeep.SoldiersIn(Db(flotilla).Groups, world.Game.StartingGameData);
        Assert.That(GroundArmies.Order(army, Island), Is.Null);
        RunUntil(world, () => Db(army).Aboard);
        int all = army.Manager.GetAllEntitiesWithDataBlob<ArmyDB>().Where(a => a.FactionOwnerID == army.FactionOwnerID)
            .Sum(a => GroundArmyUpkeep.SoldiersIn(GroundArmyUpkeep.ActiveGroupsOf(a, Db(a)), world.Game.StartingGameData));
        Assert.That(all, Is.EqualTo(apart));
    }
}
