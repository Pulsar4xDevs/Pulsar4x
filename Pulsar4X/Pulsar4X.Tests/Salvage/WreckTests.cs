using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Components;
using Pulsar4X.Colonies;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Sensors;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Orbits;
using Pulsar4X.Salvage;
using Pulsar4X.Sensors;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests.Salvage;

/// <summary>
/// When a ship becomes a wreck (spec item 1), what the wreck keeps (item 2), its crew and lifeboats (item 3), its heat and who sees
/// it (item 4), and fire on wrecks (item 2). docs/plans/wrecks-salvage-spec.md.
/// </summary>
[TestFixture]
[NonParallelizable]
public class WreckTests : SalvageTestBase
{
    // ---------------- triggers ----------------

    [Test]
    public void LosingTheLastBridge_WrecksACrewedShip_AndItsCrewStayAboardWhileLifeSupportWorks()
    {
        var ship = NewShip(_faction, "Bridgeless");
        int crew = ShipCrew.CrewAboard(ship);
        Assert.That(crew, Is.GreaterThan(0));

        var wreck = WreckByBridge(ship);

        Assert.That(ship.IsValid, Is.False, "the ship entity is gone; the wreck is a new entity");
        var db = wreck.GetDataBlob<WreckDB>();
        Assert.That(db.CrewAboard, Is.EqualTo(crew), "the power still runs, so the survivors stay aboard");
        Assert.That(db.CrewFactionId, Is.EqualTo(_faction.Id));
        Assert.That(db.Active, Is.True);
        Assert.That(Lifeboats(), Is.Empty);
        Assert.That(db.Heat, Is.EqualTo(WreckRules.FreshHeat + WreckRules.ActiveHeat).Within(1e-9));
    }

    [Test]
    public void LosingAllPowerSupply_WrecksTheShip_AndItsCrewTakeToTheLifeboats()
    {
        var ship = NewShip(_faction, "Dark");
        int crew = ShipCrew.CrewAboard(ship);
        var power = Power(ship);
        Assert.That(power.Length, Is.EqualTo(3), "a battery and two solar panels");

        // One panel gone: it fights on.
        Assert.That(Destroy(ship, power[0]).ShipDestroyed, Is.False);
        Assert.That(WrecksIn(), Is.Empty);

        var applied = Destroy(ship, power[1], power[2]);

        Assert.That(applied.ShipDestroyed, Is.True);
        var db = WrecksIn().Single().GetDataBlob<WreckDB>();
        Assert.That(db.CrewAboard, Is.EqualTo(0), "no power, no life support: nobody stays");
        Assert.That(db.Active, Is.False);
        Assert.That(db.Heat, Is.EqualTo(WreckRules.FreshHeat).Within(1e-9));
        var boat = Lifeboats().Single();
        Assert.That(boat.FactionOwnerID, Is.EqualTo(Game.NeutralFactionId));
        Assert.That(boat.GetDataBlob<LifeboatDB>().Crew, Is.EqualTo(crew));
        Assert.That(boat.GetDataBlob<LifeboatDB>().FactionId, Is.EqualTo(_faction.Id));
        Assert.That(boat.HasDataBlob<SensorProfileDB>() && boat.HasDataBlob<OrbitDB>(), Is.True, "a body on the dead ship's orbit that sensors can find");
        Assert.That(boat.GetDataBlob<PositionDB>().Parent, Is.SameAs(_earth));
    }

    [Test]
    public void LosingAllTheCrew_WrecksTheShip_WithNoOneAboardAndNoLifeboats()
    {
        var ship = NewShip(_faction, "Ghost");
        Assert.That(ShipCrew.CrewAboard(ship), Is.GreaterThan(0));

        var applied = Destroy(ship, Quarters(ship));

        Assert.That(applied.ShipDestroyed, Is.True, "the crew died with their quarters");
        var db = WrecksIn().Single().GetDataBlob<WreckDB>();
        Assert.That(db.CrewAboard, Is.EqualTo(0));
        Assert.That(Lifeboats(), Is.Empty);
        Assert.That(db.Parts.Count(p => p.Health > 0), Is.GreaterThan(5), "the rest of the ship is left in the wreck");
    }

    [Test]
    public void AShipThatKeepsABridge_SomePower_AndSomeCrew_FightsOn()
    {
        var ship = NewShip(_faction, "Survivor");
        var surveyor = Parts(ship, d => d.HasAttribute<Pulsar4X.GeoSurveys.GeoSurveyAtb>()).Single();
        var applied = Destroy(ship, Power(ship)[0], Power(ship)[1], surveyor);
        Damage(ship, Bridges(ship)[0], 0.2f);

        Assert.That(applied.ShipDestroyed, Is.False);
        Assert.That(ship.IsValid, Is.True);
        Assert.That(WrecksIn(), Is.Empty);
        Assert.That(ShipCrew.CrewAboard(ship), Is.GreaterThan(0));
    }

    [Test]
    public void AnAutomatedShip_WrecksWhenAllItsPowerIsLost()
    {
        var drone = NewShip(_faction, "Drone", design: DroneDesign());
        Assert.That(ShipCrew.Automated(drone), Is.True);
        Assert.That(Bridges(drone), Is.Empty);
        var sensor = Parts(drone, d => d.HasAttribute<SensorReceiverAtb>()).First();
        Assert.That(Destroy(drone, sensor).ShipDestroyed, Is.False, "an automated ship has no bridge or crew to lose");

        var applied = Destroy(drone, Power(drone));

        Assert.That(applied.ShipDestroyed, Is.True);
        Assert.That(WrecksIn().Single().GetDataBlob<WreckDB>().CrewAboard, Is.EqualTo(0));
        Assert.That(Lifeboats(), Is.Empty, "no crew, no lifeboats");
    }

    [Test]
    public void AShipThatLosesItsLastPart_LeavesAWreckOfHullAndScrap()
    {
        var drone = NewShip(_faction, "Drone", design: DroneDesign());
        var all = drone.GetDataBlob<ComponentInstancesDB>().AllComponents.Values.ToArray();

        var applied = Destroy(drone, all);

        Assert.That(applied.ShipDestroyed, Is.True);
        var db = WrecksIn().Single().GetDataBlob<WreckDB>();
        Assert.That(db.Parts.Count, Is.EqualTo(all.Length));
        Assert.That(db.Parts.All(p => p.Health == 0), Is.True);
        Assert.That(db.HullMassKg, Is.GreaterThan(0));
    }

    [Test]
    public void ScrappingOrRemovingAShip_LeavesNoWreck()
    {
        var hq = _sol.GetAllEntitiesWithDataBlob<ColonyInfoDB>().First(c => c.FactionOwnerID == _faction.Id);
        var scrapped = NewShip(_faction, "Scrapped");
        ShipCrew.Scrap(scrapped, hq);
        var removed = NewShip(_faction, "Recycled");
        ShipFactory.DestroyShip(removed); // what the recycle job does when it finishes

        Assert.That(scrapped.IsValid || removed.IsValid, Is.False);
        Assert.That(WrecksIn(), Is.Empty);
        Assert.That(Lifeboats(), Is.Empty);
    }

    // ---------------- the wreck record ----------------

    [Test]
    public void AWreck_IsNeutral_Lightweight_AndKeepsItsPartsCargoFuelHullHeatAndOrigin()
    {
        var ship = NewShip(_faction, "Freighter");
        var cargo = ship.GetDataBlob<CargoStorageDB>();
        var ore = _info.Data.CargoGoods.GetAll().Values.Where(c => c.CargoTypeID == General && c.MassPerUnit > 0).OrderBy(c => c.ID).First();
        long oreUnits = cargo.AddCargoByUnit(ore, 50);
        var tank = Parts(ship, d => d.TryGetAttribute<CargoStorageAtb>(out var a) && a.StoreTypeID != General).First();
        string fuelStore = tank.Design.GetAttribute<CargoStorageAtb>().StoreTypeID;
        var fuel = _info.Data.CargoGoods.GetAll().Values.Where(c => c.CargoTypeID == fuelStore && c.MassPerUnit > 0).OrderBy(c => c.ID).First();
        long fuelUnits = cargo.GetUnitsStored(fuel, false) + cargo.AddCargoByUnit(fuel, 100);
        Assert.That(oreUnits, Is.GreaterThan(0));
        Assert.That(fuelUnits, Is.GreaterThan(0));
        var surveyor = Parts(ship, d => d.HasAttribute<Pulsar4X.GeoSurveys.GeoSurveyAtb>()).Single();
        Damage(ship, surveyor, 0.4f);
        // Half the armour plates shot through.
        var plates = ShipSceneBuilder.Build(ship).Slices.SelectMany(s => s.Blocks).Where(b => b.Contents == BlockContents.Armor)
            .Select(b => b.SlotId).Distinct().OrderBy(s => s).ToList();
        Assert.That(plates, Is.Not.Empty);
        foreach (var plate in plates.Where((_, i) => i % 2 == 0))
            ShipArmor.SetArmorPlateHealth(ship, plate, 0f);
        int parts = ship.GetDataBlob<ComponentInstancesDB>().AllComponents.Count;

        var wreck = WreckByBridge(ship);

        Assert.That(wreck.FactionOwnerID, Is.EqualTo(Game.NeutralFactionId));
        Assert.That(wreck.HasDataBlob<ShipInfoDB>(), Is.False);
        Assert.That(wreck.HasDataBlob<ComponentInstancesDB>(), Is.False);
        Assert.That(wreck.HasDataBlob<ShipDamageStateDB>(), Is.False, "no damage-engine state is kept");
        var db = wreck.GetDataBlob<WreckDB>();
        Assert.That(db.Design, Is.SameAs(_design));
        Assert.That(db.FormerOwnerId, Is.EqualTo(_faction.Id));
        Assert.That(db.FormerShipName, Is.EqualTo("Freighter"));
        Assert.That(db.Parts.Count, Is.EqualTo(parts), "every slot: the bridge at 0, the rest at their health");
        Assert.That(db.Parts.Single(p => p.SlotId == surveyor.SlotId).Health, Is.EqualTo(0.4f));
        Assert.That(db.Parts.Single(p => ShipCrew.IsBridge(p.Design)).Health, Is.EqualTo(0f));
        Assert.That(db.HullIntegrity, Is.GreaterThan(0.2).And.LessThan(0.8), "about half the plates are gone");
        Assert.That(db.PlateHealth, Is.Not.Empty);
        Assert.That(db.Heat, Is.GreaterThan(0));
        var store = wreck.GetDataBlob<CargoStorageDB>();
        Assert.That(store.GetUnitsStored(ore, false), Is.EqualTo(oreUnits));
        Assert.That(store.GetUnitsStored(fuel, false), Is.EqualTo(fuelUnits));
        Assert.That(_sol.GetAllEntitiesWithDataBlob<CargoCrateDB>(), Is.Empty, "the cargo went into the wreck, not into crates");
        Assert.That(wreck.GetDataBlob<OrbitDB>().Parent, Is.SameAs(_earth));
        Assert.That(wreck.GetDataBlob<MassVolumeDB>().MassDry, Is.EqualTo(Wrecks.MassKg(wreck)).Within(1));
        Assert.That(wreck.GetDataBlob<SensorProfileDB>().Reflectivity, Is.EqualTo(WreckRules.WreckAlbedo));

        // It keeps orbiting with the system.
        Run(TimeSpan.FromHours(6), TimeSpan.FromHours(1));
        var p = wreck.GetDataBlob<PositionDB>().AbsolutePosition;
        Assert.That(double.IsFinite(p.X + p.Y + p.Z), Is.True);
    }

    [Test]
    public void AWreck_SurvivesSaveAndLoad_WithItsDesignAndParts()
    {
        var ship = NewShip(_faction, "Saved");
        Damage(ship, Power(ship)[0], 0.3f);
        var wreck = WreckByBridge(ship);
        var db = wreck.GetDataBlob<WreckDB>();
        string path = Path.Combine(Path.GetTempPath(), "wreck-" + Guid.NewGuid().ToString("N") + ".sav");
        try
        {
            Game.SaveToFile(_game, path);
            var loaded = Game.LoadFromFile(path);
            var back = loaded.Systems.Single(s => s.ID == "system-sol").GetAllEntitiesWithDataBlob<WreckDB>().Single().GetDataBlob<WreckDB>();
            Assert.That(back.Design.UniqueID, Is.EqualTo(db.Design.UniqueID));
            Assert.That(back.Parts.Select(p => (p.SlotId, p.Design.UniqueID, p.Health)), Is.EqualTo(db.Parts.Select(p => (p.SlotId, p.Design.UniqueID, p.Health))));
            Assert.That(back.CrewAboard, Is.EqualTo(db.CrewAboard));
            Assert.That(back.HullMassKg, Is.EqualTo(db.HullMassKg).Within(1e-6));
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    // ---------------- targeting (spec item 2) ----------------

    ComponentInstance FireControl(Entity ship, Entity owner)
    {
        var design = DesignFrom(owner, "beam-fire-control", "Test FC " + ship.Id);
        var fc = new ComponentInstance(design);
        ship.AddComponent(fc);
        return fc;
    }

    [Test]
    public void FireControlsAimingAtAShip_DropItWhenItIsWrecked_AndAWreckCanStillBeTargetedByHand()
    {
        var rival = Rival();
        var target = NewShip(_faction, "Target");
        var gunboat = NewShip(rival, "Gunboat", 2_000);
        var fc = FireControl(gunboat, rival);
        Assert.That(SetTargetFireControlOrder.CreateCommand(_game, gunboat.StarSysDateTime, rival.Id, gunboat.Id, fc.UniqueID, target.Id), Is.True);
        Assert.That(fc.GetAbilityState<FireControlAbilityState>().Target?.Id, Is.EqualTo(target.Id));

        var wreck = WreckByBridge(target);

        Assert.That(fc.GetAbilityState<FireControlAbilityState>().Target, Is.Null, "the automatic target is dropped");
        Assert.That(MissileTargeting.IsHostileShip(_game, rival.Id, wreck), Is.False, "automatic targeting never picks a wreck");

        // A player (or the AI) may still force fire on it.
        Assert.That(SetTargetFireControlOrder.CreateCommand(_game, gunboat.StarSysDateTime, rival.Id, gunboat.Id, fc.UniqueID, wreck.Id), Is.True);
        Assert.That(fc.GetAbilityState<FireControlAbilityState>().Target?.Id, Is.EqualTo(wreck.Id));
    }

    [Test]
    public void HitsOnAWreck_CutAwayItsHullAndParts_AndEnoughOfThemDestroyIt()
    {
        var wreck = WreckByBridge(NewShip(_faction, "Hulk"));
        var db = wreck.GetDataBlob<WreckDB>();
        double hull = db.HullMassKg, mass = Wrecks.MassKg(wreck);
        double liveHealth = db.Parts.Sum(p => p.Health);
        var impact = new ImpactGeometry(null, new Vec3d(0, 0, 0), new Vec3d(1, 0, 0));

        DamageApplication? applied = null;
        var queue = _game.Damage.BeginQueue();
        queue.Add(wreck, new DamageEvent[] { new BeamHit(impact, mass * 0.1 * WreckRules.ShotJoulesPerKg, 1, 1064, 0.1) }, null, null, a => applied = a);
        queue.ResolveAll();

        Assert.That(applied, Is.Not.Null);
        Assert.That(applied!.ShipDestroyed, Is.False);
        Assert.That(db.HullMassKg, Is.LessThan(hull));
        Assert.That(db.Parts.Sum(p => p.Health), Is.LessThan(liveHealth));
        Assert.That(Wrecks.MassKg(wreck), Is.LessThan(mass));

        // Enough fire breaks it up; its crew die with it.
        queue = _game.Damage.BeginQueue();
        queue.Add(wreck, new DamageEvent[] { new BeamHit(impact, mass * 2 * WreckRules.ShotJoulesPerKg, 1, 1064, 0.1) }, null, null, a => applied = a);
        queue.ResolveAll();
        Assert.That(applied!.ShipDestroyed, Is.True);
        Assert.That(wreck.IsValid, Is.False);
        Assert.That(WrecksIn(), Is.Empty);
    }

    // ---------------- crew: rescue and prisoners (spec item 3) ----------------

    Entity ShuttleShip(Entity owner, string name, double x = 100)
    {
        var ship = NewShip(owner, name, x);
        ship.AddComponent(new ComponentInstance(_shuttlebay));
        return ship;
    }

    [Test]
    public void LifeboatsPickedUpByTheirOwnFaction_AreRescued_AndByAnotherFaction_AreTakenPrisoner()
    {
        var rival = Rival();
        var a = NewShip(_faction, "A");
        int crewA = ShipCrew.CrewAboard(a);
        Destroy(a, Power(a));
        var b = NewShip(_faction, "B", 500);
        int crewB = ShipCrew.CrewAboard(b);
        Destroy(b, Power(b));
        var boats = Lifeboats().OrderBy(x => x.Id).ToList();
        Assert.That(boats.Count, Is.EqualTo(2));

        var rescuer = ShuttleShip(_faction, "Rescuer");
        var rescuerDb = rescuer.GetDataBlob<ShipCrewDB>();
        rescuerDb.Aboard -= 3; // three free bunks
        Assert.That(SalvageOrder.Give(_game, _faction.Id, rescuer, SalvageOrder.Kinds.Rescue, boats[0].Id), Is.Null);
        Assert.That(boats[0].IsValid, Is.False);
        Assert.That(ShipCrew.CrewAboard(rescuer), Is.EqualTo(ShipCrew.SplitOf(rescuer).Capacity), "the rescued fill the free bunks");
        var own = _faction.GetDataBlob<SalvageFactionDB>();
        Assert.That(own.RescuedCrew, Is.EqualTo(crewA - 3), "the rest are held aboard as passengers");

        var captor = ShuttleShip(rival, "Captor");
        Assert.That(SalvageOrder.Give(_game, rival.Id, captor, SalvageOrder.Kinds.Rescue, boats[1].Id), Is.Null);
        Assert.That(rival.GetDataBlob<SalvageFactionDB>().Prisoners[_faction.Id], Is.EqualTo(crewB));
    }

    [Test]
    public void PickingUpLifeboats_NeedsAShuttlebayInRange()
    {
        var a = NewShip(_faction, "A");
        Destroy(a, Power(a));
        var boat = Lifeboats().Single();
        var noBay = NewShip(_faction, "NoBay", 100);
        Assert.That(SalvageOrder.Give(_game, _faction.Id, noBay, SalvageOrder.Kinds.Rescue, boat.Id), Is.EqualTo(SalvageOps.NoShuttlebay));
        Assert.That(boat.IsValid, Is.True);
    }

    [Test]
    public void CrewStillAboardAWreck_AreRescuedOrTakenPrisonerByItsSalvor()
    {
        var rival = Rival();
        var wreck = WreckByBridge(NewShip(_faction, "Crewed"));
        int crew = wreck.GetDataBlob<WreckDB>().CrewAboard;
        Assert.That(crew, Is.GreaterThan(0));
        var salvor = NewShip(rival, "Raider", 100);
        salvor.AddComponent(new ComponentInstance(DesignFrom(rival, "salvage-module", "Rival Salvage")));
        AddHold(salvor, 5_000);

        Assert.That(SalvageOps.StartSalvage(salvor, wreck), Is.Null);
        SalvageOps.Work(salvor, 1);

        Assert.That(wreck.GetDataBlob<WreckDB>().CrewAboard, Is.EqualTo(0));
        Assert.That(rival.GetDataBlob<SalvageFactionDB>().Prisoners[_faction.Id], Is.EqualTo(crew));
    }

    // ---------------- heat and visibility (spec item 4) ----------------

    [Test]
    public void AWrecksHeat_CoolsOverTime_DownToZero()
    {
        Assert.That(Wrecks.Cooled(0.8, false, WreckRules.ColdHalfLifeDays), Is.EqualTo(0.4).Within(1e-9));
        Assert.That(Wrecks.Cooled(0.8, true, WreckRules.ActiveHalfLifeDays), Is.EqualTo(0.4).Within(1e-9), "a powered wreck cools slower");
        Assert.That(Wrecks.Cooled(0.8, false, 60), Is.EqualTo(0));

        var ship = NewShip(_faction, "Cooling");
        Destroy(ship, Power(ship));
        var wreck = WrecksIn().Single();
        var db = wreck.GetDataBlob<WreckDB>();
        var profile = wreck.GetDataBlob<SensorProfileDB>();
        double heat = db.Heat;
        Assert.That(profile.EmittedEMSpectra.Sum(e => e.Magnitude), Is.GreaterThan(0), "a fresh wreck glows in the infrared");

        Run(TimeSpan.FromDays(3), TimeSpan.FromDays(1));
        Assert.That(db.Heat, Is.LessThan(heat).And.GreaterThan(0));
        Run(TimeSpan.FromDays(30), TimeSpan.FromDays(1));
        Assert.That(db.Heat, Is.EqualTo(0), "cold");
        Assert.That(profile.EmittedEMSpectra, Is.Empty);
    }

    [Test]
    public void TheFormerOwnerAndFactionsThatSawTheShip_SeeTheWreck_OthersMustFindItBySensors()
    {
        var watcher = Rival("Watcher");
        var stranger = Rival("Stranger");
        var ship = NewShip(_faction, "Watched");
        _sol.GetSensorContacts(watcher.Id).AddContact(new SensorContact(watcher, ship, ship.StarSysDateTime));

        var wreck = WreckByBridge(ship);

        bool Sees(Entity faction) => _sol.GetFilteredEntities(EntityFilter.Neutral, faction.Id).Any(e => e.Id == wreck.Id);
        Assert.That(Sees(_faction), Is.True, "the former owner");
        Assert.That(Sees(watcher), Is.True, "a faction that had the ship as a contact");
        Assert.That(Sees(stranger), Is.False, "nobody else is told");
        Assert.That(_sol.GetSensorContacts(stranger.Id).SensorContactExists(wreck.Id), Is.False);

        // A stranger's ship nearby finds it by its sensors.
        NewShip(stranger, "Scout", 3_000);
        for (int i = 0; i < 24 && !_sol.GetSensorContacts(stranger.Id).SensorContactExists(wreck.Id); i++)
            Run(TimeSpan.FromHours(1), TimeSpan.FromHours(1));
        Assert.That(_sol.GetSensorContacts(stranger.Id).SensorContactExists(wreck.Id), Is.True);
    }
}
