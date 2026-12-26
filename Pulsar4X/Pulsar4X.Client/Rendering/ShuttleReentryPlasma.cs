
using System;
using Pulsar4X.Api;
using Pulsar4X.Orbital;
using SDL3;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// Shuttle reentry 1226: the plasma sheath round a colony Spaceport's ferry on its way down through air, in the ferry's own frame
    /// (1 m long, nose +X, top +Z), the same self-lit glow as a drop pod's (<see cref="DropPodCapsule.ReentryCore"/> yellow-white hot
    /// core, <see cref="DropPodCapsule.ReentryOuter"/> orange outer plasma). Visual only.
    /// <para>
    /// The ferry flies belly first, so the shock layer sits on its windward belly and nose: under the flat heat-shield belly, nose and
    /// wing leading edges of a <see cref="SpaceportStyle.Runway"/> winged ferry, and over the tiled windward half, nose and flaps of a
    /// <see cref="SpaceportStyle.CatchTower"/> cylinder. Behind it an orange wake streams aft, longer the hotter it burns.
    /// </para>
    /// <para>
    /// A ship on an aerobraking pass wears the same: a sheath the size of its hull (<see cref="HullSheath"/>), and the glow and the wake
    /// the ferry has.
    /// </para>
    /// </summary>
    public static class ShuttleReentryPlasma
    {
        /// <summary>The sheath at <paramref name="heat"/> (0..1) for the ferry of a Spaceport of <paramref name="style"/>.</summary>
        public static Mesh3D Sheath(SpaceportStyle style, double heat)
            => style == SpaceportStyle.CatchTower ? Tower(heat) : Winged(heat);

        // Built once per style and twentieth of heat.
        static readonly Mesh3D?[] Cache = new Mesh3D?[2 * 21];

        /// <summary>The sheath at <paramref name="heat"/>, kept from call to call (heat rounded to twentieths).</summary>
        public static Mesh3D CachedSheath(SpaceportStyle style, double heat)
        {
            int step = (int)Math.Round(Math.Clamp(heat, 0, 1) * 20);
            int i = (style == SpaceportStyle.CatchTower ? 21 : 0) + step;
            return Cache[i] ??= Sheath(style, step / 20.0);
        }

        static Mesh3D Winged(double heat)
        {
            var b = new ModelMeshBuilder();
            double g = Math.Clamp(heat, 0, 1);
            double swell = 0.02 + 0.03 * g;
            // Outer plasma: a flattened shell wrapped under the belly and round the nose, streaming aft.
            double tail = 0.55 + 1.3 * g;
            Shell(b, -0.085, 0.20, 0.10, swell, 0.52, -0.50 - tail, DropPodCapsule.ReentryOuter, 0.55);
            // Hot core: tight against the belly and the blunt nose.
            Shell(b, -0.085, 0.17, 0.06, 0.012 + 0.012 * g, 0.53 + 0.03 * g, -0.30, DropPodCapsule.ReentryCore, 0.35);
            // Wing leading edges: a thin hot strip along each swept edge, on the underside.
            foreach (int side in new[] { 1, -1 })
                LeadingEdge(b, side, g);
            return b.ToMesh();
        }

        static Mesh3D Tower(double heat)
        {
            var b = new ModelMeshBuilder();
            double g = Math.Clamp(heat, 0, 1);
            double tail = 0.6 + 1.5 * g;
            // Outer plasma over the tiled windward half (lower half, -Z) and the nose, trailing aft.
            Shell(b, -0.085, 0.10, 0.085, 0.025 + 0.035 * g, 0.52, -0.50 - tail, DropPodCapsule.ReentryOuter, 0.6);
            Shell(b, -0.085, 0.085, 0.05, 0.012 + 0.012 * g, 0.53 + 0.03 * g, -0.25, DropPodCapsule.ReentryCore, 0.4);
            // The flaps, out to the sides and a little below: hot edges.
            foreach (int side in new[] { 1, -1 })
            {
                double y = side * 0.2;
                Strip(b, (0.36, y * 0.6, -0.03), (0.20, y, -0.05), 0.02 + 0.02 * g, DropPodCapsule.ReentryCore);
                Strip(b, (-0.22, y * 0.7, -0.03), (-0.49, y * 1.05, -0.05), 0.025 + 0.02 * g, DropPodCapsule.ReentryCore);
            }
            return b.ToMesh();
        }

        /// <summary>The sheath at <paramref name="heat"/> (0..1) round the windward half of a ship's hull, metres, in the ship's frame
        /// (+X nose, +Z top): as wide as the hull all along it, then narrowing into the wake.</summary>
        public static Mesh3D HullSheath(double lengthM, double widthM, double heat)
        {
            var b = new ModelMeshBuilder();
            double g = Math.Clamp(heat, 0, 1), half = widthM / lengthM / 2;
            Shell(b, 0, half, half, (0.12 + 0.18 * g) * half, 0.53, -1.0 - 1.3 * g, DropPodCapsule.ReentryOuter, 0.5, true, lengthM);
            Shell(b, 0, half, half, (0.04 + 0.06 * g) * half, 0.51 + 0.02 * g, -0.45, DropPodCapsule.ReentryCore, 0.5, true, lengthM);
            return b.ToMesh();
        }

        /// <summary>The wake <paramref name="age"/> (0 at the craft, 1 at its end) along: its width, for a craft drawn <paramref name="px"/>
        /// pixels big and burning at <paramref name="peak"/>, and its colour, hot white-yellow, then orange, dying to dark red.</summary>
        internal static (double Width, SDL.FColor Colour) Wake(double age, double px, double peak, double alpha)
            => (px * (0.7 - 0.45 * age) * (0.6 + 0.6 * peak), TrafficGeometry.Colour(1, 0.85 - 0.5 * age, 0.55 - 0.45 * age, 0.8 * alpha));

        /// <summary>The glow round a craft too small for its sheath: at (<paramref name="x"/>, <paramref name="y"/>), its nose along
        /// <paramref name="h"/>, drawn <paramref name="px"/> pixels long, <paramref name="g"/> hot.</summary>
        internal static void Glow(TrafficGeometry light, double x, double y, double px, double g, Vector2 h, double alpha)
        {
            light.Glow(x, y, px * (0.9 + 1.2 * g), px * (0.6 + 0.6 * g), h,
                TrafficGeometry.Colour(1, 0.45, 0.12, 0.5 * g * alpha), TrafficGeometry.Colour(1, 0.25, 0.05, 0));
            light.Glow(x, y, px * (0.4 + 0.3 * g), px * (0.35 + 0.2 * g), h,
                TrafficGeometry.Colour(1, 0.95, 0.75, 0.85 * g * alpha), TrafficGeometry.Colour(1, 0.7, 0.35, 0));
        }

        /// <summary><paramref name="heat"/> as it flickers at <paramref name="seconds"/> of wall time.</summary>
        internal static double Flicker(double heat, double seconds) => heat * (0.85 + 0.15 * Math.Sin(seconds * 41) * Math.Sin(seconds * 23 + 1.3));

        // A half shell on the belly side (-Z): from the nose at xNose back to xTail, half width wide, centred bellyZ below the axis,
        // standing off by gap. Flattened to flat of its round depth. Open toward the belly, fading aft to a point: all the way from the
        // nose, or, hugging a hull (x 0.5 to -0.5), from where that ends. All of it scale times bigger.
        static void Shell(ModelMeshBuilder b, double bellyZ, double wide, double deep, double gap, double xNose, double xTail, byte part, double flat,
            bool hug = false, double scale = 1)
        {
            const int along = 10, round = 8;
            double w = wide + gap, d = (deep + gap) * (0.6 + flat);
            var grid = new int[along + 1][];
            for (int i = 0; i <= along; i++)
            {
                double u = (double)i / along;
                double x = xNose + (xTail - xNose) * u;
                // Widest just behind the nose, narrowing to the tail tip.
                double k = i == 0 ? 0.15 : Math.Sin(Math.PI * Math.Min(1, 0.25 + 0.75 * (1 - u) + 0.2 * u));
                k = Math.Max(0.02, (1 - u) * (0.55 + 0.45 * Math.Sin(Math.PI * Math.Min(1, u * 3 + 0.15))));
                if (hug)
                {
                    double end = Math.Max(-0.45, xTail + 0.15);
                    k = i == 0 ? 0.35 : x > end ? 1 : Math.Max(0.02, (x - xTail) / (end - xTail));
                }
                grid[i] = new int[round + 1];
                for (int j = 0; j <= round; j++)
                {
                    double a = Math.PI * j / round; // 0..pi, lower half
                    double y = w * k * Math.Cos(a);
                    double z = bellyZ - d * k * Math.Sin(a) * 0.9 + (i == 0 ? 0 : 0);
                    grid[i][j] = b.Point(x * scale, y * scale, z * scale);
                }
            }
            for (int i = 0; i < along; i++)
                for (int j = 0; j < round; j++)
                {
                    b.Tri(grid[i][j], grid[i + 1][j], grid[i + 1][j + 1], part, 0, 0, -1);
                    b.Tri(grid[i][j], grid[i + 1][j + 1], grid[i][j + 1], part, 0, 0, -1);
                }
        }

        static void LeadingEdge(ModelMeshBuilder b, int side, double g)
        {
            // Wing leading edge from the root (x 0.14, y 0.13) to the tip (x -0.44, y 0.44), a little below.
            Strip(b, (0.16, side * 0.13, -0.06), (-0.44, side * 0.45, -0.05), 0.025 + 0.025 * g, DropPodCapsule.ReentryCore);
        }

        // A thin glowing strip from a to b, as a narrow quad pair.
        static void Strip(ModelMeshBuilder b, (double X, double Y, double Z) a, (double X, double Y, double Z) c, double half, byte part)
        {
            int a0 = b.Point(a.X, a.Y, a.Z - half), a1 = b.Point(a.X, a.Y, a.Z + half * 0.3);
            int c0 = b.Point(c.X, c.Y, c.Z - half), c1 = b.Point(c.X, c.Y, c.Z + half * 0.3);
            b.Tri(a0, c0, c1, part, 0, 0, -1);
            b.Tri(a0, c1, a1, part, 0, 0, -1);
        }
    }
}
