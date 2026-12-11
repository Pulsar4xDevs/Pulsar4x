using System;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Interface.Widgets;

/// <summary>
/// The entity card and ship Summary Δv gauge: an outer ring of remaining Δv over Δv at full tanks,
/// and an inner ring of fuel aboard over tank capacity. Fuel uses
/// <see cref="ThrustView.TotalFuelKg"/> / <see cref="ThrustView.FuelCapacityKg"/> (the same tank
/// figure the projector already uses for <see cref="ThrustView.MaxDeltaVMps"/>).
/// </summary>
public static class DeltaVRing
{
    /// <summary>Warm orange, distinct from the cyan headroom ring and the gold storage bar.</summary>
    public static readonly Vector4 FuelColour = new(1f, 0.55f, 0.22f, 1f);

    public static bool HasEngine(ThrustView? thrust)
        => thrust != null && double.IsFinite(thrust.ExhaustVelocityMps) && thrust.ExhaustVelocityMps > 0;

    public static bool HasFuelTank(ThrustView? thrust)
        => thrust != null && double.IsFinite(thrust.FuelCapacityKg) && thrust.FuelCapacityKg > 0;

    /// <summary>Remaining Δv over Δv at full tanks, 0..1. 0 with no engine or when either figure is unusable.</summary>
    public static double Share(ThrustView? thrust)
    {
        if (!HasEngine(thrust) || !double.IsFinite(thrust!.DeltaVMps) || !double.IsFinite(thrust.MaxDeltaVMps))
            return 0;
        if (thrust.DeltaVMps > 0 && thrust.MaxDeltaVMps > 0)
            return Math.Clamp(thrust.DeltaVMps / thrust.MaxDeltaVMps, 0, 1);
        return 0;
    }

    /// <summary>Fuel aboard over tank capacity, 0..1. 0 with no tank or a non-finite figure.</summary>
    public static double FuelFill(ThrustView? thrust)
    {
        if (!HasFuelTank(thrust) || !double.IsFinite(thrust!.TotalFuelKg))
            return 0;
        return Math.Clamp(thrust.TotalFuelKg / thrust.FuelCapacityKg, 0, 1);
    }

    /// <summary>
    /// Compact centre text for the gauge ("12k", "1.2M", "80"). "N/A" with no engine.
    /// </summary>
    public static string CenterText(ThrustView? thrust)
    {
        if (!HasEngine(thrust) || !double.IsFinite(thrust!.DeltaVMps))
            return "N/A";
        double dv = thrust.DeltaVMps;
        if (dv >= 1e6)
            return (dv / 1e6).ToString("0.#") + "M";
        if (dv >= 1e3)
            return (dv / 1e3).ToString("0.#") + "k";
        return dv.ToString("0");
    }

    public static Vector4 ColourFor(double share)
    {
        if (share >= 0.75) return Styles.GoodColor;
        if (share >= 0.50) return Styles.OkColor;
        if (share >= 0.25) return Styles.MediocreColor;
        return Styles.BadColor;
    }

    /// <summary>
    /// Hover text: the Δv in full units, then a fuel line such as "Fuel 63% (12.4 T)".
    /// "No engine" or "No fuel tank" when those are missing. Plain text, not a printf format.
    /// </summary>
    public static string TooltipFor(ThrustView? thrust)
    {
        if (!HasEngine(thrust))
            return "No engine";
        string text = Stringify.Velocity(thrust!.DeltaVMps);
        string? fuel = FuelWords(thrust);
        return fuel == null ? text : text + "\n" + fuel;
    }

    /// <summary>The fuel line, or "No fuel tank", or null when there is no engine.</summary>
    public static string? FuelWords(ThrustView? thrust)
    {
        if (!HasEngine(thrust))
            return null;
        if (!HasFuelTank(thrust))
            return "No fuel tank";
        double fill = FuelFill(thrust);
        double stored = double.IsFinite(thrust!.TotalFuelKg) ? Math.Max(0, thrust.TotalFuelKg) : 0;
        return $"Fuel {fill * 100:0}% ({Stringify.Mass(stored, "0.#")})";
    }

    public static Vector2 ReservedSize(float radius, float ringThickness)
        => new((radius + ringThickness) * 2f,
            (radius + ringThickness) * 2f + ImGui.GetTextLineHeight() + 2f);

    /// <summary>Draws the gauge at the cursor and reserves its space (the ship Summary tab).</summary>
    public static void Draw(string id, ThrustView? thrust, Vector4 accentColor, float radius = 22f, float ringThickness = 4f)
    {
        var cursor = ImGui.GetCursorScreenPos();
        var center = new Vector2(cursor.X + radius + ringThickness, cursor.Y + radius + ringThickness);
        DrawAt(ImGui.GetWindowDrawList(), center, radius, ringThickness, thrust, accentColor);
        ImGui.InvisibleButton(id, ReservedSize(radius, ringThickness));
    }

    /// <summary>Draws the gauge centred on a point, without reserving space (the entity card row).</summary>
    public static void DrawAt(ImDrawListPtr drawList, Vector2 center, float radius, float ringThickness,
        ThrustView? thrust, Vector4 accentColor)
    {
        bool placeholder = !HasEngine(thrust);
        double share = Share(thrust);
        PowerRing.LayoutRings(radius, ringThickness, out float outerThickness, out float innerRadius, out float innerThickness);
        RadialIndicator.Draw(drawList, center, radius, outerThickness, (float)share, "Δv", CenterText(thrust),
            placeholder, accentColor, placeholder ? Styles.DescriptiveColor : ColourFor(share), TooltipFor(thrust));
        if (HasFuelTank(thrust))
            DrawFuelRing(drawList, center, innerRadius, innerThickness, FuelFill(thrust));
    }

    /// <summary>Dim inner track and the orange fuel fill, with no ticks (fuel is a linear fraction).</summary>
    public static void DrawFuelRing(ImDrawListPtr drawList, Vector2 center, float radius, float thickness, double fill)
    {
        var dim = FuelColour;
        var dimColor = new Vector4(dim.X * 0.3f, dim.Y * 0.3f, dim.Z * 0.3f, 0.4f);
        drawList.AddCircle(center, radius, ImGui.ColorConvertFloat4ToU32(dimColor), 32, thickness);

        float clamped = (float)Math.Clamp(fill, 0, 1);
        if (clamped > 0f)
        {
            float startAngle = -MathF.PI / 2f;
            float endAngle = startAngle + clamped * 2f * MathF.PI;
            drawList.PathArcTo(center, radius, startAngle, endAngle, 32);
            drawList.PathStroke(ImGui.ColorConvertFloat4ToU32(FuelColour), ImDrawFlags.None, thickness);
        }
    }
}
