using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using GameEngine.Engine.Orders;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.JumpPoints;
using Pulsar4X.Movement;
using Pulsar4X.Salvage;
using Pulsar4X.Ships;
using Pulsar4X.Weapons;

namespace Pulsar4X.Thrumbrood;

/// <summary>
/// The Thrumbrood combat AI (docs/plans/thrumbrood-combat-plan.md slice E; proposal section 5). Two passes:
/// <list type="bullet">
/// <item>the daily pass (<see cref="Plan"/>, from <see cref="ThrumbroodProcessor"/>) sets each creature's <see cref="ThrumbroodDB.Mode"/>:
/// guard, a rivals' fight, flee, migrate, feed the candidate, eat, hunt or graze, in that order, and orders its move;</item>
/// <item>the combat pass (<see cref="Fight"/>, every few seconds from <see cref="ThrumbroodCombatProcessor"/>) for the creatures in a
/// fight: target, fire, bite, close.</item>
/// </list>
/// Packs are a shared target, not fleets (Q11). Prey with a jump drive or a reactor comes first (Q12). Colonies are never targeted
/// (Q13), and nor are wrecks. Creatures order their own moves here, never through the player's command path, which still refuses
/// them (Q17). No random draws: every choice is ordered by distance, mass and entity id.
/// </summary>
public static class ThrumbroodAI
{
    // ---------------- the daily pass ----------------

    /// <summary>
    /// One day's decisions for one faction's creatures in a system (<paramref name="mine"/>, the living ones; <paramref name="queen"/>
    /// their queen or null). The queen never moves; she joins a fight when a hostile ship comes near.
    /// </summary>
    public static void Plan(List<Entity> mine, Entity? queen, DateTime at)
    {
        if (mine.Count == 0)
            return;
        var settings = ThrumbroodFactory.FactionDBOf(mine[0]).Settings;
        double food = -1; // the system's food, worked out once, when a creature that could migrate asks
        foreach (var creature in mine.OrderBy(c => c.Id).ToList())
        {
            if (!creature.IsValid)
                continue;
            if (!creature.TryGetDataBlob<ThrumbroodDB>(out var db)) throw new KeyNotFoundException(nameof(ThrumbroodDB));
            if (db.IsQueen)
            {
                db.Mode = ThrumbroodMode.Guard;
                db.TargetId = ThreatTo(creature, settings)?.Id ?? -1;
                if (db.TargetId >= 0)
                    JoinFight(creature, at);
                continue;
            }
            int oldTarget = db.TargetId;
            var (mode, target) = Choose(creature, db, mine, queen, settings, ref food);
            db.Mode = mode;
            db.TargetId = target?.Id ?? -1;
            // A refused move waits for a new target, or MoveRetry_days: a creature that had nothing to burn may have eaten since.
            if (db.TargetId != oldTarget || (db.MoveNoteAt is { } noted && (at - noted).TotalDays >= settings.MoveRetry_days))
            {
                db.MoveNote = "";
                db.MoveNoteAt = null;
                db.MoveNoteBodyId = -1;
            }
            Act(creature, db, target, queen, settings, at);
            if (db.MoveNote != "" && db.MoveNoteAt == null)
                db.MoveNoteAt = at;
        }
    }

    static (ThrumbroodMode, Entity?) Choose(Entity creature, ThrumbroodDB db, List<Entity> mine, Entity? queen, ThrumbroodSettings settings, ref double food)
    {
        // Guard overrides every other mode.
        if (queen != null && Distance(creature, queen) <= settings.GuardRadius_km * 1000 && ThreatTo(queen, settings) is { } threat)
            return (ThrumbroodMode.Guard, threat);
        // Slice G: rival candidates seek each other out and fight (Q16, Q17); they do not run.
        if (db.RivalCandidate && ThrumbroodQueens.RivalOf(creature, mine) is { } rival)
            return (ThrumbroodMode.Hunt, rival);
        if (ShouldFlee(creature, db, mine, settings))
            return (ThrumbroodMode.Flee, queen);
        if (CanMigrate(creature, db, mine, settings, ref food) is { } gate)
            return (ThrumbroodMode.Migrate, gate);
        if (queen == null && ThrumbroodQueens.CandidateFor(creature, mine) is { } candidate)
            return (ThrumbroodMode.FeedCandidate, candidate);
        if (ThrumbroodProcessor.WreckFor(creature, settings, settings.WreckReach_km * 1000) is { } wreck && !ThrumbroodHealing.InCombat(creature, settings))
            return (ThrumbroodMode.Eat, wreck);
        if (PreyFor(creature, mine, settings) is { } prey)
            return (ThrumbroodMode.Hunt, prey);
        return (ThrumbroodMode.Graze, ThrumbroodProcessor.FoodFor(creature, settings) ?? BestRock(creature, settings));
    }

    /// <summary>The move (or fight) a mode asks for.</summary>
    static void Act(Entity creature, ThrumbroodDB db, Entity? target, Entity? queen, ThrumbroodSettings settings, DateTime at)
    {
        switch (db.Mode)
        {
            case ThrumbroodMode.Guard:
                JoinFight(creature, at);
                if (queen != null && Distance(creature, queen) > settings.GuardRange_km * 1000)
                    MoveToBody(creature, db, ParentOf(queen));
                break;
            case ThrumbroodMode.Hunt:
                JoinFight(creature, at);
                break;
            case ThrumbroodMode.Flee:
                LeaveFight(creature);
                if (queen != null && Distance(creature, queen) > settings.NoticeRange_km * 1000)
                    MoveToBody(creature, db, ParentOf(queen));
                break;
            case ThrumbroodMode.Migrate:
                LeaveFight(creature);
                if (target != null && Distance(creature, target) <= settings.JumpGateRange_km * 1000)
                    Jump(creature, db, target);
                else
                    MoveToBody(creature, db, target);
                break;
            case ThrumbroodMode.FeedCandidate:
                ThrumbroodQueens.Bring(creature, db, target!, settings);
                break;
            case ThrumbroodMode.Eat:
                if (target != null && Distance(creature, target) > settings.BiteRange_m)
                    Intercept(creature, db, target);
                break;
            case ThrumbroodMode.Graze:
                if (target != null && ThrumbroodProcessor.FoodFor(creature, settings) == null)
                    MoveToBody(creature, db, target);
                break;
        }
        // An armed enemy close by starts a fight the creature did not choose (or sends it off: the combat pass checks flight).
        if (db.Mode != ThrumbroodMode.Flee && db.Mode != ThrumbroodMode.Migrate && ArmedEnemyNear(creature, settings))
            JoinFight(creature, at);
    }

    /// <summary>
    /// Flee (proposal section 5): the creature has lost <see cref="ThrumbroodSettings.FleeAt"/> of its organ mass, or the armed enemies
    /// within <see cref="ThrumbroodSettings.NoticeRange_km"/> outmass its pack <see cref="ThrumbroodSettings.FleeRatio"/> times.
    /// </summary>
    public static bool ShouldFlee(Entity creature, ThrumbroodDB db, List<Entity> mine, ThrumbroodSettings settings)
    {
        double recorded = db.RecordedOrganMass_kg;
        if (recorded > 0 && db.LostOrganMass_kg >= settings.FleeAt * recorded)
            return true;
        double enemy = HostileShips(creature, settings.NoticeRange_km * 1000).Where(IsArmed).Sum(MassOf);
        return enemy > 0 && enemy >= settings.FleeRatio * PackMass(creature, mine, settings);
    }

    /// <summary>
    /// Hunt (Q11, Q12): the prey the pack already shares, if one of the pack within <see cref="ThrumbroodSettings.PackRadius_km"/> is
    /// hunting one still worth it; else the best ship the faction knows about (a sensor contact within
    /// <see cref="ThrumbroodSettings.HuntRange_km"/>, or one within <see cref="ThrumbroodSettings.NoticeRange_km"/>) whose mass, an
    /// armed one's counted <see cref="ThrumbroodSettings.ArmedPreyWeight"/> times, is at most <see cref="ThrumbroodSettings.HuntMassRatio"/>
    /// of the pack's: one with a jump drive or a reactor first, then the heaviest, then the lowest id. Null for a creature with nothing
    /// to fight with, or when nothing is worth it. Never a colony or a wreck: only ships.
    /// </summary>
    public static Entity? PreyFor(Entity creature, List<Entity> mine, ThrumbroodSettings settings)
    {
        if (!CanAttack(creature))
            return null;
        double packMass = PackMass(creature, mine, settings);
        bool Worth(Entity ship) => MassOf(ship) * (IsArmed(ship) ? settings.ArmedPreyWeight : 1) <= settings.HuntMassRatio * packMass;

        var shared = Pack(creature, mine, settings)
            .Where(c => c.Id != creature.Id && (c.TryGetDataBlob<ThrumbroodDB>(out var thrumbroodDB) ? thrumbroodDB : throw new KeyNotFoundException(nameof(ThrumbroodDB))).Mode == ThrumbroodMode.Hunt)
            .Select(c => ShipById(creature, (c.TryGetDataBlob<ThrumbroodDB>(out var cThrumbroodDB) ? cThrumbroodDB : throw new KeyNotFoundException(nameof(ThrumbroodDB))).TargetId))
            .FirstOrDefault(t => t != null && IsPrey(creature, t) && Worth(t));
        if (shared != null)
            return shared;

        var manager = creature.Manager!;
        double notice = settings.NoticeRange_km * 1000;
        return HostileShips(creature, settings.HuntRange_km * 1000)
            .Where(s => Distance(creature, s) <= notice || manager.HasSensorContact(creature.FactionOwnerID, s.Id))
            .Where(Worth)
            .OrderByDescending(s => Treasure(s) ? 1 : 0)
            .ThenByDescending(MassOf)
            .ThenBy(s => s.Id)
            .FirstOrDefault();
    }

    /// <summary>Q12: a ship carrying a jump drive or a fuelled reactor, what the Thrumbrood want to eat.</summary>
    public static bool Treasure(Entity ship)
    {
        if (ship.HasDataBlob<JumpDriveAbilityDB>())
            return true;
        return ship.TryGetDataBlob<ComponentInstancesDB>(out var parts)
               && parts.AllComponents.Values.Any(p => p.Design.TryGetAttribute<Pulsar4X.Energy.EnergyGenerationAtb>(out var gen) && !string.IsNullOrEmpty(gen.FuelType) && gen.FuelUsedAtMax > 0);
    }

    /// <summary>
    /// The hostile ship threatening the queen: the nearest within <see cref="ThrumbroodSettings.GuardRange_km"/> of her, or, once she has
    /// been hit (she is in a fight), the nearest one in the system. Null when there is none.
    /// </summary>
    public static Entity? ThreatTo(Entity queen, ThrumbroodSettings settings)
    {
        double range = queen.HasDataBlob<ThrumbroodCombatDB>() ? double.MaxValue : settings.GuardRange_km * 1000;
        return HostileShips(queen, range).OrderBy(s => Distance(queen, s)).ThenBy(s => s.Id).FirstOrDefault();
    }

    /// <summary>
    /// Migrate: a jump point this faction knows, nearest first, when the creature has a living jump organ that can carry it, is at or
    /// above <see cref="ThrumbroodSettings.MigrateMinStage"/>, is not a queen or the candidate, and the system is full or short of food.
    /// </summary>
    static Entity? CanMigrate(Entity creature, ThrumbroodDB db, List<Entity> mine, ThrumbroodSettings settings, ref double food)
    {
        if (db.IsQueen || db.QueenGrowthStartedAt != null || db.Stage < settings.MigrateMinStage
            || !db.Organs.Any(o => o.Id == ThrumbroodGrowth.JumpOrgan && !o.Lost) || !JumpDrive.CanJump(creature, out _))
            return null;
        if (mine.Count < settings.MaxPerSystem)
        {
            if (food < 0)
                food = FoodIn(creature.Manager!, settings);
            if (food >= settings.MigrateFoodFloor_kg)
                return null;
        }
        return creature.Manager!.GetAllEntitiesWithDataBlob<JumpPointDB>()
            .Where(g => g.IsValid && (g.TryGetDataBlob<JumpPointDB>(out var jumpPointDB) ? jumpPointDB : throw new KeyNotFoundException(nameof(JumpPointDB))).IsDiscovered.Contains(creature.FactionOwnerID))
            .OrderBy(g => Distance(creature, g)).ThenBy(g => g.Id)
            .FirstOrDefault();
    }

    /// <summary>Food in the system, kg: the minerals of every edible body (1 kg a unit) and the wrecks.</summary>
    public static double FoodIn(EntityManager system, ThrumbroodSettings settings)
    {
        double kg = 0;
        foreach (var body in system.GetAllEntitiesWithDataBlob<MineralsDB>())
            if (body.IsValid && body.TryGetDataBlob<SystemBodyInfoDB>(out var info) && settings.EdibleBodyTypes.Contains(info.BodyType))
                kg += RockFood(body);
        foreach (var wreck in system.GetAllEntitiesWithDataBlob<WreckDB>())
            if (Wrecks.IsWreck(wreck))
                kg += Wrecks.MassKg(wreck);
        return kg;
    }

    static double RockFood(Entity body)
        => (body.TryGetDataBlob<MineralsDB>(out var mineralsDB) ? mineralsDB : throw new KeyNotFoundException(nameof(MineralsDB))).Minerals.Values.Where(d => d != null).Sum(d => (double)Math.Max(0, d.Amount.Actual));

    /// <summary>Graze: the edible body with the most food per km of distance (food left over travel), ties by id; null with none.</summary>
    public static Entity? BestRock(Entity creature, ThrumbroodSettings settings)
        => creature.Manager!.GetAllEntitiesWithDataBlob<MineralsDB>()
            .Where(b => b.IsValid && b.TryGetDataBlob<SystemBodyInfoDB>(out var info) && settings.EdibleBodyTypes.Contains(info.BodyType))
            .Select(b => (body: b, food: RockFood(b)))
            .Where(r => r.food > 0)
            .OrderByDescending(r => r.food / Math.Max(1_000, Distance(creature, r.body)))
            .ThenBy(r => r.body.Id)
            .Select(r => r.body)
            .FirstOrDefault();

    // ---------------- the combat pass ----------------

    /// <summary>
    /// One combat pass for a creature in a fight: a hunter that should flee breaks off (back to the queen); otherwise it keeps its target
    /// while it is valid, else takes the pack's, else the nearest hostile ship (one that is attacking the queen or a sibling first).
    /// Ranged organs fire while the target is within reach and cease when it is not. Within the bite range it bites, once a bite cycle.
    /// A biter with no ranged organ closes on the target with an intercept; a ranged one keeps its range. The queen never moves and
    /// never bites. With no target left, the fight is over.
    /// </summary>
    public static void Fight(Entity creature)
    {
        if (!creature.TryGetDataBlob<ThrumbroodDB>(out var db)) throw new KeyNotFoundException(nameof(ThrumbroodDB));
        var settings = ThrumbroodFactory.FactionDBOf(creature).Settings;
        var mine = creature.Manager!.GetAllEntitiesWithDataBlob<ThrumbroodDB>()
            .Where(c => c.IsValid && c.FactionOwnerID == creature.FactionOwnerID).OrderBy(c => c.Id).ToList();
        if (db.Mode == ThrumbroodMode.Flee || db.Mode == ThrumbroodMode.Migrate)
        {
            LeaveFight(creature);
            return;
        }
        if (!db.IsQueen && db.Mode != ThrumbroodMode.Guard && !db.RivalCandidate && ShouldFlee(creature, db, mine, settings))
        {
            db.Mode = ThrumbroodMode.Flee;
            var queen = mine.FirstOrDefault(c => (c.TryGetDataBlob<ThrumbroodDB>(out var thrumbroodDB) ? thrumbroodDB : throw new KeyNotFoundException(nameof(ThrumbroodDB))).IsQueen);
            db.TargetId = queen?.Id ?? -1;
            LeaveFight(creature);
            if (queen != null)
                MoveToBody(creature, db, ParentOf(queen));
            return;
        }

        var target = TargetFor(creature, db, mine, settings);
        if (target == null)
        {
            if (db.Mode == ThrumbroodMode.Hunt || db.Mode == ThrumbroodMode.Guard)
                db.TargetId = -1;
            LeaveFight(creature);
            return;
        }
        if (db.Mode != ThrumbroodMode.Guard)
            db.Mode = ThrumbroodMode.Hunt; // a fight it did not choose is a hunt now
        db.TargetId = target.Id;
        double distance = Distance(creature, target);

        double reach = Reach(creature);
        if (reach > 0)
        {
            var fc = FireControl(creature);
            if (distance <= reach)
            {
                if (fc == null || !fc.IsEngaging || fc.Target?.Id != target.Id || !creature.HasDataBlob<GenericFiringWeaponsDB>())
                    ThrumbroodWeapons.Engage(creature, target);
            }
            else if (fc != null && fc.IsEngaging)
                ThrumbroodWeapons.Cease(creature);
        }
        if (db.IsQueen)
            return;
        if (distance <= settings.BiteRange_m)
        {
            var queue = creature.Manager.Game.Damage.BeginQueue();
            if (ThrumbroodBite.TryBite(creature, target, queue))
                queue.ResolveAll();
        }
        else if (reach <= 0)
            Intercept(creature, db, target);
    }

    static Entity? TargetFor(Entity creature, ThrumbroodDB db, List<Entity> mine, ThrumbroodSettings settings)
    {
        double leash = settings.HuntRange_km * 1000;
        var current = ShipById(creature, db.TargetId);
        // A rival candidate is followed across the system (Jon: rivals seek each other out); other prey only within the hunt range.
        if (current != null && IsPrey(creature, current) && (ThrumbroodQueens.AreRivals(creature, current) || Distance(creature, current) <= leash))
            return current;
        if (db.Mode == ThrumbroodMode.Guard)
        {
            var queen = mine.FirstOrDefault(c => (c.TryGetDataBlob<ThrumbroodDB>(out var thrumbroodDB) ? thrumbroodDB : throw new KeyNotFoundException(nameof(ThrumbroodDB))).IsQueen);
            if (queen != null && ThreatTo(queen, settings) is { } threat)
                return threat;
        }
        var shared = Pack(creature, mine, settings)
            .Where(c => c.Id != creature.Id && c.HasDataBlob<ThrumbroodCombatDB>())
            .Select(c => ShipById(creature, (c.TryGetDataBlob<ThrumbroodDB>(out var thrumbroodDB2) ? thrumbroodDB2 : throw new KeyNotFoundException(nameof(ThrumbroodDB))).TargetId))
            .FirstOrDefault(t => t != null && IsPrey(creature, t) && Distance(creature, t) <= leash);
        if (shared != null)
            return shared;
        double range = Math.Max(settings.NoticeRange_km * 1000, Reach(creature));
        return HostileShips(creature, range)
            .OrderBy(s => IsAttacking(s, creature.FactionOwnerID) ? 0 : 1)
            .ThenBy(s => Distance(creature, s))
            .ThenBy(s => s.Id)
            .FirstOrDefault();
    }

    /// <summary>
    /// The creature was hit and lives (from the damage applier): it is in a fight. A queen that is hit calls her guard: every creature
    /// of hers within <see cref="ThrumbroodSettings.GuardRadius_km"/> guards her.
    /// </summary>
    public static void Provoked(Entity creature)
    {
        if (!creature.IsValid || !creature.TryGetDataBlob<ThrumbroodDB>(out var db))
            return;
        var at = creature.StarSysDateTime;
        JoinFight(creature, at);
        if (!db.IsQueen)
            return;
        var settings = ThrumbroodFactory.FactionDBOf(creature).Settings;
        foreach (var sibling in creature.Manager!.GetAllEntitiesWithDataBlob<ThrumbroodDB>().Where(c => c.IsValid && c.Id != creature.Id && c.FactionOwnerID == creature.FactionOwnerID).OrderBy(c => c.Id).ToList())
        {
            if (Distance(sibling, creature) > settings.GuardRadius_km * 1000)
                continue;
            if (!sibling.TryGetDataBlob<ThrumbroodDB>(out var siblingThrumbroodDB)) throw new KeyNotFoundException(nameof(ThrumbroodDB));
            siblingThrumbroodDB.Mode = ThrumbroodMode.Guard;
            JoinFight(sibling, at);
        }
    }

    // ---------------- helpers ----------------

    /// <summary>The creature is in a fight: the combat pass runs for it.</summary>
    public static void JoinFight(Entity creature, DateTime at)
    {
        if (!creature.HasDataBlob<ThrumbroodCombatDB>())
            creature.SetDataBlob(new ThrumbroodCombatDB { Since = at });
    }

    /// <summary>The fight is over for the creature: weapons tight, and no more combat passes.</summary>
    public static void LeaveFight(Entity creature)
    {
        if (!creature.HasDataBlob<ThrumbroodCombatDB>())
            return;
        ThrumbroodWeapons.Cease(creature);
        creature.RemoveDataBlob<ThrumbroodCombatDB>();
    }

    /// <summary>An armed ship: firing, or with a weapon part (as healing and eating judge it, <see cref="ThrumbroodHealing.InCombat"/>).</summary>
    public static bool IsArmed(Entity ship)
        => ship.HasDataBlob<GenericFiringWeaponsDB>()
           || (ship.TryGetDataBlob<ComponentInstancesDB>(out var parts) && parts.TryGetComponentsByAttribute<GenericWeaponAtb>(out var weapons) && weapons.Count > 0);

    /// <summary>A ship whose fire control aims at a creature of <paramref name="factionId"/>.</summary>
    static bool IsAttacking(Entity ship, int factionId)
        => ship.TryGetDataBlob<ComponentInstancesDB>(out var parts)
           && parts.TryGetStates<FireControlAbilityState>(out List<FireControlAbilityState> fcs)
           && fcs.Any(fc => fc.Target != null && fc.Target.IsValid && fc.Target.FactionOwnerID == factionId && fc.Target.HasDataBlob<ThrumbroodDB>());

    /// <summary>Living mandibles or a ranged weapon organ.</summary>
    static bool CanAttack(Entity creature)
        => (creature.TryGetDataBlob<ThrumbroodDB>(out var creatureThrumbroodDB) ? creatureThrumbroodDB : throw new KeyNotFoundException(nameof(ThrumbroodDB))).Organs.Any(o => !o.Lost && o.Id == "mandibles") || Reach(creature) > 0;

    /// <summary>
    /// A target the creature may fight: a valid hostile ship in its system, not a colony (Q13), or a rival candidate when it is one
    /// itself (slice G). Wrecks are not ships.
    /// </summary>
    static bool IsPrey(Entity creature, Entity ship)
        => ship.IsValid && ship.Manager == creature.Manager && ship.HasDataBlob<ShipInfoDB>() && !ship.HasDataBlob<ColonyInfoDB>()
           && (MissileTargeting.IsHostileShip(creature.Manager!.Game, creature.FactionOwnerID, ship) || ThrumbroodQueens.AreRivals(creature, ship));

    /// <summary>Hostile ships within <paramref name="range_m"/> of the creature, nearest first.</summary>
    static List<Entity> HostileShips(Entity creature, double range_m)
        => MissileTargeting.HostileShipsNear(creature.Manager!, creature.FactionOwnerID, MoveMath.GetAbsolutePosition(creature), range_m, creature.Id)
            .Where(s => IsPrey(creature, s)).ToList();

    static bool ArmedEnemyNear(Entity creature, ThrumbroodSettings settings)
        => HostileShips(creature, settings.NoticeRange_km * 1000).Any(IsArmed);

    /// <summary>The creature's pack: those of its faction (not the queen) within <see cref="ThrumbroodSettings.PackRadius_km"/>, itself included.</summary>
    static List<Entity> Pack(Entity creature, List<Entity> mine, ThrumbroodSettings settings)
        => mine.Where(c => c.IsValid && (c.Id == creature.Id || (!(c.TryGetDataBlob<ThrumbroodDB>(out var thrumbroodDB) ? thrumbroodDB : throw new KeyNotFoundException(nameof(ThrumbroodDB))).IsQueen && Distance(creature, c) <= settings.PackRadius_km * 1000)))
            .OrderBy(c => c.Id).ToList();

    static double PackMass(Entity creature, List<Entity> mine, ThrumbroodSettings settings) => Pack(creature, mine, settings).Sum(MassOf);

    static double MassOf(Entity e) => e.TryGetDataBlob<MassVolumeDB>(out var mv) ? mv.MassDry : 0;

    static Entity? ShipById(Entity creature, int id)
        => id >= 0 && creature.Manager!.TryGetEntityById(id, out var e) && e.IsValid ? e : null;

    static Entity ParentOf(Entity e) => (e.TryGetDataBlob<PositionDB>(out var positionDB) ? positionDB : throw new KeyNotFoundException(nameof(PositionDB))).Parent ?? e;

    public static double Distance(Entity a, Entity b) => (MoveMath.GetAbsolutePosition(a) - MoveMath.GetAbsolutePosition(b)).Length();

    /// <summary>The farthest its ranged organs reach, m (no further than the sensor pits lock); 0 with none.</summary>
    public static double Reach(Entity creature)
    {
        var fc = FireControl(creature);
        if (fc == null || !creature.TryGetDataBlob<ComponentInstancesDB>(out var parts)
            || !parts.TryGetStates<WeaponState>(out List<WeaponState> weapons))
            return 0;
        double reach = weapons.Where(w => w.ComponentInstance.IsWorking).Select(PlanetaryDefenceProcessor.ReachM).DefaultIfEmpty(0).Max();
        if (fc.ComponentInstance.Design.TryGetAttribute<BeamFireControlAtbDB>(out var director) && director.Range > 0)
            reach = Math.Min(reach, director.Range * 1e6);
        return reach;
    }

    static FireControlAbilityState? FireControl(Entity creature)
        => creature.TryGetDataBlob<ComponentInstancesDB>(out var parts) && parts.TryGetStates<FireControlAbilityState>(out List<FireControlAbilityState> fcs)
            ? fcs.Where(f => f.ComponentInstance.IsWorking).OrderBy(f => f.ComponentInstance.SlotId, StringComparer.Ordinal).FirstOrDefault()
            : null;

    /// <summary>True while a movement order is queued for the creature (it is on its way): no new move is ordered.</summary>
    internal static bool Moving(Entity creature)
        => creature.TryGetDataBlob<ActionQueueDB>(out var queue)
           && queue.ActionList.Any(a => (a.ActionLanes & EntityAction.ActionLaneTypes.Movement) != 0 && !a.PollFinished());

    /// <summary>
    /// Orders the creature to a body (a rock, the queen's body, a jump point) with the ordinary move planner, as an NPC planner does
    /// (not through the player's command path). A move that cannot be planned leaves its reason in <see cref="ThrumbroodDB.MoveNote"/>
    /// and is not tried again for that body until the target changes or <see cref="ThrumbroodSettings.MoveRetry_days"/> have passed
    /// (<see cref="Plan"/>). A move to another body (a carrier that was grazing and now goes to the candidate) is tried at once.
    /// </summary>
    internal static void MoveToBody(Entity creature, ThrumbroodDB db, Entity? body)
    {
        if (body == null || body == creature || (db.MoveNote != "" && db.MoveNoteBodyId == body.Id) || Moving(creature))
            return;
        try
        {
            if (creature.HasDataBlob<NewtonThrustAbilityDB>())
                NewtonionMovementProcessor.UpdateNewtonThrustAbilityDB(creature);
            if (!MovePlanner.TryBuildMoveActions(creature, body, out var actions, out var reason))
            {
                Refused(db, body, string.IsNullOrEmpty(reason) ? "no move" : reason);
                return;
            }
            db.MoveNote = "";
            db.MoveNoteAt = null;
            db.MoveNoteBodyId = -1;
            foreach (var action in actions)
                creature.Manager!.Game.OrderHandler.HandleOrder(action);
        }
        catch (Exception e)
        {
            Refused(db, body, "move failed: " + e.Message);
        }
    }

    static void Refused(ThrumbroodDB db, Entity body, string why)
    {
        if (db.MoveNoteBodyId != body.Id)
            db.MoveNoteAt = null; // a new refusal: Plan stamps it, and the retry time starts there
        db.MoveNote = why;
        db.MoveNoteBodyId = body.Id;
    }

    /// <summary>
    /// Closes on a moving target with the existing intercept order (<see cref="ThrustToTargetCmd"/>, "Intercept/Collide"), once: not
    /// while a move is under way. Needs a reaction drive with Δv (biomass in the stores).
    /// </summary>
    internal static void Intercept(Entity creature, ThrumbroodDB db, Entity target)
    {
        if (Moving(creature))
            return;
        if (!creature.TryGetDataBlob<NewtonThrustAbilityDB>(out var drive) || !(drive.ThrustInNewtons > 0))
        {
            db.MoveNote = "no drive";
            return;
        }
        // The drive burns the biomass in the stores (its fuel type): what a meal put there is counted now.
        NewtonionMovementProcessor.UpdateNewtonThrustAbilityDB(creature);
        if (!(drive.DeltaV > ThrustToTargetCmd.MinDeltaV_ms))
        {
            db.MoveNote = "no biomass to burn";
            return;
        }
        if (drive.PowerDraw_kW > 0 && !(ThrumbroodOrgans.PowerThrottle(creature) > 0))
        {
            db.MoveNote = "no power for drive";
            return;
        }
        try
        {
            creature.Manager!.Game.OrderHandler.HandleOrder(ThrustToTargetCmd.CreateCommand(creature.FactionOwnerID, creature, creature.StarSysDateTime, target));
        }
        catch (Exception e)
        {
            db.MoveNote = "intercept failed: " + e.Message;
        }
    }

    /// <summary>Through the jump point (item 19: the jump organ must carry the creature, and its store pay the energy).</summary>
    static void Jump(Entity creature, ThrumbroodDB db, Entity gate)
    {
        if (Moving(creature) || !gate.TryGetDataBlob<JumpPointDB>(out var jumpPoint))
            return;
        try
        {
            creature.Manager!.Game.OrderHandler.HandleOrder(ShipJumpAction.Create(creature, jumpPoint));
        }
        catch (Exception e)
        {
            db.MoveNote = "jump failed: " + e.Message;
        }
    }
}
