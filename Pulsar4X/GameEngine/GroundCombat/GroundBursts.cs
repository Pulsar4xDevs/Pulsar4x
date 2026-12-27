using System;
using Pulsar4X.Blueprints;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// How far the burst of a shell reaches: what battles, fights inside and the kit designer all go by. A burst has two parts. Its blast (HE) is
/// strong close by and falls off steeply, gets at people who are dug in, and is worth more in a small room. Its fragments (Frag) reach further
/// in the open, and what people have dug or stand behind stops them.
/// <para>A radius is that of the circle in which everybody in full view, who shows a square metre, would have to be hit for as many hits in all
/// as the burst can be expected to make on a group spread over its <see cref="BattleStrikeRulesBlueprint.FootprintM"/>.</para>
/// </summary>
internal static class GroundBursts
{
    /// <summary>Within this of it, the blast kills people in the open: the rule of strikes from orbit and of breaching charges.</summary>
    public static double BlastRadiusM(GroundBurstBlueprint burst, GroundClashRulesBlueprint rules) => rules.Strike.LethalMPerCubeRootKg * Math.Cbrt(burst.BlastKg);

    public static double FragmentRadiusM(GroundBurstBlueprint burst, GroundClashRulesBlueprint rules) => RadiusOf(burst.HitsPerM2, rules);

    /// <summary>
    /// Hits by blast and fragments together on each square metre that the members of a group in the open show, for a shell fired straight. Of the
    /// circle of its blast only <see cref="BattleStrikeRulesBlueprint.DirectBlastShare"/> counts, because the blast falls off on the way to its edge.
    /// </summary>
    public static double HitsPerM2(GroundBurstBlueprint burst, GroundClashRulesBlueprint rules)
    {
        double blast = BlastRadiusM(burst, rules) / rules.Strike.FootprintM;
        return burst.HitsPerM2 + rules.Strike.DirectBlastShare * blast * blast;
    }

    /// <summary>Of a shell fired straight, blast and fragments together.</summary>
    /// <param name="dugIn">The level that those it is fired at are dug in, 0 to 3.</param>
    public static double DirectRadiusM(GroundBurstBlueprint burst, GroundClashRulesBlueprint rules, int dugIn = 0) => RadiusOf(HitsPerM2(burst, rules) * burst.DugInShare[dugIn], rules);

    /// <summary>Of a lobbed shell, on people in the open: that of its blast or its fragments, whichever reaches further.</summary>
    public static double LobbedRadiusM(GroundBurstBlueprint burst, GroundClashRulesBlueprint rules) => Math.Max(BlastRadiusM(burst, rules), FragmentRadiusM(burst, rules));

    /// <summary>The share of the people within <see cref="LobbedRadiusM"/> who are hit: what they have dug helps more against fragments.</summary>
    public static double LobbedExposure(GroundBurstBlueprint burst, GroundClashRulesBlueprint rules, int dugIn)
        => FragmentRadiusM(burst, rules) > BlastRadiusM(burst, rules) ? burst.DugInShare[dugIn] : rules.Strike.DugInExposure[dugIn];

    /// <summary>How many times as much the blast of a shell does in a room as in the open: the walls of a small one throw it back, those of a hall hardly do.</summary>
    public static double EnclosedBlast(double volumeM3, GroundInteriorRulesBlueprint rules) => 1 + (rules.EnclosedBlast - 1) * Math.Min(1, rules.EnclosedUpToM3 / volumeM3);

    static double RadiusOf(double hitsPerM2, GroundClashRulesBlueprint rules) => rules.Strike.FootprintM * Math.Sqrt(hitsPerM2);
}
