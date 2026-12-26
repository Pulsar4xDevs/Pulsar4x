using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Collections.Generic;
using GameEngine.People;
using NUnit.Framework;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Factions;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Industry;
using Pulsar4X.Playthrough;
using Pulsar4X.Technology;

namespace Pulsar4X.Tests;

/// <summary>Playthrough script parsing and the lookup rules, without a game.</summary>
[TestFixture]
public class PlaythroughScriptParseTests
{
    [Test]
    public void Parse_ReadsStartOptionsAndSteps()
    {
        var script = PlaythroughScript.Parse(@"{
            ""start"": { ""scenario"": ""Pulsar4x.Scenario.WarpTechStart"", ""seed"": 7 },
            ""ignoreEvents"": [""MarketTradeSettled""], ""stuckDays"": 12,
            ""steps"": [ { ""research"": ""Alcubierre Bleed"" },
                         { ""build"": { ""colony"": ""Earth"", ""design"": ""Iron Mine"", ""qty"": 2 } },
                         { ""days"": 30, ""until"": ""jobs-idle"" },
                         { ""raw"": ""RenameCommand"", ""args"": { ""TargetEntityId"": 5, ""NewName"": ""x"" } },
                         { ""snapshot"": ""a"" }, { ""days"": 5 }, { ""save"": ""out/a.json"" } ] }");

        Assert.That(script.StartScenario, Is.EqualTo("Pulsar4x.Scenario.WarpTechStart"));
        Assert.That(script.StartSave, Is.Null);
        Assert.That(script.Seed, Is.EqualTo(7));
        Assert.That(script.IgnoreEvents, Is.EqualTo(new[] { "MarketTradeSettled" }));
        Assert.That(script.StuckDays, Is.EqualTo(12));
        Assert.That(script.Steps.Select(s => s.Verb), Is.EqualTo(new[] { "research", "build", "days", "raw", "snapshot", "days", "save" }));
        Assert.That(script.Steps.Select(s => s.Index), Is.EqualTo(Enumerable.Range(1, 7)));
        Assert.That(script.TotalDays, Is.EqualTo(35));
        Assert.That(script.Steps[2].Extra("until")!.ToString(), Is.EqualTo("jobs-idle"));
        Assert.That(script.Steps[3].Extra("args")!["NewName"]!.ToString(), Is.EqualTo("x"));
    }

    [TestCase(@"{ ""steps"": [ { ""days"": 1 }, { ""build"": {}, ""move"": {} } ] }", "step 2: needs exactly one verb")]
    [TestCase(@"{ ""steps"": [ { ""fly"": ""Mars"" } ] }", "step 1: needs exactly one verb")]
    [TestCase(@"{ ""steps"": [ { ""days"": 3, ""untill"": ""jobs-idle"" } ] }", "step 1 (days): unknown key 'untill'")]
    [TestCase(@"{ ""steps"": [ { ""days"": 3, ""until"": ""event:NoSuchEvent"" } ] }", "step 1 (days): 'until' must be")]
    [TestCase(@"{ ""steps"": [ { ""days"": -1 } ] }", "step 1 (days): must be a whole number")]
    [TestCase(@"{ ""steps"": [ { ""build"": ""Mine"" } ] }", "step 1 (build): needs an object")]
    [TestCase(@"{ ""ignoreEvents"": [""MarketTradeSetled""], ""steps"": [] }", "'MarketTradeSetled' is not an event type")]
    [TestCase(@"{ ""start"": { ""scenario"": ""a"", ""save"": ""b"" }, ""steps"": [] }", "exactly one of 'scenario' or 'save'")]
    [TestCase(@"{ ""step"": [] }", "unknown top-level key 'step'")]
    [TestCase(@"[1]", "not a JSON object")]
    [TestCase(@"{ ""steps"": [ { ""marketMin"": { ""colony"": ""Earth"", ""item"": ""water"" } } ] }", "step 1 (marketMin): 'units' must be a whole number")]
    [TestCase(@"{ ""steps"": [ { ""marketMin"": { ""colony"": ""Earth"", ""item"": ""water"", ""units"": -5 } } ] }", "step 1 (marketMin): 'units' must be a whole number")]
    [TestCase(@"{ ""steps"": [ { ""marketMin"": ""water"" } ] }", "step 1 (marketMin): needs an object")]
    public void Parse_RejectsABadScript_NamingTheStep(string json, string message)
    {
        var e = Assert.Throws<ScriptFormatException>(() => PlaythroughScript.Parse(json));
        Assert.That(e!.Message, Does.Contain(message));
    }

    [Test]
    public void ExampleScript_Parses()
    {
        var script = PlaythroughScript.Load(Path.Combine(SourceDir(), "..", "Pulsar4X.Playthrough", "scripts", "warptech-smoke.json"));
        Assert.That(script.StartScenario, Is.EqualTo("Pulsar4x.Scenario.WarpTechStart"));
        Assert.That(script.Steps.Select(s => s.Verb).Distinct(),
            Is.SupersetOf(new[] { "research", "build", "refit", "move", "seatHead", "colonise", "raw", "days", "snapshot" }));
        var early = PlaythroughScript.Load(Path.Combine(SourceDir(), "..", "Pulsar4X.Playthrough", "scripts", "earlytech-smoke.json"));
        Assert.That(early.Steps.Select(s => s.Verb), Does.Contain("survey").And.Contain("colonise"));
        foreach (var name in new[] { "earlytech-4y.json", "earlytech-market-buy.json", "earlytech-market-charter.json" })
        {
            var market = PlaythroughScript.Load(Path.Combine(SourceDir(), "..", "Pulsar4X.Playthrough", "scripts", name));
            Assert.That(market.Steps.Select(s => s.Verb), Does.Contain("marketMin"), name);
        }
    }

    [Test]
    public void Parse_ReadsAMarketMinStep()
    {
        var script = PlaythroughScript.Parse(@"{ ""steps"": [ { ""marketMin"": { ""colony"": ""Earth"", ""item"": ""Water"", ""units"": 35000 } } ] }");
        Assert.That(script.Steps.Single().Verb, Is.EqualTo("marketMin"));
        Assert.That(script.Steps.Single().Arg["units"]!.ToObject<long>(), Is.EqualTo(35000));
    }

    static string SourceDir([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

    static (string, int, string)[] People => new[] { ("Earth", 1, "Earth (#1)"), ("Earth HQ", 1, "Earth HQ (#1)"), ("earthling", 2, "earthling (#2)"), ("Mars", 3, "Mars (#3)") };

    [Test]
    public void Match_ExactThenIgnoringCaseThenUniquePrefix()
    {
        Assert.That(NameResolver.Match("colony", "earthling", People), Is.EqualTo(2), "exact");
        Assert.That(NameResolver.Match("colony", "Earth", People), Is.EqualTo(1), "exact beats the prefix of 'earthling'");
        Assert.That(NameResolver.Match("colony", "EARTHLING", People), Is.EqualTo(2), "ignoring case");
        Assert.That(NameResolver.Match("colony", "ma", People), Is.EqualTo(3), "unique prefix");
        Assert.That(NameResolver.Match("colony", "earth h", People), Is.EqualTo(1), "prefix of a second name");
    }

    [Test]
    public void Match_AmbiguousPrefix_ListsTheCandidates()
    {
        var e = Assert.Throws<ScriptLookupException>(() => NameResolver.Match("colony", "ear", People));
        Assert.That(e!.Candidates, Has.Count.EqualTo(2), "two entities; Earth and Earth HQ are one");
        Assert.That(e.Message, Does.Contain("more than one colony").And.Contain("earthling (#2)"));
    }

    [Test]
    public void Match_NoMatch_ListsEveryCandidate()
    {
        var e = Assert.Throws<ScriptLookupException>(() => NameResolver.Match("colony", "Venus", People));
        Assert.That(e!.Message, Does.Contain("No colony named 'Venus'").And.Contain("Mars (#3)"));
        Assert.That(e.Candidates, Has.Count.EqualTo(4));
    }
}

/// <summary>Scripts run against a fresh WarpTech start: lookups by name and id, and commands through the translator.</summary>
[TestFixture]
[NonParallelizable]
public class PlaythroughScriptRunTests
{
    Game _game = null!;
    Entity _faction = null!;

    [SetUp]
    public void SetUp()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.WarpTechStart", 12345);
        (_game, _faction) = (created.Game, created.Faction);
    }

    PlaythroughReport Run(string steps, string extra = "")
    {
        var script = PlaythroughScript.Parse($"{{ {extra} \"steps\": [ {steps} ] }}");
        var report = new PlaythroughReport();
        new ScriptRunner(_game, _faction, script, report, Path.GetTempPath()).Run();
        return report;
    }

    Entity Earth => new NameResolver(_game, _faction).Colony(Newtonsoft.Json.Linq.JToken.FromObject("Earth"));

    [Test]
    public void Resolver_FindsColoniesShipsDesignsAndTechs_ByNameOrId()
    {
        var names = new NameResolver(_game, _faction);
        var earth = names.Colony("Earth HQ");
        Assert.That(names.Colony("earth").Id, Is.EqualTo(earth.Id), "planet name, ignoring case");
        Assert.That(names.Colony(earth.Id).Id, Is.EqualTo(earth.Id), "entity id");
        Assert.That(names.Ship("surv").Id, Is.EqualTo(names.Ship("Surveyor I").Id), "unique prefix");
        Assert.That(names.Body("Luna").Id, Is.Positive);
        Assert.That(names.Design("Iron Mine").UniqueID, Is.EqualTo("default-design-iron-mine"));
        Assert.That(names.Design("default-design-iron-mine").Name, Is.EqualTo("Iron Mine"));
        Assert.That(names.Tech("Alcubierre Bleed"), Is.EqualTo("tech-alcubierre-bleed"));
        Assert.That(names.Tech("tech-alcubierre-bleed"), Is.EqualTo("tech-alcubierre-bleed"));
        var e = Assert.Throws<ScriptLookupException>(() => names.Colony("Venus"));
        Assert.That(e!.Message, Does.Contain("Earth HQ (#" + earth.Id + ")"));
        Assert.Throws<ScriptLookupException>(() => names.Ship(earth.Id), "an id of the wrong kind");
    }

    [Test]
    public void BuildResearchSeatAndColonise_AreAccepted_AndTakeEffect()
    {
        // L1 setup only; the founding gate itself is unchanged.
        GeoSurveyLevels.GrantRecon(new NameResolver(_game, _faction).Body("Luna"), _faction.Id);
        var earth = Earth;
        var mars = new NameResolver(_game, _faction).Colony("Mars");
        int colonies = ScriptRunner.Colonies(_game, _faction).Count();

        var report = Run(@"{ ""build"": { ""colony"": ""Earth"", ""design"": ""Iron Mine"", ""qty"": 2 } },
                           { ""research"": ""Alcubierre Bleed"" },
                           { ""seatHead"": { ""colony"": ""Mars"", ""commander"": ""first-available"" } },
                           { ""colonise"": ""Luna"" },
                           { ""days"": 1 }, { ""snapshot"": ""after"" }");

        Assert.That(report.StoppedReason, Is.Null);
        Assert.That(report.Steps.Where(s => s.Accepted != null).Select(s => (s.Verb, s.Accepted, s.Detail)),
            Is.EqualTo(new[] { ("build", (bool?)true, (string?)null), ("research", true, null), ("seatHead", true, null), ("colonise", true, null) }));
        Assert.That(report.CommandsAccepted, Is.EqualTo(4));

        if (!earth.TryGetDataBlob<IndustryAbilityDB>(out var industry)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
        var mineJob = industry.ProductionLines.Values.SelectMany(l => l.Jobs.Select(j => (Line: l, Job: j))).Single(x => x.Job.ItemGuid == "default-design-iron-mine");
        Assert.That(mineJob.Job.NumberOrdered, Is.EqualTo(2));
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(IndustryTools.LineAccepts(mineJob.Line, factionInfoDB.IndustryDesigns["default-design-iron-mine"]));

        var lab = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ResearcherDB>()).Single(l => l.FactionOwnerID == _faction.Id);
        if (!lab.TryGetDataBlob<ResearcherDB>(out var researcherDB)) throw new KeyNotFoundException(nameof(ResearcherDB));
        Assert.That(researcherDB.TechQueue.ToList(), Does.Contain("tech-alcubierre-bleed"));
        Assert.That(IndustrySeat.HasHead(mars), "Mars got an industry head");
        Assert.That(ScriptRunner.Colonies(_game, _faction).Count(), Is.EqualTo(colonies + 1), "Luna colonised");

        Assert.That(report.DaysStepped, Is.EqualTo(1));
        var snap = report.Snapshots.Single();
        Assert.That(snap.Colonies.Single(c => c.Id == earth.Id).Jobs.Any(j => j.Name == "Iron Mine" && j.Ordered == 2));
        Assert.That(snap.Labs.Single().Queue, Does.Contain("tech-alcubierre-bleed"));
        Assert.That(report.EventCounts.Keys, Does.Contain("ColonyCreated").And.Contain("TechnologyQueued"));
    }

    [Test]
    public void RefusedCommand_IsRecordedWithItsReason_AndTheRunGoesOn()
    {
        var report = Run(@"{ ""colonise"": ""Mars"" }, { ""raw"": ""SetEventHaltCommand"", ""args"": { ""EventType"": ""ColonyCreated"", ""Halt"": true } }, { ""days"": 1 }");

        Assert.That(report.StoppedReason, Is.Null);
        Assert.That(report.Completed);
        Assert.That(report.CommandsRefused, Is.EqualTo(1));
        var refused = report.Steps[0];
        Assert.That((refused.Accepted, refused.Command), Is.EqualTo(((bool?)false, refused.Command)));
        Assert.That(refused.Command, Does.StartWith("CreateColonyCommand"));
        Assert.That(refused.Detail, Is.Not.Empty);
        Assert.That(report.Steps[1].Accepted, Is.True, "raw command by type name");
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(factionFactionInfoDB.EventLog.HaltsOn(EventType.ColonyCreated));
        Assert.That(report.DaysStepped, Is.EqualTo(1), "the run went on after the refusal");
    }

    [Test]
    public void FailedLookup_StopsTheRun_WithTheCandidates()
    {
        var report = Run(@"{ ""days"": 1 }, { ""build"": { ""colony"": ""Earth"", ""design"": ""Iron Mines"" } }, { ""days"": 5 }");

        Assert.That(report.Completed, Is.False);
        Assert.That(report.StoppedReason, Does.StartWith("step 2 (build): No design named 'Iron Mines'. Candidates: Iron Mine (default-design-iron-mine)"));
        Assert.That(report.DaysStepped, Is.EqualTo(1), "step 3 never ran");
        Assert.That(report.Steps.Select(s => s.Index), Is.EqualTo(new[] { 1, 2 }));
    }

    [Test]
    public void LockedTech_StopsTheRun_InsteadOfFaultingTheEngine()
    {
        // Queuing a locked tech (tech-geo-surveyor on EarlyTech) made the translator throw and the research processor fault.
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var locked = factionInfoDB.Data.LockedTechs.Keys.OrderBy(k => k, StringComparer.Ordinal).First();
        var report = Run($@"{{ ""research"": ""{locked}"" }}, {{ ""days"": 1 }}");
        Assert.That(report.StoppedReason, Does.Contain("is locked"));
        Assert.That(report.Faults, Is.Empty);
    }

    [Test]
    public void MissingInputs_AreNamed_ForAJobShortOfResources()
    {
        // WaitReason is only set by refit/recycle jobs; the shortfall comes from the production pane's MissingInputs.
        var report = Run(@"{ ""build"": { ""colony"": ""Earth"", ""design"": ""Iron Mine"" } }, { ""days"": 2 }, { ""snapshot"": ""s"" }");
        var mine = report.Snapshots.Single().Colonies.SelectMany(c => c.Jobs).Single(j => j.Name == "Iron Mine");
        Assert.That(mine.Status, Is.EqualTo("MissingResources"));
        Assert.That(mine.Missing, Does.Contain(" short "));
    }

    [Test]
    public void StockRuleMarketHeadAndHire_MapToTheirCommands_AndLookupErrorsCanContinue()
    {
        var report = Run(@"{ ""stockRule"": { ""colony"": ""Earth"", ""item"": ""Stainless Steel"", ""min"": 10, ""max"": 500 } },
                           { ""marketHead"": { ""colony"": ""Earth"", ""commander"": ""first-available"" } },
                           { ""hire"": { ""colony"": ""Earth"", ""candidate"": ""Nobody In Particular"" } },
                           { ""days"": 1 }", @"""continueOnLookupError"": true,");

        Assert.That(report.StoppedReason, Is.Null);
        Assert.That(report.Steps.Select(s => (s.Verb, s.Accepted)),
            Is.EqualTo(new[] { ("stockRule", (bool?)true), ("marketHead", true), ("hire", false), ("days", null) }));
        Assert.That(report.Steps[0].Command, Does.StartWith("SetStockRuleCommand"));
        Assert.That(report.Steps[1].Command, Does.StartWith("SeatMarketHeadCommand"));
        Assert.That(report.Steps[2].Detail, Does.StartWith("lookup: "));
        Assert.That(report.DaysStepped, Is.EqualTo(1));
    }

    [Test]
    public void MarketMin_SetsTheRulesMarketMin_AndKeepsItsOtherBounds()
    {
        var report = Run(@"{ ""stockRule"": { ""colony"": ""Earth"", ""item"": ""Stainless Steel"", ""min"": 10, ""max"": 500 } },
                           { ""marketMin"": { ""colony"": ""Earth"", ""item"": ""Stainless Steel"", ""units"": 300 } }");

        Assert.That(report.Steps.Select(s => (s.Verb, s.Accepted)), Is.EqualTo(new[] { ("stockRule", (bool?)true), ("marketMin", true) }));
        Assert.That(report.Steps[1].Command, Does.StartWith("SetStockRangeCommand"));
        var rule = Pulsar4X.Logistics.StockRules.Get(Earth, "stainless-steel");
        Assert.That(rule, Is.Not.Null);
        Assert.That(rule!.MarketMin, Is.EqualTo(300));
        Assert.That(rule.Min, Is.EqualTo(10), "the Make stays");
        Assert.That(rule.Max, Is.EqualTo(500), "the Sell stays");
    }

    [Test]
    public void IgnoredEventTypes_AreCountedButNotListed()
    {
        var report = Run(@"{ ""research"": ""Alcubierre Bleed"" }, { ""days"": 1 }", @"""ignoreEvents"": [""TechnologyQueued""],");

        Assert.That(report.IgnoredEventTypes, Is.EqualTo(new[] { "TechnologyQueued" }));
        Assert.That(report.EventCounts["TechnologyQueued"], Is.EqualTo(1));
        Assert.That(report.Events.Select(e => e.Type), Does.Not.Contain("TechnologyQueued"));
    }
}
