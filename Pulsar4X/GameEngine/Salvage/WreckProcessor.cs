using System;
using System.Linq;
using System.Collections.Generic;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;
using Pulsar4X.Storage;

namespace Pulsar4X.Salvage;

/// <summary>
/// The daily pass over a system's wrecks (docs/plans/wrecks-salvage-spec.md, spec items 4 and 7): each cools, and while the
/// system holds more than <see cref="WreckRules.MaxWrecksPerSystem"/> wrecks the excess ones (lightest first, then oldest, then
/// lowest id) lose <see cref="WreckRules.ExcessDecayPerDay"/> of their mass a day and are removed when nothing is left.
/// At the cap or under it no wreck decays. Runs at a 12 h offset, as the other daily passes.
/// </summary>
public class WreckProcessor : IFullRateHotloopProcessor
{
    public TimeSpan RunFrequency { get; } = TimeSpan.FromDays(1);
    public TimeSpan FirstRunOffset { get; } = TimeSpan.FromHours(12);
    public Type GetParameterType { get; } = typeof(WreckDB);

    public void Init(Game game) { }

    public void ProcessEntity(Entity entity, int deltaSeconds)
    {
        if (entity.IsValid && Wrecks.IsWreck(entity))
            Wrecks.Cool(entity, entity.StarSysDateTime);
    }

    public int ProcessManager(EntityManager manager, int deltaSeconds)
    {
        var wrecks = manager.GetAllEntitiesWithDataBlob<WreckDB>().Where(w => w.IsValid).ToList();
        foreach (var wreck in wrecks)
            Wrecks.Cool(wreck, wreck.StarSysDateTime);
        Decay(wrecks, RunFrequency.TotalDays);
        return wrecks.Count;
    }

    /// <summary>The excess wrecks over the cap decay by <paramref name="days"/> worth; spent ones are removed.</summary>
    public static void Decay(System.Collections.Generic.List<Entity> wrecks, double days)
    {
        int excess = wrecks.Count - WreckRules.MaxWrecksPerSystem;
        if (excess <= 0)
            return;
        var decaying = wrecks
            .OrderBy(w => Wrecks.MassKg(w))
            .ThenBy(w => (w.TryGetDataBlob<WreckDB>(out var wreckDB) ? wreckDB : throw new KeyNotFoundException(nameof(WreckDB))).DiedAt)
            .ThenBy(w => w.Id)
            .Take(excess)
            .ToList();
        foreach (var wreck in decaying)
        {
            if (!wreck.TryGetDataBlob<WreckDB>(out var db)) throw new KeyNotFoundException(nameof(WreckDB));
            Wrecks.Take(wreck, WreckRules.ExcessDecayPerDay * db.InitialMassKg * days, WreckTakeOrder.Decay);
            // Crew still aboard a wreck that is falling apart are lost with it; a spent wreck goes.
            if (db.Parts.Count == 0 && db.HullMassKg < 1 && Wrecks.CargoMassKg(wreck) <= 0)
                db.CrewAboard = 0;
            Wrecks.RemoveIfSpent(wreck, "has broken up and drifted apart");
        }
    }
}

/// <summary>Removes dumped cargo crates <see cref="WreckRules.CrateLifetimeDays"/> after they were thrown clear (spec item 5). Daily.</summary>
public class CrateExpiryProcessor : IFullRateHotloopProcessor
{
    public TimeSpan RunFrequency { get; } = TimeSpan.FromDays(1);
    public TimeSpan FirstRunOffset { get; } = TimeSpan.FromHours(12);
    public Type GetParameterType { get; } = typeof(CargoCrateDB);

    public void Init(Game game) { }

    public void ProcessEntity(Entity entity, int deltaSeconds)
    {
        if (entity.IsValid && Expired(entity, entity.StarSysDateTime))
            entity.Destroy();
    }

    public int ProcessManager(EntityManager manager, int deltaSeconds)
    {
        var crates = manager.GetAllEntitiesWithDataBlob<CargoCrateDB>().ToList();
        foreach (var crate in crates)
            ProcessEntity(crate, deltaSeconds);
        return crates.Count;
    }

    /// <summary>True when the crate is past its lifetime and no transfer is taking from it.</summary>
    public static bool Expired(Entity crate, DateTime now)
        => crate.TryGetDataBlob<CargoCrateDB>(out var db) && !crate.HasDataBlob<CargoTransferDB>()
           && (now - db.CreatedAt).TotalDays >= WreckRules.CrateLifetimeDays;
}
