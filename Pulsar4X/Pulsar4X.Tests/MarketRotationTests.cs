using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using GameEngine.People;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Logistics;
using Pulsar4X.People;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>Market-head slot rotation (MarketRotation): holding margin, fills, waiting, admin weights, NPC pile threshold.</summary>
[TestFixture]
[NonParallelizable]
public class MarketRotationTests : WarehouseRangeFixture
{
    FactionInfoDB Info => _player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB));
    LogiBaseDB Book => _earth.TryGetDataBlob<LogiBaseDB>(out var logiBaseDB) ? logiBaseDB : throw new KeyNotFoundException(nameof(LogiBaseDB));
    ColonyMarketPolicyDB Policy => _earth.TryGetDataBlob<ColonyMarketPolicyDB>(out var colonyMarketPolicyDB) ? colonyMarketPolicyDB : throw new KeyNotFoundException(nameof(ColonyMarketPolicyDB));
    DateTime Now => _earth.StarSysDateTime;

    void Clean(int capacity)
    {
        if (!_earth.HasDataBlob<ColonyMarketPolicyDB>())
            _earth.SetDataBlob(new ColonyMarketPolicyDB());
        Policy.Rows.Clear();
        Book.Listings.Clear();
        Book.PriceHistory.Clear();
        Book.Capacity = capacity;
        if (!_earth.TryGetDataBlob<IndustryAbilityDB>(out var industryAbilityDB)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
        foreach (var line in industryAbilityDB.ProductionLines.Values)
            line.Jobs.Clear();
        if (!MarketSeat.HasHead(_earth))
            Assert.That(MarketSeat.Seat(_earth, CommanderFactory.Create(_earth.Manager!, _player.Id, new CommanderDB("Mara", 1, CommanderTypes.Civilian)), Now), Is.Null);
    }

    static void Stock(Entity colony, FactionInfoDB info, string id, long units)
    {
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var store)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        var good = info.Data.CargoGoods.GetAny(id)!;
        long have = store.GetUnitsStored(good, false);
        if (units > have)
            store.AddCargoByUnit(good, units - have);
        else if (units < have)
            store.RemoveCargoByUnit(good, have - units);
    }

    void Stock(string id, long units) => Stock(_earth, Info, id, units);

    MarketPolicyRow Row(string id, bool autoPriced, decimal ask = 10m)
        => Policy.Rows[id] = new MarketPolicyRow { CargoId = id, AutoPriced = autoPriced, Ask = ask };

    /// <summary>Gives the row a standing listing, as if it had held a slot since <paramref name="since"/>.</summary>
    void Holding(string id, DateTime since)
    {
        Assert.That(MarketBook.SetListing(_earth, new MarketListing { CargoId = id, Ask = Policy.Rows[id].Ask, SellQuantity = 1 }), Is.True);
        Policy.Rows[id].ListedSince = since;
    }

    List<string> Pass()
    {
        var plan = new RunMarketPlan().Plan(_earth, new Goal(GoalType.RunMarket), Now);
        var field = typeof(PostMarketListingAction).GetField("_listing", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var listings = plan.Actions.OfType<PostMarketListingAction>().Select(a => (MarketListing)field.GetValue(a)!).ToList();
        foreach (var listing in listings)
            Assert.That(MarketBook.SetListing(_earth, listing), Is.True);
        return listings.Select(l => l.CargoId).ToList();
    }

    IEnumerable<string> Log => (_earth.TryGetDataBlob<ShipLogDB>(out var shipLogDB) ? shipLogDB : throw new KeyNotFoundException(nameof(ShipLogDB))).Entries.Select(e => e.Text);

    [Test]
    public void Holding_ARecentHolderKeepsItsSlot_UntilAChallengerClearlyBeatsIt_OrItsMinimumTimeIsUp()
    {
        // Rows with the player's prices, so the asks stay put; value = units x 10.
        Clean(1);
        Stock("titanium", 1_000); Stock("tungsten", 1_100);
        Row("titanium", autoPriced: false); Row("tungsten", autoPriced: false);
        Holding("titanium", Now.AddDays(-2));
        Pass();
        Assert.That(MarketBook.TryGet(_earth, "titanium", out _), Is.True, "10% better is not enough within 7 days");
        Assert.That(Policy.Rows["titanium"].SlotScore, Does.Contain("holding 1.25"));
        Assert.That(Policy.Rows["tungsten"].NoSlot, Is.True);

        Stock("tungsten", 1_300);
        Pass();
        Assert.That(MarketBook.TryGet(_earth, "tungsten", out _), Is.True, "30% better wins");
        Assert.That(MarketBook.TryGet(_earth, "titanium", out _), Is.False);
        Assert.That(Policy.Rows["tungsten"].ListedSince, Is.EqualTo(Now));
        Assert.That(Log, Has.Some.Contains("lost its slot for"), "the eviction is logged with both scores");

        Clean(1);
        Stock("tungsten", 1_100);
        Row("titanium", autoPriced: false); Row("tungsten", autoPriced: false);
        Holding("titanium", Now.AddDays(-(MarketRotation.MinListingDays + 1)));
        Pass();
        Assert.That(MarketBook.TryGet(_earth, "tungsten", out _), Is.True, "after the minimum time a 10% better row wins");
    }

    [Test]
    public void Fills_AStaleListingLosesItsSlot_WhileOneThatTradesKeepsIt()
    {
        Clean(1);
        Stock("titanium", 1_000); Stock("tungsten", 700);
        Row("titanium", autoPriced: false); Row("tungsten", autoPriced: false);
        Holding("titanium", Now.AddDays(-(MarketRotation.StaleAfterDays + 1)));
        Pass();
        Assert.That(MarketBook.TryGet(_earth, "tungsten", out _), Is.True, "no fills in 30 days: 10,000 x 0.5 < 7,000");
        Assert.That(Policy.Rows["titanium"].SlotScore, Does.Contain("no fills"));

        Clean(1);
        Row("titanium", autoPriced: false); Row("tungsten", autoPriced: false);
        Holding("titanium", Now.AddDays(-(MarketRotation.StaleAfterDays + 1)));
        Book.PriceHistory["titanium"] = new TieredHistory<PriceBucket> { Daily = new List<PriceBucket> { new() { Day = Now.Date.AddDays(-3), Volume = 40 } } };
        Pass();
        Assert.That(MarketBook.TryGet(_earth, "titanium", out _), Is.True, "it trades: 10,000 x 1.25 keeps the slot");
        Assert.That(Policy.Rows["titanium"].SlotScore, Does.Contain("fills 1.25"));
    }

    [Test]
    public void Waiting_ARuledRowStuckWithoutASlot_AgesUpAndGetsItsTurn()
    {
        Clean(1);
        Stock("titanium", 1_000); Stock("tungsten", 500);
        foreach (var id in new[] { "titanium", "tungsten" })
        {
            Assert.That(StockRules.SetRange(_earth, id, null, null, null, 0), Is.Null);
            Row(id, autoPriced: true);
        }
        Pass();
        Assert.That(MarketBook.TryGet(_earth, "titanium", out _), Is.True);
        Assert.That(Policy.Rows["tungsten"].NoSlotSince, Is.EqualTo(Now), "starts waiting");

        Policy.Rows["tungsten"].NoSlotSince = Now.AddDays(-30);
        Pass();
        Assert.That(MarketBook.TryGet(_earth, "tungsten", out _), Is.True, "waited 30 days: x4 beats the holder");
        Assert.That(Policy.Rows["tungsten"].NoSlotSince, Is.Null);
        Assert.That(Policy.Rows["titanium"].NoSlotSince, Is.EqualTo(Now), "and the old holder waits its turn");
    }

    [Test]
    public void AdminGoals_WeightPlantFuelAndConstructionInputs()
    {
        Clean(1);
        var row = new MarketPolicyRow { CargoId = "fissile-fuels", AutoPriced = true };
        Assume.That(Pulsar4X.Energy.ColonyPowerProcessor.FuelReserveUnits(_earth, "fissile-fuels"), Is.GreaterThan(0));
        Assert.That(StockRules.SetAdminManagesWarehouse(_earth, false), Is.Null);
        Assert.That(MarketRotation.Score(_earth, row, "fissile-fuels", 1_000m, 2, false, Now).Score, Is.EqualTo(1_000));
        Assert.That(StockRules.SetAdminManagesWarehouse(_earth, true), Is.Null);
        var fuel = MarketRotation.Score(_earth, row, "fissile-fuels", 1_000m, 2, false, Now);
        Assert.That(fuel.Score, Is.EqualTo(2_000));
        Assert.That(fuel.Note, Does.Contain("plant fuel 2"));

        if (!_earth.TryGetDataBlob<IndustryAbilityDB>(out var earthIndustryAbilityDB)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
        earthIndustryAbilityDB.ProductionLines.Values.First().Jobs.Add(new IndustryJob(Info, "stainless-steel"));
        string input = MarketRotation.JobInputs(_earth, "iron") > 0 ? "iron" : MarketRotation.JobInputs(_earth, "chromium") > 0 ? "chromium" : "";
        Assume.That(input, Is.Not.Empty);
        Assert.That(MarketRotation.Score(_earth, row, input, 1_000m, 2, false, Now).Score, Is.EqualTo(1_500));
    }

    [Test]
    public void PlayerPricedRows_StayOnTop()
    {
        Clean(1);
        Stock("titanium", 1); Stock("stainless-steel", 100_000);
        Row("titanium", autoPriced: false);
        Assert.That(StockRules.SetRange(_earth, "stainless-steel", null, null, null, 0), Is.Null);
        Row("stainless-steel", autoPriced: true).NoSlotSince = Now.AddDays(-365);
        Book.PriceHistory["stainless-steel"] = new TieredHistory<PriceBucket> { Daily = new List<PriceBucket> { new() { Day = Now.Date, Volume = 1_000 } } };
        Assert.That(Pass(), Is.EqualTo(new[] { "titanium" }), "a tiny priced row beats a huge, trading, long-waiting ruled row");
    }

    [Test]
    public void TheScoreBreakdown_IsOnTheWarehouseView()
    {
        Clean(1);
        Stock("tungsten", 500);
        Assert.That(StockRules.SetRange(_earth, "tungsten", null, null, null, 0), Is.Null);
        Row("tungsten", autoPriced: true);
        Pass();
        var view = new GameProjector(_game).ProjectEntity(_earth, _player.Id).GetView<CargoStorageView>()!;
        Assert.That(view.StockRules.Single(r => r.CargoId == "tungsten").SlotScore, Does.StartWith("value ").And.Contain(" = "));

        var old = Newtonsoft.Json.JsonConvert.DeserializeObject<MarketPolicyRow>(@"{ ""CargoId"": ""iron"", ""NoSlot"": true }")!;
        Assert.That((old.ListedSince, old.NoSlotSince), Is.EqualTo(((DateTime?)null, (DateTime?)null)), "older saves load null");
    }

    [Test]
    public void Npc_OffersOnlyPilesWorthSelling()
    {
        var npc = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .First(c => c.FactionOwnerID != _player.Id && c.HasDataBlob<LogiBaseDB>() && c.HasDataBlob<CargoStorageDB>());
        if (!npc.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(StockRules.SetAdminManagesWarehouse(npc, false), Is.Null);
        if (!npc.HasDataBlob<ColonyMarketPolicyDB>())
            npc.SetDataBlob(new ColonyMarketPolicyDB());
        if (!npc.TryGetDataBlob<ColonyMarketPolicyDB>(out var policy)) throw new KeyNotFoundException(nameof(ColonyMarketPolicyDB));
        if (!npc.TryGetDataBlob<LogiBaseDB>(out var book)) throw new KeyNotFoundException(nameof(LogiBaseDB));
        book.Listings.Clear();
        book.Capacity = 50;
        decimal ask = Pulsar4X.Energy.EnergyPricing.SeedAsk(_game, info.Data, "stainless-steel");
        foreach (var id in new[] { "titanium", "stainless-steel" })
        {
            StockRules.Clear(npc, id);
            policy.Rows.Remove(id);
        }
        Stock(npc, info, "titanium", 1);
        Stock(npc, info, "stainless-steel", (long)Math.Ceiling(MarketRotation.PileMinValue / ask) * 3);
        policy.Rows["titanium"] = new MarketPolicyRow { CargoId = "titanium", AutoPriced = true, Ask = 1m };

        new OfferStockPlan().Plan(npc, new Goal(GoalType.OfferStock), npc.StarSysDateTime);

        Assert.That(policy.Rows.ContainsKey("titanium"), Is.False, "a one-unit pile is not worth a slot: its old row is dropped");
        Assert.That(policy.Rows.ContainsKey("stainless-steel"), Is.True, "a real surplus gets a row");
    }
}
