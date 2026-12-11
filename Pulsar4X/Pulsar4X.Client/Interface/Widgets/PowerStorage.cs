using System;
using System.Numerics;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Interface.Widgets;

/// <summary>
/// Charge level of a colony or ship's energy store, for the thin vertical battery bar beside
/// the power rings (fills bottom to top). The bar has a thin gold outline and a nub at the
/// top so it reads as a battery. A colony uses <see cref="ColonyPowerView.StoredFraction"/> and
/// <see cref="ColonyPowerView.StoreMax_kJ"/> (stored energy is fraction × capacity; the view
/// has no separate Stored_kJ). A ship uses <see cref="ShipPowerView.Stored_kJ"/>,
/// <see cref="ShipPowerView.StoreMax_kJ"/> and <see cref="ShipPowerView.StoredFraction"/>.
/// Charging versus discharging is <see cref="ColonyPowerView.Battery_kW"/> /
/// <see cref="ShipPowerView.Battery_kW"/>: positive is charging, negative is discharging.
/// </summary>
public static class PowerStorage
{
    /// <summary>A pale gold, distinct from the green supply ring and the cyan headroom ring.</summary>
    public static readonly Vector4 Colour = new(0.92f, 0.86f, 0.55f, 1f);

    /// <summary>
    /// A brighter gold for the body outline and the terminal nub, so the cap stays readable
    /// at the entity-card size (radius 22).
    /// </summary>
    public static readonly Vector4 OutlineColour = new(1f, 0.96f, 0.72f, 1f);

    /// <summary>Width of the battery body. About double the original 3.5 px sliver so the nub can have a visible shoulder.</summary>
    public const float BarThickness = 7f;
    public const float BarGap = 4f;

    /// <summary>Stroke of the battery outline (and the nub), in pixels.</summary>
    public const float OutlineThickness = 1f;

    /// <summary>
    /// Height of the terminal nub on top of the battery body, in pixels. Just tall enough
    /// to read at card size (radius 22); the shoulder does the rest of the "this is a battery" work.
    /// </summary>
    public const float NubHeight = 2f;

    /// <summary>Width of the nub as a fraction of <see cref="BarThickness"/> (clamped to at least 4 px).</summary>
    public const float NubWidthFactor = 0.62f;

    public const float MinNubWidth = 4f;

    public static float NubWidth => MathF.Max(MinNubWidth, BarThickness * NubWidthFactor);

    /// <summary>Extra width the outlined bar needs to the right of the rings, or 0 when there is no store.</summary>
    public static float ExtraWidth(bool hasStorage)
        => hasStorage ? BarGap + BarThickness + OutlineThickness * 2f + 2f : 0f;

    public static bool HasStorage(double storeMax_kJ)
        => IsUsable(storeMax_kJ) && storeMax_kJ > 0;

    public static bool HasStorage(ColonyPowerView power) => HasStorage(power.StoreMax_kJ);

    public static bool HasStorage(ShipPowerView power) => HasStorage(power.StoreMax_kJ);

    /// <summary>Stored over capacity, 0..1; 0 when there is no store or the fraction is not finite.</summary>
    public static double Fill(double storedFraction, double storeMax_kJ)
    {
        if (!HasStorage(storeMax_kJ) || !IsUsable(storedFraction))
            return 0;
        return Math.Clamp(storedFraction, 0, 1);
    }

    public static double Fill(ColonyPowerView power)
        => Fill(power.StoredFraction, power.StoreMax_kJ);

    public static double Fill(ShipPowerView power)
        => Fill(power.StoredFraction, power.StoreMax_kJ);

    /// <summary>
    /// Hover text for the store, or null when the entity has no storage. Plain text, not a printf
    /// format. Example: "Storage 42% (1.2 MJ), charging".
    /// </summary>
    public static string? Words(double stored_kJ, double storeMax_kJ, double battery_kW, bool estimate = false,
        double? timeToFullOrEmpty_s = null)
    {
        if (!HasStorage(storeMax_kJ))
            return null;
        double stored = IsUsable(stored_kJ) ? Math.Max(0, stored_kJ) : 0;
        double fraction = Fill(storeMax_kJ > 0 && IsUsable(stored_kJ) ? stored_kJ / storeMax_kJ : 0, storeMax_kJ);
        string text = $"Storage {fraction * 100:0}% ({Stringify.Energy(stored, "0.#")})";
        bool full = fraction >= 0.999;
        if (IsUsable(battery_kW) && battery_kW > 1e-6)
        {
            text += ", charging at " + Stringify.Power(battery_kW);
            if (timeToFullOrEmpty_s is { } t && t > 0)
                text += ", full in " + PowerBars.ShortDuration(t);
        }
        else if (IsUsable(battery_kW) && battery_kW < -1e-6)
        {
            text += ", discharging at " + Stringify.Power(-battery_kW);
            if (timeToFullOrEmpty_s is { } t && t > 0)
                text += ", empty in " + PowerBars.ShortDuration(t);
        }
        else if (full)
            text += ", full";
        if (estimate)
            text += ", estimate";
        return text;
    }

    public static string? Words(ColonyPowerView power, bool includeTime = true)
    {
        if (!HasStorage(power))
            return null;
        double stored = IsUsable(power.StoredFraction) && IsUsable(power.StoreMax_kJ)
            ? Math.Clamp(power.StoredFraction, 0, 1) * power.StoreMax_kJ
            : 0;
        return Words(stored, power.StoreMax_kJ, power.Battery_kW, estimate: !power.HasDispatched,
            timeToFullOrEmpty_s: includeTime ? power.TimeToFullOrEmpty_s : null);
    }

    public static string? Words(ShipPowerView power, bool includeTime = true)
        => Words(power.Stored_kJ, power.StoreMax_kJ, power.Battery_kW,
            timeToFullOrEmpty_s: includeTime ? power.TimeToFullOrEmpty_s : null);

    static bool IsUsable(double value) => double.IsFinite(value);
}
