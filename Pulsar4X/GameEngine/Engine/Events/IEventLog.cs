using Pulsar4X.DataStructures;

namespace Pulsar4X.Events;

public interface IEventLog
{
    public void Subscribe();
    public void Unsubscribe();
    public SafeList<Event> GetEvents();

    /// <summary>
    /// Events removed by <see cref="Retention"/> so far. A reader that keeps a running position reads
    /// <c>Trimmed + GetEvents().Count</c>, which only grows.
    /// </summary>
    public long Trimmed { get; }

    /// <summary>The limits this log keeps to (<see cref="Pulsar4X.Engine.GameSettings.Retention"/>). Not saved: set at creation and after load. Null keeps everything.</summary>
    public Pulsar4X.Engine.EventLogRetention? Retention { get; set; }

    public void ToggleHaltsOn(EventType eventType);
    public void SetHaltsOn(EventType eventType, bool halt);
    public bool HaltsOn(EventType eventType);
}
