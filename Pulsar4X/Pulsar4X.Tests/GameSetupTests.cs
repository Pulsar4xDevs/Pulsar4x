using System;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Engine;
using Pulsar4X.Factions;

namespace Pulsar4X.Tests;

/// <summary>The engine's headless new-game wrapper starts a scenario that steps without a fault.</summary>
[TestFixture]
[NonParallelizable]
public class GameSetupTests
{
    [TestCase("Pulsar4x.Scenario.WarpTechStart")]
    [TestCase("Pulsar4x.Scenario.EarlyTech")]
    public void NewFromScenario_StepsAFewDays_WithoutAFault(string scenario)
    {
        var created = GameSetup.NewFromScenario("Data", scenario, 12345);
        var game = created.Game;
        Assert.That(game.LocalHumanFactionId, Is.EqualTo(created.Faction.Id));
        if (!created.Faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(factionInfoDB.KnownSystems, Does.Contain(created.System.ID));
        Assert.That(GameSetup.HumanFaction(game, out var systemId), Is.SameAs(created.Faction));
        Assert.That(systemId, Is.EqualTo(created.System.ID));

        game.Settings.EnforceSingleThread = true;
        var start = game.TimePulse.GameGlobalDateTime;
        for (int day = 1; day <= 3; day++)
        {
            var target = start.AddDays(day);
            for (int step = 0; step < 50 && game.TimePulse.GameGlobalDateTime < target; step++)
            {
                game.TimePulse.TimeStep(target); // again past any event pause
                Assert.That(game.TimePulse.LastFault, Is.Null, () => game.TimePulse.LastFault!.Report);
            }
        }
        Assert.That(game.TimePulse.GameGlobalDateTime, Is.EqualTo(start.AddDays(3)));
    }

    [Test]
    public void NewFromScenario_RefusesAnUnknownScenario()
        => Assert.Throws<InvalidOperationException>(() => GameSetup.NewFromScenario("Data", "No.Such.Scenario"));
}
