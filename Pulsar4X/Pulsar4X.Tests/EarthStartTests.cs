using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Engine.Api;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Logistics;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

[TestFixture]
public class EarthStartTests
{
    static readonly string[] OverTheStartingSlip =
    {
        "default-ship-design-freighter", "default-ship-design-tanker", "default-ship-design-gunship", "default-ship-design-dropship",
    };

    [Test]
    public void QuickstartEarthColony_HasALogisticsOffice()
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
        var colony = ColonyFactory.CreateFromBlueprint(
            game, player, species, sol, earth, store.Colonies["colony-earth"]);

        Assert.That(colony.TryGetDataBlob<LogiBaseDB>(out var book), Is.True);
        Assert.That(book!.Capacity, Is.EqualTo(20));
        Assert.That(colony.GetDataBlob<GoalsDB>().ActiveGoal!.Type, Is.EqualTo(GoalType.OfferStock));
        Assert.That(colony.GetDataBlob<GoalsDB>().ActiveGoal!.Name, Is.EqualTo("Offer stock"));

        // Site office capacity is 20. OfferStock fills up to that many stocked piles (Earth
        // currently has fewer than 20 distinct stocked goods, so listings stay under capacity).
        Assert.That(book.Listings.Count, Is.GreaterThan(2).And.LessThanOrEqualTo(20));
        Assert.That(book.Listings.Keys, Does.Contain("stainless-steel"));
        foreach (var cargoId in book.Listings.Keys)
        {
            // Plant fuel keeps its runway back from the market (energy phase 2), food and water the people's 30-day hold.
            long reserve = System.Math.Max(Pulsar4X.Energy.ColonyPowerProcessor.FuelReserveUnits(colony, cargoId),
                Pulsar4X.Colonies.ColonyNeeds.HoldUnits(colony, cargoId));
            Assert.That(book.Listings[cargoId].SellQuantity, Is.EqualTo(System.Math.Max(0, StockOf(colony, cargoId) - reserve)));
            Assert.That(book.Listings[cargoId].BuyQuantity, Is.EqualTo(0));
            // Multi-faction phase 4: a row OfferStock adds asks the seed ask (was 0); the scenario's
            // stainless-steel standing row keeps its own price.
            var row = colony.GetDataBlob<ColonyMarketPolicyDB>().Rows[cargoId];
            decimal seed = Pulsar4X.Energy.EnergyPricing.SeedAsk(colony.Manager!.Game,
                colony.GetFactionOwner.GetDataBlob<Pulsar4X.Factions.FactionInfoDB>().Data, cargoId);
            Assert.That(book.Listings[cargoId].Ask, Is.EqualTo(row.Ask), cargoId);
            Assert.That(row.Ask, Is.EqualTo(seed), cargoId);
        }

        // No local player is set here, so this Earth is an NPC colony: its warehouse admin (E5) manages it, and the
        // thinnest-pile refining batch (and its 0-ask stainless-steel row) no longer runs.
        Assert.That(Pulsar4X.Logistics.StockRules.AdminManagesWarehouse(colony), Is.True);
        Assert.That(colony.GetDataBlob<IndustryAbilityDB>().ProductionLines.Values.SelectMany(line => line.Jobs)
            .Where(job => job.ItemGuid == "stainless-steel" && job.StockRuleCargoId == null), Is.Empty);

        var hermes = colony.GetDataBlob<LaunchComplexDB>().LaunchQueue
            .Single(entry => entry.ShipName == "ISS Hermes");
        Assert.That(hermes.DesignId, Is.EqualTo("default-ship-design-freighter"));
        var express = sol.GetAllEntitiesWithDataBlob<ShipInfoDB>()
            .Single(ship => ship.GetDataBlob<NameDB>().GetName(player.Id) == "Planet Express Ship");
        Assert.That(express.GetDataBlob<ShipInfoDB>().Design.UniqueID, Is.EqualTo("default-ship-design-courier"));

        var stored = colony.GetDataBlob<CargoStorageDB>().TypeStores.Values
            .SelectMany(store => store.GetCargoables().Values)
            .ToList();
        var bays = stored.OfType<ComponentInstance>()
            .Where(instance => instance.Design.UniqueID == "default-design-ship-construction")
            .ToList();
        Assert.That(bays, Has.Count.EqualTo(1));
        Assert.That(stored.OfType<ComponentDesign>().Select(design => design.UniqueID),
            Does.Not.Contain("default-design-ship-construction"));
        Assert.That(stored.OfType<ComponentInstance>()
            .Count(instance => instance.Design.UniqueID == "default-design-merlin"), Is.EqualTo(5));

        var designs = player.GetDataBlob<FactionInfoDB>().ShipDesigns;
        var yard = colony.GetDataBlob<IndustryAbilityDB>().ProductionLines.Values
            .Single(line => line.IndustryTypeRates.ContainsKey("ship-assembly"));
        // The starting yard has an 85 t slip (Jon's call, 2026-11-15). Every starting hull fitted it then; these have outgrown it
        // since. Bigger slip or lighter hulls is an open choice: docs/agent-notes.md, "Starting hulls have outgrown the yard and the jump drive".
        Assert.That(yard.MaxVolume, Is.EqualTo(85000));
        Assert.That(designs.Values.Where(design => design.MassPerUnit > yard.MaxVolume).Select(design => design.UniqueID),
            Is.EquivalentTo(OverTheStartingSlip));

        // The starting yard is reproducible with starting research: the designer's slip range allows it.
        var info = player.GetDataBlob<FactionInfoDB>();
        var yardDesigner = new Pulsar4X.Components.ComponentDesigner(
            info.Data.ComponentTemplates["shipyard"], info.Data, player.GetDataBlob<Pulsar4X.Factions.FactionTechDB>());
        var slip = yardDesigner.ComponentDesignProperties["Slip Size"];
        slip.SetMax();
        Assert.That(slip.MaxValue, Is.GreaterThanOrEqualTo(yard.MaxVolume));

        var projected = new GameProjector(game).ProjectEntity(colony, player.Id).GetView<IndustryView>();
        var yardLine = projected!.ProductionLines.Single(line => line.IsShipyard);
        Assert.That(yardLine.RefitCargo.Select(part => part.DesignId), Does.Contain("default-design-ship-construction"));
        Assert.That(yardLine.RefitCargo.Where(part => part.DesignId == "default-design-ship-construction").Sum(part => part.Cost),
            Is.GreaterThan(0));
    }

    [Test]
    public void StartingInstallation_MissingDesign_ThrowsModLoadException()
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

        var blueprint = store.Colonies["colony-earth"];
        const string missingId = "missing-installation-design";
        blueprint.Installations = new List<ColonyBlueprint.StartingItemBlueprint>
        {
            new ColonyBlueprint.StartingItemBlueprint { Id = missingId, Amount = 1 }
        };

        var ex = Assert.Throws<ModLoadException>(() =>
            ColonyFactory.CreateFromBlueprint(game, player, species, sol, earth, blueprint));

        Assert.That(ex!.Errors[0].Field, Is.EqualTo("Installations"));
        Assert.That(ex.Errors[0].MissingId, Is.EqualTo(missingId));
    }

    static List<string> LargestPiles(Entity colony, int capacity)
    {
        var piles = new List<(string Id, long Stock)>();
        foreach (var store in colony.GetDataBlob<CargoStorageDB>().TypeStores.Values)
        {
            foreach (var cargo in store.GetCargoables().Values)
            {
                long stock = MarketBook.Stock(colony, cargo);
                if (stock > 0 && !string.IsNullOrEmpty(cargo.UniqueID))
                    piles.Add((cargo.UniqueID, stock));
            }
        }
        piles.Sort((a, b) =>
        {
            int byStock = b.Stock.CompareTo(a.Stock);
            return byStock != 0 ? byStock : string.CompareOrdinal(a.Id, b.Id);
        });
        return piles.Take(capacity).Select(pile => pile.Id).ToList();
    }

    static long StockOf(Entity colony, string cargoId)
    {
        var cargo = colony.GetFactionCargoDefinitions()!.GetAny(cargoId);
        return MarketBook.Stock(colony, cargo!);
    }
}
