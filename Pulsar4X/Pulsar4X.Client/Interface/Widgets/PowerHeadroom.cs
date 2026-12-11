using System;
using System.Numerics;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Interface.Widgets;

/// <summary>
/// The inner cyan ring on a power gauge: surplus generation capacity over current demand, on a
/// log scale from 1× (empty) to 10× (full). A colony uses <see cref="ColonyPowerView.Generation_kW"/>
/// (plant capacity after fuel, oxygen and damage, not the day's dispatched output) against
/// <see cref="ColonyPowerView.Demand_kW"/>. A ship uses <see cref="ShipPowerView.Generation_kW"/>
/// (what the plants can give now) against all current demand (warp, other loads and life support).
/// </summary>
public static class PowerHeadroom
{
    /// <summary>The inner ring's cyan, a bit cooler than the outer green so the two stay distinct.</summary>
    public static readonly Vector4 Colour = new(0.25f, 0.9f, 1f, 1f);

    /// <summary>2× sits at log10(2) of the way around the ring, about 30%.</summary>
    public static readonly double TickAt2x = Math.Log10(2.0);

    /// <summary>5× sits at log10(5) of the way around the ring, about 70%.</summary>
    public static readonly double TickAt5x = Math.Log10(5.0);

    /// <summary>
    /// Fill of the inner ring, 0..1: clamp(log10(generation / demand), 0, 1). Empty while the
    /// outer ring is below 100% (a shortage must never look like a margin). Zero or non-positive
    /// demand, once the outer ring is full, is a full ring. Non-finite values are empty.
    /// </summary>
    public static double Fill(double generation_kW, double demand_kW, double outerShare)
    {
        if (!IsUsable(outerShare) || outerShare < 1)
            return 0;
        if (!IsUsable(generation_kW) || !IsUsable(demand_kW))
            return 0;
        if (demand_kW <= 0)
            return 1;
        if (generation_kW <= 0)
            return 0;
        return Math.Clamp(Math.Log10(generation_kW / demand_kW), 0, 1);
    }

    /// <summary>
    /// Hover text for the inner ring, or null when there is no margin to report (a shortage, or
    /// generation that does not exceed demand). Plain text, not a printf format.
    /// </summary>
    public static string? Words(double generation_kW, double demand_kW, double outerShare)
    {
        if (!IsUsable(outerShare) || outerShare < 1)
            return null;
        if (!IsUsable(demand_kW))
            return null;
        if (demand_kW <= 0)
            return "No demand";
        if (!IsUsable(generation_kW) || generation_kW <= 0)
            return null;
        double extraPercent = (generation_kW / demand_kW - 1) * 100;
        if (extraPercent < 0.5)
            return null;
        if (extraPercent >= 999)
            return "999+% headroom";
        return $"+{extraPercent:0}% headroom";
    }

    /// <summary>Colony plant capacity over current demand, gated by the delivered/demand outer ring.</summary>
    public static double Fill(ColonyPowerView power)
        => Fill(power.Generation_kW, power.Demand_kW, PowerRing.Share(power));

    public static string? Words(ColonyPowerView power)
        => Words(power.Generation_kW, power.Demand_kW, PowerRing.Share(power));

    /// <summary>
    /// Ship plant output over all current demand, gated by <paramref name="outerShare"/> (the ring
    /// this widget actually draws: served/demand on the Summary tab, generation/must-run on the
    /// entity card).
    /// </summary>
    public static double Fill(ShipPowerView power, double outerShare)
        => Fill(power.Generation_kW, ShipPowerTotals.Demand_kW(power), outerShare);

    public static string? Words(ShipPowerView power, double outerShare)
        => Words(power.Generation_kW, ShipPowerTotals.Demand_kW(power), outerShare);

    static bool IsUsable(double value) => double.IsFinite(value);
}
