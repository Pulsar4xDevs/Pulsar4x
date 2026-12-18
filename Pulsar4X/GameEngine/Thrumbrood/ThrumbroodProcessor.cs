using System;
using System.Linq;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Interfaces;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;

namespace Pulsar4X.Thrumbrood;

/// <summary>
/// The daily Thrumbrood pass for one system (docs/plans/thrumbrood.md, sections 3–5). Each creature eats the asteroid
/// it is at (with mandibles), and a queen's reserve grows from her solar intake. For each faction, the queen spawns a
/// larva when the interval, her reserve and the system cap allow it. A system with
/// Thrumbrood but no queen grows a new one from its biggest creature. The processor is found by
/// <see cref="ProcessorManager"/>'s reflection scan and does nothing in a game with no Thrumbrood.
/// </summary>
public class ThrumbroodProcessor : IHotloopProcessor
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
            var queen = mine.FirstOrDefault(c => c.GetDataBlob<ThrumbroodDB>().IsQueen);
            if (queen != null)
                QueenStep(queen, mine.Count, at);
            else
                GrowQueen(mine, at);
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
        var db = creature.GetDataBlob<ThrumbroodDB>();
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
            db.SpawnReserve_kg += SolarKW(creature) * 24 * days * settings.ReserveKgPerKWh;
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

    /// <summary>
    /// Bites the mandibles' rate × days of minerals off the creature's food (<see cref="FoodFor"/>), lowest mineral id
    /// first, through <see cref="MiningHelper.Deplete"/> as mines do, and feeds the creature the eaten mass ×
    /// <see cref="ThrumbroodSettings.AsteroidGrowthYield"/>. Returns the kg eaten.
    /// </summary>
    internal static double Eat(Entity creature, double days, ThrumbroodSettings settings)
    {
        double bite = ThrumbroodOrgans.BitePerDay(creature) * days;
        if (!(bite > 0))
            return 0;
        var rock = FoodFor(creature, settings);
        if (rock == null)
            return 0;
        var minerals = rock.GetDataBlob<MineralsDB>();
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
        ThrumbroodGrowth.Feed(creature, eaten * settings.AsteroidGrowthYield);
        return eaten;
    }

    /// <summary>
    /// What the creature can eat: the body it orbits, when that is an edible type with minerals; else the nearest such
    /// body within <see cref="ThrumbroodSettings.EatRange_km"/> of where it is now. Null when there is none. It reads
    /// positions only; going to a rock is not part of this slice.
    /// </summary>
    public static Entity? FoodFor(Entity creature, ThrumbroodSettings settings)
    {
        var position = creature.GetDataBlob<PositionDB>();
        if (position.Parent != null && IsEdible(position.Parent, settings))
            return position.Parent;
        double range_m = settings.EatRange_km * 1000;
        return creature.Manager!.GetAllEntitiesWithDataBlob<MineralsDB>()
            .Where(b => b.IsValid && IsEdible(b, settings) && b.HasDataBlob<PositionDB>())
            .Select(b => (body: b, distance: Vector3.Distance(position.AbsolutePosition, b.GetDataBlob<PositionDB>().AbsolutePosition)))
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
        var data = creature.GetFactionOwner.GetDataBlob<FactionInfoDB>().Data;
        if (data.CargoGoods.GetMinerals().TryGetValue(mineralId, out var mineral) && mineral.MassPerUnit > 0)
            return mineral.MassPerUnit;
        if (data.LockedCargoGoods.GetMinerals().TryGetValue(mineralId, out mineral) && mineral.MassPerUnit > 0)
            return mineral.MassPerUnit;
        return 1;
    }

    /// <summary>Spawns one larva if the interval, the reserve and the cap allow.</summary>
    static void QueenStep(Entity queen, int countInSystem, DateTime at)
    {
        var db = queen.GetDataBlob<ThrumbroodDB>();
        var settings = ThrumbroodFactory.FactionDBOf(queen).Settings;
        var parent = queen.GetDataBlob<PositionDB>().Parent;
        if (parent == null
            || at < db.NextSpawnAt
            || db.SpawnReserve_kg < settings.SpawnMassCost_kg
            || countInSystem >= settings.MaxPerSystem)
            return;
        db.SpawnReserve_kg -= settings.SpawnMassCost_kg;
        db.NextSpawnAt = at + TimeSpan.FromDays(settings.SpawnInterval_days);
        ThrumbroodFactory.SpawnLarva(queen.Manager!.Game.Factions[queen.FactionOwnerID], parent);
    }

    /// <summary>
    /// No queen here: the creature already growing into one is crowned when its time is up. If none is growing, the
    /// biggest one (stage, then growth, then lowest id) starts.
    /// </summary>
    static void GrowQueen(System.Collections.Generic.List<Entity> mine, DateTime at)
    {
        var candidate = mine.FirstOrDefault(c => c.GetDataBlob<ThrumbroodDB>().QueenGrowthStartedAt != null);
        if (candidate == null)
        {
            candidate = mine
                .OrderByDescending(c => c.GetDataBlob<ThrumbroodDB>().Stage)
                .ThenByDescending(c => c.GetDataBlob<ThrumbroodDB>().GrowthMass_kg)
                .ThenBy(c => c.Id)
                .First();
            candidate.GetDataBlob<ThrumbroodDB>().QueenGrowthStartedAt = at;
            return;
        }
        var settings = ThrumbroodFactory.FactionDBOf(candidate).Settings;
        if ((at - candidate.GetDataBlob<ThrumbroodDB>().QueenGrowthStartedAt!.Value).TotalDays >= settings.NewQueenGrowth_days)
            ThrumbroodFactory.TryMakeQueen(candidate, at);
    }
}
