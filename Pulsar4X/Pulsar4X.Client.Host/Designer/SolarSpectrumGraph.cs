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
    /// What the solar designer's graph shows: a star's light at the panel, the efficiency of each layer, the current it gives
    /// and the power the panel gets from it. All from <see cref="SolarCellStack"/>, which the game runs on, so the graph cannot
    /// drift from it: the coloured areas add up to <see cref="Absorbed_Wm2"/>. No ImGui, so it is tested.
    /// </summary>
    public sealed class SolarSpectrum
    {
        /// <summary>The electrons (A/m²) that light of 1 W/m² sets free for each nm of its wavelength: e / (h c).</summary>
        const double AmperesPerWattNm = 1.602176634e-19 / (6.62607015e-34 * 2.99792458e8) * 1e-9;

        public string StarName { get; }
        public EnergySolarGenerationAtb Panel { get; }
        /// <summary>The light at the panel, W/m² for each waveform.</summary>
        public List<EMData> Light { get; }
        /// <summary>All the light, W/m².</summary>
        public double Flux_Wm2 { get; }
        /// <summary>What a square metre of the panel makes of it, W/m².</summary>
        public double Absorbed_Wm2 { get; }
        /// <summary>The temperature of the light, K, for tuning a panel to it; 0 when most of it is not a blackbody's.</summary>
        public double StarTemperature_K { get; }
        /// <summary>The wavelengths the graph covers, nm, from 0: every layer and most of the light.</summary>
        public double Max_nm { get; }
        /// <summary>The top of the light's scale, W/m² per nm.</summary>
        public double PeakLight { get; }

        public IReadOnlyList<SolarLayer> Layers => Panel.Cells.Layers;
        /// <summary>The current each layer could give on its own, A/m².</summary>
        public double[] Current_Am2 { get; }
        /// <summary>The power the panel gets from each layer, W/m².</summary>
        public double[] Power_Wm2 { get; }

        public SolarSpectrum(string starName, EnergySolarGenerationAtb panel, List<EMData> light)
        {
            StarName = starName;
            Panel = panel;
            Light = light;
            Flux_Wm2 = light.Sum(e => e.Magnitude);
            var cells = panel.Cells;
            Absorbed_Wm2 = cells.Power(light);

            var currents = Layers.Select((_, i) => cells.Current(i, light)).ToArray();
            Current_Am2 = currents.Select(c => c * AmperesPerWattNm).ToArray();
            Power_Wm2 = currents.Select((c, i) => c / Layers[i].Cutoff_nm).ToArray();

            double lightEnd = 0;
            if (light.Count > 0)
            {
                var main = light.MaxBy(e => e.Magnitude).WaveForm;
                StarTemperature_K = main.Blackbody_K;
                lightEnd = main.Blackbody_K > 0 ? main.WavelengthAverage_nm * 3.5 : main.WavelengthMax_nm;
            }
            Max_nm = Math.Max(1, Math.Max(lightEnd, Layers.Select(l => l.Cutoff_nm).DefaultIfEmpty(0).Max() * 1.1));
            PeakLight = light.Select(e => LightAt(e.WaveForm.WavelengthAverage_nm)).DefaultIfEmpty(0).Max();
        }

        /// <summary>The light at a wavelength, W/m² per nm.</summary>
        public double LightAt(double nm) => Light.Sum(e => e.Magnitude * SolarCellStack.SpectrumAt(e.WaveForm, nm));

        /// <summary>What the panel gets from a layer of the light at a wavelength, W/m² per nm: each layer gives all of its own.</summary>
        public double PowerAt(int layer, double nm) => LightAt(nm) * Panel.Cells.EfficiencyAt(layer, nm);

    }

    /// <summary>
    /// ImGui widget for <see cref="SolarSpectrum"/>, in the look of <see cref="SensorTriangleView"/>: the graph, and a bar under it
    /// for the current of each layer.
    /// </summary>
    public static class SolarSpectrumView
    {
        static readonly uint LightColour = ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 0.85f, 0.3f, 1));
        static readonly uint TextColour = ImGui.ColorConvertFloat4ToU32(new Vector4(0.85f, 0.87f, 0.9f, 1));
        static readonly uint LabelBack = ImGui.ColorConvertFloat4ToU32(new Vector4(0.06f, 0.07f, 0.09f, 0.8f));

        /// <summary>The layers' colours, top layer first. Told apart by the colour-blind too.</summary>
        static readonly Vector4[] LayerColours =
        {
            new(0x39 / 255f, 0x87 / 255f, 0xe5 / 255f, 1), new(0x19 / 255f, 0x9e / 255f, 0x70 / 255f, 1),
            new(0xd9 / 255f, 0x59 / 255f, 0x26 / 255f, 1), new(0x90 / 255f, 0x85 / 255f, 0xe9 / 255f, 1),
        };

        static uint Colour(int layer, float alpha = 1)
        {
            var colour = LayerColours[layer % LayerColours.Length];
            return ImGui.ColorConvertFloat4ToU32(colour with { W = alpha });
        }

        /// <summary>Draws the graph, <paramref name="height"/> pixels tall and as wide as the region, with its legend and bars under it.</summary>
        /// <param name="materialName">The name of a layer's material from its id.</param>
        public static void Draw(string id, SolarSpectrum spectrum, Func<string, string> materialName, float height = 220, bool compact = false)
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
            double span = spectrum.Max_nm;
            float X(double nm) => origin.X + (float)(nm / span) * width;
            float Y(double share) => floor - (float)share * (floor - top);
            Vector2 Light(double nm, double light) => new(X(nm), Y(spectrum.PeakLight > 0 ? light / spectrum.PeakLight : 0));

            // Each layer's slice, in steps of 2 pixels: the power the panel gets of it.
            // Without smooth edges, which would show as stripes where the steps meet.
            var cells = spectrum.Panel.Cells;
            var flags = draw.Flags;
            draw.Flags &= ~ImDrawListFlags.AntiAliasedFill;
            for (int i = 0; i < spectrum.Layers.Count; i++)
            {
                double from = i > 0 ? spectrum.Layers[i - 1].Cutoff_nm : 0, to = spectrum.Layers[i].Cutoff_nm;
                int slices = Math.Max(1, (int)((X(to) - X(from)) / 2));
                for (int s = 0; s < slices; s++)
                {
                    // Just inside its ends, where the next layer starts or the converter stops.
                    double a = from + (to - from) * (s + 0.001) / slices, b = from + (to - from) * (s + 0.999) / slices;
                    void Fill(Func<int, double, double> curve, uint colour)
                    {
                        // On whole pixels, so that the steps meet.
                        float left = MathF.Round(X(a)), right = MathF.Round(X(b));
                        draw.AddQuadFilled(new Vector2(left, floor), new Vector2(left, Light(a, curve(i, a)).Y),
                            new Vector2(right, Light(b, curve(i, b)).Y), new Vector2(right, floor), colour);
                    }
                    Fill(spectrum.PowerAt, Colour(i, 0.75f));
                }
            }

            draw.Flags = flags;

            // The light.
            int points = Math.Max(2, (int)(width / 2));
            var last = Light(0, 0);
            for (int i = 1; i <= points; i++)
            {
                double nm = span * i / points;
                var next = Light(nm, spectrum.LightAt(nm));
                draw.AddLine(last, next, LightColour, 2f);
                last = next;
            }

            // Each layer's lopsided triangle, on a scale of 0 to 100 %, and the steeper ramp the converter gives the top one.
            for (int i = 0; i < spectrum.Layers.Count; i++)
            {
                var (_, cutoff, _) = spectrum.Layers[i];
                double best = cells.EfficiencyAt(i, cutoff);
                var tip = new Vector2(X(cutoff), Y(best));
                draw.AddLine(new Vector2(X(0), floor), tip, Colour(i), 2f);
                draw.AddLine(tip, new Vector2(tip.X, floor), Colour(i), 2f);
                string label = $"{cutoff:0} nm";
                float labelWidth = ImGui.CalcTextSize(label).X;
                var at = new Vector2(Math.Clamp(tip.X - labelWidth / 2, origin.X + 2, origin.X + width - labelWidth - 2), tip.Y - line - 2);
                draw.AddRectFilled(at - new Vector2(2, 0), at + new Vector2(labelWidth + 2, line), LabelBack);
                draw.AddText(at, TextColour, label);
            }
            if (cells.ConverterLimit_nm > 0)
            {
                double limit = cells.ConverterLimit_nm;
                var tip = new Vector2(X(limit), Y(cells.EfficiencyAt(0, limit)));
                draw.AddLine(new Vector2(X(0), floor), tip, Colour(0), 2f);
                draw.AddLine(tip, new Vector2(tip.X, Y(cells.EfficiencyAt(0, limit + 0.001))), Colour(0), 2f);
            }

            // The scales.
            draw.AddLine(new Vector2(origin.X, floor), new Vector2(origin.X + width, floor), SensorTriangleView.FrameColour);
            draw.AddLine(new Vector2(origin.X, top), new Vector2(origin.X + width, top), SensorTriangleView.FrameColour);
            draw.AddText(new Vector2(origin.X + 4, origin.Y + 2), LightColour, $"{spectrum.PeakLight:0.##} W/m² per nm");
            string full = "100 %";
            draw.AddText(new Vector2(origin.X + width - ImGui.CalcTextSize(full).X - 4, origin.Y + 2), TextColour, full);
            double step = new[] { 100.0, 200, 500, 1000, 2000, 5000 }.FirstOrDefault(s => span / s <= 7, span);
            float lastLabelEnd = float.NegativeInfinity;
            for (double nm = 0; nm <= span; nm += step)
            {
                string label = nm > 0 ? $"{nm:0}" : "0 nm";
                float labelWidth = ImGui.CalcTextSize(label).X;
                draw.AddLine(new Vector2(X(nm), floor), new Vector2(X(nm), floor + 3), SensorTriangleView.FrameColour);
                float labelX = Math.Clamp(X(nm) - labelWidth / 2, origin.X + 2, Math.Max(origin.X + 2, origin.X + width - labelWidth - 2));
                if (labelX < lastLabelEnd + 4)
                    continue;
                draw.AddText(new Vector2(labelX, floor + 3), SensorTriangleView.FrameColour, label);
                lastLabelEnd = labelX + labelWidth;
            }

            if (hovered)
            {
                double nm = (ImGui.GetMousePos().X - origin.X) / width * span;
                int layer = Enumerable.Range(0, spectrum.Layers.Count).FirstOrDefault(i => nm <= spectrum.Layers[i].Cutoff_nm, -1);
                PlainText.Tooltip($"At {nm:0} nm: light {spectrum.LightAt(nm):0.###} W/m² per nm, "
                    + (layer < 0 ? "which no layer absorbs.\n"
                        : $"absorbed by {materialName(spectrum.Layers[layer].Material)} at {cells.EfficiencyAt(layer, nm) * 100:0.#} %, "
                          + $"power {spectrum.PowerAt(layer, nm):0.###} W/m² per nm.\n")
                    + "Yellow: the star's light, its area the whole flux.\n"
                    + "Triangles: how much of the light's energy a layer keeps. None redder than its cutoff, and less the bluer the light.\n"
                    + "Filled: the power the panel gets from each layer. Together they are its output.");
            }

            string caption = $"{spectrum.StarName}'s light at 1 AU, {spectrum.Flux_Wm2:N0} W/m². The panel makes {spectrum.Absorbed_Wm2:N0} W/m² of it"
                + (spectrum.Flux_Wm2 > 0 ? $", {spectrum.Absorbed_Wm2 / spectrum.Flux_Wm2 * 100:0.#} %." : ".");
            if (compact)
            {
                PlainText.Wrapped($"{spectrum.StarName}, 1 AU: {spectrum.Absorbed_Wm2:N0} W/m²"
                    + (spectrum.Flux_Wm2 > 0 ? $" ({spectrum.Absorbed_Wm2 / spectrum.Flux_Wm2 * 100:0.#} %)" : ""));
                if (ImGui.IsItemHovered())
                    PlainText.Tooltip(caption);
            }
            else
                PlainText.Wrapped(caption);
            DrawCurrents(spectrum, materialName, compact);
        }

        /// <summary>The legend: for each layer its colour, material, and a bar for its current.</summary>
        static void DrawCurrents(SolarSpectrum spectrum, Func<string, string> materialName, bool compact)
        {
            if (spectrum.Layers.Count == 0)
                return;
            if (!compact)
                ImGui.TextUnformatted("Current of each layer, and the power from it");
            if (!compact && ImGui.IsItemHovered())
                PlainText.Tooltip("Each layer gives its own current times the voltage of its own cutoff, and the panel's power is the sum over its layers.");
            var draw = ImGui.GetWindowDrawList();
            float line = ImGui.GetTextLineHeight();
            double most = Math.Max(spectrum.Current_Am2.Max(), 1e-9);
            float labels = spectrum.Layers.Select(l => ImGui.CalcTextSize(materialName(l.Material)).X).Max() + line * 1.4f;
            for (int i = 0; i < spectrum.Layers.Count; i++)
            {
                var at = ImGui.GetCursorScreenPos();
                float width = ImGui.GetContentRegionAvail().X;
                string value = $"{spectrum.Current_Am2[i]:0} A/m², {spectrum.Power_Wm2[i]:0} W/m²";
                string name = materialName(spectrum.Layers[i].Material);
                if (compact)
                {
                    // One short row per layer: its material and power, with the current as a thin bar underneath.
                    ImGui.Dummy(new Vector2(Math.Max(1, width), line + 3));
                    if (ImGui.IsItemHovered())
                        PlainText.Tooltip($"{name}: {value}\nEach layer gives its own current times the voltage of its own cutoff, and the panel's power is the sum over its layers.");
                    string power = $"{spectrum.Power_Wm2[i]:0} W/m²";
                    float powerWidth = ImGui.CalcTextSize(power).X;
                    float roomForName = width - line - powerWidth - 6;
                    if (ImGui.CalcTextSize(name).X > roomForName)
                    {
                        while (name.Length > 0 && ImGui.CalcTextSize(name + "...").X > roomForName)
                            name = name[..^1];
                        name += "...";
                    }
                    draw.AddRectFilled(at + new Vector2(2, line * 0.2f), at + new Vector2(2 + line * 0.6f, line * 0.8f), Colour(i));
                    draw.AddText(at + new Vector2(line, 0), TextColour, name);
                    draw.AddText(at + new Vector2(width - powerWidth, 0), TextColour, power);
                    float barLength = Math.Max(0, width - line) * (float)(spectrum.Current_Am2[i] / most);
                    draw.AddRectFilled(at + new Vector2(line, line + 1), at + new Vector2(line + Math.Max(1, barLength), line + 3), Colour(i));
                    continue;
                }
                float values = ImGui.CalcTextSize("0000 A/m², 0000 W/m²").X;
                bool under = width < labels + values + 60; // no room for a bar between them
                bool separateValue = under && line + ImGui.CalcTextSize(name).X + 6 + ImGui.CalcTextSize(value).X > width;
                ImGui.Dummy(new Vector2(width, (line + 4) * (separateValue ? 3 : under ? 2 : 1)));
                draw.AddRectFilled(at + new Vector2(2, line * 0.2f), at + new Vector2(2 + line * 0.6f, line * 0.8f), Colour(i));
                draw.AddText(at + new Vector2(line, 0), TextColour, materialName(spectrum.Layers[i].Material));
                var valueAt = at + new Vector2(width - ImGui.CalcTextSize(value).X, separateValue ? line + 4 : 0);
                draw.AddText(valueAt, TextColour, value);

                var bar = under ? at + new Vector2(line, (line + 4) * (separateValue ? 2 : 1)) : at + new Vector2(labels, 0);
                float room = under ? width - line : width - labels - values - 8;
                float length = (float)(spectrum.Current_Am2[i] / most) * room;
                draw.AddRectFilled(bar + new Vector2(0, 1), bar + new Vector2(Math.Max(1, length), line - 1), Colour(i), 2);
            }
        }
    }
}
