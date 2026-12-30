using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;
using Pulsar4X.Names;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// Where armies belong. One whose home colony is no longer its faction's gets the nearest one of its faction that it can reach. With none on the body it is homeless: beaten,
/// it surrenders instead of getting away, and when its rations are gone its people desert. This goes for armies of players and of computer factions.
/// </summary>
internal static class ArmyHomes
{
    /// <summary>The home of an army while that is its faction's and on the body that the army is on, else null.</summary>
    internal static Entity? HomeOf(Entity entity)
        => entity.Manager.TryGetEntityById(entity.Need<ArmyDB>().HomeColonyId, out var home) && home.IsValid && home.FactionOwnerID == entity.FactionOwnerID
            && home.TryGetDataBlob<ColonyInfoDB>(out var info) && info.PlanetEntity == GroundArmies.BodyOf(entity) && GroundArmies.SiteOf(home) != null ? home : null;

    /// <summary>
    /// The nearest colony of its faction on the body that an army can get to, and the way there by itself. The way is null for one that is aboard a flotilla or is one, and for one that
    /// only a flotilla of its faction there, busy or not, has the room to take over the sea. Null when there is no such colony.
    /// </summary>
    internal static (Entity Colony, List<RoutePoint>? Way)? Nearest(Entity entity, DateTime at)
    {
        var army = entity.Need<ArmyDB>();
        var game = entity.Manager.Game;
        var data = game.StartingGameData;
        var rules = GroundArmies.RulesOf(game);
        var body = GroundArmies.BodyOf(entity);
        double radius = GroundArmies.RadiusM(body);
        var place = army.PlaceAt(at, rules, radius);
        var own = body.ColoniesOnBody().Where(c => c.IsValid && c.FactionOwnerID == entity.FactionOwnerID).Select(c => (Colony: c, Site: GroundArmies.SiteOf(c))).Where(c => c.Site != null)
            .OrderBy(c => LandRoutes.DistanceKm(place, c.Site!.Value, radius)).ThenBy(c => c.Colony.Id).ToList();
        if (own.Count == 0)
            return null;
        var groups = GroundArmyUpkeep.ActiveGroupsOf(entity, army).ToList();
        if (army.Aboard || SeaTransports.IsFlotilla(groups, data))
            return (own[0].Colony, null);

        var grid = new RouteGrid(BodySurfaces.SurfaceFor(body), game.GroundCombat.Rules);
        var over = GroundTransports.GoesOver(groups, data, rules);
        foreach (var (colony, site) in own)
            if (grid.Find(place, site!.Value, over) is { } way)
                return (colony, way);
        var needs = SeaTransports.NeedsOf(groups, data);
        return entity.Manager.GetAllEntitiesWithDataBlob<ArmyDB>().Any(e => e != entity && e.IsValid && e.FactionOwnerID == entity.FactionOwnerID && GroundArmies.BodyOf(e) == body
            && GroundArmyUpkeep.ActiveGroupsOf(e, e.Need<ArmyDB>()).ToList() is var theirs && SeaTransports.IsFlotilla(theirs, data) && SeaTransports.RoomOf(theirs, data).Holds(needs))
            ? (own[0].Colony, null) : null;
    }

    /// <summary>
    /// Looks whether the home of an army is still its faction's, gives it another one when it is not, and tells its faction when it becomes homeless. One that was on its way
    /// back to the lost home turns to the new one, or stops.
    /// </summary>
    /// <returns>Whether it is homeless.</returns>
    internal static bool Look(Entity entity, DateTime at)
    {
        var army = entity.Need<ArmyDB>();
        bool found = entity.Manager.TryGetEntityById(army.HomeColonyId, out var had) && had.IsValid, owned = found && had.FactionOwnerID == entity.FactionOwnerID;
        if (owned && GroundFuel.ColonyAt(entity, at) != null)
            return army.Homeless = false;
        var nearest = Nearest(entity, at);
        if (!owned)
        {
            army.HomeColonyId = nearest?.Colony.Id ?? -1;
            if (army.BattleId >= 0)
                SupplyFrom(entity, army, nearest?.Way);
            else if (found && army.AssaultId < 0 && !army.Aboard && army.Marching && army.Posture == ArmyPosture.Withdraw && GroundArmies.SiteOf(had) is { } lost
                && GroundArmies.BodyOf(entity) is var body && LandRoutes.DistanceKm(army.Route[^1], lost, GroundArmies.RadiusM(body)) <= GroundArmies.RulesOf(entity.Manager.Game).ContactKm)
                TurnBack(entity, army, nearest?.Way, body, at);
        }
        if (nearest == null && !army.Homeless)
            Tell(entity, at, $"{NameOf(entity)} is homeless: there is no colony of its own on {NameOf(GroundArmies.BodyOf(entity))} that it can reach. Beaten, it will surrender, and when its food is gone its people will desert.");
        return army.Homeless = nearest == null;
    }

    /// <summary>In a battle supplies come from the new home from now on, or none do.</summary>
    static void SupplyFrom(Entity entity, ArmyDB army, List<RoutePoint>? way)
    {
        army.SupplyRoute = way == null ? null : Enumerable.Reverse(way).ToList();
        if (entity.Manager.TryGetEntityById(army.BattleId, out var battle) && battle.TryGetDataBlob<GroundBattleDB>(out var db) && db.Battle.Armies.FirstOrDefault(a => a.Number == army.NumberInBattle) is { } its)
            its.RouteKm = way == null ? 0 : LandRoutes.LengthKm(way, GroundArmies.RadiusM(GroundArmies.BodyOf(entity)));
    }

    static void TurnBack(Entity entity, ArmyDB army, List<RoutePoint>? way, Entity body, DateTime at)
    {
        if (way != null)
            GroundArmies.SetOut(army, way, at, body);
        else
        {
            GroundFuel.Settle(army, at, body);
            army.StandAt(army.PlaceAt(at, GroundArmies.RulesOf(body.Manager.Game), GroundArmies.RadiusM(body)), at);
            army.Posture = ArmyPosture.Defend;
        }
        GroundArmies.Plan(entity, at);
    }

    /// <summary>A colony has another owner: the armies of the old one on its body look for their homes. Those who fight in it do when that is over.</summary>
    internal static void AfterLossOf(Entity colony, int formerId, DateTime at)
    {
        var body = colony.Need<ColonyInfoDB>().PlanetEntity;
        foreach (var army in colony.Manager.GetAllEntitiesWithDataBlob<ArmyDB>().Where(a => a.IsValid && a.FactionOwnerID == formerId && a.Need<ArmyDB>().AssaultId < 0 && GroundArmies.BodyOf(a) == body).OrderBy(a => a.Id).ToList())
            Look(army, at);
    }

    /// <summary>Whether an army that is beaten now has to surrender. Nobody does at sea.</summary>
    internal static bool MustSurrender(Entity entity, DateTime at)
        => Look(entity, at) && entity.Need<ArmyDB>() is var army && !army.Aboard && !SeaTransports.IsFlotilla(GroundArmyUpkeep.ActiveGroupsOf(entity, army).ToList(), entity.Manager.Game.StartingGameData);

    // ----- desertion -----

    /// <summary>
    /// The groups of an army after some days: of a homeless one those whose rations are gone lose <see cref="Blueprints.GroundBattleRulesBlueprint.DesertersPerDay"/> of their people a day. A vehicle
    /// is left behind when its whole crew has gone. Nobody deserts at sea.
    /// </summary>
    internal static List<GroupState> Desert(Entity entity, List<GroupState> groups, double days, DateTime at)
    {
        var army = entity.Need<ArmyDB>();
        var data = entity.Manager.Game.StartingGameData;
        var rules = GroundArmies.RulesOf(entity.Manager.Game);
        bool Starves(GroupState g) => !g.Surrendered && GroundRations.IsStarving(g.HungryDays, rules) && GroundRations.PeopleIn(g, data) > 0;
        if (!army.Homeless || army.Aboard || rules.DesertersPerDay <= 0 || !groups.Any(Starves) || SeaTransports.IsFlotilla(groups, data))
        {
            (army.Deserting, army.DesertersDue) = (false, 0);
            return groups;
        }
        if (!army.Deserting)
            Tell(entity, at, FormattableString.Invariant($"{NameOf(entity)} has no food left and no home to go to: its people begin to desert, {100 * rules.DesertersPerDay:0} % of them a day. With fewer than {rules.DisbandsBelow} left it will disband."));
        army.Deserting = true;
        double share = 1 - Math.Pow(1 - rules.DesertersPerDay, days);
        var left = new List<GroupState>();
        foreach (var g in groups)
        {
            if (!Starves(g))
            {
                left.Add(g);
                continue;
            }
            var members = new List<GroupMembers>();
            foreach (var m in g.Members)
            {
                int people = GroundRations.PeopleIn(g with { Members = new[] { m with { Count = 1 } } }, data), gone = 0;
                if (people > 0)
                {
                    // What is less than one of them is owed until there are enough.
                    army.DesertersDue += m.Count * people * share;
                    gone = Math.Min(m.Count, (int)Math.Floor(army.DesertersDue / people + 1e-9));
                    army.DesertersDue -= gone * people;
                }
                if (m.Count > gone)
                    members.Add(m with { Count = m.Count - gone });
            }
            if (g with { Members = members } is var rest && GroundRations.PeopleIn(rest, data) > 0)
                left.Add(rest);
        }
        return left;
    }

    /// <summary>An army whose people desert is no more when fewer than <see cref="Blueprints.GroundBattleRulesBlueprint.DisbandsBelow"/> are left. True when that has happened.</summary>
    internal static bool Scatters(Entity entity, DateTime at)
    {
        var army = entity.Need<ArmyDB>();
        var game = entity.Manager.Game;
        if (!army.Deserting || GroundArmyUpkeep.SoldiersIn(army.Groups, game.StartingGameData) >= GroundArmies.RulesOf(game).DisbandsBelow)
            return false;
        SeaTransports.GivesUp(entity, at);
        Tell(entity, at, $"{NameOf(entity)} is no more: the last of its people have deserted.");
        army.NextEvent = null;
        entity.Destroy();
        return true;
    }

    static string NameOf(Entity entity) => entity.Need<NameDB>().DefaultName;

    static void Tell(Entity army, DateTime at, string what)
        => army.Manager.Game.Events.Publish(Event.Create(EventType.ArmyHomeless, at, what, army.FactionOwnerID, army.Manager.ManagerID, army.Id, new List<int> { army.FactionOwnerID }));
}
