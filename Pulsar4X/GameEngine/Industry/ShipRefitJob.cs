using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Pulsar4X.Api;

namespace Pulsar4X.Industry;

/// <summary>
/// One shipyard refit. It names a ship and the instances to remove and to mount.
/// The point cost is copied from <see cref="RefitCost"/> when the job is queued.
/// </summary>
public class ShipRefitJob
{
    public const string NoRefitRate = "This yard has no refit rate.";
    public const string OverSlip = "That ship is over this slip.";
    public const string ColonyInstallation = "A colony installation cannot be refitted.";
    public const string InRefit = "That ship is in refit.";
    public const string OutOfRange = "That ship is not in transfer range.";
    public const string NotShipPart = "That part is not a ship component.";
    public const string NotOnShip = "That part is not on the ship.";
    public const string NotInWarehouse = "That part is not in the warehouse.";
    public const string NothingToRefit = "Nothing to refit.";
    public const string NotAShipyard = "That line is not a shipyard.";
    public const string AlreadyListed = "That part is already in a refit.";
    public const string UnknownPart = "That part design is not available.";
    public const string WaitingFor = "Waiting for ";
    public const string PassengersLeft = "Waiting for passengers to disembark from ";
    public const string CargoLeft = "Waiting for cargo to be unloaded from ";
    public const string FuelLeft = "Waiting for fuel to be unloaded from ";
    public const string NoStorageFor = "This yard has no storage for ";
    public const string UnknownDesign = "That design is not available.";

    public int ShipEntityId { get; set; }

    public List<ComponentInstance> Remove { get; set; } = new();

    public List<ComponentInstance> Mount { get; set; } = new();

    /// <summary>
    /// Parts to mount that are not in the warehouse yet, by component design id (one entry per part).
    /// The job claims a stored part of each design when one appears, then moves it into <see cref="Mount"/>.
    /// </summary>
    public List<string> MountDesignIds { get; set; } = new();

    /// <summary>Copied at queue time from <see cref="RefitCost"/>. A later edit to a part's mass does not change it. The industry job spends it.</summary>
    public long PointCost { get; set; }

    /// <summary>When set, a finished refit whose parts match this design adopts it. Null keeps the old design.</summary>
    public string? TargetDesignId { get; set; }

    public ShipRefitJob()
    {
    }

    public ShipRefitJob(
        int shipEntityId, List<ComponentInstance> remove, List<ComponentInstance> mount,
        IReadOnlyList<ComponentDesign>? wanted = null)
    {
        ShipEntityId = shipEntityId;
        Remove = remove;
        Mount = mount;
        if (wanted != null)
        {
            foreach (var design in wanted)
                MountDesignIds.Add(design.UniqueID);
        }
        PointCost = RefitCost(remove, mount, wanted);
    }

    // Refit cost, in ship-refit points.
    //
    // A yard's refit rate is 1/40 of its assembly rate (basemod shipyard: Crew x 0.005 against Crew x 0.2,
    // 10 and 400 a day at the default 2000 crew), and a new hull costs 0.1 assembly points per kg
    // (ShipDesign). So assembling 1 kg of ship is worth 0.1 / 40 = 1/400 refit point.
    //
    // Each part taken off or put on costs a quarter of that: mass / 1600. Replacing every part of a ship
    // (all off, all on) then costs about half of assembling a new hull of the same mass, before the
    // components of either are built. Ship mass is almost all parts, so this is close to half the
    // new-build assembly time.
    //
    // Small parts still need cutting free, craning, cabling and testing, so a part costs at least
    // MinPartCost. Every refit also pays SetupCost once for docking, opening the hull and trials, so a
    // one-part swap takes days, not hours. At the default yard (10 refit points a day):
    // swapping one 2 t battery is 20 + 2 + 2 = 24 points, 3 days; replacing every part of the stock
    // Freighter (19 parts, 76 t each way) is 156 points, about 16 days, against about 19 days to assemble
    // a new Freighter hull (and its 40,000 points of components besides). Many small parts sit on the
    // minimum, so a full refit of a stock design lands at 65-90 % of its hull's assembly time.

    /// <summary>Points every refit pays once: docking, opening the hull, trials.</summary>
    public const long SetupCost = 20;

    /// <summary>The least a single part costs to remove or mount.</summary>
    public const long MinPartCost = 2;

    /// <summary>Points to remove or to mount one part of this mass (kg): a quarter of assembling that mass into a hull.</summary>
    public static long PartCost(long massPerUnit) => Math.Max(MinPartCost, massPerUnit / 1600);

    /// <summary>The whole refit: <see cref="SetupCost"/> plus <see cref="PartCost"/> for each part removed, mounted or still to be built and mounted.</summary>
    public static long RefitCost(
        IEnumerable<ComponentInstance> remove, IEnumerable<ComponentInstance> mount,
        IEnumerable<ComponentDesign>? wanted = null)
    {
        long cost = SetupCost + CostOf(remove) + CostOf(mount);
        foreach (var design in wanted ?? Array.Empty<ComponentDesign>())
            cost += PartCost(design.MassPerUnit);
        return cost;
    }

    /// <summary>Why a hold that still has contents cannot come off yet.</summary>
    public static string EmptyHoldReason(string storeTypeId, string partName)
        => storeTypeId == Pulsar4X.Colonies.SpeciesCargo.CargoType ? PassengersLeft + partName
            : storeTypeId == CoreIds.FuelStorage ? FuelLeft + partName
            : CargoLeft + partName;

    public static long CostOf(IEnumerable<ComponentInstance> parts)
    {
        long sum = 0;
        foreach (var part in parts)
            sum += PartCost(part.MassPerUnit);
        return sum;
    }

    public static bool IsShipPart(ComponentDesign design)
        => design.ComponentMountType.HasFlag(ComponentMountType.ShipComponent);

    public static bool IsColonyInstallation(ComponentDesign design)
        => design.ComponentMountType.HasFlag(ComponentMountType.PlanetInstallation);

    public static long ShipMass(Entity ship)
        => (ship.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB) ? shipInfoDB : throw new KeyNotFoundException(nameof(ShipInfoDB))).Design.MassPerUnit;

    /// <summary>Null when the refit can be queued.</summary>
    public static string? Rejection(
        Entity yard, string lineId, Entity ship,
        IReadOnlyList<ComponentInstance> remove, IReadOnlyList<ComponentInstance> mount,
        IReadOnlyList<ComponentDesign>? wanted = null)
    {
        if (!yard.TryGetDataBlob<LocalConstructionDB>(out var construction) || construction.RefitPointsPerDay <= 0)
            return NoRefitRate;
        if (!yard.TryGetDataBlob<IndustryAbilityDB>(out var industry)
            || !industry.ProductionLines.TryGetValue(lineId, out var line))
            return "That production line was not found.";
        if (!line.IndustryTypeRates.ContainsKey(CoreIds.ShipAssembly))
            return NotAShipyard;
        if (ship.FactionOwnerID != yard.FactionOwnerID
            || !ship.HasDataBlob<ShipInfoDB>()
            || !LocalConstructionProcessor.InTransferRange(yard, ship))
            return OutOfRange;
        if (SurfaceLimits.OverSlip(yard, line, ShipMass(ship)))
            return OverSlip;
        if (TryFind(ship, out _, out _))
            return InRefit;
        if (Recycling.TryFindShip(ship, out _, out _))
            return Recycling.QueuedForRecycling;
        if (remove.Count == 0 && mount.Count == 0 && (wanted == null || wanted.Count == 0))
            return NothingToRefit;
        foreach (var design in wanted ?? Array.Empty<ComponentDesign>())
        {
            if (!IsShipPart(design))
                return IsColonyInstallation(design) ? ColonyInstallation : NotShipPart;
        }

        var seen = new HashSet<int>();
        foreach (var part in remove)
        {
            if (!seen.Add(part.ID))
                return AlreadyListed;
            if (!IsShipPart(part.Design))
                return IsColonyInstallation(part.Design) ? ColonyInstallation : NotShipPart;
            if (!OnShip(ship, part.ID))
                return NotOnShip;
            if (Reserved(yard, part.ID))
                return AlreadyListed;
        }

        if (!yard.TryGetDataBlob<CargoStorageDB>(out var storage))
            return NotInWarehouse;
        foreach (var part in mount)
        {
            if (!seen.Add(part.ID))
                return AlreadyListed;
            if (!IsShipPart(part.Design))
                return IsColonyInstallation(part.Design) ? ColonyInstallation : NotShipPart;
            if (storage.GetUnitsStored(part, false) < 1)
                return NotInWarehouse;
            if (Reserved(yard, part.ID))
                return AlreadyListed;
        }

        return null;
    }

    /// <summary>Every refit job on a yard's lines, with the line that holds it.</summary>
    public static IEnumerable<(string LineId, IndustryJob Job)> JobsOf(Entity yard)
    {
        if (!yard.TryGetDataBlob<IndustryAbilityDB>(out var industry))
            yield break;
        foreach (var (lineId, line) in industry.ProductionLines)
        {
            foreach (var job in line.Jobs.ToArray())
            {
                if (job.Refit != null)
                    yield return (lineId, job);
            }
        }
    }

    public static bool TryFind(Entity ship, out Entity yard, out IndustryJob job)
    {
        yard = null!;
        job = null!;
        if (ship.Manager == null)
            return false;

        foreach (var holder in ship.Manager.GetAllEntitiesWithDataBlob<IndustryAbilityDB>())
        {
            foreach (var (_, queued) in JobsOf(holder))
            {
                if (queued.Refit!.ShipEntityId != ship.Id)
                    continue;
                yard = holder;
                job = queued;
                return true;
            }
        }

        return false;
    }

    public static bool OnShip(Entity ship, int componentId)
    {
        if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var components))
            return false;
        foreach (var part in components.AllComponents.Values)
        {
            if (part.ID == componentId)
                return true;
        }
        return false;
    }

    internal static bool Reserved(Entity yard, int componentId)
    {
        if (yard.Manager == null)
            return false;
        foreach (var holder in yard.Manager.GetAllEntitiesWithDataBlob<IndustryAbilityDB>())
        {
            foreach (var (_, queued) in JobsOf(holder))
            {
                var job = queued.Refit!;
                foreach (var part in job.Remove)
                    if (part.ID == componentId)
                        return true;
                foreach (var part in job.Mount)
                    if (part.ID == componentId)
                        return true;
            }
        }
        return false;
    }
}
