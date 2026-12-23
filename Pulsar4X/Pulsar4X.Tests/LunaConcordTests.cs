using System.Linq;
using System.Collections.Generic;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Galaxy;
using Pulsar4X.Logistics;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Sensors;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

[TestFixture]
public class LunaConcordTests
{
    [Test]
    public void PlacedColony_IsOnLuna_OwnedByAFriendlyFaction()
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
        var luna = NameLookup.GetFirstEntityWithName(sol, "Luna");
        var colony = sol.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
            .Single(c => (c.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity == luna);

        if (!colony.TryGetDataBlob<NameDB>(out var nameDB)) throw new KeyNotFoundException(nameof(NameDB));
        Assert.That(nameDB.DefaultName, Is.EqualTo("Luna Concord"));
        Assert.That(colony.FactionOwnerID, Is.Not.EqualTo(player.Id));

        var owner = game.Factions[colony.FactionOwnerID];
        if (!owner.TryGetDataBlob<NameDB>(out var ownerNameDB)) throw new KeyNotFoundException(nameof(NameDB));
        Assert.That(ownerNameDB.DefaultName, Is.EqualTo("Luna Concord"));
        Assert.That(FactionStanceRules.CanTrade(game, player.Id, owner.Id), Is.True);
        if (!player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(factionInfoDB.Stances[owner.Id], Is.EqualTo(FactionStance.Friendly));
        if (!owner.TryGetDataBlob<FactionInfoDB>(out var ownerFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(ownerFactionInfoDB.Stances[player.Id], Is.EqualTo(FactionStance.Friendly));
    }

    [Test]
    public void PlacedColony_IsDetectedByEarthPassiveSensor()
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

        var sol = game.Systems.Single(s => s.ID == "system-sol");
        var species = SpeciesFactory.CreateFromBlueprint(sol, store.Species["species-human"]);
        species.FactionOwnerID = player.Id;

        var earth = NameLookup.GetFirstEntityWithName(sol, "Earth");
        ColonyFactory.CreateFromBlueprint(
            game, player, species, sol, earth, store.Colonies["colony-earth"]);
        ColonyFactory.PlaceOwnedColonies(game, store, player, store.Species["species-human"]);

        var luna = NameLookup.GetFirstEntityWithName(sol, "Luna");
        var colony = sol.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
            .Single(c => (c.TryGetDataBlob<ColonyInfoDB>(out var cColonyInfoDB) ? cColonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity == luna);

        Assert.That(colony.TryGetDataBlob<SensorProfileDB>(out var profile), Is.True);
        // Emissions follow population and power (sensor-rework phase 2): IR waste heat, 1 % visible, a little radio.
        Assert.That(profile!.EmittedEMSpectra, Has.Count.EqualTo(3));
        if (!colony.TryGetDataBlob<ColonyInfoDB>(out var colonyColonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        double people = colonyColonyInfoDB.Population.Values.Sum();
        Assert.That(profile.EmittedEMSpectra.Max(e => e.Magnitude), Is.GreaterThanOrEqualTo(people * SensorProfileTools.ColonyPowerPerPerson_W));

        game.PostNewGameInitialization();

        Assert.That(sol.IsEntityVisibleToFaction(colony, player.Id), Is.True);
        Assert.That(sol.GetSensorContacts(player.Id).SensorContactExists(colony.Id), Is.True);
    }

    [Test]
    public void PlacedColony_ListsItsWarehouse()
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
        var luna = NameLookup.GetFirstEntityWithName(sol, "Luna");
        var colony = sol.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
            .Single(c => (c.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity == luna);

        if (!colony.TryGetDataBlob<GoalsDB>(out var goalsDB)) throw new KeyNotFoundException(nameof(GoalsDB));
        Assert.That(goalsDB.ActiveGoal!.Type, Is.EqualTo(GoalType.OfferStock));
        Assert.That(colony.TryGetDataBlob<LogiBaseDB>(out var book), Is.True);
        // Fissile fuel is the seeded reactor's runway (energy phase 2). Since warehouse E2 a row with nothing to buy or
        // sell posts no listing, so the phase 7a/7b gap rows (held at 180 days of the gap, full at the start) keep
        // their priced rows but take no slot until stock dips and they bid.
        // Since 2026-12-22 Luna starts with more food and water than it holds back (180 days of food, 720 of water for its people), so
        // it lists the surplus of both.
        // Its starting parts are building stock and only take a slot nothing else fills, so the 2,000 methalox is listed.
        Assert.That(book!.Listings.Keys, Is.EquivalentTo(new[] { "iron", "titanium", "silicon", "methalox", "fissile-fuels", "food", "water" }));
        if (!colony.TryGetDataBlob<ColonyMarketPolicyDB>(out var policy)) throw new KeyNotFoundException(nameof(ColonyMarketPolicyDB));
        foreach (var gap in new[] { "food", "water", "consumer-goods", "medical-supplies", "luxury-goods" })
            Assert.That(policy.Rows[gap].Bid, Is.GreaterThan(0m), gap);
        foreach (var listing in book.Listings.Values)
        {
            if (listing.CargoId == "fissile-fuels")
            {
                // The reactor's runway is held back. A placed faction starts with every tech at level 1,
                // so since energy phase 4 its plant is designed at 36% (not 33%) and the seeded stock
                // is a little over its runway; only that surplus may be listed.
                if (!colony.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var getFactionOwnerFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
                var fuel = getFactionOwnerFactionInfoDB.Data.CargoGoods.GetAny("fissile-fuels")!;
                if (!colony.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
                long stock = cargoStorageDB.GetUnitsStored(fuel, false);
                long reserve = Pulsar4X.Energy.ColonyPowerProcessor.FuelReserveUnits(colony, "fissile-fuels");
                Assert.That(reserve, Is.GreaterThan(0));
                Assert.That(stock - listing.SellQuantity, Is.GreaterThanOrEqualTo(reserve), "the reactor's runway is held back");
                continue;
            }
            Assert.That(listing.SellQuantity, Is.GreaterThan(0), listing.CargoId);
            Assert.That(listing.BuyQuantity, Is.EqualTo(0));
            // Multi-faction phase 4: OfferStock rows ask the seed ask, so Luna no longer asks 0.
            if (!colony.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            Assert.That(listing.Ask, Is.EqualTo(Pulsar4X.Energy.EnergyPricing.SeedAsk(game,
                factionInfoDB.Data, listing.CargoId)).And.GreaterThan(0), listing.CargoId);
        }

        var view = new GameProjector(game).ProjectEntity(colony, player.Id).GetView<MarketView>();
        Assert.That(view, Is.Not.Null);
        Assert.That(view!.CanEdit, Is.False);
        Assert.That(view.Goods.Select(good => good.CargoId), Is.EquivalentTo(book.Listings.Keys));
        Assert.That(view.Goods.Where(good => good.CargoId is not ("fissile-fuels" or "food" or "water" or "consumer-goods" or "medical-supplies" or "luxury-goods")).All(good => good.SellQuantity > 0));
        if (colony.TryGetDataBlob<IndustryAbilityDB>(out var industry))
            Assert.That(industry.ProductionLines.Values.All(line => line.Jobs.Count == 0), Is.True);
    }
}
