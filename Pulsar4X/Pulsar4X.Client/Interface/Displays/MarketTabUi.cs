using System.Collections.Generic;
using System.Globalization;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>
/// Hover text and status helpers for the colony Market tab. No ImGui.
/// A ship buying from the market pays the listing's Ask, and one selling to it is paid the Bid
/// (<c>MarketExchangeAction</c>: BuyFromMarket uses Ask and SellQuantity, SellToMarket uses Bid and BuyQuantity).
/// </summary>
public static class MarketTabUi
{
    public const string BidTooltip =
        "Bid: the price per unit this market pays when it buys this good.\n"
        + "Ships selling the good here are paid the bid, up to the Buy qty.";

    public const string AskTooltip =
        "Ask: the price per unit this market charges when it sells this good.\n"
        + "Ships buying the good here pay the ask, up to the Sell qty.";

    public const string BuyerCantPayLabel = "Buyer can't pay";

    public const string BuyerCantPayTooltip =
        "Buyer lacks funds to pay this bid; matching offers cannot clear until the buyer has funds.";

    /// <summary>Hover text for a column header or facts box, by its id ("bid", "ask"); null for any other.</summary>
    public static string? Tooltip(string id)
    {
        if (id == "bid")
            return BidTooltip;
        if (id == "ask")
            return AskTooltip;
        return null;
    }

    /// <summary>Short warning label when an open bid cannot clear because the buyer lacks funds; null otherwise.</summary>
    public static string? BidStatusNote(MarketGoodView? good)
        => good is { BuyQuantity: > 0, BuyerCantPay: true } ? BuyerCantPayLabel : null;

    /// <summary>The listing as a sentence: "Sells up to 1,000 at $2.50 · buys up to 500 at $2.00 (buyer can't pay) · keeps 200".</summary>
    public static string ListingSummary(MarketGoodView good, CultureInfo? culture = null)
    {
        var c = culture ?? CultureInfo.CurrentCulture;
        var parts = new List<string>();
        if (good.SellQuantity > 0)
            parts.Add($"sells up to {good.SellQuantity.ToString("N0", c)} at {Stringify.Money(good.Ask, 2, c)}");
        if (good.BuyQuantity > 0)
        {
            string buy = $"buys up to {good.BuyQuantity.ToString("N0", c)} at {Stringify.Money(good.Bid, 2, c)}";
            if (good.BuyerCantPay)
                buy += " (buyer can't pay)";
            parts.Add(buy);
        }
        if (good.Reserve > 0)
            parts.Add($"keeps {good.Reserve.ToString("N0", c)}");
        if (parts.Count == 0)
            return "listed, neither buying nor selling";
        string text = string.Join(" · ", parts);
        return char.ToUpper(text[0], c) + text[1..];
    }
}
