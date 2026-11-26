using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;

namespace Pulsar4X.Tests;

/// <summary>Client-side warehouse name and category filter. No ImGui and no game.</summary>
[TestFixture]
public class WarehouseStockFilterTests
{
    static WarehouseStockRow Row(string id, string name, string kind = "", string typeName = "")
        => new(id, name, null, null, 0, 0, false) { ItemKind = kind, TypeName = typeName };

    [Test]
    public void NameMatches_IsACaseInsensitiveSubstring()
    {
        Assert.That(WarehouseStockFilter.NameMatches("Iron Ore", null), Is.True);
        Assert.That(WarehouseStockFilter.NameMatches("Iron Ore", ""), Is.True);
        Assert.That(WarehouseStockFilter.NameMatches("Iron Ore", "  "), Is.True);
        Assert.That(WarehouseStockFilter.NameMatches("Iron Ore", "iron"), Is.True);
        Assert.That(WarehouseStockFilter.NameMatches("Iron Ore", "ORE"), Is.True);
        Assert.That(WarehouseStockFilter.NameMatches("Iron Ore", "iron ore"), Is.True);
        Assert.That(WarehouseStockFilter.NameMatches("Iron Ore", "water"), Is.False);
        Assert.That(WarehouseStockFilter.NameMatches(null, "iron"), Is.False);
    }

    [Test]
    public void CategoryMatches_UsesExistingItemKindOrTypeName()
    {
        var iron = Row("iron", "Iron", kind: "Mineral", typeName: "General");
        var fuel = Row("h2", "Hydrogen", kind: "Processed Material", typeName: "Fuel");
        Assert.That(WarehouseStockFilter.CategoryMatches(iron, null), Is.True);
        Assert.That(WarehouseStockFilter.CategoryMatches(iron, ""), Is.True);
        Assert.That(WarehouseStockFilter.CategoryMatches(iron, "Mineral"), Is.True);
        Assert.That(WarehouseStockFilter.CategoryMatches(iron, "general"), Is.True);
        Assert.That(WarehouseStockFilter.CategoryMatches(iron, "Fuel"), Is.False);
        Assert.That(WarehouseStockFilter.CategoryMatches(fuel, "Fuel"), Is.True);
        Assert.That(WarehouseStockFilter.CategoryMatches(fuel, "Processed Material"), Is.True);
        Assert.That(WarehouseStockFilter.CategoryMatches(fuel, "Mineral"), Is.False);
    }

    [Test]
    public void Categories_AreTheDistinctExistingGroupings()
    {
        var rows = new[]
        {
            Row("iron", "Iron", kind: "Mineral", typeName: "General"),
            Row("h2", "Hydrogen", kind: "Processed Material", typeName: "Fuel"),
            Row("mine", "Mine", kind: "Facility", typeName: "General"),
            Row("odd", "Odd"),
        };
        Assert.That(WarehouseStockFilter.Categories(rows),
            Is.EqualTo(new[] { "Facility", "Fuel", "General", "Mineral", "Processed Material" }));
        Assert.That(WarehouseStockFilter.Categories(null), Is.Empty);
    }

    [Test]
    public void Apply_FiltersByNameAndCategory_AndKeepsOrder()
    {
        var rows = new[]
        {
            Row("iron", "Iron Ore", kind: "Mineral", typeName: "General"),
            Row("copper", "Copper Ore", kind: "Mineral", typeName: "General"),
            Row("h2", "Hydrogen", kind: "Processed Material", typeName: "Fuel"),
        };

        Assert.That(WarehouseStockFilter.Apply(rows, "ore", null).Select(r => r.CargoId),
            Is.EqualTo(new[] { "iron", "copper" }));
        Assert.That(WarehouseStockFilter.Apply(rows, null, "Fuel").Select(r => r.CargoId),
            Is.EqualTo(new[] { "h2" }));
        Assert.That(WarehouseStockFilter.Apply(rows, "ore", "Mineral").Select(r => r.CargoId),
            Is.EqualTo(new[] { "iron", "copper" }));
        Assert.That(WarehouseStockFilter.Apply(rows, "ore", "Fuel"), Is.Empty);
        Assert.That(WarehouseStockFilter.Apply(null, "ore", "Mineral"), Is.Empty);
    }

    [Test]
    public void Rows_CarryTheCargoTypeNameFromTheStore()
    {
        var storage = new CargoStorageView(0, 0, 0)
        {
            Stores = new[]
            {
                new CargoTypeStoreView("fuel-storage", "Fuel", 0, 0)
                {
                    Items = new[]
                    {
                        new CargoItemView(1, "Hydrogen", "Processed Material", "", 3, 0, 0, 0, 0, 0, 0, false)
                        {
                            CargoId = "h2",
                        },
                    },
                },
            },
            StockRules = new[] { new StockRuleView("h2", "Hydrogen", null, null) { Stock = 3 } },
        };
        var row = WarehouseStockUi.Rows(storage).Single();
        Assert.That(row.TypeName, Is.EqualTo("Fuel"));
        Assert.That(row.ItemKind, Is.EqualTo("Processed Material"));
    }
}
