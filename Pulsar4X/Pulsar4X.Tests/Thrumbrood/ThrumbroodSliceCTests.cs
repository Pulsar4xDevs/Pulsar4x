using System;
using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Pulsar4X.Tests.Weapons;
using Pulsar4X.Thrumbrood;
using Pulsar4X.Weapons;
using static Pulsar4X.Tests.Thrumbrood.ThrumbroodScene;

namespace Pulsar4X.Tests.Thrumbrood;

/// <summary>
/// Thrumbrood combat slice C (docs/plans/thrumbrood-combat-plan.md): the organs fight, wired by hand (no AI yet). The bite is a
/// contact hit (Q6), the spines a chitin-throwing gun fed from the stores, the vents point defence, the crown a powered beam, the
/// sensor pits the fire control with a torch. Simple damage engine, no gas and fire, so the tests stay short.
/// </summary>
[TestFixture]
[NonParallelizable]
public class ThrumbroodSliceCTests
{
    static ThrumbroodScene Fight(ThrumbroodSettings? settings = null)
    {
        var s = Build(settings: settings);
        s.Game.Settings.DamageEngineId = SimpleDamageEngine.EngineId;
        s.Game.Settings.GasAndFireInNpcOnlyCombat = false;
        s.Game.Settings.EnforceSingleThread = true;
        return s;
    }

    /// <summary>An unarmed ship of the player, on the creature's circular orbit, <paramref name="distance_m"/> ahead of it.</summary>
    static Entity Freighter(ThrumbroodScene s, Entity creature, double distance_m)
    {
        if (!s.Player.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var design = info.ShipDesigns.Values
            .Where(d => !d.Components.Any(c => c.design.HasAttribute<GenericWeaponAtb>() || c.design.HasAttribute<PointDefenceAtb>()))
            .OrderByDescending(d => d.Components.Count).ThenBy(d => d.UniqueID)
            .First();
        if (!s.Body.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double r = 2 * massVolumeDB.RadiusInM; // where SpawnLarva puts the creature
        var ship = ShipFactory.CreateShip(design, s.Player, s.Body, 2 * Math.Asin(distance_m / (2 * r)), "Freighter");
        Assert.That(Distance(creature, ship), Is.EqualTo(distance_m).Within(distance_m * 0.01));
        return ship;
    }

    /// <summary>
    /// A harder bite than the plan's placeholders (5 kg at 50 m/s from new mandibles, a few kJ, which the freighter's armour stops in
    /// the simple engine), so the test sees the hit land. The real numbers are Tweaker's (see the report).
    /// </summary>
    static ThrumbroodSettings Hard() => new() { BiteSlugShare = 0.2, BiteJawSpeed_ms = 3_000 };

    static double Distance(Entity a, Entity b) => (MoveMath.GetAbsolutePosition(a) - MoveMath.GetAbsolutePosition(b)).Length();

    static ICargoable Good(ThrumbroodScene s, string id) => (s.Brood.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB))).Data.CargoGoods.GetAny(id)!;

    static long Units(ThrumbroodScene s, Entity creature, string id)
        => (creature.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB) ? cargoStorageDB : throw new KeyNotFoundException(nameof(CargoStorageDB))).GetUnitsStored(Good(s, id), false);

    static double Health(Entity ship)
        => ship.IsValid ? (ship.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB) ? componentInstancesDB : throw new KeyNotFoundException(nameof(ComponentInstancesDB))).AllComponents.Values.Sum(c => (double)c.HealthPercent) : 0;

    static KineticWeaponState Spine(Entity creature) => Part(creature, "spine-launcher")!.GetAbilityState<KineticWeaponState>();

    [Test]
    public void ALarva_IsBornWithASmallBiomassStore_AndAMealFillsItFirst()
    {
        var s = Build();
        var larva = s.Creature(1);
        if (!larva.TryGetDataBlob<CargoStorageDB>(out var larvaCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        double room = larvaCargoStorageDB.TypeStores["general-storage"].MaxVolume;
        Assert.That(room, Is.EqualTo(Organ(larva, "solar-skin").Mass_kg * s.Settings.SkinStore_m3PerKg).Within(1e-9));
        Assert.That(Units(s, larva, s.Settings.BiomassId), Is.Zero, "born empty");
        double growth = Db(larva).GrowthMass_kg;

        double stored = ThrumbroodGrowth.Feed(larva, 300);

        long fits = (long)Math.Floor(room / Good(s, s.Settings.BiomassId).VolumePerUnit);
        Assert.That(stored, Is.EqualTo(fits).Within(1));
        Assert.That(Units(s, larva, s.Settings.BiomassId), Is.EqualTo((long)stored));
        Assert.That(Db(larva).GrowthMass_kg, Is.EqualTo(growth + 300 - stored).Within(1e-9), "the rest is growth");
    }

    [Test]
    public void AStageEightCreature_WiredByHand_DamagesAShipWithItsSpines()
    {
        var s = Fight();
        var creature = s.Creature(8);
        var target = Freighter(s, creature, 50_000);
        if (!creature.TryGetDataBlob<CargoStorageDB>(out var creatureCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        creatureCargoStorageDB.AddCargoByUnit(Good(s, s.Settings.ChitinId), 200);
        double health = Health(target);
        long chitin = Units(s, creature, s.Settings.ChitinId);

        Assert.That(ThrumbroodWeapons.Engage(creature, target), Is.True);
        s.Game.TimePulse.TimeStep(s.Game.TimePulse.GameGlobalDateTime + TimeSpan.FromMinutes(4));

        Assert.That(Spine(creature).RoundsFired, Is.GreaterThan(0), "the spines fired");
        Assert.That(Health(target), Is.LessThan(health), "a part of the target lost health");
        Assert.That(Units(s, creature, s.Settings.ChitinId), Is.LessThan(chitin), "the reload took chitin from the stores");
    }

    [Test]
    public void TheSpines_ReloadFromGrownChitin()
    {
        var s = Build();
        var creature = s.Creature(8);
        var spine = Spine(creature);
        spine.RoundsLoaded = 0;
        if (!creature.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        cargoStorageDB.AddCargoByUnit(Good(s, s.Settings.BiomassId), 200);
        Assert.That(Units(s, creature, s.Settings.ChitinId), Is.Zero);

        ThrumbroodProcessor.Step(s.System, s.Day(1));

        long chitin = Units(s, creature, s.Settings.ChitinId);
        Assert.That(chitin, Is.EqualTo((long)Math.Floor(Organ(creature, "spine-launcher").Mass_kg * s.Settings.SpineChitin_kgPerDay)));
        Assert.That(Units(s, creature, s.Settings.BiomassId), Is.EqualTo(200 - chitin), "grown from the biomass");
        var gun = Part(creature, "spine-launcher")!.Design.GetAttribute<KineticWeaponAtb>();
        Assert.That(gun.LoadFromCargo(creature, gun.MagazineRounds), Is.EqualTo(gun.MagazineRounds), "the magazine refills from it");
    }

    [Test]
    public void ABiteAtOneKm_DamagesTheTarget_AndAtFiveKmDoesNot()
    {
        var s = Fight(Hard());
        var creature = s.Creature(4);
        var near = Freighter(s, creature, 1_000);
        var far = Freighter(s, creature, 5_000);
        double nearHealth = Health(near), farHealth = Health(far);
        var queue = s.Game.Damage.BeginQueue();

        Assert.That(ThrumbroodBite.TryBite(creature, far, queue), Is.False, "out of reach");
        Assert.That(ThrumbroodBite.TryBite(creature, near, queue), Is.True);
        queue.ResolveAll();

        Assert.That(Health(near), Is.LessThan(nearHealth));
        Assert.That(Health(far), Is.EqualTo(farHealth));
    }

    [Test]
    public void ABite_WaitsForItsCycle()
    {
        var s = Fight();
        var creature = s.Creature(4);
        var target = Freighter(s, creature, 1_000);
        var queue = s.Game.Damage.BeginQueue();
        Assert.That(ThrumbroodBite.TryBite(creature, target, queue), Is.True);
        Assert.That(ThrumbroodBite.TryBite(creature, target, queue), Is.False, "the jaws are not back yet");
        queue.ResolveAll();

        Db(creature).LastBiteAt -= TimeSpan.FromSeconds(s.Settings.BiteCycle_s);
        Assert.That(ThrumbroodBite.TryBite(creature, target, queue), Is.True, "a cycle later it bites again");
        queue.ResolveAll();
    }

    [Test]
    public void ABite_NeverHitsAColony()
    {
        var s = Fight(new ThrumbroodSettings { BiteRange_m = 1e12 }); // only the colony rule can refuse
        var creature = s.Creature(4);
        var colony = s.System.GetAllEntitiesWithDataBlob<ColonyInfoDB>().First();
        Assert.That(ThrumbroodBite.TryBite(creature, colony, s.Game.Damage.BeginQueue()), Is.False);
        Assert.That(Db(creature).LastBiteAt, Is.EqualTo(default(DateTime)));
    }

    [Test]
    public void TheHeatVents_ShootDownAMissile()
    {
        var kit = OrdnanceTestKit.Quickstart();
        var brood = ThrumbroodFactory.CreateFaction(kit.Game, new ThrumbroodSettings { VentShots_perSPerKg = 1, VentEffectiveness = 1 });
        kit.Info.Stances[brood.Id] = Pulsar4X.Api.FactionStance.Hostile;
        if (!brood.TryGetDataBlob<FactionInfoDB>(out var broodFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        broodFactionInfoDB.Stances[kit.Faction.Id] = Pulsar4X.Api.FactionStance.Hostile;
        var creature = ThrumbroodFactory.SpawnLarva(brood, kit.Planet);
        if (!brood.TryGetDataBlob<ThrumbroodFactionDB>(out var thrumbroodFactionDB)) throw new KeyNotFoundException(nameof(ThrumbroodFactionDB));
        var settings = thrumbroodFactionDB.Settings;
        ThrumbroodGrowth.Grow(creature, settings.StageThresholds_kg[9]); // stage 10: heat vents
        Assert.That(creature.HasDataBlob<PointDefenceDB>(), Is.True, "the vents give it point defence");
        Assert.That(PointDefenceProcessor.SetMode(creature, PointDefenceMode.PointDefence), Is.True);
        var dart = kit.Missile("dart", 20, (kit.Srb(), 1), (kit.Explosive(), 1));
        var missile = kit.MissileInFlight(dart, creature, new Vector3(20_000, 0, 0));

        new MissileGuidanceProcessor().ProcessEntity(missile, 5);

        Assert.That(missile.IsValid, Is.False, "shot down");
        if (!creature.TryGetDataBlob<PointDefenceDB>(out var pointDefenceDB)) throw new KeyNotFoundException(nameof(PointDefenceDB));
        Assert.That(pointDefenceDB.Engagements.Single().Kills, Is.EqualTo(1));
    }

    [Test]
    public void TheCrown_DrawsPowerWhileEngaged()
    {
        var s = Fight();
        var creature = s.Creature(12);
        var target = Freighter(s, creature, 50_000);
        if (!creature.TryGetDataBlob<EnergyGenAbilityDB>(out var gen)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
        double draw = Part(creature, "resonance-crown")!.Design.GetAttribute<PowerConsumerAtb>().Draw_kW;
        Assert.That(draw, Is.GreaterThan(0));
        Assert.That(gen.AuxDemand, Is.Zero, "idle");

        ThrumbroodWeapons.Engage(creature, target);
        Assert.That(gen.AuxDemand, Is.EqualTo(draw).Within(1e-9));

        ThrumbroodWeapons.Cease(creature);
        Assert.That(gen.AuxDemand, Is.Zero);
    }

    [Test]
    public void AGrowthStep_ReAddsTheWeapons_WithTheirNewMagazine()
    {
        var s = Fight();
        var creature = s.Creature(8);
        var target = Freighter(s, creature, 50_000);
        ThrumbroodWeapons.Engage(creature, target);
        var spinePart = Part(creature, "spine-launcher")!;
        var gun = spinePart.Design.GetAttribute<KineticWeaponAtb>();
        int magazine = gun.MagazineRounds;

        Organ(creature, "spine-launcher").Mass_kg *= 3; // the spines grew
        ThrumbroodBody.Step(creature, Db(creature), s.Settings);

        Assert.That(gun.MagazineRounds, Is.EqualTo((int)(Organ(creature, "spine-launcher").Mass_kg * s.Settings.SpineMagazine_perKg)));
        Assert.That(gun.MagazineRounds, Is.GreaterThan(magazine));
        if (!creature.TryGetDataBlob<GenericFiringWeaponsDB>(out var firing)) throw new KeyNotFoundException(nameof(GenericFiringWeaponsDB));
        Assert.That(firing.WpnIDs.Count(id => id == spinePart.UniqueID), Is.EqualTo(1), "re-added once");
        Assert.That(spinePart.GetAbilityState<WeaponState>().ParentState, Is.InstanceOf<FireControlAbilityState>(), "still on the fire control");
    }

    [Test]
    public void TheSensorPits_LockWithTheirTorch()
    {
        var s = Fight(new ThrumbroodSettings { FireControlRange_mPerKg = 1 }); // the least lock range, 1000 km
        var creature = s.Creature(8);
        var near = Freighter(s, creature, 50_000);
        var fc = Part(creature, "sensor-pits")!.GetAbilityState<FireControlAbilityState>();

        ThrumbroodWeapons.Engage(creature, near);
        var track = FireControlTracking.Update(creature, fc, creature.StarSysDateTime);
        Assert.That(FireControlTracking.RequireActiveLock, Is.True);
        Assert.That(track.ActiveLock, Is.True, "its own torch has the echo");
        Assert.That(track.Locked, Is.True);

        var far = Freighter(s, creature, 20_000_000); // far past the lock range
        ThrumbroodWeapons.Engage(creature, far);
        s.Game.TimePulse.TimeStep(s.Game.TimePulse.GameGlobalDateTime + TimeSpan.FromSeconds(30));
        Assert.That(fc.Track.Locked, Is.False);
        Assert.That(Spine(creature).RoundsFired, Is.Zero, "no lock, no shot");
    }
}
