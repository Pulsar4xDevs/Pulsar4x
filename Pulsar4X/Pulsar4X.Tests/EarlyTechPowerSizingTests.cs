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
/// Early-tech Earth HQ's starter thermal plant is a 7 MW design (not the shared 75 MW plant the Earth blocs and
/// NPC kits still use), 6.44 MW delivered after 8 % grid loss. Since 30 Dec 2026 it has a second factory, level-2
/// construction offices and a 70,000 m² solar farm (about 1.5 MW by day, 0.75 MW on average). The daily pass runs day
/// and night apart, so by night the thermal plant is all there is. The bank is drawn before the fuel plant and only
/// recharges from solar left over after the demand, which this farm never has, so it is empty within a day.
/// A working lab (1.5 MW) is covered; a lab beside one factory is short by night; a lab beside both factories or the
/// refinery browns out, and the shortfall lands on research first. A squeeze is intended: the player decides what to
/// run, or builds more power. See docs/agent-notes.md ("Early Tech Earth's plant has 4 kW to spare").
/// </summary>
[TestFixture]
public class EarlyTechPowerSizingTests
{
    const string EarlyTech = "Pulsar4x.Scenario.EarlyTech";
    const string PlantId = "default-design-thermal-plant-7";
    const string SolarId = "default-design-solar-farm-small";
    const string BatteryId = "default-design-grid-battery-800t";
    const double PlantNameplate_kW = 7_000;
    const double BatteryStore_kJ = 400_000_000; // 800 t × 500 kJ/kg at battery-capacity tech 0
    const double WorkingStock_kg = 50_000;
    const double NightDelivered_kW = 6_440; // the thermal plant alone after 8 % grid loss
    const double Delivered_kW = 7_134; // the thermal plant and the solar farm's average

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
        Assert.That(power.SolarPeak_kW, Is.InRange(1_450, 1_575), "70,000 m² of panels on Earth");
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
        // and the solar farm gives less than the demand, so the bank is drawn down; the fuel plant takes over once it is
        // empty, with no brown-out.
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

        Assert.That(drainDays, Is.InRange(0.7, 1.2), "most of a day of everything-at-nameplate: about 0.8 days");
        Assert.That(surplus, Is.GreaterThan(0));
        Assert.That(rechargeDays, Is.InRange(1.0, 14.0), "the bank refills in a couple of days once the lines go idle");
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

    /// <summary>
    /// One row of the brownout table: the lab researching, plus the named lines running (the others idle), and the other
    /// base loads on. Returns demand, delivered, days the bank lasts, and the research and industry share with the bank empty.
    /// </summary>
    static (double demand, double delivered, double bankDays, double research, double industry, double expectedResearch) Case(params string[] running)
    {
        var game = Start();
        var colony = EarthHq(game);
        if (!colony.TryGetDataBlob<ColonyPowerDB>(out var power)) throw new KeyNotFoundException(nameof(ColonyPowerDB));
        var (lab, researcher) = Lab(game, colony);
        StartResearching(lab, researcher);
        foreach (var line in running)
            if (line == OneFactory)
                RunLine(game, colony, Factory, 1);
            else
                RunLine(game, colony, line);
        ColonyPowerProcessor.Recalc(colony);
        double demand = power.Demand_kW, delivered = power.Generation_kW * power.GridEfficiency;
        double deficit = demand - delivered;
        double bankDays = deficit > 0 ? power.StoreMax_kJ / deficit / 86_400 : double.PositiveInfinity;
        // With the bank empty, the night has the thermal plant alone and the day the solar farm's peak on top.
        double Share(double supply) => Math.Clamp((1_500 - Math.Max(0, demand - supply)) / 1_500, 0, 1);
        double expectedResearch = power.SunlitShare * Share(NightDelivered_kW + power.SolarPeak_kW * power.GridEfficiency)
            + (1 - power.SunlitShare) * Share(NightDelivered_kW);
        power.Stored_kJ = 0;
        ColonyPowerProcessor.RunDay(colony);
        double research = ColonyPowerProcessor.Satisfaction(colony, PowerTier.Research);
        double industry = ColonyPowerProcessor.Satisfaction(colony, PowerTier.Industry);
        TestContext.Out.WriteLine(
            $"[{string.Join("+", running.Select(r => r.Replace("default-design-", "").Replace("-site", "")).DefaultIfEmpty("none"))}] demand {demand:N0} kW, delivered {delivered:N0} kW, " +
            $"bank {bankDays:N1} d, research {research:P0}, industry {industry:P0}");
        return (demand, delivered, bankDays, research, industry, expectedResearch);
    }

    const string Factory = "default-design-factory-site", Refinery = "default-design-refinery-site", Yard = "default-design-shipyard";
    /// <summary>For <see cref="Case"/>: only one of the two factories.</summary>
    const string OneFactory = "default-design-one-factory-site";

    [Test]
    public void LabOnly_IsCovered_WithAWideMargin()
    {
        var (demand, delivered, _, research, industry, _) = Case();
        Assert.That(demand, Is.InRange(5_450, 5_850), "base ~2.6 MW + idle lines 1.5 MW + a working lab 1.5 MW");
        Assert.That(delivered, Is.EqualTo(Delivered_kW).Within(10));
        Assert.That(delivered - demand, Is.GreaterThan(1_000));
        Assert.That(demand, Is.LessThan(NightDelivered_kW), "covered by night too");
        Assert.That(research, Is.EqualTo(1).Within(1e-9));
        Assert.That(industry, Is.EqualTo(1).Within(1e-9));
    }

    [Test]
    public void LabAndOneFactory_AreCoveredOnAverage_ButShortByNight()
    {
        var (demand, delivered, _, research, industry, expected) = Case(OneFactory);
        Assert.That(demand, Is.InRange(6_650, 7_050), "lab 1.5 + one factory 1.5 + other factory idle 0.3 + refinery idle 0.6 + yard idle 0.3 + base ~2.6 MW");
        Assert.That(delivered, Is.GreaterThanOrEqualTo(demand), "covered on the day's average");
        Assert.That(demand, Is.GreaterThan(NightDelivered_kW), "but more than the thermal plant gives by night");
        Assert.That(research, Is.EqualTo(expected).Within(0.01), "the night's deficit comes off research alone");
        Assert.That(research, Is.InRange(0.80, 0.95), "about 87 % research");
        Assert.That(industry, Is.EqualTo(1).Within(1e-9));
    }

    [Test]
    public void LabAndBothFactories_BrownOut_ResearchTakesTheShortfall()
    {
        var (demand, delivered, bankDays, research, industry, expected) = Case(Factory);
        Assert.That(demand, Is.InRange(7_850, 8_250), "lab 1.5 + two factories 3 + refinery idle 0.6 + yard idle 0.3 + base ~2.6 MW");
        Assert.That(demand, Is.GreaterThan(delivered));
        Assert.That(bankDays, Is.InRange(4.0, 6.5));
        Assert.That(research, Is.EqualTo(expected).Within(0.01));
        Assert.That(research, Is.InRange(0.35, 0.50), "about 43 % research");
        Assert.That(industry, Is.EqualTo(1).Within(1e-9), "industry is served in full while research is short");
    }

    [Test]
    public void LabAndRefinery_BrownOut_ResearchTakesTheShortfall_AndTheBankLastsAboutFiveDays()
    {
        var (demand, delivered, bankDays, research, industry, expected) = Case(Refinery);
        Assert.That(demand, Is.InRange(7_850, 8_250), "lab 1.5 + refinery 3 + factories idle 0.6 + yard idle 0.3 + base ~2.6 MW");
        Assert.That(demand, Is.GreaterThan(delivered), "intended brownout");
        Assert.That(bankDays, Is.InRange(4.0, 6.5), "the 800 t bank carries the 0.9 MW deficit for about five days");
        Assert.That(research, Is.EqualTo(expected).Within(0.01), "the deficit comes off research first, day and night apart");
        Assert.That(research, Is.InRange(0.35, 0.50), "about 43 % research");
        Assert.That(industry, Is.EqualTo(1).Within(1e-9), "industry is served in full while research is short");
    }

    [Test]
    public void LabFactoriesAndRefinery_StarveResearch_AndTrimIndustry()
    {
        var (demand, _, bankDays, research, industry, _) = Case(Factory, Refinery);
        Assert.That(demand, Is.InRange(10_250, 10_650));
        Assert.That(bankDays, Is.InRange(1.2, 1.7));
        Assert.That(research, Is.EqualTo(0).Within(1e-9), "the deficit is more than the whole lab even by day");
        Assert.That(industry, Is.InRange(0.82, 0.92), "industry is short too once mining has given all it can");
    }

    [Test]
    public void EverythingWorking_IsDeepBrownout_AndTheBankLastsAboutADay()
    {
        var (demand, delivered, bankDays, research, industry, _) = Case(Factory, Refinery, Yard);
        Assert.That(demand, Is.InRange(11_450, 11_850));
        Assert.That(demand - delivered, Is.GreaterThan(4_000));
        Assert.That(bankDays, Is.InRange(0.9, 1.2));
        Assert.That(research, Is.EqualTo(0).Within(1e-9));
        Assert.That(industry, Is.InRange(0.70, 0.80), "industry is short once the yard is on too");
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
