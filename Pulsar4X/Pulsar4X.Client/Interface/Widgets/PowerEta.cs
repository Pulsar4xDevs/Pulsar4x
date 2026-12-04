using System;
using System.Numerics;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Interface.Widgets;

/// <summary>
/// Mapping for the power widget's charge-time half-rings (SJ's design, 4 Dec 2026).
/// The right half fills clockwise from 12 o'clock while the store charges; the left half
/// fills counter-clockwise while it discharges. The fill is the time to full or empty, not
/// the charge level, so a hard stress (full or empty soon) reads as a large arc.
/// <para>
/// The scale is logarithmic, anchored on expected colony-and-ship play rather than a
/// linear clock. Constants:
/// </para>
/// <list type="bullet">
/// <item><see cref="FullHalfSeconds"/> (18 hours): a full half-circle. About a day is
/// nearly a full half (~0.94).</item>
/// <item><see cref="QuarterCircleSeconds"/> (7 days): a quarter-circle, which is half of
/// one half-ring (fill 0.5).</item>
/// <item><see cref="EmptyArcSeconds"/> (~65.3 days): derived so a week sits at 0.5
/// (<c>T_zero = week² / fullHalf</c>). A month (~30 days) is then a thin slice (~0.17).
/// Longer times collapse to an empty arc.</item>
/// </list>
/// The formula is <c>clamp(log(T_zero / t) / log(T_zero / T_full), 0, 1)</c>.
/// No store, a balanced or idle store, a missing time, or a store already full (or empty)
/// all yield fill 0, so the dim tracks stay empty.
/// </summary>
public static class PowerEta
{
    /// <summary>A full half-ring: the store will fill or empty in 18 hours.</summary>
    public const double FullHalfSeconds = 18 * 3600;

    /// <summary>A quarter-circle (fill 0.5): the store will fill or empty in one week.</summary>
    public const double QuarterCircleSeconds = 7 * 24 * 3600;

    /// <summary>
    /// Times this long or longer collapse to an empty arc. Derived so a week sits at
    /// fill 0.5: <c>week² / FullHalfSeconds</c> ≈ 65.33 days.
    /// </summary>
    public static readonly double EmptyArcSeconds =
        QuarterCircleSeconds * QuarterCircleSeconds / FullHalfSeconds;

    /// <summary>Green/cyan of the right-hand (charging) half-ring.</summary>
    public static readonly Vector4 ChargeColour = new(0.30f, 0.92f, 0.72f, 1f);

    /// <summary>Red/orange of the left-hand (discharging) half-ring.</summary>
    public static readonly Vector4 DischargeColour = new(0.95f, 0.40f, 0.16f, 1f);

    /// <summary>Which half-ring, if either, should fill.</summary>
    public enum Flow
    {
        Idle,
        Charging,
        Discharging,
    }

    /// <summary>
    /// Charge, discharge or idle from the signed battery rate. The same whisper
    /// threshold as <see cref="PowerStorage.Words"/>: a numerical crumb is still idle.
    /// </summary>
    public static Flow FlowOf(double battery_kW)
    {
        if (!double.IsFinite(battery_kW))
            return Flow.Idle;
        if (battery_kW > 1e-6)
            return Flow.Charging;
        if (battery_kW < -1e-6)
            return Flow.Discharging;
        return Flow.Idle;
    }

    public static Flow FlowOf(ColonyPowerView power) => FlowOf(power.Battery_kW);

    public static Flow FlowOf(ShipPowerView power) => FlowOf(power.Battery_kW);

    /// <summary>
    /// Fill of the active half-ring, 0..1, from seconds to full or empty.
    /// Null, non-finite or non-positive time is 0 (idle, already full, or already empty).
    /// Times at or under <see cref="FullHalfSeconds"/> clamp to 1; at or over
    /// <see cref="EmptyArcSeconds"/> clamp to 0.
    /// </summary>
    public static double ArcFill(double? timeToFullOrEmpty_s)
    {
        if (timeToFullOrEmpty_s is not { } t || !double.IsFinite(t) || t <= 0)
            return 0;
        if (t <= FullHalfSeconds)
            return 1;
        if (t >= EmptyArcSeconds)
            return 0;
        return Math.Log(EmptyArcSeconds / t) / Math.Log(EmptyArcSeconds / FullHalfSeconds);
    }

    /// <summary>Fill and direction for a colony, or idle with fill 0 when there is no store.</summary>
    public static (Flow Flow, double Fill) For(ColonyPowerView power)
        => For(PowerStorage.HasStorage(power), power.Battery_kW, power.TimeToFullOrEmpty_s);

    /// <summary>Fill and direction for a ship, or idle with fill 0 when there is no store.</summary>
    public static (Flow Flow, double Fill) For(ShipPowerView power)
        => For(PowerStorage.HasStorage(power), power.Battery_kW, power.TimeToFullOrEmpty_s);

    public static (Flow Flow, double Fill) For(bool hasStorage, double battery_kW, double? timeToFullOrEmpty_s)
    {
        if (!hasStorage)
            return (Flow.Idle, 0);
        var flow = FlowOf(battery_kW);
        if (flow == Flow.Idle)
            return (Flow.Idle, 0);
        return (flow, ArcFill(timeToFullOrEmpty_s));
    }
}
