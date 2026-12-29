using System;
using System.Collections.Generic;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>One warehouse row the sliders can edit: a stock rule, a cargo item, or both.</summary>
public readonly record struct WarehouseStockRow(
    string CargoId,
    string Name,
    long? Min,
    long? Max,
    long Stock,
    long Queued,
    bool HasRule)
{
    public long? MarketMin { get; init; }
    public long? IndustryMax { get; init; }
    public string ItemKind { get; init; } = "";
    /// <summary>Cargo type store name (General, Fuel, …) when the item is in a store.</summary>
    public string TypeName { get; init; } = "";
    public bool IsRecyclable { get; init; }
    public StockListingState ListingState { get; init; }
    public bool AdminSet { get; init; }
    /// <summary>The administrator can take this player-set rule back.</summary>
    public bool CanResetToAdmin { get; init; }
    /// <summary>The administrator's recommendation for a player-set rule; null when it would set none.</summary>
    public StockRecommendationView? Recommended { get; init; }
    /// <summary>Who makes the good on its own here; empty when nobody does.</summary>
    public string PassiveProducer { get; init; } = "";
    public bool PassivePaused { get; init; }
    public bool IsPassive => !string.IsNullOrEmpty(PassiveProducer);
    public long? MaxAllowedMin { get; init; }
    /// <summary>Mass of one unit in kg; exactly 1 means the figures are kilograms (compact kg/t/kt labels).</summary>
    public long MassPerUnitKg { get; init; }
    /// <summary>Prefab audit 1219: a prefab facility crate (packs as drop pods); the warehouse's Prefab filter keeps these.</summary>
    public bool IsPrefab { get; init; }
    /// <summary>One of the five colony population needs; the warehouse's Colony Needs filter keeps these.</summary>
    public bool IsColonyNeed { get; init; }
    /// <summary>Units the colony made of it last calendar month, as the industry head reports it (0 when none or no head).</summary>
    public long ProducedLastMonth { get; init; }
}

/// <summary>
/// Decision logic for warehouse stock sliders and the market auto-pricing banner. No ImGui.
/// Make is shown only with a filled industry seat (it is a production target, not held back from
/// sale). Sell is shown only with a filled market seat (the market sells above it).
/// </summary>
public static class WarehouseStockUi
{
    public const string MinHiddenHint =
        "Make is hidden: it is a production target (not a purchase) that isn't held back from sale, and it needs an industry head.";
    public const string MaxHiddenHint =
        "Sell above is hidden: the market lists stock above this for sale (a threshold, not a cap), which needs a market head.";
    public const string AutoPricingOffHint =
        "Auto-pricing is off without a market head. Auto-priced listings are withdrawn; only prices you set stay listed.";

    public const string ProducedHiddenHint =
        "An industry head would also report what the colony produced of each item last month.";
    public const string ProducedTooltip =
        "Reported by the industry head: units the colony's industry finished in the previous calendar month.";

    public static bool ShowMin(bool industrySeatFilled) => industrySeatFilled;

    /// <summary>The note under the Make hint when the industry seat is empty; null when it is filled.</summary>
    public static string? ProducedHint(bool industrySeatFilled)
        => industrySeatFilled ? null : ProducedHiddenHint;

    /// <summary>
    /// The row's "Produced last month" figure: only with the industry head seated, and only for an item the colony
    /// made (nothing is shown for 0, so goods it never makes stay uncluttered).
    /// </summary>
    public static string? ProducedLastMonthText(bool industrySeatFilled, long produced)
        => industrySeatFilled && produced > 0 ? "Produced last month: " + produced.ToString("N0") : null;

    public static bool ShowMax(bool marketSeatFilled) => marketSeatFilled;

    public static bool AutoPricingOn(bool marketSeatFilled) => marketSeatFilled;

    public static string? AutoPricingHint(bool marketSeatFilled)
        => marketSeatFilled ? null : AutoPricingOffHint;

    public static string? MinHint(bool industrySeatFilled)
        => industrySeatFilled ? null : MinHiddenHint;

    public static string? MaxHint(bool marketSeatFilled)
        => marketSeatFilled ? null : MaxHiddenHint;

    public static string StockQueuedText(long stock, long queued)
        => "Stock " + stock.ToString("N0") + "   Queued " + queued.ToString("N0");

    public static string MarketSlotsText(int used, int max)
        => "Market slots " + used.ToString("N0") + "/" + max.ToString("N0");

    public static string ListingMarker(StockListingState state)
        => state switch
        {
            StockListingState.Listed => "Listed",
            StockListingState.NoSlot => "No slot",
            StockListingState.NoHead => "No market head",
            StockListingState.Idle => "Idle",
            _ => state.ToString(),
        };

    public static string ListingTooltip(StockListingState state)
        => state switch
        {
            StockListingState.Listed => "This item has a market listing.",
            StockListingState.NoSlot => "This item has something to trade, but every market slot is taken by higher-ranked rows.",
            StockListingState.NoHead => "This item has a market bound, but no market head is seated, so the market does not act on it.",
            StockListingState.Idle => "Nothing to buy or sell right now (or the rule has no market bound): no listing, and no slot used.",
            _ => "",
        };

    /// <summary>
    /// The admin badge is shown when the engine still flags the rule as admin-set
    /// and the player has not edited the row this session (optimistic hide).
    /// </summary>
    public static bool ShowAdminBadge(bool adminSet, bool playerEdited)
        => adminSet && !playerEdited;

    public static bool HasRule(long? min, long? max) => min != null || max != null;

    public static bool HasRule(long? marketMin, long? industryMin, long? industryMax, long? marketMax)
        => marketMin != null || industryMin != null || industryMax != null || marketMax != null;

    /// <summary>
    /// Stock rules plus cargo items not already covered, ordered by name.
    /// Extra choices (for example market-addable goods) are included when their cargo id is new.
    /// </summary>
    public static IReadOnlyList<WarehouseStockRow> Rows(
        CargoStorageView? storage,
        IEnumerable<MarketGoodChoice>? extraChoices = null)
    {
        var byId = new Dictionary<string, WarehouseStockRow>(StringComparer.Ordinal);
        var kinds = new Dictionary<string, string>(StringComparer.Ordinal);
        if (storage != null)
        {
            foreach (var store in storage.Stores)
            {
                foreach (var item in store.Items)
                {
                    if (!string.IsNullOrEmpty(item.CargoId) && !string.IsNullOrEmpty(item.ItemKind))
                        kinds[item.CargoId] = item.ItemKind;
                }
            }
            foreach (var rule in storage.StockRules)
            {
                if (string.IsNullOrEmpty(rule.CargoId))
                    continue;
                kinds.TryGetValue(rule.CargoId, out var kind);
                byId[rule.CargoId] = new WarehouseStockRow(
                    rule.CargoId, rule.Name, rule.Min, rule.Max, rule.Stock, rule.Queued,
                    HasRule(rule.MarketMin, rule.IndustryMin, rule.IndustryMax, rule.MarketMax))
                {
                    MarketMin = rule.MarketMin,
                    IndustryMax = rule.IndustryMax,
                    ItemKind = kind ?? "",
                    TypeName = "",
                    IsRecyclable = rule.IsRecyclable,
                    IsColonyNeed = rule.IsColonyNeed,
                    ListingState = rule.ListingState,
                    AdminSet = rule.AdminSet,
                    CanResetToAdmin = rule.CanResetToAdmin,
                    Recommended = rule.Recommended,
                    PassiveProducer = rule.PassiveProducer ?? "",
                    PassivePaused = rule.PassivePaused,
                    MaxAllowedMin = rule.MaxAllowedMin,
                    MassPerUnitKg = rule.MassPerUnitKg,
                };
            }
            foreach (var store in storage.Stores)
            {
                foreach (var item in store.Items)
                {
                    string id = item.CargoId;
                    if (string.IsNullOrEmpty(id))
                        continue;
                    string typeName = store.TypeName ?? "";
                    if (byId.TryGetValue(id, out var existing))
                    {
                        if (string.IsNullOrEmpty(existing.TypeName) && typeName.Length > 0)
                            existing = existing with { TypeName = typeName };
                        byId[id] = existing with { IsPrefab = existing.IsPrefab || item.IsPrefab, IsColonyNeed = existing.IsColonyNeed || item.IsColonyNeed };
                        continue;
                    }
                    byId[id] = new WarehouseStockRow(id, item.Name, null, null, item.Units, 0, false)
                    {
                        ItemKind = item.ItemKind ?? "",
                        TypeName = typeName,
                        IsRecyclable = WarehouseRangeUi.CanRecycle(item.ItemKind),
                        MassPerUnitKg = (long)Math.Round(item.MassPerUnitKg),
                        IsPrefab = item.IsPrefab,
                        IsColonyNeed = item.IsColonyNeed,
                    };
                }
            }
        }
        if (extraChoices != null)
        {
            foreach (var choice in extraChoices)
            {
                if (string.IsNullOrEmpty(choice.CargoId) || byId.ContainsKey(choice.CargoId))
                    continue;
                byId[choice.CargoId] = new WarehouseStockRow(choice.CargoId, choice.Name, null, null, 0, 0, false)
                {
                    IsRecyclable = choice.IsRecyclable,
                };
            }
        }

        var rows = new List<WarehouseStockRow>(byId.Count);
        foreach (var found in byId.Values)
        {
            var row = found;
            if (storage != null && !row.IsPassive && storage.PassiveProducers != null && storage.PassiveProducers.TryGetValue(row.CargoId, out var producer))
                row = row with { PassiveProducer = producer };
            if (storage != null && storage.ProducedLastMonth.TryGetValue(row.CargoId, out long produced))
                rows.Add(row with { ProducedLastMonth = produced });
            else
                rows.Add(row);
        }
        rows.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.Ordinal));
        return rows;
    }

    /// <summary>
    /// Fraction of the axis at which a value sits on the right-end grow band.
    /// Dragging or a bound past this point extends the slider; values at or below it keep the axis.
    /// </summary>
    public const double GrowFromFraction = 0.9;

    /// <summary>
    /// Upper end of the sliders: at least 100, rounded up to a 1/2/5 × 10ⁿ step, never above
    /// <see cref="int.MaxValue"/>. Grows only when the highest figure sits past the last 10% of
    /// that axis, leaving about 10% of headroom on the right.
    /// </summary>
    public static int SliderCeiling(long stock, long queued, long? min, long? max, long? marketMin = null, long? industryMax = null)
    {
        long high = Highest(stock, queued, min, max, marketMin, industryMax);
        const int floor = 100;
        if (high <= 0)
            return floor;
        long hold = (long)(floor * GrowFromFraction);
        long target = high <= hold ? floor : (high * 10 + 8) / 9;
        return (int)Math.Min(int.MaxValue, NiceCeiling(target));
    }

    /// <summary>
    /// Axis used to display current values: the smallest 1/2/5 × 10ⁿ ceiling that holds them
    /// (at least 100). Unlike <see cref="SliderCeiling"/> this does not add 10% headroom, so a
    /// Sell of 195 that already fits on 200 is not remapped onto a 500 axis after release.
    /// Interactive growth in the last 10% still goes through <see cref="SliderCeiling"/> and
    /// <see cref="GrowOneStep"/>.
    /// </summary>
    public static int TightCeiling(long stock, long queued, long? min, long? max, long? marketMin = null, long? industryMax = null)
    {
        long high = Highest(stock, queued, min, max, marketMin, industryMax);
        const int floor = 100;
        if (high <= 0)
            return floor;
        return (int)Math.Min(int.MaxValue, NiceCeiling(Math.Max(high, floor)));
    }


    /// <summary>
    /// Axis used when laying out a row. Takes the larger of the stock/queued headroom
    /// ceiling (so an untouched 50,000-stock row still has a 100,000 axis and an unset
    /// Sell parks there) and <see cref="TightCeiling"/> of the set bounds (so a committed
    /// Sell of 195 stays on 200 instead of jumping to 500). Does not write bounds.
    /// </summary>
    public static int LayoutCeiling(long stock, long queued, long? min, long? max, long? marketMin = null, long? industryMax = null)
    {
        int stockAxis = SliderCeiling(stock, queued, null, null);
        int tight = TightCeiling(stock, queued, min, max, marketMin, industryMax);
        return Math.Max(stockAxis, tight);
    }

    static long Highest(long stock, long queued, long? min, long? max, long? marketMin, long? industryMax)
    {
        long high = 0;
        if (stock > high) high = stock;
        if (queued > high) high = queued;
        if (min is long minValue && minValue > high) high = minValue;
        if (max is long maxValue && maxValue > high) high = maxValue;
        if (marketMin is long buy && buy > high) high = buy;
        if (industryMax is long recycle && recycle > high) high = recycle;
        return high;
    }

    /// <summary>
    /// One bounded growth step from an existing axis: about 2×, rounded up to a 1/2/5 × 10ⁿ step.
    /// </summary>
    public static int GrowOneStep(int axisMax)
    {
        if (axisMax <= 0)
            return 100;
        long doubled = (long)axisMax * 2;
        if (doubled > int.MaxValue)
            return int.MaxValue;
        return (int)Math.Min(int.MaxValue, NiceCeiling(doubled));
    }

    static long NiceCeiling(long value)
    {
        if (value <= 100)
            return 100;
        long pow = 1;
        while (pow * 10 < value)
            pow *= 10;
        foreach (long step in new[] { 1L, 2L, 5L, 10L })
        {
            long n = step * pow;
            if (n >= value)
                return n;
        }
        return 10 * pow;
    }

    /// <summary>
    /// Legacy two-field path for IndustryMin (min) and MarketMax (max). The ranges are
    /// independent, so setting one never moves the other: Make may sit above Sell.
    /// Within-range order (MarketMin &lt;= MarketMax, IndustryMin &lt;= IndustryMax) is
    /// enforced by <c>WarehouseRangeUi.Drag</c>, not here.
    /// </summary>
    public static (long? min, long? max) WithMin(long? min, long? max, long? newMin)
        => (newMin, max);

    public static (long? min, long? max) WithMax(long? min, long? max, long? newMax)
        => (min, newMax);

    /// <summary>Both null clears the rule; otherwise it is set.</summary>
    public static GameCommand Command(int colonyId, string cargoId, long? min, long? max)
        => HasRule(min, max)
            ? new SetStockRuleCommand(colonyId, cargoId, min, max)
            : new ClearStockRuleCommand(colonyId, cargoId);

    public static string? RefusalMessage(CommandResult? result)
    {
        if (result == null || result.Accepted)
            return null;
        return string.IsNullOrEmpty(result.RejectionReason)
            ? "The command was refused."
            : result.RejectionReason;
    }
}
