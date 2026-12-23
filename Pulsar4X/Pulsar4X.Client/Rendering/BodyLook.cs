using System;
using System.Collections.Generic;
using Pulsar4X.Api;
using SDL3;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// A body's colour on the map when no surface texture is drawn (small discs and dots): a small rule over the body's type,
    /// albedo, temperature, air and sea. No noise. Pure, so it can be tested.
    /// </summary>
    public static class BodyColour
    {
        // Base colours, picked by eye (not measured).
        static readonly (double r, double g, double b) Rock = (150, 136, 122);
        static readonly (double r, double g, double b) Rust = (178, 104, 64);
        static readonly (double r, double g, double b) Sea = (52, 108, 196);
        static readonly (double r, double g, double b) Ice = (226, 232, 240);
        static readonly (double r, double g, double b) Cloud = (222, 206, 160);
        static readonly (double r, double g, double b) GasGiant = (204, 172, 128);
        static readonly (double r, double g, double b) IceGiant = (150, 200, 222);
        static readonly (double r, double g, double b) Comet = (196, 210, 224);
        static readonly (double r, double g, double b) AsteroidRock = (140, 122, 104);

        /// <summary>The body's colour, unlit. <paramref name="bodyType"/> is <see cref="BodyView.BodyType"/> (null when unknown).</summary>
        public static (byte r, byte g, byte b) For(BodyKind kind, string? bodyType, double albedo, double surfaceTempC,
            double hydroExtentPercent, double pressureAtm)
        {
            string type = bodyType ?? "";
            (double r, double g, double b) c;
            if (type.Contains("Gas", StringComparison.OrdinalIgnoreCase))
                c = GasGiant;
            else if (type.Contains("Ice Giant", StringComparison.OrdinalIgnoreCase))
                c = IceGiant;
            else if (kind == BodyKind.Comet || type.Contains("Comet", StringComparison.OrdinalIgnoreCase))
                c = Comet;
            else if (kind == BodyKind.Asteroid)
                c = AsteroidRock;
            else
                c = Solid(surfaceTempC, hydroExtentPercent, pressureAtm);

            // Brightness from albedo: the Moon (about 0.12) draws darker than Europa (about 0.67). Unknown albedo (0) counts as 0.3.
            double a = albedo > 0 ? albedo : 0.3;
            double k = Math.Clamp(0.85 + 1.2 * (a - 0.3), 0.6, 1.3);
            return (ToByte(c.r * k), ToByte(c.g * k), ToByte(c.b * k));
        }

        /// <summary>The colour for a body's snapshot views; any view may be missing.</summary>
        public static (byte r, byte g, byte b) For(BodyKind kind, BodyView? body, AtmosphereView? air)
            => For(kind, body?.BodyType, body?.Albedo ?? 0, air?.SurfaceTemperatureC ?? body?.SurfaceTemperatureC ?? 0,
                air is { Hydrosphere: true } ? air.HydrosphereExtentPercent : 0, air?.PressureAtm ?? 0);

        // A rocky or icy surface: thick hot air shows its clouds (Venus); a sea blues it, frozen when cold; a thin dry air
        // over cold rock reddens it (Mars); bare rock stays grey (Mercury, the Moon); very cold bare bodies are icy.
        static (double r, double g, double b) Solid(double tempC, double hydro, double pressure)
        {
            if (pressure > 10)
                return Cloud;
            var c = Rock;
            if (tempC < -150)
                c = Mix(Rock, Ice, 0.55);
            else if (pressure > 0.001 && pressure < 0.1 && hydro <= 0)
                c = Rust;
            if (hydro > 0)
                c = Mix(c, tempC < -10 ? Ice : Sea, Math.Clamp(hydro / 100, 0, 1));
            return c;
        }

        static (double r, double g, double b) Mix((double r, double g, double b) a, (double r, double g, double b) b, double t)
            => (a.r + (b.r - a.r) * t, a.g + (b.g - a.g) * t, a.b + (b.b - a.b) * t);

        static byte ToByte(double v) => (byte)Math.Clamp(Math.Round(v), 0, 255);
    }

    /// <summary>
    /// A small body drawn as a disc lit from its star: a fan whose rim starts on the terminator, so each slice is wholly on the
    /// day or the night side. Seen from straight above with the light in the map's plane, Lambert brightness on the disc is
    /// linear across the day half (zero at the terminator through the centre, full at the sunward limb), so the fan's
    /// per-vertex shading is exact there; the night half is ambient.
    /// </summary>
    public static class LitDisc
    {
        /// <summary>Night-side brightness, so a body's dark half still shows against space.</summary>
        public const float Ambient = 0.2f;
        public const int Segments = 48;

        /// <summary>The fan's triangles: vertex 0 the centre, 1 to <see cref="Segments"/> the rim.</summary>
        public static readonly int[] Indices = BuildIndices();

        static int[] BuildIndices()
        {
            var indices = new int[Segments * 3];
            for (int i = 0; i < Segments; i++)
            {
                indices[3 * i] = 0;
                indices[3 * i + 1] = 1 + i;
                indices[3 * i + 2] = 1 + (i + 1) % Segments;
            }
            return indices;
        }

        /// <summary>Brightness of a point whose surface normal has screen components (nx, ny), lit along the unit screen
        /// direction (lx, ly); with no light (0, 0) everything is fully lit.</summary>
        public static float Brightness(double nx, double ny, double lx, double ly)
        {
            if (lx == 0 && ly == 0)
                return 1;
            return Ambient + (1 - Ambient) * (float)Math.Max(0, nx * lx + ny * ly);
        }

        /// <summary>
        /// Fills <paramref name="verts"/> (length <see cref="Segments"/> + 1) for a disc at (cx, cy) of radius px, lit along the
        /// unit screen direction (lx, ly) (toward the star), in <paramref name="colour"/>.
        /// </summary>
        public static void Fill(SDL.Vertex[] verts, double cx, double cy, double radius, double lx, double ly,
            (byte r, byte g, byte b) colour, float alpha = 1)
        {
            float r = colour.r / 255f, g = colour.g / 255f, b = colour.b / 255f;
            float centre = lx == 0 && ly == 0 ? 1 : Ambient;
            verts[0] = new SDL.Vertex
            {
                Position = new SDL.FPoint { X = (float)cx, Y = (float)cy },
                Color = new SDL.FColor { R = r * centre, G = g * centre, B = b * centre, A = alpha },
            };
            // The rim starts a quarter turn from the light, so the terminator runs through vertices 1 and 1 + Segments / 2.
            double start = Math.Atan2(ly, lx) + Math.PI / 2;
            for (int i = 0; i < Segments; i++)
            {
                double angle = start + 2 * Math.PI * i / Segments;
                double nx = Math.Cos(angle), ny = Math.Sin(angle);
                float k = Brightness(nx, ny, lx, ly);
                verts[1 + i] = new SDL.Vertex
                {
                    Position = new SDL.FPoint { X = (float)(cx + nx * radius), Y = (float)(cy + ny * radius) },
                    Color = new SDL.FColor { R = r * k, G = g * k, B = b * k, A = alpha },
                };
            }
        }
    }

    /// <summary>
    /// Where the map's light comes from: the system's stars, by entity. A body or ship is lit by the nearest star.
    /// </summary>
    public sealed class MapLight
    {
        readonly Dictionary<int, IPosition> _stars = new();
        readonly Dictionary<int, IPosition> _darkStars = new();

        /// <param name="shines">False for a black hole: it lights things only in a system with no other star, so that they still
        /// have a day side to read their shape by.</param>
        public void AddStar(int entityId, IPosition position, bool shines = true) => (shines ? _stars : _darkStars)[entityId] = position;

        public void Remove(int entityId)
        {
            _stars.Remove(entityId);
            _darkStars.Remove(entityId);
        }

        /// <summary>The unit direction in the map plane (world X, Y) from <paramref name="worldM"/> to the nearest star; (0, 0)
        /// when there is no star, or the point is the star.</summary>
        public (double x, double y) DirectionFrom(Orbital.Vector3 worldM)
        {
            if (NearestStar(worldM) is not { } p)
                return (0, 0);
            double bx = p.X - worldM.X, by = p.Y - worldM.Y;
            double len = Math.Sqrt(bx * bx + by * by);
            return len > 0 ? (bx / len, by / len) : (0, 0);
        }

        /// <summary>The position of the star nearest <paramref name="worldM"/> in the map plane; null when there is no star.</summary>
        public Orbital.Vector3? NearestStar(Orbital.Vector3 worldM)
        {
            double best = double.MaxValue;
            Orbital.Vector3? nearest = null;
            foreach (var star in _stars.Count > 0 ? _stars.Values : _darkStars.Values)
            {
                var p = star.AbsolutePosition;
                double dx = p.X - worldM.X, dy = p.Y - worldM.Y;
                double d2 = dx * dx + dy * dy;
                if (d2 < best)
                {
                    best = d2;
                    nearest = p;
                }
            }
            return nearest;
        }
    }
}
