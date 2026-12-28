using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using GameEngine.People;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine.Api;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Logistics;
using Pulsar4X.People;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>E2: listings only for rows that trade, slots by tier then trade value, eviction of automatic rows. E4: view fields.</summary>
[TestFixture]
[NonParallelizable]
public class MarketSlotsTests : WarehouseRangeFixture
{
    FactionInfoDB Info => _player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB));
    CargoStorageDB Store => _earth.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB) ? cargoStorageDB : throw new KeyNotFoundException(nameof(CargoStorageDB));
    LogiBaseDB Book => _earth.TryGetDataBlob<LogiBaseDB>(out var logiBaseDB) ? logiBaseDB : throw new KeyNotFoundException(nameof(LogiBaseDB));
    ColonyMarketPolicyDB Policy => _earth.TryGetDataBlob<ColonyMarketPolicyDB>(out var colonyMarketPolicyDB) ? colonyMarketPolicyDB : throw new KeyNotFoundException(nameof(ColonyMarketPolicyDB));

    /// <summary>An empty book and policy, a seated market head, and the given number of slots.</summary>
    void Clean(int capacity)
    {
        if (!_earth.HasDataBlob<ColonyMarketPolicyDB>())
            _earth.SetDataBlob(new ColonyMarketPolicyDB());
        Policy.Rows.Clear();
        Book.Listings.Clear();
        Book.Capacity = capacity;
        // No queued job holds stock back for its inputs.
        if (!_earth.TryGetDataBlob<Pulsar4X.Industry.IndustryAbilityDB>(out var industryAbilityDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Industry.IndustryAbilityDB));
        foreach (var line in industryAbilityDB.ProductionLines.Values)
            line.Jobs.Clear();
        if (!MarketSeat.HasHead(_earth))
            Assert.That(MarketSeat.Seat(_earth, CommanderFactory.Create(_earth.Manager!, _player.Id, new CommanderDB("Mara", 1, CommanderTypes.Civilian)), _earth.StarSysDateTime), Is.Null);
    }

    void Stock(string id, long units)
    {
        var good = Info.Data.CargoGoods.GetAny(id)!;
        long have = Store.GetUnitsStored(good, false);
        if (units > have)
            Store.AddCargoByUnit(good, units - have);
        else if (units < have)
            Store.RemoveCargoByUnit(good, have - units);
    }

    void Row(string id, bool autoPriced, decimal ask = 10m, decimal bid = 0m)
        => Policy.Rows[id] = new MarketPolicyRow { CargoId = id, AutoPriced = autoPriced, Ask = ask, Bid = bid };

    /// <summary>Runs one market pass and returns the cargo ids it posts listings for.</summary>
    List<string> Pass(bool post = false)
    {
        var plan = new RunMarketPlan().Plan(_earth, new Goal(GoalType.RunMarket), _earth.StarSysDateTime);
        var field = typeof(PostMarketListingAction).GetField("_listing", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var listings = plan.Actions.OfType<PostMarketListingAction>().Select(a => (MarketListing)field.GetValue(a)!).ToList();
        if (post)
            foreach (var listing in listings)
                Assert.That(MarketBook.SetListing(_earth, listing), Is.True);
        return listings.Select(l => l.CargoId).ToList();
    }

    [Test]
    public void ARowWithNothingToTrade_PostsNoListing_AndItsOldListingIsRemoved()
    {
        Clean(5);
        Stock("titanium", 0);
        Row("titanium", autoPriced: true);
        Assert.That(MarketBook.SetListing(_earth, new MarketListing { CargoId = "titanium", Ask = 10m }), Is.True, "an old empty listing");
        Assert.That(Pass(), Does.Not.Contain("titanium"));
        Assert.That(MarketBook.TryGet(_earth, "titanium", out _), Is.False, "the empty listing freed its slot");
    }

    [Test]
    public void Slots_GoToPricedRows_ThenRuledRows_ThenTheBiggestAutomaticSellers()
    {
        Clean(3);
        Stock("titanium", 50); Stock("tungsten", 50); Stock("stainless-steel", 5_000);
        Row("titanium", autoPriced: false);                       // priced by the player
        Assert.That(StockRules.SetRange(_earth, "tungsten", null, null, null, 0), Is.Null);
        Row("tungsten", autoPriced: true);                       // warehouse-ruled
        Row("stainless-steel", autoPriced: true);             // automatic pile: a big seller
        Assert.That(Pass(), Is.EquivalentTo(new[] { "titanium", "tungsten", "stainless-steel" }), "the big seller gets a slot too (it sorted last before)");

        Clean(2);
        Row("titanium", autoPriced: false);
        Row("tungsten", autoPriced: true);
        Row("stainless-steel", autoPriced: true);
        Assert.That(Pass(), Is.EquivalentTo(new[] { "titanium", "tungsten" }), "the automatic row is the one left out");
        Assert.That(Policy.Rows["stainless-steel"].NoSlot, Is.True);

        // Between automatic rows, the larger trade value wins regardless of buy or sell.
        StockRules.Clear(_earth, "tungsten");
        Clean(1);
        Row("tungsten", autoPriced: true);
        Row("stainless-steel", autoPriced: true);
        Assert.That(Pass(), Is.EqualTo(new[] { "stainless-steel" }), "5000 to sell outranks 50");
    }

    [Test]
    public void ARuledItem_EvictsTheAutomaticRowHoldingTheLastSlot_AndLogsIt()
    {
        Clean(1);
        Stock("tungsten", 50); Stock("stainless-steel", 5_000);
        Row("stainless-steel", autoPriced: true);
        Assert.That(MarketBook.SetListing(_earth, new MarketListing { CargoId = "stainless-steel", Ask = 10m, SellQuantity = 5_000 }), Is.True);
        Assert.That(StockRules.SetRange(_earth, "tungsten", null, null, null, 0), Is.Null);
        Row("tungsten", autoPriced: true);

        Assert.That(Pass(), Is.EqualTo(new[] { "tungsten" }));
        Assert.That(Policy.Rows.ContainsKey("stainless-steel"), Is.False, "the automatic row is evicted");
        Assert.That(MarketBook.TryGet(_earth, "stainless-steel", out _), Is.False, "and its listing");
        if (!_earth.TryGetDataBlob<ShipLogDB>(out var shipLogDB)) throw new KeyNotFoundException(nameof(ShipLogDB));
        Assert.That(shipLogDB.Entries.Select(e => e.Text), Has.Some.StartsWith("Market: dropped the automatic"));
    }

    [Test]
    public void Offer_FillsOnlySpareSlots_LeavingRoomForRuledItems()
    {
        Clean(3);
        Stock("titanium", 50); Stock("tungsten", 50); Stock("stainless-steel", 5_000);
        Assert.That(StockRules.SetRange(_earth, "tungsten", null, null, null, 0), Is.Null, "a ruled item with no row yet");
        AgentProcessor.AssignGoal(_earth, new Goal(GoalType.OfferStock));
        Assert.That(Policy.Rows.Count, Is.LessThanOrEqualTo(3));
        Assert.That(Policy.Rows.ContainsKey("tungsten"), Is.True, "the ruled item got its row");
        Assert.That(Policy.Rows.Values.Count(r => r.AutoPriced && StockRules.Get(_earth, r.CargoId) == null), Is.LessThanOrEqualTo(2),
            "pile rows took only the spare slots");
    }

    [Test]
    public void Views_ShowVolumeMassStoreAndListingState_AndTheSlotCount()
    {
        Clean(1);
        Stock("tungsten", 50); Stock("titanium", 50);
        Assert.That(StockRules.SetRange(_earth, "tungsten", null, null, null, 0), Is.Null);
        Assert.That(StockRules.SetRange(_earth, "titanium", null, null, null, 0), Is.Null);
        Assert.That(StockRules.SetRange(_earth, "stainless-steel", null, 5, null, null), Is.Null, "industry only");
        Row("tungsten", autoPriced: true, ask: 20m);
        Row("titanium", autoPriced: true, ask: 10m);
        Pass(post: true);

        CargoStorageView View() => new GameProjector(_game).ProjectEntity(_earth, _player.Id).GetView<CargoStorageView>()!;
        var view = View();
        var water = view.StockRules.Single(r => r.CargoId == "tungsten");
        var good = Info.Data.CargoGoods.GetAny("tungsten")!;
        Assert.That((water.VolumePerUnit, water.MassPerUnitKg, water.StoreTypeId), Is.EqualTo((good.VolumePerUnit, good.MassPerUnit, good.CargoTypeID)));
        Assert.That(water.ListingState, Is.EqualTo(StockListingState.Listed), "higher value: listed");
        Assert.That(view.StockRules.Single(r => r.CargoId == "titanium").ListingState, Is.EqualTo(StockListingState.NoSlot));
        Assert.That(view.StockRules.Single(r => r.CargoId == "stainless-steel").ListingState, Is.EqualTo(StockListingState.Idle));
        Assert.That((view.MarketSlotsUsed, view.MarketSlotsMax), Is.EqualTo((1, 1)));

        Assert.That(MarketSeat.Unseat(_earth, _earth.StarSysDateTime), Is.Null);
        if (_game.LocalHumanFactionId != _player.Id)
            Assert.Ignore("the start faction manages its market without a head");
        Assert.That(View().StockRules.Single(r => r.CargoId == "tungsten").ListingState, Is.EqualTo(StockListingState.NoHead));
    }
}
