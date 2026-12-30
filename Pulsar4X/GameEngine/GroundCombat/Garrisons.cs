using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;
using Pulsar4X.Names;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// Armies at a colony of their own faction. With orders to defend they are inside: they meet nobody in the open, and fight when the colony is assaulted (<see cref="ColonyAssaults"/>). With orders
/// to attack they sally: they go out to meet a hostile army that comes near, and back when none is left. This goes for armies of players and of computer factions.
/// </summary>
internal static class Garrisons
{
    static RoutePoint PlaceOf(Entity entity, DateTime at) => entity.Need<ArmyDB>().PlaceAt(at, GroundArmies.RulesOf(entity.Manager.Game), GroundArmies.RadiusM(GroundArmies.BodyOf(entity)));

    static double KmTo(Entity entity, Entity colony, DateTime at)
        => GroundArmies.SiteOf(colony) is { } site ? LandRoutes.DistanceKm(PlaceOf(entity, at), site, GroundArmies.RadiusM(GroundArmies.BodyOf(entity))) : double.PositiveInfinity;

    /// <summary>
    /// Whether an army counts as the garrison of a colony, for control over it and for the player: it is its owner's, and stands there or fights a battle there. A battle is fought
    /// between the two armies, so its place can be further off than one that stands at the colony may be.
    /// </summary>
    internal static bool Holds(Entity entity, Entity colony, DateTime at)
    {
        var army = entity.Need<ArmyDB>();
        if (entity.FactionOwnerID != colony.FactionOwnerID || army.Aboard || GroundArmies.BodyOf(entity) != colony.Need<ColonyInfoDB>().PlanetEntity)
            return false;
        var rules = GroundArmies.RulesOf(entity.Manager.Game);
        return army.BattleId >= 0 ? KmTo(entity, colony, at) <= rules.Types.NearColonyKm
            : army is { AssaultId: < 0, ReadyAt: null, Marching: false, Groups.Count: > 0 } && KmTo(entity, colony, at) <= rules.ContactKm;
    }

    /// <summary>The colony that an army is the garrison of, or null for one in the field.</summary>
    internal static Entity? ColonyOf(Entity entity, DateTime at)
        => GroundArmies.BodyOf(entity).ColoniesOnBody().Where(c => c.IsValid && Holds(entity, c, at)).OrderBy(c => KmTo(entity, c, at)).ThenBy(c => c.Id).FirstOrDefault();

    static bool IsFlotilla(Entity entity) => SeaTransports.IsFlotilla(entity.Need<ArmyDB>().Groups, entity.Manager.Game.StartingGameData);

    /// <summary>
    /// Whether a free army keeps out of a battle with another one, or of one that is being fought when that is null, because it is inside its colony. Vehicles alone cannot fight inside: they hold
    /// the ground before the colony against whoever has orders to attack. Vessels do not go inside.
    /// </summary>
    internal static bool StaysInside(Entity entity, ArmyDB? enemy, DateTime at)
    {
        var army = entity.Need<ArmyDB>();
        return army.Posture != ArmyPosture.Attack && army.BattleId < 0 && ColonyOf(entity, at) != null && !IsFlotilla(entity)
            && (enemy != null && enemy.Posture != ArmyPosture.Attack || ColonyAssaults.LivingPeople(army.Groups, entity.Manager.Game.GroundCombat.Runner) > 0);
    }

    // ----- sallies -----

    /// <summary>The colony that an army sallies from when an enemy comes, or null when it has other orders.</summary>
    static Entity? SalliesFrom(Entity entity, DateTime at)
        => entity.Need<ArmyDB>() is { Posture: ArmyPosture.Attack, BattleId: < 0, ReinforcesId: < 0, ServesId: < 0, Crossing: null } && !IsFlotilla(entity) ? ColonyOf(entity, at) : null;

    static bool CanGetTo(Entity entity, RoutePoint to, DateTime at)
    {
        var game = entity.Manager.Game;
        return LandRoutes.Find(BodySurfaces.SurfaceFor(GroundArmies.BodyOf(entity)), PlaceOf(entity, at), to, game.GroundCombat.Rules,
            GroundTransports.GoesOver(entity.Need<ArmyDB>().Groups, game.StartingGameData, GroundArmies.RulesOf(game))) != null;
    }

    /// <summary>When a hostile army is near a colony that an army sallies from, and where it is then. Null when it does not come, when it is inside a colony itself, and when no way leads to it.</summary>
    static (DateTime At, RoutePoint Place)? Comes(Entity entity, Entity colony, Entity enemy, DateTime at)
    {
        var game = entity.Manager.Game;
        if (!GroundArmies.Hostile(game, entity.FactionOwnerID, enemy.FactionOwnerID) && !GroundArmies.Hostile(game, enemy.FactionOwnerID, entity.FactionOwnerID))
            return null;
        var rules = GroundArmies.RulesOf(game);
        ArmyDB army = entity.Need<ArmyDB>(), theirs = enemy.Need<ArmyDB>();
        var site = GroundArmies.SiteOf(colony)!.Value;
        // Neither meets anybody before this.
        var from = new[] { at, army.NoContactBefore, theirs.NoContactBefore }.Max();
        var arrives = theirs.ArrivesAt(rules, GroundArmies.RadiusM(GroundArmies.BodyOf(enemy)));
        if (GroundArmies.Meets(enemy, theirs, _ => site, 0, from, arrives, rules.SallyKm) is not { } then || StaysInside(enemy, army, then))
            return null;
        var place = PlaceOf(enemy, then);
        return CanGetTo(entity, place, at) ? (then, place) : null;
    }

    /// <summary>What an army goes out for from a colony: a hostile army near it, or a battle there that its side fights in.</summary>
    static IEnumerable<(DateTime At, RoutePoint Place)> Targets(Entity entity, Entity colony, DateTime at)
    {
        var game = entity.Manager.Game;
        var body = GroundArmies.BodyOf(entity);
        var free = entity.Need<ArmyDB>().NoContactBefore;
        foreach (var (_, battle) in GroundArmies.Battles(body))
            if (GroundArmies.SideOf(game, battle, entity.FactionOwnerID) != null
                && LandRoutes.DistanceKm(battle.Site, GroundArmies.SiteOf(colony)!.Value, GroundArmies.RadiusM(body)) <= GroundArmies.RulesOf(game).SallyKm && CanGetTo(entity, battle.Site, at))
                yield return (free > at ? free : at, battle.Site);
        foreach (var (enemy, _) in GroundArmies.FreeArmies(body))
            if (enemy != entity && Comes(entity, colony, enemy, at) is { } comes)
                yield return comes;
    }

    /// <summary>The sallies that an army has a part in as all of them go now: its own, and those of others against it.</summary>
    internal static IEnumerable<(DateTime At, Entity Who, Entity Colony, RoutePoint Place)> Sallies(Entity entity, DateTime at)
    {
        if (SalliesFrom(entity, at) is { } own)
            foreach (var (then, place) in Targets(entity, own, at))
                yield return (then, entity, own, place);
        foreach (var (other, _) in GroundArmies.FreeArmies(GroundArmies.BodyOf(entity)))
            if (other != entity && other.FactionOwnerID != entity.FactionOwnerID && SalliesFrom(other, at) is { } theirs && Comes(other, theirs, entity, at) is { } comes)
                yield return (comes.At, other, theirs, comes.Place);
    }

    /// <summary>An army leaves its colony to meet the enemy.</summary>
    internal static void Sally(Entity entity, Entity colony, RoutePoint to, DateTime at)
    {
        if (!GroundArmies.March(entity, to, at))
            return;
        entity.Need<ArmyDB>().SallyFromId = colony.Id;
        entity.Manager.Game.Events.Publish(Event.Create(EventType.GroundBattle, at, $"{entity.Need<NameDB>().DefaultName} sallies out from {colony.Need<NameDB>().DefaultName}: a hostile army is near.",
            entity.FactionOwnerID, entity.Manager.ManagerID, entity.Id, new List<int> { entity.FactionOwnerID }));
    }

    /// <summary>
    /// An army on a sally is where the enemy was, has won, or was called back: it goes on to the next one near its colony, or back there. False when it has nowhere to go: it was on no sally, or is back.
    /// </summary>
    internal static bool GoesOn(Entity entity, DateTime at)
    {
        var army = entity.Need<ArmyDB>();
        if (army.SallyFromId < 0)
            return false;
        bool its = entity.Manager.TryGetEntityById(army.SallyFromId, out var colony) && colony.IsValid && colony.FactionOwnerID == entity.FactionOwnerID;
        army.SallyFromId = -1;
        if (!its || army.Crossing != null || army.ServesId >= 0 || army.ReinforcesId >= 0)
            return false;
        var next = army.Posture != ArmyPosture.Attack ? new() : Targets(entity, colony, at).Where(t => t.At <= at).Select(t => t.Place).ToList();
        if (next.Count == 0 && !army.Marching && KmTo(entity, colony, at) <= GroundArmies.RulesOf(entity.Manager.Game).ContactKm)
            return false;
        var goal = next.Count == 0 ? GroundArmies.SiteOf(colony)!.Value : next.MinBy(p => LandRoutes.DistanceKm(PlaceOf(entity, at), p, GroundArmies.RadiusM(GroundArmies.BodyOf(entity))));
        if (!GroundArmies.March(entity, goal, at))
            return false;
        army.SallyFromId = colony.Id;
        return true;
    }
}
