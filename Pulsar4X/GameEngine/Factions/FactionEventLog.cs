using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Api;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Events;

namespace Pulsar4X.Factions;

public class FactionEventLog : IEventLog
{
    [JsonProperty]
    private SafeList<Event> _events = new ();

    [JsonProperty]
    private int _factionId;
    private MasterTimePulse _masterTimePulse;

    [JsonProperty]
    private Dictionary<EventType, bool> _haltsOn = new();

    /// <summary>
    /// The contacts that pause besides new unknown and hostile ones, when <see cref="EventType.ContactGained"/> pauses at all.
    /// None by default, and in saves from before it.
    /// </summary>
    [JsonProperty]
    public ContactTraits ContactPauses { get; private set; }

    [JsonProperty]
    private long _trimmed;

    private DateTime _lastAgeTrimDay;

    private FactionEventLog() { }

    public static FactionEventLog Create(int factionId, MasterTimePulse masterTimePulse, IReadOnlyDictionary<EventType, bool>? defaultHalts = null,
        EventLogRetention? retention = null)
    {
        var log = new FactionEventLog()
        {
            _factionId = factionId,
            _masterTimePulse = masterTimePulse,
            Retention = retention,
        };
        if (defaultHalts != null)
        {
            foreach (var kv in defaultHalts)
                log._haltsOn[kv.Key] = kv.Value;
        }
        return log;
    }

    /// <summary>
    /// <see cref="_masterTimePulse"/> is not serialized. Call this after load so pause works again.
    /// </summary>
    public void AttachTimePulse(MasterTimePulse masterTimePulse)
    {
        _masterTimePulse = masterTimePulse;
    }

    public IReadOnlyDictionary<EventType, bool> HaltSettings => _haltsOn;

    // The bus this log listens on. Not saved: Game.Load subscribes it again.
    private EventManager? _subscribedTo;

    public void Subscribe(EventManager events)
    {
        _subscribedTo?.UnsubscribeAll(OnEvent);
        _subscribedTo = events;
        events.SubscribeAll(OnEvent);
    }

    public void Unsubscribe()
    {
        _subscribedTo?.UnsubscribeAll(OnEvent);
        _subscribedTo = null;
    }

    public void OnEvent(Event e)
    {
        // We only care about events with _factionId present in some way
        if((e.FactionId == null || _factionId != e.FactionId) && !e.ConcernedFactions.Contains(_factionId))
        {
            return;
        }

        // A re-sighting is a known contact even if the faction's sensors had forgotten the earlier one.
        if (e.IsContactEntry && !e.ContactTraits.HasFlag(ContactTraits.Known))
        {
            lock (_events)
                if (ContactLog.Count(_events, e.FactionId, e.EntityId!.Value) > 0)
                    e = e.WithSightings(e.SightingCount, known: true);
        }

        // A contact already known never pauses; a friend's pauses only when the player asked for friendly contacts.
        if (HaltsOn(e.EventType) && !e.ContactTraits.HasFlag(ContactTraits.Known)
            && (e.ContactTraits & ~ContactPauses) == 0 && _masterTimePulse != null)
        {
            _masterTimePulse.PauseTime(_factionId, e);
        }

        lock (_events)
        {
            // A re-sighting moves the contact's one entry to the newest place, with the count of sightings.
            var merged = ContactLog.Merge(_events, e, out int replaced);
            _trimmed += replaced;
            _events.Add(merged);
            _trimmed += EventLogTrim.AfterAppend(_events, merged, Retention, ref _lastAgeTrimDay);
        }
    }

    public void ToggleHaltsOn(EventType eventType)
    {
        SetHaltsOn(eventType, !HaltsOn(eventType));
    }

    public void SetHaltsOn(EventType eventType, bool halt)
    {
        _haltsOn[eventType] = halt;
    }

    public void SetContactPause(ContactTraits trait, bool pause)
    {
        ContactPauses = pause ? ContactPauses | trait : ContactPauses & ~trait;
    }

    public bool HaltsOn(EventType eventType) => _haltsOn.TryGetValue(eventType, out var on) && on;

    public SafeList<Event> GetEvents() => _events;

    [JsonIgnore]
    public long Trimmed => _trimmed;

    [JsonIgnore]
    public EventLogRetention? Retention { get; set; }
}
