using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Engine;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests;

/// <summary>
/// Mod data coupling step 1 (docs/plans/mod-data-coupling.md): a full mod load fails loudly, naming the id, when it
/// lacks an id the engine names (<see cref="CoreIds.Required"/>) or when its data refers to an id it does not define
/// (cargo and industry types, tech unlocks, formula tech ids, colony starting items, NPC kit contents).
/// </summary>
[TestFixture]
[Category("FastCheck")]
public class ModDataReferencesTests
{
    static IEnumerable<string> ShippedScenarios()
    {
        var mods = GameSetup.FindMods("Data");
        return new ModLoader().DiscoverScenarios(GameSetup.ScenarioRoots(mods.Select(m => m.Path))).Values
            .Select(s => s.Namespace).OrderBy(n => n);
    }

    /// <summary>The store <see cref="GameSetup.NewFromScenario"/> builds: default mods, the scenario's required mods, the scenario.</summary>
    static ModDataStore ScenarioStore(string scenarioId)
    {
        var mods = GameSetup.FindMods("Data");
        var all = mods.Select(m => m.Path).ToList();
        var scenario = new ModLoader().DiscoverScenarios(GameSetup.ScenarioRoots(all)).Values.First(s => s.Namespace == scenarioId);
        var paths = mods.Where(m => m.Manifest.DefaultEnabled).Select(m => m.Path).ToList();
        foreach (var ns in scenario.RequiredMods ?? new List<string>())
        {
            var mod = mods.FirstOrDefault(m => m.Manifest.Namespace == ns);
            if (mod.Path != null && !paths.Contains(mod.Path))
                paths.Add(mod.Path);
        }
        return GameSetup.LoadModStore(paths, all, scenarioId);
    }

    static ModDataStore Basemod()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        return store;
    }

    [TestCaseSource(nameof(ShippedScenarios))]
    public void ShippedScenario_DefinesEveryCoreId_AndEveryReference(string scenarioId)
    {
        var store = ScenarioStore(scenarioId);

        Assert.That(ModDataReferences.FindMissingCoreIds(store).Select(e => e.ToString()), Is.Empty);
        Assert.That(ModDataReferences.FindMissing(store).Select(e => e.ToString()), Is.Empty);
    }

    [Test]
    public void Basemod_DefinesEveryCoreId_AndEveryReference()
    {
        var store = Basemod();

        Assert.That(ModDataReferences.FindMissingCoreIds(store).Select(e => e.ToString()), Is.Empty);
        Assert.That(ModDataReferences.FindMissing(store).Select(e => e.ToString()), Is.Empty);
    }

    [Test]
    public void AModWithoutFoodOrTheShipyardIndustry_NamesBothMissingCoreIds()
    {
        var store = Basemod();
        store.ProcessedMaterials.Remove(CoreIds.Food);
        store.IndustryTypes.Remove(CoreIds.ShipAssembly);

        var errors = ModDataReferences.FindMissingCoreIds(store);

        Assert.That(errors.Select(e => (e.ObjectType, e.ObjectId, e.MissingId)), Is.EquivalentTo(new[]
        {
            (nameof(CoreIdKind.CargoGood), nameof(CoreIds.Food), CoreIds.Food),
            (nameof(CoreIdKind.IndustryType), nameof(CoreIds.ShipAssembly), CoreIds.ShipAssembly),
        }));
    }

    [Test]
    public void NewGame_FromAStoreWithoutACoreId_ThrowsModLoadException()
    {
        var store = ScenarioStore("Pulsar4x.Scenario.WarpTechStart");
        var options = GameSetup.OptionsFromDefaultStart(store, 1);
        store.Techs.Remove(CoreIds.GridDistributionTech);

        var thrown = Assert.Throws<ModLoadException>(() => GameSetup.Create(store, options));

        Assert.That(thrown!.Errors.Select(e => e.MissingId), Has.Member(CoreIds.GridDistributionTech));
    }

    [Test]
    public void FindMissing_NamesUnknownTypesUnlocksStartingItemsKitsAndFormulaTechs()
    {
        var store = Basemod();
        store.Minerals["iron"].CargoTypeID = "no-such-cargo-type";
        var template = store.ComponentTemplates["conventional-engine"];
        template.IndustryTypeID = "no-such-industry";
        template.Formulas["Mass"] = "TechData('tech-no-such-tech') * 2";
        store.Techs.Values.First().Unlocks[1] = new List<string> { "no-such-unlock" };
        store.Colonies["fixture-colony"] = new ColonyBlueprint
        {
            UniqueID = "fixture-colony",
            StartingItems = new List<string> { "no-such-item" },
            StartingResearchable = new List<string> { "no-such-tech" },
        };
        store.NpcCompanyKits["fixture-kit"] = new NpcCompanyKitBlueprint
        {
            UniqueID = "fixture-kit",
            Installations = new List<ColonyBlueprint.StartingItemBlueprint> { new() { Id = "no-such-design", Amount = 1 } },
        };

        var missing = ModDataReferences.FindMissing(store).Select(e => (e.Field, e.MissingId)).ToList();

        Assert.That(missing, Is.EquivalentTo(new[]
        {
            (nameof(MineralBlueprint.CargoTypeID), "no-such-cargo-type"),
            (nameof(ComponentTemplateBlueprint.IndustryTypeID), "no-such-industry"),
            (nameof(ComponentTemplateBlueprint.Formulas), "tech-no-such-tech"),
            (nameof(TechBlueprint.Unlocks), "no-such-unlock"),
            (nameof(ColonyBlueprint.StartingItems), "no-such-item"),
            (nameof(ColonyBlueprint.StartingResearchable), "no-such-tech"),
            (nameof(NpcCompanyKitBlueprint.Installations), "no-such-design"),
        }));
    }

    /// <summary>
    /// A template cost or a recipe input that is no loaded good, like the Aurora gallicite, duranium and mercassium
    /// ordnance.json named until 12 Dec 2026: the designer used to drop the cost with only a trace warning.
    /// </summary>
    [Test]
    public void FindMissing_NamesATemplateCostOrRecipeInputThatIsNoGood()
    {
        var store = Basemod();
        store.ComponentTemplates["conventional-engine"].ResourceCost["gallicite"] = "[Mass] * 8";
        store.ProcessedMaterials["plastic"].ResourceCosts["duranium"] = 10;

        var missing = ModDataReferences.FindMissing(store).Select(e => (e.ObjectId, e.Field, e.MissingId)).ToList();

        Assert.That(missing, Is.EquivalentTo(new[]
        {
            ("conventional-engine", nameof(ComponentTemplateBlueprint.ResourceCost), "gallicite"),
            ("plastic", nameof(ProcessedMaterialBlueprint.ResourceCosts), "duranium"),
        }));
    }
}
