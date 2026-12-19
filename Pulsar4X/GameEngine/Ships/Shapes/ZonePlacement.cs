using System;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Ships.Shapes
{
    /// <summary>
    /// Where a zone of a <see cref="ComponentShapeSpec"/> lies once its component is placed (and turned) on the ship, in the
    /// ship's plan frame (+X fore, +Y port, metres). Shared by the designer's layout view and the map's external parts.
    /// </summary>
    public static class ZonePlacement
    {
        /// <summary>The component's own length (along its X) and width before the placement's rotation.</summary>
        public static (double LengthM, double WidthM) Envelope(SlotPlacement placement)
            => placement.RotationDeg is 90 or 270 ? (placement.RectM.Width, placement.RectM.Length) : (placement.RectM.Length, placement.RectM.Width);

        /// <summary>
        /// A zone's rectangle in the ship frame. In the component's own frame u runs aft to fore (zone X is from the aft end) and v
        /// starboard to port; the frame is turned counter-clockwise by the placement's rotation and centred on its rectangle.
        /// </summary>
        public static RectM ZoneBounds(SlotPlacement placement, ShapeZone zone)
        {
            var (lengthM, widthM) = Envelope(placement);
            double u0 = (zone.X - 0.5) * lengthM, u1 = (zone.X + zone.W - 0.5) * lengthM;
            var (v0, v1) = Across(zone, widthM);
            var a = Turn(placement, u0, v0);
            var b = Turn(placement, u1, v1);
            var c = placement.RectM.Centre;
            return RectM.FromMinMax(c.X + Math.Min(a.X, b.X), c.Y + Math.Min(a.Y, b.Y), c.X + Math.Max(a.X, b.X), c.Y + Math.Max(a.Y, b.Y));
        }

        /// <summary>
        /// A point of a zone's own box in the ship frame: <paramref name="along"/> 0 at its aft edge to 1 at its fore edge,
        /// <paramref name="across"/> 0 at its starboard edge to 1 at its port edge. Turning keeps the winding of an outline.
        /// </summary>
        public static Vec2 ZonePoint(SlotPlacement placement, ShapeZone zone, double along, double across)
        {
            var (lengthM, widthM) = Envelope(placement);
            var (v0, v1) = Across(zone, widthM);
            var p = Turn(placement, (zone.X + zone.W * along - 0.5) * lengthM, v0 + (v1 - v0) * across);
            var c = placement.RectM.Centre;
            return new Vec2(c.X + p.X, c.Y + p.Y);
        }

        // The zone's starboard and port edges (v) in the component's own frame.
        static (double V0, double V1) Across(ShapeZone zone, double widthM)
        {
            double h = zone.H * widthM;
            return zone.Side switch
            {
                ShapeSide.Port => (widthM / 2 - h, widthM / 2),
                ShapeSide.Starboard => (-widthM / 2, -widthM / 2 + h),
                _ => (-h / 2, h / 2),
            };
        }

        /// <summary>A point of the component's own frame (u fore, v port, from its centre) turned by the placement's rotation.</summary>
        public static Vec2 Turn(SlotPlacement placement, double u, double v) => placement.RotationDeg switch
        {
            90 => new Vec2(-v, u),
            180 => new Vec2(-u, -v),
            270 => new Vec2(v, -u),
            _ => new Vec2(u, v),
        };
    }
}
