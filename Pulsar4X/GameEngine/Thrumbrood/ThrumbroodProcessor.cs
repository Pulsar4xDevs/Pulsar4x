using System;
using System.Linq;
using System.Collections.Generic;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Interfaces;
using Pulsar4X.JumpPoints;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Salvage;

namespace Pulsar4X.Thrumbrood;

/// <summary>
/// The daily Thrumbrood pass for one system (docs/plans/thrumbrood.md, sections 3–5). Each creature eats the asteroid
/// it is at (with mandibles), and a queen's reserve grows from her solar intake. For each faction, the queen spawns a
/// larva when the interval, her reserve and the system cap allow it. A system with
/// Thrumbrood but no queen grows a new one (<see cref="ThrumbroodQueens"/>). Then each creature's mode for the day (<see cref="ThrumbroodAI"/>). The processor is found by
/// <see cref="ProcessorManager"/>'s reflection scan and does nothing in a game with no Thrumbrood.
/// </summary>
public class ThrumbroodProcessor : IFullRateHotloopProcessor
{
    public TimeSpan RunFrequency => ThrumbroodSettings.ProcessorRunFrequency;

    public TimeSpan FirstRunOffset => ThrumbroodSettings.ProcessorFirstRunOffset;

    public Type GetParameterType => typeof(ThrumbroodDB);

    public void Init(Game game) { }

    public void ProcessEntity(Entity entity, int deltaSeconds)
    {
        if (entity.Manager != null)
            Step(entity.Manager, entity.Manager.StarSysDateTime);
    }

    public int ProcessManager(EntityManager manager, int deltaSeconds)
    {
        return Step(manager, manager.StarSysDateTime);
    }

    /// <summary>One pass over the system at <paramref name="at"/>. Returns the number of creatures it found.</summary>
    public static int Step(EntityManager system, DateTime at)
    {
        // A creature destroyed this step stays in the manager until the step ends; it no longer counts.
        var creatures = system.GetAllEntitiesWithDataBlob<ThrumbroodDB>().Where(e => e.IsValid).OrderBy(e => e.Id).ToList();
        foreach (var creature in creatures)
            CreatureStep(creature, at);
        creatures = creatures.Where(e => e.IsValid).ToList(); // the dead are gone
        foreach (int factionId in creatures.Select(c => c.FactionOwnerID).Distinct().ToList())
        {
            var mine = creatures.Where(c => c.FactionOwnerID == factionId).ToList();
            var queen = mine.FirstOrDefault(c => (c.TryGetDataBlob<ThrumbroodDB>(out var thrumbroodDB) ? thrumbroodDB : throw new KeyNotFoundException(nameof(ThrumbroodDB))).IsQueen);
            if (queen != null)
                QueenStep(queen, mine.Count, at);
            else
                ThrumbroodQueens.GrowQueen(mine, at);
            // Slice E: each creature's mode and move for the day.
            ThrumbroodAI.Plan(mine.Where(c => c.IsValid).ToList(), queen, at);
        }
        return creatures.Count;
    }

    /// <summary>
    /// The days since the creature's last pass: a queen's reserve grows from her solar intake, and a creature with
    /// mandibles eats the asteroid it is at. A slice-1 creature first gets its organs' components. A creature the kill rule finds
    /// dead (starving included) goes first.
    /// </summary>
    static void CreatureStep(Entity creature, DateTime at)
    {
        if (!creature.TryGetDataBlob<ThrumbroodDB>(out var db)) throw new KeyNotFoundException(nameof(ThrumbroodDB));
        var settings = ThrumbroodFactory.FactionDBOf(creature).Settings;
        bool organLost = ThrumbroodOrgans.Sync(creature, db, settings);
        if (ThrumbroodBody.IsDead(creature, db, checkStarving: true))
        {
            ThrumbroodBody.Kill(creature);
            return;
        }
        // An organ found gone, or an older save's creature with no body yet: a growth step.
        if (organLost || ThrumbroodBody.BodyOf(creature) == null)
            ThrumbroodBody.Step(creature, db, settings);
        double days = (at - db.LastStepAt).TotalDays;
        if (!(days > 0))
            return;
        db.LastStepAt = at;
        // Slice F: the pool pays for healing; a lost organ that grew back whole is installed, and that is a growth step.
        if (ThrumbroodHealing.Heal(creature, db, settings, days))
        {
            ThrumbroodOrgans.Sync(creature, db, settings);
            ThrumbroodBody.Step(creature, db, settings);
        }
        if (db.IsQueen)
            ThrumbroodGrowth.AddToReserve(db, SolarKW(creature) * 24 * days * settings.ReserveKgPerKWh, settings);
        Eat(creature, days, settings);
        ThrumbroodWeapons.GrowSpines(creature, db, settings, days);
    }

    /// <summary>
    /// kW the creature's solar organs take in where it is now, from every star in the system
    /// (<see cref="EnergyGenHotloopProcessor.SolarAt"/>: inverse-square fall-off with distance).
    /// </summary>
    public static double SolarKW(Entity creature)
    {
        var panels = ThrumbroodOrgans.SolarPanels(creature);
        if (panels.Length == 0 || !creature.TryGetDataBlob<PositionDB>(out var position))
            return 0;
        return EnergyGenHotloopProcessor.SolarAt(creature.Manager!, position.AbsolutePosition, panels);
    }

    /// <summary>One food a day: a wreck it can eat (<see cref="EatWreck"/>) before a rock (<see cref="EatRock"/>). Returns the kg eaten.</summary>
    internal static double Eat(Entity creature, double days, ThrumbroodSettings settings)
    {
        double eaten = EatWreck(creature, days, settings);
        return eaten > 0 ? eaten : EatRock(creature, days, settings);
    }

    /// <summary>The creature's living mandibles, kg.</summary>
    static double MandibleMass(ThrumbroodDB db)
        => db.Organs.Where(o => !o.Lost && o.Id == "mandibles").Sum(o => o.Mass_kg);

    /// <summary>
    /// The nearest wreck within <see cref="ThrumbroodSettings.BiteRange_m"/> of the creature (ties by id), or null. Until the AI moves
    /// them, creatures eat only the wrecks beside them (plan default 8).
    /// </summary>
    public static Entity? WreckFor(Entity creature, ThrumbroodSettings settings, double range_m)
    {
        var here = MoveMath.GetAbsolutePosition(creature);
        return creature.Manager!.GetAllEntitiesWithDataBlob<WreckDB>()
            .Where(Wrecks.IsWreck)
            .Select(w => (wreck: w, distance: (MoveMath.GetAbsolutePosition(w) - here).Length()))
            .Where(p => p.distance <= range_m)
            .OrderBy(p => p.distance).ThenBy(p => p.wreck.Id)
            .Select(p => p.wreck)
            .FirstOrDefault();
    }

    /// <summary>
    /// Slice D: a creature with living mandibles eats the nearest wreck within its bite range, when no hostile armed ship is within
    /// <see cref="ThrumbroodSettings.WreckSafeRange_km"/> (<see cref="ThrumbroodHealing.InCombat"/>). It takes 1 000 kg × days × 24 /
    /// <see cref="ThrumbroodSettings.WreckEatTime_hours"/> × mandible mass / <see cref="ThrumbroodSettings.NewOrganMass_kg"/> through
    /// <see cref="Wrecks.Take"/> (<see cref="WreckTakeOrder.Eat"/>), and is fed that × <see cref="ThrumbroodSettings.SiblingGrowthYield"/>
    /// for a wreck of its own faction, else × <see cref="ThrumbroodSettings.WreckGrowthYield"/>. Each whole part eaten may teach the
    /// faction a new organ (<see cref="Harvest"/>). An eaten-out wreck is removed. Returns the kg eaten.
    /// </summary>
    public static double EatWreck(Entity creature, double days, ThrumbroodSettings settings)
    {
        if (!creature.TryGetDataBlob<ThrumbroodDB>(out var db)) throw new KeyNotFoundException(nameof(ThrumbroodDB));
        double mandibles = MandibleMass(db);
        if (!(mandibles > 0) || !(days > 0) || !(settings.WreckEatTime_hours > 0) || !(settings.NewOrganMass_kg > 0))
            return 0;
        var wreck = WreckFor(creature, settings, settings.BiteRange_m);
        if (wreck == null || ThrumbroodHealing.InCombat(creature, settings))
            return 0;
        return EatFrom(creature, wreck, 1_000 * days * 24 / settings.WreckEatTime_hours * mandibles / settings.NewOrganMass_kg, settings);
    }

    /// <summary>Takes up to <paramref name="kg"/> off <paramref name="wreck"/> for <paramref name="creature"/> and feeds it (see <see cref="EatWreck"/>).</summary>
    internal static double EatFrom(Entity creature, Entity wreck, double kg, ThrumbroodSettings settings)
    {
        if (!wreck.TryGetDataBlob<WreckDB>(out var wreckDB)) throw new KeyNotFoundException(nameof(WreckDB));
        double yield = wreckDB.FormerOwnerId == creature.FactionOwnerID ? settings.SiblingGrowthYield : settings.WreckGrowthYield;
        var take = Wrecks.Take(wreck, kg, WreckTakeOrder.Eat);
        foreach (var part in take.Parts)
            Harvest(creature, part, settings);
        Wrecks.RemoveIfSpent(wreck, "was eaten");
        if (take.TakenKg > 0)
            ThrumbroodQueens.Eaten(creature, take.TakenKg * yield, settings);
        return take.TakenKg;
    }

    /// <summary>
    /// Slice D, harvesting (thrumbrood.md section 6): a whole jump drive eaten rolls <see cref="ThrumbroodSettings.HarvestChance_Jump"/>
    /// on the system's stream, and a fuelled reactor <see cref="ThrumbroodSettings.HarvestChance_Reactor"/>, once per part. A success
    /// teaches the whole faction to grow that organ and is logged once.
    /// </summary>
    static void Harvest(Entity creature, WreckPart part, ThrumbroodSettings settings)
    {
        var factionDB = ThrumbroodFactory.FactionDBOf(creature);
        var rng = creature.Manager!.RNG;
        string? learned = null;
        if (part.Design.HasAttribute<JumpDriveAtb>() && rng.NextDouble() < settings.HarvestChance_Jump && !factionDB.CanGrowJumpDrive)
        {
            factionDB.CanGrowJumpDrive = true;
            learned = "a jump organ";
        }
        if (part.Design.TryGetAttribute<EnergyGenerationAtb>(out var gen) && !string.IsNullOrEmpty(gen.FuelType) && gen.FuelUsedAtMax > 0
            && rng.NextDouble() < settings.HarvestChance_Reactor && !factionDB.CanGrowReactor)
        {
            factionDB.CanGrowReactor = true;
            learned = learned == null ? "a reactor organ" : learned + " and a reactor organ";
        }
        if (learned != null)
            creature.Manager.Game.Events.Publish(Event.Create(EventType.ThrumbroodHarvest, creature.StarSysDateTime,
                $"{creature.GetDefaultName()} ate a {part.Design.Name}: the Thrumbrood can now grow {learned}.",
                creature.FactionOwnerID, creature.Manager.ManagerID, creature.Id));
    }

    /// <summary>
    /// Bites the mandibles' rate × days of minerals off the creature's food (<see cref="FoodFor"/>), lowest mineral id
    /// first, through <see cref="MiningHelper.Deplete"/> as mines do, and feeds the creature the eaten mass ×
    /// <see cref="ThrumbroodSettings.AsteroidGrowthYield"/>. A creature with no living mandibles (a larva below stage 4) grazes
    /// at <see cref="ThrumbroodSettings.LarvaGraze_kgPerDay"/> instead. Returns the kg eaten.
    /// </summary>
    internal static double EatRock(Entity creature, double days, ThrumbroodSettings settings)
    {
        if (!creature.TryGetDataBlob<ThrumbroodDB>(out var db)) throw new KeyNotFoundException(nameof(ThrumbroodDB));
        double perDay = MandibleMass(db) > 0 ? ThrumbroodOrgans.BitePerDay(creature) : settings.LarvaGraze_kgPerDay;
        double bite = perDay * days;
        if (!(bite > 0))
            return 0;
        var rock = FoodFor(creature, settings);
        if (rock == null)
            return 0;
        if (!rock.TryGetDataBlob<MineralsDB>(out var minerals)) throw new KeyNotFoundException(nameof(MineralsDB));
        double eaten = 0;
        foreach (var (id, deposit) in minerals.Minerals.OrderBy(kv => kv.Key).ToList())
        {
            if (deposit == null || deposit.Amount.Actual <= 0)
                continue;
            double unitMass = MineralMass(creature, id);
            long units = Math.Min(deposit.Amount.Actual, (long)Math.Floor((bite - eaten) / unitMass + 1e-9));
            if (units <= 0)
                continue;
            MiningHelper.Deplete(deposit, units);
            eaten += units * unitMass;
        }
        ThrumbroodQueens.Eaten(creature, eaten * settings.AsteroidGrowthYield, settings);
        return eaten;
    }

    /// <summary>
    /// What the creature can eat: the body it orbits, when that is an edible type with minerals; else the nearest such
    /// body within <see cref="ThrumbroodSettings.EatRange_km"/> of where it is now. Null when there is none. It reads
    /// positions only; going to a rock is not part of this slice.
    /// </summary>
    public static Entity? FoodFor(Entity creature, ThrumbroodSettings settings)
    {
        if (!creature.TryGetDataBlob<PositionDB>(out var position)) throw new KeyNotFoundException(nameof(PositionDB));
        if (position.Parent != null && IsEdible(position.Parent, settings))
            return position.Parent;
        double range_m = settings.EatRange_km * 1000;
        return creature.Manager!.GetAllEntitiesWithDataBlob<MineralsDB>()
            .Where(b => b.IsValid && IsEdible(b, settings) && b.HasDataBlob<PositionDB>())
            .Select(b => (body: b, distance: Vector3.Distance(position.AbsolutePosition, (b.TryGetDataBlob<PositionDB>(out var positionDB) ? positionDB : throw new KeyNotFoundException(nameof(PositionDB))).AbsolutePosition)))
            .Where(p => p.distance <= range_m)
            .OrderBy(p => p.distance)
            .ThenBy(p => p.body.Id)
            .Select(p => p.body)
            .FirstOrDefault();
    }

    static bool IsEdible(Entity body, ThrumbroodSettings settings)
        => body.HasDataBlob<MineralsDB>()
           && body.TryGetDataBlob<SystemBodyInfoDB>(out var info)
           && settings.EdibleBodyTypes.Contains(info.BodyType);

    /// <summary>kg per unit of a mineral (1 for every basemod mineral; 1 when the faction does not know it).</summary>
    static double MineralMass(Entity creature, int mineralId)
    {
        if (!creature.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionInfoDB.Data;
        if (data.CargoGoods.GetMinerals().TryGetValue(mineralId, out var mineral) && mineral.MassPerUnit > 0)
            return mineral.MassPerUnit;
        if (data.LockedCargoGoods.GetMinerals().TryGetValue(mineralId, out mineral) && mineral.MassPerUnit > 0)
            return mineral.MassPerUnit;
        return 1;
    }

    /// <summary>
    /// Spawns one larva if the interval, the reserve and the cap allow. A queen crowned on her way somewhere (a candidate
    /// that was grazing) waits until the move is over, so her larvae are born round the body she settles at, not round
    /// whatever her transfer orbit is parented to.
    /// </summary>
    static void QueenStep(Entity queen, int countInSystem, DateTime at)
    {
        if (!queen.TryGetDataBlob<ThrumbroodDB>(out var db)) throw new KeyNotFoundException(nameof(ThrumbroodDB));
        var settings = ThrumbroodFactory.FactionDBOf(queen).Settings;
        if (!queen.TryGetDataBlob<PositionDB>(out var queenPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        var parent = queenPositionDB.Parent;
        if (parent == null
            || ThrumbroodAI.Moving(queen)
            || at < db.NextSpawnAt
            || db.SpawnReserve_kg < settings.SpawnMassCost_kg
            || countInSystem >= settings.MaxPerSystem)
            return;
        db.SpawnReserve_kg -= settings.SpawnMassCost_kg;
        db.NextSpawnAt = at + TimeSpan.FromDays(settings.SpawnInterval_days);
        ThrumbroodFactory.SpawnLarva(queen.Manager!.Game.Factions[queen.FactionOwnerID], parent);
    }
}
