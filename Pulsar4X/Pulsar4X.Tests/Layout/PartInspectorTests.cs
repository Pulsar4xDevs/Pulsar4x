using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Interfaces;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests.Layout;

/// <summary>ADA-339: the ship designer's Inspect tab lists every stat of a part.</summary>
[TestFixture]
[NonParallelizable]
public class PartInspectorTests
{
    Game _game = null!;
    FactionInfoDB _info = null!;

    [OneTimeSetUp]
    public void QuickstartGame()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345));
        Assert.That(created, Is.Not.Null);
        _game = created!.Value.game;
        Assert.That(created.Value.faction.TryGetDataBlob<FactionInfoDB>(out var info), Is.True);
        _info = info!;
    }

    [Test]
    public void EveryShipPart_ListsItsSizeCostAndEachAttribute()
    {
        var parts = _info.ComponentDesigns.Values.Where(d => d.ComponentMountType.HasFlag(ComponentMountType.ShipComponent)).ToList();
        Assert.That(parts, Is.Not.Empty);
        foreach (var part in parts)
        {
            var rows = PartInspector.Rows(part, _info);
            string Value(string label) => rows.Single(r => r.Section == PartInspector.General && r.Label == label).Value;

            Assert.That(Value("Type"), Is.EqualTo(part.ComponentType), part.Name);
            Assert.That(Value("Mass"), Is.EqualTo(Stringify.Mass(part.MassPerUnit)), part.Name);
            Assert.That(Value("Volume"), Is.EqualTo(Stringify.Volume(part.VolumePerUnit)), part.Name);
            Assert.That(rows.Any(r => r.Section == PartInspector.Cost && r.Label == "Build points"), Is.True, part.Name);
            Assert.That(rows.Count(r => r.Section == PartInspector.Attributes),
                Is.EqualTo(part.AttributesByType.Values.Count(a => a != null)), part.Name + ": one row per attribute");
            Assert.That(rows.Count(r => r.Section == PartInspector.Cost) - 1 - (part.CreditCost != 0 ? 1 : 0),
                Is.EqualTo(part.ResourceCosts.Count), part.Name + ": one row per resource");
            Assert.That(rows.Count(r => r.Section == PartInspector.Parameters), Is.EqualTo(part.TemplatePropertyValues.Count), part.Name);
        }
    }

    [Test]
    public void TheRows_KeepTheirSectionsTogether_InOrder()
    {
        var part = _info.ComponentDesigns.Values.First(d => d.ComponentMountType.HasFlag(ComponentMountType.ShipComponent) && d.AttributesByType.Count > 0);
        var sections = PartInspector.Rows(part, _info).Select(r => r.Section).ToList();
        var order = new[] { PartInspector.General, PartInspector.Cost, PartInspector.Parameters, PartInspector.Attributes, PartInspector.Description };
        var seen = sections.Distinct().ToList();
        Assert.That(seen, Is.EqualTo(order.Where(seen.Contains).ToList()), "each section once, in display order");
        for (int i = 1; i < sections.Count; i++)
            Assert.That(order.ToList().IndexOf(sections[i]), Is.GreaterThanOrEqualTo(order.ToList().IndexOf(sections[i - 1])));
    }
}
