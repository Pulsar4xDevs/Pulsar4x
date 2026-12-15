using System;
using System.Collections.Generic;

namespace Pulsar4X.Ships.Shapes
{
    /// <summary>
    /// Which PartMats stand for tank and hold contents whose resource has no PartMat link of its own. Used by
    /// <see cref="MaterialTable.ContentsProfileOf"/>. A bipropellant (methalox, hydrolox, rp-1) is not here: its parts are data,
    /// <see cref="Pulsar4X.Blueprints.ProcessedMaterialBlueprint.Composition"/>.
    /// </summary>
    public static class ContentsMaterials
    {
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
