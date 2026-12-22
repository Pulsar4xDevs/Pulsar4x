using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulsar4X.Client;

/// <summary>
/// Client-side warehouse list filter: a case-insensitive name substring, and a category taken from
/// existing cargo groupings already on the row (<see cref="WarehouseStockRow.ItemKind"/> and
/// <see cref="WarehouseStockRow.TypeName"/>), or the producing industry sector
/// (<see cref="Sectors"/>, <see cref="ApplySector"/>), which the warehouse tab uses. No ImGui.
/// </summary>
public static class WarehouseStockFilter
{
    /// <summary>A blank search keeps every name. Otherwise the item name must contain the text, case-insensitive.</summary>
    public static bool NameMatches(string? name, string? search)
        => string.IsNullOrWhiteSpace(search)
           || (!string.IsNullOrEmpty(name) && name.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The filter choice that keeps the five colony population needs (food, water, consumer goods, medical supplies, luxury
    /// goods; <see cref="WarehouseStockRow.IsColonyNeed"/>), on top of their own categories. Offered when a row is one.
    /// </summary>
    public const string ColonyNeeds = "Colony Needs";

    /// <summary>
    /// A blank category keeps every row. Otherwise the row matches if its ItemKind or cargo TypeName
    /// equals the selected category, or the category is <see cref="ColonyNeeds"/> and the row is one.
    /// </summary>
    public static bool CategoryMatches(WarehouseStockRow row, string? category)
        => string.IsNullOrWhiteSpace(category)
           || string.Equals(row.ItemKind, category, StringComparison.OrdinalIgnoreCase)
           || string.Equals(row.TypeName, category, StringComparison.OrdinalIgnoreCase)
           || (row.IsColonyNeed && string.Equals(category, ColonyNeeds, StringComparison.OrdinalIgnoreCase));

    /// <summary>Distinct ItemKind and TypeName values already present on the rows, and <see cref="ColonyNeeds"/> when a row is one, sorted.</summary>
    public static IReadOnlyList<string> Categories(IEnumerable<WarehouseStockRow>? rows)
    {
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        if (rows == null)
            return Array.Empty<string>();
        foreach (var row in rows)
        {
            if (!string.IsNullOrEmpty(row.ItemKind))
                names.Add(row.ItemKind);
            if (!string.IsNullOrEmpty(row.TypeName))
                names.Add(row.TypeName);
            if (row.IsColonyNeed)
                names.Add(ColonyNeeds);
        }
        return names.ToList();
    }

    /// <summary>Rows that pass the name search and category, in the original order.</summary>
    public static IReadOnlyList<WarehouseStockRow> Apply(
        IEnumerable<WarehouseStockRow>? rows,
        string? search,
        string? category)
    {
        var source = rows ?? Array.Empty<WarehouseStockRow>();
        return source.Where(row => NameMatches(row.Name, search) && CategoryMatches(row, category)).ToList();
    }

    /// <summary>
    /// Prefab audit 1219: the filter choice that keeps prefab facility crates (<see cref="WarehouseStockRow.IsPrefab"/>), whatever
    /// their producing sector. Offered beside the sectors when a row is a prefab.
    /// </summary>
    public const string Prefab = "Prefab";

    /// <summary>
    /// Distinct producing sectors (<see cref="WarehouseSectors.SectorOf"/>) of the rows, sorted, with <see cref="Prefab"/> when a row
    /// is a prefab facility and <see cref="ColonyNeeds"/> when a row is a colony need.
    /// </summary>
    public static IReadOnlyList<string> Sectors(
        IEnumerable<WarehouseStockRow>? rows,
        IReadOnlyDictionary<string, string>? producers)
    {
        if (rows == null)
            return Array.Empty<string>();
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            names.Add(WarehouseSectors.SectorOf(row, producers));
            if (row.IsPrefab)
                names.Add(Prefab);
            if (row.IsColonyNeed)
                names.Add(ColonyNeeds);
        }
        return names.ToList();
    }

    /// <summary>
    /// A blank sector keeps every row; <see cref="Prefab"/> keeps prefab facilities; <see cref="ColonyNeeds"/> keeps the colony needs
    /// (which also stay under their own sector); any other keeps the rows of that sector.
    /// </summary>
    public static bool SectorMatches(WarehouseStockRow row, string? sector, IReadOnlyDictionary<string, string>? producers)
    {
        if (string.IsNullOrWhiteSpace(sector))
            return true;
        if (string.Equals(sector, Prefab, StringComparison.OrdinalIgnoreCase))
            return row.IsPrefab;
        if (string.Equals(sector, ColonyNeeds, StringComparison.OrdinalIgnoreCase))
            return row.IsColonyNeed;
        return string.Equals(WarehouseSectors.SectorOf(row, producers), sector, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A row is in stock when it holds at least one unit. Queued units are incoming, not stock,
    /// so a row with Stock 0 and Queued above 0 is not in stock.
    /// </summary>
    public static bool InStock(WarehouseStockRow row) => row.Stock > 0;

    /// <summary>Rows that pass the name search and whose producing sector is <paramref name="sector"/> (blank keeps all), in order.</summary>
    public static IReadOnlyList<WarehouseStockRow> ApplySector(
        IEnumerable<WarehouseStockRow>? rows,
        string? search,
        string? sector,
        IReadOnlyDictionary<string, string>? producers)
        => ApplySector(rows, search, sector, producers, onlyInStock: false);

    /// <summary>
    /// As <see cref="ApplySector(IEnumerable{WarehouseStockRow}?, string?, string?, IReadOnlyDictionary{string, string}?)"/>,
    /// and when <paramref name="onlyInStock"/> is set, also drops rows that are not <see cref="InStock"/>.
    /// </summary>
    public static IReadOnlyList<WarehouseStockRow> ApplySector(
        IEnumerable<WarehouseStockRow>? rows,
        string? search,
        string? sector,
        IReadOnlyDictionary<string, string>? producers,
        bool onlyInStock)
    {
        var source = rows ?? Array.Empty<WarehouseStockRow>();
        return source.Where(row => (!onlyInStock || InStock(row))
                                   && NameMatches(row.Name, search)
                                   && SectorMatches(row, sector, producers))
            .ToList();
    }
}
