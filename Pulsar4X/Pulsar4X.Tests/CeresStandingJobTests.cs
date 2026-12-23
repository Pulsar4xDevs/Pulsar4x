using System.Linq;
using System.Collections.Generic;
using GameEngine.Engine.Orders;
using GameEngine.People;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.Galaxy;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Industry;
using Pulsar4X.Logistics;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Extensions;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// Standing jobs are planned here. The clock is not run: a finished geo site can replan into a warp-to-self.
/// </summary>
[TestFixture]
public class CeresStandingJobTests
{
    [Test]
    public void PlacedSurveyFlight_KeepsTheStandingGoal_AndAShipBridge()
    {
        var (game, sol) = Place();
        var strata = Faction(game, CeresStart.SurveyFactionName);
        var fleet = Fleet(sol, strata.Id);
        var ship = Ship(sol, strata.Id);

        if (!fleet.TryGetDataBlob<GoalsDB>(out var goalsDB)) throw new KeyNotFoundException(nameof(GoalsDB));
        var standing = goalsDB.GivenGoal;
        if (!fleet.TryGetDataBlob<GoalsDB>(out var fleetGoalsDB)) throw new KeyNotFoundException(nameof(GoalsDB));
        Assert.That(standing, Is.SameAs(fleetGoalsDB.ActiveGoal));
        Assert.That(standing!.Type, Is.EqualTo(GoalType.SurveyStanding));
        Assert.That(standing.Status, Is.EqualTo(GoalStatus.Active));
        if (!ship.TryGetDataBlob<AdminSpaceDB>(out var adminSpaceDB)) throw new KeyNotFoundException(nameof(AdminSpaceDB));
        Assert.That(adminSpaceDB.CommanderSeats, Is.Not.Empty);
        if (!ship.TryGetDataBlob<AdminSpaceDB>(out var shipAdminSpaceDB)) throw new KeyNotFoundException(nameof(AdminSpaceDB));
        Assert.That(shipAdminSpaceDB.CommanderSeats.All(s => s.SeatType == AdminLevel.Ship), Is.True, "every Ship Bridge seats at Ship (bridge levels)");

        Assert.That(ship.TryGetDataBlob<GoalsDB>(out var shipGoals) && shipGoals.GivenGoal != null, Is.True, "Pathfinder was not handed a rock");
        if (ship.TryGetDataBlob<GoalsDB>(out shipGoals) && shipGoals.GivenGoal != null)
        {
            Assert.That(shipGoals.GivenGoal.ParentGoalId, Is.EqualTo(standing.Id));
            Assert.That(shipGoals.GivenGoal.Type, Is.EqualTo(GoalType.ServeyBodies));
            Assert.That(sol.TryGetEntityById(shipGoals.GivenGoal.TargetEntityID, out var target), Is.True);
            if (!target!.TryGetDataBlob<SystemBodyInfoDB>(out var systemBodyInfoDB)) throw new KeyNotFoundException(nameof(SystemBodyInfoDB));
            Assert.That(systemBodyInfoDB.BodyType, Is.EqualTo(BodyType.Asteroid));
            if (!target.TryGetDataBlob<GeoSurveyableDB>(out var geoSurveyableDB)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
            Assert.That(geoSurveyableDB.IsSurveyComplete(strata.Id), Is.False);
            if (!ship.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            if (!target.TryGetDataBlob<PositionDB>(out var targetPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            double distance = positionDB.GetDistanceTo_m(targetPositionDB);
            Assert.That(distance, Is.LessThanOrEqualTo(ServeyBodyPlanner.AsteroidSurveyRadius_m));
        }

        var depot = Depot(sol);
        if (!depot.TryGetDataBlob<LogiBaseDB>(out var logiBaseDB)) throw new KeyNotFoundException(nameof(LogiBaseDB));
        int listed = logiBaseDB.Intel.Values.Count(row => row.Kind == IntelKind.Geo && row.ForSale);
        Assert.That(listed, Is.EqualTo(CeresStart.ChartCount));
        if (!depot.TryGetDataBlob<GoalsDB>(out var depotGoalsDB)) throw new KeyNotFoundException(nameof(GoalsDB));
        Assert.That(depotGoalsDB.ActiveGoal!.Type, Is.EqualTo(GoalType.OfferStock));
    }

    [Test]
    public void FinishedUnseededSurvey_IsListedForStrata()
    {
        var (game, sol) = Place();
        var strata = Faction(game, CeresStart.SurveyFactionName);
        var fleet = Fleet(sol, strata.Id);
        var ship = Ship(sol, strata.Id);
        if (!fleet.TryGetDataBlob<GoalsDB>(out var goalsDB)) throw new KeyNotFoundException(nameof(GoalsDB));
        var standing = goalsDB.ActiveGoal!;
        var depot = Depot(sol);

        var rock = sol.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>()
            .First(body => (body.TryGetDataBlob<SystemBodyInfoDB>(out var bodySystemBodyInfoDB) ? bodySystemBodyInfoDB : throw new KeyNotFoundException(nameof(SystemBodyInfoDB))).BodyType == BodyType.Asteroid
                && body.TryGetDataBlob<GeoSurveyableDB>(out var geo)
                && !geo.IsSurveyComplete(strata.Id));
        if (!rock.TryGetDataBlob<GeoSurveyableDB>(out var rockGeoSurveyableDB)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
        rockGeoSurveyableDB.GeoSurveyStatus[strata.Id] = 0;
        string subject = IntelBook.SubjectOf(rock.Id);
        Assert.That(IntelBook.TryGet(depot, IntelKind.Geo, subject, out _), Is.False);

        var child = new Goal(GoalType.ServeyBodies)
        {
            ParentGoalId = standing.Id,
            TargetEntityID = rock.Id,
            Status = GoalStatus.Completed,
        };
        ship.SetDataBlob(new GoalsDB { GivenGoal = child, ActiveGoal = child });

        AgentProcessor.RunAgentNow(fleet);

        Assert.That(IntelBook.TryGet(depot, IntelKind.Geo, subject, out var row), Is.True);
        Assert.That(row.ForSale, Is.True);
        Assert.That(row.Ask, Is.EqualTo(CeresStart.ChartAsk));
        Assert.That(IntelBook.SellerOf(depot, row), Is.EqualTo(strata.Id));
        if (!rock.TryGetDataBlob<GeoSurveyableDB>(out var geoSurveyableDB)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
        Assert.That(geoSurveyableDB.IsSurveyComplete(DepotFaction(game).Id), Is.False);
        if (!fleet.TryGetDataBlob<GoalsDB>(out var goalsDB2)) throw new KeyNotFoundException(nameof(GoalsDB));
        Assert.That(goalsDB2.ActiveGoal!.Type, Is.EqualTo(GoalType.SurveyStanding));
        if (!fleet.TryGetDataBlob<GoalsDB>(out var goalsDB3)) throw new KeyNotFoundException(nameof(GoalsDB));
        Assert.That(goalsDB3.ActiveGoal!.Status, Is.EqualTo(GoalStatus.Active));
    }

    [Test]
    public void PlacedMiningFlight_BuysOneChart_AndTheMinePlannerAcceptsIt()
    {
        var (game, sol) = Place();
        var lode = Faction(game, CeresStart.MiningFactionName);
        var fleet = Fleet(sol, lode.Id);
        var ship = Ship(sol, lode.Id);

        if (!fleet.TryGetDataBlob<GoalsDB>(out var goalsDB)) throw new KeyNotFoundException(nameof(GoalsDB));
        var standing = goalsDB.GivenGoal;
        if (!fleet.TryGetDataBlob<GoalsDB>(out var goalsDB2)) throw new KeyNotFoundException(nameof(GoalsDB));
        Assert.That(standing, Is.SameAs(goalsDB2.ActiveGoal));
        Assert.That(standing!.Type, Is.EqualTo(GoalType.MineStanding));
        Assert.That(standing.Status, Is.EqualTo(GoalStatus.Active));
        if (!ship.TryGetDataBlob<AdminSpaceDB>(out var adminSpaceDB)) throw new KeyNotFoundException(nameof(AdminSpaceDB));
        Assert.That(adminSpaceDB.CommanderSeats, Is.Not.Empty);
        if (!ship.TryGetDataBlob<AdminSpaceDB>(out var adminSpaceDB2)) throw new KeyNotFoundException(nameof(AdminSpaceDB));
        Assert.That(adminSpaceDB2.CommanderSeats.All(s => s.SeatType == AdminLevel.Ship), Is.True, "every Ship Bridge seats at Ship (bridge levels)");

        var owned = sol.GetAllEntitiesWithDataBlob<GeoSurveyableDB>()
            .Where(body => (body.TryGetDataBlob<GeoSurveyableDB>(out var bodyGeoSurveyableDB) ? bodyGeoSurveyableDB : throw new KeyNotFoundException(nameof(GeoSurveyableDB))).IsSurveyComplete(lode.Id))
            .ToList();
        Assert.That(owned, Has.Count.EqualTo(1));
        if (!lode.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(factionInfoDB.Money.GetCurrentFunds(), Is.EqualTo(CeresStart.StartingFunds - CeresStart.ChartAsk));

        if (!ship.TryGetDataBlob<GoalsDB>(out var shipGoalsDB)) throw new KeyNotFoundException(nameof(GoalsDB));
        var child = shipGoalsDB.GivenGoal;
        Assert.That(child, Is.Not.Null);
        Assert.That(child!.Type, Is.EqualTo(GoalType.MineAsteroids));
        Assert.That(child.ParentGoalId, Is.EqualTo(standing.Id));
        Assert.That(child.TargetEntityID, Is.EqualTo(owned[0].Id));

        var plan = new MineAsteroidsPlan().Plan(ship, new Goal(GoalType.MineAsteroids) { TargetEntityID = owned[0].Id }, ship.StarSysDateTime);
        Assert.That(plan.Status, Is.EqualTo(GoalStatus.Active), plan.Message);
        Assert.That(plan.Actions.OfType<AsteroidMineOrder>().Single().Target.Id, Is.EqualTo(owned[0].Id));
    }

    [Test]
    public void EmptyBelt_LeavesTheStandingMineGoalActive()
    {
        var (game, sol) = Place();
        var lode = Faction(game, CeresStart.MiningFactionName);
        var fleet = Fleet(sol, lode.Id);
        var ship = Ship(sol, lode.Id);
        if (!fleet.TryGetDataBlob<GoalsDB>(out var goalsDB)) throw new KeyNotFoundException(nameof(GoalsDB));
        var standing = goalsDB.ActiveGoal!;

        if (!lode.TryGetDataBlob<FactionInfoDB>(out var lodeFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var money = lodeFactionInfoDB.Money;
        money.AddExpense(fleet.StarSysDateTime, TransactionCategory.Trade, "test", money.GetCurrentFunds());
        foreach (var body in sol.GetAllEntitiesWithDataBlob<GeoSurveyableDB>())
        {
            if (!body.TryGetDataBlob<GeoSurveyableDB>(out var geo)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
            geo.GeoSurveyStatus.Remove(lode.Id);
            geo.SurveyLevel.Remove(lode.Id);
            geo.LevelPointsLeft.Remove(lode.Id);
        }

        var child = new Goal(GoalType.MineAsteroids)
        {
            ParentGoalId = standing.Id,
            Status = GoalStatus.Completed,
        };
        ship.SetDataBlob(new GoalsDB { GivenGoal = child, ActiveGoal = child });

        AgentProcessor.RunAgentNow(fleet);

        if (!fleet.TryGetDataBlob<GoalsDB>(out var goalsDB2)) throw new KeyNotFoundException(nameof(GoalsDB));
        Assert.That(goalsDB2.GivenGoal, Is.SameAs(standing));
        Assert.That(standing.Type, Is.EqualTo(GoalType.MineStanding));
        Assert.That(standing.Status, Is.EqualTo(GoalStatus.Active));
        Assert.That(money.GetCurrentFunds(), Is.EqualTo(0));
        Assert.That(sol.GetAllEntitiesWithDataBlob<GeoSurveyableDB>().Any(body => (body.TryGetDataBlob<GeoSurveyableDB>(out var geoSurveyableDB) ? geoSurveyableDB : throw new KeyNotFoundException(nameof(GeoSurveyableDB))).IsSurveyComplete(lode.Id)), Is.False);
    }

    [Test]
    public void PlayerMineAndSurvey_StillCompleteWhenTheWorkIsDone()
    {
        var (game, sol) = Place();
        var strata = Faction(game, CeresStart.SurveyFactionName);
        var lode = Faction(game, CeresStart.MiningFactionName);
        var surveyShip = Ship(sol, strata.Id);
        var miner = Ship(sol, lode.Id);

        if (!Depot(sol).TryGetDataBlob<LogiBaseDB>(out var logiBaseDB)) throw new KeyNotFoundException(nameof(LogiBaseDB));
        int seeded = logiBaseDB.Intel.Values
            .Where(row => row.Kind == IntelKind.Geo)
            .Select(row => int.Parse(row.Subject))
            .First();
        var surveyed = new ServeyBodyPlanner().Plan(
            surveyShip,
            new Goal(GoalType.ServeyBodies) { TargetEntityID = seeded },
            surveyShip.StarSysDateTime);
        Assert.That(surveyed.Status, Is.EqualTo(GoalStatus.Completed), surveyed.Message);

        foreach (var body in sol.GetAllEntitiesWithDataBlob<GeoSurveyableDB>())
        {
            if (!body.TryGetDataBlob<GeoSurveyableDB>(out var geo)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
            geo.GeoSurveyStatus.Remove(lode.Id);
            geo.SurveyLevel.Remove(lode.Id);
            geo.LevelPointsLeft.Remove(lode.Id);
        }
        var mined = new MineAsteroidsPlan().Plan(miner, new Goal(GoalType.MineAsteroids), miner.StarSysDateTime);
        Assert.That(mined.Status, Is.EqualTo(GoalStatus.Completed), mined.Message);

        var fleet = Fleet(sol, lode.Id);
        var playerJob = new Goal(GoalType.MineAsteroids) { Status = GoalStatus.Active };
        fleet.SetDataBlob(new GoalsDB { GivenGoal = playerJob, ActiveGoal = playerJob });
        var doneChild = new Goal(GoalType.MineAsteroids)
        {
            ParentGoalId = playerJob.Id,
            Status = GoalStatus.Completed,
        };
        miner.SetDataBlob(new GoalsDB { GivenGoal = doneChild, ActiveGoal = doneChild });
        AgentProcessor.RunAgentNow(fleet);
        Assert.That(playerJob.Status, Is.EqualTo(GoalStatus.Completed));
    }

    [Test]
    public void CompletedChild_DoesNotGiveTheShipANewGoal()
    {
        var (game, sol) = Place();
        var strata = Faction(game, CeresStart.SurveyFactionName);
        var fleet = Fleet(sol, strata.Id);
        var ship = Ship(sol, strata.Id);
        if (!fleet.TryGetDataBlob<GoalsDB>(out var goalsDB)) throw new KeyNotFoundException(nameof(GoalsDB));
        var standing = goalsDB.ActiveGoal!;
        if (!Depot(sol).TryGetDataBlob<LogiBaseDB>(out var logiBaseDB)) throw new KeyNotFoundException(nameof(LogiBaseDB));
        int seeded = int.Parse(logiBaseDB.Intel.Values.First(row => row.Kind == IntelKind.Geo).Subject);

        var child = new Goal(GoalType.ServeyBodies)
        {
            ParentGoalId = standing.Id,
            TargetEntityID = seeded,
            Status = GoalStatus.Active,
        };
        ship.SetDataBlob(new GoalsDB { GivenGoal = child, ActiveGoal = child });

        AgentProcessor.RunAgentNow(ship);
        if (!ship.TryGetDataBlob<GoalsDB>(out var goalsDB2)) throw new KeyNotFoundException(nameof(GoalsDB));
        Assert.That(goalsDB2.GivenGoal, Is.SameAs(child));
        Assert.That(child.Status, Is.EqualTo(GoalStatus.Completed));
        Assert.That(child.Type, Is.EqualTo(GoalType.ServeyBodies));

        AgentProcessor.RunAgentNow(ship);
        if (!ship.TryGetDataBlob<GoalsDB>(out var goalsDB3)) throw new KeyNotFoundException(nameof(GoalsDB));
        Assert.That(goalsDB3.GivenGoal, Is.SameAs(child));
        if (!ship.TryGetDataBlob<GoalsDB>(out var goalsDB4)) throw new KeyNotFoundException(nameof(GoalsDB));
        Assert.That(goalsDB4.ActiveGoal, Is.SameAs(child));
    }

    static (Game game, StarSystem sol) Place()
    {
        var modLoader = new ModLoader();
        var store = new ModDataStore();
        modLoader.LoadModManifest("Data/basemod/modInfo.json", store);
        modLoader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        game.Settings.EnforceSingleThread = true;
        StarSystemFactory.LoadFromBlueprint(game, store.Systems["system-sol"]);
        var player = FactionFactory.CreateBasicFaction(game, "United Earth Corp", "UEC", 0);
        player.FactionOwnerID = player.Id;
        if (!player.TryGetDataBlob<FactionInfoDB>(out var playerFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        playerFactionInfoDB.KnownSystems.Add("system-sol");
        ColonyFactory.PlaceOwnedColonies(game, store, player, store.Species["species-human"]);
        FactionFactory.PlaceFactions(game, store);
        return (game, game.Systems.Single(s => s.ID == "system-sol"));
    }

    static Entity Faction(Game game, string name)
        => game.Factions.Values.Single(f => (f.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == name);

    static Entity DepotFaction(Game game) => Faction(game, CeresStart.DepotFactionName);

    static Entity Fleet(StarSystem sol, int factionId)
        => sol.GetAllEntitiesWithDataBlob<FleetDB>().Single(f => f.FactionOwnerID == factionId);

    static Entity Ship(StarSystem sol, int factionId)
        => sol.GetAllEntitiesWithDataBlob<ShipInfoDB>().Single(s => s.FactionOwnerID == factionId);

    static Entity Depot(StarSystem sol)
        => sol.GetAllEntitiesWithDataBlob<ColonyInfoDB>().Single(c => (c.TryGetDataBlob<NameDB>(out var cNameDB) ? cNameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == CeresStart.DepotFactionName);
}
