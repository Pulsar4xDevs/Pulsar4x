using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests;

/// <summary>
/// Mod data coupling step 7 (docs/plans/mod-data-coupling.md): a template property's <c>"Better"</c> field sets which
/// way the designer colours its upgrade delta. A property without it falls back to the name table.
/// </summary>
[TestFixture]
public class ComponentUpgradeBetterTests
{
    static ModDataStore Basemod()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        return store;
    }

    static ComponentDesigner Designer(ModDataStore store, string templateId)
    {
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        var faction = FactionFactory.CreateBasicFaction(game, "Better", "BT", 0);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionInfoDB.Data;
        foreach (var id in store.ProcessedMaterials.Keys)
            data.Unlock(id);
        data.Unlock(templateId);
        if (!faction.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
        return new ComponentDesigner(data.ComponentTemplates[templateId], data, factionTechDB);
    }

    [Test]
    public void BetterInTheTemplate_WinsOverTheNameTable_AndUnsetFallsBackToIt()
    {
        var store = Basemod();
        var properties = store.ComponentTemplates["conventional-engine"].Properties;
        properties.Single(p => p.Name == "Thrust").Better = BetterWhen.Lower;
        properties.Single(p => p.Name == "Exhaust Velocity").Better = BetterWhen.Unset;
        var designer = Designer(store, "conventional-engine");

        Assert.That(ComponentUpgradeHelper.ClassifyStat(designer, "Thrust"), Is.EqualTo(StatDirection.LowerIsBetter), "the data says Lower");
        Assert.That(ComponentUpgradeHelper.ClassifyStat(designer, "Exhaust Velocity"), Is.EqualTo(StatDirection.HigherIsBetter), "unset: the name table");
        Assert.That(ComponentUpgradeHelper.ClassifyStat(designer, "Fuel Consumption"), Is.EqualTo(StatDirection.LowerIsBetter), "basemod says Lower");
        Assert.That(ComponentUpgradeHelper.ClassifyStat(designer, "Mass"), Is.EqualTo(StatDirection.LowerIsBetter), "a fixed stat");
    }

    [Test]
    public void EveryBasemodDisplayStatTheTableKnows_DeclaresTheSameBetter()
    {
        var store = Basemod();
        var mismatches = new List<string>();
        foreach (var template in store.ComponentTemplates.Values)
        {
            foreach (var property in template.Properties ?? new())
            {
                if (property.GuiHint != GuiHint.GuiTextDisplay)
                    continue;
                var byName = ComponentUpgradeHelper.ClassifyStat(property.Name);
                // A stat the name table does not know may declare its direction in the template alone: that is what
                // the data field is for.
                if (byName == StatDirection.Neutral)
                    continue;
                var expected = byName == StatDirection.LowerIsBetter ? BetterWhen.Lower : BetterWhen.Higher;
                if (property.Better != expected)
                    mismatches.Add($"{template.UniqueID} {property.Name}: declares {property.Better}, the table says {expected}");
            }
        }
        Assert.That(mismatches, Is.Empty, string.Join(System.Environment.NewLine, mismatches));
    }
}
