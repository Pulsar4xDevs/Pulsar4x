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
using Pulsar4X.Colonies;

namespace Pulsar4X.Tests;

/// <summary>
/// Early-tech Earth HQ's starter thermal plant is a 7 MW design (not the shared 75 MW plant the Earth blocs and
/// NPC kits still use), 6.44 MW delivered after 8 % grid loss. Since 30 Dec 2026 it has a second factory, level-2
/// construction offices and a 280,000 m² solar farm, about 6 MW by day (5.56 MW delivered). By day the two together
/// give about 12 MW, which covers every starting line; by night the thermal plant is all there is. The bank is drawn
/// before the fuel plant and only recharges from solar left over after the demand, which there is none of once the lab
/// works, so it is empty within two days.
/// A working lab (1.5 MW) is covered round the clock; a lab beside one factory is short by night; a lab beside both
/// factories or the refinery stops by night, and the shortfall lands on research first. A squeeze is intended: the
/// player decides what to run, or builds more power. See docs/agent-notes.md ("Early Tech Earth's plant has 4 kW to spare").
/// </summary>
[TestFixture]
public class EarlyTechPowerSizingTests
{
    const string EarlyTech = "Pulsar4x.Scenario.EarlyTech";
    const string PlantId = "default-design-thermal-plant-7";
    const string SolarId = "default-design-solar-farm-6";
    const string BatteryId = "default-design-grid-battery-800t";
    const double PlantNameplate_kW = 7_000;
    const double BatteryStore_kJ = 400_000_000; // 800 t × 500 kJ/kg at battery-capacity tech 0
    const double WorkingStock_kg = 50_000;
    const double NightDelivered_kW = 6_440; // the thermal plant alone after 8 % grid loss
    const double Delivered_kW = 9_214; // the thermal plant and the solar farm's average
    const double DayDelivered_kW = 12_000; // the thermal plant and the solar farm's peak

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
            .Single(c => (c.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == "Earth HQ");

    static double Potential_kW(ColonyPowerDB power)
    {
        double named = power.Consumers.Sum(c => c.Nameplate_kW > 0 ? c.Nameplate_kW : c.Draw_kW);
        return Math.Max(power.Demand_kW, named);
    }

    [Test]
    public void EarthHq_StartsWithTheSevenMegawattPlant_AndAn800tBank()
    {
        var colony = EarthHq(Start());
        if (!colony.TryGetDataBlob<ColonyPowerDB>(out var power)) throw new KeyNotFoundException(nameof(ColonyPowerDB));
        var plant = power.Plants.Single(p => p.Kind == ColonyPowerPlantKind.Fuel);
        var battery = power.Plants.Single(p => p.Kind == ColonyPowerPlantKind.Battery);

        Assert.That(plant.DesignId, Is.EqualTo(PlantId));
        Assert.That(plant.Nameplate_kW, Is.EqualTo(PlantNameplate_kW).Within(1e-6));
        var solar = power.Plants.Single(p => p.Kind == ColonyPowerPlantKind.Solar);
        Assert.That(solar.DesignId, Is.EqualTo(SolarId));
        Assert.That(power.SolarPeak_kW, Is.InRange(5_900, 6_200), "280,000 m² of panels on Earth, about 6 MW by day");
        Assert.That(solar.Output_kW, Is.EqualTo(power.SolarPeak_kW * power.SunlitShare).Within(1e-6));
        Assert.That(power.Generation_kW, Is.EqualTo(PlantNameplate_kW + solar.Output_kW).Within(1e-6));
        Assert.That(battery.DesignId, Is.EqualTo(BatteryId));
        Assert.That(power.StoreMax_kJ, Is.EqualTo(BatteryStore_kJ).Within(1));
        Assert.That(power.Stored_kJ, Is.EqualTo(power.StoreMax_kJ));

        // 730 days at the 7 MW nameplate, plus the 50,000 kg working stock.
        Assert.That(plant.FuelId, Is.EqualTo("hydrocarbons"));
        double reserveKg = plant.Nameplate_kW * plant.FuelKgPerKJ * 86_400 * ColonyPowerProcessor.FuelReserveDays;
        Assert.That(Math.Ceiling(reserveKg), Is.EqualTo(31_854_546));
        Assert.That(ColonyPowerProcessor.FuelAvailable_kg(colony, power, "hydrocarbons"),
            Is.EqualTo(Math.Ceiling(reserveKg) + WorkingStock_kg).Within(1e-3));
        Assert.That(ColonyPowerProcessor.FuelAvailable_kg(colony, power, "hydrocarbons"),
            Is.GreaterThanOrEqualTo(ColonyPowerProcessor.FuelReserveUnits(colony, "hydrocarbons")));
    }

    [Test]
    public void Day1Demand_IsUnderThePlant_AndFourteenDaysDoNotBrownOut()
    {
        var colony = EarthHq(Start());
        if (!colony.TryGetDataBlob<ColonyPowerDB>(out var power)) throw new KeyNotFoundException(nameof(ColonyPowerDB));
        double delivered = power.Generation_kW * power.GridEfficiency;
        Assert.That(power.Demand_kW, Is.LessThan(delivered),
            $"day-1 demand {power.Demand_kW:N1} kW must sit inside delivered {delivered:N1} kW");
        Assert.That(power.Demand_kW, Is.InRange(4_250, 4_650), "typical start demand is about 4.4 MW: the base loads with water and farms, working mines, idle lines and an idle lab");

        for (int day = 0; day < 14; day++)
            ColonyPowerProcessor.RunDay(colony);

        Assert.That(power.Demand_kW, Is.LessThan(power.Generation_kW * power.GridEfficiency));
        // Since 28 Dec 2026 the bank covers the demand before the fuel plant runs and fuel never recharges it,
        // and the solar farm's spare by day is far less than the night takes, so the bank is drawn down; the fuel plant
        // takes over once it is empty, with no brown-out.
        Assert.That(power.Stored_kJ, Is.LessThan(power.StoreMax_kJ));
        Assert.That(power.TierSatisfaction.Values, Is.All.EqualTo(1.0).Within(1e-9));
    }

    [Test]
    public void FullPotential_ExceedsThePlant_AndDrainsTheBankInAFewDays()
    {
        var colony = EarthHq(Start());
        if (!colony.TryGetDataBlob<ColonyPowerDB>(out var power)) throw new KeyNotFoundException(nameof(ColonyPowerDB));
        double potential = Potential_kW(power);
        double delivered = power.Generation_kW * power.GridEfficiency;
        double deficit = potential - delivered;
        TestContext.Out.WriteLine(
            $"demand {power.Demand_kW:N1} kW, potential {potential:N1} kW, delivered {delivered:N1} kW, deficit {deficit:N1} kW");

        Assert.That(potential, Is.GreaterThan(delivered), "running every load at nameplate outstrips the 7 MW plant and the solar farm");
        Assert.That(power.MaxDischarge_kW, Is.GreaterThan(deficit), "the bank can cover the deficit until it empties");

        // RunDay always recalculates live demand, so this is the drain if every consumer
        // sat at nameplate (the Power tab's Potential) for the whole pass.
        double drainDays = power.StoreMax_kJ / deficit / 86_400;
        double surplus = delivered - power.Demand_kW;
        double rechargeDays = (power.StoreMax_kJ / power.ChargeEfficiency) / surplus / 86_400;
        TestContext.Out.WriteLine($"drain {drainDays:N2} days, recharge at normal demand {rechargeDays:N2} days");

        Assert.That(drainDays, Is.InRange(1.1, 1.6), "a little over a day of everything-at-nameplate on the day's average: about 1.3 days");
        Assert.That(surplus, Is.GreaterThan(0));
        Assert.That(rechargeDays, Is.InRange(0.9, 14.0), "on the day's average the surplus would refill the bank in about a day");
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

    /// <summary>Queue a job on each production line of a design (or only the first <paramref name="count"/>) so that it is running: the line draws its installed load.</summary>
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

    /// <summary>One row of the brownout table. Shares are with the bank empty: over a whole day, by day and by night.</summary>
    record Row(double Demand, double Delivered, double Research, double Industry, double Mining,
        double DayResearch, double NightResearch, double NightIndustry, double NightMining);

    /// <summary>
    /// The lab researching, plus the named lines running (the others idle), and the other base loads on.
    /// </summary>
    static Row Case(params string[] running)
    {
        var game = Start();
        var colony = EarthHq(game);
        if (!colony.TryGetDataBlob<ColonyPowerDB>(out var power)) throw new KeyNotFoundException(nameof(ColonyPowerDB));
        if (!colony.TryGetDataBlob<ColonyInfoDB>(out var info)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        var (lab, researcher) = Lab(game, colony);
        StartResearching(lab, researcher);
        foreach (var line in running)
            if (line == OneFactory)
                RunLine(game, colony, Factory, 1);
            else
                RunLine(game, colony, line);
        ColonyPowerProcessor.Recalc(colony);
        double demand = power.Demand_kW, delivered = power.Generation_kW * power.GridEfficiency;
        double Share(PowerTier tier) => ColonyPowerProcessor.Satisfaction(colony, tier);
        power.Stored_kJ = 0;
        ColonyPowerProcessor.RunDay(colony);
        double research = Share(PowerTier.Research), industry = Share(PowerTier.Industry), mining = Share(PowerTier.Mining);

        // The game starts in the night; half a turn round the planet it is day.
        Assert.That(power.SunUp, Is.False, "the start is in the night");
        power.Stored_kJ = 0;
        ColonyPowerProcessor.RunDay(colony, 3_600);
        double nightResearch = Share(PowerTier.Research), nightIndustry = Share(PowerTier.Industry), nightMining = Share(PowerTier.Mining);
        info.SiteLongitudeDeg = (info.SiteLongitudeDeg ?? 0) + 180;
        power.Stored_kJ = 0;
        ColonyPowerProcessor.RunDay(colony, 3_600);
        Assert.That(power.SunUp, Is.True);
        double dayResearch = Share(PowerTier.Research);
        Assert.That(power.Demand_kW, Is.EqualTo(demand).Within(1e-6));

        TestContext.Out.WriteLine(
            $"[{string.Join("+", running.Select(r => r.Replace("default-design-", "").Replace("-site", "")).DefaultIfEmpty("none"))}] demand {demand:N0} kW, delivered {delivered:N0} kW, " +
            $"research {research:P0} (day {dayResearch:P0}, night {nightResearch:P0}), industry {industry:P0} (night {nightIndustry:P0}), mining {mining:P0} (night {nightMining:P0})");
        return new Row(demand, delivered, research, industry, mining, dayResearch, nightResearch, nightIndustry, nightMining);
    }

    /// <summary>What research gets from <paramref name="supply"/> kW, being served last.</summary>
    static double ResearchShare(double demand, double supply) => Math.Clamp((1_500 - Math.Max(0, demand - supply)) / 1_500, 0, 1);

    const string Factory = "default-design-factory-site", Refinery = "default-design-refinery-site", Yard = "default-design-shipyard";
    /// <summary>For <see cref="Case"/>: only one of the two factories.</summary>
    const string OneFactory = "default-design-one-factory-site";

    [Test]
    public void LabOnly_IsCovered_WithAWideMargin()
    {
        var row = Case();
        Assert.That(row.Demand, Is.InRange(5_450, 5_850), "base ~2.6 MW + idle lines 1.5 MW + a working lab 1.5 MW");
        Assert.That(row.Delivered, Is.EqualTo(Delivered_kW).Within(20));
        Assert.That(row.Delivered - row.Demand, Is.GreaterThan(3_000));
        Assert.That(row.Demand, Is.LessThan(NightDelivered_kW), "covered by night too");
        Assert.That(row.Research, Is.EqualTo(1).Within(1e-9));
        Assert.That(row.Industry, Is.EqualTo(1).Within(1e-9));
        Assert.That(row.Mining, Is.EqualTo(1).Within(1e-9));
    }

    [Test]
    public void LabAndOneFactory_AreCoveredByDay_ButShortByNight()
    {
        var row = Case(OneFactory);
        Assert.That(row.Demand, Is.InRange(6_650, 7_050), "lab 1.5 + one factory 1.5 + other factory idle 0.3 + refinery idle 0.6 + yard idle 0.3 + base ~2.6 MW");
        Assert.That(row.Demand, Is.GreaterThan(NightDelivered_kW), "more than the thermal plant gives by night");
        Assert.That(row.DayResearch, Is.EqualTo(1).Within(1e-9));
        Assert.That(row.NightResearch, Is.EqualTo(ResearchShare(row.Demand, NightDelivered_kW)).Within(0.01), "the night's deficit comes off research alone");
        Assert.That(row.Research, Is.InRange(0.80, 0.95), "about 87 % research over the day");
        Assert.That(row.Industry, Is.EqualTo(1).Within(1e-9));
        Assert.That(row.Mining, Is.EqualTo(1).Within(1e-9));
    }

    [Test]
    public void LabAndBothFactories_AreCoveredByDay_ResearchStopsByNight()
    {
        var row = Case(Factory);
        Assert.That(row.Demand, Is.InRange(7_850, 8_250), "lab 1.5 + two factories 3 + refinery idle 0.6 + yard idle 0.3 + base ~2.6 MW");
        Assert.That(row.DayResearch, Is.EqualTo(1).Within(1e-9));
        Assert.That(row.NightResearch, Is.EqualTo(0).Within(1e-9), "the night's deficit is more than the whole lab");
        Assert.That(row.Research, Is.InRange(0.48, 0.52), "half the day");
        Assert.That(row.Industry, Is.EqualTo(1).Within(1e-9), "industry is served in full while research is short");
        Assert.That(row.NightMining, Is.InRange(0.85, 0.92), "mining gives the rest of the night's deficit");
    }

    [Test]
    public void LabAndRefinery_AreCoveredByDay_ResearchStopsByNight()
    {
        var row = Case(Refinery);
        Assert.That(row.Demand, Is.InRange(7_850, 8_250), "lab 1.5 + refinery 3 + factories idle 0.6 + yard idle 0.3 + base ~2.6 MW");
        Assert.That(row.DayResearch, Is.EqualTo(1).Within(1e-9));
        Assert.That(row.NightResearch, Is.EqualTo(0).Within(1e-9));
        Assert.That(row.Research, Is.InRange(0.48, 0.52), "half the day");
        Assert.That(row.Industry, Is.EqualTo(1).Within(1e-9), "industry is served in full while research is short");
        Assert.That(row.NightMining, Is.InRange(0.85, 0.92));
    }

    [Test]
    public void LabFactoriesAndRefinery_AreCoveredByDay_IndustryIsShortByNight()
    {
        var row = Case(Factory, Refinery);
        Assert.That(row.Demand, Is.InRange(10_250, 10_650));
        Assert.That(row.Demand, Is.GreaterThan(row.Delivered), "more than the day's average");
        Assert.That(row.DayResearch, Is.EqualTo(1).Within(1e-9));
        Assert.That(row.NightResearch, Is.EqualTo(0).Within(1e-9));
        Assert.That(row.NightMining, Is.EqualTo(0).Within(1e-9));
        Assert.That(row.NightIndustry, Is.LessThan(1));
        Assert.That(row.Industry, Is.InRange(0.84, 0.92), "about 88 % industry over the day");
    }

    [Test]
    public void EverythingWorking_IsJustCoveredByDay_AndDeepBrownoutByNight()
    {
        var row = Case(Factory, Refinery, Yard);
        Assert.That(row.Demand, Is.InRange(11_450, 11_850));
        Assert.That(row.Demand, Is.LessThan(DayDelivered_kW));
        Assert.That(row.Demand - row.Delivered, Is.GreaterThan(2_000));
        Assert.That(row.DayResearch, Is.EqualTo(1).Within(1e-9));
        Assert.That(row.NightResearch, Is.EqualTo(0).Within(1e-9));
        Assert.That(row.NightMining, Is.EqualTo(0).Within(1e-9));
        Assert.That(row.NightIndustry, Is.InRange(0.60, 0.72));
        Assert.That(row.Industry, Is.InRange(0.80, 0.87), "about 83 % industry over the day");
    }

    [Test]
    public void FromANormalStart_TheBankRunsOutWithinTwoDays_AndTheNightsGoShort()
    {
        var game = Start();
        var colony = EarthHq(game);
        if (!colony.TryGetDataBlob<ColonyPowerDB>(out var power)) throw new KeyNotFoundException(nameof(ColonyPowerDB));
        var (lab, researcher) = Lab(game, colony);
        StartResearching(lab, researcher);
        RunLine(game, colony, Factory, 1);
        ColonyPowerProcessor.RunDay(colony);
        Assert.That(ColonyPowerProcessor.Satisfaction(colony, PowerTier.Research), Is.EqualTo(1).Within(1e-9), "the bank carries the first day");
        for (int day = 2; day <= 4; day++)
            ColonyPowerProcessor.RunDay(colony);
        Assert.That(power.Stored_kJ, Is.EqualTo(0).Within(1));
        Assert.That(power.BatteryCharge_kW, Is.EqualTo(0).Within(1e-9), "no solar is left over to charge with");
        Assert.That(ColonyPowerProcessor.Satisfaction(colony, PowerTier.Research), Is.InRange(0.80, 0.95));
    }

    [Test]
    public void LabDraw_ScalesWithItsFunding_WhileWorking_AndNotWhenIdle()
    {
        var game = Start();
        var colony = EarthHq(game);
        if (!colony.TryGetDataBlob<ColonyPowerDB>(out var power)) throw new KeyNotFoundException(nameof(ColonyPowerDB));
        var (lab, researcher) = Lab(game, colony);
        var line = () => power.Consumers.Single(c => c.Tier == PowerTier.Research);

        // No project: 20 % of the nameplate whatever the funding.
        foreach (byte level in new byte[] { 1, 3, 5 })
        {
            researcher.FundingLevel = level;
            ColonyPowerProcessor.RefreshLab(lab);
            Assert.That(line().Draw_kW, Is.EqualTo(0.2 * 1_500).Within(1e-6), $"idle at funding {level}");
        }

        // Researching: 1, 1.5, 2, 2.5, 3 times the nameplate for funding 1..5 (half the lab scales with the points bought).
        ResearchProcessor.AssignTech(researcher, "tech-electromagnetic-sensors");
        double[] expected = { 1_500, 2_250, 3_000, 3_750, 4_500 };
        for (byte level = 1; level <= 5; level++)
        {
            researcher.FundingLevel = level;
            ColonyPowerProcessor.RefreshLab(lab);
            Assert.That(line().Draw_kW, Is.EqualTo(expected[level - 1]).Within(1e-6), $"working at funding {level}");
            Assert.That(line().Nameplate_kW, Is.EqualTo(expected[level - 1]).Within(1e-6), $"nameplate at funding {level}");
            Assert.That(ColonyPowerProcessor.LabFundingDrawFactor(level), Is.EqualTo(expected[level - 1] / 1_500).Within(1e-12));
        }

        // Unfunded: the lab is idle again.
        researcher.FundingLevel = 0;
        ColonyPowerProcessor.RefreshLab(lab);
        Assert.That(line().Draw_kW, Is.EqualTo(0.2 * 1_500).Within(1e-6), "no funding is idle");

        // Power per research point falls as funding rises: the extra money buys the points, not a proportional grid bill.
        for (byte level = 2; level <= 5; level++)
            Assert.That(ColonyPowerProcessor.LabFundingDrawFactor(level) / ResearchProcessor.GetFundingPointModifier(level),
                Is.LessThan(ColonyPowerProcessor.LabFundingDrawFactor((byte)(level - 1)) / ResearchProcessor.GetFundingPointModifier((byte)(level - 1))));
    }

    [Test]
    public void StartingLines_AreSizedAsTheBriefSays_AndIdleAtAFifth()
    {
        var game = Start();
        var colony = EarthHq(game);
        if (!colony.TryGetDataBlob<ColonyPowerDB>(out var power)) throw new KeyNotFoundException(nameof(ColonyPowerDB));
        double Working(string designId) => power.Consumers.Single(c => c.DesignId == designId).Nameplate_kW;
        double Idle(string designId) => power.Consumers.Single(c => c.DesignId == designId).Draw_kW;

        Assert.That(Working("default-design-research-lab"), Is.EqualTo(1_500).Within(1e-6));
        Assert.That(Working(Factory), Is.EqualTo(2 * 1_500).Within(1e-6), "two factories since 30 Dec 2026, 1.5 MW each");
        Assert.That(Working(Refinery), Is.EqualTo(3_000).Within(1e-6), "twice the factory");
        Assert.That(Working(Yard), Is.EqualTo(1_500).Within(1e-6), "in line with the factory");
        Assert.That(Working("default-design-spaceport"), Is.EqualTo(250).Within(1e-6));
        foreach (var id in new[] { "default-design-start-iron-mine", "default-design-start-aluminium-mine", "default-design-start-copper-mine" })
            Assert.That(Working(id), Is.EqualTo(4500 * 1.25 * 1.0 / 24 * Math.Pow(0.2, -0.15)).Within(1e-6), id + " is 4,500 kg/day plus 1,125 kg/day regolith at 1 kWh/kg");
        Assert.That(Working("default-design-local-construction-site-2"), Is.EqualTo(5 * 2 * 8 * 360 / 24.0 * Math.Pow(2, -0.15)).Within(1e-6), "five level-2 site offices, about 216 kW each");
        foreach (var id in new[] { "default-design-research-lab", Factory, Refinery, Yard, "default-design-local-construction-site-2" })
            Assert.That(Idle(id), Is.EqualTo(0.2 * Working(id)).Within(1e-6), id + " idles at 20 %");
        foreach (var id in new[] { "default-design-start-iron-mine", "default-design-start-aluminium-mine", "default-design-start-copper-mine" })
            Assert.That(Idle(id), Is.EqualTo(Working(id)).Within(1e-6), id + " is working at the start (deposits and room)");
    }
}
