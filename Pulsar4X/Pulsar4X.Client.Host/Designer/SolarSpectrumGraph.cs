using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Energy;
using Pulsar4X.Sensors;

namespace Pulsar4X.Client
{
    /// <summary>
    /// What the solar designer's graph shows: a star's light at the panel, the panel's efficiency over its band, and what it
    /// makes of each wavelength. The curves are the ones <see cref="EnergyGenHotloopProcessor.AbsorbedPower"/> integrates, and
    /// the totals are its own, so the graph cannot drift from the game. Both scales are linear, so the shaded area is the
    /// power. No ImGui, so it is tested.
    /// </summary>
    public sealed class SolarSpectrum
    {
        public string StarName { get; }
        public EnergySolarGenerationAtb Panel { get; }
        /// <summary>The light at the panel, W/m² for each waveform.</summary>
        public List<EMData> Light { get; }
        /// <summary>All the light, W/m².</summary>
        public double Flux_Wm2 { get; }
        /// <summary>The light inside the panel's band, W/m²: what a square metre would make if it lost none of it.</summary>
        public double InBand_Wm2 { get; }
        /// <summary>What a square metre of the panel makes of it, W/m².</summary>
        public double Absorbed_Wm2 { get; }
        /// <summary>The wavelengths the graph covers, nm: the light and the panel's band.</summary>
        public double Min_nm { get; }
        public double Max_nm { get; }
        /// <summary>The top of the light's scale, W/m² per nm.</summary>
        public double PeakLight { get; }

        public SolarSpectrum(string starName, EnergySolarGenerationAtb panel, List<EMData> light)
        {
            StarName = starName;
            Panel = panel;
            Light = light;
            Flux_Wm2 = light.Sum(e => e.Magnitude);
            var band = panel.AbsorptionWaveformCapability;
            InBand_Wm2 = EnergyGenHotloopProcessor.AbsorbedPower(
                new EnergySolarGenerationAtb(band.WavelengthAverage_nm, band.WavelengthMax_nm - band.WavelengthMin_nm, 100, 100, 1), light);
            Absorbed_Wm2 = panel.Area_m2 > 0 ? EnergyGenHotloopProcessor.AbsorbedPower(panel, light) / panel.Area_m2 : 0;
            var bands = light.Select(e => e.WaveForm).Append(panel.AbsorptionWaveformCapability).ToList();
            Min_nm = Math.Max(0, bands.Min(b => b.WavelengthMin_nm));
            Max_nm = Math.Max(Min_nm + 1, bands.Max(b => b.WavelengthMax_nm));
            PeakLight = light.Select(e => LightAt(e.WaveForm.WavelengthAverage_nm)).DefaultIfEmpty(0).Max();
        }

        /// <summary>The light at a wavelength, W/m² per nm.</summary>
        public double LightAt(double nm) => Light.Sum(e => e.Magnitude * SensorTools.SpectrumAt(e.WaveForm, nm));

        /// <summary>What the panel makes of the light at a wavelength, W/m² per nm.</summary>
        public double AbsorbedAt(double nm) => LightAt(nm) * Panel.EfficiencyAt(nm);
    }

    /// <summary>
    /// ImGui widget for <see cref="SolarSpectrum"/>, in the look of <see cref="SensorTriangleView"/>. The panel stands on the
    /// floor as the light does, since a higher efficiency is better, where a receiver's V hangs from the top.
    /// </summary>
    public static class SolarSpectrumView
    {
        static readonly uint LightColour = ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 0.85f, 0.3f, 1));
        static readonly uint AbsorbedFill = ImGui.ColorConvertFloat4ToU32(new Vector4(0.3f, 1f, 0.3f, 0.3f));

        /// <summary>Draws the graph, <paramref name="height"/> pixels tall and as wide as the region, with its legend under it.</summary>
        public static void Draw(string id, SolarSpectrum spectrum, float height = 150)
        {
            var draw = ImGui.GetWindowDrawList();
            var origin = ImGui.GetCursorScreenPos();
            float width = Math.Max(120, ImGui.GetContentRegionAvail().X);
            ImGui.InvisibleButton(id, new Vector2(width, height));
            bool hovered = ImGui.IsItemHovered();
            draw.AddRect(origin, origin + new Vector2(width, height), SensorTriangleView.FrameColour);

            float line = ImGui.GetTextLineHeight();
            float floor = origin.Y + height - line - 4; // the wavelengths are written under it
            float top = origin.Y + line + 6;            // the scales' tops are written over it
            double span = spectrum.Max_nm - spectrum.Min_nm;
            float X(double nm) => origin.X + (float)((nm - spectrum.Min_nm) / span) * width;
            float Y(double share) => floor - (float)share * (floor - top);
            Vector2 Light(double nm) => new(X(nm), Y(spectrum.PeakLight > 0 ? spectrum.LightAt(nm) / spectrum.PeakLight : 0));
            Vector2 Absorbed(double nm) => new(X(nm), Y(spectrum.PeakLight > 0 ? spectrum.AbsorbedAt(nm) / spectrum.PeakLight : 0));

            // What is absorbed, in slices of 2 pixels. The panel's band cuts it off.
            var band = spectrum.Panel.AbsorptionWaveformCapability;
            double from = Math.Max(band.WavelengthMin_nm, spectrum.Min_nm);
            int slices = Math.Max(1, (int)((X(band.WavelengthMax_nm) - X(from)) / 2));
            var last = Absorbed(from);
            for (int i = 1; i <= slices; i++)
            {
                var next = Absorbed(from + (band.WavelengthMax_nm - from) * i / slices);
                draw.AddQuadFilled(new Vector2(last.X, floor), last, next, new Vector2(next.X, floor), AbsorbedFill);
                draw.AddLine(last, next, SensorTriangleView.SeenColour, 1.5f);
                last = next;
            }

            // The light: straight between the corners of its triangles.
            var corners = spectrum.Light.SelectMany(e => new[] { e.WaveForm.WavelengthMin_nm, e.WaveForm.WavelengthAverage_nm, e.WaveForm.WavelengthMax_nm })
                .OrderBy(nm => nm).ToList();
            for (int i = 1; i < corners.Count; i++)
                draw.AddLine(Light(corners[i - 1]), Light(corners[i]), LightColour, 2f);

            // The panel's trapezium, on a scale of 0 to 100 %.
            Vector2 Efficiency(double nm) => new(X(nm), Y(spectrum.Panel.EfficiencyAt(nm)));
            var trapezium = new[] { Efficiency(from), Efficiency(Math.Max(from, spectrum.Panel.FlatMin_nm)), Efficiency(spectrum.Panel.FlatMax_nm), Efficiency(band.WavelengthMax_nm) };
            draw.AddLine(new Vector2(trapezium[0].X, floor), trapezium[0], SensorTriangleView.SensorColour, 1.5f);
            for (int i = 1; i < trapezium.Length; i++)
                draw.AddLine(trapezium[i - 1], trapezium[i], SensorTriangleView.SensorColour, 2f);
            draw.AddLine(trapezium[^1], new Vector2(trapezium[^1].X, floor), SensorTriangleView.SensorColour, 1.5f);

            // The scales.
            draw.AddLine(new Vector2(origin.X, floor), new Vector2(origin.X + width, floor), SensorTriangleView.FrameColour);
            draw.AddLine(new Vector2(origin.X, top), new Vector2(origin.X + width, top), SensorTriangleView.FrameColour);
            draw.AddText(new Vector2(origin.X + 4, origin.Y + 2), LightColour, $"{spectrum.PeakLight:0.##} W/m² per nm");
            string full = "100 %";
            draw.AddText(new Vector2(origin.X + width - ImGui.CalcTextSize(full).X - 4, origin.Y + 2), SensorTriangleView.SensorColour, full);
            double step = new[] { 50.0, 100, 200, 500, 1000, 2000, 5000 }.FirstOrDefault(s => span / s <= 8, span);
            for (double nm = Math.Ceiling(spectrum.Min_nm / step) * step; nm <= spectrum.Max_nm; nm += step)
            {
                string label = $"{nm:0} nm";
                float labelWidth = ImGui.CalcTextSize(label).X;
                draw.AddLine(new Vector2(X(nm), floor), new Vector2(X(nm), floor + 3), SensorTriangleView.FrameColour);
                draw.AddText(new Vector2(Math.Clamp(X(nm) - labelWidth / 2, origin.X + 2, origin.X + width - labelWidth - 2), floor + 3), SensorTriangleView.FrameColour, label);
            }

            // The legend.
            void Key(uint colour, string text)
            {
                var at = ImGui.GetCursorScreenPos();
                draw.AddRectFilled(at + new Vector2(2, line * 0.25f), at + new Vector2(2 + line * 0.6f, line * 0.85f), colour);
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + line);
                ImGui.TextUnformatted(text);
            }
            Key(LightColour, $"{spectrum.StarName}'s light at 1 AU, {spectrum.Flux_Wm2:N0} W/m² (left scale)");
            Key(SensorTriangleView.SensorColour, $"Panel efficiency, best {spectrum.Panel.BestEfficiency:0.#} %, {spectrum.Panel.WorstEfficiency:0.#} % at the edges (right scale)");
            Key(LightColour, $"Of it in the panel's band: {spectrum.InBand_Wm2:N0} W/m²");
            Key(SensorTriangleView.SeenColour, $"Absorbed at 1 AU: {spectrum.Absorbed_Wm2:N0} W/m²"
                + (spectrum.Flux_Wm2 > 0 ? $", {spectrum.Absorbed_Wm2 / spectrum.Flux_Wm2 * 100:0.#} % of all the light" : "")
                + (spectrum.InBand_Wm2 > 0 ? $" and {spectrum.Absorbed_Wm2 / spectrum.InBand_Wm2 * 100:0.#} % of that in the band" : ""));

            if (hovered)
            {
                double nm = spectrum.Min_nm + (ImGui.GetMousePos().X - origin.X) / width * span;
                PlainText.Tooltip($"At {nm:0} nm: light {spectrum.LightAt(nm):0.###} W/m² per nm, efficiency {spectrum.Panel.EfficiencyAt(nm) * 100:0.#} %, "
                    + $"absorbed {spectrum.AbsorbedAt(nm):0.###} W/m² per nm.\n"
                    + "Yellow: the star's light, its area the whole flux. Blue: the share of it the panel turns into power.\n"
                    + "Green: one times the other, its area what a square metre of panel makes. Outside its band the panel makes nothing.");
            }
        }
    }
}
