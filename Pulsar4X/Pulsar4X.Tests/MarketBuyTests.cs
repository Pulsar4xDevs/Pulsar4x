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
        _start = Held;
    }

    PlaythroughReport Run(string steps)
    {
        var report = new PlaythroughReport();
        new ScriptRunner(_game, _faction, PlaythroughScript.Parse($"{{ \"steps\": [ {steps} ] }}"), report, Path.GetTempPath()).Run();
        return report;
    }

    static long HeldBid(Entity colony) => MarketBook.TryGet(colony, "electric-motor", out var l) ? l.BuyQuantity : 0;

    long Held => _earth.Blob<CargoStorageDB>().GetUnitsStoredByDesign(
        _faction.Blob<FactionInfoDB>().Data.CargoGoods.GetAny("electric-motor")!, false);

    /// <summary>
    /// Earth's electric motors at the start. Americas Compact sells motors and nothing on Earth uses them in these few days,
    /// so the targets sit 5,000 above the start. (These tests used water until 2026-12-23; Earth now drinks its water, so
    /// its stock moves every day.)
    /// </summary>
    long _start;
    long Target => _start + 5000;

    [Test]
    public void StockRuleMin_IsAMakeTarget_AndPostsNoBid()
    {
        // SetStockRule's Min is the industry's Make; only SetStockRange's MarketMin makes the market bid.
        Run($@"{{ ""marketHead"": {{ ""colony"": ""Earth"", ""commander"": ""first-available"" }} }},
              {{ ""stockRule"": {{ ""colony"": ""Earth"", ""item"": ""Electric Motor"", ""min"": {Target} }} }}, {{ ""days"": 5 }}");
        Assert.That(HeldBid(_earth), Is.EqualTo(0));
        Assert.That(Held, Is.EqualTo(_start), "nothing bought");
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
        Run(StartMarketBuy("electric-motor", Target, 5));
        // Americas Compact lists its electric motors at the seed ask; the player's bid now reaches it, so it fills with no further step.
        Assert.That(Held, Is.EqualTo(Target));
        var info = _faction.Blob<FactionInfoDB>();
        Assert.That(info.Money.GetCurrentFunds(), Is.LessThan(25_000_000m), "paid the ask");
    }

    [Test]
    public void TheMarketMinStep_MakesTheColonyBuy()
    {
        var report = Run($@"{{ ""marketHead"": {{ ""colony"": ""Earth"", ""commander"": ""first-available"" }} }},
              {{ ""marketMin"": {{ ""colony"": ""Earth"", ""item"": ""Electric Motor"", ""units"": {Target} }} }},
              {{ ""days"": 5 }}");
        Assert.That(report.Steps[1].Accepted, Is.True, report.Steps[1].Detail);
        Assert.That(report.Steps[1].Command, Does.StartWith("SetStockRangeCommand"));
        Assert.That(Held, Is.EqualTo(Target), "bought from Americas Compact up to the Market Min");
    }

    [Test]
    public void MarketMin_WithNoSeller_OpensAtTheFullSeedAsk_NotHalfOfIt()
    {
        Run(StartMarketBuy("silicon", 20000, 3));
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(MarketBook.TryGet(_earth, "silicon", out var mine), Is.True);
        Assert.That(mine.BuyQuantity, Is.GreaterThan(0));
        // Short of the MarketMin: the shortage bid sits above the seed ask, up to ShortageBidCap times it.
        decimal seedAsk = EnergyPricing.SeedAsk(_game, info, "silicon");
        Assert.That(mine.Bid, Is.GreaterThan(seedAsk).And.LessThanOrEqualTo(seedAsk * (decimal)StockRules.ShortageBidCap));
    }

    [Test]
    public void MarketMin_BidFollowsTheLowestReachableAsk()
    {
        Run(StartMarketBuy("space-crete", 5000, 3));
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        decimal seed = EnergyPricing.SeedAsk(_game, info, "space-crete");
        Assert.That(MarketBook.TryGet(_earth, "space-crete", out var before), Is.True);
        // Nothing in stock: the shortage bid is at its cap, ShortageBidCap times the opening bid (the seed ask here).
        Assert.That(before.Bid, Is.EqualTo(seed * (decimal)StockRules.ShortageBidCap));

        // A seller on Earth posts above the seed ask; the auto-priced bid follows it on the next market pass.
        if (!_earth.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        var bloc = colonyInfoDB.PlanetEntity.ColoniesOnBody().First(c => c.Id != _earth.Id);
        Assert.That(MarketBook.SetListing(bloc, new MarketListing { CargoId = "space-crete", SellQuantity = 100, Ask = seed + 2m }), Is.True);
        Run(@"{ ""days"": 3 }");
        Assert.That(MarketBook.TryGet(_earth, "space-crete", out var after), Is.True);
        Assert.That(after.Bid, Is.EqualTo((seed + 2m) * (decimal)StockRules.ShortageBidCap));
    }

    /// <summary>
    /// ADA-494: a water rule's Buy below (MarketMin) is the player's buy limit. Earth's water runway
    /// (<see cref="ColonyNeeds.HoldUnits"/>) is far above its stock, and the market used to bid for that runway as soon as
    /// any water rule gave it a bid, so it bought water with the stock above the limit, even at a limit of 0.
    /// </summary>
    [TestCase(0)]
    [TestCase(1)]
    public void AWaterRule_WithStockAboveItsBuyBelow_BuysNoWater(long marketMin)
    {
        string water = ColonyNeeds.Good(_earth, ColonyNeeds.WaterId);
        var cargo = _faction.Blob<FactionInfoDB>().Data.CargoGoods.GetAny(water)!;
        var storage = _earth.Blob<CargoStorageDB>();
        long WaterStock() => storage.GetUnitsStoredByDesign(cargo, false);
        // Drunk down to half the runway: still far above the buy limit, but under the runway the market used to bid for.
        long runway = ColonyNeeds.HoldUnits(_earth, water);
        storage.RemoveCargoByUnit(cargo, WaterStock() - runway / 2);
        Assert.That(WaterStock(), Is.GreaterThan(marketMin).And.LessThan(runway));

        Run(StartMarketBuy(water, marketMin, 1));
        for (int day = 0; day < 5; day++)
        {
            Assert.That(MarketBook.TryGet(_earth, water, out var listing) ? listing.BuyQuantity : 0, Is.EqualTo(0), $"no water bid on day {day}");
            Run(@"{ ""days"": 1 }");
        }
    }

    [Test]
    public void APlayerPricedBid_IsLeftAlone()
    {
        Run($@"{{ ""marketHead"": {{ ""colony"": ""Earth"", ""commander"": ""first-available"" }} }},
              {{ ""raw"": ""SetStockRangeCommand"", ""args"": {{ ""TargetEntityId"": {_earth.Id}, ""CargoId"": ""electric-motor"", ""MarketMin"": {Target} }} }},
              {{ ""raw"": ""SetMarketPolicyCommand"", ""args"": {{ ""TargetEntityId"": {_earth.Id}, ""CargoId"": ""electric-motor"", ""Min"": {Target}, ""Max"": 100000, ""AutoProduce"": false, ""Ask"": 0, ""Bid"": 0.01 }} }},
              {{ ""days"": 5 }}");
        Assert.That(Held, Is.EqualTo(_start), "nothing bought");
        Assert.That(MarketBook.TryGet(_earth, "electric-motor", out var l) && l.Bid == 0.01m, Is.True);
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
        Run(StartMarketBuy("electric-motor", Target, 5));
        Assert.That(Held, Is.EqualTo(Target));
        FactionSpawner.TickSystem(_game, Sol, Now);
        _game.NpcCompanies.UnmetSince[Sol.ID + ":electric-motor"] = Now.AddDays(-FactionSpawner.UnmetDays);
        FactionSpawner.TickSystem(_game, Sol, Now);
        Assert.That(Chartered("electric-motor"), Is.EqualTo(0));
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
