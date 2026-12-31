using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Damage
{
    /// <summary>
    /// A warp drive's ring as the 3D views draw it (ship visuals 1224): a heavy machined band with a flange along each edge and a rib
    /// down the middle, coil housings clamped round it, and at each of the scene's spokes a pylon: a broad fin, a root block at the
    /// hull, a saddle over the ring and a brace fore and aft. For the view only, as a support's truss is: the mass and what a hit
    /// meets stay the scene's thin loop of beads and its spokes (<see cref="ShipSceneBuilder"/>), which run down the middle of this.
    /// </summary>
    public static class WarpRingModel
    {
        /// <summary>The band's half-thickness (out from the ship's axis) as a share of the ring's radius.</summary>
        public const double Thickness = 0.065;

        /// <summary>The band's half-width along the ship, half-thicknesses.</summary>
        public const double Breadth = 1.4;

        /// <summary>Places round the ring for a coil housing or a pylon; a pylon takes every fourth.</summary>
        public const int Places = 16;

        /// <summary>The band's half-thickness for a ring of <paramref name="radius"/>, never thinner than the scene's own tube.</summary>
        public static double HalfThickness(double radius, double tube) => Math.Max(Thickness * radius, 1.3 * tube);

        /// <summary>The band's half-width along the ship.</summary>
        public static double HalfBreadth(double radius, double tube) => Breadth * HalfThickness(radius, tube);

        // The band's section, counter-clockwise: X out from the ship's axis in half-thicknesses, Y along the ship in half-breadths.
        static readonly (double Out, double Along)[] Profile =
        {
            (1, -0.92), (1, -0.62), (0.72, -0.54), (0.72, -0.20), (0.92, -0.14), (0.92, 0.14), (0.72, 0.20), (0.72, 0.54), (1, 0.62), (1, 0.92),
            (0.7, 1), (-0.55, 1), (-1, 0.62), (-1, -0.62), (-0.55, -1), (0.7, -1),
        };

        /// <summary>The solids drawn for the ring whose beads are <paramref name="beads"/> and whose spokes are <paramref name="spokes"/>: the band first.</summary>
        internal static List<ReplaySolid3D> Solids(IReadOnlyList<ModuleVolume3D> beads, IEnumerable<ModuleVolume3D> spokes, HullBody3D? hull)
        {
            var bead = beads[0];
            double x = bead.CenterM.X, radius = Math.Sqrt(bead.CenterM.Y * bead.CenterM.Y + bead.CenterM.Z * bead.CenterM.Z);
            double t = HalfThickness(radius, bead.HalfExtentsM.X), b = HalfBreadth(radius, bead.HalfExtentsM.X);
            var result = new List<ReplaySolid3D>
            {
                new(new ZoneSolid3D(SolidForm.Torus, new Vec3d(x, 0, 0), new Vec3d(1, 0, 0), 2 * b, 2 * (radius + t), 2 * (radius + t),
                    beads.Sum(v => v.Solid?.VolumeM3 ?? 0))
                {
                    Section = Profile.Select(p => new Vec2d(p.Out * t, p.Along * b)).ToList(),
                    ZoneId = ShipPartFigures.Ring,
                }, 0, 1, bead.MaterialKey, false),
            };
            // A box centred `out` from the ship's axis toward (y, z): so long outward, round the ring and along the ship.
            void Block(double y, double z, double from, double to, double round, double along)
            {
                var axis = new Vec3d(0, y, z);
                var centre = new Vec3d(x, y * (from + to) / 2, z * (from + to) / 2);
                // Across is along the ship, unless the axis stands straight up: then up is (ZoneSolids.Frame).
                bool upright = Math.Abs(y) < 1e-9;
                result.Add(new ReplaySolid3D(new ZoneSolid3D(SolidForm.Cuboid, centre, axis, to - from, upright ? round : along, upright ? along : round,
                    (to - from) * round * along) { ZoneId = ShipPartFigures.RingBlock }, 0, 1, bead.MaterialKey, false));
            }

            for (int k = 0; k < Places; k++)
            {
                if (k % (Places / 4) == 0)
                    continue;
                double a = 2 * Math.PI * k / Places;
                Block(Math.Cos(a), Math.Sin(a), radius - 1.15 * t, radius + 1.15 * t, 2.4 * t, 1.7 * b);
            }

            foreach (var spoke in spokes)
            {
                bool across = Math.Abs(spoke.CenterM.Y) > Math.Abs(spoke.CenterM.Z);
                double y = across ? Math.Sign(spoke.CenterM.Y) : 0, z = across ? 0 : Math.Sign(spoke.CenterM.Z);
                double length = 2 * (across ? spoke.HalfExtentsM.Y : spoke.HalfExtentsM.Z), inner = radius - length;
                double HullAt(double at)
                {
                    if (hull is not { Stations.Count: > 0 })
                        return inner;
                    var (halfWidth, halfHeight) = ShipSceneBuilder.HullHalvesAt(hull, at);
                    return Math.Min(radius - t, across ? halfWidth : halfHeight);
                }
                double skin = Math.Max(inner, HullAt(x));
                Block(y, z, inner, radius, 0.9 * t, 1.5 * b);
                Block(y, z, inner, skin + 0.3 * (radius - skin), 1.9 * t, 2.2 * b);
                Block(y, z, radius - 1.3 * t, radius + 1.3 * t, 3.4 * t, 2.2 * b);
                foreach (int way in new[] { 1, -1 })
                {
                    // From inside the hull's skin out to the saddle.
                    double foot = x + way * 3.2 * b, low = ShipSceneBuilder.WarpSpokeDepth * HullAt(foot), high = radius - t;
                    double dx = x - foot, dr = high - low, l = Math.Sqrt(dx * dx + dr * dr), m = (low + high) / 2;
                    if (dr > 0)
                        result.Add(new ReplaySolid3D(new ZoneSolid3D(SolidForm.Cylinder, new Vec3d((foot + x) / 2, y * m, z * m),
                            new Vec3d(dx / l, y * dr / l, z * dr / l), l, 0.6 * t, 0.6 * t, Math.PI * 0.09 * t * t * l) { ZoneId = ShipPartFigures.RingPylon }, 0, 1, bead.MaterialKey, false));
                }
            }
            return result;
        }
    }
}
