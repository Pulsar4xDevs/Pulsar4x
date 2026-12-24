using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Components;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Interfaces;
using Pulsar4X.Logistics;
using Pulsar4X.Storage;

namespace Pulsar4X.Ships;

/// <summary>
/// A station's surface link (docs/plans/stations.md, slice 3): cargo between a station and its owner's colony on the body below, moved
/// with no orders. Up go the inputs of the station's jobs and what its stock rules keep; down go what its lines made and what is over
/// its rules. The rates and the Spaceport rule are those of an ordinary transfer (<see cref="SurfaceLaunch"/>), and every kg burns
/// the colony's launch fuel (<see cref="SpaceportFuel"/>), whichever end's shuttles carry it.
/// </summary>
public static class SurfaceLink
{
    /// <summary>The link keeps each line's inputs aboard for this many days of its work.</summary>
    public const double WorkDays = 4;

    /// <summary>The delta-v, rates and launch fuel of the link now.</summary>
    internal readonly record struct Terms(double UpRate_kgs, double DownRate_kgs, string FuelId, double UpFuelPerKg, double DownFuelPerKg);

    /// <summary>The colony the station trades with, or null: its owner's largest on the body below that has stores.</summary>
    public static Entity? ColonyOf(Entity station)
        => Stations.ColonyBelow(station) is { } colony && colony.HasDataBlob<CargoStorageDB>() ? colony : null;

    /// <summary>
    /// The link's terms with <paramref name="colony"/>. The link counts as one more transfer beside the ones ordered at an end, and
    /// takes an even share of that end's rate; a colony's is shared between the stations linked to it too.
    /// </summary>
    internal static Terms TermsOf(Entity station, Entity colony)
    {
        if (!station.TryGetDataBlob<CargoStorageDB>(out var hold)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var ground)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        var leg = SurfaceLaunch.LegOf(colony, station);
        double crew = ShipCrew.WorkRate(station) / (1 + CargoTransferProcessor.MovingLines(station));
        double share = 1.0 / (Math.Max(1, LinkedTo(colony)) + CargoTransferProcessor.MovingLines(colony));
        double up = SurfaceLaunch.EndRate(colony, ground, colony, station, leg) * share + SurfaceLaunch.EndRate(station, hold, colony, station, leg) * crew;
        double down = SurfaceLaunch.EndRate(colony, ground, station, colony, leg) * share + SurfaceLaunch.EndRate(station, hold, station, colony, leg) * crew;
        string fuelId = SpaceportFuel.FuelIdOf(colony);
        double ve = SpaceportFuel.ExhaustVelocity_mps(colony, fuelId);
        return new Terms(up, down, fuelId, SpaceportFuel.FuelPerKg(SpaceportFuel.UpDv_mps(leg), ve), SpaceportFuel.FuelPerKg(SpaceportFuel.DownDv_mps(leg), ve));
    }

    static int LinkedTo(Entity colony)
        => colony.Manager.GetAllEntitiesWithDataBlob<SurfaceLinkDB>()
            .Count(s => s.TryGetDataBlob<SurfaceLinkDB>(out var link) && link.Enabled && Stations.IsStation(s) && ColonyOf(s) == colony);

    /// <summary>
    /// Units of each good (cargo or design id) the station wants aboard: the inputs of each line's jobs for the next
    /// <see cref="WorkDays"/>, those of the part it is building onto itself, and what its stock rules keep (their Min).
    /// </summary>
    public static Dictionary<string, long> Wanted(Entity station)
    {
        var wanted = new Dictionary<string, long>(StringComparer.Ordinal);
        if (!station.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var info))
            return wanted;
        void Add(IReadOnlyDictionary<string, long>? costs, long times)
        {
            foreach (var (id, units) in costs ?? new Dictionary<string, long>())
                if (units > 0 && times > 0)
                    wanted[id] = wanted.GetValueOrDefault(id) + units * times;
        }

        if (station.TryGetDataBlob<IndustryAbilityDB>(out var industry))
            foreach (var line in industry.ProductionLines.Values)
            {
                double days = WorkDays;
                foreach (var job in line.Jobs)
                {
                    if (days <= 0)
                        break;
                    foreach (var id in job.Refit?.MountDesignIds ?? new List<string>())
                        wanted[id] = wanted.GetValueOrDefault(id) + 1;
                    if (job.Refit != null || job.Recycle != null || !info.IndustryDesigns.TryGetValue(job.ItemGuid, out var design))
                        continue;
                    double rate = ColonyAutomation.Rate(line, design);
                    if (rate <= 0)
                        continue;
                    Add(job.ResourcesRequiredRemaining, 1);
                    days -= job.ProductionPointsLeft / rate;
                    double batchDays = Math.Max(1, job.ProductionPointsCost) / rate;
                    long left = job.Auto ? long.MaxValue : job.NumberOrdered - job.NumberCompleted - 1;
                    long batches = Math.Clamp((long)Math.Ceiling(days / batchDays), 0, Math.Max(0, left));
                    Add(job.ResourcesCosts, batches);
                    days -= batches * batchDays;
                }
            }
        if (station.TryGetDataBlob<LocalConstructionDB>(out var construction) && construction.BuildQueue.Count > 0)
            Add(construction.BuildQueue.Peek().ResourcesRemaining, 1);
        if (station.TryGetDataBlob<ColonyStockRulesDB>(out var rules))
            foreach (var rule in rules.Rules.Values)
                if (rule.Min is > 0 and var min)
                    wanted[rule.CargoId] = Math.Max(wanted.GetValueOrDefault(rule.CargoId), min);
        return wanted;
    }

    /// <summary>What the station is short of that the colony holds, units: above what the colony's own power plants keep, and no more than fits.</summary>
    internal static List<(ICargoable Item, long Units)> Lifts(Entity station, Entity colony, IReadOnlyDictionary<string, long> wanted)
    {
        var lifts = new List<(ICargoable, long)>();
        if (!station.TryGetDataBlob<CargoStorageDB>(out var hold) || !colony.TryGetDataBlob<CargoStorageDB>(out var ground))
            return lifts;
        foreach (var (id, units) in wanted)
        {
            if (StockRules.Item(station, id) is not { MassPerUnit: > 0 } item)
                continue;
            long spare = ground.GetUnitsStoredByDesign(item) - ColonyPowerProcessor.FuelReserveUnits(colony, id);
            long lift = Math.Min(Math.Min(units - hold.GetUnitsStoredByDesign(item), spare), hold.GetFreeUnitSpace(item));
            if (lift > 0)
                lifts.Add((item, lift));
        }
        return lifts;
    }

    /// <summary>
    /// What goes down, units: goods over their stock rule's Max, and with no Max the goods the station's lines made. What the
    /// station wants aboard stays.
    /// </summary>
    internal static List<(ICargoable Item, long Units)> Landings(Entity station, Entity colony, IReadOnlyDictionary<string, long> wanted)
    {
        var landings = new List<(ICargoable, long)>();
        if (!station.TryGetDataBlob<SurfaceLinkDB>(out var link)
            || !station.TryGetDataBlob<CargoStorageDB>(out var hold) || !colony.TryGetDataBlob<CargoStorageDB>(out var ground))
            return landings;
        var ids = new HashSet<string>(link.Products, StringComparer.Ordinal);
        if (station.TryGetDataBlob<ColonyStockRulesDB>(out var rules))
            ids.UnionWith(rules.Rules.Values.Where(r => r.Max != null).Select(r => r.CargoId));
        foreach (var id in ids.OrderBy(id => id, StringComparer.Ordinal))
        {
            if (StockRules.Item(station, id) is not { MassPerUnit: > 0 } item)
                continue;
            long keep = Math.Max(wanted.GetValueOrDefault(id), StockRules.Get(station, id)?.Max ?? 0);
            long land = Math.Min(FreeUnits(station, hold, item) - keep, ground.GetFreeUnitSpace(item));
            if (land > 0)
                landings.Add((item, land));
        }
        return landings;
    }

    /// <summary>One pass of the link: <paramref name="seconds"/> of both ways' work, the way up first on the launch fuel there is.</summary>
    internal static void Run(Entity station, double seconds)
    {
        if (!station.TryGetDataBlob<SurfaceLinkDB>(out var link))
            return;
        var day = station.StarSysDateTime.Date;
        if (link.Day != day)
        {
            link.Yesterday = link.Day == day.AddDays(-1) ? link.Today : new SurfaceLinkTally();
            link.Today = new SurfaceLinkTally();
            link.Day = day;
        }
        if (!link.Enabled || seconds <= 0 || !station.HasDataBlob<CargoStorageDB>() || ColonyOf(station) is not { } colony)
            return;
        var wanted = Wanted(station);
        var lifts = Lifts(station, colony, wanted);
        var landings = Landings(station, colony, wanted);
        if (lifts.Count == 0 && landings.Count == 0)
            return;

        var terms = TermsOf(station, colony);
        var (lifted, liftFuel, liftWork) = Move(colony, station, lifts, terms.UpRate_kgs * seconds + link.LiftWork_kg, terms.FuelId, terms.UpFuelPerKg, colony);
        SpaceportFuel.Burn(colony, terms.FuelId, liftFuel);
        var (landed, landFuel, landWork) = Move(station, colony, landings, terms.DownRate_kgs * seconds + link.LandWork_kg, terms.FuelId, terms.DownFuelPerKg, colony);
        SpaceportFuel.Burn(colony, terms.FuelId, landFuel);
        link.LiftWork_kg = terms.UpRate_kgs > 0 ? liftWork : 0;
        link.LandWork_kg = terms.DownRate_kgs > 0 ? landWork : 0;
        if (lifted + landed <= 0)
            return;
        link.Today.Lifted_kg += lifted;
        link.Today.Landed_kg += landed;
        link.Today.Fuel_kg += liftFuel + landFuel;
        CargoTransferProcessor.UpdateMassFuelAndDeltaV(colony);
        // A station has no thrust, so its mass is not kept up with its cargo there.
        if (station.TryGetDataBlob<MassVolumeDB>(out var mass))
            mass.UpdateMassTotal();
    }

    /// <summary>
    /// Moves whole units while the work and the colony's launch fuel last. Returns the kg moved, the fuel they take, and the work
    /// left towards the heaviest unit still waiting.
    /// </summary>
    static (double Moved_kg, double Fuel_kg, double Work_kg) Move(Entity from, Entity to, List<(ICargoable Item, long Units)> goods,
        double work_kg, string fuelId, double fuelPerKg, Entity colony)
    {
        double moved = 0, burned = 0, waiting = 0;
        foreach (var (item, units) in goods)
        {
            // Lifting the launch fuel itself takes it from the same tank.
            double fuelPerUnit = item.MassPerUnit * (fuelPerKg + (from == colony && item.UniqueID == fuelId ? 1 : 0));
            long paid = Affordable(SpaceportFuel.Available_kg(colony, fuelId) - burned, fuelPerUnit);
            long now = Math.Min(units, Math.Min(Affordable(work_kg, item.MassPerUnit), paid));
            long done = now > 0 ? MoveUnits(from, to, item, now) : 0;
            if (done > 0)
            {
                moved += done * item.MassPerUnit;
                burned += done * item.MassPerUnit * fuelPerKg;
                work_kg -= done * item.MassPerUnit;
            }
            if (done == now && now < Math.Min(units, paid))
                waiting = Math.Max(waiting, item.MassPerUnit);
        }
        return (moved, burned, Math.Clamp(work_kg, 0, waiting));
    }

    static long Affordable(double budget, double perUnit)
        => perUnit <= 0 ? long.MaxValue : double.IsFinite(perUnit) ? (long)Math.Clamp(Math.Floor(budget / perUnit + 1e-9), 0, long.MaxValue / 2) : 0;

    static long MoveUnits(Entity from, Entity to, ICargoable item, long units)
    {
        if (!from.TryGetDataBlob<CargoStorageDB>(out var source)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        if (!to.TryGetDataBlob<CargoStorageDB>(out var target)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        long stacked = Math.Min(units, source.GetUnitsStored(item, false));
        long done = 0;
        if (stacked > 0)
        {
            var blend = Blends.IsBlended(item) ? new Dictionary<string, double>(Blends.Of(source, item)) : null;
            long before = target.GetUnitsStored(item, false);
            long taken = source.RemoveCargoByUnit(item, stacked);
            done = target.AddCargoByUnit(item, taken);
            if (done < taken)
                source.AddCargoByUnit(item, taken - done);
            if (blend != null)
                Blends.Received(target, item, before, done, blend);
        }
        if (item is not ComponentDesign design)
            return done;
        foreach (var part in FreeParts(from, source, design))
        {
            if (done >= units || source.RemoveCargoByUnit(part, 1) < 1)
                break;
            if (target.AddCargoByUnit(part, 1) < 1)
            {
                source.AddCargoByUnit(part, 1);
                break;
            }
            done++;
        }
        return done;
    }

    /// <summary>Stored units of a good that no mount or refit job there has claimed.</summary>
    static long FreeUnits(Entity holder, CargoStorageDB store, ICargoable item)
        => store.GetUnitsStored(item, false) + (item is ComponentDesign design ? FreeParts(holder, store, design).Count : 0);

    static List<ComponentInstance> FreeParts(Entity holder, CargoStorageDB store, ComponentDesign design)
    {
        var queued = holder.TryGetDataBlob<LocalConstructionDB>(out var construction)
            ? construction.BuildQueue.Where(j => j.Instance != null).Select(j => j.Instance!.ID).ToHashSet() : new HashSet<int>();
        return CargoMath.InstancesOf(store, design).Select(p => p.instance)
            .Where(p => !queued.Contains(p.ID) && !ShipRefitJob.Reserved(holder, p.ID)).ToList();
    }

    /// <summary>Why nothing can go up now, or null.</summary>
    public static string? LiftBlocker(Entity station, Entity colony) => Blocker(station, colony, up: true);

    /// <summary>Why nothing can come down now, or null.</summary>
    public static string? LandBlocker(Entity station, Entity colony) => Blocker(station, colony, up: false);

    static string? Blocker(Entity station, Entity colony, bool up)
    {
        int faction = station.FactionOwnerID;
        var (from, to) = up ? (colony, station) : (station, colony);
        if (SurfaceLaunch.BlockedReason(from, to, faction) is { } reason)
            return up && SurfaceLaunch.NoSpaceportReason(from, to, faction) != null ? "No Spaceport. " + reason : reason;
        var terms = TermsOf(station, colony);
        if ((up ? terms.UpRate_kgs : terms.DownRate_kgs) <= 0)
            return "No crew to fly the station's shuttles.";
        // Fuel for the lightest thing that waits.
        var wanted = Wanted(station);
        double lightest = (up ? Lifts(station, colony, wanted) : Landings(station, colony, wanted)).Select(g => (double)g.Item.MassPerUnit).DefaultIfEmpty(1).Min();
        double needs = lightest * (up ? terms.UpFuelPerKg : terms.DownFuelPerKg);
        return needs > 0 && SpaceportFuel.Available_kg(colony, terms.FuelId) < needs
            ? $"No launch fuel. {colony.GetName(faction)} is short of {LaunchComplexProcessor.FuelName(colony, terms.FuelId)}." : null;
    }
}
