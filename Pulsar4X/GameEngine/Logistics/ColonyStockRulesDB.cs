using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Datablobs;

namespace Pulsar4X.Logistics;

/// <summary>
/// One warehouse rule for one item at one colony: an industry range (IndustryMin &lt;= IndustryMax) and a market range
/// (MarketMin &lt;= MarketMax), independent of each other (either may sit inside, overlap or lie outside the other); any
/// bound unset (null). See <see cref="StockRules"/> for which side acts first. <see cref="Min"/> is the IndustryMin and <see cref="Max"/> the MarketMax; they keep their saved
/// names so older saves load unchanged (the two newer bounds load as null).
/// </summary>
public sealed class StockRule
{
    /// <summary>Cargo good or industry design id (the same id the warehouse and production use).</summary>
    [JsonProperty]
    public string CargoId { get; set; } = "";

    /// <summary>Make up to this many units: with the industry seat filled, production is queued toward it (a bloc's
    /// output and farms stop there). Not held back from sale: the market range is independent.</summary>
    [JsonProperty]
    public long? Min { get; set; }

    /// <summary>Sell if above this many units: with the market seat filled, stock above it is listed for sale.</summary>
    [JsonProperty]
    public long? Max { get; set; }

    /// <summary>Recycle if above this many units: with the industry seat filled, surplus components are recycled.</summary>
    [JsonProperty]
    public long? IndustryMax { get; set; }

    /// <summary>Buy if below this many units: with the market seat filled, the market bids for the shortfall.</summary>
    [JsonProperty]
    public long? MarketMin { get; set; }

    /// <summary>The same bound as <see cref="Min"/>.</summary>
    [JsonIgnore]
    public long? IndustryMin => Min;

    /// <summary>The same bound as <see cref="Max"/>.</summary>
    [JsonIgnore]
    public long? MarketMax => Max;

    /// <summary>
    /// When the managed market started bidding for this item without a break (null when it is not bidding). While the
    /// bid is younger than <see cref="StockRules.MarketFallbackDays"/> and the market goes first on the shortfall, the
    /// industry head waits for it. Older saves load it as null.
    /// </summary>
    [JsonProperty]
    public DateTime? BuySince { get; set; }

    /// <summary>When the managed market started offering this item for sale without a break (null when it is not). The mirror of <see cref="BuySince"/> for recycling.</summary>
    [JsonProperty]
    public DateTime? SellSince { get; set; }

    /// <summary>
    /// True when the colony administrator set this rule (an NPC starter rule, or the warehouse admin): the admin may
    /// adjust or drop it. A player edit (SetStockRange / SetStockRule) clears it, and the admin then never touches the
    /// rule. Older saves load false (player-set).
    /// </summary>
    [JsonProperty]
    public bool AdminSet { get; set; }

    public StockRule Copy() => new()
    {
        CargoId = CargoId, Min = Min, Max = Max, IndustryMax = IndustryMax, MarketMin = MarketMin,
        BuySince = BuySince, SellSince = SellSince, AdminSet = AdminSet,
    };
}

/// <summary>
/// A colony's warehouse stock rules, one Min/Max pair per item, keyed by cargo id. Applied by <see cref="StockRules"/>:
/// Min by the industry head, Max by the market head.
/// </summary>
public class ColonyStockRulesDB : BaseDataBlob
{
    [JsonProperty]
    public Dictionary<string, StockRule> Rules { get; private set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether the colony administrator manages the warehouse (sets and adjusts admin-set rules). Null = the default:
    /// on for NPC colonies, off for the player's. Older saves load null.
    /// </summary>
    [JsonProperty]
    public bool? AdminManages { get; set; }

    /// <summary>When the warehouse admin last ran (null = never). Older saves load null, so it runs on the next pass.</summary>
    [JsonProperty]
    public DateTime? LastAdminPass { get; set; }

    /// <summary>The administrator's recommendations as last worked out for the UI (<see cref="WarehouseAdmin.Cached"/>). Not saved.</summary>
    [JsonIgnore]
    internal Dictionary<string, WarehouseAdmin.Recommendation>? Recommendations;
    [JsonIgnore]
    internal DateTime RecommendationsDay;
    [JsonIgnore]
    internal int RecommendationsKey;

    public override object Clone()
    {
        var copy = new ColonyStockRulesDB { AdminManages = AdminManages, LastAdminPass = LastAdminPass };
        foreach (var (id, rule) in Rules)
            copy.Rules[id] = rule.Copy();
        return copy;
    }
}
