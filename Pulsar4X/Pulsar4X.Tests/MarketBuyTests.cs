using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Logistics;
using Pulsar4X.Playthrough;
using Pulsar4X.Storage;
using Pulsar4X.Energy;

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

    long Water => (_earth.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB) ? cargoStorageDB : throw new KeyNotFoundException(nameof(CargoStorageDB))).GetUnitsStoredByDesign(
        (_faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB))).Data.CargoGoods.GetAny("water")!, false);

    /// <summary>Earth's ocean fills its water to ColonyNeeds.LocalWaterStock free; the water targets here sit above it.</summary>
    const long WaterTarget = ColonyNeeds.LocalWaterStock + 5000;

    [Test]
    public void StockRuleMin_IsAMakeTarget_AndPostsNoBid()
    {
        // SetStockRule's Min is the industry's Make; only SetStockRange's MarketMin makes the market bid.
        Run($@"{{ ""marketHead"": {{ ""colony"": ""Earth"", ""commander"": ""first-available"" }} }},
              {{ ""stockRule"": {{ ""colony"": ""Earth"", ""item"": ""Water"", ""min"": {WaterTarget} }} }}, {{ ""days"": 5 }}");
        Assert.That(WaterBid(_earth), Is.EqualTo(0));
        Assert.That(Water, Is.EqualTo(ColonyNeeds.LocalWaterStock), "only the free water; nothing bought");
    }

    string StartMarketBuy(string cargo, long marketMin, int days) => $@"{{ ""marketHead"": {{ ""colony"": ""Earth"", ""commander"": ""first-available"" }} }},
              {{ ""raw"": ""SetStockRangeCommand"", ""args"": {{ ""TargetEntityId"": {_earth.Id}, ""CargoId"": ""{cargo}"", ""MarketMin"": {marketMin} }} }},
              {{ ""days"": {days} }}";

    StarSystem Sol => (StarSystem)_earth.Manager!;

    [Test]
    public void ThePlayerColony_IsRecognisedAsThePlayers()
        => Assert.That(StockRules.IsPlayerColony(_earth), Is.True);

    [Test]
    public void MarketMin_OpensTheBidAtTheBestSameBodyAsk_AndBuysFromTheBloc()
    {
        Run(StartMarketBuy("water", WaterTarget, 5));
        // Americas Compact lists 50000 water at the seed ask; the player's bid now reaches it, so it fills with no further step.
        Assert.That(Water, Is.EqualTo(WaterTarget));
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(info.Money.GetCurrentFunds(), Is.LessThan(25_000_000m), "paid the ask");
    }

    [Test]
    public void TheMarketMinStep_MakesTheColonyBuy()
    {
        var report = Run($@"{{ ""marketHead"": {{ ""colony"": ""Earth"", ""commander"": ""first-available"" }} }},
              {{ ""marketMin"": {{ ""colony"": ""Earth"", ""item"": ""Water"", ""units"": {WaterTarget} }} }},
              {{ ""days"": 5 }}");
        Assert.That(report.Steps[1].Accepted, Is.True, report.Steps[1].Detail);
        Assert.That(report.Steps[1].Command, Does.StartWith("SetStockRangeCommand"));
        Assert.That(Water, Is.EqualTo(WaterTarget), "bought from Americas Compact up to the Market Min");
    }

    [Test]
    public void MarketMin_WithNoSeller_OpensAtTheFullSeedAsk_NotHalfOfIt()
    {
        Run(StartMarketBuy("silicon", 20000, 3));
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(MarketBook.TryGet(_earth, "silicon", out var mine), Is.True);
        Assert.That(mine.BuyQuantity, Is.GreaterThan(0));
        Assert.That(mine.Bid, Is.EqualTo(EnergyPricing.SeedAsk(_game, info, "silicon")));
    }

    [Test]
    public void MarketMin_BidFollowsTheLowestReachableAsk()
    {
        Run(StartMarketBuy("space-crete", 5000, 3));
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        decimal seed = EnergyPricing.SeedAsk(_game, info, "space-crete");
        Assert.That(MarketBook.TryGet(_earth, "space-crete", out var before), Is.True);
        Assert.That(before.Bid, Is.EqualTo(seed));

        // A seller on Earth posts above the seed ask; the auto-priced bid follows it on the next market pass.
        if (!_earth.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        var bloc = colonyInfoDB.PlanetEntity.ColoniesOnBody().First(c => c.Id != _earth.Id);
        Assert.That(MarketBook.SetListing(bloc, new MarketListing { CargoId = "space-crete", SellQuantity = 100, Ask = seed + 2m }), Is.True);
        Run(@"{ ""days"": 3 }");
        Assert.That(MarketBook.TryGet(_earth, "space-crete", out var after), Is.True);
        Assert.That(after.Bid, Is.EqualTo(seed + 2m));
    }

    [Test]
    public void APlayerPricedBid_IsLeftAlone()
    {
        Run($@"{{ ""marketHead"": {{ ""colony"": ""Earth"", ""commander"": ""first-available"" }} }},
              {{ ""raw"": ""SetStockRangeCommand"", ""args"": {{ ""TargetEntityId"": {_earth.Id}, ""CargoId"": ""water"", ""MarketMin"": {WaterTarget} }} }},
              {{ ""raw"": ""SetMarketPolicyCommand"", ""args"": {{ ""TargetEntityId"": {_earth.Id}, ""CargoId"": ""water"", ""Min"": {WaterTarget}, ""Max"": 100000, ""AutoProduce"": false, ""Ask"": 0, ""Bid"": 0.01 }} }},
              {{ ""days"": 5 }}");
        Assert.That(Water, Is.EqualTo(ColonyNeeds.LocalWaterStock), "only the free water; nothing bought");
        Assert.That(MarketBook.TryGet(_earth, "water", out var l) && l.Bid == 0.01m, Is.True);
    }

    // ---- charter from player demand ----

    DateTime Now => _game.TimePulse.GameGlobalDateTime;

    int Chartered(string cargo) => _game.NpcCompanies.Spawned.Count(c => c.CargoId == cargo);

    void CharterPass()
    {
        // The unmet window is 180 days; start it now and let it run out, as the Phase 9 tests do.
        FactionSpawner.TickSystem(_game, Sol, Now);
        _game.NpcCompanies.UnmetSince[Sol.ID + ":silicon"] = Now.AddDays(-FactionSpawner.UnmetDays);
        FactionSpawner.TickSystem(_game, Sol, Now);
    }

    [Test]
    public void PlayerDemand_UnfilledAtTheFullPriceForTheWindow_ChartersACompany_SponsoredByABloc()
    {
        Run(StartMarketBuy("silicon", 20000, 3));
        Assert.That(Chartered("silicon"), Is.EqualTo(0));
        CharterPass();
        Assert.That(Chartered("silicon"), Is.EqualTo(1), "a silicon company was chartered for the player's bid");
        var spawned = _game.NpcCompanies.Spawned.Single(c => c.CargoId == "silicon");
        Assert.That(spawned.SponsorFactionId, Is.Not.EqualTo(_faction.Id), "a bloc pays for the charter");
        if (!_game.Factions[spawned.SponsorFactionId].TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(factionInfoDB.NpcEconomy, Is.True);
    }

    [Test]
    public void PlayerDemand_BelowTheFullPrice_DoesNotCharter()
    {
        Run($@"{{ ""marketHead"": {{ ""colony"": ""Earth"", ""commander"": ""first-available"" }} }},
              {{ ""raw"": ""SetStockRangeCommand"", ""args"": {{ ""TargetEntityId"": {_earth.Id}, ""CargoId"": ""silicon"", ""MarketMin"": 20000 }} }},
              {{ ""raw"": ""SetMarketPolicyCommand"", ""args"": {{ ""TargetEntityId"": {_earth.Id}, ""CargoId"": ""silicon"", ""Min"": 20000, ""Max"": 100000, ""AutoProduce"": false, ""Ask"": 0, ""Bid"": 0.01 }} }},
              {{ ""days"": 3 }}");
        CharterPass();
        Assert.That(Chartered("silicon"), Is.EqualTo(0));
    }

    [Test]
    public void PlayerDemand_FilledByASeller_DoesNotCharter()
    {
        Run(StartMarketBuy("water", WaterTarget, 5));
        Assert.That(Water, Is.EqualTo(WaterTarget));
        FactionSpawner.TickSystem(_game, Sol, Now);
        _game.NpcCompanies.UnmetSince[Sol.ID + ":water"] = Now.AddDays(-FactionSpawner.UnmetDays);
        FactionSpawner.TickSystem(_game, Sol, Now);
        Assert.That(Chartered("water"), Is.EqualTo(0));
    }

    [Test]
    public void ALiveCompanyForAGood_BlocksASecondCharterOfThatGood()
    {
        Run(StartMarketBuy("silicon", 20000, 3));
        CharterPass();
        Assert.That(Chartered("silicon"), Is.EqualTo(1));
        var first = _game.NpcCompanies.Spawned.Single(c => c.CargoId == "silicon");
        Assert.That(_game.Factions.ContainsKey(first.FactionId), Is.True);

        // The six-month system cooldown would also block; clear it so only the same-cargo gate applies.
        _game.NpcCompanies.LastSpawnBySystem[Sol.ID] = Now.AddDays(-FactionSpawner.CooldownDays);
        _game.NpcCompanies.UnmetSince[Sol.ID + ":silicon"] = Now.AddDays(-FactionSpawner.UnmetDays);
        FactionSpawner.TickSystem(_game, Sol, Now);
        Assert.That(Chartered("silicon"), Is.EqualTo(1), "a live silicon company already supplies this system");

        var sponsor = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .First(c => c.FactionOwnerID == first.SponsorFactionId);
        Assert.That(FactionSpawner.TrySpawn(_game, Sol, "silicon", sponsor, Now), Is.Null,
            "TrySpawn also refuses a second live company for the same good");
        Assert.That(Chartered("silicon"), Is.EqualTo(1));
    }
}
