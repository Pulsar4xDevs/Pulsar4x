using System;
using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Sensors;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests.Weapons;

/// <summary>
/// A launched missile has a sensor profile (docs/plans/sensor-rework.md, missile and fire-control questions): sunlight
/// off its body from launch, its drive plume only while it burns. Point defence and seekers find it by detection
/// (<see cref="MissileTargeting.Sees"/>); there is no map rule for missiles any more, and a fire control's torch gets its echo.
/// </summary>
[TestFixture]
[NonParallelizable]
public class MissileSensorProfileTests
{
    OrdnanceTestKit _kit = null!;
    Entity _enemyShip = null!, _playerShip = null!;

    [SetUp]
    public void Quickstart()
    {
        _kit = OrdnanceTestKit.Quickstart();
        var enemy = _kit.Enemy("Belters");
        _kit.Info.Data.Unlock("ordnance-cargo-hold");
        var parts = _kit.ShipDesign.Components.ToList();
        parts.Add((_kit.Part("ordnance-cargo-hold", _ => { }), 1));
        var shooterDesign = new ShipDesign(_kit.Info, "Profile Shooter", parts, _kit.ShipDesign.Armor, "profile-shooter-" + Guid.NewGuid().ToString("N"));
        _enemyShip = ShipFactory.CreateShip(shooterDesign, _kit.Faction, _kit.Planet, 0, "Enemy Shooter");
        _enemyShip.FactionOwnerID = enemy.Id;
        if (!enemy.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        if (!_enemyShip.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        factionInfoDB.Data.Unlock(newtonThrustAbilityDB.FuelType);
        _playerShip = ShipFactory.CreateShip(_kit.ShipDesign, _kit.Faction, _kit.Planet, 0.0005, "Player Target");
    }

    Entity Launch()
    {
        var design = _kit.Missile("prof-" + Guid.NewGuid().ToString("N"), 2, (_kit.Srb(), 1), (_kit.Explosive(), 1));
        CargoTransferProcessor.AddStartingCount(_enemyShip, design, 1);
        var missile = MissileProcessor.LaunchMissile(_enemyShip, _playerShip, new MissileLauncherAtb(0, 0, 0, 0, 1000, 10), design, 1);
        Assert.That(missile, Is.Not.Null, "launched");
        return missile!;
    }

    [Test]
    public void ALaunchedMissile_ReflectsSunlight_AndShowsItsPlume_AndTheTorchGetsItsEcho()
    {
        var missile = Launch();
        if (!missile.TryGetDataBlob<SensorProfileDB>(out var profile)) throw new KeyNotFoundException(nameof(SensorProfileDB));
        Assert.That(profile.ReflectedEMSpectra, Is.Not.Empty, "sunlight off its body from the moment it is launched");
        Assert.That(profile.ReflectedEMSpectra.Sum(r => r.Magnitude), Is.GreaterThan(1), "watts");
        Assert.That(profile.EmittedEMSpectra, Is.Not.Empty, "its booster is lit");

        double missileEcho = FireControlTracking.EchoSigmaRho(missile);
        Assert.That(missileEcho, Is.GreaterThan(0), "a fire control's torch gets an echo");
        Assert.That(missileEcho, Is.LessThan(FireControlTracking.EchoSigmaRho(_playerShip)), "far smaller than a hull's");
    }

    [Test]
    public void PlumeGoesOut_WhenTheEngineStops_AndComesBack_WhenItBurns()
    {
        var missile = Launch();
        if (!missile.TryGetDataBlob<NewtonMoveDB>(out var move)) throw new KeyNotFoundException(nameof(NewtonMoveDB));
        var processor = new MissileGuidanceProcessor();

        move.ManuverDeltaV = Vector3.Zero;
        processor.ProcessEntity(missile, 1);
        Assume.That(missile.IsValid, Is.True);
        if (!missile.TryGetDataBlob<SensorProfileDB>(out var sensorProfileDB)) throw new KeyNotFoundException(nameof(SensorProfileDB));
        Assert.That(sensorProfileDB.EmittedEMSpectra, Is.Empty, "coasting: no plume");
        if (!missile.TryGetDataBlob<SensorProfileDB>(out var missileSensorProfileDB)) throw new KeyNotFoundException(nameof(SensorProfileDB));
        Assert.That(missileSensorProfileDB.ReflectedEMSpectra, Is.Not.Empty, "still lit by the Sun");

        move.ManuverDeltaV = new Vector3(10, 0, 0);
        processor.ProcessEntity(missile, 1);
        Assume.That(missile.IsValid, Is.True);
        if (!missile.TryGetDataBlob<SensorProfileDB>(out var sensorProfileDB2)) throw new KeyNotFoundException(nameof(SensorProfileDB));
        Assert.That(sensorProfileDB2.EmittedEMSpectra, Is.Not.Empty, "burning again: the plume is back");
    }

    [Test]
    public void TheTarget_SeesTheMissile_WithItsOwnSensors_NotByTheMapRule()
    {
        var missile = Launch();
        Assume.That(_playerShip.Manager!.GetSensorContacts(_kit.Faction.Id).SensorContactExists(missile.Id), Is.False, "no scan has caught it");
        Assert.That(MissileTargeting.Sees(_playerShip, missile), Is.True, "its sensors detect the missile a few km off");

        // Blind the target: no sensor, no contact. Neither point defence nor the map knows the missile is there.
        if (!_playerShip.TryGetDataBlob<SensorAbilityDB>(out var sensorAbilityDB)) throw new KeyNotFoundException(nameof(SensorAbilityDB));
        foreach (var sensor in sensorAbilityDB.InstanceStates)
            sensor.ComponentInstance.IsEnabled = false;
        Assert.That(_playerShip.Manager.IsEntityVisibleToFaction(missile, _kit.Faction.Id), Is.False, "no map rule: aimed at the player is not seen");
        Assert.That(MissileTargeting.Sees(_playerShip, missile), Is.False, "no sensor, no contact: point defence does not see it");
    }
}
