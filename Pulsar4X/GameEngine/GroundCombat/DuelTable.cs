using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Pulsar4X.Blueprints;

namespace Pulsar4X.GroundCombat;

/// <summary>Which side of the target the shot comes from.</summary>
public enum GroundAspect
{
    Front, Side, Rear,
    /// <summary>From above: a shell that plunges, a missile, a shot from orbit or from the air.</summary>
    Roof,
}

public enum GroundExposure
{
    Open,
    /// <summary>Only what stands above the crest or berm in front can be hit. From the side and rear the target is in the open.</summary>
    HullDown,
}

/// <summary>One cell: what the shots of one aspect, exposure and impact speed did.</summary>
/// <param name="SpeedBand">Index in the rules' speed bands, 0 the fastest.</param>
/// <param name="Shots">Shots fired: fewer than the rules' number when the first ones did nothing.</param>
/// <param name="Counts">Shots per set of flags, by the flags' value (<see cref="GroundConditions.WithoutTanks"/> long, or <see cref="GroundConditions.Combinations"/> when a tank was holed, or one of several sets of tracks, or the head or the processor of a harvester hit).</param>
public sealed record DuelRow(GroundAspect Aspect, GroundExposure Exposure, int SpeedBand, double ImpactSpeedMs, int Shots, IReadOnlyList<int> Counts)
{
    /// <summary>What each shot did, in the order they were fired: one character a shot, '0' plus the flags' value. Empty in a table of an older save.</summary>
    public string Results { get; init; } = "";

    internal static char ResultOf(GroundCondition effect) => (char)('0' + (int)effect);
    internal static GroundCondition EffectOf(char result) => (GroundCondition)(result - '0');

    /// <summary>Share of the shots, 0..1, that left any of <paramref name="flags"/>.</summary>
    public double ShareWithAny(GroundCondition flags)
        => Shots == 0 ? 0 : (double)Counts.Where((_, value) => ((GroundCondition)value & flags) != 0).Sum() / Shots;

    /// <summary>One hit's result, for a <paramref name="roll"/> in [0, 1).</summary>
    public GroundCondition Draw(double roll) => DrawShot(roll).Effect;

    /// <summary>One hit's result and which shot of this row it is, so that the very same one can be fired again: -1 when the row does not know its shots.</summary>
    public (GroundCondition Effect, int Shot) DrawShot(double roll)
    {
        int left = (int)(roll * Shots);
        for (int value = 0; value < Counts.Count; value++)
        {
            if (left < Counts[value])
                return ((GroundCondition)value, ShotWith((GroundCondition)value, left));
            left -= Counts[value];
        }
        return (GroundCondition.NoEffect, -1);
    }

    /// <summary>Of the shots with one result, the one after <paramref name="skip"/> others.</summary>
    int ShotWith(GroundCondition effect, int skip)
    {
        char result = ResultOf(effect);
        for (int shot = 0; shot < Results.Length; shot++)
            if (Results[shot] == result && skip-- == 0)
                return shot;
        return -1;
    }
}

/// <summary>
/// Only the cells of a table for hits from ahead in the open, for the kit designer, which shows no others. They are the same as in the whole
/// table. It is a type of its own, so that nothing that needs a <see cref="DuelTable"/> can be given it.
/// </summary>
/// <param name="Rows">By speed band.</param>
internal sealed record DuelFront(bool Coarse, IReadOnlyList<DuelRow> Rows)
{
    public static DuelFront Of(DuelTable table)
        => new(table.Coarse, table.Rows.Where(r => r is { Aspect: GroundAspect.Front, Exposure: GroundExposure.Open }).OrderBy(r => r.SpeedBand).ToList());
}

/// <summary>What one round does to one design, from every side, exposure and speed band.</summary>
/// <param name="Key">Hash of everything the table depends on (<see cref="DuelTableSampler.KeyOf(GroundRoundBlueprint, GroundTarget)"/>).</param>
/// <param name="Coarse">Made by the flat Simple engine: battle reports say so.</param>
/// <param name="Note">Why another engine than the selected one made it, or null.</param>
public sealed record DuelTable(string Key, string RoundId, string DefenderId, string EngineId, string EngineVersion, bool Coarse, string? Note,
    IReadOnlyList<DuelRow> Rows)
{
    /// <summary>
    /// The cell for a hit at <paramref name="speedShare"/> of the round's muzzle speed. A table of a save from before roofs were sampled
    /// gives its side for its roof.
    /// </summary>
    public DuelRow Row(GroundAspect aspect, GroundExposure exposure, double speedShare, GroundCombatRulesBlueprint rules)
    {
        if (aspect != GroundAspect.Front)
            exposure = GroundExposure.Open;
        if (aspect == GroundAspect.Roof && Rows.All(r => r.Aspect != GroundAspect.Roof))
            aspect = GroundAspect.Side;
        int band = rules.SpeedBands.FindIndex(b => speedShare >= b.FromShare);
        return Rows.First(r => r.Aspect == aspect && r.Exposure == exposure && r.SpeedBand == band);
    }

    /// <summary>The whole table as bytes, the same for the same table on every machine.</summary>
    public byte[] ToBytes()
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"{Key}|{RoundId}|{DefenderId}|{EngineId}|{EngineVersion}|{(Coarse ? "coarse" : "full")}|{Note}\n");
        foreach (var r in Rows)
            text.Append(CultureInfo.InvariantCulture, $"{r.Aspect}|{r.Exposure}|{r.SpeedBand}|{r.ImpactSpeedMs:R}|{r.Shots}|{string.Join(",", r.Counts)}|{r.Results}\n");
        return Encoding.UTF8.GetBytes(text.ToString());
    }
}
