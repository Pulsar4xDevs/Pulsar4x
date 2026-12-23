using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Logistics;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// The ship offers its whole mineral hold to one office. The clock is not run.
/// </summary>
[TestFixture]
public class CeresDirectOfferTests
{
    const long IronUnits = 40;
    const long CopperUnits = 15;

    [Test]
    public void PlacedIron_IsForSale_WithNoBuy()
    {
        var (game, sol) = Place();
        var depotFaction = Faction(game, CeresStart.DepotFactionName);
        var depot = Depot(sol);
        var luna = sol.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
            .Single(c => (c.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == "Luna Concord");

        if (!depotFaction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var ironGood = factionInfoDB.Data.CargoGoods.GetAny("iron");
        long stock = MarketBook.Stock(depot, ironGood!);
        Assert.That(MarketBook.TryGet(depot, "iron", out var iron), Is.True);
        Assert.That(iron.Ask, Is.EqualTo(EnergyPriceOracle.IronAsk(game)));
        Assert.That(iron.Bid, Is.EqualTo(EnergyPriceOracle.IronBid(game)));
        Assert.That(iron.SellQuantity, Is.EqualTo(stock));
        Assert.That(iron.BuyQuantity, Is.EqualTo(0));

        Assert.That(MarketBook.TryGet(depot, "methalox", out var fuel), Is.True);
        Assert.That(fuel.Bid, Is.EqualTo(0));
        Assert.That(fuel.BuyQuantity, Is.EqualTo(0));
        Assert.That(MarketBook.TryGet(depot, "water", out var water), Is.True);
        Assert.That(water.Bid, Is.EqualTo(0));
        Assert.That(water.BuyQuantity, Is.EqualTo(0));

        Assert.That(MarketBook.TryGet(luna, "iron", out var lunaIron), Is.True);
        // Multi-faction phase 4: Luna's row carries the seed bid now, but holds no shortfall so it buys nothing.
        Assert.That(lunaIron.BuyQuantity, Is.EqualTo(0));
    }

    [Test]
    public void AlongsideCeres_SellsTheWholeHold_AndLeavesTheFuel()
    {
        var (game, sol) = Place();
        var lode = Faction(game, CeresStart.MiningFactionName);
        var depotFaction = Faction(game, CeresStart.DepotFactionName);
        var fleet = Fleet(sol, lode.Id);
        var ship = Ship(sol, lode.Id);
        var depot = Depot(sol);
        if (!fleet.TryGetDataBlob<GoalsDB>(out var goalsDB)) throw new KeyNotFoundException(nameof(GoalsDB));
        var standing = goalsDB.ActiveGoal!;
        Assert.That(standing.Type, Is.EqualTo(GoalType.MineStanding));

        var (iron, copper) = LoadHold(lode, ship);
        if (!depotFaction.TryGetDataBlob<FactionInfoDB>(out var depotFactionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var depotIron = depotFactionFactionInfoDB.Data.CargoGoods.GetMineral("iron");
        if (!depotFaction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var depotCopper = factionInfoDB.Data.CargoGoods.GetMineral("copper");
        long fuelBefore = FuelUnits(ship, lode);
        Assert.That(fuelBefore, Is.GreaterThan(0));
        BringAlongside(ship, depot);
        ReadyToSell(ship, standing);

        long depotIronBefore = MarketBook.Stock(depot, depotIron);
        long depotCopperBefore = MarketBook.Stock(depot, depotCopper);
        if (!lode.TryGetDataBlob<FactionInfoDB>(out var lodeFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        decimal lodeBefore = lodeFactionInfoDB.Money.GetCurrentFunds();
        if (!depotFaction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB2)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        decimal purseBefore = factionInfoDB2.Money.GetCurrentFunds();
        var book = BookIds(depot);
        var policy = PolicyIds(depot);
        if (!lode.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB3)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        int lodeTrades = factionInfoDB3.Money.GetTransactionsByCategory(TransactionCategory.Trade).Count;

        AgentProcessor.RunAgentNow(ship);

        long units = IronUnits + CopperUnits;
        decimal cost = units * EnergyPriceOracle.LotPrice(game);
        Assert.That(MarketBook.Stock(ship, iron), Is.EqualTo(0));
        Assert.That(MarketBook.Stock(ship, copper), Is.EqualTo(0));
        Assert.That(MarketBook.Stock(depot, depotIron), Is.EqualTo(depotIronBefore + IronUnits));
        Assert.That(MarketBook.Stock(depot, depotCopper), Is.EqualTo(depotCopperBefore + CopperUnits));
        Assert.That(FuelUnits(ship, lode), Is.EqualTo(fuelBefore));
        if (!lode.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB4)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(factionInfoDB4.Money.GetCurrentFunds(), Is.EqualTo(lodeBefore + cost));
        if (!depotFaction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB5)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(factionInfoDB5.Money.GetCurrentFunds(), Is.EqualTo(purseBefore - cost));
        if (!lode.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB6)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(factionInfoDB6.Money.GetTransactionsByCategory(TransactionCategory.Trade).Count,
            Is.EqualTo(lodeTrades + 1));
        Assert.That(BookIds(depot), Is.EquivalentTo(book));
        Assert.That(PolicyIds(depot), Is.EquivalentTo(policy));
        Assert.That(BookIds(depot), Does.Not.Contain("copper"));

        if (!ship.TryGetDataBlob<GoalsDB>(out var shipGoalsDB)) throw new KeyNotFoundException(nameof(GoalsDB));
        var mine = shipGoalsDB.ActiveGoal!;
        Assert.That(mine.Type, Is.EqualTo(GoalType.MineAsteroids));
        Assert.That(mine.Status, Is.EqualTo(GoalStatus.Active));
        Assert.That(standing.Type, Is.EqualTo(GoalType.MineStanding));
        Assert.That(standing.Status, Is.EqualTo(GoalStatus.Active));
    }

    [Test]
    public void FullDepot_SellsTheWholeHoldToTheNextOffice()
    {
        var (game, sol) = Place();
        var lode = Faction(game, CeresStart.MiningFactionName);
        var depotFaction = Faction(game, CeresStart.DepotFactionName);
        var lunaFaction = Faction(game, "Luna Concord");
        var fleet = Fleet(sol, lode.Id);
        var ship = Ship(sol, lode.Id);
        var depot = Depot(sol);
        var luna = sol.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
            .Single(c => (c.TryGetDataBlob<NameDB>(out var cNameDB) ? cNameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == "Luna Concord");
        if (!fleet.TryGetDataBlob<GoalsDB>(out var fleetGoalsDB)) throw new KeyNotFoundException(nameof(GoalsDB));
        var standing = fleetGoalsDB.ActiveGoal!;

        var (iron, copper) = LoadHold(lode, ship);
        if (!depotFaction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var depotIron = factionInfoDB.Data.CargoGoods.GetMineral("iron");
        if (!lunaFaction.TryGetDataBlob<FactionInfoDB>(out var lunaFactionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var lunaIron = lunaFactionFactionInfoDB.Data.CargoGoods.GetMineral("iron");
        if (!lunaFaction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB2)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var lunaCopper = factionInfoDB2.Data.CargoGoods.GetMineral("copper");
        long depotIronBefore = MarketBook.Stock(depot, depotIron);
        long lunaIronBefore = MarketBook.Stock(luna, lunaIron);
        long lunaCopperBefore = MarketBook.Stock(luna, lunaCopper);
        if (!depotFaction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB3)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        decimal depotBefore = factionInfoDB3.Money.GetCurrentFunds();
        if (!lunaFaction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB4)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        decimal lunaBefore = factionInfoDB4.Money.GetCurrentFunds();
        if (!lunaFaction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB5)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        factionInfoDB5.Money.AddIncome(
            ship.StarSysDateTime, TransactionCategory.InitialInvestment, "test", 1000);
        lunaBefore += 1000;
        var lunaBook = BookIds(luna);

        FillGeneralStorage(depot);
        // Cargo range needs the same orbit parent. Sitting at Ceres can choose Luna and still not transfer.
        SitWith(ship, luna);
        ReadyToSell(ship, standing);

        AgentProcessor.RunAgentNow(ship);

        long units = IronUnits + CopperUnits;
        decimal cost = units * EnergyPriceOracle.LotPrice(game);
        if (!ship.TryGetDataBlob<GoalsDB>(out var goalsDB)) throw new KeyNotFoundException(nameof(GoalsDB));
        Assert.That(goalsDB.ActiveGoal!.DestEntityId, Is.EqualTo(luna.Id));
        Assert.That(MarketBook.Stock(ship, iron), Is.EqualTo(0));
        Assert.That(MarketBook.Stock(ship, copper), Is.EqualTo(0));
        Assert.That(MarketBook.Stock(depot, depotIron), Is.EqualTo(depotIronBefore));
        Assert.That(MarketBook.Stock(luna, lunaIron), Is.EqualTo(lunaIronBefore + IronUnits));
        Assert.That(MarketBook.Stock(luna, lunaCopper), Is.EqualTo(lunaCopperBefore + CopperUnits));
        if (!depotFaction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB6)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(factionInfoDB6.Money.GetCurrentFunds(), Is.EqualTo(depotBefore));
        if (!lunaFaction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB7)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(factionInfoDB7.Money.GetCurrentFunds(), Is.EqualTo(lunaBefore - cost));
        Assert.That(BookIds(luna), Is.EquivalentTo(lunaBook));
        Assert.That(standing.Status, Is.EqualTo(GoalStatus.Active));
    }

    [Test]
    public void NoRoom_Waits_AndKeepsBothMinerals()
    {
        var (game, sol) = Place();
        var lode = Faction(game, CeresStart.MiningFactionName);
        var lunaFaction = Faction(game, "Luna Concord");
        var fleet = Fleet(sol, lode.Id);
        var ship = Ship(sol, lode.Id);
        var depot = Depot(sol);
        var luna = sol.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
            .Single(c => (c.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == "Luna Concord");
        if (!fleet.TryGetDataBlob<GoalsDB>(out var goalsDB)) throw new KeyNotFoundException(nameof(GoalsDB));
        var standing = goalsDB.ActiveGoal!;

        var (iron, copper) = LoadHold(lode, ship);
        if (!lunaFaction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        factionInfoDB.Money.AddIncome(
            ship.StarSysDateTime, TransactionCategory.InitialInvestment, "test", 1000);
        FillGeneralStorage(depot);
        FillGeneralStorage(luna);
        // Multi-faction phase 0: the Earth blocs are trade partners too, so they are full as well.
        foreach (var bloc in EarthBlocColonies(sol))
            FillGeneralStorage(bloc);
        BringAlongside(ship, depot);
        ReadyToSell(ship, standing);

        AgentProcessor.RunAgentNow(ship);

        if (!ship.TryGetDataBlob<ActionQueueDB>(out var queue)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        Assert.That(queue.ActionList.OfType<UnloadWaitOrder>().Any(), Is.True);
        Assert.That(queue.ActionList.OfType<LotOfferAction>().Any(), Is.False);
        Assert.That(queue.ActionList.OfType<MarketExchangeAction>().Any(), Is.False);
        Assert.That(MarketBook.Stock(ship, iron), Is.EqualTo(IronUnits));
        Assert.That(MarketBook.Stock(ship, copper), Is.EqualTo(CopperUnits));
        if (!ship.TryGetDataBlob<GoalsDB>(out var goalsDB2)) throw new KeyNotFoundException(nameof(GoalsDB));
        var mine = goalsDB2.ActiveGoal!;
        Assert.That(mine.Type, Is.EqualTo(GoalType.MineAsteroids));
        Assert.That(mine.Status, Is.EqualTo(GoalStatus.Active));
        Assert.That(standing.Type, Is.EqualTo(GoalType.MineStanding));
        Assert.That(standing.Status, Is.EqualTo(GoalStatus.Active));
    }

    [Test]
    public void EmptyPurse_Waits_AndKeepsBothMinerals()
    {
        var (game, sol) = Place();
        var lode = Faction(game, CeresStart.MiningFactionName);
        var depotFaction = Faction(game, CeresStart.DepotFactionName);
        var fleet = Fleet(sol, lode.Id);
        var ship = Ship(sol, lode.Id);
        var depot = Depot(sol);
        if (!fleet.TryGetDataBlob<GoalsDB>(out var goalsDB)) throw new KeyNotFoundException(nameof(GoalsDB));
        var standing = goalsDB.ActiveGoal!;

        var (iron, copper) = LoadHold(lode, ship);
        BringAlongside(ship, depot);
        ReadyToSell(ship, standing);

        if (!depotFaction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var purse = factionInfoDB.Money;
        purse.AddExpense(ship.StarSysDateTime, TransactionCategory.Trade, "test", purse.GetCurrentFunds());
        // Multi-faction phase 0: the Earth blocs are trade partners too, so their purses are empty as well.
        foreach (var bloc in EarthBlocColonies(sol))
        {
            if (!bloc.TryGetDataBlob<NameDB>(out var blocNameDB)) throw new KeyNotFoundException(nameof(NameDB));
            if (!Faction(game, blocNameDB.DefaultName).TryGetDataBlob<FactionInfoDB>(out var factionInfoDB2)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var blocPurse = factionInfoDB2.Money;
            blocPurse.AddExpense(ship.StarSysDateTime, TransactionCategory.Trade, "test", blocPurse.GetCurrentFunds());
        }
        // Multi-faction phase 7a: Luna Concord has a trade purse for its food and water gap, so empty it too.
        if (!Faction(game, "Luna Concord").TryGetDataBlob<FactionInfoDB>(out var factionInfoDB3)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var lunaPurse = factionInfoDB3.Money;
        lunaPurse.AddExpense(ship.StarSysDateTime, TransactionCategory.Trade, "test", lunaPurse.GetCurrentFunds());

        AgentProcessor.RunAgentNow(ship);

        if (!ship.TryGetDataBlob<ActionQueueDB>(out var queue)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        Assert.That(queue.ActionList.OfType<UnloadWaitOrder>().Any(), Is.True);
        Assert.That(queue.ActionList.OfType<LotOfferAction>().Any(), Is.False);
        Assert.That(queue.ActionList.OfType<MarketExchangeAction>().Any(), Is.False);
        Assert.That(MarketBook.Stock(ship, iron), Is.EqualTo(IronUnits));
        Assert.That(MarketBook.Stock(ship, copper), Is.EqualTo(CopperUnits));
        if (!ship.TryGetDataBlob<GoalsDB>(out var goalsDB2)) throw new KeyNotFoundException(nameof(GoalsDB));
        var mine = goalsDB2.ActiveGoal!;
        Assert.That(mine.Type, Is.EqualTo(GoalType.MineAsteroids));
        Assert.That(mine.Status, Is.EqualTo(GoalStatus.Active));
        Assert.That(standing.Status, Is.EqualTo(GoalStatus.Active));
    }

    [Test]
    public void PlayerDepotInDebt_MakesNoLotOffer()
    {
        var (game, sol) = Place();
        var lode = Faction(game, CeresStart.MiningFactionName);
        var depotFaction = Faction(game, CeresStart.DepotFactionName);
        var ship = Ship(sol, lode.Id);
        var depot = Depot(sol);
        var (iron, copper) = LoadHold(lode, ship);
        BringAlongside(ship, depot);
        game.LocalHumanFactionId = depotFaction.Id;
        if (!depotFaction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var purse = factionInfoDB.Money;
        purse.AddExpense(ship.StarSysDateTime, TransactionCategory.Trade, "test", purse.GetCurrentFunds() + 1000);

        var action = LotOfferAction.Create(ship, depot.Id);
        Assert.That(action.IsValidCommand(game), Is.True);
        action.Execute(ship.StarSysDateTime);

        Assert.That(action.Details, Is.EqualTo(FactionSpending.FundsNegative));
        Assert.That(MarketBook.Stock(ship, iron), Is.EqualTo(IronUnits));
        Assert.That(MarketBook.Stock(ship, copper), Is.EqualTo(CopperUnits));
        Assert.That(purse.GetCurrentFunds(), Is.EqualTo(-1000));
    }

    [Test]
    public void PlayerSellerInDebt_IsStillPaidForTheLot()
    {
        var (game, sol) = Place();
        var lode = Faction(game, CeresStart.MiningFactionName);
        var fleet = Fleet(sol, lode.Id);
        var ship = Ship(sol, lode.Id);
        var depot = Depot(sol);
        if (!fleet.TryGetDataBlob<GoalsDB>(out var goalsDB)) throw new KeyNotFoundException(nameof(GoalsDB));
        var standing = goalsDB.ActiveGoal!;
        var (iron, copper) = LoadHold(lode, ship);
        BringAlongside(ship, depot);
        ReadyToSell(ship, standing);
        game.LocalHumanFactionId = lode.Id;
        if (!lode.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var money = factionInfoDB.Money;
        money.AddExpense(ship.StarSysDateTime, TransactionCategory.Trade, "test", money.GetCurrentFunds() + 1000);

        AgentProcessor.RunAgentNow(ship);

        decimal cost = (IronUnits + CopperUnits) * EnergyPriceOracle.LotPrice(game);
        Assert.That(MarketBook.Stock(ship, iron), Is.EqualTo(0));
        Assert.That(money.GetCurrentFunds(), Is.EqualTo(-1000 + cost), "income is never blocked");
    }

    [Test]
    public void OutOfRange_Moves_AndDoesNotTransfer()
    {
        var (game, sol) = Place();
        var lode = Faction(game, CeresStart.MiningFactionName);
        var depotFaction = Faction(game, CeresStart.DepotFactionName);
        var fleet = Fleet(sol, lode.Id);
        var ship = Ship(sol, lode.Id);
        var depot = Depot(sol);
        if (!fleet.TryGetDataBlob<GoalsDB>(out var goalsDB)) throw new KeyNotFoundException(nameof(GoalsDB));
        var standing = goalsDB.ActiveGoal!;

        var (iron, copper) = LoadHold(lode, ship);
        long fuelBefore = FuelUnits(ship, lode);
        if (!lode.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        decimal lodeBefore = factionInfoDB.Money.GetCurrentFunds();
        if (!depotFaction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB2)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        decimal purseBefore = factionInfoDB2.Money.GetCurrentFunds();
        // The spawn orbit is inside the spaceport range. Close it. The ship stays in Ceres's well,
        // so the move is an altitude change, not a warp.
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        cargoStorageDB.TransferRangeDv_mps = 100;
        if (!depot.TryGetDataBlob<CargoStorageDB>(out var depotCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        depotCargoStorageDB.TransferRangeDv_mps = 100;
        Assert.That(MarketExchangeAction.InRange(ship, depot), Is.False);
        ReadyToSell(ship, standing);

        AgentProcessor.RunAgentNow(ship);

        if (!ship.TryGetDataBlob<ActionQueueDB>(out var queue)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        if (!ship.TryGetDataBlob<GoalsDB>(out var goalsDB2)) throw new KeyNotFoundException(nameof(GoalsDB));
        var mine = goalsDB2.ActiveGoal!;
        Assert.That(mine.DestEntityId, Is.EqualTo(depot.Id));
        Assert.That(queue.ActionList.OfType<ChangeOrbitalAltitudeAction>().Any(), Is.True,
            string.Join(", ", queue.ActionList.Select(a => a.GetType().Name)));
        Assert.That(queue.ActionList.OfType<LotOfferAction>().Any(), Is.False);
        Assert.That(MarketBook.Stock(ship, iron), Is.EqualTo(IronUnits));
        Assert.That(MarketBook.Stock(ship, copper), Is.EqualTo(CopperUnits));
        Assert.That(FuelUnits(ship, lode), Is.EqualTo(fuelBefore));
        if (!lode.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB3)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(factionInfoDB3.Money.GetCurrentFunds(), Is.EqualTo(lodeBefore));
        if (!depotFaction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB4)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(factionInfoDB4.Money.GetCurrentFunds(), Is.EqualTo(purseBefore));
        Assert.That(mine.Status, Is.EqualTo(GoalStatus.Active));
        Assert.That(standing.Status, Is.EqualTo(GoalStatus.Active));
    }

    static (Mineral iron, Mineral copper) LoadHold(Entity lode, Entity ship)
    {
        if (!lode.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionInfoDB.Data;
        data.Unlock("iron");
        data.Unlock("copper");
        var iron = data.CargoGoods.GetMineral("iron");
        var copper = data.CargoGoods.GetMineral("copper");
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargo)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargo.AddCargoByUnit(iron, IronUnits), Is.EqualTo(IronUnits));
        Assert.That(cargo.AddCargoByUnit(copper, CopperUnits), Is.EqualTo(CopperUnits));
        return (iron, copper);
    }

    static long FuelUnits(Entity ship, Entity faction)
    {
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var fuel = factionFactionInfoDB.Data.CargoGoods.GetMaterial("methalox");
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargo)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        if (!cargo.TypeStores.TryGetValue(fuel.CargoTypeID, out var store))
            return 0;
        return store.CurrentStoreInUnits.TryGetValue(fuel.ID, out var units) ? units : 0;
    }

    static void FillGeneralStorage(Entity colony)
    {
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var colonyCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        colonyCargoStorageDB.TypeStores["general-storage"].FreeVolume = 0;
    }

    static HashSet<string> BookIds(Entity colony)
        => (colony.TryGetDataBlob<LogiBaseDB>(out var logiBaseDB) ? logiBaseDB : throw new KeyNotFoundException(nameof(LogiBaseDB))).Listings.Keys.ToHashSet();

    static HashSet<string> PolicyIds(Entity colony)
        => (colony.TryGetDataBlob<ColonyMarketPolicyDB>(out var colonyMarketPolicyDB) ? colonyMarketPolicyDB : throw new KeyNotFoundException(nameof(ColonyMarketPolicyDB))).Rows.Keys.ToHashSet();

    static void ReadyToSell(Entity ship, Goal standing)
    {
        // An Active goal with an empty queue is completed and never planned.
        var goal = new Goal(GoalType.MineAsteroids)
        {
            ParentGoalId = standing.Id,
            TargetEntityID = -1,
            Status = GoalStatus.Planning,
        };
        if (!ship.TryGetDataBlob<GoalsDB>(out var goals))
        {
            goals = new GoalsDB();
            ship.SetDataBlob(goals);
        }
        goals.GivenGoal = goal;
        goals.ActiveGoal = goal;
        if (ship.TryGetDataBlob<ActionQueueDB>(out var queue))
            queue.ActionList.Clear();
    }

    static void BringAlongside(Entity ship, Entity market)
    {
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var shipCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        shipCargoStorageDB.TransferRangeDv_mps = 1e9;
        if (!market.TryGetDataBlob<CargoStorageDB>(out var marketCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        marketCargoStorageDB.TransferRangeDv_mps = 1e9;
    }

    /// <summary>
    /// Parent the ship to the colony's body and open cargo range. A different parent is never in range.
    /// </summary>
    static void SitWith(Entity ship, Entity colony)
    {
        if (!colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        var planet = colonyInfoDB.PlanetEntity;
        if (!planet.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double radius = massVolumeDB.RadiusInM;
        if (!ship.TryGetDataBlob<PositionDB>(out var pos)) throw new KeyNotFoundException(nameof(PositionDB));
        pos.SetParent(planet);
        pos.RelativePosition = new Vector3(radius * 2, 0, 0);
        BringAlongside(ship, colony);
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

    static IEnumerable<Entity> EarthBlocColonies(StarSystem sol)
        => sol.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
            .Where(c => ((c.TryGetDataBlob<ColonyInfoDB>(out var cColonyInfoDB) ? cColonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity.TryGetDataBlob<NameDB>(out var planetEntityNameDB) ? planetEntityNameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == "Earth");

    static Entity Faction(Game game, string name)
        => game.Factions.Values.Single(f => (f.TryGetDataBlob<NameDB>(out var fNameDB) ? fNameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == name);

    static Entity Fleet(StarSystem sol, int factionId)
        => sol.GetAllEntitiesWithDataBlob<FleetDB>().Single(f => f.FactionOwnerID == factionId);

    static Entity Ship(StarSystem sol, int factionId)
        => sol.GetAllEntitiesWithDataBlob<ShipInfoDB>().Single(s => s.FactionOwnerID == factionId);

    static Entity Depot(StarSystem sol)
        => sol.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
            .Single(c => (c.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == CeresStart.DepotFactionName);
}
