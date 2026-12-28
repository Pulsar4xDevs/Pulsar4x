using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Newtonsoft.Json.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests;

/// <summary>
/// The thermal plant's tweakable is "Output" (it was "Size"), its nameplate output shows in the component
/// stats, and designs and saves that still key "Size" load the same plant.
/// </summary>
[TestFixture]
public class ThermalPlantOutputTests
{
    const string Template = "thermal-plant";

    static (Entity faction, FactionDataStore data) Faction()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        var faction = FactionFactory.CreateBasicFaction(game, "Test Faction", "TF", 0);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionInfoDB.Data;
        data.Unlock(Template);
        return (faction, data);
    }

    static ComponentDesign Create(Entity faction, FactionDataStore data, ComponentDesignBlueprint blueprint)
    {
        ComponentDesigner.StartResearched = true;
        try { return ComponentDesignFromJson.Create(faction, data, blueprint); }
        finally { ComponentDesigner.StartResearched = false; }
    }

    static ComponentDesign Design(Entity faction, FactionDataStore data, string id, string key, double value)
        => Create(faction, data, new ComponentDesignBlueprint
        {
            UniqueID = id,
            Name = id,
            TemplateId = Template,
            Properties = new() { new ComponentDesignBlueprint.Property { Key = key, Value = new JValue(value) } },
        });

    [Test]
    public void Tweakable_IsNamedOutput_InMegawatts()
    {
        var (_, data) = Faction();
        var properties = data.ComponentTemplates[Template].Properties;
        var output = properties.Single(p => p.Name == "Output");
        Assert.That(output.GuiHint, Is.EqualTo(GuiHint.GuiSelectionMaxMin));
        Assert.That(output.Units, Is.EqualTo("MW"));
        Assert.That(properties.Select(p => p.Name), Has.No.Member("Size"));
    }

    [Test]
    public void ComponentStats_ShowTheNameplateOutput()
    {
        var (faction, data) = Faction();
        var design = Design(faction, data, "thermal-40", "Output", 40);
        Assert.That(design.DisplayProperties, Does.ContainKey("Nameplate Output"));
        Assert.That(design.DisplayProperties["Nameplate Output"], Is.EqualTo(40).Within(1e-9));
        Assert.That(design.TemplatePropertyValues.Single(p => p.propName == "Output").propValue, Is.EqualTo(40.0));
        Assert.That(design.GetAttribute<PowerPlantAtb>().Size_MW, Is.EqualTo(40).Within(1e-9));
    }

    [Test]
    public void JsonDesign_KeyedSize_MatchesOneKeyedOutput()
    {
        var (faction, data) = Faction();
        var bySize = Design(faction, data, "thermal-size", "Size", 40);
        var byOutput = Design(faction, data, "thermal-output", "Output", 40);
        AssertSamePlant(bySize, byOutput);
    }

    [Test]
    public void SavedDesignerInputs_KeyedSize_MatchOnesKeyedOutput()
    {
        var (faction, data) = Faction();
        if (!faction.TryGetDataBlob<FactionTechDB>(out var techs)) throw new KeyNotFoundException(nameof(FactionTechDB));
        var template = data.ComponentTemplates[Template];
        var bySize = DesignerInputs.Build(data, techs, template, new[] { new DesignerInput("Size", 40) });
        var byOutput = DesignerInputs.Build(data, techs, template, new[] { new DesignerInput("Output", 40) });
        Assert.That(bySize.ComponentDesignProperties["Output"].Value, Is.EqualTo(40).Within(1e-9));
        Assert.That(bySize.MassValue, Is.EqualTo(byOutput.MassValue));
        Assert.That(bySize.ComponentDesignProperties["Fuel Use"].Value, Is.EqualTo(byOutput.ComponentDesignProperties["Fuel Use"].Value));
    }

    [TestCase("early-tech", "default-design-thermal-plant-7", 7)]
    [TestCase("warp-tech-start", "default-design-thermal-plant-75", 75)]
    public void ScenarioPlantDesigns_StillLoad(string scenario, string designId, double megawatts)
    {
        // The scenario's own design blueprint, still keyed "Size", built for a faction on the base template.
        var scenarioStore = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", scenarioStore);
        new ModLoader().LoadScenario($"Data/scenarios/{scenario}/scenarioInfo.json", scenarioStore);
        var blueprint = scenarioStore.ComponentDesigns[designId];
        Assert.That(blueprint.Properties!.Select(p => p.Key), Is.EqualTo(new[] { "Size" }));

        var (faction, data) = Faction();
        var design = Create(faction, data, blueprint);
        Assert.That(design.GetAttribute<PowerPlantAtb>().Size_MW, Is.EqualTo(megawatts).Within(1e-9));
        Assert.That(design.DisplayProperties["Nameplate Output"], Is.EqualTo(megawatts).Within(1e-9));
        Assert.That(design.MassPerUnit, Is.EqualTo(megawatts * 5000).Within(1e-6));
    }

    static void AssertSamePlant(ComponentDesign a, ComponentDesign b)
    {
        Assert.That(a.MassPerUnit, Is.EqualTo(b.MassPerUnit));
        Assert.That(a.CrewReq, Is.EqualTo(b.CrewReq));
        Assert.That(a.CreditCost, Is.EqualTo(b.CreditCost));
        Assert.That(a.IndustryPointCosts, Is.EqualTo(b.IndustryPointCosts));
        Assert.That(a.DisplayProperties, Is.EquivalentTo(b.DisplayProperties));
        Assert.That(a.TemplatePropertyValues, Is.EquivalentTo(b.TemplatePropertyValues));
        var plantA = a.GetAttribute<PowerPlantAtb>();
        var plantB = b.GetAttribute<PowerPlantAtb>();
        Assert.That(plantA.Size_MW, Is.EqualTo(plantB.Size_MW));
        Assert.That(plantA.Efficiency, Is.EqualTo(plantB.Efficiency));
        Assert.That(plantA.FuelId, Is.EqualTo(plantB.FuelId));
    }
}
