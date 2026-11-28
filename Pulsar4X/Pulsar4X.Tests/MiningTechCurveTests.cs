using System.Linq;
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
        var data = faction.GetDataBlob<FactionInfoDB>().Data;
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
        Assert.That(tech.Unlocks.Keys, Is.EqualTo(new[] { 3 }), "only the asteroid-mining gate, at level 3");
        Assert.That(tech.Unlocks[3], Is.EqualTo(new[] { "tech-asteroid-mining" }));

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
            Assert.That(mine.GetAttribute<PowerConsumerAtb>().Draw_kW, Is.EqualTo(22500 * multiplier * 0.05 / 24).Within(1e-6), "power follows the baked rate at level " + level);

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
}
