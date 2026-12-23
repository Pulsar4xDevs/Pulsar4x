using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Pulsar4X.Blueprints;

namespace Pulsar4X.GroundCombat;

/// <summary>Which side of the target the shot comes from.</summary>
public enum GroundAspect { Front, Side, Rear }

public enum GroundExposure
{
    Open,
    /// <summary>Only what stands above the crest or berm in front can be hit. From the side and rear the target is in the open.</summary>
    HullDown,
}

/// <summary>One cell: what the shots of one aspect, exposure and impact speed did.</summary>
/// <param name="SpeedBand">Index in the rules' speed bands, 0 the fastest.</param>
/// <param name="Shots">Shots fired: fewer than the rules' number when the first ones did nothing.</param>
/// <param name="Counts">Shots per set of flags, by the flags' value (<see cref="GroundConditions.Combinations"/> long).</param>
public sealed record DuelRow(GroundAspect Aspect, GroundExposure Exposure, int SpeedBand, double ImpactSpeedMs, int Shots, IReadOnlyList<int> Counts)
{
    /// <summary>Share of the shots, 0..1, that left any of <paramref name="flags"/>.</summary>
    public double ShareWithAny(GroundCondition flags)
        => Shots == 0 ? 0 : (double)Counts.Where((_, value) => ((GroundCondition)value & flags) != 0).Sum() / Shots;

    /// <summary>One hit's result, for a <paramref name="roll"/> in [0, 1).</summary>
    public GroundCondition Draw(double roll)
    {
        int left = (int)(roll * Shots);
        for (int value = 0; value < Counts.Count; value++)
        {
            left -= Counts[value];
            if (left < 0)
                return (GroundCondition)value;
        }
        return GroundCondition.NoEffect;
    }
}

/// <summary>What one round does to one design, from every side, exposure and speed band.</summary>
/// <param name="Key">Hash of everything the table depends on (<see cref="DuelTableSampler.KeyOf"/>).</param>
/// <param name="Coarse">Made by the flat Simple engine: battle reports say so.</param>
/// <param name="Note">Why another engine than the selected one made it, or null.</param>
public sealed record DuelTable(string Key, string RoundId, string DefenderId, string EngineId, string EngineVersion, bool Coarse, string? Note,
    IReadOnlyList<DuelRow> Rows)
{
    /// <summary>The cell for a hit at <paramref name="speedShare"/> of the round's muzzle speed.</summary>
    public DuelRow Row(GroundAspect aspect, GroundExposure exposure, double speedShare, GroundCombatRulesBlueprint rules)
    {
        if (aspect != GroundAspect.Front)
            exposure = GroundExposure.Open;
        int band = rules.SpeedBands.FindIndex(b => speedShare >= b.FromShare);
        return Rows.First(r => r.Aspect == aspect && r.Exposure == exposure && r.SpeedBand == band);
    }

    /// <summary>The whole table as bytes, the same for the same table on every machine.</summary>
    public byte[] ToBytes()
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"{Key}|{RoundId}|{DefenderId}|{EngineId}|{EngineVersion}|{(Coarse ? "coarse" : "full")}|{Note}\n");
        foreach (var r in Rows)
            text.Append(CultureInfo.InvariantCulture, $"{r.Aspect}|{r.Exposure}|{r.SpeedBand}|{r.ImpactSpeedMs:R}|{r.Shots}|{string.Join(",", r.Counts)}\n");
        return Encoding.UTF8.GetBytes(text.ToString());
    }
}
