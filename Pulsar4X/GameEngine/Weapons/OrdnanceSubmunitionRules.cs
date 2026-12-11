using System;
using System.Collections.Generic;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;

namespace Pulsar4X.Weapons
{
    /// <summary>
    /// The rules for an ordnance design that carries other missiles in submunition bays
    /// (<see cref="OrdnanceSubmunitionsPayload"/>): every carried design exists, no design carries itself at any depth,
    /// carriers nest no deeper than <see cref="DefaultMaxNestingDepth"/>, and the carried missiles fit their bay by
    /// mass and by volume.
    /// </summary>
    public static class OrdnanceSubmunitionRules
    {
        /// <summary>
        /// Most carrier levels in one design: 1 is a bus of plain missiles, 3 is a bus of buses of buses of plain
        /// missiles. A deeper design is invalid, and a live missile at this level never releases anything.
        /// </summary>
        public const int DefaultMaxNestingDepth = 3;

        /// <summary>The submunition bays among a design's missile-mountable components, with how many of each.</summary>
        public static IEnumerable<(ComponentDesign component, OrdnanceSubmunitionsPayload bay, int bays)> Bays(
            IEnumerable<(ComponentDesign design, int count)> components)
        {
            foreach (var (design, count) in components)
            {
                if ((design.ComponentMountType & ComponentMountType.Missile) != ComponentMountType.Missile)
                    continue;
                if (design.TryGetAttribute<OrdnanceSubmunitionsPayload>(out var bay))
                    yield return (design, bay, count);
            }
        }

        /// <summary>
        /// Every rule <paramref name="design"/> breaks, as readable lines; empty when it is valid. Walks the carried
        /// designs through <paramref name="lookup"/> (id to design, null when there is none).
        /// </summary>
        public static List<string> Validate(OrdnanceDesign design, Func<string, OrdnanceDesign?> lookup, int maxDepth = DefaultMaxNestingDepth)
        {
            var errors = new List<string>();
            var path = new List<OrdnanceDesign> { design };
            Walk(design, lookup, maxDepth, path, errors);
            return errors;
        }

        /// <summary>
        /// Carrier levels in a design: 0 with no bay, else 1 + the deepest carried design. A design missing from
        /// <paramref name="lookup"/> counts as 0; a loop counts as <see cref="int.MaxValue"/>.
        /// </summary>
        public static int NestingDepth(OrdnanceDesign design, Func<string, OrdnanceDesign?> lookup)
        {
            return Depth(design, lookup, new HashSet<string>());
        }

        static int Depth(OrdnanceDesign design, Func<string, OrdnanceDesign?> lookup, HashSet<string> onPath)
        {
            if (design.Components == null)
                return 0;
            if (!onPath.Add(design.UniqueID))
                return int.MaxValue;
            int deepest = -1;
            foreach (var (_, bay, _) in Bays(design.Components))
            {
                var child = string.IsNullOrEmpty(bay.DesignId) ? null : lookup(bay.DesignId);
                int d = child == null ? 0 : Depth(child, lookup, onPath);
                if (d == int.MaxValue)
                {
                    onPath.Remove(design.UniqueID);
                    return int.MaxValue;
                }
                deepest = Math.Max(deepest, d);
            }
            onPath.Remove(design.UniqueID);
            return deepest < 0 ? 0 : deepest + 1;
        }

        static void Walk(OrdnanceDesign design, Func<string, OrdnanceDesign?> lookup, int maxDepth, List<OrdnanceDesign> path, List<string> errors)
        {
            if (design.Components == null)
                return;
            foreach (var (component, bay, _) in Bays(design.Components))
            {
                string where = design.Name + " / " + component.Name;
                if (bay.Count < 1)
                {
                    errors.Add($"{where}: the bay carries no missiles.");
                    continue;
                }
                if (string.IsNullOrEmpty(bay.DesignId))
                {
                    errors.Add($"{where}: no submunition design is chosen.");
                    continue;
                }
                var child = lookup(bay.DesignId);
                if (child == null)
                {
                    errors.Add($"{where}: submunition design '{bay.DesignId}' does not exist.");
                    continue;
                }

                int loopAt = path.FindIndex(d => d.UniqueID == child.UniqueID);
                if (loopAt >= 0)
                {
                    var names = new List<string>();
                    for (int i = loopAt; i < path.Count; i++)
                        names.Add(path[i].Name);
                    names.Add(child.Name);
                    errors.Add($"{where}: circular design, {string.Join(" carries ", names)}.");
                    continue;
                }
                if (path.Count > maxDepth)
                {
                    errors.Add($"{where}: carriers nest more than {maxDepth} deep.");
                    continue;
                }

                double mass = child.WetMass * bay.Count;
                if (bay.BayCapacity_kg > 0 && mass > bay.BayCapacity_kg + 1e-9)
                    errors.Add($"{where}: {bay.Count} x {child.Name} weigh {mass:0.#} kg, the bay takes {bay.BayCapacity_kg:0.#} kg.");
                double volume = MissileBody.ComputeVolume_m3(child) * bay.Count;
                if (component.VolumePerUnit > 0 && volume > component.VolumePerUnit + 1e-9)
                    errors.Add($"{where}: {bay.Count} x {child.Name} take {volume:0.###} m^3, the bay holds {component.VolumePerUnit:0.###} m^3.");

                path.Add(child);
                Walk(child, lookup, maxDepth, path, errors);
                path.RemoveAt(path.Count - 1);
            }
        }
    }
}
