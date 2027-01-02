using System;
using System.Collections.Generic;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;

namespace Pulsar4X.Client
{
    /// <summary>
    /// The geometry of Jon's triangle model on a log-log plot (docs/plans/sensor-rework.md, "A player-facing triangle
    /// view"): x is log wavelength, y log flux. Signals are triangles standing on the floor; the receiver is an
    /// upside-down V hanging from the top, its point at the best sensitivity over its ideal wavelength and its arms
    /// reaching the worst sensitivity at the band's edges. What pokes above the V is picked up. No ImGui, so it is tested.
    /// </summary>
    public sealed class SensorTriangleLayout
    {
        public double MinLogWave { get; }
        public double MaxLogWave { get; }
        public double MinLogFlux { get; }
        public double MaxLogFlux { get; }

        public SensorTriangleLayout(SensorV? sensor, IReadOnlyList<SpectrumTriangle> signals)
        {
            double minW = double.MaxValue, maxW = double.MinValue, minF = double.MaxValue, maxF = double.MinValue;
            void Wave(double nm)
            {
                if (!(nm > 0)) return;
                minW = Math.Min(minW, nm);
                maxW = Math.Max(maxW, nm);
            }
            void Flux(double f)
            {
                if (!(f > 0)) return;
                minF = Math.Min(minF, f);
                maxF = Math.Max(maxF, f);
            }
            if (sensor != null)
            {
                Wave(sensor.Min_nm); Wave(sensor.Max_nm);
                Flux(sensor.Best_Wm2); Flux(sensor.Worst_Wm2);
            }
            foreach (var s in signals)
            {
                if (s.StarCurve_K <= 0)
                {
                    Wave(Math.Max(s.Min_nm, 0.01)); Wave(s.Max_nm);
                }
                Flux(s.Magnitude);
            }
            if (minF > maxF) { minF = 1e-15; maxF = 1e-10; }
            // Star curves reach out to where they fall below the floor (or the cap), so the tail shows.
            double floorFlux = Math.Pow(10, Math.Log10(minF) - 1);
            foreach (var s in signals)
            {
                if (s.StarCurve_K > 0)
                {
                    var (from, to) = StarCurve.Extent_nm(s, floorFlux);
                    Wave(from); Wave(to);
                }
            }
            if (minW > maxW) { minW = 100; maxW = 1e5; }
            MinLogWave = Math.Log10(minW) - 0.1;
            MaxLogWave = Math.Log10(maxW) + 0.1;
            MinLogFlux = Math.Log10(minF) - 1;
            MaxLogFlux = Math.Log10(maxF) + 1;
        }

        /// <summary>0..1 across, for a wavelength.</summary>
        public double X(double nm) => (Math.Log10(Math.Max(nm, 1e-6)) - MinLogWave) / (MaxLogWave - MinLogWave);

        /// <summary>0..1 up, for a flux (0 at the floor).</summary>
        public double Y(double flux) => flux > 0 ? Math.Clamp((Math.Log10(flux) - MinLogFlux) / (MaxLogFlux - MinLogFlux), 0, 1) : 0;

        /// <summary>
        /// The signal whose triangle is under (<paramref name="x"/> across, <paramref name="y"/> up, both 0..1), or -1. Of several,
        /// the one with the lowest top there, so a small triangle inside a big one can still be pointed at.
        /// </summary>
        public int SignalAt(IReadOnlyList<SpectrumTriangle> signals, double x, double y)
        {
            int found = -1;
            double lowest = double.MaxValue;
            for (int i = 0; i < signals.Count; i++)
            {
                var s = signals[i];
                if (s.StarCurve_K > 0)
                {
                    double nmAt = Math.Pow(10, MinLogWave + x * (MaxLogWave - MinLogWave));
                    double curveTop = Y(StarCurve.HeightAt(s, nmAt));
                    if (y > curveTop || curveTop >= lowest)
                        continue;
                    lowest = curveTop;
                    found = i;
                    continue;
                }
                double left = X(Math.Max(s.Min_nm, 0.01)), peak = X(s.Peak_nm), right = X(s.Max_nm);
                if (x < left || x > right)
                    continue;
                double share = x <= peak ? (peak > left ? (x - left) / (peak - left) : 1) : (right > peak ? (right - x) / (right - peak) : 1);
                double top = Y(s.Magnitude) * share;
                if (y > top || top >= lowest)
                    continue;
                lowest = top;
                found = i;
            }
            return found;
        }

        /// <summary>The receiver's threshold at <paramref name="nm"/>: best at the ideal wavelength, rising linearly to worst at the edges; infinite outside.</summary>
        public static double Threshold(SensorV sensor, double nm)
        {
            if (nm < sensor.Min_nm || nm > sensor.Max_nm)
                return double.PositiveInfinity;
            double half = (sensor.Max_nm - sensor.Min_nm) / 2;
            double off = half > 0 ? Math.Clamp(Math.Abs(nm - sensor.Ideal_nm) / half, 0, 1) : 0;
            return sensor.Best_Wm2 + (sensor.Worst_Wm2 - sensor.Best_Wm2) * off;
        }
    }

    /// <summary>
    /// ImGui widget for <see cref="SensorTriangleLayout"/>: in the sensor designer (the receiver's V over the previewed
    /// star's reflected light and the reference targets) and on a contact's panel (its spectrum against the faction's
    /// best sensor).
    /// </summary>
    public static class SensorTriangleView
    {
        public static readonly uint FrameColour = ImGui.ColorConvertFloat4ToU32(new Vector4(0.5f, 0.5f, 0.5f, 1));
        public static readonly uint SensorColour = ImGui.ColorConvertFloat4ToU32(new Vector4(0.3f, 0.8f, 1f, 1));
        public static readonly uint SeenColour = ImGui.ColorConvertFloat4ToU32(new Vector4(0.3f, 1f, 0.3f, 1));
        static readonly uint UnseenColour = ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 0.6f, 0.2f, 1));
        static readonly uint HighlightColour = ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 1f, 0.75f, 1));
        static readonly uint HighlightFill = ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 1f, 0.75f, 0.28f));

        /// <summary>
        /// Draws the plot, <paramref name="height"/> pixels tall and as wide as the region; <paramref name="names"/> label the signals
        /// in their tooltips. The triangle under the mouse, or else the one named <paramref name="highlight"/>, is filled and
        /// labelled. Returns the name of the one under the mouse, or null.
        /// </summary>
        public static string? Draw(string id, SensorV? sensor, IReadOnlyList<SpectrumTriangle> signals, IReadOnlyList<string>? names = null, float height = 140,
            string? highlight = null)
        {
            var layout = new SensorTriangleLayout(sensor, signals);
            var draw = ImGui.GetWindowDrawList();
            var origin = ImGui.GetCursorScreenPos();
            float width = Math.Max(120, ImGui.GetContentRegionAvail().X);
            var size = new Vector2(width, height);
            ImGui.InvisibleButton(id, size);
            bool hovered = ImGui.IsItemHovered();
            draw.AddRect(origin, origin + size, FrameColour);

            Vector2 P(double nm, double flux) => new(origin.X + (float)(layout.X(nm) * width), origin.Y + height - (float)(layout.Y(flux) * height));
            Vector2 Floor(double nm) => new(origin.X + (float)(layout.X(nm) * width), origin.Y + height);
            Vector2 Top(double nm) => new(origin.X + (float)(layout.X(nm) * width), origin.Y);

            var mouse = ImGui.GetMousePos() - origin;
            int pointed = hovered ? layout.SignalAt(signals, mouse.X / width, 1 - mouse.Y / height) : -1;
            string? NameOf(int i) => names != null && i >= 0 && i < names.Count ? names[i] : null;

            for (int i = 0; i < signals.Count; i++)
            {
                var s = signals[i];
                if (s.StarCurve_K > 0)
                {
                    bool lit = pointed >= 0 ? i == pointed : highlight != null && NameOf(i) == highlight;
                    bool seenCurve = sensor != null && s.Magnitude > SensorTriangleLayout.Threshold(sensor, Math.Clamp(s.Peak_nm, sensor.Min_nm, sensor.Max_nm));
                    uint colour = lit ? HighlightColour : seenCurve ? SeenColour : UnseenColour;
                    var (from, to) = StarCurve.Extent_nm(s, Math.Pow(10, layout.MinLogFlux));
                    // Stop at the plot edge if the curve is still above the floor there.
                    from = Math.Max(from, Math.Pow(10, layout.MinLogWave));
                    to = Math.Min(to, Math.Pow(10, layout.MaxLogWave));
                    int steps = Math.Max(16, (int)(width / 3));
                    double logFrom = Math.Log10(from), logTo = Math.Log10(to);
                    var points = new Vector2[steps + 1];
                    for (int k = 0; k <= steps; k++)
                    {
                        double nm = Math.Pow(10, logFrom + (logTo - logFrom) * k / steps);
                        points[k] = P(nm, StarCurve.HeightAt(s, nm));
                    }
                    if (lit)
                    {
                        for (int k = 0; k < steps; k++)
                            draw.AddQuadFilled(Floor(Math.Pow(10, logFrom + (logTo - logFrom) * k / steps)), points[k], points[k + 1],
                                Floor(Math.Pow(10, logFrom + (logTo - logFrom) * (k + 1) / steps)), HighlightFill);
                    }
                    draw.AddPolyline(ref points[0], points.Length, colour, ImDrawFlags.None, lit ? 3.5f : 1.5f);
                    if (lit && NameOf(i) is { } curveLabel)
                    {
                        double peakNm = StarCurve.Peak_nm(s.StarCurve_K);
                        var top = P(peakNm, StarCurve.HeightAt(s, peakNm));
                        var labelSize = ImGui.CalcTextSize(curveLabel);
                        draw.AddText(new Vector2(Math.Clamp(top.X - labelSize.X / 2, origin.X + 4, Math.Max(origin.X + 4, origin.X + width - labelSize.X - 4)),
                            Math.Max(origin.Y + 2, top.Y - labelSize.Y - 4)), HighlightColour, curveLabel);
                    }
                    continue;
                }
                if (pointed >= 0 ? i == pointed : highlight != null && NameOf(i) == highlight)
                {
                    var peak = P(s.Peak_nm, s.Magnitude);
                    draw.AddTriangleFilled(Floor(Math.Max(s.Min_nm, 0.01)), peak, Floor(s.Max_nm), HighlightFill);
                    draw.AddTriangle(Floor(Math.Max(s.Min_nm, 0.01)), peak, Floor(s.Max_nm), HighlightColour, 3.5f);
                    if (NameOf(i) is { } label)
                    {
                        var labelSize = ImGui.CalcTextSize(label);
                        draw.AddText(new Vector2(Math.Clamp(peak.X - labelSize.X / 2, origin.X + 4, Math.Max(origin.X + 4, origin.X + width - labelSize.X - 4)),
                            Math.Max(origin.Y + 2, peak.Y - labelSize.Y - 4)), HighlightColour, label);
                    }
                    continue;
                }
                bool seen = sensor != null && s.Magnitude > SensorTriangleLayout.Threshold(sensor, Math.Clamp(s.Peak_nm, sensor.Min_nm, sensor.Max_nm));
                draw.AddTriangle(Floor(Math.Max(s.Min_nm, 0.01)), P(s.Peak_nm, s.Magnitude), Floor(s.Max_nm), seen ? SeenColour : UnseenColour, 1.5f);
            }
            if (sensor != null)
            {
                draw.AddLine(Top(sensor.Min_nm), P(sensor.Min_nm, sensor.Worst_Wm2), SensorColour, 1.5f);
                draw.AddLine(P(sensor.Min_nm, sensor.Worst_Wm2), P(sensor.Ideal_nm, sensor.Best_Wm2), SensorColour, 2f);
                draw.AddLine(P(sensor.Ideal_nm, sensor.Best_Wm2), P(sensor.Max_nm, sensor.Worst_Wm2), SensorColour, 2f);
                draw.AddLine(P(sensor.Max_nm, sensor.Worst_Wm2), Top(sensor.Max_nm), SensorColour, 1.5f);
            }

            if (hovered)
            {
                var lines = new List<string>
                {
                    "Log wavelength across, log flux (W/m²) up.",
                    "Blue V: the receiver, best at its ideal wavelength, worst at its band's edges. Green: signals over it (picked up); orange: under it or out of band.",
                };
                if (sensor != null)
                    lines.Add($"{(sensor.Name.Length > 0 ? sensor.Name + ": " : "")}{sensor.Min_nm:G4}-{sensor.Max_nm:G4} nm, best {sensor.Best_Wm2:G3} W/m², worst {sensor.Worst_Wm2:G3} W/m²");
                for (int i = 0; i < signals.Count; i++)
                {
                    var s = signals[i];
                    string name = names != null && i < names.Count ? names[i] + ": " : "";
                    lines.Add($"{name}{s.Min_nm:G4}-{s.Max_nm:G4} nm, peak {s.Peak_nm:G4} nm, {s.Magnitude:G3} W/m²");
                }
                PlainText.Tooltip(string.Join("\n", lines));
            }
            return NameOf(pointed);
        }
    }

    /// <summary>
    /// A star's light on the triangle view, drawn as Planck's curve (K6): the curve the sensors and the solar panels use.
    /// Its height is the star's flux times Planck's share per nm. On this log-flux plot a curve scaled that way sits about
    /// three decades under the triangles, whose drawn peak is their whole flux, so it is lifted by the star's peak
    /// wavelength: at its peak it then stands about as high as the old triangle did.
    /// </summary>
    public static class StarCurve
    {
        /// <summary>The wavelength where Planck's curve peaks, nm.</summary>
        public static double Peak_nm(double kelvin) => 2898000.0 / kelvin;

        /// <summary>The drawn height at <paramref name="nm"/>, in the flux units of the plot.</summary>
        public static double HeightAt(SpectrumTriangle s, double nm)
            => s.Magnitude * Pulsar4X.Sensors.BlackbodySpectrum.PowerAt(s.StarCurve_K, nm) * Peak_nm(s.StarCurve_K);

        /// <summary>How far either side of the peak the curve is followed, as a multiple of the peak wavelength.</summary>
        public const double MaxExtentFactor = 100;

        /// <summary>
        /// The wavelengths drawn, nm: out from the peak on both sides until the curve falls below
        /// <paramref name="floorFlux"/> (the plot's floor), or to <see cref="MaxExtentFactor"/> times the peak.
        /// </summary>
        public static (double From, double To) Extent_nm(SpectrumTriangle s, double floorFlux)
        {
            double peak = Peak_nm(s.StarCurve_K);
            return (Edge(s, peak / MaxExtentFactor, peak, floorFlux), Edge(s, peak, peak * MaxExtentFactor, floorFlux));
        }

        /// <summary>Where the curve crosses the floor between <paramref name="lo"/> and <paramref name="hi"/>, or the outer end if it never does.</summary>
        static double Edge(SpectrumTriangle s, double lo, double hi, double floorFlux)
        {
            bool leftSide = HeightAt(s, lo) < HeightAt(s, hi);
            double outer = leftSide ? lo : hi, inner = leftSide ? hi : lo;
            if (HeightAt(s, outer) >= floorFlux)
                return outer;
            if (HeightAt(s, inner) <= floorFlux)
                return inner;
            double a = Math.Log(lo), b = Math.Log(hi);
            for (int i = 0; i < 60; i++)
            {
                double m = (a + b) / 2;
                bool below = HeightAt(s, Math.Exp(m)) < floorFlux;
                if (below == leftSide) a = m; else b = m;
            }
            return Math.Exp((a + b) / 2);
        }
    }
}
