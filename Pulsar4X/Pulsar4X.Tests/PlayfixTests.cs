using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Colonies;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Industry;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Pulsar4X.Factions;
using Pulsar4X.GeoSurveys;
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
        // The lab makes 5 points a day at full power (unfocused/background it was 5 every 10 days), but the start grid
        // cannot carry a researching lab: the 5 MW plant (4.6 MW delivered) is about 0.9 MW short of the 5.5 MW demand
        // (lab 2.4 MW). That shortfall is intended (power balance, 5 Dec 2026): the 800 t bank covers it for about five
        // days of full output (5 x 5 = 25), then research runs at about 64 % of the lab, and points are whole numbers
        // so that is 3 a day for the other days (5 x 3 = 15). 10 days is therefore 40, not the 50 of an unlimited grid.
        int progress = (int)data.Techs["tech-electromagnetic-sensors"].ResearchProgress;
        Assert.That(progress, Is.InRange(35, 44), "ten days of research under the intended brownout (about 40 points)");
        Assert.That(progress, Is.LessThan(50), "full power would be 50: the shortfall must show");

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

    [Test]
    public void SteelBelowItsStockRuleMin_IsRefinedBackUp_AndTheSnapshotShowsTheStockAndNextIndustryPass()
    {
        var info = _faction.GetDataBlob<FactionInfoDB>();
        Run(@"{ ""seatHead"": { ""colony"": ""Earth"", ""commander"": ""first-available"" } },
              { ""stockRule"": { ""colony"": ""Earth"", ""item"": ""Stainless Steel"", ""min"": 200, ""max"": 5000 } }, { ""days"": 1 }");
        var steel = info.Data.CargoGoods.GetAny("stainless-steel")!;
        var store = _earth.GetDataBlob<CargoStorageDB>();
        store.RemoveCargoByUnit(steel, CargoMath.GetUnitsStoredByDesign(store, steel, false));
        Assert.That(CargoMath.GetUnitsStoredByDesign(store, steel, false), Is.Zero, "precondition: drained, as the Fuel Tank left it");

        // Focused home: industry runs daily, so the rule's batches are refined within days (in the slowed
        // background system the same work took ten times as long and the job sat 'Queued' between passes).
        var report = Run(@"{ ""days"": 3 }, { ""snapshot"": ""after"" }");
        var colony = report.Snapshots.Single().Colonies.Single(c => c.Id == _earth.Id);
        Assert.That(colony.Stock["stainless-steel"], Is.GreaterThanOrEqualTo(200));
        Assert.That(colony.NextIndustryPass, Is.Not.Null.And.GreaterThan(report.Snapshots.Single().Date));
    }

    [Test]
    public void BuiltShip_IsNamedAfterItsDesignAndNumbered_SoItCanBeTracedToTheJob()
    {
        var info = _faction.GetDataBlob<FactionInfoDB>();
        var design = info.IndustryDesigns.Values.OfType<ShipDesign>().First();
        var industry = _earth.GetDataBlob<IndustryAbilityDB>();
        string lineId = industry.ProductionLines.First(l => l.Value.IndustryTypeRates.ContainsKey(design.IndustryTypeID)).Key;
        var names = new System.Collections.Generic.List<string>();
        for (int i = 0; i < 2; i++)
        {
            var job = new IndustryJob(info, design.UniqueID);
            job.InitialiseJob(1, false);
            design.OnConstructionComplete(_earth, _earth.GetDataBlob<CargoStorageDB>(), lineId, job, design);
            names.Add(industry.ProductionLines[lineId].Hulls.Last().Name);
        }
        // The start fleet already has "<design> I", so the numbering carries on from there.
        Assert.That(names, Has.All.StartsWith(design.Name + " "));
        Assert.That(names[1], Is.Not.EqualTo(names[0]));
        Assert.That(names[0], Does.Match(@" [IVXLC]+$"));
    }

    [Test]
    public void ColonyCreated_IsStampedWithTheDateTheColonyWasFounded()
    {
        // L1 setup only; the founding gate itself is unchanged.
        GeoSurveyLevels.GrantRecon(new NameResolver(_game, _faction).Body("Luna"), _faction.Id);
        var report = Run(@"{ ""days"": 20 }, { ""colonise"": { ""body"": ""Luna"" } }, { ""days"": 1 }");
        var created = report.Events.Single(e => e.Type == "ColonyCreated");
        Assert.That(created.Date, Is.GreaterThanOrEqualTo(new DateTime(2050, 1, 21)), "was the faction's start date, 2050-01-01");
    }

    [Test]
    public void EmptyCandidatePool_SaysTheNextRollDate_InTheFuture_AsDayMonthYear()
    {
        var now = _earth.StarSysDateTime;
        Recruitment.Refresh(_earth, now.AddDays(-90)); // a roll long ago, as in a slowed background system
        _earth.GetDataBlob<CandidatePoolDB>().Candidates.Clear();
        string? reason = Recruitment.EmptyReason(_earth);
        Assert.That(reason, Does.Match(@"^Next candidates on \d{1,2} [A-Z][a-z]{2} \d{4}\.$"));
        var date = DateTime.ParseExact(reason!["Next candidates on ".Length..^1], "d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture);
        Assert.That(date, Is.GreaterThanOrEqualTo(now.Date));
    }

    [Test]
    public void MovePlannerDump_IsReworded_IntoOneReadableSentence()
    {
        const string raw = "AlreadyThere: not in the destination gravity well\nNewtonianTransfer: target body has a usable SOI; warp\nWarp: no warp drive";
        Assert.That(MoveRefusalText.Readable(raw, "Mars"), Is.EqualTo("Can't reach Mars: no warp drive."));
        Assert.That(MoveRefusalText.Readable("AlreadyThere: no position\nNewtonianTransfer: not enough delta-v\nWarp: no warp drive", "Luna"),
            Is.EqualTo("Can't reach Luna: not enough delta-v; no warp drive."));
        Assert.That(MoveRefusalText.Readable("Ship has no captain.", "Mars"), Is.EqualTo("Ship has no captain."), "other reasons pass through");

        // End to end, as in the 4-year play: from Luna, Starship I (no warp drive) is refused a Mars survey.
        var report = Run(@"{ ""survey"": { ""ship"": ""Starship I"", ""body"": ""Luna"" } }, { ""days"": 150, ""until"": ""event:GeoSurveyCompleted"" },
            { ""survey"": { ""ship"": ""Starship I"", ""body"": ""Mars"" } }");
        var survey = report.Steps.Last(s => s.Verb == "survey");
        Assert.That((survey.Accepted, survey.Detail), Is.EqualTo(((bool?)false, "Can't reach Mars: no warp drive.")));
    }
}
