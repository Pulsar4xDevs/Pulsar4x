using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulsar4X.Client;

/// <summary>
/// Client-side warehouse list filter: a case-insensitive name substring, and a category taken from
/// existing cargo groupings already on the row (<see cref="WarehouseStockRow.ItemKind"/> and
/// <see cref="WarehouseStockRow.TypeName"/>). No ImGui.
/// </summary>
public static class WarehouseStockFilter
{
    /// <summary>A blank search keeps every name. Otherwise the item name must contain the text, case-insensitive.</summary>
    public static bool NameMatches(string? name, string? search)
        => string.IsNullOrWhiteSpace(search)
           || (!string.IsNullOrEmpty(name) && name.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// A blank category keeps every row. Otherwise the row matches if its ItemKind or cargo TypeName
    /// equals the selected category.
    /// </summary>
    public static bool CategoryMatches(WarehouseStockRow row, string? category)
        => string.IsNullOrWhiteSpace(category)
           || string.Equals(row.ItemKind, category, StringComparison.OrdinalIgnoreCase)
           || string.Equals(row.TypeName, category, StringComparison.OrdinalIgnoreCase);

    /// <summary>Distinct ItemKind and TypeName values already present on the rows, sorted.</summary>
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
}
