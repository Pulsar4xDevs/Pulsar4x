using System;
using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Comms;
using Pulsar4X.Damage;
using Pulsar4X.Datablobs;
using Pulsar4X.DoomAsteroid;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Factions.Ai;
using Pulsar4X.Galaxy;
using Pulsar4X.Names;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Sensors;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// An NPC belt miner's Passive Sensor S50 makes the doom asteroid public: on the rock's confirming pass through the belt (from
/// <see cref="DoomAsteroidComms.PublicSightingYears"/> before the impact, about its second-to-last aphelion) the first NPC miner whose
/// sensor picks it up goes public, once, and the player's alert names the NPC and its ship. Before that pass a sighting stays private.
/// The 4-year late discovery stays as the fallback when no miner has seen it. One Warp Tech quickstart; each test makes its own rock.
/// </summary>
[TestFixture]
[NonParallelizable]
public class DoomAsteroidBeltSightingTests
{
    Game _game = null!;
    Entity _player = null!;
    Entity _luna = null!;
    StarSystem _sol = null!;
    ShipDesign _miner = null!;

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
        _sol = _game.Systems.Single(s => s.ID == "system-sol");
        _luna = _game.Factions.Values.Single(f => (f.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == "Luna Concord");
        _miner = FactionAi.ShipDesigns.DesignFor(_game, _luna, AiShipRole.BeltMiner)!;
        Assert.That(_miner.Components.Any(c => c.design.UniqueID == "default-design-passive-sensor-s50"), Is.True);
    }

    DateTime Now => _game.TimePulse.GameGlobalDateTime;

    Entity Earth => NameLookup.GetFirstEntityWithName(_sol, "Earth");

    Entity Sun => _sol.GetAllEntitiesWithDataBlob<StarInfoDB>().OrderBy(s => s.Id).First();

    /// <summary>
    /// The Sol campaign start's rock (5.5 km across, the Warp Tech Start's DoomAsteroidDiameterM) hitting <paramref name="target"/>
    /// <paramref name="years"/> from now. The S50 sees a 1 km rock only about a tenth as far.
    /// </summary>
    internal static Entity SolStartRock(StarSystem system, Entity target, double years)
    {
        var (mass, radius) = AsteroidFactory.DoomMassAndRadius(null, 5500, null);
        return AsteroidFactory.CreateDoomAsteroid(system, target, system.Game.TimePulse.GameGlobalDateTime.AddDays(365.25 * years), mass, radius);
    }

    /// <summary>A rock <paramref name="years"/> from impact, its sunlight worked out (the hourly reflection pass).</summary>
    Entity Rock(double years)
    {
        var rock = SolStartRock(_sol, Earth, years);
        if (!rock.TryGetDataBlob<SensorProfileDB>(out var sensorProfileDB)) throw new KeyNotFoundException(nameof(SensorProfileDB));
        SensorProfileTools.UpdateReflectionProfile(sensorProfileDB, SensorProfileTools.Illuminators(_sol), Now);
        return rock;
    }

    /// <summary>A ship of <paramref name="design"/> for <paramref name="owner"/>, <paramref name="offsetM"/> sunward of the rock.</summary>
    Entity ShipNear(Entity rock, Entity owner, double offsetM, string name, ShipDesign? design = null)
    {
        if (!rock.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        var rockPos = positionDB.AbsolutePosition;
        if (!Sun.TryGetDataBlob<PositionDB>(out var sunPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        var sunPos = sunPositionDB.AbsolutePosition;
        var at = rockPos - sunPos + Vector3.Normalise(sunPos - rockPos) * offsetM;
        return ShipFactory.CreateShip(design ?? _miner, owner, at, Sun, name);
    }

    int Alerts(Entity rock)
        => _player.HasDataBlob<FactionCommsDB>() ? FactionComms.Of(_player).Messages.Count(m => m.DedupeKey == $"asteroid-alert:{rock.Id}") : 0;

    int PublicEvents(Entity rock)
        => (_player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB))).EventLog.GetEvents()
            .Count(e => e.EventType == EventType.DoomAsteroidDetected && e.EntityId == rock.Id);

    [Test]
    public void TheSightingWindow_OpensOnTheSecondToLastBeltPass()
    {
        var rock = Rock(50);
        if (!rock.TryGetDataBlob<DoomsdayAsteroidDB>(out var doom)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
        var opens = DoomAsteroidComms.PublicSightingFrom(doom);
        Assert.That((doom.PredictedImpactDate - opens).TotalDays / 365.25, Is.EqualTo(DoomAsteroidComms.PublicSightingYears).Within(1e-6));
        // The rock's orbit takes it to aphelion (in the belt) about 4.4 years before the impact: the window is open then.
        if (!rock.TryGetDataBlob<OrbitDB>(out var orbit)) throw new KeyNotFoundException(nameof(OrbitDB));
        double period = orbit.OrbitalPeriod.TotalDays / 365.25;
        Assert.That(period, Is.EqualTo(2.86).Within(0.1));
        Assert.That(1.5 * period, Is.LessThan(DoomAsteroidComms.PublicSightingYears).And.GreaterThan(DoomAsteroidComms.LateDiscoveryYears),
            "the second-to-last aphelion falls after the window opens and before the fallback");
        Assert.That(DoomAsteroidComms.LateDiscoveryYears, Is.LessThan(DoomAsteroidComms.PublicSightingYears), "the fallback never cuts in first");
        rock.Destroy();
    }

    [Test]
    public void AnNpcBeltMinersS50_SeesTheRock_OnItsConfirmingPass_AndMakesItPublic_Once()
    {
        var rock = Rock(4.5);
        if (!rock.TryGetDataBlob<DoomsdayAsteroidDB>(out var doom)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
        Assert.That(Now, Is.GreaterThanOrEqualTo(DoomAsteroidComms.PublicSightingFrom(doom)));

        // Far off (a third of an AU) the S50 does not see it: nothing happens.
        var far = ShipNear(rock, _luna, 5e10, "Far Prospector");
        Assert.That(DoomAsteroidComms.SightedBy(far, rock, Now), Is.False);
        Assert.That(DoomAsteroidComms.CheckBeltSighting(rock, doom, Now), Is.Null);
        Assert.That(doom.LateDiscoveryBy, Is.Null);

        // The player's own miner close by: the player's sighting is its own detection, not an NPC's public find.
        var players = ShipNear(rock, _player, 1e9, "Player Prospector");
        Assert.That(DoomAsteroidComms.SightedBy(players, rock, Now), Is.True, "the S50 sees it from a million km");
        Assert.That(DoomAsteroidComms.CheckBeltSighting(rock, doom, Now), Is.Null);
        players.Destroy();

        // Luna's miner a million km off: its S50 picks the rock up and Luna goes public.
        var near = ShipNear(rock, _luna, 1e9, "Lode Star");
        Assert.That(DoomAsteroidComms.SightedBy(near, rock, Now), Is.True);
        Assert.That(DoomAsteroidComms.CheckBeltSighting(rock, doom, Now), Is.SameAs(_luna));
        Assert.That(doom.LateDiscoveryBy, Is.EqualTo(_luna.Id));
        Assert.That(doom.LateDiscoveryDate, Is.Null, "the fallback is not needed now");
        Assert.That(doom.DetectedBy.ContainsKey(_player.Id), Is.True);
        Assert.That(Alerts(rock), Is.EqualTo(1));
        Assert.That(PublicEvents(rock), Is.EqualTo(1));
        var alert = FactionComms.Of(_player).Messages.Single(m => m.DedupeKey == $"asteroid-alert:{rock.Id}");
        Assert.That(alert.Body, Does.Contain("Luna Concord").And.Contain("Lode Star").And.Contain("passive sensor")
            .And.Contain(doom.PredictedImpactDate.ToString("yyyy-MM-dd")));

        // Once: neither another sighting nor the fallback's date says it again.
        Assert.That(DoomAsteroidComms.CheckBeltSighting(rock, doom, Now.AddHours(1)), Is.Null);
        doom.LateDiscoveryDate = Now;
        Assert.That(DoomAsteroidComms.CheckLateDiscovery(rock, doom, Now), Is.Null);
        new DoomAsteroidProcessor().ProcessEntity(rock, 3600);
        Assert.That(Alerts(rock), Is.EqualTo(1));
        Assert.That(PublicEvents(rock), Is.EqualTo(1));

        near.Destroy();
        far.Destroy();
        rock.Destroy();
    }

    [Test]
    public void BeforeTheConfirmingPass_ASightingStaysPrivate()
    {
        // 7.25 years out the rock is at its third-to-last aphelion, in the belt, but its course is not called yet.
        var rock = Rock(7.25);
        if (!rock.TryGetDataBlob<DoomsdayAsteroidDB>(out var doom)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
        Assert.That(Now, Is.LessThan(DoomAsteroidComms.PublicSightingFrom(doom)));
        var near = ShipNear(rock, _luna, 1e9, "Early Bird");
        Assert.That(DoomAsteroidComms.SightedBy(near, rock, Now), Is.True, "the sensor does see it");
        Assert.That(DoomAsteroidComms.CheckBeltSighting(rock, doom, Now), Is.Null, "but nobody goes public yet");
        Assert.That(doom.LateDiscoveryBy, Is.Null);
        Assert.That(Alerts(rock), Is.Zero);
        near.Destroy();
        rock.Destroy();
    }

    [Test]
    public void AShipWithoutAMiner_DoesNotCount_AsABeltMiner()
    {
        var rock = Rock(4.5);
        if (!_luna.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var sensorOnly = new ShipDesign(info, "Sensor Picket",
            _miner.Components.Where(c => !c.design.HasAttribute<Pulsar4X.Industry.AsteroidMinerAtb>()).ToList(), _miner.Armor);
        var picket = ShipNear(rock, _luna, 1e9, "Picket", sensorOnly);
        Assert.That(DoomAsteroidComms.SightedBy(picket, rock, Now), Is.False, "a prospector is a passive sensor and a miner");
        if (!rock.TryGetDataBlob<DoomsdayAsteroidDB>(out var doomsdayAsteroidDB)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
        Assert.That(DoomAsteroidComms.CheckBeltSighting(rock, doomsdayAsteroidDB, Now), Is.Null);
        picket.Destroy();
        rock.Destroy();
    }

    [Test]
    public void NoMinerSeesIt_TheFourYearFallback_StillMakesItPublic()
    {
        var rock = Rock(50);
        if (!rock.TryGetDataBlob<DoomsdayAsteroidDB>(out var doom)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
        doom.LateDiscoveryDate = DoomAsteroidComms.LateDiscoveryDate(Now, doom.PredictedImpactDate);
        Assert.That(doom.LateDiscoveryDate, Is.EqualTo(doom.PredictedImpactDate.AddDays(-365.25 * DoomAsteroidComms.LateDiscoveryYears)));
        // A miner too far off to see it, on the confirming pass: no sighting.
        Assert.That(DoomAsteroidComms.CheckBeltSighting(rock, doom, DoomAsteroidComms.PublicSightingFrom(doom)), Is.Null);

        var finder = DoomAsteroidComms.CheckLateDiscovery(rock, doom, doom.LateDiscoveryDate!.Value);
        Assert.That(finder, Is.Not.Null, "the fallback still fires");
        Assert.That(doom.LateDiscoveryBy, Is.EqualTo(finder!.Id));
        Assert.That(Alerts(rock), Is.EqualTo(1));
        Assert.That(FactionComms.Of(_player).Messages.Single(m => m.DedupeKey == $"asteroid-alert:{rock.Id}").Body, Does.Contain("by chance"));
        rock.Destroy();
    }
}
