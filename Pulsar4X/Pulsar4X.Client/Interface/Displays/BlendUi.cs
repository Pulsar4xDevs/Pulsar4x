using System;
using System.Collections.Generic;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;
using Stringify = Pulsar4X.Api.Stringify;

namespace Pulsar4X.Client
{
    /// <summary>
    /// Drawing for blended goods (industry-water slice 3): a composition bar, the warehouse badge (hover for the
    /// breakdown, click to pin it open) and the breakdown table. Colours follow the entry id, so the same constituent or
    /// origin has the same colour in every bar.
    /// </summary>
    public static class BlendUi
    {
        static readonly Vector4[] Palette =
        {
            new(0.55f, 0.65f, 0.80f, 1f), // steel blue
            new(0.85f, 0.70f, 0.35f, 1f), // gold
            new(0.35f, 0.75f, 0.45f, 1f), // green
            new(0.85f, 0.85f, 0.88f, 1f), // light grey
            new(0.85f, 0.50f, 0.30f, 1f), // copper
            new(0.65f, 0.55f, 0.45f, 1f), // brown
            new(0.40f, 0.65f, 0.95f, 1f), // sky
            new(0.70f, 0.45f, 0.85f, 1f), // purple
            new(0.85f, 0.40f, 0.55f, 1f), // rose
            new(0.35f, 0.80f, 0.85f, 1f), // cyan
        };
        static readonly Vector4 OtherColor = new(0.40f, 0.42f, 0.46f, 1f);

        /// <summary>Badges the player has clicked open, by holder and cargo id.</summary>
        static readonly HashSet<string> Pinned = new();

        /// <summary>Unformatted text in a colour (ImGui's Text* calls read the text as a printf format, and blends print "%").</summary>
        public static void Colored(Vector4 color, string text)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, color);
            ImGui.TextUnformatted(text);
            ImGui.PopStyleColor();
        }

        /// <summary>Unformatted text in the disabled colour.</summary>
        public static void Dim(string text) => Colored(ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled], text);

        /// <summary>The colour of one blend entry: stable per id, grey for Other.</summary>
        public static Vector4 ColorOf(string id)
        {
            if (id == BlendMath.Other)
                return OtherColor;
            uint hash = 2166136261;
            foreach (char c in id)
                hash = (hash ^ c) * 16777619;
            return Palette[hash % (uint)Palette.Length];
        }

        /// <summary>A horizontal composition bar at the cursor.</summary>
        public static void Bar(IReadOnlyList<BlendShareView> shares, float width, float height = 8f)
        {
            var draw = ImGui.GetWindowDrawList();
            var start = ImGui.GetCursorScreenPos();
            float x = start.X;
            foreach (var share in shares)
            {
                float w = (float)(share.Share * width);
                if (w <= 0)
                    continue;
                draw.AddRectFilled(new Vector2(x, start.Y), new Vector2(x + w, start.Y + height), ImGui.ColorConvertFloat4ToU32(ColorOf(share.Id)));
                x += w;
            }
            ImGui.Dummy(new Vector2(width, height));
        }

        /// <summary>"52% Iron, 22% Stainless" for the first <paramref name="count"/> entries.</summary>
        public static string TopShares(IReadOnlyList<BlendShareView> shares, int count = 2)
        {
            var parts = new List<string>();
            for (int i = 0; i < shares.Count && i < count; i++)
                parts.Add($"{shares[i].Share * 100:0}% {shares[i].Name}");
            return string.Join(", ", parts);
        }

        /// <summary>
        /// The one-line badge on a stock row, cut to <paramref name="width"/> when given: hover shows the breakdown; a click
        /// pins it open under the row. It is a button of its own, so it can sit on a clickable table row.
        /// </summary>
        public static void Badge(string key, BlendView blend, float width = 0)
        {
            bool pinned = Pinned.Contains(key);
            var text = Kit.Measure(blend.Badge, Kit.SmallPx);
            float w = text.X + 16f;
            if (width > 0)
                w = Math.Clamp(w, 20f, Math.Max(20f, width));
            var p = ImGui.GetCursorScreenPos();
            bool clicked = ImGui.InvisibleButton("##blend-" + key, new Vector2(w, text.Y));
            bool hovered = ImGui.IsItemHovered();
            var color = pinned || hovered ? Kit.Text : Kit.Muted;
            Kit.DrawGlyph(ImGui.GetWindowDrawList(), pinned ? Kit.Glyph.Down : Kit.Glyph.ChevronRight, p + new Vector2(5f, text.Y * 0.5f), 9f, Kit.U32(color));
            Kit.TextFit(p + new Vector2(16f, 0), blend.Badge, w - 16f, color, Kit.SmallPx);
            if (hovered && !pinned)
            {
                ImGui.BeginTooltip();
                Breakdown(blend);
                Dim("Click to pin open.");
                ImGui.EndTooltip();
            }
            if (clicked && !Pinned.Remove(key))
                Pinned.Add(key);
        }

        /// <summary>Pins a badge open (dev autotest; a click does the same).</summary>
        public static void Pin(string key) => Pinned.Add(key);

        /// <summary>True when the badge for <paramref name="key"/> is pinned open.</summary>
        public static bool IsPinned(string key) => Pinned.Contains(key);

        /// <summary>The full breakdown: heading, bar, one row per entry, and the grade line.</summary>
        public static void Breakdown(BlendView blend)
        {
            double totalKg = blend.Units * blend.MassPerUnitKg;
            ImGui.TextUnformatted($"{blend.Name} — {Stringify.Mass(totalKg)}");
            string value = blend.CargoId switch
            {
                BlendMath.ScrapId => $"~{blend.MeltPerUnit:0.###} cr/u melt",
                BlendMath.LuxuryId => $"~{blend.ValuePerUnit:0.##} cr/u here",
                _ => blend.DistinctTypes > 1 ? $"+{blend.VarietyBonus:0.#} morale" : "",
            };
            if (value != "")
            {
                ImGui.SameLine();
                Colored(Styles.GoodColor, value);
            }
            Bar(blend.Shares, 320f, 10f);
            if (ImGui.BeginTable("##blend-breakdown", 4, ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.RowBg))
            {
                ImGui.TableSetupColumn(blend.CargoId == BlendMath.ScrapId ? "Constituent" : "Origin", ImGuiTableColumnFlags.WidthFixed, 160f);
                ImGui.TableSetupColumn("Share", ImGuiTableColumnFlags.WidthFixed, 44f);
                ImGui.TableSetupColumn("Mass", ImGuiTableColumnFlags.WidthFixed, 64f);
                ImGui.TableSetupColumn(blend.CargoId == BlendMath.LuxuryId ? "Value cr/u" : blend.CargoId == BlendMath.ScrapId ? "Price cr/kg" : "", ImGuiTableColumnFlags.WidthFixed, 72f);
                ImGui.TableHeadersRow();
                foreach (var share in blend.Shares)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.ColorButton("##c" + share.Id, ColorOf(share.Id), ImGuiColorEditFlags.NoTooltip, new Vector2(10, 10));
                    ImGui.SameLine();
                    ImGui.TextUnformatted(share.Name);
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted($"{share.Share * 100:0}%");
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(Stringify.Mass(share.Share * totalKg));
                    ImGui.TableNextColumn();
                    if (blend.CargoId != BlendMath.FoodId && share.PricePerKg > 0)
                        ImGui.TextUnformatted(share.PricePerKg.ToString("0.###"));
                }
                ImGui.EndTable();
            }
            Dim($"Grade: {blend.Grade}. Loading takes a proportional slice of this mix.");
        }
    }
}
