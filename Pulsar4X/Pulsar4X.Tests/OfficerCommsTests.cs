using System;
using System.Collections.Generic;
using System.Linq;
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
using Pulsar4X.Factions;
using Pulsar4X.Names;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// Officer comms: messages spoken by the faction's real administrator or a ship's captain (or an office when the post
/// is empty), posting, dedupe, read and dismiss through the server, the projection, and the first-steps tutorial.
/// One Warp Tech quickstart for the fixture; each test starts with no comms on the player faction.
/// </summary>
[TestFixture]
[NonParallelizable]
public class OfficerCommsTests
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
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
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

    DateTime Now => _game.TimePulse.GameGlobalDateTime;

    Entity HomeColony => (_player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB))).Colonies.First(c => c.IsValid);

    int ChairHolder(Entity colony)
        => (colony.TryGetDataBlob<AdminSpaceDB>(out var adminSpaceDB) ? adminSpaceDB : throw new KeyNotFoundException(nameof(AdminSpaceDB))).CommanderSeats.First(s => s.CommanderID >= 0).CommanderID;

    CommandResult Submit(GameCommand command) => _server.SubmitCommand(_session, command);

    CommsSnapshot Projected() => new GameProjector(_game).ProjectComms(_player.Id);

    // ----- speakers -----

    [Test]
    public void Administrator_IsWhoeverSitsTheHomeColonyChair()
    {
        var colony = HomeColony;
        int admin = ChairHolder(colony);

        var speaker = CommsSpeakerResolver.Resolve(_player, CommsSpeakerRole.Administrator);

        Assert.That(speaker.EntityId, Is.EqualTo(admin));
        if (!colony.TryGetDataBlob<Pulsar4X.Names.NameDB>(out var nameDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Names.NameDB));
        Assert.That(speaker.Title, Is.EqualTo($"Administrator of {nameDB.GetName(_player.Id)}"));
        Assert.That(speaker.PortraitSeed, Is.Not.EqualTo(0));
        Assert.That(speaker.PortraitRole, Is.EqualTo(PortraitRoles.Administrator));
    }

    [Test]
    public void Captain_IsTheNamedShipsCaptain_OrAFlagshipsWhenNoneIsNamed()
    {
        var ships = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            .Where(s => s.FactionOwnerID == _player.Id && (s.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB) ? shipInfoDB : throw new KeyNotFoundException(nameof(ShipInfoDB))).CommanderID >= 0).ToList();
        Assert.That(ships.Count, Is.GreaterThanOrEqualTo(2), "the quickstart has captained ships");
        var named = ships.Last();

        var speaker = CommsSpeakerResolver.Resolve(_player, CommsSpeakerRole.Captain, named);
        if (!named.TryGetDataBlob<ShipInfoDB>(out var namedShipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
        Assert.That(speaker.EntityId, Is.EqualTo(namedShipInfoDB.CommanderID));
        Assert.That(speaker.Title, Does.StartWith("Captain, "));
        Assert.That(speaker.PortraitRole, Is.EqualTo(PortraitRoles.Captain));

        var fallbackShip = CommsSpeakerResolver.CaptainedShip(_player);
        Assert.That(fallbackShip, Is.Not.Null);
        var unnamed = CommsSpeakerResolver.Resolve(_player, CommsSpeakerRole.Captain);
        if (!fallbackShip!.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB2)) throw new KeyNotFoundException(nameof(ShipInfoDB));
        Assert.That(unnamed.EntityId, Is.EqualTo(shipInfoDB2.CommanderID));
    }

    [Test]
    public void AFactionWithNoPeople_IsSpokenForByAnOffice_AndCanStillBePosted()
    {
        var empty = FactionFactory.CreateFaction(_game, "Nobody Home");

        foreach (var role in Enum.GetValues<CommsSpeakerRole>())
        {
            var speaker = CommsSpeakerResolver.Resolve(empty, role);
            Assert.That(speaker.IsPerson, Is.False, role.ToString());
            Assert.That(speaker.PortraitSeed, Is.EqualTo(0));
            Assert.That(speaker.Name, Is.Not.Empty);
        }

        var message = FactionComms.PostFromCaptain(empty, CommsCategory.Event, "Hello", "Anyone?", Now);
        Assert.That(message.SpeakerEntityId, Is.EqualTo(-1));
        Assert.That(message.SpeakerName, Is.EqualTo("Fleet Operations"));
        Assert.That(TutorialDirector.Start(empty, Now), Is.Null, "the tutorial runs with no colony or ship too");
    }

    // ----- posting, read, dismiss -----

    [Test]
    public void APostWithAKeyAlreadyUsed_IsNotPostedAgain()
    {
        var first = FactionComms.PostFromAdministrator(_player, CommsCategory.Alert, "Rock", "Incoming.", Now, dedupeKey: "rock:1");
        var second = FactionComms.PostFromAdministrator(_player, CommsCategory.Alert, "Rock", "Incoming again.", Now, dedupeKey: "rock:1");
        FactionComms.PostFromAdministrator(_player, CommsCategory.Alert, "Rock", "Another rock.", Now, dedupeKey: "rock:2");

        Assert.That(second, Is.SameAs(first));
        Assert.That(FactionComms.Of(_player).Messages.Count, Is.EqualTo(2));
    }

    [Test]
    public void PreviewReadAndDismiss_GoThroughTheServer_AndArePushed()
    {
        var pushed = new List<CommsSnapshot>();
        using var sub = _server.Subscribe(_session, e => { if (e.Type == GameEventType.CommsChanged && e.Comms != null) pushed.Add(e.Comms); });
        Assert.That(pushed, Is.Not.Empty, "comms are in the initial state");
        pushed.Clear();

        Assert.That(Submit(new PostCommsPreviewCommand(_player.Id, CommsPreviewKind.CaptainTransmission)).Accepted, Is.True);
        var message = pushed.Last().Messages.Single();
        Assert.That(message.SpeakerRole, Is.EqualTo(CommsSpeakerRole.Captain));
        Assert.That(message.SpeakerEntityId, Is.GreaterThanOrEqualTo(0));
        Assert.That(message.FocusEntityId, Is.Not.Null, "a captain's message focuses their ship");
        Assert.That(message.FocusSystemId, Is.Not.Null);
        Assert.That(pushed.Last().UnreadCount, Is.EqualTo(1));

        Assert.That(Submit(new MarkCommsReadCommand(_player.Id, message.Id)).Accepted, Is.True);
        Assert.That(pushed.Last().Messages.Single().Read, Is.True);
        Assert.That(pushed.Last().UnreadCount, Is.EqualTo(0));
        Assert.That(pushed.Last().Messages.Single().Dismissed, Is.False);

        Assert.That(Submit(new DismissCommsCommand(_player.Id, message.Id)).Accepted, Is.True);
        Assert.That(pushed.Last().Messages.Single().Dismissed, Is.True);

        Assert.That(Submit(new DismissCommsCommand(_player.Id, 9999)).Accepted, Is.False, "unknown message");
        Assert.That(Submit(new DismissCommsCommand(HomeColony.Id, message.Id)).Accepted, Is.False, "comms target the faction");
    }

    [Test]
    public void AsteroidAlert_ComesFromTheAdministrator_FocusesTheRock_AndIsPostedOnce()
    {
        if (!HomeColony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        var rock = colonyInfoDB.PlanetEntity;
        var alert = CommsBriefings.AsteroidAlert(_player, rock, Now);
        CommsBriefings.AsteroidAlert(_player, rock, Now);

        Assert.That(alert.SpeakerEntityId, Is.EqualTo(ChairHolder(HomeColony)));
        Assert.That(alert.Category, Is.EqualTo(CommsCategory.Alert));
        Assert.That(alert.FocusEntityId, Is.EqualTo(rock.Id));
        Assert.That(FactionComms.Of(_player).Messages.Count, Is.EqualTo(1));
    }

    // ----- captains about their orders (goals-memory-and-convenience.md, phase 7) -----

    /// <summary>A captained ship of the faction with nothing remembered.</summary>
    Entity ShipOf(int factionId)
    {
        var ship = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            .First(s => s.FactionOwnerID == factionId && s.Blob<ShipInfoDB>().CommanderID >= 0);
        ship.SetDataBlob(new GoalsDB());
        return ship;
    }

    List<Entity> Planets(Entity ship)
        => new[] { "Venus", "Mars", "Jupiter" }.Select(name => NameLookup.GetFirstEntityWithName((StarSystem)ship.Manager!, name)).ToList();

    void Fail(Entity ship, Entity target, DateTime at, string message = "an action failed", bool selfChosen = false)
    {
        GoalMemory.NoteOutcome(ship, new Goal(GoalType.MoveTo)
        {
            TargetEntityID = target.Id, Status = GoalStatus.Failed, Message = message, SelfChosen = selfChosen,
        }, at);
        _game.CaptainReports.Post(_game);
    }

    [Test]
    public void ATargetThatFailsAThirdTime_IsReportedOnce_ByItsCaptain()
    {
        var ship = ShipOf(_player.Id);
        var planet = Planets(ship)[0];
        Fail(ship, planet, Now);
        Fail(ship, planet, Now);
        Assert.That(FactionComms.Of(_player).Messages, Is.Empty);

        Fail(ship, planet, Now);
        Fail(ship, planet, Now);

        var message = FactionComms.Of(_player).Messages.Single();
        Assert.That(message.Category, Is.EqualTo(CommsCategory.Event));
        Assert.That(message.SpeakerEntityId, Is.EqualTo(ship.Blob<ShipInfoDB>().CommanderID));
        Assert.That(message.FocusEntityId, Is.EqualTo(planet.Id));
        Assert.That(message.Body, Does.Contain($"tried {planet.GetName(_player.Id)} three times").And.Contain("an action failed"));
    }

    [Test]
    public void OneShip_ReportsAtMostOnceIn30Days()
    {
        var ship = ShipOf(_player.Id);
        var planets = Planets(ship);
        var days = new[] { 0, 29, 31 };
        for (int i = 0; i < days.Length; i++)
        {
            for (int n = 0; n < 3; n++)
                Fail(ship, planets[i], Now.AddDays(days[i]));
        }

        var messages = FactionComms.Of(_player).Messages;
        Assert.That(messages.Select(m => m.FocusEntityId), Is.EqualTo(new[] { planets[0].Id, planets[2].Id }));
    }

    [Test]
    public void AGivenOrderThatLacksFuel_IsReported_AJobTheCaptainChoseIsNot()
    {
        const string short_ = "needs 5,000 m/s Δv, have 3,000 m/s";
        var ship = ShipOf(_player.Id);
        Fail(ship, Planets(ship)[0], Now, short_, selfChosen: true);
        Assert.That(FactionComms.Of(_player).Messages, Is.Empty);

        Fail(ship, Planets(ship)[1], Now, short_);
        var message = FactionComms.Of(_player).Messages.Single();
        Assert.That(message.Title, Is.EqualTo("Not enough fuel"));
        Assert.That(message.Body, Does.Contain(short_));
    }

    [Test]
    public void AComputerFactionsCaptain_ReportsNothing()
    {
        var other = _game.Factions.Values.Single(f => f.Blob<NameDB>().DefaultName == "Luna Concord");
        var ship = ShipOf(other.Id);
        for (int n = 0; n < 3; n++)
            Fail(ship, Planets(ship)[0], Now, "needs 5,000 m/s Δv, have 3,000 m/s");

        Assert.That(ship.Blob<GoalsDB>().Memory!.Entries.Single().Times, Is.EqualTo(3), "remembered all the same");
        Assert.That(other.TryGetDataBlob<FactionCommsDB>(out var comms) && comms.Messages.Count > 0, Is.False);
        Assert.That(FactionComms.Of(_player).Messages, Is.Empty);
    }

    // ----- tutorial -----

    [Test]
    public void Tutorial_StepsInOrder_RefusesAStaleStep_AndCompletes()
    {
        Assert.That(Projected().TutorialOffered, Is.True, "a new game offers the tutorial");
        Assert.That(Submit(new StartTutorialCommand(_player.Id)).Accepted, Is.True);
        Assert.That(Submit(new StartTutorialCommand(_player.Id)).Accepted, Is.False, "starts once");

        var comms = Projected();
        Assert.That(comms.TutorialOffered, Is.False);
        Assert.That(comms.TutorialStepId, Is.EqualTo("welcome"));
        Assert.That(comms.TutorialStepNumber, Is.EqualTo(1));
        var welcome = comms.Messages.Single();
        Assert.That(welcome.SpeakerEntityId, Is.EqualTo(ChairHolder(HomeColony)));
        Assert.That(welcome.FocusEntityId, Is.Null, "the welcome names nothing to find");
        Assert.That(welcome.Body, Does.Not.Contain("{"), "placeholders are filled");

        Assert.That(Submit(new AdvanceTutorialCommand(_player.Id, "find-home")).Accepted, Is.False, "not the current step");
        Assert.That(Submit(new AdvanceTutorialCommand(_player.Id, "welcome")).Accepted, Is.True);
        Assert.That(Submit(new AdvanceTutorialCommand(_player.Id, "welcome")).Accepted, Is.False, "a second click does not skip a step");
        comms = Projected();
        Assert.That(comms.TutorialStepId, Is.EqualTo("find-home"));
        Assert.That(comms.TutorialStepTrigger, Is.EqualTo(TutorialTrigger.FocusSelected));
        Assert.That(comms.Messages.Single(m => m.TutorialStepId == "welcome").Dismissed, Is.True);
        if (!HomeColony.TryGetDataBlob<ColonyInfoDB>(out var homeColonyColonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        var planet = homeColonyColonyInfoDB.PlanetEntity;
        var findHome = comms.Messages.Single(m => m.TutorialStepId == "find-home");
        Assert.That(findHome.FocusEntityId, Is.EqualTo(planet.Id), "the player is asked to select the home planet");
        Assert.That(findHome.Title, Does.Contain(planet.GetName(_player.Id)));

        Assert.That(Submit(new AdvanceTutorialCommand(_player.Id, "find-home")).Accepted, Is.True);
        comms = Projected();
        Assert.That(comms.TutorialStepId, Is.EqualTo("pin-zoom"));
        Assert.That(comms.TutorialStepTrigger, Is.EqualTo(TutorialTrigger.CameraPinned));
        Assert.That(comms.Messages.Single(m => m.TutorialStepId == "pin-zoom").FocusEntityId, Is.EqualTo(planet.Id));

        Assert.That(Submit(new AdvanceTutorialCommand(_player.Id, "pin-zoom")).Accepted, Is.True);
        Assert.That(Projected().TutorialStepTrigger, Is.EqualTo(TutorialTrigger.ColonyWindowOpened));
        Assert.That(Submit(new AdvanceTutorialCommand(_player.Id, "colony")).Accepted, Is.True);
        var tour = Projected().Messages.Single(m => m.TutorialStepId == "colony-tour");
        Assert.That(tour.SpeakerEntityId, Is.EqualTo(ChairHolder(HomeColony)),
            "opening Colony Management does not hand over to the captain: the colony official keeps speaking");
        while (Projected().TutorialStepId is { } next && next != "ship")
            Assert.That(Submit(new AdvanceTutorialCommand(_player.Id, next)).Accepted, Is.True, next);
        var ship = Projected().Messages.Single(m => m.TutorialStepId == "ship");
        Assert.That(ship.SpeakerRole, Is.EqualTo(CommsSpeakerRole.Administrator), "the colony official brings in the ship");
        Assert.That(ship.SpeakerEntityId, Is.EqualTo(ChairHolder(HomeColony)));
        Assert.That(ship.FocusEntityId, Is.EqualTo(TutorialDirector.TutorialShip(_player)!.Id));

        var seen = new List<string>();
        while (Projected().TutorialStepId is { } current)
        {
            seen.Add(current);
            Assert.That(Submit(new AdvanceTutorialCommand(_player.Id, current)).Accepted, Is.True, current);
        }
        comms = Projected();
        Assert.That(comms.TutorialState, Is.EqualTo(TutorialState.Completed));
        Assert.That(comms.TutorialStepId, Is.Null);
        Assert.That(seen.Last(), Is.EqualTo("done"));
        Assert.That(comms.Messages.Select(m => m.TutorialStepId).SkipWhile(id => id != "ship"), Is.EqualTo(seen),
            "a passed-over step posts no message");
        Assert.That(comms.Messages.All(m => m.Dismissed), Is.True);
    }

    [Test]
    public void Tutorial_PassesOverStepsAlreadyDone_InAStartWithACaptainedCargoShip()
    {
        // Warp Tech's first ship is captained and its designs carry cargo: those steps would finish one per tick and flash past.
        var ship = TutorialDirector.TutorialShip(_player)!;
        if (!ship.TryGetDataBlob<ShipInfoDB>(out var shipShipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
        Assert.That(shipShipInfoDB.CommanderID, Is.GreaterThanOrEqualTo(0), "the Warp Tech ship has a captain");
        var ids = TutorialDirector.Steps.Select(s => s.Id).ToList();
        TutorialDirector.Start(_player, Now);
        while (TutorialDirector.Current(FactionComms.Of(_player)) is { } step && ids.IndexOf(step.Id) <= ids.IndexOf("build"))
            Assert.That(TutorialDirector.Advance(_player, step.Id, Now), Is.Null, step.Id);

        var posted = FactionComms.Of(_player).Messages.Select(m => m.TutorialStepId).ToList();
        Assert.That(posted, Has.Member("ship"), "steps the client checks are still posted");
        Assert.That(posted, Has.No.Member("captain").And.No.Member("design").And.No.Member("build"), "with no message");
        Assert.That(TutorialDirector.Check(_player, Now), Is.False, "the step that is posted waits for its own action");
    }

    // Playtest 1223: Warp Tech's tutorial ship has a captain, so the "ship" step says so rather than that the captain is ashore.
    [Test]
    public void Tutorial_ShipStep_SaysTheCaptainIsAboard_InAStartWhereTheShipHasOne()
    {
        var ship = TutorialDirector.TutorialShip(_player)!;
        if (!ship.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
        Assert.That(shipInfoDB.CommanderID, Is.GreaterThanOrEqualTo(0), "the Warp Tech ship has a captain");
        TutorialDirector.Start(_player, Now);
        while (TutorialDirector.Current(FactionComms.Of(_player)) is { } step && step.Id != "ship")
            Assert.That(TutorialDirector.Advance(_player, step.Id, Now), Is.Null, step.Id);

        var message = FactionComms.Of(_player).Messages.Single(m => m.TutorialStepId == "ship");
        Assert.That(message.Body, Does.Not.Contain("ashore").And.Not.Contain("nobody aboard"));
        Assert.That(message.Body, Does.Contain("captain is already aboard").And.Contain("I will plan"));
        Assert.That(message.Body, Does.Contain(ship.GetName(_player.Id)).And.Not.Contain("{"));
    }

    [Test]
    public void TutorialTargets_NameRealEntities_AndFollowTheRunningStep()
    {
        TutorialDirector.Start(_player, Now);
        if (!HomeColony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        var planet = colonyInfoDB.PlanetEntity;
        foreach (var step in TutorialDirector.Steps)
        {
            string? targets = TutorialDirector.TargetsFor(_player, step);
            if (step.Targets == null)
            {
                Assert.That(targets, Is.Null, step.Id);
                continue;
            }
            Assert.That(targets, Does.Not.Contain("{").And.Not.Contain(":-1"), step.Id + ": every placeholder names an entity");
        }

        Assert.That(Projected().TutorialTargets, Is.Null, "the welcome outlines nothing");
        TutorialDirector.Advance(_player, "welcome", Now);
        Assert.That(Projected().TutorialTargets, Does.EndWith("selector-body:" + planet.Id));
        TutorialDirector.Advance(_player, "find-home", Now);
        Assert.That(Projected().TutorialTargets, Does.Contain("card-zoom:" + planet.Id).And.Contain("card-pin:" + planet.Id));
        TutorialDirector.Advance(_player, "pin-zoom", Now);
        Assert.That(Projected().TutorialTargets, Does.Contain("selector-colony:" + HomeColony.Id).And.Contain("card-colony:" + HomeColony.Id));
    }

    [Test]
    public void Tutorial_TheColonyOfficialSpeaks_UntilTheCaptainIsSeated_ThenTheCaptain()
    {
        var ids = TutorialDirector.Steps.Select(s => s.Id).ToList();
        int firstCaptain = TutorialDirector.Steps.ToList().FindIndex(s => s.Speaker == CommsSpeakerRole.Captain);
        Assert.That(firstCaptain, Is.EqualTo(ids.IndexOf("captain") + 1), "the captain speaks first right after being seated");
        foreach (var step in TutorialDirector.Steps.Take(firstCaptain))
            Assert.That(step.Speaker, Is.EqualTo(CommsSpeakerRole.Administrator), step.Id);
        foreach (var step in TutorialDirector.Steps.Skip(firstCaptain).Where(s => s.Id != "done"))
        {
            Assert.That(step.Speaker, Is.EqualTo(CommsSpeakerRole.Captain), step.Id);
            Assert.That(step.Focus, Is.EqualTo(TutorialFocus.TutorialShip), step.Id + ": a captain's message focuses their ship");
        }
        Assert.That(TutorialDirector.Steps[^1].Speaker, Is.EqualTo(CommsSpeakerRole.Administrator), "the colony official closes");
    }

    [Test]
    public void SkipTutorial_PutsAwayItsMessages_AndItCannotRestart()
    {
        Submit(new StartTutorialCommand(_player.Id));
        FactionComms.PostFromAdministrator(_player, CommsCategory.Alert, "Not tutorial", "Stays.", Now);

        Assert.That(Submit(new SkipTutorialCommand(_player.Id)).Accepted, Is.True);
        var comms = Projected();
        Assert.That(comms.TutorialState, Is.EqualTo(TutorialState.Skipped));
        Assert.That(comms.Messages.Where(m => m.Category == CommsCategory.Tutorial).All(m => m.Dismissed), Is.True);
        Assert.That(comms.Messages.Single(m => m.Category == CommsCategory.Alert).Dismissed, Is.False);
        Assert.That(Submit(new StartTutorialCommand(_player.Id)).Accepted, Is.False);
        Assert.That(Submit(new AdvanceTutorialCommand(_player.Id, "welcome")).Accepted, Is.False);
        Assert.That(Submit(new SkipTutorialCommand(_player.Id)).Accepted, Is.False);
    }

    [Test]
    public void FactionComms_SurviveAClone()
    {
        FactionComms.PostFromAdministrator(_player, CommsCategory.Event, "Copy", "me", Now, dedupeKey: "k");
        TutorialDirector.Start(_player, Now);
        var copy = (FactionCommsDB)FactionComms.Of(_player).Clone();
        Assert.That(copy.Messages.Count, Is.EqualTo(2));
        Assert.That(copy.Messages[0], Is.Not.SameAs(FactionComms.Of(_player).Messages[0]));
        Assert.That(copy.TutorialState, Is.EqualTo(TutorialState.Running));
        Assert.That(copy.NextId, Is.EqualTo(3));
    }
}
