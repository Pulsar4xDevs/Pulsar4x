using System;
using System.Collections.Generic;
using System.Numerics;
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
    /// A colony Spaceport's shuttle (<see cref="CargoShuttle.AddVisitors"/>): a heavier surface-to-orbit ferry, so shuttles
    /// coming up from a planet read differently from a ship's own boxy orbital shuttles (<see cref="CargoShuttle.Model"/>). Visual only.
    /// <para>
    /// Two looks, by the colony's <see cref="SpaceportStyle"/>. <see cref="SpaceportStyle.Runway"/>: a winged ferry
    /// (<see cref="Model"/>, <see cref="Booster"/>), off-white upper surfaces, a flat charcoal heat-shield belly (under the body and the
    /// wings) and blue markings (wing tips, fin top, a band behind the cockpit). <see cref="SpaceportStyle.CatchTower"/>: a steel
    /// cylinder with four flaps and a tiled windward half (<see cref="TowerModel"/>) on a booster with grid fins
    /// (<see cref="TowerBooster"/>).
    /// </para>
    /// <para>
    /// The models carry their own texture coordinates (<see cref="Mesh3D.Uvs"/>, tiles by <see cref="TileOf"/>): they are built anew
    /// into the ship's shuttle mesh each frame, and so have no <see cref="ShipSkin"/>. None has a glow at its engines: those are lit
    /// only while they burn (<see cref="PlanetaryTrafficLayer"/>'s plume).
    /// </para>
    /// </summary>
    public static class SpaceportShuttle
    {
        /// <summary>Part of the ferry's off-white upper hull.</summary>
        public const byte Hull = 248;
        /// <summary>Part of the ferry's charcoal heat shield.</summary>
        public const byte HeatShield = 236;
        /// <summary>Part of the ferry's blue markings.</summary>
        public const byte Stripe = 235;
        /// <summary>Part of its engine bells, and of a tower booster's grid fins.</summary>
        public const byte Nozzle = 233;
        /// <summary>Part of a tower ferry's or booster's bare steel.</summary>
        public const byte Steel = 223;

        /// <summary>True for a lit part only the ferry has (its windscreen is the orbital shuttle's).</summary>
        public static bool IsPart(byte part) => part is Hull or HeatShield or Stripe or Nozzle or Steel;

        /// <summary>A ferry part's colour before lighting, 0..1.</summary>
        public static (float R, float G, float B) Colour(byte part) => part switch
        {
            HeatShield => (0.20f, 0.21f, 0.23f),
            Stripe => (0.16f, 0.38f, 0.82f),
            Nozzle => (0.36f, 0.35f, 0.36f),
            Steel => (0.74f, 0.76f, 0.79f),
            _ => (0.94f, 0.94f, 0.91f),
        };

        /// <summary>The tile a ferry's part is drawn with.</summary>
        public static ShipTile TileOf(byte part) => part switch
        {
            HeatShield => ShipTile.Thermal,
            Nozzle => ShipTile.Machined,
            CargoShuttle.Window => ShipTile.Craft,
            _ => ShipTile.Skin,
        };

        /// <summary>
        /// A Spaceport shuttle's length, m. Spaceport ferries 1223: 14 m (was 8 m, 1.75x), a heavy surface-to-orbit cargo and tanker
        /// ferry that reads as substantial beside a ship, still well short of a Starship's hull. Ship-bay shuttles keep their own
        /// sizes (<see cref="CargoShuttle.LengthOf"/>).
        /// </summary>
        public const double LengthM = 14;

        /// <summary>How far the ferry's belly lies below its middle, in its lengths (the body's bottom in <see cref="Model"/>):
        /// where its refuelling hose leaves it (<see cref="RefuelHose.PortOf"/>).</summary>
        public const double BellyShare = 0.08;

        /// <summary>The booster's length, in ferry lengths.</summary>
        public const double BoosterLengths = 1.5;

        // The tower ferry's and its booster's radius: near its belly's depth, so its hose leaves it at the skin.
        const double TowerRadius = 0.085;
        // A winged ferry's booster's.
        const double WingedRadius = 0.15;

        /// <summary>
        /// One winged ferry, 1 m long, nose along +X, up +Z, middle at the origin: a broad flat-bellied body tapering to a
        /// blunt nose with a windscreen on top, low swept delta wings, a swept tail fin, two engine bells at the tail.
        /// </summary>
        public static readonly Mesh3D Model = Skinned(BuildModel(), 0);

        /// <summary>
        /// The first stage a winged ferry is launched on from a heavy planet (<see cref="SpaceportFerryFlight.HasBooster"/>), scaled as the ferry's
        /// <see cref="Model"/> is (<see cref="BoosterLengths"/> long), nose along +X, middle at the origin: an off-white tank with a charcoal
        /// open top and skirt, a blue band, four fins and three engine bells.
        /// </summary>
        public static readonly Mesh3D Booster = Skinned(BuildBooster(), WingedRadius);

        /// <summary>A tower ferry, placed as <see cref="Model"/> is: a steel cylinder with a pointed nose, black tiles over its lower
        /// half, two flaps by the nose and two at the tail, and a ring of engine bells.</summary>
        public static readonly Mesh3D TowerModel = Skinned(BuildTowerModel(), TowerRadius);

        /// <summary>Its booster, as <see cref="Booster"/>: a steel cylinder as wide as the ferry, a dark ring at its top, four grid fins
        /// under that (what the tower's arms hold it by) and a cluster of engine bells.</summary>
        public static readonly Mesh3D TowerBooster = Skinned(BuildTowerBooster(), TowerRadius);

        /// <summary>The model drawn for <paramref name="variant"/>.</summary>
        public static Mesh3D ModelFor(ShuttleVariant variant) => variant == ShuttleVariant.Spaceport ? Model : CargoShuttle.Model;

        /// <summary>The ferry of a Spaceport that looks like <paramref name="style"/>.</summary>
        public static Mesh3D ModelFor(SpaceportStyle style) => style == SpaceportStyle.CatchTower ? TowerModel : Model;

        /// <summary>And its booster.</summary>
        public static Mesh3D BoosterFor(SpaceportStyle style) => style == SpaceportStyle.CatchTower ? TowerBooster : Booster;

        // An engine bell, its throat at (x, y, z), opening astern.
        static void AddBell(ModelMeshBuilder b, double x, double y, double z, double length, double throat, double lip)
            => b.RevolveAlong(x, y, z, -1, 0, 0, new[] { 0, length }, new[] { throat, lip }, Nozzle);

        // A thin swept slab standing out from the body at an angle round it: from inner to outer (how far out, at its two ends along X).
        static void AddFin(ModelMeshBuilder b, double angle, double aft, double fore, double inner, double outerAft, double outerFore, double half,
            Func<int, int, byte> part, byte end)
        {
            double c = Math.Cos(angle), s = Math.Sin(angle);
            var ys = new double[2][];
            var zs = new double[2][];
            for (int j = 0; j < 2; j++)
            {
                double outer = j == 0 ? outerAft : outerFore;
                ys[j] = new[] { inner * c - half * s, outer * c - half * s, outer * c + half * s, inner * c + half * s };
                zs[j] = new[] { inner * s + half * c, outer * s + half * c, outer * s - half * c, inner * s - half * c };
            }
            b.Loft(new[] { aft, fore }, ys, zs, part, end);
        }

        static Mesh3D BuildBooster()
        {
            var b = new ModelMeshBuilder();
            const double half = BoosterLengths / 2, radius = WingedRadius;
            void Ring(double from, double to, double r0, double r1, byte part)
                => b.RevolveAlong(from, 0, 0, 1, 0, 0, new[] { 0, to - from }, new[] { r0, r1 }, part);
            Ring(-half + 0.08, -half + 0.22, radius * 1.1, radius, HeatShield);
            Ring(-half + 0.22, 0.42, radius, radius, Hull);
            Ring(0.42, 0.5, radius, radius, Stripe);
            Ring(0.5, 0.62, radius, radius, Hull);
            Ring(0.62, half - 0.04, radius, 0.11, HeatShield);
            b.Cap(-half + 0.08, radius * 1.1, HeatShield);
            for (int k = 0; k < 3; k++)
            {
                double a = 2 * Math.PI * k / 3;
                AddBell(b, -half + 0.08, 0.07 * Math.Cos(a), 0.07 * Math.Sin(a), 0.08, 0.03, 0.055);
            }
            // Fins: out from the skirt, a thin slab each, swept.
            for (int k = 0; k < 4; k++)
                AddFin(b, Math.PI / 4 + Math.PI / 2 * k, -half + 0.04, -half + 0.4, radius * 0.9, 0.32, 0.17, 0.012, (_, _) => Stripe, Stripe);
            return b.ToMesh();
        }

        static Mesh3D BuildTowerModel()
        {
            var b = new ModelMeshBuilder();
            // Round the body from the port side over the back: the lower half is the tiled one.
            const int sides = 16;
            var body = new (double X, double R)[]
            {
                (-0.50, 1), (-0.42, 1), (0.16, 1), (0.28, 0.93), (0.38, 0.74), (0.46, 0.42), (0.50, 0.08),
            };
            var xs = new double[body.Length];
            var ys = new double[body.Length][];
            var zs = new double[body.Length][];
            for (int k = 0; k < body.Length; k++)
            {
                xs[k] = body[k].X;
                ys[k] = new double[sides];
                zs[k] = new double[sides];
                for (int j = 0; j < sides; j++)
                {
                    double a = 2 * Math.PI * j / sides;
                    ys[k][j] = TowerRadius * body[k].R * Math.Cos(a);
                    zs[k][j] = TowerRadius * body[k].R * Math.Sin(a);
                }
            }
            b.Loft(xs, ys, zs, (k, j) => j >= sides / 2 ? HeatShield : k == 3 && j is >= 2 and <= 5 ? CargoShuttle.Window
                : k == 0 ? Nozzle : Steel, Nozzle);

            foreach (int side in new[] { 1, -1 })
            {
                // Its flaps, out to the sides and a little below the middle: a small one by the nose, a big one at the tail; tiles underneath.
                double angle = side > 0 ? -0.12 : Math.PI + 0.12;
                byte Flap(int k, int j) => (side > 0 ? j == 2 : j == 0) ? HeatShield : Steel;
                AddFin(b, angle, 0.18, 0.36, TowerRadius * 0.7, 0.17, 0.09, 0.009, Flap, HeatShield);
                AddFin(b, angle, -0.49, -0.22, TowerRadius * 0.8, 0.21, 0.12, 0.011, Flap, HeatShield);
            }
            for (int k = 0; k < 3; k++)
            {
                double a = 2 * Math.PI * k / 3;
                AddBell(b, -0.48, 0.042 * Math.Cos(a), 0.042 * Math.Sin(a), 0.055, 0.015, 0.033);
            }
            return b.ToMesh();
        }

        static Mesh3D BuildTowerBooster()
        {
            var b = new ModelMeshBuilder();
            const double half = BoosterLengths / 2;
            void Ring(double from, double to, double r0, double r1, byte part)
                => b.RevolveAlong(from, 0, 0, 1, 0, 0, new[] { 0, to - from }, new[] { r0, r1 }, part);
            Ring(-half + 0.05, -half + 0.2, TowerRadius * 1.08, TowerRadius * 1.08, Nozzle);
            Ring(-half + 0.2, 0.62, TowerRadius, TowerRadius, Steel);
            Ring(0.62, half, TowerRadius, TowerRadius, Nozzle);
            b.Cap(-half + 0.05, TowerRadius * 1.08, HeatShield);
            // Closed at the top too, seen once the ferry has gone.
            b.RevolveAlong(half, 0, 0, 1, 0, 0, new[] { 0, 0.001 }, new[] { TowerRadius, 0 }, HeatShield);
            for (int k = 0; k < 6; k++)
            {
                double a = 2 * Math.PI * k / 6;
                AddBell(b, -half + 0.05, 0.056 * Math.Cos(a), 0.056 * Math.Sin(a), 0.05, 0.012, 0.024);
            }
            // The grid fins: short square slabs standing out under the ring.
            for (int k = 0; k < 4; k++)
                AddFin(b, Math.PI / 4 + Math.PI / 2 * k, 0.5, 0.58, TowerRadius * 0.9, 0.17, 0.17, 0.014, (_, _) => Nozzle, Nozzle);
            return b.ToMesh();
        }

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

                AddBell(b, -0.50, side * 0.065, 0.01, 0.05, 0.035, 0.05);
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

        /// <summary>
        /// <paramref name="plain"/> with its texture: each triangle by the face it shows, metres of texture to a metre of a ferry
        /// <see cref="LengthM"/> long, or for a body <paramref name="round"/> in radius (0: none) wrapped about its X axis; cut where its part's tile
        /// (<see cref="TileOf"/>) repeats.
        /// </summary>
        static Mesh3D Skinned(Mesh3D plain, double round)
        {
            const float scale = (float)LengthM;
            var b = new ModelMeshBuilder();
            var pieces = new List<SkinPiece>();
            for (int t = 0; t < plain.TriangleCount; t++)
            {
                var n = new Vector3(plain.Normals[3 * t], plain.Normals[3 * t + 1], plain.Normals[3 * t + 2]);
                byte part = plain.Parts[t];
                Vector3 At(int k)
                {
                    int v = 3 * plain.Triangles[3 * t + k];
                    return new Vector3(plain.Points[v], plain.Points[v + 1], plain.Points[v + 2]);
                }
                var corners = new SkinCorner[3];
                // A face that looks straight out from the axis is the body's own; a fin's or an end's is laid flat.
                var middle = (At(0) + At(1) + At(2)) / 3;
                var outward = new Vector3(0, middle.Y, middle.Z);
                bool wraps = round > 0 && outward.Length() > 1e-4f && Vector3.Dot(Vector3.Normalize(outward), n) > 0.75f;
                float turn = 2 * MathF.PI * (float)round * scale;
                for (int k = 0; k < 3; k++)
                {
                    var p = At(k);
                    var q = scale * (p + new Vector3(1, 1, 1));
                    float x = MathF.Abs(n.X), y = MathF.Abs(n.Y), z = MathF.Abs(n.Z);
                    corners[k].At = p;
                    corners[k].Uv = wraps ? new Vector2(q.X, MathF.Atan2(p.Z, p.Y) / (2 * MathF.PI) * turn + turn)
                        : x > y && x > z ? new Vector2(q.Y, q.Z) : y > z ? new Vector2(q.X, q.Z) : new Vector2(q.X, q.Y);
                    // Round the axis the short way.
                    if (wraps && k > 0)
                        corners[k].Uv.Y -= turn * MathF.Round((corners[k].Uv.Y - corners[0].Uv.Y) / turn);
                }
                pieces.Clear();
                ShipSkin.CutToTile(corners[0], corners[1], corners[2], TileOf(part), pieces);
                foreach (var piece in pieces)
                    b.TexturedTri(piece, n, part);
            }
            return b.ToMesh();
        }
    }
}
