using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Colonies;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.People;
using Pulsar4X.Playthrough;
using Pulsar4X.Technology;

namespace Pulsar4X.Tests;

/// <summary>Fixes found by the 4-year EarlyTech headless play (25 Nov 2026).</summary>
[TestFixture]
[NonParallelizable]
public class PlayfixTests
{
    Game _game = null!;
    Entity _faction = null!;
    Entity _earth = null!;

    [SetUp]
    public void SetUp()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 12345678);
        (_game, _faction) = (created.Game, created.Faction);
        _earth = ScriptRunner.Colonies(_game, _faction).Single();
    }

    PlaythroughReport Run(string steps)
    {
        var report = new PlaythroughReport();
        new ScriptRunner(_game, _faction, PlaythroughScript.Parse($"{{ \"steps\": [ {steps} ] }}"), report, Path.GetTempPath()).Run();
        return report;
    }

    Entity Lab => _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ResearcherDB>()).Single(l => l.FactionOwnerID == _faction.Id);

    [Test]
    public void Research_FocusedHomeGainsItsDailyPoints_AndAHiredLabTechnicianTakesTheEmptyLab()
    {
        var data = _faction.GetDataBlob<FactionInfoDB>().Data;
        var report = Run(@"{ ""research"": ""Electromagnetic Sensors"" }, { ""days"": 10 }");
        Assert.That(report.FocusedSystem, Is.Not.Null);
        // 5 points a day: unfocused (background) it was 5 every 10 days.
        Assert.That(data.Techs["tech-electromagnetic-sensors"].ResearchProgress, Is.GreaterThanOrEqualTo(45));

        Recruitment.Refresh(_earth, _game.TimePulse.GameGlobalDateTime.AddMonths(1));
        var candidate = _earth.GetDataBlob<CandidatePoolDB>().Candidates.First();
        Assert.That(Lab.GetDataBlob<ResearcherDB>().ScientistId, Is.EqualTo(-1), "precondition: the start lab is empty");
        Assert.That(Recruitment.Hire(_faction, _earth, candidate.Id, HireRole.LabTechnician, out _, out _), Is.Null);

        int seated = Lab.GetDataBlob<ResearcherDB>().ScientistId;
        Assert.That(_game.GlobalManager.TryGetGlobalEntityById(seated, out var person), Is.True, "the lab took the hire");
        var db = person.GetDataBlob<CommanderDB>();
        Assert.That((db.Type, db.Name, db.AssignedTo), Is.EqualTo((CommanderTypes.Scientist, candidate.Name, Lab.Id)));
        Assert.That(_faction.GetDataBlob<FactionInfoDB>().Commanders, Does.Contain(person), "listed with the faction's scientists");
    }
}
