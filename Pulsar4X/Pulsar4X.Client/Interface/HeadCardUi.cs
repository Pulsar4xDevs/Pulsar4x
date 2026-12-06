using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface;

namespace Pulsar4X.Client;

/// <summary>The colony seats whose portrait opens a head card.</summary>
public enum HeadSeat
{
    Administrator,
    IndustryHead,
    MarketHead,
}

/// <summary>Which seat the head card shows: a colony and one of its seats.</summary>
public readonly record struct HeadCardTarget(int ColonyId, HeadSeat Seat);

/// <summary>
/// Open/close state of the head card. The window holds one, so tests can open it without ImGui.
/// </summary>
public sealed class HeadCardState
{
    public HeadCardTarget? Target { get; private set; }

    public bool IsOpen => Target != null;

    /// <summary>Show this seat. A second click on another portrait moves the card to that seat.</summary>
    public void Open(int colonyId, HeadSeat seat) => Target = new HeadCardTarget(colonyId, seat);

    public void Close() => Target = null;
}

/// <summary>
/// Decision and text logic for the head card: who holds a seat, and that head's chatter. No ImGui.
/// The person details are drawn by <see cref="DisplayHelpers.PersonCard"/>, the same code as the
/// right-hand side of the commander window. Every string returned is non-null.
/// </summary>
public static class HeadCardUi
{
    /// <summary>How many recent log entries the chatter shows.</summary>
    public const int MaxLogLines = 5;

    public const string VacantText = "Nobody holds this seat.";
    public const string NotInRosterText = "This person is not in your personnel roster.";
    public const string NoChatterText = "Nothing to report yet.";
    public const string ClickTooltip = "Click for this head's card.";

    /// <summary>Market head log entries: the daily routine-trade digest and single settled trades.</summary>
    public static readonly IReadOnlyList<string> MarketEventTypes = new[] { "MarketTradesSummary", "MarketTradeSettled" };

    /// <summary>Industry head log entries: finished (or cancelled) production at the colony.</summary>
    public static readonly IReadOnlyList<string> IndustryEventTypes = new[] { "ProductionCompleted" };

    public static string SeatLabel(HeadSeat seat) => seat switch
    {
        HeadSeat.Administrator => "Administrator",
        HeadSeat.IndustryHead => "Industry head",
        _ => MarketSeatUi.PostLabel,
    };

    /// <summary>The seated person's entity id, or -1 when the seat is empty.</summary>
    public static int HolderId(ColonyView? view, HeadSeat seat)
    {
        if (view == null)
            return -1;
        return seat switch
        {
            HeadSeat.Administrator => view.AdministratorId,
            HeadSeat.IndustryHead => view.IndustryHeadId,
            _ => view.MarketHeadId,
        };
    }

    /// <summary>The seat holder's name from the colony view, or the empty-seat label.</summary>
    public static string HolderName(ColonyView? view, HeadSeat seat)
    {
        if (view == null)
            return MarketSeatUi.EmptyLabel;
        return seat switch
        {
            HeadSeat.Administrator => MarketSeatUi.HolderText(view.AdministratorId, view.AdministratorName),
            HeadSeat.IndustryHead => IndustrySeatUi.HolderText(view.IndustryHeadId, view.IndustryHeadName),
            _ => MarketSeatUi.HolderText(view.MarketHeadId, view.MarketHeadName),
        };
    }

    /// <summary>The seat holder's roster entry, or null when the seat is empty or the person is not in the roster.</summary>
    public static CommanderSnapshot? Holder(ColonyView? view, HeadSeat seat, IEnumerable<CommanderSnapshot>? roster)
    {
        int id = HolderId(view, seat);
        if (id < 0 || roster == null)
            return null;
        return roster.FirstOrDefault(person => person.Id == id);
    }

    /// <summary>The window title: "Market head: Ada Soren".</summary>
    public static string Title(ColonyView? view, HeadSeat seat)
        => SeatLabel(seat) + ": " + HolderName(view, seat);

    /// <summary>The log event types this seat talks about. Empty for the administrator (the chair does no colony work yet).</summary>
    public static IReadOnlyList<string> EventTypes(HeadSeat seat) => seat switch
    {
        HeadSeat.MarketHead => MarketEventTypes,
        HeadSeat.IndustryHead => IndustryEventTypes,
        _ => Array.Empty<string>(),
    };

    /// <summary>
    /// What the head has to say, in order. The market head reports its Price intel technique first
    /// (best partner quote per good, or the lock / empty reason), then recent market log entries
    /// for this colony. The industry head reports recent production entries. Newest log entry first,
    /// at most <see cref="MaxLogLines"/>. <see cref="NoChatterText"/> when there is nothing.
    /// </summary>
    public static IReadOnlyList<string> Chatter(HeadSeat seat, int colonyId, PriceIntelView? intel, IEnumerable<LogEvent>? log)
    {
        var lines = new List<string>();
        if (seat == HeadSeat.MarketHead)
            lines.AddRange(PriceIntelLines(intel));

        var types = EventTypes(seat);
        if (types.Count > 0 && log != null)
        {
            var recent = log
                .Where(e => e != null && e.EntityId == colonyId && types.Contains(e.EventType))
                .OrderByDescending(e => e.StarDate)
                .Take(MaxLogLines);
            foreach (var entry in recent)
                lines.Add(DateDisplay.FormatDate(entry.StarDate) + ": " + PriceIntelUi.Text(entry.Message));
        }

        if (lines.Count == 0)
            lines.Add(NoChatterText);
        return lines;
    }

    /// <summary>
    /// The market head's Price intel as chatter: one line per better partner quote's best entry, or
    /// the panel's own message when locked or empty. Nothing when it has not been read.
    /// </summary>
    public static IReadOnlyList<string> PriceIntelLines(PriceIntelView? intel)
    {
        var lines = new List<string>();
        var state = PriceIntelUi.StateOf(intel);
        if (state == PriceIntelState.None)
            return lines;
        if (state != PriceIntelState.Ready)
        {
            lines.Add("Price intel: " + PriceIntelUi.Message(intel));
            return lines;
        }

        foreach (var good in PriceIntelUi.SortGoods(intel!.Goods))
        {
            string name = PriceIntelUi.Text(good.Name);
            if (name.Length == 0)
                name = PriceIntelUi.Text(good.CargoId);
            var bid = PriceIntelUi.SortBids(good.HigherBids).FirstOrDefault();
            if (bid != null)
                lines.Add(name + ": " + PriceIntelUi.Text(bid.ColonyName) + " pays " + PriceIntelUi.Money(bid.Price)
                    + ", " + PriceIntelUi.SpreadText(bid.Spread) + " over our ask.");
            var ask = PriceIntelUi.SortAsks(good.LowerAsks).FirstOrDefault();
            if (ask != null)
                lines.Add(name + ": " + PriceIntelUi.Text(ask.ColonyName) + " sells at " + PriceIntelUi.Money(ask.Price)
                    + ", " + PriceIntelUi.SpreadText(ask.Spread) + " under our bid.");
        }
        return lines;
    }
}
