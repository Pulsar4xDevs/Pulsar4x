using System.Collections.Generic;

namespace Pulsar4X.Blueprints
{
    public class IndustryTypeBlueprint : Blueprint
    {
        public string Name { get; set; }
        /// <summary>
        /// The engine roles this entry plays, by <see cref="Pulsar4X.Api.CoreIds"/> name (e.g. "food", "ship-assembly"):
        /// the engine finds the entry by role, so a mod may give it another id (docs/plans/mod-data-coupling.md, step 5).
        /// Optional: an entry whose id is the role name plays it untagged.
        /// </summary>
        public List<string>? Roles { get; set; }

        /// <summary>
        /// Build energy in kWh per industry point of this type (energy economy phase 3):
        /// 10 for fabrication (component, installation, ordnance), 5 for ship assembly, and
        /// 7 for refining as the average a recipe without its own EnergyCost falls back to.
        /// 0 (the default) means the type costs no energy.
        /// </summary>
        public double EnergyPerPoint { get; set; }
    }
}
