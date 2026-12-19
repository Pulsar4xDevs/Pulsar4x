using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Api;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;

namespace Pulsar4X.Logistics;

/// <summary>
/// Market book for a logistics office. Stock stays in <see cref="Pulsar4X.Storage.CargoStorageDB"/>.
/// Capacity is how many distinct cargo ids this office may list.
/// </summary>
public class LogiBaseDB : BaseDataBlob
{
    public int Capacity { get; internal set; }

    public Dictionary<string, MarketListing> Listings { get; internal set; } = new();

    /// <summary>
    /// Price buckets keyed by cargo id: one per day with a trade or quote for
    /// <see cref="Pulsar4X.Engine.DataRetentionSettings.MarketPriceHistory"/>'s daily tier, then weekly, monthly and
    /// yearly rollups (<see cref="MarketHistory"/>). Kept when a listing is removed. Empty on saves from before market history.
    /// </summary>
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public Dictionary<string, TieredHistory<PriceBucket>> PriceHistory { get; internal set; } = new();

    /// <summary>
    /// A save from before <see cref="PriceHistory"/> wrote each good's daily list (up to 730 days) as "History".
    /// It loads into the daily tier; <see cref="MarketHistory.AfterLoad"/> rolls the days past the daily tier up. Never written.
    /// </summary>
    [JsonProperty("History", NullValueHandling = NullValueHandling.Ignore)]
    private Dictionary<string, List<PriceBucket>>? LegacyHistory
    {
        get => null;
        set
        {
            if (value == null)
                return;
            PriceHistory ??= new Dictionary<string, TieredHistory<PriceBucket>>();
            foreach (var (id, days) in value)
                PriceHistory[id] = new TieredHistory<PriceBucket> { Daily = days ?? new List<PriceBucket>() };
        }
    }

    [JsonIgnore]
    internal int HistoryVersion;

    [JsonIgnore]
    internal MarketHistoryView? ProjectedHistory;

    [JsonIgnore]
    internal int ProjectedHistoryVersion;

    /// <summary>
    /// Intel for sale. Keyed by kind and subject. Does not count toward <see cref="Capacity"/>.
    /// </summary>
    public Dictionary<string, IntelListing> Intel { get; internal set; } = new();

    public LogiBaseDB()
    {
    }

    internal override void OnSetToEntity()
    {
    }

    private LogiBaseDB(LogiBaseDB db)
    {
        Capacity = db.Capacity;
        Listings = new Dictionary<string, MarketListing>();
        foreach (var (id, listing) in db.Listings)
            Listings[id] = listing.Copy();
        Intel = new Dictionary<string, IntelListing>(StringComparer.Ordinal);
        if (db.Intel != null)
        {
            foreach (var (id, row) in db.Intel)
                Intel[id] = row.Copy();
        }
        PriceHistory = new Dictionary<string, TieredHistory<PriceBucket>>();
        if (db.PriceHistory != null)
        {
            foreach (var (id, history) in db.PriceHistory)
            {
                var copy = new TieredHistory<PriceBucket>();
                if (history != null)
                {
                    if (history.Daily != null)
                    {
                        foreach (var bucket in history.Daily)
                        {
                            if (bucket != null)
                                copy.Daily.Add(bucket.Copy());
                        }
                    }
                    CopyRolled(history.Weekly, copy.Weekly);
                    CopyRolled(history.Monthly, copy.Monthly);
                    CopyRolled(history.Yearly, copy.Yearly);
                }
                PriceHistory[id] = copy;
            }
        }
    }

    static void CopyRolled(List<RolledSample<PriceBucket>>? from, List<RolledSample<PriceBucket>> to)
    {
        if (from == null)
            return;
        foreach (var sample in from)
        {
            if (sample?.Value != null)
                to.Add(new RolledSample<PriceBucket>(sample.Value.Copy(), sample.Days));
        }
    }

    public override object Clone()
    {
        return new LogiBaseDB(this);
    }
}
