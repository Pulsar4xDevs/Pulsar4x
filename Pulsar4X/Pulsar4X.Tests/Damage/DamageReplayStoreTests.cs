using System;
using System.Linq;
using System.Collections.Generic;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Orbital;
using Pulsar4X.Tests.Weapons;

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

    [Test]
    public void TheStore_KeepsWhatHitTheShip_NullWhenNotGiven()
    {
        var store = new DamageReplayStore();
        store.Add(Record(1));
        store.Add(Record(2) with { Summary = "Hit by Railgun from MCRN Donnager" });
        var held = store.Snapshot();
        Assert.That(held[0].Summary, Is.Null);
        Assert.That(held[1].Summary, Is.EqualTo("Hit by Railgun from MCRN Donnager"));
    }
}

/// <summary>A recorded hit carries the opening of the ship's log line, so the viewer shows what hit it.</summary>
[TestFixture]
[NonParallelizable]
public class DamageReplaySummaryTests
{
    OrdnanceTestKit _kit = null!;

    [OneTimeSetUp]
    public void Quickstart() => _kit = OrdnanceTestKit.Quickstart();

    static BeamHit Beam(Entity target, Entity attacker)
        => new(ShipFacing.GetFacing(target, target.StarSysDateTime).ImpactFrom(new Vector3(-1, 0, 0)), 2e6, 1, 700, 0.05, attacker.Id.ToString());

    [Test]
    public void ARecordedHit_NamesTheWeaponAndAttacker_AsTheLogDoes()
    {
        var ship = _kit.Ship(_kit.Faction, "Ours");
        var attacker = _kit.Ship(_kit.Faction, "MCRN Donnager");
        Assume.That(_kit.Game.Damage.ShouldCaptureReplay(ship), Is.True, "a player's ship is captured");

        var applied = _kit.Game.Damage.ResolveAndApply(ship, new DamageEvent[] { Beam(ship, attacker) }, attacker, "Mk-7 High-Velocity Railgun");
        Assume.That(applied.ShipDestroyed, Is.False);

        var record = _kit.Game.Damage.Replays.Snapshot().Last();
        if (!ship.TryGetDataBlob<ShipLogDB>(out var shipLogDB)) throw new KeyNotFoundException(nameof(ShipLogDB));
        var line = shipLogDB.Entries.Last();
        Assert.That(record.Summary, Is.EqualTo("Hit by Mk-7 High-Velocity Railgun from MCRN Donnager"));
        Assert.That(line.Text, Does.StartWith(record.Summary + " ("));
    }
}
