using System.Linq;
using System.Collections.Generic;
using GameEngine.Engine.Orders;
using GameEngine.People;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Comms;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Extensions;
using Pulsar4X.Datablobs;
using Pulsar4X.Factions;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Industry;
using Pulsar4X.People;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// The first-steps tutorial on the Early Tech start, through the server the client uses: the orders it asks for
/// (a geo survey of Luna plotted for the captainless Starship I) finish their steps.
/// One Early Tech quickstart for the fixture; each test starts with no comms on the player faction.
/// The later steps, which need the survey finished and a captain seated, are in <see cref="TutorialEarlyTechFlowTests"/>.
/// </summary>
[TestFixture]
[NonParallelizable]
public class TutorialEarlyTechTests
{
    Game _game = null!;
    Entity _player = null!;
    EngineGameServer _server = null!;
    PlayerSession _session;

    [OneTimeSetUp]
    public void CreateGame()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.EarlyTech");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345))!.Value;
        _game = created.game;
        _game.Settings.EnforceSingleThread = true;
        _player = created.faction;
        _server = new EngineGameServer(_game);
        var connect = _server.Connect(new ConnectRequest { FactionId = _player.Id });
        Assert.That(connect.Success, Is.True, connect.FailureReason);
        _session = connect.Session;
    }

    [OneTimeTearDown]
    public void Dispose() => _server.Dispose();

    [SetUp]
    public void ClearComms()
    {
        if (_player.HasDataBlob<FactionCommsDB>())
            _player.RemoveDataBlob<FactionCommsDB>();
    }

    CommandResult Submit(GameCommand command) => _server.SubmitCommand(_session, command);

    CommsSnapshot Projected() => new GameProjector(_game).ProjectComms(_player.Id);

    void RunTo(string stepId)
    {
        Assert.That(Submit(new StartTutorialCommand(_player.Id)).Accepted, Is.True);
        while (Projected().TutorialStepId is { } current && current != stepId)
            Assert.That(Submit(new AdvanceTutorialCommand(_player.Id, current)).Accepted, Is.True, current);
        Assert.That(Projected().TutorialStepId, Is.EqualTo(stepId));
    }

    Entity HomeColony => (_player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB))).Colonies.First(c => c.IsValid);

    [Test]
    public void FactorySteps_AFacilityWithoutAHead_LeavesTheRefineryEmpty_ThenAHead()
    {
        var earth = HomeColony;
        Assert.That(IndustrySeat.HasHead(earth), Is.False, "the start has no industry head");
        var refinery = TutorialDirector.TutorialLine(_player, TutorialDirector.TutorialItemId, out var refineryId);
        Assert.That(refinery, Is.Not.Null, "Earth has a line that makes the tutorial item");
        Assert.That(refinery!.Name, Is.EqualTo("Refinery"));
        var factory = TutorialDirector.TutorialLine(_player, TutorialDirector.TutorialFacilityId, out var factoryId);
        Assert.That(factory, Is.Not.Null, "Earth has a line that builds the tutorial facility");
        Assert.That(factory!.Name, Is.EqualTo("Factory"));

        RunTo("first-job");
        var comms = Projected();
        var firstJob = comms.Messages.Single(m => m.TutorialStepId == "first-job");
        if (!earth.TryGetDataBlob<AdminSpaceDB>(out var adminSpaceDB)) throw new KeyNotFoundException(nameof(AdminSpaceDB));
        Assert.That(firstJob.SpeakerEntityId, Is.EqualTo(adminSpaceDB.CommanderSeats.First(s => s.CommanderID >= 0).CommanderID));
        if (!_player.TryGetDataBlob<FactionInfoDB>(out var playerInfo)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(firstJob.Body, Does.Contain(playerInfo.ComponentDesigns[TutorialDirector.TutorialFacilityId].Name).And.Contain("Factory").And.Contain("Plastic").And.Not.Contain("{"));
        Assert.That(comms.TutorialTargets, Does.Contain("production-new-job:" + factoryId)
            .And.EndWith("production-queue:" + TutorialDirector.TutorialFacilityId));

        Assert.That(Submit(new QueueIndustryJobCommand(earth.Id, factoryId, TutorialDirector.TutorialFacilityId, 1, false, false)).Accepted, Is.True,
            "Earth can queue the sensor on day one, without a head");
        Assert.That(Projected().TutorialStepId, Is.EqualTo("industry-head"), "the queued job finishes the step");
        if (!earth.TryGetDataBlob<IndustryAbilityDB>(out var industryAbilityDB)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
        Assert.That(industryAbilityDB.ProductionLines[refineryId].Jobs, Is.Empty,
            "with no head, nothing is queued on the refinery for the sensor's plastic");
        Assert.That(Projected().Messages.Single(m => m.TutorialStepId == "industry-head").Body, Does.Contain("Refinery").And.Not.Contain("{"));

        Assert.That(Submit(new SeatIndustryHeadCommand(earth.Id, SpareCivilian().Id)).Accepted, Is.True, "a starting civilian can be appointed");
        Assert.That(Projected().TutorialStepId, Is.EqualTo("warehouse"), "the warehouse steps follow the head");
    }

    [Test]
    public void WarehouseSteps_MakeIsSetToTheAskedLevel_ThenAMarketHead_ThenTheMarketSliders_ThenTheShip()
    {
        var earth = HomeColony;
        RunTo("warehouse-industry");
        var comms = Projected();
        var step = comms.Messages.Single(m => m.TutorialStepId == "warehouse-industry");
        Assert.That(step.Body, Does.Contain("Make").And.Contain("Recycle").And.Contain("50").And.Not.Contain("{"));
        Assert.That(comms.TutorialStepTrigger, Is.EqualTo(TutorialTrigger.MakeTargetSet), "no Next: the slider finishes the step");
        Assert.That(comms.TutorialTargets, Does.Contain("stock-location:" + earth.Id).And.EndWith("warehouse-slider:plastic"));
        Assert.That(MarketSeat.HasHead(earth), Is.False, "the start has no market head");

        if (!IndustrySeat.HasHead(earth))
            Assert.That(Submit(new SeatIndustryHeadCommand(earth.Id, SpareCivilian().Id)).Accepted, Is.True);
        Assert.That(Submit(new SetStockRangeCommand(earth.Id, TutorialDirector.TutorialItemId, null, 40, null, null)).Accepted, Is.True);
        Assert.That(Projected().TutorialStepId, Is.EqualTo("warehouse-industry"), "another level does not finish the step");
        Assert.That(Submit(new SetStockRangeCommand(earth.Id, TutorialDirector.TutorialItemId, null, TutorialDirector.TutorialMakeTarget, null, null)).Accepted, Is.True);
        Assert.That(Projected().TutorialStepId, Is.EqualTo("market-head"), "Make at the asked level finishes the step");

        Assert.That(Submit(new SeatMarketHeadCommand(earth.Id, SpareCivilian().Id)).Accepted, Is.True);
        comms = Projected();
        Assert.That(comms.TutorialStepId, Is.EqualTo("warehouse-market"), "seating the market head finishes the step");
        Assert.That(comms.Messages.Single(m => m.TutorialStepId == "warehouse-market").Body, Does.Contain("Buy").And.Contain("Sell"));

        Assert.That(Submit(new AdvanceTutorialCommand(_player.Id, "warehouse-market")).Accepted, Is.True);
        var ship = Projected().Messages.Single(m => m.TutorialStepId == "ship");
        Assert.That(ship.SpeakerRole, Is.EqualTo(CommsSpeakerRole.Administrator), "Starship I has no captain yet: the Colony Head brings her in");
        Assert.That(ship.SpeakerTitle, Does.Contain("Administrator"));
        Assert.That(ship.FocusEntityId, Is.EqualTo(StarshipI.Id), "the step is about Starship I, captain or not");
        Assert.That(ship.Body, Does.Contain("her captain is still ashore"), "Starship I has nobody in the chair (playtest 1223: only then)");
    }

    Entity StarshipI => TutorialDirector.TutorialShip(_player)!;

    Entity SpareCivilian() => (_player.TryGetDataBlob<FactionInfoDB>(out var playerFactionInfoDB) ? playerFactionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB))).Commanders
        .First(c => (c.TryGetDataBlob<CommanderDB>(out var commanderDB) ? commanderDB : throw new KeyNotFoundException(nameof(CommanderDB))).Type == Pulsar4X.DataStructures.CommanderTypes.Civilian && (c.TryGetDataBlob<CommanderDB>(out var cCommanderDB) ? cCommanderDB : throw new KeyNotFoundException(nameof(CommanderDB))).AssignedTo < 0);

    [Test]
    public void StarshipI_StartsWithItsCaptainAshore_AndWithoutCargoHoldOrShuttlebay()
    {
        var ship = StarshipI;
        Assert.That(ship.GetName(_player.Id), Is.EqualTo("Starship I"), "the tutorial ship is found without a captain");
        Assert.That(ShipCrew.NoCaptain(ship), Is.True, "her captain starts ashore");
        Assert.That(ship.HasGeoSurveyAbility(), Is.True, "she keeps her geo surveyor");
        Assert.That(ship.HasDataBlob<CargoStorageDB>() && (ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB) ? cargoStorageDB : throw new KeyNotFoundException(nameof(CargoStorageDB))).TypeStores.ContainsKey("general-storage"),
            Is.False, "no cargo hold");
        if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        Assert.That(componentInstancesDB.AllComponents.Values.Any(c => c.Design.HasAttribute<CargoTransferAtb>()),
            Is.False, "no shuttle bay");
        if (!_player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var design = factionInfoDB.ShipDesigns["early-ship-design-starship"];
        Assert.That(design.Components.Select(c => c.design.UniqueID),
            Has.No.Member("default-design-cargo-hold-1t").And.No.Member("default-design-shuttlebay-light-1"));

        if (!_player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB2)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var officers = factionInfoDB2.Commanders
            .Where(c => (c.TryGetDataBlob<CommanderDB>(out var commanderDB) ? commanderDB : throw new KeyNotFoundException(nameof(CommanderDB))).Type == Pulsar4X.DataStructures.CommanderTypes.Navy).ToList();
        Assert.That(officers.Count(c => (c.TryGetDataBlob<CommanderDB>(out var commanderDB2) ? commanderDB2 : throw new KeyNotFoundException(nameof(CommanderDB))).AssignedTo < 0), Is.GreaterThanOrEqualTo(1),
            "the captain waits ashore, free to be seated");
    }

    [Test]
    public void SurveyStep_IsTheColonyHeads_AndTheCaptainlessStarshipPlotsTheTripAndTheSurvey()
    {
        var ship = StarshipI;
        var moon = TutorialDirector.HomeMoon(_player)!;
        Assert.That(moon.GetName(_player.Id), Is.EqualTo("Luna"));
        Assert.That(ship.GetSOIParentEntity(), Is.Not.EqualTo(moon), "Starship I starts away from Luna");

        RunTo("survey");
        var comms = Projected();
        var survey = comms.Messages.Single(m => m.TutorialStepId == "survey");
        Assert.That(survey.SpeakerRole, Is.EqualTo(CommsSpeakerRole.Administrator), "the Colony Head, not a captain");
        if (!HomeColony.TryGetDataBlob<AdminSpaceDB>(out var homeColonyAdminSpaceDB)) throw new KeyNotFoundException(nameof(AdminSpaceDB));
        Assert.That(survey.SpeakerEntityId, Is.EqualTo(homeColonyAdminSpaceDB.CommanderSeats.First(s => s.CommanderID >= 0).CommanderID));
        Assert.That(survey.Title, Is.EqualTo("Survey Luna"));
        Assert.That(survey.FocusEntityId, Is.EqualTo(ship.Id));
        Assert.That(comms.TutorialTargets, Does.Contain("fleet-plot:GeoSurvey").And.EndWith("geosurvey-button:" + moon.Id),
            "the captainless Actions list's Geo survey row, then Luna");

        var order = Submit(new GeoSurveyCommand(ship.Id, moon.Id));
        Assert.That(order.Accepted, Is.True, order.RejectionReason);
        if (!ship.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        var queue = actionQueueDB.ActionList.ToList();
        int surveyAt = queue.FindIndex(a => a is GeoSurveyOrder s && s.Target == moon);
        Assert.That(surveyAt, Is.GreaterThan(0), "the trip to Luna is plotted first, then the survey");
        Assert.That(!ship.TryGetDataBlob<GoalsDB>(out var goals) || goals.GivenGoal == null, Is.True, "a plot, not a captain's goal");

        comms = Projected();
        Assert.That(comms.TutorialStepId, Is.EqualTo("time"), "the plotted survey finishes the step without the clock moving");
        Assert.That(comms.TutorialStepTrigger, Is.EqualTo(TutorialTrigger.SurveyFinished));
        Assert.That(comms.Messages.Single(m => m.TutorialStepId == "time").SpeakerRole, Is.EqualTo(CommsSpeakerRole.Administrator));
        Assert.That(TutorialDirector.Check(_player, _game.TimePulse.GameGlobalDateTime + System.TimeSpan.FromHours(1)), Is.False,
            "the clock alone does not finish it: the survey must be in");
    }

    [Test]
    public void Skip_StopsTheShipSteps()
    {
        RunTo("captain");
        Assert.That(Submit(new SkipTutorialCommand(_player.Id)).Accepted, Is.True);
        var comms = Projected();
        Assert.That(comms.TutorialState, Is.EqualTo(TutorialState.Skipped));
        Assert.That(comms.TutorialStepId, Is.Null);
        Assert.That(comms.Messages.Where(m => m.Category == CommsCategory.Tutorial).All(m => m.Dismissed), Is.True);
        Assert.That(Submit(new AdvanceTutorialCommand(_player.Id, "captain")).Accepted, Is.False, "a skipped tutorial does not move on");
        Assert.That(TutorialDirector.Check(_player, _game.TimePulse.GameGlobalDateTime), Is.False);
        Assert.That(Submit(new StartTutorialCommand(_player.Id)).Accepted, Is.False, "and does not restart");
    }
}
