using System.Linq;
using NUnit.Framework;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests;

/// <summary>Every power generation template is one category, "Energy Generator", in the designer and the part lists.</summary>
[TestFixture]
[Category("FastCheck")]
public class EnergyComponentTypeTests
{
    [Test]
    public void EveryPowerGenerationTemplate_IsAnEnergyGenerator()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        var generators = store.ComponentTemplates.Values.Where(t => t.ComponentType == "Energy Generator").Select(t => t.UniqueID);
        Assert.That(generators, Is.EquivalentTo(new[]
        {
            "reactor", "rtg", "fuel-cell", "steam-turbine-reactor", "fusion-reactor", "solarArray", "thermal-plant", "oxidiser-turbine", "fission-plant",
            "solar-farm", "prefab-power",
        }));
        Assert.That(store.ComponentTemplates.Values.Any(t => t.ComponentType == "Energy Generation"), Is.False);
    }
}
