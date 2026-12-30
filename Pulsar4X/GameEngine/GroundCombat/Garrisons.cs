using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;
using Pulsar4X.Names;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// Armies at a colony of their own faction. With orders to defend they meet nobody in the open but whoever comes to attack the colony: then some of them hold positions outside it, and the others
/// the inside, where all fight when it is assaulted (<see cref="ColonyAssaults"/>). With orders to attack they sally: they go out to meet a hostile army that comes near, and back when none is left.
/// This goes for armies of players and of computer factions.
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
    /// Whether a free army keeps out of a battle with another one because it is inside its colony. Those that it has in positions outside (<see cref="Posted"/>) fight whoever comes to attack the
    /// colony, and nobody else. Vessels do not go inside.
    /// </summary>
    internal static bool StaysInside(Entity entity, ArmyDB enemy, DateTime at)
        => IsInside(entity, at) is { } colony && !(enemy.Posture == ArmyPosture.Attack && IsNear(entity, colony, enemy.Route[^1]) && Posted(entity, colony, at).Outside.Count > 0);

    /// <summary>The same for a battle that is being fought: they join one against somebody who attacks the colony.</summary>
    internal static bool StaysInside(Entity entity, GroundBattleDB battle, int side, DateTime at)
        => IsInside(entity, at) is { } colony && !(battle.Battle.Present(1 - side).Any(a => a.Posture == ArmyPosture.Attack && !a.Leaving) && IsNear(entity, colony, battle.Site) && Posted(entity, colony, at).Outside.Count > 0);

    /// <summary>The colony that a free army defends from inside, all or part of it, or null.</summary>
    static Entity? IsInside(Entity entity, DateTime at)
        => entity.Need<ArmyDB>() is { BattleId: < 0 } army && army.Posture != ArmyPosture.Attack && !IsFlotilla(entity) ? ColonyOf(entity, at) : null;

    static bool IsNear(Entity entity, Entity colony, RoutePoint place)
        => LandRoutes.DistanceKm(place, GroundArmies.SiteOf(colony)!.Value, GroundArmies.RadiusM(GroundArmies.BodyOf(entity))) <= GroundArmies.RulesOf(entity.Manager.Game).ContactKm;

    // ----- positions outside -----

    /// <summary>
    /// How a garrison with orders to defend shares itself out when its colony is attacked (<see cref="Share"/>). Nobody is outside when it has orders to withdraw, which is to go inside, when it was
    /// driven in from there (<see cref="ArmyDB.DrivenInAt"/>), or while it recovers from a battle that it got away from. Vehicles alone cannot fight inside, so without soldiers all are outside.
    /// </summary>
    internal static (List<GroupState> Outside, List<GroupState> Inside) Posted(Entity entity, Entity colony, DateTime at)
    {
        var army = entity.Need<ArmyDB>();
        var game = entity.Manager.Game;
        var runner = game.GroundCombat.Runner;
        var groups = army.Groups.Select((g, i) => g with { Id = i + 1 }).ToList();
        if (army.DrivenInAt == colony.Id || army.NoContactBefore > at)
            return (new(), groups);
        return ColonyAssaults.LivingPeople(groups, runner) == 0 ? (groups, new())
            : army.Posture == ArmyPosture.Defend ? Share(groups, GroundArmies.RulesOf(game).OuterDefence, runner) : (new(), groups);
    }

    /// <summary>
    /// Shares out groups between the positions outside a colony and its inside. Vehicles with guns go outside, and those with supplies or fuel for them. Of the soldiers those with the longest reach
    /// do, as many as the rules say. A group whose soldiers stay inside while its vehicles go out is in both lists, with the same id.
    /// </summary>
    internal static (List<GroupState> Outside, List<GroupState> Inside) Share(IReadOnlyList<GroupState> groups, GroundOuterDefenceRulesBlueprint rules, ClashRunner runner)
    {
        IEnumerable<(ClashRunner.Piece Piece, int Count)> Living(GroupState g) => GroundTransports.Living(g).Select(m => (runner.PieceOf(m.DesignId), m.Count));
        int People(GroupState g) => Living(g).Where(m => m.Piece.IsPerson).Sum(m => m.Count);
        var ready = groups.Where(g => g.Mood < GroupMood.Routing).ToList();

        var posted = new HashSet<int>();
        int all = groups.Sum(People), outside = 0;
        foreach (var (g, reachM) in ready.Select(g => (g, ReachM: ReachM(Living(g)))).Where(g => g.ReachM > 0).OrderByDescending(g => g.ReachM).ThenBy(g => g.g.Id))
            if (outside + People(g) <= rules.MostPeopleShare * all && (reachM >= rules.LongRangeM || outside < rules.LeastPeopleShare * all))
            {
                posted.Add(g.Id);
                outside += People(g);
            }

        var (go, stay) = (new List<GroupState>(), new List<GroupState>());
        foreach (var g in groups)
        {
            bool vehicles = ready.Contains(g) && Living(g).Any(m => !m.Piece.IsPerson && (m.Piece.Weapons.Count > 0 || m.Piece.Supports));
            if (posted.Contains(g.Id) || vehicles && People(g) == 0)
                go.Add(g);
            else if (vehicles)
            {
                var parked = ColonyAssaults.Parked(g, runner)!;
                go.Add(parked);
                stay.Add(g with
                {
                    Members = g.Members.Where(m => (m.Condition & GroundCondition.Out) == 0 && runner.PieceOf(m.DesignId).IsPerson).ToList(),
                    Ammo = g.Ammo.ToDictionary(a => a.Key, a => a.Value - parked.Ammo.GetValueOrDefault(a.Key)),
                });
            }
            else
                stay.Add(g);
        }
        // Trucks do not hold a position by themselves.
        return go.Any(g => Living(g).Any(m => m.Piece.Weapons.Count > 0 && !m.Piece.Supports)) ? (go, stay) : (new(), groups.ToList());
    }

    /// <summary>How far the soldiers of a group reach: each of those with a weapon by the best one, on average. 0 for a group without any.</summary>
    static double ReachM(IEnumerable<(ClashRunner.Piece Piece, int Count)> living)
    {
        var armed = living.Where(m => m.Piece.IsPerson && m.Piece.Weapons.Count > 0).ToList();
        return armed.Count == 0 ? 0 : armed.Sum(m => m.Count * m.Piece.Weapons.Max(w => Math.Max(w.Gun.RangeM, w.Gun.AirRangeM))) / armed.Sum(m => m.Count);
    }

    /// <summary>
    /// Whether an army that has come to a colony has yet to get past those outside it: they are in their positions within reach of it, or in a battle there. Then nobody goes in.
    /// </summary>
    internal static bool Bars(Entity colony, Entity attacker, DateTime at)
    {
        var rules = GroundArmies.RulesOf(colony.Manager.Game);
        var body = GroundArmies.BodyOf(attacker);
        var place = PlaceOf(attacker, at);
        return colony.Manager.GetAllEntitiesWithDataBlob<ArmyDB>().Any(e => e.IsValid && e.FactionOwnerID == colony.FactionOwnerID && GroundArmies.BodyOf(e) == body
            && LandRoutes.DistanceKm(PlaceOf(e, at), place, GroundArmies.RadiusM(body)) <= rules.ContactKm
            && (e.Need<ArmyDB>().OutsideOf == colony.Id || IsInside(e, at) == colony && Posted(e, colony, at).Outside.Count > 0));
    }

    /// <summary>The groups that a garrison goes into a battle with. Those who stay inside are kept with the army until it is over (<see cref="ArmyDB.HeldInside"/>).</summary>
    internal static List<GroupState> TakesPositions(Entity entity, DateTime at)
    {
        var army = entity.Need<ArmyDB>();
        if (IsInside(entity, at) is not { } colony || Posted(entity, colony, at) is not { Outside.Count: > 0 } posted)
            return army.Groups;
        (army.HeldInside, army.OutsideOf) = (posted.Inside, colony.Id);
        return posted.Outside;
    }

    /// <summary>
    /// The battle is over for those who were in positions outside: the garrison is one again, at its colony. When they lost, they are inside now and stay there until no enemy stands before it.
    /// False for an army that has to go on or home from a battle like others.
    /// </summary>
    /// <param name="held">They were not beaten.</param>
    internal static bool ComesIn(Entity entity, bool held, DateTime at)
    {
        var army = entity.Need<ArmyDB>();
        int id = army.OutsideOf;
        army.OutsideOf = -1;
        if (id < 0 || !entity.Manager.TryGetEntityById(id, out var colony) || !colony.IsValid || colony.FactionOwnerID != entity.FactionOwnerID)
            return false;
        army.StandAt(GroundArmies.SiteOf(colony)!.Value, at);
        // Told to attack meanwhile, it goes on with that from here.
        if (held && army.Posture == ArmyPosture.Attack)
            return false;
        (army.SallyFromId, army.GoesOnTo, army.RoadFromHome, army.Posture) = (-1, null, null, ArmyPosture.Defend);
        if (!held)
        {
            army.DrivenInAt = colony.Id;
            Tell(entity, at, $"Those of {entity.Need<NameDB>().DefaultName} who held the positions outside {colony.Need<NameDB>().DefaultName} have been driven back to it.");
        }
        return true;
    }

    /// <summary>The groups of a garrison after a battle outside, with those who stayed inside. Soldiers and vehicles of one group are together again, in the worse heart of the two.</summary>
    internal static List<GroupState> Together(IEnumerable<GroupState> fought, IEnumerable<GroupState> inside)
    {
        var all = fought.ToList();
        foreach (var g in inside)
            if (all.FindIndex(o => o.Id == g.Id) is >= 0 and var i)
                all[i] = ColonyAssaults.Rejoined(all[i], all[i].Morale < g.Morale ? g with { Morale = all[i].Morale, Mood = all[i].Mood } : g);
            else
                all.Add(g);
        return all.Select((g, i) => g with { Id = i + 1 }).ToList();
    }

    /// <summary>A garrison that was driven in takes up its positions again once no hostile army is left before its colony. Looked at each day.</summary>
    internal static void GoesOutAgain(Entity entity, DateTime at)
    {
        var army = entity.Need<ArmyDB>();
        if (army.DrivenInAt < 0)
            return;
        var game = entity.Manager.Game;
        if (entity.Manager.TryGetEntityById(army.DrivenInAt, out var colony) && colony.IsValid && GroundArmies.SiteOf(colony) != null
            && entity.Manager.GetAllEntitiesWithDataBlob<ArmyDB>().Any(e => e.IsValid && GroundArmies.BodyOf(e) == GroundArmies.BodyOf(entity) && e.Need<ArmyDB>() is { ReadyAt: null, Aboard: false }
                && GroundArmies.Hostile(game, entity.FactionOwnerID, e.FactionOwnerID) && IsNear(entity, colony, PlaceOf(e, at))))
            return;
        army.DrivenInAt = -1;
        GroundArmies.Plan(entity, at);
    }

    static void Tell(Entity entity, DateTime at, string what)
        => entity.Manager.Game.Events.Publish(Event.Create(EventType.GroundBattle, at, what, entity.FactionOwnerID, entity.Manager.ManagerID, entity.Id, new List<int> { entity.FactionOwnerID }));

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
        Tell(entity, at, $"{entity.Need<NameDB>().DefaultName} sallies out from {colony.Need<NameDB>().DefaultName}: a hostile army is near.");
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
