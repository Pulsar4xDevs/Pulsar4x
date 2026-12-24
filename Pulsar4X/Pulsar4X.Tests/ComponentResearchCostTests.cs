using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests;

/// <summary>
/// Component design research cost (backlog 27, docs/plans/component-research-cost.md). Complicated templates cost
/// Min(CAP, BASE * Pow(STAT / REF, 0.5)) RP for a new design; basic templates cost 0. The expected numbers are the
/// proposal's small / medium / large examples (the engine truncates to a long).
/// </summary>
[TestFixture]
public class ComponentResearchCostTests
{
    static (Game game, Entity faction, FactionDataStore data) Faction()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        var faction = FactionFactory.CreateBasicFaction(game, "Research Cost", "RC", 0);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionInfoDB.Data;
        // Engine fuels and tank shells are looked up among the faction's unlocked materials.
        foreach (var id in store.ProcessedMaterials.Keys)
            data.Unlock(id);
        return (game, faction, data);
    }

    static long Cost(Entity faction, FactionDataStore data, string templateId, params DesignerInput[] inputs)
    {
        data.Unlock(templateId);
        if (!faction.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
        var designer = DesignerInputs.Build(data, factionTechDB, data.ComponentTemplates[templateId], inputs);
        foreach (var input in inputs.Where(i => i.NumericValue != null))
            Assert.That(designer.ComponentDesignProperties[input.PropertyName].Value, Is.EqualTo(input.NumericValue!.Value),
                $"{templateId} {input.PropertyName} was clamped");
        return designer.ResearchCostValue;
    }

    [TestCase("conventional-engine", "Mass", 100, 31)]
    [TestCase("conventional-engine", "Mass", 250, 50)]
    [TestCase("conventional-engine", "Mass", 8400, 289)]
    [TestCase("scntr-engine", "Mass", 1500, 173)]
    [TestCase("scntr-engine", "Mass", 2000, 200)]
    [TestCase("scntr-engine", "Mass", 8400, 409)]
    [TestCase("ion-engine", "Mass", 100, 126)]
    [TestCase("ion-engine", "Mass", 1000, 400)]
    [TestCase("ion-engine", "Mass", 10000, 1264)]
    [TestCase("plasma-engine", "Mass", 400, 268)]
    [TestCase("plasma-engine", "Mass", 2000, 600)]
    [TestCase("plasma-engine", "Mass", 20000, 1897)]
    [TestCase("alcubierre-warp-drive", "Mass", 250, 158)]
    [TestCase("alcubierre-warp-drive", "Mass", 2500, 500)]
    [TestCase("alcubierre-warp-drive", "Mass", 25000, 1581)]
    [TestCase("steam-turbine-reactor", "Mass", 2000, 200)]
    [TestCase("steam-turbine-reactor", "Mass", 7000, 374)]
    [TestCase("steam-turbine-reactor", "Mass", 500000, 2000)]
    [TestCase("rtg", "Mass", 25, 31)]
    [TestCase("rtg", "Mass", 1000, 200)]
    [TestCase("rtg", "Mass", 25000, 1000)]
    [TestCase("reactor", "Mass", 1000, 163)]
    [TestCase("reactor", "Mass", 25000, 816)]
    [TestCase("fuel-cell", "Mass", 50, 67)]
    [TestCase("fuel-cell", "Mass", 20000, 1341)]
    [TestCase("solarArray", "Area", 1, 5)]
    [TestCase("solarArray", "Area", 100, 50)]
    [TestCase("solarArray", "Area", 10000, 500)]
    [TestCase("thermal-plant", "Output", 7, 15)]
    [TestCase("thermal-plant", "Output", 75, 50)]
    [TestCase("thermal-plant", "Output", 2000, 258)]
    [TestCase("oxidiser-turbine", "Size", 5, 12)]
    [TestCase("oxidiser-turbine", "Size", 500, 129)]
    [TestCase("fission-plant", "Size", 2, 48)]
    [TestCase("fission-plant", "Size", 75, 300)]
    [TestCase("fission-plant", "Size", 2000, 1549)]
    [TestCase("solar-farm", "Area", 1000, 5)]
    [TestCase("solar-farm", "Area", 100000, 50)]
    [TestCase("solar-farm", "Area", 10000000, 500)]
    [TestCase("passive-sensor", "Antenna Size", 1, 21)]
    [TestCase("passive-sensor", "Antenna Size", 5.5, 50)]
    [TestCase("passive-sensor", "Antenna Size", 50, 150)]
    [TestCase("passive-sensor", "Antenna Size", 5000, 500)]
    [TestCase("geo-surveyor", "Survey Speed", 1, 50)]
    [TestCase("geo-surveyor", "Survey Speed", 3, 86)]
    [TestCase("crust-surveyor", "Survey Speed", 1, 100)]
    [TestCase("crust-surveyor", "Survey Speed", 3, 173)]
    [TestCase("gravitational-surveyor", "Survey Speed", 1, 50)]
    [TestCase("gravitational-surveyor", "Survey Speed", 10, 158)]
    [TestCase("crust-survey-station", "Survey Speed", 2, 22)]
    [TestCase("crust-survey-station", "Survey Speed", 5, 35)] // REF 10 is above the level-0 slider (2 to 6)
    [TestCase("dedicated-mine", "Area", 10000, 5)]
    [TestCase("dedicated-mine", "Area", 1000000, 50)]
    [TestCase("dedicated-mine", "Area", 100000000, 500)]
    [TestCase("mantle-mine", "Area", 10000, 25)]
    [TestCase("mantle-mine", "Area", 1000000, 250)]
    [TestCase("mantle-mine", "Area", 100000000, 2500)]
    [TestCase("seabed-mine", "Area", 1000000, 50)]
    [TestCase("automine", "Size", 5, 50)]
    [TestCase("automine", "Size", 50, 158)]
    [TestCase("automine", "Size", 5000, 500)]
    [TestCase("asteroid-miner", "Mining Rate", 1, 5)]
    [TestCase("asteroid-miner", "Mining Rate", 100, 50)]
    [TestCase("asteroid-miner", "Mining Rate", 1000, 158)]
    public void ComplicatedTemplate_CostsTheProposalsExample(string templateId, string stat, double value, long rp)
    {
        var (_, faction, data) = Faction();
        Assert.That(Cost(faction, data, templateId, new DesignerInput(stat, value)), Is.EqualTo(rp));
    }

    // Each design input is the template default.
    [TestCase("battery-bank")]
    [TestCase("grid-battery")]
    [TestCase("admin-complex")]
    [TestCase("research-lab")]
    [TestCase("naval-academy")]
    [TestCase("ship-command")]
    [TestCase("factory")]
    [TestCase("refinery-site")]
    [TestCase("shipyard")]
    [TestCase("farm-site")]
    [TestCase("ship-construction")]
    [TestCase("general-cargo-hold")]
    [TestCase("crew-quarters")]
    public void BasicTemplate_IsFree(string templateId)
    {
        var (_, faction, data) = Faction();
        Assert.That(Cost(faction, data, templateId), Is.EqualTo(0));
    }

    [TestCase("stainless-steel", 2500, 0)]
    [TestCase("aluminium", 2500, 0)]
    [TestCase("carbon-fibre", 250, 31)]
    [TestCase("carbon-fibre", 2500, 100)]
    [TestCase("carbon-fibre", 1000000, 1000)]
    public void FuelTank_OnlyCarbonFibreCostsResearch(string material, double volume, long rp)
    {
        var (_, faction, data) = Faction();
        Assert.That(Cost(faction, data, "fuel-tank", new DesignerInput("Shell Material", StringValue: material),
            new DesignerInput("Tank Volume", volume)), Is.EqualTo(rp));
    }

    static ComponentDesign PlayerDesign(Game game, Entity faction, string templateId, string name, params DesignerInput[] inputs)
    {
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        info.Data.Unlock(templateId);
        var result = new CommandTranslator(game).Translate(faction, faction,
            new CreateComponentDesignCommand(faction.Id, templateId, name, inputs));
        Assert.That(result.Accepted, Is.True, result.RejectionReason);
        return info.InternalComponentDesigns.Values.Single(d => d.Name == name);
    }

    [Test]
    public void APlayersCostlyDesign_IsAPrototypeUntilResearched_AndAFreeOneIsBuildable()
    {
        var (game, faction, _) = Faction();
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));

        var engine = PlayerDesign(game, faction, "conventional-engine", "Player Rocket", new DesignerInput("Mass", 1000));
        Assert.That(engine.ResearchCostValue, Is.EqualTo(100));
        Assert.That(info.IndustryDesigns.ContainsKey(engine.UniqueID), Is.False, "not buildable before research");
        Assert.That(info.Data.LockedCargoGoods.Contains(engine.UniqueID), Is.True);
        Assert.That(engine.DesignVersion, Is.EqualTo(0), "a prototype is DesignVersion 0");
        var tech = info.Data.Techs[engine.TechID];
        Assert.That(tech.Level, Is.EqualTo(0));
        Assert.That(tech.ResearchCost, Is.EqualTo(100));

        var carbon = PlayerDesign(game, faction, "fuel-tank", "Player Carbon Tank",
            new DesignerInput("Shell Material", StringValue: "carbon-fibre"), new DesignerInput("Tank Volume", 2500));
        Assert.That(carbon.ResearchCostValue, Is.EqualTo(100));
        Assert.That(info.IndustryDesigns.ContainsKey(carbon.UniqueID), Is.False, "a carbon fibre tank is a prototype");

        var steel = PlayerDesign(game, faction, "fuel-tank", "Player Steel Tank",
            new DesignerInput("Shell Material", StringValue: "stainless-steel"), new DesignerInput("Tank Volume", 2500));
        Assert.That(steel.ResearchCostValue, Is.EqualTo(0));
        Assert.That(info.IndustryDesigns.ContainsKey(steel.UniqueID), Is.True, "a free design is buildable at once");
        Assert.That(info.Data.Techs[steel.TechID].Level, Is.EqualTo(1));
        Assert.That(steel.DesignVersion, Is.EqualTo(1), "created researched: never a prototype");
    }

    [Test]
    public void FinishingADesignsResearch_UnlocksIt_AtDesignVersion1()
    {
        var (game, faction, _) = Faction();
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var engine = PlayerDesign(game, faction, "conventional-engine", "Researched Rocket", new DesignerInput("Mass", 1000));
        Assert.That(engine.DesignVersion, Is.EqualTo(0));

        var tech = info.Data.Techs[engine.TechID];
        info.Data.AddTechPoints(tech, tech.ResearchCost - 1);
        Assert.That(engine.DesignVersion, Is.EqualTo(0), "research not done yet");
        Assert.That(info.Data.LockedCargoGoods.Contains(engine.UniqueID), Is.True);

        info.Data.AddTechPoints(tech, 1);
        Assert.That(tech.Level, Is.EqualTo(1));
        Assert.That(info.Data.CargoGoods.Contains(engine.UniqueID), Is.True);
        Assert.That(info.Data.LockedCargoGoods.Contains(engine.UniqueID), Is.False);
        Assert.That(engine.DesignVersion, Is.EqualTo(1), "research done: no longer a prototype");
    }

    [Test]
    public void StartDesigns_StayResearched_WhateverTheyCost()
    {
        var (_, faction, data) = Faction();
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);

        var costly = store.ComponentDesigns.Values
            .Where(d => d.TemplateId is "conventional-engine" or "alcubierre-warp-drive" or "dedicated-mine" or "passive-sensor")
            .ToList();
        Assert.That(costly, Is.Not.Empty);
        foreach (var blueprint in costly)
            data.Unlock(blueprint.TemplateId);

        ComponentDesigner.StartResearched = true;
        try
        {
            foreach (var blueprint in costly)
            {
                var design = ComponentDesignFromJson.Create(faction, data, blueprint);
                Assert.That(design.ResearchCostValue, Is.GreaterThan(0), blueprint.UniqueID);
                Assert.That(info.IndustryDesigns.ContainsKey(design.UniqueID), Is.True, blueprint.UniqueID);
                Assert.That(design.DesignVersion, Is.EqualTo(1), blueprint.UniqueID + ": a start design is not a prototype");
            }
        }
        finally { ComponentDesigner.StartResearched = false; }
    }
}
