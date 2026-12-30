using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>
/// Warehouse filter categories by the industry sector that produces each good. No ImGui.
/// The sector is read from the faction's production lines (<see cref="IndustryView"/>): the line that
/// accepts a design is the sector that makes it. A factory line (one that builds components) is split
/// by where its output mounts: ship components (anything a ship can mount, and ordnance), colony
/// facilities (planet-only designs) and other goods (its materials). The engine's component- and
/// installation-construction types are not in the Api, and do not follow the mount (a cargo hold is
/// installation-construction), so the mount is used.
/// A line that builds only materials (a refinery, a farm) is named after its facility. Ship designs
/// are the shipyard's; minerals come from mining.
/// </summary>
public static class WarehouseSectors
{
    public const string ShipComponents = "Ship components";
    public const string ColonyFacilities = "Colony facilities";
    public const string OtherGoods = "Other goods";
    public const string Shipyard = "Shipyard";
    public const string Mining = "Mining";
    /// <summary>No production line of the faction makes it (and it is not a mineral).</summary>
    public const string NoProducer = "No producer";

    /// <summary>Cargo id to sector name, for every design some production line in <paramref name="industries"/> accepts.</summary>
    public static IReadOnlyDictionary<string, string> Producers(IEnumerable<IndustryView?>? industries)
    {
        var factory = new Dictionary<string, string>(StringComparer.Ordinal);
        var materialOnly = new Dictionary<string, string>(StringComparer.Ordinal);
        if (industries != null)
        {
            foreach (var industry in industries)
            {
                if (industry == null)
                    continue;
                foreach (var line in industry.ProductionLines)
                {
                    bool isFactory = line.Constructibles.Any(c => !c.IsMaterial && !c.IsShipDesign);
                    string lineName = string.IsNullOrEmpty(line.FacilityDesignName) ? line.Name : line.FacilityDesignName;
                    foreach (var item in line.Constructibles)
                    {
                        if (string.IsNullOrEmpty(item.DesignId))
                            continue;
                        if (item.IsShipDesign)
                            factory[item.DesignId] = Shipyard;
                        else if (!item.IsMaterial)
                            factory[item.DesignId] = item.MountFlags.HasFlag(ComponentMountFlags.PlanetInstallation)
                                                     && !item.MountFlags.HasFlag(ComponentMountFlags.ShipComponent)
                                ? ColonyFacilities
                                : ShipComponents;
                        else if (isFactory)
                            factory[item.DesignId] = OtherGoods;
                        else
                            MaterialOnly(item.DesignId, lineName);
                    }
                    // A farm takes no food job, so its food is not among its constructibles.
                    if (line.Farm is { FoodId.Length: > 0 } farm)
                        MaterialOnly(farm.FoodId, lineName);
                }
            }
        }

        var producers = new Dictionary<string, string>(materialOnly, StringComparer.Ordinal);
        foreach (var (id, sector) in factory)
            producers[id] = sector;
        return producers;

        void MaterialOnly(string designId, string lineName)
        {
            if (string.IsNullOrEmpty(lineName))
                return;
            // Several facilities can run the same sector ("Refinery", "Prefab Refinery"): the shortest name labels it,
            // ties by ordinal order, so the label does not depend on which colony is read first.
            if (!materialOnly.TryGetValue(designId, out var known)
                || lineName.Length < known.Length
                || (lineName.Length == known.Length && string.CompareOrdinal(lineName, known) < 0))
                materialOnly[designId] = lineName;
        }
    }

    /// <summary>The row's producing sector: a production line's, else Mining for a mineral, else <see cref="NoProducer"/>.</summary>
    public static string SectorOf(WarehouseStockRow row, IReadOnlyDictionary<string, string>? producers)
    {
        if (producers != null && producers.TryGetValue(row.CargoId, out var sector))
            return sector;
        if (string.Equals(row.ItemKind, "Mineral", StringComparison.OrdinalIgnoreCase))
            return Mining;
        return NoProducer;
    }
}
