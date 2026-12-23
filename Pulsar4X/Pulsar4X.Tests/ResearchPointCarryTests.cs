using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Technology;

namespace Pulsar4X.Tests;

/// <summary>
/// A browned-down lab keeps the fraction of a research point it did not apply today, and adds it tomorrow,
/// so flooring each day does not quietly lose RP. The carry lives on the lab (<see cref="ResearcherDB"/>).
/// </summary>
[TestFixture]
public class ResearchPointCarryTests
{
    const int PointsPerDay = 10;
    const double Efficiency = 0.54;
    const int Days = 10;

    sealed record Scene(Game Game, Entity Lab, Entity Colony, Tech Tech, ResearcherDB Researcher);

    static Scene Build()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        game.Settings.EnforceSingleThread = true;
        var faction = FactionFactory.CreateFaction(game, "Carry-" + Guid.NewGuid().ToString("N"));
        var system = new StarSystem();
        system.Initialize(game, "Carry-" + Guid.NewGuid().ToString("N"), -1);
        system.SetActivityStateInternal(SystemActivityState.Stasis);

        var power = new ColonyPowerDB();
        power.DemandByTier[PowerTier.Research] = 1;   // Satisfaction is 1 when the tier draws nothing
        power.TierSatisfaction[PowerTier.Research] = Efficiency;
        var colony = Entity.Create(faction.Id);
        system.AddEntity(colony, new List<BaseDataBlob> { power });

        var tech = new Tech
        {
            UniqueID = "carry-test-tech",
            Name = "Carry Test",
            MaxLevel = 1,
            CostFormula = "100000",
            ResearchCost = 100_000,
            ResearchProgress = 0,
        };
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        factionInfoDB.Data.Techs[tech.UniqueID] = tech;

        var researcher = new ResearcherDB(null!)
        {
            PointsPerDay = new ModifiableValue<int>(PointsPerDay),
            CostPerDay = new ModifiableValue<decimal>(0),
            LocationId = colony.Id,
        };
        researcher.TechQueue.Enqueue(tech.UniqueID);
        var lab = Entity.Create(faction.Id);
        system.AddEntity(lab, new List<BaseDataBlob> { researcher });
        return new Scene(game, lab, colony, tech, researcher);
    }

    static void Day(Scene s) => new ResearchProcessor().DoResearch(s.Lab);

    [Test]
    public void ALabAt54Percent_OverSeveralDays_KeepsTheUnflooredTotal_WithinLessThanOnePoint()
    {
        var s = Build();
        for (int i = 0; i < Days; i++)
            Day(s);

        double expected = PointsPerDay * Efficiency * Days;
        double appliedPlusCarry = s.Tech.ResearchProgress + s.Researcher.ResearchPointCarry;
        Assert.That(appliedPlusCarry, Is.EqualTo(expected).Within(1e-9), "the lab keeps the fraction, nothing is thrown away");
        Assert.That(Math.Abs(s.Tech.ResearchProgress - expected), Is.LessThan(1),
            "the points on the project equal the unfloored sum, within less than one point");
        Assert.That(s.Tech.ResearchProgress, Is.EqualTo((int)expected), "ten days at 5.4 points is 54, not 50 from flooring each day");
        Assert.That(s.Researcher.ResearchPointCarry, Is.GreaterThanOrEqualTo(0).And.LessThan(1));
    }

    [Test]
    public void ADayThatDoesNotMakeAWholePoint_StillBanksTheFraction()
    {
        var s = Build();
        s.Researcher.PointsPerDay = new ModifiableValue<int>(1); // 0.54 a day
        Day(s);
        Assert.That(s.Tech.ResearchProgress, Is.EqualTo(0));
        Assert.That(s.Researcher.ResearchPointCarry, Is.EqualTo(Efficiency).Within(1e-12));
        Day(s);
        Assert.That(s.Tech.ResearchProgress, Is.EqualTo(1), "0.54 + 0.54 becomes a point on the second day");
        Assert.That(s.Researcher.ResearchPointCarry, Is.EqualTo(2 * Efficiency - 1).Within(1e-12));
    }

    [Test]
    public void TheCarry_SurvivesASaveAndReload()
    {
        var s = Build();
        Day(s);
        Assert.That(s.Researcher.ResearchPointCarry, Is.EqualTo(PointsPerDay * Efficiency % 1).Within(1e-12));
        int progress = s.Tech.ResearchProgress;
        double carry = s.Researcher.ResearchPointCarry;
        Assert.That(carry, Is.GreaterThan(0));

        var loaded = Game.Load(Game.Save(s.Game));
        var lab = loaded.Systems.SelectMany(sys => sys.GetAllEntitiesWithDataBlob<ResearcherDB>()).Single();
        if (!lab.TryGetDataBlob<ResearcherDB>(out var researcher)) throw new KeyNotFoundException(nameof(ResearcherDB));
        if (!loaded.Factions[lab.FactionOwnerID].TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var tech = factionInfoDB.Data.Techs[s.Tech.UniqueID];
        Assert.That(researcher.ResearchPointCarry, Is.EqualTo(carry).Within(1e-12));
        Assert.That(tech.ResearchProgress, Is.EqualTo(progress));

        new ResearchProcessor().DoResearch(lab);
        double expected = PointsPerDay * Efficiency * 2;
        Assert.That(tech.ResearchProgress + researcher.ResearchPointCarry, Is.EqualTo(expected).Within(1e-9),
            "the next day continues from the saved fraction, not from zero");
    }

    [Test]
    public void AnOldSaveWithoutTheCarryField_LoadsWithACarryOfZero()
    {
        var s = Build();
        Day(s);
        int progress = s.Tech.ResearchProgress;
        Assert.That(s.Researcher.ResearchPointCarry, Is.GreaterThan(0), "the new save would have had a carry");

        var json = JObject.Parse(Game.Save(s.Game));
        var blobs = json.Descendants().OfType<JObject>().Where(o => o.Property("ResearchPointCarry") != null).ToList();
        Assert.That(blobs, Is.Not.Empty, "the lab was saved with the new field");
        foreach (var blob in blobs)
            blob.Remove("ResearchPointCarry");

        var loaded = Game.Load(json.ToString());
        var lab = loaded.Systems.SelectMany(sys => sys.GetAllEntitiesWithDataBlob<ResearcherDB>()).Single();
        if (!lab.TryGetDataBlob<ResearcherDB>(out var researcher)) throw new KeyNotFoundException(nameof(ResearcherDB));
        if (!loaded.Factions[lab.FactionOwnerID].TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var tech = factionInfoDB.Data.Techs[s.Tech.UniqueID];
        Assert.That(researcher.ResearchPointCarry, Is.EqualTo(0), "a save from before the field starts at zero");
        Assert.That(tech.ResearchProgress, Is.EqualTo(progress));

        new ResearchProcessor().DoResearch(lab);
        Assert.That(tech.ResearchProgress + researcher.ResearchPointCarry,
            Is.EqualTo(progress + PointsPerDay * Efficiency).Within(1e-9),
            "the next day starts from a carry of 0, not the fraction that was stripped");
    }
}
