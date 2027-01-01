using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Blueprints;

namespace Pulsar4X.Energy;

/// <summary>Makes a <see cref="SolarCellStack"/> out of materials, mixing those that are alloys for the star it is meant for.</summary>
public static class SolarCellTuning
{
    /// <summary>The reference stars, K: an M5 dwarf, the Sun and an A0. The designer's light presets are the same.</summary>
    public const double RedDwarf_K = 3050;
    public const double SunLike_K = 5772;
    public const double BlueStar_K = 9600;

    static readonly double[] AllRounder = { RedDwarf_K, SunLike_K, BlueStar_K };

    /// <summary>
    /// The stars a choice of the designer's "Tuned For" stands for, K. "this-star" is the star whose temperature the design holds.
    /// </summary>
    public static double[] Stars(string tunedFor, double thisStar_K) => tunedFor switch
    {
        "this-star" => new[] { thisStar_K },
        "red-dwarf" => new[] { RedDwarf_K },
        "sun-like" => new[] { SunLike_K },
        "blue-star" => new[] { BlueStar_K },
        "all-rounder" => AllRounder,
        _ => throw new ArgumentException($"Solar cells cannot be tuned for '{tunedFor}'."),
    };

    /// <summary>
    /// The stack of these materials with the best average efficiency under <paramref name="stars_K"/>. Alloys get the whole nm of
    /// their range that is best for it, all of them and the converter together; the other cutoffs are given.
    /// </summary>
    /// <param name="techFactor">What Solar Panel Efficiency makes of a material's quality, 0-1.</param>
    public static SolarCellStack Tune(IReadOnlyList<SolarCellBlueprint> materials, double techFactor, bool converter, double[] stars_K)
    {
        var low = materials.Select(m => m.MinCutoff_nm).ToArray();
        var high = materials.Select(m => m.MaxCutoff_nm).ToArray();
        var cutoffs = low.ToArray();
        var light = stars_K.Select(SolarCellStack.Blackbody).ToArray();

        SolarCellStack Stack() => new(materials.Select((m, i) => new SolarLayer(m.UniqueID, cutoffs[i], m.Quality * techFactor)), converter);

        var best = Stack();
        if (low.SequenceEqual(high))
            return best;

        // A grid over the ranges, then finer ones round the best point of the last, down to 1 nm.
        const int steps = 12;
        double bestPower = -1;
        double[] bestCutoffs = low;
        void Search(int index)
        {
            if (index == cutoffs.Length)
            {
                var stack = Stack();
                double power = light.Sum(stack.Power);
                if (power > bestPower)
                {
                    bestPower = power;
                    best = stack;
                    bestCutoffs = cutoffs.ToArray();
                }
                return;
            }
            double from = low[index], to = high[index];
            int count = (int)Math.Min(steps, Math.Ceiling(to - from));
            for (int i = 0; i <= count; i++)
            {
                cutoffs[index] = count == 0 ? from : Math.Round(from + (to - from) * i / count);
                Search(index + 1);
            }
        }
        while (true)
        {
            Search(0);
            double widest = 0;
            for (int i = 0; i < low.Length; i++)
            {
                widest = Math.Max(widest, high[i] - low[i]);
                double around = Math.Ceiling((high[i] - low[i]) / steps);
                low[i] = Math.Max(materials[i].MinCutoff_nm, bestCutoffs[i] - around);
                high[i] = Math.Min(materials[i].MaxCutoff_nm, bestCutoffs[i] + around);
            }
            if (widest <= steps)
                return best;
        }
    }

    /// <summary>
    /// The cells of a prefab's fold-out panels: of the thin films the faction has, the combination of up to <paramref name="layers"/>
    /// that does best as an all-rounder. Each layer adds its own power.
    /// In the basemod, once cadmium telluride is researched a prefab takes that one layer. It then intentionally gains nothing more
    /// from Solar Cell Materials or Solar Cell Junctions; only Solar Panel Efficiency raises it.
    /// No layers when there is no thin film.
    /// </summary>
    public static SolarCellStack ForPrefab(IEnumerable<SolarCellBlueprint> unlocked, int layers, double techFactor)
    {
        var films = unlocked.Where(m => m.ThinFilm).OrderBy(m => m.UniqueID, StringComparer.Ordinal).ToList();
        var best = new SolarCellStack(Array.Empty<SolarLayer>());
        double bestEfficiency = 0;
        for (int pick = 1; pick < 1 << films.Count; pick++)
        {
            var chosen = films.Where((_, i) => (pick >> i & 1) == 1).ToList();
            if (chosen.Count > layers)
                continue;
            var stack = Tune(chosen, techFactor, converter: false, AllRounder);
            double efficiency = AllRounder.Average(stack.Efficiency);
            if (efficiency > bestEfficiency + 1e-9)
            {
                bestEfficiency = efficiency;
                best = stack;
            }
        }
        return best;
    }
}
