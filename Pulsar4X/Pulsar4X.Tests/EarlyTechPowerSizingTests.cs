using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Names;

namespace Pulsar4X.Tests;

/// <summary>
/// Early-tech Earth HQ's starter thermal plant is a 5 MW design (not the shared 75 MW
/// plant the Earth blocs and NPC kits still use). The 800 t grid battery is sized so
/// that running at full potential drains it in a few days, while day-1 demand stays
/// inside the plant (after 8 % grid loss) and does not brown out.
/// </summary>
[TestFixture]
public class EarlyTechPowerSizingTests
{
    const string EarlyTech = "Pulsar4x.Scenario.EarlyTech";
    const string PlantId = "default-design-thermal-plant-5";
    const string BatteryId = "default-design-grid-battery-800t";
    const double PlantNameplate_kW = 5_000;
    const double BatteryStore_kJ = 400_000_000; // 800 t × 500 kJ/kg at battery-capacity tech 0
    const double WorkingStock_kg = 50_000;

    static Game Start()
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), EarlyTech);
        var catalog = GameLifecycle.BuildCatalog(store);
        var systems = catalog.Systems.Where(s => s.StartingBodies.Count > 0).ToList();
        var request = new NewGameRequest(paths, "United Earth Corp", "UEC", catalog.Species.First().Id, catalog.Colonies.First().Id,
            systems.First().Id, systems.First().StartingBodies.First().Id, systems.Select(s => s.Id).ToList(), 10, 12345678, 100_000_000, true, "", "");
        var result = GameLifecycle.CreateGameCore(store, request);
        Assert.That(result, Is.Not.Null, "CreateGameCore returned null");
        return result!.Value.game;
    }

    static Entity EarthHq(Game game) =>
        game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyPowerDB>())
            .Single(c => c.GetDataBlob<NameDB>().DefaultName == "Earth HQ");

    static double Potential_kW(ColonyPowerDB power)
    {
        double named = power.Consumers.Sum(c => c.Nameplate_kW > 0 ? c.Nameplate_kW : c.Draw_kW);
        return Math.Max(power.Demand_kW, named);
    }

    [Test]
    public void EarthHq_StartsWithTheFiveMegawattPlant_AndAn800tBank()
    {
        var colony = EarthHq(Start());
        var power = colony.GetDataBlob<ColonyPowerDB>();
        var plant = power.Plants.Single(p => p.Kind == ColonyPowerPlantKind.Fuel);
        var battery = power.Plants.Single(p => p.Kind == ColonyPowerPlantKind.Battery);

        Assert.That(plant.DesignId, Is.EqualTo(PlantId));
        Assert.That(plant.Nameplate_kW, Is.EqualTo(PlantNameplate_kW).Within(1e-6));
        Assert.That(power.Generation_kW, Is.EqualTo(PlantNameplate_kW).Within(1e-6));
        Assert.That(battery.DesignId, Is.EqualTo(BatteryId));
        Assert.That(power.StoreMax_kJ, Is.EqualTo(BatteryStore_kJ).Within(1));
        Assert.That(power.Stored_kJ, Is.EqualTo(power.StoreMax_kJ));

        // 730 days at the 5 MW nameplate, plus the 50,000 kg working stock.
        Assert.That(plant.FuelId, Is.EqualTo("hydrocarbons"));
        double reserveKg = plant.Nameplate_kW * plant.FuelKgPerKJ * 86_400 * ColonyPowerProcessor.FuelReserveDays;
        Assert.That(Math.Ceiling(reserveKg), Is.EqualTo(22_753_247));
        Assert.That(ColonyPowerProcessor.FuelAvailable_kg(colony, power, "hydrocarbons"),
            Is.EqualTo(Math.Ceiling(reserveKg) + WorkingStock_kg).Within(1e-3));
        Assert.That(ColonyPowerProcessor.FuelAvailable_kg(colony, power, "hydrocarbons"),
            Is.GreaterThanOrEqualTo(ColonyPowerProcessor.FuelReserveUnits(colony, "hydrocarbons")));
    }

    [Test]
    public void Day1Demand_IsUnderThePlant_AndFourteenDaysDoNotBrownOut()
    {
        var colony = EarthHq(Start());
        var power = colony.GetDataBlob<ColonyPowerDB>();
        double delivered = power.Generation_kW * power.GridEfficiency;
        Assert.That(power.Demand_kW, Is.LessThan(delivered),
            $"day-1 demand {power.Demand_kW:N1} kW must sit inside delivered {delivered:N1} kW");
        Assert.That(power.Demand_kW, Is.InRange(3_000, 4_000), "typical start demand is about 3.5 MW");

        for (int day = 0; day < 14; day++)
            ColonyPowerProcessor.RunDay(colony);

        Assert.That(power.Demand_kW, Is.LessThan(power.Generation_kW * power.GridEfficiency));
        Assert.That(power.BatteryDischarge_kW, Is.EqualTo(0).Within(1e-6), "normal demand never draws the bank");
        Assert.That(power.Stored_kJ, Is.EqualTo(power.StoreMax_kJ).Within(1e-3));
        Assert.That(power.TierSatisfaction.Values, Is.All.EqualTo(1.0).Within(1e-9));
    }

    [Test]
    public void FullPotential_ExceedsThePlant_AndDrainsTheBankInAFewDays()
    {
        var colony = EarthHq(Start());
        var power = colony.GetDataBlob<ColonyPowerDB>();
        double potential = Potential_kW(power);
        double delivered = power.Generation_kW * power.GridEfficiency;
        double deficit = potential - delivered;
        TestContext.Out.WriteLine(
            $"demand {power.Demand_kW:N1} kW, potential {potential:N1} kW, delivered {delivered:N1} kW, deficit {deficit:N1} kW");

        Assert.That(potential, Is.GreaterThan(delivered), "running every load at nameplate outstrips the 5 MW plant");
        Assert.That(power.MaxDischarge_kW, Is.GreaterThan(deficit), "the bank can cover the deficit until it empties");

        // RunDay always recalculates live demand, so this is the drain if every consumer
        // sat at nameplate (the Power tab's Potential) for the whole pass.
        double drainDays = power.StoreMax_kJ / deficit / 86_400;
        double surplus = delivered - power.Demand_kW;
        double rechargeDays = (power.StoreMax_kJ / power.ChargeEfficiency) / surplus / 86_400;
        TestContext.Out.WriteLine($"drain {drainDays:N2} days, recharge at normal demand {rechargeDays:N2} days");

        Assert.That(drainDays, Is.InRange(2.0, 14.0), "a few days to a couple of weeks of full-load deficit");
        Assert.That(surplus, Is.GreaterThan(0));
        Assert.That(rechargeDays, Is.InRange(2.0, 14.0));
    }
}
