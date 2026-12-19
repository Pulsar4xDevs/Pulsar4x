using System.Collections.Generic;
using Pulsar4X.DataStructures;

namespace Pulsar4X.Blueprints
{
    public class MineralBlueprint : Blueprint
    {
        public string Name { get; set; }
        public string Description { get; set; }
        public string CargoTypeID { get; set; }
        /// <summary>
        /// The engine roles this entry plays, by <see cref="Pulsar4X.Api.CoreIds"/> name (e.g. "food", "ship-assembly"):
        /// the engine finds the entry by role, so a mod may give it another id (docs/plans/mod-data-coupling.md, step 5).
        /// Optional: an entry whose id is the role name plays it untagged.
        /// </summary>
        public List<string>? Roles { get; set; }
        public long MassPerUnit { get; set; }
        public double VolumePerUnit { get; set; }
        public Dictionary<BodyType, double> Abundance { get; set; }

        /// <summary>
        /// Extraction energy, kWh per kg, for its embodied energy and mineral prices. Optional: null is
        /// EmbodiedEnergy.DefaultExtraction_kWhPerKg (0.05). This is not the mine's installed draw;
        /// a surface mine draws 1 kWh per kg (see the dedicated-mine Power Draw).
        /// </summary>
        public double? ExtractionEnergy { get; set; }

        /// <summary>
        /// Other minerals this one yields when mined as a dedicated primary, as a fraction of the
        /// primary amount (for example 0.25). Keys are mineral UniqueIDs. Empty when there are none.
        /// Used by <c>MineRateDict</c> / <c>MineRateFactor</c>.
        /// </summary>
        public Dictionary<string, double> ByProducts { get; set; } = new();

        /// <summary>
        /// Optional per-layer abundance multipliers applied to <see cref="Abundance"/>.
        /// Keys are layer names: "Mantle", "Seabed". Missing means 1.0 for Mantle and 0 for Seabed.
        /// </summary>
        public Dictionary<string, double>? LayerAbundance { get; set; }

        public string PartMatUniqueID { get; set; }
    }
}
