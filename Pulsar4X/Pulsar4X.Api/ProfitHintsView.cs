namespace Pulsar4X.Api;

/// <summary>
/// The market head's Profit hints for one colony: goods this colony can make now that sell for more than they cost
/// to make. The Client asks for this on demand; it is not pushed on the event stream.
/// <see cref="Unlocked"/> is false when no market head is seated or the head does not know Profit hints
/// (Trade quality below 1.25). In that case <see cref="Hints"/> is empty and <see cref="Reason"/> explains the lock.
/// When unlocked, <see cref="Hints"/> holds at most the top few hints, best expected profit first; it is empty when
/// nothing producible has a positive margin. <see cref="Skipped"/> names producible goods with a buyer that could not
/// be costed (missing input prices or a recipe cycle).
/// Access errors (unknown colony, wrong faction) also return <see cref="Unlocked"/> false with a reason.
/// </summary>
public sealed record ProfitHintsView(
    int ColonyId,
    bool Unlocked,
    IReadOnlyList<ProfitHint> Hints,
    IReadOnlyList<string> Skipped,
    string? Reason)
{
    public static ProfitHintsView Locked(int colonyId, string reason) =>
        new(colonyId, false, Array.Empty<ProfitHint>(), Array.Empty<string>(), reason);

    public static ProfitHintsView Empty(int colonyId) =>
        new(colonyId, true, Array.Empty<ProfitHint>(), Array.Empty<string>(), null);
}

/// <summary>
/// One good worth making. <see cref="SellPrice"/> is the best same-body partner Bid (with <see cref="Demand"/> its buy
/// quantity), or this office's own Ask when no partner bids (<see cref="Demand"/> null). <see cref="UnitCost"/> is the
/// recipe cost at current market prices (inputs, energy, labour). <see cref="Margin"/> is SellPrice minus UnitCost;
/// <see cref="MarginPercent"/> is Margin over UnitCost, null when UnitCost is 0. <see cref="EstimatedRevenue"/> and
/// <see cref="EstimatedProfit"/> are for selling <see cref="Demand"/> units, null when the demand is unknown.
/// </summary>
public sealed record ProfitHint(
    string CargoId,
    string Name,
    decimal SellPrice,
    decimal UnitCost,
    decimal Margin,
    decimal? MarginPercent,
    long? Demand,
    decimal? EstimatedRevenue,
    decimal? EstimatedProfit,
    string Buyer);
