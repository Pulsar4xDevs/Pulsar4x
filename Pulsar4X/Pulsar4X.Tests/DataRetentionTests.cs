using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Colonies;
using Pulsar4X.DataStructures;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.People;

namespace Pulsar4X.Tests;

/// <summary>Backlog item 10 (docs/plans/data-retention.md): the tiered history buffer, event-log retention, their settings and saves.</summary>
[TestFixture]
public class DataRetentionTests
{
    /// <summary>A test series with one field per aggregate kind.</summary>
    sealed record Sample(DateTime Date, double Mean, double Last, double Sum, double Min, double Max) : IRollupSample<Sample>
    {
        public static Sample Of(DateTime day, double v) => new(day, v, v, v, v, v);

        public static Sample Rollup(Sample older, int olderDays, Sample newer, int newerDays) => new(
            older.Date,
            (older.Mean * olderDays + newer.Mean * newerDays) / (olderDays + newerDays),
            newer.Last,
            older.Sum + newer.Sum,
            Math.Min(older.Min, newer.Min),
            Math.Max(older.Max, newer.Max));
    }

    static double ValueOf(int dayIndex) => Math.Sin(dayIndex * 0.37) * 100 + dayIndex % 11;

    // ---- tiered history ----

    [Test]
    public void TieredHistory_NeverExceedsItsTiers_OverTenYearsOfDays()
    {
        var limits = new HistoryRetention { DailyDays = 30, WeeklyWeeks = 8, MonthlyMonths = 6, YearlyYears = 3 };
        var history = new TieredHistory<Sample>();
        var day0 = new DateTime(2100, 1, 1);
        for (int i = 0; i < 3653; i++)
        {
            history.Daily.Add(Sample.Of(day0.AddDays(i), ValueOf(i)));
            history.Trim(limits);
            Assert.That(history.Daily.Count, Is.LessThanOrEqualTo(30));
            Assert.That(history.Weekly.Count, Is.LessThanOrEqualTo(8));
            Assert.That(history.Monthly.Count, Is.LessThanOrEqualTo(6));
            Assert.That(history.Yearly.Count, Is.LessThanOrEqualTo(3));
        }
        Assert.That(history.Daily, Has.Count.EqualTo(30));
        Assert.That(history.Weekly, Has.Count.EqualTo(8));
        Assert.That(history.Monthly, Has.Count.EqualTo(6));
        Assert.That(history.Yearly, Has.Count.EqualTo(3));
        Assert.That(history.Daily[^1].Date, Is.EqualTo(day0.AddDays(3652)));
    }

    [Test]
    public void TieredHistory_RolledSamplesMatchTheDaysTheyCover()
    {
        var limits = new HistoryRetention { DailyDays = 20, WeeklyWeeks = 10, MonthlyMonths = 14, YearlyYears = 50 };
        var history = new TieredHistory<Sample>();
        var day0 = new DateTime(2100, 3, 17);
        const int days = 1500;
        for (int i = 0; i < days; i++)
        {
            history.Daily.Add(Sample.Of(day0.AddDays(i), ValueOf(i)));
            history.Trim(limits);
        }

        // Oldest first and with no gap: yearly, monthly, weekly, then daily, covering every day once.
        var spans = history.Yearly.Concat(history.Monthly).Concat(history.Weekly)
            .Concat(history.Daily.Select(d => new RolledSample<Sample>(d, 1))).ToList();
        Assert.That(spans.Sum(s => s.Days), Is.EqualTo(days), "no day lost while every tier is under its limit");
        int next = 0;
        foreach (var span in spans)
        {
            Assert.That(span.Value.Date, Is.EqualTo(day0.AddDays(next)), "spans are contiguous");
            var covered = Enumerable.Range(next, span.Days).Select(ValueOf).ToList();
            Assert.That(span.Value.Mean, Is.EqualTo(covered.Average()).Within(1e-9), "day-weighted mean");
            Assert.That(span.Value.Sum, Is.EqualTo(covered.Sum()).Within(1e-9));
            Assert.That(span.Value.Min, Is.EqualTo(covered.Min()));
            Assert.That(span.Value.Max, Is.EqualTo(covered.Max()));
            Assert.That(span.Value.Last, Is.EqualTo(covered[^1]));
            next += span.Days;
        }

        foreach (var week in history.Weekly)
            Assert.That(TieredHistory<Sample>.WeekStart(week.Value.Date.AddDays(week.Days - 1)),
                Is.EqualTo(TieredHistory<Sample>.WeekStart(week.Value.Date)), "a weekly sample stays in one Monday-to-Sunday week");
        Assert.That(history.Weekly.Skip(1).All(w => w.Value.Date.DayOfWeek == DayOfWeek.Monday), Is.True);
        Assert.That(history.Monthly.Select(m => TieredHistory<Sample>.MonthStart(m.Value.Date)).Distinct().Count(),
            Is.EqualTo(history.Monthly.Count), "one sample per month");
        Assert.That(history.Yearly.Select(y => y.Value.Date.Year).Distinct().Count(), Is.EqualTo(history.Yearly.Count), "one sample per year");
    }

    [Test]
    public void TieredHistory_DropsYearsPastTheYearlyLimit_AndZeroTiersPassStraightThrough()
    {
        var limits = new HistoryRetention { DailyDays = 0, WeeklyWeeks = 0, MonthlyMonths = 0, YearlyYears = 2 };
        var history = new TieredHistory<Sample>();
        var day0 = new DateTime(2100, 1, 1);
        for (int i = 0; i < 365 * 5; i++)
        {
            history.Daily.Add(Sample.Of(day0.AddDays(i), 1));
            history.Trim(limits);
        }
        Assert.That(history.Daily, Is.Empty);
        Assert.That(history.Weekly, Is.Empty);
        Assert.That(history.Monthly, Is.Empty);
        Assert.That(history.Yearly.Select(y => y.Value.Date.Year), Is.EqualTo(new[] { 2103, 2104 }));
        Assert.That(history.Yearly[0].Value.Sum, Is.EqualTo(365));
        Assert.That(history.Yearly[0].Days, Is.EqualTo(365));
    }

    // ---- colony power history on the buffer ----

    [Test]
    public void PowerHistory_KeepsTheDailyWindow_AndRollsOlderDaysUp()
    {
        var game = BuildEarth();
        if (!EarthColony(game).TryGetDataBlob<ColonyPowerDB>(out var power)) throw new KeyNotFoundException(nameof(ColonyPowerDB));
        var day0 = new DateTime(2100, 1, 1);
        for (int i = 0; i < 400; i++)
            power.RecordDay(new ColonyPowerSample(day0.AddDays(i), i, 2 * i, i, 10 * i, 1, 2));

        Assert.That(power.History, Has.Count.EqualTo(ColonyPowerDB.HistoryDays), "the daily window readers see is unchanged");
        Assert.That(power.History[0].Date, Is.EqualTo(day0.AddDays(310)));
        Assert.That(power.History.Select(h => h.Demand_kW), Is.EqualTo(Enumerable.Range(310, 90).Select(i => (double)i)));
        Assert.That(power.PowerHistory.Weekly, Is.Not.Empty, "days before the window are kept as weeks");
        Assert.That(power.PowerHistory.Weekly.Count, Is.LessThanOrEqualTo(HistoryRetention.DefaultWeeklyWeeks));

        // The first week runs from day0 to its Sunday.
        int firstDays = 7 - ((int)day0.DayOfWeek + 6) % 7;
        var first = power.PowerHistory.Weekly[0];
        Assert.That(first.Value.Date, Is.EqualTo(day0));
        Assert.That(first.Days, Is.EqualTo(firstDays));
        Assert.That(first.Value.Demand_kW, Is.EqualTo((firstDays - 1) / 2.0).Within(1e-9), "mean of 0 .. firstDays-1");
        Assert.That(first.Value.Generation_kW, Is.EqualTo(firstDays - 1).Within(1e-9));
        Assert.That(first.Value.Stored_kJ, Is.EqualTo(10 * (firstDays - 1)), "stored energy at the end of the span");
        Assert.That(first.Value.Charge_kW, Is.EqualTo(1).Within(1e-9));
        Assert.That(first.Value.Discharge_kW, Is.EqualTo(2).Within(1e-9));
        Assert.That(power.PowerHistory.Weekly.Sum(w => w.Days) + power.History.Count, Is.EqualTo(400));

        var copy = (ColonyPowerDB)power.Clone();
        Assert.That(copy.PowerHistory.Weekly, Is.EqualTo(power.PowerHistory.Weekly));
        Assert.That(copy.PowerHistory.Weekly, Is.Not.SameAs(power.PowerHistory.Weekly));
    }

    [Test]
    public void PowerHistory_DailyPassUsesTheGameSettings()
    {
        var game = BuildEarth();
        var colony = EarthColony(game);
        if (!colony.TryGetDataBlob<ColonyPowerDB>(out var power)) throw new KeyNotFoundException(nameof(ColonyPowerDB));
        var today = colony.StarSysDateTime;
        for (int i = 5; i >= 1; i--)
            power.RecordDay(new ColonyPowerSample(today.AddDays(-i), 100, 200, 180, 0));
        Assert.That(power.History, Has.Count.EqualTo(5), "the defaults keep 90 days");

        game.Settings.Retention.ColonyPowerHistory.DailyDays = 2;
        ColonyPowerProcessor.RunDay(colony);

        Assert.That(power.History, Has.Count.EqualTo(2));
        Assert.That(power.History[^1].Date, Is.EqualTo(today));
        Assert.That(power.PowerHistory.Weekly.Sum(w => w.Days), Is.EqualTo(4), "the four older days rolled up, none lost");
    }

    // ---- event log retention ----

    [Test]
    public void EventLog_CountLimit_DropsTheOldestOfThatTypeOnly()
    {
        var retention = new EventLogRetention { DefaultMaxCount = 3, DefaultMaxAgeDays = 0, PerType = new() };
        var bus = new EventManager();
        var log = FactionEventLog.Create(1, null!, null, retention);
        log.Subscribe(bus);
        var day = new DateTime(2100, 1, 1);
        for (int i = 0; i < 5; i++)
        {
            bus.Publish(Event.Create(EventType.ResearchCompleted, day, "research " + i, 1));
            if (i < 2)
                bus.Publish(Event.Create(EventType.GeoSurveyCompleted, day, "survey " + i, 1));
        }

        var events = log.GetEvents().ToList();
        Assert.That(events.Where(e => e.EventType == EventType.ResearchCompleted).Select(e => e.Message),
            Is.EqualTo(new[] { "research 2", "research 3", "research 4" }));
        Assert.That(events.Where(e => e.EventType == EventType.GeoSurveyCompleted).Select(e => e.Message),
            Is.EqualTo(new[] { "survey 0", "survey 1" }), "another type under its limit is untouched");
        Assert.That(log.Trimmed, Is.EqualTo(2));
        Assert.That(log.Trimmed + log.GetEvents().Count, Is.EqualTo(7), "a running position counts every event ever logged");
        log.Unsubscribe();
    }

    [Test]
    public void EventLog_AgeLimit_IsPerType_AndCheckedOnANewDay()
    {
        var retention = new EventLogRetention
        {
            DefaultMaxCount = 0,
            DefaultMaxAgeDays = 0,
            PerType = new() { { EventType.MarketTradeSettled, new EventLogLimit(0, 10) } },
        };
        var events = new EventManager();
        var log = SpaceMasterEventLog.Create(retention);
        log.Subscribe(events);
        var day0 = new DateTime(2100, 1, 1);
        events.Publish(Event.Create(EventType.MarketTradeSettled, day0, "trade A", 1));
        events.Publish(Event.Create(EventType.ResearchCompleted, day0, "research R", 1));
        events.Publish(Event.Create(EventType.MarketTradeSettled, day0.AddDays(5), "trade B", 1));
        Assert.That(log.GetEvents().Count, Is.EqualTo(3));

        events.Publish(Event.Create(EventType.ResearchCompleted, day0.AddDays(12), "research S", 1));

        Assert.That(log.GetEvents().Select(e => e.Message), Is.EqualTo(new[] { "research R", "trade B", "research S" }),
            "trade A is past 10 days; research has no age limit; trade B is 7 days old");
        Assert.That(log.Trimmed, Is.EqualTo(1));
        log.Unsubscribe();
    }

    [Test]
    public void EventLog_SettingsOverride_ChangesWhatIsKept()
    {
        var retention = new EventLogRetention { DefaultMaxCount = 0, DefaultMaxAgeDays = 0, PerType = new() };
        var events = new EventManager();
        var log = FactionEventLog.Create(1, null!, null, retention);
        log.Subscribe(events);
        var day = new DateTime(2100, 1, 1);
        for (int i = 0; i < 6; i++)
            events.Publish(Event.Create(EventType.ProductionCompleted, day, "built " + i, 1));
        Assert.That(log.GetEvents().Count, Is.EqualTo(6), "no limit keeps everything");

        // The log reads the live settings object, so a change applies from the next event.
        retention.PerType[EventType.ProductionCompleted] = new EventLogLimit(2, 0);
        events.Publish(Event.Create(EventType.ProductionCompleted, day, "built 6", 1));
        Assert.That(log.GetEvents().Select(e => e.Message), Is.EqualTo(new[] { "built 5", "built 6" }));

        log.Retention = null;
        events.Publish(Event.Create(EventType.ProductionCompleted, day, "built 7", 1));
        Assert.That(log.GetEvents().Count, Is.EqualTo(3), "no retention keeps everything again");
        log.Unsubscribe();
    }

    [Test]
    public void GameLogs_UseTheGameRetentionSettings_WithDefaults()
    {
        var game = BuildEarth();
        var player = game.Factions[game.LocalHumanFactionId];
        if (!player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var log = factionInfoDB.EventLog;
        Assert.That(log.Retention, Is.SameAs(game.Settings.Retention.EventLog));
        if (!game.GameMasterFaction.TryGetDataBlob<FactionInfoDB>(out var gameMasterFactionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(gameMasterFactionFactionInfoDB.EventLog.Retention, Is.SameAs(game.Settings.Retention.EventLog));

        var defaults = game.Settings.Retention;
        Assert.That(defaults.ColonyPowerHistory.DailyDays, Is.EqualTo(90));
        Assert.That(defaults.ColonyPowerHistory.WeeklyWeeks, Is.EqualTo(104));
        Assert.That(defaults.ColonyPowerHistory.MonthlyMonths, Is.EqualTo(120));
        Assert.That(defaults.ColonyPowerHistory.YearlyYears, Is.EqualTo(200));
        Assert.That(defaults.EventLog.MaxCountFor(EventType.ResearchCompleted), Is.EqualTo(1000));
        Assert.That(defaults.EventLog.MaxAgeDaysFor(EventType.ResearchCompleted), Is.EqualTo(3650));
        Assert.That(defaults.EventLog.MaxCountFor(EventType.MarketTradeSettled), Is.EqualTo(200));
        Assert.That(defaults.EventLog.MaxAgeDaysFor(EventType.MarketTradeSettled), Is.EqualTo(90));
    }

    // ---- saves ----

    [Test]
    public void SaveLoad_RoundTripsTheBuffer_TheSettings_AndTheTrimCount()
    {
        var game = BuildEarth();
        var colony = EarthColony(game);
        int colonyId = colony.Id;
        if (!colony.TryGetDataBlob<ColonyPowerDB>(out var power)) throw new KeyNotFoundException(nameof(ColonyPowerDB));
        var day0 = new DateTime(2100, 1, 1);
        for (int i = 0; i < 1200; i++)
            power.RecordDay(new ColonyPowerSample(day0.AddDays(i), i, i, i, i));
        Assert.That(power.PowerHistory.Monthly, Is.Not.Empty);

        game.Settings.Retention.ColonyPowerHistory.WeeklyWeeks = 7;
        game.Settings.Retention.EventLog.DefaultMaxCount = 2;
        game.Settings.Retention.EventLog.PerType.Remove(EventType.SOIChanged);
        game.Settings.Retention.EventLog.PerType[EventType.CrewGraduated] = new EventLogLimit(5, 30);

        // Events at the game date, so the age limit does not touch the start's own events.
        var now = game.TimePulse.GameGlobalDateTime;
        var playerId = game.LocalHumanFactionId;
        if (!game.Factions[playerId].TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var log = factionInfoDB.EventLog;
        for (int i = 0; i < 4; i++)
            game.Events.Publish(Event.Create(EventType.ResearchCompleted, now, "r" + i, playerId));
        Assert.That(log.Trimmed, Is.EqualTo(2));

        var daily = power.History.ToList();
        var weekly = power.PowerHistory.Weekly.ToList();
        var monthly = power.PowerHistory.Monthly.ToList();
        var yearly = power.PowerHistory.Yearly.ToList();

        var loaded = Load(Game.Save(game));

        if (!EntityById(loaded, colonyId).TryGetDataBlob<ColonyPowerDB>(out var loadedPower)) throw new KeyNotFoundException(nameof(ColonyPowerDB));
        Assert.That(loadedPower.History, Is.EqualTo(daily));
        Assert.That(loadedPower.PowerHistory.Weekly, Is.EqualTo(weekly));
        Assert.That(loadedPower.PowerHistory.Monthly, Is.EqualTo(monthly));
        Assert.That(loadedPower.PowerHistory.Yearly, Is.EqualTo(yearly));

        var settings = loaded.Settings.Retention;
        Assert.That(settings.ColonyPowerHistory.WeeklyWeeks, Is.EqualTo(7));
        Assert.That(settings.EventLog.DefaultMaxCount, Is.EqualTo(2));
        Assert.That(settings.EventLog.PerType.ContainsKey(EventType.SOIChanged), Is.False, "a removed default stays removed");
        Assert.That(settings.EventLog.MaxCountFor(EventType.CrewGraduated), Is.EqualTo(5));

        if (!loaded.Factions[playerId].TryGetDataBlob<FactionInfoDB>(out var factionInfoDB2)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var loadedLog = factionInfoDB2.EventLog;
        Assert.That(loadedLog.Trimmed, Is.EqualTo(2));
        Assert.That(loadedLog.Retention, Is.SameAs(settings.EventLog), "the limits are attached again after load");
        loaded.Events.Publish(Event.Create(EventType.ResearchCompleted, now, "r4", playerId));
        Assert.That(loadedLog.GetEvents().Where(e => e.EventType == EventType.ResearchCompleted).Select(e => e.Message),
            Is.EqualTo(new[] { "r3", "r4" }));
        Assert.That(loadedLog.Trimmed, Is.EqualTo(3));
    }

    [Test]
    public void SaveLoad_SpaceMasterLogTakesEachEventOnce()
    {
        var game = BuildEarth();
        var loaded = Load(Game.Save(game));
        if (!loaded.GameMasterFaction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var masterLog = factionInfoDB.EventLog;
        int before = masterLog.GetEvents().Count;

        loaded.Events.Publish(Event.Create(EventType.ResearchCompleted, loaded.TimePulse.GameGlobalDateTime, "once", loaded.LocalHumanFactionId));

        Assert.That(masterLog.GetEvents().Count, Is.EqualTo(before + 1));
    }

    [Test]
    public void OldSave_PowerHistoryListAndMissingSettings_LoadIntoTheBuffer()
    {
        var game = BuildEarth();
        var colony = EarthColony(game);
        int colonyId = colony.Id;
        if (!colony.TryGetDataBlob<ColonyPowerDB>(out var power)) throw new KeyNotFoundException(nameof(ColonyPowerDB));
        var day0 = new DateTime(2100, 1, 1);
        for (int i = 0; i < 60; i++)
            power.RecordDay(new ColonyPowerSample(day0.AddDays(i), i, 2 * i, i, 0));
        var saved = power.History.ToList();

        // Rewrite the save the way an older build wrote it: the daily list as "History", no buffer, no retention settings.
        var root = JObject.Parse(Game.Save(game));
        var blob = root.Descendants().OfType<JObject>()
            .Single(o => ((string?)o["$type"])?.StartsWith("Pulsar4X.Energy.ColonyPowerDB,") == true && o["PowerHistory"] != null);
        blob["History"] = blob["PowerHistory"]!["Daily"]!.DeepClone();
        blob.Remove("PowerHistory");
        var settingsJson = root.Descendants().OfType<JObject>().Single(o => o["Retention"] is JObject && o["MasterSeed"] != null);
        settingsJson.Remove("Retention");

        var loaded = Load(root.ToString(Newtonsoft.Json.Formatting.None));

        if (!EntityById(loaded, colonyId).TryGetDataBlob<ColonyPowerDB>(out var loadedPower)) throw new KeyNotFoundException(nameof(ColonyPowerDB));
        Assert.That(loadedPower.History, Is.EqualTo(saved));
        Assert.That(loadedPower.PowerHistory.Daily, Is.SameAs(loadedPower.History));
        Assert.That(loadedPower.PowerHistory.Weekly, Is.Empty);
        Assert.That(loaded.Settings.Retention.ColonyPowerHistory.DailyDays, Is.EqualTo(HistoryRetention.DefaultDailyDays));
        if (!loaded.Factions[loaded.LocalHumanFactionId].TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(factionInfoDB.EventLog.Retention,
            Is.SameAs(loaded.Settings.Retention.EventLog));

        // The migrated days keep rolling: a lower daily limit moves the older ones into weeks.
        loadedPower.RecordDay(new ColonyPowerSample(day0.AddDays(60), 60, 120, 60, 0), new HistoryRetention { DailyDays = 10 });
        Assert.That(loadedPower.History, Has.Count.EqualTo(10));
        Assert.That(loadedPower.PowerHistory.Weekly.Sum(w => w.Days), Is.EqualTo(51));

        var resaved = Load(Game.Save(loaded));
        if (!EntityById(resaved, colonyId).TryGetDataBlob<ColonyPowerDB>(out var colonyPowerDB)) throw new KeyNotFoundException(nameof(ColonyPowerDB));
        Assert.That(colonyPowerDB.PowerHistory.Weekly,
            Is.EqualTo(loadedPower.PowerHistory.Weekly));
    }

    // ---- helpers ----

    static Game Load(string json)
    {
        return Game.Load(json);
    }

    static Entity EarthColony(Game game)
        => game.Systems.Single(s => s.ID == "system-sol").GetAllEntitiesWithDataBlob<ColonyPowerDB>().First();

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
