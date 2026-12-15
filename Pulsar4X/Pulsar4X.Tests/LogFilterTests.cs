using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;

namespace Pulsar4X.Tests;

/// <summary>
/// The log filters (game log and a ship's Log tab) only hide entries: what is left keeps its time order, and the folding
/// of runs is done on the filtered list, so a run split only by hidden entries folds into one row.
/// </summary>
[TestFixture]
public class LogFilterTests
{
    static readonly DateTime T0 = new(2050, 1, 1);

    /// <summary>The viewing faction; <see cref="Enemy"/> is the other side of the fight.</summary>
    const int Us = 7;
    const int Enemy = 9;

    static LogEvent Event(int second, string type, string message, string? entity = null, int? faction = null)
        => new(T0.AddSeconds(second), type, message, EntityName: entity, FactionId: faction);

    [Test]
    public void GameLogEvents_AreSortedIntoCategories_ByTypeAndHowTheWeaponMessagesOpen()
    {
        Assert.Multiple(() =>
        {
            Assert.That(LogFilter.CategoryOf(Event(0, "ContactGained", "New contact: ship X.", faction: Us), Us), Is.EqualTo(LogCategory.Detections));
            Assert.That(LogFilter.CategoryOf(Event(0, "MissileShotDown", "Rocinante: Shot down Hornet x4 with CIWS.", faction: Us), Us), Is.EqualTo(LogCategory.PointDefence));
            Assert.That(LogFilter.CategoryOf(Event(0, "TargetDestroyed", "Point defence fired 40 shots at 2 incoming missile group(s), 3 missile(s) destroyed", faction: Us), Us), Is.EqualTo(LogCategory.PointDefence));
            Assert.That(LogFilter.CategoryOf(Event(0, "TargetMissed", "Point defence fired 40 shots at 2 incoming missile group(s), 0 missile(s) destroyed", faction: Us), Us), Is.EqualTo(LogCategory.PointDefence));
            Assert.That(LogFilter.CategoryOf(Event(0, "CrewLosses", "Cdr Holden has been killed", faction: Us), Us), Is.EqualTo(LogCategory.Incoming));
            Assert.That(LogFilter.CategoryOf(Event(0, "ShipDestroyed", "X was destroyed", faction: Us), Us), Is.EqualTo(LogCategory.Incoming));
            Assert.That(LogFilter.CategoryOf(Event(0, "ResearchCompleted", "Lasers", faction: Us), Us), Is.EqualTo(LogCategory.Other));
        });
    }

    /// <summary>
    /// A weapon result (TargetHit, TargetMissed, TargetDestroyed) goes to both sides with the firer's faction on it: for
    /// the firer it is Outgoing, for the side shot at it is Incoming. Missiles and guns are filed the same way.
    /// </summary>
    [TestCase("TargetHit", "Missile hit (Contact): 2 components damaged, 0 destroyed")]
    [TestCase("TargetMissed", "Missile detonated (Timer) 120 m from target, no damage")]
    [TestCase("TargetDestroyed", "Target has been destroyed")]
    [TestCase("TargetHit", "Railgun: 2 of 4 rounds hit, 1 components damaged, 0 destroyed")]
    [TestCase("TargetMissed", "Railgun: 4 rounds missed")]
    [TestCase("TargetHit", "Target hit: 1 components damaged, 0 destroyed")]
    [TestCase("TargetHit", "Ceres struck from orbit by a railgun: 3 impacts, 1 installations damaged, 0 destroyed, 0 killed")]
    public void AWeaponResult_IsOutgoingForTheFirer_AndIncomingForTheTarget(string type, string message)
    {
        var ours = Event(0, type, message, "Donnager", faction: Us);
        var theirs = Event(0, type, message, "Rocinante", faction: Enemy);
        Assert.Multiple(() =>
        {
            Assert.That(LogFilter.CategoryOf(ours, Us), Is.EqualTo(LogCategory.Outgoing), "we fired: our weapons hitting others");
            Assert.That(LogFilter.CategoryOf(theirs, Us), Is.EqualTo(LogCategory.Incoming), "they fired at us");
            Assert.That(LogFilter.CategoryOf(ours, Enemy), Is.EqualTo(LogCategory.Incoming), "the same event, seen by the side shot at");
            Assert.That(LogFilter.CategoryOf(Event(0, type, message), Us), Is.EqualTo(LogCategory.Incoming), "no firer on the event: not ours");
        });
    }

    [Test]
    public void HidingIncoming_KeepsOurOwnHits_AndTheSavedNumbersOfTheOldCategoriesStillMean_IncomingAndOutgoing()
    {
        var events = new[]
        {
            Event(0, "TargetHit", "Missile hit (Contact): 2 components damaged, 0 destroyed", "Donnager", Us),
            Event(1, "TargetHit", "Missile hit (Contact): 1 components damaged, 0 destroyed", "Rocinante", Enemy),
            Event(2, "TargetMissed", "Railgun: 4 rounds missed", "Rocinante", Enemy),
        };
        var filter = new LogFilter();
        filter.Hidden.Add(LogCategory.Incoming);
        Assert.That(filter.Apply(events, Us).Select(e => e.StarDate.Second), Is.EqualTo(new[] { 0 }));
        filter.Hidden.Clear();
        filter.Hidden.Add(LogCategory.Outgoing);
        Assert.That(filter.Apply(events, Us).Select(e => e.StarDate.Second), Is.EqualTo(new[] { 1, 2 }));

        // A ship's log saved before the split stored Hits as 4 and Missiles as 5 (the enum is saved as its number).
        Assert.That((LogCategory)4, Is.EqualTo(LogCategory.Incoming));
        Assert.That((LogCategory)5, Is.EqualTo(LogCategory.Outgoing));
        Assert.That(LogFilter.Categories, Is.EquivalentTo(Enum.GetValues<LogCategory>()), "every category has a checkbox");
    }

    [Test]
    public void TheFilters_SurviveASaveAndLoad_OfTheGameSettings()
    {
        var settings = new GameSettings();
        settings.GameLogFilter.Hidden.Add(LogCategory.Incoming);
        settings.GameLogFilter.Hidden.Add(LogCategory.Other);
        settings.GameLogFilter.Search = "hornet";
        settings.GameLogFilter.Entity = "Rocinante";
        settings.ShipLogFilter.Hidden.Add(LogCategory.WeaponsFire);
        settings.ShipLogFilter.Search = "ceres";

        // GameSettings.Save and Load write and read this JSON in the client's settings folder.
        string json = Newtonsoft.Json.JsonConvert.SerializeObject(settings, Newtonsoft.Json.Formatting.Indented);
        var loaded = Newtonsoft.Json.JsonConvert.DeserializeObject<GameSettings>(json)!;

        Assert.Multiple(() =>
        {
            Assert.That(loaded.GameLogFilter.Hidden, Is.EquivalentTo(new[] { LogCategory.Incoming, LogCategory.Other }));
            Assert.That(loaded.GameLogFilter.Search, Is.EqualTo("hornet"));
            Assert.That(loaded.GameLogFilter.Entity, Is.EqualTo("Rocinante"));
            Assert.That(loaded.ShipLogFilter.Hidden, Is.EquivalentTo(new[] { LogCategory.WeaponsFire }));
            Assert.That(loaded.ShipLogFilter.Search, Is.EqualTo("ceres"));
            Assert.That(loaded.ShipLogFilter.Entity, Is.Null);
            Assert.That(json, Does.Not.Contain("IsActive"));
        });

        // A settings file from before the filters were saved loads with no filters.
        var old = Newtonsoft.Json.JsonConvert.DeserializeObject<GameSettings>("{ \"UIScale\": 1.0 }")!;
        Assert.That(old.GameLogFilter.IsActive || old.ShipLogFilter.IsActive, Is.False);
    }

    [Test]
    public void TheEntryBehindAPause_IsShownEvenWhenTheFiltersHideIt_AndTheFiltersAreLeftAlone()
    {
        var events = new[]
        {
            Event(0, "ContactGained", "New contact: ship Tachi.", null, Us),
            Event(1, "TargetHit", "Missile hit (Contact): 2 components damaged, 0 destroyed", "Rocinante", Enemy),
            Event(2, "ResearchCompleted", "Lasers", null, Us),
        };
        var filter = new LogFilter { Search = "lasers" };
        filter.Hidden.Add(LogCategory.Incoming);
        bool PauseRow(LogEvent e) => e.StarDate.Second == 1;

        var shown = filter.Apply(events, Us, PauseRow);
        Assert.That(shown.Select(e => e.StarDate.Second), Is.EqualTo(new[] { 1, 2 }), "the pause row is kept in its place; the contact stays hidden");
        Assert.That(filter.Shows(events[1], Us), Is.False, "the window marks it as shown only for the pause");
        Assert.That(filter.Search, Is.EqualTo("lasers"));
        Assert.That(filter.Hidden, Is.EquivalentTo(new[] { LogCategory.Incoming }));
        Assert.That(filter.Apply(events, Us).Select(e => e.StarDate.Second), Is.EqualTo(new[] { 2 }), "without the pause, it is hidden again");
    }

    [Test]
    public void HidingACategory_KeepsTheOrder_AndMergesTheRunsItSplit()
    {
        var events = new[]
        {
            Event(0, "MissileShotDown", "a", "Rocinante"),
            Event(1, "MissileShotDown", "b", "Rocinante"),
            Event(2, "ContactGained", "c"),
            Event(3, "MissileShotDown", "d", "Rocinante"),
            Event(4, "ResearchCompleted", "e"),
            Event(5, "MissileShotDown", "f", "Tachi"),
        };
        string? Fold(LogEvent e) => GameLogWindow.FoldedTypes.Contains(e.EventType) ? e.EventType : null;

        var filter = new LogFilter();
        Assert.That(LogRuns.Split(filter.Apply(events, Us), Fold).Select(r => r.Count), Is.EqualTo(new[] { 2, 1, 1, 1, 1 }), "unfiltered, the contact and the research split the shoot-downs");

        filter.Hidden.Add(LogCategory.Detections);
        var shown = filter.Apply(events, Us);
        Assert.That(shown.Select(e => e.Message), Is.EqualTo(new[] { "a", "b", "d", "e", "f" }), "only the contact is hidden; the order is kept");
        var runs = LogRuns.Split(shown, Fold);
        Assert.That(runs.Select(r => (r.Start, r.Count, r.Group)), Is.EqualTo(new (int, int, string?)[]
        {
            (0, 3, "MissileShotDown"),  // a, b and d fold now that the contact between them is hidden
            (3, 1, null),
            (4, 1, null),
        }));

        filter.Hidden.Add(LogCategory.Other);
        Assert.That(LogRuns.Split(filter.Apply(events, Us), Fold).Select(r => r.Count), Is.EqualTo(new[] { 4 }), "with the research hidden too, all four shoot-downs fold");
    }

    [Test]
    public void TheSearch_IgnoresCase_AndLooksAtTypeEntityAndMessage_AndTheEntityFilterShowsOneName()
    {
        var events = new[]
        {
            Event(0, "MissileShotDown", "Shot down Hornet x4", "Rocinante"),
            Event(1, "ContactGained", "New contact: ship Tachi.", null),
            Event(2, "TargetHit", "Railgun: 2 of 4 rounds hit", "Tachi"),
        };
        var filter = new LogFilter { Search = "  hornet " };
        Assert.That(filter.Apply(events, Us).Select(e => e.StarDate.Second), Is.EqualTo(new[] { 0 }), "message, any case, trimmed");

        filter.Search = "tachi";
        Assert.That(filter.Apply(events, Us).Select(e => e.StarDate.Second), Is.EqualTo(new[] { 1, 2 }), "message or entity");

        filter.Search = "contactgained";
        Assert.That(filter.Apply(events, Us).Select(e => e.StarDate.Second), Is.EqualTo(new[] { 1 }), "event type");

        filter.Search = "";
        filter.Entity = "Tachi";
        Assert.That(filter.Apply(events, Us).Select(e => e.StarDate.Second), Is.EqualTo(new[] { 2 }), "only rows whose entity is the one picked");
        Assert.That(filter.IsActive, Is.True);

        filter.Clear();
        Assert.That(filter.IsActive, Is.False);
        Assert.That(filter.Apply(events, Us), Has.Count.EqualTo(3));
    }

    [Test]
    public void AShipLog_IsFilteredByEachLinesOwnCategory_AndItsText()
    {
        var lines = new[]
        {
            new ShipLogLine(T0, ShipLogKind.Action, "Shot down Hornet x2 with CIWS.") { Group = "shot-down", Category = LogCategory.PointDefence },
            new ShipLogLine(T0.AddSeconds(1), ShipLogKind.Action, "Fired Railgun at Tachi: 4 rounds.") { Category = LogCategory.WeaponsFire },
            new ShipLogLine(T0.AddSeconds(2), ShipLogKind.Action, "Shot down Hornet x2 with CIWS.") { Group = "shot-down", Category = LogCategory.PointDefence },
            new ShipLogLine(T0.AddSeconds(3), ShipLogKind.Own, "Ordered: move to Ceres."),
        };
        var filter = new LogFilter();
        filter.Hidden.Add(LogCategory.WeaponsFire);
        var shown = filter.Apply(lines);
        Assert.That(LogRuns.Split(shown, l => l.Group).Select(r => (r.Count, r.Group)), Is.EqualTo(new (int, string?)[] { (2, "shot-down"), (1, null) }));

        filter.Hidden.Clear();
        filter.Search = "ceres";
        Assert.That(filter.Apply(lines).Single().Text, Is.EqualTo("Ordered: move to Ceres."));
    }
}
