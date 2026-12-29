using System;
using System.Linq;
using System.Collections.Generic;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Api;
using Pulsar4X.Factions;
using Pulsar4X.Sensors;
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
            .Single(s => (s.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB) ? shipInfoDB : throw new KeyNotFoundException(nameof(ShipInfoDB))).Design.UniqueID == OrbitalStrikeQaStart.ShipDesignId);

        // The colony: hostile, on Earth, with the installations to strike and a turret.
        if (!colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        Assert.That(colonyInfoDB.PlanetEntity, Is.SameAs(created.Body), "on Earth, the player's start");
        if (!player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(factionInfoDB.Stances[colony.FactionOwnerID], Is.EqualTo(FactionStance.Hostile));
        var installations = GroundStrike.Installations(colony);
        foreach (var name in new[] { "Warehouse", "Prefab Factory", "Iron Mine", "Fission Plant 15 MW" })
            Assert.That(installations.Any(i => i.Design.Name == name), Is.True, name);
        foreach (var id in new[] { "default-design-beam-fire-control", "default-design-laser-weapon" })
            Assert.That(installations.Any(i => i.Design.UniqueID == id), Is.True, id);

        // The ship: the player's, in low orbit over Earth, each weapon on its own fire control, ammunition aboard.
        Assert.That(ship.FactionOwnerID, Is.EqualTo(player.Id));
        Assert.That(GroundStrike.TryGetGeometry(ship, colony, out var g), Is.True, "low enough to strike");
        Assert.That(g.AltitudeM, Is.EqualTo(OrbitalStrikeQaStart.AltitudeM).Within(5000));
        if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        var fireControls = componentInstancesDB.AllComponents.Values
            .Where(c => c.HasAblity<FireControlAbilityState>()).Select(c => c.GetAbilityState<FireControlAbilityState>()).ToList();
        var armed = fireControls.Where(f => f.GetChildrenInstances().Length == 1).Select(f => f.GetChildrenInstances()[0].Design).ToList();
        Assert.That(armed, Has.Count.EqualTo(3), "railgun, laser and missile tube, each on its own fire control");
        Assert.That(armed.Count(d => d.HasAttribute<KineticWeaponAtb>()), Is.EqualTo(1));
        Assert.That(armed.Count(d => d.HasAttribute<MissileLauncherAtb>()), Is.EqualTo(1));
        Assert.That(armed.Count(d => d.UniqueID == "default-design-laser-weapon"), Is.EqualTo(1));
        var railgun = armed.Single(d => d.HasAttribute<KineticWeaponAtb>()).GetAttribute<KineticWeaponAtb>();
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargo)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        if (!player.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(cargo.GetUnitsStored(info.Data.CargoGoods[railgun.MaterialId], false), Is.GreaterThan(0), "slugs aboard");
        Assert.That(cargo.GetUnitsStored(info.MissileDesigns[OrbitalStrikeQaStart.MissileId], false), Is.EqualTo(OrbitalStrikeQaStart.Missiles), "missiles aboard");

        // "Colonies below" lists it, in strike range, with its installations to aim at.
        var view = new Pulsar4X.Engine.Api.GameProjector(game).ProjectEntity(ship, player.Id).GetView<Pulsar4X.Api.FireControlView>()!;
        var below = view.GroundTargets.Single(t => t.ColonyId == colony.Id);
        Assert.That(below.InStrikeRange, Is.True);
        Assert.That(below.Installations, Has.Count.EqualTo(installations.Count));

        // The colony's turret engages the ship on its own.
        PlanetaryDefenceProcessor.Defend(colony);
        if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var colonyComponentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        var turret = colonyComponentInstancesDB.AllComponents.Values.Single(c => c.HasAblity<FireControlAbilityState>()).GetAbilityState<FireControlAbilityState>();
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
        var salvo = ship.Manager!.GetAllDataBlobsOfType<KineticSalvoDB>().Single(k => k.TargetEntity == colony);
        Assert.That(salvo.AimSlotId, Is.EqualTo(warehouse.SlotId));
        Assert.DoesNotThrow(() => KineticSalvoProcessor.UpdateSalvo(salvo, (int)Math.Ceiling((salvo.ArrivalTime - salvo.FiredAt).TotalSeconds) + 1));
        if (!colony.TryGetDataBlob<ColonyStrikeDB>(out var colonyStrikeDB)) throw new KeyNotFoundException(nameof(ColonyStrikeDB));
        Assert.That(colonyStrikeDB.Impacts, Is.EqualTo(fired));
    }

    /// <summary>
    /// The colony lock is the torch's echo (docs/plans/space-to-ground-combat.md, Targeting; <see cref="ColonyEcho"/>): the frigate's
    /// fire control locks the QA colony from its low orbit through the normal signal to noise, and a one-warehouse outpost beside
    /// it gives far less echo, so it is locked only from closer.
    /// </summary>
    [Test]
    public void FireControl_LocksTheColony_ByItsEcho_AndATinyOutpostOnlyFromCloser()
    {
        var created = GameSetup.NewFromScenario("Data", Scenario, 12345);
        var game = created.Game;
        game.Settings.EnforceSingleThread = true;
        var colony = OrbitalStrikeQaStart.TargetColony(game, game.StartingGameData);
        var ship = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            .Single(s => (s.TryGetDataBlob<ShipInfoDB>(out var sShipInfoDB) ? sShipInfoDB : throw new KeyNotFoundException(nameof(ShipInfoDB))).Design.UniqueID == OrbitalStrikeQaStart.ShipDesignId);
        if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var shipComponentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        var fc = shipComponentInstancesDB.AllComponents.Values.Where(c => c.HasAblity<FireControlAbilityState>())
            .Select(c => c.GetAbilityState<FireControlAbilityState>()).First(f => f.GetChildrenInstances().Length == 1);
        var torch = fc.ComponentInstance.Design.GetAttribute<BeamFireControlAtbDB>().Torch;
        var now = ship.StarSysDateTime;
        double range = (FireControlTracking.PositionOf(ship) - (colony.TryGetDataBlob<Pulsar4X.Movement.PositionDB>(out var positionDB) ? positionDB : throw new KeyNotFoundException(nameof(Pulsar4X.Movement.PositionDB))).AbsolutePosition).Length();

        fc.SetTarget(colony);
        var track = FireControlTracking.Update(ship, fc, now);
        double echo = FireControlTracking.EchoSigmaRho(colony, range, torch.Beam_sr);
        TestContext.Out.WriteLine(FormattableString.Invariant(
            $"QA colony ({GroundStrike.Installations(colony).Count} installations): σρ {ColonyEcho.SigmaRho(colony):N0} m² whole, {echo:N0} m² in the spot from {range / 1000:N0} km; lock range {torch.LockRange_m(echo) / 1000:N0} km; SNR {track.SignalToNoise:0.0}; reference hull (150 m²) {torch.LockRange_m(150) / 1000:N0} km"));
        Assert.That(track.BelowHorizon, Is.False);
        Assert.That(track.ActiveLock, Is.True, "the echo is over the threshold: a real lock, not plain view");
        Assert.That(track.Locked, Is.True);
        Assert.That(echo, Is.GreaterThan(ActiveSensorMath.ReferenceTargetSigmaRho_m2), "a colony returns more than a hull");

        // A tiny outpost: one warehouse, next to the colony.
        var owner = game.Factions[colony.FactionOwnerID];
        if (!owner.TryGetDataBlob<FactionInfoDB>(out var ownerFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var species = ownerFactionInfoDB.Species[0];
        if (!colony.TryGetDataBlob<ColonyInfoDB>(out var colonyColonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        var body = colonyColonyInfoDB.PlanetEntity;
        var outpost = ColonyFactory.CreateColony(owner, species, body, 10);
        if (!colony.TryGetDataBlob<ColonyInfoDB>(out var info)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        ColonySites.Place(outpost, info.SiteLatitudeDeg, info.SiteLongitudeDeg + 1);
        var warehouse = GroundStrike.Installations(colony).First(i => i.Design.Name == "Warehouse").Design;
        if (!outpost.TryGetDataBlob<ComponentInstancesDB>(out var outpostComponentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        foreach (var c in outpostComponentInstancesDB.AllComponents.Values.ToList())
            outpost.RemoveComponent(c);
        outpost.AddComponent(warehouse, 1);
        double outpostRange = (FireControlTracking.PositionOf(ship) - (outpost.TryGetDataBlob<Pulsar4X.Movement.PositionDB>(out var outpostPositionDB) ? outpostPositionDB : throw new KeyNotFoundException(nameof(Pulsar4X.Movement.PositionDB))).AbsolutePosition).Length();
        double outpostEcho = FireControlTracking.EchoSigmaRho(outpost, outpostRange, torch.Beam_sr);
        double outpostLock = torch.LockRange_m(outpostEcho);
        TestContext.Out.WriteLine(FormattableString.Invariant(
            $"Outpost (1 warehouse, {ColonyEcho.Of(warehouse, game.StartingGameData).AreaM2:N0} m² at albedo {ColonyEcho.Of(warehouse, game.StartingGameData).Albedo}): σρ {outpostEcho:N1} m², lock range on noise alone {outpostLock / 1000:N0} km, {outpostRange / 1000:N0} km away"));
        // A tenth before map-zoom item 9; the colony's site frame now follows Earth's tilted pole, which turns its layout
        // under the spot a little.
        Assert.That(outpostEcho, Is.LessThan(echo / 8), "a tiny outpost gives back far less");
        Assert.That(outpostLock, Is.LessThan(torch.LockRange_m(echo)), "and is locked only from closer");

        // Strike-3, item 4: ground clutter. The colony must stand out of the bare ground its spot lights round it.
        var site = ColonyEcho.SiteOf(colony);
        var outpostSite = ColonyEcho.SiteOf(outpost);
        double colonyLock = ColonyEcho.LockRange_m(torch, site), outpostClutterLock = ColonyEcho.LockRange_m(torch, outpostSite);
        foreach (var (name, x, r) in new[] { ("QA colony", site, range), ("outpost", outpostSite, outpostRange) })
        {
            double spot = torch.Beam_sr * r * r;
            TestContext.Out.WriteLine(FormattableString.Invariant(
                $"{name}: site {x.AreaM2:N0} m², σρ {x.SigmaRho:N0} m²; from {r / 1000:N0} km the spot is {spot:N0} m², clutter σρ {x.ClutterIn(spot):N0} m²; S/N {torch.SignalToNoise(x.SigmaRhoIn(spot), r):N1}, C/N {torch.SignalToNoise(x.ClutterIn(spot), r):N1}, S/(C+N) {ColonyEcho.SignalToClutterAndNoise(torch, x, r):N2}; lock range {ColonyEcho.LockRange_m(torch, x) / 1000:N0} km"));
        }
        Assert.That(track.ActiveLock, Is.True, "the frigate still locks a normal colony from its strike orbit");
        Assert.That(track.SignalToNoise, Is.EqualTo(ColonyEcho.SignalToClutterAndNoise(torch, site, range)).Within(1e-9), "the track's SNR is the clutter-limited one");
        Assert.That(colonyLock, Is.GreaterThan(range));
        Assert.That(outpostClutterLock, Is.LessThan(outpostLock / 2), "clutter cuts a small outpost's lock range hard");
        Assert.That(outpostClutterLock / outpostLock, Is.LessThan(colonyLock / torch.LockRange_m(site.SigmaRho)), "and the outpost's far more than the big colony's");
        // The ground echo in the spot grows as range²: close in a small outpost locks; far out it is lost in the clutter, not the noise.
        double far = Math.Min(outpostLock, 0.9 * outpostLock);
        double spotFar = torch.Beam_sr * far * far;
        Assert.That(torch.SignalToNoise(outpostSite.SigmaRhoIn(spotFar), far), Is.GreaterThan(1), "over the noise alone it would lock there");
        Assert.That(ColonyEcho.SignalToClutterAndNoise(torch, outpostSite, far), Is.LessThan(1), "but not over its own ground");

        // In play: the frigate's fire control at the outpost.
        fc.SetTarget(outpost);
        var outpostTrack = FireControlTracking.Update(ship, fc, now.AddSeconds(1));
        TestContext.Out.WriteLine(FormattableString.Invariant($"frigate at the outpost: locked {outpostTrack.ActiveLock}, SNR {outpostTrack.SignalToNoise:N2}, C/N {outpostTrack.ClutterToNoise:N1}, lock range {outpostTrack.LockRange_m / 1000:N0} km"));
        Assert.That(outpostTrack.LockRange_m, Is.EqualTo(outpostClutterLock).Within(1));
    }
}
