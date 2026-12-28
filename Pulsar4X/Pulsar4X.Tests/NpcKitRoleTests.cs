using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using static Pulsar4X.Factions.FactionSpawner;

namespace Pulsar4X.Tests;

/// <summary>
/// Mod data coupling step 4 (docs/plans/mod-data-coupling.md): an NPC company kit's installations get their role
/// (mine, refinery, factory, farm, office) from their design's template, not from words in their ids, and a kit's
/// Category must be one the engine knows.
/// </summary>
[TestFixture]
[NonParallelizable]
public class NpcKitRoleTests
{
    const string WarpTechStart = "Pulsar4x.Scenario.WarpTechStart";

    Game _game = null!;
    Entity _amc = null!;

    /// <summary>Set by a test that changes the game: the next test then gets a new one. The others share it.</summary>
    bool _changed = true;

    [SetUp]
    public void SetUp()
    {
        if (!_changed)
            return;
        _changed = false;
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), WarpTechStart);
        var result = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345678));
        Assert.That(result, Is.Not.Null);
        _game = result!.Value.game;
        _game.Settings.EnforceSingleThread = true;
        _amc = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .Single(c => (c.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == "Americas Compact");
    }

    [TestCase("default-design-iron-mine", KitInstallationRole.Mine)]
    [TestCase("default-design-refinery-site", KitInstallationRole.Refinery)]
    [TestCase("default-design-factory-site", KitInstallationRole.Factory)]
    [TestCase("default-design-farm-site", KitInstallationRole.Farm)]
    [TestCase("default-design-farm-small", KitInstallationRole.Farm)]
    [TestCase("default-design-city-hall", KitInstallationRole.ColonyOffice)]
    [TestCase("default-design-city-hall-company", KitInstallationRole.ColonyOffice)]
    [TestCase("default-design-colony-admin-prefab",KitInstallationRole.ColonyOffice)]
    [TestCase("default-design-fuel-farm-5000k", KitInstallationRole.None)]
    [TestCase("default-design-warehouse", KitInstallationRole.None)]
    [TestCase("no-such-design", KitInstallationRole.None)]
    public void KitInstallationRole_ComesFromTheDesignsTemplate(string designId, KitInstallationRole expected)
    {
        Assert.That(RoleOf(_game, designId), Is.EqualTo(expected));
    }

    [Test]
    public void ARenamedDesign_KeepsItsRole()
    {
        _changed = true;
        var data = _game.StartingGameData;
        var farm = data.ComponentDesigns["default-design-farm-site"];
        data.ComponentDesigns["hydroponics-bay"] = new ComponentDesignBlueprint { UniqueID = "hydroponics-bay", TemplateId = farm.TemplateId };
        var mine = data.ComponentDesigns["default-design-iron-mine"];
        data.ComponentDesigns["ore-digger"] = new ComponentDesignBlueprint { UniqueID = "ore-digger", TemplateId = mine.TemplateId };

        Assert.That(RoleOf(_game, "hydroponics-bay"), Is.EqualTo(KitInstallationRole.Farm), "no 'farm' in the id");
        Assert.That(RoleOf(_game, "ore-digger"), Is.EqualTo(KitInstallationRole.Mine), "no 'mine' in the id");
    }

    [Test]
    public void FarmKitEstimate_CountsTheSponsorsFarms_AndNotTheFuelFarm()
    {
        var kit = _game.StartingGameData.NpcCompanyKits["npc-kit-farm"];
        if (!_amc.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        if (!_amc.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        var body = colonyInfoDB.PlanetEntity;
        Assert.That(kit.Installations.Select(i => i.Id), Does.Contain("default-design-fuel-farm-5000k"), "the kit has a fuel farm");

        double withFuelFarm = EstimateKitOutputPerDay(_game, info, body, CoreIds.Food, kit);
        var noFuelFarm = new NpcCompanyKitBlueprint
        {
            UniqueID = kit.UniqueID,
            Category = kit.Category,
            Goods = kit.Goods,
            Cargo = kit.Cargo,
            Installations = kit.Installations.Where(i => i.Id != "default-design-fuel-farm-5000k").ToList(),
        };
        double without = EstimateKitOutputPerDay(_game, info, body, CoreIds.Food, noFuelFarm);

        Assert.That(withFuelFarm, Is.GreaterThan(0));
        Assert.That(withFuelFarm, Is.EqualTo(without), "a fuel farm grows no food");
    }

    [Test]
    public void AKitWithAnUnknownCategory_IsNamedAtLoad()
    {
        _changed = true;
        var data = _game.StartingGameData;
        data.NpcCompanyKits["npc-kit-farm"].Category = "fishing";

        var errors = ModDataReferences.FindMissing(data);

        Assert.That(errors.Select(e => (e.ObjectId, e.Field, e.MissingId)),
            Does.Contain(("npc-kit-farm", nameof(NpcCompanyKitBlueprint.Category), "fishing")));
    }
}
