using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Colonies;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Logistics;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.People;

namespace Pulsar4X.Tests;

/// <summary>
/// Market price history on <see cref="TieredHistory{T}"/> (docs/plans/data-retention.md, next step 1): bounded growth,
/// the daily window every reader sees, the rollup, saves and saves from before the tiers.
/// </summary>
[TestFixture]
[NonParallelizable]
public class MarketHistoryRetentionTests
{
    static readonly string[] Goods = { "iron", "water" };

    [Test]
    public void ThirteenYears_GrowthIsBounded_RecentDaysAsBefore_NothingLost()
    {
        var game = BuildEarth();
        var office = Office(game);
        var start = office.StarSysDateTime.Date;
        // What the old 730-day list would hold: a copy of each day's bucket.
        var reference = Goods.ToDictionary(g => g, _ => new List<PriceBucket>());
        // Past 90 days + 104 weeks + 120 months, so every tier is in use.
        int totalDays = 13 * 365 + 3;
        if (!office.TryGetDataBlob<LogiBaseDB>(out var logiBaseDB)) throw new KeyNotFoundException(nameof(LogiBaseDB));
        var history = logiBaseDB.PriceHistory;

        for (int i = 0; i < totalDays; i++)
        {
            if (i > 0)
                AdvanceDays(office, 1);
            foreach (var good in Goods)
            {
                RecordDay(office, good, i);
                var today = history[good].Daily[^1];
                Assert.That(today.Day, Is.EqualTo(start.AddDays(i)));
                reference[good].Add(today.Copy());
                if (reference[good].Count > 730)
                    reference[good].RemoveAt(0);

                var tiers = history[good];
                Assert.That(tiers.Daily.Count, Is.LessThanOrEqualTo(HistoryRetention.DefaultDailyDays));
                Assert.That(tiers.Weekly.Count, Is.LessThanOrEqualTo(HistoryRetention.DefaultWeeklyWeeks));
                Assert.That(tiers.Monthly.Count, Is.LessThanOrEqualTo(HistoryRetention.DefaultMonthlyMonths));
                Assert.That(tiers.Yearly.Count, Is.LessThanOrEqualTo(HistoryRetention.DefaultYearlyYears));
            }
        }

        foreach (var good in Goods)
        {
            var tiers = history[good];
            Assert.That(tiers.Daily, Has.Count.EqualTo(HistoryRetention.DefaultDailyDays));
            Assert.That(tiers.Weekly, Has.Count.EqualTo(HistoryRetention.DefaultWeeklyWeeks));
            Assert.That(tiers.Monthly, Has.Count.EqualTo(HistoryRetention.DefaultMonthlyMonths));
            Assert.That(tiers.Yearly, Is.Not.Empty, "thirteen years reach the yearly tier");
            int buckets = tiers.Daily.Count + tiers.Weekly.Count + tiers.Monthly.Count + tiers.Yearly.Count;
            Assert.That(buckets, Is.LessThan(330), "about 90 + 104 + 120 + a few years, instead of 730 and growing");

            // Every reader of the daily tier sees what the 730-day list held for the last 90 days.
            var recent = reference[good].Skip(reference[good].Count - HistoryRetention.DefaultDailyDays).ToList();
            Assert.That(tiers.Daily.Select(Flat), Is.EqualTo(recent.Select(Flat)));
            var now = office.StarSysDateTime;
            var from = now.Date.AddDays(-MarketRotation.FillWindowDays);
            Assert.That(MarketRotation.RecentFills(office, good, now),
                Is.EqualTo(reference[good].Where(b => b.Day >= from).Sum(b => b.Volume)), "NPC rotation sees the same fills");

            // Nothing within 200 years is dropped: the days and the volume add up, and the extremes survive.
            var rolled = tiers.Yearly.Concat(tiers.Monthly).Concat(tiers.Weekly).ToList();
            Assert.That(rolled.Sum(r => r.Days) + tiers.Daily.Count, Is.EqualTo(totalDays));
            long volume = Enumerable.Range(0, totalDays).Sum(i => (long)UnitsOn(i));
            Assert.That(rolled.Sum(r => r.Value.Volume) + tiers.Daily.Sum(b => b.Volume), Is.EqualTo(volume));
            Assert.That(tiers.Yearly[0].Value.Day, Is.EqualTo(start));
            Assert.That(tiers.Yearly[0].Value.Open, Is.EqualTo(PriceOn(good, 0)));
            Assert.That(rolled.Max(r => r.Value.High), Is.EqualTo(Enumerable.Range(0, totalDays).Max(i => PriceOn(good, i))));
            Assert.That(rolled.Min(r => r.Value.Low), Is.EqualTo(Enumerable.Range(0, totalDays).Min(i => PriceOn(good, i))));
            // Week i's close is its last day's.
            var week = tiers.Weekly[^1];
            var lastDayOfWeek = week.Value.Day.AddDays(week.Days - 1);
            Assert.That(week.Value.Close, Is.EqualTo(PriceOn(good, (lastDayOfWeek - start).Days)));
        }
    }

    [Test]
    public void Rollup_QuoteOnlyDaysKeepTheTradedCandleAndTheLastRealQuote()
    {
        var day = new DateTime(2100, 3, 1);
        var traded = new PriceBucket { Day = day, Open = 5, High = 9, Low = 4, Close = 6, Volume = 10, Bid = 5, Ask = 7, Stock = 100 };
        var quoteOnly = new PriceBucket { Day = day.AddDays(1), Bid = 6, Ask = 8, Stock = 90 };
        var zero = new PriceBucket { Day = day.AddDays(2), Stock = 80 };
        var later = new PriceBucket { Day = day.AddDays(3), Open = 3, High = 11, Low = 2, Close = 10, Volume = 5, Bid = 9, Ask = 12, Stock = 70 };

        var rolled = PriceBucket.Rollup(PriceBucket.Rollup(PriceBucket.Rollup(quoteOnly, 1, traded, 1), 2, zero, 1), 3, later, 1);
        Assert.That(rolled.Day, Is.EqualTo(quoteOnly.Day));
        Assert.That((rolled.Open, rolled.High, rolled.Low, rolled.Close, rolled.Volume), Is.EqualTo((5m, 11m, 2m, 10m, 15L)));
        Assert.That((rolled.Bid, rolled.Ask, rolled.Stock), Is.EqualTo((9m, 12m, 70L)));

        var noTrades = PriceBucket.Rollup(quoteOnly, 1, zero, 1);
        Assert.That((noTrades.Open, noTrades.Close, noTrades.Volume), Is.EqualTo((0m, 0m, 0L)));
        Assert.That((noTrades.Bid, noTrades.Ask, noTrades.Stock), Is.EqualTo((6m, 8m, 80L)), "a 0/0 day keeps the last real quote");
        Assert.That(quoteOnly.Volume, Is.EqualTo(0), "the inputs are not changed");
    }

    [Test]
    public void SaveLoad_KeepsEveryTier_AndKeepsRolling()
    {
        var game = BuildEarth();
        var office = Office(game);
        int officeId = office.Id;
        for (int i = 0; i < 400; i++)
        {
            if (i > 0)
                AdvanceDays(office, 1);
            foreach (var good in Goods)
                RecordDay(office, good, i);
        }
        game.Settings.Retention.MarketPriceHistory.WeeklyWeeks = 20;
        if (!office.TryGetDataBlob<LogiBaseDB>(out var officeLogiBaseDB)) throw new KeyNotFoundException(nameof(LogiBaseDB));
        var before = officeLogiBaseDB.PriceHistory.ToDictionary(kv => kv.Key, kv => Tiers(kv.Value));
        Assert.That(before["iron"].Weekly, Is.Not.Empty);

        var loaded = Load(Game.Save(game));

        var loadedOffice = EntityById(loaded, officeId);
        if (!loadedOffice.TryGetDataBlob<LogiBaseDB>(out var loadedOfficeLogiBaseDB)) throw new KeyNotFoundException(nameof(LogiBaseDB));
        var after = loadedOfficeLogiBaseDB.PriceHistory;
        Assert.That(after.Keys, Is.EquivalentTo(Goods));
        foreach (var good in Goods)
        {
            var tiers = Tiers(after[good]);
            Assert.That(tiers.Daily, Is.EqualTo(before[good].Daily));
            Assert.That(tiers.Weekly, Is.EqualTo(before[good].Weekly.Skip(before[good].Weekly.Count - 20)),
                "the saved, lower weekly limit applies on load");
            Assert.That(tiers.Monthly, Is.Not.Empty);
        }
        Assert.That(loaded.Settings.Retention.MarketPriceHistory.WeeklyWeeks, Is.EqualTo(20));

        AdvanceDays(loadedOffice, 1);
        RecordDay(loadedOffice, "iron", 400);
        Assert.That(after["iron"].Daily, Has.Count.EqualTo(HistoryRetention.DefaultDailyDays));
        Assert.That(after["iron"].Daily[^1].Close, Is.EqualTo(PriceOn("iron", 400)));
        Assert.That(after["iron"].Weekly, Has.Count.LessThanOrEqualTo(20));
    }

    [Test]
    public void OldSave_DailyListsAndNoSettings_LoadIntoTheTiers()
    {
        var game = BuildEarth();
        var office = Office(game);
        int officeId = office.Id;
        // Record 400 daily buckets, as the old 730-day list would hold them.
        game.Settings.Retention.MarketPriceHistory.DailyDays = 1000;
        for (int i = 0; i < 400; i++)
        {
            if (i > 0)
                AdvanceDays(office, 1);
            foreach (var good in Goods)
                RecordDay(office, good, i);
        }
        if (!office.TryGetDataBlob<LogiBaseDB>(out var logiBaseDB)) throw new KeyNotFoundException(nameof(LogiBaseDB));
        var saved = logiBaseDB.PriceHistory.ToDictionary(kv => kv.Key, kv => kv.Value.Daily.Select(Flat).ToList());
        Assert.That(saved["iron"], Has.Count.EqualTo(400));

        // Rewrite the save the way an older build wrote it: "History" maps each good to its daily list; no retention settings.
        var root = JObject.Parse(Game.Save(game));
        var blob = root.Descendants().OfType<JObject>()
            .Single(o => ((string?)o["$type"])?.StartsWith("Pulsar4X.Logistics.LogiBaseDB,") == true
                         && o["PriceHistory"] is JObject p && p.Properties().Any(x => !x.Name.StartsWith("$")));
        var legacy = new JObject();
        foreach (var good in ((JObject)blob["PriceHistory"]!).Properties().Where(x => !x.Name.StartsWith("$")))
            legacy[good.Name] = good.Value["Daily"]!.DeepClone();
        blob["History"] = legacy;
        blob.Remove("PriceHistory");
        var settingsJson = root.Descendants().OfType<JObject>().Single(o => o["Retention"] is JObject && o["MasterSeed"] != null);
        settingsJson.Remove("Retention");

        var loaded = Load(root.ToString(Newtonsoft.Json.Formatting.None));

        Assert.That(loaded.Settings.Retention.MarketPriceHistory.DailyDays, Is.EqualTo(HistoryRetention.DefaultDailyDays));
        var loadedOffice = EntityById(loaded, officeId);
        if (!loadedOffice.TryGetDataBlob<LogiBaseDB>(out var logiBaseDB2)) throw new KeyNotFoundException(nameof(LogiBaseDB));
        var history = logiBaseDB2.PriceHistory;
        foreach (var good in Goods)
        {
            var tiers = history[good];
            Assert.That(tiers.Daily.Select(Flat), Is.EqualTo(saved[good].Skip(400 - HistoryRetention.DefaultDailyDays)),
                "the last 90 days are as they were");
            Assert.That(tiers.Weekly.Sum(w => w.Days), Is.EqualTo(400 - HistoryRetention.DefaultDailyDays), "older days are rolled up, not lost");
            Assert.That(tiers.Weekly.Sum(w => w.Value.Volume) + tiers.Daily.Sum(b => b.Volume),
                Is.EqualTo(Enumerable.Range(0, 400).Sum(i => (long)UnitsOn(i))));
        }

        // The migrated history saves in the new shape and loads the same.
        var resaved = Load(Game.Save(loaded));
        if (!EntityById(resaved, officeId).TryGetDataBlob<LogiBaseDB>(out var logiBaseDB3)) throw new KeyNotFoundException(nameof(LogiBaseDB));
        var again = logiBaseDB3.PriceHistory;
        Assert.That(Tiers(again["iron"]), Is.EqualTo(Tiers(history["iron"])));
    }

    // ---- helpers ----

    static decimal PriceOn(string good, int day) => 10 + day % 17 + (good == "iron" ? 0 : 3) + (day % 101 == 0 ? 40 : 0);

    static int UnitsOn(int day) => 1 + day % 5;

    /// <summary>A quote and a trade on day <paramref name="day"/> at the office's current date.</summary>
    static void RecordDay(Entity office, string good, int day)
    {
        decimal price = PriceOn(good, day);
        var listing = new MarketListing { CargoId = good, Bid = price - 1, Ask = price + 1, SellQuantity = 100 };
        MarketHistory.RecordQuote(office, listing);
        MarketHistory.RecordTrade(office, listing, price, UnitsOn(day));
    }

    /// <summary>The bucket as text. Decimals by value: a JSON round trip writes 14 as 14.0.</summary>
    static string Flat(PriceBucket b)
        => $"{b.Day:yyyy-MM-dd} {N(b.Open)} {N(b.High)} {N(b.Low)} {N(b.Close)} {b.Volume} {N(b.Bid)} {N(b.Ask)} {b.Stock}";

    static string N(decimal d) => d.ToString("0.##########", CultureInfo.InvariantCulture);

    sealed record TierText(List<string> Daily, List<string> Weekly, List<string> Monthly, List<string> Yearly)
    {
        public bool Equals(TierText? other) => other != null && Daily.SequenceEqual(other.Daily) && Weekly.SequenceEqual(other.Weekly)
            && Monthly.SequenceEqual(other.Monthly) && Yearly.SequenceEqual(other.Yearly);

        public override int GetHashCode() => Daily.Count;
    }

    static TierText Tiers(TieredHistory<PriceBucket> h) => new(
        h.Daily.Select(Flat).ToList(),
        h.Weekly.Select(r => r.Days + ":" + Flat(r.Value)).ToList(),
        h.Monthly.Select(r => r.Days + ":" + Flat(r.Value)).ToList(),
        h.Yearly.Select(r => r.Days + ":" + Flat(r.Value)).ToList());

    static void AdvanceDays(Entity office, int days)
    {
        var pulse = office.Manager!.ManagerSubpulses;
        var field = typeof(ManagerSubPulse).GetField("_systemLocalDateTime", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.That(field, Is.Not.Null);
        field!.SetValue(pulse, office.StarSysDateTime.AddDays(days));
    }

    static Entity Office(Game game)
    {
        var colony = game.Systems.Single(s => s.ID == "system-sol").GetAllEntitiesWithDataBlob<ColonyInfoDB>().First();
        if (!colony.HasDataBlob<LogiBaseDB>())
            colony.SetDataBlob(new LogiBaseDB { Capacity = 5 });
        if (!colony.TryGetDataBlob<LogiBaseDB>(out var colonyLogiBaseDB)) throw new KeyNotFoundException(nameof(LogiBaseDB));
        colonyLogiBaseDB.PriceHistory.Clear();
        return colony;
    }

    static Game Load(string json)
    {
        return Game.Load(json);
    }

    static Entity EntityById(Game game, int id)
    {
        Assert.That(game.Systems.Single(s => s.ID == "system-sol").TryGetEntityById(id, out var entity), Is.True);
        return entity!;
    }

    static Game BuildEarth()
    {
        var modLoader = new ModLoader();
        var store = new ModDataStore();
        modLoader.LoadModManifest("Data/basemod/modInfo.json", store);
        modLoader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);

        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        game.Settings.EnforceSingleThread = true;
        StarSystemFactory.LoadFromBlueprint(game, store.Systems["system-sol"]);

        var player = FactionFactory.CreateBasicFaction(game, "United Earth Corp", "UEC", 0);
        player.FactionOwnerID = player.Id;
        game.LocalHumanFactionId = player.Id;

        var sol = game.Systems.Single(s => s.ID == "system-sol");
        var species = SpeciesFactory.CreateFromBlueprint(sol, store.Species["species-human"]);
        species.FactionOwnerID = player.Id;

        var earth = NameLookup.GetFirstEntityWithName(sol, "Earth");
        ColonyFactory.CreateFromBlueprint(game, player, species, sol, earth, store.Colonies["colony-earth"]);
        return game;
    }
}
