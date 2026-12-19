using System;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;

namespace Pulsar4X.Events;

/// <summary>Keeps an event log inside its <see cref="EventLogRetention"/> (backlog item 10).</summary>
internal static class EventLogTrim
{
    /// <summary>
    /// Call after <paramref name="added"/> was appended. Drops the oldest events of its type past that type's
    /// count, and on the first append of a new day (<paramref name="lastAgeTrimDay"/>) every event past its type's age.
    /// Returns how many events were removed. No limits: nothing is removed.
    /// </summary>
    internal static int AfterAppend(SafeList<Event> events, Event added, EventLogRetention? limits, ref DateTime lastAgeTrimDay)
    {
        if (limits == null)
            return 0;

        int removed = 0;
        int maxCount = limits.MaxCountFor(added.EventType);
        if (maxCount > 0)
        {
            int count = 0;
            foreach (var e in events)
            {
                if (e.EventType == added.EventType)
                    count++;
            }
            int over = count - maxCount;
            for (int i = 0; i < events.Count && over > 0; )
            {
                if (events[i].EventType == added.EventType)
                {
                    events.RemoveAt(i);
                    over--;
                    removed++;
                }
                else
                    i++;
            }
        }

        DateTime today = added.StarDate.Date;
        if (today != lastAgeTrimDay)
        {
            lastAgeTrimDay = today;
            removed += events.RemoveAll(e =>
            {
                int days = limits.MaxAgeDaysFor(e.EventType);
                return days > 0 && e.StarDate < today.AddDays(-days);
            });
        }
        return removed;
    }
}
