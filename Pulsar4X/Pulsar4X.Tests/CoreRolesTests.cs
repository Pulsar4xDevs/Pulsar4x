using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Modding;
using Pulsar4X.Names;

namespace Pulsar4X.Tests;

/// <summary>
/// Mod data coupling step 5 (docs/plans/mod-data-coupling.md): the engine finds the food, water, goods and industry
/// types by the role a data entry is tagged with, so a mod can rename them; with no tag the entry of the role's own id
/// plays it, as in saves made before roles.
/// </summary>
[TestFixture]
public class CoreRolesTests
{
    static ModDataStore Basemod()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        return store;
    }

    static IEnumerable<(CoreIdKind Kind, string Name, string Role)> RoleIds()
        => CoreIds.Required.Where(r => CoreRoles.Kinds.Contains(r.Kind));

    [Test]
    public void Basemod_TagsEveryRoleOnTheEntryOfThatId()
    {
        var store = Basemod();

        foreach (var (kind, name, role) in RoleIds())
            Assert.That(CoreRoles.Id(store, kind, role), Is.EqualTo(role), name);
        Assert.That(store.ProcessedMaterials[CoreIds.Food].Roles, Is.EqualTo(new[] { CoreIds.Food }));
        Assert.That(store.IndustryTypes[CoreIds.ShipAssembly].Roles, Is.EqualTo(new[] { CoreIds.ShipAssembly }));
        Assert.That(CoreRoles.FindDuplicates(store), Is.Empty);
    }

    [Test]
    public void UntaggedData_PlaysEachRoleByItsOwnId()
    {
        var store = Basemod();
        foreach (var good in store.ProcessedMaterials.Values)
            good.Roles = null;
        foreach (var type in store.IndustryTypes.Values)
            type.Roles = null;

        Assert.That(CoreRoles.Id(store, CoreIdKind.CargoGood, CoreIds.Food), Is.EqualTo(CoreIds.Food));
        Assert.That(CoreRoles.Id(store, CoreIdKind.IndustryType, CoreIds.Agriculture), Is.EqualTo(CoreIds.Agriculture));
        Assert.That(CoreRoles.Id(store, CoreIdKind.CargoGood, "plastic"), Is.EqualTo("plastic"), "an id that is no role comes back as it is");
        Assert.That(CoreRoles.Id((ModDataStore?)null, CoreIdKind.CargoGood, CoreIds.Food), Is.EqualTo(CoreIds.Food), "no data");
    }

    [Test]
    public void ARenamedFoodTaggedFood_PlaysTheRole_AndPassesTheLoadCheck()
    {
        var store = Basemod();
        var food = store.ProcessedMaterials[CoreIds.Food];
        store.ProcessedMaterials.Remove(CoreIds.Food);
        food.UniqueID = "rations";
        store.ProcessedMaterials["rations"] = food;

        Assert.That(CoreRoles.Id(store, CoreIdKind.CargoGood, CoreIds.Food), Is.EqualTo("rations"));
        Assert.That(ModDataReferences.FindMissingCoreIds(store).Select(e => e.ObjectId), Does.Not.Contain(nameof(CoreIds.Food)));

        food.Roles = null;
        Assert.That(ModDataReferences.FindMissingCoreIds(store).Select(e => e.ObjectId), Does.Contain(nameof(CoreIds.Food)),
            "untagged, nothing plays food");
    }

    [Test]
    public void TwoEntriesClaimingOneRole_AreNamedAtLoad()
    {
        var store = Basemod();
        store.ProcessedMaterials["plastic"].Roles = new List<string> { CoreIds.Food };

        var errors = ModDataReferences.FindMissing(store);

        Assert.That(errors.Select(e => (e.ObjectType, e.ObjectId, e.MissingId)),
            Does.Contain((nameof(CoreIdKind.CargoGood), "plastic", CoreIds.Food)));
        Assert.That(CoreRoles.Id(store, CoreIdKind.CargoGood, CoreIds.Food), Is.EqualTo(CoreIds.Food), "the lowest id keeps it");
    }

    [Test]
    [NonParallelizable]
    public void ColonyNeeds_ReadTheGoodTaggedFood()
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        const string scenario = "Pulsar4x.Scenario.WarpTechStart";
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), scenario);
        var result = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345678));
        Assert.That(result, Is.Not.Null);
        var game = result!.Value.game;
        var colony = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .Single(c => (c.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == "Americas Compact");
        long food = ColonyNeeds.Stock(colony, CoreIds.Food);
        long plastic = ColonyNeeds.Stock(colony, "plastic");
        Assert.That(food, Is.Not.EqualTo(plastic), "the two stocks differ, so the test can tell them apart");

        game.StartingGameData.ProcessedMaterials[CoreIds.Food].Roles = null;
        game.StartingGameData.ProcessedMaterials["plastic"].Roles = new List<string> { CoreIds.Food };

        Assert.That(ColonyNeeds.Good(colony, ColonyNeeds.FoodId), Is.EqualTo("plastic"));
        Assert.That(ColonyNeeds.Stock(colony, ColonyNeeds.FoodId), Is.EqualTo(plastic), "the colony's food is now the tagged good");
    }
}
