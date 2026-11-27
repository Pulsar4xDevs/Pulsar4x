using System.Linq;
using NUnit.Framework;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests;

/// <summary>
/// Consumer goods, medical supplies and luxury goods are a factory manufacturing line, not a refinery job.
/// </summary>
[TestFixture]
public class FactoryManufacturedGoodsTests
{
    static readonly string[] Manufactured = { "consumer-goods", "medical-supplies", "luxury-goods" };

    [Test]
    public void TheThreeGoods_AreAManufacturingType_OnTheFactoryLine()
    {
        var store = Load();

        Assert.That(store.IndustryTypes.ContainsKey("manufacturing"), Is.True);
        Assert.That(store.IndustryTypes["manufacturing"].Name, Is.EqualTo("Manufacturing"));
        Assert.That(store.IndustryTypes["manufacturing"].EnergyPerPoint, Is.EqualTo(10));

        foreach (var id in Manufactured)
        {
            Assert.That(store.ProcessedMaterials[id].IndustryTypeID, Is.EqualTo("manufacturing"), id);
        }

        Assert.That(store.ProcessedMaterials["stainless-steel"].IndustryTypeID, Is.EqualTo("refining"));
        Assert.That(store.ProcessedMaterials["plastic"].IndustryTypeID, Is.EqualTo("refining"));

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

        var steel = store.ProcessedMaterials["stainless-steel"];
        Assert.That(IndustryTools.LineAccepts(refineryLine, steel), Is.True);
        Assert.That(IndustryTools.LineAccepts(factoryLine, steel), Is.False);
    }

    static ModDataStore Load()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        return store;
    }

    static (Entity Faction, FactionDataStore Data) Faction(ModDataStore store)
    {
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        var faction = FactionFactory.CreateBasicFaction(game, "FactoryGoods", "FG", 0);
        return (faction, faction.GetDataBlob<FactionInfoDB>().Data);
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
