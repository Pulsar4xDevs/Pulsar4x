using System;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Interface.Widgets;

/// <summary>
/// One supply ring: a colony grid's delivered power against demand, or a ship's generation against
/// its current demand, in the entity card's radial style. The colours and words match the Power
/// tab's tier bars. Anything that draws nothing shows full. A second, inner cyan ring shows surplus
/// generation capacity on a log scale from 1× to 10×; it stays empty while the outer ring is short
/// of 100%. When the entity has energy storage, a thin gold battery bar to the right of the
/// rings fills bottom to top with stored over capacity.
/// </summary>
public static class PowerRing
{
    public static readonly Vector4 FullColour = new(0.4f, 0.9f, 0.4f, 1f);
    public static readonly Vector4 PartialColour = new(1f, 0.75f, 0.1f, 1f);
    public static readonly Vector4 NoneColour = new(0.9f, 0.2f, 0.2f, 1f);

    public static Vector4 ColourFor(double share)
        => share >= 1 ? FullColour : share <= 0 ? NoneColour : PartialColour;

    /// <summary>"fully powered", "running at 60%" or "no power". Plain text, not a printf format.</summary>
    public static string WordsFor(double share)
        => share >= 1 ? "fully powered" : share <= 0 ? "no power" : $"running at {share * 100:0}%";

    /// <summary>Delivered over demand, 0..1. A grid with no demand counts as fully powered.</summary>
    public static double Share(ColonyPowerView power)
        => power.Demand_kW > 0 ? Math.Clamp(power.Delivered_kW / power.Demand_kW, 0, 1) : 1;

    /// <summary>Space reserved for the ring, the POWER label, and the storage bar when present.</summary>
    public static Vector2 ReservedSize(float radius, float ringThickness, bool hasStorage)
    {
        float extra = PowerStorage.ExtraWidth(hasStorage);
        return new Vector2((radius + ringThickness) * 2f + extra,
            (radius + ringThickness) * 2f + ImGui.GetTextLineHeight() + 2f);
    }

    /// <summary>Draws a colony's ring at the cursor and reserves its space.</summary>
    public static void Draw(string id, ColonyPowerView power, Vector4 accentColor, float radius = 22f, float ringThickness = 4f)
    {
        var cursor = ImGui.GetCursorScreenPos();
        var center = new Vector2(cursor.X + radius + ringThickness, cursor.Y + radius + ringThickness);
        DrawAt(ImGui.GetWindowDrawList(), center, radius, ringThickness, power, accentColor);
        ImGui.InvisibleButton(id, ReservedSize(radius, ringThickness, PowerStorage.HasStorage(power)));
    }

    /// <summary>
    /// Draws a ship's ring at the cursor and reserves its space: delivered over all demand
    /// (warp, other loads and life support), amber while the batteries charge and the other loads
    /// wait for them. The entity card uses the same share, colour and tooltip.
    /// </summary>
    public static void Draw(string id, ShipPowerView power, Vector4 accentColor, float radius = 22f, float ringThickness = 4f)
    {
        var cursor = ImGui.GetCursorScreenPos();
        var center = new Vector2(cursor.X + radius + ringThickness, cursor.Y + radius + ringThickness);
        DrawAt(ImGui.GetWindowDrawList(), center, radius, ringThickness, power, accentColor);
        ImGui.InvisibleButton(id, ReservedSize(radius, ringThickness, PowerStorage.HasStorage(power)));
    }

    /// <summary>Hover text for a ship's ring (Summary tab and entity card): served over all demand.</summary>
    public static string TooltipFor(ShipPowerView power)
    {
        bool charging = power.LoadsWaitOnCharge;
        double share = ShipPowerTotals.Share(power);
        double demand = ShipPowerTotals.Demand_kW(power);
        string tooltip = charging
            ? $"{Stringify.Power(power.Charging_kW)} is charging the batteries; {Stringify.Power(power.AuxDemand_kW)} of other loads wait until they are full"
            : demand > 0
                ? $"Delivered {Stringify.Power(ShipPowerTotals.Served_kW(power))} of {Stringify.Power(demand)} demand, {WordsFor(share)}"
                : power.HasPlant ? "Nothing draws power" : "No power plant. Nothing draws power";
        if (!charging && share < 1 && power.Stored_kJ > 0)
            tooltip += $"\nBatteries cover the gap while they last ({Stringify.Energy(power.Stored_kJ)} stored)";
        return WithExtras(tooltip, PowerHeadroom.Words(power, share), PowerStorage.Words(power));
    }

    /// <summary>Hover text for a colony's ring (Summary tab and entity card): delivered over demand.</summary>
    public static string TooltipFor(ColonyPowerView power)
    {
        double share = Share(power);
        string tooltip = power.Demand_kW > 0
            ? $"Delivered {Stringify.Power(power.Delivered_kW)} of {Stringify.Power(power.Demand_kW)} demand, {WordsFor(share)}"
            : "Nothing draws power";
        return WithExtras(tooltip, PowerHeadroom.Words(power), PowerStorage.Words(power));
    }

    /// <summary>Draws a colony's ring centred on a point, without reserving space (for a row of gauges).</summary>
    public static void DrawAt(ImDrawListPtr drawList, Vector2 center, float radius, float ringThickness,
        ColonyPowerView power, Vector4 accentColor)
    {
        double share = Share(power);
        DrawCore(drawList, center, radius, ringThickness, share, accentColor, ColourFor(share),
            TooltipFor(power), PowerHeadroom.Fill(power), PowerStorage.HasStorage(power), PowerStorage.Fill(power));
    }

    /// <summary>Draws a ship's ring centred on a point, without reserving space (for a row of gauges).</summary>
    public static void DrawAt(ImDrawListPtr drawList, Vector2 center, float radius, float ringThickness,
        ShipPowerView power, Vector4 accentColor)
    {
        bool charging = power.LoadsWaitOnCharge;
        double share = ShipPowerTotals.Share(power);
        DrawCore(drawList, center, radius, ringThickness, share, accentColor,
            charging ? PartialColour : ColourFor(share), TooltipFor(power),
            PowerHeadroom.Fill(power, share), PowerStorage.HasStorage(power), PowerStorage.Fill(power));
    }

    /// <summary>Draws a ring centred on a point, without reserving space (for a row of gauges).</summary>
    public static void DrawAt(ImDrawListPtr drawList, Vector2 center, float radius, float ringThickness,
        double share, Vector4 accentColor, string tooltip, double headroomFill = 0,
        bool hasStorage = false, double storageFill = 0)
        => DrawCore(drawList, center, radius, ringThickness, share, accentColor, ColourFor(share),
            tooltip, headroomFill, hasStorage, storageFill);

    /// <summary>
    /// Slightly thins the outer ring and sits the cyan ring just inside it, with a small gap so
    /// both stay readable. The original radius and thickness still size the reserved space, so the
    /// power gauge stays the same size as the other entity-card rings.
    /// </summary>
    public static void LayoutRings(float radius, float ringThickness,
        out float outerThickness, out float innerRadius, out float innerThickness)
    {
        outerThickness = MathF.Max(2.5f, ringThickness * 0.75f);
        innerThickness = MathF.Max(1.75f, ringThickness * 0.55f);
        float gap = MathF.Max(1.25f, ringThickness * 0.4f);
        innerRadius = MathF.Max(innerThickness, radius - (outerThickness + innerThickness) * 0.5f - gap);
    }

    /// <summary>
    /// Dim inner track, the cyan fill, and faint 2× / 5× ticks (ticks only once the outer ring is
    /// full, so a shortage does not show a margin scale).
    /// </summary>
    public static void DrawHeadroomRing(ImDrawListPtr drawList, Vector2 center, float radius, float thickness,
        double fill, bool showTicks)
    {
        var dim = PowerHeadroom.Colour;
        var dimColor = new Vector4(dim.X * 0.3f, dim.Y * 0.3f, dim.Z * 0.3f, 0.4f);
        drawList.AddCircle(center, radius, ImGui.ColorConvertFloat4ToU32(dimColor), 32, thickness);

        float clamped = (float)Math.Clamp(fill, 0, 1);
        if (clamped > 0f)
        {
            float startAngle = -MathF.PI / 2f;
            float endAngle = startAngle + clamped * 2f * MathF.PI;
            drawList.PathArcTo(center, radius, startAngle, endAngle, 32);
            drawList.PathStroke(ImGui.ColorConvertFloat4ToU32(PowerHeadroom.Colour), ImDrawFlags.None, thickness);
        }

        if (showTicks)
        {
            var tickColor = new Vector4(PowerHeadroom.Colour.X, PowerHeadroom.Colour.Y, PowerHeadroom.Colour.Z, 0.45f);
            uint tick = ImGui.ColorConvertFloat4ToU32(tickColor);
            float length = thickness + 3f;
            DrawTick(drawList, center, radius, TickAngle(PowerHeadroom.TickAt2x), tick, length, 1.25f);
            DrawTick(drawList, center, radius, TickAngle(PowerHeadroom.TickAt5x), tick, length, 1.25f);
        }
    }

    /// <summary>
    /// Thin gold bar to the right of the rings: empty track plus a bottom-to-top fill of stored
    /// over capacity. Hidden when the entity has no store, so the circle stays the same size as
    /// its neighbours until batteries are fitted.
    /// </summary>
    public static void DrawStorageBar(ImDrawListPtr drawList, Vector2 center, float radius, float ringThickness,
        double fill, string? tooltip)
    {
        float left = center.X + radius + ringThickness * 0.5f + PowerStorage.BarGap;
        float top = center.Y - radius - ringThickness * 0.5f;
        float bottom = center.Y + radius + ringThickness * 0.5f;
        var min = new Vector2(left, top);
        var max = new Vector2(left + PowerStorage.BarThickness, bottom);
        var dim = PowerStorage.Colour;
        var dimColor = new Vector4(dim.X * 0.3f, dim.Y * 0.3f, dim.Z * 0.3f, 0.45f);
        drawList.AddRectFilled(min, max, ImGui.ColorConvertFloat4ToU32(dimColor), 1f);
        float clamped = (float)Math.Clamp(fill, 0, 1);
        if (clamped > 0f)
        {
            float fillTop = bottom - (bottom - top) * clamped;
            drawList.AddRectFilled(new Vector2(left, fillTop), max, ImGui.ColorConvertFloat4ToU32(PowerStorage.Colour), 1f);
        }

        if (tooltip != null && ImGui.IsMouseHoveringRect(min, max))
        {
            ImGui.BeginTooltip();
            ImGui.TextUnformatted(tooltip);
            ImGui.EndTooltip();
        }
    }

    static void DrawCore(ImDrawListPtr drawList, Vector2 center, float radius, float ringThickness,
        double share, Vector4 accentColor, Vector4 ringColor, string tooltip,
        double headroomFill, bool hasStorage, double storageFill)
    {
        LayoutRings(radius, ringThickness, out float outerThickness, out float innerRadius, out float innerThickness);
        RadialIndicator.Draw(drawList, center, radius, outerThickness,
            (float)share, "POWER", $"{share * 100:0}%", false, accentColor, ringColor, tooltip);
        DrawHeadroomRing(drawList, center, innerRadius, innerThickness, headroomFill, share >= 1);
        if (hasStorage)
            DrawStorageBar(drawList, center, radius, outerThickness, storageFill, tooltip);
    }

    static string WithExtras(string tooltip, string? headroom, string? storage)
    {
        if (!string.IsNullOrEmpty(headroom))
            tooltip += "\n" + headroom;
        if (!string.IsNullOrEmpty(storage))
            tooltip += "\n" + storage;
        return tooltip;
    }

    static float TickAngle(double fill) => -MathF.PI / 2f + (float)fill * 2f * MathF.PI;

    static void DrawTick(ImDrawListPtr drawList, Vector2 center, float radius, float angle, uint color, float length, float thickness)
    {
        var dir = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
        drawList.AddLine(center + dir * (radius - length * 0.5f), center + dir * (radius + length * 0.5f), color, thickness);
    }
}
