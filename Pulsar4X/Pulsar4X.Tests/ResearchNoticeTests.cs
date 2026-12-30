using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Factions;
using Pulsar4X.Interfaces;
using Pulsar4X.Names;
using Pulsar4X.Technology;
using Pulsar4X.Tests.GroundCombat;

namespace Pulsar4X.Tests;

[TestFixture]
[NonParallelizable]
public class ResearchNoticeTests
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    Game _game = null!;
    Entity _player = null!;
    Entity _first = null!;
    Entity _second = null!;
    EntityManager _system = null!;
    int _colonyId;
    HeadlessClient _screen = null!;

    [SetUp]
    public void SetUp()
    {
        Entity colony;
        (_game, _player, colony) = LaunchPanelTests.Start();
        _system = colony.Manager;
        _colonyId = colony.Id;
        _game.LocalHumanFactionId = _player.Id;
        _first = Lab("First lab");
        _second = Lab("Second lab");

        Assert.That(_player.TryGetDataBlob<FactionInfoDB>(out var info), Is.True);
        var data = info!.Data;
        var techs = data.LockedTechs.Keys.Take(2).ToList();
        Assert.That(techs, Has.Count.EqualTo(2));
        var labs = new[] { _first, _second };
        for (int i = 0; i < labs.Length; i++)
        {
            data.Unlock(techs[i]);
            Assert.That(labs[i].TryGetDataBlob<ResearcherDB>(out var researcher), Is.True);
            researcher!.PointsPerDay = new(int.MaxValue / 2);
            researcher.TechQueue.Enqueue(techs[i]);
        }
        _screen = new HeadlessClient(_game, _player.Id);
    }

    [TearDown]
    public void TearDown()
    {
        _screen?.Dispose();
        _screen = null!;
        _game?.TimePulse.PauseTime();
    }

    Entity Lab(string name)
    {
        var lab = Entity.Create(_player.Id);
        _system.AddEntity(lab, new List<BaseDataBlob>
        {
            new ResearcherDB(new StubLabDesign()) { PointsPerDay = new(100), CostPerDay = new(0), LocationId = _colonyId },
            new NameDB(name),
        });
        return lab;
    }

    PauseReasonSnapshot Complete(Entity lab)
    {
        new ResearchProcessor().DoResearch(lab);
        _screen.Client.Update();
        var reason = new Pulsar4X.Engine.Api.GameProjector(_game).ProjectPauseReason(_player.Id);
        Assert.That(reason, Is.Not.Null);
        Assert.That(reason!.EventType, Is.EqualTo(nameof(EventType.ResearchCompleted)));
        Assert.That(reason.EntityId, Is.EqualTo(lab.Id));
        return reason;
    }

    PauseReasonSnapshot Publish(EventType type, Entity lab)
    {
        var e = Event.Create(type, _game.TimePulse.GameGlobalDateTime, type.ToString(),
            _player.Id, _system.ManagerID, lab.Id);
        _game.Events.Publish(e);
        _screen.Client.Update();
        return new PauseReasonSnapshot(type.ToString(), e.Message, e.StarDate, e.EntityId, null, e.SystemId);
    }

    (string Label, Action Go) LogAction(string type, int? entityId)
    {
        var entry = _screen.Client.Galaxy.EventLog.Last(e => e.EventType == type && e.EntityId == entityId);
        var result = typeof(GameLogWindow).GetMethod("ActionFor", Any)!
            .Invoke(GameLogWindow.GetInstance(), new object[] { entry, _screen.Client.Galaxy });
        Assert.That(result, Is.Not.Null);
        return ((string Label, Action Go))result!;
    }

    static object? Field(ResearchWindow window, string name)
        => typeof(ResearchWindow).GetField(name, Any)!.GetValue(window);

    void AssertLab(Entity lab)
    {
        var window = ResearchWindow.GetInstance();
        Assert.That(window.GetActive(), Is.True);
        Assert.That(Field(window, "_selectedLabId"), Is.EqualTo(lab.Id));
        Assert.That(Field(window, "_view")!.ToString(), Is.EqualTo("Labs"));
        window.SetActive(false);
    }

    [Test]
    public void CompletedResearch_OpensTheLabThatFinished_WithoutMovingTheMapOrOpeningTheLog()
    {
        var reason = Complete(_second);
        var state = UpdateWindowState._uiState;
        string system = state.SelectedStarSystemId;

        ResearchWindow.GetInstance().Open(_first.Id);
        ResearchWindow.GetInstance().OpenTree();
        TimeControl.GetInstance().PauseReasonClicked(reason);

        var window = ResearchWindow.GetInstance();
        Assert.That(window.GetActive(), Is.True);
        // The old clock window always draws, and the headless state has none of its images.
        state.WindowManager.UniqueWindows.Remove(typeof(TimeControl));
        _screen.Frame(2);
        AssertLab(_second);
        Assert.That(state.SelectedStarSystemId, Is.EqualTo(system));
        Assert.That(state.LastClickedEntity, Is.Null);
        Assert.That(state.WindowManager.GetUniqueWindow<GameLogWindow>()?.GetActive() ?? false, Is.False);

        TimeControl.GetInstance().PauseReasonClicked(reason with { EntityId = _first.Id });
        AssertLab(_first);
    }

    [Test]
    public void FirstLabCompleting_AlsoOpensThatLab()
    {
        var reason = Complete(_first);
        ResearchWindow.GetInstance().Open(_second.Id);
        TimeControl.GetInstance().PauseReasonClicked(reason);
        AssertLab(_first);
    }

    [TestCase(EventType.TechnologyQueued)]
    [TestCase(EventType.TechnologyRemovedFromQueue)]
    [TestCase(EventType.TechnologyMovedInQueue)]
    [TestCase(EventType.TechnologyFundingChanged)]
    [TestCase(EventType.TechnologyLabScientistAssigned)]
    [TestCase(EventType.TechnologyLabScientistUnassigned)]
    public void OtherLabEvents_OpenTheirLab_FromTheClockAndTheLog(EventType type)
    {
        var reason = Publish(type, _second);
        ResearchWindow.GetInstance().Open(_first.Id);
        TimeControl.GetInstance().PauseReasonClicked(reason);
        AssertLab(_second);

        ResearchWindow.GetInstance().Open(_first.Id);
        var action = LogAction(type.ToString(), _second.Id);
        Assert.That(action.Label, Is.EqualTo("Open the lab"));
        action.Go();
        AssertLab(_second);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ScientistEvents_OpenTheLabOfThatChange(bool unassigned)
    {
        int scientist = 900001;
        EventType labType = unassigned ? EventType.TechnologyLabScientistUnassigned : EventType.TechnologyLabScientistAssigned;
        EventType personType = unassigned ? EventType.ScientistUnassignedFromLab : EventType.ScientistAssignedToLab;
        Publish(labType, _first);
        var date = _game.TimePulse.GameGlobalDateTime;
        _game.Events.Publish(Event.Create(personType, date, "scientist", _player.Id, _system.ManagerID, 900002));
        Publish(labType, _second);
        _game.Events.Publish(Event.Create(personType, date, "scientist", _player.Id, _system.ManagerID, scientist));
        _screen.Client.Update();

        TimeControl.GetInstance().PauseReasonClicked(
            new PauseReasonSnapshot(personType.ToString(), "scientist", date, scientist, null, _system.ManagerID));
        AssertLab(_second);

        ResearchWindow.GetInstance().Open(_second.Id);
        LogAction(personType.ToString(), 900002).Go();
        AssertLab(_first);
    }

    [Test]
    public void CompletedResearchInTheLog_OpensItsLab_AndDrawsItsRow()
    {
        var reason = Complete(_second);
        ResearchWindow.GetInstance().Open(_first.Id);
        ResearchWindow.GetInstance().OpenTree();
        GameLogWindow.GetInstance().SetActive(true);
        _screen.Frame(2);

        var action = LogAction(reason.EventType, reason.EntityId);
        Assert.That(action.Label, Is.EqualTo("Open the lab"));
        action.Go();
        AssertLab(_second);
        Assert.That(GameLogWindow.GetInstance().GetActive(), Is.True);
    }

    [Test]
    public void RemovedLab_JustOpensResearch()
    {
        var reason = Complete(_second);
        _second.Destroy();
        _system.RemoveTaggedEntitys();

        // A client connected after the removal has the current galaxy.
        _screen.Dispose();
        _screen = new HeadlessClient(_game, _player.Id);
        Assert.That(_screen.Client.Galaxy.GetSystem(_system.ManagerID)?.GetEntity(_second.Id), Is.Null);

        TimeControl.GetInstance().PauseReasonClicked(reason);
        var window = ResearchWindow.GetInstance();
        Assert.That(window.GetActive(), Is.True);
        Assert.That(Field(window, "_selectedLabId"), Is.Null);
        Assert.That(UpdateWindowState._uiState.WindowManager.GetUniqueWindow<GameLogWindow>()?.GetActive() ?? false, Is.False);
        window.SetActive(false);

        var action = LogAction(reason.EventType, reason.EntityId);
        Assert.That(action.Label, Is.EqualTo("Open research"));
        action.Go();
        Assert.That(window.GetActive(), Is.True);
    }

    [Test]
    public void OtherEvents_StillOpenTheGameLog()
    {
        var reason = Publish(EventType.WarpExited, _second);
        // No system: the old path then opens the log without needing a map camera.
        TimeControl.GetInstance().PauseReasonClicked(reason with { SystemId = null });
        Assert.That(GameLogWindow.GetInstance().GetActive(), Is.True);
        Assert.That(UpdateWindowState._uiState.WindowManager.GetUniqueWindow<ResearchWindow>()?.GetActive() ?? false, Is.False);

        var action = LogAction(nameof(EventType.WarpExited), _second.Id);
        Assert.That(action.Label, Is.EqualTo("Show on map"));
    }

    /// <summary>Minimal design so a ResearcherDB can exist outside the component pipeline.</summary>
    private sealed class StubLabDesign : IConstructableDesign
    {
        public ConstructableGuiHints GuiHints => ConstructableGuiHints.None;
        public string UniqueID => "stub-lab-design";
        public string Name => "Stub Lab";
        public bool IsValid => true;
        public Dictionary<string, long> ResourceCosts { get; } = new();
        public long IndustryPointCosts => 0;
        public double EnergyCost => 0;
        public string IndustryTypeID => "";
        public ushort OutputAmount => 1;
        public void OnConstructionComplete(Entity industryEntity, Pulsar4X.Storage.CargoStorageDB storage,
            string productionLine, Pulsar4X.Industry.IndustryJob batchJob, IConstructableDesign designInfo)
        { }
    }
}
