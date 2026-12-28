using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Storage;

namespace Pulsar4X.Client
{
    /// <summary>What a shuttle docking zone serves: a shuttlebay's doors, or a cargo hold or fuel tank visiting shuttles dock at.</summary>
    public enum ClearanceSource { Bay, Cargo, Fuel }

    /// <summary>
    /// The space a shuttlebay's shuttles fly through just outside one of its doors, ship frame (metres): <paramref name="Bay"/> is the
    /// bay's index in the list it came from, <paramref name="Side"/> +1 for the port door (+Y), -1 for the starboard one. A cargo hold
    /// or fuel tank's docking zone (<paramref name="Source"/>) numbers its hold or tank group in <paramref name="Bay"/>.
    /// </summary>
    public readonly record struct ClearanceZone(int Bay, int Side, double MinX, double MaxX, double MinY, double MaxY, double MinZ, double MaxZ,
        ClearanceSource Source = ClearanceSource.Bay)
    {
        public bool OverlapsPlan(RectM r) => r.MaxX > MinX && r.MinX < MaxX && r.MaxY > MinY && r.MinY < MaxY;
    }

    /// <summary>
    /// ADA-341: the shuttle docking zones of a design, so the designer can show the player where to keep solar panels and other outer
    /// parts clear. A shuttle leaves its bay straight out through the door on its side (<see cref="CargoShuttle.Pose"/>), then turns
    /// for where it is going; the zone is that first stretch: as wide along the ship as the bay's door columns, as high as its doors
    /// and the shuttles' lanes above and below them, and <see cref="ReachLengths"/> shuttle lengths out from the hull at the doors.
    /// </summary>
    public static class ShuttleClearance
    {
        /// <summary>How far out from the doors a zone reaches, in shuttle lengths.</summary>
        public const double ReachLengths = 2;

        /// <summary>The mesh part of a zone's box in the 3D view (drawn see-through, see <c>XRayRenderer.AddShuttles</c>).</summary>
        public const byte ZonePart = 234;

        /// <summary>Two zones per bay, port then starboard, in the bays' order.</summary>
        public static List<ClearanceZone> Zones(IReadOnlyList<ShuttleBay> bays)
        {
            var zones = new List<ClearanceZone>();
            for (int i = 0; i < bays.Count; i++)
            {
                var bay = bays[i];
                double length = CargoShuttle.LengthOf(bay);
                double minX, maxX;
                if (bay.DoorXs.Count > 0 && bay.DoorWidthM > 0)
                {
                    minX = bay.DoorXs.Min() - bay.DoorWidthM / 2;
                    maxX = bay.DoorXs.Max() + bay.DoorWidthM / 2;
                }
                else
                {
                    minX = bay.X - bay.LengthM / 2;
                    maxX = bay.X + bay.LengthM / 2;
                }
                // The doors' stack (or the bay's height), and the lanes the shuttles fly in above it (out) and below it (back).
                double lane = bay.ShuttleCount > 0 ? 0.15 * length : 0.35 * length;
                double halfZ = (bay.DoorHeightM > 0 ? bay.DoorHeightM * Math.Max(1, bay.Decks) : bay.HeightM) / 2 + lane;
                double reach = ReachLengths * length;
                double door = Math.Abs(bay.DoorY);
                zones.Add(new ClearanceZone(i, 1, minX, maxX, bay.Y + door, bay.Y + door + reach, bay.Z - halfZ, bay.Z + halfZ));
                zones.Add(new ClearanceZone(i, -1, minX, maxX, bay.Y - door - reach, bay.Y - door, bay.Z - halfZ, bay.Z + halfZ));
            }
            return zones;
        }

        /// <summary>The shuttle a hold or tank's docking zone is sized for when the design has no shuttlebay of its own, metres: the
        /// colony Spaceport's ferry that visits it (<see cref="CargoShuttle.VisitorLengthM"/>, 14 m).</summary>
        public const double DefaultVisitorLengthM = CargoShuttle.VisitorLengthM;

        /// <summary>Parts of one design whose centres are this close along the ship stand at one station (one group).</summary>
        public const double StationToleranceM = 0.05;

        /// <summary>
        /// Ship designer 1222b: the docking zones of a design's cargo holds and fuel tanks, where shuttles (its own, or a tender's)
        /// come alongside to load or fuel. The holds or tanks of one design at one station (a lone inline tank, a pair, or a radial ring
        /// of 3, 4 or 6) are one group, and each group gets two zones, port then starboard, from its outer side: so a ring of radial
        /// tanks gets two side spots, never one per tank. Each zone is as long as the group along the ship, as high as the group and the
        /// shuttle lanes above and below it, and <see cref="ReachLengths"/> shuttle lengths out from the armour (or the group's own side
        /// when it stands further out). <paramref name="docks"/>: the hold and tank slots (not shuttlebays), by id, with their category.
        /// </summary>
        public static List<ClearanceZone> DockZones(ShipLayout layout, IReadOnlyDictionary<string, CoreCategory> docks, double shuttleLengthM)
        {
            var zones = new List<ClearanceZone>();
            double length = shuttleLengthM > 0 ? shuttleLengthM : DefaultVisitorLengthM;
            var slots = layout.Slots.Where(s => docks.ContainsKey(s.SlotId) && !s.OnSpine && s.MountedOnSlotId == null)
                .OrderBy(s => s.ComponentDesignId, StringComparer.Ordinal).ThenBy(s => s.RectM.Centre.X).ThenBy(s => s.SlotId, StringComparer.Ordinal).ToList();
            var groups = new List<List<SlotPlacement>>();
            foreach (var slot in slots)
            {
                var last = groups.Count > 0 ? groups[^1] : null;
                if (last != null && last[0].ComponentDesignId == slot.ComponentDesignId && Math.Abs(last[0].RectM.Centre.X - slot.RectM.Centre.X) <= StationToleranceM)
                    last.Add(slot);
                else
                    groups.Add(new List<SlotPlacement> { slot });
            }
            double lane = 0.15 * length;
            double reach = ReachLengths * length;
            foreach (var group in groups.OrderBy(g => -g[0].RectM.Centre.X))
            {
                double minX = group.Min(s => s.RectM.MinX), maxX = group.Max(s => s.RectM.MaxX);
                double low = group.Min(s => s.ZM - s.HeightM / 2), high = group.Max(s => s.ZM + s.HeightM / 2);
                double outer = Math.Max(group.Max(s => Math.Max(Math.Abs(s.RectM.MinY), Math.Abs(s.RectM.MaxY))),
                    HalfWidthAt(layout.ArmorOutlineM, (minX + maxX) / 2));
                var source = docks[group[0].SlotId] == CoreCategory.Fuel ? ClearanceSource.Fuel : ClearanceSource.Cargo;
                int index = zones.Count / 2;
                zones.Add(new ClearanceZone(index, 1, minX, maxX, outer, outer + reach, low - lane, high + lane, source));
                zones.Add(new ClearanceZone(index, -1, minX, maxX, -outer - reach, -outer, low - lane, high + lane, source));
            }
            return zones;
        }

        /// <summary>
        /// <see cref="DockZones(ShipLayout, IReadOnlyDictionary{string, CoreCategory}, double)"/> for <paramref name="design"/>: its
        /// cargo holds and fuel tanks (not its shuttlebays), sized for its own bays' longest shuttle, else <see cref="DefaultVisitorLengthM"/>.
        /// </summary>
        public static List<ClearanceZone> DockZones(ShipDesign design)
        {
            var layout = design.Layout;
            if (layout == null)
                return new List<ClearanceZone>();
            var docks = new Dictionary<string, CoreCategory>(StringComparer.Ordinal);
            for (int row = 0; row < design.Components.Count; row++)
            {
                var (component, count) = design.Components[row];
                var category = ShipDesignLayout.CategoryOf(component);
                if (category is not (CoreCategory.Cargo or CoreCategory.Fuel) || component.HasAttribute<CargoTransferAtb>())
                    continue;
                for (int n = 0; n < count; n++)
                    docks[ShipFactory.SlotIdFor(design.Components, row, n)] = category;
            }
            var bays = Pulsar4X.Storage.CargoShuttles.BaysOf(design);
            double length = bays.Count > 0 ? bays.Max(CargoShuttle.LengthOf) : DefaultVisitorLengthM;
            return DockZones(layout, docks, length);
        }

        /// <summary>The outline's widest |Y| at <paramref name="x"/>; 0 where it does not cross.</summary>
        static double HalfWidthAt(Polygon2 outline, double x)
        {
            var v = outline.Vertices;
            double widest = 0;
            for (int i = 0; i < v.Count; i++)
            {
                var p = v[i];
                var q = v[(i + 1) % v.Count];
                if (Math.Min(p.X, q.X) > x || Math.Max(p.X, q.X) < x)
                    continue;
                double y = Math.Abs(q.X - p.X) < 1e-9 ? Math.Max(Math.Abs(p.Y), Math.Abs(q.Y)) : Math.Abs(p.Y + (q.Y - p.Y) * (x - p.X) / (q.X - p.X));
                widest = Math.Max(widest, y);
            }
            return widest;
        }

        /// <summary>
        /// The slots of <paramref name="layout"/> that stand in a zone: their plan footprint crosses it and, when their height is known,
        /// their Z range does too. Slot ids, in the layout's order, each once.
        /// </summary>
        public static List<string> Blocking(ShipLayout layout, IReadOnlyList<ClearanceZone> zones)
        {
            var blocking = new List<string>();
            if (zones.Count == 0)
                return blocking;
            foreach (var slot in layout.Slots)
            {
                double low = slot.ZM - slot.HeightM / 2, high = slot.ZM + slot.HeightM / 2;
                if (zones.Any(z => z.OverlapsPlan(slot.RectM) && (slot.HeightM <= 0 || (high > z.MinZ && low < z.MaxZ))))
                    blocking.Add(slot.SlotId);
            }
            return blocking;
        }

        /// <summary>Adds a box for each zone to <paramref name="b"/>, as <see cref="ZonePart"/> triangles, for the 3D view.</summary>
        public static void AddBoxes(ModelMeshBuilder b, IReadOnlyList<ClearanceZone> zones)
        {
            foreach (var z in zones)
            {
                double cx = (z.MinX + z.MaxX) / 2, cy = (z.MinY + z.MaxY) / 2, cz = (z.MinZ + z.MaxZ) / 2;
                var p = new int[8];
                for (int k = 0; k < 8; k++)
                    p[k] = b.Point((k & 1) == 0 ? z.MinX : z.MaxX, (k & 2) == 0 ? z.MinY : z.MaxY, (k & 4) == 0 ? z.MinZ : z.MaxZ);
                // Two triangles a face, wound outward from the box's middle.
                int[][] faces =
                {
                    new[] { 0, 1, 3, 2 }, new[] { 4, 5, 7, 6 }, new[] { 0, 1, 5, 4 },
                    new[] { 2, 3, 7, 6 }, new[] { 0, 2, 6, 4 }, new[] { 1, 3, 7, 5 },
                };
                foreach (var f in faces)
                {
                    b.Tri(p[f[0]], p[f[1]], p[f[2]], ZonePart, cx, cy, cz);
                    b.Tri(p[f[0]], p[f[2]], p[f[3]], ZonePart, cx, cy, cz);
                }
            }
        }
    }
}
