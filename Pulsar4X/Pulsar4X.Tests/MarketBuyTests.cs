using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Logistics;
using Pulsar4X.Playthrough;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>Why a player's market bid for goods only NPCs make never filled (EarlyTech headless play, 2 Dec 2026).</summary>
[TestFixture]
[NonParallelizable]
public class MarketBuyTests
{
    Game _game = null!;
    Entity _faction = null!;
    Entity _earth = null!;

    [SetUp]
    public void SetUp()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 12345678);
        (_game, _faction) = (created.Game, created.Faction);
        _earth = ScriptRunner.Colonies(_game, _faction).Single();
    }

    PlaythroughReport Run(string steps)
    {
        var report = new PlaythroughReport();
        new ScriptRunner(_game, _faction, PlaythroughScript.Parse($"{{ \"steps\": [ {steps} ] }}"), report, Path.GetTempPath()).Run();
        return report;
    }

    static long WaterBid(Entity colony) => MarketBook.TryGet(colony, "water", out var l) ? l.BuyQuantity : 0;

    long Water => _earth.GetDataBlob<CargoStorageDB>().GetUnitsStoredByDesign(
        _faction.GetDataBlob<FactionInfoDB>().Data.CargoGoods.GetAny("water")!, false);

    [Test]
    public void StockRuleMin_IsAMakeTarget_AndPostsNoBid()
    {
        // SetStockRule's Min is the industry's Make; only SetStockRange's MarketMin makes the market bid.
        Run(@"{ ""marketHead"": { ""colony"": ""Earth"", ""commander"": ""first-available"" } },
              { ""stockRule"": { ""colony"": ""Earth"", ""item"": ""Water"", ""min"": 5000 } }, { ""days"": 5 }");
        Assert.That(WaterBid(_earth), Is.EqualTo(0));
        Assert.That(Water, Is.EqualTo(0));
    }

    [Test]
    public void MarketMin_PostsABid_ButTheSeedBidIsHalfTheAsk_SoNothingFills()
    {
        Run($@"{{ ""marketHead"": {{ ""colony"": ""Earth"", ""commander"": ""first-available"" }} }},
              {{ ""raw"": ""SetStockRangeCommand"", ""args"": {{ ""TargetEntityId"": {_earth.Id}, ""CargoId"": ""water"", ""MarketMin"": 5000 }} }},
              {{ ""days"": 10 }}");
        Assert.That(MarketBook.TryGet(_earth, "water", out var mine), Is.True);
        Assert.That(mine.BuyQuantity, Is.EqualTo(5000));
        var seller = _earth.GetDataBlob<ColonyInfoDB>().PlanetEntity.ColoniesOnBody()
            .Select(c => MarketBook.TryGet(c, "water", out var l) && l.SellQuantity > 0 ? l : null).Single(l => l != null)!;
        Assert.That(mine.Bid, Is.LessThan(seller.Ask), "a same-body buy only fills when the bid reaches the ask");
        Assert.That(Water, Is.EqualTo(0));
    }

    [Test]
    public void ABidAtOrAboveTheNpcAsk_BuysWaterFromTheBlocOnTheSameBody()
    {
        Run($@"{{ ""marketHead"": {{ ""colony"": ""Earth"", ""commander"": ""first-available"" }} }},
              {{ ""raw"": ""SetStockRangeCommand"", ""args"": {{ ""TargetEntityId"": {_earth.Id}, ""CargoId"": ""water"", ""MarketMin"": 5000 }} }},
              {{ ""raw"": ""SetMarketPolicyCommand"", ""args"": {{ ""TargetEntityId"": {_earth.Id}, ""CargoId"": ""water"", ""Min"": 5000, ""Max"": 100000, ""AutoProduce"": false, ""Ask"": 0, ""Bid"": 1.0 }} }},
              {{ ""days"": 5 }}");
        Assert.That(Water, Is.EqualTo(5000));
    }
}
