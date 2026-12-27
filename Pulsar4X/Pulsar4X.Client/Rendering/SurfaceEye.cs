using System;
using Pulsar4X.Orbital;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// Colony surface perspective: the eye a colony's ground is seen from (<see cref="Camera.SurfaceEyeFrom"/>), in a view frame (X right,
    /// Y up the screen, Z toward the viewer) and in any one unit: metres from a body's centre for <see cref="ColonyPatchRenderer"/>, radii
    /// for <see cref="PlanetFrame"/>. It looks straight down -Z at <see cref="Look"/>, the ground under the middle of the window, from
    /// <see cref="Distance"/> in front of it. A point at Look's depth keeps its orthographic place; one nearer the eye is drawn bigger and
    /// farther from Look, one farther off smaller and nearer to it, by <see cref="Scale"/>. A point at or past the near plane
    /// (<see cref="Camera.NearPlaneFraction"/> of the distance short of the eye) takes the near plane's scale, so nothing turns over behind
    /// the eye. The default (no distance) is orthographic: every scale 1.
    /// </summary>
    public readonly record struct SurfaceEye(Vector3 Look, double Distance)
    {
        /// <summary>Orthographic.</summary>
        public static SurfaceEye None => default;

        /// <summary>Whether the eye is at a finite distance (else orthographic).</summary>
        public bool IsPerspective => Distance > 0 && double.IsFinite(Distance);

        /// <summary>How far past Look's depth toward the eye the near plane is.</summary>
        public double NearDepth => Distance * (1 - Camera.NearPlaneFraction);

        /// <summary>How far out along a ray from the eye the ground is taken at most, in eye distances to Look's depth
        /// (<see cref="Ground"/>): farther is just under the horizon, or over it.</summary>
        public const double FarthestRay = 1 / Camera.NearPlaneFraction;

        /// <summary>The drawn size at view depth <paramref name="z"/> over the orthographic one: Distance / (Distance - (z - Look.Z)),
        /// held at the near plane's; 1 when orthographic.</summary>
        public double Scale(double z)
            => IsPerspective ? Distance / Math.Max(Distance - (z - Look.Z), Distance * Camera.NearPlaneFraction) : 1;

        /// <summary>Whether view depth <paramref name="z"/> is at or past the near plane (never when orthographic).</summary>
        public bool Behind(double z) => IsPerspective && z - Look.Z >= NearDepth;

        /// <summary>Where the view point <paramref name="v"/> is seen, in the view frame's X and Y (its orthographic place at Look's depth).</summary>
        public (double X, double Y) Seen(Vector3 v)
        {
            double s = Scale(v.Z);
            return (Look.X + (v.X - Look.X) * s, Look.Y + (v.Y - Look.Y) * s);
        }

        /// <summary>The inverse of <see cref="Seen"/> at view depth <paramref name="z"/>: the view X and Y seen at (<paramref name="x"/>, <paramref name="y"/>).</summary>
        public (double X, double Y) Unseen(double x, double y, double z)
        {
            double s = Scale(z);
            return (Look.X + (x - Look.X) / s, Look.Y + (y - Look.Y) / s);
        }

        /// <summary>The same eye in another unit: everything times <paramref name="k"/>.</summary>
        public SurfaceEye Scaled(double k) => IsPerspective && k > 0 && double.IsFinite(k) ? new SurfaceEye(Look * k, Distance * k) : None;

        /// <summary>Whether a point <paramref name="v"/> on a sphere of <paramref name="radius"/> about the view frame's origin faces the eye,
        /// over the horizon from there: (eye · v) above radius · |v|. Orthographic, whether it is on the near half (Z above 0).</summary>
        public bool Faces(Vector3 v, double radius)
        {
            if (!IsPerspective)
                return v.Z > 0;
            double toEye = Look.X * v.X + Look.Y * v.Y + (Look.Z + Distance) * v.Z;
            return toEye > radius * v.Length();
        }

        /// <summary>
        /// The point of the ground plane through Look (square to <paramref name="normal"/>, whose Z is above 0) seen at
        /// (<paramref name="x"/>, <paramref name="y"/>): the exact inverse of <see cref="Seen"/> on that plane. Along the ray from the eye
        /// when it meets the plane in front of the near plane, else where the near plane's scale puts a nearer point there. Over the
        /// horizon, or past <see cref="FarthestRay"/> toward it, there is no ground drawn to meet: the ray's point that far out is given.
        /// Orthographic, the plane's point straight along the view.
        /// </summary>
        public Vector3 Ground(double x, double y, Vector3 normal)
        {
            double dx = x - Look.X, dy = y - Look.Y;
            double across = normal.X * dx + normal.Y * dy;
            if (!IsPerspective)
                return new Vector3(x, y, normal.Z != 0 ? Look.Z - across / normal.Z : Look.Z);
            double d = Distance, near = Camera.NearPlaneFraction;
            // The ray from the eye, (0, 0, d) over Look, through (dx, dy) at Look's depth, t of the way there: t = 1 at Look's depth.
            double down = normal.Z * d - across;
            if (down > 0)
            {
                double t = normal.Z * d / down;
                if (t >= near && t <= FarthestRay)
                    return new Vector3(Look.X + t * dx, Look.Y + t * dy, Look.Z + d * (1 - t));
            }
            if (normal.Z != 0)
            {
                // Nearer than the near plane a point is drawn at the near plane's scale: (dx, dy) is near times its offset.
                double gx = near * dx, gy = near * dy, z = -(normal.X * gx + normal.Y * gy) / normal.Z;
                if (z >= NearDepth)
                    return new Vector3(Look.X + gx, Look.Y + gy, Look.Z + z);
            }
            return new Vector3(Look.X + FarthestRay * dx, Look.Y + FarthestRay * dy, Look.Z + d * (1 - FarthestRay));
        }
    }
}
