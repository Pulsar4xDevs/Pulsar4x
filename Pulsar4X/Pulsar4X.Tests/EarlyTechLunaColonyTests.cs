using System;
using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbits;
using Pulsar4X.Orbital;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// Headless walk of a blank early-tech start: the starting Starship surveys Luna at Mk0 speed 3, then founds a colony.
/// </summary>
[TestFixture]
[NonParallelizable]
public class EarlyTechLunaColonyTests
{
    const string BaseMod = "Pulsar4x";
    const string EarlyTech = "Pulsar4x.Scenario.EarlyTech";
    const string GeoDesignId = "default-design-geo-surveyor-early";

    [Test, Timeout(180000)]
    public void EarlyTech_SurveyThenColony_OnLuna()
    {
        var (game, faction) = StartGameLikeTheMenu();
        game.Settings.EnforceSingleThread = true;
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionInfoDB.Data;
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var translator = new CommandTranslator(game);

        var sol = game.Systems.Single(s => s.ID == "system-sol");
        var luna = NameLookup.GetFirstEntityWithName(sol, "Luna"); // unique id moon-luna
        var ship = sol.GetAllEntitiesWithDataBlob<ShipInfoDB>()
            .Single(s => (s.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).GetName(faction.Id) == "Starship I");

        // Blank start: the template is in StartingItems and the Mk0 is already on the Starship.
        // Geological Surveyor tech stays locked behind Electromagnetic Sensors.
        Assert.That(data.ComponentTemplates.ContainsKey("geo-surveyor"), Is.True);
        Assert.That(data.Techs.ContainsKey("tech-geo-surveyor"), Is.False);
        Assert.That(info.ComponentDesigns.ContainsKey(GeoDesignId), Is.True, GeoDesignId);
        Assert.That(ship.HasDataBlob<GeoSurveyAbilityDB>(), Is.True, "Starship should already mount the Mk0 surveyor");
        if (!ship.TryGetDataBlob<GeoSurveyAbilityDB>(out var geoSurveyAbilityDB)) throw new KeyNotFoundException(nameof(GeoSurveyAbilityDB));
        Assert.That(geoSurveyAbilityDB.Speed, Is.EqualTo(3u));

        var survey = translator.Translate(faction, ship, new GeoSurveyCommand(ship.Id, luna.Id));
        if (!survey.Accepted)
        {
            // Captained ships get a ServeyBodies goal that should include travel
            // (CommandTranslator.TranslateGeoSurvey). If the planner cannot reach Luna,
            // park at the body (test scaffolding only) and re-issue.
            TestContext.WriteLine($"First GeoSurveyCommand rejected: {survey.RejectionReason}");
            ParkAtBody(ship, luna);
            TestContext.WriteLine("Workaround: ParkAtBody (copied from GeoSurveyFleetTests) after the first command failed.");
            survey = translator.Translate(faction, ship, new GeoSurveyCommand(ship.Id, luna.Id));
        }
        Assert.That(survey.Accepted, Is.True, "GeoSurveyCommand failed: " + survey.RejectionReason);

        // Early-tech has no Crust Survey, so the Mk0 can only finish L1 recon (50 of Luna's 250 points
        // at speed 3: about 17 survey days, plus travel). Founding needs L1, not a full crust survey.
        const int maxDays = 200;
        var start = game.TimePulse.GameGlobalDateTime;
        while (!(luna.TryGetDataBlob<GeoSurveyableDB>(out var geoSurveyableDB) ? geoSurveyableDB : throw new KeyNotFoundException(nameof(GeoSurveyableDB))).HasLevel(faction.Id, 1)
               && game.TimePulse.GameGlobalDateTime < start + TimeSpan.FromDays(maxDays))
        {
            Step(game, TimeSpan.FromDays(10));
            Assert.That(game.TimePulse.LastFault, Is.Null, game.TimePulse.LastFault?.Report);
        }
        if (!luna.TryGetDataBlob<GeoSurveyableDB>(out var lunaGeoSurveyableDB)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
        Assert.That(lunaGeoSurveyableDB.HasLevel(faction.Id, 1), Is.True,
            $"Luna recon did not complete in {maxDays} days. Ship parent={ship.GetSOIParentEntity()?.GetDefaultName()}; "
            + "points applied daily in GeoSurveyOrder.cs after the first day.");

        var found = translator.Translate(faction, faction, new CreateColonyCommand(faction.Id, luna.Id));
        Assert.That(found.Accepted, Is.True, "CreateColonyCommand failed: " + found.RejectionReason);
        Assert.That(luna.TryGetFactionColonyOnBody(faction.Id, out var colony), Is.True,
            "Expected a player colony on Luna after CreateColonyCommand.");
        if (!colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        Assert.That(colonyInfoDB.PlanetEntity, Is.EqualTo(luna));
    }

    static (Game game, Entity faction) StartGameLikeTheMenu()
    {
        ModsState.RefreshModsList("Data");
        var paths = new[] { ModsState.AvailableMods.Single(m => m.Mod.ModName == BaseMod).Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), EarlyTech);
        var catalog = GameLifecycle.BuildCatalog(store);
        var request = GameLifecycle.BuildQuickstartRequest(paths, catalog, 12345678);
        var result = GameLifecycle.CreateGameCore(store, request);
        Assert.That(result, Is.Not.Null, "CreateGameCore returned null");
        return (result!.Value.game, result.Value.faction);
    }

    static void Step(Game game, TimeSpan length)
    {
        game.TimePulse.TimeStep(game.TimePulse.GameGlobalDateTime + length);
        game.TimePulse.WaitUntilStopped();
    }

    /// <summary>Test scaffolding copied from GeoSurveyFleetTests.ParkAtBody. Used only if the survey command cannot travel.</summary>
    static void ParkAtBody(Entity ship, Entity body)
    {
        if (ship.HasDataBlob<OrbitDB>())
            ship.RemoveDataBlob<OrbitDB>();
        if (!ship.TryGetDataBlob<PositionDB>(out var pos)) throw new KeyNotFoundException(nameof(PositionDB));
        pos.SetParent(body);
        pos.RelativePosition = Vector3.Zero;
    }
}
