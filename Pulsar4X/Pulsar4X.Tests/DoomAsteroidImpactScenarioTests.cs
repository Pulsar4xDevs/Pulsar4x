using System;
using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Comms;
using Pulsar4X.Damage;
using Pulsar4X.DoomAsteroid;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Sensors;

namespace Pulsar4X.Tests;

/// <summary>
/// The "Doom Asteroid Impact (Test)" scenario: Sol with the doom asteroid already detected and about three days from Earth.
/// Run with the player's halts the client turns on, the clock stops at the impact with the sombre briefing posted.
/// See docs/plans/doom-asteroid-comms.md.
/// </summary>
[TestFixture]
[NonParallelizable]
public class DoomAsteroidImpactScenarioTests
{
    [Test]
    public void TheScenario_StartsDetected_AndPausesAtTheImpactAboutThreeDaysOut()
    {
        var created = DoomImpactStart.Create();
        var game = created.Game;
        var player = created.Faction;
        game.Settings.EnforceSingleThread = true;
        game.Settings.DamageEngineId = SimpleDamageEngine.EngineId;
        game.Damage.ResetEngines();
        // Viewed in the client, Sol runs in the foreground: the doom processor runs hourly, not every ten hours.
        created.System.IncrementExternalObserver(priority: true);
        if (!player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var log = factionInfoDB.EventLog;
        log.SetHaltsOn(EventType.DoomAsteroidDetected, true);
        log.SetHaltsOn(EventType.DoomAsteroidImpact, true);

        var start = game.TimePulse.GameGlobalDateTime;
        var doom = created.System.GetAllDataBlobsOfType<DoomsdayAsteroidDB>().Single();
        var rock = doom.OwningEntity!;
        Assert.That(doom.TargetBodyId, Is.EqualTo(created.Body.Id));
        Assert.That(doom.PredictedImpactDate, Is.EqualTo(start.AddDays(3)).Within(TimeSpan.FromMinutes(1)));
        Assert.That(doom.DetectedBy.ContainsKey(player.Id), Is.True, "already detected at the start");
        Assert.That(FactionComms.Of(player).Messages.Any(m => m.DedupeKey == $"asteroid-alert:{rock.Id}"), Is.True);

        var limit = start.AddDays(5);
        while (doom.IsThreat && game.TimePulse.GameGlobalDateTime < limit)
        {
            game.TimePulse.TimeStep(limit);
            Assert.That(game.TimePulse.LastFault, Is.Null, game.TimePulse.LastFault?.Report);
        }

        Assert.That(doom.State, Is.EqualTo(DoomAsteroidState.Impacted));
        var hit = log.GetEvents().Single(e => e.EventType == EventType.DoomAsteroidImpact);
        Assert.That(hit.StarDate, Is.GreaterThan(start.AddDays(2)).And.LessThanOrEqualTo(doom.PredictedImpactDate.AddHours(1)));
        var reason = game.TimePulse.GetPauseReason(player.Id);
        Assert.That(reason?.Event.EventType, Is.EqualTo(EventType.DoomAsteroidImpact), "the impact stopped the clock");
        Assert.That(game.TimePulse.GameGlobalDateTime, Is.LessThan(limit), "the clock stopped before the step's end");
        Assert.That(game.TimePulse.GameGlobalDateTime - hit.StarDate, Is.LessThan(TimeSpan.FromHours(2)));
        var briefing = FactionComms.Of(player).Messages.Single(m => m.DedupeKey == $"doom-impacted:{rock.Id}");
        Assert.That(briefing.Category, Is.EqualTo(CommsCategory.Alert));
    }

    [Test]
    public void TheScenario_SetsEllie_FromItsData()
    {
        var created = DoomImpactStart.Create();
        var doom = created.System.GetAllDataBlobsOfType<DoomsdayAsteroidDB>().Single();
        double density = created.Game.StartingGameData.ParticleMaterials["rock"].Density;
        Assert.That(doom.RadiusM, Is.EqualTo(2750).Within(1e-6));
        Assert.That(doom.MassKg, Is.EqualTo(4.0 / 3 * Math.PI * Math.Pow(2750, 3) * density).Within(1e-6 * doom.MassKg));
        Assert.That(doom.ImpactSpeedMs, Is.EqualTo(17000).Within(1));
        Assert.That(doom.ImpactAngleDeg, Is.EqualTo(45));
        Assert.That(AsteroidFactory.DoomMassAndRadius(null, null, null), Is.EqualTo((AsteroidFactory.DefaultDoomMassKg, AsteroidFactory.DefaultDoomRadiusM)));
    }

    [Test]
    public void TheScenario_HomeSensorsPickUpTheRockByItsReflection_InTheFirstHours()
    {
        var created = DoomImpactStart.Create();
        var game = created.Game;
        game.Settings.EnforceSingleThread = true;
        game.Settings.DamageEngineId = SimpleDamageEngine.EngineId;
        game.Damage.ResetEngines();
        created.System.IncrementExternalObserver(priority: true);
        var rock = created.System.GetAllDataBlobsOfType<DoomsdayAsteroidDB>().Single().OwningEntity!;
        // The start marks it detected, so it is tracked (a contact) from the start; the home sensors' own returns show they see it.
        Assert.That(created.System.HasSensorContact(created.Faction.Id, rock.Id), Is.True, "the start's detection tracks it");
        if (!created.Faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var home = factionFactionInfoDB.Colonies.First(c => c.IsValid && c.HasDataBlob<SensorAbilityDB>());
        bool Seen() => (home.TryGetDataBlob<SensorAbilityDB>(out var sensorAbilityDB) ? sensorAbilityDB : throw new KeyNotFoundException(nameof(SensorAbilityDB))).CurrentContacts?.Any(c => c.Item1.Id == rock.Id && c.Item2.SignalStrength_W > 0) == true;
        Assert.That(Seen(), Is.False, "the start marks it detected, not seen");

        var limit = game.TimePulse.GameGlobalDateTime.AddHours(4);
        while (!Seen() && game.TimePulse.GameGlobalDateTime < limit)
            game.TimePulse.TimeStep(limit);

        Assert.That(Seen(), Is.True, "the home sensors see its reflection within 4 hours, about 3 days before impact");
    }
}
