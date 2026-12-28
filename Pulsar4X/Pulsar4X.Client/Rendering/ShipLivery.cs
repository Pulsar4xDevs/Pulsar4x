using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// A patch of paint on a hull: a convex outline counter-clockwise in the hull's flat frame (<see cref="ShipHullFrame"/>, X and S),
    /// its colour, and its narrowest width, metres.
    /// </summary>
    public readonly struct PaintRegion
    {
        public readonly Vector2[] Corners;
        public readonly Vector2 Min, Max;
        public readonly Vector4 Colour;
        public readonly float FeatureM;
        public readonly float Specular;

        public PaintRegion(Vector2[] corners, Vector4 colour, float featureM, float specular = 0f)
        {
            float twiceArea = 0;
            Min = new Vector2(float.MaxValue);
            Max = new Vector2(float.MinValue);
            for (int i = 0; i < corners.Length; i++)
            {
                Vector2 p = corners[i], q = corners[(i + 1) % corners.Length];
                twiceArea += p.X * q.Y - p.Y * q.X;
                Min = Vector2.Min(Min, p);
                Max = Vector2.Max(Max, p);
            }
            Corners = twiceArea < 0 ? corners.Reverse().ToArray() : corners;
            Colour = colour;
            FeatureM = featureM;
            Specular = Math.Clamp(specular, 0f, 1f);
        }
    }

    /// <summary>
    /// A ship's livery: an accent and a second colour, a pattern, an emblem and a short code. Unless a player has chosen otherwise
    /// (<see cref="Of(int, ShipLiverySpec?)"/>) all of it comes from the faction's id alone, so every ship of a faction wears the
    /// same one in every session, and no two of any 1,728 factions with ids in a row match. The paint is cut from the hull's own plates (<see cref="ShipSkin.Livery"/>): seams and wear show through it and its
    /// edges stay sharp however close the view.
    /// </summary>
    public sealed record ShipLivery(int Accent, int Second, LiveryPattern Pattern, int Emblem, string Code)
    {
        /// <summary>The accent colours, told apart easily in both sunlight and shadow.</summary>
        public static readonly (byte r, byte g, byte b)[] Accents =
        {
            (214, 44, 38), (30, 112, 214), (245, 176, 20), (20, 158, 104), (242, 104, 18), (112, 66, 196),
            (22, 178, 200), (206, 40, 122), (138, 186, 34), (32, 56, 140), (156, 30, 46), (226, 214, 60),
        };

        /// <summary>The second colours: white, charcoal, sand.</summary>
        public static readonly (byte r, byte g, byte b)[] Seconds = { (236, 238, 240), (34, 36, 42), (212, 190, 146) };

        public const int Emblems = ShipLiverySpec.Emblems;

        public static readonly string[] EmblemNames =
            { "Compass star", "Delta", "Hexagon", "Three bars", "Split diamond", "Broken cross", "Double chevron", "Tri-star" };

        /// <summary>The hull's own colour when a player chose one; null: the armour's.</summary>
        public (byte r, byte g, byte b)? Primary { get; init; }

        /// <summary>A player's own colours, in place of the <see cref="Accents"/> and <see cref="Seconds"/> entry.</summary>
        public (byte r, byte g, byte b)? OwnAccent { get; init; }
        public (byte r, byte g, byte b)? OwnSecond { get; init; }

        /// <summary>Per-colour specular / reflectivity (0 = matte, 1 = glossy metallic sheen).</summary>
        public float PrimarySpecular { get; init; }
        public float AccentSpecular { get; init; }
        public float SecondarySpecular { get; init; }

        public (byte r, byte g, byte b) AccentColour => OwnAccent ?? Accents[Accent];
        public (byte r, byte g, byte b) SecondColour => OwnSecond ?? Seconds[Second];

        /// <summary>What the emblem and code stand on, of <see cref="Seconds"/>: white under a dark accent, charcoal under a light one, so they read.</summary>
        int Ground
        {
            get
            {
                var (r, g, b) = AccentColour;
                return 0.3 * r + 0.59 * g + 0.11 * b > 118 ? 1 : 0;
            }
        }

        static int Kinds => Accents.Length * 6 * Emblems * Seconds.Length;

        /// <summary>The livery of the faction with this id.</summary>
        public static ShipLivery Of(int factionId)
        {
            // Every id below Kinds lands on its own combination (1049 shares no factor with it), neighbours on unlike ones.
            int n = (int)(((long)factionId * 1049 % Kinds + Kinds) % Kinds);
            var random = new ShipRandom((uint)factionId ^ 0x9E37u);
            const string letters = "ACEFHJLPTUX";
            string code = $"{letters[random.Next(letters.Length)]}{1 + random.Next(9)}{random.Next(10)}";
            int left = n;
            int Take(int count)
            {
                int digit = left % count;
                left /= count;
                return digit;
            }
            return new ShipLivery(Take(Accents.Length), Second: Take(Seconds.Length), Pattern: (LiveryPattern)Take(6), Emblem: Take(Emblems), Code: code);
        }

        /// <summary>The faction's livery with what a player chose (<see cref="ShipLiverySpec.Resolve"/>) in place of its own parts.
        /// A part that cannot be painted (a hand-edited save) is left as it was.</summary>
        public static ShipLivery Of(int factionId, ShipLiverySpec? chosen)
        {
            var own = Of(factionId);
            if (chosen == null)
                return own;
            string? prefix = chosen.CodePrefix;
            return own with
            {
                Primary = ShipLiverySpec.ColourOf(chosen.Primary),
                OwnAccent = ShipLiverySpec.ColourOf(chosen.Accent),
                OwnSecond = ShipLiverySpec.ColourOf(chosen.Secondary),
                PrimarySpecular = ShipLiverySpec.SpecularOf(chosen.PrimarySpecular),
                AccentSpecular = ShipLiverySpec.SpecularOf(chosen.AccentSpecular),
                SecondarySpecular = ShipLiverySpec.SpecularOf(chosen.SecondarySpecular),
                Pattern = chosen.Pattern is { } p && Enum.IsDefined(p) ? p : own.Pattern,
                Emblem = chosen.Emblem is >= 0 and < Emblems ? chosen.Emblem.Value : own.Emblem,
                // The faction's two figures stay behind the prefix.
                Code = prefix is { Length: > 0 and <= ShipLiverySpec.MaxPrefix } && prefix.All(ShipLiverySpec.IsCodeCharacter) ? prefix + own.Code[1..] : own.Code,
            };
        }

        static Vector4 Paint((byte r, byte g, byte b) c) => new(c.r / 255f, c.g / 255f, c.b / 255f, 1);

        /// <summary>
        /// The paint on a hull, bottom coat first: the pattern, then the emblem and code on its back, sized by the hull. On a ship with
        /// no armour each tank and cargo bay is painted as a hull of its own, most of them without the emblem and code (<paramref name="marks"/>).
        /// </summary>
        public List<PaintRegion> Regions(ShipHullFrame hull, bool marks = true)
        {
            var regions = new List<PaintRegion>();
            Vector4 accent = Paint(AccentColour), second = Paint(SecondColour), ground = Paint(Seconds[Ground]);
            float w = hull.Girth, half = w / 2;
            float X(float share) => hull.MinX + share * hull.Length;
            // Off both ends, so paint that runs to the tip leaves no edge.
            float nose = X(1) + 1;

            float accentSpec = AccentSpecular, secondSpec = SecondarySpecular;
            switch (Pattern)
            {
                case LiveryPattern.Collars:
                    Box(X(0.70f), X(0.78f), -half, half, accent, specular: accentSpec);
                    Box(X(0.788f), X(0.797f), -half, half, second, specular: secondSpec);
                    Box(X(0.655f), X(0.68f), -half, half, accent, specular: accentSpec);
                    Box(X(0.06f), X(0.085f), -half, half, accent, specular: accentSpec);
                    break;
                case LiveryPattern.Spine:
                    Box(X(0.03f), nose, -0.05f * w, 0.05f * w, accent, specular: accentSpec);
                    foreach (int side in new[] { -1, 1 })
                        Box(X(0.03f), nose, side * 0.066f * w, side * 0.078f * w, second, specular: secondSpec);
                    Box(X(0.03f), X(0.055f), -half, half, accent, specular: accentSpec);
                    break;
                case LiveryPattern.Chevrons:
                    float thick = Math.Min(0.07f * hull.Length, 0.1f * w);
                    for (int i = 0; i < 3; i++)
                        foreach (int side in new[] { -1, 1 })
                        {
                            float tip = X(0.86f) - 1.7f * i * thick, back = 0.2f * w;
                            Add(i == 1 ? second : accent, thick, i == 1 ? secondSpec : accentSpec, (tip, 0), (tip - thick, 0), (tip - thick - back, side * 0.24f * w), (tip - back, side * 0.24f * w));
                        }
                    break;
                case LiveryPattern.Nose:
                    Box(X(0.84f), nose, -half, half, accent, specular: accentSpec);
                    Box(X(0.82f), X(0.831f), -half, half, second, specular: secondSpec);
                    Box(X(0.03f), X(0.09f), -half, half, accent, specular: accentSpec);
                    break;
                case LiveryPattern.Slashes:
                    for (int i = 0; i < 3; i++)
                    {
                        float from = X(0.80f - 0.075f * i), wide = (0.055f - 0.015f * i) * hull.Length, lean = 0.12f * w;
                        Add(i == 1 ? second : accent, wide, i == 1 ? secondSpec : accentSpec, (from - lean, -0.26f * w), (from - lean + wide, -0.26f * w), (from + lean + wide, 0.26f * w), (from + lean, 0.26f * w));
                    }
                    break;
                case LiveryPattern.Flanks:
                    foreach (int side in new[] { -1, 1 })
                    {
                        Box(X(0.05f), nose, side * 0.15f * w, side * 0.25f * w, accent, specular: accentSpec);
                        Box(X(0.05f), nose, side * 0.128f * w, side * 0.14f * w, second, specular: secondSpec);
                    }
                    break;
            }

            if (!marks)
                return regions;

            // The emblem, on the hull's roomiest stretch with the code behind it: a rimmed disc with the sign on
            // it in the accent.
            var (from0, to0) = hull.Billboard();
            float middle = (from0 + to0) / 2, radius = Math.Min(0.078f * w * hull.Taper(middle), 0.9f * (to0 - from0) / 5);
            float at = middle + 1.5f * radius;
            // Round the hull the marks stretch as it narrows, or they would be squeezed with it.
            float stretch = 1 / hull.Taper(at);
            Disc(1, accent, accentSpec);
            Disc(0.9f, ground, 0f);
            foreach (var shape in EmblemShapes(Emblem))
                Add(accent, 0.25f * radius, accentSpec, shape.Select(p => (at + 0.78f * radius * p.X, 0.78f * radius * stretch * p.Y)).ToArray());

            // The code, read with the nose to the right.
            // A longer code is written smaller, in the room of three characters.
            int across = 4 * Code.Length - 1;
            float cell = 0.2f * radius * 11 / Math.Max(11, across), x = at - 1.5f * radius - across * cell;
            float up = 1 / hull.Taper(x);
            // On a painted stripe the code would be lost: a plate under it.
            Add(ground, 7 * cell, 0f, (x - cell, -3.5f * cell * up), (x + (across + 1) * cell, -3.5f * cell * up), (x + (across + 1) * cell, 3.5f * cell * up), (x - cell, 3.5f * cell * up));
            foreach (char c in Code)
            {
                foreach (var (cx, cy, cw, ch) in Strokes(c))
                    Box(x + cx * cell, x + (cx + cw) * cell, (cy - 2.5f) * cell * up, (cy + ch - 2.5f) * cell * up, accent, cell, accentSpec);
                x += 4 * cell;
            }
            return regions;

            void Add(Vector4 colour, float feature, float specular, params (float X, float S)[] corners)
                => regions.Add(new PaintRegion(corners.Select(c => new Vector2(c.X, c.S)).ToArray(), colour, feature, specular));
            void Box(float x0, float x1, float s0, float s1, Vector4 colour, float? feature = null, float specular = 0f)
                => Add(colour, feature ?? Math.Min(x1 - x0, Math.Abs(s1 - s0)), specular, (x0, s0), (x1, s0), (x1, s1), (x0, s1));
            void Disc(float size, Vector4 colour, float specular = 0f)
                => Add(colour, 2 * size * radius, specular, Enumerable.Range(0, 28).Select(i => 2 * MathF.PI * i / 28)
                    .Select(turn => (at + size * radius * MathF.Cos(turn), size * radius * stretch * MathF.Sin(turn))).ToArray());
        }

        /// <summary>The emblems as convex pieces inside a circle of radius 1, nose to +X.</summary>
        public static Vector2[][] EmblemShapes(int emblem)
        {
            static Vector2 Out(float r, float degrees) => new(r * MathF.Cos(degrees * MathF.PI / 180), r * MathF.Sin(degrees * MathF.PI / 180));
            static Vector2[] Shape(params float[] xy) => Enumerable.Range(0, xy.Length / 2).Select(i => new Vector2(xy[2 * i], xy[2 * i + 1])).ToArray();
            static Vector2[][] Star(int points, float inner, float first) => Enumerable.Range(0, points).Select(i =>
            {
                float turn = first + 360f * i / points, half = 180f / points;
                return new[] { Vector2.Zero, Out(inner, turn - half), Out(1, turn), Out(inner, turn + half) };
            }).ToArray();
            static Vector2[][] Ring(int sides, float inner) => Enumerable.Range(0, sides).Select(i =>
            {
                float a = 360f * i / sides, b = 360f * (i + 1) / sides;
                return new[] { Out(inner, a), Out(1, a), Out(1, b), Out(inner, b) };
            }).ToArray();
            return emblem switch
            {
                0 => Star(4, 0.3f, 0),                                                               // compass star
                1 => new[] { Shape(1, 0, -0.75f, 0.75f, -0.35f, 0), Shape(1, 0, -0.35f, 0, -0.75f, -0.75f) },   // delta
                2 => Ring(6, 0.62f).Concat(new[] { Ring(6, 0).Select(q => q[1] * 0.32f).ToArray() }).ToArray(),  // hexagon and hub
                3 => new[] { Shape(-0.7f, -0.7f, -0.3f, -0.7f, -0.3f, 0.7f, -0.7f, 0.7f), Shape(-0.15f, -0.85f, 0.25f, -0.85f, 0.25f, 0.85f, -0.15f, 0.85f), Shape(0.4f, -0.6f, 0.8f, -0.6f, 0.8f, 0.6f, 0.4f, 0.6f) },  // three bars
                4 => new[] { Shape(0.95f, 0, 0.08f, 0.6f, 0.08f, -0.6f), Shape(-0.95f, 0, -0.08f, -0.6f, -0.08f, 0.6f) },   // split diamond
                5 => new[] { Shape(-0.9f, -0.2f, 0.9f, -0.2f, 0.9f, 0.2f, -0.9f, 0.2f), Shape(-0.2f, 0.32f, 0.2f, 0.32f, 0.2f, 0.9f, -0.2f, 0.9f), Shape(-0.2f, -0.9f, 0.2f, -0.9f, 0.2f, -0.32f, -0.2f, -0.32f) },  // broken cross
                6 => new[] { 0.9f, 0.2f }.SelectMany(tip => new[] { 1f, -1f }.Select(side => Shape(tip, 0, tip - 0.4f, 0, tip - 1.0f, 0.65f * side, tip - 0.6f, 0.65f * side))).ToArray(),  // double chevron
                _ => Star(3, 0.22f, 0).Concat(Star(3, 0.12f, 60).Select(q => q.Select(p => p * 0.6f).ToArray())).ToArray(),  // tri-star
            };
        }

        /// <summary>A character's strokes on a grid 3 wide and 5 high, Y up: X, Y, width and height of each bar.</summary>
        static IEnumerable<(int X, int Y, int W, int H)> Strokes(char c)
        {
            // Rows from the top, three cells each.
            string cells = c switch
            {
                'A' => "xxxx.xxxxx.xx.x", 'C' => "xxxx..x..x..xxx", 'E' => "xxxx..xx.x..xxx", 'F' => "xxxx..xx.x..x..",
                'H' => "x.xx.xxxxx.xx.x", 'J' => "..x..x..xx.xxxx", 'L' => "x..x..x..x..xxx", 'P' => "xxxx.xxxxx..x..",
                'T' => "xxx.x..x..x..x.", 'U' => "x.xx.xx.xx.xxxx", 'X' => "x.xx.x.x.x.xx.x",
                '0' => "xxxx.xx.xx.xxxx", '1' => ".x.xx..x..x.xxx", '2' => "xxx..xxxxx..xxx", '3' => "xxx..x.xx..xxxx",
                '4' => "x.xx.xxxx..x..x", '5' => "xxxx..xxx..xxxx", '6' => "xxxx..xxxx.xxxx", '7' => "xxx..x..x..x..x",
                '8' => "xxxx.xxxxx.xxxx", '9' => "xxxx.xxxx..xxxx",
                'B' => "xx.x.xxx.x.xxx.", 'D' => "xx.x.xx.xx.xxx.", 'G' => "xxxx..x.xx.xxxx", 'I' => "xxx.x..x..x.xxx",
                'K' => "x.xx.xxx.x.xx.x", 'M' => "x.xxxxxxxx.xx.x", 'N' => "xx.x.xx.xx.xx.x", 'O' => ".x.x.xx.xx.x.x.",
                'Q' => "xxxx.xx.xxxx..x", 'R' => "xx.x.xxx.x.xx.x", 'S' => ".xxx...x...xxx.", 'V' => "x.xx.xx.xx.x.x.",
                'W' => "x.xx.xxxxxxxx.x", 'Y' => "x.xx.x.x..x..x.", 'Z' => "xxx..x.x.x..xxx", _ => "......xxx......",
            };
            for (int row = 0; row < 5; row++)
                for (int x = 0; x < 3;)
                {
                    int run = 0;
                    while (x + run < 3 && cells[3 * row + x + run] == 'x')
                        run++;
                    if (run > 0)
                        yield return (x, 4 - row, run, 1);
                    x += Math.Max(1, run);
                }
        }
    }
}
