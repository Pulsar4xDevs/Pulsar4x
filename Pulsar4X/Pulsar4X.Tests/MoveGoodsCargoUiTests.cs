using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;

namespace Pulsar4X.Tests;

/// <summary>
/// Move goods cargo picker 1220: the filtering, the totals against the hold, and Δv with added cargo behind the Move goods / Load /
/// Unload pickers and the Create Transfer filter bar (<see cref="MoveGoodsCargoUi"/>).
/// </summary>
[TestFixture]
public class MoveGoodsCargoUiTests
{
    static CargoItemView Item(int id, string name, string kind, long units, double kg = 1, double vol = 0.001, bool canPack = true)
        => new(id, name, kind, "", units, 0, units * kg, kg, units * vol, vol, 0, false) { CanPack = canPack };

    static CargoStorageView Warehouse()
        => new(0, 0, 0)
        {
            Stores = new[]
            {
                new CargoTypeStoreView("general-storage", "General", 1000, 500)
                {
                    Items = new[]
                    {
                        Item(1, "Iron", "Mineral", 500, kg: 1, vol: 0.001),
                        Item(2, "Copper", "Mineral", 0),
                        Item(3, "Duranium", "Mineral", 40),
                        Item(4, "Laser Cannon", "Component", 2, kg: 1500, vol: 3),
                    },
                },
                new CargoTypeStoreView("liquid-storage", "Liquid", 200, 200)
                {
                    Items = new[] { Item(5, "Sorium Fuel", "Fuel", 0), Item(6, "Water", "Liquid", 100, kg: 1, vol: 0.001) },
                },
            },
        };

    static List<CargoPickRow> Rows() => MoveGoodsCargoUi.Rows(Warehouse());

    static List<string> Names(IEnumerable<CargoPickRow> rows) => rows.Select(r => r.Name).ToList();

    [Test]
    public void Rows_ListEveryItem_ByName_WithItsStore()
    {
        var rows = Rows();
        Assert.That(Names(rows), Is.EqualTo(new[] { "Copper", "Duranium", "Iron", "Laser Cannon", "Sorium Fuel", "Water" }));
        Assert.That(rows.Single(r => r.Name == "Water").TypeId, Is.EqualTo("liquid-storage"));
        Assert.That(MoveGoodsCargoUi.Rows(null), Is.Empty);
    }

    [Test]
    public void DefaultFilter_IsInStockOnly_AndHidesEmptyLines()
    {
        var filter = new CargoPickFilter();
        Assert.That(filter.InStockOnly, Is.True);
        var shown = MoveGoodsCargoUi.Visible(Rows(), filter, new Dictionary<int, int>());
        Assert.That(Names(shown), Is.EqualTo(new[] { "Duranium", "Iron", "Laser Cannon", "Water" }));

        filter.InStockOnly = false;
        Assert.That(MoveGoodsCargoUi.Visible(Rows(), filter, null), Has.Count.EqualTo(6));
    }

    [Test]
    public void Search_IsCaseInsensitiveSubstring_AndBlankKeepsAll()
    {
        var filter = new CargoPickFilter { Search = "  IRO " };
        Assert.That(Names(MoveGoodsCargoUi.Visible(Rows(), filter, null)), Is.EqualTo(new[] { "Iron" }));
        filter.Search = "an";
        Assert.That(Names(MoveGoodsCargoUi.Visible(Rows(), filter, null)), Is.EqualTo(new[] { "Duranium", "Laser Cannon" }));
        filter.Search = "";
        Assert.That(MoveGoodsCargoUi.Visible(Rows(), filter, null), Has.Count.EqualTo(4));
    }

    [Test]
    public void Category_MatchesItemKindOrStoreName_AllKeepsEverything()
    {
        var categories = MoveGoodsCargoUi.Categories(Rows());
        Assert.That(categories[0], Is.EqualTo(MoveGoodsCargoUi.AllCategories));
        Assert.That(categories, Is.SupersetOf(new[] { "Component", "Fuel", "General", "Liquid", "Mineral" }));
        Assert.That(categories.Distinct(StringComparer.OrdinalIgnoreCase).Count(), Is.EqualTo(categories.Count));

        var filter = new CargoPickFilter { Category = "mineral" };
        Assert.That(Names(MoveGoodsCargoUi.Visible(Rows(), filter, null)), Is.EqualTo(new[] { "Duranium", "Iron" }));
        filter.Category = "Liquid";
        Assert.That(Names(MoveGoodsCargoUi.Visible(Rows(), filter, null)), Is.EqualTo(new[] { "Water" }));
        filter.Category = MoveGoodsCargoUi.AllCategories;
        Assert.That(MoveGoodsCargoUi.Visible(Rows(), filter, null), Has.Count.EqualTo(4));
    }

    [Test]
    public void Prefab_IsOfferedOnlyWithAPrefab_AndKeepsThePrefabCrates()
    {
        Assert.That(MoveGoodsCargoUi.Categories(Rows()), Does.Not.Contain(WarehouseStockFilter.Prefab));

        var storage = new CargoStorageView(0, 0, 0)
        {
            Stores = new[]
            {
                new CargoTypeStoreView("general-storage", "General", 1000, 500)
                {
                    Items = new[]
                    {
                        Item(1, "Iron", "Mineral", 500),
                        Item(2, "Prefab Farm", "Component", 3) with { IsPrefab = true },
                        Item(3, "Prefab Warehouse", "Component", 0) with { IsPrefab = true },
                        Item(4, "Laser Cannon", "Component", 2),
                    },
                },
            },
        };
        var rows = MoveGoodsCargoUi.Rows(storage);
        var categories = MoveGoodsCargoUi.Categories(rows);
        Assert.That(categories.Count(c => c == WarehouseStockFilter.Prefab), Is.EqualTo(1));

        var filter = new CargoPickFilter { Category = "prefab" };
        Assert.That(Names(MoveGoodsCargoUi.Visible(rows, filter, null)), Is.EqualTo(new[] { "Prefab Farm" }), "the empty crate is out of stock");
        filter.InStockOnly = false;
        Assert.That(Names(MoveGoodsCargoUi.Visible(rows, filter, null)), Is.EqualTo(new[] { "Prefab Farm", "Prefab Warehouse" }));
        filter.Category = "Component";
        Assert.That(Names(MoveGoodsCargoUi.Visible(rows, filter, null)), Is.EqualTo(new[] { "Laser Cannon", "Prefab Farm", "Prefab Warehouse" }),
            "a prefab still matches its own item kind");
    }

    [Test]
    public void QueuedLines_StayVisible_WhenTheFilterHidesThem()
    {
        var amounts = new Dictionary<int, int> { [1] = 0, [4] = 1, [6] = 50 };
        var filter = new CargoPickFilter { Search = "iron" };
        var shown = MoveGoodsCargoUi.Visible(Rows(), filter, amounts);
        Assert.That(Names(shown), Is.EqualTo(new[] { "Iron", "Laser Cannon", "Water" }));
        Assert.That(MoveGoodsCargoUi.HiddenQueued(Rows(), filter, amounts), Is.EqualTo(2));
        Assert.That(Names(MoveGoodsCargoUi.Queued(Rows(), amounts)), Is.EqualTo(new[] { "Laser Cannon", "Water" }));
    }

    [Test]
    public void Clamp_KeepsAmountsBetweenZeroAndStock()
    {
        Assert.That(MoveGoodsCargoUi.Clamp(-5, 10), Is.EqualTo(0));
        Assert.That(MoveGoodsCargoUi.Clamp(7, 10), Is.EqualTo(7));
        Assert.That(MoveGoodsCargoUi.Clamp(70, 10), Is.EqualTo(10));
        Assert.That(MoveGoodsCargoUi.Clamp(5, 0), Is.EqualTo(0));
        Assert.That(MoveGoodsCargoUi.Clamp(long.MaxValue, long.MaxValue), Is.EqualTo(int.MaxValue));
    }

    [Test]
    public void Step_GrowsWithTheStock()
    {
        Assert.That(MoveGoodsCargoUi.Step(1), Is.EqualTo(1));
        Assert.That(MoveGoodsCargoUi.Step(100), Is.EqualTo(1));
        Assert.That(MoveGoodsCargoUi.Step(1000), Is.EqualTo(100));
        Assert.That(MoveGoodsCargoUi.Step(25_000), Is.EqualTo(1000));
    }

    [Test]
    public void Totals_SumMassAndVolume_PerStore_ClampedToStock()
    {
        var amounts = new Dictionary<int, int> { [1] = 100, [4] = 5, [6] = 50 };
        var totals = MoveGoodsCargoUi.Totals(Rows(), amounts, pack: false);
        // Iron 100 kg, 0.1 m3; Laser Cannon clamped to 2: 3000 kg, 6 m3; Water 50 kg, 0.05 m3.
        Assert.That(totals.GoodsKg, Is.EqualTo(3150).Within(1e-9));
        Assert.That(totals.ShellKg, Is.EqualTo(0));
        Assert.That(totals.MassKg, Is.EqualTo(3150).Within(1e-9));
        Assert.That(totals.VolumeM3, Is.EqualTo(6.15).Within(1e-9));
        Assert.That(totals.ByStore["general-storage"].Volume, Is.EqualTo(6.1).Within(1e-9));
        Assert.That(totals.ByStore["liquid-storage"].Volume, Is.EqualTo(0.05).Within(1e-9));

        var none = MoveGoodsCargoUi.Totals(Rows(), new Dictionary<int, int>(), pack: false);
        Assert.That(none.MassKg, Is.EqualTo(0));
        Assert.That(none.ByStore, Is.Empty);
    }

    [Test]
    public void Totals_PackedInDropPods_AddTheShellToMassAndVolume_InGeneralStorage()
    {
        var amounts = new Dictionary<int, int> { [6] = 100 };
        var totals = MoveGoodsCargoUi.Totals(Rows(), amounts, pack: true);
        Assert.That(totals.GoodsKg, Is.EqualTo(100).Within(1e-9));
        Assert.That(totals.ShellKg, Is.EqualTo(DropPodPacking.ShellKg(100, 1)));
        Assert.That(totals.ShellKg, Is.GreaterThan(0));
        // 2 packs of 50 kg: the goods' 0.05 m³ each with a quarter for padding, plus 5 kg of shell at 1500 kg/m³.
        Assert.That(totals.VolumeM3, Is.EqualTo(2 * (0.05 * 1.25 + 5 / 1500.0)).Within(1e-9));
        Assert.That(totals.ByStore.Keys, Is.EqualTo(new[] { CoreIds.GeneralStorage }));

        double luna = DropPodPacking.RetroShare(1850);
        Assert.That(MoveGoodsCargoUi.Totals(Rows(), amounts, pack: true, luna).ShellKg, Is.EqualTo(DropPodPacking.ShellKg(100, 1, luna)).And.GreaterThan(100),
            "packed for an airless world, the preview counts its heavier pods");

        var parts = new[] { Item(9, "Drop Pod Parts", "Material", 60) with { CargoId = DropPodPacking.PartsId } };
        Assert.That(MoveGoodsCargoUi.PartsLine(parts, 50, "Earth"), Is.EqualTo(("Takes 50 Drop Pod Parts; Earth has 60.", false)));
        Assert.That(MoveGoodsCargoUi.PartsLine(parts, 61, "Earth").Short, Is.True);
    }

    [Test]
    public void Fits_SayWhatIsLeft_AndFlagOverflowAndMissingHolds()
    {
        var ship = new CargoStorageView(0, 0, 0)
        {
            Stores = new[] { new CargoTypeStoreView("general-storage", "General", 10, 4) },
        };
        var amounts = new Dictionary<int, int> { [4] = 1, [6] = 10 };
        var fits = MoveGoodsCargoUi.Fits(MoveGoodsCargoUi.Totals(Rows(), amounts, pack: false), ship);
        var general = fits.Single(f => f.TypeId == "general-storage");
        Assert.That(general.AddedVolume, Is.EqualTo(3).Within(1e-9));
        Assert.That(general.RemainingVolume, Is.EqualTo(1).Within(1e-9));
        Assert.That(general.MaxVolume, Is.EqualTo(10));
        Assert.That(general.Over, Is.False);
        var liquid = fits.Single(f => f.TypeId == "liquid-storage");
        Assert.That(liquid.MaxVolume, Is.EqualTo(0));
        Assert.That(liquid.Over, Is.True);

        amounts[4] = 2;
        general = MoveGoodsCargoUi.Fits(MoveGoodsCargoUi.Totals(Rows(), amounts, pack: false), ship).Single(f => f.TypeId == "general-storage");
        Assert.That(general.Over, Is.True);
        Assert.That(general.RemainingVolume, Is.EqualTo(-2).Within(1e-9));
    }

    [Test]
    public void VolumeLines_ShowGeneralFirstAlways_OtherHoldsOnlyWhenFreighted()
    {
        var ship = new CargoStorageView(0, 0, 0)
        {
            Stores = new[]
            {
                new CargoTypeStoreView("liquid-storage", "Liquid", 20, 20),
                new CargoTypeStoreView("general-storage", "General", 10, 4),
            },
        };
        var water = new Dictionary<int, int> { [6] = 10 };
        var lines = MoveGoodsCargoUi.VolumeLines(MoveGoodsCargoUi.Totals(Rows(), water, pack: false), ship);
        Assert.That(lines.Select(l => l.TypeId), Is.EqualTo(new[] { "general-storage", "liquid-storage" }));
        Assert.That(MoveGoodsCargoUi.VolumeText(lines[0]), Is.EqualTo("Volume (General) 6 m^3/10 m^3"));
        Assert.That(MoveGoodsCargoUi.VolumeText(lines[1]), Is.EqualTo("Volume (Liquid) 0.01 m^3/20 m^3"));

        var cannons = new Dictionary<int, int> { [4] = 2 };
        lines = MoveGoodsCargoUi.VolumeLines(MoveGoodsCargoUi.Totals(Rows(), cannons, pack: false), ship);
        Assert.That(lines.Select(l => l.TypeId), Is.EqualTo(new[] { "general-storage" }));
        Assert.That(MoveGoodsCargoUi.VolumeText(lines[0]), Is.EqualTo("Volume (General) 12 m^3/10 m^3 (over by 2 m^3)"));

        var noGeneral = new CargoStorageView(0, 0, 0) { Stores = new[] { new CargoTypeStoreView("liquid-storage", "Liquid", 20, 20) } };
        lines = MoveGoodsCargoUi.VolumeLines(MoveGoodsCargoUi.Totals(Rows(), cannons, pack: false), noGeneral);
        Assert.That(MoveGoodsCargoUi.VolumeText(lines.Single()), Is.EqualTo("Volume (General) no hold for 6 m^3"));
    }

    const double Ve = 3000, Mass = 10_000, Fuel = 4000;

    [Test]
    public void DeltaV_WithNoCargo_IsTheRocketEquation()
    {
        double expected = Ve * Math.Log(Mass / (Mass - Fuel));
        Assert.That(MoveGoodsCargoUi.DeltaV(Ve, Mass, Fuel, 0), Is.EqualTo(expected).Within(1e-9));
        Assert.That(MoveGoodsCargoUi.DeltaV(Ve, Mass, Fuel, 2000), Is.EqualTo(Ve * Math.Log(12_000.0 / 8000.0)).Within(1e-9));
    }

    [Test]
    public void DeltaV_FallsAsCargoIsAdded()
    {
        double last = double.MaxValue;
        foreach (double added in new[] { 0.0, 1, 100, 1000, 10_000, 1e6 })
        {
            double dv = MoveGoodsCargoUi.DeltaV(Ve, Mass, Fuel, added);
            Assert.That(dv, Is.LessThan(last), $"at {added} kg");
            Assert.That(dv, Is.GreaterThan(0));
            last = dv;
        }
    }

    [Test]
    public void DeltaV_IsZero_WithNoFuelOrNoThrust()
    {
        Assert.That(MoveGoodsCargoUi.DeltaV(Ve, Mass, 0, 500), Is.EqualTo(0));
        Assert.That(MoveGoodsCargoUi.DeltaV(0, Mass, Fuel, 500), Is.EqualTo(0));
        Assert.That(MoveGoodsCargoUi.DeltaV(Ve, 0, Fuel, 500), Is.EqualTo(0));
        Assert.That(MoveGoodsCargoUi.DeltaVWithCargo(0, 0, Mass, Fuel, 500), Is.EqualTo(0));
    }

    [Test]
    public void DeltaVWithCargo_EqualsTheReportedFigureAtNoCargo_AndFallsBelowIt()
    {
        double reported = 1500;
        Assert.That(MoveGoodsCargoUi.DeltaVWithCargo(reported, Ve, Mass, Fuel, 0), Is.EqualTo(reported));
        double loss = MoveGoodsCargoUi.DeltaV(Ve, Mass, Fuel, 0) - MoveGoodsCargoUi.DeltaV(Ve, Mass, Fuel, 3000);
        Assert.That(MoveGoodsCargoUi.DeltaVWithCargo(reported, Ve, Mass, Fuel, 3000), Is.EqualTo(reported - loss).Within(1e-9));
        Assert.That(MoveGoodsCargoUi.DeltaVWithCargo(10, Ve, Mass, Fuel, 1e9), Is.EqualTo(0));
    }

    [Test]
    public void DeltaVAfterLeg_SpendsTheEmptyLegFirst()
    {
        double total = MoveGoodsCargoUi.DeltaV(Ve, Mass, Fuel, 0);
        // No cargo: what is left after a leg is the whole less the leg.
        Assert.That(MoveGoodsCargoUi.DeltaVAfterLeg(Ve, Mass, Fuel, 500, 0), Is.EqualTo(total - 500).Within(1e-6));
        // No leg: the same as loading now.
        Assert.That(MoveGoodsCargoUi.DeltaVAfterLeg(Ve, Mass, Fuel, 0, 2000), Is.EqualTo(MoveGoodsCargoUi.DeltaV(Ve, Mass, Fuel, 2000)).Within(1e-9));
        // Cargo after the leg costs Δv, and a leg longer than the tanks leaves nothing.
        Assert.That(MoveGoodsCargoUi.DeltaVAfterLeg(Ve, Mass, Fuel, 500, 2000), Is.LessThan(total - 500));
        Assert.That(MoveGoodsCargoUi.DeltaVAfterLeg(Ve, Mass, Fuel, total + 1, 0), Is.EqualTo(0).Within(1e-9));
        double reported = total;
        Assert.That(MoveGoodsCargoUi.DeltaVWithCargoAfterLeg(reported, Ve, Mass, Fuel, 500, 0), Is.EqualTo(total - 500).Within(1e-6));
    }
}
