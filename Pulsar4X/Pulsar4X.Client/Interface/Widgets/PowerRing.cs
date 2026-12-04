using System;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Interface.Widgets;

/// <summary>
/// One supply ring: a colony grid's delivered power against demand, or a ship's generation against
/// its current demand, in the entity card's radial style. The colours and words match the Power
/// tab's tier bars. Anything that draws nothing shows full. A second, inner ring is either the
/// v5 cyan log-scale headroom ring or SJ's two half-rings of time to full or empty; clicking the
/// widget switches between them. When the entity has energy storage, a thin gold battery bar
/// (outline and a nub at the top) to the right of the rings fills bottom to top with stored
/// over capacity.
/// </summary>
public static class PowerRing
{
    public static readonly Vector4 FullColour = new(0.4f, 0.9f, 0.4f, 1f);
    public static readonly Vector4 PartialColour = new(1f, 0.75f, 0.1f, 1f);
    public static readonly Vector4 NoneColour = new(0.9f, 0.2f, 0.2f, 1f);

    /// <summary>
    /// Green when demand is fully served, yellow when generation is short but batteries still
    /// have charge to cover the gap, red when there is a shortfall with no battery cover
    /// (a brownout) or no power at all. When <paramref name="batteryCovers"/> is omitted the
    /// mid-range stays yellow, which is what the per-tier bars still use.
    /// </summary>
    public static Vector4 ColourFor(double share)
        => ColourFor(share, batteryCovers: false, distinguishBrownout: false);

    public static Vector4 ColourFor(double share, bool batteryCovers)
        => ColourFor(share, batteryCovers, distinguishBrownout: true);

    public static Vector4 ColourFor(double share, bool batteryCovers, bool distinguishBrownout)
    {
        if (share >= 1)
            return FullColour;
        if (share <= 0)
            return NoneColour;
        if (distinguishBrownout && !batteryCovers)
            return NoneColour;
        return PartialColour;
    }

    /// <summary>
    /// True when the outer ring is short of 100% but the store still has charge to take up
    /// the slack. Yellow on the ring; red (a brownout) when this is false and demand is not
    /// fully served.
    /// </summary>
    public static bool BatteryCovers(double share, double storeMax_kJ, double storedFraction)
        => share < 1 && PowerStorage.Fill(storedFraction, storeMax_kJ) > 0;

    public static bool BatteryCovers(ColonyPowerView power)
        => BatteryCovers(Share(power), power.StoreMax_kJ, power.StoredFraction);

    public static bool BatteryCovers(ShipPowerView power)
        => BatteryCovers(ShipPowerTotals.Share(power), power.StoreMax_kJ, power.StoredFraction);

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

    /// <summary>Shown at the end of both styles' tooltips.</summary>
    public const string ClickHint = "Click to switch ring style";

    /// <summary>Explains the v5 cyan inner ring. Used only in Headroom mode.</summary>
    public const string HeadroomScaleWords =
        "Inner cyan ring: generation headroom, log scale (1x empty, 10x full)";

    /// <summary>Explains the split charge-time ring. Used only in Eta mode.</summary>
    public const string EtaScaleWords =
        "Right half charges, left half drains. The fill is how soon the store is full or empty.";

    /// <summary>The log anchors for the Eta half-rings, as a second tooltip line.</summary>
    public const string EtaScaleAnchors =
        "Log scale: about a day is nearly a full half, a week a quarter, a month a slice.";

    /// <summary>
    /// Hover text for a ship's ring. Follows the current <see cref="PowerRingStyle"/> when
    /// <paramref name="style"/> is omitted, so the drawn widget and this string stay in step.
    /// </summary>
    public static string TooltipFor(ShipPowerView power)
        => TooltipFor(power, PowerRingStyleState.Current);

    public static string TooltipFor(ShipPowerView power, PowerRingStyle style)
    {
        bool charging = power.LoadsWaitOnCharge;
        double share = ShipPowerTotals.Share(power);
        double demand = ShipPowerTotals.Demand_kW(power);
        string supply = charging
            ? $"{Stringify.Power(power.Charging_kW)} is charging the batteries; {Stringify.Power(power.AuxDemand_kW)} of other loads wait until they are full"
            : demand > 0
                ? $"Delivered {Stringify.Power(ShipPowerTotals.Served_kW(power))} of {Stringify.Power(demand)} demand, {WordsFor(share)}"
                : power.HasPlant ? "Nothing draws power" : "No power plant. Nothing draws power";
        if (!charging && share < 1 && power.Stored_kJ > 0)
            supply += $"\nBatteries cover the gap while they last ({Stringify.Energy(power.Stored_kJ)} stored)";
        else if (!charging && share < 1)
            supply += "\nNo battery cover (brownouts)";
        return FinishTooltip(style, supply, PowerHeadroom.Words(power, share),
            PowerStorage.Words(power, includeTime: style != PowerRingStyle.Eta),
            PowerStorage.HasStorage(power), power.Battery_kW, power.TimeToFullOrEmpty_s);
    }

    /// <summary>
    /// Hover text for a colony's ring. Follows the current <see cref="PowerRingStyle"/> when
    /// <paramref name="style"/> is omitted.
    /// </summary>
    public static string TooltipFor(ColonyPowerView power)
        => TooltipFor(power, PowerRingStyleState.Current);

    public static string TooltipFor(ColonyPowerView power, PowerRingStyle style)
    {
        double share = Share(power);
        string supply = power.Demand_kW > 0
            ? $"Delivered {Stringify.Power(power.Delivered_kW)} of {Stringify.Power(power.Demand_kW)} demand, {WordsFor(share)}"
            : "Nothing draws power";
        if (share < 1 && BatteryCovers(power))
        {
            double stored = PowerStorage.Fill(power) * power.StoreMax_kJ;
            supply += $"\nBatteries cover the gap while they last ({Stringify.Energy(stored)} stored)";
        }
        else if (share < 1)
            supply += "\nNo battery cover (brownouts)";
        return FinishTooltip(style, supply, PowerHeadroom.Words(power),
            PowerStorage.Words(power, includeTime: style != PowerRingStyle.Eta),
            PowerStorage.HasStorage(power), power.Battery_kW, power.TimeToFullOrEmpty_s);
    }

    /// <summary>
    /// Status of the Eta half-rings: "No battery", "Balanced", "Full in 2 h", "Empty in 7 d",
    /// or "Full" / "Empty" when the rate is non-zero but no time remains.
    /// </summary>
    public static string EtaStatus(bool hasStorage, double battery_kW, double? timeToFullOrEmpty_s)
    {
        if (!hasStorage)
            return "No battery";
        var flow = PowerEta.FlowOf(battery_kW);
        if (flow == PowerEta.Flow.Idle)
            return "Balanced";
        if (timeToFullOrEmpty_s is { } t && double.IsFinite(t) && t > 0)
            return (flow == PowerEta.Flow.Charging ? "Full in " : "Empty in ") + PowerBars.ShortDuration(t);
        return flow == PowerEta.Flow.Charging ? "Full" : "Empty";
    }

    public static string EtaStatus(ColonyPowerView power)
        => EtaStatus(PowerStorage.HasStorage(power), power.Battery_kW, power.TimeToFullOrEmpty_s);

    public static string EtaStatus(ShipPowerView power)
        => EtaStatus(PowerStorage.HasStorage(power), power.Battery_kW, power.TimeToFullOrEmpty_s);

    /// <summary>Draws a colony's ring centred on a point, without reserving space (for a row of gauges).</summary>
    public static void DrawAt(ImDrawListPtr drawList, Vector2 center, float radius, float ringThickness,
        ColonyPowerView power, Vector4 accentColor)
    {
        double share = Share(power);
        var (etaFlow, etaFill) = PowerEta.For(power);
        DrawCore(drawList, center, radius, ringThickness, share, accentColor,
            ColourFor(share, BatteryCovers(power)), TooltipFor(power),
            PowerHeadroom.Fill(power), PowerStorage.HasStorage(power), PowerStorage.Fill(power),
            etaFlow, etaFill);
    }

    /// <summary>Draws a ship's ring centred on a point, without reserving space (for a row of gauges).</summary>
    public static void DrawAt(ImDrawListPtr drawList, Vector2 center, float radius, float ringThickness,
        ShipPowerView power, Vector4 accentColor)
    {
        bool charging = power.LoadsWaitOnCharge;
        double share = ShipPowerTotals.Share(power);
        var (etaFlow, etaFill) = PowerEta.For(power);
        DrawCore(drawList, center, radius, ringThickness, share, accentColor,
            charging ? PartialColour : ColourFor(share, BatteryCovers(power)), TooltipFor(power),
            PowerHeadroom.Fill(power, share), PowerStorage.HasStorage(power), PowerStorage.Fill(power),
            etaFlow, etaFill);
    }

    /// <summary>Draws a ring centred on a point, without reserving space (for a row of gauges).</summary>
    public static void DrawAt(ImDrawListPtr drawList, Vector2 center, float radius, float ringThickness,
        double share, Vector4 accentColor, string tooltip, double headroomFill = 0,
        bool hasStorage = false, double storageFill = 0)
        => DrawCore(drawList, center, radius, ringThickness, share, accentColor, ColourFor(share),
            tooltip, headroomFill, hasStorage, storageFill, PowerEta.Flow.Idle, 0);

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
    /// Two dim half-tracks split at 12 o'clock, plus the active half-ring: charge fills
    /// clockwise (to the right, green/cyan), discharge fills counter-clockwise (to the left,
    /// red/orange). A faint tick at each 3 / 9 o'clock marks a week. Hidden when there is
    /// no store; idle or balanced leaves the tracks empty.
    /// </summary>
    public static void DrawEtaHalves(ImDrawListPtr drawList, Vector2 center, float radius, float thickness,
        PowerEta.Flow flow, double fill)
    {
        var chargeDim = new Vector4(PowerEta.ChargeColour.X * 0.3f, PowerEta.ChargeColour.Y * 0.3f,
            PowerEta.ChargeColour.Z * 0.3f, 0.4f);
        var dischargeDim = new Vector4(PowerEta.DischargeColour.X * 0.3f, PowerEta.DischargeColour.Y * 0.3f,
            PowerEta.DischargeColour.Z * 0.3f, 0.4f);
        const float noon = -MathF.PI / 2f;
        const float six = MathF.PI / 2f;
        const float sixLeft = noon - MathF.PI; // -3π/2, the long way through 9 o'clock
        drawList.PathArcTo(center, radius, noon, six, 16);
        drawList.PathStroke(ImGui.ColorConvertFloat4ToU32(chargeDim), ImDrawFlags.None, thickness);
        drawList.PathArcTo(center, radius, sixLeft, noon, 16);
        drawList.PathStroke(ImGui.ColorConvertFloat4ToU32(dischargeDim), ImDrawFlags.None, thickness);

        float clamped = (float)Math.Clamp(fill, 0, 1);
        if (clamped > 0f && flow != PowerEta.Flow.Idle)
        {
            if (flow == PowerEta.Flow.Charging)
            {
                drawList.PathArcTo(center, radius, noon, noon + clamped * MathF.PI, 16);
                drawList.PathStroke(ImGui.ColorConvertFloat4ToU32(PowerEta.ChargeColour), ImDrawFlags.None, thickness);
            }
            else
            {
                drawList.PathArcTo(center, radius, noon - clamped * MathF.PI, noon, 16);
                drawList.PathStroke(ImGui.ColorConvertFloat4ToU32(PowerEta.DischargeColour), ImDrawFlags.None, thickness);
            }
        }

        // Week marks: a quarter-circle from 12, i.e. 3 o'clock (charge) and 9 o'clock (discharge).
        float length = thickness + 2.5f;
        var weekCharge = new Vector4(PowerEta.ChargeColour.X, PowerEta.ChargeColour.Y, PowerEta.ChargeColour.Z, 0.4f);
        var weekDischarge = new Vector4(PowerEta.DischargeColour.X, PowerEta.DischargeColour.Y, PowerEta.DischargeColour.Z, 0.4f);
        DrawTick(drawList, center, radius, noon + MathF.PI / 2f, ImGui.ColorConvertFloat4ToU32(weekCharge), length, 1.1f);
        DrawTick(drawList, center, radius, noon - MathF.PI / 2f, ImGui.ColorConvertFloat4ToU32(weekDischarge), length, 1.1f);
    }

    /// <summary>
    /// Thin gold battery to the right of the rings: a body with a thin outline and a nub at
    /// the top, plus a bottom-to-top fill of stored over capacity. The body is shortened by
    /// the nub height so the terminal stays inside the ring's top. Hidden when the entity
    /// has no store, so the circle stays the same size as its neighbours until batteries
    /// are fitted.
    /// </summary>
    public static void DrawStorageBar(ImDrawListPtr drawList, Vector2 center, float radius, float ringThickness,
        double fill, string? tooltip)
    {
        float left = center.X + radius + ringThickness * 0.5f + PowerStorage.BarGap;
        float top = center.Y - radius - ringThickness * 0.5f;
        float bottom = center.Y + radius + ringThickness * 0.5f;
        float bodyTop = top + PowerStorage.NubHeight;
        float right = left + PowerStorage.BarThickness;
        var bodyMin = new Vector2(left, bodyTop);
        var bodyMax = new Vector2(right, bottom);
        var gold = PowerStorage.Colour;
        var dimColor = new Vector4(gold.X * 0.3f, gold.Y * 0.3f, gold.Z * 0.3f, 0.45f);
        uint dim = ImGui.ColorConvertFloat4ToU32(dimColor);
        uint outline = ImGui.ColorConvertFloat4ToU32(PowerStorage.OutlineColour);
        uint fillColor = ImGui.ColorConvertFloat4ToU32(gold);
        uint nubFill = ImGui.ColorConvertFloat4ToU32(PowerStorage.OutlineColour);

        float nubW = PowerStorage.NubWidth;
        float nubLeft = left + (PowerStorage.BarThickness - nubW) * 0.5f;
        var nubMin = new Vector2(nubLeft, top);
        var nubMax = new Vector2(nubLeft + nubW, bodyTop + PowerStorage.OutlineThickness);
        // A short rectangular cap: rounding would eat most of a 2 px nub.
        drawList.AddRectFilled(nubMin, nubMax, nubFill, 0f);
        drawList.AddRect(nubMin, nubMax, outline, 0f, ImDrawFlags.None, PowerStorage.OutlineThickness);

        // Square body, so the bottom is flat rather than a rounded lozenge.
        drawList.AddRectFilled(bodyMin, bodyMax, dim, 0f);
        float clamped = (float)Math.Clamp(fill, 0, 1);
        if (clamped > 0f)
        {
            float inset = PowerStorage.OutlineThickness;
            float innerBottom = bottom - inset;
            float innerTop = bodyTop + inset;
            float fillTop = innerBottom - (innerBottom - innerTop) * clamped;
            drawList.AddRectFilled(new Vector2(left + inset, fillTop), new Vector2(right - inset, innerBottom),
                fillColor, 0f);
        }
        drawList.AddRect(bodyMin, bodyMax, outline, 0f, ImDrawFlags.None, PowerStorage.OutlineThickness);

        var hoverMin = new Vector2(left, top);
        var hoverMax = new Vector2(right, bottom);
        if (tooltip != null && ImGui.IsMouseHoveringRect(hoverMin, hoverMax))
        {
            ImGui.BeginTooltip();
            ImGui.TextUnformatted(tooltip);
            ImGui.EndTooltip();
        }
    }

    static void DrawCore(ImDrawListPtr drawList, Vector2 center, float radius, float ringThickness,
        double share, Vector4 accentColor, Vector4 ringColor, string tooltip,
        double headroomFill, bool hasStorage, double storageFill,
        PowerEta.Flow etaFlow, double etaFill)
    {
        LayoutRings(radius, ringThickness, out float outerThickness, out float innerRadius, out float innerThickness);
        string tip = tooltip.EndsWith(ClickHint, StringComparison.Ordinal) ? tooltip : tooltip + "\n" + ClickHint;
        RadialIndicator.Draw(drawList, center, radius, outerThickness,
            (float)share, "POWER", $"{share * 100:0}%", false, accentColor, ringColor, tip);
        if (PowerRingStyleState.Current == PowerRingStyle.Eta && hasStorage)
            DrawEtaHalves(drawList, center, innerRadius, innerThickness, etaFlow, etaFill);
        else
            DrawHeadroomRing(drawList, center, innerRadius, innerThickness, headroomFill, share >= 1);
        if (hasStorage)
            DrawStorageBar(drawList, center, radius, outerThickness, storageFill, tip);
        HandleClick(center, radius, outerThickness, hasStorage);
    }

    static void HandleClick(Vector2 center, float radius, float ringThickness, bool hasStorage)
    {
        float extra = PowerStorage.ExtraWidth(hasStorage);
        var min = new Vector2(center.X - radius - ringThickness, center.Y - radius - ringThickness);
        var max = new Vector2(center.X + radius + ringThickness + extra, center.Y + radius + ringThickness);
        if (ImGui.IsMouseHoveringRect(min, max) && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            PowerRingStyleState.Toggle();
    }

    static string FinishTooltip(PowerRingStyle style, string supply, string? headroom, string? storage,
        bool hasStorage, double battery_kW, double? timeToFullOrEmpty_s)
    {
        if (style == PowerRingStyle.Eta)
        {
            supply += "\n" + EtaScaleWords;
            supply += "\n" + EtaScaleAnchors;
            supply += "\n" + EtaStatus(hasStorage, battery_kW, timeToFullOrEmpty_s);
            if (!string.IsNullOrEmpty(storage))
                supply += "\n" + storage;
        }
        else
        {
            supply += "\n" + HeadroomScaleWords;
            if (!string.IsNullOrEmpty(headroom))
                supply += "\n" + headroom;
            if (!string.IsNullOrEmpty(storage))
                supply += "\n" + storage;
        }
        return supply + "\n" + ClickHint;
    }

    static float TickAngle(double fill) => -MathF.PI / 2f + (float)fill * 2f * MathF.PI;

    static void DrawTick(ImDrawListPtr drawList, Vector2 center, float radius, float angle, uint color, float length, float thickness)
    {
        var dir = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
        drawList.AddLine(center + dir * (radius - length * 0.5f), center + dir * (radius + length * 0.5f), color, thickness);
    }
}
