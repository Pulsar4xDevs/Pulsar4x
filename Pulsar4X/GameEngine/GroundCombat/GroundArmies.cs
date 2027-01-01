using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Colonies.Impact;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Factions.Ai;
using Pulsar4X.Galaxy;
using Pulsar4X.Interfaces;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Salvage;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// Armies in the game: raising them, sending them over land, and their battles. Nothing is polled. Whenever an army's plans change, the
/// exact second is worked out in which it arrives or comes upon a hostile army, a battle or a colony to assault, and an instance processor is queued for it; a
/// battle queues the opening and closing of each of its windows the same way. So a long jump and many short ones do the same things.
/// </summary>
public static class GroundArmies
{
    internal static GroundBattleRulesBlueprint RulesOf(Game game) => game.GroundCombat.Rules.Battle
        ?? throw new InvalidOperationException($"the ground combat rules have no {nameof(GroundCombatRulesBlueprint.Battle)}, so there are no armies");
    internal static Entity BodyOf(Entity entity) => entity.Need<PositionDB>().Parent!;
    internal static double RadiusM(Entity body) => body.Need<MassVolumeDB>().RadiusInM;

    /// <summary>Those that are ready, in no battle or assault and not aboard a flotilla, in the order of their ids, so that nothing hangs on how the manager keeps them.</summary>
    internal static IEnumerable<(Entity Entity, ArmyDB Army)> FreeArmies(Entity body)
        => body.Manager.GetAllEntitiesWithDataBlob<ArmyDB>().Where(e => e.IsValid && BodyOf(e) == body).OrderBy(e => e.Id)
            .Select(e => (e, e.Need<ArmyDB>())).Where(a => a.Item2.BattleId < 0 && a.Item2.AssaultId < 0 && a.Item2.ReadyAt == null && !a.Item2.Aboard && a.Item2.Groups.Count > 0);
    internal static IEnumerable<(Entity Entity, GroundBattleDB Db)> Battles(Entity body)
        => body.Manager.GetAllEntitiesWithDataBlob<GroundBattleDB>().Where(e => e.IsValid && BodyOf(e) == body).OrderBy(e => e.Id)
            .Select(e => (e, e.Need<GroundBattleDB>())).Where(b => !b.Item2.Battle.Over);

    internal static bool Hostile(Game game, int factionId, int otherId)
        // A faction has no stance towards itself, and a missing one counts as hostile.
        => factionId != otherId && game.Factions.TryGetValue(factionId, out var faction) && FactionSituation.IsHostile(game, faction.Need<FactionInfoDB>(), otherId);

    /// <summary>The side a faction is on in a battle, or null when it has no part in it.</summary>
    internal static int? SideOf(Game game, GroundBattleDB battle, int factionId)
    {
        for (int side = 0; side < 2; side++)
            if (battle.Factions[side] == factionId || Hostile(game, factionId, battle.Factions[1 - side]) && !Hostile(game, factionId, battle.Factions[side]))
                return side;
        return null;
    }

    internal static RoutePoint? SiteOf(Entity colony)
        => colony.TryGetDataBlob<ColonyInfoDB>(out var info) && info.SiteLatitudeDeg is { } lat && info.SiteLongitudeDeg is { } lon ? new RoutePoint(lat, lon) : null;

    // ----- orders -----

    /// <summary>
    /// A new army at full strength, of so many of each group design, at its home colony. It takes nothing from the colony: what an army costs
    /// is <see cref="ArmyRaising"/>'s. Vessels of a colony that no water comes near are launched at the coast (<see cref="SeaTransports.LaunchedAt"/>).
    /// </summary>
    /// <param name="muster">How long until it is ready; none for at once.</param>
    /// <param name="formations">The formations that some of the groups are in, whose groups are among <paramref name="groups"/>.</param>
    public static Entity Raise(Entity colony, string name, IReadOnlyDictionary<string, int> groups, ArmyPosture posture, TimeSpan muster = default, IReadOnlyDictionary<string, int>? formations = null)
    {
        var body = colony.Need<ColonyInfoDB>().PlanetEntity;
        var site = SiteOf(colony) ?? throw new InvalidOperationException("the colony has no place on its body, so no army can stand there");
        var raised = Place(colony.FactionOwnerID, body, SeaTransports.LaunchedAt(body, site, groups.Where(g => g.Value > 0).Select(g => g.Key)), name, groups, posture, colony.Id, muster);
        if (formations != null)
            raised.Need<ArmyDB>().Groups = GroundFormations.Arrange(raised.Need<ArmyDB>().Groups, formations, body.Manager.Game.StartingGameData);
        return raised;
    }

    /// <summary>A new army at any place on a body. One without a home colony of its faction there has no supplies but its own.</summary>
    internal static Entity Place(int factionId, Entity body, RoutePoint site, string name, IReadOnlyDictionary<string, int> groups, ArmyPosture posture, int homeColonyId = -1, TimeSpan muster = default)
    {
        var at = body.Manager.ManagerSubpulses.NextSafeInterruptTime;
        return Place(factionId, body, site, name, Fresh(body.Manager.Game, groups), posture, homeColonyId, at, muster > TimeSpan.Zero ? at + muster : null);
    }

    /// <summary>So many groups of each design at full strength.</summary>
    internal static List<GroupState> Fresh(Game game, IReadOnlyDictionary<string, int> groups)
    {
        var fresh = new List<GroupState>();
        foreach (var (group, count) in groups.OrderBy(g => g.Key, StringComparer.Ordinal))
            for (int i = 0; i < count; i++)
                fresh.Add(GroupState.Fresh(fresh.Count + 1, game.StartingGameData.GroundGroups[group], 1, default, 0, 0, game.GroundCombat.Runner));
        return fresh;
    }

    /// <summary>An army of groups that there are already, such as those that have just landed.</summary>
    internal static Entity Place(int factionId, Entity body, RoutePoint site, string name, List<GroupState> groups, ArmyPosture posture, int homeColonyId, DateTime at, DateTime? readyAt = null)
    {
        var army = new ArmyDB { HomeColonyId = homeColonyId, Groups = groups, Posture = posture, Route = { site }, RouteStarted = at, ReadyAt = readyAt };
        var entity = Entity.Create(factionId);
        body.Manager.AddEntity(entity, new List<BaseDataBlob>
        {
            new NameDB(name, factionId, name), army, new PositionDB(ColonySites.UpAt(body, site.LatitudeDeg, site.LongitudeDeg, at) * RadiusM(body), body),
        });
        Plan(entity, at);
        return entity;
    }

    /// <summary>
    /// Sends an army to a place on its body, from where it is now, or as soon as it is ready. Where only the sea leads there, a free flotilla that has
    /// room for it takes it across (<see cref="SeaTransports"/>). False when it cannot go (<see cref="Order(Entity, RoutePoint)"/> says why).
    /// </summary>
    public static bool March(Entity entity, RoutePoint to) => Order(entity, to) == null;

    /// <summary>The same, and why it cannot go; null when it does.</summary>
    public static string? Order(Entity entity, RoutePoint to) => Order(entity, to, entity.Manager.ManagerSubpulses.NextSafeInterruptTime);

    internal static string? Order(Entity entity, RoutePoint to, DateTime at)
    {
        var army = entity.Need<ArmyDB>();
        var game = entity.Manager.Game;
        if (army.BattleId >= 0)
            return "The army is in a battle. Tell it to withdraw first.";
        if (army.AssaultId >= 0)
            return "The army is fighting inside a colony. It takes orders again when that is decided, within the hour.";
        if (army.Aboard)
            return SeaTransports.Sail(entity, to, at);
        // Neither does it join another army then, unless this is refused.
        int joins = army.ReinforcesId;
        army.ReinforcesId = -1;
        if (March(entity, to, at))
        {
            // It has other orders now than to cross the sea, or to take an army across.
            SeaTransports.GivesUp(entity, at);
            return null;
        }
        var refusal = NoWay(GroundTransports.GoesOver(army.Groups, game.StartingGameData, RulesOf(game))) ?? SeaTransports.Cross(entity, to, at);
        if (refusal != null)
            army.ReinforcesId = joins;
        return refusal;
    }

    /// <summary>Why an army that finds no way by itself cannot go; null for one that goes over land, which a flotilla may take there.</summary>
    internal static string? NoWay(RouteOver over) => over switch
    {
        RouteOver.Water => "No way over water leads there.",
        RouteOver.LandAndWater => "No way over land or water leads there.",
        _ => null,
    };

    /// <summary>Sends an army there by itself: over land, or over water when all of it floats. False when that is not possible.</summary>
    internal static bool March(Entity entity, RoutePoint to, DateTime at)
    {
        var army = entity.Need<ArmyDB>();
        var game = entity.Manager.Game;
        var body = BodyOf(entity);
        if (army.BattleId >= 0 || army.AssaultId >= 0 || LandRoutes.Find(BodySurfaces.SurfaceFor(body), army.PlaceAt(at, RulesOf(game), RadiusM(body)), to, game.GroundCombat.Rules, GroundTransports.GoesOver(army.Groups, game.StartingGameData, RulesOf(game))) is not { } route)
            return false;
        if (army.ReadyAt != null)
        {
            army.GoesOnTo = to;
            return true;
        }
        // On its way, but for what it takes along from the colony where it is.
        GroundFuel.Settle(army, at, body);
        if (GroundFuel.ColonyAt(entity, at) is { } depot)
            GroundFuel.Restock(army, depot);
        SetOut(army, route, at, body);
        army.SallyFromId = -1;
        Plan(entity, at);
        return true;
    }

    /// <summary>Puts an army on a route, at the pace that it can keep with the groups and seats it has now over the ground there.</summary>
    internal static void SetOut(ArmyDB army, List<RoutePoint> route, DateTime at, Entity body)
    {
        var game = body.Manager.Game;
        var rules = RulesOf(game);
        GroundFuel.Settle(army, at, body);
        army.FuelPaidKm = 0;
        (army.Route, army.RouteStarted, army.KmPerDay) = (route, at, GroundTransports.KmPerDay(army.Groups, game.StartingGameData, rules));
        army.Profile = null;
        if (!body.HasDataBlob<SystemBodyInfoDB>() || game.GroundCombat.Rules.Clash is not { } clash)
            return;
        var surface = BodySurfaces.SurfaceFor(body);
        army.Profile = MarchProfile.Of(route, RadiusM(body), GroundTransports.MoversOf(army.Groups, game.StartingGameData, rules), army.KmPerDay,
            p => surface.Sample(p.LatitudeDeg, p.LongitudeDeg), clash);
    }

    /// <summary>
    /// Disbands an army that is not in a battle or assault, nor aboard a flotilla or a flotilla with an army aboard, returning surviving soldiers to its home colony's population
    /// (or to a friendly colony at its current position if its home colony is gone) and removing the army entity.
    /// </summary>
    public static bool Disband(Entity entity)
    {
        if (!entity.IsValid || !entity.TryGetDataBlob<ArmyDB>(out var army))
            return false;
        if (army.BattleId >= 0 || army.AssaultId >= 0 || army.Aboard || SeaTransports.CargoOf(entity) != null)
            return false;
        SeaTransports.GivesUp(entity, entity.Manager.ManagerSubpulses.NextSafeInterruptTime);

        var game = entity.Manager.Game;
        int soldiers = GroundArmyUpkeep.SoldiersIn(army.Groups, game.StartingGameData);
        if (soldiers > 0)
        {
            Entity? returnColony = null;
            if (army.HomeColonyId >= 0 && entity.Manager.TryGetEntityById(army.HomeColonyId, out var home)
                && home.IsValid && home.FactionOwnerID == entity.FactionOwnerID && home.HasDataBlob<ColonyInfoDB>())
            {
                returnColony = home;
            }
            else if (entity.TryGetDataBlob<PositionDB>(out var pos) && pos.Parent is { } body && game.GroundCombat.Rules.Battle is { } rules)
            {
                double radiusM = RadiusM(body);
                var at = army.PlaceAt(entity.Manager.StarSysDateTime, rules, radiusM);
                returnColony = entity.Manager.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
                    .FirstOrDefault(c => c.IsValid && c.FactionOwnerID == entity.FactionOwnerID
                        && c.Need<ColonyInfoDB>().PlanetEntity == body
                        && SiteOf(c) is { } site && LandRoutes.DistanceKm(at, site, radiusM) <= rules.ContactKm);
            }
            if (returnColony != null)
                GroundTraining.ReturnPeopleToColony(returnColony, soldiers);
        }

        army.NextEvent = null;
        entity.Destroy();
        return true;
    }

    /// <summary>
    /// What it is to do. In a battle this counts from the next clash on: the plans of an open window are fixed. In an assault it counts when
    /// that is over. One that was on its way to join another army stops.
    /// </summary>
    public static void SetPosture(Entity entity, ArmyPosture posture)
    {
        var army = entity.Need<ArmyDB>();
        army.Posture = posture;
        if (army.BattleId >= 0 && entity.Manager.TryGetEntityById(army.BattleId, out var battle))
            battle.Need<GroundBattleDB>().Battle.Armies.First(a => a.Number == army.NumberInBattle).Posture = posture;
        else
        {
            var at = entity.Manager.ManagerSubpulses.NextSafeInterruptTime;
            if (army.ReinforcesId >= 0)
                Reinforcements.Stop(entity, at);
            // Called off, a sally ends where it began.
            if (posture != ArmyPosture.Attack && army.Marching && Garrisons.GoesOn(entity, at))
                return;
            Plan(entity, at);
        }
    }

    /// <summary>Puts the positions of a system's armies and battles where they are at a time, as the colonies' are.</summary>
    internal static void RefreshPositions(EntityManager manager, DateTime at, Dictionary<Entity, BodyOrientation.Turn>? turns = null)
    {
        void Put(Entity entity, RoutePoint place)
        {
            var position = entity.Need<PositionDB>();
            if (position.Parent is { IsValid: true } body)
            {
                turns ??= new();
                if (!turns.TryGetValue(body, out var turn))
                    turns[body] = turn = BodyOrientation.TurnAt(body, at);
                position.RelativePosition = turn.SiteUp(place.LatitudeDeg, place.LongitudeDeg) * RadiusM(body);
            }
        }
        foreach (var entity in manager.GetAllEntitiesWithDataBlob<ArmyDB>())
            Put(entity, entity.Need<ArmyDB>().PlaceAt(at, RulesOf(manager.Game), RadiusM(BodyOf(entity))));
        foreach (var entity in manager.GetAllEntitiesWithDataBlob<GroundBattleDB>())
            Put(entity, entity.Need<GroundBattleDB>().Site);
    }

    // ----- what happens next -----

    /// <summary>
    /// The second in which an army comes within reach of something, or null when it never does. No step is longer than the two need to close
    /// the gap between them where each goes fastest, so none can pass a meeting by.
    /// </summary>
    /// <param name="otherKmPerDay">How fast the other one goes, at most.</param>
    /// <param name="withinKm">What within reach is; null for the distance at which armies fight.</param>
    internal static DateTime? Meets(Entity entity, ArmyDB army, Func<DateTime, RoutePoint> other, double otherKmPerDay, DateTime from, DateTime until, double? withinKm = null)
    {
        var rules = RulesOf(entity.Manager.Game);
        double reachKm = withinKm ?? rules.ContactKm;
        double radius = RadiusM(BodyOf(entity)), closing = army.Fastest(rules) + otherKmPerDay;
        for (var at = from; ; )
        {
            double km = LandRoutes.DistanceKm(army.PlaceAt(at, rules, radius), other(at), radius);
            if (km <= reachKm)
                return at;
            if (at >= until)
                return null;
            at = at.AddSeconds(Math.Max(60, Math.Ceiling((km - reachKm) / closing * 86400)));
            if (at > until)
                at = until;
        }
    }

    static DateTime Later(DateTime a, DateTime b) => a > b ? a : b;

    /// <summary>What a free army will come upon, and when: a battle it has a side in, unless it is on its way out, or a hostile army. Those inside their colony (<see cref="Garrisons"/>) leave others alone, and are left alone.</summary>
    internal static IEnumerable<(DateTime At, Entity What)> Meetings(Entity entity, DateTime at)
    {
        var army = entity.Need<ArmyDB>();
        var game = entity.Manager.Game;
        var rules = RulesOf(game);
        var body = BodyOf(entity);
        double radius = RadiusM(body);
        var from = Later(at, army.NoContactBefore);
        var arrives = army.ArrivesAt(rules, radius);
        if (army.Posture != ArmyPosture.Withdraw)
            foreach (var (battle, db) in Battles(body))
                if (SideOf(game, db, entity.FactionOwnerID) is { } side && !Garrisons.StaysInside(entity, db, side, at) && Meets(entity, army, _ => db.Site, army.Fastest(rules), from, arrives) is { } then)
                    yield return (then, battle);
        foreach (var (other, theirs) in FreeArmies(body))
            if (other != entity && (Hostile(game, entity.FactionOwnerID, other.FactionOwnerID) || Hostile(game, other.FactionOwnerID, entity.FactionOwnerID))
                && !Garrisons.StaysInside(entity, theirs, at) && !Garrisons.StaysInside(other, army, at)
                && Meets(entity, army, t => theirs.PlaceAt(t, rules, radius), theirs.Fastest(rules), Later(from, theirs.NoContactBefore), Later(arrives, theirs.ArrivesAt(rules, radius))) is { } then)
                yield return (then, other);
    }


    /// <summary>Re-plans all free armies of <paramref name="factionA"/> and <paramref name="factionB"/> on any body where either has an army or colony.</summary>
    internal static void ReplanFactions(Game game, int factionA, int factionB, DateTime at)
    {
        if (game.GroundCombat.Rules.Battle == null)
            return;
        foreach (var system in game.Systems)
        {
            foreach (var entity in system.GetAllEntitiesWithDataBlob<ArmyDB>().Where(e => e.IsValid).OrderBy(e => e.Id).ToList())
            {
                if (entity.FactionOwnerID != factionA && entity.FactionOwnerID != factionB)
                    continue;
                var army = entity.Need<ArmyDB>();
                if (army.BattleId >= 0 || army.AssaultId >= 0 || army.ReadyAt != null || army.Aboard || army.Groups.Count == 0)
                    continue;
                Plan(entity, at);
            }
        }
    }

    /// <summary>Queues the next thing that happens to an army.</summary>
    internal static void Plan(Entity entity, DateTime at)
    {
        var army = entity.Need<ArmyDB>();
        army.NextEvent = null;
        SeaTransports.GoesOn(entity, at);
        if (army.BattleId >= 0 || army.AssaultId >= 0 || army.Aboard)
            return;
        var next = army.ReadyAt ?? (ColonyAssaults.Target(entity, at) != null ? at : Meetings(entity, at).Select(m => (DateTime?)m.At).Min());
        if (army.Marching && army.ArrivesAt(RulesOf(entity.Manager.Game), RadiusM(BodyOf(entity))) is var arrives && !(next < arrives))
            next = arrives;
        if (SeaTransports.DoneAt(entity) is { } done && !(next < done))
            next = done;
        if (GroundFuel.RunsDry(army, BodyOf(entity)) is { } dry && !(next < dry))
            next = dry;
        if (army.ReadyAt == null && Garrisons.Sallies(entity, at).Select(s => (DateTime?)s.At).Min() is { } sallies && !(next < sallies))
            next = sallies;
        if (army.ReadyAt == null && Reinforcements.ReachesAt(entity, at) is { } reaches && !(next < reaches))
            next = reaches;
        if (next is not { } then)
            return;
        // Not in the second that is under way: the queue has passed it.
        army.NextEvent = Later(then, Later(at, entity.Manager.StarSysDateTime).AddSeconds(1));
        entity.Manager.ManagerSubpulses.AddEntityInterupt(army.NextEvent.Value, nameof(GroundArmyProcessor), entity);
    }

    /// <summary>
    /// An army that stands at a colony it could assault, or could sally from, with nothing planned, does that when the clock runs: in a save from before soldiers
    /// left their vehicles outside, one whose groups have both came there and stood. So does one that stands before a garrison which has had nobody outside until now. One from before armies ate and burnt fuel has no
    /// <see cref="GroundArmyDayProcessor"/> planned. One whose home was lost gets another, or is homeless (<see cref="ArmyHomes"/>).
    /// </summary>
    internal static void AfterLoad(Game game)
    {
        SeaTransports.AfterLoad(game);
        foreach (var system in game.Systems)
            foreach (var entity in system.GetAllEntitiesWithDataBlob<ArmyDB>().Where(e => e.IsValid).OrderBy(e => e.Id).ToList())
            {
                system.ManagerSubpulses.AddSystemInterupt(entity.Need<ArmyDB>());
                if (entity.Need<ArmyDB>().AssaultId < 0)
                    ArmyHomes.Look(entity, system.StarSysDateTime);
                if (entity.Need<ArmyDB>() is { NextEvent: null, BattleId: < 0, AssaultId: < 0, ReadyAt: null, Aboard: false } && (ColonyAssaults.Target(entity, system.StarSysDateTime) != null || Meetings(entity, system.StarSysDateTime).Any() || Garrisons.Sallies(entity, system.StarSysDateTime).Any()))
                    Plan(entity, system.StarSysDateTime);
            }
    }

    /// <summary>The time has come that was planned for an army: it meets somebody, it is there, or it goes into a hostile colony.</summary>
    internal static void Happens(Entity entity, DateTime at)
    {
        if (!entity.IsValid || !entity.TryGetDataBlob<ArmyDB>(out var army) || army.NextEvent != at)
            return;
        var rules = RulesOf(entity.Manager.Game);
        var body = BodyOf(entity);
        if (army.ReadyAt != null)
        {
            army.ReadyAt = null;
            army.RouteStarted = at;
            var goal = army.GoesOnTo;
            army.GoesOnTo = null;
            if (goal is { } to && Order(entity, to, at) is { } refusal)
            {
                SeaTransports.Tell(entity, at, $"{entity.Need<NameDB>().DefaultName} is ready, but cannot set out. {refusal}");
                goal = null;
            }
            if (goal == null)
                Reinforcements.GoesOn(entity, at);
            return;
        }
        // Whoever it met may have turned away since: then it goes on, with a new plan.
        if (Meetings(entity, at).Where(m => m.At <= at).Select(m => m.What).FirstOrDefault() is { } met)
        {
            army.NextEvent = null;
            // An army that is about to land is put ashore, and fights there.
            (entity, met) = (SeaTransports.Fighter(entity, met, at), SeaTransports.Fighter(met, entity, at));
            if (met.TryGetDataBlob<GroundBattleDB>(out var battle))
                Enter(entity, met, SideOf(entity.Manager.Game, battle, entity.FactionOwnerID)!.Value, at);
            else
                Contact(entity, met, at);
            return;
        }
        if (ColonyAssaults.Target(entity, at) is { } colony)
        {
            army.NextEvent = null;
            ColonyAssaults.Begin(colony, entity, at);
            return;
        }
        if (Garrisons.Sallies(entity, at).Where(s => s.At <= at).ToList() is { Count: > 0 } sallies)
        {
            foreach (var (_, who, from, to) in sallies.DistinctBy(s => s.Who.Id))
                Garrisons.Sally(who, from, to, at);
            // One that has gone out itself has its plan.
            if (army.SallyFromId < 0 || army.NextEvent == at)
                Plan(entity, at);
            return;
        }
        if (Reinforcements.Arrives(entity, at))
            return;
        if (army.Marching && army.ArrivesAt(rules, RadiusM(body)) <= at)
        {
            GroundFuel.Settle(army, at, body);
            army.StandAt(army.Route[^1], at);
            if (army.Posture == ArmyPosture.Withdraw)
                army.Posture = ArmyPosture.Defend;
            if (GroundFuel.ColonyAt(entity, at) is { } depot)
                GroundFuel.Restock(army, depot);
            if (Garrisons.GoesOn(entity, at))
                return;
        }
        else if (GroundFuel.RunsDry(army, body) <= at)
        {
            GroundFuel.Settle(army, at, body);
            GroundFuel.ChangePace(army, at, body);
        }
        Reinforcements.GoesOn(entity, at);
    }

    // ----- battles -----

    /// <summary>
    /// Has two armies meet at a time that is past already, for a start in the middle of a war. What would have happened since then happens
    /// now, in its order.
    /// </summary>
    internal static Entity HaveMet(Entity a, Entity b, DateTime at)
    {
        var manager = a.Manager;
        var battle = Contact(a, b, at);
        while (battle.IsValid && battle.Need<GroundBattleDB>().NextEvent is { } then && then <= manager.StarSysDateTime)
            Goes(battle, then);
        RefreshPositions(manager, manager.StarSysDateTime);
        return battle;
    }

    /// <summary>Two hostile armies meet: a battle begins where one of them stood, or half-way between two that marched.</summary>
    static Entity Contact(Entity a, Entity b, DateTime at)
    {
        var game = a.Manager.Game;
        var rules = RulesOf(game);
        var body = BodyOf(a);
        double radius = RadiusM(body);
        // The one that came is the first side. When both did, or neither, it is the one raised last: whose event of this second runs first is chance.
        bool aCame = a.Need<ArmyDB>().Marching, bCame = b.Need<ArmyDB>().Marching;
        var (first, second) = (aCame == bCame ? a.Id > b.Id : aCame) ? (a, b) : (b, a);
        var there = second.Need<ArmyDB>();
        var site = there.PlaceAt(at, rules, radius);
        if (there.Marching || !first.Need<ArmyDB>().Marching)
            site = LandRoutes.Between(first.Need<ArmyDB>().PlaceAt(at, rules, radius), site, 0.5);
        // A landing under fire: at the shore that the flotilla makes for.
        var lands = SeaTransports.LandsAgainst(a, b, at) ? a : SeaTransports.LandsAgainst(b, a, at) ? b : null;
        if (lands != null)
            site = SeaTransports.GoalOf(lands)!.Value;

        ulong seed = SeedTree.Derive(SeedTree.Root(game.Settings.MasterSeed), "ground-battle", at.Ticks);
        seed = SeedTree.Derive(SeedTree.Derive(seed, "latitude", BitConverter.DoubleToInt64Bits(site.LatitudeDeg)), "longitude", BitConverter.DoubleToInt64Bits(site.LongitudeDeg));
        // The ground hangs on the place alone, so that a later battle there finds it again. The seed is for the fighting. A landing is fought on the coast.
        double? seaDeg = lands == null ? null : SeaTransports.SeaDeg(lands, site);
        // Both ways are known before either is placed, and the type of the battle before anything changes.
        var (firstWay, secondWay) = (WayOf(first, site, at), WayOf(second, site, at));
        var (firstDeg, secondDeg, overtaken) = WaysIn(first, second, firstWay, secondWay, site, at);
        var kind = BattleTypes.Of(StartOf(first, second, overtaken, lands != null, site, at));
        int? caught = kind.Type == GroundBattleType.Pursuit ? CaughtOf(first, second, overtaken) : null;
        if (caught is { } side)
        {
            // The pursuer keeps the way it came, and the one that was caught leaves on the other side.
            double pursuerDeg = (side == 0 ? secondWay : firstWay).Deg ?? 180;
            (firstDeg, secondDeg) = side == 0 ? (pursuerDeg + 180, pursuerDeg) : (pursuerDeg, pursuerDeg + 180);
        }
        // At a colony with a saved layout it is fought on the colony's own ground, buildings and roads; a landing or a pursuit keeps its own field.
        var colony = lands != null || caught != null ? null : body.Manager.GetAllEntitiesWithDataBlob<ColonyInfoDB>().Where(c => !Pulsar4X.Ships.Stations.IsStation(c))
            .Where(c => c.IsValid && c.TryGetDataBlob<ColonyInfoDB>(out var info) && info.PlanetEntity == body)
            .Select(c => (Colony: c, Km: SiteOf(c) is { } place ? LandRoutes.DistanceKm(site, place, radius) : double.PositiveInfinity))
            .Where(c => c.Km <= rules.ColonyReachKm).OrderBy(c => c.Km).ThenBy(c => c.Colony.Id).Select(c => c.Colony).FirstOrDefault();
        var terrain = (colony == null ? null : BattleTerrain.AtColony(colony, BodySurfaces.SurfaceFor(body), game.GroundCombat.Rules.Clash!))
            ?? BattleTerrain.Generate(BodySurfaces.SurfaceFor(body), site.LatitudeDeg, site.LongitudeDeg, game.GroundCombat.Rules.Clash!, seaDeg,
            caught == null ? null : Math.Max(rules.Types.PursuitFieldM, 3 * rules.LeastDeploymentGapM));
        string FactionName(Entity army) => game.Factions[army.FactionOwnerID].Need<NameDB>().DefaultName;
        var db = new GroundBattleDB
        {
            Site = site, Factions = new[] { first.FactionOwnerID, second.FactionOwnerID },
            Battle = new GroundBattle
            {
                Type = kind.Type, CaughtSide = caught,
                Seed = seed, AirDensityKgM3 = EntryAir.Of(body)?.SurfaceDensityKgM3 ?? 0, OxygenKPa = InteriorAtmosphere.Of(body, game.StartingGameData).OxygenKPa, Terrain = terrain, ObjectiveM = terrain.CrestM,
                SideNames = new[] { FactionName(first), FactionName(second) }, WindowOpens = at, Landing = seaDeg is { } sea ? new BattleLanding(lands == first ? 0 : 1, sea) : null,
            },
        };
        var battle = Entity.Create(Game.NeutralFactionId);
        body.Manager.AddEntity(battle, new List<BaseDataBlob>
        {
            new NameDB($"Battle at {site.LatitudeDeg:0.0}, {site.LongitudeDeg:0.0}"), db,
            new PositionDB(ColonySites.UpAt(body, site.LatitudeDeg, site.LongitudeDeg, at) * radius, body),
        });
        db.Battle.Notes.Add(new BattleNote(at, $"{kind.Name}. {kind.Goal}"));
        Enter(first, battle, 0, at, fromDeg: firstDeg);
        Enter(second, battle, 1, at, fromDeg: secondDeg);
        Tell(battle, at, $"{first.Need<NameDB>().DefaultName} of {db.Battle.SideNames[0]} has met {second.Need<NameDB>().DefaultName} of {db.Battle.SideNames[1]}: a battle begins. {kind.Name}: {kind.Goal}");
        db.NextEvent = at;
        Goes(battle, at);
        foreach (var (other, _) in FreeArmies(body).ToList())
            Plan(other, at);
        return battle;
    }

    /// <summary>What decides the type of a battle that two armies begin (<see cref="BattleTypes"/>).</summary>
    static BattleStart StartOf(Entity first, Entity second, int? overtaken, bool landing, RoutePoint site, DateTime at)
    {
        var game = first.Manager.Game;
        var rules = RulesOf(game);
        var body = BodyOf(first);
        double radius = RadiusM(body);
        var armies = new[] { first.Need<ArmyDB>(), second.Need<ArmyDB>() };
        return new BattleStart(landing,
            first.Manager.GetAllEntitiesWithDataBlob<ColonyInfoDB>().Any(c => c.IsValid && c.Need<ColonyInfoDB>().PlanetEntity == body && SiteOf(c) is { } colony
                && LandRoutes.DistanceKm(site, colony, radius) <= rules.Types.NearColonyKm),
            armies.Any(a => a.Crossing != null || SeaTransports.IsFlotilla(a.Groups, game.StartingGameData)),
            armies.Any(a => DugInOf(a, rules, at) >= rules.Types.DugInLevel),
            CaughtOf(first, second, overtaken));
    }

    /// <summary>
    /// Which of two armies the other one has caught: the one that has orders to withdraw, when the other comes after it or has orders to attack, or the one that was overtaken on the march. When
    /// both withdraw nobody goes after anybody.
    /// </summary>
    static int? CaughtOf(Entity first, Entity second, int? overtaken)
    {
        ArmyDB a = first.Need<ArmyDB>(), b = second.Need<ArmyDB>();
        bool aLeaves = a.Posture == ArmyPosture.Withdraw, bLeaves = b.Posture == ArmyPosture.Withdraw;
        static bool ComesAfter(ArmyDB army) => army.Marching || army.Posture == ArmyPosture.Attack;
        return aLeaves && bLeaves ? null : aLeaves ? ComesAfter(b) ? 0 : null : bLeaves ? ComesAfter(a) ? 1 : null : overtaken;
    }

    /// <summary>How far an army that stood on the defence has dug in by now.</summary>
    static double DugInOf(ArmyDB army, GroundBattleRulesBlueprint rules, DateTime at)
        => army.Marching || army.Posture != ArmyPosture.Defend ? 0 : rules.DugInByMorning * Math.Min(1, (at - army.RouteStarted).TotalHours / rules.HoursToDigIn);

    /// <summary>
    /// Which way an army comes to a battle: the way it marched, or for one that stood there, where its home is, which it has behind it. Null when it has no road there. This
    /// also finds that road, by which it goes home when it is beaten.
    /// </summary>
    static (double? Deg, bool Marched) WayOf(Entity entity, RoutePoint site, DateTime at)
    {
        var army = entity.Need<ArmyDB>();
        var game = entity.Manager.Game;
        var rules = RulesOf(game);
        var body = BodyOf(entity);
        double radius = RadiusM(body);
        army.RoadFromHome = ArmyHomes.HomeOf(entity) is { } home && SiteOf(home) is { } homeSite
            ? LandRoutes.Find(BodySurfaces.SurfaceFor(body), homeSite, site, game.GroundCombat.Rules, GroundTransports.GoesOver(army.Groups, game.StartingGameData, rules)) : null;
        double marchedKm = army.MarchedKm(at, rules);
        if (army.Marching && marchedKm > rules.ContactKm)
            return (LandRoutes.DirectionDeg(site, LandRoutes.At(army.Route, Math.Max(0, marchedKm - 5 * rules.ContactKm), radius)), true);
        return (army.RoadFromHome is { } road && LandRoutes.LengthKm(road, radius) > rules.ContactKm ? LandRoutes.DirectionDeg(site, road[^2]) : null, false);
    }

    static double CosDeg(double deg) => Math.Cos(deg * Math.PI / 180);

    /// <summary>One that stood there keeps its own way in, unless the enemy comes from there or it has none: then the opposite one.</summary>
    static double Against(double? ownDeg, double enemyDeg) => ownDeg is { } own && CosDeg(own - enemyDeg) <= 0 ? own : enemyDeg + 180;

    /// <summary>
    /// Which ways two armies come to the battle that they begin. Two that marched much the same way do not share an edge of the map: when one has caught the other from behind, the
    /// one ahead gets the opposite edge, and when their ways met at an angle, the one ahead turns until it is square to the other.
    /// </summary>
    /// <returns>With it the side that was caught from behind, if one was.</returns>
    static (double First, double Second, int? Overtaken) WaysIn(Entity first, Entity second, (double? Deg, bool Marched) a, (double? Deg, bool Marched) b, RoutePoint site, DateTime at)
    {
        if (!a.Marched && b.Marched)
            return (Against(a.Deg, b.Deg!.Value), b.Deg.Value, null);
        double aDeg = a.Deg ?? 180;
        if (!b.Marched)
            return (aDeg, Against(b.Deg, aDeg), null);
        double bDeg = b.Deg!.Value, turn = Math.IEEERemainder(bDeg - aDeg, 360);
        if (Math.Abs(turn) >= 90)
            return (aDeg, bDeg, null);

        // How far each is back along the way that they came. When they are level the slower one counts as ahead.
        var rules = RulesOf(first.Manager.Game);
        double radius = RadiusM(BodyOf(first));
        double BackKm(Entity army)
        {
            var place = army.Need<ArmyDB>().PlaceAt(at, rules, radius);
            return LandRoutes.DistanceKm(site, place, radius) * CosDeg(LandRoutes.DirectionDeg(site, place) - (aDeg + turn / 2));
        }
        double further = BackKm(first) - BackKm(second);
        bool firstBehind = Math.Abs(further) > rules.ContactKm / 10 ? further > 0 : first.Need<ArmyDB>().Pace(rules) >= second.Need<ArmyDB>().Pace(rules);
        bool overtaken = Math.Abs(turn) <= rules.Types.OvertakenWithinDeg;
        double apart = overtaken ? 180 : Math.Sign(turn) * 90;
        return firstBehind ? (aDeg, aDeg + apart, overtaken ? 1 : null) : (bDeg - apart, bDeg, overtaken ? 0 : null);
    }

    /// <summary>An army comes to a battle, from the way it marched, or another one when that is too near to the enemy (<see cref="GroundBattle.Join"/>).</summary>
    /// <param name="carriedBy">For one that is aboard a flotilla which lands it there, the number of that in the battle.</param>
    /// <param name="fromDeg">The way it comes when that is settled already (<see cref="WaysIn"/>).</param>
    static void Enter(Entity entity, Entity battle, int side, DateTime at, int carriedBy = 0, double? fromDeg = null)
    {
        var army = entity.Need<ArmyDB>();
        var db = battle.Need<GroundBattleDB>();
        var game = entity.Manager.Game;
        var rules = RulesOf(game);
        var body = BodyOf(entity);
        double radius = RadiusM(body);

        if (fromDeg is not { } comesFrom)
        {
            var way = WayOf(entity, db.Site, at);
            double? enemy = db.Battle.Present(1 - side).Select(a => (double?)a.FromDeg).FirstOrDefault();
            comesFrom = way.Marched || enemy == null ? way.Deg ?? 180 : Against(way.Deg, enemy.Value);
        }
        GroundFuel.Settle(army, at, body);
        var goes = Garrisons.TakesPositions(entity, at);
        // The positions round a colony are there already, and get better with time.
        double dugIn = army.OutsideOf < 0 ? DugInOf(army, rules, at)
            : rules.OuterDefence.DugIn[0] + (rules.OuterDefence.DugIn[1] - rules.OuterDefence.DugIn[0]) * Math.Min(1, (at - army.RouteStarted).TotalHours / rules.HoursToDigIn);
        Entity? cargo = null;
        if (db.Battle.Landing is { } landing)
        {
            if (side == landing.Side)
            {
                // Whoever comes with the landing comes from the sea.
                if (carriedBy > 0 || SeaTransports.IsLanding(entity, at))
                    (comesFrom, dugIn) = (landing.SeaDeg, 0);
                if (carriedBy == 0 && SeaTransports.IsLanding(entity, at))
                    cargo = SeaTransports.CargoOf(entity);
            }
            else
            {
                comesFrom = Against(comesFrom, landing.SeaDeg);
                // Those who were here first have had time to dig in along the shore, also to attack whoever lands.
                if (!army.Marching && army.Posture != ArmyPosture.Withdraw)
                    dugIn = rules.ShoreDugIn[0] + (rules.ShoreDugIn[1] - rules.ShoreDugIn[0]) * Math.Min(1, (at - army.RouteStarted).TotalHours / rules.HoursToDigIn);
            }
        }

        var joined = db.Battle.Join(game.GroundCombat.Runner, side, entity.Need<NameDB>().DefaultName, goes.Select(g => g.Equipped(game, entity.FactionOwnerID)).ToList(), army.Posture, comesFrom, at,
            dugIn, entity.Id, flotilla: cargo != null, carriedBy: carriedBy);
        // Soldiers inside whose vehicles are out there find them by the number that those have now.
        army.HeldInside = army.HeldInside.Select(g => goes.FindIndex(o => o.Id == g.Id) is >= 0 and var i ? g with { Id = joined.Groups[i].Id } : g).ToList();
        // One that is attacked at its colony goes back there when it has won, as after a sally.
        if (army.SallyFromId < 0 && Garrisons.ColonyOf(entity, at) is { } from)
            army.SallyFromId = from.Id;
        // One that is to join another army goes after that when it has won.
        army.GoesOnTo = army.Marching && carriedBy == 0 && army.ReinforcesId < 0 && army.SallyFromId < 0 ? army.Route[^1] : null;
        army.Groups = new();
        army.BattleId = battle.Id;
        army.NumberInBattle = joined.Number;
        army.StandAt(db.Site, at);
        army.NextEvent = null;
        if (cargo != null)
        {
            SeaTransports.GoesInUnderFire(cargo, entity, at);
            Enter(cargo, battle, side, at, joined.Number);
        }
        else if (carriedBy == 0)
            SeaTransports.GoesOn(entity, at);
    }

    /// <summary>
    /// Before a night in a battle: one near a colony of its faction is filled up from the stock there, as on the map (<see cref="GroundFuel.ColonyAt(Entity, DateTime)"/>). All others have what they carry. Vehicles that
    /// bring supplies to an army in a battle would unload here.
    /// </summary>
    static void FillUp(Entity entity, BattleArmy army, DateTime at)
    {
        var colony = GroundFuel.ColonyAt(entity, at);
        var own = army.Groups.Where(g => !g.Surrendered).ToList();
        army.SuppliedBy = colony?.GetDefaultName();
        army.FedByColony = colony != null && GroundRations.Feeds(colony, own.Sum(g => GroundRations.PeopleIn(g, colony.Manager.Game.StartingGameData)) * GroundRations.KgPerPersonPerDay);
        if (colony != null)
            army.Groups = GroundFuel.Restock(own, colony).Concat(army.Groups.Where(g => g.Surrendered)).ToList();
    }

    /// <summary>A battle's window opens or closes, or a battle that is long over is forgotten.</summary>
    internal static void Goes(Entity entity, DateTime at)
    {
        if (!entity.IsValid || !entity.TryGetDataBlob<GroundBattleDB>(out var db) || db.NextEvent != at)
            return;
        var battle = db.Battle;
        if (battle.Over)
        {
            entity.Destroy();
            return;
        }
        var game = entity.Manager.Game;
        var rules = RulesOf(game);
        var service = game.GroundCombat;
        service.Restore(battle);
        foreach (var army in battle.Armies.Where(a => !a.Gone))
            if (ArmyOf(army, entity) is { } its)
            {
                army.Homeless = ArmyHomes.MustSurrender(its, at);
                // A day has gone by since the last clash.
                if (!battle.WindowOpen && battle.ClashIndex > 0)
                {
                    army.Groups = ArmyHomes.Desert(its, army.Groups, rules.HoursBetweenClashes / 24, at);
                    FillUp(its, army, at);
                }
            }
        if (battle.WindowOpen)
        {
            var report = battle.CloseWindow(service.Runner);
            Airfields.BringHome(entity, report, at);
            int Lost(ClashSideResult side) => side.End.Sum(g => g.CountWithAny(GroundCondition.Out)) - side.Start.Sum(g => g.CountWithAny(GroundCondition.Out));
            Tell(entity, at, $"Clash {report.ClashIndex + 1} of the {entity.Need<NameDB>().DefaultName}: "
                + string.Join(", ", report.Sides.Select((s, side) => $"{s.Name} lost {Lost(s)} people and vehicles"
                    + (GroundArmyUpkeep.SoldiersIn(s.End.Where(g => g.Surrendered), game.StartingGameData) is > 0 and var gave ? $" and {gave} people who surrendered" : "")
                    + (report.Air.Where(a => a.Side == side).Sum(a => a.Lost) is > 0 and var aircraft ? $" and {aircraft} aircraft" : ""))) + ".");
        }
        else
        {
            if (!battle.HasObjective && game.Settings.FactionAiEnabled)
                foreach (var army in battle.Armies.Where(a => !a.Gone && !a.Leaving).OrderByDescending(a => a.Caught))
                    if (ArmyOf(army, entity) is { } its && NpcGroundCombatAi.IsNpcGroundFaction(game, game.Factions[its.FactionOwnerID]))
                        NpcGroundCombatAi.OrdersInTheOpen(battle, army, service.Runner, at);
            battle.OpenWindow(service.Runner);
            if (battle.WindowOpen)
                Airfields.SendTo(entity, at);
        }

        foreach (var army in battle.Armies.Where(a => a.CarriedBy == 0))
            if (ArmyOf(army, entity) is { } its && its.Need<ArmyDB>().Aboard)
                SeaTransports.IsAshore(its, at);
        foreach (var army in battle.Armies)
            if ((battle.Over || army.Gone) && ArmyOf(army, entity) is { } its)
                Leaves(its, army, stays: battle.Over && !army.Gone && battle.Winner == army.Side, at);
        if (battle.Over)
        {
            for (int side = 0; side < 2; side++)
                SalvageFactionDB.TakePrisoners(game, db.Factions[1 - side], db.Factions[side], battle.Prisoners(side, service.Runner));
            Tell(entity, at, battle.Notes[^1].Text);
            // The way into a colony is free, or barred again, for whoever stands before it.
            foreach (var (army, _) in FreeArmies(BodyOf(entity)).ToList())
                Plan(army, at);
        }
        db.NextEvent = battle.Over ? at.AddDays(rules.DaysLogIsKept) : battle.WindowOpen ? battle.WindowCloses(service.Runner) : battle.WindowOpens;
        // Past only in HaveMet, which goes on by itself.
        if (db.NextEvent > entity.Manager.StarSysDateTime)
            entity.Manager.ManagerSubpulses.AddEntityInterupt(db.NextEvent.Value, nameof(GroundBattleProcessor), entity);
    }

    /// <summary>The entity of an army that is still in a battle.</summary>
    static Entity? ArmyOf(BattleArmy army, Entity battle)
        => battle.Manager.TryGetEntityById(army.EntityId, out var entity) && entity.TryGetDataBlob<ArmyDB>(out var db) && db.BattleId == battle.Id && db.NumberInBattle == army.Number
            ? entity : null;

    /// <summary>An army has done with a battle. The victor goes on to where it was going; everybody else goes home, and one that has none stays where it is, or was taken prisoner there.</summary>
    static void Leaves(Entity entity, BattleArmy was, bool stays, DateTime at)
    {
        var game = entity.Manager.Game;
        var army = entity.Need<ArmyDB>();
        var battle = entity.Manager.TryGetEntityById(army.BattleId, out var place) ? place.Need<GroundBattleDB>().Battle : null;
        army.BattleId = -1;
        army.Groups = battle!.TakeHome(was, game.GroundCombat.Runner);
        if (army.HeldInside.Count > 0)
            (army.Groups, army.HeldInside) = (Garrisons.Together(army.Groups, army.HeldInside), new());
        if (army.Aboard)
        {
            SeaTransports.StaysAboard(entity, at);
            return;
        }
        SeaTransports.CargoAfterBattle(entity, at);
        // Sandworms go back under the sand, won or lost, and nobody meets them again.
        if (army.Groups.All(g => g.IsSandworm(game.GroundCombat.Runner)))
        {
            SeaTransports.GivesUp(entity, at);
            entity.Destroy();
            return;
        }
        if (Garrisons.ComesIn(entity, held: stays || battle.Over && !was.Gone && battle.Winner == null, at))
        {
            Reinforcements.GoesOn(entity, at);
            return;
        }
        if (!stays)
        {
            army.NoContactBefore = at.AddHours(RulesOf(game).HoursToBreakAway);
            army.Posture = ArmyPosture.Withdraw;
            (army.ReinforcesId, army.SallyFromId) = (-1, -1);
        }
        var road = army.RoadFromHome;
        army.RoadFromHome = null;
        army.RouteStarted = at;
        var next = SeaTransports.GoalOf(entity) ?? army.GoesOnTo;
        if (!stays)
        {
            SeaTransports.GivesUp(entity, at);
            bool homeless = ArmyHomes.Look(entity, at);
            // The road that it came by, if that still leads to its home.
            var back = road != null && ArmyHomes.HomeOf(entity) is { } home && SiteOf(home) == road[0] ? Enumerable.Reverse(road).ToList() : SeaTransports.WayHome(entity, at) ?? ArmyHomes.Nearest(entity, at)?.Way;
            if (back != null)
                SetOut(army, back, at, BodyOf(entity));
            else if (homeless)
                army.Posture = ArmyPosture.Defend;
        }
        else if (Garrisons.GoesOn(entity, at))
            return;
        else if (next is { } goal)
        {
            if (March(entity, goal, at))
                return;
            var end = army.Crossing is { Ashore.Count: > 0 } way ? way.Ashore[^1] : goal;
            SeaTransports.GivesUp(entity, at);
            if (Order(entity, end, at) == null)
                return;
        }
        Reinforcements.GoesOn(entity, at);
    }

    static void Tell(Entity battle, DateTime at, string what)
    {
        var db = battle.Need<GroundBattleDB>();
        battle.Manager.Game.Events.Publish(Event.Create(EventType.GroundBattle, at, what, db.Factions[0], battle.Manager.ManagerID, battle.Id,
            db.Factions.ToList(), db.Factions[1]));
    }
}

/// <summary>Runs at the second that was worked out for an army (<see cref="ArmyDB.NextEvent"/>).</summary>
public class GroundArmyProcessor : IInstanceProcessor
{
    internal override void ProcessEntity(Entity entity, DateTime atDateTime) => GroundArmies.Happens(entity, atDateTime);
}

/// <summary>Runs when a window of a ground battle opens or closes (<see cref="GroundBattleDB.NextEvent"/>).</summary>
public class GroundBattleProcessor : IInstanceProcessor
{
    internal override void ProcessEntity(Entity entity, DateTime atDateTime) => GroundArmies.Goes(entity, atDateTime);
}
