using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulsar4X.Client;

/// <summary>The parts of a draft the scenario creator can randomise on their own.</summary>
public enum ScenarioRandomPart
{
    Stats = 1,
    Name = 2,
    Portrait = 3,
    Gas = 4,
    Start = 5,
    Seed = 6,
}

/// <summary>
/// The scenario creator's randomise buttons without ImGui (plans/scenario-creator.md, "Randomise").
/// Each part draws from its own generator, seeded from the draft's <see cref="ScenarioDraft.RandomSeed"/>,
/// the part and a roll number, so re-rolling one part leaves the others alone, and the same seed
/// always gives the same draft. <see cref="PortraitRng"/> keeps the results the same on every runtime.
/// </summary>
public static class ScenarioRandomiser
{
    /// <summary>The corporation name and abbreviation sizes the creator window's buffers take.</summary>
    public const int FactionNameBytes = 31;
    public const int FactionAbbreviationBytes = 5;

    /// <summary>What used to be "random": a randomly generated start system, with no body.</summary>
    public const string RandomSystem = "random";

    private static readonly string[] SpeciesSyllables =
    {
        "ka", "zor", "th", "al", "ox", "vel", "ri", "nar", "qu", "esh", "ti", "mor",
        "ae", "lun", "dra", "sei", "gol", "um", "phe", "rax", "is", "tor", "ven", "yl",
    };

    private static readonly string[] FactionFirstWords =
    {
        "Helion", "Starward", "Deepline", "Corona", "Vanguard", "Meridian", "Outer",
        "Zenith", "Aurora", "Halcyon", "Ironclad", "Polaris", "Nova", "Farreach",
    };

    private static readonly string[] FactionSecondWords =
    {
        "Consortium", "Collective", "Combine", "Holdings", "Ventures", "Syndicate",
        "Industries", "Compact", "Enterprises", "Union", "Trust", "Expanse",
    };

    /// <summary>The seed of <paramref name="part"/>'s generator for roll <paramref name="roll"/>
    /// (0 is the roll "Randomise all" uses; each press of a part's button moves to the next).</summary>
    public static int PartSeed(int randomSeed, ScenarioRandomPart part, int roll)
    {
        var rng = new PortraitRng(randomSeed);
        uint mixed = rng.NextUInt() + (uint)part * 0x9E3779B9u;
        var partRng = new PortraitRng(unchecked((int)mixed));
        return unchecked((int)(partRng.NextUInt() + (uint)roll * 0x85EBCA6Bu));
    }

    /// <summary>The seed "Randomise all" and "New seed" move to from <paramref name="randomSeed"/>.</summary>
    public static int NextSeed(int randomSeed)
        => PartSeed(randomSeed, ScenarioRandomPart.Seed, 0);

    /// <summary>A new seed, then every part from it.</summary>
    public static void RandomiseAll(ScenarioDraft draft, RaceDraft baseRace, NewGameCatalog? catalog, IReadOnlyList<string>? portraitPackIds)
    {
        draft.RandomSeed = NextSeed(draft.RandomSeed);
        RollAll(draft, baseRace, catalog, portraitPackIds);
    }

    /// <summary>Every part from the draft's current seed (roll 0), so a seed typed in gives the
    /// same draft every time.</summary>
    public static void RollAll(ScenarioDraft draft, RaceDraft baseRace, NewGameCatalog? catalog, IReadOnlyList<string>? portraitPackIds)
    {
        RandomiseStats(draft, baseRace);
        RandomiseName(draft);
        RandomisePortrait(draft, portraitPackIds);
        if (catalog != null)
        {
            RandomiseGas(draft, catalog);
            RandomiseStart(draft, catalog);
        }
    }

    /// <summary>Gravity, pressure and temperature spread around <paramref name="baseRace"/>. The
    /// base Ideal always stays inside Min…Max, so the base start body stays livable, and every value
    /// stays inside the race builder's bounds.</summary>
    public static void RandomiseStats(ScenarioDraft draft, RaceDraft baseRace, int roll = 0)
    {
        var rng = new PortraitRng(PartSeed(draft.RandomSeed, ScenarioRandomPart.Stats, roll));
        var race = draft.Race;

        (race.GravityMinimum, race.GravityIdeal, race.GravityMaximum) = SpreadRange(ref rng,
            baseRace.GravityMinimum, baseRace.GravityIdeal, baseRace.GravityMaximum,
            1.0, RaceDraftRules.GravityLower, RaceDraftRules.GravityUpper);
        (race.PressureMinimum, race.PressureIdeal, race.PressureMaximum) = SpreadRange(ref rng,
            baseRace.PressureMinimum, baseRace.PressureIdeal, baseRace.PressureMaximum,
            0.1, RaceDraftRules.PressureLower, RaceDraftRules.PressureUpper);
        (race.TemperatureMinimum, race.TemperatureIdeal, race.TemperatureMaximum) = SpreadRange(ref rng,
            baseRace.TemperatureMinimum, baseRace.TemperatureIdeal, baseRace.TemperatureMaximum,
            5.0, RaceDraftRules.TemperatureLower, RaceDraftRules.TemperatureUpper);
    }

    /// <summary>A species name from the syllable list, and a corporation name and abbreviation that
    /// fit the window's buffers.</summary>
    public static void RandomiseName(ScenarioDraft draft, int roll = 0)
    {
        var rng = new PortraitRng(PartSeed(draft.RandomSeed, ScenarioRandomPart.Name, roll));

        int syllables = 2 + rng.Next(2);
        string species = "";
        for (int i = 0; i < syllables; i++)
            species += SpeciesSyllables[rng.Next(SpeciesSyllables.Length)];
        draft.Race.Name = char.ToUpperInvariant(species[0]) + species.Substring(1);

        string first = FactionFirstWords[rng.Next(FactionFirstWords.Length)];
        string second = FactionSecondWords[rng.Next(FactionSecondWords.Length)];
        draft.FactionName = first + " " + second;
        draft.FactionAbbreviation = first.Substring(0, 2).ToUpperInvariant() + second.Substring(0, 1).ToUpperInvariant();
    }

    /// <summary>A pack from the loaded portrait packs; unchanged when none are loaded.</summary>
    public static void RandomisePortrait(ScenarioDraft draft, IReadOnlyList<string>? portraitPackIds, int roll = 0)
    {
        if (portraitPackIds == null || portraitPackIds.Count == 0)
            return;
        var rng = new PortraitRng(PartSeed(draft.RandomSeed, ScenarioRandomPart.Portrait, roll));
        draft.Race.PortraitPack = portraitPackIds[rng.Next(portraitPackIds.Count)];
    }

    /// <summary>A breathable gas from the catalog's gases; unchanged when there are none.</summary>
    public static void RandomiseGas(ScenarioDraft draft, NewGameCatalog catalog, int roll = 0)
    {
        if (catalog.Gases.Count == 0)
            return;
        var rng = new PortraitRng(PartSeed(draft.RandomSeed, ScenarioRandomPart.Gas, roll));
        draft.Race.BreathableGasSymbol = catalog.Gases[rng.Next(catalog.Gases.Count)].Id;
    }

    /// <summary>A start system and body, and a start colony, from the catalog. The system is one of
    /// the scenario's included systems that has a starting body (any system with one when none of the
    /// included ones has); "random" with no body only when no system has a starting body.</summary>
    public static void RandomiseStart(ScenarioDraft draft, NewGameCatalog catalog, int roll = 0)
    {
        var rng = new PortraitRng(PartSeed(draft.RandomSeed, ScenarioRandomPart.Start, roll));

        var startable = catalog.Systems.Where(s => s.StartingBodies.Count > 0).ToList();
        var included = startable.Where(s => catalog.IncludedSystemIds.Contains(s.Id)).ToList();
        var systems = included.Count > 0 ? included : startable;
        if (systems.Count > 0)
        {
            var system = systems[rng.Next(systems.Count)];
            draft.System = system.Id;
            draft.Body = system.StartingBodies[rng.Next(system.StartingBodies.Count)].Id;
        }
        else
        {
            draft.System = RandomSystem;
            draft.Body = "";
        }

        if (catalog.Colonies.Count > 0)
            draft.Colony = catalog.Colonies[rng.Next(catalog.Colonies.Count)].Id;
    }

    /// <summary>A Min, Ideal, Max spread around a base range. The Ideal moves by up to a quarter of
    /// the base half-width; Min and Max sit 50–150% of the base distances beyond both Ideals (at
    /// least <paramref name="minimumSpread"/> wide), so both the new and the base Ideal are inside.
    /// Rounded to hundredths, outwards for Min and Max, and held inside lower…upper.</summary>
    private static (double Min, double Ideal, double Max) SpreadRange(ref PortraitRng rng,
        double baseMin, double baseIdeal, double baseMax, double minimumSpread, double lower, double upper)
    {
        double below = Math.Max(baseIdeal - baseMin, minimumSpread);
        double above = Math.Max(baseMax - baseIdeal, minimumSpread);

        double ideal = baseIdeal + (rng.NextSingle() * 2 - 1) * 0.25 * (below + above) / 2;
        ideal = Math.Round(ideal, 2);
        double min = Math.Min(ideal, baseIdeal) - below * (0.5 + rng.NextSingle());
        double max = Math.Max(ideal, baseIdeal) + above * (0.5 + rng.NextSingle());
        min = Math.Floor(min * 100) / 100;
        max = Math.Ceiling(max * 100) / 100;

        return (RaceDraftRules.Clamp(min, lower, upper),
                RaceDraftRules.Clamp(ideal, lower, upper),
                RaceDraftRules.Clamp(max, lower, upper));
    }
}
