using System;
using System.Linq;
using System.Collections.Generic;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.Galaxy;
using Pulsar4X.Logistics;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Fuel buys are planned here. The clock is not run.
/// </summary>
[TestFixture]
public class CeresFuelBuyTests
{
    [Test]
    public void LowTank_BuysFromTheDepot_ThenTheSurveyContinues()
    {
        var (game, sol) = Place();
        var strata = Faction(game, CeresStart.SurveyFactionName);
        var depotFaction = Faction(game, CeresStart.DepotFactionName);
        var fleet = Fleet(sol, strata.Id);
        var ship = Ship(sol, strata.Id);
        var depot = Depot(sol);
        if (!fleet.TryGetDataBlob<GoalsDB>(out var goalsDB)) throw new KeyNotFoundException(nameof(GoalsDB));
        var standing = goalsDB.ActiveGoal!;

        FinishChild(ship);
        long beforeUnits = Drain(ship, 1);
        BringAlongside(ship, depot);
        if (!strata.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        decimal strataBefore = factionInfoDB.Money.GetCurrentFunds();
        if (!depotFaction.TryGetDataBlob<FactionInfoDB>(out var depotFactionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        decimal depotBefore = depotFactionFactionInfoDB.Money.GetCurrentFunds();
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        long space = cargoStorageDB.GetFreeUnitSpace(Fuel(ship));

        AgentProcessor.RunAgentNow(fleet);

        if (!ship.TryGetDataBlob<GoalsDB>(out var shipGoalsDB)) throw new KeyNotFoundException(nameof(GoalsDB));
        var child = shipGoalsDB.GivenGoal;
        Assert.That(child, Is.Not.Null);
        Assert.That(child!.Type, Is.EqualTo(GoalType.BuyFuel));
        Assert.That(child.Type, Is.Not.EqualTo(GoalType.ServeyBodies));
        Assert.That(child.ParentGoalId, Is.EqualTo(standing.Id));
        Assert.That(child.TargetEntityID, Is.EqualTo(depot.Id));

        AgentProcessor.RunAgentNow(ship);

        if (!ship.TryGetDataBlob<CargoStorageDB>(out var shipCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        long bought = shipCargoStorageDB.GetUnitsStored(Fuel(ship), false) - beforeUnits;
        long affordable = (long)Math.Floor(strataBefore / EnergyPriceOracle.FuelAsk(game));
        Assert.That(bought, Is.EqualTo(Math.Min(space, affordable)));
        Assert.That(bought, Is.GreaterThan(0));
        decimal cost = bought * EnergyPriceOracle.FuelAsk(game);
        if (!strata.TryGetDataBlob<FactionInfoDB>(out var strataFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(strataFactionInfoDB.Money.GetCurrentFunds(), Is.EqualTo(strataBefore - cost));
        if (!depotFaction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB2)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(factionInfoDB2.Money.GetCurrentFunds(), Is.EqualTo(depotBefore + cost));

        AgentProcessor.RunAgentNow(ship);
        Assert.That(child.Status, Is.EqualTo(GoalStatus.Completed));

        AgentProcessor.RunAgentNow(fleet);
        if (!ship.TryGetDataBlob<GoalsDB>(out var goalsDB2)) throw new KeyNotFoundException(nameof(GoalsDB));
        var next = goalsDB2.GivenGoal;
        Assert.That(next!.Type, Is.EqualTo(GoalType.ServeyBodies));
        Assert.That(next.ParentGoalId, Is.EqualTo(standing.Id));
        Assert.That(standing.Type, Is.EqualTo(GoalType.SurveyStanding));
        Assert.That(standing.Status, Is.EqualTo(GoalStatus.Active));
    }

    [Test]
    public void Units_AreLimitedByFreeSpace()
    {
        var (game, sol) = Place();
        var strata = Faction(game, CeresStart.SurveyFactionName);
        var fleet = Fleet(sol, strata.Id);
        var ship = Ship(sol, strata.Id);

        FinishChild(ship);
        var fuel = Fuel(ship);
        long stored = Drain(ship, 2);
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        var tank = cargoStorageDB.TypeStores[fuel.CargoTypeID];
        tank.FreeVolume = 4 * fuel.VolumePerUnit;
        BringAlongside(ship, Depot(sol));
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB2)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        long space = cargoStorageDB2.GetFreeUnitSpace(fuel);
        Assert.That(space, Is.EqualTo(4));
        Assert.That(FuelSituation.Observe(ship).IsLow, Is.True);

        if (!strata.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        decimal before = factionInfoDB.Money.GetCurrentFunds();
        Assert.That(Math.Floor(before / EnergyPriceOracle.FuelAsk(game)), Is.GreaterThan(space));

        AgentProcessor.RunAgentNow(fleet);
        if (!ship.TryGetDataBlob<GoalsDB>(out var goalsDB)) throw new KeyNotFoundException(nameof(GoalsDB));
        Assert.That(goalsDB.GivenGoal!.Type, Is.EqualTo(GoalType.BuyFuel));
        AgentProcessor.RunAgentNow(ship);

        if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB3)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        long bought = cargoStorageDB3.GetUnitsStored(fuel, false) - stored;
        Assert.That(bought, Is.EqualTo(space));
        if (!strata.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB2)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(factionInfoDB2.Money.GetCurrentFunds(), Is.EqualTo(before - (bought * EnergyPriceOracle.FuelAsk(game))));
    }

    [Test]
    public void FullTank_IsNotHandedAFuelChild()
    {
        var (game, sol) = Place();
        var strata = Faction(game, CeresStart.SurveyFactionName);
        var fleet = Fleet(sol, strata.Id);
        var ship = Ship(sol, strata.Id);
        if (!fleet.TryGetDataBlob<GoalsDB>(out var fleetGoalsDB)) throw new KeyNotFoundException(nameof(GoalsDB));
        var standing = fleetGoalsDB.ActiveGoal!;

        FinishChild(ship);
        Assert.That(FuelSituation.Observe(ship).IsLow, Is.False);

        AgentProcessor.RunAgentNow(fleet);

        if (!ship.TryGetDataBlob<GoalsDB>(out var goalsDB)) throw new KeyNotFoundException(nameof(GoalsDB));
        var child = goalsDB.GivenGoal;
        Assert.That(child!.Type, Is.EqualTo(GoalType.ServeyBodies));
        Assert.That(child.ParentGoalId, Is.EqualTo(standing.Id));
        Assert.That(standing.Status, Is.EqualTo(GoalStatus.Active));
    }

    [Test]
    public void EmptyPurse_LeavesTheStandingGoalActive()
    {
        var (game, sol) = Place();
        var strata = Faction(game, CeresStart.SurveyFactionName);
        var fleet = Fleet(sol, strata.Id);
        var ship = Ship(sol, strata.Id);
        if (!fleet.TryGetDataBlob<GoalsDB>(out var goalsDB)) throw new KeyNotFoundException(nameof(GoalsDB));
        var standing = goalsDB.ActiveGoal!;
        if (!ship.TryGetDataBlob<GoalsDB>(out var goalsDB2)) throw new KeyNotFoundException(nameof(GoalsDB));
        var finished = goalsDB2.ActiveGoal!;
        finished.Status = GoalStatus.Completed;
        Drain(ship, 1);

        if (!strata.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var money = factionInfoDB.Money;
        money.AddExpense(fleet.StarSysDateTime, TransactionCategory.Trade, "test", money.GetCurrentFunds());

        AgentProcessor.RunAgentNow(fleet);

        if (!ship.TryGetDataBlob<GoalsDB>(out var goalsDB3)) throw new KeyNotFoundException(nameof(GoalsDB));
        Assert.That(goalsDB3.GivenGoal, Is.SameAs(finished));
        Assert.That(standing.Type, Is.EqualTo(GoalType.SurveyStanding));
        Assert.That(standing.Status, Is.EqualTo(GoalStatus.Active));
        Assert.That(money.GetCurrentFunds(), Is.EqualTo(0));
    }

    [Test]
    public void PlayerInDebt_BuysNoFuel()
    {
        var (game, sol) = Place();
        var strata = Faction(game, CeresStart.SurveyFactionName);
        var depotFaction = Faction(game, CeresStart.DepotFactionName);
        var fleet = Fleet(sol, strata.Id);
        var ship = Ship(sol, strata.Id);
        var depot = Depot(sol);
        FinishChild(ship);
        long beforeUnits = Drain(ship, 1);
        BringAlongside(ship, depot);
        game.LocalHumanFactionId = strata.Id;
        if (!strata.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var money = factionInfoDB.Money;
        money.AddExpense(fleet.StarSysDateTime, TransactionCategory.Trade, "test", money.GetCurrentFunds() + 1000);
        if (!depotFaction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB2)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        decimal depotBefore = factionInfoDB2.Money.GetCurrentFunds();

        AgentProcessor.RunAgentNow(fleet);
        AgentProcessor.RunAgentNow(ship);

        if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB.GetUnitsStored(Fuel(ship), false), Is.EqualTo(beforeUnits));
        Assert.That(money.GetCurrentFunds(), Is.EqualTo(-1000));
        if (!depotFaction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB3)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(factionInfoDB3.Money.GetCurrentFunds(), Is.EqualTo(depotBefore));
    }

    [Test]
    public void NoMethaloxForSale_LeavesTheStandingGoalActive()
    {
        var (game, sol) = Place();
        var strata = Faction(game, CeresStart.SurveyFactionName);
        var fleet = Fleet(sol, strata.Id);
        var ship = Ship(sol, strata.Id);
        if (!fleet.TryGetDataBlob<GoalsDB>(out var goalsDB)) throw new KeyNotFoundException(nameof(GoalsDB));
        var standing = goalsDB.ActiveGoal!;
        if (!ship.TryGetDataBlob<GoalsDB>(out var goalsDB2)) throw new KeyNotFoundException(nameof(GoalsDB));
        var finished = goalsDB2.ActiveGoal!;
        finished.Status = GoalStatus.Completed;
        Drain(ship, 1);
        MarketBook.RemoveListing(Depot(sol), (ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB) ? newtonThrustAbilityDB : throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB))).FuelType);
        if (!strata.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        decimal before = factionInfoDB.Money.GetCurrentFunds();

        AgentProcessor.RunAgentNow(fleet);

        if (!ship.TryGetDataBlob<GoalsDB>(out var goalsDB3)) throw new KeyNotFoundException(nameof(GoalsDB));
        Assert.That(goalsDB3.GivenGoal, Is.SameAs(finished));
        Assert.That(standing.Status, Is.EqualTo(GoalStatus.Active));
        if (!strata.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB2)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(factionInfoDB2.Money.GetCurrentFunds(), Is.EqualTo(before));
    }

    [Test]
    public void LowMiningTank_BuysFuel_ThenMines()
    {
        var (game, sol) = Place();
        var lode = Faction(game, CeresStart.MiningFactionName);
        var fleet = Fleet(sol, lode.Id);
        var ship = Ship(sol, lode.Id);
        if (!fleet.TryGetDataBlob<GoalsDB>(out var goalsDB)) throw new KeyNotFoundException(nameof(GoalsDB));
        var standing = goalsDB.ActiveGoal!;

        FinishChild(ship);
        Drain(ship, 1);
        BringAlongside(ship, Depot(sol));
        if (!lode.TryGetDataBlob<FactionInfoDB>(out var lodeFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        decimal before = lodeFactionInfoDB.Money.GetCurrentFunds();

        AgentProcessor.RunAgentNow(fleet);
        if (!ship.TryGetDataBlob<GoalsDB>(out var goalsDB2)) throw new KeyNotFoundException(nameof(GoalsDB));
        var child = goalsDB2.GivenGoal;
        Assert.That(child!.Type, Is.EqualTo(GoalType.BuyFuel));
        Assert.That(child.ParentGoalId, Is.EqualTo(standing.Id));
        if (!lode.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(factionInfoDB.Money.GetCurrentFunds(), Is.EqualTo(before));

        AgentProcessor.RunAgentNow(ship);
        AgentProcessor.RunAgentNow(ship);
        Assert.That(child.Status, Is.EqualTo(GoalStatus.Completed));

        AgentProcessor.RunAgentNow(fleet);
        if (!ship.TryGetDataBlob<GoalsDB>(out var goalsDB3)) throw new KeyNotFoundException(nameof(GoalsDB));
        Assert.That(goalsDB3.GivenGoal!.Type, Is.EqualTo(GoalType.MineAsteroids));
        Assert.That(standing.Type, Is.EqualTo(GoalType.MineStanding));
        Assert.That(standing.Status, Is.EqualTo(GoalStatus.Active));
    }

    [Test]
    public void RefuelAt_CreatesACargoPair_AndDoesNotTouchTheLedger()
    {
        var (game, sol) = Place();
        var strata = Faction(game, CeresStart.SurveyFactionName);
        var depotFaction = Faction(game, CeresStart.DepotFactionName);
        var ship = Ship(sol, strata.Id);
        var depot = Depot(sol);

        Drain(ship, 1);
        if (!strata.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        decimal strataBefore = factionInfoDB.Money.GetCurrentFunds();
        if (!depotFaction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB2)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        decimal depotBefore = factionInfoDB2.Money.GetCurrentFunds();

        var plan = new RefuelShipPlanner().Plan(
            ship,
            new Goal(GoalType.RefuelAt) { TargetEntityID = depot.Id },
            ship.StarSysDateTime);

        Assert.That(plan.Status, Is.EqualTo(GoalStatus.Active), plan.Message);
        Assert.That(plan.Actions.OfType<CargoTransferOrder>().Count(), Is.EqualTo(1), plan.Message);
        Assert.That(plan.Actions.OfType<MarketExchangeAction>(), Is.Empty);
        if (!strata.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB3)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(factionInfoDB3.Money.GetCurrentFunds(), Is.EqualTo(strataBefore));
        if (!depotFaction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB4)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(factionInfoDB4.Money.GetCurrentFunds(), Is.EqualTo(depotBefore));
    }

    [Test]
    public void StartingOrbit_IsInRange_AndBuysWithoutADrop()
    {
        var (game, sol) = Place();
        var strata = Faction(game, CeresStart.SurveyFactionName);
        var fleet = Fleet(sol, strata.Id);
        var ship = Ship(sol, strata.Id);
        var depot = Depot(sol);

        FinishChild(ship);
        Drain(ship, 1);
        if (!strata.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        decimal before = factionInfoDB.Money.GetCurrentFunds();

        AgentProcessor.RunAgentNow(fleet);
        if (!ship.TryGetDataBlob<GoalsDB>(out var goalsDB)) throw new KeyNotFoundException(nameof(GoalsDB));
        var child = goalsDB.GivenGoal;
        Assert.That(child!.Type, Is.EqualTo(GoalType.BuyFuel));
        Assert.That(MarketExchangeAction.InRange(ship, depot), Is.True);

        var plan = new BuyFuelPlan().Plan(ship, child, ship.StarSysDateTime);
        Assert.That(plan.Status, Is.EqualTo(GoalStatus.Active), plan.Message);
        Assert.That(plan.Actions.OfType<MarketExchangeAction>().Count(), Is.EqualTo(1), plan.Message);
        Assert.That(plan.Actions.OfType<ChangeOrbitalAltitudeAction>(), Is.Empty);
        if (!strata.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB2)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(factionInfoDB2.Money.GetCurrentFunds(), Is.EqualTo(before));
    }

    [Test]
    public void ShortRange_DropsToLowOrbitBeforeItPays()
    {
        var (game, sol) = Place();
        var strata = Faction(game, CeresStart.SurveyFactionName);
        var fleet = Fleet(sol, strata.Id);
        var ship = Ship(sol, strata.Id);
        var depot = Depot(sol);

        FinishChild(ship);
        Drain(ship, 1);
        if (!depot.TryGetDataBlob<CargoStorageDB>(out var depotCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        depotCargoStorageDB.TransferRangeDv_mps = 100;
        if (!strata.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        decimal before = factionInfoDB.Money.GetCurrentFunds();

        AgentProcessor.RunAgentNow(fleet);
        if (!ship.TryGetDataBlob<GoalsDB>(out var goalsDB)) throw new KeyNotFoundException(nameof(GoalsDB));
        var child = goalsDB.GivenGoal;
        Assert.That(child!.Type, Is.EqualTo(GoalType.BuyFuel));
        Assert.That(MarketExchangeAction.InRange(ship, depot), Is.False);

        var plan = new BuyFuelPlan().Plan(ship, child, ship.StarSysDateTime);
        Assert.That(plan.Status, Is.EqualTo(GoalStatus.Active), plan.Message);
        Assert.That(plan.Actions.OfType<MarketExchangeAction>(), Is.Empty);
        Assert.That(plan.Actions.OfType<ChangeOrbitalAltitudeAction>().Count(), Is.EqualTo(1), plan.Message);
        if (!strata.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB2)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(factionInfoDB2.Money.GetCurrentFunds(), Is.EqualTo(before));
    }

    /// <summary>
    /// Opens the cargo-transfer range so the exchange can run without flying the orbit.
    /// The starting orbit itself is outside the default range.
    /// </summary>
    static void BringAlongside(Entity ship, Entity market)
    {
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        cargoStorageDB.TransferRangeDv_mps = 1e9;
        if (!market.TryGetDataBlob<CargoStorageDB>(out var marketCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        marketCargoStorageDB.TransferRangeDv_mps = 1e9;
    }

    static void FinishChild(Entity ship)
    {
        if (!ship.TryGetDataBlob<GoalsDB>(out var goalsDB)) throw new KeyNotFoundException(nameof(GoalsDB));
        goalsDB.ActiveGoal!.Status = GoalStatus.Completed;
    }

    static ICargoable Fuel(Entity ship)
    {
        Assert.That(FuelSituation.TryGetFuelMass(ship, out var fuel, out _, out _), Is.True);
        return fuel;
    }

    static long Drain(Entity ship, long leave)
    {
        var fuel = Fuel(ship);
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var store)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        long have = store.GetUnitsStored(fuel, false);
        if (have > leave)
            store.RemoveCargoByUnit(fuel, have - leave);
        return store.GetUnitsStored(fuel, false);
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

    static Entity Fleet(StarSystem sol, int factionId)
        => sol.GetAllEntitiesWithDataBlob<FleetDB>().Single(f => f.FactionOwnerID == factionId);

    static Entity Ship(StarSystem sol, int factionId)
        => sol.GetAllEntitiesWithDataBlob<ShipInfoDB>().Single(s => s.FactionOwnerID == factionId);

    static Entity Depot(StarSystem sol)
        => sol.GetAllEntitiesWithDataBlob<ColonyInfoDB>().Single(c => (c.TryGetDataBlob<NameDB>(out var cNameDB) ? cNameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == CeresStart.DepotFactionName);
}
