using System;
using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Names;
using Pulsar4X.Technology;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Factions;
using Pulsar4X.Industry;

namespace Pulsar4X.Tests;

/// <summary>
/// Warp-start Earth HQ has the same starting installations as early-tech Earth HQ (one lab, two factories, a refinery,
/// a shipyard, three starter mines, five level-2 construction offices, a 250 kW spaceport), but it is a more developed
/// start: the plant is sized so normal operation is covered with a margin, not a deliberate squeeze.
/// 15 MW nameplate, 13.8 MW delivered after 8 % grid loss, covers every starting load at once (about 12.8 MW
/// at nameplate) with ~8 % margin, and the lines working with the offices idle with ~15 %. The 350 t bank (68.1 MWh at the start's battery level 2) and a
/// 730-day fissile reserve are kept in line with that plant. The Earth blocs still use the shared 75 MW plant.
/// </summary>
[TestFixture]
public class WarpTechPowerSizingTests
{
    const string WarpTechStart = "Pulsar4x.Scenario.WarpTechStart";
    const string PlantId = "default-design-fission-plant-15";
    const string BatteryId = "default-design-grid-battery-350t";
    const double PlantNameplate_kW = 15_000;
    const double BatteryStore_kJ = 245_000_000; // 350 t × 700 kJ/kg: battery-capacity level 2 since the two-tier warp change (24 Dec 2026)

    static Game Start()
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), WarpTechStart);
        var catalog = GameLifecycle.BuildCatalog(store);
        var systems = catalog.Systems.Where(s => s.StartingBodies.Count > 0).ToList();
        var request = new NewGameRequest(paths, "United Earth Corp", "UEC", catalog.Species.First().Id, catalog.Colonies.First().Id,
            systems.First().Id, systems.First().StartingBodies.First().Id, systems.Select(s => s.Id).ToList(), 10, 12345678, 100_000_000, true, "", "");
        var result = GameLifecycle.CreateGameCore(store, request);
        Assert.That(result, Is.Not.Null, "CreateGameCore returned null");
        return result!.Value.game;
    }

    static Entity Named(Game game, string name) =>
        game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyPowerDB>())
            .Single(c => (c.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == name);

    static double Potential_kW(ColonyPowerDB power)
    {
        double named = power.Consumers.Sum(c => c.Nameplate_kW > 0 ? c.Nameplate_kW : c.Draw_kW);
        return Math.Max(power.Demand_kW, named);
    }

    [Test]
    public void EarthHq_StartsWithTheFifteenMegawattPlant_AndA350tBank()
    {
        var colony = Named(Start(), "Earth HQ");
        if (!colony.TryGetDataBlob<ColonyPowerDB>(out var power)) throw new KeyNotFoundException(nameof(ColonyPowerDB));
        var plant = power.Plants.Single(p => p.Kind == ColonyPowerPlantKind.Fuel);
        var battery = power.Plants.Single(p => p.Kind == ColonyPowerPlantKind.Battery);

        Assert.That(plant.DesignId, Is.EqualTo(PlantId));
        Assert.That(plant.Nameplate_kW, Is.EqualTo(PlantNameplate_kW).Within(1e-6));
        Assert.That(power.Generation_kW, Is.EqualTo(PlantNameplate_kW).Within(1e-6));
        Assert.That(battery.DesignId, Is.EqualTo(BatteryId));
        Assert.That(power.StoreMax_kJ, Is.EqualTo(BatteryStore_kJ).Within(1));
        Assert.That(power.Stored_kJ, Is.EqualTo(power.StoreMax_kJ));

        Assert.That(plant.FuelId, Is.EqualTo("fissile-fuels"));
        long reserve = ColonyPowerProcessor.FuelReserveUnits(colony, "fissile-fuels");
        Assert.That(ColonyPowerProcessor.FuelAvailable_kg(colony, power, "fissile-fuels"),
            Is.GreaterThanOrEqualTo(reserve), "730 days at the 15 MW nameplate, the 730-day reserve with no spare to trade");
        Assert.That(ColonyPowerProcessor.FuelAvailable_kg(colony, power, "fissile-fuels"), Is.EqualTo(72).Within(1e-3));
    }

    [Test]
    public void Day1Demand_AndFullPotential_SitInsideThePlant()
    {
        var colony = Named(Start(), "Earth HQ");
        if (!colony.TryGetDataBlob<ColonyPowerDB>(out var power)) throw new KeyNotFoundException(nameof(ColonyPowerDB));
        double delivered = power.Generation_kW * power.GridEfficiency;
        Assert.That(delivered, Is.EqualTo(13_800).Within(1e-6));
        Assert.That(power.Demand_kW, Is.LessThan(delivered));
        Assert.That(power.Demand_kW, Is.InRange(4_200, 4_800), "day-1 is the same shape as early-tech: mines, water works and farms on, lines and lab idle");

        double potential = Potential_kW(power);
        TestContext.Out.WriteLine($"demand {power.Demand_kW:N1} kW, potential {potential:N1} kW, delivered {delivered:N1} kW");
        Assert.That(potential, Is.LessThan(delivered), "no squeeze: every starting load at nameplate is covered");
        Assert.That(delivered - potential, Is.InRange(0.05 * delivered, 0.40 * delivered),
            "some margin (about 8 %) even with every load, the offices included, at nameplate");
    }

    [Test]
    public void EverythingWorking_IsCovered_WithASensibleMargin()
    {
        var (demand, delivered, _, research, industry) = Case(
            "default-design-factory-site", "default-design-refinery-site", "default-design-shipyard");
        // About 11,690 kW, with some 640 kW of water works, farms, treatment and air (tiered water).
        Assert.That(demand, Is.InRange(11_400, 12_000), "lab + both factories + refinery + yard + working mines + idle offices + sensors");
        Assert.That(demand, Is.LessThan(delivered));
        Assert.That(delivered - demand, Is.InRange(0.12 * delivered, 0.40 * delivered), "about 15 %");
        Assert.That(research, Is.EqualTo(1).Within(1e-9));
        Assert.That(industry, Is.EqualTo(1).Within(1e-9));
    }

    [Test]
    public void PrefabSpaceportCrate_MatchesTheSiteSpaceport_AndCeresAndMarsKeepTheirPlants()
    {
        var game = Start();
        var earth = Named(game, "Earth HQ");
        var ceres = Named(game, "Ceres Depot");
        var mars = Named(game, "Mars HQ");
        if (!game.Factions[earth.FactionOwnerID].TryGetDataBlob<FactionInfoDB>(out var faction)) throw new KeyNotFoundException(nameof(FactionInfoDB));

        Assert.That(faction.ComponentDesigns["default-design-planetary-spaceport-crate"].GetAttribute<PowerConsumerAtb>().Draw_kW,
            Is.EqualTo(250).Within(1e-6), "25 kW per kg/s at the default 10 kg/s, in line with the 250 kW site spaceport");
        if (!earth.TryGetDataBlob<ColonyPowerDB>(out var colonyPowerDB)) throw new KeyNotFoundException(nameof(ColonyPowerDB));
        Assert.That(colonyPowerDB.Consumers.Single(c => c.DesignId == "default-design-spaceport").Nameplate_kW,
            Is.EqualTo(250).Within(1e-6));

        if (!ceres.TryGetDataBlob<ColonyPowerDB>(out var ceresPower)) throw new KeyNotFoundException(nameof(ColonyPowerDB));
        var plant = ceresPower.Plants.Single(p => p.Kind == ColonyPowerPlantKind.Fuel);
        Assert.That(plant.DesignId, Is.EqualTo("default-design-fission-plant-5"));
        Assert.That(plant.Nameplate_kW, Is.EqualTo(5_000).Within(1e-6));
        Assert.That(ceresPower.Consumers.Single(c => c.DesignId == "default-design-planetary-spaceport-crate").Nameplate_kW,
            Is.EqualTo(250).Within(1e-6));
        Assert.That(ceresPower.Demand_kW, Is.LessThan(ceresPower.Generation_kW * ceresPower.GridEfficiency));

        if (!mars.TryGetDataBlob<ColonyPowerDB>(out var marsPower)) throw new KeyNotFoundException(nameof(ColonyPowerDB));
        var marsPlant = marsPower.Plants.Single(p => p.Kind == ColonyPowerPlantKind.Fuel);
        Assert.That(marsPlant.DesignId, Is.EqualTo("default-design-fission-plant-4"));
        Assert.That(marsPlant.Nameplate_kW, Is.EqualTo(4_000).Within(1e-6), "the new mine draws no longer fit on 2 MW");
        Assert.That(marsPower.Demand_kW, Is.LessThan(marsPower.Generation_kW * marsPower.GridEfficiency));
    }

    [Test]
    public void EarthBlocs_StillUseTheSeventyFiveMegawattPlant()
    {
        var game = Start();
        foreach (var name in new[] { "Americas Compact", "Sino-Pacific Coalition", "Euro Consortium" })
        {
            if (!Named(game, name).TryGetDataBlob<ColonyPowerDB>(out var colonyPowerDB)) throw new KeyNotFoundException(nameof(ColonyPowerDB));
            var plant = colonyPowerDB.Plants.Single(p => p.Kind == ColonyPowerPlantKind.Fuel);
            Assert.That(plant.DesignId, Is.EqualTo("default-design-fission-plant-75"), name);
            Assert.That(plant.Nameplate_kW, Is.EqualTo(75_000).Within(1e-6), name);
        }
    }

    static (Entity lab, ResearcherDB researcher) Lab(Game game, Entity colony)
    {
        var lab = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ResearcherDB>())
            .Single(l => l.FactionOwnerID == colony.FactionOwnerID);
        if (!lab.TryGetDataBlob<ResearcherDB>(out var researcherDB)) throw new KeyNotFoundException(nameof(ResearcherDB));
        return (lab, researcherDB);
    }

    static void StartResearching(Entity lab, ResearcherDB researcher)
    {
        ResearchProcessor.AssignTech(researcher, "tech-electromagnetic-sensors");
        ColonyPowerProcessor.RefreshLab(lab);
    }

    static void RunLine(Game game, Entity colony, string designId, int count = int.MaxValue)
    {
        if (!game.Factions[colony.FactionOwnerID].TryGetDataBlob<FactionInfoDB>(out var faction)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        if (!colony.TryGetDataBlob<IndustryAbilityDB>(out var industry)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
        if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var instances)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        var lines = industry.ProductionLines
            .Where(l => instances.AllComponents.TryGetValue(l.Key, out var c) && c.Design.UniqueID == designId).Select(l => l.Value).ToList();
        Assert.That(lines, Is.Not.Empty, designId);
        foreach (var line in lines.Take(count))
        {
            var types = line.IndustryTypeRates.Keys.ToHashSet();
            var item = faction.IndustryDesigns.Values.First(d => types.Contains(d.IndustryTypeID) && faction.Data.EnergyPerPoint(d.IndustryTypeID) > 0);
            var job = new IndustryJob(faction, item.UniqueID);
            job.InitialiseJob(5, false);
            line.Jobs.Add(job);
        }
    }

    static (double demand, double delivered, double bankDays, double research, double industry) Case(params string[] running)
    {
        var game = Start();
        var colony = Named(game, "Earth HQ");
        if (!colony.TryGetDataBlob<ColonyPowerDB>(out var power)) throw new KeyNotFoundException(nameof(ColonyPowerDB));
        var (lab, researcher) = Lab(game, colony);
        StartResearching(lab, researcher);
        foreach (var line in running)
            RunLine(game, colony, line);
        ColonyPowerProcessor.Recalc(colony);
        double demand = power.Demand_kW, delivered = power.Generation_kW * power.GridEfficiency;
        double deficit = demand - delivered;
        double bankDays = deficit > 0 ? power.StoreMax_kJ / deficit / 86_400 : double.PositiveInfinity;
        power.Stored_kJ = 0;
        ColonyPowerProcessor.RunDay(colony);
        double research = ColonyPowerProcessor.Satisfaction(colony, PowerTier.Research);
        double industry = ColonyPowerProcessor.Satisfaction(colony, PowerTier.Industry);
        TestContext.Out.WriteLine(
            $"[{string.Join("+", running.Select(r => r.Replace("default-design-", "").Replace("-site", "")))}] demand {demand:N0} kW, delivered {delivered:N0} kW, " +
            $"bank {bankDays:N1} d, research {research:P0}, industry {industry:P0}");
        return (demand, delivered, bankDays, research, industry);
    }
}
