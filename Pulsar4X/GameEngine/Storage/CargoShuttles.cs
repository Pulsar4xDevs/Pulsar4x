using System;
using System.Collections.Generic;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Ships;

namespace Pulsar4X.Storage;

/// <summary>
/// Shuttle job: what the map needs to draw a ship's cargo shuttles (visual only; nothing here changes a transfer). Where a design's
/// shuttlebays are (<see cref="BaysOf"/>, for <see cref="ShipMapModel.ShuttleBays"/>), and a running transfer as the map sees it
/// (<see cref="ViewOf"/>, <see cref="CargoShuttleView"/>).
/// </summary>
public static class CargoShuttles
{
    /// <summary>
    /// The design's shuttlebays (a part with <see cref="CargoTransferAtb"/>) where its layout put them, ship frame. The doors' Y is
    /// the armour outline's widest |Y| at the bay's middle, or the bay's own side when the outline does not cross there. Empty with
    /// no layout or no bay.
    /// </summary>
    public static IReadOnlyList<ShuttleBay> BaysOf(ShipDesign design)
    {
        var bays = new List<ShuttleBay>();
        var layout = design.Layout;
        if (layout == null || design.Components == null)
            return bays;
        for (int row = 0; row < design.Components.Count; row++)
        {
            var (component, count) = design.Components[row];
            if (!component.HasAttribute<CargoTransferAtb>())
                continue;
            for (int n = 0; n < count; n++)
            {
                var placement = layout.Find(ShipFactory.SlotIdFor(design.Components, row, n));
                if (placement == null)
                    continue;
                var r = placement.RectM;
                double doorY = Math.Max(Math.Abs(r.MinY), Math.Abs(r.MaxY));
                var v = layout.ArmorOutlineM.Vertices;
                for (int i = 0; i < v.Count; i++)
                {
                    var p = v[i];
                    var q = v[(i + 1) % v.Count];
                    if (Math.Min(p.X, q.X) > r.Centre.X || Math.Max(p.X, q.X) < r.Centre.X)
                        continue;
                    double y = Math.Abs(q.X - p.X) < 1e-9 ? Math.Max(Math.Abs(p.Y), Math.Abs(q.Y))
                        : Math.Abs(p.Y + (q.Y - p.Y) * (r.Centre.X - p.X) / (q.X - p.X));
                    doorY = Math.Max(doorY, y);
                }
                var pack = ShuttlebayPack.Of(component);
                var bay = new ShuttleBay(r.Centre.X, r.Centre.Y, placement.ZM, r.Length, r.Width, placement.HeightM, doorY, component.VolumePerUnit,
                    component.GetAttribute<CargoTransferAtb>().TransferRate_kgs);
                if (pack != null)
                {
                    // Shuttlebay rework 1219: the bay's real shuttles and doors (a door column per shuttle position along the ship).
                    bool flipped = placement.RotationDeg == 180;
                    var xs = new List<double>();
                    for (int k = 0; k < pack.SideBySide; k++)
                    {
                        var (from, to) = pack.Column(k);
                        double mid = (from + to) / 2;
                        xs.Add(r.MinX + (flipped ? 1 - mid : mid) * r.Length);
                    }
                    xs.Sort();
                    bay = bay with
                    {
                        ShuttleCount = pack.Count, ShuttleClass = (int)pack.Class, ShuttleLengthM = pack.ShuttleLengthM,
                        DoorWidthM = pack.DoorWidthM, DoorHeightM = pack.DoorHeightM, Decks = pack.Decks, DoorXs = xs,
                    };
                }
                bays.Add(bay);
            }
        }
        return bays;
    }

    /// <summary>How far out from the hull a visiting shuttle hovers to unload, metres (to its middle; the map adds its own size).</summary>
    public const double DockStandOffM = 1.0;

    /// <summary>
    /// Shuttlebay rework 1219: where a visiting shuttle unloads, ship frame: outside each cargo hold's hatch (an opening of the scene's
    /// hull that is not a shuttlebay's door) and beside each fuel tank (a store of the fuel type), on both sides, at the hull's face.
    /// A fuel point's <see cref="DockingPoint.HullY"/> is its refuelling node on the skin.
    /// </summary>
    public static IReadOnlyList<DockingPoint> DockingPointsOf(ShipDesign design, Pulsar4X.Damage.Abstractions.ShipScene scene, Pulsar4X.Modding.ModDataStore data)
    {
        var points = new List<DockingPoint>();
        var hull = scene.Hull;
        foreach (var o in hull?.Openings ?? Array.Empty<Pulsar4X.Damage.Abstractions.HullOpening>())
        {
            if (o.SplitDoor)
                continue;
            double y = Math.Max(Math.Abs(o.Lower.X), Math.Abs(o.Upper.X));
            points.Add(new DockingPoint((o.MinXM + o.MaxXM) / 2, o.Side * (y + DockStandOffM), (o.Lower.Y + o.Upper.Y) / 2, o.Side, false));
        }
        var layout = design.Layout;
        if (layout != null && hull is { Stations.Count: >= 2 } && design.Components != null)
        {
            for (int row = 0; row < design.Components.Count; row++)
            {
                var (component, count) = design.Components[row];
                if (!component.TryGetAttribute<CargoStorageAtb>(out var store) || store.StoreTypeID != ShipDesignLayout.FuelStoreTypeId)
                    continue;
                for (int n = 0; n < count; n++)
                {
                    var placement = layout.Find(ShipFactory.SlotIdFor(design.Components, row, n));
                    if (placement == null)
                        continue;
                    // Refuelling job: the refuelling node sits on the hull's skin as drawn beside the tank, at the tank's height (at the
                    // hull's middle height when the skin does not reach the tank's), or on the tank's face where it stands out.
                    double x = Math.Clamp(placement.RectM.Centre.X, hull.Stations[0].XM, hull.Stations[^1].XM);
                    var ring = Pulsar4X.Damage.HullSection.Ring(hull, x);
                    double tankY = Math.Max(Math.Abs(placement.RectM.MinY), Math.Abs(placement.RectM.MaxY));
                    foreach (int side in new[] { 1, -1 })
                    {
                        // With no armour there is no skin: the node is on the tank itself, on the side of the ship the tank is on.
                        if (design.IsUnarmoured)
                        {
                            double face = side > 0 ? placement.RectM.MaxY : -placement.RectM.MinY;
                            if (face > 0)
                                points.Add(new DockingPoint(x, side * (face + DockStandOffM), placement.ZM, side, true) { HullY = side * face });
                            continue;
                        }
                        double z = placement.ZM;
                        double skin = Pulsar4X.Damage.HullSection.SideReach(ring, z, side);
                        if (!(skin > 0))
                        {
                            z = 0;
                            skin = Pulsar4X.Damage.HullSection.SideReach(ring, z, side);
                        }
                        double y = Math.Max(skin, tankY);
                        points.Add(new DockingPoint(x, side * (y + DockStandOffM), z, side, true) { HullY = side * y });
                    }
                }
            }
        }
        return points;
    }

    /// <summary>
    /// The running cargo transfer of <paramref name="ship"/> as the map draws it, or null when it is not a ship moving cargo now.
    /// A ship with no shuttlebay of its own is still shown, for a colony Spaceport's shuttles visiting it (Refuel animation 1222:
    /// the Early Tech Starship has none, and refuelled at Earth showed nothing). Rates are each end's own, as <see cref="CargoTransferProcessor.ProcessEntity(CargoTransferDB, int)"/>
    /// works them out: its bays' rate times its crew's work rate, while the two ends are within that end's range.
    /// Refuel animation 1222: with several transfers running (a fuel top-off beside the cargo), the map shows every one with the
    /// partner of the oldest whose shuttles fly (drop pods dropped on their own way fly themselves): their masses together, and
    /// whether fuel goes alongside other cargo (<see cref="CargoShuttleView.FuelAlongside"/>).
    /// </summary>
    internal static CargoShuttleView? ViewOf(Entity ship)
    {
        if (!ship.HasDataBlob<ShipInfoDB>()
            || !ship.TryGetDataBlob<CargoTransferDB>(out var transfer)
            || !ship.TryGetDataBlob<ComponentInstancesDB>(out var instances))
            return null;

        Entity? partner = null;
        CargoTransferDataDB? first = null;
        SurfaceLaunch.Leg leg = default;
        double totalKg = 0, leftKg = 0;
        bool anyFuel = false, anyCargo = false;
        var manifest = new List<CargoManifestLine>();
        foreach (var line in transfer.Lines)
        {
            var data = line.TransferData;
            if (data?.PrimaryEntity == null || data.SecondaryEntity == null)
                continue;
            var other = data.PrimaryEntity == ship ? data.SecondaryEntity : data.PrimaryEntity;
            if (!other.IsValid || (partner != null && other != partner))
                continue;
            var lineLeg = SurfaceLaunch.LegOf(data.PrimaryEntity, data.SecondaryEntity);
            // Prefab drop pods exit 1219: drop pods dropped on their own way fly themselves (DropPodExitView); no shuttles for them.
            if (DropPodExits.DropsPodsOnly(ship, data, lineLeg))
                continue;
            if (partner == null)
            {
                partner = other;
                first = data;
                leg = lineLeg;
            }
            foreach (var (item, amount) in data.OrderedToTransfer)
                if (item != null)
                    totalKg += Math.Abs(amount) * item.MassPerUnit;
            // A positive amount goes into the primary end.
            foreach (var (item, amount) in data.OrderedToTransfer)
                if (item != null && amount != 0)
                    manifest.Add(new CargoManifestLine(item.Name, Math.Abs(amount), Math.Abs(amount) * (double)item.MassPerUnit,
                        amount > 0 == (data.PrimaryEntity == ship)));
            foreach (var held in data.EscroHeldInPrimary)
                leftKg += Math.Max(0, held.mass);
            foreach (var held in data.EscroHeldInSecondary)
                leftKg += Math.Max(0, held.mass);
            // Shuttlebay rework 1219: a fuel-only transfer docks at the partner's fuel tank, anything else at its cargo hatch.
            bool fuelOnly = data.OrderedToTransfer.Count > 0;
            foreach (var (item, _) in data.OrderedToTransfer)
                if (item == null || item.CargoTypeID != ShipDesignLayout.FuelStoreTypeId)
                    fuelOnly = false;
            if (fuelOnly)
                anyFuel = true;
            else
                anyCargo = true;
        }
        if (partner == null || first == null)
            return null;

        double bayVolume = 0;
        if (instances.TryGetComponentsByAttribute<CargoTransferAtb>(out var bays))
            foreach (var bay in bays)
                bayVolume += bay.Design.VolumePerUnit;

        double ownRate = EndRate(ship, first, leg);
        double rate = ownRate + EndRate(partner, first, leg);
        double? progress = totalKg > 0 && leftKg <= totalKg ? Math.Clamp(1 - leftKg / totalKg, 0, 1) : null;

        int positionId = partner.Id;
        double radius = 0;
        if (partner.TryGetDataBlob<ColonyInfoDB>(out var colony) && colony.PlanetEntity is { IsValid: true } planet)
        {
            positionId = planet.Id;
            radius = planet.TryGetDataBlob<MassVolumeDB>(out var mv) ? mv.RadiusInM : 0;
        }
        else if (partner.TryGetDataBlob<ShipInfoDB>(out var partnerInfo) && partnerInfo.Design?.Layout is { } layout)
        {
            double minX = double.MaxValue, maxX = double.MinValue;
            foreach (var p in layout.ArmorOutlineM.Vertices)
            {
                minX = Math.Min(minX, p.X);
                maxX = Math.Max(maxX, p.X);
            }
            radius = maxX > minX ? (maxX - minX) / 2 : 0;
        }
        return new CargoShuttleView(partner.Id, positionId, radius, progress, Math.Max(totalKg, leftKg), rate, ownRate, bayVolume)
        {
            Fuel = anyFuel && !anyCargo,
            FuelAlongside = anyFuel && anyCargo,
            Manifest = manifest,
        };
    }

    // One end's rate now (kg/s): its own transfer running, within its range (the faster way, down or up, from the ground),
    // its bays at its crew's work rate.
    static double EndRate(Entity end, CargoTransferDataDB data, SurfaceLaunch.Leg leg)
    {
        if (!end.HasDataBlob<CargoTransferDB>() || !end.TryGetDataBlob<CargoStorageDB>(out var storage))
            return 0;
        double rate = Math.Max(SurfaceLaunch.EndRate(end, storage, data.PrimaryEntity, data.SecondaryEntity, leg),
            SurfaceLaunch.EndRate(end, storage, data.SecondaryEntity, data.PrimaryEntity, leg));
        return Math.Max(0, rate * ShipCrew.WorkRate(end));
    }
}
