using System;
using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Api;
using GameEngine.People;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Comms;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.DoomAsteroid;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Orbital;
using Pulsar4X.People;
using Pulsar4X.Sensors;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// The doom asteroid on officer comms: the home administrator's alert on detection (with the impact date), the surveying
/// captain's report of the alien core, the countdown reminders, and the deflected / shattered / impact briefings, each once
/// per faction. One Warp Tech quickstart for the fixture; each test makes its own rock and starts with no comms on the player.
/// See docs/plans/doom-asteroid-comms.md.
/// </summary>
[TestFixture]
[NonParallelizable]
public class DoomAsteroidCommsTests
{
    Game _game = null!;
    Entity _player = null!;

    [OneTimeSetUp]
    public void CreateGame()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345))!.Value;
        _game = created.game;
        _game.Settings.EnforceSingleThread = true;
        _game.Settings.DamageEngineId = SimpleDamageEngine.EngineId;
        _game.Damage.ResetEngines();
        _player = created.faction;
    }

    [SetUp]
    public void ClearComms()
    {
        if (_player.HasDataBlob<FactionCommsDB>())
            _player.RemoveDataBlob<FactionCommsDB>();
    }

    DateTime Now => _game.TimePulse.GameGlobalDateTime;

    Entity HomeColony => (_player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB))).Colonies.First(c => c.IsValid);

    Entity HomeBody => (HomeColony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity;

    int Administrator => (HomeColony.TryGetDataBlob<AdminSpaceDB>(out var adminSpaceDB) ? adminSpaceDB : throw new KeyNotFoundException(nameof(AdminSpaceDB))).CommanderSeats.First(s => s.CommanderID >= 0).CommanderID;

    Entity Rock(double years) => AsteroidFactory.CreateDoomAsteroid((StarSystem)HomeBody.Manager!, HomeBody, years);

    /// <summary>The hourly reflection pass on the rock, then the home colony's sensor scan (what the clock does in play).</summary>
    void Scan(Entity rock)
    {
        new SensorReflectionProcessor().ProcessEntity(rock, 3600);
        new SensorScan().TriggerProcess(HomeColony, Now);
    }

    CommsMessage? Message(string key) => FactionComms.Of(_player).Messages.SingleOrDefault(m => m.DedupeKey == key);

    [Test]
    public void SeeingTheRock_PostsTheAdministratorsAlert_WithTheImpactDate_Once()
    {
        // Three days out the home colony's Passive Scanner sees the sunlight it reflects.
        var rock = Rock(0.01);
        if (!rock.TryGetDataBlob<DoomsdayAsteroidDB>(out var doom)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
        Assert.That(Message($"asteroid-alert:{rock.Id}"), Is.Null);
        Scan(rock);

        new DoomAsteroidProcessor().ProcessEntity(rock, 3600);
        new DoomAsteroidProcessor().ProcessEntity(rock, 3600);

        Assert.That(doom.DetectedBy.ContainsKey(_player.Id), Is.True);
        var alert = Message($"asteroid-alert:{rock.Id}");
        Assert.That(alert, Is.Not.Null);
        Assert.That(alert!.Category, Is.EqualTo(CommsCategory.Alert));
        Assert.That(alert.SpeakerRole, Is.EqualTo(CommsSpeakerRole.Administrator));
        Assert.That(alert.SpeakerEntityId, Is.EqualTo(Administrator));
        Assert.That(alert.FocusEntityId, Is.EqualTo(rock.Id));
        Assert.That(alert.Body, Does.Contain(doom.PredictedImpactDate.ToString("yyyy-MM-dd")).And.Contain(doom.TargetName));
        Assert.That(FactionComms.Of(_player).Messages.Count(m => m.Category == CommsCategory.Alert), Is.EqualTo(1), "alerted once");
    }

    [Test]
    public void AFactionWithNothingInRange_DoesNotSeeTheRock()
    {
        var rock = Rock(0.01);
        var nobody = FactionFactory.CreateFaction(_game, "Nobody Watching");
        Assert.That(DoomAsteroidComms.CanSee(rock, _player), Is.False, "not before a sensor has scanned it");
        Scan(rock);

        Assert.That(DoomAsteroidComms.CanSee(rock, nobody), Is.False);
        Assert.That(DoomAsteroidComms.CanSee(rock, _player), Is.True);
    }

    [Test]
    public void SeeingTheRock_PausesThePlayersClock_Once_WhenItsLogHaltsOnIt()
    {
        if (!_player.TryGetDataBlob<FactionInfoDB>(out var playerFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var log = playerFactionInfoDB.EventLog;
        log.SetHaltsOn(EventType.DoomAsteroidDetected, true);
        // A new hostile contact pauses too by default (184cbe15a), and the scan makes the rock one; this is about the rock's own event.
        bool contactHalts = log.HaltsOn(EventType.ContactGained);
        log.SetHaltsOn(EventType.ContactGained, false);
        try
        {
            _game.TimePulse.TimeStep(Now); // clears any earlier pause reason without moving the clock
            var rock = Rock(0.01);
            Scan(rock);

            new DoomAsteroidProcessor().ProcessEntity(rock, 3600);
            new DoomAsteroidProcessor().ProcessEntity(rock, 3600);

            var reason = _game.TimePulse.GetPauseReason(_player.Id);
            Assert.That(reason?.Event.EventType, Is.EqualTo(EventType.DoomAsteroidDetected));
            Assert.That(reason!.Event.EntityId, Is.EqualTo(rock.Id));
            Assert.That(reason.OthersCount, Is.EqualTo(0), "paused once");
        }
        finally
        {
            log.SetHaltsOn(EventType.DoomAsteroidDetected, false);
            log.SetHaltsOn(EventType.ContactGained, contactHalts);
        }
    }

    [Test]
    public void FindingTheAlienCore_IsReportedByTheSurveyingCaptain_Once()
    {
        var rock = Rock(30);
        var ship = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            .Last(s => s.FactionOwnerID == _player.Id && (s.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB) ? shipInfoDB : throw new KeyNotFoundException(nameof(ShipInfoDB))).CommanderID >= 0);

        Assert.That(DoomAsteroidScan.Scan(rock, _player.Id, Now, ship), Is.True);
        Assert.That(DoomAsteroidScan.Scan(rock, _player.Id, Now, ship), Is.False);

        var report = Message($"doom-alien-tech:{rock.Id}");
        Assert.That(report, Is.Not.Null);
        Assert.That(report!.Category, Is.EqualTo(CommsCategory.Discovery));
        Assert.That(report.SpeakerRole, Is.EqualTo(CommsSpeakerRole.Captain));
        if (!ship.TryGetDataBlob<ShipInfoDB>(out var shipShipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
        Assert.That(report.SpeakerEntityId, Is.EqualTo(shipShipInfoDB.CommanderID), "the surveying ship's captain");
        Assert.That(report.FocusEntityId, Is.EqualTo(rock.Id));
        Assert.That(report.Body, Does.Contain("on purpose"));
        Assert.That(FactionComms.Of(_player).Messages.Count(m => m.Category == CommsCategory.Discovery), Is.EqualTo(1));
        if (!rock.TryGetDataBlob<DoomsdayAsteroidDB>(out var doomsdayAsteroidDB)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
        Assert.That(doomsdayAsteroidDB.DetectedBy.ContainsKey(_player.Id), Is.True, "a survey also finds the rock");
    }

    [Test]
    public void Countdown_RemindsAtTenYearsAndOneYear_OnlyForFactionsThatFoundItEarlier()
    {
        var rock = Rock(12);
        if (!rock.TryGetDataBlob<DoomsdayAsteroidDB>(out var doom)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
        DoomAsteroidComms.Detected(rock, _player.Id, Now);
        var impact = doom.PredictedImpactDate;

        DoomAsteroidComms.CheckCountdown(rock, doom, impact.AddYears(-11));
        Assert.That(FactionComms.Of(_player).Messages.Any(m => m.DedupeKey!.StartsWith("doom-countdown")), Is.False, "nothing before the mark");

        DoomAsteroidComms.CheckCountdown(rock, doom, impact.AddYears(-9));
        DoomAsteroidComms.CheckCountdown(rock, doom, impact.AddYears(-8));
        Assert.That(Message($"doom-countdown-10:{rock.Id}"), Is.Not.Null);
        Assert.That(Message($"doom-countdown-1:{rock.Id}"), Is.Null);

        DoomAsteroidComms.CheckCountdown(rock, doom, impact.AddDays(-100));
        var last = Message($"doom-countdown-1:{rock.Id}");
        Assert.That(last, Is.Not.Null);
        Assert.That(last!.SpeakerEntityId, Is.EqualTo(Administrator));
        Assert.That(last.Category, Is.EqualTo(CommsCategory.Alert));

        // A rock first seen five years out skips the ten-year reminder.
        var late = Rock(5);
        DoomAsteroidComms.Detected(late, _player.Id, Now);
        if (!late.TryGetDataBlob<DoomsdayAsteroidDB>(out var lateDoomsdayAsteroidDB)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
        DoomAsteroidComms.CheckCountdown(late, lateDoomsdayAsteroidDB, Now.AddYears(3));
        Assert.That(Message($"doom-countdown-10:{late.Id}"), Is.Null);
    }

    // Was AShatteredRock_IsBriefed_ToFactionsThatKnewOfIt ("safe"): since the splitting doom asteroid (2026-12-18) a split is an
    // alert that the pieces can still hit.
    [Test]
    public void ASplitRock_IsBriefed_ToFactionsThatKnewOfIt()
    {
        var rock = Rock(30);
        int id = rock.Id;
        DoomAsteroidComms.Detected(rock, _player.Id, Now);
        var impact = ShipFacing.GetFacing(rock, rock.StarSysDateTime).ImpactFrom(new Vector3(1, 0, 0));

        _game.Damage.ResolveAndApply(rock, new DamageEvent[] { new BlastHit(impact, 4.184e15, 0, "nuke") });

        Assert.That(rock.IsValid, Is.False, "split: the pieces carry on");
        var report = Message($"doom-split:{id}");
        Assert.That(report, Is.Not.Null);
        Assert.That(report!.SpeakerEntityId, Is.EqualTo(Administrator));
        Assert.That(report.Category, Is.EqualTo(CommsCategory.Alert));
        Assert.That(report.Body, Does.Contain("pieces").And.Contain("can still hit"));
        Assert.That(FactionComms.Of(_player).Messages.Count(m => m.DedupeKey!.StartsWith("doom-split")), Is.EqualTo(1));
    }

    [Test]
    public void ADeflectedRock_IsBriefed_EvenToTheShooterThatNeverSawItComing()
    {
        var rock = Rock(50);
        var shooter = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>()).First(s => s.FactionOwnerID == _player.Id);
        var impact = ShipFacing.GetFacing(rock, rock.StarSysDateTime).ImpactFrom(new Vector3(1, 0, 0));

        _game.Damage.ResolveAndApply(rock, new DamageEvent[] { new KineticHit(impact, 100_000, new Vec3d(-20000, 0, 0), SourceId: "impactor") }, shooter);

        if (!rock.TryGetDataBlob<DoomsdayAsteroidDB>(out var rockDoomsdayAsteroidDB)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
        Assert.That(rockDoomsdayAsteroidDB.State, Is.EqualTo(DoomAsteroidState.Deflected));
        var report = Message($"doom-deflected:{rock.Id}");
        Assert.That(report, Is.Not.Null);
        Assert.That(report!.Body, Does.Contain("km"));
        Assert.That(report.FocusEntityId, Is.EqualTo(rock.Id));
    }

    [Test]
    public void AnImpact_IsBriefedSombrely_ToFactionsOnTheTarget_Once()
    {
        var rock = Rock(40);
        if (!rock.TryGetDataBlob<DoomsdayAsteroidDB>(out var doomsdayAsteroidDB)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
        Assert.That(doomsdayAsteroidDB.DetectedBy.ContainsKey(_player.Id), Is.False);

        Assert.That(DoomAsteroidProcessor.Impact(rock), Is.True);
        DoomAsteroidComms.Outcome(rock, null, Now);

        var report = Message($"doom-impacted:{rock.Id}");
        Assert.That(report, Is.Not.Null, "the player has a colony on the target");
        Assert.That(report!.Category, Is.EqualTo(CommsCategory.Alert));
        Assert.That(report.SpeakerEntityId, Is.EqualTo(Administrator));
        Assert.That(report.Body, Does.Contain("megatons").And.Contain("survivors"));
        Assert.That(FactionComms.Of(_player).Messages.Count(m => m.DedupeKey!.StartsWith("doom-impacted")), Is.EqualTo(1));
    }
}
