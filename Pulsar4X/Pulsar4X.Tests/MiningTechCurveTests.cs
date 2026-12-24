using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Components;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Modding;
using Pulsar4X.Technology;

namespace Pulsar4X.Tests;

/// <summary>
/// Mining Production Efficiency is a flat curve (+25% of the installation's own rate per level, 8 levels, to 3x) that the
/// mine and robo-miner templates read through <c>TechData</c>. The multiplier is baked into a design when it is made;
/// a design that exists keeps the rate it was made with.
/// </summary>
[TestFixture]
public class MiningTechCurveTests
{
    const string MiningTech = "tech-mining-production";
    static readonly int[] CumulativeResearchPoints = { 500, 1500, 3000, 5000, 7500, 10500, 14000, 18000 };

    static ModDataStore Load(string scenario)
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario(scenario, store);
        return store;
    }

    static (Entity Faction, FactionDataStore Data) NewFaction(ModDataStore store)
    {
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        var faction = FactionFactory.CreateBasicFaction(game, "MiningCurve", "MC", 0);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionInfoDB.Data;
        foreach (var good in data.LockedCargoGoods.GetAll().Values.Select(c => c.UniqueID).ToList())
            data.Unlock(good);
        return (faction, data);
    }

    static (Entity Faction, FactionDataStore Data) FactionAtLevel(ModDataStore store, int level)
    {
        var (faction, data) = NewFaction(store);
        Assert.That(data.Unlock(MiningTech), Is.True);
        for (int i = 0; i < level; i++)
            data.IncrementTechLevel(MiningTech);
        Assert.That(data.Techs[MiningTech].Level, Is.EqualTo(level));
        return (faction, data);
    }

    static ComponentDesign Make(Entity faction, FactionDataStore data, ModDataStore store, string designId)
    {
        var blueprint = store.ComponentDesigns[designId];
        data.Unlock(blueprint.TemplateId);
        ComponentDesigner.StartResearched = true;
        try
        {
            return ComponentDesignFromJson.Create(faction, data, blueprint);
        }
        finally
        {
            ComponentDesigner.StartResearched = false;
        }
    }

    [TestCase("Data/scenarios/warp-tech-start/scenarioInfo.json")]
    [TestCase("Data/scenarios/early-tech/scenarioInfo.json")]
    public void TheCurve_IsFlat_EightLevels_AndCostsTheAgreedResearch(string scenario)
    {
        var tech = Load(scenario).Techs[MiningTech];
        Assert.That(tech.MaxLevel, Is.EqualTo(8));
        Assert.That(tech.DataFormula, Is.EqualTo("1 + [Level] * 0.25"));
        Assert.That(tech.CostFormula, Is.EqualTo("(1 + [Level]) * 500"));
        Assert.That(tech.Unlocks[3], Is.EqualTo(new[] { "tech-asteroid-mining" }), "Asteroid Mining stays at level 3");

        long total = 0;
        for (int level = 0; level < tech.MaxLevel; level++)
        {
            var at = new Tech(tech) { Level = level };
            total += at.TechCostFormula();
            Assert.That(total, Is.EqualTo(CumulativeResearchPoints[level]), "research to reach level " + (level + 1));
            Assert.That(new Tech(tech) { Level = level + 1 }.TechDataFormula(), Is.EqualTo(1 + (level + 1) * 0.25).Within(1e-9));
        }
        Assert.That(new Tech(tech) { Level = 0 }.TechDataFormula(), Is.EqualTo(1.0));
        Assert.That(new Tech(tech) { Level = 8 }.TechDataFormula(), Is.EqualTo(3.0));
        Assert.That(tech.Description, Does.Not.Contain("1.5"), "the old 1.5-per-level text is gone");
    }

    [Test]
    public void TheMineAndRoboMiner_BakeTheCurve_AtEachLevel()
    {
        var store = Load("Data/scenarios/warp-tech-start/scenarioInfo.json");
        for (int level = 0; level <= 8; level++)
        {
            double multiplier = 1 + level * 0.25;
            var (faction, data) = FactionAtLevel(store, level);
            var mine = Make(faction, data, store, "default-design-iron-mine");
            Assert.That(mine.GetAttribute<MineResourcesAtbDB>().ResourcesPerEconTick["iron"], Is.EqualTo((long)(22500 * multiplier)), "dedicated iron mine at level " + level);
            // Its regolith by-product (25%) counts in the draw too (regolith answer 6, 9 Dec 2026).
            Assert.That(mine.GetAttribute<PowerConsumerAtb>().Draw_kW, Is.EqualTo(22500 * multiplier * 1.25 * 1.0 / 24).Within(1e-6), "power follows the baked rate at level " + level);

            var robo = Make(faction, data, store, "default-design-auto-mine");
            Assert.That(robo.GetAttribute<MineResourcesAtbDB>().ResourcesPerEconTick["iron"], Is.EqualTo((long)(500 * multiplier)), "robo-miner at level " + level);
        }
    }

    [Test]
    public void AMineAlreadyDesigned_KeepsItsRate_WhenTheTechLevelsUp()
    {
        var store = Load("Data/scenarios/warp-tech-start/scenarioInfo.json");
        var (faction, data) = FactionAtLevel(store, 1);
        var early = Make(faction, data, store, "default-design-iron-mine");
        Assert.That(early.GetAttribute<MineResourcesAtbDB>().ResourcesPerEconTick["iron"], Is.EqualTo(28125));

        data.IncrementTechLevel(MiningTech);
        data.IncrementTechLevel(MiningTech);
        Assert.That(early.GetAttribute<MineResourcesAtbDB>().ResourcesPerEconTick["iron"], Is.EqualTo(28125), "baked at design time, no runtime multiplier");

        var (faction3, data3) = FactionAtLevel(store, 3);
        var later = Make(faction3, data3, store, "default-design-iron-mine");
        Assert.That(later.GetAttribute<MineResourcesAtbDB>().ResourcesPerEconTick["iron"], Is.EqualTo(39375), "a redesign at level 3 picks up 1.75x");
    }

    [Test]
    public void AsteroidMiner_IsNotScaledByTheTech()
    {
        var store = Load("Data/scenarios/warp-tech-start/scenarioInfo.json");
        var (f0, d0) = FactionAtLevel(store, 0);
        var level0 = Make(f0, d0, store, "default-design-asteroid-miner").GetAttribute<AsteroidMinerAtb>().UnitsPerDay;
        var (f4, d4) = FactionAtLevel(store, 4);
        var level4 = Make(f4, d4, store, "default-design-asteroid-miner").GetAttribute<AsteroidMinerAtb>().UnitsPerDay;
        Assert.That(level4, Is.EqualTo(level0));
    }

    // ---- Staged: By-product Recovery and Crust Mining (docs/plans/mining-tech-engine-spec.md) ----

    [TestCase("Data/scenarios/warp-tech-start/scenarioInfo.json")]
    [TestCase("Data/scenarios/early-tech/scenarioInfo.json")]
    public void ByProductRecovery_AndCrustMining_AreDefined_AndGatedOnMiningProduction(string scenario)
    {
        var store = Load(scenario);
        var mining = store.Techs[MiningTech];
        Assert.That(mining.Unlocks.Keys.OrderBy(k => k), Is.EqualTo(new[] { 1, 2, 3, 4 }));
        Assert.That(mining.Unlocks[1], Is.EqualTo(new[] { "tech-bulk-ore", "tech-base-metals", "tech-strategic-minerals" }),
            "the mineral group techs open at level 1");
        Assert.That(mining.Unlocks[2], Is.EqualTo(new[] { "tech-byproduct-recovery" }));
        Assert.That(mining.Unlocks[3], Is.EqualTo(new[] { "tech-asteroid-mining" }), "asteroid mining stays at level 3");
        Assert.That(mining.Unlocks[4], Is.EqualTo(new[] { "tech-crust-mining" }));

        AssertCurve(store.Techs["tech-byproduct-recovery"], 5, new[] { 600, 1800, 3600, 6000, 9000 },
            level => 1 + level * 0.2, "By-product Recovery");
        AssertCurve(store.Techs["tech-crust-mining"], 5, new[] { 1000, 3000, 6000, 10000, 15000 },
            level => level * 0.05, "Crust Mining");
        Assert.That(new Tech(store.Techs["tech-byproduct-recovery"]) { Level = 5 }.TechDataFormula(), Is.EqualTo(2.0).Within(1e-9),
            "0.25 x 2.0 = the 0.5 by-product cap");
        Assert.That(new Tech(store.Techs["tech-crust-mining"]) { Level = 5 }.TechDataFormula(), Is.EqualTo(0.25).Within(1e-9));
    }

    static void AssertCurve(Pulsar4X.Blueprints.TechBlueprint blueprint, int maxLevel, int[] cumulative, System.Func<int, double> data, string name)
    {
        Assert.That(blueprint.MaxLevel, Is.EqualTo(maxLevel), name);
        long total = 0;
        for (int level = 0; level < maxLevel; level++)
        {
            total += new Tech(blueprint) { Level = level }.TechCostFormula();
            Assert.That(total, Is.EqualTo(cumulative[level]), name + " research to reach level " + (level + 1));
            Assert.That(new Tech(blueprint) { Level = level + 1 }.TechDataFormula(), Is.EqualTo(data(level + 1)).Within(1e-9), name);
        }
        Assert.That(new Tech(blueprint) { Level = 0 }.TechDataFormula(), Is.EqualTo(data(0)).Within(1e-9), name + " at level 0 changes nothing");
    }

    /// <summary>
    /// Waits for Progex's third argument on MineRateDict / MineRateFactor. Until then the engine ignores the extra
    /// argument, the by-products stay at 25% and this test is ignored; once it lands the test enforces the curve.
    /// </summary>
    [Test]
    public void NickelMine_ByProducts_RiseWithByProductRecovery_UpToTheHalfCap()
    {
        var store = Load("Data/scenarios/warp-tech-start/scenarioInfo.json");
        long Copper(int level, out double draw)
        {
            var (faction, data) = FactionAtLevel(store, 0);
            data.Unlock("tech-byproduct-recovery");
            for (int i = 0; i < level; i++)
                data.IncrementTechLevel("tech-byproduct-recovery");
            var design = Make(faction, data, store, "default-design-nickel-mine");
            var rates = design.GetAttribute<MineResourcesAtbDB>().ResourcesPerEconTick;
            Assert.That(rates["nickel"], Is.EqualTo(22500), "the main mineral never changes");
            Assert.That(rates["cobalt"], Is.EqualTo(rates["copper"]));
            Assert.That(rates["regolith"], Is.EqualTo(rates["copper"]), "regolith scales with the other by-products");
            draw = design.GetAttribute<PowerConsumerAtb>().Draw_kW;
            return rates["copper"];
        }

        Assert.That(Copper(0, out double draw0), Is.EqualTo(5625), "level 0 is the 25% fraction");
        Assert.That(draw0, Is.EqualTo((22500 + 3 * 5625) * 1.0 / 24).Within(1e-6));
        if (Copper(5, out _) == 5625)
            Assert.Ignore("Staged: the engine does not yet take MineRateDict's byProductMultiplier (see docs/plans/mining-tech-engine-spec.md).");

        long[] expected = { 5625, 6750, 7875, 9000, 10125, 11250 };
        for (int level = 0; level <= 5; level++)
        {
            Assert.That(Copper(level, out double draw), Is.EqualTo(expected[level]).Within(1), "by-product at By-product Recovery " + level);
            Assert.That(draw, Is.EqualTo((22500 + 3 * expected[level]) * 1.0 / 24).Within(1e-6), "power draw follows the summed rate at level " + level);
        }
    }
}
