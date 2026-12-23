using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Salvage;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests.Salvage;

/// <summary>
/// Getting things out of wrecks and crates (spec item 5), reverse engineering (item 6) and decay (item 7).
/// docs/plans/wrecks-salvage-spec.md.
/// </summary>
[TestFixture]
[NonParallelizable]
public class SalvageTests : SalvageTestBase
{
    Entity Salvor(Entity owner, string name, double holdM3 = 20_000)
    {
        var ship = NewShip(owner, name, 100);
        ship.AddComponent(new ComponentInstance(DesignFrom(owner, "salvage-module", "Salvage " + name)));
        ship.AddComponent(new ComponentInstance(_shuttlebay));
        if (holdM3 > 0)
            AddHold(ship, holdM3);
        return ship;
    }

    /// <summary>A wreck with intact parts, a part damaged below half (the geo surveyor at 0.3) and a destroyed one (the bridge).</summary>
    Entity MixedWreck(out ComponentInstance damaged)
    {
        var ship = NewShip(_faction, "Mixed");
        damaged = Parts(ship, d => d.HasAttribute<Pulsar4X.GeoSurveys.GeoSurveyAtb>()).Single();
        Damage(ship, damaged, 0.3f);
        var solar = Power(ship).First(p => p.Design.HasAttribute<Pulsar4X.Energy.EnergySolarGenerationAtb>());
        Damage(ship, solar, 0.7f);
        return WreckByBridge(ship);
    }

    // ---------------- cargo and fuel: shuttlebays ----------------

    [Test]
    public void AShuttlebay_CollectsTheCargoAndFuelOfAWreck()
    {
        var ship = NewShip(_faction, "Freighter");
        var ore = _info.Data.CargoGoods.GetAll().Values.Where(c => c.CargoTypeID == General && c.MassPerUnit > 0).OrderBy(c => c.ID).First();
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        long oreUnits = cargoStorageDB.AddCargoByUnit(ore, 50);
        var tank = Parts(ship, d => d.TryGetAttribute<CargoStorageAtb>(out var a) && a.StoreTypeID != General).First();
        string fuelStore = tank.Design.GetAttribute<CargoStorageAtb>().StoreTypeID;
        var fuel = _info.Data.CargoGoods.GetAll().Values.Where(c => c.CargoTypeID == fuelStore && c.MassPerUnit > 0).OrderBy(c => c.ID).First();
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var shipCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        shipCargoStorageDB.AddCargoByUnit(fuel, 100);
        var wreck = WreckByBridge(ship);
        if (!wreck.TryGetDataBlob<CargoStorageDB>(out var wreckCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        long fuelUnits = wreckCargoStorageDB.GetUnitsStored(fuel, false);
        Assert.That(fuelUnits, Is.GreaterThan(0));

        var collector = NewShip(_faction, "Collector", 100);
        collector.AddComponent(new ComponentInstance(_shuttlebay));
        if (!collector.TryGetDataBlob<CargoStorageDB>(out var hold)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        long oreBefore = hold.GetUnitsStored(ore, false), fuelBefore = hold.GetUnitsStored(fuel, false);
        hold.RemoveCargoByUnit(fuel, fuelBefore); // room in the tank
        Assert.That(CargoTransferOrder.CreateCollectCommands(_faction.Id, collector, wreck), Is.True);

        for (int i = 0; i < 200 && (hold.GetUnitsStored(ore, false) < oreBefore + oreUnits || hold.GetUnitsStored(fuel, false) < fuelUnits); i++)
            Run(TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(10));

        Assert.That(hold.GetUnitsStored(ore, false), Is.EqualTo(oreBefore + oreUnits));
        Assert.That(hold.GetUnitsStored(fuel, false), Is.EqualTo(fuelUnits));
        Assert.That(wreck.IsValid, Is.True, "its parts and hull are still there");
    }

    [Test]
    public void ADumpedCrate_ExpiresAfter365Days()
    {
        var ship = NewShip(_faction, "Hauler");
        var ore = _info.Data.CargoGoods.GetAll().Values.Where(c => c.CargoTypeID == General && c.MassPerUnit > 0 && c.VolumePerUnit > 0).OrderBy(c => c.ID).First();
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        cargoStorageDB.AddCargoByUnit(ore, 500);
        var hold = Parts(ship, d => d.TryGetAttribute<CargoStorageAtb>(out var a) && a.StoreTypeID == General).Single();
        Destroy(ship, hold);
        var crates = _sol.GetAllEntitiesWithDataBlob<CargoCrateDB>().ToList();
        Assert.That(crates, Is.Not.Empty);
        var now = ship.StarSysDateTime;
        foreach (var crate in crates)
        {
            Assert.That(CrateExpiryProcessor.Expired(crate, now.AddDays(364)), Is.False);
            Assert.That(CrateExpiryProcessor.Expired(crate, now.AddDays(365)), Is.True);
        }

        foreach (var crate in crates)
        {
            if (!crate.TryGetDataBlob<CargoCrateDB>(out var cargoCrateDB)) throw new KeyNotFoundException(nameof(CargoCrateDB));
            cargoCrateDB.CreatedAt = now.AddDays(-364.5);
        }
        // A quiet system runs its daily passes every ten days.
        Run(TimeSpan.FromDays(12), TimeSpan.FromDays(1));
        Assert.That(crates.All(c => !c.IsValid), Is.True, "the daily pass removed them");
    }

    // ---------------- the salvage module ----------------

    [Test]
    public void TheSalvageModule_IsABasemodPart_BehindItsOwnTech()
    {
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        bool known = info.Data.ComponentTemplates.ContainsKey("salvage-module") || info.Data.LockedComponentTemplates.ContainsKey("salvage-module");
        Assert.That(known, Is.True);
        var tech = info.Data.Techs.TryGetValue("tech-salvage-operations", out var t) ? t : info.Data.LockedTechs["tech-salvage-operations"];
        Assert.That(tech.Unlocks[1], Does.Contain("salvage-module"));
        var design = DesignFrom(_faction, "salvage-module", "Salvager");
        Assert.That(design.GetAttribute<SalvageAtb>().Rate_kgPerDay, Is.GreaterThan(0));
        Assert.That(design.GetAttribute<SalvageAtb>().Range_mps, Is.GreaterThan(0));
        Assert.That(ShipCrew.IsWorkPart(design), Is.True, "a short crew slows it, as a shuttlebay");
    }

    [Test]
    public void Salvage_StripsIntactPartsWhole_ThenDamagedAndDestroyedPartsAsRawMaterials_ThenTheHull()
    {
        var wreck = MixedWreck(out var damagedPart);
        if (!wreck.TryGetDataBlob<WreckDB>(out var db)) throw new KeyNotFoundException(nameof(WreckDB));
        var salvor = Salvor(_faction, "Salvor");
        if (!salvor.TryGetDataBlob<CargoStorageDB>(out var hold)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        var intact = db.Parts.Where(p => p.Health >= 0.5).ToList();
        var broken = db.Parts.Where(p => p.Health < 0.5).ToList();
        Assert.That(intact, Is.Not.Empty);
        Assert.That(broken.Count, Is.EqualTo(2), "the bridge (destroyed) and the surveyor (30 %)");
        double hull = db.HullMassKg;

        // 1. Exactly the intact parts' mass: they come out whole, at their health, and nothing else.
        var first = Wrecks.Take(wreck, intact.Sum(p => (double)p.Design.MassPerUnit), WreckTakeOrder.Salvage, salvor);
        Assert.That(first.Parts.Count, Is.EqualTo(intact.Count));
        Assert.That(first.Resources, Is.Empty);
        Assert.That(db.HullMassKg, Is.EqualTo(hull));
        var stored = hold.TypeStores.Values.SelectMany(t => t.Cargoables.Values).OfType<ComponentInstance>().ToList();
        foreach (var part in intact)
            Assert.That(stored.Any(c => c.Design == part.Design && Math.Abs(c.HealthPercent - part.Health) < 1e-6), Is.True, part.Design.Name);
        Assert.That(stored.Any(c => c.HealthPercent < 1f), Is.True, "the 70 % panel came out at 70 %");

        // 2. Then the damaged and destroyed parts, as scrap: 60 % of their mass in the wreck, with their build composition.
        var scrap = _info.Data.CargoGoods.GetAny(ScrapRecycling.ScrapId)!;
        long expectedScrap = broken.Sum(p => (long)Math.Floor(p.MassKg * WreckRules.SalvageScrapShare / scrap.MassPerUnit + 1e-9));
        var second = Wrecks.Take(wreck, broken.Sum(p => p.MassKg), WreckTakeOrder.Salvage, salvor);
        Assert.That(second.Parts, Is.Empty);
        Assert.That(second.Resources.Keys, Is.EquivalentTo(new[] { ScrapRecycling.ScrapId }));
        Assert.That(second.Resources[ScrapRecycling.ScrapId], Is.EqualTo(expectedScrap));
        Assert.That(Blends.Of(hold, scrap), Is.Not.Empty, "the scrap carries the parts' composition");
        Assert.That(db.Parts, Is.Empty);
        Assert.That(db.HullMassKg, Is.EqualTo(hull), "the hull comes last");

        // 3. Then the hull, as scrap with the hull's materials in its blend.
        var third = Wrecks.Take(wreck, hull, WreckTakeOrder.Salvage, salvor);
        Assert.That(db.HullMassKg, Is.EqualTo(0));
        Assert.That(third.Resources[ScrapRecycling.ScrapId], Is.InRange((long)(hull * WreckRules.SalvageScrapShare / scrap.MassPerUnit) - 2, (long)(hull * WreckRules.SalvageScrapShare / scrap.MassPerUnit) + 1));
        Assert.That(Blends.Of(hold, scrap).Keys, Does.Contain(_design.Armor.type.ResourceID));
    }

    [Test]
    public void ASalvageOrder_RunsDaily_UntilTheWreckIsStrippedBare_AndRescuesTheCrewAboard()
    {
        var wreck = MixedWreck(out _);
        if (!wreck.TryGetDataBlob<WreckDB>(out var wreckDB)) throw new KeyNotFoundException(nameof(WreckDB));
        int crew = wreckDB.CrewAboard;
        var salvor = Salvor(_faction, "Salvor");
        if (!salvor.TryGetDataBlob<ShipCrewDB>(out var shipCrewDB)) throw new KeyNotFoundException(nameof(ShipCrewDB));
        shipCrewDB.Aboard -= 2;
        int rescuedBefore = SalvageFactionDB.Of(_faction).RescuedCrew;

        Assert.That(SalvageOrder.Give(_game, _faction.Id, salvor, SalvageOrder.Kinds.Salvage, wreck.Id), Is.Null);
        if (!salvor.TryGetDataBlob<SalvageJobDB>(out var salvageJobDB)) throw new KeyNotFoundException(nameof(SalvageJobDB));
        Assert.That(salvageJobDB.WreckId, Is.EqualTo(wreck.Id));

        for (int i = 0; i < 120 && wreck.IsValid; i++)
            Run(TimeSpan.FromDays(1), TimeSpan.FromDays(1));

        Assert.That(wreck.IsValid, Is.False, "stripped bare and removed");
        Assert.That(salvor.HasDataBlob<SalvageJobDB>(), Is.False, "the job ended");
        if (!salvor.TryGetDataBlob<CargoStorageDB>(out var salvorCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(salvorCargoStorageDB.TypeStores.Values.SelectMany(t => t.Cargoables.Values).OfType<ComponentInstance>(), Is.Not.Empty);
        Assert.That(ShipCrew.CrewAboard(salvor) + SalvageFactionDB.Of(_faction).RescuedCrew - rescuedBefore,
            Is.EqualTo(ShipCrew.SplitOf(salvor).Capacity - 2 + crew), "every survivor is aboard or held as a passenger");
    }

    [Test]
    public void AFullHold_PausesTheSalvageJob_WithAReason()
    {
        var wreck = MixedWreck(out _);
        var salvor = Salvor(_faction, "Cramped", holdM3: 0);
        if (!salvor.TryGetDataBlob<CargoStorageDB>(out var hold)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        var filler = _info.Data.CargoGoods.GetAll().Values.Where(c => c.CargoTypeID == General && c.MassPerUnit > 0 && c.VolumePerUnit > 0).OrderBy(c => c.ID).First();
        hold.AddCargoByUnit(filler, long.MaxValue / 4);
        Assert.That(SalvageOps.StartSalvage(salvor, wreck), Is.Null);

        SalvageOps.Work(salvor, 10);

        if (!salvor.TryGetDataBlob<SalvageJobDB>(out var salvorSalvageJobDB)) throw new KeyNotFoundException(nameof(SalvageJobDB));
        Assert.That(salvorSalvageJobDB.WaitReason, Is.EqualTo(Wrecks.HoldFull));
        Assert.That(wreck.IsValid, Is.True);
    }

    [Test]
    public void Salvage_NeedsAModule_AndTheWreckInRange()
    {
        var wreck = MixedWreck(out _);
        var plain = NewShip(_faction, "Plain", 100);
        Assert.That(SalvageOrder.Give(_game, _faction.Id, plain, SalvageOrder.Kinds.Salvage, wreck.Id), Is.EqualTo(SalvageOps.NoSalvageModule));
        var far = NewShip(_faction, "Far", 0);
        far.AddComponent(new ComponentInstance(DesignFrom(_faction, "salvage-module", "Far Salvage")));
        // Far out: a much higher orbit than the wreck's.
        if (!far.TryGetDataBlob<Pulsar4X.Movement.PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Movement.PositionDB));
        positionDB.RelativePosition *= 40;
        if (!far.TryGetDataBlob<Pulsar4X.Movement.PositionDB>(out var farPositionDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Movement.PositionDB));
        far.SetDataBlob(Pulsar4X.Orbits.OrbitDB.FromPosition(_earth, farPositionDB.RelativePosition, 1e5, far.StarSysDateTime));
        Assert.That(SalvageOps.SalvageRefusal(far, wreck), Is.EqualTo(SalvageOps.OutOfRange));
    }

    // ---------------- claiming a hull ----------------

    [Test]
    public void AHullAtLeast60PercentWhole_CanBeClaimedWithAPrizeCrew_AndKeepsOnlyItsSurvivingParts()
    {
        var rival = Rival();
        var wreck = MixedWreck(out var damaged);
        if (!wreck.TryGetDataBlob<WreckDB>(out var db)) throw new KeyNotFoundException(nameof(WreckDB));
        int found = db.CrewAboard;
        var live = db.Parts.Where(p => p.Health > 0).ToDictionary(p => p.SlotId, p => p.Health);
        var claimer = Salvor(rival, "Claimer", holdM3: 0);
        int claimerCrew = ShipCrew.CrewAboard(claimer);
        int prize = SalvageOps.PrizeCrewFor(db);
        Assert.That(prize, Is.GreaterThan(0));

        Assert.That(SalvageOrder.Give(_game, rival.Id, claimer, SalvageOrder.Kinds.Claim, wreck.Id), Is.Null);

        Assert.That(wreck.IsValid, Is.False);
        var ship = _sol.GetAllEntitiesWithDataBlob<ShipInfoDB>().Single(s => s.FactionOwnerID == rival.Id && s.Id != claimer.Id);
        if (!ship.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
        Assert.That(shipInfoDB.Design, Is.SameAs(_design), "the foreign design, by reference");
        if (!rival.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(factionInfoDB.ShipDesigns.ContainsKey(_design.UniqueID), Is.False, "kept off the claimer's lists");
        if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        var parts = componentInstancesDB.AllComponents.Values.ToList();
        Assert.That(parts.Select(p => p.SlotId), Is.EquivalentTo(live.Keys));
        foreach (var part in parts)
            Assert.That(part.HealthPercent, Is.EqualTo(live[part.SlotId!]));
        Assert.That(ShipCrew.Aboard(ship), Is.EqualTo(prize));
        Assert.That(ShipCrew.CrewAboard(claimer), Is.EqualTo(claimerCrew - prize));
        if (!rival.TryGetDataBlob<SalvageFactionDB>(out var salvageFactionDB)) throw new KeyNotFoundException(nameof(SalvageFactionDB));
        Assert.That(salvageFactionDB.Prisoners[_faction.Id], Is.EqualTo(found), "the crew found aboard are taken prisoner");
    }

    [Test]
    public void AClaim_IsRefused_BelowSixtyPercent_WithoutAPrizeCrew_OrForACreature()
    {
        var wreck = MixedWreck(out _);
        if (!wreck.TryGetDataBlob<WreckDB>(out var db)) throw new KeyNotFoundException(nameof(WreckDB));
        var claimer = Salvor(_faction, "Claimer", holdM3: 0);

        db.HullMassKg = db.DesignHullMassKg * 0.59;
        Assert.That(SalvageOps.ClaimRefusal(claimer, wreck), Does.Contain("too broken"));
        db.HullMassKg = db.DesignHullMassKg * 0.6;
        Assert.That(SalvageOps.ClaimRefusal(claimer, wreck), Is.Null, "60 % is enough");

        if (!claimer.TryGetDataBlob<ShipCrewDB>(out var claimerShipCrewDB)) throw new KeyNotFoundException(nameof(ShipCrewDB));
        int crew = claimerShipCrewDB.Aboard;
        if (!claimer.TryGetDataBlob<ShipCrewDB>(out var shipCrewDB)) throw new KeyNotFoundException(nameof(ShipCrewDB));
        shipCrewDB.Aboard = SalvageOps.PrizeCrewFor(db) - 1;
        Assert.That(SalvageOrder.Give(_game, _faction.Id, claimer, SalvageOrder.Kinds.Claim, wreck.Id), Does.StartWith("No prize crew"));
        if (!claimer.TryGetDataBlob<ShipCrewDB>(out var shipCrewDB2)) throw new KeyNotFoundException(nameof(ShipCrewDB));
        shipCrewDB2.Aboard = crew;

        db.Organic = true;
        Assert.That(SalvageOps.ClaimRefusal(claimer, wreck), Is.EqualTo(SalvageOps.Organic));
        Assert.That(wreck.IsValid, Is.True);
    }

    [Test]
    public void AClaimedHull_IsRepairedByAShipyardRefit_AndCanMountAForeignPart()
    {
        var rival = Rival();
        var ship = NewShip(_faction, "Battered");
        var plates = ShipSceneBuilder.Build(ship).Slices.SelectMany(s => s.Blocks).Where(b => b.Contents == BlockContents.Armor)
            .Select(b => b.SlotId).Distinct().OrderBy(s => s).ToList();
        foreach (var plate in plates.Take(Math.Max(1, plates.Count / 5)))
            ShipArmor.SetArmorPlateHealth(ship, plate, 0f);
        var wreck = WreckByBridge(ship);
        if (!wreck.TryGetDataBlob<WreckDB>(out var wreckWreckDB)) throw new KeyNotFoundException(nameof(WreckDB));
        Assert.That(wreckWreckDB.HullIntegrity, Is.GreaterThanOrEqualTo(WreckRules.ClaimHullIntegrity));
        var claimer = Salvor(_faction, "Claimer", holdM3: 0);
        var prize = SalvageOps.Claim(claimer, wreck);
        Assert.That(prize, Is.Not.Null);
        Assert.That(ShipArmor.DamagedPlates(prize!), Is.Not.Empty, "the claimed hull keeps its holes");

        // A salvaged foreign part in the yard's warehouse, mounted by the refit that repairs the hull.
        var hq = _sol.GetAllEntitiesWithDataBlob<ColonyInfoDB>().First(c => c.FactionOwnerID == _faction.Id);
        if (!hq.TryGetDataBlob<CargoStorageDB>(out var storage)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        var foreign = new ComponentInstance(DesignFrom(rival, "salvage-module", "Rival Salvage"));
        Assert.That(storage.AddCargoByUnit(foreign, 1), Is.EqualTo(1));
        var surveyor = Parts(prize!, d => d.HasAttribute<Pulsar4X.GeoSurveys.GeoSurveyAtb>()).Single();
        var job = new ShipRefitJob(prize!.Id, new List<ComponentInstance> { surveyor }, new List<ComponentInstance> { foreign });

        Assert.That(LocalConstructionProcessor.TryApplyRefit(hq, storage, job, out var reason), Is.True, reason);

        Assert.That(ShipArmor.DamagedPlates(prize), Is.Empty, "the refit repaired the hull");
        if (!prize.TryGetDataBlob<ComponentInstancesDB>(out var prizeComponentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        Assert.That(prizeComponentInstancesDB.AllComponents.Values.Any(c => c.Design == foreign.Design), Is.True);
    }

    // ---------------- reverse engineering ----------------

    [Test]
    public void StudyingAForeignPart_UnlocksBuildingThatDesignOnly_OncePerDesign_AndDestroysThePart()
    {
        // ADA-350: the faction learns to build the salvaged design itself; no tech moves, and a sibling design on the same
        // template stays the other faction's.
        var rival = Rival();
        var lab = NewShip(rival, "Lab", 100);
        AddHold(lab, 5_000);
        var surveyorDesign = _design.Components.Select(c => c.design).Single(d => d.HasAttribute<Pulsar4X.GeoSurveys.GeoSurveyAtb>());
        var sibling = DesignFrom(_faction, surveyorDesign.TemplateID, "Other Surveyor");
        if (!lab.TryGetDataBlob<CargoStorageDB>(out var hold)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        var first = new ComponentInstance(surveyorDesign);
        var second = new ComponentInstance(surveyorDesign);
        hold.AddCargoByUnit(first, 1);
        hold.AddCargoByUnit(second, 1);
        if (!rival.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(info.ComponentDesigns.ContainsKey(surveyorDesign.UniqueID), Is.False);
        Assert.That(info.IndustryDesigns.ContainsKey(surveyorDesign.UniqueID), Is.False);
        var techs = info.Data.Techs.Values.Concat(info.Data.LockedTechs.Values).ToDictionary(t => t.UniqueID, t => (t.Level, t.ResearchProgress));

        Assert.That(SalvageOrder.Give(_game, rival.Id, lab, SalvageOrder.Kinds.Study, first.ID), Is.Null);

        Assert.That(hold.GetUnitsStored(first, false), Is.EqualTo(0), "studying destroys the part");
        Assert.That(info.ComponentDesigns[surveyorDesign.UniqueID], Is.SameAs(surveyorDesign), "the design is the faction's now");
        Assert.That(info.IndustryDesigns[surveyorDesign.UniqueID], Is.SameAs(surveyorDesign), "its industry can build it");
        Assert.That(info.Data.CargoGoods.Contains(surveyorDesign.ID), Is.True);
        Assert.That(info.ComponentDesigns.ContainsKey(sibling.UniqueID), Is.False, "only the salvaged design, not its template");
        Assert.That(info.IndustryDesigns.ContainsKey(sibling.UniqueID), Is.False);
        Assert.That(info.Data.Techs.Values.Concat(info.Data.LockedTechs.Values).ToDictionary(t => t.UniqueID, t => (t.Level, t.ResearchProgress)),
            Is.EquivalentTo(techs), "no tech gains anything");

        Assert.That(SalvageOrder.Give(_game, rival.Id, lab, SalvageOrder.Kinds.Study, second.ID), Is.EqualTo(ReverseEngineering.AlreadyStudied));
        Assert.That(hold.GetUnitsStored(second, false), Is.EqualTo(1), "a refused study keeps the part (it can still be installed)");
    }

    [Test]
    public void OwnParts_AndThrumbroodOrgans_CannotBeStudied()
    {
        var ship = NewShip(_faction, "Own", 100);
        AddHold(ship, 5_000);
        var own = new ComponentInstance(_design.Components[0].design);
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        cargoStorageDB.AddCargoByUnit(own, 1);
        Assert.That(ReverseEngineering.StudyRefusal(ship, own), Is.EqualTo(ReverseEngineering.NotForeign));

        var organ = new ComponentDesign { UniqueID = "test-organ", Name = "Organ", ComponentType = ReverseEngineering.OrganComponentType, TemplateID = "geo-surveyor", CargoTypeID = General };
        Assert.That(ReverseEngineering.StudyRefusal(ship, new ComponentInstance(organ)), Is.EqualTo(ReverseEngineering.OrganPart));
    }

    // ---------------- decay ----------------

    /// <summary>Wrecks <paramref name="n"/> Starships; the first <paramref name="light"/> lose their tank and hold first, so their wrecks are lighter.</summary>
    List<Entity> ManyWrecks(int n, int light)
    {
        for (int i = 0; i < n; i++)
        {
            var ship = NewShip(_faction, "W" + i, i * 50);
            if (i < light)
                Destroy(ship, Parts(ship, d => d.HasAttribute<CargoStorageAtb>()).ToArray());
            Destroy(ship, Bridges(ship));
        }
        var wrecks = WrecksIn();
        Assert.That(wrecks.Count, Is.EqualTo(n));
        return wrecks;
    }

    [Test]
    public void FortyWrecksInASystem_DoNotDecay()
    {
        var wrecks = ManyWrecks(WreckRules.MaxWrecksPerSystem, 2);
        var masses = wrecks.ToDictionary(w => w.Id, Wrecks.MassKg);

        for (int day = 0; day < 30; day++)
            WreckProcessor.Decay(wrecks, 1);
        Run(TimeSpan.FromDays(2), TimeSpan.FromDays(1));

        Assert.That(WrecksIn().Count, Is.EqualTo(WreckRules.MaxWrecksPerSystem));
        foreach (var w in wrecks)
            Assert.That(Wrecks.MassKg(w), Is.EqualTo(masses[w.Id]).Within(1e-6));
    }

    [Test]
    public void AboveForty_TheExcessWrecksDecay_LightestFirst_DownToForty()
    {
        var wrecks = ManyWrecks(WreckRules.MaxWrecksPerSystem + 3, 3);
        var light = wrecks.OrderBy(Wrecks.MassKg).Take(3).Select(w => w.Id).ToHashSet();
        var heavy = wrecks.Where(w => !light.Contains(w.Id)).ToList();
        var masses = heavy.ToDictionary(w => w.Id, Wrecks.MassKg);

        // The daily pass in the game decays them.
        Run(TimeSpan.FromDays(2), TimeSpan.FromDays(1));
        Assert.That(wrecks.Where(w => light.Contains(w.Id)).All(w => Wrecks.MassKg(w) < (w.TryGetDataBlob<WreckDB>(out var wWreckDB) ? wWreckDB : throw new KeyNotFoundException(nameof(WreckDB))).InitialMassKg), Is.True);

        for (int day = 0; day < 40; day++)
            WreckProcessor.Decay(WrecksIn(), 1);

        var left = WrecksIn();
        Assert.That(left.Count, Is.EqualTo(WreckRules.MaxWrecksPerSystem));
        Assert.That(left.Select(w => w.Id), Is.EquivalentTo(heavy.Select(w => w.Id)), "the lightest went");
        foreach (var w in heavy)
            Assert.That(Wrecks.MassKg(w), Is.EqualTo(masses[w.Id]).Within(1e-6), "the others did not decay");
    }
}
