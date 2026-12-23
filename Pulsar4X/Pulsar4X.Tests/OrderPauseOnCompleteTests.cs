using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Engine.Orders;
using Pulsar4X.Events;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Names;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// ADA-347: the Pause box on an order in the orders list pauses the game when that order completes.
/// It did not for a Refuel: an order that finishes inside its own step was marked done by the
/// queue's second pass, so the first pass, the only one that looked at the box, never saw it finish.
/// </summary>
[TestFixture]
[NonParallelizable]
public class OrderPauseOnCompleteTests
{
    Game _game = null!;
    Entity _faction = null!;
    StarSystem _sol = null!;
    Entity _ship = null!;
    Entity _hq = null!;
    ICargoable _fuel = null!;
    CommandTranslator _translator = null!;

    [SetUp]
    public void SetUp()
    {
        ModsState.RefreshModsList("Data");
        var paths = new[] { ModsState.AvailableMods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), "Pulsar4x.Scenario.EarlyTech");
        var catalog = GameLifecycle.BuildCatalog(store);
        var request = GameLifecycle.BuildQuickstartRequest(paths, catalog, 12345678);
        var result = GameLifecycle.CreateGameCore(store, request);
        Assert.That(result, Is.Not.Null, "CreateGameCore returned null");
        _game = result!.Value.game;
        _faction = result.Value.faction;
        _game.Settings.EnforceSingleThread = true;
        _sol = _game.Systems.Single(s => s.ID == "system-sol");
        _ship = _sol.GetAllEntitiesWithDataBlob<ShipInfoDB>()
            .Single(s => (s.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).GetName(_faction.Id) == "Starship I");
        var earth = NameLookup.GetFirstEntityWithName(_sol, "Earth");
        _hq = _sol.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
            .First(c => c.FactionOwnerID == _faction.Id && (c.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity == earth);
        Assert.That(FuelSituation.TryGetFuelMass(_ship, out _fuel, out _, out _), Is.True);
        _translator = new CommandTranslator(_game);
    }

    DateTime Now => _game.TimePulse.GameGlobalDateTime;

    [Test, Timeout(300000)]
    public void Refuel_PauseBoxTickedWhileRunning_PausesWhenItCompletes()
    {
        if (!_ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        cargoStorageDB.RemoveCargoByUnit(_fuel, 100_000);
        CargoTransferProcessor.UpdateMassFuelAndDeltaV(_ship);
        var goal = new Goal(GoalType.RefuelAt) { Name = "Refuel", TargetEntityID = _hq.Id };
        AgentProcessor.AssignGoal(_ship, goal);
        Assert.That(goal.Status, Is.EqualTo(GoalStatus.Active), goal.Message);

        RunUntil(() => Queue().Any(a => a.IsRunning), TimeSpan.FromHours(2), TimeSpan.FromMinutes(1));
        var order = Queue().First(a => a.IsRunning && !a.PollFinished());
        Tick(order);

        RunUntil(() => goal.Status is GoalStatus.Completed or GoalStatus.Failed || HaltedOn(order), TimeSpan.FromDays(5), TimeSpan.FromMinutes(30));

        Assert.That(HaltedOn(order), Is.True, $"no OrdersHalt for {order.Name}; goal {goal.Status} '{goal.Message}'");
        Assert.That(order.PollFinished() || order.Status == ActionStatus.Succeeded, Is.True, "the pause is at completion, not before");
        Assert.That(_game.TimePulse.GetPauseReason(_faction.Id), Is.Not.Null, "the clock was told to stop");
        Assert.That(order.PauseOnAction, Is.False, "the box clears once it fires");
    }

    [Test]
    public void SimpleOrder_FinishingInItsOwnStep_Pauses_AndANotStartedOneWaitsForItsEnd()
    {
        var first = new ProbeAction(_ship, Now + TimeSpan.FromMinutes(1), steps: 1);
        var second = new ProbeAction(_ship, Now + TimeSpan.FromMinutes(1), steps: 3);
        Assert.That(_game.OrderHandler.HandleOrder(first), Is.True);
        Assert.That(_game.OrderHandler.HandleOrder(second), Is.True);
        Tick(first);
        Tick(second);

        Step();
        Assert.That(first.Runs, Is.EqualTo(1));
        Assert.That(HaltedOn(first), Is.True, "the first order finished in its own step and paused");
        Assert.That(first.PauseOnAction, Is.False);
        Assert.That(HaltedOn(second), Is.False, "the second has not finished, started or not");

        var limit = Now + TimeSpan.FromDays(1);
        while (second.Runs == 0 && Now < limit)
            Step();
        Assert.That(second.Runs, Is.GreaterThan(0));
        Assert.That(second.PollFinished(), Is.False);
        Assert.That(HaltedOn(second), Is.False, "starting is not the end");
        Assert.That(second.PauseOnAction, Is.True);

        while (!second.PollFinished() && Now < limit)
            Step();
        Assert.That(second.Runs, Is.GreaterThanOrEqualTo(3));
        Assert.That(HaltedOn(second), Is.True, "the box on a queued order fires when it finishes, not when it starts");
        Assert.That(second.PauseOnAction, Is.False);
    }

    [Test]
    public void SimpleOrder_TickedWhileRunning_PausesWhenItFinishesInItsOwnStep()
    {
        var order = new ProbeAction(_ship, Now + TimeSpan.FromMinutes(1), steps: 4);
        Assert.That(_game.OrderHandler.HandleOrder(order), Is.True);
        var limit = Now + TimeSpan.FromDays(1);
        while (!order.IsRunning && Now < limit)
            Step();
        Assert.That(order.IsRunning, Is.True);
        Tick(order);

        while (!order.PollFinished() && Now < limit)
            Step();
        Assert.That(order.PollFinished(), Is.True);
        Assert.That(HaltedOn(order), Is.True);
        Assert.That(_game.TimePulse.GetPauseReason(_faction.Id)?.OrderName, Is.EqualTo(order.Name));
    }

    IEnumerable<Event> Halts() => (_faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB))).EventLog.GetEvents()
        .Where(e => e.EventType == EventType.OrdersHalt);

    void Step()
    {
        _game.TimePulse.TimeStep();
        _game.TimePulse.WaitUntilStopped();
        Assert.That(_game.TimePulse.LastFault, Is.Null, _game.TimePulse.LastFault?.Report);
    }

    IEnumerable<EntityAction> Queue() => (_ship.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB) ? actionQueueDB : throw new KeyNotFoundException(nameof(ActionQueueDB))).ActionList;

    void Tick(EntityAction order)
    {
        var result = _translator.Translate(_faction, _ship, new SetOrderPauseCommand(_ship.Id, order.CmdID, true));
        Assert.That(result.Accepted, Is.True, result.RejectionReason);
    }

    bool HaltedOn(EntityAction order) => Halts().Any(e => e.Message.EndsWith(order.Name));

    void RunUntil(Func<bool> done, TimeSpan limit, TimeSpan step)
    {
        var end = Now + limit;
        while (!done() && Now < end)
        {
            _game.TimePulse.TimeStep(Now + step);
            _game.TimePulse.WaitUntilStopped();
            Assert.That(_game.TimePulse.LastFault, Is.Null, _game.TimePulse.LastFault?.Report);
        }
    }

    sealed class ProbeAction : EntityAction
    {
        readonly Entity _entity;
        readonly int _steps;
        public int Runs;

        public ProbeAction(Entity entity, DateTime when, int steps)
        {
            _entity = entity;
            _steps = steps;
            EntityCommandingGuid = entity.Id;
            RequestingFactionGuid = entity.FactionOwnerID;
            ActionOnDate = when;
            CreatedDate = when;
        }

        public override ActionLaneTypes ActionLanes => ActionLaneTypes.Movement;
        public override bool IsBlocking => true;
        public override string Name => "Probe" + _steps;
        public override string Details => Name;
        internal override Entity EntityCommanding => _entity;
        internal override bool IsValidCommand(Game game) => true;

        internal override void Execute(DateTime atDateTime)
        {
            Runs++;
            MarkRunning();
            if (Runs >= _steps)
                Succeed();
        }

        public override EntityAction Clone() => throw new NotImplementedException();
    }
}
