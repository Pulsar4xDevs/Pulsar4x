using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Factions.Ai;
using Pulsar4X.Galaxy;
using Pulsar4X.Logistics;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Thrumbrood;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// Same-body NPC ground-combat AI:
/// - Budget-gated peacetime standing garrisons (only when the colony has a Ground Training Base and can comfortably afford it).
/// - Fast threat checks on Hostile reciprocation or hostile armies/drops on an NPC body (daily at war, weekly in peace).
/// - Defends colonies by default; sallies out to intercept an incoming hostile army only when clearly stronger (>= 1.25x).
/// - Reinforces threatened sister colonies and counter-attacks to retake recently lost colonies on the same body.
/// - Forms and sends offensive armies against land-reachable enemy colonies on the same body when at war.
/// - Such an army is raised with troop carriers for all its riflemen, and with supply and fuel trucks, when the colony can pay for them: on foot it makes 35 km a day.
/// - Sends an army over the sea to an enemy colony that no land leads to, one at a time, and raises the transport flotilla for it when there is none with room.
/// </summary>
public static class NpcGroundCombatAi
{
    public const double SallyStrengthRatio = 1.25;
    public const double ThreatRadiusKm = 300.0;
    public const double MarchingCloseThreatKm = 150.0;
    public static readonly TimeSpan WarCheckInterval = TimeSpan.FromDays(1);
    public static readonly TimeSpan PeaceCheckInterval = TimeSpan.FromDays(7);
    public const decimal PeacetimeSurplusShare = 0.15m;
    public const int MaxPeacetimeGarrisonSoldiers = 120;
    public const int MinGarrisonSoldiers = 30;
    public const double SameGoalToleranceKm = 25.0;

    /// <summary>So many armies of a faction are on their way over the seas of one body at once.</summary>
    public const int MaxSeaCrossingsPerBody = 1;
    /// <summary>So many transport flotillas a faction has on one body, those that muster, sail and fight among them.</summary>
    public const int MaxTransportFlotillasPerBody = 2;
    /// <summary>So many landing ship squads make up one flotilla, at the least when the colony can pay for them, and at the most: 240 seats and 320 t.</summary>
    public const int UsualSquadsPerFlotilla = 2, MaxSquadsPerFlotilla = 4;
    /// <summary>An army goes over the sea only against armies that it is this much stronger than: it cannot go back by itself.</summary>
    public const double SeaInvasionStrengthRatio = 1.25;
    /// <summary>An army looks for a way over the sea to so many colonies in one check, the nearest first.</summary>
    public const int SeaTargetsPerCheck = 3;
    const string TransportGroup = "landing-ship-squad", CarrierGroup = "troop-carrier-squad", SupplyGroup = "supply-column", FuelGroup = "fuel-column";

    /// <summary>Estimates an army's relative combat strength from living personnel and kit tonnage.</summary>
    public static double EstimateStrength(IEnumerable<GroupState> groups, ModDataStore data)
    {
        double score = 0;
        foreach (var g in groups)
        {
            foreach (var m in g.Members)
            {
                if ((m.Condition & GroundCondition.Out) != 0 || m.Count <= 0)
                    continue;
                if (!data.GroundDesigns.TryGetValue(m.DesignId, out var design))
                    continue;
                int peoplePerUnit = design.Species != ""
                    ? 1
                    : design.GearIn(data).Count(c => c.Kind == GroundComponentKind.Crew);
                double kitTonnes = design.PartsIn(data).Where(c => c.Kind != GroundComponentKind.Crew).Sum(c => c.MassKg) / 1000.0;
                score += m.Count * (peoplePerUnit + 0.5 * kitTonnes);
            }
        }
        return score;
    }

    public static bool IsNpcGroundFaction(Game game, Entity faction)
    {
        if (!faction.IsValid || faction.Id == game.LocalHumanFactionId || faction.Id == game.GameMasterFaction?.Id
            || faction.Id == Game.NeutralFactionId || faction.HasDataBlob<ThrumbroodFactionDB>())
            return false;
        return faction.TryGetDataBlob<FactionInfoDB>(out var info) && (info.AutoHires || info.NpcEconomy);
    }

    /// <summary>Triggers an immediate ground-combat AI pass for <paramref name="faction"/>.</summary>
    public static void OnThreatDetected(Game game, Entity faction, DateTime now)
    {
        if (!IsNpcGroundFaction(game, faction))
            return;
        if (faction.TryGetDataBlob<FactionInfoDB>(out var info))
            info.NextGroundAiCheck = now;
        RunFaction(game, faction, now);
    }

    /// <summary>Lightweight per-step hook called from <see cref="FactionAi.Tick"/>.</summary>
    public static void Tick(Game game, DateTime now)
    {
        if (game == null || !game.Settings.FactionAiEnabled || game.GroundCombat.Rules.Battle == null)
            return;

        foreach (int id in game.Factions.Keys.OrderBy(k => k).ToList())
        {
            if (!game.Factions.TryGetValue(id, out var faction) || !IsNpcGroundFaction(game, faction))
                continue;
            var info = faction.Need<FactionInfoDB>();
            if (!info.NextGroundAiCheck.HasValue)
                info.NextGroundAiCheck = new DateTime(now.Year, now.Month, now.Day, 0, 0, 0, now.Kind).AddDays(14);
            bool urgent = HasUncheckedBodyThreat(game, faction, info, now);
            if (!urgent && now < info.NextGroundAiCheck.Value)
                continue;
            RunFaction(game, faction, now);
        }
    }

    static bool HasUncheckedBodyThreat(Game game, Entity faction, FactionInfoDB info, DateTime now)
    {
        // Don't thrash more than once an hour on ongoing threats.
        if (info.LastGroundAiCheck.HasValue && (now - info.LastGroundAiCheck.Value) < TimeSpan.FromHours(1))
            return false;
        var npcBodies = info.Colonies
            .Where(c => c != null && c.IsValid && c.TryGetDataBlob<ColonyInfoDB>(out _))
            .Select(c => c.Need<ColonyInfoDB>().PlanetEntity)
            .Where(b => b != null && b.IsValid)
            .ToHashSet();
        if (npcBodies.Count == 0)
            return false;

        var rules = game.GroundCombat.Rules.Battle;
        if (rules == null)
            return false;
        foreach (var body in npcBodies)
        {
            var mgr = body.Manager;
            if (mgr == null) continue;
            double radiusM = GroundArmies.RadiusM(body);
            var myBodySites = info.Colonies
                .Where(c => c != null && c.IsValid && c.Need<ColonyInfoDB>().PlanetEntity == body)
                .Select(GroundArmies.SiteOf)
                .Where(s => s.HasValue)
                .Select(s => s!.Value)
                .ToList();
            foreach (var (armyEnt, armyDb) in GroundArmies.FreeArmies(body))
                if (GroundArmies.Hostile(game, faction.Id, armyEnt.FactionOwnerID)
                    && myBodySites.Any(site => IsTargetingOrNear(armyDb, site, rules, radiusM, now)))
                    return true;
            foreach (var pf in mgr.GetAllEntitiesWithDataBlob<PlanetfallDB>())
                if (pf.IsValid && pf.Need<PlanetfallDB>().BodyId == body.Id && GroundArmies.Hostile(game, faction.Id, pf.FactionOwnerID))
                    return true;
        }
        return false;
    }

    /// <summary>Runs one ground-combat AI pass for <paramref name="faction"/>.</summary>
    public static void RunFaction(Game game, Entity faction, DateTime now)
    {
        if (game.GroundCombat.Rules.Battle is not { } rules || !faction.TryGetDataBlob<FactionInfoDB>(out var info))
            return;

        info.LastGroundAiCheck = now;
        bool atWarOnAnyBody = false;

        // Collect all bodies where this faction has a colony or a free army.
        var myColonies = info.Colonies
            .Where(c => c != null && c.IsValid && GroundArmies.SiteOf(c) != null)
            .OrderBy(c => c.Id)
            .ToList();
        var bodies = new HashSet<Entity>();
        foreach (var c in myColonies)
            if (c.Need<ColonyInfoDB>().PlanetEntity is { IsValid: true } b)
                bodies.Add(b);
        foreach (var sys in game.Systems)
            foreach (var a in sys.GetAllEntitiesWithDataBlob<ArmyDB>())
                if (a.IsValid && a.FactionOwnerID == faction.Id && GroundArmies.BodyOf(a) is { IsValid: true } b)
                    bodies.Add(b);

        foreach (var body in bodies.OrderBy(b => b.Id))
        {
            bool bodyAtWar = RunBody(game, faction, info, body, myColonies.Where(c => c.Need<ColonyInfoDB>().PlanetEntity == body).ToList(), rules, now);
            atWarOnAnyBody |= bodyAtWar;
        }

        var dayStart = new DateTime(now.Year, now.Month, now.Day, 0, 0, 0, now.Kind);
        info.NextGroundAiCheck = dayStart + (atWarOnAnyBody ? WarCheckInterval : PeaceCheckInterval);
    }

    static bool RunBody(Game game, Entity faction, FactionInfoDB info, Entity body, List<Entity> myColonies, GroundBattleRulesBlueprint rules, DateTime now)
    {
        var manager = body.Manager;
        if (manager == null)
            return false;
        double radiusM = GroundArmies.RadiusM(body);
        var data = game.StartingGameData;

        var allBodyColonies = manager.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
            .Where(c => c.IsValid && c.Need<ColonyInfoDB>().PlanetEntity == body && GroundArmies.SiteOf(c) != null)
            .OrderBy(c => c.Id)
            .ToList();

        var hostileColonies = allBodyColonies
            .Where(c => c.FactionOwnerID != faction.Id && IsExplicitlyHostile(info, c.FactionOwnerID))
            .ToList();

        var lostColonies = hostileColonies
            .Where(c => c.TryGetDataBlob<ColonyOccupationDB>(out var occ) && occ.FormerOwnerId == faction.Id)
            .ToList();

        var freeArmies = GroundArmies.FreeArmies(body).ToList();
        // One that is on its way over the sea, and the flotilla that takes it, are left to finish that.
        static bool Crosses(ArmyDB army) => army.Crossing != null || army.ServesId >= 0;
        // Flotillas are there to carry armies, not to defend or attack colonies.
        List<(Entity Entity, ArmyDB Army)> MyFree() => GroundArmies.FreeArmies(body)
            .Where(a => a.Entity.FactionOwnerID == faction.Id && !Crosses(a.Army) && !SeaTransports.IsFlotilla(a.Army.Groups, data)).ToList();
        TendFlotillas(faction, body, myColonies, now);
        var myFree = MyFree();
        var hostileFree = freeArmies.Where(a => GroundArmies.Hostile(game, faction.Id, a.Entity.FactionOwnerID)).ToList();

        bool atWar = hostileFree.Count > 0 || hostileColonies.Count > 0;

        bool anyColonyThreatened = myColonies.Any(c => hostileFree.Any(h => IsTargetingOrNear(h.Army, GroundArmies.SiteOf(c)!.Value, rules, radiusM, now)));

        // 0. A flotilla for the army that would cross the sea, before the garrisons take all trained soldiers.
        if (hostileColonies.Count > 0 && !anyColonyThreatened)
            RaiseFlotillaIfNeeded(game, faction, body, myColonies, SpareForSea(myFree, hostileFree.Count > 0, myColonies.Count, data), hostileColonies, hostileFree, rules, now);

        // 1. Raising pass: peacetime budget-gated garrisons or wartime reinforcements/offence.
        foreach (var colony in myColonies)
        {
            if (!GroundTraining.HasBase(colony))
                continue;
            var site = GroundArmies.SiteOf(colony)!.Value;
            int localSoldiers = CountFactionSoldiersForColony(manager, faction.Id, colony.Id, data);
            bool colonyUnderThreat = hostileFree.Any(h => IsTargetingOrNear(h.Army, site, rules, radiusM, now));

            if (!atWar)
            {
                // Budget-gated peacetime standing garrison (only if affordable without eating reserve).
                if (localSoldiers < MinGarrisonSoldiers)
                    TryRaiseBudgetGarrison(game, faction, info, colony, rules, wartime: false);
            }
            else
            {
                // At war: raise defensive garrison if none, or raise an offensive/reinforcement army if affordable.
                int cap = GroundTraining.HousingCapacity(colony);
                if (localSoldiers < Math.Min(cap, 100) || (colonyUnderThreat && localSoldiers < cap))
                {
                    TryRaiseBudgetGarrison(game, faction, info, colony, rules, wartime: true);
                }
                else if (!colonyUnderThreat && hostileColonies.Count > 0 && myFree.Count < myColonies.Count + 1)
                {
                    // Try raising a dedicated offensive force if we have spare trained soldiers & budget.
                    TryRaiseBudgetGarrison(game, faction, info, colony, rules, wartime: true, offensive: true);
                }
            }
        }

        // Refresh our free armies list after any raises (note: newly raised armies with muster > 0 won't be free yet).
        myFree = MyFree();
        if (myFree.Count == 0 || !atWar)
            return atWar;

        var committed = new HashSet<int>();
        // An army on its way to a battle its side fights in is already committed: it is not sent anywhere else.
        foreach (var mine in myFree)
            if (mine.Army.Marching && GroundArmies.Meetings(mine.Entity, now).Any(m => m.What.HasDataBlob<GroundBattleDB>()))
                committed.Add(mine.Entity.Id);

        // 2. Defend colonies: hold by default, sally out to intercept ONLY when clearly stronger (>= 1.25x).
        var threatenedColonies = new List<(Entity Colony, RoutePoint Site, (Entity Entity, ArmyDB Army) Threat, double ThreatStr, double DefenderStr)>();
        foreach (var colony in myColonies)
        {
            var site = GroundArmies.SiteOf(colony)!.Value;
            var threats = hostileFree
                .Where(h => IsTargetingOrNear(h.Army, site, rules, radiusM, now))
                .Select(h => (Pair: h, Str: EstimateStrength(h.Army.Groups, data)))
                .OrderByDescending(x => x.Str)
                .ToList();
            if (threats.Count == 0)
                continue;

            var defenders = myFree
                .Where(a => !committed.Contains(a.Entity.Id) && LandRoutes.DistanceKm(a.Army.PlaceAt(now, rules, radiusM), site, radiusM) <= rules.ContactKm * 2)
                .ToList();
            double defStr = defenders.Sum(d => EstimateStrength(d.Army.Groups, data));
            var mainThreat = threats[0];
            threatenedColonies.Add((colony, site, mainThreat.Pair, mainThreat.Str, defStr));

            if (defenders.Count == 0)
                continue;

            if (defStr >= mainThreat.Str * SallyStrengthRatio && mainThreat.Str > 0)
            {
                // Clearly stronger: sally out to intercept the incoming hostile army!
                var threatPos = mainThreat.Pair.Army.PlaceAt(now, rules, radiusM);
                foreach (var def in defenders)
                {
                    if (def.Army.Posture != ArmyPosture.Attack)
                        GroundArmies.SetPosture(def.Entity, ArmyPosture.Attack);
                    if (!IsAlreadyMarchingToward(def.Army, threatPos, rules, radiusM))
                        GroundArmies.March(def.Entity, threatPos, now);
                    committed.Add(def.Entity.Id);
                }
            }
            else
            {
                // Not clearly stronger: hold the colony on Defend!
                foreach (var def in defenders)
                {
                    if (def.Army.Posture != ArmyPosture.Defend)
                        GroundArmies.SetPosture(def.Entity, ArmyPosture.Defend);
                    committed.Add(def.Entity.Id);
                }
            }
        }

        // 3. Reinforce threatened sister colonies that are outmatched using idle armies from safe colonies.
        foreach (var tc in threatenedColonies.Where(t => t.DefenderStr < t.ThreatStr * SallyStrengthRatio))
        {
            var helper = myFree
                .Where(a => !committed.Contains(a.Entity.Id))
                .OrderByDescending(a => EstimateStrength(a.Army.Groups, data))
                .FirstOrDefault(a => CanReachByLand(body, a.Army.PlaceAt(now, rules, radiusM), tc.Site, game.GroundCombat.Rules));
            if (helper.Entity != null)
            {
                if (helper.Army.Posture != ArmyPosture.Defend)
                    GroundArmies.SetPosture(helper.Entity, ArmyPosture.Defend);
                if (!IsAlreadyMarchingToward(helper.Army, tc.Site, rules, radiusM))
                    GroundArmies.March(helper.Entity, tc.Site, now);
                committed.Add(helper.Entity.Id);
            }
        }

        // 4. Counter-attack to retake recently lost colonies on the same body if strong enough.
        foreach (var lost in lostColonies)
        {
            var lostSite = GroundArmies.SiteOf(lost)!.Value;
            double enemyAtLost = hostileFree
                .Where(h => LandRoutes.DistanceKm(h.Army.PlaceAt(now, rules, radiusM), lostSite, radiusM) <= rules.ContactKm * 2)
                .Sum(h => EstimateStrength(h.Army.Groups, data));

            var striker = myFree
                .Where(a => !committed.Contains(a.Entity.Id))
                .OrderByDescending(a => EstimateStrength(a.Army.Groups, data))
                .FirstOrDefault(a =>
                    EstimateStrength(a.Army.Groups, data) >= Math.Max(30.0, enemyAtLost * SallyStrengthRatio)
                    && CanReachByLand(body, a.Army.PlaceAt(now, rules, radiusM), lostSite, game.GroundCombat.Rules));

            if (striker.Entity != null)
            {
                GoFor(striker.Entity, striker.Army, lostSite, rules, radiusM, now);
                committed.Add(striker.Entity.Id);
            }
        }

        // 5. Offensive attacks against land-reachable enemy colonies on the same body when at war.
        if (hostileColonies.Count > 0)
        {
            // Keep at least one garrison at home if we have multiple armies, OR send a strong army if no colony is threatened.
            var spareAttackers = myFree
                .Where(a => !committed.Contains(a.Entity.Id))
                .OrderByDescending(a => EstimateStrength(a.Army.Groups, data))
                .ToList();

            // Reserve one defender per unthreatened home colony if we have more than 1 army; if we only have 1 strong army and no hostile army threatens us, allow it to attack if strong enough.
            int keepForHome = hostileFree.Count > 0 ? Math.Min(myColonies.Count, Math.Max(0, spareAttackers.Count - 1)) : 0;
            int canSend = Math.Max(0, spareAttackers.Count - keepForHome);

            for (int i = 0; i < canSend; i++)
            {
                var attacker = spareAttackers[i];
                double myStr = EstimateStrength(attacker.Army.Groups, data);
                if (myStr < MinGarrisonSoldiers)
                    continue;
                var fromPos = attacker.Army.PlaceAt(now, rules, radiusM);

                // Pick nearest land-reachable hostile colony we have enough strength to attack.
                Entity? bestTarget = null;
                double bestDist = double.MaxValue;
                foreach (var target in hostileColonies)
                {
                    var tSite = GroundArmies.SiteOf(target)!.Value;
                    double enemyDef = hostileFree
                        .Where(h => LandRoutes.DistanceKm(h.Army.PlaceAt(now, rules, radiusM), tSite, radiusM) <= rules.ContactKm * 2)
                        .Sum(h => EstimateStrength(h.Army.Groups, data));
                    if (enemyDef > 0 && myStr < enemyDef * 1.1)
                        continue;
                    if (!CanReachByLand(body, fromPos, tSite, game.GroundCombat.Rules))
                        continue;
                    double d = LandRoutes.DistanceKm(fromPos, tSite, radiusM);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        bestTarget = target;
                    }
                }

                if (bestTarget != null)
                {
                    var tSite = GroundArmies.SiteOf(bestTarget)!.Value;
                    GoFor(attacker.Entity, attacker.Army, tSite, rules, radiusM, now);
                    committed.Add(attacker.Entity.Id);
                }
            }
        }

        // 6. Over the sea, to an enemy colony that no land leads to, when nobody threatens us at home.
        if (hostileColonies.Count > 0 && !anyColonyThreatened)
            foreach (var (attacker, army) in SpareForSea(myFree.Where(a => !committed.Contains(a.Entity.Id)).ToList(), hostileFree.Count > 0, myColonies.Count, data))
            {
                if (CrossingsOf(faction, body) >= MaxSeaCrossingsPerBody)
                    break;
                // Without a free flotilla that has room there is no need to look for a way.
                var needs = SeaTransports.NeedsOf(army.Groups, data);
                if (!SeaTransports.FlotillasFor(attacker).Any(f => SeaTransports.IsIdle(f.Army) && f.Room.Holds(needs)))
                    continue;
                foreach (var target in SeaTargets(game, body, army, hostileColonies, hostileFree, rules, now))
                    if (GroundArmies.Order(attacker, target, now) == null)
                    {
                        if (army.Posture != ArmyPosture.Attack)
                            GroundArmies.SetPosture(attacker, ArmyPosture.Attack);
                        break;
                    }
            }

        return atWar;
    }

    // ----- over the sea -----

    static IEnumerable<(Entity Entity, ArmyDB Army)> ArmiesOf(Entity faction, Entity body)
        => body.Manager.GetAllEntitiesWithDataBlob<ArmyDB>().Where(a => a.IsValid && a.FactionOwnerID == faction.Id && GroundArmies.BodyOf(a) == body).OrderBy(a => a.Id).Select(a => (a, a.Need<ArmyDB>()));

    static int CrossingsOf(Entity faction, Entity body) => ArmiesOf(faction, body).Count(a => a.Army.Crossing != null);

    /// <summary>
    /// A flotilla that was beaten, and is home or could not go there, is ready for service again. An army that is still aboard one without a goal goes to
    /// its home, or else ashore where it is: nobody waits aboard for ever.
    /// </summary>
    static void TendFlotillas(Entity faction, Entity body, List<Entity> myColonies, DateTime now)
    {
        var data = body.Manager.Game.StartingGameData;
        foreach (var (flotilla, its) in ArmiesOf(faction, body).Where(a => a.Army is { Marching: false, BattleId: < 0, AssaultId: < 0, ReadyAt: null, Aboard: false } && SeaTransports.IsFlotilla(a.Army.Groups, data)).ToList())
        {
            if (its.Posture == ArmyPosture.Withdraw)
                GroundArmies.SetPosture(flotilla, ArmyPosture.Defend);
            if (SeaTransports.CargoOf(flotilla) is not { } cargo || cargo.Need<ArmyDB>().Crossing!.Sea.Count > 0)
                continue;
            var home = myColonies.OrderByDescending(c => c.Id == cargo.Need<ArmyDB>().HomeColonyId).FirstOrDefault();
            if (home == null || GroundArmies.Order(cargo, GroundArmies.SiteOf(home)!.Value, now) != null)
                SeaTransports.Disembark(cargo);
        }
    }

    /// <summary>The armies that can leave for another shore, the strongest first: with hostile armies on the body one stays for each colony, as long as there is one to go.</summary>
    static List<(Entity Entity, ArmyDB Army)> SpareForSea(List<(Entity Entity, ArmyDB Army)> idle, bool hostileArmies, int colonies, ModDataStore data)
        => idle.OrderByDescending(a => EstimateStrength(a.Army.Groups, data)).ThenBy(a => a.Entity.Id)
            .Take(idle.Count - (hostileArmies ? Math.Min(colonies, Math.Max(0, idle.Count - 1)) : 0))
            .Where(a => EstimateStrength(a.Army.Groups, data) >= MinGarrisonSoldiers).ToList();

    /// <summary>The nearest enemy colonies that an army is strong enough for and that no land leads to from where it is.</summary>
    static List<RoutePoint> SeaTargets(Game game, Entity body, ArmyDB army, List<Entity> hostileColonies, List<(Entity Entity, ArmyDB Army)> hostileFree, GroundBattleRulesBlueprint rules, DateTime now)
    {
        var data = game.StartingGameData;
        double radiusM = GroundArmies.RadiusM(body), strength = EstimateStrength(army.Groups, data);
        var from = army.PlaceAt(now, rules, radiusM);
        return hostileColonies.Select(c => GroundArmies.SiteOf(c)!.Value).OrderBy(site => LandRoutes.DistanceKm(from, site, radiusM))
            .Where(site => strength >= SeaInvasionStrengthRatio * hostileFree.Where(h => LandRoutes.DistanceKm(h.Army.PlaceAt(now, rules, radiusM), site, radiusM) <= rules.ContactKm * 2)
                .Sum(h => EstimateStrength(h.Army.Groups, data)))
            .Where(site => !CanReachByLand(body, from, site, game.GroundCombat.Rules)).Take(SeaTargetsPerCheck).ToList();
    }

    /// <summary>
    /// Raises a transport flotilla for the strongest army that could cross the sea, unless the faction has one with room for it, busy or not, or one
    /// musters already, or an army is on its way across, or it has as many as it may. In that case a free one that has become too small goes, to make
    /// place. Nothing is raised when no way over the sea leads from the colony's shore to an enemy one.
    /// </summary>
    static void RaiseFlotillaIfNeeded(Game game, Entity faction, Entity body, List<Entity> myColonies, List<(Entity Entity, ArmyDB Army)> spare, List<Entity> hostileColonies,
        List<(Entity Entity, ArmyDB Army)> hostileFree, GroundBattleRulesBlueprint rules, DateTime now)
    {
        var data = game.StartingGameData;
        if (spare.Count == 0 || game.GroundCombat.Rules.Raising is not { } raising || CrossingsOf(faction, body) >= MaxSeaCrossingsPerBody
            || !data.GroundGroups.TryGetValue(TransportGroup, out var squad) || GroundDesigner.NotResearched(squad, game, faction.Id) != null)
            return;
        var one = new List<GroupState> { GroupState.Fresh(1, squad, 1, default, 0, 0, game.GroundCombat.Runner) };
        var room = SeaTransports.RoomOf(one, data);
        int SquadsFor(SeaLift needs) => (int)Math.Ceiling(Math.Max(needs.Seats / Math.Max(1.0, room.Seats), needs.DeckKg / Math.Max(1.0, room.DeckKg)));
        var (_, army) = spare.FirstOrDefault(a => SquadsFor(SeaTransports.NeedsOf(a.Army.Groups, data)) <= MaxSquadsPerFlotilla);
        if (army == null)
            return;
        var needs = SeaTransports.NeedsOf(army.Groups, data);
        // Those of a flotilla that fights are in the battle.
        var flotillas = ArmiesOf(faction, body).Select(a => (a.Entity, a.Army, Groups: GroundArmyUpkeep.ActiveGroupsOf(a.Entity, a.Army).ToList())).Where(f => SeaTransports.IsFlotilla(f.Groups, data))
            .Select(f => (f.Entity, f.Army, Room: SeaTransports.RoomOf(f.Groups, data))).ToList();
        if (flotillas.Any(f => f.Army.ReadyAt != null || f.Room.Holds(needs)))
            return;
        var tooSmall = flotillas.Where(f => SeaTransports.IsIdle(f.Army) && f.Army.BattleId < 0 && f.Army.AssaultId < 0).OrderBy(f => f.Room.DeckKg).ThenBy(f => f.Entity.Id).Select(f => f.Entity).FirstOrDefault();
        if (flotillas.Count >= MaxTransportFlotillasPerBody && tooSmall == null)
            return;

        double radiusM = GroundArmies.RadiusM(body);
        var from = army.PlaceAt(now, rules, radiusM);
        var able = new List<(Entity Colony, Dictionary<string, int> Groups, ArmyCost Cost)>();
        foreach (var colony in myColonies.Where(GroundTraining.HasBase).OrderBy(c => LandRoutes.DistanceKm(from, GroundArmies.SiteOf(c)!.Value, radiusM)))
            for (int squads = Math.Max(UsualSquadsPerFlotilla, SquadsFor(needs)); squads >= Math.Max(1, SquadsFor(needs)); squads--)
            {
                var groups = new Dictionary<string, int> { [TransportGroup] = squads };
                var cost = ArmyRaising.CostOf(groups, data);
                // As for a garrison in war: a month of wages in hand.
                decimal wages = Math.Max(0, game.Settings.ArmyWagePerDay) * (decimal)FactionSpending.DaysPerMonth * cost.People;
                if (ArmyRaising.Refusal(colony, cost, raising) != null || BlocDemand.SpareFunds(colony) < wages)
                    continue;
                able.Add((colony, groups, cost));
                break;
            }
        if (able.Count == 0)
            return;
        var targets = SeaTargets(game, body, army, hostileColonies, hostileFree, rules, now);
        if (targets.Count == 0)
            return;
        var grid = new RouteGrid(BodySurfaces.SurfaceFor(body), game.GroundCombat.Rules);
        double pace = GroundTransports.KmPerDay(army.Groups, data, rules), sails = GroundTransports.KmPerDay(one, data, rules);
        foreach (var (colony, groups, cost) in able)
        {
            var launch = SeaTransports.LaunchedAt(body, GroundArmies.SiteOf(colony)!.Value, groups.Keys);
            if (!targets.Any(to => SeaRoutes.Find(grid, from, launch, RouteOver.Water, to, pace, sails) != null))
                continue;
            if (flotillas.Count >= MaxTransportFlotillasPerBody)
                GroundArmies.Disband(tooSmall!);
            ArmyRaising.Pay(colony, cost);
            GroundArmies.Raise(colony, $"{colony.GetDefaultName()} Transport Flotilla", groups, ArmyPosture.Defend, game.Settings.FreeArmies ? TimeSpan.Zero : cost.MusterTime(raising));
            return;
        }
    }

    internal static bool TryRaiseBudgetGarrison(Game game, Entity faction, FactionInfoDB info, Entity colony, GroundBattleRulesBlueprint rules, bool wartime, bool offensive = false)
    {
        var raising = game.GroundCombat.Rules.Raising;
        if (raising == null)
            return false;
        var data = game.StartingGameData;
        if (!data.GroundGroups.TryGetValue("rifle-section", out var riflemen) || GroundDesigner.NotResearched(riflemen, game, faction.Id) != null)
            return false;

        int trained = GroundTraining.TrainedSoldiers(colony);
        if (trained < MinGarrisonSoldiers)
            return false;

        // Check affordability (NO cheating: must have positive spare funds & healthy monthly surplus).
        decimal wagePerSoldierPerMonth = Math.Max(0, game.Settings.ArmyWagePerDay) * (decimal)FactionSpending.DaysPerMonth;
        decimal spareFunds = BlocDemand.SpareFunds(colony);
        decimal monthlyTax = info.NpcEconomy
            ? FactionSpending.Residents(info) * FactionSpending.TaxPerPersonPerMonth(game, info)
            : 0m;
        decimal monthlyCosts = FactionSpending.MonthlyRunningCosts(game, faction.Id);
        decimal monthlySurplus = monthlyTax - monthlyCosts;

        int maxAffordableSoldiers;
        if (wagePerSoldierPerMonth <= 0)
        {
            maxAffordableSoldiers = MaxPeacetimeGarrisonSoldiers;
        }
        else if (!wartime)
        {
            // Peacetime: strictly budget-gated — must have positive surplus, spend <= 15% of surplus, and hold >= 3 months of wages in spare funds.
            if (monthlySurplus <= 0 || spareFunds <= 0)
                return false;
            int bySurplus = (int)Math.Floor((monthlySurplus * PeacetimeSurplusShare) / wagePerSoldierPerMonth);
            int byReserve = (int)Math.Floor(spareFunds / (wagePerSoldierPerMonth * 3m));
            maxAffordableSoldiers = Math.Min(MaxPeacetimeGarrisonSoldiers, Math.Min(bySurplus, byReserve));
        }
        else
        {
            // Wartime: can spend up to 50% of surplus (or spare funds covering >= 1 month of wages).
            if (spareFunds < wagePerSoldierPerMonth * MinGarrisonSoldiers)
                return false;
            int byReserve = (int)Math.Floor(spareFunds / wagePerSoldierPerMonth);
            int bySurplus = monthlySurplus > 0 ? (int)Math.Floor((monthlySurplus * 0.50m) / wagePerSoldierPerMonth) : byReserve;
            maxAffordableSoldiers = Math.Min(GroundTraining.HousingCapacity(colony), Math.Min(byReserve, Math.Max(MinGarrisonSoldiers, bySurplus)));
        }

        int targetSoldiers = Math.Min(trained, maxAffordableSoldiers);
        int sections = targetSoldiers / 10; // rifle-section = 10 soldiers
        if (sections < MinGarrisonSoldiers / 10)
            return false;

        // Shrink sections if colony stock can't cover full kit (still paying 100% normal costs).
        Dictionary<string, int>? groups = null;
        ArmyCost? cost = null;
        bool Researched(string id) => data.GroundGroups.TryGetValue(id, out var group) && GroundDesigner.NotResearched(group, game, faction.Id) == null;
        IEnumerable<Dictionary<string, int>> Candidates()
        {
            // One that is to march rides, with trucks for its food and fuel or else without, as long as that leaves it half of its riflemen.
            int seats = offensive && Researched(CarrierGroup) ? GroundTransports.MarchOf(GroupState.Fresh(1, data.GroundGroups[CarrierGroup], 1, default, 0, 0, game.GroundCombat.Runner), data).SpareSeats : 0;
            if (seats > 0)
                foreach (var trucks in new[] { new[] { SupplyGroup, FuelGroup }.Where(Researched).ToArray(), Array.Empty<string>() })
                    for (int s = sections; s >= Math.Max(MinGarrisonSoldiers / 10, (sections + 1) / 2); s--)
                    {
                        var riding = new Dictionary<string, int> { ["rifle-section"] = s, [CarrierGroup] = (10 * s + seats - 1) / seats };
                        foreach (string truck in trucks)
                            riding[truck] = 1;
                        yield return riding;
                    }
            for (int s = sections; s >= MinGarrisonSoldiers / 10; s--)
                yield return new Dictionary<string, int> { ["rifle-section"] = s };
        }
        foreach (var candidate in Candidates())
        {
            var c = ArmyRaising.CostOf(candidate, data);
            if (c.People <= targetSoldiers && ArmyRaising.Refusal(colony, c, raising) == null)
            {
                groups = candidate;
                cost = c;
                break;
            }
        }
        if (groups == null || cost == null)
            return false;

        // Pay full normal cost (trained soldiers + goods + muster time).
        ArmyRaising.Pay(colony, cost);
        TimeSpan muster = game.Settings.FreeArmies ? TimeSpan.Zero : cost.MusterTime(raising);
        string armyName = offensive
            ? $"{colony.GetDefaultName()} Strike Force"
            : $"{colony.GetDefaultName()} Garrison";
        GroundArmies.Raise(colony, armyName, groups, offensive ? ArmyPosture.Attack : ArmyPosture.Defend, muster);
        return true;
    }

    static int CountFactionSoldiersForColony(EntityManager manager, int factionId, int colonyId, ModDataStore data)
    {
        int total = 0;
        foreach (var a in manager.GetAllEntitiesWithDataBlob<ArmyDB>())
        {
            if (!a.IsValid || a.FactionOwnerID != factionId || !a.TryGetDataBlob<ArmyDB>(out var db))
                continue;
            if (db.HomeColonyId == colonyId)
                total += GroundArmyUpkeep.SoldiersIn(GroundArmyUpkeep.ActiveGroupsOf(a, db), data);
        }
        return total;
    }

    static bool IsTargetingOrNear(ArmyDB hostile, RoutePoint colonySite, GroundBattleRulesBlueprint rules, double radiusM, DateTime now)
    {
        var pos = hostile.PlaceAt(now, rules, radiusM);
        double dist = LandRoutes.DistanceKm(pos, colonySite, radiusM);
        if (hostile.Marching && hostile.Route.Count > 0)
        {
            var goal = hostile.Route[^1];
            if (LandRoutes.DistanceKm(goal, colonySite, radiusM) <= rules.ContactKm * 4)
                return true;
            return dist <= MarchingCloseThreatKm;
        }
        return dist <= ThreatRadiusKm;
    }

    /// <summary>
    /// Sends an army to attack a colony. One that stands there already goes in as soon as it is fit to: after a hungry march it has to rest first, and an order to
    /// march would begin its rest anew.
    /// </summary>
    static void GoFor(Entity entity, ArmyDB army, RoutePoint site, GroundBattleRulesBlueprint rules, double radiusM, DateTime now)
    {
        if (army.Posture != ArmyPosture.Attack)
            GroundArmies.SetPosture(entity, ArmyPosture.Attack);
        if (!army.Marching && LandRoutes.DistanceKm(army.PlaceAt(now, rules, radiusM), site, radiusM) <= rules.ContactKm)
            GroundArmies.Plan(entity, now);
        else if (!IsAlreadyMarchingToward(army, site, rules, radiusM))
            GroundArmies.March(entity, site, now);
    }

    static bool IsAlreadyMarchingToward(ArmyDB army, RoutePoint goal, GroundBattleRulesBlueprint rules, double radiusM)
        => army.Marching && army.Route.Count > 0 && LandRoutes.DistanceKm(army.Route[^1], goal, radiusM) <= SameGoalToleranceKm;

    static bool IsExplicitlyHostile(FactionInfoDB info, int otherFactionId)
        => info.Stances != null && info.Stances.TryGetValue(otherFactionId, out var stance) && stance == FactionStance.Hostile;

    static bool CanReachByLand(Entity body, RoutePoint from, RoutePoint to, GroundCombatRulesBlueprint rules)
        => LandRoutes.Find(BodySurfaces.SurfaceFor(body), from, to, rules) != null;
}
