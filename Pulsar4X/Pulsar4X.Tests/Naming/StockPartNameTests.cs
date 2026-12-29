using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Naming;

namespace Pulsar4X.Tests.Naming;

/// <summary>The stock ship parts of the Warp Tech and Early Tech starts are named as the built-in auto-naming would name them.</summary>
[TestFixture]
[Category("FastCheck")]
public class StockPartNameTests
{
    [TestCase("warp-tech-start", "Pulsar4x.Scenario.WarpTechStart", "colony-earth", 60)]
    [TestCase("early-tech", "Pulsar4x.Scenario.EarlyTech", "colony-early-earth", 4)]
    public void StockShipParts_AreNamedByAutoNaming(string scenario, string ns, string colonyId, int atLeast)
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        if (scenario != "warp-tech-start")
            new ModLoader().LoadScenario($"Data/scenarios/{scenario}/scenarioInfo.json", store);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        var faction = FactionFactory.CreateBasicFaction(game, "Names", "NM", 0);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = info.Data;

        // The tech the start builds its designs with.
        var colony = store.Colonies[colonyId];
        foreach (var id in colony.StartingResearchable ?? new List<string>())
            data.Unlock(id);
        foreach (var id in colony.StartingItems ?? new List<string>())
        {
            data.Unlock(id);
            if (data.Techs.ContainsKey(id))
                data.IncrementTechLevel(id);
        }

        var rules = new NamingRules();
        // Versions count on from the designs this scenario inherits and from its own earlier ones, in file order.
        var existing = store.ComponentDesigns.Values.Where(d => d.ModNamespace != ns).Select(d => d.Name).ToList();
        var failures = new List<string>();
        int checkedParts = 0;
        foreach (var blueprint in store.ComponentDesigns.Values.Where(d => d.ModNamespace == ns))
        {
            if (!store.ComponentTemplates[blueprint.TemplateId].MountType.HasFlag(ComponentMountType.ShipComponent))
                continue;
            data.Unlock(blueprint.TemplateId);
            var designer = ComponentDesignFromJson.Designer(faction, data, blueprint);
            designer.EvalAll();
            var facts = DesignNaming.ComponentFacts(designer);
            // The general cargo hold template is being renamed "Cargo Hold"; its stock parts already carry that name.
            if (facts.TemplateId == "general-cargo-hold" && facts.TemplateName == "General Cargo Hold")
                facts = facts with { TemplateName = "Cargo Hold" };
            string expected = AutoNaming.ComponentName(rules.ComponentRuleFor(blueprint.TemplateId), facts, existing);
            existing.Add(expected);
            checkedParts++;
            if (blueprint.Name != expected)
                failures.Add($"{blueprint.UniqueID}: '{blueprint.Name}', auto-naming gives '{expected}'");
        }
        Assert.That(failures, Is.Empty, string.Join("\n", failures));
        Assert.That(checkedParts, Is.GreaterThanOrEqualTo(atLeast));
    }
}
