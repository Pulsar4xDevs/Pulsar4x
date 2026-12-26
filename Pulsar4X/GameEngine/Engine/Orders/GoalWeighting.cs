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
    /// Full Orient pass into <see cref="GoalsDB.EffectiveGoals"/>. Everything the weights depend on is read first
    /// (<see cref="WeightInputs"/>), and they are kept while none of it has changed.
    /// </summary>
    public static void Recalculate(GoalsDB goalsDB, Entity unit, AgentDB? agentDB)
    {
        var inputs = WeightInputs.Read(goalsDB, unit, agentDB);
        if (goalsDB.WeighedFrom == inputs)
            return;
        goalsDB.WeighedFrom = inputs;

        AgentProcessor.ApplyCapabilities(goalsDB, inputs.Capabilities);
        // Refuel is always "possible" if we have a fuel system and storage; mark capability.
        if (!inputs.HasFuelSystem)
            goalsDB.CapabilityModifiers[GoalType.RefuelAt] = -1f;

        goalsDB.EffectiveGoals.Clear();
        foreach (var (type, weight) in GoalsDB.BaseWeights)
            WriteEffective(goalsDB, inputs, type, weight, agentDB);
        WriteEffective(goalsDB, inputs, GoalType.RefuelAt, RefuelBase, agentDB);
    }

    static void WriteEffective(GoalsDB goalsDB, WeightInputs inputs, GoalType type, float baseWeight, AgentDB? agentDB)
    {
        if (goalsDB.CapabilityModifiers.TryGetValue(type, out var cap) && cap < 0)
        {
            goalsDB.EffectiveGoals[type] = new Goal(type) { Weight = -1f };
            return;
        }

        float weight = baseWeight * RoleMultiplier(inputs, type);
        if (agentDB != null)
            weight *= PersonalityMultiplier(agentDB, type);
        if (goalsDB.OrdersModifiers.TryGetValue(type, out var orders))
            weight *= orders;

        var choice = new GoalChoice { Base = weight, Urgency = Urgency(inputs, type) };
        goalsDB.EffectiveGoals[type] = new Goal(type) { Weight = (float)choice.Score, Choice = choice };
    }

    /// <summary>MakeProfit and HelpOwn are drives: they push Trade, Freighter and Passengers.</summary>
    static float RoleMultiplier(WeightInputs inputs, GoalType type) => type switch
    {
        GoalType.Trade => GoalsDB.BaseWeights[GoalType.MakeProfit],
        GoalType.Freighter => GoalsDB.BaseWeights[GoalType.HelpOwn],
        // Fares are profit too. A liner (berths and no other hold) can do nothing else, so it takes the full push; a cargo ship
        // with a few berths keeps hauling and trading first.
        GoalType.Passengers => GoalsDB.BaseWeights[GoalType.MakeProfit] * (inputs.CarriesFreight ? 0.5f : 1f),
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
    static double Urgency(WeightInputs inputs, GoalType type)
        => type == GoalType.RefuelAt ? inputs.RefuelUrgency : 1;

    /// <summary>
    /// Autonomous Decide: highest-weight *task* with weight &gt; 0, or null if nothing worth doing.
    /// A copy, whose <see cref="Goal.Choice"/> names the runner-up.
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

        if (best == null)
            return null;

        var pick = new Goal(best.Type) { Weight = best.Weight, Choice = best.Choice?.Copy() };
        if (pick.Choice != null && second != null)
        {
            pick.Choice.RunnerUp = second.Name;
            pick.Choice.RunnerUpScore = second.Weight;
        }
        return pick;
    }
}

/// <summary>
/// Everything a unit's weights are worked out from. Comparing it finds a refit, a lost or damaged component, a new
/// fleet member, a burned tank or a changed order by itself, so no code that changes those has to say so. Reading it
/// allocates next to nothing; building the weights makes a goal and a choice for each type.
/// </summary>
internal readonly record struct WeightInputs(
    ulong Capabilities, bool CarriesFreight, bool HasFuelSystem, float RefuelUrgency,
    (float Caution, float Curiosity, float Greed, float Aggression)? Personality, int Orders)
{
    public static WeightInputs Read(GoalsDB goalsDB, Entity unit, AgentDB? agent)
    {
        bool fuelled = FuelSituation.TryGetFuelMass(unit, out var fuel, out double stored, out double capacity);
        var orders = new HashCode();
        foreach (var (type, strength) in goalsDB.OrdersModifiers)
        {
            orders.Add(type);
            orders.Add(strength);
        }
        return new WeightInputs(
            AgentProcessor.CapabilitiesOf(unit),
            PassengerPlan.CarriesFreight(unit),
            fuelled,
            FuelSituation.RefuelContextMultiplier(fuelled ? new FuelSnapshot(fuel, stored, capacity, null, null) : default),
            agent == null ? null : (agent.Caution, agent.Curiosity, agent.Greed, agent.Aggression),
            orders.ToHashCode());
    }
}
