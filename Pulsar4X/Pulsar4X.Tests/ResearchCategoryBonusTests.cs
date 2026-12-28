using System;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.People;
using Pulsar4X.Technology;

namespace Pulsar4X.Tests;

/// <summary>
/// Research categories plan, proposal 1: the lab specialty and scientist percentages multiply the day's points as
/// doubles, so a matching lab and scientist give +21% at every funding level. As int modifiers they rounded +10% of
/// 5 RP to nothing at standard funding.
/// </summary>
[TestFixture]
public class ResearchCategoryBonusTests
{
    const int LabPoints = 5;   // the research-lab template's points per day
    const string Category = "tech-category-power-propulsion";
    const int Days = 100;

    sealed record Scene(Entity Lab, Entity Scientist, Tech Tech, ResearcherDB Researcher);

    static Scene Build(string techCategory)
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        game.Settings.EnforceSingleThread = true;
        var faction = FactionFactory.CreateFaction(game, "Bonus-" + Guid.NewGuid().ToString("N"));
        var system = new StarSystem();
        system.Initialize(game, "Bonus-" + Guid.NewGuid().ToString("N"), -1);
        system.SetActivityStateInternal(SystemActivityState.Stasis);

        var tech = new Tech
        {
            UniqueID = "bonus-test-tech",
            Name = "Bonus Test",
            Category = techCategory,
            MaxLevel = 1,
            CostFormula = "1000000",
            ResearchCost = 1_000_000,
        };
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        factionInfoDB.Data.Techs[tech.UniqueID] = tech;

        var researcher = new ResearcherDB(null!)
        {
            PointsPerDay = new ModifiableValue<int>(LabPoints),
            CostPerDay = new ModifiableValue<decimal>(0),
        };
        researcher.BonusCategories[Category] = 0.1;
        researcher.TechQueue.Enqueue(tech.UniqueID);
        var lab = Entity.Create(faction.Id);
        system.AddEntity(lab, new List<BaseDataBlob> { researcher });

        var bonuses = new BonusesDB();
        bonuses.Bonuses.Add(new Bonus("Research Points", 0.1, BonusType.Perentage, BonusCategory.ResearchPoints, Category));
        var scientist = Entity.Create(faction.Id);
        system.AddEntity(scientist, new List<BaseDataBlob> { bonuses });
        return new Scene(lab, scientist, tech, researcher);
    }

    static double Run(Scene s, byte funding)
    {
        s.Researcher.FundingLevel = funding;
        ResearchProcessor.RefreshPointModifiers(s.Researcher, s.Tech, s.Scientist);
        var processor = new ResearchProcessor();
        for (int i = 0; i < Days; i++)
            processor.DoResearch(s.Lab);
        return s.Tech.ResearchProgress + s.Researcher.ResearchPointCarry;
    }

    [TestCase((byte)1)]
    [TestCase((byte)2)]
    [TestCase((byte)3)]
    [TestCase((byte)5)]
    public void AMatchingLabAndScientist_Give21Percent_AtEveryFundingLevel(byte funding)
    {
        var s = Build(Category);
        double total = Run(s, funding);
        Assert.That(total, Is.EqualTo(LabPoints * funding * 1.21 * Days).Within(1e-6),
            "5 RP at funding 1 becomes 6.05 a day, not 5");
        Assert.That(s.Researcher.PointBonusMultiplier(), Is.EqualTo(1.21).Within(1e-12));
        Assert.That(s.Researcher.PointsPerDay.GetValue(), Is.EqualTo(LabPoints * funding),
            "PointsPerDay keeps only the funding multiplier");
    }

    [Test]
    public void ATechInAnotherCategory_GetsNoBonus()
    {
        var s = Build("tech-category-sensors");
        double total = Run(s, 1);
        Assert.That(total, Is.EqualTo(LabPoints * Days).Within(1e-9));
        Assert.That(s.Researcher.PointBonuses, Is.Empty);
    }
}
