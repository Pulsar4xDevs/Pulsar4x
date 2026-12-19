using System;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Colonies.Impact;

namespace Pulsar4X.Client
{
    /// <summary>
    /// The cross-section of an impact (<see cref="CraterSection"/>: DamageSim3D's body scene 3, a vertical cut through the impact point
    /// along the rock's path): the crater's layers, the ejecta, the water, the fireball and the blast dome, at true scale, with a legend,
    /// the crater's numbers and the cell under the mouse. A picture only: the damage is the colony model's.
    /// </summary>
    public partial class DamageReplayWindow
    {
        static readonly (CraterSectionCell Cell, string Name, Vector4 Colour)[] SectionKey =
        {
            (CraterSectionCell.Air, "air", new Vector4(0.07f, 0.09f, 0.14f, 1)),
            (CraterSectionCell.Fireball, "fireball", new Vector4(1.00f, 0.58f, 0.12f, 1)),
            (CraterSectionCell.Blast, "blast (24 kPa)", new Vector4(0.24f, 0.20f, 0.24f, 1)),
            (CraterSectionCell.Water, "water", new Vector4(0.12f, 0.32f, 0.66f, 1)),
            (CraterSectionCell.Ejecta, "ejecta", new Vector4(0.72f, 0.56f, 0.34f, 1)),
            (CraterSectionCell.Fallback, "fallback breccia", new Vector4(0.56f, 0.46f, 0.38f, 1)),
            (CraterSectionCell.Melt, "impact melt", new Vector4(0.88f, 0.22f, 0.10f, 1)),
            (CraterSectionCell.Fractured, "fractured rock", new Vector4(0.46f, 0.43f, 0.42f, 1)),
            (CraterSectionCell.Bedrock, "bedrock", new Vector4(0.31f, 0.30f, 0.30f, 1)),
            (CraterSectionCell.Regolith, "regolith", new Vector4(0.60f, 0.50f, 0.36f, 1)),
        };

        static string Metres(double m) => Math.Abs(m) >= 10_000 ? FormattableString.Invariant($"{m / 1000:0.#} km")
            : Math.Abs(m) >= 1000 ? FormattableString.Invariant($"{m / 1000:0.00} km") : FormattableString.Invariant($"{m:0.#} m");

        void DisplayCraterSection(CraterSection s)
        {
            ImGui.TextWrapped(FormattableString.Invariant(
                $"Cross-section along the rock's path (+x towards {s.BearingDeg:0} degrees, downrange): {s.EnergyMt:G3} Mt at the ground. ")
                + $"{(s.IsComplex ? "Complex" : "Simple")} crater {Metres(s.FinalDiameterM)} across and {Metres(s.FinalDepthM)} deep "
                + $"(transient {Metres(s.TransientDiameterM)}), rim {Metres(s.RimHeightM)}, "
                + $"{(s.IsComplex ? "fallback" : "breccia lens")} {Metres(s.FallbackThicknessM)}, melt {s.MeltVolumeM3:G3} m³, ejecta {s.EjectaMassKg:G3} kg"
                + (s.WaterDepthM > 0 ? $"; under {Metres(s.WaterDepthM)} of water, the rock reaches the floor at {s.RockImpactSpeedMs / 1000:0.##} km/s (drawn with the transient water cavity and rim wave)" : "")
                + (s.RegolithM > 0 ? $"; regolith {Metres(s.RegolithM)}" : "")
                + (s.WaterTransientDiameterM > 0 ? $". Water cavity {Metres(s.WaterTransientDiameterM)} across and {Metres(s.WaterTransientDepthM)} deep"
                    + (s.WaterCavityReachesSeaFloor ? " (reaches the sea floor)" : "")
                    + $", rim wave up to {Metres(s.RimWaveAmplitudeM)} at {Metres(s.RimWavePeakRadiusM)}"
                    + (s.CollapseWaveAmplitudeM > 0 ? $", collapse wave up to {Metres(s.CollapseWaveAmplitudeM)}" : "") : "") + ".");
            if (s.Invalid.Length > 0)
                ImGui.TextColored(new Vector4(1, 0.7f, 0.3f, 1), "Outside DamageSim3D's fitted range: " + s.Invalid);
            ImGui.TextDisabled("DamageSim3D body scene 3 (closed form, Collins et al. 2005): a picture of the crater; the damage is the colony model's.");
            for (int i = 0; i < SectionKey.Length; i++)
            {
                // On one line while it fits.
                if (i > 0)
                    ImGui.SameLine();
                if (i > 0 && ImGui.GetContentRegionAvail().X < 24 + ImGui.CalcTextSize(SectionKey[i].Name).X)
                    ImGui.NewLine();
                ImGui.ColorButton("##key" + i, SectionKey[i].Colour, ImGuiColorEditFlags.NoTooltip | ImGuiColorEditFlags.NoBorder, new Vector2(12, 12));
                ImGui.SameLine();
                ImGui.TextUnformatted(SectionKey[i].Name);
            }

            var avail = ImGui.GetContentRegionAvail();
            var size = new Vector2(avail.X, Math.Max(200, avail.Y - 4));
            var origin = ImGui.GetCursorScreenPos();
            ImGui.InvisibleButton("##craterSection", size);
            bool hovered = ImGui.IsItemHovered();
            _lastCanvasSize = size;
            var draw = ImGui.GetWindowDrawList();
            draw.AddRectFilled(origin, origin + size, ImGui.GetColorU32(new Vector4(0.04f, 0.04f, 0.05f, 1)));
            draw.PushClipRect(origin, origin + size, true);
            DrawCraterSection(draw, s, origin, size, hovered);
            draw.PopClipRect();
        }

        void DrawCraterSection(ImDrawListPtr draw, CraterSection s, Vector2 origin, Vector2 size, bool hovered)
        {

            // True scale: the cut fitted into the canvas.
            double spanX = s.XMaxM - s.XMinM, spanZ = s.ZMaxM - s.ZMinM;
            if (!(spanX > 0) || !(spanZ > 0))
                return;
            double k = Math.Min((size.X - 20) / spanX, (size.Y - 40) / spanZ);
            var topLeft = origin + new Vector2((float)((size.X - spanX * k) / 2), (float)((size.Y - 20 - spanZ * k) / 2));
            Vector2 P(double x, double z) => topLeft + new Vector2((float)((x - s.XMinM) * k), (float)((s.ZMaxM - z) * k));
            float cw = (float)(s.CellWidthM * k), ch = (float)(s.CellHeightM * k);

            draw.PushClipRect(topLeft, topLeft + new Vector2((float)(spanX * k), (float)(spanZ * k)), true);
            // Each row in runs of one kind.
            var colours = new uint[SectionKey.Length];
            for (int i = 0; i < SectionKey.Length; i++)
                colours[(int)SectionKey[i].Cell] = ImGui.GetColorU32(SectionKey[i].Colour);
            for (int row = 0; row < s.Rows; row++)
            {
                int start = 0;
                for (int c = 1; c <= s.Columns; c++)
                {
                    if (c < s.Columns && s.At(c, row) == s.At(start, row))
                        continue;
                    var a = topLeft + new Vector2(start * cw, row * ch);
                    draw.AddRectFilled(a, a + new Vector2((c - start) * cw + 0.5f, ch + 0.5f), colours[(int)s.At(start, row)]);
                    start = c;
                }
            }

            // The ground line, the original ground, the fireball's edge and the blast's reach on the ground.
            uint line = ImGui.GetColorU32(new Vector4(0.95f, 0.92f, 0.85f, 1));
            for (int c = 1; c < s.SurfaceM.Length; c++)
                draw.AddLine(P(s.XMinM + (c - 0.5) * s.CellWidthM, s.SurfaceM[c - 1]), P(s.XMinM + (c + 0.5) * s.CellWidthM, s.SurfaceM[c]), line, 1.5f);
            draw.AddLine(P(s.XMinM, 0), P(s.XMaxM, 0), ImGui.GetColorU32(new Vector4(1, 1, 1, 0.25f)), 1);
            if (s.FireballRadiusM > 0)
                draw.AddCircle(P(s.FireballCentreXM, s.FireballCentreZM), (float)(s.FireballRadiusM * k), ImGui.GetColorU32(new Vector4(1, 0.85f, 0.4f, 0.9f)), 64, 1.5f);
            uint blast = ImGui.GetColorU32(new Vector4(0.9f, 0.6f, 0.9f, 1));
            foreach (double x in new[] { s.BlastReachPlusXM, -s.BlastReachMinusXM })
                if (double.IsFinite(x) && x >= s.XMinM && x <= s.XMaxM)
                    draw.AddLine(P(x, 0), P(x, 0.04 * spanZ), blast, 2);
            draw.AddLine(P(0, s.ZMaxM), P(0, s.ZMinM), ImGui.GetColorU32(new Vector4(1, 1, 1, 0.12f)), 1);

            draw.PopClipRect();

            // A scale bar of a round length about a fifth of the cut.
            double bar = Math.Pow(10, Math.Floor(Math.Log10(spanX / 5)));
            if (spanX / 5 / bar >= 5) bar *= 5;
            else if (spanX / 5 / bar >= 2) bar *= 2;
            var b0 = new Vector2(topLeft.X, (float)(topLeft.Y + spanZ * k + 12));
            draw.AddLine(b0, b0 + new Vector2((float)(bar * k), 0), line, 2);
            draw.AddText(b0 + new Vector2((float)(bar * k) + 6, -7), line, Metres(bar));
            draw.AddText(new Vector2((float)(topLeft.X + spanX * k) - 150, b0.Y - 7), line, FormattableString.Invariant($"downrange ({s.BearingDeg:0} deg) ->"));

            if (hovered)
            {
                var m = ImGui.GetMousePos() - topLeft;
                int col = (int)Math.Floor(m.X / cw), row = (int)Math.Floor(m.Y / ch);
                if (col >= 0 && col < s.Columns && row >= 0 && row < s.Rows)
                {
                    var cell = s.At(col, row);
                    string name = Array.Find(SectionKey, e => e.Cell == cell).Name;
                    ImGui.SetTooltip($"{name}\nx {Metres(s.XMinM + (col + 0.5) * s.CellWidthM)} from ground zero, z {Metres(s.ZMaxM - (row + 0.5) * s.CellHeightM)}");
                }
            }
        }
    }
}
