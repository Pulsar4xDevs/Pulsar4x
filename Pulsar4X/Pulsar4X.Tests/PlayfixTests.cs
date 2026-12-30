using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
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

    /// <summary>The Early Tech Earth has fewer than 500 free civilians, so it rolls no candidates. Give it enough to.</summary>
    void GiveEarthFreeCivilians()
    {
        if (!_earth.TryGetDataBlob<ColonyInfoDB>(out var info)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        info.Population[info.Population.Keys.First()] += 1_000;
    }

    Entity Lab =>_game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ResearcherDB>()).Single(l => l.FactionOwnerID == _faction.Id);

    [Test]
    public void Research_FocusedHomeGainsItsDailyPoints_AndAHiredLabTechnicianTakesTheEmptyLab()
    {
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionInfoDB.Data;
        var report = Run(@"{ ""research"": ""Electromagnetic Sensors"" }, { ""days"": 10 }");
        Assert.That(report.FocusedSystem, Is.Not.Null);
        // The lab makes 5 points a day at full power (unfocused/background it was 5 every 10 days). Its 1.5 MW, with the
        // idle lines and the other base loads (about 3.8 MW in all), sits inside the 6 MW plant's 5.52 MW delivered, so a
        // lab on its own never browns out and ten days is the full 50. The brownout the power balance pass intends comes
        // when the refinery runs beside it (lab + refinery 6.2 MW, research about 54 %): see EarlyTechPowerSizingTests.
        int progress = (int)data.Techs["tech-electromagnetic-sensors"].ResearchProgress;
        Assert.That(progress, Is.InRange(45, 50), "ten days of a lab with nothing else running: full output, about 50 points");

        GiveEarthFreeCivilians();
        Recruitment.Refresh(_earth, _game.TimePulse.GameGlobalDateTime.AddMonths(1));
        if (!_earth.TryGetDataBlob<CandidatePoolDB>(out var candidatePoolDB)) throw new KeyNotFoundException(nameof(CandidatePoolDB));
        var candidate = candidatePoolDB.Candidates.First();
        if (!Lab.TryGetDataBlob<ResearcherDB>(out var researcherDB)) throw new KeyNotFoundException(nameof(ResearcherDB));
        Assert.That(researcherDB.ScientistId, Is.EqualTo(-1), "precondition: the start lab is empty");
        Assert.That(Recruitment.Hire(_faction, _earth, candidate.Id, HireRole.LabTechnician, out _, out _), Is.Null);

        if (!Lab.TryGetDataBlob<ResearcherDB>(out var labResearcherDB)) throw new KeyNotFoundException(nameof(ResearcherDB));
        int seated = labResearcherDB.ScientistId;
        Assert.That(_game.GlobalManager.TryGetGlobalEntityById(seated, out var person), Is.True, "the lab took the hire");
        if (!person.TryGetDataBlob<CommanderDB>(out var db)) throw new KeyNotFoundException(nameof(CommanderDB));
        Assert.That((db.Type, db.Name, db.AssignedTo), Is.EqualTo((CommanderTypes.Scientist, candidate.Name, Lab.Id)));
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(factionFactionInfoDB.Commanders, Does.Contain(person), "listed with the faction's scientists");
    }

    [Test]
    public void SteelBelowItsStockRuleMin_IsRefinedBackUp_AndTheSnapshotShowsTheStockAndNextIndustryPass()
    {
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Run(@"{ ""seatHead"": { ""colony"": ""Earth"", ""commander"": ""first-available"" } },
              { ""stockRule"": { ""colony"": ""Earth"", ""item"": ""Stainless Steel"", ""min"": 200, ""max"": 5000 } }, { ""days"": 1 }");
        var steel = info.Data.CargoGoods.GetAny("stainless-steel")!;
        if (!_earth.TryGetDataBlob<CargoStorageDB>(out var store)) throw new KeyNotFoundException(nameof(CargoStorageDB));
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
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var design = info.IndustryDesigns.Values.OfType<ShipDesign>().First();
        if (!_earth.TryGetDataBlob<IndustryAbilityDB>(out var industry)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
        string lineId = industry.ProductionLines.First(l => l.Value.IndustryTypeRates.ContainsKey(design.IndustryTypeID)).Key;
        var names = new System.Collections.Generic.List<string>();
        for (int i = 0; i < 2; i++)
        {
            var job = new IndustryJob(info, design.UniqueID);
            job.InitialiseJob(1, false);
            if (!_earth.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            design.OnConstructionComplete(_earth, cargoStorageDB, lineId, job, design);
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
        GiveEarthFreeCivilians();
        Recruitment.Refresh(_earth, now.AddDays(-90)); // a roll long ago, as in a slowed background system
        if (!_earth.TryGetDataBlob<CandidatePoolDB>(out var earthCandidatePoolDB)) throw new KeyNotFoundException(nameof(CandidatePoolDB));
        earthCandidatePoolDB.Candidates.Clear();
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

        // End to end, as in the 4-year play: from Luna, Starship I (no warp drive) was refused a Mars survey.
        // Since 2026-12-23 a Newtonian transfer climbs out of Luna's and Earth's spheres, so it is accepted.
        var report = Run(@"{ ""survey"": { ""ship"": ""Starship I"", ""body"": ""Luna"" } }, { ""days"": 150, ""until"": ""event:GeoSurveyCompleted"" },
            { ""survey"": { ""ship"": ""Starship I"", ""body"": ""Mars"" } }");
        var survey = report.Steps.Last(s => s.Verb == "survey");
        Assert.That(survey.Accepted, Is.True, survey.Detail);
    }
}
