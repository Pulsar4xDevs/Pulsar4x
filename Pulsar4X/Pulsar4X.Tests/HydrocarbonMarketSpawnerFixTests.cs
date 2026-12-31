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
using Pulsar4X.Engine.Api;
using Pulsar4X.Extensions;
using Pulsar4X.Energy;
using Pulsar4X.Factions;
using Pulsar4X.Logistics;
using Pulsar4X.Names;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>Market and spawner fixes from the Nesimtitul hydrocarbon saves (27 Dec 2026).</summary>
[TestFixture]
[NonParallelizable]
public class HydrocarbonMarketSpawnerFixTests
{
    const string WarpTechStart = "Pulsar4x.Scenario.WarpTechStart";
    const string Iron = "iron";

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
    Entity PlayerColony => Colonies().First(c => c.FactionOwnerID == _player.Id && c.HasDataBlob<ColonyInfoDB>());
    static FactionInfoDB Info(Entity c) => c.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var info) ? info : throw new KeyNotFoundException(nameof(FactionInfoDB));

    static long InstanceCount(Entity colony, string designId)
        => colony.TryGetDataBlob<ComponentInstancesDB>(out var instances) && instances.ComponentsByDesign.TryGetValue(designId, out var list) ? list.Count : 0;

    static long Stock(Entity colony, string cargoId)
    {
        var cargo = Info(colony).Data.CargoGoods.GetAny(cargoId);
        return colony.TryGetDataBlob<CargoStorageDB>(out var storage) && cargo != null ? storage.GetUnitsStored(cargo, false) : 0;
    }

    static void SetStock(Entity colony, string cargoId, long units)
    {
        var cargo = Info(colony).Data.CargoGoods.GetAny(cargoId)!;
        var storage = colony.Blob<CargoStorageDB>();
        long have = storage.GetUnitsStored(cargo, false);
        if (have > 0)
            storage.RemoveCargoByUnit(cargo, have);
        if (units > 0)
            storage.AddCargoByUnit(cargo, units);
    }

    // ---- 1. fuel reserve ----

    [Test]
    public void FuelReserve_FollowsActualBurn_NotFullNameplateLoad()
    {
        var colony = _amc;
        ColonyPowerProcessor.RunDay(colony);
        var power = colony.Blob<ColonyPowerDB>();
        var plant = power.Plants.First(p => p.Kind == ColonyPowerPlantKind.Fuel && p.FuelKgPerKJ > 0);
        string fuel = plant.FuelId!;
        double nameplateKgPerDay = power.Plants.Where(p => p.Kind == ColonyPowerPlantKind.Fuel && p.FuelId == fuel)
            .Sum(p => p.Nameplate_kW * p.FuelKgPerKJ * ColonyPowerProcessor.SecondsPerDay);
        long oldReserve = (long)Math.Ceiling(nameplateKgPerDay * ColonyPowerProcessor.FuelReserveDays);
        long reserve = ColonyPowerProcessor.FuelReserveUnits(colony, fuel);
        double burnt = power.FuelBurnt_kgLastDay.TryGetValue(fuel, out var b) ? b : 0;
        TestContext.Out.WriteLine($"{"AMC"} {fuel}: burnt {burnt:0}/day, reserve {reserve}, old {oldReserve}");
        Assert.That(reserve, Is.GreaterThan(0));
        Assert.That(reserve, Is.LessThan(oldReserve / 2), "far below 730 days at full load");
        Assert.That(reserve, Is.LessThanOrEqualTo((long)Math.Ceiling(Math.Max(burnt * ColonyPowerProcessor.FuelReserveBurnDays, nameplateKgPerDay * ColonyPowerProcessor.FuelReserveFloorDays)) + 1));
    }

    // ---- 2. spawned company power ----

    [Test]
    public void ScaledCharter_KeepsTheKitPowerPlants_WhileMinesScale()
    {
        Assert.That(MarketBook.SetListing(_amc, new MarketListing { CargoId = Iron, BuyQuantity = 20_000_000, Bid = 10 }), Is.True);
        var company = FactionSpawner.TrySpawn(_game, _sol, Iron, _amc, Now);
        Assert.That(company, Is.Not.Null);
        long mines = InstanceCount(company!, "default-design-iron-mine");
        Assert.That(mines, Is.GreaterThan(1), "scaled kit");
        Assert.That(InstanceCount(company!, "default-design-fission-plant-75"), Is.EqualTo(1), "power plants are not multiplied by the kit scale");
        Assert.That(InstanceCount(company!, "default-design-grid-battery-900t"), Is.EqualTo(1), "grid batteries are not multiplied by the kit scale");
        var power = company!.Blob<ColonyPowerDB>();
        Assert.That(power.Generation_kW, Is.GreaterThan(power.Demand_kW), "one kit plant still covers the scaled company");
    }

    // ---- 3. manual price edit ----

    [Test]
    public void EditingAListingPrice_ClearsAutoPriced_ButAReserveOnlyEditKeepsIt()
    {
        var colony = PlayerColony;
        var policy = colony.Blob<ColonyMarketPolicyDB>();
        policy.Rows["iron"] = new MarketPolicyRow { CargoId = "iron", Ask = 1.5m, Bid = 1.5m, AutoPriced = true };
        var commands = new CommandTranslator(_game);

        Assert.That(commands.Translate(_player, colony, new SetMarketListingCommand(colony.Id, "iron", 0, 1.5m, 10, 1.5m, 5)).Accepted, Is.True);
        Assert.That(policy.Rows["iron"].AutoPriced, Is.True, "same prices: still auto-priced");

        Assert.That(commands.Translate(_player, colony, new SetMarketListingCommand(colony.Id, "iron", 0, 1.5m, 10, 20m, 5)).Accepted, Is.True);
        Assert.That(policy.Rows["iron"].Bid, Is.EqualTo(20m));
        Assert.That(policy.Rows["iron"].AutoPriced, Is.False, "a typed bid is the player's");
    }

    // ---- 4. cooldown tracking and NPC shortage ----

    void PrepareUnmetIron(DateTime shortSince)
    {
        foreach (var colony in Colonies())
        {
            if (MarketBook.TryGet(colony, Iron, out var listing) && listing.SellQuantity > 0)
            {
                listing.SellQuantity = 0;
                MarketBook.SetListing(colony, listing);
            }
        }
        var policy = _amc.Blob<ColonyMarketPolicyDB>();
        if (!policy.Rows.TryGetValue(Iron, out var row))
        {
            row = new MarketPolicyRow { CargoId = Iron, BidFactor = 0.75, UsePerDay = 1 };
            policy.Rows[Iron] = row;
        }
        row.BidFactor = 0.75;
        row.ShortSince = shortSince;
        MarketBook.SetListing(_amc, new MarketListing { CargoId = Iron, BuyQuantity = 10_000, Bid = 1 });
    }

    int Sponsored() => _game.Factions.Values.Count(f => f.TryGetDataBlob<FactionInfoDB>(out var info) && info.SponsorFactionId == _amc.FactionOwnerID);

    [Test]
    public void ShortageDuringCooldown_KeepsItsUnmetClock_AndSpawnsWhenCooldownEnds()
    {
        string key = _sol.ID + ":" + Iron;
        PrepareUnmetIron(Now.AddDays(-400));
        _game.NpcCompanies.UnmetSince.Remove(key);
        _game.NpcCompanies.LastSpawnBySystem[_sol.ID] = Now.AddDays(-10);

        FactionSpawner.TickSystem(_game, _sol, Now);
        Assert.That(Sponsored(), Is.EqualTo(0), "cooldown blocks the charter");
        Assert.That(_game.NpcCompanies.UnmetSince.ContainsKey(key), Is.True, "but the shortage is tracked during cooldown");
        Assert.That(_game.NpcCompanies.UnmetSince[key], Is.EqualTo(Now));

        // 170 days later the cooldown ends; the shortage has already waited 170 days.
        var later = Now.AddDays(FactionSpawner.CooldownDays - 10);
        _game.NpcCompanies.UnmetSince[key] = later.AddDays(-FactionSpawner.UnmetDays);
        FactionSpawner.TickSystem(_game, _sol, later);
        Assert.That(Sponsored(), Is.EqualTo(1), "chartered as soon as the cooldown ends, not 180 days after it");
    }

    [Test]
    public void NpcBuyAboveTheSeedAsk_CountsAsUnmetPremiumDemand()
    {
        string key = _sol.ID + ":" + Iron;
        foreach (var colony in Colonies())
        {
            if (MarketBook.TryGet(colony, Iron, out var listing) && listing.SellQuantity > 0)
            {
                listing.SellQuantity = 0;
                MarketBook.SetListing(colony, listing);
            }
        }
        decimal seed = EnergyPricing.SeedAsk(_game, Info(_amc), Iron);
        MarketBook.SetListing(_amc, new MarketListing { CargoId = Iron, BuyQuantity = 10_000, Bid = seed });
        _game.NpcCompanies.UnmetSince.Remove(key);
        FactionSpawner.TickSystem(_game, _sol, Now);
        Assert.That(_game.NpcCompanies.UnmetSince.ContainsKey(key), Is.False, "a bid at the seed ask is an ordinary reorder");

        MarketBook.SetListing(_amc, new MarketListing { CargoId = Iron, BuyQuantity = 10_000, Bid = seed + 0.5m });
        FactionSpawner.TickSystem(_game, _sol, Now);
        Assert.That(_game.NpcCompanies.UnmetSince.ContainsKey(key), Is.True, "an NPC bid above the seed ask is a shortage");
    }

    [Test]
    public void NpcWarehouseBuy_UnfilledForLong_RaisesItsBidAboveTheSeedAsk()
    {
        var colony = _amc;
        var info = Info(colony);
        decimal seed = EnergyPricing.SeedAsk(_game, info, "silicon");
        StockRules.WriteAdminRule(colony, "silicon", 50_000, null, null, null);
        SetStock(colony, "silicon", 0);
        var rule = StockRules.Get(colony, "silicon")!;
        rule.BuySince = Now.AddDays(-10);
        Assert.That(StockRules.SustainedNpcBid(_game, colony, info, rule, Now), Is.EqualTo(0), "not yet sustained");
        rule.BuySince = Now.AddDays(-(StockRules.NpcBidRiseAfterDays + StockRules.NpcBidRiseDays));
        Assert.That(StockRules.SustainedNpcBid(_game, colony, info, rule, Now), Is.EqualTo(seed * (decimal)StockRules.ShortageBidCap));
        rule.BuySince = Now.AddDays(-(StockRules.NpcBidRiseAfterDays + 1));
        Assert.That(StockRules.SustainedNpcBid(_game, colony, info, rule, Now), Is.GreaterThan(seed));
        SetStock(colony, "silicon", 50_000);
        Assert.That(StockRules.SustainedNpcBid(_game, colony, info, rule, Now), Is.EqualTo(0), "no longer short");
    }

    // ---- 5. player shortage bid ----

    [Test]
    public void PlayerAutoPricedBid_RisesAsStockFallsTowardZero_AndManualBidIsLeftAlone()
    {
        var colony = PlayerColony;
        var info = Info(colony);
        Assert.That(StockRules.IsPlayerColony(colony), Is.True);
        const long min = 10_000;
        StockRules.WriteAdminRule(colony, "silicon", min, null, null, null);
        var rule = StockRules.Get(colony, "silicon")!;
        if (!colony.TryGetDataBlob<ColonyMarketPolicyDB>(out var policy))
            colony.SetDataBlob(policy = new ColonyMarketPolicyDB());

        SetStock(colony, "silicon", min);
        decimal opening = StockRules.OpeningBid(_game, colony, info, "silicon");
        Assert.That(StockRules.ShortageBid(_game, colony, info, rule), Is.EqualTo(opening), "at the MarketMin: opening bid");
        SetStock(colony, "silicon", min / 2);
        decimal half = StockRules.ShortageBid(_game, colony, info, rule);
        Assert.That(half, Is.GreaterThan(opening).And.LessThan(opening * (decimal)StockRules.ShortageBidCap));
        SetStock(colony, "silicon", 0);
        Assert.That(StockRules.ShortageBid(_game, colony, info, rule), Is.EqualTo(opening * (decimal)StockRules.ShortageBidCap), "empty: capped");

        StockRules.AddSellRows(colony, policy!);
        Assert.That(policy!.Rows["silicon"].Bid, Is.EqualTo(opening * (decimal)StockRules.ShortageBidCap));
        policy.Rows["silicon"].AutoPriced = false;
        policy.Rows["silicon"].Bid = 0.9m;
        StockRules.AddSellRows(colony, policy);
        Assert.That(policy.Rows["silicon"].Bid, Is.EqualTo(0.9m), "a manual bid is not repriced");
    }

    [Test]
    public void NpcAutoPricedBid_UsesSameShortageBidRuleAsPlayer()
    {
        var npc = _amc;
        var info = Info(npc);
        Assert.That(StockRules.IsPlayerColony(npc), Is.False);
        const long min = 10_000;
        StockRules.WriteAdminRule(npc, "silicon", min, null, null, null);
        var rule = StockRules.Get(npc, "silicon")!;
        if (!npc.TryGetDataBlob<ColonyMarketPolicyDB>(out var policy))
            npc.SetDataBlob(policy = new ColonyMarketPolicyDB());
        policy.Rows.Remove("silicon");

        SetStock(npc, "silicon", 0);
        decimal expected = StockRules.ShortageBid(_game, npc, info, rule);
        decimal halfAsk = Pulsar4X.Energy.EnergyPricing.SeedBid(_game, info, "silicon");
        Assert.That(expected, Is.GreaterThan(halfAsk));

        StockRules.AddSellRows(npc, policy);
        Assert.That(policy.Rows["silicon"].Bid, Is.EqualTo(expected), "NPC colony uses the same ShortageBid rule rather than stalling at half-price SeedBid");
    }

    [Test]
    public void IsPlayerColony_RecognizesSecondHumanPlayer_NotOnlyLocalHumanFactionId()
    {
        var npc = _amc;
        int otherFactionId = npc.FactionOwnerID;
        Assert.That(otherFactionId, Is.Not.EqualTo(_game.LocalHumanFactionId));
        Assert.That(_game.IsHumanFaction(otherFactionId), Is.False);
        Assert.That(StockRules.IsPlayerColony(npc), Is.False);
        Assert.That(_game.IsHumanFaction(_game.GameMasterFaction.Id), Is.False, "SpaceMaster is not a human player faction");

        var secondHuman = new Pulsar4X.Engine.Auth.Player("Player 2", "", System.Guid.NewGuid(),
            new System.Collections.Generic.Dictionary<int, uint> { [otherFactionId] = (uint)Pulsar4X.Engine.Auth.AccessRole.Owner });
        _game.Players.Add(secondHuman);
        try
        {
            Assert.That(_game.IsHumanFaction(otherFactionId), Is.True);
            Assert.That(StockRules.IsPlayerColony(npc), Is.True);
            Assert.That(StockRules.UsesPlayerStockRules(npc), Is.True);
        }
        finally
        {
            _game.Players.Remove(secondHuman);
        }
    }
}
