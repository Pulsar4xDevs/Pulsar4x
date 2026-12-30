using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Names;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// Armies that march to another one of their faction and become part of it (<see cref="ArmyDB.ReinforcesId"/>), and new groups for an army that stands at a colony. The army that is
/// joined keeps its name, posture, orders and home; the other one is gone. Where the army it joins is, is looked at whenever something happens to it and once a day.
/// </summary>
public static class Reinforcements
{
    static string NameOf(Entity entity) => entity.Need<NameDB>().DefaultName;
    static RoutePoint PlaceOf(Entity entity, DateTime at) => entity.Need<ArmyDB>().PlaceAt(at, GroundArmies.RulesOf(entity.Manager.Game), GroundArmies.RadiusM(GroundArmies.BodyOf(entity)));

    static bool Near(Entity army, RoutePoint a, RoutePoint b)
        => LandRoutes.DistanceKm(a, b, GroundArmies.RadiusM(GroundArmies.BodyOf(army))) <= GroundArmies.RulesOf(army.Manager.Game).ContactKm;

    /// <summary>The army that this one is to join; null when it is to join none, or that one is gone.</summary>
    internal static Entity? GoalOf(Entity entity)
        => entity.TryGetDataBlob<ArmyDB>(out var army) && army.ReinforcesId >= 0 && entity.Manager.TryGetEntityById(army.ReinforcesId, out var target)
            && target.IsValid && target.HasDataBlob<ArmyDB>() && target.FactionOwnerID == entity.FactionOwnerID ? target : null;

    // ----- why not -----

    static string? Busy(Entity entity)
    {
        var army = entity.Need<ArmyDB>();
        return army.BattleId >= 0 ? $"{NameOf(entity)} is in a battle."
            : army.AssaultId >= 0 ? $"{NameOf(entity)} is fighting inside a colony."
            : army.ReadyAt != null ? $"{NameOf(entity)} is still mustering."
            : army.Crossing != null || army.ServesId >= 0 ? $"{NameOf(entity)} is busy with a crossing of the sea."
            : null;
    }

    /// <summary>Why an army cannot take these groups now, wherever they are; null when it can.</summary>
    static string? WhyNotTake(Entity target, IReadOnlyCollection<GroupState> groups)
    {
        if (Busy(target) is { } busy)
            return busy;
        var army = target.Need<ArmyDB>();
        if (army.ReinforcesId >= 0)
            return $"{NameOf(target)} is itself on its way to join another army.";
        var game = target.Manager.Game;
        if (SeaTransports.IsFlotilla(army.Groups, game.StartingGameData) != SeaTransports.IsFlotilla(groups, game.StartingGameData))
            return "A flotilla and an army on land do not join each other.";
        int most = game.GroundCombat.Rules.Clash!.MostGroupsPerSide, all = army.Groups.Count + groups.Count;
        return all > most ? $"An army has at most {most} groups, and {NameOf(target)} would have {all}." : null;
    }

    /// <summary>Why an army cannot join another one, or null when it can. Whether a way leads there, only the order says.</summary>
    public static string? Refusal(Entity entity, Entity target)
    {
        if (!entity.HasDataBlob<ArmyDB>() || !target.HasDataBlob<ArmyDB>() || entity == target || target.FactionOwnerID != entity.FactionOwnerID
            || target.Manager != entity.Manager || GroundArmies.BodyOf(target) != GroundArmies.BodyOf(entity))
            return "An army reinforces another army of its own faction on the same body.";
        return Busy(entity) ?? WhyNotTake(target, entity.Need<ArmyDB>().Groups);
    }

    /// <summary>The colony of its faction where an army stands and can be given new groups, or null.</summary>
    internal static Entity? TakesGroupsAt(Entity entity, DateTime at)
        => entity.Need<ArmyDB>() is { Marching: false, ReinforcesId: < 0 } && Busy(entity) == null ? GroundFuel.ColonyAt(entity, at) : null;

    /// <summary>Why a colony cannot raise new groups for an army, but for what they cost; null when it can.</summary>
    internal static string? Refusal(Entity colony, Entity target, IReadOnlyDictionary<string, int> groups)
    {
        if (!target.HasDataBlob<ArmyDB>() || target.FactionOwnerID != colony.FactionOwnerID || target.Manager != colony.Manager)
            return "New groups are added to an army of one's own.";
        return WhyNotTake(target, GroundArmies.Fresh(colony.Manager.Game, groups))
            ?? (TakesGroupsAt(target, colony.Manager.ManagerSubpulses.NextSafeInterruptTime) == colony ? null : $"{NameOf(target)} does not stand at {NameOf(colony)}.");
    }

    // ----- orders -----

    /// <summary>Sends an army over land to another one, which it joins when it is within reach of it; at once when it is already. Why that cannot be, or null.</summary>
    public static string? Order(Entity entity, Entity target)
    {
        if (Refusal(entity, target) is { } refusal)
            return refusal;
        var at = entity.Manager.ManagerSubpulses.NextSafeInterruptTime;
        var goal = PlaceOf(target, at);
        if (Near(entity, PlaceOf(entity, at), goal))
        {
            Join(entity, target, at);
            return null;
        }
        var army = entity.Need<ArmyDB>();
        int before = army.ReinforcesId;
        // First, as the march is planned with it.
        army.ReinforcesId = target.Id;
        if (GroundArmies.March(entity, goal, at))
            return null;
        army.ReinforcesId = before;
        var game = entity.Manager.Game;
        return GroundArmies.NoWay(GroundTransports.GoesOver(army.Groups, game.StartingGameData, GroundArmies.RulesOf(game)))
            ?? $"No way over land leads to {NameOf(target)}. Send the army across the sea first.";
    }

    /// <summary>
    /// New groups from a colony for an army that stands there (<see cref="Refusal(Entity, Entity, IReadOnlyDictionary{string, int})"/> was null). They muster as an army of their own, and join
    /// the other one when they are ready, wherever it is then. Returns that army of theirs, or the one they have joined already.
    /// </summary>
    internal static Entity Raise(Entity colony, Entity target, IReadOnlyDictionary<string, int> groups, TimeSpan muster, IReadOnlyDictionary<string, int>? formations = null)
    {
        var fresh = GroundArmies.Raise(colony, $"Reinforcements for {NameOf(target)}", groups, ArmyPosture.Defend, muster, formations);
        if (fresh.Need<ArmyDB>().ReadyAt != null)
            fresh.Need<ArmyDB>().ReinforcesId = target.Id;
        else
            Order(fresh, target);
        return fresh.IsValid ? fresh : target;
    }

    /// <summary>It is to join nobody any more, and stands where it is.</summary>
    /// <param name="why">For the log; null when the player knows.</param>
    internal static void Stop(Entity entity, DateTime at, string? why = null)
    {
        var army = entity.Need<ArmyDB>();
        army.ReinforcesId = -1;
        GroundFuel.Settle(army, at, GroundArmies.BodyOf(entity));
        army.StandAt(PlaceOf(entity, at), at);
        if (why != null)
            Tell(entity, at, $"{NameOf(entity)} stops where it is and stays an army of its own. {why}");
    }

    // ----- what happens -----

    /// <summary>Plans what comes next for an army. One that is to join another goes after it when that has moved, and stops when it is gone.</summary>
    internal static void GoesOn(Entity entity, DateTime at)
    {
        var army = entity.Need<ArmyDB>();
        if (army.ReinforcesId >= 0)
        {
            if (GoalOf(entity) is not { } target)
                Stop(entity, at, "The army that it was to join is gone.");
            else if (PlaceOf(target, at) is var goal && !Near(entity, PlaceOf(entity, at), goal) && !Near(entity, army.Route[^1], goal))
            {
                if (GroundArmies.March(entity, goal, at))
                    return;
                Stop(entity, at, $"No way leads to {NameOf(target)} any more.");
            }
        }
        GroundArmies.Plan(entity, at);
    }

    /// <summary>When an army comes within reach of the one that it is to join, as both go now; null when it does not before the end of its route.</summary>
    internal static DateTime? ReachesAt(Entity entity, DateTime at)
    {
        if (GoalOf(entity) is not { } target)
            return null;
        var rules = GroundArmies.RulesOf(entity.Manager.Game);
        ArmyDB army = entity.Need<ArmyDB>(), its = target.Need<ArmyDB>();
        return GroundArmies.Meets(entity, army, t => PlaceOf(target, t), its.Fastest(rules), at, army.ArrivesAt(rules, GroundArmies.RadiusM(GroundArmies.BodyOf(entity))));
    }

    /// <summary>An army that is within reach of the one it is to join becomes part of it, or stops there when that cannot be now. False when it is not there yet.</summary>
    internal static bool Arrives(Entity entity, DateTime at)
    {
        if (GoalOf(entity) is not { } target || !Near(entity, PlaceOf(entity, at), PlaceOf(target, at)))
            return false;
        if (Refusal(entity, target) is { } refusal)
        {
            Stop(entity, at, refusal);
            GroundArmies.Plan(entity, at);
        }
        else
            Join(entity, target, at);
        return true;
    }

    /// <summary>All groups go over as they are: who is hurt, and the ammunition, fuel and supplies that each has. They get new numbers, as both armies count from 1.</summary>
    static void Join(Entity entity, Entity target, DateTime at)
    {
        ArmyDB army = entity.Need<ArmyDB>(), its = target.Need<ArmyDB>();
        var body = GroundArmies.BodyOf(target);
        // Each pays for its own way first.
        GroundFuel.Settle(army, at, body);
        GroundFuel.Settle(its, at, body);
        its.Groups = SupportTrucks.Together(its.Groups, army.Groups);
        if (its.HomeColonyId < 0)
            its.HomeColonyId = army.HomeColonyId;
        Tell(target, at, $"{NameOf(entity)} has joined {NameOf(target)}, which has {its.Groups.Count} groups now.");
        army.NextEvent = null;
        entity.Destroy();
        // On the march it goes on at the pace that it can keep with them.
        if (its.Marching && its.RouteLeft(at, GroundArmies.RulesOf(body.Manager.Game), GroundArmies.RadiusM(body)) is { Count: > 1 } left)
            GroundArmies.SetOut(its, left, at, body);
        GroundArmies.Plan(target, at);
    }

    static void Tell(Entity army, DateTime at, string what)
        => army.Manager.Game.Events.Publish(Event.Create(EventType.ArmyReinforcement, at, what, army.FactionOwnerID, army.Manager.ManagerID, army.Id, new List<int> { army.FactionOwnerID }));
}
