using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Comms;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;

namespace Pulsar4X.Tests;

/// <summary>
/// The first-steps tutorial on the Early Tech start, through the server the client uses: the orders it asks for
/// (a geo survey of Luna by Starship I) finish their steps.
/// One Early Tech quickstart for the fixture; each test starts with no comms on the player faction.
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

    [Test]
    public void SurveyStep_IsStarshipIsCaptain_AndFinishesWhenLunaIsOrderedSurveyed()
    {
        var ship = TutorialDirector.TutorialShip(_player)!;
        var moon = TutorialDirector.HomeMoon(_player)!;
        Assert.That(ship.GetName(_player.Id), Is.EqualTo("Starship I"));
        Assert.That(moon.GetName(_player.Id), Is.EqualTo("Luna"));

        RunTo("survey");
        var comms = Projected();
        var survey = comms.Messages.Single(m => m.TutorialStepId == "survey");
        Assert.That(survey.SpeakerRole, Is.EqualTo(CommsSpeakerRole.Captain));
        Assert.That(survey.SpeakerTitle, Does.Contain("Starship I"), "Starship I's own captain speaks");
        Assert.That(survey.SpeakerEntityId, Is.GreaterThanOrEqualTo(0));
        Assert.That(survey.Title, Is.EqualTo("Survey Luna"));
        Assert.That(comms.TutorialTargets, Does.EndWith("geosurvey-button:" + moon.Id));

        Assert.That(Submit(new GeoSurveyCommand(ship.Id, moon.Id)).Accepted, Is.True, "Luna still needs a survey at the start");
        Assert.That(Projected().TutorialStepId, Is.Not.EqualTo("survey"), "the order finishes the step without the clock moving");
    }
}
