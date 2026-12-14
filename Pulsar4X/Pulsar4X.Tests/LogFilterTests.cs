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

    static LogEvent Event(int second, string type, string message, string? entity = null)
        => new(T0.AddSeconds(second), type, message, EntityName: entity);

    [Test]
    public void GameLogEvents_AreSortedIntoCategories_ByTypeAndHowTheWeaponMessagesOpen()
    {
        Assert.Multiple(() =>
        {
            Assert.That(LogFilter.CategoryOf(Event(0, "ContactGained", "New contact: ship X.")), Is.EqualTo(LogCategory.Detections));
            Assert.That(LogFilter.CategoryOf(Event(0, "MissileShotDown", "Rocinante: Shot down Hornet x4 with CIWS.")), Is.EqualTo(LogCategory.PointDefence));
            Assert.That(LogFilter.CategoryOf(Event(0, "TargetDestroyed", "Point defence fired 40 shots at 2 incoming missile group(s), 3 missile(s) destroyed")), Is.EqualTo(LogCategory.PointDefence));
            Assert.That(LogFilter.CategoryOf(Event(0, "TargetMissed", "Point defence fired 40 shots at 2 incoming missile group(s), 0 missile(s) destroyed")), Is.EqualTo(LogCategory.PointDefence));
            Assert.That(LogFilter.CategoryOf(Event(0, "TargetHit", "Missile hit (Contact): 2 components damaged, 0 destroyed")), Is.EqualTo(LogCategory.Missiles));
            Assert.That(LogFilter.CategoryOf(Event(0, "TargetMissed", "Missile detonated (Timer) 120 m from target, no damage")), Is.EqualTo(LogCategory.Missiles));
            Assert.That(LogFilter.CategoryOf(Event(0, "TargetMissed", "Railgun: 4 rounds missed")), Is.EqualTo(LogCategory.WeaponsFire));
            Assert.That(LogFilter.CategoryOf(Event(0, "TargetHit", "Railgun: 2 of 4 rounds hit, 1 components damaged, 0 destroyed")), Is.EqualTo(LogCategory.Hits));
            Assert.That(LogFilter.CategoryOf(Event(0, "ShipDestroyed", "X was destroyed")), Is.EqualTo(LogCategory.Hits));
            Assert.That(LogFilter.CategoryOf(Event(0, "ResearchCompleted", "Lasers")), Is.EqualTo(LogCategory.Other));
        });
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
        Assert.That(LogRuns.Split(filter.Apply(events), Fold).Select(r => r.Count), Is.EqualTo(new[] { 2, 1, 1, 1, 1 }), "unfiltered, the contact and the research split the shoot-downs");

        filter.Hidden.Add(LogCategory.Detections);
        var shown = filter.Apply(events);
        Assert.That(shown.Select(e => e.Message), Is.EqualTo(new[] { "a", "b", "d", "e", "f" }), "only the contact is hidden; the order is kept");
        var runs = LogRuns.Split(shown, Fold);
        Assert.That(runs.Select(r => (r.Start, r.Count, r.Group)), Is.EqualTo(new (int, int, string?)[]
        {
            (0, 3, "MissileShotDown"),  // a, b and d fold now that the contact between them is hidden
            (3, 1, null),
            (4, 1, null),
        }));

        filter.Hidden.Add(LogCategory.Other);
        Assert.That(LogRuns.Split(filter.Apply(events), Fold).Select(r => r.Count), Is.EqualTo(new[] { 4 }), "with the research hidden too, all four shoot-downs fold");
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
        Assert.That(filter.Apply(events).Select(e => e.StarDate.Second), Is.EqualTo(new[] { 0 }), "message, any case, trimmed");

        filter.Search = "tachi";
        Assert.That(filter.Apply(events).Select(e => e.StarDate.Second), Is.EqualTo(new[] { 1, 2 }), "message or entity");

        filter.Search = "contactgained";
        Assert.That(filter.Apply(events).Select(e => e.StarDate.Second), Is.EqualTo(new[] { 1 }), "event type");

        filter.Search = "";
        filter.Entity = "Tachi";
        Assert.That(filter.Apply(events).Select(e => e.StarDate.Second), Is.EqualTo(new[] { 2 }), "only rows whose entity is the one picked");
        Assert.That(filter.IsActive, Is.True);

        filter.Clear();
        Assert.That(filter.IsActive, Is.False);
        Assert.That(filter.Apply(events), Has.Count.EqualTo(3));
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
