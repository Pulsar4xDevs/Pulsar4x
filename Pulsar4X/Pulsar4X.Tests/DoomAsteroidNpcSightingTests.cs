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
using Pulsar4X.Names;

namespace Pulsar4X.Tests;

/// <summary>
/// An NPC colony's own sensor sighting of the doom asteroid reaches Earth: the first NPC with a colony in the rock's system whose sensors
/// pick it up (Luna Concord's ground Passive Scanner) checks the orbit for <see cref="DoomAsteroidComms.SightingCheckDays"/>, then makes
/// it public. Every faction it is not hostile to gets the alert naming it, once; its enemies are not told. Nothing is said before a real
/// sensor contact, and the player's own sighting is not an NPC announcement. Early Tech start.
/// </summary>
[TestFixture]
[NonParallelizable]
public class DoomAsteroidNpcSightingTests
{
    const string EarlyTech = "Pulsar4x.Scenario.EarlyTech";

    static NewGameResult Start()
    {
        var created = GameSetup.NewFromScenario("Data", EarlyTech, 12345);
        var game = created.Game;
        game.Settings.EnforceSingleThread = true;
        game.Settings.DamageEngineId = SimpleDamageEngine.EngineId;
        game.Damage.ResetEngines();
        created.System.IncrementExternalObserver(priority: true);
        return created;
    }

    static Entity Rock(NewGameResult created) => created.System.GetAllDataBlobsOfType<DoomsdayAsteroidDB>().Single().OwningEntity!;

    static Entity Luna(Game game) => game.Factions.Values.Single(f => (f.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == "Luna Concord");

    static int Alerts(Entity faction, Entity rock)
        => faction.HasDataBlob<FactionCommsDB>() ? FactionComms.Of(faction).Messages.Count(m => m.DedupeKey == $"asteroid-alert:{rock.Id}") : 0;

    static int DetectedEvents(Entity faction, Entity rock)
        => (faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB))).EventLog.GetEvents().Count(e => e.EventType == EventType.DoomAsteroidDetected && e.EntityId == rock.Id);

    [Test]
    public void LunasSensorSighting_IsMadePublic_AfterTheCheckDays_ToEveryFactionNotHostile_Once()
    {
        var created = Start();
        var game = created.Game;
        var player = created.Faction;
        var luna = Luna(game);
        var rock = Rock(created);
        if (!rock.TryGetDataBlob<DoomsdayAsteroidDB>(out var doom)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
        var now = game.TimePulse.GameGlobalDateTime;
        if (!luna.TryGetDataBlob<FactionInfoDB>(out var lunaInfo)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        // The Earth blocs: Luna is Friendly with them. A faction Luna has no stance toward (the Thrumbrood) counts as hostile.
        var others = game.Factions.Values.Where(f => f != game.GameMasterFaction && f != luna && f != player && lunaInfo.Stances.ContainsKey(f.Id)).ToList();
        var strangers = game.Factions.Values.Where(f => f != game.GameMasterFaction && f != luna && f != player && !lunaInfo.Stances.ContainsKey(f.Id)).ToList();
        Assert.That(others, Has.Count.GreaterThanOrEqualTo(2), "the Earth blocs");

        // Nobody's sensors have it: nothing is scheduled, and nothing is said however long we wait.
        DoomAsteroidComms.CheckDetection(rock, doom, now);
        Assert.That(doom.NpcSightingBy, Is.Null);
        Assert.That(DoomAsteroidComms.CheckNpcSighting(rock, doom, now.AddDays(30)), Is.Null);
        Assert.That(doom.DetectedBy, Is.Empty);

        // One bloc is Luna's enemy: it is not told.
        var enemy = others[0];
        lunaInfo.Stances[enemy.Id] = FactionStance.Hostile;

        // Luna's sensors pick it up: Luna knows, nobody else yet.
        DoomTracking.Track(rock, luna.Id, now);
        DoomAsteroidComms.CheckDetection(rock, doom, now);
        Assert.That(doom.DetectedBy.Keys, Is.EquivalentTo(new[] { luna.Id }));
        Assert.That(doom.NpcSightingBy, Is.EqualTo(luna.Id));
        Assert.That(doom.NpcSightingOn, Is.EqualTo(now));
        Assert.That(Alerts(player, rock), Is.Zero);

        // Still checking the orbit just before the days are up.
        var due = now.AddDays(DoomAsteroidComms.SightingCheckDays);
        Assert.That(DoomAsteroidComms.CheckNpcSighting(rock, doom, due.AddHours(-1)), Is.Null);
        Assert.That(Alerts(player, rock), Is.Zero);

        // Then Luna makes it public: the player and every bloc but its enemy are alerted, naming Luna and its observatory.
        Assert.That(DoomAsteroidComms.CheckNpcSighting(rock, doom, due), Is.SameAs(luna));
        Assert.That(doom.LateDiscoveryBy, Is.EqualTo(luna.Id));
        Assert.That(doom.LateDiscoveryDate, Is.Null, "the fallback is not needed now");
        Assert.That(Alerts(player, rock), Is.EqualTo(1));
        Assert.That(DetectedEvents(player, rock), Is.EqualTo(1));
        Assert.That(rock.Manager!.HasSensorContact(player.Id, rock.Id), Is.True, "the rock is on the player's map");
        var alert = FactionComms.Of(player).Messages.Single(m => m.DedupeKey == $"asteroid-alert:{rock.Id}");
        Assert.That(alert.Body, Does.Contain("Luna Concord").And.Contain("observatory")
            .And.Contain(doom.PredictedImpactDate.ToString("yyyy-MM-dd")));
        foreach (var bloc in others.Skip(1))
            Assert.That(doom.DetectedBy.ContainsKey(bloc.Id), Is.True, $"{(bloc.TryGetDataBlob<NameDB>(out var blocNameDB) ? blocNameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName} is told");
        Assert.That(doom.DetectedBy.ContainsKey(enemy.Id), Is.False, "Luna's enemy is not told");
        foreach (var stranger in strangers)
            Assert.That(doom.DetectedBy.ContainsKey(stranger.Id), Is.False, $"{(stranger.TryGetDataBlob<NameDB>(out var strangerNameDB) ? strangerNameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName}: no stance, not told");
        Assert.That(doom.DetectedBy.Keys, Has.No.Member(game.GameMasterFaction.Id));

        // Once: a later check, the belt sighting, the fallback's date and the hourly run say nothing more.
        Assert.That(DoomAsteroidComms.CheckNpcSighting(rock, doom, due.AddDays(1)), Is.Null);
        Assert.That(DoomAsteroidComms.CheckBeltSighting(rock, doom, doom.PredictedImpactDate.AddDays(-365)), Is.Null);
        doom.LateDiscoveryDate = due;
        Assert.That(DoomAsteroidComms.CheckLateDiscovery(rock, doom, due), Is.Null);
        new DoomAsteroidProcessor().ProcessEntity(rock, 3600);
        Assert.That(Alerts(player, rock), Is.EqualTo(1));
        Assert.That(DetectedEvents(player, rock), Is.EqualTo(1));
    }

    [Test]
    public void ThePlayersOwnSighting_IsNotAnNpcAnnouncement()
    {
        var created = Start();
        var game = created.Game;
        var player = created.Faction;
        var rock = Rock(created);
        if (!rock.TryGetDataBlob<DoomsdayAsteroidDB>(out var doom)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
        var now = game.TimePulse.GameGlobalDateTime;

        DoomTracking.Track(rock, player.Id, now);
        DoomAsteroidComms.CheckDetection(rock, doom, now);
        Assert.That(doom.DetectedBy.Keys, Is.EquivalentTo(new[] { player.Id }));
        Assert.That(doom.NpcSightingBy, Is.Null, "only an NPC goes public");
        Assert.That(DoomAsteroidComms.CheckNpcSighting(rock, doom, now.AddDays(30)), Is.Null);
        Assert.That(doom.DetectedBy.Keys, Is.EquivalentTo(new[] { player.Id }), "the blocs are not told");
        Assert.That(FactionComms.Of(player).Messages.Single(m => m.DedupeKey == $"asteroid-alert:{rock.Id}").Body,
            Does.Contain("Our tracking stations"));
    }

    /// <summary>
    /// Hands-off on the game clock: nothing is known before some faction's sensors see the rock (about 15 months in). When an NPC's
    /// do, every faction it is not hostile to knows within <see cref="DoomAsteroidComms.SightingCheckDays"/> and an hour, and the rock
    /// stays on the player's map when its reflection has faded.
    /// </summary>
    [Test, Timeout(900_000)]
    public void HandsOff_TheFirstNpcSensorSighting_ReachesThePlayer_WithinTheCheckDays_AndTheRockStaysTracked()
    {
        var created = Start();
        var game = created.Game;
        var player = created.Faction;
        var rock = Rock(created);
        if (!rock.TryGetDataBlob<DoomsdayAsteroidDB>(out var doom)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
        var start = game.TimePulse.GameGlobalDateTime;

        bool AnyContact() => game.Factions.Values.Any(f => f != game.GameMasterFaction && rock.Manager!.HasSensorContact(f.Id, rock.Id));
        for (int day = 1; day <= 2 * 365 && doom.NpcSightingBy == null; day++)
        {
            bool seenBefore = AnyContact();
            game.TimePulse.TimeStep(start.AddDays(day));
            Assert.That(game.TimePulse.LastFault, Is.Null, game.TimePulse.LastFault?.Report);
            if (!seenBefore && !AnyContact())
                Assert.That(doom.DetectedBy, Is.Empty, $"nobody knows before a sensor sees it, day {day}");
            Assert.That(Alerts(player, rock), Is.Zero, $"no alert before the NPC makes it public, day {day}");
        }
        Assert.That(doom.NpcSightingBy, Is.Not.Null, "an NPC's sensors see it within two years");
        var npc = game.Factions[doom.NpcSightingBy!.Value];
        var seen = doom.NpcSightingOn!.Value;
        if (!npc.TryGetDataBlob<NameDB>(out var npcNameDB)) throw new KeyNotFoundException(nameof(NameDB));
        TestContext.Out.WriteLine($"{npcNameDB.DefaultName} saw it on {seen:yyyy-MM-dd HH:mm}; "
            + $"the player {(doom.DetectedBy.TryGetValue(player.Id, out var p) ? $"on {p:yyyy-MM-dd HH:mm}" : "not yet")}");

        var due = seen.AddDays(DoomAsteroidComms.SightingCheckDays).AddHours(1);
        game.TimePulse.TimeStep(due);
        Assert.That(game.TimePulse.LastFault, Is.Null, game.TimePulse.LastFault?.Report);
        Assert.That(doom.LateDiscoveryBy, Is.EqualTo(npc.Id), "made public by the NPC that saw it");
        if (!npc.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        foreach (var f in game.Factions.Values.Where(f => f != game.GameMasterFaction
                     && !(info.Stances.TryGetValue(f.Id, out var stance) && stance == FactionStance.Hostile) && info.Stances.ContainsKey(f.Id)))
            Assert.That(doom.DetectedBy.ContainsKey(f.Id), Is.True, $"{(f.TryGetDataBlob<NameDB>(out var fNameDB) ? fNameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName} knows");
        Assert.That(doom.DetectedBy.ContainsKey(player.Id), Is.True);
        Assert.That(FactionComms.Of(player).Messages.Single(m => m.DedupeKey == $"asteroid-alert:{rock.Id}").Body,
            Does.Contain(npc.Blob<NameDB>().DefaultName).And.Contain("observatory"));

        // Its faint reflection fades as it swings away (about three months later); the player keeps tracking it, and hears nothing more.
        for (int day = 0; day <= 120; day += 10)
        {
            game.TimePulse.TimeStep(due.AddDays(day));
            Assert.That(game.TimePulse.LastFault, Is.Null, game.TimePulse.LastFault?.Report);
            Assert.That(rock.Manager!.HasSensorContact(player.Id, rock.Id) && rock.Manager.IsEntityVisibleToFaction(rock, player.Id), Is.True,
                $"still tracked {day} days after the alert");
        }
        Assert.That(Alerts(player, rock), Is.EqualTo(1));
        Assert.That(DetectedEvents(player, rock), Is.EqualTo(1));
    }
}
