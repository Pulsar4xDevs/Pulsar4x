using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// Paints the ship texture atlas (<see cref="ShipTextureAtlas"/>): each tile a function from a place on it to a colour, so the
    /// same pixels every time and a repeating tile's gutter simply carries the pattern on. The look is clean engineering: thin dark
    /// seams with a lit edge, small even fasteners, panels a shade apart, and only a little wear.
    /// </summary>
    public static class ShipTexturePainter
    {
        /// <summary>A texel: colour and alpha, 0 to 1.</summary>
        readonly record struct Ink(float R, float G, float B, float A = 1)
        {
            public static Ink Grey(float v) => new(v, v, v);
            public Ink Times(float k) => new(R * k, G * k, B * k, A);
        }

        /// <summary>One texel, metres.</summary>
        const float Texel = 1f / ShipTextureAtlas.TexelsPerMetre;

        /// <summary>The whole atlas, RGBA rows from the top, <see cref="ShipTextureAtlas.Size"/> across.</summary>
        public static byte[] Paint()
        {
            var pixels = new byte[ShipTextureAtlas.Size * ShipTextureAtlas.Size * 4];
            Panel[] hull = Panels(16, 2, 0x51A7u), plate = Panels(8, 1, 0x2C19u);
            Repeat(ShipTile.Hull, (x, y) => Plating(x, y, hull, 2, 16));
            Repeat(ShipTile.Plate, (x, y) => Plating(x, y, plate, 1, 8));
            Repeat(ShipTile.Radiator, Radiator);
            Repeat(ShipTile.Solar, Solar);
            Repeat(ShipTile.Engine, Engine);
            Repeat(ShipTile.Tank, Tank);
            Repeat(ShipTile.Door, Door);
            Repeat(ShipTile.Machined, Machined);
            Repeat(ShipTile.Lattice, Lattice);
            Repeat(ShipTile.Craft, Craft);
            Repeat(ShipTile.White, (_, _) => Ink.Grey(1));
            var pits = Craters();
            Decal(ShipTile.ScorchA, (x, y) => Scorch(x, y, 11));
            Decal(ShipTile.ScorchB, (x, y) => Scorch(x, y, 47));
            Decal(ShipTile.Pits, (x, y) => Pits(x, y, pits));
            Decal(ShipTile.Streak, Streak);
            Decal(ShipTile.Scar, Scar);
            return pixels;

            // A surface: the function takes metres, 0 to the tile's period.
            void Repeat(ShipTile tile, Func<float, float, Ink> at)
            {
                var t = ShipTextureAtlas.Tile(tile);
                float period = t.Metres;
                Fill(t, (px, py) => at(Wrap(px * Texel, period), Wrap(py * Texel, period)));
            }

            // A decal: the function takes -1 to 1 each way; the gutter outside that is clear.
            void Decal(ShipTile tile, Func<float, float, Ink> at)
            {
                var t = ShipTextureAtlas.Tile(tile);
                float half = (t.Size - 2 * t.Gutter) / 2f;
                Fill(t, (px, py) =>
                {
                    float x = px / half - 1, y = py / half - 1;
                    var ink = at(Math.Clamp(x, -1, 1), Math.Clamp(y, -1, 1));
                    float edge = MathF.Max(MathF.Abs(x), MathF.Abs(y));
                    return ink with { A = ink.A * (1 - Step(0.86f, 0.99f, edge)) };
                });
            }

            void Fill(AtlasTile t, Func<float, float, Ink> at) => Parallel.For(0, t.Size, j =>
            {
                for (int i = 0; i < t.Size; i++)
                {
                    var c = at(i + 0.5f - t.Gutter, j + 0.5f - t.Gutter);
                    int o = 4 * ((t.Y + j) * ShipTextureAtlas.Size + t.X + i);
                    pixels[o] = ToByte(c.R);
                    pixels[o + 1] = ToByte(c.G);
                    pixels[o + 2] = ToByte(c.B);
                    pixels[o + 3] = ToByte(c.A);
                }
            });
        }

        static byte ToByte(float v) => (byte)Math.Clamp(MathF.Round(v * 255), 0, 255);

        // ---- Plating ----

        enum PanelKind { Plain, Fastened, Hatch, Vent, Split }

        readonly record struct Panel(float X0, float Y0, float X1, float Y1, float Tone, float Warm, PanelKind Kind);

        /// <summary>
        /// The panels of a square <paramref name="period"/> metres a side: four bays between frames, each bay cut across and across
        /// again at whole steps until no side is over twice <paramref name="least"/>, so sizes mix and joints do not run in courses.
        /// </summary>
        static Panel[] Panels(float period, float least, uint seed)
        {
            var random = new ShipRandom(seed);
            var panels = new List<Panel>();
            float bay = period / 2, step = least / 2;
            for (int i = 0; i < 4; i++)
                Split(i % 2 * bay, i / 2 * bay, i % 2 * bay + bay, i / 2 * bay + bay);
            return panels.ToArray();

            void Split(float x0, float y0, float x1, float y1)
            {
                float w = x1 - x0, h = y1 - y0;
                if (w > 2 * least + 0.01f || h > 2 * least + 0.01f)
                {
                    // Across the longer side, somewhere that leaves both parts big enough.
                    bool across = w > h || w == h && random.Next(2) == 0;
                    int places = (int)MathF.Round(((across ? w : h) - 2 * least) / step) + 1;
                    float at = least + step * random.Next(places);
                    if (across)
                    {
                        Split(x0, y0, x0 + at, y1);
                        Split(x0 + at, y0, x1, y1);
                    }
                    else
                    {
                        Split(x0, y0, x1, y0 + at);
                        Split(x0, y0 + at, x1, y1);
                    }
                    return;
                }
                var kind = random.Next(16) switch { 0 or 1 => PanelKind.Hatch, 2 => PanelKind.Vent, 3 or 4 or 5 => PanelKind.Split, < 11 => PanelKind.Fastened, _ => PanelKind.Plain };
                // Mostly a shade apart, now and then a replaced plate that stands out.
                float tone = random.Next(11) == 0 ? -0.13f : 0.09f * (random.Unit() - 0.5f);
                panels.Add(new Panel(x0, y0, x1, y1, tone, random.Unit() - 0.5f, kind));
            }
        }

        static Ink Plating(float x, float y, Panel[] panels, float least, float period)
        {
            var p = panels[^1];
            foreach (var candidate in panels)
                if (x >= candidate.X0 && x < candidate.X1 && y >= candidate.Y0 && y < candidate.Y1)
                {
                    p = candidate;
                    break;
                }
            float length = p.X1 - p.X0, height = p.Y1 - p.Y0, px = x - p.X0, py = y - p.Y0;
            // How far in from the nearest edge, and from the two lit edges.
            float edge = MathF.Min(MathF.Min(px, length - px), MathF.Min(py, height - py));
            float litEdge = MathF.Min(px, py);
            float tone = 0.93f + p.Tone;

            // Wear: faint streaks along the ship, and a little dirt caught along the seams.
            tone += 0.035f * (Noise(x, y, 0.8f, 0.05f, period, 3) - 0.5f) + 0.03f * (Noise(x, y, 0.5f, 0.5f, period, 5) - 0.5f);
            tone -= 0.12f * MathF.Exp(-edge / 0.07f) * Noise(x, y, 0.4f, 0.2f, period, 7);

            float hatch = RoundedBox(px - length / 2, py - height / 2, 0.4f * least, 0.28f * least, 0.1f * least);
            switch (p.Kind)
            {
                case PanelKind.Fastened:
                    tone *= Fasteners(px, py, length, height, 0.05f * least + 0.02f, 0.125f * least);
                    break;
                case PanelKind.Hatch:
                {
                    // An access hatch in the panel's middle: a rounded slot, its cover a shade lighter, and a handle.
                    tone *= 1 - 0.45f * Line(hatch, 0.016f);
                    if (hatch < -0.03f)
                    {
                        tone += 0.03f;
                        float handle = RoundedBox(px - length / 2 - 0.25f * least, py - height / 2, 0.025f * least, 0.09f * least, 0.02f * least);
                        tone *= 1 - 0.45f * Line(handle, 0.014f);
                    }
                    break;
                }
                case PanelKind.Vent:
                    // A bank of slats.
                    float d = RoundedBox(px - length / 2, py - height / 2, 0.36f * least, 0.2f * least, 0.03f * least);
                    if (d < 0)
                    {
                        float slat = py / (0.065f * least) % 1;
                        tone *= slat < 0.4f ? 0.6f : 0.85f + 0.15f * slat;
                    }
                    tone *= 1 - 0.4f * Line(d, 0.014f);
                    break;
                case PanelKind.Split:
                    // A finer seam along the middle of the panel.
                    tone *= 1 - 0.3f * Line(length > height ? px - length / 2 : py - height / 2, 0.008f);
                    break;
            }

            // The seam: a dark gap, and the plate's lit edge just inside it on two sides. The frames between bays are heavier, with a
            // strip of doubled plate down each side.
            float bay = MathF.Min(MathF.Abs(Near(x, period / 2)), MathF.Abs(Near(y, period / 2)));
            float gap = 0.006f * least;
            tone += 0.08f * Line(litEdge - gap - 1.3f * Texel, 0.008f);
            tone *= 1 - 0.52f * (1 - Step(gap, gap + Texel, edge));
            tone *= 1 - 0.3f * Line(bay - 0.075f * least, 0.008f);
            tone *= 1 - 0.6f * (1 - Step(0.012f * least, 0.012f * least + Texel, bay));
            return new Ink(tone * (1 + 0.018f * p.Warm), tone, tone * (1 - 0.018f * p.Warm));
        }

        // Small screws a set way in from the edges, evenly spaced.
        static float Fasteners(float px, float py, float length, float height, float inset, float spacing)
        {
            float alongX = Dot(px, py, length, height, inset, spacing), alongY = Dot(py, px, height, length, inset, spacing);
            return 1 - 0.34f * MathF.Max(alongX, alongY);

            static float Dot(float along, float across, float run, float width, float inset, float spacing)
            {
                float usable = run - 2 * inset;
                float step = usable / MathF.Max(1, MathF.Round(usable / spacing));
                float t = along - inset;
                if (t < -0.5f * step || t > usable + 0.5f * step)
                    return 0;
                float dx = t - MathF.Round(t / step) * step, dy = MathF.Min(MathF.Abs(across - inset), MathF.Abs(width - across - inset));
                return 1 - Step(0.012f, 0.012f + Texel, MathF.Sqrt(dx * dx + dy * dy));
            }
        }

        // ---- The other surfaces (x along the part, y across it, metres) ----

        // Louvres 0.2 m apart, a coolant pipe every 2 m across them, and a frame every 4 m.
        static Ink Radiator(float x, float y)
        {
            float fin = y / 0.2f % 1;
            float v = fin < 0.22f ? 0.42f : 0.66f + 0.32f * fin;
            float pipe = MathF.Abs(Near(x, 2) - 0);
            if (pipe < 0.09f)
                v = 0.62f + 0.38f * MathF.Sqrt(1 - pipe * pipe / 0.0081f);
            v *= 1 - 0.55f * Line(pipe - 0.1f, 0.012f);
            float frame = MathF.Abs(Near(y, 4));
            if (frame < 0.08f)
                v = 0.88f;
            v *= 1 - 0.55f * Line(frame - 0.085f, 0.012f);
            // Hotter, so a little more discoloured, near the pipes.
            float heat = MathF.Exp(-pipe / 0.35f);
            return new Ink(v, v * (1 - 0.06f * heat), v * (1 - 0.13f * heat));
        }

        // Half-metre cells with cut corners and two busbars, on a pale grid; a module frame every 2 m.
        static Ink Solar(float x, float y)
        {
            float cx = MathF.Abs(Near(x - 0.25f, 0.5f)), cy = MathF.Abs(Near(y - 0.25f, 0.5f));
            bool inCell = cx < 0.232f && cy < 0.232f && cx + cy < 0.42f;
            int ix = (int)(x / 0.5f), iy = (int)(y / 0.5f);
            Ink ink;
            if (inCell)
            {
                float v = 0.5f + 0.1f * Hash(ix, iy, 21) + 0.1f * (x / 0.5f % 1);
                ink = new Ink(0.72f * v, 0.86f * v, 1.05f * v);
                float bus = MathF.Abs(MathF.Abs(Near(y - 0.25f, 0.5f)) - 0.09f);
                float w = 0.55f * Line(bus, 0.006f);
                ink = new Ink(ink.R + w * (0.9f - ink.R), ink.G + w * (0.92f - ink.G), ink.B + w * (0.95f - ink.B));
            }
            else
                ink = new Ink(0.86f, 0.9f, 0.96f);
            float frame = MathF.Min(MathF.Abs(Near(x, 2)), MathF.Abs(Near(y, 2)));
            if (frame < 0.04f)
                ink = new Ink(1, 1, 1);
            return ink.Times(1 - 0.6f * Line(frame - 0.05f, 0.01f));
        }

        // x is metres in from the nozzle's lip: soot, blue, violet, straw, then bare ribbed metal with its cooling channels.
        static Ink Engine(float x, float y)
        {
            float wobble = 0.09f * (Noise(x, y, 0.5f, 0.4f, 8, 31) - 0.5f);
            // The tile repeats: its last half metre runs back into the lip's soot.
            float t = x > 7.5f ? 0 : x + wobble;
            Ink heat = Ramp(t);
            float channel = y / 0.125f % 1;
            float v = 0.9f + 0.1f * MathF.Sin(MathF.PI * channel);
            v *= 1 - 0.28f * Line(Near(y, 0.125f), 0.008f);
            // Stiffening rings: a lit top and a shadow under.
            float ring = Near(x - 0.45f, 0.6f);
            v *= 1 + 0.2f * Line(ring, 0.02f) - 0.45f * Line(ring - 0.045f, 0.014f);
            v += 0.05f * (Noise(x, y, 0.25f, 0.06f, 8, 33) - 0.5f);
            return heat.Times(v);

            static Ink Ramp(float t)
            {
                ReadOnlySpan<float> stops = stackalloc float[] { 0.06f, 0.24f, 0.5f, 0.78f, 1.05f, 1.6f };
                ReadOnlySpan<Ink> inks = stackalloc Ink[]
                {
                    new(0.26f, 0.25f, 0.25f), new(0.42f, 0.55f, 0.92f), new(0.62f, 0.5f, 0.8f),
                    new(0.92f, 0.66f, 0.4f), new(0.86f, 0.78f, 0.6f), new(0.74f, 0.75f, 0.78f),
                };
                if (t <= stops[0])
                    return inks[0];
                for (int i = 1; i < stops.Length; i++)
                    if (t < stops[i])
                    {
                        float f = Step(stops[i - 1], stops[i], t);
                        Ink a = inks[i - 1], b = inks[i];
                        return new Ink(a.R + f * (b.R - a.R), a.G + f * (b.G - a.G), a.B + f * (b.B - a.B));
                    }
                return inks[^1];
            }
        }

        // Quilted foil between metal bands a metre apart.
        static Ink Tank(float x, float y)
        {
            float band = MathF.Abs(Near(x, 1));
            if (band < 0.07f)
            {
                float metal = 0.9f + 0.1f * (1 - band / 0.07f);
                float bolt = 1 - Step(0.014f, 0.014f + Texel, MathF.Sqrt(band * band + MathF.Pow(Near(y, 0.25f), 2)));
                return new Ink(metal, metal, metal).Times(1 - 0.4f * bolt);
            }
            float fold = MathF.Min(MathF.Abs(Near(x + y, 0.5f)), MathF.Abs(Near(x - y, 0.5f)));
            float v = 0.86f + 0.14f * (Noise(x, y, 0.16f, 0.16f, 8, 41) - 0.5f) - 0.09f * Line(fold, 0.014f);
            v *= 1 - 0.5f * Line(band - 0.08f, 0.012f);
            v *= 1 - 0.3f * Line(Near(y, 2), 0.01f);
            return new Ink(v, 0.955f * v, 0.84f * v);
        }

        // Heavy slabs a metre wide with a raised rib down each, tie bars across and big bolts.
        static Ink Door(float x, float y)
        {
            float slab = x % 1, edge = MathF.Min(slab, 1 - slab);
            float v = 0.86f + 0.06f * (Hash((int)x, (int)(y / 2), 51) - 0.5f) + 0.04f * (Noise(x, y, 0.1f, 0.8f, 8, 53) - 0.5f);
            float rib = MathF.Abs(slab - 0.5f);
            if (rib < 0.11f)
                v += 0.08f;
            v *= 1 - 0.4f * Line(rib - 0.115f, 0.014f);
            float bar = MathF.Abs(Near(y, 2));
            if (bar < 0.09f)
                v = 0.8f;
            v *= 1 - 0.5f * Line(bar - 0.095f, 0.014f);
            float dx = edge - 0.2f, dy = MathF.Abs(Near(y - 0.25f, 0.5f));
            v *= 1 - 0.4f * (1 - Step(0.024f, 0.024f + Texel, MathF.Sqrt(dx * dx + dy * dy)));
            v += 0.1f * Line(slab - 0.045f, 0.01f);
            v *= 1 - 0.78f * (1 - Step(0.028f, 0.028f + Texel, edge));
            return Ink.Grey(v);
        }

        // Turned metal: a collar every metre, fine grooves between, flats along it.
        static Ink Machined(float x, float y)
        {
            float collar = MathF.Abs(Near(x, 1));
            float v = 0.85f + 0.05f * (Hash((int)x, (int)y, 61) - 0.5f) + 0.05f * (Noise(x, y, 0.03f, 1, 8, 63) - 0.5f);
            if (collar < 0.1f)
                v = 0.97f - 0.4f * (1 - Step(0.014f, 0.014f + Texel, MathF.Sqrt(collar * collar + MathF.Pow(Near(y, 0.2f), 2))));
            else
                v *= 1 - 0.16f * Line(Near(x, 0.2f), 0.008f);
            v *= 1 - 0.55f * Line(collar - 0.105f, 0.013f);
            v *= 1 - 0.35f * Line(Near(y, 1), 0.01f);
            return Ink.Grey(v);
        }

        // A dish's mesh: a square lattice 0.2 m apart with heavier ribs every metre.
        static Ink Lattice(float x, float y)
        {
            float wire = MathF.Min(MathF.Abs(Near(x, 0.2f)), MathF.Abs(Near(y, 0.2f)));
            float rib = MathF.Min(MathF.Abs(Near(x, 1)), MathF.Abs(Near(y, 1)));
            float v = 0.56f + 0.32f * Line(wire, 0.022f);
            if (rib < 0.05f)
                v = 1;
            v *= 1 - 0.4f * Line(rib - 0.055f, 0.012f);
            return Ink.Grey(v);
        }

        static Ink Craft(float x, float y)
            => Ink.Grey(0.95f + 0.05f * (Noise(x, y, 0.5f, 0.5f, 4, 71) - 0.5f) + 0.04f * (Noise(x, y, 0.1f, 0.1f, 4, 73) - 0.5f));

        // ---- Damage decals (x, y from -1 to 1) ----

        // A blast mark: a burnt core with a hard ragged edge, thin rays thrown out of it, and spatter round it.
        static Ink Scorch(float x, float y, int seed)
        {
            float r = MathF.Sqrt(x * x + y * y), turn = MathF.Atan2(y, x) / (2 * MathF.PI) + 0.5f;
            float grain = Noise(x + 1, y + 1, 0.03f, 0.03f, 2, seed + 2), coarse = Noise(x + 1, y + 1, 0.12f, 0.12f, 2, seed + 3);
            float core = 0.3f + 0.1f * NoiseTurn(turn, 13, seed) + 0.07f * NoiseTurn(turn, 47, seed + 1);
            float burnt = 0.93f * (1 - Step(core - 0.03f, core + 0.05f, r + 0.05f * (grain - 0.5f)));
            // Every few degrees a ray, each its own length, narrowing outward.
            float ray = NoiseTurn(turn, 61, seed + 4), reach = 0.5f + 0.5f * NoiseTurn(turn, 23, seed + 5);
            float thrown = 0.75f * Step(0.42f, 0.8f, ray - 0.35f * r / reach + 0.18f) * (1 - Step(0.45f * reach, reach, r));
            float haze = 0.42f * (1 - Step(0.2f, 0.85f, r)) * (0.5f + coarse);
            float spatter = grain > 0.86f && r < 0.4f + 0.5f * coarse ? 0.7f : 0;
            float a = MathF.Max(MathF.Max(burnt, thrown), MathF.Max(haze, spatter));
            // The very middle is burnt to bare grey, ringed with soot.
            float ash = (1 - Step(0.08f, 0.26f, r)) * (0.35f + 0.65f * grain);
            return new Ink(0.05f + 0.24f * ash, 0.043f + 0.23f * ash, 0.04f + 0.22f * ash, a);
        }

        static (float X, float Y, float R)[] Craters()
        {
            var random = new ShipRandom(0x77E1u);
            var craters = new (float, float, float)[40];
            for (int i = 0; i < craters.Length; i++)
            {
                float turn = 2 * MathF.PI * random.Unit(), out_ = 0.8f * MathF.Sqrt(random.Unit());
                craters[i] = (out_ * MathF.Cos(turn), out_ * MathF.Sin(turn), 0.018f + 0.06f * MathF.Pow(random.Unit(), 3));
            }
            return craters;
        }

        // Fragment pits: each a dark hole, its lower lip bright bare metal, in a thin ring of soot.
        static Ink Pits(float x, float y, (float X, float Y, float R)[] craters)
        {
            var ink = new Ink(0.08f, 0.07f, 0.06f, 0);
            foreach (var (cx, cy, r) in craters)
            {
                float dx = x - cx, dy = y - cy, d = MathF.Sqrt(dx * dx + dy * dy) / r;
                if (d > 2.4f)
                    continue;
                if (d < 1)
                    return new Ink(0.05f, 0.05f, 0.055f, 0.95f);
                if (d < 1 + 0.2f * (dx + dy) / (d * r) && dx + dy > 0)
                    return new Ink(0.72f, 0.71f, 0.68f, 0.6f);
                ink = ink with { A = MathF.Max(ink.A, 0.5f * (1 - Step(1, 2.4f, d))) };
            }
            return ink;
        }

        // Soot blown back from a hole at x = -0.8 toward x = 1: a dense head, then thin lanes that spread and fade.
        static Ink Streak(float x, float y)
        {
            float t = (x + 0.8f) / 1.75f;
            if (t < 0)
            {
                float d = MathF.Sqrt((x + 0.8f) * (x + 0.8f) + y * y) / 0.14f;
                return new Ink(0.06f, 0.05f, 0.045f, 0.85f * (1 - Step(0.4f, 1, d)));
            }
            float width = 0.12f + 0.4f * t;
            float across = 1 - Step(0.25f, 1, MathF.Abs(y) / width);
            float lane = Step(0.3f, 0.7f, NoiseTurn(Math.Clamp((y / width + 1) / 2, 0, 0.999f), 16, 91));
            float a = 0.85f * across * MathF.Pow(1 - t, 1.3f) * (0.25f + 0.85f * lane);
            return new Ink(0.07f, 0.055f, 0.05f, Math.Clamp(a, 0, 1));
        }

        // Three long gouges: torn dark metal with one bright raw edge.
        static Ink Scar(float x, float y)
        {
            ReadOnlySpan<float> ys = stackalloc float[] { -0.34f, 0.04f, 0.3f }, from = stackalloc float[] { -0.6f, -0.85f, -0.3f }, to = stackalloc float[] { 0.45f, 0.85f, 0.7f };
            var ink = new Ink(0.1f, 0.09f, 0.085f, 0);
            for (int i = 0; i < 3; i++)
            {
                if (x < from[i] || x > to[i])
                    continue;
                float t = (x - from[i]) / (to[i] - from[i]);
                float half = 0.034f * MathF.Pow(MathF.Sin(MathF.PI * t), 0.5f) * (0.7f + 0.6f * NoiseTurn(t, 17, 101 + i));
                float d = y - ys[i] - 0.05f * (NoiseTurn(0.5f * t, 7, 111 + i) - 0.5f);
                if (MathF.Abs(d) < half)
                    return new Ink(0.07f, 0.07f, 0.075f, 0.95f);
                if (d > 0 && d < half + 0.016f)
                    return new Ink(0.85f, 0.84f, 0.8f, 0.85f);
                ink = ink with { A = MathF.Max(ink.A, 0.4f * (1 - Step(half, half + 0.09f, MathF.Abs(d)))) };
            }
            return ink;
        }

        // ---- Tools ----

        static float Wrap(float v, float period) => v - period * MathF.Floor(v / period);

        /// <summary>How far <paramref name="v"/> is from the nearest multiple of <paramref name="step"/>, signed.</summary>
        static float Near(float v, float step) => v - step * MathF.Round(v / step);

        /// <summary>0 up to <paramref name="a"/>, 1 from <paramref name="b"/>, smooth between.</summary>
        static float Step(float a, float b, float v)
        {
            float t = Math.Clamp((v - a) / (b - a), 0, 1);
            return t * t * (3 - 2 * t);
        }

        /// <summary>A line where <paramref name="distance"/> is 0: 1 within <paramref name="half"/> of it, gone a texel further out.</summary>
        static float Line(float distance, float half) => 1 - Step(half, half + Texel, MathF.Abs(distance));

        /// <summary>The distance outside a rounded box about the origin (negative inside).</summary>
        static float RoundedBox(float x, float y, float halfW, float halfH, float radius)
        {
            float qx = MathF.Abs(x) - halfW + radius, qy = MathF.Abs(y) - halfH + radius;
            float ox = MathF.Max(qx, 0), oy = MathF.Max(qy, 0);
            return MathF.Sqrt(ox * ox + oy * oy) + MathF.Min(MathF.Max(qx, qy), 0) - radius;
        }

        static float Hash(int x, int y, int seed)
        {
            uint h = unchecked((uint)(x * 374761393 + y * 668265263 + seed * 1274126177));
            h = (h ^ (h >> 13)) * 1274126177;
            return ((h ^ (h >> 16)) & 0xFFFF) / 65535f;
        }

        /// <summary>Smooth noise, 0 to 1, features <paramref name="sx"/> by <paramref name="sy"/> metres, repeating every <paramref name="period"/>.</summary>
        static float Noise(float x, float y, float sx, float sy, float period, int seed)
        {
            int nx = Math.Max(1, (int)MathF.Round(period / sx)), ny = Math.Max(1, (int)MathF.Round(period / sy));
            float fx = x / period * nx, fy = y / period * ny;
            int ix = (int)MathF.Floor(fx), iy = (int)MathF.Floor(fy);
            float tx = fx - ix, ty = fy - iy;
            tx = tx * tx * (3 - 2 * tx);
            ty = ty * ty * (3 - 2 * ty);
            int x0 = (ix % nx + nx) % nx, y0 = (iy % ny + ny) % ny, x1 = (x0 + 1) % nx, y1 = (y0 + 1) % ny;
            float a = Hash(x0, y0, seed), b = Hash(x1, y0, seed), c = Hash(x0, y1, seed), d = Hash(x1, y1, seed);
            return a + tx * (b - a) + ty * (c + tx * (d - c) - a - tx * (b - a));
        }

        /// <summary>Smooth noise along one turn (<paramref name="t"/> 0 to 1, joined at the ends) in <paramref name="n"/> steps.</summary>
        static float NoiseTurn(float t, int n, int seed) => Noise(t, 0, 1f / n, 1, 1, seed);
    }

    /// <summary>A small seeded random stream (xorshift): the same numbers on every machine and run, unlike <see cref="Random"/>.</summary>
    public struct ShipRandom
    {
        uint _state;

        public ShipRandom(uint seed)
        {
            // Neighbouring seeds (ship 12 and ship 13) are scrambled well apart.
            seed = (seed ^ (seed >> 16)) * 0x45D9F3Bu;
            seed = (seed ^ (seed >> 16)) * 0x45D9F3Bu;
            _state = (seed ^ (seed >> 16)) | 1;
        }

        uint Step()
        {
            _state ^= _state << 13;
            _state ^= _state >> 17;
            _state ^= _state << 5;
            return _state;
        }

        /// <summary>0 up to, not including, <paramref name="n"/>.</summary>
        public int Next(int n) => (int)((Step() >> 8) % (uint)n);

        /// <summary>0 to 1.</summary>
        public float Unit() => (Step() >> 8) / 16777215f;
    }
}
