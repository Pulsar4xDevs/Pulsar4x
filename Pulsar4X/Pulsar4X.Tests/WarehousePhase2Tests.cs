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
}
