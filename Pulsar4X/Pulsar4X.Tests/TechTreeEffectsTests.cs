using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests;

[TestFixture]
public class TechTreeEffectsTests
{
    [Test]
    [Category("FastCheck")]
    public void TechTreeData_DerivesComponentGroundKitAndGroundComponentEffects()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        var graph = TechTreeGraph.Build(TechTreeData.From(store), TechTreeData.EvaluateCost);

        // Solid Fuel: Missile SRB (component formula) + ground rockets/missiles (ground-component & ground-kit).
        var solid = graph.Find("tech-solid-fuel")!;
        Assert.That(solid, Is.Not.Null);
        Assert.That(solid.Effects.Any(e => e.Target.Contains("Missile SRB") && e.Summary.Contains("Exhaust Velocity") && e.Summary.Contains("+2%")), Is.True);
        Assert.That(solid.Effects.Any(e => e.Target.Contains("Missile SRB") && e.Summary.Contains("Fuel Consumption") && e.Summary.Contains("-2%")), Is.True);
        Assert.That(solid.Effects.Any(e => e.Source == "ground-component" && e.Summary.Contains("RangeM +3%")), Is.True);

        // Guidance: ground kit template unlock/gate.
        var guidance = graph.Find("tech-guidance")!;
        Assert.That(guidance.Effects.Any(e => e.Source == "ground-kit"), Is.True);

        // Field Medicine: ground component Techs entry.
        var med = graph.Find("tech-field-medicine")!;
        Assert.That(med.Effects.Any(e => e.Target == "Medical kit" && e.Summary.Contains("MedicalCare +20%")), Is.True);
    }

    [Test]
    [Category("FastCheck")]
    public void TechTreeGraph_FlagsTechWithNoUnlocksAndNoKnownEffects()
    {
        var input = new TechTreeInput(
            new[]
            {
                new TechTreeSpec("tech-dead", "Dead Tech", "", "cat", "Cat", "100", 1, System.Array.Empty<TechTreeUnlock>()),
                new TechTreeSpec("tech-live", "Live Tech", "", "cat", "Cat", "100", 1, System.Array.Empty<TechTreeUnlock>(), null,
                    new[] { new TechTreeEffect("SRB", "Exhaust Velocity +2% per level", "component") }),
            },
            System.Array.Empty<TechTreeUnlockable>());
        var graph = TechTreeGraph.Build(input, TechTreeData.EvaluateCost);
        Assert.That(graph.Warnings.NoKnownEffectTechs, Is.EqualTo(new[] { "tech-dead" }));
    }
}
