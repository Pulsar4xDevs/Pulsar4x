using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Client
{
    /// <summary>
    /// The space a shuttlebay's shuttles fly through just outside one of its doors, ship frame (metres): <paramref name="Bay"/> is the
    /// bay's index in the list it came from, <paramref name="Side"/> +1 for the port door (+Y), -1 for the starboard one.
    /// </summary>
    public readonly record struct ClearanceZone(int Bay, int Side, double MinX, double MaxX, double MinY, double MaxY, double MinZ, double MaxZ)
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
