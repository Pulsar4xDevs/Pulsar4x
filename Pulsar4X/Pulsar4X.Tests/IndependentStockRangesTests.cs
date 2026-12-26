using System;
using System.Linq;
using System.Collections.Generic;
using GameEngine.Engine.Orders;
using GameEngine.People;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Interfaces;
using Pulsar4X.Logistics;
using Pulsar4X.People;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// The market and industry ranges are independent. Shortfall: the higher min goes first (tie: industry), the other
/// side counts the first one's jobs or bid, and an unfilled bid holds the industry back for 30 days. Surplus mirrors it:
/// the lower max goes first (tie: recycle), offered units and queued recycling count as leaving. Neither side acts
/// past the other's floor.
/// </summary>
[TestFixture]
[NonParallelizable]
public class IndependentStockRangesTests : WarehouseRangeFixture
{
    FactionInfoDB Info => _player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB));
    CargoStorageDB Store => _earth.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB) ? cargoStorageDB : throw new KeyNotFoundException(nameof(CargoStorageDB));
    DateTime Now => _earth.StarSysDateTime;

    // A player start has no heads (Jon, 16 Dec 2026): these tests run with an industry head.
    [SetUp]
    public void SeatIndustryHead()
        => Assert.That(IndustrySeat.Seat(_earth, CommanderFactory.Create(_earth.Manager!, _player.Id, new CommanderDB("Ines", 1, CommanderTypes.Civilian)), Now), Is.Null);

    void SeatMarketHead()
    {
        if (!MarketSeat.HasHead(_earth))
            Assert.That(MarketSeat.Seat(_earth, CommanderFactory.Create(_earth.Manager!, _player.Id, new CommanderDB("Mara", 1, CommanderTypes.Civilian)), Now), Is.Null);
    }

    (string id, IConstructableDesign design) BuildableGood()
    {
        if (!_earth.TryGetDataBlob<IndustryAbilityDB>(out var industry)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
        foreach (var (id, design) in Info.IndustryDesigns.OrderBy(p => p.Key, StringComparer.Ordinal))
            if (design != null && Info.Data.CargoGoods.Contains(id) && !string.IsNullOrEmpty(design.IndustryTypeID)
                && design.ResourceCosts != null && design.ResourceCosts.Values.Sum() > 0
                && IndustryTools.FastestLineId(industry, design.IndustryTypeID) != null)
                return (id, design);
        Assert.Fail("Earth builds no cargo good");
        throw new InvalidOperationException();
    }

    ComponentDesign StockedComponent()
    {
        var design = Info.ComponentDesigns.Values.OrderBy(d => d.UniqueID, StringComparer.Ordinal)
            .First(d => Recycling.LineFor(_earth, d) != null);
        Store.AddCargoByUnit(design, 10);
        return design;
    }

    long Supply(string id, IConstructableDesign design)
        => Store.GetUnitsStoredByDesign(Info.Data.CargoGoods.GetAny(id)!, false) + IndustryTools.QueuedOutput(_earth, design);

    [Test]
    public void SwappedMins_MarketGoesFirst_IndustryWaits30Days_ThenMakesOnlyItsGap_AndTheBidShrinks()
    {
        SeatMarketHead();
        var (id, design) = BuildableGood();
        long supply = Supply(id, design);
        long perBatch = IndustryTools.OutputPerItem(design);
        long industryMin = supply + 5 * perBatch, marketMin = supply + 20 * perBatch;
        Assert.That(StockRules.SetRange(_earth, id, marketMin, industryMin, null, null), Is.Null, "swapped: market min above industry min");

        Assert.That(StockRules.QueueTowardMin(_earth), Is.Zero, "the market goes first");
        var rule = StockRules.Get(_earth, id)!;
        Assert.That(rule.BuySince, Is.EqualTo(Now), "the wait has started");
        Assert.That(StockRules.BuyHold(_earth, id, true), Is.EqualTo(marketMin - IndustryTools.QueuedOutput(_earth, design)));

        rule.BuySince = Now.AddDays(-(StockRules.MarketFallbackDays - 1));
        Assert.That(StockRules.QueueTowardMin(_earth), Is.Zero, "29 days: still the market's");

        rule.BuySince = Now.AddDays(-StockRules.MarketFallbackDays);
        long queuedBefore = IndustryTools.QueuedOutput(_earth, design);
        Assert.That(StockRules.QueueTowardMin(_earth), Is.EqualTo(1), "30 days unfilled: industry makes the remainder");
        long made = IndustryTools.QueuedOutput(_earth, design) - queuedBefore;
        Assert.That(made, Is.EqualTo(5 * perBatch), "only up to its own min");
        Assert.That(StockRules.BuyHold(_earth, id, true), Is.EqualTo(marketMin - IndustryTools.QueuedOutput(_earth, design)),
            "the bid counts the new job as supply: no double buy");
        Assert.That(StockRules.QueueTowardMin(_earth), Is.Zero, "no second job");
    }

    [Test]
    public void SwappedMins_WithoutAMarketHead_IndustryMakesAtOnce()
    {
        if (MarketSeat.HasHead(_earth))
            Assert.That(MarketSeat.Unseat(_earth, Now), Is.Null);
        var (id, design) = BuildableGood();
        long supply = Supply(id, design);
        Assert.That(StockRules.SetRange(_earth, id, supply + 100, supply + 10, null, null), Is.Null);
        Assert.That(StockRules.QueueTowardMin(_earth), Is.EqualTo(1), "nobody bids: no wait");
    }

    [Test]
    public void TiedOrNestedMins_IndustryGoesFirst_AndTheMarketCountsItsJobs()
    {
        SeatMarketHead();
        var (id, design) = BuildableGood();
        long supply = Supply(id, design);
        long perBatch = IndustryTools.OutputPerItem(design);
        long min = supply + 10 * perBatch;
        Assert.That(StockRules.SetRange(_earth, id, min, min, null, null), Is.Null, "tie");
        Assert.That(StockRules.QueueTowardMin(_earth), Is.EqualTo(1), "tie: industry first");
        long stock = Store.GetUnitsStoredByDesign(Info.Data.CargoGoods.GetAny(id)!, false);
        Assert.That(StockRules.BuyHold(_earth, id, true) - stock, Is.LessThanOrEqualTo(0), "the job covers it: the market buys nothing");

        Assert.That(StockRules.SetRange(_earth, id, supply, min + 2 * perBatch, null, null), Is.Null, "nested: industry min above");
        long queuedBefore = IndustryTools.QueuedOutput(_earth, design);
        Assert.That(StockRules.QueueTowardMin(_earth), Is.EqualTo(0), "the further gap is added to the existing Min job");
        Assert.That(IndustryTools.QueuedOutput(_earth, design) - queuedBefore, Is.EqualTo(2 * perBatch));
        Assert.That(StockRules.BuyHold(_earth, id, true) - stock, Is.LessThanOrEqualTo(0));
    }

    [Test]
    public void LowerMarketMax_MarketGoesFirst_RecycleWaits30Days_AndOfferedUnitsAreNotAlsoRecycled()
    {
        SeatMarketHead();
        var design = StockedComponent();
        long have = Recycling.Available(_earth, Store, design);
        Assert.That(StockRules.SetRange(_earth, design.UniqueID, null, null, have - 4, have - 6), Is.Null, "market max below industry max");

        Assert.That(StockRules.RecycleAboveIndustryMax(_earth), Is.Zero, "the market goes first");
        var rule = StockRules.Get(_earth, design.UniqueID)!;
        Assert.That(rule.SellSince, Is.EqualTo(Now));
        rule.SellSince = Now.AddDays(-(StockRules.MarketFallbackDays - 1));
        Assert.That(StockRules.RecycleAboveIndustryMax(_earth), Is.Zero, "29 days: still the market's");

        rule.SellSince = Now.AddDays(-StockRules.MarketFallbackDays);
        Assert.That(StockRules.RecycleAboveIndustryMax(_earth), Is.EqualTo(1), "30 days unsold: recycle what's left");
        Assert.That(StockRules.PendingRecycle(_earth, design.UniqueID), Is.EqualTo(4), "only above its own max");
        Assert.That(StockRules.RecycleAboveIndustryMax(_earth), Is.Zero);
        long stock = Store.GetUnitsStoredByDesign(design, false);
        long offer = stock - StockRules.SellHold(_earth, design.UniqueID, 0, true) - StockRules.PendingRecycle(_earth, design.UniqueID);
        Assert.That(offer, Is.LessThanOrEqualTo(stock - (have - 6) - 4), "units queued for recycling are not offered too");
    }

    [Test]
    public void TiedMax_RecycleGoesFirst_AndTheMarketOffersNothingOfIt()
    {
        SeatMarketHead();
        var design = StockedComponent();
        long have = Recycling.Available(_earth, Store, design);
        Assert.That(StockRules.SetRange(_earth, design.UniqueID, null, null, have - 4, have - 4), Is.Null);
        Assert.That(StockRules.RecycleAboveIndustryMax(_earth), Is.EqualTo(1), "tie: recycle first");
        Assert.That(StockRules.PendingRecycle(_earth, design.UniqueID), Is.EqualTo(4));

        AgentProcessor.AssignGoal(_earth, new Goal(GoalType.OfferStock));
        if (MarketBook.TryGet(_earth, design.UniqueID, out var listing))
            Assert.That(listing.SellQuantity, Is.LessThanOrEqualTo(Store.GetUnitsStoredByDesign(design, false) - (have - 4) - 4),
                "the recycled surplus is not offered as well");
    }

    [Test]
    public void DisjointRanges_AreFullyIndependent()
    {
        var design = StockedComponent();
        long have = Recycling.Available(_earth, Store, design);
        // Industry keeps at most have-6, the market wants at least have-2: recycling still goes down to the IndustryMax
        // (the market may buy units back to recycle).
        Assert.That(StockRules.SetRange(_earth, design.UniqueID, have - 2, null, have - 6, null), Is.Null, "disjoint");
        Assert.That(StockRules.RecycleAboveIndustryMax(_earth), Is.EqualTo(1));
        Assert.That(StockRules.PendingRecycle(_earth, design.UniqueID), Is.EqualTo(6), "down to the IndustryMax, past the MarketMin");

        // Industry makes up to 50, the market sells above 10: the market sells above 10, Make is not held back.
        Assert.That(StockRules.SetRange(_earth, "iron", null, 50, null, 10), Is.Null, "disjoint");
        Assert.That(StockRules.SellHold(_earth, "iron", 0, true), Is.EqualTo(10));
        Assert.That(StockRules.SellHold(_earth, "iron", 0, false), Is.EqualTo(0), "no market head: the rule holds nothing back");
        Assert.That(StockRules.SellHold(_earth, "iron", 30, true), Is.EqualTo(30), "the row's own hold still counts");
    }

    [Test]
    public void TheMarketTimestamps_SaveAndLoad_AndOldRulesLoadWithoutThem()
    {
        var old = JsonConvert.DeserializeObject<StockRule>(@"{ ""CargoId"": ""iron"", ""Min"": 5, ""Max"": 9 }")!;
        Assert.That((old.BuySince, old.SellSince), Is.EqualTo(((DateTime?)null, (DateTime?)null)));
        var rule = new StockRule { CargoId = "iron", Min = 5, BuySince = new DateTime(2051, 2, 3), SellSince = new DateTime(2052, 4, 5) };
        var back = JsonConvert.DeserializeObject<StockRule>(JsonConvert.SerializeObject(rule))!;
        Assert.That((back.BuySince, back.SellSince, back.Copy().BuySince), Is.EqualTo(((DateTime?)rule.BuySince, (DateTime?)rule.SellSince, (DateTime?)rule.BuySince)));
    }

    [Test]
    public void MarketPassBeforeTheIndustryPass_OnATie_QueuesTheJobFirst_AndBidsNothingForIt()
    {
        SeatMarketHead();
        var (id, design) = BuildableGood();
        long supply = Supply(id, design);
        long perBatch = IndustryTools.OutputPerItem(design);
        long min = supply + 10 * perBatch;
        long queuedBefore = IndustryTools.QueuedOutput(_earth, design);
        Assert.That(StockRules.SetRange(_earth, id, min, min, null, null), Is.Null, "tie: industry first");

        AgentProcessor.AssignGoal(_earth, new Goal(GoalType.OfferStock)); // the market pass runs first today
        Assert.That(IndustryTools.QueuedOutput(_earth, design) - queuedBefore, Is.EqualTo(10 * perBatch), "the industry share was queued first");
        if (MarketBook.TryGet(_earth, id, out var listing))
            Assert.That(listing.BuyQuantity, Is.Zero, "the queued job covers the shortfall: no bid for it");
        Assert.That(StockRules.QueueTowardMin(_earth), Is.Zero, "the later industry pass queues nothing twice");
        AgentProcessor.AssignGoal(_earth, new Goal(GoalType.OfferStock));
        Assert.That(IndustryTools.QueuedOutput(_earth, design) - queuedBefore, Is.EqualTo(10 * perBatch), "a second market pass neither");
    }

    [Test]
    public void MarketPassBeforeTheIndustryPass_OnATiedMax_RecyclesFirst_AndOffersNoneOfIt()
    {
        SeatMarketHead();
        var design = StockedComponent();
        long have = Recycling.Available(_earth, Store, design);
        Assert.That(StockRules.SetRange(_earth, design.UniqueID, null, null, have - 4, have - 4), Is.Null, "tie: recycle first");

        AgentProcessor.AssignGoal(_earth, new Goal(GoalType.OfferStock));
        Assert.That(StockRules.PendingRecycle(_earth, design.UniqueID), Is.EqualTo(4), "recycling was queued first");
        if (MarketBook.TryGet(_earth, design.UniqueID, out var listing))
            Assert.That(listing.SellQuantity, Is.LessThanOrEqualTo(Store.GetUnitsStoredByDesign(design, false) - (have - 4) - 4),
                "units queued for recycling are not offered");
        Assert.That(StockRules.RecycleAboveIndustryMax(_earth), Is.Zero, "the later industry pass queues nothing twice");
    }

    [Test]
    public void ChangingTheMarketBoundsOrWhoGoesFirst_RestartsTheWait_OtherEditsKeepIt()
    {
        SeatMarketHead();
        var (id, design) = BuildableGood();
        long supply = Supply(id, design);
        Assert.That(StockRules.SetRange(_earth, id, supply + 100, supply + 10, null, null), Is.Null, "market first");
        StockRules.QueueTowardMin(_earth);
        var almost = Now.AddDays(-(StockRules.MarketFallbackDays - 1));
        StockRules.Get(_earth, id)!.BuySince = almost;

        Assert.That(StockRules.SetRange(_earth, id, supply + 100, supply + 20, null, null), Is.Null);
        Assert.That(StockRules.Get(_earth, id)!.BuySince, Is.EqualTo(almost), "an industry edit that keeps the market first keeps the wait");
        Assert.That(StockRules.SetRange(_earth, id, supply + 90, supply + 20, null, null), Is.Null);
        Assert.That(StockRules.Get(_earth, id)!.BuySince, Is.Null, "a new market min restarts it");

        StockRules.Get(_earth, id)!.BuySince = almost;
        Assert.That(StockRules.SetRange(_earth, id, supply + 90, supply + 95, null, null), Is.Null);
        Assert.That(StockRules.Get(_earth, id)!.BuySince, Is.Null, "industry now goes first: the wait is gone");

        var part = StockedComponent();
        long have = Recycling.Available(_earth, Store, part);
        Assert.That(StockRules.SetRange(_earth, part.UniqueID, null, null, have - 4, have - 6), Is.Null, "market sells first");
        StockRules.Get(_earth, part.UniqueID)!.SellSince = almost;
        Assert.That(StockRules.SetRange(_earth, part.UniqueID, null, null, have - 3, have - 6), Is.Null);
        Assert.That(StockRules.Get(_earth, part.UniqueID)!.SellSince, Is.EqualTo(almost), "still market first: kept");
        Assert.That(StockRules.SetRange(_earth, part.UniqueID, null, null, have - 3, have - 5), Is.Null);
        Assert.That(StockRules.Get(_earth, part.UniqueID)!.SellSince, Is.Null, "a new market max restarts it");
        StockRules.Get(_earth, part.UniqueID)!.SellSince = almost;
        Assert.That(StockRules.SetRange(_earth, part.UniqueID, null, null, have - 7, have - 5), Is.Null);
        Assert.That(StockRules.Get(_earth, part.UniqueID)!.SellSince, Is.Null, "recycling now goes first: the wait is gone");
    }
}
