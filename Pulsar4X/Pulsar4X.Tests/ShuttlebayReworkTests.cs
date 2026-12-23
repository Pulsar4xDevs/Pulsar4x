using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Shuttlebay rework 1219, part 1: the cargo-Shuttlebay's two tweakables (Shuttle Count, Shuttle Class), the volume, mass, crew,
/// rate and range formulas per class, their tech links (Construction Automation, Rocket Engine Exhaust Velocity and Fuel
/// Consumption, Composite Materials), the double transfer rate, and the two-sided delta-v rules of the transfer math.
/// </summary>
[TestFixture]
public class ShuttlebayReworkTests
{
    Game _game = null!;
    Entity _faction = null!;
    int _designs;

    FactionInfoDB Info => _faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB));
    FactionDataStore Data => Info.Data;

    [SetUp]
    public void SetUp()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        _game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        _faction = FactionFactory.CreateBasicFaction(_game, "Bay", "BAY", 0);
        _faction.FactionOwnerID = _faction.Id;
        foreach (var good in Data.LockedCargoGoods.GetAll().Values.Select(c => c.UniqueID).ToList())
            Data.Unlock(good);
    }

    ComponentDesign Bay(int count, int shuttleClass)
    {
        Data.Unlock("cargo-Shuttlebay");
        var blueprint = new ComponentDesignBlueprint
        {
            UniqueID = "bay-test-" + (++_designs),
            Name = "Bay",
            TemplateId = "cargo-Shuttlebay",
            Properties = new List<ComponentDesignBlueprint.Property>
            {
                new() { Key = "Shuttle Count", Value = new JValue((double)count) },
                new() { Key = "Shuttle Class", Value = new JValue((double)shuttleClass) },
            },
        };
        ComponentDesigner.StartResearched = true;
        try { return ComponentDesignFromJson.Create(_faction, Data, blueprint); }
        finally { ComponentDesigner.StartResearched = false; }
    }

    void Research(string techId, int levels)
    {
        Data.Unlock(techId);
        for (int i = 0; i < levels; i++)
            Data.IncrementTechLevel(techId);
    }

    static double Display(ComponentDesign design, string name)
        => design.DisplayProperties[name];

    // Cell volumes: (W + gap) x (L + gap) x (H + gap).
    const double LightCell = 3.0 * 5.6 * 2.6, StandardCell = 4.4 * 8.8 * 3.8, LongCell = 5.5 * 13.0 * 5.0;

    [TestCase(1, 1, LightCell, 500, 3000, 1600)]
    [TestCase(2, 1, LightCell, 500, 3000, 1600)]
    [TestCase(4, 2, StandardCell, 1500, 10000, 4500)]
    [TestCase(6, 2, StandardCell, 1500, 10000, 4500)]
    [TestCase(10, 2, StandardCell, 1500, 10000, 4500)]
    public void VolumeMassRateRange_FollowTheCountAndClass(int n, int shuttleClass, double cell, double range, double payloadKg, double dryKg)
    {
        var bay = Bay(n, shuttleClass);
        double volume = 15 + n * cell / 0.6;
        Assert.That(bay.VolumePerUnit, Is.EqualTo(volume).Within(1), "V = 15 + N x cell / 0.6");

        int rows = n < 4 ? 1 : 2, decks = n < 4 ? 1 : n < 24 ? 2 : 3;
        int side = (int)Math.Ceiling(n / (double)(rows * decks));
        double doorW = shuttleClass == 1 ? 3.0 : 4.4, doorH = shuttleClass == 1 ? 2.6 : 3.8;
        double mass = 1.5 * volume + 2 * side * decks * doorW * doorH * 20 + n * dryKg * 1.10;
        Assert.That(bay.MassPerUnit, Is.EqualTo(mass).Within(2));

        var transfer = bay.GetAttribute<CargoTransferAtb>();
        Assert.That(transfer.TransferRate_kgs, Is.EqualTo(n * payloadKg / 3600).Within(1e-6), "an hour's round trip at tech 0, not truncated");
        Assert.That(transfer.TransferRange_ms, Is.EqualTo(range).Within(1e-6));
        Assert.That(bay.CrewReq, Is.EqualTo(Math.Max(1, (int)Math.Ceiling(0.5 + 0.25 * n))));

        Assert.That(Display(bay, "Rows"), Is.EqualTo(rows));
        Assert.That(Display(bay, "Decks"), Is.EqualTo(decks));
        // Spaceport rework 1219: side by side and the door size are no longer shown; the pack works them out the same way.
        var pack = ShuttlebayPack.Of(bay)!;
        Assert.That(pack.SideBySide, Is.EqualTo(side));
        Assert.That(pack.DoorWidthM, Is.EqualTo(doorW).Within(1e-9));
        Assert.That(pack.DoorHeightM, Is.EqualTo(doorH).Within(1e-9));
    }

    [Test]
    public void SixStandard_IsAboutFifteenHundredCubicMetres_SixteenKgPerSecond_ThirtyFiveTonnes()
    {
        var bay = Bay(6, 2);
        Assert.That(bay.VolumePerUnit, Is.InRange(1480, 1500));
        Assert.That(bay.GetAttribute<CargoTransferAtb>().TransferRate_kgs, Is.EqualTo(16.667).Within(0.01));
        Assert.That(bay.MassPerUnit, Is.InRange(34000, 36000));
    }

    [Test]
    public void OneLight_KeepsItsFractionalRate()
    {
        var bay = Bay(1, 1);
        Assert.That(bay.GetAttribute<CargoTransferAtb>().TransferRate_kgs, Is.EqualTo(0.8333).Within(1e-3), "0.833 kg/s, not 0");
    }

    [Test]
    public void LongRange_NeedsCompositeMaterials_AndThenLightensTheBay()
    {
        double MaxClass()
        {
            Data.Unlock("cargo-Shuttlebay");
            if (!_faction.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
            var designer = new ComponentDesigner(Data.ComponentTemplates["cargo-Shuttlebay"], Data, factionTechDB);
            Assert.That(designer.TryGetProperty("Shuttle Class", out var property));
            property!.SetMax();
            return property.MaxValue;
        }
        Assert.That(MaxClass(), Is.EqualTo(2), "without Composite Materials the class dropdown stops at Standard");

        Research("tech-composite-materials", 1);
        var light = Bay(2, 1);
        var longRange = Bay(4, 3);
        Assert.That(MaxClass(), Is.EqualTo(3), "Composite Materials opens Long-range");
        Assert.That(ShuttlebayPack.Of(longRange)!.DoorWidthM, Is.EqualTo(5.5).Within(1e-9));
        Assert.That(ShuttlebayPack.Of(longRange)!.DoorHeightM, Is.EqualTo(5.0).Within(1e-9));
        var transfer = longRange.GetAttribute<CargoTransferAtb>();
        Assert.That(transfer.TransferRange_ms, Is.EqualTo(3000).Within(1e-6));
        Assert.That(transfer.TransferRate_kgs, Is.EqualTo(4 * 12000 / 3600.0).Within(1e-6));

        double volume = 15 + 2 * LightCell / 0.6;
        double mass = 1.5 * volume * 0.85 + 2 * 2 * 3.0 * 2.6 * 20 + 2 * 1600 * 0.85 * 1.10;
        Assert.That(light.MassPerUnit, Is.EqualTo(mass).Within(2), "composites: bay structure and shuttles x0.85, doors unchanged");
    }

    [Test]
    public void TechScaling_ConstructionAutomation_FuelConsumptionAndExhaustVelocityRaiseRange()
    {
        var baseline = Bay(6, 2).GetAttribute<CargoTransferAtb>();

        Research("tech-construction-automation", 8);
        var automated = Bay(6, 2);
        double ca = Math.Pow(0.85, 8);
        Assert.That(automated.GetAttribute<CargoTransferAtb>().TransferRate_kgs, Is.EqualTo(60000 / (3600 * (0.5 + 0.5 * ca))).Within(1e-6));
        Assert.That(automated.CrewReq, Is.EqualTo((int)Math.Ceiling((0.5 + 0.25 * 6) * ca)));

        Research("tech-conventional-engine", 1);
        Research("tech-conventional-engine-fuel-consumption", 20);
        Research("tech-conventional-engine-exhaust-velocity", 10);
        var tuned = Bay(6, 2).GetAttribute<CargoTransferAtb>();
        Assert.That(tuned.TransferRate_kgs, Is.EqualTo(60000 / (3600 * (0.5 + 0.5 * ca))).Within(1e-6),
            "spaceport rework 1219: fuel consumption no longer shortens the round trip");
        Assert.That(tuned.TransferRange_ms, Is.EqualTo(1500 * (3615 + 1000) / 3615.0 / 0.8).Within(1e-6),
            "exhaust velocity +1000 m/s on methalox, and fuel consumption level 20 (x0.8 propellant) lengthens the reach");
        Assert.That(tuned.TransferRange_ms, Is.GreaterThan(baseline.TransferRange_ms));
    }

    // ---- transfer math ----

    static CargoStorageDB StoreWith(params (double Rate, double Range)[] bays)
    {
        var store = new CargoStorageDB("general-storage", 1000);
        store.SetTransferBays(bays.ToList());
        return store;
    }

    [Test]
    public void ShipRange_IsTheLongestBay_AndRateAtDv_CountsOnlyTheBaysThatReach()
    {
        var store = StoreWith((10, 500), (2, 1500));
        Assert.That(store.TransferRate, Is.EqualTo(12));
        Assert.That(store.TransferRangeDv_mps, Is.EqualTo(1500), "the max, not the average");
        Assert.That(store.RateAt(400), Is.EqualTo(12));
        Assert.That(store.RateAt(800), Is.EqualTo(2), "only the 1500 m/s bay covers 800 m/s");
        Assert.That(store.RateAt(1600), Is.EqualTo(0));
        Assert.That(store.RateAt(double.NaN), Is.EqualTo(12), "an unknown delta-v (no usable orbit) blocks nothing, as before");
    }

    [Test]
    public void NoWorkingBay_FallsBackToOneKgPerSecondAtOneHundredMetresPerSecond()
    {
        var (rate, range) = StorageSpaceProcessor.Combine(new List<(double, double)>());
        Assert.That(rate, Is.EqualTo(1));
        Assert.That(range, Is.EqualTo(100));
        Assert.That(double.IsNaN(range), Is.False);
        var store = StoreWith();
        Assert.That(store.TransferRate, Is.EqualTo(1));
        Assert.That(store.TransferRangeDv_mps, Is.EqualTo(100));
    }

    [Test]
    public void CalcTransferRate_EachEndAddsItsBaysInRange_MiddleBandIsTheLongerRangeEnds()
    {
        var shortFast = StoreWith((20, 500));
        var longSlow = StoreWith((2, 1500));
        Assert.That(CargoTransferProcessor.CalcTransferRate(300, shortFast, longSlow), Is.EqualTo(22));
        Assert.That(CargoTransferProcessor.CalcTransferRate(1000, shortFast, longSlow), Is.EqualTo(2),
            "only the long-range end reaches: its rate, not the larger one");
        Assert.That(CargoTransferProcessor.CalcTransferRate(1000, longSlow, shortFast), Is.EqualTo(2));
        Assert.That(CargoTransferProcessor.CalcTransferRate(2000, shortFast, longSlow), Is.EqualTo(0));
        Assert.That(CargoTransferProcessor.CalcTransferRate(50, StoreWith((0.833, 500)), StoreWith()), Is.EqualTo(1.833).Within(1e-9),
            "double rates: a Light bay's 0.833 kg/s is kept, with a bayless store's 1 kg/s at 100 m/s");
    }

    [Test]
    public void DesignOverload_CountsEveryInstance()
    {
        var bay = Bay(1, 1);
        var bays = Enumerable.Repeat((bay.GetAttribute<CargoTransferAtb>().TransferRate_kgs, bay.GetAttribute<CargoTransferAtb>().TransferRange_ms), 3).ToList();
        var (rate, range) = StorageSpaceProcessor.Combine(bays);
        Assert.That(rate, Is.EqualTo(3 * 3000 / 3600.0).Within(1e-9));
        Assert.That(range, Is.EqualTo(500));
    }
}
