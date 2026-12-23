using System;
using System.Linq;
using System.Collections.Generic;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Extensions;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// A second player order given while the first is still running. The playthrough
/// sent MoveToBody Luna and then GeoSurvey Luna on day 0: the move's Transfer was
/// left on the queue as "Transfer" for 200+ days and the survey never ran.
/// </summary>
[TestFixture]
[NonParallelizable]
public class ReplacedOrderTests
{
    [Test, Timeout(180000)]
    public void MoveToLunaThenSurvey_TransferIsClearedAndSurveyCompletes()
    {
        ModsState.RefreshModsList("Data");
        var paths = new[] { ModsState.AvailableMods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), "Pulsar4x.Scenario.EarlyTech");
        var catalog = GameLifecycle.BuildCatalog(store);
        var request = GameLifecycle.BuildQuickstartRequest(paths, catalog, 12345678);
        var result = GameLifecycle.CreateGameCore(store, request);
        Assert.That(result, Is.Not.Null, "CreateGameCore returned null");
        var game = result!.Value.game;
        var faction = result.Value.faction;
        game.Settings.EnforceSingleThread = true;

        var translator = new CommandTranslator(game);
        var sol = game.Systems.Single(s => s.ID == "system-sol");
        var luna = NameLookup.GetFirstEntityWithName(sol, "Luna");
        var ship = sol.GetAllEntitiesWithDataBlob<ShipInfoDB>()
            .Single(s => (s.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).GetName(faction.Id) == "Starship I");
        // Early Tech tutorial 1219: her captain starts ashore; this test gives a captain's orders, so seat them.
        if (!faction.TryGetDataBlob<Pulsar4X.Factions.FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Factions.FactionInfoDB));
        var officer = factionInfoDB.Commanders.First(c
            => (c.TryGetDataBlob<Pulsar4X.People.CommanderDB>(out var commanderDB) ? commanderDB : throw new KeyNotFoundException(nameof(Pulsar4X.People.CommanderDB))).Type == Pulsar4X.DataStructures.CommanderTypes.Navy);
        Assert.That(translator.Translate(faction, ship, new AssignCaptainCommand(ship.Id, officer.Id)).Accepted, Is.True);

        var move = translator.Translate(faction, ship, new MoveToBodyCommand(ship.Id, luna.Id));
        Assert.That(move.Accepted, Is.True, move.RejectionReason);
        if (!ship.TryGetDataBlob<GoalsDB>(out var goalsDB)) throw new KeyNotFoundException(nameof(GoalsDB));
        var moveGoal = goalsDB.ActiveGoal!;
        var survey = translator.Translate(faction, ship, new GeoSurveyCommand(ship.Id, luna.Id));
        Assert.That(survey.Accepted, Is.True, survey.RejectionReason);

        var start = game.TimePulse.GameGlobalDateTime;
        if (!luna.TryGetDataBlob<GeoSurveyableDB>(out var surveyed)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
        // EarlyTech ships cap at L1; this test is about the move being replaced by the survey, not L2.
        while (!surveyed.HasLevel(faction.Id, 1) && game.TimePulse.GameGlobalDateTime < start + TimeSpan.FromDays(130))
        {
            game.TimePulse.TimeStep(game.TimePulse.GameGlobalDateTime + TimeSpan.FromDays(10));
            game.TimePulse.WaitUntilStopped();
            Assert.That(game.TimePulse.LastFault, Is.Null, game.TimePulse.LastFault?.Report);
        }

        Assert.That(ship.GetSOIParentEntity(), Is.EqualTo(luna), "ship should be in Luna's SOI");
        if (!ship.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        var queue = actionQueueDB.ActionList.ToList();
        if (!ship.TryGetDataBlob<GoalsDB>(out var goals)) throw new KeyNotFoundException(nameof(GoalsDB));
        string describe = $"goal {goals.GivenGoal?.Type} {goals.GivenGoal?.Status} '{goals.GivenGoal?.Message}', queue: "
            + string.Join(" | ", queue.Select(a => $"{a.Name}[{a.Status}] {a.Details}"));
        Assert.That(queue.Any(a => a is SoiTransferAction), Is.False, "a finished Transfer is still on the queue; " + describe);
        Assert.That(surveyed.HasLevel(faction.Id, 1), Is.True, "Luna L1 survey did not complete; " + describe);
        Assert.That(goals.GivenGoal?.Status, Is.EqualTo(GoalStatus.Completed), describe);

        // The started Earth-Luna transfer finished; the move goal was closed, not left Active.
        Assert.That(moveGoal.Status, Is.EqualTo(GoalStatus.Failed));
        Assert.That(moveGoal.Message, Is.EqualTo("replaced by a new order"));
    }
}
