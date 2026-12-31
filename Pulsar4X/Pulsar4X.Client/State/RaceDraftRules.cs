using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulsar4X.Client;

/// <summary>Which of a range's three values the player just changed.</summary>
public enum RangeEdge
{
    Minimum,
    Ideal,
    Maximum,
}

/// <summary>
/// The race builder's rules (plans/scenario-creator.md, "Race builder"): the UI bounds of
/// gravity, pressure and temperature, Min ≤ Ideal ≤ Max, a name and a loaded breathable gas.
/// The bounds are creator limits only; the engine checks none of them.
/// </summary>
public static class RaceDraftRules
{
    /// <summary>The race name buffer size, like the corporation name.</summary>
    public const int NameBytes = 32;

    /// <summary>m/s².</summary>
    /// <summary>Standard gravity, m/s² per g. Gravity is stored in m/s² and shown in g.</summary>
    public const double StandardGravity = 9.80665;

    public const double GravityLower = 0;
    public const double GravityUpper = 30;

    /// <summary>atm.</summary>
    public const double PressureLower = 0;
    public const double PressureUpper = 10;

    /// <summary>°C.</summary>
    public const double TemperatureLower = -150;
    public const double TemperatureUpper = 150;

    /// <summary>The problems that stop <paramref name="race"/> being saved; empty when it is valid.
    /// A null <paramref name="gasSymbols"/> or <paramref name="portraitPackIds"/> skips that check
    /// (the caller has no list to check against).</summary>
    public static List<string> Validate(
        RaceDraft race,
        IEnumerable<string>? gasSymbols,
        IEnumerable<string>? portraitPackIds)
    {
        var problems = new List<string>();

        if (string.IsNullOrWhiteSpace(race.Name))
            problems.Add("Give the race a name.");

        if (gasSymbols != null && !gasSymbols.Contains(race.BreathableGasSymbol ?? ""))
            problems.Add($"The breathable gas '{race.BreathableGasSymbol}' is not a loaded gas.");

        if (portraitPackIds != null && !portraitPackIds.Contains(race.PortraitPack ?? ""))
            problems.Add($"The portrait pack '{race.PortraitPack}' is not loaded.");

        CheckRange(problems, "Gravity", "g", race.GravityMinimum / StandardGravity, race.GravityIdeal / StandardGravity, race.GravityMaximum / StandardGravity, Math.Round(GravityLower / StandardGravity, 2), Math.Round(GravityUpper / StandardGravity, 2));
        CheckRange(problems, "Pressure", "atm", race.PressureMinimum, race.PressureIdeal, race.PressureMaximum, PressureLower, PressureUpper);
        CheckRange(problems, "Temperature", "°C", race.TemperatureMinimum, race.TemperatureIdeal, race.TemperatureMaximum, TemperatureLower, TemperatureUpper);

        return problems;
    }

    private static void CheckRange(List<string> problems, string label, string unit,
        double min, double ideal, double max, double lower, double upper)
    {
        if (!InBounds(min, lower, upper) || !InBounds(ideal, lower, upper) || !InBounds(max, lower, upper))
            problems.Add($"{label} must be between {lower} and {upper} {unit}.");
        if (!(min <= ideal && ideal <= max))
            problems.Add($"{label} needs Min ≤ Ideal ≤ Max.");
    }

    private static bool InBounds(double value, double lower, double upper) => value >= lower && value <= upper;

    /// <summary><paramref name="value"/> held inside lower…upper; NaN becomes lower.</summary>
    public static double Clamp(double value, double lower, double upper)
    {
        if (double.IsNaN(value))
            return lower;
        return Math.Clamp(value, lower, upper);
    }

    /// <summary>Clamps all three values to lower…upper, then restores Min ≤ Ideal ≤ Max by moving
    /// the other two: the value named by <paramref name="changed"/> keeps where the player put it.</summary>
    public static void Normalize(ref double min, ref double ideal, ref double max, RangeEdge changed, double lower, double upper)
    {
        min = Clamp(min, lower, upper);
        ideal = Clamp(ideal, lower, upper);
        max = Clamp(max, lower, upper);

        switch (changed)
        {
            case RangeEdge.Minimum:
                ideal = Math.Max(ideal, min);
                max = Math.Max(max, ideal);
                break;
            case RangeEdge.Maximum:
                ideal = Math.Min(ideal, max);
                min = Math.Min(min, ideal);
                break;
            case RangeEdge.Ideal:
                min = Math.Min(min, ideal);
                max = Math.Max(max, ideal);
                break;
        }
    }
}
