using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using GameEngine.People;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// The warehouse shows what the colony produced last calendar month per item when the industry head is seated:
/// the engine counts finished items by month, the projector sends them only with the seat filled, and the client
/// shows "Produced last month: N" on the row (or a note when the seat is empty).
/// </summary>
[TestFixture]
public class WarehouseIndustryHintTests
{
    static readonly DateTime Jan10 = new(2050, 1, 10);

    static IndustryAbilityDB EmptyIndustry()
        => new(new Dictionary<string, IndustryAbilityDB.ProductionLine>());

    [Test]
    public void LastMonth_ReportsThePreviousCalendarMonth_NotTheCurrentPartialOne()
    {
        var db = EmptyIndustry();
        ProductionOutput.Record(db, Jan10, "steel", 100);
        ProductionOutput.Record(db, Jan10.AddDays(15), "steel", 20);
        ProductionOutput.Record(db, Jan10.AddDays(15), "engine", 1);

        Assert.That(ProductionOutput.LastMonth(db, Jan10.AddDays(20)), Is.Empty, "January is still running");

        var feb3 = new DateTime(2050, 2, 3);
        Assert.That(ProductionOutput.LastMonth(db, feb3),
            Is.EquivalentTo(new Dictionary<string, long> { ["steel"] = 120, ["engine"] = 1 }), "read before anything is made in February");

        ProductionOutput.Record(db, feb3, "steel", 7);
        Assert.That(ProductionOutput.LastMonth(db, feb3.AddDays(1)),
            Is.EquivalentTo(new Dictionary<string, long> { ["steel"] = 120, ["engine"] = 1 }), "February's partial output is not last month");

        Assert.That(ProductionOutput.LastMonth(db, new DateTime(2050, 3, 1)),
            Is.EquivalentTo(new Dictionary<string, long> { ["steel"] = 7 }), "March 1st rolls February over");
        Assert.That(ProductionOutput.LastMonth(db, new DateTime(2050, 4, 2)), Is.Empty, "nothing was made in March");
    }

    [Test]
    public void AMonthWithNothingMade_LeavesLastMonthEmpty_OnTheNextRecord()
    {
        var db = EmptyIndustry();
        ProductionOutput.Record(db, Jan10, "steel", 50);
        ProductionOutput.Record(db, new DateTime(2050, 3, 5), "steel", 5);

        Assert.That(db.OutputLastMonth, Is.Empty, "February made nothing; January is two months back");
        Assert.That(ProductionOutput.LastMonth(db, new DateTime(2050, 3, 6)), Is.Empty);
        Assert.That(db.OutputThisMonth["steel"], Is.EqualTo(5));
    }

    [Test]
    public void NothingRecorded_AndZeroUnits_ReportNothing()
    {
        var db = EmptyIndustry();
        Assert.That(ProductionOutput.LastMonth(db, Jan10), Is.Empty);
        Assert.That(ProductionOutput.LastMonth(null, Jan10), Is.Empty);
        ProductionOutput.Record(db, Jan10, "steel", 0);
        Assert.That(db.OutputMonth, Is.Null);
    }

    [Test]
    public void Clone_KeepsTheMonthlyOutput()
    {
        var db = EmptyIndustry();
        ProductionOutput.Record(db, Jan10, "steel", 3);
        var copy = (IndustryAbilityDB)db.Clone();
        ProductionOutput.Record(db, Jan10, "steel", 4);
        Assert.That(copy.OutputMonth, Is.EqualTo(new DateTime(2050, 1, 1)));
        Assert.That(copy.OutputThisMonth["steel"], Is.EqualTo(3), "the clone has its own counts");
    }

    [Test]
    public void TheIndustryPass_CountsFinishedComponents_AndRefinedBatches()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        var faction = FactionFactory.CreateBasicFaction(game, "Hint", "HN", 0);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionInfoDB.Data;
        data.Unlock("warehouse-facility");
        ComponentDesigner.StartResearched = true;
        ComponentDesign design;
        try
        {
            design = ComponentDesignFromJson.Create(faction, data, new ComponentDesignBlueprint
            {
                UniqueID = "hint-" + Guid.NewGuid().ToString("N"),
                Name = "Hint Warehouse",
                TemplateId = "warehouse-facility",
                Properties = new List<ComponentDesignBlueprint.Property>
                {
                    new() { Key = "Storage Volume", Value = new JValue(100.0) },
                },
            });
        }
        finally
        {
            ComponentDesigner.StartResearched = false;
        }
        design.ResourceCosts.Clear();

        var line = new IndustryAbilityDB.ProductionLine { Name = "Line", IndustryTypeRates = new() { [design.IndustryTypeID] = 100000 } };
        var industry = new IndustryAbilityDB(new Dictionary<string, IndustryAbilityDB.ProductionLine> { ["line"] = line });
        var colony = Entity.Create(faction.Id);
        faction.Manager!.AddEntity(colony, new List<BaseDataBlob>
        {
            new NameDB("Colony"),
            new CargoStorageDB("general-storage", 1e8),
            industry,
        });
        var job = new IndustryJob(design);
        job.InitialiseJob(2, false);
        line.Jobs.Add(job);
        for (int day = 0; day < 50 && line.Jobs.Contains(job); day++)
            IndustryTools.ConstructStuff(colony);

        Assert.That(line.Jobs, Does.Not.Contain(job), "the job finished");
        Assert.That(industry.OutputThisMonth[design.UniqueID], Is.EqualTo(2));
        Assert.That(ProductionOutput.LastMonth(industry, colony.StarSysDateTime.AddMonths(1))[design.UniqueID], Is.EqualTo(2));

        var refined = data.CargoGoods.GetAll().Values.Concat(data.LockedCargoGoods.GetAll().Values)
            .OfType<ProcessedMaterial>().First(m => !Sifting.IsSifting(m) && m.OutputAmount >= 1);
        Assert.That(ProductionOutput.UnitsPerCompletion(refined), Is.EqualTo((long)refined.OutputAmount), "a refined batch counts its output");
    }

    [Test]
    [NonParallelizable]
    public void TheWarehouseView_CarriesLastMonthsOutput_OnlyWithTheIndustryHeadSeated()
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var modStore = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var result = GameLifecycle.CreateGameCore(modStore, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(modStore), 12345678));
        Assert.That(result, Is.Not.Null);
        var (game, player) = (result!.Value.game, result.Value.faction);
        game.Settings.EnforceSingleThread = true;
        var earth = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .Single(c => c.FactionOwnerID == player.Id && ((c.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == "Earth");
        if (IndustrySeat.HasHead(earth))
            Assert.That(IndustrySeat.Unseat(earth, earth.StarSysDateTime), Is.Null);

        var projector = new GameProjector(game);
        var before = projector.ProjectEntity(earth, player.Id).GetView<CargoStorageView>()!;
        string cargoId = before.Stores.SelectMany(s => s.Items).First(i => !string.IsNullOrEmpty(i.CargoId)).CargoId;
        if (!earth.TryGetDataBlob<IndustryAbilityDB>(out var industry)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
        DateTime now = earth.StarSysDateTime;
        DateTime lastMonth = FactionSpending.MonthStart(now).AddMonths(-1).AddDays(5);
        // The record keeps one month back; reset it so this test owns both months.
        industry.OutputMonth = null;
        industry.OutputThisMonth = new Dictionary<string, long>();
        industry.OutputLastMonth = new Dictionary<string, long>();
        ProductionOutput.Record(industry, lastMonth, cargoId, 120);
        ProductionOutput.Record(industry, now, cargoId, 9);

        var empty = projector.ProjectEntity(earth, player.Id).GetView<CargoStorageView>()!;
        Assert.That(empty.IndustrySeatFilled, Is.False);
        Assert.That(empty.ProducedLastMonth, Is.Empty, "no industry head, no report");
        var emptyRow = WarehouseStockUi.Rows(empty).Single(r => r.CargoId == cargoId);
        Assert.That(WarehouseStockUi.ProducedLastMonthText(empty.IndustrySeatFilled, emptyRow.ProducedLastMonth), Is.Null);
        Assert.That(WarehouseStockUi.ProducedHint(empty.IndustrySeatFilled), Is.EqualTo(WarehouseStockUi.ProducedHiddenHint));

        var head = CommanderFactory.Create(earth.Manager!, player.Id, new CommanderDB("Ines", 1, CommanderTypes.Civilian));
        Assert.That(IndustrySeat.Seat(earth, head, now), Is.Null);
        var seated = projector.ProjectEntity(earth, player.Id).GetView<CargoStorageView>()!;
        Assert.That(seated.IndustrySeatFilled, Is.True);
        Assert.That(seated.ProducedLastMonth, Is.EquivalentTo(new Dictionary<string, long> { [cargoId] = 120 }), "this month's 9 is not reported");
        var row = WarehouseStockUi.Rows(seated).Single(r => r.CargoId == cargoId);
        Assert.That(row.ProducedLastMonth, Is.EqualTo(120));
        Assert.That(WarehouseStockUi.ProducedLastMonthText(seated.IndustrySeatFilled, row.ProducedLastMonth), Is.EqualTo("Produced last month: 120"));
        Assert.That(WarehouseStockUi.ProducedHint(seated.IndustrySeatFilled), Is.Null);
        Assert.That(WarehouseStockUi.Rows(seated).Where(r => r.CargoId != cargoId).All(r => r.ProducedLastMonth == 0), Is.True);
    }

    static CargoStorageView Storage(bool industry, Dictionary<string, long> produced)
        => new(0, 0, 0)
        {
            IndustrySeatFilled = industry,
            ProducedLastMonth = produced,
            Stores = new[]
            {
                new CargoTypeStoreView("general", "General", 0, 0)
                {
                    Items = new[]
                    {
                        new CargoItemView(1, "Steel", "material", "", 40, 0, 0, 0, 0, 0, 0, false) { CargoId = "steel" },
                        new CargoItemView(2, "Iron", "material", "", 10, 0, 0, 0, 0, 0, 0, false) { CargoId = "iron" },
                    },
                },
            },
        };

    [Test]
    public void Rows_CarryTheFigure_AndTheTextShowsOnlyWithTheHeadAndOutput()
    {
        var rows = WarehouseStockUi.Rows(Storage(true, new Dictionary<string, long> { ["steel"] = 1200 }));
        Assert.That(rows.Single(r => r.CargoId == "steel").ProducedLastMonth, Is.EqualTo(1200));
        Assert.That(rows.Single(r => r.CargoId == "iron").ProducedLastMonth, Is.EqualTo(0));

        Assert.That(WarehouseStockUi.ProducedLastMonthText(true, 1200), Is.EqualTo("Produced last month: 1,200"));
        Assert.That(WarehouseStockUi.ProducedLastMonthText(true, 1), Is.EqualTo("Produced last month: 1"));
        Assert.That(WarehouseStockUi.ProducedLastMonthText(true, 0), Is.Null, "nothing made: no text");
        Assert.That(WarehouseStockUi.ProducedLastMonthText(false, 1200), Is.Null, "no industry head: no text");
        Assert.That(WarehouseStockUi.ProducedHint(false), Is.EqualTo(WarehouseStockUi.ProducedHiddenHint));
        Assert.That(WarehouseStockUi.ProducedHint(true), Is.Null);
    }
}
