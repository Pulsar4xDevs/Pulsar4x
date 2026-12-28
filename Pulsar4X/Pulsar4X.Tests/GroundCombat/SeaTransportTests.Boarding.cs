using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Going aboard and ashore takes hours: how many, what breaks it off, and what is left then. And a beaten flotilla that goes home with its army.</summary>
public partial class SeaTransportTests
{
    static bool Boards(Entity army) => Db(army).Crossing is { Aboard: false, Done: not null };
    static bool Lands(Entity army) => Db(army).Crossing is { Aboard: true, Done: not null };

    /// <summary>The world with the army on its way to the island, and as far as it is wanted.</summary>
    (ArmyTests.World World, Entity Army, Entity Flotilla) Underway(Func<Entity, bool> there, Dictionary<string, int>? ships = null)
    {
        var world = Load();
        var army = Put(world, Inland, "Expedition", Company);
        var flotilla = Put(world, Port, "Flotilla", ships ?? Ships);
        Assert.That(GroundArmies.Order(army, Island), Is.Null);
        RunUntil(world, () => there(army));
        return (world, army, flotilla);
    }

    static void FightOut(ArmyTests.World world)
    {
        for (int i = 0; i < 60 && world.Battles.Any(b => !b.Over); i++)
            world.Run(TimeSpan.FromHours(12));
        Assert.That(world.Battles.All(b => b.Over), Is.True);
    }

    [Test]
    public void HowLongItTakes_GoesByTheLoadAndTheVessels()
    {
        var rules = GroundArmies.RulesOf(Load().Game);
        double Hours(int seats, double tonnes, int vessels) => SeaTransports.BoardingTime(new SeaLift(seats, tonnes * 1000), vessels, rules).TotalHours;
        Assert.Multiple(() =>
        {
            Assert.That(Hours(30, 0, 4), Is.EqualTo(2.5), "three sections on a Transport flotilla");
            Assert.That(Hours(60, 96, 4), Is.EqualTo(9), "with a tank squad");
            Assert.That(Hours(120, 160, 4), Is.EqualTo(14), "a full Transport flotilla");
            Assert.That(Hours(120, 160, 8), Is.EqualTo(8), "twice the vessels take half as long, but for the first hours");
            Assert.That(Hours(500, 1000, 2), Is.EqualTo(24), "never longer than a day");
            Assert.That(SeaTransports.BoardingTime(new SeaLift(500, 1e6), 2, new GroundBattleRulesBlueprint()), Is.EqualTo(TimeSpan.Zero), "data without these numbers");
        });
    }

    [Test]
    public void GoingAboard_AndAshore_TakeTheirTime()
    {
        var world = Load();
        var (army, flotilla) = Pair(world);
        Assert.That(GroundArmies.Order(army, Island), Is.Null);
        var (data, rules, radius) = (world.Game.StartingGameData, GroundArmies.RulesOf(world.Game), GroundArmies.RadiusM(GroundArmies.BodyOf(army)));
        var takes = SeaTransports.BoardingTime(SeaTransports.NeedsOf(Db(army).Groups, data), 4, rules);
        Assert.That(takes.TotalHours, Is.InRange(8, 11));
        TestContext.Out.WriteLine($"it takes {takes}");

        var met = new[] { army, flotilla }.Max(e => Db(e).ArrivesAt(rules, radius));
        world.Run(met.AddMinutes(1) - world.Now);
        Assert.That(Db(army).Crossing!.Done, Is.EqualTo(met + takes).Within(TimeSpan.FromSeconds(2)));
        Assert.That((Db(army).Aboard, SeaTransports.CargoOf(flotilla), Db(flotilla).Marching), Is.EqualTo((false, (Entity?)null, false)));
        var free = GroundArmies.FreeArmies(GroundArmies.BodyOf(army)).Select(a => a.Entity).ToList();
        Assert.That(free, Does.Contain(army).And.Contain(flotilla), "both can be attacked meanwhile");
        world.Run(Db(army).Crossing!.Done!.Value.AddMinutes(-1) - world.Now);
        Assert.That(Db(army).Aboard, Is.False);
        world.Run(TimeSpan.FromMinutes(2));
        Assert.That((Db(army).Aboard, Db(army).Crossing!.Done, Db(flotilla).Marching), Is.EqualTo((true, (DateTime?)null, true)));

        var lands = Db(flotilla).ArrivesAt(rules, radius);
        world.Run(lands.AddMinutes(1) - world.Now);
        Assert.That(Db(army).Crossing!.Done, Is.EqualTo(lands + takes).Within(TimeSpan.FromSeconds(2)));
        Assert.That((Db(army).Aboard, SeaTransports.CargoOf(flotilla)), Is.EqualTo((true, army)));
        world.Run(Db(army).Crossing!.Done!.Value.AddMinutes(-1) - world.Now);
        Assert.That(Db(army).Aboard, Is.True);
        world.Run(TimeSpan.FromMinutes(2));
        Assert.That((Db(army).Crossing, Db(army).Marching, Db(flotilla).ServesId), Is.EqualTo(((SeaCrossing?)null, true, -1)));
    }

    [Test]
    public void AttackedWhileItGoesAboard_ItIsOnTheShore_AndBeginsAgain()
    {
        var (world, army, flotilla) = Underway(Boards);
        var meet = Db(army).Crossing!.Meet;
        Put(world, meet, "Raiders", new() { ["rifle-section"] = 1 }, "Blue home", ArmyPosture.Attack);
        world.Run(TimeSpan.FromMinutes(5));
        Assert.That(world.Battles.Single().Over, Is.False);
        Assert.That((Db(army).BattleId >= 0, Db(army).Aboard, Db(army).Crossing!.Done, Db(flotilla).ServesId), Is.EqualTo((true, false, (DateTime?)null, army.Id)));
        FightOut(world);
        Assert.That(army.IsValid && flotilla.IsValid, Is.True, "ten against all of them");
        RunUntil(world, () => Db(army).Aboard);
        RunUntil(world, () => Db(army) is { Crossing: null, Marching: false });
        Assert.That(Km(army, At(world, army), Island), Is.LessThan(1));
    }

    [Test]
    public void AttackedAtSeaWhileItGoesAshore_ItStaysAboard_AndBeginsAgain()
    {
        var (world, army, flotilla) = Underway(Lands, new() { ["landing-ship-squad"] = 2, ["gunboat-squad"] = 2 });
        var patrol = Put(world, Db(army).Crossing!.Sea[^1], "Patrol", new() { ["patrol-boat-squad"] = 1 }, "Blue home", ArmyPosture.Attack);
        world.Run(TimeSpan.FromMinutes(5));
        Assert.That((Db(flotilla).BattleId >= 0, Db(army).BattleId, Db(army).Aboard, Db(army).Crossing!.Done), Is.EqualTo((true, -1, true, (DateTime?)null)));
        Assert.That(SeaTransports.Disembark(army), Does.Contain("fighting"));
        // It gives way, so that the flotilla has the field.
        GroundArmies.SetPosture(patrol, ArmyPosture.Withdraw);
        FightOut(world);
        Assert.That(army.IsValid && flotilla.IsValid, Is.True);
        RunUntil(world, () => Db(army) is { Crossing: null, Marching: false });
        Assert.That(Km(army, At(world, army), Island), Is.LessThan(1));
        Assert.That(Db(flotilla).ServesId, Is.EqualTo(-1));
    }

    [Test]
    public void AttackedFromTheLandWhileItGoesAshore_ItFightsFromItsCraft_TogetherWithTheFlotilla()
    {
        var (world, army, flotilla) = Underway(Lands);
        int people = Living(army);
        Put(world, Db(army).Crossing!.Sea[^1], "Coast guard", new() { ["rifle-section"] = 1 }, "Blue home", ArmyPosture.Attack);
        world.Run(TimeSpan.FromMinutes(5));
        var battle = world.Battles.Single();
        Assert.That((Db(army).BattleId, Db(army).Aboard, Db(army).Crossing!.Done, Db(flotilla).ServesId), Is.EqualTo((Db(flotilla).BattleId, true, (DateTime?)null, army.Id)));
        Assert.That((Db(army).BattleId >= 0, battle.Landing?.Side), Is.EqualTo((true, (int?)In(battle, "Flotilla").Side)));
        Assert.That(In(battle, "Expedition").CarriedBy, Is.EqualTo(In(battle, "Flotilla").Number));
        Assert.That(In(battle, "Expedition").Groups.Sum(g => g.Members.Sum(m => m.Count)), Is.EqualTo(people), "all of it, once");
    }

    [Test]
    public void CalledOffWhileItGoesAboard_BothAreFree_WhoeverCallsItOff()
    {
        var (world, army, flotilla) = Underway(Boards);
        var start = ArmyTests.Save(world.Game);
        int people = Living(army);
        void Free(ArmyTests.World its, string name)
        {
            Assert.That((Db(its.Army(name)).Crossing, Db(its.Army(name)).ServesId), Is.EqualTo(((SeaCrossing?)null, -1)), name);
            its.Run(TimeSpan.FromDays(2), 2);
            Assert.That((Db(its.Army(name)).Crossing, Db(its.Army(name)).ServesId), Is.EqualTo(((SeaCrossing?)null, -1)), name + " later");
        }

        Assert.That(SeaTransports.Refusal(army, flotilla), Does.Contain("going aboard already"));
        Assert.That(SeaTransports.Disembark(army), Is.Null);
        Free(world, "Expedition");
        Free(world, "Flotilla");
        Assert.That((Living(army), Grid(world).IsLand(At(world, army))), Is.EqualTo((people, true)));

        world = new(start);
        Assert.That(GroundArmies.Order(world.Army("Expedition"), Inland), Is.Null, "another order for the army");
        Free(world, "Flotilla");
        Free(world, "Expedition");

        world = new(start);
        Assert.That(GroundArmies.Order(world.Army("Flotilla"), AtSea), Is.Null, "another order for the flotilla");
        Free(world, "Expedition");
        Free(world, "Flotilla");

        world = new(start);
        Assert.That(GroundArmies.Disband(world.Army("Flotilla")), Is.True);
        Free(world, "Expedition");

        world = new(start);
        Assert.That(GroundArmies.Disband(world.Army("Expedition")), Is.True);
        Free(world, "Flotilla");

        world = new(start);
        var done = Db(world.Army("Expedition")).Crossing!.Done;
        Assert.That(GroundArmies.Order(world.Army("Expedition"), Island with { LatitudeDeg = -18.5 }), Is.Null);
        Assert.That(Db(world.Army("Expedition")).Crossing!.Done, Is.EqualTo(done), "another goal over there does not begin it afresh");
    }

    [Test]
    public void CalledOffWhileItGoesAshore_ItIsStillAboard()
    {
        var (world, army, flotilla) = Underway(Lands);
        int people = Living(army);
        Assert.That(SeaTransports.Disembark(army), Does.Contain("going ashore already"));
        Assert.That(GroundArmies.Disband(army) || GroundArmies.Disband(flotilla), Is.False);
        var done = Db(army).Crossing!.Done;
        Assert.That(GroundArmies.Order(army, Island), Is.Null);
        Assert.That(Db(army).Crossing!.Done, Is.EqualTo(done), "the same goal goes on");

        Assert.That(GroundArmies.Order(flotilla, AtSea), Is.Null);
        Assert.That((Db(army).Aboard, Db(army).Crossing!.Done, Db(army).Crossing!.Sea.Count, Db(flotilla).Marching), Is.EqualTo((true, (DateTime?)null, 0, true)));
        world.Run(TimeSpan.FromDays(3), 3);
        Assert.That((Db(army).Aboard, Living(army), SeaTransports.CargoOf(flotilla)), Is.EqualTo((true, people, army)));
        Assert.That(GroundArmies.Order(army, Inland), Is.Null);
        RunUntil(world, () => Db(army) is { Crossing: null, Marching: false });
        Assert.That((Living(army), Km(army, At(world, army), Inland) < 1), Is.EqualTo((people, true)));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void SavedWhileItGoesAboardOrAshore_ItGoesOnTheSame(bool aboard)
    {
        static string State(ArmyTests.World world)
            => JsonConvert.SerializeObject(new[] { "Expedition", "Flotilla" }.Select(n => Db(world.Army(n))).Select(a => new { a.Route, a.RouteStarted, a.Groups, a.Crossing, a.ServesId, a.Posture, a.NextEvent }));
        var (world, army, _) = Underway(aboard ? Boards : Lands);
        world.Run(TimeSpan.FromHours(1));
        Assert.That(aboard ? Boards(army) : Lands(army), Is.True);
        var loaded = new ArmyTests.World(ArmyTests.Save(world.Game));
        Assert.That(State(loaded), Is.EqualTo(State(world)));
        foreach (int hours in new[] { 12, 240 })
        {
            world.Run(TimeSpan.FromHours(hours));
            loaded.Run(TimeSpan.FromHours(hours));
            Assert.That(State(loaded), Is.EqualTo(State(world)), $"after {hours} hours more");
        }
        Assert.That((Db(army).Crossing, Km(army, At(world, army), Island) < 1), Is.EqualTo(((SeaCrossing?)null, true)));
    }

    /// <summary>To a port, or to the shore where the flotilla of an inland colony was launched.</summary>
    [TestCase(true)]
    [TestCase(false)]
    public void ABeatenFlotilla_GoesHome_WithItsArmyAboard(bool port)
    {
        var world = Load();
        if (!port)
            ColonySites.Place(world.Colony("Red home"), 20, 1.4);
        var (army, flotilla) = Pair(world);
        Assert.That(GroundArmies.Order(army, Island), Is.Null);
        RunUntil(world, () => Db(army).Aboard);
        world.Run(TimeSpan.FromHours(6));
        Put(world, At(world, flotilla), "Hunters", new() { ["patrol-boat-squad"] = 1 }, "Blue home");
        RunUntil(world, () => Db(flotilla).BattleId >= 0, 1);
        GroundArmies.SetPosture(flotilla, ArmyPosture.Withdraw);
        for (int i = 0; i < 60 && flotilla.IsValid && Db(flotilla).BattleId >= 0; i++)
            world.Run(TimeSpan.FromHours(3));
        Assert.That(flotilla.IsValid && army.IsValid, Is.True);
        int people = Living(army);
        Assert.That((Db(flotilla).Posture, Db(flotilla).Marching), Is.EqualTo((ArmyPosture.Withdraw, true)));
        Assert.That((SeaTransports.CargoOf(flotilla), Db(army).Crossing!.Sea.Count, Db(army).BattleId), Is.EqualTo((army, 0, -1)), "its goal is forgotten, but it is aboard");
        var home = Db(flotilla).Route[^1];
        var loaded = new ArmyTests.World(ArmyTests.Save(world.Game));
        foreach (var its in new[] { world, loaded })
        {
            RunUntil(its, () => !Db(its.Army("Flotilla")).Marching, 90);
            var cargo = its.Army("Expedition");
            Assert.That((Db(cargo).Aboard, Living(cargo), Db(its.Army("Flotilla")).Posture), Is.EqualTo((true, people, ArmyPosture.Defend)));
            Assert.That((At(its, cargo), At(its, its.Army("Flotilla"))), Is.EqualTo((home, home)));
            Assert.That(Grid(its).IsLand(home), Is.True);
            Assert.That(SeaTransports.Disembark(cargo), Is.Null);
            RunUntil(its, () => Db(cargo).Crossing == null);
            Assert.That((Living(cargo), Db(its.Army("Flotilla")).ServesId), Is.EqualTo((people, -1)));
        }
        if (port)
            Assert.That(home, Is.EqualTo(Port));
    }
}
