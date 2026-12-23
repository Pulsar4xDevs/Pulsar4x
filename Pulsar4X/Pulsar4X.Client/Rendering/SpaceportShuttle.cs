using System;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>Which shuttle model is drawn: a ship's own orbital shuttle, or a colony Spaceport's surface-to-orbit ferry.</summary>
    public enum ShuttleVariant
    {
        /// <summary>A ship's own shuttle out of its shuttlebay (<see cref="CargoShuttle.Model"/>).</summary>
        Orbital,
        /// <summary>A colony Spaceport's shuttle flying up from the planet (<see cref="SpaceportShuttle.Model"/>).</summary>
        Spaceport,
    }

    /// <summary>
    /// A colony Spaceport's shuttle (<see cref="CargoShuttle.AddVisitors"/>): a heavier winged surface-to-orbit ferry, so shuttles
    /// coming up from a planet read differently from a ship's own boxy orbital shuttles (<see cref="CargoShuttle.Model"/>). Visual only.
    /// <para>
    /// Off-white upper surfaces, a flat charcoal heat-shield belly (under the body and the wings), blue markings (wing tips, fin top,
    /// a band behind the cockpit), the orbital shuttle's dark windscreen and engine glow (<see cref="CargoShuttle.Window"/>,
    /// <see cref="CargoShuttle.Glow"/>, same colours).
    /// </para>
    /// </summary>
    public static class SpaceportShuttle
    {
        /// <summary>Part of the ferry's off-white upper hull.</summary>
        public const byte Hull = 248;
        /// <summary>Part of the ferry's charcoal heat-shield belly (and its engine bells).</summary>
        public const byte HeatShield = 236;
        /// <summary>Part of the ferry's blue markings.</summary>
        public const byte Stripe = 235;

        /// <summary>True for a lit part only the ferry has (its windscreen and glow are the orbital shuttle's).</summary>
        public static bool IsPart(byte part) => part is Hull or HeatShield or Stripe;

        /// <summary>A ferry part's colour before lighting, 0..1.</summary>
        public static (float R, float G, float B) Colour(byte part) => part switch
        {
            HeatShield => (0.20f, 0.21f, 0.23f),
            Stripe => (0.16f, 0.38f, 0.82f),
            _ => (0.94f, 0.94f, 0.91f),
        };

        /// <summary>
        /// A Spaceport shuttle's length, m. Spaceport ferries 1223: 14 m (was 8 m, 1.75x), a heavy surface-to-orbit cargo and tanker
        /// ferry that reads as substantial beside a ship, still well short of a Starship's hull. Ship-bay shuttles keep their own
        /// sizes (<see cref="CargoShuttle.LengthOf"/>).
        /// </summary>
        public const double LengthM = 14;

        /// <summary>How far the ferry's flat belly lies below its middle, in its lengths (the body's bottom in <see cref="Model"/>):
        /// where its refuelling hose leaves it (<see cref="RefuelHose.PortOf"/>).</summary>
        public const double BellyShare = 0.08;

        /// <summary>The booster's length, in ferry lengths.</summary>
        public const double BoosterLengths = 1.5;

        /// <summary>
        /// The first stage a ferry is launched on from a heavy planet (<see cref="SpaceportFerryFlight.HasBooster"/>), scaled as the ferry's
        /// <see cref="Model"/> is (<see cref="BoosterLengths"/> long), nose along +X, middle at the origin: an off-white tank with a charcoal
        /// open top and skirt, a blue band, four fins and three engine bells.
        /// </summary>
        public static readonly Mesh3D Booster = BuildBooster();

        static Mesh3D BuildBooster()
        {
            var b = new ModelMeshBuilder();
            const double half = BoosterLengths / 2, radius = 0.15;
            void Ring(double from, double to, double r0, double r1, byte part)
                => b.RevolveAlong(from, 0, 0, 1, 0, 0, new[] { 0, to - from }, new[] { r0, r1 }, part);
            Ring(-half + 0.08, -half + 0.22, radius * 1.1, radius, HeatShield);
            Ring(-half + 0.22, 0.42, radius, radius, Hull);
            Ring(0.42, 0.5, radius, radius, Stripe);
            Ring(0.5, 0.62, radius, radius, Hull);
            Ring(0.62, half - 0.04, radius, 0.11, HeatShield);
            for (int k = 0; k < 3; k++)
            {
                double a = 2 * Math.PI * k / 3;
                b.RevolveAlong(-half + 0.08, 0.07 * Math.Cos(a), 0.07 * Math.Sin(a), -1, 0, 0, new[] { 0, 0.08 }, new[] { 0.03, 0.055 }, HeatShield);
            }
            // Fins: out from the skirt, a thin slab each, swept.
            for (int k = 0; k < 4; k++)
            {
                double a = Math.PI / 4 + Math.PI / 2 * k, c = Math.Cos(a), s = Math.Sin(a);
                var xs = new[] { -half + 0.04, -half + 0.4 };
                var ys = new double[2][];
                var zs = new double[2][];
                for (int j = 0; j < 2; j++)
                {
                    double inner = radius * 0.9, outer = j == 0 ? 0.32 : 0.17, t = 0.012;
                    ys[j] = new[] { inner * c - t * s, outer * c - t * s, outer * c + t * s, inner * c + t * s };
                    zs[j] = new[] { inner * s + t * c, outer * s + t * c, outer * s - t * c, inner * s - t * c };
                }
                b.Loft(xs, ys, zs, (_, _) => Stripe, Stripe);
            }
            return b.ToMesh();
        }

        /// <summary>The model drawn for <paramref name="variant"/>.</summary>
        public static Mesh3D ModelFor(ShuttleVariant variant) => variant == ShuttleVariant.Spaceport ? Model : CargoShuttle.Model;

        /// <summary>
        /// One Spaceport shuttle, 1 m long, nose along +X, up +Z, middle at the origin: a broad flat-bellied body tapering to a
        /// blunt nose with a windscreen on top, low swept delta wings, a swept tail fin, two engine bells at the tail with a glow
        /// behind each.
        /// </summary>
        public static readonly Mesh3D Model = BuildModel();

        static Mesh3D BuildModel()
        {
            var b = new ModelMeshBuilder();

            // Body: x, half width, top, bottom. Faces round each section: 0-2 over the top (port chamfer, top, starboard chamfer),
            // 3 starboard side, 4-6 under the belly, 7 port side.
            var body = new (double X, double W, double Top, double Bottom)[]
            {
                (-0.50, 0.13, 0.09, -0.07),
                (-0.40, 0.16, 0.11, -0.08),
                (0.08, 0.16, 0.11, -0.08),
                (0.26, 0.13, 0.11, -0.08),
                (0.42, 0.08, 0.05, -0.07),
                (0.50, 0.03, 0.00, -0.05),
            };
            var xs = new double[body.Length];
            var ys = new double[body.Length][];
            var zs = new double[body.Length][];
            for (int k = 0; k < body.Length; k++)
            {
                var (x, w, top, bottom) = body[k];
                double h = top - bottom, upper = 0.35 * h, lower = 0.12 * h, wc = 0.65 * w, wb = 0.85 * w;
                xs[k] = x;
                ys[k] = new[] { w, wc, -wc, -w, -w, -wb, wb, w };
                zs[k] = new[] { top - upper, top, top, top - upper, bottom + lower, bottom, bottom, bottom + lower };
            }
            b.Loft(xs, ys, zs, (k, j) =>
                j is 4 or 5 or 6 ? HeatShield
                : k == 3 && j <= 2 ? CargoShuttle.Window
                : k == 2 && j is 3 or 7 ? Stripe
                : Hull, HeatShield);

            foreach (int side in new[] { 1, -1 })
            {
                // A low delta wing: straight trailing edge, swept leading edge, a little dihedral; blue outer top and tip,
                // heat-shield underneath. Corners round each section: inner top, mid top, outer top, outer bottom, mid bottom, inner bottom.
                var wing = new (double X, double Outer)[] { (-0.44, 0.44), (0.14, 0.13) };
                var wx = new double[wing.Length];
                var wy = new double[wing.Length][];
                var wz = new double[wing.Length][];
                for (int k = 0; k < wing.Length; k++)
                {
                    var (x, outer) = wing[k];
                    double inner = 0.12, mid = inner + 0.65 * (outer - inner);
                    double lift = 0.08 * (outer - inner), midLift = 0.65 * lift;
                    wx[k] = x;
                    wy[k] = new[] { inner, mid, outer, outer, mid, inner };
                    wz[k] = new[] { -0.04, -0.04 + midLift, -0.045 + lift, -0.065 + lift, -0.07 + midLift, -0.075 };
                    for (int j = 0; j < 6; j++)
                        wy[k][j] *= side;
                }
                b.Loft(wx, wy, wz, (k, j) => j is 1 or 2 ? Stripe : j is 3 or 4 ? HeatShield : Hull, Hull);

                // An engine bell at the tail, the glow behind it.
                double ey = side * 0.065;
                b.RevolveAlong(-0.50, ey, 0.01, -1, 0, 0, new[] { 0, 0.05 }, new[] { 0.035, 0.05 }, HeatShield);
                b.RevolveAlong(-0.55, ey, 0.01, -1, 0, 0, new[] { 0, 0.05, 0.14 }, new[] { 0.045, 0.035, 0 }, CargoShuttle.Glow);
            }

            // The tail fin: thin, swept, its top half blue. Corners: port base, port mid, port top, starboard top, starboard mid,
            // starboard base.
            var fin = new (double X, double Base, double Top)[] { (-0.49, 0.08, 0.32), (-0.38, 0.10, 0.31), (-0.12, 0.10, 0.12) };
            var fx = new double[fin.Length];
            var fy = new double[fin.Length][];
            var fz = new double[fin.Length][];
            for (int k = 0; k < fin.Length; k++)
            {
                var (x, bottom, top) = fin[k];
                double mid = (bottom + top) / 2, t = 0.014;
                fx[k] = x;
                fy[k] = new[] { t, t, t, -t, -t, -t };
                fz[k] = new[] { bottom, mid, top, top, mid, bottom };
            }
            b.Loft(fx, fy, fz, (k, j) => j is 1 or 2 or 3 ? Stripe : Hull, Hull);
            return b.ToMesh();
        }
    }
}
