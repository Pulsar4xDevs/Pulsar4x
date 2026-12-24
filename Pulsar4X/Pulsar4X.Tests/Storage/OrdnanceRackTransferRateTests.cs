using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Pulsar4X.Tests.Weapons;

namespace Pulsar4X.Tests.Storage;

/// <summary>
/// The ordnance rack (<c>ordnance-cargo-hold</c>) Cargo Transfer Rate is set in kg/h in the designer, and the rack's
/// <see cref="CargoTransferAtb"/> gets it in kg/s (/ 3600), like every other transfer part. Before the fix the kg/h number went
/// straight in as kg/s: the stock 2.5 t rack moved 100 kg/s and the Flashpoint magazine 1000 kg/s, of any cargo.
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
    public void StockRack_AddsItsKgPerHourOver3600_AsKgPerSecond(string designId, double kgPerHour, double range)
    {
        var rack = Stock(designId);
        var transfer = rack.GetAttribute<CargoTransferAtb>();
        Assert.That(transfer.TransferRate_kgs, Is.EqualTo(kgPerHour / 3600).Within(1e-9), "kg/h in the designer, kg/s on the part");
        Assert.That(transfer.TransferRange_ms, Is.EqualTo(range));
        Assert.That(rack.DisplayProperties["Transfer Rate"], Is.EqualTo(kgPerHour / 3600).Within(1e-9), "the designer shows the kg/s it adds");
        Assert.That(transfer.AtbDescription(), Does.StartWith("Adds " + (kgPerHour / 3600).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + " kg/s"));
    }

    [Test]
    public void TemplateDefaultAndSliderEnds_AreKgPerHour()
    {
        Assert.That(Rack(50000).GetAttribute<CargoTransferAtb>().TransferRate_kgs, Is.EqualTo(50000 / 3600.0).Within(1e-9), "default 50,000 kg/h = 13.9 kg/s");
        Assert.That(Rack(100).GetAttribute<CargoTransferAtb>().TransferRate_kgs, Is.EqualTo(100 / 3600.0).Within(1e-9), "slider min");
        Assert.That(Rack(1000000).GetAttribute<CargoTransferAtb>().TransferRate_kgs, Is.EqualTo(1000000 / 3600.0).Within(1e-9), "slider max");
    }

    [Test]
    public void TemplateProperties_SayKgPerHourInTheDesigner_AndKgPerSecondOnThePart()
    {
        var properties = _store.ComponentTemplates["ordnance-cargo-hold"].Properties;
        var setting = properties.Single(p => p.Name == "Cargo Transfer Rate");
        Assert.That(setting.Units, Is.EqualTo("kg/h"));
        Assert.That(setting.DescriptionFormula, Does.Contain("an hour").And.Contain("kg/s"));
        var shown = properties.Single(p => p.Name == "Transfer Rate");
        Assert.That(shown.Units, Is.EqualTo("kg/s"));
        Assert.That(shown.PropertyFormula, Is.EqualTo("PropertyValue('Cargo Transfer Rate') / 3600"));
        var args = properties.Single(p => p.AttributeType == "Pulsar4X.Storage.CargoTransferAtb");
        Assert.That(args.PropertyFormula, Does.StartWith("AtbConstrArgs(PropertyValue('Transfer Rate'),"), "the part gets the kg/s value");
    }

    /// <summary>The quickstart's biggest design with its shuttlebays taken out and <paramref name="extra"/> added.</summary>
    static ShipDesign DesignWith(OrdnanceTestKit kit, params (ComponentDesign design, int count)[] extra)
    {
        var parts = kit.ShipDesign.Components.Where(c => !c.design.HasAttribute<CargoTransferAtb>()).ToList();
        parts.AddRange(extra);
        return new ShipDesign(kit.Info, "Rack Rate Test", parts, kit.ShipDesign.Armor, "rack-rate-" + Guid.NewGuid().ToString("N"));
    }

    [Test]
    public void ShipWithRacksAndAShuttlebay_SumsTheirKgPerSecond_AndTakesTheLongestRange()
    {
        var kit = OrdnanceTestKit.Quickstart();
        kit.Info.Data.Unlock("ordnance-cargo-hold");
        kit.Info.Data.Unlock("cargo-Shuttlebay");
        var rack = kit.Part("ordnance-cargo-hold", d =>
        {
            d.ComponentDesignProperties["Cargo Transfer Rate"].SetValueFromInput(100);
            d.ComponentDesignProperties["Transfer Range"].SetValueFromInput(100);
        });
        var bay = kit.Part("cargo-Shuttlebay", d =>
        {
            d.ComponentDesignProperties["Shuttle Count"].SetValueFromInput(6);
            d.ComponentDesignProperties["Shuttle Class"].SetValueFromInput(2);
        });
        double rackRate = rack.GetAttribute<CargoTransferAtb>().TransferRate_kgs;
        var bayTransfer = bay.GetAttribute<CargoTransferAtb>();
        Assert.That(rackRate, Is.EqualTo(100 / 3600.0).Within(1e-9));

        var ship = ShipFactory.CreateShip(DesignWith(kit, (rack, 2), (bay, 1)), kit.Faction, kit.Planet, "Rack and Bay");
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var store)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(store.TransferRate, Is.EqualTo(2 * rackRate + bayTransfer.TransferRate_kgs).Within(1e-9));
        Assert.That(store.TransferRangeDv_mps, Is.EqualTo(Math.Max(100, bayTransfer.TransferRange_ms)));
        Assert.That(store.RateAt(50), Is.EqualTo(2 * rackRate + bayTransfer.TransferRate_kgs).Within(1e-9), "within the racks' 100 m/s: all of them");
        Assert.That(store.RateAt(400), Is.EqualTo(bayTransfer.TransferRate_kgs).Within(1e-9), "past the racks' range: the bay alone");

        var racksOnly = ShipFactory.CreateShip(DesignWith(kit, (rack, 2)), kit.Faction, kit.Planet, "Racks Only");
        if (!racksOnly.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB.TransferRate, Is.EqualTo(2 * rackRate).Within(1e-9), "0.056 kg/s, not 200");
    }

    [Test]
    public void RackOnlyShip_LoadsMissilesAtItsKgPerSecond()
    {
        var kit = OrdnanceTestKit.Quickstart();
        kit.Info.Data.Unlock("ordnance-cargo-hold");
        var rack = kit.Part("ordnance-cargo-hold", d =>
        {
            d.ComponentDesignProperties["Cargo Transfer Rate"].SetValueFromInput(100);
            d.ComponentDesignProperties["Transfer Range"].SetValueFromInput(100);
        });
        var design = DesignWith(kit, (rack, 2));
        var loader = ShipFactory.CreateShip(design, kit.Faction, kit.Planet, "Loader");
        var supplier = ShipFactory.CreateShip(design, kit.Faction, kit.Planet, "Supplier");
        Assume.That(ShipCrew.WorkRate(loader), Is.EqualTo(1), "a full crew");
        var missile = kit.Missile("rack-rate-missile", 2, (kit.Srb(), 2), (kit.Explosive(), 1));
        CargoTransferProcessor.AddStartingCount(supplier, missile, 3);
        if (!loader.TryGetDataBlob<CargoStorageDB>(out var loaderStore)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        if (!supplier.TryGetDataBlob<CargoStorageDB>(out var supplierCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assume.That(supplierCargoStorageDB.GetUnitsStored(missile, false), Is.EqualTo(3));

        double rate = loaderStore.TransferRate;
        Assert.That(rate, Is.EqualTo(2 * 100 / 3600.0).Within(1e-9));
        double dv = CargoTransferProcessor.CalcDVDifference_m(loader, supplier);
        Assume.That(dv, Is.LessThanOrEqualTo(100), "the two ships share an orbit");

        // Only the loader works the transfer, so the rate is its racks' alone.
        var data = new CargoTransferDataDB(loader, supplier, new List<(ICargoable, long)> { (missile, 3) });
        var transfer = new CargoTransferDB(data) { ParentStorageDB = loaderStore };
        loader.SetDataBlob(transfer);
        var processor = new CargoTransferProcessor();

        const int pass = 60;
        int passesForThree = (int)Math.Ceiling(3 * missile.MassPerUnit / (rate * pass) - 1e-9);
        TestContext.Out.WriteLine($"missile {missile.MassPerUnit:0.##} kg at {rate:0.####} kg/s: {passesForThree} passes of {pass} s for three");
        Assert.That(passesForThree, Is.GreaterThan(1), "three missiles take more than one minute at 0.056 kg/s");

        processor.ProcessEntity(transfer, pass);
        Assert.That(loaderStore.GetUnitsStored(missile, false), Is.EqualTo((long)Math.Floor(rate * pass / missile.MassPerUnit)),
            "one minute moves rate x 60 s of missiles, not all three");

        for (int i = 1; i < passesForThree - 1; i++)
            processor.ProcessEntity(transfer, pass);
        Assert.That(loaderStore.GetUnitsStored(missile, false), Is.EqualTo(2), "one pass short of three missiles' mass");

        processor.ProcessEntity(transfer, pass);
        Assert.That(loaderStore.GetUnitsStored(missile, false), Is.EqualTo(3), "all three once rate x time covers their mass");
    }
}
