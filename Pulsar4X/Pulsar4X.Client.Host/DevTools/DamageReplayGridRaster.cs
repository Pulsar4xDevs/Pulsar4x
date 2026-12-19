using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Client
{
    /// <summary>
    /// Turns a <see cref="ReplayKeyframe"/> cell grid into pixels for the Hit Replay viewer, and picks keyframes for playback.
    /// Pure: no ImGui or SDL here.
    /// <para>
    /// Rows: cells are row-major, row 0 is the row at <see cref="Rect2d.Y"/> (the starboard edge)
    /// and column 0 the one at <see cref="Rect2d.X"/> (aft). <see cref="Rasterize"/> keeps that order, so pixel row 0 is the
    /// starboard row; the viewer turns the view half a turn (nose left, port down) with its UVs, so starboard is up.
    /// </para>
    /// <para>
    /// Materials: a cell's byte indexes the scene's materials (<see cref="DamageReplayScene.Materials"/>, in
    /// <see cref="ShipScene.Materials"/> order); <see cref="EmptyCell"/> is empty. A key containing "plasma" or "molten" is hot,
    /// one containing "debris" is debris, an "armor:" key is armour; otherwise the material's contents decide. Anything else
    /// (no contents, an index past the list) gets a stable hashed colour.
    /// </para>
    /// </summary>
    public static class DamageReplayGridRaster
    {
        /// <summary>The cell material byte for an empty cell.</summary>
        public const byte EmptyCell = 255;

        public enum CellKind
        {
            Empty,
            Armor,
            Structure,
            Machinery,
            Fuel,
            Coolant,
            Explosive,
            CrewCargo,
            Hot,
            Debris,
            Unknown,
        }

        public static CellKind KindOf(byte material, IReadOnlyList<DamageReplayMaterial>? materials)
        {
            if (material == EmptyCell)
                return CellKind.Empty;
            if (materials == null || material >= materials.Count)
                return CellKind.Unknown;
            var m = materials[material];
            string key = m.Key ?? "";
            if (key.Contains("plasma", StringComparison.OrdinalIgnoreCase) || key.Contains("molten", StringComparison.OrdinalIgnoreCase))
                return CellKind.Hot;
            if (key.Contains("debris", StringComparison.OrdinalIgnoreCase))
                return CellKind.Debris;
            if (key.StartsWith(DamageMaterials.ArmorKeyPrefix, StringComparison.Ordinal))
                return CellKind.Armor;
            return m.Contents switch
            {
                BlockContents.Armor => CellKind.Armor,
                BlockContents.Structure or BlockContents.Solid or BlockContents.Empty => CellKind.Structure,
                BlockContents.Machinery or BlockContents.Electronics => CellKind.Machinery,
                BlockContents.Fuel => CellKind.Fuel,
                BlockContents.Coolant => CellKind.Coolant,
                BlockContents.Explosive => CellKind.Explosive,
                BlockContents.Crew or BlockContents.Cargo => CellKind.CrewCargo,
                _ => CellKind.Unknown,
            };
        }

        /// <summary>The undamaged colour of a cell, 0..255 per channel. Empty is black (and transparent in <see cref="Pixel"/>).</summary>
        public static (byte R, byte G, byte B) BaseColour(byte material, IReadOnlyList<DamageReplayMaterial>? materials)
        {
            return KindOf(material, materials) switch
            {
                CellKind.Empty => (0, 0, 0),
                CellKind.Armor => (150, 165, 190),
                CellKind.Structure => (105, 105, 115),
                CellKind.Machinery => (60, 150, 230),
                CellKind.Fuel => (225, 190, 40),
                CellKind.Coolant => (60, 215, 200),
                CellKind.Explosive => (235, 70, 50),
                CellKind.CrewCargo => (80, 200, 90),
                CellKind.Hot => (255, 150, 40),
                CellKind.Debris => (190, 140, 100),
                _ => HashedColour(materials != null && material < materials.Count ? materials[material].Key ?? "" : "#" + material),
            };
        }

        /// <summary>
        /// One cell as a packed RGBA8888 pixel (R in the high byte, as SDL's RGBA8888 reads it). Empty is fully transparent.
        /// Integrity (0..1) darkens and fades the cell: full colour at 1, a quarter brightness and half alpha at 0.
        /// </summary>
        public static uint Pixel(byte material, float integrity, IReadOnlyList<DamageReplayMaterial>? materials)
        {
            if (material == EmptyCell)
                return 0;
            float i = float.IsNaN(integrity) ? 1f : Math.Clamp(integrity, 0f, 1f);
            var (r, g, b) = BaseColour(material, materials);
            float light = 0.25f + 0.75f * i;
            float alpha = 0.5f + 0.5f * i;
            return Pack((byte)(r * light), (byte)(g * light), (byte)(b * light), (byte)(255 * alpha));
        }

        /// <summary>How the grid is drawn.</summary>
        public enum GridView
        {
            /// <summary>
            /// The SandSim workbench's Game view: solids in their material colour (darkened by lost integrity), liquids a little
            /// lighter, gas shaded by <see cref="GasColourMode"/>. Uses the keyframe's phase, gas and colour layers when the engine
            /// sends them; without them every filled cell is a solid in the scene material's colour.
            /// </summary>
            Game,
            /// <summary>The scene materials by kind (armour, machinery, fuel...), damaged cells darker and fainter.</summary>
            Kinds,
        }

        /// <summary>How the Game view colours gas cells (the workbench's gas colour options).</summary>
        public enum GasColourMode
        {
            /// <summary>The material's hue at full brightness; its opacity over the background follows the amount of gas.</summary>
            MaterialAlpha,
            /// <summary>The material's hue; its brightness follows the amount of gas.</summary>
            Brightness,
            /// <summary>The pressure heat ramp, a little translucent; the material is ignored.</summary>
            Heat,
        }

        /// <summary>The lowest opacity (Material alpha) or brightness (Brightness) of the faintest gas, so thin gas stays visible.</summary>
        public const double GasFloor = 0.15;

        /// <summary>
        /// The keyframe's pixels, <see cref="ReplayKeyframe.Columns"/> × <see cref="ReplayKeyframe.Rows"/>, row 0 first (the
        /// <see cref="Rect2d.Y"/> row). Cells missing from short arrays are empty; a missing integrity counts as whole.
        /// Game view with Material alpha gas unless asked otherwise.
        /// </summary>
        public static uint[] Rasterize(ReplayKeyframe keyframe, IReadOnlyList<DamageReplayMaterial>? materials,
            GridView view = GridView.Game, GasColourMode gas = GasColourMode.MaterialAlpha)
        {
            if (keyframe.Columns <= 0 || keyframe.Rows <= 0)
                return Array.Empty<uint>();
            var pixels = new uint[keyframe.Columns * keyframe.Rows];
            var mats = keyframe.CellMaterial ?? Array.Empty<byte>();
            var integrity = keyframe.CellIntegrity ?? Array.Empty<float>();
            var phases = keyframe.CellPhase ?? Array.Empty<byte>();
            var amounts = keyframe.CellGas ?? Array.Empty<float>();
            var colours = keyframe.CellColour ?? Array.Empty<uint>();
            for (int i = 0; i < pixels.Length; i++)
            {
                byte m = i < mats.Length ? mats[i] : EmptyCell;
                float health = i < integrity.Length ? integrity[i] : 1f;
                pixels[i] = view == GridView.Kinds
                    ? Pixel(m, health, materials)
                    : GamePixel(m, health, materials, gas,
                        i < phases.Length ? (ReplayCellPhase)phases[i] : null,
                        i < amounts.Length ? amounts[i] : 0f,
                        i < colours.Length ? colours[i] : 0u);
            }
            return pixels;
        }

        /// <summary>True when any keyframe carries phase or gas layers, i.e. the gas colour options can change the picture.</summary>
        public static bool HasGasData(IReadOnlyList<ReplayKeyframe>? keyframes)
            => keyframes != null && keyframes.Any(k => k.CellPhase is { Length: > 0 } || k.CellGas is { Length: > 0 });

        /// <summary>
        /// One cell in the Game view. <paramref name="phase"/> null (not sent) means solid when the cell has a material, else vacuum.
        /// <paramref name="colour"/> 0xRRGGBB is the engine's own colour (0: the scene material's <see cref="BaseColour"/>).
        /// Vacuum is transparent; solids and liquids are opaque; gas is translucent in Material alpha and Heat.
        /// </summary>
        public static uint GamePixel(byte material, float integrity, IReadOnlyList<DamageReplayMaterial>? materials, GasColourMode gas,
            ReplayCellPhase? phase, float gasAmount, uint colour)
        {
            var ph = phase ?? (material == EmptyCell ? ReplayCellPhase.Vacuum : ReplayCellPhase.Solid);
            if (ph == ReplayCellPhase.Vacuum || ph > ReplayCellPhase.Gas)
                return 0;
            (byte R, byte G, byte B) c = colour != 0
                ? ((byte)(colour >> 16), (byte)(colour >> 8), (byte)colour)
                : material == EmptyCell ? ((byte)160, (byte)160, (byte)160) : BaseColour(material, materials);
            switch (ph)
            {
                case ReplayCellPhase.Solid:
                {
                    float i = float.IsNaN(integrity) ? 1f : Math.Clamp(integrity, 0f, 1f);
                    float light = 0.25f + 0.75f * i;
                    return Pack((byte)(c.R * light), (byte)(c.G * light), (byte)(c.B * light), 255);
                }
                case ReplayCellPhase.Liquid:
                {
                    var l = Mix(c, (255, 255, 255), 0.25);
                    return Pack(l.R, l.G, l.B, 255);
                }
                default:
                {
                    double t = float.IsFinite(gasAmount) ? Math.Clamp(gasAmount, 0, 1) : 0;
                    switch (gas)
                    {
                        case GasColourMode.Brightness:
                        {
                            var hue = FullBrightness(c);
                            double v = GasFloor + (1 - GasFloor) * t;
                            return Pack((byte)Math.Round(hue.R * v), (byte)Math.Round(hue.G * v), (byte)Math.Round(hue.B * v), 255);
                        }
                        case GasColourMode.Heat:
                        {
                            var h = HeatRamp(0.12 + 0.88 * t);
                            return Pack(h.R, h.G, h.B, (byte)Math.Round(255 * 0.8));
                        }
                        default:
                        {
                            var hue = FullBrightness(c);
                            return Pack(hue.R, hue.G, hue.B, (byte)Math.Round(255 * (GasFloor + (1 - GasFloor) * t)));
                        }
                    }
                }
            }
        }

        /// <summary>The colour scaled so its brightest channel is 255 (same hue, full HSV value). Black becomes grey.</summary>
        public static (byte R, byte G, byte B) FullBrightness((byte R, byte G, byte B) c)
        {
            int max = Math.Max(c.R, Math.Max(c.G, c.B));
            if (max == 0)
                return (160, 160, 160);
            double k = 255.0 / max;
            return ((byte)Math.Round(c.R * k), (byte)Math.Round(c.G * k), (byte)Math.Round(c.B * k));
        }

        static readonly (double T, byte R, byte G, byte B)[] HeatStops =
        {
            (0.00, 0, 0, 4), (0.15, 40, 11, 84), (0.35, 120, 28, 109), (0.55, 196, 60, 78),
            (0.75, 245, 125, 21), (0.90, 250, 200, 50), (1.00, 252, 255, 164),
        };

        /// <summary>The workbench's pressure heat ramp at 0..1.</summary>
        public static (byte R, byte G, byte B) HeatRamp(double t)
        {
            if (!(t > HeatStops[0].T))
                return (HeatStops[0].R, HeatStops[0].G, HeatStops[0].B);
            for (int i = 1; i < HeatStops.Length; i++)
            {
                if (t <= HeatStops[i].T)
                {
                    var a = HeatStops[i - 1];
                    var b = HeatStops[i];
                    double f = (t - a.T) / (b.T - a.T);
                    return ((byte)(a.R + (b.R - a.R) * f), (byte)(a.G + (b.G - a.G) * f), (byte)(a.B + (b.B - a.B) * f));
                }
            }
            var last = HeatStops[^1];
            return (last.R, last.G, last.B);
        }

        static (byte R, byte G, byte B) Mix((byte R, byte G, byte B) a, (byte R, byte G, byte B) b, double t)
            => ((byte)Math.Round(a.R + (b.R - a.R) * t), (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));

        public static uint Pack(byte r, byte g, byte b, byte a) => ((uint)r << 24) | ((uint)g << 16) | ((uint)b << 8) | a;

        /// <summary>The keyframes in time order (stable for equal times); empty for none.</summary>
        public static IReadOnlyList<ReplayKeyframe> Ordered(IReadOnlyList<ReplayKeyframe>? keyframes)
            => keyframes == null ? Array.Empty<ReplayKeyframe>() : keyframes.OrderBy(k => k.TimeS).ToList();

        /// <summary>Real seconds a whole keyframe replay takes to play by default: slow motion, as in the SandSim workbench's videos.</summary>
        public const double DefaultPlaySeconds = 6;

        /// <summary>
        /// The fractional keyframe index at <paramref name="timeS"/> in <paramref name="ordered"/>: the last keyframe at or before
        /// it, plus how far it is towards the next by time. 0 before them all, the last index after them all.
        /// </summary>
        public static double StepAt(IReadOnlyList<ReplayKeyframe> ordered, double timeS)
        {
            if (ordered.Count == 0 || !double.IsFinite(timeS) || timeS <= ordered[0].TimeS)
                return 0;
            int i = 0;
            while (i + 1 < ordered.Count && ordered[i + 1].TimeS <= timeS)
                i++;
            if (i + 1 >= ordered.Count)
                return ordered.Count - 1;
            double gap = ordered[i + 1].TimeS - ordered[i].TimeS;
            return gap > 0 ? i + (timeS - ordered[i].TimeS) / gap : i;
        }

        /// <summary>The sim time at fractional keyframe <paramref name="step"/>: the keyframes' times, linear between them.</summary>
        public static double TimeAt(IReadOnlyList<ReplayKeyframe> ordered, double step)
        {
            if (ordered.Count == 0)
                return 0;
            double s = Math.Clamp(double.IsFinite(step) ? step : 0, 0, ordered.Count - 1);
            int i = Math.Min((int)s, Math.Max(0, ordered.Count - 2));
            if (i + 1 >= ordered.Count)
                return ordered[i].TimeS;
            return ordered[i].TimeS + (ordered[i + 1].TimeS - ordered[i].TimeS) * (s - i);
        }

        /// <summary>
        /// The part of <paramref name="track"/> between <paramref name="fromS"/> and <paramref name="toS"/> (ship frame, metres),
        /// oldest first: the recorded points in between, with both ends interpolated. Empty when the track does not overlap that
        /// time, so a body shows only while it is recorded and its trail runs out after.
        /// </summary>
        public static List<Vec2d> TrackTrail(ReplayTrack track, double fromS, double toS)
        {
            var path = new List<Vec2d>();
            var times = track.TimesS;
            var points = track.PositionsM;
            int n = Math.Min(times.Count, points.Count);
            if (n == 0 || !(toS >= times[0]) || !(fromS <= times[n - 1]))
                return path;
            Vec2d at(double t)
            {
                if (n == 1 || t <= times[0])
                    return new Vec2d(points[0].X, points[0].Y);
                for (int i = 1; i < n; i++)
                {
                    if (t > times[i])
                        continue;
                    double gap = times[i] - times[i - 1];
                    double f = gap > 0 ? (t - times[i - 1]) / gap : 1;
                    return new Vec2d(points[i - 1].X + (points[i].X - points[i - 1].X) * f, points[i - 1].Y + (points[i].Y - points[i - 1].Y) * f);
                }
                return new Vec2d(points[n - 1].X, points[n - 1].Y);
            }
            double from = Math.Max(fromS, times[0]), to = Math.Min(toS, times[n - 1]);
            path.Add(at(from));
            for (int i = 0; i < n; i++)
                if (times[i] > from && times[i] < to)
                    path.Add(new Vec2d(points[i].X, points[i].Y));
            path.Add(at(to));
            return path;
        }

        /// <summary>A stable colour for a key: FNV-1a hash to a hue (not string.GetHashCode, which changes every run).</summary>
        static (byte R, byte G, byte B) HashedColour(string key)
        {
            uint hash = 2166136261;
            foreach (char c in key)
                hash = (hash ^ c) * 16777619;
            float hue = hash % 360 / 60f;
            float x = 1 - Math.Abs(hue % 2 - 1);
            var (r, g, b) = (int)hue switch
            {
                0 => (1f, x, 0f),
                1 => (x, 1f, 0f),
                2 => (0f, 1f, x),
                3 => (0f, x, 1f),
                4 => (x, 0f, 1f),
                _ => (1f, 0f, x),
            };
            // Saturation 0.55, value 0.85.
            return (Channel(r), Channel(g), Channel(b));
            static byte Channel(float c) => (byte)(255 * 0.85f * (1 - 0.55f * (1 - c)));
        }
    }
}
