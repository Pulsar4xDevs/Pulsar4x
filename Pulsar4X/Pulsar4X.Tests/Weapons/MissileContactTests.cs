using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Events;
using Pulsar4X.Factions;
using Pulsar4X.Movement;
using Pulsar4X.Sensors;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests.Weapons;

/// <summary>
/// No missile is shown by rule: a faction sees and draws a hostile missile only while it holds a sensor contact on it,
/// which <see cref="MissileContacts"/> keeps up each second from the faction's own receivers. Each new contact is
/// logged once (<see cref="EventType.ContactGained"/>); when a faction
/// regains a lost contact, that sighting is counted in the contact's one log entry.
/// </summary>
[TestFixture]
[NonParallelizable]
public class MissileContactTests
{
    OrdnanceTestKit _kit = null!;
    Entity _enemy = null!, _bystander = null!;
    Entity _enemyShip = null!, _playerShip = null!;

    [SetUp]
    public void Quickstart()
    {
        _kit = OrdnanceTestKit.Quickstart();
        _enemy = _kit.Enemy("Belters");
        _bystander = _kit.Enemy("Watchers");
        _kit.Info.Data.Unlock("ordnance-cargo-hold");
        var parts = _kit.ShipDesign.Components.ToList();
        parts.Add((_kit.Part("ordnance-cargo-hold", _ => { }), 1));
        var shooterDesign = new ShipDesign(_kit.Info, "Contact Shooter", parts, _kit.ShipDesign.Armor, "contact-shooter-" + Guid.NewGuid().ToString("N"));
        _enemyShip = ShipFactory.CreateShip(shooterDesign, _kit.Faction, _kit.Planet, 0, "Enemy Shooter");
        _enemyShip.FactionOwnerID = _enemy.Id;
        if (!_enemy.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        if (!_enemyShip.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        factionInfoDB.Data.Unlock(newtonThrustAbilityDB.FuelType);
        _playerShip = ShipFactory.CreateShip(_kit.ShipDesign, _kit.Faction, _kit.Planet, 0.0005, "Player Target");
    }

    EntityManager Manager => _playerShip.Manager!;

    Entity Launch()
    {
        var design = _kit.Missile("contact-" + Guid.NewGuid().ToString("N"), 2, (_kit.Srb(), 1), (_kit.Explosive(), 1));
        CargoTransferProcessor.AddStartingCount(_enemyShip, design, 1);
        var missile = MissileProcessor.LaunchMissile(_enemyShip, _playerShip, new MissileLauncherAtb(0, 0, 0, 0, 1000, 10), design, 1);
        Assert.That(missile, Is.Not.Null, "launched");
        return missile!;
    }

    /// <summary>Turns off (or on) every sensor of the player's side in the system: its ships and colonies.</summary>
    void Blind(bool blind)
    {
        foreach (var sensors in Manager.GetAllDataBlobsOfType<SensorAbilityDB>())
        {
            if (sensors.OwningEntity?.FactionOwnerID != _kit.Faction.Id)
                continue;
            foreach (var sensor in sensors.InstanceStates)
                sensor.ComponentInstance.IsEnabled = !blind;
        }
    }

    [Test]
    public void AMissile_IsShownOnlyWhileTheFactionHasItAsAContact_NotBecauseItIsAimedAtIt()
    {
        var missile = Launch();
        var now = Manager.StarSysDateTime;
        int player = _kit.Faction.Id;

        Assert.That(Manager.IsEntityVisibleToFaction(missile, player), Is.False, "aimed at the player, but nothing has detected it yet");
        Assert.That(Manager.IsEntityVisibleToFaction(missile, _enemy.Id), Is.True, "its own side sees it");

        MissileContacts.Update(Manager, now);
        Assert.That(Manager.HasSensorContact(player, missile.Id), Is.True, "the target's sensors see the missile a few km off");
        Assert.That(Manager.IsEntityVisibleToFaction(missile, player), Is.True);
        Assert.That(Manager.GetFilteredEntities(EntityFilter.Hostile, player).Select(e => e.Id), Does.Contain(missile.Id), "it is in the player's system snapshot");
        Assert.That(new GameProjector(_kit.Game).ProjectSystem((StarSystem)Manager, player).Entities.Select(e => e.Id), Does.Contain(missile.Id));
        Assert.That(Manager.IsEntityVisibleToFaction(missile, _bystander.Id), Is.False, "a side with no sensors here never sees it");

        // Blind: the contact holds for a few seconds (no flicker on the map), then goes.
        Blind(true);
        MissileContacts.Update(Manager, now.AddSeconds(MissileContacts.LoseAfter_s - 1));
        Assert.That(Manager.IsEntityVisibleToFaction(missile, player), Is.True, "a short gap keeps the contact");
        MissileContacts.Update(Manager, now.AddSeconds(MissileContacts.LoseAfter_s));
        Assert.That(Manager.IsEntityVisibleToFaction(missile, player), Is.False, "no detection for LoseAfter_s: no contact, not drawn");
        Assert.That(MissileTargeting.Sees(_playerShip, missile), Is.False, "and point defence does not see it");
        if (!_kit.Faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(factionFactionInfoDB.SensorContacts.ContainsKey(missile.Id), Is.False, "the faction does not keep a memory of a lost missile");
    }

    [Test]
    public void ANewContact_IsLoggedOnce_AndEveryRegainCountsInTheSameEntry()
    {
        var missile = Launch();
        var now = Manager.StarSysDateTime;
        var gained = new List<Event>();
        _kit.Game.Events.Subscribe(EventType.ContactGained, gained.Add);
        int player = _kit.Faction.Id;

        MissileContacts.Update(Manager, now);
        MissileContacts.Update(Manager, now.AddSeconds(1));
        MissileContacts.Update(Manager, now.AddSeconds(2));
        var mine = gained.Where(e => e.FactionId == player && e.EntityId == missile.Id).ToList();
        Assert.That(mine, Has.Count.EqualTo(1), "one entry for the new contact, not one per tick");
        Assert.That(mine[0].Message, Does.StartWith("New contact: missile"));
        Assert.That(mine[0].StarDate, Is.EqualTo(now));

        // Lost and regained: another sighting, marked known.
        Blind(true);
        MissileContacts.Update(Manager, now.AddSeconds(10));
        Assume.That(Manager.HasSensorContact(player, missile.Id), Is.False, "lost");
        Blind(false);
        MissileContacts.Update(Manager, now.AddSeconds(11));
        Assume.That(Manager.HasSensorContact(player, missile.Id), Is.True, "regained");
        Assert.That(gained.Count(e => e.FactionId == player && e.EntityId == missile.Id), Is.EqualTo(2), "a quick reacquire is another sighting");

        // Lost for longer, then regained: another sighting in the same entry.
        Blind(true);
        MissileContacts.Update(Manager, now.AddSeconds(20));
        Assume.That(Manager.HasSensorContact(player, missile.Id), Is.False, "lost again");
        Blind(false);
        var later = now.AddSeconds(11) + TimeSpan.FromHours(6);
        MissileContacts.Update(Manager, later);
        var all = gained.Where(e => e.FactionId == player && e.EntityId == missile.Id).ToList();
        Assert.That(all, Has.Count.EqualTo(3), "each regain is a sighting");
        Assert.That(all[2].StarDate, Is.EqualTo(later));
        Assert.That(all.Select(e => e.ContactTraits), Is.EqualTo(new[] { Pulsar4X.Api.ContactTraits.None, Pulsar4X.Api.ContactTraits.Known, Pulsar4X.Api.ContactTraits.Known }),
            "a later sighting is a known contact, though the faction keeps no memory of a lost missile");
        var entries = ((Pulsar4X.Factions.FactionInfoDB)_kit.Faction.GetDataBlob<Pulsar4X.Factions.FactionInfoDB>()).EventLog.GetEvents()
            .Where(e => e.EventType == EventType.ContactGained && e.EntityId == missile.Id).ToList();
        Assert.That(entries, Has.Count.EqualTo(1));
        Assert.That(entries[0].SightingCount, Is.EqualTo(3));
        Assert.That(gained.Any(e => e.FactionId == _enemy.Id && e.EntityId == missile.Id), Is.False, "a side does not log its own missile");
    }
}
