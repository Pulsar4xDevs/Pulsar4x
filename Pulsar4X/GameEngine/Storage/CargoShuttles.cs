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
                bays.Add(new ShuttleBay(r.Centre.X, r.Centre.Y, placement.ZM, r.Length, r.Width, placement.HeightM, doorY, component.VolumePerUnit,
                    component.GetAttribute<CargoTransferAtb>().TransferRate_kgs));
            }
        }
        return bays;
    }

    /// <summary>
    /// The running cargo transfer of <paramref name="ship"/> as the map draws it, or null when it is not a ship with a shuttlebay
    /// moving cargo now. Rates are each end's own, as <see cref="CargoTransferProcessor.ProcessEntity(CargoTransferDB, int)"/>
    /// works them out: its bays' rate times its crew's work rate, while the two ends are within that end's range.
    /// </summary>
    internal static CargoShuttleView? ViewOf(Entity ship)
    {
        if (!ship.HasDataBlob<ShipInfoDB>()
            || !ship.TryGetDataBlob<CargoTransferDB>(out var transfer)
            || !ship.TryGetDataBlob<ComponentInstancesDB>(out var instances)
            || !instances.TryGetComponentsByAttribute<CargoTransferAtb>(out var bays) || bays.Count == 0)
            return null;
        var data = transfer.TransferData;
        if (data?.PrimaryEntity == null || data.SecondaryEntity == null)
            return null;
        var partner = data.PrimaryEntity == ship ? data.SecondaryEntity : data.PrimaryEntity;
        if (!partner.IsValid)
            return null;

        double bayVolume = 0;
        foreach (var bay in bays)
            bayVolume += bay.Design.VolumePerUnit;

        double dv = CargoTransferProcessor.CalcDVDifference_m(data.PrimaryEntity, data.SecondaryEntity);
        double ownRate = EndRate(ship, dv);
        double rate = ownRate + EndRate(partner, dv);

        double totalKg = 0, leftKg = 0;
        foreach (var (item, amount) in data.OrderedToTransfer)
            if (item != null)
                totalKg += Math.Abs(amount) * item.MassPerUnit;
        foreach (var held in data.EscroHeldInPrimary)
            leftKg += Math.Max(0, held.mass);
        foreach (var held in data.EscroHeldInSecondary)
            leftKg += Math.Max(0, held.mass);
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
        return new CargoShuttleView(partner.Id, positionId, radius, progress, Math.Max(totalKg, leftKg), rate, ownRate, bayVolume);
    }

    // One end's rate now (kg/s): its own transfer running, within its range, its bays at its crew's work rate.
    static double EndRate(Entity end, double dv)
    {
        if (!end.HasDataBlob<CargoTransferDB>() || !end.TryGetDataBlob<CargoStorageDB>(out var storage) || dv > storage.TransferRangeDv_mps)
            return 0;
        return Math.Max(0, storage.TransferRate * ShipCrew.WorkRate(end));
    }
}
