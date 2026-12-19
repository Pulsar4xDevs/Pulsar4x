namespace Pulsar4X.Client;

/// <summary>
/// Hover text for the colony Market tab. No ImGui.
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

    /// <summary>Hover text for a column header or facts box, by its id ("bid", "ask"); null for any other.</summary>
    public static string? Tooltip(string id)
    {
        if (id == "bid")
            return BidTooltip;
        if (id == "ask")
            return AskTooltip;
        return null;
    }
}
