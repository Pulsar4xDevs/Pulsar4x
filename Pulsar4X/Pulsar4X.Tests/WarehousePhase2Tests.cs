using System;
using System.Linq;
using System.Collections.Generic;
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

/// <summary>Warehouse phase 2: no automatic refining on player colonies (E1), NPC starter rules (E3), the fill cap (Q4) and the warehouse admin (E5).</summary>
[TestFixture]
[NonParallelizable]
public class WarehousePhase2Tests : WarehouseRangeFixture
{
    ColonyMarketPolicyDB Policy
    {
        get
        {
            if (!_earth.TryGetDataBlob<ColonyMarketPolicyDB>(out var policy))
                _earth.SetDataBlob(policy = new ColonyMarketPolicyDB());
            return policy;
        }
    }

    PlanResult Offer() => new OfferStockPlan().Plan(_earth, new Goal(GoalType.OfferStock), _earth.StarSysDateTime);

    [Test]
    public void E1_PlayerColony_DoesNotRefineOnItsOwn_AndTheOldSteelRowIsDropped()
    {
        Assert.That(StockRules.IsPlayerColony(_earth), Is.True);
        Policy.Rows["stainless-steel"] = new MarketPolicyRow { CargoId = "stainless-steel", Max = 120 }; // what RunIndustryPlan wrote
        Assert.That(MarketBook.SetListing(_earth, new MarketListing { CargoId = "stainless-steel" }), Is.True);

        for (int pass = 0; pass < 3; pass++)
            Assert.That(Offer().Actions.OfType<IndustryOrder2>(), Is.Empty, "no automatic refining job");
        Assert.That(Policy.Rows.TryGetValue("stainless-steel", out var row) && !row.AutoPriced && row.Max == 120, Is.False,
            "the stray refining row is gone");
    }

    [Test]
    public void E3_NpcColoniesStartWithAdminRulesFromTheirMarketList_ThePlayerStartsEmpty()
    {
        Assert.That(StockRules.Get(_earth, "iron"), Is.Null);
        Assert.That(!_earth.TryGetDataBlob<ColonyStockRulesDB>(out var mine) || mine.Rules.Count == 0, Is.True, "no starter rules for the player");
        Assert.That(MarketSeat.HasHead(_earth), Is.False, "a player start has no market head");
        var mara = CommanderFactory.Create(_earth.Manager!, _player.Id, new CommanderDB("Mara", 1, CommanderTypes.Civilian));
        Assert.That(MarketSeat.Seat(_earth, mara, _earth.StarSysDateTime), Is.Null, "the player's market stays empty with a head too");
        Offer();
        Assert.That(Policy.Rows.Values.Where(r => r.AutoPriced), Is.Empty, "no pile rows on the player's market");
        if (!_earth.TryGetDataBlob<LogiBaseDB>(out var logiBaseDB)) throw new KeyNotFoundException(nameof(LogiBaseDB));
        Assert.That(logiBaseDB.Listings.Values.Where(l => !l.Relocation), Is.Empty, "the player's market starts empty");

        var npcs = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .Where(c => c.FactionOwnerID != _player.Id && c.TryGetDataBlob<ColonyStockRulesDB>(out var db) && db.Rules.Count > 0).ToList();
        Assert.That(npcs, Is.Not.Empty, "NPC colonies got starter rules");
        foreach (var npc in npcs)
        {
            if (!npc.TryGetDataBlob<ColonyStockRulesDB>(out var colonyStockRulesDB)) throw new KeyNotFoundException(nameof(ColonyStockRulesDB));
            var rules = colonyStockRulesDB.Rules.Values;
            if (!npc.TryGetDataBlob<ColonyMarketPolicyDB>(out var colonyMarketPolicyDB)) throw new KeyNotFoundException(nameof(ColonyMarketPolicyDB));
            var rows = colonyMarketPolicyDB.Rows;
            foreach (var rule in rules)
            {
                Assert.That(rule.AdminSet, Is.True, rule.CargoId);
                Assert.That(rows.ContainsKey(rule.CargoId), Is.True, $"{rule.CargoId}: a market row for each ruled item");
                var row = rows[rule.CargoId];
                if (row.Bid > 0 && row.UsePerDay > 0)
                    Assert.That(rule.MarketMin, Is.GreaterThan(0), $"{rule.CargoId}: a buy row holds hold-days x use");
            }
        }
    }

    [Test]
    public void Q4_ARuleThatWouldOverfillItsStoreIsRefused_LoweringIsAlwaysAllowed_AndTheCapIsShown()
    {
        if (!_earth.TryGetDataBlob<CargoStorageDB>(out var store)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        if (!_player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var iron = factionInfoDB.Data.CargoGoods.GetAny("iron")!;
        long cap = StockRules.MaxAllowedMin(_earth, "iron")!.Value;
        long stock = store.GetUnitsStoredByDesign(iron, false);
        Assert.That(cap, Is.GreaterThanOrEqualTo(stock));
        Assert.That(cap - stock, Is.EqualTo((long)Math.Floor(store.TypeStores[iron.CargoTypeID].FreeVolume / iron.VolumePerUnit + 1e-9)), "all free space");

        var refused = Send(new SetStockRangeCommand(_earth.Id, "iron", cap + 1, null, null, null));
        Assert.That(refused.Accepted, Is.False);
        Assert.That(refused.RejectionReason, Does.StartWith("Not enough").And.Contain($"At most {cap:N0}"));
        Assert.That(Send(new SetStockRuleCommand(_earth.Id, "iron", cap + 1, null)).Accepted, Is.False, "the make side too");
        Assert.That(Send(new SetStockRangeCommand(_earth.Id, "iron", cap, null, null, null)).Accepted, Is.True, "exactly full is fine");

        // The store is now spoken for: another good of the same store type cannot ask for more than it holds.
        var other = new[] { "titanium", "aluminium", "copper" }.Select(id => (_player.TryGetDataBlob<FactionInfoDB>(out var playerFactionInfoDB) ? playerFactionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB))).Data.CargoGoods.GetAny(id)!)
            .First(g => g.CargoTypeID == iron.CargoTypeID);
        long otherStock = store.GetUnitsStoredByDesign(other, false);
        Assert.That(StockRules.MaxAllowedMin(_earth, other.UniqueID), Is.EqualTo(otherStock));
        Assert.That(Send(new SetStockRangeCommand(_earth.Id, other.UniqueID, otherStock + 1, null, null, null)).Accepted, Is.False);
        Assert.That(Send(new SetStockRangeCommand(_earth.Id, other.UniqueID, otherStock, null, null, null)).Accepted, Is.True, "at stock adds nothing");

        // Lowering is always allowed, even while over: shrink the store under the rules, then lower iron by one.
        store.TypeStores[iron.CargoTypeID].FreeVolume = 0;
        Assert.That(Send(new SetStockRangeCommand(_earth.Id, "iron", cap - 1, null, null, null)).Accepted, Is.True);
        var view = new GameProjector(_game).ProjectEntity(_earth, _player.Id).GetView<CargoStorageView>()!;
        Assert.That(view.StockRules.Single(r => r.CargoId == "iron").MaxAllowedMin, Is.Not.Null);
    }

    CargoStorageView StorageView() => new GameProjector(_game).ProjectEntity(_earth, _player.Id).GetView<CargoStorageView>()!;

    [Test]
    public void E5_TheAdminIsOffForThePlayer_OnForNpcs_AndTheToggleTurnsItOn()
    {
        Assert.That(StockRules.AdminManagesWarehouse(_earth), Is.False, "off by default for the player");
        Assert.That(StorageView().AdminManagesWarehouse, Is.False);
        Assert.That(ManageWarehousePlan.Run(_earth, _earth.StarSysDateTime, force: true), Is.Zero, "nothing while off");

        var npc = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).First(c => c.FactionOwnerID != _player.Id);
        Assert.That(StockRules.AdminManagesWarehouse(npc), Is.True, "on by default for NPCs");

        Assert.That(Send(new SetAdminManagesWarehouse(_earth.Id, true)).Accepted, Is.True);
        Assert.That(StorageView().AdminManagesWarehouse, Is.True);
        long reserve = Pulsar4X.Energy.ColonyPowerProcessor.FuelReserveUnits(_earth, "fissile-fuels");
        Assume.That(reserve, Is.GreaterThan(0), "Earth's plants hold a fuel runway");
        Assert.That(ManageWarehousePlan.Run(_earth, _earth.StarSysDateTime), Is.GreaterThan(0), "turning it on runs it on the next pass");
        var fuel = StockRules.Get(_earth, "fissile-fuels")!;
        Assert.That(fuel.AdminSet, Is.True);
        Assert.That(fuel.MarketMin, Is.EqualTo(Math.Min(reserve, StockRules.MaxAllowedMin(_earth, "fissile-fuels") ?? reserve)), "the plants' runway");
        Assert.That(StorageView().StockRules.Single(r => r.CargoId == "fissile-fuels").AdminSet, Is.True);

        Assert.That(ManageWarehousePlan.Run(_earth, _earth.StarSysDateTime.AddDays(ManageWarehousePlan.IntervalDays - 1)), Is.Zero, "inside the interval");
        Assert.That(Send(new SetAdminManagesWarehouse(_earth.Id, false)).Accepted, Is.True);
        Assert.That(StockRules.AdminManagesWarehouse(_earth), Is.False);
    }

    [Test]
    public void E5_APlayerEdit_MakesTheRulePlayerSet_AndTheAdminNeverTouchesIt()
    {
        Assert.That(StockRules.SetAdminManagesWarehouse(_earth, true), Is.Null);
        ManageWarehousePlan.Run(_earth, _earth.StarSysDateTime, force: true);
        Assume.That(StockRules.Get(_earth, "fissile-fuels")?.AdminSet, Is.True);

        Assert.That(Send(new SetStockRangeCommand(_earth.Id, "fissile-fuels", 5, null, null, null)).Accepted, Is.True);
        Assert.That(StockRules.Get(_earth, "fissile-fuels")!.AdminSet, Is.False, "the player's edit takes the rule over");
        ManageWarehousePlan.Run(_earth, _earth.StarSysDateTime.AddDays(ManageWarehousePlan.IntervalDays), force: true);
        var rule = StockRules.Get(_earth, "fissile-fuels")!;
        Assert.That((rule.MarketMin, rule.AdminSet), Is.EqualTo(((long?)5, false)), "left alone");
    }

    [Test]
    public void E5_NpcAdminRules_ReplaceTheThinnestPileRefining_AndEverythingSurvivesSaveAndLoad()
    {
        var npc = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .First(c => c.FactionOwnerID != _player.Id && c.HasDataBlob<LogiBaseDB>() && c.HasDataBlob<IndustryAbilityDB>());
        var plan = new OfferStockPlan().Plan(npc, new Goal(GoalType.OfferStock), npc.StarSysDateTime);
        Assert.That(plan.Actions.OfType<IndustryOrder2>(), Is.Empty, "no thinnest-pile refining batch while the admin manages");
        if (!npc.TryGetDataBlob<ColonyStockRulesDB>(out var db)) throw new KeyNotFoundException(nameof(ColonyStockRulesDB));
        Assert.That(db.LastAdminPass, Is.EqualTo(npc.StarSysDateTime), "the admin ran from Offer stock");

        Assert.That(StockRules.SetAdminManagesWarehouse(_earth, true), Is.Null);
        ManageWarehousePlan.Run(_earth, _earth.StarSysDateTime, force: true);
        Assert.That(Send(new SetStockRangeCommand(_earth.Id, "iron", null, null, null, 0)).Accepted, Is.True);
        string json = Game.Save(_game);
        var loaded = Game.Load(json);
        var earth = loaded.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).Single(c => c.Id == _earth.Id);
        if (!earth.TryGetDataBlob<ColonyStockRulesDB>(out var rules)) throw new KeyNotFoundException(nameof(ColonyStockRulesDB));
        Assert.That((rules.AdminManages, rules.LastAdminPass), Is.EqualTo(((bool?)true, (DateTime?)_earth.StarSysDateTime)));
        Assert.That(rules.Rules["iron"].AdminSet, Is.False);
        Assert.That(rules.Rules.Values.Any(r => r.AdminSet), Is.True);

        var old = Newtonsoft.Json.JsonConvert.DeserializeObject<StockRule>(@"{ ""CargoId"": ""iron"", ""Min"": 5 }")!;
        Assert.That(old.AdminSet, Is.False, "an older save's rule is player-set");
    }
}
