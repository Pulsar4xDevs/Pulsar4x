using System.Linq;
using System.Collections.Generic;
using GameEngine.People;
using NUnit.Framework;
using Pulsar4X.Colonies;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Logistics;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

[TestFixture]
public class CeresDepotTests
{
    [Test]
    public void PlacedColony_HasMarket_Fuel_Refinery_Storage_AndAnAdministrator()
    {
        var modLoader = new ModLoader();
        var store = new ModDataStore();
        modLoader.LoadModManifest("Data/basemod/modInfo.json", store);
        modLoader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);

        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        game.Settings.EnforceSingleThread = true;
        StarSystemFactory.LoadFromBlueprint(game, store.Systems["system-sol"]);

        var player = FactionFactory.CreateBasicFaction(game, "United Earth Corp", "UEC", 0);
        player.FactionOwnerID = player.Id;
        ColonyFactory.PlaceOwnedColonies(game, store, player, store.Species["species-human"]);

        var sol = game.Systems.Single(s => s.ID == "system-sol");
        var ceres = NameLookup.GetFirstEntityWithName(sol, "Ceres");
        var colony = sol.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
            .Single(c => (c.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity == ceres);

        if (!colony.TryGetDataBlob<NameDB>(out var nameDB)) throw new KeyNotFoundException(nameof(NameDB));
        Assert.That(nameDB.DefaultName, Is.EqualTo("Ceres Depot"));
        var owner = game.Factions[colony.FactionOwnerID];
        if (!owner.TryGetDataBlob<NameDB>(out var ownerNameDB)) throw new KeyNotFoundException(nameof(NameDB));
        Assert.That(ownerNameDB.DefaultName, Is.EqualTo("Ceres Depot"));
        Assert.That(owner.Id, Is.Not.EqualTo(player.Id));
        Assert.That(FactionStanceRules.CanTrade(game, player.Id, owner.Id), Is.True);

        Assert.That(colony.HasDataBlob<LogiBaseDB>(), Is.True);

        if (!colony.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        var stores = cargoStorageDB.TypeStores;
        Assert.That(stores["general-storage"].MaxVolume, Is.GreaterThan(0));
        Assert.That(stores["fuel-storage"].MaxVolume, Is.EqualTo(6000));

        if (!colony.TryGetDataBlob<IndustryAbilityDB>(out var industryAbilityDB)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
        Assert.That(
            industryAbilityDB.ProductionLines.Values
                .Any(line => line.IndustryTypeRates.ContainsKey("refining")),
            Is.True);

        if (!colony.TryGetDataBlob<AdminSpaceDB>(out var adminSpaceDB)) throw new KeyNotFoundException(nameof(AdminSpaceDB));
        var seat = adminSpaceDB.CommanderSeats.Single();
        Assert.That(sol.TryGetEntityById(seat.CommanderID, out var admin), Is.True);
        Assert.That(admin!.FactionOwnerID, Is.EqualTo(owner.Id));
        if (!admin.TryGetDataBlob<CommanderDB>(out var commanderDB)) throw new KeyNotFoundException(nameof(CommanderDB));
        Assert.That(commanderDB.Type, Is.EqualTo(CommanderTypes.Civilian));
        if (!admin.TryGetDataBlob<CommanderDB>(out var adminCommanderDB)) throw new KeyNotFoundException(nameof(CommanderDB));
        Assert.That(adminCommanderDB.AssignedTo, Is.EqualTo(colony.Id));
        if (!owner.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(factionInfoDB.Commanders, Does.Contain(admin));
    }

    [Test]
    public void PlacedDepot_PricesFuelAndOre_AndLunaAtTheSeedPrice()
    {
        var modLoader = new ModLoader();
        var store = new ModDataStore();
        modLoader.LoadModManifest("Data/basemod/modInfo.json", store);
        modLoader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);

        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        game.Settings.EnforceSingleThread = true;
        StarSystemFactory.LoadFromBlueprint(game, store.Systems["system-sol"]);

        var player = FactionFactory.CreateBasicFaction(game, "United Earth Corp", "UEC", 0);
        player.FactionOwnerID = player.Id;
        ColonyFactory.PlaceOwnedColonies(game, store, player, store.Species["species-human"]);

        var sol = game.Systems.Single(s => s.ID == "system-sol");
        var depot = sol.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
            .Single(c => (c.TryGetDataBlob<NameDB>(out var cNameDB) ? cNameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == "Ceres Depot");
        var luna = sol.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
            .Single(c => (c.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == "Luna Concord");

        if (!depot.TryGetDataBlob<ColonyMarketPolicyDB>(out var depotPolicy)) throw new KeyNotFoundException(nameof(ColonyMarketPolicyDB));
        Assert.That(depotPolicy.Rows["methalox"].Ask, Is.EqualTo(EnergyPriceOracle.FuelAsk(game)));
        Assert.That(depotPolicy.Rows["iron"].Bid, Is.LessThan(depotPolicy.Rows["iron"].Ask));
        Assert.That(depotPolicy.Rows["iron"].Ask, Is.EqualTo(EnergyPriceOracle.IronAsk(game)));
        Assert.That(depotPolicy.Rows["iron"].Bid, Is.EqualTo(EnergyPriceOracle.IronBid(game)));
        Assert.That(depotPolicy.Rows["water"].Ask, Is.EqualTo(EnergyPriceOracle.WaterAsk(game)));

        Assert.That(MarketBook.TryGet(depot, "methalox", out var fuel), Is.True);
        Assert.That(fuel.Ask, Is.EqualTo(EnergyPriceOracle.FuelAsk(game)));
        Assert.That(fuel.SellQuantity, Is.GreaterThan(0));
        Assert.That(MarketBook.TryGet(depot, "iron", out var iron), Is.True);
        Assert.That(iron.Ask, Is.EqualTo(EnergyPriceOracle.IronAsk(game)));
        Assert.That(iron.Bid, Is.EqualTo(EnergyPriceOracle.IronBid(game)));
        Assert.That(iron.SellQuantity, Is.GreaterThan(0));

        if (!luna.TryGetDataBlob<ColonyMarketPolicyDB>(out var colonyMarketPolicyDB)) throw new KeyNotFoundException(nameof(ColonyMarketPolicyDB));
        var lunaIron = colonyMarketPolicyDB.Rows["iron"];
        // Multi-faction phase 4: Luna's OfferStock row is priced at the seed ask / bid (was 0 / 0).
        if (!luna.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var getFactionOwnerFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var lunaData = getFactionOwnerFactionInfoDB.Data;
        Assert.That(lunaIron.Ask, Is.EqualTo(Pulsar4X.Energy.EnergyPricing.SeedAsk(game, lunaData, "iron")).And.GreaterThan(0));
        Assert.That(lunaIron.Bid, Is.EqualTo(Pulsar4X.Energy.EnergyPricing.SeedBid(game, lunaData, "iron")));
        Assert.That(MarketBook.TryGet(luna, "iron", out var lunaListing), Is.True);
        Assert.That(lunaListing.Ask, Is.EqualTo(lunaIron.Ask));
        Assert.That(lunaListing.Bid, Is.EqualTo(lunaIron.Bid));

        if (!game.Factions[depot.FactionOwnerID].TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(
            factionInfoDB.Money.GetCurrentFunds(),
            Is.EqualTo(CeresStart.DepotFunds));
    }

    [Test]
    public void PlacedDepot_HasTwoOffices_TwoWarehouses_AndALargerPurse()
    {
        var modLoader = new ModLoader();
        var store = new ModDataStore();
        modLoader.LoadModManifest("Data/basemod/modInfo.json", store);
        modLoader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);

        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        game.Settings.EnforceSingleThread = true;
        StarSystemFactory.LoadFromBlueprint(game, store.Systems["system-sol"]);

        var player = FactionFactory.CreateBasicFaction(game, "United Earth Corp", "UEC", 0);
        player.FactionOwnerID = player.Id;
        if (!player.TryGetDataBlob<FactionInfoDB>(out var playerFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        playerFactionInfoDB.KnownSystems.Add("system-sol");

        ColonyFactory.PlaceOwnedColonies(game, store, player, store.Species["species-human"]);
        FactionFactory.PlaceFactions(game, store);

        var sol = game.Systems.Single(s => s.ID == "system-sol");
        var depot = sol.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
            .Single(c => (c.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == "Ceres Depot");
        var luna = sol.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
            .Single(c => (c.TryGetDataBlob<NameDB>(out var nameDB2) ? nameDB2 : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == "Luna Concord");

        if (!depot.TryGetDataBlob<LogiBaseDB>(out var logiBaseDB)) throw new KeyNotFoundException(nameof(LogiBaseDB));
        Assert.That(logiBaseDB.Capacity, Is.EqualTo(10));
        if (!depot.TryGetDataBlob<CargoStorageDB>(out var storage)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        // Two prefab warehouses (500) and four infrastructure crates (200).
        Assert.That(storage.TypeStores["general-storage"].MaxVolume, Is.EqualTo(1800));
        Assert.That(storage.TransferRangeDv_mps, Is.EqualTo(7000), "the Prefab Spaceport, ground-launched (spaceport rework 1219)");
        Assert.That(storage.TransferRate, Is.EqualTo(10));
        if (!game.Factions[depot.FactionOwnerID].TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(
            factionInfoDB.Money.GetCurrentFunds(),
            Is.EqualTo(CeresStart.DepotFunds));

        var strata = game.Factions.Values.Single(f => (f.TryGetDataBlob<NameDB>(out var fNameDB) ? fNameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == CeresStart.SurveyFactionName);
        var lode = game.Factions.Values.Single(f => (f.TryGetDataBlob<NameDB>(out var nameDB3) ? nameDB3 : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == CeresStart.MiningFactionName);
        if (!strata.TryGetDataBlob<FactionInfoDB>(out var strataFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(strataFactionInfoDB.Money.GetCurrentFunds(), Is.EqualTo(CeresStart.StartingFunds + CeresStart.ChartAsk));
        if (!lode.TryGetDataBlob<FactionInfoDB>(out var lodeFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(lodeFactionInfoDB.Money.GetCurrentFunds(), Is.EqualTo(CeresStart.StartingFunds - CeresStart.ChartAsk));

        // Multi-faction phase 7a: Luna has a second trade office so its food and water rows do not push out its fuel.
        if (!luna.TryGetDataBlob<LogiBaseDB>(out var lunaLogiBaseDB)) throw new KeyNotFoundException(nameof(LogiBaseDB));
        Assert.That(lunaLogiBaseDB.Capacity, Is.EqualTo(10));
    }
}
