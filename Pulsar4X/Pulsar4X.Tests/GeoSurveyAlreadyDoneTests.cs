using System.Linq;
using System.Collections.Generic;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Names;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// Playthrough 2026-12-06 finding 3: a second survey of Luna by Starship I (surface surveyor only,
/// Luna already at L1) was accepted, then the goal finished at once and the order vanished.
/// It is refused now.
/// </summary>
[TestFixture]
[NonParallelizable]
public class GeoSurveyAlreadyDoneTests
{
    [Test, Timeout(180000)]
    public void SurveyOfBodyAlreadyAtShipTier_IsRefused()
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
        Assert.That(GeoSurveyLevels.ShipSurveyTier(ship), Is.EqualTo(1));

        if (!luna.TryGetDataBlob<GeoSurveyableDB>(out var geoSurveyableDB)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
        geoSurveyableDB.SurveyLevel[faction.Id] = 1;
        var previousGoal = ship.TryGetDataBlob<GoalsDB>(out var before) ? before.GivenGoal : null;

        var survey = translator.Translate(faction, ship, new GeoSurveyCommand(ship.Id, luna.Id));

        Assert.That(survey.Accepted, Is.False, "an already-surveyed body should be refused");
        Assert.That(survey.RejectionReason, Is.EqualTo("Nothing to geo-survey here."));
        var after = ship.TryGetDataBlob<GoalsDB>(out var goals) ? goals.GivenGoal : null;
        Assert.That(after, Is.SameAs(previousGoal), "a refused survey should leave the ship's order alone");
    }
}
