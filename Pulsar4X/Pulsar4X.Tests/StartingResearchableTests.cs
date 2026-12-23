using System.IO;
using System.Linq;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Engine;
using Pulsar4X.Factions;

namespace Pulsar4X.Tests;

/// <summary>
/// A scenario colony's StartingResearchable opens techs (unlocked, level 0) without researching them; StartingItems researches.
/// No scenario uses a gate tech node any more.
/// </summary>
[TestFixture]
public class StartingResearchableTests
{
    [TestCase("Pulsar4x.Scenario.WarpTechStart")]
    [TestCase("Pulsar4x.Scenario.EarlyTech")]
    public void TheStart_ResearchesItsStartingItems_AndOnlyOpensItsStartingResearchable(string scenario)
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), scenario);
        var catalog = GameLifecycle.BuildCatalog(store);
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, catalog, 12345678));
        Assert.That(created, Is.Not.Null);
        if (!created!.Value.faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionInfoDB.Data;

        var foundations = new[]
        {
            "tech-conventional-engine", "tech-electrical-engineering", "tech-industry-basics",
            "tech-life-sciences", "tech-electromagnetic-sensors", "tech-nuclear-theory", "tech-gravitic-theory"
        };
        if (scenario == "Pulsar4x.Scenario.EarlyTech")
        {
            foreach (var id in foundations)
            {
                Assert.That(data.IsResearchable(id), Is.True, id + " is open");
                Assert.That(data.Techs[id].Level, Is.EqualTo(0), id + " is not researched");
                Assert.That(data.Techs[id].ResearchCost, Is.GreaterThan(0), id);
            }
            Assert.That(data.Techs.ContainsKey("tech-mining-production"), Is.False, "Mining Production waits for Industrial Base");
            Assert.That(data.Techs.ContainsKey("tech-conductors"), Is.False, "Conductors waits for Electrical Engineering");
            Assert.That(data.Techs.ContainsKey("tech-geo-surveyor"), Is.False, "Geological Surveyor waits for Electromagnetic Sensors");
        }
        else
        {
            Assert.That(data.Techs["tech-conventional-engine"].Level, Is.EqualTo(1), "a StartingItems tech is researched");
            foreach (var open in new[] { "tech-mining-production", "tech-nuclear-theory", "tech-conductors" })
            {
                Assert.That(data.IsResearchable(open), Is.True, open + " is open");
                Assert.That(data.Techs[open].Level, Is.EqualTo(0), open + " is not researched");
                Assert.That(data.Techs[open].ResearchCost, Is.GreaterThan(0), open);
            }
        }
        Assert.That(data.Techs.Keys.Concat(data.LockedTechs.Keys), Has.None.EqualTo("tech-modern-technology").And.None.EqualTo("tech-early-technology"));
        // What was only reachable through a deeper tech is still shut.
        Assert.That(data.Techs.ContainsKey("tech-nuclear-solid-engine"), Is.False);
    }

    [Test]
    public void EarlyTechStart_DoesNotListConstructionBay_AndAutomationLevel1MakesItResearchable()
    {
        var colonies = JArray.Parse(File.ReadAllText("Data/scenarios/early-tech/colonies.json"));
        foreach (var colony in colonies)
        {
            var payload = colony["Payload"] ?? colony;
            var id = (string?)payload["UniqueID"];
            var open = (payload["StartingResearchable"] ?? new JArray()).Select(t => (string?)t);
            Assert.That(open, Does.Not.Contain("tech-construction-bay"), id);
        }

        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), "Pulsar4x.Scenario.EarlyTech");
        var catalog = GameLifecycle.BuildCatalog(store);
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, catalog, 12345678));
        Assert.That(created, Is.Not.Null);
        if (!created!.Value.faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionFactionInfoDB.Data;

        Assert.That(data.IsResearchable("tech-construction-bay"), Is.False, "the early-tech start does not list Construction Bay");
        data.IncrementTechLevel("tech-industry-basics");
        data.IncrementTechLevel("tech-construction-automation");
        Assert.That(data.IsResearchable("tech-construction-bay"), Is.True,
            "researching Construction Automation level 1 makes Construction Bay researchable");
    }
}
