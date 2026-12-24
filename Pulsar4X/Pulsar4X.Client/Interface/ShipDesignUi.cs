using System;
using System.Collections.Generic;

namespace Pulsar4X.Client;

public readonly record struct CargoTypeCapacity(string TypeName, double Volume);

public enum StatSection { Mass, Crew, Propulsion, Warp, Power, Cargo, Jump, Station }

public readonly record struct StatSectionRows(StatSection Section, int Rows);

public readonly record struct PowerSummary(double Output, double Draw, bool Deficit, bool SolarUnknown);

/// <summary>Life support with every crew bunk and passenger berth full: the people and their draw, kW.</summary>
public readonly record struct FullLifeSupport(int Crew, long Passengers, double Draw_kW)
{
    public long People => Crew + Passengers;
}

/// <summary>
/// Pure helpers for the ship designer: adding a component as a new row, available-component name search,
/// cargo-capacity grouping, installed-row reordering, and which stats-panel sections are worth showing.
/// </summary>
public static class ShipDesignUi
{
    public const int NameBufferSize = 128;

    public const string MoveRowTooltip = "Shift-click: move to top/bottom. Or drag the name; the line shows where it goes.";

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
    /// Drag-and-drop move: the item at <paramref name="from"/> ends up at index <paramref name="to"/>, the
    /// row it was dropped on, and the rows between shift by one. Returns false when either index is out of
    /// range or they are equal.
    /// </summary>
    public static bool MoveItem<T>(IList<T> list, int from, int to)
    {
        if (list == null) throw new ArgumentNullException(nameof(list));
        if (from < 0 || from >= list.Count || to < 0 || to >= list.Count || from == to)
            return false;
        T item = list[from];
        list.RemoveAt(from);
        list.Insert(to, item);
        return true;
    }

    /// <summary>
    /// Where a dragged row ends up when it is dropped on row <paramref name="target"/> with the insertion line
    /// above that row, or below it when <paramref name="below"/>. The line marks a gap in the list as drawn; the
    /// result is the index for <see cref="MoveItem{T}"/> once the row has left its old place, so a row moved
    /// downwards lands one less than the gap. Equal to <paramref name="from"/> when the line is next to the
    /// dragged row itself (nothing moves).
    /// </summary>
    public static int DropIndex(int from, int target, bool below)
    {
        int gap = below ? target + 1 : target;
        return gap > from ? gap - 1 : gap;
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

    /// <summary>
    /// ADA-340: lowers row <paramref name="index"/>'s count by <paramref name="by"/>; a row brought to 0 is taken out of the list, so
    /// the list never shows a ghost row of 0 beside the part's other rows. True when the row was removed.
    /// </summary>
    public static bool LowerCount<T>(IList<(T design, int count)> list, int index, int by)
    {
        if (list == null) throw new ArgumentNullException(nameof(list));
        if (index < 0 || index >= list.Count)
            return false;
        var (design, count) = list[index];
        int left = Math.Max(0, count - Math.Max(0, by));
        if (left > 0)
        {
            list[index] = (design, left);
            return false;
        }
        list.RemoveAt(index);
        return true;
    }

    /// <summary>ADA-340: takes every row with a count of 0 or less out of the list (a design saved with one). True when any was.</summary>
    public static bool RemoveEmptyRows<T>(List<(T design, int count)> list)
    {
        if (list == null) throw new ArgumentNullException(nameof(list));
        return list.RemoveAll(r => r.count <= 0) > 0;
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
    /// The cargo stores without the engine fuel's store type, which the Propulsion section already shows as
    /// the fuel row. A null or empty <paramref name="fuelTypeId"/> keeps every store.
    /// </summary>
    public static IEnumerable<KeyValuePair<string, double>> WithoutFuelStore(
        IEnumerable<KeyValuePair<string, double>> stores, string? fuelTypeId)
    {
        if (stores == null) throw new ArgumentNullException(nameof(stores));
        foreach (var store in stores)
        {
            if (string.IsNullOrEmpty(fuelTypeId) || store.Key != fuelTypeId)
                yield return store;
        }
    }

    /// <summary>
    /// The statistics sections to show, in display order, with their row counts (not counting the section
    /// header). The counts must match the rows the designer draws for each section.
    /// </summary>
    public static IReadOnlyList<StatSectionRows> StatSections(bool hasEngine, bool hasFuel, bool hasWarp,
        bool hasPower, int cargoTypeRows, bool hasJump = false, bool station = false)
    {
        var sections = new List<StatSectionRows>
        {
            new(StatSection.Mass, 1),  // Mass
            new(StatSection.Crew, 2),  // Crew / Bunks, Officer slots
        };
        if (station)
            sections.Insert(1, new(StatSection.Station, 5)); // Structure, Industry load, Drydock slip, Zero-G lines, Transfer bays
        if (ShowNewtonian(hasEngine))
            sections.Add(new(StatSection.Propulsion, ShowFuel(hasFuel) ? 3 : 2)); // Thrust to Mass, Delta V, Fuel
        if (ShowWarp(hasWarp))
            sections.Add(new(StatSection.Warp, 2));  // Max warp speed, Bubble Sustain
        if (hasJump)
            sections.Add(new(StatSection.Jump, 3));  // Max hull mass, Jump energy per tonne, Energy per jump
        if (ShowPower(hasPower))
            sections.Add(new(StatSection.Power, 4)); // Output, Draw, Life support at full load, Storage
        if (ShowCargo(cargoTypeRows > 0))
            sections.Add(new(StatSection.Cargo, cargoTypeRows + 1)); // one per type, Transfer Rate
        return sections;
    }

    /// <summary>
    /// How many leading sections go in the left half of the two-column statistics band. Each section is
    /// its rows plus a header row. Picks the split with the shortest taller half; on a tie, the left half
    /// gets more.
    /// </summary>
    public static int SplitSections(IReadOnlyList<StatSectionRows> sections)
    {
        if (sections == null) throw new ArgumentNullException(nameof(sections));
        int total = 0;
        foreach (var s in sections)
            total += s.Rows + 1;

        int best = 0;
        int bestTaller = total;
        int left = 0;
        for (int i = 0; i < sections.Count; i++)
        {
            left += sections[i].Rows + 1;
            int taller = Math.Max(left, total - left);
            if (taller <= bestTaller)
            {
                best = i + 1;
                bestTaller = taller;
            }
        }
        return best;
    }

    /// <summary>The number of rows in the taller half once the sections are split by <see cref="SplitSections"/>.</summary>
    public static int TallerHalfRows(IReadOnlyList<StatSectionRows> sections)
    {
        int split = SplitSections(sections);
        int left = 0, right = 0;
        for (int i = 0; i < sections.Count; i++)
        {
            if (i < split)
                left += sections[i].Rows + 1;
            else
                right += sections[i].Rows + 1;
        }
        return Math.Max(left, right);
    }

    /// <summary>
    /// Height of the ship image band across the bottom of the designer: the chrome (Show Pic line and padding) plus
    /// the image scaled to the band's inner width, capped at <paramref name="maxHeight"/> (the image then scales to
    /// fit the height). With no image (hidden or not built: zero size) the band is just the chrome.
    /// </summary>
    public static float ImageBandHeight(float innerWidth, int imageWidth, int imageHeight, float chrome, float maxHeight)
    {
        if (imageWidth <= 0 || imageHeight <= 0 || innerWidth <= 0)
            return chrome;
        float wanted = chrome + innerWidth * imageHeight / imageWidth;
        return Math.Max(chrome, Math.Min(wanted, maxHeight));
    }

    /// <summary>
    /// The Power section's figures. Output is generator output plus, when the collectors can be measured, their
    /// output 1 AU from the reference star. A deficit is only claimed when the solar part is known or there are
    /// no collectors; with unmeasurable collectors <see cref="PowerSummary.SolarUnknown"/> is set instead.
    /// </summary>
    public static PowerSummary SummarisePower(double generation, double solarArea, double solarAt1AU,
        double lifeSupportDraw, double componentDraw)
    {
        bool solarFitted = solarArea > 0 || double.IsNaN(solarArea);
        bool solarKnown = solarArea > 0 && double.IsFinite(solarAt1AU);
        double output = generation + (solarKnown ? solarAt1AU : 0);
        double draw = lifeSupportDraw + componentDraw;
        bool deficit = draw > output && (!solarFitted || solarKnown);
        return new PowerSummary(output, draw, deficit, solarFitted && !solarKnown);
    }

    /// <summary>
    /// The life-support load when the ship is full: <paramref name="crewCapacity"/> people (the crew the bunks hold and the
    /// captain) plus a passenger in every berth of <paramref name="passengerVolume"/> m³ of passenger quarters, at
    /// <paramref name="kWPerPerson"/> each. A ship books life support for crew and passengers alike (ShipCrew.RefreshLifeSupport).
    /// </summary>
    public static FullLifeSupport FullLifeSupportLoad(int crewCapacity, double passengerVolume, double volumePerPerson, double kWPerPerson)
    {
        long passengers = passengerVolume > 0 && volumePerPerson > 0 ? (long)(passengerVolume / volumePerPerson) : 0;
        int crew = Math.Max(0, crewCapacity);
        return new FullLifeSupport(crew, passengers, (crew + passengers) * kWPerPerson);
    }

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
