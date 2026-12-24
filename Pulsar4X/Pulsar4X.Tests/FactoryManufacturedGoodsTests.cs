using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests;

/// <summary>
/// Consumer goods, medical supplies, luxury goods and electronics are a factory manufacturing line.
/// Concrete (id space-crete) stays a refinery job; the manufacturing NPC kit includes a site refinery so it can make it.
/// </summary>
[TestFixture]
public class FactoryManufacturedGoodsTests
{
    static readonly string[] Manufactured = { "consumer-goods", "medical-supplies", "luxury-goods", "electronics" };
    static readonly string[] Buyers = { "Euro Consortium", "Sino-Pacific Coalition" };

    [Test]
    public void ManufacturedGoods_AreAFactoryLine_AndSpaceCreteStaysOnTheRefinery()
    {
        var store = LoadWarp();

        Assert.That(store.IndustryTypes.ContainsKey("manufacturing"), Is.True);
        Assert.That(store.IndustryTypes["manufacturing"].Name, Is.EqualTo("Manufacturing"));
        Assert.That(store.IndustryTypes["manufacturing"].EnergyPerPoint, Is.EqualTo(10));

        foreach (var id in Manufactured)
        {
            Assert.That(store.ProcessedMaterials[id].IndustryTypeID, Is.EqualTo("manufacturing"), id);
        }

        Assert.That(store.ProcessedMaterials["stainless-steel"].IndustryTypeID, Is.EqualTo("refining"));
        Assert.That(store.ProcessedMaterials["plastic"].IndustryTypeID, Is.EqualTo("refining"));
        Assert.That(store.ProcessedMaterials["space-crete"].IndustryTypeID, Is.EqualTo("refining"));

        var (faction, data) = Faction(store);
        var factory = Design(faction, data, store, "default-design-factory-site");
        var prefab = Design(faction, data, store, "default-design-factory");
        var refinery = Design(faction, data, store, "default-design-refinery-site");

        var factoryRates = factory.GetAttribute<IndustryAtb>().IndustryPoints;
        Assert.That(factoryRates["manufacturing"], Is.EqualTo(100), "site Size 1000 x 0.1");
        Assert.That(factoryRates.ContainsKey("component-construction"), Is.True);
        Assert.That(prefab.GetAttribute<IndustryAtb>().IndustryPoints["manufacturing"], Is.EqualTo(20), "prefab Size 200 x 0.1");

        var factoryLine = new IndustryAbilityDB.ProductionLine { IndustryTypeRates = factoryRates };
        var refineryLine = new IndustryAbilityDB.ProductionLine
        {
            IndustryTypeRates = refinery.GetAttribute<IndustryAtb>().IndustryPoints
        };
        Assert.That(refineryLine.IndustryTypeRates.ContainsKey("manufacturing"), Is.False);
        Assert.That(refineryLine.IndustryTypeRates.ContainsKey("refining"), Is.True);

        foreach (var id in Manufactured)
        {
            var good = store.ProcessedMaterials[id];
            Assert.That(IndustryTools.LineAccepts(factoryLine, good), Is.True, id);
            Assert.That(IndustryTools.LineAccepts(refineryLine, good), Is.False, id);
        }

        foreach (var id in new[] { "stainless-steel", "space-crete" })
        {
            var good = store.ProcessedMaterials[id];
            Assert.That(IndustryTools.LineAccepts(refineryLine, good), Is.True, id);
            Assert.That(IndustryTools.LineAccepts(factoryLine, good), Is.False, id);
        }
    }

    [Test]
    public void ManufacturingKit_IncludesASiteRefinery_InBothScenarios()
    {
        foreach (var store in new[] { LoadWarp(), LoadEarly() })
        {
            var kit = store.NpcCompanyKits["npc-kit-manufacturing"];
            Assert.That(kit.Installations.Any(i => i.Id == "default-design-factory-site" && i.Amount == 1), Is.True);
            Assert.That(kit.Installations.Any(i => i.Id == "default-design-refinery-site" && i.Amount == 1),
                Is.True, store.ScenarioNamespace);
        }
    }

    [Test]
    public void EuroAndSino_StartWithTheirOwnFoodStock_InBothScenarios()
    {
        // HoldDays 30 x UsePerDayPerMillion 3,000 at 1 million pop: Min 90,000. Since 2026-12-23 a bloc's people eat from
        // stock (no Earth exemption), so each bloc starts with 15,000 t of food beside its farms, well above that Min.
        foreach (var store in new[] { LoadWarp(), LoadEarly() })
        {
            foreach (var name in Buyers)
            {
                var colony = store.Colonies.Values.Single(c => c.Name == name);
                var food = colony.Cargo!.Single(c => c.Id == "food");
                Assert.That(food.Amount, Is.EqualTo(15_000_000u), $"{store.ScenarioNamespace} {name}");
                Assert.That(food.Amount, Is.GreaterThan(0));
                var row = colony.Market!.Single(r => r.CargoId == "food");
                Assert.That(row.HoldDays * row.UsePerDayPerMillion, Is.EqualTo(90_000));
            }
        }
    }

    static ModDataStore LoadWarp() => Load("Data/scenarios/warp-tech-start/scenarioInfo.json");
    static ModDataStore LoadEarly() => Load("Data/scenarios/early-tech/scenarioInfo.json");

    static ModDataStore Load(string scenario)
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario(scenario, store);
        return store;
    }

    static (Entity Faction, FactionDataStore Data) Faction(ModDataStore store)
    {
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        var faction = FactionFactory.CreateBasicFaction(game, "FactoryGoods", "FG", 0);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        return (faction, factionInfoDB.Data);
    }

    static ComponentDesign Design(Entity faction, FactionDataStore data, ModDataStore store, string designId)
    {
        var blueprint = store.ComponentDesigns[designId];
        data.Unlock(blueprint.TemplateId);
        ComponentDesigner.StartResearched = true;
        try
        {
            return ComponentDesignFromJson.Create(faction, data, blueprint);
        }
        finally
        {
            ComponentDesigner.StartResearched = false;
        }
    }
}
