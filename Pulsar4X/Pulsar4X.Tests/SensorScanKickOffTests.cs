using System;
using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Sensors;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// An entity that gains a sensor after the game starts (a ship built later, a refit, a colony that installs one) gets
/// its first <see cref="SensorScan"/> queued, and every sensor entity keeps exactly one queued scan: after a refit or a
/// second sensor, after a jump to another system, and after a save and load. Before, only the entities that had
/// sensors at the new game ever scanned (docs/plans/sensor-rework.md, "Missile guidance and fire control", step 1).
/// </summary>
[TestFixture]
[NonParallelizable]
public class SensorScanKickOffTests
{
    Game _game = null!;
    Entity _player = null!;

    [SetUp]
    public void CreateGame()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.WarpTechStart", 12345);
        _game = created.Game;
        _game.Settings.EnforceSingleThread = true;
        _player = created.Faction;
    }

    FactionInfoDB Info => _player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB));

    Entity HomeColony => Info.Colonies.First(c => c.IsValid);

    static int QueuedScans(Entity entity) => entity.Manager!.ManagerSubpulses.InstanceProcessorsQueue
        .Count(q => q.Item.Item1 == nameof(SensorScan) && q.Item.Item2.Id == entity.Id);

    Entity NewSensorShip()
    {
        var design = Info.ShipDesigns.Values.First(d => d.Components.Any(c => c.design.HasAttribute<SensorReceiverAtb>()));
        if (!HomeColony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        return ShipFactory.CreateShip(design, _player, colonyInfoDB.PlanetEntity, "Late Ship");
    }

    Entity StartSensorShip() => _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>())
        .First(s => s.FactionOwnerID == _player.Id && s.HasDataBlob<SensorAbilityDB>());

    void Step(Game game, double hours) => game.TimePulse.TimeStep(game.TimePulse.GameGlobalDateTime.AddHours(hours));

    [Test]
    public void AShipBuiltAfterTheStart_Scans_AndKeepsOneScanQueued()
    {
        Step(_game, 1);
        var ship = NewSensorShip();
        Assert.That(QueuedScans(ship), Is.EqualTo(1), "its first scan is queued when it gets its sensors");

        Step(_game, 3);
        Assert.That(_game.TimePulse.LastFault, Is.Null, () => _game.TimePulse.LastFault!.ExceptionText);
        if (!ship.TryGetDataBlob<SensorAbilityDB>(out var sensorAbilityDB)) throw new KeyNotFoundException(nameof(SensorAbilityDB));
        Assert.That(sensorAbilityDB.CurrentContacts, Is.Not.Empty, "it has scanned");
        Assert.That(QueuedScans(ship), Is.EqualTo(1));
    }

    [Test]
    public void ARefitOrASecondSensor_DoesNotQueueASecondScan()
    {
        var ship = StartSensorShip();
        Assert.That(QueuedScans(ship), Is.EqualTo(1), "a start ship has its scan from the new game");

        ship.AddComponent(Info.InternalComponentDesigns["default-design-passive-sensor-s50"]);
        Assert.That(QueuedScans(ship), Is.EqualTo(1));

        Step(_game, 3);
        Assert.That(QueuedScans(ship), Is.EqualTo(1));
    }

    [Test]
    public void AColonyThatInstallsASensorLater_Scans()
    {
        var colony = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .First(c => !c.HasDataBlob<SensorAbilityDB>());
        Step(_game, 1);
        colony.AddComponent(Info.InternalComponentDesigns["default-design-passive-sensor"]);
        Assert.That(QueuedScans(colony), Is.EqualTo(1));

        Step(_game, 3);
        Assert.That(_game.TimePulse.LastFault, Is.Null, () => _game.TimePulse.LastFault!.ExceptionText);
        if (!colony.TryGetDataBlob<SensorAbilityDB>(out var colonySensorAbilityDB)) throw new KeyNotFoundException(nameof(SensorAbilityDB));
        Assert.That(colonySensorAbilityDB.CurrentContacts, Is.Not.Empty, "it has scanned");
        Assert.That(QueuedScans(colony), Is.EqualTo(1));
    }

    [Test]
    public void AfterASaveAndLoad_EverySensorEntityHasOneScanQueued()
    {
        var ship = NewSensorShip();
        Step(_game, 2);

        var loaded = Game.Load(Game.Save(_game));
        loaded.Settings.EnforceSingleThread = true;
        var sensorEntities = loaded.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<SensorAbilityDB>()).ToList();
        Assert.That(sensorEntities.Select(e => e.Id), Does.Contain(ship.Id));
        Assert.That(sensorEntities.Where(e => QueuedScans(e) != 1).Select(e => $"{e.Id}: {QueuedScans(e)}"), Is.Empty);

        Step(loaded, 3);
        Assert.That(loaded.TimePulse.LastFault, Is.Null, () => loaded.TimePulse.LastFault!.ExceptionText);
        Assert.That(sensorEntities.Where(e => e.IsValid && QueuedScans(e) != 1).Select(e => $"{e.Id}: {QueuedScans(e)}"), Is.Empty);
    }

    [Test]
    public void AShipMovedToAnotherSystem_KeepsOneScanQueued()
    {
        var ship = StartSensorShip();
        var other = _game.Systems.FirstOrDefault(s => s != ship.Manager);
        Assume.That(other, Is.Not.Null, "the scenario has a second system");

        other!.Transfer(ship);
        Assert.That(ship.Manager, Is.SameAs(other));
        Assert.That(QueuedScans(ship), Is.EqualTo(1), "the scan moves with the ship");

        Step(_game, 3);
        Assert.That(_game.TimePulse.LastFault, Is.Null, () => _game.TimePulse.LastFault!.ExceptionText);
        Assert.That(QueuedScans(ship), Is.EqualTo(1));
    }
}
