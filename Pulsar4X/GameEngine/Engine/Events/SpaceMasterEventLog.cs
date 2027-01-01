using System;
using Newtonsoft.Json;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;

namespace Pulsar4X.Events;

public class SpaceMasterEventLog : IEventLog
{
    [JsonProperty]
    private SafeList<Event> _events = new ();

    [JsonProperty]
    private long _trimmed;

    private DateTime _lastAgeTrimDay;

    private SpaceMasterEventLog() { }

    public static SpaceMasterEventLog Create(EventLogRetention? retention = null)
    {
        return new SpaceMasterEventLog() { Retention = retention };
    }

    public SafeList<Event> GetEvents() => _events;

    [JsonIgnore]
    public long Trimmed => _trimmed;

    [JsonIgnore]
    public EventLogRetention? Retention { get; set; }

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

    public void ToggleHaltsOn(EventType eventType)
    {
        // Do nothing, the SM log shouldn't ever halt the game
    }

    public void SetHaltsOn(EventType eventType, bool halt)
    {
        // Do nothing, the SM log shouldn't ever halt the game
    }

    public bool HaltsOn(EventType eventType)
    {
        return false;
    }

    private void OnEvent(Event e)
    {
        lock (_events)
        {
            var merged = ContactLog.Merge(_events, e, out int replaced);
            _trimmed += replaced;
            _events.Add(merged);
            _trimmed += EventLogTrim.AfterAppend(_events, merged, Retention, ref _lastAgeTrimDay);
        }
    }
}
