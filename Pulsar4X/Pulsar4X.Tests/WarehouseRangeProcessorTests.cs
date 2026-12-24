using System.Linq;
using System.Collections.Generic;
using GameEngine.Engine.Orders;
using GameEngine.People;
using NUnit.Framework;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Logistics;
using Pulsar4X.People;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>IndustryMax recycles the surplus (industry seat); MarketMin buys the shortfall (market seat).</summary>
[TestFixture]
[NonParallelizable]
public class WarehouseRangeProcessorTests : WarehouseRangeFixture
{
    FactionInfoDB Info => _player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB));
    CargoStorageDB Store => _earth.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB) ? cargoStorageDB : throw new KeyNotFoundException(nameof(CargoStorageDB));

    /// <summary>A component Earth can build (so a factory line can take it apart), with 10 in the warehouse.</summary>
    ComponentDesign StockedComponent()
    {
        var design = Info.ComponentDesigns.Values.OrderBy(d => d.UniqueID, System.StringComparer.Ordinal)
            .First(d => Recycling.LineFor(_earth, d) != null);
        Store.AddCargoByUnit(design, 10);
        return design;
    }

    long AutoRecycleOrdered(string id) => Recycling.JobsOf(_earth)
        .Where(p => p.Job.StockRuleCargoId == id && p.Job.Recycle!.DesignId == id).Sum(p => (long)p.Job.NumberOrdered);

    [Test]
    public void IndustryMax_RecyclesTheSurplusOnce_OnlyWithAnIndustryHead_AndClearCancelsIt()
    {
        var design = StockedComponent();
        long have = Recycling.Available(_earth, Store, design);
        Assert.That(StockRules.SetRange(_earth, design.UniqueID, null, null, have - 4, null), Is.Null);

        if (IndustrySeat.HasHead(_earth))
            Assert.That(IndustrySeat.Unseat(_earth, _earth.StarSysDateTime), Is.Null);
        Assert.That(StockRules.RecycleAboveIndustryMax(_earth), Is.Zero, "no industry head: nothing recycled");
        new IndustryProcessor().ProcessEntity(_earth, 0);
        Assert.That(AutoRecycleOrdered(design.UniqueID), Is.Zero);

        var head = CommanderFactory.Create(_earth.Manager!, _player.Id, new CommanderDB("Ivo", 1, CommanderTypes.Civilian));
        Assert.That(IndustrySeat.Seat(_earth, head, _earth.StarSysDateTime), Is.Null);
        Assert.That(StockRules.RecycleAboveIndustryMax(_earth), Is.EqualTo(1));
        Assert.That(AutoRecycleOrdered(design.UniqueID), Is.EqualTo(4), "only the units above IndustryMax");
        Assert.That(Recycling.JobsOf(_earth).Single(p => p.Job.StockRuleCargoId == design.UniqueID).Job.Recycle!.Kind, Is.EqualTo(RecycleKind.Component),
            "the ordinary recycling job");
        Assert.That(StockRules.RecycleAboveIndustryMax(_earth), Is.Zero, "units queued for recycling count: no second job");

        // Raw goods cannot be taken apart: an IndustryMax on iron queues nothing.
        Assert.That(StockRules.SetRange(_earth, "iron", null, null, 0, null), Is.Not.Null, "refused for a raw good");
        Assert.That(StockRules.RecycleAboveIndustryMax(_earth), Is.Zero);

        StockRules.Clear(_earth, design.UniqueID);
        Assert.That(AutoRecycleOrdered(design.UniqueID), Is.Zero, "clearing the rule cancels its not-started recycle job");
    }

    [Test]
    public void MarketMin_BidsForTheShortfall_OnlyWithAMarketHead()
    {
        var iron = Info.Data.CargoGoods.GetAny("iron")!;
        long stock = Store.GetUnitsStored(iron, false);
        if (MarketSeat.HasHead(_earth))
            Assert.That(MarketSeat.Unseat(_earth, _earth.StarSysDateTime), Is.Null);
        if (_earth.TryGetDataBlob<ColonyMarketPolicyDB>(out var policy))
            policy.Rows.Remove("iron");
        MarketBook.RemoveListing(_earth, "iron");
        Assert.That(StockRules.SetRange(_earth, "iron", stock + 500, null, null, null), Is.Null);

        AgentProcessor.AssignGoal(_earth, new Goal(GoalType.OfferStock));
        Assert.That(MarketBook.TryGet(_earth, "iron", out var none) && none.BuyQuantity > 0, Is.False, "no market head: nothing bought");

        var head = CommanderFactory.Create(_earth.Manager!, _player.Id, new CommanderDB("Mara", 1, CommanderTypes.Civilian));
        Assert.That(MarketSeat.Seat(_earth, head, _earth.StarSysDateTime), Is.Null);
        AgentProcessor.AssignGoal(_earth, new Goal(GoalType.OfferStock));
        // Americas Compact sells iron on Earth at the seed ask, and the player's bid now opens at that ask, so the
        // shortfall to MarketMin is bought at once (it used to sit unfilled at half the ask).
        long nowStock = Store.GetUnitsStored(iron, false);
        Assert.That(nowStock, Is.EqualTo(stock + 500), "the gap to MarketMin was bought from the bloc on the same body");
        Assert.That(MarketBook.TryGet(_earth, "iron", out var listing) ? listing.SellQuantity : 0, Is.Zero, "nothing below MarketMin is sold");
        Assert.That(StockRules.OpeningBid(_game, _earth, Info, "iron"), Is.GreaterThan(0));

        Assert.That(MarketSeat.Unseat(_earth, _earth.StarSysDateTime), Is.Null);
        AgentProcessor.AssignGoal(_earth, new Goal(GoalType.OfferStock));
        Assert.That(MarketBook.TryGet(_earth, "iron", out _), Is.False, "the head left: the market's bid is withdrawn");
    }
}
