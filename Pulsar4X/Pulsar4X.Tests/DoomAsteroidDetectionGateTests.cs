using System;
using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Comms;
using Pulsar4X.Damage;
using Pulsar4X.DoomAsteroid;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;

namespace Pulsar4X.Tests;

/// <summary>
/// The doom asteroid's alert waits for a detection, and comes with the rock on the player's map: in the Warp Tech and Early Tech
/// starts nothing is said before some faction's sensors see it; Luna Concord's see it first and make it public a few days later, so
/// the player's alert is posted once, naming Luna, and the rock stays tracked. If
/// nobody has made it public 4 years before the impact (the fallback; an NPC belt miner's sighting comes first, DoomAsteroidBeltSightingTests), an Earth NPC comes across it and makes it public: the player is alerted once,
/// naming that NPC, and gets the rock on the map; a player who found it already hears nothing more.
/// See docs/plans/doom-asteroid-comms.md.
/// </summary>
[TestFixture]
[NonParallelizable]
public class DoomAsteroidDetectionGateTests
{
    static NewGameResult Start(string scenario) => Prepare(GameSetup.NewFromScenario("Data", scenario, 12345));

    static NewGameResult Start(NewGameResult created) => Prepare(created);

    static NewGameResult Prepare(NewGameResult created)
    {
        var game = created.Game;
        game.Settings.EnforceSingleThread = true;
        game.Settings.DamageEngineId = SimpleDamageEngine.EngineId;
        game.Damage.ResetEngines();
        // Viewed in the client, Sol runs in the foreground: the doom processor runs hourly.
        created.System.IncrementExternalObserver(priority: true);
        return created;
    }

    static Entity Rock(NewGameResult created) => created.System.GetAllDataBlobsOfType<DoomsdayAsteroidDB>().Single().OwningEntity!;

    static void RunTo(Game game, DateTime limit)
    {
        while (game.TimePulse.GameGlobalDateTime < limit)
        {
            game.TimePulse.TimeStep(limit);
            Assert.That(game.TimePulse.LastFault, Is.Null, game.TimePulse.LastFault?.Report);
        }
    }

    static int Alerts(Entity faction, Entity rock)
        => faction.HasDataBlob<FactionCommsDB>() ? FactionComms.Of(faction).Messages.Count(m => m.DedupeKey == $"asteroid-alert:{rock.Id}") : 0;

    static int DetectedEvents(Entity faction)
        => (faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB))).EventLog.GetEvents().Count(e => e.EventType == EventType.DoomAsteroidDetected);

    static bool OnMap(Entity faction, Entity rock)
        => rock.Manager!.HasSensorContact(faction.Id, rock.Id) && rock.Manager.IsEntityVisibleToFaction(rock, faction.Id);

    [TestCase("Pulsar4x.Scenario.WarpTechStart")]
    [TestCase("Pulsar4x.Scenario.EarlyTech")]
    public void NoAlert_AtTheStartOrInTheFirstMonths(string scenario)
    {
        var created = Start(scenario);
        var player = created.Faction;
        var rock = Rock(created);
        if (!rock.TryGetDataBlob<DoomsdayAsteroidDB>(out var doom)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
        var start = created.Game.TimePulse.GameGlobalDateTime;
        Assert.That(doom.PredictedImpactDate, Is.EqualTo(start.AddDays(365.25 * AsteroidFactory.DefaultDoomYears)).Within(TimeSpan.FromMinutes(1)));
        Assert.That(doom.LateDiscoveryDate, Is.EqualTo(doom.PredictedImpactDate.AddDays(-365.25 * DoomAsteroidComms.LateDiscoveryYears)).Within(TimeSpan.FromMinutes(1)),
            "the fallback: an NPC makes it public 4 years before the impact if no belt miner has");

        foreach (var at in new[] { start, start.AddHours(1), start.AddDays(1), start.AddDays(30), start.AddDays(180) })
        {
            RunTo(created.Game, at);
            Assert.That(doom.DetectedBy, Is.Empty, $"nobody has seen it at {at:yyyy-MM-dd HH:mm}");
            Assert.That(Alerts(player, rock), Is.Zero);
            Assert.That(DetectedEvents(player), Is.Zero);
            Assert.That(OnMap(player, rock), Is.False, "not on the player's map");
        }
    }

    /// <summary>
    /// Luna Concord's ground Passive Scanner sees the rock (about 15 months in) some days before Earth HQ's, so the player hears of it
    /// from Luna: <see cref="DoomAsteroidComms.SightingCheckDays"/> after Luna's sighting (<see cref="DoomAsteroidComms.CheckNpcSighting"/>).
    /// Nothing is said before that sighting. When the player's own sensors see it later, nothing more is said.
    /// </summary>
    [Test]
    public void AnNpcsSensorsSeeItFirst_ThePlayerHearsWithinTheCheckDays_Once_AndTheRockStaysTracked()
    {
        var created = Start("Pulsar4x.Scenario.WarpTechStart");
        var game = created.Game;
        var player = created.Faction;
        var rock = Rock(created);
        if (!rock.TryGetDataBlob<DoomsdayAsteroidDB>(out var doom)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
        var start = game.TimePulse.GameGlobalDateTime;
        // Day by day until the player knows: no alert before then.
        for (int day = 1; day <= 2 * 365 && !doom.DetectedBy.ContainsKey(player.Id); day++)
        {
            RunTo(game, start.AddDays(day));
            if (!doom.DetectedBy.ContainsKey(player.Id))
                Assert.That(Alerts(player, rock), Is.Zero, $"no alert before the player knows, day {day}");
        }
        Assert.That(doom.DetectedBy.ContainsKey(player.Id), Is.True, "the player knows within two years");
        Assert.That(doom.NpcSightingBy, Is.Not.Null, "an NPC's sensors saw it first");
        var npc = game.Factions[doom.NpcSightingBy!.Value];
        Assert.That(doom.LateDiscoveryBy, Is.EqualTo(npc.Id), "and made it public");
        var due = doom.NpcSightingOn!.Value.AddDays(DoomAsteroidComms.SightingCheckDays);
        Assert.That(doom.DetectedBy[player.Id], Is.GreaterThanOrEqualTo(due).And.LessThanOrEqualTo(due.AddHours(1)),
            "the player hears on the hourly run after the NPC's check days");
        Assert.That(Alerts(player, rock), Is.EqualTo(1));
        Assert.That(DetectedEvents(player), Is.EqualTo(1));
        Assert.That(FactionComms.Of(player).Messages.Single(m => m.DedupeKey == $"asteroid-alert:{rock.Id}").Body,
            Does.Contain((npc.TryGetDataBlob<Pulsar4X.Names.NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(Pulsar4X.Names.NameDB))).DefaultName).And.Contain("observatory"));
        Assert.That(OnMap(player, rock), Is.True, "the alert's rock is on the map");

        // Its faint reflection fades as it swings away (about three months later); the player keeps tracking it.
        var detectedAt = game.TimePulse.GameGlobalDateTime;
        for (int day = 1; day <= 200; day++)
        {
            RunTo(game, detectedAt.AddDays(day));
            Assert.That(OnMap(player, rock), Is.True, $"still tracked {day} days after the detection");
        }
        Assert.That(Alerts(player, rock), Is.EqualTo(1), "alerted once");
        Assert.That(DetectedEvents(player), Is.EqualTo(1));
    }

    [Test]
    public void NobodyHasSeenIt_FourYearsOut_AnEarthNpcMakesItPublic_TheAlertNamesIt_AndTheRockIsOnTheMap()
    {
        var created = Start("Pulsar4x.Scenario.WarpTechStart");
        var game = created.Game;
        var player = created.Faction;
        var rock = Rock(created);
        if (!rock.TryGetDataBlob<DoomsdayAsteroidDB>(out var doom)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
        var due = doom.LateDiscoveryDate!.Value;

        Assert.That(DoomAsteroidComms.CheckLateDiscovery(rock, doom, due.AddHours(-1)), Is.Null, "not before its date");
        Assert.That(doom.DetectedBy, Is.Empty);

        // The hourly run on the date makes it public.
        doom.LateDiscoveryDate = rock.StarSysDateTime;
        new DoomAsteroidProcessor().ProcessEntity(rock, 3600);

        Assert.That(doom.LateDiscoveryBy, Is.Not.Null);
        Assert.That(doom.LateDiscoveryDate, Is.Null, "it runs once");
        var finder = game.Factions[doom.LateDiscoveryBy!.Value];
        Assert.That(finder.Id, Is.Not.EqualTo(player.Id));
        if (!finder.TryGetDataBlob<FactionInfoDB>(out var finderFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(finderFactionInfoDB.Colonies.Any(c => (c.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity.Id == doom.TargetBodyId),
            Is.True, "an NPC with a colony on Earth");
        Assert.That(doom.DetectedBy.ContainsKey(finder.Id), Is.True);
        Assert.That(doom.DetectedBy.ContainsKey(player.Id), Is.True);
        Assert.That(doom.DetectedBy.Keys, Has.No.Member(game.GameMasterFaction.Id));
        foreach (var faction in game.Factions.Values.Where(f => f != game.GameMasterFaction))
            Assert.That(doom.DetectedBy.ContainsKey(faction.Id), Is.True, $"{faction.GetDefaultName()} is told");

        var alert = FactionComms.Of(player).Messages.Single(m => m.DedupeKey == $"asteroid-alert:{rock.Id}");
        Assert.That(alert.Category, Is.EqualTo(CommsCategory.Alert));
        Assert.That(alert.FocusEntityId, Is.EqualTo(rock.Id));
        Assert.That(alert.Body, Does.Contain(finder.GetName(player.Id)).And.Contain("by chance")
            .And.Contain(doom.PredictedImpactDate.ToString("yyyy-MM-dd")));
        if (!player.TryGetDataBlob<FactionInfoDB>(out var playerFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var detected = playerFactionInfoDB.EventLog.GetEvents().Single(e => e.EventType == EventType.DoomAsteroidDetected);
        Assert.That(detected.Message, Does.Contain("made public by"));
        Assert.That(OnMap(player, rock), Is.True, "the player can see and track it");

        // No second alert: neither another hourly run nor the player's own sensors picking it up later.
        new DoomAsteroidProcessor().ProcessEntity(rock, 3600);
        Assert.That(DoomAsteroidComms.Detected(rock, player.Id, rock.StarSysDateTime), Is.False);
        Assert.That(Alerts(player, rock), Is.EqualTo(1));
        Assert.That(DetectedEvents(player), Is.EqualTo(1));
    }

    [Test]
    public void ThePlayerFoundItFirst_TheLateDiscovery_DoesNotAlertThePlayerAgain()
    {
        var created = Start("Pulsar4x.Scenario.EarlyTech");
        var player = created.Faction;
        var rock = Rock(created);
        if (!rock.TryGetDataBlob<DoomsdayAsteroidDB>(out var doom)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
        Assert.That(DoomAsteroidComms.Detected(rock, player.Id, rock.StarSysDateTime), Is.True);
        Assert.That(OnMap(player, rock), Is.True);

        doom.LateDiscoveryDate = rock.StarSysDateTime;
        new DoomAsteroidProcessor().ProcessEntity(rock, 3600);

        Assert.That(doom.LateDiscoveryBy, Is.Not.Null, "the NPC still goes public, for the factions that had not seen it");
        Assert.That(Alerts(player, rock), Is.EqualTo(1));
        Assert.That(DetectedEvents(player), Is.EqualTo(1));
        Assert.That(FactionComms.Of(player).Messages.Single(m => m.DedupeKey == $"asteroid-alert:{rock.Id}").Body,
            Does.Contain("Our tracking stations").And.Not.Contain("by chance"));
    }

    [Test]
    public void TheLateDiscoveryDate_IsFourYearsOut_OrTheLastQuarterOfAShortTimeline()
    {
        var start = new DateTime(2050, 1, 1);
        Assert.That(DoomAsteroidComms.LateDiscoveryDate(start, start.AddDays(365.25 * 50)), Is.EqualTo(start.AddDays(365.25 * 46)));
        Assert.That(DoomAsteroidComms.LateDiscoveryDate(start, start.AddDays(365.25 * 20)), Is.EqualTo(start.AddDays(365.25 * 16)));
        Assert.That(DoomAsteroidComms.LateDiscoveryDate(start, start.AddDays(365.25 * 10)), Is.EqualTo(start.AddDays(365.25 * 7.5)));
        Assert.That(DoomAsteroidComms.LateDiscoveryDate(start, start.AddDays(3)), Is.EqualTo(start.AddDays(2.25)));
    }

    [Test]
    public void TheImpactTestStart_StartsDetected_WithTheRockOnTheMap()
    {
        var created = DoomImpactStart.Create();
        var rock = Rock(created);
        if (!rock.TryGetDataBlob<DoomsdayAsteroidDB>(out var doomsdayAsteroidDB)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
        Assert.That(doomsdayAsteroidDB.DetectedBy.ContainsKey(created.Faction.Id), Is.True);
        Assert.That(Alerts(created.Faction, rock), Is.EqualTo(1));
        Assert.That(OnMap(created.Faction, rock), Is.True, "the alert's rock is on the map from the start");
    }
}
