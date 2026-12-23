using System;
using Pulsar4X.Engine;
using Pulsar4X.Logistics;
using Pulsar4X.Storage;

namespace GameEngine.Engine.Orders;

/// <summary>
/// Orient step: score each task type for a unit as base × urgency (docs/design/goals-memory-and-convenience.md).
/// Base is the role, the orders from above and the personality, each trait once. Urgency is need only.
/// Drives (e.g. DontRunOutOfFuel, MakeProfit) do not become GivenGoals; they push task weights.
/// </summary>
public static class GoalWeighting
{
    /// <summary>RefuelAt is a task that is not in <see cref="GoalsDB.BaseWeights"/>.</summary>
    const float RefuelBase = 0.2f;

    /// <summary>
    /// Full Orient pass into <see cref="GoalsDB.EffectiveGoals"/>.
    /// </summary>
    public static void Recalculate(GoalsDB goalsDB, Entity unit, AgentDB? agentDB)
    {
        AgentProcessor.PruneImpossibleGoals(goalsDB, unit);

        // Refuel is always "possible" if we have a fuel system and storage; mark capability.
        if (FuelSituation.TryGetFuelMass(unit, out _, out _, out _))
            goalsDB.CapabilityModifiers.Remove(GoalType.RefuelAt);
        else
            goalsDB.CapabilityModifiers[GoalType.RefuelAt] = -1f;

        goalsDB.EffectiveGoals.Clear();
        foreach (var (type, weight) in GoalsDB.BaseWeights)
            WriteEffective(goalsDB, unit, type, weight, agentDB);
        WriteEffective(goalsDB, unit, GoalType.RefuelAt, RefuelBase, agentDB);
    }

    static void WriteEffective(GoalsDB goalsDB, Entity unit, GoalType type, float baseWeight, AgentDB? agentDB)
    {
        if (goalsDB.CapabilityModifiers.TryGetValue(type, out var cap) && cap < 0)
        {
            goalsDB.EffectiveGoals[type] = new Goal(type) { Weight = -1f };
            return;
        }

        float weight = baseWeight * RoleMultiplier(unit, type);
        if (agentDB != null)
            weight *= PersonalityMultiplier(agentDB, type);
        if (goalsDB.OrdersModifiers.TryGetValue(type, out var orders))
            weight *= orders;

        var choice = new GoalChoice { Base = weight, Urgency = Urgency(unit, type) };
        goalsDB.EffectiveGoals[type] = new Goal(type) { Weight = (float)choice.Score, Choice = choice };
    }

    /// <summary>MakeProfit and HelpOwn are drives: they push Trade, Freighter and Passengers.</summary>
    static float RoleMultiplier(Entity unit, GoalType type) => type switch
    {
        GoalType.Trade => GoalsDB.BaseWeights[GoalType.MakeProfit],
        GoalType.Freighter => GoalsDB.BaseWeights[GoalType.HelpOwn],
        // Fares are profit too. A liner (berths and no other hold) can do nothing else, so it takes the full push; a cargo ship
        // with a few berths keeps hauling and trading first.
        GoalType.Passengers => GoalsDB.BaseWeights[GoalType.MakeProfit] * (PassengerPlan.CarriesFreight(unit) ? 0.5f : 1f),
        _ => 1f,
    };

    /// <summary>Greed is for the captain's own profit, so it does not touch Freighter, which serves the faction.</summary>
    static float PersonalityMultiplier(AgentDB agent, GoalType type) => type switch
    {
        GoalType.StayAlive or GoalType.DontRunOutOfFuel or GoalType.RefuelAt
            => Math.Max(0.25f, agent.Caution),
        GoalType.ExploreJP or GoalType.SurveySystem or GoalType.ServeyBodies or GoalType.ScanAnomalies
            => agent.Curiosity,
        GoalType.MakeProfit or GoalType.Trade or GoalType.Passengers
            => agent.Greed,
        GoalType.Attack or GoalType.Patrol or GoalType.Scout
            => agent.Aggression,
        _ => 1f,
    };

    /// <summary>How badly the unit needs this job now. Drive DontRunOutOfFuel is the need to RefuelAt, not a separate plan.</summary>
    static double Urgency(Entity unit, GoalType type)
        => type == GoalType.RefuelAt ? FuelSituation.RefuelContextMultiplier(FuelSituation.Observe(unit)) : 1;

    /// <summary>
    /// Autonomous Decide: highest-weight *task* with weight &gt; 0, or null if nothing worth doing.
    /// Its <see cref="Goal.Choice"/> names the runner-up.
    /// Does not override an existing non-terminal GivenGoal — caller policy decides interrupts.
    /// </summary>
    public static Goal? PickAutonomousTask(GoalsDB goalsDB)
    {
        Goal? best = null;
        Goal? second = null;
        foreach (var g in goalsDB.EffectiveGoals.Values)
        {
            if (!GoalRoles.IsTask(g.Type) || g.Weight <= 0)
                continue;
            if (best == null || g.Weight > best.Weight)
            {
                second = best;
                best = g;
            }
            else if (second == null || g.Weight > second.Weight)
                second = g;
        }

        if (best?.Choice != null && second != null)
        {
            best.Choice.RunnerUp = second.Name;
            best.Choice.RunnerUpScore = second.Weight;
        }
        return best;
    }

    /// <summary>
    /// True when RefuelAt context urgency should interrupt a non-refuel GivenGoal.
    /// Threshold is soft; Caution lowers the bar (multiplied into the base already).
    /// </summary>
    public static bool ShouldInterruptForRefuel(GoalsDB goalsDB, Goal? current)
    {
        if (current == null)
            return false;
        if (current.Type == GoalType.RefuelAt)
            return false;
        if (!goalsDB.EffectiveGoals.TryGetValue(GoalType.RefuelAt, out var refuel))
            return false;
        // Interrupt when refuel outranks the current task's effective weight and is clearly urgent.
        float currentW = goalsDB.EffectiveGoals.TryGetValue(current.Type, out var cg) ? cg.Weight : 0.5f;
        return refuel.Weight >= 2.0f && refuel.Weight > currentW;
    }
}
