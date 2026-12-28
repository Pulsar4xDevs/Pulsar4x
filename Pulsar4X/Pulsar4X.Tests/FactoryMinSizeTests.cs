using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests;

/// <summary>
/// "Can't design a factory of different size": the site-built factories take their maximum Size from Factory Maximum
/// Size, 1000 at level 0, and their minimum was 1000 too, so the slider was pinned. The minimum is now 500.
/// </summary>
[TestFixture]
[Category("FastCheck")]
public class FactoryMinSizeTests
{
    static readonly string[] Templates =
    {
        "factory-site",
        "electronics-fab",
        "precision-works",
        "bio-lab",
        "construction-yard",
        "munitions-plant",
    };

    Entity _faction = null!;

    FactionDataStore Data => (_faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB))).Data;

    [SetUp]
    public void SetUp()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        _faction = FactionFactory.CreateBasicFaction(game, "Factories", "FAC", 0);
        foreach (var good in Data.LockedCargoGoods.GetAll().Values.Select(cargo => cargo.UniqueID).ToList())
            Data.Unlock(good);
    }

    [TestCaseSource(nameof(Templates))]
    public void Size_HasRoomBelowTheLevel0Maximum(string templateId)
    {
        Data.Unlock(templateId);
        if (!_faction.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
        var designer = new ComponentDesigner(Data.ComponentTemplates[templateId], Data, factionTechDB);
        Assert.That(designer.TryGetProperty("Size", out var size));
        size!.SetMin();
        size.SetMax();
        Assert.That(size.MaxValue, Is.EqualTo(1000), "Factory Maximum Size at level 0");
        Assert.That(size.MinValue, Is.EqualTo(500));
        Assert.That(size.MinValue, Is.LessThan(size.MaxValue));

        size.SetValueFromInput(500);
        Assert.That(size.Value, Is.EqualTo(500), "the minimum is a size the slider keeps");
        size.SetValueFromInput(400);
        Assert.That(size.Value, Is.EqualTo(500), "below the minimum clamps to it");

        var small = Design(templateId, 500);
        var full = Design(templateId, 1000);
        Assert.That(small.MassPerUnit, Is.GreaterThan(0));
        Assert.That(small.MassPerUnit, Is.LessThan(full.MassPerUnit), "a 500 design is a smaller building");
    }

    ComponentDesign Design(string templateId, double size)
    {
        var blueprint = new ComponentDesignBlueprint
        {
            UniqueID = "min-size-" + templateId + "-" + size,
            Name = templateId + " " + size,
            TemplateId = templateId,
            Properties = new List<ComponentDesignBlueprint.Property> { new() { Key = "Size", Value = new JValue(size) } },
        };
        ComponentDesigner.StartResearched = true;
        try { return ComponentDesignFromJson.Create(_faction, Data, blueprint); }
        finally { ComponentDesigner.StartResearched = false; }
    }
}
