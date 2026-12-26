using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Factions;
using Pulsar4X.Logistics;
using Pulsar4X.Playthrough;

namespace Pulsar4X.Tests;

/// <summary>Routine same-body trades log one summary per colony per day instead of one event each.</summary>
[TestFixture]
[NonParallelizable]
public class MarketTradeDigestTests
{
    [Test]
    public void RoutineTrades_AreSummedIntoOneEventPerColonyPerDay()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 12345678);
        var (game, faction) = (created.Game, created.Faction);
        var earth = ScriptRunner.Colonies(game, faction).Single();
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var log = factionInfoDB.EventLog;
        int Count(EventType type) => log.GetEvents().Count(e => e.EventType == type);
        int settledBefore = Count(EventType.MarketTradeSettled);
        var day1 = earth.StarSysDateTime;

        for (int i = 0; i < 5; i++)
            MarketTradeDigest.Note(earth, day1.AddHours(i), sold: true, 10, 100m);
        MarketTradeDigest.Note(earth, day1.AddHours(1), sold: false, 3, 30m);
        Assert.That(Count(EventType.MarketTradesSummary), Is.Zero, "the day is still open");

        MarketTradeDigest.Note(earth, day1.AddDays(1), sold: true, 1, 1m);
        var summaries = log.GetEvents().Where(e => e.EventType == EventType.MarketTradesSummary).ToList();
        Assert.That(summaries, Has.Count.EqualTo(1));
        Assert.That(summaries[0].StarDate.Date, Is.EqualTo(day1.Date));
        Assert.That(summaries[0].Message, Does.Contain("6 routine market trades").And.Contain("sold 50 units for 500 cr").And.Contain("bought 3 units for 30 cr"));
        Assert.That(Count(EventType.MarketTradeSettled), Is.EqualTo(settledBefore), "no per-trade events");

        MarketTradeDigest.Flush(earth);
        Assert.That(Count(EventType.MarketTradesSummary), Is.EqualTo(2), "flush publishes the open day");
    }
}
