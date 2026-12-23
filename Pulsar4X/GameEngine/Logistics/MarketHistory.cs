using System;
using System.Collections.Generic;
using System.Text;
using Newtonsoft.Json;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Factions;

namespace Pulsar4X.Logistics;

/// <summary>
/// One day's prices at one office for one cargo id.
/// Open/High/Low/Close and Volume are from executed trades that day (meaningful when Volume is above 0).
/// Bid, Ask and Stock are the last quote recorded that day. A later 0/0 quote does not wipe a non-zero
/// Bid/Ask already recorded that day; a day that only ever saw 0/0 keeps 0/0.
/// A rolled-up bucket (weekly, monthly, yearly tier of <see cref="LogiBaseDB.PriceHistory"/>) is dated its first day
/// and aggregates its days the same way: Open first, High max, Low min, Close last (over traded days), Volume summed,
/// Bid/Ask the last non-zero quote, Stock last.
/// </summary>
public sealed class PriceBucket : IRollupSample<PriceBucket>
{
    public DateTime Day;
    public decimal Open, High, Low, Close;
    public long Volume;
    public decimal Bid, Ask;
    public long Stock;

    [JsonIgnore]
    public DateTime Date => Day;

    public static PriceBucket Rollup(PriceBucket older, int olderDays, PriceBucket newer, int newerDays)
    {
        var rolled = older.Copy();
        if (newer.Volume > 0)
        {
            if (older.Volume > 0)
            {
                rolled.High = Math.Max(older.High, newer.High);
                rolled.Low = Math.Min(older.Low, newer.Low);
            }
            else
            {
                rolled.Open = newer.Open;
                rolled.High = newer.High;
                rolled.Low = newer.Low;
            }
            rolled.Close = newer.Close;
        }
        rolled.Volume = older.Volume + newer.Volume;
        if (newer.Bid != 0 || newer.Ask != 0)
        {
            rolled.Bid = newer.Bid;
            rolled.Ask = newer.Ask;
        }
        rolled.Stock = newer.Stock;
        return rolled;
    }

    public PriceBucket Copy() => new()
    {
        Day = Day,
        Open = Open,
        High = High,
        Low = Low,
        Close = Close,
        Volume = Volume,
        Bid = Bid,
        Ask = Ask,
        Stock = Stock,
    };
}

/// <summary>
/// Per-office price history. One <see cref="TieredHistory{T}"/> per cargo id: daily buckets, oldest first, for
/// <see cref="DataRetentionSettings.MarketPriceHistory"/>'s daily tier (90 by default), then weekly, monthly and yearly rollups.
/// </summary>
public static class MarketHistory
{
    public const int SeedDays = 30;

    static readonly HistoryRetention DefaultLimits = new();

    /// <summary>The game's market history limits, or the defaults.</summary>
    internal static HistoryRetention LimitsFor(Game? game)
        => game?.Settings?.Retention?.MarketPriceHistory ?? DefaultLimits;

    /// <summary>
    /// After a load: rolls every office's days past the daily tier up into the coarser tiers. A save from before the
    /// tiers kept up to 730 daily buckets per good; this migrates them.
    /// </summary>
    public static void AfterLoad(Game game)
    {
        var limits = LimitsFor(game);
        foreach (var manager in game.GlobalManagerDictionary.Values)
        {
            foreach (var office in manager.GetAllEntitiesWithDataBlob<LogiBaseDB>())
            {
                if (!office.TryGetDataBlob<LogiBaseDB>(out var book)) throw new KeyNotFoundException(nameof(LogiBaseDB));
                book.PriceHistory ??= new Dictionary<string, TieredHistory<PriceBucket>>();
                foreach (var history in book.PriceHistory.Values)
                    history?.Trim(limits);
                book.HistoryVersion++;
            }
        }
    }

    /// <summary>
    /// New-game flavor only. Called from <see cref="Game.PostNewGameInitialization"/>.
    /// Writes <see cref="SeedDays"/> of deterministic daily candles per priced cargo so the Market tab
    /// is not empty on day one. Deterministic per MasterSeed, office, and cargo. Idempotent: a cargo
    /// that already has a bucket before the current day is left unchanged.
    /// </summary>
    public static void SeedPriorDays(Entity office)
    {
        if (office == null || office.Manager == null || office.Manager.Game == null)
            return;
        if (!office.TryGetDataBlob<LogiBaseDB>(out var book))
            return;

        book.PriceHistory ??= new Dictionary<string, TieredHistory<PriceBucket>>();
        DateTime startDate = office.StarSysDateTime.Date;
        var game = office.Manager.Game;

        office.TryGetDataBlob<ColonyMarketPolicyDB>(out var policy);

        var cargoIds = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var kv in book.Listings)
        {
            if (!string.IsNullOrEmpty(kv.Key))
                cargoIds.Add(kv.Key);
            if (kv.Value != null && !string.IsNullOrEmpty(kv.Value.CargoId))
                cargoIds.Add(kv.Value.CargoId);
        }
        if (policy != null)
        {
            foreach (var kv in policy.Rows)
            {
                if (!string.IsNullOrEmpty(kv.Key))
                    cargoIds.Add(kv.Key);
                if (kv.Value != null && !string.IsNullOrEmpty(kv.Value.CargoId))
                    cargoIds.Add(kv.Value.CargoId);
            }
        }

        bool wrote = false;
        foreach (var cargoId in cargoIds)
        {
            book.Listings.TryGetValue(cargoId, out var listing);
            if (listing != null && listing.Relocation)
                continue;

            decimal bid = 0;
            decimal ask = 0;
            if (listing != null && (listing.Bid != 0 || listing.Ask != 0))
            {
                bid = listing.Bid;
                ask = listing.Ask;
            }
            else if (policy != null
                     && policy.Rows.TryGetValue(cargoId, out var row)
                     && row != null
                     && (row.Bid != 0 || row.Ask != 0))
            {
                bid = row.Bid;
                ask = row.Ask;
            }
            else
                continue;

            if (book.PriceHistory.TryGetValue(cargoId, out var existingHistory) && existingHistory?.Daily != null)
            {
                var existing = existingHistory.Daily;
                bool alreadySeeded = existingHistory.Weekly?.Count > 0 || existingHistory.Monthly?.Count > 0
                    || existingHistory.Yearly?.Count > 0;
                for (int i = 0; i < existing.Count && !alreadySeeded; i++)
                {
                    if (existing[i] != null && existing[i].Day.Date < startDate)
                    {
                        alreadySeeded = true;
                        break;
                    }
                }
                if (alreadySeeded)
                    continue;
            }

            decimal anchor = (bid > 0 && ask > 0) ? (bid + ask) / 2 : (bid > 0 ? bid : ask);
            int seed = SeedFor(game.Settings.MasterSeed, office.Id, cargoId);
            var rng = new Pcg32Random(SeedTree.Mix(unchecked((ulong)(uint)seed)));
            long stock = StockOf(office, cargoId);

            double A = (double)anchor;
            double lo = Math.Max(0.01, 0.7 * A);
            double hi = 1.3 * A;

            var raw = new double[SeedDays];
            raw[0] = ClampRange(A * (1 + 0.03 * Gauss(rng)), lo, hi);
            for (int i = 1; i < SeedDays; i++)
                raw[i] = ClampRange(raw[i - 1] + 0.25 * (A - raw[i - 1]) + A * 0.04 * Gauss(rng), lo, hi);

            double drift = A - raw[SeedDays - 1];
            var close = new decimal[SeedDays];
            for (int i = 0; i < SeedDays; i++)
                close[i] = Round2(ClampRange(raw[i] + drift * (i + 1) / 30.0, lo, hi));
            close[SeedDays - 1] = Math.Round(anchor, 2, MidpointRounding.AwayFromZero);

            var open = new decimal[SeedDays];
            open[0] = Round2(ClampRange(A * (1 + 0.01 * Gauss(rng)), lo, hi));
            for (int i = 1; i < SeedDays; i++)
                open[i] = close[i - 1];

            var seeded = new List<PriceBucket>(SeedDays);
            for (int i = 0; i < SeedDays; i++)
            {
                decimal high = Round2(Math.Max((double)open[i], (double)close[i]) + A * 0.015 * rng.NextDouble());
                decimal low = Round2(Math.Min((double)open[i], (double)close[i]) - A * 0.015 * rng.NextDouble());
                high = Math.Max(high, Math.Max(open[i], close[i]));
                low = Math.Min(low, Math.Min(open[i], close[i]));
                if (low < 0.01m)
                    low = 0.01m;

                long volume = rng.Next(20, 201);

                decimal bucketBid;
                decimal bucketAsk;
                if (bid > 0 && ask > 0)
                {
                    bucketAsk = Math.Max(0.01m, Math.Round(close[i] * (ask / anchor), 2, MidpointRounding.AwayFromZero));
                    bucketBid = Math.Max(0.01m, Math.Round(close[i] * (bid / anchor), 2, MidpointRounding.AwayFromZero));
                }
                else if (ask > 0)
                {
                    bucketAsk = close[i];
                    bucketBid = 0;
                }
                else
                {
                    bucketBid = close[i];
                    bucketAsk = 0;
                }

                seeded.Add(new PriceBucket
                {
                    Day = startDate.AddDays(-SeedDays + i),
                    Open = open[i],
                    High = high,
                    Low = low,
                    Close = close[i],
                    Volume = volume,
                    Bid = bucketBid,
                    Ask = bucketAsk,
                    Stock = stock,
                });
            }

            var history = HistoryOf(book, cargoId);
            history.Daily.InsertRange(0, seeded);
            history.Trim(LimitsFor(game));
            wrote = true;
        }

        if (wrote)
            book.HistoryVersion++;
    }

    /// <summary>
    /// Record an executed trade at <paramref name="price"/> for <paramref name="units"/> of the listing.
    /// No-op when units are not positive, the listing is missing or a relocation, or the office has no book.
    /// </summary>
    public static void RecordTrade(Entity office, MarketListing listing, decimal price, long units)
    {
        if (office == null || office.Manager == null || listing == null || listing.Relocation || units <= 0)
            return;
        if (string.IsNullOrEmpty(listing.CargoId))
            return;
        if (!office.TryGetDataBlob<LogiBaseDB>(out var book))
            return;

        var bucket = BucketForToday(book, listing.CargoId, office.StarSysDateTime.Date, LimitsFor(office.Manager.Game));
        if (bucket == null)
            return;

        if (bucket.Volume == 0)
        {
            bucket.Open = price;
            bucket.High = price;
            bucket.Low = price;
            bucket.Close = price;
        }
        else
        {
            if (price > bucket.High)
                bucket.High = price;
            if (price < bucket.Low)
                bucket.Low = price;
            bucket.Close = price;
        }
        bucket.Volume += units;
        KeepQuote(bucket, listing);
        bucket.Stock = StockOf(office, listing.CargoId);
        book.HistoryVersion++;
    }

    /// <summary>
    /// Record the listing's current Bid/Ask/Stock on today's bucket. Does not touch OHLC or Volume.
    /// No-op for a relocation listing or an office with no book.
    /// </summary>
    public static void RecordQuote(Entity office, MarketListing listing)
    {
        if (office == null || office.Manager == null || listing == null || listing.Relocation)
            return;
        if (string.IsNullOrEmpty(listing.CargoId))
            return;
        if (!office.TryGetDataBlob<LogiBaseDB>(out var book))
            return;

        var bucket = BucketForToday(book, listing.CargoId, office.StarSysDateTime.Date, LimitsFor(office.Manager.Game));
        if (bucket == null)
            return;

        KeepQuote(bucket, listing);
        bucket.Stock = StockOf(office, listing.CargoId);
        book.HistoryVersion++;
    }

    /// <summary>
    /// Takes the listing's Bid/Ask, except that a 0/0 listing does not replace a non-zero Bid/Ask the day
    /// already has (from an earlier quote or trade). A one-sided listing (only Bid or only Ask) is a real quote.
    /// </summary>
    static void KeepQuote(PriceBucket bucket, MarketListing listing)
    {
        if (listing.Bid == 0 && listing.Ask == 0 && (bucket.Bid != 0 || bucket.Ask != 0))
            return;
        bucket.Bid = listing.Bid;
        bucket.Ask = listing.Ask;
    }

    /// <summary>The good's history, created when missing (a save that wrote null loads as null; treat it as empty).</summary>
    static TieredHistory<PriceBucket> HistoryOf(LogiBaseDB book, string cargoId)
    {
        book.PriceHistory ??= new Dictionary<string, TieredHistory<PriceBucket>>();
        if (!book.PriceHistory.TryGetValue(cargoId, out var history) || history == null)
        {
            history = new TieredHistory<PriceBucket>();
            book.PriceHistory[cargoId] = history;
        }
        history.Daily ??= new List<PriceBucket>();
        return history;
    }

    /// <summary>
    /// Today's bucket in the daily tier, added when missing. Adding a day rolls the days past
    /// <paramref name="limits"/>' daily tier up into the coarser tiers.
    /// </summary>
    static PriceBucket? BucketForToday(LogiBaseDB book, string cargoId, DateTime today, HistoryRetention limits)
    {
        today = today.Date;
        var history = HistoryOf(book, cargoId);
        var days = history.Daily;

        if (days.Count == 0)
        {
            var created = new PriceBucket { Day = today };
            days.Add(created);
            return created;
        }

        DateTime lastDay = days[days.Count - 1].Day.Date;
        if (lastDay == today)
            return days[days.Count - 1];
        if (today > lastDay)
        {
            var created = new PriceBucket { Day = today };
            days.Add(created);
            history.Trim(limits);
            // A daily tier of 0 rolls the new bucket away at once; nothing is recorded then.
            return days.Count > 0 && days[days.Count - 1] == created ? created : null;
        }

        for (int i = 0; i < days.Count; i++)
        {
            if (days[i].Day.Date == today)
                return days[i];
        }
        return null;
    }

    static long StockOf(Entity office, string cargoId)
    {
        var game = office.Manager?.Game;
        if (game == null || !game.Factions.TryGetValue(office.FactionOwnerID, out var faction))
            return 0;
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var owner) || owner == null)
            return 0;
        if (!owner.Data.CargoGoods.Contains(cargoId))
            return 0;
        var cargo = owner.Data.CargoGoods.GetAny(cargoId);
        if (cargo == null)
            return 0;
        return MarketBook.Stock(office, cargo);
    }

    internal static int SeedFor(int masterSeed, int officeId, string cargoId)
    {
        unchecked
        {
            ulong h = 14695981039346656037UL;
            const ulong prime = 1099511628211UL;
            h = (h ^ (byte)(masterSeed >> 0)) * prime;
            h = (h ^ (byte)(masterSeed >> 8)) * prime;
            h = (h ^ (byte)(masterSeed >> 16)) * prime;
            h = (h ^ (byte)(masterSeed >> 24)) * prime;
            h = (h ^ (byte)(officeId >> 0)) * prime;
            h = (h ^ (byte)(officeId >> 8)) * prime;
            h = (h ^ (byte)(officeId >> 16)) * prime;
            h = (h ^ (byte)(officeId >> 24)) * prime;
            byte[] bytes = Encoding.UTF8.GetBytes(cargoId);
            for (int i = 0; i < bytes.Length; i++)
                h = (h ^ bytes[i]) * prime;
            return (int)(h ^ (h >> 32));
        }
    }

    static double Gauss(System.Random rng)
        => rng.NextDouble() + rng.NextDouble() + rng.NextDouble() - 1.5;

    static double ClampRange(double x, double lo, double hi)
        => Math.Min(hi, Math.Max(lo, x));

    static decimal Round2(double x)
        => Math.Round((decimal)x, 2, MidpointRounding.AwayFromZero);
}
