using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests;

/// <summary>
/// Mod data coupling step 2 (docs/plans/mod-data-coupling.md): a mod that renames or omits the default system
/// generation settings, the default armour, or a template's Description no longer throws KeyNotFoundException.
/// </summary>
[TestFixture]
[Category("FastCheck")]
public class ModDataFallbackTests
{
    static ModDataStore Basemod()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        return store;
    }

    [Test]
    public void PreferredOrFirst_TakesThePreferredId_ElseTheLowestId_ElseNull()
    {
        var a = new ArmorBlueprint { UniqueID = "a-armor" };
        var b = new ArmorBlueprint { UniqueID = "b-armor" };
        var both = new Dictionary<string, ArmorBlueprint> { ["b-armor"] = b, ["a-armor"] = a };

        Assert.That(ModDataReferences.PreferredOrFirst(both, "b-armor"), Is.SameAs(b));
        Assert.That(ModDataReferences.PreferredOrFirst(both, "plastic-armor"), Is.SameAs(a));
        Assert.That(ModDataReferences.PreferredOrFirst(new Dictionary<string, ArmorBlueprint>(), "plastic-armor"), Is.Null);
    }

    [Test]
    public void NewGame_WithTheSystemGenSettingsRenamed_UsesTheOnlyEntry()
    {
        var store = Basemod();
        Assert.That(store.SystemGenSettings, Has.Count.EqualTo(1), "basemod ships one settings entry");
        var settings = store.SystemGenSettings["default-system-gen-settings"];
        store.SystemGenSettings.Clear();
        store.SystemGenSettings["modded-settings"] = settings;

        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);

        Assert.That(game.SystemGenSettings, Is.SameAs(settings));
    }

    [Test]
    public void ComponentDesigner_TemplateWithoutDescription_HasAnEmptyDescription()
    {
        var store = Basemod();
        Assert.That(store.ComponentTemplates["conventional-engine"].Formulas.Remove("Description"), Is.True);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        var faction = FactionFactory.CreateBasicFaction(game, "No Description", "ND", 0);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionInfoDB.Data;
        foreach (var id in store.ProcessedMaterials.Keys)
            data.Unlock(id);
        data.Unlock("conventional-engine");

        if (!faction.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
        var designer = new ComponentDesigner(data.ComponentTemplates["conventional-engine"], data, factionTechDB);

        Assert.That(designer.Description, Is.Empty);
    }
}
