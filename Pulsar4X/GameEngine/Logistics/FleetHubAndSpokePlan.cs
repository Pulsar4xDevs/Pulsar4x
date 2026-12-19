using System;
using GameEngine.Engine.Orders;
using Pulsar4X.Engine;

namespace Pulsar4X.Logistics;

/// <summary>
/// Hub-and-spoke logistics (docs/plans/bridge-levels-review.md, section 3.9): a fleet run by a Flag Bridge freights between its hub
/// colony (<see cref="Goal.SourceEntityId"/>) and every own colony in its trade reach, the hub at one end of every run. It is the
/// fleet freighter parcel with the pairs limited to the hub's.
/// </summary>
public class FleetHubAndSpokePlan : IGoalPlanner
{
    public GoalType Type => GoalType.FleetHubAndSpoke;

    public PlanResult Plan(Entity managedEntity, Goal goal, DateTime atDateTime)
    {
        if (!CommandGate.HasWorkingFlag(managedEntity))
            return PlanResult.Fail(CommandGate.Check(managedEntity, OrderKind.FleetGoal).Text);
        return FleetParcel.Plan(managedEntity, goal, freight: true);
    }
}
