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
}
