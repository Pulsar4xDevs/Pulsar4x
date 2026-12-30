using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Colonies;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.GroundCombat;
using Pulsar4X.Names;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Armies that join another one, and new groups for an army at a colony.</summary>
[TestFixture]
[NonParallelizable]
public class ReinforcementTests
{
    /// <summary>The world of <see cref="ArmyTests"/> with the paces, fuel and food of the game data.</summary>
    byte[] _start = Array.Empty<byte>();

    static readonly RoutePoint Near = new(2, 18.5), Far = new(2.6, 19);

    [OneTimeSetUp]
    public void TheWorld() => _start = ArmyTests.NewWorld(marchKmPerDay: null);

    static ArmyDB Db(Entity army) => army.Need<ArmyDB>();

    static Entity Put(ArmyTests.World world, RoutePoint at, string name, ArmyPosture posture, params (string Group, int Count)[] groups)
        => GroundArmies.Place(world.Colony("Red home").FactionOwnerID, world.Colony("Red home").Need<ColonyInfoDB>().PlanetEntity, at, name, groups.ToDictionary(g => g.Group, g => g.Count), posture, world.Colony("Red home").Id);

    static void RunUntil(ArmyTests.World world, Func<bool> done, int days)
    {
        for (int i = 0; i < days * 4 && !done(); i++)
            world.Run(TimeSpan.FromHours(6));
        Assert.That(done(), Is.True, $"within {days} days");
    }

    /// <summary>What a group has, without its number.</summary>
    static string What(GroupState g) => JsonConvert.SerializeObject(new { g.GroupDesignId, g.Members, Ammo = g.Ammo.OrderBy(a => a.Key, StringComparer.Ordinal), g.Morale, g.HungryDays });

    static (EngineGameServer Server, PlayerSession Session) Client(ArmyTests.World world)
    {
        var server = new EngineGameServer(world.Game);
        return (server, server.Connect(new ConnectRequest { PlayerName = "Tester", FactionId = world.Colony("Red home").FactionOwnerID }).Session!);
    }

    [Test]
    public void AtOnePlace_TheyJoinAtOnce_AndEachGroupKeepsWhatItHas()
    {
        var world = new ArmyTests.World(_start);
        var first = Put(world, Near, "First", ArmyPosture.Attack, ("tank-squad", 1), ("rifle-section", 2));
        var second = Put(world, Near, "Second", ArmyPosture.Defend, ("tank-squad", 1), ("rifle-section", 1), ("supply-column", 1));
        // A hurt soldier and a dead one, half the fuel, few rounds and supplies, and hunger.
        Db(second).Groups = Db(second).Groups.Select(g => g with
        {
            Members = g.GroupDesignId != "rifle-section" ? g.Members : g.Members.SelectMany(m => new[] { m with { Count = m.Count - 2 }, m with { Condition = GroundCondition.MobilityOut, Count = 1 }, m with { Condition = GroundCondition.Out, Count = 1 } }).Where(m => m.Count > 0).ToList(),
            Ammo = g.Ammo.ToDictionary(a => a.Key, a => a.Value / 2), Morale = 61, HungryDays = 1.5,
        }).ToList();
        Db(first).Groups = Db(first).Groups.Select((g, i) => g with { Formation = i == 0 ? null : "2.1" }).ToList();
        Db(second).Groups = Db(second).Groups.Select((g, i) => g with { Formation = i == 0 ? null : i == 1 ? "1" : "1.3" }).ToList();
        var had = Db(first).Groups.Concat(Db(second).Groups).Select(What).ToList();
        int id = second.Id;

        Assert.That(Reinforcements.Order(second, first), Is.Null);
        Assert.That((second.IsValid, first.Need<NameDB>().DefaultName, Db(first).Posture, Db(first).ReinforcesId), Is.EqualTo((false, "First", ArmyPosture.Attack, -1)));
        Assert.That(Db(first).Groups.Select(What), Is.EqualTo(had));
        Assert.That(Db(first).Groups.Select(g => g.Id), Is.EqualTo(Enumerable.Range(1, 6)), "no number twice");
        Assert.That(Db(first).Groups.Select(g => g.Formation), Is.EqualTo(new[] { null, "2.1", "2.1", null, "3", "3.3" }), "and their formations stay apart");
        world.Run(TimeSpan.FromDays(1));
        Assert.That(first.Manager.GetAllEntitiesWithDataBlob<ArmyDB>().Any(a => a.Id == id), Is.False);
    }

    [Test]
    public void ItMarchesThere_GoesAfterTheOtherWhenThatMoves_AlsoAfterALoad_AndPaysItsFuel()
    {
        var world = new ArmyTests.World(_start);
        var target = Put(world, Near, "Target", ArmyPosture.Defend, ("rifle-section", 1));
        var tanks = Put(world, Far, "Tanks", ArmyPosture.Attack, ("tank-squad", 1));
        int full = Db(tanks).Groups[0].Ammo[ClashRunner.Fuel];
        Assert.That(Reinforcements.Order(tanks, target), Is.Null);
        Assert.That((Db(tanks).ReinforcesId, Db(tanks).Marching, Db(tanks).Posture), Is.EqualTo((target.Id, true, ArmyPosture.Attack)));
        // It walks off to the south, and is not there any more when the tanks come.
        var south = new RoutePoint(1.2, 18.5);
        Assert.That(GroundArmies.March(target, south), Is.True);

        world.Run(TimeSpan.FromHours(3));
        var loaded = new ArmyTests.World(ArmyTests.Save(world.Game));
        foreach (var w in new[] { world, loaded })
        {
            var its = w.Army("Target");
            RunUntil(w, () => Db(its).Groups.Count == 2, 6);
            Assert.That((Db(its).Posture, Db(its).Route[^1]), Is.EqualTo((ArmyPosture.Defend, south)), "it goes on with its own orders");
            Assert.That(Db(its).Groups.Select(g => g.Id), Is.EqualTo(new[] { 1, 2 }));
            var squad = Db(its).Groups.Single(g => g.GroupDesignId == "tank-squad");
            Assert.That(squad.Ammo[ClashRunner.Fuel], Is.InRange(1, full - 50), "fuel for the way");
            Assert.That(w.Colony("Red home").Manager.GetAllEntitiesWithDataBlob<ArmyDB>().Count(), Is.EqualTo(1));
            RunUntil(w, () => !Db(its).Marching, 8);
            Assert.That(Db(its).Route[^1], Is.EqualTo(south));
        }
    }

    [Test]
    public void WhenTheOtherIsGone_OrAnotherOrderIsGiven_ItIsCalledOff()
    {
        var world = new ArmyTests.World(_start);
        var target = Put(world, Near, "Target", ArmyPosture.Defend, ("rifle-section", 1));
        var army = Put(world, Far, "Army", ArmyPosture.Defend, ("rifle-section", 1));
        Assert.That(Reinforcements.Order(army, target), Is.Null);
        GroundArmies.SetPosture(army, ArmyPosture.Attack);
        Assert.That((Db(army).ReinforcesId, Db(army).Marching, Db(army).Posture), Is.EqualTo((-1, false, ArmyPosture.Attack)));

        Assert.That(Reinforcements.Order(army, target), Is.Null);
        Assert.That(GroundArmies.March(army, new RoutePoint(-19, 46.5)), Is.False, "Madagascar");
        Assert.That(Db(army).ReinforcesId, Is.EqualTo(target.Id), "an order that is refused changes nothing");
        Assert.That(GroundArmies.March(army, ArmyTests.RedSite), Is.True);
        Assert.That((Db(army).ReinforcesId, Db(army).Route[^1]), Is.EqualTo((-1, ArmyTests.RedSite)));

        Assert.That(Reinforcements.Order(army, target), Is.Null);
        Assert.That(GroundArmies.Disband(target), Is.True);
        world.Run(TimeSpan.FromDays(1.1));
        Assert.That((Db(army).ReinforcesId, Db(army).Marching, Db(army).Groups.Count), Is.EqualTo((-1, false, 1)));
    }

    [Test]
    public void WhatCannotJoin_IsRefusedWithAReason()
    {
        var world = new ArmyTests.World(_start);
        var target = Put(world, Near, "Target", ArmyPosture.Defend, ("rifle-section", 40));
        var army = Put(world, Far, "Army", ArmyPosture.Defend, ("rifle-section", 1));
        var large = Put(world, Far, "Large", ArmyPosture.Defend, ("rifle-section", 21));
        var musters = GroundArmies.Raise(world.Colony("Red home"), "Musters", new Dictionary<string, int> { ["rifle-section"] = 1 }, ArmyPosture.Defend, TimeSpan.FromDays(3));
        var enemy = world.Raise("Blue home", "Blue", ArmyPosture.Defend);
        var island = Put(world, new RoutePoint(-19, 46.5), "Island", ArmyPosture.Defend, ("rifle-section", 1));
        Assert.That(Reinforcements.Order(army, army), Does.Contain("another army"));
        Assert.That(Reinforcements.Order(army, enemy), Does.Contain("own faction"));
        Assert.That(Reinforcements.Order(large, target), Does.Contain("at most 60").And.Contain("61"));
        Assert.That(Reinforcements.Order(army, musters), Does.Contain("still mustering"));
        Assert.That(Reinforcements.Order(musters, army), Does.Contain("still mustering"));
        Assert.That(Reinforcements.Order(army, island), Does.Contain("No way over land"));
        Assert.That(Db(army).ReinforcesId, Is.EqualTo(-1));
        Assert.That(Reinforcements.Order(army, target), Is.Null);
        Assert.That(Reinforcements.Order(target, army), Does.Contain("on its way to join another"), "they do not go after each other");

        // It has filled up meanwhile: whoever comes stays an army of its own.
        Db(target).Groups = Db(target).Groups.Concat(Db(large).Groups).Take(60).ToList();
        RunUntil(world, () => Db(army).ReinforcesId < 0, 6);
        Assert.That((army.IsValid, Db(army).Marching, Db(target).Groups.Count), Is.EqualTo((true, false, 60)));
    }

    [Test]
    public void OneThatIsInABattle_IsHelpedThere_AndJoinedAfterwards()
    {
        var world = new ArmyTests.World(_start);
        var target = Put(world, Near, "Target", ArmyPosture.Defend, ("tank-squad", 8), ("rifle-section", 6), ("supply-column", 1));
        var army = Put(world, Far, "Army", ArmyPosture.Defend, ("tank-squad", 4));
        Assert.That(Reinforcements.Order(army, target), Is.Null);
        GroundArmies.Place(world.Colony("Blue home").FactionOwnerID, GroundArmies.BodyOf(army), Near, "Blue", new Dictionary<string, int> { ["rifle-section"] = 6 }, ArmyPosture.Attack);
        world.Run(TimeSpan.FromMinutes(5));
        Assert.That(Db(target).BattleId, Is.GreaterThanOrEqualTo(0));
        Assert.That(Reinforcements.Refusal(army, target), Does.Contain("in a battle"));
        RunUntil(world, () => !army.IsValid, 20);
        Assert.That(world.Battles.All(b => b.Over), Is.True);
        Assert.That((target.IsValid, Db(target).BattleId, Db(target).ReinforcesId), Is.EqualTo((true, -1, -1)));
        Assert.That(Db(target).Groups.Select(g => g.Id), Is.EqualTo(Enumerable.Range(1, Db(target).Groups.Count)));
    }

    [Test]
    public void NewGroupsForAnArmyAtAColony_CostTheSame_AndJoinItWhenTheyAreReady()
    {
        var world = new ArmyTests.World(_start);
        var home = world.Colony("Red home");
        var army = Put(world, ArmyTests.RedSite, "Guard", ArmyPosture.Defend, ("rifle-section", 1));
        var away = Put(world, Far, "Away", ArmyPosture.Defend, ("rifle-section", 1));
        var (made, session) = Client(world);
        using var server = made;
        var before = server.GetGroundForces(session);
        Assert.That((before.Armies.Single(a => a.Id == army.Id).TakesGroupsAtId, before.Armies.Single(a => a.Id == away.Id).TakesGroupsAtId), Is.EqualTo((home.Id, -1)));
        var groups = new Dictionary<string, int> { ["rifle-section"] = 2, ["tank-squad"] = 1 };
        CommandResult Raise(int forArmy, Dictionary<string, int> what) => server.SubmitCommand(session, new RaiseArmyCommand(home.Id, "", what, GroundPosture.Attack) { ForArmyId = forArmy });
        double steel = ArmyRaising.StockKg(home, "armour-steel");
        int trained = GroundTraining.TrainedSoldiers(home);
        Assert.That(Raise(away.Id, groups).RejectionReason, Does.Contain("does not stand at"));
        Assert.That(Raise(army.Id, new() { ["rifle-section"] = 60 }).RejectionReason, Does.Contain("at most 60"));
        Assert.That((ArmyRaising.StockKg(home, "armour-steel"), GroundTraining.TrainedSoldiers(home)), Is.EqualTo((steel, trained)), "nothing was taken");

        var raised = Raise(army.Id, groups);
        Assert.That(raised.Accepted, Is.True, raised.RejectionReason);
        var cost = ArmyRaising.CostOf(groups, world.Game.StartingGameData);
        Assert.That(steel - ArmyRaising.StockKg(home, "armour-steel"), Is.EqualTo(cost.Goods["armour-steel"]).Within(1));
        Assert.That(GroundTraining.TrainedSoldiers(home), Is.EqualTo(trained - cost.People));
        var musters = server.GetGroundForces(session).Armies.Single(a => a.Id.ToString() == raised.CommandId);
        Assert.That(musters.ReinforcesId, Is.EqualTo(army.Id));
        Assert.That(musters.Doing, Does.StartWith("musters at Red home").And.EndWith("and then joins Guard"));
        Assert.That((musters.ReadyAt!.Value - world.Now).TotalDays, Is.EqualTo(before.Raising.Days(cost.KitKg)).Within(0.1));

        world.Run(musters.ReadyAt.Value.AddHours(-1) - world.Now);
        Assert.That(Db(army).Groups, Has.Count.EqualTo(1));
        world.Run(TimeSpan.FromHours(2));
        Assert.That((Db(army).Groups.Count, Db(army).Posture, server.GetGroundForces(session).Armies.Count), Is.EqualTo((4, ArmyPosture.Defend, 2)));

        world.Game.Settings.FreeArmies = true;
        Assert.That(Raise(army.Id, groups).CommandId, Is.EqualTo(army.Id.ToString()), "free ones join at once");
        Assert.That(Db(army).Groups.Select(g => g.Id), Is.EqualTo(Enumerable.Range(1, 7)));
        // As the client gives the order, and what it is told.
        Assert.That(server.SubmitCommand(session, new ReinforceArmyCommand(away.Id, army.Id)).Accepted, Is.True);
        Assert.That(server.GetGroundForces(session).Armies.Single(a => a.Id == away.Id).Doing, Does.StartWith("marches to join Guard, there on "));
    }

    [Test]
    public void AnArmyOfAnOldSave_JoinsNobody()
    {
        var old = JObject.FromObject(new ArmyDB { ReinforcesId = 7 });
        Assert.That(old.Remove(nameof(ArmyDB.ReinforcesId)), Is.True);
        Assert.That(JsonConvert.DeserializeObject<ArmyDB>(old.ToString())!.ReinforcesId, Is.EqualTo(-1));
    }

    /// <summary>Its pictures go to the folder in the parameter ReinforcePictures.</summary>
    [Test]
    public void TheCardAndTheForm_AreDrawn()
    {
        var world = new ArmyTests.World(_start);
        var guard = Put(world, ArmyTests.RedSite, "Guard", ArmyPosture.Defend, ("rifle-section", 4), ("tank-squad", 1));
        var column = Put(world, Far, "Relief column", ArmyPosture.Defend, ("tank-squad", 2));
        Put(world, Near, "Patrol", ArmyPosture.Defend, ("rifle-section", 2));
        Assert.That(Reinforcements.Order(column, guard), Is.Null);
        using var screen = new HeadlessClient(world.Game, guard.FactionOwnerID, 1500, 1100);
        FunctionBar.GetInstance().SetActive();
        var window = GroundForcesWindow.GetInstance();
        ((HashSet<int>)typeof(GroundForcesWindow).GetField("_reinforcing", HeadlessClient.Any)!.GetValue(window)!).Add(guard.Id);
        void Look(GroundForcesWindow.View view, string picture)
        {
            GroundForcesSource.Refresh();
            window.Open(view);
            screen.Frame(4);
            if (TestContext.Parameters["ReinforcePictures"] is { } folder)
                screen.Save(Path.Combine(folder, picture + ".png"));
        }
        Look(GroundForcesWindow.View.Overview, "army-cards");
        Assert.That((Dictionary<int, int>)typeof(GroundForcesWindow).GetField("_others", HeadlessClient.Any)!.GetValue(window)!, Is.EquivalentTo(new Dictionary<int, int> { [column.Id] = guard.Id }), "the one under way has its army, and none is picked for the other");
        typeof(GroundForcesWindow).GetField("_forArmy", HeadlessClient.Any)!.SetValue(window, guard.Id);
        Look(GroundForcesWindow.View.Raise, "raise-for-army");
        Assert.That(typeof(GroundForcesWindow).GetField("_forArmy", HeadlessClient.Any)!.GetValue(window), Is.EqualTo(guard.Id), "it can be picked at its colony");
    }
}
