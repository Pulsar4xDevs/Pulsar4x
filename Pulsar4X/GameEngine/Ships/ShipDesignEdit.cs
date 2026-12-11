using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Blueprints;
using Pulsar4X.Components;
using Pulsar4X.Factions;

namespace Pulsar4X.Ships
{
    /// <summary>
    /// Editing a saved ship design (Jon, 11 Dec 2026): a prototype design can be changed in place, any other design is
    /// kept and the edit is saved as a copy. The server applies this in <c>TranslateSaveShipDesign</c>; the ship
    /// designer calls the same methods only to label its save button. See docs/plans/ship-design-copy-on-save.md.
    /// </summary>
    public static class ShipDesignEdit
    {
        /// <summary>
        /// A prototype component: designed, but its design research is not done, so it is still in the faction's
        /// locked goods. Completing that research moves it into <c>CargoGoods</c>.
        /// </summary>
        public static bool IsPrototypeComponent(FactionDataStore data, ComponentDesign component)
            => data.LockedCargoGoods.Contains(component.UniqueID);

        /// <summary>
        /// A ship design is a prototype while at least one of its components (count above 0) is a prototype component.
        /// This is the assumption in the plan doc: Jon defined prototype for component designs only.
        /// </summary>
        public static bool IsPrototype(FactionDataStore data, ShipDesign design)
            => design.Components.Any(c => c.count > 0 && IsPrototypeComponent(data, c.design));

        /// <summary>
        /// True when the edit changes the design itself: name, the ordered component list, armor type or thickness, or
        /// the tanker role. The obsolete flag is not a design change.
        /// </summary>
        public static bool IsDesignChange(ShipDesign stored, string name, IReadOnlyList<(ComponentDesign design, int count)> components,
            ArmorBlueprint armor, float armorThickness, bool tanker)
        {
            if (stored.Name != name || stored.Tanker != tanker)
                return true;
            if (stored.Armor.type.UniqueID != armor.UniqueID || stored.Armor.thickness != armorThickness)
                return true;
            if (stored.Components.Count != components.Count)
                return true;
            for (int i = 0; i < components.Count; i++)
            {
                if (stored.Components[i].design.UniqueID != components[i].design.UniqueID
                    || stored.Components[i].count != components[i].count)
                    return true;
            }
            return false;
        }

        /// <summary>True when saving this edit over <paramref name="stored"/> must make a new design and keep the original.</summary>
        public static bool SavesAsCopy(FactionDataStore data, ShipDesign stored, string name,
            IReadOnlyList<(ComponentDesign design, int count)> components, ArmorBlueprint armor, float armorThickness, bool tanker)
            => !IsPrototype(data, stored) && IsDesignChange(stored, name, components, armor, armorThickness, tanker);

        /// <summary>
        /// The name of the copy: the typed name when it differs from the original's and no design of the faction has
        /// it; otherwise "&lt;name&gt; copy", "&lt;name&gt; copy 2", ... as the designer's Copy Design button names them.
        /// </summary>
        public static string CopyName(IEnumerable<ShipDesign> factionDesigns, ShipDesign stored, string typedName)
        {
            var taken = new HashSet<string>(factionDesigns.Select(d => d.Name));
            if (typedName != stored.Name && !taken.Contains(typedName))
                return typedName;

            string baseName = typedName + " copy", name = baseName;
            int counter = 2;
            while (taken.Contains(name))
            {
                name = baseName + " " + counter;
                counter++;
            }
            return name;
        }
    }
}
