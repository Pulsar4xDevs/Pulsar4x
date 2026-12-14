using System;
using System.Linq;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Api;
using Pulsar4X.Factions;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests.Weapons;

/// <summary>The Orbital Strike QA start (GameData/scenarios/orbital-strike-qa): a warship in low orbit over a hostile colony on Earth.</summary>
[TestFixture]
[NonParallelizable]
public class OrbitalStrikeQaStartTests
{
    const string Scenario = "Pulsar4x.Scenario.OrbitalStrikeQA";

    [Test]
    public void Scenario_PutsTheArmedWarshipOverAHostileColonyOnEarth_AndARailgunStrikeResolves()
    {
        var created = GameSetup.NewFromScenario("Data", Scenario, 12345);
        var game = created.Game;
        game.Settings.EnforceSingleThread = true;
        var player = created.Faction;
        var colony = OrbitalStrikeQaStart.TargetColony(game, game.StartingGameData);
        var ship = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            .Single(s => s.GetDataBlob<ShipInfoDB>().Design.UniqueID == OrbitalStrikeQaStart.ShipDesignId);

        // The colony: hostile, on Earth, with the installations to strike and a turret.
        Assert.That(colony.GetDataBlob<ColonyInfoDB>().PlanetEntity, Is.SameAs(created.Body), "on Earth, the player's start");
        Assert.That(player.GetDataBlob<FactionInfoDB>().Stances[colony.FactionOwnerID], Is.EqualTo(FactionStance.Hostile));
        var installations = GroundStrike.Installations(colony);
        foreach (var name in new[] { "Warehouse", "Prefab Factory", "Iron Mine", "Beam Fire Control", "Laser Weapon", "Fission Plant 15 MW" })
            Assert.That(installations.Any(i => i.Design.Name == name), Is.True, name);

        // The ship: the player's, in low orbit over Earth, each weapon on its own fire control, ammunition aboard.
        Assert.That(ship.FactionOwnerID, Is.EqualTo(player.Id));
        Assert.That(GroundStrike.TryGetGeometry(ship, colony, out var g), Is.True, "low enough to strike");
        Assert.That(g.AltitudeM, Is.EqualTo(OrbitalStrikeQaStart.AltitudeM).Within(5000));
        var fireControls = ship.GetDataBlob<ComponentInstancesDB>().AllComponents.Values
            .Where(c => c.HasAblity<FireControlAbilityState>()).Select(c => c.GetAbilityState<FireControlAbilityState>()).ToList();
        var armed = fireControls.Where(f => f.GetChildrenInstances().Length == 1).Select(f => f.GetChildrenInstances()[0].Design).ToList();
        Assert.That(armed, Has.Count.EqualTo(3), "railgun, laser and missile tube, each on its own fire control");
        Assert.That(armed.Count(d => d.HasAttribute<KineticWeaponAtb>()), Is.EqualTo(1));
        Assert.That(armed.Count(d => d.HasAttribute<MissileLauncherAtb>()), Is.EqualTo(1));
        Assert.That(armed.Count(d => d.Name == "Laser Weapon"), Is.EqualTo(1));
        var railgun = armed.Single(d => d.HasAttribute<KineticWeaponAtb>()).GetAttribute<KineticWeaponAtb>();
        var cargo = ship.GetDataBlob<CargoStorageDB>();
        var info = player.GetDataBlob<FactionInfoDB>();
        Assert.That(cargo.GetUnitsStored(info.Data.CargoGoods[railgun.MaterialId], false), Is.GreaterThan(0), "slugs aboard");
        Assert.That(cargo.GetUnitsStored(info.MissileDesigns[OrbitalStrikeQaStart.MissileId], false), Is.EqualTo(OrbitalStrikeQaStart.Missiles), "missiles aboard");

        // "Colonies below" lists it, in strike range, with its installations to aim at.
        var view = new Pulsar4X.Engine.Api.GameProjector(game).ProjectEntity(ship, player.Id).GetView<Pulsar4X.Api.FireControlView>()!;
        var below = view.GroundTargets.Single(t => t.ColonyId == colony.Id);
        Assert.That(below.InStrikeRange, Is.True);
        Assert.That(below.Installations, Has.Count.EqualTo(installations.Count));

        // The colony's turret engages the ship on its own.
        PlanetaryDefenceProcessor.Defend(colony);
        var turret = colony.GetDataBlob<ComponentInstancesDB>().AllComponents.Values.Single(c => c.HasAblity<FireControlAbilityState>()).GetAbilityState<FireControlAbilityState>();
        Assert.That(turret.Target, Is.SameAs(ship));
        Assert.That(turret.ComponentInstance.IsWorking, Is.True, "the turret works: the colony has a fission plant, fuel and a battery");
        Assert.That(turret.ChildrenStates.OfType<WeaponState>().Count(w => w.ComponentInstance.IsWorking), Is.EqualTo(2), "both lasers joined it");

        // One railgun strike aimed at the warehouse, through the Set Target order, the gun and the salvo landing.
        var warehouse = installations.First(i => i.Design.Name == "Warehouse");
        var railgunFc = fireControls.Single(f => f.GetChildrenInstances().Any(c => c.Design.HasAttribute<KineticWeaponAtb>()));
        Assert.That(SetTargetFireControlOrder.CreateCommand(game, ship.StarSysDateTime, player.Id, ship.Id, railgunFc.ComponentInstance.UniqueID, colony.Id, warehouse.SlotId), Is.True);
        var gun = railgunFc.GetChildrenInstances()[0].GetAbilityState<KineticWeaponState>();
        int fired = 0;
        for (int s = 0; s <= 600 && fired == 0; s += 5)
            fired = railgun.TryFire(ship, colony, gun, ship.StarSysDateTime + TimeSpan.FromSeconds(s));
        Assert.That(fired, Is.GreaterThan(0), "the railgun charges from the ship and fires");
        var salvo = ship.Manager.GetAllDataBlobsOfType<KineticSalvoDB>().Single(k => k.TargetEntity == colony);
        Assert.That(salvo.AimSlotId, Is.EqualTo(warehouse.SlotId));
        Assert.DoesNotThrow(() => KineticSalvoProcessor.UpdateSalvo(salvo, (int)Math.Ceiling((salvo.ArrivalTime - salvo.FiredAt).TotalSeconds) + 1));
        Assert.That(colony.GetDataBlob<ColonyStrikeDB>().Impacts, Is.EqualTo(fired));
    }
}
