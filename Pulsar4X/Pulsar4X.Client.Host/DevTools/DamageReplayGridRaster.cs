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

        /// <summary>
        /// The keyframe's pixels, <see cref="ReplayKeyframe.Columns"/> × <see cref="ReplayKeyframe.Rows"/>, row 0 first (the
        /// <see cref="Rect2d.Y"/> row). Cells missing from short arrays are empty; a missing integrity counts as whole.
        /// </summary>
        public static uint[] Rasterize(ReplayKeyframe keyframe, IReadOnlyList<DamageReplayMaterial>? materials)
        {
            if (keyframe.Columns <= 0 || keyframe.Rows <= 0)
                return Array.Empty<uint>();
            var pixels = new uint[keyframe.Columns * keyframe.Rows];
            var mats = keyframe.CellMaterial ?? Array.Empty<byte>();
            var integrity = keyframe.CellIntegrity ?? Array.Empty<float>();
            for (int i = 0; i < pixels.Length; i++)
            {
                byte m = i < mats.Length ? mats[i] : EmptyCell;
                pixels[i] = Pixel(m, i < integrity.Length ? integrity[i] : 1f, materials);
            }
            return pixels;
        }

        public static uint Pack(byte r, byte g, byte b, byte a) => ((uint)r << 24) | ((uint)g << 16) | ((uint)b << 8) | a;

        /// <summary>The keyframes in time order (stable for equal times); empty for none.</summary>
        public static IReadOnlyList<ReplayKeyframe> Ordered(IReadOnlyList<ReplayKeyframe>? keyframes)
            => keyframes == null ? Array.Empty<ReplayKeyframe>() : keyframes.OrderBy(k => k.TimeS).ToList();

        /// <summary>The index of the last of <paramref name="ordered"/> at or before <paramref name="timeS"/>; 0 when it is before them all.</summary>
        public static int StepAtTime(IReadOnlyList<ReplayKeyframe> ordered, double timeS)
        {
            int step = 0;
            for (int i = 0; i < ordered.Count; i++)
            {
                if (ordered[i].TimeS > timeS)
                    break;
                step = i;
            }
            return step;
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
