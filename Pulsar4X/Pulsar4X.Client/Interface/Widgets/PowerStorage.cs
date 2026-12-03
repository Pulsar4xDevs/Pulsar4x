using System;
using System.Numerics;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Interface.Widgets;

/// <summary>
/// Charge level of a colony or ship's energy store, for the thin vertical battery bar beside
/// the power rings (fills bottom to top). A colony uses <see cref="ColonyPowerView.StoredFraction"/> and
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

    public const float BarThickness = 3.5f;
    public const float BarGap = 4f;

    /// <summary>Extra width the bar needs to the right of the rings, or 0 when there is no store.</summary>
    public static float ExtraWidth(bool hasStorage) => hasStorage ? BarGap + BarThickness + 2f : 0f;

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

    public static string? Words(ColonyPowerView power)
    {
        if (!HasStorage(power))
            return null;
        double stored = IsUsable(power.StoredFraction) && IsUsable(power.StoreMax_kJ)
            ? Math.Clamp(power.StoredFraction, 0, 1) * power.StoreMax_kJ
            : 0;
        return Words(stored, power.StoreMax_kJ, power.Battery_kW, estimate: !power.HasDispatched,
            timeToFullOrEmpty_s: power.TimeToFullOrEmpty_s);
    }

    public static string? Words(ShipPowerView power)
        => Words(power.Stored_kJ, power.StoreMax_kJ, power.Battery_kW, timeToFullOrEmpty_s: power.TimeToFullOrEmpty_s);

    static bool IsUsable(double value) => double.IsFinite(value);
}
