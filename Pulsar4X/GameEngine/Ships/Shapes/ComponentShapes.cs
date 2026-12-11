using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Blueprints;

namespace Pulsar4X.Ships.Shapes
{
    public static class ComponentShapes
    {
        /// <summary>The template's own Shape block, or the default shape when it has none.</summary>
        public static ComponentShapeSpec For(ComponentTemplateBlueprint template, IReadOnlyDictionary<string, long> resourceCost)
        {
            return template.Shape ?? Default(resourceCost);
        }

        /// <summary>
        /// Fallback for a template without a Shape block: one internal rectangle filling the envelope that holds all
        /// of the ResourceCost. Its shares are the mass fractions of the cost, so the zone's material is in proportion
        /// to it (one zone gets every resource whole whatever its share, see <see cref="ZoneMassNormalizer"/>).
        /// </summary>
        public static ComponentShapeSpec Default(IReadOnlyDictionary<string, long> resourceCost)
        {
            long total = resourceCost.Values.Where(v => v > 0).Sum();
            var zone = new ShapeZone { Id = "body" };
            foreach (var (id, amount) in resourceCost.OrderBy(r => r.Key, StringComparer.Ordinal))
            {
                if (amount > 0)
                    zone.Resources[id] = (double)amount / total;
            }
            return new ComponentShapeSpec { Zones = { zone } };
        }

        /// <summary>
        /// Fallback for a storage template without a Shape block: a wall holding all of the ResourceCost round a hollow
        /// that holds <paramref name="contents"/> ("fuel", "cargo"). The hollow has no structure of its own; what it holds
        /// is the ship's stored goods, not part of the component.
        /// </summary>
        public static ComponentShapeSpec Tank(IReadOnlyDictionary<string, long> resourceCost, string contents)
        {
            var wall = Default(resourceCost).Zones[0];
            wall.Id = "wall";
            wall.Op = ZoneOp.Shell;
            wall.Thickness = 0.05;
            var hollow = new ShapeZone { Id = "contents", X = 0.05, W = 0.9, H = 0.9, Contents = contents };
            return new ComponentShapeSpec { Zones = { wall, hollow } };
        }

        /// <summary>Problems with a spec: empty or repeated zone ids, zones outside the envelope, bad shares. Empty when fine.</summary>
        public static List<string> Validate(ComponentShapeSpec spec)
        {
            var problems = new List<string>();
            if (spec.Envelope.Aspect <= 0)
                problems.Add("Envelope.Aspect must be above 0");
            if (spec.Placement.ClearArcDeg < 0 || spec.Placement.ClearArcDeg > 360)
                problems.Add("Placement.ClearArcDeg must be 0..360");
            if (spec.Zones.Count == 0)
                problems.Add("no zones");

            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var zone in spec.Zones)
            {
                if (string.IsNullOrEmpty(zone.Id))
                    problems.Add("zone without Id");
                else if (!ids.Add(zone.Id))
                    problems.Add($"zone id '{zone.Id}' repeated");
                if (zone.X < 0 || zone.W <= 0 || zone.X + zone.W > 1 + 1e-9)
                    problems.Add($"zone '{zone.Id}': X and W must lie inside 0..1");
                if (zone.H <= 0 || zone.H > 1)
                    problems.Add($"zone '{zone.Id}': H must be in (0, 1]");
                if (zone.Op == ZoneOp.Shell && (zone.Thickness <= 0 || zone.Thickness > 0.5))
                    problems.Add($"zone '{zone.Id}': a shell needs Thickness in (0, 0.5]");
                if (zone.ArmorLineX is double line && (line < zone.X || line > zone.X + zone.W))
                    problems.Add($"zone '{zone.Id}': ArmorLineX must lie inside the zone");
                foreach (var (id, share) in zone.Resources)
                {
                    if (share < 0 || double.IsNaN(share) || double.IsInfinity(share))
                        problems.Add($"zone '{zone.Id}': share of '{id}' must be a finite number >= 0");
                }
            }
            foreach (var hardpoint in spec.Hardpoints)
            {
                if (hardpoint.X < 0 || hardpoint.X > 1 || hardpoint.Y < 0 || hardpoint.Y > 1)
                    problems.Add($"hardpoint '{hardpoint.Id}' outside the envelope");
            }
            return problems;
        }
    }
}
