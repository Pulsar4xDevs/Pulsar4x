using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Components;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests;

/// <summary>
/// Production-line process capacity must be set on the template. <see cref="PowerConsumerAtb.EffectiveProcessCapacity_kW"/>
/// still falls back to the installed <see cref="PowerConsumerAtb.Draw_kW"/> when it is 0, so older saves keep their
/// throughput, but a new factory-like template that left it unset would silently use the larger installed load as its
/// daily energy cap (about 12 times for a factory).
/// </summary>
[TestFixture]
[Category("FastCheck")]
public class ProcessCapacityTemplateTests
{
    [Test]
    public void ProductionLineTemplates_SetAProcessCapacity_AboveZero()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        var faction = FactionFactory.CreateBasicFaction(game, "Capacity", "CAP", 0);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionInfoDB.Data;
        foreach (var good in data.LockedCargoGoods.GetAll().Values.Select(cargo => cargo.UniqueID).ToList())
            data.Unlock(good);

        var lines = store.ComponentTemplates
            .Where(kv => HasAttribute(kv.Value, typeof(IndustryAtb)) && HasAttribute(kv.Value, typeof(PowerConsumerAtb)))
            .Select(kv => kv.Key)
            .OrderBy(id => id)
            .ToList();
        Assert.That(lines, Is.Not.Empty, "expected factory, refinery, shipyard and farm templates");

        var missing = new List<string>();
        ComponentDesigner.StartResearched = true;
        try
        {
            foreach (var id in lines)
            {
                data.Unlock(id);
                var design = ComponentDesignFromJson.Create(faction, data, new ComponentDesignBlueprint
                {
                    UniqueID = "capacity-" + id,
                    Name = id,
                    TemplateId = id,
                });
                var capacity = design.GetAttribute<PowerConsumerAtb>().ProcessCapacity_kW;
                if (!(capacity > 0))
                    missing.Add($"{id}: ProcessCapacity_kW is {capacity}, draw {design.GetAttribute<PowerConsumerAtb>().Draw_kW} kW");
            }
        }
        finally
        {
            ComponentDesigner.StartResearched = false;
        }

        Assert.That(missing, Is.Empty,
            "every production-line template (IndustryAtb + PowerConsumerAtb) must set Process Capacity > 0:\n" +
            string.Join("\n", missing));
    }

    static bool HasAttribute(ComponentTemplateBlueprint template, System.Type attribute)
    {
        var name = attribute.FullName;
        return template.Properties != null && template.Properties.Any(p =>
            !string.IsNullOrEmpty(p.AttributeType) &&
            (p.AttributeType == name || p.AttributeType == attribute.Name || p.AttributeType.EndsWith("." + attribute.Name)));
    }
}
