using System;
using System.Collections.Generic;

namespace Pulsar4X.Ships.Shapes
{
    /// <summary>
    /// Which PartMats stand for tank and hold contents whose resource has no PartMat link of its own. Used by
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
        /// The electric-drive propellants, which have no PartMat link of their own: cargo id -> PartMat id (liquid xenon and argon;
        /// the density is replaced by the cargo's own).
        /// </summary>
        public static IReadOnlyDictionary<string, string> Bulk { get; } =
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["xenon-propellant"] = "xenon",
                ["argon-propellant"] = "argon",
            };

        /// <summary>PartMat of loose stored goods with no physics profile of their own (crates, ore, parts): no strength; the density is the cargo's own.</summary>
        public const string LooseGoods = "loose-goods";
    }
}
