using System.Linq;
using NUnit.Framework;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests;

/// <summary>
/// Every mine template with a Mineral Type dropdown offers Cobalt. The surface (dedicated) mine once listed only the
/// nickel ore that brings cobalt up as a by-product, while the mantle and seabed mines offered Cobalt itself.
/// </summary>
[TestFixture]
[Category("FastCheck")]
public class MineTemplateCobaltTests
{
    static readonly string[] MinesWithMineralChoice = { "dedicated-mine", "mantle-mine", "seabed-mine" };

    [Test]
    public void EveryMineralTypeDropdown_OffersCobalt()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);

        var withDropdown = store.ComponentTemplates.Values
            .Where(t => t.Properties != null && t.Properties.Any(p => p.Name == "Mineral Type"))
            .Select(t => t.UniqueID)
            .ToList();
        Assert.That(withDropdown, Is.EquivalentTo(MinesWithMineralChoice),
            "a new template with a Mineral Type dropdown: decide whether it should offer Cobalt and add it here");

        foreach (var id in MinesWithMineralChoice)
        {
            var type = store.ComponentTemplates[id].Properties.Single(p => p.Name == "Mineral Type");
            Assert.That(type.DataDict, Does.ContainKey("Cobalt"), id);
            Assert.That(type.DataDict["Cobalt"], Is.EqualTo("'cobalt'"), id);
        }
        Assert.That(store.Minerals.ContainsKey("cobalt"), Is.True);
    }
}
