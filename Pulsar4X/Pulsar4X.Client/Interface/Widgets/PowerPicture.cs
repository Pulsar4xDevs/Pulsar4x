using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Interface.Widgets;

/// <summary>How a colony or ship stands for power, the least serious first.</summary>
public enum PowerState { Enough, Charging, OnBatteries, ShortAtNight, Short, None }

/// <summary>
/// A colony's or a ship's power in the few figures a player needs: what it can use, what it needs, and how it stands
/// (docs/design/ui-power-window.md). <paramref name="Usable_kW"/> is after a colony's grid loss.
/// <paramref name="FlatOut_kW"/> is the need with everything running at once. <paramref name="BatteryTime_s"/> is how long until
/// the batteries are full or empty, or null when they are doing neither. <paramref name="EmptyFuel"/> names the fuel of a plant that
/// stands still without it.
/// </summary>
public sealed record PowerPicture(bool Ship, double Usable_kW, double Need_kW, double FlatOut_kW, PowerState State, bool HasBatteries = false,
    double? BatteryTime_s = null, string? EmptyFuel = null)
{
    const double Eps = 1e-6;

    public double Spare_kW => Math.Max(0, Usable_kW - Need_kW);
    public double Missing_kW => Math.Max(0, Need_kW - Usable_kW);
    /// <summary>Usable over needed, 0..1; 1 when nothing needs power.</summary>
    public double Share => Need_kW > 0 ? Math.Clamp(Usable_kW / Need_kW, 0, 1) : 1;

    /// <summary>The player should look here. A ship on its batteries is only under way; a colony on them is running down.</summary>
    public bool NeedsYou => State is PowerState.ShortAtNight or PowerState.Short or PowerState.None || (State == PowerState.OnBatteries && !Ship);

    public static PowerPicture Of(ColonyPowerView p)
    {
        double missing = p.Demand_kW - p.Delivered_kW;
        // Solar farms can make enough over a whole day and still leave the night dark: the daily pass says who went short.
        bool dark = p.Plants.Any(x => x.Kind == "Solar") && p.Tiers.Any(t => t.Demand_kW > Eps && t.Satisfaction < 0.995);
        var state = missing <= Eps ? (dark ? PowerState.ShortAtNight : PowerState.Enough)
            : Covers(PowerStorage.Fill(p) > 0, p.MaxDischarge_kW, missing) ? PowerState.OnBatteries
            : p.Delivered_kW <= Eps ? PowerState.None : PowerState.Short;
        return new PowerPicture(false, p.Delivered_kW, p.Demand_kW, ColonyPowerTotals.PotentialLoad_kW(p), state, p.StoreMax_kJ > 0,
            state == PowerState.OnBatteries ? Lasts_s(p.StoredFraction * p.StoreMax_kJ, missing) : p.TimeToFullOrEmpty_s,
            p.Plants.FirstOrDefault(x => x.Kind == "Fuel" && x.Output_kW <= Eps && x.FuelName != null
                && p.Fuel.Any(f => f.FuelName == x.FuelName && f.Stock_kg <= Eps))?.FuelName?.ToLowerInvariant());
    }

    /// <summary>How long a charge makes up what is missing now. The view's own figure is of the last day's average, which may have been half a day.</summary>
    static double Lasts_s(double stored_kJ, double missing_kW) => stored_kJ / missing_kW;

    /// <summary>Whether the batteries can make up what is missing: they hold something, and can give it fast enough.</summary>
    static bool Covers(bool charged, double maxDischarge_kW, double missing_kW)
        => charged && (maxDischarge_kW <= 0 || maxDischarge_kW >= missing_kW);

    public static PowerPicture Of(ShipPowerView p)
    {
        double need = ShipPowerTotals.Demand_kW(p);
        var state = p.LoadsWaitOnCharge ? PowerState.Charging
            : need - p.Generation_kW <= Eps ? PowerState.Enough
            : Covers(p.Stored_kJ > Eps, p.MaxDischarge_kW, need - p.Generation_kW) ? PowerState.OnBatteries
            : p.Generation_kW <= Eps ? PowerState.None : PowerState.Short;
        return new PowerPicture(true, p.Generation_kW, need, ShipPowerTotals.PotentialLoad_kW(p), state, p.StoreMax_kJ > 0,
            state == PowerState.OnBatteries ? Lasts_s(p.Stored_kJ, need - p.Generation_kW) : p.TimeToFullOrEmpty_s,
            p.Sources.FirstOrDefault(s => s.FuelName != null && s.FuelRemaining_kg <= Eps)?.FuelName?.ToLowerInvariant());
    }
}

/// <summary>The Power window's words: everyday ones, with figures of three digits at most. ImGui-free.</summary>
public static class PowerWords
{
    /// <summary>"0 kW", "55 W", "527 kW", "4.1 MW": three digits at most, one of them after the point.</summary>
    public static string Kw(double kW)
    {
        if (!double.IsFinite(kW) || Math.Abs(kW) < 0.0005)
            return "0 kW";
        double value = Math.Abs(kW) * 1000;
        string[] units = { "W", "kW", "MW", "GW", "TW", "PW" };
        int unit = 0;
        // 999.6 rounds to 1000, so it goes up a unit too.
        while (value >= 999.5 && unit < units.Length - 1)
        {
            value /= 1000;
            unit++;
        }
        return (kW < 0 ? "-" : "") + value.ToString(value >= 99.95 ? "0" : "0.#") + " " + units[unit];
    }

    /// <summary>A length of time in one everyday unit: "12 minutes", "5 hours", "40 days", "6.8 years".</summary>
    public static string Span(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0)
            return "a long time";
        double minutes = seconds / 60, hours = minutes / 60, days = hours / 24, years = days / 365.25;
        if (years >= 2) return years >= 10 ? $"{years:N0} years" : $"{years:0.#} years";
        if (days >= 2) return $"{days:0} days";
        if (hours >= 2) return $"{hours:0} hours";
        if (minutes >= 1.5) return $"{minutes:0} minutes";
        return "a minute";
    }

    static string Percent(double share) => $"{Math.Clamp(share, 0, 1) * 100:0}%";

    /// <summary>The state in two or three words, for a pill.</summary>
    public static string Short(PowerState state) => state switch
    {
        PowerState.Enough => "Enough power",
        PowerState.Charging => "Charging",
        PowerState.OnBatteries => "On batteries",
        PowerState.ShortAtNight => "Short at night",
        PowerState.Short => "Short of power",
        _ => "No power",
    };

    /// <summary>The one sentence that says how the place stands.</summary>
    public static string Headline(PowerPicture p) => p.State switch
    {
        PowerState.Charging => "Filling its batteries first" + (p.BatteryTime_s is { } full ? $": {Span(full)} to go" : ""),
        PowerState.OnBatteries => (p.Usable_kW < p.Need_kW * 0.01 ? "Running on its batteries alone" : $"Its batteries are covering {Kw(p.Missing_kW)}")
            + (p.BatteryTime_s is { } empty ? $": about {Span(empty)} left" : ""),
        PowerState.ShortAtNight => "Enough by day, but short of power at night",
        PowerState.Short => $"{Kw(p.Missing_kW)} short: it has {Percent(p.Share)} of what it needs",
        PowerState.None => "It has no power at all",
        _ when p.Need_kW <= 0 => "Nothing here is using power",
        _ when p.Spare_kW < p.Usable_kW * 0.1 => $"Enough power, but only {Kw(p.Spare_kW)} to spare",
        _ => $"Enough power, with {Kw(p.Spare_kW)} to spare",
    };

    /// <summary>What is wrong, for a small tile: "3.1 MW missing", "14 hours left".</summary>
    public static string Note(PowerPicture p) => p.State switch
    {
        PowerState.OnBatteries when p.BatteryTime_s is { } left => $"{Span(left)} left",
        PowerState.Short => $"{Kw(p.Missing_kW)} missing",
        _ => Short(p.State),
    };

    /// <summary>What would happen with everything running at once; empty when there is enough for that, or not even enough now.</summary>
    public static string FlatOut(PowerPicture p)
    {
        if (p.FlatOut_kW <= Math.Max(p.Usable_kW, p.Need_kW * 1.02 + 0.001) || p.Missing_kW > 0)
            return "";
        string when = p.Ship ? "With the engines and everything else on" : "With every facility busy";
        return $"{when} it would need {Kw(p.FlatOut_kW)}: "
            + (p.Ship && p.HasBatteries ? $"{Kw(p.FlatOut_kW - p.Usable_kW)} of it from the batteries." : $"{Kw(p.FlatOut_kW - p.Usable_kW)} too much.");
    }

    /// <summary>What to do about it: title, body. Null when nothing needs doing.</summary>
    public static (string Title, string Body)? Advice(PowerPicture p) => p.State switch
    {
        PowerState.OnBatteries or PowerState.Short or PowerState.None when p.EmptyFuel != null && (p.NeedsYou || p.State != PowerState.OnBatteries)
            => ($"Out of {p.EmptyFuel}", p.Ship ? "Its power plant has stopped. Refuel the ship to start it again."
                : p.State == PowerState.OnBatteries ? "Its power plant has stopped. Bring some in before the batteries run out."
                : "Its power plant has stopped. Bring some in to start it again; until then, whatever is last in line goes without first."),
        PowerState.ShortAtNight => ("Solar farms stop at night",
            "Batteries would carry the colony through, or a plant that burns fuel. Until then, whatever is last in line slows down."),
        PowerState.OnBatteries when !p.Ship => ("This will not last", "Build another power plant before the batteries run out."),
        PowerState.Short or PowerState.None when !p.Ship => ("Work is slowing down",
            "Whatever is last in line below goes without first. Build another power plant, or change the order to protect what matters most."),
        PowerState.Short or PowerState.None => ("Some systems are going without",
            "Whatever is last in line below goes without first. Refit the ship with a bigger power plant."),
        _ => null,
    };

    /// <summary>A line of what uses power that gets too little: "Getting 31% of what it needs", "Getting no power".</summary>
    public static string Getting(double share) => share < 0.005 ? "Getting no power" : $"Getting {Percent(share)} of what it needs";

    /// <summary>What the batteries are doing, in words. <paramref name="solar"/>: the colony has solar power, the only kind that fills a colony's batteries.</summary>
    public static string Batteries(double battery_kW, double storedFraction, double storeMax_kJ, double maxDischarge_kW, double need_kW,
        double? time_s, bool ship, bool solar)
    {
        double level = Math.Clamp(storedFraction, 0, 1);
        if (battery_kW > 1e-6 && level < 0.995)
            return "Filling up" + (time_s is { } full ? $": full in {Span(full)}" : "");
        if (battery_kW < -1e-6 && level > 0.001)
            return "In use" + (time_s is { } empty ? $": empty in {Span(empty)}" : "");
        if (level <= 0.001)
            return ship ? "Empty: they fill when there is power to spare"
                : solar ? "Empty: only spare solar power fills them" : "Empty: only solar power fills them, and there is none here";
        if (need_kW <= 0 || maxDischarge_kW <= 0)
            return level >= 0.995 ? "Full" : "Ready";
        // They give no more than their limit, so they carry everything only when that covers the need.
        double gives = Math.Min(need_kW, maxDischarge_kW);
        string span = Span(level * storeMax_kJ / gives);
        return gives >= need_kW ? $"Could run everything here for {span}" : $"Could add {Kw(gives)} for {span}";
    }

    /// <summary>A solar farm's day or night, from the server's status ("Night (occluded), dawn in 9.4 d").</summary>
    public static string Sun(string? status) => status switch
    {
        null => "Runs on sunlight",
        "Day (sun never sets)" => "The sun never sets here",
        "Night (occluded, no sunrise)" => "The sun never reaches it",
        _ => status.Replace("Night (occluded), dawn in", "Night now, sunrise in").Replace("Day, sets in", "Day now, sunset in")
            .Replace(" in 0 h", " within minutes"),
    };

    /// <summary>What a group in a colony's priority order is called here, by its rank.</summary>
    public static string UseName(ColonyPowerPriorityGroup group) => group.Entry switch
    {
        PowerPriorityEntry.Control => "Command and sensors",
        PowerPriorityEntry.Storage => "Warehouses",
        PowerPriorityEntry.BatteryDischarge => "Batteries help from here down",
        PowerPriorityEntry.BatteryCharge => "Batteries fill up here",
        _ => group.Name,
    };

    /// <summary>A consumer line: "Life support for 80,000 people", "3 x Factory", "Refinery".</summary>
    public static string Consumer(ColonyPowerConsumerRow c, long colonists)
        => c.DesignId == LifeSupportRows.RowId ? $"Air, heat and water for {colonists:N0} people" : c.Count > 1 ? $"{c.Count:N0} x {c.Name}" : c.Name;

    /// <summary>
    /// What a day's loads got, kW: the plants' power less what went into the batteries, plus what the batteries gave. The sample's
    /// Delivered is the plants' alone, so a day carried by the batteries is not a short one.
    /// </summary>
    public static double Got_kW(ColonyPowerSampleView day)
        => Math.Clamp(day.Delivered_kW - day.Charge_kW + day.Discharge_kW, 0, Math.Max(0, day.Demand_kW));

    /// <summary>True on a day the loads got less than they needed (half a percent is rounding).</summary>
    public static bool WentShort(ColonyPowerSampleView day) => Got_kW(day) < day.Demand_kW * 0.995 - 1e-6;

    /// <summary>
    /// A ship's uneven stretches as the means of up to <paramref name="most"/> even ones, for a graph: none is under ten minutes, so the
    /// second a warp bubble takes does not dwarf the rest. Empty with under two of them.
    /// </summary>
    public static List<ShipPowerSampleView> Even(IReadOnlyList<ShipPowerSampleView> history, int most = 120)
    {
        var even = new List<ShipPowerSampleView>();
        if (history.Count == 0)
            return even;
        var end = history[^1].To;
        var start = history[0].From;
        if ((end - start).TotalDays > 10)
            start = end.AddDays(-10);
        int count = (int)Math.Min(most, (end - start).TotalMinutes / 10);
        if (count < 2)
            return even;
        var step = (end - start) / count;
        for (int i = 0; i < count; i++)
        {
            var (from, to) = (start + step * i, i == count - 1 ? end : start + step * (i + 1));
            var sum = new ShipPowerSampleView(from, to, 0, 0, 0, 0, 0, 0, 0, 0, 0);
            foreach (var h in history)
            {
                double part = ((h.To < to ? h.To : to) - (h.From > from ? h.From : from)).TotalSeconds / step.TotalSeconds;
                if (part > 0)
                    sum = sum with
                    {
                        Solar = sum.Solar + h.Solar * part, Isotopes = sum.Isotopes + h.Isotopes * part, Reactor = sum.Reactor + h.Reactor * part,
                        Cells = sum.Cells + h.Cells * part, Batteries = sum.Batteries + h.Batteries * part, LifeSupport = sum.LifeSupport + h.LifeSupport * part,
                        Engines = sum.Engines + h.Engines * part, Sensors = sum.Sensors + h.Sensors * part, OtherLoads = sum.OtherLoads + h.OtherLoads * part,
                    };
            }
            even.Add(sum);
        }
        return even;
    }

    /// <summary>The line under the window's title when nothing is short: that, and where there is room to build.</summary>
    public static string AllWell(string? roomiest, double spare_kW)
        => "Everything you own has enough power." + (roomiest != null && spare_kW > 0 ? $" Most room to build: {roomiest}, {Kw(spare_kW)} to spare." : "");
}
