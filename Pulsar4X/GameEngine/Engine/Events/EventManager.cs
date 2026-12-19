using System;
using System.Collections.Generic;
using Pulsar4X.Engine;

namespace Pulsar4X.Events;

/// <summary>
/// One game's event bus (<see cref="Game.Events"/>). Each game has its own, so a second game in the same process (the
/// scenario creator's start score, an SM preview) never hears the live game's events or clears its subscribers.
/// </summary>
public class EventManager
{
    private Dictionary<EventType, Action<Event>> _subscribers = new();
    private Action<Event>? _allSubscribers;

    internal EventManager() {}

    /// <summary>
    /// The bus of the game current on this thread (<see cref="Game.Current"/>): the system being processed, else the
    /// game whose scope is entered, else the last game made or loaded on this thread. With no game at all it is an
    /// empty bus nobody listens on, so the event is dropped. Kept only for the movement code that still publishes
    /// through it; everything else uses its own game's <see cref="Game.Events"/>.
    /// </summary>
    [Obsolete("Use the game's own bus: game.Events (entity.Manager.Game.Events).")]
    public static EventManager Instance => Game.Current?.Events ?? new EventManager();

    internal void Clear()
    {
        _subscribers.Clear();
        _allSubscribers = null;
    }

    public void Subscribe(EventType eventType, Action<Event> subscriber)
    {
        if(!_subscribers.ContainsKey(eventType))
        {
            _subscribers[eventType] = subscriber;
        }
        else
        {
            _subscribers[eventType] += subscriber;
        }
    }

    public void Unsubscribe(EventType eventType, Action<Event> subscriber)
    {
        if(_subscribers.ContainsKey(eventType))
        {
            _subscribers[eventType] -= subscriber;
        }
    }

    public void SubscribeAll(Action<Event> subscriber)
    {
        _allSubscribers += subscriber;
    }

    public void UnsubscribeAll(Action<Event> subscriber)
    {
        _allSubscribers -= subscriber;
    }

    public void Publish(Event e)
    {
        if (_subscribers.TryGetValue(e.EventType, out var subscriber))
        {
            subscriber?.Invoke(e);
        }

        _allSubscribers?.Invoke(e);
    }
}
