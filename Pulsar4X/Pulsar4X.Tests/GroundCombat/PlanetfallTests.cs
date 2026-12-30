using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Client;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.GroundCombat;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Armies that go aboard a ship, land and drop, in the Ground Combat Test start with its hostile camp on Earth.</summary>
[TestFixture]
[NonParallelizable]
public class PlanetfallTests
{
    Game _game = null!;
    Entity _faction = null!, _ship = null!, _home = null!, _camp = null!, _earth = null!;

    byte[] _start = null!;
    int _factionId;

    /// <summary>The start is made once. Every test loads it, which is faster.</summary>
    [OneTimeSetUp]
    public void Make()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.GroundCombatTest", NewGameRequests.DefaultMasterSeed);
        using var bytes = new MemoryStream();
        Game.Save(created.Game, bytes);
        (_start, _factionId) = (bytes.ToArray(), created.Faction.Id);
    }

    [SetUp]
    public void Start() => Use(Game.Load(new MemoryStream(_start)), _factionId);

    void Use(Game game, int factionId)
    {
        (_game, _faction) = (game, game.Factions[factionId]);
        _game.Settings.EnforceSingleThread = true;
        _ship = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipTroopsDB>()).First(s => s.FactionOwnerID == factionId);
        _earth = _ship.Blob<PositionDB>().Parent!;
        Entity HomeOf(string army) => _earth.Manager.TryGetEntityById(Army(army)!.Blob<ArmyDB>().HomeColonyId, out var colony) ? colony : throw new InvalidOperationException(army);
        (_home, _camp) = (HomeOf(GroundCombatTestStart.PlayerRelief), HomeOf(GroundCombatTestStart.EnemyRelief));
    }

    GroundPlanetfallRulesBlueprint Rules => _game.GroundCombat.Rules.Planetfall!;

    static void Run(Game game, double minutes)
    {
        game.TimePulse.TimeStep(game.TimePulse.GameGlobalDateTime + TimeSpan.FromMinutes(minutes) + TimeSpan.FromSeconds(1));
        Assert.That(game.TimePulse.LastFault, Is.Null, game.TimePulse.LastFault?.ExceptionText ?? "");
    }

    static Game Loaded(Game game)
    {
        using var bytes = new MemoryStream();
        Game.Save(game, bytes);
        return Game.Load(new MemoryStream(bytes.ToArray()));
    }

    Entity? Army(string name) => _earth.Manager.GetAllEntitiesWithDataBlob<ArmyDB>().SingleOrDefault(a => a.IsValid && a.Blob<NameDB>().DefaultName == name);
    PlanetfallDB? Flight() => _earth.Manager.GetAllEntitiesWithDataBlob<PlanetfallDB>().Where(f => f.IsValid).Select(f => f.Blob<PlanetfallDB>()).SingleOrDefault();
    RoutePoint At(Entity colony) => GroundArmies.SiteOf(colony)!.Value;
    static int People(IEnumerable<GroupState> groups) => groups.Sum(g => g.Members.Sum(m => m.Count));
    double KmFrom(Entity army, RoutePoint place) => LandRoutes.DistanceKm(army.Blob<ArmyDB>().Route[0], place, GroundArmies.RadiusM(_earth));

    /// <summary>A place on land with nobody near it: some way along the road between the colonies, near the player's end.</summary>
    RoutePoint OpenGround()
    {
        var road = LandRoutes.Find(BodySurfaces.SurfaceFor(_earth), At(_home), At(_camp), _game.GroundCombat.Rules)!;
        return LandRoutes.At(road, 60, GroundArmies.RadiusM(_earth));
    }

    [Test]
    public void AnArmy_GoesAboard_AndLands_AsItWas_ThroughSaves()
    {
        _ship.Blob<ShipTroopsDB>().Groups.Clear();
        var guard = Army(GroundCombatTestStart.PlayerGuard)!;
        // Somebody of it was lost before: it lands as few as it went up.
        var its = guard.Blob<ArmyDB>();
        its.Groups[0] = its.Groups[0] with { Members = new[] { new GroupMembers("rifle-soldier", GroundCondition.NoEffect, 7), new GroupMembers("rifle-soldier", GroundCondition.Out, 3) } };
        var before = its.Groups.Select(g => (g.GroupDesignId, Members: string.Join(",", g.Members))).ToList();
        double needs = Planetfall.BerthKg(_game, its.Groups);
        Assert.That(EmbarkArmyOrder.Give(_game, _faction.Id, _ship, guard.Id), Is.Null);
        Assert.That(Army(GroundCombatTestStart.PlayerGuard), Is.Null, "it has left the ground");
        Assert.That(Planetfall.TakenKg(_ship), Is.EqualTo(needs), "its berths are taken while it is on its way");
        Assert.That(_ship.Blob<ShipTroopsDB>().Groups, Is.Empty);

        Run(_game, Rules.EmbarkMinutes / 2);
        Use(Loaded(_game), _faction.Id);
        Assert.That(Flight()!.Kind, Is.EqualTo(PlanetfallKind.Embark));
        Run(_game, Rules.EmbarkMinutes / 2);
        Assert.That(Flight(), Is.Null);
        var troops = _ship.Blob<ShipTroopsDB>();
        Assert.That(troops.ArmyName, Is.EqualTo(GroundCombatTestStart.PlayerGuard));
        Assert.That(troops.Groups.Select(g => (g.GroupDesignId, string.Join(",", g.Members))), Is.EqualTo(before));

        var place = OpenGround();
        Assert.That(LandTroopsOrder.Give(_game, _faction.Id, _ship, place), Is.Null);
        Assert.That(LandTroopsOrder.Give(_game, _faction.Id, _ship, place), Is.EqualTo("The ship has no troops aboard."));
        Run(_game, Rules.LanderMinutes / 2);
        Assert.That(Army(GroundCombatTestStart.PlayerGuard), Is.Null, "it is still coming down");
        var other = Loaded(_game);
        var here = _game;
        Run(_game, Rules.LanderMinutes / 2);
        var army = Army(GroundCombatTestStart.PlayerGuard)!;
        var landed = army.Blob<ArmyDB>();
        Assert.That(landed.Groups.Select(g => (g.GroupDesignId, string.Join(",", g.Members))), Is.EqualTo(before), "landers lose nobody");
        Assert.That((landed.Posture, landed.HomeColonyId, landed.BattleId), Is.EqualTo((ArmyPosture.Defend, _home.Id, -1)));
        Assert.That(KmFrom(army, place), Is.InRange(0, 5 * Rules.LanderScatterKm));
        string told = JsonConvert.SerializeObject((landed.Groups, landed.Route));
        Use(other, _faction.Id);
        Run(_game, Rules.LanderMinutes / 2);
        landed = Army(GroundCombatTestStart.PlayerGuard)!.Blob<ArmyDB>();
        Assert.That(JsonConvert.SerializeObject((landed.Groups, landed.Route)), Is.EqualTo(told), "a loaded game lands them the same");
        Assert.That(GroundArmies.March(Army(GroundCombatTestStart.PlayerGuard)!, At(_home)), Is.True, "it is an army like any other");
        Assert.That(here, Is.Not.SameAs(_game));
    }

    [Test]
    public void Orders_AreRefusedWithAReason()
    {
        var guard = Army(GroundCombatTestStart.PlayerGuard)!;
        var place = OpenGround();
        string? Embark(Entity army) => EmbarkArmyOrder.Give(_game, _faction.Id, _ship, army.Id);
        string? Land(RoutePoint to) => LandTroopsOrder.Give(_game, _faction.Id, _ship, to);
        string? Drop(RoutePoint to) => DropPodAssaultOrder.Give(_game, _faction.Id, _ship, to);
        Assert.That(Embark(Army(GroundCombatTestStart.PlayerArmy)!), Is.EqualTo("The army is fighting."));
        Assert.That(Embark(_home), Is.EqualTo("Only an army goes aboard."));
        Assert.That(EmbarkArmyOrder.Give(_game, _camp.FactionOwnerID, _ship, guard.Id), Is.EqualTo("That is not yours to command."));
        double each = Rules.BerthKgPerShipTonne, least = Rules.LeastBerthKg;
        (Rules.BerthKgPerShipTonne, Rules.LeastBerthKg) = (0, 100);
        Assert.That(Embark(guard), Does.StartWith("The army needs "));
        (Rules.BerthKgPerShipTonne, Rules.LeastBerthKg) = (each, least);
        Assert.That(Land(At(_camp)), Does.StartWith("The enemy is within "));
        Assert.That(Land(new RoutePoint(0, -150)), Does.StartWith("Nobody can stand there"), "the middle of an ocean");
        Assert.That(Drop(new RoutePoint(0, -150)), Does.StartWith("Nobody can stand there"));
        Assert.That(Drop(new RoutePoint(double.NaN, 500)), Does.StartWith("A place has a latitude"));
        double high = Rules.MostAltitudeKm;
        Rules.MostAltitudeKm = 1;
        Assert.That(Land(place), Does.StartWith("The ship is too high"));
        Rules.MostAltitudeKm = high;
        Assert.That(Embark(guard), Is.Null);
    }

    [Test]
    public void AnArmy_WhoseShipIsGone_ReturnsToTheGround()
    {
        var guard = Army(GroundCombatTestStart.PlayerGuard)!;
        int people = People(guard.Blob<ArmyDB>().Groups);
        Assert.That(EmbarkArmyOrder.Give(_game, _faction.Id, _ship, guard.Id), Is.Null);
        ShipFactory.DestroyShip(_ship);
        Run(_game, Rules.EmbarkMinutes + Rules.LanderMinutes + 1);
        Assert.That(Flight(), Is.Null);
        Assert.That(People(Army(GroundCombatTestStart.PlayerGuard)!.Blob<ArmyDB>().Groups), Is.EqualTo(people));
        Assert.That(KmFrom(Army(GroundCombatTestStart.PlayerGuard)!, At(_home)), Is.LessThan(5 * Rules.LanderScatterKm));
    }

    /// <summary>Pods are faster than landers, scatter further and cost lives; the price rises with the air and the enemy's fire.</summary>
    [Test]
    public void DropPods_AreFast_Scatter_AndCostLives()
    {
        ShipBoarding.Embark(_ship, new Dictionary<string, int> { ["rifle-section"] = 60 });
        int before = People(_ship.Blob<ShipTroopsDB>().Groups);
        var place = OpenGround();
        double quiet = Planetfall.LossChance(_earth, _faction.Id, place, _earth.StarSysDateTime);
        Assert.That(quiet, Is.EqualTo(1 - (1 - Rules.PodAirLossChance) * (1 - Rules.PodLossChance)).Within(0.003));
        Assert.That(Planetfall.LossChance(_earth, _faction.Id, At(_camp), _earth.StarSysDateTime), Is.GreaterThan(quiet + 0.01), "a hostile colony fires at them");
        Assert.That(Rules.PodMinutes, Is.LessThan(Rules.LanderMinutes / 2));
        Assert.That(DropPodAssaultOrder.Give(_game, _faction.Id, _ship, place), Is.Null);
        Run(_game, Rules.PodMinutes);

        var army = Army(GroundCombatTestStart.ShipName + " landing force")!;
        var db = army.Blob<ArmyDB>();
        int lost = db.Groups.Sum(g => g.CountWithAny(GroundCondition.Out)), hurt = db.Groups.Sum(g => g.CountWithAny(GroundCondition.CrewHurt));
        TestContext.Out.WriteLine($"{lost} lost and {hurt} hurt of {before}, {KmFrom(army, place):0.00} km off");
        Assert.That(lost / (double)before, Is.EqualTo(quiet).Within(0.03));
        Assert.That(hurt, Is.GreaterThan(0));
        Assert.That(KmFrom(army, place), Is.InRange(0.01, 5 * Rules.PodScatterKm));
        Assert.That((db.Posture, db.Groups[0].Morale), Is.EqualTo((ArmyPosture.Attack, 100 - Rules.PodMoraleCost)));
    }

    [Test]
    public void DropPods_OnAHostileColony_StormIt()
    {
        // With its guard at home there would be a battle before the camp first.
        Assert.That(GroundArmies.Disband(Army(GroundCombatTestStart.EnemyGuard)!), Is.True);
        // The camp's reserve is still at home or on the road from it. Those who drop there meet it, or go straight in.
        Assert.That(DropPodAssaultOrder.Give(_game, _faction.Id, _ship, At(_camp)), Is.Null);
        Run(_game, Rules.PodMinutes);
        var army = Army(GroundCombatTestStart.ShipName + " landing force")!;
        Run(_game, 1);
        for (int i = 0; i < 40 && _camp.IsValid && !_camp.HasDataBlob<InteriorFightDB>() && army.IsValid && army.Blob<ArmyDB>().Marching; i++)
            Run(_game, 30);
        Assert.That(_camp.TryGetDataBlob<InteriorFightDB>(out var fight), Is.True, "the assault has begun");
        Assert.That(fight.Parties.Select(p => p.Name), Does.Contain(GroundCombatTestStart.ShipName + " landing force"));
    }

    [Test]
    public void DropPods_IntoABattle_JoinIt()
    {
        var battle = _earth.Manager.GetAllEntitiesWithDataBlob<GroundBattleDB>().Single();
        var db = battle.Blob<GroundBattleDB>();
        Rules.PodScatterKm = 0.5;
        Assert.That(DropPodAssaultOrder.Give(_game, _faction.Id, _ship, db.Site), Is.Null);
        Run(_game, Rules.PodMinutes + 1);
        Assert.That(db.Battle.Armies.Select(a => a.Name), Does.Contain(GroundCombatTestStart.ShipName + " landing force"));
    }

    [Test]
    public void DropPods_OnAHostileArmy_BeginABattle()
    {
        var place = OpenGround();
        var foe = GroundArmies.Place(_camp.FactionOwnerID, _earth, place, "Picket", new Dictionary<string, int> { ["rifle-section"] = 2 }, ArmyPosture.Defend);
        Rules.PodScatterKm = 0.5;
        Assert.That(LandTroopsOrder.Give(_game, _faction.Id, _ship, place), Does.StartWith("The enemy is within "));
        Assert.That(DropPodAssaultOrder.Give(_game, _faction.Id, _ship, place), Is.Null);
        Run(_game, Rules.PodMinutes + 1);
        Assert.That(foe.Blob<ArmyDB>().BattleId, Is.GreaterThanOrEqualTo(0));
        Assert.That(Army(GroundCombatTestStart.ShipName + " landing force")!.Blob<ArmyDB>().BattleId, Is.EqualTo(foe.Blob<ArmyDB>().BattleId));
    }
}
