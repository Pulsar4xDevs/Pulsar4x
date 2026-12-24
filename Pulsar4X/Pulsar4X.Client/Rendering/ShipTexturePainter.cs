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
            var pixels = new byte[ShipTextureAtlas.Size * ShipTextureAtlas.Height * 4];
            Panel[] hull = Panels(16, 2, 0x51A7u), plate = Panels(8, 1, 0x2C19u), skin = Panels(8, 0.5f, 0x7E03u);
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
            Repeat(ShipTile.Thermal, Thermal);
            Repeat(ShipTile.Skin, (x, y) => Plating(x, y, skin, 0.5f, 8));
            Repeat(ShipTile.Concrete, Concrete);
            Repeat(ShipTile.PadTop, PadTop);
            Repeat(ShipTile.Wall, Wall);
            Repeat(ShipTile.Roof, Roof);
            Repeat(ShipTile.Truss, Truss);
            Repeat(ShipTile.Dome, Dome);
            Repeat(ShipTile.White, (_, _) => Ink.Grey(1));
            Repeat(ShipTile.Shell, Shell);
            Repeat(ShipTile.Cargo, Cargo);
            Repeat(ShipTile.Habitat, Habitat);
            Repeat(ShipTile.Frame, Frame);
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

        // Copper louvres 0.2 m apart: a dark gap, a burnished lip, then the blade. A coolant header every 2 m across them, clamped down
        // every 0.8 m, and a frame every 4 m.
        static Ink Radiator(float x, float y)
        {
            float fin = y / 0.2f % 1, pipe = MathF.Abs(Near(x, 2)), frame = MathF.Abs(Near(y, 4));
            // Hottest beside the headers.
            float heat = MathF.Exp(-pipe / 0.4f);
            Ink ink = fin < 0.24f ? new Ink(0.36f, 0.29f, 0.25f)
                : fin < 0.4f ? new Ink(1, 0.88f, 0.72f)
                : Mix(new Ink(0.84f, 0.7f, 0.56f), new Ink(1, 0.74f, 0.46f), heat).Times(1.06f - 0.2f * fin);
            if (pipe < 0.11f)
            {
                ink = new Ink(0.95f, 0.9f, 0.84f).Times(0.55f + 0.45f * MathF.Sqrt(1 - pipe * pipe / 0.0121f));
                float clamp = MathF.Abs(Near(y - 0.4f, 0.8f));
                ink = ink.Times(1 + 0.12f * Line(clamp, 0.05f) - 0.5f * Line(clamp - 0.075f, 0.01f));
            }
            ink = ink.Times(1 - 0.6f * Line(pipe - 0.125f, 0.014f));
            if (frame < 0.09f)
            {
                float dx = Near(x - 0.25f, 0.5f);
                ink = new Ink(0.92f, 0.9f, 0.88f).Times(1 - 0.45f * Dot(MathF.Sqrt(dx * dx + frame * frame), 0.016f));
            }
            return ink.Times(1 - 0.6f * Line(frame - 0.1f, 0.014f));
        }

        // Half-metre indigo cells with cut corners, fine silver traces and two gold busbars; a pale module frame every 2 m with a gold
        // collector just inside it.
        static Ink Solar(float x, float y)
        {
            float nx = Near(x - 0.25f, 0.5f), ny = Near(y - 0.25f, 0.5f), cx = MathF.Abs(nx), cy = MathF.Abs(ny);
            var gold = new Ink(1, 0.8f, 0.4f);
            Ink ink;
            if (cx < 0.236f && cy < 0.236f && cx + cy < 0.43f)
            {
                // Each cell a shade apart, with a sheen across it.
                float v = 0.36f + 0.1f * Hash((int)(x / 0.5f), (int)(y / 0.5f), 21) + 0.12f * (nx + ny + 0.5f);
                ink = new Ink(0.6f * v, 0.82f * v, 1.3f * v);
                ink = Mix(ink, new Ink(0.6f, 0.72f, 0.95f), 0.3f * Line(Near(x, 0.0625f), 0.002f));
                ink = Mix(ink, gold, 0.9f * Line(cy - 0.09f, 0.007f));
            }
            else
                ink = new Ink(0.3f, 0.34f, 0.44f);
            float frame = MathF.Min(MathF.Abs(Near(x, 2)), MathF.Abs(Near(y, 2)));
            ink = Mix(ink, gold, Line(frame - 0.085f, 0.014f));
            if (frame < 0.045f)
                ink = new Ink(1, 1, 1);
            return ink.Times(1 - 0.65f * Line(frame - 0.055f, 0.01f));
        }

        // x is metres in from the nozzle's lip: soot, blue, violet, bronze, straw, then bare metal; cooling tubes run up it, and hoops
        // hold them, every third one a broad bolted band.
        static Ink Engine(float x, float y)
        {
            float wobble = 0.09f * (Noise(x, y, 0.5f, 0.4f, 8, 31) - 0.5f);
            // The tile repeats: its last half metre runs back into the lip's soot.
            Ink heat = Ramp(x > 7.5f ? 0 : x + wobble);
            // Round tubes with a dark joint between.
            float tube = 2 * Near(y - 0.0625f, 0.125f) / 0.125f;
            float v = 0.62f + 0.44f * MathF.Sqrt(MathF.Max(0, 1 - tube * tube));
            v += 0.05f * (Noise(x, y, 0.25f, 0.06f, 8, 33) - 0.5f);
            // The lip is a plain rolled edge.
            if (x < 0.07f)
                v = 1.25f;
            if (x < 7.5f)
            {
                float hoop = MathF.Abs(Near(x - 0.45f, 0.6f));
                bool broad = (int)MathF.Round((x - 0.45f) / 0.6f) % 3 == 2;
                float half = broad ? 0.085f : 0.032f;
                if (hoop < half)
                {
                    v = 1.14f - 0.2f * hoop / half;
                    if (broad)
                        v *= 1 - 0.5f * Dot(MathF.Sqrt(hoop * hoop + MathF.Pow(Near(y, 0.25f), 2)), 0.018f);
                }
                v *= 1 - 0.55f * Line(hoop - half - 0.012f, 0.012f);
            }
            return heat.Times(v);

            static Ink Ramp(float t)
            {
                ReadOnlySpan<float> stops = stackalloc float[] { 0.1f, 0.42f, 0.8f, 1.2f, 1.65f, 2.3f };
                ReadOnlySpan<Ink> inks = stackalloc Ink[]
                {
                    new(0.27f, 0.26f, 0.27f), new(0.4f, 0.54f, 0.94f), new(0.66f, 0.5f, 0.86f),
                    new(0.94f, 0.66f, 0.42f), new(0.88f, 0.79f, 0.6f), new(0.76f, 0.77f, 0.8f),
                };
                if (t <= stops[0])
                    return inks[0];
                for (int i = 1; i < stops.Length; i++)
                    if (t < stops[i])
                        return Mix(inks[i - 1], inks[i], Step(stops[i - 1], stops[i], t));
                return inks[^1];
            }
        }

        // Crinkled gold foil between bolted metal straps a metre apart, taped every 2 m; one bay in four carries a cream and orange
        // marking band.
        static Ink Tank(float x, float y)
        {
            float strap = MathF.Abs(Near(x, 1));
            if (strap < 0.075f)
            {
                float bolt = Dot(MathF.Sqrt(strap * strap + MathF.Pow(Near(y, 0.25f), 2)), 0.016f);
                return Ink.Grey((0.88f + 0.12f * (1 - strap / 0.075f)) * (1 - 0.45f * bolt));
            }
            float mark = MathF.Abs(Near(x - 2.5f, 4));
            Ink ink;
            if (mark < 0.3f)
                ink = mark < 0.13f ? new Ink(0.9f, 0.5f, 0.32f) : new Ink(0.97f, 0.95f, 0.88f);
            else
            {
                // Creases: the ridges of two sizes of noise, sharp where the foil folds.
                float big = MathF.Abs(2 * Noise(x, y, 0.2f, 0.2f, 8, 41) - 1), small = MathF.Abs(2 * Noise(x, y, 0.08f, 0.08f, 8, 43) - 1);
                ink = Mix(new Ink(0.74f, 0.61f, 0.36f), new Ink(1, 0.9f, 0.62f), 1 - 0.6f * big - 0.4f * small);
                float tape = MathF.Abs(Near(y - 1, 2));
                if (tape < 0.05f)
                    ink = new Ink(0.95f, 0.87f, 0.66f);
                ink = ink.Times(1 - 0.3f * Line(tape - 0.055f, 0.008f));
            }
            ink = ink.Times(1 - 0.55f * Line(mark - 0.305f, 0.012f));
            // The strap's shadow, and the foil pulled down beside it.
            return ink.Times((1 - 0.55f * Line(strap - 0.087f, 0.013f)) * (1 - 0.16f * MathF.Exp(-(strap - 0.075f) / 0.06f)));
        }

        // A bay door's leaf, laid from its edges inward (ShipSkin mirrors it about the leaf's middle, so the frame runs round every
        // side): a steel lip, a hazard-striped band, then the recessed plate with ribs across it, hinge blocks and their actuators.
        static Ink Door(float x, float y)
        {
            float inY = MathF.Abs(Near(y, 8)), edge = MathF.Min(MathF.Abs(Near(x, 8)), inY);
            float wear = 0.05f * (Noise(x, y, 0.1f, 0.8f, 8, 53) - 0.5f);
            const float lip = 0.08f, band = 0.36f;
            if (edge < lip)
                return Ink.Grey((0.95f + wear) * (1 - 0.65f * (1 - Step(0.02f, 0.02f + Texel, edge))) * (1 - 0.6f * Line(edge - lip, 0.01f)));
            if (edge < band)
            {
                // Leaning stripes, the paint a little scuffed.
                float stripe = MathF.Abs(Near(x + y, 0.5f)) - 0.125f;
                var paint = Mix(new Ink(1, 0.71f, 0.16f), new Ink(0.17f, 0.17f, 0.18f), Step(-Texel, Texel, stripe));
                return paint.Times((1 + 2 * wear) * (1 - 0.6f * Line(edge - lip, 0.01f)));
            }

            float v = 0.8f + wear + 0.05f * (Hash((int)x, (int)(y / 2), 51) - 0.5f);
            // Ribs a metre apart, each a raised strip between two dark lines, and a cross beam every 2 m.
            float rib = MathF.Abs(Near(x - 0.5f, 1));
            if (rib < 0.1f)
                v += 0.13f;
            v *= 1 - 0.42f * Line(rib - 0.112f, 0.014f);
            float beam = MathF.Abs(Near(y, 2));
            if (beam < 0.1f)
                v = 0.9f * (1 - 0.45f * Dot(MathF.Sqrt(beam * beam + MathF.Pow(Near(x, 0.5f), 2)), 0.022f));
            v *= 1 - 0.5f * Line(beam - 0.11f, 0.014f);
            // The band stands proud of the plate and shades its edge.
            v *= 1 - 0.38f * MathF.Exp(-(edge - band) / 0.09f);

            // Hinge blocks along the leaf's long edges, an actuator running in from each.
            float along = Near(x - 1, 2);
            float rod = RoundedBox(along, inY - band - 0.42f, 0.05f, 0.24f, 0.04f);
            if (rod < 0)
                v = 1 - 4 * MathF.Abs(along);
            v *= 1 - 0.6f * Line(rod - 0.012f, 0.012f);
            float block = RoundedBox(along, inY - band - 0.14f, 0.2f, 0.15f, 0.03f);
            if (block < 0)
            {
                float dx = MathF.Abs(along) - 0.13f, dy = inY - band - 0.14f;
                v = 0.96f * (1 - 0.55f * Dot(MathF.Sqrt(dx * dx + dy * dy), 0.026f));
            }
            v *= 1 - 0.6f * Line(block - 0.012f, 0.012f);
            return Ink.Grey(v * (1 - 0.7f * Line(edge - band, 0.016f)));
        }

        // Turned metal: a bolted collar every metre, every fourth of brass, and fine grooves between. One bay in four has cooling
        // slots, another a red marking ring.
        static Ink Machined(float x, float y)
        {
            float collar = MathF.Abs(Near(x, 1));
            float v = 0.85f + 0.05f * (Hash((int)x, (int)y, 61) - 0.5f) + 0.05f * (Noise(x, y, 0.03f, 1, 8, 63) - 0.5f);
            var ink = Ink.Grey(1);
            if (collar < 0.1f)
            {
                v = 1 - 0.8f * collar - 0.45f * Dot(MathF.Sqrt(collar * collar + MathF.Pow(Near(y, 0.2f), 2)), 0.016f);
                if (MathF.Abs(Near(x, 4)) < 0.1f)
                    ink = new Ink(1, 0.83f, 0.5f);
            }
            else
            {
                float bay = Near(x - 1.5f, 4), across = Near(y - 0.125f, 0.25f), ring = MathF.Abs(Near(x - 3.5f, 4));
                float slot = RoundedBox(bay, across, 0.26f, 0.05f, 0.04f);
                if (slot < 0)
                    v = 0.36f + 0.2f * Step(0, 0.04f, across);
                else if (ring < 0.09f)
                    ink = new Ink(0.95f, 0.42f, 0.3f);
                else if (MathF.Abs(bay) > 0.34f)
                    v *= 1 - 0.18f * Line(Near(x, 0.2f), 0.008f);
                v *= 1 - 0.4f * Line(slot - 0.012f, 0.01f);
                v *= 1 - 0.45f * Line(ring - 0.1f, 0.01f);
                v *= 1 - 0.35f * Line(Near(y, 1), 0.01f);
            }
            return ink.Times(v * (1 - 0.55f * Line(collar - 0.108f, 0.013f)));
        }

        // A dish's mesh: wires 0.2 m apart, copper ribs every metre with a crossed brace between, and a pale insulator where ribs meet.
        static Ink Lattice(float x, float y)
        {
            float nx = MathF.Abs(Near(x, 1)), ny = MathF.Abs(Near(y, 1)), rib = MathF.Min(nx, ny);
            float wire = MathF.Min(MathF.Abs(Near(x, 0.2f)), MathF.Abs(Near(y, 0.2f)));
            float brace = MathF.Min(MathF.Abs(Near(x + y, 1)), MathF.Abs(Near(x - y, 1))) / MathF.Sqrt(2);
            float v = 0.46f + 0.3f * Line(wire, 0.018f);
            v *= 1 - 0.4f * Line(brace - 0.035f, 0.012f);
            var ink = Ink.Grey(brace < 0.028f ? 0.9f : v);
            if (rib < 0.05f)
                ink = new Ink(1, 0.85f, 0.62f).Times(1.02f - 2 * rib);
            ink = ink.Times(1 - 0.5f * Line(rib - 0.058f, 0.012f));
            float boss = MathF.Sqrt(nx * nx + ny * ny) - 0.12f;
            if (boss < 0)
                ink = new Ink(1, 0.98f, 0.93f);
            return ink.Times(1 - 0.5f * Line(boss, 0.012f));
        }

        static Ink Craft(float x, float y)
            => Ink.Grey(0.95f + 0.05f * (Noise(x, y, 0.5f, 0.5f, 4, 71) - 0.5f) + 0.04f * (Noise(x, y, 0.1f, 0.1f, 4, 73) - 0.5f));

        // ---- Shuttles and colony buildings ----

        // Quarter-metre black tiles in staggered rows, dark gaps between, each a shade apart, one in twenty newer and blacker.
        static Ink Thermal(float x, float y)
        {
            int row = (int)(y / 0.25f);
            float along = Wrap(x + row % 2 * 0.125f, 8);
            int column = (int)(along / 0.25f);
            float edge = MathF.Min(MathF.Abs(Near(along, 0.25f)), MathF.Abs(Near(y, 0.25f)));
            float v = 0.76f + 0.2f * (Hash(column, row, 81) - 0.5f);
            if (Hash(column, row, 83) < 0.05f)
                v -= 0.2f;
            // Scorched in streaks along the flow, a chipped corner's bright edge.
            v += 0.14f * (Noise(x, y, 1.2f, 0.12f, 8, 85) - 0.5f) + 0.1f * Line(edge - 0.022f, 0.006f);
            v *= 1 - 0.6f * Line(edge, 0.009f);
            return new Ink(0.97f * v, v, 1.05f * v);
        }

        // Bays of concrete 4 m a side: a tarred joint, a lit lip, broad stains, fine grit and a few hair cracks.
        static Ink Concrete(float x, float y)
        {
            float joint = MathF.Min(MathF.Abs(Near(x, 4)), MathF.Abs(Near(y, 4)));
            float v = 0.85f + 0.06f * (Hash((int)(x / 4), (int)(y / 4), 91) - 0.5f);
            v += 0.16f * (Noise(x, y, 1.6f, 1.3f, 8, 93) - 0.5f) + 0.1f * (Noise(x, y, 0.3f, 0.3f, 8, 95) - 0.5f) + 0.07f * (Noise(x, y, 0.04f, 0.04f, 8, 97) - 0.5f);
            float crack = MathF.Abs(Noise(x, y, 0.9f, 0.7f, 8, 99) - 0.5f);
            v *= 1 - 0.3f * Step(0.55f, 0.75f, Noise(x, y, 2, 2, 8, 101)) * (1 - Step(0.004f, 0.012f, crack));
            v += 0.05f * Line(joint - 0.045f, 0.01f);
            v *= 1 - 0.55f * Line(joint, 0.022f);
            return new Ink(1.01f * v, v, 0.96f * v);
        }

        // The whole of a landing pad, 8 m of texture across: burnt round the middle with soot thrown outward, two painted rings, a cross
        // of touchdown marks and a hazard-striped rim.
        static Ink PadTop(float x, float y)
        {
            float dx = (x - 4) / 4, dy = (y - 4) / 4, r = MathF.Sqrt(dx * dx + dy * dy);
            float turn = MathF.Atan2(dy, dx) / (2 * MathF.PI) + 0.5f;
            var ink = Concrete(x, y);
            var white = new Ink(0.98f, 0.98f, 0.95f);
            var yellow = new Ink(1, 0.76f, 0.16f);
            float worn = 0.65f + 0.35f * Step(0.3f, 0.6f, Noise(x, y, 0.15f, 0.15f, 8, 111));
            ink = Mix(ink, white, worn * Line(r - 0.74f, 0.022f));
            ink = Mix(ink, yellow, worn * Line(r - 0.4f, 0.018f));
            float across = MathF.Min(MathF.Abs(dx), MathF.Abs(dy));
            if (r is > 0.5f and < 0.64f)
                ink = Mix(ink, white, worn * Line(across, 0.016f));
            if (r > 0.9f)
            {
                float stripe = MathF.Abs(Near(turn * 48, 1)) - 0.25f;
                ink = Mix(yellow, new Ink(0.16f, 0.16f, 0.17f), Step(-0.05f, 0.05f, stripe)).Times(0.8f + 0.2f * worn);
            }
            float reach = 0.45f + 0.4f * NoiseTurn(turn, 29, 113);
            float soot = 0.88f * (1 - Step(0.12f, 0.34f, r)) + 0.55f * NoiseTurn(turn, 61, 115) * (1 - Step(0.2f, reach, r));
            return ink.Times(1 - Math.Clamp(soot, 0, 0.9f));
        }

        // Storeys a metre of texture high, ribbed cladding in panels a shade apart; two storeys in three have a band of windows, some lit.
        static Ink Wall(float x, float y)
        {
            int storey = (int)y, panel = (int)x;
            float up = y - storey, seam = MathF.Abs(Near(y, 1));
            float v = 0.8f + 0.12f * (Hash(panel, storey, 121) - 0.5f) + 0.06f * MathF.Abs(Near(x, 0.0625f)) / 0.031f;
            v -= 0.12f * Noise(x, y, 0.12f, 1.4f, 8, 123) * (1 - up);
            var ink = Ink.Grey(v * (1 - 0.35f * Line(Near(x, 1), 0.008f)));
            if (Hash(storey, 7, 125) < 0.67f && up is > 0.34f and < 0.76f)
            {
                float pane = MathF.Abs(Near(x, 0.25f));
                float sill = MathF.Min(up - 0.34f, 0.76f - up);
                if (pane < 0.022f || sill < 0.03f)
                    ink = Ink.Grey(0.95f);
                else
                {
                    int window = (int)(x / 0.25f);
                    float lit = Hash(window, storey, 127), sheen = 0.12f * (up - 0.34f) / 0.42f;
                    ink = lit < 0.22f ? new Ink(1, 0.86f, 0.55f) : new Ink(0.26f + sheen, 0.36f + sheen, 0.47f + sheen);
                }
            }
            if (y < 0.16f)
                ink = Ink.Grey(0.6f);
            return ink.Times(1 - 0.5f * Line(seam, 0.014f));
        }

        // Metre-wide decking with raised seams, a duct run every 4 m with its flanges, and here and there a fan or a skylight.
        static Ink Roof(float x, float y)
        {
            float v = 0.8f + 0.08f * (Hash((int)x, (int)(y / 2), 131) - 0.5f) + 0.1f * (Noise(x, y, 1, 1, 8, 133) - 0.5f);
            v += 0.08f * Line(Near(y, 1) - 0.02f, 0.01f);
            v *= 1 - 0.4f * Line(Near(y, 1), 0.01f);
            var ink = Ink.Grey(v);
            float cx = Near(x - 1, 2), cy = Near(y - 1, 2);
            int kind = (int)(6 * Hash((int)(x / 2), (int)(y / 2), 135));
            float box = RoundedBox(cx, cy, 0.42f, 0.3f, 0.04f), fan = MathF.Sqrt(cx * cx + cy * cy);
            if (kind == 0 && box < 0)
                ink = MathF.Abs(Near(cx, 0.28f)) < 0.02f ? Ink.Grey(0.95f) : new Ink(0.42f, 0.55f, 0.68f);
            else if (kind == 1 && fan < 0.34f)
                ink = Ink.Grey(fan < 0.07f ? 0.9f : 0.32f + 0.3f * MathF.Abs(MathF.Sin(3 * MathF.Atan2(cy, cx))));
            if (kind == 0)
                ink = ink.Times(1 - 0.5f * Line(box, 0.02f));
            else if (kind == 1)
                ink = ink.Times(1 - 0.5f * Line(fan - 0.34f, 0.02f));
            float duct = MathF.Abs(Near(y, 4));
            if (duct < 0.2f)
                ink = Ink.Grey((0.68f + 0.3f * MathF.Sqrt(1 - duct * duct / 0.04f)) * (1 - 0.35f * Line(Near(x, 0.8f), 0.02f)));
            return ink.Times(1 - 0.45f * Line(duct - 0.215f, 0.014f));
        }

        // Girders: chords round every square metre, crossed braces between, gusset plates where they meet, the dark inside showing through.
        static Ink Truss(float x, float y)
        {
            float nx = MathF.Abs(Near(x, 1)), ny = MathF.Abs(Near(y, 1)), chord = MathF.Min(nx, ny);
            float brace = MathF.Min(MathF.Abs(Near(x + y, 1)), MathF.Abs(Near(x - y, 1))) / MathF.Sqrt(2);
            var ink = Ink.Grey(0.24f + 0.08f * Noise(x, y, 0.5f, 0.5f, 8, 141));
            if (brace < 0.045f)
                ink = Ink.Grey(0.86f - 4 * brace);
            if (chord < 0.075f)
                ink = Ink.Grey(1 - 3 * chord);
            float gusset = MathF.Max(nx, ny) - 0.14f;
            if (gusset < 0)
                ink = Ink.Grey(0.95f * (1 - 0.5f * Dot(MathF.Sqrt((nx - 0.09f) * (nx - 0.09f) + (ny - 0.09f) * (ny - 0.09f)), 0.02f)));
            return ink.Times(1 - 0.4f * Line(gusset, 0.012f));
        }

        // Triangular panes a metre a side in pale ribs, each tinted a little apart, the sky's sheen across them.
        static Ink Dome(float x, float y)
        {
            float diagonal = MathF.Abs(Near(x - y, 1)) / MathF.Sqrt(2);
            float rib = MathF.Min(MathF.Min(MathF.Abs(Near(x, 1)), MathF.Abs(Near(y, 1))), diagonal);
            float px = x - (int)x, py = y - (int)y;
            float v = 0.55f + 0.16f * (Hash((int)x + (px > py ? 16 : 0), (int)y, 151) - 0.5f) + 0.14f * (px + py) / 2;
            var ink = new Ink(0.82f * v, 1.02f * v, 1.16f * v);
            if (rib < 0.045f)
                ink = new Ink(1, 1, 0.98f).Times(1 - 3 * rib);
            return ink.Times(1 - 0.45f * Line(rib - 0.055f, 0.01f));
        }

        // ---- The parts of a ship with no armour (ADA-410) ----

        // A tank's gores, a metre round, welded between ring seams 2 m apart, every other seam a bolted flange; a pipe runs along it
        // every 4 m round, clipped down, and a gore here and there has a round inspection cover.
        static Ink Shell(float x, float y)
        {
            float seam = MathF.Abs(Near(x, 2)), weld = MathF.Abs(Near(y, 1)), pipe = MathF.Abs(Near(y - 2.5f, 4));
            int bay = (int)(x / 2), gore = (int)y;
            float v = 0.93f + 0.06f * (Hash(bay, gore, 201) - 0.5f) + 0.05f * (Noise(x, y, 0.9f, 0.06f, 8, 203) - 0.5f)
                + 0.04f * (Noise(x, y, 0.5f, 0.5f, 8, 205) - 0.5f);
            v *= 1 - 0.32f * Line(weld, 0.008f);
            v += 0.06f * Line(weld - 0.03f, 0.008f);
            if (Hash(bay, gore, 207) > 0.8f)
            {
                float dx = Near(x - 1, 2), dy = Near(y - 0.5f, 1), r = MathF.Sqrt(dx * dx + dy * dy), turn = MathF.Atan2(dy, dx) / (2 * MathF.PI);
                v *= 1 - 0.5f * Line(r - 0.27f, 0.012f);
                float bolt = MathF.Abs(Near(turn, 0.125f)) * 2 * MathF.PI * 0.21f;
                v *= 1 - 0.4f * Dot(MathF.Sqrt(bolt * bolt + (r - 0.21f) * (r - 0.21f)), 0.014f);
            }
            if (pipe < 0.075f)
            {
                v = 0.7f + 0.36f * MathF.Sqrt(1 - pipe * pipe / 0.005625f);
                v *= 1 - 0.5f * Line(MathF.Abs(Near(x - 0.5f, 1)) - 0.05f, 0.01f);
            }
            v *= 1 - 0.5f * Line(pipe - 0.088f, 0.013f);
            bool flange = MathF.Abs(Near(x, 4)) < 0.5f;
            float half = flange ? 0.1f : 0.03f;
            if (seam < half)
                v = flange ? 1 - 0.45f * Dot(MathF.Sqrt(seam * seam + MathF.Pow(Near(y - 0.125f, 0.25f), 2)), 0.018f) : 0.99f;
            // The flange stands proud and shades the skin beside it.
            v *= 1 - 0.5f * Line(seam - half - 0.012f, 0.012f);
            if (flange && seam > half)
                v *= 1 - 0.16f * MathF.Exp(-(seam - half) / 0.08f);
            return Ink.Grey(v);
        }

        // Corrugated panels 2 m square in a heavy frame, a casting at each corner; every other panel along has a pair of locking bars
        // with their handles.
        static Ink Cargo(float x, float y)
        {
            float px = MathF.Abs(Near(x, 2)), py = MathF.Abs(Near(y, 2)), edge = MathF.Min(px, py);
            float wear = 0.05f * (Noise(x, y, 0.3f, 0.8f, 8, 213) - 0.5f);
            if (px < 0.17f && py < 0.17f)
            {
                // The casting, with its slot.
                float slot = RoundedBox(px, py, 0.075f, 0.045f, 0.04f);
                return Ink.Grey((slot < 0 ? 0.22f : 0.98f) * (1 - 0.6f * Line(MathF.Max(px, py) - 0.16f, 0.01f)));
            }
            if (edge < 0.09f)
                return Ink.Grey((0.96f + wear) * (1 - 0.5f * (1 - Step(0.01f, 0.01f + Texel, edge))) * (1 - 0.55f * Line(edge - 0.085f, 0.01f)));
            float fold = MathF.Abs(Near(x, 0.25f)) / 0.125f;
            float v = 0.8f + 0.05f * (Hash((int)(x / 2), (int)(y / 2), 211) - 0.5f) + wear + (fold < 0.35f ? 0.12f : fold < 0.55f ? -0.16f : 0);
            if ((int)(x / 2) % 2 == 1)
            {
                float bar = MathF.Abs(MathF.Abs(Near(x - 1, 2)) - 0.25f), handle = RoundedBox(Near(x - 1, 2), Near(y - 0.8f, 2), 0.34f, 0.05f, 0.03f);
                if (bar < 0.04f)
                    v = 1.02f - 6 * bar;
                v *= 1 - 0.55f * Line(bar - 0.05f, 0.011f);
                if (handle < 0)
                    v = 0.98f;
                v *= 1 - 0.55f * Line(handle - 0.012f, 0.012f);
            }
            return Ink.Grey(v * (1 - 0.3f * MathF.Exp(-(edge - 0.09f) / 0.06f)));
        }

        // Quilted white blankets on a pressure hull, a metre square. Every 4 m round a deck's row of windows, most of them lit, between
        // two yellow handrails.
        static Ink Habitat(float x, float y)
        {
            float ex = MathF.Abs(Near(x, 1)), ey = MathF.Abs(Near(y, 1)), edge = MathF.Min(ex, ey);
            // Puffed up between the stitches.
            float v = 0.88f + 0.1f * Step(0, 0.35f, edge) + 0.05f * (Hash((int)x, (int)y, 221) - 0.5f) + 0.07f * (Noise(x, y, 0.16f, 0.16f, 8, 223) - 0.5f);
            v *= 1 - 0.38f * Line(edge, 0.009f);
            v *= 1 - 0.3f * Dot(MathF.Sqrt(ex * ex + ey * ey), 0.035f);
            var ink = new Ink(v, 0.985f * v, 0.95f * v);
            float row = Near(y - 1.5f, 4);
            if (MathF.Abs(row) < 0.5f)
            {
                // The window band is plain metal.
                ink = new Ink(0.8f, 0.82f, 0.85f).Times(1 - 0.5f * Line(MathF.Abs(row) - 0.49f, 0.012f));
                float pane = RoundedBox(Near(x - 0.5f, 1), row, 0.24f, 0.17f, 0.09f);
                if (pane < 0)
                {
                    float h = Hash((int)x, (int)(y / 4), 225);
                    ink = h > 0.35f ? Mix(new Ink(1, 0.8f, 0.46f), new Ink(1, 0.95f, 0.78f), Step(-0.17f, 0.17f, row)) : new Ink(0.13f, 0.17f, 0.23f);
                }
                else if (pane < 0.055f)
                    ink = Ink.Grey(1);
                ink = ink.Times((1 - 0.7f * Line(pane, 0.014f)) * (1 - 0.45f * Line(pane - 0.06f, 0.01f)));
            }
            float rail = MathF.Abs(MathF.Abs(row) - 0.66f);
            if (rail < 0.03f)
                ink = new Ink(1, 0.76f, 0.16f).Times(MathF.Abs(Near(x, 0.5f)) < 0.03f ? 0.55f : 1);
            return ink.Times(1 - 0.4f * Line(rail - 0.04f, 0.011f));
        }

        // A bar only a hand or two across takes the strip along the tile's edge, so the marks are bands across it: a bolted collar and
        // a pair of rings every metre, either way.
        static Ink Frame(float x, float y)
        {
            float cx = MathF.Abs(Near(x - 0.5f, 1)), cy = MathF.Abs(Near(y - 0.5f, 1)), collar = MathF.Min(cx, cy);
            float v = 0.84f + 0.08f * (Noise(x, y, 0.12f, 0.12f, 8, 231) - 0.5f) + 0.06f * (Hash((int)(x + 0.5f), (int)(y + 0.5f), 233) - 0.5f);
            var ink = new Ink(0.98f, 0.99f, 1);
            if (collar < 0.09f)
            {
                v = 1 - 0.5f * Dot(MathF.Sqrt(MathF.Pow(Near(x - 0.05f, 0.1f), 2) + MathF.Pow(Near(y - 0.05f, 0.1f), 2)), 0.014f);
                ink = new Ink(1, 0.93f, 0.8f);
            }
            v *= 1 - 0.55f * Line(collar - 0.1f, 0.014f);
            v *= 1 - 0.3f * Line(collar - 0.2f, 0.01f);
            return ink.Times(v);
        }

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

        /// <summary>A round spot, such as a bolt head: 1 within <paramref name="radius"/> of its middle, gone a texel further out.</summary>
        static float Dot(float distance, float radius) => 1 - Step(radius, radius + Texel, distance);

        static Ink Mix(Ink a, Ink b, float f) => new(a.R + f * (b.R - a.R), a.G + f * (b.G - a.G), a.B + f * (b.B - a.B));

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
