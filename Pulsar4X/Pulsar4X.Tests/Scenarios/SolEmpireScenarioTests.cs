using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Fleets;
using Pulsar4X.Names;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests.Scenarios;

/// <summary>The Sol Empire UI test start (GameData/scenarios/sol-empire): a dozen colonies and over a hundred ships in Sol.</summary>
[TestFixture]
[NonParallelizable]
public class SolEmpireScenarioTests
{
    const string Scenario = "Pulsar4x.Scenario.SolEmpire";

    [Test]
    public void Scenario_GivesThePlayerADozenColoniesAndOverAHundredShipsInFleets_AndTimeRuns()
    {
        var created = GameSetup.NewFromScenario("Data", Scenario, 12345);
        var game = created.Game;
        game.Settings.EnforceSingleThread = true;
        int player = created.Faction.Id;
        var sol = game.Systems.Single(s => s.ID == created.System.ID);

        var colonies = sol.GetAllEntitiesWithDataBlob<ColonyInfoDB>().Where(c => c.FactionOwnerID == player).ToList();
        var names = colonies.Select(c => c.GetDataBlob<NameDB>().GetName(player)).ToList();
        Assert.That(colonies.Count, Is.GreaterThanOrEqualTo(12), string.Join(", ", names));
        foreach (var name in new[] { "Tranquility Yards", "Caloris Forge", "Ganymede Hub", "Titan Refinery", "Enceladus Wells" })
            Assert.That(names, Does.Contain(name));

        var ships = sol.GetAllEntitiesWithDataBlob<ShipInfoDB>().Where(s => s.FactionOwnerID == player).ToList();
        Assert.That(ships.Count, Is.GreaterThanOrEqualTo(100));
        var fleets = sol.GetAllEntitiesWithDataBlob<FleetDB>().Where(f => f.FactionOwnerID == player && f.GetDataBlob<FleetDB>().Children.Count > 0).ToList();
        Assert.That(fleets.Count, Is.GreaterThanOrEqualTo(20));
        Assert.That(ships.Count(s => s.GetDataBlob<ShipInfoDB>().CommanderID < 0), Is.GreaterThan(5), "some chairs wait for a captain");

        // A day passes with all of it running.
        var start = game.TimePulse.GameGlobalDateTime;
        game.TimePulse.TimeStep(start + TimeSpan.FromDays(1));
        Assert.That(game.TimePulse.GameGlobalDateTime, Is.GreaterThan(start));
    }
}
