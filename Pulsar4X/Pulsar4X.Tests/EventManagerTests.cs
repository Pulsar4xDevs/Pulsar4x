using System;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Events;

namespace Pulsar4X.Tests;

[TestFixture]
public class EventManagerTests
{
    EventManager _events = null!;

    [SetUp]
    public void SetUp()
    {
        _events = new EventManager();
    }

    [Test]
    public void ResearchCompleted_subscriber_does_not_receive_GeoSurveyCompleted()
    {
        var received = new List<EventType>();
        void OnEvent(Event e) => received.Add(e.EventType);

        _events.Subscribe(EventType.ResearchCompleted, OnEvent);
        _events.Publish(Event.Create(EventType.GeoSurveyCompleted, DateTime.UtcNow, "geo"));
        _events.Publish(Event.Create(EventType.FuelExhausted, DateTime.UtcNow, "fuel"));
        _events.Publish(Event.Create(EventType.ResearchCompleted, DateTime.UtcNow, "research"));

        Assert.That(received, Is.EqualTo(new[] { EventType.ResearchCompleted }));
    }

    [Test]
    public void SubscribeAll_receives_both_types_and_unsubscribe_stops_delivery()
    {
        var received = new List<EventType>();
        void OnEvent(Event e) => received.Add(e.EventType);

        _events.SubscribeAll(OnEvent);
        _events.Publish(Event.Create(EventType.ResearchCompleted, DateTime.UtcNow, "research"));
        _events.Publish(Event.Create(EventType.GeoSurveyCompleted, DateTime.UtcNow, "geo"));
        Assert.That(received, Is.EqualTo(new[] { EventType.ResearchCompleted, EventType.GeoSurveyCompleted }));

        _events.UnsubscribeAll(OnEvent);
        _events.Publish(Event.Create(EventType.FuelExhausted, DateTime.UtcNow, "fuel"));
        Assert.That(received, Is.EqualTo(new[] { EventType.ResearchCompleted, EventType.GeoSurveyCompleted }));
    }
}
