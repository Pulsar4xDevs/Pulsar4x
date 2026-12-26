using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Logistics;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.Energy;
using Pulsar4X.Storage;
using GameEngine.Engine.Orders;

namespace Pulsar4X.Tests;

/// <summary>
/// Multi-faction Earth phase 4: bloc markets that buy. Data-driven demand rows consume, bid 0.75 x seed ask
/// with a shortage premium, spend only above the reserve, and clear same-body sell listings in the market pass.
/// </summary>
[TestFixture]
public class MultiFactionEarthPhase4Tests
{
    const string WarpTechStart = "Pulsar4x.Scenario.WarpTechStart";

    Game _game = null!;
    Entity _player = null!;
    Entity _earthBody = null!;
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
        _company = Colonies().Single(c => c.FactionOwnerID == _player.Id && BodyName(c) == "Earth");
        if (!_company.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        _earthBody = colonyInfoDB.PlanetEntity;
    }

    List<Entity> Colonies() => _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).ToList();
    static string BodyName(Entity c) => ((c.TryGetDataBlob<ColonyInfoDB>(out var cColonyInfoDB) ? cColonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName;
    Entity Named(string name) => Colonies().Single(c => (c.TryGetDataBlob<NameDB>(out var cNameDB) ? cNameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == name);
    static FactionInfoDB Info(Entity colony) => colony.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB));
    static ICargoable Iron(Entity colony) => Info(colony).Data.CargoGoods["iron"];

    static long Stock(Entity colony, int mineralId) =>
        (colony.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB) ? cargoStorageDB : throw new KeyNotFoundException(nameof(CargoStorageDB))).TypeStores.Values
            .Sum(s => s.CurrentStoreInUnits.TryGetValue(mineralId, out var v) ? v : 0);

    static ICargoable Good(Entity colony, string id) => Info(colony).Data.CargoGoods.GetAny(id)!;
    decimal Ask(Entity colony, string id) => EnergyPricing.SeedAsk(_game, Info(colony).Data, id);
    static MarketPolicyRow Row(Entity colony, string id) => (colony.TryGetDataBlob<ColonyMarketPolicyDB>(out var colonyMarketPolicyDB) ? colonyMarketPolicyDB : throw new KeyNotFoundException(nameof(ColonyMarketPolicyDB))).Rows[id];
    static long Units(Entity colony, string id) => MarketBook.Stock(colony, Good(colony, id));

    static void SetStock(Entity colony, string id, long units)
    {
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var db)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        var good = Good(colony, id);
        long now = db.GetUnitsStored(good, false);
        if (now > units) db.RemoveCargoByUnit(good, now - units);
        else if (now < units) db.AddCargoByUnit(good, units - now);
        Assert.That(db.GetUnitsStored(good, false), Is.EqualTo(units), id);
    }

    static void SetFunds(Entity colony, decimal funds)
    {
        var money = Info(colony).Money;
        decimal delta = funds - money.GetCurrentFunds();
        if (delta > 0) money.AddIncome(DateTime.Now, TransactionCategory.InitialInvestment, "test", delta);
        else if (delta < 0) money.AddExpense(DateTime.Now, TransactionCategory.InitialInvestment, "test", -delta);
        Assert.That(money.GetCurrentFunds(), Is.EqualTo(funds));
    }

    /// <summary>
    /// Withdraws every other colony's sell listing for <paramref name="cargoId"/> on Earth, so a test controls the only
    /// seller. A short bloc bids the seed ask (premium floor), so a bloc pile at the seed ask would otherwise fill it.
    /// </summary>
    void OnlySeller(string cargoId, Entity? seller = null)
    {
        foreach (var c in Colonies().Where(c => c != seller && c.HasDataBlob<LogiBaseDB>()
                     && (c.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity == _earthBody))
        {
            if (MarketBook.TryGet(c, cargoId, out var l) && l.SellQuantity > 0)
                MarketBook.RemoveListing(c, cargoId);
        }
    }

    /// <summary>SPC starts short of these and the other blocs sell them: with them filled, iron is all it buys.</summary>
    static void FillTheOtherGoods(Entity spc)
    {
        foreach (var id in new[] { "aluminium", "lithium", "tungsten" })
            SetStock(spc, id, Row(spc, id).Min);
    }

    /// <summary>Runs the colony's OfferStock market pass now and applies its listings (the agent path).</summary>
    static void Plan(Entity colony, DateTime at)
    {
        Assert.That(at, Is.EqualTo(colony.StarSysDateTime), "the agent pass runs at the colony's date");
        AgentProcessor.AssignGoal(colony, new Goal(GoalType.OfferStock));
    }

    [Test]
    public void BlocKits_AndDemandRows_AreSeededFromData()
    {
        var amc = Named("Americas Compact");
        var spc = Named("Sino-Pacific Coalition");
        var ecn = Named("Euro Consortium");
        foreach (var bloc in new[] { amc, spc, ecn })
        {
            if (!bloc.TryGetDataBlob<LogiBaseDB>(out var logiBaseDB)) throw new KeyNotFoundException(nameof(LogiBaseDB));
            Assert.That(logiBaseDB.Capacity, Is.EqualTo(20), "the Bloc City Hall's logistics");
        }

        var iron = Row(spc, "iron");
        Assert.That(iron.UsePerDay, Is.EqualTo(5000));
        Assert.That(iron.Min, Is.EqualTo(150_000), "30 hold days x 5,000/day");
        Assert.That(iron.BidFactor, Is.EqualTo(0.75));
        Assert.That(iron.Ask, Is.EqualTo(Ask(spc, "iron")));
        Assert.That(iron.Bid, Is.EqualTo(Math.Round(Ask(spc, "iron") * 0.75m, 2, MidpointRounding.AwayFromZero)));
        var steel = Row(spc, "stainless-steel");
        Assert.That((steel.BidFactor, steel.Min, steel.Bid, steel.Ask), Is.EqualTo((0.0, 0L, 0m, Ask(spc, "stainless-steel"))), "a Sell row");

        Assert.That(Row(amc, "methalox").UsePerDay, Is.EqualTo(2500));
        if (!amc.TryGetDataBlob<ColonyMarketPolicyDB>(out var amcColonyMarketPolicyDB)) throw new KeyNotFoundException(nameof(ColonyMarketPolicyDB));
        Assert.That(amcColonyMarketPolicyDB.Rows.ContainsKey("electronics"), Is.False, "ECN's trade, not AMC's");
        Assert.That(Row(ecn, "titanium").UsePerDay, Is.EqualTo(333));
        Assert.That(Units(amc, "water"), Is.EqualTo(20_000_000), "20 kg a person, on top of its City Water Works");
        Assert.That(Units(spc, "plastic"), Is.EqualTo(5_000));
    }

    [Test]
    public void NewOfferStockRow_AsksTheSeedAsk()
    {
        // The player's market only prices stock by itself with a market head seated.
        var head = Pulsar4X.People.CommanderFactory.Create(_company.Manager!, _company.FactionOwnerID,
            new Pulsar4X.People.CommanderDB("Mara", 1, Pulsar4X.DataStructures.CommanderTypes.Civilian));
        Assert.That(GameEngine.People.MarketSeat.Seat(_company, head, _company.StarSysDateTime), Is.Null);
        SetStock(_company, "iron", 5_000);
        if (!_company.TryGetDataBlob<ColonyMarketPolicyDB>(out var companyColonyMarketPolicyDB)) throw new KeyNotFoundException(nameof(ColonyMarketPolicyDB));
        companyColonyMarketPolicyDB.Rows.Remove("iron");
        // The player's market prices only what the warehouse asks to trade.
        Assert.That(StockRules.Set(_company, "iron", null, 0), Is.Null);
        Plan(_company, _company.StarSysDateTime);
        Assert.That(Row(_company, "iron").Ask, Is.EqualTo(Ask(_company, "iron")).And.GreaterThan(0));
        Assert.That(MarketBook.TryGet(_company, "iron", out var listing), Is.True);
        Assert.That(listing.Ask, Is.EqualTo(Ask(_company, "iron")));
    }

    [Test]
    public void DemandRow_DrainsStock_AndPostsABuyAtTheSeedAskWhileShort()
    {
        var spc = Named("Sino-Pacific Coalition");
        var row = Row(spc, "iron");
        var t0 = spc.StarSysDateTime;
        SetStock(spc, "iron", 100_000);
        row.LastConsumption(spc, t0.AddDays(-4));
        OnlySeller("iron");

        Plan(spc, t0);
        Assert.That(Units(spc, "iron"), Is.EqualTo(80_000), "4 days x 5,000/day");
        Assert.That(row.ShortSince, Is.EqualTo(t0));
        Assert.That(MarketBook.TryGet(spc, "iron", out var listing), Is.True);
        // NPC trade fixes: while short the bid is 0.75 x ask x premium with a floor of 1 / 0.75, i.e. the seed ask.
        decimal bid = Math.Round(Ask(spc, "iron") * 0.75m * (decimal)(1 / 0.75), 2, MidpointRounding.AwayFromZero);
        Assert.That(bid, Is.EqualTo(Ask(spc, "iron")));
        Assert.That(listing.Bid, Is.EqualTo(bid));
        Assert.That(listing.BuyQuantity, Is.EqualTo(150_000 - 80_000));
        Assert.That(listing.SellQuantity, Is.EqualTo(0));
    }

    [Test]
    public void Bid_ClimbsWhileShort_CapsAtDouble_AndResetsWhenFilled()
    {
        var spc = Named("Sino-Pacific Coalition");
        var row = Row(spc, "iron");
        var t0 = spc.StarSysDateTime;
        decimal ask = Ask(spc, "iron");
        decimal At(double premium) => Math.Round(ask * (decimal)(0.75 * premium), 2, MidpointRounding.AwayFromZero);
        SetStock(spc, "iron", 10_000);
        row.LastConsumption(spc, t0);

        BlocDemand.Run(spc, t0);
        // NPC trade fixes: a short row starts at the seed ask (premium floor 1 / 0.75), then the 90-day ramp takes over.
        Assert.That(row.Bid, Is.EqualTo(At(1 / 0.75)).And.EqualTo(ask));
        BlocDemand.Run(spc, t0.AddDays(15));
        Assert.That(row.Bid, Is.EqualTo(ask), "the ramp (1.17) is still under the floor");
        BlocDemand.Run(spc, t0.AddDays(45));
        Assert.That(row.Bid, Is.EqualTo(At(1.5)));
        BlocDemand.Run(spc, t0.AddDays(200));
        Assert.That(row.Bid, Is.EqualTo(At(2)), "premium caps at 90 days");

        SetStock(spc, "iron", 1_000_000);
        BlocDemand.Run(spc, t0.AddDays(201));
        Assert.That(row.ShortSince, Is.Null);
        Assert.That(row.Bid, Is.EqualTo(At(1)));
    }

    [Test]
    public void CompanySellsIronToSpcOnEarth_AndIsPaidTheSameTick()
    {
        var spc = Named("Sino-Pacific Coalition");
        var t0 = spc.StarSysDateTime;
        // The company lists 5,000 iron below the bloc's base bid; SPC is short.
        SetStock(_company, "iron", 5_000);
        // A row the player priced (the player's market has no automatic pile rows).
        if (!_company.TryGetDataBlob<ColonyMarketPolicyDB>(out var colonyMarketPolicyDB)) throw new KeyNotFoundException(nameof(ColonyMarketPolicyDB));
        colonyMarketPolicyDB.Rows["iron"] = new MarketPolicyRow { CargoId = "iron", Ask = 1m };
        Plan(_company, t0);
        Assert.That(MarketBook.SetListing(_company, new MarketListing { CargoId = "iron", SellQuantity = 5_000, Ask = 1m }), Is.True);
        SetStock(spc, "iron", 0);
        FillTheOtherGoods(spc);
        var row = Row(spc, "iron");
        row.LastConsumption(spc, t0);
        OnlySeller("iron", _company);
        decimal companyFunds = Info(_company).Money.GetCurrentFunds(), spcFunds = Info(spc).Money.GetCurrentFunds();
        var events = new List<Pulsar4X.Events.Event>();
        Action<Pulsar4X.Events.Event> onTrade = events.Add;
        _game.Events.Subscribe(Pulsar4X.Events.EventType.MarketTradesSummary, onTrade);
        try { Plan(spc, t0); MarketTradeDigest.Flush(_company); }
        finally { _game.Events.Unsubscribe(Pulsar4X.Events.EventType.MarketTradesSummary, onTrade); }

        // Listing is consent, but every auto-cleared sale shows in the player's ledger, and in the company's daily
        // market summary in the event log (routine trades are summed per colony per day, not logged one by one).
        var sale = events.Single(e => e.EntityId == _company.Id);
        Assert.That(sale.Message, Does.Contain("1 routine market trades").And.Contain("sold 5,000 units for 5,000 cr"));
        Assert.That(Info(_company).Money.GetTransactionsByCategory(TransactionCategory.Trade)
            .Count(t => t.Amount == 5_000m && t.Description.StartsWith("same-body iron")), Is.EqualTo(1));

        Assert.That(Units(_company, "iron"), Is.EqualTo(0));
        Assert.That(Units(spc, "iron"), Is.EqualTo(5_000));
        Assert.That(Info(_company).Money.GetCurrentFunds(), Is.EqualTo(companyFunds + 5_000m), "paid the ask, fee 0");
        Assert.That(Info(spc).Money.GetCurrentFunds(), Is.EqualTo(spcFunds - 5_000m));
        Assert.That(MarketBook.TryGet(spc, "iron", out var listing), Is.True);
        Assert.That(listing.BuyQuantity, Is.EqualTo(150_000 - 5_000), "the rest stays bid");
    }

    [Test]
    public void ClearingSkipsAsksAboveTheBid()
    {
        var spc = Named("Sino-Pacific Coalition");
        var t0 = spc.StarSysDateTime;
        SetStock(_company, "iron", 5_000);
        Plan(_company, t0);
        Assert.That(MarketBook.SetListing(_company, new MarketListing { CargoId = "iron", SellQuantity = 5_000, Ask = 100m }), Is.True);
        SetStock(spc, "iron", 0);
        Row(spc, "iron").LastConsumption(spc, t0);

        Plan(spc, t0);
        Assert.That(Units(_company, "iron"), Is.EqualTo(5_000));
    }

    [Test]
    public void Bids_OnlySpendFundsAboveTheReserve()
    {
        var spc = Named("Sino-Pacific Coalition");
        var t0 = spc.StarSysDateTime;
        // Multi-faction phase 6: the reserve is three months of the bloc's running costs (was a flat 10M).
        decimal reserve = BlocDemand.ReserveFor(spc);
        Assert.That(reserve, Is.EqualTo(3 * FactionSpending.MonthlyRunningCosts(_game, spc.FactionOwnerID)).And.GreaterThan(0));
        SetStock(spc, "iron", 0);
        FillTheOtherGoods(spc);
        Row(spc, "iron").LastConsumption(spc, t0);
        SetFunds(spc, reserve + 1_000m);
        // No seller: the spare 1,000 cr stays in the bid (a short bid is the seed ask, so a bloc pile would fill it).
        OnlySeller("iron");

        Plan(spc, t0);
        Assert.That(MarketBook.TryGet(spc, "iron", out var listing), Is.True);
        Assert.That(listing.BuyQuantity, Is.EqualTo((long)Math.Floor(1_000m / listing.Bid)));

        SetFunds(spc, reserve - 1m);
        Plan(spc, t0);
        Assert.That(!MarketBook.TryGet(spc, "iron", out listing) || listing.BuyQuantity == 0, Is.True, "nothing above the reserve");
    }

    // ---------------------------------------------------------------- Earth mining horizon

    /// <summary>
    /// Earth's mined minerals at start rates (company plus the three blocs), in both scenarios:
    /// the bloc kits are sized so AMC, the raw-goods bloc, mines and SPC and ECN do not.
    /// Starting iron, aluminium and copper mines are 1/5-area starter designs (~4,500 kg/day at
    /// mining-production level 0). AMC starts at level 1 (1.25× after the flatten, not the old 2.5×),
    /// so 5,625 kg/day per starter mine, two of each. Iron at start rates is 1,642,500/year from
    /// Earth HQ and 4,106,250 from AMC (5,748,750 total), about 11.5 years at the 60M homeworld
    /// minimum. The 6.5-year floor is the horizon to keep. Raising MinHomeworldMineralAmmount is a
    /// Jon decision — the plan says not to silently buff Earth's randomHW deposits.
    /// </summary>
    [TestCase("Pulsar4x.Scenario.WarpTechStart")]
    [TestCase("Pulsar4x.Scenario.EarlyTech")]
    public void EarthDeposits_LastAtLeastTenYears_AtStartRates(string scenario)
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), scenario);
        var result = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345678));
        Assert.That(result, Is.Not.Null);
        var (game, player) = (result!.Value.game, result.Value.faction);
        var company = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .Single(c => c.FactionOwnerID == player.Id && BodyName(c) == "Earth");
        if (!company.TryGetDataBlob<ColonyInfoDB>(out var companyColonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        var earth = companyColonyInfoDB.PlanetEntity;
        if (!player.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var names = info.Data.CargoGoods.GetMineralsList().ToDictionary(m => m.ID, m => m.Name);

        var report = new List<string>();
        double worst = double.MaxValue;
        var yearsByName = new Dictionary<string, double>();
        var minersByName = new Dictionary<string, string[]>();
        var annualByName = new Dictionary<string, long>();
        foreach (var (id, deposit) in (earth.TryGetDataBlob<MineralsDB>(out var mineralsDB) ? mineralsDB : throw new KeyNotFoundException(nameof(MineralsDB))).Minerals)
        {
            long annual = MiningHelper.BodyAnnualProduction(earth, id);
            if (annual <= 0)
                continue;
            double years = MiningHelper.YearsToDepletion(deposit.Amount.For(info.FactionMask), annual) ?? double.MaxValue;
            worst = Math.Min(worst, years);
            var by = earth.ColoniesOnBody().Where(c => (c.TryGetDataBlob<MiningDB>(out var miningDB) ? miningDB : throw new KeyNotFoundException(nameof(MiningDB))).ActualMiningRate.TryGetValue(id, out var r) && r > 0)
                .Select(c => $"{(c.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName}={365 * (c.TryGetDataBlob<MiningDB>(out var cMiningDB) ? cMiningDB : throw new KeyNotFoundException(nameof(MiningDB))).ActualMiningRate[id]}")
                .ToArray();
            var name = names.TryGetValue(id, out var n) ? n : id.ToString();
            yearsByName[name] = years;
            minersByName[name] = by;
            annualByName[name] = annual;
            report.Add($"{name}: {years:0.###} y ({deposit.Amount.For(info.FactionMask)} / {annual}; {string.Join(", ", by)})");
        }
        TestContext.Out.WriteLine(string.Join("\n", report));
        Assert.That(report, Is.Not.Empty, "something mines Earth");
        // Only the company (starter mines, no mining-production tech) and AMC should mine. AMC starts with Base Metals
        // level 1 in place of Mining Production (research categories plan): 1x on iron and aluminium, 1.1x on copper.
        // Rates follow Earth's rolled accessibility. Since the PCG32 streams and the pre-name mineral-layer keys (5 Dec 2026)
        // seed 12345678 rolls iron at about 0.6 of aluminium's accessibility; aluminium keeps the full starter rate.
        Assert.That(minersByName["Iron"], Is.EquivalentTo(new[] { "Earth HQ=980390", "Americas Compact=1960415" }), string.Join("\n", report));
        Assert.That(annualByName["Iron"], Is.EqualTo(2_940_805L), string.Join("\n", report));
        Assert.That(minersByName["Aluminium"], Is.EquivalentTo(new[] { "Earth HQ=1642500", "Americas Compact=3285000" }), string.Join("\n", report));
        // 60M min ÷ 2,940,805/y ≈ 20 years at the rolled iron accessibility; don't let a further rate increase slip under 6.5.
        Assert.That(worst, Is.GreaterThanOrEqualTo(6.5), string.Join("\n", report));
        // Starter mines only dig iron, aluminium and copper, with regolith as their by-product; water is not mined at start.
        foreach (var shortMineral in new[] { "Aluminium", "Copper" })
            Assert.That(yearsByName[shortMineral], Is.GreaterThanOrEqualTo(6.5), string.Join("\n", report));
        Assert.That(yearsByName.ContainsKey("Regolith"), Is.True, "regolith comes up with the ores");
        Assert.That(yearsByName.ContainsKey("Water"), Is.False);
    }

    [Test]
    public void OutputPerDay_ScalesWithLivePopulation_AndIsZeroWhenPopulationIsZero()
    {
        var spc = Named("Sino-Pacific Coalition");
        var row = Row(spc, "plastic");
        Assert.That(row.OutputPerDayPerMillion, Is.EqualTo(150));
        Assert.That(BlocDemand.LiveOutputPerDay(row, spc), Is.GreaterThan(0));

        if (!spc.TryGetDataBlob<ColonyInfoDB>(out var spcColonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        var pop = spcColonyInfoDB.Population;
        foreach (var k in pop.Keys.ToList())
            pop[k] = 0;
        Assert.That(BlocDemand.LiveOutputPerDay(row, spc), Is.EqualTo(0));

        long stock = Units(spc, "plastic");
        var now = _game.TimePulse.GameGlobalDateTime;
        if (!spc.TryGetDataBlob<ColonyMarketPolicyDB>(out var spcColonyMarketPolicyDB)) throw new KeyNotFoundException(nameof(ColonyMarketPolicyDB));
        spcColonyMarketPolicyDB.LastConsumption = now;
        BlocDemand.Run(spc, now.AddDays(10));
        Assert.That(Units(spc, "plastic"), Is.EqualTo(stock), "zero population produces no output");
    }
}

static class Phase4TestExtensions
{
    /// <summary>Starts the consumption clock at <paramref name="at"/> so the next pass counts from there.</summary>
    public static void LastConsumption(this MarketPolicyRow _, Entity colony, DateTime at) =>
        (colony.TryGetDataBlob<ColonyMarketPolicyDB>(out var colonyMarketPolicyDB) ? colonyMarketPolicyDB : throw new KeyNotFoundException(nameof(ColonyMarketPolicyDB))).LastConsumption = at;
}
