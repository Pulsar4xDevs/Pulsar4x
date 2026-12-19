using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Interface;

namespace Pulsar4X.Tests;

/// <summary>Client logic for the head/seat portrait card. No ImGui and no game.</summary>
[TestFixture]
public class HeadCardUiTests
{
    const int ColonyId = 40;

    static CommanderSnapshot Person(int id, string name)
        => new(id, name, CommanderKind.Civilian, true, 0, 0, default);

    static ColonyView Colony()
        => new(0, null)
        {
            AdministratorId = 1,
            AdministratorName = "Ada",
            IndustryHeadId = 2,
            IndustryHeadName = "Bo",
            MarketHeadId = 3,
            MarketHeadName = "Cy",
        };

    static LogEvent Log(int day, string type, string message, int? entityId = ColonyId)
        => new(new DateTime(2045, 1, day), type, message, null, entityId);

    static PriceIntelQuote Quote(string colony, decimal price, decimal spread)
        => new(9, colony, 2, "Other Co", price, 5, spread);

    [Test]
    public void State_OpenClose_AndMovesToAnotherSeat()
    {
        var state = new HeadCardState();
        Assert.That(state.IsOpen, Is.False);

        state.Open(ColonyId, HeadSeat.MarketHead);
        Assert.That(state.IsOpen, Is.True);
        Assert.That(state.Target, Is.EqualTo(new HeadCardTarget(ColonyId, HeadSeat.MarketHead)));

        state.Open(7, HeadSeat.IndustryHead);
        Assert.That(state.Target, Is.EqualTo(new HeadCardTarget(7, HeadSeat.IndustryHead)));

        state.Close();
        Assert.That(state.IsOpen, Is.False);
        Assert.That(state.Target, Is.Null);
    }

    [Test]
    public void HolderId_AndTitle_PerSeat()
    {
        var view = Colony();
        Assert.That(HeadCardUi.HolderId(view, HeadSeat.Administrator), Is.EqualTo(1));
        Assert.That(HeadCardUi.HolderId(view, HeadSeat.IndustryHead), Is.EqualTo(2));
        Assert.That(HeadCardUi.HolderId(view, HeadSeat.MarketHead), Is.EqualTo(3));
        Assert.That(HeadCardUi.HolderId(null, HeadSeat.MarketHead), Is.EqualTo(-1));

        Assert.That(HeadCardUi.Title(view, HeadSeat.Administrator), Is.EqualTo("Administrator: Ada"));
        Assert.That(HeadCardUi.Title(view, HeadSeat.IndustryHead), Is.EqualTo("Industry head: Bo"));
        Assert.That(HeadCardUi.Title(view, HeadSeat.MarketHead), Is.EqualTo("Market head: Cy"));
        Assert.That(HeadCardUi.Title(new ColonyView(0, null), HeadSeat.MarketHead), Is.EqualTo("Market head: Empty"));
    }

    [Test]
    public void Holder_IsTheCommanderWindowRosterEntry()
    {
        // The card draws DisplayHelpers.PersonCard with this snapshot, the same object the
        // commander window's right-hand pane draws for that person.
        var market = Person(3, "Cy");
        var roster = new[] { Person(1, "Ada"), Person(2, "Bo"), market };

        Assert.That(HeadCardUi.Holder(Colony(), HeadSeat.MarketHead, roster), Is.SameAs(market));
        Assert.That(HeadCardUi.Holder(Colony(), HeadSeat.Administrator, roster)!.Name, Is.EqualTo("Ada"));
        Assert.That(HeadCardUi.Holder(new ColonyView(0, null), HeadSeat.MarketHead, roster), Is.Null);
        Assert.That(HeadCardUi.Holder(Colony(), HeadSeat.MarketHead, new[] { Person(1, "Ada") }), Is.Null);
        Assert.That(HeadCardUi.Holder(Colony(), HeadSeat.MarketHead, null), Is.Null);
    }

    [Test]
    public void MarketChatter_PriceIntelLinesThenRecentMarketLog()
    {
        var iron = new PriceIntelGood("fe", "Iron", 10m, 8m,
            new[] { Quote("Low", 11m, 1m), Quote("High", 14m, 4m) },
            new[] { Quote("Cheap", 6m, 2m) });
        var intel = new PriceIntelView(ColonyId, true, new[] { iron }, null);
        var log = new[]
        {
            Log(1, "MarketTradesSummary", "old digest"),
            Log(3, "MarketTradeSettled", "new trade"),
            Log(2, "ProductionCompleted", "built a mine"),
            Log(4, "MarketTradesSummary", "other colony", entityId: 99),
        };

        var lines = HeadCardUi.Chatter(HeadSeat.MarketHead, ColonyId, intel, log);

        Assert.That(lines, Is.EqualTo(new[]
        {
            "Iron: High pays 14 cr, +4 cr over our ask.",
            "Iron: Cheap sells at 6 cr, +2 cr under our bid.",
            DateDisplay.FormatDate(new DateTime(2045, 1, 3)) + ": new trade",
            DateDisplay.FormatDate(new DateTime(2045, 1, 1)) + ": old digest",
        }));
    }

    [Test]
    public void MarketChatter_LockedOrEmptyIntel_ShowsTheReason()
    {
        var locked = PriceIntelView.Locked(ColonyId, "The market head does not know Price intel.");
        Assert.That(HeadCardUi.Chatter(HeadSeat.MarketHead, ColonyId, locked, null),
            Is.EqualTo(new[] { "Price intel: The market head does not know Price intel." }));

        Assert.That(HeadCardUi.Chatter(HeadSeat.MarketHead, ColonyId, PriceIntelView.Empty(ColonyId), null),
            Is.EqualTo(new[] { "Price intel: " + PriceIntelUi.EmptyMessage }));
    }

    [Test]
    public void IndustryChatter_RecentProductionOnly_CappedNewestFirst()
    {
        var log = new LogEvent[HeadCardUi.MaxLogLines + 2];
        for (int i = 0; i < log.Length; i++)
            log[i] = Log(i + 1, "ProductionCompleted", "job " + (i + 1));

        var lines = HeadCardUi.Chatter(HeadSeat.IndustryHead, ColonyId, null,
            new[] { Log(28, "MarketTradesSummary", "not industry") }.Concat(log));

        Assert.That(lines, Has.Count.EqualTo(HeadCardUi.MaxLogLines));
        Assert.That(lines[0], Does.EndWith(": job " + log.Length));
        Assert.That(lines, Has.None.Contains("not industry"));
    }

    [Test]
    public void NothingToSay_GivesTheNoChatterLine()
    {
        var log = new[] { Log(1, "ProductionCompleted", "built a mine") };
        Assert.That(HeadCardUi.Chatter(HeadSeat.Administrator, ColonyId, null, log),
            Is.EqualTo(new[] { HeadCardUi.NoChatterText }));
        Assert.That(HeadCardUi.Chatter(HeadSeat.MarketHead, ColonyId, null, null),
            Is.EqualTo(new[] { HeadCardUi.NoChatterText }));
    }
}
