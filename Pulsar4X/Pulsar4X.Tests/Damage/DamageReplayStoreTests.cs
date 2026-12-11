using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Tests.Damage;

/// <summary>The Hit Replay store's ring buffer.</summary>
[TestFixture]
public class DamageReplayStoreTests
{
    static DamageReplayRecord Record(int target) => new(0, new DateTime(2050, 1, 1), target, "Ship " + target, 1, SimpleDamageEngine.EngineId,
        DamageStatus.Completed, null, new DamageReplayScene("hash", 10, 4, Array.Empty<Vec2d>(), Array.Empty<DamageReplayZone>()),
        Array.Empty<DamageReplayImpact>(), null, Array.Empty<DamageReplaySlot>(), 0, 0, false);

    [Test]
    public void TheStore_KeepsTheNewestUpToItsCapacity_OldestFirst()
    {
        var store = new DamageReplayStore();
        Assert.That(store.Capacity, Is.EqualTo(DamageReplayStore.DefaultCapacity).And.EqualTo(50));
        for (int i = 1; i <= 60; i++)
            store.Add(Record(i));
        var held = store.Snapshot();
        Assert.That(held, Has.Count.EqualTo(50));
        Assert.That(held.Select(r => r.TargetId), Is.EqualTo(Enumerable.Range(11, 50)));
        Assert.That(held.Select(r => r.Sequence), Is.EqualTo(Enumerable.Range(11, 50).Select(i => (long)i)), "the store numbers its records");

        long version = store.Version;
        store.Capacity = 3;
        Assert.That(store.Snapshot().Select(r => r.TargetId), Is.EqualTo(new[] { 58, 59, 60 }), "a lower cap drops the oldest at once");
        store.Add(Record(61));
        Assert.That(store.Snapshot().Select(r => r.TargetId), Is.EqualTo(new[] { 59, 60, 61 }));
        Assert.That(store.Version, Is.GreaterThan(version));

        store.Capacity = 0;
        Assert.That(store.Capacity, Is.EqualTo(1));
        store.Clear();
        Assert.That(store.Count, Is.EqualTo(0));
    }
}
