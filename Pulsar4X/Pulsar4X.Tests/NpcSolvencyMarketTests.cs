using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Logistics;
using Pulsar4X.Names;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Verifies NPC economic solvency without credit cheating:
/// 1) NPC economies keep their running-cost wage reserve on ALL market buys (including non-demand water/inputs) and charters,
///    and cap single-pass bulk purchases so one good cannot drain the treasury in a day.
/// 2) Over a 2-year hands-off run in Early Tech and Warp Tech Start, NPC blocs and chartered companies stay solvent
///    and keep executing market trades.
/// 3) Unfunded bids are surfaced as "Buyer can't pay" in MarketGoodView / MarketTabUi and "Buyer lacks funds." in TrySealMarket.
/// </summary>
[TestFixture]
[NonParallelizable]
public class NpcSolvencyMarketTests
{
    const string EarlyTech = "Pulsar4x.Scenario.EarlyTech";
    const string WarpTech = "Pulsar4x.Scenario.WarpTechStart";

    static (Game game, StarSystem sol) Boot(string scenario, int seed = 12345)
    {
        var created = GameSetup.NewFromScenario("Data", scenario, seed);
        var game = created.Game;
        game.Settings.EnforceSingleThread = true;
        created.System.IncrementExternalObserver(priority: true);
        return (game, created.System);
    }

    static Entity ColonyNamed(Game game, string name)
        => game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .Single(c => c.TryGetDataBlob<NameDB>(out var n) && n.DefaultName == name);

    static FactionInfoDB InfoOf(Entity colony)
        => colony.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var info) ? info : throw new KeyNotFoundException();

    [Test]
    public void ClearSameBody_NonDemandBulkBuy_KeepsWageReserve_AndCapsSinglePassSpend()
    {
        var (game, _) = Boot(EarlyTech);
        var buyer = ColonyNamed(game, "Euro Consortium");
        var seller = ColonyNamed(game, "Americas Compact");
        var buyerInfo = InfoOf(buyer);
        var sellerInfo = InfoOf(seller);
        var iron = sellerInfo.Data.CargoGoods.GetAny("iron")!;

        // Ensure buyer has room and seller has 500k sellable iron at $100/unit ($50M total).
        Assert.That(buyer.TryGetDataBlob<CargoStorageDB>(out var buyerStore), Is.True);
        long buyerIron = buyerStore!.GetUnitsStored(iron, false);
        if (buyerIron > 0)
            buyerStore!.RemoveCargoByUnit(iron, Math.Min(buyerIron, 500_000));
        Assert.That(seller.TryGetDataBlob<CargoStorageDB>(out var sellerStore), Is.True);
        sellerStore!.AddCargoByUnit(iron, 500_000);
        if (seller.TryGetDataBlob<LogiBaseDB>(out var sellerBook))
            sellerBook.Capacity = Math.Max(sellerBook.Capacity, sellerBook.Listings.Count + 1);
        Assert.That(MarketBook.SetListing(seller, new MarketListing
        {
            CargoId = iron.UniqueID,
            SellQuantity = 500_000,
            Ask = 100m,
        }), Is.True);

        decimal reserve = BlocDemand.ReserveFor(buyer);
        Assert.That(reserve, Is.GreaterThan(0m));
        // Give buyer reserve + 20M spare funds.
        decimal targetFunds = reserve + 20_000_000m;
        decimal delta = targetFunds - buyerInfo.Money.GetCurrentFunds();
        if (delta > 0)
            buyerInfo.Money.AddIncome(buyer.StarSysDateTime, TransactionCategory.Trade, "test seed", delta);
        else if (delta < 0)
            buyerInfo.Money.AddExpense(buyer.StarSysDateTime, TransactionCategory.Trade, "test trim", -delta);

        // Non-demand (demand: false) bulk want exceeding total funds (500k units at $100 = $50M).
        long bought = BlocDemand.ClearSameBody(buyer, new[] { (iron.UniqueID, 500_000L, 100m, false) });

        decimal fundsAfter = buyerInfo.Money.GetCurrentFunds();
        Assert.That(bought, Is.GreaterThan(0), "buyer still fills part of its order from spare funds");
        decimal spent = targetFunds - fundsAfter;
        Assert.That(spent, Is.GreaterThan(0m).And.LessThanOrEqualTo(5_000_000m), "single pass spend is capped to 25% of spare funds ($5M)");
        Assert.That(fundsAfter, Is.GreaterThanOrEqualTo(reserve), "non-demand buy must never dip into wage reserve");
    }

    [Test]
    public void FactionSpawner_DoesNotCharter_WhenSponsorLacksSpareFundsAboveReserve()
    {
        var (game, sol) = Boot(WarpTech);
        var sponsor = ColonyNamed(game, "Americas Compact");
        var info = InfoOf(sponsor);
        decimal reserve = BlocDemand.ReserveFor(sponsor);
        Assert.That(reserve, Is.GreaterThan(0m));

        // Leave sponsor above SeedFunds (5M) in raw cash, but below reserve + SeedFunds.
        decimal target = reserve + FactionSpawner.SeedFunds - 100_000m;
        decimal trim = info.Money.GetCurrentFunds() - target;
        if (trim > 0)
            info.Money.AddExpense(sponsor.StarSysDateTime, TransactionCategory.Trade, "test trim", trim);

        Assert.That(info.Money.GetCurrentFunds(), Is.GreaterThan(FactionSpawner.SeedFunds));
        var chartered = FactionSpawner.TrySpawn(game, sol, "iron", sponsor, sponsor.StarSysDateTime);
        Assert.That(chartered, Is.Null, "chartering must not spend a bloc's running-cost wage reserve");
    }

    [Test]
    public void UnfundedBuyer_FlaggedInMarketView_MarketTabUi_AndTrySealMarket()
    {
        var (game, _) = Boot(EarlyTech);
        var buyer = ColonyNamed(game, "Americas Compact");
        var seller = ColonyNamed(game, "Euro Consortium");
        var buyerInfo = InfoOf(buyer);
        var sellerInfo = InfoOf(seller);
        var iron = sellerInfo.Data.CargoGoods.GetAny("iron")!;

        // Drain buyer funds to $0 while leaving an open bid for iron at $10.
        decimal current = buyerInfo.Money.GetCurrentFunds();
        if (current > 0)
            buyerInfo.Money.AddExpense(buyer.StarSysDateTime, TransactionCategory.Trade, "test drain", current);
        MarketBook.SetListing(buyer, new MarketListing
        {
            CargoId = iron.UniqueID,
            BuyQuantity = 1_000,
            Bid = 10m,
        });
        seller.TryGetDataBlob<CargoStorageDB>(out var sellerStore);
        sellerStore!.AddCargoByUnit(iron, 5_000);

        // 1) GameProjector flags BuyerCantPay on MarketGoodView
        var projector = new GameProjector(game);
        var marketView = projector.ProjectEntity(buyer, seller.FactionOwnerID)!.GetView<MarketView>()!;
        var goodView = marketView.Goods.Single(g => g.CargoId == iron.UniqueID);
        Assert.That(goodView.BuyerCantPay, Is.True);

        // 2) MarketTabUi surfaces "Buyer can't pay"
        Assert.That(MarketTabUi.BidStatusNote(goodView), Is.EqualTo(MarketTabUi.BuyerCantPayLabel));
        Assert.That(MarketTabUi.ListingSummary(goodView, CultureInfo.InvariantCulture), Does.Contain("buyer can't pay"));

        // 3) TrySealMarket reports "Buyer lacks funds." instead of silent "Nothing to buy."
        bool ok = ShipmentBook.TrySealMarket(buyer, seller, fillBid: true,
            new List<(ICargoable, long)> { (iron, 100) }, 0m, out _, out string reason);
        Assert.That(ok, Is.False);
        Assert.That(reason, Is.EqualTo("Buyer lacks funds."));

        // 4) Once buyer has funds again, BuyerCantPay clears
        buyerInfo.Money.AddIncome(buyer.StarSysDateTime, TransactionCategory.Trade, "test refund", 50_000m);
        var refreshed = projector.ProjectEntity(buyer, seller.FactionOwnerID)!.GetView<MarketView>()!
            .Goods.Single(g => g.CargoId == iron.UniqueID);
        Assert.That(refreshed.BuyerCantPay, Is.False);
        Assert.That(MarketTabUi.BidStatusNote(refreshed), Is.Null);
    }

    [Test, Timeout(300_000)]
    public void EarlyTech_TwoYears_AllNpcEconomiesStaySolvent_AndKeepTrading()
    {
        AssertMultiYearSolvency(EarlyTech, 12345, months: 24);
    }

    [Test, Timeout(600_000)]
    public void WarpTechStart_TwoYears_AllNpcEconomiesStaySolvent_AndKeepTrading()
    {
        AssertMultiYearSolvency(WarpTech, 12345, months: 24);
    }

    static void AssertMultiYearSolvency(string scenario, int seed, int months)
    {
        var (game, _) = Boot(scenario, seed);
        var start = game.TimePulse.GameGlobalDateTime;

        for (int m = 1; m <= months; m++)
        {
            game.TimePulse.TimeStep(start.AddMonths(m));
            Assert.That(game.TimePulse.LastFault, Is.Null, game.TimePulse.LastFault?.Report);
        }

        int npcCount = 0;
        int totalSecondYearTrades = 0;
        DateTime year2Start = start.AddMonths(12);
        TestContext.Out.WriteLine($"=== {scenario} after {months} months ({game.TimePulse.GameGlobalDateTime:yyyy-MM-dd}) ===");
        foreach (var (fid, f) in game.Factions.OrderBy(k => k.Key))
        {
            if (!f.TryGetDataBlob<FactionInfoDB>(out var info) || !info.NpcEconomy)
                continue;
            npcCount++;
            string name = f.TryGetDataBlob<NameDB>(out var nd) ? nd.DefaultName : fid.ToString();
            decimal funds = info.Money.GetCurrentFunds();
            decimal running = FactionSpending.MonthlyRunningCosts(game, fid);
            long pop = FactionSpending.Residents(info);
            decimal tax = pop * FactionSpending.TaxPerPersonPerMonth(game, info);
            var txns = info.Money.GetAllTransactions();
            int y2Trades = txns.Count(t => t.Category == TransactionCategory.Trade && t.Date >= year2Start);
            totalSecondYearTrades += y2Trades;
            decimal tradeIn = txns.Where(t => t.Category == TransactionCategory.Trade && t.Amount > 0).Sum(t => t.Amount);
            decimal tradeOut = txns.Where(t => t.Category == TransactionCategory.Trade && t.Amount < 0).Sum(t => t.Amount);
            TestContext.Out.WriteLine(
                $"  {name,-26} funds={funds,12:N0} run={running,9:N0}/mo tax={tax,9:N0}/mo tradeIn={tradeIn,11:N0} tradeOut={tradeOut,11:N0} y2Trades={y2Trades}");
            Assert.That(funds, Is.GreaterThan(0m), $"{scenario}: {name} went insolvent ({funds:N0}) by month {months}");
        }

        Assert.That(npcCount, Is.GreaterThanOrEqualTo(4), "expected NPC blocs/colonies");
        Assert.That(totalSecondYearTrades, Is.GreaterThan(0), $"{scenario}: NPC market trades should keep settling in year 2");
    }
}
