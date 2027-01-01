using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Blueprints;
using Pulsar4X.Components;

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
        /// A prototype ship design is one no ship has been built from yet: <see cref="ShipDesign.DesignVersion"/> is 0
        /// (the designer list shows "P"). <c>ShipFactory.CreateShip</c> sets the version to 1 on the first build.
        /// </summary>
        public static bool IsPrototype(ShipDesign design) => design.DesignVersion == 0;

        /// <summary>
        /// True when the edit changes the design itself: name, the ordered component list, armor type or either thickness (sides, or top and bottom), or
        /// the tanker or station role, or how it is put together from hull sections. The obsolete flag is not a design change, and neither is a row with a count of 0 (ADA-340: the
        /// designer drops such rows, which hold no part).
        /// </summary>
        public static bool IsDesignChange(ShipDesign stored, string name, IReadOnlyList<(ComponentDesign design, int count)> components,
            ArmorBlueprint armor, float armorThickness, bool tanker, bool station = false, Pulsar4X.Api.ShipHullSpec? hull = null,
            float? armorTopBottom = null)
        {
            if (!SameHull(stored.Hull, hull))
                return true;
            if (stored.Name != name || stored.Tanker != tanker || stored.Station != station)
                return true;
            if (stored.Armor.type.UniqueID != armor.UniqueID || stored.Armor.thickness != armorThickness
                || stored.ArmorTopBottomMm != (armorTopBottom ?? armorThickness))
                return true;
            var before = stored.Components.Where(c => c.count > 0).ToList();
            var after = components.Where(c => c.count > 0).ToList();
            if (before.Count != after.Count)
                return true;
            for (int i = 0; i < after.Count; i++)
            {
                if (before[i].design.UniqueID != after[i].design.UniqueID
                    || before[i].count != after[i].count)
                    return true;
            }
            return false;
        }

        /// <summary>True when saving this edit over <paramref name="stored"/> must make a new design and keep the original.</summary>
        public static bool SavesAsCopy(ShipDesign stored, string name,
            IReadOnlyList<(ComponentDesign design, int count)> components, ArmorBlueprint armor, float armorThickness, bool tanker,
            bool station = false, Pulsar4X.Api.ShipHullSpec? hull = null, float? armorTopBottom = null)
            => !IsPrototype(stored) && IsDesignChange(stored, name, components, armor, armorThickness, tanker, station, hull, armorTopBottom);

        /// <summary>True when two hulls put the same parts together the same way (both null: neither ship is built from hull sections).</summary>
        public static bool SameHull(Pulsar4X.Api.ShipHullSpec? a, Pulsar4X.Api.ShipHullSpec? b)
            => ReferenceEquals(a, b) || a != null && b != null && a.Nodes.SequenceEqual(b.Nodes);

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
