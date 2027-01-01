using System;
using System.Collections.Generic;
using Pulsar4X.Api;
using Pulsar4X.Components;
using Pulsar4X.Modding;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Ships.Shapes;

namespace Pulsar4X.Ships
{
    /// <summary>
    /// The parts of a design's components that show outside its hull, for the map's true-scale ship drawing: every zone of a
    /// surface or external component, and the part outside the armour outline of a component that crosses it. Zones are placed
    /// with <see cref="ZonePlacement"/>, the same maths the designer's layout view uses.
    /// </summary>
    public static class ShipExternalParts
    {
        /// <summary>Points on the outline of a disc zone.</summary>
        public const int DiscSegments = 16;

        /// <summary>A clipped piece thinner than this (metres) along the cut is dropped.</summary>
        public const double MinDepthM = 1e-3;

        /// <summary>The external parts of <paramref name="design"/>'s saved layout; empty when it has none. Never builds a layout.</summary>
        public static ExternalPartShape[] Of(ShipDesign design, ModDataStore? data)
        {
            var layout = design.Layout;
            if (layout == null)
                return Array.Empty<ExternalPartShape>();
            var inputs = new Dictionary<string, LayoutSlotInput>(StringComparer.Ordinal);
            foreach (var input in ShipDesignLayout.SlotInputs(design, data))
                inputs.TryAdd(input.SlotId, input);
            var components = new Dictionary<string, ComponentDesign>(StringComparer.Ordinal);
            foreach (var (component, _) in design.Components)
                components.TryAdd(component.UniqueID, component);

            var parts = new List<ExternalPartShape>();
            foreach (var slot in layout.Slots)
            {
                if (!inputs.TryGetValue(slot.SlotId, out var input) || !components.TryGetValue(slot.ComponentDesignId, out var component))
                    continue;
                var mount = LayoutRules.ClassifyKind(input);
                // A ventral solar panel (job solar-mounts-layout-1219) hangs under the hull, hidden in the top-down drawing; a dorsal
                // one shows from above as the thin strip it is edge-on. So for a ventral sensor or scanner, under the hull, and a
                // dorsal one, on top of it.
                // A panel of a ring at an angle (job mount-roll-thirds-1220) reaches out past the hull's side: it shows, by the box it
                // covers from above.
                if (mount == LayoutMountKind.Internal || (slot.Spine == SpineMount.Ventral && slot.RadialDeg == null))
                    continue;
                var kind = KindOf(input.Category);
                var spec = ShipDesignLayout.ShapeOf(component, data);
                if (slot.Pose != null && Hulls.SolarArrayModel.Of(component, slot.Fit?.CollarM ?? 0) is { } array)
                    spec = array.Shape(spec);
                var aft = ZonePlacement.Turn(slot, -1, 0);
                // A dorsal sensor or scanner (job dorsal-ventral-sensors-1219) sits wholly on top of the hull: all of it shows.
                if (mount == LayoutMountKind.Straddle && !slot.OnSpine)
                {
                    var face = LayoutRules.FaceOf(slot.RectM, layout.ArmorOutlineM);
                    double cut = ArmorCut(layout.ArmorOutlineM, slot.RectM, face);
                    foreach (var zone in spec.Zones)
                    {
                        var outside = ClipOutside(ZonePolygon(slot, zone), face, cut);
                        if (outside != null)
                            parts.Add(new ExternalPartShape(kind, false, outside, aft.X, aft.Y, slot.SlotId));
                    }
                }
                // Item 47 R3: a dorsal Command Room lies flat on top, so it shows by its own plan (the last branch).
                else if (slot.OnSpine && !SpineMounts.IsFin(input.Category) && !input.DorsalMount)
                {
                    // Job mount-roll-thirds-1220: a dorsal sensor or scanner looks straight up, so from above it shows end on: each
                    // zone's section (its share of the part's width across, the part's own height along the ship), its sensing face last.
                    var r = slot.RectM;
                    foreach (var zone in spec.Zones)
                    {
                        double rx = r.Length / 2, ry = r.Width * Math.Clamp(zone.H, 0, 1) / 2;
                        double[] flat;
                        if (zone.Op == ZoneOp.Disc)
                        {
                            flat = new double[DiscSegments * 2];
                            for (int i = 0; i < DiscSegments; i++)
                            {
                                double a = 2 * Math.PI * i / DiscSegments;
                                flat[2 * i] = r.Centre.X + rx * Math.Cos(a);
                                flat[2 * i + 1] = r.Centre.Y + ry * Math.Sin(a);
                            }
                        }
                        else
                            flat = new[] { r.Centre.X - rx, r.Centre.Y - ry, r.Centre.X + rx, r.Centre.Y - ry, r.Centre.X + rx, r.Centre.Y + ry, r.Centre.X - rx, r.Centre.Y + ry };
                        parts.Add(new ExternalPartShape(kind, true, flat, aft.X, aft.Y, slot.SlotId));
                    }
                }
                else
                {
                    foreach (var zone in spec.Zones)
                        parts.Add(new ExternalPartShape(kind, true, ZonePolygon(slot, zone), aft.X, aft.Y, slot.SlotId));
                }
            }
            return parts.ToArray();
        }

        /// <summary>
        /// The layout slots whose component is gone from the ship: destroyed components are removed from the ship's instances, and
        /// one still listed at 0 health counts too. Null when none, or when the layout does not describe the ship (an instance in a
        /// slot the layout lacks, or of another design, as after a refit), so a ship is never drawn with parts missing by mistake.
        /// </summary>
        public static HashSet<string>? DestroyedSlots(ShipLayout layout, IReadOnlyDictionary<string, ComponentInstance>? bySlot)
        {
            if (bySlot == null || bySlot.Count == 0)
                return null;
            foreach (var (slotId, instance) in bySlot)
            {
                var placed = layout.Find(slotId);
                if (placed == null || placed.ComponentDesignId != instance.Design.UniqueID)
                    return null;
            }
            HashSet<string>? gone = null;
            foreach (var slot in layout.Slots)
                if (!bySlot.TryGetValue(slot.SlotId, out var instance) || instance.HealthPercent <= 0)
                    (gone ??= new HashSet<string>(StringComparer.Ordinal)).Add(slot.SlotId);
            return gone;
        }

        /// <summary>
        /// <paramref name="parts"/> without the parts of destroyed slots. The very same array when nothing is dropped, so an intact
        /// ship keeps the array every ship of its design shares.
        /// </summary>
        public static ExternalPartShape[] Without(ExternalPartShape[] parts, IReadOnlySet<string>? destroyedSlots)
        {
            if (destroyedSlots == null || destroyedSlots.Count == 0)
                return parts;
            int kept = 0;
            foreach (var part in parts)
                if (!destroyedSlots.Contains(part.SlotId))
                    kept++;
            if (kept == parts.Length)
                return parts;
            var result = new ExternalPartShape[kept];
            int n = 0;
            foreach (var part in parts)
                if (!destroyedSlots.Contains(part.SlotId))
                    result[n++] = part;
            return result;
        }

        public static ExternalPartKind KindOf(CoreCategory category) => category switch
        {
            CoreCategory.Engines => ExternalPartKind.Engine,
            CoreCategory.Weapons => ExternalPartKind.Weapon,
            CoreCategory.Sensors => ExternalPartKind.Sensor,
            CoreCategory.Radiator => ExternalPartKind.Radiator,
            CoreCategory.Solar => ExternalPartKind.Solar,
            CoreCategory.Antenna => ExternalPartKind.Antenna,
            _ => ExternalPartKind.Other,
        };

        /// <summary>
        /// A zone's outline on the ship as flat x,y metres, counter-clockwise: its rectangle, the ellipse inscribed in it for a disc,
        /// or the nozzle outline of a bell (<see cref="BellProfile"/>, lip towards the component's aft end).
        /// </summary>
        public static double[] ZonePolygon(SlotPlacement slot, ShapeZone zone)
        {
            if (zone.Op == ZoneOp.Bell)
            {
                var outline = BellProfile.Outline();
                var bell = new double[outline.Length * 2];
                for (int i = 0; i < outline.Length; i++)
                {
                    var p = ZonePlacement.ZonePoint(slot, zone, outline[i].Along, outline[i].Across);
                    bell[2 * i] = p.X;
                    bell[2 * i + 1] = p.Y;
                }
                return bell;
            }
            var r = ZonePlacement.ZoneBounds(slot, zone);
            if (zone.Op != ZoneOp.Disc)
                return new[] { r.MinX, r.MinY, r.MaxX, r.MinY, r.MaxX, r.MaxY, r.MinX, r.MaxY };
            var flat = new double[DiscSegments * 2];
            double rx = r.Length / 2, ry = r.Width / 2;
            for (int i = 0; i < DiscSegments; i++)
            {
                double a = 2 * Math.PI * i / DiscSegments;
                flat[2 * i] = r.Centre.X + rx * Math.Cos(a);
                flat[2 * i + 1] = r.Centre.Y + ry * Math.Sin(a);
            }
            return flat;
        }

        /// <summary>
        /// Where the armour crosses a straddling slot that points out of <paramref name="face"/>: the outermost point of the armour
        /// outline on that side, along the line through the slot's centre (an X for fore and aft, a Y for port and starboard).
        /// When the line misses the outline, the solver's own crossing (<see cref="LayoutSettings.StraddleInsideFraction"/> in).
        /// </summary>
        public static double ArmorCut(Polygon2 outline, RectM slot, LayoutFace face)
        {
            bool alongX = face is LayoutFace.Fore or LayoutFace.Aft;
            double line = alongX ? slot.Centre.Y : slot.Centre.X;
            double? best = null;
            var v = outline.Vertices;
            for (int i = 0; i < v.Count; i++)
            {
                var a = v[i];
                var b = v[(i + 1) % v.Count];
                double la = alongX ? a.Y : a.X, lb = alongX ? b.Y : b.X;
                if ((la > line) == (lb > line))
                    continue;
                double t = (line - la) / (lb - la);
                double at = alongX ? a.X + t * (b.X - a.X) : a.Y + t * (b.Y - a.Y);
                bool further = face is LayoutFace.Fore or LayoutFace.Port ? at > best : at < best;
                if (best == null || further)
                    best = at;
            }
            if (best != null)
                return best.Value;
            var inside = HullContour.InsidePart(slot, face, LayoutSettings.Default.StraddleInsideFraction);
            return face switch
            {
                LayoutFace.Aft => inside.MinX,
                LayoutFace.Fore => inside.MaxX,
                LayoutFace.Port => inside.MaxY,
                _ => inside.MinY,
            };
        }

        /// <summary>
        /// The part of a polygon (flat x,y) beyond <paramref name="cut"/> on the <paramref name="face"/> side (aft: x below it,
        /// fore: x above, port: y above, starboard: y below), or null when less than <see cref="MinDepthM"/> of it is out there.
        /// </summary>
        public static double[]? ClipOutside(double[] polygon, LayoutFace face, double cut)
        {
            bool alongX = face is LayoutFace.Fore or LayoutFace.Aft;
            double sign = face is LayoutFace.Fore or LayoutFace.Port ? 1 : -1;
            // Signed distance past the cut, positive outside.
            double Out(int i) => sign * ((alongX ? polygon[2 * i] : polygon[2 * i + 1]) - cut);

            int n = polygon.Length / 2;
            var result = new List<double>(polygon.Length + 4);
            double deepest = 0;
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                double di = Out(i), dj = Out(j);
                deepest = Math.Max(deepest, di);
                if (di >= 0)
                {
                    result.Add(polygon[2 * i]);
                    result.Add(polygon[2 * i + 1]);
                }
                if ((di > 0 && dj < 0) || (di < 0 && dj > 0))
                {
                    double t = di / (di - dj);
                    result.Add(polygon[2 * i] + t * (polygon[2 * j] - polygon[2 * i]));
                    result.Add(polygon[2 * i + 1] + t * (polygon[2 * j + 1] - polygon[2 * i + 1]));
                }
            }
            if (deepest < MinDepthM || result.Count < 6)
                return null;
            return result.ToArray();
        }
    }
}
