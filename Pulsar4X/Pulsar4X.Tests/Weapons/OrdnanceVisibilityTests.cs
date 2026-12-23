using System;
using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Engine.Sensors;
using Pulsar4X.Factions;
using Pulsar4X.Sensors;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests.Weapons;

/// <summary>
/// Ordnance in flight on the map. Missiles, kinetic salvos and beams practically never became sensor contacts (salvos
/// and beams have no sensor profile; a missile lives seconds between sensor scans a minute apart), so a side never saw
/// the missiles and rounds fired at it (in the Ceres fight the enemy seemed not to fire missiles at all), and no client
/// ever drew a kinetic salvo, its own included. A faction now sees salvos and beams aimed at it or fired by a ship it
/// can see (<see cref="EntityManager.ShotVisible"/>), salvos project a <see cref="KineticSalvoView"/>, and the map draws a
/// tracer. A missile is seen only through a sensor contact (<see cref="MissileContacts"/>), which the missile pass keeps
/// up every second.
/// </summary>
[TestFixture]
[NonParallelizable]
public class OrdnanceVisibilityTests
{
    OrdnanceTestKit _kit = null!;
    Entity _player = null!, _enemy = null!, _bystander = null!;
    Entity _enemyShip = null!, _playerShip = null!;
    GameProjector _projector = null!;

    [OneTimeSetUp]
    public void Quickstart()
    {
        _kit = OrdnanceTestKit.Quickstart();
        _player = _kit.Faction;
        _enemy = _kit.Enemy("Belters");
        _bystander = _kit.Enemy("Watchers");
        // About 6 km apart at the colony planet, inside autocannon reach.
        _kit.Info.Data.Unlock("ordnance-cargo-hold");
        var parts = _kit.ShipDesign.Components.ToList();
        parts.Add((_kit.Part("ordnance-cargo-hold", _ => { }), 1));
        var shooterDesign = new ShipDesign(_kit.Info, "Visibility Shooter", parts, _kit.ShipDesign.Armor, "visibility-shooter-" + Guid.NewGuid().ToString("N"));
        _enemyShip = ShipFactory.CreateShip(shooterDesign, _player, _kit.Planet, 0, "Enemy Shooter");
        _enemyShip.FactionOwnerID = _enemy.Id;
        // A bare faction has no fuel unlocked, and stowing or launching a missile re-reads the fuel mass by the owner's cargo list.
        if (!_enemy.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        if (!_enemyShip.TryGetDataBlob<Pulsar4X.Movement.NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Movement.NewtonThrustAbilityDB));
        factionInfoDB.Data.Unlock(newtonThrustAbilityDB.FuelType);
        _playerShip = ShipFactory.CreateShip(_kit.ShipDesign, _player, _kit.Planet, 0.0005, "Player Target");
        _projector = new GameProjector(_kit.Game);
    }

    EntityManager Manager => _enemyShip.Manager!;

    void SeeOnSensors(Entity faction, Entity seen)
        => Manager.GetSensorContacts(faction.Id).AddContact(new SensorContact(faction, seen, Manager.StarSysDateTime));

    [Test, Order(1)]
    public void EnemyMissile_FiredAtThePlayer_IsVisibleOnlyOnceDetected_AndProjectedAsAMissile()
    {
        var design = _kit.Missile("vis-" + Guid.NewGuid().ToString("N"), 2, (_kit.Srb(), 1), (_kit.Explosive(), 1));
        CargoTransferProcessor.AddStartingCount(_enemyShip, design, 2);
        Assume.That(design.IsValid, Is.True, string.Join("; ", design.ValidationErrors));
        if (!_enemyShip.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assume.That(cargoStorageDB.GetUnitsStored(design, false), Is.EqualTo(2), "stowed");
        var missile = MissileProcessor.LaunchMissile(_enemyShip, _playerShip, new MissileLauncherAtb(0, 0, 0, 0, 1000, 10), design, 1);
        Assert.That(missile, Is.Not.Null, "the enemy launched");
        Assert.That(missile!.FactionOwnerID, Is.EqualTo(_enemy.Id));
        Assert.That(Manager.IsEntityVisibleToFaction(missile, _player.Id), Is.False, "aimed at the player is not enough: no contact yet");

        // The per-second missile pass: the player's ship detects it a few km off.
        MissileContacts.Update(Manager, Manager.StarSysDateTime);
        Assert.That(Manager.GetSensorContacts(_player.Id).SensorContactExists(missile.Id), Is.True);
        Assert.That(Manager.IsEntityVisibleToFaction(missile, _player.Id), Is.True, "the side that detects it sees it");
        Assert.That(Manager.IsEntityVisibleToFaction(missile, _bystander.Id), Is.False, "a side with no sensors here does not");
        Assert.That(Manager.GetFilteredEntities(EntityFilter.Hostile, _player.Id).Select(e => e.Id), Does.Contain(missile.Id),
            "it is in the player's system snapshot");

        var snapshot = _projector.ProjectEntity(missile, _player.Id);
        Assert.That(snapshot.Relation, Is.EqualTo(OwnerRelation.Hostile));
        Assert.That(snapshot.GetView<ProjectileView>()?.TargetId, Is.EqualTo(_playerShip.Id), "drawn as a missile, aimed at the player's ship");
        Assert.That(snapshot.HasView<PositionView>(), Is.True);
        Assert.That(snapshot.HasView<NewtonMoveView>(), Is.True);
    }

    [Test, Order(2)]
    public void EnemySalvo_IsVisibleToItsTarget_AndToASideThatSeesTheShooter_AndProjectsAKineticSalvoView()
    {
        _kit.Info.Data.Unlock("autocannon");
        var gunDesign = _kit.Part("autocannon", _ => { });
        var instance = new ComponentInstance(gunDesign);
        _enemyShip.AddComponent(instance);
        var atb = gunDesign.GetAttribute<KineticWeaponAtb>();
        var before = Manager.GetAllEntitiesWithDataBlob<KineticSalvoDB>().Select(e => e.Id).ToHashSet();
        Assert.That(atb.TryFire(_enemyShip, _playerShip, instance.GetAbilityState<KineticWeaponState>(), Manager.StarSysDateTime), Is.GreaterThan(0));
        var salvo = Manager.GetAllEntitiesWithDataBlob<KineticSalvoDB>().Single(e => !before.Contains(e.Id));
        if (!salvo.TryGetDataBlob<KineticSalvoDB>(out var db)) throw new KeyNotFoundException(nameof(KineticSalvoDB));

        Assert.That(Manager.IsEntityVisibleToFaction(salvo, _player.Id), Is.True, "the target's side sees the rounds coming");
        Assert.That(Manager.IsEntityVisibleToFaction(salvo, _bystander.Id), Is.False);
        SeeOnSensors(_bystander, _enemyShip);
        Assert.That(Manager.IsEntityVisibleToFaction(salvo, _bystander.Id), Is.True, "a side with the shooter on sensors sees its rounds");

        foreach (var viewer in new[] { _enemy, _player })
        {
            var snapshot = _projector.ProjectEntity(salvo, viewer.Id);
            var view = snapshot.GetView<KineticSalvoView>();
            Assert.That(view, Is.Not.Null, $"a salvo projects a view the map can draw (viewer {viewer.Id})");
            Assert.That(view!.Rounds, Is.EqualTo(db.Rounds));
            Assert.That(view.TargetId, Is.EqualTo(_playerShip.Id));
            Assert.That(view.VelocityMs.X, Is.EqualTo(db.VelocityVector.X));
            Assert.That(view.VelocityMs.Y, Is.EqualTo(db.VelocityVector.Y));
            Assert.That(snapshot.HasView<PositionView>(), Is.True);
            Assert.That(SystemMapIcons.CanIcon(snapshot), Is.True);
        }
    }

    [Test]
    public void Tracer_TrailsBehindTheSalvo_AFixedLengthOnScreen()
    {
        var tail = KineticSalvoIcon.TracerTail(new Orbital.Vector2(100, 100), new Orbital.Vector2(400, 100), 10);
        Assert.That(tail.X, Is.EqualTo(90).Within(1e-9));
        Assert.That(tail.Y, Is.EqualTo(100).Within(1e-9));

        tail = KineticSalvoIcon.TracerTail(new Orbital.Vector2(0, 0), new Orbital.Vector2(3e-6, 4e-6), 10);
        Assert.That(tail.X, Is.EqualTo(-6).Within(1e-9), "zoomed far out it still has its length");
        Assert.That(tail.Y, Is.EqualTo(-8).Within(1e-9));

        tail = KineticSalvoIcon.TracerTail(new Orbital.Vector2(5, 5), new Orbital.Vector2(5, 5), 10);
        Assert.That((tail.X, tail.Y), Is.EqualTo((5.0, 15.0)), "no motion on screen: a short streak, not nothing");
    }
}
