using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Blueprints;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// What medics and mechanics do (<see cref="GroundComponentBlueprint.MedicalCare"/>, <see cref="GroundComponentBlueprint.RepairSkill"/>). In a
/// clash they only keep what is hit from being lost for good (<see cref="GroundCondition.Stabilised"/>), and nobody comes back in it. Between
/// clashes and after the battle they bring some of it back.
/// </summary>
internal static class GroundCare
{
    /// <summary>Who can still look after others: a person who is not hurt, or a vehicle that is not knocked out.</summary>
    internal static bool Able(ClashRunner.Piece piece, GroundCondition condition)
        => piece.IsPerson ? condition == GroundCondition.NoEffect : (condition & GroundCondition.Out) == 0;

    /// <summary>The care for people, or for vehicles, that the members of some groups have who are able to give it.</summary>
    internal static double Of(IEnumerable<GroupState> groups, bool people, ClashRunner runner)
        => groups.SelectMany(g => g.Members.Select(m => (Piece: runner.PieceOf(m.DesignId, g.Techs), m.Condition, m.Count))).Where(m => Able(m.Piece, m.Condition))
            .Sum(m => m.Count * (people ? m.Piece.MedicalCare : m.Piece.RepairSkill));

    /// <summary>How well so much care covers so many who may need it, 0 to 1. The first medic does more than the second.</summary>
    internal static double Coverage(double care, double of)
    {
        if (care <= 0 || of <= 0)
            return 0;
        double without = 1 - Math.Min(1, care / of);
        return 1 - without * without;
    }

    /// <summary>In a clash: the care of the member's own group, and on top of it some of that of the other groups of its side.</summary>
    internal static double InClash(double own, double inGroup, double others, double onSide, GroundCareRulesBlueprint rules)
    {
        double near = Coverage(own, inGroup);
        return near + (1 - near) * rules.SupportShare * Coverage(others, onSide);
    }

    /// <summary>After a clash: how well the wounded are looked after, 0 to 1, with the medicine that there is for it.</summary>
    /// <param name="supplies">What there is; what they use is taken from it.</param>
    internal static double AfterClash(double care, int wounded, ref double supplies, GroundBattleRulesBlueprint rules)
    {
        double coverage = Coverage(care, wounded), wanted = coverage * wounded * rules.WoundedKg;
        if (wanted <= 0)
            return coverage;
        double used = Math.Min(supplies, wanted);
        supplies -= used;
        return coverage * (rules.CareWithoutSupplies + (1 - rules.CareWithoutSupplies) * used / wanted);
    }
}
