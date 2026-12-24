using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// A small Prefab Warehouse (Storage Volume under about 400 m3) had every resource cost cut to 0, so its job
/// crashed industry with "resources can't cost 0"; under about 170 m3 it also showed 0 mass.
/// </summary>
[TestFixture]
public class ZeroCostResourceTests
{
    static (Entity Faction, FactionDataStore Data) Faction()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        var faction = FactionFactory.CreateBasicFaction(game, "ZeroCost", "ZC", 0);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionInfoDB.Data;
        foreach (var good in data.LockedCargoGoods.GetAll().Values.Select(cargo => cargo.UniqueID).ToList())
            data.Unlock(good);
        return (faction, data);
    }

    static ComponentDesign Design(Entity faction, FactionDataStore data, string templateId, params (string Key, double Value)[] props)
    {
        data.Unlock(templateId);
        var blueprint = new ComponentDesignBlueprint
        {
            UniqueID = "zero-cost-" + Guid.NewGuid().ToString("N"),
            Name = templateId,
            TemplateId = templateId,
            Properties = props.Select(prop => new ComponentDesignBlueprint.Property
            {
                Key = prop.Key,
                Value = new JValue(prop.Value),
            }).ToList(),
        };
        ComponentDesigner.StartResearched = true;
        try
        {
            return ComponentDesignFromJson.Create(faction, data, blueprint);
        }
        finally
        {
            ComponentDesigner.StartResearched = false;
        }
    }

    static (Entity Colony, IndustryAbilityDB.ProductionLine Line) ColonyWithLine(Entity faction, string industryType)
    {
        var line = new IndustryAbilityDB.ProductionLine { Name = "Line", IndustryTypeRates = new() { [industryType] = 100000 } };
        var lines = new Dictionary<string, IndustryAbilityDB.ProductionLine> { ["line"] = line };
        var colony = Entity.Create(faction.Id);
        faction.Manager!.AddEntity(colony, new List<BaseDataBlob>
        {
            new NameDB("Colony"),
            new CargoStorageDB("general-storage", 1e8),
            new IndustryAbilityDB(lines),
        });
        return (colony, line);
    }

    static void RunUntilDone(Entity colony, IndustryAbilityDB.ProductionLine line, IndustryJob job)
    {
        for (int day = 0; day < 50 && line.Jobs.Contains(job); day++)
            Assert.That(() => IndustryTools.ConstructStuff(colony), Throws.Nothing);
    }

    [TestCase(10)]
    [TestCase(100)]
    [TestCase(200)]
    [TestCase(300)]
    [TestCase(400)]
    public void SmallPrefabWarehouse_HasMassAndAResourceCost(double volume)
    {
        var (faction, data) = Faction();
        var design = Design(faction, data, "warehouse-facility", ("Storage Volume", volume));
        Assert.That(design.MassPerUnit, Is.GreaterThanOrEqualTo(1), "a small Prefab Warehouse still has mass");
        Assert.That(design.ResourceCosts.Values.Sum(), Is.GreaterThan(0), "a small Prefab Warehouse costs some resources");
        Assert.That(design.ResourceCosts.Values.All(v => v > 0), Is.True);
    }

    [Test]
    public void StockPrefabWarehouse_KeepsItsCosts()
    {
        var (faction, data) = Faction();
        var design = Design(faction, data, "warehouse-facility", ("Storage Volume", 500));
        // 200 kg of frame and 2 kg of racking per m3 (PrefabMinimumsTests); it was 3 kg and 1 aluminium.
        Assert.That(design.MassPerUnit, Is.EqualTo(1200));
        Assert.That(design.ResourceCosts, Is.EquivalentTo(new Dictionary<string, long>
        {
            ["light-structure"] = 900, ["electric-motor"] = 120, ["power-harness"] = 60, ["control-unit"] = 120,
        }));
    }

    [Test]
    public void IndustryJob_WithNoResourceCost_BuildsInsteadOfCrashing()
    {
        var (faction, data) = Faction();
        var design = Design(faction, data, "warehouse-facility", ("Storage Volume", 100));
        // An older design saved with every cost cut to 0.
        design.ResourceCosts.Clear();
        var (colony, line) = ColonyWithLine(faction, design.IndustryTypeID);

        var job = new IndustryJob(design);
        job.InitialiseJob(1, false);
        line.Jobs.Add(job);
        RunUntilDone(colony, line, job);

        Assert.That(line.Jobs, Does.Not.Contain(job), "the zero-cost job finished");
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB.GetUnitsStoredByDesign(design, false), Is.EqualTo(1));
    }

    [Test]
    public void SmallPrefabWarehouse_JobBuilds()
    {
        var (faction, data) = Faction();
        var design = Design(faction, data, "warehouse-facility", ("Storage Volume", 100));
        var (colony, line) = ColonyWithLine(faction, design.IndustryTypeID);
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var store)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        foreach (var (id, units) in design.ResourceCosts)
            store.AddCargoByUnit(data.CargoGoods.GetAny(id)!, units);

        var job = new IndustryJob(design);
        job.InitialiseJob(1, false);
        line.Jobs.Add(job);
        RunUntilDone(colony, line, job);
        Assert.That(line.Jobs, Does.Not.Contain(job), "the small warehouse job finished");
        Assert.That(store.GetUnitsStoredByDesign(design, false), Is.EqualTo(1));
    }
}
