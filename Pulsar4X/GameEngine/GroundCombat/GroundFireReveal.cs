using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Blueprints;

namespace Pulsar4X.GroundCombat;

/// <summary>How much a gun gives away those who fire it (<see cref="GroundFireRevealRulesBlueprint"/>).</summary>
internal static class GroundFireReveal
{
    /// <summary>
    /// The calibre that a gun counts as: its bore, also for sabot and buckshot, whose own is smaller, the width between the rails of a railgun, and the diameter of a missile.
    /// A laser has one by the energy of its pulse.
    /// </summary>
    public static double CalibreMm(GroundComponentBlueprint gun, IEnumerable<GroundRoundBlueprint> rounds, GroundFireRevealRulesBlueprint rules)
    {
        var fired = rounds.ToList();
        if (fired.Select(r => r.Beam).FirstOrDefault(b => b != null) is { } beam)
            return rules.LaserMm * Math.Cbrt(beam.EnergyJ / 1000 / rules.LaserKJ);
        foreach (string bore in new[] { "CalibreMm", "BoreMm", "DiameterMm" })
            if (gun.TemplateValues.TryGetValue(bore, out double mm))
                return mm;
        return fired.Select(r => r.CalibreMm).DefaultIfEmpty(0).Max();
    }

    /// <summary>The chance that those who are fired at for a whole beat, at the full rate, spot who fires.</summary>
    /// <param name="seenShare"><see cref="GroundComponentBlueprint.FireSeenShare"/>.</param>
    public static double Chance(double calibreMm, double seenShare, double rangeM, GroundFireRevealRulesBlueprint rules)
    {
        if (calibreMm <= 0)
            return 0;
        double size = calibreMm / rules.ReferenceMm;
        return Math.Min(rules.MostChance, rules.Chance * Math.Pow(size, rules.ChancePower)) * Math.Exp(-rangeM / (rules.FallsOffM * Math.Pow(size, rules.FallsOffPower))) * seenShare;
    }

    /// <summary>What <see cref="GroundClashRulesBlueprint.FiringSpotShare"/> is for a gun, or for a unit with these guns by the one that shows most.</summary>
    public static double SpotShare(double seenShare, GroundClashRulesBlueprint rules) => 1 + (rules.FiringSpotShare - 1) * seenShare;
}
