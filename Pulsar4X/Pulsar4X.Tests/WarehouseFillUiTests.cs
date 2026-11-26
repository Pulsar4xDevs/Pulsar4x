using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;

namespace Pulsar4X.Tests;

/// <summary>Display-only warehouse fill projections per store type.</summary>
[TestFixture]
public class WarehouseFillUiTests
{
    static CargoItemView Item(string cargoId, string name, long units, double volumePerUnit)
        => new(1, name, "Component", "", units, 0, 0, 0, units * volumePerUnit, volumePerUnit, 0, false)
        {
            CargoId = cargoId,
        };

    static CargoStorageView Storage(params CargoTypeStoreView[] stores)
        => new(0, 0, 0) { Stores = stores };

    static CargoTypeStoreView Store(string typeId, string name, double max, double free, params CargoItemView[] items)
        => new(typeId, name, max, free) { Items = items };

    static WarehouseStockRow Row(
        string cargoId, long stock,
        long? marketMin = null, long? industryMin = null,
        long? marketMax = null, long? industryMax = null)
        => new(cargoId, cargoId, industryMin, marketMax, stock, 0,
            WarehouseStockUi.HasRule(marketMin, industryMin, industryMax, marketMax))
        {
            MarketMin = marketMin,
            IndustryMax = industryMax,
        };

    [Test]
    public void AfterBuyMake_UsesTheHigherOfStockAndSetMins()
    {
        Assert.That(WarehouseFillUi.AfterBuyMakeUnits(10, null, null), Is.EqualTo(10));
        Assert.That(WarehouseFillUi.AfterBuyMakeUnits(10, 20, 15), Is.EqualTo(20));
        Assert.That(WarehouseFillUi.AfterBuyMakeUnits(10, null, 15), Is.EqualTo(15));
        Assert.That(WarehouseFillUi.AfterBuyMakeUnits(25, 20, 15), Is.EqualTo(25));
    }

    [Test]
    public void AfterSellRecycle_CapsStockBySetMaxes()
    {
        Assert.That(WarehouseFillUi.AfterSellRecycleUnits(10, null, null), Is.EqualTo(10));
        Assert.That(WarehouseFillUi.AfterSellRecycleUnits(10, 6, 8), Is.EqualTo(6));
        Assert.That(WarehouseFillUi.AfterSellRecycleUnits(10, 12, 8), Is.EqualTo(8));
        Assert.That(WarehouseFillUi.AfterSellRecycleUnits(10, 12, null), Is.EqualTo(10));
    }

    [Test]
    public void Project_SumsInStockItems_AndFlagsOverCapacity()
    {
        var storage = Storage(Store("general", "General", max: 100, free: 40,
            Item("battery", "Battery", 10, 2),
            Item("steel", "Steel", 20, 1)));
        var rows = new[]
        {
            Row("battery", 10, marketMin: 20, industryMin: 15, marketMax: 6, industryMax: 8),
            Row("steel", 20),
        };
        var report = WarehouseFillUi.Project(storage, rows);
        Assert.That(report.Partial, Is.False);
        Assert.That(report.Stores, Has.Count.EqualTo(1));
        var general = report.Stores[0];
        Assert.That(general.TypeName, Is.EqualTo("General"));
        Assert.That(general.MaxVolume, Is.EqualTo(100));
        Assert.That(general.StoredNow, Is.EqualTo(60));
        // battery max(10,20,15)*2 = 40; steel 20*1 = 20
        Assert.That(general.AfterBuyMake, Is.EqualTo(60));
        // battery min(10,6,8)*2 = 12; steel 20
        Assert.That(general.AfterSellRecycle, Is.EqualTo(32));
        Assert.That(general.StoredNowOver, Is.False);
        Assert.That(general.AfterBuyMakeOver, Is.False);

        var tight = Storage(Store("general", "General", max: 30, free: 0, Item("steel", "Steel", 20, 2)));
        var over = WarehouseFillUi.Project(tight, new[] { Row("steel", 20, marketMin: 40) });
        Assert.That(over.Stores[0].StoredNow, Is.EqualTo(30));
        Assert.That(over.Stores[0].AfterBuyMake, Is.EqualTo(80));
        Assert.That(over.Stores[0].StoredNowOver, Is.False);
        Assert.That(over.Stores[0].AfterBuyMakeOver, Is.True);
    }

    [Test]
    public void Project_SkipsZeroStockItems_AndMarksPartial_UntilTheVolumeHookLands()
    {
        Assert.That(WarehouseFillUi.VolumePerUnitForUnstockedRule(null), Is.Null,
            "hook stays null until StockRuleView carries volume");

        var storage = Storage(Store("general", "General", max: 100, free: 80,
            Item("battery", "Battery", 10, 2)));
        var rows = new[]
        {
            Row("battery", 10, marketMin: 20),
            Row("ghost", 0, marketMin: 50),
        };
        var report = WarehouseFillUi.Project(storage, rows);
        Assert.That(report.Partial, Is.True, "a ruled item with no stock is omitted today");
        Assert.That(report.Stores[0].AfterBuyMake, Is.EqualTo(40), "only the in-stock battery is projected");
        Assert.That(report.Stores[0].StoredNow, Is.EqualTo(20));
    }

    [Test]
    public void Project_UsesLiveEdits_AndDoesNotWriteBounds()
    {
        var storage = Storage(Store("fuel", "Fuel", max: 50, free: 30,
            Item("h2", "Hydrocarbons", 10, 2)));
        var rows = new[] { Row("h2", 10, marketMax: 10) };
        var edits = new Dictionary<string, WarehouseBounds>
        {
            ["h2"] = new WarehouseBounds(MarketMin: 20, IndustryMin: null, IndustryMax: null, MarketMax: 4),
        };
        var report = WarehouseFillUi.Project(storage, rows, edits);
        Assert.That(report.Stores[0].AfterBuyMake, Is.EqualTo(40));
        Assert.That(report.Stores[0].AfterSellRecycle, Is.EqualTo(8));
        Assert.That(rows[0].Max, Is.EqualTo(10), "Project must not mutate the row");
    }
}
