using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.Galaxy;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.People;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// How often an agent runs and what a pass costs: a ship in a long warp sleeps until the warp ends, and still answers
/// its arrival and a new order at once.
/// </summary>
[TestFixture]
public class AgentProcessorPollingTests
{
    Game _game = null!;
    StarSystem _sys = null!;
    Entity _sol = null!;
    Entity _planet = null!;

    [SetUp]
    public void SetUp()
    {
        _game = NewGame();
        _sys = NewSystem(_game, "Sol", out _sol);
        _planet = AddPlanet(_sys, _sol);
    }

    // ------------------------------------------------------------------ wakes

    [Test]
    public void AFleetsWarpingShips_AreNotPolled_WhileTheBubbleIsUp()
    {
        var faction = FactionFactory.CreateFaction(_game, "flight");
        var fleet = FleetFactory.Create(_sys, faction.Id, "flight");
        var ships = new[] { AddShip(_sys, _sol, 0), AddShip(_sys, _sol, 1e9) };
        foreach (var ship in ships)
        {
            ship.FactionOwnerID = faction.Id;
            fleet.Blob<FleetDB>().AddChild(ship);
        }

        AgentProcessor.AssignGoal(fleet, new Goal(GoalType.MoveTo) { TargetEntityID = _planet.Id });
        Advance(TimeSpan.FromMinutes(1));

        foreach (var ship in ships)
        {
            Assert.That(ship.Blob<GoalsDB>().ActiveGoal!.Status, Is.EqualTo(GoalStatus.Active), "the hand-down pays only the relay delay");
            Assert.That(ship.Blob<WarpMovingDB>().HasStarted, Is.True);
            Assert.That(ship.Blob<WarpMovingDB>().PredictedExitTime, Is.GreaterThan(_sys.StarSysDateTime.AddDays(1)), "precondition: a long warp");
        }
        var before = ships.Select(ship => ship.Blob<GoalsDB>().AgentPasses).ToList();

        Advance(TimeSpan.FromDays(1));

        for (int i = 0; i < ships.Length; i++)
        {
            Assert.That(ships[i].Blob<GoalsDB>().AgentPasses - before[i], Is.LessThanOrEqualTo(1), "one backstop wake a day at most");
            Assert.That(AgentWakes(ships[i]), Has.Count.EqualTo(1), "never left without a wake");
        }
    }

    [Test]
    public void TheEndOfTheWarp_WakesTheAgentAtOnce()
    {
        var ship = AddShip(_sys, _sol, 0);
        var goal = new Goal(GoalType.MoveTo) { TargetEntityID = _planet.Id };
        AgentProcessor.AssignGoal(ship, goal);
        Assert.That(ship.TryGetDataBlob<WarpMovingDB>(out var bubble), Is.True, goal.Status + " " + goal.Message);
        var warp = ship.Blob<ActionQueueDB>().ActionsFor(goal).OfType<WarpMoveAction>().Single();
        var exit = bubble!.PredictedExitTime;

        _game.TimePulse.TimeStep(exit - TimeSpan.FromMinutes(1));
        Assert.That(warp.IsRunning, Is.True);
        int before = ship.Blob<GoalsDB>().AgentPasses;

        _game.TimePulse.TimeStep(exit + TimeSpan.FromSeconds(1));

        Assert.That(_game.TimePulse.LastFault, Is.Null);
        Assert.That(warp.Status, Is.EqualTo(ActionStatus.Succeeded));
        Assert.That(ship.Blob<GoalsDB>().AgentPasses, Is.GreaterThan(before));
        Assert.That(ship.Blob<ActionQueueDB>().ActionList, Does.Not.Contain(warp), "the agent checked the finished warp off");
    }

    [Test]
    public void AFailedLine_WakesTheSleepingAgent()
    {
        var (ship, goal, line) = ShipOnALine();
        AgentProcessor.RunAgentNow(ship);
        Assert.That(AgentWakes(ship).Single(), Is.EqualTo(_sys.StarSysDateTime + AgentProcessor.BlockedBackstop));

        line.Break();
        Advance(TimeSpan.FromMinutes(20));

        Assert.That(goal.Status, Is.EqualTo(GoalStatus.Failed));
        Assert.That(goal.Message, Is.EqualTo("broken"));
    }

    [Test]
    public void AHandedOrder_IsReadAfterTheRelayDelay_AndPlannedWhenTheOldLineEnds()
    {
        var (ship, _, line) = ShipOnALine();
        AgentProcessor.RunAgentNow(ship);

        var handed = new Goal(GoalType.MoveTo) { TargetEntityID = _planet.Id };
        var relayed = _sys.StarSysDateTime + CommanderSkills.DefaultRelayDelay;
        AgentProcessor.AssignGoal(ship, handed, relayed);
        Assert.That(AgentWakes(ship).Single(), Is.EqualTo(relayed), "it replaces the backstop");
        Advance(TimeSpan.FromSeconds(2));
        Assert.That(handed.Message, Does.StartWith("waiting for the current manoeuvre"));

        line.Break();
        Advance(TimeSpan.FromMinutes(20));
        Assert.That(handed.Status, Is.EqualTo(GoalStatus.Active), handed.Message);
        Assert.That(ship.Blob<ActionQueueDB>().ActionsFor(handed).OfType<WarpMoveAction>().Any(), Is.True);
    }

    [Test]
    public void APlayersOrder_RunsInsideTheCall()
    {
        var (ship, _, _) = ShipOnALine();
        AgentProcessor.RunAgentNow(ship);
        int before = ship.Blob<GoalsDB>().AgentPasses;
        AgentProcessor.AssignGoal(ship, new Goal(GoalType.MoveTo) { TargetEntityID = _planet.Id });
        Assert.That(ship.Blob<GoalsDB>().AgentPasses, Is.GreaterThan(before));
    }

    [Test]
    public void ALineThatHasNotStarted_IsStillRechecked()
    {
        var (ship, _, line) = ShipOnALine();
        line.Status = ActionStatus.Queued;
        AgentProcessor.RunAgentNow(ship);
        Assert.That(AgentWakes(ship).Single(), Is.EqualTo(_sys.StarSysDateTime + CommanderSkills.DefaultRecheckInterval));
    }

    // ------------------------------------------------------------------ the interrupt queue

    [Test]
    public void Reschedule_LeavesEveryOtherInterruptInItsOrder_AndCopiesNothing()
    {
        var (ship, other) = (AddShip(_sys, _sol, 0), AddShip(_sys, _sol, 1e9));
        var pulses = _sys.ManagerSubpulses;
        var at = _sys.StarSysDateTime.AddHours(1);
        for (int i = 0; i < 500; i++)
        {
            pulses.AddEntityInterupt(at, "tie " + i, i % 2 == 0 ? ship : other);
            pulses.AddEntityInterupt(at.AddMinutes(i), nameof(AgentProcessor), i % 5 == 0 ? ship : other);
        }
        bool Kept(TimeQueueItem<(string, Entity)> row) => row.Item != (nameof(AgentProcessor), ship);
        var expected = pulses.InstanceProcessorsQueue.Where(Kept).Select(row => (row.Time, row.Item)).ToList();

        AgentProcessor.ScheduleAgent(ship, at.AddDays(1));
        Assert.That(pulses.InstanceProcessorsQueue.Where(Kept).Select(row => (row.Time, row.Item)), Is.EqualTo(expected));
        Assert.That(AgentWakes(ship).Single(), Is.EqualTo(at.AddDays(1)));

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
            AgentProcessor.ScheduleAgent(ship, at.AddDays(1));
        long perCall = (GC.GetAllocatedBytesForCurrentThread() - before) / 100;
        Assert.That(perCall, Is.LessThan(1000), "a copy of the queue is over 8,000 bytes");
    }

    // ------------------------------------------------------------------ OrdersChanged

    [Test]
    public void APassThatChangesNothing_IsSilent_AndARealChangeIsNot()
    {
        var (ship, goal, line) = ShipOnALine();
        var heard = Listen(ship);
        AgentProcessor.RunAgentNow(ship);
        Assert.That(heard(), Is.EqualTo(1), "nothing was published for this unit yet");

        for (int i = 0; i < 5; i++)
            AgentProcessor.RunAgentNow(ship);
        Assert.That(heard(), Is.Zero);

        goal.Message = "something new";
        AgentProcessor.RunAgentNow(ship);
        Assert.That(heard(), Is.EqualTo(1), "a goal message");

        ship.Blob<ActionQueueDB>().Enqueue(new HeldLine(ship) { ParentGoalId = goal.Id });
        AgentProcessor.RunAgentNow(ship);
        Assert.That(heard(), Is.EqualTo(1), "a new line");

        ShipLogBook.Append(ship, ship.StarSysDateTime, Pulsar4X.Api.ShipLogKind.Own, "a log line");
        AgentProcessor.RunAgentNow(ship);
        Assert.That(heard(), Is.EqualTo(1), "a log line");

        line.Break();
        AgentProcessor.RunAgentNow(ship);
        Assert.That(goal.Status, Is.EqualTo(GoalStatus.Failed));
        Assert.That(heard(), Is.EqualTo(1), "a failed goal");

        AgentProcessor.AssignGoal(ship, new Goal(GoalType.MoveTo) { TargetEntityID = _planet.Id });
        Assert.That(heard(), Is.GreaterThan(0), "a new order");
    }

    [Test]
    public void AfterSomebodyElsePublishes_TheNextPassSpeaksUpAgain()
    {
        var (ship, _, _) = ShipOnALine();
        AgentProcessor.RunAgentNow(ship);
        var heard = Listen(ship);
        AgentProcessor.RunAgentNow(ship);
        Assert.That(heard(), Is.Zero);

        // The client was sent the orders as they were at that moment, which may have been in the middle of a pass.
        OrdersMark.Forget(ship);
        AgentProcessor.RunAgentNow(ship);
        Assert.That(heard(), Is.EqualTo(1));
    }

    // ------------------------------------------------------------------ weights

    [Test]
    public void Weights_AreKept_UntilWhatTheyComeFromChanges()
    {
        var ship = AddShip(_sys, _sol, 0);
        var goals = new GoalsDB();
        ship.SetDataBlob(goals);
        var captain = new AgentDB();
        GoalWeighting.Recalculate(goals, ship, captain);

        // True when the weights were built again.
        bool Rebuilt()
        {
            var kept = goals.EffectiveGoals[GoalType.StayAlive];
            GoalWeighting.Recalculate(goals, ship, captain);
            return !ReferenceEquals(kept, goals.EffectiveGoals[GoalType.StayAlive]);
        }

        Assert.That(Rebuilt(), Is.False);

        Assert.That(goals.EffectiveGoals[GoalType.Scout].Weight, Is.LessThan(0));
        ship.SetDataBlob(new Pulsar4X.Sensors.SensorAbilityDB());
        Assert.That(Rebuilt(), Is.True, "a component gave a new ability");
        Assert.That(goals.EffectiveGoals[GoalType.Scout].Weight, Is.GreaterThan(0));
        Assert.That(Rebuilt(), Is.False);

        ship.RemoveDataBlob<Pulsar4X.Sensors.SensorAbilityDB>();
        Assert.That(Rebuilt(), Is.True, "the component was lost");
        Assert.That(goals.EffectiveGoals[GoalType.Scout].Weight, Is.LessThan(0));

        captain.Caution = 2;
        Assert.That(Rebuilt(), Is.True, "another temper");

        goals.OrdersModifiers[GoalType.StayAlive] = 3;
        Assert.That(Rebuilt(), Is.True, "a superior's word");
        goals.OrdersModifiers[GoalType.StayAlive] = 4;
        Assert.That(Rebuilt(), Is.True, "and a stronger one");
        goals.OrdersModifiers.Clear();
        Assert.That(Rebuilt(), Is.True, "taken back");
        Assert.That(Rebuilt(), Is.False);
    }

    [Test]
    public void AnUnchangedUnit_WeighsWithoutBuildingGoals()
    {
        var ship = AddShip(_sys, _sol, 0);
        var goals = new GoalsDB();
        GoalWeighting.Recalculate(goals, ship, null);
        GoalWeighting.Recalculate(goals, ship, null);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
            GoalWeighting.Recalculate(goals, ship, null);
        long perCall = (GC.GetAllocatedBytesForCurrentThread() - before) / 100;
        TestContext.Out.WriteLine("bytes per unchanged Recalculate: " + perCall);
        Assert.That(perCall, Is.LessThan(1000), "building them is over 10,000 bytes");
    }

    [Test]
    public void APickedTask_IsNotTheKeptWeight()
    {
        var ship = AddShip(_sys, _sol, 0);
        ship.SetDataBlob(new Pulsar4X.Sensors.SensorAbilityDB());
        var goals = new GoalsDB();
        GoalWeighting.Recalculate(goals, ship, null);
        var first = GoalWeighting.PickAutonomousTask(goals)!;
        var kept = goals.EffectiveGoals[first.Type];
        Assert.That(first, Is.Not.SameAs(kept));
        Assert.That(first.Choice, Is.Not.SameAs(kept.Choice));
        first.Status = GoalStatus.Failed;

        var second = GoalWeighting.PickAutonomousTask(goals)!;
        Assert.That(second.Id, Is.Not.EqualTo(first.Id), "each pick is an order of its own");
        Assert.That(second.Status, Is.EqualTo(GoalStatus.Planning));
    }

    // ------------------------------------------------------------------ threads

    /// <summary>
    /// What a threaded step does: each system on its own thread, all giving orders at once through the shared statics.
    /// </summary>
    [Test]
    public void OrdersInParallelSystems_KeepTheSharedStateWhole()
    {
        const int systems = 8, rounds = 150;
        var scenes = new List<(StarSystem System, Entity Ship)>();
        for (int i = 0; i < systems; i++)
        {
            var system = NewSystem(_game, "Parallel " + i, out var star);
            system.TopUpIdBlocks();
            scenes.Add((system, AddShip(system, star, 0)));
        }
        AgentProcessor._loggedOrder.Clear();

        Parallel.ForEach(scenes, new ParallelOptions { MaxDegreeOfParallelism = systems }, scene =>
        {
            using var processing = scene.System.EnterProcessing();
            for (int round = 0; round < rounds; round++)
            {
                var goal = new Goal(GoalType.MoveTo) { TargetEntityID = scene.Ship.Id };
                AgentProcessor.AssignGoal(scene.Ship, goal);
                AgentProcessor.RunAgentNow(scene.Ship);
                if (goal.Status == GoalStatus.Planning)
                    throw new InvalidOperationException("the order was not planned");
            }
        });

        Assert.That(AgentProcessor._loggedOrder, Is.Empty, "every order took its own entry back");
        foreach (var (_, ship) in scenes)
            Assert.That(ship.Blob<GoalsDB>().AgentPasses, Is.EqualTo(2 * rounds));
    }

    [Test]
    public void LoggedOrders_LoseNothing_UnderConcurrentUse()
    {
        AgentProcessor._loggedOrder.Clear();
        Parallel.For(0, 20_000, i =>
        {
            string id = "order " + i;
            Assert.That(AgentProcessor._loggedOrder.TryAdd(id, 0), Is.True);
            Assert.That(AgentProcessor._loggedOrder.ContainsKey(id), Is.True);
            if (i % 2 == 0)
                Assert.That(AgentProcessor._loggedOrder.TryRemove(id, out _), Is.True);
        });
        Assert.That(AgentProcessor._loggedOrder, Has.Count.EqualTo(10_000));
        AgentProcessor._loggedOrder.Clear();
    }

    [Test]
    public void TheFactionsGoodsList_TakesNewGoods_WhileOtherThreadsLookThemUp()
    {
        var goods = new Pulsar4X.Storage.CargoDefinitionsLibrary();
        Parallel.For(0, 4_000, i =>
        {
            goods.Add(new Good(i));
            Assert.That(goods.Contains("good " + i), Is.True);
        });
        Assert.That(goods.GetAll().Count, Is.EqualTo(4_000));
    }

    // ------------------------------------------------------------------ helpers

    void Advance(TimeSpan span)
    {
        _game.TimePulse.TimeStep(_game.TimePulse.GameGlobalDateTime + span);
        Assert.That(_game.TimePulse.LastFault, Is.Null);
    }

    /// <summary>Returns how many OrdersChanged there were for the unit since it was last asked.</summary>
    Func<int> Listen(Entity unit)
    {
        int count = 0;
        _game.Messages.Subscribe(Pulsar4X.Messaging.MessageTypes.OrdersChanged, message =>
        {
            if (message.EntityId == unit.Id)
                System.Threading.Interlocked.Increment(ref count);
            return Task.CompletedTask;
        });
        return () => System.Threading.Interlocked.Exchange(ref count, 0);
    }

    static List<DateTime> AgentWakes(Entity entity)
        => entity.Manager!.ManagerSubpulses.InstanceProcessorsQueue
            .Where(row => row.Item.Item1 == nameof(AgentProcessor) && row.Item.Item2 == entity)
            .Select(row => row.Time).ToList();

    /// <summary>A ship under way on a goal with one running, blocking line that ends only when the test says so.</summary>
    (Entity Ship, Goal Goal, HeldLine Line) ShipOnALine()
    {
        var ship = AddShip(_sys, _sol, 0);
        var goal = new Goal(GoalType.MoveTo) { Status = GoalStatus.Active, TargetEntityID = _planet.Id };
        ship.SetDataBlob(new GoalsDB { ActiveGoal = goal, GivenGoal = goal });
        var line = new HeldLine(ship) { ParentGoalId = goal.Id, Status = ActionStatus.Running };
        ship.Blob<ActionQueueDB>().Enqueue(line);
        return (ship, goal, line);
    }

    static Game NewGame()
    {
        var modLoader = new ModLoader();
        var store = new ModDataStore();
        modLoader.LoadModManifest("Data/basemod/modInfo.json", store);
        modLoader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        var game = new Game(new NewGameSettings(), store);
        game.Settings.StrictNewtonion = true;
        game.Settings.EnforceSingleThread = true;
        game.Settings.EnableMultiThreading = false;
        return game;
    }

    static StarSystem NewSystem(Game game, string name, out Entity star)
    {
        var system = new StarSystem();
        system.Initialize(game, name, -1);
        system.SetActivityStateInternal(SystemActivityState.Foreground);
        star = TestingUtilities.BasicSol(system);
        return system;
    }

    static Entity AddPlanet(StarSystem system, Entity star)
    {
        const double mass = 5.972e24;
        var planet = Entity.Create();
        system.AddEntity(planet, new BaseDataBlob[]
        {
            new PositionDB(),
            MassVolumeDB.NewFromMassAndRadius_m(mass, 6_371_000),
            OrbitDB.FromAsteroidFormat(star, star.Blob<MassVolumeDB>().MassDry, mass, 1.0, 0, 0, 0, 0, 0, system.StarSysDateTime),
            new NameDB("planet"),
        });
        OrbitProcessor.ProcessEntity(planet, system.StarSysDateTime);
        return planet;
    }

    static Entity AddShip(StarSystem system, Entity star, double offset)
    {
        var energy = new EnergyGenAbilityDB(system.StarSysDateTime) { EnergyType = new Electricity() };
        energy.EnergyStored["electricity"] = 1e12;
        energy.EnergyStoreMax["electricity"] = 1e12;
        var position = new PositionDB { AbsolutePosition = new Vector3(2e12, offset, 0) };
        var ship = Entity.Create();
        system.AddEntity(ship, new BaseDataBlob[]
        {
            position,
            MassVolumeDB.NewFromMassAndRadius_m(1e6, 20),
            new WarpAbilityDB { MaxSpeed = 5e6, EnergyType = "electricity" },
            energy,
            new ShipInfoDB(),
            new ActionQueueDB(),
            new NameDB("ship"),
        });
        position.SetParent(star);
        return ship;
    }

    sealed class HeldLine : EntityAction
    {
        readonly Entity _ship;
        public HeldLine(Entity ship)
        {
            _ship = ship;
            EntityCommandingGuid = ship.Id;
            RequestingFactionGuid = ship.FactionOwnerID;
            ActionOnDate = ship.StarSysDateTime;
        }

        public void Break() => Fail("broken");

        public override ActionLaneTypes ActionLanes => ActionLaneTypes.Movement;
        public override bool IsBlocking => true;
        public override string Name => "hold";
        public override string Details => "";
        internal override Entity EntityCommanding => _ship;
        internal override bool IsValidCommand(Game game) => true;
        internal override void Execute(DateTime atDateTime) { }
        public override EntityAction Clone() => new HeldLine(_ship);
    }

    sealed class Good(int id) : Pulsar4X.Storage.ICargoable
    {
        public int ID => id;
        public string UniqueID => "good " + id;
        public string CargoTypeID => "general-storage";
        public string Name => UniqueID;
        public long MassPerUnit => 1;
        public double VolumePerUnit => 1;
    }

    sealed class Electricity : Pulsar4X.Storage.ICargoable
    {
        public int ID => 0;
        public string UniqueID => "electricity";
        public string CargoTypeID => "energy";
        public string Name => "electricity";
        public long MassPerUnit => 0;
        public double VolumePerUnit => 0;
    }
}
