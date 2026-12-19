using System;
using System.Runtime.CompilerServices;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Extensions;

namespace Pulsar4X.Logistics;

/// <summary>
/// Sums a colony's routine same-body market trades (no warehouse stock rule on the item) for one day. The day's
/// total is published as one <see cref="EventType.MarketTradesSummary"/> when the colony's next routine trade falls
/// on a later day, or on <see cref="Flush"/>. Kept in memory only: an unflushed day is lost on load, which costs
/// one summary line and no game state.
/// </summary>
public static class MarketTradeDigest
{
    sealed class Day
    {
        public DateTime Date;
        public int Trades;
        public long UnitsSold, UnitsBought;
        public decimal Income, Spent;
    }

    static readonly ConditionalWeakTable<Entity, Day> Days = new();

    internal static void Note(Entity colony, DateTime now, bool sold, long units, decimal amount)
    {
        var day = Days.GetValue(colony, _ => new Day { Date = now.Date });
        if (day.Date != now.Date)
        {
            Publish(colony, day);
            day.Date = now.Date;
        }
        day.Trades++;
        if (sold) { day.UnitsSold += units; day.Income += amount; }
        else { day.UnitsBought += units; day.Spent += amount; }
    }

    /// <summary>Publishes the colony's pending day, if any.</summary>
    public static void Flush(Entity colony)
    {
        if (Days.TryGetValue(colony, out var day))
            Publish(colony, day);
    }

    static void Publish(Entity colony, Day day)
    {
        if (day.Trades == 0)
            return;
        colony.Manager.Game.Events.Publish(Event.Create(
            EventType.MarketTradesSummary,
            day.Date,
            $"{colony.GetName(colony.FactionOwnerID)}: {day.Trades:N0} routine market trades on {day.Date:d MMM yyyy} "
                + $"(sold {day.UnitsSold:N0} units for {day.Income:N0} cr, bought {day.UnitsBought:N0} units for {day.Spent:N0} cr)",
            colony.FactionOwnerID,
            colony.Manager?.ManagerID,
            colony.Id));
        day.Trades = 0;
        day.UnitsSold = day.UnitsBought = 0;
        day.Income = day.Spent = 0;
    }
}
