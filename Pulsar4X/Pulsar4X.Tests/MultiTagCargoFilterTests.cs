using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Colonies;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Multi-tag cargo filter: a cargo row matches its own categories (item kind, store type) and, for the five colony population
/// needs (food, water, consumer goods, medical supplies, luxury goods), also "Colony Needs" (<see cref="WarehouseStockFilter.ColonyNeeds"/>)
/// in the cargo pickers (<see cref="MoveGoodsCargoUi"/>) and the warehouse tab (<see cref="WarehouseStockFilter"/>).
/// </summary>
[TestFixture]
public class MultiTagCargoFilterTests
{
    const string Needs = WarehouseStockFilter.ColonyNeeds;

    static CargoItemView Item(int id, string cargoId, string name, string kind, long units, bool need = false)
        => new(id, name, kind, "", units, 0, units, 1, units * 0.001, 0.001, 0, false) { CargoId = cargoId, IsColonyNeed = need };

    static CargoStorageView Warehouse()
        => new(0, 0, 0)
        {
            Stores = new[]
            {
                new CargoTypeStoreView(CoreIds.GeneralStorage, "General", 1000, 500)
                {
                    Items = new[]
                    {
                        Item(1, CoreIds.Food, "Food", "Processed Material", 100, need: true),
                        Item(2, CoreIds.Water, "Water", "Mineral", 100, need: true),
                        Item(3, CoreIds.ConsumerGoods, "Consumer Goods", "Processed Material", 10, need: true),
                        Item(4, CoreIds.MedicalSupplies, "Medical Supplies", "Processed Material", 0, need: true),
                        Item(5, CoreIds.LuxuryGoods, "Luxury Goods", "Processed Material", 5, need: true),
                        Item(6, CoreIds.Iron, "Iron", "Mineral", 500),
                        Item(7, CoreIds.Spice, "Spice", "Mineral", 3),
                    },
                },
                new CargoTypeStoreView(CoreIds.FuelStorage, "Fuel", 200, 200)
                {
                    Items = new[] { Item(8, CoreIds.Rp1, "RP-1", "Processed Material", 50) },
                },
            },
        };

    static List<CargoPickRow> Rows() => MoveGoodsCargoUi.Rows(Warehouse());

    static List<string> Names(IEnumerable<CargoPickRow> rows) => rows.Select(r => r.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();

    static readonly string[] AllNeeds = { "Consumer Goods", "Food", "Luxury Goods", "Medical Supplies", "Water" };

    [Test]
    public void RowOf_CarriesTheCargoId_AndTheNeedFlag()
    {
        var food = Rows().Single(r => r.Name == "Food");
        Assert.That(food.CargoId, Is.EqualTo(CoreIds.Food));
        Assert.That(food.IsColonyNeed, Is.True);
        Assert.That(Rows().Single(r => r.Name == "Iron").IsColonyNeed, Is.False);
    }

    [Test]
    public void ANeedGood_MatchesItsOwnCategories_AndColonyNeeds()
    {
        var food = Rows().Single(r => r.Name == "Food");
        Assert.That(MoveGoodsCargoUi.CategoryMatches(food, "General"), Is.True);
        Assert.That(MoveGoodsCargoUi.CategoryMatches(food, "Processed Material"), Is.True);
        Assert.That(MoveGoodsCargoUi.CategoryMatches(food, Needs), Is.True);
        Assert.That(MoveGoodsCargoUi.CategoryMatches(food, "colony needs"), Is.True);
        Assert.That(MoveGoodsCargoUi.CategoryMatches(food, "Fuel"), Is.False);
    }

    [Test]
    public void ColonyNeeds_ShowsExactlyTheFive_AndNotMineralsFuelOrSpice()
    {
        var filter = new CargoPickFilter { Category = Needs, InStockOnly = false };
        Assert.That(Names(MoveGoodsCargoUi.Visible(Rows(), filter, null)), Is.EqualTo(AllNeeds));

        filter.Category = "General";
        Assert.That(Names(MoveGoodsCargoUi.Visible(Rows(), filter, null)), Is.SupersetOf(AllNeeds).And.Contains("Iron"),
            "the need goods still show under their store type");
    }

    [Test]
    public void AllOrBlank_StillShowsEverything()
    {
        var filter = new CargoPickFilter { Category = MoveGoodsCargoUi.AllCategories, InStockOnly = false };
        Assert.That(MoveGoodsCargoUi.Visible(Rows(), filter, null), Has.Count.EqualTo(8));
        filter.Category = "";
        Assert.That(MoveGoodsCargoUi.Visible(Rows(), filter, null), Has.Count.EqualTo(8));
    }

    [Test]
    public void Categories_ListColonyNeeds_OnlyWhenANeedGoodIsPresent()
    {
        var categories = MoveGoodsCargoUi.Categories(Rows());
        Assert.That(categories[0], Is.EqualTo(MoveGoodsCargoUi.AllCategories));
        Assert.That(categories, Does.Contain(Needs).And.Contain("General").And.Contain("Mineral"));
        Assert.That(categories.Count(c => c == Needs), Is.EqualTo(1));

        var noNeeds = Rows().Where(r => !r.IsColonyNeed);
        Assert.That(MoveGoodsCargoUi.Categories(noNeeds), Does.Not.Contain(Needs));
    }

    [Test]
    public void ColonyNeeds_CombinesWithSearch_AndInStockOnly()
    {
        var filter = new CargoPickFilter { Category = Needs };
        Assert.That(filter.InStockOnly, Is.True);
        Assert.That(Names(MoveGoodsCargoUi.Visible(Rows(), filter, null)),
            Is.EqualTo(new[] { "Consumer Goods", "Food", "Luxury Goods", "Water" }), "medical supplies has no stock");

        filter.Search = "goods";
        Assert.That(Names(MoveGoodsCargoUi.Visible(Rows(), filter, null)), Is.EqualTo(new[] { "Consumer Goods", "Luxury Goods" }));

        filter.Search = "iron";
        Assert.That(MoveGoodsCargoUi.Visible(Rows(), filter, null), Is.Empty);

        var queued = new Dictionary<int, int> { [6] = 10 };
        Assert.That(Names(MoveGoodsCargoUi.Visible(Rows(), filter, queued)), Is.EqualTo(new[] { "Iron" }), "queued lines stay visible");
    }

    [Test]
    public void Warehouse_OffersColonyNeeds_BesideTheSectors_AndKeepsTheFive()
    {
        var rows = WarehouseStockUi.Rows(Warehouse());
        Assert.That(WarehouseStockFilter.Sectors(rows, null), Does.Contain(Needs));
        var kept = WarehouseStockFilter.ApplySector(rows, null, Needs, null).Select(r => r.Name).OrderBy(n => n, StringComparer.Ordinal);
        Assert.That(kept, Is.EqualTo(AllNeeds));
        Assert.That(WarehouseStockFilter.ApplySector(rows, null, Needs, null, onlyInStock: true).Select(r => r.Name),
            Does.Not.Contain("Medical Supplies"));

        var food = rows.Single(r => r.CargoId == CoreIds.Food);
        Assert.That(WarehouseStockFilter.CategoryMatches(food, Needs), Is.True);
        Assert.That(WarehouseStockFilter.CategoryMatches(food, "Processed Material"), Is.True);
        Assert.That(WarehouseStockFilter.Categories(rows), Does.Contain(Needs));
        Assert.That(WarehouseStockFilter.Sectors(rows.Where(r => !r.IsColonyNeed), null), Does.Not.Contain(Needs));
    }

    [Test]
    public void Warehouse_ARuleRow_TakesTheNeedFlagFromTheRule()
    {
        var storage = new CargoStorageView(0, 0, 0)
        {
            StockRules = new[] { new StockRuleView(CoreIds.Water, "Water", 100, null) { IsColonyNeed = true } },
        };
        var row = WarehouseStockUi.Rows(storage).Single();
        Assert.That(WarehouseStockFilter.SectorMatches(row, Needs, null), Is.True);
    }

    [Test]
    public void Projector_FlagsTheFiveNeedGoods_ByRole_AndNotIronOrSpice()
    {
        Assert.That(ColonyNeeds.NeedIds, Is.EquivalentTo(new[]
            { CoreIds.Food, CoreIds.Water, CoreIds.ConsumerGoods, CoreIds.MedicalSupplies, CoreIds.LuxuryGoods }));

        var created = CanopusSpiceTests.NewGame(12345678);
        if (!created.Faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var earth = CanopusSpiceTests.EarthColony(created);
        if (!earth.TryGetDataBlob<CargoStorageDB>(out var cargo)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        var ids = ColonyNeeds.NeedIds.Append(CoreIds.Iron).ToList();
        foreach (var id in ids)
        {
            var good = info.Data.CargoGoods.GetAny(ColonyNeeds.Good(earth, id));
            Assert.That(good, Is.Not.Null, id);
            cargo.AddCargoByUnit(good!, 10);
        }

        var storage = new GameProjector(created.Game).ProjectEntity(earth, created.Faction.Id).GetView<CargoStorageView>()!;
        var items = storage.Stores.SelectMany(s => s.Items).ToList();
        foreach (var id in ColonyNeeds.NeedIds)
            Assert.That(items.Single(i => i.CargoId == ColonyNeeds.Good(earth, id)).IsColonyNeed, Is.True, id);
        Assert.That(items.Single(i => i.CargoId == CoreIds.Iron).IsColonyNeed, Is.False);
        Assert.That(items.Where(i => i.CargoId == CoreIds.Spice).All(i => !i.IsColonyNeed), Is.True);

        var visible = MoveGoodsCargoUi.Visible(MoveGoodsCargoUi.Rows(storage), new CargoPickFilter { Category = Needs }, null);
        Assert.That(visible.Select(r => r.CargoId), Is.EquivalentTo(ColonyNeeds.NeedIds.Select(id => ColonyNeeds.Good(earth, id))));
    }
}
