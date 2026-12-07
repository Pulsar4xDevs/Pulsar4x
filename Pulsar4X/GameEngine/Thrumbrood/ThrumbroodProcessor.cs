using System;
using System.Linq;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;
using Pulsar4X.Movement;

namespace Pulsar4X.Thrumbrood;

/// <summary>
/// The daily Thrumbrood pass for one system (docs/plans/thrumbrood.md, section 3). For each faction, a queen accrues
/// her reserve and spawns a larva when the interval, her reserve and the system cap allow it. A system with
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

    /// <summary>Accrues the queen's reserve, then spawns one larva if the interval, the reserve and the cap allow.</summary>
    static void QueenStep(Entity queen, int countInSystem, DateTime at)
    {
        var db = queen.GetDataBlob<ThrumbroodDB>();
        var settings = ThrumbroodFactory.FactionDBOf(queen).Settings;
        double days = (at - db.LastStepAt).TotalDays;
        if (days > 0)
        {
            db.SpawnReserve_kg += days * settings.QueenReservePerDay_kg;
            db.LastStepAt = at;
        }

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
