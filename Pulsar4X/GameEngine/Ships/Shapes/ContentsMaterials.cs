using System;
using System.Collections.Generic;

namespace Pulsar4X.Ships.Shapes
{
    /// <summary>
    /// Material data for tank and hold contents that have no PartMat profile of their own. Used by
    /// <see cref="MaterialTable.ContentsProfileOf"/>.
    /// </summary>
    public static class ContentsMaterials
    {
        /// <summary>
        /// Propellant mixtures as mass fractions of PartMat ids. Methalox is methane and oxygen at 1:3.333 by mass;
        /// hydrolox is hydrogen and oxygen at 2.7:1 by volume, which with LH2 at 70.85 and LOX at 1141 kg/m^3 is
        /// 191.3:1141 by mass (see materials.json).
        /// </summary>
        public static IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> Mixtures { get; } =
            new Dictionary<string, IReadOnlyDictionary<string, double>>(StringComparer.Ordinal)
            {
                ["methalox"] = new Dictionary<string, double>(StringComparer.Ordinal) { ["methane"] = 1.0, ["lox"] = 3.333 },
                ["hydrolox"] = new Dictionary<string, double>(StringComparer.Ordinal) { ["lh2"] = 2.7 * 70.85, ["lox"] = 1141 },
            };

        /// <summary>
        /// Handbook values for the electric-drive propellants, as liquids (the density is replaced by the cargo's own).
        /// Xenon: cp 340 J/(kg K), k 0.07 W/(m K), melts at 161.4 K. Argon: cp 1117, k 0.12, melts at 83.8 K.
        /// </summary>
        public static IReadOnlyDictionary<string, MaterialProfile> Bulk { get; } =
            new Dictionary<string, MaterialProfile>(StringComparer.Ordinal)
            {
                ["xenon-propellant"] = new("xenon-propellant", 2940, 340, 0.07, 161.4, 0, 0, 0, 0),
                ["argon-propellant"] = new("argon-propellant", 1395, 1117, 0.12, 83.8, 0, 0, 0, 0),
            };

        /// <summary>Loose stored goods with no strength: crates, ore, parts. 1000 kg/m^3 when the density is unknown.</summary>
        public static MaterialProfile Loose(string cargoId, double densityKgM3)
            => new("contents:" + cargoId, densityKgM3 > 0 ? densityKgM3 : 1000, 800, 1.0, 1000, 0, 0, 0.1, 0.1);
    }
}
