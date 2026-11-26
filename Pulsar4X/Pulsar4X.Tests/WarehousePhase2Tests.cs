using System;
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
        Assert.That(MarketSeat.HasHead(_earth), Is.True, "Earth starts with a market head");
        Offer();
        Assert.That(Policy.Rows.Values.Where(r => r.AutoPriced), Is.Empty, "no pile rows on the player's market");
        Assert.That(_earth.GetDataBlob<LogiBaseDB>().Listings.Values.Where(l => !l.Relocation), Is.Empty, "the player's market starts empty");

        var npcs = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .Where(c => c.FactionOwnerID != _player.Id && c.TryGetDataBlob<ColonyStockRulesDB>(out var db) && db.Rules.Count > 0).ToList();
        Assert.That(npcs, Is.Not.Empty, "NPC colonies got starter rules");
        foreach (var npc in npcs)
        {
            var rules = npc.GetDataBlob<ColonyStockRulesDB>().Rules.Values;
            var rows = npc.GetDataBlob<ColonyMarketPolicyDB>().Rows;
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
        var store = _earth.GetDataBlob<CargoStorageDB>();
        var iron = _player.GetDataBlob<FactionInfoDB>().Data.CargoGoods.GetAny("iron")!;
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
        var other = new[] { "titanium", "aluminium", "copper" }.Select(id => _player.GetDataBlob<FactionInfoDB>().Data.CargoGoods.GetAny(id)!)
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
}
