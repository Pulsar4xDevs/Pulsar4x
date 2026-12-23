using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Orbital;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Storage;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests.Weapons;

/// <summary>Railguns and autocannons: the ballistics maths, the basemod templates, a gun's own state and the salvo landing through game.Damage.</summary>
[TestFixture]
[NonParallelizable]
public class KineticWeaponTests
{
    // ---- ballistics, no game ----

    [Test]
    public void SlugStats_EnergyChargeAndMass()
    {
        Assert.That(KineticBallistics.SlugEnergyJ(0.2, 5000), Is.EqualTo(2.5e6).Within(1e-6));
        Assert.That(KineticBallistics.ChargeEnergyJ(0.2, 5000, 0.4), Is.EqualTo(6.25e6).Within(1e-6), "railgun: muzzle energy over efficiency");
        Assert.That(KineticBallistics.ChargeEnergyJ(0.2, 5000, 0), Is.EqualTo(0), "a chemical gun draws no power");

        // 20 mm, 3 calibres long, tungsten: 19300 * pi * 0.01^2 * 0.06
        Assert.That(KineticBallistics.SlugMassKg(0.02, 3, 19300), Is.EqualTo(19300 * Math.PI * 1e-4 * 0.06).Within(1e-12));
    }

    [Test]
    public void Recoil_IsRoundsTimesMomentum_AndDeltaVOverShipMass()
    {
        double impulse = KineticBallistics.RecoilImpulseNs(5, 0.5, 1000);
        Assert.That(impulse, Is.EqualTo(2500));
        Assert.That(KineticBallistics.RecoilDeltaVMs(impulse, 1e6), Is.EqualTo(0.0025).Within(1e-15));
        Assert.That(KineticBallistics.RecoilDeltaVMs(impulse, 0), Is.EqualTo(0));
        Assert.That(KineticBallistics.RecoilImpulseNs(-1, 0.5, 1000), Is.EqualTo(0));
    }

    [Test]
    public void Intercept_StationaryTarget_FliesStraightAtIt()
    {
        Assert.That(KineticBallistics.TryIntercept(new Vector3(10000, 0, 0), Vector3.Zero, 1000, out var dir, out double tof), Is.True);
        Assert.That(tof, Is.EqualTo(10).Within(1e-9));
        Assert.That(dir.X, Is.EqualTo(1).Within(1e-12));
        Assert.That(dir.Y, Is.EqualTo(0).Within(1e-12));
    }

    [Test]
    public void Intercept_CrossingTarget_LeadsIt_AndMeetsItExactly()
    {
        var r = new Vector3(10000, 0, 0);
        var u = new Vector3(0, 300, 0);
        Assert.That(KineticBallistics.TryIntercept(r, u, 1000, out var dir, out double tof), Is.True);
        Assert.That(dir.Length(), Is.EqualTo(1).Within(1e-12));
        Assert.That(dir.Y, Is.GreaterThan(0), "aims ahead of the target");
        var miss = r + u * tof - dir * 1000 * tof;
        Assert.That(miss.Length(), Is.LessThan(1e-6));
    }

    [Test]
    public void Intercept_TargetRunningFasterThanTheSlug_IsOutOfReach()
    {
        Assert.That(KineticBallistics.TryIntercept(new Vector3(10000, 0, 0), new Vector3(2000, 0, 0), 1000, out _, out _), Is.False);
        Assert.That(KineticBallistics.TryIntercept(Vector3.Zero, Vector3.Zero, 1000, out _, out _), Is.False);
    }

    [Test]
    public void ImpactVelocity_IsMuzzlePlusShooterMinusTarget()
    {
        var v = KineticBallistics.ImpactVelocity(new Vector3(100, 0, 0), new Vector3(1, 0, 0), 1000, new Vector3(-50, 20, 0));
        Assert.That(v.X, Is.EqualTo(1150).Within(1e-9));
        Assert.That(v.Y, Is.EqualTo(-20).Within(1e-9));
    }

    [Test]
    public void Spread_GrowsWithRange_AndHitChanceFalls()
    {
        double near = KineticBallistics.SpreadSigmaM(1e-4, 5000, 10);
        double far = KineticBallistics.SpreadSigmaM(1e-4, 5000, 100);
        Assert.That(near, Is.EqualTo(5).Within(1e-12), "0.1 mrad over 50 km");
        Assert.That(far, Is.EqualTo(50).Within(1e-12));
        Assert.That(KineticBallistics.HitChance(near, 20), Is.GreaterThan(KineticBallistics.HitChance(far, 20)));
        Assert.That(KineticBallistics.HitChance(far, 20), Is.EqualTo(1 - Math.Exp(-400.0 / 5000)).Within(1e-12));
        Assert.That(KineticBallistics.HitChance(0, 20), Is.EqualTo(1));
        Assert.That(KineticBallistics.HitChance(5, 0), Is.EqualTo(0));

        double drifting = KineticBallistics.SpreadSigmaM(0, 5000, 10, 2);
        Assert.That(drifting, Is.EqualTo(100).Within(1e-9), "½ a t² for a target burning unseen");
    }

    [Test]
    public void RolledRounds_AreDeterministic_AndHitAtTheExpectedRate()
    {
        var a = KineticBallistics.RollRounds(new Pcg32Random(42), 50, 10);
        var b = KineticBallistics.RollRounds(new Pcg32Random(42), 50, 10);
        Assert.That(a, Is.EqualTo(b));
        Assert.That(KineticBallistics.RollRounds(new Pcg32Random(43), 50, 10), Is.Not.EqualTo(a));

        var many = KineticBallistics.RollRounds(new Pcg32Random(7), 20000, 10);
        double rate = many.Count(o => KineticBallistics.Hits(o, 10)) / 20000.0;
        Assert.That(rate, Is.EqualTo(KineticBallistics.HitChance(10, 10)).Within(0.015));
    }

    [Test]
    public void DamageEvents_CarryMassMaterialRadiusVelocityAndDirection()
    {
        var salvo = new KineticSalvoDB
        {
            FiredBy = 77,
            Rounds = 3,
            SlugMassKg = 0.4,
            ProjectileRadiusM = 0.015,
            MaterialId = "tungsten",
            ImpactVelocity = new Vector3(-3000, 0, 0), // travelling towards -X
        };
        var facing = new ShipFacing(new Vector3(1, 0, 0), ShipFacing.FacingSource.Default); // nose +X: a hit on the nose
        var hits = KineticSalvoProcessor.ToDamageEvents(salvo, facing, new List<(double, double)> { (0, 0), (2, 1) });

        Assert.That(hits, Has.Count.EqualTo(2));
        foreach (var e in hits)
        {
            var k = (KineticHit)e;
            Assert.That(k.MassKg, Is.EqualTo(0.4));
            Assert.That(k.ProjectileMaterialKey, Is.EqualTo("tungsten"));
            Assert.That(k.ProjectileRadiusM, Is.EqualTo(0.015));
            Assert.That(k.SourceId, Is.EqualTo("77"));
            Assert.That(k.RelativeVelocityMs, Is.EqualTo(new Vec3d(-3000, 0, 0)));
            Assert.That(k.Impact.Direction, Is.EqualTo(new Vec3d(-1, 0, 0)));
            Assert.That(k.IncomingEnergyJ, Is.EqualTo(0.5 * 0.4 * 9e6).Within(1e-6));
            Assert.That(k.RequiredCap, Is.EqualTo(DamageCaps.Kinetic));
        }
        var first = ((KineticHit)hits[0]).Impact.EntryM;
        var second = ((KineticHit)hits[1]).Impact.EntryM;
        Assert.That(first.X, Is.EqualTo(ShipFacing.DefaultStandoffM).Within(1e-9), "entry up the incoming line, in front of the nose");
        Assert.That(Math.Abs(second.Y - first.Y), Is.EqualTo(2).Within(1e-9), "the in-plane miss moves the entry sideways");
    }

    // ---- in a game ----

    Game _game = null!;
    Entity _faction = null!;
    Entity _planet = null!;
    ShipDesign _hull = null!;
    ComponentDesign _railgun = null!;
    ComponentDesign _autocannon = null!;

    [OneTimeSetUp]
    public void QuickstartGame()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345));
        Assert.That(created, Is.Not.Null);
        (_game, _faction) = (created!.Value.game, created.Value.faction);
        _game.Settings.EnforceSingleThread = true;
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        _hull = info.ShipDesigns.Values.Where(d => d.Components.Count >= 2).OrderByDescending(d => d.Components.Sum(c => c.count)).First();
        _planet = (_game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .First(c => c.FactionOwnerID == _faction.Id).TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity;
        _railgun = Design("railgun");
        _autocannon = Design("autocannon");
    }

    ComponentDesign Design(string templateId)
    {
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionInfoDB.Data;
        data.Unlock(templateId);
        if (!_faction.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
        var designer = new ComponentDesigner(data.ComponentTemplates[templateId], data, factionTechDB);
        ComponentDesigner.StartResearched = true;
        try { return designer.CreateDesign(_faction); }
        finally { ComponentDesigner.StartResearched = false; }
    }

    Entity Ship(double angleRad) => ShipFactory.CreateShip(_hull, _faction, _planet, angleRad, "Kinetic Test");

    static (ComponentInstance Instance, KineticWeaponState Gun) Mount(Entity ship, ComponentDesign design)
    {
        var instance = new ComponentInstance(design);
        ship.AddComponent(instance);
        return (instance, instance.GetAbilityState<KineticWeaponState>());
    }

    [Test]
    public void BasemodTemplates_LoadWithoutMissingReferences()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        Assert.That(store.ComponentTemplates.ContainsKey("railgun"), Is.True);
        Assert.That(store.ComponentTemplates.ContainsKey("autocannon"), Is.True);
        var errors = ModDataReferences.FindMissing(store).Select(e => e.ToString()).ToList();
        Assert.That(errors, Has.None.Contains("railgun").And.None.Contains("autocannon"));
    }

    [Test]
    public void Railgun_DefaultDesign_IsOneFastTungstenSlugOnStoredPower()
    {
        var gun = _railgun.GetAttribute<KineticWeaponAtb>();
        double mass = 19300 * Math.PI * Math.Pow(0.0075, 2) * 0.015 * 3;
        Assert.That(gun.Kind, Is.EqualTo("Railgun"));
        Assert.That(gun.MaterialId, Is.EqualTo("tungsten"));
        Assert.That(gun.SlugMassKg, Is.EqualTo(mass).Within(1e-9));
        Assert.That(gun.CaliberM, Is.EqualTo(0.015).Within(1e-12));
        Assert.That(gun.ProjectileRadiusM, Is.EqualTo(0.0075).Within(1e-12));
        Assert.That(gun.MuzzleVelocityMs, Is.EqualTo(5000));
        Assert.That(gun.BurstRounds, Is.EqualTo(1));
        Assert.That(gun.MagazineRounds, Is.EqualTo(50));
        Assert.That(gun.DispersionRad, Is.EqualTo(1e-4).Within(1e-15));
        Assert.That(gun.EnergyPerShotJ, Is.EqualTo(0.5 * mass * 25e6 / 0.4).Within(1e-3));
        Assert.That(gun.MaxRangeM, Is.EqualTo(300000));
        Assert.That(_railgun.HasAttribute<GenericWeaponAtb>(), Is.True, "fire control needs it");
        Assert.That(ShipDesignLayout.CategoryOf(_railgun), Is.EqualTo(CoreCategory.Weapons));
        Assert.That(_railgun.MassPerUnit, Is.GreaterThan(200));
    }

    [Test]
    public void Autocannon_DefaultDesign_IsABurstOfSteelOnNoPower()
    {
        var gun = _autocannon.GetAttribute<KineticWeaponAtb>();
        Assert.That(gun.Kind, Is.EqualTo("Autocannon"));
        Assert.That(gun.MaterialId, Is.EqualTo("stainless-steel"));
        Assert.That(gun.SlugMassKg, Is.EqualTo(8000 * Math.PI * Math.Pow(0.015, 2) * 0.03 * 4).Within(1e-9));
        Assert.That(gun.BurstRounds, Is.EqualTo(5));
        Assert.That(gun.CycleTimeS, Is.EqualTo(1));
        Assert.That(gun.MagazineRounds, Is.EqualTo(200));
        Assert.That(gun.EnergyPerShotJ, Is.EqualTo(0));
        Assert.That(gun.MaxRangeM, Is.EqualTo(22000));
    }

    [Test]
    public void Autocannon_FiresABurst_ThenWaitsItsCycle()
    {
        var shooter = Ship(0);
        var target = Ship(0.0005); // ships sit at twice the planet's radius: about 6 km apart at Earth
        var (_, gun) = Mount(shooter, _autocannon);
        var atb = _autocannon.GetAttribute<KineticWeaponAtb>();
        Assert.That(gun.RoundsLoaded, Is.EqualTo(200), "starts with a full magazine");
        int salvosBefore = shooter.Manager!.GetAllDataBlobsOfType<KineticSalvoDB>().Count;

        var now = shooter.StarSysDateTime;
        Assert.That(atb.TryFire(shooter, target, gun, now), Is.EqualTo(5));
        Assert.That(gun.RoundsLoaded, Is.EqualTo(195));
        Assert.That(gun.RecoilImpulseNs, Is.EqualTo(KineticBallistics.RecoilImpulseNs(5, atb.SlugMassKg, atb.MuzzleVelocityMs)).Within(1e-9));
        Assert.That(atb.TryFire(shooter, target, gun, now), Is.EqualTo(0), "cycle time not passed");
        Assert.That(atb.TryFire(shooter, target, gun, now + TimeSpan.FromSeconds(1)), Is.EqualTo(5));

        var salvos = shooter.Manager.GetAllDataBlobsOfType<KineticSalvoDB>();
        Assert.That(salvos.Count, Is.EqualTo(salvosBefore + 2));
        var salvo = salvos.Last();
        Assert.That(salvo.Rounds, Is.EqualTo(5));
        Assert.That(salvo.TargetEntity, Is.SameAs(target));
        Assert.That(salvo.MaterialId, Is.EqualTo("stainless-steel"));
        Assert.That(salvo.ArrivalTime, Is.GreaterThan(salvo.FiredAt));
        Assert.That(salvo.SpreadSigmaM, Is.GreaterThan(0));
    }

    [Test]
    public void Railgun_WithoutStoredPower_DoesNotFire_ButFiresOnceCharged()
    {
        var shooter = Ship(0);
        var target = Ship(0.0005);
        var (_, gun) = Mount(shooter, _railgun);
        var atb = _railgun.GetAttribute<KineticWeaponAtb>();
        shooter.RemoveDataBlob<Pulsar4X.Energy.EnergyGenAbilityDB>(); // no plant, no batteries
        var now = shooter.StarSysDateTime;

        Assert.That(atb.TryFire(shooter, target, gun, now), Is.EqualTo(0));
        Assert.That(gun.RoundsLoaded, Is.EqualTo(50), "no round spent on a shot it could not power");

        gun.CapacitorJ = atb.EnergyPerShotJ;
        Assert.That(atb.TryFire(shooter, target, gun, now), Is.EqualTo(1));
        Assert.That(gun.CapacitorJ, Is.EqualTo(0).Within(1e-6));
        Assert.That(gun.RoundsLoaded, Is.EqualTo(49));
    }

    [Test]
    public void OutOfRange_DoesNotFire()
    {
        var shooter = Ship(0);
        var target = Ship(Math.PI / 2); // a quarter orbit away, thousands of km
        var (_, gun) = Mount(shooter, _autocannon);
        Assert.That(_autocannon.GetAttribute<KineticWeaponAtb>().TryFire(shooter, target, gun, shooter.StarSysDateTime), Is.EqualTo(0));
        Assert.That(gun.RoundsLoaded, Is.EqualTo(200));
        Assert.That(_autocannon.GetAttribute<KineticWeaponAtb>().ToHitChance(shooter, target), Is.EqualTo(0));
    }

    [Test]
    public void EmptyMagazine_ReloadsFromCargo_AfterTheReloadTime()
    {
        var shooter = Ship(0);
        var target = Ship(0.0005);
        Assume.That(shooter.TryGetDataBlob<CargoStorageDB>(out var cargo) && cargo.TypeStores.ContainsKey("general-storage"),
            "the test hull has a general hold");
        var (_, gun) = Mount(shooter, _autocannon);
        var atb = _autocannon.GetAttribute<KineticWeaponAtb>();
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var steel = factionFactionInfoDB.Data.CargoGoods.GetAny("stainless-steel")!;
        long before = cargo!.GetUnitsStored(steel, false);
        cargo.AddCargoByUnit(steel, 1000);
        long stocked = cargo.GetUnitsStored(steel, false);
        Assume.That(stocked, Is.GreaterThan(before), "the hold took the steel");

        gun.RoundsLoaded = 0;
        var now = shooter.StarSysDateTime;
        Assert.That(atb.TryFire(shooter, target, gun, now), Is.EqualTo(0));
        Assert.That(gun.ReloadDone, Is.EqualTo(now + TimeSpan.FromSeconds(30)));
        Assert.That(atb.TryFire(shooter, target, gun, now + TimeSpan.FromSeconds(29)), Is.EqualTo(0), "still reloading");

        Assert.That(atb.TryFire(shooter, target, gun, now + TimeSpan.FromSeconds(30)), Is.EqualTo(5));
        long units = (long)Math.Ceiling(200 * atb.SlugMassKg / steel.MassPerUnit);
        Assert.That(cargo.GetUnitsStored(steel, false), Is.EqualTo(stocked - units), "a full magazine's worth of steel, in whole units");
        Assert.That(gun.RoundsLoaded, Is.EqualTo(195));
    }

    [Test]
    public void Salvo_LandsAsKineticHits_ThroughGameDamage()
    {
        var shooter = Ship(0);
        var target = Ship(0.0005);
        var (_, gun) = Mount(shooter, _autocannon);
        var atb = _autocannon.GetAttribute<KineticWeaponAtb>();
        if (!target.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        var parts = componentInstancesDB.AllComponents.Values;
        float healthBefore = parts.Sum(c => c.HealthPercent);
        long replaysBefore = _game.Damage.Replays.Version;

        Assert.That(atb.TryFire(shooter, target, gun, shooter.StarSysDateTime), Is.EqualTo(5));
        var salvo = shooter.Manager!.GetAllDataBlobsOfType<KineticSalvoDB>().Last();
        salvo.SpreadSigmaM = 0; // every round on the aim point
        salvo.SlugMassKg = 50;  // heavy enough that the hits must hurt
        var salvoEntity = salvo.OwningEntity;

        KineticSalvoProcessor.UpdateSalvo(salvo, (int)Math.Ceiling((salvo.ArrivalTime - salvo.FiredAt).TotalSeconds) + 1);

        Assert.That(salvoEntity!.IsValid, Is.False, "a landed salvo is removed");
        Assert.That(_game.Damage.Replays.Version, Is.EqualTo(replaysBefore + 1), "the player's own ship is seen, so the hit is recorded");
        var record = _game.Damage.Replays.Snapshot().Last();
        Assert.That(record.Impacts, Has.Count.EqualTo(5));
        Assert.That(record.Impacts.All(i => i.Kind == "Kinetic"), Is.True);
        if (target.IsValid)
        {
            if (!target.TryGetDataBlob<ComponentInstancesDB>(out var targetComponentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
            Assert.That(targetComponentInstancesDB.AllComponents.Values.Sum(c => c.HealthPercent), Is.LessThan(healthBefore));
        }
    }

    [Test]
    public void SaveAndLoad_KeepTheGunsStateAndTheSalvoInFlight_WhichThenLands()
    {
        var shooter = Ship(0);
        var target = Ship(0.0005);
        var (instance, gun) = Mount(shooter, _autocannon);
        var atb = _autocannon.GetAttribute<KineticWeaponAtb>();
        Assert.That(atb.TryFire(shooter, target, gun, shooter.StarSysDateTime), Is.EqualTo(5));
        var salvo = shooter.Manager!.GetAllDataBlobsOfType<KineticSalvoDB>().Last();
        int salvoId = salvo.OwningEntity!.Id;

        var loaded = Game.Load(Game.Save(_game));

        Entity? loadedShooter = null, loadedSalvo = null;
        foreach (var system in loaded.Systems)
        {
            if (system.TryGetEntityById(shooter.Id, out var s))
                loadedShooter = s;
            if (system.TryGetEntityById(salvoId, out var e))
                loadedSalvo = e;
        }
        Assert.That(loadedShooter, Is.Not.Null);
        Assert.That(loadedSalvo, Is.Not.Null);
        if (!loadedShooter!.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        var loadedGun = componentInstancesDB.AllComponents[instance.UniqueID].GetAbilityState<KineticWeaponState>();
        Assert.That(loadedGun.RoundsLoaded, Is.EqualTo(195));
        Assert.That(loadedGun.NextFire, Is.EqualTo(gun.NextFire));
        Assert.That(loadedGun.RecoilImpulseNs, Is.EqualTo(gun.RecoilImpulseNs).Within(1e-9));

        if (!loadedSalvo!.TryGetDataBlob<KineticSalvoDB>(out var loadedDb)) throw new KeyNotFoundException(nameof(KineticSalvoDB));
        Assert.That(loadedDb.Rounds, Is.EqualTo(5));
        Assert.That(loadedDb.MaterialId, Is.EqualTo("stainless-steel"));
        Assert.That(loadedDb.ArrivalTime, Is.EqualTo(salvo.ArrivalTime));
        Assert.That(loadedDb.TargetEntity.Id, Is.EqualTo(target.Id));

        int seconds = (int)Math.Ceiling((loadedDb.ArrivalTime - loadedSalvo.StarSysDateTime).TotalSeconds) + 1;
        new KineticSalvoProcessor().ProcessManager(loadedSalvo.Manager!, seconds);
        Assert.That(loadedSalvo.IsValid, Is.False, "the hotloop pass lands it");
    }
}
