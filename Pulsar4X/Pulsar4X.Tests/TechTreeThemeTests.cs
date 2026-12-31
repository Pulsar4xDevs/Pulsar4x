using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests;

[TestFixture]
public class TechTreeThemeTests
{
    static readonly string[] CanonicalThemes =
    {
        "Ground combat",
        "Space combat",
        "Industry & mining",
        "Shipbuilding",
        "Propulsion",
        "Power",
        "Sensors & survey",
        "Colonies & society",
    };

    [Test]
    [Category("FastCheck")]
    public void EveryBaseTech_HasAtLeastOneCanonicalTheme()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        Assert.That(store.Techs, Is.Not.Empty);

        foreach (var (id, tech) in store.Techs)
        {
            Assert.That(tech.Themes, Is.Not.Null.And.Not.Empty, $"Tech {id} must have at least one theme");
            foreach (var theme in tech.Themes)
                Assert.That(CanonicalThemes, Does.Contain(theme), $"Tech {id} has unknown theme '{theme}'");
        }
    }

    [Test]
    [Category("FastCheck")]
    public void TechTreeGraph_ThemeCountsAndHighlighting_SupportMultiThemeTechs()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        var input = TechTreeData.From(store);
        var graph = TechTreeGraph.Build(input, TechTreeData.EvaluateCost);

        var counts = graph.ThemeCounts();
        Assert.That(counts.Select(c => c.Theme), Is.EquivalentTo(CanonicalThemes));
        Assert.That(counts.All(c => c.Count > 0), Is.True);

        var ground = graph.IdsInTheme("Ground combat");
        var space = graph.IdsInTheme("Space combat");
        Assert.That(ground, Does.Contain("tech-high-explosives"));
        Assert.That(space, Does.Contain("tech-high-explosives"));
        Assert.That(ground, Does.Contain("tech-solid-fuel"));
        Assert.That(space, Does.Contain("tech-solid-fuel"));
    }
}
