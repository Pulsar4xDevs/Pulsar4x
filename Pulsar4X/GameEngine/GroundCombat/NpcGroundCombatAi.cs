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
/// - Defends colonies by default, from inside (<see cref="Garrisons"/>); sallies out to intercept an incoming hostile army only when clearly stronger (>= 1.25x).
/// - Only armies that it sends out have orders to attack: one that waited at home with them would sally against anybody who comes near.
/// - Reinforces threatened sister colonies and counter-attacks to retake recently lost colonies on the same body.
/// - Forms and sends offensive armies against land-reachable enemy colonies on the same body when at war.
/// - Such an army is raised with troop carriers for all its riflemen when the colony can pay for them, and with the supply and fuel trucks that the trip takes: on foot it makes 35 km a day.
/// - No army sets out without the food and fuel for its way (<see cref="NpcMarchPlans"/>). One that stands at home without the trucks for it gets them there when the colony can pay.
/// - Once a hostile army is on the body, each colony with a Ground Training Base keeps a home guard of half the soldiers that it houses. The guard is raised before anything else, and no army leaves when fewer would stay.
/// - Outmatched by the hostile armies on the body it attacks nobody, calls its armies home and raises whom it has trained as garrisons, until it has been clearly stronger for some days.
/// - Beaten and hungry armies go home, and are not sent anywhere until they have recovered. They still defend the colony that they are at.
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

    /// <summary>A colony's home guard is this share of the soldiers that its Ground Training Bases house. Outmatched it has garrisons of as many as they house.</summary>
    public const double HomeGuardShare = 0.5;
    /// <summary>It is outmatched as soon as it is weaker than the hostile armies, and until it has been this much stronger than them for <see cref="OutmatchedFor"/>.</summary>
    public const double NoLongerOutmatchedRatio = 1.25;
    public static readonly TimeSpan OutmatchedFor = TimeSpan.FromDays(5);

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
    const string TransportGroup = "landing-ship-squad", CarrierGroup = "troop-carrier-squad", SupplyGroup = NpcMarchPlans.SupplyGroup, FuelGroup = NpcMarchPlans.FuelGroup;

    /// <summary>An army has recovered when its morale is this share of what it can get back to with its losses, and nobody in it is hungry.</summary>
    public const double RecoveredAt = 0.9;
    /// <summary>For so many enemy colonies an army looks whether its food and fuel last in one check, the nearest first.</summary>
    public const int LandTargetsPerCheck = 3;
    /// <summary>For so many armies at a colony it looks in one check what trucks they lack, the strongest first.</summary>
    const int MostArmiesTried = 3;
    /// <summary>An army for an attack over the sea is raised with the supplies for a march of at most so far: to the coast, and on from the other one.</summary>
    public const double SeaMarchKm = 500;

    /// <summary>What a sandworm counts for, about as much as two tank squads. By its weight no army would ever stand up to one, though it eats its fill and goes.</summary>
    public const double SandwormStrength = 150;

    /// <summary>Estimates an army's relative combat strength from living personnel and kit tonnage, each group by its morale. Broken groups count for nothing.</summary>
    public static double EstimateStrength(IEnumerable<GroupState> groups, ModDataStore data)
    {
        double score = 0;
        foreach (var g in groups.Where(g => g.Mood != GroupMood.Broken))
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
                score += m.Count * (design.PartsIn(data).Any(c => c.Kind == GroundComponentKind.Nerve) ? SandwormStrength : peoplePerUnit + 0.5 * kitTonnes) * g.Morale / 100;
            }
        }
        return score;
    }

    /// <summary>The strength of an army of its own as the AI counts on it: without its supply and fuel columns, which make it no stronger.</summary>
    static double OwnStrength(ArmyDB army, ModDataStore data) => EstimateStrength(army.Groups.Where(g => g.GroupDesignId is not (SupplyGroup or FuelGroup)), data);

    /// <summary>Those of an army who can guard a colony: people in groups that are not broken, without those of the supply and fuel columns.</summary>
    static int Fighters(Entity entity, ArmyDB army, ModDataStore data)
        => GroundArmyUpkeep.SoldiersIn(GroundArmyUpkeep.ActiveGroupsOf(entity, army).Where(g => g.Mood != GroupMood.Broken && g.GroupDesignId is not (SupplyGroup or FuelGroup)), data);

    /// <summary>
    /// Whether a faction is weaker on a body, with all its armies there, whatever they do, and the trained soldiers of its colonies, than the hostile armies. It stays outmatched until it has been
    /// clearly stronger for some days: strength goes up and down with every clash.
    /// </summary>
    static bool IsOutmatched(Game game, Entity faction, FactionInfoDB info, Entity body, List<Entity> myColonies, double enemy, DateTime now)
    {
        var data = game.StartingGameData;
        double own = ArmiesOf(faction, body).Where(a => !SeaTransports.IsFlotilla(a.Army.Groups, data))
            .Sum(a => EstimateStrength(GroundArmyUpkeep.ActiveGroupsOf(a.Entity, a.Army).Where(g => g.GroupDesignId is not (SupplyGroup or FuelGroup)), data));
        if (data.GroundGroups.ContainsKey("rifle-section"))
        {
            var section = GroundArmies.Fresh(game, new Dictionary<string, int> { ["rifle-section"] = 1 });
            own += myColonies.Sum(GroundTraining.TrainedSoldiers) * EstimateStrength(section, data) / GroundArmyUpkeep.SoldiersIn(section, data);
        }
        bool was = info.OutmatchedUntil.TryGetValue(body.Id, out var until) && now < until;
        if (own < enemy * (was ? NoLongerOutmatchedRatio : 1) - 1e-6)
            info.OutmatchedUntil[body.Id] = now + OutmatchedFor;
        else if (!was)
            info.OutmatchedUntil.Remove(body.Id);
        return info.OutmatchedUntil.ContainsKey(body.Id);
    }

    /// <summary>
    /// What an army of the AI does on a day of a battle without an objective. One that was caught decides whether to run or to turn and fight. The others attack when they are clearly stronger, go
    /// on with an attack that is not much weaker than the enemy, leave when it is hopeless, and else wait for him. Only its orders in the battle change, not what the army was sent out for.
    /// </summary>
    internal static void OrdersInTheOpen(GroundBattle battle, BattleArmy army, ClashRunner runner, DateTime at)
    {
        var rules = runner.Rules.Battle!;
        var enemies = battle.Present(1 - army.Side).Where(a => !a.Leaving).ToList();
        double enemy = GroundBattle.Might(enemies, runner), odds = enemy <= 0 ? double.PositiveInfinity : GroundBattle.Might(battle.Present(army.Side), runner) / enemy;
        if (army.Caught)
        {
            var groups = army.Groups.Where(g => g.Mood != GroupMood.Broken).ToList();
            if (groups.Count == 0)
                return;
            var armed = groups.Where(g => g.Members.Any(m => runner.PieceOf(m.DesignId).Weapons.Count > 0)).ToList();
            double SpeedOf(IReadOnlyCollection<GroupState> of) => of.Count == 0 ? 0 : GroundTransports.KmPerDay(of, runner.Data, rules);
            double theirs = enemies.SelectMany(a => a.Groups).Where(g => g.Mood != GroupMood.Broken).Select(g => SpeedOf(new[] { g })).DefaultIfEmpty(0).Max();
            double ammo = armed.Select(g => runner.FullAmmo(g.Members.Where(m => (m.Condition & GroundCondition.Out) == 0).GroupBy(m => m.DesignId).ToDictionary(m => m.Key, m => m.Sum(x => x.Count)))
                .Where(r => !ClashRunner.IsStock(r.Key) && r.Value > 0).Select(r => (double)g.Ammo.GetValueOrDefault(r.Key) / r.Value).DefaultIfEmpty(1).Average()).DefaultIfEmpty(0).Average();
            var (fights, why) = BattleTypes.FightOrRun(odds, theirs / Math.Max(1, SpeedOf(groups)), armed.Select(g => g.Morale).DefaultIfEmpty(0).Average(), ammo, groups.Any(g => g.HungryDays > rules.RationDays), rules.Types);
            var orders = !fights ? ArmyPosture.Withdraw : odds >= rules.Types.AttacksAtStrength ? ArmyPosture.Attack : ArmyPosture.Defend;
            bool news = battle.ClashIndex == 0 || orders != army.Posture;
            army.Posture = orders;
            if (news)
                battle.Notes.Add(new BattleNote(at, $"{army.Name} of {battle.SideNames[army.Side]} {(fights ? "turns and fights" : "runs")}: {why}."));
        }
        else if (army.Posture != ArmyPosture.Withdraw)
            // Whoever runs from it is worth going after, however strong he is.
            army.Posture = odds >= rules.Types.AttacksAtStrength || battle.Type == GroundBattleType.Pursuit && enemies.All(e => e.Posture == ArmyPosture.Withdraw) ? ArmyPosture.Attack
                : odds < rules.Types.HopelessBelowStrength ? ArmyPosture.Withdraw
                : army.Posture == ArmyPosture.Attack && odds >= rules.AttackAtStrength ? ArmyPosture.Attack : ArmyPosture.Defend;
    }

    /// <summary>It has too little ammunition left to go on.</summary>
    static bool IsShortOfAmmo(ArmyDB army, ClashRunner runner)
        => army.Groups.Where(g => g.GroupDesignId is not (SupplyGroup or FuelGroup)).Select(g => GroundRefit.AmmoShare(g, runner)).DefaultIfEmpty(1).Average() < runner.Rules.Battle!.Types.ShortOfAmmoBelow;

    /// <summary>Its morale is what it can be, nobody is hungry, and it has ammunition.</summary>
    internal static bool Recovered(ArmyDB army, ClashRunner runner)
        => !IsShortOfAmmo(army, runner) && army.Groups.All(g => g.HungryDays <= 0) && army.Groups.Average(g => g.Morale) >= RecoveredAt * army.Groups.Average(g => GroundRations.MostMorale(g, runner.Rules.Battle!));

    /// <summary>It is shaken as a whole, has eaten all its rations, or is short of ammunition.</summary>
    internal static bool Worn(ArmyDB army, ClashRunner runner)
        => IsShortOfAmmo(army, runner) || army.Groups.Any(g => g.HungryDays > runner.Rules.Battle!.RationDays) || army.Groups.Average(g => g.Morale) < runner.Clash.ShakenBelow;

    public static bool IsNpcGroundFaction(Game game, Entity faction)
    {
        if (!faction.IsValid || game.IsHumanFaction(faction.Id) || faction.Id == game.GameMasterFaction?.Id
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
            if (info.IsDormant)
                continue;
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

        // Those in a battle or assault guard their colony too: they are back when that is over.
        var guards = manager.GetAllEntitiesWithDataBlob<ArmyDB>()
            .Where(a => a.IsValid && GroundArmies.BodyOf(a) == body && GroundArmies.Hostile(game, faction.Id, a.FactionOwnerID) && a.Need<ArmyDB>() is { ReadyAt: null, Aboard: false })
            .Select(a => (Army: a.Need<ArmyDB>(), Strength: EstimateStrength(GroundArmyUpkeep.ActiveGroupsOf(a, a.Need<ArmyDB>()), data))).ToList();
        double GuardsOf(Entity colony)
        {
            var site = GroundArmies.SiteOf(colony)!.Value;
            return guards.Where(g => LandRoutes.DistanceKm(g.Army.PlaceAt(now, rules, radiusM), site, radiusM) <= rules.ContactKm * 2 || g.Army.HomeColonyId == colony.Id && (g.Army.BattleId >= 0 || g.Army.AssaultId >= 0))
                .Sum(g => g.Strength);
        }

        // The home guard is there once a hostile army is on the body. The attack before that takes everybody.
        int HomeGuardOf(Entity colony) => guards.Count > 0 ? (int)(GroundTraining.HousingCapacity(colony) * HomeGuardShare) : 0;
        // The colony of its own that an army is at: it stands or musters there, or is on its way in.
        Entity? HomeOf(ArmyDB army) => Crosses(army) ? null : myColonies.FirstOrDefault(c => GroundArmies.SiteOf(c)!.Value is var site
            && LandRoutes.DistanceKm(army.PlaceAt(now, rules, radiusM), site, radiusM) <= rules.ContactKm * 2 && LandRoutes.DistanceKm(army.Route[^1], site, radiusM) <= rules.ContactKm * 2);
        int DefendersAt(Entity colony) => ArmiesOf(faction, body).Where(a => HomeOf(a.Army) == colony && !SeaTransports.IsFlotilla(a.Army.Groups, data)).Sum(a => Fighters(a.Entity, a.Army, data));
        bool MayLeave((Entity Entity, ArmyDB Army) a)
            => HomeOf(a.Army) is not { } home || HomeGuardOf(home) is var guard && (guard == 0 || DefendersAt(home) - Fighters(a.Entity, a.Army, data) >= guard);

        // One grid for all ways of this check, and each way is looked for once.
        var grid = new RouteGrid(BodySurfaces.SurfaceFor(body), game.GroundCombat.Rules);
        var ways = new Dictionary<(RoutePoint, RoutePoint), List<RoutePoint>?>();
        List<RoutePoint>? WayTo(RoutePoint from, RoutePoint to) => ways.TryGetValue((from, to), out var way) ? way : ways[(from, to)] = grid.Find(from, to, RouteOver.Land);
        bool Lasts(ArmyDB army, RoutePoint to, Entity? enemy)
            => WayTo(army.PlaceAt(now, rules, radiusM), to) is { } way && NpcMarchPlans.Lasts(body, faction.Id, army, way, now, enemy);

        bool atWar = hostileFree.Count > 0 || hostileColonies.Count > 0;

        bool anyColonyThreatened = myColonies.Any(c => hostileFree.Any(h => IsTargetingOrNear(h.Army, GroundArmies.SiteOf(c)!.Value, rules, radiusM, now)));

        bool outmatched = atWar && IsOutmatched(game, faction, info, body, myColonies, guards.Where(g => !SeaTransports.IsFlotilla(g.Army.Groups, data)).Sum(g => g.Strength), now);

        // 0. The home guard, or outmatched everybody, before anything else takes the trained soldiers. They go on foot, as they are to stay.
        var lacksGuard = new HashSet<int>();
        static int InSections(int soldiers) => Math.Max(MinGarrisonSoldiers, (soldiers + 9) / 10 * 10);
        if (atWar)
            foreach (var colony in myColonies.Where(GroundTraining.HasBase))
            {
                int lacks = (outmatched ? GroundTraining.HousingCapacity(colony) : HomeGuardOf(colony)) - DefendersAt(colony);
                if (lacks <= 0)
                    continue;
                TryRaiseBudgetGarrison(game, faction, info, colony, rules, wartime: true, guard: InSections(lacks));
                lacksGuard.Add(colony.Id);
            }
        int unguarded = myColonies.Count(c => HomeGuardOf(c) == 0);

        // A flotilla for the army that would cross the sea, before the other garrisons take all trained soldiers.
        if (hostileColonies.Count > 0 && !anyColonyThreatened && !outmatched)
            RaiseFlotillaIfNeeded(game, faction, body, myColonies.Where(c => !lacksGuard.Contains(c.Id)).ToList(),
                SpareForSea(myFree.Where(a => Recovered(a.Army, game.GroundCombat.Runner) && MayLeave(a)).ToList(), guards.Count > 0, unguarded, data), hostileColonies, GuardsOf, rules, now);

        // 1. Raising pass: peacetime budget-gated garrisons or wartime reinforcements/offence.
        foreach (var colony in myColonies)
        {
            if (!GroundTraining.HasBase(colony) || outmatched || lacksGuard.Contains(colony.Id))
                continue;
            var site = GroundArmies.SiteOf(colony)!.Value;
            int localSoldiers = DefendersAt(colony);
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
                // The nearest enemy colony that land leads to, or else the nearest one.
                Entity? target = hostileColonies.OrderBy(c => LandRoutes.DistanceKm(site, GroundArmies.SiteOf(c)!.Value, radiusM)).ThenBy(c => c.Id).ToList() is { Count: > 0 } nearest
                    ? nearest.FirstOrDefault(c => WayTo(site, GroundArmies.SiteOf(c)!.Value) != null) ?? nearest[0] : null;
                var way = target == null ? null : WayTo(site, GroundArmies.SiteOf(target)!.Value);
                // With no hostile army on the body nobody has to stay: the first army goes to attack, and is raised with the trucks for it.
                bool hasArmy = ArmiesOf(faction, body).Any(a => a.Army.HomeColonyId == colony.Id && !SeaTransports.IsFlotilla(a.Army.Groups, data));
                if (!hasArmy && guards.Count == 0 && way != null && TryRaiseBudgetGarrison(game, faction, info, colony, rules, wartime: true, offensive: true, target, way))
                    continue;
                if (localSoldiers < cap * HomeGuardShare || (colonyUnderThreat && localSoldiers < cap))
                {
                    // With its army away and no enemy near, it waits until there are enough for one garrison.
                    if (!hasArmy || colonyUnderThreat || GroundTraining.ReadySoldiers(colony) >= cap * HomeGuardShare - localSoldiers)
                        TryRaiseBudgetGarrison(game, faction, info, colony, rules, wartime: true, guard: InSections(cap - localSoldiers));
                }
                else if (!colonyUnderThreat && hostileColonies.Count > 0 && myFree.Count(MayLeave) < unguarded + 1)
                {
                    // The trucks that an army at home lacks for an attack, or else a dedicated offensive force, if we have spare trained soldiers & budget.
                    if (way != null && GetsTrucks(game, faction, info, colony, myFree.Where(MayLeave).ToList(), target!, GuardsOf(target!), way, now))
                        continue;
                    // Not against more than all whom it can train at once. The home guard has just been taken from those, so it waits for the next course.
                    bool canWin = cap >= GuardsOf(target!) * 1.1;
                    if (canWin && GroundTraining.ReadySoldiers(colony) < cap && Workforce.Civilians(colony) > 0)
                        continue;
                    if (canWin && TryRaiseBudgetGarrison(game, faction, info, colony, rules, wartime: true, offensive: true, target, way ?? SeaMarch(site, GroundArmies.SiteOf(target!)!.Value, radiusM), overSea: way == null))
                        continue;
                    // Without the goods for trucks it raises whom it has trained as a second garrison, which can get trucks later.
                    if (GroundTraining.InTraining(colony) == 0)
                        TryRaiseBudgetGarrison(game, faction, info, colony, rules, wartime: true);
                }
            }
        }

        // Refresh our free armies list after any raises (note: newly raised armies with muster > 0 won't be free yet).
        myFree = MyFree();
        if (!atWar || myFree.Count == 0 && !outmatched)
            return atWar;

        var committed = new HashSet<int>();
        // An army on its way to a battle its side fights in is already committed: it is not sent anywhere else.
        foreach (var mine in myFree)
            if (mine.Army.Marching && GroundArmies.Meetings(mine.Entity, now).Any(m => m.What.HasDataBlob<GroundBattleDB>()))
                committed.Add(mine.Entity.Id);

        // Outmatched, everybody comes home, also from a battle, and those at home dig in. One in an assault or on its way over the sea finishes that first.
        if (outmatched)
            foreach (var (entity, army) in ArmiesOf(faction, body).Where(a => !Crosses(a.Army) && a.Army is { AssaultId: < 0, ReadyAt: null } && !SeaTransports.IsFlotilla(a.Army.Groups, data)).ToList())
            {
                if (HomeOf(army) != null)
                {
                    if (army is { Marching: false, BattleId: < 0, ReinforcesId: < 0 } && army.Posture != ArmyPosture.Defend)
                        GroundArmies.SetPosture(entity, ArmyPosture.Defend);
                }
                else if (army.BattleId >= 0)
                {
                    if (army.Posture != ArmyPosture.Withdraw)
                        GroundArmies.SetPosture(entity, ArmyPosture.Withdraw);
                }
                else if (army.Marching && myColonies.Any(c => LandRoutes.DistanceKm(army.Route[^1], GroundArmies.SiteOf(c)!.Value, radiusM) <= SameGoalToleranceKm) || GoesHome(entity, army, ArmyPosture.Withdraw))
                    committed.Add(entity.Id);
            }

        // Whoever is beaten or hungry goes home and stays there until it has recovered. Meanwhile it only defends the colony that it is at.
        var stays = new HashSet<int>();
        bool GoesHome(Entity entity, ArmyDB army, ArmyPosture posture)
        {
            var from = army.PlaceAt(now, rules, radiusM);
            foreach (var site in myColonies.Select(c => GroundArmies.SiteOf(c)!.Value).OrderBy(site => LandRoutes.DistanceKm(from, site, radiusM)).Take(LandTargetsPerCheck))
                if (WayTo(from, site) != null)
                {
                    if (army.Posture != posture)
                        GroundArmies.SetPosture(entity, posture);
                    return GroundArmies.March(entity, site);
                }
            return false;
        }
        foreach (var (entity, army) in myFree.Where(a => !committed.Contains(a.Entity.Id)))
        {
            // One that joins another is left to do so, and that one waits for it.
            if (army.ReinforcesId >= 0 || army.Posture == ArmyPosture.Withdraw && army.Marching)
                committed.Add(entity.Id);
            else if (ArmiesOf(faction, body).Any(a => a.Army.ReinforcesId == entity.Id))
                stays.Add(entity.Id);
            else if (Recovered(army, game.GroundCombat.Runner))
                continue;
            else if (!army.Marching && GroundFuel.ColonyAt(entity, now) != null)
                stays.Add(entity.Id);
            else if (army.Marching && myColonies.Any(c => LandRoutes.DistanceKm(army.Route[^1], GroundArmies.SiteOf(c)!.Value, radiusM) <= SameGoalToleranceKm)
                || Worn(army, game.GroundCombat.Runner) && GoesHome(entity, army, ArmyPosture.Withdraw))
                committed.Add(entity.Id);
        }
        bool CanGo((Entity Entity, ArmyDB Army) a) => !committed.Contains(a.Entity.Id) && !stays.Contains(a.Entity.Id);

        // Whoever is at home holds it, unless it is sent out below.
        foreach (var (entity, army) in myFree.Where(a => a.Army is { Marching: false, ReinforcesId: < 0, Posture: ArmyPosture.Attack } && HomeOf(a.Army) != null))
            GroundArmies.SetPosture(entity, ArmyPosture.Defend);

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
            double defStr = defenders.Sum(d => OwnStrength(d.Army, data));
            var mainThreat = threats[0];
            threatenedColonies.Add((colony, site, mainThreat.Pair, mainThreat.Str, defStr));

            if (defenders.Count == 0)
                continue;

            var threatPos = mainThreat.Pair.Army.PlaceAt(now, rules, radiusM);
            // Those who are fit to and do not go hungry on the way to it. The others hold the colony.
            var able = new List<(Entity Entity, ArmyDB Army)>();
            int staying = DefendersAt(colony);
            if (!outmatched && defStr >= mainThreat.Str * SallyStrengthRatio)
                foreach (var d in defenders.Where(CanGo).OrderByDescending(d => OwnStrength(d.Army, data)))
                {
                    // Of those who are at home the home guard stays.
                    int fewer = HomeOf(d.Army) == colony ? Fighters(d.Entity, d.Army, data) : 0;
                    if (fewer > 0 && staying - fewer < HomeGuardOf(colony) || !IsAlreadyMarchingToward(d.Army, threatPos, rules, radiusM) && !Lasts(d.Army, threatPos, null))
                        continue;
                    able.Add(d);
                    staying -= fewer;
                }
            if (able.Count > 0 && able.Sum(d => OwnStrength(d.Army, data)) >= mainThreat.Str * SallyStrengthRatio && mainThreat.Str > 0)
            {
                // Clearly stronger: sally out to intercept the incoming hostile army!
                foreach (var def in able)
                {
                    if (def.Army.Posture != ArmyPosture.Attack)
                        GroundArmies.SetPosture(def.Entity, ArmyPosture.Attack);
                    if (!IsAlreadyMarchingToward(def.Army, threatPos, rules, radiusM))
                        GroundArmies.March(def.Entity, threatPos, now);
                    committed.Add(def.Entity.Id);
                }
            }
            // Not clearly stronger: hold the colony on Defend!
            foreach (var def in defenders.Where(d => !committed.Contains(d.Entity.Id)))
            {
                if (def.Army.Posture != ArmyPosture.Defend)
                    GroundArmies.SetPosture(def.Entity, ArmyPosture.Defend);
                committed.Add(def.Entity.Id);
            }
        }

        // 3. Reinforce threatened sister colonies that are outmatched using idle armies from safe colonies.
        foreach (var tc in threatenedColonies.Where(t => t.DefenderStr < t.ThreatStr * SallyStrengthRatio))
        {
            var helper = myFree
                .Where(a => CanGo(a) && MayLeave(a))
                .OrderByDescending(a => OwnStrength(a.Army, data))
                .FirstOrDefault(a => IsAlreadyMarchingToward(a.Army, tc.Site, rules, radiusM) || Lasts(a.Army, tc.Site, null));
            if (helper.Entity != null)
            {
                if (helper.Army.Posture != ArmyPosture.Defend)
                    GroundArmies.SetPosture(helper.Entity, ArmyPosture.Defend);
                if (!IsAlreadyMarchingToward(helper.Army, tc.Site, rules, radiusM))
                    GroundArmies.March(helper.Entity, tc.Site, now);
                committed.Add(helper.Entity.Id);
            }
        }

        // Outmatched it goes for nobody.
        if (outmatched)
            return atWar;

        // 4. Counter-attack to retake recently lost colonies on the same body if strong enough.
        foreach (var lost in lostColonies)
        {
            var lostSite = GroundArmies.SiteOf(lost)!.Value;
            double enemyAtLost = GuardsOf(lost);

            var striker = myFree
                .Where(a => CanGo(a) && MayLeave(a))
                .OrderByDescending(a => OwnStrength(a.Army, data))
                .FirstOrDefault(a => OwnStrength(a.Army, data) >= Math.Max(30.0, enemyAtLost * SallyStrengthRatio) && (IsUnderWay(a.Army, lostSite, rules, radiusM, now) || Lasts(a.Army, lostSite, lost)));

            if (striker.Entity != null)
            {
                GoFor(striker.Entity, striker.Army, lostSite, rules, radiusM, now);
                committed.Add(striker.Entity.Id);
            }
        }

        // 5. Offensive attacks against land-reachable enemy colonies on the same body when at war.
        if (hostileColonies.Count > 0)
        {
            var spareAttackers = myFree
                .Where(CanGo)
                .OrderByDescending(a => OwnStrength(a.Army, data))
                .ToList();

            // For each colony that has no home guard, for want of a training base, one army stays if we have more than one.
            int keepForHome = guards.Count > 0 ? Math.Min(unguarded, Math.Max(0, spareAttackers.Count - 1)) : 0;
            int canSend = Math.Max(0, spareAttackers.Count - keepForHome);

            foreach (var (attacker, army) in spareAttackers)
            {
                if (canSend <= 0)
                    break;
                double myStr = OwnStrength(army, data);
                if (myStr < MinGarrisonSoldiers || !MayLeave((attacker, army)))
                    continue;
                var fromPos = army.PlaceAt(now, rules, radiusM);

                // The nearest hostile colony that we have enough strength to attack, and the food and fuel to get to.
                var target = hostileColonies.Select(c => (Colony: c, Site: GroundArmies.SiteOf(c)!.Value)).OrderBy(c => LandRoutes.DistanceKm(fromPos, c.Site, radiusM))
                    .Where(c => GuardsOf(c.Colony) is var enemyDef && (enemyDef <= 0 || myStr >= enemyDef * 1.1) && WayTo(fromPos, c.Site) != null)
                    .Take(LandTargetsPerCheck).FirstOrDefault(c => IsUnderWay(army, c.Site, rules, radiusM, now) || Lasts(army, c.Site, c.Colony));
                if (target.Colony == null)
                    continue;
                GoFor(attacker, army, target.Site, rules, radiusM, now);
                committed.Add(attacker.Id);
                canSend--;
            }
        }

        // 6. Over the sea, to an enemy colony that no land leads to, when nobody threatens us at home.
        if (hostileColonies.Count > 0 && !anyColonyThreatened)
            foreach (var (attacker, army) in SpareForSea(myFree.Where(CanGo).ToList(), guards.Count > 0, unguarded, data))
            {
                if (!MayLeave((attacker, army)))
                    continue;
                if (CrossingsOf(faction, body) >= MaxSeaCrossingsPerBody)
                    break;
                // Without a free flotilla that has room there is no need to look for a way.
                var needs = SeaTransports.NeedsOf(army.Groups, data);
                if (!SeaTransports.FlotillasFor(attacker).Any(f => SeaTransports.IsIdle(f.Army) && f.Room.Holds(needs)))
                    continue;
                foreach (var (target, site) in SeaTargets(game, body, army, hostileColonies, GuardsOf, rules, now))
                {
                    // The forecast looks for the way over the sea, which takes a while: not before a march of the least length has shown that there is food at all.
                    if (!NpcMarchPlans.Feeds(target, army.Groups) || !CanCross(body, faction.Id, army, site, rules, now))
                        break;
                    if (MarchForecast.Of(attacker, target) is not { Refusal: "", FoodEnds: null, DryAfterKm: null } || GroundArmies.Order(attacker, site, now) != null)
                        continue;
                    if (army.Posture != ArmyPosture.Attack)
                        GroundArmies.SetPosture(attacker, ArmyPosture.Attack);
                    committed.Add(attacker.Id);
                    break;
                }
            }

        // 7. Whoever is left in the field with nothing to do goes home while its food lasts.
        foreach (var (entity, army) in myFree.Where(a => CanGo(a) && a.Army is { Marching: false, Crossing: null, ServesId: < 0 } && GroundFuel.ColonyAt(a.Entity, now) == null))
            GoesHome(entity, army, ArmyPosture.Defend);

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

    /// <summary>The armies that can leave for another shore, the strongest first: with hostile armies on the body one stays for each colony that has no home guard, as long as there is one to go.</summary>
    static List<(Entity Entity, ArmyDB Army)> SpareForSea(List<(Entity Entity, ArmyDB Army)> idle, bool hostileArmies, int colonies, ModDataStore data)
        => idle.OrderByDescending(a => OwnStrength(a.Army, data)).ThenBy(a => a.Entity.Id)
            .Take(idle.Count - (hostileArmies ? Math.Min(colonies, Math.Max(0, idle.Count - 1)) : 0))
            .Where(a => OwnStrength(a.Army, data) >= MinGarrisonSoldiers).ToList();

    /// <summary>The nearest enemy colonies that an army is strong enough for and that no land leads to from where it is.</summary>
    static List<(Entity Colony, RoutePoint Site)> SeaTargets(Game game, Entity body, ArmyDB army, List<Entity> hostileColonies, Func<Entity, double> guardsOf, GroundBattleRulesBlueprint rules, DateTime now)
    {
        var data = game.StartingGameData;
        double radiusM = GroundArmies.RadiusM(body), strength = OwnStrength(army, data);
        var from = army.PlaceAt(now, rules, radiusM);
        return hostileColonies.Select(c => (Colony: c, Site: GroundArmies.SiteOf(c)!.Value)).OrderBy(c => LandRoutes.DistanceKm(from, c.Site, radiusM))
            .Where(c => strength >= SeaInvasionStrengthRatio * guardsOf(c.Colony))
            .Where(c => !CanReachByLand(body, from, c.Site, game.GroundCombat.Rules)).Take(SeaTargetsPerCheck).ToList();
    }

    /// <summary>A march as long as those of an army that crosses the sea may be, for its food and fuel: straight there, but no further than <see cref="SeaMarchKm"/>.</summary>
    static List<RoutePoint> SeaMarch(RoutePoint from, RoutePoint to, double radiusM)
        => new() { from, LandRoutes.Between(from, to, Math.Min(1, SeaMarchKm / Math.Max(1, LandRoutes.DistanceKm(from, to, radiusM)))) };

    /// <summary>Whether an army has the food and fuel for such a march. The colony that it goes for has to feed it then.</summary>
    static bool CanCross(Entity body, int factionId, ArmyDB army, RoutePoint to, GroundBattleRulesBlueprint rules, DateTime now)
    {
        double radiusM = GroundArmies.RadiusM(body);
        return NpcMarchPlans.Lasts(body, factionId, army, SeaMarch(army.PlaceAt(now, rules, radiusM), to, radiusM), now, null);
    }

    /// <summary>
    /// Raises a transport flotilla for the strongest army that could cross the sea, unless the faction has one with room for it, busy or not, or one
    /// musters already, or an army is on its way across, or it has as many as it may. In that case a free one that has become too small goes, to make
    /// place. Nothing is raised when no way over the sea leads from the colony's shore to an enemy one.
    /// </summary>
    static void RaiseFlotillaIfNeeded(Game game, Entity faction, Entity body, List<Entity> myColonies, List<(Entity Entity, ArmyDB Army)> spare, List<Entity> hostileColonies,
        Func<Entity, double> guardsOf, GroundBattleRulesBlueprint rules, DateTime now)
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
        var targets = SeaTargets(game, body, army, hostileColonies, guardsOf, rules, now).Where(t => NpcMarchPlans.Feeds(t.Colony, army.Groups) && CanCross(body, faction.Id, army, t.Site, rules, now)).ToList();
        if (targets.Count == 0)
            return;
        var grid = new RouteGrid(BodySurfaces.SurfaceFor(body), game.GroundCombat.Rules);
        double pace = GroundTransports.KmPerDay(army.Groups, data, rules), sails = GroundTransports.KmPerDay(one, data, rules);
        foreach (var (colony, groups, cost) in able)
        {
            var launch = SeaTransports.LaunchedAt(body, GroundArmies.SiteOf(colony)!.Value, groups.Keys);
            if (!targets.Any(to => SeaRoutes.Find(grid, from, launch, RouteOver.Water, to.Site, pace, sails) != null))
                continue;
            if (flotillas.Count >= MaxTransportFlotillasPerBody)
                GroundArmies.Disband(tooSmall!);
            ArmyRaising.Pay(colony, cost);
            GroundArmies.Raise(colony, $"{colony.GetDefaultName()} Transport Flotilla", groups, ArmyPosture.Defend, game.Settings.FreeArmies ? TimeSpan.Zero : cost.MusterTime(raising));
            return;
        }
    }

    /// <summary>How many soldiers more a colony can pay the wages of.</summary>
    static int SoldiersItCanPay(Game game, Entity faction, FactionInfoDB info, Entity colony, bool wartime)
    {
        // Check affordability (NO cheating: must have positive spare funds & healthy monthly surplus).
        decimal wagePerSoldierPerMonth = Math.Max(0, game.Settings.ArmyWagePerDay) * (decimal)FactionSpending.DaysPerMonth;
        decimal spareFunds = BlocDemand.SpareFunds(colony);
        decimal monthlyTax = info.NpcEconomy
            ? FactionSpending.Residents(info) * FactionSpending.TaxPerPersonPerMonth(game, info)
            : 0m;
        decimal monthlyCosts = FactionSpending.MonthlyRunningCosts(game, faction.Id);
        decimal monthlySurplus = monthlyTax - monthlyCosts;

        if (wagePerSoldierPerMonth <= 0)
            return MaxPeacetimeGarrisonSoldiers;
        if (!wartime)
        {
            // Peacetime: strictly budget-gated — must have positive surplus, spend <= 15% of surplus, and hold >= 3 months of wages in spare funds.
            if (monthlySurplus <= 0 || spareFunds <= 0)
                return 0;
            int bySurplus = (int)Math.Floor((monthlySurplus * PeacetimeSurplusShare) / wagePerSoldierPerMonth);
            int byReserve = (int)Math.Floor(spareFunds / (wagePerSoldierPerMonth * 3m));
            return Math.Min(MaxPeacetimeGarrisonSoldiers, Math.Min(bySurplus, byReserve));
        }
        else
        {
            // Wartime: can spend up to 50% of surplus (or spare funds covering >= 1 month of wages).
            if (spareFunds < wagePerSoldierPerMonth * MinGarrisonSoldiers)
                return 0;
            int byReserve = (int)Math.Floor(spareFunds / wagePerSoldierPerMonth);
            int bySurplus = monthlySurplus > 0 ? (int)Math.Floor((monthlySurplus * 0.50m) / wagePerSoldierPerMonth) : byReserve;
            return Math.Min(GroundTraining.HousingCapacity(colony), Math.Min(byReserve, Math.Max(MinGarrisonSoldiers, bySurplus)));
        }
    }

    /// <summary>
    /// What a computer colony keeps for the plates of its troop carriers, kilograms by cargo id: enough for half of the soldiers that its Ground Training Base houses, the least that an army rides with.
    /// Nothing else asks for armour steel, so without this it would never have any. Empty without a base, before carriers are researched, and while armies are free.
    /// </summary>
    internal static Dictionary<string, double> PlatesToKeep(Entity colony)
    {
        var keep = new Dictionary<string, double>();
        if (colony.Manager?.Game is not { } game || game.GroundCombat.Rules.Raising is not { } raising || game.Settings.FreeArmies || !GroundTraining.HasBase(colony)
            || !game.Factions.TryGetValue(colony.FactionOwnerID, out var faction) || !IsNpcGroundFaction(game, faction) || !Researched(CarrierGroup, game, faction))
            return keep;
        var data = game.StartingGameData;
        var squad = data.GroundGroups[CarrierGroup];
        int seats = SpareSeats(squad, game);
        if (seats <= 0)
            return keep;
        var cost = ArmyRaising.CostOf(squad, data);
        int squads = (GroundTraining.HousingCapacity(colony) / 2 + seats - 1) / seats;
        foreach (string good in squad.Members.Keys.SelectMany(id => raising.PlateGoodsPerKg.GetValueOrDefault(data.GroundDesigns[id].CustomHull?.Spec.Material ?? "")?.Keys.ToArray() ?? Array.Empty<string>()))
            keep[good] = squads * cost.Goods[good];
        return keep;
    }

    static int SpareSeats(GroundGroupBlueprint carriers, Game game) => GroundTransports.MarchOf(GroupState.Fresh(1, carriers, 1, default, 0, 0, game.GroundCombat.Runner), game.StartingGameData).SpareSeats;

    static bool Researched(string id, Game game, Entity faction) => game.StartingGameData.GroundGroups.TryGetValue(id, out var group) && GroundDesigner.NotResearched(group, game, faction.Id) == null;

    /// <summary>
    /// An army that is fit at a colony, and strong enough for the target, but would go hungry or run dry on the way there, gets the trucks that it lacks: the strongest one that the colony can pay all of
    /// them for. They muster, and then become part of it. False when there is no such army.
    /// </summary>
    static bool GetsTrucks(Game game, Entity faction, FactionInfoDB info, Entity colony, List<(Entity Entity, ArmyDB Army)> myFree, Entity target, double guards, List<RoutePoint> way, DateTime now)
    {
        if (game.GroundCombat.Rules is not { Raising: { } raising, Battle: { } rules } || GroundTraining.ReadySoldiers(colony) == 0)
            return false;
        var data = game.StartingGameData;
        var body = colony.Need<ColonyInfoDB>().PlanetEntity;
        int most = SoldiersItCanPay(game, faction, info, colony, wartime: true);
        foreach (var (entity, army) in myFree.Where(a => !a.Army.Marching && Recovered(a.Army, game.GroundCombat.Runner) && GroundFuel.ColonyAt(a.Entity, now) == colony && OwnStrength(a.Army, data) >= Math.Max(MinGarrisonSoldiers, guards * 1.1))
            .OrderByDescending(a => OwnStrength(a.Army, data)).ThenBy(a => a.Entity.Id).Take(MostArmiesTried).ToList())
        {
            if (ArmiesOf(faction, body).Any(a => a.Army.ReinforcesId == entity.Id) || NpcMarchPlans.Lasts(body, faction.Id, army, way, now, target))
                continue;
            bool CanPay(Dictionary<string, int> trucks)
                => ArmyRaising.CostOf(trucks, data) is var c && c.People <= most && ArmyRaising.Refusal(colony, c, raising) == null && (trucks.Count == 0 || Reinforcements.Refusal(colony, entity, trucks) == null);
            Dictionary<string, int>? For(bool back) => NpcMarchPlans.Trucks(body, faction.Id, army, way, now, back, id => Researched(id, game, faction), CanPay);
            if ((For(back: true) ?? (NpcMarchPlans.Feeds(target, army.Groups) ? For(back: false) : null)) is not { Count: > 0 } lacks)
                continue;
            var cost = ArmyRaising.CostOf(lacks, data);
            ArmyRaising.Pay(colony, cost);
            Reinforcements.Raise(colony, entity, lacks, game.Settings.FreeArmies ? TimeSpan.Zero : cost.MusterTime(raising));
            return true;
        }
        return false;
    }

    /// <param name="target">For an army that is to attack: the colony it is to take. Without one it gets a column of each kind.</param>
    /// <param name="way">The way there, that the food and fuel of such an army are for.</param>
    /// <param name="overSea">The way is only as long as its marches may be (<see cref="SeaMarch"/>), and it does not come back.</param>
    /// <param name="guard">For a home guard: at most so many riflemen.</param>
    internal static bool TryRaiseBudgetGarrison(Game game, Entity faction, FactionInfoDB info, Entity colony, GroundBattleRulesBlueprint rules, bool wartime, bool offensive = false,
        Entity? target = null, List<RoutePoint>? way = null, bool overSea = false, int? guard = null)
    {
        var raising = game.GroundCombat.Rules.Raising;
        if (raising == null)
            return false;
        var data = game.StartingGameData;
        if (!Researched("rifle-section", game, faction))
            return false;

        int trained = GroundTraining.ReadySoldiers(colony);
        if (trained < MinGarrisonSoldiers)
            return false;
        // An attack takes trucks and their crews, so it waits until the course is over: a few men at a time never get anywhere.
        if (offensive && GroundTraining.InTraining(colony) > 0 && trained < GroundTraining.HousingCapacity(colony))
            return false;

        int maxAffordableSoldiers = SoldiersItCanPay(game, faction, info, colony, wartime);
        int targetSoldiers = Math.Min(guard ?? int.MaxValue, Math.Min(trained, maxAffordableSoldiers));
        int sections = targetSoldiers / 10; // rifle-section = 10 soldiers
        if (sections < MinGarrisonSoldiers / 10)
            return false;

        // Shrink sections if colony stock can't cover full kit (still paying 100% normal costs).
        Dictionary<string, int>? groups = null;
        ArmyCost? cost = null;
        // One that is to march rides, as long as that leaves it half of its riflemen.
        int seats = offensive && Researched(CarrierGroup, game, faction) ? SpareSeats(data.GroundGroups[CarrierGroup], game) : 0;
        int leastRiding = Math.Max(MinGarrisonSoldiers / 10, (sections + 1) / 2);
        bool CanPay(Dictionary<string, int> all) => ArmyRaising.CostOf(all, data) is var c && c.People <= targetSoldiers && ArmyRaising.Refusal(colony, c, raising) == null
            && all.Values.Sum() <= game.GroundCombat.Rules.Clash!.MostGroupsPerSide;

        // So many sections with the trucks that the trip takes, or null.
        Dictionary<string, int>? ForTheTrip(int s, bool rides, bool back)
        {
            var all = new Dictionary<string, int> { ["rifle-section"] = s };
            if (rides)
                all[CarrierGroup] = (10 * s + seats - 1) / seats;
            Dictionary<string, int> With(Dictionary<string, int> trucks) => all.Concat(trucks).ToDictionary(g => g.Key, g => g.Value);
            var trucks = NpcMarchPlans.Trucks(colony.Need<ColonyInfoDB>().PlanetEntity, faction.Id, new ArmyDB { Groups = GroundArmies.Fresh(game, all) }, way!, game.TimePulse.GameGlobalDateTime, back,
                id => Researched(id, game, faction), trucks => CanPay(With(trucks)));
            return trucks == null ? null : With(trucks);
        }
        // The most sections that can go, by halves: each more takes more trucks.
        Dictionary<string, int>? Largest(bool rides, bool back, int least)
        {
            Dictionary<string, int>? best = null;
            for (int most = sections; least <= most;)
            {
                int s = (least + most) / 2;
                if (ForTheTrip(s, rides, back) is { } can)
                    (best, least) = (can, s + 1);
                else
                    most = s - 1;
            }
            return best;
        }
        Dictionary<string, int>? OfTheTrip(bool rides, int least)
        {
            var there = NpcMarchPlans.Feeds(target!, GroundArmies.Fresh(game, new Dictionary<string, int> { ["rifle-section"] = sections })) ? Largest(rides, back: false, least) : null;
            // With the food for the way back too, as long as that leaves it half of its riflemen.
            return overSea ? there : Largest(rides, back: true, there == null ? least : Math.Max(least, (there["rifle-section"] + 1) / 2)) ?? there;
        }
        IEnumerable<Dictionary<string, int>> Candidates()
        {
            if (way != null)
            {
                if (((seats > 0 ? OfTheTrip(true, leastRiding) : null) ?? OfTheTrip(false, MinGarrisonSoldiers / 10)) is { } equipped)
                    yield return equipped;
                yield break;
            }
            if (seats > 0)
                foreach (var trucks in new[] { new[] { SupplyGroup, FuelGroup }.Where(id => Researched(id, game, faction)).ToArray(), Array.Empty<string>() })
                    for (int s = sections; s >= leastRiding; s--)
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
            if (CanPay(candidate))
            {
                groups = candidate;
                cost = ArmyRaising.CostOf(candidate, data);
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
        // Also one that is to attack: it gets the orders for that when it is sent.
        GroundArmies.Raise(colony, armyName, groups, ArmyPosture.Defend, muster);
        return true;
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

    /// <summary>It is on its way to attack a colony, or stands before it: then it does not count its food again.</summary>
    static bool IsUnderWay(ArmyDB army, RoutePoint site, GroundBattleRulesBlueprint rules, double radiusM, DateTime now)
        => IsAlreadyMarchingToward(army, site, rules, radiusM) || LandRoutes.DistanceKm(army.PlaceAt(now, rules, radiusM), site, radiusM) <= rules.ContactKm;

    static bool IsExplicitlyHostile(FactionInfoDB info, int otherFactionId)
        => info.Stances != null && info.Stances.TryGetValue(otherFactionId, out var stance) && stance == FactionStance.Hostile;

    static bool CanReachByLand(Entity body, RoutePoint from, RoutePoint to, GroundCombatRulesBlueprint rules)
        => LandRoutes.Find(BodySurfaces.SurfaceFor(body), from, to, rules) != null;
}
