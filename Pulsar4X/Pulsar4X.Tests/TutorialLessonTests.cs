using System;
using System.Collections.Generic;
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
using Pulsar4X.Interfaces;
using Pulsar4X.Logistics;
using Pulsar4X.Storage;
using Pulsar4X.Tests.GroundCombat;

namespace Pulsar4X.Tests;

/// <summary>
/// The one-off fluid tanks lesson (<see cref="TutorialLessons.FluidTanks"/>): the first fluid tanks storage warning of a game
/// brings one Tutorial briefing that outlines the folded "Fluid tanks" list in Stock &amp; Logistics. Once per game, skippable,
/// saved, waits while the first-steps tutorial runs, and is put away quietly when the colony is lost or the warning clears.
/// One Warp Tech quickstart; each test starts with no comms and a fresh 1,000 m³ fluid store on the home colony.
/// </summary>
[TestFixture]
[NonParallelizable]
public class TutorialLessonTests
{
    Game _game = null!;
    Entity _player = null!;
    Entity _colony = null!;
    ICargoable _wasteWater = null!;
    TypeStore? _originalFluids;
    EngineGameServer _server = null!;
    PlayerSession _session;
    DateTime _day;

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
        var info = _player.Blob<FactionInfoDB>();
        _colony = info.Colonies.First(c => c.IsValid);
        _wasteWater = info.Data.CargoGoods.GetAny(FluidTanks.WasteWaterId) ?? throw new KeyNotFoundException(FluidTanks.WasteWaterId);
        _colony.Blob<CargoStorageDB>().TypeStores.TryGetValue(FluidTanks.StoreTypeId, out _originalFluids);
        _server = new EngineGameServer(_game);
        var connect = _server.Connect(new ConnectRequest { FactionId = _player.Id });
        Assert.That(connect.Success, Is.True, connect.FailureReason);
        _session = connect.Session;
    }

    [OneTimeTearDown]
    public void Dispose()
    {
        if (_originalFluids != null)
            _colony.Blob<CargoStorageDB>().TypeStores[FluidTanks.StoreTypeId] = _originalFluids;
        _server.Dispose();
    }

    [SetUp]
    public void Fresh()
    {
        if (_player.HasDataBlob<FactionCommsDB>())
            _player.RemoveDataBlob<FactionCommsDB>();
        if (_colony.HasDataBlob<ColonyStorageWarningDB>())
            _colony.RemoveDataBlob<ColonyStorageWarningDB>();
        if (_colony.HasDataBlob<ColonyStockRulesDB>())
            _colony.RemoveDataBlob<ColonyStockRulesDB>();
        _day = _game.TimePulse.GameGlobalDateTime;
        var cargo = _colony.Blob<CargoStorageDB>();
        foreach (var id in cargo.TypeStores.Keys.ToList())
            cargo.TypeStores[id] = new TypeStore(cargo.TypeStores[id].MaxVolume);
    }

    /// <summary>Sets the fluid store to one 1,000 m³ tank holding this much waste water, and runs the day's check.</summary>
    void Day(double wasteWater_m3)
    {
        var cargo = _colony.Blob<CargoStorageDB>();
        cargo.TypeStores[FluidTanks.StoreTypeId] = new TypeStore(1000) { TankSizes = new List<double> { 1000 } };
        Assert.That(cargo.AddRemoveCargoByVolume(_wasteWater, wasteWater_m3), Is.EqualTo(wasteWater_m3).Within(1));
        ColonyStorageWarning.RunDay(_colony, _day);
        _day = _day.AddDays(1);
    }

    /// <summary>A fluid tanks warning: 80 %, then 86 % and rising.</summary>
    void Warn()
    {
        Day(800);
        Day(860);
        Assert.That(FactionComms.Of(_player).Messages.Count(m => m.NeedsYou && !m.Dismissed), Is.EqualTo(1), "the fluid tanks warning is up");
    }

    CommandResult Submit(GameCommand command) => _server.SubmitCommand(_session, command);

    CommsSnapshot Projected() => new GameProjector(_game).ProjectComms(_player.Id);

    List<CommsMessage> LessonMessages() => FactionComms.Of(_player).Messages.Where(m => m.TutorialStepId == TutorialLessonIds.FluidTanks).ToList();

    TutorialLessonState State() => FactionComms.Of(_player).Lessons[TutorialLessonIds.FluidTanks].State;

    string Targets => $"function:Stock > stock-location:{_colony.Id} > fluid-tanks:{_colony.Id}";

    [Test]
    public void TheFirstFluidTanksWarning_StartsTheLesson_AsOneBriefing_ThatLeadsToTheWarningsColony()
    {
        Warn();

        var lesson = LessonMessages().Single();
        Assert.That(lesson.Category, Is.EqualTo(CommsCategory.Tutorial), "a briefing, not another alert");
        Assert.That(lesson.NeedsYou, Is.False);
        Assert.That(lesson.Body, Does.StartWith("Each fluid tank holds one fluid at a time, so one fluid can run out of room while the tanks as a whole still have space."));
        Assert.That(lesson.Body, Does.Contain("\"Fluid tanks\" list on " + _colony.GetName(_player.Id)));
        Assert.That(FactionComms.Of(_player).Messages, Has.Count.EqualTo(2), "the warning and the lesson, nothing more");

        var comms = Projected();
        Assert.That(comms.LessonId, Is.EqualTo(TutorialLessonIds.FluidTanks));
        Assert.That(comms.LessonTargets, Is.EqualTo(Targets));
        Assert.That(comms.TutorialStepId, Is.Null);

        // The warning's Show button goes to the colony the outlined path names; the last level is the list itself.
        var warning = comms.Messages.Single(m => m.NeedsYou);
        Assert.That(warning.FocusEntityId, Is.EqualTo(_colony.Id));
        var levels = TutorialTargets.Parse(comms.LessonTargets);
        Assert.That(levels[1], Is.EqualTo(new[] { $"stock-location:{warning.FocusEntityId}" }));
        Assert.That(TutorialTargets.IsFinal(levels, $"fluid-tanks:{warning.FocusEntityId}"), Is.True);
    }

    [Test]
    public void AWarningOfAnotherStore_DoesNotStartIt()
    {
        var cargo = _colony.Blob<CargoStorageDB>();
        var other = cargo.TypeStores.First(kv => kv.Key != FluidTanks.StoreTypeId && kv.Key != "battery-storage" && kv.Value.MaxVolume > 0);
        other.Value.FreeVolume = 0;
        ColonyStorageWarning.RunDay(_colony, _day);

        Assert.That(FactionComms.Of(_player).Messages.Single(m => m.NeedsYou).Title, Does.Contain("Storage full"), "the other store warns");
        Assert.That(LessonMessages(), Is.Empty);
        Assert.That(FactionComms.Of(_player).Lessons, Is.Empty);
        Assert.That(Projected().LessonId, Is.Null);
    }

    [Test]
    public void OpeningTheList_FinishesIt_AndALaterWarningDoesNotBringItBack()
    {
        Warn();
        Assert.That(Submit(new FinishTutorialLessonCommand(_player.Id, TutorialLessonIds.FluidTanks)).Accepted, Is.True);
        Assert.That(State(), Is.EqualTo(TutorialLessonState.Done));
        Assert.That(LessonMessages().Single().Dismissed, Is.True, "its briefing is put away");
        Assert.That(Projected().LessonId, Is.Null);
        Assert.That(Submit(new FinishTutorialLessonCommand(_player.Id, TutorialLessonIds.FluidTanks)).Accepted, Is.False, "a second report is refused");

        // The warning clears and comes again: the lesson was once per game.
        Day(100);
        Day(990);
        Assert.That(FactionComms.Of(_player).Messages.Count(m => m.NeedsYou), Is.EqualTo(2), "the warning was given again");
        Assert.That(LessonMessages(), Has.Count.EqualTo(1));
        Assert.That(State(), Is.EqualTo(TutorialLessonState.Done));
    }

    [Test]
    public void SkipLesson_StopsItForGood_AndLeavesTheFirstStepsTutorialAlone()
    {
        FactionComms.Of(_player).TutorialState = TutorialState.Completed;
        Warn();
        Assert.That(Submit(new SkipTutorialLessonCommand(_player.Id, TutorialLessonIds.FluidTanks)).Accepted, Is.True);
        Assert.That(State(), Is.EqualTo(TutorialLessonState.Skipped));
        Assert.That(LessonMessages().Single().Dismissed, Is.True);
        Assert.That(FactionComms.Of(_player).TutorialState, Is.EqualTo(TutorialState.Completed));
        Assert.That(Submit(new SkipTutorialLessonCommand(_player.Id, TutorialLessonIds.FluidTanks)).Accepted, Is.False);

        Day(100);
        Day(990);
        Assert.That(LessonMessages(), Has.Count.EqualTo(1), "skipped is not shown again");
    }

    [TestCase(TutorialState.Completed)]
    [TestCase(TutorialState.Skipped)]
    [TestCase(TutorialState.NotStarted)]
    public void ItIsShown_WhenTheFirstStepsTutorialIsNotRunning(TutorialState opening)
    {
        FactionComms.Of(_player).TutorialState = opening;
        Warn();
        Assert.That(LessonMessages(), Has.Count.EqualTo(1));
        Assert.That(Projected().LessonId, Is.EqualTo(TutorialLessonIds.FluidTanks));
        Assert.That(FactionComms.Of(_player).TutorialState, Is.EqualTo(opening), "the first-steps tutorial is left as it was");
    }

    [Test]
    public void WhileTheFirstStepsTutorialRuns_ItWaits_AndIsShownOnceThatIsSkipped()
    {
        Assert.That(Submit(new StartTutorialCommand(_player.Id)).Accepted, Is.True);
        var db = FactionComms.Of(_player);
        int stepIndex = db.TutorialStepIndex;
        string? stepId = Projected().TutorialStepId;
        Warn();

        Assert.That(LessonMessages(), Is.Empty, "nothing is posted over a running step");
        Assert.That(State(), Is.EqualTo(TutorialLessonState.Waiting));
        var comms = Projected();
        Assert.That(comms.LessonId, Is.Null);
        Assert.That(comms.TutorialStepId, Is.EqualTo(stepId), "the running step and its targets stay");
        Assert.That(db.TutorialStepIndex, Is.EqualTo(stepIndex));
        Assert.That(TutorialLessons.Check(_player, _day), Is.False, "still waiting");

        // The skip goes through the server, which shows the lesson at once, paused or not.
        Assert.That(Submit(new SkipTutorialCommand(_player.Id)).Accepted, Is.True);
        Assert.That(State(), Is.EqualTo(TutorialLessonState.Running));
        Assert.That(LessonMessages().Single().Dismissed, Is.False, "skipping the first steps does not put the new lesson away");
        Assert.That(Projected().LessonId, Is.EqualTo(TutorialLessonIds.FluidTanks));
    }

    [Test]
    public void WhenTheWarningClearsWhileItRuns_ItIsPutAwayQuietly_AndNotShownAgain()
    {
        Warn();
        int before = FactionComms.Of(_player).Messages.Count;
        Day(100);
        Assert.That(TutorialLessons.Check(_player, _day), Is.True);
        Assert.That(State(), Is.EqualTo(TutorialLessonState.Ended));
        Assert.That(LessonMessages().Single().Dismissed, Is.True);
        Assert.That(FactionComms.Of(_player).Messages, Has.Count.EqualTo(before), "no message says so");
        Assert.That(Projected().LessonId, Is.Null);

        Day(990);
        Assert.That(LessonMessages(), Has.Count.EqualTo(1));
    }

    [Test]
    public void WhenTheColonyIsLostWhileItRuns_ItIsPutAwayQuietly()
    {
        Warn();
        int owner = _colony.FactionOwnerID;
        _colony.FactionOwnerID = owner + 100000;
        try
        {
            Assert.That(TutorialLessons.Check(_player, _day), Is.True);
        }
        finally
        {
            _colony.FactionOwnerID = owner;
        }
        Assert.That(State(), Is.EqualTo(TutorialLessonState.Ended));
        Assert.That(LessonMessages().Single().Dismissed, Is.True);
        Assert.That(TutorialLessons.Check(_player, _day), Is.False, "it does not come back");
    }

    [Test]
    public void WhenTheWarningClearsBeforeItIsShown_ItIsForgotten_AndTheNextFluidWarningBringsIt()
    {
        Assert.That(Submit(new StartTutorialCommand(_player.Id)).Accepted, Is.True);
        Warn();
        Assert.That(State(), Is.EqualTo(TutorialLessonState.Waiting));
        Day(100);
        FactionComms.Of(_player).TutorialState = TutorialState.Completed;
        Assert.That(TutorialLessons.Check(_player, _day), Is.False);
        Assert.That(FactionComms.Of(_player).Lessons, Is.Empty, "never seen, so not used up");
        Assert.That(LessonMessages(), Is.Empty);

        Day(990);
        Assert.That(LessonMessages(), Has.Count.EqualTo(1));
        Assert.That(State(), Is.EqualTo(TutorialLessonState.Running));
    }

    [Test]
    public void ItIsKeptInTheSave_RunningAndDone()
    {
        Warn();
        var loaded = Game.Load(Game.Save(_game));
        var comms = loaded.Factions[_player.Id].Blob<FactionCommsDB>();
        Assert.That(comms.Lessons[TutorialLessonIds.FluidTanks].State, Is.EqualTo(TutorialLessonState.Running));
        Assert.That(comms.Lessons[TutorialLessonIds.FluidTanks].EntityId, Is.EqualTo(_colony.Id));
        Assert.That(new GameProjector(loaded).ProjectComms(_player.Id).LessonTargets, Is.EqualTo(Targets));

        Assert.That(Submit(new FinishTutorialLessonCommand(_player.Id, TutorialLessonIds.FluidTanks)).Accepted, Is.True);
        loaded = Game.Load(Game.Save(_game));
        var faction = loaded.Factions[_player.Id];
        Assert.That(faction.Blob<FactionCommsDB>().Lessons[TutorialLessonIds.FluidTanks].State, Is.EqualTo(TutorialLessonState.Done));
        var colony = faction.Blob<FactionInfoDB>().Colonies.Single(c => c.Id == _colony.Id);
        TutorialLessons.Request(faction, TutorialLessons.FluidTanks, colony, loaded.TimePulse.GameGlobalDateTime);
        Assert.That(faction.Blob<FactionCommsDB>().Messages.Count(m => m.TutorialStepId == TutorialLessonIds.FluidTanks), Is.EqualTo(1),
            "after a load it is still once per game");
    }

    /// <summary>Stock &amp; Logistics open on the colony, its fluid tanks warning up, in a client drawn without a display.</summary>
    HeadlessClient StockOnScreen()
    {
        _colony.SetDataBlob(new ColonyStorageWarningDB());
        _colony.Blob<ColonyStorageWarningDB>().Stores[FluidTanks.StoreTypeId] = new StorageWarningState { Level = 1 };
        var screen = new HeadlessClient(_game, _player.Id, height: 1000);
        OfficerCommsWindow.GetInstance();
        StockPanel.GetInstance().Open(_colony.Id);
        screen.Frame(3);
        return screen;
    }

    /// <summary>Start the lesson and let the client see it: a command makes the server push the comms.</summary>
    void StartLesson(HeadlessClient screen)
    {
        TutorialLessons.Request(_player, TutorialLessons.FluidTanks, _colony, _day);
        Assert.That(State(), Is.EqualTo(TutorialLessonState.Running));
        screen.Client.SubmitCommandAsync(new MarkCommsReadCommand(_player.Id, FactionComms.Of(_player).Lessons[TutorialLessonIds.FluidTanks].MessageId)).Wait();
        screen.Client.Update();
        screen.Frame(4);
        Assert.That(screen.Client.Galaxy.Comms.LessonId, Is.EqualTo(TutorialLessonIds.FluidTanks));
    }

    [Test]
    public void InTheClient_TheFoldedListIsOutlined_AndOpeningItFinishesTheLesson()
    {
        using var screen = StockOnScreen();
        StartLesson(screen);
        Assert.That(TutorialHighlight.TryGetLit("fluid-tanks:", out var id, out var centre), Is.True,
            "the list is outlined: " + string.Join(", ", TutorialHighlight.LitIds));
        Assert.That(id, Is.EqualTo($"fluid-tanks:{_colony.Id}"));
        Assert.That(State(), Is.EqualTo(TutorialLessonState.Running), "outlined, not yet open");

        screen.Click(centre.X, centre.Y);
        screen.Client.Update();
        screen.Frame(2);
        Assert.That(State(), Is.EqualTo(TutorialLessonState.Done));
        StockPanel.GetInstance().SetActive(false);
    }

    [Test]
    public void InTheClient_AListOpenedBeforeTheLesson_FinishesIt()
    {
        using var screen = StockOnScreen();
        // Outline the list for a moment only to find it, and open it.
        TutorialHighlight.SetTargets("find-the-list", $"fluid-tanks:{_colony.Id}");
        screen.Frame(3);
        Assert.That(TutorialHighlight.TryGetLit("fluid-tanks:", out _, out var centre), Is.True);
        screen.Click(centre.X, centre.Y);
        TutorialHighlight.SetTargets(null, null);
        screen.Frame(2);

        StartLesson(screen);
        screen.Client.Update();
        screen.Frame(2);
        Assert.That(State(), Is.EqualTo(TutorialLessonState.Done), "found open, it counts as done");
        StockPanel.GetInstance().SetActive(false);
    }


    [Test]
    public void ASaveWithTheFluidWarningAlreadyUp_GetsTheLesson_WhenItIsChecked()
    {
        int human = _game.LocalHumanFactionId;
        _game.LocalHumanFactionId = _player.Id;
        try
        {
            Warn();
            // As in a save made before the lesson existed: the warning is up, and there is no lesson record.
            FactionComms.Of(_player).Lessons.Clear();
            foreach (var m in LessonMessages())
                FactionComms.Dismiss(_player, m.Id);
            Assert.That(TutorialLessons.Check(_player, _day), Is.True);
            Assert.That(State(), Is.EqualTo(TutorialLessonState.Running));
            Assert.That(LessonMessages().Count(m => !m.Dismissed), Is.EqualTo(1));
            Assert.That(Projected().LessonTargets, Is.EqualTo(Targets));
            Assert.That(TutorialLessons.Check(_player, _day), Is.False, "not asked for twice");
            Assert.That(LessonMessages().Count(m => !m.Dismissed), Is.EqualTo(1));
        }
        finally
        {
            _game.LocalHumanFactionId = human;
        }
    }

    [Test]
    public void WhenTheFirstStepsTutorialStartsOverARunningLesson_TheLessonWaits_AndComesBackAfter()
    {
        FactionComms.Of(_player).TutorialState = TutorialState.NotStarted;
        Warn();
        Assert.That(State(), Is.EqualTo(TutorialLessonState.Running));

        Assert.That(Submit(new StartTutorialCommand(_player.Id)).Accepted, Is.True);
        Assert.That(State(), Is.EqualTo(TutorialLessonState.Waiting), "the lesson steps aside for the first steps");
        Assert.That(LessonMessages().All(m => m.Dismissed), Is.True);
        var comms = Projected();
        Assert.That(comms.LessonId, Is.Null);
        Assert.That(comms.TutorialStepId, Is.Not.Null, "the first steps run");

        Assert.That(Submit(new SkipTutorialCommand(_player.Id)).Accepted, Is.True);
        Assert.That(State(), Is.EqualTo(TutorialLessonState.Running));
        Assert.That(LessonMessages().Count(m => !m.Dismissed), Is.EqualTo(1));
        Assert.That(Projected().LessonId, Is.EqualTo(TutorialLessonIds.FluidTanks));
    }
}
