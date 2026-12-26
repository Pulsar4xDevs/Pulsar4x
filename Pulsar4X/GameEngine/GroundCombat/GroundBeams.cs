using System;
using System.Collections.Generic;
using Pulsar4X.Blueprints;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// Lasers against smoke. A duel table has a laser's hits at the energy shares of its speed bands. A hit with any other share is drawn from the
/// bands on both sides of it, the nearer one the oftener, so that a laser gets weaker evenly as the smoke gets thicker.
/// </summary>
internal static class GroundBeams
{
    /// <summary>The share of a laser's energy that gets through smoke of 0 to 100.</summary>
    public static double Through(double smoke, GroundSmokeRulesBlueprint rules) => Share(rules.BeamShare, smoke);

    /// <summary>What a curve of the smoke rules gives for smoke of 0 to 100; 1 without a curve.</summary>
    public static double Share(List<GroundSmokeRulesBlueprint.PointBlueprint> curve, double smoke)
    {
        if (curve.Count == 0)
            return 1;
        for (int i = 0; i < curve.Count; i++)
            if (smoke <= curve[i].Smoke)
                return i == 0 ? curve[0].Share : curve[i - 1].Share + (curve[i].Share - curve[i - 1].Share) * (smoke - curve[i - 1].Smoke) / (curve[i].Smoke - curve[i - 1].Smoke);
        return curve[^1].Share;
    }

    /// <summary>The band that a hit with this share of the energy is drawn from, for a <paramref name="roll"/> in [0, 1).</summary>
    public static int Band(double share, IReadOnlyList<GroundCombatRulesBlueprint.SpeedBandBlueprint> bands, double roll)
    {
        for (int band = 0; band + 1 < bands.Count; band++)
        {
            double upper = bands[band].SampledShare, lower = bands[band + 1].SampledShare;
            if (share > lower)
                return roll * (upper - lower) < share - lower ? band : band + 1;
        }
        return bands.Count - 1;
    }

    /// <summary>With less energy than the last band's, so many of the hits do anything at all.</summary>
    public static double HitShare(double share, IReadOnlyList<GroundCombatRulesBlueprint.SpeedBandBlueprint> bands) => Math.Min(1, share / bands[^1].SampledShare);
}
