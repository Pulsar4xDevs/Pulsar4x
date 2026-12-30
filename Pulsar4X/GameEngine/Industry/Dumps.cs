using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Pulsar4X.Api;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Interfaces;
using Pulsar4X.Storage;

namespace Pulsar4X.Industry;

/// <summary>A dump / landfill: kilograms of scrap and residue it can hold outside the warehouse.</summary>
public class DumpAtb : IComponentDesignAttribute
{
    public double CapacityKg { get; set; }

    public DumpAtb() { }

    public DumpAtb(double capacityKg)
    {
        CapacityKg = double.IsFinite(capacityKg) ? Math.Max(0, capacityKg) : 0;
    }

    public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance) { }
    public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance) { }

    public string AtbName() => "Dump";

    public string AtbDescription() => $"Stockpiles {CapacityKg / 1000:N0} t of scrap and recycler residue outside the warehouse.";
}

/// <summary>
/// What a colony's dumps hold, by cargo id: kilograms and each pile's blend. Outside general storage: dumped goods take no
/// warehouse room and are not for sale until they are taken back out (<see cref="Dumps"/>).
/// </summary>
public class ColonyDumpDB : BaseDataBlob
{
    [JsonProperty]
    public Dictionary<string, long> Kg { get; private set; } = new(StringComparer.Ordinal);

    [JsonProperty]
    public Dictionary<string, Dictionary<string, double>> Blend { get; private set; } = new(StringComparer.Ordinal);

    [JsonIgnore]
    public long TotalKg => Kg.Values.Sum();

    public override object Clone()
    {
        var copy = new ColonyDumpDB();
        foreach (var (id, kg) in Kg)
            copy.Kg[id] = kg;
        foreach (var (id, mix) in Blend)
            copy.Blend[id] = new Dictionary<string, double>(mix);
        return copy;
    }
}

/// <summary>
/// The scrap cap and the colony dump (industry progression plan §4.2, rule 4: no by-product floods). Once a day scrap and
/// residue in the warehouse above their cap (the good's IndustryMax, else <see cref="ScrapCapKg"/> / <see cref="ResidueCapKg"/>)
/// go to the colony's dumps with their blend; what the dumps cannot take is written off. When a queued recipe needs a dumped
/// good and the warehouse is short, the dump gives it back, blend and all, up to the cap.
/// </summary>
public static class Dumps
{
    /// <summary>Scrap a colony keeps in the warehouse with no IndustryMax set, kg.</summary>
    public const long ScrapCapKg = 50_000;
    /// <summary>Residue a colony keeps in the warehouse with no IndustryMax set, kg.</summary>
    public const long ResidueCapKg = 10_000;

    /// <summary>The goods the dump takes.</summary>
    public static readonly string[] DumpedIds = { BlendMath.ScrapId, BlendMath.ResidueId };

    /// <summary>The warehouse cap of a dumped good, kg: its IndustryMax when set, else the default.</summary>
    public static long Cap(Entity colony, string id)
    {
        if (Pulsar4X.Logistics.StockRules.PassiveCap(colony, id) is long make)
            return make * Math.Max(1, Pulsar4X.Logistics.StockRules.Item(colony, id)?.MassPerUnit ?? 1);
        if (Pulsar4X.Logistics.StockRules.Get(colony, id)?.IndustryMax is long max)
            return max;
        return DefaultCap(id);
    }

    /// <summary>The warehouse cap of a dumped good with no rule, kg.</summary>
    public static long DefaultCap(string id) => id == BlendMath.ResidueId ? ResidueCapKg : ScrapCapKg;

    /// <summary>Dump capacity of the colony, kg: each enabled, working dump's capacity.</summary>
    public static double Capacity(Entity colony)
    {
        if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var instances))
            return 0;
        double total = 0;
        foreach (var design in instances.GetDesignsByType(typeof(DumpAtb)))
        {
            var atb = design.GetAttribute<DumpAtb>();
            foreach (var unit in instances.GetComponentsBySpecificDesign(design.UniqueID))
                if (unit.IsEnabled)
                    total += atb.CapacityKg;
        }
        return total;
    }

    /// <summary>Kilograms of a good in the colony's dumps.</summary>
    public static long Held(Entity colony, string id)
        => colony.TryGetDataBlob<ColonyDumpDB>(out var db) && db.Kg.TryGetValue(id, out var kg) ? kg : 0;

    /// <summary>The blend of a dumped good, or empty.</summary>
    public static IReadOnlyDictionary<string, double> BlendOf(Entity colony, string id)
        => colony.TryGetDataBlob<ColonyDumpDB>(out var db) && db.Blend.TryGetValue(id, out var mix) ? mix : new Dictionary<string, double>();

    /// <summary>
    /// The daily pass: takes back what queued jobs need, then moves each dumped good above its cap to the dumps and writes off
    /// what they cannot hold. Returns kg written off.
    /// </summary>
    public static long RunDay(Entity colony)
    {
        if (Info(colony) is not { } info || !colony.TryGetDataBlob<CargoStorageDB>(out var storage))
            return 0;
        long lost = 0;
        foreach (var id in DumpedIds)
        {
            if (info.Data.CargoGoods.GetAny(id) is not { MassPerUnit: > 0 } good)
                continue;
            Reclaim(colony, storage, good, Needed(colony, id));
            long cap = Cap(colony, id);
            long have = storage.GetUnitsStored(good, false) * good.MassPerUnit;
            if (have > cap)
                lost += Dump(colony, storage, good, (have - cap) / good.MassPerUnit);
        }
        return lost;
    }

    /// <summary>
    /// Moves units of a blended good from the warehouse into the dumps, with the pile's blend; what does not fit is written off.
    /// Returns kg written off.
    /// </summary>
    public static long Dump(Entity colony, CargoStorageDB storage, ICargoable good, long units)
    {
        var mix = new Dictionary<string, double>(Blends.Of(storage, good));
        long taken = storage.RemoveCargoByUnit(good, units);
        if (taken <= 0)
            return 0;
        long kg = taken * good.MassPerUnit;
        var db = Ensure(colony);
        long room = Math.Max(0, (long)Math.Floor(Capacity(colony)) - db.TotalKg);
        long keep = Math.Min(kg, room);
        if (keep > 0)
        {
            long before = db.Kg.GetValueOrDefault(good.UniqueID);
            var was = before > 0 ? db.Blend.GetValueOrDefault(good.UniqueID) : null;
            db.Blend[good.UniqueID] = Blends.IsFood(good) ? FoodBlend.Mix(was, before, mix, keep) : BlendMath.Mix(was, before, mix, keep);
            db.Kg[good.UniqueID] = before + keep;
        }
        return kg - keep;
    }

    /// <summary>Takes up to <paramref name="kg"/> of a good back from the dumps into the warehouse with its blend. Returns kg taken.</summary>
    public static long Reclaim(Entity colony, CargoStorageDB storage, ICargoable good, long kg)
    {
        if (kg <= 0 || !colony.TryGetDataBlob<ColonyDumpDB>(out var db) || !db.Kg.TryGetValue(good.UniqueID, out var held) || held <= 0)
            return 0;
        long units = Math.Min(kg, held) / good.MassPerUnit;
        var mix = db.Blend.GetValueOrDefault(good.UniqueID);
        long added = Blends.Add(storage, good, units, mix);
        long took = added * good.MassPerUnit;
        db.Kg[good.UniqueID] = held - took;
        if (db.Kg[good.UniqueID] <= 0)
        {
            db.Kg.Remove(good.UniqueID);
            db.Blend.Remove(good.UniqueID);
        }
        return took;
    }

    /// <summary>
    /// Kilograms of a dumped good the warehouse is short for queued jobs: what their batches in hand still need, less what is
    /// stored, no more than the cap.
    /// </summary>
    static long Needed(Entity colony, string id)
    {
        if (!colony.TryGetDataBlob<IndustryAbilityDB>(out var industry) || Info(colony) is not { } info
            || info.Data.CargoGoods.GetAny(id) is not { } good || !colony.TryGetDataBlob<CargoStorageDB>(out var storage))
            return 0;
        long need = 0;
        foreach (var line in industry.ProductionLines.Values)
            foreach (var job in line.Jobs)
                if (job.ResourcesRequiredRemaining != null && job.ResourcesRequiredRemaining.TryGetValue(id, out var kg))
                    need += kg;
        long have = storage.GetUnitsStored(good, false) * good.MassPerUnit;
        return Math.Max(0, Math.Min(need, Cap(colony, id)) - have);
    }

    static ColonyDumpDB Ensure(Entity colony)
    {
        if (!colony.TryGetDataBlob<ColonyDumpDB>(out var db))
            colony.SetDataBlob(db = new ColonyDumpDB());
        return db;
    }

    static FactionInfoDB? Info(Entity colony)
        => colony.Manager?.Game is { } game && game.Factions.TryGetValue(colony.FactionOwnerID, out var faction)
            && faction.TryGetDataBlob<FactionInfoDB>(out var info) ? info : null;
}
