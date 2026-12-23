using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Logistics;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// NPC trade fixes (27 Nov 2026): a daily market pass, a reorder point with a minimum lot, a shortage flag with a band,
/// no sales at an ask of 0, one ledger row per day, item, counterparty and direction, and bloc output of food and
/// stainless steel.
/// </summary>
[TestFixture]
public class NpcTradeFixesTests
{
    const string WarpTechStart = "Pulsar4x.Scenario.WarpTechStart";

    Game _game = null!;
    Entity _player = null!;
    Entity _company = null!;

    [SetUp]
    public void SetUp()
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), WarpTechStart);
        var request = GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345678);
        var result = GameLifecycle.CreateGameCore(store, request);
        Assert.That(result, Is.Not.Null);
        (_game, _player) = (result!.Value.game, result.Value.faction);
        _game.Settings.EnforceSingleThread = true;
        _company = Colonies().Single(c => c.FactionOwnerID == _player.Id
            && ((c.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == "Earth");
    }

    List<Entity> Colonies() => _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).ToList();
    Entity Named(string name) => Colonies().Single(c => (c.TryGetDataBlob<NameDB>(out var cNameDB) ? cNameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == name);
    static FactionInfoDB Info(Entity colony) => colony.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB));
    static ICargoable Good(Entity colony, string id) => Info(colony).Data.CargoGoods.GetAny(id)!;
    static MarketPolicyRow Row(Entity colony, string id) => (colony.TryGetDataBlob<ColonyMarketPolicyDB>(out var colonyMarketPolicyDB) ? colonyMarketPolicyDB : throw new KeyNotFoundException(nameof(ColonyMarketPolicyDB))).Rows[id];
    static long Units(Entity colony, string id) => MarketBook.Stock(colony, Good(colony, id));
    decimal Ask(Entity colony, string id) => EnergyPricing.SeedAsk(_game, Info(colony).Data, id);

    static void SetStock(Entity colony, string id, long units)
    {
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var db)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        var good = Good(colony, id);
        long now = db.GetUnitsStored(good, false);
        if (now > units) db.RemoveCargoByUnit(good, now - units);
        else if (now < units) db.AddCargoByUnit(good, units - now);
        Assert.That(db.GetUnitsStored(good, false), Is.EqualTo(units), id);
    }

    static void Pass(Entity colony) => AgentProcessor.AssignGoal(colony, new Goal(GoalType.OfferStock));

    /// <summary>The company offers <paramref name="units"/> iron at <paramref name="ask"/> on Earth.</summary>
    void CompanySellsIron(long units, decimal ask)
    {
        SetStock(_company, "iron", units);
        if (!_company.TryGetDataBlob<ColonyMarketPolicyDB>(out var companyColonyMarketPolicyDB)) throw new KeyNotFoundException(nameof(ColonyMarketPolicyDB));
        companyColonyMarketPolicyDB.Rows["iron"] = new MarketPolicyRow { CargoId = "iron", Ask = Math.Max(ask, 0.01m) };
        Pass(_company);
        Assert.That(MarketBook.SetListing(_company, new MarketListing { CargoId = "iron", SellQuantity = units, Ask = ask }), Is.True);
    }

    [Test]
    public void Fix1_TheColonyMarketGoals_PassOnceADay()
    {
        var spc = Named("Sino-Pacific Coalition");
        Assert.That(CommanderSkills.ColonyMarketInterval, Is.EqualTo(TimeSpan.FromDays(1)));
        Assert.That(CommanderSkills.ColonyRecheckInterval(spc, new Goal(GoalType.OfferStock)), Is.EqualTo(TimeSpan.FromDays(1)));
        Assert.That(CommanderSkills.ColonyRecheckInterval(spc, new Goal(GoalType.RunMarket)), Is.EqualTo(TimeSpan.FromDays(1)));
        Assert.That(CommanderSkills.ColonyRecheckInterval(spc, new Goal(GoalType.RunIndustry)), Is.EqualTo(CommanderSkills.RecheckInterval(spc)),
            "other colony goals keep their recheck");
    }

    [Test]
    public void Fix1_ADemandRowBuysOnlyBelowItsReorderPoint_ThenBackUpToMin()
    {
        var spc = Named("Sino-Pacific Coalition");
        var row = Row(spc, "iron");
        Assert.That((row.Min, row.UsePerDay), Is.EqualTo((150_000L, 5_000.0)));
        Assert.That(BlocDemand.ReorderPoint(row, row.Min), Is.EqualTo(115_000), "Min less 7 days of use");
        var t0 = spc.StarSysDateTime;
        CompanySellsIron(100_000, 1m);

        SetStock(spc, "iron", 120_000);
        row.LastConsumption(spc, t0);
        Pass(spc);
        Assert.That(Units(spc, "iron"), Is.EqualTo(120_000), "6 days below Min: no buy yet");
        Assert.That(Units(_company, "iron"), Is.EqualTo(100_000));
        Assert.That(row.ShortSince, Is.Null, "not short above the reorder point");

        SetStock(spc, "iron", 110_000);
        Pass(spc);
        Assert.That(Units(spc, "iron"), Is.EqualTo(150_000), "below the reorder point: back up to Min in one lot");
        Assert.That(Units(_company, "iron"), Is.EqualTo(60_000));
        Assert.That(row.ShortSince, Is.Null, "the refill cleared the shortage flag");
        var trades = Info(_company).Money.GetTransactionsByCategory(TransactionCategory.Trade).Where(t => t.Description.StartsWith("same-body iron")).ToList();
        Assert.That(trades.Select(t => (t.Amount, t.Count)), Is.EqualTo(new[] { (40_000m, 1) }), "one trade, one ledger row");
    }

    [Test]
    public void Fix1_TheReorderLot_IsAtLeastADaysUseOr1000Credits()
    {
        var row = new MarketPolicyRow { CargoId = "x", Min = 1_000, UsePerDay = 10, BidFactor = 0.75 };
        Assert.That(BlocDemand.ReorderPoint(row, 1_000), Is.EqualTo(930));
        Assert.That(BlocDemand.ReorderUnits(row, 1_000, 950, 2m), Is.EqualTo(0), "above the reorder point");
        Assert.That(BlocDemand.ReorderUnits(row, 1_000, 900, 2m), Is.EqualTo(500), "1,000 cr at 2 cr a unit beats the 100 short");
        Assert.That(BlocDemand.ReorderUnits(row, 1_000, 900, 100m), Is.EqualTo(100), "the shortfall when it is the larger");
        Assert.That(BlocDemand.ReorderPoint(new MarketPolicyRow { UsePerDay = 100 }, 100), Is.EqualTo(50), "the band is at most half of Min");
        var noUse = new MarketPolicyRow { CargoId = "x", Bid = 1m };
        Assert.That(BlocDemand.ReorderUnits(noUse, 1_000, 999, 1m), Is.EqualTo(1), "a row without use buys any shortfall, as before");
    }

    [Test]
    public void Fix2_TheShortageFlag_SetsBelowTheReorderPoint_AndClearsBackAtMin()
    {
        var spc = Named("Sino-Pacific Coalition");
        var row = Row(spc, "iron");
        var t0 = spc.StarSysDateTime;
        decimal ask = Ask(spc, "iron");
        decimal Base = Math.Round(ask * 0.75m, 2, MidpointRounding.AwayFromZero);

        BlocDemand.NoteShortage(row, 140_000, t0);
        Assert.That(row.ShortSince, Is.Null, "inside the band");
        BlocDemand.NoteShortage(row, 100_000, t0);
        Assert.That(row.ShortSince, Is.EqualTo(t0));
        BlocDemand.NoteShortage(row, 140_000, t0.AddDays(1));
        Assert.That(row.ShortSince, Is.EqualTo(t0), "stays set until stock is back at Min");
        BlocDemand.NoteShortage(row, 150_000, t0.AddDays(2));
        Assert.That(row.ShortSince, Is.Null);

        // Supplied (the burn leaves it inside the band): the bid stays the normal one.
        SetStock(spc, "iron", 150_000);
        row.LastConsumption(spc, t0);
        BlocDemand.Run(spc, t0.AddDays(1));
        Assert.That((Units(spc, "iron"), row.ShortSince, row.Bid), Is.EqualTo((145_000L, (DateTime?)null, Base)));
    }

    [Test]
    public void Fix2_AShortRowBidsAtLeastTheSeedAsk_RampsToDouble_AndIsNormalWhenSupplied()
    {
        var t0 = new DateTime(2050, 1, 1);
        var row = new MarketPolicyRow { CargoId = "x", Min = 1_000, UsePerDay = 10, BidFactor = 0.75 };
        Assert.That(BlocDemand.Premium(row, t0), Is.EqualTo(1), "supplied: 0.75 x ask");
        row.ShortSince = t0;
        Assert.That(BlocDemand.Premium(row, t0) * row.BidFactor, Is.EqualTo(1).Within(1e-12), "short: the seed ask at once");
        Assert.That(BlocDemand.Premium(row, t0.AddDays(29)) * row.BidFactor, Is.EqualTo(1).Within(1e-12), "the floor holds until the ramp passes it (30 days)");
        Assert.That(BlocDemand.Premium(row, t0.AddDays(45)), Is.EqualTo(1.5).Within(1e-12));
        Assert.That(BlocDemand.Premium(row, t0.AddDays(500)), Is.EqualTo(2).Within(1e-12), "caps at double");
        Assert.That(BlocDemand.Premium(new MarketPolicyRow { ShortSince = t0, BidFactor = 0 }, t0), Is.EqualTo(1), "no bid factor: the ramp only");

        // In a pass: a short row's bid is the seed ask, and it returns to 0.75 x ask once supplied.
        var spc = Named("Sino-Pacific Coalition");
        var iron = Row(spc, "iron");
        decimal ask = Ask(spc, "iron");
        SetStock(spc, "iron", 0);
        iron.LastConsumption(spc, spc.StarSysDateTime);
        BlocDemand.Run(spc, spc.StarSysDateTime);
        Assert.That(iron.Bid, Is.EqualTo(ask));
        SetStock(spc, "iron", iron.Min);
        BlocDemand.Run(spc, spc.StarSysDateTime);
        Assert.That(iron.Bid, Is.EqualTo(Math.Round(ask * 0.75m, 2, MidpointRounding.AwayFromZero)));
    }

    /// <summary>Withdraws every colony's sell listing for the item, so nothing fills a bid in the test.</summary>
    void NoSellers(string cargoId)
    {
        foreach (var c in Colonies().Where(c => c.HasDataBlob<LogiBaseDB>()))
            if (MarketBook.TryGet(c, cargoId, out var l) && l.SellQuantity > 0)
                MarketBook.RemoveListing(c, cargoId);
    }

    [Test]
    public void Fix1_TheBuyListing_AlsoWaitsForTheReorderPoint_ThenBidsTheReorderLot()
    {
        var spc = Named("Sino-Pacific Coalition");
        var row = Row(spc, "iron");
        var t0 = spc.StarSysDateTime;
        NoSellers("iron");
        SetStock(spc, "iron", 120_000);
        row.LastConsumption(spc, t0);
        Pass(spc);
        Assert.That(!MarketBook.TryGet(spc, "iron", out var mid) || mid.BuyQuantity == 0, Is.True, "inside the band: no bid");

        SetStock(spc, "iron", 110_000);
        NoSellers("iron");
        Pass(spc);
        Assert.That(MarketBook.TryGet(spc, "iron", out var low), Is.True);
        Assert.That(low.BuyQuantity, Is.EqualTo(BlocDemand.ReorderUnits(row, row.Min, 110_000, row.Bid)).And.EqualTo(40_000),
            "below the reorder point: back up to Min");
    }

    [Test]
    public void P2_AWarehouseHeldPart_IsPricedFromItsBuildCost_SoItLists()
    {
        var spc = Named("Sino-Pacific Coalition");
        var info = Info(spc);
        var design = info.ComponentDesigns.Values.OrderBy(d => d.UniqueID, StringComparer.Ordinal)
            .First(d => info.Data.CargoGoods.Contains(d.UniqueID) && EnergyPricing.SeedAsk(_game, info, d.UniqueID) > 0);
        Assert.That(EnergyPricing.SeedAsk(_game, info.Data, design.UniqueID), Is.EqualTo(0m), "the goods-only seed ask has no price for a part");
        decimal ask = EnergyPricing.SeedAsk(_game, info, design.UniqueID);

        if (!spc.TryGetDataBlob<ColonyMarketPolicyDB>(out var policy)) throw new KeyNotFoundException(nameof(ColonyMarketPolicyDB));
        policy.Rows.Remove(design.UniqueID);
        StockRules.WriteAdminRule(spc, design.UniqueID, null, null, null, 0);
        StockRules.AddSellRows(spc, policy);
        Assert.That(policy.Rows[design.UniqueID].Ask, Is.EqualTo(ask).And.GreaterThan(0));

        policy.Rows[design.UniqueID].Ask = 0;   // a row from before parts had a price
        StockRules.AddSellRows(spc, policy);
        Assert.That(policy.Rows[design.UniqueID].Ask, Is.EqualTo(ask), "repaired");
    }

    [Test]
    public void P3_TheLedgerView_ShowsHowManyTradesARowSums()
    {
        var money = Info(_company).Money;
        var day = _company.StarSysDateTime;
        money.AddIncome(day, TransactionCategory.Trade, "same-body test-good 99", 10m);
        money.AddIncome(day, TransactionCategory.Trade, "same-body test-good 99", 5m);
        var faction = new Pulsar4X.Engine.Api.GameProjector(_game).ProjectFaction(_player.Id)!;
        var row = faction.Transactions.Single(t => t.Description == "same-body test-good 99");
        Assert.That((row.Amount, row.Count), Is.EqualTo((15m, 2)));
        Assert.That(faction.Transactions.Where(t => t.Category != "Trade").All(t => t.Count == 1), Is.True);
    }

    [Test]
    public void Fix3_NothingSellsAtAnAskOfZero()
    {
        var spc = Named("Sino-Pacific Coalition");
        var t0 = spc.StarSysDateTime;
        CompanySellsIron(50_000, 0m);
        // The company is the only iron seller (a short bloc bids the seed ask, which a bloc pile would fill).
        foreach (var c in Colonies().Where(c => c != _company && c.HasDataBlob<LogiBaseDB>()))
            if (MarketBook.TryGet(c, "iron", out var other) && other.SellQuantity > 0)
                MarketBook.RemoveListing(c, "iron");
        SetStock(spc, "iron", 0);
        Row(spc, "iron").LastConsumption(spc, t0);
        Pass(spc);
        Assert.That(Units(_company, "iron"), Is.EqualTo(50_000), "an ask of 0 is not cleared");
        Assert.That(Units(spc, "iron"), Is.EqualTo(0));

        // A row at ask 0 posts no sale.
        if (!_company.TryGetDataBlob<ColonyMarketPolicyDB>(out var colonyMarketPolicyDB)) throw new KeyNotFoundException(nameof(ColonyMarketPolicyDB));
        colonyMarketPolicyDB.Rows["iron"].Ask = 0m;
        MarketBook.RemoveListing(_company, "iron");
        Pass(_company);
        Assert.That(!MarketBook.TryGet(_company, "iron", out var listing) || listing.SellQuantity == 0, Is.True);
    }

    [Test]
    public void Fix3_RefiningRowsAskTheSeedAsk_AndAnOldSavesAskZeroRowIsRepaired()
    {
        var spc = Named("Sino-Pacific Coalition");
        if (!spc.TryGetDataBlob<ColonyMarketPolicyDB>(out var policy)) throw new KeyNotFoundException(nameof(ColonyMarketPolicyDB));
        policy.Rows["aluminium"] = new MarketPolicyRow { CargoId = "aluminium", Max = 10 };   // the old refining row shape
        Assert.That(OfferStockPlan.PriceRefiningRows(spc), Is.EqualTo(1));
        Assert.That(policy.Rows["aluminium"].Ask, Is.EqualTo(Ask(spc, "aluminium")).And.GreaterThan(0));
        Assert.That(OfferStockPlan.PriceRefiningRows(spc), Is.EqualTo(0), "once");
    }

    [Test]
    public void Fix4_TradeRows_CombinePerDayItemCounterpartyAndDirection()
    {
        var ledger = new Ledger();
        var day = new DateTime(2050, 1, 1, 6, 0, 0);
        ledger.AddIncome(day, TransactionCategory.Trade, "same-body iron 7", 10m);
        ledger.AddIncome(day.AddHours(5), TransactionCategory.Trade, "same-body iron 7", 15m);
        ledger.AddExpense(day.AddHours(6), TransactionCategory.Trade, "same-body iron 7", 4m);     // the other direction
        ledger.AddIncome(day.AddHours(7), TransactionCategory.Trade, "same-body food 7", 3m);      // another item
        ledger.AddIncome(day.AddHours(8), TransactionCategory.Wages, "same-body iron 7", 1m);      // not a trade
        ledger.AddIncome(day.AddDays(1), TransactionCategory.Trade, "same-body iron 7", 20m);      // the next day

        var rows = ledger.GetAllTransactions();
        Assert.That(rows, Has.Count.EqualTo(5));
        var merged = rows.Single(t => t.Date == day);
        Assert.That((merged.Amount, merged.Count), Is.EqualTo((25m, 2)), "keeps the first fill's time");
        Assert.That(ledger.GetCurrentFunds(), Is.EqualTo(10m + 15m - 4m + 3m + 1m + 20m));

        var old = Newtonsoft.Json.JsonConvert.DeserializeObject<Transaction>(
            @"{ ""Date"": ""2050-01-01T00:00:00"", ""Category"": 2, ""Description"": ""same-body iron 7"", ""Amount"": 5 }")!;
        Assert.That(old.Count, Is.EqualTo(1), "an older save's row is one trade");
    }

    [Test]
    public void Fix5_TheBlocsMakeFoodAndStainless_AndAnOldSaveGetsTheOutput()
    {
        var amc = Named("Americas Compact");
        var spc = Named("Sino-Pacific Coalition");
        Assert.That(Row(amc, "food").OutputPerDayPerMillion, Is.EqualTo(6000));
        Assert.That(Row(spc, "stainless-steel").OutputPerDayPerMillion, Is.EqualTo(2500));

        // An older save seeded the rows without output: the load step gives them the data's output, once.
        foreach (var (colony, id) in new[] { (amc, "food"), (spc, "stainless-steel") })
            (Row(colony, id).OutputPerDay, Row(colony, id).OutputPerDayPerMillion) = (0, 0);
        Assert.That(BlocProductionMigration.Apply(amc) + BlocProductionMigration.Apply(spc), Is.EqualTo(2));
        Assert.That(Row(amc, "food").OutputPerDayPerMillion, Is.EqualTo(6000));
        Assert.That(BlocProductionMigration.Apply(amc), Is.EqualTo(0));
        Assert.That(BlocProductionMigration.Apply(_company), Is.EqualTo(0), "never the player's colonies");

        // Farms grow food, so the warehouse admin keeps no make target for it: the output is sold, not held back.
        // The admin sizes food like any output good: Make (where farms and output stop) above Sell, so it is sold.
        ManageWarehousePlan.Run(amc, amc.StarSysDateTime, force: true);
        Assert.That(StockRules.Get(amc, "food")!.Min, Is.GreaterThan(StockRules.Get(amc, "food")!.Max), "food: Make above Sell");
        ManageWarehousePlan.Run(spc, spc.StarSysDateTime, force: true);
        Assert.That(StockRules.Get(spc, "stainless-steel")?.Min, Is.GreaterThan(0), "a refined good keeps its runway");

        // Ten days of output go to stock.
        double perDay = BlocDemand.LiveOutputPerDay(Row(spc, "stainless-steel"), spc);
        Assert.That(perDay, Is.GreaterThan(0));
        SetStock(spc, "stainless-steel", 0);
        var t0 = spc.StarSysDateTime;
        Row(spc, "iron").LastConsumption(spc, t0);
        BlocDemand.Run(spc, t0.AddDays(10));
        Assert.That(Units(spc, "stainless-steel"), Is.EqualTo((long)Math.Floor(perDay * 10)).Within(1));
    }

    // --- Make-level output: a bloc's output stops at its rule's Make (IndustryMin), as a player colony's industry. ---

    /// <summary>Runs <paramref name="days"/> days of the colony's bloc output and use.</summary>
    static void RunDays(Entity colony, MarketPolicyRow anyRow, int days)
    {
        var t0 = colony.StarSysDateTime;
        anyRow.LastConsumption(colony, t0);
        BlocDemand.Run(colony, t0.AddDays(days));
    }

    static double SteelPerDay(Entity spc) => BlocDemand.LiveOutputPerDay(Row(spc, "stainless-steel"), spc);

    [Test]
    public void Produce_StopsAtTheRulesMake_AndARuleWithNoMakeMakesNothing()
    {
        var spc = Named("Sino-Pacific Coalition");
        StockRules.WriteAdminRule(spc, "stainless-steel", null, 50_000, null, 20_000);
        SetStock(spc, "stainless-steel", 50_000 - 10);
        RunDays(spc, Row(spc, "iron"), 10);
        Assert.That(Units(spc, "stainless-steel"), Is.EqualTo(50_000), "stops at Make");

        StockRules.WriteAdminRule(spc, "stainless-steel", null, null, null, 20_000);
        SetStock(spc, "stainless-steel", 0);
        RunDays(spc, Row(spc, "iron"), 10);
        Assert.That(Units(spc, "stainless-steel"), Is.EqualTo(0), "a rule with no Make: nothing is made (as a player's industry)");
    }

    [Test]
    public void Produce_WithNoRule_KeepsThe90DayHold()
    {
        var spc = Named("Sino-Pacific Coalition");
        StockRules.Clear(spc, "stainless-steel");
        Assert.That(StockRules.Get(spc, "stainless-steel"), Is.Null);
        long hold = (long)Math.Ceiling(BlocDemand.PremiumDays * SteelPerDay(spc));
        SetStock(spc, "stainless-steel", hold - 10);
        RunDays(spc, Row(spc, "iron"), 10);
        Assert.That(Units(spc, "stainless-steel"), Is.EqualTo(hold));
    }

    [Test]
    public void Admin_SetsMake75DaysAndSell30Days_AndTheBandBetweenIsSold()
    {
        var spc = Named("Sino-Pacific Coalition");
        double perDay = SteelPerDay(spc);
        long make = (long)Math.Ceiling(perDay * ManageWarehousePlan.OutputMakeDays);
        long sell = (long)Math.Ceiling(perDay * ManageWarehousePlan.RunwayDays);

        ManageWarehousePlan.Run(spc, spc.StarSysDateTime, force: true);
        var rule = StockRules.Get(spc, "stainless-steel")!;
        Assert.That(rule.AdminSet, Is.True);
        Assert.That((rule.Min, rule.Max, rule.IndustryMax), Is.EqualTo(((long?)make, (long?)sell, (long?)null)), "Make 75 days, Sell 30 days, no IndustryMax");
        Assert.That(StockRules.RangeRefusal(spc, "stainless-steel", rule.MarketMin, rule.Min, rule.IndustryMax, rule.Max), Is.Null, "Make above Sell is a valid rule");
        Assert.That(ManageWarehousePlan.Run(spc, spc.StarSysDateTime, force: true), Is.EqualTo(0), "a second pass changes nothing");

        // Made up to Make; the market sells what is above Sell.
        SetStock(spc, "stainless-steel", make - 10);
        RunDays(spc, Row(spc, "iron"), 10);
        Assert.That(Units(spc, "stainless-steel"), Is.EqualTo(make));
        Assert.That(StockRules.SellHold(spc, "stainless-steel", 0, true), Is.EqualTo(sell), "Make is not held back");
        Pass(spc);
        Assert.That(MarketBook.TryGet(spc, "stainless-steel", out var listing), Is.True);
        Assert.That(listing.SellQuantity, Is.EqualTo(make - sell));
    }

    [Test]
    public void Admin_LeavesAPlayerRuleAlone_AndTheOutputStopsAtThePlayersMake()
    {
        var spc = Named("Sino-Pacific Coalition");
        Assert.That(StockRules.SetRange(spc, "stainless-steel", null, 5_000, null, null), Is.Null);
        ManageWarehousePlan.Run(spc, spc.StarSysDateTime, force: true);
        var rule = StockRules.Get(spc, "stainless-steel")!;
        Assert.That(rule.AdminSet, Is.False);
        Assert.That((rule.MarketMin, rule.Min, rule.IndustryMax, rule.Max), Is.EqualTo(((long?)null, (long?)5_000, (long?)null, (long?)null)));

        SetStock(spc, "stainless-steel", 0);
        RunDays(spc, Row(spc, "iron"), 10);
        Assert.That(Units(spc, "stainless-steel"), Is.EqualTo(5_000), "the player's Make");
    }

    [Test]
    public void APlayerEdit_AfterTheAdminSetMakeAboveSell_Works()
    {
        var spc = Named("Sino-Pacific Coalition");
        ManageWarehousePlan.Run(spc, spc.StarSysDateTime, force: true);
        var admin = StockRules.Get(spc, "stainless-steel")!.Copy();
        Assert.That(admin.Min, Is.GreaterThan(admin.Max), "Make above Sell");

        // The two-bound edit carries the other bounds forward (no IndustryMax on a good): accepted, now the player's.
        Assert.That(StockRules.Set(spc, "stainless-steel", admin.Min - 1000, admin.Max - 1000), Is.Null);
        var rule = StockRules.Get(spc, "stainless-steel")!;
        Assert.That((rule.AdminSet, rule.Min, rule.Max, rule.IndustryMax), Is.EqualTo((false, admin.Min - 1000, admin.Max - 1000, (long?)null)));
        Assert.That(StockRules.SetRange(spc, "stainless-steel", rule.MarketMin, rule.Min, null, rule.Max), Is.Null, "the full edit too");
        Assert.That(ManageWarehousePlan.Run(spc, spc.StarSysDateTime, force: true), Is.EqualTo(0), "the admin leaves it");
    }

    [Test]
    public void Admin_OutputBounds_FitTheWarehouse()
    {
        var spc = Named("Sino-Pacific Coalition");
        long sell = (long)Math.Ceiling(SteelPerDay(spc) * ManageWarehousePlan.RunwayDays);
        var steel = Good(spc, "stainless-steel");
        if (!spc.TryGetDataBlob<CargoStorageDB>(out var storage)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        StockRules.Clear(spc, "stainless-steel");
        SetStock(spc, "stainless-steel", 0);
        var filler = Info(spc).Data.CargoGoods.GetAll().Values
            .First(g => g.CargoTypeID == steel.CargoTypeID && g.UniqueID != steel.UniqueID && g.VolumePerUnit > 0 && StockRules.Get(spc, g.UniqueID) == null);
        ManageWarehousePlan.Run(spc, spc.StarSysDateTime, force: true); // the other rules' mins first
        StockRules.Clear(spc, "stainless-steel");
        long room0 = StockRules.MaxAllowedMin(spc, "stainless-steel")!.Value;
        Assert.That(room0, Is.GreaterThan(sell), "room for the sell line before the fill");
        // Leave room for ~1000 units of steel.
        storage.AddCargoByUnit(filler, (long)Math.Floor((room0 - 1000) * steel.VolumePerUnit / filler.VolumePerUnit));

        ManageWarehousePlan.Run(spc, spc.StarSysDateTime, force: true);
        var rule = StockRules.Get(spc, "stainless-steel")!;
        long room = StockRules.MaxAllowedMin(spc, "stainless-steel")!.Value;
        Assert.That(room, Is.LessThan(sell).And.GreaterThan(0));
        Assert.That(rule.Min, Is.Not.Null.And.LessThanOrEqualTo(room), "Make never past what the warehouse holds");
        Assert.That(rule.Max, Is.Not.Null.And.LessThanOrEqualTo(room), "nor the Sell line");
    }

    [Test]
    public void AFreshGamesAmericasFood_MakesAbove_SellsAbove30Days_AndSells()
    {
        var amc = Named("Americas Compact");
        var food = Row(amc, "food");
        Assert.That(food.Max, Is.EqualTo(0), "the blueprint no longer sets a 450k Max equal to the stop");
        double perDay = BlocDemand.LiveOutputPerDay(food, amc);
        var rule = StockRules.Get(amc, "food")!;
        Assert.That(rule.AdminSet, Is.True);
        Assert.That(rule.Max, Is.EqualTo((long)Math.Ceiling(perDay * ManageWarehousePlan.RunwayDays)), "Sell: 30 days of output");
        Assert.That(rule.Min, Is.EqualTo((long)Math.Ceiling(perDay * ManageWarehousePlan.OutputMakeDays)), "Make: 75 days of output");
        Assert.That(ColonyNeeds.FoodCap(amc), Is.EqualTo(rule.Min), "the farms stop at Make too");

        // The admin's pass keeps it (no IndustryMin exception for food any more).
        ManageWarehousePlan.Run(amc, amc.StarSysDateTime, force: true);
        rule = StockRules.Get(amc, "food")!;
        Assert.That(rule.Min, Is.GreaterThan(rule.Max));

        // At Make, everything above Sell is listed.
        SetStock(amc, "food", rule.Min!.Value);
        Pass(amc);
        Assert.That(MarketBook.TryGet(amc, "food", out var listing), Is.True);
        Assert.That(listing.SellQuantity, Is.GreaterThan(0).And.LessThanOrEqualTo(rule.Min.Value - rule.Max!.Value));
    }
}
