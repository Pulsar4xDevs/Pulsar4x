using System.Collections.Generic;

namespace Pulsar4X.Blueprints
{
    public class CargoTypeBlueprint : Blueprint
    {
        public string Name { get; set; }
        public string Description { get; set; }
        /// <summary>
        /// The engine roles this entry plays, by <see cref="Pulsar4X.Api.CoreIds"/> name (e.g. "food", "ship-assembly"):
        /// the engine finds the entry by role, so a mod may give it another id (docs/plans/mod-data-coupling.md, step 5).
        /// Optional: an entry whose id is the role name plays it untagged.
        /// </summary>
        public List<string>? Roles { get; set; }
    }
}