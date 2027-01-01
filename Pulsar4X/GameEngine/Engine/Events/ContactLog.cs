using Pulsar4X.Api;
using Pulsar4X.DataStructures;

namespace Pulsar4X.Events;

/// <summary>One log entry for each contact of a faction: a re-sighting replaces the earlier entry and adds to its count.</summary>
internal static class ContactLog
{
    static bool Same(Event a, int? factionId, int? entityId)
        => a.IsContactEntry && a.EntityId == entityId && a.FactionId == factionId;

    /// <summary>How many sightings of this contact the log holds; zero when it has no entry for it.</summary>
    internal static int Count(SafeList<Event> events, int? factionId, int entityId)
    {
        int count = 0;
        foreach (var e in events)
            if (Same(e, factionId, entityId))
                count += e.Sightings;
        return count;
    }

    /// <summary>
    /// Removes the earlier entries for the same contact, before <paramref name="e"/> is appended at the end (the newest place).
    /// Returns the entry to append. <paramref name="removed"/> is how many earlier entries went.
    /// </summary>
    internal static Event Merge(SafeList<Event> events, Event e, out int removed)
    {
        removed = 0;
        if (!e.IsContactEntry)
            return e;
        int previous = 0;
        for (int i = events.Count - 1; i >= 0; i--)
        {
            var old = events[i];
            if (Same(old, e.FactionId, e.EntityId))
            {
                previous += old.Sightings;
                events.RemoveAt(i);
                removed++;
            }
        }
        if (removed == 0 && (e.SightingCount == 0 || e.SightingCount == 1))
            return e;
        return e.WithSightings(previous + 1, known: removed > 0);
    }
}
