using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Events;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Sensors;

namespace Pulsar4X.Tests;

/// <summary>
/// Which new sensor contacts stop the clock: by default only one never seen before that is not a friend's. Friendly contacts
/// are still logged, and pause when the player turns their option on (<see cref="SetContactPauseCommand"/>). A contact
/// already known is still logged, but never pauses.
/// </summary>
[TestFixture]
[NonParallelizable]
public class ContactPauseTests
{
    Game _game = null!;
    Entity _player = null!, _other = null!;
    StarSystem _system = null!;
    FactionEventLog _log = null!;

    [SetUp]
    public void SetUp()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        _game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        _game.Settings.EnforceSingleThread = true;
        _player = FactionFactory.CreateBasicFaction(_game, "United Earth Corp", "UEC", 1000);
        _other = FactionFactory.CreateBasicFaction(_game, "Strata Survey", "SS", 1000);
        _game.LocalHumanFactionId = _player.Id;
        _log = LogOf(_game);
        _system = NewSystem("Sol");
    }

    [TearDown]
    public void TearDown() => _game?.TimePulse.PauseTime();

    [Test]
    public void ANewContactOfAnUnmetFaction_Pauses()
    {
        Detect(Ship(_other.Id));
        AssertLogged(1, ContactTraits.None, paused: true);
    }

    [TestCase(FactionStance.Hostile)]
    [TestCase(FactionStance.Neutral)]
    public void ANewContactOfAFactionThatIsNotAFriend_Pauses(FactionStance stance)
    {
        Info(_game).Stances[_other.Id] = stance;
        Detect(Ship(_other.Id));
        AssertLogged(1, ContactTraits.None, paused: true);
    }

    [Test]
    public void ANewUnownedContact_Pauses()
    {
        Detect(Ship(Game.NeutralFactionId));
        AssertLogged(1, ContactTraits.None, paused: true);
    }

    [TestCase(FactionStance.Friendly)]
    [TestCase(FactionStance.Allied)]
    public void AFriendlyContact_IsLogged_AndPausesOnlyWhenAsked(FactionStance stance)
    {
        Info(_game).Stances[_other.Id] = stance;
        Detect(Ship(_other.Id));
        AssertLogged(1, ContactTraits.Friendly, paused: false);

        _log.SetContactPause(ContactTraits.Friendly, true);
        Detect(Ship(_other.Id));
        AssertLogged(2, ContactTraits.Friendly, paused: true);
    }

    [Test]
    public void TheFactionsOwnShip_IsNeitherLoggedNorPauses()
    {
        _log.SetContactPause(ContactTraits.Friendly | ContactTraits.Known, true);
        Detect(Ship(_player.Id));
        Assert.That(Contacts(_log), Is.Empty);
        Assert.That(_game.TimePulse.GetPauseReason(_player.Id), Is.Null);
    }

    [Test]
    public void AKnownContactSeenAgain_IsLogged_AndNeverPauses()
    {
        var ship = Ship(_other.Id);
        Detect(ship);
        AssertLogged(1, ContactTraits.None, paused: true);
        Resume();

        Lose(ship);
        Detect(ship, daysLater: 30);
        AssertLogged(2, ContactTraits.Known, paused: false);

        Lose(ship);
        _log.SetContactPause(ContactTraits.Known, true);
        Detect(ship, daysLater: 60);
        AssertLogged(3, ContactTraits.Known, paused: false);
    }

    [Test]
    public void AKnownShipThatHopsThroughAJumpPointAndBack_IsNotLoggedAgain_AndDoesNotPause()
    {
        var ship = Ship(_other.Id);
        Detect(ship);
        AssertLogged(1, ContactTraits.None, paused: true);
        Resume();
        // Even with the old option on, a known ship must not pause.
        _log.SetContactPause(ContactTraits.Known, true);

        // Out through the jump point and back a little later, too soon to engage: not a new contact.
        var alpha = NewSystem("Alpha");
        alpha.Transfer(ship);
        _system.Transfer(ship);
        DetectAt(ship, TimeSpan.FromHours(1));
        AssertLogged(1, ContactTraits.None, paused: false);

        // Away longer than the gap, then back: logged again as known, and still no pause.
        alpha.Transfer(ship);
        _system.Transfer(ship);
        DetectAt(ship, TimeSpan.FromHours(1) + Pulsar4X.Engine.Sensors.SystemSensorContacts.ReacquireLogGap + TimeSpan.FromMinutes(1));
        AssertLogged(2, ContactTraits.Known, paused: false);
    }

    [Test]
    public void AContactKnownFromAnotherSystem_DoesNotPause()
    {
        var ship = Ship(_other.Id);
        Detect(ship);
        Resume();

        NewSystem("Alpha").Transfer(ship);
        Detect(ship, daysLater: 30);
        AssertLogged(2, ContactTraits.Known, paused: false);
    }

    [Test]
    public void AKnownFriend_NeverPauses_EvenWithBothOptionsOn()
    {
        Info(_game).Stances[_other.Id] = FactionStance.Friendly;
        var ship = Ship(_other.Id);
        Detect(ship);
        const ContactTraits both = ContactTraits.Known | ContactTraits.Friendly;

        _log.SetContactPause(ContactTraits.Friendly, true);
        Lose(ship);
        Detect(ship, daysLater: 30);
        AssertLogged(2, both, paused: false);

        _log.SetContactPause(ContactTraits.Known, true);
        Lose(ship);
        Detect(ship, daysLater: 60);
        AssertLogged(3, both, paused: false);
    }

    [Test]
    public void WithNewContactsOff_NothingPauses()
    {
        _log.SetHaltsOn(EventType.ContactGained, false);
        _log.SetContactPause(ContactTraits.Friendly | ContactTraits.Known, true);
        Detect(Ship(_other.Id));
        AssertLogged(1, ContactTraits.None, paused: false);
    }

    [Test]
    public void TheCommand_SetsOneOption_AndTheSnapshotShowsIt()
    {
        var translator = new CommandTranslator(_game);
        var projector = new GameProjector(_game);
        Assert.That(projector.ProjectFaction(_player.Id)!.ContactPauses, Is.EqualTo(ContactTraits.None), "both off by default");

        Assert.That(translator.Translate(_player, _player, new SetContactPauseCommand(_player.Id, ContactTraits.Known, true)).Accepted, Is.True);
        Assert.That(translator.Translate(_player, _player, new SetContactPauseCommand(_player.Id, ContactTraits.Friendly, true)).Accepted, Is.True);
        Assert.That(translator.Translate(_player, _player, new SetContactPauseCommand(_player.Id, ContactTraits.Known, false)).Accepted, Is.True);
        Assert.That(projector.ProjectFaction(_player.Id)!.ContactPauses, Is.EqualTo(ContactTraits.Friendly));

        Assert.That(translator.Translate(_player, _player, new SetContactPauseCommand(_player.Id, ContactTraits.None, true)).Accepted, Is.False);
    }

    [Test]
    public void TheOptionsAndWhatIsKnown_SurviveSaveAndLoad()
    {
        var ship = Ship(_other.Id);
        Detect(ship);
        Lose(ship);
        _log.SetContactPause(ContactTraits.Friendly, true);

        var loaded = Game.Load(Game.Save(_game));

        var log = LogOf(loaded);
        Assert.That(log.ContactPauses, Is.EqualTo(ContactTraits.Friendly));
        Assert.That(loaded.GlobalManager.TryGetGlobalEntityById(ship.Id, out var again), Is.True);
        Detect(again, daysLater: 30);
        Assert.That(Contacts(log).Last().ContactTraits, Is.EqualTo(ContactTraits.Known));
        Assert.That(loaded.TimePulse.GetPauseReason(_player.Id), Is.Null);
    }

    [Test]
    public void ASaveWithoutTheOptions_LoadsTheDefaults()
    {
        _log.SetContactPause(ContactTraits.Known, true);
        var save = Newtonsoft.Json.Linq.JObject.Parse(Game.Save(_game));
        var stored = save.Descendants().OfType<Newtonsoft.Json.Linq.JProperty>().Where(p => p.Name == nameof(FactionEventLog.ContactPauses)).ToList();
        Assert.That(stored, Is.Not.Empty);
        stored.ForEach(p => p.Remove());

        var log = LogOf(Game.Load(save.ToString()));

        Assert.That(log.HaltsOn(EventType.ContactGained), Is.True);
        Assert.That(log.ContactPauses, Is.EqualTo(ContactTraits.None));
    }

    // ---- helpers ----

    FactionInfoDB Info(Game game)
        => game.Factions[_player.Id].TryGetDataBlob<FactionInfoDB>(out var info) ? info : throw new KeyNotFoundException(nameof(FactionInfoDB));

    FactionEventLog LogOf(Game game) => (FactionEventLog)Info(game).EventLog;

    static List<Event> Contacts(FactionEventLog log) => log.GetEvents().Where(e => e.EventType == EventType.ContactGained).ToList();

    StarSystem NewSystem(string name)
    {
        var system = new StarSystem();
        system.Initialize(_game, name);
        return system;
    }

    Entity Ship(int owner)
    {
        var ship = Entity.Create();
        ship.FactionOwnerID = owner;
        _system.AddEntity(ship, new List<BaseDataBlob> { new PositionDB(1.0e11, 0, 0), new NameDB("Pathfinder") });
        return ship;
    }

    /// <summary>The player's sensors pick the ship up, as a sensor scan records it.</summary>
    void Detect(Entity ship, int daysLater = 0)
    {
        var game = ship.Manager!.Game;
        var at = game.TimePulse.GameGlobalDateTime.AddDays(daysLater);
        ship.Manager.GetSensorContacts(_player.Id).AddContact(new SensorContact(game.Factions[_player.Id], ship, at));
    }

    void DetectAt(Entity ship, TimeSpan later)
    {
        var game = ship.Manager!.Game;
        var at = game.TimePulse.GameGlobalDateTime + later;
        ship.Manager.GetSensorContacts(_player.Id).AddContact(new SensorContact(game.Factions[_player.Id], ship, at));
    }

    void Lose(Entity ship) => ship.Manager!.GetSensorContacts(_player.Id).RemoveContact(ship.Id);

    /// <summary>Runs the clock one step, which clears the pause reason.</summary>
    void Resume()
    {
        _game.TimePulse.TimeStep();
        Assert.That(_game.TimePulse.LastFault, Is.Null, _game.TimePulse.LastFault?.Report);
        Assert.That(_game.TimePulse.GetPauseReason(_player.Id), Is.Null);
    }

    void AssertLogged(int count, ContactTraits last, bool paused)
    {
        var contacts = Contacts(_log);
        Assert.That(contacts, Has.Count.EqualTo(count), "every contact is logged, pausing or not");
        Assert.That(contacts.Last().ContactTraits, Is.EqualTo(last));
        Assert.That(_game.TimePulse.GetPauseReason(_player.Id)?.Event, paused ? Is.SameAs(contacts.Last()) : Is.Null);
    }
}
