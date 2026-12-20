using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Pulsar4X.Engine;
using Pulsar4X.Industry;

namespace Pulsar4X.Logistics;

/// <summary>
/// How the market head scores a row for a listing slot inside its tier (tiers stay strict: rows with set prices, then
/// warehouse-ruled rows, then automatic pile rows). The score starts from the trade value (the larger of shortfall x bid
/// and surplus x ask) and is multiplied by:
/// <list type="bullet">
/// <item>fills: x<see cref="FillBonus"/> when the item traded in the last <see cref="FillWindowDays"/> days (the
/// office's price history), x<see cref="StalePenalty"/> when it has held a listing <see cref="StaleAfterDays"/> days
/// without a trade;</item>
/// <item>admin goals (colonies whose admin manages the warehouse): x<see cref="FuelWeight"/> for power-plant fuel,
/// x<see cref="InputWeight"/> for inputs of queued jobs;</item>
/// <item>waiting: a ruled row stuck without a slot gains +1 per <see cref="AgingDays"/> days waited, up to
/// x<see cref="MaxAging"/>;</item>
/// <item>holding: a row that has held its listing under <see cref="MinListingDays"/> days gets x<see cref="HoldMargin"/>,
/// so a challenger must beat it clearly.</item>
/// </list>
/// Each pass writes the breakdown to <see cref="MarketPolicyRow.SlotScore"/> (shown on the warehouse view and in
/// eviction logs).
/// </summary>
public static class MarketRotation
{
    public const int MinListingDays = 7;
    public const double HoldMargin = 1.25;
    public const int FillWindowDays = 30;
    public const double FillBonus = 1.25;
    public const int StaleAfterDays = 30;
    public const double StalePenalty = 0.5;
    public const double FuelWeight = 2.0;
    public const double InputWeight = 1.5;
    public const int AgingDays = 10;
    public const double MaxAging = 4.0;
    /// <summary>An NPC pile is offered only when its surplus is worth at least this many credits at the seed ask.</summary>
    public const decimal PileMinValue = 1_000m;

    /// <summary>The row's slot score and a readable breakdown, e.g. "value 1,200 x fills 1.25 x holding 1.25 = 1,875".</summary>
    internal static (double Score, string Note) Score(Entity colony, MarketPolicyRow row, string cargoId, decimal value,
        int tier, bool holder, DateTime now)
    {
        double score = (double)Math.Max(0m, value);
        var parts = new List<string> { "value " + N(score) };
        void Times(double factor, string why)
        {
            if (factor == 1.0)
                return;
            score *= factor;
            parts.Add($"{why} {factor.ToString("0.##", CultureInfo.InvariantCulture)}");
        }

        double listedDays = holder && row.ListedSince is DateTime since ? (now - since).TotalDays : 0;
        if (RecentFills(colony, cargoId, now) > 0)
            Times(FillBonus, "fills");
        else if (holder && listedDays >= StaleAfterDays)
            Times(StalePenalty, $"no fills in {StaleAfterDays} d");

        if (StockRules.AdminManagesWarehouse(colony))
        {
            if (Pulsar4X.Energy.ColonyPowerProcessor.FuelReserveUnits(colony, cargoId) > 0)
                Times(FuelWeight, "plant fuel");
            else if (JobInputs(colony, cargoId) > 0)
                Times(InputWeight, "construction input");
        }

        if (tier == 1 && row.NoSlotSince is DateTime waiting)
        {
            double days = Math.Max(0, (now - waiting).TotalDays);
            Times(Math.Min(MaxAging, 1 + days / AgingDays), $"waited {days:0} d");
        }

        if (holder && listedDays < MinListingDays)
            Times(HoldMargin, "holding");
        return (score, string.Join(" x ", parts) + " = " + N(score));
    }

    /// <summary>Units of the item traded on the office's listing in the last <see cref="FillWindowDays"/> days.</summary>
    internal static long RecentFills(Entity colony, string cargoId, DateTime now)
    {
        if (!colony.TryGetDataBlob<LogiBaseDB>(out var book) || book.PriceHistory == null
            || !book.PriceHistory.TryGetValue(cargoId, out var history) || history?.Daily == null)
            return 0;
        var from = now.Date.AddDays(-FillWindowDays);
        long volume = 0;
        foreach (var b in history.Daily)
            if (b.Day >= from)
                volume += b.Volume;
        return volume;
    }

    /// <summary>Units of the item the colony's queued jobs still need.</summary>
    internal static long JobInputs(Entity colony, string cargoId)
    {
        if (!colony.TryGetDataBlob<IndustryAbilityDB>(out var industry))
            return 0;
        long sum = 0;
        foreach (var line in industry.ProductionLines.Values)
            foreach (var job in line.Jobs)
                if (job.ResourcesRequiredRemaining != null && job.ResourcesRequiredRemaining.TryGetValue(cargoId, out var amount))
                    sum += amount;
        return sum;
    }

    static string N(double value) => Math.Round(value).ToString("#,0", CultureInfo.InvariantCulture);
}
