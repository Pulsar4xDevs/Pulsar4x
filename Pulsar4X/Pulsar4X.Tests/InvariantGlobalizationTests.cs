using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests;

/// <summary>
/// Linux releases set InvariantGlobalization=true so the game starts on machines without libicu.
/// Named cultures such as en-GB throw in that mode. Run these tests with
/// DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1 to match a published Linux zip.
/// </summary>
[TestFixture]
public class InvariantGlobalizationTests
{
    [Test]
    public void DefaultOfficeDesign_Creates_WhenOnlyInvariantCultureExists()
    {
        var design = LoadDefaultOfficeDesign();
        Assert.That(design, Is.Not.Null);
        Assert.That(design.GetAttribute<ConstructionAtb>(), Is.Not.Null);
    }

    [Test]
    public void SetValueFromInput_ParsesInvariantDecimal_WhenOnlyInvariantCultureExists()
    {
        var designer = StartOfficeDesigner();
        var property = designer.ComponentDesignProperties.Values.FirstOrDefault(p => p.GuiHint == GuiHint.GuiSelectionMaxMin)
                       ?? designer.ComponentDesignProperties.Values.First();
        // SetValueFromInput formats the number into formula text; InvariantCulture keeps a '.' decimal
        // so the expression parser reads 1.25, not a locale-specific 1,25.
        Assert.DoesNotThrow(() => property.SetValueFromInput(1.25, clampToTrack: false));
        Assert.That(property.Value, Is.EqualTo(1.25).Within(1e-9));
    }

    [Test]
    public void QuickstartCreateGameCore_DoesNotThrow_WhenOnlyInvariantCultureExists()
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), "Pulsar4x.Scenario.EarlyTech");
        var catalog = GameLifecycle.BuildCatalog(store);
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, catalog, 12345678));
        Assert.That(created, Is.Not.Null, "Quickstart CreateGameCore returned null");
        Assert.That(created!.Value.game, Is.Not.Null);
        Assert.That(created.Value.faction, Is.Not.Null);
    }

    [Test]
    public void SetClock_FallsBackToInvariant_WhenTheNamedCultureIsMissing()
    {
        Assert.DoesNotThrow(() => Pulsar4X.Client.Helpers.SetClock("en-GB"));
    }

    static ComponentDesign LoadDefaultOfficeDesign()
    {
        var (game, faction, info) = StartFaction();
        ComponentDesigner.StartResearched = true;
        try
        {
            return ComponentDesignFromJson.Create(
                faction,
                info.Data,
                game.StartingGameData.ComponentDesigns["default-design-local-construction"]);
        }
        finally
        {
            ComponentDesigner.StartResearched = false;
        }
    }

    static ComponentDesigner StartOfficeDesigner()
    {
        var (_, faction, info) = StartFaction();
        ComponentDesigner.StartResearched = true;
        try
        {
            if (!faction.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
            return new ComponentDesigner(
                info.Data.ComponentTemplates["local-construction"],
                info.Data,
                factionTechDB);
        }
        finally
        {
            ComponentDesigner.StartResearched = false;
        }
    }

    static (Game game, Entity faction, FactionInfoDB info) StartFaction()
    {
        var modLoader = new ModLoader();
        var store = new ModDataStore();
        modLoader.LoadModManifest("Data/basemod/modInfo.json", store);
        modLoader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);

        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        var faction = FactionFactory.CreateBasicFaction(game, "Office", "OFF", 0);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        foreach (var id in new[] { "local-construction", "iron", "aluminium", "titanium", "copper", "plastic", "stainless-steel" })
            info.Data.Unlock(id);
        return (game, faction, info);
    }
}
