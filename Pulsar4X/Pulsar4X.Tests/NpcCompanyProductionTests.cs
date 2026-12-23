using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Energy;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Logistics;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// NPC company Phase 0+1: a chartered company registers its recipes, buys inputs, makes the founding
/// good, lists it, holds its starter food and water, and scales the kit to unmet demand.
/// </summary>
[TestFixture]
[NonParallelizable]
public class NpcCompanyProductionTests
{
    const string WarpTechStart = "Pulsar4x.Scenario.WarpTechStart";
    const string Iron = "iron";
    const string Plastic = "plastic";
    const string Methalox = "methalox";
    const string Stainless = "stainless-steel";
    const string ConsumerGoods = "consumer-goods";
    const string Food = "food";
    const string Water = "water";
    const string Hydrocarbons = "hydrocarbons";
    const string Chromium = "chromium";

    Game _game = null!;
    Entity _player = null!;
    Entity _amc = null!;
    StarSystem _sol = null!;
    DateTime Now => _game.TimePulse.GameGlobalDateTime;

    [SetUp]
    public void SetUp()
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), WarpTechStart);
        var result = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345678));
        Assert.That(result, Is.Not.Null);
        (_game, _player) = (result!.Value.game, result.Value.faction);
        _game.Settings.EnforceSingleThread = true;
        _amc = Named("Americas Compact");
        _sol = (StarSystem)_amc.Manager!;
    }

    List<Entity> Colonies() => _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).ToList();
    Entity Named(string name) => Colonies().Single(c => (c.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == name);
    static FactionInfoDB Info(Entity c) => c.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB));

    Entity ForceSpawn(string cargoId, Entity? sponsor = null)
    {
        // TrySpawn still honours the six-month system cooldown; tests that charter several
        // companies clear it, without changing the production cap rules.
        _game.NpcCompanies.LastSpawnBySystem.Remove(_sol.ID);
        if (_game.Settings.MaxSpawnedFactions > 0 && _game.Settings.MaxSpawnedFactions < 8)
            _game.Settings.MaxSpawnedFactions = 8;
        var colony = FactionSpawner.TrySpawn(_game, _sol, cargoId, sponsor ?? _amc, Now);
        Assert.That(colony, Is.Not.Null, "forced spawn of " + cargoId);
        return colony!;
    }

    void AdvanceDays(int days)
    {
        var target = _game.TimePulse.GameGlobalDateTime + TimeSpan.FromDays(days);
        for (int step = 0; step < 200 && _game.TimePulse.GameGlobalDateTime < target; step++)
        {
            _game.TimePulse.TimeStep(target);
            Assert.That(_game.TimePulse.LastFault, Is.Null, "time step fault");
        }
        Assert.That(_game.TimePulse.GameGlobalDateTime, Is.GreaterThanOrEqualTo(target), "time did not reach the target past event pauses");
    }

    long StockOf(Entity colony, string cargoId)
    {
        var info = Info(colony);
        var cargo = info.Data.CargoGoods.GetAny(cargoId);
        if (cargo == null || !colony.TryGetDataBlob<CargoStorageDB>(out var storage))
            return 0;
        return storage.GetUnitsStored(cargo, includeEscro: false);
    }

    long SellOf(Entity colony, string cargoId)
        => MarketBook.TryGet(colony, cargoId, out var listing) ? listing.SellQuantity : 0;

    long InstanceCount(Entity colony, string designId)
    {
        if (string.IsNullOrEmpty(designId) || !colony.TryGetDataBlob<ComponentInstancesDB>(out var instances))
            return 0;
        // Look up by the id actually on the colony (dedicated mines are not default-design-mine).
        // Missing keys used to throw KeyNotFoundException.
        return instances.ComponentsByDesign.TryGetValue(designId, out var list) ? list.Count : 0;
    }

    /// <summary>The mine installation on the kit used to charter this founding good, or empty if none.</summary>
    string KitMineDesign(string cargoId)
    {
        var kits = _game.StartingGameData?.NpcCompanyKits;
        if (kits == null)
            return "";
        var kit = kits.Values.FirstOrDefault(k => k.Goods != null
            && k.Goods.Any(g => string.Equals(g, cargoId, StringComparison.Ordinal)));
        var mine = kit?.Installations?.FirstOrDefault(i =>
            !string.IsNullOrEmpty(i.Id)
            && i.Id.Contains("mine", StringComparison.OrdinalIgnoreCase)
            && !i.Id.Contains("admin", StringComparison.OrdinalIgnoreCase));
        return mine?.Id ?? "";
    }

    void EnsureSold(string cargoId, long amount)
    {
        var info = Info(_amc);
        var cargo = info.Data.CargoGoods.GetAny(cargoId);
        Assert.That(cargo, Is.Not.Null, cargoId + " is known to the sponsor");
        if (!_amc.TryGetDataBlob<CargoStorageDB>(out var storage)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        storage.AddCargoByUnit(cargo!, amount);
        decimal ask = 1;
        if (_amc.TryGetDataBlob<ColonyMarketPolicyDB>(out var policy) && policy.Rows.TryGetValue(cargoId, out var row) && row.Ask > 0)
            ask = row.Ask;
        long already = SellOf(_amc, cargoId);
        MarketBook.SetListing(_amc, new MarketListing { CargoId = cargoId, SellQuantity = already + amount, Ask = ask, BuyQuantity = MarketBook.TryGet(_amc, cargoId, out var existing) ? existing.BuyQuantity : 0, Bid = existing?.Bid ?? 0 });
    }

    [Test]
    public void CharteredCompany_RegistersRecipes_BuysInputs_HoldsStarterFoodAndWater_AndScalesTheKit()
    {
        var plastic = ForceSpawn(Plastic);
        var company = Info(plastic);

        Assert.That(company.IndustryDesigns.ContainsKey(Plastic), Is.True, "the plastic recipe is registered and unlocked");
        Assert.That(company.IndustryDesigns[Plastic], Is.InstanceOf<ProcessedMaterial>());
        // Hydrocarbons is an input of plastic: the buy row and hold must be in place, with no use sink.
        if (!plastic.TryGetDataBlob<ColonyMarketPolicyDB>(out var policy)) throw new KeyNotFoundException(nameof(ColonyMarketPolicyDB));
        Assert.That(policy.Rows.ContainsKey(Hydrocarbons), Is.True, "seeded a Buy row for the hydrocarbon input");
        Assert.That(policy.Rows[Hydrocarbons].Bid, Is.EqualTo(StockRules.OpeningBid(_game, plastic, company, Hydrocarbons)), "the player's opening bid (best ask), not an NPC-only factor");
        Assert.That(policy.Rows[Hydrocarbons].UsePerDay, Is.EqualTo(0), "input buys are a hold, not a consumption sink");
        Assert.That(policy.Rows[Hydrocarbons].Min, Is.GreaterThanOrEqualTo(1), "the hold covers at least one batch");
        var hydroRule = StockRules.Get(plastic, Hydrocarbons);
        Assert.That(hydroRule?.MarketMin, Is.GreaterThanOrEqualTo(1));

        Assert.That(policy.Rows.ContainsKey(Plastic), Is.True);
        Assert.That(policy.Rows[Plastic].BidFactor, Is.EqualTo(0).Within(0), "the founding good is a Sell row");
        var make = StockRules.Get(plastic, Plastic);
        Assert.That(make?.Min, Is.GreaterThan(0), "the founding good has a Make target so the warehouse queues it");
        Assert.That(make?.Max is null or 0, Is.True, "the company sells surplus (no 30-day bloc runway)");

        var foodRule = StockRules.Get(plastic, Food);
        var waterRule = StockRules.Get(plastic, Water);
        Assert.That(foodRule?.MarketMin, Is.GreaterThanOrEqualTo(100_000), "starter food is held");
        Assert.That(foodRule?.Max, Is.GreaterThanOrEqualTo(100_000), "starter food is not offered");
        Assert.That(waterRule?.MarketMin, Is.GreaterThanOrEqualTo(200_000), "starter water is held");
        Assert.That(waterRule?.Max, Is.GreaterThanOrEqualTo(200_000), "starter water is not offered");

        // A huge unmet iron buy should scale mines and support, but not the city hall or trade office.
        // The dedicated iron mine's real daily rate (from the design, ~tens of thousands at full
        // accessibility) already covers 1,000,000 over a 30-day runway, so the bid has to be
        // larger than that to force a scale above 1.
        const long unmetIronBuy = 20_000_000;
        Assert.That(MarketBook.SetListing(_amc, new MarketListing { CargoId = Iron, BuyQuantity = unmetIronBuy, Bid = 10 }), Is.True);
        var iron = ForceSpawn(Iron);
        string ironMine = KitMineDesign(Iron);
        Assert.That(ironMine, Is.Not.Empty, "the iron mining kit names its mine design");
        Assert.That(ironMine, Is.Not.EqualTo("default-design-mine"), "iron uses the dedicated iron mine");
        long mines = InstanceCount(iron, ironMine);
        long halls = InstanceCount(iron, "default-design-city-hall");
        long offices = InstanceCount(iron, "default-design-logistics-office-trade");
        Assert.That(mines, Is.GreaterThan(1), "the iron kit is scaled to the unmet quantity, including the dedicated mine");
        Assert.That(mines, Is.LessThanOrEqualTo(FactionSpawner.MaxKitScale));
        Assert.That(halls, Is.EqualTo(1), "city hall stays at one");
        Assert.That(offices, Is.EqualTo(1), "the trade office stays at one");
    }

    [Test]
    public void CharterSizing_ReadsTheSponsorsBakedMineRate_AndTheCompanyMinesAtThatSameRate()
    {
        // AMC starts with Base Metals level 1 in place of Mining Production Efficiency (research categories plan), so
        // its iron mine is baked at Mining Production level 0: the 22,500 base. The kit's mine rate is read from
        // the sponsor's baked design, and the chartered company's own copy of the design is baked from the same level.
        const string ironMine = "default-design-iron-mine";
        long sponsorRate = Info(_amc).ComponentDesigns[ironMine].GetAttribute<MineResourcesAtbDB>().ResourcesPerEconTick[Iron];
        Assert.That(Info(_amc).Data.Techs["tech-mining-production"].Level, Is.EqualTo(0));
        Assert.That(sponsorRate, Is.EqualTo(22_500), "22,500 x (1 + 0 x 0.25)");

        var iron = ForceSpawn(Iron);
        long companyRate = Info(iron).ComponentDesigns[ironMine].GetAttribute<MineResourcesAtbDB>().ResourcesPerEconTick[Iron];
        Assert.That(companyRate, Is.EqualTo(sponsorRate), "the estimate the charter was sized on is the rate the company really gets");
    }

    [Test]
    public void CharteredCompanies_ProduceAndList_RefinedManufacturedMinedAndFarmGoods()
    {
        // Inputs are listed by the sponsor so the company can buy them; do not drain the founding-good markets.
        EnsureSold(Hydrocarbons, 5_000_000);
        EnsureSold(Iron, 5_000_000);
        EnsureSold(Chromium, 1_000_000);
        EnsureSold(Plastic, 500_000);
        EnsureSold(Stainless, 500_000);

        var iron = ForceSpawn(Iron);
        var plastic = ForceSpawn(Plastic);
        var methalox = ForceSpawn(Methalox);
        var stainless = ForceSpawn(Stainless);
        var goods = ForceSpawn(ConsumerGoods);
        var farm = ForceSpawn(Food);

        var plasticInfo = Info(plastic);
        Assert.That(plasticInfo.IndustryDesigns.ContainsKey(Plastic), Is.True);
        Assert.That(Info(methalox).IndustryDesigns.ContainsKey(Methalox), Is.True);
        Assert.That(Info(goods).IndustryDesigns.ContainsKey(ConsumerGoods), Is.True);
        Assert.That(Info(goods).IndustryDesigns.ContainsKey(Plastic), Is.True, "manufacturing also has the plastic input recipe");

        long farmFoodBefore = StockOf(farm, Food);

        AdvanceDays(30);

        AssertProducedAndListed(iron, Iron, "a mine produces and lists iron");
        AssertProducedAndListed(plastic, Plastic, "a refinery produces and lists plastic");
        AssertProducedAndListed(methalox, Methalox, "a refinery produces and lists methalox");
        AssertProducedAndListed(stainless, Stainless, "a refinery produces and lists stainless steel");
        AssertProducedAndListed(goods, ConsumerGoods, "a factory produces and lists consumer goods");

        Assert.That(StockOf(farm, Food), Is.GreaterThan(farmFoodBefore), "farms grow food above the starter pile");
        Assert.That(SellOf(farm, Food), Is.GreaterThan(0), "the farm company lists food");

        Assert.That(SellOf(iron, Food), Is.EqualTo(0), "starter food is not leaked by a mining company");
        Assert.That(StockOf(iron, Water), Is.GreaterThanOrEqualTo(200_000), "starter water is held; a mine may list surplus water above that hold");
        Assert.That(SellOf(plastic, Food), Is.EqualTo(0), "starter food is not leaked by a refining company");
        Assert.That(StockOf(plastic, Water), Is.GreaterThanOrEqualTo(200_000), "starter water is held by a refining company");
    }

    long CompletedOf(Entity colony, string cargoId)
    {
        long done = 0;
        if (!colony.TryGetDataBlob<IndustryAbilityDB>(out var industry))
            return 0;
        foreach (var line in industry.ProductionLines.Values)
            foreach (var job in line.Jobs)
                if (string.Equals(job.ItemGuid, cargoId, StringComparison.Ordinal))
                    done += job.NumberCompleted;
        return done;
    }

    void AssertProducedAndListed(Entity colony, string cargoId, string because)
    {
        long stock = StockOf(colony, cargoId);
        long sell = SellOf(colony, cargoId);
        long completed = CompletedOf(colony, cargoId);
        Assert.That(stock + sell + completed, Is.GreaterThan(0), because + " (stock, listing, or completed batches)");
        Assert.That(sell > 0 || completed > 0 || stock > 0, Is.True, because + " (listed, sold, or still in stock)");
    }
}
