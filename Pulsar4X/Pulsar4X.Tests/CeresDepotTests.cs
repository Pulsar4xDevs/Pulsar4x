using System.Linq;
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
            .Single(c => c.GetDataBlob<ColonyInfoDB>().PlanetEntity == ceres);

        Assert.That(colony.GetDataBlob<NameDB>().DefaultName, Is.EqualTo("Ceres Depot"));
        var owner = game.Factions[colony.FactionOwnerID];
        Assert.That(owner.GetDataBlob<NameDB>().DefaultName, Is.EqualTo("Ceres Depot"));
        Assert.That(owner.Id, Is.Not.EqualTo(player.Id));
        Assert.That(FactionStanceRules.CanTrade(game, player.Id, owner.Id), Is.True);

        Assert.That(colony.HasDataBlob<LogiBaseDB>(), Is.True);

        var stores = colony.GetDataBlob<CargoStorageDB>().TypeStores;
        Assert.That(stores["general-storage"].MaxVolume, Is.GreaterThan(0));
        Assert.That(stores["fuel-storage"].MaxVolume, Is.EqualTo(6000));

        Assert.That(
            colony.GetDataBlob<IndustryAbilityDB>().ProductionLines.Values
                .Any(line => line.IndustryTypeRates.ContainsKey("refining")),
            Is.True);

        var seat = colony.GetDataBlob<AdminSpaceDB>().CommanderSeats.Single();
        Assert.That(sol.TryGetEntityById(seat.CommanderID, out var admin), Is.True);
        Assert.That(admin!.FactionOwnerID, Is.EqualTo(owner.Id));
        Assert.That(admin.GetDataBlob<CommanderDB>().Type, Is.EqualTo(CommanderTypes.Civilian));
        Assert.That(admin.GetDataBlob<CommanderDB>().AssignedTo, Is.EqualTo(colony.Id));
        Assert.That(owner.GetDataBlob<FactionInfoDB>().Commanders, Does.Contain(admin));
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
            .Single(c => c.GetDataBlob<NameDB>().DefaultName == "Ceres Depot");
        var luna = sol.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
            .Single(c => c.GetDataBlob<NameDB>().DefaultName == "Luna Concord");

        var depotPolicy = depot.GetDataBlob<ColonyMarketPolicyDB>();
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

        var lunaIron = luna.GetDataBlob<ColonyMarketPolicyDB>().Rows["iron"];
        // Multi-faction phase 4: Luna's OfferStock row is priced at the seed ask / bid (was 0 / 0).
        var lunaData = luna.GetFactionOwner.GetDataBlob<FactionInfoDB>().Data;
        Assert.That(lunaIron.Ask, Is.EqualTo(Pulsar4X.Energy.EnergyPricing.SeedAsk(game, lunaData, "iron")).And.GreaterThan(0));
        Assert.That(lunaIron.Bid, Is.EqualTo(Pulsar4X.Energy.EnergyPricing.SeedBid(game, lunaData, "iron")));
        Assert.That(MarketBook.TryGet(luna, "iron", out var lunaListing), Is.True);
        Assert.That(lunaListing.Ask, Is.EqualTo(lunaIron.Ask));
        Assert.That(lunaListing.Bid, Is.EqualTo(lunaIron.Bid));

        Assert.That(
            game.Factions[depot.FactionOwnerID].GetDataBlob<FactionInfoDB>().Money.GetCurrentFunds(),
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
        player.GetDataBlob<FactionInfoDB>().KnownSystems.Add("system-sol");

        ColonyFactory.PlaceOwnedColonies(game, store, player, store.Species["species-human"]);
        FactionFactory.PlaceFactions(game, store);

        var sol = game.Systems.Single(s => s.ID == "system-sol");
        var depot = sol.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
            .Single(c => c.GetDataBlob<NameDB>().DefaultName == "Ceres Depot");
        var luna = sol.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
            .Single(c => c.GetDataBlob<NameDB>().DefaultName == "Luna Concord");

        Assert.That(depot.GetDataBlob<LogiBaseDB>().Capacity, Is.EqualTo(10));
        var storage = depot.GetDataBlob<CargoStorageDB>();
        // Two prefab warehouses (500) and four infrastructure crates (200).
        Assert.That(storage.TypeStores["general-storage"].MaxVolume, Is.EqualTo(1800));
        Assert.That(storage.TransferRangeDv_mps, Is.EqualTo(7000), "the Prefab Spaceport, ground-launched (spaceport rework 1219)");
        Assert.That(storage.TransferRate, Is.EqualTo(10));
        Assert.That(
            game.Factions[depot.FactionOwnerID].GetDataBlob<FactionInfoDB>().Money.GetCurrentFunds(),
            Is.EqualTo(CeresStart.DepotFunds));

        var strata = game.Factions.Values.Single(f => f.GetDataBlob<NameDB>().DefaultName == CeresStart.SurveyFactionName);
        var lode = game.Factions.Values.Single(f => f.GetDataBlob<NameDB>().DefaultName == CeresStart.MiningFactionName);
        Assert.That(strata.GetDataBlob<FactionInfoDB>().Money.GetCurrentFunds(), Is.EqualTo(CeresStart.StartingFunds + CeresStart.ChartAsk));
        Assert.That(lode.GetDataBlob<FactionInfoDB>().Money.GetCurrentFunds(), Is.EqualTo(CeresStart.StartingFunds - CeresStart.ChartAsk));

        // Multi-faction phase 7a: Luna has a second trade office so its food and water rows do not push out its fuel.
        Assert.That(luna.GetDataBlob<LogiBaseDB>().Capacity, Is.EqualTo(10));
    }
}
