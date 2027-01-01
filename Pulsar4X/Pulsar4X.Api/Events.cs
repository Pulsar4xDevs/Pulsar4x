namespace Pulsar4X.Api;

/// <summary>
/// Server→client notifications that keep the client's replicated galaxy model current. The
/// sync-state types mirror the engine's <c>MessageTypes</c>; <see cref="LogEvent"/> carries the
/// game's log/notification stream (combat, research, construction, …).
/// </summary>
public enum GameEventType
{
    EntityAdded,
    EntityRemoved,
    EntityRevealed,
    EntityHidden,
    EntityChanged,   // one or more views on an entity changed; payload carries the new snapshot
    SystemRevealed,
    EntityRenamed,
    TimeChanged,     // the simulation clock advanced or its controls changed; payload carries Time
    FleetsChanged,   // the faction's fleet hierarchy changed; payload carries Fleets
    FactionChanged,  // the faction's identity/funds changed; payload carries Faction
    ResearchChanged, // the faction's research state changed; payload carries Research
    ComponentDesignsChanged,  // the faction's templates/designs changed; payload carries ComponentDesigns
    CommandersChanged, // the faction's personnel roster changed; payload carries Commanders
    StancesChanged,  // the viewer's stance toward other factions changed; payload carries Stances
    LogEvent,        // one or more game-log entries for the faction; payload carries Log
    SimulationFaulted, // a processor threw and the clock stopped; payload carries FaultReport
    PauseStatusChanged, // who stopped the shared clock and who is ready to resume; payload carries PauseStatus
    TimePolicyChanged,  // the host changed (or the server announced) the time policy; payload carries Policy
    SmConsentPolicyChanged, // the host changed (or the server announced) the SM consent threshold; payload carries SmPolicy
    SmConsentVote,      // an SM consent vote opened, changed or ended; payload carries SmVote (the prompt while Open)
    SmLog,              // SM action log lines (the backlog on connect, then singles); payload carries SmLog
    SmFactionOverviews, // SM snapshots ONLY (never a live session): every faction's funds, research and designs; payload carries FactionOverviews
    CommsChanged,    // the faction's officer comms or tutorial state changed; payload carries Comms
    CaughtUp,        // persistent clock: what happened to the faction while nobody played it, once after joining; payload carries CatchUp
}

/// <summary>
/// What a faction missed while nobody played it: the game time that passed and how many of its own log events of each type
/// (engine names) there were. The events themselves are in the log backlog, from <see cref="From"/> on.
/// </summary>
public sealed record CatchUpSummary(DateTime From, DateTime To, IReadOnlyDictionary<string, int> EventCounts);

/// <summary>
/// One entry of the faction's game log (the engine's <c>EventManager</c> stream, faction-filtered).
/// Display-ready: the event type travels as its engine name and the entity/faction names are
/// resolved server-side with the subscriber's faction scope, so the client renders rows without
/// resolving anything. <see cref="FactionId"/> is the event's own faction (for a weapon event, the side that
/// fired) and <see cref="TargetFactionId"/> the owner of what was shot at, so the client can tell incoming fire from
/// outgoing. Both are null when the engine event has none (older saves, events that are not weapon results).
/// <see cref="ContactTraits"/> is set on a new sensor contact only.
/// </summary>
public sealed record LogEvent(
    DateTime StarDate,
    string EventType,
    string Message,
    string? SystemId = null,
    int? EntityId = null,
    string? EntityName = null,
    string? FactionName = null,
    int? FactionId = null,
    int? TargetFactionId = null,
    ContactTraits ContactTraits = ContactTraits.None,
    int SightingCount = 0);

public static class ContactLogEntries
{
    /// <summary>Appends to a client's log, replacing an earlier entry for the same contact with the newer one (at the newest place).</summary>
    public static void Append(IList<LogEvent> log, IEnumerable<LogEvent> events)
    {
        foreach (var e in events)
        {
            if (e.EventType == "ContactGained" && e.EntityId is { } id)
            {
                int previous = 0;
                for (int i = log.Count - 1; i >= 0; i--)
                {
                    var old = log[i];
                    if (old.EventType == "ContactGained" && old.EntityId == id && old.FactionId == e.FactionId)
                    {
                        previous += Math.Max(1, old.SightingCount);
                        log.RemoveAt(i);
                    }
                }
                if (previous > 0 || e.SightingCount > 0)
                {
                    // The server sends the count; an older entry without one stands for a single sighting.
                    int count = e.SightingCount > 0 ? e.SightingCount : previous + 1;
                    log.Add(e with
                    {
                        SightingCount = count,
                        ContactTraits = previous > 0 ? e.ContactTraits | ContactTraits.Known : e.ContactTraits,
                    });
                    continue;
                }
            }
            log.Add(e);
        }
    }
}

/// <summary>
/// A single faction-scoped notification. Deltas are <b>self-contained</b>: the payload carries the new
/// state so the client applies it without a follow-up request (essential over a network — no per-event
/// round-trip). <see cref="Entity"/> is set for entity add/reveal/change/rename; <see cref="Time"/> for
/// <see cref="GameEventType.TimeChanged"/>; <see cref="System"/> for
/// <see cref="GameEventType.SystemRevealed"/> (the new system with its faction-visible entities);
/// <see cref="Log"/> for <see cref="GameEventType.LogEvent"/> (the backlog on connect, then
/// singles as they happen). Identity fields locate the target in the galaxy model.
/// </summary>
public sealed record GameEventEnvelope(
    GameEventType Type,
    string? SystemId = null,
    int? EntityId = null,
    int? FactionId = null,
    EntitySnapshot? Entity = null,
    TimeState? Time = null,
    SystemSnapshot? System = null,
    IReadOnlyList<FleetSnapshot>? Fleets = null,
    IReadOnlyList<ShipSnapshot>? UnattachedShips = null,
    FactionSnapshot? Faction = null,
    ResearchSnapshot? Research = null,
    ComponentDesignsSnapshot? ComponentDesigns = null,
    IReadOnlyList<CommanderSnapshot>? Commanders = null,
    IReadOnlyList<FreeAgentSnapshot>? FreeAgents = null,
    IReadOnlyList<LogEvent>? Log = null,
    IReadOnlyList<FactionStanceRow>? Stances = null,
    string? FaultReport = null,
    PauseStatus? PauseStatus = null,
    TimePolicy? Policy = null,
    SmConsentPolicy? SmPolicy = null,
    SmVoteStatus? SmVote = null,
    IReadOnlyList<SmLogEntry>? SmLog = null,
    IReadOnlyList<FactionOverview>? FactionOverviews = null,
    CommsSnapshot? Comms = null,
    CatchUpSummary? CatchUp = null);
