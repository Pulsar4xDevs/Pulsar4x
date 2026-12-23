using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Fleets;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Industry;
using Pulsar4X.Interfaces;
using Pulsar4X.JumpPoints;
using Pulsar4X.Logistics;
using Pulsar4X.Messaging;
using Pulsar4X.Movement;
using Pulsar4X.People;
using Pulsar4X.Sensors;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace GameEngine.Engine.Orders;

interface IGoalPlanner
{
    GoalType Type { get; }

    PlanResult Plan(Entity managedEntity, Goal goal, DateTime atDateTime);

    /// <summary>
    /// Default drops every line on cancel-now, and leaves the line that has already
    /// started on cancel-when-convenient. MoveTo keeps a warp that is already up.
    /// </summary>
    void Cancel(Entity unit, Goal goal, DateTime at, CancelTiming timing)
        => GoalCancel.Apply(unit, goal, at, timing);
}

/// <summary>
/// Buy-then-sell pair a planner chose. The agent copies it onto the goal.
/// Planners do not write the goal themselves.
/// </summary>
public sealed class PlannedRoute
{
    public string CargoId = "";
    public int SourceEntityId = -1;
    public int DestEntityId = -1;
}

public readonly struct PlanResult
{
    public GoalStatus Status { get; init; }  // Active = “go ahead”, Completed/Failed = terminal
    public string Message { get; init; }
    public IReadOnlyList<EntityAction> Actions { get; init; }
    public IReadOnlyList<(Entity Sub, Goal Goal)> SubGoals { get; init; }
    /// <summary>Set when this plan commits a trade or freight pair. Null leaves the goal's route alone.</summary>
    public PlannedRoute? Route { get; init; }

    public PlanResult WithRoute(PlannedRoute route) => new()
    {
        Status = Status,
        Message = Message,
        Actions = Actions,
        SubGoals = SubGoals,
        Route = route,
    };

    public PlanResult WithMessage(string message) => new()
    {
        Status = Status,
        Message = message,
        Actions = Actions,
        SubGoals = SubGoals,
        Route = Route,
    };

    public static PlanResult Continue(params EntityAction[] actions) => new()
    {
        Status = GoalStatus.Active,
        Actions = actions,
        SubGoals = Array.Empty<(Entity, Goal)>(),
        Message = "",
    };
    public static PlanResult Continue(List<EntityAction> actions, string message = "") => new()
    {
        Status = GoalStatus.Active,
        Actions = actions,
        SubGoals = Array.Empty<(Entity, Goal)>(),
        Message = message,
    };
    
    public static PlanResult Continue(List<(Entity subordinate, Goal goal)> subgoals) => new()
    {
        Status = GoalStatus.Active,
        Actions = Array.Empty<EntityAction>(),
        SubGoals = subgoals,
        Message = "",
    };

    public static PlanResult Done(string message = "") => new()
    {
        Status = GoalStatus.Completed,
        Message = message,
        Actions = Array.Empty<EntityAction>(),
        SubGoals = Array.Empty<(Entity, Goal)>(),
    };

    public static PlanResult Fail(string message) => new()
    {
        Status = GoalStatus.Failed,
        Message = message,
        Actions = Array.Empty<EntityAction>(),
        SubGoals = Array.Empty<(Entity, Goal)>(),
    };
}



public class AgentProcessor : IInstanceProcessor
{
    // RecheckInterval / RelayDelay: CommanderSkills (Command/Nav). Default if no commander.

    // One planner per goal type: adding a goal type == adding an IGoalToActionsPlanner, no switch.
    private static readonly Dictionary<GoalType, IGoalPlanner> _planners;

    static AgentProcessor()
    {
        _planners = FindPlanners();
    }


    internal override void ProcessEntity(Entity entity, DateTime atDateTime)
    {
        // Interrupt path must share RunAgentNow's re-entry gate: SubmitActions →
        // HandleOrder → ActionQueueProcessor can wake us while this call is still
        // inside Planning/Active. Nested Planning overflows; a lagged
        // GameGlobalDateTime RecheckInterval lands in the past.
        RunAgentNow(entity, atDateTime);
    }

    internal static void ProcessEntityStatic(Entity entity, DateTime atDateTime)
    {
        //check if the entity given is a commander, or if it's an entity a commander is managing. 
        Entity managedEntity = entity;
        Entity agentHost = entity;
        if (entity.TryGetDataBlob<CommanderDB>(out var commanderDB) && commanderDB.AssignedTo != -1)
        {
            if (!entity.Manager.TryGetGlobalEntityById(commanderDB.AssignedTo, out managedEntity))
                return;
        }

        if (!managedEntity.TryGetDataBlob<GoalsDB>(out var goalsDB))
            return; // nothing tasked

        // Orient: AgentDB is optional (personality defaults inside GoalWeighting).
        agentHost.TryGetDataBlob<AgentDB>(out var agentDB);
        GoalWeighting.Recalculate(goalsDB, managedEntity, agentDB);

        Goal? goal = goalsDB.ActiveGoal;
        bool idle = goal == null || goal.Status is GoalStatus.Completed or GoalStatus.Failed;
        if (idle)
        {
            // A player order stays, including one that already finished.
            if (goalsDB.GivenGoal != null)
                return;

            var picked = GoalWeighting.PickAutonomousTask(goalsDB);
            if (picked == null)
                return;

            // AssignGoal would re-enter RunAgentNow and defer the plan. This wake keeps the goal.
            goal = new Goal(picked.Type);
            goalsDB.GivenGoal = goal;
            goalsDB.ActiveGoal = goal;
        }

        if (goal.PlayerCancelled)
        {
            GoalCancel.Settle(managedEntity, agentHost, goal, atDateTime);
            return;
        }

        bool isFleet = managedEntity.HasDataBlob<FleetDB>();
        bool isShip = managedEntity.HasDataBlob<ShipInfoDB>();

        switch (goal.Status)
        {
            case GoalStatus.Planning:
            {
                if (!_planners.TryGetValue(goal.Type, out var planner))
                {
                    Fail(goal, $"no planner for {goal.Type}");
                    break;
                }

                // A replaced order may still be finishing a burn or coast. Planning now would
                // plan from where the ship is, not where that line leaves it. Its finish wakes us.
                if (isShip && FinishingReplacedOrder(managedEntity, goal))
                {
                    goal.Message = "waiting for the current manoeuvre to finish";
                    ScheduleAgent(agentHost, atDateTime + CommanderSkills.RecheckInterval(managedEntity));
                    break;
                }

                // Planners return data only; agent commits status and side effects.
                // PlanResult.Continue → Status.Active; Done → Completed; Fail → Failed.
                PlanResult plan = planner.Plan(managedEntity, goal, atDateTime);
                ApplyPlanMessage(goal, plan);

                if (plan.Status is GoalStatus.Failed or GoalStatus.Completed)
                {
                    goal.Status = plan.Status;
                    break;
                }

                // Continue: enqueue work, then mark Active.
                HandDown(managedEntity, goal, plan.SubGoals, atDateTime);
                NotePassengerCommitment(managedEntity, goal);
                SubmitActions(managedEntity, goal, plan.Actions, atDateTime);

                goal.Status = GoalStatus.Active;
                ScheduleAgent(agentHost, atDateTime + CommanderSkills.RecheckInterval(managedEntity));
                break;
            }

            case GoalStatus.Active:
            {
                if (isFleet)
                {
                    // Optional top-up: re-plan so free ships get remaining POIs (survey, etc.).
                    if (_planners.TryGetValue(goal.Type, out var planner))
                    {
                        var plan = planner.Plan(managedEntity, goal, atDateTime);
                        ApplyPlanMessage(goal, plan);
                        if (plan.Status is GoalStatus.Failed or GoalStatus.Completed)
                        {
                            goal.Status = plan.Status;
                            break;
                        }
                        HandDown(managedEntity, goal, plan.SubGoals, atDateTime);
                        NotePassengerCommitment(managedEntity, goal);
                    }

                    // TODO: cancel-propagation to siblings on failure.
                    // A standing job stays active when its child finishes or fails.
                    // The next wake hands the next child. Player survey and mine still complete.
                    // Fleet bootstrap and a fleet shipment are multi-trip: the planner decides when it is done or failed, one ship's
                    // finished or failed trip does not end the order.
                    bool standing = goal.Type is GoalType.SurveyStanding or GoalType.MineStanding or GoalType.FleetBootstrap
                        or GoalType.FleetDeliverShipment or GoalType.FleetPassengers;
                    var mine = SubGoalsOf(managedEntity, goal);
                    if (!standing && mine.Count > 0 && mine.All(g => g.Status == GoalStatus.Completed))
                        goal.Status = GoalStatus.Completed;
                    else if (!standing && mine.Any(g => g.Status == GoalStatus.Failed))
                        Fail(goal, "a subordinate's goal failed");
                    else
                        ScheduleAgent(agentHost, atDateTime + CommanderSkills.RecheckInterval(managedEntity));
                    break;
                }

                if (managedEntity.HasDataBlob<ColonyInfoDB>())
                {
                    // Standing colony work plans again when this goal has nothing left but a
                    // refining batch. That order stays until the batch completes. The industry
                    // planner will not add another while the line still has the job.
                    managedEntity.TryGetDataBlob<ActionQueueDB>(out var queue);
                    if (queue != null && queue.ActionsFor(goal).Any(a => a.Status == ActionStatus.Failed))
                    {
                        Fail(goal, FailedActionReason(queue.ActionsFor(goal)));
                        queue.ClearFor(goal);
                        break;
                    }

                    if (queue != null)
                    {
                        queue.ActionList.RemoveAll(a =>
                            a.ParentGoalId == goal.Id && a.Status == ActionStatus.Succeeded);
                    }

                    bool stillQueued = queue != null
                        && queue.ActionsFor(goal).Any(action => action is not IndustryOrder2);
                    if (!stillQueued)
                    {
                        if (!_planners.TryGetValue(goal.Type, out var planner))
                        {
                            Fail(goal, $"no planner for {goal.Type}");
                            break;
                        }

                        var plan = planner.Plan(managedEntity, goal, atDateTime);
                        ApplyPlanMessage(goal, plan);
                        if (plan.Status is GoalStatus.Failed or GoalStatus.Completed)
                        {
                            goal.Status = plan.Status;
                            if (plan.Status == GoalStatus.Failed && queue != null)
                                queue.ClearFor(goal);
                            break;
                        }

                        HandDown(managedEntity, goal, plan.SubGoals, atDateTime);
                        NotePassengerCommitment(managedEntity, goal);
                        SubmitActions(managedEntity, goal, plan.Actions, atDateTime);
                    }

                    // The market goals pass once a game day (the reorder point makes an extra wake harmless).
                    ScheduleAgent(agentHost, atDateTime + CommanderSkills.ColonyRecheckInterval(managedEntity, goal));
                    break;
                }

                if (isShip)
                {
                    if (!managedEntity.TryGetDataBlob<ActionQueueDB>(out var queue))
                        break;

                    var actions = queue.ActionsFor(goal);

                    if (actions.Any(a => a.Status == ActionStatus.Failed))
                    {
                        Fail(goal, FailedActionReason(actions));
                        queue.ClearFor(goal);
                    }
                    else
                    {
                        bool boundary = actions.Any(a => a.Status == ActionStatus.Succeeded);
                        // A Pause box on a line that ended before the ActionQueueProcessor saw it fires here.
                        foreach (var done in actions)
                        {
                            if (done.Status == ActionStatus.Succeeded && done.PauseOnAction)
                                ActionQueueProcessor.HaltOnOneShot(done, atDateTime, null);
                        }
                        queue.ActionList.RemoveAll(a =>
                            a.ParentGoalId == goal.Id && a.Status == ActionStatus.Succeeded);

                        if (boundary)
                        {
                            // Preview follow-ons (e.g. circularise queued at Planning) are
                            // stale once the world has changed. Drop unstarted ones and Plan()
                            // from the world as it is now. Don't mark Completed in the gap.
                            // A Pause box ticked on a dropped one moves to the goal's new last
                            // order, or pauses now when the goal ends here.
                            var ticked = queue.ActionsFor(goal).FirstOrDefault(a =>
                                a.Status == ActionStatus.Queued && a.PauseOnAction);
                            queue.ActionList.RemoveAll(a =>
                                a.ParentGoalId == goal.Id && a.Status == ActionStatus.Queued);

                            if (!_planners.TryGetValue(goal.Type, out var planner))
                            {
                                Fail(goal, $"no planner for {goal.Type}");
                                break;
                            }

                            var plan = planner.Plan(managedEntity, goal, atDateTime);
                            ApplyPlanMessage(goal, plan);
                            if (plan.Status is GoalStatus.Failed or GoalStatus.Completed)
                            {
                                goal.Status = plan.Status;
                                if (plan.Status == GoalStatus.Failed)
                                    queue.ClearFor(goal);
                                if (ticked != null)
                                    ActionQueueProcessor.HaltOnOneShot(ticked, atDateTime, null);
                                break;
                            }

                            HandDown(managedEntity, goal, plan.SubGoals, atDateTime);
                            NotePassengerCommitment(managedEntity, goal);
                            SubmitActions(managedEntity, goal, plan.Actions, atDateTime);
                            if (ticked != null)
                            {
                                var last = queue.ActionsFor(goal).LastOrDefault(a => !a.PollFinished());
                                if (last != null)
                                    last.PauseOnAction = true;
                                else
                                    ActionQueueProcessor.HaltOnOneShot(ticked, atDateTime, null);
                            }
                            ScheduleAgent(agentHost, atDateTime + CommanderSkills.RecheckInterval(managedEntity));
                        }
                        else if (!queue.ActionsFor(goal).Any())
                            goal.Status = GoalStatus.Completed;
                        else
                            ScheduleAgent(agentHost, atDateTime + CommanderSkills.RecheckInterval(managedEntity));
                    }
                    break;
                }

                Fail(goal, "managed entity is not a ship or a fleet");
                break;
            }
        }

        if (goal.Status is GoalStatus.Completed or GoalStatus.Failed)
            ShipLogBook.NoteOutcome(managedEntity, goal, atDateTime);

        if (goal.Status == GoalStatus.Completed)
            CommanderSkills.GrantForCompleted(managedEntity, goal);
    }
    
    // -----------------------------------------------------------------
    // helpers
    // -----------------------------------------------------------------

    
    /// <summary>
    /// finds planners via reflection so we don't have to manualy add them.
    /// </summary>
    /// <returns></returns>
    /// <exception cref="InvalidOperationException"></exception>
    static Dictionary<GoalType, IGoalPlanner> FindPlanners()
    {
        var planners = new Dictionary<GoalType, IGoalPlanner>();

        // Only this assembly and those built against it can hold a planner. Scanning every loaded assembly (ImGui, SDL,
        // Json.NET, the framework) cost about 0.2 s of every new game.
        var engine = typeof(IGoalPlanner).Assembly;
        string engineName = engine.GetName().Name!;
        var plannerTypes = AppDomain.CurrentDomain.GetAssemblies()
                                    .Where(a => a == engine || a.GetReferencedAssemblies().Any(r => r.Name == engineName))
                                    .SelectMany(a =>
                                    {
                                        try { return a.GetTypes(); }
                                        catch (ReflectionTypeLoadException ex) { return ex.Types.Where(t => t != null).Select(t => t!); }
                                    })
                                    .Where(t => t is { IsClass: true, IsAbstract: false })
                                    .Where(t => typeof(IGoalPlanner).IsAssignableFrom(t))
                                    .Where(t => t.GetConstructor(Type.EmptyTypes) != null);

        foreach (var type in plannerTypes)
        {
            var planner = (IGoalPlanner)Activator.CreateInstance(type)!;

            if (planners.TryGetValue(planner.Type, out var existing))
            {
                throw new InvalidOperationException(
                    $"Duplicate IGoalPlanner for {planner.Type}: {existing.GetType().Name} and {type.Name}. " +
                    "One planner per GoalType (fleet+ship in the same class), or split GoalTypes.");
            }

            planners[planner.Type] = planner;
        }

        return planners;
    }
    

    /// <summary>
    /// The one place a goal is given to a unit: records it and wakes that unit's agent. Planners
    /// yield sub-goals and let this do the handing over, so the assignment rules live here rather
    /// than being re-implemented per planner.
    /// </summary>
    /// <param name="when">
    /// When the unit should start planning. Null means "now, synchronously" — only the player/AI
    /// command seam should do that, so a new order is acknowledged immediately. Goals handed down an
    /// echelon pass a time and pay <see cref="CommanderSkills.RelayDelay"/>.
    /// </param>
    internal static void AssignGoal(Entity unit, Goal goal, DateTime? when = null)
    {
        if (!unit.TryGetDataBlob<GoalsDB>(out var goals))
        {
            goals = new GoalsDB();
            unit.SetDataBlob(goals);
        }

        // A new player order replaces the ship's old one. Without this the old goal's
        // line kept its goal id after the goal was overwritten: nothing removed it once
        // it finished, and the new goal planned from where the ship was before that line.
        var previous = goals.ActiveGoal;
        if (when == null
            && previous != null
            && !ReferenceEquals(previous, goal)
            && unit.HasDataBlob<ShipInfoDB>()
            && previous.Status is not (GoalStatus.Completed or GoalStatus.Failed))
            Replace(unit, previous, unit.StarSysDateTime);

        // Ordered intent + current work. Interrupt later can change Active only.
        goals.GivenGoal = goal;
        goals.ActiveGoal = goal;
        if (goal.Status != GoalStatus.Planning
            && goal.Status is not (GoalStatus.Completed or GoalStatus.Failed))
            goal.Status = GoalStatus.Planning;

        if (when == null)
        {
            // A handed goal already has its From line. This is the player's order.
            if (goal.IssuerEntityId < 0)
                ShipLogBook.NoteOrdered(unit, goal, unit.StarSysDateTime);
            _loggedOrder.Add(goal.Id);
            try
            {
                RunAgentNow(unit);
            }
            finally
            {
                _loggedOrder.Remove(goal.Id);
            }
        }
        else
            ScheduleAgent(unit, when.Value);
    }

    static readonly HashSet<string> _loggedOrder = new();

    /// <summary>
    /// Cancel when convenient: a line that has started (a burn, a coast, a warp) finishes,
    /// the rest is dropped. What is left keeps the old goal id. The action queue removes it
    /// when it finishes and wakes the agent, which then plans the new goal.
    /// </summary>
    static void Replace(Entity ship, Goal previous, DateTime at)
    {
        if (_planners.TryGetValue(previous.Type, out var planner))
            planner.Cancel(ship, previous, at, CancelTiming.WhenConvenient);
        else
            GoalCancel.Apply(ship, previous, at, CancelTiming.WhenConvenient);
        Fail(previous, "replaced by a new order");
        ShipLogBook.NoteOutcome(ship, previous, at);
    }

    /// <summary>A blocking line of another goal (one this ship's new order replaced) has not finished.</summary>
    static bool FinishingReplacedOrder(Entity ship, Goal goal)
    {
        if (!ship.TryGetDataBlob<ActionQueueDB>(out var queue))
            return false;
        foreach (var action in queue.ActionList)
        {
            if (string.IsNullOrEmpty(action.ParentGoalId) || action.ParentGoalId == goal.Id)
                continue;
            if (action.IsBlocking && action.Status is not (ActionStatus.Succeeded or ActionStatus.Failed))
                return true;
        }
        return false;
    }

    /// <summary>
    /// One handed goal: the parent writes To, the child writes From, and the child
    /// remembers who issued it so the later report can name the parent.
    /// </summary>
    static void HandDown(Entity parent, Goal parentGoal, IReadOnlyList<(Entity Sub, Goal Goal)> subGoals, DateTime at)
    {
        if (subGoals == null || subGoals.Count == 0)
            return;

        foreach (var (subordinate, subGoal) in subGoals)
        {
            if (string.IsNullOrEmpty(subGoal.ParentGoalId))
                subGoal.ParentGoalId = parentGoal.Id;
            subGoal.IssuerEntityId = parent.Id;
            string phrase = ShipLogBook.Phrase(parent, subGoal);
            string childName = subordinate.GetName(parent.FactionOwnerID);
            string parentName = parent.GetName(parent.FactionOwnerID);
            ShipLogBook.Append(parent, at, ShipLogKind.To, "To " + childName + " — " + phrase + ".", subordinate.Id);
            ShipLogBook.Append(subordinate, at, ShipLogKind.From, "From " + parentName + " — " + phrase + ".", parent.Id);
            AssignGoal(subordinate, subGoal, at + CommanderSkills.RelayDelay(parent));
        }
    }

    /// <summary>
    /// Player cancel. The goal stays on <see cref="GoalsDB.GivenGoal"/> so an idle wake
    /// does not pick a replacement. Returns false for a colony or when there is nothing to cancel.
    /// </summary>
    internal static bool CancelGoal(Entity unit, CancelTiming timing, DateTime at)
    {
        if (unit.HasDataBlob<ColonyInfoDB>())
            return false;
        if (!unit.TryGetDataBlob<GoalsDB>(out var goals) || goals.GivenGoal == null)
            return false;

        var goal = goals.GivenGoal;
        if (goal.PlayerCancelled || goal.Status is GoalStatus.Completed or GoalStatus.Failed)
            return false;

        goal.PlayerCancelled = true;
        if (_planners.TryGetValue(goal.Type, out var planner))
            planner.Cancel(unit, goal, at, timing);
        else
            GoalCancel.Apply(unit, goal, at, timing);

        if (unit.TryGetDataBlob<FleetDB>(out var fleet))
        {
            // Ships in sub-fleets hold goals handed straight down by a fleet order, so walk every descendant.
            foreach (var child in FleetChildDuty.Descendants(unit))
            {
                if (!child.TryGetDataBlob<GoalsDB>(out var childGoals) || childGoals.ActiveGoal == null)
                    continue;
                if (childGoals.ActiveGoal.ParentGoalId != goal.Id || childGoals.ActiveGoal.PlayerCancelled)
                    continue;
                CancelGoal(child, timing, at);
            }
        }

        GoalCancel.Settle(unit, unit, goal, at);
        return true;
    }

    internal static void CancelAction(Entity unit, EntityAction action, DateTime at)
        => GoalCancel.CancelLine(unit, action, at);

    /// <summary>
    /// This agent's work items: the sub-goals its subordinates are currently holding on behalf of
    /// <paramref name="goal"/>. Counterpart to <see cref="ActionQueueDB.ActionsFor(Goal)"/>.
    ///
    /// A subordinate's GivenGoal is the same Goal instance we handed it, so its status changes are
    /// visible here with no further plumbing.
    /// </summary>
    static List<Goal> SubGoalsOf(Entity fleet, Goal goal)
    {
        var subGoals = new List<Goal>();
        if (!fleet.TryGetDataBlob<FleetDB>(out var fleetDB)) return subGoals;

        foreach (var child in fleetDB.Children)
        {
            if (child.TryGetDataBlob<GoalsDB>(out var childGoals)
                && childGoals.ActiveGoal != null
                && childGoals.ActiveGoal.ParentGoalId == goal.Id)
            {
                subGoals.Add(childGoals.ActiveGoal);
            }
        }

        return subGoals;
    }

    static string FailedActionReason(IEnumerable<EntityAction> actions)
    {
        foreach (var action in actions)
        {
            if (action.Status != ActionStatus.Failed)
                continue;
            if (!string.IsNullOrEmpty(action.FailureMessage))
                return action.FailureMessage;
            return "an action failed";
        }
        return "an action failed";
    }

    static void Fail(Goal goal, string message)
    {
        goal.Status = GoalStatus.Failed;
        goal.Message = message;
    }

    /// <summary>
    /// Passengers: once an order is under way (a route committed, a fleet share handed down), the places it books at
    /// the destination are taken, so the waiting queues are recounted without adding a daily batch.
    /// </summary>
    static void NotePassengerCommitment(Entity managedEntity, Goal goal)
    {
        if (goal.Type is not (GoalType.Passengers or GoalType.FleetPassengers) || managedEntity.Manager == null)
            return;
        MigrationBook.Refresh(managedEntity.Manager, accrueVoluntary: false, signUp: false);
    }

    /// <summary>
    /// Planners often Continue with an empty message (work still in flight). Don't wipe a
    /// previous Warp/Hohmann line the UI is showing on the status row.
    /// </summary>
    static void ApplyPlanMessage(Goal goal, PlanResult plan)
    {
        if (!string.IsNullOrEmpty(plan.Message))
            goal.Message = plan.Message;
        if (plan.Route != null)
        {
            goal.CargoId = plan.Route.CargoId;
            goal.SourceEntityId = plan.Route.SourceEntityId;
            goal.DestEntityId = plan.Route.DestEntityId;
        }
    }

    /// <summary>
    /// Enqueue via HandleOrder (same as the player command seam), then run the
    /// queue at the plan instant. HandleOrder itself processes at
    /// GameGlobalDateTime, which lags StarSysDateTime / the instance sub-step
    /// during ProcessSystem — so a circularise planned at warp drop-in would
    /// otherwise sit unexecuted until a later pulse, and the next Plan() would
    /// see a leftover hyperbola and warp again.
    /// </summary>
    static void SubmitActions(Entity managedEntity, Goal goal, IReadOnlyList<EntityAction> actions, DateTime atDateTime)
    {
        if (actions == null || actions.Count == 0)
            return;

        // The player's order line already names this decision. A later commit still logs.
        if (!_loggedOrder.Contains(goal.Id))
            ShipLogBook.NoteRoute(managedEntity, goal, actions, atDateTime);

        foreach (var action in actions)
        {
            action.ParentGoalId = goal.Id;
            managedEntity.Manager.Game.OrderHandler.HandleOrder(action);
        }

        managedEntity.Manager.Game.ProcessorManager
            .GetInstanceProcessor(nameof(ActionQueueProcessor))
            .ProcessEntity(managedEntity, atDateTime);
    }

    internal static void ScheduleAgent(Entity unit, DateTime when)
    {
        DateTime now = unit.Manager.ManagerSubpulses.NextSafeInterruptTime;
        // HandleOrder / ProcessSystem clocks lag the current sub-step. A
        // RecheckInterval added to a lagged instant can land in the past, or
        // equal the Split() instant and 0-span. Always schedule strictly later.
        if (when <= now)
            when = now + CommanderSkills.RecheckInterval(unit);
        // One pending wake. A poll that is already queued is replaced, including
        // leftovers from a game that piled a row per finished burn, dig, or sale.
        unit.Manager.ManagerSubpulses.RemoveAgentInterrupts(unit);
        unit.Manager.ManagerSubpulses.AddEntityInterupt(when, nameof(AgentProcessor), unit);
    }
    internal static void RunAgentNow(Entity unit)
        => RunAgentNow(unit, unit.StarSysDateTime);

    // Re-entry is on one call stack, so per thread. Not process-wide: two games in one process (ids count per game)
    // or two systems on two threads never see each other's entries.
    [ThreadStatic] static HashSet<int>? _agentReentry;

    // Units whose agent was woken while its own RunAgentNow was still on the stack. The outer call runs the
    // follow-up itself as soon as its pass ends, instead of parking it for RecheckInterval.
    [ThreadStatic] static HashSet<int>? _agentFollowUp;

    /// <summary>Most agent passes one outer <see cref="RunAgentNow(Entity, DateTime)"/> runs back to back.</summary>
    internal const int MaxImmediatePasses = 8;

    internal static void RunAgentNow(Entity unit, DateTime atDateTime)
    {
        DateTime now = unit.Manager.ManagerSubpulses.NextSafeInterruptTime;
        if (atDateTime < now)
            atDateTime = now;

        // HandleOrder → ActionQueueProcessor can wake the agent while SubmitActions
        // is still inside Planning (instant Circularise on an already-circular ship).
        // Re-enter Planning would enqueue another full plan and overflow the stack.
        // The wake is not dropped, though: an instant action (boarding passengers, a market trade) finishes inside
        // SubmitActions, and the next step (fly to the destination) used to wait a whole RecheckInterval.
        _agentReentry ??= new HashSet<int>();
        if (!_agentReentry.Add(unit.Id))
        {
            _agentFollowUp ??= new HashSet<int>();
            _agentFollowUp.Add(unit.Id);
            return;
        }

        try
        {
            var game = unit.Manager.Game;
            int passes = 0;
            while (true)
            {
                _agentFollowUp?.Remove(unit.Id);
                ProcessEntityStatic(unit, atDateTime);
                passes++;
                _ = game.Messages.Publish(
                    Message.Create(
                        MessageTypes.OrdersChanged,
                        unit.Id,
                        unit.Manager.ManagerID,
                        unit.FactionOwnerID));

                if (_agentFollowUp == null || !_agentFollowUp.Contains(unit.Id))
                    break;

                // Something woke us again during that pass. Run it now while it is safe to; otherwise keep the old
                // behaviour and look again after RecheckInterval.
                if (passes >= MaxImmediatePasses || !CanRunFollowUp(unit))
                {
                    _agentFollowUp.Remove(unit.Id);
                    if (unit.IsValid && unit.Manager != null)
                        ScheduleAgent(unit, unit.StarSysDateTime + CommanderSkills.RecheckInterval(unit));
                    break;
                }
            }
        }
        finally
        {
            _agentFollowUp?.Remove(unit.Id);
            _agentReentry.Remove(unit.Id);
        }
    }

    /// <summary>A follow-up pass is worth running only for a live unit that still holds a goal that is not over.</summary>
    static bool CanRunFollowUp(Entity unit)
    {
        if (!unit.IsValid || unit.Manager == null)
            return false;
        Entity managed = unit;
        if (unit.TryGetDataBlob<CommanderDB>(out var commanderDB) && commanderDB.AssignedTo != -1
            && !unit.Manager.TryGetGlobalEntityById(commanderDB.AssignedTo, out managed))
            return false;
        if (!managed.IsValid || !managed.TryGetDataBlob<GoalsDB>(out var goals))
            return false;
        var goal = goals.ActiveGoal;
        if (goal == null)
            return goals.GivenGoal == null; // idle: may pick an autonomous task
        return goal.Status is not (GoalStatus.Completed or GoalStatus.Failed) || goals.GivenGoal == null;
    }

    // ===================================================================
    // Weighting helpers (kept from the utility-AI sketch; not yet used by the
    // concrete MoveTo path — they drive autonomous goal *selection*, which is
    // the next layer to wire in).
    // ===================================================================

    public static void PruneImpossibleGoals(GoalsDB goalsDB, Entity entity)
    {
        // Populate CapabilityModifiers with -1 where impossible
        goalsDB.CapabilityModifiers.Clear();

        foreach (var type in GoalsDB.BaseWeights.Keys)
        {
            bool canDo = type switch
            {
                GoalType.StayAlive or GoalType.DontRunOutOfFuel => true,
                GoalType.ExploreJP => entity.HasOrChildHasAbility<SensorAbilityDB>(),
                GoalType.SurveySystem or GoalType.ServeyBodies => entity.HasOrChildHasAbility<GeoSurveyAbilityDB>(),
                GoalType.ScanAnomalies => entity.HasOrChildHasAbility<JPSurveyAbilityDB>(),
                GoalType.Mine => entity.HasOrChildHasAbility<MiningDB>(),
                GoalType.MineAsteroids => entity.HasOrChildHasAbility<AsteroidMineAbilityDB>(),
                GoalType.ListeningPost => entity.HasOrChildHasAbility<SensorAbilityDB>(),
                GoalType.Scout => entity.HasOrChildHasAbility<SensorAbilityDB>(),
                // A hold of Passenger Quarters only carries no goods: that ship is a liner, on the Passengers goal.
                GoalType.Trade or GoalType.Freighter => entity.HasDataBlob<ShipInfoDB>()
                    && PassengerPlan.CarriesFreight(entity)
                    && (entity.HasDataBlob<WarpAbilityDB>() || entity.HasDataBlob<NewtonThrustAbilityDB>()),
                GoalType.Passengers => entity.HasDataBlob<ShipInfoDB>()
                    && PassengerPlan.HasBerths(entity)
                    && (entity.HasDataBlob<WarpAbilityDB>() || entity.HasDataBlob<NewtonThrustAbilityDB>()),
                GoalType.MakeProfit or GoalType.HelpOwn => true,
                GoalType.ManageWarehouse => entity.HasDataBlob<ColonyInfoDB>(),
                GoalType.RunMarket => entity.HasDataBlob<ColonyInfoDB>()
                    && entity.HasDataBlob<LogiBaseDB>()
                    && entity.TryGetDataBlob<ColonyMarketPolicyDB>(out var policy)
                    && policy.Rows.Count > 0,
                GoalType.Colonise => false,
                _ => false
            };

            if (!canDo)
                goalsDB.CapabilityModifiers[type] = -1f;
        }
    }

    public static void RecalculateEffectiveGoals(GoalsDB goalsDB, AgentDB? agentDB)
    {
        goalsDB.EffectiveGoals.Clear();

        foreach (var kvp in GoalsDB.BaseWeights)
        {
            GoalType type = kvp.Key;
            float baseWeight = kvp.Value;

            float multiplier = 1.0f;

            // Capability layer (pruning)
            multiplier *= GetModifier(goalsDB.CapabilityModifiers, type);

            // Personality layer
            if (agentDB != null)
                multiplier *= GetPersonalityMultiplier(agentDB, type);

            // Orders from superior
            multiplier *= GetModifier(goalsDB.OrdersModifiers, type);

            float finalWeight = baseWeight * multiplier;

            goalsDB.EffectiveGoals[type] = new Goal(type)
            {
                Weight = finalWeight
            };
        }
    }

    private static float GetModifier(Dictionary<GoalType, float> modifiers, GoalType type)
    {
        return modifiers.TryGetValue(type, out var value) ? value : 1.0f;
    }

    private static float GetPersonalityMultiplier(AgentDB agent, GoalType type)
    {
        return type switch
        {
            GoalType.StayAlive or GoalType.DontRunOutOfFuel => 1.0f * agent.Caution,
            GoalType.ExploreJP or GoalType.SurveySystem or GoalType.ScanAnomalies => 1.0f * agent.Curiosity,
            GoalType.MakeProfit or GoalType.Trade or GoalType.Freighter or GoalType.Passengers => 1.0f * agent.Greed,
            GoalType.Attack or GoalType.Patrol or GoalType.Scout => 1.0f * agent.Aggression,
            _ => 1.0f
        };
    }

    // Example commander assignment
    public static void AssignGoalFromSuperior(GoalsDB superiorGoals, GoalsDB subordinateGoals, GoalType goalType, float strength = 2.0f)
    {
        subordinateGoals.OrdersModifiers[goalType] = strength;
        // Optionally propagate alignment to related goals...
    }
    
    
}
