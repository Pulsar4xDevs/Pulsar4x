using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Salvage;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Pulsar4X.Tests.Weapons;

namespace Pulsar4X.Tests.Storage;

/// <summary>
/// The ordnance rack (<c>ordnance-cargo-hold</c>) Cargo Transfer Rate is set in kg/h in the designer, and the rack's
/// <see cref="OrdnanceHoistAtb"/> gets it in kg/s (/ 3600). Overlap audit M5: the hoists move only ordnance, on top of the ship's
/// ordinary rate. A rack is no shuttlebay: a ship with only racks moves cargo at the no-bay 1 kg/s and has no shuttles.
/// </summary>
[TestFixture]
[NonParallelizable]
public class OrdnanceRackTransferRateTests
{
    ModDataStore _store = null!;
    Entity _faction = null!;
    FactionDataStore _data = null!;

    [OneTimeSetUp]
    public void Load()
    {
        _store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", _store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", _store);
        new ModLoader().LoadScenario("Data/scenarios/expanse-flashpoint/scenarioInfo.json", _store);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, _store);
        _faction = FactionFactory.CreateBasicFaction(game, "Racks", "RK", 0);
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        _data = factionInfoDB.Data;
    }

    ComponentDesign Stock(string designId)
    {
        var blueprint = _store.ComponentDesigns[designId];
        _data.Unlock(blueprint.TemplateId);
        ComponentDesigner.StartResearched = true;
        try { return ComponentDesignFromJson.Create(_faction, _data, blueprint); }
        finally { ComponentDesigner.StartResearched = false; }
    }

    ComponentDesign Rack(double kgPerHour)
    {
        _data.Unlock("ordnance-cargo-hold");
        var blueprint = new ComponentDesignBlueprint
        {
            UniqueID = "rack-rate-test-" + Guid.NewGuid().ToString("N"),
            Name = "Rack",
            TemplateId = "ordnance-cargo-hold",
            Properties = new List<ComponentDesignBlueprint.Property>
            {
                new() { Key = "Cargo Transfer Rate", Value = new JValue(kgPerHour) },
            },
        };
        ComponentDesigner.StartResearched = true;
        try { return ComponentDesignFromJson.Create(_faction, _data, blueprint); }
        finally { ComponentDesigner.StartResearched = false; }
    }

    [TestCase("default-design-ordnance-rack-2.5t", 100.0, 100.0)]
    [TestCase("flashpoint-design-magazine", 1000.0, 1000.0)]
    public void StockRack_HoistsItsKgPerHourOver3600_AsKgPerSecond(string designId, double kgPerHour, double range)
    {
        var rack = Stock(designId);
        var hoist = rack.GetAttribute<OrdnanceHoistAtb>();
        Assert.That(hoist.Rate_kgs, Is.EqualTo(kgPerHour / 3600).Within(1e-9), "kg/h in the designer, kg/s on the part");
        Assert.That(hoist.Range_ms, Is.EqualTo(range));
        Assert.That(rack.DisplayProperties["Ordnance Transfer Rate"], Is.EqualTo(kgPerHour / 3600).Within(1e-9), "the designer shows the kg/s of ordnance");
        Assert.That(hoist.AtbDescription(), Does.StartWith("Moves ordnance " + (kgPerHour / 3600).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + " kg/s"));
        Assert.That(rack.HasAttribute<CargoTransferAtb>(), Is.False, "no shuttlebay");
    }

    [Test]
    public void TemplateDefaultAndSliderEnds_AreKgPerHour()
    {
        Assert.That(Rack(50000).GetAttribute<OrdnanceHoistAtb>().Rate_kgs, Is.EqualTo(50000 / 3600.0).Within(1e-9), "default 50,000 kg/h = 13.9 kg/s");
        Assert.That(Rack(100).GetAttribute<OrdnanceHoistAtb>().Rate_kgs, Is.EqualTo(100 / 3600.0).Within(1e-9), "slider min");
        Assert.That(Rack(1000000).GetAttribute<OrdnanceHoistAtb>().Rate_kgs, Is.EqualTo(1000000 / 3600.0).Within(1e-9), "slider max");
    }

    [Test]
    public void TemplateProperties_SayKgPerHourInTheDesigner_AndKgPerSecondOnThePart()
    {
        var properties = _store.ComponentTemplates["ordnance-cargo-hold"].Properties;
        var setting = properties.Single(p => p.Name == "Cargo Transfer Rate");
        Assert.That(setting.Units, Is.EqualTo("kg/h"));
        Assert.That(setting.DescriptionFormula, Does.Contain("an hour").And.Contain("kg/s"));
        var shown = properties.Single(p => p.Name == "Ordnance Transfer Rate");
        Assert.That(shown.Units, Is.EqualTo("kg/s"));
        Assert.That(shown.PropertyFormula, Is.EqualTo("PropertyValue('Cargo Transfer Rate') / 3600"));
        var args = properties.Single(p => p.AttributeType == "Pulsar4X.Storage.OrdnanceHoistAtb");
        Assert.That(args.PropertyFormula, Does.StartWith("AtbConstrArgs(PropertyValue('Ordnance Transfer Rate'),"), "the part gets the kg/s value");
    }

    /// <summary>The quickstart's biggest design with its shuttlebays taken out and <paramref name="extra"/> added.</summary>
    static ShipDesign DesignWith(OrdnanceTestKit kit, params (ComponentDesign design, int count)[] extra)
    {
        var parts = kit.ShipDesign.Components.Where(c => !c.design.HasAttribute<CargoTransferAtb>()).ToList();
        parts.AddRange(extra);
        return new ShipDesign(kit.Info, "Rack Rate Test", parts, kit.ShipDesign.Armor, "rack-rate-" + Guid.NewGuid().ToString("N"));
    }

    static ComponentDesign KitRack(OrdnanceTestKit kit, double kgPerHour = 100, double range = 100)
    {
        kit.Info.Data.Unlock("ordnance-cargo-hold");
        return kit.Part("ordnance-cargo-hold", d =>
        {
            d.ComponentDesignProperties["Cargo Transfer Rate"].SetValueFromInput(kgPerHour);
            d.ComponentDesignProperties["Transfer Range"].SetValueFromInput(range);
        });
    }

    static CargoStorageDB StoreOf(Entity ship)
        => ship.TryGetDataBlob<CargoStorageDB>(out var store) ? store : throw new KeyNotFoundException(nameof(CargoStorageDB));

    [Test]
    public void WarshipWithOnlyRacks_MovesCargoAt1KgPerSecond_AndHasNoShuttles()
    {
        var kit = OrdnanceTestKit.Quickstart();
        var rack = KitRack(kit, 50000, 50000);
        var design = DesignWith(kit, (rack, 2));
        var ship = ShipFactory.CreateShip(design, kit.Faction, kit.Planet, "Racks Only");
        if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var instances)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));

        var store = StoreOf(ship);
        Assert.That(store.TransferRate, Is.EqualTo(1));
        Assert.That(store.TransferRangeDv_mps, Is.EqualTo(CargoStorageDB.DefaultTransferRangeDv_mps));
        Assert.That(store.TransferBays, Is.Null);
        Assert.That(StorageSpaceProcessor.CalcRateAndRange(instances), Is.EqualTo((1.0, 100.0)));
        Assert.That(StorageSpaceProcessor.CalcRateAndRange(design), Is.EqualTo((1.0, 100.0)));
        Assert.That(StorageSpaceProcessor.DesignBays(design), Is.Empty);
        Assert.That(SalvageOps.ShuttleRangeOf(ship), Is.EqualTo(0), "no shuttle range");
        Assert.That(CargoShuttles.BaysOf(design), Is.Empty, "no shuttlebay on the map");
        Assert.That(ShipCrew.IsWorkPart(rack), Is.False, "its crew are no work crew");
        Assert.That(store.TypeStores.ContainsKey("ordnance-storage"), Is.True, "it still stows missiles");
    }

    [Test]
    public void ShipWithRacksAndAShuttlebay_MovesCargoAtTheBaysRateAlone()
    {
        var kit = OrdnanceTestKit.Quickstart();
        var rack = KitRack(kit, 50000, 50000);
        kit.Info.Data.Unlock("cargo-Shuttlebay");
        var bay = kit.Part("cargo-Shuttlebay", d =>
        {
            d.ComponentDesignProperties["Shuttle Count"].SetValueFromInput(6);
            d.ComponentDesignProperties["Shuttle Class"].SetValueFromInput(2);
        });
        var bayTransfer = bay.GetAttribute<CargoTransferAtb>();

        var design = DesignWith(kit, (rack, 2), (bay, 1));
        var ship = ShipFactory.CreateShip(design, kit.Faction, kit.Planet, "Rack and Bay");
        var store = StoreOf(ship);
        Assert.That(store.TransferRate, Is.EqualTo(bayTransfer.TransferRate_kgs).Within(1e-9));
        Assert.That(store.TransferRangeDv_mps, Is.EqualTo(bayTransfer.TransferRange_ms));
        Assert.That(StorageSpaceProcessor.DesignBays(design), Has.Count.EqualTo(1));
        Assert.That(CargoShuttles.BaysOf(design), Has.Count.EqualTo(1));
        Assert.That(SalvageOps.ShuttleRangeOf(ship), Is.EqualTo(bayTransfer.TransferRange_ms), "the shuttlebay's range");
        Assert.That(ShipCrew.IsWorkPart(bay), Is.True);
    }

    /// <summary>Runs <paramref name="loader"/>'s end of a transfer from <paramref name="supplier"/> for <paramref name="passes"/> minutes.</summary>
    static void Transfer(Entity loader, Entity supplier, int passes, params (ICargoable, long)[] goods)
    {
        var data = new CargoTransferDataDB(loader, supplier, goods.ToList());
        var transfer = new CargoTransferDB(data) { ParentStorageDB = StoreOf(loader) };
        loader.SetDataBlob(transfer);
        for (int i = 0; i < passes; i++)
            new CargoTransferProcessor().ProcessEntity(transfer, 60);
    }

    [Test]
    public void Hoists_LoadMissilesOnTopOfTheOrdinaryRate()
    {
        var kit = OrdnanceTestKit.Quickstart();
        var missile = kit.Missile("rack-rate-missile", 2, (kit.Srb(), 2), (kit.Explosive(), 1));
        // Two racks' hoists together move a missile and a half a minute; the ordinary 1 kg/s adds 60 kg to that.
        double kgPerHour = Math.Ceiling(1.5 * missile.MassPerUnit / 60 / 2 * 3600 / 100) * 100;
        var design = DesignWith(kit, (KitRack(kit, kgPerHour), 2));
        var loader = ShipFactory.CreateShip(design, kit.Faction, kit.Planet, "Loader");
        var supplier = ShipFactory.CreateShip(design, kit.Faction, kit.Planet, "Supplier");
        Assume.That(ShipCrew.WorkRate(loader), Is.EqualTo(1), "a full crew");
        CargoTransferProcessor.AddStartingCount(supplier, missile, 40);
        Assume.That(StoreOf(supplier).GetUnitsStored(missile, false), Is.EqualTo(40));
        Assume.That(CargoTransferProcessor.CalcDVDifference_m(loader, supplier), Is.LessThanOrEqualTo(100), "the two ships share an orbit");

        const int passes = 4;
        double hoisted = 2 * kgPerHour / 3600 * 60 * passes, ordinary = 1.0 * 60 * passes;
        Transfer(loader, supplier, passes, (missile, 40));
        long loaded = StoreOf(loader).GetUnitsStored(missile, false);
        TestContext.Out.WriteLine($"missile {missile.MassPerUnit} kg, hoists {kgPerHour} kg/h each: {loaded} loaded in {passes} minutes");
        // The hoists and the ordinary rate each finish whole missiles of their own.
        Assert.That(loaded, Is.EqualTo((long)Math.Floor(hoisted / missile.MassPerUnit) + (long)Math.Floor(ordinary / missile.MassPerUnit)));
        Assert.That(loaded, Is.GreaterThan((long)Math.Floor(ordinary / missile.MassPerUnit)), "faster than without hoists");
        Assert.That(loaded + StoreOf(supplier).GetUnitsStored(missile, true), Is.EqualTo(40), "none lost or made");
    }

    [Test]
    public void Hoists_LoadMissilesPastTheOrdinaryRange_AndNoOtherCargo()
    {
        var kit = OrdnanceTestKit.Quickstart();
        var missile = kit.Missile("rack-range-missile", 2, (kit.Srb(), 2), (kit.Explosive(), 1));
        var design = DesignWith(kit, (KitRack(kit, 1000000, 50000), 2));
        var loader = ShipFactory.CreateShip(design, kit.Faction, kit.Planet, "Loader");
        var supplier = ShipFactory.CreateShip(design, kit.Faction, kit.Planet, "Supplier");
        var fuel = kit.Info.Data.CargoGoods.GetAny("rp-1")!;
        CargoTransferProcessor.AddStartingCount(supplier, missile, 3);
        StoreOf(supplier).AddCargoByUnit(fuel, 1000);
        long fuelAboard = StoreOf(loader).GetUnitsStored(fuel, false);
        Assume.That(StoreOf(supplier).GetUnitsStored(fuel, false), Is.GreaterThanOrEqualTo(600));
        StoreOf(loader).TransferRangeDv_mps = -1; // the ordinary way reaches nobody

        Transfer(loader, supplier, 1, (missile, 3), (fuel, 600));
        Assert.That(StoreOf(loader).GetUnitsStored(missile, false), Is.EqualTo(3), "the hoists reach");
        Assert.That(StoreOf(loader).GetUnitsStored(fuel, false), Is.EqualTo(fuelAboard), "the hoists move no fuel");
    }

    [Test]
    public void Hoists_DoNotSpeedUpOtherCargo()
    {
        var kit = OrdnanceTestKit.Quickstart();
        var design = DesignWith(kit, (KitRack(kit, 1000000, 50000), 2));
        var loader = ShipFactory.CreateShip(design, kit.Faction, kit.Planet, "Loader");
        var supplier = ShipFactory.CreateShip(design, kit.Faction, kit.Planet, "Supplier");
        var fuel = kit.Info.Data.CargoGoods.GetAny("rp-1")!;
        StoreOf(supplier).AddCargoByUnit(fuel, 1000);
        long before = StoreOf(loader).GetUnitsStored(fuel, false);
        Assume.That(StoreOf(supplier).GetUnitsStored(fuel, false), Is.GreaterThanOrEqualTo(600));

        Transfer(loader, supplier, 1, (fuel, 600));
        Assert.That(StoreOf(loader).GetUnitsStored(fuel, false) - before, Is.EqualTo(60), "1 kg/s for a minute");
    }

    [Test]
    public void Hoists_DoNotReachTheGround()
    {
        var kit = OrdnanceTestKit.Quickstart();
        var ship = ShipFactory.CreateShip(DesignWith(kit, (KitRack(kit, 1000000, 1000000), 2)), kit.Faction, kit.Planet, "Racks Only");
        Assert.That(OrdnanceHoistAtb.RateOf(ship, new SurfaceLaunch.Leg(50, 50, null, null, false, false)), Is.EqualTo(2 * 1000000 / 3600.0).Within(1e-6));
        Assert.That(OrdnanceHoistAtb.RateOf(ship, new SurfaceLaunch.Leg(50, 50, kit.Planet, kit.Planet, false, false)), Is.EqualTo(0));
    }
}
