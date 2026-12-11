namespace Pulsar4X.Api;

/// <summary>
/// A same-body trade-partner price snapshot for one colony. The Client asks for this on demand;
/// it is not pushed on the event stream.
/// <see cref="Unlocked"/> is false when no market head is seated or the head does not know Price intel
/// (Trade quality below 1.25). In that case <see cref="Goods"/> is empty and <see cref="Reason"/> explains the lock.
/// When unlocked, <see cref="Goods"/> holds only cargos this colony trades that have at least one
/// higher Bid or lower Ask at a same-body trade partner; it is empty when nothing beats this office.
/// Access errors (unknown colony, wrong faction) also return <see cref="Unlocked"/> false with a reason.
/// </summary>
public sealed record PriceIntelView(
    int ColonyId,
    bool Unlocked,
    IReadOnlyList<PriceIntelGood> Goods,
    string? Reason)
{
    public static PriceIntelView Locked(int colonyId, string reason) =>
        new(colonyId, false, Array.Empty<PriceIntelGood>(), reason);

    public static PriceIntelView Empty(int colonyId) =>
        new(colonyId, true, Array.Empty<PriceIntelGood>(), null);
}

/// <summary>
/// One cargo this colony lists. <see cref="HigherBids"/> are same-body trade partners whose Bid is
/// strictly above this office's Ask (they pay more than we ask). <see cref="LowerAsks"/> are partners
/// whose Ask is strictly below this office's Bid (they sell cheaper than we bid).
/// <see cref="Spread"/> on a bid quote is their Bid minus our Ask; on an ask quote it is our Bid minus their Ask.
/// </summary>
public sealed record PriceIntelGood(
    string CargoId,
    string Name,
    decimal? OurAsk,
    decimal? OurBid,
    IReadOnlyList<PriceIntelQuote> HigherBids,
    IReadOnlyList<PriceIntelQuote> LowerAsks);

/// <summary>One other office's better Bid or cheaper Ask for a cargo.</summary>
public sealed record PriceIntelQuote(
    int ColonyId,
    string ColonyName,
    int FactionId,
    string FactionName,
    decimal Price,
    long Quantity,
    decimal Spread);
