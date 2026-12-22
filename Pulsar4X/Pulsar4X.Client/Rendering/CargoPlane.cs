using System;
using System.Collections.Generic;
using Pulsar4X.Orbital;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// Cargo planes 1222: the geometry of the cargo planes the map flies between two colonies on one body
    /// (<see cref="Pulsar4X.Api.CargoPlaneFlightView"/>, timed by <see cref="Pulsar4X.Api.CargoPlaneSchedule"/>). Visual only.
    /// <para>
    /// A plane flies the great circle between the two sites, climbing to a cruise height that is cheated well above a real one
    /// (<see cref="CruiseAltitudeShare"/> of the body's radius at mid-leg) so it stands off the ground when seen from space, and it is
    /// drawn at least <see cref="MinLengthPx"/> long, whatever its true size (<see cref="LengthM"/>) at this zoom.
    /// </para>
    /// </summary>
    public static class CargoPlane
    {
        /// <summary>A jet freighter's true length, metres.</summary>
        public const double LengthM = 70;

        /// <summary>The shortest a plane is drawn, pixels, so it reads as a plane when zoomed out over the planet.</summary>
        public const double MinLengthPx = 14;

        /// <summary>The cruise height at mid-leg, as a share of the body's radius (cheated: a real 11 km is 0.2 % of Earth's).</summary>
        public const double CruiseAltitudeShare = 0.015;

        /// <summary>How much of a leg the contrail trails behind a plane.</summary>
        public const double ContrailShare = 0.12;

        /// <summary>Planes are not drawn while the body is smaller than this on screen, pixels of radius.</summary>
        public const double MinBodyRadiusPx = 8;

        /// <summary>A plane's drawn length, pixels, at <paramref name="pxPerM"/>: its true length, at least <see cref="MinLengthPx"/>.</summary>
        public static double DrawnLengthPx(double pxPerM)
            => Math.Max(MinLengthPx, double.IsFinite(pxPerM) && pxPerM > 0 ? LengthM * pxPerM : 0);

        /// <summary>Spherical interpolation from unit vector <paramref name="a"/> to unit vector <paramref name="b"/>, the shorter way.</summary>
        public static Vector3 Slerp(Vector3 a, Vector3 b, double t)
        {
            double cos = Math.Clamp(Vector3.Dot(a, b), -1, 1);
            double omega = Math.Acos(cos);
            double sin = Math.Sin(omega);
            if (sin < 1e-6)
            {
                // The same place, or opposite ends of the body: a straight blend, put back on the sphere.
                var blend = a * (1 - t) + b * t;
                return blend.Length() > 1e-9 ? Unit(blend) : a;
            }
            return a * (Math.Sin((1 - t) * omega) / sin) + b * (Math.Sin(t * omega) / sin);
        }

        /// <summary>
        /// Where a plane is at <paramref name="along"/> (0..1) of the leg from <paramref name="from"/> to <paramref name="to"/> (world
        /// positions on the body), around the body's centre <paramref name="centre"/> of <paramref name="radiusM"/>: on the great circle,
        /// up at the cheated cruise height mid-leg and down on the ground at each end.
        /// </summary>
        public static Vector3 ArcPoint(Vector3 centre, Vector3 from, Vector3 to, double along, double radiusM)
        {
            var a = from - centre;
            var b = to - centre;
            if (a.Length() <= 0 || b.Length() <= 0)
                return centre;
            along = Math.Clamp(along, 0, 1);
            var up = Slerp(Unit(a), Unit(b), along);
            double height = radiusM * (1 + CruiseAltitudeShare * Math.Sin(Math.PI * along));
            return centre + up * height;
        }

        static Vector3 Unit(Vector3 v) => v * (1.0 / v.Length());

        /// <summary>
        /// The plane's top-view outline, closed, in screen pixels: centred on <paramref name="centre"/>, nose along
        /// <paramref name="heading"/> (need not be unit length), <paramref name="lengthPx"/> long: fuselage, swept wings and tailplane.
        /// </summary>
        public static Vector2[] Silhouette(Vector2 centre, Vector2 heading, double lengthPx)
        {
            double len = Math.Sqrt(heading.X * heading.X + heading.Y * heading.Y);
            var h = len > 1e-9 ? new Vector2(heading.X / len, heading.Y / len) : new Vector2(1, 0);
            var n = new Vector2(-h.Y, h.X);
            // One side, nose to tail, in plane lengths (x forward, y out to the side); the other side is its mirror.
            (double X, double Y)[] side =
            {
                (0.50, 0.00), (0.44, 0.045), (0.12, 0.05), (-0.06, 0.48), (-0.15, 0.48), (-0.10, 0.05),
                (-0.36, 0.035), (-0.43, 0.20), (-0.50, 0.20), (-0.48, 0.00),
            };
            var points = new List<Vector2>(side.Length * 2);
            foreach (var (x, y) in side)
                points.Add(At(x, y));
            for (int i = side.Length - 2; i >= 0; i--)
                points.Add(At(side[i].X, -side[i].Y));
            return points.ToArray();

            Vector2 At(double x, double y) => new(
                centre.X + (h.X * x + n.X * y) * lengthPx,
                centre.Y + (h.Y * x + n.Y * y) * lengthPx);
        }

        /// <summary>
        /// The contrail behind a plane at <paramref name="along"/>, as shares of the leg from the plane back: <paramref name="steps"/>+1
        /// values, the first <paramref name="along"/>, the rest going back the way it came (down when outbound, up when returning),
        /// never past either end.
        /// </summary>
        public static double[] ContrailAlongs(double along, bool returning, int steps = 6)
        {
            var result = new double[steps + 1];
            for (int i = 0; i <= steps; i++)
            {
                double back = ContrailShare * i / steps;
                result[i] = Math.Clamp(returning ? along + back : along - back, 0, 1);
            }
            return result;
        }
    }
}
