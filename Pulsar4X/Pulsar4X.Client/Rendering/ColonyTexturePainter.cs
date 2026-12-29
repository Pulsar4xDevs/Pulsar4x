using System;
using System.Threading.Tasks;
using static Pulsar4X.Client.Rendering.ShipTexturePainter;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// Paints the full-size level of the colony texture atlas (<see cref="ColonyTextureAtlas"/>) with the ship painter's tools. A
    /// surface is a function from a place on it to a colour, in units of 60 texels, so a line is as crisp as on a ship. Big shapes carry
    /// the look (bays, windows, slabs); fine grain is kept faint, as repeated it is what turns to wallpaper.
    /// </summary>
    static class ColonyTexturePainter
    {
        const float Unit = ShipTextureAtlas.TexelsPerMetre;
        /// <summary>Units across a 512 tile.</summary>
        const float Half = (512 - 2 * ColonyAtlasTile.Gutter) / Unit;
        /// <summary>Sides of the round solids and of the domes (<see cref="ColonyGroundPatchBuilder"/>): their tops are that many-sided.</summary>
        const int DiscSides = ColonyGroundPatchBuilder.DiscSides, DomeSides = ColonyGroundPatchBuilder.DomeSides;

        /// <summary>Paints into <paramref name="pixels"/>, RGBA rows of <see cref="ColonyTextureAtlas.Width"/>.</summary>
        public static void Paint(byte[] pixels)
        {
            Raw(ColonyTile.White, (_, _) => Ink.Grey(1));
            Repeat(ColonyTile.Soil, Soil);
            Repeat(ColonyTile.Concrete, Concrete);
            Repeat(ColonyTile.Roof, Roof);
            Repeat(ColonyTile.SidingHigh, (x, y) => Siding(x, y, false));
            Repeat(ColonyTile.SidingLow, (x, y) => Siding(x, y, true));
            Repeat(ColonyTile.Office, Office);
            Repeat(ColonyTile.Greenhouse, Greenhouse);
            Repeat(ColonyTile.Field, Field);
            Repeat(ColonyTile.Truss, (x, y) => Truss(x * 4 / Half, y * 4 / Half));
            Repeat(ColonyTile.Solar, (x, y) => Solar(x * 8 / Half, y * 8 / Half));
            Repeat(ColonyTile.Radiator, (x, y) => Radiator(x * 8 / Half, y * 8 / Half));
            Repeat(ColonyTile.TankWall, TankWall);
            Repeat(ColonyTile.ConcreteWall, ConcreteWall);
            // Quarters: from the middle at the top left corner, mirrored past it.
            Raw(ColonyTile.DomeGlass, (x, y) => DomeGlass(MathF.Abs(x) / Half, MathF.Abs(y) / Half));
            Raw(ColonyTile.DomeShell, (x, y) => DomeShell(MathF.Abs(x) / Half, MathF.Abs(y) / Half));
            Raw(ColonyTile.TankTop, (x, y) => TankTop(MathF.Abs(x) / Half, MathF.Abs(y) / Half));
            Raw(ColonyTile.Basin, (x, y) => Basin(MathF.Abs(x) / Half, MathF.Abs(y) / Half));
            Raw(ColonyTile.StackTop, (x, y) => StackTop(MathF.Abs(x) / 3.2f, MathF.Abs(y) / 3.2f));
            Raw(ColonyTile.PadTop, PadTop);
            Raw(ColonyTile.Heap, (x, y) => Heap(2 * x / Half - 1, 2 * y / Half - 1));
            Raw(ColonyTile.Pit, (x, y) => Pit(2 * x / Half - 1, 2 * y / Half - 1));
            Raw(ColonyTile.Hvac, (x, y) => Hvac(x - 1.6f, y - 1.6f));
            Raw(ColonyTile.Fan, (x, y) => Fan(x - 1.6f, y - 1.6f));
            Raw(ColonyTile.Monitor, (x, y) => Monitor(x, y - 1.6f));
            Raw(ColonyTile.Parapet, (_, y) => Parapet(y * Unit / 64));
            Raw(ColonyTile.Cornice, (_, y) => Cornice(y * Unit / 64));
            Raw(ColonyTile.Plinth, (_, y) => Plinth(y * Unit / 64));
            Raw(ColonyTile.Margin, (_, y) => Margin(y * Unit / 64));

            void Repeat(ColonyTile tile, Func<float, float, Ink> at)
            {
                var size = ColonyTextureAtlas.Tile(tile).Inner / Unit;
                Raw(tile, (x, y) => at(Wrap(x, size.X), Wrap(y, size.Y)));
            }

            // The gutter gets what the function says there.
            void Raw(ColonyTile tile, Func<float, float, Ink> at)
            {
                var t = ColonyTextureAtlas.Tile(tile);
                Parallel.For(0, t.Height, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, j =>
                {
                    for (int i = 0; i < t.Width; i++)
                    {
                        var c = at((i + 0.5f - ColonyAtlasTile.Gutter) / Unit, (j + 0.5f - ColonyAtlasTile.Gutter) / Unit);
                        int o = 4 * ((t.Y + j) * ColonyTextureAtlas.Width + t.X + i);
                        pixels[o] = ToByte(c.R);
                        pixels[o + 1] = ToByte(c.G);
                        pixels[o + 2] = ToByte(c.B);
                        pixels[o + 3] = ToByte(c.A);
                    }
                });
            }
        }

        // ---- Ground ----

        // 0 at the edge of a square tile, 1 from a fifth of the way in: what fades with it lets the tile be turned beside itself.
        static float Inside(float x, float y, float size) => Step(0, 0.2f * size, MathF.Min(MathF.Min(x, size - x), MathF.Min(y, size - y)));

        static Ink Soil(float x, float y)
        {
            float v = 0.965f + Inside(x, y, Half) * (0.09f * (Noise(x, y, 1.9f, 1.9f, Half, 301) - 0.5f) + 0.04f * (Noise(x, y, 0.5f, 0.5f, Half, 303) - 0.5f));
            return new Ink(v, 0.995f * v, 0.98f * v);
        }

        // Slabs two units a side, a shade apart; broad weathering across them, dirt along the joints.
        static Ink Concrete(float x, float y)
        {
            float joint = MathF.Min(MathF.Abs(Near(x, 2)), MathF.Abs(Near(y, 2))), inside = Inside(x, y, 16);
            float v = 0.88f + 0.05f * (Hash((int)(x / 2), (int)(y / 2), 311) - 0.5f) + 0.012f * (Noise(x, y, 0.06f, 0.06f, 16, 313) - 0.5f);
            v += inside * (0.13f * (Noise(x, y, 4, 4, 16, 315) - 0.5f) + 0.05f * (Noise(x, y, 1.1f, 1.1f, 16, 317) - 0.5f));
            v -= 0.03f * inside * Step(0.68f, 0.9f, Noise(x, y, 1.6f, 1.6f, 16, 319)) + 0.05f * MathF.Exp(-joint / 0.14f);
            v += 0.03f * Line(joint - 0.05f, 0.012f);
            v *= 1 - 0.24f * Line(joint, 0.016f);
            return new Ink(1.01f * v, v, 0.965f * v);
        }

        // Eight rows a block with soil between, the leaves in clumps; two wheel tracks down the middle of each block.
        static Ink Field(float x, float y)
        {
            const float block = Half / 2, pitch = block / 8;
            float row = MathF.Abs(Near(y - pitch / 2, pitch)) / (pitch / 2), track = MathF.Abs(MathF.Abs(Near(y - block / 2, block)) - pitch / 2);
            float clump = Noise(x, y, 0.16f, pitch / 2, Half, 321), patch = Noise(x, y, 1.9f, 1.2f, Half, 323);
            float leaf = 1 - Step(0.42f + 0.28f * clump, 0.7f + 0.28f * clump, row);
            leaf *= Step(0.03f, 0.09f, track);
            var soil = new Ink(0.82f, 0.56f, 0.5f).Times(0.72f + 0.12f * clump);
            float v = 0.72f + 0.2f * clump + 0.16f * (patch - 0.5f) + 0.05f * (Hash((int)(y / pitch), 0, 325) - 0.5f);
            return Mix(soil, new Ink(0.98f * v + 0.05f * patch, v, 0.86f * v), leaf);
        }

        // Dumped in a cone: gullies run down from the top between lobes, with a few truck benches round it.
        static Ink Heap(float x, float y)
        {
            float r = MathF.Sqrt(x * x + y * y), turn = MathF.Atan2(y, x) / (2 * MathF.PI) + 0.5f, reach = Math.Clamp(r, 0, 1);
            float lobes = NoiseTurn(turn, 17, 331) - 0.5f, gully = NoiseTurn(turn, 71, 333) - 0.5f;
            float v = 0.86f - 0.12f * reach + reach * (0.2f * lobes + 0.13f * gully) + 0.08f * (Noise(x + 1, y + 1, 0.12f, 0.12f, 2, 335) - 0.5f);
            float bench = MathF.Abs(Near(r + 0.04f * lobes - 0.17f, 0.34f));
            v += 0.07f * Line(6 * bench, 0.07f);
            v *= 1 - 0.2f * Line(6 * (bench - 0.03f), 0.05f);
            return new Ink(v, 0.97f * v, 0.93f * v);
        }

        // Benches down to the floor, each a pale step over a dark face, and one haul road winding down them.
        static Ink Pit(float x, float y)
        {
            float r = MathF.Sqrt(x * x + y * y), turn = MathF.Atan2(y, x) / (2 * MathF.PI) + 0.5f;
            float edge = r + 0.035f * (NoiseTurn(turn, 13, 341) - 0.5f) + 0.012f * (NoiseTurn(turn, 53, 343) - 0.5f);
            const float step = 0.135f;
            float down = (0.96f - edge) / step, bench = down - MathF.Floor(down);
            float v = 1 - 0.1f * MathF.Min(MathF.Floor(down), 5);
            v *= 1 - 0.5f * (1 - Step(0.3f, 0.36f, bench));
            v += 0.12f * (Noise(x + 1, y + 1, 0.15f, 0.15f, 2, 345) - 0.5f);
            float road = 0.93f - 0.72f * turn;
            if (r < 0.2f)
                v = 0.5f + 0.1f * Noise(x + 1, y + 1, 0.1f, 0.1f, 2, 347);
            v += (0.95f - 0.35f * turn - v) * Line(4 * (r - road), 0.09f);
            return new Ink(v, 0.95f * v, 0.88f * v, 1 - Step(0.95f, 0.965f, edge));
        }

        // ---- Buildings ----

        // Two by two bays of 8 units. In each a low gable along x, its ridge half way down; rooflights in both slopes; seams down them.
        static Ink Roof(float x, float y)
        {
            float bx = Wrap(x, 8), by = Wrap(y, 8), ridge = MathF.Abs(by - 4), valley = 4 - ridge, across = MathF.Abs(Near(x, 8));
            int kind = (int)(x / 8) + 2 * (int)(y / 8);
            float v = (by < 4 ? 0.91f : 0.83f) + 0.02f * (1 - ridge / 4) + 0.035f * (Hash((int)x, by < 4 ? 0 : 1, 351 + kind) - 0.5f);
            // One bay has a few newer sheets.
            if (kind == 2 && bx is > 3 and < 5 && by > 4)
                v += 0.05f;
            v += 0.07f * (Noise(x, y, 4, 4, 16, 353) - 0.5f) - 0.04f * Noise(x, y, 0.4f, 4, 16, 355) * ridge / 4;
            float seam = MathF.Abs(Near(x, 0.5f));
            v *= 1 - 0.13f * Line(seam, 0.012f);
            v += 0.03f * Line(seam - 0.03f, 0.012f);
            v *= 1 - 0.12f * Line(ridge - 2.2f, 0.01f);
            var ink = Ink.Grey(v);

            float light = RoundedBox(Near(bx - 2, 4), ridge - 1.75f, 0.36f, 1.05f, 0.03f);
            if (light < 0)
            {
                ink = new Ink(0.56f, 0.68f, 0.78f).Times(0.95f + 0.12f * (1 - ridge / 4) + 0.05f * (Hash((int)(bx / 4), by < 4 ? 0 : 1, 357 + kind) - 0.5f));
                if (MathF.Abs(Near(ridge - 1.75f, 0.525f)) < 0.022f)
                    ink = Ink.Grey(0.9f);
            }
            ink = ink.Times(1 - 0.35f * Line(light - 0.02f, 0.02f));
            // Louvred ridge vents on one bay in four.
            if (kind == 1)
            {
                float vent = RoundedBox(Near(bx - 1, 2), ridge, 0.55f, 0.26f, 0.03f);
                if (vent < 0)
                    ink = Ink.Grey(MathF.Abs(Near(bx, 0.16f)) < 0.035f ? 0.45f : 0.88f);
                ink = ink.Times(1 - 0.4f * Line(vent - 0.02f, 0.02f));
            }
            else if (ridge < 0.12f)
                ink = Ink.Grey(0.97f);
            ink = ink.Times(1 - 0.2f * Line(ridge - 0.14f, 0.015f));
            // The bay's end: a doubled seam. The valley: a gutter with its shadow.
            if (across < 0.07f)
                ink = Ink.Grey(0.9f);
            ink = ink.Times(1 - 0.35f * Line(across - 0.085f, 0.015f));
            if (valley < 0.17f)
                ink = Ink.Grey(0.5f + 0.5f * valley);
            return ink.Times(1 + 0.12f * Line(valley - 0.2f, 0.02f) - 0.12f * MathF.Exp(-MathF.Max(0, valley - 0.2f) / 0.25f));
        }

        // Bays 2 units wide in one floor 3.2 high: ribbed sheets between pilasters under a ribbon window; on the ground doors in some.
        static Ink Siding(float x, float y, bool ground)
        {
            int bay = (int)(x / 2);
            float bx = x - 2 * bay - 1, pilaster = MathF.Abs(Near(x, 2));
            float v = 0.84f + 0.035f * (Hash(bay, ground ? 1 : 0, 361) - 0.5f) + 0.035f * (MathF.Abs(Near(x, 0.125f)) / 0.0625f - 0.5f);
            v -= 0.05f * Noise(x, y, 0.25f, 3.2f, 16, 363) * y / 3.2f;
            v *= 1 - 0.16f * Line(Near(y - 1.75f, 3.2f), 0.012f);
            var ink = Ink.Grey(v);

            float window = RoundedBox(bx, y - 0.9f, 0.78f, 0.34f, 0.02f);
            if (window < 0)
                ink = Glass(bx + 0.78f, 0.26f, (y - 0.56f) / 0.68f, bay, ground ? 1 : 0, 0.14f);
            ink = ink.Times(1 - 0.4f * Line(window - 0.025f, 0.02f));
            if (ground)
            {
                if (bay is 1 or 4)
                {
                    // A roller door in a pale frame.
                    float door = MathF.Max(MathF.Abs(bx) - 0.6f, 1.62f - y);
                    if (door < 0)
                        ink = Ink.Grey(0.6f + 0.1f * (Wrap(y, 0.16f) / 0.16f)).Times(1 - 0.25f * (1 - Step(0, 0.25f, y - 1.62f)));
                    else if (door < 0.09f)
                        ink = Ink.Grey(0.98f);
                    ink = ink.Times(1 - 0.4f * Line(door - 0.1f, 0.012f));
                }
                else if (bay == 2)
                {
                    float door = MathF.Max(MathF.Abs(bx + 0.35f) - 0.2f, 2.2f - y);
                    if (door < 0)
                        ink = Ink.Grey(0.5f);
                    ink = ink.Times(1 - 0.5f * Line(door, 0.02f));
                }
                else if (bay == 6)
                {
                    float louvre = RoundedBox(bx, y - 2.25f, 0.6f, 0.38f, 0.02f);
                    if (louvre < 0)
                        ink = Ink.Grey(0.45f + 0.3f * Wrap(y, 0.12f) / 0.12f);
                    ink = ink.Times(1 - 0.4f * Line(louvre, 0.02f));
                }
            }
            if (pilaster < 0.12f)
                ink = Ink.Grey(0.95f);
            ink = ink.Times(1 - 0.38f * Line(pilaster - 0.135f, 0.016f));
            // The floor's edge beam.
            float beam = MathF.Abs(Near(y, 3.2f));
            if (beam < 0.07f)
                ink = Ink.Grey(0.9f);
            return ink.Times(1 - 0.35f * Line(beam - 0.08f, 0.012f));
        }

        // Panes a set width apart: dark, the sky's sheen at the top, a share of them lit.
        static Ink Glass(float along, float pane, float down, int bay, int row, float lit)
        {
            if (MathF.Abs(Near(along, pane)) < 0.018f)
                return Ink.Grey(0.88f);
            float h = Hash(bay * 16 + (int)(along / pane), row, 371);
            if (h < lit)
                return new Ink(1, 0.87f, 0.6f).Times(0.92f + 0.08f * down);
            float v = 0.36f + 0.16f * (1 - down) + 0.06f * h;
            return new Ink(0.78f * v, 0.98f * v, 1.2f * v);
        }

        // Storeys a quarter of the tile high with a band of windows between columns; one bay in eight is a blank stair core.
        static Ink Office(float x, float y)
        {
            const float storey = Half / 4;
            int bay = (int)(x / 2), floor = (int)(y / storey);
            float bx = x - 2 * bay, fy = y - floor * storey, column = MathF.Abs(Near(x, 2)), slab = MathF.Abs(Near(y, storey));
            float v = 0.88f + 0.03f * (Hash(bay, floor, 381) - 0.5f) - 0.04f * Noise(x, y, 0.3f, storey, 16, 383);
            var ink = Ink.Grey(v);
            if (bay == 5)
                ink = Ink.Grey((v - 0.05f) * (1 - 0.2f * Line(Near(bx, 0.5f), 0.01f)));
            else
            {
                float window = MathF.Max(MathF.Abs(bx - 1) - 0.86f, MathF.Abs(fy - 0.88f) - 0.44f);
                if (window < 0)
                    ink = Glass(bx - 0.14f, 0.344f, (fy - 0.44f) / 0.88f, bay, floor, 0.17f);
                // The sill's light edge and the lintel's shadow.
                ink = ink.Times(1 - 0.35f * Line(window - 0.012f, 0.014f));
                if (window < 0 && fy < 0.56f)
                    ink = ink.Times(0.7f);
            }
            if (column < 0.085f)
                ink = Ink.Grey(0.95f);
            ink = ink.Times(1 - 0.25f * Line(column - 0.098f, 0.013f));
            return ink.Times(1 - 0.3f * Line(slab, 0.018f));
        }

        // Shuttered panels in a 4 by 4 grid, a tie hole near each corner, stains down from the top.
        static Ink ConcreteWall(float x, float y)
        {
            const float panel = Half / 4;
            float joint = MathF.Min(MathF.Abs(Near(x, panel)), MathF.Abs(Near(y, panel)));
            float v = 0.88f + 0.05f * (Hash((int)(x / panel), (int)(y / panel), 391) - 0.5f) - 0.07f * Noise(x, y, 0.3f, Half / 2, Half, 393) + 0.05f * (Noise(x, y, 1.2f, 1.2f, Half, 395) - 0.5f);
            float tx = MathF.Abs(Near(x, panel)) - 0.4f, ty = MathF.Abs(Near(y, panel)) - 0.4f;
            v *= 1 - 0.3f * Dot(MathF.Sqrt(tx * tx + ty * ty), 0.025f);
            v *= 1 - 0.28f * Line(joint, 0.016f);
            return new Ink(1.01f * v, v, 0.97f * v);
        }

        // ---- Round things ----

        // Welded plates, each course half a plate round from the last.
        static Ink TankWall(float x, float y)
        {
            const float plate = Half / 8, course = Half / 4;
            int row = (int)(y / course);
            float weld = MathF.Abs(Near(x + row % 2 * plate / 2, plate)), ring = MathF.Abs(Near(y, course));
            float v = 0.91f + 0.025f * (Hash((int)(Wrap(x + row % 2 * plate / 2, Half) / plate), row, 401) - 0.5f) - 0.05f * Noise(x, y, 0.25f, Half, Half, 403);
            v *= 1 - 0.13f * Line(weld, 0.012f);
            v += 0.05f * Line(ring - 0.045f, 0.015f);
            return Ink.Grey(v * (1 - 0.24f * Line(ring, 0.022f)));
        }

        /// <summary>How far out (<paramref name="x"/>, <paramref name="y"/>) is in a polygon of <paramref name="sides"/> with a corner on x: 1 on its edge.</summary>
        static float Out(float x, float y, int sides)
        {
            float half = MathF.PI / sides, turn = MathF.Atan2(y, x);
            return MathF.Sqrt(x * x + y * y) * MathF.Cos(Near(turn - half, 2 * half)) / MathF.Cos(half);
        }

        // A low cone of plates in 20 gores with three ring welds, a railed kerb, a hatch in the middle and four vents.
        static Ink TankTop(float x, float y)
        {
            float r = MathF.Sqrt(x * x + y * y), turn = MathF.Atan2(y, x), edge = Out(x, y, DiscSides);
            const float gore = MathF.PI / 10;
            float rib = MathF.Abs(Near(turn, gore)) * r * Half;
            float v = 0.92f - 0.06f * r + 0.025f * (Hash((int)(turn / gore), (int)(r * 3), 411) - 0.5f);
            if (r > 0.12f)
                v *= 1 - 0.14f * Line(rib, 0.014f);
            foreach (float ring in stackalloc float[] { 0.33f, 0.66f })
                v *= 1 - 0.14f * Line((edge - ring) * Half, 0.016f);
            float hatch = r - 0.09f;
            if (hatch < 0)
                v = 0.98f;
            v *= 1 - 0.4f * Line(hatch * Half, 0.025f);
            v *= 1 - 0.25f * Line((r - 0.05f) * Half, 0.015f);
            float vx = x - 0.36f, vy = y - 0.36f, vent = MathF.Sqrt(vx * vx + vy * vy) - 0.028f;
            if (vent < 0)
                v = 0.55f;
            v *= 1 - 0.35f * Line((vent - 0.008f) * Half, 0.03f);
            if (edge > 0.965f)
                v = 1;
            v *= 1 - 0.4f * Line((edge - 0.955f) * Half, 0.035f);
            return Ink.Grey(v * (1 - 0.1f * Step(0.85f, 0.95f, edge) * (edge < 0.95f ? 1 : 0)));
        }

        // Triangular panes between ribs from the crown and rings round it; twice as many outside the third ring. A pale ring beam at the foot.
        static Ink DomeGlass(float x, float y)
        {
            const float ringStep = 1 / 8f;
            float r = MathF.Sqrt(x * x + y * y), turn = MathF.Atan2(y, x), edge = Out(x, y, DomeSides);
            int ring = (int)(edge / ringStep), gores = ring < 3 ? DomeSides : 2 * DomeSides;
            float gore = 2 * MathF.PI / gores, along = turn / gore, s = along - MathF.Floor(along), t = edge / ringStep - ring;
            float width = gore * r, brace = ((int)along + ring) % 2 == 0 ? s - t : s + t - 1;
            bool braced = ring > 0;
            float v = 0.58f + 0.1f * (Hash((int)along + (brace > 0 && braced ? 64 : 0), ring, 421) - 0.5f) + 0.12f * (1 - r);
            var ink = new Ink(0.78f * v, 1.02f * v, 1.1f * v);
            float rib = MathF.Min(s, 1 - s) * width, hoop = MathF.Min(t, 1 - t) * ringStep;
            float bar = MathF.Min(rib, hoop) * Half;
            if (braced)
                bar = MathF.Min(bar, 0.012f + MathF.Abs(brace) * width * ringStep / MathF.Sqrt(width * width + ringStep * ringStep) * Half);
            ink = Mix(ink, new Ink(0.97f, 0.98f, 0.97f), Line(bar, 0.024f));
            ink = ink.Times(1 - 0.18f * Line(bar - 0.045f, 0.012f));
            if (edge > 0.955f)
                ink = Ink.Grey(0.96f);
            return ink.Times(1 - 0.45f * Line((edge - 0.945f) * Half, 0.03f));
        }

        // Smooth cast segments: 28 faint seams, three rings, streaks down from the crown.
        static Ink DomeShell(float x, float y)
        {
            float r = MathF.Sqrt(x * x + y * y), turn = MathF.Atan2(y, x), edge = Out(x, y, DomeSides);
            const float gore = MathF.PI / DomeSides;
            float v = 0.94f - 0.05f * r + 0.02f * (Hash((int)(turn / gore), 0, 431) - 0.5f) - 0.06f * r * Noise(turn, 0, 0.07f, 1, MathF.PI / 2, 433);
            if (r > 0.16f)
                v *= 1 - 0.12f * Line(MathF.Abs(Near(turn, gore)) * r * Half, 0.014f);
            foreach (float ring in stackalloc float[] { 0.16f, 0.45f, 0.75f })
            {
                float d = (edge - ring) * Half;
                v = v * (1 - 0.2f * Line(d, 0.02f)) + 0.04f * Line(d - 0.05f, 0.02f);
            }
            if (edge > 0.955f)
                v = 0.98f;
            return Ink.Grey(v * (1 - 0.35f * Line((edge - 0.945f) * Half, 0.03f)));
        }

        // Water inside a walkway, an overflow weir near the rim, a bridge right across to the drive in the middle.
        static Ink Basin(float x, float y)
        {
            float r = MathF.Sqrt(x * x + y * y), edge = Out(x, y, DiscSides);
            float v = 0.62f - 0.1f * (1 - r) + 0.05f * MathF.Sin(38 * r + 2 * MathF.Sin(3 * MathF.Atan2(y, x)));
            var ink = new Ink(0.6f * v, 0.95f * v, 1.05f * v);
            if (MathF.Abs(edge - 0.79f) < 0.018f)
                ink = Ink.Grey(0.86f);
            ink = ink.Times(1 - 0.3f * Line((edge - 0.765f) * Half, 0.02f));
            if (y < 0.035f)
                ink = Ink.Grey(MathF.Abs(Near(x, 0.05f)) < 0.004f ? 0.72f : 0.9f);
            ink = ink.Times(1 - 0.45f * Line((y - 0.042f) * Half, 0.03f));
            if (r < 0.085f)
                ink = Ink.Grey(0.97f);
            ink = ink.Times(1 - 0.4f * Line((r - 0.09f) * Half, 0.03f));
            if (edge > 0.88f)
                ink = Ink.Grey(edge > 0.965f ? 1 : 0.86f);
            return ink.Times((1 - 0.45f * Line((edge - 0.875f) * Half, 0.03f)) * (1 - 0.25f * Line((edge - 0.96f) * Half, 0.02f)));
        }

        // A thick rim round the dark.
        static Ink StackTop(float x, float y)
        {
            float edge = Out(x, y, DiscSides);
            float v = edge > 0.84f ? 0.95f : 0.12f + 0.5f * Step(0.5f, 0.84f, edge);
            return Ink.Grey(v * (1 - 0.4f * Line((edge - 0.835f) * 3.2f, 0.03f)));
        }

        // A landing pad once across, 16 units: burnt round the middle with soot thrown outward, two painted rings, a cross of touchdown
        // marks and a hazard-striped rim.
        static Ink PadTop(float x, float y)
        {
            float dx = (x - 8) / 8, dy = (y - 8) / 8, r = MathF.Sqrt(dx * dx + dy * dy), edge = Out(dx, dy, DiscSides);
            float turn = MathF.Atan2(dy, dx) / (2 * MathF.PI) + 0.5f;
            var ink = Concrete(x, y);
            var white = new Ink(0.98f, 0.98f, 0.95f);
            var yellow = new Ink(1, 0.76f, 0.16f);
            float worn = 0.72f + 0.28f * Step(0.3f, 0.6f, Noise(Wrap(x, 16), Wrap(y, 16), 0.3f, 0.3f, 16, 441));
            ink = Mix(ink, white, worn * Line(8 * (r - 0.74f), 0.16f));
            ink = Mix(ink, yellow, worn * Line(8 * (r - 0.4f), 0.13f));
            if (r is > 0.5f and < 0.64f)
                ink = Mix(ink, white, worn * Line(8 * MathF.Min(MathF.Abs(dx), MathF.Abs(dy)), 0.12f));
            if (edge > 0.92f)
                ink = Mix(yellow, new Ink(0.16f, 0.16f, 0.17f), Step(-0.05f, 0.05f, MathF.Abs(Near(turn * 60, 1)) - 0.25f)).Times(0.8f + 0.2f * worn);
            ink = ink.Times(1 - 0.5f * Line(8 * (edge - 0.915f), 0.04f));
            float reach = 0.4f + 0.36f * NoiseTurn(turn, 29, 443);
            float soot = 0.85f * (1 - Step(0.06f, 0.32f, r)) + 0.5f * NoiseTurn(turn, 61, 445) * (1 - Step(0.2f, reach, r));
            return ink.Times(1 - Math.Clamp(soot, 0, 0.88f));
        }

        // ---- Glasshouses and girders ----

        // Four spans down the tile, each a gable of glass over beds of plants, framed every bay and guttered between.
        static Ink Greenhouse(float x, float y)
        {
            const float bay = Half / 4;
            int span = (int)(y / bay), column = (int)(x / bay);
            float sy = y - span * bay, ridge = MathF.Abs(sy - bay / 2), gutter = bay / 2 - ridge, frame = MathF.Abs(Near(x, bay));
            float v = (sy < bay / 2 ? 0.8f : 0.66f) + 0.06f * (Hash(column, 2 * span + (sy < bay / 2 ? 0 : 1), 451) - 0.5f);
            var ink = new Ink(0.8f * v, 1.02f * v, 0.98f * v);
            // The beds show through: rows along the span, each crop its own green.
            float bed = Step(0.25f, 0.6f, MathF.Abs(Near(ridge, 0.3f)) / 0.15f), leaves = Noise(x, y, 0.13f, 0.1f, Half, 453);
            float crop = Hash(column, span, 455);
            ink = Mix(ink, new Ink(0.3f + 0.22f * crop, 0.62f + 0.1f * crop, 0.26f).Times(0.7f + 0.5f * leaves), 0.62f * bed);
            ink = Mix(ink, Ink.Grey(0.9f), 0.55f * Line(Near(x, bay / 5), 0.008f));
            if (frame < 0.035f || ridge < 0.035f)
                ink = Ink.Grey(0.98f);
            if (gutter < 0.06f)
                ink = Ink.Grey(0.88f);
            return ink.Times((1 - 0.35f * Line(gutter - 0.075f, 0.015f)) * (1 - 0.2f * Line(ridge - 0.05f, 0.012f)));
        }

        // Girders: chords round every bay, crossed braces between, gusset plates where they meet, the dark inside showing through.
        static Ink Truss(float x, float y)
        {
            float nx = MathF.Abs(Near(x, 1)), ny = MathF.Abs(Near(y, 1)), chord = MathF.Min(nx, ny);
            float brace = MathF.Min(MathF.Abs(Near(x + y, 1)), MathF.Abs(Near(x - y, 1))) / MathF.Sqrt(2);
            var ink = Ink.Grey(0.3f);
            if (brace < 0.045f)
                ink = Ink.Grey(0.86f - 4 * brace);
            if (chord < 0.075f)
                ink = Ink.Grey(1 - 3 * chord);
            float gusset = MathF.Max(nx, ny) - 0.14f;
            if (gusset < 0)
                ink = Ink.Grey(0.95f);
            return ink.Times(1 - 0.4f * Line(gusset, 0.012f));
        }

        // ---- Laid over (alpha) ----

        static readonly Ink Clear = new(0, 0, 0, 0);

        // The shadow a low thing throws right round its foot; distance out from it, units.
        static Ink Shadow(float d, float reach, float strength) => new(0, 0, 0, strength * (1 - Step(0, reach, d)));

        static Ink Hvac(float x, float y)
        {
            float box = RoundedBox(x, y, 1.25f, 0.85f, 0.05f);
            if (box > 0)
                return Shadow(box, 0.3f, 0.5f);
            // Two fans on top, an access panel's louvres beside them.
            float fx = MathF.Abs(x + 0.35f) - 0.42f, r = MathF.Sqrt(fx * fx + y * y);
            var ink = Ink.Grey(0.95f);
            if (r < 0.34f)
                ink = Ink.Grey(r < 0.07f ? 0.85f : 0.26f + 0.2f * MathF.Abs(MathF.Sin(3 * MathF.Atan2(y, fx))));
            ink = ink.Times(1 - 0.35f * Line(r - 0.36f, 0.025f));
            float louvre = RoundedBox(x - 0.87f, y, 0.24f, 0.6f, 0.02f);
            if (louvre < 0)
                ink = Ink.Grey(0.45f + 0.4f * Wrap(y, 0.15f) / 0.15f);
            return ink.Times(1 - 0.4f * Line(box + 0.05f, 0.02f));
        }

        static Ink Fan(float x, float y)
        {
            float r = MathF.Sqrt(x * x + y * y);
            if (r > 1)
                return Shadow(r - 1, 0.4f, 0.5f);
            float v = r > 0.78f ? 0.96f : r < 0.16f ? 0.85f : 0.24f + 0.24f * MathF.Abs(MathF.Sin(2.5f * MathF.Atan2(y, x)));
            return Ink.Grey(v * (1 - 0.4f * Line(r - 0.76f, 0.03f)));
        }

        // Two bays of a raised glazed ridge: glass in both slopes, a frame every 0.8, kerbs along its foot.
        static Ink Monitor(float x, float y)
        {
            float out_ = MathF.Abs(y);
            if (out_ > 1.15f)
                return Shadow(out_ - 1.15f, 0.4f, 0.45f);
            float v = y < 0 ? 0.92f : 0.74f, frame = MathF.Abs(Near(x, 0.8f));
            var ink = new Ink(0.62f, 0.78f, 0.9f).Times(v);
            if (out_ < 0.06f || out_ > 1 || frame < 0.05f)
                ink = Ink.Grey(y < 0 ? 0.98f : 0.86f);
            return ink.Times(1 - 0.35f * Line(out_ - 0.98f, 0.02f));
        }

        // Pale coping on the edge, a dark inner face, its shadow on the roof.
        static Ink Parapet(float d) => d < 0.4f ? Ink.Grey(0.98f) : d < 0.5f ? Ink.Grey(0.5f) : Shadow(d - 0.5f, 0.5f, 0.4f);

        static Ink Cornice(float d) => d < 0.45f ? Ink.Grey(0.98f) : d < 0.55f ? Ink.Grey(0.55f) : Shadow(d - 0.55f, 0.45f, 0.4f);

        static Ink Plinth(float d) => d < 0.12f ? Clear : d < 0.24f ? Ink.Grey(0.85f) : Ink.Grey(0.58f - 0.08f * d);

        // A plot's bare earth headland, into the first row.
        static Ink Margin(float d)
        {
            float v = 0.86f - 0.2f * Line(d - 0.5f, 0.06f);
            return new Ink(v, 0.66f * v, 0.6f * v, 1 - Step(0.72f, 0.98f, d));
        }
    }
}
