using System.Collections.Generic;
using Pulsar4X.DataStructures;

namespace Pulsar4X.Blueprints
{
    public class ProcessedMaterialBlueprint : Blueprint
    {
        public string Name { get; set; }
        public Dictionary<string, string> Formulas { get; set;}
        public Dictionary<string, long> ResourceCosts { get; set; }
        public long IndustryPointCosts { get; set; }

        /// <summary>
        /// Refining energy of one batch (OutputAmount units), kWh, charged at the refinery as the
        /// job runs. Optional: null falls back to IP x the industry type's EnergyPerPoint.
        /// </summary>
        public double? EnergyCost { get; set; }
        public string IndustryTypeID { get; set; }
        /// <summary>
        /// The engine roles this entry plays, by <see cref="Pulsar4X.Api.CoreIds"/> name (e.g. "food", "ship-assembly"):
        /// the engine finds the entry by role, so a mod may give it another id (docs/plans/mod-data-coupling.md, step 5).
        /// Optional: an entry whose id is the role name plays it untagged.
        /// </summary>
        public List<string>? Roles { get; set; }
        public string Description { get; set; }
        public ConstructableGuiHints GuiHints { get; set; }
        public ushort WealthCost { get; set;}
        public ushort OutputAmount { get; set; }

        /// <summary>
        /// Optional. Set on a sifting recipe (regolith): a finished batch adds nothing of itself; instead this fraction of
        /// its input mass comes back as the colony body's crust minerals, shared by amount x accessibility of each
        /// deposit, and the deposits are not touched (<see cref="Pulsar4X.Industry.Sifting"/>). Null for every other recipe.
        /// </summary>
        public double? SiftReturnFraction { get; set; }
        public string CargoTypeID { get; set; }
        public long MassPerUnit { get; set; }
        public double VolumePerUnit { get; set; }
        
        public string PartMatUniqueID { get; set; }
    }
}