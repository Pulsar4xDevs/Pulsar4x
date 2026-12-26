using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Tests.Weapons;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests;

/// <summary>
/// Combat in the ship's log: what a ship fired (bursts on one line), what its missiles report back, and the hits it
/// took, linked to the hit's replay.
/// </summary>
[TestFixture]
[NonParallelizable]
public class ShipCombatLogTests
{
    OrdnanceTestKit _kit = null!;
    Entity _enemy = null!;
    OrdnanceDesign _dart = null!;

    [OneTimeSetUp]
    public void Quickstart()
    {
        _kit = OrdnanceTestKit.Quickstart();
        _enemy = _kit.Enemy();
        _dart = _kit.Missile("dart", 20, (_kit.Srb(), 1), (_kit.Explosive(), 1));
    }

    [SetUp]
    public void DefaultSink() => MissileImpactSinks.Register(_kit.Game, new DamageMissileImpactSink(_kit.Game));

    static List<ShipLogEntry> Log(Entity entity)
        => entity.TryGetDataBlob<ShipLogDB>(out var book) ? book.Entries : new List<ShipLogEntry>();

    // ---- outgoing fire ----

    [Test]
    public void MissileLaunches_AtOneTarget_AddUpOnOneLine_UntilTheBurstEnds()
    {
        var ship = _kit.Ship(_kit.Faction, "Shooter");
        var target = _kit.Ship(_enemy, "Donnager");
        var t0 = ship.StarSysDateTime;

        ShipCombatLog.NoteMissilesFired(ship, target, "Hornet", 4, t0);
        ShipCombatLog.NoteMissilesFired(ship, target, "Hornet", 2, t0 + TimeSpan.FromSeconds(30));
        Assert.That(Log(ship).Select(e => e.Text), Is.EqualTo(new[] { "Fired 6 Hornet at Donnager." }));
        Assert.That(Log(ship)[0].At, Is.EqualTo(t0), "the line keeps the time the burst began");
        Assert.That(Log(ship)[0].Kind, Is.EqualTo(ShipLogKind.Action));
        Assert.That(Log(ship)[0].Category, Is.EqualTo(LogCategory.WeaponsFire), "a launch is weapons fire, like a gun burst");

        // Past the gap a new burst gets its own line, even with the same words as the last.
        ShipCombatLog.NoteMissilesFired(ship, target, "Hornet", 6, t0 + TimeSpan.FromSeconds(30) + ShipCombatLog.BurstGap + TimeSpan.FromSeconds(1));
        Assert.That(Log(ship).Select(e => e.Text), Is.EqualTo(new[] { "Fired 6 Hornet at Donnager.", "Fired 6 Hornet at Donnager." }));
    }

    [Test]
    public void BeamAndGunFire_EveryTick_IsOneLinePerWeaponAndTarget()
    {
        var ship = _kit.Ship(_kit.Faction, "Gunship");
        var a = _kit.Ship(_enemy, "Alpha");
        var b = _kit.Ship(_enemy, "Bravo");
        var t0 = ship.StarSysDateTime;

        for (int s = 0; s < 5; s++)
        {
            var at = t0 + TimeSpan.FromSeconds(s);
            ShipCombatLog.NoteWeaponFired(ship, a, "Laser", 1, "pulse", at);
            ShipCombatLog.NoteWeaponFired(ship, a, "Railgun", 4, "round", at);
        }
        ShipCombatLog.NoteWeaponFired(ship, b, "Laser", 1, "pulse", t0 + TimeSpan.FromSeconds(5));

        Assert.That(Log(ship).Select(e => e.Text), Is.EqualTo(new[]
        {
            "Fired Laser at Alpha: 5 pulses.",
            "Fired Railgun at Alpha: 20 rounds.",
            "Fired Laser at Bravo: 1 pulse.",
        }));
        if (!ship.TryGetDataBlob<ShipLogDB>(out var shipLogDB)) throw new KeyNotFoundException(nameof(ShipLogDB));
        Assert.That(shipLogDB.Bursts, Has.Count.EqualTo(3));

        // A later burst starts a new line and the ended bursts are dropped from the table.
        var later = t0 + TimeSpan.FromMinutes(10);
        ShipCombatLog.NoteWeaponFired(ship, a, "Laser", 1, "pulse", later);
        Assert.That(Log(ship), Has.Count.EqualTo(4));
        Assert.That(Log(ship)[^1].Text, Is.EqualTo("Fired Laser at Alpha: 1 pulse."));
        Assert.That(Log(ship)[^1].Category, Is.EqualTo(LogCategory.WeaponsFire));
        if (!ship.TryGetDataBlob<ShipLogDB>(out var shipShipLogDB)) throw new KeyNotFoundException(nameof(ShipLogDB));
        Assert.That(shipShipLogDB.Bursts, Has.Count.EqualTo(1));
    }

    // ---- missile reports ----

    Entity MissileFrom(Entity launcher, Entity target, Vector3 from, Vector3 to)
    {
        var missile = _kit.MissileInFlight(_dart, target, from);
        if (!missile.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        if (!target.TryGetDataBlob<PositionDB>(out var targetPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        positionDB.AbsolutePosition = targetPositionDB.AbsolutePosition + to;
        if (!missile.TryGetDataBlob<MissileGuidanceDB>(out var missileGuidanceDB)) throw new KeyNotFoundException(nameof(MissileGuidanceDB));
        missileGuidanceDB.LaunchedById = launcher.Id;
        return missile;
    }

    static string LastFrom(Entity launcher) => Log(launcher).Last(e => e.Kind == ShipLogKind.From).Text;

    [Test]
    public void ContactDetonation_ReportsTheHitToTheLauncher_AndTheTargetLogsIt()
    {
        var launcher = _kit.Ship(_kit.Faction, "Launcher");
        var target = _kit.Ship(_enemy, "Target One");
        var missile = MissileFrom(launcher, target, new Vector3(20_000, 0, 0), Vector3.Zero);

        new MissileGuidanceProcessor().ProcessEntity(missile, 5);

        Assert.That(missile.IsValid, Is.False);
        var report = Log(launcher).Single(e => e.Kind == ShipLogKind.From);
        Assert.That(report.Text, Does.StartWith("From dart — "));
        Assert.That(report.Text, Does.Contain("Target One"));
        Assert.That(report.Text, Does.Match("hit Target One \\(Contact\\)|destroyed Target One"));
        Assert.That(report.OtherEntityId, Is.EqualTo(missile.Id));
        Assert.That(report.Category, Is.EqualTo(LogCategory.Outgoing), "what our missile did to someone else");
        if (target.IsValid)
        {
            Assert.That(Log(target).Single().Text, Does.StartWith("Hit by a missile ("), "the launcher is not on the target's sensors, so not named");
            Assert.That(Log(target).Single().Category, Is.EqualTo(LogCategory.Incoming), "a hit taken");
        }
    }

    [Test]
    public void AMissileHit_CarriesTheTargetsOwner_SoTheGameLogFilesItOutgoingForUsAndIncomingForThem()
    {
        var launcher = _kit.Ship(_kit.Faction, "Launcher");
        var target = _kit.Ship(_enemy, "Target Two");
        var missile = MissileFrom(launcher, target, new Vector3(20_000, 0, 0), Vector3.Zero);
        var published = new List<Pulsar4X.Events.Event>();
        void Collect(Pulsar4X.Events.Event e) => published.Add(e);
        _kit.Game.Events.SubscribeAll(Collect);
        try { new MissileGuidanceProcessor().ProcessEntity(missile, 5); }
        finally { _kit.Game.Events.UnsubscribeAll(Collect); }

        var hit = published.Single(e => e.EventType is Pulsar4X.Events.EventType.TargetHit or Pulsar4X.Events.EventType.TargetDestroyed);
        Assert.That(hit.FactionId, Is.EqualTo(_kit.Faction.Id), "the firer");
        Assert.That(hit.TargetFactionId, Is.EqualTo(_enemy.Id), "the target's owner");
        var projector = new GameProjector(_kit.Game);
        Assert.That(Pulsar4X.Client.LogFilter.CategoryOf(projector.ProjectLogEvent(hit, _kit.Faction.Id), _kit.Faction.Id), Is.EqualTo(LogCategory.Outgoing));
        Assert.That(Pulsar4X.Client.LogFilter.CategoryOf(projector.ProjectLogEvent(hit, _enemy.Id), _enemy.Id), Is.EqualTo(LogCategory.Incoming));
    }

    [Test]
    public void LostTarget_ReportsToTheLauncher()
    {
        var launcher = _kit.Ship(_kit.Faction, "Launcher");
        var target = _kit.Ship(_enemy, "Ghost");
        var missile = MissileFrom(launcher, target, new Vector3(40_000, 0, 0), new Vector3(30_000, 0, 0));
        if (!missile.TryGetDataBlob<MissileGuidanceDB>(out var missileMissileGuidanceDB)) throw new KeyNotFoundException(nameof(MissileGuidanceDB));
        missileMissileGuidanceDB.TargetId = 987_654_321;

        new MissileGuidanceProcessor().ProcessEntity(missile, 5);

        Assert.That(missile.IsValid, Is.False);
        Assert.That(LastFrom(launcher), Is.EqualTo("From dart — lost its target and self-destructed."));
    }

    [Test]
    public void FlightTimeLimit_ReportsTheExpiry()
    {
        var launcher = _kit.Ship(_kit.Faction, "Launcher");
        var target = _kit.Ship(_enemy, "Far Away");
        var missile = MissileFrom(launcher, target, new Vector3(40_000, 0, 0), new Vector3(30_000, 0, 0));
        if (!missile.TryGetDataBlob<MissileGuidanceDB>(out var missileGuidanceDB)) throw new KeyNotFoundException(nameof(MissileGuidanceDB));
        missileGuidanceDB.MaxFlightTime_s = 10;

        new MissileGuidanceProcessor().ProcessEntity(missile, 5);

        Assert.That(missile.IsValid, Is.False);
        Assert.That(LastFrom(launcher), Is.EqualTo("From dart — reached its flight time limit and self-destructed short of Far Away."));
    }

    [Test]
    public void Overshoot_ReportsAMiss_ButACoastingMissileStillClosingReportsNothing()
    {
        var launcher = _kit.Ship(_kit.Faction, "Launcher");
        var target = _kit.Ship(_enemy, "Dodger");

        // Dry and coasting, still closing: still on its way, not a miss.
        var closing = MissileFrom(launcher, target, new Vector3(40_000, 0, 0), new Vector3(30_000, 0, 0));
        new MissileGuidanceProcessor().ProcessEntity(closing, 5);
        Assert.That(closing.IsValid, Is.True);
        Assert.That(Log(launcher).Where(e => e.Kind == ShipLogKind.From), Is.Empty);

        // Past the target, nothing left to burn, range opening: it self-destructs and says so.
        var past = MissileFrom(launcher, target, new Vector3(20_000, 0, 0), new Vector3(30_000, 0, 0));
        new MissileGuidanceProcessor().ProcessEntity(past, 5);
        Assert.That(past.IsValid, Is.False);
        Assert.That(LastFrom(launcher), Is.EqualTo("From dart — missed Dodger and self-destructed."));
        closing.Destroy();
    }

    [Test]
    public void PointDefence_ShootDown_IsReportedWithTheDefender()
    {
        var launcher = _kit.Ship(_kit.Faction, "Launcher");
        var defender = _kit.Ship(_enemy, "Wall");
        _kit.Info.Data.Unlock("point-defence-mount");
        var mount = _kit.Part("point-defence-mount", d => d.ComponentDesignProperties["Rate of Fire"].SetValueFromInput(20));
        defender.AddComponent(mount);
        Assert.That(PointDefenceProcessor.SetMode(defender, PointDefenceMode.PointDefence), Is.True);
        var missile = MissileFrom(launcher, defender, new Vector3(20_000, 0, 0), Vector3.Zero);

        new MissileGuidanceProcessor().ProcessEntity(missile, 5);

        Assert.That(missile.IsValid, Is.False);
        Assert.That(LastFrom(launcher), Is.EqualTo("From dart — shot down by point defence of Wall."));
    }

    [Test]
    public void LauncherGone_TheMissileEndsQuietly()
    {
        var launcher = _kit.Ship(_kit.Faction, "Doomed Launcher");
        var target = _kit.Ship(_enemy, "Ghost");
        var missile = MissileFrom(launcher, target, new Vector3(40_000, 0, 0), new Vector3(30_000, 0, 0));
        if (!missile.TryGetDataBlob<MissileGuidanceDB>(out var missileGuidanceDB)) throw new KeyNotFoundException(nameof(MissileGuidanceDB));
        missileGuidanceDB.TargetId = 987_654_321;
        launcher.Destroy();

        Assert.DoesNotThrow(() => new MissileGuidanceProcessor().ProcessEntity(missile, 5));
        Assert.That(missile.IsValid, Is.False);
    }

    // ---- hits taken ----

    static BeamHit Beam(Entity target, Entity attacker)
        => new(ShipFacing.GetFacing(target, target.StarSysDateTime).ImpactFrom(new Vector3(-1, 0, 0)), 2e6, 1, 700, 0.05, attacker.Id.ToString());

    [Test]
    public void HitTaken_IsLoggedWithTheReplayLink_AndProjected()
    {
        var ship = _kit.Ship(_kit.Faction, "Ours");
        var attacker = _kit.Ship(_kit.Faction, "Friendly Fire");
        Assume.That(_kit.Game.Damage.ShouldCaptureReplay(ship), Is.True, "a player's ship is captured");

        var applied = _kit.Game.Damage.ResolveAndApply(ship, new DamageEvent[] { Beam(ship, attacker) }, attacker);
        Assume.That(applied.ShipDestroyed, Is.False);

        var entry = Log(ship).Single();
        var record = _kit.Game.Damage.Replays.Snapshot().Last();
        Assert.That(entry.Kind, Is.EqualTo(ShipLogKind.Own));
        Assert.That(entry.Text, Does.StartWith("Hit by a beam from Friendly Fire (1 impact): "));
        Assert.That(entry.OtherEntityId, Is.EqualTo(attacker.Id));
        Assert.That(entry.ReplaySequence, Is.EqualTo(record.Sequence));
        Assert.That(record.TargetId, Is.EqualTo(ship.Id));
        Assert.That(record.GameTime, Is.EqualTo(entry.At), "the viewer matches the line to its record by target and time");

        var line = new GameProjector(_kit.Game).ProjectEntity(ship, ship.FactionOwnerID).GetView<ShipLogView>()!.Lines.Single();
        Assert.That(line.ReplaySequence, Is.EqualTo(record.Sequence));
        Assert.That(line.Text, Is.EqualTo(entry.Text));
    }

    [Test]
    public void HitTaken_WithoutACapturedReplay_HasNoLink_AndAnUnseenAttackerIsNotNamed()
    {
        var ship = _kit.Ship(_enemy, "Theirs");
        var attacker = _kit.Ship(_kit.Faction, "Sniper");
        Assume.That(_kit.Game.Damage.ShouldCaptureReplay(ship), Is.False);

        _kit.Game.Damage.ResolveAndApply(ship, new DamageEvent[] { Beam(ship, attacker) }, attacker, "Railgun");
        Assume.That(ship.IsValid, Is.True);

        var entry = Log(ship).Single();
        Assert.That(entry.Text, Does.StartWith("Hit by Railgun (1 impact): "));
        Assert.That(entry.ReplaySequence, Is.EqualTo(-1));
    }

    [Test]
    public void ReplaySequence_IsLeftOutOfTheSave_WhenThereIsNone()
    {
        var none = new ShipLogEntry { Text = "Fired Laser at X: 1 pulse." };
        var linked = new ShipLogEntry { Text = "Hit by a beam (1 impact): 1 component damaged.", ReplaySequence = 7 };

        Assert.That(JsonConvert.SerializeObject(none), Does.Not.Contain("ReplaySequence"));
        Assert.That(JsonConvert.SerializeObject(linked), Does.Contain("\"ReplaySequence\":7"));
        Assert.That(JsonConvert.DeserializeObject<ShipLogEntry>("{\"Text\":\"old line\"}")!.ReplaySequence, Is.EqualTo(-1));
        Assert.That(JsonConvert.DeserializeObject<ShipLogEntry>(JsonConvert.SerializeObject(linked))!.ReplaySequence, Is.EqualTo(7));
        Assert.That(((ShipLogDB)new ShipLogDB { Entries = { linked } }.Clone()).Entries[0].ReplaySequence, Is.EqualTo(7));
    }
}
