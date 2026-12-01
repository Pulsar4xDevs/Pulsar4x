using System;
using System.Collections.Generic;

namespace Pulsar4X.Client;

public readonly record struct CargoTypeCapacity(string TypeName, double Volume);

/// <summary>
/// Pure helpers for the ship designer: adding a component as a new row, available-component name search,
/// cargo-capacity grouping, installed-row reordering, and which stats-panel sections are worth showing.
/// </summary>
public static class ShipDesignUi
{
    public const int NameBufferSize = 128;

    public const string MoveRowTooltip = "Shift-click: move to top/bottom.";

    public static string DirtyName(string name, bool dirty)
        => dirty ? name + " *" : name;

    /// <summary>
    /// Moves the item at <paramref name="index"/> up or down. A one-step move swaps with the neighbour.
    /// A jump (<paramref name="toEnd"/>) sends it to the start (up) or end (down). Returns false when
    /// the index is already at that end, out of range, or the list has fewer than two items.
    /// </summary>
    public static bool MoveRow<T>(IList<T> list, int index, bool up, bool toEnd)
    {
        if (list == null) throw new ArgumentNullException(nameof(list));
        if (index < 0 || index >= list.Count)
            return false;
        int target = up
            ? (toEnd ? 0 : index - 1)
            : (toEnd ? list.Count - 1 : index + 1);
        if (target < 0 || target >= list.Count || target == index)
            return false;
        T item = list[index];
        list.RemoveAt(index);
        list.Insert(target, item);
        return true;
    }

    /// <summary>
    /// Appends a new installed-component row. A design already in the list is still added as a
    /// separate group, so two copies can sit in different places and change the ship's shape.
    /// </summary>
    public static void AddRow<T>(IList<(T design, int count)> list, T design, int count = 1)
    {
        if (list == null) throw new ArgumentNullException(nameof(list));
        list.Add((design, count));
    }

    public static bool NameMatches(string? name, string? search)
    {
        if (string.IsNullOrWhiteSpace(search))
            return true;
        if (string.IsNullOrEmpty(name))
            return false;
        return name.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<T> FilterByName<T>(IEnumerable<T> items, Func<T, string?> name, string? search)
    {
        if (items == null) throw new ArgumentNullException(nameof(items));
        if (name == null) throw new ArgumentNullException(nameof(name));
        if (string.IsNullOrWhiteSpace(search))
            return items as IReadOnlyList<T> ?? new List<T>(items);

        var matches = new List<T>();
        foreach (var item in items)
        {
            if (NameMatches(name(item), search))
                matches.Add(item);
        }
        return matches;
    }

    public static bool ShowWarp(bool hasWarpDrive) => hasWarpDrive;

    public static bool ShowNewtonian(bool hasEngine) => hasEngine;

    public static bool ShowFuel(bool hasFuelStorage) => hasFuelStorage;

    public static bool ShowPower(bool hasGenerationOrUse) => hasGenerationOrUse;

    public static bool ShowCargo(bool hasCargoCapacity) => hasCargoCapacity;

    /// <summary>
    /// Power is relevant when the design generates, stores, or draws power, or has solar collectors.
    /// Life-support draw counts, so a crew deficit is never hidden with the section.
    /// </summary>
    public static bool HasPowerStats(double generation, double storage, double lifeSupportDraw, double auxDraw, double solarArea)
        => generation > 0
           || storage > 0
           || lifeSupportDraw > 0
           || auxDraw > 0
           || solarArea > 0
           || double.IsNaN(solarArea);

    /// <summary>
    /// Groups cargo-store volumes by type name. Zero or negative volumes are omitted.
    /// Rows are sorted by type name. Unknown type ids fall back to the id itself.
    /// </summary>
    public static IReadOnlyList<CargoTypeCapacity> CapacitiesByType(
        IEnumerable<KeyValuePair<string, double>> stores,
        Func<string, string?> typeName)
    {
        if (stores == null) throw new ArgumentNullException(nameof(stores));
        if (typeName == null) throw new ArgumentNullException(nameof(typeName));

        var rows = new List<CargoTypeCapacity>();
        foreach (var store in stores)
        {
            if (store.Value <= 0)
                continue;
            var name = typeName(store.Key);
            if (string.IsNullOrWhiteSpace(name))
                name = store.Key;
            rows.Add(new CargoTypeCapacity(name, store.Value));
        }
        rows.Sort((a, b) => string.Compare(a.TypeName, b.TypeName, StringComparison.OrdinalIgnoreCase));
        return rows;
    }

    /// <summary>
    /// Fixed width for the x / ^ / v action buttons so they are not clipped when
    /// the Current Design pane is narrow.
    /// </summary>
    public static float ActionsColumnWidth(float buttonWidth, float itemSpacingX, float cellPaddingX)
        => buttonWidth * 3f + itemSpacingX * 2f + cellPaddingX * 2f;
}
