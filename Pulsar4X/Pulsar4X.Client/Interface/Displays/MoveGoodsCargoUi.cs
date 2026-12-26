using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>One cargo line a picker can offer: a <see cref="CargoItemView"/> with the store it sits in.</summary>
public readonly record struct CargoPickRow(
    int Id,
    string Name,
    string ItemKind,
    string TypeId,
    string TypeName,
    long Units,
    double MassPerUnitKg,
    double VolumePerUnit,
    bool CanPack)
{
    /// <summary>The item's cargo id (<see cref="CargoItemView.CargoId"/>).</summary>
    public string CargoId { get; init; } = "";

    /// <summary>One of the five colony needs (<see cref="CargoItemView.IsColonyNeed"/>): it also matches the "Colony Needs" category.</summary>
    public bool IsColonyNeed { get; init; }

    /// <summary>A prefab facility crate (<see cref="CargoItemView.IsPrefab"/>): it also matches the "Prefab" category.</summary>
    public bool IsPrefab { get; init; }
}

/// <summary>A picker's filter settings: name search, category ("" or <see cref="MoveGoodsCargoUi.AllCategories"/> keeps all) and in-stock only.</summary>
public sealed class CargoPickFilter
{
    public string Search = "";
    public string Category = "";
    /// <summary>On by default, so the cargo there is to move shows first, not dozens of empty lines.</summary>
    public bool InStockOnly = true;
}

/// <summary>The added cargo in one hold store of the ship, against what that store has free.</summary>
public readonly record struct StoreFit(string TypeId, string TypeName, double AddedVolume, double AddedMassKg, double FreeVolume, double MaxVolume)
{
    /// <summary>Volume left free after the added cargo; negative when it does not fit.</summary>
    public double RemainingVolume => FreeVolume - AddedVolume;

    /// <summary>The added cargo needs more room than the store has free (the ship has no such store when <see cref="MaxVolume"/> is 0).</summary>
    public bool Over => AddedVolume > FreeVolume + 1e-9;
}

/// <summary>Mass and hold volume of the queued cargo: goods, drop-pod shells, and the volume per ship store type.</summary>
public sealed record CargoTotals(double GoodsKg, double ShellKg, double VolumeM3, IReadOnlyDictionary<string, (string TypeName, double Volume, double MassKg)> ByStore)
{
    public double MassKg => GoodsKg + ShellKg;
}

/// <summary>
/// Move goods cargo picker 1220: the filtering, totals and Δv numbers behind the Move goods / Load / Unload cargo pickers and the
/// Create Transfer filter bar. No ImGui.
/// </summary>
public static class MoveGoodsCargoUi
{
    /// <summary>The category combo's "keep everything" entry.</summary>
    public const string AllCategories = "All";

    /// <summary>Every item in <paramref name="storage"/>'s stores (0-stock lines too), ordered by name.</summary>
    public static List<CargoPickRow> Rows(CargoStorageView? storage)
    {
        var rows = new List<CargoPickRow>();
        if (storage == null)
            return rows;
        foreach (var store in storage.Stores)
        {
            foreach (var item in store.Items)
                rows.Add(RowOf(item, store.TypeId, store.TypeName));
        }
        rows.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.Ordinal));
        return rows;
    }

    public static CargoPickRow RowOf(CargoItemView item, string typeId, string typeName)
        => new(item.Id, item.Name ?? "", item.ItemKind ?? "", typeId ?? "", typeName ?? "", item.Units, item.MassPerUnitKg, item.VolumePerUnit, item.CanPack)
        {
            CargoId = item.CargoId ?? "",
            IsColonyNeed = item.IsColonyNeed,
            IsPrefab = item.IsPrefab,
        };

    /// <summary>
    /// "All" first, then the distinct item kinds and store type names, <see cref="WarehouseStockFilter.Prefab"/> when a row is a
    /// prefab facility and <see cref="WarehouseStockFilter.ColonyNeeds"/> when a row is a colony need, sorted.
    /// </summary>
    public static IReadOnlyList<string> Categories(IEnumerable<CargoPickRow>? rows)
    {
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows ?? Array.Empty<CargoPickRow>())
        {
            if (!string.IsNullOrEmpty(row.ItemKind))
                names.Add(row.ItemKind);
            if (!string.IsNullOrEmpty(row.TypeName))
                names.Add(row.TypeName);
            if (row.IsPrefab)
                names.Add(WarehouseStockFilter.Prefab);
            if (row.IsColonyNeed)
                names.Add(WarehouseStockFilter.ColonyNeeds);
        }
        var list = new List<string> { AllCategories };
        list.AddRange(names);
        return list;
    }

    static bool AllCategory(string? category)
        => string.IsNullOrWhiteSpace(category) || string.Equals(category, AllCategories, StringComparison.OrdinalIgnoreCase);

    /// <summary>A row can match several categories: its item kind, its store type name, "Prefab" and "Colony Needs" when it is one.</summary>
    public static bool CategoryMatches(CargoPickRow row, string? category)
        => AllCategory(category)
           || string.Equals(row.ItemKind, category, StringComparison.OrdinalIgnoreCase)
           || string.Equals(row.TypeName, category, StringComparison.OrdinalIgnoreCase)
           || (row.IsPrefab && string.Equals(category, WarehouseStockFilter.Prefab, StringComparison.OrdinalIgnoreCase))
           || (row.IsColonyNeed && string.Equals(category, WarehouseStockFilter.ColonyNeeds, StringComparison.OrdinalIgnoreCase));

    /// <summary>The row passes the search (name, case-insensitive), the category and, when asked, in-stock only.</summary>
    public static bool Matches(CargoPickRow row, string? search, string? category, bool inStockOnly)
        => (!inStockOnly || row.Units > 0)
           && WarehouseStockFilter.NameMatches(row.Name, search)
           && CategoryMatches(row, category);

    public static bool Matches(CargoPickRow row, CargoPickFilter? filter)
        => filter == null || Matches(row, filter.Search, filter.Category, filter.InStockOnly);

    /// <summary>
    /// The rows the available list shows, in order: those that pass the filter, and every queued row (amount above 0) whatever the
    /// filter says, so queued cargo is never hidden.
    /// </summary>
    public static List<CargoPickRow> Visible(IEnumerable<CargoPickRow>? rows, CargoPickFilter? filter, IReadOnlyDictionary<int, int>? amounts)
        => (rows ?? Array.Empty<CargoPickRow>())
            .Where(row => Matches(row, filter) || AmountOf(amounts, row.Id) > 0)
            .ToList();

    /// <summary>The rows with an amount above 0, in order.</summary>
    public static List<CargoPickRow> Queued(IEnumerable<CargoPickRow>? rows, IReadOnlyDictionary<int, int>? amounts)
        => (rows ?? Array.Empty<CargoPickRow>()).Where(row => AmountOf(amounts, row.Id) > 0).ToList();

    /// <summary>Rows queued but hidden by the filter (shown anyway, so the list says how many).</summary>
    public static int HiddenQueued(IEnumerable<CargoPickRow>? rows, CargoPickFilter? filter, IReadOnlyDictionary<int, int>? amounts)
        => (rows ?? Array.Empty<CargoPickRow>()).Count(row => AmountOf(amounts, row.Id) > 0 && !Matches(row, filter));

    static int AmountOf(IReadOnlyDictionary<int, int>? amounts, int id)
        => amounts != null && amounts.TryGetValue(id, out var amount) ? amount : 0;

    /// <summary>An amount clamped to 0..stock, as an int.</summary>
    public static int Clamp(long amount, long stock)
    {
        long cap = Math.Max(0, Math.Min(stock, int.MaxValue));
        return (int)Math.Clamp(amount, 0, cap);
    }

    /// <summary>
    /// The +/- step for a line holding <paramref name="stock"/> units: 1 up to 100 units, else the power of ten nearest a tenth of
    /// the stock (1,000 units step by 100), so a big pile is set in a few clicks.
    /// </summary>
    public static int Step(long stock)
    {
        if (stock <= 100)
            return 1;
        double tenth = stock / 10.0;
        double power = Math.Pow(10, Math.Floor(Math.Log10(tenth)));
        return (int)Math.Min(power, 1_000_000_000);
    }

    /// <summary>
    /// The units actually loaded, the mass and the hold volume of <paramref name="asked"/> units of <paramref name="row"/>: clamped
    /// to the stock, and, when packed in drop pods and the item can be packed, rounded to whole packs with the shell added to mass
    /// and volume (<see cref="DropPodPacking"/>), as the drop-pod box counts it.
    /// </summary>
    public static (long Units, double GoodsKg, double ShellKg, double Volume) LoadOf(CargoPickRow row, long asked, bool pack,
        double shellShare = DropPodPacking.ShellShare)
    {
        long units = Math.Max(0, Math.Min(asked, row.Units));
        if (units <= 0)
            return (0, 0, 0, 0);
        if (pack && row.CanPack)
        {
            var (packs, packed) = DropPodPacking.Packed(units, row.Units, row.MassPerUnitKg);
            if (packed <= 0)
                return (0, 0, 0, 0);
            return (packed, packed * row.MassPerUnitKg, DropPodPacking.ShellKg(packed, row.MassPerUnitKg, shellShare),
                packs * DropPodPacking.PackVolumeM3(row.MassPerUnitKg, row.VolumePerUnit, shellShare));
        }
        return (units, units * row.MassPerUnitKg, 0, units * row.VolumePerUnit);
    }

    /// <summary>
    /// Drop pod parts 1224: what the packing takes: "Takes 120 Drop Pod Parts; Earth has 20,000.", and whether that is too few.
    /// </summary>
    public static (string Text, bool Short) PartsLine(IEnumerable<CargoItemView> piles, long needed, string sourceName)
    {
        long have = piles.Where(item => item.CargoId == DropPodPacking.PartsId).Sum(item => item.Units);
        return ($"Takes {Stringify.Quantity(needed)} Drop Pod Parts; {sourceName} has {Stringify.Quantity(have)}.", needed > have);
    }

    /// <summary>
    /// Totals of the queued amounts. Packed goods go aboard as general cargo (<see cref="CoreIds.GeneralStorage"/>); everything else
    /// into the store type it came from.
    /// </summary>
    public static CargoTotals Totals(IEnumerable<CargoPickRow>? rows, IReadOnlyDictionary<int, int>? amounts, bool pack,
        double shellShare = DropPodPacking.ShellShare)
    {
        double goods = 0, shell = 0, volume = 0;
        var byStore = new Dictionary<string, (string TypeName, double Volume, double MassKg)>();
        foreach (var row in rows ?? Array.Empty<CargoPickRow>())
        {
            int asked = AmountOf(amounts, row.Id);
            if (asked <= 0)
                continue;
            var load = LoadOf(row, asked, pack, shellShare);
            if (load.Units <= 0)
                continue;
            goods += load.GoodsKg;
            shell += load.ShellKg;
            volume += load.Volume;
            bool packed = pack && row.CanPack;
            string typeId = packed ? CoreIds.GeneralStorage : row.TypeId;
            string typeName = packed ? "General" : row.TypeName;
            byStore.TryGetValue(typeId, out var sum);
            byStore[typeId] = (sum.TypeName ?? typeName, sum.Volume + load.Volume, sum.MassKg + load.GoodsKg + load.ShellKg);
        }
        return new CargoTotals(goods, shell, volume, byStore);
    }

    /// <summary>
    /// The queued cargo per store type against the ship's stores (<see cref="CargoTypeStoreView.FreeVolume"/>,
    /// <see cref="CargoTypeStoreView.MaxVolume"/>). A store type the ship lacks shows 0 free and 0 total, so it is over.
    /// </summary>
    public static List<StoreFit> Fits(CargoTotals totals, CargoStorageView? ship)
    {
        var fits = new List<StoreFit>();
        foreach (var (typeId, sum) in totals.ByStore.OrderBy(pair => pair.Value.TypeName, StringComparer.Ordinal))
        {
            var store = ship?.Stores.FirstOrDefault(s => s.TypeId == typeId);
            string name = store?.TypeName is { Length: > 0 } shipName ? shipName : sum.TypeName;
            fits.Add(new StoreFit(typeId, name, sum.Volume, sum.MassKg, store?.FreeVolume ?? 0, store?.MaxVolume ?? 0));
        }
        return fits;
    }

    /// <summary>
    /// The summary's volume lines: the general hold first, always shown when the ship has one (even with nothing queued for it),
    /// then each other store type only when the queued cargo goes into it (<see cref="Fits"/>).
    /// </summary>
    public static List<StoreFit> VolumeLines(CargoTotals totals, CargoStorageView? ship)
    {
        var fits = Fits(totals, ship);
        int general = fits.FindIndex(f => f.TypeId == CoreIds.GeneralStorage);
        if (general > 0)
        {
            var fit = fits[general];
            fits.RemoveAt(general);
            fits.Insert(0, fit);
        }
        else if (general < 0 && ship?.Stores.FirstOrDefault(s => s.TypeId == CoreIds.GeneralStorage) is { } store)
        {
            fits.Insert(0, new StoreFit(store.TypeId, store.TypeName, 0, 0, store.FreeVolume, store.MaxVolume));
        }
        return fits;
    }

    /// <summary>"Volume (General) 7 m³/10 m³": the hold's fill once the cargo is aboard, over its size; "no hold" when the ship lacks it.</summary>
    public static string VolumeText(StoreFit fit)
    {
        string head = "Volume (" + fit.TypeName + ") ";
        if (fit.MaxVolume <= 0)
            return head + "no hold for " + Stringify.Volume(fit.AddedVolume);
        double used = fit.MaxVolume - fit.FreeVolume + fit.AddedVolume;
        string text = head + Stringify.Volume(used) + "/" + Stringify.Volume(fit.MaxVolume);
        return fit.Over ? text + " (over by " + Stringify.Volume(-fit.RemainingVolume) + ")" : text;
    }

    /// <summary>
    /// Δv (m/s) with <paramref name="addedKg"/> more aboard, by the rocket equation: ve ln((m + added) / (m - fuel + added)), m the
    /// ship's current total mass. 0 with no exhaust velocity, no fuel, or a mass that makes no sense.
    /// </summary>
    public static double DeltaV(double exhaustVelocityMps, double massKg, double fuelKg, double addedKg)
    {
        if (!(exhaustVelocityMps > 0) || !(fuelKg > 0) || !(massKg > 0))
            return 0;
        addedKg = Math.Max(0, addedKg);
        double full = massKg + addedKg;
        double dry = full - Math.Min(fuelKg, massKg);
        if (!(dry > 0))
            return 0;
        return exhaustVelocityMps * Math.Log(full / dry);
    }

    /// <summary>Fuel (kg) a ship of <paramref name="massKg"/> burns for <paramref name="deltaVMps"/>; 0 without an exhaust velocity.</summary>
    public static double FuelFor(double exhaustVelocityMps, double massKg, double deltaVMps)
    {
        if (!(exhaustVelocityMps > 0) || !(massKg > 0) || !(deltaVMps > 0))
            return 0;
        return massKg * (1 - Math.Exp(-deltaVMps / exhaustVelocityMps));
    }

    /// <summary>
    /// The Δv left after flying a first leg of <paramref name="legDeltaVMps"/> empty and then loading <paramref name="addedKg"/>:
    /// the fuel the leg burns comes off the mass and the tanks first. 0 when the leg already takes all the fuel.
    /// </summary>
    public static double DeltaVAfterLeg(double exhaustVelocityMps, double massKg, double fuelKg, double legDeltaVMps, double addedKg)
    {
        double burnt = Math.Min(FuelFor(exhaustVelocityMps, massKg, legDeltaVMps), Math.Max(0, fuelKg));
        return DeltaV(exhaustVelocityMps, massKg - burnt, fuelKg - burnt, addedKg);
    }

    /// <summary>
    /// The engine's reported Δv (<see cref="ThrustView.DeltaVMps"/>) less what <paramref name="addedKg"/> costs by
    /// <see cref="DeltaV"/>, so it equals the reported figure exactly at no cargo even when the snapshot's mass and the engine's
    /// differ a little. Never below 0.
    /// </summary>
    public static double DeltaVWithCargo(double reportedDeltaVMps, double exhaustVelocityMps, double massKg, double fuelKg, double addedKg)
    {
        double loss = DeltaV(exhaustVelocityMps, massKg, fuelKg, 0) - DeltaV(exhaustVelocityMps, massKg, fuelKg, addedKg);
        return Math.Max(0, reportedDeltaVMps - Math.Max(0, loss));
    }

    /// <summary>
    /// As <see cref="DeltaVAfterLeg"/>, anchored to the reported Δv the same way as <see cref="DeltaVWithCargo"/>: the reported Δv
    /// less the empty leg, less what the cargo costs once loaded after it.
    /// </summary>
    public static double DeltaVWithCargoAfterLeg(double reportedDeltaVMps, double exhaustVelocityMps, double massKg, double fuelKg, double legDeltaVMps, double addedKg)
    {
        double model = DeltaV(exhaustVelocityMps, massKg, fuelKg, 0);
        double after = DeltaVAfterLeg(exhaustVelocityMps, massKg, fuelKg, legDeltaVMps, addedKg);
        double loss = model - after;
        return Math.Max(0, reportedDeltaVMps - Math.Max(0, loss));
    }
}
